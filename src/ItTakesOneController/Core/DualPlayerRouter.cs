using System.Diagnostics;
using ItTakesOneController.Config;

namespace ItTakesOneController.Core;

/// <summary>
/// 单人双柄核心状态路由引擎：
/// - 瞬切模式（P1 ↔ P2）
/// - 3D 坐标闭环贴身跟随（只读内存实时追踪）
/// - 锁键并切人（Hold Lock + Switch）
/// - 双人同步模式（Sync Both）
/// - 副手方向键/小键盘独立微操（永远作用于非当前激活角色）
/// - 200Hz 鼠标位移转右摇杆（反死区 + 曲线 + 瞄准降敏）
/// </summary>
public sealed class DualPlayerRouter : IDisposable
{
    private sealed class NullGameWorldTracker : IGameWorldTracker
    {
        public static readonly NullGameWorldTracker Instance = new();
        public WorldTrackingSnapshot LatestSnapshot { get; } =
            WorldTrackingSnapshot.Unavailable(TrackingStatus.GameNotFound, "等待运行《双人成行》");
        public void SetHighFrequency(bool highFrequency) { }
        public bool TrySummonSlotToOther(PlayerSlot followerSlot, PlayerSlot leaderSlot, out string message)
        {
            message = "当前未连接游戏进程。";
            return false;
        }
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }

    private readonly object _stateLock = new();
    private readonly IVirtualGamepadSink _sink;
    private readonly IGameWorldTracker _worldTracker;
    private readonly MouseToStickConverter _mouseConverter = new();
    private readonly ClosedLoopFollowController _followController = new();

    private AppSettings _settings;
    private ControlMode _mode = ControlMode.SinglePlayer1;
    private PlayerSlot _lastSinglePlayer = PlayerSlot.Player1;

    private bool _isCapturing;
    private bool _isGameWindowFocused;
    private bool _isFollowEnabled;

    // 物理按下的主手键与方向
    private GamepadButtons _physicalPrimaryButtons;
    private MoveDirections _physicalPrimaryMove;

    // 切人/锁键瞬间抑制“尚未松开的物理键”，防止切人瞬间误射或跳崖
    private GamepadButtons _suppressedPrimaryButtons;
    private MoveDirections _suppressedPrimaryMove;

    // 物理按下的副手键与方向（方向键/小键盘，始终控制另一名角色）
    private GamepadButtons _secondaryButtons;
    private MoveDirections _secondaryMove;

    // 每个角色的锁键状态（0=P1 科迪, 1=P2 小梅）
    private readonly GamepadButtons[] _lockedButtons = new GamepadButtons[2];
    private readonly MoveDirections[] _lockedMove = new MoveDirections[2];

    // 用户切回已锁键角色后，若手动重新按下了某个被锁键，松手时自动解除锁定
    private readonly GamepadButtons[] _unlockOnReleaseButtons = new GamepadButtons[2];
    private readonly MoveDirections[] _unlockOnReleaseMove = new MoveDirections[2];

    // 线程安全鼠标位移累积
    private int _accumMouseDx;
    private int _accumMouseDy;

    // 最近一帧输出快照（用于 UI 展示）
    private GamepadState _lastP1 = GamepadState.Neutral;
    private GamepadState _lastP2 = GamepadState.Neutral;
    private bool _lastFollowerMoving;
    private bool _lastFollowBlocked;

    private CancellationTokenSource? _loopCts;
    private Thread? _pumpThread;
    private bool _disposed;

    public event Action<string>? StatusNotification;

    public DualPlayerRouter(IVirtualGamepadSink sink, AppSettings settings, IGameWorldTracker? worldTracker = null)
    {
        _sink = sink;
        _worldTracker = worldTracker ?? NullGameWorldTracker.Instance;
        _settings = settings.Clone();
        _isCapturing = !_settings.StartInMenuFreeMode;
    }

    public AppSettings Settings
    {
        get { lock (_stateLock) return _settings.Clone(); }
        set { lock (_stateLock) { _settings = value.Clone(); _settings.Clamp(); } }
    }

    public bool IsCapturing
    {
        get { lock (_stateLock) return _isCapturing; }
    }

    public ControlMode Mode
    {
        get { lock (_stateLock) return _mode; }
    }

    public bool IsGameWindowFocused
    {
        get { lock (_stateLock) return _isGameWindowFocused; }
    }

    public bool IsFollowEnabled
    {
        get { lock (_stateLock) return _isFollowEnabled; }
    }

    public void StartLoop()
    {
        if (_pumpThread is not null) return;

        _worldTracker.Start();
        _loopCts = new CancellationTokenSource();
        var token = _loopCts.Token;
        _pumpThread = new Thread(() => PumpLoop(token))
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "DualPlayerRouterPump"
        };
        _pumpThread.Start();
    }

    public void StopLoop()
    {
        if (_loopCts is null) return;
        _loopCts.Cancel();
        try { _pumpThread?.Join(500); } catch { }
        _loopCts.Dispose();
        _loopCts = null;
        _pumpThread = null;
        _worldTracker.Stop();
        _sink.ResetAllToNeutral();
    }

    public void SetGameWindowFocused(bool focused)
    {
        lock (_stateLock)
        {
            if (_isGameWindowFocused == focused) return;
            _isGameWindowFocused = focused;
            if (!focused)
            {
                ClearLiveInputsNoLock();
                _followController.Reset(); _lastFollowerMoving = false;
            }
        }
    }

    public bool ToggleCapturing()
    {
        bool nowCapturing;
        bool soundEnabled;
        lock (_stateLock)
        {
            _isCapturing = !_isCapturing;
            nowCapturing = _isCapturing;
            soundEnabled = _settings.EnableSoundFeedback;
            if (!_isCapturing)
            {
                ClearLiveInputsNoLock();
                _followController.Reset(); _lastFollowerMoving = false;
                _sink.ResetAllToNeutral();
                _lastP1 = GamepadState.Neutral;
                _lastP2 = GamepadState.Neutral;
            }
        }

        AudioFeedback.Play(nowCapturing ? AudioFeedback.Cue.CaptureEnabled : AudioFeedback.Cue.CapturePaused, soundEnabled);
        StatusNotification?.Invoke(nowCapturing ? "已开启键鼠接管 (F12 切回自由鼠标)" : "已切回自由鼠标态 (F12 开启接管)");
        return nowCapturing;
    }

    public void SetCapturing(bool enabled)
    {
        bool changed = false;
        bool soundEnabled;
        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            if (_isCapturing != enabled)
            {
                _isCapturing = enabled;
                changed = true;
                if (!enabled)
                {
                    ClearLiveInputsNoLock();
                    _followController.Reset(); _lastFollowerMoving = false;
                    _sink.ResetAllToNeutral();
                    _lastP1 = GamepadState.Neutral;
                    _lastP2 = GamepadState.Neutral;
                }
            }
        }

        if (changed)
        {
            AudioFeedback.Play(enabled ? AudioFeedback.Cue.CaptureEnabled : AudioFeedback.Cue.CapturePaused, soundEnabled);
            StatusNotification?.Invoke(enabled ? "已开启键鼠接管 (F12 切回自由鼠标)" : "已切回自由鼠标态 (F12 开启接管)");
        }
    }

    /// <summary>瞬切角色：P1 科迪 ↔ P2 小梅（若在同步模式下，切回单人模式）</summary>
    public void SwitchPlayer()
    {
        ControlMode newMode;
        bool soundEnabled;
        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            if (_mode == ControlMode.SyncBoth)
            {
                _mode = _lastSinglePlayer == PlayerSlot.Player1 ? ControlMode.SinglePlayer1 : ControlMode.SinglePlayer2;
            }
            else if (_mode == ControlMode.SinglePlayer1)
            {
                _mode = ControlMode.SinglePlayer2;
                _lastSinglePlayer = PlayerSlot.Player2;
            }
            else
            {
                _mode = ControlMode.SinglePlayer1;
                _lastSinglePlayer = PlayerSlot.Player1;
            }

            newMode = _mode;
            _suppressedPrimaryButtons |= _physicalPrimaryButtons;
            _suppressedPrimaryMove |= _physicalPrimaryMove;
            _followController.Reset(); _lastFollowerMoving = false;
            ResetMouseAccumNoLock();
        }

        AudioFeedback.Play(
            newMode == ControlMode.SinglePlayer1 ? AudioFeedback.Cue.SwitchToP1 : AudioFeedback.Cue.SwitchToP2,
            soundEnabled);
        StatusNotification?.Invoke(newMode == ControlMode.SinglePlayer1 ? "当前操控：P1 科迪" : "当前操控：P2 小梅");
    }

    /// <summary>直接切换到指定角色</summary>
    public void SelectPlayer(PlayerSlot slot)
    {
        bool soundEnabled;
        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            _lastSinglePlayer = slot;
            _mode = slot == PlayerSlot.Player1 ? ControlMode.SinglePlayer1 : ControlMode.SinglePlayer2;
            _suppressedPrimaryButtons |= _physicalPrimaryButtons;
            _suppressedPrimaryMove |= _physicalPrimaryMove;
            _followController.Reset(); _lastFollowerMoving = false;
            ResetMouseAccumNoLock();
        }

        AudioFeedback.Play(
            slot == PlayerSlot.Player1 ? AudioFeedback.Cue.SwitchToP1 : AudioFeedback.Cue.SwitchToP2,
            soundEnabled);
    }

    /// <summary>
    /// 锁键并瞬切（Hold Lock + Switch）：
    /// 将当前角色正在按住的动作键与移动方向冻结保持，同时立刻切到另一名角色。
    /// 若当前未按住任何键但本角色已有旧锁，则解除本角色锁定；若全无则直接切人。
    /// </summary>
    public void LockCurrentAndSwitch()
    {
        string notice;
        AudioFeedback.Cue cue;
        bool soundEnabled;

        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;

            int currentIdx = _mode switch
            {
                ControlMode.SinglePlayer1 => 0,
                ControlMode.SinglePlayer2 => 1,
                _ => (int)_lastSinglePlayer
            };
            int nextIdx = 1 - currentIdx;

            var activeBtns = _physicalPrimaryButtons & ~_suppressedPrimaryButtons;
            var activeMove = _physicalPrimaryMove & ~_suppressedPrimaryMove;

            if (activeBtns != GamepadButtons.None || activeMove != MoveDirections.None)
            {
                _lockedButtons[currentIdx] |= activeBtns;
                _lockedMove[currentIdx] |= activeMove;
                _unlockOnReleaseButtons[currentIdx] &= ~activeBtns;
                _unlockOnReleaseMove[currentIdx] &= ~activeMove;

                _mode = nextIdx == 0 ? ControlMode.SinglePlayer1 : ControlMode.SinglePlayer2;
                _lastSinglePlayer = (PlayerSlot)nextIdx;
                _suppressedPrimaryButtons |= _physicalPrimaryButtons;
                _suppressedPrimaryMove |= _physicalPrimaryMove;
                _followController.Reset(); _lastFollowerMoving = false;
                ResetMouseAccumNoLock();

                var lockSnap = new PlayerLockSnapshot(_lockedButtons[currentIdx], _lockedMove[currentIdx]);
                var fromName = currentIdx == 0 ? "P1 科迪" : "P2 小梅";
                var toName = nextIdx == 0 ? "P1 科迪" : "P2 小梅";
                notice = $"已锁定 {fromName} [{lockSnap.ToDisplayString()}] → 切换至 {toName}";
                cue = AudioFeedback.Cue.LockAndSwitch;
            }
            else if (_lockedButtons[currentIdx] != GamepadButtons.None || _lockedMove[currentIdx] != MoveDirections.None)
            {
                _lockedButtons[currentIdx] = GamepadButtons.None;
                _lockedMove[currentIdx] = MoveDirections.None;
                _unlockOnReleaseButtons[currentIdx] = GamepadButtons.None;
                _unlockOnReleaseMove[currentIdx] = MoveDirections.None;
                notice = $"已解除 {(currentIdx == 0 ? "P1 科迪" : "P2 小梅")} 的全部锁定";
                cue = AudioFeedback.Cue.UnlockAll;
            }
            else
            {
                _mode = nextIdx == 0 ? ControlMode.SinglePlayer1 : ControlMode.SinglePlayer2;
                _lastSinglePlayer = (PlayerSlot)nextIdx;
                _followController.Reset(); _lastFollowerMoving = false;
                ResetMouseAccumNoLock();
                notice = $"无按住键，已直接切换至 {(nextIdx == 0 ? "P1 科迪" : "P2 小梅")}";
                cue = nextIdx == 0 ? AudioFeedback.Cue.SwitchToP1 : AudioFeedback.Cue.SwitchToP2;
            }
        }

        AudioFeedback.Play(cue, soundEnabled);
        StatusNotification?.Invoke(notice);
    }

    /// <summary>切换双人同步模式（P1 + P2 同时输出）</summary>
    public void ToggleSyncMode()
    {
        bool nowSync;
        bool soundEnabled;
        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            if (_mode == ControlMode.SyncBoth)
            {
                _mode = _lastSinglePlayer == PlayerSlot.Player1 ? ControlMode.SinglePlayer1 : ControlMode.SinglePlayer2;
                nowSync = false;
            }
            else
            {
                _mode = ControlMode.SyncBoth;
                nowSync = true;
            }

            _followController.Reset(); _lastFollowerMoving = false;
            ResetMouseAccumNoLock();
        }

        AudioFeedback.Play(nowSync ? AudioFeedback.Cue.ToggleSyncOn : AudioFeedback.Cue.ToggleSyncOff, soundEnabled);
        StatusNotification?.Invoke(nowSync
            ? "已开启【双人同步模式】：键鼠同时操控 P1 + P2"
            : $"已退出同步，恢复单控：{(_lastSinglePlayer == PlayerSlot.Player1 ? "P1 科迪" : "P2 小梅")}");
    }

    /// <summary>切换 3D 闭环贴身跟随模式（F2：只读坐标实时紧跟当前操控角色）</summary>
    public bool ToggleFollowMode()
    {
        bool nowEnabled;
        double targetDist;
        bool soundEnabled;
        string followerName;
        var worldSnap = _worldTracker.LatestSnapshot;

        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            targetDist = _settings.FollowDistanceMeters;
            _isFollowEnabled = !_isFollowEnabled;
            nowEnabled = _isFollowEnabled;
            _lastFollowerMoving = false;

            if (nowEnabled && _mode == ControlMode.SyncBoth)
            {
                _mode = _lastSinglePlayer == PlayerSlot.Player1 ? ControlMode.SinglePlayer1 : ControlMode.SinglePlayer2;
            }

            var followerSlot = _mode == ControlMode.SinglePlayer1 ? PlayerSlot.Player2 : PlayerSlot.Player1;
            _followController.OnFollowToggled(nowEnabled, worldSnap, followerSlot);
            followerName = followerSlot == PlayerSlot.Player2 ? "P2 小梅" : "P1 科迪";
        }

        _worldTracker.SetHighFrequency(nowEnabled && _isCapturing);
        AudioFeedback.Play(nowEnabled ? AudioFeedback.Cue.ToggleFollowOn : AudioFeedback.Cue.ToggleFollowOff, soundEnabled);

        if (nowEnabled)
        {
            StatusNotification?.Invoke(worldSnap.Status == TrackingStatus.Ready
                ? $"已开启【3D 贴身跟随】：{followerName} 将紧随你保持 {targetDist:F1}m（当前 {worldSnap.DistanceMeters:F1}m · F2 关闭）"
                : $"已开启【3D 贴身跟随】（目标 {targetDist:F1}m · {worldSnap.StatusText}）");
        }
        else
        {
            StatusNotification?.Invoke("已关闭 3D 贴身跟随");
        }

        return nowEnabled;
    }

    /// <summary>可选热键 F3：将另一名角色安全拉回当前操控角色同平台身旁（默认关闭以保持纯只读）</summary>
    public bool SummonFollowerToLeader(out string message)
    {
        bool enabled;
        bool soundEnabled;
        PlayerSlot leaderSlot;
        PlayerSlot followerSlot;

        lock (_stateLock)
        {
            enabled = _settings.EnableSummonTeammate;
            soundEnabled = _settings.EnableSoundFeedback;
            leaderSlot = _mode switch
            {
                ControlMode.SinglePlayer1 => PlayerSlot.Player1,
                ControlMode.SinglePlayer2 => PlayerSlot.Player2,
                _ => _lastSinglePlayer
            };
            followerSlot = leaderSlot == PlayerSlot.Player1 ? PlayerSlot.Player2 : PlayerSlot.Player1;
        }

        if (!enabled)
        {
            message = "F3 一键拉队友未开启：请在「手感设置」打开该开关（默认关闭以保持纯只读）";
            StatusNotification?.Invoke(message);
            return false;
        }

        bool ok = _worldTracker.TrySummonSlotToOther(followerSlot, leaderSlot, out message);
        if (ok)
        {
            lock (_stateLock)
            {
                _followController.Reset();
                _lastFollowerMoving = false;
                _lastFollowBlocked = false;
            }
            AudioFeedback.Play(AudioFeedback.Cue.ToggleFollowOn, soundEnabled);
        }

        StatusNotification?.Invoke(message);
        return ok;
    }

    /// <summary>一键释放所有角色已锁定的按键与移动方向</summary>
    public void ClearAllLocks()
    {
        bool hadAny;
        bool soundEnabled;
        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            hadAny = _lockedButtons[0] != GamepadButtons.None || _lockedMove[0] != MoveDirections.None
                  || _lockedButtons[1] != GamepadButtons.None || _lockedMove[1] != MoveDirections.None;

            _lockedButtons[0] = GamepadButtons.None;
            _lockedButtons[1] = GamepadButtons.None;
            _lockedMove[0] = MoveDirections.None;
            _lockedMove[1] = MoveDirections.None;
            _unlockOnReleaseButtons[0] = GamepadButtons.None;
            _unlockOnReleaseButtons[1] = GamepadButtons.None;
            _unlockOnReleaseMove[0] = MoveDirections.None;
            _unlockOnReleaseMove[1] = MoveDirections.None;
            _followController.Reset(); _lastFollowerMoving = false;
        }

        if (hadAny)
        {
            AudioFeedback.Play(AudioFeedback.Cue.UnlockAll, soundEnabled);
            StatusNotification?.Invoke("已清空 P1 / P2 全部锁定按键");
        }
    }

    public void SetPrimaryButton(GamepadButtons button, bool isDown)
    {
        lock (_stateLock)
        {
            if (isDown)
            {
                bool wasDown = _physicalPrimaryButtons.HasFlag(button);
                _physicalPrimaryButtons |= button;
                if (!wasDown)
                {
                    MarkUnlockOnReleaseIfLockedNoLock(button);
                }
            }
            else
            {
                _physicalPrimaryButtons &= ~button;
                _suppressedPrimaryButtons &= ~button;
                ApplyUnlockOnReleaseNoLock(button);
            }
        }
    }

    public void SetPrimaryMove(MoveDirections dir, bool isDown)
    {
        lock (_stateLock)
        {
            if (isDown)
            {
                bool wasDown = _physicalPrimaryMove.HasFlag(dir);
                _physicalPrimaryMove |= dir;
                if (!wasDown)
                {
                    MarkMoveUnlockOnReleaseIfLockedNoLock(dir);
                }
            }
            else
            {
                _physicalPrimaryMove &= ~dir;
                _suppressedPrimaryMove &= ~dir;
                ApplyMoveUnlockOnReleaseNoLock(dir);
            }
        }
    }

    public void SetSecondaryButton(GamepadButtons button, bool isDown)
    {
        lock (_stateLock)
        {
            if (isDown) _secondaryButtons |= button;
            else _secondaryButtons &= ~button;
        }
    }

    public void SetSecondaryMove(MoveDirections dir, bool isDown)
    {
        lock (_stateLock)
        {
            if (isDown) _secondaryMove |= dir;
            else _secondaryMove &= ~dir;
        }
    }

    public void AddMouseDelta(int dx, int dy)
    {
        if (dx != 0) Interlocked.Add(ref _accumMouseDx, dx);
        if (dy != 0) Interlocked.Add(ref _accumMouseDy, dy);
    }

    /// <summary>单步推进状态（供 200Hz 循环与单元测试共用）</summary>
    public void Step(double dtSeconds)
    {
        int dx = Interlocked.Exchange(ref _accumMouseDx, 0);
        int dy = Interlocked.Exchange(ref _accumMouseDy, 0);
        var worldSnap = _worldTracker.LatestSnapshot;

        GamepadState p1;
        GamepadState p2;
        bool needHighFreq;
        bool becameBlocked = false;
        bool summonEnabledSnap = false;

        lock (_stateLock)
        {
            needHighFreq = _isCapturing && _isFollowEnabled && _mode != ControlMode.SyncBoth;
            summonEnabledSnap = _settings.EnableSummonTeammate;
            if (!_isCapturing)
            {
                _mouseConverter.Reset();
                _followController.Reset();
                _lastFollowerMoving = false;
                _lastFollowBlocked = false;
                _worldTracker.SetHighFrequency(false);
                return;
            }

            var activePrimaryBtns = _physicalPrimaryButtons & ~_suppressedPrimaryButtons;
            var activePrimaryMove = _physicalPrimaryMove & ~_suppressedPrimaryMove;

            bool isAiming = activePrimaryBtns.HasFlag(GamepadButtons.LeftTrigger)
                || (_mode == ControlMode.SinglePlayer1 && _lockedButtons[0].HasFlag(GamepadButtons.LeftTrigger))
                || (_mode == ControlMode.SinglePlayer2 && _lockedButtons[1].HasFlag(GamepadButtons.LeftTrigger));

            var (rx, ry) = _mouseConverter.Update(dx, dy, dtSeconds, _settings, isAiming);

            bool followActive = _isFollowEnabled && _mode != ControlMode.SyncBoth;
            var leaderSlot = _mode == ControlMode.SinglePlayer1 ? PlayerSlot.Player1 : PlayerSlot.Player2;
            var followerSlot = leaderSlot == PlayerSlot.Player1 ? PlayerSlot.Player2 : PlayerSlot.Player1;
            int followerIdx = (int)followerSlot;
            bool followerHasLock = _lockedButtons[followerIdx] != GamepadButtons.None
                                || _lockedMove[followerIdx] != MoveDirections.None;

            // 只要处于单控接管态，就在后台持续提炼领跑者的离散物理步骤（起跳点→落脚点）
            if (_mode != ControlMode.SyncBoth)
            {
                var (leaderLxRaw, leaderLyRaw) = MoveToLeftStick(activePrimaryMove);
                _followController.RecordLeaderDemo(
                    dtSeconds,
                    worldSnap,
                    leaderSlot,
                    leaderLxRaw / 32767.0,
                    leaderLyRaw / 32767.0,
                    activePrimaryBtns);
            }

            ClosedLoopFollowController.FollowOutput followOut;
            if (followActive && !followerHasLock)
            {
                followOut = _followController.Step(
                    dtSeconds,
                    worldSnap,
                    leaderSlot,
                    followerSlot,
                    _settings.FollowDistanceMeters,
                    _settings.FollowAutoJump,
                    _settings.FollowCameraRotation);
            }
            else
            {
                if (_mode == ControlMode.SyncBoth)
                    _followController.Reset();
                else
                    _followController.OnFollowToggled(false);
                followOut = ClosedLoopFollowController.FollowOutput.Neutral;
            }

            if (followOut.IsBlocked && !_lastFollowBlocked)
                becameBlocked = true;

            _lastFollowerMoving = followOut.IsMoving;
            _lastFollowBlocked = followOut.IsBlocked;

            p1 = BuildPlayerStateNoLock(PlayerSlot.Player1, activePrimaryBtns, activePrimaryMove, rx, ry, followActive, followOut);
            p2 = BuildPlayerStateNoLock(PlayerSlot.Player2, activePrimaryBtns, activePrimaryMove, rx, ry, followActive, followOut);

            _lastP1 = p1;
            _lastP2 = p2;
        }

        _worldTracker.SetHighFrequency(needHighFreq);
        _sink.SubmitState(PlayerSlot.Player1, p1);
        _sink.SubmitState(PlayerSlot.Player2, p2);

        if (becameBlocked)
        {
            StatusNotification?.Invoke(summonEnabledSnap
                ? "此处地形较复杂，跟随已暂停重试：按 F3 可一键拉队友到身旁，或按 Tab 切人手动过"
                : "此处地形较复杂，跟随已暂停重试：可按 Tab 手动过，或在设置开启「F3 一键拉队友」");
        }
    }

    public RouterTelemetrySnapshot GetTelemetrySnapshot()
    {
        var worldSnap = _worldTracker.LatestSnapshot;
        lock (_stateLock)
        {
            return new RouterTelemetrySnapshot(
                _isCapturing,
                _isGameWindowFocused,
                _mode,
                _isFollowEnabled,
                _settings.FollowDistanceMeters,
                worldSnap.Status,
                worldSnap.StatusText,
                worldSnap.DistanceMeters,
                _lastFollowerMoving,
                _lastFollowBlocked,
                _settings.EnableSummonTeammate,
                _lastP1,
                _lastP2,
                new PlayerLockSnapshot(_lockedButtons[0], _lockedMove[0]),
                new PlayerLockSnapshot(_lockedButtons[1], _lockedMove[1]));
        }
    }

    private GamepadState BuildPlayerStateNoLock(
        PlayerSlot slot,
        GamepadButtons activePrimaryBtns,
        MoveDirections activePrimaryMove,
        short rightStickX,
        short rightStickY,
        bool followActive,
        ClosedLoopFollowController.FollowOutput followOut)
    {
        int idx = (int)slot;
        bool isPrimaryTarget = _mode == ControlMode.SyncBoth
            || (_mode == ControlMode.SinglePlayer1 && slot == PlayerSlot.Player1)
            || (_mode == ControlMode.SinglePlayer2 && slot == PlayerSlot.Player2);

        bool isSecondaryTarget = _settings.EnableSecondaryMicroControl
            && _mode != ControlMode.SyncBoth
            && !isPrimaryTarget;

        bool slotHasLock = _lockedButtons[idx] != GamepadButtons.None || _lockedMove[idx] != MoveDirections.None;
        bool isFollowerTarget = followActive && !isPrimaryTarget && !slotHasLock;

        GamepadButtons btns = _lockedButtons[idx];
        MoveDirections move = _lockedMove[idx];
        short lx = 0;
        short ly = 0;
        short rx = 0;
        short ry = 0;
        bool useAnalogFollowStick = false;

        if (isPrimaryTarget)
        {
            btns |= activePrimaryBtns;
            move |= activePrimaryMove;
            rx = rightStickX;
            ry = rightStickY;
        }
        else if (isFollowerTarget)
        {
            // 副手方向键正在手动纠偏时，优先采用副手方向，避免与闭环跟随向量抵消
            bool secondarySteering = isSecondaryTarget && _secondaryMove != MoveDirections.None;
            if (!secondarySteering)
            {
                lx = followOut.LeftThumbX;
                ly = followOut.LeftThumbY;
                useAnalogFollowStick = true;
            }

            btns |= followOut.Buttons;
            rx = followOut.RightThumbX;
            ry = followOut.RightThumbY;
        }

        if (isSecondaryTarget)
        {
            btns |= _secondaryButtons;
            move |= _secondaryMove;
        }

        if (!useAnalogFollowStick)
        {
            (lx, ly) = MoveToLeftStick(move);
        }

        byte lt = btns.HasFlag(GamepadButtons.LeftTrigger) ? (byte)255 : (byte)0;
        byte rt = btns.HasFlag(GamepadButtons.RightTrigger) ? (byte)255 : (byte)0;

        return new GamepadState(lx, ly, rx, ry, lt, rt, btns);
    }

    private static (short X, short Y) MoveToLeftStick(MoveDirections move)
    {
        double x = 0;
        double y = 0;
        if (move.HasFlag(MoveDirections.Right)) x += 1;
        if (move.HasFlag(MoveDirections.Left)) x -= 1;
        if (move.HasFlag(MoveDirections.Up)) y += 1;
        if (move.HasFlag(MoveDirections.Down)) y -= 1;

        if (x == 0 && y == 0)
            return (0, 0);

        double len = Math.Sqrt(x * x + y * y);
        return (MouseToStickConverter.ToShortAxis(x / len), MouseToStickConverter.ToShortAxis(y / len));
    }

    private void MarkUnlockOnReleaseIfLockedNoLock(GamepadButtons button)
    {
        ForEachPrimarySlotNoLock(idx =>
        {
            if (_lockedButtons[idx].HasFlag(button))
                _unlockOnReleaseButtons[idx] |= button;
        });
    }

    private void ApplyUnlockOnReleaseNoLock(GamepadButtons button)
    {
        for (int idx = 0; idx < 2; idx++)
        {
            if (_unlockOnReleaseButtons[idx].HasFlag(button))
            {
                _unlockOnReleaseButtons[idx] &= ~button;
                _lockedButtons[idx] &= ~button;
            }
        }
    }

    private void MarkMoveUnlockOnReleaseIfLockedNoLock(MoveDirections dir)
    {
        ForEachPrimarySlotNoLock(idx =>
        {
            if (_lockedMove[idx].HasFlag(dir))
                _unlockOnReleaseMove[idx] |= dir;
        });
    }

    private void ApplyMoveUnlockOnReleaseNoLock(MoveDirections dir)
    {
        for (int idx = 0; idx < 2; idx++)
        {
            if (_unlockOnReleaseMove[idx].HasFlag(dir))
            {
                _unlockOnReleaseMove[idx] &= ~dir;
                _lockedMove[idx] &= ~dir;
            }
        }
    }

    private void ForEachPrimarySlotNoLock(Action<int> action)
    {
        if (_mode == ControlMode.SinglePlayer1 || _mode == ControlMode.SyncBoth) action(0);
        if (_mode == ControlMode.SinglePlayer2 || _mode == ControlMode.SyncBoth) action(1);
    }

    private void ClearLiveInputsNoLock()
    {
        _physicalPrimaryButtons = GamepadButtons.None;
        _physicalPrimaryMove = MoveDirections.None;
        _suppressedPrimaryButtons = GamepadButtons.None;
        _suppressedPrimaryMove = MoveDirections.None;
        _secondaryButtons = GamepadButtons.None;
        _secondaryMove = MoveDirections.None;
        ResetMouseAccumNoLock();
    }

    private void ResetMouseAccumNoLock()
    {
        Interlocked.Exchange(ref _accumMouseDx, 0);
        Interlocked.Exchange(ref _accumMouseDy, 0);
        _mouseConverter.Reset();
    }

    private void PumpLoop(CancellationToken token)
    {
        _ = Input.NativeMethods.timeBeginPeriod(1);
        try
        {
            var sw = Stopwatch.StartNew();
            double prev = sw.Elapsed.TotalSeconds;

            while (!token.IsCancellationRequested)
            {
                double now = sw.Elapsed.TotalSeconds;
                double dt = now - prev;
                prev = now;

                try
                {
                    Step(dt);
                }
                catch
                {
                    // 单帧异常不终止推流线程
                }

                Thread.Sleep(5);
            }
        }
        finally
        {
            _ = Input.NativeMethods.timeEndPeriod(1);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopLoop();
    }
}

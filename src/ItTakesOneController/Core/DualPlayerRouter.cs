using System.Diagnostics;
using ItTakesOneController.Config;
using ItTakesOneController.Input;

namespace ItTakesOneController.Core;

/// <summary>
/// 双柄核心状态路由引擎：
/// - 默认模式（SinglePlayerSwitch）：保留全部单人瞬切、3D 贴身跟随、锁键切人、双人同步、副手微操功能；
/// - 双人双键鼠模式（DualKbm）：双槽位完全独立状态机（独立按键集、短按锁存、独立鼠标位移与平滑转换器、独立瞄准降敏），
///   停用单人切控/跟随/锁键/副手/内存读取；失焦、暂停、断开、模式切换与输出失败均带 epoch 防旧帧回写并立即回中。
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
    private readonly object _sinkLock = new();
    private readonly IVirtualGamepadSink _sink;
    private readonly IGameWorldTracker _worldTracker;
    private readonly MouseToStickConverter _mouseConverter = new();
    private readonly MouseToStickConverter[] _dualMouseConverters = [new(), new()];
    private readonly ClosedLoopFollowController _followController = new();

    private AppSettings _settings;
    private ControlMode _mode = ControlMode.SinglePlayer1;
    private PlayerSlot _lastSinglePlayer = PlayerSlot.Player1;

    private bool _isCapturing;
    private bool _isGameWindowFocused;
    private bool _isFollowEnabled;
    private bool _loopStarted;
    private long _resetEpoch;

    // 单人模式：物理按下的主手键与方向
    private GamepadButtons _physicalPrimaryButtons;
    private MoveDirections _physicalPrimaryMove;

    // 单人模式：切人/锁键瞬间抑制“尚未松开的物理键”，防止切人瞬间误射或跳崖
    private GamepadButtons _suppressedPrimaryButtons;
    private MoveDirections _suppressedPrimaryMove;

    // 单人模式：物理按下的副手键与方向（方向键/小键盘，始终控制另一名角色）
    private GamepadButtons _secondaryButtons;
    private MoveDirections _secondaryMove;

    // 单人模式：每个角色的锁键状态（0=P1 科迪, 1=P2 小梅）
    private readonly GamepadButtons[] _lockedButtons = new GamepadButtons[2];
    private readonly MoveDirections[] _lockedMove = new MoveDirections[2];

    // 单人模式：切回已锁键角色后，重新按下再松手自动解除锁定
    private readonly GamepadButtons[] _unlockOnReleaseButtons = new GamepadButtons[2];
    private readonly MoveDirections[] _unlockOnReleaseMove = new MoveDirections[2];

    // 单人模式：线程安全鼠标位移累积
    private int _accumMouseDx;
    private int _accumMouseDy;

    // 双人双键鼠模式：每槽位完全独立状态（0=P1 手柄 #1, 1=P2 手柄 #2）
    private readonly HashSet<ScanKey>[] _dualHeldKeys = [[], []];
    private readonly HashSet<ScanKey>[] _dualWaitReleaseKeys = [[], []];
    private readonly GamepadButtons[] _dualHeldMouseButtons = new GamepadButtons[2];
    private readonly GamepadButtons[] _dualWaitReleaseMouseButtons = new GamepadButtons[2];
    private readonly GamepadButtons[] _dualLatchedButtons = new GamepadButtons[2];
    private readonly MoveDirections[] _dualLatchedMove = new MoveDirections[2];
    private readonly int[] _dualMouseDx = new int[2];
    private readonly int[] _dualMouseDy = new int[2];
    private bool _dualDevicesReady;
    private string _dualStatusText = "待配对四台设备";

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
        _settings.Clamp();
        _isCapturing = !_settings.StartInMenuFreeMode && _settings.OperatingMode == OperatingMode.SinglePlayerSwitch;
        _sink.SetActiveGamepadCount(GetDesiredPadCountNoLock());
    }

    public AppSettings Settings
    {
        get { lock (_stateLock) return _settings.Clone(); }
        set
        {
            OperatingMode prevMode;
            OperatingMode nextMode;
            bool needReset = false;
            bool loopRunning;
            int desiredPads;

            lock (_stateLock)
            {
                prevMode = _settings.OperatingMode;
                _settings = value.Clone();
                _settings.Clamp();
                nextMode = _settings.OperatingMode;
                loopRunning = _loopStarted;
                desiredPads = GetDesiredPadCountNoLock();

                if (prevMode != nextMode)
                {
                    ResetAllStateForModeSwitchNoLock();
                    needReset = true;
                }
            }

            SyncActiveGamepadCountSafe(desiredPads);
            if (needReset)
            {
                ResetSinkNeutralSafe();
                SyncWorldTrackerLifecycle(nextMode, loopRunning);
            }
        }
    }

    public OperatingMode OperatingMode
    {
        get { lock (_stateLock) return _settings.OperatingMode; }
    }

    public bool IsDualKbmMode
    {
        get { lock (_stateLock) return _settings.OperatingMode == OperatingMode.DualKbm; }
    }

    public bool IsRemoteCoopMode
    {
        get { lock (_stateLock) return _settings.OperatingMode == OperatingMode.RemoteCoop; }
    }

    public bool DualKbmDevicesReady
    {
        get { lock (_stateLock) return _dualDevicesReady; }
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

    public void SetOperatingMode(OperatingMode mode)
    {
        bool changed;
        bool loopRunning;
        bool soundEnabled;
        int desiredPads;

        lock (_stateLock)
        {
            changed = _settings.OperatingMode != mode;
            if (!changed) return;
            _settings.OperatingMode = mode;
            soundEnabled = _settings.EnableSoundFeedback;
            loopRunning = _loopStarted;
            desiredPads = GetDesiredPadCountNoLock();
            ResetAllStateForModeSwitchNoLock();
        }

        SyncActiveGamepadCountSafe(desiredPads);
        ResetSinkNeutralSafe();
        SyncWorldTrackerLifecycle(mode, loopRunning);
        AudioFeedback.Play(AudioFeedback.Cue.CapturePaused, soundEnabled);
        string msg = mode switch
        {
            OperatingMode.DualKbm => "已切换至【本机双键鼠模式】（已归零双柄并暂停接管，完成设备配对后按 F12 开始）",
            OperatingMode.RemoteCoop => "已切换至【远程串流同乐模式】（本地转手柄 #1，远端 SendInput 直通原生键鼠，进选角按 F12 开启）",
            _ => "已切回【单人双柄切控模式】（已归零双柄并暂停接管，按 F12 开启）"
        };
        StatusNotification?.Invoke(msg);
    }

    public void SetDualDeviceStatus(bool allReady, string statusText)
    {
        bool forcePause = false;
        lock (_stateLock)
        {
            _dualDevicesReady = allReady;
            _dualStatusText = statusText ?? string.Empty;

            if (_settings.OperatingMode == OperatingMode.DualKbm && !allReady && _isCapturing)
            {
                _isCapturing = false;
                MoveHeldDualToWaitReleaseNoLock();
                ClearDualLiveInputsNoLock(clearWaitRelease: false);
                IncrementResetEpochAndZeroSnapshotsNoLock();
                forcePause = true;
            }
        }

        if (forcePause)
        {
            ResetSinkNeutralSafe();
        }
    }

    /// <summary>绑定设备热拔出时立即归零双柄、暂停双人接管并要求原设备重连或重新配对。</summary>
    public void OnDualDeviceDisconnected(string reason)
    {
        bool soundEnabled;
        bool shouldReset;

        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            shouldReset = _settings.OperatingMode == OperatingMode.DualKbm;
            if (!shouldReset) return;

            _dualDevicesReady = false;
            _dualStatusText = reason;
            _isCapturing = false;
            MoveHeldDualToWaitReleaseNoLock();
            ClearDualLiveInputsNoLock(clearWaitRelease: false);
            IncrementResetEpochAndZeroSnapshotsNoLock();
        }

        ResetSinkNeutralSafe();
        AudioFeedback.Play(AudioFeedback.Cue.CapturePaused, soundEnabled);
        StatusNotification?.Invoke(reason);
    }

    /// <summary>恢复接管或重新获得游戏焦点时，对当前仍被物理按住的映射键标记“松开后再生效”。</summary>
    public void MarkDualInputsWaitRelease(IEnumerable<ScanKey>? keys = null, GamepadButtons mouseButtons = GamepadButtons.None)
    {
        lock (_stateLock)
        {
            if (keys is not null)
            {
                foreach (var k in keys)
                {
                    _dualWaitReleaseKeys[0].Add(k);
                    _dualWaitReleaseKeys[1].Add(k);
                }
            }

            if (mouseButtons != GamepadButtons.None)
            {
                _dualWaitReleaseMouseButtons[0] |= mouseButtons;
                _dualWaitReleaseMouseButtons[1] |= mouseButtons;
            }
        }
    }

    public void StartLoop()
    {
        OperatingMode mode;
        lock (_stateLock)
        {
            if (_pumpThread is not null) return;
            _loopStarted = true;
            mode = _settings.OperatingMode;
        }

        SyncWorldTrackerLifecycle(mode, loopRunning: true);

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
        lock (_stateLock)
        {
            _loopStarted = false;
            IncrementResetEpochAndZeroSnapshotsNoLock();
        }

        if (_loopCts is not null)
        {
            _loopCts.Cancel();
            try { _pumpThread?.Join(500); } catch { }
            _loopCts.Dispose();
            _loopCts = null;
            _pumpThread = null;
        }

        _worldTracker.Stop();
        ResetSinkNeutralSafe();
    }

    public void SetGameWindowFocused(bool focused)
    {
        bool needSinkReset = false;
        lock (_stateLock)
        {
            if (_isGameWindowFocused == focused) return;
            _isGameWindowFocused = focused;

            if (!focused)
            {
                ClearLiveInputsNoLock();
                MoveHeldDualToWaitReleaseNoLock();
                ClearDualLiveInputsNoLock(clearWaitRelease: false);
                _followController.Reset();
                _lastFollowerMoving = false;
                IncrementResetEpochAndZeroSnapshotsNoLock();
                needSinkReset = true;
            }
        }

        if (needSinkReset)
        {
            ResetSinkNeutralSafe();
        }
    }

    public bool ToggleCapturing()
    {
        bool nextTarget;
        lock (_stateLock) nextTarget = !_isCapturing;
        SetCapturing(nextTarget);
        lock (_stateLock) return _isCapturing;
    }

    public void SetCapturing(bool enabled)
    {
        bool changed = false;
        bool soundEnabled;
        bool needSinkReset = false;
        string? rejectedReason = null;
        OperatingMode mode;

        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            mode = _settings.OperatingMode;

            if (enabled && mode == OperatingMode.DualKbm && !_dualDevicesReady)
            {
                rejectedReason = string.IsNullOrWhiteSpace(_dualStatusText)
                    ? "双人四设备尚未全部就绪，请先在「双人键鼠」页完成识别。"
                    : $"双人设备未就绪，无法开启接管：{_dualStatusText}";
            }
            else if (_isCapturing != enabled)
            {
                _isCapturing = enabled;
                changed = true;
                if (!enabled)
                {
                    ClearLiveInputsNoLock();
                    MoveHeldDualToWaitReleaseNoLock();
                    ClearDualLiveInputsNoLock(clearWaitRelease: false);
                    _followController.Reset();
                    _lastFollowerMoving = false;
                    IncrementResetEpochAndZeroSnapshotsNoLock();
                    needSinkReset = true;
                }
                else if (mode is OperatingMode.DualKbm or OperatingMode.RemoteCoop)
                {
                    // 开启双人/远程接管前清空历史鼠标累积与平滑残留，避免瞬移镜头
                    ResetDualMouseAccumNoLock();
                    _dualLatchedButtons[0] = GamepadButtons.None;
                    _dualLatchedButtons[1] = GamepadButtons.None;
                    _dualLatchedMove[0] = MoveDirections.None;
                    _dualLatchedMove[1] = MoveDirections.None;
                }
            }
        }

        if (rejectedReason is not null)
        {
            AudioFeedback.Play(AudioFeedback.Cue.CapturePaused, soundEnabled);
            StatusNotification?.Invoke(rejectedReason);
            return;
        }

        if (needSinkReset)
        {
            ResetSinkNeutralSafe();
        }

        if (changed)
        {
            AudioFeedback.Play(enabled ? AudioFeedback.Cue.CaptureEnabled : AudioFeedback.Cue.CapturePaused, soundEnabled);
            string msg = mode switch
            {
                OperatingMode.DualKbm => enabled
                    ? "本机双键鼠接管已开启（P1/P2 独立双柄 · F12 切回自由鼠标）"
                    : "本机双键鼠已暂停接管，恢复自由鼠标",
                OperatingMode.RemoteCoop => enabled
                    ? "远程同乐接管已开启（本地→手柄 #1，远端 SendInput→原生键鼠 · F12 暂停）"
                    : "远程同乐已暂停接管，恢复自由鼠标",
                _ => enabled
                    ? "已开启键鼠接管 (F12 切回自由鼠标)"
                    : "已切回自由鼠标态 (F12 开启接管)"
            };
            StatusNotification?.Invoke(msg);
        }
    }

    /// <summary>瞬切角色：P1 科迪 ↔ P2 小梅（双人同乐模式下停用）</summary>
    public void SwitchPlayer()
    {
        ControlMode newMode;
        bool soundEnabled;
        lock (_stateLock)
        {
            if (_settings.OperatingMode != OperatingMode.SinglePlayerSwitch) return;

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

    /// <summary>直接切换到指定角色（双人同乐模式下停用）</summary>
    public void SelectPlayer(PlayerSlot slot)
    {
        bool soundEnabled;
        lock (_stateLock)
        {
            if (_settings.OperatingMode != OperatingMode.SinglePlayerSwitch) return;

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

    /// <summary>锁键并瞬切（双人同乐模式下停用）</summary>
    public void LockCurrentAndSwitch()
    {
        string notice;
        AudioFeedback.Cue cue;
        bool soundEnabled;

        lock (_stateLock)
        {
            if (_settings.OperatingMode != OperatingMode.SinglePlayerSwitch) return;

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

    /// <summary>切换双人同步模式（双人同乐模式下停用）</summary>
    public void ToggleSyncMode()
    {
        bool nowSync;
        bool soundEnabled;
        lock (_stateLock)
        {
            if (_settings.OperatingMode != OperatingMode.SinglePlayerSwitch) return;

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

    /// <summary>切换 3D 闭环贴身跟随模式（双人同乐模式下停用）</summary>
    public bool ToggleFollowMode()
    {
        bool nowEnabled;
        double targetDist;
        bool soundEnabled;
        string followerName;
        var worldSnap = _worldTracker.LatestSnapshot;

        lock (_stateLock)
        {
            if (_settings.OperatingMode != OperatingMode.SinglePlayerSwitch) return false;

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

    /// <summary>可选热键 F3：一键拉队友（双人双键鼠模式下停用）</summary>
    public bool SummonFollowerToLeader(out string message)
    {
        bool enabled;
        bool soundEnabled;
        PlayerSlot leaderSlot;
        PlayerSlot followerSlot;

        lock (_stateLock)
        {
            if (_settings.OperatingMode != OperatingMode.SinglePlayerSwitch)
            {
                message = "双人同乐模式下已停用单人跟随与拉队友功能。";
                return false;
            }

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

    /// <summary>一键释放所有角色已锁定的按键与移动方向（双人同乐模式下停用）</summary>
    public void ClearAllLocks()
    {
        bool hadAny;
        bool soundEnabled;
        lock (_stateLock)
        {
            if (_settings.OperatingMode != OperatingMode.SinglePlayerSwitch) return;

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

    // ==================== 单人模式输入入口 ====================

    public void SetPrimaryButton(GamepadButtons button, bool isDown)
    {
        lock (_stateLock)
        {
            if (_settings.OperatingMode != OperatingMode.SinglePlayerSwitch) return;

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
            if (_settings.OperatingMode != OperatingMode.SinglePlayerSwitch) return;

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
            if (_settings.OperatingMode != OperatingMode.SinglePlayerSwitch) return;

            if (isDown) _secondaryButtons |= button;
            else _secondaryButtons &= ~button;
        }
    }

    public void SetSecondaryMove(MoveDirections dir, bool isDown)
    {
        lock (_stateLock)
        {
            if (_settings.OperatingMode != OperatingMode.SinglePlayerSwitch) return;

            if (isDown) _secondaryMove |= dir;
            else _secondaryMove &= ~dir;
        }
    }

    public void AddMouseDelta(int dx, int dy)
    {
        if (dx != 0) Interlocked.Add(ref _accumMouseDx, dx);
        if (dy != 0) Interlocked.Add(ref _accumMouseDy, dy);
    }

    // ==================== 双人双键鼠独立槽位输入入口 ====================

    public static bool TryMapDualGameplayKey(ScanKey key, out MoveDirections dir, out GamepadButtons btn)
    {
        dir = MoveDirections.None;
        btn = GamepadButtons.None;

        if (key == ScanKey.W) { dir = MoveDirections.Up; return true; }
        if (key == ScanKey.S) { dir = MoveDirections.Down; return true; }
        if (key == ScanKey.A) { dir = MoveDirections.Left; return true; }
        if (key == ScanKey.D) { dir = MoveDirections.Right; return true; }

        if (key == ScanKey.Space || key == ScanKey.Enter) { btn = GamepadButtons.A; return true; }
        if (key == ScanKey.Backspace || key == ScanKey.LeftCtrl || key == ScanKey.Q) { btn = GamepadButtons.B; return true; }
        if (key == ScanKey.LeftShift) { btn = GamepadButtons.X; return true; }
        if (key == ScanKey.E) { btn = GamepadButtons.Y; return true; }
        if (key == ScanKey.F) { btn = GamepadButtons.RightShoulder; return true; }
        if (key == ScanKey.G) { btn = GamepadButtons.LeftShoulder; return true; }
        if (key == ScanKey.CapsLock) { btn = GamepadButtons.LeftThumb; return true; }
        if (key == ScanKey.P) { btn = GamepadButtons.Start; return true; }

        return false;
    }

    public void SetDualKey(PlayerSlot slot, ScanKey key, bool isDown)
    {
        if (!TryMapDualGameplayKey(key, out var dir, out var btn))
            return;

        int idx = (int)slot;
        lock (_stateLock)
        {
            if (_settings.OperatingMode != OperatingMode.DualKbm) return;

            if (isDown)
            {
                if (_dualWaitReleaseKeys[idx].Contains(key))
                    return;

                bool freshPress = _dualHeldKeys[idx].Add(key);
                if (freshPress)
                {
                    if (dir != MoveDirections.None) _dualLatchedMove[idx] |= dir;
                    if (btn != GamepadButtons.None) _dualLatchedButtons[idx] |= btn;
                }
            }
            else
            {
                _dualHeldKeys[idx].Remove(key);
                _dualWaitReleaseKeys[idx].Remove(key);
            }
        }
    }

    public void SetDualMouseButton(PlayerSlot slot, GamepadButtons button, bool isDown)
    {
        if (button != GamepadButtons.RightTrigger && button != GamepadButtons.LeftTrigger && button != GamepadButtons.RightThumb)
            return;

        int idx = (int)slot;
        lock (_stateLock)
        {
            if (_settings.OperatingMode != OperatingMode.DualKbm) return;

            if (isDown)
            {
                if (_dualWaitReleaseMouseButtons[idx].HasFlag(button))
                    return;

                bool wasDown = _dualHeldMouseButtons[idx].HasFlag(button);
                _dualHeldMouseButtons[idx] |= button;
                if (!wasDown)
                {
                    _dualLatchedButtons[idx] |= button;
                }
            }
            else
            {
                _dualHeldMouseButtons[idx] &= ~button;
                _dualWaitReleaseMouseButtons[idx] &= ~button;
            }
        }
    }

    /// <summary>在失焦/暂停期间仅清除“待松开”集合中的对应键，不记录或触发任何输入。</summary>
    public void NotifyDualKeyReleasedWhileInactive(PlayerSlot slot, ScanKey key)
    {
        int idx = (int)slot;
        lock (_stateLock)
        {
            _dualWaitReleaseKeys[idx].Remove(key);
        }
    }

    public void NotifyDualMouseButtonReleasedWhileInactive(PlayerSlot slot, GamepadButtons button)
    {
        int idx = (int)slot;
        lock (_stateLock)
        {
            _dualWaitReleaseMouseButtons[idx] &= ~button;
        }
    }

    public void AddDualMouseDelta(PlayerSlot slot, int dx, int dy)
    {
        int idx = (int)slot;
        if (dx != 0) Interlocked.Add(ref _dualMouseDx[idx], dx);
        if (dy != 0) Interlocked.Add(ref _dualMouseDy[idx], dy);
    }

    // ==================== 远程串流同乐（本地房主 → 手柄 #1）输入入口 ====================

    public void SetRemoteLocalKey(ScanKey key, bool isDown)
    {
        if (!TryMapDualGameplayKey(key, out var dir, out var btn))
            return;

        lock (_stateLock)
        {
            if (_settings.OperatingMode != OperatingMode.RemoteCoop) return;

            if (isDown)
            {
                if (_dualWaitReleaseKeys[0].Contains(key))
                    return;

                bool freshPress = _dualHeldKeys[0].Add(key);
                if (freshPress)
                {
                    if (dir != MoveDirections.None) _dualLatchedMove[0] |= dir;
                    if (btn != GamepadButtons.None) _dualLatchedButtons[0] |= btn;
                }
            }
            else
            {
                _dualHeldKeys[0].Remove(key);
                _dualWaitReleaseKeys[0].Remove(key);
            }
        }
    }

    public void SetRemoteLocalMouseButton(GamepadButtons button, bool isDown)
    {
        if (button != GamepadButtons.RightTrigger && button != GamepadButtons.LeftTrigger && button != GamepadButtons.RightThumb)
            return;

        lock (_stateLock)
        {
            if (_settings.OperatingMode != OperatingMode.RemoteCoop) return;

            if (isDown)
            {
                if (_dualWaitReleaseMouseButtons[0].HasFlag(button))
                    return;

                bool wasDown = _dualHeldMouseButtons[0].HasFlag(button);
                _dualHeldMouseButtons[0] |= button;
                if (!wasDown)
                {
                    _dualLatchedButtons[0] |= button;
                }
            }
            else
            {
                _dualHeldMouseButtons[0] &= ~button;
                _dualWaitReleaseMouseButtons[0] &= ~button;
            }
        }
    }

    public void NotifyRemoteLocalKeyReleasedWhileInactive(ScanKey key)
        => NotifyDualKeyReleasedWhileInactive(PlayerSlot.Player1, key);

    public void NotifyRemoteLocalMouseButtonReleasedWhileInactive(GamepadButtons button)
        => NotifyDualMouseButtonReleasedWhileInactive(PlayerSlot.Player1, button);

    public void AddRemoteLocalMouseDelta(int dx, int dy)
        => AddDualMouseDelta(PlayerSlot.Player1, dx, dy);

    // ==================== 200Hz 主推流步进 ====================

    /// <summary>单步推进状态（供 200Hz 循环与单元测试共用）</summary>
    public void Step(double dtSeconds)
    {
        // 每个采样周期统一结算一次位移，避免多路径重复读数
        int singleDx = Interlocked.Exchange(ref _accumMouseDx, 0);
        int singleDy = Interlocked.Exchange(ref _accumMouseDy, 0);
        int dualDx0 = Interlocked.Exchange(ref _dualMouseDx[0], 0);
        int dualDy0 = Interlocked.Exchange(ref _dualMouseDy[0], 0);
        int dualDx1 = Interlocked.Exchange(ref _dualMouseDx[1], 0);
        int dualDy1 = Interlocked.Exchange(ref _dualMouseDy[1], 0);

        OperatingMode modeSnapshot;
        lock (_stateLock) modeSnapshot = _settings.OperatingMode;

        if (modeSnapshot == OperatingMode.DualKbm)
        {
            StepDualKbm(dtSeconds, dualDx0, dualDy0, dualDx1, dualDy1);
        }
        else if (modeSnapshot == OperatingMode.RemoteCoop)
        {
            StepRemoteCoop(dtSeconds, dualDx0, dualDy0);
        }
        else
        {
            StepSinglePlayer(dtSeconds, singleDx, singleDy);
        }
    }

    private void StepRemoteCoop(double dtSeconds, int dx0, int dy0)
    {
        GamepadState p1;
        long epoch;

        lock (_stateLock)
        {
            if (!_isCapturing)
            {
                _dualMouseConverters[0].Reset();
                _dualLatchedButtons[0] = GamepadButtons.None;
                _dualLatchedMove[0] = MoveDirections.None;
                return;
            }

            epoch = _resetEpoch;
            p1 = BuildDualPlayerStateNoLock(0, dx0, dy0, dtSeconds, _settings.RemoteLocalMouseSensitivity);
            _lastP1 = p1;
            _lastP2 = GamepadState.Neutral;
        }

        SubmitDualWithEpochGuard(epoch, p1, GamepadState.Neutral);
    }

    private void StepDualKbm(double dtSeconds, int dx0, int dy0, int dx1, int dy1)
    {
        GamepadState p1;
        GamepadState p2;
        long epoch;

        lock (_stateLock)
        {
            if (!_isCapturing || !_dualDevicesReady)
            {
                _dualMouseConverters[0].Reset();
                _dualMouseConverters[1].Reset();
                _dualLatchedButtons[0] = GamepadButtons.None;
                _dualLatchedButtons[1] = GamepadButtons.None;
                _dualLatchedMove[0] = MoveDirections.None;
                _dualLatchedMove[1] = MoveDirections.None;
                return;
            }

            epoch = _resetEpoch;
            p1 = BuildDualPlayerStateNoLock(0, dx0, dy0, dtSeconds, _settings.DualP1MouseSensitivity);
            p2 = BuildDualPlayerStateNoLock(1, dx1, dy1, dtSeconds, _settings.DualP2MouseSensitivity);

            _lastP1 = p1;
            _lastP2 = p2;
        }

        SubmitDualWithEpochGuard(epoch, p1, p2);
    }

    private GamepadState BuildDualPlayerStateNoLock(int idx, int dx, int dy, double dtSeconds, double sensitivity)
    {
        MoveDirections move = _dualLatchedMove[idx];
        GamepadButtons btns = _dualHeldMouseButtons[idx] | _dualLatchedButtons[idx];

        foreach (var key in _dualHeldKeys[idx])
        {
            if (TryMapDualGameplayKey(key, out var kd, out var kb))
            {
                move |= kd;
                btns |= kb;
            }
        }

        // 消费单帧短按锁存，确保短按只发 1 帧且不会丢失
        _dualLatchedMove[idx] = MoveDirections.None;
        _dualLatchedButtons[idx] = GamepadButtons.None;

        bool isAiming = btns.HasFlag(GamepadButtons.LeftTrigger);
        var (rx, ry) = _dualMouseConverters[idx].Update(dx, dy, dtSeconds, _settings, isAiming, sensitivity);
        var (lx, ly) = MoveToLeftStick(move);

        byte lt = btns.HasFlag(GamepadButtons.LeftTrigger) ? (byte)255 : (byte)0;
        byte rt = btns.HasFlag(GamepadButtons.RightTrigger) ? (byte)255 : (byte)0;

        return new GamepadState(lx, ly, rx, ry, lt, rt, btns);
    }

    private void StepSinglePlayer(double dtSeconds, int dx, int dy)
    {
        var worldSnap = _worldTracker.LatestSnapshot;

        GamepadState p1;
        GamepadState p2;
        bool needHighFreq;
        bool becameBlocked = false;
        bool summonEnabledSnap = false;
        long epoch;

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

            epoch = _resetEpoch;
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
        SubmitDualWithEpochGuard(epoch, p1, p2);

        if (becameBlocked)
        {
            StatusNotification?.Invoke(summonEnabledSnap
                ? "此处地形较复杂，跟随已暂停重试：按 F3 可一键拉队友到身旁，或按 Tab 切人手动过"
                : "此处地形较复杂，跟随已暂停重试：可按 Tab 手动过，或在设置开启「F3 一键拉队友」");
        }
    }

    private void SubmitDualWithEpochGuard(long expectedEpoch, GamepadState p1, GamepadState p2)
    {
        try
        {
            lock (_sinkLock)
            {
                if (Volatile.Read(ref _resetEpoch) != expectedEpoch)
                    return;

                _sink.SubmitState(PlayerSlot.Player1, p1);
                if (Volatile.Read(ref _resetEpoch) != expectedEpoch)
                    return;

                _sink.SubmitState(PlayerSlot.Player2, p2);
            }
        }
        catch (Exception ex)
        {
            HandleSinkOutputFailure(ex);
        }
    }

    private void HandleSinkOutputFailure(Exception ex)
    {
        bool soundEnabled;
        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            _isCapturing = false;
            ClearLiveInputsNoLock();
            ClearDualLiveInputsNoLock(clearWaitRelease: true);
            _followController.Reset();
            _lastFollowerMoving = false;
            IncrementResetEpochAndZeroSnapshotsNoLock();
        }

        try
        {
            lock (_sinkLock)
            {
                _sink.ResetAllToNeutral();
            }
        }
        catch { }

        AudioFeedback.Play(AudioFeedback.Cue.CapturePaused, soundEnabled);
        StatusNotification?.Invoke($"虚拟手柄输出异常，已归零并暂停接管：{ex.Message}");
    }

    private int GetDesiredPadCountNoLock()
        => _settings.OperatingMode == OperatingMode.RemoteCoop && _settings.RemoteCoopSingleGamepad ? 1 : 2;

    private void SyncActiveGamepadCountSafe(int desiredCount)
    {
        try
        {
            lock (_sinkLock)
            {
                _sink.SetActiveGamepadCount(desiredCount);
            }
        }
        catch { }
    }

    private void ResetSinkNeutralSafe()
    {
        try
        {
            lock (_sinkLock)
            {
                _sink.ResetAllToNeutral();
            }
        }
        catch { }
    }

    public RouterTelemetrySnapshot GetTelemetrySnapshot()
    {
        OperatingMode opMode;
        lock (_stateLock) opMode = _settings.OperatingMode;

        var worldSnap = opMode == OperatingMode.SinglePlayerSwitch
            ? _worldTracker.LatestSnapshot
            : WorldTrackingSnapshot.Unavailable(TrackingStatus.GameNotFound, "双人模式已停用内存追踪");

        lock (_stateLock)
        {
            bool waitingRelease = _dualWaitReleaseKeys[0].Count > 0
                               || _dualWaitReleaseKeys[1].Count > 0
                               || _dualWaitReleaseMouseButtons[0] != GamepadButtons.None
                               || _dualWaitReleaseMouseButtons[1] != GamepadButtons.None;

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
                new PlayerLockSnapshot(_lockedButtons[1], _lockedMove[1]),
                _settings.OperatingMode,
                _dualDevicesReady,
                waitingRelease,
                _dualStatusText,
                _sink.ActiveGamepadCount);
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

    private void ResetAllStateForModeSwitchNoLock()
    {
        _isCapturing = false;
        _isFollowEnabled = false;
        _lastFollowerMoving = false;
        _lastFollowBlocked = false;
        _followController.Reset();

        _lockedButtons[0] = GamepadButtons.None;
        _lockedButtons[1] = GamepadButtons.None;
        _lockedMove[0] = MoveDirections.None;
        _lockedMove[1] = MoveDirections.None;
        _unlockOnReleaseButtons[0] = GamepadButtons.None;
        _unlockOnReleaseButtons[1] = GamepadButtons.None;
        _unlockOnReleaseMove[0] = MoveDirections.None;
        _unlockOnReleaseMove[1] = MoveDirections.None;

        ClearLiveInputsNoLock();
        ClearDualLiveInputsNoLock(clearWaitRelease: true);
        IncrementResetEpochAndZeroSnapshotsNoLock();
    }

    private void IncrementResetEpochAndZeroSnapshotsNoLock()
    {
        Interlocked.Increment(ref _resetEpoch);
        _lastP1 = GamepadState.Neutral;
        _lastP2 = GamepadState.Neutral;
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

    private void MoveHeldDualToWaitReleaseNoLock()
    {
        for (int i = 0; i < 2; i++)
        {
            foreach (var k in _dualHeldKeys[i])
                _dualWaitReleaseKeys[i].Add(k);
            _dualWaitReleaseMouseButtons[i] |= _dualHeldMouseButtons[i];
        }
    }

    private void ClearDualLiveInputsNoLock(bool clearWaitRelease)
    {
        for (int i = 0; i < 2; i++)
        {
            _dualHeldKeys[i].Clear();
            _dualHeldMouseButtons[i] = GamepadButtons.None;
            _dualLatchedButtons[i] = GamepadButtons.None;
            _dualLatchedMove[i] = MoveDirections.None;
            if (clearWaitRelease)
            {
                _dualWaitReleaseKeys[i].Clear();
                _dualWaitReleaseMouseButtons[i] = GamepadButtons.None;
            }
        }
        ResetDualMouseAccumNoLock();
    }

    private void ResetMouseAccumNoLock()
    {
        Interlocked.Exchange(ref _accumMouseDx, 0);
        Interlocked.Exchange(ref _accumMouseDy, 0);
        _mouseConverter.Reset();
    }

    private void ResetDualMouseAccumNoLock()
    {
        Interlocked.Exchange(ref _dualMouseDx[0], 0);
        Interlocked.Exchange(ref _dualMouseDy[0], 0);
        Interlocked.Exchange(ref _dualMouseDx[1], 0);
        Interlocked.Exchange(ref _dualMouseDy[1], 0);
        _dualMouseConverters[0].Reset();
        _dualMouseConverters[1].Reset();
    }

    private void SyncWorldTrackerLifecycle(OperatingMode mode, bool loopRunning)
    {
        if (loopRunning && mode == OperatingMode.SinglePlayerSwitch)
        {
            _worldTracker.Start();
        }
        else
        {
            _worldTracker.SetHighFrequency(false);
            _worldTracker.Stop();
        }
    }

    private void PumpLoop(CancellationToken token)
    {
        _ = NativeMethods.timeBeginPeriod(1);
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
            _ = NativeMethods.timeEndPeriod(1);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopLoop();
    }
}

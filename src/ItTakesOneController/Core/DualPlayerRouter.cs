using System.Diagnostics;
using ItTakesOneController.Config;

namespace ItTakesOneController.Core;

/// <summary>
/// 单人双柄核心状态路由引擎（含单人通关辅助增强包 v2.0）：
/// - 瞬切模式（P1 ↔ P2）
/// - 长按锁键切人（C）与高频连发锁键切人（V，专治 QTE / 连射 / 拉绳）
/// - 合体模式（F3：左手移控角色 A，右手鼠标瞄射角色 B，Tab 互换）
/// - 延迟镜像跟跑（F2：外置版自动跟随队友，复刻走位/跳/冲/抓钩）
/// - 双人同向同步（~）与左右镜像同步（F4）
/// - 动作录制与单次/循环回放（F6/F7/F8，外置版解谜助手）
/// - 一键双人 0ms 同步连招（G 同步互动 / B 同步跳砸 / H 双方互找）
/// - 副手方向键/小键盘独立微操（始终作用于非激活角色）
/// </summary>
public sealed class DualPlayerRouter : IDisposable
{
    private const GamepadButtons RightHandButtonsMask =
        GamepadButtons.RightTrigger | GamepadButtons.LeftTrigger | GamepadButtons.RightThumb;

    private readonly object _stateLock = new();
    private readonly IVirtualGamepadSink _sink;
    private readonly MouseToStickConverter _mouseConverter = new();
    private readonly DelayedFollowBuffer _followBuffer = new();
    private readonly ActionMacroRecorder _macroRecorder = new();
    private readonly SyncComboRunner _comboRunner = new();

    private AppSettings _settings;
    private ControlMode _mode = ControlMode.SinglePlayer1;
    private PlayerSlot _lastSinglePlayer = PlayerSlot.Player1;

    private bool _isCapturing;
    private bool _isGameWindowFocused;
    private bool _delayedFollowEnabled;
    private double _turboClock;

    // 物理按下的主手键与方向
    private GamepadButtons _physicalPrimaryButtons;
    private MoveDirections _physicalPrimaryMove;

    // 切人/锁键瞬间抑制“尚未松开的物理键”，防止切人瞬间误射或跳崖
    private GamepadButtons _suppressedPrimaryButtons;
    private MoveDirections _suppressedPrimaryMove;

    // 物理按下的副手键与方向（方向键/小键盘，始终控制另一名角色）
    private GamepadButtons _secondaryButtons;
    private MoveDirections _secondaryMove;

    // 每个角色的锁定状态（0=P1 科迪, 1=P2 小梅）：长按锁 + 连发锁 + 移动锁
    private readonly GamepadButtons[] _lockedHoldButtons = new GamepadButtons[2];
    private readonly GamepadButtons[] _lockedTurboButtons = new GamepadButtons[2];
    private readonly MoveDirections[] _lockedMove = new MoveDirections[2];

    // 切回已锁键角色后，若手动重按某个被锁键，松手时自动解除锁定
    private readonly GamepadButtons[] _unlockOnReleaseButtons = new GamepadButtons[2];
    private readonly MoveDirections[] _unlockOnReleaseMove = new MoveDirections[2];

    // 线程安全鼠标位移累积
    private int _accumMouseDx;
    private int _accumMouseDy;

    // 最近一帧输出快照（用于 UI 展示）
    private GamepadState _lastP1 = GamepadState.Neutral;
    private GamepadState _lastP2 = GamepadState.Neutral;

    private CancellationTokenSource? _loopCts;
    private Thread? _pumpThread;
    private bool _disposed;

    public event Action<string>? StatusNotification;

    public DualPlayerRouter(IVirtualGamepadSink sink, AppSettings settings)
    {
        _sink = sink;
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

    public bool DelayedFollowEnabled
    {
        get { lock (_stateLock) return _delayedFollowEnabled; }
    }

    public bool IsGameWindowFocused
    {
        get { lock (_stateLock) return _isGameWindowFocused; }
    }

    public void StartLoop()
    {
        if (_pumpThread is not null) return;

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
                _followBuffer.Reset();
                _comboRunner.Cancel();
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
                    _followBuffer.Reset();
                    _comboRunner.Cancel();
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

    /// <summary>瞬切角色：单控态 P1 ↔ P2；合体态互换左右手归属；同步态退回单控</summary>
    public void SwitchPlayer()
    {
        ControlMode newMode;
        bool soundEnabled;
        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            if (_mode == ControlMode.CombinedP1MoveP2Aim)
            {
                _mode = ControlMode.CombinedP2MoveP1Aim;
            }
            else if (_mode == ControlMode.CombinedP2MoveP1Aim)
            {
                _mode = ControlMode.CombinedP1MoveP2Aim;
            }
            else if (_mode is ControlMode.SyncBoth or ControlMode.MirrorSyncBoth)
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
            _followBuffer.Reset();
            ResetMouseAccumNoLock();
        }

        AudioFeedback.Play(
            newMode is ControlMode.SinglePlayer1 or ControlMode.CombinedP1MoveP2Aim
                ? AudioFeedback.Cue.SwitchToP1
                : AudioFeedback.Cue.SwitchToP2,
            soundEnabled);

        StatusNotification?.Invoke(newMode switch
        {
            ControlMode.SinglePlayer1 => "当前操控：P1 科迪",
            ControlMode.SinglePlayer2 => "当前操控：P2 小梅",
            ControlMode.CombinedP1MoveP2Aim => "合体互换：左手 P1 科迪走位 + 右手 P2 小梅瞄射",
            ControlMode.CombinedP2MoveP1Aim => "合体互换：左手 P2 小梅走位 + 右手 P1 科迪瞄射",
            _ => $"当前模式：{newMode}"
        });
    }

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
            _followBuffer.Reset();
            ResetMouseAccumNoLock();
        }

        AudioFeedback.Play(
            slot == PlayerSlot.Player1 ? AudioFeedback.Cue.SwitchToP1 : AudioFeedback.Cue.SwitchToP2,
            soundEnabled);
    }

    /// <summary>C 键：长按锁键并瞬切（持续按住当前动作/方向，立刻切控另一角色）</summary>
    public void LockCurrentAndSwitch() => LockCurrentAndSwitchInternal(asTurbo: false);

    /// <summary>V 键：高频连发锁键并瞬切（QTE 狂按/连射/打气挂机，立刻切控另一角色）</summary>
    public void TurboLockCurrentAndSwitch() => LockCurrentAndSwitchInternal(asTurbo: true);

    private void LockCurrentAndSwitchInternal(bool asTurbo)
    {
        string notice;
        AudioFeedback.Cue cue;
        bool soundEnabled;

        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            int currentIdx = GetPrimaryFocusIndexNoLock();
            int nextIdx = 1 - currentIdx;

            var activeBtns = _physicalPrimaryButtons & ~_suppressedPrimaryButtons;
            var activeMove = _physicalPrimaryMove & ~_suppressedPrimaryMove;

            if (activeBtns != GamepadButtons.None || activeMove != MoveDirections.None)
            {
                if (asTurbo)
                {
                    _lockedTurboButtons[currentIdx] |= activeBtns;
                    _lockedHoldButtons[currentIdx] &= ~activeBtns;
                }
                else
                {
                    _lockedHoldButtons[currentIdx] |= activeBtns;
                    _lockedTurboButtons[currentIdx] &= ~activeBtns;
                }

                _lockedMove[currentIdx] |= activeMove;
                _unlockOnReleaseButtons[currentIdx] &= ~activeBtns;
                _unlockOnReleaseMove[currentIdx] &= ~activeMove;

                _mode = nextIdx == 0 ? ControlMode.SinglePlayer1 : ControlMode.SinglePlayer2;
                _lastSinglePlayer = (PlayerSlot)nextIdx;
                _suppressedPrimaryButtons |= _physicalPrimaryButtons;
                _suppressedPrimaryMove |= _physicalPrimaryMove;
                _followBuffer.Reset();
                ResetMouseAccumNoLock();

                var lockSnap = new PlayerLockSnapshot(_lockedHoldButtons[currentIdx], _lockedTurboButtons[currentIdx], _lockedMove[currentIdx]);
                var fromName = currentIdx == 0 ? "P1 科迪" : "P2 小梅";
                var toName = nextIdx == 0 ? "P1 科迪" : "P2 小梅";
                notice = $"{(asTurbo ? "⚡连发锁定" : "🔒长按锁定")} {fromName} [{lockSnap.ToDisplayString()}] → 切换至 {toName}";
                cue = asTurbo ? AudioFeedback.Cue.TurboLockAndSwitch : AudioFeedback.Cue.LockAndSwitch;
            }
            else if (_lockedHoldButtons[currentIdx] != GamepadButtons.None
                  || _lockedTurboButtons[currentIdx] != GamepadButtons.None
                  || _lockedMove[currentIdx] != MoveDirections.None)
            {
                ClearSlotLocksNoLock(currentIdx);
                notice = $"已解除 {(currentIdx == 0 ? "P1 科迪" : "P2 小梅")} 的全部锁定";
                cue = AudioFeedback.Cue.UnlockAll;
            }
            else
            {
                _mode = nextIdx == 0 ? ControlMode.SinglePlayer1 : ControlMode.SinglePlayer2;
                _lastSinglePlayer = (PlayerSlot)nextIdx;
                _followBuffer.Reset();
                ResetMouseAccumNoLock();
                notice = $"无按住键，已直接切换至 {(nextIdx == 0 ? "P1 科迪" : "P2 小梅")}";
                cue = nextIdx == 0 ? AudioFeedback.Cue.SwitchToP1 : AudioFeedback.Cue.SwitchToP2;
            }
        }

        AudioFeedback.Play(cue, soundEnabled);
        StatusNotification?.Invoke(notice);
    }

    /// <summary>~ 键：开关双人同向同步模式（P1 + P2）</summary>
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

            _followBuffer.Reset();
            ResetMouseAccumNoLock();
        }

        AudioFeedback.Play(nowSync ? AudioFeedback.Cue.ToggleSyncOn : AudioFeedback.Cue.ToggleSyncOff, soundEnabled);
        StatusNotification?.Invoke(nowSync
            ? "已开启【双人同步模式】：一套键鼠同时操控 P1 + P2"
            : $"已退出同步，恢复单控：{(_lastSinglePlayer == PlayerSlot.Player1 ? "P1 科迪" : "P2 小梅")}");
    }

    /// <summary>F4 键：开关双人左右镜像同步模式（P2 左右方向与水平视角镜像反转）</summary>
    public void ToggleMirrorSyncMode()
    {
        bool nowMirror;
        bool soundEnabled;
        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            if (_mode == ControlMode.MirrorSyncBoth)
            {
                _mode = _lastSinglePlayer == PlayerSlot.Player1 ? ControlMode.SinglePlayer1 : ControlMode.SinglePlayer2;
                nowMirror = false;
            }
            else
            {
                _mode = ControlMode.MirrorSyncBoth;
                nowMirror = true;
            }

            _followBuffer.Reset();
            ResetMouseAccumNoLock();
        }

        AudioFeedback.Play(nowMirror ? AudioFeedback.Cue.AssistModeOn : AudioFeedback.Cue.AssistModeOff, soundEnabled);
        StatusNotification?.Invoke(nowMirror
            ? "已开启【左右镜像同步】：A/D 与水平视角反向同步（适合对称机关/划船）"
            : "已退出镜像同步，恢复单控");
    }

    /// <summary>F3 键：开关合体模式（左手 WASD+跳冲互动控角色 A，右手鼠标+左右键控角色 B 瞄射）</summary>
    public void ToggleCombinedMode()
    {
        bool nowCombined;
        ControlMode newMode;
        bool soundEnabled;
        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            if (_mode is ControlMode.CombinedP1MoveP2Aim or ControlMode.CombinedP2MoveP1Aim)
            {
                _mode = _lastSinglePlayer == PlayerSlot.Player1 ? ControlMode.SinglePlayer1 : ControlMode.SinglePlayer2;
                nowCombined = false;
            }
            else
            {
                _mode = _lastSinglePlayer == PlayerSlot.Player1
                    ? ControlMode.CombinedP1MoveP2Aim
                    : ControlMode.CombinedP2MoveP1Aim;
                nowCombined = true;
            }

            newMode = _mode;
            _followBuffer.Reset();
            ResetMouseAccumNoLock();
        }

        AudioFeedback.Play(nowCombined ? AudioFeedback.Cue.AssistModeOn : AudioFeedback.Cue.AssistModeOff, soundEnabled);
        StatusNotification?.Invoke(nowCombined
            ? (newMode == ControlMode.CombinedP1MoveP2Aim
                ? "⚡已开启【合体模式】：左手控 P1 走位 + 右手鼠标控 P2 瞄射（Tab 互换）"
                : "⚡已开启【合体模式】：左手控 P2 走位 + 右手鼠标控 P1 瞄射（Tab 互换）")
            : "已退出合体模式，恢复单人瞬切");
    }

    /// <summary>F2 键：开关延迟镜像跟跑（外置版 AI 自动跟随队友）</summary>
    public bool ToggleDelayedFollow()
    {
        bool nowEnabled;
        double delaySec;
        bool soundEnabled;
        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            delaySec = _settings.DelayedFollowSeconds;
            _delayedFollowEnabled = !_delayedFollowEnabled;
            nowEnabled = _delayedFollowEnabled;
            _followBuffer.Reset();

            // 开启跟跑时，如果当前在同步/合体模式，自动切回单控以便明确领跑者
            if (nowEnabled && _mode is not ControlMode.SinglePlayer1 and not ControlMode.SinglePlayer2)
            {
                _mode = _lastSinglePlayer == PlayerSlot.Player1 ? ControlMode.SinglePlayer1 : ControlMode.SinglePlayer2;
            }
        }

        AudioFeedback.Play(nowEnabled ? AudioFeedback.Cue.AssistModeOn : AudioFeedback.Cue.AssistModeOff, soundEnabled);
        StatusNotification?.Invoke(nowEnabled
            ? $"👣已开启【延迟跟跑】：副角色延迟 {delaySec:F2}s 自动复刻你的移动/跳/冲/抓钩"
            : "已关闭延迟跟跑");
        return nowEnabled;
    }

    /// <summary>F6 键：开始 / 停止录制当前角色动作宏</summary>
    public void ToggleMacroRecording()
    {
        bool nowRecording;
        double duration;
        int frames;
        bool soundEnabled;
        PlayerSlot slot;
        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            slot = (PlayerSlot)GetPrimaryFocusIndexNoLock();
            if (_macroRecorder.IsRecording)
            {
                _macroRecorder.StopRecording();
                nowRecording = false;
            }
            else
            {
                _macroRecorder.StartRecording(slot);
                nowRecording = true;
            }

            duration = _macroRecorder.RecordedDurationSeconds;
            frames = _macroRecorder.FrameCount;
        }

        AudioFeedback.Play(nowRecording ? AudioFeedback.Cue.MacroRecordStart : AudioFeedback.Cue.MacroRecordStop, soundEnabled);
        StatusNotification?.Invoke(nowRecording
            ? $"⏺ 开始录制 {(slot == PlayerSlot.Player1 ? "P1 科迪" : "P2 小梅")} 动作（再次按 F6 停止，最长 30 秒）"
            : $"⏹ 录制完成：{duration:F1}s（{frames} 帧），切人后按 F7 单次 / F8 循环回放给另一角色");
    }

    /// <summary>F7 / F8 键：单次或循环回放动作宏给“非当前激活角色”</summary>
    public void ToggleMacroPlayback(bool loop)
    {
        string notice;
        AudioFeedback.Cue cue;
        bool soundEnabled;

        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            if (_macroRecorder.IsPlaying && _macroRecorder.IsLooping == loop)
            {
                _macroRecorder.StopPlayback();
                notice = "已停止动作宏回放";
                cue = AudioFeedback.Cue.UnlockAll;
            }
            else
            {
                int inactiveIdx = 1 - GetPrimaryFocusIndexNoLock();
                var target = (PlayerSlot)inactiveIdx;
                if (_macroRecorder.StartPlayback(target, loop))
                {
                    notice = $"{(loop ? "🔁 循环" : "▶ 单次")}回放动作宏 → {(target == PlayerSlot.Player1 ? "P1 科迪" : "P2 小梅")}（再按或按 R 停止）";
                    cue = AudioFeedback.Cue.MacroPlay;
                }
                else
                {
                    notice = "尚未录制动作宏：请先按 F6 录制一段操作";
                    cue = AudioFeedback.Cue.UnlockAll;
                }
            }
        }

        AudioFeedback.Play(cue, soundEnabled);
        StatusNotification?.Invoke(notice);
    }

    /// <summary>G / B / H 键：触发双柄 0ms 精确同步小连招</summary>
    public void TriggerSyncCombo(SyncComboKind kind)
    {
        bool soundEnabled;
        string name;
        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            _comboRunner.Trigger(kind);
            name = _comboRunner.ActiveComboName ?? kind.ToString();
        }

        AudioFeedback.Play(AudioFeedback.Cue.SyncCombo, soundEnabled);
        StatusNotification?.Invoke($"⚡触发双人 0ms {name}");
    }

    /// <summary>R 键：一键清空 P1/P2 全部长按锁、连发锁，并停止动作宏回放</summary>
    public void ClearAllLocks()
    {
        bool hadAny;
        bool soundEnabled;
        lock (_stateLock)
        {
            soundEnabled = _settings.EnableSoundFeedback;
            hadAny = _lockedHoldButtons[0] != GamepadButtons.None || _lockedTurboButtons[0] != GamepadButtons.None || _lockedMove[0] != MoveDirections.None
                  || _lockedHoldButtons[1] != GamepadButtons.None || _lockedTurboButtons[1] != GamepadButtons.None || _lockedMove[1] != MoveDirections.None
                  || _macroRecorder.IsPlaying;

            ClearSlotLocksNoLock(0);
            ClearSlotLocksNoLock(1);
            _macroRecorder.StopPlayback();
            _comboRunner.Cancel();
        }

        if (hadAny)
        {
            AudioFeedback.Play(AudioFeedback.Cue.UnlockAll, soundEnabled);
            StatusNotification?.Invoke("已清空全部长按/连发锁键并停止宏回放");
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
                    MarkUnlockOnReleaseIfLockedNoLock(button);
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
                    MarkMoveUnlockOnReleaseIfLockedNoLock(dir);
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
        if (dtSeconds <= 0.0001) dtSeconds = 0.005;
        int dx = Interlocked.Exchange(ref _accumMouseDx, 0);
        int dy = Interlocked.Exchange(ref _accumMouseDy, 0);

        GamepadState p1;
        GamepadState p2;

        lock (_stateLock)
        {
            if (!_isCapturing)
            {
                _mouseConverter.Reset();
                return;
            }

            _turboClock += dtSeconds;
            double turboPeriod = 1.0 / Math.Clamp(_settings.TurboFrequencyHz, 5.0, 20.0);
            bool turboPulseHigh = (_turboClock % turboPeriod) < (turboPeriod * 0.5);

            var activePrimaryBtns = _physicalPrimaryButtons & ~_suppressedPrimaryButtons;
            var activePrimaryMove = _physicalPrimaryMove & ~_suppressedPrimaryMove;

            // 录制当前角色主输入（如果正在录制）
            if (_macroRecorder.IsRecording)
            {
                _macroRecorder.RecordFrame(dtSeconds, activePrimaryMove, activePrimaryBtns);
            }

            // 推进动作宏回放与同步小连招
            var macroOut = _macroRecorder.StepPlayback(dtSeconds);
            var syncComboBtns = _comboRunner.Step(dtSeconds);

            // 推进延迟镜像跟跑（仅单控模式生效）
            bool followActive = _delayedFollowEnabled && (_mode is ControlMode.SinglePlayer1 or ControlMode.SinglePlayer2);
            MoveDirections followMove = MoveDirections.None;
            GamepadButtons followBtns = GamepadButtons.None;
            if (followActive)
            {
                (followMove, followBtns) = _followBuffer.Step(dtSeconds, _settings.DelayedFollowSeconds, activePrimaryMove, activePrimaryBtns);
            }

            // 判断当前是否处于右键瞄准状态（用于自动降敏）
            bool isAiming = activePrimaryBtns.HasFlag(GamepadButtons.LeftTrigger)
                || (_mode == ControlMode.SinglePlayer1 && _lockedHoldButtons[0].HasFlag(GamepadButtons.LeftTrigger))
                || (_mode == ControlMode.SinglePlayer2 && _lockedHoldButtons[1].HasFlag(GamepadButtons.LeftTrigger))
                || (_mode == ControlMode.CombinedP1MoveP2Aim && _lockedHoldButtons[1].HasFlag(GamepadButtons.LeftTrigger))
                || (_mode == ControlMode.CombinedP2MoveP1Aim && _lockedHoldButtons[0].HasFlag(GamepadButtons.LeftTrigger));

            var (rx, ry) = _mouseConverter.Update(dx, dy, dtSeconds, _settings, isAiming);

            p1 = BuildPlayerStateNoLock(PlayerSlot.Player1, activePrimaryBtns, activePrimaryMove, rx, ry, turboPulseHigh, followActive, followMove, followBtns, macroOut, syncComboBtns);
            p2 = BuildPlayerStateNoLock(PlayerSlot.Player2, activePrimaryBtns, activePrimaryMove, rx, ry, turboPulseHigh, followActive, followMove, followBtns, macroOut, syncComboBtns);

            _lastP1 = p1;
            _lastP2 = p2;
        }

        _sink.SubmitState(PlayerSlot.Player1, p1);
        _sink.SubmitState(PlayerSlot.Player2, p2);
    }

    public RouterTelemetrySnapshot GetTelemetrySnapshot()
    {
        lock (_stateLock)
        {
            return new RouterTelemetrySnapshot(
                _isCapturing,
                _isGameWindowFocused,
                _mode,
                _delayedFollowEnabled,
                _settings.DelayedFollowSeconds,
                _comboRunner.ActiveComboName,
                _macroRecorder.GetSnapshot(),
                _lastP1,
                _lastP2,
                new PlayerLockSnapshot(_lockedHoldButtons[0], _lockedTurboButtons[0], _lockedMove[0]),
                new PlayerLockSnapshot(_lockedHoldButtons[1], _lockedTurboButtons[1], _lockedMove[1]));
        }
    }

    private GamepadState BuildPlayerStateNoLock(
        PlayerSlot slot,
        GamepadButtons activePrimaryBtns,
        MoveDirections activePrimaryMove,
        short rightStickX,
        short rightStickY,
        bool turboPulseHigh,
        bool followActive,
        MoveDirections followMove,
        GamepadButtons followBtns,
        (bool Active, PlayerSlot Slot, MoveDirections Move, GamepadButtons Buttons) macroOut,
        GamepadButtons syncComboBtns)
    {
        int idx = (int)slot;

        // 1. 锁键层（长按锁 + 连发脉冲锁 + 移动锁）
        GamepadButtons btns = _lockedHoldButtons[idx];
        if (turboPulseHigh)
            btns |= _lockedTurboButtons[idx];
        MoveDirections move = _lockedMove[idx];

        short rx = 0;
        short ry = 0;

        // 2. 主手模式路由
        switch (_mode)
        {
            case ControlMode.SinglePlayer1:
            case ControlMode.SinglePlayer2:
            {
                bool isLeader = (_mode == ControlMode.SinglePlayer1 && slot == PlayerSlot.Player1)
                             || (_mode == ControlMode.SinglePlayer2 && slot == PlayerSlot.Player2);
                if (isLeader)
                {
                    btns |= activePrimaryBtns;
                    move |= activePrimaryMove;
                    rx = rightStickX;
                    ry = rightStickY;
                }
                else
                {
                    if (followActive)
                    {
                        move |= followMove;
                        btns |= followBtns;
                    }
                    if (_settings.EnableSecondaryMicroControl)
                    {
                        btns |= _secondaryButtons;
                        move |= _secondaryMove;
                    }
                }
                break;
            }

            case ControlMode.SyncBoth:
                btns |= activePrimaryBtns;
                move |= activePrimaryMove;
                rx = rightStickX;
                ry = rightStickY;
                break;

            case ControlMode.MirrorSyncBoth:
                btns |= activePrimaryBtns;
                if (slot == PlayerSlot.Player1)
                {
                    move |= activePrimaryMove;
                    rx = rightStickX;
                    ry = rightStickY;
                }
                else
                {
                    move |= MirrorHorizontal(activePrimaryMove);
                    rx = rightStickX == short.MinValue ? short.MaxValue : (short)-rightStickX;
                    ry = rightStickY;
                }
                break;

            case ControlMode.CombinedP1MoveP2Aim:
            case ControlMode.CombinedP2MoveP1Aim:
            {
                bool isMoveSlot = (_mode == ControlMode.CombinedP1MoveP2Aim && slot == PlayerSlot.Player1)
                               || (_mode == ControlMode.CombinedP2MoveP1Aim && slot == PlayerSlot.Player2);
                if (isMoveSlot)
                {
                    // 左手：WASD 移动 + 跳跃/冲刺/蹲砸/互动/抓钩/LB/L3/Start
                    move |= activePrimaryMove;
                    btns |= activePrimaryBtns & ~RightHandButtonsMask;
                }
                else
                {
                    // 右手：鼠标视角 + 左键主技(RT) / 右键瞄准(LT) / 中键找队友(R3)
                    btns |= activePrimaryBtns & RightHandButtonsMask;
                    rx = rightStickX;
                    ry = rightStickY;
                    if (_settings.EnableSecondaryMicroControl)
                    {
                        move |= _secondaryMove;
                        btns |= _secondaryButtons;
                    }
                }
                break;
            }
        }

        // 3. 叠加动作宏回放（作用于目标角色）
        if (macroOut.Active && macroOut.Slot == slot)
        {
            move |= macroOut.Move;
            btns |= macroOut.Buttons;
        }

        // 4. 叠加双人 0ms 同步小连招（同时作用于 P1 和 P2）
        btns |= syncComboBtns;

        var (lx, ly) = MoveToLeftStick(move);
        byte lt = btns.HasFlag(GamepadButtons.LeftTrigger) ? (byte)255 : (byte)0;
        byte rt = btns.HasFlag(GamepadButtons.RightTrigger) ? (byte)255 : (byte)0;

        return new GamepadState(lx, ly, rx, ry, lt, rt, btns);
    }

    private static MoveDirections MirrorHorizontal(MoveDirections move)
    {
        MoveDirections result = move & (MoveDirections.Up | MoveDirections.Down);
        if (move.HasFlag(MoveDirections.Left)) result |= MoveDirections.Right;
        if (move.HasFlag(MoveDirections.Right)) result |= MoveDirections.Left;
        return result;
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

    private int GetPrimaryFocusIndexNoLock() => _mode switch
    {
        ControlMode.SinglePlayer1 => 0,
        ControlMode.SinglePlayer2 => 1,
        ControlMode.CombinedP1MoveP2Aim => 0,
        ControlMode.CombinedP2MoveP1Aim => 1,
        _ => (int)_lastSinglePlayer
    };

    private void ClearSlotLocksNoLock(int idx)
    {
        _lockedHoldButtons[idx] = GamepadButtons.None;
        _lockedTurboButtons[idx] = GamepadButtons.None;
        _lockedMove[idx] = MoveDirections.None;
        _unlockOnReleaseButtons[idx] = GamepadButtons.None;
        _unlockOnReleaseMove[idx] = MoveDirections.None;
    }

    private void MarkUnlockOnReleaseIfLockedNoLock(GamepadButtons button)
    {
        ForEachPrimarySlotNoLock(idx =>
        {
            if (_lockedHoldButtons[idx].HasFlag(button) || _lockedTurboButtons[idx].HasFlag(button))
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
                _lockedHoldButtons[idx] &= ~button;
                _lockedTurboButtons[idx] &= ~button;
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
        if (_mode is ControlMode.SinglePlayer1 or ControlMode.SyncBoth or ControlMode.MirrorSyncBoth or ControlMode.CombinedP1MoveP2Aim)
            action(0);
        if (_mode is ControlMode.SinglePlayer2 or ControlMode.SyncBoth or ControlMode.MirrorSyncBoth or ControlMode.CombinedP2MoveP1Aim)
            action(1);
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

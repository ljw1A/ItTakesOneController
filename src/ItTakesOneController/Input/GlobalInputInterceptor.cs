using System.Diagnostics;
using System.Runtime.InteropServices;
using ItTakesOneController.Config;
using ItTakesOneController.Core;

namespace ItTakesOneController.Input;

public readonly record struct DualPreviewActivity(
    MoveDirections P1Move,
    GamepadButtons P1Buttons,
    bool P1MouseMovedRecently,
    MoveDirections P2Move,
    GamepadButtons P2Buttons,
    bool P2MouseMovedRecently);

public readonly record struct RemoteCoopActivity(
    MoveDirections LocalMove,
    GamepadButtons LocalButtons,
    bool LocalMouseMovedRecently,
    bool LocalActiveRecently,
    bool RemoteInjectedRecently,
    long LocalPhysicalEvents,
    long RemoteInjectedEvents);

/// <summary>
/// 全局底层键鼠拦截与统一 Raw Input 协调器：
/// 1. 单窗口统一注册 Raw Input（键盘 + 鼠标，RIDEV_INPUTSINK | RIDEV_DEVNOTIFY）并处理热插拔；
/// 2. 单人模式（默认）：完整保留原有 WH_KEYBOARD_LL + WH_MOUSE_LL / Raw Input 行为；
/// 3. 双人双键鼠模式：
///    - 所有玩家游戏输入严格只从 Raw Input (hDevice) 按绑定槽位进入 DualPlayerRouter，绝不与低级钩子重复上报；
///    - WH_MOUSE_LL 在前台接管时拦截传统鼠标移动（锁光标）与点击，同时 Raw Input 仍可按物理鼠标分别上报位移与按键；
///    - WH_KEYBOARD_LL 在双人模式仅处理全局热键（F12/F10/Esc/左Alt/Ctrl+Alt+F12），对游戏按键透传以保证 Raw Input 键盘事件不丢失；
///    - 支持配对模式（不向手柄发动作）、预览模式（仅本窗口在双人页前台展示槽位活动，不保存键入内容）以及失焦/断线即时归零。
/// </summary>
public sealed class GlobalInputInterceptor : IDisposable
{
    private static readonly (int Vk, ScanKey Key)[] MappedDualKeyboardVks =
    [
        (0x57, ScanKey.W),
        (0x53, ScanKey.S),
        (0x41, ScanKey.A),
        (0x44, ScanKey.D),
        (0x20, ScanKey.Space),
        (0x0D, ScanKey.Enter),
        (0x08, ScanKey.Backspace),
        (0xA0, ScanKey.LeftShift),
        (0xA2, ScanKey.LeftCtrl),
        (0x51, ScanKey.Q),
        (0x45, ScanKey.E),
        (0x46, ScanKey.F),
        (0x47, ScanKey.G),
        (0x14, ScanKey.CapsLock),
        (0x50, ScanKey.P)
    ];

    private readonly DualPlayerRouter _router;
    private readonly RawInputDeviceManager _rawDevices = new();
    private readonly DualDeviceBinder _binder = new();
    private readonly uint _ownProcessId;

    private IntPtr _cachedFgHwnd = IntPtr.Zero;
    private string _cachedFgProcessName = string.Empty;
    private uint _cachedFgPid;
    private bool _lastFocusedMatched;

    private NativeMethods.LowLevelHookProc? _keyboardProc;
    private NativeMethods.LowLevelHookProc? _mouseProc;
    private IntPtr _keyboardHook = IntPtr.Zero;
    private IntPtr _mouseHook = IntPtr.Zero;

    private readonly HashSet<uint> _downHotkeyIds = [];
    // 位 0..4 = Left, Right, Middle, X1, X2；记录按下时放行给桌面的鼠标键，确保松开时成对放行不粘键
    private int _passedMouseButtonsMask;
    // 远程同乐模式下记录按下时放行给桌面的本地物理键，确保松开时成对放行不卡键
    private readonly HashSet<ScanKey> _passedRemoteKeys = [];
    private bool _disposed;
    private bool _leftAltTempFreeMouse;

    // 锚定光标位置（屏幕中央，远离边界避免钳位）
    private int _anchorX;
    private int _anchorY;
    private bool _hasAnchor;
    private long _lastRecenterTick;

    // 双人预览态（仅在双人配置页前台时更新，不存储原始键入文本）
    private readonly object _previewLock = new();
    private readonly HashSet<ScanKey>[] _previewKeys = [[], []];
    private readonly GamepadButtons[] _previewMouseButtons = new GamepadButtons[2];
    private readonly long[] _previewMouseMoveTick = new long[2];

    // 远程串流同乐通道自检计数与最近活动时间戳（只记录脉冲，绝不记录键入内容）
    private long _remoteLocalPhysicalEvents;
    private long _remoteInjectedEvents;
    private long _lastRemoteLocalTick;
    private long _lastRemoteInjectedTick;

    // 实时诊断信息（双人模式仅记录槽位与隔离状态，绝不保存原始键入内容）
    private volatile string _lastDiagnostic = "等待输入事件...";
    private long _dualRawKeyboardPackets;
    private long _dualRawMousePackets;
    private long _dualHookMouseBlocked;
    private int _rebindCapturingFlag; // 0=idle, 1=capturing next key/mouse input
    private ScanKey _swallowRebindKeyUp;
    private int _swallowRebindMouseUpBit = -1;

    public string LastDiagnostic => _lastDiagnostic;
    public string CurrentForegroundProcess => _cachedFgProcessName;
    public RawInputDeviceManager RawDevices => _rawDevices;
    public DualDeviceBinder Binder => _binder;
    public bool IsRawInputRegistered => _rawDevices.IsRegistered;
    public bool IsCapturingRebind => Volatile.Read(ref _rebindCapturingFlag) != 0;
    public long DualRawKeyboardPackets => Interlocked.Read(ref _dualRawKeyboardPackets);
    public long DualRawMousePackets => Interlocked.Read(ref _dualRawMousePackets);
    public long DualHookMouseBlocked => Interlocked.Read(ref _dualHookMouseBlocked);

    /// <summary>主窗口位于「本机双键」且前台时设为 true，仅用于界面内即时验证四设备归属预览。</summary>
    public volatile bool IsDualPreviewEnabled;

    /// <summary>主窗口位于「远程串流」且前台时设为 true，用于展示本地物理与远端注入通道活动预览。</summary>
    public volatile bool IsRemotePreviewEnabled;

    /// <summary>配对期间用于忽略用户点击「取消配对」按钮的那次左键。</summary>
    public Func<bool>? ShouldIgnorePairingMouseClick { get; set; }

    /// <summary>自定义改键录入期间：仅当鼠标位于当前闪烁键帽上点击左键时，才把该次左键录入为「鼠标左键」。</summary>
    public Func<bool>? ShouldAcceptRebindLeftClick { get; set; }

    public event Action? ToggleHudRequested;
    public event Action? EmergencyExitRequested;
    public event Action<DualBindingSnapshot>? DualBindingChanged;
    public event Action<PairingFeedback>? PairingFeedbackReceived;
    public event Action<InputBind>? RebindInputCaptured;
    public event Action? RebindCancelled;

    public GlobalInputInterceptor(DualPlayerRouter router)
    {
        _router = router;
        _ownProcessId = (uint)Environment.ProcessId;

        _binder.LoadFromSettings(_router.Settings);
        _rawDevices.DevicesChanged += OnRawDevicesChanged;
        _rawDevices.KeyboardInputReceived += OnRawKeyboardPacket;
        _rawDevices.MouseInputReceived += OnRawMousePacket;
    }

    public void Install(IntPtr messageWindowHandle)
    {
        if (_keyboardHook != IntPtr.Zero) return;

        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        IntPtr hModule = NativeMethods.GetModuleHandle(curModule?.ModuleName);

        _keyboardProc = KeyboardHookCallback;
        _mouseProc = MouseHookCallback;

        _keyboardHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _keyboardProc, hModule, 0);
        _mouseHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseProc, hModule, 0);

        if (_keyboardHook == IntPtr.Zero || _mouseHook == IntPtr.Zero)
        {
            Uninstall();
            throw new InvalidOperationException("安装 Windows 全局键鼠钩子失败，请尝试以管理员身份运行。");
        }

        _rawDevices.Register(messageWindowHandle);
        SyncDualBindingState();
        UpdateAnchorCenter();
    }

    public void Uninstall()
    {
        _rawDevices.Unregister();

        if (_keyboardHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }

        if (_mouseHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }

        _hasAnchor = false;
        _leftAltTempFreeMouse = false;
        _passedMouseButtonsMask = 0;
        ClearPreviewState();
    }

    public void ProcessRawInputMessage(IntPtr lParam)
    {
        _rawDevices.ProcessRawInputMessage(lParam);
    }

    public void ProcessRawDeviceChangeMessage(IntPtr wParam, IntPtr lParam)
    {
        _rawDevices.ProcessDeviceChangeMessage(wParam, lParam);
    }

    public void ReloadBindingsFromSettings(AppSettings settings)
    {
        _binder.LoadFromSettings(settings);
        SyncDualBindingState();
    }

    public void SyncDualBindingState()
    {
        var snap = _binder.GetSnapshot();
        _router.SetDualDeviceStatus(snap.AllReady, snap.SummaryText);
        DualBindingChanged?.Invoke(snap);
    }

    public void StartFullDualPairing()
    {
        _router.SetCapturing(false);
        _hasAnchor = false;
        ClearPreviewState();
        _rawDevices.Rescan();
        _binder.StartFullPairing();
        SyncDualBindingState();
    }

    public void StartSingleDualPairing(DualBindingSlot slot)
    {
        _router.SetCapturing(false);
        _hasAnchor = false;
        ClearPreviewState();
        _rawDevices.Rescan();
        _binder.StartSingleSlotPairing(slot);
        SyncDualBindingState();
    }

    public void CancelDualPairing()
    {
        _binder.CancelPairing();
        SyncDualBindingState();
    }

    public void StartRebindCapture()
    {
        _router.SetCapturing(false);
        _hasAnchor = false;
        _swallowRebindKeyUp = default;
        _swallowRebindMouseUpBit = -1;
        Volatile.Write(ref _rebindCapturingFlag, 1);
    }

    public void CancelRebindCapture()
    {
        Volatile.Write(ref _rebindCapturingFlag, 0);
        _swallowRebindKeyUp = default;
        _swallowRebindMouseUpBit = -1;
    }

    private bool TryCompleteRebindKey(ScanKey key)
    {
        if (Interlocked.CompareExchange(ref _rebindCapturingFlag, 0, 1) != 1)
            return false;

        _swallowRebindKeyUp = key;
        if (key == ScanKey.Esc)
        {
            RebindCancelled?.Invoke();
        }
        else
        {
            RebindInputCaptured?.Invoke(InputBind.FromKey(key));
        }
        return true;
    }

    private bool TryCompleteRebindMouse(MouseButtonId mouseButton, int bit)
    {
        if (Interlocked.CompareExchange(ref _rebindCapturingFlag, 0, 1) != 1)
            return false;

        _swallowRebindMouseUpBit = bit;
        RebindInputCaptured?.Invoke(InputBind.FromMouse(mouseButton));
        return true;
    }

    public void SwapDualPlayers(AppSettings settings)
    {
        _router.SetCapturing(false);
        _hasAnchor = false;
        ClearPreviewState();
        _binder.SwapPlayers();
        _binder.WriteToSettings(settings);
        SyncDualBindingState();
    }

    public void SwapDualKeyboards(AppSettings settings)
    {
        _router.SetCapturing(false);
        _hasAnchor = false;
        ClearPreviewState();
        _binder.SwapKeyboards();
        _binder.WriteToSettings(settings);
        SyncDualBindingState();
    }

    public void SwapDualMice(AppSettings settings)
    {
        _router.SetCapturing(false);
        _hasAnchor = false;
        ClearPreviewState();
        _binder.SwapMice();
        _binder.WriteToSettings(settings);
        SyncDualBindingState();
    }

    public void ClearDualBindings(AppSettings settings)
    {
        _router.SetCapturing(false);
        _hasAnchor = false;
        ClearPreviewState();
        _binder.ClearAllBindings();
        _binder.WriteToSettings(settings);
        SyncDualBindingState();
    }

    /// <summary>供 UI 定时器低频调用，确保鼠标点任务栏/外部切窗失焦时也能在 33ms 内即时归零双柄。</summary>
    public void RefreshForegroundFocus()
    {
        _ = ShouldInterceptGameplayInputs();
    }

    /// <summary>
    /// 兜底处理本窗口前台时的全局热键：
    /// Windows 在进程注册 Raw Input 键盘且自身窗口前台时可能跳过 WH_KEYBOARD_LL，
    /// 若 WH_KEYBOARD_LL 已处理则会吞掉该键不进入 ProcessCmdKey，二者绝不重复触发。
    /// </summary>
    public bool HandleOwnWindowHotkeyFallback(Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Alt | Keys.F12))
        {
            EmergencyExitRequested?.Invoke();
            return true;
        }

        if (keyData == Keys.F12)
        {
            TriggerToggleCapturing();
            return true;
        }

        if (keyData == Keys.F10)
        {
            ToggleHudRequested?.Invoke();
            return true;
        }

        return false;
    }

    public DualPreviewActivity GetDualPreviewActivity()
    {
        long now = Environment.TickCount64;
        lock (_previewLock)
        {
            var (p1Move, p1Btns) = ComputePreviewForSlotNoLock(0);
            var (p2Move, p2Btns) = ComputePreviewForSlotNoLock(1);
            return new DualPreviewActivity(
                p1Move,
                p1Btns,
                now - _previewMouseMoveTick[0] <= 260,
                p2Move,
                p2Btns,
                now - _previewMouseMoveTick[1] <= 260);
        }
    }

    public RemoteCoopActivity GetRemoteCoopActivity()
    {
        long now = Environment.TickCount64;
        MoveDirections localMove;
        GamepadButtons localBtns;
        bool mouseMoved;
        lock (_previewLock)
        {
            (localMove, localBtns) = ComputePreviewForSlotNoLock(0);
            mouseMoved = now - _previewMouseMoveTick[0] <= 260;
        }

        long lastLocal = Volatile.Read(ref _lastRemoteLocalTick);
        long lastInjected = Volatile.Read(ref _lastRemoteInjectedTick);
        return new RemoteCoopActivity(
            localMove,
            localBtns,
            mouseMoved,
            lastLocal != 0 && now - lastLocal <= 1500,
            lastInjected != 0 && now - lastInjected <= 1500,
            Interlocked.Read(ref _remoteLocalPhysicalEvents),
            Interlocked.Read(ref _remoteInjectedEvents));
    }

    public void ResetRemoteCoopTelemetry()
    {
        Interlocked.Exchange(ref _remoteLocalPhysicalEvents, 0);
        Interlocked.Exchange(ref _remoteInjectedEvents, 0);
        Volatile.Write(ref _lastRemoteLocalTick, 0);
        Volatile.Write(ref _lastRemoteInjectedTick, 0);
        _passedRemoteKeys.Clear();
        ClearPreviewState();
    }

    public void ClearPreviewState()
    {
        lock (_previewLock)
        {
            _previewKeys[0].Clear();
            _previewKeys[1].Clear();
            _previewMouseButtons[0] = GamepadButtons.None;
            _previewMouseButtons[1] = GamepadButtons.None;
            _previewMouseMoveTick[0] = 0;
            _previewMouseMoveTick[1] = 0;
        }
    }

    private (MoveDirections Move, GamepadButtons Buttons) ComputePreviewForSlotNoLock(int idx)
    {
        MoveDirections move = MoveDirections.None;
        GamepadButtons btns = _previewMouseButtons[idx];
        foreach (var k in _previewKeys[idx])
        {
            if (_router.TryMapGameplayKey(k, out var kd, out var kb))
            {
                move |= kd;
                btns |= kb;
            }
        }
        return (move, btns);
    }

    private void OnRawDevicesChanged(IReadOnlyList<RawDeviceInfo> devices)
    {
        var newlyDisconnected = _binder.UpdateConnectedDevices(devices);
        var snap = _binder.GetSnapshot();
        _router.SetDualDeviceStatus(snap.AllReady, snap.SummaryText);

        if (_router.IsDualKbmMode && newlyDisconnected.Count > 0)
        {
            _hasAnchor = false;
            ClearPreviewState();
            string names = string.Join("、", newlyDisconnected.Select(DualDeviceBinder.SlotDisplayName));
            string msg = $"检测到绑定设备断开：{names}，已立即归零双柄并暂停接管（不会自动换绑，请插回原设备或重新配对）。";
            _router.OnDualDeviceDisconnected(msg);
            _lastDiagnostic = msg;
        }

        DualBindingChanged?.Invoke(snap);
    }

    private void OnRawKeyboardPacket(RawKeyboardPacket pkt)
    {
        // 0. 自定义改键录入期间（自身窗口前台时 Windows 可能跳过 WH_KEYBOARD_LL，由 Raw Input 兜底精准采集扫描码）
        if (IsCapturingRebind)
        {
            if (pkt.IsDown && IsOwnAppForeground())
            {
                TryCompleteRebindKey(pkt.Key);
            }
            return;
        }

        // 1. 显式配对期间：仅识别设备，绝不向手柄发动作
        if (_binder.IsPairing)
        {
            if (pkt.IsDown)
            {
                var fb = _binder.HandlePairingKeyDown(pkt.Device, pkt.Key);
                PairingFeedbackReceived?.Invoke(fb);
                SyncDualBindingState();
            }
            return;
        }

        // 2. 非双人模式：单人模式继续使用 WH_KEYBOARD_LL
        if (!_router.IsDualKbmMode) return;

        if (!_binder.TryResolveKeyboardSlot(pkt.Device.Handle, pkt.Device.DeviceId, out var slot))
            return;

        // 3. 目标游戏前台接管期：严格按设备槽位独立路由
        if (ShouldInterceptGameplayInputs() && !_leftAltTempFreeMouse)
        {
            Interlocked.Increment(ref _dualRawKeyboardPackets);
            _router.SetDualKey(slot, pkt.Key, pkt.IsDown);
            if (pkt.IsDown && _router.TryMapGameplayKey(pkt.Key, out _, out _))
            {
                _lastDiagnostic = $"[{_cachedFgProcessName}] 双人独立接管中 · {(slot == PlayerSlot.Player1 ? "P1" : "P2")} 键盘输入已路由";
            }
            return;
        }

        // 4. 非接管态：仅在松键时解除“待松开”集合，不记录原始键入
        if (!pkt.IsDown)
        {
            _router.NotifyDualKeyReleasedWhileInactive(slot, pkt.Key);
        }

        // 5. 仅当本工具位于「本机双键」页前台时刷新槽位活动预览（只映射游戏方向/按钮，不记录文本）
        if (IsDualPreviewEnabled && IsOwnAppForeground())
        {
            if (_router.TryMapGameplayKey(pkt.Key, out _, out _))
            {
                int idx = (int)slot;
                lock (_previewLock)
                {
                    if (pkt.IsDown) _previewKeys[idx].Add(pkt.Key);
                    else _previewKeys[idx].Remove(pkt.Key);
                }
            }
        }
    }

    private void OnRawMousePacket(RawMousePacket pkt)
    {
        // 1. 显式配对期间：左键点击用于绑定鼠标，不向手柄发动作
        if (_binder.IsPairing)
        {
            if ((pkt.ButtonFlags & NativeMethods.RI_MOUSE_LEFT_BUTTON_DOWN) != 0)
            {
                if (ShouldIgnorePairingMouseClick?.Invoke() == true)
                    return;

                var fb = _binder.HandlePairingMouseLeftDown(pkt.Device);
                PairingFeedbackReceived?.Invoke(fb);
                SyncDualBindingState();
            }
            return;
        }

        // 2. 远程串流同乐模式：RawInputDeviceManager 已自动过滤 hDevice == 0 的 SendInput，
        //    这里仅读取本地物理鼠标相对位移，避免 SetCursorPos 拉扯远端好友光标。
        if (_router.IsRemoteCoopMode)
        {
            if (pkt.IsRelative && (pkt.DeltaX != 0 || pkt.DeltaY != 0))
            {
                if (ShouldInterceptGameplayInputs() && !_leftAltTempFreeMouse)
                {
                    _router.AddRemoteLocalMouseDelta(pkt.DeltaX, pkt.DeltaY);
                    Interlocked.Increment(ref _remoteLocalPhysicalEvents);
                    Volatile.Write(ref _lastRemoteLocalTick, Environment.TickCount64);
                }
                else if (IsRemotePreviewEnabled && IsOwnAppForeground()
                         && (Math.Abs(pkt.DeltaX) >= 2 || Math.Abs(pkt.DeltaY) >= 2))
                {
                    long now = Environment.TickCount64;
                    lock (_previewLock) _previewMouseMoveTick[0] = now;
                    Interlocked.Increment(ref _remoteLocalPhysicalEvents);
                    Volatile.Write(ref _lastRemoteLocalTick, now);
                }
            }
            return;
        }

        // 3. 单人模式：保留原有非锁光标 Raw Input 位移兜底路径
        if (!_router.IsDualKbmMode)
        {
            if (!ShouldInterceptGameplayInputs() || _leftAltTempFreeMouse) return;
            if (_router.Settings.LockCursorInGame) return;
            if (!pkt.IsRelative) return;

            if (pkt.DeltaX != 0 || pkt.DeltaY != 0)
            {
                _router.AddMouseDelta(pkt.DeltaX, pkt.DeltaY);
            }
            return;
        }

        // 3. 双人模式：严格按物理鼠标绑定槽位分别累计位移与按键（不走合并 AnyMouse）
        if (!_binder.TryResolveMouseSlot(pkt.Device.Handle, pkt.Device.DeviceId, out var slot))
            return;

        bool activeGameplay = ShouldInterceptGameplayInputs() && !_leftAltTempFreeMouse;
        if (activeGameplay)
        {
            Interlocked.Increment(ref _dualRawMousePackets);
            if (pkt.IsRelative && (pkt.DeltaX != 0 || pkt.DeltaY != 0))
            {
                _router.AddDualMouseDelta(slot, pkt.DeltaX, pkt.DeltaY);
            }

            ApplyDualMouseButtonFlags(slot, pkt.ButtonFlags, activeGameplay: true);
            return;
        }

        // 非接管态：仅在松键时清除 wait-release 守卫
        ApplyDualMouseButtonFlags(slot, pkt.ButtonFlags, activeGameplay: false);

        // 本工具「双人键鼠」页前台时的实时预览
        if (IsDualPreviewEnabled && IsOwnAppForeground())
        {
            int idx = (int)slot;
            lock (_previewLock)
            {
                if (pkt.IsRelative && (Math.Abs(pkt.DeltaX) >= 2 || Math.Abs(pkt.DeltaY) >= 2))
                    _previewMouseMoveTick[idx] = Environment.TickCount64;

                ApplyPreviewMouseButtonFlagsNoLock(idx, pkt.ButtonFlags);
            }
        }
    }

    private void ApplyDualMouseButtonFlags(PlayerSlot slot, ushort flags, bool activeGameplay)
    {
        if (flags == 0) return;

        var bindings = _router.Settings.KeyBindings;
        ApplyDualSingleMouseFlag(slot, flags, NativeMethods.RI_MOUSE_LEFT_BUTTON_DOWN, NativeMethods.RI_MOUSE_LEFT_BUTTON_UP, MouseButtonId.Left, bindings, activeGameplay);
        ApplyDualSingleMouseFlag(slot, flags, NativeMethods.RI_MOUSE_RIGHT_BUTTON_DOWN, NativeMethods.RI_MOUSE_RIGHT_BUTTON_UP, MouseButtonId.Right, bindings, activeGameplay);
        ApplyDualSingleMouseFlag(slot, flags, NativeMethods.RI_MOUSE_MIDDLE_BUTTON_DOWN, NativeMethods.RI_MOUSE_MIDDLE_BUTTON_UP, MouseButtonId.Middle, bindings, activeGameplay);
        ApplyDualSingleMouseFlag(slot, flags, NativeMethods.RI_MOUSE_BUTTON_4_DOWN, NativeMethods.RI_MOUSE_BUTTON_4_UP, MouseButtonId.XButton1, bindings, activeGameplay);
        ApplyDualSingleMouseFlag(slot, flags, NativeMethods.RI_MOUSE_BUTTON_5_DOWN, NativeMethods.RI_MOUSE_BUTTON_5_UP, MouseButtonId.XButton2, bindings, activeGameplay);
    }

    private void ApplyDualSingleMouseFlag(
        PlayerSlot slot,
        ushort flags,
        ushort downFlag,
        ushort upFlag,
        MouseButtonId mouseBtn,
        KeyBindingsConfig bindings,
        bool activeGameplay)
    {
        if (!bindings.TryMapPrimaryMouse(mouseBtn, out var padBtn))
            return;

        if ((flags & downFlag) != 0 && activeGameplay)
            _router.SetDualMouseButton(slot, padBtn, true);
        if ((flags & upFlag) != 0)
        {
            if (activeGameplay) _router.SetDualMouseButton(slot, padBtn, false);
            else _router.NotifyDualMouseButtonReleasedWhileInactive(slot, padBtn);
        }
    }

    private void ApplyPreviewMouseButtonFlagsNoLock(int idx, ushort flags)
    {
        var bindings = _router.Settings.KeyBindings;
        ApplyPreviewSingleMouseFlagNoLock(idx, flags, NativeMethods.RI_MOUSE_LEFT_BUTTON_DOWN, NativeMethods.RI_MOUSE_LEFT_BUTTON_UP, MouseButtonId.Left, bindings);
        ApplyPreviewSingleMouseFlagNoLock(idx, flags, NativeMethods.RI_MOUSE_RIGHT_BUTTON_DOWN, NativeMethods.RI_MOUSE_RIGHT_BUTTON_UP, MouseButtonId.Right, bindings);
        ApplyPreviewSingleMouseFlagNoLock(idx, flags, NativeMethods.RI_MOUSE_MIDDLE_BUTTON_DOWN, NativeMethods.RI_MOUSE_MIDDLE_BUTTON_UP, MouseButtonId.Middle, bindings);
        ApplyPreviewSingleMouseFlagNoLock(idx, flags, NativeMethods.RI_MOUSE_BUTTON_4_DOWN, NativeMethods.RI_MOUSE_BUTTON_4_UP, MouseButtonId.XButton1, bindings);
        ApplyPreviewSingleMouseFlagNoLock(idx, flags, NativeMethods.RI_MOUSE_BUTTON_5_DOWN, NativeMethods.RI_MOUSE_BUTTON_5_UP, MouseButtonId.XButton2, bindings);
    }

    private void ApplyPreviewSingleMouseFlagNoLock(
        int idx,
        ushort flags,
        ushort downFlag,
        ushort upFlag,
        MouseButtonId mouseBtn,
        KeyBindingsConfig bindings)
    {
        if (!bindings.TryMapPrimaryMouse(mouseBtn, out var padBtn))
            return;

        if ((flags & downFlag) != 0) _previewMouseButtons[idx] |= padBtn;
        if ((flags & upFlag) != 0) _previewMouseButtons[idx] &= ~padBtn;
    }

    private bool IsOwnAppForeground()
    {
        GetForegroundProcessInfo(out uint pid, out _);
        return pid == _ownProcessId;
    }

    private void GetForegroundProcessInfo(out uint pid, out string processName)
    {
        IntPtr fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero)
        {
            pid = 0;
            processName = string.Empty;
            return;
        }

        if (fg == _cachedFgHwnd && _cachedFgPid != 0)
        {
            pid = _cachedFgPid;
            processName = _cachedFgProcessName;
            return;
        }

        _ = NativeMethods.GetWindowThreadProcessId(fg, out pid);
        processName = string.Empty;
        if (pid != 0)
        {
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                processName = proc.ProcessName;
            }
            catch
            {
                processName = string.Empty;
            }
        }

        _cachedFgHwnd = fg;
        _cachedFgPid = pid;
        _cachedFgProcessName = processName;
    }

    private bool ShouldInterceptGameplayInputs()
    {
        GetForegroundProcessInfo(out uint pid, out string procName);
        if (pid == 0 || pid == _ownProcessId)
        {
            if (_lastFocusedMatched)
            {
                _lastFocusedMatched = false;
                _hasAnchor = false;
            }
            _router.SetGameWindowFocused(false);
            return false;
        }

        var settings = _router.Settings;
        bool matched = true;
        if (settings.OnlyTargetGameWindow && !string.IsNullOrWhiteSpace(settings.TargetProcessFilter))
        {
            matched = false;
            var filters = settings.TargetProcessFilter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var f in filters)
            {
                if (procName.Contains(f, StringComparison.OrdinalIgnoreCase))
                {
                    matched = true;
                    break;
                }
            }
        }

        if (matched && !_lastFocusedMatched && (_router.IsDualKbmMode || _router.IsRemoteCoopMode) && _router.IsCapturing)
        {
            MarkCurrentlyHeldDualInputsWaitRelease();
        }
        else if (!matched && _lastFocusedMatched)
        {
            _hasAnchor = false;
        }

        _lastFocusedMatched = matched;
        _router.SetGameWindowFocused(matched);
        return _router.IsCapturing && matched && !_binder.IsPairing;
    }

    private void MarkCurrentlyHeldDualInputsWaitRelease()
    {
        var heldKeys = new List<ScanKey>(4);
        foreach (var (vk, key) in MappedDualKeyboardVks)
        {
            if ((NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0)
                heldKeys.Add(key);
        }

        GamepadButtons heldMouse = GamepadButtons.None;
        if ((NativeMethods.GetAsyncKeyState(0x01) & 0x8000) != 0) heldMouse |= GamepadButtons.RightTrigger;
        if ((NativeMethods.GetAsyncKeyState(0x02) & 0x8000) != 0) heldMouse |= GamepadButtons.LeftTrigger;
        if ((NativeMethods.GetAsyncKeyState(0x04) & 0x8000) != 0) heldMouse |= GamepadButtons.RightThumb;

        if (heldKeys.Count > 0 || heldMouse != GamepadButtons.None)
        {
            _router.MarkDualInputsWaitRelease(heldKeys, heldMouse);
        }
    }

    private void TriggerToggleCapturing()
    {
        if (_binder.IsPairing)
        {
            _binder.CancelPairing();
            SyncDualBindingState();
        }

        if ((_router.IsDualKbmMode || _router.IsRemoteCoopMode) && !_router.IsCapturing)
        {
            MarkCurrentlyHeldDualInputsWaitRelease();
        }

        bool nowOn = _router.ToggleCapturing();
        _hasAnchor = false;
        if (nowOn && !IsOwnAppForeground() && _router.Settings.LockCursorInGame && !_router.IsRemoteCoopMode)
        {
            RecenterCursor();
        }

        if (_router.IsDualKbmMode)
        {
            _lastDiagnostic = nowOn
                ? "F12：本机双键鼠接管已开启（P1/P2 独立双柄）"
                : "F12：本机双键鼠已暂停，恢复自由鼠标";
        }
        else if (_router.IsRemoteCoopMode)
        {
            _lastDiagnostic = nowOn
                ? "F12：远程同乐已开启（本地→手柄 #1 · 远端 SendInput→原生键鼠）"
                : "F12：远程同乐已暂停，恢复自由鼠标";
        }
        else
        {
            _lastDiagnostic = nowOn
                ? "F12：已开启键鼠接管（战斗/选人态）"
                : "F12：已切回菜单自由鼠标态";
        }
    }

    private void UpdateAnchorCenter()
    {
        var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        _anchorX = bounds.Left + bounds.Width / 2;
        _anchorY = bounds.Top + bounds.Height / 2;
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

        int msg = wParam.ToInt32();
        bool isDown = msg == NativeMethods.WM_KEYDOWN || msg == NativeMethods.WM_SYSKEYDOWN;
        bool isUp = msg == NativeMethods.WM_KEYUP || msg == NativeMethods.WM_SYSKEYUP;
        if (!isDown && !isUp)
            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

        var info = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);

        // 放行软件注入的按键（远程同乐模式下记录远端 SendInput 通道活动脉冲，绝不记录键入内容）
        if ((info.flags & NativeMethods.LLKHF_INJECTED) != 0)
        {
            if (_router.IsRemoteCoopMode && isDown)
            {
                Interlocked.Increment(ref _remoteInjectedEvents);
                Volatile.Write(ref _lastRemoteInjectedTick, Environment.TickCount64);
            }
            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        bool isExtended = (info.flags & NativeMethods.LLKHF_EXTENDED) != 0;
        bool altDown = (info.flags & NativeMethods.LLKHF_ALTDOWN) != 0;
        uint sc = info.scanCode & 0xFF;
        uint vk = info.vkCode;
        var key = new ScanKey(sc, isExtended);

        // 自定义改键录入期间：吞掉录入键（含紧随其后的抬起），避免触发界面控件误操作
        if (IsCapturingRebind)
        {
            if (isDown)
            {
                TryCompleteRebindKey(key);
            }
            return (IntPtr)1;
        }
        if (!isDown && _swallowRebindKeyUp.ScanCode != 0 && key == _swallowRebindKeyUp)
        {
            _swallowRebindKeyUp = default;
            return (IntPtr)1;
        }

        // 左 Alt：按住临时释放自由鼠标，松开自动恢复
        if (key == ScanKey.LeftAlt || vk == 0xA4)
        {
            _leftAltTempFreeMouse = isDown;
            if (isDown) _hasAnchor = false;
            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        // 紧急退出热键：Ctrl + Alt + F12
        if ((key == ScanKey.F12 || vk == 0x7B) && isDown && altDown && (Control.ModifierKeys & Keys.Control) != 0)
        {
            EmergencyExitRequested?.Invoke();
            return (IntPtr)1;
        }

        // 全局热键 F12：切换总接管开关（随时有效）
        if (key == ScanKey.F12 || vk == 0x7B)
        {
            if (HandleOneShotHotkey(0x7B, isDown))
            {
                TriggerToggleCapturing();
            }
            return (IntPtr)1;
        }

        // 全局热键 F10：显示/隐藏置顶 HUD 浮窗
        if (key == ScanKey.F10 || vk == 0x79)
        {
            if (HandleOneShotHotkey(0x79, isDown))
            {
                ToggleHudRequested?.Invoke();
            }
            return (IntPtr)1;
        }

        // Alt+Tab 等系统切窗组合键永不拦截，防止锁死桌面
        if (altDown && (key == ScanKey.Tab || vk == 0x09 || key == ScanKey.Esc || vk == 0x1B))
            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

        // Esc 放行给游戏打开/关闭暂停菜单；若处于接管态且开启“Esc 自动松鼠标”，自动暂停接管
        if (key == ScanKey.Esc || vk == 0x1B)
        {
            if (isDown && ShouldInterceptGameplayInputs() && _router.Settings.AutoReleaseMouseOnEsc)
            {
                _router.SetCapturing(false);
                _hasAnchor = false;
                _lastDiagnostic = "Esc：已打开游戏菜单并自动释放自由鼠标（回游戏按 F12 恢复）";
            }
            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        // 双人双键鼠模式：
        // - 停用全部单人热键（Tab/C/~/R/F2/F3）与副手映射；
        // - 必须透传普通键盘事件，因为 Windows 中 WH_KEYBOARD_LL 返回 1 会在 WM_INPUT 生成前阻断事件，
        //   导致本工具自身丢失 Raw Input 键盘设备来源（hDevice）。所有玩家键盘路由由 OnRawKeyboardPacket 完成。
        if (_router.IsDualKbmMode || _binder.IsPairing)
        {
            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        // 远程串流同乐模式：
        // - 远端 SendInput 已在上方直接放行给游戏原生键鼠；
        // - 本地物理键盘映射键在此处 100% 吞掉并单独发往虚拟手柄 #1，实现键盘双向零串扰。
        if (_router.IsRemoteCoopMode)
        {
            return HandleRemoteCoopKeyboardHook(nCode, wParam, lParam, key, vk, isDown);
        }

        if (!ShouldInterceptGameplayInputs())
        {
            _hasAnchor = false;
            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        // ==================== 以下为原有单人切控模式逻辑（支持自定义键位映射） ====================

        var bindings = _router.Settings.KeyBindings;

        if (bindings.TryMapHotkey(key, out var hotkeyAction))
        {
            uint hotkeyId = (uint)hotkeyAction + 0x1000u;
            if (HandleOneShotHotkey(hotkeyId, isDown))
            {
                switch (hotkeyAction)
                {
                    case BindableAction.SwitchPlayer:
                        _router.SwitchPlayer();
                        _lastDiagnostic = $"[{_cachedFgProcessName}] {KeyBindingNames.FormatScanKey(key, false)} 已拦截 → 当前 {_router.Mode}";
                        break;
                    case BindableAction.LockAndSwitch:
                        _router.LockCurrentAndSwitch();
                        _lastDiagnostic = $"[{_cachedFgProcessName}] {KeyBindingNames.FormatScanKey(key, false)} 锁键切人 → 当前 {_router.Mode}";
                        break;
                    case BindableAction.ToggleSync:
                        _router.ToggleSyncMode();
                        _lastDiagnostic = $"[{_cachedFgProcessName}] {KeyBindingNames.FormatScanKey(key, false)} 切换同步 → 当前 {_router.Mode}";
                        break;
                    case BindableAction.ClearLocks:
                        _router.ClearAllLocks();
                        _lastDiagnostic = $"[{_cachedFgProcessName}] {KeyBindingNames.FormatScanKey(key, false)} 已清空全部锁定";
                        break;
                    case BindableAction.ToggleFollow:
                        bool on = _router.ToggleFollowMode();
                        _lastDiagnostic = $"[{_cachedFgProcessName}] {KeyBindingNames.FormatScanKey(key, false)} 角色跟随：{(on ? "已开启" : "已关闭")}";
                        break;
                    case BindableAction.SummonTeammate:
                        var ok = _router.SummonFollowerToLeader(out var summonMsg);
                        _lastDiagnostic = $"[{_cachedFgProcessName}] {KeyBindingNames.FormatScanKey(key, false)} {(ok ? "拉队友成功" : "提示")}：{summonMsg}";
                        break;
                }
            }
            return (IntPtr)1;
        }

        if (bindings.TryMapPrimaryKey(key, out var primaryDir, out var primaryBtn, out var keyLabel))
        {
            if (primaryDir != MoveDirections.None)
            {
                _router.SetPrimaryMove(primaryDir, isDown);
                if (isDown)
                    _lastDiagnostic = $"[{_cachedFgProcessName}] 已吞键 {keyLabel} (sc=0x{sc:X2}) → {_router.Mode} 左摇杆";
            }
            else if (primaryBtn != GamepadButtons.None)
            {
                _router.SetPrimaryButton(primaryBtn, isDown);
                if (isDown)
                    _lastDiagnostic = $"[{_cachedFgProcessName}] 已吞键 {keyLabel} → {_router.Mode} ({primaryBtn})";
            }
            return (IntPtr)1;
        }

        if (_router.Settings.EnableSecondaryMicroControl
            && bindings.TryMapSecondaryKey(key, out var secDir, out var secBtn))
        {
            if (secDir != MoveDirections.None)
            {
                _router.SetSecondaryMove(secDir, isDown);
                if (isDown)
                    _lastDiagnostic = $"[{_cachedFgProcessName}] 副手移动 {secDir} → 非激活角色左摇杆";
            }
            else if (secBtn != GamepadButtons.None)
            {
                _router.SetSecondaryButton(secBtn, isDown);
                if (isDown)
                    _lastDiagnostic = $"[{_cachedFgProcessName}] 副手按键 {secBtn} → 非激活角色";
            }
            return (IntPtr)1;
        }

        return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

        var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);

        // 放行软件注入的鼠标事件（远程同乐模式下记录远端 SendInput 鼠标直通脉冲）
        if ((info.flags & NativeMethods.LLMHF_INJECTED) != 0)
        {
            if (_router.IsRemoteCoopMode)
            {
                Interlocked.Increment(ref _remoteInjectedEvents);
                Volatile.Write(ref _lastRemoteInjectedTick, Environment.TickCount64);
            }
            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        int msg = wParam.ToInt32();

        // 自定义改键录入期间：支持录入右键/中键/侧键，或点当前闪烁键帽录入鼠标左键
        if (TryDecodeMouseHookButton(msg, info.mouseData, out int rebindBit, out bool rebindDown))
        {
            if (IsCapturingRebind && rebindDown)
            {
                MouseButtonId btnId = BitToMouseButtonId(rebindBit);
                if (btnId == MouseButtonId.Left)
                {
                    if (ShouldAcceptRebindLeftClick?.Invoke() == true && TryCompleteRebindMouse(btnId, rebindBit))
                        return (IntPtr)1;
                }
                else if (btnId != MouseButtonId.None && IsOwnAppForeground())
                {
                    if (TryCompleteRebindMouse(btnId, rebindBit))
                        return (IntPtr)1;
                }
            }
            else if (!rebindDown && _swallowRebindMouseUpBit == rebindBit)
            {
                _swallowRebindMouseUpBit = -1;
                return (IntPtr)1;
            }
        }

        // 配对或改键录入期间完全放行其余鼠标事件给桌面与本界面
        if (_binder.IsPairing || IsCapturingRebind)
        {
            _hasAnchor = false;
            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        // 远程串流同乐模式：
        // - 本地物理鼠标移动直接吞掉（不调用 SetCursorPos，绝不拉扯远端光标），相对位移由 Raw Input 上报；
        // - 本地物理鼠标按键直接吞掉并映射至手柄 #1，停用鼠标侧键切人快捷操作。
        if (_router.IsRemoteCoopMode)
        {
            return HandleRemoteCoopMouseHook(nCode, wParam, lParam, msg, info);
        }

        // 双人双键鼠模式：
        // - 停用旧的合并光标位移上报与鼠标侧键切人快捷操作；
        // - 接管期间由 WH_MOUSE_LL 阻断传统移动（锁光标）与传统点击，同时 Raw Input 仍持续按物理鼠标上报位移和按键。
        if (_router.IsDualKbmMode)
        {
            return HandleDualMouseHook(nCode, wParam, lParam, msg, info);
        }

        // ==================== 以下为原有单人切控模式逻辑（保持行为不变） ====================

        if (_leftAltTempFreeMouse || !ShouldInterceptGameplayInputs())
        {
            _hasAnchor = false;
            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        var settings = _router.Settings;

        switch (msg)
        {
            case NativeMethods.WM_MOUSEMOVE:
                if (settings.LockCursorInGame)
                {
                    if (!_hasAnchor)
                    {
                        RecenterCursor();
                        return (IntPtr)1;
                    }

                    if (NativeMethods.GetCursorPos(out var cur))
                    {
                        var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
                        bool nearEdge = cur.X < bounds.Left + 80 || cur.X > bounds.Right - 80
                                     || cur.Y < bounds.Top + 80 || cur.Y > bounds.Bottom - 80;
                        if (nearEdge && Environment.TickCount64 - _lastRecenterTick > 150)
                        {
                            RecenterCursor();
                            return (IntPtr)1;
                        }

                        int dx = info.pt.X - cur.X;
                        int dy = info.pt.Y - cur.Y;
                        if (dx != 0 || dy != 0)
                        {
                            _router.AddMouseDelta(dx, dy);
                        }
                    }

                    return (IntPtr)1;
                }
                return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

            case NativeMethods.WM_LBUTTONDOWN:
            case NativeMethods.WM_LBUTTONUP:
            case NativeMethods.WM_RBUTTONDOWN:
            case NativeMethods.WM_RBUTTONUP:
            case NativeMethods.WM_MBUTTONDOWN:
            case NativeMethods.WM_MBUTTONUP:
            case NativeMethods.WM_XBUTTONDOWN:
            case NativeMethods.WM_XBUTTONUP:
            {
                if (TryDecodeMouseHookButton(msg, info.mouseData, out int bit, out bool btnDown))
                {
                    MouseButtonId mouseId = BitToMouseButtonId(bit);
                    if (settings.KeyBindings.TryMapPrimaryMouse(mouseId, out var mappedPadBtn))
                    {
                        _router.SetPrimaryButton(mappedPadBtn, btnDown);
                        return (IntPtr)1;
                    }

                    if (mouseId == MouseButtonId.XButton1 && settings.SideButton1SwitchesPlayer)
                    {
                        if (btnDown) _router.SwitchPlayer();
                        return (IntPtr)1;
                    }

                    if (mouseId == MouseButtonId.XButton2 && settings.SideButton2LocksAndSwitches)
                    {
                        if (btnDown) _router.LockCurrentAndSwitch();
                        return (IntPtr)1;
                    }
                }
                break;
            }
        }

        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private IntPtr HandleRemoteCoopKeyboardHook(int nCode, IntPtr wParam, IntPtr lParam, ScanKey key, uint vk, bool isDown)
    {
        bool activeIntercept = !_leftAltTempFreeMouse && ShouldInterceptGameplayInputs();
        var bindings = _router.Settings.KeyBindings;
        bool isMapped = bindings.TryMapPrimaryKey(key, out _, out _, out _);
        bool isBlockedSoloKey = bindings.TryMapHotkey(key, out _);

        if (!isMapped && !isBlockedSoloKey)
        {
            if (isDown && IsRemotePreviewEnabled && IsOwnAppForeground())
            {
                Interlocked.Increment(ref _remoteLocalPhysicalEvents);
                Volatile.Write(ref _lastRemoteLocalTick, Environment.TickCount64);
            }
            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        ScanKey trackKey = key;

        if (!activeIntercept)
        {
            if (isDown) _passedRemoteKeys.Add(trackKey);
            else
            {
                _passedRemoteKeys.Remove(trackKey);
                if (isMapped) _router.NotifyRemoteLocalKeyReleasedWhileInactive(key);
            }

            if (IsRemotePreviewEnabled && IsOwnAppForeground())
            {
                if (isMapped)
                {
                    lock (_previewLock)
                    {
                        if (isDown) _previewKeys[0].Add(key);
                        else _previewKeys[0].Remove(key);
                    }
                }
                if (isDown)
                {
                    Interlocked.Increment(ref _remoteLocalPhysicalEvents);
                    Volatile.Write(ref _lastRemoteLocalTick, Environment.TickCount64);
                }
            }

            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        // 前台接管中：成对处理放行/吞键，确保切换瞬间不会卡键
        if (isDown)
        {
            _passedRemoteKeys.Remove(trackKey);
            Interlocked.Increment(ref _remoteLocalPhysicalEvents);
            Volatile.Write(ref _lastRemoteLocalTick, Environment.TickCount64);
            if (isMapped)
            {
                _router.SetRemoteLocalKey(key, true);
                _lastDiagnostic = $"[{_cachedFgProcessName}] 远程同乐分流中 · 本地物理键鼠 → 手柄 #1";
            }
            return (IntPtr)1;
        }
        else
        {
            if (_passedRemoteKeys.Remove(trackKey))
            {
                if (isMapped) _router.NotifyRemoteLocalKeyReleasedWhileInactive(key);
                return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
            }

            if (isMapped)
                _router.SetRemoteLocalKey(key, false);
            return (IntPtr)1;
        }
    }

    private IntPtr HandleRemoteCoopMouseHook(int nCode, IntPtr wParam, IntPtr lParam, int msg, NativeMethods.MSLLHOOKSTRUCT info)
    {
        bool activeIntercept = !_leftAltTempFreeMouse && ShouldInterceptGameplayInputs();
        _hasAnchor = false; // 远程同乐永不调用 SetCursorPos 锚定光标，避免与远端鼠标冲突

        if (msg == NativeMethods.WM_MOUSEMOVE)
        {
            // 吞掉本地物理鼠标传统移动（不挪动系统光标），真实相对位移由 OnRawMousePacket 独立读取
            if (activeIntercept)
                return (IntPtr)1;

            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        if (TryDecodeMouseHookButton(msg, info.mouseData, out int bit, out bool isDown))
        {
            int mask = 1 << bit;
            MouseButtonId mouseId = BitToMouseButtonId(bit);
            _router.Settings.KeyBindings.TryMapPrimaryMouse(mouseId, out var mappedBtn);

            if (isDown)
            {
                if (activeIntercept)
                {
                    _passedMouseButtonsMask &= ~mask;
                    Interlocked.Increment(ref _remoteLocalPhysicalEvents);
                    Volatile.Write(ref _lastRemoteLocalTick, Environment.TickCount64);
                    if (mappedBtn != GamepadButtons.None)
                        _router.SetRemoteLocalMouseButton(mappedBtn, true);
                    return (IntPtr)1;
                }

                _passedMouseButtonsMask |= mask;
                if (IsRemotePreviewEnabled && IsOwnAppForeground())
                {
                    if (mappedBtn != GamepadButtons.None)
                    {
                        lock (_previewLock) _previewMouseButtons[0] |= mappedBtn;
                    }
                    Interlocked.Increment(ref _remoteLocalPhysicalEvents);
                    Volatile.Write(ref _lastRemoteLocalTick, Environment.TickCount64);
                }
                return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
            }
            else
            {
                if (IsRemotePreviewEnabled && IsOwnAppForeground() && mappedBtn != GamepadButtons.None)
                {
                    lock (_previewLock) _previewMouseButtons[0] &= ~mappedBtn;
                }

                if ((_passedMouseButtonsMask & mask) != 0)
                {
                    _passedMouseButtonsMask &= ~mask;
                    if (mappedBtn != GamepadButtons.None)
                        _router.NotifyRemoteLocalMouseButtonReleasedWhileInactive(mappedBtn);
                    return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                }

                if (activeIntercept)
                {
                    if (mappedBtn != GamepadButtons.None)
                        _router.SetRemoteLocalMouseButton(mappedBtn, false);
                    return (IntPtr)1;
                }

                if (mappedBtn != GamepadButtons.None)
                    _router.NotifyRemoteLocalMouseButtonReleasedWhileInactive(mappedBtn);
            }
        }

        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private static MouseButtonId BitToMouseButtonId(int bit) => bit switch
    {
        0 => MouseButtonId.Left,
        1 => MouseButtonId.Right,
        2 => MouseButtonId.Middle,
        3 => MouseButtonId.XButton1,
        4 => MouseButtonId.XButton2,
        _ => MouseButtonId.None
    };

    private IntPtr HandleDualMouseHook(int nCode, IntPtr wParam, IntPtr lParam, int msg, NativeMethods.MSLLHOOKSTRUCT info)
    {
        bool activeIntercept = !_leftAltTempFreeMouse && ShouldInterceptGameplayInputs();
        if (!activeIntercept)
            _hasAnchor = false;

        if (msg == NativeMethods.WM_MOUSEMOVE)
        {
            if (activeIntercept && _router.Settings.LockCursorInGame)
            {
                if (!_hasAnchor)
                {
                    RecenterCursor();
                }
                else if (NativeMethods.GetCursorPos(out var cur))
                {
                    var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
                    bool nearEdge = cur.X < bounds.Left + 80 || cur.X > bounds.Right - 80
                                 || cur.Y < bounds.Top + 80 || cur.Y > bounds.Bottom - 80;
                    if (nearEdge && Environment.TickCount64 - _lastRecenterTick > 150)
                        RecenterCursor();
                }

                Interlocked.Increment(ref _dualHookMouseBlocked);
                return (IntPtr)1;
            }
            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        if (TryDecodeMouseHookButton(msg, info.mouseData, out int bit, out bool isDown))
        {
            int mask = 1 << bit;
            if (isDown)
            {
                if (activeIntercept)
                {
                    _passedMouseButtonsMask &= ~mask;
                    Interlocked.Increment(ref _dualHookMouseBlocked);
                    return (IntPtr)1;
                }

                _passedMouseButtonsMask |= mask;
                return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
            }
            else
            {
                // 若按下时放行给了桌面，则松开也必须放行，防止桌面按钮卡死
                if ((_passedMouseButtonsMask & mask) != 0)
                {
                    _passedMouseButtonsMask &= ~mask;
                    return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                }

                if (activeIntercept)
                {
                    Interlocked.Increment(ref _dualHookMouseBlocked);
                    return (IntPtr)1;
                }
            }
        }

        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private static bool TryDecodeMouseHookButton(int msg, uint mouseData, out int bit, out bool isDown)
    {
        switch (msg)
        {
            case NativeMethods.WM_LBUTTONDOWN: bit = 0; isDown = true; return true;
            case NativeMethods.WM_LBUTTONUP: bit = 0; isDown = false; return true;
            case NativeMethods.WM_RBUTTONDOWN: bit = 1; isDown = true; return true;
            case NativeMethods.WM_RBUTTONUP: bit = 1; isDown = false; return true;
            case NativeMethods.WM_MBUTTONDOWN: bit = 2; isDown = true; return true;
            case NativeMethods.WM_MBUTTONUP: bit = 2; isDown = false; return true;
            case NativeMethods.WM_XBUTTONDOWN:
                bit = ((mouseData >> 16) & 0xFFFF) == NativeMethods.XBUTTON2 ? 4 : 3;
                isDown = true;
                return true;
            case NativeMethods.WM_XBUTTONUP:
                bit = ((mouseData >> 16) & 0xFFFF) == NativeMethods.XBUTTON2 ? 4 : 3;
                isDown = false;
                return true;
            default:
                bit = 0;
                isDown = false;
                return false;
        }
    }

    private void RecenterCursor()
    {
        UpdateAnchorCenter();
        _lastRecenterTick = Environment.TickCount64;
        _hasAnchor = true;
        NativeMethods.SetCursorPos(_anchorX, _anchorY);
    }

    private bool HandleOneShotHotkey(uint id, bool isDown)
    {
        if (isDown)
            return _downHotkeyIds.Add(id);

        _downHotkeyIds.Remove(id);
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _rawDevices.DevicesChanged -= OnRawDevicesChanged;
        _rawDevices.KeyboardInputReceived -= OnRawKeyboardPacket;
        _rawDevices.MouseInputReceived -= OnRawMousePacket;
        Uninstall();
        _rawDevices.Dispose();
    }
}

using System.Diagnostics;
using System.Runtime.InteropServices;
using ItTakesOneController.Core;

namespace ItTakesOneController.Input;

/// <summary>
/// 全局底层键鼠拦截器：
/// 1. WH_KEYBOARD_LL：ScanCode + VKCode 双保险精准识别与吞键（免疫中文输入法、NumLock 与特殊驱动）
/// 2. WH_MOUSE_LL + Raw Input：锁光标模式下从 WH_MOUSE_LL 提取无界相对位移并锚定光标防漂移
/// 3. 智能防误锁与菜单友好：
///    - 仅对目标游戏窗口生效（默认 ItTakesTwo），切到桌面/本工具自动放行
///    - 按 Esc 打开游戏菜单时可自动释放自由鼠标
///    - 按住 左 Alt 临时释放自由鼠标，松开自动恢复
/// </summary>
public sealed class GlobalInputInterceptor : IDisposable
{
    private readonly DualPlayerRouter _router;
    private readonly uint _ownProcessId;
    private IntPtr _cachedFgHwnd = IntPtr.Zero;
    private string _cachedFgProcessName = string.Empty;
    private uint _cachedFgPid;

    private NativeMethods.LowLevelHookProc? _keyboardProc;
    private NativeMethods.LowLevelHookProc? _mouseProc;
    private IntPtr _keyboardHook = IntPtr.Zero;
    private IntPtr _mouseHook = IntPtr.Zero;

    private readonly HashSet<uint> _downHotkeyIds = [];
    private bool _disposed;
    private bool _rawInputRegistered;
    private bool _leftAltTempFreeMouse;

    // 锚定光标位置（屏幕中央，远离边界避免钳位）
    private int _anchorX;
    private int _anchorY;
    private bool _hasAnchor;
    private long _lastRecenterTick;

    // 实时诊断信息（供主窗口状态栏展示）
    private volatile string _lastDiagnostic = "等待输入事件...";
    public string LastDiagnostic => _lastDiagnostic;
    public string CurrentForegroundProcess => _cachedFgProcessName;

    public event Action? ToggleHudRequested;
    public event Action? EmergencyExitRequested;

    public GlobalInputInterceptor(DualPlayerRouter router)
    {
        _router = router;
        _ownProcessId = (uint)Environment.ProcessId;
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

        RegisterRawMouse(messageWindowHandle);
        UpdateAnchorCenter();
    }

    public void Uninstall()
    {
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
    }

    public void ProcessRawInputMessage(IntPtr lParam)
    {
        if (!_rawInputRegistered) return;
        if (!ShouldInterceptGameplayInputs() || _leftAltTempFreeMouse) return;

        // 当启用“光标锁定”时，WH_MOUSE_LL 已实时吞掉 WM_MOUSEMOVE 并提供无界位移，避免重复累加
        if (_router.Settings.LockCursorInGame) return;

        uint size = 0;
        uint headerSize = (uint)Marshal.SizeOf<NativeMethods.RAWINPUTHEADER>();
        _ = NativeMethods.GetRawInputData(lParam, NativeMethods.RID_INPUT, IntPtr.Zero, ref size, headerSize);
        if (size == 0 || size > 256) return;

        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (NativeMethods.GetRawInputData(lParam, NativeMethods.RID_INPUT, buffer, ref size, headerSize) != size)
                return;

            var header = Marshal.PtrToStructure<NativeMethods.RAWINPUTHEADER>(buffer);
            if (header.dwType != NativeMethods.RIM_TYPEMOUSE) return;

            var rawMouse = Marshal.PtrToStructure<NativeMethods.RAWINPUT_MOUSE>(buffer).mouse;
            if ((rawMouse.usFlags & NativeMethods.MOUSE_MOVE_ABSOLUTE) != 0) return;

            if (rawMouse.lLastX != 0 || rawMouse.lLastY != 0)
            {
                _router.AddMouseDelta(rawMouse.lLastX, rawMouse.lLastY);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private void RegisterRawMouse(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;

        var devices = new[]
        {
            new NativeMethods.RAWINPUTDEVICE
            {
                usUsagePage = 0x01,
                usUsage = 0x02,
                dwFlags = NativeMethods.RIDEV_INPUTSINK,
                hwndTarget = hwnd
            }
        };

        _rawInputRegistered = NativeMethods.RegisterRawInputDevices(
            devices,
            (uint)devices.Length,
            (uint)Marshal.SizeOf<NativeMethods.RAWINPUTDEVICE>());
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

        _router.SetGameWindowFocused(matched);
        return _router.IsCapturing && matched;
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

        // 放行软件注入的按键
        if ((info.flags & NativeMethods.LLKHF_INJECTED) != 0)
            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

        bool isExtended = (info.flags & NativeMethods.LLKHF_EXTENDED) != 0;
        bool altDown = (info.flags & NativeMethods.LLKHF_ALTDOWN) != 0;
        uint sc = info.scanCode & 0xFF;
        uint vk = info.vkCode;
        var key = new ScanKey(sc, isExtended);

        // 左 Alt：按住临时释放自由鼠标，松开自动恢复（方便随时点游戏菜单）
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

        // 全局热键 F12：切换总接管开关（随时有效，无论哪个窗口在前台）
        if (key == ScanKey.F12 || vk == 0x7B)
        {
            if (HandleOneShotHotkey(0x7B, isDown))
            {
                bool nowOn = _router.ToggleCapturing();
                _hasAnchor = false;
                if (nowOn && !IsOwnAppForeground() && _router.Settings.LockCursorInGame)
                {
                    RecenterCursor();
                }
                _lastDiagnostic = nowOn ? "F12：已开启键鼠接管（战斗/选人态）" : "F12：已切回菜单自由鼠标态";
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

        // Alt+Tab / Alt+F4 等系统组合键永不拦截，防止锁死桌面或关窗异常
        if (altDown && (key == ScanKey.Tab || vk == 0x09 || key == ScanKey.Esc || vk == 0x1B || key == ScanKey.F4 || vk == 0x73))
            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

        // Esc 放行给游戏打开/关闭暂停菜单；若当前处于接管态且开启“按 Esc 自动释放鼠标”，自动切回自由鼠标方便选章节/设置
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

        if (!ShouldInterceptGameplayInputs())
        {
            _hasAnchor = false;
            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        // 角色切换与模式控制键（ScanCode + VKCode 双保险）
        if (key == ScanKey.Tab || vk == 0x09)
        {
            if (HandleOneShotHotkey(0x09, isDown))
            {
                _router.SwitchPlayer();
                _lastDiagnostic = $"[{_cachedFgProcessName}] Tab 已拦截 → 当前 {_router.Mode}";
            }
            return (IntPtr)1;
        }

        if (key == ScanKey.C || vk == 0x43)
        {
            if (HandleOneShotHotkey(0x43, isDown))
            {
                _router.LockCurrentAndSwitch();
                _lastDiagnostic = $"[{_cachedFgProcessName}] C 长按锁键切人 → 当前 {_router.Mode}";
            }
            return (IntPtr)1;
        }

        if (key == ScanKey.V || vk == 0x56)
        {
            if (HandleOneShotHotkey(0x56, isDown))
            {
                _router.TurboLockCurrentAndSwitch();
                _lastDiagnostic = $"[{_cachedFgProcessName}] V 连发锁键切人 → 当前 {_router.Mode}";
            }
            return (IntPtr)1;
        }

        if (key == ScanKey.Grave || vk == 0xC0)
        {
            if (HandleOneShotHotkey(0xC0, isDown))
            {
                _router.ToggleSyncMode();
                _lastDiagnostic = $"[{_cachedFgProcessName}] ~ 切换同步 → 当前 {_router.Mode}";
            }
            return (IntPtr)1;
        }

        if (key == ScanKey.R || vk == 0x52)
        {
            if (HandleOneShotHotkey(0x52, isDown))
            {
                _router.ClearAllLocks();
                _lastDiagnostic = $"[{_cachedFgProcessName}] R 已清空全部锁定并停止回放";
            }
            return (IntPtr)1;
        }

        // 通关辅助增强包热键：F2 跟跑 | F3 合体 | F4 镜像同步 | F6/F7/F8 录播宏 | G/B/H 同步连招
        if (key == ScanKey.F2 || vk == 0x71)
        {
            if (HandleOneShotHotkey(0x71, isDown))
            {
                bool on = _router.ToggleDelayedFollow();
                _lastDiagnostic = $"[{_cachedFgProcessName}] F2 延迟跟跑：{(on ? "开启" : "关闭")}";
            }
            return (IntPtr)1;
        }

        if (key == ScanKey.F3 || vk == 0x72)
        {
            if (HandleOneShotHotkey(0x72, isDown))
            {
                _router.ToggleCombinedMode();
                _lastDiagnostic = $"[{_cachedFgProcessName}] F3 合体模式 → {_router.Mode}";
            }
            return (IntPtr)1;
        }

        if ((key == ScanKey.F4 || vk == 0x73) && !altDown)
        {
            if (HandleOneShotHotkey(0x73, isDown))
            {
                _router.ToggleMirrorSyncMode();
                _lastDiagnostic = $"[{_cachedFgProcessName}] F4 镜像同步 → {_router.Mode}";
            }
            return (IntPtr)1;
        }

        if (key == ScanKey.F6 || vk == 0x75)
        {
            if (HandleOneShotHotkey(0x75, isDown))
            {
                _router.ToggleMacroRecording();
                _lastDiagnostic = $"[{_cachedFgProcessName}] F6 切换动作录制";
            }
            return (IntPtr)1;
        }

        if (key == ScanKey.F7 || vk == 0x76)
        {
            if (HandleOneShotHotkey(0x76, isDown))
            {
                _router.ToggleMacroPlayback(loop: false);
                _lastDiagnostic = $"[{_cachedFgProcessName}] F7 单次播放动作宏";
            }
            return (IntPtr)1;
        }

        if (key == ScanKey.F8 || vk == 0x77)
        {
            if (HandleOneShotHotkey(0x77, isDown))
            {
                _router.ToggleMacroPlayback(loop: true);
                _lastDiagnostic = $"[{_cachedFgProcessName}] F8 循环播放动作宏";
            }
            return (IntPtr)1;
        }

        if (key == ScanKey.G || vk == 0x47)
        {
            if (HandleOneShotHotkey(0x47, isDown))
            {
                _router.TriggerSyncCombo(SyncComboKind.SyncInteract);
                _lastDiagnostic = $"[{_cachedFgProcessName}] G 双人 0ms 同步互动 (Y)";
            }
            return (IntPtr)1;
        }

        if (key == ScanKey.B || vk == 0x42)
        {
            if (HandleOneShotHotkey(0x42, isDown))
            {
                _router.TriggerSyncCombo(SyncComboKind.SyncGroundPound);
                _lastDiagnostic = $"[{_cachedFgProcessName}] B 双人 0ms 同步跳砸 (A→B)";
            }
            return (IntPtr)1;
        }

        if (key == ScanKey.H || vk == 0x48)
        {
            if (HandleOneShotHotkey(0x48, isDown))
            {
                _router.TriggerSyncCombo(SyncComboKind.SyncFindPartner);
                _lastDiagnostic = $"[{_cachedFgProcessName}] H 双方 0ms 互找队友 (R3)";
            }
            return (IntPtr)1;
        }

        // 主手移动 (WASD，ScanCode + VKCode 双保险)
        if (TryMapPrimaryMove(key, vk, out var primaryDir, out var moveName))
        {
            _router.SetPrimaryMove(primaryDir, isDown);
            if (isDown)
                _lastDiagnostic = $"[{_cachedFgProcessName}] 已吞键 {moveName} (sc=0x{sc:X2},vk=0x{vk:X2}) → {_router.Mode} 左摇杆";
            return (IntPtr)1;
        }

        // 主手动作按键（ScanCode + VKCode 双保险）
        if (TryMapPrimaryButton(key, vk, out var primaryBtn, out var btnName))
        {
            _router.SetPrimaryButton(primaryBtn, isDown);
            if (isDown)
                _lastDiagnostic = $"[{_cachedFgProcessName}] 已吞键 {btnName} → {_router.Mode} ({primaryBtn})";
            return (IntPtr)1;
        }

        // 副手微操（方向键 + 右侧功能键 + 小键盘，始终作用于另一名角色，硬件扫描码精准区分 NumLock）
        if (_router.Settings.EnableSecondaryMicroControl)
        {
            if (TryMapSecondaryMove(key, out var secDir))
            {
                _router.SetSecondaryMove(secDir, isDown);
                if (isDown)
                    _lastDiagnostic = $"[{_cachedFgProcessName}] 副手移动 {secDir} → 非激活角色左摇杆";
                return (IntPtr)1;
            }

            if (TryMapSecondaryButton(key, out var secBtn))
            {
                _router.SetSecondaryButton(secBtn, isDown);
                if (isDown)
                    _lastDiagnostic = $"[{_cachedFgProcessName}] 副手按键 {secBtn} → 非激活角色";
                return (IntPtr)1;
            }
        }

        return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

        var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);

        // 放行软件注入的鼠标事件（包括本程序调用的 SetCursorPos）
        if ((info.flags & NativeMethods.LLMHF_INJECTED) != 0)
            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

        // 按住左 Alt 时临时完全放行鼠标，方便在游戏内随时点击界面
        if (_leftAltTempFreeMouse || !ShouldInterceptGameplayInputs())
        {
            _hasAnchor = false;
            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        int msg = wParam.ToInt32();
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
                _router.SetPrimaryButton(GamepadButtons.RightTrigger, true);
                return (IntPtr)1;

            case NativeMethods.WM_LBUTTONUP:
                _router.SetPrimaryButton(GamepadButtons.RightTrigger, false);
                return (IntPtr)1;

            case NativeMethods.WM_RBUTTONDOWN:
                _router.SetPrimaryButton(GamepadButtons.LeftTrigger, true);
                return (IntPtr)1;

            case NativeMethods.WM_RBUTTONUP:
                _router.SetPrimaryButton(GamepadButtons.LeftTrigger, false);
                return (IntPtr)1;

            case NativeMethods.WM_MBUTTONDOWN:
                _router.SetPrimaryButton(GamepadButtons.RightThumb, true);
                return (IntPtr)1;

            case NativeMethods.WM_MBUTTONUP:
                _router.SetPrimaryButton(GamepadButtons.RightThumb, false);
                return (IntPtr)1;

            case NativeMethods.WM_XBUTTONDOWN:
                int xBtnDown = (int)((info.mouseData >> 16) & 0xFFFF);
                if (xBtnDown == NativeMethods.XBUTTON1 && settings.SideButton1SwitchesPlayer)
                {
                    _router.SwitchPlayer();
                    return (IntPtr)1;
                }
                if (xBtnDown == NativeMethods.XBUTTON2 && settings.SideButton2LocksAndSwitches)
                {
                    _router.LockCurrentAndSwitch();
                    return (IntPtr)1;
                }
                break;

            case NativeMethods.WM_XBUTTONUP:
                int xBtnUp = (int)((info.mouseData >> 16) & 0xFFFF);
                if ((xBtnUp == NativeMethods.XBUTTON1 && settings.SideButton1SwitchesPlayer)
                    || (xBtnUp == NativeMethods.XBUTTON2 && settings.SideButton2LocksAndSwitches))
                {
                    return (IntPtr)1;
                }
                break;
        }

        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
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

    private static bool TryMapPrimaryMove(ScanKey key, uint vk, out MoveDirections dir, out string name)
    {
        if (key == ScanKey.W || vk == 0x57) { dir = MoveDirections.Up; name = "W"; return true; }
        if (key == ScanKey.S || vk == 0x53) { dir = MoveDirections.Down; name = "S"; return true; }
        if (key == ScanKey.A || vk == 0x41) { dir = MoveDirections.Left; name = "A"; return true; }
        if (key == ScanKey.D || vk == 0x44) { dir = MoveDirections.Right; name = "D"; return true; }
        dir = MoveDirections.None;
        name = string.Empty;
        return false;
    }

    private static bool TryMapPrimaryButton(ScanKey key, uint vk, out GamepadButtons btn, out string name)
    {
        if (key == ScanKey.Space || vk == 0x20) { btn = GamepadButtons.A; name = "Space"; return true; }
        if (key == ScanKey.Enter || (vk == 0x0D && !key.IsExtended)) { btn = GamepadButtons.A; name = "Enter"; return true; }
        if (key == ScanKey.Backspace || vk == 0x08) { btn = GamepadButtons.B; name = "Backspace"; return true; }
        if (key == ScanKey.LeftShift || vk == 0xA0) { btn = GamepadButtons.X; name = "LShift"; return true; }
        if (key == ScanKey.LeftCtrl || vk == 0xA2) { btn = GamepadButtons.B; name = "LCtrl"; return true; }
        if (key == ScanKey.Q || vk == 0x51) { btn = GamepadButtons.B; name = "Q"; return true; }
        if (key == ScanKey.E || vk == 0x45) { btn = GamepadButtons.Y; name = "E"; return true; }
        if (key == ScanKey.F || vk == 0x46) { btn = GamepadButtons.RightShoulder; name = "F"; return true; }
        if (key == ScanKey.G || vk == 0x47) { btn = GamepadButtons.LeftShoulder; name = "G"; return true; }
        if (key == ScanKey.CapsLock || vk == 0x14) { btn = GamepadButtons.LeftThumb; name = "Caps"; return true; }
        if (key == ScanKey.P || vk == 0x50) { btn = GamepadButtons.Start; name = "P"; return true; }
        btn = GamepadButtons.None;
        name = string.Empty;
        return false;
    }

    private static bool TryMapSecondaryMove(ScanKey key, out MoveDirections dir)
    {
        if (key == ScanKey.ArrowUp) { dir = MoveDirections.Up; return true; }
        if (key == ScanKey.ArrowDown) { dir = MoveDirections.Down; return true; }
        if (key == ScanKey.ArrowLeft) { dir = MoveDirections.Left; return true; }
        if (key == ScanKey.ArrowRight) { dir = MoveDirections.Right; return true; }
        dir = MoveDirections.None;
        return false;
    }

    private static bool TryMapSecondaryButton(ScanKey key, out GamepadButtons btn)
    {
        if (key == ScanKey.Num0) { btn = GamepadButtons.A; return true; }
        if (key == ScanKey.RightShift) { btn = GamepadButtons.X; return true; }
        if (key == ScanKey.RightCtrl) { btn = GamepadButtons.B; return true; }
        if (key == ScanKey.Delete) { btn = GamepadButtons.Y; return true; }
        if (key == ScanKey.End) { btn = GamepadButtons.RightShoulder; return true; }
        if (key == ScanKey.NumPlus) { btn = GamepadButtons.RightTrigger; return true; }
        if (key == ScanKey.NumEnter) { btn = GamepadButtons.LeftTrigger; return true; }
        btn = GamepadButtons.None;
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Uninstall();
    }
}

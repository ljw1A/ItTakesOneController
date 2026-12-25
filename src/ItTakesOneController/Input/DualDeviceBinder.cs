using ItTakesOneController.Config;
using ItTakesOneController.Core;

namespace ItTakesOneController.Input;

public enum DualBindingSlot
{
    P1Keyboard = 0,
    P1Mouse = 1,
    P2Keyboard = 2,
    P2Mouse = 3
}

public enum DualPairingStep
{
    Idle = 0,
    WaitingP1Keyboard = 1,
    WaitingP1Mouse = 2,
    WaitingP2Keyboard = 3,
    WaitingP2Mouse = 4
}

public enum DeviceSlotHealth
{
    Unbound = 0,
    Connected = 1,
    Disconnected = 2,
    AmbiguousPortChange = 3,
    DuplicateConflict = 4
}

public readonly record struct RawDeviceInfo(
    IntPtr Handle,
    RawDeviceKind Kind,
    string DeviceId,
    string DisplayName,
    string VidPid,
    bool FromSerial,
    string DevicePath);

public sealed record DualSlotStatus(
    DualBindingSlot Slot,
    string DeviceId,
    string DisplayName,
    bool FromSerial,
    DeviceSlotHealth Health,
    string StatusText);

public sealed record DualBindingSnapshot(
    DualSlotStatus P1Keyboard,
    DualSlotStatus P1Mouse,
    DualSlotStatus P2Keyboard,
    DualSlotStatus P2Mouse,
    bool AllReady,
    string SummaryText,
    DualPairingStep PairingStep,
    string PairingPrompt,
    string? LastRejection,
    int ConnectedKeyboards,
    int ConnectedMice);

public sealed record PairingFeedback(
    bool Accepted,
    bool Completed,
    string Message,
    DualPairingStep NextStep);

/// <summary>
/// 双人双键鼠四设备绑定与配对状态机（纯逻辑，不直接调用 Win32，便于自动化单元测试）。
/// 负责：
/// - P1 键盘(W) -> P1 鼠标(左击) -> P2 键盘(W) -> P2 鼠标(左击) 顺序配对及单槽位重绑；
/// - 重复设备与合并接收器检测（明确指明已归属玩家与缺少的独立设备类型，绝不把同一设备复制给两人）；
/// - 仅按稳定 DeviceId 恢复绑定，无序列号设备换口出现歧义时强制提示重新识别，绝不静默换绑；
/// - 运行时句柄 O(1) 路由解析、整组互换与热拔出检测。
/// </summary>
public sealed class DualDeviceBinder
{
    private readonly object _lock = new();
    private readonly DeviceBindingRecord[] _bindings =
    [
        new(), new(), new(), new()
    ];

    private DeviceBindingRecord[]? _backupBeforePairing;
    private readonly List<RawDeviceInfo> _connected = [];
    private readonly Dictionary<IntPtr, PlayerSlot> _handleToKeyboardSlot = [];
    private readonly Dictionary<IntPtr, PlayerSlot> _handleToMouseSlot = [];
    private readonly Dictionary<string, PlayerSlot> _idToKeyboardSlot = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PlayerSlot> _idToMouseSlot = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool[] _wasConnected = new bool[4];

    private DualPairingStep _pairingStep = DualPairingStep.Idle;
    private bool _singleSlotMode;
    private string? _lastRejection;

    public bool IsPairing
    {
        get { lock (_lock) return _pairingStep != DualPairingStep.Idle; }
    }

    public DualPairingStep PairingStep
    {
        get { lock (_lock) return _pairingStep; }
    }

    public void LoadFromSettings(AppSettings settings)
    {
        lock (_lock)
        {
            _bindings[(int)DualBindingSlot.P1Keyboard] = settings.DualP1Keyboard?.Clone() ?? new();
            _bindings[(int)DualBindingSlot.P1Mouse] = settings.DualP1Mouse?.Clone() ?? new();
            _bindings[(int)DualBindingSlot.P2Keyboard] = settings.DualP2Keyboard?.Clone() ?? new();
            _bindings[(int)DualBindingSlot.P2Mouse] = settings.DualP2Mouse?.Clone() ?? new();
            _lastRejection = null;
            RebuildRouteTablesNoLock(out _);
        }
    }

    public void WriteToSettings(AppSettings settings)
    {
        lock (_lock)
        {
            settings.DualP1Keyboard = _bindings[(int)DualBindingSlot.P1Keyboard].Clone();
            settings.DualP1Mouse = _bindings[(int)DualBindingSlot.P1Mouse].Clone();
            settings.DualP2Keyboard = _bindings[(int)DualBindingSlot.P2Keyboard].Clone();
            settings.DualP2Mouse = _bindings[(int)DualBindingSlot.P2Mouse].Clone();
        }
    }

    /// <summary>刷新当前已连接设备列表，并返回本轮刚断开的已绑定槽位列表。</summary>
    public IReadOnlyList<DualBindingSlot> UpdateConnectedDevices(IReadOnlyList<RawDeviceInfo> devices)
    {
        lock (_lock)
        {
            _connected.Clear();
            _connected.AddRange(devices);
            RebuildRouteTablesNoLock(out var newlyDisconnected);
            return newlyDisconnected;
        }
    }

    public void StartFullPairing()
    {
        lock (_lock)
        {
            _backupBeforePairing =
            [
                _bindings[0].Clone(),
                _bindings[1].Clone(),
                _bindings[2].Clone(),
                _bindings[3].Clone()
            ];
            for (int i = 0; i < 4; i++)
                _bindings[i].Clear();

            _singleSlotMode = false;
            _pairingStep = DualPairingStep.WaitingP1Keyboard;
            _lastRejection = null;
            RebuildRouteTablesNoLock(out _);
        }
    }

    public void StartSingleSlotPairing(DualBindingSlot slot)
    {
        lock (_lock)
        {
            _backupBeforePairing =
            [
                _bindings[0].Clone(),
                _bindings[1].Clone(),
                _bindings[2].Clone(),
                _bindings[3].Clone()
            ];
            _singleSlotMode = true;
            _pairingStep = slot switch
            {
                DualBindingSlot.P1Keyboard => DualPairingStep.WaitingP1Keyboard,
                DualBindingSlot.P1Mouse => DualPairingStep.WaitingP1Mouse,
                DualBindingSlot.P2Keyboard => DualPairingStep.WaitingP2Keyboard,
                _ => DualPairingStep.WaitingP2Mouse
            };
            _lastRejection = null;
        }
    }

    public void CancelPairing()
    {
        lock (_lock)
        {
            if (_pairingStep == DualPairingStep.Idle) return;
            if (_backupBeforePairing is not null)
            {
                for (int i = 0; i < 4; i++)
                    _bindings[i] = _backupBeforePairing[i].Clone();
                _backupBeforePairing = null;
            }
            _pairingStep = DualPairingStep.Idle;
            _singleSlotMode = false;
            _lastRejection = null;
            RebuildRouteTablesNoLock(out _);
        }
    }

    public void SwapPlayers()
    {
        lock (_lock)
        {
            if (_pairingStep != DualPairingStep.Idle)
                CancelPairingNoLock();

            (_bindings[(int)DualBindingSlot.P1Keyboard], _bindings[(int)DualBindingSlot.P2Keyboard]) =
                (_bindings[(int)DualBindingSlot.P2Keyboard], _bindings[(int)DualBindingSlot.P1Keyboard]);
            (_bindings[(int)DualBindingSlot.P1Mouse], _bindings[(int)DualBindingSlot.P2Mouse]) =
                (_bindings[(int)DualBindingSlot.P2Mouse], _bindings[(int)DualBindingSlot.P1Mouse]);
            _lastRejection = null;
            RebuildRouteTablesNoLock(out _);
        }
    }

    public void SwapKeyboards()
    {
        lock (_lock)
        {
            if (_pairingStep != DualPairingStep.Idle)
                CancelPairingNoLock();

            (_bindings[(int)DualBindingSlot.P1Keyboard], _bindings[(int)DualBindingSlot.P2Keyboard]) =
                (_bindings[(int)DualBindingSlot.P2Keyboard], _bindings[(int)DualBindingSlot.P1Keyboard]);
            _lastRejection = null;
            RebuildRouteTablesNoLock(out _);
        }
    }

    public void SwapMice()
    {
        lock (_lock)
        {
            if (_pairingStep != DualPairingStep.Idle)
                CancelPairingNoLock();

            (_bindings[(int)DualBindingSlot.P1Mouse], _bindings[(int)DualBindingSlot.P2Mouse]) =
                (_bindings[(int)DualBindingSlot.P2Mouse], _bindings[(int)DualBindingSlot.P1Mouse]);
            _lastRejection = null;
            RebuildRouteTablesNoLock(out _);
        }
    }

    public void ClearAllBindings()
    {
        lock (_lock)
        {
            _backupBeforePairing = null;
            _pairingStep = DualPairingStep.Idle;
            _singleSlotMode = false;
            _lastRejection = null;
            for (int i = 0; i < 4; i++)
                _bindings[i].Clear();
            RebuildRouteTablesNoLock(out _);
        }
    }

    public PairingFeedback HandlePairingKeyDown(RawDeviceInfo device, ScanKey key)
    {
        lock (_lock)
        {
            if (_pairingStep != DualPairingStep.WaitingP1Keyboard && _pairingStep != DualPairingStep.WaitingP2Keyboard)
                return new PairingFeedback(false, false, GetPairingPromptNoLock(), _pairingStep);

            if (device.Kind != RawDeviceKind.Keyboard || string.IsNullOrWhiteSpace(device.DeviceId))
                return new PairingFeedback(false, false, "无效键盘设备，请重试。", _pairingStep);

            if (key != ScanKey.W)
            {
                string who = _pairingStep == DualPairingStep.WaitingP1Keyboard ? "P1" : "P2";
                return new PairingFeedback(false, false, $"请 {who} 按键盘上的 W 键以完成识别。", _pairingStep);
            }

            DualBindingSlot targetSlot = _pairingStep == DualPairingStep.WaitingP1Keyboard
                ? DualBindingSlot.P1Keyboard
                : DualBindingSlot.P2Keyboard;
            DualBindingSlot otherSlot = targetSlot == DualBindingSlot.P1Keyboard
                ? DualBindingSlot.P2Keyboard
                : DualBindingSlot.P1Keyboard;

            var otherBinding = _bindings[(int)otherSlot];
            if (!otherBinding.IsEmpty && string.Equals(otherBinding.DeviceId, device.DeviceId, StringComparison.OrdinalIgnoreCase))
            {
                string ownerName = otherSlot == DualBindingSlot.P1Keyboard ? "P1 键盘" : "P2 键盘";
                string msg = $"重复设备已拒绝：该键盘已归属 {ownerName}（可能共用同一接收器合并通道），无法区分；缺少独立键盘设备，请使用另一把独立键盘按 W。";
                _lastRejection = msg;
                return new PairingFeedback(false, false, msg, _pairingStep);
            }

            AssignSlotNoLock(targetSlot, device);
            _lastRejection = null;

            if (_singleSlotMode)
            {
                _pairingStep = DualPairingStep.Idle;
                _singleSlotMode = false;
                _backupBeforePairing = null;
                RebuildRouteTablesNoLock(out _);
                return new PairingFeedback(true, true, $"{SlotDisplayName(targetSlot)} 已绑定：{device.DisplayName}", _pairingStep);
            }

            _pairingStep = targetSlot == DualBindingSlot.P1Keyboard
                ? DualPairingStep.WaitingP1Mouse
                : DualPairingStep.WaitingP2Mouse;
            RebuildRouteTablesNoLock(out _);
            return new PairingFeedback(true, false, $"{SlotDisplayName(targetSlot)} 已识别：{device.DisplayName}。{GetPairingPromptNoLock()}", _pairingStep);
        }
    }

    public PairingFeedback HandlePairingMouseLeftDown(RawDeviceInfo device)
    {
        lock (_lock)
        {
            if (_pairingStep != DualPairingStep.WaitingP1Mouse && _pairingStep != DualPairingStep.WaitingP2Mouse)
                return new PairingFeedback(false, false, GetPairingPromptNoLock(), _pairingStep);

            if (device.Kind != RawDeviceKind.Mouse || string.IsNullOrWhiteSpace(device.DeviceId))
                return new PairingFeedback(false, false, "无效鼠标设备，请重试。", _pairingStep);

            DualBindingSlot targetSlot = _pairingStep == DualPairingStep.WaitingP1Mouse
                ? DualBindingSlot.P1Mouse
                : DualBindingSlot.P2Mouse;
            DualBindingSlot otherSlot = targetSlot == DualBindingSlot.P1Mouse
                ? DualBindingSlot.P2Mouse
                : DualBindingSlot.P1Mouse;

            var otherBinding = _bindings[(int)otherSlot];
            if (!otherBinding.IsEmpty && string.Equals(otherBinding.DeviceId, device.DeviceId, StringComparison.OrdinalIgnoreCase))
            {
                string ownerName = otherSlot == DualBindingSlot.P1Mouse ? "P1 鼠标" : "P2 鼠标";
                string msg = $"重复设备已拒绝：该鼠标已归属 {ownerName}（可能共用同一接收器合并通道），无法区分；缺少独立鼠标设备，请使用另一只独立鼠标左击。";
                _lastRejection = msg;
                return new PairingFeedback(false, false, msg, _pairingStep);
            }

            AssignSlotNoLock(targetSlot, device);
            _lastRejection = null;

            if (_singleSlotMode || targetSlot == DualBindingSlot.P2Mouse)
            {
                _pairingStep = DualPairingStep.Idle;
                _singleSlotMode = false;
                _backupBeforePairing = null;
                RebuildRouteTablesNoLock(out _);
                return new PairingFeedback(true, true, "四设备绑定已完成，已就绪。", _pairingStep);
            }

            _pairingStep = DualPairingStep.WaitingP2Keyboard;
            RebuildRouteTablesNoLock(out _);
            return new PairingFeedback(true, false, $"{SlotDisplayName(targetSlot)} 已识别：{device.DisplayName}。{GetPairingPromptNoLock()}", _pairingStep);
        }
    }

    public bool TryResolveKeyboardSlot(IntPtr handle, string? deviceId, out PlayerSlot slot)
    {
        lock (_lock)
        {
            if (handle != IntPtr.Zero && _handleToKeyboardSlot.TryGetValue(handle, out slot))
                return true;
            if (!string.IsNullOrEmpty(deviceId) && _idToKeyboardSlot.TryGetValue(deviceId, out slot))
                return true;
            slot = default;
            return false;
        }
    }

    public bool TryResolveMouseSlot(IntPtr handle, string? deviceId, out PlayerSlot slot)
    {
        lock (_lock)
        {
            if (handle != IntPtr.Zero && _handleToMouseSlot.TryGetValue(handle, out slot))
                return true;
            if (!string.IsNullOrEmpty(deviceId) && _idToMouseSlot.TryGetValue(deviceId, out slot))
                return true;
            slot = default;
            return false;
        }
    }

    public DualBindingSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            var s0 = EvaluateSlotNoLock(DualBindingSlot.P1Keyboard);
            var s1 = EvaluateSlotNoLock(DualBindingSlot.P1Mouse);
            var s2 = EvaluateSlotNoLock(DualBindingSlot.P2Keyboard);
            var s3 = EvaluateSlotNoLock(DualBindingSlot.P2Mouse);

            int kbdCount = _connected.Count(d => d.Kind == RawDeviceKind.Keyboard);
            int mseCount = _connected.Count(d => d.Kind == RawDeviceKind.Mouse);

            bool allReady = _pairingStep == DualPairingStep.Idle
                            && s0.Health == DeviceSlotHealth.Connected
                            && s1.Health == DeviceSlotHealth.Connected
                            && s2.Health == DeviceSlotHealth.Connected
                            && s3.Health == DeviceSlotHealth.Connected;

            string summary = BuildSummaryNoLock(s0, s1, s2, s3, allReady, kbdCount, mseCount);
            return new DualBindingSnapshot(
                s0, s1, s2, s3,
                allReady,
                summary,
                _pairingStep,
                GetPairingPromptNoLock(),
                _lastRejection,
                kbdCount,
                mseCount);
        }
    }

    public static string SlotDisplayName(DualBindingSlot slot) => slot switch
    {
        DualBindingSlot.P1Keyboard => "P1 键盘",
        DualBindingSlot.P1Mouse => "P1 鼠标",
        DualBindingSlot.P2Keyboard => "P2 键盘",
        _ => "P2 鼠标"
    };

    private void AssignSlotNoLock(DualBindingSlot slot, RawDeviceInfo device)
    {
        var rec = _bindings[(int)slot];
        rec.DeviceId = device.DeviceId;
        rec.DisplayName = device.DisplayName;
        rec.VidPid = device.VidPid;
        rec.FromSerial = device.FromSerial;
    }

    private void CancelPairingNoLock()
    {
        if (_backupBeforePairing is not null)
        {
            for (int i = 0; i < 4; i++)
                _bindings[i] = _backupBeforePairing[i].Clone();
            _backupBeforePairing = null;
        }
        _pairingStep = DualPairingStep.Idle;
        _singleSlotMode = false;
    }

    private void RebuildRouteTablesNoLock(out List<DualBindingSlot> newlyDisconnected)
    {
        _handleToKeyboardSlot.Clear();
        _handleToMouseSlot.Clear();
        _idToKeyboardSlot.Clear();
        _idToMouseSlot.Clear();
        newlyDisconnected = [];

        bool kbdDuplicate = IsDuplicateKindNoLock(DualBindingSlot.P1Keyboard, DualBindingSlot.P2Keyboard);
        bool mseDuplicate = IsDuplicateKindNoLock(DualBindingSlot.P1Mouse, DualBindingSlot.P2Mouse);

        for (int i = 0; i < 4; i++)
        {
            var slot = (DualBindingSlot)i;
            var rec = _bindings[i];
            RawDeviceKind kind = slot is DualBindingSlot.P1Keyboard or DualBindingSlot.P2Keyboard
                ? RawDeviceKind.Keyboard
                : RawDeviceKind.Mouse;
            bool isDup = kind == RawDeviceKind.Keyboard ? kbdDuplicate : mseDuplicate;

            bool nowConnected = false;
            if (!rec.IsEmpty && !isDup)
            {
                var matched = _connected.FirstOrDefault(d =>
                    d.Kind == kind && string.Equals(d.DeviceId, rec.DeviceId, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrEmpty(matched.DeviceId))
                {
                    nowConnected = true;
                    // 若设备名称最新且非空，顺便同步显示名（不改稳定 DeviceId）
                    if (!string.IsNullOrWhiteSpace(matched.DisplayName))
                        rec.DisplayName = matched.DisplayName;

                    PlayerSlot player = slot is DualBindingSlot.P1Keyboard or DualBindingSlot.P1Mouse
                        ? PlayerSlot.Player1
                        : PlayerSlot.Player2;

                    if (kind == RawDeviceKind.Keyboard)
                    {
                        if (matched.Handle != IntPtr.Zero) _handleToKeyboardSlot[matched.Handle] = player;
                        _idToKeyboardSlot[rec.DeviceId] = player;
                    }
                    else
                    {
                        if (matched.Handle != IntPtr.Zero) _handleToMouseSlot[matched.Handle] = player;
                        _idToMouseSlot[rec.DeviceId] = player;
                    }
                }
            }

            if (_wasConnected[i] && !nowConnected && !rec.IsEmpty)
            {
                newlyDisconnected.Add(slot);
            }
            _wasConnected[i] = nowConnected;
        }
    }

    private bool IsDuplicateKindNoLock(DualBindingSlot a, DualBindingSlot b)
    {
        var ra = _bindings[(int)a];
        var rb = _bindings[(int)b];
        return !ra.IsEmpty && !rb.IsEmpty
            && string.Equals(ra.DeviceId, rb.DeviceId, StringComparison.OrdinalIgnoreCase);
    }

    private DualSlotStatus EvaluateSlotNoLock(DualBindingSlot slot)
    {
        var rec = _bindings[(int)slot];
        if (rec.IsEmpty)
        {
            return new DualSlotStatus(slot, string.Empty, "未绑定", false, DeviceSlotHealth.Unbound, "待识别");
        }

        RawDeviceKind kind = slot is DualBindingSlot.P1Keyboard or DualBindingSlot.P2Keyboard
            ? RawDeviceKind.Keyboard
            : RawDeviceKind.Mouse;
        DualBindingSlot other = slot switch
        {
            DualBindingSlot.P1Keyboard => DualBindingSlot.P2Keyboard,
            DualBindingSlot.P2Keyboard => DualBindingSlot.P1Keyboard,
            DualBindingSlot.P1Mouse => DualBindingSlot.P2Mouse,
            _ => DualBindingSlot.P1Mouse
        };

        if (IsDuplicateKindNoLock(slot, other))
        {
            return new DualSlotStatus(slot, rec.DeviceId, rec.DisplayName, rec.FromSerial, DeviceSlotHealth.DuplicateConflict, "重复绑定冲突");
        }

        bool foundExact = _connected.Any(d =>
            d.Kind == kind && string.Equals(d.DeviceId, rec.DeviceId, StringComparison.OrdinalIgnoreCase));
        if (foundExact)
        {
            string tag = rec.FromSerial ? "在线 · 序列号" : "在线 · 端口";
            return new DualSlotStatus(slot, rec.DeviceId, rec.DisplayName, rec.FromSerial, DeviceSlotHealth.Connected, tag);
        }

        // 未精确匹配：若无序列号且当前存在同 VID:PID 设备，视为换口歧义，禁止自动换绑
        if (!rec.FromSerial && !string.IsNullOrWhiteSpace(rec.VidPid) && rec.VidPid != "0000:0000")
        {
            bool sameModelOnline = _connected.Any(d =>
                d.Kind == kind && string.Equals(d.VidPid, rec.VidPid, StringComparison.OrdinalIgnoreCase));
            if (sameModelOnline)
            {
                return new DualSlotStatus(slot, rec.DeviceId, rec.DisplayName, rec.FromSerial, DeviceSlotHealth.AmbiguousPortChange, "换口歧义 · 需重绑");
            }
        }

        return new DualSlotStatus(slot, rec.DeviceId, rec.DisplayName, rec.FromSerial, DeviceSlotHealth.Disconnected, "已断开");
    }

    private string GetPairingPromptNoLock() => _pairingStep switch
    {
        DualPairingStep.WaitingP1Keyboard => "步骤 1/4：请 P1 在自己的键盘上按 W 键（配对期间不向手柄发动作）",
        DualPairingStep.WaitingP1Mouse => "步骤 2/4：请 P1 单击自己鼠标的左键",
        DualPairingStep.WaitingP2Keyboard => "步骤 3/4：请 P2 在自己的键盘上按 W 键",
        DualPairingStep.WaitingP2Mouse => "步骤 4/4：请 P2 单击自己鼠标的左键",
        _ => "点击「开始配对」，依次完成 P1 键盘(W) → P1 鼠标(左击) → P2 键盘(W) → P2 鼠标(左击)"
    };

    private string BuildSummaryNoLock(
        DualSlotStatus p1K,
        DualSlotStatus p1M,
        DualSlotStatus p2K,
        DualSlotStatus p2M,
        bool allReady,
        int kbdCount,
        int mseCount)
    {
        if (_pairingStep != DualPairingStep.Idle)
            return _lastRejection ?? GetPairingPromptNoLock();

        if (!string.IsNullOrEmpty(_lastRejection))
            return _lastRejection;

        if (allReady)
            return $"四设备已就绪（检测到 {kbdCount} 键盘 / {mseCount} 鼠标），进「选择角色」按 F12 开启双柄独立接管。";

        var issues = new List<string>(4);
        foreach (var s in new[] { p1K, p1M, p2K, p2M })
        {
            if (s.Health == DeviceSlotHealth.Connected) continue;
            issues.Add($"{SlotDisplayName(s.Slot)}({s.StatusText})");
        }

        string missingHint = string.Empty;
        if (kbdCount < 2 && mseCount < 2)
            missingHint = " · 当前系统独立键盘与鼠标均不足 2 台";
        else if (kbdCount < 2)
            missingHint = " · 当前系统独立键盘不足 2 台（合并接收器无法区分）";
        else if (mseCount < 2)
            missingHint = " · 当前系统独立鼠标不足 2 台（合并接收器无法区分）";

        return $"待就绪：{string.Join("、", issues)}{missingHint}";
    }
}

// Per-device Raw Input enumeration, handle lifecycle, and packet decoding adapted from
// UCR-Next v0.24.0 (src/UcrNext.Devices/RawInputProvider.cs)
// Copyright (c) 2026 Quincy - Licensed under the MIT License.
// See THIRD-PARTY-NOTICES.md in the repository root for full license text.

using System.Runtime.InteropServices;

namespace ItTakesOneController.Input;

public readonly record struct RawKeyboardPacket(
    RawDeviceInfo Device,
    ScanKey Key,
    bool IsDown,
    ushort VirtualKey);

public readonly record struct RawMousePacket(
    RawDeviceInfo Device,
    int DeltaX,
    int DeltaY,
    bool IsRelative,
    ushort ButtonFlags);

/// <summary>
/// 统一单窗口 Raw Input 管理器：
/// - 在主窗口上一次性注册键盘与鼠标（RIDEV_INPUTSINK | RIDEV_DEVNOTIFY），避免同进程多注册器覆盖；
/// - 基于 hDevice 精确解析物理设备身份、处理热插拔（WM_INPUT_DEVICE_CHANGE）与同型号序列号冲突消歧；
/// - 忽略 hDevice == 0 的软件注入输入（防止 SendInput 回路）。
/// </summary>
public sealed class RawInputDeviceManager : IDisposable
{
    private sealed class DeviceEntry
    {
        public required IntPtr Handle;
        public required RawDeviceKind Kind;
        public required string DeviceId;
        public required string BaseName;
        public required string DisplayName;
        public required string VidPid;
        public required string Key;
        public required bool FromSerial;
        public required string DevicePath;

        public RawDeviceInfo ToInfo() => new(Handle, Kind, DeviceId, DisplayName, VidPid, FromSerial, DevicePath);
    }

    private readonly object _lock = new();
    private readonly Dictionary<IntPtr, DeviceEntry> _byHandle = [];
    private byte[] _buffer = new byte[128];
    private IntPtr _registeredHwnd = IntPtr.Zero;
    private bool _disposed;

    public bool IsRegistered => _registeredHwnd != IntPtr.Zero;

    public event Action<RawKeyboardPacket>? KeyboardInputReceived;
    public event Action<RawMousePacket>? MouseInputReceived;
    public event Action<IReadOnlyList<RawDeviceInfo>>? DevicesChanged;

    public bool Register(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (_registeredHwnd == hwnd) return true;

        var devices = new[]
        {
            new NativeMethods.RAWINPUTDEVICE
            {
                usUsagePage = 0x01,
                usUsage = 0x02, // 鼠标
                dwFlags = NativeMethods.RIDEV_INPUTSINK | NativeMethods.RIDEV_DEVNOTIFY,
                hwndTarget = hwnd
            },
            new NativeMethods.RAWINPUTDEVICE
            {
                usUsagePage = 0x01,
                usUsage = 0x06, // 键盘
                dwFlags = NativeMethods.RIDEV_INPUTSINK | NativeMethods.RIDEV_DEVNOTIFY,
                hwndTarget = hwnd
            }
        };

        bool ok = NativeMethods.RegisterRawInputDevices(
            devices,
            (uint)devices.Length,
            (uint)Marshal.SizeOf<NativeMethods.RAWINPUTDEVICE>());

        if (ok)
        {
            _registeredHwnd = hwnd;
            Rescan();
        }

        return ok;
    }

    public void Unregister()
    {
        if (_registeredHwnd == IntPtr.Zero) return;
        try
        {
            var remove = new[]
            {
                new NativeMethods.RAWINPUTDEVICE
                {
                    usUsagePage = 0x01,
                    usUsage = 0x02,
                    dwFlags = NativeMethods.RIDEV_REMOVE,
                    hwndTarget = IntPtr.Zero
                },
                new NativeMethods.RAWINPUTDEVICE
                {
                    usUsagePage = 0x01,
                    usUsage = 0x06,
                    dwFlags = NativeMethods.RIDEV_REMOVE,
                    hwndTarget = IntPtr.Zero
                }
            };
            _ = NativeMethods.RegisterRawInputDevices(
                remove,
                (uint)remove.Length,
                (uint)Marshal.SizeOf<NativeMethods.RAWINPUTDEVICE>());
        }
        catch { }
        _registeredHwnd = IntPtr.Zero;
    }

    public IReadOnlyList<RawDeviceInfo> GetConnectedDevices()
    {
        lock (_lock)
        {
            return _byHandle.Values
                .OrderBy(d => d.Kind)
                .ThenBy(d => d.DeviceId, StringComparer.OrdinalIgnoreCase)
                .Select(d => d.ToInfo())
                .ToList();
        }
    }

    public void Rescan()
    {
        uint count = 0;
        uint itemSize = (uint)Marshal.SizeOf<NativeMethods.RAWINPUTDEVICELIST>();
        if (NativeMethods.GetRawInputDeviceList(null, ref count, itemSize) != 0 || count == 0)
            return;

        var list = new NativeMethods.RAWINPUTDEVICELIST[count];
        if (NativeMethods.GetRawInputDeviceList(list, ref count, itemSize) == unchecked((uint)-1))
            return;

        IReadOnlyList<RawDeviceInfo> snapshot;
        lock (_lock)
        {
            var liveHandles = new HashSet<IntPtr>();
            for (int i = 0; i < count; i++)
            {
                var item = list[i];
                if (item.dwType != NativeMethods.RIM_TYPEKEYBOARD && item.dwType != NativeMethods.RIM_TYPEMOUSE)
                    continue;
                if (item.hDevice == IntPtr.Zero)
                    continue;

                liveHandles.Add(item.hDevice);
                GetOrCreateNoLock(
                    item.hDevice,
                    item.dwType == NativeMethods.RIM_TYPEKEYBOARD ? RawDeviceKind.Keyboard : RawDeviceKind.Mouse);
            }

            var removed = _byHandle.Keys.Where(h => !liveHandles.Contains(h)).ToList();
            foreach (var h in removed)
                _byHandle.Remove(h);

            RenumberDisplayNamesNoLock();
            snapshot = _byHandle.Values
                .OrderBy(d => d.Kind)
                .ThenBy(d => d.DeviceId, StringComparer.OrdinalIgnoreCase)
                .Select(d => d.ToInfo())
                .ToList();
        }

        DevicesChanged?.Invoke(snapshot);
    }

    public void ProcessDeviceChangeMessage(IntPtr wParam, IntPtr lParam)
    {
        int change = wParam.ToInt32();
        if (change == NativeMethods.GIDC_ARRIVAL || change == NativeMethods.GIDC_REMOVAL)
        {
            try { Rescan(); } catch { }
        }
    }

    public void ProcessRawInputMessage(IntPtr hRawInput)
    {
        if (_registeredHwnd == IntPtr.Zero) return;

        uint headerSize = (uint)Marshal.SizeOf<NativeMethods.RAWINPUTHEADER>();
        uint size = 0;
        _ = NativeMethods.GetRawInputData(hRawInput, NativeMethods.RID_INPUT, IntPtr.Zero, ref size, headerSize);
        if (size < headerSize || size > 4096) return;

        if (_buffer.Length < size)
            _buffer = new byte[size];

        uint readSize = (uint)_buffer.Length;
        var pin = GCHandle.Alloc(_buffer, GCHandleType.Pinned);
        try
        {
            if (NativeMethods.GetRawInputData(hRawInput, NativeMethods.RID_INPUT, pin.AddrOfPinnedObject(), ref readSize, headerSize) == unchecked((uint)-1))
                return;
        }
        finally
        {
            pin.Free();
        }

        uint type = BitConverter.ToUInt32(_buffer, 0);
        IntPtr hDevice = IntPtr.Size == 8
            ? (IntPtr)BitConverter.ToInt64(_buffer, 8)
            : (IntPtr)BitConverter.ToInt32(_buffer, 8);

        // 忽略 SendInput 等软件注入事件（hDevice == 0）
        if (hDevice == IntPtr.Zero) return;

        int payloadOffset = (int)headerSize;

        if (type == NativeMethods.RIM_TYPEKEYBOARD)
        {
            if (readSize < payloadOffset + 12) return;
            ushort makeCode = BitConverter.ToUInt16(_buffer, payloadOffset);
            ushort flags = BitConverter.ToUInt16(_buffer, payloadOffset + 2);
            ushort vKey = BitConverter.ToUInt16(_buffer, payloadOffset + 6);

            // 忽略硬件溢出/伪造扫描码以及 E1 Pause 前缀的附加字节
            if (makeCode == 0 || makeCode == 0xFF || (flags & NativeMethods.RI_KEY_E1) != 0)
                return;

            bool isDown = (flags & NativeMethods.RI_KEY_BREAK) == 0;
            bool isExtended = (flags & NativeMethods.RI_KEY_E0) != 0;
            var scanKey = new ScanKey((uint)(makeCode & 0xFF), isExtended);

            RawDeviceInfo info;
            lock (_lock)
            {
                info = GetOrCreateNoLock(hDevice, RawDeviceKind.Keyboard).ToInfo();
            }

            KeyboardInputReceived?.Invoke(new RawKeyboardPacket(info, scanKey, isDown, vKey));
            return;
        }

        if (type == NativeMethods.RIM_TYPEMOUSE)
        {
            if (readSize < payloadOffset + 20) return;
            ushort mFlags = BitConverter.ToUInt16(_buffer, payloadOffset);
            ushort buttonFlags = BitConverter.ToUInt16(_buffer, payloadOffset + 4);
            int dx = BitConverter.ToInt32(_buffer, payloadOffset + 12);
            int dy = BitConverter.ToInt32(_buffer, payloadOffset + 16);
            bool isRelative = (mFlags & NativeMethods.MOUSE_MOVE_ABSOLUTE) == 0;

            RawDeviceInfo info;
            lock (_lock)
            {
                info = GetOrCreateNoLock(hDevice, RawDeviceKind.Mouse).ToInfo();
            }

            MouseInputReceived?.Invoke(new RawMousePacket(info, dx, dy, isRelative, buttonFlags));
        }
    }

    private DeviceEntry GetOrCreateNoLock(IntPtr handle, RawDeviceKind kind)
    {
        if (_byHandle.TryGetValue(handle, out var existing))
            return existing;

        string path = QueryDeviceName(handle) ?? string.Empty;
        string id = RawDeviceIdentity.BuildStableId(kind, path, handle, out var keyInfo);

        // 若同一稳定 ID 已存在：
        // - 旧句柄已失效或路径一致：视为同设备热插拔重连，迁移条目到新句柄；
        // - 旧句柄仍存活且路径不同（如两台克隆硬件回报相同序列号）：用路径哈希消歧。
        var same = _byHandle.FirstOrDefault(kv => string.Equals(kv.Value.DeviceId, id, StringComparison.OrdinalIgnoreCase));
        if (same.Value is not null)
        {
            if (string.Equals(same.Value.DevicePath, path, StringComparison.OrdinalIgnoreCase)
                || QueryDeviceName(same.Key) is null)
            {
                _byHandle.Remove(same.Key);
                same.Value.Handle = handle;
                same.Value.DevicePath = path;
                _byHandle[handle] = same.Value;
                return same.Value;
            }

            id = RawDeviceIdentity.DisambiguateDuplicateId(id, path);
        }

        string? product = HidDeviceNames.Describe(path);
        string kindZh = kind == RawDeviceKind.Keyboard ? "键盘" : "鼠标";
        string baseName = !string.IsNullOrWhiteSpace(product)
            ? $"{product} ({kindZh})"
            : HidDeviceNames.BuildFallbackName(kind, path, keyInfo.VidPid);

        var entry = new DeviceEntry
        {
            Handle = handle,
            Kind = kind,
            DeviceId = id,
            BaseName = baseName,
            DisplayName = baseName,
            VidPid = keyInfo.VidPid,
            Key = keyInfo.Key,
            FromSerial = keyInfo.FromSerial,
            DevicePath = path
        };

        _byHandle[handle] = entry;
        RenumberDisplayNamesNoLock();
        return entry;
    }

    private void RenumberDisplayNamesNoLock()
    {
        foreach (var group in _byHandle.Values.GroupBy(d => (d.Kind, d.BaseName), EqualityComparer<(RawDeviceKind, string)>.Default))
        {
            var ordered = group.OrderBy(d => d.Key, StringComparer.Ordinal).ThenBy(d => d.DeviceId, StringComparer.Ordinal).ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                ordered[i].DisplayName = ordered.Count > 1
                    ? $"{ordered[i].BaseName} #{i + 1}"
                    : ordered[i].BaseName;
            }
        }
    }

    private static string? QueryDeviceName(IntPtr handle)
    {
        uint chars = 0;
        _ = NativeMethods.GetRawInputDeviceInfo(handle, NativeMethods.RIDI_DEVICENAME, IntPtr.Zero, ref chars);
        if (chars == 0 || chars > 1024) return null;

        IntPtr buf = Marshal.AllocHGlobal((int)chars * 2);
        try
        {
            if (NativeMethods.GetRawInputDeviceInfo(handle, NativeMethods.RIDI_DEVICENAME, buf, ref chars) == unchecked((uint)-1))
                return null;
            return Marshal.PtrToStringUni(buf)?.TrimEnd('\0');
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Unregister();
    }
}

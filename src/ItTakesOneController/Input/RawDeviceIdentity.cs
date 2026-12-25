// Adapted from UCR-Next v0.24.0 (src/UcrNext.Devices/DeviceKeys.cs)
// Copyright (c) 2026 Quincy - Licensed under the MIT License.
// See THIRD-PARTY-NOTICES.md in the repository root for full license text.

using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace ItTakesOneController.Input;

public enum RawDeviceKind
{
    Keyboard,
    Mouse
}

/// <summary>
/// 为单台物理输入设备生成稳定的持久标识，用于区分同型号键盘或鼠标。
/// - USB 设备优先使用序列号（跨 USB 口稳定），无序列号时使用 USB 父节点端口哈希并保留 MI/COL 接口后缀；
/// - 蓝牙 GATT HID 设备提取唯一设备 MAC 地址并保留接口/集合后缀；
/// - PS/2、ACPI、I2C 等非 USB 设备回退到实例路径哈希。
/// </summary>
public static class RawDeviceIdentity
{
    public const string KeyboardPrefix = "rawkbd:";
    public const string MousePrefix = "rawmouse:";

    public readonly record struct KeyInfo(
        string Key,
        bool FromSerial,
        string VidPid,
        string InterfaceSuffix);

    private static readonly Regex MiRegex = new(@"&MI_([0-9A-F]{2})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ColRegex = new(@"&COL([0-9A-F]{2})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex UsbVidPidRegex = new(@"VID_([0-9A-F]{4}).*?PID_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex BtVidPidRegex = new(@"VID&[0-9A-F]{0,2}([0-9A-F]{4})_PID&([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex BtMacRegex = new(@"_([0-9A-F]{12})(?:&|#|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Dictionary<string, KeyInfo> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static KeyInfo Compute(string devicePath, Func<string, string?>? usbAncestorResolver = null)
    {
        if (usbAncestorResolver is null)
        {
            lock (Cache)
            {
                if (Cache.TryGetValue(devicePath, out var cached))
                    return cached;
                var computed = ComputeCore(devicePath, ResolveUsbDeviceAncestor);
                Cache[devicePath] = computed;
                return computed;
            }
        }

        return ComputeCore(devicePath, usbAncestorResolver);
    }

    public static string BuildStableId(RawDeviceKind kind, string devicePath, IntPtr handle, out KeyInfo keyInfo, Func<string, string?>? usbAncestorResolver = null)
    {
        string prefix = kind == RawDeviceKind.Keyboard ? KeyboardPrefix : MousePrefix;
        if (string.IsNullOrWhiteSpace(devicePath))
        {
            keyInfo = new KeyInfo("H" + handle.ToInt64().ToString("X"), false, "0000:0000", string.Empty);
            return $"{prefix}{keyInfo.VidPid}@{keyInfo.Key}";
        }

        keyInfo = Compute(devicePath, usbAncestorResolver);
        return $"{prefix}{keyInfo.VidPid}@{keyInfo.Key}";
    }

    public static string DisambiguateDuplicateId(string existingId, string devicePath)
        => $"{existingId}~{Hash(devicePath)}";

    private static KeyInfo ComputeCore(string path, Func<string, string?> usbAncestorResolver)
    {
        string suffix = string.Empty;
        var mi = MiRegex.Match(path);
        if (mi.Success) suffix += "." + mi.Groups[1].Value.ToUpperInvariant();
        var col = ColRegex.Match(path);
        if (col.Success) suffix += "." + col.Groups[1].Value.ToUpperInvariant();

        string vidPid = ExtractVidPid(path);
        string instanceId = InstanceIdFromPath(path);

        // 1. 优先尝试 USB 父节点（带硬件序列号或物理端口标识）
        string? usb = usbAncestorResolver(instanceId);
        if (!string.IsNullOrWhiteSpace(usb))
        {
            string last = usb[(usb.LastIndexOf('\\') + 1)..];
            // 端口生成的实例 ID 形如 "6&2a1b3c4d&0&3"，包含 '&'；真实硬件序列号不含 '&'
            if (!last.Contains('&') && last.Length > 0)
                return new KeyInfo(CleanSerial(last) + suffix, true, vidPid, suffix);
            return new KeyInfo("P" + Hash(usb) + suffix, false, vidPid, suffix);
        }

        // 2. 蓝牙 GATT HID 设备通常携带唯一 12 位十六进制 MAC 地址，可视作跨连接稳定序列号
        var btMac = BtMacRegex.Match(path);
        if (btMac.Success)
        {
            return new KeyInfo("BT" + btMac.Groups[1].Value.ToUpperInvariant() + suffix, true, vidPid, suffix);
        }

        // 3. PS/2、ACPI、I2C 或其它非 USB 设备：按实例路径哈希
        string hashTarget = instanceId.Length > 0 ? instanceId : path;
        return new KeyInfo("P" + Hash(hashTarget) + suffix, false, vidPid, suffix);
    }

    public static string ExtractVidPid(string path)
    {
        if (string.IsNullOrEmpty(path)) return "0000:0000";

        var usb = UsbVidPidRegex.Match(path);
        if (usb.Success)
            return $"{usb.Groups[1].Value.ToUpperInvariant()}:{usb.Groups[2].Value.ToUpperInvariant()}";

        var bt = BtVidPidRegex.Match(path);
        if (bt.Success)
            return $"{bt.Groups[1].Value.ToUpperInvariant()}:{bt.Groups[2].Value.ToUpperInvariant()}";

        return "0000:0000";
    }

    public static string InstanceIdFromPath(string path)
    {
        var p = path;
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\??\", StringComparison.Ordinal))
            p = p[4..];
        int guidStart = p.LastIndexOf("#{", StringComparison.Ordinal);
        if (guidStart >= 0) p = p[..guidStart];
        return p.Replace('#', '\\');
    }

    public static string Hash(string s)
    {
        uint h = 2166136261;
        foreach (char c in s.ToUpperInvariant())
        {
            h ^= c;
            h *= 16777619;
        }
        return h.ToString("X8");
    }

    private static string CleanSerial(string serial)
    {
        var sb = new StringBuilder();
        foreach (char c in serial)
        {
            if (char.IsLetterOrDigit(c))
                sb.Append(char.ToUpperInvariant(c));
        }
        var cleaned = sb.ToString();
        return cleaned.Length > 24 ? cleaned[..24] : cleaned;
    }

    private static string? ResolveUsbDeviceAncestor(string instanceId)
    {
        try
        {
            if (instanceId.Length == 0 || CM_Locate_DevNodeW(out uint node, instanceId, 0) != 0)
                return null;

            for (int level = 0; level < 5; level++)
            {
                string? id = QueryDeviceId(node);
                if (id is null) return null;
                if (id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase)
                    && !id.Contains("&MI_", StringComparison.OrdinalIgnoreCase))
                {
                    return id;
                }

                if (CM_Get_Parent(out uint parent, node, 0) != 0)
                    return null;
                node = parent;
            }
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        return null;
    }

    private static string? QueryDeviceId(uint node)
    {
        var sb = new StringBuilder(512);
        return CM_Get_Device_IDW(node, sb, sb.Capacity, 0) == 0 ? sb.ToString() : null;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_Parent(out uint parent, uint devInst, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_IDW(uint devInst, StringBuilder buffer, int bufferLen, uint flags);
}

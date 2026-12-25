// Adapted from UCR-Next v0.24.0 (src/UcrNext.Devices/HidNames.cs)
// Copyright (c) 2026 Quincy - Licensed under the MIT License.
// See THIRD-PARTY-NOTICES.md in the repository root for full license text.

using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ItTakesOneController.Input;

/// <summary>
/// 读取 USB/HID 设备自身上报的产品与厂商名称（无需写权限，即使系统独占键盘/鼠标也可查询）。
/// </summary>
public static class HidDeviceNames
{
    public static string? Describe(string devicePath)
    {
        if (string.IsNullOrEmpty(devicePath)) return null;
        try
        {
            using var handle = CreateFile(
                devicePath,
                0,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                0,
                IntPtr.Zero);
            if (handle.IsInvalid) return null;

            string? product = ReadString(handle, HidD_GetProductString);
            if (string.IsNullOrWhiteSpace(product)) return null;

            string? maker = ReadString(handle, HidD_GetManufacturerString);
            return string.IsNullOrWhiteSpace(maker) || product.Contains(maker, StringComparison.OrdinalIgnoreCase)
                ? product
                : $"{product} ({maker})";
        }
        catch
        {
            return null;
        }
    }

    public static string BuildFallbackName(RawDeviceKind kind, string devicePath, string vidPid)
    {
        string kindZh = kind == RawDeviceKind.Keyboard ? "键盘" : "鼠标";
        if (devicePath.Contains(@"ACPI\", StringComparison.OrdinalIgnoreCase)
            || devicePath.Contains(@"ACPI#", StringComparison.OrdinalIgnoreCase))
        {
            return $"内置 PS/2 {kindZh}";
        }

        if (devicePath.Contains("ELAN", StringComparison.OrdinalIgnoreCase)
            || devicePath.Contains("SYN", StringComparison.OrdinalIgnoreCase))
        {
            return $"内置触控板 ({kindZh})";
        }

        if (devicePath.Contains("{00001812-0000-1000-8000-00805f9b34fb}", StringComparison.OrdinalIgnoreCase))
        {
            return vidPid != "0000:0000" ? $"蓝牙 {kindZh} ({vidPid})" : $"蓝牙 {kindZh}";
        }

        if (vidPid != "0000:0000")
            return $"{kindZh} {vidPid}";

        return $"{kindZh} (内置/系统设备)";
    }

    private delegate bool HidStringGetter(SafeFileHandle handle, byte[] buffer, int length);

    private static string? ReadString(SafeFileHandle handle, HidStringGetter getter)
    {
        var buf = new byte[512];
        if (!getter(handle, buf, buf.Length)) return null;
        string s = Encoding.Unicode.GetString(buf);
        int nul = s.IndexOf('\0');
        string trimmed = (nul >= 0 ? s[..nul] : s).Trim();
        return trimmed.Length > 0 ? trimmed : null;
    }

    private const uint FILE_SHARE_READ = 1;
    private const uint FILE_SHARE_WRITE = 2;
    private const uint OPEN_EXISTING = 3;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string name,
        uint access,
        uint share,
        IntPtr security,
        uint disposition,
        uint flags,
        IntPtr template);

    [DllImport("hid.dll")]
    private static extern bool HidD_GetProductString(SafeFileHandle handle, byte[] buffer, int length);

    [DllImport("hid.dll")]
    private static extern bool HidD_GetManufacturerString(SafeFileHandle handle, byte[] buffer, int length);
}

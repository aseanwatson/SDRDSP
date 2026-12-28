using System.Globalization;
using System.Runtime.InteropServices;

namespace SDRDSP;

internal static class UsbDeviceReset
{
    private const int O_WRONLY = 0x0001;
    private const int O_CLOEXEC = 0x80000;
    private const uint UsbDevFsReset = 0x5514; // _IO('U', 20)

    private static readonly (string VendorId, string ProductId)[] KnownRtlSdrIds =
    [
        ("0bda", "2838"),
        ("0bda", "2832"),
    ];

    internal static bool TryResetRtlSdr(string? serial = null, TextWriter? log = null)
    {
        if (!OperatingSystem.IsLinux())
            return false;

        string? devicePath = FindRtlSdrDevicePath("/sys/bus/usb/devices", "/dev/bus/usb", serial);
        if (devicePath is null)
        {
            log?.WriteLine("[watchdog] Could not locate RTL-SDR USB device node for reset.");
            return false;
        }

        log?.WriteLine($"[watchdog] Resetting RTL-SDR USB device {devicePath}...");
        int fd = Open(devicePath, O_WRONLY | O_CLOEXEC);
        if (fd < 0)
        {
            int errno = Marshal.GetLastPInvokeError();
            log?.WriteLine($"[watchdog] Failed to open {devicePath} for USB reset (errno={errno}).");
            return false;
        }

        try
        {
            int rc = Ioctl(fd, UsbDevFsReset, 0);
            if (rc < 0)
            {
                int errno = Marshal.GetLastPInvokeError();
                log?.WriteLine($"[watchdog] USBDEVFS_RESET failed on {devicePath} (errno={errno}).");
                return false;
            }

            log?.WriteLine($"[watchdog] USBDEVFS_RESET succeeded on {devicePath}.");
            return true;
        }
        finally
        {
            Close(fd);
        }
    }

    internal static string? FindRtlSdrDevicePath(string sysUsbDevicesRoot, string devBusUsbRoot, string? serial)
    {
        if (!Directory.Exists(sysUsbDevicesRoot))
            return null;

        string? targetSerial = string.IsNullOrWhiteSpace(serial) ? null : serial.Trim();
        string? firstMatch = null;

        foreach (string dir in Directory.EnumerateDirectories(sysUsbDevicesRoot))
        {
            string? vid = ReadTrimmed(Path.Combine(dir, "idVendor"));
            string? pid = ReadTrimmed(Path.Combine(dir, "idProduct"));
            if (vid is null || pid is null)
                continue;

            if (!IsKnownRtlSdr(vid, pid))
                continue;

            string? busText = ReadTrimmed(Path.Combine(dir, "busnum"));
            string? devText = ReadTrimmed(Path.Combine(dir, "devnum"));
            if (!int.TryParse(busText, NumberStyles.None, CultureInfo.InvariantCulture, out int bus) ||
                !int.TryParse(devText, NumberStyles.None, CultureInfo.InvariantCulture, out int dev))
                continue;

            string candidate = Path.Combine(devBusUsbRoot, bus.ToString("D3", CultureInfo.InvariantCulture), dev.ToString("D3", CultureInfo.InvariantCulture));
            if (targetSerial is null)
                return candidate;

            string? deviceSerial = ReadTrimmed(Path.Combine(dir, "serial"));
            if (string.Equals(deviceSerial, targetSerial, StringComparison.OrdinalIgnoreCase))
                return candidate;

            firstMatch ??= candidate;
        }

        return targetSerial is null ? firstMatch : null;
    }

    private static bool IsKnownRtlSdr(string vendorId, string productId)
    {
        foreach (var (vid, pid) in KnownRtlSdrIds)
        {
            if (string.Equals(vendorId, vid, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(productId, pid, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string? ReadTrimmed(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open(string pathname, int flags);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static extern int Ioctl(int fd, uint request, nint arg);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int Close(int fd);
}

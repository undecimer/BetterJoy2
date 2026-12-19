using System;
using System.IO;
using System.Runtime.InteropServices;

namespace BetterJoy.Linux.Switch2.Usb;

/// <summary>
/// Minimal P/Invoke wrapper around libusb-1.0.so.0 for Switch 2 vendor bulk command channels.
/// Endpoint/interface discovery uses sysfs directly to avoid C struct-layout drift across libusb versions.
/// </summary>
internal static partial class LibUsbNative
{
    private const string Lib = "libusb-1.0.so.0";

    [LibraryImport(Lib, EntryPoint = "libusb_init")]
    public static partial int Init(out IntPtr ctx);

    [LibraryImport(Lib, EntryPoint = "libusb_exit")]
    public static partial void Exit(IntPtr ctx);

    [LibraryImport(Lib, EntryPoint = "libusb_open_device_with_vid_pid")]
    public static partial IntPtr OpenDeviceWithVidPid(IntPtr ctx, ushort vendorId, ushort productId);

    [LibraryImport(Lib, EntryPoint = "libusb_close")]
    public static partial void Close(IntPtr devHandle);

    [LibraryImport(Lib, EntryPoint = "libusb_set_auto_detach_kernel_driver")]
    public static partial int SetAutoDetachKernelDriver(IntPtr devHandle, int enable);

    [LibraryImport(Lib, EntryPoint = "libusb_claim_interface")]
    public static partial int ClaimInterface(IntPtr devHandle, int interfaceNumber);

    [LibraryImport(Lib, EntryPoint = "libusb_release_interface")]
    public static partial int ReleaseInterface(IntPtr devHandle, int interfaceNumber);

    [LibraryImport(Lib, EntryPoint = "libusb_bulk_transfer")]
    public static partial int BulkTransfer(
        IntPtr devHandle,
        byte endpoint,
        ref byte data,
        int length,
        out int transferred,
        uint timeoutMs);

    public readonly record struct VendorBulkEndpoints(int InterfaceNumber, byte BulkOutEndpoint, byte BulkInEndpoint);

    /// <summary>
    /// Scans /sys/bus/usb/devices for a matching VID:PID vendor-specific interface (class 0xFF)
    /// exposing bulk OUT (and optionally bulk IN) endpoints.
    /// </summary>
    public static VendorBulkEndpoints? FindVendorBulkEndpoints(ushort vendorId, ushort productId, bool requireBulkIn)
    {
        const string usbRoot = "/sys/bus/usb/devices";
        if (!Directory.Exists(usbRoot))
        {
            return null;
        }

        var vidHex = vendorId.ToString("x4");
        var pidHex = productId.ToString("x4");

        foreach (var devDir in Directory.EnumerateDirectories(usbRoot))
        {
            var vidFile = Path.Combine(devDir, "idVendor");
            var pidFile = Path.Combine(devDir, "idProduct");
            if (!File.Exists(vidFile) || !File.Exists(pidFile))
            {
                continue;
            }

            if (!string.Equals(File.ReadAllText(vidFile).Trim(), vidHex, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(File.ReadAllText(pidFile).Trim(), pidHex, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var devName = Path.GetFileName(devDir);
            foreach (var ifaceDir in Directory.EnumerateDirectories(usbRoot, $"{devName}:*"))
            {
                var ifaceNumFile = Path.Combine(ifaceDir, "bInterfaceNumber");
                var ifaceClassFile = Path.Combine(ifaceDir, "bInterfaceClass");
                if (!File.Exists(ifaceNumFile) || !File.Exists(ifaceClassFile))
                {
                    continue;
                }

                var ifaceClass = File.ReadAllText(ifaceClassFile).Trim();
                // Skip HID (03) and Audio (01) interfaces; look for vendor-specific (ff)
                if (!string.Equals(ifaceClass, "ff", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!int.TryParse(File.ReadAllText(ifaceNumFile).Trim(), System.Globalization.NumberStyles.HexNumber, null, out var ifaceNum))
                {
                    continue;
                }

                byte bulkOut = 0;
                byte bulkIn = 0;

                foreach (var epDir in Directory.EnumerateDirectories(ifaceDir, "ep_*"))
                {
                    var typeFile = Path.Combine(epDir, "type");
                    var addrFile = Path.Combine(epDir, "bEndpointAddress");
                    if (!File.Exists(typeFile) || !File.Exists(addrFile))
                    {
                        continue;
                    }

                    if (!string.Equals(File.ReadAllText(typeFile).Trim(), "Bulk", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!byte.TryParse(File.ReadAllText(addrFile).Trim(), System.Globalization.NumberStyles.HexNumber, null, out var addr))
                    {
                        continue;
                    }

                    if ((addr & 0x80) != 0 && bulkIn == 0) bulkIn = addr;
                    else if ((addr & 0x80) == 0 && bulkOut == 0) bulkOut = addr;
                }

                if (bulkOut != 0 && (!requireBulkIn || bulkIn != 0))
                {
                    return new VendorBulkEndpoints(ifaceNum, bulkOut, bulkIn);
                }
            }
        }

        return null;
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace BetterJoy.Linux.Switch2.Usb;

/// <summary>
/// Minimal P/Invoke wrapper around libusb-1.0.so.0 for Switch 2 USB HID (Interface 0 HidHide)
/// and vendor bulk command channels. Endpoint/interface discovery uses sysfs directly to avoid
/// C struct-layout drift across libusb versions.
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

    [LibraryImport(Lib, EntryPoint = "libusb_get_device_list")]
    public static partial nint GetDeviceList(IntPtr ctx, out IntPtr list);

    [LibraryImport(Lib, EntryPoint = "libusb_free_device_list")]
    public static partial void FreeDeviceList(IntPtr list, int unrefDevices);

    [LibraryImport(Lib, EntryPoint = "libusb_get_bus_number")]
    public static partial byte GetBusNumber(IntPtr dev);

    [LibraryImport(Lib, EntryPoint = "libusb_get_device_address")]
    public static partial byte GetDeviceAddress(IntPtr dev);

    [LibraryImport(Lib, EntryPoint = "libusb_open")]
    public static partial int Open(IntPtr dev, out IntPtr devHandle);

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

    [LibraryImport(Lib, EntryPoint = "libusb_interrupt_transfer")]
    public static partial int InterruptTransfer(
        IntPtr devHandle,
        byte endpoint,
        ref byte data,
        int length,
        out int transferred,
        uint timeoutMs);

    [LibraryImport(Lib, EntryPoint = "libusb_control_transfer")]
    public static partial int ControlTransfer(
        IntPtr devHandle,
        byte requestType,
        byte request,
        ushort value,
        ushort index,
        ref byte data,
        ushort length,
        uint timeoutMs);

    public readonly record struct VendorBulkEndpoints(int InterfaceNumber, byte BulkOutEndpoint, byte BulkInEndpoint);

    public readonly record struct Switch2UsbDeviceInfo(
        string SysfsName,
        byte BusNumber,
        byte DeviceAddress,
        ushort ProductId,
        string Serial,
        int HidInterfaceNumber,
        byte InterruptInEndpoint,
        byte InterruptOutEndpoint,
        int VendorInterfaceNumber,
        byte BulkOutEndpoint,
        byte BulkInEndpoint);

    public static IntPtr OpenDeviceByBusAddress(IntPtr ctx, byte busNum, byte devAddr)
    {
        var count = GetDeviceList(ctx, out var list);
        if (count <= 0 || list == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        try
        {
            for (nint i = 0; i < count; i++)
            {
                var dev = Marshal.ReadIntPtr(list, (int)(i * IntPtr.Size));
                if (dev == IntPtr.Zero) continue;
                if (GetBusNumber(dev) == busNum && GetDeviceAddress(dev) == devAddr)
                {
                    if (Open(dev, out var handle) == 0 && handle != IntPtr.Zero)
                    {
                        return handle;
                    }
                    return IntPtr.Zero;
                }
            }
        }
        finally
        {
            FreeDeviceList(list, unrefDevices: 1);
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// Scans /sys/bus/usb/devices for wired Switch 2 controllers (057e:2069 Pro 2, 057e:2073 GameCube NSO)
    /// exposing HID Interface (class 0x03) and optional Vendor Bulk Interface (class 0xFF).
    /// Audio interfaces (class 0x01) are never touched so snd-usb-audio continues working cleanly.
    /// </summary>
    public static List<Switch2UsbDeviceInfo> EnumerateSwitch2UsbDevices()
    {
        const string usbRoot = "/sys/bus/usb/devices";
        var results = new List<Switch2UsbDeviceInfo>();
        if (!Directory.Exists(usbRoot))
        {
            return results;
        }

        foreach (var devDir in Directory.EnumerateDirectories(usbRoot))
        {
            try
            {
                var vidFile = Path.Combine(devDir, "idVendor");
                var pidFile = Path.Combine(devDir, "idProduct");
                if (!File.Exists(vidFile) || !File.Exists(pidFile))
                {
                    continue;
                }

                var vidText = File.ReadAllText(vidFile).Trim();
                if (!string.Equals(vidText, "057e", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var pidText = File.ReadAllText(pidFile).Trim();
                if (!ushort.TryParse(pidText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var pid) ||
                    pid is not (0x2069 or 0x2073))
                {
                    continue;
                }

                var busFile = Path.Combine(devDir, "busnum");
                var devFile = Path.Combine(devDir, "devnum");
                if (!File.Exists(busFile) || !File.Exists(devFile))
                {
                    continue;
                }

                if (!byte.TryParse(File.ReadAllText(busFile).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var busNum) ||
                    !byte.TryParse(File.ReadAllText(devFile).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var devAddr))
                {
                    continue;
                }

                var serialFile = Path.Combine(devDir, "serial");
                var serial = File.Exists(serialFile) ? File.ReadAllText(serialFile).Trim() : "00";
                if (string.IsNullOrEmpty(serial))
                {
                    serial = "00";
                }

                var devName = Path.GetFileName(devDir);
                var hidIface = -1;
                byte intIn = 0;
                byte intOut = 0;
                var vendorIface = -1;
                byte bulkOut = 0;
                byte bulkIn = 0;

                foreach (var ifaceDir in Directory.EnumerateDirectories(usbRoot, $"{devName}:*"))
                {
                    var ifaceNumFile = Path.Combine(ifaceDir, "bInterfaceNumber");
                    var ifaceClassFile = Path.Combine(ifaceDir, "bInterfaceClass");
                    if (!File.Exists(ifaceNumFile) || !File.Exists(ifaceClassFile))
                    {
                        continue;
                    }

                    var ifaceClass = File.ReadAllText(ifaceClassFile).Trim();
                    if (!int.TryParse(File.ReadAllText(ifaceNumFile).Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var ifaceNum))
                    {
                        continue;
                    }

                    if (string.Equals(ifaceClass, "03", StringComparison.OrdinalIgnoreCase) && hidIface < 0)
                    {
                        byte epIn = 0, epOut = 0;
                        foreach (var epDir in Directory.EnumerateDirectories(ifaceDir, "ep_*"))
                        {
                            var typeFile = Path.Combine(epDir, "type");
                            var addrFile = Path.Combine(epDir, "bEndpointAddress");
                            if (!File.Exists(typeFile) || !File.Exists(addrFile)) continue;
                            if (!string.Equals(File.ReadAllText(typeFile).Trim(), "Interrupt", StringComparison.OrdinalIgnoreCase)) continue;
                            if (!byte.TryParse(File.ReadAllText(addrFile).Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var addr)) continue;
                            if ((addr & 0x80) != 0 && epIn == 0) epIn = addr;
                            else if ((addr & 0x80) == 0 && epOut == 0) epOut = addr;
                        }

                        if (epIn != 0)
                        {
                            hidIface = ifaceNum;
                            intIn = epIn;
                            intOut = epOut;
                        }
                    }
                    else if (string.Equals(ifaceClass, "ff", StringComparison.OrdinalIgnoreCase) && vendorIface < 0)
                    {
                        byte epIn = 0, epOut = 0;
                        foreach (var epDir in Directory.EnumerateDirectories(ifaceDir, "ep_*"))
                        {
                            var typeFile = Path.Combine(epDir, "type");
                            var addrFile = Path.Combine(epDir, "bEndpointAddress");
                            if (!File.Exists(typeFile) || !File.Exists(addrFile)) continue;
                            if (!string.Equals(File.ReadAllText(typeFile).Trim(), "Bulk", StringComparison.OrdinalIgnoreCase)) continue;
                            if (!byte.TryParse(File.ReadAllText(addrFile).Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var addr)) continue;
                            if ((addr & 0x80) != 0 && epIn == 0) epIn = addr;
                            else if ((addr & 0x80) == 0 && epOut == 0) epOut = addr;
                        }

                        if (epOut != 0)
                        {
                            vendorIface = ifaceNum;
                            bulkOut = epOut;
                            bulkIn = epIn;
                        }
                    }
                }

                if (hidIface >= 0 && intIn != 0)
                {
                    results.Add(new Switch2UsbDeviceInfo(
                        devName, busNum, devAddr, pid, serial,
                        hidIface, intIn, intOut,
                        vendorIface, bulkOut, bulkIn));
                }
            }
            catch
            {
                // Skip transient sysfs entries during hotplug
            }
        }

        return results;
    }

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

                if (!int.TryParse(File.ReadAllText(ifaceNumFile).Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var ifaceNum))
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

                    if (!byte.TryParse(File.ReadAllText(addrFile).Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var addr))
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

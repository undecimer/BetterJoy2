using System;
using System.Runtime.InteropServices;

namespace BetterJoy.HIDApi.Native;

public enum BusType
{
    Unknown = 0x00,
    USB = 0x01,
    Bluetooth = 0x02,
    I2C = 0x03,
    SPI = 0x04
}

/// <summary>
/// Raw C ABI layout of <c>struct hid_device_info</c>.
/// Strings are kept as raw pointers so Linux UTF-32 <c>wchar_t*</c> is decoded safely.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NativeDeviceInfo
{
    public IntPtr Path;
    public ushort VendorId;
    public ushort ProductId;
    public IntPtr SerialNumber;
    public ushort ReleaseNumber;
    public IntPtr ManufacturerString;
    public IntPtr ProductString;
    public ushort UsagePage;
    public ushort Usage;
    public int InterfaceNumber;
    public IntPtr Next;
    public BusType BusType; // >= 0.13.0
}

public struct DeviceInfo
{
    public string Path;
    public ushort VendorId;
    public ushort ProductId;
    public string SerialNumber;
    public ushort ReleaseNumber;
    public string ManufacturerString;
    public string ProductString;
    public ushort UsagePage;
    public ushort Usage;
    public int InterfaceNumber;
    public BusType BusType;

    internal static DeviceInfo FromNative(in NativeDeviceInfo native)
    {
        return new DeviceInfo
        {
            Path = Marshal.PtrToStringUTF8(native.Path) ?? string.Empty,
            VendorId = native.VendorId,
            ProductId = native.ProductId,
            SerialNumber = StringUtils.PtrToWcharString(native.SerialNumber),
            ReleaseNumber = native.ReleaseNumber,
            ManufacturerString = StringUtils.PtrToWcharString(native.ManufacturerString),
            ProductString = StringUtils.PtrToWcharString(native.ProductString),
            UsagePage = native.UsagePage,
            Usage = native.Usage,
            InterfaceNumber = native.InterfaceNumber,
            BusType = native.BusType
        };
    }
}

using System;
using static BetterJoy.Linux.Uhid.LinuxUhidNative;

namespace BetterJoy.Linux.Uhid;

/// <summary>
/// Battery-only virtual <c>/dev/uhid</c> device (zero gamepad buttons or axes) that
/// registers a standard Linux <c>/sys/class/power_supply/</c> node so UPower,
/// GNOME Settings (Power → Connected Devices), KDE Plasma Power Management, and
/// Waybar display accurate Switch 1 &amp; Switch 2 controller battery percentages.
/// Uses Linux Foundation VID <c>0x1D6B</c> / PID <c>0xB110</c> so neither Steam/SDL
/// nor <c>hid-nintendo</c> treats it as a duplicate controller.
/// </summary>
public sealed class LinuxUhidBatteryDevice : LinuxUhidDeviceBase
{
    public const ushort BatteryVendorId = 0x1D6B;
    public const ushort BatteryProductId = 0xB110;

    // HID Report Descriptor: Consumer Control application collection carrying ONLY a
    // standard Battery Strength (0x06/0x20, 0..100%) + Battery System (0x85) Charging/Discharging.
    // The single Consumer vendor usage ensures Linux hid-input binds and invokes
    // hidinput_setup_battery() to expose /sys/class/power_supply/hid-*-battery to UPower,
    // GNOME Settings, and KDE Power Management, with ZERO gamepad/joystick nodes.
    public static readonly byte[] BatteryReportDescriptor =
    [
        0x05, 0x0C,       // Usage Page (Consumer)
        0x09, 0x01,       // Usage (Consumer Control)
        0xA1, 0x01,       // Collection (Application)
        0x85, 0x01,       //   Report ID (1)
        0x05, 0x06,       //   Usage Page (Generic Device Controls)
        0x09, 0x20,       //   Usage (Battery Strength)
        0x15, 0x00,       //   Logical Minimum (0)
        0x25, 0x64,       //   Logical Maximum (100)
        0x75, 0x08,       //   Report Size (8)
        0x95, 0x01,       //   Report Count (1)
        0x81, 0x02,       //   Input (Data, Var, Abs)
        0x05, 0x85,       //   Usage Page (Battery System)
        0x09, 0x44,       //   Usage (Charging)
        0x09, 0x45,       //   Usage (Discharging)
        0x15, 0x00,       //   Logical Minimum (0)
        0x25, 0x01,       //   Logical Maximum (1)
        0x75, 0x01,       //   Report Size (1)
        0x95, 0x02,       //   Report Count (2)
        0x81, 0x02,       //   Input (Data, Var, Abs)
        0x05, 0x0C,       //   Usage Page (Consumer)
        0x09, 0xB8,       //   Usage (Eject - never asserted, ensures hid-input binds)
        0x15, 0x00,       //   Logical Minimum (0)
        0x25, 0x01,       //   Logical Maximum (1)
        0x75, 0x01,       //   Report Size (1)
        0x95, 0x01,       //   Report Count (1)
        0x81, 0x02,       //   Input (Data, Var, Abs)
        0x75, 0x05,       //   Report Size (5)
        0x95, 0x01,       //   Report Count (1)
        0x81, 0x03,       //   Input (Const, Var, Abs)
        0xC0              // End Collection
    ];

    private int _percent = 100;
    private bool _charging;
    private readonly object _stateLock = new();

    public int Percent
    {
        get { lock (_stateLock) return _percent; }
    }

    public bool Charging
    {
        get { lock (_stateLock) return _charging; }
    }

    public LinuxUhidBatteryDevice(string deviceName, bool isUsb, string? mac = null)
        : base(
            deviceName: deviceName,
            bus: isUsb ? BUS_USB : BUS_BLUETOOTH,
            vendorId: BatteryVendorId,
            productId: BatteryProductId,
            version: 0x0100,
            mac: mac)
    {
    }

    protected override ReadOnlySpan<byte> ReportDescriptor => BatteryReportDescriptor;

    public static byte[] BuildBatteryReport(int percent, bool charging)
    {
        var clamped = (byte)Math.Clamp(percent, 0, 100);
        var flags = (byte)(charging ? 0x01 : 0x02); // bit0=Charging, bit1=Discharging
        return [0x01, clamped, flags];
    }

    protected override void OnDeviceStarted()
    {
        PushCurrentReport();
    }

    protected override void OnDeviceOpened()
    {
        PushCurrentReport();
    }

    protected override bool TryHandleGetReport(byte reportNumber, byte reportType, Span<byte> dest, out int written)
    {
        if (reportNumber == 0x01 && dest.Length >= 3)
        {
            byte[] report;
            lock (_stateLock)
            {
                report = BuildBatteryReport(_percent, _charging);
            }
            report.CopyTo(dest);
            written = report.Length;
            return true;
        }

        written = 0;
        return false;
    }

    public bool UpdateBattery(int percent, bool charging)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        lock (_stateLock)
        {
            if (_percent == clamped && _charging == charging)
            {
                return true;
            }
            _percent = clamped;
            _charging = charging;
        }

        return PushCurrentReport();
    }

    private bool PushCurrentReport()
    {
        byte[] report;
        lock (_stateLock)
        {
            report = BuildBatteryReport(_percent, _charging);
        }
        return SendInputReport(report);
    }
}

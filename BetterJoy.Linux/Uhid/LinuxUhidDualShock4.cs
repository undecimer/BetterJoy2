using System;
using BetterJoy.Controller.Mapping;

namespace BetterJoy.Linux.Uhid;

/// <summary>
/// Kernel-backed virtual Sony DualShock 4 v2 Controller (054c:09cc, USB HID) over /dev/uhid.
/// Attaches directly to Linux hid-playstation and SDL2/SDL3/Proton winebus.sys with full 6-axis
/// gyro/accelerometer, IMU calibration feature report 0x02, touchpad, battery, and rumble.
/// </summary>
public sealed class LinuxUhidDualShock4 : LinuxUhidDeviceBase, IOutputControllerDualShock4
{
    public const ushort DefaultVendorId = 0x054C;
    public const ushort DefaultProductId = 0x09CC;
    public const ushort DefaultVersion = 0x8111;

    // USB DS4 v2 HID Report Descriptor (Input 0x01: 63B = 504 bits, Output 0x05: 31B, Feature 0x02: 36B, 0x12: 15B, 0xA3: 48B)
    // Declares authentic X, Y, Z, Rz, 4-bit Hat Switch, 14 buttons, and Rx/Ry triggers matching PackInputReport01.
    private static readonly byte[] HidReportDescriptor =
    [
        0x05, 0x01,       // Usage Page (Generic Desktop)
        0x09, 0x05,       // Usage (Game Pad)
        0xA1, 0x01,       // Collection (Application)

        // Input 0x01 (63 bytes payload -> 64 bytes total)
        0x85, 0x01,
        0x09, 0x30, 0x09, 0x31, 0x09, 0x32, 0x09, 0x35, // X, Y, Z, Rz (dest[1..4], 4B)
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x04,
        0x81, 0x02,
        0x05, 0x01, 0x09, 0x39,                         // Hat Switch (dest[5] low 4 bits)
        0x15, 0x00, 0x25, 0x07,
        0x35, 0x00, 0x46, 0x3B, 0x01,
        0x65, 0x14,
        0x75, 0x04, 0x95, 0x01,
        0x81, 0x42,
        0x65, 0x00, 0x35, 0x00, 0x45, 0x00,             // Reset unit/physical + 14 buttons (dest[5] hi 4 + dest[6] + dest[7] lo 2)
        0x05, 0x09, 0x19, 0x01, 0x29, 0x0E,
        0x15, 0x00, 0x25, 0x01,
        0x75, 0x01, 0x95, 0x0E,
        0x81, 0x02,
        0x06, 0x00, 0xFF, 0x09, 0x20,                   // Vendor counter (dest[7] high 6 bits)
        0x15, 0x00, 0x25, 0x3F,
        0x75, 0x06, 0x95, 0x01,
        0x81, 0x02,
        0x05, 0x01, 0x09, 0x33, 0x09, 0x34,             // Rx, Ry triggers (dest[8..9], 2B)
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x02,
        0x81, 0x02,
        0x06, 0x00, 0xFF, 0x09, 0x21,                   // Remaining 54 vendor bytes (dest[10..63]: timestamp, battery, IMU, touchpad)
        0x75, 0x08, 0x95, 0x36,
        0x81, 0x02,

        // Output 0x05 (31 bytes payload -> 32 bytes total)
        0x85, 0x05,
        0x06, 0x00, 0xFF, 0x09, 0x21,
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x1F,
        0x91, 0x02,

        // Feature 0x02 (IMU calibration, 36 bytes payload -> 37 bytes total)
        0x85, 0x02,
        0x06, 0x00, 0xFF, 0x09, 0x22,
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x24,
        0xB1, 0x02,

        // Feature 0x12 (MAC address, 15 bytes payload -> 16 bytes total)
        0x85, 0x12,
        0x06, 0x00, 0xFF, 0x09, 0x23,
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x0F,
        0xB1, 0x02,

        // Feature 0xA3 (Firmware info, 48 bytes payload -> 49 bytes total)
        0x85, 0xA3,
        0x06, 0x00, 0xFF, 0x09, 0x24,
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x30,
        0xB1, 0x02,

        0xC0              // End Collection
    ];

    private readonly object _stateLock = new();
    private OutputControllerDualShock4InputState _latestState = new()
    {
        ThumbLeftX = 128,
        ThumbLeftY = 128,
        ThumbRightX = 128,
        ThumbRightY = 128,
        DPad = DpadDirection.None,
        HasMotion = true
    };
    private byte _touchSeq;

    public event Action<RumbleFeedbackEventArgs>? FeedbackReceived;

    public LinuxUhidDualShock4(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null)
        : base(
            "Sony Interactive Entertainment Wireless Controller",
            LinuxUhidNative.BUS_USB,
            vendorId ?? DefaultVendorId,
            productId ?? DefaultProductId,
            DefaultVersion,
            mac)
    {
    }

    public static ReadOnlySpan<byte> ReportDescriptorBytes => HidReportDescriptor;

    protected override ReadOnlySpan<byte> ReportDescriptor => HidReportDescriptor;

    protected override void OnDeviceStarted() => SendCurrentStateReport();

    protected override void OnDeviceOpened() => SendCurrentStateReport();

    public bool UpdateInput(OutputControllerDualShock4InputState newState)
    {
        if (!IsConnected())
        {
            return false;
        }

        Span<byte> report = stackalloc byte[64];
        lock (_stateLock)
        {
            _latestState = newState;
            PackInputReport01(in newState, _touchSeq++, report);
        }
        return SendInputReport(report);
    }

    private void SendCurrentStateReport()
    {
        if (!IsConnected())
        {
            return;
        }

        Span<byte> report = stackalloc byte[64];
        lock (_stateLock)
        {
            PackInputReport01(in _latestState, _touchSeq++, report);
        }
        _ = SendInputReport(report);
    }

    public static void PackInputReport01(in OutputControllerDualShock4InputState s, byte touchSeq, Span<byte> dest64)
    {
        dest64.Clear();
        dest64[0] = 0x01;
        dest64[1] = s.ThumbLeftX;
        dest64[2] = s.ThumbLeftY;
        dest64[3] = s.ThumbRightX;
        dest64[4] = s.ThumbRightY;

        var b5 = MapDpadHat(s.DPad);
        if (s.Square) b5 |= 0x10;
        if (s.Cross) b5 |= 0x20;
        if (s.Circle) b5 |= 0x40;
        if (s.Triangle) b5 |= 0x80;
        dest64[5] = b5;

        byte b6 = 0;
        if (s.ShoulderLeft) b6 |= 0x01;
        if (s.ShoulderRight) b6 |= 0x02;
        if (s.TriggerLeft) b6 |= 0x04;
        if (s.TriggerRight) b6 |= 0x08;
        if (s.Share) b6 |= 0x10;
        if (s.Options) b6 |= 0x20;
        if (s.ThumbLeft) b6 |= 0x40;
        if (s.ThumbRight) b6 |= 0x80;
        dest64[6] = b6;

        byte b7 = 0;
        if (s.Ps) b7 |= 0x01;
        if (s.Touchpad) b7 |= 0x02;
        dest64[7] = b7;

        dest64[8] = s.TriggerLeftValue;
        dest64[9] = s.TriggerRightValue;
        BitConverter.TryWriteBytes(dest64.Slice(10, 2), s.Timestamp);
        dest64[12] = 0xAF; // Battery level

        if (s.HasMotion)
        {
            BitConverter.TryWriteBytes(dest64.Slice(13, 2), s.GyroX);
            BitConverter.TryWriteBytes(dest64.Slice(15, 2), s.GyroY);
            BitConverter.TryWriteBytes(dest64.Slice(17, 2), s.GyroZ);
            BitConverter.TryWriteBytes(dest64.Slice(19, 2), s.AccelX);
            BitConverter.TryWriteBytes(dest64.Slice(21, 2), s.AccelY);
            BitConverter.TryWriteBytes(dest64.Slice(23, 2), s.AccelZ);
        }

        dest64[30] = 0x1B; // Cable connected + battery full
        dest64[33] = 0x01; // Touch packet count
        dest64[34] = touchSeq;
        dest64[35] = 0x80; // Touch finger 1 up
        dest64[39] = 0x80; // Touch finger 2 up
    }

    public static void BuildCalibrationFeature02(Span<byte> dest37)
    {
        dest37.Clear();
        dest37[0] = 0x02;
        BitConverter.TryWriteBytes(dest37.Slice(7, 2), (short)16384);   // gyro pitch +
        BitConverter.TryWriteBytes(dest37.Slice(9, 2), (short)-16384);  // gyro pitch -
        BitConverter.TryWriteBytes(dest37.Slice(11, 2), (short)16384);  // gyro yaw +
        BitConverter.TryWriteBytes(dest37.Slice(13, 2), (short)-16384); // gyro yaw -
        BitConverter.TryWriteBytes(dest37.Slice(15, 2), (short)16384);  // gyro roll +
        BitConverter.TryWriteBytes(dest37.Slice(17, 2), (short)-16384); // gyro roll -
        BitConverter.TryWriteBytes(dest37.Slice(19, 2), (short)1000);   // speed + (1000 dps)
        BitConverter.TryWriteBytes(dest37.Slice(21, 2), (short)1000);   // speed - (1000 dps)
        BitConverter.TryWriteBytes(dest37.Slice(23, 2), (short)8192);   // accel x +
        BitConverter.TryWriteBytes(dest37.Slice(25, 2), (short)-8192);  // accel x -
        BitConverter.TryWriteBytes(dest37.Slice(27, 2), (short)8192);   // accel y +
        BitConverter.TryWriteBytes(dest37.Slice(29, 2), (short)-8192);  // accel y -
        BitConverter.TryWriteBytes(dest37.Slice(31, 2), (short)8192);   // accel z +
        BitConverter.TryWriteBytes(dest37.Slice(33, 2), (short)-8192);  // accel z -
    }

    protected override bool TryHandleGetReport(byte reportNumber, byte reportType, Span<byte> dest, out int written)
    {
        if (reportType == LinuxUhidNative.UHID_FEATURE_REPORT)
        {
            switch (reportNumber)
            {
                case 0x02: // IMU calibration
                    BuildCalibrationFeature02(dest[..37]);
                    written = 37;
                    return true;

                case 0x12: // Pairing / MAC (little-endian)
                    dest[..16].Clear();
                    dest[0] = 0x12;
                    for (var i = 0; i < 6; i++)
                    {
                        dest[1 + i] = MacBytes[5 - i];
                    }
                    written = 16;
                    return true;

                case 0xA3: // Firmware version
                    dest[..49].Clear();
                    dest[0] = 0xA3;
                    BitConverter.TryWriteBytes(dest.Slice(35, 2), (ushort)0x0114);
                    BitConverter.TryWriteBytes(dest.Slice(41, 4), 0x0000A00Au);
                    written = 49;
                    return true;
            }
        }

        written = 0;
        return false;
    }

    protected override void OnOutputReport(ReadOnlySpan<byte> data, byte reportType)
    {
        if (data.Length >= 6 && data[0] == 0x05 && (data[1] & 0x01) != 0)
        {
            FeedbackReceived?.Invoke(new RumbleFeedbackEventArgs(LargeMotor: data[5], SmallMotor: data[4]));
        }
    }

    private static byte MapDpadHat(DpadDirection dpad) => dpad switch
    {
        DpadDirection.North => 0,
        DpadDirection.Northeast => 1,
        DpadDirection.East => 2,
        DpadDirection.Southeast => 3,
        DpadDirection.South => 4,
        DpadDirection.Southwest => 5,
        DpadDirection.West => 6,
        DpadDirection.Northwest => 7,
        _ => 8
    };
}

using System;
using BetterJoy.Controller.Mapping;

namespace BetterJoy.Linux.Uhid;

/// <summary>
/// Kernel-backed virtual Sony DualSense Wireless Controller (054c:0ce6, USB HID) over /dev/uhid.
/// Attaches directly to Linux hid-playstation and SDL2/SDL3/Proton winebus.sys with full 6-axis
/// gyro/accelerometer, IMU calibration feature report 0x05, touchpad, battery, and dual-motor haptics.
/// </summary>
public sealed class LinuxUhidDualSense : LinuxUhidDeviceBase, IOutputControllerDualSense
{
    public const ushort DefaultVendorId = 0x054C;
    public const ushort DefaultProductId = 0x0CE6;
    public const ushort DefaultVersion = 0x8111;

    // USB DualSense HID Report Descriptor (Input 0x01: 63B = 504 bits, Output 0x02: 47B, Feature 0x05: 40B, 0x09: 19B, 0x20: 63B)
    // Declares authentic X, Y, Z, Rz, Rx, Ry, 4-bit Hat Switch, and 14 buttons so Wine hidparse.sys / DirectInput / native games parse cleanly.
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
        0x09, 0x33, 0x09, 0x34,                         // Rx, Ry triggers (dest[5..6], 2B)
        0x75, 0x08, 0x95, 0x02,
        0x81, 0x02,
        0x06, 0x00, 0xFF, 0x09, 0x20,                   // Seq byte (dest[7], 1B)
        0x75, 0x08, 0x95, 0x01,
        0x81, 0x02,
        0x05, 0x01, 0x09, 0x39,                         // Hat Switch (dest[8] low 4 bits)
        0x15, 0x00, 0x25, 0x07,
        0x35, 0x00, 0x46, 0x3B, 0x01,
        0x65, 0x14,
        0x75, 0x04, 0x95, 0x01,
        0x81, 0x42,
        0x65, 0x00, 0x35, 0x00, 0x45, 0x00,             // Reset unit/physical + 14 buttons (dest[8] hi 4 + dest[9] + dest[10] lo 2)
        0x05, 0x09, 0x19, 0x01, 0x29, 0x0E,
        0x15, 0x00, 0x25, 0x01,
        0x75, 0x01, 0x95, 0x0E,
        0x81, 0x02,
        0x06, 0x00, 0xFF, 0x09, 0x21,                   // Remaining 6 bits of dest[10]
        0x15, 0x00, 0x25, 0x3F,
        0x75, 0x06, 0x95, 0x01,
        0x81, 0x02,
        0x09, 0x22,                                     // Remaining 53 vendor bytes (dest[11..63]: IMU, touchpad, battery, timestamp)
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x35,
        0x81, 0x02,

        // Output 0x02 (47 bytes payload -> 48 bytes total)
        0x85, 0x02,
        0x06, 0x00, 0xFF, 0x09, 0x21,
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x2F,
        0x91, 0x02,

        // Feature 0x05 (IMU calibration, 40 bytes payload -> 41 bytes total)
        0x85, 0x05,
        0x06, 0x00, 0xFF, 0x09, 0x22,
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x28,
        0xB1, 0x02,

        // Feature 0x09 (Pairing / MAC, 19 bytes payload -> 20 bytes total)
        0x85, 0x09,
        0x06, 0x00, 0xFF, 0x09, 0x23,
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x13,
        0xB1, 0x02,

        // Feature 0x20 (Firmware info, 63 bytes payload -> 64 bytes total)
        0x85, 0x20,
        0x06, 0x00, 0xFF, 0x09, 0x24,
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x3F,
        0xB1, 0x02,

        0xC0              // End Collection
    ];

    private readonly object _stateLock = new();
    private OutputControllerDualSenseInputState _latestState = new()
    {
        ThumbLeftX = 128,
        ThumbLeftY = 128,
        ThumbRightX = 128,
        ThumbRightY = 128,
        DPad = DpadDirection.None,
        BatteryPercent = 100,
        HasMotion = true
    };
    private byte _seq;
    private byte _touchSeq;
    private uint _packetSeq;

    public event Action<RumbleFeedbackEventArgs>? FeedbackReceived;

    public LinuxUhidDualSense(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null)
        : base(
            "Sony Interactive Entertainment DualSense Wireless Controller",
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

    public bool UpdateInput(OutputControllerDualSenseInputState newState)
    {
        if (!IsConnected())
        {
            return false;
        }

        Span<byte> report = stackalloc byte[64];
        lock (_stateLock)
        {
            _latestState = newState;
            PackInputReport01(in newState, _seq++, _touchSeq++, report, ++_packetSeq);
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
            PackInputReport01(in _latestState, _seq++, _touchSeq++, report, ++_packetSeq);
        }
        _ = SendInputReport(report);
    }

    public static void PackInputReport01(in OutputControllerDualSenseInputState s, byte seq, byte touchSeq, Span<byte> dest64, uint packetSeq = 0)
    {
        dest64.Clear();
        dest64[0] = 0x01;
        dest64[1] = s.ThumbLeftX;
        dest64[2] = s.ThumbLeftY;
        dest64[3] = s.ThumbRightX;
        dest64[4] = s.ThumbRightY;
        dest64[5] = s.TriggerLeftValue;
        dest64[6] = s.TriggerRightValue;
        dest64[7] = seq;

        var dpad = MapDpadHat(s.DPad);
        var b0 = dpad;
        if (s.Square) b0 |= 0x10;
        if (s.Cross) b0 |= 0x20;
        if (s.Circle) b0 |= 0x40;
        if (s.Triangle) b0 |= 0x80;
        dest64[8] = b0;

        byte b1 = 0;
        if (s.ShoulderLeft) b1 |= 0x01;
        if (s.ShoulderRight) b1 |= 0x02;
        if (s.TriggerLeft) b1 |= 0x04;
        if (s.TriggerRight) b1 |= 0x08;
        if (s.Create) b1 |= 0x10;
        if (s.Options) b1 |= 0x20;
        if (s.ThumbLeft) b1 |= 0x40;
        if (s.ThumbRight) b1 |= 0x80;
        dest64[9] = b1;

        byte b2 = 0;
        if (s.Ps) b2 |= 0x01;
        if (s.Touchpad) b2 |= 0x02;
        if (s.MicMute) b2 |= 0x04;
        dest64[10] = b2;

        BitConverter.TryWriteBytes(dest64.Slice(12, 4), packetSeq);

        if (s.HasMotion)
        {
            BitConverter.TryWriteBytes(dest64.Slice(16, 2), s.GyroX);
            BitConverter.TryWriteBytes(dest64.Slice(18, 2), s.GyroY);
            BitConverter.TryWriteBytes(dest64.Slice(20, 2), s.GyroZ);
            BitConverter.TryWriteBytes(dest64.Slice(22, 2), s.AccelX);
            BitConverter.TryWriteBytes(dest64.Slice(24, 2), s.AccelY);
            BitConverter.TryWriteBytes(dest64.Slice(26, 2), s.AccelZ);
        }

        // Sensor timestamp in 0.33 us ticks (3 ticks per microsecond)
        BitConverter.TryWriteBytes(dest64.Slice(28, 4), unchecked(s.TimestampMicroseconds * 3u));
        dest64[32] = 0x18; // Temperature (~24 C)
        dest64[33] = 0x80; // Touch point 0 inactive
        dest64[37] = 0x80; // Touch point 1 inactive
        dest64[41] = touchSeq;

        var battLevel = (byte)Math.Clamp(s.BatteryPercent / 10, 0, 10);
        dest64[53] = (byte)((s.Charging ? 0x10 : 0x00) | battLevel);
        dest64[54] = 0x08; // USB connected (SDL ucConnectState)
    }

    public static void BuildCalibrationFeature05(Span<byte> dest41)
    {
        dest41.Clear();
        dest41[0] = 0x05;
        // Biases at 1..6 = 0
        BitConverter.TryWriteBytes(dest41.Slice(7, 2), (short)16384);   // gyro pitch +
        BitConverter.TryWriteBytes(dest41.Slice(9, 2), (short)-16384);  // gyro pitch -
        BitConverter.TryWriteBytes(dest41.Slice(11, 2), (short)16384);  // gyro yaw +
        BitConverter.TryWriteBytes(dest41.Slice(13, 2), (short)-16384); // gyro yaw -
        BitConverter.TryWriteBytes(dest41.Slice(15, 2), (short)16384);  // gyro roll +
        BitConverter.TryWriteBytes(dest41.Slice(17, 2), (short)-16384); // gyro roll -
        BitConverter.TryWriteBytes(dest41.Slice(19, 2), (short)1000);   // speed + (1000 dps)
        BitConverter.TryWriteBytes(dest41.Slice(21, 2), (short)1000);   // speed - (1000 dps)
        BitConverter.TryWriteBytes(dest41.Slice(23, 2), (short)8192);   // accel x + (1g)
        BitConverter.TryWriteBytes(dest41.Slice(25, 2), (short)-8192);  // accel x -
        BitConverter.TryWriteBytes(dest41.Slice(27, 2), (short)8192);   // accel y +
        BitConverter.TryWriteBytes(dest41.Slice(29, 2), (short)-8192);  // accel y -
        BitConverter.TryWriteBytes(dest41.Slice(31, 2), (short)8192);   // accel z +
        BitConverter.TryWriteBytes(dest41.Slice(33, 2), (short)-8192);  // accel z -
    }

    protected override bool TryHandleGetReport(byte reportNumber, byte reportType, Span<byte> dest, out int written)
    {
        if (reportType == LinuxUhidNative.UHID_FEATURE_REPORT)
        {
            switch (reportNumber)
            {
                case 0x05: // IMU calibration
                    BuildCalibrationFeature05(dest[..41]);
                    written = 41;
                    return true;

                case 0x09: // Pairing info / MAC (little-endian)
                    dest[..20].Clear();
                    dest[0] = 0x09;
                    for (var i = 0; i < 6; i++)
                    {
                        dest[1 + i] = MacBytes[5 - i];
                    }
                    written = 20;
                    return true;

                case 0x20: // Firmware / hardware info
                    dest[..64].Clear();
                    dest[0] = 0x20;
                    BitConverter.TryWriteBytes(dest.Slice(24, 2), (ushort)0x0100);
                    BitConverter.TryWriteBytes(dest.Slice(28, 4), 0x01000038u);
                    BitConverter.TryWriteBytes(dest.Slice(44, 2), (ushort)0x0100);
                    written = 64;
                    return true;
            }
        }

        written = 0;
        return false;
    }

    public static bool TryParseOutputReport02(ReadOnlySpan<byte> data, out RumbleFeedbackEventArgs feedback)
    {
        if (data.Length >= 5 && data[0] == 0x02)
        {
            var hasStandardRumble = (data[1] & 0x03) != 0;
            var hasEnhancedRumble = data.Length >= 40 && (data[39] & 0x04) != 0;
            if (hasStandardRumble || hasEnhancedRumble)
            {
                feedback = new RumbleFeedbackEventArgs(LargeMotor: data[4], SmallMotor: data[3]);
                return true;
            }
        }

        feedback = default;
        return false;
    }

    protected override void OnOutputReport(ReadOnlySpan<byte> data, byte reportType)
    {
        if (TryParseOutputReport02(data, out var feedback))
        {
            FeedbackReceived?.Invoke(feedback);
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

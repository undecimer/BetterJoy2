using System;
using System.Text;
using BetterJoy.Controller.Mapping;
using BetterJoy.Hardware.Data;

namespace BetterJoy.Linux.Uhid;

/// <summary>
/// Kernel-backed virtual Nintendo Switch Pro Controller (057e:2009, Bluetooth HID) over /dev/uhid.
/// Attaches directly to Linux hid-nintendo and SDL2/SDL3/Longshot/Steam Input with native Nintendo
/// glyphs, 3x IMU frames in 0x30 reports, virtual SPI factory calibration + colors, and true HD Rumble!
/// </summary>
public sealed class LinuxUhidSwitchPro : LinuxUhidDeviceBase, IOutputControllerSwitchPro
{
    public const ushort DefaultVendorId = 0x057E;
    public const ushort DefaultProductId = 0x2009;
    public const ushort DefaultVersion = 0x0001;

    // Valid HID Report Descriptor for Switch Pro (Bluetooth HID framing: 0x30/0x21/0x3F in, 0x01/0x10/0x11/0x12 out)
    private static readonly byte[] HidReportDescriptor =
    [
        0x05, 0x01,       // Usage Page (Generic Desktop)
        0x09, 0x05,       // Usage (Game Pad)
        0xA1, 0x01,       // Collection (Application)

        // Input 0x30 (48 bytes payload -> 49 bytes total)
        0x85, 0x30,
        0x05, 0x01, 0x09, 0x01,
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x30,
        0x81, 0x02,

        // Input 0x21 (48 bytes payload -> 49 bytes total)
        0x85, 0x21,
        0x05, 0x01, 0x09, 0x01,
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x30,
        0x81, 0x02,

        // Input 0x3F (11 bytes payload -> 12 bytes total)
        0x85, 0x3F,
        0x05, 0x01, 0x09, 0x01,
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x0B,
        0x81, 0x02,

        // Output 0x01 (48 bytes payload -> 49 bytes total)
        0x85, 0x01,
        0x06, 0x00, 0xFF, 0x09, 0x01,
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x30,
        0x91, 0x02,

        // Output 0x10 (9 bytes payload -> 10 bytes total)
        0x85, 0x10,
        0x06, 0x00, 0xFF, 0x09, 0x01,
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x09,
        0x91, 0x02,

        // Output 0x11 (47 bytes payload -> 48 bytes total)
        0x85, 0x11,
        0x06, 0x00, 0xFF, 0x09, 0x01,
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x2F,
        0x91, 0x02,

        // Output 0x12 (47 bytes payload -> 48 bytes total)
        0x85, 0x12,
        0x06, 0x00, 0xFF, 0x09, 0x01,
        0x15, 0x00, 0x26, 0xFF, 0x00,
        0x75, 0x08, 0x95, 0x2F,
        0x91, 0x02,

        0xC0              // End Collection
    ];

    private static readonly byte[] SerialBytes = Encoding.ASCII.GetBytes("BJ2SWITCHPRO001\0");
    private static readonly byte[] StickParamsBytes =
        [0x0F, 0x30, 0x61, 0xAE, 0x90, 0xD9, 0xD4, 0x14, 0x54, 0x41, 0x15, 0x54, 0xC7, 0x79, 0x9C, 0x33, 0x36, 0x63];

    private readonly object _stateLock = new();
    private OutputControllerSwitchProInputState _latestState = new()
    {
        LeftX = 2048,
        LeftY = 2048,
        RightX = 2048,
        RightY = 2048,
        BatteryNibble = 0x08
    };
    private byte _timer;
    private SwitchHdRumbleStereo _lastRumble = SwitchHdRumbleStereo.Neutral;
    private byte? _playerLedMask;
    private bool? _homeLedOn;

    public event Action<SwitchProFeedbackEventArgs>? FeedbackReceived;

    public LinuxUhidSwitchPro(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null)
        : base(
            name is null or "Pro controller" or "Pro Controller 2" ? "Pro Controller" : name,
            LinuxUhidNative.BUS_BLUETOOTH,
            vendorId ?? DefaultVendorId,
            productId ?? DefaultProductId,
            DefaultVersion,
            mac)
    {
    }

    protected override ReadOnlySpan<byte> ReportDescriptor => HidReportDescriptor;

    public bool UpdateInput(OutputControllerSwitchProInputState newState)
    {
        if (!IsConnected())
        {
            return false;
        }

        Span<byte> report = stackalloc byte[49];
        lock (_stateLock)
        {
            _latestState = newState;
            PackInputReport30(in newState, _timer++, report);
        }

        return SendInputReport(report);
    }

    public static void PackInputReport30(in OutputControllerSwitchProInputState s, byte timer, Span<byte> dest49)
    {
        dest49.Clear();
        dest49[0] = 0x30;
        dest49[1] = timer;
        dest49[2] = (byte)((s.BatteryNibble & 0x0F) << 4);

        WriteButtonsAndSticks(in s, dest49);
        dest49[12] = 0x80; // Vibrator input ack

        // 3 identical IMU frames (each 12 bytes: AccelX/Y/Z, GyroX/Y/Z little-endian int16)
        if (s.HasMotion)
        {
            for (var sample = 0; sample < 3; sample++)
            {
                var off = 13 + (sample * 12);
                BitConverter.TryWriteBytes(dest49.Slice(off, 2), s.AccelX);
                BitConverter.TryWriteBytes(dest49.Slice(off + 2, 2), s.AccelY);
                BitConverter.TryWriteBytes(dest49.Slice(off + 4, 2), s.AccelZ);
                BitConverter.TryWriteBytes(dest49.Slice(off + 6, 2), s.GyroX);
                BitConverter.TryWriteBytes(dest49.Slice(off + 8, 2), s.GyroY);
                BitConverter.TryWriteBytes(dest49.Slice(off + 10, 2), s.GyroZ);
            }
        }
    }

    private static void WriteButtonsAndSticks(in OutputControllerSwitchProInputState s, Span<byte> dest)
    {
        byte b3 = 0;
        if (s.Y) b3 |= 0x01;
        if (s.X) b3 |= 0x02;
        if (s.B) b3 |= 0x04;
        if (s.A) b3 |= 0x08;
        if (s.R) b3 |= 0x40;
        if (s.ZR) b3 |= 0x80;
        dest[3] = b3;

        byte b4 = 0;
        if (s.Minus) b4 |= 0x01;
        if (s.Plus) b4 |= 0x02;
        if (s.StickRight) b4 |= 0x04;
        if (s.StickLeft) b4 |= 0x08;
        if (s.Home) b4 |= 0x10;
        if (s.Capture) b4 |= 0x20;
        dest[4] = b4;

        byte b5 = 0;
        if (s.DpadDown) b5 |= 0x01;
        if (s.DpadUp) b5 |= 0x02;
        if (s.DpadRight) b5 |= 0x04;
        if (s.DpadLeft) b5 |= 0x08;
        if (s.L) b5 |= 0x40;
        if (s.ZL) b5 |= 0x80;
        dest[5] = b5;

        PackStickPair(s.LeftX, s.LeftY, dest.Slice(6, 3));
        PackStickPair(s.RightX, s.RightY, dest.Slice(9, 3));
    }

    public static void PackStickPair(ushort x, ushort y, Span<byte> dest3)
    {
        var cx = Math.Min(x, (ushort)0x0FFF);
        var cy = Math.Min(y, (ushort)0x0FFF);
        dest3[0] = (byte)(cx & 0xFF);
        dest3[1] = (byte)(((cx >> 8) & 0x0F) | ((cy & 0x0F) << 4));
        dest3[2] = (byte)((cy >> 4) & 0xFF);
    }

    public static void ReadVirtualSpi(uint address, int length, Span<byte> dest)
    {
        dest[..length].Fill(0xFF);

        // Serial number: 0x6000..0x600F
        CopySparseRegion(address, length, dest, 0x6000, SerialBytes);

        // Device type (0x03 = Pro Controller): 0x6012
        CopySparseRegion(address, length, dest, 0x6012, [0x03]);

        // Color valid flag (0x02 = SPI colors present): 0x601B
        CopySparseRegion(address, length, dest, 0x601B, [0x02]);

        // Factory 6-axis IMU calibration: 0x6020..0x6037 (24 bytes)
        Span<byte> imuCal = stackalloc byte[24];
        BitConverter.TryWriteBytes(imuCal.Slice(0, 2), (short)0);      // accel origin X
        BitConverter.TryWriteBytes(imuCal.Slice(2, 2), (short)0);      // accel origin Y
        BitConverter.TryWriteBytes(imuCal.Slice(4, 2), (short)0);      // accel origin Z
        BitConverter.TryWriteBytes(imuCal.Slice(6, 2), (short)16384);  // accel sens X (4096 LSB/g)
        BitConverter.TryWriteBytes(imuCal.Slice(8, 2), (short)16384);  // accel sens Y
        BitConverter.TryWriteBytes(imuCal.Slice(10, 2), (short)16384); // accel sens Z
        BitConverter.TryWriteBytes(imuCal.Slice(12, 2), (short)0);     // gyro origin X
        BitConverter.TryWriteBytes(imuCal.Slice(14, 2), (short)0);     // gyro origin Y
        BitConverter.TryWriteBytes(imuCal.Slice(16, 2), (short)0);     // gyro origin Z
        BitConverter.TryWriteBytes(imuCal.Slice(18, 2), (short)13371); // gyro sens X
        BitConverter.TryWriteBytes(imuCal.Slice(20, 2), (short)13371); // gyro sens Y
        BitConverter.TryWriteBytes(imuCal.Slice(22, 2), (short)13371); // gyro sens Z
        CopySparseRegion(address, length, dest, 0x6020, imuCal);

        // Factory Left stick calibration: 0x603D..0x6045 (XMax,YMax | XCenter,YCenter | XMin,YMin)
        Span<byte> leftCal = stackalloc byte[9];
        PackStickPair(1528, 1528, leftCal[..3]);
        PackStickPair(2048, 2048, leftCal.Slice(3, 3));
        PackStickPair(1528, 1528, leftCal.Slice(6, 3));
        CopySparseRegion(address, length, dest, 0x603D, leftCal);

        // Factory Right stick calibration: 0x6046..0x604E (XCenter,YCenter | XMin,YMin | XMax,YMax)
        Span<byte> rightCal = stackalloc byte[9];
        PackStickPair(2048, 2048, rightCal[..3]);
        PackStickPair(1528, 1528, rightCal.Slice(3, 3));
        PackStickPair(1528, 1528, rightCal.Slice(6, 3));
        CopySparseRegion(address, length, dest, 0x6046, rightCal);

        // Controller shell colors: 0x6050..0x605B (Body, Buttons, Left Grip, Right Grip)
        ReadOnlySpan<byte> colors =
        [
            0x32, 0x32, 0x32, // body dark charcoal
            0xE6, 0xE6, 0xE6, // buttons light gray
            0xFF, 0x45, 0x3A, // left grip BetterJoy coral-red
            0x00, 0xB8, 0xEB  // right grip BetterJoy cyan-blue
        ];
        CopySparseRegion(address, length, dest, 0x6050, colors);

        // Horizontal offsets: 0x6080..0x6085
        Span<byte> horizOff = stackalloc byte[6];
        BitConverter.TryWriteBytes(horizOff.Slice(0, 2), (short)0);
        BitConverter.TryWriteBytes(horizOff.Slice(2, 2), (short)0);
        BitConverter.TryWriteBytes(horizOff.Slice(4, 2), (short)4096);
        CopySparseRegion(address, length, dest, 0x6080, horizOff);

        // Stick parameters: 0x6086..0x6097
        CopySparseRegion(address, length, dest, 0x6086, StickParamsBytes);
    }

    private static void CopySparseRegion(uint reqAddr, int reqLen, Span<byte> dest, uint regionAddr, ReadOnlySpan<byte> regionData)
    {
        var reqEnd = reqAddr + (uint)reqLen;
        var regionEnd = regionAddr + (uint)regionData.Length;
        var start = Math.Max(reqAddr, regionAddr);
        var end = Math.Min(reqEnd, regionEnd);
        if (start >= end)
        {
            return;
        }

        var count = (int)(end - start);
        regionData.Slice((int)(start - regionAddr), count).CopyTo(dest.Slice((int)(start - reqAddr), count));
    }

    protected override void OnOutputReport(ReadOnlySpan<byte> data, byte reportType)
    {
        if (data.IsEmpty)
        {
            return;
        }

        var reportId = data[0];
        if (reportId == 0x10 && data.Length >= 10)
        {
            ProcessIncomingRumble(data.Slice(2, 8));
            return;
        }

        if (reportId == 0x01 && data.Length >= 11)
        {
            ProcessIncomingRumble(data.Slice(2, 8));
            HandleSubcommand(data[10], data[11..]);
        }
    }

    public bool TryBuildSubcommandReply(byte subcommand, ReadOnlySpan<byte> args, Span<byte> reply49)
    {
        reply49.Clear();
        reply49[0] = 0x21;
        lock (_stateLock)
        {
            reply49[1] = _timer++;
            reply49[2] = (byte)((_latestState.BatteryNibble & 0x0F) << 4);
            WriteButtonsAndSticks(in _latestState, reply49);
        }
        reply49[12] = 0x80;

        switch (subcommand)
        {
            case 0x02: // Request device info
                reply49[13] = 0x82;
                reply49[14] = 0x02;
                reply49[15] = 0x03; // FW major 3
                reply49[16] = 0x48; // FW minor 72
                reply49[17] = 0x03; // Pro Controller
                reply49[18] = 0x02;
                MacBytes.CopyTo(reply49.Slice(19, 6));
                reply49[25] = 0x01;
                reply49[26] = 0x01; // Colors live in SPI
                return true;

            case 0x04: // Trigger buttons elapsed time
                reply49[13] = 0x83;
                reply49[14] = 0x04;
                return true;

            case 0x10: // SPI flash read
                if (args.Length < 5)
                {
                    return false;
                }
                var addr = BitConverter.ToUInt32(args[..4]);
                var len = Math.Clamp((int)args[4], 0, 29);
                reply49[13] = 0x90;
                reply49[14] = 0x10;
                BitConverter.TryWriteBytes(reply49.Slice(15, 4), addr);
                reply49[19] = (byte)len;
                ReadVirtualSpi(addr, len, reply49.Slice(20, len));
                return true;

            case 0x30: // Set player lights
                if (args.Length >= 1)
                {
                    _playerLedMask = (byte)(args[0] & 0x0F);
                    FeedbackReceived?.Invoke(new SwitchProFeedbackEventArgs(_lastRumble, _playerLedMask, _homeLedOn));
                }
                reply49[13] = 0x80;
                reply49[14] = subcommand;
                return true;

            case 0x38: // Set HOME light
                if (args.Length >= 1)
                {
                    _homeLedOn = args[0] != 0;
                    FeedbackReceived?.Invoke(new SwitchProFeedbackEventArgs(_lastRumble, _playerLedMask, _homeLedOn));
                }
                reply49[13] = 0x80;
                reply49[14] = subcommand;
                return true;

            case 0x03: // Set input report mode
            case 0x08: // Set shipment low power state
            case 0x40: // Enable IMU (6-Axis)
            case 0x41: // Set IMU sensitivity
            case 0x48: // Enable vibration
            default:
                reply49[13] = 0x80;
                reply49[14] = subcommand;
                return true;
        }
    }

    private void HandleSubcommand(byte subcommand, ReadOnlySpan<byte> args)
    {
        Span<byte> reply = stackalloc byte[49];
        if (TryBuildSubcommandReply(subcommand, args, reply))
        {
            _ = SendInputReport(reply);
        }
    }

    public void ProcessIncomingRumble(ReadOnlySpan<byte> rumble8)
    {
        var stereo = SwitchHdRumbleCodec.DecodeSwitch1Stereo(rumble8);
        if (stereo == _lastRumble)
        {
            return;
        }

        _lastRumble = stereo;
        FeedbackReceived?.Invoke(new SwitchProFeedbackEventArgs(stereo, _playerLedMask, _homeLedOn));
    }
}

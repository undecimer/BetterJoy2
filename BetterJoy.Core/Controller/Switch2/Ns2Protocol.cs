using System;
using System.Collections.Generic;
using BetterJoy.Hardware.Data;
using BetterJoy.Hardware.SubCommand;

namespace BetterJoy.Controller.Switch2;

/// <summary>
/// Nintendo Switch 2 controller protocol: USB PIDs, GATT UUIDs, command frames,
/// input report decoding and factory stick calibration.
/// Byte layouts verified against Switch2Connect, joycon2pc, XinHeLianSheng-Pro2-Bridge
/// and NSW2-controller-enabler. See docs/SWITCH2_PROTOCOL_NOTES.md.
/// </summary>
public static class Ns2Protocol
{
    public const ushort VendorId = 0x057E;
    public const ushort PidJoycon2Right = 0x2066;
    public const ushort PidJoycon2Left = 0x2067;
    public const ushort PidPro2 = 0x2069;
    public const ushort PidGameCubeNso = 0x2073;

    // BLE PnP ID characteristic values (service 0x180A / char 0x2A50)
    public const ushort BlePnpJoycon2Left = 0x6605;
    public const ushort BlePnpJoycon2Right = 0x6705;

    // Manufacturer ID present in the BLE advertisement while pairing
    public const ushort BleManufacturerId = 0x0553;

    public static readonly Guid ServiceGuid = new("ab7de9be-89fe-49ad-828f-118f09df7fd0");
    public static readonly Guid InputCharGuid = new("ab7de9be-89fe-49ad-828f-118f09df7fd2");
    public static readonly Guid CommandCharGuid = new("649d4ac9-8eb7-4e6c-af44-1ea54fe5f005");
    public static readonly Guid ResponseCharGuid = new("c765a961-d9d8-4d36-a20a-5315b111836a");
    public static readonly Guid PnpIdCharGuid = new("00002a50-0000-1000-8000-00805f9b34fb");

    // Rumble characteristic differs per device; GameCube has no known dedicated
    // UUID, so its rumble/keep-alive frames go over the command characteristic.
    public static readonly Guid RumbleCharJoycon2Right = new("fa19b0fb-cd1f-46a7-84a1-bbb09e00c149");
    public static readonly Guid RumbleCharJoycon2Left = new("289326cb-a471-485d-a8f4-240c14f18241");
    public static readonly Guid RumbleCharPro2 = new("cc483f51-9258-427d-a939-630c31f72b05");

    // Pro Controller 2 BLE Headset Audio characteristics (firmware 2.x+)
    public static readonly Guid AudioOutputCharPro2 = new("cc483f51-9258-427d-a939-630c31f72b06");
    public static readonly Guid AudioInputCharPro2 = new("7492866c-ec3e-4619-8258-32755ffcc0f9");
    public static readonly Guid AudioCommandCharPro2 = new("3dacbc7e-6955-40b5-8eaf-6f9809e8b380");

    public const int AudioSampleRate = 48000;
    public const int AudioChannels = 2;
    public const int AudioFrameSamplesPerChannel = 960; // 20 ms @ 48 kHz
    public const int AudioOpusFrameBytes = 240;         // 96 kbps CBR, 20 ms (TOC 0xFC + 239B CELT)
    public const int AudioBleChunkBytes = 120;          // 0x78 bytes per GATT write (2 writes per 20 ms frame)
    public const int AudioExtendedReportLen = 0x70;     // 112-byte report on AudioInputCharPro2

    // Written to AudioCommandCharPro2 before streaming Opus packets to AudioOutputCharPro2
    public static readonly byte[] BleAudioSetupOne = [0x00, 0x18, 0x91, 0x01, 0x03, 0x00, 0x01, 0x00, 0x00, 0x07];
    public static readonly byte[] BleAudioSetupTwo = [0x00, 0x17, 0x91, 0x01, 0x02, 0x00, 0x07, 0x00, 0x00, 0x80, 0xBB, 0x00, 0x00, 0x02, 0xF0, 0x00];

    // SPI/flash memory addresses for factory stick calibration & colors (read via command 02:04)
    public const uint AddrControllerColors = 0x013019;
    public const int ControllerColorsLen = 12; // body RGB [0..2], button RGB [3..5], accent RGB [6..8], grip RGB [9..11]
    public const uint AddrStick1FactoryCal = 0x0130A8;
    public const uint AddrStick2FactoryCal = 0x0130E8;
    public const uint AddrStick1UserCal = 0x1FC042;
    public const uint AddrStick2UserCal = 0x1FC062;
    public const int StickCalibLen = 0x0B;

    public const int StandardReportLen = 63;

    public static bool IsSwitch2Pid(ushort productId)
    {
        return productId is PidJoycon2Right or PidJoycon2Left or PidPro2 or PidGameCubeNso;
    }

    public static bool TryGetControllerType(ushort productId, out Joycon.ControllerType type)
    {
        type = productId switch
        {
            PidJoycon2Left or BlePnpJoycon2Left => Joycon.ControllerType.Joycon2Left,
            PidJoycon2Right or BlePnpJoycon2Right => Joycon.ControllerType.Joycon2Right,
            PidPro2 => Joycon.ControllerType.Pro2,
            PidGameCubeNso => Joycon.ControllerType.GameCubeNSO,
            _ => Joycon.ControllerType.Unknown
        };

        return type != Joycon.ControllerType.Unknown;
    }

    public static ushort PidForControllerType(Joycon.ControllerType type)
    {
        return type switch
        {
            Joycon.ControllerType.Joycon2Left => PidJoycon2Left,
            Joycon.ControllerType.Joycon2Right => PidJoycon2Right,
            Joycon.ControllerType.Pro2 => PidPro2,
            Joycon.ControllerType.GameCubeNSO => PidGameCubeNso,
            _ => 0
        };
    }

    public static bool IsJoycon2Type(Joycon.ControllerType type)
    {
        return type is Joycon.ControllerType.Joycon2Left or Joycon.ControllerType.Joycon2Right;
    }

    public static bool IsSwitch2Type(Joycon.ControllerType type)
    {
        return type is Joycon.ControllerType.Joycon2Left or Joycon.ControllerType.Joycon2Right
            or Joycon.ControllerType.Pro2 or Joycon.ControllerType.GameCubeNSO;
    }

    public static bool IsLeftJoyconType(Joycon.ControllerType type)
    {
        return type is Joycon.ControllerType.JoyconLeft or Joycon.ControllerType.Joycon2Left;
    }

    public static bool IsRightJoyconType(Joycon.ControllerType type)
    {
        return type is Joycon.ControllerType.JoyconRight or Joycon.ControllerType.Joycon2Right;
    }

    public static Guid RumbleCharFor(ushort productId)
    {
        return productId switch
        {
            PidJoycon2Left or BlePnpJoycon2Left => RumbleCharJoycon2Left,
            PidPro2 => RumbleCharPro2,
            _ => RumbleCharJoycon2Right
        };
    }

    // Command frame: [cmd, 0x91, transport, sub, 0x00, len, 0x00, 0x00, data...]
    // transport byte is 0x01 over BLE and 0x00 over USB.
    public static byte[] BuildCommand(byte command, byte subcommand, ReadOnlySpan<byte> data, bool usb)
    {
        var frame = new byte[8 + data.Length];
        frame[0] = command;
        frame[1] = 0x91;
        frame[2] = usb ? (byte)0x00 : (byte)0x01;
        frame[3] = subcommand;
        frame[5] = (byte)data.Length;
        data.CopyTo(frame.AsSpan(8));

        return frame;
    }

    // read_memory command (02:04): [len, 0x7e, 0, 0, addr u32 LE]
    public static byte[] BuildReadMemory(int length, uint address)
    {
        var data = new byte[8];
        data[0] = (byte)length;
        data[1] = 0x7E;
        BitConverter.TryWriteBytes(data.AsSpan(4), address);

        return data;
    }

    // Verifies a read_memory reply; payload starts at offset 8.
    public static bool TryParseReadMemoryReply(ReadOnlySpan<byte> response, int length, uint address, out ReadOnlySpan<byte> payload)
    {
        payload = default;

        if (response.Length < 8 + length ||
            response[0] != length ||
            BitConverter.ToUInt32(response.Slice(4, 4)) != address)
        {
            return false;
        }

        payload = response.Slice(8, length);

        return true;
    }

    private const ushort DefaultRumbleLfFreq = 0x0E1;
    private const ushort DefaultRumbleHfFreq = 0x1E1;
    private const ushort DefaultRumbleAmp = 0x190;
    private const int UsbOutputReportSize = 1 + 0x2A;

    /// <summary>
    /// Encodes a single 5-byte HD Rumble 2 frame (little-endian 40-bit bitfield):
    /// LF freq (9b) | LF tone (1b=0) | LF amp (10b) | HF freq (9b) | HF tone (1b=0) | HF amp (10b).
    /// </summary>
    public static void EncodeVibrationFrame(ushort lfFreq, ushort lfAmp, ushort hfFreq, ushort hfAmp, Span<byte> dest)
    {
        ulong value = ((ulong)lfFreq & 0x1FFUL)
            | (((ulong)lfAmp & 0x3FFUL) << 10)
            | (((ulong)hfFreq & 0x1FFUL) << 20)
            | (((ulong)hfAmp & 0x3FFUL) << 30);

        for (var i = 0; i < 5; i++)
        {
            dest[i] = (byte)(value >> (8 * i));
        }
    }

    private static void WriteMotorBlock(Span<byte> dest, int counter, bool rumbleOn)
    {
        dest[0] = (byte)(0x50 | (counter & 0x0F));
        var amp = rumbleOn ? DefaultRumbleAmp : (ushort)0;
        for (var slot = 0; slot < 3; slot++)
        {
            EncodeVibrationFrame(DefaultRumbleLfFreq, amp, DefaultRumbleHfFreq, amp, dest.Slice(1 + (slot * 5), 5));
        }
    }

    private static void WriteMotorBlock(Span<byte> dest, int counter, in SwitchHdRumbleFrame frame)
    {
        dest[0] = (byte)(0x50 | (counter & 0x0F));
        var (lfFreq, lfAmp, hfFreq, hfAmp) = SwitchHdRumbleCodec.ToSwitch2Params(frame);
        for (var slot = 0; slot < 3; slot++)
        {
            EncodeVibrationFrame(lfFreq, lfAmp, hfFreq, hfAmp, dest.Slice(1 + (slot * 5), 5));
        }
    }

    /// <summary>
    /// Builds a BLE rumble payload for the given Switch 2 product:
    /// Pro 2 (33B: 0x00 + L(16) + R(16)), Joy-Con 2 (17B: 0x00 + 16B),
    /// or GameCube NSO (12B 0A:02 vibration command).
    /// </summary>
    public static byte[] BuildBleRumblePayload(ushort productId, int counter, bool rumbleOn)
    {
        if (productId == PidGameCubeNso)
        {
            return BuildCommand(0x0A, 0x02, [rumbleOn ? (byte)0x01 : (byte)0x00, 0x00, 0x00, 0x00], usb: false);
        }

        if (productId == PidPro2)
        {
            var payload = new byte[33];
            WriteMotorBlock(payload.AsSpan(1, 16), counter, rumbleOn);
            WriteMotorBlock(payload.AsSpan(17, 16), counter, rumbleOn);
            return payload;
        }

        var jcPayload = new byte[17];
        WriteMotorBlock(jcPayload.AsSpan(1, 16), counter, rumbleOn);
        return jcPayload;
    }

    public static byte[] BuildBleHdRumblePayload(ushort productId, int counter, in SwitchHdRumbleStereo stereo)
    {
        if (productId == PidGameCubeNso)
        {
            return BuildCommand(0x0A, 0x02, [!stereo.IsSilent ? (byte)0x01 : (byte)0x00, 0x00, 0x00, 0x00], usb: false);
        }

        if (productId == PidPro2)
        {
            var payload = new byte[33];
            WriteMotorBlock(payload.AsSpan(1, 16), counter, stereo.Left);
            WriteMotorBlock(payload.AsSpan(17, 16), counter, stereo.Right);
            return payload;
        }

        var jcFrame = IsLeftJoyconPid(productId) ? stereo.Left : stereo.Right;
        var jcPayload = new byte[17];
        WriteMotorBlock(jcPayload.AsSpan(1, 16), counter, jcFrame);
        return jcPayload;
    }

    private static bool IsLeftJoyconPid(ushort productId)
        => productId is PidJoycon2Left or BlePnpJoycon2Left;

    /// <summary>
    /// Builds Pro Controller 2 USB HID output report 0x02 (43 bytes = 1 + 0x2A).
    /// </summary>
    public static byte[] BuildUsbPro2RumbleReport(int counter, bool rumbleOn)
    {
        var report = new byte[UsbOutputReportSize];
        report[0] = 0x02;
        WriteMotorBlock(report.AsSpan(1, 16), counter, rumbleOn);
        WriteMotorBlock(report.AsSpan(17, 16), counter, rumbleOn);
        return report;
    }

    public static byte[] BuildUsbPro2HdRumbleReport(int counter, in SwitchHdRumbleStereo stereo)
    {
        var report = new byte[UsbOutputReportSize];
        report[0] = 0x02;
        WriteMotorBlock(report.AsSpan(1, 16), counter, stereo.Left);
        WriteMotorBlock(report.AsSpan(17, 16), counter, stereo.Right);
        return report;
    }

    /// <summary>
    /// Builds NSO GameCube USB HID output report 0x03 (43 bytes = 1 + 0x2A).
    /// </summary>
    public static byte[] BuildUsbGameCubeRumbleReport(int counter, bool rumbleOn)
    {
        var report = new byte[UsbOutputReportSize];
        report[0] = 0x03;
        report[1] = (byte)((rumbleOn ? 0x60 : 0x50) | (counter & 0x0F));
        report[2] = 0x00;
        report[3] = rumbleOn ? (byte)0x01 : (byte)0x00;
        report[4] = 0x00;
        return report;
    }

    // Raw write to the command characteristic to select input format 3
    // (Joy-Con 2 and GameCube only, NOT Pro 2) plus button mask 0x03FFFFFF.
    public static readonly byte[] InputFormat3Frame = [0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x03, 0x30];

    // Host pairing LTK payloads (0x15 subcommands), from Switch2Connect's pair().
    public static readonly byte[] PairLtk1 =
        [0x00, 0xEA, 0xBD, 0x47, 0x13, 0x89, 0x35, 0x42, 0xC6, 0x79, 0xEE, 0x07, 0xF2, 0x53, 0x2C, 0x6C, 0x31];
    public static readonly byte[] PairLtk2 =
        [0x00, 0x40, 0xB0, 0x8A, 0x5F, 0xCD, 0x1F, 0x9B, 0x41, 0x12, 0x5C, 0xAC, 0xC6, 0x3F, 0x38, 0xA0, 0x73];

    public static byte[] BuildPairSetMac(byte[] hostMac)
    {
        // 0x15:01 data = 00 02 + host MAC (LE) repeated twice.
        var data = new byte[14];
        data[1] = 0x02;
        Buffer.BlockCopy(hostMac, 0, data, 2, 6);
        Buffer.BlockCopy(hostMac, 0, data, 8, 6);
        return data;
    }

    /// <summary>
    /// BLE initialization sequence, in order. Verified against Switch2Connect.
    /// The (0x01, 0x01) step must be skipped on the Pro 2 (it returns status=4).
    /// </summary>
    public static IReadOnlyList<(byte Command, byte Sub, byte[] Data)> GetBleInitSequence(ushort productId)
    {
        var steps = new List<(byte, byte, byte[])>
        {
            (0x03, 0x0D, [0x01, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]),
            (0x07, 0x01, []),
            (0x16, 0x01, []),
            (0x15, 0x03, [0x00]),
            // feature mask 0x94 = motion + mouse + magnetometer; 0xFF causes phantom ZL/ZR
            (0x0C, 0x02, [0x94, 0x00, 0x00, 0x00]),
            (0x11, 0x03, []),
            (0x0A, 0x08, [0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x35, 0x00, 0x46, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]),
            (0x0C, 0x04, [0x94, 0x00, 0x00, 0x00]),
            (0x03, 0x0A, [0x09, 0x00, 0x00, 0x00]),
            (0x10, 0x01, []),
            (0x01, 0x0C, []),
        };

        // Pro Controller 2 answers 01:01 with status=4 on real hardware, so it is
        // the only step skipped for it (Switch2Connect does the same).
        if (productId != PidPro2)
        {
            steps.Add((0x01, 0x01, [0x00, 0x00, 0x00, 0x00]));
        }

        steps.Add((0x09, 0x07, [0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]));

        return steps;
    }

    /// <summary>
    /// USB vendor-interface activation sequence (17 commands), from NSW2-controller-enabler.
    /// Sent to a bulk OUT pipe; each frame uses the USB transport byte (0x00).
    /// </summary>
    public static IReadOnlyList<byte[]> GetGameCubeUsbInitSequence()
    {
        return
        [
            BuildCommand(0x03, 0x0D, [0x01, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], true),
            BuildCommand(0x07, 0x01, [], true),
            BuildCommand(0x16, 0x01, [], true),
            // REQUEST_CONTROLLER_MAC
            BuildCommand(0x15, 0x01, [0x00, 0x02, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], true),
            // LTK_REQUEST
            BuildCommand(0x15, 0x02, [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], true),
            BuildCommand(0x15, 0x03, [0x00], true),
            BuildCommand(0x09, 0x07, [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00], true),
            BuildCommand(0x0C, 0x02, [0x27, 0x00, 0x00, 0x00], true),
            BuildCommand(0x11, 0x03, [], true),
            BuildCommand(0x0A, 0x08, [0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x35, 0x00, 0x46, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00], true),
            BuildCommand(0x0C, 0x04, [0x27, 0x00, 0x00, 0x00], true),
            // ENABLE_HAPTICS
            BuildCommand(0x03, 0x0A, [0x09, 0x00, 0x00, 0x00], true),
            BuildCommand(0x10, 0x01, [], true),
            BuildCommand(0x01, 0x0C, [], true),
            BuildCommand(0x03, 0x01, [0x00], true),
            BuildCommand(0x0A, 0x02, [0x03, 0x00, 0x00], true),
            // SET_PLAYER_LED
            BuildCommand(0x09, 0x07, [0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00], true),
        ];
    }

    /// <summary>
    /// Pro Controller 2 USB initialization (XinHeLianSheng-Pro2-Bridge, verified).
    /// Replies are matched on the command channel.
    /// </summary>
    public static IReadOnlyList<(byte Command, byte Sub, byte[] Data)> GetPro2UsbInitSequence()
    {
        // Switch2Connect _startup_commands for a wired Pro 2 — the exact
        // sequence verified on real hardware (5 commands, no GC haptics pair).
        return
        [
            (0x03, 0x0D, [0x01, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]), // USB_INIT
            (0x09, 0x07, [0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]), // set LED 1
            (0x0C, 0x02, [0x27, 0x00, 0x00, 0x00]),                       // feature init 0x27
            (0x0C, 0x04, [0x27, 0x00, 0x00, 0x00]),                       // feature enable 0x27
            (0x03, 0x0A, [0x05, 0x00, 0x00, 0x00]),                       // select report 0x05
        ];
    }

    /// <summary>
    /// Audio initialization commands for Pro Controller 2 over USB (firmware 2.x+ UAC1 DAC).
    /// Non-fatal on factory 1.x firmware where DSP audio is not active.
    /// </summary>
    public static IReadOnlyList<(byte Command, byte Sub, byte[] Data)> GetPro2UsbAudioInitSequence()
    {
        return
        [
            (0x18, 0x01, []),                                         // query audio DSP params
            (0x18, 0x03, [0x07]),                                     // enable audio routing
            (0x17, 0x02, [0x80, 0xBB, 0x00, 0x00, 0x02, 0xF0, 0x00]), // configure 48 kHz stereo
        ];
    }

    public static bool IsHeadsetConnectedFromRawState(byte rawState)
    {
        return (rawState & 0x07) is 0x05 or 0x07;
    }

    /// <summary>
    /// Splits a 240-byte Opus/CELT frame into the two 123-byte GATT writes required
    /// by Pro Controller 2 speaker streaming (stream 0x04 first half, stream 0x02 second half).
    /// </summary>
    public static void BuildBleAudioChunks(ReadOnlySpan<byte> opus240, Span<byte> chunk1, Span<byte> chunk2)
    {
        chunk1[0] = 0x00;
        chunk1[1] = 0x04;
        chunk1[2] = AudioBleChunkBytes;
        opus240.Slice(0, AudioBleChunkBytes).CopyTo(chunk1.Slice(3, AudioBleChunkBytes));

        chunk2[0] = 0x00;
        chunk2[1] = 0x02;
        chunk2[2] = AudioBleChunkBytes;
        opus240.Slice(AudioBleChunkBytes, AudioBleChunkBytes).CopyTo(chunk2.Slice(3, AudioBleChunkBytes));
    }

    // Player LED patterns indexed by pad id (joycon2pc map)
    private static readonly byte[] _playerLedPatterns = [0x01, 0x02, 0x04, 0x08, 0x03, 0x06, 0x0C, 0x0F];

    public static byte[] BuildPlayerLedCommand(int padId)
    {
        var data = new byte[8];
        data[0] = _playerLedPatterns[Math.Clamp(padId, 0, _playerLedPatterns.Length - 1)];

        return data;
    }

    // -----------------------------------------------------------------------
    // Input reports
    // -----------------------------------------------------------------------

    public struct Ns2Input
    {
        public uint Buttons;          // NS2 u32 button mask
        public ushort LeftX;
        public ushort LeftY;
        public ushort RightX;
        public ushort RightY;
        public byte TriggerLeft;      // GameCube analog triggers only
        public byte TriggerRight;
        public short AccelX;
        public short AccelY;
        public short AccelZ;
        public short GyroX;
        public short GyroY;
        public short GyroZ;
        public ushort BatteryMillivolts;
        public byte ChargeState;
        public ushort MouseX;
        public ushort MouseY;
        public ushort MouseRoughness;
        public ushort MouseDistance;
        public bool HasMotion;
    }

    // NS2 button mask bits
    public const uint BtnY = 0x0000001;
    public const uint BtnX = 0x0000002;
    public const uint BtnB = 0x0000004;
    public const uint BtnA = 0x0000008;
    public const uint BtnSrR = 0x0000010;
    public const uint BtnSlR = 0x0000020;
    public const uint BtnR = 0x0000040;
    public const uint BtnZr = 0x0000080;
    public const uint BtnMinus = 0x0000100;
    public const uint BtnPlus = 0x0000200;
    public const uint BtnRStick = 0x0000400;
    public const uint BtnLStick = 0x0000800;
    public const uint BtnHome = 0x0001000;
    public const uint BtnCapture = 0x0002000;
    public const uint BtnC = 0x0004000;
    public const uint BtnDown = 0x0010000;
    public const uint BtnUp = 0x0020000;
    public const uint BtnRight = 0x0040000;
    public const uint BtnLeft = 0x0080000;
    public const uint BtnSrL = 0x0100000;
    public const uint BtnSlL = 0x0200000;
    public const uint BtnL = 0x0400000;
    public const uint BtnZl = 0x0800000;
    public const uint BtnGr = 0x1000000;
    public const uint BtnGl = 0x2000000;
    public const uint BtnHeadset = 0x10000000;
    public const uint BtnGcLClick = 0x40000000;
    public const uint BtnGcRClick = 0x80000000;

    public static ushort Unpack12X(ReadOnlySpan<byte> data, int offset)
    {
        return (ushort)(data[offset] | ((data[offset + 1] & 0x0F) << 8));
    }

    public static ushort Unpack12Y(ReadOnlySpan<byte> data, int offset)
    {
        return (ushort)(((data[offset + 1] >> 4) & 0x0F) | (data[offset + 2] << 4));
    }

    /// <summary>
    /// Decodes a standard 63-byte NS2 report (BLE notification body or the payload of
    /// USB report 0x05) and the GameCube layout. Returns false for command replies
    /// (byte 0 == 0x21/0x02) and unrecognized reports.
    /// </summary>
    public static bool TryDecodeInputReport(ReadOnlySpan<byte> report, bool gameCubeLayout, out Ns2Input input)
    {
        input = default;

        if (report.IsEmpty)
        {
            return false;
        }

        // USB reports carry a leading report ID byte (64 B = 1 B ID + 63 B payload);
        // BLE notifications do not, so report[0] there is just the packet counter
        // and must never be stripped.
        if (report.Length == StandardReportLen + 1)
        {
            if (report[0] is 0x21 or 0x02)
            {
                return false; // subcommand / SPI reply
            }

            if (report[0] is 0x30 or 0x31 or 0x05 or 0x09 or 0x0A or 0x01 or 0xA1)
            {
                report = report[1..];
            }
        }

        if (gameCubeLayout)
        {
            return TryDecodeGameCubeReport(report, ref input);
        }

        if (report.Length >= AudioExtendedReportLen)
        {
            return TryDecodeExtendedPro2AudioReport(report, out input);
        }

        if (report.Length < 60)
        {
            return false;
        }

        input.Buttons = BitConverter.ToUInt32(report.Slice(4, 4));
        input.LeftX = Unpack12X(report, 10);
        input.LeftY = Unpack12Y(report, 10);
        input.RightX = Unpack12X(report, 13);
        input.RightY = Unpack12Y(report, 13);
        input.MouseX = BitConverter.ToUInt16(report.Slice(16, 2));
        input.MouseY = BitConverter.ToUInt16(report.Slice(18, 2));
        input.MouseRoughness = BitConverter.ToUInt16(report.Slice(20, 2));
        input.MouseDistance = BitConverter.ToUInt16(report.Slice(22, 2));
        input.BatteryMillivolts = BitConverter.ToUInt16(report.Slice(31, 2));
        input.ChargeState = report.Length > 33 ? report[33] : (byte)0;
        input.AccelX = BitConverter.ToInt16(report.Slice(48, 2));
        input.AccelY = BitConverter.ToInt16(report.Slice(50, 2));
        input.AccelZ = BitConverter.ToInt16(report.Slice(52, 2));
        input.GyroX = BitConverter.ToInt16(report.Slice(54, 2));
        input.GyroY = BitConverter.ToInt16(report.Slice(56, 2));
        input.GyroZ = BitConverter.ToInt16(report.Slice(58, 2));
        input.HasMotion = true;

        SanitizeSticks(ref input);

        return true;
    }

    /// <summary>
    /// Decodes the 112-byte extended headset/input report (characteristic 0x002E / handle 0x002D)
    /// used as a fallback if standard 0x05 notifications pause while audio is active.
    /// </summary>
    public static bool TryDecodeExtendedPro2AudioReport(ReadOnlySpan<byte> report, out Ns2Input input)
    {
        input = default;

        if (report.Length < AudioExtendedReportLen)
        {
            return false;
        }

        var b0 = report[2];
        var b1 = report[3];
        var b2 = report[4];
        uint buttons = 0;

        if ((b0 & 0x01) != 0) buttons |= BtnB;
        if ((b0 & 0x02) != 0) buttons |= BtnA;
        if ((b0 & 0x04) != 0) buttons |= BtnY;
        if ((b0 & 0x08) != 0) buttons |= BtnX;
        if ((b0 & 0x10) != 0) buttons |= BtnR;
        if ((b0 & 0x20) != 0) buttons |= BtnZr;
        if ((b0 & 0x40) != 0) buttons |= BtnPlus;
        if ((b0 & 0x80) != 0) buttons |= BtnRStick;

        if ((b1 & 0x01) != 0) buttons |= BtnDown;
        if ((b1 & 0x02) != 0) buttons |= BtnRight;
        if ((b1 & 0x04) != 0) buttons |= BtnLeft;
        if ((b1 & 0x08) != 0) buttons |= BtnUp;
        if ((b1 & 0x10) != 0) buttons |= BtnL;
        if ((b1 & 0x20) != 0) buttons |= BtnZl;
        if ((b1 & 0x40) != 0) buttons |= BtnMinus;
        if ((b1 & 0x80) != 0) buttons |= BtnLStick;

        if ((b2 & 0x01) != 0) buttons |= BtnHome;
        if ((b2 & 0x02) != 0) buttons |= BtnCapture;
        if ((b2 & 0x04) != 0) buttons |= BtnGr;
        if ((b2 & 0x08) != 0) buttons |= BtnGl;
        if ((b2 & 0x10) != 0) buttons |= BtnC;

        if (IsHeadsetConnectedFromRawState(report[0x0D]))
        {
            buttons |= BtnHeadset;
        }

        input.Buttons = buttons;
        input.LeftX = Unpack12X(report, 5);
        input.LeftY = Unpack12Y(report, 5);
        input.RightX = Unpack12X(report, 8);
        input.RightY = Unpack12Y(report, 8);
        input.HasMotion = false;

        SanitizeSticks(ref input);

        return true;
    }

    // GameCube report layout (Switch2Connect ControllerInputData):
    // [0] time, [2:5] buttons b1/b2/b3, [5:8] stick1, [8:11] stick2,
    // [12]/[13] analog triggers, [34:40] accel, [40:46] gyro.
    private static bool TryDecodeGameCubeReport(ReadOnlySpan<byte> report, ref Ns2Input input)
    {
        if (report.Length < 14)
        {
            return false;
        }

        var b1 = report[2];
        var b2 = report[3];
        var b3 = report[4];
        uint buttons = 0;

        if ((b1 & 0x01) != 0) buttons |= BtnB;
        if ((b1 & 0x02) != 0) buttons |= BtnA;
        if ((b1 & 0x04) != 0) buttons |= BtnY;
        if ((b1 & 0x08) != 0) buttons |= BtnX;
        if ((b1 & 0x10) != 0) buttons |= BtnZr | BtnGcRClick;
        if ((b1 & 0x20) != 0) buttons |= BtnR;      // GC "Z" maps to R
        if ((b1 & 0x40) != 0) buttons |= BtnPlus;   // Start
        if ((b2 & 0x01) != 0) buttons |= BtnDown;
        if ((b2 & 0x02) != 0) buttons |= BtnRight;
        if ((b2 & 0x04) != 0) buttons |= BtnLeft;
        if ((b2 & 0x08) != 0) buttons |= BtnUp;
        if ((b2 & 0x10) != 0) buttons |= BtnZl | BtnGcLClick;
        if ((b2 & 0x20) != 0) buttons |= BtnL;      // GC analog ZL = L bumper
        if ((b3 & 0x01) != 0) buttons |= BtnHome;
        if ((b3 & 0x02) != 0) buttons |= BtnCapture;
        if ((b3 & 0x10) != 0) buttons |= BtnC;

        input.Buttons = buttons;
        input.LeftX = Unpack12X(report, 5);
        input.LeftY = Unpack12Y(report, 5);
        input.RightX = Unpack12X(report, 8);
        input.RightY = Unpack12Y(report, 8);
        input.TriggerLeft = RemapGcTrigger(report[12]);
        input.TriggerRight = RemapGcTrigger(report[13]);

        if (report.Length >= 46)
        {
            input.AccelX = BitConverter.ToInt16(report.Slice(34, 2));
            input.AccelY = BitConverter.ToInt16(report.Slice(36, 2));
            input.AccelZ = BitConverter.ToInt16(report.Slice(38, 2));
            input.GyroX = BitConverter.ToInt16(report.Slice(40, 2));
            input.GyroY = BitConverter.ToInt16(report.Slice(42, 2));
            input.GyroZ = BitConverter.ToInt16(report.Slice(44, 2));
            input.HasMotion = true;
        }

        SanitizeSticks(ref input);

        return true;
    }

    /// <summary>
    /// Decodes a legacy Switch-1-style HID report (0x30/0x31) that the Pro 2 may
    /// emit over USB: buttons [3:6] (same u32 mask), sticks [6:9]/[9:12],
    /// first IMU sample at [13:25].
    /// </summary>
    public static bool TryDecodeLegacyReport(ReadOnlySpan<byte> report, out Ns2Input input)
    {
        input = default;

        if (report.Length < 25 || report[0] is not (0x30 or 0x31))
        {
            return false;
        }

        input.Buttons = (uint)(report[3] | (report[4] << 8) | (report[5] << 16));
        input.LeftX = Unpack12X(report, 6);
        input.LeftY = Unpack12Y(report, 6);
        input.RightX = Unpack12X(report, 9);
        input.RightY = Unpack12Y(report, 9);
        input.AccelX = BitConverter.ToInt16(report.Slice(13, 2));
        input.AccelY = BitConverter.ToInt16(report.Slice(15, 2));
        input.AccelZ = BitConverter.ToInt16(report.Slice(17, 2));
        input.GyroX = BitConverter.ToInt16(report.Slice(19, 2));
        input.GyroY = BitConverter.ToInt16(report.Slice(21, 2));
        input.GyroZ = BitConverter.ToInt16(report.Slice(23, 2));
        input.HasMotion = true;

        SanitizeSticks(ref input);

        return true;
    }

    public static BatteryLevel DecodeBatteryLevel(ushort millivolts, bool isJoycon)
    {
        if (millivolts is < 2000 or > 4600)
        {
            return BatteryLevel.Unknown;
        }

        // Joy-Con 2 reports ADC millivolts in the ~2800..3260 mV range over BLE.
        if (isJoycon && millivolts <= 3450)
        {
            if (millivolts >= 3220) return BatteryLevel.Full;
            if (millivolts >= 3130) return BatteryLevel.Medium;
            if (millivolts >= 3000) return BatteryLevel.Low;
            if (millivolts >= 2850) return BatteryLevel.Critical;
            return BatteryLevel.Empty;
        }

        // Standard 1S Li-ion voltage curve (~3.3..4.2 V) for Pro 2 / GameCube NSO.
        if (millivolts >= 3950) return BatteryLevel.Full;
        if (millivolts >= 3720) return BatteryLevel.Medium;
        if (millivolts >= 3550) return BatteryLevel.Low;
        if (millivolts >= 3400) return BatteryLevel.Critical;
        return BatteryLevel.Empty;
    }

    public static int DecodeBatteryPercent(ushort millivolts, bool isJoycon)
    {
        if (millivolts is < 2000 or > 4600)
        {
            return -1;
        }

        if (isJoycon && millivolts <= 3450)
        {
            return Math.Clamp((millivolts - 2800) * 100 / (3260 - 2800), 0, 100);
        }

        return Math.Clamp((millivolts - 3350) * 100 / (4150 - 3350), 0, 100);
    }

    public static int BatteryLevelToPercent(BatteryLevel level) => level switch
    {
        BatteryLevel.Full => 100,
        BatteryLevel.Medium => 75,
        BatteryLevel.Low => 50,
        BatteryLevel.Critical => 20,
        BatteryLevel.Empty => 5,
        _ => -1
    };

    public static bool IsChargingFromState(byte chargeState, bool isUsb)
        => isUsb || chargeState == 0x34;

    public static (string BodyHex, string ButtonHex, string AccentHex) GetDefaultColors(Joycon.ControllerType type)
    {
        return type switch
        {
            Joycon.ControllerType.Joycon2Left => ("#2B2E33", "#1B1D21", "#3FA9F5"),
            Joycon.ControllerType.Joycon2Right => ("#2B2E33", "#1B1D21", "#FF5E5B"),
            Joycon.ControllerType.Pro2 => ("#26292E", "#E4E7EC", "#4B525E"),
            Joycon.ControllerType.GameCubeNSO => ("#58429C", "#39B54A", "#9A8BD6"),
            Joycon.ControllerType.JoyconLeft => ("#0AB9E6", "#1E1E1E", "#0AB9E6"),
            Joycon.ControllerType.JoyconRight => ("#FF3C28", "#1E1E1E", "#FF3C28"),
            Joycon.ControllerType.Pro => ("#2D3138", "#D8DCE2", "#4B525E"),
            Joycon.ControllerType.SNES => ("#A8ACB5", "#5C4B99", "#8E7CC3"),
            Joycon.ControllerType.NES => ("#C7C9CE", "#2B2E33", "#D12F2F"),
            Joycon.ControllerType.N64 => ("#7D828C", "#2C5E9E", "#D4B83A"),
            Joycon.ControllerType.FamicomI => ("#C4A882", "#7C2529", "#A12B2F"),
            Joycon.ControllerType.FamicomII => ("#C4A882", "#7C2529", "#A12B2F"),
            _ => ("#2D3138", "#E4E7EC", "#4B525E")
        };
    }

    public static (string BodyHex, string ButtonHex, string AccentHex) ParseControllerColors(
        ReadOnlySpan<byte> spiBytes,
        Joycon.ControllerType type)
    {
        var defaults = GetDefaultColors(type);
        var body = TryFormatRgb(spiBytes, 0) ?? defaults.BodyHex;
        var button = TryFormatRgb(spiBytes, 3) ?? defaults.ButtonHex;
        var highlight = TryFormatRgb(spiBytes, 6);
        var grip = TryFormatRgb(spiBytes, 9);
        var accent = highlight ?? grip ?? defaults.AccentHex;
        return (body, button, accent);
    }

    private static string? TryFormatRgb(ReadOnlySpan<byte> data, int offset)
    {
        if (offset + 3 > data.Length)
        {
            return null;
        }

        var r = data[offset];
        var g = data[offset + 1];
        var b = data[offset + 2];

        // Ignore unprogrammed (FF FF FF) or zeroed (00 00 00) SPI triplets.
        if ((r == 0xFF && g == 0xFF && b == 0xFF) || (r == 0x00 && g == 0x00 && b == 0x00))
        {
            return null;
        }

        return $"#{r:X2}{g:X2}{b:X2}";
    }

    // GC analog trigger raw range ~36-240 -> 0-255
    private static byte RemapGcTrigger(byte raw)
    {
        return (byte)Math.Clamp((raw - 36) * 255 / (240 - 36), 0, 255);
    }

    private static void SanitizeSticks(ref Ns2Input input)
    {
        // A disconnected/reset stick reports 0 or 2047; treat as neutral.
        const ushort Neutral = 1998;

        if (input.LeftX is 0 or 2047 || input.LeftY is 0 or 2047)
        {
            input.LeftX = Neutral;
            input.LeftY = Neutral;
        }

        if (input.RightX is 0 or 2047 || input.RightY is 0 or 2047)
        {
            input.RightX = Neutral;
            input.RightY = Neutral;
        }
    }

    /// <summary>
    /// Parses a stick calibration record (first 9 bytes, 12-bit pairs):
    /// center = [0:3], min = [3:6], max = [6:9] — verified in Switch2Connect.
    /// Returns values ordered for StickLimitsCalibration: [maxX, maxY, centerX, centerY, minX, minY].
    /// </summary>
    public static bool TryParseStickCalibration(ReadOnlySpan<byte> payload, out ushort[] values)
    {
        values = [];

        if (payload.Length < 9 || (payload[0] == 0xFF && payload[1] == 0xFF && payload[2] == 0xFF))
        {
            return false;
        }

        values =
        [
            Unpack12X(payload, 6), Unpack12Y(payload, 6), // max (absolute range above center)
            Unpack12X(payload, 0), Unpack12Y(payload, 0), // center
            Unpack12X(payload, 3), Unpack12Y(payload, 3), // min (absolute range below center)
        ];

        // Garbage reads (failed bridges, uninitialized GC records) must not
        // pin a stick to an extreme: reject implausible centers and ranges.
        var centerX = values[2];
        var centerY = values[3];
        if (centerX is < 1024 or > 3072 || centerY is < 1024 or > 3072 ||
            values[0] == 0 || values[1] == 0 || values[4] == 0 || values[5] == 0 ||
            values[0] > 4095 - centerX || values[1] > 4095 - centerY ||
            values[4] > centerX || values[5] > centerY)
        {
            values = [];
            return false;
        }

        return true;
    }
}

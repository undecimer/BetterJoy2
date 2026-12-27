using System;
using BetterJoy.Controller.Mapping;
using BetterJoy.Hardware.Calibration;
using BetterJoy.Hardware.Data;
using BetterJoy.Linux.Uhid;
using Xunit;

namespace BetterJoy.Tests;

public sealed class LinuxUhidProtocolTests
{
    [Fact]
    public void BuildCreate2Event_MatchesLinuxUhidHeaderOffsets()
    {
        ReadOnlySpan<byte> rd = [0x05, 0x01, 0x09, 0x05, 0xA1, 0x01, 0xC0];
        var ev = LinuxUhidNative.BuildCreate2Event(
            name: "Pro Controller",
            phys: "betterjoy/uhid/aabbccddeeff",
            uniq: "aa:bb:cc:dd:ee:ff",
            bus: LinuxUhidNative.BUS_BLUETOOTH,
            vendor: 0x057E,
            product: 0x2009,
            version: 0x0001,
            reportDescriptor: rd);

        Assert.Equal(LinuxUhidNative.UHID_CREATE2, BitConverter.ToUInt32(ev, 0));
        Assert.Equal((ushort)rd.Length, BitConverter.ToUInt16(ev, LinuxUhidNative.Create2RdSizeOffset));
        Assert.Equal(LinuxUhidNative.BUS_BLUETOOTH, BitConverter.ToUInt16(ev, LinuxUhidNative.Create2BusOffset));
        Assert.Equal(0x057Eu, BitConverter.ToUInt32(ev, LinuxUhidNative.Create2VendorOffset));
        Assert.Equal(0x2009u, BitConverter.ToUInt32(ev, LinuxUhidNative.Create2ProductOffset));
        Assert.Equal(0x0001u, BitConverter.ToUInt32(ev, LinuxUhidNative.Create2VersionOffset));
        Assert.Equal(0u, BitConverter.ToUInt32(ev, LinuxUhidNative.Create2CountryOffset));
        Assert.True(ev.AsSpan(LinuxUhidNative.Create2RdDataOffset, rd.Length).SequenceEqual(rd));
    }

    [Fact]
    public void SwitchPro_VirtualSpiCalibration_DecodesCleanlyWithStickLimitsCalibration()
    {
        Span<byte> leftBytes = stackalloc byte[9];
        Span<byte> rightBytes = stackalloc byte[9];
        LinuxUhidSwitchPro.ReadVirtualSpi(0x603D, 9, leftBytes);
        LinuxUhidSwitchPro.ReadVirtualSpi(0x6046, 9, rightBytes);

        var leftCal = StickLimitsCalibration.FromLeftStickCalibrationBytes(leftBytes);
        var rightCal = StickLimitsCalibration.FromRightStickCalibrationBytes(rightBytes);

        Assert.Equal(2048, leftCal.XCenter);
        Assert.Equal(2048, leftCal.YCenter);
        Assert.Equal(1528, leftCal.XMax);
        Assert.Equal(1528, leftCal.YMax);
        Assert.Equal(1528, leftCal.XMin);
        Assert.Equal(1528, leftCal.YMin);

        Assert.Equal(2048, rightCal.XCenter);
        Assert.Equal(2048, rightCal.YCenter);
        Assert.Equal(1528, rightCal.XMax);
        Assert.Equal(1528, rightCal.YMax);
        Assert.Equal(1528, rightCal.XMin);
        Assert.Equal(1528, rightCal.YMin);

        // User calibration magic must stay 0xFF (absent) so kernel/SDL uses factory cal
        Span<byte> userMagic = stackalloc byte[2];
        LinuxUhidSwitchPro.ReadVirtualSpi(0x8010, 2, userMagic);
        Assert.Equal(0xFF, userMagic[0]);
        Assert.Equal(0xFF, userMagic[1]);
    }

    [Fact]
    public void SwitchPro_SubcommandsAndInput30AndHdRumble_MatchSpec()
    {
        using var pro = new LinuxUhidSwitchPro(mac: "11:22:33:44:55:66");

        Span<byte> infoReply = stackalloc byte[49];
        Assert.True(pro.TryBuildSubcommandReply(0x02, ReadOnlySpan<byte>.Empty, infoReply));
        Assert.Equal(0x21, infoReply[0]);
        Assert.Equal(0x82, infoReply[13]);
        Assert.Equal(0x02, infoReply[14]);
        Assert.Equal(0x03, infoReply[17]); // Pro Controller

        Span<byte> spiArgs = stackalloc byte[5];
        BitConverter.TryWriteBytes(spiArgs[..4], 0x6050u);
        spiArgs[4] = 12;
        Span<byte> spiReply = stackalloc byte[49];
        Assert.True(pro.TryBuildSubcommandReply(0x10, spiArgs, spiReply));
        Assert.Equal(0x90, spiReply[13]);
        Assert.Equal(0x10, spiReply[14]);
        Assert.Equal(12, spiReply[19]);
        Assert.Equal(0xFF, spiReply[26]); // BetterJoy coral-red left grip R

        var state = new OutputControllerSwitchProInputState
        {
            A = true,
            ZL = true,
            LeftX = 2048,
            LeftY = 2048,
            RightX = 3000,
            RightY = 1000,
            AccelZ = 4096,
            GyroY = -320,
            BatteryNibble = 0x08,
            HasMotion = true
        };
        Span<byte> report30 = stackalloc byte[49];
        LinuxUhidSwitchPro.PackInputReport30(in state, 42, report30);
        Assert.Equal(0x30, report30[0]);
        Assert.Equal(42, report30[1]);
        Assert.Equal(0x08, report30[3] & 0x08); // A
        Assert.Equal(0x80, report30[5] & 0x80); // ZL
        Assert.Equal((short)4096, BitConverter.ToInt16(report30.Slice(17, 2)));
        Assert.Equal((short)-320, BitConverter.ToInt16(report30.Slice(21, 2)));
        Assert.Equal((short)4096, BitConverter.ToInt16(report30.Slice(41, 2))); // 3rd IMU frame

        SwitchProFeedbackEventArgs? received = null;
        pro.FeedbackReceived += e => received = e;
        Span<byte> rumble8 = stackalloc byte[8];
        SwitchHdRumbleCodec.EncodeSwitch1Stereo(
            new SwitchHdRumbleStereo(
                new SwitchHdRumbleFrame(120f, 0.5f, 300f, 0.2f),
                new SwitchHdRumbleFrame(160f, 0.1f, 380f, 0.8f)),
            rumble8);
        pro.ProcessIncomingRumble(rumble8);
        Assert.NotNull(received);
        Assert.False(received.Value.Rumble.IsSilent);
    }

    [Fact]
    public void DualSense_And_DualShock4_ReportsAndCalibration_HaveExpectedLengthsAndOffsets()
    {
        Span<byte> ds5Cal = stackalloc byte[41];
        LinuxUhidDualSense.BuildCalibrationFeature05(ds5Cal);
        Assert.Equal(0x05, ds5Cal[0]);
        Assert.Equal((short)16384, BitConverter.ToInt16(ds5Cal.Slice(7, 2)));
        Assert.Equal((short)1000, BitConverter.ToInt16(ds5Cal.Slice(19, 2)));
        Assert.Equal((short)8192, BitConverter.ToInt16(ds5Cal.Slice(23, 2)));

        var ds5State = new OutputControllerDualSenseInputState
        {
            Cross = true,
            MicMute = true,
            DPad = DpadDirection.North,
            ThumbLeftX = 128,
            ThumbLeftY = 64,
            GyroX = 123,
            AccelZ = 8192,
            BatteryPercent = 80,
            HasMotion = true
        };
        Span<byte> ds5Report = stackalloc byte[64];
        LinuxUhidDualSense.PackInputReport01(in ds5State, 5, 9, ds5Report, packetSeq: 0x01020304u);
        Assert.Equal(0x01, ds5Report[0]);
        Assert.Equal(0x20, ds5Report[8] & 0xF0); // Cross
        Assert.Equal(0x04, ds5Report[10] & 0x04); // MicMute
        Assert.Equal(0x01020304u, BitConverter.ToUInt32(ds5Report.Slice(12, 4))); // rgucPacketSequence
        Assert.Equal((short)123, BitConverter.ToInt16(ds5Report.Slice(16, 2)));
        Assert.Equal((short)8192, BitConverter.ToInt16(ds5Report.Slice(26, 2)));
        Assert.Equal(0x08, ds5Report[54]); // USB connected (ucConnectState)

        // DualSense output report 0x02 parsing (standard + SDL enhanced_rumble + non-rumble)
        Span<byte> ds5Out = stackalloc byte[48];
        ds5Out[0] = 0x02;
        ds5Out[1] = 0x03;
        ds5Out[3] = 0x55; // right / small motor
        ds5Out[4] = 0xAA; // left / large motor
        Assert.True(LinuxUhidDualSense.TryParseOutputReport02(ds5Out, out var stdFeedback));
        Assert.Equal((byte)0xAA, stdFeedback.LargeMotor);
        Assert.Equal((byte)0x55, stdFeedback.SmallMotor);

        ds5Out.Clear();
        ds5Out[0] = 0x02;
        ds5Out[3] = 0x22;
        ds5Out[4] = 0x77;
        ds5Out[39] = 0x04; // ucEnableBits3 enhanced_rumble
        Assert.True(LinuxUhidDualSense.TryParseOutputReport02(ds5Out, out var enhFeedback));
        Assert.Equal((byte)0x77, enhFeedback.LargeMotor);
        Assert.Equal((byte)0x22, enhFeedback.SmallMotor);

        ds5Out.Clear();
        ds5Out[0] = 0x02;
        ds5Out[1] = 0x04; // LED only, no rumble
        Assert.False(LinuxUhidDualSense.TryParseOutputReport02(ds5Out, out _));

        Span<byte> ds4Cal = stackalloc byte[37];
        LinuxUhidDualShock4.BuildCalibrationFeature02(ds4Cal);
        Assert.Equal(0x02, ds4Cal[0]);
        Assert.Equal((short)16384, BitConverter.ToInt16(ds4Cal.Slice(7, 2)));
        Assert.Equal((short)8192, BitConverter.ToInt16(ds4Cal.Slice(23, 2)));

        var ds4State = new OutputControllerDualShock4InputState
        {
            Circle = true,
            Touchpad = true,
            DPad = DpadDirection.East,
            GyroZ = -456,
            AccelY = 8192,
            HasMotion = true
        };
        Span<byte> ds4Report = stackalloc byte[64];
        LinuxUhidDualShock4.PackInputReport01(in ds4State, 3, ds4Report);
        Assert.Equal(0x01, ds4Report[0]);
        Assert.Equal(0x42, ds4Report[5]); // East (2) | Circle (0x40)
        Assert.Equal(0x02, ds4Report[7]); // Touchpad
        Assert.Equal((short)-456, BitConverter.ToInt16(ds4Report.Slice(17, 2)));
        Assert.Equal((short)8192, BitConverter.ToInt16(ds4Report.Slice(21, 2)));
    }

    [Fact]
    public void DualSenseAndDualShock4_HidDescriptors_DeclareGamepadControlsAndExact504Bits()
    {
        AssertSonyGamepadDescriptor(LinuxUhidDualSense.ReportDescriptorBytes, "DualSense");
        AssertSonyGamepadDescriptor(LinuxUhidDualShock4.ReportDescriptorBytes, "DualShock4");
    }

    private static void AssertSonyGamepadDescriptor(ReadOnlySpan<byte> desc, string label)
    {
        Assert.True(ContainsSequence(desc, [0x05, 0x01, 0x09, 0x05]), $"{label} missing Generic Desktop / Game Pad header.");
        Assert.True(ContainsSequence(desc, [0x09, 0x39]), $"{label} missing Hat Switch usage (0x39).");
        Assert.True(ContainsSequence(desc, [0x05, 0x09, 0x19, 0x01, 0x29, 0x0E]), $"{label} missing 14-button usage range.");
        Assert.True(ContainsSequence(desc, [0x09, 0x33, 0x09, 0x34]), $"{label} missing Rx/Ry trigger usages.");

        var input01Bits = SumInputReportBits(desc, targetReportId: 0x01);
        Assert.Equal(504, input01Bits); // 63 payload bytes * 8 bits (+ 1 Report ID byte = 64 bytes total)
    }

    private static bool ContainsSequence(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle)
    {
        return haystack.IndexOf(needle) >= 0;
    }

    private static int SumInputReportBits(ReadOnlySpan<byte> desc, byte targetReportId)
    {
        var i = 0;
        var reportId = 0;
        var reportSize = 0;
        var reportCount = 0;
        var totalBits = 0;

        while (i < desc.Length)
        {
            var prefix = desc[i++];
            if (prefix == 0xFE) // long item
            {
                if (i + 1 >= desc.Length) break;
                var len = desc[i];
                i += 2 + len;
                continue;
            }

            var sizeCode = prefix & 0x03;
            var dataLen = sizeCode == 3 ? 4 : sizeCode;
            var tag = prefix & 0xFC;
            var value = 0;
            for (var b = 0; b < dataLen && i + b < desc.Length; b++)
            {
                value |= desc[i + b] << (8 * b);
            }
            i += dataLen;

            switch (tag)
            {
                case 0x84: // Report ID
                    reportId = value;
                    break;
                case 0x74: // Report Size
                    reportSize = value;
                    break;
                case 0x94: // Report Count
                    reportCount = value;
                    break;
                case 0x80: // Input
                    if (reportId == targetReportId)
                    {
                        totalBits += reportSize * reportCount;
                    }
                    break;
            }
        }

        return totalBits;
    }
}

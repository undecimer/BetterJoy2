using System;
using System.Buffers.Binary;
using BetterJoy.Controller;
using BetterJoy.Controller.Switch2;
using Xunit;

namespace BetterJoy.Tests;

public sealed class Ns2ProtocolTests
{
    [Fact]
    public void TryGetControllerType_RecognizesAllSwitch2Pids()
    {
        Assert.True(Ns2Protocol.TryGetControllerType(Ns2Protocol.PidPro2, out var pro2));
        Assert.Equal(Joycon.ControllerType.Pro2, pro2);

        Assert.True(Ns2Protocol.TryGetControllerType(Ns2Protocol.PidJoycon2Left, out var jcL));
        Assert.Equal(Joycon.ControllerType.Joycon2Left, jcL);

        Assert.True(Ns2Protocol.TryGetControllerType(Ns2Protocol.PidJoycon2Right, out var jcR));
        Assert.Equal(Joycon.ControllerType.Joycon2Right, jcR);

        Assert.True(Ns2Protocol.TryGetControllerType(Ns2Protocol.PidGameCubeNso, out var gc));
        Assert.Equal(Joycon.ControllerType.GameCubeNSO, gc);

        Assert.False(Ns2Protocol.TryGetControllerType(0x9999, out _));
    }

    [Fact]
    public void BuildCommand_BleAndUsbHeaders_AreCorrect()
    {
        var ble = Ns2Protocol.BuildCommand(0x02, 0x04, [0x0B, 0x00], usb: false);
        Assert.Equal(0x02, ble[0]);
        Assert.Equal(0x91, ble[1]);
        Assert.Equal(0x01, ble[2]);
        Assert.Equal(0x04, ble[3]);

        var usb = Ns2Protocol.BuildCommand(0x02, 0x04, [0x0B, 0x00], usb: true);
        Assert.Equal(0x02, usb[0]);
        Assert.Equal(0x91, usb[1]);
        Assert.Equal(0x00, usb[2]);
        Assert.Equal(0x04, usb[3]);
    }

    [Fact]
    public void BuildBleAudioChunks_Splits240ByteFrameIntoTwo123BytePackets()
    {
        var frame = new byte[Ns2Protocol.AudioOpusFrameBytes];
        for (var i = 0; i < frame.Length; i++) frame[i] = (byte)(i & 0xFF);

        var c1 = new byte[3 + Ns2Protocol.AudioBleChunkBytes];
        var c2 = new byte[3 + Ns2Protocol.AudioBleChunkBytes];
        Ns2Protocol.BuildBleAudioChunks(frame, c1, c2);

        Assert.Equal(123, c1.Length);
        Assert.Equal(123, c2.Length);
        Assert.True(frame.AsSpan(0, 120).SequenceEqual(c1.AsSpan(3, 120)));
        Assert.True(frame.AsSpan(120, 120).SequenceEqual(c2.AsSpan(3, 120)));
    }

    [Fact]
    public void BuildBleRumblePayload_ActiveDiffersFromIdle()
    {
        var off = Ns2Protocol.BuildBleRumblePayload(Ns2Protocol.PidPro2, 1, false);
        var on = Ns2Protocol.BuildBleRumblePayload(Ns2Protocol.PidPro2, 2, true);
        Assert.NotEmpty(off);
        Assert.NotEmpty(on);
        Assert.False(off.AsSpan().SequenceEqual(on));
    }

    [Fact]
    public void TryParseReadMemoryReply_ValidatesAddressAndLength()
    {
        var payload = new byte[8 + 4];
        payload[0] = 4;
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4, 4), Ns2Protocol.AddrStick1FactoryCal);
        payload[8] = 0xAA; payload[9] = 0xBB; payload[10] = 0xCC; payload[11] = 0xDD;

        Assert.True(Ns2Protocol.TryParseReadMemoryReply(payload, 4, Ns2Protocol.AddrStick1FactoryCal, out var data));
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD }, data.ToArray());

        Assert.False(Ns2Protocol.TryParseReadMemoryReply(payload, 4, Ns2Protocol.AddrStick2FactoryCal, out _));
    }
}

using System;
using BetterJoy.Controller.Switch2;
using Xunit;

namespace BetterJoy.Tests;

public sealed class BleOpusAudioTests
{
    [Fact]
    public void CeltEncoder_ProducesValid240Byte0xFcPacket()
    {
        var encoder = BleOpusAudioStreamer.CreateCeltEncoder();
        var pcm = new short[BleOpusAudioStreamer.PcmFrameShorts];
        for (var i = 0; i < Ns2Protocol.AudioFrameSamplesPerChannel; i++)
        {
            var sample = (short)(Math.Sin(2 * Math.PI * 440.0 * i / Ns2Protocol.AudioSampleRate) * 12000);
            pcm[i * 2] = sample;
            pcm[i * 2 + 1] = sample;
        }

        var packet = new byte[Ns2Protocol.AudioOpusFrameBytes];
        var len = encoder.Encode(pcm, Ns2Protocol.AudioFrameSamplesPerChannel, packet, packet.Length);

        Assert.Equal(Ns2Protocol.AudioOpusFrameBytes, len);
        Assert.Equal(0xFC, packet[0]);
    }

    [Fact]
    public void IdlePacket_HasExactTocHeader()
    {
        var idle = BleOpusAudioStreamer.CreateIdlePacket();
        Assert.Equal(Ns2Protocol.AudioOpusFrameBytes, idle.Length);
        Assert.Equal(0xFC, idle[0]);
        Assert.Equal(0xFF, idle[1]);
        Assert.Equal(0xFE, idle[2]);
    }

    [Fact]
    public void ShortRingBuffer_CapsLatencyAndPreservesStereoAlignment()
    {
        var ring = new BleOpusAudioStreamer.ShortRingBuffer(capacity: 20, maxBuffered: 8);
        for (short i = 1; i <= 10; i++)
        {
            ring.PushStereoSample(i, (short)-i);
        }

        Assert.Equal(8, ring.Count);
        Span<short> outBuf = stackalloc short[8];
        Assert.True(ring.TryPopExact(outBuf));
        Assert.Equal(7, outBuf[0]);
        Assert.Equal(-7, outBuf[1]);
        Assert.Equal(10, outBuf[6]);
        Assert.Equal(-10, outBuf[7]);
    }

    [Fact]
    public void HasSignal_DetectsSilenceVsAudio()
    {
        Assert.False(BleOpusAudioStreamer.HasSignal(new short[64]));
        var noisy = new short[64];
        noisy[32] = 1;
        Assert.True(BleOpusAudioStreamer.HasSignal(noisy));
    }
}

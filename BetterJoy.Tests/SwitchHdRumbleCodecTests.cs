using System;
using BetterJoy.Controller.Switch2;
using BetterJoy.Hardware.Data;
using Xunit;

namespace BetterJoy.Tests;

public sealed class SwitchHdRumbleCodecTests
{
    [Fact]
    public void NeutralFrame_EncodesAndDecodesAsSilent()
    {
        Span<byte> buf = stackalloc byte[8];
        SwitchHdRumbleCodec.EncodeSwitch1Stereo(SwitchHdRumbleStereo.Neutral, buf);
        Assert.True(buf.SequenceEqual(SwitchHdRumbleCodec.NeutralSwitch1Stereo));

        var decoded = SwitchHdRumbleCodec.DecodeSwitch1Stereo(buf);
        Assert.True(decoded.IsSilent);
    }

    [Theory]
    [InlineData(95f, 0.25f, 236f, 0.50f)]
    [InlineData(160f, 0.75f, 320f, 0.90f)]
    [InlineData(45f, 0.12f, 640f, 0.08f)]
    [InlineData(400f, 0.55f, 900f, 0.65f)]
    public void Switch1Channel_RoundTripsFrequencyAndAmplitude(float lf, float la, float hf, float ha)
    {
        var input = new SwitchHdRumbleFrame(lf, la, hf, ha);
        Span<byte> encoded = stackalloc byte[4];
        SwitchHdRumbleCodec.EncodeSwitch1Channel(in input, encoded);

        var decoded = SwitchHdRumbleCodec.DecodeSwitch1Channel(encoded);
        Assert.False(decoded.IsSilent);
        Assert.InRange(decoded.LowFreqHz, lf * 0.85f, lf * 1.15f);
        Assert.InRange(decoded.HighFreqHz, hf * 0.85f, hf * 1.15f);
        Assert.InRange(decoded.LowAmplitude, Math.Max(0f, la - 0.08f), Math.Min(1f, la + 0.08f));
        Assert.InRange(decoded.HighAmplitude, Math.Max(0f, ha - 0.08f), Math.Min(1f, ha + 0.08f));
    }

    [Fact]
    public void Switch1Amplitude_RoundTripsEvenAndOddEncodedValues()
    {
        for (byte enc = 1; enc <= 99; enc++)
        {
            var amp = SwitchHdRumbleCodec.DecodeSwitch1Amplitude(enc);
            var reEnc = SwitchHdRumbleCodec.EncodeSwitch1Amplitude(amp);
            Assert.InRange(Math.Abs(reEnc - enc), 0, 2);
        }
    }

    [Fact]
    public void Switch2MotorBlock_RoundTripsHdRumbleParameters()
    {
        var stereo = new SwitchHdRumbleStereo(
            new SwitchHdRumbleFrame(140f, 0.6f, 290f, 0.35f),
            new SwitchHdRumbleFrame(180f, 0.25f, 320f, 0.85f));

        var report = Ns2Protocol.BuildUsbPro2HdRumbleReport(7, in stereo);
        Assert.Equal(0x02, report[0]);

        var leftDecoded = SwitchHdRumbleCodec.DecodeSwitch2MotorBlock(report.AsSpan(1, 16));
        var rightDecoded = SwitchHdRumbleCodec.DecodeSwitch2MotorBlock(report.AsSpan(17, 16));

        Assert.InRange(leftDecoded.LowFreqHz, 136f, 144f);
        Assert.InRange(leftDecoded.HighFreqHz, 284f, 296f);
        Assert.InRange(leftDecoded.LowAmplitude, 0.56f, 0.64f);
        Assert.InRange(leftDecoded.HighAmplitude, 0.31f, 0.39f);

        Assert.InRange(rightDecoded.LowFreqHz, 175f, 185f);
        Assert.InRange(rightDecoded.HighFreqHz, 314f, 326f);
        Assert.InRange(rightDecoded.LowAmplitude, 0.21f, 0.29f);
        Assert.InRange(rightDecoded.HighAmplitude, 0.81f, 0.89f);

        var (lfDefault, _, hfDefault, _) = SwitchHdRumbleCodec.ToSwitch2Params(new SwitchHdRumbleFrame(160f, 0.5f, 320f, 0.5f));
        Assert.Equal((ushort)0x0E1, lfDefault);
        Assert.Equal((ushort)0x1E1, hfDefault);
    }

    [Fact]
    public void SynthesizeFromDualMotor_ModulatesFrequencyOnTransients()
    {
        var sustained = SwitchHdRumbleCodec.SynthesizeFromDualMotor(200, 120, 200, 120);
        var transient = SwitchHdRumbleCodec.SynthesizeFromDualMotor(200, 120, 0, 0);
        var silent = SwitchHdRumbleCodec.SynthesizeFromDualMotor(0, 0, 200, 120);

        Assert.True(silent.IsSilent);
        Assert.True(transient.Left.LowFreqHz > sustained.Left.LowFreqHz);
        Assert.True(transient.Right.HighFreqHz > sustained.Right.HighFreqHz);
        Assert.True(sustained.Left.LowAmplitude > sustained.Right.LowAmplitude);
    }
}

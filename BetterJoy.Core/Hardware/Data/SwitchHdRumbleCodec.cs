using System;

namespace BetterJoy.Hardware.Data;

/// <summary>
/// Represents a single Nintendo Linear Resonant Actuator (LRA) dual-band HD Rumble state
/// (low-frequency band + high-frequency band, in Hz and normalized 0..1 amplitude).
/// </summary>
public readonly record struct SwitchHdRumbleFrame(
    float LowFreqHz,
    float LowAmplitude,
    float HighFreqHz,
    float HighAmplitude)
{
    public static readonly SwitchHdRumbleFrame Neutral = new(160.0f, 0.0f, 320.0f, 0.0f);

    public bool IsSilent => LowAmplitude <= 0.001f && HighAmplitude <= 0.001f;
}

/// <summary>
/// Stereo (Left actuator + Right actuator) HD Rumble state.
/// </summary>
public readonly record struct SwitchHdRumbleStereo(
    SwitchHdRumbleFrame Left,
    SwitchHdRumbleFrame Right)
{
    public static readonly SwitchHdRumbleStereo Neutral = new(SwitchHdRumbleFrame.Neutral, SwitchHdRumbleFrame.Neutral);

    public bool IsSilent => Left.IsSilent && Right.IsSilent;
}

/// <summary>
/// Lossless/near-lossless encoder and decoder for Nintendo Switch 1 (4-byte per LRA / 8-byte stereo)
/// and Switch 2 (5-byte 40-bit per slot / 16-byte motor block) HD Rumble packets, plus dynamic
/// haptic envelope synthesis from DualSense / DualShock 4 dual-motor rumble commands.
/// </summary>
public static class SwitchHdRumbleCodec
{
    public const float MinLowFreqHz = 40.875885f;
    public const float MaxLowFreqHz = 626.286133f;
    public const float MinHighFreqHz = 81.75177f;
    public const float MaxHighFreqHz = 1252.572266f;

    public static ReadOnlySpan<byte> NeutralSwitch1Channel => [0x00, 0x01, 0x40, 0x40];
    public static ReadOnlySpan<byte> NeutralSwitch1Stereo => [0x00, 0x01, 0x40, 0x40, 0x00, 0x01, 0x40, 0x40];

    public static byte EncodeSwitch1Amplitude(float amp)
    {
        amp = Math.Clamp(amp, 0.0f, 1.0f);
        if (amp <= 0.0005f)
        {
            return 0;
        }

        return amp switch
        {
            < 0.01182818f => (byte)Math.Clamp(MathF.Round(10467f * amp * amp + 45.408f * amp), 1f, 100f),
            < 0.1124807f => (byte)Math.Clamp(MathF.Round(4f * MathF.Log2(amp) + 27.608f), 1f, 100f),
            < 0.2249712f => (byte)Math.Clamp(MathF.Round(16f * MathF.Log2(amp) + 65.435f), 1f, 100f),
            _ => (byte)Math.Clamp(MathF.Round(32f * MathF.Log2(amp) + 99.87f), 1f, 100f)
        };
    }

    public static float DecodeSwitch1Amplitude(byte encoded)
    {
        if (encoded == 0)
        {
            return 0.0f;
        }

        if (encoded >= 100)
        {
            return 1.0f;
        }

        float amp = encoded switch
        {
            <= 2 => (-45.408f + MathF.Sqrt(45.408f * 45.408f + 4f * 10467f * encoded)) / (2f * 10467f),
            <= 15 => MathF.Pow(2.0f, (encoded - 27.608f) / 4.0f),
            <= 31 => MathF.Pow(2.0f, (encoded - 65.435f) / 16.0f),
            _ => MathF.Pow(2.0f, (encoded - 99.87f) / 32.0f)
        };

        return Math.Clamp(amp, 0.0f, 1.0f);
    }

    public static void EncodeSwitch1Channel(in SwitchHdRumbleFrame frame, Span<byte> dest4)
    {
        if (dest4.Length < 4)
        {
            throw new ArgumentException("Switch 1 channel rumble buffer must be at least 4 bytes.", nameof(dest4));
        }

        if (frame.IsSilent)
        {
            NeutralSwitch1Channel.CopyTo(dest4);
            return;
        }

        var lowFreq = Math.Clamp(frame.LowFreqHz, MinLowFreqHz, MaxLowFreqHz);
        var highFreq = Math.Clamp(frame.HighFreqHz, MinHighFreqHz, MaxHighFreqHz);

        var encLf = (byte)Math.Clamp(MathF.Round(32f * MathF.Log2(lowFreq * 0.1f)) - 0x40, 1f, 0x7F);
        var encHf = (ushort)(Math.Clamp(MathF.Round(32f * MathF.Log2(highFreq * 0.1f)) - 0x60, 0f, 0x7F) * 4f);

        var encLowAmp = EncodeSwitch1Amplitude(frame.LowAmplitude);
        var encHighAmp = EncodeSwitch1Amplitude(frame.HighAmplitude);

        var ha = (byte)(encHighAmp * 2);
        var la = (ushort)(ushort.RotateRight(encLowAmp, 1) + 0x40);

        dest4[0] = (byte)(encHf & 0xFF);
        dest4[1] = (byte)(((encHf >> 8) & 0x01) | ha);
        dest4[2] = (byte)(((la >> 8) & 0x80) | (encLf & 0x7F));
        dest4[3] = (byte)(la & 0xFF);
    }

    public static SwitchHdRumbleFrame DecodeSwitch1Channel(ReadOnlySpan<byte> src4)
    {
        if (src4.Length < 4)
        {
            return SwitchHdRumbleFrame.Neutral;
        }

        if ((src4[0] == 0 && src4[1] == 0 && src4[2] == 0 && src4[3] == 0) ||
            (src4[0] == 0x00 && src4[1] == 0x01 && src4[2] == 0x40 && src4[3] == 0x40))
        {
            return SwitchHdRumbleFrame.Neutral;
        }

        var hfRaw = ((src4[1] & 0x01) << 8) | src4[0];
        var encHf = (hfRaw >> 2) + 0x60;
        var highFreqHz = Math.Clamp(10.0f * MathF.Pow(2.0f, encHf / 32.0f), MinHighFreqHz, MaxHighFreqHz);

        var encHighAmp = (byte)((src4[1] & 0xFE) >> 1);
        var highAmp = DecodeSwitch1Amplitude(encHighAmp);

        var lfRaw = src4[2] & 0x7F;
        var encLf = lfRaw + 0x40;
        var lowFreqHz = Math.Clamp(10.0f * MathF.Pow(2.0f, encLf / 32.0f), MinLowFreqHz, MaxLowFreqHz);

        byte encLowAmp = 0;
        if (src4[3] >= 0x40)
        {
            var baseAmp = (src4[3] - 0x40) << 1;
            var oddBit = (src4[2] >> 7) & 0x01;
            encLowAmp = (byte)Math.Clamp(baseAmp | oddBit, 0, 100);
        }
        var lowAmp = DecodeSwitch1Amplitude(encLowAmp);

        return new SwitchHdRumbleFrame(lowFreqHz, lowAmp, highFreqHz, highAmp);
    }

    public static void EncodeSwitch1Stereo(in SwitchHdRumbleStereo stereo, Span<byte> dest8)
    {
        EncodeSwitch1Channel(stereo.Left, dest8[..4]);
        EncodeSwitch1Channel(stereo.Right, dest8.Slice(4, 4));
    }

    public static SwitchHdRumbleStereo DecodeSwitch1Stereo(ReadOnlySpan<byte> src8)
    {
        if (src8.Length < 8)
        {
            return SwitchHdRumbleStereo.Neutral;
        }

        return new SwitchHdRumbleStereo(
            DecodeSwitch1Channel(src8[..4]),
            DecodeSwitch1Channel(src8.Slice(4, 4)));
    }

    /// <summary>
    /// Converts Hz + 0..1 amplitudes into Switch 2 HD Rumble 2 9-bit frequency and 10-bit amplitude fields
    /// (anchored to Switch 2's 0x0E1 = 160 Hz, 0x1E1 = 320 Hz, +256 steps/octave scale).
    /// </summary>
    public static (ushort LfFreq, ushort LfAmp, ushort HfFreq, ushort HfAmp) ToSwitch2Params(in SwitchHdRumbleFrame frame)
    {
        if (frame.IsSilent)
        {
            return (0x0E1, 0, 0x1E1, 0);
        }

        var lfHz = Math.Clamp(frame.LowFreqHz, MinLowFreqHz, MaxLowFreqHz);
        var hfHz = Math.Clamp(frame.HighFreqHz, MinHighFreqHz, MaxHighFreqHz);

        var lfFreq = (ushort)Math.Clamp(MathF.Round(225f + 256f * MathF.Log2(lfHz / 160.0f)), 0f, 511f);
        var hfFreq = (ushort)Math.Clamp(MathF.Round(225f + 256f * MathF.Log2(hfHz / 160.0f)), 0f, 511f);

        // 0..1023 10-bit amplitude; ~820 gives full crisp LRA drive without clipping.
        var lfAmp = (ushort)Math.Clamp(MathF.Round(MathF.Pow(Math.Clamp(frame.LowAmplitude, 0f, 1f), 0.85f) * 820f), 0f, 1023f);
        var hfAmp = (ushort)Math.Clamp(MathF.Round(MathF.Pow(Math.Clamp(frame.HighAmplitude, 0f, 1f), 0.85f) * 820f), 0f, 1023f);

        return (lfFreq, lfAmp, hfFreq, hfAmp);
    }

    public static SwitchHdRumbleFrame DecodeSwitch2MotorBlock(ReadOnlySpan<byte> block16)
    {
        if (block16.Length < 6)
        {
            return SwitchHdRumbleFrame.Neutral;
        }

        ulong value = 0;
        for (var i = 0; i < 5; i++)
        {
            value |= (ulong)block16[1 + i] << (8 * i);
        }

        var lfFreq = (ushort)(value & 0x1FFUL);
        var lfAmp = (ushort)((value >> 10) & 0x3FFUL);
        var hfFreq = (ushort)((value >> 20) & 0x1FFUL);
        var hfAmp = (ushort)((value >> 30) & 0x3FFUL);

        if (lfAmp == 0 && hfAmp == 0)
        {
            return SwitchHdRumbleFrame.Neutral;
        }

        var lfHz = Math.Clamp(160.0f * MathF.Pow(2.0f, (lfFreq - 225.0f) / 256.0f), MinLowFreqHz, MaxLowFreqHz);
        var hfHz = Math.Clamp(160.0f * MathF.Pow(2.0f, (hfFreq - 225.0f) / 256.0f), MinHighFreqHz, MaxHighFreqHz);
        var lowAmp = Math.Clamp(MathF.Pow(lfAmp / 820.0f, 1.0f / 0.85f), 0.0f, 1.0f);
        var highAmp = Math.Clamp(MathF.Pow(hfAmp / 820.0f, 1.0f / 0.85f), 0.0f, 1.0f);

        return new SwitchHdRumbleFrame(lfHz, lowAmp, hfHz, highAmp);
    }

    /// <summary>
    /// Synthesizes expressive stereo Switch LRA HD Rumble from DualSense / DualShock 4
    /// heavy (large) + light (small) motors using transient sharpness modulation.
    /// </summary>
    public static SwitchHdRumbleStereo SynthesizeFromDualMotor(
        byte largeMotor,
        byte smallMotor,
        byte prevLargeMotor,
        byte prevSmallMotor,
        float baseLowFreqHz = 160.0f,
        float baseHighFreqHz = 320.0f)
    {
        if (largeMotor == 0 && smallMotor == 0)
        {
            return SwitchHdRumbleStereo.Neutral;
        }

        var heavy = largeMotor / 255.0f;
        var light = smallMotor / 255.0f;

        var heavyDelta = Math.Max(0, largeMotor - prevLargeMotor) / 255.0f;
        var lightDelta = Math.Max(0, smallMotor - prevSmallMotor) / 255.0f;

        // Heavy sustained rumble drops slightly toward Switch LRA sub-resonance (~138 Hz) for weight,
        // while sharp impacts kick upward (~175 Hz) for punch.
        var lowHz = Math.Clamp(baseLowFreqHz - (heavy * 22.0f) + (heavyDelta * 36.0f), MinLowFreqHz, MaxLowFreqHz);
        // Light motor ticks shift upward on transients for crisp DualSense-like tactile clicks.
        var highHz = Math.Clamp((baseHighFreqHz - 35.0f) + (light * 25.0f) + (lightDelta * 55.0f), MinHighFreqHz, MaxHighFreqHz);

        // Left grip emphasizes heavy low-band; Right grip emphasizes crisp high-band while keeping full stereo body.
        var left = new SwitchHdRumbleFrame(
            LowFreqHz: lowHz,
            LowAmplitude: Math.Clamp(heavy * 1.0f + light * 0.15f, 0.0f, 1.0f),
            HighFreqHz: highHz,
            HighAmplitude: Math.Clamp(light * 0.70f + heavyDelta * 0.25f, 0.0f, 1.0f));

        var right = new SwitchHdRumbleFrame(
            LowFreqHz: lowHz,
            LowAmplitude: Math.Clamp(heavy * 0.78f, 0.0f, 1.0f),
            HighFreqHz: highHz,
            HighAmplitude: Math.Clamp(light * 1.0f + heavy * 0.15f, 0.0f, 1.0f));

        return new SwitchHdRumbleStereo(left, right);
    }
}

using System;
using System.Numerics;

namespace BetterJoy.Controller;

/// <summary>
/// Auto-bias-calibrated gyroscope filter for mouse and stick emulation.
/// Replaces Euler-angle differentiation (which drifts continuously when the
/// gravity vector is inverted or uncalibrated) with direct angular velocity
/// integration, continuous stillness bias tracking, a soft-knee deadzone,
/// and sub-pixel remainder accumulation.
/// </summary>
public sealed class GyroMouseFilter
{
    public const float DegToRad = MathF.PI / 180f;
    public const float DefaultDeadzoneDegPerSec = 0.75f;
    public const float StillnessGyroThresholdDegPerSec = 3.0f;
    public const float StillnessAccelDeltaG = 0.08f;
    public const int BiasLockSamples = 15;
    public const float MaxMovePerSample = 120f;

    private Vector3 _bias;
    private Vector3 _prevAccel;
    private bool _hasPrevAccel;
    private int _stillSamples;
    private float _accumX;
    private float _accumY;

    public Vector3 CurrentBias => _bias;
    public bool IsBiasLocked => _stillSamples >= BiasLockSamples;
    public float DeadzoneDegPerSec { get; set; } = DefaultDeadzoneDegPerSec;

    public void Reset()
    {
        _bias = Vector3.Zero;
        _prevAccel = Vector3.Zero;
        _hasPrevAccel = false;
        _stillSamples = 0;
        _accumX = 0f;
        _accumY = 0f;
    }

    public Vector3 UpdateAndGetCorrectedGyro(Vector3 gyroDegPerSec, Vector3 accelG)
    {
        if (!float.IsFinite(gyroDegPerSec.X) || !float.IsFinite(gyroDegPerSec.Y) || !float.IsFinite(gyroDegPerSec.Z))
        {
            return Vector3.Zero;
        }

        var hasAccel = float.IsFinite(accelG.X) && float.IsFinite(accelG.Y) && float.IsFinite(accelG.Z) &&
                       accelG.LengthSquared() > 0.01f;

        var accelStable = true;
        if (hasAccel)
        {
            if (_hasPrevAccel)
            {
                var ad = accelG - _prevAccel;
                accelStable = MathF.Abs(ad.X) < StillnessAccelDeltaG &&
                              MathF.Abs(ad.Y) < StillnessAccelDeltaG &&
                              MathF.Abs(ad.Z) < StillnessAccelDeltaG;
            }
            _prevAccel = accelG;
            _hasPrevAccel = true;
        }

        var diff = _stillSamples == 0 ? gyroDegPerSec : gyroDegPerSec - _bias;
        var gyroStill = MathF.Abs(diff.X) < StillnessGyroThresholdDegPerSec &&
                        MathF.Abs(diff.Y) < StillnessGyroThresholdDegPerSec &&
                        MathF.Abs(diff.Z) < StillnessGyroThresholdDegPerSec;

        if (gyroStill && accelStable)
        {
            if (_stillSamples == 0)
            {
                _bias = gyroDegPerSec;
                _stillSamples = 1;
            }
            else if (_stillSamples < BiasLockSamples)
            {
                const float alpha = 0.25f;
                _bias = Vector3.Lerp(_bias, gyroDegPerSec, alpha);
                _stillSamples++;
            }
            else
            {
                const float alpha = 0.04f;
                _bias = Vector3.Lerp(_bias, gyroDegPerSec, alpha);
            }
        }

        var corrected = gyroDegPerSec - _bias;
        var dz = MathF.Max(0f, DeadzoneDegPerSec);
        return new Vector3(
            ApplySoftKnee(corrected.X, dz),
            ApplySoftKnee(corrected.Y, dz),
            ApplySoftKnee(corrected.Z, dz));
    }

    public (int Dx, int Dy) Process(Vector3 gyroDegPerSec, Vector3 accelG, float dtSeconds, float sensX, float sensY)
    {
        if (!float.IsFinite(dtSeconds) || dtSeconds <= 0f)
        {
            return (0, 0);
        }

        var dt = Math.Clamp(dtSeconds, 0.001f, 0.1f);
        var corrected = UpdateAndGetCorrectedGyro(gyroDegPerSec, accelG);

        // Before initial bias lock completes, suppress tiny resting output to avoid
        // a brief upward kick when the controller is first placed on a desk.
        if (!IsBiasLocked &&
            MathF.Abs(gyroDegPerSec.X) < StillnessGyroThresholdDegPerSec &&
            MathF.Abs(gyroDegPerSec.Y) < StillnessGyroThresholdDegPerSec &&
            MathF.Abs(gyroDegPerSec.Z) < StillnessGyroThresholdDegPerSec)
        {
            return (0, 0);
        }

        var rawDx = sensX * (corrected.Z * DegToRad * dt);
        var rawDy = -sensY * (corrected.Y * DegToRad * dt);
        if (!float.IsFinite(rawDx) || !float.IsFinite(rawDy))
        {
            return (0, 0);
        }

        _accumX += Math.Clamp(rawDx, -MaxMovePerSample, MaxMovePerSample);
        _accumY += Math.Clamp(rawDy, -MaxMovePerSample, MaxMovePerSample);

        var moveX = (int)_accumX;
        var moveY = (int)_accumY;
        _accumX -= moveX;
        _accumY -= moveY;
        return (moveX, moveY);
    }

    private static float ApplySoftKnee(float value, float deadzone)
    {
        var abs = MathF.Abs(value);
        if (abs <= deadzone)
        {
            return 0f;
        }
        return MathF.CopySign(abs - deadzone, value);
    }
}

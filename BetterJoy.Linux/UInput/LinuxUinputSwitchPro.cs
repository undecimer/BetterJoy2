using System;
using BetterJoy.Controller.Mapping;
using BetterJoy.Hardware.Data;
using static BetterJoy.Linux.UInput.LinuxUinputNative;

namespace BetterJoy.Linux.UInput;

/// <summary>
/// /dev/uinput fallback Nintendo Switch Pro Controller (057e:2009) used only when /dev/uhid is unavailable.
/// Provides native Nintendo face button mapping, sticks, D-pad, and basic FF_RUMBLE (no kernel HID IMU/HD Rumble).
/// </summary>
public sealed class LinuxUinputSwitchPro : LinuxUinputGamepadBase, IOutputControllerSwitchPro
{
    public const ushort DefaultVendorId = 0x057E;
    public const ushort DefaultProductId = 0x2009;
    public const ushort DefaultVersion = 0x0001;

    private event Action<SwitchProFeedbackEventArgs>? SwitchProFeedback;

    event Action<SwitchProFeedbackEventArgs>? IOutputControllerSwitchPro.FeedbackReceived
    {
        add => SwitchProFeedback += value;
        remove => SwitchProFeedback -= value;
    }

    public LinuxUinputSwitchPro(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null)
        : base(
            "Pro Controller",
            vendorId ?? DefaultVendorId,
            productId ?? DefaultProductId,
            DefaultVersion,
            BUS_BLUETOOTH,
            mac)
    {
        base.FeedbackReceived += e =>
        {
            var stereo = SwitchHdRumbleCodec.SynthesizeFromDualMotor(e.LargeMotor, e.SmallMotor, 0, 0);
            SwitchProFeedback?.Invoke(new SwitchProFeedbackEventArgs(stereo));
        };
    }

    protected override void ConfigureCapabilities(int fd)
    {
        _ = IoctlInt(fd, UI_SET_EVBIT, EV_KEY);
        _ = IoctlInt(fd, UI_SET_EVBIT, EV_ABS);
        _ = IoctlInt(fd, UI_SET_EVBIT, EV_FF);

        ushort[] buttons =
        [
            BTN_SOUTH, BTN_EAST, BTN_NORTH, BTN_WEST,
            BTN_TL, BTN_TR, BTN_TL2, BTN_TR2,
            BTN_SELECT, BTN_START, BTN_MODE,
            BTN_THUMBL, BTN_THUMBR
        ];

        foreach (var btn in buttons)
        {
            _ = IoctlInt(fd, UI_SET_KEYBIT, btn);
        }

        SetupAbs(fd, ABS_X, -32768, 32767);
        SetupAbs(fd, ABS_Y, -32768, 32767);
        SetupAbs(fd, ABS_RX, -32768, 32767);
        SetupAbs(fd, ABS_RY, -32768, 32767);
        SetupAbs(fd, ABS_HAT0X, -1, 1);
        SetupAbs(fd, ABS_HAT0Y, -1, 1);

        _ = IoctlInt(fd, UI_SET_FFBIT, FF_RUMBLE);
        _ = IoctlInt(fd, UI_SET_FFBIT, FF_PERIODIC);
        _ = IoctlInt(fd, UI_SET_FFBIT, FF_GAIN);
    }

    public bool UpdateInput(OutputControllerSwitchProInputState newState)
    {
        if (!IsConnected())
        {
            return false;
        }

        static short ToAxis(ushort raw, bool invertY)
        {
            var norm = Math.Clamp((raw - 2048f) / 1528f, -1f, 1f);
            if (invertY) norm = -norm;
            return (short)Math.Clamp(MathF.Round(norm * 32767f), -32768f, 32767f);
        }

        var dpadX = (newState.DpadRight ? 1 : 0) - (newState.DpadLeft ? 1 : 0);
        var dpadY = (newState.DpadDown ? 1 : 0) - (newState.DpadUp ? 1 : 0);

        return EmitBatch(events =>
        {
            // Native Nintendo positions for Linux evdev/SDL (SOUTH=B, EAST=A, WEST=Y, NORTH=X)
            EmitKeyIfChanged(events, BTN_SOUTH, newState.B);
            EmitKeyIfChanged(events, BTN_EAST, newState.A);
            EmitKeyIfChanged(events, BTN_NORTH, newState.X);
            EmitKeyIfChanged(events, BTN_WEST, newState.Y);
            EmitKeyIfChanged(events, BTN_TL, newState.L);
            EmitKeyIfChanged(events, BTN_TR, newState.R);
            EmitKeyIfChanged(events, BTN_TL2, newState.ZL);
            EmitKeyIfChanged(events, BTN_TR2, newState.ZR);
            EmitKeyIfChanged(events, BTN_SELECT, newState.Minus);
            EmitKeyIfChanged(events, BTN_START, newState.Plus);
            EmitKeyIfChanged(events, BTN_MODE, newState.Home);
            EmitKeyIfChanged(events, BTN_THUMBL, newState.StickLeft);
            EmitKeyIfChanged(events, BTN_THUMBR, newState.StickRight);

            EmitAbsIfChanged(events, ABS_X, ToAxis(newState.LeftX, invertY: false));
            EmitAbsIfChanged(events, ABS_Y, ToAxis(newState.LeftY, invertY: true));
            EmitAbsIfChanged(events, ABS_RX, ToAxis(newState.RightX, invertY: false));
            EmitAbsIfChanged(events, ABS_RY, ToAxis(newState.RightY, invertY: true));
            EmitAbsIfChanged(events, ABS_HAT0X, dpadX);
            EmitAbsIfChanged(events, ABS_HAT0Y, dpadY);
        });
    }
}

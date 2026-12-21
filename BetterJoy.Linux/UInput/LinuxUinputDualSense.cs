using BetterJoy.Controller.Mapping;
using static BetterJoy.Linux.UInput.LinuxUinputNative;

namespace BetterJoy.Linux.UInput;

/// <summary>
/// /dev/uinput fallback DualSense controller (054c:0ce6) used only when /dev/uhid is unavailable.
/// Provides full buttons, sticks, triggers, and basic FF_RUMBLE (no kernel HID IMU/touchpad).
/// </summary>
public sealed class LinuxUinputDualSense : LinuxUinputGamepadBase, IOutputControllerDualSense
{
    public const ushort DefaultVendorId = 0x054C;
    public const ushort DefaultProductId = 0x0CE6;
    public const ushort DefaultVersion = 0x8111;

    public LinuxUinputDualSense(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null)
        : base(
            "Sony Interactive Entertainment DualSense Wireless Controller",
            vendorId ?? DefaultVendorId,
            productId ?? DefaultProductId,
            DefaultVersion,
            BUS_USB,
            mac)
    {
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

        SetupAbs(fd, ABS_X, 0, 255);
        SetupAbs(fd, ABS_Y, 0, 255);
        SetupAbs(fd, ABS_Z, 0, 255);
        SetupAbs(fd, ABS_RX, 0, 255);
        SetupAbs(fd, ABS_RY, 0, 255);
        SetupAbs(fd, ABS_RZ, 0, 255);
        SetupAbs(fd, ABS_HAT0X, -1, 1);
        SetupAbs(fd, ABS_HAT0Y, -1, 1);

        _ = IoctlInt(fd, UI_SET_FFBIT, FF_RUMBLE);
        _ = IoctlInt(fd, UI_SET_FFBIT, FF_PERIODIC);
        _ = IoctlInt(fd, UI_SET_FFBIT, FF_GAIN);
    }

    public bool UpdateInput(OutputControllerDualSenseInputState newState)
    {
        if (!IsConnected())
        {
            return false;
        }

        var (dpadX, dpadY) = newState.DPad switch
        {
            DpadDirection.North => (0, -1),
            DpadDirection.Northeast => (1, -1),
            DpadDirection.East => (1, 0),
            DpadDirection.Southeast => (1, 1),
            DpadDirection.South => (0, 1),
            DpadDirection.Southwest => (-1, 1),
            DpadDirection.West => (-1, 0),
            DpadDirection.Northwest => (-1, -1),
            _ => (0, 0)
        };

        return EmitBatch(events =>
        {
            EmitKeyIfChanged(events, BTN_SOUTH, newState.Cross);
            EmitKeyIfChanged(events, BTN_EAST, newState.Circle);
            EmitKeyIfChanged(events, BTN_NORTH, newState.Triangle);
            EmitKeyIfChanged(events, BTN_WEST, newState.Square);
            EmitKeyIfChanged(events, BTN_TL, newState.ShoulderLeft);
            EmitKeyIfChanged(events, BTN_TR, newState.ShoulderRight);
            EmitKeyIfChanged(events, BTN_TL2, newState.TriggerLeft);
            EmitKeyIfChanged(events, BTN_TR2, newState.TriggerRight);
            EmitKeyIfChanged(events, BTN_SELECT, newState.Create);
            EmitKeyIfChanged(events, BTN_START, newState.Options);
            EmitKeyIfChanged(events, BTN_MODE, newState.Ps);
            EmitKeyIfChanged(events, BTN_THUMBL, newState.ThumbLeft);
            EmitKeyIfChanged(events, BTN_THUMBR, newState.ThumbRight);

            EmitAbsIfChanged(events, ABS_X, newState.ThumbLeftX);
            EmitAbsIfChanged(events, ABS_Y, newState.ThumbLeftY);
            EmitAbsIfChanged(events, ABS_RX, newState.ThumbRightX);
            EmitAbsIfChanged(events, ABS_RY, newState.ThumbRightY);
            EmitAbsIfChanged(events, ABS_Z, newState.TriggerLeftValue);
            EmitAbsIfChanged(events, ABS_RZ, newState.TriggerRightValue);
            EmitAbsIfChanged(events, ABS_HAT0X, dpadX);
            EmitAbsIfChanged(events, ABS_HAT0Y, dpadY);
        });
    }
}

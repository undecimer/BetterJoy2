using BetterJoy.Controller.Mapping;
using static BetterJoy.Linux.UInput.LinuxUinputNative;

namespace BetterJoy.Linux.UInput;

/// <summary>
/// Virtual DualShock 4 controller exposed via /dev/uinput with Sony DS4 v2 VID/PID and FF_RUMBLE.
/// </summary>
public sealed class LinuxUinputDualShock4 : LinuxUinputGamepadBase, IOutputControllerDualShock4
{
    public const ushort DefaultVendorId = 0x054C;
    public const ushort DefaultProductId = 0x09CC;
    public const ushort DefaultVersion = 0x8111;

    private OutputControllerDualShock4InputState _currentState;

    public LinuxUinputDualShock4(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null)
        : base(
            name ?? "Sony Interactive Entertainment Wireless Controller",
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

    public bool UpdateInput(OutputControllerDualShock4InputState newState)
    {
        if (!IsConnected() || _currentState.IsEqual(newState))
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

        var sent = EmitBatch(events =>
        {
            EmitKeyIfChanged(events, BTN_SOUTH, newState.Cross);
            EmitKeyIfChanged(events, BTN_EAST, newState.Circle);
            EmitKeyIfChanged(events, BTN_NORTH, newState.Triangle);
            EmitKeyIfChanged(events, BTN_WEST, newState.Square);

            EmitKeyIfChanged(events, BTN_TL, newState.ShoulderLeft);
            EmitKeyIfChanged(events, BTN_TR, newState.ShoulderRight);
            EmitKeyIfChanged(events, BTN_TL2, newState.TriggerLeft);
            EmitKeyIfChanged(events, BTN_TR2, newState.TriggerRight);
            EmitKeyIfChanged(events, BTN_SELECT, newState.Share);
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

        if (sent)
        {
            _currentState = newState;
        }

        return sent;
    }
}

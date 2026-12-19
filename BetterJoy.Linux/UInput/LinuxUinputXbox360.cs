using BetterJoy.Controller.Mapping;
using static BetterJoy.Linux.UInput.LinuxUinputNative;

namespace BetterJoy.Linux.UInput;

/// <summary>
/// Virtual Xbox 360 controller exposed via /dev/uinput with standard Linux xpad VID/PID and FF_RUMBLE.
/// </summary>
public sealed class LinuxUinputXbox360 : LinuxUinputGamepadBase, IOutputControllerXbox360
{
    public const ushort DefaultVendorId = 0x045E;
    public const ushort DefaultProductId = 0x028E;
    public const ushort DefaultVersion = 0x0110;

    private OutputControllerXbox360InputState _currentState;

    public LinuxUinputXbox360(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null)
        : base(
            name ?? "Microsoft X-Box 360 pad",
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
            BTN_TL, BTN_TR, BTN_SELECT, BTN_START, BTN_MODE,
            BTN_THUMBL, BTN_THUMBR
        ];

        foreach (var btn in buttons)
        {
            _ = IoctlInt(fd, UI_SET_KEYBIT, btn);
        }

        SetupAbs(fd, ABS_X, -32768, 32767, fuzz: 16, flat: 128);
        SetupAbs(fd, ABS_Y, -32768, 32767, fuzz: 16, flat: 128);
        SetupAbs(fd, ABS_Z, 0, 255);
        SetupAbs(fd, ABS_RX, -32768, 32767, fuzz: 16, flat: 128);
        SetupAbs(fd, ABS_RY, -32768, 32767, fuzz: 16, flat: 128);
        SetupAbs(fd, ABS_RZ, 0, 255);
        SetupAbs(fd, ABS_HAT0X, -1, 1);
        SetupAbs(fd, ABS_HAT0Y, -1, 1);

        _ = IoctlInt(fd, UI_SET_FFBIT, FF_RUMBLE);
        _ = IoctlInt(fd, UI_SET_FFBIT, FF_PERIODIC);
        _ = IoctlInt(fd, UI_SET_FFBIT, FF_CONSTANT);
        _ = IoctlInt(fd, UI_SET_FFBIT, FF_GAIN);
    }

    public bool UpdateInput(OutputControllerXbox360InputState newState)
    {
        if (!IsConnected() || _currentState.IsEqual(newState))
        {
            return false;
        }

        var dpadX = (newState.DpadRight ? 1 : 0) - (newState.DpadLeft ? 1 : 0);
        var dpadY = (newState.DpadDown ? 1 : 0) - (newState.DpadUp ? 1 : 0);

        var sent = EmitBatch(events =>
        {
            EmitKeyIfChanged(events, BTN_SOUTH, newState.A);
            EmitKeyIfChanged(events, BTN_EAST, newState.B);
            // Linux xpad maps BTN_NORTH = Y, BTN_WEST = X
            EmitKeyIfChanged(events, BTN_NORTH, newState.Y);
            EmitKeyIfChanged(events, BTN_WEST, newState.X);

            EmitKeyIfChanged(events, BTN_TL, newState.ShoulderLeft);
            EmitKeyIfChanged(events, BTN_TR, newState.ShoulderRight);
            EmitKeyIfChanged(events, BTN_SELECT, newState.Back);
            EmitKeyIfChanged(events, BTN_START, newState.Start);
            EmitKeyIfChanged(events, BTN_MODE, newState.Guide);
            EmitKeyIfChanged(events, BTN_THUMBL, newState.ThumbStickLeft);
            EmitKeyIfChanged(events, BTN_THUMBR, newState.ThumbStickRight);

            EmitAbsIfChanged(events, ABS_X, newState.AxisLeftX);
            EmitAbsIfChanged(events, ABS_Y, InvertLinuxYAxis(newState.AxisLeftY));
            EmitAbsIfChanged(events, ABS_RX, newState.AxisRightX);
            EmitAbsIfChanged(events, ABS_RY, InvertLinuxYAxis(newState.AxisRightY));
            EmitAbsIfChanged(events, ABS_Z, newState.TriggerLeft);
            EmitAbsIfChanged(events, ABS_RZ, newState.TriggerRight);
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

using System;
using BetterJoy.Hardware.Data;

namespace BetterJoy.Controller.Mapping;

public enum ControllerOutputMode
{
    Xbox360 = 0,
    DualShock4 = 1,
    DualSense = 2,
    SwitchPro = 3,
    None = 4
}

public static class ControllerOutputModeExtensions
{
    public static string ToConfigString(this ControllerOutputMode mode) => mode switch
    {
        ControllerOutputMode.Xbox360 => "xbox360",
        ControllerOutputMode.DualShock4 => "ds4",
        ControllerOutputMode.DualSense => "dualsense",
        ControllerOutputMode.SwitchPro => "switchpro",
        ControllerOutputMode.None => "none",
        _ => "xbox360"
    };

    public static string ToDisplayName(this ControllerOutputMode mode) => mode switch
    {
        ControllerOutputMode.Xbox360 => "Xbox 360 (XInput)",
        ControllerOutputMode.DualShock4 => "DualShock 4 (Gyro + Rumble)",
        ControllerOutputMode.DualSense => "DualSense (PS5 Gyro + Haptics)",
        ControllerOutputMode.SwitchPro => "Switch Pro (Native Glyphs + Gyro + HD Rumble)",
        ControllerOutputMode.None => "None (DSU / Gyro-Mouse Only)",
        _ => "Xbox 360 (XInput)"
    };

    public static bool TryParse(string? raw, out ControllerOutputMode mode)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            mode = ControllerOutputMode.Xbox360;
            return false;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "xbox360":
            case "xbox":
            case "xinput":
                mode = ControllerOutputMode.Xbox360;
                return true;
            case "ds4":
            case "dualshock4":
            case "ps4":
                mode = ControllerOutputMode.DualShock4;
                return true;
            case "dualsense":
            case "ds5":
            case "ps5":
                mode = ControllerOutputMode.DualSense;
                return true;
            case "switchpro":
            case "switch":
            case "nintendo":
            case "pro":
                mode = ControllerOutputMode.SwitchPro;
                return true;
            case "none":
            case "off":
            case "dsu":
                mode = ControllerOutputMode.None;
                return true;
            default:
                mode = ControllerOutputMode.Xbox360;
                return false;
        }
    }
}

public enum DpadDirection
{
    None,
    Northwest,
    West,
    Southwest,
    South,
    Southeast,
    East,
    Northeast,
    North
}

public readonly record struct RumbleFeedbackEventArgs(byte LargeMotor, byte SmallMotor, byte LedNumber = 0);

public readonly record struct SwitchProFeedbackEventArgs(
    SwitchHdRumbleStereo Rumble,
    byte? PlayerLedMask = null,
    bool? HomeLedOn = null);

public struct OutputControllerXbox360InputState
{
    // buttons
    public bool ThumbStickLeft;
    public bool ThumbStickRight;

    public bool Y;
    public bool X;
    public bool B;
    public bool A;

    public bool Start;
    public bool Back;

    public bool Guide;

    public bool ShoulderLeft;
    public bool ShoulderRight;

    // dpad
    public bool DpadUp;
    public bool DpadRight;
    public bool DpadDown;
    public bool DpadLeft;

    // axis
    public short AxisLeftX;
    public short AxisLeftY;

    public short AxisRightX;
    public short AxisRightY;

    // triggers
    public byte TriggerLeft;
    public byte TriggerRight;

    public readonly bool IsEqual(OutputControllerXbox360InputState other)
    {
        var buttons = ThumbStickLeft == other.ThumbStickLeft
                      && ThumbStickRight == other.ThumbStickRight
                      && Y == other.Y
                      && X == other.X
                      && B == other.B
                      && A == other.A
                      && Start == other.Start
                      && Back == other.Back
                      && Guide == other.Guide
                      && ShoulderLeft == other.ShoulderLeft
                      && ShoulderRight == other.ShoulderRight;

        var dpad = DpadUp == other.DpadUp
                   && DpadRight == other.DpadRight
                   && DpadDown == other.DpadDown
                   && DpadLeft == other.DpadLeft;

        var axis = AxisLeftX == other.AxisLeftX
                   && AxisLeftY == other.AxisLeftY
                   && AxisRightX == other.AxisRightX
                   && AxisRightY == other.AxisRightY;

        var triggers = TriggerLeft == other.TriggerLeft
                       && TriggerRight == other.TriggerRight;

        return buttons && dpad && axis && triggers;
    }
}

public struct OutputControllerDualShock4InputState
{
    public bool Triangle;
    public bool Circle;
    public bool Cross;
    public bool Square;

    public bool TriggerLeft;
    public bool TriggerRight;

    public bool ShoulderLeft;
    public bool ShoulderRight;

    public bool Options;
    public bool Share;
    public bool Ps;
    public bool Touchpad;

    public bool ThumbLeft;
    public bool ThumbRight;

    public DpadDirection DPad;

    public byte ThumbLeftX;
    public byte ThumbLeftY;
    public byte ThumbRightX;
    public byte ThumbRightY;

    public byte TriggerLeftValue;
    public byte TriggerRightValue;

    public short GyroX;
    public short GyroY;
    public short GyroZ;

    public short AccelX;
    public short AccelY;
    public short AccelZ;

    public ushort Timestamp;
    public bool HasMotion;

    public readonly bool IsEqual(OutputControllerDualShock4InputState other)
    {
        if (HasMotion || other.HasMotion)
        {
            return false;
        }

        var buttons = Triangle == other.Triangle
                      && Circle == other.Circle
                      && Cross == other.Cross
                      && Square == other.Square
                      && TriggerLeft == other.TriggerLeft
                      && TriggerRight == other.TriggerRight
                      && ShoulderLeft == other.ShoulderLeft
                      && ShoulderRight == other.ShoulderRight
                      && Options == other.Options
                      && Share == other.Share
                      && Ps == other.Ps
                      && Touchpad == other.Touchpad
                      && ThumbLeft == other.ThumbLeft
                      && ThumbRight == other.ThumbRight
                      && DPad == other.DPad;

        var axis = ThumbLeftX == other.ThumbLeftX
                   && ThumbLeftY == other.ThumbLeftY
                   && ThumbRightX == other.ThumbRightX
                   && ThumbRightY == other.ThumbRightY;

        var triggers = TriggerLeftValue == other.TriggerLeftValue
                       && TriggerRightValue == other.TriggerRightValue;

        return buttons && axis && triggers;
    }
}

public struct OutputControllerDualSenseInputState
{
    public bool Triangle;
    public bool Circle;
    public bool Cross;
    public bool Square;

    public bool TriggerLeft;
    public bool TriggerRight;

    public bool ShoulderLeft;
    public bool ShoulderRight;

    public bool Options;
    public bool Create;
    public bool Ps;
    public bool Touchpad;
    public bool MicMute;

    public bool ThumbLeft;
    public bool ThumbRight;

    public DpadDirection DPad;

    public byte ThumbLeftX;
    public byte ThumbLeftY;
    public byte ThumbRightX;
    public byte ThumbRightY;

    public byte TriggerLeftValue;
    public byte TriggerRightValue;

    public short GyroX;
    public short GyroY;
    public short GyroZ;

    public short AccelX;
    public short AccelY;
    public short AccelZ;

    public uint TimestampMicroseconds;
    public byte BatteryPercent;
    public bool Charging;
    public bool HasMotion;
}

public struct OutputControllerSwitchProInputState
{
    // Native Nintendo face button semantics (A = East, B = South, X = North, Y = West)
    public bool A;
    public bool B;
    public bool X;
    public bool Y;

    public bool DpadUp;
    public bool DpadDown;
    public bool DpadLeft;
    public bool DpadRight;

    public bool L;
    public bool R;
    public bool ZL;
    public bool ZR;

    public bool Minus;
    public bool Plus;
    public bool Capture;
    public bool Home;
    public bool Chat;
    public bool GL;
    public bool GR;

    public bool StickLeft;
    public bool StickRight;

    // 12-bit unsigned axes (0..4095, neutral 2048; +X right, +Y up per Switch Pro 0x30 spec)
    public ushort LeftX;
    public ushort LeftY;
    public ushort RightX;
    public ushort RightY;

    // Switch Pro 0x30 raw IMU units (+X forward, +Y right/left per Switch Pro LSM6DS3: 4096 LSB/g, ~16.386 LSB/(deg/s))
    public short AccelX;
    public short AccelY;
    public short AccelZ;

    public short GyroX;
    public short GyroY;
    public short GyroZ;

    public byte BatteryNibble; // 0..8 (even = discharging, odd = charging in Switch 0x30 high nibble)
    public bool Charging;
    public bool IsUsb;
    public bool HasMotion;
}

public interface IOutputControllerXbox360
{
    event Action<RumbleFeedbackEventArgs>? FeedbackReceived;

    bool IsConnected();
    void Connect();
    void Disconnect();
    bool UpdateInput(OutputControllerXbox360InputState newState);
}

public interface IOutputControllerDualShock4
{
    event Action<RumbleFeedbackEventArgs>? FeedbackReceived;

    bool IsConnected();
    void Connect();
    void Disconnect();
    bool UpdateInput(OutputControllerDualShock4InputState newState);
}

public interface IOutputControllerDualSense
{
    event Action<RumbleFeedbackEventArgs>? FeedbackReceived;

    bool IsConnected();
    void Connect();
    void Disconnect();
    bool UpdateInput(OutputControllerDualSenseInputState newState);
}

public interface IOutputControllerSwitchPro
{
    event Action<SwitchProFeedbackEventArgs>? FeedbackReceived;

    bool IsConnected();
    void Connect();
    void Disconnect();
    bool UpdateInput(OutputControllerSwitchProInputState newState);
}

public interface IVirtualGamepadFactory
{
    IOutputControllerXbox360 CreateXbox360(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null);
    IOutputControllerDualShock4 CreateDualShock4(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null);
    IOutputControllerDualSense CreateDualSense(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null)
        => new NullOutputControllerDualSense();
    IOutputControllerSwitchPro CreateSwitchPro(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null)
        => new NullOutputControllerSwitchPro();
}

public sealed class NullOutputControllerXbox360 : IOutputControllerXbox360
{
    public event Action<RumbleFeedbackEventArgs>? FeedbackReceived { add { } remove { } }
    public bool IsConnected() => false;
    public void Connect() { }
    public void Disconnect() { }
    public bool UpdateInput(OutputControllerXbox360InputState newState) => false;
}

public sealed class NullOutputControllerDualShock4 : IOutputControllerDualShock4
{
    public event Action<RumbleFeedbackEventArgs>? FeedbackReceived { add { } remove { } }
    public bool IsConnected() => false;
    public void Connect() { }
    public void Disconnect() { }
    public bool UpdateInput(OutputControllerDualShock4InputState newState) => false;
}

public sealed class NullOutputControllerDualSense : IOutputControllerDualSense
{
    public event Action<RumbleFeedbackEventArgs>? FeedbackReceived { add { } remove { } }
    public bool IsConnected() => false;
    public void Connect() { }
    public void Disconnect() { }
    public bool UpdateInput(OutputControllerDualSenseInputState newState) => false;
}

public sealed class NullOutputControllerSwitchPro : IOutputControllerSwitchPro
{
    public event Action<SwitchProFeedbackEventArgs>? FeedbackReceived { add { } remove { } }
    public bool IsConnected() => false;
    public void Connect() { }
    public void Disconnect() { }
    public bool UpdateInput(OutputControllerSwitchProInputState newState) => false;
}

public sealed class NullVirtualGamepadFactory : IVirtualGamepadFactory
{
    public static readonly NullVirtualGamepadFactory Instance = new();
    public IOutputControllerXbox360 CreateXbox360(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null) => new NullOutputControllerXbox360();
    public IOutputControllerDualShock4 CreateDualShock4(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null) => new NullOutputControllerDualShock4();
    public IOutputControllerDualSense CreateDualSense(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null) => new NullOutputControllerDualSense();
    public IOutputControllerSwitchPro CreateSwitchPro(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null) => new NullOutputControllerSwitchPro();
}

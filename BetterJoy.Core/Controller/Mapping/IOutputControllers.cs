using System;

namespace BetterJoy.Controller.Mapping;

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

public interface IVirtualGamepadFactory
{
    IOutputControllerXbox360 CreateXbox360(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null);
    IOutputControllerDualShock4 CreateDualShock4(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null);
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

public sealed class NullVirtualGamepadFactory : IVirtualGamepadFactory
{
    public static readonly NullVirtualGamepadFactory Instance = new();
    public IOutputControllerXbox360 CreateXbox360(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null) => new NullOutputControllerXbox360();
    public IOutputControllerDualShock4 CreateDualShock4(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null) => new NullOutputControllerDualShock4();
}

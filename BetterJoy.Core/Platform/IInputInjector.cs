namespace BetterJoy.Platform;

public enum MouseButton
{
    Left = 0,
    Right = 1,
    Middle = 2,
    X1 = 3,
    X2 = 4
}

/// <summary>
/// Cross-platform synthetic mouse/keyboard injector.
/// Implemented via WindowsInput on Windows and /dev/uinput on Linux (Wayland &amp; X11).
/// </summary>
public interface IInputInjector
{
    void MoveMouseBy(int dx, int dy);
    void MoveMouseToCenterOfPrimaryScreen();
    void MouseButtonDown(MouseButton button);
    void MouseButtonUp(MouseButton button);
    void MouseButtonClick(MouseButton button);

    void KeyDown(int keyCode);
    void KeyUp(int keyCode);
    void KeyClick(int keyCode);
}

public sealed class NullInputInjector : IInputInjector
{
    public static readonly NullInputInjector Instance = new();

    public void MoveMouseBy(int dx, int dy) { }
    public void MoveMouseToCenterOfPrimaryScreen() { }
    public void MouseButtonDown(MouseButton button) { }
    public void MouseButtonUp(MouseButton button) { }
    public void MouseButtonClick(MouseButton button) { }
    public void KeyDown(int keyCode) { }
    public void KeyUp(int keyCode) { }
    public void KeyClick(int keyCode) { }
}

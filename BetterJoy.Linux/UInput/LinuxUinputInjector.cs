using System;
using System.Runtime.InteropServices;
using BetterJoy.Logging;
using BetterJoy.Platform;
using static BetterJoy.Linux.UInput.LinuxUinputNative;

namespace BetterJoy.Linux.UInput;

/// <summary>
/// Persistent /dev/uinput virtual mouse + keyboard injector so Joy-Con 2 optical desk mouse,
/// gyro-to-mouse, and button remappings work natively on Wayland, X11, and Gamescope.
/// </summary>
public sealed class LinuxUinputInjector : IInputInjector, IDisposable
{
    private readonly ILogger? _logger;
    private readonly object _lock = new();
    private readonly MouseMotionPacer _pacer;
    private int _fd = -1;
    private bool _initAttempted;
    private bool _disposed;

    public LinuxUinputInjector(ILogger? logger = null)
    {
        _logger = logger;
        _pacer = new MouseMotionPacer(EmitRelativeMouseImmediate);
    }

    private bool EnsureCreated()
    {
        lock (_lock)
        {
            if (_fd >= 0)
            {
                return true;
            }

            if (_initAttempted || _disposed)
            {
                return false;
            }

            _initAttempted = true;

            var fd = Open("/dev/uinput", O_RDWR | O_NONBLOCK);
            if (fd < 0)
            {
                _logger?.Log($"Virtual mouse/keyboard unavailable (/dev/uinput errno {Marshal.GetLastPInvokeError()}).", LogLevel.Warning);
                return false;
            }

            try
            {
                _ = IoctlInt(fd, UI_SET_EVBIT, EV_KEY);
                _ = IoctlInt(fd, UI_SET_EVBIT, EV_REL);

                // Relative axes
                _ = IoctlInt(fd, UI_SET_RELBIT, REL_X);
                _ = IoctlInt(fd, UI_SET_RELBIT, REL_Y);
                _ = IoctlInt(fd, UI_SET_RELBIT, REL_WHEEL);

                // Mouse buttons
                _ = IoctlInt(fd, UI_SET_KEYBIT, BTN_LEFT);
                _ = IoctlInt(fd, UI_SET_KEYBIT, BTN_RIGHT);
                _ = IoctlInt(fd, UI_SET_KEYBIT, BTN_MIDDLE);
                _ = IoctlInt(fd, UI_SET_KEYBIT, BTN_SIDE);
                _ = IoctlInt(fd, UI_SET_KEYBIT, BTN_EXTRA);

                // Standard keyboard keys (KEY_ESC..KEY_MICMUTE)
                for (ushort k = 1; k <= 248; k++)
                {
                    _ = IoctlInt(fd, UI_SET_KEYBIT, k);
                }

                SetPhys(fd, "betterjoy/virtual-input");

                var setup = new UInputSetup
                {
                    Id = new InputId
                    {
                        BusType = BUS_USB,
                        Vendor = 0x1D6B,
                        Product = 0xB102,
                        Version = 0x0100
                    }
                };
                SetDeviceName(ref setup, "BetterJoy Virtual Mouse & Keyboard");

                if (IoctlRefSetup(fd, UI_DEV_SETUP, ref setup) < 0 || IoctlInt(fd, UI_DEV_CREATE, 0) < 0)
                {
                    _ = Close(fd);
                    _logger?.Log("Failed to create virtual mouse/keyboard uinput device.", LogLevel.Warning);
                    return false;
                }

                _fd = fd;
                _logger?.Log("Virtual mouse/keyboard uinput device ready.", LogLevel.Info);
                return true;
            }
            catch
            {
                _ = Close(fd);
                return false;
            }
        }
    }

    private static ushort MapMouseButton(MouseButton button) => button switch
    {
        MouseButton.Left => BTN_LEFT,
        MouseButton.Right => BTN_RIGHT,
        MouseButton.Middle => BTN_MIDDLE,
        MouseButton.X1 => BTN_SIDE,
        MouseButton.X2 => BTN_EXTRA,
        _ => BTN_LEFT
    };

    public void MoveMouseBy(int dx, int dy)
    {
        if (dx == 0 && dy == 0)
        {
            return;
        }
        _pacer.Enqueue(dx, dy);
    }

    private void EmitRelativeMouseImmediate(int dx, int dy)
    {
        if ((dx == 0 && dy == 0) || !EnsureCreated())
        {
            return;
        }

        lock (_lock)
        {
            if (_fd < 0) return;
            if (dx != 0 && dy != 0)
            {
                Span<InputEvent> evs =
                [
                    MakeEvent(EV_REL, REL_X, dx),
                    MakeEvent(EV_REL, REL_Y, dy),
                    MakeSyn()
                ];
                WriteEvents(_fd, evs);
            }
            else if (dx != 0)
            {
                Span<InputEvent> evs = [MakeEvent(EV_REL, REL_X, dx), MakeSyn()];
                WriteEvents(_fd, evs);
            }
            else
            {
                Span<InputEvent> evs = [MakeEvent(EV_REL, REL_Y, dy), MakeSyn()];
                WriteEvents(_fd, evs);
            }
        }
    }

    public void MoveMouseToCenterOfPrimaryScreen()
    {
        // Relative uinput mouse cannot warp to absolute screen coords on Wayland.
        // No-op by design; games and desktops use relative motion natively.
    }

    public void MouseButtonDown(MouseButton button) => EmitKey(MapMouseButton(button), 1);
    public void MouseButtonUp(MouseButton button) => EmitKey(MapMouseButton(button), 0);

    public void MouseButtonClick(MouseButton button)
    {
        var code = MapMouseButton(button);
        EmitKey(code, 1);
        EmitKey(code, 0);
    }

    public void ScrollMouse(int delta)
    {
        if (delta == 0 || !EnsureCreated())
        {
            return;
        }

        lock (_lock)
        {
            if (_fd < 0) return;
            Span<InputEvent> evs = [MakeEvent(EV_REL, REL_WHEEL, delta), MakeSyn()];
            WriteEvents(_fd, evs);
        }
    }

    public void KeyDown(int keyCode)
    {
        if (keyCode is >= 1 and <= 248) EmitKey((ushort)keyCode, 1);
    }

    public void KeyUp(int keyCode)
    {
        if (keyCode is >= 1 and <= 248) EmitKey((ushort)keyCode, 0);
    }

    public void KeyClick(int keyCode)
    {
        if (keyCode is >= 1 and <= 248)
        {
            EmitKey((ushort)keyCode, 1);
            EmitKey((ushort)keyCode, 0);
        }
    }

    private void EmitKey(ushort code, int value)
    {
        if (!EnsureCreated())
        {
            return;
        }

        lock (_lock)
        {
            if (_fd < 0) return;
            Span<InputEvent> evs = [MakeEvent(EV_KEY, code, value), MakeSyn()];
            WriteEvents(_fd, evs);
        }
    }

    public void Dispose()
    {
        _pacer.Dispose();
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            if (_fd >= 0)
            {
                try { _ = IoctlInt(_fd, UI_DEV_DESTROY, 0); } catch { }
                try { _ = Close(_fd); } catch { }
                _fd = -1;
            }
        }
    }
}

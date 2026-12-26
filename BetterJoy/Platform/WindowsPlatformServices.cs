using System;
using System.Collections.Generic;
using System.Windows.Forms;
using BetterJoy.Controller.Mapping;
using BetterJoy.Controller.Mapping.Viiper;
using BetterJoy.Controller.Switch2;
using BetterJoy.Exceptions;
using BetterJoy.Logging;
using BetterJoy.Platform;
using WindowsInput.Events;

namespace BetterJoy.Platform;

internal sealed class WindowsVirtualGamepadFactory : IVirtualGamepadFactory
{
    public static readonly WindowsVirtualGamepadFactory Instance = new();

    public IOutputControllerXbox360 CreateXbox360(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null)
        => vendorId.HasValue && productId.HasValue
            ? new OutputControllerXbox360(vendorId.Value, productId.Value)
            : new OutputControllerXbox360();

    public IOutputControllerDualShock4 CreateDualShock4(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null)
        => vendorId.HasValue && productId.HasValue
            ? new OutputControllerDualShock4(vendorId.Value, productId.Value)
            : new OutputControllerDualShock4();

    public IOutputControllerDualSense CreateDualSense(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null)
        => new ViiperOutputControllerDualSense(vendorId, productId);

    public IOutputControllerSwitchPro CreateSwitchPro(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null)
        => new ViiperOutputControllerSwitchPro(vendorId, productId);
}

internal sealed class WindowsInputInjector : IInputInjector
{
    public static readonly WindowsInputInjector Instance = new();
    private readonly MouseMotionPacer _pacer = new((dx, dy) => WindowsInput.Simulate.Events().MoveBy(dx, dy).Invoke());

    private static ButtonCode MapButton(MouseButton button) => button switch
    {
        MouseButton.Left => ButtonCode.Left,
        MouseButton.Right => ButtonCode.Right,
        MouseButton.Middle => ButtonCode.Middle,
        MouseButton.X1 => ButtonCode.XButton1,
        MouseButton.X2 => ButtonCode.XButton2,
        _ => ButtonCode.Left
    };

    public void MoveMouseBy(int dx, int dy) => _pacer.Enqueue(dx, dy);

    public void MoveMouseToCenterOfPrimaryScreen()
    {
        if (Screen.PrimaryScreen is Screen primaryScreen)
        {
            WindowsInput.Simulate.Events()
                .MoveTo(primaryScreen.Bounds.Width / 2, primaryScreen.Bounds.Height / 2)
                .Invoke();
        }
    }

    public void MouseButtonDown(MouseButton button) => WindowsInput.Simulate.Events().Hold(MapButton(button)).Invoke();
    public void MouseButtonUp(MouseButton button) => WindowsInput.Simulate.Events().Release(MapButton(button)).Invoke();
    public void MouseButtonClick(MouseButton button) => WindowsInput.Simulate.Events().Click(MapButton(button)).Invoke();

    public void KeyDown(int keyCode) => WindowsInput.Simulate.Events().Hold((KeyCode)keyCode).Invoke();
    public void KeyUp(int keyCode) => WindowsInput.Simulate.Events().Release((KeyCode)keyCode).Invoke();
    public void KeyClick(int keyCode) => WindowsInput.Simulate.Events().Click((KeyCode)keyCode).Invoke();
}

internal sealed class WindowsDeviceHider(Action<HIDApi.Device> hideAction) : IDeviceHider
{
    public void HideDevice(HIDApi.Device device, string? path = null) => hideAction(device);
    public void UnhideDevice(string path) { }
    public void UnhideAll() { }
}

internal sealed class WindowsSwitch2PlatformProvider : ISwitch2PlatformProvider
{
    public static readonly WindowsSwitch2PlatformProvider Instance = new();

    public ISwitch2Transport CreateUsbTransport(HIDApi.Device device, ushort productId, ILogger? logger)
        => new Switch2UsbTransport(device, productId, logger);

    public ISwitch2AudioBridge? CreateAudioBridge(ISwitch2Transport transport, Func<Pro2AudioOptions> getOptions, Action<string, LogLevel> log)
        => new Switch2AudioStreamer(transport, getOptions, log);

    public IDisposable? StartBleDiscovery(ILogger? logger, JoyconManager manager, IControllerUiHost uiHost)
    {
        Switch2Manager.Start(logger, manager, uiHost);
        return Switch2Manager.Instance;
    }
}

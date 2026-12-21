using System;
using System.Net.NetworkInformation;
using BetterJoy.Collections;
using BetterJoy.Controller.Mapping;
using BetterJoy.Network.Server;

namespace BetterJoy.Platform;

/// <summary>
/// Central platform-service registry used by BetterJoy.Core classes
/// without referencing Windows Forms or platform-specific Program classes.
/// </summary>
public static class RuntimeContext
{
    public static PhysicalAddress BtMac { get; set; } = new([0, 0, 0, 0, 0, 0]);
    public static UdpServer? Server { get; set; }
    public static JoyconManager? Mgr { get; set; }
    public static ConcurrentList<ThirdPartyControllerEntry> ThirdpartyCons { get; } = [];
    public static bool IsSuspended { get; set; }

    public static IVirtualGamepadFactory GamepadFactory { get; set; } = NullVirtualGamepadFactory.Instance;
    public static IInputInjector InputInjector { get; set; } = NullInputInjector.Instance;
    public static IDeviceHider DeviceHider { get; set; } = NullDeviceHider.Instance;
    public static ISwitch2PlatformProvider Switch2Platform { get; set; } = NullSwitch2PlatformProvider.Instance;
    public static IConfigProvider ConfigProvider { get; set; } = AppConfigProvider.Instance;
    public static Func<BetterJoy.HIDApi.Native.DeviceInfo, bool>? VirtualDeviceFilter { get; set; }

    /// <summary>
    /// Platform default keycode for the Capture button (e.g. PrintScreen).
    /// Windows uses VirtualKey code (0x2C = 44); Linux uses evdev KEY_SYSRQ (99).
    /// </summary>
    public static int DefaultCaptureKeyCode { get; set; } = OperatingSystem.IsLinux() ? 99 : 44;

    /// <summary>
    /// Optionally hooks into OS-level timer resolution tweaks (e.g. Windows timeBeginPeriod(1)).
    /// </summary>
    public static System.Action? BeginHighResolutionTimer { get; set; }
    public static System.Action? EndHighResolutionTimer { get; set; }
}

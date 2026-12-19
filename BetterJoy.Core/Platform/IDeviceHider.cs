using BetterJoy.HIDApi;

namespace BetterJoy.Platform;

/// <summary>
/// Hides physical raw controller nodes from other applications to prevent double input.
/// Implemented via HidHide on Windows and evdev EVIOCGRAB on Linux.
/// </summary>
public interface IDeviceHider
{
    void HideDevice(Device device, string? path = null);
    void UnhideDevice(string path);
    void UnhideAll();
}

public sealed class NullDeviceHider : IDeviceHider
{
    public static readonly NullDeviceHider Instance = new();

    public void HideDevice(Device device, string? path = null) { }
    public void UnhideDevice(string path) { }
    public void UnhideAll() { }
}

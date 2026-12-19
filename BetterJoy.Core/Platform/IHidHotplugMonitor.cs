using System;
using BetterJoy.HIDApi;
using BetterJoy.HIDApi.Native;

namespace BetterJoy.Platform;

public interface IHidHotplugMonitor : IDisposable
{
    void Start(Action<DeviceInfo, HotplugEvent> onDeviceEvent);
    void Stop();
}

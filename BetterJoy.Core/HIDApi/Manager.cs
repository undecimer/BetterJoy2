using BetterJoy.HIDApi.Exceptions;
using BetterJoy.HIDApi.Native;
using BetterJoy.Platform;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace BetterJoy.HIDApi;

public delegate void DeviceNotificationReceivedEventHandler(object? sender, DeviceNotificationEventArgs e);

public static class Manager
{
    public static event DeviceNotificationReceivedEventHandler? DeviceNotificationReceived;

    private static int _deviceNotificationsHandle;
    private static NativeMethods.NativeHotplugCallback? _nativeCallback;
    private static IHidHotplugMonitor? _hotplugMonitor;

    public static void SetHotplugMonitor(IHidHotplugMonitor? monitor)
    {
        _hotplugMonitor = monitor;
    }

    public static void Init()
    {
        int ret = Native.NativeMethods.Init();
        if (ret != 0)
        {
            throw new HIDApiInitFailedException(GetError());
        }
    }

    public static void Exit()
    {
        StopDeviceNotifications();
        _ = Native.NativeMethods.Exit();
    }

    public static string GetError()
    {
        var ptr = Native.NativeMethods.Error(IntPtr.Zero);
        return StringUtils.PtrToWcharString(ptr);
    }

    public static IEnumerable<DeviceInfo> EnumerateDevices(ushort vendorId, ushort productId)
    {
        var devicesPtr = Native.NativeMethods.Enumerate(vendorId, productId);
        if (devicesPtr == IntPtr.Zero)
        {
            yield break;
        }

        try
        {
            var currentPtr = devicesPtr;
            while (currentPtr != IntPtr.Zero)
            {
                var native = Marshal.PtrToStructure<NativeDeviceInfo>(currentPtr);
                var deviceInfo = DeviceInfo.FromNative(in native);
                SanitizeDeviceInfo(ref deviceInfo);
                yield return deviceInfo;
                currentPtr = native.Next;
            }
        }
        finally
        {
            Native.NativeMethods.FreeEnumeration(devicesPtr);
        }
    }

    public static void StartDeviceNotifications()
    {
        if (OperatingSystem.IsWindows())
        {
            if (_deviceNotificationsHandle != 0)
            {
                return;
            }

            _nativeCallback = static (callbackHandle, nativeInfo, events, userData) =>
            {
                var deviceInfo = DeviceInfo.FromNative(in nativeInfo);
                SanitizeDeviceInfo(ref deviceInfo);
                DeviceNotificationReceived?.Invoke(null, new DeviceNotificationEventArgs(deviceInfo, (HotplugEvent)events));
                return 0;
            };

            int ret = Native.NativeMethods.HotplugRegisterCallback(
                0x0,
                0x0,
                (int)(HotplugEvent.DeviceArrived | HotplugEvent.DeviceLeft),
                (int)HotplugFlag.Enumerate,
                _nativeCallback,
                IntPtr.Zero,
                out _deviceNotificationsHandle
            );

            if (ret != 0)
            {
                throw new HIDApiCallbackFailedException();
            }

            return;
        }

        // Non-Windows: emit initial enumeration, then start platform hotplug monitor (e.g. Linux netlink).
        foreach (var existing in EnumerateDevices(0x0, 0x0))
        {
            DeviceNotificationReceived?.Invoke(null, new DeviceNotificationEventArgs(existing, HotplugEvent.DeviceArrived));
        }

        _hotplugMonitor?.Start((info, ev) =>
        {
            SanitizeDeviceInfo(ref info);
            DeviceNotificationReceived?.Invoke(null, new DeviceNotificationEventArgs(info, ev));
        });
    }

    public static void StopDeviceNotifications()
    {
        if (OperatingSystem.IsWindows())
        {
            if (_deviceNotificationsHandle == 0)
            {
                return;
            }

            int ret = Native.NativeMethods.HotplugDeregisterCallback(_deviceNotificationsHandle);
            _deviceNotificationsHandle = 0;
            _nativeCallback = null;

            if (ret != 0)
            {
                throw new HIDApiCallbackFailedException();
            }

            return;
        }

        _hotplugMonitor?.Stop();
    }

    private static void SanitizeDeviceInfo(ref DeviceInfo deviceInfo)
    {
        deviceInfo.ManufacturerString = deviceInfo.ManufacturerString.Trim();
        deviceInfo.ProductString = deviceInfo.ProductString.Trim();
        deviceInfo.SerialNumber = deviceInfo.SerialNumber.Trim();
    }
}

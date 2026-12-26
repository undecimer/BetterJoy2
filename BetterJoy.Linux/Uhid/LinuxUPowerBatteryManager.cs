using System;
using System.Collections.Concurrent;
using BetterJoy.Controller;
using BetterJoy.Logging;

namespace BetterJoy.Linux.Uhid;

/// <summary>
/// Manages battery-only <see cref="LinuxUhidBatteryDevice"/> nodes so every connected
/// Switch 1 &amp; Switch 2 controller reports its live battery percentage and charging
/// state to UPower, GNOME Settings (Power), and KDE Power Management.
/// </summary>
public sealed class LinuxUPowerBatteryManager : IDisposable
{
    private readonly ILogger? _logger;
    private readonly ConcurrentDictionary<string, LinuxUhidBatteryDevice> _devices = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;
    private bool _warnedUnavailable;

    public LinuxUPowerBatteryManager(ILogger? logger = null)
    {
        _logger = logger;
    }

    public void SyncController(IControllerDevice controller)
    {
        if (_disposed || controller.BatteryPercent < 0)
        {
            return;
        }

        if (!LinuxUhidNative.CanOpenUhid())
        {
            if (!_warnedUnavailable)
            {
                _warnedUnavailable = true;
                _logger?.Log("[UPower] /dev/uhid unavailable — skipping system battery reporting.", LogLevel.Debug);
            }
            return;
        }

        try
        {
            if (_devices.TryGetValue(controller.Path, out var existing))
            {
                _ = existing.UpdateBattery(controller.BatteryPercent, controller.Charging);
                return;
            }

            var displayName = controller.GetControllerName();
            var dev = new LinuxUhidBatteryDevice(displayName, controller.IsUSB, controller.SerialOrMac);
            dev.Connect();
            _ = dev.UpdateBattery(controller.BatteryPercent, controller.Charging);

            if (!_devices.TryAdd(controller.Path, dev))
            {
                dev.Dispose();
                return;
            }

            _logger?.Log($"[UPower] Registered system battery for {displayName} ({controller.BatteryPercent}%, charging={controller.Charging}).", LogLevel.Debug);
        }
        catch (Exception ex)
        {
            _logger?.Log($"[UPower] Could not register battery device for {controller.GetControllerName()}: {ex.Message}", LogLevel.Debug);
        }
    }

    public void RemoveController(IControllerDevice controller)
    {
        if (_devices.TryRemove(controller.Path, out var dev))
        {
            try { dev.Dispose(); } catch { }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var kv in _devices)
        {
            if (_devices.TryRemove(kv.Key, out var dev))
            {
                try { dev.Dispose(); } catch { }
            }
        }
    }
}

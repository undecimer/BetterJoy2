using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterJoy.Controller;
using BetterJoy.Controller.Switch2;
using BetterJoy.Logging;
using BetterJoy.Platform;

namespace BetterJoy.Linux.Switch2.Usb;

/// <summary>
/// Discovers wired Nintendo Switch 2 USB-C controllers (Pro Controller 2 &amp; NSO GameCube) and claims
/// HID Interface 0 directly via libusb-1.0 when HidHide is enabled. This detaches the Linux <c>usbhid</c>
/// driver so raw physical <c>/dev/hidraw*</c>, <c>/dev/input/event*</c>, and <c>/dev/input/js*</c>
/// vanish completely from Wine, Proton, and Steam — guaranteeing BetterJoy2's virtual controller always
/// claims Player 1 cleanly while leaving USB Audio interfaces untouched.
/// </summary>
public sealed class LinuxSwitch2UsbManager : IDisposable
{
    private const int PollIntervalMs = 400;
    private const int AccessRetryDelayMs = 150;

    private readonly ILogger? _logger;
    private readonly JoyconManager _manager;
    private readonly IControllerUiHost _uiHost;
    private readonly Func<bool> _isHidHideEnabled;
    private readonly ConcurrentDictionary<string, byte> _connecting = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _cts = new();

    private Task? _pollTask;
    private bool _disposed;

    public LinuxSwitch2UsbManager(
        ILogger? logger,
        JoyconManager manager,
        IControllerUiHost uiHost,
        Func<bool> isHidHideEnabled)
    {
        _logger = logger;
        _manager = manager;
        _uiHost = uiHost;
        _isHidHideEnabled = isHidHideEnabled;
    }

    public void Start()
    {
        if (_pollTask != null || _disposed) return;
        _pollTask = Task.Run(() => PollLoopAsync(_cts.Token), _cts.Token);
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_isHidHideEnabled())
                {
                    var devices = LibUsbNative.EnumerateSwitch2UsbDevices();
                    foreach (var info in devices)
                    {
                        ct.ThrowIfCancellationRequested();

                        var path = $"usb://{info.SysfsName}";
                        if (_manager.Controllers.Any(c =>
                                c.IsDeviceReady && string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase)))
                        {
                            continue;
                        }

                        if (!_connecting.TryAdd(path, 0))
                        {
                            continue;
                        }

                        _ = Task.Run(() => ConnectDeviceAsync(info, path, ct), ct);
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e)
            {
                _logger?.Log($"[LinuxUSB] Discovery error: {e.Message}", LogLevel.Debug);
            }

            try { await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task ConnectDeviceAsync(LibUsbNative.Switch2UsbDeviceInfo info, string path, CancellationToken ct)
    {
        try
        {
            var type = Ns2Protocol.TryGetControllerType(info.ProductId, out var t) ? t : Joycon.ControllerType.Pro2;

            for (var attempt = 1; attempt <= 2; attempt++)
            {
                ct.ThrowIfCancellationRequested();

                var transport = new LinuxSwitch2UsbTransport(info, _logger);
                var device = new Switch2Device(
                    _logger,
                    _uiHost,
                    transport,
                    path,
                    info.Serial,
                    isUsb: true,
                    padId: _manager.GetControllerPadId(type),
                    type: type);

                _logger?.Log($"[P{device.PadId + 1}] {device.GetControllerName()} connected (USB-C libusb HidHide: {path}).", LogLevel.Info);

                if (_manager.RegisterController(device))
                {
                    return;
                }

                // Cleanly dispose failed attempt before optional uaccess-race retry
                try { device.Detach(); } catch { }

                if (attempt == 1)
                {
                    await Task.Delay(AccessRetryDelayMs, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            _logger?.Log($"[LinuxUSB] Connect failed ({path}): {e.Message}", LogLevel.Warning);
        }
        finally
        {
            _connecting.TryRemove(path, out _);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _pollTask?.Wait(500); } catch { }
        _cts.Dispose();
    }
}

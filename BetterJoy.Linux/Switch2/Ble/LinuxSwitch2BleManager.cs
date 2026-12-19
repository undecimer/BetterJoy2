using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterJoy.Controller;
using BetterJoy.Controller.Switch2;
using BetterJoy.Logging;
using BetterJoy.Platform;

namespace BetterJoy.Linux.Switch2.Ble;

/// <summary>
/// Manages Nintendo Switch 2 BLE discovery, host bonding, and automatic reconnect on Linux.
/// Gracefully handles systems with no Bluetooth adapter present.
/// </summary>
public sealed class LinuxSwitch2BleManager : IDisposable
{
    private readonly ILogger? _logger;
    private readonly JoyconManager _manager;
    private readonly IControllerUiHost _uiHost;
    private readonly LinuxBleScanner _scanner;
    private readonly ConcurrentDictionary<string, byte> _connecting = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _cts = new();

    private TaskCompletionSource<string?>? _pairWaiter;
    private bool _noAdapterLogged;
    private bool _disposed;

    public bool AdapterAvailable => _scanner.AdapterAvailable;
    public string? AdapterMac => _scanner.AdapterMac;

    public LinuxSwitch2BleManager(ILogger? logger, JoyconManager manager, IControllerUiHost uiHost)
    {
        _logger = logger;
        _manager = manager;
        _uiHost = uiHost;
        _scanner = new LinuxBleScanner(logger);
        _scanner.Switch2Detected += OnSwitch2Detected;
    }

    public void Start()
    {
        _ = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                if (await _scanner.InitializeAsync(_cts.Token))
                {
                    _logger?.Log($"Switch 2 BLE scanner active on {_scanner.AdapterPath} ({_scanner.AdapterMac}).", LogLevel.Info);
                    await _scanner.StartDiscoveryAsync(_cts.Token);
                    return;
                }

                if (!_noAdapterLogged)
                {
                    _noAdapterLogged = true;
                    _logger?.Log("No Bluetooth adapter detected — Switch 2 BLE discovery standing by (USB-C & Switch 1 active).", LogLevel.Info);
                }

                try { await Task.Delay(10000, _cts.Token); }
                catch (OperationCanceledException) { return; }
            }
        });
    }

    public async Task<string?> PairAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        if (!_scanner.AdapterAvailable)
        {
            if (!await _scanner.InitializeAsync(ct))
            {
                throw new InvalidOperationException("No Bluetooth adapter available on this system.");
            }
        }

        await _scanner.RestartDiscoveryAsync(ct);

        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref _pairWaiter, tcs);
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeout);
            await using (linked.Token.Register(() => tcs.TrySetResult(null)))
            {
                return await tcs.Task;
            }
        }
        finally
        {
            Interlocked.CompareExchange(ref _pairWaiter, null, tcs);
        }
    }

    private void OnSwitch2Detected(BleAdvertisementHit hit)
    {
        var path = $"ble://{hit.Address.Replace(":", "").ToLowerInvariant()}";
        if (_manager.Controllers.Any(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var adapterMac = _scanner.AdapterMac;
        if (string.IsNullOrEmpty(adapterMac)) return;

        var hostMacLe = ParseMacLittleEndian(adapterMac);
        var pairMode = Volatile.Read(ref _pairWaiter) != null;

        // Ignore ads bonded to a different console unless explicitly pairing or sync-button held
        if (!hit.IsPairingAd && hit.ReconnectMac != null && !hit.ReconnectMac.SequenceEqual(hostMacLe))
        {
            return;
        }

        if (!_connecting.TryAdd(hit.Address, 0))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _scanner.StopDiscoveryAsync();
                // Allow MT7921/BlueZ radio controller to settle after stopping LE discovery before raw L2CAP connect.
                await Task.Delay(150);

                var macBytes = ParseMacBigEndian(hit.Address);
                var needsPair = hit.IsPairingAd || pairMode;

                var transport = new LinuxSwitch2BleTransport(
                    hit.Address,
                    adapterMac,
                    hit.ProductId,
                    macBytes,
                    hostMacLe,
                    needsPair,
                    _logger);

                var type = Ns2Protocol.TryGetControllerType(hit.ProductId, out var t) ? t : Joycon.ControllerType.Pro2;
                var serial = hit.Address.Replace(":", "").ToLowerInvariant();
                var device = new Switch2Device(
                    _logger,
                    _uiHost,
                    transport,
                    path,
                    serial,
                    isUsb: false,
                    padId: _manager.GetControllerPadId(type),
                    type: type);

                _manager.RegisterController(device);
                _scanner.RememberDevice(hit.Address, hit.ProductId, device.GetControllerName());
                Volatile.Read(ref _pairWaiter)?.TrySetResult($"{device.GetControllerName()} ({hit.Address})");
            }
            catch (Exception e)
            {
                _logger?.Log($"Switch 2 BLE connect failed ({hit.Address}): {e.Message}", LogLevel.Warning);
            }
            finally
            {
                _connecting.TryRemove(hit.Address, out _);
                if (!_disposed && _scanner.AdapterAvailable)
                {
                    await _scanner.StartDiscoveryAsync();
                }
            }
        });
    }

    private static byte[] ParseMacBigEndian(string mac)
        => mac.Split(':').Select(p => Convert.ToByte(p, 16)).ToArray();

    private static byte[] ParseMacLittleEndian(string mac)
        => mac.Split(':').Reverse().Select(p => Convert.ToByte(p, 16)).ToArray();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _scanner.Dispose();
        _cts.Dispose();
    }
}

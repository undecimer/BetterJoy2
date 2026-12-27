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
    private const int MaxConnectAttempts = 4;
    private const int CoalesceWindowMs = 180;
    private const int StopDiscoverySettleMs = 80;
    private const int ScanPulseMs = 320;

    private sealed class PendingBleTarget
    {
        public required BleAdvertisementHit Hit { get; set; }
        public int AttemptsRemaining { get; set; } = MaxConnectAttempts;
        public long FirstSeenTicks { get; } = Environment.TickCount64;
    }

    private readonly ILogger? _logger;
    private readonly JoyconManager _manager;
    private readonly IControllerUiHost _uiHost;
    private readonly LinuxBleScanner _scanner;
    private readonly ConcurrentDictionary<string, PendingBleTarget> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _queueSignal = new(0, int.MaxValue);
    private readonly CancellationTokenSource _cts = new();

    private TaskCompletionSource<string?>? _pairWaiter;
    private volatile bool _autoDiscover;
    private bool _noAdapterLogged;
    private bool _disposed;

    public bool AdapterAvailable => _scanner.AdapterAvailable;
    public string? AdapterMac => _scanner.AdapterMac;
    public bool AutoDiscoverEnabled => _autoDiscover;
    public bool UsingPassiveMonitor => _scanner.UsingAdvertisementMonitor;

    public LinuxSwitch2BleManager(ILogger? logger, JoyconManager manager, IControllerUiHost uiHost, bool autoDiscover = true)
    {
        _logger = logger;
        _manager = manager;
        _uiHost = uiHost;
        _autoDiscover = autoDiscover;
        _scanner = new LinuxBleScanner(logger);
        _scanner.Switch2Detected += OnSwitch2Detected;
    }

    public void SetAutoDiscover(bool enabled)
    {
        _autoDiscover = enabled;
        if (_disposed || !_scanner.AdapterAvailable) return;

        if (enabled)
        {
            _logger?.Log("Switch 2 BLE auto-discovery enabled.", LogLevel.Info);
            _ = Task.Run(() => _scanner.StartBackgroundScanAsync(_cts.Token));
        }
        else if (Volatile.Read(ref _pairWaiter) == null)
        {
            _logger?.Log("Switch 2 BLE auto-discovery paused (use Pair Switch 2 to connect).", LogLevel.Info);
            _ = Task.Run(_scanner.StopAllScanningAsync);
        }
    }

    public void Start()
    {
        _ = Task.Run(() => ProcessConnectQueueAsync(_cts.Token));
        _ = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                if (await _scanner.InitializeAsync(_cts.Token))
                {
                    if (_autoDiscover)
                    {
                        _logger?.Log($"Switch 2 BLE scanner active on {_scanner.AdapterPath} ({_scanner.AdapterMac}).", LogLevel.Info);
                        await _scanner.StartBackgroundScanAsync(_cts.Token);
                    }
                    else
                    {
                        _logger?.Log($"Switch 2 BLE adapter ready on {_scanner.AdapterPath} ({_scanner.AdapterMac}) — auto-discovery disabled.", LogLevel.Info);
                    }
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
            if (!_autoDiscover && !_disposed)
            {
                await _scanner.StopAllScanningAsync().ConfigureAwait(false);
            }
        }
    }

    private void OnSwitch2Detected(BleAdvertisementHit hit)
    {
        var path = $"ble://{hit.Address.Replace(":", "").ToLowerInvariant()}";
        if (_manager.Controllers.Any(c => c.IsDeviceReady && string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            _pending.TryRemove(hit.Address, out _);
            return;
        }

        var adapterMac = _scanner.AdapterMac;
        if (string.IsNullOrEmpty(adapterMac)) return;

        var hostMacLe = ParseMacLittleEndian(adapterMac);

        // Ignore ads bonded to a different console unless explicitly pairing or sync-button held
        if (!hit.IsPairingAd && hit.ReconnectMac != null && !hit.ReconnectMac.SequenceEqual(hostMacLe))
        {
            return;
        }

        if (_pending.TryAdd(hit.Address, new PendingBleTarget { Hit = hit }))
        {
            try { _queueSignal.Release(); } catch (ObjectDisposedException) { }
        }
        else if (_pending.TryGetValue(hit.Address, out var existing) && hit.IsPairingAd && !existing.Hit.IsPairingAd)
        {
            existing.Hit = hit;
        }
    }

    private async Task ProcessConnectQueueAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await _queueSignal.WaitAsync(ct).ConfigureAwait(false);
                if (_pending.IsEmpty)
                {
                    continue;
                }

                // Coalesce simultaneous advertisements so 2+ controllers turned on together enter _pending before discovery pauses.
                await Task.Delay(CoalesceWindowMs, ct).ConfigureAwait(false);

                while (!_pending.IsEmpty && !ct.IsCancellationRequested)
                {
                    var adapterMac = _scanner.AdapterMac;
                    if (string.IsNullOrEmpty(adapterMac))
                    {
                        _pending.Clear();
                        break;
                    }

                    await _scanner.StopDiscoveryAsync().ConfigureAwait(false);
                    await Task.Delay(StopDiscoverySettleMs, ct).ConfigureAwait(false);

                    var batch = _pending.Values.OrderBy(t => t.FirstSeenTicks).ToList();
                    var connectedAny = false;
                    foreach (var target in batch)
                    {
                        ct.ThrowIfCancellationRequested();

                        var path = $"ble://{target.Hit.Address.Replace(":", "").ToLowerInvariant()}";
                        if (_manager.Controllers.Any(c => c.IsDeviceReady && string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase)))
                        {
                            _pending.TryRemove(target.Hit.Address, out _);
                            continue;
                        }

                        var ok = TryConnectOne(target.Hit, path, adapterMac);
                        if (ok)
                        {
                            connectedAny = true;
                            _pending.TryRemove(target.Hit.Address, out _);
                        }
                        else
                        {
                            target.AttemptsRemaining--;
                            if (target.AttemptsRemaining <= 0)
                            {
                                _logger?.Log($"Switch 2 BLE connect gave up after {MaxConnectAttempts} attempts ({target.Hit.Address}).", LogLevel.Warning);
                                _pending.TryRemove(target.Hit.Address, out _);
                            }
                            else
                            {
                                _logger?.Log($"Switch 2 BLE retry queued ({target.Hit.Address}, {target.AttemptsRemaining} left).", LogLevel.Debug);
                            }
                        }
                    }

                    // Pulse LE discovery briefly after connecting or before retrying so sibling controllers waking up are caught immediately.
                    if (!_disposed && _scanner.AdapterAvailable && (!_pending.IsEmpty || connectedAny))
                    {
                        await _scanner.StartDiscoveryAsync(ct).ConfigureAwait(false);
                        await Task.Delay(ScanPulseMs, ct).ConfigureAwait(false);
                    }
                }

                if (!_disposed && _scanner.AdapterAvailable)
                {
                    if (_autoDiscover || Volatile.Read(ref _pairWaiter) != null)
                    {
                        await _scanner.StartBackgroundScanAsync(ct).ConfigureAwait(false);
                    }
                    else
                    {
                        await _scanner.StopAllScanningAsync().ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            _logger?.Log($"Switch 2 BLE queue worker stopped: {e.Message}", LogLevel.Warning);
        }
    }

    private bool TryConnectOne(BleAdvertisementHit hit, string path, string adapterMac)
    {
        try
        {
            var hostMacLe = ParseMacLittleEndian(adapterMac);
            var pairMode = Volatile.Read(ref _pairWaiter) != null;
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

            if (!_manager.RegisterController(device))
            {
                return false;
            }

            _scanner.RememberDevice(hit.Address, hit.ProductId, device.GetControllerName());
            Volatile.Read(ref _pairWaiter)?.TrySetResult($"{device.GetControllerName()} ({hit.Address})");
            return true;
        }
        catch (Exception e)
        {
            _logger?.Log($"Switch 2 BLE connect failed ({hit.Address}): {e.Message}", LogLevel.Warning);
            return false;
        }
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
        _queueSignal.Dispose();
        _cts.Dispose();
    }
}

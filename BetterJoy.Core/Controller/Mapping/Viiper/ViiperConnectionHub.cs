using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BetterJoy.Logging;
using Viiper.Client;
using Viiper.Client.Types;

namespace BetterJoy.Controller.Mapping.Viiper;

/// <summary>
/// Wraps a stream with a single already-read leading byte so callers can
/// await the first byte asynchronously (with cancellation) before delegating
/// the rest of a packet to a synchronous <see cref="BinaryReader"/> parser.
/// </summary>
internal sealed class PrefixedReadStream(byte firstByte, Stream inner) : Stream
{
    private bool _hasFirst = true;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (count <= 0) return 0;
        if (_hasFirst)
        {
            buffer[offset] = firstByte;
            _hasFirst = false;
            return 1;
        }
        return inner.Read(buffer, offset, count);
    }

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty) return 0;
        if (_hasFirst)
        {
            buffer[0] = firstByte;
            _hasFirst = false;
            return 1;
        }
        return inner.Read(buffer);
    }

    public override int ReadByte()
    {
        if (_hasFirst)
        {
            _hasFirst = false;
            return firstByte;
        }
        return inner.ReadByte();
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>
/// Manages a shared lazy connection to a local VIIPER server (default 127.0.0.1:3242),
/// which exposes native virtual USB DualSense and Switch Pro/2 devices over usbip-win2 / vhci-hcd.
/// </summary>
public static class ViiperConnectionHub
{
    public const string DefaultHost = "127.0.0.1";
    public const int DefaultPort = 3242;

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static ViiperClient? _client;
    private static uint? _busId;
    private static int _warnedUnavailable;

    public static async Task<(ViiperDevice Device, uint BusId, string DevId)> CreateAndAttachAsync(
        string deviceType,
        ushort? vendorId = null,
        ushort? productId = null,
        ILogger? logger = null,
        CancellationToken ct = default)
    {
        var (client, busId) = await EnsureConnectedAsync(logger, ct).ConfigureAwait(false);
        var req = new DeviceCreateRequest
        {
            Type = deviceType,
            IDVendor = vendorId,
            IDProduct = productId
        };

        var added = await client.BusDeviceAddAsync(busId, req, ct).ConfigureAwait(false);
        var dev = await client.ConnectDeviceAsync(busId, added.DevID, ct).ConfigureAwait(false);
        return (dev, busId, added.DevID);
    }

    public static async Task RemoveDeviceAsync(uint busId, string devId)
    {
        try
        {
            var client = Volatile.Read(ref _client);
            if (client != null)
            {
                _ = await client.BusDeviceRemoveAsync(busId, devId, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch
        {
            // Best-effort cleanup on disconnect
        }
    }

    private static async Task<(ViiperClient Client, uint BusId)> EnsureConnectedAsync(ILogger? logger, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_client != null && _busId.HasValue)
            {
                return (_client, _busId.Value);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(1500));

            var host = Environment.GetEnvironmentVariable("BETTERJOY_VIIPER_HOST") ?? DefaultHost;
            var portRaw = Environment.GetEnvironmentVariable("BETTERJOY_VIIPER_PORT");
            var port = int.TryParse(portRaw, out var p) ? p : DefaultPort;
            var password = Environment.GetEnvironmentVariable("BETTERJOY_VIIPER_PASSWORD") ?? string.Empty;

            var client = new ViiperClient(host, port, password);
            try
            {
                _ = await client.PingAsync(timeoutCts.Token).ConfigureAwait(false);
                var buses = await client.BusListAsync(timeoutCts.Token).ConfigureAwait(false);
                uint busId;
                if (buses.Buses is { Length: > 0 })
                {
                    busId = buses.Buses[0];
                }
                else
                {
                    var created = await client.BusCreateAsync(null, timeoutCts.Token).ConfigureAwait(false);
                    busId = created.BusID;
                }

                Volatile.Write(ref _client, client);
                _busId = busId;
                Interlocked.Exchange(ref _warnedUnavailable, 0);
                return (client, busId);
            }
            catch (Exception ex)
            {
                client.Dispose();
                if (Interlocked.Exchange(ref _warnedUnavailable, 1) == 0)
                {
                    logger?.Log(
                        $"VIIPER server not reachable at {host}:{port} ({ex.Message}). Install usbip-win2 + VIIPER to use native DualSense / Switch Pro output on Windows.",
                        LogLevel.Warning);
                }
                throw new InvalidOperationException($"VIIPER server unavailable at {host}:{port}. Install usbip-win2 and start VIIPER for DualSense/Switch Pro output on Windows.", ex);
            }
        }
        finally
        {
            Gate.Release();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterJoy.Controller.Switch2;
using BetterJoy.Hardware.Data;
using BetterJoy.Logging;

namespace BetterJoy.Linux.Switch2.Ble;

/// <summary>
/// Nintendo Switch 2 BLE transport over raw Linux L2CAP ATT sockets (BT_SECURITY_LOW).
/// Supports Pro Controller 2 (including 3.5mm BLE Opus CELT audio!), Joy-Con 2 L/R, and NSO GameCube.
/// </summary>
public sealed class LinuxSwitch2BleTransport : ISwitch2Transport
{
    private const int CommandTimeoutMs = 2000;
    private const int InitCommandTimeoutMs = 280;

    private sealed class PendingCommand(byte command, byte sub, TaskCompletionSource<byte[]> tcs)
    {
        public byte Command { get; } = command;
        public byte Sub { get; } = sub;
        public TaskCompletionSource<byte[]> Tcs { get; } = tcs;
    }

    private readonly ILogger? _logger;
    private readonly string _peerMac;
    private readonly string _adapterMac;
    private readonly ushort _productId;
    private readonly bool _needsHostPair;
    private readonly byte[] _hostMac;
    private readonly SemaphoreSlim _commandLock = new(1, 1);
    private readonly SemaphoreSlim _rumbleWake = new(0, 1);

    private LinuxL2capAttClient? _att;
    private PendingCommand? _pendingCommand;
    private ushort _inputHandle;
    private ushort _commandHandle;
    private ushort _responseHandle;
    private ushort _rumbleHandle;
    private ushort _audioOutputHandle;
    private ushort _audioCommandHandle;
    private bool _audioCommandWriteNoResp = true;
    private readonly HashSet<ushort> _inputNotifyHandles = [];

    private CancellationTokenSource? _rumbleCts;
    private Task? _rumbleTask;
    private volatile bool _rumbleOn;
    private SwitchHdRumbleStereo _latestHdRumble = SwitchHdRumbleStereo.Neutral;
    private bool _useHdRumble;
    private readonly object _rumbleStateLock = new();
    private volatile bool _headsetConnected;
    private long _lastAudioWriteTicks;
    private int _silenceCount = 3;
    private int _rumbleCounter;
    private bool _disposed;

    public ushort ProductId => _productId;
    public byte[] Mac { get; }
    public bool IsUsb => false;
    public bool SupportsBleAudio => _audioOutputHandle != 0 && _audioCommandHandle != 0;
    public bool HasHeadsetJackDetect => _productId == Ns2Protocol.PidPro2;
    public bool IsHeadsetConnected => _headsetConnected;

    public event EventHandler<byte[]>? InputReportReceived;
    public event EventHandler? LinkDropped;
    public event EventHandler<bool>? HeadsetStateChanged;

    public LinuxSwitch2BleTransport(
        string peerMac,
        string adapterMac,
        ushort productId,
        byte[] macBytes,
        byte[] hostMacLe,
        bool needsHostPair,
        ILogger? logger)
    {
        _peerMac = peerMac;
        _adapterMac = adapterMac;
        _productId = productId;
        Mac = macBytes;
        _hostMac = hostMacLe;
        _needsHostPair = needsHostPair;
        _logger = logger;
    }

    private void Log(string msg, LogLevel level = LogLevel.Debug) => _logger?.Log($"[LinuxBLE] {msg}", level);

    public async Task ConnectAsync(CancellationToken ct)
    {
        var att = new LinuxL2capAttClient(_peerMac, _adapterMac);
        _att = att;
        att.NotificationReceived += OnNotification;
        att.Disconnected += OnAttDisconnected;

        await att.ConnectAsync(TimeSpan.FromSeconds(10), ct);
        try
        {
            var mtu = await att.ExchangeMtuAsync(247, ct);
            Log($"ATT MTU negotiated: {mtu}");
        }
        catch (Exception e)
        {
            Log($"MTU exchange skipped ({e.Message}); continuing with MTU {att.Mtu}.");
        }

        var services = await att.DiscoverAllAsync(ct);
        var ns2Svc = services.FirstOrDefault(s => s.Uuid == Ns2Protocol.ServiceGuid)
            ?? throw new InvalidOperationException($"Switch 2 GATT service not found on {_peerMac}.");

        var chars = ns2Svc.Characteristics;
        var inputChar = chars.FirstOrDefault(c => c.Uuid == Ns2Protocol.InputCharGuid);
        var commandChar = chars.FirstOrDefault(c => c.Uuid == Ns2Protocol.CommandCharGuid);
        var responseChar = chars.FirstOrDefault(c => c.Uuid == Ns2Protocol.ResponseCharGuid);
        var rumbleChar = chars.FirstOrDefault(c => c.Uuid == Ns2Protocol.RumbleCharFor(_productId));

        if (_productId == Ns2Protocol.PidPro2)
        {
            _audioOutputHandle = chars.FirstOrDefault(c => c.Uuid == Ns2Protocol.AudioOutputCharPro2)?.ValueHandle ?? 0;
            var audioCmdChar = chars.FirstOrDefault(c => c.Uuid == Ns2Protocol.AudioCommandCharPro2);
            _audioCommandHandle = audioCmdChar?.ValueHandle ?? 0;
            _audioCommandWriteNoResp = audioCmdChar?.CanWriteWithoutResponse ?? true;
        }

        // Handle-order fallback matching Windows Switch2BleTransport
        if (commandChar == null || responseChar == null || inputChar == null)
        {
            var writeNoResp = chars.Where(c => c.CanWriteWithoutResponse).OrderBy(c => c.DeclHandle).ToList();
            var notify = chars.Where(c => c.CanNotify).OrderBy(c => c.DeclHandle).ToList();
            commandChar ??= writeNoResp.Count > 1 ? writeNoResp[1] : null;
            responseChar ??= notify.Count > 2 ? notify[2] : null;
            inputChar ??= notify.FirstOrDefault(c => c != responseChar);
        }

        if (inputChar == null || commandChar == null || responseChar == null)
        {
            throw new InvalidOperationException("Required Switch 2 GATT characteristics not found.");
        }

        _inputHandle = inputChar.ValueHandle;
        _commandHandle = commandChar.ValueHandle;
        _responseHandle = responseChar.ValueHandle;
        _rumbleHandle = rumbleChar?.ValueHandle ?? 0;
        _inputNotifyHandles.Add(_inputHandle);

        Log($"GATT handles on {_peerMac}: input=0x{_inputHandle:X4}(cccd={inputChar.Cccd?.ToString("X4") ?? "-"}) " +
            $"cmd=0x{_commandHandle:X4} resp=0x{_responseHandle:X4}(cccd={responseChar.Cccd?.ToString("X4") ?? "-"}) " +
            $"rumble=0x{_rumbleHandle:X4} audioOut=0x{_audioOutputHandle:X4} audioCmd=0x{_audioCommandHandle:X4}(wnr={_audioCommandWriteNoResp}) " +
            $"needsHostPair={_needsHostPair}");

        if (responseChar.Cccd.HasValue)
        {
            await att.SubscribeAsync(responseChar.Cccd.Value, true, ct);
        }

        if (_needsHostPair && _hostMac.Length >= 6)
        {
            try
            {
                await PairHostAsync(_hostMac, ct);
            }
            catch (Exception e)
            {
                Log($"Host pairing warning: {e.Message}", LogLevel.Warning);
            }
        }

        await RunInitSequenceAsync(ct);

        if (_productId is Ns2Protocol.PidJoycon2Left or Ns2Protocol.PidJoycon2Right
            or Ns2Protocol.PidGameCubeNso or Ns2Protocol.BlePnpJoycon2Left or Ns2Protocol.BlePnpJoycon2Right)
        {
            _ = att.WriteCommand(_commandHandle, Ns2Protocol.InputFormat3Frame);
        }

        if (inputChar.Cccd.HasValue)
        {
            await att.SubscribeAsync(inputChar.Cccd.Value, true, ct);
        }

        if (_productId == Ns2Protocol.PidGameCubeNso)
        {
            foreach (var extra in chars.Where(c => c.CanNotify && c.ValueHandle != _responseHandle && c.ValueHandle != _inputHandle && c.Cccd.HasValue))
            {
                await att.SubscribeAsync(extra.Cccd!.Value, true, ct);
                _inputNotifyHandles.Add(extra.ValueHandle);
            }
        }

        var rumbleHandle = _productId == Ns2Protocol.PidGameCubeNso
            ? _commandHandle
            : (_rumbleHandle != 0 ? _rumbleHandle : _commandHandle);

        _rumbleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var rct = _rumbleCts.Token;
        _rumbleTask = Task.Run(() => RunRumbleLoopAsync(rumbleHandle, rct), rct);

        Log($"BLE link ready on {_peerMac} (audio={SupportsBleAudio}).", LogLevel.Info);
    }

    private void OnNotification(ushort handle, byte[] data)
    {
        if (data.Length == 0) return;

        if (handle == _responseHandle)
        {
            var pending = Volatile.Read(ref _pendingCommand);
            if (pending != null && data.Length >= 8 && data[0] == pending.Command && data[1] == 0x01 && data[3] == pending.Sub)
            {
                Interlocked.CompareExchange(ref _pendingCommand, null, pending);
                pending.Tcs.TrySetResult(data);
            }
            return;
        }

        if (!_inputNotifyHandles.Contains(handle)) return;
        if (_productId == Ns2Protocol.PidGameCubeNso && data.Length < 30) return;

        if (_productId == Ns2Protocol.PidPro2 && data.Length >= 8)
        {
            var plugged = (BitConverter.ToUInt32(data, 4) & Ns2Protocol.BtnHeadset) != 0;
            if (_headsetConnected != plugged)
            {
                _headsetConnected = plugged;
                Log($"3.5mm headset {(plugged ? "connected" : "disconnected")}.", LogLevel.Info);
                HeadsetStateChanged?.Invoke(this, plugged);
            }
        }

        InputReportReceived?.Invoke(this, data);
    }

    private void OnAttDisconnected() => LinkDropped?.Invoke(this, EventArgs.Empty);

    private async Task RunInitSequenceAsync(CancellationToken ct)
    {
        var seq = Ns2Protocol.GetBleInitSequence(_productId);
        var consecutiveFailures = 0;
        for (var i = 0; i < seq.Count; i++)
        {
            if (_att is not { IsConnected: true })
            {
                throw new InvalidOperationException($"BLE link disconnected during init at step {i + 1}/{seq.Count}.");
            }

            var (command, sub, data) = seq[i];
            try
            {
                await SendCommandAsync(command, sub, data, InitCommandTimeoutMs, ct);
                consecutiveFailures = 0;
            }
            catch (Exception e)
            {
                Log($"Init step {i + 1}/{seq.Count} ({command:X2}:{sub:X2}) failed: {e.Message}", LogLevel.Warning);
                if (_att is not { IsConnected: true })
                {
                    throw new InvalidOperationException($"BLE link lost after init step {i + 1}/{seq.Count} ({command:X2}:{sub:X2}).", e);
                }
                if (++consecutiveFailures >= 3)
                {
                    throw new InvalidOperationException($"BLE init aborted after {consecutiveFailures} consecutive failures.", e);
                }
            }
        }
    }

    public async Task PairHostAsync(byte[] hostMac, CancellationToken ct)
    {
        Log("Host pairing (0x15 MAC + LTK)...", LogLevel.Info);
        await SendCommandAsync(0x15, 0x01, Ns2Protocol.BuildPairSetMac(hostMac), ct);
        await SendCommandAsync(0x15, 0x04, Ns2Protocol.PairLtk1, ct);
        await SendCommandAsync(0x15, 0x02, Ns2Protocol.PairLtk2, ct);
        await SendCommandAsync(0x15, 0x03, new byte[] { 0x00 }, ct);
        Log("Host pairing complete.", LogLevel.Info);
    }

    public Task<byte[]> SendCommandAsync(byte command, byte subcommand, ReadOnlyMemory<byte> data, CancellationToken ct)
        => SendCommandAsync(command, subcommand, data, CommandTimeoutMs, ct);

    private async Task<byte[]> SendCommandAsync(byte command, byte subcommand, ReadOnlyMemory<byte> data, int timeoutMs, CancellationToken ct)
    {
        var att = _att;
        if (att is not { IsConnected: true })
        {
            throw new InvalidOperationException("BLE ATT transport not connected.");
        }
        await _commandLock.WaitAsync(ct);
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref _pendingCommand, new PendingCommand(command, subcommand, tcs));

        try
        {
            var frame = Ns2Protocol.BuildCommand(command, subcommand, data.Span, usb: false);
            if (!att.WriteCommand(_commandHandle, frame))
            {
                throw new InvalidOperationException($"Command {command:X2}:{subcommand:X2} write failed.");
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            await using (timeoutCts.Token.Register(() => tcs.TrySetCanceled()))
            {
                return await tcs.Task;
            }
        }
        finally
        {
            Volatile.Write(ref _pendingCommand, null);
            _commandLock.Release();
        }
    }

    public async Task<byte[]> ReadMemoryAsync(int length, uint address, CancellationToken ct)
    {
        var response = await SendCommandAsync(0x02, 0x04, Ns2Protocol.BuildReadMemory(length, address), ct);
        var payload = response.Length > 8 ? response[8..] : [];
        if (!Ns2Protocol.TryParseReadMemoryReply(payload, length, address, out var data))
        {
            throw new InvalidOperationException($"read_memory reply mismatch at 0x{address:X6}.");
        }
        return data.ToArray();
    }

    public void SetRumble(bool on)
    {
        lock (_rumbleStateLock)
        {
            _useHdRumble = false;
            _rumbleOn = on;
        }
        if (on)
        {
            Volatile.Write(ref _silenceCount, 0);
            try { _rumbleWake.Release(); } catch (SemaphoreFullException) { }
        }
    }

    public void SetHdRumble(SwitchHdRumbleStereo stereo)
    {
        var active = !stereo.IsSilent;
        lock (_rumbleStateLock)
        {
            _useHdRumble = true;
            _latestHdRumble = stereo;
            _rumbleOn = active;
        }
        if (active)
        {
            Volatile.Write(ref _silenceCount, 0);
            try { _rumbleWake.Release(); } catch (SemaphoreFullException) { }
        }
    }

    private async Task RunRumbleLoopAsync(ushort handle, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!_rumbleOn && Volatile.Read(ref _silenceCount) >= 3)
                {
                    await _rumbleWake.WaitAsync(ct).ConfigureAwait(false);
                    continue;
                }

                bool active;
                bool useHd;
                SwitchHdRumbleStereo hd;
                lock (_rumbleStateLock)
                {
                    active = _rumbleOn;
                    useHd = _useHdRumble;
                    hd = _latestHdRumble;
                }

                if (!active)
                {
                    if (Interlocked.Increment(ref _silenceCount) > 3) continue;
                }
                else
                {
                    Volatile.Write(ref _silenceCount, 0);
                }

                var payload = useHd
                    ? Ns2Protocol.BuildBleHdRumblePayload(_productId, _rumbleCounter++, active ? hd : SwitchHdRumbleStereo.Neutral)
                    : Ns2Protocol.BuildBleRumblePayload(_productId, _rumbleCounter++, active);
                _att?.WriteCommand(handle, payload);
                var delayMs = Environment.TickCount64 - Volatile.Read(ref _lastAudioWriteTicks) < 200 ? 30 : 15;
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch { await Task.Delay(15, ct).ConfigureAwait(false); }
        }
    }

    public async Task SetPlayerLedAsync(int padId, CancellationToken ct)
        => await SendCommandAsync(0x09, 0x07, Ns2Protocol.BuildPlayerLedCommand(padId), ct);

    public Task<bool> WriteBleAudioCommandAsync(byte[] payload, CancellationToken ct)
    {
        if (_att == null || _audioCommandHandle == 0 || _disposed || ct.IsCancellationRequested)
        {
            return Task.FromResult(false);
        }

        if (_audioCommandWriteNoResp)
        {
            return Task.FromResult(_att.WriteCommand(_audioCommandHandle, payload));
        }

        return WriteBleAudioCommandWithResponseAsync(payload, ct);
    }

    private async Task<bool> WriteBleAudioCommandWithResponseAsync(byte[] payload, CancellationToken ct)
    {
        if (_att == null || _audioCommandHandle == 0) return false;
        try
        {
            await _att.WriteRequestAsync(_audioCommandHandle, payload, ct);
            return true;
        }
        catch { return false; }
    }

    public Task<bool> WriteBleAudioOutputAsync(byte[] payload, CancellationToken ct)
    {
        if (_att == null || _audioOutputHandle == 0) return Task.FromResult(false);
        Volatile.Write(ref _lastAudioWriteTicks, Environment.TickCount64);
        return Task.FromResult(_att.WriteCommand(_audioOutputHandle, payload));
    }

    public Task ReinitializeUsbAudioAsync(CancellationToken ct) => Task.CompletedTask;

    public Task StopAsync()
    {
        _rumbleCts?.Cancel();
        _att?.Dispose();
        _att = null;
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _rumbleCts?.Cancel();
        _att?.Dispose();
        _commandLock.Dispose();
        _rumbleWake.Dispose();
    }
}

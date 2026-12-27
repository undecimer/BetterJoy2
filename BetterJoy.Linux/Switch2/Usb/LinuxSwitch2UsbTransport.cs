using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using BetterJoy.Controller.Switch2;
using BetterJoy.Hardware.Data;
using BetterJoy.HIDApi;
using BetterJoy.Logging;

namespace BetterJoy.Linux.Switch2.Usb;

/// <summary>
/// Linux USB-C transport for Nintendo Switch 2 controllers (Pro 2, NSO GameCube).
/// Input reports arrive via libhidapi-hidraw; the vendor command channel runs over
/// libusb-1.0 bulk endpoints with automatic HID output-report fallback.
/// </summary>
public sealed class LinuxSwitch2UsbTransport : ISwitch2Transport
{
    private const int CommandTimeoutMs = 2000;
    private const byte OutputReportIdPro2 = 0x02;
    private const byte OutputReportIdGameCube = 0x03;
    private const int OutputReportBodySize = 0x2A;

    private readonly ILogger? _logger;
    private readonly Device? _device;
    private readonly ushort _productId;
    private readonly bool _directLibUsbMode;
    private readonly LibUsbNative.Switch2UsbDeviceInfo _directUsbInfo;
    private readonly SemaphoreSlim _commandLock = new(1, 1);
    private readonly ConcurrentDictionary<byte, TaskCompletionSource<byte[]>> _pendingCommands = new();
    private readonly object _hidWriteLock = new();

    private IntPtr _usbCtx;
    private IntPtr _usbHandle;
    private int _claimedInterface = -1;
    private int _claimedHidInterface = -1;
    private byte _intIn;
    private byte _intOut;
    private byte _bulkOut;
    private byte _bulkIn;
    private bool _useHidCommands;

    private Thread? _inputThread;
    private Thread? _replyThread;
    private CancellationTokenSource? _cts;
    private int _rumbleCounter;
    private volatile bool _headsetConnected;
    private bool _disposed;

    public ushort ProductId => _productId;
    public byte[] Mac { get; } = [];
    public bool IsUsb => true;
    public bool SupportsBleAudio => false;
    public bool HasHeadsetJackDetect => true;
    public bool IsHeadsetConnected => _headsetConnected;

    public event EventHandler<byte[]>? InputReportReceived;
    public event EventHandler? LinkDropped;
    public event EventHandler<bool>? HeadsetStateChanged;

    public LinuxSwitch2UsbTransport(Device device, ushort productId, ILogger? logger)
    {
        _device = device;
        _productId = productId;
        _logger = logger;
    }

    internal LinuxSwitch2UsbTransport(LibUsbNative.Switch2UsbDeviceInfo usbInfo, ILogger? logger)
    {
        _device = null;
        _productId = usbInfo.ProductId;
        _directLibUsbMode = true;
        _directUsbInfo = usbInfo;
        _logger = logger;
    }

    private void Log(string msg, LogLevel level = LogLevel.Debug) => _logger?.Log($"[LinuxUSB] {msg}", level);

    public async Task ConnectAsync(CancellationToken ct)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        if (_directLibUsbMode)
        {
            OpenDirectLibUsb();
        }

        if (_productId == Ns2Protocol.PidGameCubeNso)
        {
            if (!_directLibUsbMode)
            {
                TryOpenCommandInterface(requireBulkIn: false);
            }
            _useHidCommands = _usbHandle == IntPtr.Zero || _bulkOut == 0;
            if (_useHidCommands)
            {
                Log("libusb vendor interface unavailable; using HID output-report fallback.");
            }

            foreach (var frame in Ns2Protocol.GetGameCubeUsbInitSequence())
            {
                WriteCommandFrame(frame);
                await Task.Delay(20, ct);
            }
        }
        else if (_productId == Ns2Protocol.PidPro2)
        {
            if (!_directLibUsbMode)
            {
                TryOpenCommandInterface(requireBulkIn: true);
            }
            _useHidCommands = _usbHandle == IntPtr.Zero || _bulkOut == 0 || _bulkIn == 0;
            if (_useHidCommands)
            {
                Log("libusb vendor interface unavailable; using HID output-report fallback.");
            }
            else
            {
                _replyThread = new Thread(() => ReadCommandReplies(_cts.Token))
                {
                    IsBackground = true,
                    Name = "ns2-usb-reply"
                };
                _replyThread.Start();
            }

            var seq = Ns2Protocol.GetPro2UsbInitSequence();
            var consecutiveFailures = 0;
            for (var i = 0; i < seq.Count; i++)
            {
                var (command, sub, data) = seq[i];
                Log($"Init {i + 1}/{seq.Count}: cmd {command:X2}:{sub:X2}");
                try
                {
                    await SendCommandAsync(command, sub, data, ct);
                    consecutiveFailures = 0;
                }
                catch (Exception e)
                {
                    Log($"Init step {i + 1}/{seq.Count} ({command:X2}:{sub:X2}) failed: {e.Message}", LogLevel.Warning);
                    if (++consecutiveFailures >= 3)
                    {
                        throw new InvalidOperationException(
                            $"Pro 2 USB init aborted after {consecutiveFailures} consecutive failures.", e);
                    }
                }
            }

            await ReinitializeUsbAudioAsync(ct);
        }

        _inputThread = new Thread(() => ReadInputLoop(_cts.Token))
        {
            IsBackground = true,
            Name = "ns2-usb-input"
        };
        _inputThread.Start();
        Log("Switch 2 USB link ready.");
    }

    private void OpenDirectLibUsb()
    {
        if (LibUsbNative.Init(out _usbCtx) != 0)
        {
            _usbCtx = IntPtr.Zero;
            throw new InvalidOperationException("libusb_init failed.");
        }

        var handle = LibUsbNative.OpenDeviceByBusAddress(_usbCtx, _directUsbInfo.BusNumber, _directUsbInfo.DeviceAddress);
        if (handle == IntPtr.Zero)
        {
            CloseUsb();
            throw new InvalidOperationException(
                $"libusb open failed for usb://{_directUsbInfo.SysfsName} (bus {_directUsbInfo.BusNumber} dev {_directUsbInfo.DeviceAddress}) — check udev rules.");
        }

        try
        {
            _ = LibUsbNative.SetAutoDetachKernelDriver(handle, 1);

            // Detach usbhid from Interface 0 so raw /dev/hidraw*, /dev/input/event*, and /dev/input/js* vanish
            // from Wine/Proton/Steam while BetterJoy2 owns the controller (audio interfaces 2 & 3 remain untouched).
            var claimHid = LibUsbNative.ClaimInterface(handle, _directUsbInfo.HidInterfaceNumber);
            if (claimHid != 0)
            {
                throw new InvalidOperationException(
                    $"libusb_claim_interface({_directUsbInfo.HidInterfaceNumber}) failed ({claimHid}) on usb://{_directUsbInfo.SysfsName}.");
            }

            _usbHandle = handle;
            _claimedHidInterface = _directUsbInfo.HidInterfaceNumber;
            _intIn = _directUsbInfo.InterruptInEndpoint;
            _intOut = _directUsbInfo.InterruptOutEndpoint;
            Log($"HidHide (libusb): detached kernel usbhid from interface {_claimedHidInterface} (usb://{_directUsbInfo.SysfsName}) — physical controller hidden from Wine/Proton/Steam.", LogLevel.Info);

            if (_directUsbInfo.VendorInterfaceNumber >= 0 && _directUsbInfo.BulkOutEndpoint != 0 &&
                (_productId != Ns2Protocol.PidPro2 || _directUsbInfo.BulkInEndpoint != 0))
            {
                var claimVendor = LibUsbNative.ClaimInterface(handle, _directUsbInfo.VendorInterfaceNumber);
                if (claimVendor == 0)
                {
                    _claimedInterface = _directUsbInfo.VendorInterfaceNumber;
                    _bulkOut = _directUsbInfo.BulkOutEndpoint;
                    _bulkIn = _directUsbInfo.BulkInEndpoint;
                    Log($"Claimed vendor interface {_claimedInterface} (OUT=0x{_bulkOut:X2}, IN=0x{_bulkIn:X2}).", LogLevel.Info);
                }
                else
                {
                    Log($"libusb_claim_interface({_directUsbInfo.VendorInterfaceNumber}) failed ({claimVendor}); using HID output-report fallback.", LogLevel.Warning);
                }
            }
        }
        catch
        {
            if (_usbHandle == IntPtr.Zero)
            {
                LibUsbNative.Close(handle);
            }
            CloseUsb();
            throw;
        }
    }

    private void TryOpenCommandInterface(bool requireBulkIn)
    {
        try
        {
            var endpoints = LibUsbNative.FindVendorBulkEndpoints(Ns2Protocol.VendorId, _productId, requireBulkIn);
            if (endpoints == null)
            {
                return;
            }

            if (LibUsbNative.Init(out _usbCtx) != 0)
            {
                _usbCtx = IntPtr.Zero;
                return;
            }

            var handle = LibUsbNative.OpenDeviceWithVidPid(_usbCtx, Ns2Protocol.VendorId, _productId);
            if (handle == IntPtr.Zero)
            {
                Log($"libusb_open_device_with_vid_pid({Ns2Protocol.VendorId:X4}:{_productId:X4}) failed (check udev rules).");
                CloseUsb();
                return;
            }

            _ = LibUsbNative.SetAutoDetachKernelDriver(handle, 1);
            var claim = LibUsbNative.ClaimInterface(handle, endpoints.Value.InterfaceNumber);
            if (claim != 0)
            {
                Log($"libusb_claim_interface({endpoints.Value.InterfaceNumber}) failed ({claim}).");
                LibUsbNative.Close(handle);
                CloseUsb();
                return;
            }

            _usbHandle = handle;
            _claimedInterface = endpoints.Value.InterfaceNumber;
            _bulkOut = endpoints.Value.BulkOutEndpoint;
            _bulkIn = endpoints.Value.BulkInEndpoint;
            Log($"Claimed vendor interface {_claimedInterface} (OUT=0x{_bulkOut:X2}, IN=0x{_bulkIn:X2}).", LogLevel.Info);
        }
        catch (Exception e)
        {
            Log($"libusb open failed: {e.Message}");
            CloseUsb();
        }
    }

    private void WriteCommandFrame(byte[] frame)
    {
        if (!_useHidCommands && _usbHandle != IntPtr.Zero && _bulkOut != 0)
        {
            var ret = LibUsbNative.BulkTransfer(
                _usbHandle,
                _bulkOut,
                ref MemoryMarshal.GetArrayDataReference(frame),
                frame.Length,
                out var transferred,
                CommandTimeoutMs);

            if (ret != 0 || transferred != frame.Length)
            {
                throw new InvalidOperationException($"libusb bulk OUT failed (ret={ret}, transferred={transferred}/{frame.Length}).");
            }
            return;
        }

        var report = new byte[1 + OutputReportBodySize];
        report[0] = _productId == Ns2Protocol.PidGameCubeNso ? OutputReportIdGameCube : OutputReportIdPro2;
        frame.CopyTo(report.AsSpan(1));
        WriteHidReport(report);
    }

    private void WriteHidReport(byte[] report)
    {
        lock (_hidWriteLock)
        {
            if (_disposed) return;

            if (_directLibUsbMode)
            {
                if (_usbHandle == IntPtr.Zero) return;
                if (_intOut != 0)
                {
                    var ret = LibUsbNative.InterruptTransfer(
                        _usbHandle,
                        _intOut,
                        ref MemoryMarshal.GetArrayDataReference(report),
                        report.Length,
                        out _,
                        250);
                    if (ret != 0)
                    {
                        throw new InvalidOperationException($"libusb interrupt OUT failed (ret={ret}).");
                    }
                }
                else
                {
                    // HID SET_REPORT (bmRequestType=0x21, bRequest=0x09, wValue=Output(0x02)|reportId, wIndex=hidIface)
                    var wValue = (ushort)(0x0200 | report[0]);
                    var ret = LibUsbNative.ControlTransfer(
                        _usbHandle,
                        0x21,
                        0x09,
                        wValue,
                        (ushort)_claimedHidInterface,
                        ref MemoryMarshal.GetArrayDataReference(report),
                        (ushort)report.Length,
                        250);
                    if (ret < 0)
                    {
                        throw new InvalidOperationException($"libusb control SET_REPORT failed (ret={ret}).");
                    }
                }
                return;
            }

            if (_device is not { IsValid: true }) return;
            if (_device.Write(report, report.Length) <= 0)
            {
                throw new InvalidOperationException("HID output-report write failed.");
            }
        }
    }

    private void ReadInputLoop(CancellationToken ct)
    {
        var buf = new byte[512];
        while (!ct.IsCancellationRequested)
        {
            int read;
            if (_directLibUsbMode)
            {
                if (_usbHandle == IntPtr.Zero || _intIn == 0) break;
                var ret = LibUsbNative.InterruptTransfer(
                    _usbHandle,
                    _intIn,
                    ref MemoryMarshal.GetArrayDataReference(buf),
                    buf.Length,
                    out var transferred,
                    100);
                if (ret == -7 /* LIBUSB_ERROR_TIMEOUT */) continue;
                if (ret != 0)
                {
                    if (!ct.IsCancellationRequested)
                    {
                        Log($"libusb interrupt IN failed ({ret}).");
                    }
                    break;
                }
                read = transferred;
            }
            else
            {
                try
                {
                    if (_device is not { IsValid: true }) break;
                    read = _device.ReadTimeout(buf, buf.Length, 100);
                }
                catch (Exception e)
                {
                    Log($"HID read failed: {e.Message}");
                    break;
                }
            }

            if (read <= 0) continue;

            var report = buf.AsSpan(0, read).ToArray();
            if (report[0] is 0x21 or 0x02)
            {
                if (_pendingCommands.TryGetValue(report[0], out var tcs))
                {
                    tcs.TrySetResult(report);
                }
                continue;
            }

            if (Ns2Protocol.TryDecodeLegacyReport(report, out var legacy))
            {
                InputReportReceived?.Invoke(this, WrapNormalized(legacy));
                continue;
            }

            var payload = report.Length > Ns2Protocol.StandardReportLen && report[0] is 0x05 or 0x09 or 0x0A or 0x01 or 0x30 or 0x31 or 0xA1
                ? report[1..]
                : report;

            if (_productId == Ns2Protocol.PidPro2 && payload.Length >= 8)
            {
                var plugged = (BitConverter.ToUInt32(payload, 4) & Ns2Protocol.BtnHeadset) != 0;
                if (_headsetConnected != plugged)
                {
                    _headsetConnected = plugged;
                    Log($"3.5mm headset {(plugged ? "connected" : "disconnected")}.", LogLevel.Info);
                    HeadsetStateChanged?.Invoke(this, plugged);
                }
            }

            InputReportReceived?.Invoke(this, payload);
        }

        if (!ct.IsCancellationRequested)
        {
            LinkDropped?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ReadCommandReplies(CancellationToken ct)
    {
        var buf = new byte[512];
        while (!ct.IsCancellationRequested && _usbHandle != IntPtr.Zero && _bulkIn != 0)
        {
            var ret = LibUsbNative.BulkTransfer(
                _usbHandle,
                _bulkIn,
                ref MemoryMarshal.GetArrayDataReference(buf),
                buf.Length,
                out var transferred,
                250);

            if (ret == -7 /* LIBUSB_ERROR_TIMEOUT */) continue;
            if (ret != 0)
            {
                if (!ct.IsCancellationRequested)
                {
                    Log($"libusb bulk IN failed ({ret}).");
                }
                break;
            }

            if (transferred >= 8 && buf[1] == 0x01 && buf[5] is 0xF8 or 0x78)
            {
                if (_pendingCommands.TryGetValue(buf[0], out var tcs))
                {
                    tcs.TrySetResult(buf.AsSpan(0, transferred).ToArray());
                }
            }
        }
    }

    private static byte[] WrapNormalized(in Ns2Protocol.Ns2Input input)
    {
        var report = new byte[Ns2Protocol.StandardReportLen];
        BitConverter.TryWriteBytes(report.AsSpan(4, 4), input.Buttons);
        report[10] = (byte)input.LeftX;
        report[11] = (byte)((input.LeftX >> 8) | ((input.LeftY & 0x0F) << 4));
        report[12] = (byte)(input.LeftY >> 4);
        report[13] = (byte)input.RightX;
        report[14] = (byte)((input.RightX >> 8) | ((input.RightY & 0x0F) << 4));
        report[15] = (byte)(input.RightY >> 4);
        BitConverter.TryWriteBytes(report.AsSpan(48, 2), input.AccelX);
        BitConverter.TryWriteBytes(report.AsSpan(50, 2), input.AccelY);
        BitConverter.TryWriteBytes(report.AsSpan(52, 2), input.AccelZ);
        BitConverter.TryWriteBytes(report.AsSpan(54, 2), input.GyroX);
        BitConverter.TryWriteBytes(report.AsSpan(56, 2), input.GyroY);
        BitConverter.TryWriteBytes(report.AsSpan(58, 2), input.GyroZ);
        return report;
    }

    public Task PairHostAsync(byte[] hostMac, CancellationToken ct) => Task.CompletedTask;

    public async Task<byte[]> SendCommandAsync(byte command, byte subcommand, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        if (_useHidCommands)
        {
            await _commandLock.WaitAsync(ct);
            try
            {
                var frame = Ns2Protocol.BuildCommand(command, subcommand, data.Span, usb: true);
                WriteCommandFrame(frame);
                await Task.Delay(20, ct);
                return [];
            }
            finally
            {
                _commandLock.Release();
            }
        }

        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingCommands[command] = tcs;
        try
        {
            await _commandLock.WaitAsync(ct);
            var frame = Ns2Protocol.BuildCommand(command, subcommand, data.Span, usb: true);
            WriteCommandFrame(frame);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(CommandTimeoutMs);
            await using (timeoutCts.Token.Register(() => tcs.TrySetCanceled()))
            {
                return await tcs.Task;
            }
        }
        finally
        {
            _commandLock.Release();
            _pendingCommands.TryRemove(command, out _);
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

    public void SetRumble(bool on) => _ = SendRumbleAsync(on);

    public void SetHdRumble(SwitchHdRumbleStereo stereo) => _ = SendHdRumbleAsync(stereo);

    private async Task SendHdRumbleAsync(SwitchHdRumbleStereo stereo)
    {
        try
        {
            var ct = _cts?.Token ?? CancellationToken.None;
            var counter = Interlocked.Increment(ref _rumbleCounter);
            if (_productId == Ns2Protocol.PidGameCubeNso)
            {
                var on = !stereo.IsSilent;
                if (!_useHidCommands && _usbHandle != IntPtr.Zero)
                {
                    await SendCommandAsync(0x0A, 0x02, new byte[] { on ? (byte)0x01 : (byte)0x00, 0x00, 0x00, 0x00 }, ct).ConfigureAwait(false);
                }
                else
                {
                    WriteHidReport(Ns2Protocol.BuildUsbGameCubeRumbleReport(counter, on));
                }
            }
            else
            {
                WriteHidReport(Ns2Protocol.BuildUsbPro2HdRumbleReport(counter, stereo));
            }
        }
        catch (Exception e)
        {
            Log($"HD Rumble write failed: {e.Message}");
        }
    }

    private async Task SendRumbleAsync(bool on)
    {
        try
        {
            var ct = _cts?.Token ?? CancellationToken.None;
            var counter = Interlocked.Increment(ref _rumbleCounter);
            if (_productId == Ns2Protocol.PidGameCubeNso)
            {
                if (!_useHidCommands && _usbHandle != IntPtr.Zero)
                {
                    await SendCommandAsync(0x0A, 0x02, new byte[] { on ? (byte)0x01 : (byte)0x00, 0x00, 0x00, 0x00 }, ct);
                }
                else
                {
                    WriteHidReport(Ns2Protocol.BuildUsbGameCubeRumbleReport(counter, on));
                }
            }
            else
            {
                WriteHidReport(Ns2Protocol.BuildUsbPro2RumbleReport(counter, on));
            }
        }
        catch (Exception e)
        {
            Log($"Rumble write failed: {e.Message}");
        }
    }

    public async Task SetPlayerLedAsync(int padId, CancellationToken ct)
        => await SendCommandAsync(0x09, 0x07, Ns2Protocol.BuildPlayerLedCommand(padId), ct);

    public async Task ReinitializeUsbAudioAsync(CancellationToken ct)
    {
        var hidReady = _directLibUsbMode ? _usbHandle != IntPtr.Zero : _device is { IsValid: true };
        if (_disposed || _productId != Ns2Protocol.PidPro2 || (_useHidCommands && !hidReady) || (!_useHidCommands && _usbHandle == IntPtr.Zero))
        {
            return;
        }

        foreach (var (command, sub, data) in Ns2Protocol.GetPro2UsbAudioInitSequence())
        {
            try
            {
                await SendCommandAsync(command, sub, data, ct);
                Log($"Audio init cmd {command:X2}:{sub:X2} ok.");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                Log($"Audio init cmd {command:X2}:{sub:X2} skipped ({e.Message}).");
            }
        }
    }

    public Task<bool> WriteBleAudioCommandAsync(byte[] payload, CancellationToken ct) => Task.FromResult(false);
    public Task<bool> WriteBleAudioOutputAsync(byte[] payload, CancellationToken ct) => Task.FromResult(false);

    public Task StopAsync()
    {
        _cts?.Cancel();
        _inputThread?.Join(500);
        _replyThread?.Join(500);
        CloseUsb();
        return Task.CompletedTask;
    }

    private void CloseUsb()
    {
        if (_usbHandle != IntPtr.Zero)
        {
            if (_claimedInterface >= 0)
            {
                try { _ = LibUsbNative.ReleaseInterface(_usbHandle, _claimedInterface); } catch { }
                _claimedInterface = -1;
            }
            if (_claimedHidInterface >= 0)
            {
                try { _ = LibUsbNative.ReleaseInterface(_usbHandle, _claimedHidInterface); } catch { }
                _claimedHidInterface = -1;
            }
            try { LibUsbNative.Close(_usbHandle); } catch { }
            _usbHandle = IntPtr.Zero;
        }

        if (_usbCtx != IntPtr.Zero)
        {
            try { LibUsbNative.Exit(_usbCtx); } catch { }
            _usbCtx = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts?.Cancel();
        CloseUsb();
        if (!_directLibUsbMode)
        {
            _device?.Dispose();
        }
        _commandLock.Dispose();
    }
}

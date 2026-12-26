using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BetterJoy.Hardware.Data;
using BetterJoy.Logging;
using Viiper.Client;
using Viiper.Client.Devices.Ns2pro;

namespace BetterJoy.Controller.Mapping.Viiper;

/// <summary>
/// Virtual Nintendo Switch 2 Pro Controller (ns2pro) backed by VIIPER + usbip-win2 / vhci-hcd.
/// Exposes native Nintendo glyphs, 6-axis IMU, back paddles, Chat button, and stereo HD Rumble 2.
/// </summary>
public sealed class ViiperOutputControllerSwitchPro : IOutputControllerSwitchPro, IDisposable
{
    private readonly ushort? _vendorId;
    private readonly ushort? _productId;
    private readonly ILogger? _logger;
    private readonly object _lock = new();

    private ViiperDevice? _device;
    private CancellationTokenSource? _readCts;
    private uint _busId;
    private string? _devId;
    private volatile bool _connected;
    private bool _disposed;

    public event Action<SwitchProFeedbackEventArgs>? FeedbackReceived;

    public ViiperOutputControllerSwitchPro(ushort? vendorId = null, ushort? productId = null, ILogger? logger = null)
    {
        _vendorId = vendorId;
        _productId = productId;
        _logger = logger;
    }

    public bool IsConnected() => _connected;

    public void Connect()
    {
        lock (_lock)
        {
            if (_connected) return;

            var (dev, busId, devId) = Task.Run(() =>
                ViiperConnectionHub.CreateAndAttachAsync("ns2pro", _vendorId, _productId, _logger))
                .GetAwaiter()
                .GetResult();

            var readCts = new CancellationTokenSource();
            var ct = readCts.Token;
            dev.OnOutput = stream => HandleOutputAsync(stream, ct);
            dev.OnDisconnect = () => _connected = false;

            _readCts = readCts;
            _device = dev;
            _busId = busId;
            _devId = devId;
            _connected = true;
        }
    }

    public void Disconnect()
    {
        ViiperDevice? dev;
        CancellationTokenSource? readCts;
        uint busId;
        string? devId;

        lock (_lock)
        {
            if (!_connected && _device == null) return;
            _connected = false;
            dev = _device;
            readCts = _readCts;
            busId = _busId;
            devId = _devId;
            _device = null;
            _readCts = null;
            _devId = null;
        }

        // Cancel async output wait FIRST so ViiperDevice.ReadLoopAsync exits
        // immediately instead of blocking forever in synchronous recv().
        try { readCts?.Cancel(); } catch { }

        if (!string.IsNullOrEmpty(devId))
        {
            try
            {
                Task.Run(() => ViiperConnectionHub.RemoveDeviceAsync(busId, devId)).Wait(500);
            }
            catch { }
        }

        if (dev != null)
        {
            var disposeTask = Task.Run(() =>
            {
                try { dev.Dispose(); } catch { }
            });
            try { disposeTask.Wait(500); } catch { }
        }

        try { readCts?.Dispose(); } catch { }
    }

    public bool UpdateInput(OutputControllerSwitchProInputState s)
    {
        var dev = Volatile.Read(ref _device);
        if (!_connected || dev == null)
        {
            return false;
        }

        uint buttons = 0;
        if (s.B) buttons |= (uint)Button.B;
        if (s.A) buttons |= (uint)Button.A;
        if (s.Y) buttons |= (uint)Button.Y;
        if (s.X) buttons |= (uint)Button.X;
        if (s.R) buttons |= (uint)Button.R;
        if (s.ZR) buttons |= (uint)Button.ZR;
        if (s.Plus) buttons |= (uint)Button.Plus;
        if (s.StickRight) buttons |= (uint)Button.RightStick;
        if (s.DpadDown) buttons |= (uint)Button.Down;
        if (s.DpadRight) buttons |= (uint)Button.Right;
        if (s.DpadLeft) buttons |= (uint)Button.Left;
        if (s.DpadUp) buttons |= (uint)Button.Up;
        if (s.L) buttons |= (uint)Button.L;
        if (s.ZL) buttons |= (uint)Button.ZL;
        if (s.Minus) buttons |= (uint)Button.Minus;
        if (s.StickLeft) buttons |= (uint)Button.LeftStick;
        if (s.Home) buttons |= (uint)Button.Home;
        if (s.Capture) buttons |= (uint)Button.Capture;
        if (s.GR) buttons |= (uint)Button.GR;
        if (s.GL) buttons |= (uint)Button.GL;
        if (s.Chat) buttons |= (uint)Button.C;

        var payload = new Ns2proInput
        {
            Buttons = buttons,
            Lx = s.LeftX,
            Ly = s.LeftY,
            Rx = s.RightX,
            Ry = s.RightY,
            Accelx = s.AccelX,
            Accely = s.AccelY,
            Accelz = s.AccelZ,
            Gyrox = s.GyroX,
            Gyroy = s.GyroY,
            Gyroz = s.GyroZ
        };

        _ = SendPayloadSafeAsync(dev, payload);
        return true;
    }

    private static async Task SendPayloadSafeAsync(ViiperDevice dev, Ns2proInput payload)
    {
        try
        {
            await dev.SendAsync(payload, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Ignore transient/disconnect write errors
        }
    }

    private async Task HandleOutputAsync(Stream stream, CancellationToken ct)
    {
        var firstByte = new byte[1];
        var read = await stream.ReadAsync(firstByte.AsMemory(), ct).ConfigureAwait(false);
        if (read == 0)
        {
            throw new EndOfStreamException("VIIPER Switch Pro output stream closed.");
        }

        try
        {
            if (stream.CanTimeout)
            {
                stream.ReadTimeout = 500;
            }
            using var prefixed = new PrefixedReadStream(firstByte[0], stream);
            using var reader = new BinaryReader(prefixed, System.Text.Encoding.UTF8, leaveOpen: true);
            var output = Ns2proOutput.Read(reader);
            var rumble = SwitchHdRumbleStereo.Neutral;
            if ((output.Flags & (byte)Output.FlagRumble) != 0)
            {
                var left = output.Leftrumble is { Length: >= 6 }
                    ? SwitchHdRumbleCodec.DecodeSwitch2MotorBlock(output.Leftrumble)
                    : SwitchHdRumbleFrame.Neutral;
                var right = output.Rightrumble is { Length: >= 6 }
                    ? SwitchHdRumbleCodec.DecodeSwitch2MotorBlock(output.Rightrumble)
                    : SwitchHdRumbleFrame.Neutral;
                rumble = new SwitchHdRumbleStereo(left, right);
            }

            byte? ledMask = (output.Flags & (byte)Output.FlagLED) != 0 ? output.Playerledmask : null;
            FeedbackReceived?.Invoke(new SwitchProFeedbackEventArgs(rumble, ledMask));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Ignore truncated/shutdown output packets
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Disconnect();
    }
}

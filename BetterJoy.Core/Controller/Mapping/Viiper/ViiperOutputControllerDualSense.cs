using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BetterJoy.Logging;
using Viiper.Client;
using Viiper.Client.Devices.Dualsense;

namespace BetterJoy.Controller.Mapping.Viiper;

/// <summary>
/// Virtual Sony DualSense controller backed by VIIPER + usbip-win2 / vhci-hcd.
/// </summary>
public sealed class ViiperOutputControllerDualSense : IOutputControllerDualSense, IDisposable
{
    private readonly ushort? _vendorId;
    private readonly ushort? _productId;
    private readonly ILogger? _logger;
    private readonly object _lock = new();

    private ViiperDevice? _device;
    private uint _busId;
    private string? _devId;
    private volatile bool _connected;
    private bool _disposed;

    public event Action<RumbleFeedbackEventArgs>? FeedbackReceived;

    public ViiperOutputControllerDualSense(ushort? vendorId = null, ushort? productId = null, ILogger? logger = null)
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
                ViiperConnectionHub.CreateAndAttachAsync("dualsense", _vendorId, _productId, _logger))
                .GetAwaiter()
                .GetResult();

            dev.OnOutput = HandleOutputAsync;
            dev.OnDisconnect = () => _connected = false;

            _device = dev;
            _busId = busId;
            _devId = devId;
            _connected = true;
        }
    }

    public void Disconnect()
    {
        ViiperDevice? dev;
        uint busId;
        string? devId;

        lock (_lock)
        {
            if (!_connected && _device == null) return;
            _connected = false;
            dev = _device;
            busId = _busId;
            devId = _devId;
            _device = null;
            _devId = null;
        }

        try { dev?.Dispose(); } catch { }
        if (!string.IsNullOrEmpty(devId))
        {
            _ = ViiperConnectionHub.RemoveDeviceAsync(busId, devId);
        }
    }

    public bool UpdateInput(OutputControllerDualSenseInputState s)
    {
        var dev = Volatile.Read(ref _device);
        if (!_connected || dev == null)
        {
            return false;
        }

        uint buttons = 0;
        if (s.Square) buttons |= (uint)Button.Square;
        if (s.Cross) buttons |= (uint)Button.Cross;
        if (s.Circle) buttons |= (uint)Button.Circle;
        if (s.Triangle) buttons |= (uint)Button.Triangle;
        if (s.ShoulderLeft) buttons |= (uint)Button.L1;
        if (s.ShoulderRight) buttons |= (uint)Button.R1;
        if (s.TriggerLeft) buttons |= (uint)Button.L2;
        if (s.TriggerRight) buttons |= (uint)Button.R2;
        if (s.Create) buttons |= (uint)Button.Create;
        if (s.Options) buttons |= (uint)Button.Options;
        if (s.ThumbLeft) buttons |= (uint)Button.L3;
        if (s.ThumbRight) buttons |= (uint)Button.R3;
        if (s.Ps) buttons |= (uint)Button.PS;
        if (s.Touchpad) buttons |= (uint)Button.Touchpad;
        if (s.MicMute) buttons |= (uint)Button.MicMute;

        byte dpad = s.DPad switch
        {
            DpadDirection.North => (byte)D.PadUp,
            DpadDirection.Northeast => (byte)(D.PadUp | D.PadRight),
            DpadDirection.East => (byte)D.PadRight,
            DpadDirection.Southeast => (byte)(D.PadDown | D.PadRight),
            DpadDirection.South => (byte)D.PadDown,
            DpadDirection.Southwest => (byte)(D.PadDown | D.PadLeft),
            DpadDirection.West => (byte)D.PadLeft,
            DpadDirection.Northwest => (byte)(D.PadUp | D.PadLeft),
            _ => 0
        };

        var payload = new DualsenseInput
        {
            Sticklx = (sbyte)Math.Clamp(s.ThumbLeftX - 128, sbyte.MinValue, sbyte.MaxValue),
            Stickly = (sbyte)Math.Clamp(s.ThumbLeftY - 128, sbyte.MinValue, sbyte.MaxValue),
            Stickrx = (sbyte)Math.Clamp(s.ThumbRightX - 128, sbyte.MinValue, sbyte.MaxValue),
            Stickry = (sbyte)Math.Clamp(s.ThumbRightY - 128, sbyte.MinValue, sbyte.MaxValue),
            Triggerl2 = s.TriggerLeftValue,
            Triggerr2 = s.TriggerRightValue,
            Buttons = buttons,
            Dpad = dpad,
            Touch1active = 0,
            Touch1x = 0,
            Touch1y = 0,
            Touch2active = 0,
            Touch2x = 0,
            Touch2y = 0,
            Gyrox = s.GyroX,
            Gyroy = s.GyroY,
            Gyroz = s.GyroZ,
            Accelx = s.AccelX,
            Accely = s.AccelY,
            Accelz = s.AccelZ
        };

        _ = dev.SendAsync(payload, CancellationToken.None);
        return true;
    }

    private Task HandleOutputAsync(Stream stream)
    {
        try
        {
            using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            var output = DualsenseOutput.Read(reader);
            if ((output.Updateflags1 & (byte)Update.Flag1Rumble) != 0 ||
                (output.Updateflags3 & (byte)Update.Flag3ImprovedRumble) != 0)
            {
                FeedbackReceived?.Invoke(new RumbleFeedbackEventArgs(output.Rumblelarge, output.Rumblesmall));
            }
        }
        catch
        {
            // Ignore truncated/shutdown output packets
        }
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Disconnect();
    }
}

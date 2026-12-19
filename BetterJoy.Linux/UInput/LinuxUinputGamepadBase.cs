using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using BetterJoy.Controller.Mapping;
using static BetterJoy.Linux.UInput.LinuxUinputNative;

namespace BetterJoy.Linux.UInput;

/// <summary>
/// Shared /dev/uinput virtual gamepad implementation with Force Feedback rumble loop.
/// </summary>
public abstract class LinuxUinputGamepadBase : IDisposable
{
    private readonly string _deviceName;
    private readonly ushort _vendorId;
    private readonly ushort _productId;
    private readonly ushort _version;
    private readonly ushort _busType;
    private readonly string _phys;

    private readonly object _stateLock = new();
    private readonly Dictionary<ushort, int> _lastKeys = [];
    private readonly Dictionary<ushort, int> _lastAbs = [];
    private readonly ConcurrentDictionary<int, (ushort Strong, ushort Weak)> _effects = new();

    private int _fd = -1;
    private volatile bool _connected;
    private Thread? _ffThread;
    private bool _disposed;

    public event Action<RumbleFeedbackEventArgs>? FeedbackReceived;

    protected LinuxUinputGamepadBase(
        string deviceName,
        ushort vendorId,
        ushort productId,
        ushort version,
        ushort busType = BUS_USB,
        string? mac = null)
    {
        _deviceName = deviceName;
        _vendorId = vendorId;
        _productId = productId;
        _version = version;
        _busType = busType;
        _phys = string.IsNullOrWhiteSpace(mac) ? "betterjoy/virtual" : $"betterjoy/{mac}";
    }

    protected abstract void ConfigureCapabilities(int fd);

    public bool IsConnected() => _connected;

    public void Connect()
    {
        lock (_stateLock)
        {
            if (_connected)
            {
                return;
            }

            var fd = Open("/dev/uinput", O_RDWR | O_NONBLOCK);
            if (fd < 0)
            {
                var err = Marshal.GetLastPInvokeError();
                throw new InvalidOperationException(
                    $"Could not open /dev/uinput (errno {err}). Install udev rules (70-betterjoy.rules + 99-betterjoy-uinput.rules) or run 'betterjoy doctor'.");
            }

            try
            {
                ConfigureCapabilities(fd);
                SetPhys(fd, _phys);

                var setup = new UInputSetup
                {
                    Id = new InputId
                    {
                        BusType = _busType,
                        Vendor = _vendorId,
                        Product = _productId,
                        Version = _version
                    },
                    FfEffectsMax = 16
                };
                SetDeviceName(ref setup, _deviceName);

                if (IoctlRefSetup(fd, UI_DEV_SETUP, ref setup) < 0)
                {
                    throw new InvalidOperationException($"UI_DEV_SETUP failed (errno {Marshal.GetLastPInvokeError()}).");
                }

                if (IoctlInt(fd, UI_DEV_CREATE, 0) < 0)
                {
                    throw new InvalidOperationException($"UI_DEV_CREATE failed (errno {Marshal.GetLastPInvokeError()}).");
                }

                _fd = fd;
                _lastKeys.Clear();
                _lastAbs.Clear();
                _effects.Clear();
                _connected = true;

                _ffThread = new Thread(RunForceFeedbackLoop)
                {
                    IsBackground = true,
                    Name = $"uinput-ff-{_productId:X4}"
                };
                _ffThread.Start();
            }
            catch
            {
                _ = Close(fd);
                throw;
            }
        }
    }

    public void Disconnect()
    {
        Thread? ffThread;
        int fd;

        lock (_stateLock)
        {
            if (!_connected && _fd < 0)
            {
                return;
            }

            _connected = false;
            fd = _fd;
            _fd = -1;
            ffThread = _ffThread;
            _ffThread = null;
        }

        if (ffThread is { IsAlive: true } && ffThread != Thread.CurrentThread)
        {
            ffThread.Join(300);
        }

        if (fd >= 0)
        {
            try { _ = IoctlInt(fd, UI_DEV_DESTROY, 0); } catch { }
            try { _ = Close(fd); } catch { }
        }

        FeedbackReceived?.Invoke(new RumbleFeedbackEventArgs(0, 0));
    }

    protected bool EmitBatch(Action<List<InputEvent>> build)
    {
        lock (_stateLock)
        {
            if (!_connected || _fd < 0)
            {
                return false;
            }

            var events = new List<InputEvent>(24);
            build(events);
            if (events.Count == 0)
            {
                return false;
            }

            events.Add(MakeSyn());
            WriteEvents(_fd, CollectionsMarshal.AsSpan(events));
            return true;
        }
    }

    protected void EmitKeyIfChanged(List<InputEvent> events, ushort code, bool pressed)
    {
        var val = pressed ? 1 : 0;
        if (!_lastKeys.TryGetValue(code, out var prev) || prev != val)
        {
            _lastKeys[code] = val;
            events.Add(MakeEvent(EV_KEY, code, val));
        }
    }

    protected void EmitAbsIfChanged(List<InputEvent> events, ushort code, int value)
    {
        if (!_lastAbs.TryGetValue(code, out var prev) || prev != value)
        {
            _lastAbs[code] = value;
            events.Add(MakeEvent(EV_ABS, code, value));
        }
    }

    private unsafe void RunForceFeedbackLoop()
    {
        InputEvent ev;
        while (_connected)
        {
            var fd = Volatile.Read(ref _fd);
            if (fd < 0)
            {
                break;
            }

            var pfd = new PollFd { Fd = fd, Events = POLLIN };
            var pollRet = Poll(ref pfd, 1, 100);
            if (pollRet <= 0)
            {
                continue;
            }

            if ((pfd.Revents & (POLLERR | POLLHUP)) != 0)
            {
                break;
            }

            var readBytes = Read(fd, (IntPtr)(&ev), (nuint)sizeof(InputEvent));
            if (readBytes != sizeof(InputEvent))
            {
                continue;
            }

            try
            {
                HandleForceFeedbackEvent(fd, in ev);
            }
            catch
            {
                // Ignore transient errors during shutdown
            }
        }
    }

    private void HandleForceFeedbackEvent(int fd, in InputEvent ev)
    {
        if (ev.Type == EV_UINPUT && ev.Code == UI_FF_UPLOAD)
        {
            var upload = new UInputFfUpload { RequestId = (uint)ev.Value };
            if (IoctlRefFfUpload(fd, UI_BEGIN_FF_UPLOAD, ref upload) == 0)
            {
                if (upload.Effect.Type == FF_RUMBLE)
                {
                    _effects[upload.Effect.Id] = (
                        upload.Effect.Rumble.StrongMagnitude,
                        upload.Effect.Rumble.WeakMagnitude);
                }

                upload.Retval = 0;
                _ = IoctlRefFfUpload(fd, UI_END_FF_UPLOAD, ref upload);
            }
        }
        else if (ev.Type == EV_UINPUT && ev.Code == UI_FF_ERASE)
        {
            var erase = new UInputFfErase { RequestId = (uint)ev.Value };
            if (IoctlRefFfErase(fd, UI_BEGIN_FF_ERASE, ref erase) == 0)
            {
                _effects.TryRemove((int)erase.EffectId, out _);
                erase.Retval = 0;
                _ = IoctlRefFfErase(fd, UI_END_FF_ERASE, ref erase);
            }
        }
        else if (ev.Type == EV_FF)
        {
            if (ev.Value == 0)
            {
                FeedbackReceived?.Invoke(new RumbleFeedbackEventArgs(0, 0));
            }
            else if (_effects.TryGetValue(ev.Code, out var mag))
            {
                FeedbackReceived?.Invoke(new RumbleFeedbackEventArgs(
                    (byte)(mag.Strong >> 8),
                    (byte)(mag.Weak >> 8)));
            }
        }
    }

    public static short InvertLinuxYAxis(short value)
    {
        // Linux evdev uses -Y = up, +Y = down; ViGEm/BetterJoy uses +Y = up.
        return value == short.MinValue ? short.MaxValue : (short)(-value);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        Disconnect();
        GC.SuppressFinalize(this);
    }
}

using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using static BetterJoy.Linux.Uhid.LinuxUhidNative;

namespace BetterJoy.Linux.Uhid;

/// <summary>
/// Manages lifecycle, event loop, and report I/O for a single Linux /dev/uhid virtual HID device.
/// </summary>
public abstract class LinuxUhidDeviceBase : IDisposable
{
    private readonly string _deviceName;
    private readonly ushort _bus;
    private readonly uint _vendorId;
    private readonly uint _productId;
    private readonly uint _version;
    private readonly byte[] _macBytes;
    private readonly string _phys;
    private readonly string _uniq;

    private readonly object _lifecycleLock = new();
    private readonly object _writeLock = new();
    private int _fd = -1;
    private volatile bool _connected;
    private Thread? _eventThread;
    private bool _disposed;

    protected byte[] MacBytes => _macBytes;
    protected string Uniq => _uniq;
    protected string Phys => _phys;

    protected LinuxUhidDeviceBase(
        string deviceName,
        ushort bus,
        uint vendorId,
        uint productId,
        uint version,
        string? mac = null)
    {
        _deviceName = deviceName;
        _bus = bus;
        _vendorId = vendorId;
        _productId = productId;
        _version = version;
        _macBytes = ParseOrSynthesizeMac(mac, productId);
        _uniq = FormatMac(_macBytes);
        var cleanMac = _uniq.Replace(":", "", StringComparison.Ordinal);
        _phys = $"betterjoy/uhid/{cleanMac}";
    }

    protected abstract ReadOnlySpan<byte> ReportDescriptor { get; }

    protected virtual void OnDeviceStarted() { }

    protected virtual void OnDeviceOpened() { }

    protected virtual void OnOutputReport(ReadOnlySpan<byte> data, byte reportType) { }

    protected virtual bool TryHandleGetReport(byte reportNumber, byte reportType, Span<byte> dest, out int written)
    {
        written = 0;
        return false;
    }

    protected virtual ushort OnSetReport(byte reportNumber, byte reportType, ReadOnlySpan<byte> data) => 0;

    public bool IsConnected() => _connected;

    public void Connect()
    {
        lock (_lifecycleLock)
        {
            if (_connected)
            {
                return;
            }

            var fd = Open(DevicePath, O_RDWR | O_NONBLOCK | O_CLOEXEC);
            if (fd < 0)
            {
                var err = Marshal.GetLastPInvokeError();
                throw new InvalidOperationException(
                    $"Could not open /dev/uhid (errno {err}). Install udev rules (linux/install.sh) to grant /dev/uhid access.");
            }

            try
            {
                var createEvent = BuildCreate2Event(
                    _deviceName,
                    _phys,
                    _uniq,
                    _bus,
                    _vendorId,
                    _productId,
                    _version,
                    ReportDescriptor);

                if (!WriteBytes(fd, createEvent))
                {
                    throw new InvalidOperationException($"UHID_CREATE2 failed for {_deviceName} (errno {Marshal.GetLastPInvokeError()}).");
                }

                _fd = fd;
                _connected = true;

                _eventThread = new Thread(RunEventLoop)
                {
                    IsBackground = true,
                    Name = $"uhid-ev-{_productId:X4}"
                };
                _eventThread.Start();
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
        Thread? thread;
        int fd;

        lock (_lifecycleLock)
        {
            if (!_connected && _fd < 0)
            {
                return;
            }

            _connected = false;
            fd = _fd;
            _fd = -1;
            thread = _eventThread;
            _eventThread = null;
        }

        if (thread is { IsAlive: true } && thread != Thread.CurrentThread)
        {
            thread.Join(350);
        }

        if (fd >= 0)
        {
            lock (_writeLock)
            {
                try { _ = WriteDestroy(fd); } catch { }
                try { _ = Close(fd); } catch { }
            }
        }
    }

    protected bool SendInputReport(ReadOnlySpan<byte> report)
    {
        lock (_writeLock)
        {
            var fd = Volatile.Read(ref _fd);
            if (!_connected || fd < 0)
            {
                return false;
            }

            return WriteInput2(fd, report);
        }
    }

    private unsafe void RunEventLoop()
    {
        var eventBuf = new byte[UHID_EVENT_SIZE];
        var replyBuf = new byte[256];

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

            nint readBytes;
            fixed (byte* ptr = eventBuf)
            {
                readBytes = Read(fd, (IntPtr)ptr, (nuint)eventBuf.Length);
            }

            if (readBytes < 4)
            {
                continue;
            }

            try
            {
                var eventType = BitConverter.ToUInt32(eventBuf, 0);
                switch (eventType)
                {
                    case UHID_START:
                        OnDeviceStarted();
                        break;

                    case UHID_OPEN:
                        OnDeviceOpened();
                        break;

                    case UHID_OUTPUT:
                        if (readBytes >= 4103)
                        {
                            var size = Math.Min((int)BitConverter.ToUInt16(eventBuf, 4100), UHID_DATA_MAX);
                            var rtype = eventBuf[4102];
                            OnOutputReport(eventBuf.AsSpan(4, size), rtype);
                        }
                        break;

                    case UHID_GET_REPORT:
                        if (readBytes >= 10)
                        {
                            var id = BitConverter.ToUInt32(eventBuf, 4);
                            var rnum = eventBuf[8];
                            var rtype = eventBuf[9];
                            if (TryHandleGetReport(rnum, rtype, replyBuf, out var written))
                            {
                                lock (_writeLock)
                                {
                                    var curFd = Volatile.Read(ref _fd);
                                    if (curFd >= 0)
                                    {
                                        _ = WriteGetReportReply(curFd, id, 0, replyBuf.AsSpan(0, written));
                                    }
                                }
                            }
                            else
                            {
                                lock (_writeLock)
                                {
                                    var curFd = Volatile.Read(ref _fd);
                                    if (curFd >= 0)
                                    {
                                        _ = WriteGetReportReply(curFd, id, EIO, ReadOnlySpan<byte>.Empty);
                                    }
                                }
                            }
                        }
                        break;

                    case UHID_SET_REPORT:
                        if (readBytes >= 12)
                        {
                            var id = BitConverter.ToUInt32(eventBuf, 4);
                            var rnum = eventBuf[8];
                            var rtype = eventBuf[9];
                            var size = Math.Min((int)BitConverter.ToUInt16(eventBuf, 10), Math.Min(UHID_DATA_MAX, (int)readBytes - 12));
                            var err = OnSetReport(rnum, rtype, eventBuf.AsSpan(12, Math.Max(0, size)));
                            lock (_writeLock)
                            {
                                var curFd = Volatile.Read(ref _fd);
                                if (curFd >= 0)
                                {
                                    _ = WriteSetReportReply(curFd, id, err);
                                }
                            }
                        }
                        break;
                }
            }
            catch
            {
                // Ignore transient errors during teardown
            }
        }
    }

    private static byte[] ParseOrSynthesizeMac(string? raw, uint productId)
    {
        var mac = new byte[6];
        if (!string.IsNullOrWhiteSpace(raw))
        {
            var sb = new StringBuilder(12);
            foreach (var ch in raw)
            {
                if (Uri.IsHexDigit(ch))
                {
                    sb.Append(ch);
                }
            }

            if (sb.Length == 12)
            {
                for (var i = 0; i < 6; i++)
                {
                    mac[i] = Convert.ToByte(sb.ToString(i * 2, 2), 16);
                }
                return mac;
            }

            // Deterministic locally administered MAC from serial/identifier string
            var hash = 2166136261u;
            foreach (var ch in raw)
            {
                hash ^= ch;
                hash *= 16777619u;
            }
            mac[0] = 0x98;
            mac[1] = 0xB6;
            mac[2] = (byte)(hash >> 24);
            mac[3] = (byte)(hash >> 16);
            mac[4] = (byte)(hash >> 8);
            mac[5] = (byte)hash;
            return mac;
        }

        mac[0] = 0x98;
        mac[1] = 0xB6;
        mac[2] = 0xE9;
        mac[3] = (byte)(productId >> 8);
        mac[4] = (byte)productId;
        mac[5] = 0x01;
        return mac;
    }

    private static string FormatMac(ReadOnlySpan<byte> mac)
        => $"{mac[0]:x2}:{mac[1]:x2}:{mac[2]:x2}:{mac[3]:x2}:{mac[4]:x2}:{mac[5]:x2}";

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

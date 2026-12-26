using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace BetterJoy.Linux.Switch2.Ble;

public sealed record AttCharacteristic(
    ushort DeclHandle,
    byte Properties,
    ushort ValueHandle,
    Guid Uuid,
    ushort? CccdHandle = null)
{
    public bool CanWrite => (Properties & 0x08) != 0;
    public bool CanWriteWithoutResponse => (Properties & 0x04) != 0;
    public bool CanNotify => (Properties & 0x10) != 0;
    public ushort? Cccd { get; set; } = CccdHandle;
}

public sealed record AttService(ushort StartHandle, ushort EndHandle, Guid Uuid)
{
    public List<AttCharacteristic> Characteristics { get; } = [];
}

public sealed class AttException(byte requestOpcode, ushort handle, byte errorCode)
    : Exception($"ATT error op=0x{requestOpcode:X2} handle=0x{handle:X4} code=0x{errorCode:X2}")
{
    public byte RequestOpcode { get; } = requestOpcode;
    public ushort Handle { get; } = handle;
    public byte ErrorCode { get; } = errorCode;
}

/// <summary>
/// Minimal GATT/ATT client over a raw Linux L2CAP socket (AF_BLUETOOTH, BTPROTO_L2CAP, CID=4).
/// Bypasses BlueZ's GATT cache/SMP pairing entirely by setting BT_SECURITY_LOW — required by
/// Nintendo Switch 2 controllers, which drop links that attempt standard SMP pairing.
/// </summary>
public sealed partial class LinuxL2capAttClient : IDisposable
{
    public const int AF_BLUETOOTH = 31;
    public const int SOCK_SEQPACKET = 5;
    public const int SOCK_NONBLOCK = 0x800;
    public const int BTPROTO_L2CAP = 0;
    public const int SOL_BLUETOOTH = 274;
    public const int SOL_SOCKET = 1;
    public const int SO_ERROR = 4;
    public const int BT_SECURITY = 4;
    public const byte BT_SECURITY_LOW = 1;
    public const ushort ATT_CID = 4;
    public const byte LE_PUBLIC = 1;
    public const byte LE_RANDOM = 2;

    // ATT opcodes
    public const byte ATT_ERROR_RSP = 0x01;
    public const byte ATT_EXCHANGE_MTU_REQ = 0x02;
    public const byte ATT_EXCHANGE_MTU_RSP = 0x03;
    public const byte ATT_FIND_INFO_REQ = 0x04;
    public const byte ATT_FIND_INFO_RSP = 0x05;
    public const byte ATT_READ_BY_TYPE_REQ = 0x08;
    public const byte ATT_READ_BY_TYPE_RSP = 0x09;
    public const byte ATT_READ_REQ = 0x0A;
    public const byte ATT_READ_RSP = 0x0B;
    public const byte ATT_READ_BY_GROUP_REQ = 0x10;
    public const byte ATT_READ_BY_GROUP_RSP = 0x11;
    public const byte ATT_WRITE_REQ = 0x12;
    public const byte ATT_WRITE_RSP = 0x13;
    public const byte ATT_HANDLE_VALUE_NTF = 0x1B;
    public const byte ATT_WRITE_CMD = 0x52;

    public const ushort UUID_PRIMARY_SERVICE = 0x2800;
    public const ushort UUID_CHARACTERISTIC = 0x2803;
    public const ushort UUID_CCCD = 0x2902;

    private const int EAGAIN = 11;
    private const int EINPROGRESS = 115;
    private const short POLLIN = 0x0001;
    private const short POLLOUT = 0x0004;
    private const short POLLERR = 0x0008;
    private const short POLLHUP = 0x0010;

    [StructLayout(LayoutKind.Sequential, Size = 14)]
    public struct SockAddrL2
    {
        public ushort Family;
        public ushort Psm;
        public byte Addr0;
        public byte Addr1;
        public byte Addr2;
        public byte Addr3;
        public byte Addr4;
        public byte Addr5;
        public ushort Cid;
        public byte AddrType;
        public byte Pad;
    }

    [StructLayout(LayoutKind.Sequential, Size = 2)]
    private struct BtSecurity
    {
        public byte Level;
        public byte KeySize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [LibraryImport("libc.so.6", EntryPoint = "socket", SetLastError = true)]
    private static partial int Socket(int domain, int type, int protocol);

    [LibraryImport("libc.so.6", EntryPoint = "setsockopt", SetLastError = true)]
    private static partial int SetSockOpt(int sockfd, int level, int optname, ref BtSecurity optval, uint optlen);

    [LibraryImport("libc.so.6", EntryPoint = "getsockopt", SetLastError = true)]
    private static partial int GetSockOptInt(int sockfd, int level, int optname, out int optval, ref uint optlen);

    [LibraryImport("libc.so.6", EntryPoint = "bind", SetLastError = true)]
    private static partial int Bind(int sockfd, ref SockAddrL2 addr, int addrlen);

    [LibraryImport("libc.so.6", EntryPoint = "connect", SetLastError = true)]
    private static partial int ConnectNative(int sockfd, ref SockAddrL2 addr, int addrlen);

    [LibraryImport("libc.so.6", EntryPoint = "poll", SetLastError = true)]
    private static partial int Poll(ref PollFd fds, nuint nfds, int timeoutMs);

    [LibraryImport("libc.so.6", EntryPoint = "read", SetLastError = true)]
    private static partial nint ReadNative(int fd, ref byte buf, nuint count);

    [LibraryImport("libc.so.6", EntryPoint = "write", SetLastError = true)]
    private static partial nint WriteNative(int fd, ref byte buf, nuint count);

    [LibraryImport("libc.so.6", EntryPoint = "close", SetLastError = true)]
    private static partial int CloseNative(int fd);

    private readonly string _peerMac;
    private readonly string _adapterMac;
    private readonly object _writeLock = new();
    private readonly SemaphoreSlim _requestLock = new(1, 1);

    private TaskCompletionSource<byte[]>? _pendingResp;
    private int _fd = -1;
    private volatile bool _running;
    private volatile bool _closing;
    private Thread? _readerThread;

    public int Mtu { get; private set; } = 23;
    public byte PeerAddressType { get; private set; } = LE_PUBLIC;
    public bool IsConnected => _running && _fd >= 0;

    public event Action<ushort, byte[]>? NotificationReceived;
    public event Action? Disconnected;

    public LinuxL2capAttClient(string peerMac, string adapterMac)
    {
        _peerMac = peerMac;
        _adapterMac = adapterMac;
    }

    public static SockAddrL2 BuildSockAddrL2(string mac, ushort cid, byte addrType)
    {
        var parts = mac.Split(':');
        if (parts.Length != 6)
        {
            throw new ArgumentException($"Invalid Bluetooth MAC address: '{mac}'", nameof(mac));
        }

        // L2CAP bdaddr_t is little-endian (LSB first).
        return new SockAddrL2
        {
            Family = AF_BLUETOOTH,
            Psm = 0,
            Addr0 = Convert.ToByte(parts[5], 16),
            Addr1 = Convert.ToByte(parts[4], 16),
            Addr2 = Convert.ToByte(parts[3], 16),
            Addr3 = Convert.ToByte(parts[2], 16),
            Addr4 = Convert.ToByte(parts[1], 16),
            Addr5 = Convert.ToByte(parts[0], 16),
            Cid = cid,
            AddrType = addrType,
            Pad = 0
        };
    }

    public static Guid ParseAttUuid(ReadOnlySpan<byte> raw)
    {
        if (raw.Length == 2)
        {
            var u16 = BinaryPrimitives.ReadUInt16LittleEndian(raw);
            return new Guid(u16, 0x0000, 0x1000, 0x80, 0x00, 0x00, 0x80, 0x5F, 0x9B, 0x34, 0xFB);
        }

        if (raw.Length == 16)
        {
            // ATT transmits 128-bit UUIDs little-endian; reverse to RFC 4122 big-endian bytes.
            Span<byte> be = stackalloc byte[16];
            for (var i = 0; i < 16; i++)
            {
                be[i] = raw[15 - i];
            }
            return new Guid(be, bigEndian: true);
        }

        throw new ArgumentException($"Unsupported ATT UUID length: {raw.Length}");
    }

    public static bool TryParseErrorResponse(ReadOnlySpan<byte> pdu, out byte reqOp, out ushort handle, out byte code)
    {
        if (pdu.Length >= 5 && pdu[0] == ATT_ERROR_RSP)
        {
            reqOp = pdu[1];
            handle = BinaryPrimitives.ReadUInt16LittleEndian(pdu.Slice(2, 2));
            code = pdu[4];
            return true;
        }

        reqOp = 0;
        handle = 0;
        code = 0;
        return false;
    }

    public Task ConnectAsync(TimeSpan timeout, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var publicTimeoutMs = Math.Clamp((int)(timeout.TotalMilliseconds * 0.6), 400, 2200);
            var randomTimeoutMs = Math.Clamp((int)(timeout.TotalMilliseconds * 0.4), 300, 1200);
            Exception? lastError = null;

            foreach (var (addrType, attemptTimeoutMs) in new[] { (LE_PUBLIC, publicTimeoutMs), (LE_RANDOM, randomTimeoutMs) })
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    ConnectOnce(addrType, attemptTimeoutMs);
                    PeerAddressType = addrType;
                    return;
                }
                catch (Exception e)
                {
                    lastError = e;
                }
            }

            throw new InvalidOperationException($"L2CAP ATT connect to {_peerMac} failed: {lastError?.Message}", lastError);
        }, ct);
    }

    private void ConnectOnce(byte peerAddrType, int timeoutMs)
    {
        var fd = Socket(AF_BLUETOOTH, SOCK_SEQPACKET | SOCK_NONBLOCK, BTPROTO_L2CAP);
        if (fd < 0)
        {
            throw new InvalidOperationException($"socket(AF_BLUETOOTH) failed (errno {Marshal.GetLastPInvokeError()}).");
        }

        try
        {
            var sec = new BtSecurity { Level = BT_SECURITY_LOW, KeySize = 0 };
            _ = SetSockOpt(fd, SOL_BLUETOOTH, BT_SECURITY, ref sec, (uint)Marshal.SizeOf<BtSecurity>());

            var bindAddr = BuildSockAddrL2(_adapterMac, ATT_CID, LE_PUBLIC);
            if (Bind(fd, ref bindAddr, Marshal.SizeOf<SockAddrL2>()) != 0)
            {
                throw new InvalidOperationException($"L2CAP bind({_adapterMac}) failed (errno {Marshal.GetLastPInvokeError()}).");
            }

            var peerAddr = BuildSockAddrL2(_peerMac, ATT_CID, peerAddrType);
            var rc = ConnectNative(fd, ref peerAddr, Marshal.SizeOf<SockAddrL2>());
            if (rc != 0)
            {
                var err = Marshal.GetLastPInvokeError();
                if (err != EINPROGRESS)
                {
                    throw new InvalidOperationException($"connect({peerAddrType}) errno {err}");
                }

                var pfd = new PollFd { Fd = fd, Events = POLLOUT };
                var prc = Poll(ref pfd, 1, timeoutMs);
                if (prc <= 0)
                {
                    throw new TimeoutException($"connect({peerAddrType}) timed out after {timeoutMs} ms");
                }

                uint soErrLen = 4;
                _ = GetSockOptInt(fd, SOL_SOCKET, SO_ERROR, out var soErr, ref soErrLen);
                if (soErr != 0)
                {
                    throw new InvalidOperationException($"connect({peerAddrType}) SO_ERROR={soErr}");
                }
            }

            _fd = fd;
            _running = true;
            _closing = false;
            _readerThread = new Thread(ReadLoop)
            {
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal,
                Name = $"att-rx-{_peerMac.Replace(":", "")}"
            };
            _readerThread.Start();
        }
        catch
        {
            _ = CloseNative(fd);
            throw;
        }
    }

    private void ReadLoop()
    {
        var buf = new byte[512];
        var dropped = false;

        while (_running)
        {
            var fd = Volatile.Read(ref _fd);
            if (fd < 0) break;

            var pfd = new PollFd { Fd = fd, Events = POLLIN };
            var prc = Poll(ref pfd, 1, 100);
            if (prc == 0) continue;
            if (prc < 0)
            {
                dropped = !_closing;
                break;
            }

            if ((pfd.Revents & (POLLERR | POLLHUP)) != 0 && (pfd.Revents & POLLIN) == 0)
            {
                dropped = !_closing;
                break;
            }

            if ((pfd.Revents & POLLIN) != 0)
            {
                while (_running)
                {
                    var read = ReadNative(fd, ref MemoryMarshal.GetArrayDataReference(buf), (nuint)buf.Length);
                    if (read < 0)
                    {
                        var err = Marshal.GetLastPInvokeError();
                        if (err == EAGAIN)
                        {
                            break;
                        }
                        dropped = !_closing;
                        _running = false;
                        break;
                    }
                    if (read == 0)
                    {
                        dropped = !_closing;
                        _running = false;
                        break;
                    }

                    var pdu = buf.AsSpan(0, (int)read).ToArray();
                    if (pdu[0] == ATT_HANDLE_VALUE_NTF && pdu.Length >= 3)
                    {
                        var handle = BinaryPrimitives.ReadUInt16LittleEndian(pdu.AsSpan(1, 2));
                        var value = pdu.Length > 3 ? pdu[3..] : [];
                        NotificationReceived?.Invoke(handle, value);
                    }
                    else
                    {
                        var pending = Interlocked.Exchange(ref _pendingResp, null);
                        pending?.TrySetResult(pdu);
                    }
                }
            }
        }

        _running = false;
        Interlocked.Exchange(ref _pendingResp, null)?.TrySetCanceled();
        if (dropped)
        {
            Disconnected?.Invoke();
        }
    }

    private async Task<byte[]> RequestAsync(byte[] pdu, CancellationToken ct, int timeoutMs = 2500)
    {
        await _requestLock.WaitAsync(ct);
        try
        {
            var fd = Volatile.Read(ref _fd);
            if (fd < 0 || !_running)
            {
                throw new InvalidOperationException("L2CAP ATT socket is not connected.");
            }

            var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _pendingResp, tcs);

            lock (_writeLock)
            {
                var written = WriteNative(fd, ref MemoryMarshal.GetArrayDataReference(pdu), (nuint)pdu.Length);
                if (written != pdu.Length)
                {
                    Volatile.Write(ref _pendingResp, null);
                    throw new InvalidOperationException($"ATT write failed (errno {Marshal.GetLastPInvokeError()}).");
                }
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            await using (timeoutCts.Token.Register(() => tcs.TrySetCanceled()))
            {
                var resp = await tcs.Task;
                if (TryParseErrorResponse(resp, out var reqOp, out var handle, out var code))
                {
                    throw new AttException(reqOp, handle, code);
                }
                return resp;
            }
        }
        finally
        {
            Volatile.Write(ref _pendingResp, null);
            _requestLock.Release();
        }
    }

    public async Task<int> ExchangeMtuAsync(ushort clientMtu = 247, CancellationToken ct = default)
    {
        var req = new byte[3];
        req[0] = ATT_EXCHANGE_MTU_REQ;
        BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(1, 2), clientMtu);
        var resp = await RequestAsync(req, ct);
        if (resp.Length >= 3 && resp[0] == ATT_EXCHANGE_MTU_RSP)
        {
            var serverMtu = BinaryPrimitives.ReadUInt16LittleEndian(resp.AsSpan(1, 2));
            Mtu = Math.Min(clientMtu, serverMtu);
        }
        return Mtu;
    }

    public async Task<byte[]> ReadAsync(ushort handle, CancellationToken ct = default)
    {
        var req = new byte[3];
        req[0] = ATT_READ_REQ;
        BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(1, 2), handle);
        var resp = await RequestAsync(req, ct);
        return resp.Length > 1 ? resp[1..] : [];
    }

    public async Task WriteRequestAsync(ushort handle, ReadOnlyMemory<byte> value, CancellationToken ct = default)
    {
        var req = new byte[3 + value.Length];
        req[0] = ATT_WRITE_REQ;
        BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(1, 2), handle);
        value.Span.CopyTo(req.AsSpan(3));
        _ = await RequestAsync(req, ct);
    }

    public bool WriteCommand(ushort handle, ReadOnlySpan<byte> value)
    {
        var fd = Volatile.Read(ref _fd);
        if (fd < 0 || !_running)
        {
            return false;
        }

        Span<byte> pdu = value.Length + 3 <= 256 ? stackalloc byte[value.Length + 3] : new byte[value.Length + 3];
        pdu[0] = ATT_WRITE_CMD;
        BinaryPrimitives.WriteUInt16LittleEndian(pdu.Slice(1, 2), handle);
        value.CopyTo(pdu[3..]);

        lock (_writeLock)
        {
            var written = WriteNative(fd, ref MemoryMarshal.GetReference(pdu), (nuint)pdu.Length);
            return written == pdu.Length;
        }
    }

    public Task SubscribeAsync(ushort cccdHandle, bool enable = true, CancellationToken ct = default)
    {
        var val = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(val, enable ? (ushort)0x0001 : (ushort)0x0000);
        return WriteRequestAsync(cccdHandle, val, ct);
    }

    public async Task<List<AttService>> DiscoverAllAsync(CancellationToken ct = default)
    {
        var services = await DiscoverServicesAsync(ct);
        foreach (var svc in services)
        {
            await DiscoverCharacteristicsAsync(svc, ct);
            await DiscoverCccdsAsync(svc, ct);
        }
        return services;
    }

    private async Task<List<AttService>> DiscoverServicesAsync(CancellationToken ct)
    {
        var services = new List<AttService>();
        ushort start = 0x0001;
        while (start <= 0xFFFF)
        {
            var req = new byte[7];
            req[0] = ATT_READ_BY_GROUP_REQ;
            BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(1, 2), start);
            BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(3, 2), 0xFFFF);
            BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(5, 2), UUID_PRIMARY_SERVICE);

            byte[] resp;
            try { resp = await RequestAsync(req, ct); }
            catch (AttException e) when (e.ErrorCode == 0x0A) { break; }

            if (resp.Length < 2 || resp[0] != ATT_READ_BY_GROUP_RSP) break;
            int entryLen = resp[1];
            if (entryLen < 6) break;

            ushort lastEnd = 0;
            for (var i = 2; i + entryLen <= resp.Length; i += entryLen)
            {
                var sHandle = BinaryPrimitives.ReadUInt16LittleEndian(resp.AsSpan(i, 2));
                var eHandle = BinaryPrimitives.ReadUInt16LittleEndian(resp.AsSpan(i + 2, 2));
                var uuid = ParseAttUuid(resp.AsSpan(i + 4, entryLen - 4));
                services.Add(new AttService(sHandle, eHandle, uuid));
                lastEnd = eHandle;
            }

            if (lastEnd is 0 or 0xFFFF) break;
            start = (ushort)(lastEnd + 1);
        }

        return services;
    }

    private async Task DiscoverCharacteristicsAsync(AttService svc, CancellationToken ct)
    {
        var start = svc.StartHandle;
        while (start <= svc.EndHandle)
        {
            var req = new byte[7];
            req[0] = ATT_READ_BY_TYPE_REQ;
            BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(1, 2), start);
            BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(3, 2), svc.EndHandle);
            BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(5, 2), UUID_CHARACTERISTIC);

            byte[] resp;
            try { resp = await RequestAsync(req, ct); }
            catch (AttException e) when (e.ErrorCode == 0x0A) { break; }

            if (resp.Length < 2 || resp[0] != ATT_READ_BY_TYPE_RSP) break;
            int entryLen = resp[1];
            if (entryLen < 7) break;

            ushort lastHandle = 0;
            for (var i = 2; i + entryLen <= resp.Length; i += entryLen)
            {
                var declHandle = BinaryPrimitives.ReadUInt16LittleEndian(resp.AsSpan(i, 2));
                var props = resp[i + 2];
                var valHandle = BinaryPrimitives.ReadUInt16LittleEndian(resp.AsSpan(i + 3, 2));
                var uuid = ParseAttUuid(resp.AsSpan(i + 5, entryLen - 5));
                svc.Characteristics.Add(new AttCharacteristic(declHandle, props, valHandle, uuid));
                lastHandle = declHandle;
            }

            if (lastHandle == 0 || lastHandle >= svc.EndHandle) break;
            start = (ushort)(lastHandle + 1);
        }
    }

    private async Task DiscoverCccdsAsync(AttService svc, CancellationToken ct)
    {
        var chars = svc.Characteristics.OrderBy(c => c.DeclHandle).ToList();
        for (var idx = 0; idx < chars.Count; idx++)
        {
            var ch = chars[idx];
            var scanStart = ch.ValueHandle + 1;
            var scanEnd = idx + 1 < chars.Count ? chars[idx + 1].DeclHandle - 1 : svc.EndHandle;
            if (scanStart > scanEnd) continue;

            var handle = scanStart;
            while (handle <= scanEnd)
            {
                var req = new byte[5];
                req[0] = ATT_FIND_INFO_REQ;
                BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(1, 2), (ushort)handle);
                BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(3, 2), (ushort)scanEnd);

                byte[] resp;
                try { resp = await RequestAsync(req, ct); }
                catch (AttException) { break; }

                if (resp.Length < 2 || resp[0] != ATT_FIND_INFO_RSP) break;
                var fmt = resp[1];
                var entryLen = fmt == 1 ? 4 : 18;
                var last = 0;
                for (var i = 2; i + entryLen <= resp.Length; i += entryLen)
                {
                    var h = BinaryPrimitives.ReadUInt16LittleEndian(resp.AsSpan(i, 2));
                    var uuid = ParseAttUuid(resp.AsSpan(i + 2, entryLen - 2));
                    if (fmt == 1 && BinaryPrimitives.ReadUInt16LittleEndian(resp.AsSpan(i + 2, 2)) == UUID_CCCD)
                    {
                        ch.Cccd = h;
                    }
                    last = h;
                }

                if (last == 0 || last >= scanEnd) break;
                handle = last + 1;
            }
        }
    }

    public void Dispose()
    {
        _closing = true;
        _running = false;
        var fd = Interlocked.Exchange(ref _fd, -1);
        if (fd >= 0)
        {
            try { _ = CloseNative(fd); } catch { }
        }
        if (_readerThread is { IsAlive: true } && _readerThread != Thread.CurrentThread)
        {
            _readerThread.Join(300);
        }
        _requestLock.Dispose();
    }
}

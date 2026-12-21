using System;
using System.Runtime.InteropServices;
using System.Text;

namespace BetterJoy.Linux.Uhid;

/// <summary>
/// Minimal 64-bit Linux /dev/uhid P/Invoke wrapper and packed binary event builders
/// matching &lt;linux/uhid.h&gt; ABI exactly.
/// </summary>
public static partial class LinuxUhidNative
{
    public const string DevicePath = "/dev/uhid";

    public const int O_RDWR = 0x0002;
    public const int O_NONBLOCK = 0x0800;
    public const int O_CLOEXEC = 0x80000;
    public const int R_OK = 4;
    public const int W_OK = 2;
    public const int POLLIN = 0x0001;
    public const int POLLERR = 0x0008;
    public const int POLLHUP = 0x0010;

    public const ushort BUS_USB = 0x0003;
    public const ushort BUS_BLUETOOTH = 0x0005;

    public const uint UHID_DESTROY = 1;
    public const uint UHID_START = 2;
    public const uint UHID_STOP = 3;
    public const uint UHID_OPEN = 4;
    public const uint UHID_CLOSE = 5;
    public const uint UHID_OUTPUT = 6;
    public const uint UHID_GET_REPORT = 9;
    public const uint UHID_GET_REPORT_REPLY = 10;
    public const uint UHID_CREATE2 = 11;
    public const uint UHID_INPUT2 = 12;
    public const uint UHID_SET_REPORT = 13;
    public const uint UHID_SET_REPORT_REPLY = 14;

    public const byte UHID_FEATURE_REPORT = 0;
    public const byte UHID_OUTPUT_REPORT = 1;
    public const byte UHID_INPUT_REPORT = 2;

    public const int UHID_DATA_MAX = 4096;
    public const int UHID_EVENT_SIZE = 4380; // 4 + sizeof(struct uhid_create2_req)
    public const ushort EIO = 5;

    public const int Create2NameOffset = 4;
    public const int Create2PhysOffset = 132;
    public const int Create2UniqOffset = 196;
    public const int Create2RdSizeOffset = 260;
    public const int Create2BusOffset = 262;
    public const int Create2VendorOffset = 264;
    public const int Create2ProductOffset = 268;
    public const int Create2VersionOffset = 272;
    public const int Create2CountryOffset = 276;
    public const int Create2RdDataOffset = 280;

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [LibraryImport("libc.so.6", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int Open(string pathname, int flags);

    [LibraryImport("libc.so.6", EntryPoint = "close", SetLastError = true)]
    public static partial int Close(int fd);

    [LibraryImport("libc.so.6", EntryPoint = "read", SetLastError = true)]
    public static partial nint Read(int fd, IntPtr buf, nuint count);

    [LibraryImport("libc.so.6", EntryPoint = "write", SetLastError = true)]
    public static partial nint Write(int fd, IntPtr buf, nuint count);

    [LibraryImport("libc.so.6", EntryPoint = "poll", SetLastError = true)]
    public static partial int Poll(ref PollFd fds, nuint nfds, int timeoutMs);

    [LibraryImport("libc.so.6", EntryPoint = "access", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int Access(string pathname, int mode);

    public static bool CanOpenUhid() => Access(DevicePath, R_OK | W_OK) == 0;

    public static byte[] BuildCreate2Event(
        string name,
        string phys,
        string uniq,
        ushort bus,
        uint vendor,
        uint product,
        uint version,
        ReadOnlySpan<byte> reportDescriptor,
        uint country = 0)
    {
        if (reportDescriptor.Length > UHID_DATA_MAX)
        {
            throw new ArgumentException($"HID report descriptor exceeds {UHID_DATA_MAX} bytes.", nameof(reportDescriptor));
        }

        var buf = new byte[Create2RdDataOffset + reportDescriptor.Length];
        BitConverter.TryWriteBytes(buf.AsSpan(0, 4), UHID_CREATE2);
        WriteUtf8Z(name, buf.AsSpan(Create2NameOffset, 128));
        WriteUtf8Z(phys, buf.AsSpan(Create2PhysOffset, 64));
        WriteUtf8Z(uniq, buf.AsSpan(Create2UniqOffset, 64));
        BitConverter.TryWriteBytes(buf.AsSpan(Create2RdSizeOffset, 2), (ushort)reportDescriptor.Length);
        BitConverter.TryWriteBytes(buf.AsSpan(Create2BusOffset, 2), bus);
        BitConverter.TryWriteBytes(buf.AsSpan(Create2VendorOffset, 4), vendor);
        BitConverter.TryWriteBytes(buf.AsSpan(Create2ProductOffset, 4), product);
        BitConverter.TryWriteBytes(buf.AsSpan(Create2VersionOffset, 4), version);
        BitConverter.TryWriteBytes(buf.AsSpan(Create2CountryOffset, 4), country);
        reportDescriptor.CopyTo(buf.AsSpan(Create2RdDataOffset));
        return buf;
    }

    public static int BuildInput2Event(ReadOnlySpan<byte> report, Span<byte> dest)
    {
        var total = 6 + report.Length;
        BitConverter.TryWriteBytes(dest[..4], UHID_INPUT2);
        BitConverter.TryWriteBytes(dest.Slice(4, 2), (ushort)report.Length);
        report.CopyTo(dest[6..]);
        return total;
    }

    public static int BuildGetReportReplyEvent(uint id, ushort err, ReadOnlySpan<byte> data, Span<byte> dest)
    {
        var total = 12 + data.Length;
        BitConverter.TryWriteBytes(dest[..4], UHID_GET_REPORT_REPLY);
        BitConverter.TryWriteBytes(dest.Slice(4, 4), id);
        BitConverter.TryWriteBytes(dest.Slice(8, 2), err);
        BitConverter.TryWriteBytes(dest.Slice(10, 2), (ushort)data.Length);
        if (!data.IsEmpty)
        {
            data.CopyTo(dest[12..]);
        }
        return total;
    }

    public static int BuildSetReportReplyEvent(uint id, ushort err, Span<byte> dest)
    {
        BitConverter.TryWriteBytes(dest[..4], UHID_SET_REPORT_REPLY);
        BitConverter.TryWriteBytes(dest.Slice(4, 4), id);
        BitConverter.TryWriteBytes(dest.Slice(8, 2), err);
        return 10;
    }

    public static unsafe bool WriteBytes(int fd, ReadOnlySpan<byte> payload)
    {
        if (fd < 0 || payload.IsEmpty)
        {
            return false;
        }

        fixed (byte* ptr = payload)
        {
            return Write(fd, (IntPtr)ptr, (nuint)payload.Length) == payload.Length;
        }
    }

    public static bool WriteInput2(int fd, ReadOnlySpan<byte> report)
    {
        if (report.Length > UHID_DATA_MAX)
        {
            return false;
        }

        Span<byte> eventBuf = report.Length <= 250
            ? stackalloc byte[6 + report.Length]
            : new byte[6 + report.Length];
        var len = BuildInput2Event(report, eventBuf);
        return WriteBytes(fd, eventBuf[..len]);
    }

    public static bool WriteGetReportReply(int fd, uint id, ushort err, ReadOnlySpan<byte> data)
    {
        if (data.Length > UHID_DATA_MAX)
        {
            return false;
        }

        Span<byte> eventBuf = data.Length <= 244
            ? stackalloc byte[12 + data.Length]
            : new byte[12 + data.Length];
        var len = BuildGetReportReplyEvent(id, err, data, eventBuf);
        return WriteBytes(fd, eventBuf[..len]);
    }

    public static bool WriteSetReportReply(int fd, uint id, ushort err)
    {
        Span<byte> eventBuf = stackalloc byte[10];
        var len = BuildSetReportReplyEvent(id, err, eventBuf);
        return WriteBytes(fd, eventBuf[..len]);
    }

    public static bool WriteDestroy(int fd)
    {
        Span<byte> eventBuf = stackalloc byte[4];
        BitConverter.TryWriteBytes(eventBuf, UHID_DESTROY);
        return WriteBytes(fd, eventBuf);
    }

    private static void WriteUtf8Z(string value, Span<byte> dest)
    {
        dest.Clear();
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(value);
        var copyLen = Math.Min(bytes.Length, dest.Length - 1);
        bytes.AsSpan(0, copyLen).CopyTo(dest);
    }
}

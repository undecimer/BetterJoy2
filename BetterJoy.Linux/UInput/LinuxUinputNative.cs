using System;
using System.Runtime.InteropServices;

namespace BetterJoy.Linux.UInput;

/// <summary>
/// Byte-exact Linux x86_64/arm64 kernel ABI definitions for uinput, evdev, and force feedback.
/// Verified against /usr/include/linux/uinput.h and /usr/include/linux/input.h.
/// </summary>
public static partial class LinuxUinputNative
{
    public const int O_RDWR = 2;
    public const int O_NONBLOCK = 0x800;

    // Bus types
    public const ushort BUS_USB = 0x03;
    public const ushort BUS_BLUETOOTH = 0x05;

    // Event types
    public const ushort EV_SYN = 0x00;
    public const ushort EV_KEY = 0x01;
    public const ushort EV_REL = 0x02;
    public const ushort EV_ABS = 0x03;
    public const ushort EV_FF = 0x15;
    public const ushort EV_UINPUT = 0x101;

    public const ushort SYN_REPORT = 0x00;

    // EV_UINPUT codes
    public const ushort UI_FF_UPLOAD = 1;
    public const ushort UI_FF_ERASE = 2;

    // Force feedback effect types
    public const ushort FF_RUMBLE = 0x50;
    public const ushort FF_PERIODIC = 0x51;
    public const ushort FF_CONSTANT = 0x52;
    public const ushort FF_GAIN = 0x60;

    // ioctl constants (verified on Linux 64-bit)
    public static readonly nuint UI_DEV_CREATE = 0x5501u;
    public static readonly nuint UI_DEV_DESTROY = 0x5502u;
    public static readonly nuint UI_DEV_SETUP = 0x405c5503u;
    public static readonly nuint UI_ABS_SETUP = 0x401c5504u;
    public static readonly nuint UI_SET_EVBIT = 0x40045564u;
    public static readonly nuint UI_SET_KEYBIT = 0x40045565u;
    public static readonly nuint UI_SET_RELBIT = 0x40045566u;
    public static readonly nuint UI_SET_ABSBIT = 0x40045567u;
    public static readonly nuint UI_SET_FFBIT = 0x4004556bu;
    public static readonly nuint UI_SET_PHYS = 0x4008556cu;
    public static readonly nuint UI_SET_PROPBIT = 0x4004556eu;
    public static readonly nuint UI_BEGIN_FF_UPLOAD = 0xc06855c8u;
    public static readonly nuint UI_END_FF_UPLOAD = 0x406855c9u;
    public static readonly nuint UI_BEGIN_FF_ERASE = 0xc00c55cau;
    public static readonly nuint UI_END_FF_ERASE = 0x400c55cbu;
    public static readonly nuint EVIOCGRAB = 0x40044590u;

    // Gamepad buttons (linux/input-event-codes.h)
    public const ushort BTN_SOUTH = 0x130; // A / Cross
    public const ushort BTN_EAST = 0x131;  // B / Circle
    public const ushort BTN_NORTH = 0x133; // X / Triangle (DS4) or Y (Xbox)
    public const ushort BTN_WEST = 0x134;  // Y / Square (DS4) or X (Xbox)
    public const ushort BTN_TL = 0x136;
    public const ushort BTN_TR = 0x137;
    public const ushort BTN_TL2 = 0x138;
    public const ushort BTN_TR2 = 0x139;
    public const ushort BTN_SELECT = 0x13a;
    public const ushort BTN_START = 0x13b;
    public const ushort BTN_MODE = 0x13c;
    public const ushort BTN_THUMBL = 0x13d;
    public const ushort BTN_THUMBR = 0x13e;

    // Mouse buttons & relative axes
    public const ushort BTN_LEFT = 0x110;
    public const ushort BTN_RIGHT = 0x111;
    public const ushort BTN_MIDDLE = 0x112;
    public const ushort BTN_SIDE = 0x113;
    public const ushort BTN_EXTRA = 0x114;
    public const ushort REL_X = 0x00;
    public const ushort REL_Y = 0x01;
    public const ushort REL_WHEEL = 0x08;

    // Absolute axes
    public const ushort ABS_X = 0x00;
    public const ushort ABS_Y = 0x01;
    public const ushort ABS_Z = 0x02;
    public const ushort ABS_RX = 0x03;
    public const ushort ABS_RY = 0x04;
    public const ushort ABS_RZ = 0x05;
    public const ushort ABS_HAT0X = 0x10;
    public const ushort ABS_HAT0Y = 0x11;

    // poll constants
    public const short POLLIN = 0x0001;
    public const short POLLERR = 0x0008;
    public const short POLLHUP = 0x0010;

    [StructLayout(LayoutKind.Sequential, Size = 8)]
    public struct InputId
    {
        public ushort BusType;
        public ushort Vendor;
        public ushort Product;
        public ushort Version;
    }

    [StructLayout(LayoutKind.Sequential, Size = 24)]
    public struct InputAbsInfo
    {
        public int Value;
        public int Minimum;
        public int Maximum;
        public int Fuzz;
        public int Flat;
        public int Resolution;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    public struct InputEvent
    {
        [FieldOffset(0)] public long TimeSec;
        [FieldOffset(8)] public long TimeUsec;
        [FieldOffset(16)] public ushort Type;
        [FieldOffset(18)] public ushort Code;
        [FieldOffset(20)] public int Value;
    }

    [StructLayout(LayoutKind.Explicit, Size = 92)]
    public unsafe struct UInputSetup
    {
        [FieldOffset(0)] public InputId Id;
        [FieldOffset(8)] public fixed byte Name[80];
        [FieldOffset(88)] public uint FfEffectsMax;
    }

    [StructLayout(LayoutKind.Explicit, Size = 28)]
    public struct UInputAbsSetup
    {
        [FieldOffset(0)] public ushort Code;
        [FieldOffset(4)] public InputAbsInfo AbsInfo;
    }

    [StructLayout(LayoutKind.Explicit, Size = 4)]
    public struct FfRumbleEffect
    {
        [FieldOffset(0)] public ushort StrongMagnitude;
        [FieldOffset(2)] public ushort WeakMagnitude;
    }

    [StructLayout(LayoutKind.Explicit, Size = 48)]
    public struct FfEffect
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(2)] public short Id;
        [FieldOffset(4)] public ushort Direction;
        [FieldOffset(6)] public ushort TriggerButton;
        [FieldOffset(8)] public ushort TriggerInterval;
        [FieldOffset(10)] public ushort ReplayLength;
        [FieldOffset(12)] public ushort ReplayDelay;
        [FieldOffset(16)] public FfRumbleEffect Rumble;
    }

    [StructLayout(LayoutKind.Explicit, Size = 104)]
    public struct UInputFfUpload
    {
        [FieldOffset(0)] public uint RequestId;
        [FieldOffset(4)] public int Retval;
        [FieldOffset(8)] public FfEffect Effect;
        [FieldOffset(56)] public FfEffect Old;
    }

    [StructLayout(LayoutKind.Explicit, Size = 12)]
    public struct UInputFfErase
    {
        [FieldOffset(0)] public uint RequestId;
        [FieldOffset(4)] public int Retval;
        [FieldOffset(8)] public uint EffectId;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [LibraryImport("libc.so.6", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int Open(string path, int flags);

    [LibraryImport("libc.so.6", EntryPoint = "close", SetLastError = true)]
    public static partial int Close(int fd);

    [LibraryImport("libc.so.6", EntryPoint = "ioctl", SetLastError = true)]
    public static partial int IoctlInt(int fd, nuint request, int arg);

    [LibraryImport("libc.so.6", EntryPoint = "ioctl", SetLastError = true)]
    public static partial int IoctlPtr(int fd, nuint request, IntPtr arg);

    [LibraryImport("libc.so.6", EntryPoint = "ioctl", SetLastError = true)]
    public static partial int IoctlRefSetup(int fd, nuint request, ref UInputSetup setup);

    [LibraryImport("libc.so.6", EntryPoint = "ioctl", SetLastError = true)]
    public static partial int IoctlRefAbsSetup(int fd, nuint request, ref UInputAbsSetup setup);

    [LibraryImport("libc.so.6", EntryPoint = "ioctl", SetLastError = true)]
    public static partial int IoctlRefFfUpload(int fd, nuint request, ref UInputFfUpload upload);

    [LibraryImport("libc.so.6", EntryPoint = "ioctl", SetLastError = true)]
    public static partial int IoctlRefFfErase(int fd, nuint request, ref UInputFfErase erase);

    [LibraryImport("libc.so.6", EntryPoint = "write", SetLastError = true)]
    public static partial nint Write(int fd, IntPtr buf, nuint count);

    [LibraryImport("libc.so.6", EntryPoint = "read", SetLastError = true)]
    public static partial nint Read(int fd, IntPtr buf, nuint count);

    [LibraryImport("libc.so.6", EntryPoint = "poll", SetLastError = true)]
    public static partial int Poll(ref PollFd fds, nuint nfds, int timeoutMs);

    public static unsafe void SetDeviceName(ref UInputSetup setup, string name)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(name);
        var len = Math.Min(bytes.Length, 79);
        fixed (byte* dst = setup.Name)
        {
            for (var i = 0; i < 80; i++)
            {
                dst[i] = i < len ? bytes[i] : (byte)0;
            }
        }
    }

    public static unsafe void SetPhys(int fd, string phys)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(phys + "\0");
        fixed (byte* ptr = bytes)
        {
            _ = IoctlPtr(fd, UI_SET_PHYS, (IntPtr)ptr);
        }
    }

    public static void SetupAbs(int fd, ushort code, int min, int max, int fuzz = 0, int flat = 0, int resolution = 0)
    {
        _ = IoctlInt(fd, UI_SET_ABSBIT, code);
        var setup = new UInputAbsSetup
        {
            Code = code,
            AbsInfo = new InputAbsInfo
            {
                Minimum = min,
                Maximum = max,
                Fuzz = fuzz,
                Flat = flat,
                Resolution = resolution
            }
        };
        if (IoctlRefAbsSetup(fd, UI_ABS_SETUP, ref setup) < 0)
        {
            throw new InvalidOperationException($"UI_ABS_SETUP failed for axis {code} (errno {Marshal.GetLastPInvokeError()}).");
        }
    }

    public static unsafe void WriteEvents(int fd, ReadOnlySpan<InputEvent> events)
    {
        if (events.IsEmpty || fd < 0)
        {
            return;
        }

        fixed (InputEvent* ptr = events)
        {
            _ = Write(fd, (IntPtr)ptr, (nuint)(events.Length * sizeof(InputEvent)));
        }
    }

    public static InputEvent MakeEvent(ushort type, ushort code, int value) =>
        new() { Type = type, Code = code, Value = value };

    public static InputEvent MakeSyn() =>
        new() { Type = EV_SYN, Code = SYN_REPORT, Value = 0 };
}

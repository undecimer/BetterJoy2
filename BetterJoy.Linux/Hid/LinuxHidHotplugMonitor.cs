using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using BetterJoy.HIDApi;
using BetterJoy.HIDApi.Native;
using BetterJoy.Logging;
using BetterJoy.Platform;

namespace BetterJoy.Linux.Hid;

/// <summary>
/// Listens to Linux kernel uevents via PF_NETLINK / NETLINK_KOBJECT_UEVENT for
/// instant hidraw plug/unplug notifications with zero polling overhead.
/// </summary>
public sealed partial class LinuxHidHotplugMonitor : IHidHotplugMonitor
{
    private const int AF_NETLINK = 16;
    private const int SOCK_DGRAM = 2;
    private const int NETLINK_KOBJECT_UEVENT = 15;
    private const int POLLIN = 0x0001;

    private readonly ILogger? _logger;
    private readonly Dictionary<string, DeviceInfo> _knownByPath = [];
    private Action<DeviceInfo, HotplugEvent>? _callback;
    private Thread? _thread;
    private volatile bool _running;
    private int _sockFd = -1;

    [StructLayout(LayoutKind.Sequential, Size = 12)]
    private struct SockAddrNl
    {
        public ushort Family;
        public ushort Pad;
        public uint Pid;
        public uint Groups;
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

    [LibraryImport("libc.so.6", EntryPoint = "bind", SetLastError = true)]
    private static partial int Bind(int sockfd, ref SockAddrNl addr, int addrlen);

    [LibraryImport("libc.so.6", EntryPoint = "recv", SetLastError = true)]
    private static partial nint Recv(int sockfd, byte[] buf, nuint len, int flags);

    [LibraryImport("libc.so.6", EntryPoint = "poll", SetLastError = true)]
    private static partial int Poll(ref PollFd fds, nuint nfds, int timeoutMs);

    [LibraryImport("libc.so.6", EntryPoint = "close", SetLastError = true)]
    private static partial int Close(int fd);

    [LibraryImport("libc.so.6", EntryPoint = "access", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Access(string pathname, int mode);

    private const int R_OK = 4;
    private const int W_OK = 2;

    public LinuxHidHotplugMonitor(ILogger? logger = null)
    {
        _logger = logger;
    }

    public static bool IsBetterJoyVirtualHidraw(string? hidrawPath)
    {
        if (string.IsNullOrWhiteSpace(hidrawPath))
        {
            return false;
        }

        try
        {
            var name = Path.GetFileName(hidrawPath);
            if (string.IsNullOrWhiteSpace(name) || !name.StartsWith("hidraw", StringComparison.Ordinal))
            {
                return false;
            }

            var sysNode = $"/sys/class/hidraw/{name}";
            var ueventPath = $"{sysNode}/device/uevent";
            var ueventText = File.Exists(ueventPath) ? File.ReadAllText(ueventPath) : string.Empty;
            if (ueventText.Contains("HID_PHYS=betterjoy/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var linkTarget = new DirectoryInfo(sysNode).LinkTarget;
            if (!string.IsNullOrEmpty(linkTarget) &&
                linkTarget.Contains("/virtual/misc/uhid/", StringComparison.OrdinalIgnoreCase) &&
                ueventText.Contains("betterjoy", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        catch
        {
            // Ignore transient sysfs read errors during hotplug races
        }

        return false;
    }

    public void Start(Action<DeviceInfo, HotplugEvent> onDeviceEvent)
    {
        if (_running)
        {
            return;
        }

        _callback = onDeviceEvent;

        lock (_knownByPath)
        {
            _knownByPath.Clear();
            foreach (var dev in Manager.EnumerateDevices(0, 0))
            {
                if (IsBetterJoyVirtualHidraw(dev.Path))
                {
                    continue;
                }
                _knownByPath[dev.Path] = dev;
            }
        }

        var fd = Socket(AF_NETLINK, SOCK_DGRAM, NETLINK_KOBJECT_UEVENT);
        if (fd < 0)
        {
            _logger?.Log($"Could not open netlink uevent socket (errno {Marshal.GetLastPInvokeError()}).", LogLevel.Warning);
            return;
        }

        var addr = new SockAddrNl
        {
            Family = AF_NETLINK,
            Pid = (uint)Environment.ProcessId,
            Groups = 1 // kernel uevents multicast group
        };

        if (Bind(fd, ref addr, Marshal.SizeOf<SockAddrNl>()) < 0)
        {
            _ = Close(fd);
            _logger?.Log($"Could not bind netlink uevent socket (errno {Marshal.GetLastPInvokeError()}).", LogLevel.Warning);
            return;
        }

        _sockFd = fd;
        _running = true;
        _thread = new Thread(RunLoop)
        {
            IsBackground = true,
            Name = "hidraw-netlink-hotplug"
        };
        _thread.Start();
    }

    private void RunLoop()
    {
        var buf = new byte[8192];
        while (_running)
        {
            var fd = Volatile.Read(ref _sockFd);
            if (fd < 0) break;

            var pfd = new PollFd { Fd = fd, Events = POLLIN };
            var pollRet = Poll(ref pfd, 1, 250);
            if (pollRet <= 0) continue;

            var read = Recv(fd, buf, (nuint)buf.Length, 0);
            if (read <= 0) continue;

            var msg = Encoding.UTF8.GetString(buf, 0, (int)read);
            var parts = msg.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            string? action = null;
            string? subsystem = null;
            string? devName = null;

            foreach (var p in parts)
            {
                if (p.StartsWith("ACTION=", StringComparison.Ordinal)) action = p[7..];
                else if (p.StartsWith("SUBSYSTEM=", StringComparison.Ordinal)) subsystem = p[10..];
                else if (p.StartsWith("DEVNAME=", StringComparison.Ordinal)) devName = p[8..];
            }

            if (subsystem != "hidraw" || devName == null || action is not ("add" or "remove"))
            {
                continue;
            }

            var path = devName.StartsWith("/dev/", StringComparison.Ordinal) ? devName : $"/dev/{devName}";
            if (action == "add")
            {
                if (IsBetterJoyVirtualHidraw(path))
                {
                    continue;
                }

                // Wait for systemd-udevd + mtp-probe to finish applying uaccess RW ACLs (up to 2.5s).
                if (!WaitForReadWriteAccess(path, timeoutMs: 2500))
                {
                    _logger?.Log($"Timed out waiting for RW permissions on {path}; attempting open anyway.", LogLevel.Debug);
                }

                if (!_running)
                {
                    continue;
                }

                var found = Manager.EnumerateDevices(0, 0).FirstOrDefault(d => d.Path == path);
                if (!string.IsNullOrEmpty(found.Path) && !IsBetterJoyVirtualHidraw(found.Path))
                {
                    bool alreadyKnown;
                    lock (_knownByPath)
                    {
                        alreadyKnown = _knownByPath.ContainsKey(path);
                        _knownByPath[path] = found;
                    }

                    if (!alreadyKnown)
                    {
                        _callback?.Invoke(found, HotplugEvent.DeviceArrived);
                    }
                }
            }
            else if (action == "remove")
            {
                DeviceInfo info;
                bool had;
                lock (_knownByPath)
                {
                    had = _knownByPath.Remove(path, out info);
                }

                if (!had)
                {
                    info = new DeviceInfo { Path = path, ManufacturerString = "", ProductString = "", SerialNumber = "" };
                }

                _callback?.Invoke(info, HotplugEvent.DeviceLeft);
            }
        }
    }

    private bool WaitForReadWriteAccess(string path, int timeoutMs)
    {
        var waited = 0;
        while (_running && waited < timeoutMs)
        {
            if (Access(path, R_OK | W_OK) == 0)
            {
                return true;
            }

            Thread.Sleep(50);
            waited += 50;
        }

        return Access(path, R_OK | W_OK) == 0;
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        var fd = Interlocked.Exchange(ref _sockFd, -1);
        if (fd >= 0)
        {
            try { _ = Close(fd); } catch { }
        }
        _thread?.Join(400);
        _thread = null;
    }

    public void Dispose() => Stop();
}

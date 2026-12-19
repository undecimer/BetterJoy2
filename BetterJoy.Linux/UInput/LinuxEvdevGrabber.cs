using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using BetterJoy.HIDApi;
using BetterJoy.Logging;
using BetterJoy.Platform;
using static BetterJoy.Linux.UInput.LinuxUinputNative;

namespace BetterJoy.Linux.UInput;

/// <summary>
/// Linux equivalent of HidHide: resolves /dev/hidrawN to its sibling /dev/input/eventM
/// nodes and grabs them with EVIOCGRAB so games/Steam don't receive double input.
/// </summary>
public sealed class LinuxEvdevGrabber : IDeviceHider, IDisposable
{
    private readonly ILogger? _logger;
    private readonly Func<bool> _isEnabled;
    private readonly object _lock = new();
    private readonly Dictionary<string, List<int>> _grabbedByHidraw = [];

    public LinuxEvdevGrabber(Func<bool> isEnabled, ILogger? logger = null)
    {
        _isEnabled = isEnabled;
        _logger = logger;
    }

    public void HideDevice(Device device, string? path = null)
    {
        if (!_isEnabled() || string.IsNullOrWhiteSpace(path) || !path.StartsWith("/dev/hidraw", StringComparison.Ordinal))
        {
            return;
        }

        var eventNodes = FindEventNodesForHidraw(path);
        if (eventNodes.Count == 0)
        {
            return;
        }

        lock (_lock)
        {
            if (_grabbedByHidraw.ContainsKey(path))
            {
                return;
            }

            var fds = new List<int>();
            foreach (var eventPath in eventNodes)
            {
                var fd = Open(eventPath, O_RDWR | O_NONBLOCK);
                if (fd < 0)
                {
                    _logger?.Log($"Could not open {eventPath} for EVIOCGRAB (errno {Marshal.GetLastPInvokeError()}).", LogLevel.Debug);
                    continue;
                }

                if (IoctlInt(fd, EVIOCGRAB, 1) == 0)
                {
                    fds.Add(fd);
                    _logger?.Log($"HidHide (EVIOCGRAB): hiding physical node {eventPath} for {path}.", LogLevel.Info);
                }
                else
                {
                    _ = Close(fd);
                }
            }

            if (fds.Count > 0)
            {
                _grabbedByHidraw[path] = fds;
            }
        }
    }

    public void UnhideDevice(string path)
    {
        lock (_lock)
        {
            if (!_grabbedByHidraw.Remove(path, out var fds))
            {
                return;
            }

            foreach (var fd in fds)
            {
                try { _ = IoctlInt(fd, EVIOCGRAB, 0); } catch { }
                try { _ = Close(fd); } catch { }
            }
        }
    }

    public void UnhideAll()
    {
        lock (_lock)
        {
            foreach (var fds in _grabbedByHidraw.Values)
            {
                foreach (var fd in fds)
                {
                    try { _ = IoctlInt(fd, EVIOCGRAB, 0); } catch { }
                    try { _ = Close(fd); } catch { }
                }
            }
            _grabbedByHidraw.Clear();
        }
    }

    public static List<string> FindEventNodesForHidraw(string hidrawPath)
    {
        var result = new List<string>();
        var name = System.IO.Path.GetFileName(hidrawPath); // e.g. hidraw5
        var inputRoot = $"/sys/class/hidraw/{name}/device/input";
        if (!Directory.Exists(inputRoot))
        {
            return result;
        }

        foreach (var inputDir in Directory.EnumerateDirectories(inputRoot, "input*"))
        {
            foreach (var eventDir in Directory.EnumerateDirectories(inputDir, "event*"))
            {
                var eventName = System.IO.Path.GetFileName(eventDir);
                var devPath = $"/dev/input/{eventName}";
                if (File.Exists(devPath))
                {
                    result.Add(devPath);
                }
            }
        }

        return result;
    }

    public void Dispose() => UnhideAll();
}

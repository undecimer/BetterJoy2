using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using BetterJoy.Controller.Switch2;
using BetterJoy.Logging;
using BetterJoy.Platform;

namespace BetterJoy.Linux.Switch2.Audio;

/// <summary>
/// Manages Pro Controller 2 3.5mm headset audio on Linux (PipeWire/PulseAudio):
/// - Over BLE: wraps the shared <see cref="BleOpusAudioStreamer"/> using <see cref="LinuxPulseSimpleLoopback"/>.
/// - Over USB-C: monitors UAC1 sink/source via pactl, unmutes headphones when plugged, bridges default
///   desktop audio to Pro 2 sink if needed, unmutes/mutes TRRS mic on plug/unplug, and optionally
///   switches/restores the default PipeWire recording source.
/// </summary>
public sealed class LinuxSwitch2AudioBridge : ISwitch2AudioBridge
{
    private readonly ISwitch2Transport _transport;
    private readonly Func<Pro2AudioOptions> _getOptions;
    private readonly Action<string, LogLevel> _log;
    private readonly object _lock = new();
    private readonly AutoResetEvent _signal = new(false);

    private BleOpusAudioStreamer? _bleStreamer;
    private CancellationTokenSource? _cts;
    private Thread? _usbThread;
    private bool _disposed;

    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return (_bleStreamer?.IsRunning ?? false) || (_usbThread is { IsAlive: true });
            }
        }
    }

    public LinuxSwitch2AudioBridge(
        ISwitch2Transport transport,
        Func<Pro2AudioOptions> getOptions,
        Action<string, LogLevel> log)
    {
        _transport = transport;
        _getOptions = getOptions;
        _log = log;
    }

    public void NotifyStateChanged()
    {
        if (!_disposed)
        {
            try { _signal.Set(); } catch { }
        }
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_disposed) return;

            if (!_transport.IsUsb)
            {
                if (!_transport.SupportsBleAudio) return;
                _bleStreamer ??= new BleOpusAudioStreamer(
                    _transport,
                    () =>
                    {
                        var lb = new LinuxPulseSimpleLoopback("@DEFAULT_MONITOR@", _log);
                        if (!lb.IsOpen) { lb.Dispose(); return null; }
                        return lb;
                    },
                    _log);
                _bleStreamer.Start();
                return;
            }

            if (_usbThread is { IsAlive: true }) return;
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _usbThread = new Thread(() => RunUsbAudioLoop(ct))
            {
                IsBackground = true,
                Name = "Switch2-PipeWireUsbAudio"
            };
            _usbThread.Start();
        }
    }

    public void Stop()
    {
        Thread? usbThread;
        lock (_lock)
        {
            _bleStreamer?.Stop();
            _cts?.Cancel();
            usbThread = _usbThread;
            _usbThread = null;
        }

        if (usbThread is { IsAlive: true } && usbThread != Thread.CurrentThread)
        {
            usbThread.Join(1000);
        }

        lock (_lock)
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void RunUsbAudioLoop(CancellationToken ct)
    {
        var waitHandles = new WaitHandle[] { ct.WaitHandle, _signal };
        var lastHeadsetConnected = false;
        string? savedDefaultSource = null;
        string? lastPro2Source = null;
        bool mutedByUs = false;
        Thread? bridgeThread = null;
        CancellationTokenSource? bridgeCts = null;
        string? bridgedTarget = null;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var opts = _getOptions();
                    var plugged = _transport.IsHeadsetConnected || !_transport.HasHeadsetJackDetect;

                    if (plugged && !lastHeadsetConnected)
                    {
                        try { _transport.ReinitializeUsbAudioAsync(ct).GetAwaiter().GetResult(); }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception e) { _log($"USB audio re-init skipped: {e.Message}", LogLevel.Debug); }
                    }
                    lastHeadsetConnected = plugged;

                    // Output sink handling
                    var pro2Sink = FindPactlEndpoint("sinks");
                    var defaultSink = RunPactl("get-default-sink")?.Trim();
                    if (opts.OutputEnabled && plugged && !string.IsNullOrEmpty(pro2Sink))
                    {
                        _ = RunPactl("set-sink-mute", pro2Sink, "0");
                        if (string.Equals(defaultSink, pro2Sink, StringComparison.Ordinal))
                        {
                            StopBridge(ref bridgeCts, ref bridgeThread, ref bridgedTarget);
                        }
                        else if (bridgedTarget != pro2Sink || bridgeThread is not { IsAlive: true })
                        {
                            StopBridge(ref bridgeCts, ref bridgeThread, ref bridgedTarget);
                            bridgeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            var target = pro2Sink;
                            var bct = bridgeCts.Token;
                            bridgedTarget = target;
                            bridgeThread = new Thread(() => RunPcmBridge(target, bct))
                            {
                                IsBackground = true,
                                Name = "pw-usb-bridge"
                            };
                            bridgeThread.Start();
                            _log($"PipeWire bridging default output -> '{target}'.", LogLevel.Info);
                        }
                    }
                    else
                    {
                        StopBridge(ref bridgeCts, ref bridgeThread, ref bridgedTarget);
                    }

                    // Microphone source handling
                    var pro2Source = FindPactlEndpoint("sources");
                    if (!string.IsNullOrEmpty(pro2Source))
                    {
                        lastPro2Source = pro2Source;
                        if (opts.UsbMicEnabled && plugged)
                        {
                            if (mutedByUs)
                            {
                                _ = RunPactl("set-source-mute", pro2Source, "0");
                                mutedByUs = false;
                            }

                            if (opts.AutoSwitchUsbMic)
                            {
                                var curDefault = RunPactl("get-default-source")?.Trim();
                                if (!string.IsNullOrEmpty(curDefault) && curDefault != pro2Source && savedDefaultSource == null)
                                {
                                    savedDefaultSource = curDefault;
                                    _ = RunPactl("set-default-source", pro2Source);
                                    _log($"Auto-switched default PipeWire mic -> '{pro2Source}'.", LogLevel.Info);
                                }
                            }
                        }
                        else
                        {
                            if (savedDefaultSource != null)
                            {
                                _ = RunPactl("set-default-source", savedDefaultSource);
                                _log($"Restored default PipeWire mic -> '{savedDefaultSource}'.", LogLevel.Info);
                                savedDefaultSource = null;
                            }

                            if (opts.UsbMicEnabled && !plugged && !mutedByUs)
                            {
                                _ = RunPactl("set-source-mute", pro2Source, "1");
                                mutedByUs = true;
                            }
                        }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception e)
                {
                    _log($"PipeWire USB audio loop error: {e.Message}", LogLevel.Debug);
                }

                if (WaitHandle.WaitAny(waitHandles, 1000) == 0)
                {
                    break;
                }
            }
        }
        finally
        {
            StopBridge(ref bridgeCts, ref bridgeThread, ref bridgedTarget);
            if (savedDefaultSource != null)
            {
                _ = RunPactl("set-default-source", savedDefaultSource);
            }
            if (mutedByUs && lastPro2Source != null)
            {
                _ = RunPactl("set-source-mute", lastPro2Source, "0");
            }
        }
    }

    private void RunPcmBridge(string sinkName, CancellationToken ct)
    {
        var rec = LinuxPulseSimpleLoopback.OpenRecord("@DEFAULT_MONITOR@", "BetterJoy2 USB Monitor", out _);
        var play = LinuxPulseSimpleLoopback.OpenPlayback(sinkName, "BetterJoy2 Pro 2 Headphones", out _);
        try
        {
            if (rec == IntPtr.Zero || play == IntPtr.Zero) return;
            var buf = new byte[1920];
            while (!ct.IsCancellationRequested)
            {
                if (LinuxPulseSimpleLoopback.SimpleRead(rec, ref MemoryMarshal.GetArrayDataReference(buf), (nuint)buf.Length, out _) < 0)
                    break;
                if (LinuxPulseSimpleLoopback.SimpleWrite(play, ref MemoryMarshal.GetArrayDataReference(buf), (nuint)buf.Length, out _) < 0)
                    break;
            }
        }
        finally
        {
            if (rec != IntPtr.Zero) LinuxPulseSimpleLoopback.SimpleFree(rec);
            if (play != IntPtr.Zero) LinuxPulseSimpleLoopback.SimpleFree(play);
        }
    }

    private static void StopBridge(ref CancellationTokenSource? cts, ref Thread? thread, ref string? target)
    {
        cts?.Cancel();
        if (thread is { IsAlive: true }) thread.Join(500);
        cts?.Dispose();
        cts = null;
        thread = null;
        target = null;
    }

    private static string? FindPactlEndpoint(string kind)
    {
        var output = RunPactl("list", "short", kind);
        if (string.IsNullOrEmpty(output)) return null;

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (kind == "sources" && line.Contains(".monitor", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (line.Contains("057e", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("2069", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Switch_2_Pro_Controller", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Nintendo", StringComparison.OrdinalIgnoreCase) && line.Contains("Pro", StringComparison.OrdinalIgnoreCase))
            {
                var cols = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
                if (cols.Length >= 2)
                {
                    return cols[1].Trim();
                }
            }
        }

        return null;
    }

    private static string? RunPactl(params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("pactl")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var arg in args)
            {
                psi.ArgumentList.Add(arg);
            }
            using var proc = Process.Start(psi);
            if (proc == null) return null;
            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(1500);
            return proc.ExitCode == 0 ? output : null;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Stop();
        _bleStreamer?.Dispose();
        _signal.Dispose();
    }
}

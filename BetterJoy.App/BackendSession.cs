using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using BetterJoy.Linux;
using BetterJoy.Linux.Ipc;
using BetterJoy.Linux.Setup;
using BetterJoy.Linux.Switch2.Ble;

namespace BetterJoy.App;

public sealed record StructuredLogEntry(DateTime Timestamp, string Level, string Message, string Formatted);

/// <summary>
/// Shared UI-agnostic backend session connecting to either a running
/// <c>betterjoy run</c> daemon via Unix domain socket IPC or an in-process
/// <see cref="BetterJoyLinuxEngine"/> instance.
/// </summary>
public sealed class BackendSession : IDisposable
{
    private const int MaxLogEntries = 500;
    private readonly LinuxDaemonIpcClient _ipcClient = new();
    private readonly StringBuilder _logBuffer = new();
    private readonly List<StructuredLogEntry> _logEntries = [];
    private readonly object _logLock = new();

    private BetterJoyLinuxEngine? _inProcessEngine;
    private LinuxDaemonIpcServer? _inProcessIpc;
    private Action<LogLine>? _logEmittedHandler;
    private Action? _stateChangedHandler;
    private Action? _onShowUi;
    private Action? _onShutdownRequested;
    private volatile bool _shuttingDown;

    public event Action<EngineStatusSnapshot>? StatusChanged;
    public event Action<string>? LogLineAppended;
    public event Action<StructuredLogEntry>? LogEntryAppended;
    public event Action? LogsCleared;

    public IReadOnlyList<StructuredLogEntry> GetLogEntries()
    {
        lock (_logLock)
        {
            return [.. _logEntries];
        }
    }

    public IReadOnlyList<DiagnosticCheckItem> GetDiagnostics()
        => LinuxSystemSetup.RunDiagnostics(LastStatus);

    public void ClearLogs()
    {
        lock (_logLock)
        {
            _logBuffer.Clear();
            _logEntries.Clear();
        }
        LogsCleared?.Invoke();
    }

    public void SetHostCallbacks(Action? onShowUi, Action? onShutdownRequested)
    {
        _onShowUi = onShowUi;
        _onShutdownRequested = onShutdownRequested;
    }

    public bool UsingDaemon { get; private set; }
    public bool IsShuttingDown => _shuttingDown;
    public string ModeLabel { get; private set; } = "Starting...";
    public EngineStatusSnapshot? LastStatus { get; private set; }

    public string LogsText
    {
        get
        {
            lock (_logLock)
            {
                return _logBuffer.ToString();
            }
        }
    }

    public async Task InitializeAsync()
    {
        var daemonStatus = await _ipcClient.TryGetStatusAsync().ConfigureAwait(false);
        if (daemonStatus != null)
        {
            UsingDaemon = true;
            ModeLabel = "Daemon IPC";
            LastStatus = daemonStatus;
            AppendLog("Connected to running betterjoy daemon via IPC socket.");
            StatusChanged?.Invoke(daemonStatus);

            try
            {
                var tailResp = await _ipcClient.CallAsync(new IpcRequest("logs.tail", "60")).ConfigureAwait(false);
                if (tailResp.Ok && tailResp.Data != null)
                {
                    var lines = tailResp.Data.Value.Deserialize<List<LogLine>>();
                    if (lines != null)
                    {
                        foreach (var line in lines)
                        {
                            AppendStructuredLog(line.Timestamp, line.Level, line.Message);
                        }
                    }
                }
            }
            catch
            {
                // Older daemon or transient read error; live status remains active.
            }

            return;
        }

        UsingDaemon = false;
        ModeLabel = "In-Process";

        var engine = new BetterJoyLinuxEngine();
        _inProcessEngine = engine;

        _logEmittedHandler = line =>
        {
            if (_shuttingDown) return;
            AppendStructuredLog(line.Timestamp, line.Level, line.Message);
        };
        _stateChangedHandler = () =>
        {
            if (_shuttingDown) return;
            var current = _inProcessEngine;
            if (current != null)
            {
                var snapshot = current.GetStatus();
                LastStatus = snapshot;
                StatusChanged?.Invoke(snapshot);
            }
        };

        engine.LogEmitted += _logEmittedHandler;
        engine.StateChanged += _stateChangedHandler;
        engine.Start();

        try
        {
            _inProcessIpc = new LinuxDaemonIpcServer(
                engine,
                onShowUi: _onShowUi,
                onShutdownRequested: _onShutdownRequested);
            _inProcessIpc.Start();
        }
        catch (Exception ex)
        {
            AppendLog($"IPC server unavailable: {ex.Message}");
        }

        var initialStatus = engine.GetStatus();
        LastStatus = initialStatus;
        StatusChanged?.Invoke(initialStatus);
    }

    public async Task<EngineStatusSnapshot?> RefreshStatusAsync()
    {
        if (_shuttingDown)
        {
            return null;
        }

        if (UsingDaemon)
        {
            var status = await _ipcClient.TryGetStatusAsync().ConfigureAwait(false);
            if (status != null)
            {
                LastStatus = status;
                StatusChanged?.Invoke(status);
            }
            return status;
        }

        var engine = _inProcessEngine;
        if (engine != null)
        {
            var status = engine.GetStatus();
            LastStatus = status;
            StatusChanged?.Invoke(status);
            return status;
        }

        return null;
    }

    public async Task<IReadOnlyDictionary<string, string>?> GetConfigAsync()
    {
        if (UsingDaemon)
        {
            var resp = await _ipcClient.CallAsync(new IpcRequest("config.get")).ConfigureAwait(false);
            if (resp.Ok && resp.Data != null)
            {
                return resp.Data.Value.Deserialize<Dictionary<string, string>>();
            }
            return null;
        }

        return _inProcessEngine?.ConfigProvider.GetAll();
    }

    public async Task SetConfigAsync(string key, string value)
    {
        try
        {
            if (UsingDaemon)
            {
                var resp = await _ipcClient.CallAsync(new IpcRequest("config.set", key, value)).ConfigureAwait(false);
                if (!resp.Ok)
                {
                    AppendLog($"Failed to update {key}: {resp.Error}");
                    return;
                }
            }
            else
            {
                _inProcessEngine?.SetConfigValue(key, value);
            }

            AppendLog($"Setting updated: {key} = {value}");
        }
        catch (Exception ex)
        {
            AppendLog($"Failed to update {key}: {ex.Message}");
        }
    }

    public async Task SetControllerModeAsync(string path, string modeTag)
    {
        try
        {
            if (UsingDaemon)
            {
                var resp = await _ipcClient.CallAsync(new IpcRequest("controller.mode", path, modeTag)).ConfigureAwait(false);
                if (!resp.Ok)
                {
                    throw new InvalidOperationException(resp.Error);
                }
            }
            else
            {
                _inProcessEngine?.SetControllerOutputMode(path, modeTag);
            }

            AppendLog($"Controller output mode updated: {modeTag}");
        }
        catch (Exception ex)
        {
            AppendLog($"Failed to set controller mode: {ex.Message}");
        }

        await RefreshStatusAsync().ConfigureAwait(false);
    }

    public async Task SetControllerGyroModeAsync(string path, string modeTag)
    {
        try
        {
            if (UsingDaemon)
            {
                var resp = await _ipcClient.CallAsync(new IpcRequest("controller.gyro", path, modeTag)).ConfigureAwait(false);
                if (!resp.Ok)
                {
                    throw new InvalidOperationException(resp.Error);
                }
            }
            else
            {
                _inProcessEngine?.SetControllerGyroMode(path, modeTag);
            }

            AppendLog($"Controller gyro mode updated: {modeTag}");
        }
        catch (Exception ex)
        {
            AppendLog($"Failed to set controller gyro mode: {ex.Message}");
        }

        await RefreshStatusAsync().ConfigureAwait(false);
    }

    public async Task SetControllerOpticalMouseAsync(string path, string stateTag)
    {
        try
        {
            if (UsingDaemon)
            {
                var resp = await _ipcClient.CallAsync(new IpcRequest("controller.optical_mouse", path, stateTag)).ConfigureAwait(false);
                if (!resp.Ok)
                {
                    throw new InvalidOperationException(resp.Error);
                }
            }
            else
            {
                _inProcessEngine?.SetControllerOpticalMouse(path, stateTag);
            }

            AppendLog($"Controller optical mouse updated: {stateTag}");
        }
        catch (Exception ex)
        {
            AppendLog($"Failed to set optical mouse mode: {ex.Message}");
        }

        await RefreshStatusAsync().ConfigureAwait(false);
    }

    public async Task<string?> PairSwitch2Async(int timeoutSec = 15)
    {
        AppendLog($"Starting Switch 2 BLE pairing scan ({timeoutSec}s)...");
        try
        {
            string? result;
            if (UsingDaemon)
            {
                var resp = await _ipcClient.CallAsync(new IpcRequest("pair", TimeoutSec: timeoutSec)).ConfigureAwait(false);
                if (!resp.Ok)
                {
                    throw new InvalidOperationException(resp.Error);
                }
                result = resp.Data?.GetProperty("paired").GetString();
            }
            else if (_inProcessEngine != null)
            {
                result = await _inProcessEngine.PairSwitch2Async(TimeSpan.FromSeconds(timeoutSec)).ConfigureAwait(false);
            }
            else
            {
                result = null;
            }

            AppendLog(string.IsNullOrEmpty(result)
                ? $"No Switch 2 controller paired within {timeoutSec} seconds."
                : $"Paired: {result}");

            return result;
        }
        catch (Exception ex)
        {
            AppendLog($"BLE pairing error: {ex.Message}");
            throw;
        }
        finally
        {
            await RefreshStatusAsync().ConfigureAwait(false);
        }
    }

    public async Task RunActionAsync(string method, string path)
    {
        try
        {
            if (UsingDaemon)
            {
                _ = await _ipcClient.CallAsync(new IpcRequest(method, path)).ConfigureAwait(false);
            }
            else if (_inProcessEngine != null)
            {
                switch (method)
                {
                    case "locate": _inProcessEngine.Locate(path); break;
                    case "join": _inProcessEngine.JoinOrSplit(path); break;
                    case "disconnect": _inProcessEngine.Disconnect(path); break;
                }
            }
        }
        catch (Exception ex)
        {
            AppendLog($"Action {method} failed: {ex.Message}");
        }

        await RefreshStatusAsync().ConfigureAwait(false);
    }

    public async Task<(bool Ok, string Message)> UpdateSystemRulesAsync()
    {
        AppendLog("Updating BetterJoy2 system udev rules (/dev/uinput + /dev/uhid)...");
        try
        {
            var result = await LinuxSystemSetup.UpgradeSystemRulesAsync().ConfigureAwait(false);
            AppendLog(result.Message);

            if (result.Ok)
            {
                if (UsingDaemon)
                {
                    _ = await _ipcClient.CallAsync(new IpcRequest("system.reload_rules")).ConfigureAwait(false);
                }
                else
                {
                    _inProcessEngine?.RefreshVirtualControllersAfterRulesUpdate();
                }
            }

            return (result.Ok, result.Message);
        }
        catch (Exception ex)
        {
            AppendLog($"System rules update error: {ex.Message}");
            return (false, ex.Message);
        }
        finally
        {
            await RefreshStatusAsync().ConfigureAwait(false);
        }
    }

    public void RunDoctor()
    {
        AppendStructuredLog(DateTime.Now, "Info", "=== BetterJoy2 Linux Doctor ===");
        foreach (var item in GetDiagnostics())
        {
            var (tag, lvl) = item.Severity switch
            {
                DiagnosticSeverity.Ok => ("OK", "Info"),
                DiagnosticSeverity.Info => ("INFO", "Info"),
                DiagnosticSeverity.Warning => ("WARN", "Warning"),
                _ => ("FAIL", "Error")
            };
            AppendStructuredLog(DateTime.Now, lvl, $"[{tag}] {item.Title}: {item.Detail}");
        }
    }

    public void AppendLog(string line)
    {
        var level = line.Contains("[Error]", StringComparison.OrdinalIgnoreCase) || line.Contains("[FAIL]", StringComparison.OrdinalIgnoreCase)
            ? "Error"
            : (line.Contains("[Warning]", StringComparison.OrdinalIgnoreCase) || line.Contains("[WARN]", StringComparison.OrdinalIgnoreCase)
                ? "Warning"
                : (line.Contains("[Debug]", StringComparison.OrdinalIgnoreCase) ? "Debug" : "Info"));
        AppendStructuredLog(DateTime.Now, level, line, alreadyFormatted: true);
    }

    private void AppendStructuredLog(DateTime timestamp, string level, string message, bool alreadyFormatted = false)
    {
        if (_shuttingDown) return;
        var formatted = alreadyFormatted ? message : $"{timestamp:HH:mm:ss} [{level}] {message}";
        var entry = new StructuredLogEntry(timestamp, level, message, formatted);

        lock (_logLock)
        {
            _logBuffer.AppendLine(formatted);
            if (_logBuffer.Length > 24000)
            {
                _logBuffer.Remove(0, 8000);
            }
            _logEntries.Add(entry);
            if (_logEntries.Count > MaxLogEntries)
            {
                _logEntries.RemoveAt(0);
            }
        }

        LogLineAppended?.Invoke(formatted);
        LogEntryAppended?.Invoke(entry);
    }

    public void ShutdownSync(bool stopRemoteDaemon = false)
    {
        if (_shuttingDown) return;
        _shuttingDown = true;

        if (UsingDaemon && stopRemoteDaemon)
        {
            try
            {
                Task.Run(() => _ipcClient.TryRequestShutdownAsync(1500)).Wait(TimeSpan.FromSeconds(2));
            }
            catch { }
        }

        try { _inProcessIpc?.Dispose(); } catch { }
        _inProcessIpc = null;

        var engine = _inProcessEngine;
        _inProcessEngine = null;
        if (engine != null)
        {
            if (_logEmittedHandler != null) engine.LogEmitted -= _logEmittedHandler;
            if (_stateChangedHandler != null) engine.StateChanged -= _stateChangedHandler;
            try { Task.Run(() => engine.StopAsync()).Wait(TimeSpan.FromSeconds(5)); } catch { }
            try { engine.Dispose(); } catch { }
        }
    }

    public void Dispose() => ShutdownSync();
}

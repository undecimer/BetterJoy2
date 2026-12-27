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

/// <summary>
/// Shared UI-agnostic backend session connecting to either a running
/// <c>betterjoy run</c> daemon via Unix domain socket IPC or an in-process
/// <see cref="BetterJoyLinuxEngine"/> instance.
/// </summary>
public sealed class BackendSession : IDisposable
{
    private readonly LinuxDaemonIpcClient _ipcClient = new();
    private readonly StringBuilder _logBuffer = new();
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
                            AppendLog($"{line.Timestamp:HH:mm:ss} [{line.Level}] {line.Message}");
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
            AppendLog($"{line.Timestamp:HH:mm:ss} [{line.Level}] {line.Message}");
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
        AppendLog("=== BetterJoy2 Linux Doctor ===");
        var rules = LinuxSystemSetup.CheckStatus();
        if (rules.UinputAccessible)
        {
            AppendLog("[OK] /dev/uinput read/write available");
        }
        else
        {
            AppendLog("[FAIL] /dev/uinput unavailable — click 'Update System Rules' or run 'betterjoy setup-udev'");
        }

        if (rules.UhidAccessible)
        {
            AppendLog("[OK] /dev/uhid read/write available (native Switch Pro / DualSense / DS4 HID + Gyro + HD Rumble)");
        }
        else
        {
            AppendLog("[WARN] /dev/uhid unavailable — click 'Update System Rules' or run 'betterjoy setup-udev' to enable native HID Gyro & HD Rumble");
        }

        foreach (var lib in new[] { "libhidapi-hidraw.so.0", "libusb-1.0.so.0", "libpulse-simple.so.0", "libgtk-4.so.1", "libadwaita-1.so.0" })
        {
            if (NativeLibrary.TryLoad(lib, out var h))
            {
                NativeLibrary.Free(h);
                AppendLog($"[OK] {lib}");
            }
            else
            {
                var level = lib is "libgtk-4.so.1" or "libadwaita-1.so.0" ? "INFO" : "FAIL";
                AppendLog($"[{level}] {lib} missing");
            }
        }

        if (rules.InstalledRulesVersion >= rules.RequiredRulesVersion)
        {
            AppendLog($"[OK] udev rules v{rules.InstalledRulesVersion} (up to date)");
        }
        else if (rules.InstalledRulesVersion == 0)
        {
            AppendLog($"[WARN] udev rules missing (required v{rules.RequiredRulesVersion}) — click 'Update System Rules' or run 'betterjoy setup-udev'");
        }
        else
        {
            AppendLog($"[WARN] udev rules v{rules.InstalledRulesVersion} -> v{rules.RequiredRulesVersion} update available — click 'Update System Rules' or run 'betterjoy setup-udev'");
        }

        AppendLog(LinuxBleScanner.HasSystemBluetoothAdapter()
            ? "[OK] Bluetooth adapter detected"
            : "[WARN] No Bluetooth adapter in /sys/class/bluetooth (USB-C still works)");

        AppendLog(LinuxSystemSetup.AreBleIntervalsOptimized()
            ? "[OK] BlueZ [LE] low-latency polling intervals configured (67–133 Hz)"
            : "[INFO] BlueZ [LE] polling intervals at default (~18 Hz) — click 'Update System Rules' to optimize to 67–133 Hz");
    }

    public void AppendLog(string line)
    {
        if (_shuttingDown) return;
        lock (_logLock)
        {
            _logBuffer.AppendLine(line);
            if (_logBuffer.Length > 24000)
            {
                _logBuffer.Remove(0, 8000);
            }
        }

        LogLineAppended?.Invoke(line);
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

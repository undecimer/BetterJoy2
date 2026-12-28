using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using BetterJoy.Config;
using BetterJoy.Controller;
using BetterJoy.Controller.Mapping;
using BetterJoy.Controller.Switch2;
using BetterJoy.Hardware.SubCommand;
using BetterJoy.HIDApi;
using BetterJoy.Linux.Config;
using BetterJoy.Linux.Hid;
using BetterJoy.Linux.Setup;
using BetterJoy.Linux.Switch2.Audio;
using BetterJoy.Linux.Switch2.Ble;
using BetterJoy.Linux.Switch2.Usb;
using BetterJoy.Linux.Uhid;
using BetterJoy.Linux.UInput;
using BetterJoy.Logging;
using BetterJoy.Network.Server;
using BetterJoy.Platform;

namespace BetterJoy.Linux;

public sealed record ControllerSnapshot(
    int PadId,
    string Path,
    string SerialOrMac,
    string Name,
    string Type,
    string Transport,
    string Battery,
    bool Charging,
    bool IsJoined,
    bool IsJoycon,
    bool IsLeft,
    bool IsPro2,
    bool HeadsetConnected,
    string? JoinedWith,
    string State,
    string EffectiveOutputMode = "xbox360",
    string? OutputModeOverride = null,
    int PlayerNumber = 1,
    string BodyColorHex = "#2D3138",
    string ButtonColorHex = "#E4E7EC",
    string AccentColorHex = "#4B525E",
    int BatteryPercent = -1,
    string? GyroModeOverride = null,
    bool? OpticalMouseOverride = null);

public sealed record EngineStatusSnapshot(
    string Version,
    bool Running,
    bool MotionServerRunning,
    string MotionServerEndpoint,
    bool BluetoothAdapterAvailable,
    string? BluetoothAdapterMac,
    IReadOnlyList<ControllerSnapshot> Controllers,
    bool SystemRulesUpToDate = true,
    int InstalledUdevRulesVersion = LinuxSystemSetup.CurrentUdevRulesVersion,
    int RequiredUdevRulesVersion = LinuxSystemSetup.CurrentUdevRulesVersion,
    bool UinputAccessible = true,
    bool UhidAccessible = true,
    string? SystemRulesSummary = null,
    string? ProtonCompatWarningGame = null,
    string? ProtonCompatWarningMode = null,
    bool BlePassiveMonitorActive = false);

public sealed record LogLine(DateTime Timestamp, string Level, string Message);

internal sealed class LinuxVirtualGamepadFactory(ILogger? logger) : IVirtualGamepadFactory
{
    private int _warnedUhidMissing;

    public void ResetWarnings() => Interlocked.Exchange(ref _warnedUhidMissing, 0);

    private bool UseUhid()
    {
        if (LinuxUhidNative.CanOpenUhid())
        {
            return true;
        }

        if (Interlocked.Exchange(ref _warnedUhidMissing, 1) == 0)
        {
            logger?.Log("/dev/uhid unavailable — click 'Update System Rules' in BetterJoy2 or run 'betterjoy setup-udev' to enable kernel HID Gyro & HD Rumble; using /dev/uinput fallback.", LogLevel.Warning);
        }

        return false;
    }

    public IOutputControllerXbox360 CreateXbox360(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null)
        => new LinuxUinputXbox360(vendorId, productId, name, mac);

    public IOutputControllerDualShock4 CreateDualShock4(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null)
        => UseUhid()
            ? new LinuxUhidDualShock4(vendorId, productId, name, mac)
            : new LinuxUinputDualShock4(vendorId, productId, name, mac);

    public IOutputControllerDualSense CreateDualSense(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null)
        => UseUhid()
            ? new LinuxUhidDualSense(vendorId, productId, name, mac)
            : new LinuxUinputDualSense(vendorId, productId, name, mac);

    public IOutputControllerSwitchPro CreateSwitchPro(ushort? vendorId = null, ushort? productId = null, string? name = null, string? mac = null)
        => UseUhid()
            ? new LinuxUhidSwitchPro(vendorId, productId, name, mac)
            : new LinuxUinputSwitchPro(vendorId, productId, name, mac);
}

internal sealed class LinuxSwitch2PlatformProvider(Func<LinuxSwitch2BleManager?> getBleManager) : ISwitch2PlatformProvider
{
    public ISwitch2Transport CreateUsbTransport(Device device, ushort productId, ILogger? logger)
        => new LinuxSwitch2UsbTransport(device, productId, logger);

    public ISwitch2AudioBridge? CreateAudioBridge(ISwitch2Transport transport, Func<Pro2AudioOptions> getOptions, Action<string, LogLevel> log)
        => new LinuxSwitch2AudioBridge(transport, getOptions, log);

    public IDisposable? StartBleDiscovery(ILogger? logger, JoyconManager manager, IControllerUiHost uiHost)
    {
        var ble = getBleManager();
        ble?.Start();
        return ble;
    }
}

public sealed class BetterJoyLinuxEngine : IControllerUiHost, IDisposable
{
    public const string VersionString = "v9.0.0-rc.3";

    private readonly JsonConfigProvider _configProvider;
    private readonly Logger _logger;
    private readonly ConcurrentQueue<LogLine> _recentLogs = new();
    private readonly LinuxUinputInjector _injector;
    private readonly LinuxEvdevGrabber _evdevGrabber;
    private readonly LinuxHidHotplugMonitor _hotplugMonitor;
    private readonly LinuxUPowerBatteryManager _upowerBattery;
    private readonly List<KeyValuePair<string, short[]>> _motionCal = [];
    private readonly List<KeyValuePair<string, ushort[]>> _stickCal = [];

    private ProgramConfig _programConfig;
    private LinuxVirtualGamepadFactory? _gamepadFactory;
    private JoyconManager? _manager;
    private UdpServer? _udpServer;
    private LinuxSwitch2BleManager? _bleManager;
    private LinuxSwitch2UsbManager? _usbManager;
    private bool _running;
    private bool _disposed;

    public bool AllowCalibration => true;
    public JsonConfigProvider ConfigProvider => _configProvider;
    public ILogger Logger => _logger;
    public bool IsRunning => _running;

    public event Action? StateChanged;
    public event Action<LogLine>? LogEmitted;

    public BetterJoyLinuxEngine(string? configPath = null, string? logPath = null)
    {
        _configProvider = new JsonConfigProvider(configPath);
        Directory.CreateDirectory(JsonConfigProvider.DefaultConfigDirectory);

        var resolvedLog = logPath ?? Path.Combine(
            Environment.GetEnvironmentVariable("XDG_STATE_HOME")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state"),
            "betterjoy",
            "betterjoy.log");
        Directory.CreateDirectory(Path.GetDirectoryName(resolvedLog)!);

        _logger = new Logger(resolvedLog);
        _logger.OnMessageLogged += OnMessageLogged;

        _programConfig = new ProgramConfig(_logger);
        _injector = new LinuxUinputInjector(_logger);
        _evdevGrabber = new LinuxEvdevGrabber(() => _programConfig.UseHIDHide, _logger);
        _hotplugMonitor = new LinuxHidHotplugMonitor(_logger);
        _upowerBattery = new LinuxUPowerBatteryManager(_logger);
    }

    private void OnMessageLogged(string message, LogLevel level, Exception? ex)
    {
        var full = ex == null ? message : $"{message} ({ex.Message})";
        var line = new LogLine(DateTime.Now, level.ToString(), full);
        _recentLogs.Enqueue(line);
        while (_recentLogs.Count > 300)
        {
            _recentLogs.TryDequeue(out _);
        }
        LogEmitted?.Invoke(line);
    }

    public void Start()
    {
        if (_running) return;

        Settings.SettingsPath = Path.Combine(JsonConfigProvider.DefaultConfigDirectory, "settings");
        RuntimeContext.ConfigProvider = _configProvider;
        RuntimeContext.VirtualDeviceFilter = info =>
            LinuxHidHotplugMonitor.IsBetterJoyVirtualHidraw(info.Path) ||
            (_programConfig.UseHIDHide &&
             info.BusType == BetterJoy.HIDApi.Native.BusType.USB &&
             info.VendorId == Ns2Protocol.VendorId &&
             (info.ProductId == Ns2Protocol.PidPro2 || info.ProductId == Ns2Protocol.PidGameCubeNso));
        _gamepadFactory = new LinuxVirtualGamepadFactory(_logger);
        RuntimeContext.GamepadFactory = _gamepadFactory;
        RuntimeContext.InputInjector = _injector;
        RuntimeContext.DeviceHider = _evdevGrabber;
        RuntimeContext.Switch2Platform = new LinuxSwitch2PlatformProvider(() => _bleManager);
        RuntimeContext.DefaultCaptureKeyCode = 99; // KEY_SYSRQ

        _programConfig = new ProgramConfig(_logger);
        _programConfig.Update();

        Settings.Init(_motionCal, _stickCal);

        _manager = new JoyconManager(_logger, this);
        _udpServer = new UdpServer(_logger, _manager.Controllers);
        RuntimeContext.Mgr = _manager;
        RuntimeContext.Server = _udpServer;

        if (_programConfig.MotionServer)
        {
            _udpServer.Start(_programConfig.IP, _programConfig.Port);
        }
        else
        {
            _logger.Log("Motion server is OFF.");
        }

        Manager.SetHotplugMonitor(_hotplugMonitor);
        _manager.Start();

        _bleManager = new LinuxSwitch2BleManager(_logger, _manager, this, _programConfig.AutoDiscoverSwitch2Ble);
        _bleManager.Start();

        _usbManager = new LinuxSwitch2UsbManager(_logger, _manager, this, () => _programConfig.UseHIDHide);
        _usbManager.Start();

        if (!string.IsNullOrEmpty(_bleManager.AdapterMac))
        {
            try
            {
                RuntimeContext.BtMac = PhysicalAddress.Parse(_bleManager.AdapterMac.Replace(":", ""));
            }
            catch { }
        }

        _running = true;
        _logger.Log($"BetterJoy2 Linux {VersionString} ready.");
        StateChanged?.Invoke();
    }

    public async Task StopAsync()
    {
        if (!_running) return;
        _running = false;

        _usbManager?.Dispose();
        _usbManager = null;

        _bleManager?.Dispose();
        _bleManager = null;

        if (_manager != null)
        {
            await _manager.Stop().ConfigureAwait(false);
        }

        if (_udpServer != null)
        {
            await _udpServer.Stop().ConfigureAwait(false);
        }

        _evdevGrabber.UnhideAll();
        _upowerBattery.Dispose();
        _injector.Dispose();
        StateChanged?.Invoke();
    }

    public EngineStatusSnapshot GetStatus()
    {
        var list = new List<ControllerSnapshot>();
        if (_manager != null)
        {
            foreach (var c in _manager.Controllers)
            {
                var transport = c.Path.StartsWith("ble://", StringComparison.OrdinalIgnoreCase)
                    ? "BLE"
                    : (c.IsUSB ? "USB-C" : "BT");

                list.Add(new ControllerSnapshot(
                    PadId: c.PadId,
                    Path: c.Path,
                    SerialOrMac: c.SerialOrMac,
                    Name: c.GetControllerName(),
                    Type: c.Type.ToString(),
                    Transport: transport,
                    Battery: c.Battery.ToString(),
                    Charging: c.Charging,
                    IsJoined: c.IsJoined,
                    IsJoycon: c.IsJoycon,
                    IsLeft: c.IsLeft,
                    IsPro2: c.Type == Joycon.ControllerType.Pro2,
                    HeadsetConnected: c is Switch2Device sw2 && sw2.IsHeadsetConnected,
                    JoinedWith: c.Other != null && c.Other != c ? c.Other.Path : null,
                    State: c.State.ToString(),
                    EffectiveOutputMode: c.EffectiveOutputMode.ToConfigString(),
                    OutputModeOverride: c.OutputModeOverride?.ToConfigString(),
                    PlayerNumber: _manager.GetLogicalPlayerIndex(c) + 1,
                    BodyColorHex: c.BodyColorHex,
                    ButtonColorHex: c.ButtonColorHex,
                    AccentColorHex: c.AccentColorHex,
                    BatteryPercent: c.BatteryPercent,
                    GyroModeOverride: c.GyroModeOverride,
                    OpticalMouseOverride: c.OpticalMouseOverride));
            }
        }

        var rules = LinuxSystemSetup.CheckStatus();
        var protonWarning = LinuxProtonCompatDetector.DetectActiveConflict(list);

        return new EngineStatusSnapshot(
            Version: VersionString,
            Running: _running,
            MotionServerRunning: _udpServer?.Running ?? false,
            MotionServerEndpoint: $"{_programConfig.IP}:{_programConfig.Port}",
            BluetoothAdapterAvailable: _bleManager?.AdapterAvailable ?? LinuxBleScanner.HasSystemBluetoothAdapter(),
            BluetoothAdapterMac: _bleManager?.AdapterMac,
            Controllers: list,
            SystemRulesUpToDate: rules.IsUpToDate,
            InstalledUdevRulesVersion: rules.InstalledRulesVersion,
            RequiredUdevRulesVersion: rules.RequiredRulesVersion,
            UinputAccessible: rules.UinputAccessible,
            UhidAccessible: rules.UhidAccessible,
            SystemRulesSummary: rules.Summary,
            ProtonCompatWarningGame: protonWarning?.GameName,
            ProtonCompatWarningMode: protonWarning?.AffectedModes,
            BlePassiveMonitorActive: _bleManager?.UsingPassiveMonitor ?? false);
    }

    public SystemRulesStatus RefreshVirtualControllersAfterRulesUpdate()
    {
        _gamepadFactory?.ResetWarnings();
        var rules = LinuxSystemSetup.CheckStatus();
        _logger.Log($"[SystemRules] Reloaded: rules=v{rules.InstalledRulesVersion}/v{rules.RequiredRulesVersion}, uinput={rules.UinputAccessible}, uhid={rules.UhidAccessible}", LogLevel.Info);

        if (_manager != null)
        {
            foreach (var c in _manager.Controllers.ToArray())
            {
                if (c.IsJoined && !c.IsLeft) continue;
                if (!c.IsDeviceReady) continue;
                c.DisconnectViGEm();
                c.ConnectViGEm();
            }
        }

        StateChanged?.Invoke();
        return rules;
    }

    public IReadOnlyList<LogLine> GetRecentLogs(int count = 100)
    {
        var all = _recentLogs.ToArray();
        return all.Length <= count ? all : all[^count..];
    }

    public Task<string?> PairSwitch2Async(TimeSpan timeout, CancellationToken ct = default)
    {
        if (_bleManager == null)
        {
            throw new InvalidOperationException("Engine is not running.");
        }
        return _bleManager.PairAsync(timeout, ct);
    }

    public bool JoinOrSplit(string idOrPath)
    {
        if (_manager == null) return false;
        var controller = FindController(idOrPath);
        if (controller == null) return false;
        var ok = _manager.JoinOrSplitJoycon(controller);
        if (ok) StateChanged?.Invoke();
        return ok;
    }

    public bool Locate(string idOrPath)
    {
        var controller = FindController(idOrPath);
        if (controller == null) return false;
        _ = Task.Run(async () =>
        {
            controller.SetRumble(160, 320, 0.8f, 0.8f);
            await Task.Delay(350);
            controller.SetRumble(160, 320, 0f, 0f);
        });
        return true;
    }

    public bool Disconnect(string idOrPath)
    {
        var controller = FindController(idOrPath);
        if (controller == null) return false;
        controller.Drop(false, false);
        StateChanged?.Invoke();
        return true;
    }

    public bool SetControllerOutputMode(string idOrPath, string? modeOrDefault)
    {
        var controller = FindController(idOrPath);
        if (controller == null) return false;

        if (string.IsNullOrWhiteSpace(modeOrDefault) ||
            string.Equals(modeOrDefault.Trim(), "default", StringComparison.OrdinalIgnoreCase))
        {
            controller.SetOutputModeOverride(null);
            _logger.Log($"[P{controller.PadId + 1}] Output mode set to Default (global).");
        }
        else if (ControllerOutputModeExtensions.TryParse(modeOrDefault, out var parsed))
        {
            controller.SetOutputModeOverride(parsed);
            _logger.Log($"[P{controller.PadId + 1}] Output mode set to {parsed.ToDisplayName()}.");
        }
        else
        {
            throw new ArgumentException($"Unknown output mode '{modeOrDefault}'. Valid values: default, xbox360, ds4, dualsense, switchpro, none.");
        }

        StateChanged?.Invoke();
        return true;
    }

    public bool SetControllerGyroMode(string idOrPath, string? modeOrDefault)
    {
        var controller = FindController(idOrPath);
        if (controller == null) return false;

        controller.SetGyroModeOverride(modeOrDefault);
        var label = controller.GyroModeOverride ?? "default";
        _logger.Log($"[P{controller.PadId + 1}] Gyro mode override set to {label}.");
        StateChanged?.Invoke();
        return true;
    }

    public bool SetControllerOpticalMouse(string idOrPath, string? stateOrDefault)
    {
        var controller = FindController(idOrPath);
        if (controller == null) return false;

        bool? enabled = null;
        if (!string.IsNullOrWhiteSpace(stateOrDefault) &&
            !string.Equals(stateOrDefault.Trim(), "default", StringComparison.OrdinalIgnoreCase))
        {
            if (bool.TryParse(stateOrDefault.Trim(), out var parsed))
            {
                enabled = parsed;
            }
            else
            {
                throw new ArgumentException($"Unknown optical mouse value '{stateOrDefault}'. Valid values: default, true, false.");
            }
        }

        controller.SetOpticalMouseOverride(enabled);
        _logger.Log($"[P{controller.PadId + 1}] Optical desk mouse set to {(enabled.HasValue ? enabled.Value.ToString().ToLowerInvariant() : "default")}.");
        StateChanged?.Invoke();
        return true;
    }

    public void SetConfigValue(string key, string value)
    {
        if (string.Equals(key, "OutputMode", StringComparison.OrdinalIgnoreCase) &&
            ControllerOutputModeExtensions.TryParse(value, out var mode))
        {
            _configProvider.SetValue("OutputMode", mode.ToConfigString());
            _configProvider.SetValue("ShowAsXInput", mode == ControllerOutputMode.Xbox360 ? "true" : "false");
            _configProvider.SetValue("ShowAsDS4", mode == ControllerOutputMode.DualShock4 ? "true" : "false");
        }
        else if (string.Equals(key, "ShowAsXInput", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(key, "ShowAsDS4", StringComparison.OrdinalIgnoreCase))
        {
            _configProvider.SetValue(key, value);
            var xOn = string.Equals(_configProvider.GetValue("ShowAsXInput"), "true", StringComparison.OrdinalIgnoreCase);
            var dOn = string.Equals(_configProvider.GetValue("ShowAsDS4"), "true", StringComparison.OrdinalIgnoreCase);
            var derived = dOn && !xOn
                ? ControllerOutputMode.DualShock4
                : (!xOn && !dOn ? ControllerOutputMode.None : ControllerOutputMode.Xbox360);
            _configProvider.SetValue("OutputMode", derived.ToConfigString());
        }
        else
        {
            _configProvider.SetValue(key, value);
        }

        _programConfig.Update();
        if (string.Equals(key, "AutoDiscoverSwitch2Ble", StringComparison.OrdinalIgnoreCase))
        {
            _bleManager?.SetAutoDiscover(_programConfig.AutoDiscoverSwitch2Ble);
        }
        _manager?.ApplyAllConfigs(showErrors: false);
        StateChanged?.Invoke();
    }

    private IControllerDevice? FindController(string idOrPath)
    {
        if (_manager == null) return null;
        if (int.TryParse(idOrPath, out var padId))
        {
            return _manager.Controllers.FirstOrDefault(c => c.PadId == padId || c.PadId == padId - 1);
        }

        return _manager.Controllers.FirstOrDefault(c =>
            string.Equals(c.Path, idOrPath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.SerialOrMac, idOrPath, StringComparison.OrdinalIgnoreCase));
    }

    // IControllerUiHost
    public short[]? ActiveCalibrationMotionData(string serNum)
        => _motionCal.FirstOrDefault(p => p.Key == serNum).Value;

    public ushort[]? ActiveCaliSticksData(string serNum)
        => _stickCal.FirstOrDefault(p => p.Key == serNum).Value;

    public void AddController(IControllerDevice controller)
    {
        _upowerBattery.SyncController(controller);
        StateChanged?.Invoke();
    }

    public void RemoveController(IControllerDevice controller)
    {
        _upowerBattery.RemoveController(controller);
        StateChanged?.Invoke();
    }

    public void JoinJoycon(IControllerDevice controller, IControllerDevice other) => StateChanged?.Invoke();
    public void SplitJoycon(IControllerDevice controller, IControllerDevice other) => StateChanged?.Invoke();

    public void SetBatteryColor(IControllerDevice controller, BatteryLevel batteryLevel)
    {
        _upowerBattery.SyncController(controller);
        StateChanged?.Invoke();
    }

    public void SetCharging(IControllerDevice controller, bool charging)
    {
        _upowerBattery.SyncController(controller);
        StateChanged?.Invoke();
    }
    public void Tooltip(string msg) => _logger.Log(msg, LogLevel.Info);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { Task.Run(StopAsync).Wait(TimeSpan.FromSeconds(5)); } catch { }
        _evdevGrabber.Dispose();
        _hotplugMonitor.Dispose();
        _injector.Dispose();
        _logger.Dispose();
    }
}

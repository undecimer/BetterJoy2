#nullable disable
using BetterJoy.Collections;
using BetterJoy.Config;
using BetterJoy.Controller.Mapping;
using BetterJoy.Controller.Switch2;
using BetterJoy.Exceptions;
using BetterJoy.Forms;
using BetterJoy.Logging;
using BetterJoy.Network.Server;
using BetterJoy.Platform;
using Nefarius.Drivers.HidHide;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using WindowsInput.Events;
using WindowsInput.Events.Sources;
using static BetterJoy.Forms._3rdPartyControllers;

namespace BetterJoy;

internal class Program
{
    public static PhysicalAddress BtMac = new([0, 0, 0, 0, 0, 0]);
    public static UdpServer Server;

    public static ViGEmClient EmClient;

    public static JoyconManager Mgr;

    private static IControllerUiHost _uiHost;

    public static void SetUiHost(IControllerUiHost host) => _uiHost = host;

    public static readonly ConcurrentList<SController> ThirdpartyCons = [];

    public static ProgramConfig Config;

    private static readonly HidHideControlService _hidHideService = new();
    private static readonly HashSet<string> _blockedDeviceInstances = [];

    private static bool _isRunning;
    public static bool IsSuspended { get => RuntimeContext.IsSuspended; private set => RuntimeContext.IsSuspended = value; }

    private static readonly string _appGuid = "1bf709e9-c133-41df-933a-c9ff3f664c7b"; // randomly-generated
    private static Mutex _mutexInstance;

    private static bool _keyEventRegistered;
    private static bool _mouseEventRegistered;

    private const string _logFilePath = "LogDebug.txt";
    private static Logger _logger;

    public static readonly string ProgramLocation = Application.ExecutablePath;
    public static readonly string ProgramVersion = $"v{Application.ProductVersion.Split('+')[0]}";

    public static void Start()
    {
        Settings.SettingsPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ProgramLocation) ?? AppContext.BaseDirectory, "settings");
        RuntimeContext.GamepadFactory = WindowsVirtualGamepadFactory.Instance;
        RuntimeContext.InputInjector = WindowsInputInjector.Instance;
        RuntimeContext.DeviceHider = new WindowsDeviceHider(AddDeviceToBlocklist);
        RuntimeContext.Switch2Platform = WindowsSwitch2PlatformProvider.Instance;
        RuntimeContext.ConfigProvider = AppConfigProvider.Instance;
        RuntimeContext.BeginHighResolutionTimer = () => _ = NativeMethods.timeBeginPeriod(1);
        RuntimeContext.EndHighResolutionTimer = () => _ = NativeMethods.timeEndPeriod(1);

        Config = new(_logger);
        Config.Update();

        StartHIDHide();

        try
        {
            EmClient = new ViGEmClient(); // Manages emulated XInput
        }
        catch (VigemBusNotFoundException e)
        {
            _logger?.Log("Could not connect to VIGEmBus. Make sure VIGEmBus driver is installed correctly.", e);
        }
        catch (VigemBusAccessFailedException e)
        {
            _logger?.Log("Could not connect to VIGEmBus. VIGEmBus is busy. Try restarting your computer or reinstalling VIGEmBus driver.", e);
        }
        catch (VigemBusVersionMismatchException e)
        {
            _logger?.Log("Could not connect to VIGEmBus. The installed VIGEmBus driver is not compatible. Install a newer version of VIGEmBus driver.", e);
        }
        catch (VigemAllocFailedException e)
        {
            _logger?.Log("Could not connect to VIGEmBus. Allocation failed. Try restarting your computer or reinstalling VIGEmBus driver.", e);
        }
        catch (VigemAlreadyConnectedException e)
        {
            // should not happen
            _logger?.Log("VIGEmBus is already connected.", e);
        }

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            // Get local BT host MAC
            if (nic.NetworkInterfaceType != NetworkInterfaceType.FastEthernetFx &&
                nic.NetworkInterfaceType != NetworkInterfaceType.Wireless80211)
            {
                if (nic.Name.Contains("Bluetooth"))
                {
                    BtMac = nic.GetPhysicalAddress();
                    RuntimeContext.BtMac = BtMac;
                }
            }
        }

        var controllers = GetSavedThirdpartyControllers();
        UpdateThirdpartyControllers(controllers);

        Mgr = new JoyconManager(_logger, _uiHost);
        Server = new UdpServer(_logger, Mgr.Controllers);
        RuntimeContext.Mgr = Mgr;
        RuntimeContext.Server = Server;

        if (!Config.MotionServer)
        {
            _logger?.Log("Motion server is OFF.");
        }
        else
        {
            Server.Start(Config.IP, Config.Port);
        }

        UpdateInputEvents();

        _logger?.Log("All systems go.");
        Mgr.Start();
        Switch2Manager.Start(_logger, Mgr, _uiHost, Config.AutoDiscoverSwitch2Ble);
        _isRunning = true;
        CheckDriversForMode(ResolveConfiguredOutputMode());
    }

    private static ControllerOutputMode ResolveConfiguredOutputMode()
    {
        var cfg = new ControllerConfig(_logger);
        cfg.Update();
        return cfg.ResolveGlobalOutputMode();
    }

    public static void CheckDriversForMode(ControllerOutputMode mode)
    {
        if (mode is ControllerOutputMode.Xbox360 or ControllerOutputMode.DualShock4)
        {
            if (EmClient == null)
            {
                _logger?.Log(
                    "ViGEmBus driver is not available. Run Drivers\\ViGEmBus_1.22.0_x64_x86_arm64.exe next to BetterJoy.exe and restart your PC.",
                    LogLevel.Warning);
            }
        }
        else if (mode is ControllerOutputMode.SwitchPro or ControllerOutputMode.DualSense)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var tcp = new System.Net.Sockets.TcpClient();
                    using var cts = new CancellationTokenSource(500);
                    await tcp.ConnectAsync("127.0.0.1", 3242, cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    _logger?.Log(
                        "Switch Pro / DualSense mode on Windows requires VIIPER (usbip-win2 + viiper service on 127.0.0.1:3242). Make sure VIIPER is installed and running.",
                        LogLevel.Warning);
                }
            });
        }
    }

    private static void StartHIDHide()
    {
        try
        {
            if (!Config.UseHIDHide)
            {
                return;
            }

            if (!_hidHideService.IsInstalled)
            {
                _logger?.Log("HIDHide is not installed.", LogLevel.Warning);
                return;
            }

            _hidHideService.IsAppListInverted = false;

            //if (Config.PurgeAffectedDevices)
            //{
            //    hidHideService.ClearBlockedInstancesList();
            //    return;
            //}

            if (Config.PurgeWhitelist)
            {
                _hidHideService.ClearApplicationsList();
            }

            _hidHideService.AddApplicationPath(ProgramLocation);

            _hidHideService.IsActive = true;
        }
        catch (Exception e)
        {
            _logger?.Log("Unable to start HIDHide.", e);
            return;
        }

        _logger?.Log("HIDHide is enabled.");
    }

    public static void AddDeviceToBlocklist(HIDApi.Device device)
    {
        try
        {
            if (!_hidHideService.IsActive)
            {
                return;
            }

            var devices = new List<string>();

            var instance = device.GetInstance();
            if (instance.Length == 0)
            {
                _logger?.Log("Unable to get device instance.", LogLevel.Error);
            }
            else
            {
                devices.Add(instance);
            }

            var parentInstance = device.GetParentInstance();
            if (parentInstance.Length == 0)
            {
                _logger?.Log("Unable to get device parent instance.", LogLevel.Error);
            }
            else
            {
                devices.Add(parentInstance);
            }

            if (devices.Count == 0)
            {
                throw new DeviceQueryFailedException("hidapi error");
            }

            BlockDeviceInstances(devices);
        }
        catch (Exception e)
        {
            _logger?.Log("Unable to add controller to block-list.", e);
        }
    }

    public static void BlockDeviceInstances(IList<string> instances)
    {
        foreach (var instance in instances)
        {
            _hidHideService.AddBlockedInstanceId(instance);
            _blockedDeviceInstances.Add(instance);
        }
    }

    public static void UpdateInputEvents(bool remove = false)
    {
        // Keyboard
        if (!remove && HasActionKM())
        {
            if (!_keyEventRegistered)
            {
                InputCapture.Global.RegisterEvent(GlobalKeyEvent);
                _keyEventRegistered = true;
            }
        }
        else if (_keyEventRegistered)
        {
            InputCapture.Global.UnregisterEvent(GlobalKeyEvent);
            _keyEventRegistered = false;
        }

        // Mouse
        if (!remove && HasActionKM(false))
        {
            if (!_mouseEventRegistered)
            {
                InputCapture.Global.RegisterEvent(GlobalMouseEvent);
                _mouseEventRegistered = true;
            }
        }
        else if (_mouseEventRegistered)
        {
            InputCapture.Global.UnregisterEvent(GlobalMouseEvent);
            _mouseEventRegistered = false;
        }
    }

    private static bool HasActionKM(bool keyboard = true)
    {
        var input = keyboard ? "key_" : "mse_";

        foreach (var key in Settings.GetActionsKeys())
        {
            if (Settings.Value(key).StartsWith(input))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HandleMouseAction(string settingKey, ButtonCode key)
    {
        var resVal = Settings.Value(settingKey);
        return resVal.StartsWith("mse_") && (int)key == int.Parse(resVal.AsSpan(4));
    }

    private static void GlobalMouseEvent(object sender, EventSourceEventArgs<MouseEvent> e)
    {
        if (e.Data.ButtonDown?.Button is ButtonCode buttonDown)
        {
            if (HandleMouseAction("reset_mouse", buttonDown) &&
                Screen.PrimaryScreen is Screen primaryScreen)
            {
                WindowsInput.Simulate.Events()
                    .MoveTo(
                        primaryScreen.Bounds.Width / 2,
                        primaryScreen.Bounds.Height / 2
                    )
                    .Invoke();
            }

            bool activeGyro = HandleMouseAction("active_gyro", buttonDown);
            bool swapAB = HandleMouseAction("swap_ab", buttonDown);
            bool swapXY = HandleMouseAction("swap_xy", buttonDown);

            Mgr?.ChangeControllerSettings(activeGyro, swapAB, swapXY);

            return;
        }

        if (e.Data.ButtonUp?.Button is ButtonCode buttonUp)
        {
            bool activeGyro = HandleMouseAction("active_gyro", buttonUp);

            if (activeGyro)
            {
                Mgr?.DisableAllGyroscopes();
            }
        }
    }

    private static bool HandleKeyAction(string settingKey, KeyCode key)
    {
        var resVal = Settings.Value(settingKey);
        return resVal.StartsWith("key_") && (int)key == int.Parse(resVal.AsSpan(4));
    }

    private static void GlobalKeyEvent(object sender, EventSourceEventArgs<KeyboardEvent> e)
    {
        if (e.Data.KeyDown?.Key is KeyCode keyDown)
        {
            if (HandleKeyAction("reset_mouse", keyDown) &&
                Screen.PrimaryScreen is Screen primaryScreen)
            {
                WindowsInput.Simulate.Events()
                    .MoveTo(
                        primaryScreen.Bounds.Width / 2,
                        primaryScreen.Bounds.Height / 2
                    )
                    .Invoke();
            }

            bool activeGyro = HandleKeyAction("active_gyro", keyDown);
            bool swapAB = HandleKeyAction("swap_ab", keyDown);
            bool swapXY = HandleKeyAction("swap_xy", keyDown);

            Mgr?.ChangeControllerSettings(activeGyro, swapAB, swapXY);

            return;
        }

        if (e.Data.KeyUp?.Key is KeyCode keyUp)
        {
            bool activeGyro = HandleKeyAction("active_gyro", keyUp);

            if (activeGyro)
            {
                Mgr?.DisableAllGyroscopes();
            }
        }
    }

    public static async Task Stop()
    {
        if (!_isRunning)
        {
            return;
        }

        _isRunning = false;

        if (Mgr != null)
        {
            Switch2Manager.Stop();
            await Mgr.Stop();
        }

        UpdateInputEvents(true);
        InputCapture.Global.Dispose();

        EmClient?.Dispose();
        StopHIDHide();

        if (Server != null)
        {
            await Server.Stop();
        }
    }

    public static void AllowAnotherInstance()
    {
        _mutexInstance?.Close();
    }

    public static void StopHIDHide()
    {
        try
        {
            if (!_hidHideService.IsInstalled)
            {
                return;
            }

            _hidHideService.RemoveApplicationPath(ProgramLocation);

            if (Config.PurgeAffectedDevices)
            {
                foreach (var instance in _blockedDeviceInstances)
                {
                    _hidHideService.RemoveBlockedInstanceId(instance);
                }
            }

            if (Config.HIDHideAlwaysOn)
            {
                return;
            }

            _hidHideService.IsActive = false;
        }
        catch (Exception e)
        {
            _logger?.Log("Unable to disable HIDHide.", e);
            return;
        }

        _logger?.Log("HIDHide is disabled.");
    }

    public static void UpdateThirdpartyControllers(List<SController> controllers)
    {
        ThirdpartyCons.Set(controllers);
        RuntimeContext.ThirdpartyCons.Set(controllers.ConvertAll(c =>
            new ThirdPartyControllerEntry(c.Manufacturer, c.Product, c.VendorId, c.ProductId, c.SerialNumber, c.Type)));
    }

    private static void InitializeLogger()
    {
        try
        {
            _logger = new Logger(_logFilePath);
        }
        catch (Exception e)
        {
            Debug.Write($"Error initializing log file: {e}");
        }
    }

    private static void LogDebugInfos()
    {
        if (_logger == null)
        {
            return;
        }

        var programName = Application.ProductName;
        var osArch = Environment.Is64BitProcess ? "x64" : "x86";
        _logger?.Log($"{programName} {ProgramVersion}", LogLevel.Debug);
        _logger?.Log($"OS version: {Environment.OSVersion} {osArch}", LogLevel.Debug);
    }

    [STAThread]
    private static void Main(string[] args)
    {
        Environment.CurrentDirectory = AppDomain.CurrentDomain.BaseDirectory;

        // Setting the culturesettings so float gets parsed correctly
        CultureInfo.CurrentCulture = new CultureInfo("en-US", false);

        // Set the correct DLL for the current OS
        SetupDlls();

        using (_mutexInstance = new Mutex(false, "Global\\" + _appGuid))
        {
            if (!_mutexInstance.WaitOne(0, false))
            {
                MessageBox.Show("Instance already running.", "BetterJoy");
                return;
            }

            InitializeLogger();

            try
            {
                LogDebugInfos();

                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                var frontend = WindowsUiSelector.Select(args);
                if (frontend == WindowsUiFrontend.WinUiFluent && TryRunWinUiFluent(_logger))
                {
                    return;
                }

                var form = new MainForm(_logger);
                SetUiHost(form);
                Application.Run(form);
            }
            finally
            {
                _logger?.Dispose();
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryRunWinUiFluent(Logger logger)
    {
        try
        {
            WinUi.FluentApp.Run(logger);
            return true;
        }
        catch (Exception ex)
        {
            logger?.Log($"WinUI Fluent frontend unavailable ({ex.GetType().Name}: {ex.Message}); falling back to WinForms.", LogLevel.Warning);
            return false;
        }
    }

    private static void SetupDlls()
    {
        var ok = NativeMethods.SetDefaultDllDirectories(NativeMethods.LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
        if (!ok)
        {
            var errorCode = Marshal.GetLastWin32Error();
            Console.WriteLine($"SetDefaultDllDirectories failed with error code: {errorCode}");
        }

        var archPath = $"{AppDomain.CurrentDomain.BaseDirectory}{(Environment.Is64BitProcess ? "x64" : "x86")}";
        var ret = NativeMethods.AddDllDirectory(archPath);
        if (ret == IntPtr.Zero)
        {
            var errorCode = Marshal.GetLastWin32Error();
            Console.WriteLine($"AddDllDirectory failed with error code: {errorCode}");
        }
    }

    public static async Task ApplyConfig()
    {
        var oldConfig = Config.Clone();
        var oldOutputMode = ResolveConfiguredOutputMode();
        Config.Update();
        var newOutputMode = ResolveConfiguredOutputMode();

        if (oldConfig.MotionServer != Config.MotionServer)
        {
            if (Config.MotionServer)
            {
                Server.Start(Config.IP, Config.Port);
            }
            else
            {
                await Server.Stop();
            }
        }
        else if (!oldConfig.IP.Equals(Config.IP) ||
                 oldConfig.Port != Config.Port)
        {
            await Server.Stop();
            Server.Start(Config.IP, Config.Port);
        }

        if (oldConfig.UseHIDHide != Config.UseHIDHide)
        {
            if (Config.UseHIDHide)
            {
                StartHIDHide();
            }
            else
            {
                StopHIDHide();
            }
        }

        Mgr?.ApplyAllConfigs();

        if (oldConfig.AutoDiscoverSwitch2Ble != Config.AutoDiscoverSwitch2Ble)
        {
            Switch2Manager.Instance?.SetAutoDiscover(Config.AutoDiscoverSwitch2Ble);
        }

        if (oldOutputMode != newOutputMode)
        {
            CheckDriversForMode(newOutputMode);
        }
    }

    public static void SetSuspended(bool suspend)
    {
        IsSuspended = suspend;
    }
}

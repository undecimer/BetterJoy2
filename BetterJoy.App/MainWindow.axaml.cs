using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using BetterJoy.Controller.Mapping;
using BetterJoy.Linux;
using BetterJoy.Linux.Ipc;
using BetterJoy.Linux.Setup;
using BetterJoy.Linux.Switch2.Ble;
using BetterJoy.Linux.Uhid;
using BetterJoy.Linux.UInput;

namespace BetterJoy.App;

public sealed partial class MainWindow : Window, IBetterJoyDesktopWindow
{
    private readonly LinuxDaemonIpcClient _ipcClient = new();
    private readonly DispatcherTimer _refreshTimer;
    private readonly StringBuilder _logBuffer = new();
    private readonly Dictionary<string, Bitmap> _iconCache = [];

    private BetterJoyLinuxEngine? _inProcessEngine;
    private LinuxDaemonIpcServer? _inProcessIpc;
    private Action<LogLine>? _logEmittedHandler;
    private Action? _stateChangedHandler;
    private bool _usingDaemon;
    private bool _loadingConfig;
    private bool _buildingCards;
    private string _lastCardsSignature = string.Empty;
    private bool _shuttingDown;

    public MainWindow()
    {
        InitializeComponent();

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        _refreshTimer.Tick += async (_, _) => await RefreshStatusAsync();

        Opened += async (_, _) => await InitializeBackendAsync();
        Closed += (_, _) => ShutdownEngineSync();
    }

    private async Task InitializeBackendAsync()
    {
        var daemonStatus = await _ipcClient.TryGetStatusAsync();
        if (daemonStatus != null)
        {
            _usingDaemon = true;
            ModeBadgeText.Text = "Daemon IPC";
            AppendLog("Connected to running betterjoy daemon via IPC socket.");
            RenderStatus(daemonStatus);
        }
        else
        {
            _usingDaemon = false;
            ModeBadgeText.Text = "In-Process";
            _inProcessEngine = new BetterJoyLinuxEngine();
            _logEmittedHandler = line =>
            {
                if (_shuttingDown) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_shuttingDown) return;
                    AppendLog($"{line.Timestamp:HH:mm:ss} [{line.Level}] {line.Message}");
                });
            };
            _stateChangedHandler = () =>
            {
                if (_shuttingDown) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_shuttingDown) return;
                    var engine = _inProcessEngine;
                    if (engine != null)
                    {
                        RenderStatus(engine.GetStatus());
                    }
                });
            };
            _inProcessEngine.LogEmitted += _logEmittedHandler;
            _inProcessEngine.StateChanged += _stateChangedHandler;

            _inProcessEngine.Start();
            try
            {
                _inProcessIpc = new LinuxDaemonIpcServer(_inProcessEngine);
                _inProcessIpc.Start();
            }
            catch (Exception ex)
            {
                AppendLog($"IPC server unavailable: {ex.Message}");
            }
            RenderStatus(_inProcessEngine.GetStatus());
        }

        await LoadConfigIntoUiAsync();
        _refreshTimer.Start();
    }

    public void ShutdownEngineSync()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        _refreshTimer.Stop();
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

    private async Task RefreshStatusAsync()
    {
        if (_usingDaemon)
        {
            var status = await _ipcClient.TryGetStatusAsync();
            if (status != null)
            {
                RenderStatus(status);
            }
            else
            {
                DsuStatusText.Text = "Daemon offline";
            }
        }
        else if (_inProcessEngine != null)
        {
            RenderStatus(_inProcessEngine.GetStatus());
        }
    }

    private void RenderStatus(EngineStatusSnapshot status)
    {
        if (_shuttingDown) return;
        VersionText.Text = status.Version;
        DsuStatusText.Text = status.MotionServerRunning
            ? $"DSU: {status.MotionServerEndpoint}"
            : "DSU: OFF";
        BtStatusText.Text = status.BluetoothAdapterAvailable
            ? $"Bluetooth: {status.BluetoothAdapterMac}"
            : "Bluetooth: no adapter (USB-C active)";
        ControllerCountText.Text = status.Controllers.Count == 1
            ? "1 connected"
            : $"{status.Controllers.Count} connected";

        SystemRulesBanner.IsVisible = !status.SystemRulesUpToDate;
        SystemRulesBannerText.Text = status.SystemRulesSummary ?? string.Empty;

        EmptyStatePanel.IsVisible = status.Controllers.Count == 0;

        var sig = string.Join("|", status.Controllers.Select(c =>
            $"{c.Path}:{c.PadId}:{c.Name}:{c.Transport}:{c.Battery}:{c.Charging}:{c.IsJoined}:{c.HeadsetConnected}:{c.EffectiveOutputMode}:{c.OutputModeOverride ?? ""}"));
        if (sig == _lastCardsSignature)
        {
            return;
        }
        _lastCardsSignature = sig;

        _buildingCards = true;
        try
        {
            ControllersPanel.Children.Clear();
            foreach (var c in status.Controllers)
            {
                ControllersPanel.Children.Add(BuildControllerCard(c));
            }
        }
        finally
        {
            _buildingCards = false;
        }
    }

    private Control BuildControllerCard(ControllerSnapshot c)
    {
        var icon = LoadControllerIcon(c);
        var card = new Border
        {
            Width = 268,
            Margin = new Thickness(0, 0, 12, 12),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14),
            Background = new SolidColorBrush(Color.Parse("#222834")),
            BorderBrush = new SolidColorBrush(Color.Parse(c.IsJoined ? "#3B82F6" : "#313A4C")),
            BorderThickness = new Thickness(1)
        };

        var root = new StackPanel { Spacing = 10 };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        if (icon != null)
        {
            top.Children.Add(new Image
            {
                Source = icon,
                Width = 48,
                Height = 48,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var meta = new StackPanel { Spacing = 3 };
        Grid.SetColumn(meta, 1);
        meta.Children.Add(new TextBlock
        {
            Text = $"P{c.PadId + 1} · {c.Name}",
            FontWeight = FontWeight.SemiBold,
            FontSize = 13.5,
            Foreground = new SolidColorBrush(Color.Parse("#F1F5F9")),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        badges.Children.Add(MakeChip(c.Transport, "#2F3B52", "#93C5FD"));
        badges.Children.Add(MakeChip(c.Charging ? $"{c.Battery} ⚡" : c.Battery, "#26332D", "#86EFAC"));
        badges.Children.Add(MakeChip(FormatModeChip(c.EffectiveOutputMode, c.OutputModeOverride != null), "#352C4F", "#C4B5FD"));
        if (c.IsJoined) badges.Children.Add(MakeChip("Joined", "#26304A", "#93C5FD"));
        if (c.HeadsetConnected) badges.Children.Add(MakeChip("3.5mm", "#3C2D47", "#D8B4FE"));
        meta.Children.Add(badges);

        meta.Children.Add(new TextBlock
        {
            Text = c.SerialOrMac,
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.Parse("#7F8EA6"))
        });

        top.Children.Add(meta);
        root.Children.Add(top);

        var modeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        modeRow.Children.Add(new TextBlock
        {
            Text = c.IsJoined ? "Pair Mode:" : "Output:",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#94A3B8")),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });

        var modeCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontSize = 11,
            Padding = new Thickness(8, 3)
        };
        if (c.IsJoined)
        {
            ToolTip.SetTip(modeCombo, "Joined Joy-Con halves share one unified virtual controller output mode.");
        }
        Grid.SetColumn(modeCombo, 1);

        (string Label, string Tag)[] modeItems =
        [
            ("Default (Global)", "default"),
            ("Xbox 360", "xbox360"),
            ("Switch Pro (Native)", "switchpro"),
            ("DualSense (PS5)", "dualsense"),
            ("DualShock 4 (PS4)", "ds4"),
            ("None (DSU Only)", "none")
        ];
        var selectedTag = string.IsNullOrWhiteSpace(c.OutputModeOverride) ? "default" : c.OutputModeOverride.ToLowerInvariant();
        var selIdx = 0;
        for (var i = 0; i < modeItems.Length; i++)
        {
            modeCombo.Items.Add(new ComboBoxItem { Content = modeItems[i].Label, Tag = modeItems[i].Tag });
            if (string.Equals(modeItems[i].Tag, selectedTag, StringComparison.OrdinalIgnoreCase))
            {
                selIdx = i;
            }
        }
        modeCombo.SelectedIndex = selIdx;
        modeCombo.SelectionChanged += async (_, _) =>
        {
            if (_buildingCards || modeCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag)
            {
                return;
            }
            await SetControllerModeAsync(c.Path, tag);
        };
        modeRow.Children.Add(modeCombo);
        root.Children.Add(modeRow);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var locateBtn = new Button { Content = "Locate", Classes = { "ghost" }, FontSize = 11, Padding = new Thickness(9, 5) };
        locateBtn.Click += async (_, _) => await RunActionAsync("locate", c.Path);
        actions.Children.Add(locateBtn);

        if (c.IsJoycon)
        {
            var joinBtn = new Button { Content = c.IsJoined ? "Split" : "Join", Classes = { "ghost" }, FontSize = 11, Padding = new Thickness(9, 5) };
            joinBtn.Click += async (_, _) => await RunActionAsync("join", c.Path);
            actions.Children.Add(joinBtn);
        }

        var dcBtn = new Button { Content = "Disconnect", Classes = { "ghost" }, FontSize = 11, Padding = new Thickness(9, 5) };
        dcBtn.Click += async (_, _) => await RunActionAsync("disconnect", c.Path);
        actions.Children.Add(dcBtn);

        root.Children.Add(actions);
        card.Child = root;
        return card;
    }

    private static string FormatModeChip(string mode, bool isOverride)
    {
        var label = mode.ToLowerInvariant() switch
        {
            "switchpro" => "Switch Pro",
            "dualsense" => "DualSense",
            "ds4" => "DS4",
            "none" => "DSU Only",
            _ => "X360"
        };
        return isOverride ? $"{label}*" : label;
    }

    private static Border MakeChip(string text, string bgHex, string fgHex) => new()
    {
        CornerRadius = new CornerRadius(999),
        Padding = new Thickness(7, 2),
        Background = new SolidColorBrush(Color.Parse(bgHex)),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 10,
            FontWeight = FontWeight.Medium,
            Foreground = new SolidColorBrush(Color.Parse(fgHex))
        }
    };

    private Bitmap? LoadControllerIcon(ControllerSnapshot c)
    {
        var stem = c.Type switch
        {
            "Pro" or "Pro2" or "GameCubeNSO" => "pro",
            "JoyconLeft" or "Joycon2Left" => "jc_left",
            "JoyconRight" or "Joycon2Right" => "jc_right",
            "SNES" => "snes",
            "NES" => "nes",
            "N64" => "n64",
            "FamicomI" => "famicom_i",
            "FamicomII" => "famicom_ii",
            _ => "pro"
        };
        if (c.Charging) stem += "_charging";

        if (_iconCache.TryGetValue(stem, out var cached)) return cached;

        try
        {
            using var s = AssetLoader.Open(new Uri($"avares://betterjoy-gui/Assets/Icons/{stem}.png"));
            var bmp = new Bitmap(s);
            _iconCache[stem] = bmp;
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public async Task TriggerPairAsync()
    {
        PairButton.IsEnabled = false;
        PairButton.Content = "Scanning (hold SYNC)...";
        AppendLog("Starting Switch 2 BLE pairing scan (15s)...");
        try
        {
            string? result;
            if (_usingDaemon)
            {
                var resp = await _ipcClient.CallAsync(new IpcRequest("pair", TimeoutSec: 15));
                if (!resp.Ok) throw new InvalidOperationException(resp.Error);
                result = resp.Data?.GetProperty("paired").GetString();
            }
            else if (_inProcessEngine != null)
            {
                result = await _inProcessEngine.PairSwitch2Async(TimeSpan.FromSeconds(15));
            }
            else
            {
                result = null;
            }

            AppendLog(string.IsNullOrEmpty(result)
                ? "No Switch 2 controller paired within 15 seconds."
                : $"Paired: {result}");
        }
        catch (Exception e)
        {
            AppendLog($"BLE pairing error: {e.Message}");
        }
        finally
        {
            PairButton.IsEnabled = true;
            PairButton.Content = "Pair Switch 2 (BLE)";
            await RefreshStatusAsync();
        }
    }

    private async void OnPairClicked(object? sender, RoutedEventArgs e) => await TriggerPairAsync();

    private async void OnUpdateSystemRulesClicked(object? sender, RoutedEventArgs e)
    {
        UpdateRulesButton.IsEnabled = false;
        UpdateRulesButton.Content = "Updating...";
        AppendLog("Updating BetterJoy2 system udev rules (/dev/uinput + /dev/uhid)...");
        try
        {
            var result = await LinuxSystemSetup.UpgradeSystemRulesAsync();
            AppendLog(result.Message);
            if (result.Ok)
            {
                if (_usingDaemon)
                {
                    _ = await _ipcClient.CallAsync(new IpcRequest("system.reload_rules"));
                }
                else
                {
                    _inProcessEngine?.RefreshVirtualControllersAfterRulesUpdate();
                }
            }
        }
        catch (Exception ex)
        {
            AppendLog($"System rules update error: {ex.Message}");
        }
        finally
        {
            UpdateRulesButton.IsEnabled = true;
            UpdateRulesButton.Content = "Update System Rules";
            _lastCardsSignature = string.Empty;
            await RefreshStatusAsync();
        }
    }

    private void OnDoctorClicked(object? sender, RoutedEventArgs e)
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

        foreach (var lib in new[] { "libhidapi-hidraw.so.0", "libusb-1.0.so.0", "libpulse-simple.so.0" })
        {
            if (NativeLibrary.TryLoad(lib, out var h))
            {
                NativeLibrary.Free(h);
                AppendLog($"[OK] {lib}");
            }
            else
            {
                AppendLog($"[FAIL] {lib} missing");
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
    }

    private void OnToggleSettingsClicked(object? sender, RoutedEventArgs e)
        => SettingsPanel.IsVisible = !SettingsPanel.IsVisible;

    private async void OnCopyLogsClicked(object? sender, RoutedEventArgs e)
    {
        if (Clipboard != null)
        {
            await Clipboard.SetTextAsync(_logBuffer.ToString());
        }
    }

    private async Task LoadConfigIntoUiAsync()
    {
        _loadingConfig = true;
        try
        {
            IReadOnlyDictionary<string, string>? cfg = null;
            if (_usingDaemon)
            {
                var resp = await _ipcClient.CallAsync(new IpcRequest("config.get"));
                if (resp.Ok && resp.Data != null)
                {
                    cfg = resp.Data.Value.Deserialize<Dictionary<string, string>>();
                }
            }
            else if (_inProcessEngine != null)
            {
                cfg = _inProcessEngine.ConfigProvider.GetAll();
            }

            if (cfg == null) return;

            bool IsTrue(string key) => cfg.TryGetValue(key, out var v) && string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);

            var outputMode = cfg.TryGetValue("OutputMode", out var om) && ControllerOutputModeExtensions.TryParse(om, out var parsedMode)
                ? parsedMode
                : (IsTrue("ShowAsDS4") && !IsTrue("ShowAsXInput")
                    ? ControllerOutputMode.DualShock4
                    : (!IsTrue("ShowAsXInput") && !IsTrue("ShowAsDS4")
                        ? ControllerOutputMode.None
                        : ControllerOutputMode.Xbox360));
            SelectComboByTag(CmbGlobalOutputMode, outputMode.ToConfigString());

            ChkHide.IsChecked = IsTrue("UseHidHide");
            ChkMotion.IsChecked = IsTrue("MotionServer");
            ChkRumble.IsChecked = IsTrue("EnableRumble");
            ChkSwapAB.IsChecked = IsTrue("SwapAB");
            ChkSwapXY.IsChecked = IsTrue("SwapXY");
            ChkPro2Audio.IsChecked = IsTrue("EnablePro2Audio");
            ChkPro2Mic.IsChecked = IsTrue("EnablePro2UsbMic");
            ChkAutoMic.IsChecked = IsTrue("AutoSwitchPro2UsbMic");

            var gyro = cfg.TryGetValue("GyroToJoyOrMouse", out var gv) ? gv : "none";
            for (var i = 0; i < CmbGyroMode.Items.Count; i++)
            {
                if (CmbGyroMode.Items[i] is ComboBoxItem item && string.Equals(item.Content?.ToString(), gyro, StringComparison.OrdinalIgnoreCase))
                {
                    CmbGyroMode.SelectedIndex = i;
                    break;
                }
            }
        }
        finally
        {
            _loadingConfig = false;
        }
    }

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        for (var i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
    }

    private async void OnGlobalOutputModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingConfig || CmbGlobalOutputMode.SelectedItem is not ComboBoxItem item || item.Tag is not string mode)
        {
            return;
        }
        await SetConfigAsync("OutputMode", mode);
        _lastCardsSignature = string.Empty;
        await RefreshStatusAsync();
    }

    private async Task SetControllerModeAsync(string path, string modeTag)
    {
        try
        {
            if (_usingDaemon)
            {
                var resp = await _ipcClient.CallAsync(new IpcRequest("controller.mode", path, modeTag));
                if (!resp.Ok) throw new InvalidOperationException(resp.Error);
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

        _lastCardsSignature = string.Empty;
        await RefreshStatusAsync();
    }

    private async void OnSettingToggled(object? sender, RoutedEventArgs e)
    {
        if (_loadingConfig || sender is not CheckBox cb || cb.Tag is not string key) return;
        await SetConfigAsync(key, cb.IsChecked == true ? "true" : "false");
    }

    private async void OnGyroModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingConfig || CmbGyroMode.SelectedItem is not ComboBoxItem item || item.Content is not string mode) return;
        await SetConfigAsync("GyroToJoyOrMouse", mode);
    }

    private async Task SetConfigAsync(string key, string value)
    {
        try
        {
            if (_usingDaemon)
            {
                _ = await _ipcClient.CallAsync(new IpcRequest("config.set", key, value));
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

    private async Task RunActionAsync(string method, string path)
    {
        try
        {
            if (_usingDaemon)
            {
                _ = await _ipcClient.CallAsync(new IpcRequest(method, path));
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
        catch (Exception e)
        {
            AppendLog($"Action {method} failed: {e.Message}");
        }
        await RefreshStatusAsync();
    }

    private void AppendLog(string line)
    {
        if (_shuttingDown) return;
        _logBuffer.AppendLine(line);
        if (_logBuffer.Length > 24000)
        {
            _logBuffer.Remove(0, 8000);
        }
        LogTextBox.Text = _logBuffer.ToString();
        LogScroller.ScrollToEnd();
    }
}

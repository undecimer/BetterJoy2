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
using BetterJoy.Localization;
using BetterJoy.Platform;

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
    private string _configuredGyroTarget = "p1";
    private string _configuredCloseBehavior = "ask";
    private string _lastGyroTargetSig = string.Empty;
    private bool _shuttingDown;
    private bool _closeDialogOpen;
    private bool _pairing;
    private readonly HashSet<string> _expandedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dismissedProtonGames = new(StringComparer.OrdinalIgnoreCase);
    private string? _activeProtonWarningGame;
    private EngineStatusSnapshot? _lastStatus;
    private readonly Action _langChangedHandler;

    public bool ForceQuit { get; set; }

    public MainWindow()
    {
        InitializeComponent();

        foreach (var lang in L.SupportedLanguages)
        {
            CmbLanguage.Items.Add(new ComboBoxItem { Content = lang.NativeName, Tag = lang.Code });
        }
        SelectComboByTag(CmbLanguage, L.ConfiguredLanguage);
        SelectComboByTag(CmbCloseBehavior, _configuredCloseBehavior);
        ApplyTranslations();

        _langChangedHandler = () => Dispatcher.UIThread.Post(ApplyTranslations);
        L.LanguageChanged += _langChangedHandler;

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        _refreshTimer.Tick += async (_, _) => await RefreshStatusAsync();

        Opened += async (_, _) => await InitializeBackendAsync();
        Closing += HandleWindowClosing;
        Closed += (_, _) =>
        {
            L.LanguageChanged -= _langChangedHandler;
            if (ForceQuit) ShutdownEngineSync();
        };
    }

    private async void HandleWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (ForceQuit || _shuttingDown) return;

        var behavior = (_configuredCloseBehavior ?? "ask").Trim().ToLowerInvariant();
        if (behavior == "tray")
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (behavior == "quit")
        {
            ForceQuit = true;
            ShutdownEngineSync();
            return;
        }

        e.Cancel = true;
        if (_closeDialogOpen) return;
        _closeDialogOpen = true;
        try
        {
            var res = await AvaloniaCloseDialog.ShowAsync(this, isDark: true);
            if (res.Action == CloseDialogAction.MinimizeToTray)
            {
                if (res.Remember)
                {
                    _configuredCloseBehavior = "tray";
                    SelectComboByTag(CmbCloseBehavior, "tray");
                    await SetConfigAsync("CloseBehavior", "tray");
                }
                Hide();
            }
            else if (res.Action == CloseDialogAction.Quit)
            {
                if (res.Remember)
                {
                    _configuredCloseBehavior = "quit";
                    SelectComboByTag(CmbCloseBehavior, "quit");
                    await SetConfigAsync("CloseBehavior", "quit");
                }
                ForceQuit = true;
                ShutdownEngineSync();
                Close();
            }
        }
        finally
        {
            _closeDialogOpen = false;
        }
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
                _inProcessIpc = new LinuxDaemonIpcServer(
                    _inProcessEngine,
                    onShowUi: () => Dispatcher.UIThread.Post(() =>
                    {
                        Show();
                        Activate();
                    }),
                    onShutdownRequested: () => Dispatcher.UIThread.Post(() =>
                    {
                        ForceQuit = true;
                        ShutdownEngineSync();
                        Close();
                    }));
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

        if (_usingDaemon && ForceQuit)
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
        var groups = ControllerDisplayGroup.Group(status.Controllers);
        ControllerCountText.Text = ControllerDisplayItem.FormatPlayerCount(groups.Count, status.Controllers.Count);

        _lastStatus = status;
        SystemRulesBanner.IsVisible = !status.SystemRulesUpToDate;
        SystemRulesBannerText.Text = status.SystemRulesSummary ?? string.Empty;

        _activeProtonWarningGame = status.ProtonCompatWarningGame;
        var showProton = !string.IsNullOrWhiteSpace(status.ProtonCompatWarningGame)
            && !_dismissedProtonGames.Contains(status.ProtonCompatWarningGame);
        if (showProton)
        {
            var modeLabel = ControllerDisplayItem.FormatModeList(status.ProtonCompatWarningMode);
            ProtonBannerTitle.Text = L.F("proton_banner_title", status.ProtonCompatWarningGame!);
            ProtonBannerBody.Text = L.F("proton_banner_body", modeLabel);
        }
        ProtonCompatBanner.IsVisible = showProton;

        EmptyStatePanel.IsVisible = groups.Count == 0;
        RefreshGyroTargetOptions(status.Controllers);

        var sig = string.Join("|", status.Controllers.Select(c =>
            $"{c.Path}:{c.PlayerNumber}:{c.PadId}:{c.Name}:{c.Transport}:{c.Battery}:{c.BatteryPercent}:{c.Charging}:{c.IsJoined}:{c.JoinedWith ?? ""}:{c.HeadsetConnected}:{c.EffectiveOutputMode}:{c.OutputModeOverride ?? ""}:{c.GyroModeOverride ?? ""}:{c.OpticalMouseOverride?.ToString() ?? ""}:{c.BodyColorHex}:{c.AccentColorHex}"));
        if (sig == _lastCardsSignature)
        {
            return;
        }
        _lastCardsSignature = sig;

        _buildingCards = true;
        try
        {
            ControllersPanel.Children.Clear();
            foreach (var item in groups)
            {
                ControllersPanel.Children.Add(BuildControllerCard(item));
            }
        }
        finally
        {
            _buildingCards = false;
        }
    }

    private void RefreshGyroTargetOptions(IReadOnlyList<ControllerSnapshot> controllers)
    {
        var sig = $"{_configuredGyroTarget}|" + string.Join(",", controllers.Select(c => $"{c.SerialOrMac}:{c.PlayerNumber}:{c.Name}"));
        if (sig == _lastGyroTargetSig) return;
        _lastGyroTargetSig = sig;

        var prev = _loadingConfig;
        _loadingConfig = true;
        try
        {
            CmbGyroTarget.Items.Clear();
            CmbGyroTarget.Items.Add(new ComboBoxItem { Content = L.T("set_gyro_p1"), Tag = "p1" });
            CmbGyroTarget.Items.Add(new ComboBoxItem { Content = L.T("set_gyro_all"), Tag = "all" });
            var sel = string.Equals(_configuredGyroTarget, "all", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            foreach (var c in controllers.OrderBy(x => x.PlayerNumber).ThenBy(x => x.PadId))
            {
                CmbGyroTarget.Items.Add(new ComboBoxItem { Content = $"P{c.PlayerNumber} · {c.Name} ({c.SerialOrMac})", Tag = c.SerialOrMac });
                if (string.Equals(c.SerialOrMac, _configuredGyroTarget, StringComparison.OrdinalIgnoreCase))
                {
                    sel = CmbGyroTarget.Items.Count - 1;
                }
            }
            CmbGyroTarget.SelectedIndex = sel;
        }
        finally
        {
            _loadingConfig = prev;
        }
    }

    private Control BuildControllerCard(ControllerDisplayItem item)
    {
        var c = item.Primary;
        var icon = LoadControllerIcon(item);
        var card = new Border
        {
            Width = item.IsPair ? 304 : 268,
            Margin = new Thickness(0, 0, 12, 12),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14),
            Background = new SolidColorBrush(Color.Parse("#222834")),
            BorderBrush = new SolidColorBrush(Color.Parse(item.IsPair ? "#3B82F6" : "#313A4C")),
            BorderThickness = new Thickness(1)
        };

        var root = new StackPanel { Spacing = 10 };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        if (icon != null)
        {
            top.Children.Add(new Image
            {
                Source = icon,
                Width = item.IsPair ? 56 : 48,
                Height = 48,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var meta = new StackPanel { Spacing = 3 };
        Grid.SetColumn(meta, 1);
        meta.Children.Add(new TextBlock
        {
            Text = $"P{item.PlayerNumber} · {item.Title}",
            FontWeight = FontWeight.SemiBold,
            FontSize = 13.5,
            Foreground = new SolidColorBrush(Color.Parse("#F1F5F9")),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        badges.Children.Add(MakeChip(c.Transport, "#2F3B52", "#93C5FD"));
        badges.Children.Add(MakeChip(item.BatterySummary, "#26332D", "#86EFAC"));
        badges.Children.Add(MakeChip(FormatModeChip(c.EffectiveOutputMode, c.OutputModeOverride != null), "#352C4F", "#C4B5FD"));
        if (c.HeadsetConnected || (item.Secondary?.HeadsetConnected ?? false)) badges.Children.Add(MakeChip("3.5mm", "#3C2D47", "#D8B4FE"));
        meta.Children.Add(badges);

        meta.Children.Add(new TextBlock
        {
            Text = item.IsPair ? $"L: {c.SerialOrMac} · R: {item.Secondary!.SerialOrMac}" : c.SerialOrMac,
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.Parse("#7F8EA6")),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        top.Children.Add(meta);

        var isExpanded = _expandedKeys.Contains(c.Path);
        var detailsPanel = new StackPanel { Spacing = 8, IsVisible = isExpanded };
        var toggleBtn = new Button { Content = isExpanded ? "▾" : "▸", Classes = { "ghost" }, FontSize = 11, Padding = new Thickness(7, 4), VerticalAlignment = VerticalAlignment.Top };
        Grid.SetColumn(toggleBtn, 2);
        var expandKey = c.Path;
        toggleBtn.Click += (_, _) =>
        {
            var nowExpanded = !detailsPanel.IsVisible;
            detailsPanel.IsVisible = nowExpanded;
            toggleBtn.Content = nowExpanded ? "▾" : "▸";
            if (nowExpanded) _expandedKeys.Add(expandKey);
            else _expandedKeys.Remove(expandKey);
        };
        top.Children.Add(toggleBtn);
        root.Children.Add(top);

        var modeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        modeRow.Children.Add(new TextBlock
        {
            Text = (item.IsPair ? L.T("label_pair_mode") : L.T("label_output_mode")) + ":",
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
        if (item.IsPair)
        {
            ToolTip.SetTip(modeCombo, L.T("label_pair_mode_sub"));
        }
        Grid.SetColumn(modeCombo, 1);

        (string Key, string Tag)[] modeItems =
        [
            ("mode_default_global", "default"),
            ("mode_xbox360", "xbox360"),
            ("mode_switchpro", "switchpro"),
            ("mode_dualsense", "dualsense"),
            ("mode_ds4", "ds4"),
            ("mode_none", "none")
        ];
        var selectedTag = string.IsNullOrWhiteSpace(c.OutputModeOverride) ? "default" : c.OutputModeOverride.ToLowerInvariant();
        var selIdx = 0;
        for (var i = 0; i < modeItems.Length; i++)
        {
            modeCombo.Items.Add(new ComboBoxItem { Content = L.T(modeItems[i].Key), Tag = modeItems[i].Tag });
            if (string.Equals(modeItems[i].Tag, selectedTag, StringComparison.OrdinalIgnoreCase))
            {
                selIdx = i;
            }
        }
        modeCombo.SelectedIndex = selIdx;
        modeCombo.SelectionChanged += async (_, _) =>
        {
            if (_buildingCards || modeCombo.SelectedItem is not ComboBoxItem item2 || item2.Tag is not string tag)
            {
                return;
            }
            await SetControllerModeAsync(c.Path, tag);
        };
        modeRow.Children.Add(modeCombo);
        detailsPanel.Children.Add(modeRow);

        var gyroOverrideRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        gyroOverrideRow.Children.Add(new TextBlock
        {
            Text = L.T("label_gyro_override") + ":",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#94A3B8")),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        var gyroCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 11, Padding = new Thickness(8, 3) };
        Grid.SetColumn(gyroCombo, 1);
        (string Key, string Tag)[] gyroItems =
        [
            ("mode_default_global", "default"),
            ("gyro_none", "none"),
            ("gyro_mouse", "mouse"),
            ("gyro_joy_left", "joy_left"),
            ("gyro_joy_right", "joy_right")
        ];
        foreach (var (gk, gt) in gyroItems) gyroCombo.Items.Add(new ComboBoxItem { Content = L.T(gk), Tag = gt });
        SelectComboByTag(gyroCombo, string.IsNullOrWhiteSpace(c.GyroModeOverride) ? "default" : c.GyroModeOverride.ToLowerInvariant());
        gyroCombo.SelectionChanged += async (_, _) =>
        {
            if (_buildingCards || gyroCombo.SelectedItem is not ComboBoxItem item2 || item2.Tag is not string tag) return;
            await SetControllerGyroModeAsync(c.Path, tag);
        };
        gyroOverrideRow.Children.Add(gyroCombo);
        detailsPanel.Children.Add(gyroOverrideRow);

        if (c.Type.Contains("Joycon2", StringComparison.OrdinalIgnoreCase))
        {
            var optRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            optRow.Children.Add(new TextBlock
            {
                Text = L.T("label_optical_mouse_override") + ":",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.Parse("#94A3B8")),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            var optCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 11, Padding = new Thickness(8, 3) };
            Grid.SetColumn(optCombo, 1);
            optCombo.Items.Add(new ComboBoxItem { Content = L.T("mode_default_global"), Tag = "default" });
            optCombo.Items.Add(new ComboBoxItem { Content = L.T("opt_enabled"), Tag = "true" });
            optCombo.Items.Add(new ComboBoxItem { Content = L.T("opt_disabled"), Tag = "false" });
            SelectComboByTag(optCombo, c.OpticalMouseOverride.HasValue ? (c.OpticalMouseOverride.Value ? "true" : "false") : "default");
            optCombo.SelectionChanged += async (_, _) =>
            {
                if (_buildingCards || optCombo.SelectedItem is not ComboBoxItem item2 || item2.Tag is not string tag) return;
                await SetControllerOpticalMouseAsync(c.Path, tag);
            };
            optRow.Children.Add(optCombo);
            detailsPanel.Children.Add(optRow);
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var locateBtn = new Button { Content = L.T("btn_locate"), Classes = { "ghost" }, FontSize = 11, Padding = new Thickness(9, 5) };
        locateBtn.Click += async (_, _) =>
        {
            await RunActionAsync("locate", c.Path);
            if (item.Secondary != null) await RunActionAsync("locate", item.Secondary.Path);
        };
        actions.Children.Add(locateBtn);

        if (c.IsJoycon)
        {
            var joinBtn = new Button { Content = item.IsPair || c.IsJoined ? L.T("btn_split") : L.T("btn_join"), Classes = { "ghost" }, FontSize = 11, Padding = new Thickness(9, 5) };
            joinBtn.Click += async (_, _) => await RunActionAsync("join", c.Path);
            actions.Children.Add(joinBtn);
        }

        var dcBtn = new Button { Content = L.T("btn_disconnect"), Classes = { "ghost" }, FontSize = 11, Padding = new Thickness(9, 5) };
        dcBtn.Click += async (_, _) =>
        {
            await RunActionAsync("disconnect", c.Path);
            if (item.Secondary != null) await RunActionAsync("disconnect", item.Secondary.Path);
        };
        actions.Children.Add(dcBtn);

        detailsPanel.Children.Add(actions);
        root.Children.Add(detailsPanel);
        card.Child = root;
        return card;
    }

    private static string FormatModeChip(string mode, bool isOverride)
    {
        var label = L.ModeShortLabel(mode);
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

    private Bitmap? LoadControllerIcon(ControllerDisplayItem item)
    {
        var l = item.Primary;
        var r = item.Secondary;
        var key = r != null
            ? $"pair:{l.Type}:{l.BodyColorHex}:{l.ButtonColorHex}:{l.AccentColorHex}:{l.Charging}|{r.Type}:{r.BodyColorHex}:{r.ButtonColorHex}:{r.AccentColorHex}:{r.Charging}"
            : $"single:{l.Type}:{l.BodyColorHex}:{l.ButtonColorHex}:{l.AccentColorHex}:{l.Charging}";

        if (_iconCache.TryGetValue(key, out var cached)) return cached;

        try
        {
            var width = r != null ? 56 : 48;
            const int height = 48;
            var rgba = r != null
                ? ControllerIconRenderer.RenderJoinedPairRgba(
                    l.Type, l.BodyColorHex, l.ButtonColorHex, l.AccentColorHex, l.Charging,
                    r.Type, r.BodyColorHex, r.ButtonColorHex, r.AccentColorHex, r.Charging,
                    width, height)
                : ControllerIconRenderer.RenderSingleRgba(
                    l.Type, l.BodyColorHex, l.ButtonColorHex, l.AccentColorHex, l.Charging,
                    width, height);
            var bgra = ControllerIconRenderer.ConvertRgbaToBgra(rgba);
            var wb = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
            using (var fb = wb.Lock())
            {
                Marshal.Copy(bgra, 0, fb.Address, bgra.Length);
            }
            _iconCache[key] = wb;
            return wb;
        }
        catch
        {
            return null;
        }
    }

    public async Task TriggerPairAsync()
    {
        _pairing = true;
        PairButton.IsEnabled = false;
        PairButton.Content = L.T("btn_pair_scanning");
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
                ? L.T("toast_no_pair")
                : L.F("toast_paired", result));
        }
        catch (Exception e)
        {
            AppendLog($"BLE pairing error: {e.Message}");
        }
        finally
        {
            _pairing = false;
            PairButton.IsEnabled = true;
            PairButton.Content = L.T("btn_pair");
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
        var items = LinuxSystemSetup.RunDiagnostics(_lastStatus);
        DoctorChecksPanel.Children.Clear();
        var okCount = items.Count(i => i.Severity is DiagnosticSeverity.Ok or DiagnosticSeverity.Info);
        var issueCount = items.Count - okCount;
        DoctorSummaryText.Text = issueCount == 0
            ? L.F("doctor_summary_ok", items.Count)
            : L.F("doctor_summary_issues", okCount, issueCount);

        foreach (var item in items)
        {
            var (badge, hex) = item.Severity switch
            {
                DiagnosticSeverity.Ok => ("OK", "#10B981"),
                DiagnosticSeverity.Info => ("INFO", "#3B82F6"),
                DiagnosticSeverity.Warning => ("WARN", "#F59E0B"),
                _ => ("FAIL", "#EF4444")
            };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            row.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(999),
                Padding = new Thickness(6, 1),
                Background = new SolidColorBrush(Color.Parse(hex)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                Child = new TextBlock { Text = badge, FontSize = 9.5, FontWeight = FontWeight.Bold, Foreground = Brushes.White }
            });
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = item.Title, FontSize = 11.5, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#E2E8F0")) });
            text.Children.Add(new TextBlock { Text = item.Detail, FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#94A3B8")) });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            if (item.FixActionId == "update_rules")
            {
                var btn = new Button { Content = L.T("btn_update_rules"), FontSize = 10.5, Padding = new Thickness(8, 3), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                btn.Click += OnUpdateSystemRulesClicked;
                Grid.SetColumn(btn, 2);
                row.Children.Add(btn);
            }
            DoctorChecksPanel.Children.Add(row);
        }
        DoctorPanel.IsVisible = true;
    }

    private void OnCloseDoctorClicked(object? sender, RoutedEventArgs e)
        => DoctorPanel.IsVisible = false;

    private void OnClearLogsClicked(object? sender, RoutedEventArgs e)
    {
        _logBuffer.Clear();
        LogTextBox.Text = string.Empty;
    }

    private void OnLogSearchChanged(object? sender, TextChangedEventArgs e)
        => ApplyLogFilter();

    private void OnLogWarnToggled(object? sender, RoutedEventArgs e)
        => ApplyLogFilter();

    private void ApplyLogFilter()
    {
        var query = (LogSearchBox.Text ?? string.Empty).Trim();
        var warnOnly = LogWarnOnlyToggle.IsChecked == true;
        if (string.IsNullOrEmpty(query) && !warnOnly)
        {
            LogTextBox.Text = _logBuffer.ToString();
            LogScroller.ScrollToEnd();
            return;
        }

        var lines = _logBuffer.ToString().Split('\n');
        var sb = new StringBuilder();
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (string.IsNullOrEmpty(line)) continue;
            if (warnOnly && !line.Contains("WARN", StringComparison.OrdinalIgnoreCase) &&
                !line.Contains("FAIL", StringComparison.OrdinalIgnoreCase) &&
                !line.Contains("ERROR", StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrEmpty(query) && !line.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            sb.AppendLine(line);
        }
        LogTextBox.Text = sb.ToString();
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
            ChkAutoDiscoverBle.IsChecked = !cfg.TryGetValue("AutoDiscoverSwitch2Ble", out var ab) || !string.Equals(ab, "false", StringComparison.OrdinalIgnoreCase);
            ChkSwapAB.IsChecked = IsTrue("SwapAB");
            ChkSwapXY.IsChecked = IsTrue("SwapXY");
            ChkPro2Audio.IsChecked = IsTrue("EnablePro2Audio");
            ChkPro2Mirror.IsChecked = !cfg.TryGetValue("Pro2AudioMirror", out var pm) || !string.Equals(pm, "false", StringComparison.OrdinalIgnoreCase);
            ChkPro2Mic.IsChecked = IsTrue("EnablePro2UsbMic");
            ChkAutoMic.IsChecked = IsTrue("AutoSwitchPro2UsbMic");
            ChkOpticalMouse.IsChecked = !cfg.TryGetValue("EnableJoycon2OpticalMouse", out var om2) || !string.Equals(om2, "false", StringComparison.OrdinalIgnoreCase);
            _configuredGyroTarget = cfg.TryGetValue("GyroTarget", out var gt) && !string.IsNullOrWhiteSpace(gt) ? gt : "p1";
            _lastGyroTargetSig = string.Empty;

            var langCode = cfg.TryGetValue("Language", out var lc) && !string.IsNullOrWhiteSpace(lc) ? lc : "auto";
            L.SetLanguage(langCode);
            SelectComboByTag(CmbLanguage, langCode);

            _configuredCloseBehavior = cfg.TryGetValue("CloseBehavior", out var cbVal) && !string.IsNullOrWhiteSpace(cbVal) ? cbVal : "ask";
            SelectComboByTag(CmbCloseBehavior, _configuredCloseBehavior);

            var gyro = cfg.TryGetValue("GyroToJoyOrMouse", out var gv) ? gv : "none";
            SelectComboByTag(CmbGyroMode, gyro);
        }
        finally
        {
            _loadingConfig = false;
        }
    }

    private void ApplyTranslations()
    {
        if (_shuttingDown) return;
        var prev = _loadingConfig;
        _loadingConfig = true;
        try
        {
            OutputLabel.Text = L.T("label_default_output") + ":";
            var selOut = (CmbGlobalOutputMode.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "xbox360";
            CmbGlobalOutputMode.Items.Clear();
            CmbGlobalOutputMode.Items.Add(new ComboBoxItem { Content = L.T("mode_xbox360_default"), Tag = "xbox360" });
            CmbGlobalOutputMode.Items.Add(new ComboBoxItem { Content = L.T("mode_switchpro"), Tag = "switchpro" });
            CmbGlobalOutputMode.Items.Add(new ComboBoxItem { Content = L.T("mode_dualsense"), Tag = "dualsense" });
            CmbGlobalOutputMode.Items.Add(new ComboBoxItem { Content = L.T("mode_ds4"), Tag = "ds4" });
            CmbGlobalOutputMode.Items.Add(new ComboBoxItem { Content = L.T("mode_none"), Tag = "none" });
            SelectComboByTag(CmbGlobalOutputMode, selOut);

            PairButton.Content = _pairing ? L.T("btn_pair_scanning") : L.T("btn_pair");
            DoctorButton.Content = L.T("btn_doctor");
            SettingsToggle.Content = L.T("tab_settings");
            RulesBannerTitle.Text = L.T("rules_banner_title");
            UpdateRulesButton.Content = L.T("btn_update_rules");
            ProtonSwitchX360Button.Content = L.T("btn_switch_x360");
            ProtonDismissButton.Content = L.T("btn_dismiss");
            ConnectedTitleText.Text = L.T("label_connected");
            EmptyTitleText.Text = L.T("empty_title");
            EmptyDescText.Text = L.T("empty_desc");
            SettingsTitleText.Text = L.T("tab_settings");
            LanguageLabel.Text = L.T("set_language");
            CloseBehaviorLabel.Text = L.T("set_close_behavior");
            var selClose = (CmbCloseBehavior.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? _configuredCloseBehavior;
            CmbCloseBehavior.Items.Clear();
            CmbCloseBehavior.Items.Add(new ComboBoxItem { Content = L.T("close_opt_ask"), Tag = "ask" });
            CmbCloseBehavior.Items.Add(new ComboBoxItem { Content = L.T("close_opt_tray"), Tag = "tray" });
            CmbCloseBehavior.Items.Add(new ComboBoxItem { Content = L.T("close_opt_quit"), Tag = "quit" });
            SelectComboByTag(CmbCloseBehavior, selClose);

            ChkHide.Content = L.T("set_hide_phys");
            ChkMotion.Content = L.T("set_motion");
            ChkRumble.Content = L.T("set_rumble");
            ChkAutoDiscoverBle.Content = L.T("set_ble_auto_discover");
            ChkSwapAB.Content = L.T("set_swap_ab");
            ChkSwapXY.Content = L.T("set_swap_xy");
            AudioSectionLabel.Text = L.T("set_group_audio");
            ChkPro2Audio.Content = L.T("set_pro2_audio");
            ChkPro2Mirror.Content = L.T("set_pro2_mirror");
            ChkPro2Mic.Content = L.T("set_pro2_mic");
            ChkAutoMic.Content = L.T("set_auto_mic");
            GyroModeLabel.Text = L.T("set_gyro_mode");
            var selGyro = (CmbGyroMode.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "none";
            CmbGyroMode.Items.Clear();
            CmbGyroMode.Items.Add(new ComboBoxItem { Content = L.T("gyro_none"), Tag = "none" });
            CmbGyroMode.Items.Add(new ComboBoxItem { Content = L.T("gyro_mouse"), Tag = "mouse" });
            CmbGyroMode.Items.Add(new ComboBoxItem { Content = L.T("gyro_joy_left"), Tag = "joy_left" });
            CmbGyroMode.Items.Add(new ComboBoxItem { Content = L.T("gyro_joy_right"), Tag = "joy_right" });
            SelectComboByTag(CmbGyroMode, selGyro);
            GyroTargetLabel.Text = L.T("set_gyro_target");
            ChkOpticalMouse.Content = L.T("set_optical_mouse");
            LogsTitleText.Text = L.T("tab_logs");
            LogSearchBox.Watermark = L.T("log_search_placeholder");
            LogWarnOnlyToggle.Content = L.T("log_filter_warn");
            ClearLogsButton.Content = L.T("btn_clear");
            DoctorRecheckButton.Content = L.T("btn_recheck");
            CopyLogsButton.Content = L.T("btn_copy_logs");

            _lastGyroTargetSig = string.Empty;
            _lastCardsSignature = string.Empty;
            if (_inProcessEngine != null) RenderStatus(_inProcessEngine.GetStatus());
        }
        finally
        {
            _loadingConfig = prev;
        }
    }

    private async void OnLanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingConfig || CmbLanguage.SelectedItem is not ComboBoxItem item || item.Tag is not string code) return;
        L.SetLanguage(code);
        await SetConfigAsync("Language", code);
    }

    private async void OnCloseBehaviorChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingConfig || CmbCloseBehavior.SelectedItem is not ComboBoxItem item || item.Tag is not string val) return;
        _configuredCloseBehavior = val;
        await SetConfigAsync("CloseBehavior", val);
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

    private async Task SetControllerGyroModeAsync(string path, string modeTag)
    {
        try
        {
            if (_usingDaemon)
            {
                var resp = await _ipcClient.CallAsync(new IpcRequest("controller.gyro", path, modeTag));
                if (!resp.Ok) throw new InvalidOperationException(resp.Error);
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

        _lastCardsSignature = string.Empty;
        await RefreshStatusAsync();
    }

    private async Task SetControllerOpticalMouseAsync(string path, string stateTag)
    {
        try
        {
            if (_usingDaemon)
            {
                var resp = await _ipcClient.CallAsync(new IpcRequest("controller.optical_mouse", path, stateTag));
                if (!resp.Ok) throw new InvalidOperationException(resp.Error);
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
        if (_loadingConfig || CmbGyroMode.SelectedItem is not ComboBoxItem item || item.Tag is not string mode) return;
        await SetConfigAsync("GyroToJoyOrMouse", mode);
    }

    private async void OnGyroTargetChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingConfig || CmbGyroTarget.SelectedItem is not ComboBoxItem item || item.Tag is not string target) return;
        _configuredGyroTarget = target;
        await SetConfigAsync("GyroTarget", target);
    }

    private async void OnSwitchToXbox360Clicked(object? sender, RoutedEventArgs e)
    {
        ProtonSwitchX360Button.IsEnabled = false;
        try
        {
            await SetConfigAsync("OutputMode", "xbox360");
            var controllers = _lastStatus?.Controllers;
            if (controllers != null)
            {
                foreach (var c in controllers)
                {
                    if (c.OutputModeOverride is string ov &&
                        (string.Equals(ov, "dualsense", StringComparison.OrdinalIgnoreCase)
                         || string.Equals(ov, "ds4", StringComparison.OrdinalIgnoreCase)
                         || string.Equals(ov, "switchpro", StringComparison.OrdinalIgnoreCase)))
                    {
                        await SetControllerModeAsync(c.Path, "default");
                    }
                }
            }

            var prev = _loadingConfig;
            _loadingConfig = true;
            try
            {
                SelectComboByTag(CmbGlobalOutputMode, "xbox360");
            }
            finally
            {
                _loadingConfig = prev;
            }
            _lastCardsSignature = string.Empty;
            ProtonCompatBanner.IsVisible = false;
            AppendLog(L.T("toast_switched_x360"));
            await RefreshStatusAsync();
        }
        finally
        {
            ProtonSwitchX360Button.IsEnabled = true;
        }
    }

    private void OnDismissProtonBannerClicked(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_activeProtonWarningGame))
        {
            _dismissedProtonGames.Add(_activeProtonWarningGame);
        }
        ProtonCompatBanner.IsVisible = false;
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

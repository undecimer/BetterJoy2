using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Configuration;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BetterJoy.Config;
using BetterJoy.Controller;
using BetterJoy.Controller.Mapping;
using BetterJoy.Controller.Switch2;
using BetterJoy.Forms;
using BetterJoy.Hardware.SubCommand;
using BetterJoy.Localization;
using BetterJoy.Logging;
using BetterJoy.Platform;
using BetterJoy.Properties;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using WpfButton = System.Windows.Controls.Button;
using WpfTextBlock = System.Windows.Controls.TextBlock;
using WpfTextBox = System.Windows.Controls.TextBox;
using WinForms = System.Windows.Forms;

namespace BetterJoy.WinUi;

/// <summary>
/// Native Windows 10/11 WinUI 3 Fluent + Mica main window built with WPF-UI 4.2
/// in pure C# (no project XAML files) so Linux cross-compilation stays green.
/// </summary>
internal sealed class FluentMainWindow : FluentWindow, IControllerUiHost
{
    private static readonly (string Key, string Tag)[] GlobalOutputModes =
    [
        ("mode_xbox360_default", "xbox360"),
        ("mode_switchpro", "switchpro"),
        ("mode_dualsense", "dualsense"),
        ("mode_ds4", "ds4"),
        ("mode_none", "none")
    ];

    private static readonly (string Key, ControllerOutputMode? Mode)[] PerControllerModes =
    [
        ("mode_default_global", null),
        ("mode_xbox360", ControllerOutputMode.Xbox360),
        ("mode_switchpro", ControllerOutputMode.SwitchPro),
        ("mode_dualsense", ControllerOutputMode.DualSense),
        ("mode_ds4", ControllerOutputMode.DualShock4),
        ("mode_none", ControllerOutputMode.None)
    ];

    private readonly Logger? _logger;
    private readonly ControllerCalibrationRunner _calibration;
    private readonly MainFormConfig _formConfig;
    private readonly Dictionary<int, IControllerDevice> _controllers = [];
    private readonly Dictionary<int, BatteryLevel> _batteryLevels = [];
    private readonly HashSet<string> _expandedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BitmapImage?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly StringBuilder _logBuffer = new();
    private readonly WinForms.NotifyIcon _notifyIcon;
    private WinForms.ToolStripItem? _trayShowItem;
    private WinForms.ToolStripItem? _trayPairItem;
    private WinForms.ToolStripItem? _trayQuitItem;

    // Header & chrome
    private readonly WpfTextBlock _defaultOutputLabel;
    private readonly ComboBox _globalOutputCombo;
    private readonly Wpf.Ui.Controls.Button _pairButton;
    private readonly InfoBar _driverInfoBar;
    private readonly List<(string Id, WpfButton Button)> _tabButtons = [];

    // Pages
    private readonly FrameworkElement _controllersPage;
    private readonly ContentControl _settingsPage;
    private readonly ContentControl _toolsPage;
    private readonly FrameworkElement _logsPage;

    // Dynamic widgets
    private readonly WpfTextBlock _connectedHeaderText;
    private readonly WpfTextBlock _emptyTitleText;
    private readonly WpfTextBlock _emptyDescText;
    private readonly WpfTextBlock _controllerCountText;
    private readonly Card _emptyStateCard;
    private readonly StackPanel _controllersStack;
    private readonly Wpf.Ui.Controls.TextBox _logSearchBox;
    private readonly ComboBox _logLevelCombo;
    private readonly WpfButton _copyLogsBtn;
    private readonly WpfButton _clearLogsBtn;
    private readonly StackPanel _logsStack;
    private readonly ScrollViewer _logScroller;
    private readonly List<(string Level, string Text)> _logEntries = [];
    private bool _pairing;

    private bool _started;
    private bool _loadingConfig;
    private bool _closing;
    private bool _allowClose;
    private bool _forceQuit;

    bool IControllerUiHost.AllowCalibration => _formConfig.AllowCalibration;

    public FluentMainWindow(Logger? logger)
    {
        _logger = logger;
        _formConfig = new MainFormConfig(_logger);
        _formConfig.Update();
        L.SetLanguage(_formConfig.Language);

        _calibration = new ControllerCalibrationRunner(
            _logger,
            msg => AppendLog(msg),
            () => { });

        Title = "BetterJoy2";
        Width = 980;
        Height = 680;
        MinWidth = 760;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ExtendsContentIntoTitleBar = true;
        WindowCornerPreference = WindowCornerPreference.Round;

        try
        {
            WindowBackdropType = Environment.OSVersion.Version.Build >= 22000
                ? WindowBackdropType.Mica
                : WindowBackdropType.Acrylic;
        }
        catch
        {
            // Fallback to solid theme surface when DWM backdrop is unavailable.
        }

        _notifyIcon = CreateTrayIcon();

        var rootGrid = new Grid();
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // TitleBar
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Nav + Global Output
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Driver InfoBar
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Content

        var titleBar = new TitleBar
        {
            Title = $"BetterJoy2  {Program.ProgramVersion}",
            ShowMaximize = true,
            ShowMinimize = true,
            ShowClose = true
        };
        Grid.SetRow(titleBar, 0);
        rootGrid.Children.Add(titleBar);

        // Navigation + Global Output bar
        var navBar = new Grid { Margin = new Thickness(20, 4, 20, 10) };
        navBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        navBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        tabs.Children.Add(CreateTabButton("controllers", L.T("tab_controllers")));
        tabs.Children.Add(CreateTabButton("settings", L.T("tab_settings")));
        tabs.Children.Add(CreateTabButton("tools", L.T("tab_tools")));
        tabs.Children.Add(CreateTabButton("logs", L.T("tab_logs")));
        navBar.Children.Add(tabs);

        var outputRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _defaultOutputLabel = new WpfTextBlock
        {
            Text = L.T("label_default_output") + ":",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            Opacity = 0.78
        };
        outputRow.Children.Add(_defaultOutputLabel);
        _globalOutputCombo = new ComboBox { Width = 210, VerticalAlignment = VerticalAlignment.Center };
        PopulateGlobalOutputComboItems();
        _globalOutputCombo.SelectionChanged += async (_, _) => await OnGlobalOutputChangedAsync();
        outputRow.Children.Add(_globalOutputCombo);
        _pairButton = new Wpf.Ui.Controls.Button
        {
            Content = L.T("btn_pair"),
            Appearance = ControlAppearance.Primary,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        _pairButton.Click += async (_, _) => await TriggerPairSwitch2Async();
        outputRow.Children.Add(_pairButton);
        Grid.SetColumn(outputRow, 1);
        navBar.Children.Add(outputRow);
        Grid.SetRow(navBar, 1);
        rootGrid.Children.Add(navBar);

        // Driver Readiness InfoBar
        _driverInfoBar = new InfoBar
        {
            Margin = new Thickness(20, 0, 20, 10),
            IsOpen = false,
            IsClosable = true,
            Severity = InfoBarSeverity.Warning,
            Title = "Driver Setup Required"
        };
        Grid.SetRow(_driverInfoBar, 2);
        rootGrid.Children.Add(_driverInfoBar);

        // Pages host
        var host = new Grid { Margin = new Thickness(20, 0, 20, 18) };
        Grid.SetRow(host, 3);
        _controllersPage = BuildControllersPage(out _connectedHeaderText, out _emptyTitleText, out _emptyDescText, out _controllerCountText, out _emptyStateCard, out _controllersStack);
        _settingsPage = new ContentControl { Content = BuildSettingsPage() };
        _toolsPage = new ContentControl { Content = BuildToolsPage() };
        _logsPage = BuildLogsPage(out _logSearchBox, out _logLevelCombo, out _copyLogsBtn, out _clearLogsBtn, out _logsStack, out _logScroller);

        host.Children.Add(_controllersPage);
        host.Children.Add(_settingsPage);
        host.Children.Add(_toolsPage);
        host.Children.Add(_logsPage);
        rootGrid.Children.Add(host);

        Content = rootGrid;
        SelectTab("controllers");
        SyncGlobalOutputCombo();

        if (_logger != null)
        {
            _logger.OnMessageLogged += OnMessageLogged;
        }
        L.LanguageChanged += OnLanguageChanged;

        Loaded += OnLoaded;
        ContentRendered += OnContentRendered;
        StateChanged += OnWindowStateChanged;
        Closing += OnWindowClosing;
    }

    private void PopulateGlobalOutputComboItems()
    {
        var prevLoading = _loadingConfig;
        _loadingConfig = true;
        try
        {
            var prevTag = (_globalOutputCombo.SelectedItem as ComboBoxItem)?.Tag as string;
            _globalOutputCombo.Items.Clear();
            var sel = 0;
            for (var i = 0; i < GlobalOutputModes.Length; i++)
            {
                var (key, tag) = GlobalOutputModes[i];
                _globalOutputCombo.Items.Add(new ComboBoxItem { Content = L.T(key), Tag = tag });
                if (prevTag != null && string.Equals(tag, prevTag, StringComparison.OrdinalIgnoreCase))
                {
                    sel = i;
                }
            }
            if (prevTag != null)
            {
                _globalOutputCombo.SelectedIndex = sel;
            }
        }
        finally
        {
            _loadingConfig = prevLoading;
        }
    }

    private void OnLanguageChanged()
    {
        _ = Dispatcher.BeginInvoke(RefreshLocalization);
    }

    private void RefreshLocalization()
    {
        if (_closing) return;

        foreach (var (id, btn) in _tabButtons)
        {
            btn.Content = id switch
            {
                "controllers" => L.T("tab_controllers"),
                "settings" => L.T("tab_settings"),
                "tools" => L.T("tab_tools"),
                "logs" => L.T("tab_logs"),
                _ => btn.Content
            };
        }

        _defaultOutputLabel.Text = L.T("label_default_output") + ":";
        PopulateGlobalOutputComboItems();
        _pairButton.Content = _pairing ? L.T("btn_pair_scanning") : L.T("btn_pair");

        _connectedHeaderText.Text = L.T("label_connected");
        _emptyTitleText.Text = L.T("empty_title");
        _emptyDescText.Text = L.T("empty_desc");
        _logSearchBox.PlaceholderText = L.T("log_search_placeholder");
        _copyLogsBtn.Content = L.T("btn_copy_logs");
        _clearLogsBtn.Content = L.T("btn_clear");

        if (_trayShowItem != null) _trayShowItem.Text = L.T("tray_show");
        if (_trayPairItem != null) _trayPairItem.Text = L.T("tray_pair");
        if (_trayQuitItem != null) _trayQuitItem.Text = L.T("tray_quit");

        _settingsPage.Content = BuildSettingsPage();
        _toolsPage.Content = BuildToolsPage();
        RebuildControllerCards();
    }

    private WinForms.NotifyIcon CreateTrayIcon()
    {
        var menu = new WinForms.ContextMenuStrip();
        _trayShowItem = menu.Items.Add(L.T("tray_show"), null, (_, _) => ShowFromTray());
        _trayPairItem = menu.Items.Add(L.T("tray_pair"), null, (_, _) =>
        {
            ShowFromTray();
            _ = Dispatcher.BeginInvoke(async () => await TriggerPairSwitch2Async());
        });
        _trayQuitItem = menu.Items.Add(L.T("tray_quit"), null, (_, _) =>
        {
            _forceQuit = true;
            Dispatcher.BeginInvoke(Close);
        });

        var icon = new WinForms.NotifyIcon
        {
            Icon = BetterJoy.Properties.Resources.betterjoy_icon,
            Text = "BetterJoy2",
            ContextMenuStrip = menu,
            Visible = false
        };
        icon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                ShowFromTray();
            }
        };
        return icon;
    }

    private WpfButton CreateTabButton(string id, string label)
    {
        var btn = new Wpf.Ui.Controls.Button
        {
            Content = label,
            Margin = new Thickness(0, 0, 6, 0),
            Padding = new Thickness(12, 6, 12, 6),
            Appearance = ControlAppearance.Transparent
        };
        btn.Click += (_, _) => SelectTab(id);
        _tabButtons.Add((id, btn));
        return btn;
    }

    private void SelectTab(string id)
    {
        _controllersPage.Visibility = id == "controllers" ? Visibility.Visible : Visibility.Collapsed;
        _settingsPage.Visibility = id == "settings" ? Visibility.Visible : Visibility.Collapsed;
        _toolsPage.Visibility = id == "tools" ? Visibility.Visible : Visibility.Collapsed;
        _logsPage.Visibility = id == "logs" ? Visibility.Visible : Visibility.Collapsed;

        foreach (var (tabId, btn) in _tabButtons)
        {
            if (btn is Wpf.Ui.Controls.Button uiBtn)
            {
                uiBtn.Appearance = tabId == id ? ControlAppearance.Primary : ControlAppearance.Transparent;
            }
        }
    }

    private FrameworkElement BuildControllersPage(
        out WpfTextBlock connectedHeaderText,
        out WpfTextBlock emptyTitleText,
        out WpfTextBlock emptyDescText,
        out WpfTextBlock countText,
        out Card emptyCard,
        out StackPanel stack)
    {
        var outer = new StackPanel();
        var header = new Grid { Margin = new Thickness(2, 0, 2, 10) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        connectedHeaderText = new WpfTextBlock { Text = L.T("label_connected"), FontSize = 15, FontWeight = FontWeights.SemiBold };
        header.Children.Add(connectedHeaderText);
        countText = new WpfTextBlock { Text = ControllerDisplayHelper(0, 0), Opacity = 0.72, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(countText, 1);
        header.Children.Add(countText);
        outer.Children.Add(header);

        emptyTitleText = new WpfTextBlock
        {
            Text = L.T("empty_title"),
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 6)
        };
        emptyDescText = new WpfTextBlock
        {
            Text = L.T("empty_desc"),
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        emptyCard = new Card
        {
            Padding = new Thickness(24),
            Content = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { emptyTitleText, emptyDescText }
            }
        };
        outer.Children.Add(emptyCard);

        stack = new StackPanel();
        outer.Children.Add(stack);

        return new ScrollViewer { Content = outer, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private FrameworkElement BuildSettingsPage()
    {
        var stack = new StackPanel();

        var startInTrayToggle = new ToggleSwitch { IsChecked = Settings.IntValue("StartInTray") == 1 };
        startInTrayToggle.Click += (_, _) =>
        {
            Settings.SetValue("StartInTray", startInTrayToggle.IsChecked == true ? "1" : "0");
            Settings.Save();
        };
        stack.Children.Add(MakeCardRow(L.T("win_start_tray"), L.T("win_start_tray_sub"), startInTrayToggle));

        var startOnBootToggle = new ToggleSwitch { IsChecked = IsRunOnBootSet() };
        startOnBootToggle.Click += (_, _) =>
        {
            try
            {
                SetRunOnBoot(startOnBootToggle.IsChecked == true);
            }
            catch (Exception ex)
            {
                _logger?.Log("Cannot set run on boot.", ex);
                startOnBootToggle.IsChecked = !startOnBootToggle.IsChecked;
            }
        };
        stack.Children.Add(MakeCardRow(L.T("win_start_boot"), L.T("win_start_boot_sub"), startOnBootToggle));

        var allKeys = ConfigurationManager.AppSettings.AllKeys;
        foreach (var key in allKeys)
        {
            if (string.IsNullOrWhiteSpace(key)) continue;
            var rawVal = ConfigurationManager.AppSettings[key] ?? string.Empty;
            FrameworkElement editor = BuildConfigEditor(key, rawVal);
            stack.Children.Add(MakeCardRow(key, GetSettingHint(key), editor));
        }

        return new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private FrameworkElement BuildConfigEditor(string key, string value)
    {
        if (key is "DebugType" or "GyroToJoyOrMouse" or "DoNotRejoinJoycons" or "SticksShape" or "OutputMode" or "CloseBehavior" or "Language")
        {
            var combo = new ComboBox { Width = 210 };
            List<(string Label, string Tag)> items = key switch
            {
                "DebugType" => Enum.GetValues<Joycon.DebugType>().Select(e => (e.ToString().ToLowerInvariant(), e.ToString().ToLowerInvariant())).ToList(),
                "GyroToJoyOrMouse" =>
                [
                    (L.T("gyro_none"), "none"),
                    (L.T("gyro_joy_left"), "joy_left"),
                    (L.T("gyro_joy_right"), "joy_right"),
                    (L.T("gyro_mouse"), "mouse")
                ],
                "DoNotRejoinJoycons" => Enum.GetValues<Joycon.Orientation>().Select(e => (e.ToString().ToLowerInvariant(), e.ToString().ToLowerInvariant())).ToList(),
                "SticksShape" => Enum.GetValues<Joycon.StickShape>().Select(e => (e.ToString().ToLowerInvariant(), e.ToString().ToLowerInvariant())).ToList(),
                "OutputMode" =>
                [
                    (L.T("mode_xbox360"), "xbox360"),
                    (L.T("mode_switchpro"), "switchpro"),
                    (L.T("mode_dualsense"), "dualsense"),
                    (L.T("mode_ds4"), "ds4"),
                    (L.T("mode_none"), "none")
                ],
                "CloseBehavior" =>
                [
                    (L.T("close_opt_ask"), "ask"),
                    (L.T("close_opt_tray"), "tray"),
                    (L.T("close_opt_quit"), "quit")
                ],
                "Language" => L.SupportedLanguages.Select(l => (l.NativeName, l.Code)).ToList(),
                _ => []
            };
            var sel = 0;
            for (var i = 0; i < items.Count; i++)
            {
                combo.Items.Add(new ComboBoxItem { Content = items[i].Label, Tag = items[i].Tag });
                if (string.Equals(items[i].Tag, value, StringComparison.OrdinalIgnoreCase)) sel = i;
            }
            combo.SelectedIndex = sel;
            combo.SelectionChanged += async (_, _) =>
            {
                if (_loadingConfig || combo.SelectedItem is not ComboBoxItem item || item.Tag is not string chosen) return;
                await SaveAppSettingAsync(key, chosen);
                if (key == "OutputMode")
                {
                    SyncGlobalOutputCombo();
                }
                else if (key == "Language")
                {
                    L.SetLanguage(chosen);
                }
            };
            return combo;
        }

        if (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            var toggle = new ToggleSwitch { IsChecked = bool.Parse(value) };
            toggle.Click += async (_, _) =>
            {
                if (_loadingConfig) return;
                await SaveAppSettingAsync(key, toggle.IsChecked == true ? "true" : "false");
            };
            return toggle;
        }

        var tb = new Wpf.Ui.Controls.TextBox { Text = value, Width = 190 };
        tb.LostFocus += async (_, _) =>
        {
            if (_loadingConfig) return;
            await SaveAppSettingAsync(key, tb.Text);
        };
        return tb;
    }

    private FrameworkElement BuildToolsPage()
    {
        var stack = new StackPanel();

        // System Health (Doctor) live status card section
        var healthHeader = new Grid { Margin = new Thickness(2, 0, 2, 8) };
        healthHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        healthHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var healthTitle = new StackPanel();
        healthTitle.Children.Add(new WpfTextBlock { Text = L.T("win_doctor_title"), FontSize = 15, FontWeight = FontWeights.SemiBold });
        healthTitle.Children.Add(new WpfTextBlock { Text = L.T("win_doctor_sub"), FontSize = 11.5, Opacity = 0.72 });
        healthHeader.Children.Add(healthTitle);
        var recheckBtn = new Wpf.Ui.Controls.Button { Content = L.T("btn_recheck"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(recheckBtn, 1);
        healthHeader.Children.Add(recheckBtn);
        stack.Children.Add(healthHeader);

        var healthStack = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        recheckBtn.Click += async (_, _) => await PopulateWindowsDoctorAsync(healthStack);
        stack.Children.Add(healthStack);
        _ = PopulateWindowsDoctorAsync(healthStack);

        var reassignBtn = new Wpf.Ui.Controls.Button { Content = L.T("btn_open_remapper") };
        reassignBtn.Click += (_, _) =>
        {
            using var mapForm = new Reassign();
            mapForm.ActionAssigned += (_, _) => Program.UpdateInputEvents();
            mapForm.ShowDialog();
        };
        stack.Children.Add(MakeCardRow("Button / Action Remapping", "Configure global keyboard/mouse actions and button overrides", reassignBtn));

        var thirdPartyBtn = new Wpf.Ui.Controls.Button { Content = L.T("btn_manage_devices") };
        thirdPartyBtn.Click += (_, _) =>
        {
            using var dlg = new _3rdPartyControllers();
            dlg.ShowDialog();
        };
        stack.Children.Add(MakeCardRow("3rd-Party Controllers", "Register non-standard HID controllers with custom VID/PID", thirdPartyBtn));

        var vigemBtn = new Wpf.Ui.Controls.Button { Content = L.T("btn_install_vigembus") };
        vigemBtn.Click += (_, _) => LaunchBundledInstaller(@"Drivers\ViGEmBus_1.22.0_x64_x86_arm64.exe");
        stack.Children.Add(MakeCardRow("ViGEmBus Driver", "Required for Xbox 360 and DualShock 4 virtual controller output", vigemBtn));

        var hidHideBtn = new Wpf.Ui.Controls.Button { Content = L.T("btn_install_hidhide") };
        hidHideBtn.Click += (_, _) => LaunchBundledInstaller(@"Drivers\HidHide_1.5.230_x64.exe");
        stack.Children.Add(MakeCardRow("HidHide Driver", "Hides physical Nintendo controllers to prevent double input", hidHideBtn));

        var repoBtn = new Wpf.Ui.Controls.Button { Content = L.T("btn_open_github") };
        repoBtn.Click += (_, _) => OpenUrl("https://github.com/undecimer/BetterJoy2");
        stack.Children.Add(MakeCardRow("BetterJoy2 Repository", "Documentation, updates, and issue tracker", repoBtn));

        return new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private async Task PopulateWindowsDoctorAsync(StackPanel target)
    {
        var viiperUp = await Task.Run(async () =>
        {
            try
            {
                using var tcp = new TcpClient();
                using var cts = new CancellationTokenSource(400);
                await tcp.ConnectAsync("127.0.0.1", 3242, cts.Token).ConfigureAwait(false);
                return true;
            }
            catch
            {
                return false;
            }
        });

        _ = Dispatcher.InvokeAsync(() =>
        {
            target.Children.Clear();
            target.Children.Add(MakeDoctorRow(
                "ViGEmBus Driver",
                Program.EmClient != null ? "Connected — Xbox 360 and DualShock 4 emulation ready." : "Not detected — install ViGEmBus below and reboot.",
                Program.EmClient != null ? "OK" : "WARN",
                Program.EmClient != null ? Color.FromRgb(16, 185, 129) : Color.FromRgb(245, 158, 11)));

            target.Children.Add(MakeDoctorRow(
                "VIIPER Service (:3242)",
                viiperUp ? "Online — native Switch Pro and DualSense output ready." : "Offline — required only for native Switch Pro / DualSense modes.",
                viiperUp ? "OK" : "INFO",
                viiperUp ? Color.FromRgb(16, 185, 129) : Color.FromRgb(59, 130, 246)));

            var dsuRunning = Program.Server?.Running ?? false;
            target.Children.Add(MakeDoctorRow(
                "DSU Motion Server",
                dsuRunning ? $"Listening on {Program.Config.IP}:{Program.Config.Port}." : "Stopped or disabled in settings.",
                dsuRunning ? "OK" : "INFO",
                dsuRunning ? Color.FromRgb(16, 185, 129) : Color.FromRgb(59, 130, 246)));

            var bleActive = Switch2Manager.Instance != null;
            var autoOn = Switch2Manager.Instance?.AutoDiscoverEnabled ?? Program.Config.AutoDiscoverSwitch2Ble;
            target.Children.Add(MakeDoctorRow(
                "Switch 2 BLE Scanner",
                !bleActive ? "Unavailable (no Bluetooth LE adapter detected)."
                    : (autoOn ? "Auto-discovery active (0x0553 manufacturer filter)." : "Paused — use Pair Switch 2 button when needed."),
                bleActive ? "OK" : "WARN",
                bleActive ? Color.FromRgb(16, 185, 129) : Color.FromRgb(245, 158, 11)));
        });
    }

    private static CardControl MakeDoctorRow(string title, string detail, string badgeText, Color badgeColor)
    {
        var badge = new Border
        {
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(9, 2, 9, 2),
            Background = new SolidColorBrush(badgeColor),
            Child = new WpfTextBlock
            {
                Text = badgeText,
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White
            }
        };
        return MakeCardRow(title, detail, badge);
    }

    private async Task TriggerPairSwitch2Async()
    {
        if (_pairing) return;
        var mgr = Switch2Manager.Instance;
        if (mgr == null)
        {
            AppendLog("Switch 2 BLE adapter unavailable.");
            return;
        }

        _pairing = true;
        _pairButton.IsEnabled = false;
        _pairButton.Content = L.T("btn_pair_scanning");
        try
        {
            var paired = await mgr.PairAsync(TimeSpan.FromSeconds(15));
            AppendLog(string.IsNullOrEmpty(paired) ? L.T("toast_no_pair") : L.F("toast_paired", paired));
        }
        catch (Exception ex)
        {
            AppendLog($"BLE pairing error: {ex.Message}");
        }
        finally
        {
            _pairing = false;
            _pairButton.IsEnabled = true;
            _pairButton.Content = L.T("btn_pair");
        }
    }

    private FrameworkElement BuildLogsPage(
        out Wpf.Ui.Controls.TextBox searchBox,
        out ComboBox levelCombo,
        out WpfButton copyBtn,
        out WpfButton clearBtn,
        out StackPanel logsStack,
        out ScrollViewer scroller)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var bar = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        searchBox = new Wpf.Ui.Controls.TextBox
        {
            PlaceholderText = L.T("log_search_placeholder"),
            Margin = new Thickness(0, 0, 8, 0)
        };
        searchBox.TextChanged += (_, _) => RebuildLogsView();
        bar.Children.Add(searchBox);

        levelCombo = new ComboBox { Width = 165, Margin = new Thickness(0, 0, 8, 0) };
        levelCombo.Items.Add(new ComboBoxItem { Content = L.T("log_filter_all"), Tag = "all" });
        levelCombo.Items.Add(new ComboBoxItem { Content = L.T("log_filter_info"), Tag = "info" });
        levelCombo.Items.Add(new ComboBoxItem { Content = L.T("log_filter_warn"), Tag = "warn" });
        levelCombo.SelectedIndex = 0;
        levelCombo.SelectionChanged += (_, _) => RebuildLogsView();
        Grid.SetColumn(levelCombo, 1);
        bar.Children.Add(levelCombo);

        copyBtn = new Wpf.Ui.Controls.Button { Content = L.T("btn_copy_logs"), Appearance = ControlAppearance.Primary, Margin = new Thickness(0, 0, 8, 0) };
        copyBtn.Click += (_, _) => Clipboard.SetText(_logBuffer.ToString());
        Grid.SetColumn(copyBtn, 2);
        bar.Children.Add(copyBtn);

        clearBtn = new Wpf.Ui.Controls.Button { Content = L.T("btn_clear") };
        clearBtn.Click += (_, _) =>
        {
            _logBuffer.Clear();
            _logEntries.Clear();
            _logsStack.Children.Clear();
        };
        Grid.SetColumn(clearBtn, 3);
        bar.Children.Add(clearBtn);
        grid.Children.Add(bar);

        logsStack = new StackPanel { Margin = new Thickness(8, 6, 8, 6) };
        scroller = new ScrollViewer { Content = logsStack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var card = new Card { Content = scroller, Padding = new Thickness(4) };
        Grid.SetRow(card, 1);
        grid.Children.Add(card);
        return grid;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SystemThemeWatcher.Watch(this);
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        if (Settings.IntValue("StartInTray") == 1)
        {
            HideToTray();
        }
    }

    private void OnContentRendered(object? sender, EventArgs e)
    {
        if (_started) return;
        _started = true;
        Program.Start();
        _ = CheckDriverReadinessAsync();
    }

    private async Task CheckDriverReadinessAsync()
    {
        var cfg = new ControllerConfig(_logger);
        cfg.Update();
        var mode = cfg.ResolveGlobalOutputMode();

        if (mode is ControllerOutputMode.Xbox360 or ControllerOutputMode.DualShock4)
        {
            if (Program.EmClient == null)
            {
                ShowDriverBanner("ViGEmBus driver is not detected. Open Drivers & Tools to install ViGEmBus, then restart your PC.");
                return;
            }
        }
        else if (mode is ControllerOutputMode.SwitchPro or ControllerOutputMode.DualSense)
        {
            var viiperUp = await Task.Run(async () =>
            {
                try
                {
                    using var tcp = new TcpClient();
                    using var cts = new CancellationTokenSource(500);
                    await tcp.ConnectAsync("127.0.0.1", 3242, cts.Token).ConfigureAwait(false);
                    return true;
                }
                catch
                {
                    return false;
                }
            });

            if (!viiperUp)
            {
                ShowDriverBanner("Switch Pro / DualSense mode requires VIIPER running on 127.0.0.1:3242 (usbip-win2 + viiper service).");
                return;
            }
        }

        await Dispatcher.InvokeAsync(() => _driverInfoBar.IsOpen = false);
    }

    private void ShowDriverBanner(string message)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            _driverInfoBar.Message = message;
            _driverInfoBar.IsOpen = true;
        });
    }

    private void RebuildControllerCards()
    {
        var ordered = _controllers.Values.OrderBy(c => RuntimeContext.Mgr?.GetLogicalPlayerIndex(c) ?? c.PadId).ThenBy(c => c.PadId).ToList();
        var seen = new HashSet<IControllerDevice>();
        var items = new List<(int PlayerNum, IControllerDevice Primary, IControllerDevice? Secondary)>();

        foreach (var c in ordered)
        {
            if (!seen.Add(c)) continue;
            if (c.IsJoined && c.Other != null && c.Other != c && seen.Add(c.Other))
            {
                var left = c.IsLeft ? c : c.Other;
                var right = c.IsLeft ? c.Other : c;
                var pNum = (RuntimeContext.Mgr?.GetLogicalPlayerIndex(left) ?? Math.Min(left.PadId, right.PadId)) + 1;
                items.Add((pNum, left, right));
            }
            else
            {
                var pNum = (RuntimeContext.Mgr?.GetLogicalPlayerIndex(c) ?? c.PadId) + 1;
                items.Add((pNum, c, null));
            }
        }

        _controllerCountText.Text = ControllerDisplayHelper(items.Count, ordered.Count);
        _emptyStateCard.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        _controllersStack.Children.Clear();
        foreach (var (playerNum, primary, secondary) in items)
        {
            _controllersStack.Children.Add(BuildControllerCard(playerNum, primary, secondary));
        }
    }

    private static string ControllerDisplayHelper(int players, int devices)
    {
        var p = players == 1 ? L.T("count_player_one") : L.F("count_player_many", players);
        return devices != players ? $"{p} {L.F("count_devices", devices)}" : p;
    }

    private static string FormatDeviceBattery(IControllerDevice c, BatteryLevel lvl)
    {
        var label = L.BatteryLabel(lvl.ToString());
        var pct = c.BatteryPercent >= 0 ? $"{label} ({c.BatteryPercent}%)" : label;
        return c.Charging ? $"{pct} ({L.T("label_charging")})" : pct;
    }

    private FrameworkElement BuildControllerCard(int playerNum, IControllerDevice controller, IControllerDevice? secondary)
    {
        var isPair = secondary != null;
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var bmp = LoadControllerIcon(controller, secondary);
        if (bmp != null)
        {
            headerGrid.Children.Add(new System.Windows.Controls.Image
            {
                Source = bmp,
                Width = isPair ? 48 : 40,
                Height = 40,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(titleStack, 1);
        var titleName = isPair
            ? (controller.Type is Joycon.ControllerType.Joycon2Left or Joycon.ControllerType.Joycon2Right ? L.T("pair_jc2_title") : L.T("pair_jc_title"))
            : controller.GetControllerName();
        titleStack.Children.Add(new WpfTextBlock
        {
            Text = $"P{playerNum} · {titleName}",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold
        });
        var lvl1 = _batteryLevels.TryGetValue(controller.PadId, out var l1) ? l1 : controller.Battery;
        var subtitleParts = new List<string> { controller.IsUSB ? "USB" : "BLE" };
        if (isPair && secondary != null)
        {
            var lvl2 = _batteryLevels.TryGetValue(secondary.PadId, out var l2) ? l2 : secondary.Battery;
            subtitleParts.Add($"L: {FormatDeviceBattery(controller, lvl1)} · R: {FormatDeviceBattery(secondary, lvl2)}");
        }
        else
        {
            subtitleParts.Add(FormatDeviceBattery(controller, lvl1));
            subtitleParts.Add(controller.SerialOrMac);
        }
        if (controller.IsHeadsetConnected || (secondary?.IsHeadsetConnected ?? false))
        {
            subtitleParts.Add(L.T("label_headset"));
        }
        var subtitle = string.Join(" · ", subtitleParts);
        titleStack.Children.Add(new WpfTextBlock
        {
            Text = subtitle,
            FontSize = 11.5,
            Opacity = 0.72
        });
        headerGrid.Children.Add(titleStack);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(actions, 2);
        var locateBtn = new Wpf.Ui.Controls.Button { Content = L.T("btn_locate"), Margin = new Thickness(0, 0, 6, 0) };
        locateBtn.Click += async (_, _) =>
        {
            controller.SetRumble(160f, 320f, 1f, 1f);
            secondary?.SetRumble(160f, 320f, 1f, 1f);
            await Task.Delay(300);
            controller.SetRumble(160f, 320f, 0f, 0f);
            secondary?.SetRumble(160f, 320f, 0f, 0f);
        };
        actions.Children.Add(locateBtn);

        if (controller.IsJoycon)
        {
            var joinBtn = new Wpf.Ui.Controls.Button
            {
                Content = isPair || controller.IsJoined ? L.T("btn_split") : L.T("btn_join"),
                Margin = new Thickness(0, 0, 6, 0)
            };
            joinBtn.Click += (_, _) => Program.Mgr?.JoinOrSplitJoycon(controller);
            actions.Children.Add(joinBtn);
        }

        if (_formConfig.AllowCalibration)
        {
            var calBtn = new Wpf.Ui.Controls.Button { Content = L.T("btn_calibrate") };
            calBtn.Click += (_, _) =>
            {
                SelectTab("logs");
                _calibration.Start(controller);
            };
            actions.Children.Add(calBtn);
        }
        headerGrid.Children.Add(actions);

        var detailsStack = new StackPanel();

        var modePanel = new Grid { Margin = new Thickness(4, 6, 4, 2) };
        modePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        modePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        modePanel.Children.Add(new WpfTextBlock
        {
            Text = isPair ? L.T("label_pair_mode") : L.T("label_output_mode"),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.8
        });

        var modeCombo = new ComboBox { Width = 240 };
        var selIdx = 0;
        for (var i = 0; i < PerControllerModes.Length; i++)
        {
            modeCombo.Items.Add(new ComboBoxItem { Content = L.T(PerControllerModes[i].Key), Tag = PerControllerModes[i].Mode });
            if (PerControllerModes[i].Mode == controller.OutputModeOverride) selIdx = i;
        }
        modeCombo.SelectedIndex = selIdx;
        modeCombo.SelectionChanged += async (_, _) =>
        {
            if (modeCombo.SelectedItem is not ComboBoxItem item) return;
            var modeOverride = item.Tag as ControllerOutputMode?;
            try
            {
                await Task.Run(() => controller.SetOutputModeOverride(modeOverride));
                AppendLog($"[P{playerNum}] Output mode set to {modeOverride?.ToDisplayName() ?? "Default (global)"}.");
                await CheckDriverReadinessAsync();
            }
            catch (Exception ex)
            {
                _logger?.Log($"[P{playerNum}] Failed to switch output mode.", ex);
            }
        };
        Grid.SetColumn(modeCombo, 1);
        modePanel.Children.Add(modeCombo);
        detailsStack.Children.Add(modePanel);

        var gyroPanel = new Grid { Margin = new Thickness(4, 6, 4, 2) };
        gyroPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        gyroPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        gyroPanel.Children.Add(new WpfTextBlock
        {
            Text = L.T("label_gyro_override"),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.8
        });
        var gyroCombo = new ComboBox { Width = 240 };
        (string Key, string Tag)[] gyroItems =
        [
            ("mode_default_global", "default"),
            ("gyro_none", "none"),
            ("gyro_mouse", "mouse"),
            ("gyro_joy_left", "joy_left"),
            ("gyro_joy_right", "joy_right")
        ];
        var gyroSel = 0;
        var curGyro = string.IsNullOrWhiteSpace(controller.GyroModeOverride) ? "default" : controller.GyroModeOverride;
        for (var i = 0; i < gyroItems.Length; i++)
        {
            gyroCombo.Items.Add(new ComboBoxItem { Content = L.T(gyroItems[i].Key), Tag = gyroItems[i].Tag });
            if (string.Equals(gyroItems[i].Tag, curGyro, StringComparison.OrdinalIgnoreCase)) gyroSel = i;
        }
        gyroCombo.SelectedIndex = gyroSel;
        gyroCombo.SelectionChanged += (_, _) =>
        {
            if (gyroCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
            controller.SetGyroModeOverride(tag);
            AppendLog($"[P{playerNum}] Gyro mode set to {tag}.");
        };
        Grid.SetColumn(gyroCombo, 1);
        gyroPanel.Children.Add(gyroCombo);
        detailsStack.Children.Add(gyroPanel);

        if (controller.Type is Joycon.ControllerType.Joycon2Left or Joycon.ControllerType.Joycon2Right)
        {
            var optPanel = new Grid { Margin = new Thickness(4, 6, 4, 2) };
            optPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            optPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            optPanel.Children.Add(new WpfTextBlock
            {
                Text = L.T("label_optical_mouse_override"),
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.8
            });
            var optCombo = new ComboBox { Width = 240 };
            optCombo.Items.Add(new ComboBoxItem { Content = L.T("mode_default_global"), Tag = (bool?)null });
            optCombo.Items.Add(new ComboBoxItem { Content = L.T("opt_enabled"), Tag = (bool?)true });
            optCombo.Items.Add(new ComboBoxItem { Content = L.T("opt_disabled"), Tag = (bool?)false });
            optCombo.SelectedIndex = controller.OpticalMouseOverride switch
            {
                true => 1,
                false => 2,
                _ => 0
            };
            optCombo.SelectionChanged += (_, _) =>
            {
                if (optCombo.SelectedItem is not ComboBoxItem item) return;
                var val = item.Tag as bool?;
                controller.SetOpticalMouseOverride(val);
                AppendLog($"[P{playerNum}] Optical desk mouse set to {(val.HasValue ? val.Value.ToString().ToLowerInvariant() : "default")}.");
            };
            Grid.SetColumn(optCombo, 1);
            optPanel.Children.Add(optCombo);
            detailsStack.Children.Add(optPanel);
        }

        var expandKey = controller.Path;
        var expander = new CardExpander
        {
            IsExpanded = _expandedPaths.Contains(expandKey),
            Margin = new Thickness(0, 0, 0, 10),
            Header = headerGrid,
            Content = detailsStack
        };
        expander.Expanded += (_, _) => _expandedPaths.Add(expandKey);
        expander.Collapsed += (_, _) => _expandedPaths.Remove(expandKey);
        return expander;
    }

    private void SyncGlobalOutputCombo()
    {
        _loadingConfig = true;
        try
        {
            var cfg = new ControllerConfig(_logger);
            cfg.Update();
            var modeTag = cfg.ResolveGlobalOutputMode().ToConfigString();
            for (var i = 0; i < GlobalOutputModes.Length; i++)
            {
                if (string.Equals(GlobalOutputModes[i].Tag, modeTag, StringComparison.OrdinalIgnoreCase))
                {
                    _globalOutputCombo.SelectedIndex = i;
                    return;
                }
            }
            _globalOutputCombo.SelectedIndex = 0;
        }
        finally
        {
            _loadingConfig = false;
        }
    }

    private async Task OnGlobalOutputChangedAsync()
    {
        if (_loadingConfig || _globalOutputCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag)
        {
            return;
        }
        await SaveAppSettingAsync("OutputMode", tag);
        await CheckDriverReadinessAsync();
    }

    private async Task SaveAppSettingAsync(string key, string value)
    {
        try
        {
            var configFile = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.None);
            var settings = configFile.AppSettings.Settings;
            if (settings[key] != null)
            {
                settings[key].Value = value.ToLowerInvariant();
            }

            if (key == "OutputMode" && ControllerOutputModeExtensions.TryParse(value, out var mode))
            {
                if (settings["ShowAsXInput"] != null) settings["ShowAsXInput"].Value = mode == ControllerOutputMode.Xbox360 ? "true" : "false";
                if (settings["ShowAsDS4"] != null) settings["ShowAsDS4"].Value = mode == ControllerOutputMode.DualShock4 ? "true" : "false";
            }

            configFile.Save(ConfigurationSaveMode.Modified);
            ConfigurationManager.RefreshSection(configFile.AppSettings.SectionInformation.Name);
            _formConfig.Update();
            await Task.Run(() => Program.ApplyConfig());
            AppendLog($"Applied setting: {key} = {value}");
        }
        catch (Exception ex)
        {
            _logger?.Log($"Error saving setting '{key}'.", ex);
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            HideToTray();
        }
    }

    private void HideToTray()
    {
        _notifyIcon.Visible = true;
        ShowInTaskbar = false;
        Hide();
    }

    private void ShowFromTray()
    {
        Show();
        ShowInTaskbar = true;
        WindowState = WindowState.Normal;
        Activate();
        _notifyIcon.Visible = false;
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            _logger?.Log("Resume session.");
            Program.SetSuspended(false);
        }
        else if (e.Mode == PowerModes.Suspend)
        {
            _logger?.Log("Suspend session.");
            Program.SetSuspended(true);
        }
    }

    private async void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;

        if (!_forceQuit)
        {
            var behavior = (_formConfig.CloseBehavior ?? "ask").Trim().ToLowerInvariant();
            if (behavior == "tray")
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            if (behavior == "ask")
            {
                e.Cancel = true;
                var choice = ShowClosePrompt(out var remember);
                if (choice == "tray")
                {
                    if (remember) await SaveAppSettingAsync("CloseBehavior", "tray");
                    HideToTray();
                    return;
                }
                if (choice != "quit")
                {
                    return;
                }
                if (remember) await SaveAppSettingAsync("CloseBehavior", "quit");
                _forceQuit = true;
            }
        }

        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        IsEnabled = false;

        _logger?.Log("Closing...");
        L.LanguageChanged -= OnLanguageChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        if (_logger != null) _logger.OnMessageLogged -= OnMessageLogged;
        _calibration.Cancel();
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();

        await Program.Stop();
        _allowClose = true;
        Close();
    }

    private string ShowClosePrompt(out bool remember)
    {
        var result = "cancel";
        var rememberBox = new CheckBox { Content = L.T("close_remember"), Margin = new Thickness(0, 10, 0, 14) };
        var dlg = new Window
        {
            Owner = this,
            Title = L.T("close_title"),
            Width = 400,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var cancelBtn = new WpfButton { Content = L.T("btn_cancel"), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
        var trayBtn = new WpfButton { Content = L.T("close_btn_tray"), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
        var quitBtn = new WpfButton { Content = L.T("close_btn_quit"), Padding = new Thickness(12, 6, 12, 6) };
        cancelBtn.Click += (_, _) => { result = "cancel"; dlg.Close(); };
        trayBtn.Click += (_, _) => { result = "tray"; dlg.Close(); };
        quitBtn.Click += (_, _) => { result = "quit"; dlg.Close(); };
        dlg.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Children =
            {
                new WpfTextBlock { Text = L.T("close_title"), FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) },
                new WpfTextBlock { Text = L.T("close_body"), TextWrapping = TextWrapping.Wrap },
                rememberBox,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancelBtn, trayBtn, quitBtn } }
            }
        };
        dlg.ShowDialog();
        remember = rememberBox.IsChecked == true;
        return result;
    }

    private void OnMessageLogged(string message, LogLevel level, Exception? e)
    {
        if (level == LogLevel.Debug) return;
        AppendLog(e == null ? message : $"{message} {e.Message}", level.ToString());
    }

    private void AppendLog(string line, string level = "Info")
    {
        _ = Dispatcher.BeginInvoke(() =>
        {
            var formatted = $"{DateTime.Now:HH:mm:ss} [{level}] {line}";
            _logBuffer.AppendLine(formatted);
            if (_logBuffer.Length > 24000) _logBuffer.Remove(0, 8000);
            _logEntries.Add((level, formatted));
            if (_logEntries.Count > 500) _logEntries.RemoveAt(0);
            if (MatchesLogFilter(level, formatted))
            {
                _logsStack.Children.Add(MakeLogLineElement(level, formatted));
                if (_logsStack.Children.Count > 400) _logsStack.Children.RemoveAt(0);
                _logScroller.ScrollToEnd();
            }
        });
    }

    private void RebuildLogsView()
    {
        _logsStack.Children.Clear();
        foreach (var (level, text) in _logEntries)
        {
            if (MatchesLogFilter(level, text))
            {
                _logsStack.Children.Add(MakeLogLineElement(level, text));
            }
        }
        _logScroller.ScrollToEnd();
    }

    private bool MatchesLogFilter(string level, string text)
    {
        var filterTag = (_logLevelCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        if (filterTag == "info" && !string.Equals(level, "Info", StringComparison.OrdinalIgnoreCase)) return false;
        if (filterTag == "warn" &&
            !string.Equals(level, "Warning", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(level, "Error", StringComparison.OrdinalIgnoreCase)) return false;
        var q = (_logSearchBox.Text ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(q) && !text.Contains(q, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private static WpfTextBlock MakeLogLineElement(string level, string text)
    {
        Brush? brush = level.ToLowerInvariant() switch
        {
            "warning" or "warn" => new SolidColorBrush(Color.FromRgb(245, 158, 11)),
            "error" or "fail" => new SolidColorBrush(Color.FromRgb(239, 68, 68)),
            _ => null
        };
        var tb = new WpfTextBlock
        {
            Text = text,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 1, 0, 1)
        };
        if (brush != null) tb.Foreground = brush;
        return tb;
    }

    private BitmapSource? LoadControllerIcon(IControllerDevice l, IControllerDevice? r)
    {
        try
        {
            var width = r != null ? 56 : 48;
            const int height = 48;
            var rgba = r != null
                ? ControllerIconRenderer.RenderJoinedPairRgba(
                    l.Type.ToString(), l.BodyColorHex, l.ButtonColorHex, l.AccentColorHex, l.Charging,
                    r.Type.ToString(), r.BodyColorHex, r.ButtonColorHex, r.AccentColorHex, r.Charging,
                    width, height)
                : ControllerIconRenderer.RenderSingleRgba(
                    l.Type.ToString(), l.BodyColorHex, l.ButtonColorHex, l.AccentColorHex, l.Charging,
                    width, height);
            var bgra = ControllerIconRenderer.ConvertRgbaToBgra(rgba);
            var bs = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, width * 4);
            bs.Freeze();
            return bs;
        }
        catch
        {
            return null;
        }
    }

    private static CardControl MakeCardRow(string title, string subtitle, FrameworkElement trailing)
    {
        var header = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(new WpfTextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeights.Medium });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            header.Children.Add(new WpfTextBlock { Text = subtitle, FontSize = 11.5, Opacity = 0.72, TextWrapping = TextWrapping.Wrap });
        }
        return new CardControl
        {
            Header = header,
            Content = trailing,
            Margin = new Thickness(0, 0, 0, 8)
        };
    }

    private static string GetSettingHint(string key) => key switch
    {
        "OutputMode" => L.T("section_output_desc"),
        "GyroToJoyOrMouse" => L.T("set_gyro_mode"),
        "GyroTarget" => L.T("set_gyro_target_sub"),
        "EnableJoycon2OpticalMouse" => L.T("set_optical_mouse_sub"),
        "CloseBehavior" => L.T("set_close_behavior_sub"),
        "Language" => L.T("set_language_sub"),
        "Pro2AudioMirror" => L.T("set_pro2_mirror_sub"),
        "EnablePro2UsbMic" => L.T("set_pro2_mic_sub"),
        "AutoSwitchPro2UsbMic" => L.T("set_auto_mic_sub"),
        "MotionServer" => L.T("set_motion_sub"),
        "AutoDiscoverSwitch2Ble" => L.T("set_ble_auto_discover_sub"),
        "UseHIDHide" => "Hide physical Switch controllers via HidHide",
        "EnableRumble" => L.T("set_rumble_sub"),
        "SwapAB" => L.T("set_swap_ab_sub"),
        "SwapXY" => L.T("set_swap_xy_sub"),
        _ => string.Empty
    };

    private static void LaunchBundledInstaller(string relativePath)
    {
        var fullPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, relativePath);
        if (File.Exists(fullPath))
        {
            Process.Start(new ProcessStartInfo { FileName = fullPath, UseShellExecute = true });
        }
    }

    private static void OpenUrl(string url)
        => Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });

    private static void SetRunOnBoot(bool enable)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
        if (key == null) return;
        var name = WinForms.Application.ProductName ?? "BetterJoy";
        if (enable)
            key.SetValue(name, WinForms.Application.ExecutablePath);
        else
            key.DeleteValue(name, throwOnMissingValue: false);
    }

    private static bool IsRunOnBootSet()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false);
        var name = WinForms.Application.ProductName ?? "BetterJoy";
        return key?.GetValue(name) is string path &&
               path.Equals(WinForms.Application.ExecutablePath, StringComparison.OrdinalIgnoreCase);
    }

    // IControllerUiHost implementation
    public short[]? ActiveCalibrationMotionData(string serNum) => _calibration.ActiveCalibrationMotionData(serNum);
    public ushort[]? ActiveCaliSticksData(string serNum) => _calibration.ActiveCaliSticksData(serNum);

    public void AddController(IControllerDevice controller)
    {
        _ = Dispatcher.BeginInvoke(() =>
        {
            _controllers[controller.PadId] = controller;
            RebuildControllerCards();
        });
    }

    public void RemoveController(IControllerDevice controller)
    {
        _ = Dispatcher.BeginInvoke(() =>
        {
            _controllers.Remove(controller.PadId);
            _batteryLevels.Remove(controller.PadId);
            RebuildControllerCards();
        });
    }

    public void JoinJoycon(IControllerDevice controller, IControllerDevice other)
        => _ = Dispatcher.BeginInvoke(RebuildControllerCards);

    public void SplitJoycon(IControllerDevice controller, IControllerDevice other)
        => _ = Dispatcher.BeginInvoke(RebuildControllerCards);

    public void SetBatteryColor(IControllerDevice controller, BatteryLevel batteryLevel)
    {
        _ = Dispatcher.BeginInvoke(() =>
        {
            _batteryLevels[controller.PadId] = batteryLevel;
            RebuildControllerCards();
        });
    }

    public void SetCharging(IControllerDevice controller, bool charging)
        => _ = Dispatcher.BeginInvoke(RebuildControllerCards);

    public void SetHeadsetConnected(IControllerDevice controller, bool connected)
        => _ = Dispatcher.BeginInvoke(RebuildControllerCards);

    public void Tooltip(string msg)
    {
        _ = Dispatcher.BeginInvoke(() =>
        {
            _notifyIcon.Visible = true;
            _notifyIcon.BalloonTipText = msg;
            _notifyIcon.ShowBalloonTip(0);
        });
    }
}

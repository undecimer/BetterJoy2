using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using BetterJoy.Controller.Mapping;
using BetterJoy.Linux;

namespace BetterJoy.App.Kde;

/// <summary>
/// KDE Plasma / Kirigami 6 inspired frontend styled live from <c>~/.config/kdeglobals</c>.
/// Follows the Plasma System Settings split-sidebar layout while sharing <see cref="BackendSession"/>.
/// </summary>
internal sealed class KdeMainWindow : Window, IBetterJoyDesktopWindow
{
    private static readonly (string Label, string Tag)[] GlobalOutputModes =
    [
        ("Xbox 360 (Default)", "xbox360"),
        ("Switch Pro (Native)", "switchpro"),
        ("DualSense (PS5)", "dualsense"),
        ("DualShock 4 (PS4)", "ds4"),
        ("None (DSU Only)", "none")
    ];

    private static readonly (string Label, string Tag)[] PerControllerModes =
    [
        ("Default (Global)", "default"),
        ("Xbox 360", "xbox360"),
        ("Switch Pro (Native)", "switchpro"),
        ("DualSense (PS5)", "dualsense"),
        ("DualShock 4 (PS4)", "ds4"),
        ("None (DSU Only)", "none")
    ];

    private static readonly (string Label, string Value)[] GyroModes =
    [
        ("None", "none"),
        ("Mouse", "mouse"),
        ("Left Stick", "joy_left"),
        ("Right Stick", "joy_right")
    ];

    private readonly KdeThemePalette _palette;
    private readonly BackendSession _session = new();
    private readonly DispatcherTimer _refreshTimer;
    private readonly Dictionary<string, Bitmap> _iconCache = [];
    private readonly Dictionary<string, CheckBox> _settingChecks = new(StringComparer.OrdinalIgnoreCase);

    // Chrome & navigation
    private readonly TextBlock _versionText;
    private readonly TextBlock _modeBadgeText;
    private readonly TextBlock _dsuStatusText;
    private readonly TextBlock _btStatusText;
    private readonly TextBlock _pageTitleText;
    private readonly ComboBox _globalOutputCombo;
    private readonly Button _pairButton;
    private readonly Border _rulesBanner;
    private readonly TextBlock _rulesBannerText;
    private readonly Button _updateRulesButton;

    // Pages
    private readonly Control _controllersPage;
    private readonly Control _settingsPage;
    private readonly Control _logsPage;
    private readonly List<(string Id, Border Indicator, Border ButtonBg)> _navItems = [];

    // Controllers page widgets
    private readonly TextBlock _controllerCountText;
    private readonly Border _emptyStateCard;
    private readonly StackPanel _controllersStack;

    // Settings page widgets
    private readonly ComboBox _gyroCombo;

    // Logs page widgets
    private readonly TextBox _logTextBox;
    private readonly ScrollViewer _logScroller;

    private bool _loadingConfig;
    private bool _buildingCards;
    private volatile string _lastCardsSignature = string.Empty;
    private bool _shuttingDown;

    public KdeMainWindow()
    {
        _palette = KdeThemePalette.LoadFromFile();

        Title = "BetterJoy2";
        Width = 960;
        Height = 660;
        MinWidth = 740;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brush(_palette.WindowBg);
        Foreground = Brush(_palette.WindowFg);
        FontFamily = new FontFamily(_palette.FontFamily);
        RequestedThemeVariant = _palette.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;

        try
        {
            using var iconStream = AssetLoader.Open(new Uri("avares://betterjoy-gui/Assets/Icons/betterjoy.png"));
            Icon = new WindowIcon(iconStream);
        }
        catch
        {
            // Icon resource optional.
        }

        // Root split layout: 224px Kirigami Global Drawer | content pane
        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("224,*") };

        // Sidebar
        var sidebar = new Border
        {
            Background = Brush(_palette.HeaderBg),
            BorderBrush = Brush(_palette.BorderColor),
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(12, 16)
        };
        var sidebarLayout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };

        var brandStack = new StackPanel { Spacing = 4, Margin = new Thickness(6, 0, 6, 18) };
        brandStack.Children.Add(new TextBlock
        {
            Text = "BetterJoy2",
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush(_palette.WindowFg)
        });
        var badgesRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        _versionText = new TextBlock { Text = BetterJoyLinuxEngine.VersionString, FontSize = 11, Foreground = Brush(_palette.MutedFg) };
        _modeBadgeText = new TextBlock { Text = "Starting...", FontSize = 11, Foreground = Brush(_palette.AccentColor) };
        badgesRow.Children.Add(MakePill(_versionText, _palette.ButtonBg, _palette.BorderColor));
        badgesRow.Children.Add(MakePill(_modeBadgeText, ColorFromHex(_palette.AccentColor.ToHexWithAlpha(0x28)), ColorFromHex(_palette.AccentColor.ToHexWithAlpha(0x66))));
        brandStack.Children.Add(badgesRow);
        sidebarLayout.Children.Add(brandStack);

        var navStack = new StackPanel { Spacing = 4 };
        Grid.SetRow(navStack, 1);
        navStack.Children.Add(CreateNavItem("controllers", "Controllers"));
        navStack.Children.Add(CreateNavItem("settings", "Settings"));
        navStack.Children.Add(CreateNavItem("logs", "Activity Log"));
        sidebarLayout.Children.Add(navStack);

        var statusFooter = new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(6, 12, 6, 2)
        };
        Grid.SetRow(statusFooter, 2);
        statusFooter.Children.Add(new Border
        {
            Height = 1,
            Background = Brush(_palette.BorderColor),
            Margin = new Thickness(0, 0, 0, 8)
        });
        _dsuStatusText = new TextBlock { Text = "DSU: 127.0.0.1:26760", FontSize = 11, Foreground = Brush(_palette.MutedFg), TextTrimming = TextTrimming.CharacterEllipsis };
        _btStatusText = new TextBlock { Text = "Bluetooth: checking...", FontSize = 11, Foreground = Brush(_palette.MutedFg), TextTrimming = TextTrimming.CharacterEllipsis };
        statusFooter.Children.Add(_dsuStatusText);
        statusFooter.Children.Add(_btStatusText);
        sidebarLayout.Children.Add(statusFooter);

        sidebar.Child = sidebarLayout;
        root.Children.Add(sidebar);

        // Right Content Pane
        var rightGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        Grid.SetColumn(rightGrid, 1);

        // Kirigami-style Page Header Bar
        var headerBar = new Border
        {
            Background = Brush(_palette.HeaderBg),
            BorderBrush = Brush(_palette.BorderColor),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(20, 12)
        };
        var headerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _pageTitleText = new TextBlock
        {
            Text = "Controllers",
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush(_palette.WindowFg),
            VerticalAlignment = VerticalAlignment.Center
        };
        headerRow.Children.Add(_pageTitleText);

        var headerActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(headerActions, 1);
        headerActions.Children.Add(new TextBlock
        {
            Text = "Output:",
            FontSize = 12,
            Foreground = Brush(_palette.MutedFg),
            VerticalAlignment = VerticalAlignment.Center
        });

        _globalOutputCombo = new ComboBox { Width = 185, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (label, tag) in GlobalOutputModes)
        {
            _globalOutputCombo.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
        }
        _globalOutputCombo.SelectedIndex = 0;
        _globalOutputCombo.SelectionChanged += async (_, _) =>
        {
            if (_loadingConfig || _globalOutputCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string mode)
            {
                return;
            }
            await _session.SetConfigAsync("OutputMode", mode);
            _lastCardsSignature = string.Empty;
            await _session.RefreshStatusAsync();
        };
        headerActions.Children.Add(_globalOutputCombo);

        _pairButton = new Button
        {
            Content = "Pair Switch 2 (BLE)",
            Background = Brush(_palette.AccentColor),
            Foreground = new SolidColorBrush(Colors.White),
            FontWeight = FontWeight.SemiBold,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(12, 6),
            BorderThickness = new Thickness(0)
        };
        _pairButton.Click += async (_, _) => await TriggerPairAsync();
        headerActions.Children.Add(_pairButton);

        var doctorBtn = CreateBreezeButton("Doctor");
        doctorBtn.Click += (_, _) =>
        {
            SelectPage("logs");
            _session.RunDoctor();
        };
        headerActions.Children.Add(doctorBtn);

        headerRow.Children.Add(headerActions);
        headerBar.Child = headerRow;
        rightGrid.Children.Add(headerBar);

        // Kirigami.InlineMessage style amber rules banner
        _rulesBanner = new Border
        {
            IsVisible = false,
            Margin = new Thickness(20, 14, 20, 0),
            Padding = new Thickness(14, 10),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.Parse(_palette.IsDark ? "#332814" : "#FEF3C7")),
            BorderBrush = new SolidColorBrush(Color.Parse("#D97706")),
            BorderThickness = new Thickness(1)
        };
        Grid.SetRow(_rulesBanner, 1);
        var bannerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var bannerStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        bannerStack.Children.Add(new TextBlock
        {
            Text = "System Rules Update Available",
            FontWeight = FontWeight.SemiBold,
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.Parse(_palette.IsDark ? "#FCD34D" : "#92400E"))
        });
        _rulesBannerText = new TextBlock
        {
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.Parse(_palette.IsDark ? "#FDE68A" : "#78350F"))
        };
        bannerStack.Children.Add(_rulesBannerText);
        bannerGrid.Children.Add(bannerStack);

        _updateRulesButton = new Button
        {
            Content = "Update System Rules",
            Background = new SolidColorBrush(Color.Parse("#D97706")),
            Foreground = new SolidColorBrush(Colors.White),
            FontWeight = FontWeight.SemiBold,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(12, 6),
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_updateRulesButton, 1);
        _updateRulesButton.Click += async (_, _) => await TriggerUpdateRulesAsync();
        bannerGrid.Children.Add(_updateRulesButton);
        _rulesBanner.Child = bannerGrid;
        rightGrid.Children.Add(_rulesBanner);

        // Page host
        var pageHost = new Grid { Margin = new Thickness(20, 16, 20, 18) };
        Grid.SetRow(pageHost, 2);

        _controllersPage = BuildControllersPage(out _controllerCountText, out _emptyStateCard, out _controllersStack);
        _settingsPage = BuildSettingsPage(out _gyroCombo);
        _logsPage = BuildLogsPage(out _logTextBox, out _logScroller);

        pageHost.Children.Add(_controllersPage);
        pageHost.Children.Add(_settingsPage);
        pageHost.Children.Add(_logsPage);
        rightGrid.Children.Add(pageHost);

        root.Children.Add(rightGrid);
        Content = root;

        SelectPage("controllers");

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        _refreshTimer.Tick += async (_, _) => await _session.RefreshStatusAsync();

        _session.StatusChanged += status => Dispatcher.UIThread.Post(() => RenderStatus(status));
        _session.LogLineAppended += line => Dispatcher.UIThread.Post(() => AppendLog(line));

        Opened += async (_, _) => await InitializeBackendAsync();
        Closed += (_, _) => ShutdownEngineSync();
    }

    private Control CreateNavItem(string id, string label)
    {
        var indicator = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(2),
            Background = Brush(_palette.AccentColor),
            Opacity = 0,
            Margin = new Thickness(0, 6, 8, 6)
        };

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        row.Children.Add(indicator);
        var text = new TextBlock
        {
            Text = label,
            FontSize = 13,
            Foreground = Brush(_palette.WindowFg),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(text, 1);
        row.Children.Add(text);

        var bg = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Colors.Transparent),
            Padding = new Thickness(6, 7),
            Child = row
        };

        var btn = new Button
        {
            Content = bg,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        btn.Click += (_, _) => SelectPage(id);

        _navItems.Add((id, indicator, bg));
        return btn;
    }

    private void SelectPage(string id)
    {
        _controllersPage.IsVisible = id == "controllers";
        _settingsPage.IsVisible = id == "settings";
        _logsPage.IsVisible = id == "logs";

        _pageTitleText.Text = id switch
        {
            "settings" => "Settings",
            "logs" => "Activity Log",
            _ => "Controllers"
        };

        foreach (var item in _navItems)
        {
            var active = item.Id == id;
            item.Indicator.Opacity = active ? 1 : 0;
            item.ButtonBg.Background = active
                ? new SolidColorBrush(ColorFromHex(_palette.AccentColor.ToHexWithAlpha(0x2E)))
                : new SolidColorBrush(Colors.Transparent);
        }
    }

    private Control BuildControllersPage(out TextBlock countText, out Border emptyCard, out StackPanel stack)
    {
        var scroller = new ScrollViewer();
        var outer = new StackPanel { Spacing = 12 };

        var topRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        topRow.Children.Add(new TextBlock
        {
            Text = "Connected Controllers",
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush(_palette.WindowFg)
        });
        countText = new TextBlock
        {
            Text = "0 connected",
            FontSize = 12,
            Foreground = Brush(_palette.MutedFg),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(countText, 1);
        topRow.Children.Add(countText);
        outer.Children.Add(topRow);

        emptyCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(28),
            Background = Brush(_palette.CardBg),
            BorderBrush = Brush(_palette.BorderColor),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = "No Switch Controllers Connected",
                        FontSize = 15,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = Brush(_palette.WindowFg),
                        HorizontalAlignment = HorizontalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = "Plug in a Pro Controller 1/2, Joy-Con 1/2, or NSO GameCube over USB-C,",
                        FontSize = 12.5,
                        Foreground = Brush(_palette.MutedFg),
                        HorizontalAlignment = HorizontalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = "or click Pair Switch 2 (BLE) while holding SYNC.",
                        FontSize = 12.5,
                        Foreground = Brush(_palette.MutedFg),
                        HorizontalAlignment = HorizontalAlignment.Center
                    }
                }
            }
        };
        outer.Children.Add(emptyCard);

        stack = new StackPanel { Spacing = 10 };
        outer.Children.Add(stack);

        scroller.Content = outer;
        return scroller;
    }

    private Control BuildSettingsPage(out ComboBox gyroCombo)
    {
        var scroller = new ScrollViewer();
        var outer = new StackPanel { Spacing = 14 };

        outer.Children.Add(CreateFormSection("Virtual Controller & Haptics",
            CreateCheckRow("UseHidHide", "Hide physical device (EVIOCGRAB)", "Prevents games from seeing double inputs from the raw Switch node"),
            CreateCheckRow("MotionServer", "DSU motion server (:26760)", "Streams gyro and accelerometer data via Cemuhook UDP"),
            CreateCheckRow("EnableRumble", "Enable rumble / force feedback", "Forwards game vibration to physical controllers")));

        outer.Children.Add(CreateFormSection("Button Layout",
            CreateCheckRow("SwapAB", "Swap A / B (Xbox layout)", "Maps Nintendo right/bottom face buttons to Xbox positions"),
            CreateCheckRow("SwapXY", "Swap X / Y (Xbox layout)", "Maps Nintendo top/left face buttons to Xbox positions")));

        outer.Children.Add(CreateFormSection("Switch 2 Pro Controller Audio",
            CreateCheckRow("EnablePro2Audio", "3.5mm headset output (PipeWire / BLE)", "Routes audio to the Pro Controller 2 headphone jack"),
            CreateCheckRow("EnablePro2UsbMic", "USB-C TRRS mic management", "Exposes the headset microphone over USB-C"),
            CreateCheckRow("AutoSwitchPro2UsbMic", "Auto-switch default mic on plug", "Selects the Pro Controller 2 headset mic automatically")));

        gyroCombo = new ComboBox { Width = 170 };
        foreach (var (label, val) in GyroModes)
        {
            gyroCombo.Items.Add(new ComboBoxItem { Content = label, Tag = val });
        }
        gyroCombo.SelectedIndex = 0;
        var gyroRef = gyroCombo;
        gyroCombo.SelectionChanged += async (_, _) =>
        {
            if (_loadingConfig || gyroRef.SelectedItem is not ComboBoxItem item || item.Tag is not string val) return;
            await _session.SetConfigAsync("GyroToJoyOrMouse", val);
        };
        outer.Children.Add(CreateFormSection("Gyro Mapping",
            CreateLabeledRow("Gyro to Mouse / Stick", "Maps controller motion to pointer or analog stick", gyroCombo)));

        var updateBtn = CreateBreezeButton("Update Rules");
        updateBtn.Click += async (_, _) => await TriggerUpdateRulesAsync();
        var docBtn = CreateBreezeButton("Run Doctor");
        docBtn.Click += (_, _) =>
        {
            SelectPage("logs");
            _session.RunDoctor();
        };
        outer.Children.Add(CreateFormSection("System Diagnostics",
            CreateLabeledRow("System Rules (udev)", "Permissions for /dev/uinput and /dev/uhid virtual devices", updateBtn),
            CreateLabeledRow("Linux Doctor", "Check udev rules, native libraries, and Bluetooth", docBtn)));

        scroller.Content = outer;
        return scroller;
    }

    private Control CreateFormSection(string title, params Control[] rows)
    {
        var section = new StackPanel { Spacing = 6 };
        section.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush(_palette.MutedFg),
            Margin = new Thickness(4, 2, 0, 0)
        });

        var cardStack = new StackPanel();
        for (var i = 0; i < rows.Length; i++)
        {
            if (i > 0)
            {
                cardStack.Children.Add(new Border
                {
                    Height = 1,
                    Background = Brush(_palette.BorderColor),
                    Margin = new Thickness(14, 0)
                });
            }
            cardStack.Children.Add(rows[i]);
        }

        section.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = Brush(_palette.CardBg),
            BorderBrush = Brush(_palette.BorderColor),
            BorderThickness = new Thickness(1),
            Child = cardStack
        });
        return section;
    }

    private Control CreateCheckRow(string configKey, string title, string subtitle)
    {
        var cb = new CheckBox { VerticalAlignment = VerticalAlignment.Center };
        cb.Click += async (_, _) =>
        {
            if (_loadingConfig) return;
            await _session.SetConfigAsync(configKey, cb.IsChecked == true ? "true" : "false");
        };
        _settingChecks[configKey] = cb;
        return CreateLabeledRow(title, subtitle, cb);
    }

    private Control CreateLabeledRow(string title, string subtitle, Control trailing)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(14, 10)
        };
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontSize = 13, Foreground = Brush(_palette.WindowFg) });
        text.Children.Add(new TextBlock { Text = subtitle, FontSize = 11.5, Foreground = Brush(_palette.MutedFg), TextWrapping = TextWrapping.Wrap });
        grid.Children.Add(text);
        Grid.SetColumn(trailing, 1);
        trailing.Margin = new Thickness(14, 0, 0, 0);
        grid.Children.Add(trailing);
        return grid;
    }

    private Control BuildLogsPage(out TextBox logBox, out ScrollViewer scroller)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 0, 0, 10) };
        bar.Children.Add(new TextBlock
        {
            Text = "Runtime & Diagnostics Log",
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush(_palette.WindowFg),
            VerticalAlignment = VerticalAlignment.Center
        });
        var doctorBtn = CreateBreezeButton("Run Doctor");
        doctorBtn.Margin = new Thickness(0, 0, 8, 0);
        doctorBtn.Click += (_, _) => _session.RunDoctor();
        Grid.SetColumn(doctorBtn, 1);
        bar.Children.Add(doctorBtn);

        var copyBtn = CreateBreezeButton("Copy Logs");
        copyBtn.Click += async (_, _) =>
        {
            if (Clipboard != null)
            {
                await Clipboard.SetTextAsync(_session.LogsText);
            }
        };
        Grid.SetColumn(copyBtn, 2);
        bar.Children.Add(copyBtn);
        grid.Children.Add(bar);

        logBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("monospace"),
            FontSize = 11.5,
            Background = Brush(_palette.ViewBg),
            Foreground = Brush(_palette.WindowFg),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10)
        };
        scroller = new ScrollViewer { Content = logBox };
        var frame = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = Brush(_palette.ViewBg),
            BorderBrush = Brush(_palette.BorderColor),
            BorderThickness = new Thickness(1),
            Child = scroller
        };
        Grid.SetRow(frame, 1);
        grid.Children.Add(frame);
        return grid;
    }

    private async Task InitializeBackendAsync()
    {
        await _session.InitializeAsync();
        Dispatcher.UIThread.Post(() =>
        {
            _modeBadgeText.Text = _session.ModeLabel;
            var logs = _session.LogsText;
            if (!string.IsNullOrEmpty(logs))
            {
                _logTextBox.Text = logs;
                _logScroller.ScrollToEnd();
            }
            if (_session.LastStatus != null)
            {
                RenderStatus(_session.LastStatus);
            }
        });
        await LoadConfigIntoUiAsync();
        _refreshTimer.Start();
    }

    private async Task LoadConfigIntoUiAsync()
    {
        IReadOnlyDictionary<string, string>? cfg;
        try
        {
            cfg = await _session.GetConfigAsync();
        }
        catch
        {
            return;
        }
        if (cfg == null) return;

        Dispatcher.UIThread.Post(() =>
        {
            _loadingConfig = true;
            try
            {
                bool IsTrue(string key) => cfg.TryGetValue(key, out var v) && string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);

                var outputMode = cfg.TryGetValue("OutputMode", out var om) && ControllerOutputModeExtensions.TryParse(om, out var parsedMode)
                    ? parsedMode
                    : (IsTrue("ShowAsDS4") && !IsTrue("ShowAsXInput")
                        ? ControllerOutputMode.DualShock4
                        : (!IsTrue("ShowAsXInput") && !IsTrue("ShowAsDS4")
                            ? ControllerOutputMode.None
                            : ControllerOutputMode.Xbox360));
                SelectComboByTag(_globalOutputCombo, outputMode.ToConfigString());

                foreach (var (key, cb) in _settingChecks)
                {
                    cb.IsChecked = IsTrue(key);
                }

                var gyro = cfg.TryGetValue("GyroToJoyOrMouse", out var gv) ? gv : "none";
                SelectComboByTag(_gyroCombo, gyro);
            }
            finally
            {
                _loadingConfig = false;
            }
        });
    }

    private void RenderStatus(EngineStatusSnapshot status)
    {
        if (_shuttingDown) return;

        _versionText.Text = status.Version;
        _modeBadgeText.Text = _session.ModeLabel;
        _dsuStatusText.Text = status.MotionServerRunning ? $"DSU: {status.MotionServerEndpoint}" : "DSU: OFF";
        _btStatusText.Text = status.BluetoothAdapterAvailable ? $"BT: {status.BluetoothAdapterMac}" : "BT: none (USB-C active)";

        _rulesBanner.IsVisible = !status.SystemRulesUpToDate;
        _rulesBannerText.Text = status.SystemRulesSummary ?? string.Empty;

        var count = status.Controllers.Count;
        _controllerCountText.Text = count == 1 ? "1 connected" : $"{count} connected";
        _emptyStateCard.IsVisible = count == 0;

        var sig = string.Join("|", status.Controllers.Select(c =>
            $"{c.Path}:{c.PadId}:{c.Name}:{c.Transport}:{c.Battery}:{c.Charging}:{c.IsJoined}:{c.HeadsetConnected}:{c.EffectiveOutputMode}:{c.OutputModeOverride ?? ""}"));
        if (sig == _lastCardsSignature) return;
        _lastCardsSignature = sig;

        _buildingCards = true;
        try
        {
            _controllersStack.Children.Clear();
            foreach (var c in status.Controllers)
            {
                _controllersStack.Children.Add(BuildControllerCard(c));
            }
        }
        finally
        {
            _buildingCards = false;
        }
    }

    private Control BuildControllerCard(ControllerSnapshot c)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14),
            Background = Brush(_palette.CardBg),
            BorderBrush = Brush(c.IsJoined ? _palette.AccentColor : _palette.BorderColor),
            BorderThickness = new Thickness(1)
        };

        var root = new StackPanel { Spacing = 10 };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

        var icon = LoadControllerIcon(c);
        if (icon != null)
        {
            top.Children.Add(new Image
            {
                Source = icon,
                Width = 42,
                Height = 42,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var meta = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(meta, 1);
        meta.Children.Add(new TextBlock
        {
            Text = $"P{c.PadId + 1} · {c.Name}",
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush(_palette.WindowFg)
        });
        var extras = new List<string> { c.Transport, c.Charging ? $"{c.Battery} (Charging)" : c.Battery, c.SerialOrMac };
        if (c.IsJoined) extras.Add("Joined");
        if (c.HeadsetConnected) extras.Add("3.5mm");
        meta.Children.Add(new TextBlock
        {
            Text = string.Join(" · ", extras),
            FontSize = 11.5,
            Foreground = Brush(_palette.MutedFg)
        });
        top.Children.Add(meta);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(actions, 2);
        actions.Children.Add(MakePill(
            new TextBlock
            {
                Text = FormatModeChip(c.EffectiveOutputMode, c.OutputModeOverride != null),
                FontSize = 11,
                FontWeight = FontWeight.Medium,
                Foreground = Brush(_palette.AccentColor)
            },
            ColorFromHex(_palette.AccentColor.ToHexWithAlpha(0x26)),
            ColorFromHex(_palette.AccentColor.ToHexWithAlpha(0x66))));

        var locateBtn = CreateBreezeButton("Locate");
        locateBtn.Click += async (_, _) => await _session.RunActionAsync("locate", c.Path);
        actions.Children.Add(locateBtn);

        if (c.IsJoycon)
        {
            var joinBtn = CreateBreezeButton(c.IsJoined ? "Split" : "Join");
            joinBtn.Click += async (_, _) => await _session.RunActionAsync("join", c.Path);
            actions.Children.Add(joinBtn);
        }

        var dcBtn = CreateBreezeButton("Disconnect");
        dcBtn.Click += async (_, _) => await _session.RunActionAsync("disconnect", c.Path);
        actions.Children.Add(dcBtn);

        top.Children.Add(actions);
        root.Children.Add(top);

        var modeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,220") };
        modeRow.Children.Add(new TextBlock
        {
            Text = c.IsJoined ? "Pair Output Mode:" : "Output Mode:",
            FontSize = 12,
            Foreground = Brush(_palette.MutedFg),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        });
        var modeCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        Grid.SetColumn(modeCombo, 1);
        foreach (var (label, tag) in PerControllerModes)
        {
            modeCombo.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
        }
        var selTag = string.IsNullOrWhiteSpace(c.OutputModeOverride) ? "default" : c.OutputModeOverride.ToLowerInvariant();
        SelectComboByTag(modeCombo, selTag);
        var path = c.Path;
        modeCombo.SelectionChanged += async (_, _) =>
        {
            if (_buildingCards || modeCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
            _lastCardsSignature = string.Empty;
            await _session.SetControllerModeAsync(path, tag);
        };
        modeRow.Children.Add(modeCombo);
        root.Children.Add(modeRow);

        card.Child = root;
        return card;
    }

    public async Task TriggerPairAsync()
    {
        _pairButton.IsEnabled = false;
        _pairButton.Content = "Scanning (hold SYNC)...";
        try
        {
            _ = await _session.PairSwitch2Async(15);
        }
        catch
        {
            // Error already logged to BackendSession.
        }
        finally
        {
            _pairButton.IsEnabled = true;
            _pairButton.Content = "Pair Switch 2 (BLE)";
        }
    }

    private async Task TriggerUpdateRulesAsync()
    {
        _updateRulesButton.IsEnabled = false;
        _updateRulesButton.Content = "Updating...";
        try
        {
            _ = await _session.UpdateSystemRulesAsync();
        }
        finally
        {
            _updateRulesButton.IsEnabled = true;
            _updateRulesButton.Content = "Update System Rules";
            _lastCardsSignature = string.Empty;
        }
    }

    public void ShutdownEngineSync()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        _refreshTimer.Stop();
        _session.ShutdownSync();
    }

    private void AppendLog(string line)
    {
        if (_shuttingDown) return;
        _logTextBox.Text = _session.LogsText;
        _logScroller.ScrollToEnd();
    }

    private Button CreateBreezeButton(string content) => new()
    {
        Content = content,
        Background = Brush(_palette.ButtonBg),
        Foreground = Brush(_palette.WindowFg),
        BorderBrush = Brush(_palette.BorderColor),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(5),
        Padding = new Thickness(10, 5),
        FontSize = 12
    };

    private static Border MakePill(Control content, Color bg, Color border) => new()
    {
        CornerRadius = new CornerRadius(999),
        Padding = new Thickness(7, 2),
        Background = new SolidColorBrush(bg),
        BorderBrush = new SolidColorBrush(border),
        BorderThickness = new Thickness(1),
        Child = content
    };

    private static Border MakePill(Control content, RgbColor bg, RgbColor border)
        => MakePill(content, Color.FromRgb(bg.R, bg.G, bg.B), Color.FromRgb(border.R, border.G, border.B));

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

    private static SolidColorBrush Brush(RgbColor c) => new(Color.FromRgb(c.R, c.G, c.B));
    private static Color ColorFromHex(string hex) => Color.Parse(hex);
}

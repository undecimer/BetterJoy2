using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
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
using BetterJoy.Localization;
using BetterJoy.Platform;

namespace BetterJoy.App.Kde;

/// <summary>
/// KDE Plasma / Kirigami 6 inspired frontend styled live from <c>~/.config/kdeglobals</c>.
/// Follows the Plasma System Settings split-sidebar layout while sharing <see cref="BackendSession"/>.
/// </summary>
internal sealed class KdeMainWindow : Window, IBetterJoyDesktopWindow
{
    private static readonly (string Key, string Tag)[] GlobalOutputModes =
    [
        ("mode_xbox360_default", "xbox360"),
        ("mode_switchpro", "switchpro"),
        ("mode_dualsense", "dualsense"),
        ("mode_ds4", "ds4"),
        ("mode_none", "none")
    ];

    private static readonly (string Key, string Tag)[] PerControllerModes =
    [
        ("mode_default_global", "default"),
        ("mode_xbox360", "xbox360"),
        ("mode_switchpro", "switchpro"),
        ("mode_dualsense", "dualsense"),
        ("mode_ds4", "ds4"),
        ("mode_none", "none")
    ];

    private static readonly (string Key, string Value)[] GyroModes =
    [
        ("gyro_none", "none"),
        ("gyro_mouse", "mouse"),
        ("gyro_joy_left", "joy_left"),
        ("gyro_joy_right", "joy_right")
    ];

    private static readonly (string Key, string Value)[] PerControllerGyroModes =
    [
        ("mode_default_global", "default"),
        ("gyro_none", "none"),
        ("gyro_mouse", "mouse"),
        ("gyro_joy_left", "joy_left"),
        ("gyro_joy_right", "joy_right")
    ];

    private static readonly (string Key, string Value)[] PerControllerOpticalOptions =
    [
        ("mode_default_global", "default"),
        ("opt_enabled", "true"),
        ("opt_disabled", "false")
    ];

    private static readonly (string Key, string Value)[] CloseBehaviorOptions =
    [
        ("close_opt_ask", "ask"),
        ("close_opt_tray", "tray"),
        ("close_opt_quit", "quit")
    ];

    private readonly KdeThemePalette _palette;
    private readonly BackendSession _session = new();
    private readonly DispatcherTimer _refreshTimer;
    private readonly Dictionary<string, Bitmap> _iconCache = [];
    private readonly Dictionary<string, CheckBox> _settingChecks = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _expandedKeys = new(StringComparer.OrdinalIgnoreCase);

    // Chrome & navigation
    private readonly TextBlock _versionText;
    private readonly TextBlock _modeBadgeText;
    private readonly TextBlock _dsuStatusText;
    private readonly TextBlock _btStatusText;
    private readonly TextBlock _pageTitleText;
    private readonly TextBlock _outputLabel;
    private readonly ComboBox _globalOutputCombo;
    private readonly Button _pairButton;
    private readonly Button _doctorHeaderBtn;
    private readonly Border _rulesBanner;
    private readonly TextBlock _rulesBannerTitle;
    private readonly TextBlock _rulesBannerText;
    private readonly Button _updateRulesButton;
    private readonly Border _protonBanner;
    private readonly TextBlock _protonBannerTitle;
    private readonly TextBlock _protonBannerBody;
    private readonly Button _protonSwitchBtn;
    private readonly Button _protonDismissBtn;
    private readonly HashSet<string> _dismissedProtonGames = new(StringComparer.OrdinalIgnoreCase);
    private string? _activeProtonWarningGame;

    // Pages
    private readonly Control _controllersPage;
    private readonly Control _settingsPage;
    private readonly Control _logsPage;
    private readonly List<(string Id, Border Indicator, Border ButtonBg, TextBlock Label)> _navItems = [];

    // Controllers page widgets
    private readonly TextBlock _connectedTitleText;
    private readonly TextBlock _controllerCountText;
    private readonly Border _emptyStateCard;
    private readonly TextBlock _emptyTitleText;
    private readonly TextBlock _emptyDescText;
    private readonly StackPanel _controllersStack;

    // Settings page widgets
    private readonly StackPanel _settingsOuter;
    private ComboBox _languageCombo = null!;
    private ComboBox _closeBehaviorCombo = null!;
    private ComboBox _gyroCombo = null!;
    private ComboBox _gyroTargetCombo = null!;
    private string _configuredGyroTarget = "p1";
    private string _configuredCloseBehavior = "ask";
    private string _lastGyroTargetSig = string.Empty;

    // Logs & Doctor page widgets
    private readonly TextBlock _logsTitleText;
    private readonly TextBox _logSearchBox;
    private readonly Button _logFilterAllBtn;
    private readonly Button _logFilterInfoBtn;
    private readonly Button _logFilterWarnBtn;
    private readonly Button _logsDoctorBtn;
    private readonly Button _logsClearBtn;
    private readonly Button _logsCopyBtn;
    private readonly Border _doctorPanel;
    private readonly TextBlock _doctorSummaryText;
    private readonly StackPanel _doctorChecksStack;
    private readonly Button _doctorRecheckBtn;
    private readonly StackPanel _logsStack;
    private readonly ScrollViewer _logScroller;
    private string _logLevelFilter = "all";
    private string _logSearchQuery = string.Empty;

    private string _currentPageId = "controllers";
    private bool _loadingConfig;
    private bool _buildingCards;
    private bool _closeDialogOpen;
    private bool _pairing;
    private volatile string _lastCardsSignature = string.Empty;
    private bool _shuttingDown;
    private readonly Action _langChangedHandler;

    public bool ForceQuit { get; set; }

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
        navStack.Children.Add(CreateNavItem("controllers", L.T("tab_controllers")));
        navStack.Children.Add(CreateNavItem("settings", L.T("tab_settings")));
        navStack.Children.Add(CreateNavItem("logs", L.T("tab_logs")));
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
        _outputLabel = new TextBlock
        {
            Text = L.T("label_default_output") + ":",
            FontSize = 12,
            Foreground = Brush(_palette.MutedFg),
            VerticalAlignment = VerticalAlignment.Center
        };
        headerActions.Children.Add(_outputLabel);

        _globalOutputCombo = new ComboBox { Width = 185, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (key, tag) in GlobalOutputModes)
        {
            _globalOutputCombo.Items.Add(new ComboBoxItem { Content = L.T(key), Tag = tag });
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
            Content = L.T("btn_pair"),
            Background = Brush(_palette.AccentColor),
            Foreground = new SolidColorBrush(Colors.White),
            FontWeight = FontWeight.SemiBold,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(12, 6),
            BorderThickness = new Thickness(0)
        };
        _pairButton.Click += async (_, _) => await TriggerPairAsync();
        headerActions.Children.Add(_pairButton);

        _doctorHeaderBtn = CreateBreezeButton(L.T("btn_doctor"));
        _doctorHeaderBtn.Click += (_, _) => OpenDoctorView();
        headerActions.Children.Add(_doctorHeaderBtn);

        headerRow.Children.Add(headerActions);
        headerBar.Child = headerRow;
        rightGrid.Children.Add(headerBar);

        // Banners stack (udev rules + Proton Wayland compatibility warning)
        var bannersStack = new StackPanel();
        Grid.SetRow(bannersStack, 1);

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
        var bannerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var bannerStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        _rulesBannerTitle = new TextBlock
        {
            Text = L.T("rules_banner_title"),
            FontWeight = FontWeight.SemiBold,
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.Parse(_palette.IsDark ? "#FCD34D" : "#92400E"))
        };
        bannerStack.Children.Add(_rulesBannerTitle);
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
            Content = L.T("btn_update_rules"),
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
        bannersStack.Children.Add(_rulesBanner);

        // Proton Wayland / PROTON_NO_STEAMINPUT compatibility disclaimer banner
        _protonBanner = new Border
        {
            IsVisible = false,
            Margin = new Thickness(20, 12, 20, 0),
            Padding = new Thickness(14, 10),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.Parse(_palette.IsDark ? "#332814" : "#FEF3C7")),
            BorderBrush = new SolidColorBrush(Color.Parse("#D97706")),
            BorderThickness = new Thickness(1)
        };
        var protonGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        var protonTextStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        _protonBannerTitle = new TextBlock
        {
            FontWeight = FontWeight.SemiBold,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.Parse(_palette.IsDark ? "#FCD34D" : "#92400E"))
        };
        protonTextStack.Children.Add(_protonBannerTitle);
        _protonBannerBody = new TextBlock
        {
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.Parse(_palette.IsDark ? "#FDE68A" : "#78350F"))
        };
        protonTextStack.Children.Add(_protonBannerBody);
        protonGrid.Children.Add(protonTextStack);

        _protonSwitchBtn = new Button
        {
            Content = L.T("btn_switch_x360"),
            Background = new SolidColorBrush(Color.Parse("#D97706")),
            Foreground = new SolidColorBrush(Colors.White),
            FontWeight = FontWeight.SemiBold,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(12, 6),
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_protonSwitchBtn, 1);
        _protonSwitchBtn.Click += async (_, _) => await TriggerSwitchToXbox360Async();
        protonGrid.Children.Add(_protonSwitchBtn);

        _protonDismissBtn = CreateBreezeButton(L.T("btn_dismiss"));
        _protonDismissBtn.Margin = new Thickness(8, 0, 0, 0);
        _protonDismissBtn.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_protonDismissBtn, 2);
        _protonDismissBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_activeProtonWarningGame))
            {
                _dismissedProtonGames.Add(_activeProtonWarningGame);
            }
            _protonBanner.IsVisible = false;
        };
        protonGrid.Children.Add(_protonDismissBtn);
        _protonBanner.Child = protonGrid;
        bannersStack.Children.Add(_protonBanner);

        rightGrid.Children.Add(bannersStack);

        // Page host
        var pageHost = new Grid { Margin = new Thickness(20, 16, 20, 18) };
        Grid.SetRow(pageHost, 2);

        _controllersPage = BuildControllersPage(out _connectedTitleText, out _controllerCountText, out _emptyStateCard, out _emptyTitleText, out _emptyDescText, out _controllersStack);
        _settingsPage = BuildSettingsPage(out _settingsOuter);
        _logsPage = BuildLogsPage(
            out _logsTitleText, out _logSearchBox,
            out _logFilterAllBtn, out _logFilterInfoBtn, out _logFilterWarnBtn,
            out _logsDoctorBtn, out _logsClearBtn, out _logsCopyBtn,
            out _doctorPanel, out _doctorSummaryText, out _doctorChecksStack, out _doctorRecheckBtn,
            out _logsStack, out _logScroller);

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
        _session.LogEntryAppended += entry => Dispatcher.UIThread.Post(() => AppendFilteredLogEntry(entry));
        _session.LogsCleared += () => Dispatcher.UIThread.Post(RebuildLogsView);
        _langChangedHandler = () => Dispatcher.UIThread.Post(ApplyTranslations);
        L.LanguageChanged += _langChangedHandler;

        Opened += async (_, _) => await InitializeBackendAsync();
        Closing += HandleWindowClosing;
        Closed += (_, _) =>
        {
            L.LanguageChanged -= _langChangedHandler;
            if (ForceQuit) ShutdownEngineSync();
        };

        _session.SetHostCallbacks(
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
            var res = await AvaloniaCloseDialog.ShowAsync(this, _palette.IsDark);
            if (res.Action == CloseDialogAction.MinimizeToTray)
            {
                if (res.Remember)
                {
                    _configuredCloseBehavior = "tray";
                    SelectComboByTag(_closeBehaviorCombo, "tray");
                    await _session.SetConfigAsync("CloseBehavior", "tray");
                }
                Hide();
            }
            else if (res.Action == CloseDialogAction.Quit)
            {
                if (res.Remember)
                {
                    _configuredCloseBehavior = "quit";
                    SelectComboByTag(_closeBehaviorCombo, "quit");
                    await _session.SetConfigAsync("CloseBehavior", "quit");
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

        _navItems.Add((id, indicator, bg, text));
        return btn;
    }

    private void SelectPage(string id)
    {
        _currentPageId = id;
        _controllersPage.IsVisible = id == "controllers";
        _settingsPage.IsVisible = id == "settings";
        _logsPage.IsVisible = id == "logs";

        _pageTitleText.Text = id switch
        {
            "settings" => L.T("tab_settings"),
            "logs" => L.T("tab_logs"),
            _ => L.T("tab_controllers")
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

    private Control BuildControllersPage(out TextBlock titleText, out TextBlock countText, out Border emptyCard, out TextBlock emptyTitle, out TextBlock emptyDesc, out StackPanel stack)
    {
        var scroller = new ScrollViewer();
        var outer = new StackPanel { Spacing = 12 };

        var topRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        titleText = new TextBlock
        {
            Text = L.T("label_connected"),
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush(_palette.WindowFg)
        };
        topRow.Children.Add(titleText);
        countText = new TextBlock
        {
            Text = ControllerDisplayItem.FormatPlayerCount(0, 0),
            FontSize = 12,
            Foreground = Brush(_palette.MutedFg),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(countText, 1);
        topRow.Children.Add(countText);
        outer.Children.Add(topRow);

        emptyTitle = new TextBlock
        {
            Text = L.T("empty_title"),
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush(_palette.WindowFg),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        emptyDesc = new TextBlock
        {
            Text = L.T("empty_desc"),
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Foreground = Brush(_palette.MutedFg),
            HorizontalAlignment = HorizontalAlignment.Center
        };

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
                Children = { emptyTitle, emptyDesc }
            }
        };
        outer.Children.Add(emptyCard);

        stack = new StackPanel { Spacing = 10 };
        outer.Children.Add(stack);

        scroller.Content = outer;
        return scroller;
    }

    private Control BuildSettingsPage(out StackPanel outer)
    {
        var scroller = new ScrollViewer();
        outer = new StackPanel { Spacing = 14 };
        PopulateSettingsSections(outer);
        scroller.Content = outer;
        return scroller;
    }

    private void PopulateSettingsSections(StackPanel outer)
    {
        outer.Children.Clear();
        _settingChecks.Clear();

        _languageCombo = new ComboBox { Width = 200 };
        foreach (var lang in L.SupportedLanguages)
        {
            _languageCombo.Items.Add(new ComboBoxItem { Content = lang.NativeName, Tag = lang.Code });
        }
        SelectComboByTag(_languageCombo, L.ConfiguredLanguage);
        _languageCombo.SelectionChanged += async (_, _) =>
        {
            if (_loadingConfig || _languageCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string code) return;
            L.SetLanguage(code);
            await _session.SetConfigAsync("Language", code);
        };

        _closeBehaviorCombo = new ComboBox { Width = 220 };
        foreach (var (key, val) in CloseBehaviorOptions)
        {
            _closeBehaviorCombo.Items.Add(new ComboBoxItem { Content = L.T(key), Tag = val });
        }
        SelectComboByTag(_closeBehaviorCombo, _configuredCloseBehavior);
        _closeBehaviorCombo.SelectionChanged += async (_, _) =>
        {
            if (_loadingConfig || _closeBehaviorCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string val) return;
            _configuredCloseBehavior = val;
            await _session.SetConfigAsync("CloseBehavior", val);
        };

        outer.Children.Add(CreateFormSection(L.T("set_group_general"),
            CreateLabeledRow(L.T("set_language"), L.T("set_language_sub"), _languageCombo),
            CreateLabeledRow(L.T("set_close_behavior"), L.T("set_close_behavior_sub"), _closeBehaviorCombo)));

        outer.Children.Add(CreateFormSection(L.T("set_group_virtual"),
            CreateCheckRow("UseHidHide", L.T("set_hide_phys"), L.T("set_hide_phys_sub")),
            CreateCheckRow("MotionServer", L.T("set_motion"), L.T("set_motion_sub")),
            CreateCheckRow("EnableRumble", L.T("set_rumble"), L.T("set_rumble_sub")),
            CreateCheckRow("AutoDiscoverSwitch2Ble", L.T("set_ble_auto_discover"), L.T("set_ble_auto_discover_sub"))));

        outer.Children.Add(CreateFormSection(L.T("set_group_layout"),
            CreateCheckRow("SwapAB", L.T("set_swap_ab"), L.T("set_swap_ab_sub")),
            CreateCheckRow("SwapXY", L.T("set_swap_xy"), L.T("set_swap_xy_sub"))));

        outer.Children.Add(CreateFormSection(L.T("set_group_audio"),
            CreateCheckRow("EnablePro2Audio", L.T("set_pro2_audio"), L.T("set_pro2_audio_sub")),
            CreateCheckRow("Pro2AudioMirror", L.T("set_pro2_mirror"), L.T("set_pro2_mirror_sub")),
            CreateCheckRow("EnablePro2UsbMic", L.T("set_pro2_mic"), L.T("set_pro2_mic_sub")),
            CreateCheckRow("AutoSwitchPro2UsbMic", L.T("set_auto_mic"), L.T("set_auto_mic_sub"))));

        _gyroCombo = new ComboBox { Width = 170 };
        foreach (var (key, val) in GyroModes)
        {
            _gyroCombo.Items.Add(new ComboBoxItem { Content = L.T(key), Tag = val });
        }
        _gyroCombo.SelectedIndex = 0;
        var gyroRef = _gyroCombo;
        _gyroCombo.SelectionChanged += async (_, _) =>
        {
            if (_loadingConfig || gyroRef.SelectedItem is not ComboBoxItem item || item.Tag is not string val) return;
            await _session.SetConfigAsync("GyroToJoyOrMouse", val);
        };

        _gyroTargetCombo = new ComboBox { Width = 240 };
        _gyroTargetCombo.Items.Add(new ComboBoxItem { Content = L.T("set_gyro_all"), Tag = "all" });
        _gyroTargetCombo.SelectedIndex = 0;
        var targetRef = _gyroTargetCombo;
        _gyroTargetCombo.SelectionChanged += async (_, _) =>
        {
            if (_loadingConfig || targetRef.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
            _configuredGyroTarget = tag;
            await _session.SetConfigAsync("GyroTarget", tag);
        };

        outer.Children.Add(CreateFormSection(L.T("set_group_gyro"),
            CreateLabeledRow(L.T("set_gyro_mode"), L.T("set_gyro_target_sub"), _gyroCombo),
            CreateLabeledRow(L.T("set_gyro_target"), L.T("set_gyro_target_sub"), _gyroTargetCombo),
            CreateCheckRow("EnableJoycon2OpticalMouse", L.T("set_optical_mouse"), L.T("set_optical_mouse_sub"))));

        var updateBtn = CreateBreezeButton(L.T("btn_update_rules"));
        updateBtn.Click += async (_, _) => await TriggerUpdateRulesAsync();
        var docBtn = CreateBreezeButton(L.T("btn_doctor"));
        docBtn.Click += (_, _) => OpenDoctorView();
        outer.Children.Add(CreateFormSection(L.T("set_group_diag"),
            CreateLabeledRow(L.T("set_udev_rules"), L.T("set_udev_rules_sub"), updateBtn),
            CreateLabeledRow(L.T("set_doctor_title"), L.T("set_doctor_sub"), docBtn)));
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

    private Control BuildLogsPage(
        out TextBlock titleText,
        out TextBox searchBox,
        out Button filterAllBtn,
        out Button filterInfoBtn,
        out Button filterWarnBtn,
        out Button doctorBtn,
        out Button clearBtn,
        out Button copyBtn,
        out Border doctorPanel,
        out TextBlock summaryText,
        out StackPanel checksStack,
        out Button recheckBtn,
        out StackPanel logsStack,
        out ScrollViewer scroller)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*") };

        // Top action bar
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), Margin = new Thickness(0, 0, 0, 10) };
        titleText = new TextBlock
        {
            Text = L.T("tab_logs"),
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush(_palette.WindowFg),
            VerticalAlignment = VerticalAlignment.Center
        };
        bar.Children.Add(titleText);

        doctorBtn = CreateBreezeButton(L.T("btn_doctor"));
        doctorBtn.Margin = new Thickness(0, 0, 8, 0);
        doctorBtn.Click += (_, _) => OpenDoctorView();
        Grid.SetColumn(doctorBtn, 1);
        bar.Children.Add(doctorBtn);

        clearBtn = CreateBreezeButton(L.T("btn_clear"));
        clearBtn.Margin = new Thickness(0, 0, 8, 0);
        clearBtn.Click += (_, _) => _session.ClearLogs();
        Grid.SetColumn(clearBtn, 2);
        bar.Children.Add(clearBtn);

        copyBtn = CreateBreezeButton(L.T("btn_copy_logs"));
        copyBtn.Click += async (_, _) =>
        {
            if (Clipboard != null)
            {
                await Clipboard.SetTextAsync(_session.LogsText);
            }
        };
        Grid.SetColumn(copyBtn, 3);
        bar.Children.Add(copyBtn);
        grid.Children.Add(bar);

        // Collapsible Kirigami-style Doctor diagnostics card
        summaryText = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush(_palette.WindowFg),
            VerticalAlignment = VerticalAlignment.Center
        };
        checksStack = new StackPanel { Spacing = 6 };
        recheckBtn = CreateBreezeButton(L.T("btn_recheck"));
        recheckBtn.Click += (_, _) => { _session.RunDoctor(); PopulateDoctorPanel(); };
        var hideDocBtn = CreateBreezeButton("×");
        hideDocBtn.Click += (_, _) => _doctorPanel.IsVisible = false;

        var docHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 0, 0, 8) };
        docHeader.Children.Add(summaryText);
        Grid.SetColumn(recheckBtn, 1);
        recheckBtn.Margin = new Thickness(0, 0, 6, 0);
        docHeader.Children.Add(recheckBtn);
        Grid.SetColumn(hideDocBtn, 2);
        docHeader.Children.Add(hideDocBtn);

        doctorPanel = new Border
        {
            IsVisible = false,
            Margin = new Thickness(0, 0, 0, 10),
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(6),
            Background = Brush(_palette.CardBg),
            BorderBrush = Brush(_palette.BorderColor),
            BorderThickness = new Thickness(1),
            Child = new StackPanel { Spacing = 6, Children = { docHeader, checksStack } }
        };
        Grid.SetRow(doctorPanel, 1);
        grid.Children.Add(doctorPanel);

        // Filter row (search + segmented level pills)
        var filterRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 8) };
        searchBox = new TextBox
        {
            Watermark = L.T("log_search_placeholder"),
            FontSize = 12,
            Background = Brush(_palette.ViewBg),
            Foreground = Brush(_palette.WindowFg),
            BorderBrush = Brush(_palette.BorderColor),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 5)
        };
        var searchRef = searchBox;
        searchBox.TextChanged += (_, _) =>
        {
            _logSearchQuery = searchRef.Text ?? string.Empty;
            RebuildLogsView();
        };
        filterRow.Children.Add(searchBox);

        var pills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(8, 0, 0, 0) };
        filterAllBtn = CreateBreezeButton(L.T("log_filter_all"));
        filterInfoBtn = CreateBreezeButton(L.T("log_filter_info"));
        filterWarnBtn = CreateBreezeButton(L.T("log_filter_warn"));
        filterAllBtn.Click += (_, _) => { _logLevelFilter = "all"; UpdateLogFilterButtons(); RebuildLogsView(); };
        filterInfoBtn.Click += (_, _) => { _logLevelFilter = "info"; UpdateLogFilterButtons(); RebuildLogsView(); };
        filterWarnBtn.Click += (_, _) => { _logLevelFilter = "warn"; UpdateLogFilterButtons(); RebuildLogsView(); };
        pills.Children.Add(filterAllBtn);
        pills.Children.Add(filterInfoBtn);
        pills.Children.Add(filterWarnBtn);
        Grid.SetColumn(pills, 1);
        filterRow.Children.Add(pills);
        Grid.SetRow(filterRow, 2);
        grid.Children.Add(filterRow);

        logsStack = new StackPanel { Spacing = 2, Margin = new Thickness(8) };
        scroller = new ScrollViewer { Content = logsStack };
        var frame = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = Brush(_palette.ViewBg),
            BorderBrush = Brush(_palette.BorderColor),
            BorderThickness = new Thickness(1),
            Child = scroller
        };
        Grid.SetRow(frame, 3);
        grid.Children.Add(frame);
        return grid;
    }

    private async Task InitializeBackendAsync()
    {
        await _session.InitializeAsync();
        Dispatcher.UIThread.Post(() =>
        {
            _modeBadgeText.Text = _session.ModeLabel;
            UpdateLogFilterButtons();
            RebuildLogsView();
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
                    var hasKey = cfg.TryGetValue(key, out _);
                    cb.IsChecked = hasKey
                        ? IsTrue(key)
                        : string.Equals(key, "AutoDiscoverSwitch2Ble", StringComparison.OrdinalIgnoreCase);
                }

                var lang = cfg.TryGetValue("Language", out var lc) && !string.IsNullOrWhiteSpace(lc) ? lc : "auto";
                L.SetLanguage(lang);
                SelectComboByTag(_languageCombo, lang);

                _configuredCloseBehavior = cfg.TryGetValue("CloseBehavior", out var cbVal) && !string.IsNullOrWhiteSpace(cbVal) ? cbVal : "ask";
                SelectComboByTag(_closeBehaviorCombo, _configuredCloseBehavior);

                var gyro = cfg.TryGetValue("GyroToJoyOrMouse", out var gv) ? gv : "none";
                SelectComboByTag(_gyroCombo, gyro);
                _configuredGyroTarget = cfg.TryGetValue("GyroTarget", out var gt) && !string.IsNullOrWhiteSpace(gt) ? gt : "p1";
                _lastGyroTargetSig = string.Empty;
                if (_session.LastStatus != null) RefreshGyroTargetOptions(_session.LastStatus.Controllers);
            }
            finally
            {
                _loadingConfig = false;
            }
        });
    }

    private void ApplyTranslations()
    {
        if (_shuttingDown) return;
        var prev = _loadingConfig;
        _loadingConfig = true;
        try
        {
            foreach (var item in _navItems)
            {
                item.Label.Text = item.Id switch
                {
                    "settings" => L.T("tab_settings"),
                    "logs" => L.T("tab_logs"),
                    _ => L.T("tab_controllers")
                };
            }
            _pageTitleText.Text = _currentPageId switch
            {
                "settings" => L.T("tab_settings"),
                "logs" => L.T("tab_logs"),
                _ => L.T("tab_controllers")
            };
            _outputLabel.Text = L.T("label_default_output") + ":";
            var selOut = (_globalOutputCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "xbox360";
            _globalOutputCombo.Items.Clear();
            foreach (var (key, tag) in GlobalOutputModes)
            {
                _globalOutputCombo.Items.Add(new ComboBoxItem { Content = L.T(key), Tag = tag });
            }
            SelectComboByTag(_globalOutputCombo, selOut);

            _pairButton.Content = _pairing ? L.T("btn_pair_scanning") : L.T("btn_pair");
            _doctorHeaderBtn.Content = L.T("btn_doctor");
            _rulesBannerTitle.Text = L.T("rules_banner_title");
            _updateRulesButton.Content = L.T("btn_update_rules");
            _protonSwitchBtn.Content = L.T("btn_switch_x360");
            _protonDismissBtn.Content = L.T("btn_dismiss");
            _connectedTitleText.Text = L.T("label_connected");
            _emptyTitleText.Text = L.T("empty_title");
            _emptyDescText.Text = L.T("empty_desc");
            _logsTitleText.Text = L.T("tab_logs");
            _logSearchBox.Watermark = L.T("log_search_placeholder");
            _logFilterAllBtn.Content = L.T("log_filter_all");
            _logFilterInfoBtn.Content = L.T("log_filter_info");
            _logFilterWarnBtn.Content = L.T("log_filter_warn");
            _doctorRecheckBtn.Content = L.T("btn_recheck");
            _logsDoctorBtn.Content = L.T("btn_doctor");
            _logsClearBtn.Content = L.T("btn_clear");
            _logsCopyBtn.Content = L.T("btn_copy_logs");

            var prevStates = _settingChecks.ToDictionary(kv => kv.Key, kv => kv.Value.IsChecked == true);
            var prevGyro = (_gyroCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "none";
            PopulateSettingsSections(_settingsOuter);
            foreach (var (key, val) in prevStates)
            {
                if (_settingChecks.TryGetValue(key, out var cb)) cb.IsChecked = val;
            }
            SelectComboByTag(_gyroCombo, prevGyro);

            _lastGyroTargetSig = string.Empty;
            _lastCardsSignature = string.Empty;
            if (_session.LastStatus != null) RenderStatus(_session.LastStatus);
        }
        finally
        {
            _loadingConfig = prev;
        }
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

        _activeProtonWarningGame = status.ProtonCompatWarningGame;
        var showProton = !string.IsNullOrWhiteSpace(status.ProtonCompatWarningGame)
            && !_dismissedProtonGames.Contains(status.ProtonCompatWarningGame);
        if (showProton)
        {
            var modeLabel = ControllerDisplayItem.FormatModeList(status.ProtonCompatWarningMode);
            _protonBannerTitle.Text = L.F("proton_banner_title", status.ProtonCompatWarningGame!);
            _protonBannerBody.Text = L.F("proton_banner_body", modeLabel);
        }
        _protonBanner.IsVisible = showProton;

        var groups = ControllerDisplayGroup.Group(status.Controllers);
        var count = status.Controllers.Count;
        _controllerCountText.Text = ControllerDisplayItem.FormatPlayerCount(groups.Count, count);
        _emptyStateCard.IsVisible = groups.Count == 0;

        RefreshGyroTargetOptions(status.Controllers);

        var sig = string.Join("|", status.Controllers.Select(c =>
            $"{c.Path}:{c.PlayerNumber}:{c.PadId}:{c.Name}:{c.Transport}:{c.Battery}:{c.BatteryPercent}:{c.Charging}:{c.IsJoined}:{c.JoinedWith ?? ""}:{c.HeadsetConnected}:{c.EffectiveOutputMode}:{c.OutputModeOverride ?? ""}:{c.GyroModeOverride ?? ""}:{c.OpticalMouseOverride?.ToString() ?? ""}:{c.BodyColorHex}:{c.AccentColorHex}"));
        if (sig == _lastCardsSignature) return;
        _lastCardsSignature = sig;

        _buildingCards = true;
        try
        {
            _controllersStack.Children.Clear();
            foreach (var item in groups)
            {
                _controllersStack.Children.Add(BuildControllerCard(item));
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
            _gyroTargetCombo.Items.Clear();
            _gyroTargetCombo.Items.Add(new ComboBoxItem { Content = L.T("set_gyro_p1"), Tag = "p1" });
            _gyroTargetCombo.Items.Add(new ComboBoxItem { Content = L.T("set_gyro_all"), Tag = "all" });
            var sel = string.Equals(_configuredGyroTarget, "all", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            foreach (var c in controllers.OrderBy(x => x.PlayerNumber).ThenBy(x => x.PadId))
            {
                _gyroTargetCombo.Items.Add(new ComboBoxItem { Content = $"P{c.PlayerNumber} · {c.Name} ({c.SerialOrMac})", Tag = c.SerialOrMac });
                if (string.Equals(c.SerialOrMac, _configuredGyroTarget, StringComparison.OrdinalIgnoreCase))
                {
                    sel = _gyroTargetCombo.Items.Count - 1;
                }
            }
            _gyroTargetCombo.SelectedIndex = sel;
        }
        finally
        {
            _loadingConfig = prev;
        }
    }

    private Control BuildControllerCard(ControllerDisplayItem item)
    {
        var c = item.Primary;
        var card = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14),
            Background = Brush(_palette.CardBg),
            BorderBrush = Brush(item.IsPair ? _palette.AccentColor : _palette.BorderColor),
            BorderThickness = new Thickness(1)
        };

        var root = new StackPanel { Spacing = 10 };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

        var icon = LoadControllerIcon(item);
        if (icon != null)
        {
            top.Children.Add(new Image
            {
                Source = icon,
                Width = item.IsPair ? 52 : 42,
                Height = 42,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var meta = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(meta, 1);
        meta.Children.Add(new TextBlock
        {
            Text = $"P{item.PlayerNumber} · {item.Title}",
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush(_palette.WindowFg)
        });
        var extras = new List<string> { c.Transport, item.BatterySummary };
        if (!item.IsPair) extras.Add(c.SerialOrMac);
        if (c.HeadsetConnected || (item.Secondary?.HeadsetConnected ?? false)) extras.Add(L.T("label_headset"));
        meta.Children.Add(new TextBlock
        {
            Text = string.Join(" · ", extras),
            FontSize = 11.5,
            Foreground = Brush(_palette.MutedFg)
        });
        top.Children.Add(meta);

        var isExpanded = _expandedKeys.Contains(c.Path);
        var detailsPanel = new StackPanel { Spacing = 8, IsVisible = isExpanded };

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

        var locateBtn = CreateBreezeButton(L.T("btn_locate"));
        locateBtn.Click += async (_, _) =>
        {
            await _session.RunActionAsync("locate", c.Path);
            if (item.Secondary != null) await _session.RunActionAsync("locate", item.Secondary.Path);
        };
        actions.Children.Add(locateBtn);

        if (c.IsJoycon)
        {
            var joinBtn = CreateBreezeButton(item.IsPair || c.IsJoined ? L.T("btn_split") : L.T("btn_join"));
            joinBtn.Click += async (_, _) => await _session.RunActionAsync("join", c.Path);
            actions.Children.Add(joinBtn);
        }

        var dcBtn = CreateBreezeButton(L.T("btn_disconnect"));
        dcBtn.Click += async (_, _) =>
        {
            await _session.RunActionAsync("disconnect", c.Path);
            if (item.Secondary != null) await _session.RunActionAsync("disconnect", item.Secondary.Path);
        };
        actions.Children.Add(dcBtn);

        var toggleBtn = CreateBreezeButton(isExpanded ? "▾" : "▸");
        toggleBtn.Padding = new Thickness(8, 5);
        var expandKey = c.Path;
        toggleBtn.Click += (_, _) =>
        {
            var nowExpanded = !detailsPanel.IsVisible;
            detailsPanel.IsVisible = nowExpanded;
            toggleBtn.Content = nowExpanded ? "▾" : "▸";
            if (nowExpanded) _expandedKeys.Add(expandKey);
            else _expandedKeys.Remove(expandKey);
        };
        actions.Children.Add(toggleBtn);

        top.Children.Add(actions);
        root.Children.Add(top);

        var modeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,220") };
        modeRow.Children.Add(new TextBlock
        {
            Text = (item.IsPair ? L.T("label_pair_mode") : L.T("label_output_mode")) + ":",
            FontSize = 12,
            Foreground = Brush(_palette.MutedFg),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        });
        var modeCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        Grid.SetColumn(modeCombo, 1);
        foreach (var (key, tag) in PerControllerModes)
        {
            modeCombo.Items.Add(new ComboBoxItem { Content = L.T(key), Tag = tag });
        }
        var selTag = string.IsNullOrWhiteSpace(c.OutputModeOverride) ? "default" : c.OutputModeOverride.ToLowerInvariant();
        SelectComboByTag(modeCombo, selTag);
        var path = c.Path;
        modeCombo.SelectionChanged += async (_, _) =>
        {
            if (_buildingCards || modeCombo.SelectedItem is not ComboBoxItem item2 || item2.Tag is not string tag) return;
            _lastCardsSignature = string.Empty;
            await _session.SetControllerModeAsync(path, tag);
        };
        modeRow.Children.Add(modeCombo);
        detailsPanel.Children.Add(modeRow);

        var gyroRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,220") };
        gyroRow.Children.Add(new TextBlock
        {
            Text = L.T("label_gyro_override") + ":",
            FontSize = 12,
            Foreground = Brush(_palette.MutedFg),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        });
        var gyroOverrideCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        Grid.SetColumn(gyroOverrideCombo, 1);
        foreach (var (key, val) in PerControllerGyroModes)
        {
            gyroOverrideCombo.Items.Add(new ComboBoxItem { Content = L.T(key), Tag = val });
        }
        SelectComboByTag(gyroOverrideCombo, string.IsNullOrWhiteSpace(c.GyroModeOverride) ? "default" : c.GyroModeOverride.ToLowerInvariant());
        gyroOverrideCombo.SelectionChanged += async (_, _) =>
        {
            if (_buildingCards || gyroOverrideCombo.SelectedItem is not ComboBoxItem item2 || item2.Tag is not string tag) return;
            _lastCardsSignature = string.Empty;
            await _session.SetControllerGyroModeAsync(path, tag);
        };
        gyroRow.Children.Add(gyroOverrideCombo);
        detailsPanel.Children.Add(gyroRow);

        if (c.Type.Contains("Joycon2", StringComparison.OrdinalIgnoreCase))
        {
            var optRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,220") };
            optRow.Children.Add(new TextBlock
            {
                Text = L.T("label_optical_mouse_override") + ":",
                FontSize = 12,
                Foreground = Brush(_palette.MutedFg),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            });
            var optCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            Grid.SetColumn(optCombo, 1);
            foreach (var (key, val) in PerControllerOpticalOptions)
            {
                optCombo.Items.Add(new ComboBoxItem { Content = L.T(key), Tag = val });
            }
            var optSel = c.OpticalMouseOverride.HasValue ? (c.OpticalMouseOverride.Value ? "true" : "false") : "default";
            SelectComboByTag(optCombo, optSel);
            optCombo.SelectionChanged += async (_, _) =>
            {
                if (_buildingCards || optCombo.SelectedItem is not ComboBoxItem item2 || item2.Tag is not string tag) return;
                _lastCardsSignature = string.Empty;
                await _session.SetControllerOpticalMouseAsync(path, tag);
            };
            optRow.Children.Add(optCombo);
            detailsPanel.Children.Add(optRow);
        }

        if (item.IsPair && item.Secondary != null)
        {
            var halvesRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var locL = CreateBreezeButton($"{L.T("btn_locate_l")} ({ControllerDisplayItem.FormatBattery(item.Primary)})");
            locL.FontSize = 11;
            locL.Click += async (_, _) => await _session.RunActionAsync("locate", item.Primary.Path);
            var locR = CreateBreezeButton($"{L.T("btn_locate_r")} ({ControllerDisplayItem.FormatBattery(item.Secondary)})");
            locR.FontSize = 11;
            locR.Click += async (_, _) => await _session.RunActionAsync("locate", item.Secondary.Path);
            halvesRow.Children.Add(locL);
            halvesRow.Children.Add(locR);
            detailsPanel.Children.Add(halvesRow);
        }

        root.Children.Add(detailsPanel);
        card.Child = root;
        return card;
    }

    public async Task TriggerPairAsync()
    {
        _pairing = true;
        _pairButton.IsEnabled = false;
        _pairButton.Content = L.T("btn_pair_scanning");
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
            _pairing = false;
            _pairButton.IsEnabled = true;
            _pairButton.Content = L.T("btn_pair");
        }
    }

    private async Task TriggerUpdateRulesAsync()
    {
        _updateRulesButton.IsEnabled = false;
        _updateRulesButton.Content = L.T("btn_updating");
        try
        {
            _ = await _session.UpdateSystemRulesAsync();
        }
        finally
        {
            _updateRulesButton.IsEnabled = true;
            _updateRulesButton.Content = L.T("btn_update_rules");
            _lastCardsSignature = string.Empty;
        }
    }

    private async Task TriggerSwitchToXbox360Async()
    {
        _protonSwitchBtn.IsEnabled = false;
        try
        {
            await _session.SetConfigAsync("OutputMode", "xbox360");
            var controllers = _session.LastStatus?.Controllers;
            if (controllers != null)
            {
                foreach (var c in controllers)
                {
                    if (c.OutputModeOverride is string ov &&
                        (string.Equals(ov, "dualsense", StringComparison.OrdinalIgnoreCase)
                         || string.Equals(ov, "ds4", StringComparison.OrdinalIgnoreCase)
                         || string.Equals(ov, "switchpro", StringComparison.OrdinalIgnoreCase)))
                    {
                        await _session.SetControllerModeAsync(c.Path, "default");
                    }
                }
            }

            var prev = _loadingConfig;
            _loadingConfig = true;
            try
            {
                SelectComboByTag(_globalOutputCombo, "xbox360");
            }
            finally
            {
                _loadingConfig = prev;
            }
            _lastCardsSignature = string.Empty;
            _protonBanner.IsVisible = false;
            await _session.RefreshStatusAsync();
        }
        finally
        {
            _protonSwitchBtn.IsEnabled = true;
        }
    }

    public void ShutdownEngineSync()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        _refreshTimer.Stop();
        _session.ShutdownSync(stopRemoteDaemon: ForceQuit);
    }

    private void OpenDoctorView()
    {
        SelectPage("logs");
        _session.RunDoctor();
        PopulateDoctorPanel();
        _doctorPanel.IsVisible = true;
    }

    private void PopulateDoctorPanel()
    {
        _doctorChecksStack.Children.Clear();
        var items = _session.GetDiagnostics();
        var okCount = items.Count(i => i.Severity is BetterJoy.Linux.Setup.DiagnosticSeverity.Ok or BetterJoy.Linux.Setup.DiagnosticSeverity.Info);
        var issueCount = items.Count - okCount;
        _doctorSummaryText.Text = issueCount == 0
            ? L.F("doctor_summary_ok", items.Count)
            : L.F("doctor_summary_issues", okCount, issueCount);

        foreach (var item in items)
        {
            var (badge, hex) = item.Severity switch
            {
                BetterJoy.Linux.Setup.DiagnosticSeverity.Ok => ("OK", "#10B981"),
                BetterJoy.Linux.Setup.DiagnosticSeverity.Info => ("INFO", "#3B82F6"),
                BetterJoy.Linux.Setup.DiagnosticSeverity.Warning => ("WARN", "#F59E0B"),
                _ => ("FAIL", "#EF4444")
            };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            var pill = MakePill(
                new TextBlock { Text = badge, FontSize = 10, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Colors.White) },
                Color.Parse(hex), Color.Parse(hex));
            pill.VerticalAlignment = VerticalAlignment.Center;
            pill.Margin = new Thickness(0, 0, 10, 0);
            row.Children.Add(pill);

            var info = new StackPanel { Spacing = 1 };
            info.Children.Add(new TextBlock { Text = item.Title, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Brush(_palette.WindowFg) });
            info.Children.Add(new TextBlock { Text = item.Detail, FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Brush(_palette.MutedFg) });
            Grid.SetColumn(info, 1);
            row.Children.Add(info);

            if (item.FixActionId == "update_rules")
            {
                var fix = CreateBreezeButton(L.T("btn_update_rules"));
                fix.Margin = new Thickness(8, 0, 0, 0);
                fix.VerticalAlignment = VerticalAlignment.Center;
                fix.Click += async (_, _) =>
                {
                    await TriggerUpdateRulesAsync();
                    PopulateDoctorPanel();
                };
                Grid.SetColumn(fix, 2);
                row.Children.Add(fix);
            }
            _doctorChecksStack.Children.Add(row);
        }
    }

    private void UpdateLogFilterButtons()
    {
        void StyleBtn(Button b, bool active)
        {
            b.Background = active ? Brush(_palette.AccentColor) : Brush(_palette.ButtonBg);
            b.Foreground = active ? new SolidColorBrush(Colors.White) : Brush(_palette.WindowFg);
        }
        StyleBtn(_logFilterAllBtn, _logLevelFilter == "all");
        StyleBtn(_logFilterInfoBtn, _logLevelFilter == "info");
        StyleBtn(_logFilterWarnBtn, _logLevelFilter == "warn");
    }

    private void RebuildLogsView()
    {
        if (_shuttingDown) return;
        _logsStack.Children.Clear();
        foreach (var entry in _session.GetLogEntries())
        {
            if (MatchesLogFilter(entry))
            {
                _logsStack.Children.Add(BuildLogRow(entry));
            }
        }
        _logScroller.ScrollToEnd();
    }

    private void AppendFilteredLogEntry(StructuredLogEntry entry)
    {
        if (_shuttingDown || !MatchesLogFilter(entry)) return;
        _logsStack.Children.Add(BuildLogRow(entry));
        if (_logsStack.Children.Count > 400)
        {
            _logsStack.Children.RemoveAt(0);
        }
        _logScroller.ScrollToEnd();
    }

    private bool MatchesLogFilter(StructuredLogEntry entry)
    {
        if (_logLevelFilter == "info" && !string.Equals(entry.Level, "Info", StringComparison.OrdinalIgnoreCase)) return false;
        if (_logLevelFilter == "warn" &&
            !string.Equals(entry.Level, "Warning", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(entry.Level, "Error", StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrWhiteSpace(_logSearchQuery) &&
            !entry.Formatted.Contains(_logSearchQuery.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private Control BuildLogRow(StructuredLogEntry entry)
    {
        var fg = entry.Level.ToLowerInvariant() switch
        {
            "warning" or "warn" => new SolidColorBrush(Color.Parse(_palette.IsDark ? "#FCD34D" : "#B45309")),
            "error" or "fail" => new SolidColorBrush(Color.Parse(_palette.IsDark ? "#FCA5A5" : "#B91C1C")),
            "debug" => Brush(_palette.MutedFg),
            _ => Brush(_palette.WindowFg)
        };
        return new SelectableTextBlock
        {
            Text = entry.Formatted,
            FontFamily = new FontFamily("monospace"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = fg
        };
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
        var label = L.ModeShortLabel(mode);
        return isOverride ? $"{label}*" : label;
    }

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

    private static SolidColorBrush Brush(RgbColor c) => new(Color.FromRgb(c.R, c.G, c.B));
    private static Color ColorFromHex(string hex) => Color.Parse(hex);
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BetterJoy.Controller.Mapping;
using BetterJoy.Linux;
using BetterJoy.Linux.Setup;
using BetterJoy.Localization;
using BetterJoy.Platform;

namespace BetterJoy.App.Adwaita;

internal sealed class AdwaitaMainWindow
{
    private static readonly (string Key, string Tag)[] GlobalOutputModes =
    [
        ("mode_xbox360_default", "xbox360"),
        ("mode_switchpro", "switchpro"),
        ("mode_dualsense", "dualsense"),
        ("mode_ds4", "ds4"),
        ("mode_none", "none")
    ];

    private static readonly (string Key, string Tag)[] PerControllerOutputModes =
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

    private readonly Adw.Application _app;
    private readonly BackendSession _session;
    private readonly Action _onShutdownRequested;
    private readonly Func<bool>? _isTrayAvailable;
    private readonly Action? _ensureTrayRegistered;
    private readonly Adw.ApplicationWindow _window;
    private readonly Adw.ToastOverlay _toastOverlay;
    private readonly Adw.ViewStack _viewStack;
    private readonly Adw.Banner _rulesBanner;
    private readonly Gtk.Revealer _protonRevealer;
    private readonly Gtk.Label _protonBannerTitle;
    private readonly Gtk.Label _protonBannerBody;
    private readonly Gtk.Button _protonSwitchBtn;
    private readonly Gtk.Button _protonDismissBtn;
    private readonly HashSet<string> _dismissedProtonGames = new(StringComparer.OrdinalIgnoreCase);
    private string? _activeProtonWarningGame;
    private static bool _bannerCssRegistered;
    private readonly Gtk.Button _pairButton;
    private readonly Gtk.MenuButton _menuButton;
    private readonly Adw.ViewStackPage _controllersStackPage;
    private readonly Adw.ViewStackPage _settingsStackPage;
    private readonly Adw.ViewStackPage _logsStackPage;

    // Controllers page widgets
    private readonly Adw.PreferencesGroup _outputGroup;
    private readonly Adw.ComboRow _globalOutputRow;
    private readonly Adw.ActionRow _bridgeStatusRow;
    private readonly Adw.StatusPage _emptyStatePage;
    private readonly Adw.PreferencesGroup _emptyGroup;
    private readonly Adw.PreferencesGroup _connectedGroup;
    private readonly List<Gtk.Widget> _controllerRows = [];
    private readonly HashSet<string> _expandedKeys = new(StringComparer.OrdinalIgnoreCase);

    // Settings page widgets
    private readonly Adw.PreferencesGroup _generalGroup;
    private readonly Adw.ComboRow _languageRow;
    private readonly Adw.ComboRow _closeBehaviorRow;
    private readonly Adw.PreferencesGroup _virtualGroup;
    private readonly Adw.PreferencesGroup _layoutGroup;
    private readonly Adw.PreferencesGroup _audioGroup;
    private readonly Adw.PreferencesGroup _gyroGroup;
    private readonly Adw.PreferencesGroup _diagGroup;
    private readonly Adw.ActionRow _rulesActionRow;
    private readonly Gtk.Button _rulesUpdateBtn;
    private readonly Adw.ActionRow _doctorActionRow;
    private readonly Gtk.Button _doctorSettingsBtn;
    private readonly Dictionary<string, (Adw.SwitchRow Row, string TitleKey, string SubKey)> _switchRows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Adw.ComboRow _gyroModeRow;
    private readonly Adw.ComboRow _gyroTargetRow;
    private readonly List<string> _gyroTargetValues = ["p1", "all"];
    private string _configuredGyroTarget = "p1";
    private string _configuredCloseBehavior = "ask";
    private string _lastGyroTargetSig = string.Empty;

    // Logs page widgets
    private readonly Gtk.Label _logsTitleLabel;
    private readonly Gtk.SearchEntry _logSearchEntry;
    private readonly Gtk.ToggleButton _logFilterAllBtn;
    private readonly Gtk.ToggleButton _logFilterInfoBtn;
    private readonly Gtk.ToggleButton _logFilterWarnBtn;
    private readonly Gtk.Button _logsDoctorBtn;
    private readonly Gtk.Button _logsClearBtn;
    private readonly Gtk.Button _logsCopyBtn;
    private readonly Gtk.TextView _logTextView;
    private readonly Gtk.TextBuffer _logBuffer;
    private readonly Gtk.ScrolledWindow _logScrolled;
    private Gtk.TextTag? _tagTs;
    private Gtk.TextTag? _tagInfo;
    private Gtk.TextTag? _tagWarn;
    private Gtk.TextTag? _tagErr;
    private Gtk.TextTag? _tagDbg;
    private string _logLevelFilter = "all";
    private string _logSearchQuery = string.Empty;

    private readonly Dictionary<string, Gdk.Texture?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<EngineStatusSnapshot> _statusHandler;
    private readonly Action<StructuredLogEntry> _logEntryHandler;
    private readonly Action _logsClearedHandler;
    private readonly Action _langChangedHandler;

    private uint _refreshTimerId;
    private bool _loadingConfig;
    private bool _buildingCards;
    private bool _shuttingDown;
    private bool _closeDialogOpen;
    private bool _pairing;
    private volatile string _lastCardsSignature = string.Empty;

    public bool ForceQuit { get; set; }

    public AdwaitaMainWindow(
        Adw.Application app,
        BackendSession session,
        Action onShutdownRequested,
        Func<bool>? isTrayAvailable = null,
        Action? ensureTrayRegistered = null)
    {
        _app = app;
        _session = session;
        _onShutdownRequested = onShutdownRequested;
        _isTrayAvailable = isTrayAvailable;
        _ensureTrayRegistered = ensureTrayRegistered;

        RegisterAppActions();

        _window = Adw.ApplicationWindow.New(app);
        _window.SetTitle("BetterJoy2");
        _window.SetDefaultSize(920, 660);
        _window.SetSizeRequest(640, 480);
        _window.SetIconName("betterjoy");

        _toastOverlay = Adw.ToastOverlay.New();
        var toolbarView = Adw.ToolbarView.New();

        // Header bar with ViewSwitcher + Pair button + Primary Menu
        var header = Adw.HeaderBar.New();
        _viewStack = Adw.ViewStack.New();

        var viewSwitcher = Adw.ViewSwitcher.New();
        viewSwitcher.SetStack(_viewStack);
        viewSwitcher.SetPolicy(Adw.ViewSwitcherPolicy.Wide);
        header.SetTitleWidget(viewSwitcher);

        _pairButton = Gtk.Button.NewWithLabel(L.T("btn_pair"));
        _pairButton.AddCssClass("suggested-action");
        _pairButton.SetTooltipText(L.T("tray_pair"));
        _pairButton.OnClicked += (_, _) => _ = TriggerPairAsync();
        header.PackStart(_pairButton);

        _menuButton = Gtk.MenuButton.New();
        _menuButton.SetIconName("open-menu-symbolic");
        _menuButton.SetTooltipText(L.T("menu_main"));
        _menuButton.SetMenuModel(BuildPrimaryMenu());
        header.PackEnd(_menuButton);

        toolbarView.AddTopBar(header);

        // System udev rules banner (shown only when rules are missing or outdated)
        _rulesBanner = Adw.Banner.New(L.T("rules_banner_title"));
        _rulesBanner.SetButtonLabel(L.T("btn_update_rules"));
        _rulesBanner.SetRevealed(false);
        _rulesBanner.OnButtonClicked += (_, _) => _ = TriggerUpdateRulesAsync();
        toolbarView.AddTopBar(_rulesBanner);

        // Proton Wayland / PROTON_NO_STEAMINPUT compatibility disclaimer banner
        EnsureBannerCss();
        _protonRevealer = Gtk.Revealer.New();
        _protonRevealer.SetTransitionType(Gtk.RevealerTransitionType.SlideDown);
        _protonRevealer.SetRevealChild(false);

        var protonBox = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        protonBox.AddCssClass("bj-warn-banner");

        var protonIcon = Gtk.Image.NewFromIconName("dialog-warning-symbolic");
        protonIcon.AddCssClass("warning");
        protonIcon.SetValign(Gtk.Align.Center);
        protonBox.Append(protonIcon);

        var protonTextBox = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        protonTextBox.SetHexpand(true);
        protonTextBox.SetValign(Gtk.Align.Center);

        _protonBannerTitle = Gtk.Label.New(string.Empty);
        _protonBannerTitle.SetXalign(0f);
        _protonBannerTitle.SetWrap(true);
        _protonBannerTitle.AddCssClass("heading");
        protonTextBox.Append(_protonBannerTitle);

        _protonBannerBody = Gtk.Label.New(string.Empty);
        _protonBannerBody.SetXalign(0f);
        _protonBannerBody.SetWrap(true);
        _protonBannerBody.AddCssClass("caption");
        _protonBannerBody.AddCssClass("dim-label");
        protonTextBox.Append(_protonBannerBody);
        protonBox.Append(protonTextBox);

        _protonSwitchBtn = Gtk.Button.NewWithLabel(L.T("btn_switch_x360"));
        _protonSwitchBtn.AddCssClass("suggested-action");
        _protonSwitchBtn.SetValign(Gtk.Align.Center);
        _protonSwitchBtn.OnClicked += (_, _) => _ = TriggerSwitchToXbox360Async();
        protonBox.Append(_protonSwitchBtn);

        _protonDismissBtn = Gtk.Button.NewFromIconName("window-close-symbolic");
        _protonDismissBtn.AddCssClass("flat");
        _protonDismissBtn.SetTooltipText(L.T("btn_dismiss"));
        _protonDismissBtn.SetValign(Gtk.Align.Center);
        _protonDismissBtn.OnClicked += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_activeProtonWarningGame))
            {
                _dismissedProtonGames.Add(_activeProtonWarningGame);
            }
            _protonRevealer.SetRevealChild(false);
        };
        protonBox.Append(_protonDismissBtn);

        _protonRevealer.SetChild(protonBox);
        toolbarView.AddTopBar(_protonRevealer);

        // Build Pages
        var controllersPage = BuildControllersPage(
            out _outputGroup, out _globalOutputRow, out _bridgeStatusRow,
            out _emptyStatePage, out _emptyGroup, out _connectedGroup);
        var settingsPage = BuildSettingsPage(
            out _generalGroup, out _languageRow, out _closeBehaviorRow,
            out _virtualGroup, out _layoutGroup, out _audioGroup,
            out _gyroGroup, out _gyroModeRow, out _gyroTargetRow,
            out _diagGroup, out _rulesActionRow, out _rulesUpdateBtn,
            out _doctorActionRow, out _doctorSettingsBtn);
        var logsPage = BuildLogsPage(
            out _logsTitleLabel, out _logSearchEntry,
            out _logFilterAllBtn, out _logFilterInfoBtn, out _logFilterWarnBtn,
            out _logsDoctorBtn, out _logsClearBtn, out _logsCopyBtn,
            out _logTextView, out _logBuffer, out _logScrolled);

        _controllersStackPage = _viewStack.AddTitledWithIcon(controllersPage, "controllers", L.T("tab_controllers"), "input-gaming-symbolic");
        _settingsStackPage = _viewStack.AddTitledWithIcon(settingsPage, "settings", L.T("tab_settings"), "preferences-system-symbolic");
        _logsStackPage = _viewStack.AddTitledWithIcon(logsPage, "logs", L.T("tab_logs"), "utilities-terminal-symbolic");

        toolbarView.SetContent(_viewStack);
        _toastOverlay.SetChild(toolbarView);
        _window.SetContent(_toastOverlay);

        _statusHandler = status => PostToMain(() => RenderStatus(status));
        _logEntryHandler = entry => PostToMain(() => AppendFilteredLogEntry(entry));
        _logsClearedHandler = () => PostToMain(RebuildLogBuffer);
        _langChangedHandler = () => PostToMain(ApplyTranslations);
        _session.StatusChanged += _statusHandler;
        _session.LogEntryAppended += _logEntryHandler;
        _session.LogsCleared += _logsClearedHandler;
        L.LanguageChanged += _langChangedHandler;

        _window.OnCloseRequest += (_, _) => HandleCloseRequest();

        _ = InitializeBackendAsync();
    }

    public void Present() => _window.Present();

    public void ShowAndPresent()
    {
        _window.SetVisible(true);
        _window.Present();
    }

    public void TriggerPairFromOutside() => _ = TriggerPairAsync();

    private static string EscapeMarkup(string text) => GLib.Functions.MarkupEscapeText(text, -1);

    private Gio.Menu BuildPrimaryMenu()
    {
        var menu = Gio.Menu.New();
        menu.Append(L.T("btn_doctor"), "app.doctor");
        menu.Append(L.T("btn_update_rules"), "app.update-rules");
        var aboutSection = Gio.Menu.New();
        aboutSection.Append(L.T("btn_about"), "app.about");
        aboutSection.Append(L.T("btn_quit"), "app.quit");
        menu.AppendSection(null, aboutSection);
        return menu;
    }

    private bool HandleCloseRequest()
    {
        if (ForceQuit || _shuttingDown)
        {
            _onShutdownRequested();
            return false;
        }

        var behavior = (_configuredCloseBehavior ?? "ask").Trim().ToLowerInvariant();
        if (behavior == "tray")
        {
            HideToTrayOrMinimize();
            return true;
        }

        if (behavior == "quit")
        {
            ForceQuit = true;
            _onShutdownRequested();
            return false;
        }

        if (!_closeDialogOpen)
        {
            ShowCloseConfirmDialog();
        }
        return true;
    }

    private void ShowCloseConfirmDialog()
    {
        _closeDialogOpen = true;
        var dialog = Adw.AlertDialog.New(L.T("close_title"), L.T("close_body"));
        dialog.AddResponse("cancel", L.T("btn_cancel"));
        dialog.AddResponse("tray", L.T("close_btn_tray"));
        dialog.AddResponse("quit", L.T("close_btn_quit"));
        dialog.SetResponseAppearance("quit", Adw.ResponseAppearance.Destructive);
        dialog.SetDefaultResponse("tray");
        dialog.SetCloseResponse("cancel");

        var rememberCheck = Gtk.CheckButton.NewWithLabel(L.T("close_remember"));
        rememberCheck.SetHalign(Gtk.Align.Center);
        rememberCheck.SetMarginTop(6);
        dialog.SetExtraChild(rememberCheck);

        dialog.OnResponse += (dlg, args) =>
        {
            _ = dlg;
            _closeDialogOpen = false;
            var response = args.Response;
            var remember = rememberCheck.GetActive();

            if (response == "tray")
            {
                if (remember)
                {
                    _configuredCloseBehavior = "tray";
                    SyncCloseBehaviorCombo();
                    _ = _session.SetConfigAsync("CloseBehavior", "tray");
                }
                HideToTrayOrMinimize();
            }
            else if (response == "quit")
            {
                if (remember)
                {
                    _configuredCloseBehavior = "quit";
                    SyncCloseBehaviorCombo();
                    _ = _session.SetConfigAsync("CloseBehavior", "quit");
                }
                ForceQuit = true;
                _onShutdownRequested();
                _app.Quit();
            }
        };

        dialog.Present(_window);
    }

    private void HideToTrayOrMinimize()
    {
        _ensureTrayRegistered?.Invoke();
        if (_isTrayAvailable?.Invoke() != false)
        {
            _window.SetVisible(false);
        }
        else
        {
            // No active StatusNotifier tray host: minimize instead of hiding so the dock icon remains accessible.
            _window.Minimize();
        }
    }

    public void PrepareShutdown()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;

        if (_refreshTimerId != 0)
        {
            GLib.Functions.SourceRemove(_refreshTimerId);
            _refreshTimerId = 0;
        }

        _session.StatusChanged -= _statusHandler;
        _session.LogEntryAppended -= _logEntryHandler;
        _session.LogsCleared -= _logsClearedHandler;
        L.LanguageChanged -= _langChangedHandler;
    }

    private void RegisterAppActions()
    {
        var doctorAction = Gio.SimpleAction.New("doctor", null);
        doctorAction.OnActivate += (_, _) => ShowDoctorDialog();
        _app.AddAction(doctorAction);

        var rulesAction = Gio.SimpleAction.New("update-rules", null);
        rulesAction.OnActivate += (_, _) => _ = TriggerUpdateRulesAsync();
        _app.AddAction(rulesAction);

        var aboutAction = Gio.SimpleAction.New("about", null);
        aboutAction.OnActivate += (_, _) => ShowAboutDialog();
        _app.AddAction(aboutAction);

        var quitAction = Gio.SimpleAction.New("quit", null);
        quitAction.OnActivate += (_, _) =>
        {
            ForceQuit = true;
            _onShutdownRequested();
            _app.Quit();
        };
        _app.AddAction(quitAction);
        _app.SetAccelsForAction("app.quit", ["<Primary>q"]);
    }

    private Adw.PreferencesPage BuildControllersPage(
        out Adw.PreferencesGroup outputGroup,
        out Adw.ComboRow globalOutputRow,
        out Adw.ActionRow bridgeStatusRow,
        out Adw.StatusPage emptyStatePage,
        out Adw.PreferencesGroup emptyGroup,
        out Adw.PreferencesGroup connectedGroup)
    {
        var page = Adw.PreferencesPage.New();

        outputGroup = Adw.PreferencesGroup.New();
        outputGroup.SetTitle(EscapeMarkup(L.T("section_output")));
        outputGroup.SetDescription(L.T("section_output_desc"));

        globalOutputRow = Adw.ComboRow.New();
        globalOutputRow.SetTitle(L.T("label_default_output"));
        globalOutputRow.SetModel(Gtk.StringList.New(GlobalOutputModes.Select(m => L.T(m.Key)).ToArray()));
        var comboRef = globalOutputRow;
        globalOutputRow.OnNotify += (sender, args) =>
        {
            if (args.Pspec.GetName() != "selected" || _loadingConfig || _shuttingDown) return;
            var idx = (int)comboRef.GetSelected();
            if (idx >= 0 && idx < GlobalOutputModes.Length)
            {
                var mode = GlobalOutputModes[idx].Tag;
                _ = Task.Run(async () =>
                {
                    await _session.SetConfigAsync("OutputMode", mode).ConfigureAwait(false);
                    _lastCardsSignature = string.Empty;
                    await _session.RefreshStatusAsync().ConfigureAwait(false);
                });
            }
        };
        outputGroup.Add(globalOutputRow);

        bridgeStatusRow = Adw.ActionRow.New();
        bridgeStatusRow.SetTitle(L.T("label_bridge_status"));
        bridgeStatusRow.SetSubtitle(L.T("label_starting"));
        outputGroup.Add(bridgeStatusRow);

        page.Add(outputGroup);

        connectedGroup = Adw.PreferencesGroup.New();
        connectedGroup.SetTitle(EscapeMarkup(L.T("label_connected")));
        connectedGroup.SetDescription(ControllerDisplayItem.FormatPlayerCount(0, 0));
        connectedGroup.SetVisible(false);
        page.Add(connectedGroup);

        emptyStatePage = Adw.StatusPage.New();
        emptyStatePage.SetIconName("input-gaming-symbolic");
        emptyStatePage.SetTitle(L.T("empty_title"));
        emptyStatePage.SetDescription(L.T("empty_desc"));
        emptyGroup = Adw.PreferencesGroup.New();
        emptyGroup.Add(emptyStatePage);
        page.Add(emptyGroup);

        return page;
    }

    private Adw.PreferencesPage BuildSettingsPage(
        out Adw.PreferencesGroup generalGroup,
        out Adw.ComboRow languageRow,
        out Adw.ComboRow closeBehaviorRow,
        out Adw.PreferencesGroup virtualGroup,
        out Adw.PreferencesGroup layoutGroup,
        out Adw.PreferencesGroup audioGroup,
        out Adw.PreferencesGroup gyroGroup,
        out Adw.ComboRow gyroModeRow,
        out Adw.ComboRow gyroTargetRow,
        out Adw.PreferencesGroup diagGroup,
        out Adw.ActionRow rulesActionRow,
        out Gtk.Button rulesUpdateBtn,
        out Adw.ActionRow doctorActionRow,
        out Gtk.Button doctorSettingsBtn)
    {
        var page = Adw.PreferencesPage.New();

        generalGroup = Adw.PreferencesGroup.New();
        generalGroup.SetTitle(EscapeMarkup(L.T("set_group_general")));

        languageRow = Adw.ComboRow.New();
        languageRow.SetTitle(L.T("set_language"));
        languageRow.SetSubtitle(L.T("set_language_sub"));
        languageRow.SetModel(Gtk.StringList.New(L.SupportedLanguages.Select(l => l.NativeName).ToArray()));
        var langRef = languageRow;
        languageRow.OnNotify += (sender, args) =>
        {
            if (args.Pspec.GetName() != "selected" || _loadingConfig || _shuttingDown) return;
            var idx = (int)langRef.GetSelected();
            if (idx >= 0 && idx < L.SupportedLanguages.Count)
            {
                var code = L.SupportedLanguages[idx].Code;
                L.SetLanguage(code);
                _ = _session.SetConfigAsync("Language", code);
            }
        };
        generalGroup.Add(languageRow);

        closeBehaviorRow = Adw.ComboRow.New();
        closeBehaviorRow.SetTitle(L.T("set_close_behavior"));
        closeBehaviorRow.SetSubtitle(L.T("set_close_behavior_sub"));
        closeBehaviorRow.SetModel(Gtk.StringList.New(CloseBehaviorOptions.Select(o => L.T(o.Key)).ToArray()));
        var closeRef = closeBehaviorRow;
        closeBehaviorRow.OnNotify += (sender, args) =>
        {
            if (args.Pspec.GetName() != "selected" || _loadingConfig || _shuttingDown) return;
            var idx = (int)closeRef.GetSelected();
            if (idx >= 0 && idx < CloseBehaviorOptions.Length)
            {
                _configuredCloseBehavior = CloseBehaviorOptions[idx].Value;
                _ = _session.SetConfigAsync("CloseBehavior", _configuredCloseBehavior);
            }
        };
        generalGroup.Add(closeBehaviorRow);
        page.Add(generalGroup);

        virtualGroup = Adw.PreferencesGroup.New();
        virtualGroup.SetTitle(EscapeMarkup(L.T("set_group_virtual")));
        virtualGroup.Add(CreateSwitchRow("UseHidHide", "set_hide_phys", "set_hide_phys_sub"));
        virtualGroup.Add(CreateSwitchRow("MotionServer", "set_motion", "set_motion_sub"));
        virtualGroup.Add(CreateSwitchRow("EnableRumble", "set_rumble", "set_rumble_sub"));
        virtualGroup.Add(CreateSwitchRow("AutoDiscoverSwitch2Ble", "set_ble_auto_discover", "set_ble_auto_discover_sub"));
        page.Add(virtualGroup);

        layoutGroup = Adw.PreferencesGroup.New();
        layoutGroup.SetTitle(EscapeMarkup(L.T("set_group_layout")));
        layoutGroup.Add(CreateSwitchRow("SwapAB", "set_swap_ab", "set_swap_ab_sub"));
        layoutGroup.Add(CreateSwitchRow("SwapXY", "set_swap_xy", "set_swap_xy_sub"));
        page.Add(layoutGroup);

        audioGroup = Adw.PreferencesGroup.New();
        audioGroup.SetTitle(EscapeMarkup(L.T("set_group_audio")));
        audioGroup.Add(CreateSwitchRow("EnablePro2Audio", "set_pro2_audio", "set_pro2_audio_sub"));
        audioGroup.Add(CreateSwitchRow("Pro2AudioMirror", "set_pro2_mirror", "set_pro2_mirror_sub"));
        audioGroup.Add(CreateSwitchRow("EnablePro2UsbMic", "set_pro2_mic", "set_pro2_mic_sub"));
        audioGroup.Add(CreateSwitchRow("AutoSwitchPro2UsbMic", "set_auto_mic", "set_auto_mic_sub"));
        page.Add(audioGroup);

        gyroGroup = Adw.PreferencesGroup.New();
        gyroGroup.SetTitle(EscapeMarkup(L.T("set_group_gyro")));
        gyroModeRow = Adw.ComboRow.New();
        gyroModeRow.SetTitle(L.T("set_gyro_mode"));
        gyroModeRow.SetModel(Gtk.StringList.New(GyroModes.Select(g => L.T(g.Key)).ToArray()));
        var gyroRef = gyroModeRow;
        gyroModeRow.OnNotify += (sender, args) =>
        {
            if (args.Pspec.GetName() != "selected" || _loadingConfig || _shuttingDown) return;
            var idx = (int)gyroRef.GetSelected();
            if (idx >= 0 && idx < GyroModes.Length)
            {
                var modeVal = GyroModes[idx].Value;
                _ = _session.SetConfigAsync("GyroToJoyOrMouse", modeVal);
            }
        };
        gyroGroup.Add(gyroModeRow);

        gyroTargetRow = Adw.ComboRow.New();
        gyroTargetRow.SetTitle(L.T("set_gyro_target"));
        gyroTargetRow.SetSubtitle(L.T("set_gyro_target_sub"));
        gyroTargetRow.SetModel(Gtk.StringList.New([L.T("set_gyro_all")]));
        var targetRef = gyroTargetRow;
        gyroTargetRow.OnNotify += (sender, args) =>
        {
            if (args.Pspec.GetName() != "selected" || _loadingConfig || _shuttingDown) return;
            var idx = (int)targetRef.GetSelected();
            if (idx >= 0 && idx < _gyroTargetValues.Count)
            {
                _configuredGyroTarget = _gyroTargetValues[idx];
                _ = _session.SetConfigAsync("GyroTarget", _configuredGyroTarget);
            }
        };
        gyroGroup.Add(gyroTargetRow);
        gyroGroup.Add(CreateSwitchRow("EnableJoycon2OpticalMouse", "set_optical_mouse", "set_optical_mouse_sub"));
        page.Add(gyroGroup);

        diagGroup = Adw.PreferencesGroup.New();
        diagGroup.SetTitle(EscapeMarkup(L.T("set_group_diag")));

        rulesActionRow = Adw.ActionRow.New();
        rulesActionRow.SetTitle(L.T("set_udev_rules"));
        rulesActionRow.SetSubtitle(L.T("set_udev_rules_sub"));
        rulesUpdateBtn = Gtk.Button.NewWithLabel(L.T("btn_update_rules"));
        rulesUpdateBtn.SetValign(Gtk.Align.Center);
        rulesUpdateBtn.OnClicked += (_, _) => _ = TriggerUpdateRulesAsync();
        rulesActionRow.AddSuffix(rulesUpdateBtn);
        diagGroup.Add(rulesActionRow);

        doctorActionRow = Adw.ActionRow.New();
        doctorActionRow.SetTitle(L.T("set_doctor_title"));
        doctorActionRow.SetSubtitle(L.T("set_doctor_sub"));
        doctorSettingsBtn = Gtk.Button.NewWithLabel(L.T("btn_doctor"));
        doctorSettingsBtn.SetValign(Gtk.Align.Center);
        doctorSettingsBtn.OnClicked += (_, _) => ShowDoctorDialog();
        doctorActionRow.AddSuffix(doctorSettingsBtn);
        diagGroup.Add(doctorActionRow);

        page.Add(diagGroup);
        return page;
    }

    private Adw.SwitchRow CreateSwitchRow(string configKey, string titleKey, string subtitleKey)
    {
        var row = Adw.SwitchRow.New();
        row.SetTitle(L.T(titleKey));
        row.SetSubtitle(L.T(subtitleKey));
        row.OnNotify += (sender, args) =>
        {
            if (args.Pspec.GetName() != "active" || _loadingConfig || _shuttingDown) return;
            var val = row.GetActive() ? "true" : "false";
            _ = _session.SetConfigAsync(configKey, val);
        };
        _switchRows[configKey] = (row, titleKey, subtitleKey);
        return row;
    }

    private Gtk.Widget BuildLogsPage(
        out Gtk.Label titleLabel,
        out Gtk.SearchEntry searchEntry,
        out Gtk.ToggleButton filterAllBtn,
        out Gtk.ToggleButton filterInfoBtn,
        out Gtk.ToggleButton filterWarnBtn,
        out Gtk.Button doctorBtn,
        out Gtk.Button clearBtn,
        out Gtk.Button copyBtn,
        out Gtk.TextView textView,
        out Gtk.TextBuffer buffer,
        out Gtk.ScrolledWindow scrolled)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        box.SetMarginTop(14);
        box.SetMarginBottom(14);
        box.SetMarginStart(16);
        box.SetMarginEnd(16);

        var headerRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        titleLabel = Gtk.Label.New(L.T("tab_logs"));
        titleLabel.AddCssClass("title-4");
        titleLabel.SetHalign(Gtk.Align.Start);
        titleLabel.SetHexpand(true);
        headerRow.Append(titleLabel);

        doctorBtn = Gtk.Button.NewWithLabel(L.T("btn_doctor"));
        doctorBtn.OnClicked += (_, _) => ShowDoctorDialog();
        headerRow.Append(doctorBtn);

        clearBtn = Gtk.Button.NewWithLabel(L.T("btn_clear"));
        clearBtn.OnClicked += (_, _) => _session.ClearLogs();
        headerRow.Append(clearBtn);

        copyBtn = Gtk.Button.NewWithLabel(L.T("btn_copy_logs"));
        copyBtn.AddCssClass("suggested-action");
        copyBtn.OnClicked += (_, _) =>
        {
            var clipboard = Gdk.Display.GetDefault()?.GetClipboard();
            clipboard?.SetText(_session.LogsText);
            ShowToast(L.T("toast_logs_copied"));
        };
        headerRow.Append(copyBtn);
        box.Append(headerRow);

        var filterRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        searchEntry = Gtk.SearchEntry.New();
        searchEntry.SetPlaceholderText(L.T("log_search_placeholder"));
        searchEntry.SetHexpand(true);
        var searchRef = searchEntry;
        searchEntry.OnSearchChanged += (_, _) =>
        {
            _logSearchQuery = searchRef.GetText() ?? string.Empty;
            RebuildLogBuffer();
        };
        filterRow.Append(searchEntry);

        var segBox = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        segBox.AddCssClass("linked");
        filterAllBtn = Gtk.ToggleButton.NewWithLabel(L.T("log_filter_all"));
        filterAllBtn.SetActive(true);
        filterInfoBtn = Gtk.ToggleButton.NewWithLabel(L.T("log_filter_info"));
        filterInfoBtn.SetGroup(filterAllBtn);
        filterWarnBtn = Gtk.ToggleButton.NewWithLabel(L.T("log_filter_warn"));
        filterWarnBtn.SetGroup(filterAllBtn);

        var allRef = filterAllBtn;
        var infoRef = filterInfoBtn;
        var warnRef = filterWarnBtn;
        allRef.OnToggled += (_, _) => { if (allRef.GetActive()) { _logLevelFilter = "all"; RebuildLogBuffer(); } };
        infoRef.OnToggled += (_, _) => { if (infoRef.GetActive()) { _logLevelFilter = "info"; RebuildLogBuffer(); } };
        warnRef.OnToggled += (_, _) => { if (warnRef.GetActive()) { _logLevelFilter = "warn"; RebuildLogBuffer(); } };

        segBox.Append(filterAllBtn);
        segBox.Append(filterInfoBtn);
        segBox.Append(filterWarnBtn);
        filterRow.Append(segBox);
        box.Append(filterRow);

        var tagTable = Gtk.TextTagTable.New();
        _tagTs = Gtk.TextTag.New("log-ts");
        _tagTs.Foreground = "#7f8c9f";
        tagTable.Add(_tagTs);
        _tagInfo = Gtk.TextTag.New("log-info");
        _tagInfo.Foreground = "#3584e4";
        tagTable.Add(_tagInfo);
        _tagWarn = Gtk.TextTag.New("log-warn");
        _tagWarn.Foreground = "#e5a50a";
        tagTable.Add(_tagWarn);
        _tagErr = Gtk.TextTag.New("log-err");
        _tagErr.Foreground = "#e01b24";
        tagTable.Add(_tagErr);
        _tagDbg = Gtk.TextTag.New("log-dbg");
        _tagDbg.Foreground = "#8b949e";
        tagTable.Add(_tagDbg);
        buffer = Gtk.TextBuffer.New(tagTable);

        textView = Gtk.TextView.NewWithBuffer(buffer);
        textView.SetEditable(false);
        textView.SetCursorVisible(false);
        textView.SetMonospace(true);
        textView.SetWrapMode(Gtk.WrapMode.WordChar);
        textView.SetTopMargin(10);
        textView.SetBottomMargin(10);
        textView.SetLeftMargin(12);
        textView.SetRightMargin(12);

        scrolled = Gtk.ScrolledWindow.New();
        scrolled.SetVexpand(true);
        scrolled.SetHexpand(true);
        scrolled.AddCssClass("card");
        scrolled.SetChild(textView);
        box.Append(scrolled);

        return box;
    }

    private async Task InitializeBackendAsync()
    {
        await _session.InitializeAsync().ConfigureAwait(false);
        await LoadConfigIntoUiAsync().ConfigureAwait(false);

        PostToMain(() =>
        {
            if (_shuttingDown) return;
            RebuildLogBuffer();

            if (_session.LastStatus != null)
            {
                RenderStatus(_session.LastStatus);
            }

            _refreshTimerId = GLib.Functions.TimeoutAdd(0, 1200, () =>
            {
                if (_shuttingDown) return false;
                _ = _session.RefreshStatusAsync();
                return true;
            });
        });
    }

    private async Task LoadConfigIntoUiAsync()
    {
        IReadOnlyDictionary<string, string>? cfg = null;
        try
        {
            cfg = await _session.GetConfigAsync().ConfigureAwait(false);
        }
        catch
        {
            return;
        }

        if (cfg == null) return;

        PostToMain(() =>
        {
            if (_shuttingDown) return;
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

                var modeTag = outputMode.ToConfigString();
                for (var i = 0; i < GlobalOutputModes.Length; i++)
                {
                    if (string.Equals(GlobalOutputModes[i].Tag, modeTag, StringComparison.OrdinalIgnoreCase))
                    {
                        _globalOutputRow.SetSelected((uint)i);
                        break;
                    }
                }

                foreach (var (key, entry) in _switchRows)
                {
                    var isSet = cfg.TryGetValue(key, out _);
                    entry.Row.SetActive(isSet
                        ? IsTrue(key)
                        : string.Equals(key, "AutoDiscoverSwitch2Ble", StringComparison.OrdinalIgnoreCase));
                }

                var langCode = cfg.TryGetValue("Language", out var lc) && !string.IsNullOrWhiteSpace(lc) ? lc : "auto";
                L.SetLanguage(langCode);
                for (var i = 0; i < L.SupportedLanguages.Count; i++)
                {
                    if (string.Equals(L.SupportedLanguages[i].Code, langCode, StringComparison.OrdinalIgnoreCase))
                    {
                        _languageRow.SetSelected((uint)i);
                        break;
                    }
                }

                _configuredCloseBehavior = cfg.TryGetValue("CloseBehavior", out var cb) && !string.IsNullOrWhiteSpace(cb) ? cb : "ask";
                SyncCloseBehaviorCombo();

                var gyro = cfg.TryGetValue("GyroToJoyOrMouse", out var gv) ? gv : "none";
                for (var i = 0; i < GyroModes.Length; i++)
                {
                    if (string.Equals(GyroModes[i].Value, gyro, StringComparison.OrdinalIgnoreCase))
                    {
                        _gyroModeRow.SetSelected((uint)i);
                        break;
                    }
                }

                _configuredGyroTarget = cfg.TryGetValue("GyroTarget", out var gt) && !string.IsNullOrWhiteSpace(gt) ? gt : "p1";
                _lastGyroTargetSig = string.Empty;
                if (_session.LastStatus != null)
                {
                    RefreshGyroTargetOptions(_session.LastStatus.Controllers);
                }
            }
            finally
            {
                _loadingConfig = false;
            }
        });
    }

    private void SyncCloseBehaviorCombo()
    {
        var prev = _loadingConfig;
        _loadingConfig = true;
        try
        {
            for (var i = 0; i < CloseBehaviorOptions.Length; i++)
            {
                if (string.Equals(CloseBehaviorOptions[i].Value, _configuredCloseBehavior, StringComparison.OrdinalIgnoreCase))
                {
                    _closeBehaviorRow.SetSelected((uint)i);
                    break;
                }
            }
        }
        finally
        {
            _loadingConfig = prev;
        }
    }

    private void ApplyTranslations()
    {
        if (_shuttingDown) return;
        var prev = _loadingConfig;
        _loadingConfig = true;
        try
        {
            _pairButton.SetLabel(_pairing ? L.T("btn_pair_scanning") : L.T("btn_pair"));
            _pairButton.SetTooltipText(L.T("tray_pair"));
            _menuButton.SetTooltipText(L.T("menu_main"));
            _menuButton.SetMenuModel(BuildPrimaryMenu());

            _rulesBanner.SetTitle(L.T("rules_banner_title"));
            _rulesBanner.SetButtonLabel(L.T("btn_update_rules"));
            _protonSwitchBtn.SetLabel(L.T("btn_switch_x360"));
            _protonDismissBtn.SetTooltipText(L.T("btn_dismiss"));

            _controllersStackPage.SetTitle(L.T("tab_controllers"));
            _settingsStackPage.SetTitle(L.T("tab_settings"));
            _logsStackPage.SetTitle(L.T("tab_logs"));

            _outputGroup.SetTitle(EscapeMarkup(L.T("section_output")));
            _outputGroup.SetDescription(L.T("section_output_desc"));
            _globalOutputRow.SetTitle(L.T("label_default_output"));
            var outSel = _globalOutputRow.GetSelected();
            _globalOutputRow.SetModel(Gtk.StringList.New(GlobalOutputModes.Select(m => L.T(m.Key)).ToArray()));
            _globalOutputRow.SetSelected(outSel);
            _bridgeStatusRow.SetTitle(L.T("label_bridge_status"));
            _connectedGroup.SetTitle(EscapeMarkup(L.T("label_connected")));
            _emptyStatePage.SetTitle(L.T("empty_title"));
            _emptyStatePage.SetDescription(L.T("empty_desc"));

            _generalGroup.SetTitle(EscapeMarkup(L.T("set_group_general")));
            _languageRow.SetTitle(L.T("set_language"));
            _languageRow.SetSubtitle(L.T("set_language_sub"));
            _closeBehaviorRow.SetTitle(L.T("set_close_behavior"));
            _closeBehaviorRow.SetSubtitle(L.T("set_close_behavior_sub"));
            var closeSel = _closeBehaviorRow.GetSelected();
            _closeBehaviorRow.SetModel(Gtk.StringList.New(CloseBehaviorOptions.Select(o => L.T(o.Key)).ToArray()));
            _closeBehaviorRow.SetSelected(closeSel);

            _virtualGroup.SetTitle(EscapeMarkup(L.T("set_group_virtual")));
            _layoutGroup.SetTitle(EscapeMarkup(L.T("set_group_layout")));
            _audioGroup.SetTitle(EscapeMarkup(L.T("set_group_audio")));
            _gyroGroup.SetTitle(EscapeMarkup(L.T("set_group_gyro")));
            _diagGroup.SetTitle(EscapeMarkup(L.T("set_group_diag")));

            foreach (var (_, entry) in _switchRows)
            {
                entry.Row.SetTitle(L.T(entry.TitleKey));
                entry.Row.SetSubtitle(L.T(entry.SubKey));
            }

            _gyroModeRow.SetTitle(L.T("set_gyro_mode"));
            var gyroSel = _gyroModeRow.GetSelected();
            _gyroModeRow.SetModel(Gtk.StringList.New(GyroModes.Select(g => L.T(g.Key)).ToArray()));
            _gyroModeRow.SetSelected(gyroSel);

            _gyroTargetRow.SetTitle(L.T("set_gyro_target"));
            _gyroTargetRow.SetSubtitle(L.T("set_gyro_target_sub"));

            _rulesActionRow.SetTitle(L.T("set_udev_rules"));
            _rulesActionRow.SetSubtitle(L.T("set_udev_rules_sub"));
            _rulesUpdateBtn.SetLabel(L.T("btn_update_rules"));
            _doctorActionRow.SetTitle(L.T("set_doctor_title"));
            _doctorActionRow.SetSubtitle(L.T("set_doctor_sub"));
            _doctorSettingsBtn.SetLabel(L.T("btn_doctor"));

            _logsTitleLabel.SetText(L.T("tab_logs"));
            _logSearchEntry.SetPlaceholderText(L.T("log_search_placeholder"));
            _logFilterAllBtn.SetLabel(L.T("log_filter_all"));
            _logFilterInfoBtn.SetLabel(L.T("log_filter_info"));
            _logFilterWarnBtn.SetLabel(L.T("log_filter_warn"));
            _logsDoctorBtn.SetLabel(L.T("btn_doctor"));
            _logsClearBtn.SetLabel(L.T("btn_clear"));
            _logsCopyBtn.SetLabel(L.T("btn_copy_logs"));

            _lastGyroTargetSig = string.Empty;
            _lastCardsSignature = string.Empty;
            if (_session.LastStatus != null)
            {
                RenderStatus(_session.LastStatus);
            }
        }
        finally
        {
            _loadingConfig = prev;
        }
    }

    private void RenderStatus(EngineStatusSnapshot status)
    {
        if (_shuttingDown) return;

        var dsuText = status.MotionServerRunning ? $"DSU {status.MotionServerEndpoint}" : "DSU OFF";
        var btText = status.BluetoothAdapterAvailable ? $"BT {status.BluetoothAdapterMac}" : "USB-C only (no BT)";
        _bridgeStatusRow.SetSubtitle($"{_session.ModeLabel} · {status.Version} · {dsuText} · {btText}");

        _rulesBanner.SetRevealed(!status.SystemRulesUpToDate);
        if (!status.SystemRulesUpToDate && !string.IsNullOrWhiteSpace(status.SystemRulesSummary))
        {
            _rulesBanner.SetTitle(status.SystemRulesSummary);
        }

        UpdateProtonCompatBanner(status);

        var groups = ControllerDisplayGroup.Group(status.Controllers);
        var count = status.Controllers.Count;
        var hasControllers = groups.Count > 0;
        _connectedGroup.SetVisible(hasControllers);
        _connectedGroup.SetDescription(ControllerDisplayItem.FormatPlayerCount(groups.Count, count));
        _emptyGroup.SetVisible(!hasControllers);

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
            foreach (var old in _controllerRows)
            {
                _connectedGroup.Remove(old);
            }
            _controllerRows.Clear();

            foreach (var item in groups)
            {
                var row = BuildControllerRow(item);
                _connectedGroup.Add(row);
                _controllerRows.Add(row);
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
        if (sig == _lastGyroTargetSig)
        {
            return;
        }
        _lastGyroTargetSig = sig;

        var prevLoading = _loadingConfig;
        _loadingConfig = true;
        try
        {
            var labels = new List<string> { L.T("set_gyro_p1"), L.T("set_gyro_all") };
            _gyroTargetValues.Clear();
            _gyroTargetValues.Add("p1");
            _gyroTargetValues.Add("all");

            uint selIdx = string.Equals(_configuredGyroTarget, "all", StringComparison.OrdinalIgnoreCase) ? 1u : 0u;
            foreach (var c in controllers.OrderBy(x => x.PlayerNumber).ThenBy(x => x.PadId))
            {
                labels.Add($"P{c.PlayerNumber} · {c.Name} ({c.SerialOrMac})");
                _gyroTargetValues.Add(c.SerialOrMac);
                if (string.Equals(c.SerialOrMac, _configuredGyroTarget, StringComparison.OrdinalIgnoreCase))
                {
                    selIdx = (uint)(_gyroTargetValues.Count - 1);
                }
            }

            _gyroTargetRow.SetModel(Gtk.StringList.New(labels.ToArray()));
            _gyroTargetRow.SetSelected(selIdx);
        }
        finally
        {
            _loadingConfig = prevLoading;
        }
    }

    private Adw.ExpanderRow BuildControllerRow(ControllerDisplayItem item)
    {
        var c = item.Primary;
        var expander = Adw.ExpanderRow.New();
        expander.SetTitle($"P{item.PlayerNumber} · {item.Title}");

        var extras = new List<string> { c.Transport, item.BatterySummary };
        if (!item.IsPair) extras.Add(c.SerialOrMac);
        if (c.HeadsetConnected || (item.Secondary?.HeadsetConnected ?? false)) extras.Add(L.T("label_headset"));
        expander.SetSubtitle(string.Join(" · ", extras));

        var expandedKey = c.Path;
        expander.SetExpanded(_expandedKeys.Contains(expandedKey));
        expander.OnNotify += (_, args) =>
        {
            if (args.Pspec.GetName() != "expanded" || _buildingCards || _shuttingDown) return;
            if (expander.GetExpanded()) _expandedKeys.Add(expandedKey);
            else _expandedKeys.Remove(expandedKey);
        };

        var icon = LoadControllerTexture(item);
        if (icon != null)
        {
            var img = Gtk.Image.NewFromPaintable(icon);
            img.SetPixelSize(item.IsPair ? 48 : 40);
            img.SetValign(Gtk.Align.Center);
            expander.AddPrefix(img);
        }

        var modeBadge = Gtk.Label.New(FormatModeChip(c.EffectiveOutputMode, c.OutputModeOverride != null));
        modeBadge.AddCssClass("caption");
        modeBadge.AddCssClass("accent");
        modeBadge.SetValign(Gtk.Align.Center);
        modeBadge.SetMarginEnd(4);
        expander.AddSuffix(modeBadge);

        var locateBtn = Gtk.Button.NewWithLabel(L.T("btn_locate"));
        locateBtn.AddCssClass("flat");
        locateBtn.SetValign(Gtk.Align.Center);
        locateBtn.OnClicked += (_, _) =>
        {
            _ = _session.RunActionAsync("locate", c.Path);
            if (item.Secondary != null)
            {
                _ = _session.RunActionAsync("locate", item.Secondary.Path);
            }
        };
        expander.AddSuffix(locateBtn);

        if (c.IsJoycon)
        {
            var joinBtn = Gtk.Button.NewWithLabel(item.IsPair || c.IsJoined ? L.T("btn_split") : L.T("btn_join"));
            joinBtn.AddCssClass("flat");
            joinBtn.SetValign(Gtk.Align.Center);
            joinBtn.OnClicked += (_, _) => _ = _session.RunActionAsync("join", c.Path);
            expander.AddSuffix(joinBtn);
        }

        var dcBtn = Gtk.Button.NewFromIconName("window-close-symbolic");
        dcBtn.AddCssClass("flat");
        dcBtn.SetTooltipText(L.T("btn_disconnect"));
        dcBtn.SetValign(Gtk.Align.Center);
        dcBtn.OnClicked += (_, _) =>
        {
            _ = _session.RunActionAsync("disconnect", c.Path);
            if (item.Secondary != null)
            {
                _ = _session.RunActionAsync("disconnect", item.Secondary.Path);
            }
        };
        expander.AddSuffix(dcBtn);

        var modeRow = Adw.ComboRow.New();
        modeRow.SetTitle(item.IsPair ? L.T("label_pair_mode") : L.T("label_output_mode"));
        if (item.IsPair)
        {
            modeRow.SetSubtitle(L.T("label_pair_mode_sub"));
        }
        modeRow.SetModel(Gtk.StringList.New(PerControllerOutputModes.Select(m => L.T(m.Key)).ToArray()));

        var selectedTag = string.IsNullOrWhiteSpace(c.OutputModeOverride) ? "default" : c.OutputModeOverride.ToLowerInvariant();
        uint selIdx = 0;
        for (var i = 0; i < PerControllerOutputModes.Length; i++)
        {
            if (string.Equals(PerControllerOutputModes[i].Tag, selectedTag, StringComparison.OrdinalIgnoreCase))
            {
                selIdx = (uint)i;
                break;
            }
        }
        modeRow.SetSelected(selIdx);

        var path = c.Path;
        modeRow.OnNotify += (sender, args) =>
        {
            if (args.Pspec.GetName() != "selected" || _buildingCards || _shuttingDown) return;
            var idx = (int)modeRow.GetSelected();
            if (idx >= 0 && idx < PerControllerOutputModes.Length)
            {
                var modeTag = PerControllerOutputModes[idx].Tag;
                _ = Task.Run(async () =>
                {
                    _lastCardsSignature = string.Empty;
                    await _session.SetControllerModeAsync(path, modeTag).ConfigureAwait(false);
                });
            }
        };

        expander.AddRow(modeRow);

        var gyroOverrideRow = Adw.ComboRow.New();
        gyroOverrideRow.SetTitle(L.T("label_gyro_override"));
        gyroOverrideRow.SetModel(Gtk.StringList.New(PerControllerGyroModes.Select(m => L.T(m.Key)).ToArray()));
        var gyroSelTag = string.IsNullOrWhiteSpace(c.GyroModeOverride) ? "default" : c.GyroModeOverride.ToLowerInvariant();
        uint gyroSelIdx = 0;
        for (var i = 0; i < PerControllerGyroModes.Length; i++)
        {
            if (string.Equals(PerControllerGyroModes[i].Value, gyroSelTag, StringComparison.OrdinalIgnoreCase))
            {
                gyroSelIdx = (uint)i;
                break;
            }
        }
        gyroOverrideRow.SetSelected(gyroSelIdx);
        gyroOverrideRow.OnNotify += (sender, args) =>
        {
            if (args.Pspec.GetName() != "selected" || _buildingCards || _shuttingDown) return;
            var idx = (int)gyroOverrideRow.GetSelected();
            if (idx >= 0 && idx < PerControllerGyroModes.Length)
            {
                var tag = PerControllerGyroModes[idx].Value;
                _ = Task.Run(async () =>
                {
                    _lastCardsSignature = string.Empty;
                    await _session.SetControllerGyroModeAsync(path, tag).ConfigureAwait(false);
                });
            }
        };
        expander.AddRow(gyroOverrideRow);

        if (c.Type.Contains("Joycon2", StringComparison.OrdinalIgnoreCase))
        {
            var optMouseRow = Adw.ComboRow.New();
            optMouseRow.SetTitle(L.T("label_optical_mouse_override"));
            optMouseRow.SetModel(Gtk.StringList.New(PerControllerOpticalOptions.Select(m => L.T(m.Key)).ToArray()));
            var optTag = c.OpticalMouseOverride.HasValue ? (c.OpticalMouseOverride.Value ? "true" : "false") : "default";
            uint optSelIdx = 0;
            for (var i = 0; i < PerControllerOpticalOptions.Length; i++)
            {
                if (string.Equals(PerControllerOpticalOptions[i].Value, optTag, StringComparison.OrdinalIgnoreCase))
                {
                    optSelIdx = (uint)i;
                    break;
                }
            }
            optMouseRow.SetSelected(optSelIdx);
            optMouseRow.OnNotify += (sender, args) =>
            {
                if (args.Pspec.GetName() != "selected" || _buildingCards || _shuttingDown) return;
                var idx = (int)optMouseRow.GetSelected();
                if (idx >= 0 && idx < PerControllerOpticalOptions.Length)
                {
                    var tag = PerControllerOpticalOptions[idx].Value;
                    _ = Task.Run(async () =>
                    {
                        _lastCardsSignature = string.Empty;
                        await _session.SetControllerOpticalMouseAsync(path, tag).ConfigureAwait(false);
                    });
                }
            };
            expander.AddRow(optMouseRow);
        }

        if (item.IsPair && item.Secondary != null)
        {
            expander.AddRow(BuildHalfDetailRow(L.T("label_left_half"), item.Primary, L.T("btn_locate_l")));
            expander.AddRow(BuildHalfDetailRow(L.T("label_right_half"), item.Secondary, L.T("btn_locate_r")));
        }

        return expander;
    }

    private Adw.ActionRow BuildHalfDetailRow(string title, ControllerSnapshot half, string locateLabel)
    {
        var row = Adw.ActionRow.New();
        row.SetTitle(title);
        var bat = ControllerDisplayItem.FormatBattery(half);
        row.SetSubtitle($"{half.Transport} · {bat} · {half.SerialOrMac}");
        var btn = Gtk.Button.NewWithLabel(locateLabel);
        btn.AddCssClass("flat");
        btn.SetValign(Gtk.Align.Center);
        var p = half.Path;
        btn.OnClicked += (_, _) => _ = _session.RunActionAsync("locate", p);
        row.AddSuffix(btn);
        return row;
    }

    private static string FormatModeChip(string mode, bool isOverride)
    {
        var label = L.ModeShortLabel(mode);
        return isOverride ? $"{label}*" : label;
    }

    private Gdk.Texture? LoadControllerTexture(ControllerDisplayItem item)
    {
        var l = item.Primary;
        var r = item.Secondary;
        var cacheKey = r != null
            ? $"pair:{l.Type}:{l.BodyColorHex}:{l.ButtonColorHex}:{l.AccentColorHex}:{l.Charging}|{r.Type}:{r.BodyColorHex}:{r.ButtonColorHex}:{r.AccentColorHex}:{r.Charging}"
            : $"single:{l.Type}:{l.BodyColorHex}:{l.ButtonColorHex}:{l.AccentColorHex}:{l.Charging}";

        if (_iconCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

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

            using var bytes = GLib.Bytes.New(rgba);
            var texture = Gdk.MemoryTexture.New(width, height, Gdk.MemoryFormat.R8g8b8a8, bytes, (nuint)(width * 4));
            _iconCache[cacheKey] = texture;
            return texture;
        }
        catch
        {
            _iconCache[cacheKey] = null;
            return null;
        }
    }

    private async Task TriggerPairAsync()
    {
        if (_pairing || _shuttingDown) return;
        _pairing = true;
        PostToMain(() =>
        {
            _pairButton.SetSensitive(false);
            _pairButton.SetLabel(L.T("btn_pair_scanning"));
        });

        try
        {
            var paired = await _session.PairSwitch2Async(15).ConfigureAwait(false);
            PostToMain(() =>
            {
                ShowToast(string.IsNullOrEmpty(paired)
                    ? L.T("toast_no_pair")
                    : L.F("toast_paired", paired));
            });
        }
        catch (Exception ex)
        {
            PostToMain(() => ShowToast($"BLE pairing error: {ex.Message}"));
        }
        finally
        {
            _pairing = false;
            PostToMain(() =>
            {
                _pairButton.SetSensitive(true);
                _pairButton.SetLabel(L.T("btn_pair"));
            });
        }
    }

    private async Task TriggerUpdateRulesAsync()
    {
        PostToMain(() => _rulesBanner.SetButtonLabel(L.T("btn_updating")));
        var (ok, message) = await _session.UpdateSystemRulesAsync().ConfigureAwait(false);
        PostToMain(() =>
        {
            _rulesBanner.SetButtonLabel(L.T("btn_update_rules"));
            _lastCardsSignature = string.Empty;
            ShowToast(ok ? L.T("toast_rules_updated") : message);
        });
    }

    private void UpdateProtonCompatBanner(EngineStatusSnapshot status)
    {
        _activeProtonWarningGame = status.ProtonCompatWarningGame;
        var shouldShow = !string.IsNullOrWhiteSpace(status.ProtonCompatWarningGame)
            && !_dismissedProtonGames.Contains(status.ProtonCompatWarningGame);

        if (shouldShow)
        {
            var modeLabel = ControllerDisplayItem.FormatModeList(status.ProtonCompatWarningMode);
            _protonBannerTitle.SetText(L.F("proton_banner_title", status.ProtonCompatWarningGame!));
            _protonBannerBody.SetText(L.F("proton_banner_body", modeLabel));
        }

        _protonRevealer.SetRevealChild(shouldShow);
    }

    private async Task TriggerSwitchToXbox360Async()
    {
        await _session.SetConfigAsync("OutputMode", "xbox360").ConfigureAwait(false);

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
                    await _session.SetControllerModeAsync(c.Path, "default").ConfigureAwait(false);
                }
            }
        }

        PostToMain(() =>
        {
            var prev = _loadingConfig;
            _loadingConfig = true;
            try
            {
                _globalOutputRow.SetSelected(0);
            }
            finally
            {
                _loadingConfig = prev;
            }
            _lastCardsSignature = string.Empty;
            _protonRevealer.SetRevealChild(false);
            ShowToast(L.T("toast_switched_x360"));
        });

        await _session.RefreshStatusAsync().ConfigureAwait(false);
    }

    private static void EnsureBannerCss()
    {
        if (_bannerCssRegistered) return;
        var display = Gdk.Display.GetDefault();
        if (display == null) return;

        var provider = Gtk.CssProvider.New();
        provider.LoadFromString(
            ".bj-warn-banner { " +
            "background-color: alpha(@warning_bg_color, 0.20); " +
            "border-bottom: 1px solid alpha(@warning_bg_color, 0.45); " +
            "padding: 8px 14px; }");
        Gtk.StyleContext.AddProviderForDisplay(display, provider, Gtk.Constants.STYLE_PROVIDER_PRIORITY_APPLICATION);
        _bannerCssRegistered = true;
    }

    private void ShowAboutDialog()
    {
        var about = Adw.AboutDialog.New();
        about.SetApplicationName("BetterJoy2");
        about.SetApplicationIcon("betterjoy");
        about.SetVersion(_session.LastStatus?.Version ?? "v9.0.0-rc.3");
        about.SetDeveloperName("BetterJoy2 Contributors");
        about.SetComments(L.T("about_comments"));
        about.SetWebsite("https://github.com/undecimer/BetterJoy2");
        about.SetIssueUrl("https://github.com/undecimer/BetterJoy2/issues");
        about.Present(_window);
    }

    private void ShowDoctorDialog()
    {
        _session.RunDoctor();

        var dialog = Adw.Dialog.New();
        dialog.SetTitle(L.T("doctor_title"));
        dialog.SetContentWidth(600);
        dialog.SetContentHeight(540);

        var toolbar = Adw.ToolbarView.New();
        var header = Adw.HeaderBar.New();
        var recheckBtn = Gtk.Button.NewWithLabel(L.T("btn_recheck"));
        recheckBtn.AddCssClass("flat");
        header.PackStart(recheckBtn);
        toolbar.AddTopBar(header);

        var page = Adw.PreferencesPage.New();
        var summaryGroup = Adw.PreferencesGroup.New();
        var checksGroup = Adw.PreferencesGroup.New();
        checksGroup.SetTitle(EscapeMarkup(L.T("doctor_title")));
        page.Add(summaryGroup);
        page.Add(checksGroup);

        var dynamicRows = new List<Gtk.Widget>();
        Adw.ActionRow? summaryRow = null;

        void Populate()
        {
            if (summaryRow != null)
            {
                summaryGroup.Remove(summaryRow);
                summaryRow = null;
            }
            foreach (var w in dynamicRows)
            {
                checksGroup.Remove(w);
            }
            dynamicRows.Clear();

            var items = _session.GetDiagnostics();
            var okCount = items.Count(i => i.Severity is DiagnosticSeverity.Ok or DiagnosticSeverity.Info);
            var issueCount = items.Count - okCount;

            summaryRow = Adw.ActionRow.New();
            summaryRow.SetTitle(issueCount == 0
                ? L.F("doctor_summary_ok", items.Count)
                : L.F("doctor_summary_issues", okCount, issueCount));
            summaryRow.SetSubtitle(L.T("set_doctor_sub"));
            var sumIcon = Gtk.Image.NewFromIconName(issueCount == 0 ? "emblem-ok-symbolic" : "dialog-warning-symbolic");
            sumIcon.AddCssClass(issueCount == 0 ? "success" : "warning");
            sumIcon.SetValign(Gtk.Align.Center);
            summaryRow.AddPrefix(sumIcon);
            summaryGroup.Add(summaryRow);

            foreach (var item in items)
            {
                var row = Adw.ActionRow.New();
                row.SetTitle(EscapeMarkup(item.Title));
                row.SetSubtitle(item.Detail);

                var (iconName, css) = item.Severity switch
                {
                    DiagnosticSeverity.Ok => ("emblem-ok-symbolic", "success"),
                    DiagnosticSeverity.Info => ("dialog-information-symbolic", "accent"),
                    DiagnosticSeverity.Warning => ("dialog-warning-symbolic", "warning"),
                    _ => ("dialog-error-symbolic", "error")
                };
                var icon = Gtk.Image.NewFromIconName(iconName);
                icon.AddCssClass(css);
                icon.SetValign(Gtk.Align.Center);
                row.AddPrefix(icon);

                if (item.FixActionId == "update_rules")
                {
                    var fixBtn = Gtk.Button.NewWithLabel(L.T("btn_update_rules"));
                    fixBtn.AddCssClass("suggested-action");
                    fixBtn.SetValign(Gtk.Align.Center);
                    fixBtn.OnClicked += (_, _) =>
                    {
                        _ = Task.Run(async () =>
                        {
                            await TriggerUpdateRulesAsync().ConfigureAwait(false);
                            PostToMain(Populate);
                        });
                    };
                    row.AddSuffix(fixBtn);
                }

                checksGroup.Add(row);
                dynamicRows.Add(row);
            }
        }

        recheckBtn.OnClicked += (_, _) =>
        {
            _session.RunDoctor();
            Populate();
        };

        Populate();
        toolbar.SetContent(page);
        dialog.SetChild(toolbar);
        dialog.Present(_window);
    }

    private void RebuildLogBuffer()
    {
        if (_shuttingDown) return;
        _logBuffer.SetText(string.Empty, 0);
        foreach (var entry in _session.GetLogEntries())
        {
            if (MatchesLogFilter(entry))
            {
                InsertColoredLogEntry(entry);
            }
        }
        ScrollLogsToEnd();
    }

    private void AppendFilteredLogEntry(StructuredLogEntry entry)
    {
        if (_shuttingDown || !MatchesLogFilter(entry)) return;
        InsertColoredLogEntry(entry);
        ScrollLogsToEnd();
    }

    private bool MatchesLogFilter(StructuredLogEntry entry)
    {
        if (_logLevelFilter == "info" &&
            !string.Equals(entry.Level, "Info", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (_logLevelFilter == "warn" &&
            !string.Equals(entry.Level, "Warning", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(entry.Level, "Error", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (!string.IsNullOrWhiteSpace(_logSearchQuery) &&
            !entry.Formatted.Contains(_logSearchQuery.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return true;
    }

    private void InsertColoredLogEntry(StructuredLogEntry entry)
    {
        _logBuffer.GetEndIter(out var endIter);
        var line = entry.Formatted;
        var levelTag = entry.Level.ToLowerInvariant() switch
        {
            "warning" or "warn" => _tagWarn,
            "error" or "fail" => _tagErr,
            "debug" => _tagDbg,
            _ => _tagInfo
        };

        // Color timestamp + level badge distinctly when formatted as "HH:mm:ss [Level] ..."
        if (line.Length > 11 && line[2] == ':' && line[5] == ':' && line[9] == '[')
        {
            var closeBracket = line.IndexOf(']', 10);
            if (closeBracket > 10)
            {
                InsertWithTag(line[..9], _tagTs);
                InsertWithTag(line[9..(closeBracket + 1)], levelTag);
                _logBuffer.GetEndIter(out endIter);
                _logBuffer.Insert(endIter, line[(closeBracket + 1)..] + "\n", -1);
                return;
            }
        }

        if (entry.Level is "Warning" or "Error" or "Debug")
        {
            InsertWithTag(line + "\n", levelTag);
        }
        else
        {
            _logBuffer.Insert(endIter, line + "\n", -1);
        }
    }

    private void InsertWithTag(string text, Gtk.TextTag? tag)
    {
        var startOffset = _logBuffer.GetCharCount();
        _logBuffer.GetEndIter(out var endIter);
        _logBuffer.Insert(endIter, text, -1);
        if (tag != null)
        {
            _logBuffer.GetIterAtOffset(out var sIter, startOffset);
            _logBuffer.GetEndIter(out var eIter);
            _logBuffer.ApplyTag(tag, sIter, eIter);
        }
    }

    private void ScrollLogsToEnd()
    {
        var adj = _logScrolled.GetVadjustment();
        adj?.SetValue(adj.GetUpper());
    }

    private void ShowToast(string message)
    {
        if (_shuttingDown) return;
        var toast = Adw.Toast.New(message);
        toast.SetTimeout(4);
        _toastOverlay.AddToast(toast);
    }

    private void PostToMain(Action action)
    {
        if (_shuttingDown) return;
        GLib.Functions.IdleAdd(0, () =>
        {
            if (!_shuttingDown)
            {
                action();
            }
            return false;
        });
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BetterJoy.Controller.Mapping;
using BetterJoy.Linux;

namespace BetterJoy.App.Adwaita;

internal sealed class AdwaitaMainWindow
{
    private static readonly (string Label, string Tag)[] GlobalOutputModes =
    [
        ("Xbox 360 (Default)", "xbox360"),
        ("Switch Pro (Native)", "switchpro"),
        ("DualSense (PS5)", "dualsense"),
        ("DualShock 4 (PS4)", "ds4"),
        ("None (DSU Only)", "none")
    ];

    private static readonly (string Label, string Tag)[] PerControllerOutputModes =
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

    private readonly Adw.Application _app;
    private readonly BackendSession _session;
    private readonly Action _onShutdownRequested;
    private readonly Adw.ApplicationWindow _window;
    private readonly Adw.ToastOverlay _toastOverlay;
    private readonly Adw.ViewStack _viewStack;
    private readonly Adw.Banner _rulesBanner;
    private readonly Gtk.Button _pairButton;

    // Controllers page widgets
    private readonly Adw.ComboRow _globalOutputRow;
    private readonly Adw.ActionRow _bridgeStatusRow;
    private readonly Adw.StatusPage _emptyStatePage;
    private readonly Adw.PreferencesGroup _emptyGroup;
    private readonly Adw.PreferencesGroup _connectedGroup;
    private readonly List<Gtk.Widget> _controllerRows = [];

    // Settings page widgets
    private readonly Dictionary<string, Adw.SwitchRow> _switchRows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Adw.ComboRow _gyroModeRow;

    // Logs page widgets
    private readonly Gtk.TextView _logTextView;
    private readonly Gtk.TextBuffer _logBuffer;
    private readonly Gtk.ScrolledWindow _logScrolled;

    private readonly Dictionary<string, Gdk.Texture?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<EngineStatusSnapshot> _statusHandler;
    private readonly Action<string> _logHandler;

    private uint _refreshTimerId;
    private bool _loadingConfig;
    private bool _buildingCards;
    private bool _shuttingDown;
    private bool _pairing;
    private volatile string _lastCardsSignature = string.Empty;

    public AdwaitaMainWindow(Adw.Application app, BackendSession session, Action onShutdownRequested)
    {
        _app = app;
        _session = session;
        _onShutdownRequested = onShutdownRequested;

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

        _pairButton = Gtk.Button.NewWithLabel("Pair Switch 2");
        _pairButton.AddCssClass("suggested-action");
        _pairButton.SetTooltipText("Pair a Switch 2 controller over Bluetooth LE (hold SYNC)");
        _pairButton.OnClicked += (_, _) => _ = TriggerPairAsync();
        header.PackStart(_pairButton);

        var menu = Gio.Menu.New();
        menu.Append("Run Doctor", "app.doctor");
        menu.Append("Update System Rules", "app.update-rules");
        var aboutSection = Gio.Menu.New();
        aboutSection.Append("About BetterJoy2", "app.about");
        aboutSection.Append("Quit", "app.quit");
        menu.AppendSection(null, aboutSection);

        var menuButton = Gtk.MenuButton.New();
        menuButton.SetIconName("open-menu-symbolic");
        menuButton.SetTooltipText("Main Menu");
        menuButton.SetMenuModel(menu);
        header.PackEnd(menuButton);

        toolbarView.AddTopBar(header);

        // System udev rules banner (shown only when rules are missing or outdated)
        _rulesBanner = Adw.Banner.New("System rules update available");
        _rulesBanner.SetButtonLabel("Update System Rules");
        _rulesBanner.SetRevealed(false);
        _rulesBanner.OnButtonClicked += (_, _) => _ = TriggerUpdateRulesAsync();
        toolbarView.AddTopBar(_rulesBanner);

        // Build Pages
        var controllersPage = BuildControllersPage(out _globalOutputRow, out _bridgeStatusRow, out _emptyStatePage, out _emptyGroup, out _connectedGroup);
        var settingsPage = BuildSettingsPage(out _gyroModeRow);
        var logsPage = BuildLogsPage(out _logTextView, out _logBuffer, out _logScrolled);

        var p1 = _viewStack.AddTitledWithIcon(controllersPage, "controllers", "Controllers", "input-gaming-symbolic");
        p1.SetTitle("Controllers");
        var p2 = _viewStack.AddTitledWithIcon(settingsPage, "settings", "Settings", "preferences-system-symbolic");
        p2.SetTitle("Settings");
        var p3 = _viewStack.AddTitledWithIcon(logsPage, "logs", "Logs", "utilities-terminal-symbolic");
        p3.SetTitle("Logs");

        toolbarView.SetContent(_viewStack);
        _toastOverlay.SetChild(toolbarView);
        _window.SetContent(_toastOverlay);

        _statusHandler = status => PostToMain(() => RenderStatus(status));
        _logHandler = line => PostToMain(() => AppendLogLine(line));
        _session.StatusChanged += _statusHandler;
        _session.LogLineAppended += _logHandler;

        _window.OnCloseRequest += (_, _) =>
        {
            _onShutdownRequested();
            return false;
        };

        _ = InitializeBackendAsync();
    }

    public void Present() => _window.Present();

    public void TriggerPairFromOutside() => _ = TriggerPairAsync();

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
        _session.LogLineAppended -= _logHandler;
    }

    private void RegisterAppActions()
    {
        var doctorAction = Gio.SimpleAction.New("doctor", null);
        doctorAction.OnActivate += (_, _) =>
        {
            _viewStack.SetVisibleChildName("logs");
            _session.RunDoctor();
            ShowToast("Doctor check completed — see Logs");
        };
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
            _onShutdownRequested();
            _app.Quit();
        };
        _app.AddAction(quitAction);
        _app.SetAccelsForAction("app.quit", ["<Primary>q"]);
    }

    private Adw.PreferencesPage BuildControllersPage(
        out Adw.ComboRow globalOutputRow,
        out Adw.ActionRow bridgeStatusRow,
        out Adw.StatusPage emptyStatePage,
        out Adw.PreferencesGroup emptyGroup,
        out Adw.PreferencesGroup connectedGroup)
    {
        var page = Adw.PreferencesPage.New();

        var outputGroup = Adw.PreferencesGroup.New();
        outputGroup.SetTitle("Virtual Controller Output");
        outputGroup.SetDescription("Default emulated controller personality for all Switch controllers. Override individually below.");

        globalOutputRow = Adw.ComboRow.New();
        globalOutputRow.SetTitle("Default Output Mode");
        globalOutputRow.SetModel(Gtk.StringList.New(GlobalOutputModes.Select(m => m.Label).ToArray()));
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
        bridgeStatusRow.SetTitle("Bridge Status");
        bridgeStatusRow.SetSubtitle("Starting...");
        outputGroup.Add(bridgeStatusRow);

        page.Add(outputGroup);

        connectedGroup = Adw.PreferencesGroup.New();
        connectedGroup.SetTitle("Connected Controllers");
        connectedGroup.SetDescription("0 connected");
        connectedGroup.SetVisible(false);
        page.Add(connectedGroup);

        emptyStatePage = Adw.StatusPage.New();
        emptyStatePage.SetIconName("input-gaming-symbolic");
        emptyStatePage.SetTitle("No Switch Controllers Connected");
        emptyStatePage.SetDescription("Plug in a Pro Controller 1/2, Joy-Con 1/2, or NSO GameCube over USB-C,\nor click Pair Switch 2 while holding SYNC.");
        emptyGroup = Adw.PreferencesGroup.New();
        emptyGroup.Add(emptyStatePage);
        page.Add(emptyGroup);

        return page;
    }

    private Adw.PreferencesPage BuildSettingsPage(out Adw.ComboRow gyroModeRow)
    {
        var page = Adw.PreferencesPage.New();

        var virtualGroup = Adw.PreferencesGroup.New();
        virtualGroup.SetTitle("Virtual Controller &amp; Haptics");
        virtualGroup.Add(CreateSwitchRow("UseHidHide", "Hide physical device (EVIOCGRAB)", "Prevents games from seeing double inputs from the raw Switch node"));
        virtualGroup.Add(CreateSwitchRow("MotionServer", "DSU motion server (:26760)", "Streams gyro and accelerometer data to emulators via Cemuhook UDP"));
        virtualGroup.Add(CreateSwitchRow("EnableRumble", "Enable rumble / force feedback", "Forwards game vibration effects to physical controllers"));
        page.Add(virtualGroup);

        var layoutGroup = Adw.PreferencesGroup.New();
        layoutGroup.SetTitle("Button Layout");
        layoutGroup.Add(CreateSwitchRow("SwapAB", "Swap A / B (Xbox layout)", "Maps Nintendo right/bottom face buttons to Xbox positions"));
        layoutGroup.Add(CreateSwitchRow("SwapXY", "Swap X / Y (Xbox layout)", "Maps Nintendo top/left face buttons to Xbox positions"));
        page.Add(layoutGroup);

        var audioGroup = Adw.PreferencesGroup.New();
        audioGroup.SetTitle("Switch 2 Pro Controller Audio");
        audioGroup.Add(CreateSwitchRow("EnablePro2Audio", "3.5mm headset output (PipeWire / BLE)", "Routes system audio to the Pro Controller 2 headphone jack"));
        audioGroup.Add(CreateSwitchRow("EnablePro2UsbMic", "USB-C TRRS mic management", "Exposes the headset microphone when connected via USB-C"));
        audioGroup.Add(CreateSwitchRow("AutoSwitchPro2UsbMic", "Auto-switch default mic on plug", "Selects the Pro Controller 2 headset mic automatically"));
        page.Add(audioGroup);

        var gyroGroup = Adw.PreferencesGroup.New();
        gyroGroup.SetTitle("Gyro Mapping");
        gyroModeRow = Adw.ComboRow.New();
        gyroModeRow.SetTitle("Gyro to Mouse / Stick");
        gyroModeRow.SetModel(Gtk.StringList.New(GyroModes.Select(g => g.Label).ToArray()));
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
        page.Add(gyroGroup);

        var diagGroup = Adw.PreferencesGroup.New();
        diagGroup.SetTitle("System Diagnostics");

        var rulesRow = Adw.ActionRow.New();
        rulesRow.SetTitle("System Rules (udev)");
        rulesRow.SetSubtitle("Permissions for /dev/uinput and /dev/uhid virtual controllers");
        var updateBtn = Gtk.Button.NewWithLabel("Update Rules");
        updateBtn.SetValign(Gtk.Align.Center);
        updateBtn.OnClicked += (_, _) => _ = TriggerUpdateRulesAsync();
        rulesRow.AddSuffix(updateBtn);
        diagGroup.Add(rulesRow);

        var doctorRow = Adw.ActionRow.New();
        doctorRow.SetTitle("Linux Doctor");
        doctorRow.SetSubtitle("Verify udev rules, native libraries, and Bluetooth adapter status");
        var doctorBtn = Gtk.Button.NewWithLabel("Run Doctor");
        doctorBtn.SetValign(Gtk.Align.Center);
        doctorBtn.OnClicked += (_, _) =>
        {
            _viewStack.SetVisibleChildName("logs");
            _session.RunDoctor();
            ShowToast("Doctor check completed — see Logs");
        };
        doctorRow.AddSuffix(doctorBtn);
        diagGroup.Add(doctorRow);

        page.Add(diagGroup);
        return page;
    }

    private Adw.SwitchRow CreateSwitchRow(string configKey, string title, string subtitle)
    {
        var row = Adw.SwitchRow.New();
        row.SetTitle(title);
        row.SetSubtitle(subtitle);
        row.OnNotify += (sender, args) =>
        {
            if (args.Pspec.GetName() != "active" || _loadingConfig || _shuttingDown) return;
            var val = row.GetActive() ? "true" : "false";
            _ = _session.SetConfigAsync(configKey, val);
        };
        _switchRows[configKey] = row;
        return row;
    }

    private Gtk.Widget BuildLogsPage(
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
        var title = Gtk.Label.New("Activity Log");
        title.AddCssClass("title-4");
        title.SetHalign(Gtk.Align.Start);
        title.SetHexpand(true);
        headerRow.Append(title);

        var doctorBtn = Gtk.Button.NewWithLabel("Run Doctor");
        doctorBtn.OnClicked += (_, _) =>
        {
            _session.RunDoctor();
            ShowToast("Doctor check completed");
        };
        headerRow.Append(doctorBtn);

        var copyBtn = Gtk.Button.NewWithLabel("Copy Logs");
        copyBtn.OnClicked += (_, _) =>
        {
            var clipboard = Gdk.Display.GetDefault()?.GetClipboard();
            clipboard?.SetText(_session.LogsText);
            ShowToast("Logs copied to clipboard");
        };
        headerRow.Append(copyBtn);
        box.Append(headerRow);

        buffer = Gtk.TextBuffer.New(null);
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
            var logs = _session.LogsText;
            if (!string.IsNullOrEmpty(logs))
            {
                _logBuffer.SetText(logs, -1);
                ScrollLogsToEnd();
            }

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

                foreach (var (key, row) in _switchRows)
                {
                    row.SetActive(IsTrue(key));
                }

                var gyro = cfg.TryGetValue("GyroToJoyOrMouse", out var gv) ? gv : "none";
                for (var i = 0; i < GyroModes.Length; i++)
                {
                    if (string.Equals(GyroModes[i].Value, gyro, StringComparison.OrdinalIgnoreCase))
                    {
                        _gyroModeRow.SetSelected((uint)i);
                        break;
                    }
                }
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

        var dsuText = status.MotionServerRunning ? $"DSU {status.MotionServerEndpoint}" : "DSU OFF";
        var btText = status.BluetoothAdapterAvailable ? $"BT {status.BluetoothAdapterMac}" : "USB-C only (no BT)";
        _bridgeStatusRow.SetSubtitle($"{_session.ModeLabel} · {status.Version} · {dsuText} · {btText}");

        _rulesBanner.SetRevealed(!status.SystemRulesUpToDate);
        if (!status.SystemRulesUpToDate && !string.IsNullOrWhiteSpace(status.SystemRulesSummary))
        {
            _rulesBanner.SetTitle(status.SystemRulesSummary);
        }

        var count = status.Controllers.Count;
        var hasControllers = count > 0;
        _connectedGroup.SetVisible(hasControllers);
        _connectedGroup.SetDescription(count == 1 ? "1 connected" : $"{count} connected");
        _emptyGroup.SetVisible(!hasControllers);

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
            foreach (var old in _controllerRows)
            {
                _connectedGroup.Remove(old);
            }
            _controllerRows.Clear();

            foreach (var c in status.Controllers)
            {
                var row = BuildControllerRow(c);
                _connectedGroup.Add(row);
                _controllerRows.Add(row);
            }
        }
        finally
        {
            _buildingCards = false;
        }
    }

    private Adw.ExpanderRow BuildControllerRow(ControllerSnapshot c)
    {
        var expander = Adw.ExpanderRow.New();
        expander.SetTitle($"P{c.PadId + 1} · {c.Name}");

        var batteryText = c.Charging ? $"{c.Battery} (Charging)" : c.Battery;
        var extras = new List<string> { c.Transport, batteryText, c.SerialOrMac };
        if (c.IsJoined) extras.Add("Joined");
        if (c.HeadsetConnected) extras.Add("3.5mm Headset");
        expander.SetSubtitle(string.Join(" · ", extras));
        expander.SetExpanded(true);

        var icon = LoadControllerTexture(c);
        if (icon != null)
        {
            var img = Gtk.Image.NewFromPaintable(icon);
            img.SetPixelSize(40);
            img.SetValign(Gtk.Align.Center);
            expander.AddPrefix(img);
        }

        var modeBadge = Gtk.Label.New(FormatModeChip(c.EffectiveOutputMode, c.OutputModeOverride != null));
        modeBadge.AddCssClass("caption");
        modeBadge.AddCssClass("accent");
        modeBadge.SetValign(Gtk.Align.Center);
        modeBadge.SetMarginEnd(4);
        expander.AddSuffix(modeBadge);

        var locateBtn = Gtk.Button.NewWithLabel("Locate");
        locateBtn.AddCssClass("flat");
        locateBtn.SetValign(Gtk.Align.Center);
        locateBtn.OnClicked += (_, _) => _ = _session.RunActionAsync("locate", c.Path);
        expander.AddSuffix(locateBtn);

        if (c.IsJoycon)
        {
            var joinBtn = Gtk.Button.NewWithLabel(c.IsJoined ? "Split" : "Join");
            joinBtn.AddCssClass("flat");
            joinBtn.SetValign(Gtk.Align.Center);
            joinBtn.OnClicked += (_, _) => _ = _session.RunActionAsync("join", c.Path);
            expander.AddSuffix(joinBtn);
        }

        var dcBtn = Gtk.Button.NewFromIconName("window-close-symbolic");
        dcBtn.AddCssClass("flat");
        dcBtn.SetTooltipText("Disconnect controller");
        dcBtn.SetValign(Gtk.Align.Center);
        dcBtn.OnClicked += (_, _) => _ = _session.RunActionAsync("disconnect", c.Path);
        expander.AddSuffix(dcBtn);

        var modeRow = Adw.ComboRow.New();
        modeRow.SetTitle(c.IsJoined ? "Pair Output Mode" : "Output Mode");
        if (c.IsJoined)
        {
            modeRow.SetSubtitle("Joined Joy-Con halves share one unified virtual controller.");
        }
        modeRow.SetModel(Gtk.StringList.New(PerControllerOutputModes.Select(m => m.Label).ToArray()));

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
        return expander;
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

    private Gdk.Texture? LoadControllerTexture(ControllerSnapshot c)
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

        if (_iconCache.TryGetValue(stem, out var cached))
        {
            return cached;
        }

        try
        {
            var asm = Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream($"BetterJoy.App.Icons.{stem}.png");
            if (stream == null)
            {
                _iconCache[stem] = null;
                return null;
            }

            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            using var bytes = GLib.Bytes.New(ms.ToArray());
            var texture = Gdk.Texture.NewFromBytes(bytes);
            _iconCache[stem] = texture;
            return texture;
        }
        catch
        {
            _iconCache[stem] = null;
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
            _pairButton.SetLabel("Scanning (hold SYNC)...");
        });

        try
        {
            var paired = await _session.PairSwitch2Async(15).ConfigureAwait(false);
            PostToMain(() =>
            {
                ShowToast(string.IsNullOrEmpty(paired)
                    ? "No Switch 2 controller paired within 15s"
                    : $"Paired: {paired}");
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
                _pairButton.SetLabel("Pair Switch 2");
            });
        }
    }

    private async Task TriggerUpdateRulesAsync()
    {
        PostToMain(() => _rulesBanner.SetButtonLabel("Updating..."));
        var (ok, message) = await _session.UpdateSystemRulesAsync().ConfigureAwait(false);
        PostToMain(() =>
        {
            _rulesBanner.SetButtonLabel("Update System Rules");
            _lastCardsSignature = string.Empty;
            ShowToast(ok ? "System rules updated" : message);
        });
    }

    private void ShowAboutDialog()
    {
        var about = Adw.AboutDialog.New();
        about.SetApplicationName("BetterJoy2");
        about.SetApplicationIcon("betterjoy");
        about.SetVersion(_session.LastStatus?.Version ?? "v9.0.0-beta.4");
        about.SetDeveloperName("BetterJoy2 Contributors");
        about.SetComments("Nintendo Switch 1 & Switch 2 controller bridge for Linux and Windows.\nSupports Xbox 360, Switch Pro (Native), DualSense, DualShock 4, DSU motion, and Pro 2 audio.");
        about.SetWebsite("https://github.com/undecimer/BetterJoy2");
        about.SetIssueUrl("https://github.com/undecimer/BetterJoy2/issues");
        about.Present(_window);
    }

    private void AppendLogLine(string line)
    {
        if (_shuttingDown) return;
        _logBuffer.GetEndIter(out var endIter);
        _logBuffer.Insert(endIter, line + "\n", -1);

        if (_logBuffer.GetCharCount() > 24000)
        {
            _logBuffer.GetStartIter(out var start);
            _logBuffer.GetIterAtOffset(out var cut, 8000);
            _logBuffer.Delete(start, cut);
        }

        ScrollLogsToEnd();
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

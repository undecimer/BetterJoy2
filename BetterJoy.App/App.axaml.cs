using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using BetterJoy.Linux.Config;
using BetterJoy.Localization;

namespace BetterJoy.App;

public sealed class App : Application
{
    private Window? _mainWindow;
    private IBetterJoyDesktopWindow? _desktopWindow;
    private TrayIcon? _trayIcon;
    private NativeMenuItem? _showItem;
    private NativeMenuItem? _pairItem;
    private NativeMenuItem? _quitItem;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        try
        {
            var earlyCfg = new JsonConfigProvider();
            L.SetLanguage(earlyCfg.GetValue("Language"));
        }
        catch
        {
            L.SetLanguage("auto");
        }

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (Program.SelectedAvaloniaFrontend == UiFrontend.KdeBreeze)
            {
                var kdeWindow = new Kde.KdeMainWindow();
                _mainWindow = kdeWindow;
                _desktopWindow = kdeWindow;
            }
            else
            {
                var avaloniaWindow = new MainWindow();
                _mainWindow = avaloniaWindow;
                _desktopWindow = avaloniaWindow;
            }
            desktop.MainWindow = _mainWindow;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _mainWindow.Closed += (_, _) =>
            {
                if (_desktopWindow?.ForceQuit != true) return;
                DisposeTrayIcon();
                _desktopWindow.ShutdownEngineSync();
                desktop.Shutdown();
            };
            desktop.ShutdownRequested += (_, _) =>
            {
                if (_desktopWindow != null) _desktopWindow.ForceQuit = true;
                DisposeTrayIcon();
                _desktopWindow?.ShutdownEngineSync();
            };

            try
            {
                var menu = new NativeMenu();
                _showItem = new NativeMenuItem(L.T("tray_show"));
                _showItem.Click += (_, _) => ShowMainWindow();
                _pairItem = new NativeMenuItem(L.T("tray_pair"));
                _pairItem.Click += (_, _) => { ShowMainWindow(); if (_desktopWindow != null) _ = _desktopWindow.TriggerPairAsync(); };
                _quitItem = new NativeMenuItem(L.T("tray_quit"));
                _quitItem.Click += (_, _) =>
                {
                    if (_desktopWindow != null) _desktopWindow.ForceQuit = true;
                    DisposeTrayIcon();
                    _desktopWindow?.ShutdownEngineSync();
                    desktop.Shutdown();
                };

                menu.Add(_showItem);
                menu.Add(_pairItem);
                menu.Add(new NativeMenuItemSeparator());
                menu.Add(_quitItem);

                L.LanguageChanged += UpdateTrayLabels;

                using var iconStream = AssetLoader.Open(new Uri("avares://betterjoy-gui/Assets/Icons/betterjoy-tray-symbolic.png"));
                _trayIcon = new TrayIcon
                {
                    ToolTipText = "BetterJoy2",
                    Icon = new WindowIcon(iconStream),
                    Menu = menu,
                    IsVisible = true
                };
                _trayIcon.Clicked += (_, _) => ShowMainWindow();
                LinuxTrayIconHelper.ApplySymbolicIcon(_trayIcon, "betterjoy-symbolic");
            }
            catch
            {
                // Tray icon optional on minimal compositors without StatusNotifierItem
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void UpdateTrayLabels()
    {
        if (_showItem != null) _showItem.Header = L.T("tray_show");
        if (_pairItem != null) _pairItem.Header = L.T("tray_pair");
        if (_quitItem != null) _quitItem.Header = L.T("tray_quit");
    }

    private void DisposeTrayIcon()
    {
        L.LanguageChanged -= UpdateTrayLabels;
        var tray = _trayIcon;
        _trayIcon = null;
        LinuxTrayIconHelper.DisposeSafely(tray);
    }

    private void ShowMainWindow()
    {
        if (_mainWindow == null) return;
        _mainWindow.Show();
        _mainWindow.Activate();
    }
}

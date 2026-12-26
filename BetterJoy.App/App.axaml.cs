using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;

namespace BetterJoy.App;

public sealed class App : Application
{
    private Window? _mainWindow;
    private IBetterJoyDesktopWindow? _desktopWindow;
    private TrayIcon? _trayIcon;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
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
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            _mainWindow.Closing += (_, _) => DisposeTrayIcon();
            desktop.ShutdownRequested += (_, _) =>
            {
                DisposeTrayIcon();
                _desktopWindow?.ShutdownEngineSync();
            };

            try
            {
                var menu = new NativeMenu();
                var showItem = new NativeMenuItem("Show BetterJoy2");
                showItem.Click += (_, _) => ShowMainWindow();
                var pairItem = new NativeMenuItem("Pair Switch 2 (BLE)");
                pairItem.Click += (_, _) => { ShowMainWindow(); if (_desktopWindow != null) _ = _desktopWindow.TriggerPairAsync(); };
                var quitItem = new NativeMenuItem("Quit");
                quitItem.Click += (_, _) =>
                {
                    DisposeTrayIcon();
                    desktop.Shutdown();
                };

                menu.Add(showItem);
                menu.Add(pairItem);
                menu.Add(new NativeMenuItemSeparator());
                menu.Add(quitItem);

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

    private void DisposeTrayIcon()
    {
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

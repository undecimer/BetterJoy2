using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;

namespace BetterJoy.App;

public sealed class App : Application
{
    private MainWindow? _mainWindow;
    private TrayIcon? _trayIcon;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _mainWindow = new MainWindow();
            desktop.MainWindow = _mainWindow;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            try
            {
                var menu = new NativeMenu();
                var showItem = new NativeMenuItem("Show BetterJoy2");
                showItem.Click += (_, _) => ShowMainWindow();
                var pairItem = new NativeMenuItem("Pair Switch 2 (BLE)");
                pairItem.Click += (_, _) => { ShowMainWindow(); _ = _mainWindow.TriggerPairAsync(); };
                var quitItem = new NativeMenuItem("Quit");
                quitItem.Click += async (_, _) =>
                {
                    await _mainWindow.ShutdownEngineAsync();
                    _trayIcon?.Dispose();
                    desktop.Shutdown();
                };

                menu.Add(showItem);
                menu.Add(pairItem);
                menu.Add(new NativeMenuItemSeparator());
                menu.Add(quitItem);

                using var iconStream = AssetLoader.Open(new Uri("avares://betterjoy-gui/Assets/Icons/betterjoy_icon.ico"));
                _trayIcon = new TrayIcon
                {
                    ToolTipText = "BetterJoy2",
                    Icon = new WindowIcon(iconStream),
                    Menu = menu,
                    IsVisible = true
                };
                _trayIcon.Clicked += (_, _) => ShowMainWindow();
            }
            catch
            {
                // Tray icon optional on minimal compositors without StatusNotifierItem
                desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void ShowMainWindow()
    {
        if (_mainWindow == null) return;
        _mainWindow.Show();
        _mainWindow.Activate();
    }
}

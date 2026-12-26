using System;

namespace BetterJoy.App.Adwaita;

internal static class AdwaitaApp
{
    public static void Run(string[] args)
    {
        // Register GirCore native library resolvers (libglib-2.0, libgtk-4, libadwaita-1, ...)
        Adw.Module.Initialize();

        // Match StartupWMClass=betterjoy-gui in linux/betterjoy.desktop so GNOME dock
        // groups the native Wayland/X11 window under the BetterJoy2 icon.
        GLib.Functions.SetPrgname("betterjoy-gui");
        GLib.Functions.SetApplicationName("BetterJoy2");

        var app = Adw.Application.New(null, Gio.ApplicationFlags.FlagsNone);
        var session = new BackendSession();
        AdwaitaMainWindow? mainWindow = null;
        LinuxStatusNotifierTray? tray = null;

        void Cleanup()
        {
            var t = tray;
            tray = null;
            t?.Dispose();

            mainWindow?.PrepareShutdown();
            session.ShutdownSync();
        }

        void ShowMainWindow()
        {
            GLib.Functions.IdleAdd(0, () =>
            {
                mainWindow?.Present();
                return false;
            });
        }

        void TriggerPairFromTray()
        {
            GLib.Functions.IdleAdd(0, () =>
            {
                mainWindow?.Present();
                mainWindow?.TriggerPairFromOutside();
                return false;
            });
        }

        void QuitFromTray()
        {
            GLib.Functions.IdleAdd(0, () =>
            {
                Cleanup();
                app.Quit();
                return false;
            });
        }

        app.OnActivate += (_, _) =>
        {
            if (mainWindow != null)
            {
                mainWindow.Present();
                return;
            }

            mainWindow = new AdwaitaMainWindow(app, session, Cleanup);
            tray = new LinuxStatusNotifierTray(ShowMainWindow, TriggerPairFromTray, QuitFromTray);
            tray.Start();
            mainWindow.Present();
        };

        app.OnShutdown += (_, _) => Cleanup();

        app.RunWithSynchronizationContext(args);
    }
}

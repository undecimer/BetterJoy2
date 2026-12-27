using System;
using BetterJoy.Linux.Config;
using BetterJoy.Localization;

namespace BetterJoy.App.Adwaita;

internal static class AdwaitaApp
{
    public static void Run(string[] args)
    {
        // Load saved language before creating UI/tray
        try
        {
            var earlyCfg = new JsonConfigProvider();
            L.SetLanguage(earlyCfg.GetValue("Language"));
        }
        catch
        {
            L.SetLanguage("auto");
        }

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
            session.ShutdownSync(stopRemoteDaemon: mainWindow?.ForceQuit ?? true);
        }

        void ShowMainWindow()
        {
            GLib.Functions.IdleAdd(0, () =>
            {
                tray?.EnsureRegistered();
                mainWindow?.ShowAndPresent();
                return false;
            });
        }

        void TriggerPairFromTray()
        {
            GLib.Functions.IdleAdd(0, () =>
            {
                tray?.EnsureRegistered();
                mainWindow?.ShowAndPresent();
                mainWindow?.TriggerPairFromOutside();
                return false;
            });
        }

        void QuitFromTray()
        {
            GLib.Functions.IdleAdd(0, () =>
            {
                if (mainWindow != null) mainWindow.ForceQuit = true;
                Cleanup();
                app.Quit();
                return false;
            });
        }

        session.SetHostCallbacks(ShowMainWindow, QuitFromTray);

        app.OnActivate += (_, _) =>
        {
            if (mainWindow != null)
            {
                tray?.EnsureRegistered();
                mainWindow.ShowAndPresent();
                return;
            }

            mainWindow = new AdwaitaMainWindow(
                app,
                session,
                Cleanup,
                isTrayAvailable: () => tray?.IsTrayVisible ?? false,
                ensureTrayRegistered: () => tray?.EnsureRegistered());
            tray = new LinuxStatusNotifierTray(ShowMainWindow, TriggerPairFromTray, QuitFromTray);
            tray.Start();
            mainWindow.Present();
        };

        app.OnShutdown += (_, _) => Cleanup();

        app.RunWithSynchronizationContext(args);
    }
}

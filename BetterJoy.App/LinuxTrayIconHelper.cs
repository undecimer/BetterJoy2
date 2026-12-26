using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace BetterJoy.App;

/// <summary>
/// Configures the FreeDesktop StatusNotifierItem D-Bus object behind Avalonia's TrayIcon
/// to advertise a theme-aware symbolic vector icon name (IconName + IconThemePath) so
/// GNOME AppIndicator, KDE Plasma, XFCE, Waybar, and Cinnamon render a crisp monochrome
/// vector icon that adapts to dark and light panels, and disposes D-Bus observers cleanly.
/// </summary>
internal static class LinuxTrayIconHelper
{
    private const BindingFlags AllInstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    public static void ApplySymbolicIcon(TrayIcon trayIcon, string iconName = "betterjoy-symbolic")
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var implField = typeof(TrayIcon).GetField("_impl", AllInstanceFlags);
                if (implField == null)
                {
                    return;
                }

                for (var attempt = 0; attempt < 30; attempt++)
                {
                    var impl = implField.GetValue(trayIcon);
                    if (impl == null || impl.GetType().Name != "DBusTrayIconImpl")
                    {
                        return;
                    }

                    var implType = impl.GetType();
                    var isDisposed = implType.GetField("_isDisposed", AllInstanceFlags)?.GetValue(impl) is true;
                    if (isDisposed)
                    {
                        return;
                    }

                    var serviceConnected = implType.GetField("_serviceConnected", AllInstanceFlags)?.GetValue(impl) is true;
                    var dbusObj = implType.GetField("_statusNotifierItemDbusObj", AllInstanceFlags)?.GetValue(impl);
                    if (serviceConnected && dbusObj != null)
                    {
                        // Wait briefly so DBusTrayIconImpl.CreateTrayIcon() finishes initial SetTitleAndTooltip/SetIcon.
                        await Task.Delay(150).ConfigureAwait(false);

                        if (implType.GetField("_isDisposed", AllInstanceFlags)?.GetValue(impl) is true)
                        {
                            return;
                        }

                        var dbusType = dbusObj.GetType();
                        dbusType.GetProperty("Id", AllInstanceFlags)?.SetValue(dbusObj, "betterjoy");
                        dbusType.GetProperty("Status", AllInstanceFlags)?.SetValue(dbusObj, "Active");

                        var themePath = ResolveIconThemePath(iconName);
                        if (themePath != null)
                        {
                            dbusType.GetProperty("IconThemePath", AllInstanceFlags)?.SetValue(dbusObj, themePath);
                        }

                        dbusType.GetProperty("IconName", AllInstanceFlags)?.SetValue(dbusObj, iconName);
                        dbusType.GetMethod("EmitNewIcon", AllInstanceFlags, Type.EmptyTypes)?.Invoke(dbusObj, null);
                        dbusType.GetMethod("EmitNewStatus", AllInstanceFlags, [typeof(string)])?.Invoke(dbusObj, ["Active"]);
                        return;
                    }

                    await Task.Delay(100).ConfigureAwait(false);
                }
            }
            catch
            {
                // Keep monochrome PNG IconPixmap fallback if Avalonia internals change.
            }
        });
    }

    public static void DisposeSafely(TrayIcon? trayIcon)
    {
        if (trayIcon == null)
        {
            return;
        }

        try { trayIcon.IsVisible = false; } catch { }

        if (OperatingSystem.IsLinux())
        {
            try
            {
                var impl = typeof(TrayIcon).GetField("_impl", AllInstanceFlags)?.GetValue(trayIcon);
                if (impl != null && impl.GetType().Name == "DBusTrayIconImpl")
                {
                    var watchField = impl.GetType().GetField("_serviceWatchDisposable", AllInstanceFlags);
                    if (watchField?.GetValue(impl) is IDisposable watchDisposable)
                    {
                        watchField.SetValue(impl, null);
                        try { watchDisposable.Dispose(); } catch { }
                    }
                }
            }
            catch
            {
                // Ignore reflection errors; proceed with normal Dispose.
            }
        }

        try { trayIcon.Dispose(); } catch { }
    }

    internal static string? ResolveIconThemePath(string iconName)
    {
        var fileName = $"{iconName}.svg";
        var xdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdgDataHome) &&
            File.Exists(Path.Combine(xdgDataHome, "icons", "hicolor", "scalable", "status", fileName)))
        {
            return string.Empty;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home) &&
            File.Exists(Path.Combine(home, ".local", "share", "icons", "hicolor", "scalable", "status", fileName)))
        {
            return string.Empty;
        }

        if (File.Exists(Path.Combine("/usr/share/icons/hicolor/scalable/status", fileName)))
        {
            return string.Empty;
        }

        var localIconsDir = Path.Combine(AppContext.BaseDirectory, "icons");
        if (File.Exists(Path.Combine(localIconsDir, fileName)))
        {
            return localIconsDir;
        }

        return null;
    }
}

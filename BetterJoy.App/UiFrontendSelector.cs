using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace BetterJoy.App;

public enum UiFrontend
{
    Adwaita,
    Avalonia
}

/// <summary>
/// Chooses between the native GNOME GTK4/Libadwaita frontend and the Avalonia
/// cross-platform fallback at runtime inside a single unified Linux binary.
/// </summary>
public static class UiFrontendSelector
{
    public static UiFrontend Select(string[] args, out string[] remainingArgs)
    {
        var filtered = new List<string>(args.Length);
        string? cliOverride = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.StartsWith("--ui=", StringComparison.OrdinalIgnoreCase))
            {
                cliOverride = arg["--ui=".Length..].Trim();
                continue;
            }

            if (string.Equals(arg, "--ui", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                cliOverride = args[++i].Trim();
                continue;
            }

            filtered.Add(arg);
        }

        remainingArgs = filtered.ToArray();

        if (!OperatingSystem.IsLinux())
        {
            return UiFrontend.Avalonia;
        }

        var parsedCli = ParseFrontendOverride(cliOverride);
        if (parsedCli.HasValue)
        {
            return parsedCli.Value;
        }

        var envOverride = Environment.GetEnvironmentVariable("BETTERJOY_UI");
        var parsedEnv = ParseFrontendOverride(envOverride);
        if (parsedEnv.HasValue)
        {
            return parsedEnv.Value;
        }

        if (HasGraphicalSession() &&
            IsGnomeDesktop(
                Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"),
                Environment.GetEnvironmentVariable("DESKTOP_SESSION")) &&
            AreLibadwaitaLibsAvailable())
        {
            return UiFrontend.Adwaita;
        }

        return UiFrontend.Avalonia;
    }

    public static UiFrontend? ParseFrontendOverride(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "adwaita" or "gtk" or "gtk4" or "libadwaita" or "gnome" => UiFrontend.Adwaita,
            "avalonia" or "fallback" or "fluent" => UiFrontend.Avalonia,
            _ => null
        };
    }

    public static bool IsGnomeDesktop(string? xdgCurrentDesktop, string? desktopSession)
    {
        return ContainsGnomeToken(xdgCurrentDesktop) || ContainsGnomeToken(desktopSession);
    }

    private static bool ContainsGnomeToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var tokens = raw.Split([':', ';', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var token in tokens)
        {
            if (token.Contains("gnome", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(token, "ubuntu", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasGraphicalSession()
    {
        return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
               !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"));
    }

    public static bool AreLibadwaitaLibsAvailable()
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        return CanLoadNativeLibrary("libgtk-4.so.1") && CanLoadNativeLibrary("libadwaita-1.so.0");
    }

    private static bool CanLoadNativeLibrary(string libraryName)
    {
        if (NativeLibrary.TryLoad(libraryName, out var handle))
        {
            NativeLibrary.Free(handle);
            return true;
        }

        return false;
    }
}

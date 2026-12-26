using System;

namespace BetterJoy;

public enum WindowsUiFrontend
{
    WinUiFluent,
    WinForms
}

/// <summary>
/// Selects between the modern WinUI 3 Fluent / Mica frontend (WPF-UI 4.2) and
/// the classic WinForms frontend on Windows 10/11. Pure BCL types so it links
/// cleanly into <c>BetterJoy.Tests</c>.
/// </summary>
public static class WindowsUiSelector
{
    public static WindowsUiFrontend Select(string[] args)
    {
        var cliOverride = ExtractCliOverride(args);
        var parsedCli = ParseOverride(cliOverride);
        if (parsedCli.HasValue)
        {
            return parsedCli.Value;
        }

        var envOverride = Environment.GetEnvironmentVariable("BETTERJOY_UI");
        var parsedEnv = ParseOverride(envOverride);
        if (parsedEnv.HasValue)
        {
            return parsedEnv.Value;
        }

        var version = Environment.OSVersion.Version;
        return SelectForWindowsVersion(version.Major, version.Build);
    }

    public static WindowsUiFrontend SelectForWindowsVersion(int major, int build)
    {
        return major >= 10 && build >= 17763
            ? WindowsUiFrontend.WinUiFluent
            : WindowsUiFrontend.WinForms;
    }

    public static WindowsUiFrontend? ParseOverride(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "winui" or "fluent" or "mica" or "modern" => WindowsUiFrontend.WinUiFluent,
            "winforms" or "classic" or "fallback" => WindowsUiFrontend.WinForms,
            _ => null
        };
    }

    private static string? ExtractCliOverride(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.StartsWith("--ui=", StringComparison.OrdinalIgnoreCase))
            {
                return arg["--ui=".Length..].Trim();
            }

            if (string.Equals(arg, "--ui", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                return args[i + 1].Trim();
            }
        }

        return null;
    }
}

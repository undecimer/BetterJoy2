using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BetterJoy.Linux.Setup;

public sealed record ProtonCompatWarning(string GameName, string AffectedModes);

/// <summary>
/// Detects running Proton/Wine game processes (current UID only) that have Wayland
/// or <c>PROTON_NO_STEAMINPUT</c> enabled without SDL/hidraw fallback while a connected
/// controller is in a non-Xbox360 HID output mode (<c>dualsense</c>, <c>ds4</c>, or
/// <c>switchpro</c>). Zero <c>/proc</c> I/O is performed when all controllers use
/// <c>xbox360</c> or <c>none</c>.
/// </summary>
public static class LinuxProtonCompatDetector
{
    private const long ScanCacheMs = 3000;
    private static readonly object CacheLock = new();
    private static long _lastScanTickMs = -ScanCacheMs;
    private static string? _cachedGameName;

    public static string? GetAffectedHidModes(IEnumerable<ControllerSnapshot> controllers)
    {
        List<string>? modes = null;
        foreach (var c in controllers)
        {
            var mode = (c.EffectiveOutputMode ?? string.Empty).Trim().ToLowerInvariant();
            if (mode is not ("dualsense" or "ds4" or "switchpro"))
            {
                continue;
            }

            modes ??= [];
            if (!modes.Contains(mode))
            {
                modes.Add(mode);
            }
        }

        return modes is { Count: > 0 } ? string.Join(",", modes) : null;
    }

    public static bool IsLikelyProtonProcess(ReadOnlySpan<byte> cmdlineBytes)
    {
        if (cmdlineBytes.IsEmpty)
        {
            return false;
        }

        // Fast ASCII case-insensitive substring checks over NUL-delimited argv.
        return ContainsAsciiIgnoreCase(cmdlineBytes, ".exe"u8)
            || ContainsAsciiIgnoreCase(cmdlineBytes, "wine-preloader"u8)
            || ContainsAsciiIgnoreCase(cmdlineBytes, "wine64"u8)
            || ContainsAsciiIgnoreCase(cmdlineBytes, "wineserver"u8)
            || ContainsAsciiIgnoreCase(cmdlineBytes, "/proton"u8);
    }

    public static bool TryParseProtonConflict(ReadOnlySpan<byte> environBytes, out string gameName)
    {
        gameName = string.Empty;
        if (environBytes.IsEmpty)
        {
            return false;
        }

        bool protonWayland = false;
        bool noSteamInput = false;
        bool sdlFallbackActive = false;
        string? installPath = null;
        string? steamAppId = null;
        string? compatAppId = null;
        string? steamGameId = null;

        int start = 0;
        while (start < environBytes.Length)
        {
            int nul = environBytes[start..].IndexOf((byte)0);
            ReadOnlySpan<byte> entry = nul >= 0
                ? environBytes.Slice(start, nul)
                : environBytes[start..];
            start = nul >= 0 ? start + nul + 1 : environBytes.Length;

            int eq = entry.IndexOf((byte)'=');
            if (eq <= 0)
            {
                continue;
            }

            ReadOnlySpan<byte> key = entry[..eq];
            ReadOnlySpan<byte> valBytes = entry[(eq + 1)..];

            if (key.SequenceEqual("PROTON_ENABLE_WAYLAND"u8) || key.SequenceEqual("PROTON_USE_WAYLAND"u8))
            {
                if (IsTruthy(Encoding.UTF8.GetString(valBytes)))
                {
                    protonWayland = true;
                }
            }
            else if (key.SequenceEqual("PROTON_NO_STEAMINPUT"u8))
            {
                if (IsTruthy(Encoding.UTF8.GetString(valBytes)))
                {
                    noSteamInput = true;
                }
            }
            else if (key.SequenceEqual("PROTON_DISABLE_HIDRAW"u8)
                     || key.SequenceEqual("PROTON_PREFER_SDL"u8)
                     || key.SequenceEqual("PROTON_USE_SDL"u8))
            {
                if (IsTruthy(Encoding.UTF8.GetString(valBytes)))
                {
                    sdlFallbackActive = true;
                }
            }
            else if (key.SequenceEqual("STEAM_COMPAT_INSTALL_PATH"u8))
            {
                installPath = Encoding.UTF8.GetString(valBytes);
            }
            else if (key.SequenceEqual("SteamAppId"u8))
            {
                steamAppId = Encoding.UTF8.GetString(valBytes);
            }
            else if (key.SequenceEqual("STEAM_COMPAT_APP_ID"u8))
            {
                compatAppId = Encoding.UTF8.GetString(valBytes);
            }
            else if (key.SequenceEqual("SteamGameId"u8))
            {
                steamGameId = Encoding.UTF8.GetString(valBytes);
            }
        }

        if ((!protonWayland && !noSteamInput) || sdlFallbackActive)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(installPath))
        {
            var trimmed = installPath.TrimEnd('/', '\\');
            var folder = Path.GetFileName(trimmed);
            if (!string.IsNullOrWhiteSpace(folder))
            {
                gameName = folder;
                return true;
            }
        }

        var appId = PickValidAppId(steamAppId)
            ?? PickValidAppId(compatAppId)
            ?? PickValidAppId(steamGameId);

        gameName = appId != null ? $"App {appId}" : "Proton";
        return true;
    }

    public static ProtonCompatWarning? DetectActiveConflict(IReadOnlyList<ControllerSnapshot> controllers)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        var affectedModes = GetAffectedHidModes(controllers);
        if (affectedModes == null)
        {
            return null;
        }

        var now = Environment.TickCount64;
        string? gameName;
        lock (CacheLock)
        {
            if (now - _lastScanTickMs < ScanCacheMs)
            {
                gameName = _cachedGameName;
            }
            else
            {
                gameName = ScanProcForConflict();
                _cachedGameName = gameName;
                _lastScanTickMs = now;
            }
        }

        return gameName != null ? new ProtonCompatWarning(gameName, affectedModes) : null;
    }

    private static string? ScanProcForConflict()
    {
        string? fallbackName = null;
        int selfPid = Environment.ProcessId;

        IEnumerable<string> procDirs;
        try
        {
            procDirs = Directory.EnumerateDirectories("/proc");
        }
        catch
        {
            return null;
        }

        foreach (var dir in procDirs)
        {
            var pidStr = Path.GetFileName(dir);
            if (!int.TryParse(pidStr, out var pid) || pid == selfPid)
            {
                continue;
            }

            byte[] cmdline;
            try
            {
                cmdline = File.ReadAllBytes(Path.Combine(dir, "cmdline"));
            }
            catch
            {
                continue;
            }

            if (!IsLikelyProtonProcess(cmdline))
            {
                continue;
            }

            byte[] environ;
            try
            {
                environ = File.ReadAllBytes(Path.Combine(dir, "environ"));
            }
            catch
            {
                continue;
            }

            if (TryParseProtonConflict(environ, out var gameName))
            {
                if (!string.Equals(gameName, "Proton", StringComparison.Ordinal))
                {
                    return gameName;
                }

                fallbackName ??= gameName;
            }
        }

        return fallbackName;
    }

    private static bool IsTruthy(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var v = value.Trim();
        return !string.Equals(v, "0", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(v, "false", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(v, "no", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(v, "off", StringComparison.OrdinalIgnoreCase);
    }

    private static string? PickValidAppId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var trimmed = id.Trim();
        return trimmed == "0" ? null : trimmed;
    }

    private static bool ContainsAsciiIgnoreCase(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> lowerNeedle)
    {
        if (lowerNeedle.Length > haystack.Length)
        {
            return false;
        }

        int limit = haystack.Length - lowerNeedle.Length;
        for (int i = 0; i <= limit; i++)
        {
            bool match = true;
            for (int j = 0; j < lowerNeedle.Length; j++)
            {
                byte b = haystack[i + j];
                if (b is >= (byte)'A' and <= (byte)'Z')
                {
                    b = (byte)(b + 32);
                }

                if (b != lowerNeedle[j])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return true;
            }
        }

        return false;
    }
}

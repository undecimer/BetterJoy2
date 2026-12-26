using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace BetterJoy.Config;

public sealed record ControllerPrefs(string? GyroMode = null, bool? OpticalMouse = null);

/// <summary>
/// Thread-safe JSON store persisting per-controller gyro mode and Joy-Con 2 optical
/// mouse overrides beside BetterJoy's settings file without altering legacy Settings lines.
/// </summary>
public static class ControllerPrefsStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static Dictionary<string, ControllerPrefs>? _cache;
    private static string? _loadedPath;

    public static string StorePath
    {
        get
        {
            var dir = Path.GetDirectoryName(Settings.SettingsPath);
            if (string.IsNullOrWhiteSpace(dir))
            {
                dir = AppContext.BaseDirectory;
            }
            return Path.Combine(dir, "controller_prefs.json");
        }
    }

    public static string? NormalizeGyroMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            return null;
        }

        var normalized = mode.Trim().ToLowerInvariant();
        return normalized switch
        {
            "default" => null,
            "none" or "mouse" or "joy_left" or "joy_right" => normalized,
            _ => null
        };
    }

    public static string? GetGyroMode(string? serialOrMac)
    {
        var key = NormalizeKey(serialOrMac);
        if (key == null) return null;

        lock (Gate)
        {
            EnsureLoadedUnsafe();
            return _cache != null && _cache.TryGetValue(key, out var prefs)
                ? NormalizeGyroMode(prefs.GyroMode)
                : null;
        }
    }

    public static void SetGyroMode(string? serialOrMac, string? mode)
    {
        var key = NormalizeKey(serialOrMac);
        if (key == null) return;

        var normalized = NormalizeGyroMode(mode);
        lock (Gate)
        {
            EnsureLoadedUnsafe();
            _cache!.TryGetValue(key, out var existing);
            var updated = (existing ?? new ControllerPrefs()) with { GyroMode = normalized };
            StoreOrRemoveUnsafe(key, updated);
        }
    }

    public static bool? GetOpticalMouse(string? serialOrMac)
    {
        var key = NormalizeKey(serialOrMac);
        if (key == null) return null;

        lock (Gate)
        {
            EnsureLoadedUnsafe();
            return _cache != null && _cache.TryGetValue(key, out var prefs)
                ? prefs.OpticalMouse
                : null;
        }
    }

    public static void SetOpticalMouse(string? serialOrMac, bool? enabled)
    {
        var key = NormalizeKey(serialOrMac);
        if (key == null) return;

        lock (Gate)
        {
            EnsureLoadedUnsafe();
            _cache!.TryGetValue(key, out var existing);
            var updated = (existing ?? new ControllerPrefs()) with { OpticalMouse = enabled };
            StoreOrRemoveUnsafe(key, updated);
        }
    }

    private static void StoreOrRemoveUnsafe(string key, ControllerPrefs prefs)
    {
        if (prefs.GyroMode == null && prefs.OpticalMouse == null)
        {
            _cache!.Remove(key);
        }
        else
        {
            _cache![key] = prefs;
        }
        SaveUnsafe();
    }

    private static string? NormalizeKey(string? serialOrMac)
    {
        if (string.IsNullOrWhiteSpace(serialOrMac))
        {
            return null;
        }
        return serialOrMac.Trim().Replace(":", "").ToLowerInvariant();
    }

    private static void EnsureLoadedUnsafe()
    {
        var path = StorePath;
        if (_cache != null && string.Equals(_loadedPath, path, StringComparison.Ordinal))
        {
            return;
        }

        _loadedPath = path;
        _cache = new Dictionary<string, ControllerPrefs>(StringComparer.OrdinalIgnoreCase);

        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            var parsed = JsonSerializer.Deserialize<Dictionary<string, ControllerPrefs>>(File.ReadAllText(path));
            if (parsed == null)
            {
                return;
            }

            foreach (var (k, v) in parsed)
            {
                if (!string.IsNullOrWhiteSpace(k) && v != null)
                {
                    _cache[k] = v;
                }
            }
        }
        catch
        {
            // Ignore malformed file and start clean.
        }
    }

    private static void SaveUnsafe()
    {
        try
        {
            var path = StorePath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(path, JsonSerializer.Serialize(_cache ?? [], JsonOpts));
        }
        catch
        {
            // Best-effort persistence (e.g. read-only test sandbox).
        }
    }
}

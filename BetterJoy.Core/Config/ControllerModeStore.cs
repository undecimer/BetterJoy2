using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using BetterJoy.Controller.Mapping;

namespace BetterJoy.Config;

/// <summary>
/// Thread-safe JSON store persisting per-controller (and Joy-Con pair) output mode overrides
/// beside BetterJoy's settings file without altering legacy Settings line-count invariants.
/// </summary>
public static class ControllerModeStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static Dictionary<string, string>? _cache;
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
            return Path.Combine(dir, "controller_modes.json");
        }
    }

    public static ControllerOutputMode? GetOverride(string? serialOrMac)
    {
        var key = NormalizeKey(serialOrMac);
        if (key == null)
        {
            return null;
        }

        lock (Gate)
        {
            EnsureLoadedUnsafe();
            if (_cache != null && _cache.TryGetValue(key, out var raw) &&
                ControllerOutputModeExtensions.TryParse(raw, out var mode))
            {
                return mode;
            }
            return null;
        }
    }

    public static void SetOverride(string? serialOrMac, ControllerOutputMode? mode)
    {
        var key = NormalizeKey(serialOrMac);
        if (key == null)
        {
            return;
        }

        lock (Gate)
        {
            EnsureLoadedUnsafe();
            if (mode.HasValue)
            {
                _cache![key] = mode.Value.ToConfigString();
            }
            else
            {
                _cache!.Remove(key);
            }
            SaveUnsafe();
        }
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
        _cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
            if (parsed == null)
            {
                return;
            }

            foreach (var (k, v) in parsed)
            {
                if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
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

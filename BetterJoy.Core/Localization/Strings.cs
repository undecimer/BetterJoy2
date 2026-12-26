using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace BetterJoy.Localization;

public sealed record LanguageOption(string Code, string NativeName);

/// <summary>
/// Cross-platform 12-language localization catalog embedded inside <c>BetterJoy.Core</c>.
/// Supports: English (en), Español (es), Français (fr), Deutsch (de), 日本語 (ja),
/// 中文 (zh), Русский (ru), Português (pt), Galego (gl), Català (ca), Euskara (eu),
/// and Asturianu (ast), plus automatic system locale detection ("auto").
/// </summary>
public static class L
{
    public static IReadOnlyList<LanguageOption> SupportedLanguages { get; } =
    [
        new("auto", "Auto (System)"),
        new("en", "English"),
        new("es", "Español"),
        new("fr", "Français"),
        new("de", "Deutsch"),
        new("ja", "日本語"),
        new("zh", "中文 (简体)"),
        new("ru", "Русский"),
        new("pt", "Português"),
        new("gl", "Galego"),
        new("ca", "Català"),
        new("eu", "Euskara"),
        new("ast", "Asturianu")
    ];

    public static IReadOnlyList<string> LocaleCodes { get; } =
        ["en", "es", "fr", "de", "ja", "zh", "ru", "pt", "gl", "ca", "eu", "ast"];

    private static readonly object _lock = new();
    private static readonly Dictionary<string, Dictionary<string, string>> _cache = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, string> _english = LoadLocale("en");
    private static Dictionary<string, string> _current;
    private static string _configured = "auto";
    private static string _resolved;

    public static event Action? LanguageChanged;

    public static string ConfiguredLanguage
    {
        get { lock (_lock) return _configured; }
    }

    public static string CurrentLanguage
    {
        get { lock (_lock) return _resolved; }
    }

    static L()
    {
        _resolved = DetectSystemLanguage();
        _current = LoadLocale(_resolved);
    }

    public static void SetLanguage(string? code)
    {
        var normalized = string.IsNullOrWhiteSpace(code) ? "auto" : code.Trim().ToLowerInvariant();
        var target = string.Equals(normalized, "auto", StringComparison.Ordinal)
            ? DetectSystemLanguage()
            : ResolveLanguage(normalized);

        bool changed;
        lock (_lock)
        {
            changed = !string.Equals(_configured, normalized, StringComparison.Ordinal) ||
                      !string.Equals(_resolved, target, StringComparison.Ordinal);
            _configured = normalized;
            _resolved = target;
            _current = LoadLocale(target);
        }

        if (changed)
        {
            LanguageChanged?.Invoke();
        }
    }

    public static string DetectSystemLanguage()
    {
        string?[] candidates =
        [
            Environment.GetEnvironmentVariable("LC_ALL"),
            Environment.GetEnvironmentVariable("LC_MESSAGES"),
            Environment.GetEnvironmentVariable("LANGUAGE")?.Split(':')[0],
            Environment.GetEnvironmentVariable("LANG"),
            CultureInfo.CurrentUICulture.Name,
            CultureInfo.InstalledUICulture.Name
        ];

        foreach (var raw in candidates)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var resolved = ResolveLanguage(raw);
            if (!string.Equals(resolved, "en", StringComparison.Ordinal) ||
                raw.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            {
                return resolved;
            }
        }

        return "en";
    }

    public static string ResolveLanguage(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "en";
        }

        // Strip encoding/modifier suffixes (e.g. "ast_ES.UTF-8@euro" -> "ast_es")
        var clean = raw.Trim().ToLowerInvariant();
        var dot = clean.IndexOf('.');
        if (dot >= 0) clean = clean[..dot];
        var at = clean.IndexOf('@');
        if (at >= 0) clean = clean[..at];
        clean = clean.Replace('-', '_');

        // Exact 3-letter match first (Asturian)
        if (clean == "ast" || clean.StartsWith("ast_", StringComparison.Ordinal))
        {
            return "ast";
        }

        var two = clean.Length >= 2 ? clean[..2] : clean;
        return two switch
        {
            "es" => "es",
            "fr" => "fr",
            "de" => "de",
            "ja" => "ja",
            "zh" => "zh",
            "ru" => "ru",
            "pt" => "pt",
            "gl" => "gl",
            "ca" => "ca",
            "eu" => "eu",
            "en" => "en",
            _ => "en"
        };
    }

    public static string T(string key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        lock (_lock)
        {
            if (_current.TryGetValue(key, out var val) && !string.IsNullOrEmpty(val))
            {
                return val;
            }

            if (_english.TryGetValue(key, out var fallback) && !string.IsNullOrEmpty(fallback))
            {
                return fallback;
            }
        }
        return key;
    }

    public static string F(string key, params object[] args)
    {
        var template = T(key);
        try
        {
            return string.Format(template, args);
        }
        catch
        {
            return template;
        }
    }

    public static IReadOnlyDictionary<string, string> GetLocaleDictionary(string code)
        => LoadLocale(ResolveLanguage(code));

    public static string BatteryLabel(string? rawBattery)
    {
        return (rawBattery ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "full" => T("bat_full"),
            "medium" => T("bat_medium"),
            "low" => T("bat_low"),
            "critical" => T("bat_critical"),
            "empty" => T("bat_empty"),
            _ => T("bat_unknown")
        };
    }

    public static string ModeShortLabel(string? modeTag)
    {
        return (modeTag ?? "xbox360").Trim().ToLowerInvariant() switch
        {
            "switchpro" => T("mode_switchpro_short"),
            "dualsense" => T("mode_dualsense_short"),
            "ds4" => T("mode_ds4_short"),
            "none" => T("mode_none_short"),
            "default" => T("mode_default_short"),
            _ => T("mode_xbox360_short")
        };
    }

    private static Dictionary<string, string> LoadLocale(string code)
    {
        lock (_lock)
        {
            if (_cache.TryGetValue(code, out var cached))
            {
                return cached;
            }
        }

        Dictionary<string, string> dict;
        try
        {
            var asm = typeof(L).Assembly;
            var resName = $"BetterJoy.Localization.{code}.json";
            using var stream = asm.GetManifestResourceStream(resName);
            if (stream == null)
            {
                dict = code == "en" ? [] : LoadLocale("en");
            }
            else
            {
                using var reader = new StreamReader(stream);
                var json = reader.ReadToEnd();
                dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
            }
        }
        catch
        {
            dict = code == "en" ? [] : LoadLocale("en");
        }

        lock (_lock)
        {
            _cache[code] = dict;
            if (code == "en") _english = dict;
        }
        return dict;
    }
}

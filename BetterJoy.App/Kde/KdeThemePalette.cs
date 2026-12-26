using System;
using System.Globalization;
using System.IO;

namespace BetterJoy.App.Kde;

public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public double Luminance => (0.2126 * R + 0.7152 * G + 0.0722 * B) / 255.0;

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    public string ToHexWithAlpha(byte alpha) => $"#{alpha:X2}{R:X2}{G:X2}{B:X2}";

    public static RgbColor Blend(RgbColor a, RgbColor b, double t)
    {
        var clamped = Math.Clamp(t, 0.0, 1.0);
        return new RgbColor(
            (byte)Math.Round(a.R + (b.R - a.R) * clamped),
            (byte)Math.Round(a.G + (b.G - a.G) * clamped),
            (byte)Math.Round(a.B + (b.B - a.B) * clamped));
    }
}

/// <summary>
/// Parses KDE Plasma's <c>~/.config/kdeglobals</c> color scheme and font settings
/// so the Kirigami/Breeze frontend matches the user's live Plasma theme automatically.
/// Pure BCL types only (linked into <c>BetterJoy.Tests</c> with zero UI dependencies).
/// </summary>
public sealed record KdeThemePalette(
    bool IsDark,
    string FontFamily,
    double FontSizePt,
    RgbColor WindowBg,
    RgbColor WindowFg,
    RgbColor MutedFg,
    RgbColor ViewBg,
    RgbColor CardBg,
    RgbColor HeaderBg,
    RgbColor ButtonBg,
    RgbColor BorderColor,
    RgbColor AccentColor)
{
    public static KdeThemePalette BreezeDarkDefault { get; } = new(
        IsDark: true,
        FontFamily: "Noto Sans",
        FontSizePt: 10,
        WindowBg: new RgbColor(32, 35, 38),       // #202326
        WindowFg: new RgbColor(252, 252, 252),    // #FCFCFC
        MutedFg: new RgbColor(161, 169, 177),     // #A1A9B1
        ViewBg: new RgbColor(20, 22, 24),         // #141618
        CardBg: new RgbColor(35, 38, 41),         // #232629
        HeaderBg: new RgbColor(41, 44, 48),       // #292C30
        ButtonBg: new RgbColor(49, 54, 59),       // #31363B
        BorderColor: new RgbColor(63, 68, 74),    // #3F444A
        AccentColor: new RgbColor(61, 174, 233)); // #3DAEE9

    public static KdeThemePalette BreezeLightDefault { get; } = new(
        IsDark: false,
        FontFamily: "Noto Sans",
        FontSizePt: 10,
        WindowBg: new RgbColor(239, 240, 241),    // #EFF0F1
        WindowFg: new RgbColor(35, 38, 41),       // #232629
        MutedFg: new RgbColor(112, 125, 138),     // #707D8A
        ViewBg: new RgbColor(255, 255, 255),      // #FFFFFF
        CardBg: new RgbColor(252, 252, 252),      // #FCFCFC
        HeaderBg: new RgbColor(222, 224, 226),    // #DEE0E2
        ButtonBg: new RgbColor(252, 252, 252),    // #FCFCFC
        BorderColor: new RgbColor(208, 211, 214), // #D0D3D6
        AccentColor: new RgbColor(61, 174, 233)); // #3DAEE9

    public static KdeThemePalette LoadFromFile(string? kdeGlobalsPath = null)
    {
        var path = kdeGlobalsPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (string.IsNullOrWhiteSpace(configHome))
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                configHome = Path.Combine(home, ".config");
            }
            path = Path.Combine(configHome, "kdeglobals");
        }

        try
        {
            if (File.Exists(path))
            {
                var text = File.ReadAllText(path);
                return Parse(text);
            }
        }
        catch
        {
            // Fall through to Breeze Dark default.
        }

        return BreezeDarkDefault;
    }

    public static KdeThemePalette Parse(string iniContent)
    {
        var section = string.Empty;

        RgbColor? windowBg = null;
        RgbColor? windowFg = null;
        RgbColor? windowFgInactive = null;
        RgbColor? viewBg = null;
        RgbColor? viewAltBg = null;
        RgbColor? headerBg = null;
        RgbColor? buttonBg = null;
        RgbColor? selectionBg = null;
        RgbColor? generalAccent = null;
        string? fontFamily = null;
        double? fontSizePt = null;

        using var reader = new StringReader(iniContent);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) != null)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';'))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim();
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();

            switch (section)
            {
                case "General":
                    if (string.Equals(key, "AccentColor", StringComparison.OrdinalIgnoreCase))
                    {
                        generalAccent = ParseRgb(value);
                    }
                    else if (string.Equals(key, "font", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = value.Split(',');
                        if (parts.Length >= 1 && !string.IsNullOrWhiteSpace(parts[0]))
                        {
                            fontFamily = parts[0].Trim();
                        }
                        if (parts.Length >= 2 && double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var pt) && pt > 5 && pt < 40)
                        {
                            fontSizePt = pt;
                        }
                    }
                    break;

                case "Colors:Window":
                    if (string.Equals(key, "BackgroundNormal", StringComparison.OrdinalIgnoreCase)) windowBg = ParseRgb(value);
                    else if (string.Equals(key, "ForegroundNormal", StringComparison.OrdinalIgnoreCase)) windowFg = ParseRgb(value);
                    else if (string.Equals(key, "ForegroundInactive", StringComparison.OrdinalIgnoreCase)) windowFgInactive = ParseRgb(value);
                    break;

                case "Colors:View":
                    if (string.Equals(key, "BackgroundNormal", StringComparison.OrdinalIgnoreCase)) viewBg = ParseRgb(value);
                    else if (string.Equals(key, "BackgroundAlternate", StringComparison.OrdinalIgnoreCase)) viewAltBg = ParseRgb(value);
                    break;

                case "Colors:Header":
                    if (string.Equals(key, "BackgroundNormal", StringComparison.OrdinalIgnoreCase)) headerBg = ParseRgb(value);
                    break;

                case "Colors:Button":
                    if (string.Equals(key, "BackgroundNormal", StringComparison.OrdinalIgnoreCase)) buttonBg = ParseRgb(value);
                    break;

                case "Colors:Selection":
                    if (string.Equals(key, "BackgroundNormal", StringComparison.OrdinalIgnoreCase)) selectionBg = ParseRgb(value);
                    break;
            }
        }

        var resolvedWindowBg = windowBg ?? BreezeDarkDefault.WindowBg;
        var isDark = resolvedWindowBg.Luminance < 0.45;
        var fallback = isDark ? BreezeDarkDefault : BreezeLightDefault;

        var finalWindowFg = windowFg ?? fallback.WindowFg;
        var finalMutedFg = windowFgInactive ?? RgbColor.Blend(resolvedWindowBg, finalWindowFg, 0.58);
        var finalViewBg = viewBg ?? fallback.ViewBg;
        var finalCardBg = viewAltBg ?? RgbColor.Blend(resolvedWindowBg, finalViewBg, isDark ? 0.25 : 0.65);
        var finalHeaderBg = headerBg ?? fallback.HeaderBg;
        var finalButtonBg = buttonBg ?? fallback.ButtonBg;
        var finalAccent = generalAccent ?? selectionBg ?? fallback.AccentColor;
        var finalBorder = RgbColor.Blend(resolvedWindowBg, finalWindowFg, 0.14);

        return new KdeThemePalette(
            IsDark: isDark,
            FontFamily: fontFamily ?? fallback.FontFamily,
            FontSizePt: fontSizePt ?? fallback.FontSizePt,
            WindowBg: resolvedWindowBg,
            WindowFg: finalWindowFg,
            MutedFg: finalMutedFg,
            ViewBg: finalViewBg,
            CardBg: finalCardBg,
            HeaderBg: finalHeaderBg,
            ButtonBg: finalButtonBg,
            BorderColor: finalBorder,
            AccentColor: finalAccent);
    }

    private static RgbColor? ParseRgb(string value)
    {
        var parts = value.Split(',');
        if (parts.Length < 3)
        {
            return null;
        }

        if (byte.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) &&
            byte.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var g) &&
            byte.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var b))
        {
            return new RgbColor(r, g, b);
        }

        return null;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using BetterJoy.Linux;
using BetterJoy.Localization;

namespace BetterJoy.App;

public sealed record ControllerDisplayItem(
    int PlayerNumber,
    ControllerSnapshot Primary,
    ControllerSnapshot? Secondary)
{
    public bool IsPair => Secondary != null;

    public string Title
    {
        get
        {
            if (!IsPair)
            {
                return Primary.Name;
            }

            return Primary.Type.Contains('2') ? L.T("pair_jc2_title") : L.T("pair_jc_title");
        }
    }

    public string BatterySummary
    {
        get
        {
            if (!IsPair)
            {
                return FormatBattery(Primary);
            }

            return $"L: {FormatBattery(Primary)} · R: {FormatBattery(Secondary!)}";
        }
    }

    public static string FormatBattery(ControllerSnapshot s)
    {
        var label = L.BatteryLabel(s.Battery);
        var withPct = s.BatteryPercent >= 0 ? $"{label} ({s.BatteryPercent}%)" : label;
        return s.Charging ? $"{withPct} ⚡" : withPct;
    }

    public static string FormatPlayerCount(int playerCount, int deviceCount)
    {
        var players = playerCount == 1 ? L.T("count_player_one") : L.F("count_player_many", playerCount);
        return deviceCount != playerCount ? $"{players} {L.F("count_devices", deviceCount)}" : players;
    }

    public static string FormatModeList(string? rawModes)
    {
        if (string.IsNullOrWhiteSpace(rawModes))
        {
            return "DualSense / DS4 / Switch Pro";
        }

        var parts = rawModes
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(L.ModeShortLabel)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return parts.Length > 0 ? string.Join(" / ", parts) : "DualSense / DS4 / Switch Pro";
    }
}

/// <summary>
/// Groups joined Left + Right Joy-Con halves into one logical player row so all
/// desktop UIs display <c>P2 · Joy-Con 2 Pair</c> instead of duplicate P2/P3 rows.
/// </summary>
public static class ControllerDisplayGroup
{
    public static IReadOnlyList<ControllerDisplayItem> Group(IReadOnlyList<ControllerSnapshot> controllers)
    {
        if (controllers.Count == 0)
        {
            return [];
        }

        var byPath = new Dictionary<string, ControllerSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in controllers)
        {
            byPath[c.Path] = c;
        }

        var ordered = controllers
            .OrderBy(c => c.PlayerNumber > 0 ? c.PlayerNumber : c.PadId + 1)
            .ThenBy(c => c.PadId)
            .ToList();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ControllerDisplayItem>(ordered.Count);

        foreach (var c in ordered)
        {
            if (!seen.Add(c.Path))
            {
                continue;
            }

            if (c.IsJoined && !string.IsNullOrEmpty(c.JoinedWith) &&
                !string.Equals(c.JoinedWith, c.Path, StringComparison.OrdinalIgnoreCase) &&
                byPath.TryGetValue(c.JoinedWith, out var other) &&
                seen.Add(other.Path))
            {
                var left = c.IsLeft ? c : other;
                var right = c.IsLeft ? other : c;
                var player = c.PlayerNumber > 0 ? c.PlayerNumber : Math.Min(left.PadId, right.PadId) + 1;
                result.Add(new ControllerDisplayItem(player, left, right));
            }
            else
            {
                var player = c.PlayerNumber > 0 ? c.PlayerNumber : c.PadId + 1;
                result.Add(new ControllerDisplayItem(player, c, null));
            }
        }

        return result;
    }
}

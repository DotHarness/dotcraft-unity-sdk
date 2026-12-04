#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace DotCraft.UnitySdk.Samples.TowerDefense;

internal enum TowerDefenseAiOperation { Build, Upgrade, Sell, Targeting, Orbital }

internal sealed record TowerDefenseAiAction(TowerDefenseAiOperation Operation, PadInfo? Pad, bool? Accepted);

internal static class TowerDefenseActionDiagnostics
{
    internal readonly record struct State(
        MatchStatus Match, int Gold, PadInfo? Pad, int Enemies, int Kills, float OrbitalCooldown, bool OrbitalReady);

    public static State Read(TowerDefenseGame game, TowerDefenseAiOperation operation, string? padId)
    {
        PadInfo? pad = null;
        int enemies = 0;
        if (operation == TowerDefenseAiOperation.Orbital || !string.IsNullOrWhiteSpace(padId))
        {
            var overview = game.GetTacticalOverview();
            enemies = overview.ActiveEnemyCount;
            if (operation != TowerDefenseAiOperation.Orbital)
            {
                string id = padId!.Trim();
                foreach (var candidate in overview.Pads)
                {
                    if (string.Equals(candidate.PadId, id, StringComparison.OrdinalIgnoreCase))
                    {
                        pad = candidate;
                        break;
                    }
                }
            }
        }

        return new(game.Status, game.Gold, pad, enemies, game.Kills, game.OrbitalCooldown, game.OrbitalReady);
    }

    public static GameActionDiagnostic Applied(TowerDefenseAiOperation operation, State before, State after)
    {
        var changes = new List<GameActionChange>();
        Add(changes, "Gold", Number(before.Gold), Number(after.Gold));

        if (operation == TowerDefenseAiOperation.Orbital)
        {
            Add(changes, "Active enemies", Number(before.Enemies), Number(after.Enemies));
            Add(changes, "Kills", Number(before.Kills), Number(after.Kills));
            Add(changes, "Orbital cooldown (s)", Number(before.OrbitalCooldown), Number(after.OrbitalCooldown));
            return new(true, "Cast Orbital Strike.", changes);
        }

        var pad = before.Pad;
        var updated = after.Pad;
        Add(changes, "Tower type", pad?.TowerType, updated?.TowerType);
        Add(changes, "Tower level", Level(pad), Level(updated));
        Add(changes, "Targeting", pad?.Targeting, updated?.Targeting);
        string summary = operation switch
        {
            TowerDefenseAiOperation.Build => $"Built a {updated?.TowerType} tower on {pad?.PadId}.",
            TowerDefenseAiOperation.Upgrade => $"Upgraded {pad?.PadId} to level {updated?.Level}.",
            TowerDefenseAiOperation.Sell => $"Sold the {pad?.TowerType} tower on {pad?.PadId}.",
            _ => $"Set targeting on {pad?.PadId}.",
        };
        return new(true, summary, changes);
    }

    public static GameActionDiagnostic Rejected(TowerDefenseAiOperation operation, State before)
    {
        var pad = before.Pad;
        string summary = operation switch
        {
            not TowerDefenseAiOperation.Targeting when before.Match != MatchStatus.Playing =>
                "The match has ended; start a new match.",
            TowerDefenseAiOperation.Orbital when !before.OrbitalReady =>
                $"Wait for Orbital Strike cooldown ({Math.Ceiling(before.OrbitalCooldown)}s).",
            TowerDefenseAiOperation.Orbital => "Wait for active enemies before casting Orbital Strike.",
            _ when pad is null => "Choose a verified build pad (P1–P12).",
            TowerDefenseAiOperation.Build when pad.TowerType is not null =>
                $"{pad.PadId} is occupied; choose an empty pad, or upgrade or sell its tower.",
            TowerDefenseAiOperation.Build =>
                $"Choose an affordable tower: arrow (60g), frost (80g), cannon (95g), laser (120g). Available: {before.Gold}g.",
            _ when pad.TowerType is null => $"{pad.PadId} is empty; choose a pad with a tower.",
            TowerDefenseAiOperation.Upgrade when pad.Level >= 3 => $"{pad.PadId} is already level 3; upgrade a different tower.",
            TowerDefenseAiOperation.Upgrade => $"Upgrade costs {pad.UpgradeCost}g; wait until you have enough ({before.Gold}g available).",
            _ => "Choose a targeting mode: first, strongest, or closest.",
        };
        return new(false, summary);
    }

    private static void Add(List<GameActionChange> changes, string name, string? before, string? after)
    {
        if (before != after)
            changes.Add(new(name, before ?? "None", after ?? "None"));
    }

    private static string? Level(PadInfo? pad) => pad?.TowerType is not null ? Number(pad.Level) : null;
    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Number(float value) => value.ToString("R", CultureInfo.InvariantCulture);
}

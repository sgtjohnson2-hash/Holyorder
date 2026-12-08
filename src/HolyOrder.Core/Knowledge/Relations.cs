using System;
using System.Collections.Generic;
using System.Linq;

namespace HolyOrder.Core.Knowledge;

/// <summary>
/// The Order's creed, encoded as rules. Xenophobic by design: anything that is not human is unclean,
/// and humans outside the Order are suspects. All lists are configurable so the server owners can
/// tune it to whatever creature mods they pick.
/// </summary>
public sealed class Relations
{
    /// <summary>Wildcard patterns of entity codes that count as human (players are always human).</summary>
    public List<string> HumanCodes { get; set; } = new() { "*humanoid*", "*villager*", "*trader*", "*bandit*", "*human*", "*knight*" };
    /// <summary>Animals the Order hunts for food.</summary>
    public List<string> PreyCodes { get; set; } = new() { "*chicken*", "*hare*", "*pig-*", "*sheep*", "*goat*", "*deer*", "*moose*", "*fowl*", "*rabbit*", "*bighorn*", "*gazelle*" };
    /// <summary>Things never worth fighting (critters, items, projectiles).</summary>
    public List<string> IgnoredCodes { get; set; } = new() { "*butterfly*", "*fish*", "*salmon*", "*item*", "*arrow*", "*projectile*", "*bullet*", "*boat*", "*raft*", "*armorstand*", "*strawdummy*", "*firefly*" };
    /// <summary>
    /// Beasts of burden and riding: left alone (and taken in to the paddock), never cut down as unclean. Horses
    /// (Feverstone's included), donkeys. Ork war mounts (warbeasts' wargs and war boars) are NOT here: they are the
    /// enemy's cavalry and wild wargs are predators.
    /// </summary>
    public List<string> MountCodes { get; set; } = new() { "*horse*", "*foal*", "*donkey*", "*mule*" };
    /// <summary>Player names treated as brothers (Bill can add himself if he wants to walk among them).</summary>
    public List<string> BrotherPlayers { get; set; } = new();
    /// <summary>Player names tolerated (not attacked unless they attack).</summary>
    public List<string> ToleratedPlayers { get; set; } = new();
    /// <summary>If true, unknown players are Suspect (attacked inside walls). If false they are Unclean (attacked on sight).</summary>
    public bool OutsiderPlayersAreSuspects { get; set; } = true;

    /// <summary>Players who pay the tithe: protected subjects, treated as friends. Filled by the Grand Master each think.</summary>
    public HashSet<string> Subjects { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Stance Classify(string entityCode, string? playerName, bool isOrderMember)
    {
        if (isOrderMember) return Stance.Brother;
        if (playerName != null)
        {
            if (Subjects.Contains(playerName)) return Stance.Tolerated;
            if (BrotherPlayers.Contains(playerName, StringComparer.OrdinalIgnoreCase)) return Stance.Brother;
            if (ToleratedPlayers.Contains(playerName, StringComparer.OrdinalIgnoreCase)) return Stance.Tolerated;
            return OutsiderPlayersAreSuspects ? Stance.Suspect : Stance.Unclean;
        }
        if (Glob.AnyMatch(IgnoredCodes, entityCode)) return Stance.Tolerated;
        if (Glob.AnyMatch(PreyCodes, entityCode)) return Stance.Prey;
        if (!entityCode.StartsWith("warbeasts:") && Glob.AnyMatch(MountCodes, entityCode)) return Stance.Tolerated;
        if (Glob.AnyMatch(HumanCodes, entityCode)) return Stance.Suspect;
        return Stance.Unclean;
    }

    /// <summary>Grudge key: groups creatures so the Order remembers "the orcs" rather than one orc.</summary>
    public static string GroupKeyFor(string entityCode, string? playerName)
    {
        if (playerName != null) return "player:" + playerName;
        string path = entityCode.Contains(':') ? entityCode[(entityCode.IndexOf(':') + 1)..] : entityCode;
        int dash = path.IndexOf('-');
        return dash > 0 ? path[..dash] : path;
    }
}

public static class Glob
{
    public static bool AnyMatch(IEnumerable<string> patterns, string value) => patterns.Any(p => Match(p, value));

    /// <summary>Case-insensitive glob with '*' only. Domain prefixes ("game:") are optional on either side.</summary>
    public static bool Match(string pattern, string value)
    {
        if (!pattern.Contains(':') && value.Contains(':')) value = value[(value.IndexOf(':') + 1)..];
        return MatchAt(pattern.ToLowerInvariant(), 0, value.ToLowerInvariant(), 0);
    }

    private static bool MatchAt(string p, int pi, string v, int vi)
    {
        while (pi < p.Length)
        {
            if (p[pi] == '*')
            {
                pi++;
                if (pi == p.Length) return true;
                for (int k = vi; k <= v.Length; k++) if (MatchAt(p, pi, v, k)) return true;
                return false;
            }
            if (vi >= v.Length || p[pi] != v[vi]) return false;
            pi++; vi++;
        }
        return vi == v.Length;
    }
}

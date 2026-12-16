using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Learning;
using HolyOrder.Core.Tactics;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>Lessons carried from one founding to the next (see <see cref="Learning.Lessons"/>).</summary>
public sealed partial class GrandMaster
{
    /// <summary>Shared across foundings; the mod loads it from holyorder-lessons.json and saves it when it changes.</summary>
    public Lessons Lessons { get; set; } = new();
    /// <summary>Make spears before the camp stands, whatever is in sight (learned after beasts killed the unarmed).</summary>
    public bool ArmsFirst { get; set; }
    /// <summary>How far from a shaft or sinkhole a camp must be (the mod's site filter reads it).</summary>
    public int ShaftKeepAway { get; set; } = 10;

    private readonly HashSet<string> learnedThisOrder = new();
    private int unarmedBeastDeaths, starvedDeaths;

    private void Learn(string key, string words)
    {
        if (!learnedThisOrder.Add(key)) return; // once per Order is a lesson; the tenth fall in the same shaft is not ten
        Lessons.Learn(key, words);
        D.Note($"A lesson for those who come after: {words}");
    }

    /// <summary>From each death, what there is to learn.</summary>
    private void LessonsFromDeath(DeathReport d, double now)
    {
        if (d.Cause == "fall" && campFalls >= 3) Learn("shaft-falls", "never camp over a shaft or a sinkhole.");
        if (d.Cause == "starvation" && ++starvedDeaths >= 3) Learn("starved", "food before everything.");
        bool beast = d.KillerGroup != null && !D.IsHated(d.KillerGroup) && d.Cause == "battle";
        if (beast && lastWeapon.TryGetValue(d.KnightId, out var w) && w == WeaponClass.None && ++unarmedBeastDeaths >= 3)
            Learn("beast-unarmed", $"spears before bears: the {d.KillerGroup} killed us bare-handed.");
        if (lairKills >= 3) Learn("lair", "keep well away from a beast's lair.");
    }

    private void LessonsFromChest(string matchKey, bool made)
    {
        if (made) Learn("chest-made:" + matchKey, $"our first chest was made of {Short(matchKey)}.");
        else Learn("chest-gave-up:" + matchKey, $"{Short(matchKey)} for a chest was not to be had.");
    }

    /// <summary>
    /// Put what earlier Orders learned to use. announce: tell it in the chronicle (at a new founding). Safe to call on
    /// every load: it only sets knobs.
    /// </summary>
    public void ApplyLessons(bool announce)
    {
        var l = Lessons;
        ArmsFirst = l.Knows("beast-unarmed");
        ShaftKeepAway = l.Knows("shaft-falls") ? 18 : 10;
        LairKeepAway = l.Knows("lair") ? 220 : 150;
        foreach (var (g, f) in l.ThreatFactor)
            if (!D.ThreatFactor.TryGetValue(g, out var cur) || cur < f) D.ThreatFactor[g] = f;
        if (!announce) return;
        l.Foundings++;
        var told = l.Counts.Where(kv => kv.Value > 0 && l.Words.ContainsKey(kv.Key)).OrderByDescending(kv => kv.Value).Take(6).ToList();
        if (told.Count > 0)
            D.Note("The Order remembers what those before it learned: " + string.Join(" ", told.Select(kv => char.ToUpper(l.Words[kv.Key][0]) + l.Words[kv.Key][1..])));
    }

    /// <summary>Before saving: the doctrine's threat factors go into the lessons for the next Order.</summary>
    public void CarryThreats()
    {
        foreach (var (g, f) in D.ThreatFactor)
            if (f > 1.2 && (!Lessons.ThreatFactor.TryGetValue(g, out var cur) || Math.Abs(cur - f) > 0.05)) { Lessons.ThreatFactor[g] = Math.Round(f, 2); Lessons.Learn("threat:" + g, $"the {g} is more dangerous than it looks."); }
    }
}

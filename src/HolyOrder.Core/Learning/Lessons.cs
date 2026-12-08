using System;
using System.Collections.Generic;
using System.Linq;

namespace HolyOrder.Core.Learning;

/// <summary>
/// What the Order learned the hard way, kept between foundings and between worlds (Bill's plan, item 4). The doctrine
/// lives in one world's save; these lessons live beside the server config and are read by the next Order founded
/// anywhere on the server. Each lesson is a count of times it was learned; a few change how the founders go about
/// things (where they camp, what they make first, which chest they try for), and every one is told in the founding
/// chronicle, so the change is visible.
/// </summary>
public sealed class Lessons
{
    public int Version { get; set; } = 1;
    /// <summary>Lesson key -> times learned. Keys: shaft-falls, beast-unarmed, lair, starved, chest-gave-up:{key}, chest-made:{key}.</summary>
    public Dictionary<string, int> Counts { get; set; } = new();
    /// <summary>Last words of each lesson, for the chronicle.</summary>
    public Dictionary<string, string> Words { get; set; } = new();
    /// <summary>How dangerous each foe proved (the doctrine's threat factor), carried to the next Order.</summary>
    public Dictionary<string, double> ThreatFactor { get; set; } = new();
    public int Foundings { get; set; }

    public bool Knows(string key) => Counts.TryGetValue(key, out int n) && n > 0;
    public int Times(string key) => Counts.TryGetValue(key, out int n) ? n : 0;

    /// <summary>Learn it (again). Returns true the first time in this Order's life (the caller tracks that).</summary>
    public void Learn(string key, string words)
    {
        Counts[key] = Times(key) + 1;
        Words[key] = words;
        Dirty = true;
        if (Counts.Count > 200)
            foreach (var k in Counts.OrderBy(kv => kv.Value).Take(Counts.Count - 200).Select(kv => kv.Key).ToList()) { Counts.Remove(k); Words.Remove(k); }
    }

    private bool dirty;
    private bool Dirty { set => dirty = value; }
    /// <summary>Changed since last asked (the mod saves it when this says so).</summary>
    public bool TakeDirty() { bool d = dirty; dirty = false; return d; }

    /// <summary>The chest option to try first: one that was made before, never one only ever given up on.</summary>
    public int ChestRank(string matchKey) =>
        Knows("chest-made:" + matchKey) ? 0 : Knows("chest-gave-up:" + matchKey) ? 2 : 1;
}

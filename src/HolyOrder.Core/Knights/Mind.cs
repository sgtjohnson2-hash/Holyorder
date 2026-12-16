using System;
using System.Collections.Generic;
using System.Linq;

namespace HolyOrder.Core.Knights;

/// <summary>
/// Something that happened to one person and stays with them: a friend's death, a battle won, a wound, a wedding,
/// a job that kept going wrong. Feeling is how it sits with them (-1 bitter .. +1 glad); Weight how much it still
/// matters (fades with time, faster for small things). Who/Group/Place say what it was about.
/// </summary>
public sealed class Memory
{
    public double Day { get; set; }
    public string Kind { get; set; } = "";
    public long? Who { get; set; }
    public string? Group { get; set; }
    public double? X { get; set; }
    public double? Z { get; set; }
    public double Feeling { get; set; }
    public double Weight { get; set; } = 1;
    public string Text { get; set; } = "";
}

/// <summary>
/// One person's inner life (Bill: "think for themselves, goals and aspirations, memories, likes and dislikes").
/// None of it changes how hard anyone hits, how fast they walk or what they carry. It changes what they choose:
/// which work they reach for, whom they stand beside, where they will not go, what they say, whether they are
/// content enough to stay loyal.
/// </summary>
public sealed class Mind
{
    public const int MaxMemories = 24;

    /// <summary>Work they like or dislike, by kind ("gather:wood", "build", "hunt", "scout", "craft:smith"...): -1..1.</summary>
    public Dictionary<string, double> Likes { get; set; } = new();
    /// <summary>Peoples and creatures they fear or hate beyond the Order's teaching (by group key): -1 hate/fear .. 0.</summary>
    public Dictionary<string, double> Feelings { get; set; } = new();
    /// <summary>What they want from life now: knighthood, land, mastery:craft, family, holiness, freedom, wander, vengeance:group, wealth, renown.</summary>
    public string? Ambition { get; set; }
    public double AmbitionSince { get; set; }
    /// <summary>Ambitions reached, in order: a life's story.</summary>
    public List<string> Achieved { get; set; } = new();
    public List<Memory> Memories { get; set; } = new();
    /// <summary>-1 miserable .. +1 content; worked out each morning from memories, ambition, hunger and work.</summary>
    public double Mood { get; set; }
    public double LastReflectDays { get; set; } = -1;
    /// <summary>The spouse they last knew they had (a wedding is noticed when it changes).</summary>
    public long? KnownSpouse { get; set; }

    public double Like(string key)
    {
        if (string.IsNullOrEmpty(key)) return 0;
        if (Likes.TryGetValue(key, out var v)) return v;
        int colon = key.IndexOf(':');
        return colon > 0 && Likes.TryGetValue(key[..colon], out var fam) ? fam * 0.6 : 0;
    }

    public void Nudge(string key, double delta)
    {
        if (string.IsNullOrEmpty(key)) return;
        Likes[key] = Math.Clamp(Like(key) + delta, -1, 1);
        if (Likes.Count > 16) Likes.Remove(Likes.OrderBy(kv => Math.Abs(kv.Value)).First().Key);
    }

    public void Remember(Memory m)
    {
        // The same thing again strengthens the old memory instead of crowding out others.
        var same = Memories.FirstOrDefault(o => o.Kind == m.Kind && o.Who == m.Who && o.Group == m.Group && m.Day - o.Day < 3);
        if (same != null) { same.Weight = Math.Min(2, same.Weight + m.Weight * 0.5); same.Day = m.Day; return; }
        Memories.Add(m);
        if (Memories.Count > MaxMemories) Memories.Remove(Memories.OrderBy(o => o.Weight).First());
    }

    /// <summary>Faded weight of a memory now: the big things (deaths, weddings, wounds) linger for seasons.</summary>
    public static double Faded(Memory m, double now)
    {
        double halfLife = Math.Abs(m.Feeling) * m.Weight >= 0.8 ? 40 : 6;
        return m.Weight * Math.Pow(0.5, Math.Max(0, now - m.Day) / halfLife);
    }

    public IEnumerable<Memory> Vivid(double now, int n = 3) => Memories.OrderByDescending(m => Faded(m, now) * Math.Abs(m.Feeling)).Take(n);
}

/// <summary>How minds are born, how they change, and what they make people do.</summary>
public static class Minds
{
    public static readonly string[] WorkKinds = { "gather:wood", "gather:stones", "gather:food", "build", "dig", "hunt", "scout", "patrol", "farm", "craft", "fish" };

    /// <summary>A new person's leanings: partly temper, partly nothing more than who they are.</summary>
    public static Mind Born(KnightProfile p, Rng rng)
    {
        var m = new Mind();
        var t = p.Traits;
        foreach (var k in WorkKinds)
        {
            double lean = k switch
            {
                "hunt" or "patrol" => t.Courage * 0.4 + t.Zeal * 0.2 - 0.25,
                "scout" => t.Curiosity * 0.6 - 0.25,
                "build" or "dig" or "farm" or "gather:wood" or "gather:stones" => t.Diligence * 0.5 - 0.25,
                "craft" => t.Diligence * 0.3 + t.Curiosity * 0.2 - 0.25,
                _ => 0
            };
            double v = Math.Clamp(lean + (rng.NextDouble() - 0.5) * 0.9, -1, 1);
            if (Math.Abs(v) > 0.2) m.Likes[k] = Math.Round(v, 2);
        }
        return m;
    }

    /// <summary>
    /// What someone wants, given who they are now. Chosen from estate, temper, upbringing and what has happened
    /// to them; a vengeance sworn over a dead friend comes before all else while it is fresh.
    /// </summary>
    public static string ChooseAmbition(KnightProfile p, Mind m, Rng rng, double now)
    {
        var grief = m.Memories.Where(x => x.Kind == "loss" && x.Group != null && Mind.Faded(x, now) > 0.5).OrderByDescending(x => x.Weight).FirstOrDefault();
        if (grief != null && p.Traits.Zeal + p.Traits.Courage > 0.9) return "vengeance:" + grief.Group;
        var options = new List<(string, double)>();
        var t = p.Traits;
        bool fighterBelowKnight = p.IsFighter && p.Estate.Rank() < Estate.Knight.Rank();
        if (fighterBelowKnight) options.Add(("knighthood", 0.6 + t.Courage + t.Zeal * 0.5 + (p.Upbringing == "driven to redeem the name" ? 0.6 : 0)));
        if (p.Estate == Estate.Knight && p.FiefName == null) options.Add(("land", 0.8 + t.Courage * 0.5));
        if (p.Estate == Estate.Noble) options.Add(("renown", 0.5 + t.Zeal * 0.5 + (p.Upbringing == "raised proud" ? 0.5 : 0)));
        if (p.SpouseId == null && p.Adult) options.Add(("family", 0.5 + (1 - t.Zeal) * 0.4));
        if (t.Piety > 0.6 && p.Clergy < ClergyRank.Priest) options.Add(("holiness", t.Piety * 1.2));
        if (p.Estate == Estate.Serf && !p.Chartered) options.Add(("freedom", 0.3 + (1 - t.Discipline) * 0.9 + (p.Upbringing == "bitter at the name" ? 0.4 : 0)));
        if (t.Curiosity > 0.5) options.Add(("wander", t.Curiosity));
        if (p.Estate is Estate.Burgher || p.GuildCraft != null) options.Add(("wealth", 0.6 + t.Diligence * 0.4));
        var craft = m.Likes.Where(kv => kv.Value > 0.4 && kv.Key is "craft" or "build" or "farm" or "hunt").OrderByDescending(kv => kv.Value).FirstOrDefault();
        if (craft.Key != null) options.Add(("mastery:" + craft.Key, 0.4 + craft.Value + t.Diligence * 0.4));
        foreach (var done in m.Achieved) options.RemoveAll(o => o.Item1 == done && done != "renown");
        if (options.Count == 0) return "a quiet life";
        double total = options.Sum(o => o.Item2), roll = rng.NextDouble() * total;
        foreach (var (k, w) in options) { roll -= w; if (roll <= 0) return k; }
        return options[^1].Item1;
    }

    /// <summary>True once an ambition is reached (the person's own measure, not a quest log).</summary>
    public static bool Reached(string ambition, KnightProfile p) => ambition switch
    {
        "knighthood" => p.Estate.Rank() >= Estate.Knight.Rank(),
        "land" => p.FiefName != null,
        "family" => p.SpouseId != null,
        "holiness" => p.Clergy >= ClergyRank.Priest || p.Epithet == "the Devout",
        "freedom" => p.Chartered || p.Estate != Estate.Serf,
        "renown" => p.Renown >= 25 && p.Epithet != null,
        "wealth" => p.GuildRank == GuildRank.Master,
        "wander" => p.Ranger,
        _ when ambition.StartsWith("mastery:") => p.PracticeIn(PracticeFor(ambition["mastery:".Length..])) >= 150,
        _ => false
    };

    private static string PracticeFor(string like) => like == "craft" ? "craft" : like;

    /// <summary>
    /// How much this person wants this job: their likes, their ambition, and their mood. 0.6 .. 1.6.
    /// The Grand Master still decides what must be done; this decides who is keen to do it.
    /// </summary>
    public static double WorkFactor(Mind? m, string practiceKey, string label)
    {
        if (m == null) return 1;
        double f = 1 + 0.3 * m.Like(Key(practiceKey));
        if (m.Ambition is string a)
        {
            bool serves = a switch
            {
                "knighthood" or "renown" => label.StartsWith("Patrol") || label.StartsWith("Hunt") || label.StartsWith("Crusade") || label.StartsWith("Answer the call") || label.Contains("guard"),
                "land" => label.StartsWith("Crusade") || label.StartsWith("Siege") || label.StartsWith("Build"),
                "holiness" => label.Contains("chapel") || label.Contains("Chapel") || label.Contains("altar") || label.Contains("Prayer") || label.Contains("church"),
                "wander" => label.StartsWith("Scout") || label.StartsWith("Rangers") || label.StartsWith("Look for") || label.Contains("prospect"),
                "wealth" => label.Contains("market") || label.Contains("Market") || label.Contains("trade") || label.Contains("Trade"),
                _ when a.StartsWith("mastery:") => Key(practiceKey) == a["mastery:".Length..] || Key(practiceKey).StartsWith(a["mastery:".Length..]),
                _ when a.StartsWith("vengeance:") => label.StartsWith("Patrol") || label.StartsWith("Crusade") || label.StartsWith("Answer the call") || label.StartsWith("Hunt"),
                _ => false
            };
            if (serves) f *= 1.2;
        }
        // A miserable man drags his feet at everything; a content one is a little keener.
        f *= 1 + 0.15 * m.Mood;
        return Math.Clamp(f, 0.6, 1.6);
    }

    /// <summary>Work kinds as minds hold them ("gather:sticks" counts as gathering wood; "craft:knap" as craft).</summary>
    public static string Key(string practiceKey)
    {
        if (string.IsNullOrEmpty(practiceKey)) return "";
        if (practiceKey.StartsWith("craft")) return "craft";
        if (practiceKey is "gather:sticks" or "gather:wood") return "gather:wood";
        if (practiceKey is "gather:stones" or "gather:knapstone" or "gather:flint" or "gather:rock") return "gather:stones";
        if (practiceKey.StartsWith("gather:food") || practiceKey.StartsWith("forage")) return "gather:food";
        return practiceKey;
    }

    /// <summary>
    /// Mood from what weighs on them: vivid memories, how close their ambition is (or how long it has been out of
    /// reach), hunger, and whether their days are spent on work they like.
    /// </summary>
    public static double Reflect(KnightProfile p, Mind m, double now, double satiety, string? recentWorkKey)
    {
        double mem = m.Memories.Sum(x => Mind.Faded(x, now) * x.Feeling);
        double longing = m.Ambition != null && now - m.AmbitionSince > 20 ? -0.15 : 0;
        double hunger = satiety < 0.3 ? -0.4 : satiety < 0.6 ? -0.1 : 0.05;
        double work = recentWorkKey != null ? 0.15 * m.Like(recentWorkKey) : 0;
        m.Mood = Math.Clamp(Math.Tanh(mem * 0.5) * 0.7 + longing + hunger + work, -1, 1);
        // Small memories fade out of mind altogether.
        m.Memories.RemoveAll(x => Mind.Faded(x, now) < 0.05);
        m.LastReflectDays = now;
        return m.Mood;
    }

    /// <summary>A few words in their own voice about what they want and what weighs on them (for talk and /holyorder mind).</summary>
    public static string Speak(KnightProfile p, Mind m, double now, Func<long, string?> nameOf)
    {
        string want = m.Ambition switch
        {
            null or "a quiet life" => "A quiet life, if the Sun allows it.",
            "knighthood" => "To be dubbed. I've earned my spurs, or I will.",
            "land" => "Land of my own, and a hall on it.",
            "renown" => "That my name is sung when I'm gone.",
            "family" => "A wife, a hearth, children.",
            "holiness" => "To be worthy of the Sun. Perhaps the priesthood.",
            "freedom" => "To work my own strip, for myself. Free.",
            "wander" => "To see what lies past the hills.",
            "wealth" => "A full purse and a master's seal.",
            string a when a.StartsWith("mastery:") => $"To be the best at {Plain(a["mastery:".Length..])} in the Order.",
            string a when a.StartsWith("vengeance:") => $"Blood for blood. The {a["vengeance:".Length..]} will pay.",
            string a => a
        };
        var vivid = m.Vivid(now, 1).FirstOrDefault(x => Mind.Faded(x, now) > 0.2);
        string weigh = vivid == null ? "" : " " + vivid.Kind switch
        {
            "loss" when vivid.Who is long w => $"I still think of {nameOf(w) ?? "my friend"}.",
            "wound" => $"I've not forgotten the {vivid.Group ?? "day I was hurt"}.",
            "victory" => "We beat them, that day. I remember it.",
            "wedding" => "I was wed not long ago.",
            "child" => "I have a little one now.",
            "toil" => "Nothing goes right for me at that work.",
            "feast" => "That feast was a good day.",
            _ => vivid.Text
        };
        string mood = m.Mood < -0.4 ? " These are hard days." : m.Mood > 0.4 ? " The Sun is good to me." : "";
        return (want + weigh + mood).Trim();
    }

    public static string Plain(string key) => key switch
    {
        "gather:wood" => "woodcutting", "gather:stones" => "stonework", "gather:food" => "foraging", "craft" => "the crafts",
        "build" => "building", "dig" => "digging", "hunt" => "the hunt", "farm" => "farming", "scout" => "scouting", "patrol" => "patrols", "fish" => "fishing",
        _ => key
    };
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace HolyOrder.Core.Knights;

/// <summary>A noble house: a family raised to the nobility, with its own arms. Named after the family name.</summary>
public sealed class NobleHouse
{
    public string Surname { get; set; } = "";
    public string Name => "House " + Surname;
    /// <summary>Blazon, e.g. "Azure, a tower Or".</summary>
    public string Arms { get; set; } = "";
    public long? HeadId { get; set; }
    public double FoundedDays { get; set; }
    public List<string> Fiefs { get; set; } = new();
    /// <summary>Earned by deeds of its members (battles, kills, fiefs held). Feeds rivalry and alliance later.</summary>
    public int Prestige { get; set; }
    /// <summary>Standing that deeds don't show: dowries brought in, good matches made. Kept; deeds are recounted daily.</summary>
    public int Honour { get; set; }
    public long? HeirId { get; set; }
    /// <summary>For a cadet branch: the house it sprang from.</summary>
    public string? ParentHouse { get; set; }
    /// <summary>A house the Order knows only through a wife who came from it (no members of its own here).</summary>
    public bool Abroad { get; set; }
    /// <summary>What the name is known for: deed kind (valour, treachery, ...) -> how much is told of it. Fades with time.</summary>
    public Dictionary<string, double> Fame { get; set; } = new();
}

/// <summary>A promise of marriage between two houses, made by their heads, with the bride's dowry pledged.</summary>
public sealed class Betrothal
{
    public long ManId { get; set; }
    public long WomanId { get; set; }
    public double SinceDays { get; set; }
    /// <summary>Pledged in marks of account. Until the Order has coin it is honour, not goods: nothing is created.</summary>
    public int DowryMarks { get; set; }
}

/// <summary>One entry of the roll of arms that has cloth made for it: code is the item suffix, blazon the arms.</summary>
public sealed record ArmsRollEntry(string Code, string Blazon);

public static class Heraldry
{
    /// <summary>
    /// The roll of arms that exists as cloth (ashenregalia housebanner-/housetabard-{code}). Filled by the mod at load
    /// from the regalia mod's arms-roll.json; empty without it.
    /// </summary>
    public static List<ArmsRollEntry> Roll { get; set; } = new();

    /// <summary>The roll code for these arms, or null when no banner or tabard exists for them.</summary>
    public static string? CodeOf(string? arms) => arms == null ? null : Roll.FirstOrDefault(r => r.Blazon == arms)?.Code;

    /// <summary>Banner tags for placements: "house:{code}", "outlaws", "rising"; null = the Order's own banner.</summary>
    public static string? HouseTag(string? arms) => CodeOf(arms) is string c ? "house:" + c : null;

    /// <summary>
    /// Houses whose arms predate the roll take arms from it (once, on load, while it has free entries): heralds
    /// confirming arms. A house that already bears roll arms keeps them.
    /// </summary>
    public static int Confirm(IEnumerable<NobleHouse> houses, Rng rng)
    {
        if (Roll.Count == 0) return 0;
        var list = houses.ToList();
        int n = 0;
        foreach (var h in list.Where(h => CodeOf(h.Arms) == null))
        {
            var used = list.Select(x => x.Arms).ToHashSet();
            var free = Roll.Where(r => !used.Contains(r.Blazon)).ToList();
            if (free.Count == 0) break;
            h.Arms = free[rng.Next(free.Count)].Blazon;
            n++;
        }
        return n;
    }
    private static readonly string[] Metals = { "Or", "Argent" };
    private static readonly string[] Colours = { "Gules", "Azure", "Vert", "Sable", "Purpure" };
    private static readonly string[] Charges =
    {
        "a sun in splendour", "a tower", "three bells", "a sword erect", "a key", "a cross moline", "an ashen tree",
        "a lion rampant", "two keys in saltire", "a crescent", "a hart's head", "three candles", "a closed book",
        "a mailed fist", "a boar passant", "a wheel", "an eagle displayed", "a portcullis"
    };
    private static readonly string[] Ordinaries = { "", "", "", " between a chevron", " on a bend", " within a bordure" };

    /// <summary>
    /// Arms that follow the rule of tincture (metal on colour, colour on metal) and differ from every existing house.
    /// The Order's own arms ("Sable, a sun in splendour Or") are kept for the Order.
    /// </summary>
    public static string NewArms(Rng rng, IEnumerable<string> taken)
    {
        var used = new HashSet<string>(taken) { "Sable, a sun in splendour Or" };
        // Arms on the roll first: those have real banners and tabards (ashenregalia). Past the roll, free arms with no cloth.
        var free = Roll.Where(r => !used.Contains(r.Blazon)).ToList();
        if (free.Count > 0) return free[rng.Next(free.Count)].Blazon;
        for (int tries = 0; tries < 50; tries++)
        {
            bool metalField = rng.Next(2) == 0;
            string field = metalField ? rng.Pick(Metals) : rng.Pick(Colours);
            string tincture = metalField ? rng.Pick(Colours) : rng.Pick(Metals);
            string arms = $"{field}, {rng.Pick(Charges)}{rng.Pick(Ordinaries)} {tincture}";
            if (!used.Contains(arms)) return arms;
        }
        return $"{rng.Pick(Colours)}, {rng.Pick(Charges)} {rng.Pick(Metals)} (differenced)";
    }

    /// <summary>The heir by the Order's custom: eldest adult son, then eldest adult daughter, then the widow.</summary>
    public static KnightProfile? HeirOf(KnightProfile lord, IEnumerable<KnightProfile> living, bool adultsOnly = true)
    {
        var children = living.Where(c => c.FatherId == lord.EntityId || c.MotherId == lord.EntityId).Where(c => !adultsOnly || c.Adult)
            .OrderBy(c => c.Female).ThenBy(c => c.BornDays ?? c.JoinedTotalDays).ToList();
        if (children.Count > 0) return children[0];
        return adultsOnly ? living.FirstOrDefault(w => w.SpouseId == lord.EntityId && w.Adult) : null;
    }
}

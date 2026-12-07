using System;
using System.Collections.Generic;

namespace HolyOrder.Core.Knights;

/// <summary>
/// The estates of the Order. Serfs work the land and flee from battle, squires labour and train in the rear rank,
/// knights fight and lead, nobles hold land (the castle, an outpost or a village) and command.
/// </summary>
public enum Estate { Serf, Squire, Knight, Noble }

/// <summary>
/// Household and manor offices (after the English castle household: steward, marshal, chaplain; and the manor's reeve).
/// Steward: runs the economy and holds the castle when the lord rides out. Marshal: leads the men-at-arms in the field.
/// Chaplain: keeps the hours and the chapel. Reeve: a serf chosen to oversee the fields.
/// </summary>
public enum Office { None, Steward, Marshal, Chaplain, Reeve }

/// <summary>Personality axes. 0..1. They change what a knight prefers to do, never how hard he hits.</summary>
public sealed class Traits
{
    public double Zeal { get; set; }        // eagerness to fight the unclean; lowers retreat willingness
    public double Courage { get; set; }     // tolerance of bad odds
    public double Discipline { get; set; }  // holds formation, obeys muster calls quickly
    public double Diligence { get; set; }   // prefers labour (gathering, building) over idling
    public double Curiosity { get; set; }   // prefers scouting and exploring
    public double Piety { get; set; }       // prefers guarding the chapel/keep, prayer at dawn

    public static Traits Random(Rng rng)
    {
        double R() => Math.Clamp(rng.Gaussian(0.55, 0.18), 0.05, 1.0);
        return new Traits { Zeal = R(), Courage = R(), Discipline = R(), Diligence = R(), Curiosity = R(), Piety = R() };
    }
}

/// <summary>
/// What one knight is, as far as the brain is concerned.
/// Experience counts only feed job preference and rank. There is deliberately no combat or work multiplier anywhere.
/// </summary>
public sealed class KnightProfile
{
    public long EntityId { get; set; }
    public string Name { get; set; } = "";
    public Estate Estate { get; set; } = Estate.Serf;
    /// <summary>Noble title, e.g. "Grand Master", "Lord of the Eastern March". Null for commoners.</summary>
    public string? Title { get; set; }
    public Office Office { get; set; }
    /// <summary>The knight this squire serves (follows to battle, learns from).</summary>
    public long? ServesKnightId { get; set; }
    public double EstateSinceDays { get; set; }
    public Traits Traits { get; set; } = new();
    /// <summary>Counts of completed work by job kind (e.g. "gather:wood": 31). Used for preference only.</summary>
    public Dictionary<string, int> Practice { get; set; } = new();
    public int Kills { get; set; }
    public int BattlesSurvived { get; set; }
    public double JoinedTotalDays { get; set; }

    public int PracticeIn(string key) => Practice.TryGetValue(key, out int v) ? v : 0;
    public void AddPractice(string key, int n = 1) => Practice[key] = PracticeIn(key) + n;

    public bool IsFighter => Estate != Estate.Serf;

    /// <summary>Name as others call him: "Serf Odo", "Squire Odo", "Sir Odo the Stern", "Lord Odo the Stern, Grand Master".</summary>
    public string Styled => Estate switch
    {
        Estate.Serf => $"Serf {Given1}",
        Estate.Squire => $"Squire {Given1}",
        Estate.Knight => $"Sir {Name}",
        _ => $"Lord {Name}{(Title != null ? ", " + Title : "")}"
    };
    private string Given1 => Name.Split(' ')[0];

    private static readonly string[] Given =
    {
        "Aldric","Baldwin","Cedric","Godfrey","Hugh","Tancred","Raymond","Odo","Bertrand","Everard",
        "Gerard","Amalric","Roger","Walter","Geoffrey","Arnulf","Reynald","Thierry","Lothar","Anselm",
        "Benedikt","Konrad","Hermann","Ulrich","Gunther","Matthias","Osric","Leofric","Edmund","Wystan"
    };
    private static readonly string[] Epithet =
    {
        "the Pious","the Stern","of the Ashen Vale","the Unbending","the Watchful","of the Iron Psalm",
        "the Pure","Oathkeeper","the Grey","the Penitent","Flamebearer","of the Seventh Bell"
    };

    public static KnightProfile Create(long entityId, Rng rng, double nowDays) => new()
    {
        EntityId = entityId,
        Name = $"{rng.Pick(Given)} {rng.Pick(Epithet)}",
        Traits = Traits.Random(rng),
        JoinedTotalDays = nowDays
    };
}

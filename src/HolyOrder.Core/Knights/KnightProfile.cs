using System;
using System.Collections.Generic;

namespace HolyOrder.Core.Knights;

public enum Rank { Squire, Brother, Sergeant, Marshal, GrandMaster }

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
    public Rank Rank { get; set; } = Rank.Squire;
    public Traits Traits { get; set; } = new();
    /// <summary>Counts of completed work by job kind (e.g. "gather:wood": 31). Used for preference only.</summary>
    public Dictionary<string, int> Practice { get; set; } = new();
    public int Kills { get; set; }
    public int BattlesSurvived { get; set; }
    public double JoinedTotalDays { get; set; }

    public int PracticeIn(string key) => Practice.TryGetValue(key, out int v) ? v : 0;
    public void AddPractice(string key, int n = 1) => Practice[key] = PracticeIn(key) + n;

    /// <summary>Promotion follows service, not power.</summary>
    public void UpdateRank(bool isGrandMaster)
    {
        if (isGrandMaster) { Rank = Rank.GrandMaster; return; }
        int service = BattlesSurvived * 3 + Kills;
        Rank = service switch
        {
            >= 40 => Rank.Marshal,
            >= 15 => Rank.Sergeant,
            >= 3 => Rank.Brother,
            _ => Rank.Squire
        };
    }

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
        Name = $"Brother {rng.Pick(Given)} {rng.Pick(Epithet)}",
        Traits = Traits.Random(rng),
        JoinedTotalDays = nowDays
    };
}

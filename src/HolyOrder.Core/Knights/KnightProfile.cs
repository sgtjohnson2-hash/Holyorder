using System;
using System.Collections.Generic;

namespace HolyOrder.Core.Knights;

/// <summary>
/// The estates of the Order. Serfs work the land, flee from battle and are raised as a levy only when home is in danger.
/// Men-at-arms are the professional soldiers, sworn to a knight's lance; sergeants lead them and pass on orders.
/// Squires serve one knight, train at his side and are the usual road to knighthood. Knights fight and lead a lance;
/// nobles hold land (the castle, a fief, an outpost or the village) and command.
/// The numbers are stored in saves, so new estates go at the end. Use <see cref="EstateRank.Rank"/> to compare.
/// </summary>
/// <summary>Burgher (appended, so saved numbers keep their meaning): a free townsman who lives by a craft or by trade.</summary>
public enum Estate { Serf, Squire, Knight, Noble, ManAtArms, Sergeant, Burgher }

/// <summary>Standing in a craft guild.</summary>
public enum GuildRank { None, Apprentice, Journeyman, Master }

/// <summary>Holy orders of the Ashen Sun: acolytes learn the rites, priests keep a church, the bishop holds the cathedral.</summary>
public enum ClergyRank { None, Acolyte, Priest, Bishop }

public static class EstateRank
{
    /// <summary>Standing in the Order: serf 0, man-at-arms 1, sergeant 2, squire 3, knight 4, noble 5.</summary>
    public static int Rank(this Estate e) => e switch
    {
        Estate.Serf => 0, Estate.Burgher => 1, Estate.ManAtArms => 1, Estate.Sergeant => 2, Estate.Squire => 3, Estate.Knight => 4, Estate.Noble => 5, _ => 0
    };
    public static bool IsLord(this Estate e) => e is Estate.Knight or Estate.Noble;
    public static bool IsRetainer(this Estate e) => e is Estate.ManAtArms or Estate.Sergeant or Estate.Squire;
}

/// <summary>
/// Household and manor offices (after the English castle household: steward, marshal, chaplain; and the manor's reeve).
/// Steward: runs the economy and holds the castle when the lord rides out. Marshal: leads the men-at-arms in the field.
/// Chaplain: keeps the hours and the chapel. Reeve: a serf chosen to oversee the fields.
/// </summary>
/// <summary>
/// Offices of the Order's household, after the great officers of a medieval lord's household: the seneschal runs
/// the household and sits in the lord's place; the marshal leads the host; the steward keeps the castle and its
/// works; the constable commands the garrison and the gate; the chamberlain keeps the stores; the almoner feeds the
/// poor; the herald carries word between lords; the master of the horse keeps the stables; the reeve leads the serfs.
/// </summary>
public enum Office { None, Steward, Marshal, Chaplain, Reeve, Seneschal, Constable, Chamberlain, Almoner, Herald, MasterOfHorse }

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
    /// <summary>The knight this squire, man-at-arms or sergeant is sworn to: together they are his lance.</summary>
    public long? ServesKnightId { get; set; }
    public double EstateSinceDays { get; set; }
    public Traits Traits { get; set; } = new();
    /// <summary>Counts of completed work by job kind (e.g. "gather:wood": 31). Used for preference only.</summary>
    public Dictionary<string, int> Practice { get; set; } = new();
    /// <summary>The trade a serf was raised to (a practice key: gather:wood, dig, gather:stones...), from the founding kit.</summary>
    public string? Trade { get; set; }
    public int Kills { get; set; }
    public int BattlesSurvived { get; set; }
    public double JoinedTotalDays { get; set; }

    public int PracticeIn(string key) => Practice.TryGetValue(key, out int v) ? v : 0;
    public void AddPractice(string key, int n = 1) => Practice[key] = PracticeIn(key) + n;

    public bool IsFighter => Estate is not (Estate.Serf or Estate.Burgher) && Adult && Clergy == ClergyRank.None && !IsLady;
    /// <summary>A noblewoman (Bill 12-09: "Ladies should stay at camp, and not have armor"): no fights, musters or far work.</summary>
    public bool IsLady => Female && Estate.IsLord();

    // ---------------- faith and standing (see Faith, Social)
    public ClergyRank Clergy { get; set; }
    public double ClergySinceDays { get; set; }
    /// <summary>What the Order calls him for his deeds or temper ("the Bold"), earned with renown.</summary>
    public string? Epithet { get; set; }
    /// <summary>Reputation: deeds, battles, ceremonies, works. Feeds epithets, marriages and grants; never stats.</summary>
    public int Renown { get; set; }
    /// <summary>How the name of his house shaped him as he grew up ("driven to redeem the name", "raised proud"...).</summary>
    public string? Upbringing { get; set; }
    /// <summary>Friendship (+) and grudges (-) toward other members, -100..100. Only the strongest few are kept.</summary>
    public Dictionary<long, int> Bonds { get; set; } = new();
    /// <summary>Likes, fears, ambition, memories, mood (made on first need for old saves).</summary>
    public Mind? Mind { get; set; }
    public int BondWith(long other) => Bonds.TryGetValue(other, out int b) ? b : 0;
    public bool IsAdult => Adult;
    public string FirstName => Given1;

    // ---------------- family (see Family)
    public bool Female { get; set; }
    /// <summary>Family name, from the father. Noble houses are named after it.</summary>
    public string Surname { get; set; } = "";
    public long? FatherId { get; set; }
    public long? MotherId { get; set; }
    public long? SpouseId { get; set; }
    /// <summary>The family a married woman was born into (her house, for alliances), before she took her husband's name.</summary>
    public string? MaidenSurname { get; set; }
    /// <summary>A serf who won a charter in a rising (or whose people did).</summary>
    public bool Chartered { get; set; }
    /// <summary>Guild membership: the craft (a recipe method, e.g. "smith"), the rank, and an apprentice's master.</summary>
    public string? GuildCraft { get; set; }
    public GuildRank GuildRank { get; set; }
    public long? MasterId { get; set; }
    /// <summary>Day of birth for those born in the Order; null for those who came to it grown.</summary>
    public double? BornDays { get; set; }
    /// <summary>Children don't fight, take service or marry, and only do light work.</summary>
    public bool Adult { get; set; } = true;
    public double? PregnantSinceDays { get; set; }
    /// <summary>The fief this member lives and works on; null = the motherhouse.</summary>
    public string? FiefName { get; set; }
    /// <summary>A man of the motherhouse posted to hold a waystation on a road (in rotation).</summary>
    public string? PostedAt { get; set; }
    /// <summary>Where this member's work is: a waystation post, a fief, or (null) the motherhouse.</summary>
    public string? Seat => PostedAt != null ? "post:" + PostedAt : FiefName;

    /// <summary>What he fights with, set each think from his gear: "archer", "crossbowman", "gunner", "pikeman" or null (sword and shield).</summary>
    public string? Arm { get; set; }

    /// <summary>Name as others call him: "Serf Odo", "Archer Odo", "Sergeant Odo", "Squire Odo", "Sir Odo the Stern", "Lord Odo the Stern, Grand Master".</summary>
    /// <summary>A Ranger of the Order: any birth, chosen for proven bow, woodcraft and sword.</summary>
    public bool Ranger { get; set; }
    /// <summary>Evenings spent at the tavern in the Rangers' company: such a man is more readily chosen as a Ranger.</summary>
    public int TavernNights { get; set; }
    public double RangerSinceDays { get; set; }
    /// <summary>Set when he has left the Order as a rebel or brigand: how he is now known.</summary>
    public string? OutlawTitle { get; set; }

    public string Styled => OutlawTitle ?? (!Adult ? $"Young {Given1}" : Ranger && Estate.Rank() < Estate.Knight.Rank() && Clergy == ClergyRank.None ? $"Ranger {Given1}" : Clergy switch
    {
        ClergyRank.Acolyte => $"Acolyte {Given1}",
        ClergyRank.Priest => $"{(Female ? "Mother" : "Father")} {Given1}{(Title != null ? ", " + Title : "")}",
        ClergyRank.Bishop => $"Bishop {Given1}{(Title != null ? ", " + Title : "")}",
        _ => LayStyle + (Ranger ? ", Ranger" : "")
    });

    private string Ep => Epithet != null ? " " + Epithet : "";

    private string LayStyle => Estate switch
    {
        Estate.Serf => $"Serf {Given1}",
        Estate.Burgher => $"{(GuildRank == GuildRank.Master ? "Master" : Female ? "Goodwife" : "Goodman")} {Name}{(Title != null ? ", " + Title : "")}",
        Estate.ManAtArms => Arm switch { "archer" => "Archer", "crossbowman" => "Crossbowman", "gunner" => "Gunner", "pikeman" => "Pikeman", _ => "Man-at-arms" } + " " + Given1,
        Estate.Sergeant => $"Sergeant {Given1}",
        Estate.Squire => $"Squire {Given1}",
        Estate.Knight => $"{(Female ? "Dame" : "Sir")} {Name}{Ep}",
        _ => $"{(Female ? "Lady" : "Lord")} {Name}{Ep}{(Title != null ? ", " + Title : "")}"
    };
    private string Given1 => Name.Split(' ')[0];

    public static readonly string[] GivenFemale =
    {
        "Adela","Matilda","Isolde","Agnes","Edith","Hildegard","Beatrix","Cecily","Emma","Gisela",
        "Ida","Juliana","Margery","Rohesia","Sibyl","Alys","Ermengarde","Heloise","Wynflaed","Osanna"
    };
    public static readonly string[] Surnames =
    {
        "Varne","Ashdown","Coldwell","Thornby","Marrow","Greyholt","Stonebridge","Hallow","Wexley","Brand",
        "Candlemoor","Morrow","Penwick","Ravel","Saltmarsh","Tollen","Underhill","Wyck","Yarrow","Fenn",
        "Blackmere","Dunholt","Emberley","Gall","Harrowgate","Ironside","Kell","Lorne","Mottram","Quarry"
    };
    private static readonly string[] Given =
    {
        "Aldric","Baldwin","Cedric","Godfrey","Hugh","Tancred","Raymond","Odo","Bertrand","Everard",
        "Gerard","Amalric","Roger","Walter","Geoffrey","Arnulf","Reynald","Thierry","Lothar","Anselm",
        "Benedikt","Konrad","Hermann","Ulrich","Gunther","Matthias","Osric","Leofric","Edmund","Wystan"
    };
    private static readonly string[] Epithets =
    {
        "the Pious","the Stern","of the Ashen Vale","the Unbending","the Watchful","of the Iron Psalm",
        "the Pure","Oathkeeper","the Grey","the Penitent","Flamebearer","of the Seventh Bell"
    };

    /// <summary>A grown newcomer: given name by sex, a family name of his own.</summary>
    public static KnightProfile Create(long entityId, Rng rng, double nowDays, bool female = false, string? surname = null)
    {
        string sn = surname ?? rng.Pick(Surnames);
        return new KnightProfile
        {
            EntityId = entityId,
            Female = female,
            Surname = sn,
            Name = $"{rng.Pick(female ? GivenFemale : Given)} {sn}",
            Traits = Traits.Random(rng),
            JoinedTotalDays = nowDays
        };
    }

    public static string PickGiven(Rng rng, bool female) => rng.Pick(female ? GivenFemale : Given);

    /// <summary>An epithet the Order gives a man for his deeds or temper (used at the accolade).</summary>
    public static string PickEpithet(Rng rng) => rng.Pick(Epithets);
}

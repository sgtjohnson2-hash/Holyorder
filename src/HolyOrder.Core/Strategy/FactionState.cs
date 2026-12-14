using System.Collections.Generic;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Learning;

namespace HolyOrder.Core.Strategy;

/// <summary>Everything about the Order that must survive a server restart. Serialised as JSON by the mod.</summary>
public sealed class FactionState
{
    public string Name { get; set; } = "Order of the Ashen Sun";
    /// <summary>For a realm that broke away: the faction it broke from, and the name of the band it is there.</summary>
    public string? ParentFaction { get; set; }
    public string? BandName { get; set; }
    /// <summary>"order", "kingdom" (a rebel baron's realm) or "commune" (serfs who seized land and rule themselves).</summary>
    public string Polity { get; set; } = "order";
    /// <summary>A breakaway realm's form of rule, succession law and ruler's temper (null for the Order).</summary>
    public Polity? Rule { get; set; }
    /// <summary>Terms won by risen serfs, if any; may be torn up later.</summary>
    public Charter? Charter { get; set; }
    /// <summary>When ringleaders were last hanged (terror that fades, like a ruin's).</summary>
    public double LastReprisalDays { get; set; } = -1;
    /// <summary>The chartered town (the village grown up), its guilds and its merchant houses.</summary>
    public Town? Town { get; set; }
    public List<Guild> Guilds { get; set; } = new();
    public List<MerchantHouse> MerchantHouses { get; set; } = new();
    public double LastTownPetitionDays { get; set; } = -100;
    /// <summary>The counting house: accounts of members, guilds and players, all backed by coin in the treasury chest.</summary>
    public Dictionary<string, Account> Ledger { get; set; } = new();
    public double MoneyStartedDays { get; set; } = -1;
    public double LastPaydayDays { get; set; } = -1;
    public double LastReputeDays { get; set; } = -1;
    /// <summary>Secret cults among the people (and ended ones, for the record).</summary>
    public List<Cult> Cults { get; set; } = new();
    public int LastCultId { get; set; }
    public double LastCultDays { get; set; } = -1;
    /// <summary>Holy dead whom the faithful may come to venerate.</summary>
    public List<Venerable> Venerable { get; set; } = new();
    /// <summary>A great beast (from another mod) last seen near home: code, when, where.</summary>
    public string? BeastSeen { get; set; }
    public double BeastSeenDays { get; set; }
    public V3? BeastPos { get; set; }
    /// <summary>Lairs of wild beasts seen (wyrmbond dragons).</summary>
    public List<V3> Lairs { get; set; } = new();
    /// <summary>Men sent out at a call to arms.</summary>
    public List<Muster> Musters { get; set; } = new();
    public int LastMusterId { get; set; }
    /// <summary>The Rangers' lodges and hideouts out in the wilds.</summary>
    public List<RangerPlace> RangerPlaces { get; set; } = new();
    public CastleStage? Tavern { get; set; }
    public BlockPos3? TavernCenter { get; set; }
    public bool TavernDone { get; set; }
    public double LastTavernNightDays { get; set; } = -1;
    /// <summary>The opening: the cave or ruin the founders took shelter in ("open" if none was found), where the band is, when they arrived.</summary>
    public BlockPos3? Shelter { get; set; }
    /// <summary>When the present home was chosen (game days); -1 for saves from before 0.8.155.</summary>
    public double HomeSinceDays { get; set; } = -1;
    /// <summary>Times the camp moved to be near reeds or clay for its chest (see GrandMaster.MoveForChest).</summary>
    public int ChestMoves { get; set; }
    /// <summary>Camp sites given up because nobody could reach them on foot. Never chosen again.</summary>
    public List<BlockPos3> AbandonedSites { get; set; } = new();
    /// <summary>The hall's cellar is dug and its chest spot has been handed back for the chest (see GrandMaster.PlanCellar).</summary>
    public bool CellarChestPlanned { get; set; }
    /// <summary>The cellar's doorway has been handed back for a door (a room only cools once a solid door closes it).</summary>
    public bool CellarDoorPlanned { get; set; }
    /// <summary>The Order fled its camp and is scattered in groups looking for each other (null when together).</summary>
    public RoutState? Rout { get; set; }
    /// <summary>Deaths since the founding by cause (battle, fall, starvation, drown, fire, the Murmur, unknown): /holyorder score.</summary>
    public Dictionary<string, int> DeathCauses { get; set; } = new();
    /// <summary>Ork clans (wyrmbond) and how the Order stands with each: clan id -> dealings.</summary>
    public Dictionary<int, ClanDealings> Clans { get; set; } = new();
    public string ShelterKind { get; set; } = "";
    public V3? BandAt { get; set; }
    public double ArrivedDays { get; set; } = -1;
    /// <summary>Murmur 0.3.1's buried heart: the trench being dug to find it, and the spots already dug.</summary>
    public CastleStage? HeartDig { get; set; }
    public List<BlockPos3> HeartDigsDone { get; set; } = new();
    public Dictionary<long, KnightProfile> Knights { get; set; } = new();
    public long? GrandMasterId { get; set; }

    public BlockPos3? Home { get; set; }
    public V3 GateDirection { get; set; } = new(0, 0, 1);
    public List<CastleStage> Layout { get; set; } = new();
    /// <summary>Keys "x,y,z" of blueprint blocks confirmed placed.</summary>
    public HashSet<string> Placed { get; set; } = new();
    public int CompletedStage { get; set; } = -1;

    public List<Outpost> Outposts { get; set; } = new();
    /// <summary>Land granted to knights, each with its own castle works.</summary>
    public List<Fief> Fiefs { get; set; } = new();
    /// <summary>Players who have paid the tithe (or were warned to), by name.</summary>
    public Dictionary<string, Subject> Subjects { get; set; } = new(System.StringComparer.OrdinalIgnoreCase);
    /// <summary>Where the tithe chest stands (by the gate, outside the walls), once planned.</summary>
    public BlockPos3? TitheChest { get; set; }
    /// <summary>The village church (built once the village has a few houses).</summary>
    public CastleStage? Church { get; set; }
    public bool ChurchDone { get; set; }
    /// <summary>The cathedral's campaigns, and how many are finished (-1 none).</summary>
    public List<CastleStage> Cathedral { get; set; } = new();
    public int CathedralStage { get; set; } = -1;
    /// <summary>Rites on the calendar: dubbings, weddings, funerals, fealty, ordinations, holy-day services.</summary>
    public List<Ceremony> Ceremonies { get; set; } = new();
    /// <summary>Standing between noble houses, key "A|B" (alphabetical): alliance +, rivalry -.</summary>
    public Dictionary<string, int> HouseRelations { get; set; } = new();
    public List<Betrothal> Betrothals { get; set; } = new();
    /// <summary>The last council sessions, newest last.</summary>
    public List<string> CouncilLog { get; set; } = new();
    public double LastCourtshipDays { get; set; } = -1;
    /// <summary>Month and day of the founding (its anniversary is a feast). 0 = not yet known.</summary>
    public int FoundedMonth { get; set; }
    public int FoundedDayOfMonth { get; set; }
    public List<RoadWork> Roads { get; set; } = new();
    // News: what happened, who carries which version of it, what each seat knows, letters and birds on the way.
    public Dictionary<int, NewsItem> NewsItems { get; set; } = new();
    public int LastNewsId { get; set; }
    public Dictionary<long, Dictionary<int, Heard>> Carrying { get; set; } = new();
    public Dictionary<string, Dictionary<int, Heard>> SeatNews { get; set; } = new();
    public List<Letter> Letters { get; set; } = new();
    public List<Flight> Flights { get; set; } = new();
    public List<Loft> Lofts { get; set; } = new();
    // Strife: those who left the Order (rebels, brigands, risen serfs), their bands, the slighted holds and the ruins.
    public Dictionary<long, KnightProfile> Outlaws { get; set; } = new();
    public List<OutlawBand> Bands { get; set; } = new();
    public List<Slighting> Slightings { get; set; } = new();
    public List<Ruin> Ruins { get; set; } = new();
    /// <summary>Newcomers who joined for food (the founding band). -1 = not counted yet (older saves).</summary>
    public int Recruited { get; set; } = -1;
    public double HungryDays { get; set; }
    public double LastHungerCheckDays { get; set; } = -1;
    public double StrikeUntilDays { get; set; } = -1;
    public double LastStrifeDays { get; set; }
    public List<Waystation> Waystations { get; set; } = new();
    /// <summary>Noble houses by family name.</summary>
    public Dictionary<string, NobleHouse> Houses { get; set; } = new();
    /// <summary>Soil cells the Order farms (the block that becomes farmland).</summary>
    public List<FieldPlot> Fields { get; set; } = new();
    public List<CastleStage> Village { get; set; } = new();
    public string VillageName { get; set; } = "";
    /// <summary>Where we have repeatedly seen an enemy group in numbers: their likely home.</summary>
    public Dictionary<string, EnemyIntel> Intel { get; set; } = new();
    public List<ResourceMemory> Resources { get; set; } = new();
    /// <summary>What a man has seen far from home and not yet told: known to the Order only when he gets back.</summary>
    public Dictionary<long, List<ResourceMemory>> UntoldFinds { get; set; } = new();
    public Doctrine Doctrine { get; set; } = new();

    /// <summary>Where each workshop goes (assigned at founding).</summary>
    public Dictionary<string, BlockPos3> StationSpots { get; set; } = new();
    public List<TimedProcess> Processes { get; set; } = new();
    /// <summary>Liquids the Order has made (beer, brine, lime water, ...), by code, in portions. Kept in the barrels at home.</summary>
    public Dictionary<string, int> Cellar { get; set; } = new();
    /// <summary>Murmur blight the Order knows of, by block key.</summary>
    public Dictionary<string, BlightSite> Blight { get; set; } = new();
    public List<CastleStage> Paddocks { get; set; } = new();
    /// <summary>Animals the Order keeps: entity id -> what we know (assigned rider, saddle-breaking progress).</summary>
    public Dictionary<long, KeptAnimal> Herd { get; set; } = new();
    /// <summary>The serfs whose work is the herd (feeding, eggs, milking, traps, slaughter, watching).</summary>
    public HashSet<long> Herdsmen { get; set; } = new();
    /// <summary>Baited animal traps set out by the herdsmen.</summary>
    public List<TrapRecord> Traps { get; set; } = new();
    /// <summary>Shore spot where boats are built and moored, once water has been found near home.</summary>
    public BlockPos3? Dock { get; set; }
    public List<long> Fleet { get; set; } = new();
    /// <summary>Coastline/lands surveyed by explorers: cell key -> day explored.</summary>
    public Dictionary<string, double> Explored { get; set; } = new();
    public List<SiegeState> Sieges { get; set; } = new();

    /// <summary>Everyone who ever lived in the Order, by entity id: the lineage outlives the living.</summary>
    public Dictionary<long, PersonRecord> People { get; set; } = new();
    public double LastWeddingDays { get; set; } = -100;
    public double LastFamilyDays { get; set; } = -1;
    public int TotalBorn { get; set; }

    public double FoundedDays { get; set; } = -1;
    /// <summary>
    /// Stamped on every body of this founding (entity attribute holyorderFounding). Bodies stamped otherwise, or not
    /// at all, are leftovers of an Order that was reset while they were unloaded. Null for worlds founded before 0.8.20.
    /// </summary>
    public string? FoundingId { get; set; }
    public int TotalRecruited { get; set; }
    public int TotalFallen { get; set; }
    public double LastRecruitDays { get; set; } = -100;
    public double LastCrusadeDays { get; set; } = -100;

    public static string Key(BlockPos3 p) => $"{p.X},{p.Y},{p.Z}";
}

public sealed class Outpost
{
    public BlockPos3 Center { get; set; }
    public string Name { get; set; } = "";
    public CastleStage Layout { get; set; } = new(1, "Outpost", new());
    public double FoundedDays { get; set; }
}

/// <summary>
/// A field. The demesne (the lord's land, worked by serfs as week-work) is three plots on the three-field rotation:
/// each year one lies fallow. Village strips belong to the serf households.
/// </summary>
/// <summary>A player and the tithe: what he has paid, until when he is protected, where his camp is.</summary>
public sealed class Subject
{
    public string Name { get; set; } = "";
    /// <summary>Protected (a subject) until this day. Before it, the Order defends him and his camp.</summary>
    public double PaidUntilDays { get; set; } = -1;
    public double TotalPaid { get; set; }
    public V3? Camp { get; set; }
    /// <summary>First seen inside the Order's lands without paying (grace starts here); -1 = not yet.</summary>
    public double FirstSeenUnpaidDays { get; set; } = -1;
    public double LastWarnedSeconds { get; set; } = -1000;
    public bool WasInside { get; set; }
    public bool IsProtected(double now) => now < PaidUntilDays;
}

/// <summary>A road from the motherhouse to a fief.</summary>
public sealed class RoadWork
{
    public string To { get; set; } = "";
    public List<Placement> Cells { get; set; } = new();
    public bool Done { get; set; }
}

/// <summary>A small fort on a road, held by one man in rotation.</summary>
public sealed class Waystation
{
    public string Name { get; set; } = "";
    public string Road { get; set; } = "";
    public BlockPos3 Center { get; set; }
    public CastleStage Layout { get; set; } = new(51, "Waystation", new());
    public bool Done { get; set; }
    public long? GarrisonId { get; set; }
    public double PostedSinceDays { get; set; }
}

public sealed class FieldPlot
{
    public string Name { get; set; } = "";
    public bool Demesne { get; set; }
    public int RotationIndex { get; set; }
    public List<BlockPos3> Cells { get; set; } = new();
    public bool IsFallow(int year) => Demesne && year % 3 == RotationIndex;
}

public sealed class EnemyIntel
{
    public string Group { get; set; } = "";
    public V3 LastSeen { get; set; }
    public double LastSeenDays { get; set; }
    public int MaxSeenTogether { get; set; }
    public int Sightings { get; set; }
    public int RaidsOnUs { get; set; }
    public int TimesWeBeatThem { get; set; }
    public int TimesTheyBeatUs { get; set; }
    /// <summary>Their fort or camp, if seen: built blocks around where they gather.</summary>
    public V3? Stronghold { get; set; }
    public int StrongholdSize { get; set; }
    public int StrongholdWallHeight { get; set; }
    public List<BlockPos3> StrongholdWalls { get; set; } = new();
}

public sealed class BlightSite
{
    public BlockPos3 Pos { get; set; }
    public bool Heart { get; set; }
    public bool Pod { get; set; }
    public bool Tower { get; set; }
    public bool Tree { get; set; }
    public int Size { get; set; }
    public double LastSeenDays { get; set; }
    public int BurnAttempts { get; set; }
}

public sealed class TrapRecord
{
    public BlockPos3 Pos { get; set; }
    public double SetDays { get; set; }
    public double CheckedDays { get; set; }
    /// <summary>What it was set for (the animal family).</summary>
    public string For { get; set; } = "";
}

public sealed class KeptAnimal
{
    public long EntityId { get; set; }
    public string Code { get; set; } = "";
    public long? RiderId { get; set; }
    public double AcquiredDays { get; set; }
    public bool Penned { get; set; }
}

/// <summary>An enemy stronghold the Order has decided to take.</summary>
public sealed class SiegeState
{
    public string Group { get; set; } = "";
    public V3 Target { get; set; }
    public BlockPos3? Camp { get; set; }
    public double StartedDays { get; set; }
    /// <summary>Wall blocks seen between the camp and the enemy (what must be breached or climbed).</summary>
    public List<BlockPos3> WallBlocks { get; set; } = new();
    public List<BlockPos3> Breach { get; set; } = new();
    public string Phase { get; set; } = "invest"; // invest -> camp -> assault -> done
    public int Assaults { get; set; }
}

public sealed class ResourceMemory
{
    public string Kind { get; set; } = "";
    public BlockPos3 Pos { get; set; }
    public double SeenDays { get; set; }
    public int Failures { get; set; }
    /// <summary>What it was, in a word (for game: the animal).</summary>
    public string? Note { get; set; }
}


/// <summary>A camp given up in flight: who went with whom, where each group camps, where they agreed to meet.</summary>
public sealed class RoutState
{
    public double StartDays { get; set; }
    public V3 OldHome { get; set; }
    public string Cause { get; set; } = "";
    public string? Threat { get; set; }
    /// <summary>Where the lords said to meet, if scattered: away from the danger, about two hundred blocks out.</summary>
    public V3 Rally { get; set; }
    public List<RoutGroup> Groups { get; set; } = new();
    /// <summary>Men cut off from every company: since when (game days), and whether they have given up searching.</summary>
    public Dictionary<long, double> LostSince { get; set; } = new();
}

public sealed class RoutGroup
{
    public int Id { get; set; }
    public long LeaderId { get; set; }
    public List<long> Members { get; set; } = new();
    /// <summary>The way they ran.</summary>
    public V3 Dir { get; set; }
    /// <summary>Where they stopped and made a rough camp (null while still on the run).</summary>
    public V3? Camp { get; set; }
    public double CampDays { get; set; } = -1;
    /// <summary>Joined another group (its Id), or -1.</summary>
    public int MergedInto { get; set; } = -1;
    /// <summary>Moved their camp to the rally point once.</summary>
    public bool WentToRally { get; set; }
    /// <summary>Times the leader's way on failed (no path): at three the company halts where it is.</summary>
    public int FleeFails { get; set; }
}

/// <summary>What the Order remembers of one ork clan: what it said to them, what they brought, what it cost.</summary>
public sealed class ClanDealings
{
    public string Name { get; set; } = "";
    public double FirstMetDays { get; set; } = -1;
    public double TruceDays { get; set; } = -1;
    public double WarDays { get; set; } = -1;
    public int Trades { get; set; }
    public int Refusals { get; set; }
    public int EnvoysAttacked { get; set; }
    public double LastSaidDays { get; set; } = -1;
}

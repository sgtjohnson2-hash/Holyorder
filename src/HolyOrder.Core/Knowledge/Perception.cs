using System.Collections.Generic;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Knowledge;

/// <summary>How the Order sees another creature. Decided by <see cref="Relations"/>.</summary>
public enum Stance
{
    Brother,      // member of the Order
    Tolerated,    // allowed nearby (e.g. passive animals, configured friendly players)
    Suspect,      // non-member human: warned, attacked if he lingers inside the walls
    Unclean,      // non-human sapient or monster: attacked on sight when odds allow
    Prey          // huntable animal, a food source
}

/// <summary>Live state of one of our knights, filled in by the mod each think tick.</summary>
public sealed class KnightState
{
    /// <summary>Livery items (crafted surcoats, mantles, robes, coifs) this member carries: he wears what he has.</summary>
    public HashSet<string> Livery { get; init; } = new();
    public long EntityId { get; init; }
    public V3 Pos { get; init; }
    public float Health { get; init; }
    public float MaxHealth { get; init; }
    public bool Alive { get; init; } = true;
    public WeaponProfile Weapon { get; init; } = WeaponProfile.Unarmed;
    /// <summary>Backup weapon (e.g. sword carried while holding a bow).</summary>
    public WeaponProfile? Sidearm { get; init; }
    public bool HasShield { get; init; }
    /// <summary>
    /// He carries a weapon made for fighting (sword, spear, club, bow, gun), not only a work tool. A pick or shovel has an
    /// attack power and counts as a Melee weapon in Weapon, but a man who has only that is a labourer in the line
    /// (bench08132: nearly every death was a squire or man-at-arms fighting with a pickaxe, shovel or knife).
    /// </summary>
    public bool RealWeapon { get; init; } = true;
    public double ArmorCoverage { get; init; }   // 0..1, fraction of head/body/legs slots filled
    public double Satiety { get; init; } = 1;     // 0..1
    public int FreeSlots { get; init; }
    public bool HasAxe { get; init; }
    public bool HasPickaxe { get; init; }
    public bool HasShovel { get; init; }
    public bool HasKnife { get; init; }
    public bool HasHoe { get; init; }
    /// <summary>Item key -> count carried by this knight (hands, armour, pack).</summary>
    public Dictionary<string, int> Carried { get; init; } = new();
    /// <summary>Satiety of the food in his pack (what he and those beside him can eat from).</summary>
    public double PackFood { get; init; }
    /// <summary>Riding an animal (entity id of the mount) or sitting in a boat.</summary>
    public long? MountId { get; init; }
    public bool IsMounted => MountId != null;
    public bool InBoat { get; init; }
    /// <summary>Murmur blight infection 0..1 (at 1 he dies and rises as a thrall).</summary>
    public double Infection { get; init; }
    /// <summary>Held captive by an ork clan (wyrmbond): he stays at the pen and does not fight until freed.</summary>
    public bool Captive { get; init; }
    public V3? Pen { get; init; }
    /// <summary>Entity variant is female (the mod reads it from the entity code).</summary>
    public bool Female { get; init; }
    public string? CurrentJobId { get; init; }
    public bool JobFinishedOrFailed { get; init; }
    public string? LastJobFailure { get; init; }
    public double HealthFraction => MaxHealth <= 0 ? 0 : Health / MaxHealth;
}

/// <summary>Another creature someone in the Order can currently see (line of sight checked by the mod).</summary>
public sealed class Sighting
{
    public long EntityId { get; init; }
    public string Code { get; init; } = "";
    public string? PlayerName { get; init; }
    public bool IsPlayer => PlayerName != null;
    public V3 Pos { get; init; }
    public float Health { get; init; }
    public float MaxHealth { get; init; }
    public WeaponClass WeaponClass { get; init; } = WeaponClass.Melee;
    public float WeaponDamage { get; init; } = 2;
    public Stance Stance { get; set; }
    /// <summary>For a man of another of the mod's factions (the Order, a rebel kingdom): that faction's name.</summary>
    public string? Faction { get; set; }
    /// <summary>Faction key used for remembering grudges: "player:Name" or the entity code family ("orc", "drifter").</summary>
    public string GroupKey { get; set; } = "";
    public long? TargetingEntityId { get; init; }
    /// <summary>A creature tamed or bonded by a player (wyrmbond's dragons): left alone unless it attacks first.</summary>
    public bool Tamed { get; init; }
    /// <summary>The lair a wild creature guards, if it has one (wyrmbond).</summary>
    public V3? Lair { get; init; }
    public bool IsMounted { get; init; }
}

/// <summary>A trader (vanilla or modded) near home: what he buys and sells, at his own prices, in rusty gears.</summary>
public sealed class TraderSighting
{
    public long EntityId { get; init; }
    public V3 Pos { get; init; }
    public int Assets { get; init; }
    /// <summary>Item code -> (price each, how many he will still take/give).</summary>
    public Dictionary<string, (int Price, int Stock)> Buys { get; init; } = new();
    public Dictionary<string, (int Price, int Stock)> Sells { get; init; } = new();
}

/// <summary>An animal near home or seen by a knight.</summary>
public sealed class AnimalSighting
{
    public long EntityId { get; init; }
    public string Code { get; init; } = "";
    public V3 Pos { get; init; }
    public int Generation { get; init; }
    public bool IsBaby { get; init; }
    public bool CanLead { get; init; }       // takes a rope
    public bool Rideable { get; init; }
    public bool HasSaddle { get; init; }
    public bool HasBridle { get; init; }
    public int SaddleBreaksLeft { get; init; }
    public double LastSaddleBreakDays { get; init; }
    public long? RiderId { get; init; }
    public long? LeadBy { get; init; }
    public bool Milkable { get; init; }
    public bool Hungry { get; init; }
    /// <summary>Sex from the entity code (-male/-female, rooster/hen). Both false = unknown.</summary>
    public bool Male { get; init; }
    public bool Female { get; init; }
    /// <summary>Gave birth in the last 21 days, not milked today, calm: a bucket of milk now (EntityBehaviorMilkable).</summary>
    public bool CanMilkNow { get; init; }
    /// <summary>A baited trap can catch it: "small" = reed basket trap, "large" = trap crate (entity attribute trappable).</summary>
    public bool TrapSmall { get; init; }
    public bool TrapLarge { get; init; }
    public float Health { get; init; }
}

/// <summary>A boat the Order owns or has found.</summary>
/// <summary>A patch of Murmur blight seen by a knight. Hearts can only be killed by fire; pods hatch crawlers.</summary>
public sealed class BlightSighting
{
    public BlockPos3 Pos { get; init; }
    public bool Heart { get; init; }
    public bool Pod { get; init; }
    /// <summary>A rot spire (Murmur 0.2): Pos is its base, where it must be burned.</summary>
    public bool Tower { get; init; }
    /// <summary>A rotted tree or grove (Murmur 0.2): Pos is the lowest rotted log, where fire takes it.</summary>
    public bool Tree { get; init; }
    /// <summary>A drifting spore cloud: no weapon touches it; keep away. Fire under it or rain kills it.</summary>
    public bool SporeCloud { get; init; }
    /// <summary>Blight blocks seen in this patch.</summary>
    public int Size { get; init; }
}

public sealed class BoatSighting
{
    public long EntityId { get; init; }
    public string Code { get; init; } = "";
    public V3 Pos { get; init; }
    public int Seats { get; init; }
    public int Occupied { get; init; }
    public bool UnderConstruction { get; init; }
    public int ConstructionStage { get; init; }
    public int ConstructionStages { get; init; }
}

/// <summary>Built (non-natural) blocks seen around an enemy group: their camp or fort.</summary>
public sealed class StructureSighting
{
    public string Group { get; init; } = "";
    public V3 Center { get; init; }
    public int BlockCount { get; init; }
    /// <summary>Wall/door blocks on the side facing the Order (candidates to breach or scale).</summary>
    public List<BlockPos3> Walls { get; init; } = new();
    public int WallHeight { get; init; }
}

/// <summary>Something worth harvesting that a knight noticed while walking around.</summary>
/// <summary>A resource someone saw. SeenBy: who; far from home, it is only known once he brings word back.</summary>
public sealed record ResourceSighting(string Kind, BlockPos3 Pos, double SeenAtDays, long? SeenBy = null);

/// <summary>A candidate place to found the castle, with terrain features measured by the mod.</summary>
public sealed class SiteSurvey
{
    public BlockPos3 Center { get; init; }
    public double Flatness { get; init; }          // 0..1, 1 = perfectly flat 24x24
    public double RelativeElevation { get; init; } // blocks above the surrounding average (high ground)
    public double WaterDistance { get; init; }     // blocks to nearest water
    public double WoodDensity { get; init; }       // 0..1
    public double StoneAccess { get; init; }       // 0..1 (exposed rock / gravel nearby)
    public double DangerNearby { get; init; }      // from the learned danger map
}

/// <summary>Everything the brain is told on one think tick. Pure data.</summary>
public sealed class WorldSnapshot
{
    public double TotalDays { get; init; }
    public double HourOfDay { get; init; }
    public int Year { get; init; }
    /// <summary>Day of the year from 0, and days per month, from the server's calendar (for the holy days).</summary>
    public int DayOfYear { get; init; }
    public int DaysPerMonth { get; init; } = 9;
    /// <summary>The season at home (the game's EnumSeason: 0 spring, 1 summer, 2 autumn, 3 winter, hemisphere applied).
    /// Null when the mod didn't say (tests, old builds): no winter planning then.</summary>
    public int? Season { get; init; }
    /// <summary>
    /// Seed in store that would live to ripen if sown at home now (no frost or heat death before harvest, warm enough to
    /// grow: 1.22.7 farmland rules). Null when the mod didn't say: sow whenever there is seed, as before.
    /// </summary>
    public int? SowableSeeds { get; init; }
    /// <summary>Game days until the next temporal storm (negative or zero while one rages); null if storms are off or unknown.</summary>
    public double? StormInDays { get; init; }
    public bool StormActive { get; init; }
    /// <summary>Server uptime in real seconds, for short timeouts.</summary>
    public double RealSeconds { get; init; }
    /// <summary>Times in the last 3 real minutes that someone found no route to a spot within 10 blocks of home.</summary>
    public int HomeNoPathRecent { get; init; }
    public List<KnightState> Knights { get; init; } = new();
    public List<Sighting> Sightings { get; init; } = new();
    /// <summary>Wyrmbond dragons coming for the Order (phase 1 following, 2 flying to our land, 3 burning it).</summary>
    public List<DragonVendetta> Vendettas { get; init; } = new();
    /// <summary>Lairs one of ours has laid eyes on this tick (within sight of the lair itself, the beast need not be there).</summary>
    public List<V3> LairsSeen { get; init; } = new();
    /// <summary>Wyrmbond ork clans the Order has met (standing as both sides know it from dealings, not their numbers).</summary>
    public List<OrkClan> OrkClans { get; init; } = new();
    /// <summary>Ork envoys one of ours can see (phase 2 walking up, 3 waiting at the border, 4 trading, 5 going home).</summary>
    public List<OrkEnvoy> OrkEnvoys { get; init; } = new();
    /// <summary>Ork war-musters one of ours can see (phase 1 gathering, 2 advancing, 3 engaged).</summary>
    public List<OrkMuster> OrkMusters { get; init; } = new();
    public List<ResourceSighting> NewResources { get; init; } = new();
    public List<SiteSurvey> SiteCandidates { get; init; } = new();
    /// <summary>Item key -> count, summed over the Order's chests and knights' packs.</summary>
    public Dictionary<string, int> Stockpile { get; init; } = new();
    /// <summary>Only what sits in the home chest (what can be handed out).</summary>
    public Dictionary<string, int> ChestStock { get; init; } = new();
    public bool HomeChestExists { get; init; }
    /// <summary>Field cells still plain soil (need a hoe), tilled but empty (need seed), and ripe (ready to reap).</summary>
    public int FieldsUntilled { get; init; }
    public int FieldsEmpty { get; init; }
    public int FieldsRipe { get; init; }
    /// <summary>Field cells where a nutrient (N, P or K) has run low.</summary>
    public int FieldsHungry { get; init; }
    /// <summary>Knights that died since last tick, with where and what killed them.</summary>
    public List<DeathReport> Deaths { get; init; } = new();
    /// <summary>Kills our knights made since last tick.</summary>
    public List<KillReport> Kills { get; init; } = new();
    /// <summary>Damage taken/dealt since last tick, for battle accounting.</summary>
    /// <summary>Workshops standing at home (station kinds from StationKind).</summary>
    public HashSet<string> StationsBuilt { get; init; } = new();
    public List<AnimalSighting> Animals { get; init; } = new();
    public List<BoatSighting> Boats { get; init; } = new();
    public List<StructureSighting> Structures { get; init; } = new();
    /// <summary>Nearest shoreline spot to home that is suitable for a slipway, if any (found by the mod).</summary>
    public BlockPos3? ShoreNearHome { get; init; }
    /// <summary>Water cells (centers of 32-block cells) a knight has seen, for coastal exploration.</summary>
    public List<V3> WaterSeen { get; init; } = new();
    public List<BlightSighting> Blight { get; init; } = new();
    public List<TraderSighting> Traders { get; init; } = new();
    /// <summary>What sits in each fief's own chest (by fief name), once it has one.</summary>
    public Dictionary<string, Dictionary<string, int>> FiefStock { get; init; } = new();
    /// <summary>Items waiting in the tithe chest (to be carried to the stores).</summary>
    public int TitheChestItems { get; init; }
    /// <summary>Online players' camps (their spawn point, a bed if they set one), by player name.</summary>
    public Dictionary<string, V3> PlayerCamps { get; init; } = new();
    public float DamageDealt { get; init; }
    public float DamageTaken { get; init; }
}

/// <summary>A wyrmbond dragon on a vendetta against the Order (attacked by our men and not killed): where it is going.</summary>
public sealed record DragonVendetta(V3 Target, long DragonId, int Phase);

public sealed record OrkClan(int Id, string Name, V3 Center, double Radius, double Standing, bool Feud, int BloodOwed);
public sealed record OrkEnvoy(int ClanId, long EnvoyId, V3 Pos, int Phase, string Goods, int Qty);
public sealed record OrkMuster(int ClanId, V3 Pos, int Warriors, int Phase, V3 Target);

public sealed record DeathReport(long KnightId, V3 Pos, string? KillerCode, string? KillerGroup, string Cause, long? KillerId = null);
public sealed record KillReport(long KnightId, long VictimId, string VictimCode, string VictimGroup);

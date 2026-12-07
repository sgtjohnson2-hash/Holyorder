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
    public long EntityId { get; init; }
    public V3 Pos { get; init; }
    public float Health { get; init; }
    public float MaxHealth { get; init; }
    public bool Alive { get; init; } = true;
    public WeaponProfile Weapon { get; init; } = WeaponProfile.Unarmed;
    /// <summary>Backup weapon (e.g. sword carried while holding a bow).</summary>
    public WeaponProfile? Sidearm { get; init; }
    public bool HasShield { get; init; }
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
    /// <summary>Faction key used for remembering grudges: "player:Name" or the entity code family ("orc", "drifter").</summary>
    public string GroupKey { get; init; } = "";
    public long? TargetingEntityId { get; init; }
}

/// <summary>Something worth harvesting that a knight noticed while walking around.</summary>
public sealed record ResourceSighting(string Kind, BlockPos3 Pos, double SeenAtDays);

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
    /// <summary>Server uptime in real seconds, for short timeouts.</summary>
    public double RealSeconds { get; init; }
    public List<KnightState> Knights { get; init; } = new();
    public List<Sighting> Sightings { get; init; } = new();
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
    /// <summary>Knights that died since last tick, with where and what killed them.</summary>
    public List<DeathReport> Deaths { get; init; } = new();
    /// <summary>Kills our knights made since last tick.</summary>
    public List<KillReport> Kills { get; init; } = new();
    /// <summary>Damage taken/dealt since last tick, for battle accounting.</summary>
    public float DamageDealt { get; init; }
    public float DamageTaken { get; init; }
}

public sealed record DeathReport(long KnightId, V3 Pos, string? KillerCode, string? KillerGroup, string Cause);
public sealed record KillReport(long KnightId, long VictimId, string VictimCode, string VictimGroup);

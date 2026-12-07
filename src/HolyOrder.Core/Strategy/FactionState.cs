using System.Collections.Generic;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Learning;

namespace HolyOrder.Core.Strategy;

/// <summary>Everything about the Order that must survive a server restart. Serialised as JSON by the mod.</summary>
public sealed class FactionState
{
    public string Name { get; set; } = "Order of the Ashen Sun";
    public Dictionary<long, KnightProfile> Knights { get; set; } = new();
    public long? GrandMasterId { get; set; }

    public BlockPos3? Home { get; set; }
    public V3 GateDirection { get; set; } = new(0, 0, 1);
    public List<CastleStage> Layout { get; set; } = new();
    /// <summary>Keys "x,y,z" of blueprint blocks confirmed placed.</summary>
    public HashSet<string> Placed { get; set; } = new();
    public int CompletedStage { get; set; } = -1;

    public List<Outpost> Outposts { get; set; } = new();
    /// <summary>Soil cells the Order farms (the block that becomes farmland).</summary>
    public List<FieldPlot> Fields { get; set; } = new();
    public List<CastleStage> Village { get; set; } = new();
    public string VillageName { get; set; } = "";
    /// <summary>Where we have repeatedly seen an enemy group in numbers: their likely home.</summary>
    public Dictionary<string, EnemyIntel> Intel { get; set; } = new();
    public List<ResourceMemory> Resources { get; set; } = new();
    public Doctrine Doctrine { get; set; } = new();

    public double FoundedDays { get; set; } = -1;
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
}

public sealed class ResourceMemory
{
    public string Kind { get; set; } = "";
    public BlockPos3 Pos { get; set; }
    public double SeenDays { get; set; }
    public int Failures { get; set; }
}

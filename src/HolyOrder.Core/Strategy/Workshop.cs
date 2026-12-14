using System.Collections.Generic;

namespace HolyOrder.Core.Strategy;

/// <summary>Workshops. The mod maps each to the real block (or dug spot) it stands for.</summary>
public static class StationKind
{
    public const string Firepit = "firepit", Firepit2 = "firepit2", Forge = "forge", Anvil = "anvil",
        Barrel = "barrel", Barrel2 = "barrel2", Barrel3 = "barrel3", Quern = "quern",
        Kiln = "kiln", Charcoal = "charcoal", Bloomery = "bloomery", Trough = "trough", Dock = "dock", Henbox = "henbox", Oven = "oven";

    /// <summary>Stations that are interchangeable copies: a recipe "at a barrel" may use any of them.</summary>
    public static string Family(string kind) => kind switch
    {
        Firepit2 => Firepit,
        Barrel2 or Barrel3 => Barrel,
        _ => kind
    };
}

/// <summary>
/// A process left running unattended: pots in a pit kiln, hides in a sealed barrel, wood in a charcoal pit.
/// The mod owns the details (what went in, what comes out); the Grand Master only needs to know when to send someone.
/// </summary>
public sealed class TimedProcess
{
    public string Id { get; set; } = System.Guid.NewGuid().ToString("N")[..8];
    public string RecipeId { get; set; } = "";
    public string Station { get; set; } = "";
    public BlockPos3 Pos { get; set; }
    public double StartDays { get; set; }
    public double ReadyDays { get; set; }
    public int Times { get; set; } = 1;
    /// <summary>Outputs as the mod serialised them (code, quantity, attributes JSON).</summary>
    public List<StoredStack> Outputs { get; set; } = new();
    public bool Collected { get; set; }
}

public sealed class StoredStack
{
    public string Code { get; set; } = "";
    public int Quantity { get; set; }
    public bool IsBlock { get; set; }
    public string? Attributes { get; set; }
}

using System.Collections.Generic;
using HolyOrder.Core.Building;

namespace HolyOrder.Core.Strategy;

public interface ITerrain
{
    /// <summary>Y of the first air block above solid ground at x,z (where a wall's first block goes).</summary>
    int GroundY(int x, int z);
}

public interface IMaterialCatalog
{
    /// <summary>Item that must be consumed to place one block of this material, e.g. WoodWall -> ("game:log-*", 1).</summary>
    (string MatchKey, int Quantity)? ItemFor(Material m);
}

public enum GearSlot { Weapon, Sidearm, Axe, Pickaxe, Shovel, Knife, Hoe, Shield, Head, Body, Legs, Bow, Ammo }

/// <summary>
/// What a knight should carry, best first. Filled from the mod config with vanilla codes by default,
/// and extended with gun-mod codes once the server's mod list is known.
/// </summary>
public sealed class EquipmentPolicy
{
    public Dictionary<GearSlot, List<string>> Preferences { get; set; } = new()
    {
        [GearSlot.Weapon] = new() { "game:blade-longsword-*", "game:blade-falx-*", "game:spear-*", "game:blade-*", "game:club-*" },
        [GearSlot.Axe] = new() { "game:axe-felling-*" },
        [GearSlot.Pickaxe] = new() { "game:pickaxe-*" },
        [GearSlot.Shovel] = new() { "game:shovel-*" },
        [GearSlot.Knife] = new() { "game:knife-*" },
        [GearSlot.Hoe] = new() { "game:hoe-*" },
        [GearSlot.Shield] = new() { "game:shield-*" },
        [GearSlot.Head] = new() { "game:armor-head-*" },
        [GearSlot.Body] = new() { "game:armor-body-*" },
        [GearSlot.Legs] = new() { "game:armor-legs-*" },
        [GearSlot.Bow] = new() { "game:bow-*" },
        [GearSlot.Ammo] = new() { "game:arrow-*" },
    };

    /// <summary>The cheapest item the Order should actually try to make for each slot early on.</summary>
    public Dictionary<GearSlot, string> BootstrapTargets { get; set; } = new()
    {
        [GearSlot.Knife] = "game:knife-generic-flint",
        [GearSlot.Axe] = "game:axe-felling-flint",
        [GearSlot.Weapon] = "game:spear-generic-flint",
        [GearSlot.Shovel] = "game:shovel-flint",
        [GearSlot.Bow] = "game:bow-simple",
        [GearSlot.Ammo] = "game:arrow-flint",
    };

    /// <summary>Food items count by satiety; the mod puts total satiety in the stockpile under this key.</summary>
    public const string FoodKey = "#satiety";
    public const string SeedPattern = "game:seeds-*";
    /// <summary>Roughly what a player burns per in-game day.</summary>
    public double SatietyPerKnightPerDay { get; set; } = 1200;
}

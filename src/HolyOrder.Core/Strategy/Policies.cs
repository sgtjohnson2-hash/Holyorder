using System.Collections.Generic;
using System.Linq;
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
    /// <summary>Per placement (stations differ by kind). Defaults to the material's item.</summary>
    (string MatchKey, int Quantity)? ItemForPlacement(Placement p) => ItemFor(p.Material);
    /// <summary>Anything else the placement consumes (a firepit is lit on dry grass under its firewood).</summary>
    IReadOnlyList<(string MatchKey, int Quantity)> ExtrasForPlacement(Placement p) => System.Array.Empty<(string, int)>();
    /// <summary>Every item that would do for this material, in the catalog's order (a wooden chest, a trunk, a reed chest...).</summary>
    IReadOnlyList<(string MatchKey, int Quantity)> OptionsFor(Material m) => System.Array.Empty<(string, int)>();
}

public enum GearSlot { Weapon, Sidearm, Axe, Pickaxe, Shovel, Knife, Hoe, Shield, Head, Body, Legs, Bow, Ammo }

/// <summary>
/// What a knight should carry, best first. Filled from the mod config with vanilla codes by default,
/// and extended with gun-mod codes once the server's mod list is known.
/// </summary>
public sealed class EquipmentPolicy
{
    /// <summary>Metals from best to worst, as a smith would rank them for arms and armour.</summary>
    public static readonly string[] Metals = { "steel", "meteoriciron", "iron", "blackbronze", "bismuthbronze", "tinbronze", "copper" };

    private static List<string> ByMetal(params string[] forms) =>
        Metals.SelectMany(m => forms.Select(f => f.Replace("{m}", m))).ToList();

    /// <summary>
    /// Gear ladders, best first. The Order equips the best it has and plans to make the next rung it can reach.
    /// Wildcards stay at the bottom so modded items still count. Extend in config for armour/weapon mods.
    /// </summary>
    public Dictionary<GearSlot, List<string>> Preferences { get; set; } = new()
    {
        [GearSlot.Weapon] = ByMetal("game:blade-longsword-{m}", "game:blade-falx-{m}", "game:spear-generic-{m}", "game:blade-{m}-*")
            .Concat(new[] { "game:spear-generic-*", "game:spear-*", "game:blade-*", "game:club-*" }).ToList(),
        [GearSlot.Axe] = ByMetal("game:axe-felling-{m}").Append("game:axe-felling-*").ToList(),
        [GearSlot.Pickaxe] = ByMetal("game:pickaxe-{m}").Append("game:pickaxe-*").ToList(),
        [GearSlot.Shovel] = ByMetal("game:shovel-{m}").Append("game:shovel-*").ToList(),
        [GearSlot.Knife] = ByMetal("game:knife-generic-{m}").Append("game:knife-*").ToList(),
        [GearSlot.Hoe] = ByMetal("game:hoe-{m}").Append("game:hoe-*").ToList(),
        [GearSlot.Shield] = ByMetal("game:shield-*-{m}*").Append("game:shield-*").ToList(),
        [GearSlot.Head] = ByMetal("game:armor-head-plate-{m}", "game:armor-head-scale-{m}", "game:armor-head-chain-{m}", "game:armor-head-brigandine-{m}")
            .Concat(new[] { "game:armor-head-*" }).ToList(),
        [GearSlot.Body] = ByMetal("game:armor-body-plate-{m}", "game:armor-body-scale-{m}", "game:armor-body-chain-{m}", "game:armor-body-brigandine-{m}")
            .Concat(new[] { "game:armor-body-*" }).ToList(),
        [GearSlot.Legs] = ByMetal("game:armor-legs-plate-{m}", "game:armor-legs-scale-{m}", "game:armor-legs-chain-{m}", "game:armor-legs-brigandine-{m}")
            .Concat(new[] { "game:armor-legs-*" }).ToList(),
        // Guns from the server's gun mod are put at the top of this list by the mod from its Firearms config.
        // Gearlock Firearms 2.0.0 guns first (they only come from traders or loot: the rifle needs a bought schematic).
        [GearSlot.Bow] = new() {
            "riflemod:rifle-steel*", "riflemod:rifle-meteoriciron*", "riflemod:rifle-iron*", "riflemod:musket-steel*", "riflemod:musket-meteoriciron*", "riflemod:musket-iron*",
            "forgottenfirearms:gearlock-rifle*", "forgottenfirearms:gearlock-repeater*", "forgottenfirearms:gearlock-doublebarrel*",
            "forgottenfirearms:gearlock-pistol*", "riflemod:pistol-*", "game:bow-recurve", "game:bow-long", "game:bow-simple", "game:bow-*" },
        [GearSlot.Ammo] = ByMetal("game:arrow-{m}").Concat(new[] { "game:arrow-flint", "game:arrow-*" }).ToList(),
    };

    /// <summary>Ranged weapon pattern -> the ammunition it uses. Guns are added by the mod from its config.</summary>
    public Dictionary<string, string> AmmoFor { get; set; } = new()
    {
        ["game:bow-*"] = "game:arrow-*",
        // INFERRED cartridge sizes; dry grass wadding is fetched with the general supplies.
        ["forgottenfirearms:gearlock-rifle*"] = "forgottenfirearms:paper-cartridge-large",
        ["forgottenfirearms:gearlock-doublebarrel*"] = "forgottenfirearms:paper-cartridge-medium",
        ["forgottenfirearms:gearlock-repeater*"] = "forgottenfirearms:paper-cartridge-*",
        ["forgottenfirearms:gearlock-pistol*"] = "forgottenfirearms:paper-cartridge-small",
        ["riflemod:*"] = "riflemod:cartridge-ball-*",
    };

    /// <summary>Second consumable per shot: Gearlock guns take a wad of dry grass with each cartridge.</summary>
    public Dictionary<string, string> WaddingFor { get; set; } = new() { ["forgottenfirearms:gearlock-*"] = "game:drygrass" };

    /// <summary>Riding tack. Patterns because the codes differ between versions and mods.</summary>
    public List<string> SaddlePatterns { get; set; } = new() { "game:*saddle*", "feverstonehorses:saddle-*", "*:*saddle*" };
    public List<string> BridlePatterns { get; set; } = new() { "game:*bridle*", "game:*reins*", "feverstonehorses:bridle-*", "*:*bridle*" };
    public string RopeItem { get; set; } = "game:rope";
    /// <summary>What goes into troughs (the trough itself decides which animals eat it).</summary>
    public List<string> FeedPatterns { get; set; } = new() { "game:grain-*", "game:hay*", "game:drygrass", "game:vegetable-*" };
    public List<string> FishingRodPatterns { get; set; } = new() { "game:fishingpole*", "game:fishingrod*" };
    public List<string> BaitPatterns { get; set; } = new() { "game:*bait*", "game:worm*", "game:insect-*", "game:redmeat-raw", "game:fish-raw*" };
    /// <summary>What the brewhouse makes when there is surplus. First reachable wins.</summary>
    public List<string> BrewTargets { get; set; } = new() { "game:*mead*", "game:*wine*", "game:*cider*", "game:*beer*", "game:*ale*" };
    /// <summary>Raw foods to cook before they rot (the firepit roast recipes decide what is possible).</summary>
    public List<string> RawFoodPatterns { get; set; } = new() { "game:redmeat-raw", "game:poultry-raw", "game:bushmeat-raw", "game:fish-raw*", "game:dough-*" };
    public List<string> HidePatterns { get; set; } = new() { "game:hide-raw-*" };
    public string LeatherItem { get; set; } = "game:leather-normal-plain";

    /// <summary>The cheapest item the Order should actually try to make for each slot early on.</summary>
    public Dictionary<GearSlot, string> BootstrapTargets { get; set; } = new()
    {
        // Any material the game can make them from: flint, or knapped stone (granite, andesite, basalt, chert,
        // peridotite, obsidian) where there is no flint. The planner picks the way the land allows.
        [GearSlot.Knife] = "game:knife-generic-*",
        [GearSlot.Axe] = "game:axe-felling-*",
        [GearSlot.Weapon] = "game:spear-generic-*",
        [GearSlot.Shovel] = "game:shovel-*",
        [GearSlot.Bow] = "game:bow-simple",
        [GearSlot.Ammo] = "game:arrow-flint",
    };

    /// <summary>Food items count by satiety; the mod puts total satiety in the stockpile under this key.</summary>
    public const string FoodKey = "#satiety";
    public const string SeedPattern = "game:seeds-*";
    /// <summary>Roughly what a player burns per in-game day.</summary>
    public double SatietyPerKnightPerDay { get; set; } = 1200;
}

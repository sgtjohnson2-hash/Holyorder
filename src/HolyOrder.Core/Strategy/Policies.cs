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
            // A knapped flint spear: the weapon a young Order can make before it has a smithy (code a guess for 1.22.7).
            .Concat(new[] { "game:spear-generic-flint", "game:spear-generic-*", "game:spear-*", "game:blade-*", "game:club-*" }).ToList(),
        // Metal axes are axe-felling-{metal}; the knapped stone ones are axe-{stone} (flint, chert, granite...) and
        // axe-bone-{stone} (1.22.7 recipes/grid/tool/axe.json).
        [GearSlot.Axe] = ByMetal("game:axe-felling-{m}").Concat(new[] { "game:axe-felling-*", "game:axe-flint", "game:axe-chert", "game:axe-obsidian", "game:axe-*" }).ToList(),
        [GearSlot.Pickaxe] = ByMetal("game:pickaxe-{m}").Append("game:pickaxe-*").ToList(),
        [GearSlot.Shovel] = ByMetal("game:shovel-{m}").Append("game:shovel-*").ToList(),
        [GearSlot.Knife] = ByMetal("game:knife-generic-{m}").Append("game:knife-*").ToList(),
        [GearSlot.Hoe] = ByMetal("game:hoe-{m}").Append("game:hoe-*").ToList(),
        // 1.22.7 shields (variants are itemstack attributes, not codes); the crude one is sticks and reed tops, a young Order's shield.
        [GearSlot.Shield] = new() { "game:shield-metal", "game:shield-woodmetalleather", "game:shield-woodmetal", "game:shield-crude", "game:shield-*" },
        [GearSlot.Head] = ByMetal("game:armor-head-plate-{m}", "game:armor-head-scale-{m}", "game:armor-head-chain-{m}", "game:armor-head-brigandine-{m}", "game:armor-head-lamellar-{m}")
            // Cheap kinds a young Order can make without a smithy, best first (1.22.7 codes from the real assets; kinds a slot lacks, or that can't be planned, are skipped).
            .Concat(new[] { "game:armor-head-sewn-linen", "game:armor-head-lamellar-wood", "game:armor-head-sewn-leather", "game:armor-head-hide-bear-*", "game:armor-head-improvised-wood", "game:armor-head-jerkin-leather", "game:armor-head-*" }).ToList(),
        [GearSlot.Body] = ByMetal("game:armor-body-plate-{m}", "game:armor-body-scale-{m}", "game:armor-body-chain-{m}", "game:armor-body-brigandine-{m}", "game:armor-body-lamellar-{m}")
            // Cheap kinds a young Order can make without a smithy, best first (1.22.7 codes from the real assets; kinds a slot lacks, or that can't be planned, are skipped).
            .Concat(new[] { "game:armor-body-sewn-linen", "game:armor-body-lamellar-wood", "game:armor-body-sewn-leather", "game:armor-body-hide-bear-*", "game:armor-body-improvised-wood", "game:armor-body-jerkin-leather", "game:armor-body-*" }).ToList(),
        [GearSlot.Legs] = ByMetal("game:armor-legs-plate-{m}", "game:armor-legs-scale-{m}", "game:armor-legs-chain-{m}", "game:armor-legs-brigandine-{m}", "game:armor-legs-lamellar-{m}")
            // Cheap kinds a young Order can make without a smithy, best first (1.22.7 codes from the real assets; kinds a slot lacks, or that can't be planned, are skipped).
            .Concat(new[] { "game:armor-legs-sewn-linen", "game:armor-legs-lamellar-wood", "game:armor-legs-sewn-leather", "game:armor-legs-hide-bear-*", "game:armor-legs-improvised-wood", "game:armor-legs-jerkin-leather", "game:armor-legs-*" }).ToList(),
        // Guns from the server's gun mod are put at the top of this list by the mod from its Firearms config.
        // Gearlock Firearms 2.0.0 guns first (they only come from traders or loot: the rifle needs a bought schematic).
        [GearSlot.Bow] = new() {
            "riflemod:rifle-steel*", "riflemod:rifle-meteoriciron*", "riflemod:rifle-iron*", "riflemod:musket-steel*", "riflemod:musket-meteoriciron*", "riflemod:musket-iron*",
            // The server runs the 1.22 port under its own modid, riflemod122 (same item paths).
            "riflemod122:rifle-steel*", "riflemod122:rifle-meteoriciron*", "riflemod122:rifle-iron*", "riflemod122:musket-steel*", "riflemod122:musket-meteoriciron*", "riflemod122:musket-iron*",
            "forgottenfirearms:gearlock-rifle*", "forgottenfirearms:gearlock-repeater*", "forgottenfirearms:gearlock-doublebarrel*",
            "forgottenfirearms:gearlock-pistol*", "riflemod:pistol-*", "riflemod122:pistol-*", "game:bow-recurve", "game:bow-long", "game:bow-simple", "game:bow-*" },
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
        ["riflemod122:*"] = "riflemod122:cartridge-ball-*",
    };

    /// <summary>Second consumable per shot: Gearlock guns take a wad of dry grass with each cartridge.</summary>
    public Dictionary<string, string> WaddingFor { get; set; } = new() { ["forgottenfirearms:gearlock-*"] = "game:drygrass" };

    /// <summary>Riding tack. Patterns because the codes differ between versions and mods.</summary>
    public List<string> SaddlePatterns { get; set; } = new() { "game:*saddle*", "feverstonehorses:saddle-*", "*:*saddle*" };
    public List<string> BridlePatterns { get; set; } = new() { "game:*bridle*", "game:*reins*", "feverstonehorses:bridle-*", "*:*bridle*" };
    public string RopeItem { get; set; } = "game:rope";
    /// <summary>What goes into troughs (the trough itself decides which animals eat it).</summary>
    /// <summary>
    /// What troughs take (1.22.7 blocktypes/wood/trough-small.json contentConfig): grain, vegetables, legumes, pressed
    /// mash, raw cassava. Not hay or dry grass: an animal fed those never counts a portion toward breeding.
    /// </summary>
    public List<string> FeedPatterns { get; set; } = new() { "game:grain-*", "game:vegetable-*", "game:legume-*", "game:pressedmash-*", "game:rawcassava-raw" };
    /// <summary>Bait for animal traps: anything a wild animal's diet takes (grain for fowl, vegetables and fruit for beasts).</summary>
    public List<string> TrapBaitPatterns { get; set; } = new() { "game:grain-*", "game:vegetable-*", "game:fruit-*", "game:legume-*" };
    /// <summary>Reed basket trap (stationarybasket + stick: stone age) for fowl and young; the trap crate (planks + nails) for young beasts.</summary>
    public string SmallTrap { get; set; } = "game:baskettrap-*";
    public string LargeTrap { get; set; } = "game:trapcrate-*";
    public string EggPattern { get; set; } = "game:egg-chicken-raw";
    /// <summary>Milk goes into a liquid container: the wooden bucket (planks + rope), then into a barrel.</summary>
    public string MilkPail { get; set; } = "game:woodbucket";
    /// <summary>One herdsman per this many animals (at least two once there is a herd).</summary>
    public int AnimalsPerHerdsman { get; set; } = 6;
    /// <summary>Breeding stock: one male kept for this many females of his kind; the rest of the males go to the table.</summary>
    public int FemalesPerMale { get; set; } = 5;
    /// <summary>A flock or herd below this many of a kind is left to breed (hens keep their eggs to hatch).</summary>
    public int BreedTo { get; set; } = 8;
    /// <summary>
    /// Fertilisers (1.22.7 fertilizerProps, N/P/K): compost 40/8/8 (64 L of rot sealed in a barrel 20 days gives 16),
    /// bone meal 3/30/0 (a bone in the quern), saltpeter 13/0/44, potash (K plus a lasting boost). A field holds at
    /// most 150 of each waiting to be released.
    /// </summary>
    public List<string> FertilizerPatterns { get; set; } = new() { "game:compost", "game:bonemeal", "game:saltpeter", "game:potash" };
    /// <summary>Fertiliser kept in store once there are fields.</summary>
    public int FertilizerStock { get; set; } = 16;
    public List<string> FishingRodPatterns { get; set; } = new() { "game:fishingpole*", "game:fishingrod*" };
    public List<string> BaitPatterns { get; set; } = new() { "game:*bait*", "game:worm*", "game:insect-*", "game:redmeat-raw", "game:fish-raw*" };
    /// <summary>What the brewhouse makes when there is surplus. First reachable wins.</summary>
    public List<string> BrewTargets { get; set; } = new() { "game:*mead*", "game:*wine*", "game:*cider*", "game:*beer*", "game:*ale*" };
    /// <summary>Raw foods to cook before they rot (the firepit roast recipes decide what is possible).</summary>
    /// <summary>
    /// Cattail and papyrus roots are not food raw but roast at the firepit into vegetable-cookedcattailroot /
    /// -cookedpapyrusroot: the staple of a new camp before the first harvest.
    /// </summary>
    /// <summary>
    /// Salting (1.22.7 barrel recipe curedmeat: 2 salt and 1 raw meat sealed 480 h). Cured meat keeps a year fresh where
    /// cooked meat keeps five days. Salt is ground halite (quern). Raw item -> cured item.
    /// </summary>
    public Dictionary<string, string> CureTargets { get; set; } = new()
    {
        ["game:redmeat-raw"] = "game:redmeat-cured", ["game:poultry-raw"] = "game:poultry-cured",
        ["game:bushmeat-raw"] = "game:bushmeat-cured", ["game:fish-raw"] = "game:fish-cured"
    };
    public string SaltItem { get; set; } = "game:salt";
    /// <summary>What salt is ground from (one halite stone gives two salt in a quern) and the resource kind it is found as.</summary>
    public string SaltSource { get; set; } = "game:stone-halite";
    public string SaltKind { get; set; } = "halite";
    /// <summary>Salt this much at least per meat cut (the recipe's ratio).</summary>
    public int SaltPerCut { get; set; } = 2;
    /// <summary>
    /// The fired clay pot meals are cooked in (porridge, meaty and vegetable stew, scrambled eggs). A meal is worth more
    /// than the same food roasted (raw red meat 420 satiety a portion in a stew, 280 roasted) and grain is food only in
    /// a meal or bread, so with a pot at home the hearth cooks meals first.
    /// </summary>
    public string PotItem { get; set; } = "game:claypot-*-fired";
    /// <summary>A loaf baked just right in the clay oven.</summary>
    public string BreadItem { get; set; } = "game:bread-*-perfect";
    public string PropickItem { get; set; } = "game:prospectingpick-*";
    /// <summary>
    /// Vessels a pot is served into. A crock holds 4 servings and, sealed with fat or beeswax, keeps a meal at a tenth
    /// of the spoil rate (1.22.7 BlockCrock): the winter larder. Bowls hold one and free the pot for the next meal.
    /// </summary>
    public string CrockItem { get; set; } = "game:crock-*-fired";
    public string BowlItem { get; set; } = "game:bowl-*-fired";
    public int CrocksWanted { get; set; } = 4;
    /// <summary>Extra crocks laid in from autumn, for the winter.</summary>
    public int WinterCrocks { get; set; } = 8;
    public int BowlsWanted { get; set; } = 6;
    public List<string> RawFoodPatterns { get; set; } = new() { "game:redmeat-raw", "game:poultry-raw", "game:bushmeat-raw", "game:fish-raw*", "game:cattailroot", "game:papyrusroot", "game:dough-*" };
    public List<string> HidePatterns { get; set; } = new() { "game:hide-raw-*" };
    public string LeatherItem { get; set; } = "game:leather-normal-plain";

    /// <summary>The cheapest item the Order should actually try to make for each slot early on.</summary>
    public Dictionary<GearSlot, string> BootstrapTargets { get; set; } = new()
    {
        // Any material the game can make them from: flint, or knapped stone (granite, andesite, basalt, chert,
        // peridotite, obsidian) where there is no flint. The planner picks the way the land allows.
        [GearSlot.Knife] = "game:knife-generic-*",
        // "game:axe-felling-*" was metal only: with no smithy the founders could never plan an axe, so no logs and no
        // firewood (0.8.35 and before). Any axe; the planner takes the cheapest the land allows (knapped flint/stone).
        [GearSlot.Axe] = "game:axe-*",
        [GearSlot.Weapon] = "game:spear-generic-*",
        [GearSlot.Shovel] = "game:shovel-*",
        [GearSlot.Bow] = "game:bow-simple",
        [GearSlot.Ammo] = "game:arrow-flint",
    };

    /// <summary>
    /// Tools that open the next age, in the order a player gets them (1.22.7). First unmet milestone with a plan is
    /// worked on; After = something the Order must already have. Codes are real 1.22.7 outputs: tool molds cast
    /// pickaxehead/hammerhead/axehead, the anvil mold (900 units) drops the anvil block, the saw blade is smithed.
    /// </summary>
    public List<TechMilestone> TechMilestones { get; set; } = new()
    {
        new("game:pickaxe-copper", "Tech: copper pickaxe", 3.4),
        new("game:hammer-copper", "Tech: copper hammer", 3.0),
        new("game:anvil-copper", "Tech: copper anvil", 2.8) { After = "game:hammer-*" },
        new("game:saw-copper", "Tech: copper saw", 2.7) { After = "game:anvil-*" },
        new("game:pickaxe-tinbronze", "Tech: bronze pickaxe", 2.4) { After = "game:pickaxe-*" },
        new("game:bloomerybase-*", "Tech: bloomery", 2.2) { After = "game:pickaxe-tinbronze" },
        // The prospecting pick (head smithed on the anvil): reads the ore under a spot from three rock samples, and on
        // worlds with a node search radius (the "survive and build" preset: 6) finds the ore blocks themselves.
        new("game:prospectingpick-*", "Tech: prospecting pick", 2.5) { After = "game:anvil-*" },
    };

    /// <summary>Food items count by satiety; the mod puts total satiety in the stockpile under this key.</summary>
    public const string FoodKey = "#satiety";
    public const string SeedPattern = "game:seeds-*";
    /// <summary>Roughly what a player burns per in-game day.</summary>
    public double SatietyPerKnightPerDay { get; set; } = 1200;
}

/// <summary>A tool or station that opens the next step of the game.</summary>
public sealed record TechMilestone(string Target, string Label, double Priority)
{
    public string? After { get; init; }
    /// <summary>Castle stage that must be complete first (-1 = none: the camp chest and the firepit are always required).</summary>
    public int MinStage { get; init; } = -1;
}

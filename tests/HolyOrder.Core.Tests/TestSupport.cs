using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Economy;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

/// <summary>A tiny slice of the vanilla flint-age recipe tree, enough to test planning.</summary>
public sealed class FakeRecipeBook : IRecipeBook
{
    public readonly List<RecipeOption> Recipes = new()
    {
        new("knap-knifeblade", "game:knifeblade-flint", 1, "knap", new() { new("game:flint", 1) }),
        new("grid-knife", "game:knife-generic-flint", 1, "grid", new() { new("game:knifeblade-flint", 1), new("game:stick", 1) }),
        new("knap-knifeblade-basalt", "game:knifeblade-basalt", 1, "knap", new() { new("game:stone-basalt", 1) }),
        new("grid-knife-basalt", "game:knife-generic-basalt", 1, "grid", new() { new("game:knifeblade-basalt", 1), new("game:stick", 1) }),
        new("knap-axehead", "game:axehead-flint", 1, "knap", new() { new("game:flint", 1) }),
        new("grid-axe", "game:axe-felling-flint", 1, "grid", new() { new("game:axehead-flint", 1), new("game:stick", 1) }),
        new("knap-spearhead", "game:spearhead-flint", 1, "knap", new() { new("game:flint", 1) }),
        new("grid-spear", "game:spear-generic-flint", 1, "grid", new() { new("game:spearhead-flint", 1), new("game:stick", 2) }),
        new("grid-planks", "game:plank-oak", 4, "grid", new() { new("game:log-*", 1), new("game:axe-*", 1, IsTool: true) }),
        new("smith-sword", "game:blade-longsword-copper", 1, "smith", new() { new("game:ingot-copper", 2) }),
        new("grid-coin", "game:metalbit-silver", 20, "grid", new() { new("game:ingot-silver", 1), new("game:chisel-*", 1, IsTool: true) }),
    };

    public IEnumerable<RecipeOption> WaysToMake(string matchKey) => Recipes.Where(r => Glob.Match(matchKey, r.OutputKey));
    public IEnumerable<RecipeOption> ByMethod(string method) => Recipes.Where(r => r.Method == method);

    public string? GatherKindFor(string matchKey) => matchKey switch
    {
        "game:flint" => "flint",
        "game:stick" => "sticks",
        "game:log-*" => "wood",
        "game:stone-basalt" => "knapstone",
        "game:stone-*" => "stones",
        _ => null
    };

    public bool Matches(string matchKey, string itemKey) => Glob.Match(matchKey, itemKey);
}

public sealed class FlatTerrain : ITerrain
{
    public int Y { get; init; } = 100;
    public int GroundY(int x, int z) => Y;
}

public sealed class FakeMaterials : IMaterialCatalog
{
    public (string MatchKey, int Quantity)? ItemFor(Material m) => m switch
    {
        Material.WoodWall => ("game:log-*", 1),
        Material.StoneWall => ("game:stone-*", 4),
        Material.Floor or Material.Roof => ("game:plank-*", 1),
        Material.Chest => ("game:chest-*", 1),
        Material.Torch => ("game:torch-*", 1),
        Material.Bed => ("game:bed-*", 1),
        Material.Door or Material.Gate => ("game:plank-*", 2),
        Material.Ladder => ("game:ladder-*", 1),
        Material.Altar => ("game:stone-*", 4),
        Material.Road => ("game:gravel-*", 1),
        _ => null
    };
}

public static class Make
{
    public static KnightState Knight(long id, double x = 0, double z = 0, float hp = 15, WeaponProfile? w = null, bool axe = false, bool knife = false, bool idle = false) => new()
    {
        EntityId = id, Pos = new V3(x, 100, z), Health = hp, MaxHealth = 15,
        Weapon = w ?? new WeaponProfile(WeaponClass.Polearm, "game:spear-generic-flint", 4, 3, 0, 1.0f, false, 0),
        FreeSlots = 8, HasAxe = axe, HasKnife = knife, JobFinishedOrFailed = idle
    };

    public static Sighting Orc(long id, double x, double z, long? targeting = null) => new()
    {
        EntityId = id, Code = "orcwarband:orc-grunt", Pos = new V3(x, 100, z), Health = 15, MaxHealth = 15,
        WeaponClass = WeaponClass.Melee, WeaponDamage = 4, GroupKey = "orc", TargetingEntityId = targeting
    };
}

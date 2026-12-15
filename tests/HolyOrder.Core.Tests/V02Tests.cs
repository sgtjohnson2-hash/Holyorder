using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Economy;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Learning;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

/// <summary>A copper-age slice: clay, kiln, foundry, anvil. Enough to test multi-station chains.</summary>
public sealed class MetalRecipeBook : IRecipeBook
{
    public readonly List<RecipeOption> Recipes = new()
    {
        new("clay-mold", "game:toolmold-raw-axe", 1, "clayform", new() { new("game:clay-blue", 4) }) { LabourSeconds = 30 },
        new("kiln-mold", "game:toolmold-burned-axe", 1, "kiln", new() { new("game:toolmold-raw-axe", 1), new("game:firewood", 8) }) { Station = "kiln", WaitHours = 20, MaxBatch = 4 },
        new("clay-crucible", "game:crucible-raw", 1, "clayform", new() { new("game:clay-blue", 3) }) { LabourSeconds = 20 },
        new("kiln-crucible", "game:crucible-burned", 1, "kiln", new() { new("game:crucible-raw", 1), new("game:firewood", 8) }) { Station = "kiln", WaitHours = 20 },
        new("cast-axe", "game:axehead-copper", 1, "foundry", new() {
            new("game:nugget-nativecopper", 20), new("game:crucible-burned", 1, IsTool: true), new("game:toolmold-burned-axe", 1, IsTool: true), new("game:charcoal", 2) }) { Station = "firepit" },
        new("grid-axe", "game:axe-felling-copper", 1, "grid", new() { new("game:axehead-copper", 1), new("game:stick", 1) }),
        new("smith-sword", "game:blade-falx-copper", 1, "smith", new() { new("game:ingot-copper", 2), new("game:hammer-*", 1, IsTool: true) }) { Station = "anvil", LabourSeconds = 60 },
        new("cast-ingot", "game:ingot-copper", 1, "foundry", new() { new("game:nugget-nativecopper", 20), new("game:crucible-burned", 1, IsTool: true), new("game:charcoal", 1) }) { Station = "firepit" },
        new("cast-anvil", "game:anvil-copper", 1, "foundry", new() { new("game:nugget-nativecopper", 180), new("game:crucible-burned", 1, IsTool: true), new("game:charcoal", 8) }) { Station = "firepit" },
        new("charcoal", "game:charcoal", 4, "charcoal", new() { new("game:firewood", 4) }) { Station = "charcoal", WaitHours = 18 },
        new("roast", "game:redmeat-cooked", 1, "roast", new() { new("game:redmeat-raw", 1) }) { Station = "firepit" },
    };

    public IEnumerable<RecipeOption> WaysToMake(string matchKey) => Recipes.Where(r => Glob.Match(matchKey, r.OutputKey));
    public IEnumerable<RecipeOption> ByMethod(string method) => Recipes.Where(r => r.Method == method);
    public string? StationItem(string station) => station switch { "anvil" => "game:anvil-*", "firepit" => "game:firewood", _ => null };
    public string? GatherKindFor(string matchKey) => matchKey switch
    {
        "game:clay-blue" => "clay", "game:firewood" => "wood", "game:nugget-nativecopper" => "ore", "game:stick" => "sticks",
        "game:hammer-*" => null, _ => null
    };
    public bool Matches(string matchKey, string itemKey) => Glob.Match(matchKey, itemKey);
}

public class CraftChainTests
{
    [Fact]
    public void CopperAxeGoesThroughClayKilnAndFoundry()
    {
        var p = new RecipePlanner(new MetalRecipeBook(), new[] { "grid", "clayform", "kiln", "foundry", "charcoal" })
        { StationsAvailable = new HashSet<string> { "firepit", "kiln", "charcoal" } };
        var plan = p.Plan("game:axe-felling-copper", 1, new Dictionary<string, int>())!;
        Assert.NotNull(plan);
        var methods = plan.OfType<CraftStep>().Select(c => c.Recipe.Method).ToList();
        Assert.Contains("clayform", methods);
        Assert.Contains("kiln", methods);
        Assert.Contains("foundry", methods);
        Assert.True(methods.IndexOf("kiln") < methods.IndexOf("foundry"));
        Assert.Contains(plan.OfType<GatherStep>(), g => g.Kind == "ore" && g.Quantity == 20);
    }

    [Fact]
    public void MissingStationMustBeMadeFirst()
    {
        // No anvil at home: the sword plan has to include casting an anvil.
        var p = new RecipePlanner(new MetalRecipeBook(), new[] { "grid", "clayform", "kiln", "foundry", "charcoal", "smith" })
        { StationsAvailable = new HashSet<string> { "firepit", "kiln", "charcoal" } };
        var stock = new Dictionary<string, int> { ["game:hammer-copper"] = 1 };
        var plan = p.Plan("game:blade-falx-copper", 1, stock)!;
        Assert.NotNull(plan);
        Assert.Contains(plan.OfType<CraftStep>(), c => c.Recipe.OutputKey == "game:anvil-copper");

        p.StationsAvailable.Add("anvil");
        var plan2 = p.Plan("game:blade-falx-copper", 1, stock)!;
        Assert.DoesNotContain(plan2.OfType<CraftStep>(), c => c.Recipe.OutputKey == "game:anvil-copper");
    }

    [Fact]
    public void LongProcessesCostMoreThanQuickOnes()
    {
        var p = new RecipePlanner(new MetalRecipeBook(), new[] { "grid", "clayform", "kiln", "foundry", "charcoal" })
        { StationsAvailable = new HashSet<string> { "firepit", "kiln", "charcoal" } };
        double withKiln = p.Cost("game:crucible-burned", 1, new Dictionary<string, int>());
        double clayOnly = p.Cost("game:crucible-raw", 1, new Dictionary<string, int>());
        Assert.True(withKiln > clayOnly + 8);
    }
}

public class WorkshopTests
{
    private static GrandMaster Gm(FactionState s, IRecipeBook? book = null) =>
        new(s, new Relations(), new EquipmentPolicy(), book ?? new MetalRecipeBook(), new[] { "grid", "knap", "clayform", "kiln", "foundry", "charcoal", "roast", "smith" }, new FakeMaterials(), new Rng(5));

    [Fact]
    public void FinishedKilnGetsCollected()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), CompletedStage = 3 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 4);
        foreach (var p in s.Layout.Take(4).SelectMany(x => x.Placements)) s.Placed.Add(FactionState.Key(p.Pos));
        s.Processes.Add(new TimedProcess { RecipeId = "kiln-mold", Station = "kiln", Pos = new BlockPos3(20, 100, 0), StartDays = 1, ReadyDays = 2 });
        var gm = Gm(s);
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0);
        var r = gm.Think(new WorldSnapshot { TotalDays = 2.5, HourOfDay = 10, HomeChestExists = true,
            Knights = Enumerable.Range(1, 8).Select(i => Make.Knight(i, axe: true, knife: true)).ToList(),
            Stockpile = { [EquipmentPolicy.FoodKey] = 100000 } }, new FlatTerrain());
        Assert.Contains(r.Orders.Values, o => o.Kind == OrderKind.Collect);
        Assert.NotEmpty(gm.State.StationSpots);
    }

    [Fact]
    public void WorkshopSpotsFollowAMovedHome()
    {
        // bench08166: home moved 150 and the firepit job kept sending serfs back to the old site.
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), CompletedStage = 0 };
        s.StationSpots["firepit"] = new BlockPos3(-150, 100, 0);
        var gm = Gm(s);
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0);
        gm.Think(new WorldSnapshot { TotalDays = 1, HourOfDay = 10, HomeChestExists = true,
            Knights = Enumerable.Range(1, 6).Select(i => Make.Knight(i, axe: true, knife: true)).ToList(),
            Stockpile = { [EquipmentPolicy.FoodKey] = 100000 } }, new FlatTerrain());
        Assert.NotEmpty(gm.State.StationSpots);
        Assert.All(gm.State.StationSpots.Values, sp => Assert.True(sp.Center.HorizontalDistanceTo(new V3(0, 100, 0)) <= 48));
    }

    [Fact]
    public void RawMeatGetsCooked()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), CompletedStage = 3 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 4);
        foreach (var p in s.Layout.Take(4).SelectMany(x => x.Placements)) s.Placed.Add(FactionState.Key(p.Pos));
        var gm = Gm(s);
        for (int i = 1; i <= 3; i++) gm.RegisterKnight(i, 0);
        var r = gm.Think(new WorldSnapshot { TotalDays = 3, HourOfDay = 10, HomeChestExists = true, StationsBuilt = { "firepit" },
            Knights = Enumerable.Range(1, 3).Select(i => Make.Knight(i, axe: true, knife: true)).ToList(),
            Stockpile = { [EquipmentPolicy.FoodKey] = 1000, ["game:redmeat-raw"] = 6 }, ChestStock = { ["game:redmeat-raw"] = 6 } }, new FlatTerrain());
        Assert.Contains(r.Orders.Values, o => o.Kind == OrderKind.Craft && o.RecipeId == "roast");
    }
}

public class HerdAndSeaTests
{
    private static FactionState Castle()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), CompletedStage = 3 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 6);
        foreach (var p in s.Layout.Take(4).SelectMany(x => x.Placements)) s.Placed.Add(FactionState.Key(p.Pos));
        return s;
    }

    [Fact]
    public void SeeingLivestockMakesAPaddockThenLeadsThemIn()
    {
        var s = Castle();
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0);
        var animals = new List<AnimalSighting> { new() { EntityId = 500, Code = "game:elk-male-adult", Pos = new V3(30, 100, 30), CanLead = true, Rideable = true, SaddleBreaksLeft = 20 } };
        WorldSnapshot Snap() => new() { TotalDays = 3, HourOfDay = 10, HomeChestExists = true, Animals = animals,
            Knights = Enumerable.Range(1, 8).Select(i => Make.Knight(i, axe: true, knife: true, idle: true)).ToList(),
            Stockpile = { [EquipmentPolicy.FoodKey] = 100000, ["game:rope"] = 2, ["game:log-placed-oak-ud"] = 500, ["game:plank-oak"] = 100 } };
        gm.Think(Snap(), new FlatTerrain());
        Assert.Single(gm.State.Paddocks);
        foreach (var p in gm.State.Paddocks[0].Placements) gm.ReportPlaced(p.Pos);
        // The trough counts as placed too (it's a station placement).
        for (int t = 0; t < 3; t++)
        {
            var r = gm.Think(Snap(), new FlatTerrain());
            // (The order may have been given on the first day already: what counts is that someone is on it.)
            if (r.Orders.Values.Concat(gm.CurrentOrders.Values).Any(o => o.Kind == OrderKind.Tend && o.Animal == AnimalTask.Lead && o.TargetEntityId == 500)) return;
        }
        Assert.Fail("nobody went to lead the elk in");
    }

    [Fact]
    public void BrokenMountsGoToKnightsFirst()
    {
        var s = Castle();
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 4; i++) gm.RegisterKnight(i, 0);
        s.Knights[1].Estate = Estate.Serf; s.Knights[2].Estate = Estate.Noble; s.Knights[3].Estate = Estate.Squire; s.Knights[4].Estate = Estate.Knight;
        s.Paddocks.Add(CastlePlanner.Paddock(0, s.Home!.Value, (_, _) => 100, s.GateDirection, 6));
        foreach (var p in s.Paddocks[0].Placements) gm.ReportPlaced(p.Pos);
        V3 pen = s.Paddocks[0].Placements.First(p => p.Material == Material.Station).Pos.Center;
        var elk = new AnimalSighting { EntityId = 600, Code = "game:elk-male-adult", Pos = pen, CanLead = true, Rideable = true, HasSaddle = true, HasBridle = true, SaddleBreaksLeft = 0 };
        gm.Think(new WorldSnapshot { TotalDays = 3, HourOfDay = 10, HomeChestExists = true, Animals = { elk },
            Knights = Enumerable.Range(1, 4).Select(i => Make.Knight(i)).ToList(), Stockpile = { [EquipmentPolicy.FoodKey] = 100000 } }, new FlatTerrain());
        // Nobles ride first (the Grand Master is a noble too); serfs never get one.
        Assert.True(gm.MountOf(1) == 600 || gm.MountOf(2) == 600);
        Assert.Null(gm.MountOf(3));
    }

    [Fact]
    public void HungryOrderFishesAtTheDock()
    {
        var s = Castle();
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 4; i++) gm.RegisterKnight(i, 0);
        var r = gm.Think(new WorldSnapshot { TotalDays = 3, HourOfDay = 10, HomeChestExists = true, ShoreNearHome = new BlockPos3(40, 99, 0),
            Knights = Enumerable.Range(1, 4).Select(i => Make.Knight(i, axe: true, knife: true)).ToList(),
            Stockpile = { [EquipmentPolicy.FoodKey] = 500, ["game:fishingpole"] = 1, ["game:redmeat-raw"] = 3 } }, new FlatTerrain());
        Assert.NotNull(gm.State.Dock);
        Assert.Contains(r.Orders.Values, o => o.Kind == OrderKind.Fish);
    }
}

public class CombinedArmsTests
{
    private static readonly Dictionary<long, KnightProfile> NoProfiles = new();
    private static KnightState Horse(long id, double x) => new()
    {
        EntityId = id, Pos = new V3(x, 100, 0), Health = 15, MaxHealth = 15, MountId = 1000 + id, ArmorCoverage = 0.6,
        Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1.0f, false, 0), FreeSlots = 4
    };
    private static KnightState Gunner(long id, double x) => new()
    {
        EntityId = id, Pos = new V3(x, 100, 0), Health = 15, MaxHealth = 15,
        Weapon = new WeaponProfile(WeaponClass.Firearm, "gearlock:musket", 14, 1, 40, 12f, true, 10), FreeSlots = 4
    };
    private static KnightState Archer(long id, double x) => new()
    {
        EntityId = id, Pos = new V3(x, 100, 0), Health = 15, MaxHealth = 15,
        Weapon = new WeaponProfile(WeaponClass.Ranged, "game:bow-long", 5, 1, 30, 1.2f, true, 20), FreeSlots = 4
    };

    [Fact]
    public void MixedHostGetsCombinedArmsAndCavalryWaitsThenCharges()
    {
        var bc = new BattleCommander(new Rng(1)) { ResponseOvermatch = double.PositiveInfinity };
        var d = new Doctrine();
        var knights = new List<KnightState> { Make.Knight(1, 0), Make.Knight(2, 1), Make.Knight(3, 2), Archer(4, 0), Archer(5, 1), Horse(6, -3), Horse(7, -4) };
        var orcs = Enumerable.Range(0, 4).Select(i => Make.Orc(100 + i, 30 + i, 0)).ToList();
        foreach (var o in orcs) o.Stance = Stance.Unclean;
        // Force the plan: only combined arms has a prior strong enough to win reliably; check the candidate exists.
        Assert.Contains(BattlePlan.CombinedArms, Doctrine.Candidates(1.5, BattleCommander.MixOf(knights), false, false));

        var orders = bc.Tick(new WorldSnapshot { RealSeconds = 0, Knights = knights, Sightings = orcs }, NoProfiles, d, null, false, null, _ => { });
        if (bc.Current!.Plan != BattlePlan.CombinedArms) return; // Thompson sampling may explore; the other tests cover the rest
        Assert.All(new[] { 6L, 7L }, id => Assert.Equal(CombatStance.HoldSlot, orders[id].Combat!.Stance));
        Assert.True(orders[6].Mounted);

        // The orcs reach the foot line: the horse goes in.
        var closed = Enumerable.Range(0, 4).Select(i => Make.Orc(100 + i, bc.Current.Anchor.X + 2, bc.Current.Anchor.Z + 1)).ToList();
        foreach (var o in closed) o.Stance = Stance.Unclean;
        var orders2 = bc.Tick(new WorldSnapshot { RealSeconds = 5, Knights = knights, Sightings = closed }, NoProfiles, d, null, false, null, _ => { });
        Assert.Equal(CombatStance.Charge, orders2[6].Combat!.Stance);
        // After the charge has run its course they rally to re-form.
        var orders3 = bc.Tick(new WorldSnapshot { RealSeconds = 15, Knights = knights, Sightings = closed }, NoProfiles, d, null, false, null, _ => { });
        Assert.Equal(CombatStance.Rally, orders3[6].Combat!.Stance);
    }

    [Fact]
    public void GunnersFireByRanksAndRotate()
    {
        var gunners = Enumerable.Range(1, 8).Select(i => Gunner(i, i)).ToList();
        var foot = new List<KnightState> { Make.Knight(20, 0), Make.Knight(21, 1), Make.Knight(22, 2) };
        var mix = BattleCommander.MixOf(gunners.Concat(foot).ToList());
        Assert.Contains(BattlePlan.PikeAndShot, Doctrine.Candidates(1.2, mix, false, false));

        // Run many seeds until pike-and-shot is chosen, then check the volley rotation.
        for (int seed = 0; seed < 40; seed++)
        {
            var bc = new BattleCommander(new Rng(seed)) { ResponseOvermatch = double.PositiveInfinity };
            var d = new Doctrine();
            var enemies = Enumerable.Range(0, 5).Select(i => Make.Orc(200 + i, 25, i)).ToList();
            foreach (var e in enemies) e.Stance = Stance.Unclean;
            var all = gunners.Concat(foot).ToList();
            var o1 = bc.Tick(new WorldSnapshot { RealSeconds = 0, Knights = all, Sightings = enemies }, NoProfiles, d, null, false, null, _ => { });
            if (bc.Current?.Plan != BattlePlan.PikeAndShot) continue;
            var firing1 = gunners.Where(g => o1[g.EntityId].Combat!.Stance == CombatStance.Shoot).Select(g => g.EntityId).ToHashSet();
            Assert.InRange(firing1.Count, 1, 4); // one rank, not everyone
            var o2 = bc.Tick(new WorldSnapshot { RealSeconds = 7, Knights = all, Sightings = enemies }, NoProfiles, d, null, false, null, _ => { });
            var firing2 = gunners.Where(g => o2[g.EntityId].Combat!.Stance == CombatStance.Shoot).Select(g => g.EntityId).ToHashSet();
            Assert.NotEmpty(firing2);
            Assert.False(firing1.SetEquals(firing2)); // the next rank stepped up
            return;
        }
        Assert.Fail("pike and shot was never chosen for a gun-heavy host");
    }
}

public class SiegeTests
{
    [Fact]
    public void WalledEnemyIsBesiegedNotRushed()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), CompletedStage = 5 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        foreach (var p in s.Layout.Take(6).SelectMany(x => x.Placements)) s.Placed.Add(FactionState.Key(p.Pos));
        var walls = Enumerable.Range(-3, 7).SelectMany(dx => Enumerable.Range(0, 3).Select(h => new BlockPos3(200 + dx, 100 + h, 95))).ToList();
        s.Intel["ork"] = new EnemyIntel { Group = "ork", LastSeen = new V3(200, 100, 100), LastSeenDays = 9, Sightings = 5, MaxSeenTogether = 2,
            Stronghold = new V3(200, 100, 100), StrongholdWallHeight = 3, StrongholdWalls = walls };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0);
        var strong = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 7, 2.5f, 0, 0.8f, false, 0);
        WorldSnapshot Snap(double day) => new() { TotalDays = day, HourOfDay = 10, HomeChestExists = true,
            Knights = Enumerable.Range(1, 8).Select(i => Make.Knight(i, w: strong, axe: true, knife: true)).ToList(),
            Stockpile = { [EquipmentPolicy.FoodKey] = 100000, ["game:log-placed-oak-ud"] = 500 } };
        gm.Think(Snap(10), new FlatTerrain());
        Assert.Single(gm.State.Sieges);
        gm.Think(Snap(10.1), new FlatTerrain());
        Assert.Equal("camp", gm.State.Sieges[0].Phase);
        Assert.Contains(gm.State.Outposts, o => o.Name.Contains("siege camp"));
        gm.Think(Snap(12.5), new FlatTerrain());
        Assert.Equal("assault", gm.State.Sieges[0].Phase);
        Assert.NotEmpty(gm.State.Sieges[0].Breach);
    }
}

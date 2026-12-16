using HolyOrder.Core.Building;
using HolyOrder.Core.Economy;
using HolyOrder.Core;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

public class FleeTests
{
    [Fact]
    public void WithNoKeepSerfsRunAwayFromTheFightNotIntoIt()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        for (int i = 7; i <= 9; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        s.GrandMasterId = 1;
        var orcs = Enumerable.Range(0, 3).Select(i => Make.Orc(900 + i, 4 + i, 4, targeting: 7)).ToList();
        ThinkResult r = null!;
        for (int t = 0; t < 3; t++)
            r = gm.Think(new WorldSnapshot
            {
                TotalDays = 1 + t * 0.001, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id - 5, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8,
                    Weapon = id <= 6 ? new WeaponProfile(WeaponClass.Melee, "game:spear-generic-flint", 4, 2.5f, 0, 1, false, 0) : WeaponProfile.Unarmed }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = orcs
            }, new FlatTerrain());
        var serfOrders = gm.CurrentOrders.Where(kv => kv.Key >= 7 && kv.Value.Reason == "serfs flee the fight").ToList();
        Assert.NotEmpty(serfOrders);
        foreach (var (id, o) in serfOrders)
        {
            var to = o.Combat!.FallBackTo!.Value;
            Assert.True(to.HorizontalDistanceTo(new V3(5, 100, 4)) > 15, $"serf {id} flees to {to}, still in the fight");
        }
    }
}

public class UnreachableCampTests
{
    [Fact]
    public void ACampNobodyCanWalkToIsGivenUpAndNotChosenAgain()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1, Shelter = new BlockPos3(-30, 100, 0) };
        s.Layout = Building.CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        WorldSnapshot Snap(int noPath, List<SiteSurvey>? sites = null) => new()
        {
            TotalDays = 1, DayOfYear = 20, HourOfDay = 10, RealSeconds = 500, HomeNoPathRecent = noPath,
            Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(-25 + id, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8 }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, SiteCandidates = sites ?? new()
        };
        gm.Think(Snap(5), new FlatTerrain());
        Assert.NotNull(s.Home); // a few failed routes are nothing
        var sites = new List<SiteSurvey> { new() { Center = new BlockPos3(2, 100, 2), Flatness = 1 }, new() { Center = new BlockPos3(-40, 100, 10), Flatness = 0.5 } };
        gm.Think(Snap(40, sites), new FlatTerrain());
        Assert.Contains(new BlockPos3(0, 100, 0), s.AbandonedSites);
        for (int t = 0; t < 3 && s.Home == null; t++) gm.Think(Snap(0, sites), new FlatTerrain());
        Assert.NotNull(s.Home);
        Assert.True(s.Home!.Value.Center.HorizontalDistanceTo(new V3(0, 100, 0)) >= 16, $"chose {s.Home} again");
    }
}

public class BareHandsTests
{
    [Fact]
    public void BareHandedFoundersDoNotCloseOnBears()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 10; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        var bears = Enumerable.Range(0, 3).Select(i => new Sighting { EntityId = 900 + i, Code = "game:bear-male-brown", GroupKey = "bear", Pos = new V3(20 + i, 100, 10), Health = 40, MaxHealth = 40, WeaponDamage = 8, Stance = Stance.Unclean }).ToList();
        for (int t = 0; t < 3; t++)
            gm.Think(new WorldSnapshot
            {
                TotalDays = 1 + t * 0.001, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, Weapon = WeaponProfile.Unarmed }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = bears
            }, new FlatTerrain());
        // One keeps watch; the rest do not form a line of bare hands against three bears.
        int standing = gm.CurrentOrders.Values.Count(o => o.Kind == OrderKind.Fight && o.Combat?.Stance != CombatStance.FallBack);
        Assert.True(standing <= 1, string.Join(",", gm.CurrentOrders.Values.Select(o => o.Kind + ":" + o.Combat?.Stance + ":" + o.Reason)));
    }
}

public class NightWatchTests
{
    private static (GrandMaster gm, FactionState s) Camp(int men, int serfs)
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= men; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        for (int i = men + 1; i <= men + serfs; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        s.GrandMasterId = 1;
        return (gm, s);
    }

    private static WorldSnapshot Night(FactionState s, double days, double hour) => new()
    {
        TotalDays = days, DayOfYear = 20, HourOfDay = hour, RealSeconds = 100 + days * 1000,
        Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id % 5, 100, id / 5), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8,
            Weapon = id <= 6 ? new WeaponProfile(WeaponClass.Melee, "game:spear-generic-flint", 4, 2.5f, 0, 1, false, 0) : WeaponProfile.Unarmed }).ToList(),
        Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }
    };

    [Fact]
    public void ACampKeepsAWatchOfArmedMenThatChangesEachShift()
    {
        var (gm, s) = Camp(10, 30);
        HashSet<long> Watch(double days, double hour)
        {
            gm.Think(Night(s, days, hour), new FlatTerrain());
            return gm.CurrentOrders.Where(kv => kv.Value.Reason == "night watch").Select(kv => kv.Key).ToHashSet();
        }
        var first = Watch(1.95, 22.8);
        Assert.InRange(first.Count, 2, 6);               // about one man for eight sleepers, not one man for forty
        Assert.All(first, id => Assert.True(id <= 6));    // the armed stand it
        var second = Watch(2.05, 1.2);
        Assert.NotEqual(first, second);                   // the small-hours shift is other men
        Assert.Contains(gm.CurrentOrders, kv => kv.Value.Kind == OrderKind.Rest && kv.Value.Reason!.StartsWith("night"));
    }
}

public class ChestFallbackTests
{
    private sealed class ChestMaterials : IMaterialCatalog
    {
        public (string MatchKey, int Quantity)? ItemFor(Material m) => m == Material.Chest ? ("game:chest-*", 1) : null;
        public IReadOnlyList<(string MatchKey, int Quantity)> OptionsFor(Material m) => m == Material.Chest
            ? new List<(string, int)> { ("game:chest-*", 1), ("game:stationarybasket-*", 1), ("game:storagevessel-*", 1) } : new();
    }

    [Fact]
    public void WithNoReedsToBeFoundTheCampTakesAnotherChest()
    {
        var book = new FakeRecipeBook();
        // The wooden chest needs nails nobody can make; the reed basket needs reeds; the vessel needs clay.
        book.Recipes.Add(new("grid-chest", "game:chest-east", 1, "grid", new() { new("game:nails", 4) }));
        book.Recipes.Add(new("grid-reedchest", "game:stationarybasket-east", 1, "grid", new() { new("game:cattailtops", 24) }));
        book.Recipes.Add(new("grid-vessel", "game:storagevessel-east", 1, "grid", new() { new("game:clay-blue", 8) }));
        var reeds = new KindBook(book, new() { ["game:cattailtops"] = "reeds", ["game:clay-blue"] = "clay" });
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), reeds, new[] { "grid", "knap" }, new ChestMaterials(), new Rng(5));
        var snap = new WorldSnapshot { TotalDays = 1, HourOfDay = 10, Stockpile = new() };
        var chest = new Placement(new BlockPos3(0, 100, 0), Material.Chest, -1);
        Assert.Equal("game:stationarybasket-*", gm.ItemForTest(chest, snap)?.MatchKey);
        gm.FruitlessForTest("reeds", 5);
        Assert.Equal("game:storagevessel-*", gm.ItemForTest(chest, snap)?.MatchKey);
    }

    private sealed class KindBook(FakeRecipeBook inner, Dictionary<string, string> kinds) : IRecipeBook
    {
        public IEnumerable<RecipeOption> WaysToMake(string matchKey) => inner.WaysToMake(matchKey);
        public string? GatherKindFor(string matchKey) => kinds.TryGetValue(matchKey, out var k) ? k : inner.GatherKindFor(matchKey);
        public bool Matches(string matchKey, string itemKey) => inner.Matches(matchKey, itemKey);
    }
}

public class StaleMaterialTests
{
    private sealed class ChestMaterials : IMaterialCatalog
    {
        public (string MatchKey, int Quantity)? ItemFor(Material m) => m == Material.Chest ? ("game:stationarybasket-*", 1) : null;
        public IReadOnlyList<(string MatchKey, int Quantity)> OptionsFor(Material m) => m == Material.Chest
            ? new List<(string, int)> { ("game:stationarybasket-*", 1), ("game:storagevessel-*", 1) } : new();
    }

    [Fact]
    public void AChestThatNeverComesIsSetAsideForAnother()
    {
        var book = new FakeRecipeBook();
        book.Recipes.Add(new("grid-reedchest", "game:stationarybasket-east", 1, "grid", new() { new("game:stick", 24) }));
        book.Recipes.Add(new("grid-vessel", "game:storagevessel-east", 1, "grid", new() { new("game:flint", 8) }));
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), book, new[] { "grid", "knap" }, new ChestMaterials(), new Rng(5));
        var snap = new WorldSnapshot { TotalDays = 1, HourOfDay = 10, Stockpile = new() };
        var chest = new Placement(new BlockPos3(0, 100, 0), Material.Chest, -1);
        gm.SetDayForTest(1.0);
        Assert.Equal("game:stationarybasket-*", gm.ItemForTest(chest, snap)?.MatchKey);
        gm.SetDayForTest(1.2);
        Assert.Equal("game:stationarybasket-*", gm.ItemForTest(chest, snap)?.MatchKey);
        gm.SetDayForTest(1.4);
        Assert.Equal("game:storagevessel-*", gm.ItemForTest(chest, snap)?.MatchKey);
    }
}

public class ChestNoPlanTests
{
    private sealed class ChestMaterials : IMaterialCatalog
    {
        public (string MatchKey, int Quantity)? ItemFor(Material m) => m == Material.Chest ? ("game:chest-*", 2) : null;
        public IReadOnlyList<(string MatchKey, int Quantity)> OptionsFor(Material m) => m == Material.Chest
            ? new List<(string, int)> { ("game:chest-*", 2), ("game:stationarybasket-*", 2), ("game:storagevessel-*", 2) } : new();
    }

    [Fact]
    public void WhenTheOnlyMakeableChestIsSetAsideItIsStillTakenOverOneThatCannotBeMade()
    {
        // bench 0.8.148, lived-in world: "chest-* 0/2 NO PLAN" for good once the basket had been waited on too long.
        var book = new FakeRecipeBook();
        book.Recipes.Add(new("grid-reedchest", "game:stationarybasket-east", 1, "grid", new() { new("game:stick", 24) }));
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), book, new[] { "grid", "knap" }, new ChestMaterials(), new Rng(5));
        var snap = new WorldSnapshot { TotalDays = 1, HourOfDay = 10, Stockpile = new() };
        var chest = new Placement(new BlockPos3(0, 100, 0), Material.Chest, -1);
        gm.SetDayForTest(1.0);
        Assert.Equal("game:stationarybasket-*", gm.ItemForTest(chest, snap)?.MatchKey);
        gm.SetDayForTest(1.4); // waited too long: set aside, and neither other chest has any way to be made
        Assert.Equal("game:stationarybasket-*", gm.ItemForTest(chest, snap)?.MatchKey);
    }
}

public class SiteWithWorkTests
{
    [Fact]
    public void ACampWithBlocksStandingIsNotGivenUpOverFailedRoutes()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        s.Layout = Building.CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        foreach (var pl in s.Layout.SelectMany(st => st.Placements).Take(10)) s.Placed.Add(FactionState.Key(pl.Pos));
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        gm.Think(new WorldSnapshot
        {
            TotalDays = 1, DayOfYear = 20, HourOfDay = 10, RealSeconds = 900, HomeNoPathRecent = 80,
            Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8 }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }
        }, new FlatTerrain());
        Assert.Equal(new BlockPos3(0, 100, 0), s.Home);
        Assert.Empty(s.AbandonedSites);
    }
}

public class StickyChoiceTests
{
    private sealed class ChestMaterials : IMaterialCatalog
    {
        public (string MatchKey, int Quantity)? ItemFor(Material m) => m == Material.Chest ? ("game:stationarybasket-*", 1) : null;
        public IReadOnlyList<(string MatchKey, int Quantity)> OptionsFor(Material m) => m == Material.Chest
            ? new List<(string, int)> { ("game:stationarybasket-*", 1), ("game:storagevessel-*", 1) } : new();
    }

    [Fact]
    public void OnceAChestIsChosenItIsNotSwappedBackAndForth()
    {
        var book = new FakeRecipeBook();
        book.Recipes.Add(new("grid-reedchest", "game:stationarybasket-east", 1, "grid", new() { new("game:stick", 24) }));
        book.Recipes.Add(new("grid-vessel", "game:storagevessel-east", 1, "grid", new() { new("game:flint", 8) }));
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), book, new[] { "grid", "knap" }, new ChestMaterials(), new Rng(5));
        var snap = new WorldSnapshot { TotalDays = 1, HourOfDay = 10, Stockpile = new() };
        var chest = new Placement(new BlockPos3(0, 100, 0), Material.Chest, -1);
        gm.SetDayForTest(1.0);
        Assert.Equal("game:stationarybasket-*", gm.ItemForTest(chest, snap)?.MatchKey);
        gm.FruitlessForTest("sticks", 5);   // sticks hopeless: give the basket up once
        Assert.Equal("game:storagevessel-*", gm.ItemForTest(chest, snap)?.MatchKey);
        gm.FruitlessForTest("sticks", 0);   // a stick seen again: still the vessel, no flip back
        gm.SetDayForTest(1.05);
        Assert.Equal("game:storagevessel-*", gm.ItemForTest(chest, snap)?.MatchKey);
    }
}

public class LairTests
{
    [Fact]
    public void ACampUnderADragonsLairIsTakenUpAfterItKillsThree()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        s.Layout = Building.CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        foreach (var pl in s.Layout.SelectMany(st => st.Placements).Take(20)) s.Placed.Add(FactionState.Key(pl.Pos));
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 10; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        var dragon = new Sighting { EntityId = 900, Code = "fantasycreatures:dragon-red", Pos = new V3(20, 100, 0), Health = 200, MaxHealth = 200,
            WeaponDamage = 12, GroupKey = "dragon", Lair = new V3(57, 100, 0), Stance = Stance.Unclean };
        gm.Think(Snap(s, new(), dragon), new FlatTerrain());
        Assert.NotNull(s.Home);
        var deaths = Enumerable.Range(1, 3).Select(i => new DeathReport(i, new V3(i, 100, 0), dragon.Code, "dragon", "fire", 900)).ToList();
        gm.Think(Snap(s, deaths, dragon), new FlatTerrain());
        Assert.Null(s.Home);
        Assert.Contains(new BlockPos3(0, 100, 0), s.AbandonedSites);
    }

    [Fact]
    public void RaccoonsNearALairAreNotTheLairsBeast()
    {
        // bench0887: three Rangers killed by raccoons near a dragon's lair 80 out; the camp fled from "the beast of the lair".
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        s.Layout = Building.CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        foreach (var pl in s.Layout.SelectMany(st => st.Placements).Take(20)) s.Placed.Add(FactionState.Key(pl.Pos));
        s.Lairs.Add(new V3(80, 100, 0));
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 10; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        var raccoon = new Sighting { EntityId = 901, Code = "game:raccoon-male", Pos = new V3(70, 100, 0), Health = 6, MaxHealth = 6, WeaponDamage = 2, GroupKey = "raccoon", Stance = Stance.Unclean };
        gm.Think(Snap(s, new(), raccoon), new FlatTerrain());
        var deaths = Enumerable.Range(1, 3).Select(i => new DeathReport(i, new V3(60 + i, 100, 0), raccoon.Code, "raccoon", "battle", 901)).ToList();
        gm.Think(Snap(s, deaths, raccoon), new FlatTerrain());
        Assert.NotNull(s.Home);
    }

    private static WorldSnapshot Snap(FactionState s, List<DeathReport> deaths, Sighting d) => new()
    {
        TotalDays = 1, DayOfYear = 20, HourOfDay = 10, RealSeconds = 500, Deaths = deaths,
        Knights = s.Knights.Keys.Where(id => !deaths.Any(x => x.KnightId == id)).Select(id => new KnightState { EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8 }).ToList(),
        Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = new() { d }
    };
}

public class DragonVendettaTests
{
    [Fact]
    public void WhenAWoundedDragonComesForTheCampEveryoneGetsClear()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        s.Lairs.Add(new V3(200, 100, 0));
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0, estate: i <= 4 ? Estate.ManAtArms : Estate.Serf);
        s.GrandMasterId = 1;
        WorldSnapshot Snap(int phase, double t) => new()
        {
            TotalDays = 1 + t, DayOfYear = 20, HourOfDay = 10, RealSeconds = 500 + t * 1000,
            Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id * 3, 100, 5), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8 }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 },
            Vendettas = phase > 0 ? new() { new DragonVendetta(new V3(0, 0, 0), 777, phase) } : new()
        };
        gm.Think(Snap(1, 0), new FlatTerrain());
        Assert.DoesNotContain(gm.CurrentOrders, kv => kv.Value.Reason == "flee the dragon"); // still following its hunters: no alarm yet
        gm.Think(Snap(2, 0.001), new FlatTerrain());
        var flee = gm.CurrentOrders.Where(kv => kv.Value.Reason == "flee the dragon").ToList();
        Assert.Equal(8, flee.Count);
        Assert.All(flee, kv => Assert.True(kv.Value.Target!.Value.X < -50, $"{kv.Key} flees to {kv.Value.Target}, toward the lair side"));
        gm.Think(Snap(2, 0.002), new FlatTerrain());
        Assert.Equal(8, gm.CurrentOrders.Count(kv => kv.Value.Reason == "flee the dragon")); // and they keep going
    }
}

public class BearInCampTests
{
    [Theory]
    [InlineData(14)]
    [InlineData(3)]
    public void ABearInCampIsMobbedOrEveryoneWithdrawsNobodyStandsAlone(int men)
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= men; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        s.GrandMasterId = 1;
        var bear = new Sighting { EntityId = 900, Code = "game:bear-brown-adult-female", Pos = new V3(2, 100, 2), Health = 18, MaxHealth = 18,
            WeaponDamage = 6, GroupKey = "creatures", TargetingEntityId = 1 };
        for (int t = 0; t < 3; t++)
            gm.Think(new WorldSnapshot
            {
                TotalDays = 1 + t * 0.001, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = id == 1 ? new V3(3, 100, 3) : new V3(Math.Cos(id) * (8 + id), 100, Math.Sin(id) * (8 + id)), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, Weapon = WeaponProfile.Unarmed }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = new() { bear }
            }, new FlatTerrain());
        var fighting = gm.CurrentOrders.Where(kv => kv.Value.Kind == OrderKind.Fight && kv.Value.Combat?.Stance != CombatStance.FallBack).Select(kv => kv.Key).ToList();
        Assert.True(fighting.Count != 1, $"{men} men: only {string.Join(",", fighting)} stands against the bear");
    }
}

public class StuckTests
{
    [Fact]
    public void AManWhoFailsToEatOverAndOverGoesToFindHisOwnFood()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = 1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 4; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        string? fail = null; bool done = false;
        WorldSnapshot Snap(double t) => new()
        {
            TotalDays = 1 + t / 1000, DayOfYear = 20, HourOfDay = 10, RealSeconds = t, HomeChestExists = true,
            Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id * 3, 100, 0), Health = 15, MaxHealth = 15, Satiety = id == 1 ? 0.1 : 1, FreeSlots = 8,
                JobFinishedOrFailed = id == 1 && done, LastJobFailure = id == 1 ? fail : null }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }
        };
        gm.Think(Snap(0), new FlatTerrain());
        Assert.Equal(OrderKind.Eat, gm.CurrentOrders[1].Kind);
        // Each try fails: no path to the larder.
        done = true; fail = "no path";
        for (double t = 10; t <= 40; t += 10) gm.Think(Snap(t), new FlatTerrain());
        Assert.Equal(OrderKind.Gather, gm.CurrentOrders[1].Kind);
        Assert.True(gm.StuckDropped >= 1);
        // Finding his own food fails at that spot too: he walks off and starts over somewhere else.
        bool steppedOff = false;
        for (double t = 50; t <= 300; t += 10) { gm.Think(Snap(t), new FlatTerrain()); steppedOff |= gm.CurrentOrders[1].Reason == "stuck: tries another spot"; }
        Assert.Contains(gm.StuckByOrder, kv => kv.Key.StartsWith("Gather:"));
        Assert.True(steppedOff, "never tried another spot");
    }
}

public class CampFoodTests
{
    [Fact]
    public void WithNoChestAManCarryingPlentyBringsFoodInWhenTheCampIsHungry()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        s.Layout = Building.CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5)) { ShelterFirst = false };
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        for (int t = 0; t < 3; t++)
            gm.Think(new WorldSnapshot
            {
                TotalDays = 1 + t * 0.01, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t * 10,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = id == 8 ? new V3(60, 100, 0) : new V3(id, 100, 2), Health = 15, MaxHealth = 15,
                    Satiety = id == 8 ? 0.9 : id <= 3 ? 0.2 : 0.9, PackFood = id == 8 ? 100_000 : 0, FreeSlots = 8, JobFinishedOrFailed = true }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 100_000 }
            }, new FlatTerrain());
        Assert.Contains(gm.CurrentOrders[8].Reason, new[] { "bring food: men at the camp are hungry", "keep the camp's stores" }); // either way he takes his food to the camp
    }
}

public class LessonTests
{
    [Fact]
    public void BearsKillingTheUnarmedTeachTheNextOrderSpearsFirst()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        WorldSnapshot Snap(double t, List<DeathReport> deaths) => new()
        {
            TotalDays = 1 + t, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t * 1000, Deaths = deaths,
            Knights = s.Knights.Keys.Where(id => deaths.All(d => d.KnightId != id) && id > 3 || t == 0).Select(id => new KnightState { EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, Weapon = WeaponProfile.Unarmed }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }
        };
        gm.Think(Snap(0, new()), new FlatTerrain());
        gm.Think(Snap(0.01, Enumerable.Range(1, 3).Select(i => new DeathReport(i, new V3(i, 100, 0), "game:bear-male-brown", "bear", "battle", 77)).ToList()), new FlatTerrain());
        Assert.True(gm.Lessons.Knows("beast-unarmed"));
        Assert.True(gm.Lessons.TakeDirty());
        // The next Order, given the same book.
        var s2 = new FactionState();
        var gm2 = new GrandMaster(s2, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5)) { Lessons = gm.Lessons };
        Assert.False(gm2.ArmsFirst);
        gm2.ApplyLessons(announce: true);
        Assert.True(gm2.ArmsFirst);
        Assert.Contains(s2.Doctrine.Chronicle, l => l.Contains("pears before bears"));
        Assert.Equal(1, gm.Lessons.Foundings);
    }
}

public class OrkClanTests
{
    private static (GrandMaster gm, FactionState s) Realm()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = 1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0, estate: i <= 4 ? Estate.ManAtArms : Estate.Serf);
        s.GrandMasterId = 1; s.Knights[1].Traits.Zeal = 0.5; s.Knights[1].Traits.Courage = 0.5;
        return (gm, s);
    }

    private static ThinkResult Tick(GrandMaster gm, FactionState s, double day, OrkClan clan, OrkEnvoy? envoy, int food, int logs = 0) => gm.Think(new WorldSnapshot
    {
        TotalDays = day, DayOfYear = 20, HourOfDay = 10, RealSeconds = day * 1000, HomeChestExists = true,
        Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8,
            Weapon = new WeaponProfile(WeaponClass.Melee, "game:spear-generic-flint", 4, 2.5f, 0, 1, false, 0) }).ToList(),
        Stockpile = new() { [EquipmentPolicy.FoodKey] = food, ["game:log-placed-oak-ud"] = logs },
        OrkClans = new() { clan }, OrkEnvoys = envoy == null ? new() : new() { envoy }
    }, new FlatTerrain());

    [Fact]
    public void AnEnvoyIsSentAwayUnlessTheOrderIsShortOfWhatItBrings()
    {
        var (gm, s) = Realm();
        var clan = new OrkClan(7, "the Gutrippers", new V3(200, 100, 0), 40, -10, false, 0);
        var r = Tick(gm, s, 1, clan, new OrkEnvoy(7, 900, new V3(40, 100, 0), 3, "game:redmeat-raw", 10), food: 1_000_000, logs: 200);
        Assert.Contains((900L, "refuse"), r.EnvoyAnswers);
        Assert.Contains(900L, gm.ParleyWith); // he is not cut down while he stands there
        Assert.True(s.Clans.ContainsKey(7));
        // Hungry, and with logs to spare: someone takes logs out to trade.
        var (gm2, s2) = Realm();
        Tick(gm2, s2, 1, clan, new OrkEnvoy(7, 901, new V3(40, 100, 0), 3, "game:redmeat-raw", 10), food: 100, logs: 200);
        Assert.Contains(gm2.CurrentOrders.Values, o => o.Kind == OrderKind.Trade && o.RecipeId == "envoy" && o.TargetEntityId == 901 && o.ResourceKind == "game:log-placed-oak-ud");
    }

    [Fact]
    public void InAFeudTheEnvoyIsCutDownAndABloodiedOrderAsksForTruce()
    {
        var (gm, s) = Realm();
        var feud = new OrkClan(7, "the Gutrippers", new V3(200, 100, 0), 40, -60, true, 1);
        s.DeathCauses["battle: orc"] = 7;
        var r = Tick(gm, s, 1, feud, new OrkEnvoy(7, 900, new V3(40, 100, 0), 3, "game:redmeat-raw", 10), food: 1_000_000);
        Assert.Contains((900L, "attack"), r.EnvoyAnswers);
        Assert.Contains(900L, gm.StrikeEnvoys);
        Assert.Contains((7, "truce"), r.ClanDeclarations);
        // The truce holds once the feud is over: the clan's orks on their own land are watched, not attacked.
        Tick(gm, s, 2.5, feud with { Feud = false }, null, food: 1_000_000);
        Assert.Contains(7, gm.TruceClans);
    }
}

public class WolfTests
{
    [Fact]
    public void AgainstWolvesSerfsCloseUpBehindTheArmedInsteadOfRunningAndFightBackWhenCaught()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        for (int i = 7; i <= 12; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        s.GrandMasterId = 1;
        var wolves = Enumerable.Range(0, 4).Select(i => new Sighting { EntityId = 900 + i, Code = "game:wolf-male", Pos = new V3(10 + i, 100, 8), Health = 12, MaxHealth = 12,
            WeaponClass = WeaponClass.Melee, WeaponDamage = 5, GroupKey = "wolf", Stance = Stance.Unclean, TargetingEntityId = i == 0 ? 7 : null }).ToList();
        for (int t = 0; t < 3; t++)
            gm.Think(new WorldSnapshot
            {
                TotalDays = 1 + t * 0.001, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = id == 7 ? new V3(11, 100, 6) : new V3(id - 5, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8,
                    Weapon = id <= 6 ? new WeaponProfile(WeaponClass.Polearm, "game:spear-generic-flint", 4, 3f, 0, 1, false, 0) : WeaponProfile.Unarmed }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = wolves
            }, new FlatTerrain());
        Assert.Contains("he fights back", gm.CurrentOrders[7].Reason); // cornered (the wolf is on him): no outrunning it
        var closing = gm.CurrentOrders.Where(kv => kv.Key >= 8 && kv.Value.Reason == "serfs close up behind the line").ToList();
        Assert.NotEmpty(closing);
        Assert.DoesNotContain(gm.CurrentOrders, kv => kv.Key >= 7 && kv.Value.Reason == "serfs flee the fight");
        foreach (var (_, o) in closing) Assert.True(o.Combat!.FallBackTo!.Value.HorizontalDistanceTo(new V3(3, 100, 0)) < 15, "stays near the armed men");
    }

    [Fact]
    public void ASerfWithOnlyToolsGetsAwayFromAWolfThatIsNotYetOnHim()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        for (int i = 7; i <= 12; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        s.GrandMasterId = 1;
        var wolves = Enumerable.Range(0, 4).Select(i => new Sighting { EntityId = 900 + i, Code = "game:wolf-male", Pos = new V3(10 + i, 100, 8), Health = 12, MaxHealth = 12,
            WeaponClass = WeaponClass.Melee, WeaponDamage = 5, GroupKey = "wolf", Stance = Stance.Unclean, TargetingEntityId = i == 0 ? 7 : null }).ToList();
        for (int t = 0; t < 3; t++)
            gm.Think(new WorldSnapshot
            {
                TotalDays = 1 + t * 0.001, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = id == 7 ? new V3(11, 100, 4) : new V3(id - 5, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8,
                    Weapon = id <= 6 ? new WeaponProfile(WeaponClass.Polearm, "game:spear-generic-flint", 4, 3f, 0, 1, false, 0) : WeaponProfile.Unarmed }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = wolves
            }, new FlatTerrain());
        Assert.Equal("only his tools: he gets away from it", gm.CurrentOrders[7].Reason);
        Assert.Equal(CombatStance.FallBack, gm.CurrentOrders[7].Combat!.Stance);
    }
}

public class RangersRangeTests
{
    [Fact]
    public void RangersDoNotTakeCampLabourTheyGoProspecting()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        s.Layout = Building.CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5)) { ShelterFirst = false };
        for (int i = 1; i <= 10; i++) gm.RegisterKnight(i, 0, estate: i <= 3 ? Estate.ManAtArms : Estate.Serf);
        for (int i = 11; i <= 13; i++) { gm.RegisterKnight(i, 0, estate: Estate.ManAtArms); s.Knights[i].Ranger = true; }
        for (int t = 0; t < 3; t++)
            gm.Think(new WorldSnapshot
            {
                TotalDays = 1 + t * 0.01, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t * 10,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, JobFinishedOrFailed = true }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }
            }, new FlatTerrain());
        foreach (var id in new long[] { 11, 12, 13 })
        {
            var o = gm.CurrentOrders[id];
            Assert.False(o.Kind is OrderKind.Gather or OrderKind.Build or OrderKind.Craft, $"Ranger {id} was put to {o.Kind}: {o.Reason}");
        }
        // Three Rangers are one team (Bill: teams of two or three, never alone): they all go on their leader's errand.
        var team = Assert.Single(gm.RangerTeams);
        Assert.Equal(3, team.Count);
        var errand = gm.CurrentOrders[team[0]].Reason;
        Assert.All(team.Skip(1), id => Assert.Equal(errand + " (with his team)", gm.CurrentOrders[id].Reason));
    }
}

public class RangerFightTests
{
    [Fact]
    public void ARangerAtCampFightsOnlyWhatIsOnHisTeamAndNeverJoinsTheLine()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        for (int i = 20; i <= 21; i++) { gm.RegisterKnight(i, 0, estate: Estate.ManAtArms); s.Knights[i].Ranger = true; }
        s.GrandMasterId = 1;
        var wolves = Enumerable.Range(0, 4).Select(i => new Sighting { EntityId = 900 + i, Code = "game:wolf-male", Pos = new V3(10 + i, 100, 8), Health = 12, MaxHealth = 12,
            WeaponClass = WeaponClass.Melee, WeaponDamage = 5, GroupKey = "wolf", Stance = Stance.Unclean, TargetingEntityId = i == 0 ? 21 : null }).ToList();
        var bow = new WeaponProfile(WeaponClass.Ranged, "game:bow-crude", 3, 20f, 0, 1, false, 0);
        for (int t = 0; t < 3; t++)
            gm.Think(new WorldSnapshot
            {
                TotalDays = 1 + t * 0.001, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = id == 20 ? new V3(4, 100, 0) : id == 21 ? new V3(14, 100, 2) : new V3(id - 5, 100, 0),
                    Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8,
                    Weapon = id >= 20 ? bow : new WeaponProfile(WeaponClass.Polearm, "game:spear-generic-flint", 4, 3f, 0, 1, false, 0) }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = wolves
            }, new FlatTerrain());
        // 20 and 21 are a team with four wolves on them: never the line; they work as skirmishers together
        // (four wolves against two bowmen are worse than even: they fall back shooting, both at the same wolf, the one on 21).
        foreach (var id in new long[] { 20, 21 })
        {
            var o = gm.CurrentOrders[id];
            Assert.Equal(OrderKind.Fight, o.Kind);
            Assert.True(o.Combat!.Stance is CombatStance.Skirmish or CombatStance.FallBack, $"{id}: {o.Combat.Stance} {o.Reason}");
            Assert.Equal("ranger", o.Combat.BattleId);
        }
        Assert.Equal(900, gm.CurrentOrders[20].Combat!.TargetId);
        Assert.Equal(900, gm.CurrentOrders[21].Combat!.TargetId);
    }
}

public class RangerNightTests
{
    [Fact]
    public void RangersKeepNoCampWatchAndSleepOutOnTheMarch()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        for (int i = 20; i <= 21; i++) { gm.RegisterKnight(i, 0, estate: Estate.ManAtArms); s.Knights[i].Ranger = true; }
        var bow = new WeaponProfile(WeaponClass.Ranged, "game:bow-crude", 3, 20f, 0, 1, false, 0);
        for (int t = 0; t < 2; t++)
            gm.Think(new WorldSnapshot
            {
                TotalDays = 1.95 + t * 0.001, DayOfYear = 20, HourOfDay = 23, RealSeconds = 100 + t,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = id == 21 ? new V3(250, 100, 0) : new V3(id, 100, 0),
                    Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, JobFinishedOrFailed = true, Weapon = id >= 20 ? bow : WeaponProfile.Unarmed }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }
            }, new FlatTerrain());
        Assert.DoesNotContain(gm.CurrentOrders, kv => kv.Key >= 20 && kv.Value.Reason == "night watch");
        var far = gm.CurrentOrders[21];
        Assert.Equal(OrderKind.Rest, far.Kind);
        Assert.True(far.Target!.Value.HorizontalDistanceTo(new V3(250, 100, 0)) < 20, $"walked home to sleep: {far.Target}");
    }
}

public class GroundReadTests
{
    private sealed class HoleyTerrain : ITerrain
    {
        public int GroundY(int x, int z) => x > 100 ? -11 : 100; // east of x=100 the columns aren't loaded
    }

    [Fact]
    public void ACampIsNeverPlantedOnGroundThatCouldNotBeRead()
    {
        var s = new FactionState { FoundedDays = -1, Shelter = new BlockPos3(100, 100, 0), ShelterKind = "open" };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        for (int t = 0; t < 8; t++)
            gm.Think(new WorldSnapshot
            {
                TotalDays = 1 + t * 0.01, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t * 10,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(100 + id, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8 }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 },
                SiteCandidates = t == 7 ? new() { new SiteSurvey { Center = new BlockPos3(140, -11, 0), Flatness = 1 } } : new()
            }, new HoleyTerrain());
        Assert.True(s.Home is null || s.Home.Value.Y > 1, $"home at {s.Home}");
        Assert.All(s.Layout.SelectMany(st => st.Placements), p => Assert.True(p.Pos.Y > 1));
    }
}

public class TradeAndMiningTests
{
    private static WorldSnapshot Snap(FactionState s, double t, Func<long, bool>? pick = null, List<Sighting>? sightings = null, Func<long, V3>? pos = null) => new()
    {
        TotalDays = 1 + t * 0.001, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t,
        Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = pos?.Invoke(id) ?? new V3(id, 100, 2), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8,
            JobFinishedOrFailed = true, HasPickaxe = pick?.Invoke(id) ?? false }).ToList(),
        Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = sightings ?? new()
    };

    [Fact]
    public void WhileTheBandSearchesEachSerfWorksAtHisTrade()
    {
        var s = new FactionState();
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 12; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        s.Knights[5].Practice["gather:wood"] = 10; s.Knights[5].Trade = "gather:wood";
        s.Knights[6].Practice["dig"] = 10; s.Knights[6].Trade = "dig";
        s.Knights[7].Practice["gather:stones"] = 10; s.Knights[7].Trade = "gather:stones";
        gm.Think(Snap(s, 0, id => id == 7), new FlatTerrain()); // the first hour: each to his trade
        Assert.True(gm.CurrentOrders[5].Reason == "fell timber for the camp", string.Join("; ", gm.LastJobs.Select(j => j.Label)) + " | " + string.Join(",", s.Knights[5].Practice.Select(kv => kv.Key + "=" + kv.Value)) + " " + s.Knights[5].Estate + " adult=" + s.Knights[5].Adult + " fem=" + s.Knights[5].Female);
        Assert.Equal("dig clay for pots and molds", gm.CurrentOrders[6].Reason);
        Assert.True(gm.CurrentOrders[7].Kind == OrderKind.Mine, gm.CurrentOrders[7].Reason + " | " + string.Join("; ", gm.LastJobs.Select(j => j.Label + " " + j.Priority)));
    }

    [Fact]
    public void LooseCopperOnTheGroundSendsAManWithAPickToCutAStairDownBesideIt()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = 1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        s.Resources.Add(new ResourceMemory { Kind = "copper", Pos = new BlockPos3(60, 100, 0), SeenDays = 1 });
        for (int t = 0; t < 3; t++) gm.Think(Snap(s, t, id => id == 4), new FlatTerrain());
        var job = Assert.Single(gm.LastJobs, j => j.Label.StartsWith("Mine (gather ore): follow the copper"));
        var o = job.Make(new KnightState { EntityId = 4, HasPickaxe = true });
        Assert.Equal(OrderKind.Mine, o.Kind);
        Assert.Equal("mine the copper under the loose ore", o.Reason);
        Assert.True(o.Target!.Value.HorizontalDistanceTo(new V3(60, 100, 0)) < 6);
    }

    [Fact]
    public void AReedBedARangerReportsIsNotCrowdedOutByCommonFinds()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = 1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 4; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        gm.RegisterKnight(9, 0, estate: Estate.ManAtArms); s.Knights[9].Ranger = true;
        var finds = new List<ResourceMemory> { new() { Kind = "reeds", Pos = new BlockPos3(150, 100, 0), SeenDays = 0 } };
        for (int i = 0; i < 450; i++) finds.Add(new ResourceMemory { Kind = "wood", Pos = new BlockPos3(100 + i, 100, 50), SeenDays = 0.5 });
        s.UntoldFinds[9] = finds;
        gm.Think(Snap(s, 1, pos: id => id == 9 ? new V3(5, 100, 0) : new V3(id, 100, 2)), new FlatTerrain());
        Assert.Contains(s.Resources, r => r.Kind == "reeds");
    }

    [Fact]
    public void ARangerNotesTheGameHeSeesAndBringsWordOfItHome()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = 1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 4; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        gm.RegisterKnight(9, 0, estate: Estate.ManAtArms); s.Knights[9].Ranger = true;
        var deer = new List<Sighting> { new() { EntityId = 500, Code = "game:deer-redbrocket-adult-male", Pos = new V3(220, 100, 0), Health = 10, MaxHealth = 10, GroupKey = "deer", Stance = Stance.Prey } };
        gm.Think(Snap(s, 0, sightings: deer, pos: id => id == 9 ? new V3(200, 100, 0) : new V3(id, 100, 2)), new FlatTerrain());
        Assert.Contains(s.UntoldFinds[9], f => f.Kind == "game" && f.Note == "deer");
        Assert.DoesNotContain(s.Resources, r => r.Kind == "game");
        gm.Think(Snap(s, 1, pos: id => id == 9 ? new V3(5, 100, 0) : new V3(id, 100, 2)), new FlatTerrain());
        Assert.Contains(s.Resources, r => r.Kind == "game" && r.Note == "deer");
    }
}

public class WoundedTests
{
    [Fact]
    public void AWoundedManWithABeastOnHimFightsItRatherThanTurnHisBack()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        s.GrandMasterId = 1;
        var coon = new List<Sighting> { new() { EntityId = 900, Code = "game:raccoon-common-adult-female", Pos = new V3(5, 100, 2), Health = 6, MaxHealth = 6,
            WeaponClass = WeaponClass.Melee, WeaponDamage = 2, GroupKey = "raccoon", Stance = Stance.Unclean, TargetingEntityId = 3 } };
        for (int t = 0; t < 3; t++)
            gm.Think(new WorldSnapshot
            {
                TotalDays = 1 + t * 0.001, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = id == 3 ? new V3(4, 100, 0) : new V3(id - 10, 100, 0), Health = id == 3 ? 3 : 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8,
                    Weapon = new WeaponProfile(WeaponClass.Polearm, "game:spear-generic-flint", 4, 3f, 0, 1, false, 0) }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = coon
            }, new FlatTerrain());
        var o = gm.CurrentOrders[3];
        Assert.Equal(OrderKind.Fight, o.Kind);
        Assert.NotEqual(CombatStance.FallBack, o.Combat!.Stance);
    }
}

public class BearTests
{
    private static (GrandMaster gm, FactionState s, Sighting bear) Setup()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 30; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        s.GrandMasterId = 1;
        var bear = new Sighting { EntityId = 900, Code = "game:bear-brown-adult-female", Pos = new V3(5, 100, 2), Health = 40, MaxHealth = 40,
            WeaponClass = WeaponClass.Melee, WeaponDamage = 8, GroupKey = "bear", Stance = Stance.Unclean, TargetingEntityId = 3 };
        return (gm, s, bear);
    }

    private static ThinkResult Tick(GrandMaster gm, FactionState s, Sighting bear, int t, List<DeathReport>? deaths = null) =>
        gm.Think(new WorldSnapshot
        {
            TotalDays = 1 + t * 0.0005, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t,
            Knights = s.Knights.Keys.Where(id => deaths == null || !deaths.Any(d => d.KnightId == id)).Select(id => new KnightState { EntityId = id,
                Pos = id == 3 ? new V3(4, 100, 0) : new V3(id % 6, 100, id / 6), Health = id == 3 ? 3 : 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8,
                Weapon = new WeaponProfile(WeaponClass.Polearm, "game:spear-generic-flint", 4, 3f, 0, 1, false, 0) }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = new() { bear }, Deaths = deaths ?? new()
        }, new FlatTerrain());

    [Fact]
    public void AWoundedManDoesNotStandAgainstABear()
    {
        var (gm, s, bear) = Setup();
        ThinkResult r = null!;
        for (int t = 0; t < 3; t++) r = Tick(gm, s, bear, t);
        var o = r.Orders.GetValueOrDefault(3) ?? gm.CurrentOrders[3];
        Assert.False(o.Kind == OrderKind.Fight && o.Combat!.Stance == CombatStance.Engage && o.Combat.TargetId == 900, o.Reason);
    }

    [Fact]
    public void NoBareHandsAgainstABearAndTheSerfsKeepClear()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 12; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        for (int i = 13; i <= 20; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        s.GrandMasterId = 1;
        var bear = new Sighting { EntityId = 900, Code = "game:bear-brown-adult-male", Pos = new V3(6, 100, 3), Health = 40, MaxHealth = 40,
            WeaponClass = WeaponClass.Melee, WeaponDamage = 8, GroupKey = "bear", Stance = Stance.Unclean, TargetingEntityId = 5 };
        ThinkResult r = null!;
        for (int t = 0; t < 3; t++)
            r = gm.Think(new WorldSnapshot
            {
                TotalDays = 1 + t * 0.0005, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id % 5, 100, id / 5), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8,
                    Weapon = id == 4 || id > 12 ? WeaponProfile.Unarmed : new WeaponProfile(WeaponClass.Polearm, "game:spear-generic-flint", 4, 3f, 0, 1, false, 0) }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = new() { bear }
            }, new FlatTerrain());
        Assert.False(r.Orders.TryGetValue(4, out var o4) && o4.Combat?.Stance == CombatStance.Engage, o4?.Reason);
        Assert.DoesNotContain(r.Orders, kv => kv.Value.Reason == "serfs close up behind the line");
    }

    [Fact]
    public void FourDeadToABearAndNoneOfItsTheyBreakOffAndScatter()
    {
        var (gm, s, bear) = Setup();
        for (int t = 0; t < 3; t++) Tick(gm, s, bear, t);
        var dead = Enumerable.Range(10, 5).Select(id => new DeathReport(id, new V3(5, 100, 2), bear.Code, "bear", "battle", 900)).ToList();
        Tick(gm, s, bear, 3, dead);
        var r = Tick(gm, s, bear, 4);
        var fb = r.Orders.Values.Where(o => o.Kind == OrderKind.Fight).ToList();
        Assert.NotEmpty(fb);
        Assert.All(fb, o => Assert.Equal(CombatStance.FallBack, o.Combat!.Stance));
        Assert.True(fb.Select(o => o.Combat!.FallBackTo).Distinct().Count() > 3, "they scatter, not run as one crowd");
    }
}

public class BesetTests
{
    [Fact]
    public void ABearOnASerfOutAtHisTradeDrawsTheArmedMenThoughNoneStandNear()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = 0 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        for (int i = 7; i <= 10; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        s.GrandMasterId = 1;
        var bear = new List<Sighting> { new() { EntityId = 900, Code = "game:bear-male-brown", Pos = new V3(90, 100, 2), Health = 40, MaxHealth = 40,
            WeaponClass = WeaponClass.Melee, WeaponDamage = 8, GroupKey = "bear", Stance = Stance.Unclean, TargetingEntityId = 9 } };
        for (int t = 0; t < 3; t++)
            gm.Think(new WorldSnapshot
            {
                TotalDays = 1 + t * 0.001, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = id == 9 ? new V3(91, 100, 0) : new V3(id, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8,
                    Weapon = id <= 6 ? new WeaponProfile(WeaponClass.Polearm, "game:spear-generic-flint", 4, 3f, 0, 1, false, 0) : WeaponProfile.Unarmed }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = bear
            }, new FlatTerrain());
        Assert.Contains(gm.CurrentOrders, kv => kv.Key <= 6 && kv.Value.Kind == OrderKind.Fight && kv.Value.Combat?.Stance != CombatStance.FallBack);
    }
}

public class StoreKeeperTests
{
    [Fact]
    public void WithNoChestTwoSerfsKeepTheCampStores()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        s.Layout = Building.CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5)) { ShelterFirst = false };
        for (int i = 1; i <= 3; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        for (int i = 4; i <= 12; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        for (int t = 0; t < 3; t++)
            gm.Think(new WorldSnapshot
            {
                TotalDays = 1 + t * 0.01, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t * 10,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id * 4, 100, 2), Health = 15, MaxHealth = 15, Satiety = 0.9,
                    PackFood = id == 7 ? 5000 : id == 9 ? 3000 : 100, FreeSlots = 8, JobFinishedOrFailed = true }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 100_000 }
            }, new FlatTerrain());
        Assert.Equal(new long[] { 7, 9 }, gm.StoreKeepers.OrderBy(x => x).ToArray());
        Assert.Equal("keep the camp's stores", gm.CurrentOrders[7].Reason);
    }
}

public class RangerTeamTests
{
    [Theory]
    [InlineData(15, false, "3,3,3,3,3")]
    [InlineData(7, false, "3,2,2")]
    [InlineData(4, false, "2,2")]
    [InlineData(1, false, "1")]
    [InlineData(15, true, "5,5,5")]
    [InlineData(11, true, "5,3,3")]
    [InlineData(8, true, "5,3")]
    [InlineData(7, true, "5,2")]
    public void TeamsAreTwosAndThreesOrFivesWhenRangersAreBeingLost(int n, bool wary, string expected) =>
        Assert.Equal(expected, string.Join(",", GrandMaster.RangerTeamSizes(n, wary)));

    [Fact]
    public void AStrungOutTeamMeetsInTheMiddleInsteadOfChasingItsLeader()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        s.Layout = Building.CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5)) { ShelterFirst = false };
        for (int i = 1; i <= 10; i++) gm.RegisterKnight(i, 0, estate: i <= 3 ? Estate.ManAtArms : Estate.Serf);
        for (int i = 11; i <= 13; i++) { gm.RegisterKnight(i, 0, estate: Estate.ManAtArms); s.Knights[i].Ranger = true; }
        V3 Where(long id, int t) => id == 13 && t > 0 ? new V3(200, 100, 0) : new V3(id, 100, 0);
        ThinkResult r = null!;
        for (int t = 0; t < 3; t++)
            r = gm.Think(new WorldSnapshot
            {
                TotalDays = 1 + t * 0.01, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t * 10,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = Where(id, t), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, JobFinishedOrFailed = t == 0 }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }
            }, new FlatTerrain());
        var team = Assert.Single(gm.RangerTeams);
        Assert.All(team, id => Assert.Contains(gm.CurrentOrders[id].Reason, new[] { "the team meets up", "waits for his team" }));
        Assert.All(team.Where(id => gm.CurrentOrders[id].Reason == "the team meets up"), id => Assert.InRange(gm.CurrentOrders[id].Target!.Value.X, 50, 100));
    }

    [Fact]
    public void FifteenRangersGoOutInFiveTeamsOfThreeAndKeepTogether()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        s.Layout = Building.CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5)) { ShelterFirst = false };
        for (int i = 1; i <= 10; i++) gm.RegisterKnight(i, 0, estate: i <= 3 ? Estate.ManAtArms : Estate.Serf);
        for (int i = 11; i <= 25; i++) { gm.RegisterKnight(i, 0, estate: Estate.ManAtArms); s.Knights[i].Ranger = true; }
        for (int t = 0; t < 3; t++)
            gm.Think(new WorldSnapshot
            {
                TotalDays = 1 + t * 0.01, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t * 10,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id * 2, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, JobFinishedOrFailed = t == 0 }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }
            }, new FlatTerrain());
        Assert.Equal(5, gm.RangerTeams.Count);
        Assert.All(gm.RangerTeams, t => Assert.Equal(3, t.Count));
        foreach (var team in gm.RangerTeams)
        {
            var lead = gm.CurrentOrders[team[0]];
            Assert.All(team.Skip(1), id => Assert.Equal(lead.Reason + " (with his team)", gm.CurrentOrders[id].Reason));
        }
    }
}

public class RangerSkirmishTests
{
    private static (GrandMaster gm, FactionState s) Team(int n)
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 4; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        for (int i = 20; i < 20 + n; i++) { gm.RegisterKnight(i, 0, estate: Estate.ManAtArms); s.Knights[i].Ranger = true; }
        s.GrandMasterId = 1;
        return (gm, s);
    }

    private const double RX = 150;
    private static Dictionary<long, Order> Run(GrandMaster gm, FactionState s, List<Sighting> foes, Func<long, float>? health = null)
    {
        var bow = new WeaponProfile(WeaponClass.Ranged, "game:bow-recurve", 4, 20f, 0, 1, false, 0);
        ThinkResult r = null!;
        for (int t = 0; t < 2; t++)
            r = gm.Think(new WorldSnapshot
            {
                TotalDays = 1 + t * 0.001, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = id >= 20 ? new V3(RX + (id - 20) * 3, 100, 0) : new V3(id, 100, 0),
                    Health = health?.Invoke(id) ?? 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, Weapon = id >= 20 ? bow : WeaponProfile.Unarmed }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = foes
            }, new FlatTerrain());
        return r.Orders; // a skirmish lives only in the think's orders (no battle: fights are not kept between thinks)
    }

    [Fact]
    public void ARaccoonIsShotByTheWholeTeamWhileTheyGiveGroundSpreadOut()
    {
        var (gm, s) = Team(3);
        var raccoon = new Sighting { EntityId = 901, Code = "game:raccoon-male", Pos = new V3(165, 100, 0), Health = 6, MaxHealth = 6, WeaponDamage = 2, GroupKey = "raccoon", Stance = Stance.Unclean, TargetingEntityId = 22 };
        var orders0 = Run(gm, s, new() { raccoon });
        var orders = Enumerable.Range(20, 3).Select(id => orders0[id]).ToList();
        Assert.All(orders, o => { Assert.Equal(CombatStance.Skirmish, o.Combat!.Stance); Assert.Equal(901, o.Combat.TargetId); Assert.Null(o.Combat.FallBackTo); });
        Assert.Equal(3, orders.Select(o => o.Combat!.SlotOffset.X).Distinct().Count()); // each gives ground to his own side
    }

    [Fact]
    public void AWolfPackIsNotSmallTheTeamFallsBackShootingTogether()
    {
        var (gm, s) = Team(3);
        var wolves = Enumerable.Range(0, 3).Select(i => new Sighting { EntityId = 910 + i, Code = "game:wolf-male", Pos = new V3(165 + i, 100, 2), Health = 12, MaxHealth = 12,
            WeaponDamage = 5, GroupKey = "wolf", Stance = Stance.Unclean, TargetingEntityId = i == 0 ? 22 : null }).ToList();
        var orders0 = Run(gm, s, wolves);
        foreach (var id in new long[] { 20, 21, 22 })
        {
            Assert.Equal(CombatStance.Skirmish, orders0[id].Combat!.Stance);
            Assert.NotNull(orders0[id].Combat!.FallBackTo); // falling back toward the camp, shooting
        }
    }

    [Fact]
    public void ABearIsTooMuchForTwoTheyScatterAndRun()
    {
        var (gm, s) = Team(2);
        var bear = new Sighting { EntityId = 902, Code = "game:bear-male-brown", Pos = new V3(165, 100, 0), Health = 60, MaxHealth = 60, WeaponDamage = 8, GroupKey = "bear", Stance = Stance.Unclean, TargetingEntityId = 21 };
        var orders0 = Run(gm, s, new() { bear });
        var a = orders0[20].Combat!; var b = orders0[21].Combat!;
        Assert.Equal(CombatStance.FallBack, a.Stance); Assert.Equal(CombatStance.FallBack, b.Stance);
        Assert.StartsWith("runs from the bear", orders0[20].Reason);
        Assert.Equal(902, a.TargetId); // the mod keeps out of its sight or puts water between them
        // Away from it, and not the same way.
        Assert.True(a.FallBackTo!.Value.X < 150 && b.FallBackTo!.Value.X < 160);
        Assert.True(a.FallBackTo.Value.HorizontalDistanceTo(b.FallBackTo.Value) > 20);
    }

    [Fact]
    public void TheBadlyHurtManRunsFromABigBeastButFightsOnAgainstASmallOne()
    {
        var (gm, s) = Team(3);
        var boar = new Sighting { EntityId = 903, Code = "game:wolf-male", Pos = new V3(165, 100, 0), Health = 30, MaxHealth = 30, WeaponDamage = 3, GroupKey = "wolf", Stance = Stance.Unclean };
        var orders0 = Run(gm, s, new() { boar }, id => id == 21 ? 6 : 15);
        Assert.Equal(CombatStance.FallBack, orders0[21].Combat!.Stance);
        Assert.StartsWith("hurt", orders0[21].Reason);
        Assert.Equal(CombatStance.Skirmish, orders0[20].Combat!.Stance);
        // A raccoon outruns him: running only gets him bitten in the back (bench0894). He fights on with the team.
        var (gm2, s2) = Team(3);
        var raccoon = new Sighting { EntityId = 901, Code = "game:raccoon-male", Pos = new V3(165, 100, 0), Health = 6, MaxHealth = 6, WeaponDamage = 2, GroupKey = "raccoon", Stance = Stance.Unclean, TargetingEntityId = 21 };
        var orders1 = Run(gm2, s2, new() { raccoon }, id => id == 21 ? 3 : 15);
        Assert.Equal(CombatStance.Skirmish, orders1[21].Combat!.Stance);
    }
}

public class GivenUpSpotTests
{
    [Fact]
    public void ARangersReReportBesideAGivenUpBedDoesNotReviveIt()
    {
        // bench08150: Rangers re-reported blocks of one unreachable bed, each a fresh spot, so none was ever given up.
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        s.Resources.Add(new ResourceMemory { Kind = "reeds", Pos = new BlockPos3(30, 100, 0), SeenDays = 0.5, Failures = 3, Note = GrandMaster.NoWayNote });
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid" }, null, new Rng(5));
        var snap = new WorldSnapshot { TotalDays = 1, HourOfDay = 10, Stockpile = new() };
        snap.NewResources.Add(new ResourceSighting("reeds", new BlockPos3(34, 100, 3), 1, null));
        snap.NewResources.Add(new ResourceSighting("reeds", new BlockPos3(60, 100, 0), 1, null));
        gm.Think(snap, new FlatTerrain());
        Assert.DoesNotContain(s.Resources, r => r.Kind == "reeds" && r.Pos.X == 34);
        Assert.Contains(s.Resources, r => r.Kind == "reeds" && r.Pos.X == 60 && r.Failures == 0);
    }
}

public class GuessedSpotTests
{
    [Fact]
    public void WithNoBedKnownReedsAreLookedForAboutHomeNotAtOpenWater()
    {
        // bench08150-08154: every failed "reed spot" was a guess (open water, rock, air), never a Ranger's find.
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid" }, null, new Rng(5));
        var snap = new WorldSnapshot { TotalDays = 1, HourOfDay = 10, Stockpile = new() };
        snap.WaterSeen.Add(new V3(40, 95, 0));
        gm.Think(snap, new FlatTerrain());
        Assert.Equal(new V3(0.5, 100, 0.5), gm.GatherTargetForTest("reeds"));
        s.Resources.Add(new ResourceMemory { Kind = "reeds", Pos = new BlockPos3(60, 98, 0), SeenDays = 1 });
        Assert.Equal(new V3(60.5, 98, 0.5), gm.GatherTargetForTest("reeds"));
    }
}

public class ChestMoveTests
{
    private static (GrandMaster gm, FactionState s) Camp(int reedX)
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1, HomeSinceDays = 0 };
        s.Resources.Add(new ResourceMemory { Kind = "reeds", Pos = new BlockPos3(reedX, 98, 0), SeenDays = 0.2 });
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid" }, null, new Rng(5));
        for (int k = 1; k <= 4; k++) gm.RegisterKnight(k, 0, estate: Estate.ManAtArms);
        return (gm, s);
    }

    private static WorldSnapshot Snap(FactionState s, double days) => new()
    {
        TotalDays = days, DayOfYear = 20, HourOfDay = 10, RealSeconds = 500,
        Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8 }).ToList(),
        Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }
    };

    [Fact]
    public void ACampWithNoReedsOrClayInReachMovesToAKnownBed()
    {
        // bench08148-08153: no reachable reeds or clay at the site, so no chest, ever.
        var (gm, s) = Camp(220);
        gm.Think(Snap(s, 0.7), new FlatTerrain());
        Assert.Contains(s.AbandonedSites, a => a.X == 0 && a.Z == 0);
        Assert.Equal(new BlockPos3(220, 98, 0), s.Shelter);
        Assert.Equal(1, s.ChestMoves);
    }

    [Fact]
    public void ACampWithABedInReachOrTooYoungStays()
    {
        var (gm, s) = Camp(40);
        gm.Think(Snap(s, 0.7), new FlatTerrain());
        Assert.Equal(new BlockPos3(0, 100, 0), s.Home);
        var (gm2, s2) = Camp(220);
        gm2.Think(Snap(s2, 0.3), new FlatTerrain());
        Assert.Equal(new BlockPos3(0, 100, 0), s2.Home);
    }
}

public class KitChestTests
{
    private sealed class ChestMaterials : IMaterialCatalog
    {
        public (string MatchKey, int Quantity)? ItemFor(Material m) => m == Material.Chest ? ("game:stationarybasket-*", 1) : null;
        public IReadOnlyList<(string MatchKey, int Quantity)> OptionsFor(Material m) => m == Material.Chest
            ? new List<(string, int)> { ("game:stationarybasket-*", 1), ("game:storagevessel-*", 1) } : new();
    }

    [Fact]
    public void AChestInHandIsTheChestWhateverWasBeingWorkedToward()
    {
        // testkit08158: the kit's reed basket sat in a pack while the camp waited on the vessel it had settled on.
        var book = new FakeRecipeBook();
        book.Recipes.Add(new("grid-reedchest", "game:stationarybasket-east", 1, "grid", new() { new("game:stick", 24) }));
        book.Recipes.Add(new("grid-vessel", "game:storagevessel-east", 1, "grid", new() { new("game:flint", 8) }));
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), book, new[] { "grid", "knap" }, new ChestMaterials(), new Rng(5));
        var chest = new Placement(new BlockPos3(0, 100, 0), Material.Chest, -1);
        gm.SetDayForTest(1.0);
        gm.FruitlessForTest("sticks", 5);
        Assert.Equal("game:storagevessel-*", gm.ItemForTest(chest, new WorldSnapshot { TotalDays = 1, Stockpile = new() })?.MatchKey);
        var withBasket = new WorldSnapshot { TotalDays = 1, Stockpile = new() { ["game:stationarybasket-east"] = 1 } };
        Assert.Equal("game:stationarybasket-*", gm.ItemForTest(chest, withBasket)?.MatchKey);
    }
}

public class PackTests
{
    private static Sighting Wolf(long id, double x, double z, long? on = null, float hp = 15) => new()
    {
        EntityId = id, Code = "game:wolf-eurasian-adult-male", Pos = new V3(x, 100, z), Health = hp, MaxHealth = 15,
        WeaponClass = WeaponClass.Melee, WeaponDamage = 8, GroupKey = "wolf", TargetingEntityId = on, Stance = Stance.Unclean
    };

    [Fact]
    public void AManAloneAmongWolvesFightsHisWayToHisBrothers()
    {
        // bench08154: Squire Aldric, spear and shield, killed by wolves alone 20 blocks from the others.
        var bc = new BattleCommander(new Rng(3));
        var snap = new WorldSnapshot
        {
            Knights = { Make.Knight(1, 0, 0), Make.Knight(2, 20, 0), Make.Knight(3, 21, 0) },
            Sightings = { Wolf(100, -1.5, 0, on: 1), Wolf(101, 0, -2, on: 1) }
        };
        var orders = bc.Tick(snap, new Dictionary<long, KnightProfile>(), new HolyOrder.Core.Learning.Doctrine(), null, false, null, _ => { });
        var o = orders[1].Combat!;
        Assert.Equal(CombatStance.Engage, o.Stance);
        Assert.NotNull(o.FallBackTo);
        Assert.True(o.FallBackTo!.Value.X > 15);
    }

    [Fact]
    public void AWoundedArmedManWithABearOnHimAndNobodyNearTurnsAndFights()
    {
        // bench08166: a spearman ("gets behind the spears", the spears 20+ away) killed from behind by a bear.
        var bc = new BattleCommander(new Rng(3));
        var k1 = Make.Knight(1, 0, 0, hp: 4);
        var bear = new Sighting { EntityId = 100, Code = "game:bear-brown-adult-male", Pos = new V3(-1.5, 100, 0), Health = 60, MaxHealth = 60,
            WeaponClass = WeaponClass.Melee, WeaponDamage = 10, GroupKey = "bear", TargetingEntityId = 1, Stance = Stance.Unclean };
        var snap = new WorldSnapshot { Knights = { k1, Make.Knight(2, 20, 0), Make.Knight(3, 21, 0) }, Sightings = { bear } };
        var orders = bc.Tick(snap, new Dictionary<long, KnightProfile>(), new HolyOrder.Core.Learning.Doctrine(), null, false, null, _ => { });
        Assert.Equal(CombatStance.Engage, orders[1].Combat!.Stance);
        Assert.Equal(100, orders[1].Combat!.TargetId);
    }

    [Fact]
    public void AWolfRunningHurtIsLetGo()
    {
        var bc = new BattleCommander(new Rng(3));
        var snap = new WorldSnapshot
        {
            Knights = { Make.Knight(1, 0, 0), Make.Knight(2, 1.5, 0) },
            Sightings = { Wolf(100, -6, 0, hp: 3), Wolf(101, 8, 0, on: 2) }
        };
        var orders = bc.Tick(snap, new Dictionary<long, KnightProfile>(), new HolyOrder.Core.Learning.Doctrine(), null, false, null, _ => { });
        Assert.DoesNotContain(orders.Values, x => x.Combat!.TargetId == 100);
    }
}

public class HearthTests
{
    private sealed class Book : IRecipeBook
    {
        public readonly List<RecipeOption> Recipes = new()
        {
            new("grid-firewood", "game:firewood", 4, "grid", new() { new("game:log-*", 1), new("game:axe-*", 1, IsTool: true) }),
        };
        public IEnumerable<RecipeOption> WaysToMake(string matchKey) => Recipes.Where(r => Glob.Match(matchKey, r.OutputKey));
        public string? GatherKindFor(string matchKey) => matchKey switch { "game:log-*" => "wood", "game:drygrass" => "fiber", _ => null };
        public bool Matches(string matchKey, string itemKey) => Glob.Match(matchKey, itemKey);
        public string? StationItem(string station) => station == "firepit" ? "game:firewood" : null;
    }
    private sealed class Mats : IMaterialCatalog
    {
        public (string MatchKey, int Quantity)? ItemFor(Material m) => m == Material.Chest ? ("game:stationarybasket-*", 1) : m == Material.WoodWall ? ("game:log-*", 1) : null;
        public (string MatchKey, int Quantity)? ItemForPlacement(Placement p) => p.Material == Material.Station && p.StationKind == "firepit" ? ("game:firewood", 4) : ItemFor(p.Material);
        public IReadOnlyList<(string MatchKey, int Quantity)> ExtrasForPlacement(Placement p) => p.Material == Material.Station && p.StationKind == "firepit" ? new[] { ("game:drygrass", 1) } : System.Array.Empty<(string, int)>();
    }

    [Fact]
    public void WithLogsAndAnAxeInStoreTheHearthFirewoodIsCrafted()
    {
        // testkit08161: "firewood 0/4; plan: grid firewood x1 (axe 9/1 log 2/1)" all run, and no hearth job on the board.
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new Book(), new[] { "grid" }, new Mats(), new Rng(5));
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        gm.Think(new WorldSnapshot
        {
            TotalDays = 1, DayOfYear = 20, HourOfDay = 10, RealSeconds = 900, HomeChestExists = true,
            Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, JobFinishedOrFailed = true }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000, ["game:log-placed-oak-ud"] = 20, ["game:axe-flint"] = 2, ["game:drygrass"] = 3 },
            ChestStock = new() { ["game:log-placed-oak-ud"] = 20, ["game:axe-flint"] = 2, ["game:drygrass"] = 3 }
        }, new FlatTerrain());
        Assert.Contains("firewood", gm.KitchenStatus);
        Assert.Contains(gm.LastJobs, j => j.Label.StartsWith("Hearth"));
    }
}

public class FarFoodTests
{
    [Fact]
    public void AKnownFoodPatchFarFromHomeIsNotWhereGatherersAreSent()
    {
        // testkit08166: food/roots gathers sent up to 168 out, past the 96 cap on guesses, to old far finds.
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid" }, null, new Rng(5));
        var snap = new WorldSnapshot { TotalDays = 1, HourOfDay = 10, Stockpile = new() };
        gm.Think(snap, new FlatTerrain());
        s.Resources.Add(new ResourceMemory { Kind = "food", Pos = new BlockPos3(168, 100, 0), SeenDays = 1 });
        var t = gm.GatherTargetForTest("food");
        Assert.NotNull(t);
        Assert.True(t!.Value.HorizontalDistanceTo(new V3(0, 100, 0)) <= 100);
        s.Resources.Add(new ResourceMemory { Kind = "food", Pos = new BlockPos3(70, 100, 0), SeenDays = 1 });
        Assert.Equal(new V3(70.5, 100, 0.5), gm.GatherTargetForTest("food"));
    }
}

public class LairWorkTests
{
    [Fact]
    public void GatherersAreNotSentAtAKnownLair()
    {
        // testkit08171: a squire sent to look for fibre 30 from the red dragon's lair was burned.
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        s.Lairs.Add(new V3(60, 100, 0));
        s.Resources.Add(new ResourceMemory { Kind = "food", Pos = new BlockPos3(55, 100, 0), SeenDays = 1 });
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid" }, null, new Rng(5));
        var o = gm.AssignForTest(1, new Order { Kind = OrderKind.Scout, Target = new V3(60, 100, 30), Reason = "look for fiber" });
        Assert.NotNull(o);
        Assert.True(o!.Target!.Value.HorizontalDistanceTo(new V3(60, 100, 0)) >= 80, $"{o} at {o.Target}");
        var far = gm.AssignForTest(2, new Order { Kind = OrderKind.Gather, ResourceKind = "food", Target = new V3(-50, 100, 0), Reason = "food" });
        Assert.Equal(new V3(-50, 100, 0), far!.Target);
    }
}

public class HarmlessCreatureTests
{
    [Fact]
    public void ADoveIsNoFoeUnlessItBites()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 4; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        s.GrandMasterId = 1;
        Sighting Dove(long? t) => new() { EntityId = 500, Code = "game:dove-wild", Pos = new V3(3, 100, 0), Health = 3, MaxHealth = 3, TargetingEntityId = t };
        Sighting Wolf() => new() { EntityId = 501, Code = "game:wolf-male", Pos = new V3(30, 100, 0), Health = 15, MaxHealth = 15 };
        WorldSnapshot Snap(params Sighting[] seen) => new()
        {
            TotalDays = 1, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100,
            Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8 }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = seen.ToList()
        };
        var quiet = Snap(Dove(null), Wolf());
        gm.Think(quiet, new FlatTerrain());
        Assert.Equal(Stance.Tolerated, quiet.Sightings[0].Stance);
        Assert.Equal(Stance.Unclean, quiet.Sightings[1].Stance);
        var biting = Snap(Dove(2));
        gm.Think(biting, new FlatTerrain());
        Assert.Equal(Stance.Unclean, biting.Sightings[0].Stance);
    }
}

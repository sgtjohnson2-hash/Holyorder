using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Economy;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

/// <summary>Research 12-09: winter prep (wiki Guide:Prepare for Winter) and temporal storms (wiki Temporal storm).</summary>
public class SeasonsTests
{
    private static (GrandMaster gm, FactionState s) Order()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 3;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(9));
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0, estate: i <= 2 ? Estate.Noble : Estate.ManAtArms);
        s.Knights[8].Ranger = true;
        return (gm, s);
    }

    private static ThinkResult Tick(GrandMaster gm, double day, Func<long, V3> at, int? season = null, double? storm = null, bool active = false, int food = 1_000_000) => gm.Think(new WorldSnapshot
    {
        TotalDays = day, DayOfYear = 40, HourOfDay = 10, HomeChestExists = true, Season = season, StormInDays = storm, StormActive = active,
        Knights = Enumerable.Range(1, 8).Select(i => new KnightState { EntityId = i, Pos = at(i), Health = 15, MaxHealth = 15, Satiety = 1,
            FreeSlots = 8, JobFinishedOrFailed = true, Weapon = WeaponProfile.Unarmed }).ToList(),
        Stockpile = { [EquipmentPolicy.FoodKey] = food }
    }, new FlatTerrain());

    [Fact]
    public void TheLarderIsFilledForWinterFromAutumn()
    {
        var (gm, _) = Order();
        // Ten days' food for eight: plenty in summer, short in autumn (two seasons of 27 days still to come).
        int tenDays = (int)(new EquipmentPolicy().SatietyPerKnightPerDay * 8 * 10);
        Tick(gm, 1, i => new V3(i, 100, 0), season: 1, food: tenDays);
        Assert.DoesNotContain(gm.LastJobs, j => j.Label.Contains("larder") || j.Label.StartsWith("Hunt"));
        Tick(gm, 1.01, i => new V3(i, 100, 0), season: 2, food: tenDays);
        Assert.Contains(gm.LastJobs, j => j.Label.Contains("larder") || j.Label.StartsWith("Hunt") || j.Label.StartsWith("Forage"));
    }

    [Fact]
    public void OnTheStormWarningAllComeInAndFarRangersWaitItOut()
    {
        var (gm, s) = Order();
        V3 At(long i) => i == 8 ? new V3(300, 100, 0) : i == 7 ? new V3(90, 100, 0) : new V3(i, 100, 0);
        var r = Tick(gm, 1, At, storm: 0.3);
        Assert.Equal("in from the storm", r.Orders[7].Reason);
        Assert.Equal(OrderKind.MoveTo, r.Orders[7].Kind);
        Assert.Equal("waits out the storm", r.Orders[8].Reason);
        // No work far out while it lasts.
        var far = gm.LastJobs.Where(j => j.Label.StartsWith("Scout") || j.Label.StartsWith("Rangers") || j.Label.StartsWith("Patrol")).ToList();
        Assert.Empty(far);
        Assert.Contains(s.Doctrine.Chronicle, c => c.Contains("storm"));
        // Long before a storm, nothing of this.
        var (gm2, _) = Order();
        var r2 = Tick(gm2, 1, At, storm: 5);
        Assert.DoesNotContain(r2.Orders.Values, o => o.Reason.Contains("storm"));
    }
}

public class PreservingTests
{
    [Fact]
    public void InAutumnRawMeatIsSaltedWhenThereIsSalt()
    {
        var book = new FakeRecipeBook();
        book.Recipes.Add(new RecipeOption("barrel:curedmeat", "game:redmeat-cured", 1, "grid", new() { new("game:salt", 2), new("game:redmeat-raw", 1) }) { MaxBatch = 32 });
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 3;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), book, new[] { "grid", "knap" }, new FakeMaterials(), new Rng(9));
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        ThinkResult T(double day, int? season, int salt) => gm.Think(new WorldSnapshot
        {
            TotalDays = day, DayOfYear = 40, HourOfDay = 10, HomeChestExists = true, Season = season,
            Knights = Enumerable.Range(1, 8).Select(i => new KnightState { EntityId = i, Pos = new V3(i, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1,
                FreeSlots = 8, JobFinishedOrFailed = true, Weapon = WeaponProfile.Unarmed }).ToList(),
            Stockpile = { [EquipmentPolicy.FoodKey] = 10_000, ["game:redmeat-raw"] = 12, ["game:salt"] = salt }
        }, new FlatTerrain());
        T(1, season: 1, salt: 30);
        Assert.DoesNotContain(gm.LastJobs, j => j.Label.StartsWith("Salt the meat")); // summer, little food in store: eat it
        T(1.01, season: 2, salt: 0);
        Assert.DoesNotContain(gm.LastJobs, j => j.Label.StartsWith("Salt the meat")); // no salt
        T(1.02, season: 2, salt: 30);
        Assert.Contains(gm.LastJobs, j => j.Label.StartsWith("Salt the meat"));
    }
}

public class SaltTests
{
    [Fact]
    public void HaliteIsFetchedAndGroundOnlyWhenItIsKnown()
    {
        var book = new FakeRecipeBook();
        book.Recipes.Add(new RecipeOption("quern:halite", "game:salt", 2, "grid", new() { new("game:stone-halite", 1) }) { MaxBatch = 16 });
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 3;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), book, new[] { "grid", "knap" }, new FakeMaterials(), new Rng(9));
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        void T(double day, int halite) => gm.Think(new WorldSnapshot
        {
            TotalDays = day, DayOfYear = 40, HourOfDay = 10, HomeChestExists = true, Season = 2,
            Knights = Enumerable.Range(1, 8).Select(i => new KnightState { EntityId = i, Pos = new V3(i, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1,
                FreeSlots = 8, JobFinishedOrFailed = true, Weapon = WeaponProfile.Unarmed }).ToList(),
            Stockpile = { [EquipmentPolicy.FoodKey] = 10_000, ["game:redmeat-raw"] = 12, ["game:stone-halite"] = halite }
        }, new FlatTerrain());
        T(1, halite: 0);
        Assert.DoesNotContain(gm.LastJobs, j => j.Label.StartsWith("Salt for the barrel")); // nobody knows where salt is
        T(1.01, halite: 16); // in hand (the test book has no gathering for it)
        Assert.Contains(gm.LastJobs, j => j.Label.StartsWith("Salt for the barrel"));
    }
}

public class MealTests
{
    private static (GrandMaster gm, Func<double, Dictionary<string, int>, ThinkResult> think) Setup()
    {
        var book = new FakeRecipeBook();
        book.Recipes.Add(new RecipeOption("meal:porridge:game:grain-spelt", "meal:porridge", 1, "meal",
            new() { new("game:grain-spelt", 2), new("game:claypot-*-fired", 1, IsTool: true), new("game:firewood", 1) })
            { Station = StationKind.Firepit, MaxBatch = 6 });
        book.Recipes.Add(new RecipeOption("roast:game:redmeat-raw", "game:redmeat-cooked", 1, "roast",
            new() { new("game:redmeat-raw", 1), new("game:firewood", 2) }) { Station = StationKind.Firepit, MaxBatch = 6 });
        book.Recipes.Add(new RecipeOption("grid:pot", "game:claypot-blue-fired", 1, "grid", new() { new("game:clay-blue", 20) }));
        book.Recipes.Add(new RecipeOption("grid:crock", "game:crock-blue-fired", 1, "grid", new() { new("game:clay-blue", 10) }));
        book.Recipes.Add(new RecipeOption("grid:bowl", "game:bowl-blue-fired", 1, "grid", new() { new("game:clay-blue", 2) }));
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 3;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), book, new[] { "grid", "knap", "meal", "roast" }, new FakeMaterials(), new Rng(9));
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        ThinkResult T(double day, Dictionary<string, int> stock)
        {
            var snap = new WorldSnapshot
            {
                TotalDays = day, DayOfYear = 40, HourOfDay = 10, HomeChestExists = true, Season = 1,
                StationsBuilt = { StationKind.Firepit },
                Knights = Enumerable.Range(1, 8).Select(i => new KnightState { EntityId = i, Pos = new V3(i, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1,
                    FreeSlots = 8, JobFinishedOrFailed = true, Weapon = WeaponProfile.Unarmed }).ToList(),
            };
            snap.Stockpile[EquipmentPolicy.FoodKey] = 10_000;
            foreach (var (k, v) in stock) snap.Stockpile[k] = v;
            return gm.Think(snap, new FlatTerrain());
        }
        return (gm, T);
    }

    [Fact]
    public void WithAPotTheHearthCooksAMealBeforeRoasting()
    {
        var (gm, T) = Setup();
        T(1, new() { ["game:grain-spelt"] = 12, ["game:redmeat-raw"] = 6, ["game:claypot-blue-fired"] = 1, ["game:firewood"] = 20 });
        Assert.Contains(gm.LastJobs, j => j.Label.StartsWith("Cook a meal"));
        Assert.DoesNotContain(gm.LastJobs, j => j.Label.StartsWith("Cook:")); // one dish at a time
    }

    [Fact]
    public void WithoutAPotOneIsMadeAndTheMeatIsRoasted()
    {
        var (gm, T) = Setup();
        T(1, new() { ["game:grain-spelt"] = 12, ["game:redmeat-raw"] = 6, ["game:clay-blue"] = 40, ["game:firewood"] = 20 });
        Assert.DoesNotContain(gm.LastJobs, j => j.Label.StartsWith("Cook a meal"));
        Assert.Contains(gm.LastJobs, j => j.Label.StartsWith("A cooking pot"));
        Assert.Contains(gm.LastJobs, j => j.Label.StartsWith("Cook:"));
    }

    [Fact]
    public void WithAPotCrocksAndBowlsAreMadeMoreCrocksForWinter()
    {
        var (gm, T) = Setup();
        T(1, new() { ["game:claypot-blue-fired"] = 1, ["game:clay-blue"] = 80, ["game:crock-blue-fired"] = 4, ["game:bowl-blue-fired"] = 6 });
        Assert.DoesNotContain(gm.LastJobs, j => j.Label.StartsWith("Crocks for the larder")); // summer: 4 is enough
        Assert.DoesNotContain(gm.LastJobs, j => j.Label.StartsWith("Bowls for the table"));
        T(1.01, new() { ["game:claypot-blue-fired"] = 1, ["game:clay-blue"] = 80, ["game:bowl-blue-fired"] = 1 });
        Assert.Contains(gm.LastJobs, j => j.Label.StartsWith("Crocks for the larder"));
        Assert.Contains(gm.LastJobs, j => j.Label.StartsWith("Bowls for the table"));
    }

    [Fact]
    public void TooLittleForTwoServingsIsNotCookedWhileThereIsFood()
    {
        var (gm, T) = Setup();
        T(1, new() { [EquipmentPolicy.FoodKey] = 200_000, ["game:grain-spelt"] = 3, ["game:claypot-blue-fired"] = 1, ["game:firewood"] = 20 });
        Assert.DoesNotContain(gm.LastJobs, j => j.Label.StartsWith("Cook a meal"));
    }
}

public class BreadTests
{
    [Fact]
    public void WithAnOvenGrainIsGroundKneadedAndBaked()
    {
        var book = new FakeRecipeBook();
        book.Recipes.Add(new RecipeOption("oven:game:dough-spelt", "game:bread-spelt-perfect", 1, "oven",
            new() { new("game:dough-spelt", 1), new("game:firewood", 2), new("game:firestarter", 1, IsTool: true) }) { Station = StationKind.Oven, MaxBatch = 4 });
        // The bowl holds the water and is given back (a tool to the planner, 0.8.157).
        book.Recipes.Add(new RecipeOption("grid:dough", "game:dough-spelt", 1, "grid", new() { new("game:flour-spelt", 1), new("game:bowl-*-fired", 1, IsTool: true) }));
        book.Recipes.Add(new RecipeOption("quern:flour", "game:flour-spelt", 1, "quern", new() { new("game:grain-spelt", 1) }) { Station = StationKind.Quern });
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 3;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), book, new[] { "grid", "quern", "oven" }, new FakeMaterials(), new Rng(9));
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        var snap = new WorldSnapshot
        {
            TotalDays = 1, DayOfYear = 40, HourOfDay = 10, HomeChestExists = true, Season = 1,
            StationsBuilt = { StationKind.Firepit, StationKind.Oven, StationKind.Quern },
            Knights = Enumerable.Range(1, 8).Select(i => new KnightState { EntityId = i, Pos = new V3(i, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1,
                FreeSlots = 8, JobFinishedOrFailed = true, Weapon = WeaponProfile.Unarmed }).ToList(),
        };
        snap.Stockpile[EquipmentPolicy.FoodKey] = 10_000;
        snap.Stockpile["game:grain-spelt"] = 12; snap.Stockpile["game:bowl-blue-fired"] = 1; snap.Stockpile["game:firewood"] = 20; snap.Stockpile["game:firestarter"] = 1;
        gm.Think(snap, new FlatTerrain());
        Assert.Contains(gm.LastJobs, j => j.Label.StartsWith("Bake bread"));
    }
}

using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Learning;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

/// <summary>Bill's opening: shelter in a cave or ruin first, then the site beside it; the camp's makings pooled by hand.</summary>
public class ShelterTests
{
    private static GrandMaster NewGm() =>
        new(new FactionState(), new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(7));

    private static List<KnightState> Band(int n, Func<int, V3>? at = null) => Enumerable.Range(1, n).Select(i =>
        new KnightState { EntityId = i, Pos = at?.Invoke(i) ?? new V3(i % 5, 100, i / 5), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, JobFinishedOrFailed = true, Weapon = WeaponProfile.Unarmed }).ToList();

    private static GrandMaster Arrived(int n = 30)
    {
        var gm = NewGm();
        for (int i = 1; i <= n; i++) gm.RegisterKnight(i, 0, estate: i <= 3 ? Estate.Noble : i <= 10 ? Estate.ManAtArms : Estate.Serf);
        gm.State.Knights[10].Ranger = true;
        return gm;
    }

    [Fact]
    public void NoBannerIsPlantedUntilShelterIsFoundTheBandSearchesAndForages()
    {
        var gm = Arrived();
        var r = gm.Think(new WorldSnapshot { HourOfDay = 9, TotalDays = 0.1, Knights = Band(30), SiteCandidates = { new SiteSurvey { Center = new BlockPos3(0, 100, 0), Flatness = 1 } } }, new FlatTerrain());
        Assert.Null(gm.State.Home);
        Assert.StartsWith("Looking for shelter", r.Focus);
        Assert.Contains(gm.LastJobs, j => j.Label.StartsWith("Look for shelter")); // /holyorder jobs shows the search
        Assert.Contains(gm.CurrentOrders.Values, o => o.Reason == "look for a cave or a ruin");
        Assert.Contains(gm.CurrentOrders.Values, o => o.Reason == "forage while we search");
        Assert.True(gm.WantsShelter);
    }

    [Fact]
    public void ACaveSeenNearTheBandBecomesTheShelterAndTheSiteIsChosenBesideIt()
    {
        var gm = Arrived();
        var cave = new BlockPos3(40, 95, 30);
        gm.Think(new WorldSnapshot { HourOfDay = 9, TotalDays = 0.1, Knights = Band(30), NewResources = { new ResourceSighting("cave", cave, 0.1, 2) } }, new FlatTerrain());
        Assert.Equal(cave, gm.State.Shelter);
        Assert.Contains(gm.State.Doctrine.Chronicle, c => c.Contains("A cave"));
        // The site survey comes back: one far, one by the cave.
        var r = gm.Think(new WorldSnapshot { HourOfDay = 9, TotalDays = 0.11, Knights = Band(30), SiteCandidates =
            { new SiteSurvey { Center = new BlockPos3(-90, 100, 0), Flatness = 1 }, new SiteSurvey { Center = new BlockPos3(50, 100, 40), Flatness = 0.7 } } }, new FlatTerrain());
        Assert.Equal(new BlockPos3(50, 100, 40), gm.State.Home);
        // That night the men without a bed sleep in the cave.
        gm.Think(new WorldSnapshot { HourOfDay = 23, TotalDays = 0.95, Knights = Band(30) }, new FlatTerrain());
        Assert.Contains(gm.CurrentOrders.Values, o => o.Kind == OrderKind.Rest && o.Target is V3 t && t.HorizontalDistanceTo(cave.Center) < 3);
    }

    [Fact]
    public void ARangersFindIsKnownOnlyWhenHeComesBackToTheBand()
    {
        var gm = Arrived();
        var cave = new BlockPos3(150, 95, 0);
        gm.Think(new WorldSnapshot { HourOfDay = 9, TotalDays = 0.1, Knights = Band(30, i => i == 10 ? new V3(145, 100, 0) : new V3(i % 5, 100, i / 5)), NewResources = { new ResourceSighting("cave", cave, 0.1, 10) } }, new FlatTerrain());
        Assert.Null(gm.State.Shelter);
        gm.Think(new WorldSnapshot { HourOfDay = 9, TotalDays = 0.15, Knights = Band(30, i => i == 10 ? new V3(3, 100, 3) : new V3(i % 5, 100, i / 5)) }, new FlatTerrain());
        Assert.Equal(cave, gm.State.Shelter);
    }

    [Fact]
    public void WithNoShelterInHalfADayTheyCampInTheOpen()
    {
        var gm = Arrived();
        gm.Think(new WorldSnapshot { HourOfDay = 9, TotalDays = 0.1, Knights = Band(30) }, new FlatTerrain());
        gm.Think(new WorldSnapshot { HourOfDay = 18, TotalDays = 0.7, Knights = Band(30) }, new FlatTerrain());
        Assert.Equal("open", gm.State.ShelterKind);
    }

    [Fact]
    public void BeforeAChestTheCraftIsOfferedWhenTheMenAtTheCampCarryTheMakingsBetweenThem()
    {
        var gm = NewGm();
        gm.ShelterFirst = false;
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        gm.Think(new WorldSnapshot { HourOfDay = 9, Knights = Band(6), SiteCandidates = { new SiteSurvey { Center = new BlockPos3(0, 100, 0), Flatness = 1 } } }, new FlatTerrain());
        // A knife blade in one pack, a stick in another, both men by the camp; nobody has both.
        var band = Band(6, i => new V3(i % 2, 100, 1));
        band[0].Carried["game:knifeblade-flint"] = 1;
        band[1].Carried["game:stick"] = 1;
        gm.Think(new WorldSnapshot { HourOfDay = 9, TotalDays = 0.2, Knights = band }, new FlatTerrain());
        Assert.Contains(gm.LastJobs, j => j.Label.Contains("craft") && j.Label.Contains("Knife") || j.Label.Contains("Weapon"));
    }

    [Fact]
    public void ALoneCrawlerDoesNotDrawTheWholeOrder()
    {
        var bc = new BattleCommander(new Rng(1));
        var men = Enumerable.Range(1, 40).Select(i => new KnightState { EntityId = i, Pos = new V3(i % 8, 100, i / 8), Health = 15, MaxHealth = 15,
            Weapon = new WeaponProfile(WeaponClass.Melee, "game:spear-generic-flint", 4, 2.5f, 0, 1, false, 0) }).ToList();
        var crawler = new Sighting { EntityId = 900, Code = "murmur:crawler", Pos = new V3(10, 100, 10), Health = 8, MaxHealth = 8, WeaponClass = WeaponClass.Melee, WeaponDamage = 2, GroupKey = "crawler", Stance = Stance.Unclean };
        var snap = new WorldSnapshot { HourOfDay = 9, RealSeconds = 1, Knights = men, Sightings = { crawler } };
        var orders = bc.Tick(snap, men.ToDictionary(k => k.EntityId, k => new KnightProfile { EntityId = k.EntityId }), new Doctrine(), new V3(0, 100, 0), false, null, _ => { });
        Assert.True(orders.Count is >= 3 and <= 12, string.Join("; ", orders.Values.GroupBy(o => o.Reason).Select(g => $"{g.Count()} {g.Key}")));
    }
}

public class FoundingHorseTests
{
    [Fact]
    public void TheFoundersHorsesAreTackedAndRiddenWithoutWaitingForAPaddock()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), CompletedStage = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(3));
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: i <= 2 ? Estate.Noble : Estate.ManAtArms);
        gm.AdoptAnimal(500, "feverstonehorses:horse-tamed-male-shire", 0);
        var horse = new AnimalSighting { EntityId = 500, Code = "feverstonehorses:horse-tamed-male-shire", Pos = new V3(5, 100, 5), CanLead = true, Rideable = true, Health = 20 };
        var knights = Enumerable.Range(1, 6).Select(i => new KnightState { EntityId = i, Pos = new V3(i, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, JobFinishedOrFailed = true, Weapon = WeaponProfile.Unarmed }).ToList();
        var stock = new Dictionary<string, int> { ["feverstonehorses:saddle-shire"] = 1, [EquipmentPolicy.FoodKey] = 100000 };
        gm.Think(new WorldSnapshot { HourOfDay = 9, TotalDays = 0.5, Knights = knights, Animals = { horse }, Stockpile = new(stock), ChestStock = new(stock), HomeChestExists = true }, new FlatTerrain());
        Assert.Contains(gm.LastJobs, j => j.Label == "Tack up a mount");
        // Saddled, bridled and broken: a lord is given it, and he rides.
        var ready = new AnimalSighting { EntityId = 500, Code = horse.Code, Pos = horse.Pos, CanLead = true, Rideable = true, HasSaddle = true, HasBridle = true, Health = 20 };
        gm.Think(new WorldSnapshot { HourOfDay = 9, TotalDays = 0.6, Knights = knights, Animals = { ready }, HomeChestExists = true }, new FlatTerrain());
        Assert.NotNull(gm.State.Herd[500].RiderId);
        Assert.True(gm.State.Knights[gm.State.Herd[500].RiderId!.Value].Estate == Estate.Noble);
    }
}

public class MountStanceTests
{
    [Fact]
    public void HorsesAreLeftAloneButOrkWarMountsAreEnemies()
    {
        var r = new Relations();
        Assert.Equal(Stance.Tolerated, r.Classify("feverstonehorses:horse-wild-male-shire", null, false));
        Assert.Equal(Stance.Tolerated, r.Classify("feverstonehorses:foal-wild-quarter", null, false));
        Assert.Equal(Stance.Unclean, r.Classify("warbeasts:warg-tamed-male", null, false));
        Assert.Equal(Stance.Unclean, r.Classify("warbeasts:warboar-wild-female", null, false));
    }
}

public class BuriedHeartTests
{
    [Fact]
    public void WithRotEverywhereAndNoHeartInSightTheyDigWhereTheRotIsThickest()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), CompletedStage = 2 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(3)) { ShelterFirst = false };
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        var knights = Enumerable.Range(1, 6).Select(i => new KnightState { EntityId = i, Pos = new V3(60 + i, 100, 60), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, JobFinishedOrFailed = true, HasShovel = true, Weapon = WeaponProfile.Unarmed }).ToList();
        var rot = Enumerable.Range(0, 6).Select(i => new BlightSighting { Pos = new BlockPos3(80 + (i % 3) * 8, 100, 80 + (i / 3) * 8), Size = 6 }).ToList();
        gm.Think(new WorldSnapshot { HourOfDay = 10, TotalDays = 2, Knights = knights, Blight = rot, HomeChestExists = true, Stockpile = { [EquipmentPolicy.FoodKey] = 100000 } }, new FlatTerrain());
        Assert.NotNull(s.HeartDig);
        Assert.Contains(gm.LastJobs, j => j.Label.StartsWith("Dig for the Murmur's heart"));
        var bottom = s.HeartDig!.Placements.Min(p => p.Pos.Y);
        Assert.True(bottom <= 95, "the trench goes five deep");
    }
}

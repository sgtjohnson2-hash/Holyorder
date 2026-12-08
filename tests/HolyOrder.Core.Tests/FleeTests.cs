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

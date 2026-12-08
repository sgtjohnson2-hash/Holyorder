using HolyOrder.Core;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

public class RoutTests
{
    private static (GrandMaster gm, FactionState s) Camp()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 3; i++) gm.RegisterKnight(i, 0, estate: Estate.Knight);
        for (int i = 4; i <= 12; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        for (int i = 13; i <= 36; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        s.GrandMasterId = 1;
        return (gm, s);
    }

    private static WorldSnapshot Snap(FactionState s, double day, Func<long, V3> pos, double hour = 10) => new()
    {
        TotalDays = day, DayOfYear = 20, HourOfDay = hour, RealSeconds = 100 + day * 1000,
        Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = pos(id), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8 }).ToList(),
        Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }
    };

    [Fact]
    public void ALostCampScattersInCompaniesThatFindEachOtherAndBeginAgain()
    {
        var (gm, s) = Camp();
        V3 AtHome(long id) => new(id % 6, 100, id / 6);
        gm.StartRoutForTest(Snap(s, 1, AtHome), "overrun", "orc", new V3(50, 100, 0));
        Assert.Null(s.Home);
        var rout = s.Rout!;
        Assert.Equal(3, rout.Groups.Count);                                  // one company per lord here (36 souls)
        Assert.Equal(36, rout.Groups.Sum(g => g.Members.Count));
        Assert.All(rout.Groups, g => Assert.True(g.Dir.X < 0.6, "every company runs away from the orcs (to the west)"));
        Assert.True(rout.Rally.X < -150);

        gm.Think(Snap(s, 1.001, AtHome), new FlatTerrain());
        Assert.Contains(gm.CurrentOrders, kv => kv.Value.Reason == "flee with the company");

        // Each company reaches its first camp, far apart.
        V3 CampOf(long id) { var g = rout.Groups.First(g => g.Members.Contains(id)); return rout.OldHome + g.Dir * 110 + new V3(id % 3, 0, id % 2); }
        gm.Think(Snap(s, 1.01, CampOf), new FlatTerrain());
        Assert.All(rout.Groups, g => Assert.NotNull(g.Camp));
        Assert.Contains(gm.CurrentOrders, kv => kv.Value.Reason == "search for the others");

        // Later they all reach the meeting place: they see each other, merge, and found anew there.
        V3 AtRally(long id) => rout.Rally + new V3(id % 5, 0, id % 4);
        gm.Think(Snap(s, 1.4, AtRally), new FlatTerrain());
        Assert.Null(s.Rout);
        Assert.NotNull(s.BandAt);
        Assert.True(s.BandAt!.Value.X < -100);
        Assert.Contains(new BlockPos3(0, 100, 0), s.AbandonedSites);
    }

    [Fact]
    public void AManCutOffSearchesThenKeepsHimselfAlive()
    {
        var (gm, s) = Camp();
        V3 AtHome(long id) => new(id % 6, 100, id / 6);
        gm.StartRoutForTest(Snap(s, 1, AtHome), "overrun", "orc", new V3(50, 100, 0));
        var rout = s.Rout!;
        V3 CampOf(long id) { var g = rout.Groups.First(g => g.Members.Contains(id)); return rout.OldHome + g.Dir * 110 + new V3(id % 3, 0, id % 2); }
        gm.Think(Snap(s, 1.01, CampOf), new FlatTerrain());
        // Serf 30 is far off on his own.
        V3 Pos(long id) => id == 30 ? new V3(300, 100, 300) : CampOf(id);
        gm.Think(Snap(s, 1.02, Pos), new FlatTerrain());
        Assert.Equal("lost, looking for the company", gm.CurrentOrders[30].Reason);
        gm.Think(Snap(s, 1.4, Pos, hour: 12), new FlatTerrain());
        Assert.StartsWith("alone", gm.CurrentOrders[30].Reason);
    }
}

public class TrackGameTests
{
    [Fact]
    public void WithNoGameInSightHuntersGoWhereHerdSignsWereSeen()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        s.Resources.Add(new ResourceMemory { Kind = "game", Pos = new BlockPos3(80, 100, 20), SeenDays = 1 });
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        s.GrandMasterId = 1;
        gm.Think(new WorldSnapshot
        {
            TotalDays = 1.1, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100,
            Knights = s.Knights.Keys.Select(id => Make.Knight(id, id, 0, knife: true)).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = 10 }
        }, new FlatTerrain());
        Assert.Contains(gm.CurrentOrders, kv => kv.Value.Reason == "track the game" && kv.Value.Target!.Value.X == 80.5);
    }
}

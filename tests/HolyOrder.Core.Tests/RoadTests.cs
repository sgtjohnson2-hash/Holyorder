using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

public class RoadTests
{
    private static (GrandMaster gm, FactionState s) WithFief()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 3;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 12; i++) gm.RegisterKnight(i, 0);
        foreach (var p in s.Knights.Values) p.Estate = p.EntityId <= 3 ? Estate.Knight : Estate.ManAtArms;
        var fief = new Fief { Name = "Greyfen", LordId = 3, Center = new BlockPos3(90, 100, 0), CompletedStage = 1,
            Layout = CastlePlanner.Layout(new BlockPos3(90, 100, 0), (_, _) => 100, new V3(-1, 0, 0), 4).Take(4).ToList() };
        s.Fiefs.Add(fief);
        s.Knights[3].FiefName = "Greyfen";
        return (gm, s);
    }

    private static ThinkResult Tick(GrandMaster gm, double day, Dictionary<string, Dictionary<string, int>>? fiefStock = null, List<TraderSighting>? traders = null,
        Dictionary<string, int>? chest = null) => gm.Think(new WorldSnapshot
    {
        TotalDays = day, DayOfYear = 20, HourOfDay = 10, HomeChestExists = true,
        Knights = gm.State.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15, FreeSlots = 8, JobFinishedOrFailed = true,
            Satiety = 1, HasShovel = true, HasAxe = true, Weapon = id >= 9 ? WeaponProfile.Unarmed : new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1, false, 0) }).ToList(),
        Stockpile = new(chest ?? new()) { [EquipmentPolicy.FoodKey] = 1_000_000, ["game:gravel-granite"] = 200, ["game:log-placed-oak-ud"] = 100 },
        ChestStock = chest ?? new() { ["game:gravel-granite"] = 200 }, FiefStock = fiefStock ?? new(), Traders = traders ?? new()
    }, new FlatTerrain());

    [Fact]
    public void ARoadIsLaidToTheFiefThenWaystationsWithAGarrison()
    {
        var (gm, s) = WithFief();
        var r = Tick(gm, 5);
        var road = Assert.Single(s.Roads);
        Assert.InRange(road.Cells.Count, 50, 80);
        // Planned (a 12-man house this young has more pressing work, so it may not be assigned yet).
        var job = gm.LastJobs.First(j => j.Label == "Build the road to Greyfen");
        Assert.Contains(job.Make(new KnightState { EntityId = 4 }).Placements!, p => p.Material == Material.Road);
        foreach (var c in road.Cells) gm.ReportPlaced(c.Pos);
        Tick(gm, 5.1);
        Assert.True(road.Done);
        Assert.NotEmpty(s.Waystations);
        var w = s.Waystations[0];
        foreach (var p in w.Layout.Placements) gm.ReportPlaced(p.Pos);
        Tick(gm, 5.2);
        Tick(gm, 5.3);
        Assert.True(w.Done);
        Assert.NotNull(w.GarrisonId);
        Assert.Equal(w.Name, s.Knights[w.GarrisonId!.Value].PostedAt);
        // Relieved after the post days.
        long first = w.GarrisonId.Value;
        Tick(gm, 9);
        Assert.NotEqual(first, w.GarrisonId);
        Assert.Null(s.Knights[first].PostedAt);
    }

    [Fact]
    public void PortersCarryFoodToAHungryFief()
    {
        var (gm, s) = WithFief();
        foreach (var p in s.Fiefs[0].Layout[0].Placements) gm.ReportPlaced(p.Pos); // its camp chest stands
        var r = Tick(gm, 5, fiefStock: new() { ["Greyfen"] = new() { [EquipmentPolicy.FoodKey] = 0 } });
        Assert.Contains(gm.CurrentOrders.Values, o => o.Kind == OrderKind.Haul && o.Reason == "carry food to Greyfen");
    }

    [Fact]
    public void TheOrderSellsSurplusAndBuysArmsAtTheTradersPrices()
    {
        var (gm, s) = WithFief();
        var trader = new TraderSighting { EntityId = 77, Pos = new V3(20, 100, 20), Assets = 100,
            Buys = { ["game:log-placed-oak-ud"] = (2, 10) }, Sells = { ["game:blade-falx-iron"] = (12, 1) } };
        Tick(gm, 5, traders: new() { trader }, chest: new() { ["game:log-placed-oak-ud"] = 100, ["game:gear-rusty"] = 20 });
        var trades = gm.LastJobs.Where(j => j.Label.StartsWith("Trade:")).Select(j => j.Make(new KnightState { EntityId = 4 })).ToList();
        Assert.All(trades, o => Assert.Equal(77, o.TargetEntityId));
        Assert.Contains(trades, o => o.RecipeId == "sell" && o.ResourceKind == "game:log-placed-oak-ud" && o.Quantity <= 10);
        Assert.Contains(trades, o => o.RecipeId == "buy" && o.ResourceKind == "game:blade-falx-iron");
    }
}

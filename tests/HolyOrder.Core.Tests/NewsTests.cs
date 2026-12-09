using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

public class NewsTests
{
    private static (GrandMaster gm, FactionState s) Order(bool fief = false)
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 1;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(9));
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0);
        foreach (var p in s.Knights.Values) p.Estate = p.EntityId <= 2 ? Estate.Knight : Estate.ManAtArms;
        if (fief)
        {
            s.Fiefs.Add(new Fief { Name = "Greyfen", LordId = 2, Center = new BlockPos3(300, 100, 0), CompletedStage = 1,
                Layout = CastlePlanner.Layout(new BlockPos3(300, 100, 0), (_, _) => 100, new V3(-1, 0, 0), 4).Take(4).ToList() });
            foreach (var id in new long[] { 2, 7, 8 }) s.Knights[id].FiefName = "Greyfen";
        }
        return (gm, s);
    }

    private static ThinkResult Tick(GrandMaster gm, double day, Dictionary<long, V3> where, params Sighting[] seen) => gm.Think(new WorldSnapshot
    {
        TotalDays = day, DayOfYear = 20, HourOfDay = 10, HomeChestExists = true,
        Knights = gm.State.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = where.TryGetValue(id, out var p) ? p : new V3(id, 100, 0),
            Health = 15, MaxHealth = 15, FreeSlots = 8, Satiety = 1,
            Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1, false, 0) }).ToList(),
        Sightings = seen.Select(x => { x.Stance = Stance.Unclean; return x; }).ToList(),
        Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }
    }, new FlatTerrain());

    [Fact]
    public void TheGrandMasterOnlyKnowsWhatAScoutBringsHome()
    {
        var (gm, s) = Order();
        gm.NewsSettings.GarbleChance = 0; // this is about who knows, not how well it is told
        var far = new Dictionary<long, V3> { [5] = new V3(400, 100, 0) };
        Tick(gm, 5, far, Make.Orc(100, 430, 0), Make.Orc(101, 432, 2), Make.Orc(102, 431, 1));
        Assert.False(s.Intel.ContainsKey("orc"));          // seen, but nobody at home knows
        Assert.Contains(s.Carrying[5].Values, h => h.Count == 3);
        Tick(gm, 5.3, new() { [5] = new V3(3, 100, 0) }); // he rides home
        var intel = Assert.Contains("orc", (IDictionary<string, EnemyIntel>)s.Intel);
        Assert.Equal(5, intel.LastSeenDays, 3);            // when it happened, not when it was told
        Assert.Equal(3, intel.MaxSeenTogether);
    }

    [Fact]
    public void WordOfMouthCarriesItHomeByAnotherMan()
    {
        var (gm, s) = Order();
        Tick(gm, 5, new() { [5] = new V3(400, 100, 0) }, Make.Orc(100, 430, 0), Make.Orc(101, 432, 2));
        // Man 6 meets him on the road, then goes home; man 5 stays out.
        Tick(gm, 5.1, new() { [5] = new V3(200, 100, 0), [6] = new V3(203, 100, 0) });
        Assert.True(s.Carrying.TryGetValue(6, out var c6) && c6.Values.Any(h => h.Hops == 1));
        Tick(gm, 5.2, new() { [5] = new V3(200, 100, 0), [6] = new V3(2, 100, 0) });
        Assert.True(s.Intel.ContainsKey("orc"));
        Assert.Contains(s.SeatNews[GrandMaster.Motherhouse].Values, h => h.Hops == 1);
    }

    [Fact]
    public void AFiefWritesToTheMotherhouseAndARiderCarriesIt()
    {
        var (gm, s) = Order(fief: true);
        var atFief = new Dictionary<long, V3> { [2] = new V3(300, 100, 0), [7] = new V3(302, 100, 0), [8] = new V3(301, 100, 3) };
        Tick(gm, 5, atFief, Make.Orc(100, 330, 0), Make.Orc(101, 331, 2), Make.Orc(102, 332, 0));
        Assert.False(s.Intel.ContainsKey("orc"));
        Assert.Contains(s.SeatNews["Greyfen"].Values, h => h.Count == 3);
        var letter = Assert.Single(s.Letters, l => l.From == "Greyfen" && l.To == GrandMaster.Motherhouse);
        Tick(gm, 5.01, atFief);
        Assert.NotNull(letter.RiderId);
        long rider = letter.RiderId!.Value;
        Assert.Equal("Greyfen", s.Knights[rider].FiefName);
        Assert.Equal("carry a letter to the motherhouse", gm.CurrentOrders[rider].Reason);
        atFief[rider] = new V3(4, 100, 0); // arrives
        Tick(gm, 5.2, atFief);
        Assert.True(s.Intel.ContainsKey("orc"));
        Assert.DoesNotContain(s.Letters, l => l.From == "Greyfen");
    }

    [Fact]
    public void ABirdFliesNewsHomeFasterThanARider()
    {
        var (gm, s) = Order(fief: true);
        gm.NewsSettings.BirdLoss = 0;
        s.Lofts.Add(new Loft { Seat = GrandMaster.Motherhouse, Done = true, Birds = 4, LastBredDays = 5, LastFedDays = 5 });
        s.Lofts.Add(new Loft { Seat = "Greyfen", Done = true, Birds = 2, Holding = { [GrandMaster.Motherhouse] = 1 } });
        var atFief = new Dictionary<long, V3> { [2] = new V3(300, 100, 0), [7] = new V3(302, 100, 0), [8] = new V3(301, 100, 3) };
        Tick(gm, 5, atFief, Make.Orc(100, 330, 0), Make.Orc(101, 331, 2), Make.Orc(102, 332, 0));
        var flight = Assert.Single(s.Flights);
        Assert.Equal(0, s.Lofts[1].Holding[GrandMaster.Motherhouse]);
        Assert.DoesNotContain(s.Letters, l => l.RiderId != -1); // no rider needed
        Tick(gm, flight.ArriveDays + 0.001, atFief);
        Assert.True(s.Intel.ContainsKey("orc"));
        Assert.Equal(5, s.Lofts[0].Birds); // the bird is home
    }

    [Fact]
    public void WithNewsOffTheOrderKnowsEverythingAtOnce()
    {
        var (gm, s) = Order();
        gm.NewsSettings.Enabled = false;
        Tick(gm, 5, new() { [5] = new V3(400, 100, 0) }, Make.Orc(100, 430, 0));
        Assert.True(s.Intel.ContainsKey("orc"));
    }
}

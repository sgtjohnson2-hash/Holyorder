using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

public class StrifeTests
{
    private static (GrandMaster gm, FactionState s) Realm()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 3;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(3));
        for (int i = 1; i <= 14; i++) gm.RegisterKnight(i, 0);
        foreach (var p in s.Knights.Values) p.Estate = p.EntityId <= 4 ? Estate.Knight : p.EntityId <= 10 ? Estate.ManAtArms : Estate.Serf;
        s.GrandMasterId = 1;
        foreach (var (name, lord, x, men) in new[] { ("Greyfen", 3L, 300, new long[] { 5, 6 }), ("Ashby", 4L, -300, new long[] { 7, 8 }) })
        {
            s.Fiefs.Add(new Fief { Name = name, LordId = lord, Center = new BlockPos3(x, 100, 0), CompletedStage = 2,
                Layout = CastlePlanner.Layout(new BlockPos3(x, 100, 0), (_, _) => 100, new V3(-Math.Sign(x), 0, 0), 4).Take(4).ToList() });
            s.Knights[lord].FiefName = name;
            foreach (var m in men) { s.Knights[m].FiefName = name; s.Knights[m].ServesKnightId = lord; }
        }
        return (gm, s);
    }

    private static ThinkResult Tick(GrandMaster gm, double day, Dictionary<long, V3>? where = null, double food = 1_000_000, List<DeathReport>? deaths = null)
    {
        where ??= new();
        var ids = gm.State.Knights.Keys.Concat(gm.State.Outlaws.Keys).Where(id => deaths == null || deaths.All(d => d.KnightId != id)).ToList();
        return gm.Think(new WorldSnapshot
        {
            TotalDays = day, DayOfYear = 20, HourOfDay = 10, HomeChestExists = true,
            Knights = ids.Select(id => new KnightState { EntityId = id, Pos = where.TryGetValue(id, out var p) ? p : new V3(id, 100, 0), Health = 15, MaxHealth = 15,
                FreeSlots = 8, Satiety = 1, JobFinishedOrFailed = true, Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1, false, 0) }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = (int)food }, Deaths = deaths ?? new()
        }, new FlatTerrain());
    }

    private static Dictionary<long, V3> AtFiefs(FactionState s) =>
        s.Knights.Values.Concat(s.Outlaws.Values).Where(p => p.FiefName != null).ToDictionary(p => p.EntityId, p => p.FiefName == "Greyfen" ? new V3(300 + p.EntityId, 100, 0) : new V3(-300 - p.EntityId, 100, 0));

    private static void MakeTraitor(FactionState s, long lord)
    {
        var p = s.Knights[lord];
        p.Bonds[1] = -100; p.Renown = 40; p.Traits.Discipline = 0; p.Traits.Piety = 0; p.Traits.Zeal = 1;
    }

    [Fact]
    public void ADiscontentedBaronBreaksAwayAndHisLoyalMenRideHomeWithTheNews()
    {
        var (gm, s) = Realm();
        gm.StrifeSettings.RebellionChancePerDay = 1;
        MakeTraitor(s, 3);
        s.Knights[5].Bonds[1] = 100; // his man loves the Grand Master
        s.Knights[5].Traits.Piety = 1;
        var at = AtFiefs(s);
        var r = Tick(gm, 5, at);
        var band = Assert.Single(s.Bands);
        Assert.Equal("kingdom", band.Kind);
        Assert.DoesNotContain(s.Fiefs, f => f.Name == "Greyfen");
        Assert.Contains(s.Fiefs, f => f.Name == "Ashby"); // the loyal baron stays
        Assert.True(s.Outlaws.ContainsKey(3));
        Assert.Contains("King of Greyfen", s.Outlaws[3].Styled);
        Assert.False(s.Intel.ContainsKey(band.GroupKey)); // the Grand Master doesn't know yet
        // A man who stayed true rides for home with the news.
        var loyal = s.Knights.Values.Where(p => p.EntityId is 5 or 6).ToList();
        Assert.NotEmpty(loyal);
        var rider = loyal[0].EntityId;
        Assert.Equal("carry a letter to the motherhouse", r.Orders[rider].Reason);
        at[rider] = new V3(3, 100, 0);
        Tick(gm, 5.2, at);
        Assert.True(band.WarDeclared);
        var intel = s.Intel[band.GroupKey];
        Assert.NotNull(intel.Stronghold);
        Assert.NotEmpty(intel.StrongholdWalls);
    }

    [Fact]
    public void TheRebelsFightLoyalMenWhoComeNear()
    {
        var (gm, s) = Realm();
        gm.StrifeSettings.RebellionChancePerDay = 1;
        MakeTraitor(s, 3);
        var at = AtFiefs(s);
        Tick(gm, 5, at);
        at[2] = new V3(310, 100, 5); // a loyal knight rides up to the gate
        var r = Tick(gm, 5.05, at);
        Assert.Contains(r.Orders, kv => s.Outlaws.ContainsKey(kv.Key) && kv.Value.Kind == OrderKind.Hunt && kv.Value.TargetEntityId is long t && s.Knights.ContainsKey(t));
    }

    [Fact]
    public void AFallenHoldIsSlightedAndLeftAsARuinThatDetersTheNext()
    {
        var (gm, s) = Realm();
        gm.StrifeSettings.RebellionChancePerDay = 1;
        MakeTraitor(s, 3);
        var at = AtFiefs(s);
        Tick(gm, 5, at);
        var band = s.Bands.Single();
        // The king falls with the Order at his gates; the rest yield.
        foreach (var id in new long[] { 1, 2, 9, 10 }) at[id] = new V3(305 + id, 100, 3);
        Tick(gm, 5.1, at, deaths: new() { new DeathReport(3, new V3(300, 100, 0), "holyorder:knight", null, "battle") });
        Assert.Empty(s.Bands);
        Assert.All(s.Outlaws.Keys, id => Assert.False(band.Members.Contains(id)));
        var sl = Assert.Single(s.Slightings);
        Assert.NotEmpty(sl.Breaches);
        Assert.NotNull(sl.Hall);
        // The yielded rebels are serfs again.
        foreach (var id in band.Members) Assert.Equal(Estate.Serf, s.Knights[id].Estate);
        // Sappers pull down what must come down; the hall is burned.
        Tick(gm, 5.2, at);
        Assert.Contains(gm.LastJobs, j => j.Label.StartsWith("Slight Greyfen"));
        foreach (var b in sl.Breaches) gm.ReportPlaced(b);
        sl.HallBurned = true;
        Tick(gm, 5.3, at);
        var ruin = Assert.Single(s.Ruins);
        Assert.Equal("Greyfen", ruin.Name);
        Assert.Empty(s.Slightings);
        // The ruin weighs on the next would-be rebel: the same discontent, far less chance.
        gm.StrifeSettings.RebellionChancePerDay = 0.5;
        MakeTraitor(s, 4);
        int rose = 0;
        for (int d = 6; d < 26 && s.Bands.Count == 0; d++) { Tick(gm, d, AtFiefs(s)); if (s.Bands.Count > 0) rose = d; }
        // With 80% deterrence the daily chance is ~0.1 instead of 0.5: it may still happen, but not at once.
        Assert.True(rose == 0 || rose > 6);
    }

    [Fact]
    public void StarvingSerfsStrikeThenFleeAsBrigandsWhoRobLoneTravellers()
    {
        var (gm, s) = Realm();
        gm.StrifeSettings.FleeChancePerDay = 1;
        for (double d = 5; d < 7.1; d += 0.25) Tick(gm, d, food: 0);
        Assert.True(s.StrikeUntilDays > 6);
        var band = Assert.Single(s.Bands, b => b.Kind == "bandits");
        Assert.NotEmpty(band.Members);
        Assert.All(band.Members, id => Assert.True(s.Outlaws.ContainsKey(id)));
        // A lone porter on the road near them.
        var bandit = band.Members.First();
        var at = new Dictionary<long, V3> { [bandit] = band.Camp, [9] = band.Camp + new V3(8, 0, 0) };
        foreach (var id in band.Members.Skip(1)) at[id] = band.Camp + new V3(0, 0, 2);
        var r = Tick(gm, 7.2, at, food: 1_000_000);
        Assert.Contains(r.Orders, kv => band.Members.Contains(kv.Key) && kv.Value.Kind == OrderKind.Hunt && kv.Value.TargetEntityId == 9);
    }

    [Fact]
    public void RangersAreChosenBySkillNotBirthAndHuntBrigands()
    {
        var (gm, s) = Realm();
        var serf = s.Knights[12];
        serf.Practice["bow"] = 4; serf.Practice["hunt"] = 5; serf.Practice["sword"] = 2;
        serf.Estate = Estate.ManAtArms; // a serf who took up arms (fighters only)
        var mate = s.Knights[11]; // and a second, so neither ranges alone (Bill: teams of two or three)
        mate.Practice["bow"] = 4; mate.Practice["hunt"] = 5; mate.Practice["sword"] = 2; mate.Estate = Estate.ManAtArms;
        // Pinned: a very curious Ranger rates "Scout" (survey the land) level with the hunt, and the 10% roll decides.
        serf.Traits.Curiosity = 0.3; mate.Traits.Curiosity = 0.3;
        var knight = s.Knights[2]; // a knight with no woodcraft is not chosen
        knight.Practice["sword"] = 9;
        Tick(gm, 5);
        Assert.True(serf.Ranger);
        Assert.False(knight.Ranger);
        Assert.StartsWith("Ranger", serf.Styled);
        s.Intel["the Blackwood brigands"] = new EnemyIntel { Group = "the Blackwood brigands", LastSeen = new V3(150, 100, 40), LastSeenDays = 5, MaxSeenTogether = 2, Sightings = 2 };
        Tick(gm, 5.1);
        Assert.Contains(gm.LastJobs, j => j.Label == "Rangers: hunt the Blackwood brigands");
        Assert.Equal(OrderKind.Patrol, gm.CurrentOrders[12].Kind);
        Assert.Equal("hunt the Blackwood brigands", gm.CurrentOrders[12].Reason.Replace(" (with his team)", ""));
        Assert.Equal("hunt the Blackwood brigands", gm.CurrentOrders[11].Reason.Replace(" (with his team)", ""));
    }
}

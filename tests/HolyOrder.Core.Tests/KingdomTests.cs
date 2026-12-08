using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

/// <summary>A rebel baron's realm as a faction of its own, run by its own Grand Master on the same rules.</summary>
[Collection("Static heraldry")]
public class KingdomTests
{
    private static (GrandMaster gm, FactionState s) Realm()
    {
        var s = new FactionState { Name = "Order of the Ashen Sun", Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 3;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(3));
        for (int i = 1; i <= 14; i++) gm.RegisterKnight(i, 0);
        foreach (var p in s.Knights.Values) p.Estate = p.EntityId <= 4 ? Estate.Knight : p.EntityId <= 10 ? Estate.ManAtArms : Estate.Serf;
        s.GrandMasterId = 1;
        s.Fiefs.Add(new Fief { Name = "Greyfen", LordId = 3, Center = new BlockPos3(300, 100, 0), CompletedStage = 2,
            Layout = CastlePlanner.Layout(new BlockPos3(300, 100, 0), (_, _) => 100, new V3(-1, 0, 0), 4).Take(4).ToList() });
        foreach (var m in new long[] { 3, 5, 6, 11, 12 }) s.Knights[m].FiefName = "Greyfen";
        foreach (var m in new long[] { 5, 6 }) s.Knights[m].ServesKnightId = 3;
        var traitor = s.Knights[3];
        traitor.Bonds[1] = -100; traitor.Renown = 40; traitor.Traits.Discipline = 0; traitor.Traits.Piety = 0; traitor.Traits.Zeal = 1;
        foreach (var m in new long[] { 5, 6, 11, 12 }) { s.Knights[m].Bonds[3] = 100; s.Knights[m].Bonds[1] = -50; s.Knights[m].Traits.Piety = 0; }
        gm.StrifeSettings.RebellionChancePerDay = 1;
        return (gm, s);
    }

    private static ThinkResult Tick(GrandMaster gm, double day, IEnumerable<long> ids, Func<long, V3> where, List<Sighting>? seen = null, List<DeathReport>? deaths = null)
    {
        return gm.Think(new WorldSnapshot
        {
            TotalDays = day, DayOfYear = 20, HourOfDay = 10, HomeChestExists = true,
            Knights = ids.Select(id => new KnightState { EntityId = id, Pos = where(id), Health = 15, MaxHealth = 15,
                FreeSlots = 8, Satiety = 1, JobFinishedOrFailed = true, Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1, false, 0) }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = seen ?? new(), Deaths = deaths ?? new()
        }, new FlatTerrain());
    }

    private static V3 Where(FactionState s, long id) =>
        (s.Knights.TryGetValue(id, out var p) || s.Outlaws.TryGetValue(id, out p)) && p.FiefName == "Greyfen" || s.Outlaws.ContainsKey(id) ? new V3(300 + id, 100, 0) : new V3(id, 100, 0);

    private static (GrandMaster order, FactionState os, GrandMaster king, FactionState ks, OutlawBand band) Broken()
    {
        var (gm, s) = Realm();
        var r = Tick(gm, 5, s.Knights.Keys.ToList(), id => Where(s, id));
        var band = Assert.Single(s.Bands);
        Assert.Contains(band.Name, r.NewKingdoms);
        var ks = gm.FoundKingdom(band.Name, 5)!;
        var king = new GrandMaster(ks, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        return (gm, s, king, ks, band);
    }

    [Fact]
    public void ARebelBaronsHoldBecomesARealmWithItsOwnRulerAndPeople()
    {
        var (_, s, _, ks, band) = Broken();
        Assert.True(band.Independent);
        Assert.Equal(s.Name, ks.ParentFaction);
        Assert.Equal(3, ks.GrandMasterId);
        Assert.EndsWith("of " + band.Name, ks.Knights[3].Title); // king, lord (a tyrant), doge... by the form of rule chosen
        Assert.Equal(band.Members.OrderBy(x => x), ks.Knights.Keys.OrderBy(x => x));
        Assert.Equal(new BlockPos3(300, 100, 0), ks.Home);
        Assert.Equal(2, ks.CompletedStage);
        Assert.NotEmpty(ks.Placed); // what stands is recognised as built
        Assert.True(ks.Intel.ContainsKey(s.Name)); // and the Order is the enemy
        Assert.All(ks.Knights.Values, p => Assert.Null(p.FiefName));
    }

    [Fact]
    public void TheOrderNoLongerCommandsTheKingdomsMenButItsOwnRulerDoes()
    {
        var (gm, s, king, ks, band) = Broken();
        var mine = s.Knights.Keys.ToList();
        var r = Tick(gm, 5.05, mine, id => Where(s, id));
        Assert.DoesNotContain(r.Orders.Keys, band.Members.Contains);
        var kr = Tick(king, 5.05, ks.Knights.Keys.ToList(), id => new V3(300 + id, 100, 0));
        Assert.NotEmpty(kr.Orders);
        Assert.All(kr.Orders.Keys, id => Assert.True(ks.Knights.ContainsKey(id)));
        Assert.NotEmpty(king.LastJobs); // it plans its own work: fields, works, stores
    }

    [Fact]
    public void EachRealmSeesTheOthersMenAsEnemies()
    {
        var (_, s, king, ks, _) = Broken();
        var seen = new List<Sighting> { new() { EntityId = 2, Code = "holyorder:knight-male", Pos = new V3(320, 100, 0), Health = 15, MaxHealth = 15,
            WeaponClass = WeaponClass.Melee, WeaponDamage = 6, GroupKey = "player:none", Faction = s.Name } };
        Tick(king, 5.05, ks.Knights.Keys.ToList(), id => new V3(300 + id, 100, 0), seen);
        Assert.Equal(Stance.Unclean, seen[0].Stance);
        Assert.Equal(s.Name, seen[0].GroupKey);
    }

    [Fact]
    public void BirthsAndDeathsInTheKingdomReachTheOrdersRollOfRebels()
    {
        var (gm, s, _, ks, band) = Broken();
        var baby = new KnightProfile { EntityId = 99, Name = "Wat Greyfen", Surname = "Greyfen", BornDays = 5 };
        ks.Knights[99] = baby;
        ks.Knights.Remove(12);
        Assert.True(gm.SyncKingdom(band.Name, ks.Knights.Values.ToList(), new V3(300, 100, 0), ks.GrandMasterId, 5.1));
        Assert.Contains(99L, band.Members);
        Assert.True(s.Outlaws.ContainsKey(99));
        Assert.DoesNotContain(12L, band.Members);
        Assert.False(s.Outlaws.ContainsKey(12));
    }

    [Fact]
    public void ABrokenKingdomSubmitsAndItsHoldoutsTakeToTheWoods()
    {
        var (gm, s, _, ks, band) = Broken();
        // Most of its men are dead and the Order is at the gates; the king's realm yields.
        foreach (var id in ks.Knights.Keys.Where(id => id != 3).ToList()) ks.Knights.Remove(id);
        ks.Knights[3].EntityId = 3;
        Assert.True(gm.SyncKingdom(band.Name, ks.Knights.Values.ToList(), new V3(300, 100, 0), 3, 5.1));
        var at = s.Knights.Keys.ToDictionary(id => id, id => new V3(305 + id, 100, 3));
        Tick(gm, 5.2, s.Knights.Keys.ToList(), id => at[id]);
        Assert.False(gm.SyncKingdom(band.Name, ks.Knights.Values.ToList(), new V3(300, 100, 0), 3, 5.2));
        Assert.True(s.Knights.ContainsKey(3)); // the usurper submitted and is a serf now
        Assert.Equal(Estate.Serf, s.Knights[3].Estate);
        // A holdout the Order never had (born in the kingdom after the last word reached it) runs.
        gm.TakeRemnants(band.Name, new[] { new KnightProfile { EntityId = 77, Name = "Hob Greyfen", Surname = "Greyfen" } }, new V3(300, 100, 0), 5.3);
        Assert.Contains(s.Bands, b => b.Kind == "bandits" && b.Members.Contains(77));
    }

    [Fact]
    public void ARealmFliesItsKingsBannerAndDressesInHisColours()
    {
        var old = Heraldry.Roll;
        try
        {
            Heraldry.Roll = new() { new("azure-key-plain-or", "Azure, a key Or") };
            var (gm, s) = Realm();
            s.Houses[s.Knights[3].Surname] = new NobleHouse { Surname = s.Knights[3].Surname, Arms = "Azure, a key Or", HeadId = 3 };
            var r = Tick(gm, 5, s.Knights.Keys.ToList(), id => Where(s, id));
            var band = Assert.Single(s.Bands);
            var ks = gm.FoundKingdom(band.Name, 5)!;
            var banner = Assert.Single(ks.Layout.SelectMany(l => l.Placements), p => p.Material == Material.Banner);
            Assert.Equal("house:azure-key-plain-or", banner.Tag);
            var king = new GrandMaster(ks, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
            king.LiverySettings.HouseItemPrefix = "ashenregalia:housetabard-";
            Assert.Equal("ashenregalia:housetabard-azure-key-plain-or", king.HouseLiveryItem());
            Assert.Equal("House", king.LiveryRank(ks.Knights[3]));
        }
        finally { Heraldry.Roll = old; }
    }
}

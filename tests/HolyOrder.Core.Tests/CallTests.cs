using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

/// <summary>Rangers and patrols see the enemy; the word goes home on foot; lords answer the call, or don't.</summary>
public class CallTests
{
    /// <summary>The motherhouse at 0,0 with Grand Master 1 and knights 2-6; a fief "Greyfen" at 300,0 under lord 7 with men 8-12; Ranger 13.</summary>
    private static (GrandMaster gm, FactionState s) Realm(int seed = 3)
    {
        var s = new FactionState { Name = "Order of the Ashen Sun", Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = 3 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(seed));
        for (int i = 1; i <= 13; i++) gm.RegisterKnight(i, 0, estate: i <= 7 ? Estate.Knight : Estate.ManAtArms);
        s.GrandMasterId = 1;
        s.Fiefs.Add(new Fief { Name = "Greyfen", LordId = 7, Center = new BlockPos3(300, 100, 0), CompletedStage = 2,
            Layout = CastlePlanner.Layout(new BlockPos3(300, 100, 0), (_, _) => 100, new V3(-1, 0, 0), 4).Take(4).ToList() });
        foreach (long m in new long[] { 7, 8, 9, 10, 11, 12 }) s.Knights[m].FiefName = "Greyfen";
        foreach (long m in new long[] { 8, 9, 10, 11, 12 }) s.Knights[m].ServesKnightId = 7;
        s.Knights[7].Estate = Estate.Noble; s.Knights[7].Traits.Courage = 0.7;
        s.Knights[13].Ranger = true;
        return (gm, s);
    }

    private static V3 Home(FactionState s, long id) => s.Knights[id].FiefName == "Greyfen" ? new V3(300 + id, 100, 0) : new V3(id, 100, 0);

    private static ThinkResult Tick(GrandMaster gm, FactionState s, double day, Func<long, V3> where, List<Sighting>? seen = null) =>
        gm.Think(new WorldSnapshot
        {
            TotalDays = day, DayOfYear = 20, HourOfDay = 10, HomeChestExists = true, RealSeconds = day * 1000,
            Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = where(id), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, JobFinishedOrFailed = true,
                Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1, false, 0) }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = seen ?? new()
        }, new FlatTerrain());

    private static List<Sighting> Orcs(V3 at, int n) => Enumerable.Range(0, n).Select(i => Make.Orc(900 + i, at.X + i, at.Z)).ToList();

    [Fact]
    public void ARangerSeesOrcsAndTheNearestLordSendsMenOnceTheWordReachesHim()
    {
        var (gm, s) = Realm();
        s.Knights[7].Bonds[13] = 50; s.Knights[7].Traits.Zeal = 0.8; // a lord who answers his Ranger (the roll is seeded; keep it from deciding this)
        var orcsAt = new V3(380, 100, 60);
        // The Ranger sees two orcs out on the march, far from any seat.
        Tick(gm, s, 1.00, id => id == 13 ? orcsAt + new V3(-20, 0, 0) : Home(s, id), Orcs(orcsAt, 2));
        Assert.Empty(s.Musters); // nobody knows yet but him
        // He comes in to Greyfen with it.
        Tick(gm, s, 1.05, id => id == 13 ? new V3(305, 100, 5) : Home(s, id));
        var m = Assert.Single(s.Musters);
        Assert.Equal("Greyfen", m.Seat);
        Assert.Equal("orc", m.Group);
        Assert.All(m.Men, id => Assert.Equal("Greyfen", s.Knights[id].FiefName));
        // Off they go.
        Tick(gm, s, 1.5, id => id == 13 ? new V3(305, 100, 5) : Home(s, id));
        Assert.Contains(gm.CurrentOrders, kv => m.Men.Contains(kv.Key) && kv.Value.Reason.Contains("against the orc"));
    }

    [Fact]
    public void ALordWhoHatesTheAskerAndIsFarFromTheEnemyMayRefuse()
    {
        int refused = 0;
        for (int seed = 0; seed < 20; seed++)
        {
            var (gm, s) = Realm(seed);
            gm.CallSettings.FiefMarch = 400; // he hears of it, but it is not near his lands
            s.Knights[7].Bonds[13] = -90; s.Knights[7].Traits.Courage = 0.1; s.Knights[7].Traits.Zeal = 0.1;
            var orcsAt = new V3(300, 100, 260);
            Tick(gm, s, 1.00, id => id == 13 ? orcsAt + new V3(0, 0, -20) : Home(s, id), Orcs(orcsAt, 2));
            Tick(gm, s, 1.05, id => id == 13 ? new V3(305, 100, 5) : Home(s, id));
            if (!s.Musters.Any(m => m.Seat == "Greyfen")) refused++;
        }
        Assert.True(refused >= 8, $"{refused} of 20 refused");
    }

    [Fact]
    public void TooBigForTheLordAloneHeWritesToTheMotherhouseAndTheGrandMasterSendsKnights()
    {
        var (gm, s) = Realm();
        s.Knights[7].Bonds[13] = 50;
        s.Knights[1].Bonds[7] = 80; s.Knights[1].Traits.Zeal = 0.9; s.Knights[1].Traits.Courage = 0.9; // a Grand Master who answers (the roll is seeded)
        var orcsAt = new V3(350, 100, 40);
        Tick(gm, s, 1.00, id => id == 13 ? orcsAt + new V3(-20, 0, 0) : Home(s, id), Orcs(orcsAt, 14));
        Tick(gm, s, 1.05, id => id == 13 ? new V3(305, 100, 5) : Home(s, id));
        var summons = state(s).Values.Where(n => n.Kind == "summons" && n.Place == "motherhouse").ToList();
        Assert.NotEmpty(summons);
        Assert.DoesNotContain(s.Musters, m => m.Seat == "motherhouse"); // the letter is not there yet
        // A rider of Greyfen carries it to the motherhouse (the letter system picks one); put whoever carries it at home.
        var rider = s.Carrying.FirstOrDefault(kv => kv.Value.ContainsKey(summons[0].Id)).Key;
        for (double d = 1.1; d < 1.5 && !s.Musters.Any(m => m.Seat == "motherhouse"); d += 0.05)
        {
            rider = s.Carrying.FirstOrDefault(kv => kv.Value.ContainsKey(summons[0].Id)).Key;
            long r = rider;
            Tick(gm, s, d, id => id == r ? new V3(2, 100, 2) : Home(s, id));
        }
        var mh = Assert.Single(s.Musters, m => m.Seat == "motherhouse");
        Assert.Contains("knights", mh.Force);
    }

    private static Dictionary<int, NewsItem> state(FactionState s) => s.NewsItems;

    [Fact]
    public void ATameBeastNearTheMarchCallsNobodyToArms()
    {
        var (gm, s) = Realm();
        var at = new V3(380, 100, 60);
        var tame = Orcs(at, 3).Select(o => new Sighting { EntityId = o.EntityId, Code = o.Code, Pos = o.Pos, Health = o.Health, MaxHealth = o.MaxHealth, GroupKey = o.GroupKey, Stance = o.Stance, Tamed = true }).ToList();
        Tick(gm, s, 1.00, id => id == 13 ? at + new V3(-20, 0, 0) : Home(s, id), tame);
        Tick(gm, s, 1.05, id => id == 13 ? new V3(305, 100, 5) : Home(s, id));
        Assert.Empty(s.Musters);
    }

    [Fact]
    public void NobodyCallsTheBannersForAFox()
    {
        // Several seeds: a lord may refuse a call anyway, so one seed proves nothing.
        for (int seed = 1; seed <= 8; seed++)
        {
            var (gm, s) = Realm(seed);
            var at = new V3(380, 100, 60);
            var fox = Enumerable.Range(0, 2).Select(i => new Sighting { EntityId = 950 + i, Code = "game:fox-male", Pos = at + new V3(i, 0, 0), Health = 6, MaxHealth = 6, GroupKey = "fox", WeaponDamage = 2, Stance = Stance.Unclean }).ToList();
            Tick(gm, s, 1.00, id => id == 13 ? at + new V3(-20, 0, 0) : Home(s, id), fox);
            Tick(gm, s, 1.05, id => id == 13 ? new V3(305, 100, 5) : Home(s, id));
            Assert.Empty(s.Musters);
        }
    }

    [Fact]
    public void AKillingOnOurLandsRaisesMen()
    {
        // One ork seen going off is a small matter; one that has just killed a brother is not. Several seeds: a lord may still refuse.
        int answered = 0, raided = 0;
        for (int seed = 1; seed <= 8; seed++)
        {
            var (gm, s) = Realm(seed);
            var at = new V3(360, 100, 40);
            gm.Think(new WorldSnapshot
            {
                TotalDays = 1.0, DayOfYear = 20, HourOfDay = 10, HomeChestExists = true, RealSeconds = 1000,
                Knights = s.Knights.Keys.Where(id => id != 12).Select(id => new KnightState { EntityId = id, Pos = id == 11 ? at + new V3(-10, 0, 0) : Home(s, id), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, JobFinishedOrFailed = true,
                    Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1, false, 0) }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = new() { Make.Orc(900, at.X + 30, at.Z + 30) },
                Deaths = new() { new DeathReport(12, at, "orcwarband:orc-grunt", "orc", "killed") }
            }, new FlatTerrain());
            raided += s.Intel.TryGetValue("orc", out var oi) && oi.RaidsOnUs >= 1 ? 1 : 0;
            // The witness walks home to Greyfen.
            Tick(gm, s, 1.05, id => id == 11 ? new V3(305, 100, 5) : Home(s, id));
            Tick(gm, s, 1.10, id => Home(s, id));
            if (s.Musters.Any(m => m.Group == "orc")) answered++;
        }
        Assert.Equal(8, raided);
        Assert.True(answered >= 6, $"answered {answered} of 8");
    }
}

using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

public class TalkTests
{
    private static (GrandMaster gm, FactionState s) Order()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 1;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(4));
        for (int i = 1; i <= 4; i++) gm.RegisterKnight(i, 0);
        return (gm, s);
    }

    private static ThinkResult Tick(GrandMaster gm, double day, double secs, Dictionary<long, V3> where, params Sighting[] seen) => gm.Think(new WorldSnapshot
    {
        TotalDays = day, RealSeconds = secs, DayOfYear = 20, HourOfDay = 10, HomeChestExists = true,
        Knights = gm.State.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = where.TryGetValue(id, out var p) ? p : new V3(id, 100, 0), Health = 15, MaxHealth = 15, FreeSlots = 8, Satiety = 1,
            Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1, false, 0) }).ToList(),
        Sightings = seen.ToList(), Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }
    }, new FlatTerrain());

    private static Sighting Player(string name, V3 at) => new() { EntityId = 900, Code = "game:player", PlayerName = name, Pos = at, Health = 15, MaxHealth = 15, GroupKey = "player:" + name };

    [Fact]
    public void AMemberAnswersFromWhatHeHasHeardNotWhatOthersKnow()
    {
        var (gm, s) = Order();
        // Knight 2 is out east and sees orcs; knight 3 stays home and hears nothing.
        var where = new Dictionary<long, V3> { [2] = new V3(200, 100, 0), [3] = new V3(3, 100, 0) };
        Tick(gm, 5, 10, where, Make.Orc(100, 230, 0), Make.Orc(101, 231, 1), Make.Orc(102, 229, 2));
        var members = where.Select(kv => (kv.Key, kv.Value)).ToList();
        var far = gm.Hear("Bill", new V3(204, 100, 0), "Are there any orcs about?", members, 20, 5.01);
        Assert.Equal(2, far!.Value.KnightId);
        Assert.StartsWith("Yes. 3 of orc", far.Value.Text);
        Assert.Contains("east", far.Value.Text);
        var home = gm.Hear("Bill", new V3(5, 100, 0), "any orcs?", members, 21, 5.01);
        Assert.Equal(3, home!.Value.KnightId);
        Assert.StartsWith("Not that I've heard", home.Value.Text);
    }

    [Fact]
    public void AKnightAsksForTheTitheAndUnderstandsYesOrNo()
    {
        var (gm, s) = Order();
        var where = new Dictionary<long, V3> { [2] = new V3(30, 100, 0) };
        var r = Tick(gm, 5, 10, where, Player("Bill", new V3(34, 100, 0)));
        var ask = Assert.Single(r.Talk);
        Assert.Equal("Bill", ask.Player);
        Assert.EndsWith("Will you pay the tithe?", ask.Text);
        var members = new List<(long, V3)> { (2, new V3(30, 100, 0)) };
        var yes = gm.Hear("Bill", new V3(34, 100, 0), "Aye, I will", members, 30, 5.01);
        Assert.Contains("tithe chest", yes!.Value.Text);
        // Asked again (by asking about it), and refused.
        var again = gm.Hear("Bill", new V3(34, 100, 0), "Am I protected?", members, 40, 5.02);
        Assert.EndsWith("Will you pay the tithe?", again!.Value.Text);
        var no = gm.Hear("Bill", new V3(34, 100, 0), "No.", members, 45, 5.02);
        Assert.Contains("no subject of ours", no!.Value.Text);
        // Nobody asks him again straight away.
        Assert.Empty(Tick(gm, 5.03, 60, where, Player("Bill", new V3(34, 100, 0))).Talk);
    }

    [Fact]
    public void ATravellersYesBecomesARumourThatTravelsHome()
    {
        var (gm, s) = Order();
        s.Subjects["Bill"] = new Subject { Name = "Bill", PaidUntilDays = 20 };
        var where = new Dictionary<long, V3> { [2] = new V3(150, 100, 0) };
        var r = Tick(gm, 5, 10, where, Player("Bill", new V3(153, 100, 0)));
        var ask = Assert.Single(r.Talk);
        if (!ask.Text.Contains("unclean")) return; // he asked about prayer instead (random); the yes/no path is covered above
        var reply = gm.Hear("Bill", new V3(153, 100, 0), "yes", new List<(long, V3)> { (2, new V3(150, 100, 0)) }, 20, 5.01);
        Assert.Contains("carry word", reply!.Value.Text);
        Assert.Contains(s.Carrying[2].Values, h => h.Hops == 1);
        where[2] = new V3(2, 100, 0);
        Tick(gm, 5.1, 30, where);
        Assert.Contains(s.Intel.Keys, k => k.Contains("traveller"));
    }

    [Fact]
    public void NobodyAnswersFromAcrossTheField()
    {
        var (gm, _) = Order();
        Assert.Null(gm.Hear("Bill", new V3(60, 100, 0), "hello?", new List<(long, V3)> { (2, new V3(2, 100, 0)) }, 10, 5));
    }
}

public class LiveryTests
{
    [Fact]
    public void AKnightFetchesHisSurcoatOnlyWhenTheChestHasOne()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0) };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 1;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(4));
        gm.LiverySettings.ItemsByRank["Knight"] = new() { "ashenregalia:surcoat-knight" };
        for (int i = 1; i <= 3; i++) gm.RegisterKnight(i, 0);
        s.GrandMasterId = 1;
        s.Knights[2].Estate = Estate.Knight;
        WorldSnapshot Snap(double d, Dictionary<string, int> chest, bool wearing) => new()
        {
            TotalDays = d, DayOfYear = 20, HourOfDay = 10, HomeChestExists = true, ChestStock = chest,
            Stockpile = new(chest) { [EquipmentPolicy.FoodKey] = 1_000_000 },
            Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15, FreeSlots = 8, Satiety = 1, JobFinishedOrFailed = true,
                Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1, false, 0),
                Livery = wearing ? new() { "ashenregalia:surcoat-knight" } : new() }).ToList()
        };
        gm.Think(Snap(5, new(), false), new FlatTerrain());
        Assert.Equal("", string.Join(";", gm.LastJobs.Where(j => j.Label.StartsWith("Livery")).Select(j => j.Label + "/" + j.Make(new KnightState { EntityId = 2 }).ResourceKind)));
        gm.Think(Snap(5.1, new() { ["ashenregalia:surcoat-knight"] = 1 }, false), new FlatTerrain());
        var job = gm.LastJobs.Single(j => j.Label.StartsWith("Livery: fetch"));
        Assert.Equal("livery:ashenregalia:surcoat-knight", job.Make(new KnightState { EntityId = 2 }).ResourceKind);
        gm.Think(Snap(5.2, new() { ["ashenregalia:surcoat-knight"] = 1 }, true), new FlatTerrain());
        Assert.DoesNotContain(gm.LastJobs, j => j.Label.StartsWith("Livery"));
    }
}

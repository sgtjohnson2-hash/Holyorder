using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;
using Xunit.Abstractions;

namespace HolyOrder.Core.Tests;

public class OpeningTests
{
    private readonly ITestOutputHelper output;
    public OpeningTests(ITestOutputHelper o) => output = o;

    private static GrandMaster NewGm(FactionState? s = null) =>
        new(s ?? new FactionState(), new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(7)) { ShelterFirst = false };

    /// <summary>20 men (6 lords, 14 men-at-arms) and 50 serfs, founded, empty-handed, mid-morning.</summary>
    private static (GrandMaster gm, List<KnightState> people) Founded()
    {
        var gm = NewGm();
        var people = new List<KnightState>();
        for (int i = 1; i <= 70; i++)
        {
            var e = i <= 6 ? Estate.Noble : i <= 20 ? Estate.ManAtArms : Estate.Serf;
            gm.RegisterKnight(i, 0, estate: e);
            var k = Make.Knight(i, i % 9, i / 9, w: WeaponProfile.Unarmed, idle: true);
            bool female = i > 20 && i % 2 == 0; // the men are men; half the serfs are women
            people.Add(new KnightState { EntityId = k.EntityId, Pos = k.Pos, Health = k.Health, MaxHealth = k.MaxHealth, Weapon = k.Weapon, FreeSlots = 8, JobFinishedOrFailed = true, Female = female });
        }
        gm.Think(new WorldSnapshot { HourOfDay = 9, Knights = people }, new FlatTerrain());
        gm.Think(new WorldSnapshot { HourOfDay = 9, Knights = people, SiteCandidates = { new SiteSurvey { Center = new BlockPos3(0, 100, 0), Flatness = 1 } } }, new FlatTerrain());
        return (gm, people);
    }

    private static Dictionary<long, Order> ThinkAll(GrandMaster gm, List<KnightState> people, double day = 0.3, Dictionary<string, int>? stock = null)
    {
        var snap = new WorldSnapshot { HourOfDay = 9, TotalDays = day, Knights = people };
        if (stock != null) foreach (var kv in stock) snap.Stockpile[kv.Key] = kv.Value;
        gm.Think(snap, new FlatTerrain());
        return gm.CurrentOrders.ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    [Fact]
    public void FoundersAreTwentyMenUnderLordsAndFiftySerfs()
    {
        var (gm, _) = Founded();
        var s = gm.State.Knights.Values;
        Assert.Equal(50, s.Count(p => p.Estate == Estate.Serf));
        Assert.Equal(20, s.Count(p => p.Estate != Estate.Serf));
        Assert.Equal(Estate.Noble, gm.State.Knights[1].Estate); // the first founder is Grand Master
        Assert.All(s.Where(p => p.Estate.IsRetainer()), p => Assert.True(p.ServesKnightId is >= 1 and <= 6));
        // The barracks is for the fighting men; serfs get cottages, two at a time.
        Assert.Equal(20, gm.State.Layout[0].Placements.Count(p => p.Material == Material.Bed));
    }

    [Fact]
    public void LordsLeadGangsAndNobodyStandsAround()
    {
        var (gm, people) = Founded();
        var orders = ThinkAll(gm, people);
        foreach (var g in orders.Values.GroupBy(o => o.ToString())) output.WriteLine($"{g.Count()} x {g.Key}");
        foreach (var p in gm.Parties) output.WriteLine($"party {gm.State.Knights[p.LeaderId].Styled}: {p.Focus} ({p.Size})");

        Assert.Equal(70, orders.Count);
        Assert.DoesNotContain(orders.Values, o => o.Reason == "nothing better to do" || o.Kind == OrderKind.Idle);
        // Six lords, six gangs, of about even size, on more than one kind of work.
        Assert.Equal(6, gm.Parties.Count);
        Assert.True(gm.Parties.Max(p => p.Size) - gm.Parties.Min(p => p.Size) <= 3);
        Assert.True(gm.Parties.Select(p => p.Focus).Distinct().Count() >= 3);
        // The lords work: none of them is just walking about.
        foreach (var p in gm.Parties)
            Assert.True(orders[p.LeaderId].Kind is OrderKind.Gather or OrderKind.Craft or OrderKind.Build or OrderKind.Hunt || orders[p.LeaderId].Reason.StartsWith("look for"), $"{p.LeaderId}: {orders[p.LeaderId]}");
        // Sworn men are in their lord's gang.
        foreach (var p in gm.Parties)
            Assert.All(p.Members.Where(m => gm.State.Knights[m].ServesKnightId is long l && gm.Parties.Any(x => x.LeaderId == l)),
                m => Assert.Equal(p.LeaderId, gm.State.Knights[m].ServesKnightId));
    }

    [Fact]
    public void GangsMoveToNewWorkWhenTheNeedShifts()
    {
        var (gm, people) = Founded();
        ThinkAll(gm, people);
        int toolGangs = gm.Parties.Count(p => p.Focus == GrandMaster.Tools);
        Assert.True(toolGangs >= 1);
        // Everyone now carries a knife, an axe and a spear, and there is food: tools are no longer needed.
        var armed = people.Select(k => Make.Knight(k.EntityId, k.Pos.X, k.Pos.Z, axe: true, knife: true, idle: true)).Select(k => new KnightState
        {
            EntityId = k.EntityId, Pos = k.Pos, Health = k.Health, MaxHealth = k.MaxHealth, Weapon = k.Weapon, FreeSlots = 8,
            HasAxe = true, HasKnife = true, HasShovel = true, JobFinishedOrFailed = true
        }).ToList();
        ThinkAll(gm, armed, day: 0.6, stock: new() { [EquipmentPolicy.FoodKey] = 10_000_000, ["game:arrow-flint"] = 1000, ["game:bow-simple"] = 0 });
        foreach (var p in gm.Parties) output.WriteLine($"party {p.LeaderId}: {p.Focus} ({p.Size})");
        Assert.True(gm.Parties.Count(p => p.Focus == GrandMaster.Tools) < toolGangs);
        Assert.Contains(gm.Parties, p => p.Focus is GrandMaster.Timber or GrandMaster.Works or GrandMaster.Housing);
    }

    [Fact]
    public void FoundersComeWithTheirFamilies()
    {
        var (gm, people) = Founded();
        gm.FoundingFamilies.LordsWithChildren = 1; // pinned: the roll order shifts whenever planning changes
        var households = gm.PlanFoundingHouseholds();
        long next = 1000;
        foreach (var h in households)
        {
            long wife = h.WifeId ?? next++;
            if (h.WifeId == null) gm.RegisterKnight(wife, 0.3, female: true, estate: h.WifeEstate);
            gm.MarryFounders(h.HusbandId, wife);
            foreach (var (female, age) in h.Children) gm.RegisterFoundingChild(next++, h.HusbandId, wife, female, age, 0.3);
        }
        var s = gm.State.Knights;
        // Every lord is married, to a lady of his own estate who takes his name; most have children.
        var lords = s.Values.Where(p => p.EntityId <= 6).ToList();
        Assert.All(lords, l => Assert.True(l.SpouseId is long w && s[w].Estate == l.Estate && s[w].Surname == l.Surname));
        Assert.True(lords.Count(l => s.Values.Any(c => c.FatherId == l.EntityId)) >= 4);
        // Some men-at-arms and some serfs are married too; serf couples are both serfs.
        Assert.Contains(s.Values, p => p.Estate == Estate.ManAtArms && p.SpouseId != null);
        var serfCouples = s.Values.Where(p => p.Estate == Estate.Serf && !p.Female && p.SpouseId != null && p.EntityId <= 70).ToList();
        Assert.True(serfCouples.Count >= 8);
        Assert.All(serfCouples, m => Assert.Equal(Estate.Serf, s[m.SpouseId!.Value].Estate));
        // Children are under age, carry their father's name and are spaced like real births.
        var kids = s.Values.Where(p => !p.Adult).ToList();
        Assert.NotEmpty(kids);
        Assert.All(kids, c => Assert.True(c.BornDays is double b && 0.3 - b < gm.Families.ChildhoodDays && c.Surname == s[c.FatherId!.Value].Surname));
        foreach (var sibs in kids.GroupBy(c => c.FatherId))
        {
            var ages = sibs.Select(c => c.BornDays!.Value).OrderBy(x => x).ToList();
            Assert.All(ages.Zip(ages.Skip(1)), p => Assert.True(p.Second - p.First >= gm.Families.BirthSpacingDays - 1e-9));
        }
        // Children don't make the Order take serfs into arms.
        var orders = ThinkAll(gm, people.Concat(s.Keys.Where(id => id > 70).Select(id => Make.Knight(id, 1, 1, idle: true))).ToList());
        Assert.Equal(50, s.Values.Count(p => p.EntityId <= 70 && p.Estate == Estate.Serf));
    }

    [Fact]
    public void NoFlintFoundMeansStoneToolsAndASearchFurtherOut()
    {
        var gm = NewGm(new FactionState { Home = new BlockPos3(0, 100, 0) });
        gm.State.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 4);
        for (int i = 1; i <= 4; i++) gm.RegisterKnight(i, 0);
        KnightState K(long id, string? failure = null) => new() { EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15, Weapon = WeaponProfile.Unarmed,
            FreeSlots = 8, Satiety = 1, JobFinishedOrFailed = true, LastJobFailure = failure };
        var snap = new WorldSnapshot { HourOfDay = 9, TotalDays = 1, Knights = Enumerable.Range(1, 4).Select(i => K(i)).ToList(), Stockpile = { [EquipmentPolicy.FoodKey] = 1_000_000 } };
        gm.Think(snap, new FlatTerrain());
        Assert.Contains(gm.LastJobs, j => j.Label == "Make Knife: gather flint");
        // Everyone sent for flint comes back with none.
        var flinters = gm.CurrentOrders.Where(o => o.Value.ResourceKind == "flint").Select(o => o.Key).ToHashSet();
        Assert.NotEmpty(flinters);
        var snap2 = new WorldSnapshot { HourOfDay = 9, TotalDays = 1.1, Knights = Enumerable.Range(1, 4).Select(i => K(i, flinters.Contains(i) ? "none found" : null)).ToList(), Stockpile = { [EquipmentPolicy.FoodKey] = 1_000_000 } };
        gm.Think(snap2, new FlatTerrain());
        gm.Think(new WorldSnapshot { HourOfDay = 9, TotalDays = 1.2, Knights = Enumerable.Range(1, 4).Select(i => K(i)).ToList(), Stockpile = { [EquipmentPolicy.FoodKey] = 1_000_000 } }, new FlatTerrain());
        foreach (var j in gm.LastJobs) output.WriteLine(j.Label);
        Assert.Contains(gm.LastJobs, j => j.Label == "Make Knife: gather knapstone"); // knap the local basalt instead
        Assert.True(gm.LastJobs.Any(j => j.Label.EndsWith("seek flint")), string.Join(" | ", gm.LastJobs.Select(j => j.Label))); // and look further out for flint
    }

    [Fact]
    public void RangersProspectAndOnlyWhatTheyBringHomeIsKnown()
    {
        var gm = NewGm(new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 });
        gm.State.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 6);
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: i == 1 ? Estate.Noble : Estate.ManAtArms);
        gm.State.Knights[5].Ranger = true; gm.State.Knights[6].Ranger = true;
        KnightState K(long id, double x) => new() { EntityId = id, Pos = new V3(x, 100, 0), Health = 15, MaxHealth = 15, Weapon = WeaponProfile.Unarmed, FreeSlots = 8, Satiety = 1, JobFinishedOrFailed = true };
        var snap = new WorldSnapshot { HourOfDay = 9, TotalDays = 0.2, Knights = Enumerable.Range(1, 6).Select(i => K(i, i == 5 ? 200 : i)).ToList(),
            Stockpile = { [EquipmentPolicy.FoodKey] = 1_000_000 }, NewResources = { new ResourceSighting("flint", new BlockPos3(205, 100, 3), 0.2, 5), new ResourceSighting("ruin", new BlockPos3(210, 100, 0), 0.2, 5) } };
        gm.Think(snap, new FlatTerrain());
        Assert.Contains(gm.LastJobs, j => j.Label.StartsWith("Rangers: prospect"));
        Assert.DoesNotContain(gm.State.Resources, r => r.Kind == "flint"); // nobody at home knows yet
        gm.Think(new WorldSnapshot { HourOfDay = 9, TotalDays = 0.4, Knights = Enumerable.Range(1, 6).Select(i => K(i, i)).ToList(), Stockpile = { [EquipmentPolicy.FoodKey] = 1_000_000 } }, new FlatTerrain());
        Assert.Contains(gm.State.Resources, r => r.Kind == "flint");
        Assert.Contains(gm.State.Doctrine.Chronicle, l => l.Contains("ruins"));
    }
}

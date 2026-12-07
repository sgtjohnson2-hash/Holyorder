using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Learning;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

public class FaithTests
{
    private static (GrandMaster gm, FactionState s) Order(int n = 10, int stage = 3)
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = stage;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(9));
        for (int i = 1; i <= n; i++) gm.RegisterKnight(i, 0);
        return (gm, s);
    }

    private static ThinkResult Tick(GrandMaster gm, double day, double hour, double sec, int doy = 20) => gm.Think(new WorldSnapshot
    {
        TotalDays = day, DayOfYear = doy, HourOfDay = hour, RealSeconds = sec, HomeChestExists = true,
        Knights = gm.State.Knights.Keys.Select(id => Make.Knight(id, id, axe: true, knife: true)).ToList(),
        Stockpile = { [EquipmentPolicy.FoodKey] = 1_000_000 }, ChestStock = { ["game:spear-generic-flint"] = 2 }
    }, new FlatTerrain());

    [Fact]
    public void TheCalendarHasFeastsFastsAndVigilsAndTheFoundingDay()
    {
        Assert.Equal("Feast", GrandMaster.HolyDayOn(1, 1, 9, 4, 4)!.Kind);
        Assert.Equal("Fast", GrandMaster.HolyDayOn(3, 5, 9, 4, 4)!.Kind);
        Assert.Equal("Vigil", GrandMaster.HolyDayOn(11, 1, 9, 4, 4)!.Kind);
        Assert.Equal("Feast of the First Banner", GrandMaster.HolyDayOn(4, 4, 9, 4, 4)!.Name);
        Assert.Null(GrandMaster.HolyDayOn(2, 2, 9, 4, 4));
    }

    [Fact]
    public void ANewKnightIsDubbedBeforeTheOrderWithTheOathSpoken()
    {
        var (gm, s) = Order();
        foreach (var p in s.Knights.Values.Where(p => p.EntityId > 2)) p.Estate = Estate.Squire;
        var sq = s.Knights[5]; sq.EstateSinceDays = 0; sq.BattlesSurvived = 3; sq.ServesKnightId = 1;
        Tick(gm, 5, 8, 0); // promotions happen; the dubbing goes on the calendar for 10:00
        Assert.Equal(Estate.Knight, sq.Estate);
        var dub = Assert.Single(s.Ceremonies, c => c.Kind == "Dubbing");
        var speech = new List<string>();
        for (int t = 0; t < 12; t++)
        {
            var r = Tick(gm, 5 + 10.0 / 24 + t * 0.001, 10 + t * 0.02, 100 + t * 9);
            speech.AddRange(r.Speech.Select(l => l.Text));
            if (t == 1) Assert.Contains(gm.CurrentOrders.Values, o => o.Reason.StartsWith("attend the dubbing"));
        }
        Assert.Contains(speech, l => l.Contains("Kneel"));
        Assert.Contains(speech, l => l.Contains("I swear it"));
        Tick(gm, 5.5, 13, 500);
        Assert.DoesNotContain(s.Ceremonies, c => c.Kind == "Dubbing");
    }

    [Fact]
    public void ThePiousAreOrdainedAndClergyNeitherFightNorMarry()
    {
        var (gm, s) = Order();
        foreach (var p in s.Knights.Values.Where(p => p.EntityId > 2)) { p.Estate = Estate.Serf; p.Traits.Piety = 0.3; }
        s.Knights[7].Traits.Piety = 0.95;
        Tick(gm, 5, 9, 0);
        Assert.Equal(ClergyRank.Acolyte, s.Knights[7].Clergy);
        Assert.False(s.Knights[7].IsFighter);
        Assert.False(Family.CanMarry(s.Knights[7], 1));
        Tick(gm, 8.2, 9, 10); // three days on: ordination is scheduled
        Assert.Contains(s.Ceremonies, c => c.Kind == "Ordination" && c.Principals.Contains(7));
    }

    [Fact]
    public void OnAHolyDayNobodyLaboursAndTheFeastFeedsThemAtEmbers()
    {
        var (gm, s) = Order();
        // Day of year 0 = month 1 day 1 = Kindling Day.
        var r = Tick(gm, 5, 9, 0, doy: 0);
        Assert.DoesNotContain(r.Orders.Values, o => o.Kind is OrderKind.Build or OrderKind.Gather);
        var feast = Tick(gm, 5.75, 18.1, 50, doy: 0);
        Assert.NotEmpty(feast.Feast);
    }

    [Fact]
    public void FriendsAndGrudgesComeFromSharedLifeAndEpithetsFromRenown()
    {
        var m = new Dictionary<long, KnightProfile> { [1] = new() { EntityId = 1, Name = "Hugh Varne", Surname = "Varne" }, [2] = new() { EntityId = 2, Name = "Odo Fenn", Surname = "Fenn" } };
        Social.Bond(m, 1, 2, 40);
        Assert.Equal(40, m[2].BondWith(1));
        m[1].Renown = 30; m[1].Kills = 15;
        Social.GrantEpithets(m.Values, new Rng(1), new Doctrine());
        Assert.NotNull(m[1].Epithet);
        m[1].Estate = Estate.Knight;
        Assert.EndsWith(m[1].Epithet!, m[1].Styled); // "Sir Hugh Varne the Bold"
        Assert.Null(m[2].Epithet);
    }
}

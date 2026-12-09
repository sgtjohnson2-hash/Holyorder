using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

[Collection("Static heraldry")]
public class FiefTests
{
    private static (GrandMaster gm, FactionState state) Order(int n = 14)
    {
        var state = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        state.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        state.CompletedStage = 3;
        var gm = new GrandMaster(state, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= n; i++) gm.RegisterKnight(i, 0, female: false);
        foreach (var p in state.Knights.Values) p.Estate = p.EntityId <= 4 ? Estate.Knight : p.EntityId <= 10 ? Estate.ManAtArms : Estate.Serf;
        state.Knights[3].BattlesSurvived = 6; // the most deserving landless knight
        return (gm, state);
    }

    private static List<KnightState> Alive(FactionState s) => s.Knights.Keys.Select(id => new KnightState
    {
        EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15, FreeSlots = 8, JobFinishedOrFailed = true, Satiety = 1,
        HasAxe = true, HasPickaxe = true, HasShovel = true, HasKnife = true,
        Weapon = new WeaponProfile(WeaponClass.Polearm, "game:spear-generic-flint", 4, 3, 0, 1.0f, false, 0)
    }).ToList();

    private static ThinkResult Tick(GrandMaster gm, FactionState s, double day, int tick, List<DeathReport>? deaths = null) =>
        gm.Think(new WorldSnapshot
        {
            TotalDays = day, HourOfDay = 10, RealSeconds = tick, Knights = Alive(s), HomeChestExists = true, Deaths = deaths ?? new(),
            Stockpile = new() { ["game:log-placed-oak-ud"] = 200, [EquipmentPolicy.FoodKey] = 1_000_000 }, ChestStock = new()
        }, new FlatTerrain());

    [Fact]
    public void AKnightIsGrantedAFiefAndRidesOutWithHisHousehold()
    {
        var (gm, s) = Order();
        ThinkResult r = null!;
        for (int t = 0; t < 3; t++) r = Tick(gm, s, 5 + t * 0.01, t);
        var fief = Assert.Single(s.Fiefs);
        var lord = s.Knights[fief.LordId!.Value];
        Assert.NotEqual(Office.Marshal, lord.Office); // office holders stay at the motherhouse
        Assert.Equal(Estate.Noble, lord.Estate);
        Assert.Equal("Lord of " + fief.Name, lord.Title);
        Assert.True(s.Houses.ContainsKey(lord.Surname));
        Assert.False(string.IsNullOrEmpty(s.Houses[lord.Surname].Arms));
        Assert.Equal(new[] { "Camp", "Ringwork", "Motte", "Hall" }, fief.Layout.Select(l => l.Name));
        double dist = fief.Center.Center.HorizontalDistanceTo(new V3(0, 100, 0));
        Assert.InRange(dist, 60, 120);

        var household = s.Knights.Values.Where(p => p.FiefName == fief.Name).ToList();
        Assert.Contains(household, p => p.Estate == Estate.Serf);
        Assert.Contains(household, p => p.Estate is Estate.ManAtArms or Estate.Sergeant or Estate.Squire);
        // His people work at the fief; the motherhouse's people stay home.
        foreach (var (id, o) in r.Orders.Where(kv => s.Knights[kv.Key].FiefName == fief.Name && kv.Value.Target is V3))
            Assert.True(o.Target!.Value.HorizontalDistanceTo(fief.Center.Center) < o.Target.Value.HorizontalDistanceTo(new V3(0, 100, 0)) || o.Kind == OrderKind.MoveTo,
                $"{id} {o.Kind} {o.Reason} at {o.Target}");
        Assert.DoesNotContain(r.Orders, kv => s.Knights[kv.Key].FiefName == null && kv.Value.Reason.Contains(fief.Name));
        // Only one grant at a time, and two lords stay home.
        Assert.True(s.Knights.Values.Count(p => p.Estate.IsLord() && p.FiefName == null) >= 2);
    }

    [Fact]
    public void TheFiefPassesToTheEldestSonAndIsHeldForAChild()
    {
        var (gm, s) = Order();
        for (int t = 0; t < 3; t++) Tick(gm, s, 5 + t * 0.01, t);
        var fief = s.Fiefs[0];
        long l = fief.LordId!.Value;
        // The lord has an adult son (11, a serf of his fief) and the house passes with the fief.
        s.Knights[11].FatherId = l; s.Knights[11].Surname = s.Knights[l].Surname; s.Knights[11].BornDays = 1; s.Knights[11].FiefName = fief.Name;
        Tick(gm, s, 6, 10, new List<DeathReport> { new(l, V3.Zero, null, null, "orc") });
        Assert.Equal(11, fief.LordId);
        Assert.Equal(Estate.Noble, s.Knights[11].Estate);
        Assert.Equal(11, s.Houses[s.Knights[11].Surname].HeadId);

        // Now he dies leaving only a child: the fief is held for the child.
        s.Knights[12].FatherId = 11; s.Knights[12].Adult = false; s.Knights[12].BornDays = 5.5;
        Tick(gm, s, 6.5, 11, new List<DeathReport> { new(11, V3.Zero, null, null, "orc") });
        Assert.Null(fief.LordId);
        Assert.Equal(12, fief.MinorHeirId);
        s.Knights[12].Adult = true;
        Tick(gm, s, 7, 12);
        Assert.Equal(12, fief.LordId);
    }

    [Fact]
    public void ArmsFollowTheRuleOfTinctureAndAreUnique()
    {
        var rng = new Rng(3);
        var taken = new List<string>();
        for (int i = 0; i < 30; i++) taken.Add(Heraldry.NewArms(rng, taken));
        Assert.Equal(taken.Count, taken.Distinct().Count());
        Assert.DoesNotContain("Sable, a sun in splendour Or", taken);
    }

    [Fact]
    public void HousesTakeArmsFromTheRollAndFlyTheirBannerAtTheirSeat()
    {
        var old = Heraldry.Roll;
        try
        {
            Heraldry.Roll = new() { new("vert-tower-chevron-argent", "Vert, a tower between a chevron Argent"), new("sable-bells-plain-or", "Sable, three bells Or") };
            var (gm, s) = Order();
            for (int t = 0; t < 3; t++) Tick(gm, s, 5 + t * 0.01, t);
            var fief = Assert.Single(s.Fiefs);
            var arms = s.Houses[fief.House].Arms;
            var code = Heraldry.CodeOf(arms);
            Assert.NotNull(code);
            var banner = Assert.Single(fief.Layout.SelectMany(l => l.Placements), p => p.Material == Material.Banner);
            Assert.Equal("house:" + code, banner.Tag);
            Assert.Equal(1, fief.Layout.FindIndex(l => l.Placements.Contains(banner))); // raised with the ringwork

            // An old house with free arms is confirmed in roll arms; one already on the roll keeps its own.
            var houses = new List<NobleHouse> { new() { Surname = "A", Arms = "Gules, a key Or" }, new() { Surname = "B", Arms = "Sable, three bells Or" } };
            Assert.Equal(1, Heraldry.Confirm(houses, new Rng(1)));
            Assert.Equal("Vert, a tower between a chevron Argent", houses[0].Arms);
            Assert.Equal("Sable, three bells Or", houses[1].Arms);
        }
        finally { Heraldry.Roll = old; }
    }
}

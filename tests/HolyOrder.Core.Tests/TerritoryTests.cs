using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

public class TerritoryTests
{
    private static (GrandMaster gm, FactionState state) Order(int stage = 2)
    {
        var state = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        state.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        state.CompletedStage = stage;
        var gm = new GrandMaster(state, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0);
        return (gm, state);
    }

    private static List<KnightState> Knights(int n = 6) => Enumerable.Range(1, n).Select(i => new KnightState
    {
        EntityId = i, Pos = new V3(i, 100, 0), Health = 15, MaxHealth = 15, FreeSlots = 8, JobFinishedOrFailed = true, Satiety = 1,
        HasAxe = true, HasKnife = true, Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1, false, 0)
    }).ToList();

    private static Sighting Player(string name, double x, double z) => new() { EntityId = 500, Code = "game:player", PlayerName = name, Pos = new V3(x, 100, z), Health = 15, MaxHealth = 15, GroupKey = "player:" + name };

    private static ThinkResult Tick(GrandMaster gm, double day, double sec, List<Sighting> seen, Dictionary<string, V3>? camps = null) =>
        gm.Think(new WorldSnapshot
        {
            TotalDays = day, HourOfDay = 10, RealSeconds = sec, Knights = Knights(), Sightings = seen, HomeChestExists = true, PlayerCamps = camps ?? new(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000, ["game:chest-east"] = 2 }, ChestStock = new()
        }, new FlatTerrain());

    [Fact]
    public void TheLandsGrowWithTheCastleAndIncludeFiefs()
    {
        var (gm, s) = Order(stage: 0);
        double r0 = gm.Territory()[0].Radius;
        s.CompletedStage = 4;
        Assert.True(gm.Territory()[0].Radius > r0);
        s.Fiefs.Add(new Fief { Name = "Greyfen", Center = new BlockPos3(90, 100, 0), CompletedStage = 1 });
        Assert.Equal("Greyfen", gm.ClaimAt(new V3(95, 100, 0))!.Value.Name);
        Assert.Null(gm.ClaimAt(new V3(500, 100, 0)));
    }

    [Fact]
    public void PayingTheTitheMakesAPlayerAProtectedFriendAndTakingItBackUndoesIt()
    {
        var (gm, s) = Order();
        gm.CreditTithe("Wanderer", 20, 10);
        Assert.InRange(s.Subjects["Wanderer"].PaidUntilDays, 18.9, 19.1); // 20 buys 9 days
        var p = Player("Wanderer", 30, 0);
        Tick(gm, 10, 0, new List<Sighting> { p });
        Assert.Equal(Stance.Tolerated, p.Stance);
        gm.CreditTithe("Wanderer", -20, 10.5);
        var p2 = Player("Wanderer", 30, 0);
        Tick(gm, 10.5, 1, new List<Sighting> { p2 });
        Assert.Equal(Stance.Suspect, p2.Stance);
    }

    [Fact]
    public void NonPayersAreToldOnEntryWarnedAfterGraceAndNotAttacked()
    {
        var (gm, s) = Order();
        var r = Tick(gm, 10, 0, new List<Sighting> { Player("Freeloader", 30, 0) });
        Assert.Contains(r.Notices, n => n.PlayerName == "Freeloader" && n.Text.Contains("tithe"));
        r = Tick(gm, 13, 500, new List<Sighting> { Player("Freeloader", 25, 0) });
        Assert.Contains(r.Speech, l => l.Text.Contains("Pay the tithe or be gone"));
        Assert.DoesNotContain(r.Orders.Values, o => o.Kind == OrderKind.Fight); // 30 blocks out, outside the walls: not attacked
    }

    [Fact]
    public void KnightsRideToTheAidOfASubjectAttackedInTheLands()
    {
        var (gm, s) = Order();
        gm.CreditTithe("Farmer", 40, 10);
        var orc = Make.Orc(900, 70, 5, targeting: 500); orc.Stance = Stance.Unclean;
        // His camp is 70 blocks out, inside the lands (radius 72 at stage 2); orcs at it, beyond the knights' sight radius.
        var r = Tick(gm, 10.1, 0, new List<Sighting> { Player("Farmer", 70, 0), orc }, new() { ["Farmer"] = new V3(70, 100, 0) });
        Assert.Contains(r.Orders.Values, o => o.Reason.StartsWith("to the aid of Farmer") || o.Kind == OrderKind.Fight);
    }
}

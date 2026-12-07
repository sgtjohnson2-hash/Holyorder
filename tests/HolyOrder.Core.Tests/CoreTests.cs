using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Economy;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Learning;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

public class RelationsTests
{
    [Theory]
    [InlineData("*log-*", "game:log-placed-oak-ud", true)]
    [InlineData("game:log-*", "game:log-placed-oak-ud", true)]
    [InlineData("game:log-*", "game:plank-oak", false)]
    [InlineData("*orc*", "orcmod:orc-warrior", true)]
    public void GlobMatches(string pattern, string value, bool expected) => Assert.Equal(expected, Glob.Match(pattern, value));

    [Fact]
    public void XenophobicClassification()
    {
        var r = new Relations();
        Assert.Equal(Stance.Unclean, r.Classify("orcmod:orc-warrior", null, false));
        Assert.Equal(Stance.Unclean, r.Classify("game:drifter-normal", null, false));
        Assert.Equal(Stance.Prey, r.Classify("game:chicken-hen", null, false));
        Assert.Equal(Stance.Suspect, r.Classify("game:player", "McFizz", false));
        Assert.Equal(Stance.Brother, r.Classify("holyorder:knight-male", null, true));
        Assert.Equal("orc", Relations.GroupKeyFor("orcmod:orc-warrior", null));
        Assert.Equal("player:McFizz", Relations.GroupKeyFor("game:player", "McFizz"));
    }
}

public class FormationTests
{
    [Theory]
    [InlineData(Formation.Line, 7)]
    [InlineData(Formation.Wedge, 10)]
    [InlineData(Formation.Schiltron, 8)]
    [InlineData(Formation.Skirmish, 5)]
    [InlineData(Formation.Column, 6)]
    [InlineData(Formation.HoldGate, 9)]
    public void EveryKnightGetsASlot(Formation f, int n)
    {
        var slots = FormationGeometry.Slots(f, n, rangedCount: 2);
        Assert.Equal(n, slots.Count);
        // no two slots on top of each other
        for (int i = 0; i < slots.Count; i++)
            for (int j = i + 1; j < slots.Count; j++)
                Assert.True(slots[i].Offset.DistanceTo(slots[j].Offset) > 0.5, $"{f}: slots {i} and {j} overlap");
    }

    [Fact]
    public void WoundedAndArchersGoToTheBack()
    {
        var bow = new WeaponProfile(WeaponClass.Ranged, "game:bow-simple", 3, 1, 20, 1.2f, true, 10);
        var knights = new List<KnightState>
        {
            Make.Knight(1), Make.Knight(2), Make.Knight(3, hp: 3), Make.Knight(4, w: bow)
        };
        var slots = FormationGeometry.Slots(Formation.Line, 4, rangedCount: 1);
        var a = FormationGeometry.Assign(knights, slots);
        Assert.True(a[1].FrontRank);
        Assert.False(a[3].FrontRank);
        Assert.False(a[4].FrontRank);
    }

    [Fact]
    public void LocalToWorldRespectsFacing()
    {
        var w = FormationGeometry.ToWorld(new V3(10, 0, 10), new V3(1, 0, 0), new V3(0, 0, 2));
        Assert.Equal(12, w.X, 3);
        Assert.Equal(10, w.Z, 3);
    }
}

public class PlannerTests
{
    private static readonly string[] Methods = { "grid", "knap" };

    [Fact]
    public void PlansAxeFromNothing()
    {
        var p = new RecipePlanner(new FakeRecipeBook(), Methods);
        var plan = p.Plan("game:axe-felling-flint", 1, new Dictionary<string, int>());
        Assert.NotNull(plan);
        Assert.Contains(plan!, s => s is GatherStep { Kind: "flint", Quantity: 1 });
        Assert.Contains(plan!, s => s is GatherStep { Kind: "sticks", Quantity: 1 });
        var crafts = plan!.OfType<CraftStep>().Select(c => c.Recipe.Id).ToList();
        Assert.Equal(new[] { "knap-axehead", "grid-axe" }, crafts);
    }

    [Fact]
    public void UsesStockpileFirst()
    {
        var p = new RecipePlanner(new FakeRecipeBook(), Methods);
        var plan = p.Plan("game:spear-generic-flint", 1, new Dictionary<string, int> { ["game:spearhead-flint"] = 1, ["game:stick"] = 5 });
        Assert.NotNull(plan);
        Assert.DoesNotContain(plan!, s => s is GatherStep);
        Assert.Single(plan!.OfType<CraftStep>());
    }

    [Fact]
    public void RefusesUnsupportedMethodsInsteadOfCheating()
    {
        var p = new RecipePlanner(new FakeRecipeBook(), Methods); // no "smith"
        Assert.Null(p.Plan("game:blade-longsword-copper", 1, new Dictionary<string, int>()));
    }

    [Fact]
    public void ToolsAreNotConsumed()
    {
        var p = new RecipePlanner(new FakeRecipeBook(), Methods);
        var plan = p.Plan("game:plank-oak", 8, new Dictionary<string, int> { ["game:axe-felling-flint"] = 1 });
        Assert.NotNull(plan);
        Assert.Contains(plan!, s => s is GatherStep { Kind: "wood", Quantity: 2 });
        Assert.DoesNotContain(plan!, s => s is GatherStep { Kind: "flint" });
    }
}

public class CastleTests
{
    [Fact]
    public void LayoutHasAllStagesAndAGate()
    {
        var stages = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 6);
        Assert.Equal(CastlePlanner.StageNames.Length, stages.Count);
        Assert.Contains(stages[0].Placements, p => p.Material == Material.Chest);
        // The palisade leaves a gap where the gate faces (+Z).
        var palisade = stages[1].Placements;
        Assert.DoesNotContain(palisade, p => p.Pos.X == 0 && p.Pos.Z == 10);
        Assert.Contains(palisade, p => p.Pos.X == 0 && p.Pos.Z == -10);
        // No duplicate positions inside one stage.
        foreach (var s in stages)
            Assert.Equal(s.Placements.Count, s.Placements.Select(p => p.Pos).Distinct().Count());
    }

    [Fact]
    public void LearnedWeightsChangeSiteChoice()
    {
        var flatLow = new SiteSurvey { Center = new BlockPos3(0, 100, 0), Flatness = 1, RelativeElevation = 0, WaterDistance = 10 };
        var hill = new SiteSurvey { Center = new BlockPos3(50, 110, 0), Flatness = 0.7, RelativeElevation = 2, WaterDistance = 10 };
        var d = new Doctrine();
        Assert.Equal(flatLow, CastlePlanner.ChooseSite(new[] { flatLow, hill }, d));
        for (int i = 0; i < 20; i++) d.LearnFromRaidOnHome("orc", 1); // raided again and again on the flat
        Assert.Equal(hill, CastlePlanner.ChooseSite(new[] { flatLow, hill }, d));
    }
}

public class DoctrineTests
{
    [Fact]
    public void RepeatedFailureMovesThePlanChoice()
    {
        var d = new Doctrine();
        var rng = new Rng(1);
        string ctx = Doctrine.ContextKey("orc", 1.0, 0, false);
        // The Order keeps losing with LineAdvance and winning with Schiltron.
        for (int i = 0; i < 30; i++)
        {
            d.LearnFromBattle(new BattleOutcome { ContextKey = ctx, EnemyGroup = "orc", Plan = BattlePlan.LineAdvance, Won = false, OurFighters = 5, OurDeaths = 3, EnemyFighters = 5, EnemyDeaths = 0 });
            d.LearnFromBattle(new BattleOutcome { ContextKey = ctx, EnemyGroup = "orc", Plan = BattlePlan.Schiltron, Won = true, OurFighters = 5, OurDeaths = 0, EnemyFighters = 5, EnemyDeaths = 4 });
        }
        int schiltron = 0;
        for (int i = 0; i < 200; i++)
            if (d.ChoosePlan(rng, ctx, 1.0, 0, false, false) == BattlePlan.Schiltron) schiltron++;
        Assert.True(schiltron > 140, $"chose schiltron {schiltron}/200");
    }

    [Fact]
    public void UnderestimatedEnemyGetsMoreRespect()
    {
        var d = new Doctrine();
        d.LearnFromBattle(new BattleOutcome { ContextKey = "orc|even|melee|field", EnemyGroup = "orc", Plan = BattlePlan.LineHold, Won = false, WeInitiated = true,
            OurFighters = 4, OurDeaths = 2, EnemyFighters = 4, DamageTaken = 60, PredictedDamageTaken = 20 });
        Assert.True(d.ThreatOf("orc") > 1.2);
        Assert.True(d.EngageRatio > 1.1);
        Assert.True(d.RetreatHealth > 0.35);
    }

    [Fact]
    public void DangerFades()
    {
        var m = new DangerMap();
        m.Add(new V3(5, 0, 5), 2, 0);
        Assert.True(m.At(new V3(5, 0, 5), 0) >= 2);
        Assert.True(m.At(new V3(5, 0, 5), 24) < 0.6);
        Assert.True(m.At(new V3(20, 0, 5), 0) > 0); // neighbouring cell feels some of it
    }
}

public class BattleTests
{
    private static readonly Dictionary<long, KnightProfile> NoProfiles = new();

    [Fact]
    public void AvoidsBadOddsWhenNotAttacked()
    {
        var bc = new BattleCommander(new Rng(3));
        var snap = new WorldSnapshot
        {
            Knights = { Make.Knight(1), Make.Knight(2) },
            Sightings = Enumerable.Range(0, 8).Select(i => Make.Orc(100 + i, 25 + i, 0)).ToList()
        };
        foreach (var s in snap.Sightings) s.Stance = Stance.Unclean;
        var orders = bc.Tick(snap, NoProfiles, new Doctrine(), null, false, null, _ => { });
        Assert.All(orders.Values, o => Assert.Equal(CombatStance.FallBack, o.Combat!.Stance));
    }

    [Fact]
    public void FightsWhenAttackedAndFocusesAttackers()
    {
        var bc = new BattleCommander(new Rng(3));
        var snap = new WorldSnapshot
        {
            Knights = { Make.Knight(1), Make.Knight(2), Make.Knight(3) },
            Sightings = { Make.Orc(100, 1.5, 0, targeting: 1), Make.Orc(101, 3, 1) }
        };
        foreach (var s in snap.Sightings) s.Stance = Stance.Unclean;
        var orders = bc.Tick(snap, NoProfiles, new Doctrine(), null, false, null, _ => { });
        Assert.Equal(3, orders.Count);
        Assert.Contains(orders.Values, o => o.Combat!.Stance == CombatStance.Engage && o.Combat.TargetId == 100);
    }

    [Fact]
    public void BattleEndsAndIsLearnedFrom()
    {
        var bc = new BattleCommander(new Rng(3));
        var d = new Doctrine();
        var first = new WorldSnapshot { RealSeconds = 0, Knights = { Make.Knight(1), Make.Knight(2), Make.Knight(3) }, Sightings = { Make.Orc(100, 2, 0, targeting: 1) } };
        first.Sightings[0].Stance = Stance.Unclean;
        bc.Tick(first, NoProfiles, d, null, false, null, _ => { });
        BattleOutcome? outcome = null;
        var after = new WorldSnapshot { RealSeconds = 30, Knights = { Make.Knight(1), Make.Knight(2), Make.Knight(3) }, Kills = { new KillReport(1, 100, "orc-grunt", "orc") } };
        bc.Tick(after, NoProfiles, d, null, false, null, o => outcome = o);
        // first quiet tick records the kill; battle closes after the quiet period
        var later = new WorldSnapshot { RealSeconds = 60, Knights = after.Knights };
        bc.Tick(later, NoProfiles, d, null, false, null, o => outcome = o);
        Assert.NotNull(outcome);
        Assert.True(outcome!.Won);
        Assert.Equal(1, d.BattlesWon);
    }
}

public class GrandMasterTests
{
    private static GrandMaster NewGm(FactionState? s = null) =>
        new(s ?? new FactionState(), new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(7));

    [Fact]
    public void AsksForSiteSurveyThenFounds()
    {
        var gm = NewGm();
        gm.RegisterKnight(1, 0); gm.RegisterKnight(2, 0);
        var r = gm.Think(new WorldSnapshot { HourOfDay = 10, Knights = { Make.Knight(1), Make.Knight(2) } }, new FlatTerrain());
        Assert.NotNull(r.RequestSiteSurveyAround);
        Assert.Equal(2, r.Orders.Count); // they don't stand around while the land is surveyed

        var r2 = gm.Think(new WorldSnapshot
        {
            HourOfDay = 10, Knights = { Make.Knight(1), Make.Knight(2) },
            SiteCandidates = { new SiteSurvey { Center = new BlockPos3(0, 100, 0), Flatness = 1 } }
        }, new FlatTerrain());
        Assert.NotNull(gm.State.Home);
        Assert.NotEmpty(gm.State.Layout);
    }

    [Fact]
    public void FromNothingTheFirstWorkIsToolsAndFood()
    {
        var gm = NewGm(new FactionState { Home = new BlockPos3(0, 100, 0) });
        gm.State.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 4);
        for (int i = 1; i <= 4; i++) gm.RegisterKnight(i, 0);
        var snap = new WorldSnapshot
        {
            HourOfDay = 9,
            Knights = Enumerable.Range(1, 4).Select(i => Make.Knight(i, w: WeaponProfile.Unarmed)).ToList(),
        };
        var r = gm.Think(snap, new FlatTerrain());
        var kinds = r.Orders.Values.Select(o => o.Kind + ":" + o.ResourceKind).ToList();
        Assert.Contains(r.Orders.Values, o => o.Kind == OrderKind.Gather && o.ResourceKind is "flint" or "sticks");
        Assert.Contains(r.Orders.Values, o => o.Kind is OrderKind.Gather or OrderKind.Hunt && o.ResourceKind is "food" or null);
    }

    [Fact]
    public void WithMaterialsItBuildsThePalisade()
    {
        var gm = NewGm(new FactionState { Home = new BlockPos3(0, 100, 0), CompletedStage = 0 });
        gm.State.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 4);
        for (int i = 1; i <= 3; i++) gm.RegisterKnight(i, 0);
        var snap = new WorldSnapshot
        {
            HourOfDay = 9, HomeChestExists = true,
            Knights = Enumerable.Range(1, 3).Select(i => Make.Knight(i, axe: true, knife: true)).ToList(),
            Stockpile = { ["game:log-placed-oak-ud"] = 200, [EquipmentPolicy.FoodKey] = 100000, ["game:spear-generic-flint"] = 0 }
        };
        var r = gm.Think(snap, new FlatTerrain());
        Assert.Contains(r.Orders.Values, o => o.Kind == OrderKind.Build && o.Placements!.All(p => p.Material == Material.WoodWall));
    }

    [Fact]
    public void NightMeansRestAndAWatch()
    {
        var gm = NewGm(new FactionState { Home = new BlockPos3(0, 100, 0) });
        for (int i = 1; i <= 4; i++) gm.RegisterKnight(i, 0);
        var r = gm.Think(new WorldSnapshot { HourOfDay = 23, Knights = Enumerable.Range(1, 4).Select(i => Make.Knight(i)).ToList() }, new FlatTerrain());
        Assert.Equal(1, r.Orders.Values.Count(o => o.Kind == OrderKind.Patrol));
        Assert.Equal(3, r.Orders.Values.Count(o => o.Kind == OrderKind.Rest));
    }

    [Fact]
    public void WarnsTrespassingPlayers()
    {
        var gm = NewGm(new FactionState { Home = new BlockPos3(0, 100, 0) });
        gm.RegisterKnight(1, 0);
        var r = gm.Think(new WorldSnapshot
        {
            HourOfDay = 12, RealSeconds = 100, Knights = { Make.Knight(1) },
            Sightings = { new Sighting { EntityId = 50, Code = "game:player", PlayerName = "McFizz", Pos = new V3(10, 100, 10), GroupKey = "player:McFizz", Health = 15, MaxHealth = 15 } }
        }, new FlatTerrain());
        Assert.Single(r.Speech);
        Assert.Contains("McFizz", r.Speech[0].Text);
    }
}

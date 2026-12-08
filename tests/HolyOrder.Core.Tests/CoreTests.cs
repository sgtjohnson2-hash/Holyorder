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
    public void OutOfTimeThePlannerStillGathersWhatCanBeGathered()
    {
        var p = new RecipePlanner(new FakeRecipeBook(), Methods) { MaxMillis = 0 };
        var plan = p.Plan("game:stick", 3, new Dictionary<string, int>());
        Assert.NotNull(plan);
        Assert.Contains(plan!, s => s is GatherStep { Kind: "sticks", Quantity: 3 });
        // And the stock still counts first, through the match cache.
        var p2 = new RecipePlanner(new FakeRecipeBook(), Methods);
        var plan2 = p2.Plan("game:axe-felling-flint", 1, new Dictionary<string, int> { ["game:flint"] = 1, ["game:stick"] = 1 });
        Assert.DoesNotContain(plan2!, s => s is GatherStep);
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

    [Fact]
    public void WideRecipeGraphDoesNotHang()
    {
        // Every item can be made 6 ways from 3 others, and everything is also gatherable at a high price:
        // the shape of a big modded registry. The unbounded search froze a live server; with the budget it must answer quickly.
        var book = new WideBook();
        var p = new RecipePlanner(book, Methods);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var plan = p.Plan("game:thing-0", 1, new Dictionary<string, int>());
        Assert.NotNull(plan);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"planner took {sw.ElapsedMilliseconds} ms");
    }

    private sealed class WideBook : IRecipeBook
    {
        private readonly List<RecipeOption> recipes = new();
        public WideBook()
        {
            var rng = new System.Random(1);
            for (int i = 0; i < 60; i++)
                for (int w = 0; w < 6; w++)
                    recipes.Add(new($"r{i}-{w}", $"game:thing-{i}", 1, "grid",
                        Enumerable.Range(0, 3).Select(_ => new Ingredient($"game:thing-{rng.Next(60)}", 1)).ToList()));
        }
        public IEnumerable<RecipeOption> WaysToMake(string matchKey) => recipes.Where(r => r.OutputKey == matchKey);
        public string? GatherKindFor(string matchKey) => "stuff";
        public bool Matches(string matchKey, string itemKey) => matchKey == itemKey;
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
        var bc = new BattleCommander(new Rng(3)) { ResponseOvermatch = double.PositiveInfinity };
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
        var bc = new BattleCommander(new Rng(3)) { ResponseOvermatch = double.PositiveInfinity };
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
        var bc = new BattleCommander(new Rng(3)) { ResponseOvermatch = double.PositiveInfinity };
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
        new(s ?? new FactionState(), new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(7)) { ShelterFirst = false };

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
        Assert.Equal(1, r.Orders.Values.Count(o => o.Kind == OrderKind.Patrol)); // no walls yet: a single night watch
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
        Assert.Single(r.Speech, l => l.Text.Contains("McFizz"));
    }
}

public class SocietyTests
{
    [Fact]
    public void SerfsAreTakenAsSquiresAndEarnTheAccolade()
    {
        var d = new Doctrine();
        var members = new Dictionary<long, KnightProfile>();
        var rng = new Rng(5);
        for (int i = 1; i <= 6; i++) members[i] = KnightProfile.Create(i, rng, 0);
        members[1].Estate = Estate.Knight;
        Society.Update(members, 1, 0, true, new List<string>(), 0, d);
        Assert.Equal(Estate.Noble, members[1].Estate);
        Assert.Equal("Grand Master", members[1].Title);
        var squire = members.Values.Single(m => m.Estate == Estate.Squire);
        Assert.Equal(1, squire.ServesKnightId);

        // Not yet: too green.
        squire.BattlesSurvived = 2;
        Society.Update(members, 1, 0, true, new List<string>(), 1, d);
        Assert.Equal(Estate.Squire, squire.Estate);
        // After enough days and battles, and with arms in the armoury: knighted.
        Society.Update(members, 1, 0, true, new List<string>(), 5, d);
        Assert.Equal(Estate.Knight, squire.Estate);
        Assert.StartsWith("Sir ", squire.Styled);
        Assert.Contains(d.Chronicle, c => c.Contains("rises Sir"));
    }

    [Fact]
    public void NoArmsNoAccolade()
    {
        var d = new Doctrine();
        var members = new Dictionary<long, KnightProfile> { [1] = KnightProfile.Create(1, new Rng(1), 0), [2] = KnightProfile.Create(2, new Rng(2), 0) };
        members[2].Estate = Estate.Squire; members[2].BattlesSurvived = 5;
        Society.Update(members, 1, 0, false, new List<string>(), 10, d);
        Assert.Equal(Estate.Squire, members[2].Estate);
    }

    [Fact]
    public void VeteransBecomeLordsOfHoldings()
    {
        var d = new Doctrine();
        var members = new Dictionary<long, KnightProfile> { [1] = KnightProfile.Create(1, new Rng(1), 0), [2] = KnightProfile.Create(2, new Rng(2), 0) };
        members[2].Estate = Estate.Knight; members[2].BattlesSurvived = 12;
        Society.Update(members, 1, 0, true, new List<string> { "Ashford" }, 10, d);
        Assert.Equal(Estate.Noble, members[2].Estate);
        Assert.Equal("Lord of Ashford", members[2].Title);
    }

    [Fact]
    public void SerfsRunForTheWallsWhileKnightsFight()
    {
        var gm = new GrandMaster(new FactionState { Home = new BlockPos3(0, 100, 0) }, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(7)) { ShelterFirst = false };
        for (int i = 1; i <= 4; i++) gm.RegisterKnight(i, 0);
        gm.State.Knights[3].Estate = Estate.Serf;
        gm.State.Knights[4].Estate = Estate.Serf;
        gm.State.Knights[1].Estate = Estate.Knight;
        gm.State.Knights[2].Estate = Estate.Knight;
        var snap = new WorldSnapshot
        {
            HourOfDay = 12,
            Knights = Enumerable.Range(1, 4).Select(i => Make.Knight(i, x: 20, z: 0)).ToList(),
            Sightings = { Make.Orc(100, 22, 0, targeting: 3) }
        };
        var r = gm.Think(snap, new FlatTerrain());
        Assert.Equal(CombatStance.FallBack, r.Orders[3].Combat!.Stance);
        Assert.Equal(CombatStance.FallBack, r.Orders[4].Combat!.Stance);
        Assert.NotEqual(CombatStance.FallBack, r.Orders[1].Combat!.Stance);
    }
}

public class FarmingTests
{
    [Fact]
    public void RipeFieldsGetReaped()
    {
        var gm = new GrandMaster(new FactionState { Home = new BlockPos3(0, 100, 0), CompletedStage = 5 }, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(7)) { ShelterFirst = false };
        gm.State.Fields = CastlePlanner.Fields(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 4);
        for (int i = 1; i <= 4; i++) gm.RegisterKnight(i, 0);
        foreach (var p in gm.State.Knights.Values) p.Estate = Estate.Serf;
        var snap = new WorldSnapshot
        {
            HourOfDay = 9, DayOfYear = 20, HomeChestExists = true, FieldsRipe = 20,
            Knights = Enumerable.Range(1, 4).Select(i => Make.Knight(i, axe: true, knife: true)).ToList(),
            Stockpile = { [EquipmentPolicy.FoodKey] = 2000 }
        };
        var r = gm.Think(snap, new FlatTerrain());
        Assert.Contains(r.Orders.Values, o => o.Kind == OrderKind.Farm);
        Assert.Equal(3, gm.State.Fields.Count(f => f.Demesne));
        Assert.Single(gm.State.Fields.Where(f => f.IsFallow(0)));
    }
}

public class HistoryTests
{
    [Fact]
    public void CastleGrowsRingworkThenMotteFromTheDitchSpoil()
    {
        var stages = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 6);
        Assert.Equal(new[] { "Camp", "Ringwork", "Motte", "Hall", "Shell keep", "Stone curtain", "Chapel", "Concentric wall" }, stages.Select(s => s.Name));
        int dug = stages[1].Placements.Count(p => p.Material == Material.Ditch);
        int earth = stages[2].Placements.Count(p => p.Material == Material.Earth);
        Assert.True(dug >= earth, $"ditch {dug} should yield enough spoil for the motte {earth}");
        // The motte is stepped: every layer smaller than the one below, so it can be climbed.
        var layers = stages[2].Placements.Where(p => p.Material == Material.Earth).GroupBy(p => p.Pos.Y).OrderBy(g => g.Key).Select(g => g.Count()).ToList();
        Assert.Equal(new[] { 81, 49, 25 }, layers);
    }

    [Fact]
    public void GarrisonRotatesDaily()
    {
        var gm = new GrandMaster(new FactionState { Home = new BlockPos3(0, 100, 0), CompletedStage = 2 }, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(7)) { ShelterFirst = false };
        for (int i = 1; i <= 9; i++) gm.RegisterKnight(i, 0);
        HashSet<long> Guards(double dayTime)
        {
            var r = gm.Think(new WorldSnapshot { TotalDays = dayTime, DayOfYear = 20 + (int)dayTime, HourOfDay = 10, HomeChestExists = true,
                Knights = Enumerable.Range(1, 9).Select(i => Make.Knight(i, axe: true, knife: true)).ToList(),
                Stockpile = { [EquipmentPolicy.FoodKey] = 100000 } }, new FlatTerrain());
            return gm.CurrentOrders.Where(o => o.Value.Reason == "castle-guard duty").Select(o => o.Key).ToHashSet();
        }
        var day1 = Guards(1.5);
        foreach (var id in day1) gm.ReportJobDone(id, gm.CurrentOrders[id]);
        var day2 = Guards(2.5);
        Assert.NotEmpty(day1);
        Assert.NotEmpty(day2);
        Assert.False(day1.SetEquals(day2), "the same men should not stand guard every day");
    }

    [Fact]
    public void NoServileWorkOnTheSabbath()
    {
        var gm = new GrandMaster(new FactionState { Home = new BlockPos3(0, 100, 0) }, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(7)) { ShelterFirst = false };
        gm.State.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 4);
        for (int i = 1; i <= 3; i++) gm.RegisterKnight(i, 0);
        var r = gm.Think(new WorldSnapshot { TotalDays = 6.4, HourOfDay = 10, Knights = Enumerable.Range(1, 3).Select(i => Make.Knight(i)).ToList(),
            Stockpile = { [EquipmentPolicy.FoodKey] = 100000, ["game:log-placed-oak-ud"] = 100 } }, new FlatTerrain());
        Assert.DoesNotContain(r.Orders.Values, o => o.Kind is OrderKind.Build or OrderKind.Craft);
    }

    [Fact]
    public void OrcsAreHated()
    {
        var d = new Doctrine();
        Assert.True(d.IsHated("orc"));
        Assert.False(d.IsHated("wolf"));
        Assert.True(d.EngageRatioVs("orc") < d.EngageRatioVs("wolf"));
    }
}

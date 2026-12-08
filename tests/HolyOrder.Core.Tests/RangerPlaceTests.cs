using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

/// <summary>The Rangers' lodges and hideouts, the tavern, men held in an ork pen, and the Murmur's question.</summary>
public class RangerPlaceTests
{
    /// <summary>Motherhouse at 0,0; Grand Master 1, knights 2-6, men-at-arms 7-12; Rangers 13-18.</summary>
    private static (GrandMaster gm, FactionState s) Realm(int seed = 5)
    {
        var s = new FactionState { Name = "Order of the Ashen Sun", Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = 3 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(seed));
        for (int i = 1; i <= 18; i++) gm.RegisterKnight(i, 0, estate: i <= 6 ? Estate.Knight : Estate.ManAtArms);
        s.GrandMasterId = 1;
        for (long i = 13; i <= 18; i++) s.Knights[i].Ranger = true;
        return (gm, s);
    }

    private static WorldSnapshot Snap(FactionState s, double day, double hour, Func<long, V3> where, List<Sighting>? seen = null, Func<long, KnightState, KnightState>? edit = null) => new()
    {
        TotalDays = day, DayOfYear = 20, HourOfDay = hour, HomeChestExists = true, RealSeconds = day * 1000,
        Knights = s.Knights.Keys.Select(id =>
        {
            var k = new KnightState { EntityId = id, Pos = where(id), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, JobFinishedOrFailed = true, HasAxe = true, HasShovel = true,
                Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1, false, 0) };
            return edit?.Invoke(id, k) ?? k;
        }).ToList(),
        Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000, ["game:log-placed-oak-ud"] = 500, ["game:soil-medium-none"] = 200 },
        Sightings = seen ?? new()
    };

    private static V3 Home(long id) => new(id, 100, 0);

    [Fact]
    public void RangersPlanALodgeOutOnTheMarchesAndOnlyTheyBuildIt()
    {
        var (gm, s) = Realm();
        for (int t = 0; t < 4; t++) gm.Think(Snap(s, 1 + t * 0.01, 10, Home), new FlatTerrain());
        var lodge = Assert.Single(s.RangerPlaces, p => p.Kind == "lodge");
        Assert.True(lodge.Center.Center.HorizontalDistanceTo(new V3(0, 100, 0)) > 60, "a lodge is out in the wilds, not at home");
        Assert.Contains(lodge.Layout.Placements, p => p.Material == Material.Bed);
        var building = gm.CurrentOrders.Where(kv => kv.Value.Reason.Contains(lodge.Name)).Select(kv => kv.Key).ToList();
        Assert.All(building, id => Assert.True(s.Knights[id].Ranger, $"{s.Knights[id].Name} is no Ranger"));
    }

    [Fact]
    public void NoNewPlacesWhileTheServerIsLoaded()
    {
        var (gm, s) = Realm();
        gm.Headroom = 0.1;
        for (int t = 0; t < 3; t++) gm.Think(Snap(s, 1 + t * 0.01, 10, Home), new FlatTerrain());
        Assert.Empty(s.RangerPlaces);
    }

    [Fact]
    public void AHideoutKnownToAnOutlawIsGivenUp()
    {
        var (gm, s) = Realm();
        s.RangerPlaces.Add(new RangerPlace { Kind = "lodge", Name = "Greywatch", Center = new BlockPos3(150, 100, 0), Done = true });
        var hide = new RangerPlace { Kind = "hideout", Name = "the Foxhole", Center = new BlockPos3(0, 100, 170), Done = true, KnownTo = { 13, 14 } };
        s.RangerPlaces.Add(hide);
        s.Outlaws[14] = s.Knights[14];
        s.Knights.Remove(14);
        gm.Think(Snap(s, 2, 10, Home), new FlatTerrain());
        Assert.True(hide.Abandoned);
    }

    [Fact]
    public void ARangerFarFromHomeSleepsAtTheLodge()
    {
        var (gm, s) = Realm();
        var lodgeAt = new BlockPos3(200, 100, 0);
        s.RangerPlaces.Add(new RangerPlace { Kind = "lodge", Name = "Greywatch", Center = lodgeAt, Done = true });
        gm.Think(Snap(s, 2.9, 22, id => id == 13 ? new V3(230, 100, 10) : Home(id)), new FlatTerrain());
        var o = gm.CurrentOrders[13];
        Assert.Equal(OrderKind.Rest, o.Kind);
        Assert.True(o.Target is V3 t && t.HorizontalDistanceTo(lodgeAt.Center) < 20, $"{o} is not at the lodge");
    }

    [Fact]
    public void ACaptiveStaysAtThePenTakesNoWorkAndIsFreedWhenOurMenStandOverHimWithNoOrkNear()
    {
        var (gm, s) = Realm();
        var pen = new V3(120, 100, 40);
        KnightState Held(long id, KnightState k) => id == 9 ? new KnightState { EntityId = 9, Pos = pen, Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, JobFinishedOrFailed = true, Captive = true, Pen = pen } : k;
        // Orks stand by the pen: he is held and nobody frees him.
        var r = gm.Think(Snap(s, 1, 10, Home, new() { Make.Orc(900, pen.X + 3, pen.Z) }, Held), new FlatTerrain());
        Assert.StartsWith("a captive", gm.CurrentOrders[9].Reason);
        Assert.Empty(r.FreeCaptives);
        // The orks are gone; Ranger 13 stands by him.
        r = gm.Think(Snap(s, 1.01, 10, id => id == 13 ? pen + new V3(1, 0, 1) : Home(id), null, Held), new FlatTerrain());
        Assert.Contains(9L, r.FreeCaptives);
    }

    [Fact]
    public void WordOfACaptiveBroughtHomeRaisesMenForThePen()
    {
        var (gm, s) = Realm();
        var gmP = s.Knights[s.GrandMasterId!.Value]; gmP.Traits.Zeal = 0.9; gmP.Traits.Courage = 0.9; gmP.Bonds[13] = 80; // a willing Grand Master (the roll is seeded)
        var pen = new V3(150, 100, 60);
        KnightState Held(long id, KnightState k) => id == 9 ? new KnightState { EntityId = 9, Pos = pen, Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, JobFinishedOrFailed = true, Captive = true, Pen = pen } : k;
        var orcs = Enumerable.Range(0, 3).Select(i => Make.Orc(900 + i, pen.X + 4 + i, pen.Z)).ToList();
        gm.Think(Snap(s, 1, 10, id => id == 13 ? pen + new V3(-25, 0, 0) : Home(id), orcs, Held), new FlatTerrain());
        Assert.Contains(s.Doctrine.Chronicle, c => c.Contains("held in a pen"));
        gm.Think(Snap(s, 1.05, 10, id => id == 13 ? new V3(4, 100, 4) : Home(id), null, Held), new FlatTerrain());
        var m = Assert.Single(s.Musters);
        Assert.True(m.Target.HorizontalDistanceTo(pen) < 10);
    }

    [Fact]
    public void OnlyABlightCultistAnswersTheMurmur()
    {
        var (gm, s) = Realm();
        s.Cults.Add(new Cult { Id = 1, Kind = "blight", Name = "the Choir", Members = { 9 }, LeaderId = 9 });
        s.Knights[10].Traits.Piety = 0.9;
        Assert.True(gm.AnswerTheMurmur(9, 0.3));
        Assert.False(gm.AnswerTheMurmur(10, 0.8));
    }

    [Fact]
    public void RangerRankHasItsOwnLivery()
    {
        var (gm, s) = Realm();
        Assert.Equal("Ranger", gm.LiveryRank(s.Knights[13]));
        Assert.NotEqual("Ranger", gm.LiveryRank(s.Knights[2]));
    }
}

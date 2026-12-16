using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

/// <summary>Secret cults among the people, and the Church that hunts them.</summary>
public class CultTests
{
    private static (GrandMaster gm, FactionState s) Village(int seed = 3)
    {
        var s = new FactionState { Name = "Order of the Ashen Sun", Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = 2 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(seed));
        for (int i = 1; i <= 16; i++) gm.RegisterKnight(i, 0, estate: i <= 3 ? Estate.Noble : i <= 8 ? Estate.ManAtArms : Estate.Serf);
        s.GrandMasterId = 1;
        // A zealous bishop (2), and plain, middling folk otherwise.
        s.Knights[2].Clergy = ClergyRank.Bishop; s.Knights[2].Traits.Zeal = 0.9; s.Knights[2].Traits.Piety = 0.9;
        foreach (var p in s.Knights.Values.Where(p => p.EntityId > 2)) { p.Traits.Piety = 0.5; p.Traits.Curiosity = 0.4; p.Traits.Zeal = 0.5; p.Traits.Discipline = 0.5; }
        gm.CultSettings.FormChancePerDay = 1;
        return (gm, s);
    }

    private static ThinkResult Tick(GrandMaster gm, FactionState s, double day, double hour = 10, Func<long, V3>? where = null, List<Sighting>? seen = null, List<DeathReport>? deaths = null) =>
        gm.Think(new WorldSnapshot
        {
            TotalDays = day, DayOfYear = 20, HourOfDay = hour, HomeChestExists = true,
            Knights = s.Knights.Keys.Concat(deaths?.Select(d => d.KnightId) ?? Enumerable.Empty<long>()).Distinct().Select(id => new KnightState
            {
                EntityId = id, Pos = where?.Invoke(id) ?? new V3(id, 100, 0), Health = 15, MaxHealth = 15, Alive = deaths?.Any(d => d.KnightId == id) != true,
                FreeSlots = 8, Satiety = 1, JobFinishedOrFailed = true, Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1, false, 0)
            }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = seen ?? new(), Deaths = deaths ?? new()
        }, new FlatTerrain());

    private static void Heart(FactionState s) => s.Blight["h"] = new BlightSite { Pos = new BlockPos3(120, 100, 0), Heart = true, LastSeenDays = 0 };

    [Fact]
    public void TheFaithlessAndCuriousNearTheMurmurCanComeToWorshipIt()
    {
        var (gm, s) = Village();
        Heart(s);
        s.Knights[9].Traits.Piety = 0.1; s.Knights[9].Traits.Curiosity = 0.9;
        Tick(gm, s, 1);
        var c = Assert.Single(s.Cults, c => c.Kind == "blight");
        Assert.Contains(9L, c.Members);
        Assert.NotNull(c.MeetingSpot);
        Assert.True(c.MeetingSpot!.Value.HorizontalDistanceTo(new V3(120, 100, 0)) < 20, "they meet at the edge of the rot");
        // He will not burn what he worships.
        Assert.Equal(0, gm.CultFactor(9, "Burn the blight 120,100,0"));
        Assert.Equal(1, gm.CultFactor(10, "Burn the blight 120,100,0"));
    }

    [Fact]
    public void NoCultWithoutItsCause()
    {
        var (gm, s) = Village();
        s.Knights[9].Traits.Piety = 0.1; s.Knights[9].Traits.Curiosity = 0.7; // no Murmur near, not curious enough for forbidden lore
        for (int d = 1; d <= 10; d++) Tick(gm, s, d);
        Assert.Empty(s.Cults);
    }

    [Fact]
    public void FriendsAreDrawnInAndADevoutRefuserTellsTheChurch()
    {
        var (gm, s) = Village();
        gm.CultSettings.RecruitChancePerDay = 1;
        s.Cults.Add(new Cult { Id = 1, Kind = "lore", Name = "the Circle", Members = { 9 }, LeaderId = 9, MeetingSpot = new V3(40, 100, 0), LastRiteDays = 100 });
        s.Knights[9].Bonds[10] = 80; s.Knights[10].Bonds[9] = 80; s.Knights[10].Traits.Curiosity = 0.95; s.Knights[10].Traits.Piety = 0.1;
        Tick(gm, s, 1);
        Assert.Contains(10L, s.Cults[0].Members);
        // Now one who is devout and dutiful, and not so fond of him.
        s.Knights[9].Bonds.Clear(); s.Knights[10].Bonds.Clear();
        s.Knights[9].Bonds[11] = 40; s.Knights[11].Traits.Piety = 1; s.Knights[11].Traits.Discipline = 1; s.Knights[11].Traits.Curiosity = 0.1;
        s.Knights[10].Bonds[11] = 40;
        for (int d = 2; d < 8 && s.Cults[0].Suspicion < 25; d++) Tick(gm, s, d);
        Assert.DoesNotContain(11L, s.Cults[0].Members);
        Assert.Contains(s.Cults[0].History, h => h.Contains("told the Church"));
    }

    [Fact]
    public void ByNightTheySlipAwayAndAWatchmanMaySeeThem()
    {
        var (gm, s) = Village();
        gm.CultSettings.RecruitChancePerDay = 0;
        var spot = new V3(40, 100, 0);
        var c = new Cult { Id = 1, Kind = "heresy", Name = "the Pale Ember", Members = { 9, 10, 11 }, LeaderId = 9, MeetingSpot = spot, LastRiteDays = 0 };
        s.Cults.Add(c);
        s.Knights[5].Traits.Piety = 0.9; // the man who happens to be out there is devout
        Tick(gm, s, 8.0, hour: 23);
        foreach (var id in new long[] { 9, 10, 11 }) Assert.Equal("slip away in the night", gm.CurrentOrders[id].Reason);
        Assert.DoesNotContain(gm.CurrentOrders, kv => kv.Key == 12 && kv.Value.Reason == "slip away in the night");
        // They are at the spot, and so is man 5.
        Tick(gm, s, 8.02, hour: 23.5, where: id => id is 9 or 10 or 11 ? spot : id == 5 ? spot + new V3(5, 0, 0) : new V3(id, 100, 0));
        Assert.True(c.Known.SetEquals(new long[] { 9, 10, 11 }), string.Join(",", c.Known));
        Assert.True(c.Suspicion >= 30);
    }

    [Fact]
    public void TheInquiryNamesJudgesAndSentences()
    {
        int burned = 0, exiled = 0, penitent = 0;
        for (int seed = 0; seed < 20; seed++)
        {
            var (gm, s) = Village(seed);
            gm.CultSettings.RecruitChancePerDay = 0;
            var c = new Cult { Id = 1, Kind = "blight", Name = "the Choir", Members = { 9, 10, 11, 12 }, LeaderId = 9, MeetingSpot = new V3(40, 100, 0), LastRiteDays = 0, Suspicion = 60, Known = { 9 } };
            s.Cults.Add(c);
            Tick(gm, s, 1);
            burned += s.Outlaws.Values.Count(p => p.OutlawTitle?.StartsWith("Condemned") == true);
            exiled += s.Outlaws.Values.Count(p => p.OutlawTitle?.StartsWith("Exile") == true);
            penitent += c.History.Count(h => h.Contains("abjures"));
            Assert.Contains(c.History, h => h.Contains("opens an inquiry"));
        }
        Assert.True(burned > 0, "a zealous bishop and the worship of the Murmur: some go to the fire");
        Assert.True(exiled + penitent > 0, "not every one of them");
    }

    [Fact]
    public void TheMourningFaithfulMayVenerateAHolyMartyrAndTheChurchMaySanctionIt()
    {
        int approved = 0;
        for (int seed = 0; seed < 10; seed++)
        {
            var (gm, s) = Village(seed);
            var saint = s.Knights[4]; saint.Traits.Piety = 0.95; saint.Surname = "Ashby";
            s.Houses["Ashby"] = new NobleHouse { Surname = "Ashby" };
            s.Knights[5].Bonds[4] = 90; s.Knights[5].Traits.Piety = 0.8;
            Tick(gm, s, 1, deaths: new() { new DeathReport(4, new V3(4, 100, 0), "orcwarband:orc", "orc", "slain") });
            var c = Assert.Single(s.Cults, c => c.Kind == "saint");
            Assert.Contains("slain for the faith", c.Object);
            c.Suspicion = 60;
            Tick(gm, s, 2);
            if (c.Approved) { approved++; Assert.True(s.Houses["Ashby"].Fame.GetValueOrDefault("piety") > 1); }
        }
        Assert.True(approved >= 5, $"{approved} of 10 sanctioned");
    }

    [Fact]
    public void ATolerantCrownHoldsNoInquiryIntoLore()
    {
        var (gm, s) = Village();
        s.Rule = new Polity { Form = RuleForm.Tolerant, Law = SuccessionLaw.MalePreference, WelcomesStrangers = true, Style = "learned", LastYearlyDays = 0 };
        var c = new Cult { Id = 1, Kind = "lore", Name = "the Circle", Members = { 9, 10 }, LeaderId = 9, MeetingSpot = new V3(40, 100, 0), LastRiteDays = 0, Suspicion = 60, Known = { 9 } };
        s.Cults.Add(c);
        Tick(gm, s, 1);
        Assert.DoesNotContain(c.History, h => h.Contains("inquiry"));
        Assert.Contains(9L, c.Members);
    }

    [Fact]
    public void APlayersTamedDragonIsLeftAloneUnlessItAttacks()
    {
        var (gm, s) = Village();
        var tame = new Sighting { EntityId = 700, Code = "fantasycreatures:dragon-red", Pos = new V3(30, 100, 0), Health = 200, MaxHealth = 200, GroupKey = "dragon", Tamed = true };
        var angry = new Sighting { EntityId = 701, Code = "fantasycreatures:dragon-red", Pos = new V3(30, 100, 5), Health = 200, MaxHealth = 200, GroupKey = "dragon", Tamed = true, TargetingEntityId = 5 };
        Tick(gm, s, 1, seen: new() { tame, angry });
        Assert.Equal(Stance.Tolerated, tame.Stance);
        Assert.NotEqual(Stance.Tolerated, angry.Stance);
    }

    [Fact]
    public void AWildDragonsLairIsMarkedAndMayDrawOfferings()
    {
        var (gm, s) = Village();
        s.Knights[9].Traits.Courage = 0.1; s.Knights[9].Traits.Piety = 0.2;
        var wild = new Sighting { EntityId = 702, Code = "fantasycreatures:dragon-black", Pos = new V3(80, 100, 0), Health = 200, MaxHealth = 200, GroupKey = "dragon", Lair = new V3(100, 100, 0) };
        Tick(gm, s, 1, seen: new() { wild });
        Assert.Single(s.Lairs);
        var c = Assert.Single(s.Cults, c => c.Kind == "beast");
        Assert.Equal("the Keepers of the Dragon", c.Name);
    }
}

/// <summary>From the 0.5.0 live retest: the Order sat on the rot at home and nearly all of it was taken.</summary>
public class RotAtHomeTests
{
    [Fact]
    public void NobodyRestsOnTheRot()
    {
        var s = new FactionState { Name = "Order of the Ashen Sun", Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = 2 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(1));
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0);
        s.Blight["h"] = new BlightSite { Pos = new BlockPos3(3, 100, 3), Heart = true, LastSeenDays = 0 };
        var r = gm.Think(new WorldSnapshot
        {
            TotalDays = 1, HourOfDay = 23, HomeChestExists = true, Blight = { new BlightSighting { Pos = new BlockPos3(3, 100, 3), Heart = true } }, Stockpile = new() { [EquipmentPolicy.FoodKey] = 100000 },
            Knights = Enumerable.Range(1, 6).Select(i => new KnightState { EntityId = i, Pos = new V3(i, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, JobFinishedOrFailed = true, Infection = i == 6 ? 0.5 : 0,
                Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1, false, 0) }).ToList()
        }, new FlatTerrain());
        foreach (var o in gm.CurrentOrders.Values.Where(o => o.Kind == OrderKind.Rest))
            Assert.True(o.Target is V3 t && t.HorizontalDistanceTo(new V3(3, 100, 3)) >= GrandMaster.RotBerth, $"{o} at {o.Target}");
        Assert.Contains(gm.CurrentOrders.Values, o => o.Kind == OrderKind.Rest);
    }
}

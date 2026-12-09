using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Learning;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

public class NobilityTests
{
    private static (GrandMaster gm, FactionState s) Court()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = 3 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 44; i++) gm.RegisterKnight(i, 0, female: i is 3 or 5, estate: i <= 6 ? Estate.Noble : i <= 14 ? Estate.ManAtArms : Estate.Serf);
        void Name(long id, string sur) { var p = s.Knights[id]; p.Surname = sur; p.Name = $"{p.FirstName} {sur}"; }
        Name(1, "Morrow"); Name(2, "Kell"); Name(3, "Wyck"); Name(4, "Wyck"); Name(5, "Thornby"); Name(6, "Blackmere");
        s.Knights[15].Clergy = ClergyRank.Priest; // a priest to marry them
        return (gm, s);
    }

    private static void Tick(GrandMaster gm, double day) => gm.Think(new WorldSnapshot
    {
        TotalDays = day, HourOfDay = 10, HomeChestExists = true,
        Knights = gm.State.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id % 7, 100, id / 7), Health = 15, MaxHealth = 15, FreeSlots = 8, Satiety = 1,
            Female = gm.State.Knights[id].Female, Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1, false, 0) }).ToList(),
        Stockpile = new() { [EquipmentPolicy.FoodKey] = 10_000_000 }
    }, new FlatTerrain());

    [Fact]
    public void TheHouseholdHasItsGreatOfficers()
    {
        var (gm, s) = Court();
        Tick(gm, 1);
        foreach (var o in new[] { Office.Marshal, Office.Steward, Office.Chaplain, Office.Reeve, Office.Seneschal, Office.Constable, Office.Chamberlain, Office.Almoner, Office.Herald, Office.MasterOfHorse })
            Assert.True(s.Knights.Values.Count(p => p.Office == o) == 1, $"{o}");
        Assert.Equal(Estate.Noble, s.Knights.Values.Single(p => p.Office == Office.Seneschal).Estate);
        Assert.Equal(1.6, Society.OfficeAffinity(Office.Constable, "Castle guard"));
        Assert.Equal(1.8, Society.OfficeAffinity(Office.Herald, "Ride with a letter to Greyfen"));
    }

    [Fact]
    public void LordsAreBetrothedThroughTheirHousesThenWed()
    {
        var (gm, s) = Court();
        double day = 1;
        for (; day < 30 && !s.Knights.Values.Any(p => p.Estate == Estate.Noble && p.SpouseId != null); day += 0.5) Tick(gm, day);
        Tick(gm, day + 0.5);
        var chron = string.Join("\n", s.Doctrine.Chronicle);
        Assert.Contains("asks for the hand of", chron);
        var wed = s.Knights.Values.Where(p => p.Estate == Estate.Noble && !p.Female && p.SpouseId != null).ToList();
        Assert.NotEmpty(wed);
        foreach (var m in wed)
        {
            var w = s.Knights[m.SpouseId!.Value];
            Assert.NotNull(w.MaidenSurname);
            Assert.NotEqual(m.Surname, w.MaidenSurname);           // into another house
            Assert.True(s.HouseRelations.TryGetValue(Social.HouseKey(m.Surname, w.MaidenSurname!), out int rel) && rel > 0); // the houses are drawn together
        }
        Assert.Empty(s.Betrothals.Where(b => s.Knights[b.ManId].SpouseId == b.WomanId));
    }

    [Fact]
    public void ARefusedSuitIsASlightBothHousesRemember()
    {
        var (gm, s) = Court();
        gm.State.Knights[4].Bonds[2] = -100; gm.State.Knights[2].Bonds[4] = -100; // the Wyck head despises Kell
        s.Houses["Wyck"] = new NobleHouse { Surname = "Wyck", HeadId = 4, Prestige = 400, Honour = 400 };
        s.Knights[5].Estate = Estate.Serf; // only one lady to court
        for (double day = 1; day < 12; day += 1) Tick(gm, day);
        Assert.Contains(s.Doctrine.Chronicle, l => l.Contains("refuses him"));
        Assert.True(s.HouseRelations.TryGetValue(Social.HouseKey("Kell", "Wyck"), out int rel) && rel < 0);
    }

    [Fact]
    public void TheCouncilDebatesWarAndCanRefuseIt()
    {
        var (gm, s) = Court();
        foreach (var p in s.Knights.Values) p.Traits = new Traits { Zeal = 0.05, Courage = 0.05, Discipline = 0.9, Diligence = 0.5, Piety = 0.5, Curiosity = 0.5 };
        s.Intel["orc"] = new EnemyIntel { Group = "orc", LastSeen = new V3(200, 100, 0), LastSeenDays = 1, Sightings = 5, MaxSeenTogether = 1 };
        Tick(gm, 1); Tick(gm, 5.2);
        Assert.Contains(s.CouncilLog, l => l.Contains("war against the orc") && l.EndsWith("Refused."));
        Assert.DoesNotContain(gm.LastJobs, j => j.Label.StartsWith("Crusade"));
    }

    [Fact]
    public void AYoungerSonGivenLandFoundsACadetBranchChosenInCouncil()
    {
        var (gm, s) = Court();
        // Sir Hugh Kell (7) is the second son of Kell (2); the elder son (8) is the heir.
        foreach (var (id, born) in new[] { (7L, 2.0), (8L, 1.0) })
        {
            var p = s.Knights[id]; p.Estate = Estate.Knight; p.FatherId = 2; p.Surname = "Kell"; p.Name = $"{p.FirstName} Kell"; p.BornDays = born;
        }
        s.Knights[7].Renown = 120; // renowned, but no battle record to make him Marshal
        for (double day = 5; day < 8; day += 0.5) Tick(gm, day);
        var fief = Assert.Single(s.Fiefs);
        var lord = s.Knights[fief.LordId!.Value];
        Assert.Equal(7, lord.EntityId);
        Assert.Equal($"Kell of {fief.Name}", lord.Surname);
        Assert.Equal("Kell", s.Houses[lord.Surname].ParentHouse);
        Assert.Contains(s.CouncilLog, l => l.Contains("the grant of new land"));
    }
}

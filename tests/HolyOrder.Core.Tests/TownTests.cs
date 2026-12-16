using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

/// <summary>Towns, guilds and merchant houses.</summary>
public class TownTests
{
    /// <summary>A grown village: 8 built cottages, 4 fighting men, 24 serfs, some of them practised smiths and potters.</summary>
    private static (GrandMaster gm, FactionState s) Village(double mercy = 1)
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, VillageName = "Ashford" };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 3;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(9));
        for (int i = 1; i <= 28; i++) gm.RegisterKnight(i, 0);
        foreach (var p in s.Knights.Values)
        {
            p.Estate = p.EntityId == 1 ? Estate.Knight : p.EntityId <= 4 ? Estate.ManAtArms : Estate.Serf;
            p.Traits.Piety = mercy; p.Traits.Zeal = 1 - mercy;
        }
        s.GrandMasterId = 1;
        foreach (var (id, craft, n) in new[] { (5L, "smith", 40), (6L, "smith", 12), (7L, "smith", 10), (8L, "smith", 9), (9L, "smith", 2),
                                                 (10L, "kiln", 30), (11L, "kiln", 10), (12L, "kiln", 9), (13L, "kiln", 1) })
            s.Knights[id].Practice["craft:" + craft] = n;
        s.Knights[14].Practice["trade"] = 15; s.Knights[14].Surname = "Cole"; s.Knights[6].Surname = "Cole";
        for (int i = 0; i < 8; i++)
        {
            var c = CastlePlanner.Cottage(i, s.Home.Value, (_, _) => 100, s.GateDirection, 28);
            s.Village.Add(c);
            foreach (var pl in c.Placements) s.Placed.Add(FactionState.Key(pl.Pos));
        }
        gm.TownSettings.TownAirDays = 2;
        gm.StrifeSettings.Enabled = false;
        return (gm, s);
    }

    private static ThinkResult Tick(GrandMaster gm, double day, double hour = 10, int dayOfYear = 20, double food = 1_000_000)
    {
        var ids = gm.State.Knights.Keys.ToList();
        return gm.Think(new WorldSnapshot
        {
            TotalDays = day, DayOfYear = dayOfYear, HourOfDay = hour, DaysPerMonth = 9, HomeChestExists = true,
            Knights = ids.Select(id => new KnightState { EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15, Female = gm.State.Knights[id].Female,
                FreeSlots = 8, Satiety = 1, JobFinishedOrFailed = true, Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1, false, 0) }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = (int)food }
        }, new FlatTerrain());
    }

    [Fact]
    public void AGrownVillageIsChartered_ItsCraftsFormGuilds_AndTownAirMakesFree()
    {
        var (gm, s) = Village();
        Tick(gm, 5);
        var t = Assert.IsType<Town>(s.Town);
        Assert.Equal("Ashford", t.Name);
        // Smiths and potters have enough hands for guilds; the best of each is a master.
        var smiths = Assert.Single(s.Guilds, g => g.Craft == "smith");
        Assert.Single(s.Guilds, g => g.Craft == "kiln");
        Assert.Equal(GuildRank.Master, s.Knights[5].GuildRank);
        Assert.Equal(GuildRank.Journeyman, s.Knights[7].GuildRank);
        Assert.Equal(5, smiths.WardenId);
        // The beginner is bound apprentice to a master.
        Assert.Equal(GuildRank.Apprentice, s.Knights[9].GuildRank);
        Assert.Equal(5, s.Knights[9].MasterId);
        Assert.NotNull(smiths.Hall);
        Assert.Contains(s.Village, h => h.Name == smiths.Hall);
        // Not free yet; after a year and a day (2 days here) the craftsmen are burghers, within the share.
        Assert.All(s.Knights.Values, p => Assert.NotEqual(Estate.Burgher, p.Estate));
        Tick(gm, 7.5);
        var burghers = s.Knights.Values.Where(p => p.Estate == Estate.Burgher).ToList();
        Assert.NotEmpty(burghers);
        Assert.True(burghers.Count <= (int)(24 * gm.TownSettings.BurgherShare));
        Assert.Contains(burghers, p => p.EntityId == 5);
        Assert.All(burghers, p => Assert.False(p.IsFighter));
        Assert.NotNull(t.MayorId);
        Assert.StartsWith("Mayor of Ashford", s.Knights[t.MayorId!.Value].Title);
    }

    [Fact]
    public void ATradingBurgherFamilyBecomesAMerchantHouse()
    {
        var (gm, s) = Village();
        Tick(gm, 5);
        s.Knights[14].Estate = Estate.Burgher;
        Tick(gm, 6.1);
        var m = Assert.Single(s.MerchantHouses);
        Assert.Equal("Cole", m.Surname);
        Assert.Equal(14, m.HeadId);
    }

    [Fact]
    public void TheTownPetitionsForLibertiesAndRisesWhenRefusedTooOften()
    {
        var (gm, s) = Village(mercy: 1);
        Tick(gm, 5);
        Assert.NotNull(s.Town);
        foreach (var id in new long[] { 5, 6, 7 }) s.Knights[id].Estate = Estate.Burgher;
        // A merciful council grants the first liberty.
        Tick(gm, 12.5);
        Assert.True(s.Town!.Liberties.Contains("elect its own mayor"), string.Join(" / ", s.CouncilLog) + $" :: petition {s.Town.LastPetitionDays} day {s.Town.LastDayDays} chron " + string.Join(" / ", s.Doctrine.Chronicle.TakeLast(8)));
        // A hard one refuses the next, and an already sore town rises.
        foreach (var p in s.Knights.Values) { p.Traits.Piety = 0; p.Traits.Zeal = 1; }
        s.Town.Grievance = 70;
        Tick(gm, 20);
        Assert.DoesNotContain("freedom from castle works", s.Town.Liberties);
        var band = Assert.Single(s.Bands, b => b.Kind == "rising");
        Assert.True(band.Town);
        Assert.Contains(5L, band.Members);
    }

    [Fact]
    public void MarketDayAndTheFairGatherTheTownInItsSquare()
    {
        var (gm, s) = Village();
        Tick(gm, 5);
        int market = s.Town!.MarketDay;
        double day = Enumerable.Range(6, 7).First(d => d % 7 == market);
        Tick(gm, day + 0.01, hour: 8, dayOfYear: 25);
        Assert.True(gm.LastJobs.Any(j => j.Label == "Market day in Ashford"), $"day {day} market {market} " + string.Join(" / ", gm.LastJobs.Select(j => j.Label)));
        Tick(gm, day + 1.01, hour: 8, dayOfYear: 26);
        Assert.DoesNotContain(gm.LastJobs, j => j.Label.StartsWith("Market day"));
        Tick(gm, day + 2.01, hour: 12, dayOfYear: s.Town.FairDayOfYear);
        Assert.Contains(gm.LastJobs, j => j.Label == "Fair at Ashford");
    }
}

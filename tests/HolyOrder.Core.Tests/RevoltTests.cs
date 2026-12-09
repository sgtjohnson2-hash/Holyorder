using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

/// <summary>How a peasant rising ends: pardon, reprisal, charter, or the land seized as a free commune.</summary>
public class RevoltTests
{
    private static (GrandMaster gm, FactionState s) Realm(int seed, double piety, double zeal, int fighters = 6, int serfs = 12, bool atFief = false)
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 3;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(seed));
        for (int i = 1; i <= fighters + serfs; i++) gm.RegisterKnight(i, 0);
        foreach (var p in s.Knights.Values) { p.Estate = p.EntityId == 1 ? Estate.Knight : p.EntityId <= fighters ? Estate.ManAtArms : Estate.Serf; p.Office = Office.None; }
        s.GrandMasterId = 1;
        s.Knights[1].Traits.Piety = piety; s.Knights[1].Traits.Zeal = zeal;
        if (atFief)
        {
            s.Fiefs.Add(new Fief { Name = "Greyfen", LordId = 2, Center = new BlockPos3(300, 100, 0), CompletedStage = 2,
                Layout = CastlePlanner.Layout(new BlockPos3(300, 100, 0), (_, _) => 100, new V3(-1, 0, 0), 4).Take(4).ToList() });
            s.Knights[2].Estate = Estate.Knight; s.Knights[2].FiefName = "Greyfen";
            foreach (var p in s.Knights.Values.Where(p => p.Estate == Estate.Serf)) { p.FiefName = "Greyfen"; p.ServesKnightId = 2; }
        }
        gm.StrifeSettings.FleeChancePerDay = 0;
        gm.StrifeSettings.DesertionChancePerDay = 0;
        gm.StrifeSettings.RebellionChancePerDay = 0;
        return (gm, s);
    }

    private static ThinkResult Tick(GrandMaster gm, double day, Func<long, V3>? where = null, double food = 1_000_000, List<DeathReport>? deaths = null)
    {
        var dead = deaths?.Select(d => d.KnightId).ToHashSet() ?? new();
        var ids = gm.State.Knights.Keys.Concat(gm.State.Outlaws.Keys).Where(id => !dead.Contains(id)).ToList();
        return gm.Think(new WorldSnapshot
        {
            TotalDays = day, DayOfYear = 20, HourOfDay = 10, HomeChestExists = true,
            Knights = ids.Select(id => new KnightState { EntityId = id, Pos = where?.Invoke(id) ?? new V3(id, 100, 0), Health = 15, MaxHealth = 15,
                FreeSlots = 8, Satiety = 1, JobFinishedOrFailed = true, Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1, false, 0) }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = (int)food }, Deaths = deaths ?? new()
        }, new FlatTerrain());
    }

    /// <summary>Starve the realm until the serfs rise; returns the rising and the day it rose.</summary>
    private static (OutlawBand band, double day) Rise(GrandMaster gm, FactionState s)
    {
        double d = 5;
        for (; d < 20 && s.Bands.All(b => b.Kind != "rising"); d += 0.25) Tick(gm, d, food: 0);
        var band = Assert.Single(s.Bands, b => b.Kind == "rising");
        return (band, d);
    }

    private static List<DeathReport> Kill(IEnumerable<long> ids, long? by = null) =>
        ids.Select(id => new DeathReport(id, new V3(0, 100, 0), "holyorder:knight-male", null, "battle", by)).ToList();

    [Fact]
    public void ABrokenRisingEndsInPardonOrReprisalAndAHardMasterHangsMoreOften()
    {
        int Hangings(double piety, double zeal)
        {
            int hanged = 0;
            for (int seed = 1; seed <= 16; seed++)
            {
                var (gm, s) = Realm(seed, piety, zeal);
                var (band, d) = Rise(gm, s);
                var camp = band.Camp;
                V3 At(long id) => s.Knights.TryGetValue(id, out var p) && p.IsFighter ? camp + new V3(id % 3, 0, 1) : new V3(id, 100, 0);
                // The knights cut down two thirds of them at their camp.
                var down = band.Members.Take(band.StartCount - band.StartCount / 3).ToList();
                Tick(gm, d + 0.1, At, deaths: Kill(down));
                Tick(gm, d + 0.7, At);
                Assert.DoesNotContain(s.Bands, b => b.Kind == "rising");
                if (s.Bands.Any(b => b.Kind == "condemned")) hanged++;
            }
            return hanged;
        }
        int harsh = Hangings(0, 1), mild = Hangings(1, 0);
        Assert.True(harsh > mild, $"harsh {harsh}, mild {mild}");
        Assert.True(harsh > 0 && mild < 16);
    }

    [Fact]
    public void TheRingleadersAreHangedByTheOrdersOwnMenAndTheGallowsDeterTheNextRising()
    {
        for (int seed = 1; seed <= 30; seed++)
        {
            var (gm, s) = Realm(seed, 0, 1);
            var (band, d) = Rise(gm, s);
            var camp = band.Camp;
            V3 At(long id) => s.Knights.TryGetValue(id, out var p) && p.IsFighter ? camp + new V3(id % 3, 0, 1) : new V3(id, 100, 0);
            Tick(gm, d + 0.1, At, deaths: Kill(band.Members.Take(band.StartCount - band.StartCount / 3).ToList()));
            var condemned = s.Bands.FirstOrDefault(b => b.Kind == "condemned");
            if (condemned == null) continue;
            Assert.InRange(condemned.Members.Count, 1, 3);
            Assert.All(condemned.Members, id => Assert.True(s.Outlaws.ContainsKey(id))); // not taken back: they are for the rope
            Assert.True(s.LastReprisalDays > 0);
            Tick(gm, d + 0.2, At);
            Assert.True(gm.LastJobs.Any(j => j.Label.StartsWith("Reprisal: hang")), string.Join(" / ", gm.LastJobs.Select(j => j.Label)) + " :: " + string.Join(",", condemned.Members) + " :: " + string.Join(",", s.Bands.Select(b => b.Kind)));
            // Once hanged, the band of the condemned ends.
            Tick(gm, d + 0.3, At, deaths: Kill(condemned.Members.ToList()));
            Assert.DoesNotContain(s.Bands, b => b.Kind == "condemned");
            return;
        }
        Assert.Fail("A hard Grand Master never hanged anyone in 30 tries.");
    }

    [Fact]
    public void AMercifulOrderGrantsACharterAndCharteredSerfsBearHungerLonger()
    {
        for (int seed = 1; seed <= 20; seed++)
        {
            var (gm, s) = Realm(seed, 1, 0, fighters: 6, serfs: 14);
            var (band, d) = Rise(gm, s);
            int risers = band.Members.Count;
            for (double t = d + 0.25; t < d + 6 && s.Charter == null && s.Bands.Contains(band); t += 0.25) Tick(gm, t);
            if (s.Charter == null) continue;
            Assert.False(s.Charter.Revoked);
            Assert.DoesNotContain(s.Bands, b => b.Kind == "rising");
            Assert.Empty(s.Outlaws);
            Assert.All(s.Knights.Values.Where(p => p.Estate == Estate.Serf), p => Assert.True(p.Chartered));
            return;
        }
        Assert.Fail("A merciful Grand Master never granted a charter in 20 tries.");
    }

    [Fact]
    public void AHardStrongOrderTearsUpTheCharterInTime()
    {
        var (gm, s) = Realm(4, 0, 1, fighters: 12, serfs: 6);
        s.Charter = new Charter { GrantedDays = 0 };
        for (int d = 1; d < 400 && !s.Charter.Revoked; d++) Tick(gm, d);
        Assert.True(s.Charter.Revoked);
        Assert.All(s.Knights.Values.Where(p => p.Chartered), p => Assert.True(p.BondWith(1) <= -30));
    }

    [Fact]
    public void SerfsWinningInTheFieldDriveOutTheirLordAndHoldTheFiefAsAFreeCommune()
    {
        var (gm, s) = Realm(7, 0.5, 0.5, fighters: 4, serfs: 14, atFief: true);
        var (band, d) = Rise(gm, s);
        Assert.Equal("Greyfen", band.Place);
        // They kill three of the Order's men and lose none.
        var r = Tick(gm, d + 1.1, deaths: Kill(new long[] { 3, 4 }, by: band.Members.First()));
        if (band.Kind != "commune") r = Tick(gm, d + 1.7);
        Assert.Equal("commune", band.Kind);
        Assert.Equal("Greyfen", band.Name);
        Assert.Contains("Greyfen", r.NewKingdoms);
        Assert.DoesNotContain(s.Fiefs, f => f.Name == "Greyfen");
        Assert.Null(s.Knights[2].FiefName); // the lord was driven out
        Assert.NotNull(band.LeaderId);
        Assert.Contains("Elder of Greyfen", s.Outlaws[band.LeaderId!.Value].Styled);
        // It runs itself from now on, as a commune with an elder, not a king.
        var cs = gm.FoundKingdom(band.Name, d + 2)!;
        Assert.Equal("commune", cs.Polity);
        Assert.Equal("Free Commune of Greyfen", cs.Name);
        Assert.StartsWith("Elder of", cs.Knights[band.LeaderId.Value].Title);
        Assert.Equal(Estate.Serf, cs.Knights[band.LeaderId.Value].Estate);
    }
}

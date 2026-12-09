using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;
using Xunit.Abstractions;

namespace HolyOrder.Core.Tests;

/// <summary>Local 0.8.7: no cave found; the band camped in the open but never posted Build Camp in 17 minutes.</summary>
public class OpenCampTests
{
    private sealed class Slope : ITerrain { public int GroundY(int x, int z) => 100 + x / 3; }

    private readonly ITestOutputHelper output;
    public OpenCampTests(ITestOutputHelper o) => output = o;

    [Fact]
    public void NoCaveMeansACampInTheOpenAndTheCampIsBuilt()
    {
        var gm = new GrandMaster(new FactionState(), new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(7));
        for (int i = 1; i <= 75; i++) gm.RegisterKnight(i, 0, estate: i <= 6 ? Estate.Noble : i <= 20 ? Estate.ManAtArms : Estate.Serf);
        for (int i = 21; i <= 25; i++) gm.State.Knights[i].Ranger = true;
        List<KnightState> Band() => Enumerable.Range(1, 75).Select(i => new KnightState { EntityId = i, Pos = new V3(i % 9, 100, i / 9), Health = 15, MaxHealth = 15,
            Satiety = 1, FreeSlots = 8, JobFinishedOrFailed = true, Weapon = WeaponProfile.Unarmed }).ToList();
        bool camp = false;
        for (int t = 0; t < 60 && !camp; t++)
        {
            double day = 0.3 + t * 0.005; // 9:00 onward
            var r = gm.Think(new WorldSnapshot { HourOfDay = (day % 1) * 24 + 2, TotalDays = day, RealSeconds = t * 15, Knights = Band(),
                SiteCandidates = { new SiteSurvey { Center = new BlockPos3(10, 100, 10), Flatness = 1 } },
                Stockpile = { [EquipmentPolicy.FoodKey] = 100_000 } }, new Slope());
            camp = gm.LastJobs.Any(j => j.Label.StartsWith("Build Camp") || j.Label.Contains("Materials for Camp") || j.Label.StartsWith("Bring"));
            if (t % 10 == 0 || camp) output.WriteLine($"t{t} day {day:0.000} home {gm.State.Home} focus {r.Focus}: " + string.Join(" | ", gm.LastJobs.Select(j => j.Label).Distinct().Take(15)));
        }
        Assert.NotNull(gm.State.Home);
        Assert.True(camp, "no camp work posted");
        // Nobody has a shovel yet: the camp's ground is dug by hand rather than waiting on one.
        bool digging = false;
        for (int t = 0; t < 5 && !digging; t++)
        {
            gm.Think(new WorldSnapshot { HourOfDay = 12, TotalDays = 0.5 + t * 0.002, RealSeconds = 1000 + t * 15, Knights = Band(), Stockpile = { [EquipmentPolicy.FoodKey] = 100_000 } }, new Slope());
            digging = gm.CurrentOrders.Values.Any(o => o.Reason?.StartsWith("dig the ditch") == true);
        }
        Assert.True(gm.State.Layout[0].Placements.Any(p => MaterialRules.IsDig(p.Material)));
        Assert.True(digging, "the camp's digging waits on a shovel");
    }
}

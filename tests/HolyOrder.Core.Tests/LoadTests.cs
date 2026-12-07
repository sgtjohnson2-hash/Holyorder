using System.Diagnostics;
using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;
using Xunit.Abstractions;

namespace HolyOrder.Core.Tests;

/// <summary>The live test of 0.3.0: a fail loop (serfs retrying a fruitless search every second) overloaded the server.</summary>
public class LoadTests
{
    private readonly ITestOutputHelper output;
    public LoadTests(ITestOutputHelper o) => output = o;

    private static GrandMaster NewGm() =>
        new(new FactionState(), new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(7)) { ShelterFirst = false };

    private static List<KnightState> People(int n, Func<int, string?> failure) =>
        Enumerable.Range(1, n).Select(i =>
        {
            var k = Make.Knight(i, i % 11, i / 11, w: WeaponProfile.Unarmed, idle: true);
            return new KnightState { EntityId = i, Pos = k.Pos, Health = k.Health, MaxHealth = k.MaxHealth, Weapon = k.Weapon, FreeSlots = 8, JobFinishedOrFailed = true, LastJobFailure = failure(i), Female = i > 25 && i % 2 == 0 };
        }).ToList();

    private static GrandMaster Founded(int n)
    {
        var gm = NewGm();
        for (int i = 1; i <= n; i++) gm.RegisterKnight(i, 0, estate: i <= 6 ? Estate.Noble : i <= 25 ? Estate.ManAtArms : Estate.Serf);
        var people = People(n, _ => null);
        gm.Think(new WorldSnapshot { HourOfDay = 9, Knights = people }, new FlatTerrain());
        gm.Think(new WorldSnapshot { HourOfDay = 9, Knights = people, SiteCandidates = { new SiteSurvey { Center = new BlockPos3(0, 100, 0), Flatness = 1 } } }, new FlatTerrain());
        return gm;
    }

    [Fact]
    public void AManWhoFailedLeavesThatTaskAWhile()
    {
        var gm = Founded(70);
        gm.Think(new WorldSnapshot { HourOfDay = 9, TotalDays = 0.30, Knights = People(70, _ => null) }, new FlatTerrain());
        var before = gm.CurrentOrders.ToDictionary(kv => kv.Key, kv => kv.Value.ToString());
        // Every one of them fails at once.
        gm.Think(new WorldSnapshot { HourOfDay = 9, TotalDays = 0.301, Knights = People(70, _ => "none found") }, new FlatTerrain());
        var after = gm.CurrentOrders.ToDictionary(kv => kv.Key, kv => kv.Value.ToString());
        int same = before.Count(kv => after.TryGetValue(kv.Key, out var a) && a == kv.Value);
        output.WriteLine($"{same} of {before.Count} got the very same order again");
        Assert.True(same <= before.Count / 10, $"{same} of {before.Count} retried the very same thing at once");
    }

    [Fact]
    public void ForagersWithNowhereKnownGoOutRatherThanSearchHome()
    {
        var gm = Founded(70);
        gm.Think(new WorldSnapshot { HourOfDay = 9, TotalDays = 0.30, Knights = People(70, _ => null) }, new FlatTerrain());
        var forage = gm.CurrentOrders.Values.Where(o => o.Kind == OrderKind.Gather && o.ResourceKind == "food").ToList();
        Assert.NotEmpty(forage);
        // (Orders given before the castle site was chosen have no target: they look about where they stand.)
        Assert.All(forage.Where(o => o.Target != null), o => Assert.True(o.Target is V3 t && t.HorizontalDistanceTo(new V3(0, 100, 0)) > 15, $"{o} searches at home"));
        Assert.Contains(forage, o => o.Target != null);
    }

    [Fact]
    public void AHundredAndTwentyFiveSoulsFailingEverySecondThinkQuickly()
    {
        var gm = Founded(125);
        var sw = new Stopwatch();
        var times = new List<double>();
        for (int t = 0; t < 60; t++)
        {
            var snap = new WorldSnapshot { HourOfDay = 9, TotalDays = 0.3 + t * 0.0003, Knights = People(125, i => t % 2 == 1 ? "none found" : null) };
            sw.Restart();
            gm.Think(snap, new FlatTerrain());
            times.Add(sw.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        output.WriteLine($"Think: median {times[30]:0.0} ms, p90 {times[54]:0.0} ms, max {times[59]:0.0} ms");
        Assert.True(times[30] < 100, $"median {times[30]:0} ms");
    }

    /// <summary>How the brain's think grows with heads (Bill: no caps). Prints the numbers; asserts only that 500 stays under a second.</summary>
    [Fact]
    public void ThinkCostByHeadcount()
    {
        foreach (int n in new[] { 125, 250, 500, 1000, 2000, 4000 })
        {
            var gm = Founded(n);
            var times = new List<double>();
            var sw = new Stopwatch();
            for (int t = 0; t < 20; t++)
            {
                var snap = new WorldSnapshot { HourOfDay = 9, TotalDays = 0.3 + t * 0.0003, Knights = People(n, i => (t + i) % 3 == 0 ? "none found" : null) };
                sw.Restart();
                gm.Think(snap, new FlatTerrain());
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            output.WriteLine($"{n} souls: think median {times[10]:0.0} ms, p90 {times[18]:0.0} ms, max {times[19]:0.0} ms");
            output.WriteLine("   slowest: " + string.Join(", ", gm.PhaseMs.OrderByDescending(kv => kv.Value).Take(8).Select(kv => $"{kv.Key} {kv.Value:0.0}")));
            if (n == 1000) Assert.True(times[10] < 250, $"1000: median {times[10]:0} ms");
        }
    }
}

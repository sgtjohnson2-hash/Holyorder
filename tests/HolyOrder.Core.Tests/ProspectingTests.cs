using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Economy;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

/// <summary>Research 12-13: the prospecting pick (1.22.7 ItemProspectingPick density and node modes).</summary>
public class PropickTests
{
    private static readonly KnightState K1 = new() { EntityId = 1, Pos = new V3(1, 100, 0), Health = 15, MaxHealth = 15, Carried = new() { ["game:prospectingpick-copper"] = 1 } };
    private static (GrandMaster gm, FactionState s, Func<double, bool, ThinkResult> think) Setup()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 3;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(9));
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        ThinkResult T(double day, bool pick)
        {
            var snap = new WorldSnapshot
            {
                TotalDays = day, DayOfYear = 40, HourOfDay = 10, HomeChestExists = true, Season = 1,
                Knights = Enumerable.Range(1, 8).Select(i => new KnightState { EntityId = i, Pos = new V3(i, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1,
                    FreeSlots = 8, JobFinishedOrFailed = true, Weapon = WeaponProfile.Unarmed, HasPickaxe = true,
                    Carried = i == 1 && pick ? new() { ["game:prospectingpick-copper"] = 1 } : new() }).ToList(),
            };
            snap.Stockpile[EquipmentPolicy.FoodKey] = 100_000;
            return gm.Think(snap, new FlatTerrain());
        }
        return (gm, s, T);
    }

    [Fact]
    public void WithAPickTheGroundIsReadAtSpotsNotYetRead()
    {
        var (gm, s, T) = Setup();
        T(1, false);
        Assert.DoesNotContain(gm.LastJobs, j => j.Label == "Ranger: prospect with the pick");
        T(1.01, true);
        var job = Assert.Single(gm.LastJobs, j => j.Label == "Ranger: prospect with the pick");
        var first = job.Make(K1).Target!.Value;
        Assert.InRange(first.HorizontalDistanceTo(new V3(0, 100, 0)), 35, 45);
        s.Resources.Add(new ResourceMemory { Kind = GrandMaster.ProspectedKind, Pos = new BlockPos3((int)first.X, 100, (int)first.Z) });
        T(1.02, true);
        var next = Assert.Single(gm.LastJobs, j => j.Label == "Ranger: prospect with the pick").Make(K1).Target!.Value;
        Assert.True(next.HorizontalDistanceTo(first) >= 24);
    }

    [Fact]
    public void ADeepNodeGetsAStairThatRunsDownToIt()
    {
        var (gm, s, T) = Setup();
        var ore = new BlockPos3(70, 80, 15); // 20 down
        s.Resources.Add(new ResourceMemory { Kind = "copper", Pos = ore });
        T(1, false);
        var job = gm.LastJobs.First(j => j.Label.StartsWith("Mine (gather ore): follow the copper down"));
        var h = job.Make(K1).Target!.Value;
        int x = (int)Math.Floor(h.X), z = (int)Math.Floor(h.Z);
        var dirs = new (int dx, int dz)[] { (0, -1), (1, 0), (0, 1), (-1, 0) };
        var (dx, dz) = dirs[(int)((uint)(x * 31 + z) % 4)];
        // 20 steps of the stair from the head end beside the ore (at most 2 off sideways), 20 down.
        int ex = x + dx * 20, ez = z + dz * 20;
        Assert.True(Math.Abs(ex - ore.X) + Math.Abs(ez - ore.Z) <= 2, $"head {x},{z} ends at {ex},{ez}");
    }
}

/// <summary>Research 12-14: 1.22.7 crops die after 48 h below ColdDamageBelow and stop growing towards 0 °C.</summary>
public class SowingTests
{
    [Fact]
    public void SeedIsNotSownOutOfSowingWeather()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 3;
        s.Fields.Add(new FieldPlot { Name = "north field", Cells = Enumerable.Range(0, 8).Select(i => new BlockPos3(30 + i, 100, 30)).ToList() });
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(9));
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        void T(double day, int? sowable)
        {
            var snap = new WorldSnapshot
            {
                TotalDays = day, DayOfYear = 40, HourOfDay = 10, HomeChestExists = true, Season = 3, SowableSeeds = sowable, FieldsEmpty = 8,
                Knights = Enumerable.Range(1, 8).Select(i => new KnightState { EntityId = i, Pos = new V3(i, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1,
                    FreeSlots = 8, JobFinishedOrFailed = true, Weapon = WeaponProfile.Unarmed }).ToList(),
            };
            snap.Stockpile[EquipmentPolicy.FoodKey] = 100_000;
            snap.Stockpile["game:seeds-spelt"] = 20;
            gm.Think(snap, new FlatTerrain());
        }
        T(1, 0);
        Assert.DoesNotContain(gm.LastJobs, j => j.Label.StartsWith("Farm:"));
        T(1.01, 20);
        Assert.Contains(gm.LastJobs, j => j.Label.StartsWith("Farm:"));
    }
}

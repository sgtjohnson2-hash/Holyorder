using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Learning;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

/// <summary>
/// Research 12-09 (wiki Starter Guide, Guide:Cellar, forum "first 5 days" and "base layout"): players carry their stock
/// for the first days and make the reed chest when they reach a reed bed; they camp by the shore; food goes in a cellar.
/// </summary>
public class FoundingStoresTests
{
    private static (GrandMaster gm, FactionState s) Order(int completed)
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = completed;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0, estate: i <= 2 ? Estate.Noble : Estate.ManAtArms);
        return (gm, s);
    }

    private static void Tick(GrandMaster gm, double day, bool chest, int chests = 0, int planks = 0) => gm.Think(new WorldSnapshot
    {
        TotalDays = day, DayOfYear = 20, HourOfDay = 10, HomeChestExists = chest,
        Knights = Enumerable.Range(1, 8).Select(i => new KnightState { EntityId = i, Pos = new V3(i, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1,
            FreeSlots = 8, JobFinishedOrFailed = true, Weapon = WeaponProfile.Unarmed }).ToList(),
        Stockpile = { [EquipmentPolicy.FoodKey] = 100_000, ["game:chest-east"] = chests, ["game:plank-oak"] = planks }
    }, new FlatTerrain());

    [Fact]
    public void TheCampIsDoneWithoutItsChestAndTheChestIsStillSought()
    {
        var (gm, s) = Order(-1);
        var chest = s.Layout[0].Placements.Single(p => p.Material == Material.Chest);
        foreach (var p in s.Layout[0].Placements.Where(p => !ReferenceEquals(p, chest))) s.Placed.Add(FactionState.Key(p.Pos));
        Tick(gm, 1, chest: false);
        Assert.True(s.CompletedStage >= 0, "the camp waited on its chest");
        Assert.DoesNotContain(FactionState.Key(chest.Pos), s.Placed);
        Tick(gm, 1.01, chest: false);
        Assert.Contains("stores (no chest yet)", gm.StageWhy);
        // Once the chest stands, nothing more is said of it.
        Tick(gm, 1.02, chest: true);
        Assert.DoesNotContain("stores (no chest yet)", gm.StageWhy);
    }

    [Fact]
    public void TheCampGoesByTheReedsWhenTheyAreKnown()
    {
        var d = new Doctrine();
        var dry = new SiteSurvey { Center = new BlockPos3(0, 100, 0), Flatness = 0.9, WaterDistance = 30 };
        var shore = new SiteSurvey { Center = new BlockPos3(200, 100, 0), Flatness = 0.8, WaterDistance = 30 };
        Assert.Equal(dry, CastlePlanner.ChooseSite(new[] { dry, shore }, d));
        Assert.Equal(shore, CastlePlanner.ChooseSite(new[] { dry, shore }, d, new[] { new V3(210, 100, 5) }, new[] { new V3(190, 100, -10) }));
    }

    [Fact]
    public void TheHallHasACellarDugWithinReachAndItsChestComesAfter()
    {
        var layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        var hall = layout[3].Placements;
        var digs = hall.Where(p => p.Material == Material.Ditch).ToList();
        Assert.Equal(9 * 2 + 3 + 2 + 1, digs.Count);
        Assert.All(digs, p => Assert.InRange(p.Pos.Y, 97, 99)); // at most 3 under the turf: a man on the turf reaches it
        Assert.Equal(hall.Count, hall.Select(p => p.Pos).Distinct().Count()); // one placement per block
        var spot = Assert.Single(hall, p => p.Tag == CastlePlanner.CellarChestTag);
        Assert.Equal(97, spot.Pos.Y);
        // The cellar is clear of the hall's walls.
        var walls = hall.Where(p => p.Material is Material.WoodWall or Material.Roof or Material.Door).Select(p => (p.Pos.X, p.Pos.Z)).ToHashSet();
        Assert.DoesNotContain(digs, p => walls.Contains((p.Pos.X, p.Pos.Z)));

        // Nor does it cut into anything else in the bailey, for any size of Order or gate side.
        foreach (int n in new[] { 4, 8, 14, 30 })
            foreach (var gate in new[] { new V3(0, 0, 1), new V3(1, 0, 0), new V3(0, 0, -1), new V3(-1, 0, 0) })
            {
                var l = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, gate, n);
                var cellarCells = l[3].Placements.Where(p => p.Material == Material.Ditch).Select(p => (p.Pos.X, p.Pos.Z)).ToHashSet();
                var others = l.Where(st => st.Index != 3 && st.Index != 1).SelectMany(st => st.Placements).Select(p => (p.Pos.X, p.Pos.Z))
                    .Concat(CastlePlanner.Workshop(new BlockPos3(0, 100, 0), (_, _) => 100, gate, n).Values.Select(v => (v.X, v.Z)));
                Assert.True(cellarCells.Count > 0, $"no cellar for {n} gate {gate.X},{gate.Z}");
                Assert.DoesNotContain(others, c => cellarCells.Contains(c));
            }

        // After the hall is done the chest is planned on the dug spot.
        var (gm, s) = Order(3);
        foreach (var p in s.Layout.Take(4).SelectMany(st => st.Placements)) s.Placed.Add(FactionState.Key(p.Pos));
        var cellar = s.Layout[3].Placements.Single(p => p.Tag == CastlePlanner.CellarChestTag);
        Tick(gm, 2, chest: true, chests: 1); // a spare chest in store
        Assert.True(s.CellarChestPlanned);
        Assert.DoesNotContain(FactionState.Key(cellar.Pos), s.Placed);
        Assert.Contains(gm.LastJobs, j => j.Label == "Build Hall: the cellar's stores");

        // The doorway gets a door (the test catalog's door is two planks) once the Order has the makings in hand.
        var doorway = s.Layout[3].Placements.Single(p => p.Tag == CastlePlanner.CellarDoorTag);
        Assert.Equal(97, doorway.Pos.Y);
        Tick(gm, 2.01, chest: true, chests: 1, planks: 2);
        Assert.True(s.CellarDoorPlanned);
        Assert.Contains(gm.LastJobs, j => j.Label == "Build Hall: the cellar's door");
        s.Placed.Add(FactionState.Key(doorway.Pos)); // hung
        Tick(gm, 2.02, chest: true, chests: 1, planks: 2);
        Assert.DoesNotContain(gm.LastJobs, j => j.Label.Contains("cellar's door"));
    }
}

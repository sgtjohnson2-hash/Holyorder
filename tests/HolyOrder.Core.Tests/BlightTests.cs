using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

public class BlightTests
{
    private static GrandMaster Gm(FactionState s) => new(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(3));

    private static KnightState K(long id, double infection = 0) => new()
    {
        EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15, FreeSlots = 8, JobFinishedOrFailed = true, Satiety = 1, Infection = infection,
        HasAxe = true, HasKnife = true, Weapon = new WeaponProfile(WeaponClass.Polearm, "game:spear-generic-flint", 4, 3, 0, 1.0f, false, 0)
    };

    [Fact]
    public void HeartsAreBurnedFirstWithTorchesAndTheSickStayOff()
    {
        var gm = Gm(new FactionState { Home = new BlockPos3(0, 100, 0), CompletedStage = 1 });
        for (int i = 1; i <= 4; i++) gm.RegisterKnight(i, 0);
        var r = gm.Think(new WorldSnapshot
        {
            HourOfDay = 10, RealSeconds = 1, TotalDays = 2, HomeChestExists = true,
            Knights = { K(1), K(2), K(3), K(4, infection: 0.6) },
            Stockpile = { ["game:torch-basic-lit-up"] = 4, [EquipmentPolicy.FoodKey] = 100000, ["game:log-placed-oak-ud"] = 0 },
            Blight =
            {
                new BlightSighting { Pos = new BlockPos3(30, 100, 0), Size = 20 },
                new BlightSighting { Pos = new BlockPos3(50, 100, 5), Heart = true, Size = 1 }
            }
        }, new FlatTerrain());
        var burns = r.Orders.Where(o => o.Value.Kind == OrderKind.Burn).ToList();
        Assert.Contains(burns, o => o.Value.ResourceKind == "heart");
        Assert.DoesNotContain(burns, o => o.Key == 4);           // the sick man is not sent onto the rot
        Assert.Equal("the rot is in him", r.Orders[4].Reason);    // he is pulled back to rest
        Assert.Equal(2, gm.State.Blight.Count);
    }

    [Fact]
    public void SpiresBurnAtTheFootRotIsBurnedAndNobodyGoesUnderASporeCloud()
    {
        var gm = Gm(new FactionState { Home = new BlockPos3(0, 100, 0), CompletedStage = 1 });
        for (int i = 1; i <= 4; i++) gm.RegisterKnight(i, 0);
        var r = gm.Think(new WorldSnapshot
        {
            HourOfDay = 10, RealSeconds = 1, TotalDays = 2, HomeChestExists = true,
            Knights = { K(1), K(2), K(3), K(4) },
            Stockpile = { ["game:torch-basic-lit-up"] = 4, [EquipmentPolicy.FoodKey] = 100000 },
            Blight =
            {
                new BlightSighting { Pos = new BlockPos3(40, 100, 0), Tower = true, Size = 6 },
                new BlightSighting { Pos = new BlockPos3(-40, 101, 0), Tree = true, Size = 12 },
                new BlightSighting { Pos = new BlockPos3(60, 100, 30), Heart = true, Size = 1 },
                new BlightSighting { Pos = new BlockPos3(62, 103, 31), SporeCloud = true, Size = 1 }, // drifting over the heart
                new BlightSighting { Pos = new BlockPos3(-6, 102, 0), SporeCloud = true, Size = 1 }    // among the knights
            }
        }, new FlatTerrain());
        var burns = r.Orders.Values.Where(o => o.Kind == OrderKind.Burn).ToList();
        Assert.True(burns.Any(o => o.ResourceKind == "spire" && o.Target!.Value.X == 40.5), string.Join(" | ", r.Orders.Select(o => $"{o.Key}:{o.Value.Kind}:{o.Value.Reason}:{o.Value.Target}")) + " JOBS " + string.Join(" | ", gm.LastJobs.Select(j => j.Label)));
        Assert.DoesNotContain(burns, o => o.ResourceKind == "heart"); // not under the cloud
        Assert.DoesNotContain(gm.State.Blight.Values, b => b.Pos.Equals(new BlockPos3(62, 103, 31))); // a cloud is not a site
        // Those standing in the cloud walk out of it.
        var fled = r.Orders.Where(o => o.Value.Reason == "away from the spore cloud").ToList();
        Assert.NotEmpty(fled);
        Assert.All(fled, o => Assert.True(o.Value.Target!.Value.HorizontalDistanceTo(new V3(-5.5, 102, 0.5)) > GrandMaster.SporeCloudBerth));
        var tree = Assert.Single(gm.LastJobs, j => j.Label == "Burn the blight -40,101,0");
        Assert.Equal("rotted tree", tree.Make(K(3)).ResourceKind); // a rotted grove is blight to burn, at its lowest log
    }

    [Fact]
    public void WithoutTorchesTheyMakeTorchesFirst()
    {
        var gm = Gm(new FactionState { Home = new BlockPos3(0, 100, 0), CompletedStage = 1 });
        gm.RegisterKnight(1, 0);
        var r = gm.Think(new WorldSnapshot
        {
            HourOfDay = 10, RealSeconds = 1, TotalDays = 2, Knights = { K(1) }, Stockpile = { [EquipmentPolicy.FoodKey] = 100000 },
            Blight = { new BlightSighting { Pos = new BlockPos3(20, 100, 0), Size = 5 } }
        }, new FlatTerrain());
        Assert.DoesNotContain(r.Orders.Values, o => o.Kind == OrderKind.Burn);
    }

    [Fact]
    public void ThrallsAreHated()
    {
        Assert.True(new Learning.Doctrine().IsHated(Relations.GroupKeyFor("murmur:thrall", null)));
        Assert.Equal(Stance.Unclean, new Relations().Classify("murmur:crawler", null, false));
    }
}

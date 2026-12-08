using HolyOrder.Core;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

public class FleeTests
{
    [Fact]
    public void WithNoKeepSerfsRunAwayFromTheFightNotIntoIt()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = -1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        for (int i = 7; i <= 9; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        s.GrandMasterId = 1;
        var orcs = Enumerable.Range(0, 3).Select(i => Make.Orc(900 + i, 4 + i, 4, targeting: 7)).ToList();
        ThinkResult r = null!;
        for (int t = 0; t < 3; t++)
            r = gm.Think(new WorldSnapshot
            {
                TotalDays = 1 + t * 0.001, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100 + t,
                Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id - 5, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8,
                    Weapon = id <= 6 ? new WeaponProfile(WeaponClass.Melee, "game:spear-generic-flint", 4, 2.5f, 0, 1, false, 0) : WeaponProfile.Unarmed }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = orcs
            }, new FlatTerrain());
        var serfOrders = gm.CurrentOrders.Where(kv => kv.Key >= 7 && kv.Value.Reason == "serfs flee the fight").ToList();
        Assert.NotEmpty(serfOrders);
        foreach (var (id, o) in serfOrders)
        {
            var to = o.Combat!.FallBackTo!.Value;
            Assert.True(to.HorizontalDistanceTo(new V3(5, 100, 4)) > 15, $"serf {id} flees to {to}, still in the fight");
        }
    }
}

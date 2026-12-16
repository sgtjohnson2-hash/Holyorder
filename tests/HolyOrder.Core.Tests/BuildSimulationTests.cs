using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;
using Xunit.Abstractions;

namespace HolyOrder.Core.Tests;

/// <summary>
/// The castle, end to end: the Grand Master runs day after day against a stand-in world where every order succeeds
/// at once (gathering brings 16, building places the whole list, crafting makes the item from stock). It checks the
/// whole chain from founding to the stone castle: stages unlock in order, nothing stalls, materials are paid.
/// </summary>
public class BuildSimulationTests
{
    private readonly ITestOutputHelper log;
    public BuildSimulationTests(ITestOutputHelper log) { this.log = log; }

    private static readonly Dictionary<string, string> GatherYields = new()
    {
        ["wood"] = "game:log-placed-oak-ud", ["stones"] = "game:stone-granite", ["flint"] = "game:flint", ["sticks"] = "game:stick", ["food"] = "game:redmeat-cooked"
    };

    [Fact]
    public void FromFoundingToTheStoneCastle()
    {
        var book = new FakeRecipeBook();
        IMaterialCatalog materials = new FakeMaterials();
        var state = new FactionState { Home = new BlockPos3(0, 100, 0), CompletedStage = -1 };
        state.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        var gm = new GrandMaster(state, new Relations(), new EquipmentPolicy(), book, new[] { "grid", "knap" }, materials, new Rng(11));
        for (int i = 1; i <= 8; i++) gm.RegisterKnight(i, 0);
        var stock = new Dictionary<string, int>
        {
            ["game:log-placed-oak-ud"] = 50, ["game:stone-granite"] = 0, ["game:plank-oak"] = 42 /* +2 for the cellar door (0.8.142) */, ["game:chest-east"] = 20, ["game:torch-up"] = 40,
            ["game:bed-woodaged-head-north"] = 40, ["game:ladder-wood-north"] = 30, [EquipmentPolicy.FoodKey] = 1_000_000
        };
        var stageReachedAt = new Dictionary<int, int>();
        int placed = 0, gathered = 0;
        double day = 1.0;
        for (int tick = 0; tick < 6000 && state.CompletedStage < 5; tick++)
        {
            day += 0.002;
            double hour = 7 + (tick % 500) / 50.0; // working hours only, the nights are covered by other tests
            var knights = Enumerable.Range(1, 8).Select(i => new KnightState
            {
                EntityId = i, Pos = new V3(i, 100, 0), Health = 15, MaxHealth = 15, FreeSlots = 8, JobFinishedOrFailed = true,
                HasAxe = true, HasPickaxe = true, HasShovel = true, HasKnife = true, HasHoe = true, Satiety = 1,
                Weapon = new WeaponProfile(WeaponClass.Polearm, "game:spear-generic-flint", 4, 3, 0, 1.0f, false, 0)
            }).ToList();
            var r = gm.Think(new WorldSnapshot
            {
                TotalDays = day, DayOfYear = 20 + (int)day, HourOfDay = hour, RealSeconds = tick, Knights = knights, Stockpile = new(stock), ChestStock = new(stock), HomeChestExists = true
            }, new FlatTerrain());
            foreach (var o in r.Orders.Values)
            {
                switch (o.Kind)
                {
                    case OrderKind.Build:
                        foreach (var p in o.Placements!)
                        {
                            if (!MaterialRules.IsDig(p.Material) && materials.ItemForPlacement(p) is (string key, int q))
                            {
                                var have = stock.Keys.FirstOrDefault(k => Glob.Match(key, k) && stock[k] >= q);
                                if (have == null) continue; // the knight would come back with nothing placed
                                stock[have] -= q;
                            }
                            gm.ReportPlaced(p.Pos);
                            placed++;
                        }
                        break;
                    case OrderKind.Gather when o.ResourceKind != null && GatherYields.TryGetValue(o.ResourceKind, out var item):
                        stock[item] = stock.GetValueOrDefault(item) + 16;
                        gathered += 16;
                        break;
                    case OrderKind.Craft:
                        var rec = book.Recipes.FirstOrDefault(x => x.Id == o.RecipeId);
                        if (rec == null) break;
                        bool ok = rec.Inputs.All(i => i.IsTool || stock.Where(kv => Glob.Match(i.MatchKey, kv.Key)).Sum(kv => kv.Value) >= i.Quantity);
                        if (!ok) break;
                        foreach (var i in rec.Inputs.Where(i => !i.IsTool))
                        {
                            int left = i.Quantity;
                            foreach (var k in stock.Keys.Where(k => Glob.Match(i.MatchKey, k)).ToList())
                            { int n = Math.Min(left, stock[k]); stock[k] -= n; left -= n; if (left == 0) break; }
                        }
                        stock[rec.OutputKey] = stock.GetValueOrDefault(rec.OutputKey) + rec.OutputQuantity;
                        break;
                }
                gm.ReportJobDone(r.Orders.First(kv => kv.Value == o).Key, o);
            }
            if (!stageReachedAt.ContainsKey(state.CompletedStage)) stageReachedAt[state.CompletedStage] = tick;
        }
        foreach (var (s, t) in stageReachedAt.OrderBy(kv => kv.Key))
            log.WriteLine($"stage {s} ({(s >= 0 ? state.Layout[s].Name : "none")}) complete at think {t}");
        log.WriteLine($"placed {placed} blocks, gathered {gathered} items");
        Assert.True(state.CompletedStage >= 5, $"stalled at stage {state.CompletedStage}");
        // in order, never skipping
        var reached = stageReachedAt.Keys.Where(k => k >= 0).OrderBy(k => k).ToList();
        Assert.Equal(Enumerable.Range(0, reached.Count), reached);
    }
}

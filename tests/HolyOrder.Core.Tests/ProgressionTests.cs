using HolyOrder.Core.Building;
using HolyOrder.Core.Economy;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

/// <summary>The 1.22.7 progression: hunters' spears when food is short, reed roots once there is a fire, the tech milestones.</summary>
public class ProgressionTests
{
    private sealed class Book : IRecipeBook
    {
        private readonly FakeRecipeBook inner = new();
        public readonly List<RecipeOption> Extra = new()
        {
            // Real 1.22.7 shapes: the knapped stone axe is axe-{stone}; copper tools are cast heads + a stick.
            new("knap-axehead", "game:axehead-flint", 1, "knap", new() { new("game:flint", 1) }),
            new("grid-axe-stone", "game:axe-flint", 1, "grid", new() { new("game:axehead-flint", 1), new("game:stick", 1) }),
            new("cast-pick", "game:pickaxehead-copper", 1, "foundry", new() { new("game:nugget-nativecopper", 20) }) { Station = StationKind.Firepit },
            new("grid-pick", "game:pickaxe-copper", 1, "grid", new() { new("game:pickaxehead-copper", 1), new("game:stick", 1) }),
            new("cast-hammer", "game:hammerhead-copper", 1, "foundry", new() { new("game:nugget-nativecopper", 20) }) { Station = StationKind.Firepit },
            new("grid-hammer", "game:hammer-copper", 1, "grid", new() { new("game:hammerhead-copper", 1), new("game:stick", 1) }),
        };
        public IEnumerable<RecipeOption> WaysToMake(string k) => inner.WaysToMake(k).Concat(Extra.Where(r => Glob.Match(k, r.OutputKey)));
        public string? GatherKindFor(string k) => k == "game:nugget-nativecopper" ? "copper" : inner.GatherKindFor(k);
        public bool Matches(string m, string i) => Glob.Match(m, i);
    }

    private static GrandMaster Order(int men = 10, bool armed = false)
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 0;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new Book(), new[] { "grid", "knap", "foundry" }, new FakeMaterials(), new Rng(4));
        for (int i = 1; i <= men; i++) gm.RegisterKnight(i, 0);
        s.GrandMasterId = 1;
        gm.StrifeSettings.Enabled = false;
        return gm;
    }

    private static ThinkResult Tick(GrandMaster gm, double food, bool firepit, Dictionary<string, int>? stock = null, bool armed = false)
    {
        var st = new Dictionary<string, int>(stock ?? new()) { [EquipmentPolicy.FoodKey] = (int)food };
        return gm.Think(new WorldSnapshot
        {
            TotalDays = 1, DayOfYear = 20, HourOfDay = 10, HomeChestExists = true,
            StationsBuilt = firepit ? new HashSet<string> { StationKind.Firepit } : new(),
            Knights = gm.State.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15,
                FreeSlots = 8, Satiety = 1, JobFinishedOrFailed = true, HasAxe = true, HasKnife = true,
                Weapon = armed ? new WeaponProfile(WeaponClass.Polearm, "game:spear-generic-flint", 4, 3, 0, 1, false, 0) : WeaponProfile.Unarmed }).ToList(),
            Stockpile = st, ChestStock = new Dictionary<string, int>(st)
        }, new FlatTerrain());
    }

    [Fact]
    public void UnarmedBandShortOfFoodKnapsSpearsForTheHuntFirst()
    {
        var gm = Order();
        Tick(gm, food: 100, firepit: false);
        var spear = Assert.Single(gm.LastJobs.Where(j => j.Label.StartsWith("Make spears for the hunt")).Take(1));
        Assert.True(spear.Priority >= 6.5, $"spear priority {spear.Priority}");
    }

    [Fact]
    public void ArmedOrFedBandMakesNoHuntingSpears()
    {
        var gm = Order();
        Tick(gm, food: 100, firepit: false, armed: true);
        Assert.DoesNotContain(gm.LastJobs, j => j.Label.StartsWith("Make spears for the hunt"));
        var fed = Order();
        Tick(fed, food: 1_000_000, firepit: false);
        Assert.DoesNotContain(fed.LastJobs, j => j.Label.StartsWith("Make spears for the hunt"));
    }

    [Fact]
    public void ReedRootsAreDugOnlyOnceThereIsAFireToRoastThem()
    {
        var cold = Order();
        Tick(cold, food: 100, firepit: false);
        Assert.DoesNotContain(cold.LastJobs, j => j.Label == "Forage: dig reed roots");
        var warm = Order();
        Tick(warm, food: 100, firepit: true);
        Assert.Contains(warm.LastJobs, j => j.Label == "Forage: dig reed roots");
    }

    [Fact]
    public void TheCopperPickaxeIsTheFirstMilestoneAndWaitsForTheHearth()
    {
        var cold = Order();
        Tick(cold, food: 1_000_000, firepit: false);
        Assert.DoesNotContain(cold.LastJobs, j => j.Label.StartsWith("Tech:"));
        var warm = Order();
        Tick(warm, food: 1_000_000, firepit: true);
        Assert.Contains(warm.LastJobs, j => j.Label.StartsWith("Tech: copper pickaxe"));
        Assert.DoesNotContain(warm.LastJobs, j => j.Label.StartsWith("Tech: copper hammer"));
        // With a pick in the chest, the hammer is next.
        var next = Order();
        Tick(next, food: 1_000_000, firepit: true, stock: new() { ["game:pickaxe-copper"] = 1 });
        Assert.Contains(next.LastJobs, j => j.Label.StartsWith("Tech: copper hammer"));
    }

    [Fact]
    public void TheAxeTargetReachesTheKnappedStoneAxe()
    {
        var p = new RecipePlanner(new Book(), new[] { "grid", "knap" });
        var plan = p.Plan(new EquipmentPolicy().BootstrapTargets[GearSlot.Axe], 1, new Dictionary<string, int>());
        Assert.NotNull(plan);
    }
}

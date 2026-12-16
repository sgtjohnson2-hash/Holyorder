using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;

namespace HolyOrder.Core.Tests;

public class HusbandryTests
{
    private static (GrandMaster gm, FactionState s, V3 pen) PennedHerd(int knights, params AnimalSighting[] beasts)
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), CompletedStage = 3 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 6);
        foreach (var p in s.Layout.Take(4).SelectMany(x => x.Placements)) s.Placed.Add(FactionState.Key(p.Pos));
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= knights; i++) gm.RegisterKnight(i, 0);
        foreach (var k in s.Knights.Values.Where(k => k.EntityId > 1)) k.Estate = Estate.Serf;
        s.Paddocks.Add(CastlePlanner.Paddock(0, s.Home!.Value, (_, _) => 100, s.GateDirection, 6));
        foreach (var p in s.Paddocks[0].Placements) gm.ReportPlaced(p.Pos);
        V3 pen = s.Paddocks[0].Placements.First(p => p.Material == Material.Station).Pos.Center;
        foreach (var b in beasts) s.Herd[b.EntityId] = new KeptAnimal { EntityId = b.EntityId, Code = b.Code, Penned = true };
        return (gm, s, pen);
    }

    private static WorldSnapshot Snap(int knights, IEnumerable<AnimalSighting> beasts, int food = 100000, Action<WorldSnapshot>? more = null)
    {
        var w = new WorldSnapshot { TotalDays = 3, HourOfDay = 10, HomeChestExists = true, Animals = beasts.ToList(),
            Knights = Enumerable.Range(1, knights).Select(i => Make.Knight(i, axe: true, knife: true, idle: true)).ToList(),
            Stockpile = { [EquipmentPolicy.FoodKey] = food } };
        more?.Invoke(w);
        return w;
    }

    private static AnimalSighting Beast(long id, string code, V3 at, bool male) =>
        new() { EntityId = id, Code = code, Pos = at, CanLead = true, Male = male, Female = !male, Health = 10 + id % 7 };

    [Fact]
    public void AGroupOfSerfsIsMadeHerdsmen()
    {
        var (gm, s, pen) = PennedHerd(10);
        var pigs = Enumerable.Range(0, 14).Select(i => Beast(700 + i, "game:pig-eurasian-adult-" + (i % 2 == 0 ? "male" : "female"), pen, i % 2 == 0)).ToList();
        foreach (var b in pigs) s.Herd[b.EntityId] = new KeptAnimal { EntityId = b.EntityId, Code = b.Code, Penned = true };
        gm.Think(Snap(10, pigs), new FlatTerrain());
        // 14 beasts at 6 a man = 3 herdsmen, all serfs (the Grand Master, id 1, is not one).
        Assert.Equal(3, s.Herdsmen.Count);
        Assert.All(s.Herdsmen, id => Assert.Equal(Estate.Serf, s.Knights[id].Estate));
    }

    [Fact]
    public void SurplusMalesGoToTheTableNotTheBreedingFemales()
    {
        var (gm, s, pen) = PennedHerd(6);
        var herd = new List<AnimalSighting>();
        for (int i = 0; i < 3; i++) herd.Add(Beast(800 + i, "game:pig-eurasian-adult-male", pen, true));
        for (int i = 0; i < 4; i++) herd.Add(Beast(810 + i, "game:pig-eurasian-adult-female", pen, false));
        foreach (var b in herd) s.Herd[b.EntityId] = new KeptAnimal { EntityId = b.EntityId, Code = b.Code, Penned = true };
        var orders = new List<Order>();
        for (int t = 0; t < 3; t++) orders.AddRange(gm.Think(Snap(6, herd), new FlatTerrain()).Orders.Values);
        var slaughter = orders.Where(o => o.Kind == OrderKind.Hunt && o.Reason.StartsWith("slaughter")).ToList();
        Assert.NotEmpty(slaughter);
        // One male kept for four females: two males go, no female does.
        Assert.All(slaughter, o => Assert.InRange(o.TargetEntityId!.Value, 800, 802));
        Assert.True(slaughter.Select(o => o.TargetEntityId).Distinct().Count() <= 2);
    }

    [Fact]
    public void MothersInMilkAreMilkedWhenThereIsAPailAndABarrel()
    {
        var (gm, s, pen) = PennedHerd(4);
        var goat = new AnimalSighting { EntityId = 900, Code = "game:goat-alpine-adult-female", Pos = pen, CanLead = true, Female = true, Milkable = true, CanMilkNow = true, Health = 10 };
        s.Herd[900] = new KeptAnimal { EntityId = 900, Code = goat.Code, Penned = true };
        Order? milk = null;
        for (int t = 0; t < 3 && milk == null; t++)
            milk = gm.Think(Snap(4, new[] { goat }, more: w => { w.Stockpile["game:woodbucket"] = 1; w.StationsBuilt.Add("barrel"); }), new FlatTerrain())
                .Orders.Values.Concat(gm.CurrentOrders.Values).FirstOrDefault(o => o.Kind == OrderKind.Tend && o.Animal == AnimalTask.Milk);
        Assert.NotNull(milk);
        Assert.Equal(900, milk!.TargetEntityId);
    }

    [Fact]
    public void WildBeastsThatWontTakeARopeAreTrapped()
    {
        var (gm, s, pen) = PennedHerd(4);
        // A wild generation-0 sheep: the rope won't take (CanLead false), a crate trap will.
        var wild = new AnimalSighting { EntityId = 950, Code = "game:sheep-bighorn-adult-female", Pos = new V3(40, 100, 40), CanLead = false, Female = true, TrapLarge = true, Health = 10 };
        Order? set = null;
        for (int t = 0; t < 3 && set == null; t++)
            set = gm.Think(Snap(4, new[] { wild }, more: w => { w.Stockpile["game:trapcrate-wood"] = 1; w.Stockpile["game:grain-spelt"] = 10; }), new FlatTerrain())
                .Orders.Values.Concat(gm.CurrentOrders.Values).FirstOrDefault(o => o.Kind == OrderKind.Tend && o.Animal == AnimalTask.SetTrap);
        Assert.NotNull(set);
        Assert.Equal("game:trapcrate-*", set!.ResourceKind);
        Assert.Single(s.Traps);
        Assert.DoesNotContain(gm.CurrentOrders.Values, o => o.Kind == OrderKind.Tend && o.Animal == AnimalTask.Lead && o.TargetEntityId == 950);
    }

    [Fact]
    public void HungryFieldsGetFertiliserFromStore()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), CompletedStage = 3 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 6);
        foreach (var p in s.Layout.Take(4).SelectMany(x => x.Placements)) s.Placed.Add(FactionState.Key(p.Pos));
        s.Fields.Add(new FieldPlot { Name = "north field", Demesne = true, Cells = Enumerable.Range(0, 9).Select(i => new BlockPos3(20 + i % 3, 99, 20 + i / 3)).ToList() });
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(5));
        for (int i = 1; i <= 3; i++) gm.RegisterKnight(i, 0);
        var seen = new List<Order>();
        for (int t = 0; t < 3; t++)
        {
            var r = gm.Think(new WorldSnapshot { TotalDays = 10 + t * 0.01, DayOfYear = 40, DaysPerMonth = 9, HourOfDay = 10, HomeChestExists = true, FieldsHungry = 4,
                Knights = Enumerable.Range(1, 3).Select(i => Make.Knight(i, axe: true, knife: true, idle: true)).ToList(),
                Stockpile = { [EquipmentPolicy.FoodKey] = 100000, ["game:bonemeal"] = 6 } }, new FlatTerrain());
            seen.AddRange(r.Orders.Values.Concat(gm.CurrentOrders.Values));
        }
        // No hoe, no seed, nothing ripe: only the fertiliser in store sends anyone to the fields.
        Assert.Contains(gm.LastJobs, j => j.Label.StartsWith("Farm"));
    }
}

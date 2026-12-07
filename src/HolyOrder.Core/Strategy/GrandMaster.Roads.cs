using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Strategy;

/// <summary>Road and logistics settings (the mod copies them from its config).</summary>
public sealed class RoadRules
{
    /// <summary>A waystation every this many blocks of road (none on shorter roads).</summary>
    public int WaystationEvery = 40;
    /// <summary>Below 0 = no limit (one every WaystationEvery blocks).</summary>
    public int MaxWaystationsPerRoad = -1;
    /// <summary>Days a man holds a waystation before he is relieved.</summary>
    public double PostDays = 3;
    /// <summary>Days of food a fief's chest should hold for its people before carts... before porters carry more.</summary>
    public double FiefFoodDays = 3;
}

public sealed partial class GrandMaster
{
    public RoadRules RoadSettings { get; } = new();

    /// <summary>The fief's own chest (from its camp), if it has been placed.</summary>
    private BlockPos3? FiefChest(Fief f)
    {
        var chest = f.Layout.FirstOrDefault()?.Placements.FirstOrDefault(p => p.Material == Material.Chest);
        return chest != null && state.Placed.Contains(FactionState.Key(chest.Pos)) ? chest.Pos : null;
    }

    private V3 GatePoint(V3 center, V3 towards, double r) => center + (towards - center).HorizontalNormalized() * r;

    /// <summary>
    /// Roads from the motherhouse to each fief, once the fief's ringwork stands; waystations along them; a man posted
    /// to each in rotation; riders on the roads; and porters carrying food and goods between the chests.
    /// One road's works are planned per think.
    /// </summary>
    private void PlanRoads(WorldSnapshot snap, List<KnightState> alive, List<Job> jobs)
    {
        if (HomeV is not V3 home || lastTerrain == null) return;
        var rr = RoadSettings;
        double now = snap.TotalDays;

        // Lay out roads to fiefs with a ringwork.
        foreach (var f in state.Fiefs.Where(f => f.CompletedStage >= 1 && state.Roads.All(r => r.To != f.Name)))
        {
            var from = GatePoint(home, f.Center.Center, 16);
            var to = GatePoint(f.Center.Center, home, 12);
            state.Roads.Add(new RoadWork { To = f.Name, Cells = CastlePlanner.Road(from, to, lastTerrain.GroundY) });
            D.Note($"A road is surveyed from the motherhouse to {f.Name}.");
        }
        state.Roads.RemoveAll(r => state.Fiefs.All(f => f.Name != r.To));

        // Build: the first unfinished road, in stretches.
        var road = state.Roads.FirstOrDefault(r => !r.Done);
        if (road != null)
        {
            var stretch = road.Cells.Where(c => !state.Placed.Contains(FactionState.Key(c.Pos))).Take(24).ToList();
            if (stretch.Count == 0 || !PlanPlacements(stretch, $"road to {road.To}", 2.3, snap, jobs, $"Build the road to {road.To}"))
            {
                if (road.Cells.All(c => state.Placed.Contains(FactionState.Key(c.Pos))))
                {
                    road.Done = true;
                    D.Note($"The road to {road.To} is finished.");
                    // Waystations along it.
                    int n = road.Cells.Count / Math.Max(10, rr.WaystationEvery);
                    if (rr.MaxWaystationsPerRoad >= 0) n = Math.Min(rr.MaxWaystationsPerRoad, n);
                    for (int i = 1; i <= n; i++)
                    {
                        var c = road.Cells[road.Cells.Count * i / (n + 1)].Pos;
                        var at = new BlockPos3(c.X + 3, c.Y + 1, c.Z + 3); // beside the road, not on it
                        state.Waystations.Add(new Waystation { Name = $"{road.To} road, post {i}", Road = road.To, Center = at, Layout = CastlePlanner.Waystation(at, lastTerrain.GroundY) });
                    }
                }
            }
        }
        foreach (var w in state.Waystations.Where(w => !w.Done).Take(1))
            if (!PlanPlacements(w.Layout.Placements, w.Name, 2.4, snap, jobs, $"Build the waystation, {w.Name}"))
            {
                w.Done = true;
                D.Note($"The waystation on the {w.Name} is raised.");
            }

        // Garrisons: one man-at-arms of the motherhouse holds each finished waystation, relieved every few days.
        foreach (var w in state.Waystations.Where(w => w.Done))
        {
            var holder = w.GarrisonId is long g && state.Knights.TryGetValue(g, out var gp) ? gp : null;
            if (holder != null && now - w.PostedSinceDays < rr.PostDays) continue;
            if (holder != null) holder.PostedAt = null;
            var relief = state.Knights.Values.Where(p => p.Estate is Estate.ManAtArms or Estate.Sergeant && p.Adult && p.FiefName == null && p.PostedAt == null
                                                         && p.EntityId != holder?.EntityId && alive.Any(k => k.EntityId == p.EntityId))
                .OrderBy(p => p.Estate.Rank()).ThenBy(p => rng.NextDouble()).FirstOrDefault();
            if (relief == null) { if (holder != null) holder.PostedAt = w.Name; continue; } // nobody to relieve him: he stays
            relief.PostedAt = w.Name;
            w.GarrisonId = relief.EntityId;
            w.PostedSinceDays = now;
        }
        foreach (var w in state.Waystations.Where(w => w.Done && w.GarrisonId != null))
        {
            long gid = w.GarrisonId!.Value; var c = w.Center.Center; var name = w.Name;
            jobs.Add(new Job { Label = $"Hold {w.Name}", Priority = 3, Fief = "post:" + w.Name, CanDo = k => k.EntityId == gid, PracticeKey = "patrol",
                Make = _ => PatrolOrder($"hold the {name}", center: c) });
        }

        // Road patrols: riders from the motherhouse along each finished road and back.
        bool threat = state.Intel.Values.Any(i => now - i.LastSeenDays < 2);
        foreach (var r in state.Roads.Where(r => r.Done))
        {
            var wps = r.Cells.Where((_, i) => i % 15 == 0).Select(c => c.Pos.Center).ToList();
            if (wps.Count < 2) continue;
            var there = wps.Concat(Enumerable.Reverse(wps)).ToList();
            jobs.Add(new Job { Label = $"Ride the road to {r.To}", Priority = threat ? 3.2 : 1.6, Slots = 1, PracticeKey = "patrol",
                Affinity = t => 0.4 + t.Discipline * 0.5 + t.Curiosity * 0.2, CanDo = k => state.Knights[k.EntityId].IsFighter,
                Make = _ => new Order { Kind = OrderKind.Patrol, Waypoints = there, Target = there[0], Mounted = true, Reason = $"ride the road to {r.To}" } });
        }

        // Logistics: porters from the motherhouse carry food to fiefs that are short, and the goods their works need.
        foreach (var f in state.Fiefs)
        {
            if (FiefChest(f) is not BlockPos3 fc || state.Home is not BlockPos3 hc0) continue;
            var homeChest = HomeChestPos ?? hc0;
            var stock = snap.FiefStock.TryGetValue(f.Name, out var st) ? st : new Dictionary<string, int>();
            int people = state.Knights.Values.Count(p => p.FiefName == f.Name);
            double fiefFood = stock.TryGetValue(EquipmentPolicy.FoodKey, out int ff) ? ff : 0;
            double homeFood = snap.Stockpile.TryGetValue(EquipmentPolicy.FoodKey, out int hf) ? hf : 0;
            double want = equipment.SatietyPerKnightPerDay * people * rr.FiefFoodDays;
            if (fiefFood < want && homeFood > want * 2)
                jobs.Add(new Job { Label = $"Carry food to {f.Name}", Priority = fiefFood < want / 3 ? 4.5 : 3, Slots = 1, PracticeKey = "trade", Where = homeChest.Center,
                    CanDo = k => k.FreeSlots >= 4,
                    Make = _ => new Order { Kind = OrderKind.Haul, ResourceKind = "food", Quantity = 32, Waypoints = new() { homeChest.Center }, Target = fc.Center, Reason = $"carry food to {f.Name}" } });
            // Goods for the fief's current works that the motherhouse has and the fief doesn't.
            int next = f.CompletedStage + 1;
            if (next >= f.Layout.Count) continue;
            var need = new Dictionary<string, int>();
            foreach (var p in f.Layout[next].Placements.Where(p => !MaterialRules.IsDig(p.Material) && !state.Placed.Contains(FactionState.Key(p.Pos))))
                if (materials.ItemForPlacement(p) is (string key, int q)) need[key] = need.GetValueOrDefault(key) + q;
            foreach (var (key, q) in need)
            {
                int short_ = q - CountMatching(stock, key);
                int spare = CountMatching(snap.ChestStock, key);
                if (short_ <= 0 || spare < 8) continue;
                var k2 = key;
                jobs.Add(new Job { Label = $"Carry {key.Split(':').Last().TrimEnd('*', '-')} to {f.Name}", Priority = 2.8, Slots = 1, PracticeKey = "trade", Where = homeChest.Center,
                    CanDo = k => k.FreeSlots >= 4,
                    Make = _ => new Order { Kind = OrderKind.Haul, ResourceKind = k2, Quantity = Math.Min(64, Math.Min(short_, spare)), Waypoints = new() { homeChest.Center }, Target = fc.Center, Reason = $"carry goods to {f.Name}" } });
                break; // one load at a time per fief
            }
        }
    }

    /// <summary>The motherhouse chest as the mod reported it (falls back to the camp chest in the layout).</summary>
    private BlockPos3? HomeChestPos => state.Layout.Count > 0 ? state.Layout[0].Placements.FirstOrDefault(p => p.Material == Material.Chest)?.Pos : null;
}

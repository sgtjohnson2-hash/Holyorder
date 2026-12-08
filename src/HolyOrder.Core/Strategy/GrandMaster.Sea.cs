using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// Fishing, ships, and exploring. A dock on the nearest shore; fishing when the larder needs it; a ship once the
/// castle stands and there is somewhere to go; explorers mapping the coast and the land beyond, by sea, by horse
/// or on foot; ferrying the host across water when the enemy can't be reached by land.
/// </summary>
public sealed partial class GrandMaster
{
    public const string ShipKey = "holyorder:ship-*";
    private readonly HashSet<string> unreachable = new();

    private static string Cell(V3 p, int size = 64) => $"{Math.Floor(p.X / size)},{Math.Floor(p.Z / size)}";

    private void PlanSea(WorldSnapshot snap, List<KnightState> alive, double foodDays, List<Job> jobs)
    {
        if (state.Home is not BlockPos3 home) return;
        if (state.Dock == null && snap.ShoreNearHome is BlockPos3 shore)
        {
            state.Dock = shore;
            D.Note($"Water lies near: we will keep boats at {shore}.");
        }

        // Fishing: a quiet job that feeds the Order without risk. Needs a rod and bait.
        // Where a shoal was seen lately, else the dock, else the nearest water.
        V3? shoal = state.Resources.Where(r => r.Kind == "fish" && snap.TotalDays - r.SeenDays < 1 && r.Failures < 3 && r.Pos.Center.HorizontalDistanceTo(home.Center) < 120)
            .OrderBy(r => r.Pos.Center.HorizontalDistanceTo(home.Center)).Select(r => (V3?)r.Pos.Center).FirstOrDefault();
        V3? fishingSpot = shoal ?? state.Dock?.Center ?? (snap.WaterSeen.Count > 0 ? snap.WaterSeen.OrderBy(w => w.HorizontalDistanceTo(home.Center)).First() : null);
        if (fishingSpot is V3 spot && spot.HorizontalDistanceTo(home.Center) < 120 && foodDays < 8)
        {
            bool rod = Have(snap.Stockpile, equipment.FishingRodPatterns) > 0;
            if (!rod)
            {
                var plan = equipment.FishingRodPatterns.Select(p => CachedPlan(snap, p, 1)).FirstOrDefault(p => p != null);
                if (plan != null) AddPlanJobs(plan, foodDays < 3 ? 3.5 : 2, "Fishing rod", jobs);
            }
            else if (Have(snap.Stockpile, equipment.BaitPatterns) > 0)
            {
                jobs.Add(new Job { Label = "Fish", Priority = foodDays < 2 ? 5.5 : foodDays < 4 ? 3.5 : 1.8, Slots = 2, PracticeKey = "fish", Where = spot,
                    Affinity = t => 0.6 + t.Diligence * 0.2 + (1 - t.Zeal) * 0.3,
                    Make = _ => new Order { Kind = OrderKind.Fish, Target = spot, Reason = "the larder needs fish" } });
            }
        }

        // Shipbuilding: once the hall stands and water is at hand, and the Order is big enough to crew a ship.
        var fleet = snap.Boats.Where(b => !b.UnderConstruction).ToList();
        state.Fleet = fleet.Select(b => b.EntityId).ToList();
        bool wantShip = state.Dock != null && state.CompletedStage >= 3 && alive.Count >= 5 && fleet.Count < 1 + alive.Count / 10;
        if (wantShip)
        {
            var plan = CachedPlan(snap, ShipKey, 1);
            if (plan != null) AddPlanJobs(plan, 2.2 + (unreachable.Count > 0 ? 1.5 : 0), "Shipwright", jobs);
        }

        PlanExploration(snap, alive, fleet, jobs);
    }

    /// <summary>
    /// Explorers go where the Order has not been: unexplored coast by ship, unexplored land by horse or foot,
    /// in rings outward from home. What they see (resources, enemies, sites) feeds memory through perception.
    /// </summary>
    private void PlanExploration(WorldSnapshot snap, List<KnightState> alive, List<BoatSighting> fleet, List<Job> jobs)
    {
        foreach (var k in alive) state.Explored[Cell(k.Pos)] = snap.TotalDays;
        if (state.Home is not BlockPos3 home || state.CompletedStage < 2 || alive.Count < 4) return;
        if (jobs.Any(j => j.Label.StartsWith("Explore"))) return;

        // By sea: follow water cells we've seen but not visited.
        var boat = fleet.FirstOrDefault(b => b.Occupied == 0);
        if (boat != null)
        {
            var coast = snap.WaterSeen.Where(w => !state.Explored.ContainsKey(Cell(w)) && D.Danger.At(w, snap.TotalDays) < 1.5)
                .OrderBy(w => w.HorizontalDistanceTo(boat.Pos)).Take(4).ToList();
            if (coast.Count > 0)
            {
                var route = coast.Append(boat.Pos).ToList(); // and back to the dock
                jobs.Add(new Job { Label = "Explore the coast", Priority = 1.6, Slots = Math.Min(2, Math.Max(1, boat.Seats)), PracticeKey = "sail",
                    Affinity = t => 0.2 + t.Curiosity * 1.2 + t.Courage * 0.3,
                    Make = _ => new Order { Kind = OrderKind.Sail, BoatId = boat.EntityId, Waypoints = route, Target = route[0], Reason = "chart the coast" } });
                return;
            }
        }

        // By land: the nearest unexplored cell in the next ring out, preferring safe ground.
        for (int ring = 2; ring <= 6; ring++)
        {
            var cells = Enumerable.Range(0, 8 * ring).Select(i =>
            {
                double a = 2 * Math.PI * i / (8 * ring);
                return home.Center + new V3(Math.Cos(a), 0, Math.Sin(a)) * (ring * 64);
            }).Where(c => !state.Explored.ContainsKey(Cell(c)) && D.Danger.At(c, snap.TotalDays) < 1.5).ToList();
            if (cells.Count == 0) continue;
            var dest = cells[rng.Next(cells.Count)];
            jobs.Add(new Job { Label = "Explore the land", Priority = 1.4, Slots = 1, PracticeKey = "scout",
                Affinity = t => 0.2 + t.Curiosity * 1.2,
                CanDo = k => k.HealthFraction > 0.7 && k.Weapon.Class != Tactics.WeaponClass.None,
                Make = k => new Order { Kind = OrderKind.Explore, Waypoints = new() { dest, home.Center }, Target = dest, Mounted = true, Reason = "see what lies beyond" } });
            return;
        }
    }

    /// <summary>Remember places we could not walk to; a crusade there goes by ship.</summary>
    private void LearnUnreachable(KnightState k)
    {
        if (k.LastJobFailure == null || !k.LastJobFailure.Contains("no path")) return;
        if (current.TryGetValue(k.EntityId, out var o) && o.Target is V3 t) unreachable.Add(Cell(t));
    }

    private bool Unreachable(V3 p) => unreachable.Contains(Cell(p));
}

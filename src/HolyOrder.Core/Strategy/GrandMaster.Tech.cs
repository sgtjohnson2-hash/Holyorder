using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// The tech ladder an experienced Vintage Story player climbs, as explicit milestones (1.22.7, see
/// docs/progression.md). The gear ladders in PlanArmoury only start once the ringwork stands and only for fighters;
/// these are the tools that open whole branches of the game, wanted as soon as their prerequisites exist:
///   copper pickaxe (cast in a fired clay mold from surface copper) -> mine ore, clay, stone;
///   copper hammer -> smithing, once there is an anvil;
///   copper anvil (900 units in the anvil mold) -> saws, chisels, nails (wooden chests), plates;
///   copper saw -> planks -> barrels, troughs, buckets, henboxes, doors;
///   bronze pickaxe -> iron ore; then the bloomery.
/// Each is planned through the real recipes; if the land or the crafts can't reach it yet, nothing is added.
/// </summary>
public sealed partial class GrandMaster
{
    private void PlanTech(WorldSnapshot snap, List<KnightState> alive, List<Job> jobs)
    {
        if (state.Home == null || !snap.HomeChestExists || equipment.TechMilestones.Count == 0) return;
        bool fire = stationsBuilt.Contains(StationKind.Firepit) || snap.StationsBuilt.Contains(StationKind.Firepit);
        if (!fire) return; // nothing past knapping happens without a hearth: no kiln, no casting, no cooking
        int added = 0;
        foreach (var m in equipment.TechMilestones)
        {
            if (state.CompletedStage < m.MinStage) continue;
            bool Got(string pattern) => CountMatching(snap.Stockpile, pattern) > 0
                || alive.Any(k => k.Carried.Keys.Any(key => recipes.Matches(pattern, key)))
                || snap.StationsBuilt.Any(st => recipes.StationItem(StationKind.Family(st)) is string item
                                                && (recipes.Matches(item, pattern) || recipes.Matches(pattern, item)));
            if (Got(m.Target)) continue;
            if (m.After != null && !Got(m.After)) continue;
            var plan = CachedPlan(snap, m.Target, 1);
            if (plan == null) continue;
            AddPlanJobs(plan, m.Priority, m.Label, jobs);
            // One branch at a time, as a player works: the next milestone waits for this one's chain.
            if (++added >= 1) break;
        }
    }
}

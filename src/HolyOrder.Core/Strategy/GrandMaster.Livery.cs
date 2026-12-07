using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>Livery by rank: the crafted items each rank wears (the mod maps them to outfit codes). Empty = off.</summary>
public sealed class LiveryRules
{
    public Dictionary<string, List<string>> ItemsByRank = new();
}

public sealed partial class GrandMaster
{
    public LiveryRules LiverySettings { get; } = new();

    /// <summary>The livery rank a member dresses as: Ranger, Grand Master, Chaplain, Noble, Knight, Sergeant, ManAtArms, Squire; null for none.</summary>
    public string? LiveryRank(KnightProfile p) =>
        p.OutlawTitle != null || !p.Adult ? null
        : p.Ranger && p.Clergy == ClergyRank.None ? "Ranger"
        : state.GrandMasterId == p.EntityId ? "GrandMaster"
        : p.Office == Office.Chaplain || p.Clergy >= ClergyRank.Priest ? "Chaplain"
        : p.Clergy != ClergyRank.None ? null
        : p.Estate switch { Estate.Noble => "Noble", Estate.Knight => "Knight", Estate.Sergeant => "Sergeant", Estate.ManAtArms => "ManAtArms", Estate.Squire => "Squire", _ => null };

    /// <summary>
    /// Members without their rank's livery fetch it from the chest if it's there, else the Order makes it (cloth and
    /// twine, by the same recipes a player uses). Low priority: livery comes after food, arms and walls.
    /// </summary>
    private void PlanLivery(WorldSnapshot snap, List<KnightState> alive, List<Job> jobs)
    {
        if (LiverySettings.ItemsByRank.Count == 0 || !snap.HomeChestExists) return;
        var lacking = new Dictionary<string, List<long>>();
        foreach (var k in alive)
        {
            var rank = LiveryRank(state.Knights[k.EntityId]);
            if (rank == null || !LiverySettings.ItemsByRank.TryGetValue(rank, out var items)) continue;
            foreach (var item in items.Where(i => !k.Livery.Contains(i)))
                (lacking.TryGetValue(item, out var l) ? l : lacking[item] = new()).Add(k.EntityId);
        }
        foreach (var (item, who) in lacking.OrderByDescending(kv => kv.Value.Count).Take(3))
        {
            int inChest = CountMatching(snap.ChestStock, item);
            if (inChest > 0)
            {
                var ids = who.ToHashSet(); string code = item;
                jobs.Add(new Job { Label = $"Livery: fetch {Short(code)}", Priority = 1.4, Slots = Math.Min(inChest, who.Count), CanDo = k => ids.Contains(k.EntityId),
                    Make = _ => new Order { Kind = OrderKind.Equip, Target = HomeV, ResourceKind = "livery:" + code, Reason = $"put on the {Short(code)}" } });
                continue;
            }
            var plan = planner.Plan(item, Math.Min(who.Count, 2), snap.Stockpile);
            if (plan != null) AddPlanJobs(plan, 1.1, $"Make livery ({Short(item)})", jobs);
        }
    }
}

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
    /// <summary>Item code prefix of a house tabard (code of the arms follows); null = none made on this server.</summary>
    public string? HouseItemPrefix;
}

public sealed partial class GrandMaster
{
    public LiveryRules LiverySettings { get; } = new();

    /// <summary>The livery rank a member dresses as: Ranger, Grand Master, Chaplain, Noble, Knight, Sergeant, ManAtArms, Squire; null for none.</summary>
    public string? LiveryRank(KnightProfile p) =>
        p.OutlawTitle != null || !p.Adult ? null
        // A realm that broke away wears its king's colours, not the Order's: his nobles and his fighting men.
        : state.Polity == "kingdom" ? (p.Estate == Estate.Noble || p.IsFighter ? "House" : null)
        : p.Ranger && p.Clergy == ClergyRank.None ? "Ranger"
        : state.GrandMasterId == p.EntityId ? "GrandMaster"
        : p.Office == Office.Chaplain || p.Clergy >= ClergyRank.Priest ? "Chaplain"
        : p.Clergy != ClergyRank.None ? null
        : p.Estate switch { Estate.Noble => "Noble", Estate.Knight => "Knight", Estate.Sergeant => "Sergeant", Estate.ManAtArms => "ManAtArms", Estate.Squire => "Squire", _ => null };

    /// <summary>
    /// Members without their rank's livery fetch it from the chest if it's there, else the Order makes it (cloth and
    /// twine, by the same recipes a player uses). Low priority: livery comes after food, arms and walls.
    /// </summary>
    /// <summary>The ruling house's tabard (a rebel realm), when its arms have cloth; else null.</summary>
    public string? HouseLiveryItem() =>
        LiverySettings.HouseItemPrefix is string pre && state.GrandMasterId is long g && state.Knights.TryGetValue(g, out var ruler)
        && state.Houses.TryGetValue(ruler.Surname, out var h) && Heraldry.CodeOf(h.Arms) is string code ? pre + code : null;

    private void PlanLivery(WorldSnapshot snap, List<KnightState> alive, List<Job> jobs)
    {
        if ((LiverySettings.ItemsByRank.Count == 0 && LiverySettings.HouseItemPrefix == null) || !snap.HomeChestExists) return;
        var lacking = new Dictionary<string, List<long>>();
        string? tabard = HouseLiveryItem();
        foreach (var k in alive)
        {
            var rank = LiveryRank(state.Knights[k.EntityId]);
            List<string>? items = rank == "House" ? (tabard != null ? new List<string> { tabard } : null)
                : rank != null && LiverySettings.ItemsByRank.TryGetValue(rank, out var byRank) ? byRank : null;
            if (items == null) continue;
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
            var plan = CachedPlan(snap, item, Math.Min(who.Count, 2));
            if (plan != null) AddPlanJobs(plan, 1.1, $"Make livery ({Short(item)})", jobs);
        }
    }
}

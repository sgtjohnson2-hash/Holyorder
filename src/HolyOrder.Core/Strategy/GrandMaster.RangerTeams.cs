using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// Bill (12-08): Rangers range in teams of two or three, or groups of five, never alone. A team keeps together: the
/// first of them (the leader) takes the job, the rest go with him on the same errand, guard each other, hunt the same
/// beast and carry the finds home together. bench0883: raccoons and bears picked off lone Rangers one at a time.
/// </summary>
public sealed partial class GrandMaster
{
    private readonly List<List<long>> rangerTeams = new();
    /// <summary>The leader's order each follower was last given a copy of (so a copy is not re-issued every think).</summary>
    private readonly Dictionary<long, string> followedOrder = new();
    private bool teamsWary;
    private double rangerLostDays = double.NegativeInfinity;

    /// <summary>The Ranger teams as they stand (leader first).</summary>
    public IReadOnlyList<IReadOnlyList<long>> RangerTeams => rangerTeams;

    /// <summary>Team sizes for n Rangers: threes (twos to make it even), or fives when Rangers are being lost (with twos and threes for the rest). Never one, unless only one is left.</summary>
    public static List<int> RangerTeamSizes(int n, bool wary)
    {
        var sizes = new List<int>();
        if (n <= 0) return sizes;
        if (n == 1) { sizes.Add(1); return sizes; }
        if (wary)
        {
            int fives = n / 5, r = n % 5;
            if (r == 1 && fives > 0) { fives--; r += 5; } // 5k+1: two threes instead of a lone man
            for (int i = 0; i < fives; i++) sizes.Add(5);
            n = r;
            if (n == 0) return sizes;
            if (n == 1) { sizes.Add(1); return sizes; }
        }
        int t = (n + 2) / 3;
        for (int i = 0; i < t; i++) sizes.Add(n / t + (i < n % t ? 1 : 0));
        return sizes;
    }

    private void FormRangerTeams(WorldSnapshot snap)
    {
        bool wary = snap.TotalDays - rangerLostDays < 2;
        var rangers = state.Knights.Values.Where(p => p.Ranger && p.Adult).Select(p => p.EntityId).ToHashSet();
        foreach (var t in rangerTeams) t.RemoveAll(id => !rangers.Contains(id));
        rangerTeams.RemoveAll(t => t.Count == 0);
        bool someoneLeftOut = rangers.Any(id => !rangerTeams.Any(t => t.Contains(id)));
        bool alone = rangers.Count > 1 && rangerTeams.Any(t => t.Count < 2);
        if (!someoneLeftOut && !alone && wary == teamsWary) return;
        teamsWary = wary;
        // Rebuild: nearest men together, so a team does not first have to cross the map to meet.
        rangerTeams.Clear();
        V3 Where(long id) => posOf.TryGetValue(id, out var p) ? p : HomeV ?? new V3(0, 0, 0);
        var pool = rangers.OrderBy(id => id).ToList();
        foreach (int size in RangerTeamSizes(pool.Count, wary))
        {
            long seed = pool[0];
            var team = pool.OrderBy(id => id == seed ? -1 : Where(id).HorizontalDistanceTo(Where(seed))).Take(size).ToList();
            // The leader is the most practised at ranging.
            team = team.OrderByDescending(id => state.Knights[id].PracticeIn("scout") + state.Knights[id].PracticeIn("hunt")).ThenBy(id => id).ToList();
            pool.RemoveAll(team.Contains);
            rangerTeams.Add(team);
        }
    }

    private bool TeamFighting(long id, ThinkResult result) =>
        result.Orders.TryGetValue(id, out var o) ? o.Kind == OrderKind.Fight : current.TryGetValue(id, out var c) && c.Kind == OrderKind.Fight;

    /// <summary>A beast going for one of a team: the others (armed, within 30) fight it with him.</summary>
    private void GuardTheTeam(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        if (rangerTeams.Count == 0) return;
        var at = alive.ToDictionary(k => k.EntityId);
        foreach (var s in snap.Sightings)
        {
            if (s.Stance == Stance.Tolerated || s.TargetingEntityId is not long victim) continue;
            var team = rangerTeams.FirstOrDefault(t => t.Contains(victim));
            if (team == null || !at.TryGetValue(victim, out var vk)) continue;
            foreach (long id in team)
            {
                if (id == victim || !at.TryGetValue(id, out var k) || k.Weapon.Class == WeaponClass.None || TeamFighting(id, result)) continue;
                if (k.Pos.HorizontalDistanceTo(vk.Pos) > 30) continue;
                Assign(result, id, new Order { Kind = OrderKind.Fight, Reason = $"the {s.GroupKey} is on {state.Knights[victim].FirstName}: his team fights it",
                    Combat = new CombatOrder { BattleId = "team", Stance = CombatStance.Engage, TargetId = s.EntityId, Anchor = s.Pos, Facing = (s.Pos - k.Pos).HorizontalNormalized() } }, force: true);
            }
        }
    }

    /// <summary>After the jobs are given out: the followers go with their leader; a Ranger left alone stays by the camp.</summary>
    private void KeepRangerTeams(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        var at = alive.ToDictionary(k => k.EntityId);
        foreach (var team in rangerTeams)
        {
            var here = team.Where(at.ContainsKey).ToList();
            if (here.Count == 0) continue;
            if (team.Count == 1)
            {
                // The last Ranger does not range alone: he keeps within reach of the camp until there are others.
                long id = team[0];
                if (HomeV is V3 home && !TeamFighting(id, result) && current.TryGetValue(id, out var o) && o.Target is V3 t && t.HorizontalDistanceTo(home) > 70
                    && o.Kind is not (OrderKind.Eat or OrderKind.Rest))
                    Assign(result, id, PatrolOrder("no one to range with: he keeps near the camp", center: home), force: true);
                continue;
            }
            long leader = here[0];
            if (!current.TryGetValue(leader, out var lead)) continue;
            var lk = at[leader];
            foreach (long id in here.Skip(1))
            {
                var k = at[id];
                if (TeamFighting(id, result)) continue;
                if (current.TryGetValue(id, out var mine) && mine.Kind == OrderKind.Eat && !k.JobFinishedOrFailed) continue;
                if (lead.Kind is OrderKind.Fight or OrderKind.Eat or OrderKind.Idle) continue;
                double d = k.Pos.HorizontalDistanceTo(lk.Pos);
                bool fresh = result.Orders.TryGetValue(id, out var given) && !given.Reason.EndsWith("(with his team)");
                if (d > 24)
                {
                    // Too far apart: he goes to his leader first.
                    if (fresh || k.JobFinishedOrFailed || !(current.TryGetValue(id, out var cu) && cu.Reason == "keeps up with his team (with his team)"
                                                         && cu.Target is V3 ct && ct.HorizontalDistanceTo(lk.Pos) < 16))
                    {
                        Assign(result, id, new Order { Kind = OrderKind.MoveTo, Target = lk.Pos, Reason = "keeps up with his team (with his team)" }, force: true);
                        followedOrder.Remove(id);
                    }
                    continue;
                }
                if (followedOrder.TryGetValue(id, out var was) && was == lead.Id && !fresh && !k.JobFinishedOrFailed) continue;
                Order copy;
                if (followedOrder.GetValueOrDefault(id) == lead.Id)
                    // He has done his share of the leader's errand: he stays by him until the leader takes the next one.
                    copy = new Order { Kind = OrderKind.MoveTo, Target = lk.Pos + Offset(id), Reason = "stays by his team (with his team)" };
                else
                    copy = new Order
                    {
                        Kind = lead.Kind, Target = lead.Target is V3 lt ? lt + Offset(id) : null, TargetEntityId = lead.TargetEntityId, ResourceKind = lead.ResourceKind,
                        Quantity = lead.Quantity, RecipeId = lead.RecipeId, Waypoints = lead.Waypoints?.Select(w => w + Offset(id)).ToList(), Mounted = lead.Mounted,
                        Animal = lead.Animal, Priority = lead.Priority, Reason = lead.Reason + " (with his team)"
                    };
                Assign(result, id, copy, force: true);
                followedOrder[id] = lead.Id;
            }
        }
    }

    private static V3 Offset(long id) => new V3((id % 3) * 2 - 2, 0, (id / 3 % 3) * 2 - 2);
}

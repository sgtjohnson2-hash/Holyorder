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
    private readonly Dictionary<long, int> regroupFails = new();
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
        // The man with the prospecting pick leads his team (Bill 12-08: Rangers never range alone), so the team goes
        // where he reads the ground instead of him following their rounds (testkit08161: Matthias spent the run on team
        // moves and team fights and never prospected once).
        var pickMen = snap.Knights.Where(k => k.Carried.Keys.Any(x => Glob.Match(equipment.PropickItem, x))).Select(k => k.EntityId).ToHashSet();
        foreach (var t in rangerTeams)
            if (t.FirstOrDefault(pickMen.Contains) is long pm && pm != 0 && t[0] != pm) { t.Remove(pm); t.Insert(0, pm); }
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
            team = team.OrderByDescending(id => pickMen.Contains(id)).ThenByDescending(id => state.Knights[id].PracticeIn("scout") + state.Knights[id].PracticeIn("hunt")).ThenBy(id => id).ToList();
            pool.RemoveAll(team.Contains);
            rangerTeams.Add(team);
        }
    }

    private bool TeamFighting(long id, ThinkResult result) =>
        result.Orders.TryGetValue(id, out var o) ? o.Kind == OrderKind.Fight : current.TryGetValue(id, out var c) && c.Kind == OrderKind.Fight;

    /// <summary>Health below which a Ranger runs whatever the odds.</summary>
    public double RangerRunHealth { get; set; } = 0.5;

    /// <summary>
    /// Bill (12-09): Rangers are expert skirmishers and know when to run. Per team, against what is within 30 of them or
    /// going for one of them:
    /// - even odds or better: all shoot the same foe (the one on a teammate first, then the weakest), each giving ground
    ///   to his own side so they stay spread; blade only when it is on him (the mod's Skirmish stance);
    /// - worse odds, or raiders the Order hates near home: fall back shooting (toward the camp, drawing raiders onto the line);
    /// - far worse, a great beast (a bear-sized foe against a small team, any dragon), no arrows, or a Ranger lost lately:
    ///   run, scattered (each his own way, away from the foe), and the team gathers again after (KeepRangerTeams).
    /// A man badly hurt runs whatever the rest do. The odds are what they can see: health and weapon of each side.
    /// </summary>
    private void RangerSkirmish(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        var at = alive.ToDictionary(k => k.EntityId);
        bool lostLately = snap.TotalDays - rangerLostDays < 0.05;
        foreach (var team in rangerTeams)
        {
            var men = team.Where(at.ContainsKey).Select(id => at[id]).ToList();
            if (men.Count == 0) continue;
            // The team with the prospecting pick is out to read the ground, not to hunt (bench 0.8.175: Ranger Hugh,
            // the only pick, skirmished a warboar and a bear all 37 minutes and never prospected). It leaves a beast
            // alone unless it is on them or within 10, and from anything big it gets clear instead of standing.
            bool pickTeam = men.Any(m => m.Carried.Any(kv => kv.Value > 0 && Glob.Match(equipment.PropickItem, kv.Key)));
            var threats = snap.Sightings.Where(x => x.Stance == Stance.Unclean && !x.Tamed
                    && (x.TargetingEntityId is long t && team.Contains(t)
                        // bench08109: raccoons killed 7 Rangers who went to skirmish them. A small beast that is not going
                        // for one of them is left alone; only one on them is fought.
                        // (A pack is another matter: as many as the team, close, it is dealt with before it chooses.)
                        || (x.MaxHealth > 15 * 1.5 || PackNear(men)) && men.Any(m => m.Pos.HorizontalDistanceTo(x.Pos) < (pickTeam ? 10 : 30)))).ToList();
            if (threats.Count == 0) continue;
            bool PackNear(List<KnightState> ms) => snap.Sightings.Count(y => y.Stance == Stance.Unclean && !y.Tamed && y.MaxHealth <= 15 * 1.5
                                                   && ms.Any(m => m.Pos.HorizontalDistanceTo(y.Pos) < 30)) >= Math.Max(2, ms.Count);
            var centre = new V3(men.Average(m => m.Pos.X), men.Average(m => m.Pos.Y), men.Average(m => m.Pos.Z));
            var foeAt = new V3(threats.Average(x => x.Pos.X), threats.Average(x => x.Pos.Y), threats.Average(x => x.Pos.Z));
            double foe = threats.Sum(x => Math.Max(1, x.Health) * Math.Max(1, x.WeaponDamage));
            double us = men.Sum(m => Math.Max(1, m.Health) * Math.Max(1, m.Weapon.Damage) * (m.Weapon.CanShoot ? 2 : 1)); // a bow hits before it reaches them
            double odds = foe / Math.Max(1, us);
            bool arrows = men.Any(m => m.Weapon.CanShoot);
            bool great = threats.Any(x => x.GroupKey.Contains("dragon") || x.Code.Contains("dragon") || x.MaxHealth >= 25 * men.Count);
            // Drawing raiders onto the line only makes sense for raiders. A lone beast (a wild warboar) harried toward the
            // camp just brings it home (bench08111: 9 Rangers "harry the warboar back toward the camp").
            bool hatedRaid = D.IsHated(threats[0].GroupKey) && ThreatKind(threats[0].GroupKey) != "creatures" && HomeV is V3 hv0 && centre.HorizontalDistanceTo(hv0) < 200;
            double caution = lostLately ? 0.5 : 1;
            string what = threats.GroupBy(x => x.GroupKey).OrderByDescending(g => g.Count()).First().Key;
            // Small beasts (a raccoon, a fox, a wolf: no bigger than half again a man) are faster than a man: running
            // from one only gets him bitten in the back (bench0894: Odo and Konrad cut down running from raccoons). Against
            // those the team stands and shoots, and the one it is on uses his blade.
            // ...one or two of them against a team. A pack (as many as the team, or more) is not small (bench08104: seven
            // Rangers killed by wolves, four with knives in hand, standing to fight packs): fall back shooting toward the
            // camp, together (never scattered: a pack runs down a man alone).
            bool allSmall = threats.All(x => x.MaxHealth <= 15 * 1.5);
            bool pack = allSmall && threats.Count >= Math.Max(2, men.Count);
            bool smallOnly = allSmall && !pack;
            int mode = smallOnly ? 0 : pack ? 1
                     : great || pickTeam || !arrows && odds > 0.8 || odds > 3 * caution ? 2      // run (the pick team never stands to a big beast)
                     : odds > 1.2 * caution || hatedRaid ? 1                          // fall back shooting
                     : 0;                                                             // skirmish
            // The foe to shoot: whatever is on one of them, the weakest of those; else the weakest near.
            var focus = threats.Where(x => x.TargetingEntityId is long t && team.Contains(t)).OrderBy(x => x.Health).FirstOrDefault()
                        ?? threats.OrderBy(x => x.Health).ThenBy(x => x.Pos.HorizontalDistanceTo(centre)).First();
            V3 away = (centre - foeAt).HorizontalNormalized();
            if (double.IsNaN(away.X) || away.HorizontalLength < 0.5) away = HomeV is V3 h1 ? (h1 - centre).HorizontalNormalized() : new V3(1, 0, 0);
            if (double.IsNaN(away.X)) away = new V3(1, 0, 0);
            // Falling back: toward the camp if that is not toward the foe.
            // Falling back from a beast near home: away from the camp too, so it is not led in.
            bool beastNearHome = !hatedRaid && HomeV is V3 hb && foeAt.HorizontalDistanceTo(hb) < 120;
            V3 back = !beastNearHome && HomeV is V3 hv && (hv - centre).HorizontalLength > 10 && Dot(((hv - centre).HorizontalNormalized()), away) > -0.2 ? hv
                    : beastNearHome && HomeV is V3 hb2 && (centre - hb2).HorizontalLength > 1 && Dot((centre - hb2).HorizontalNormalized(), away) > -0.2 ? centre + (centre - hb2).HorizontalNormalized() * 50
                    : centre + away * 50;
            for (int i = 0; i < men.Count; i++)
            {
                var k = men[i];
                double lateral = men.Count == 1 ? 0 : -1 + 2.0 * i / (men.Count - 1);
                // Hurt: he gets out early (half his blood gone) from anything big; from a small beast he cannot outrun, he fights on.
                bool hurt = !allSmall && k.MaxHealth > 0 && k.Health / k.MaxHealth < RangerRunHealth;
                Order o;
                if (mode == 2 || hurt)
                {
                    // Scatter: each his own way, all away from it; they gather again once clear.
                    double ang = lateral * 40 * Math.PI / 180;
                    var dir = new V3(away.X * Math.Cos(ang) - away.Z * Math.Sin(ang), 0, away.X * Math.Sin(ang) + away.Z * Math.Cos(ang));
                    var to = k.Pos + dir * 50;
                    o = new Order { Kind = OrderKind.Fight, Reason = hurt && mode != 2 ? $"hurt: he runs from the {what}" : $"runs from the {what}: too much for them",
                        // The beast he runs from goes with the order: the mod keeps out of its sight, or puts water between them.
                        Combat = new CombatOrder { BattleId = "ranger", Stance = CombatStance.FallBack, FallBackTo = to, Anchor = to, Facing = dir * -1,
                            TargetId = threats.OrderBy(x => x.Pos.HorizontalDistanceTo(k.Pos)).First().EntityId } };
                }
                else
                    o = new Order { Kind = OrderKind.Fight, TargetEntityId = focus.EntityId,
                        Reason = mode == 1 ? (hatedRaid ? $"harries the {what} back toward the camp" : $"falls back shooting from the {what}") : $"skirmishes with the {what}",
                        Combat = new CombatOrder { BattleId = "ranger", Stance = CombatStance.Skirmish, TargetId = focus.EntityId, Anchor = k.Pos, Facing = (focus.Pos - k.Pos).HorizontalNormalized(),
                            SlotOffset = new V3(lateral, 0, 0), FallBackTo = mode == 1 ? back : null } };
                Assign(result, k.EntityId, o, force: true);
            }
        }
    }

    private static double Dot(V3 a, V3 b) => a.X * b.X + a.Z * b.Z;

    /// <summary>After the jobs are given out: the followers go with their leader; a Ranger left alone stays by the camp.</summary>
    private void KeepRangerTeams(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        var at = alive.ToDictionary(k => k.EntityId);
        foreach (var team in rangerTeams)
        {
            var here = team.Where(at.ContainsKey).ToList();
            if (here.Count == 0) continue;
            // One of them carries word of the chest's makings (Bill 12-09: vital at the start): the whole team goes home with him.
            if (!thinkSnap!.HomeChestExists && state.CompletedStage < 1 && HomeV is V3 hw
                && here.Any(id => !TeamFighting(id, result) && state.UntoldFinds.TryGetValue(id, out var uf) && uf.Any(x => x.Kind is "reeds" or "clay" && !Known(x.Kind))))
            {
                foreach (var id in here)
                {
                    if (TeamFighting(id, result)) continue;
                    var k = at[id];
                    bool going = current.TryGetValue(id, out var co) && co.Reason.StartsWith("bring word of the chest's makings");
                    if (going && !k.JobFinishedOrFailed) continue;
                    // The long way home (bench08114: Rangers 300-600 out, 10 stuck on "bring word" at the end): he goes in
                    // legs of 48 toward home; a leg that fails is tried again bent 50 degrees to one side, then the other,
                    // then straight on a fresh line, so a cliff or a lake is walked round instead of walked into.
                    int fails = going && k.LastJobFailure != null ? (wordFails.TryGetValue(id, out var wf) ? wf : 0) + 1 : 0;
                    wordFails[id] = fails;
                    var dir = (hw - k.Pos).HorizontalNormalized();
                    double dist = k.Pos.HorizontalDistanceTo(hw);
                    if (double.IsNaN(dir.X)) dir = new V3(1, 0, 0);
                    double ang = (fails % 4) switch { 1 => 50, 2 => -50, 3 => 90, _ => 0 } * Math.PI / 180;
                    var leg = new V3(dir.X * Math.Cos(ang) - dir.Z * Math.Sin(ang), 0, dir.X * Math.Sin(ang) + dir.Z * Math.Cos(ang));
                    V3 to = dist <= 56 ? hw + Offset(id) : k.Pos + leg * 48;
                    Assign(result, id, new Order { Kind = OrderKind.MoveTo, Target = to, Reason = fails > 0 ? "bring word of the chest's makings (another way)" : "bring word of the chest's makings" }, force: true);
                }
                continue;
            }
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
            // Strung out (one more than 40 from the leader): they all make for where the team stands in the middle, the
            // leader too, instead of the stragglers chasing a leader who keeps walking on (bench0898: "keeps up with his
            // team" failed 302 times). One who cannot get there after three tries leaves the team; the teams re-form.
            var far = here.Where(id => id != leader && !TeamFighting(id, result) && at[id].Pos.HorizontalDistanceTo(lk.Pos) > 40).ToList();
            // The leader reading the ground with the pick is not called back to a meeting: the team comes to him
            // (overnight 0.8.171: Osric held on "the team meets up" x22 and never prospected).
            bool leaderProspects = (result.Orders.TryGetValue(leader, out var lo) ? lo : lead).Kind == OrderKind.Prospect;
            if (far.Count > 0 && !TeamFighting(leader, result))
            {
                var meet = leaderProspects ? lk.Pos : new V3(here.Average(id => at[id].Pos.X), lk.Pos.Y, here.Average(id => at[id].Pos.Z));
                foreach (long id in here)
                {
                    if (leaderProspects && id == leader) continue;
                    var k = at[id];
                    if (TeamFighting(id, result)) continue;
                    if (k.JobFinishedOrFailed && k.LastJobFailure != null && current.TryGetValue(id, out var was0) && was0.Reason == "the team meets up")
                        regroupFails[id] = regroupFails.GetValueOrDefault(id) + 1;
                    if (regroupFails.GetValueOrDefault(id) >= 3) { team.Remove(id); regroupFails.Remove(id); continue; }
                    if (current.TryGetValue(id, out var cur) && cur.Reason == "the team meets up" && !k.JobFinishedOrFailed && cur.Target is V3 ct && ct.HorizontalDistanceTo(meet) < 16) continue;
                    if (k.Pos.HorizontalDistanceTo(meet) < 8) { if (!(current.TryGetValue(id, out var c2) && c2.Kind == OrderKind.Rest)) Assign(result, id, new Order { Kind = OrderKind.Rest, Target = k.Pos, Reason = "waits for his team" }, force: true); continue; }
                    Assign(result, id, new Order { Kind = OrderKind.MoveTo, Target = meet + Offset(id), Reason = "the team meets up" }, force: true);
                }
                continue;
            }
            foreach (long id in here) regroupFails.Remove(id);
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
                // A hunt is taken up only by a man who can shoot (bench08161: two Rangers of a hunt team killed by pigs
                // 80 s apart, one with his flint knife in hand: the team copied the leader's hunt, arrows or none).
                if (lead.Kind == OrderKind.Hunt && !k.Weapon.CanShoot)
                    copy = new Order { Kind = OrderKind.MoveTo, Target = lk.Pos + Offset(id) * 3, Reason = "stays back from the hunt (with his team)" };
                else if (lead.Kind == OrderKind.Prospect)
                    // Only the pick-holder reads the ground; the rest stand guard by him, bows ready.
                    copy = new Order { Kind = OrderKind.MoveTo, Target = (lead.Target ?? lk.Pos) + Offset(id) * 2, Reason = "guards the prospector (with his team)" };
                else if (followedOrder.GetValueOrDefault(id) == lead.Id)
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

    private readonly Dictionary<long, int> wordFails = new();

    private static V3 Offset(long id) => new V3((id % 3) * 2 - 2, 0, (id / 3 % 3) * 2 - 2);
}

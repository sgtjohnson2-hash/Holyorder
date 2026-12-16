using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// Giving up the camp (Bill: "strategies for having to abandon the camp, fleeing, setting up new camps and
/// restarting in groups as they search for each other").
///
/// When the camp can't be held (a wounded dragon burning it, a foe killing us there faster than we can answer, a lair
/// beast that keeps coming), the Grand Master gives the word. The people break into groups, each behind a lord or a
/// sergeant, families together, and run in different directions away from the danger, carrying what is in their
/// packs. Each group goes about a hundred blocks, makes a rough camp, forages and sleeps. Their scouts (a Ranger if
/// they have one) go looking for the others and for the meeting place the lords named. Groups only know of each other
/// when one of theirs actually sees one of the others; then the smaller walks over and joins the larger. After a
/// while in camp a group moves to the meeting place, so scattered groups drift together. When most are together
/// again, they found anew from where they stand. A group that has not found the rest after two days and has a lord
/// with it stays where it is and becomes a holding of its own, once the Order has a home again.
/// Everyone remembers the flight. Nothing is conjured: they carry what they carried and build what they can.
/// </summary>
public sealed partial class GrandMaster
{
    /// <summary>Blocks each group runs before making its first camp.</summary>
    public double RoutFleeDistance { get; set; } = 110;
    /// <summary>Blocks out to the meeting place.</summary>
    public double RoutRallyDistance { get; set; } = 220;
    /// <summary>How far a man can pick out another group (by eye, by day).</summary>
    public double RoutSightRange { get; set; } = 40;

    private readonly Queue<(double Day, V3 Pos)> homeDeaths = new();

    /// <summary>Is the camp lost? Decided by the Grand Master (or whoever leads) from what has happened at home.</summary>
    private void CheckRout(WorldSnapshot snap, List<KnightState> alive)
    {
        if (state.Rout != null || state.Home is not BlockPos3 home || state.CompletedStage >= 1 || alive.Count < 4) return;
        var hv = home.Center;
        foreach (var d in snap.Deaths.Where(d => d.Pos.HorizontalDistanceTo(hv) < 60 && d.KillerGroup != null)) homeDeaths.Enqueue((snap.TotalDays, d.Pos));
        while (homeDeaths.Count > 0 && snap.TotalDays - homeDeaths.Peek().Day > 0.25) homeDeaths.Dequeue();

        // The dragon we wounded is burning the camp.
        var burning = snap.Vendettas.FirstOrDefault(v => v.Phase == 3 && v.Target.HorizontalDistanceTo(hv) < 80);
        if (burning != null) { StartRout(snap, alive, "dragon", "dragon", burning.Target); return; }

        // Overrun: a quarter of us (at least four) killed at home in a quarter day, and the foe still there and too strong.
        var foes = snap.Sightings.Where(s => s.Stance == Stance.Unclean && !s.Tamed && s.Pos.HorizontalDistanceTo(hv) < 60).ToList();
        if (homeDeaths.Count >= Math.Max(4, (alive.Count + homeDeaths.Count) / 4) && foes.Count > 0
            && (marshal.Current?.Avoiding == true || marshal.Current?.StartRatio < 1))
        {
            var g = foes.GroupBy(s => s.GroupKey).OrderByDescending(x => x.Count()).First();
            StartRout(snap, alive, "overrun", g.Key, BattleCommander.Centroid(g.Select(s => s.Pos)));
        }
    }

    private void StartRout(WorldSnapshot snap, List<KnightState> alive, string cause, string? threat, V3 threatAt)
    {
        if (state.Home is not BlockPos3 home) return;
        var hv = home.Center;
        V3 away = (hv - threatAt).HorizontalNormalized();
        if (double.IsNaN(away.X) || away.HorizontalLength < 0.5) { double a = rng.NextDouble() * Math.PI * 2; away = new V3(Math.Cos(a), 0, Math.Sin(a)); }
        var rout = new RoutState { StartDays = snap.TotalDays, OldHome = hv, Cause = cause, Threat = threat, Rally = hv + away * RoutRallyDistance };

        // Leaders: the Grand Master, lords, then sergeants; one group per dozen souls, at most six.
        // Those of the camp: not the households away at their own fiefs.
        var members = alive.Where(k => state.Knights.TryGetValue(k.EntityId, out var mp) && mp.FiefName == null).ToList();
        var prof = members.ToDictionary(k => k.EntityId, k => state.Knights[k.EntityId]);
        var leaders = members.Where(k => prof[k.EntityId].Adult && (k.EntityId == state.GrandMasterId || prof[k.EntityId].Estate.IsLord() || prof[k.EntityId].Estate == Estate.Sergeant))
            .OrderByDescending(k => k.EntityId == state.GrandMasterId ? 100 : prof[k.EntityId].Estate.Rank()).ToList();
        if (leaders.Count == 0) leaders = members.Where(k => prof[k.EntityId].Adult).OrderByDescending(k => prof[k.EntityId].Estate.Rank()).Take(1).ToList();
        if (leaders.Count == 0) return;
        int n = Math.Clamp((int)Math.Round(members.Count / 12.0), 1, Math.Min(6, leaders.Count));
        leaders = leaders.Take(n).ToList();
        for (int i = 0; i < n; i++)
        {
            // Fan out from the line away from the danger: -60..+60 degrees.
            double spread = n == 1 ? 0 : (i / (double)(n - 1) - 0.5) * (Math.PI * 2 / 3);
            double ang = Math.Atan2(away.Z, away.X) + spread;
            rout.Groups.Add(new RoutGroup { Id = i, LeaderId = leaders[i].EntityId, Dir = new V3(Math.Cos(ang), 0, Math.Sin(ang)), Members = new() { leaders[i].EntityId } });
        }
        // Each soul goes with the nearest leader; a wife and children go with their husband or father if he leads.
        int cap = (int)Math.Ceiling(members.Count / (double)n) + 2;
        foreach (var k in members.Where(k => !leaders.Contains(k)).OrderBy(k => leaders.Min(l => l.Pos.HorizontalDistanceTo(k.Pos))))
        {
            var p = prof[k.EntityId];
            var family = rout.Groups.FirstOrDefault(g => g.LeaderId == p.SpouseId || g.LeaderId == p.FatherId || g.LeaderId == p.MotherId);
            var g = family ?? rout.Groups.Where(g => g.Members.Count < cap).OrderBy(g => leaders.First(l => l.EntityId == g.LeaderId).Pos.HorizontalDistanceTo(k.Pos)).FirstOrDefault() ?? rout.Groups[0];
            g.Members.Add(k.EntityId);
        }

        state.Rout = rout;
        state.AbandonedSites.Add(home);
        state.Home = null; state.Layout = new(); state.Fields = new(); state.Shelter = null; state.BandAt = null;
        finishedLists.Clear(); emptySurveys = 0; homeDeaths.Clear(); lairKills = 0;
        D.Danger.Add(threatAt, 2.0, snap.TotalDays);
        string why = cause switch { "dragon" => "the dragon burns it", "beast" => $"the {threat} of the lair will not let us be", _ => $"the {threat} have overrun it" };
        D.Note($"We give up the camp at {hv.X:0},{hv.Z:0}: {why}. We scatter in {n} companies and meet again {RoutRallyDistance:0} blocks to the {Compass(away)}.");
        foreach (var g in rout.Groups)
            if (state.Knights.TryGetValue(g.LeaderId, out var lp)) result_Speech(g.LeaderId, n > 1 ? $"With me! We meet again to the {Compass(away)}." : "Everyone with me! Leave what you can't carry!");
        if (MindsEnabled)
            foreach (var k in members)
                MindOf(prof[k.EntityId]).Remember(new Memory { Day = snap.TotalDays, Kind = "flight", Group = threat, X = hv.X, Z = hv.Z, Feeling = -0.6, Weight = 1.3,
                    Text = $"We fled our camp before {(cause == "dragon" ? "the dragon" : "the " + threat)}." });
    }

    private readonly List<(long Who, string Text)> routShouts = new();
    private void result_Speech(long who, string text) => routShouts.Add((who, text));

    /// <summary>Orders while scattered. Returns true while the rout lasts (normal planning waits).</summary>
    private bool RoutOrders(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        var rout = state.Rout;
        if (rout == null) return false;
        foreach (var (who, text) in routShouts) result.Speech.Add(new(who, text));
        routShouts.Clear();
        var byId = alive.ToDictionary(k => k.EntityId);
        bool night = snap.HourOfDay < 5 || snap.HourOfDay > 21;
        var live = rout.Groups.Where(g => g.MergedInto < 0).ToList();
        foreach (var g in live)
        {
            g.Members.RemoveAll(id => !state.Knights.ContainsKey(id));
            if (!byId.ContainsKey(g.LeaderId) && g.Members.Count > 0)
            {
                var next = g.Members.Where(byId.ContainsKey).Select(id => state.Knights[id]).Where(p => p.Adult).OrderByDescending(p => p.Estate.Rank()).FirstOrDefault();
                if (next != null) { g.LeaderId = next.EntityId; D.Note($"{next.Name} now leads what is left of the company."); }
            }
        }
        live.RemoveAll(g => g.Members.Count == 0);
        if (live.Count == 0) { state.Rout = null; return false; }
        // Born on the road, or back from elsewhere: with the largest company.
        foreach (var k in alive.Where(k => state.Knights.TryGetValue(k.EntityId, out var kp) && kp.FiefName == null && !live.Any(g => g.Members.Contains(k.EntityId))))
            live.OrderByDescending(g => g.Members.Count).First().Members.Add(k.EntityId);

        // Do any two companies see each other? Then the smaller walks over to the larger.
        foreach (var a in live.ToList())
            foreach (var b in live.ToList())
            {
                // Still running from the same place: not "finding" each other yet.
                if (a == b || a.MergedInto >= 0 || b.MergedInto >= 0 || a.Camp == null || b.Camp == null) continue;
                bool seen = a.Members.Where(byId.ContainsKey).Any(x => b.Members.Where(byId.ContainsKey).Any(y => byId[x].Pos.HorizontalDistanceTo(byId[y].Pos) < RoutSightRange)
                                                                   || b.Camp is V3 bc && byId[x].Pos.HorizontalDistanceTo(bc) < RoutSightRange);
                if (!seen) continue;
                var (big, small) = a.Members.Count >= b.Members.Count ? (a, b) : (b, a);
                small.MergedInto = big.Id;
                foreach (var id in small.Members) rout.LostSince.Remove(id);
                big.Members.AddRange(small.Members);
                var bl = state.Knights.GetValueOrDefault(big.LeaderId); var sl = state.Knights.GetValueOrDefault(small.LeaderId);
                D.Note($"{sl?.Name ?? "A company"} and {small.Members.Count - 1} others find {bl?.Name ?? "the others"}'s company. They are one again.");
                if (MindsEnabled)
                    foreach (var id in small.Members.Where(id => state.Knights.ContainsKey(id)))
                        MindOf(state.Knights[id]).Remember(new Memory { Day = snap.TotalDays, Kind = "reunion", Who = big.LeaderId, Feeling = 0.6, Text = $"We found {bl?.FirstName ?? "the others"} again after the flight." });
            }
        live = live.Where(g => g.MergedInto < 0).ToList();

        int total = live.Sum(g => g.Members.Count(byId.ContainsKey));
        var main = live.OrderByDescending(g => g.Members.Count(byId.ContainsKey)).First();
        // Together again (or most of us): found anew from here.
        if (main.Camp is V3 mc && (live.Count == 1 || main.Members.Count(byId.ContainsKey) >= total * 0.7 || snap.TotalDays - rout.StartDays > 2))
        {
            var gathered = main.Members.Where(byId.ContainsKey).Select(id => byId[id].Pos).ToList();
            mc = gathered.Count > 0 ? BattleCommander.Centroid(gathered) : mc; // where they actually stand together
            state.BandAt = mc;
            state.ArrivedDays = snap.TotalDays;
            searchStartReal = -1;
            var others = live.Where(g => g != main).ToList();
            D.Note(others.Count == 0
                ? $"All who live are together again at {mc.X:0},{mc.Z:0}. We begin again."
                : $"Most of us are together at {mc.X:0},{mc.Z:0}. We begin again. {others.Sum(g => g.Members.Count)} are still out there.");
            foreach (var g in others.Where(g => g.Camp is V3 && g.Members.Count >= 6 && g.Members.Any(id => state.Knights.TryGetValue(id, out var p) && p.Estate.IsLord())))
                lostCompanies.Add((g.LeaderId, g.Camp!.Value, g.Members.ToList()));
            state.Rout = null;
            return false;
        }

        foreach (var g in live)
        {
            var here = g.Members.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
            if (here.Count == 0) continue;
            var leader = byId.GetValueOrDefault(g.LeaderId) ?? here[0];
            // On the run: everyone goes where the leader goes.
            if (g.Camp == null)
            {
                V3 to = rout.OldHome + g.Dir * RoutFleeDistance;
                // The way on is blocked (water, a cliff): bench0881 had companies walk at it 829 times in half an hour.
                if (leader.JobFinishedOrFailed && leader.LastJobFailure != null && current.TryGetValue(leader.EntityId, out var lo) && lo.Reason == "flee with the company")
                    g.FleeFails++;
                bool blocked = g.FleeFails >= 3 && leader.Pos.HorizontalDistanceTo(rout.OldHome) > 40;
                if (g.FleeFails >= 3 && !blocked) { g.Dir = new V3(-g.Dir.Z, 0, g.Dir.X); g.FleeFails = 0; } // still at the old camp: turn and run another way
                if (leader.Pos.HorizontalDistanceTo(to) < 10 || blocked || snap.TotalDays - rout.StartDays > 0.25)
                {
                    g.Camp = leader.Pos; g.CampDays = snap.TotalDays;
                    D.Note($"{state.Knights.GetValueOrDefault(leader.EntityId)?.Name ?? "A company"} halts the company at {leader.Pos.X:0},{leader.Pos.Z:0} and makes a rough camp.");
                }
                else
                {
                    foreach (var k in here)
                        AssignRout(result, k, new Order { Kind = OrderKind.MoveTo, Target = k == leader ? to : to + new V3(k.EntityId % 5 - 2, 0, k.EntityId / 5 % 5 - 2), Reason = "flee with the company" });
                    continue;
                }
            }
            // A while in camp and nobody found: move the camp to the meeting place.
            if (!g.WentToRally && live.Count > 1 && snap.TotalDays - g.CampDays > 0.3)
            {
                g.WentToRally = true; g.Camp = rout.Rally + g.Dir * 10; g.CampDays = snap.TotalDays;
                D.Note($"{state.Knights.GetValueOrDefault(leader.EntityId)?.Name ?? "A company"} leads the company on to the meeting place.");
            }
            V3 camp = g.Camp!.Value;
            // Lost: cut off from his company (fell behind on the run, wandered off foraging). Not the scout on his errand.
            foreach (var k in here.ToList())
            {
                if (k == leader || current.TryGetValue(k.EntityId, out var co) && co.Reason == "search for the others") continue;
                bool near = k.Pos.HorizontalDistanceTo(camp) < 80 || here.Any(o => o != k && o.Pos.HorizontalDistanceTo(k.Pos) < RoutSightRange);
                if (near) { rout.LostSince.Remove(k.EntityId); continue; }
                if (!rout.LostSince.ContainsKey(k.EntityId))
                {
                    rout.LostSince[k.EntityId] = snap.TotalDays;
                    if (MindsEnabled) MindOf(state.Knights[k.EntityId]).Remember(new Memory { Day = snap.TotalDays, Kind = "lost", X = k.Pos.X, Z = k.Pos.Z, Feeling = -0.5, Text = "I lost the others in the flight." });
                }
                LostOrders(snap, k, g.Camp, rout, night, result);
                here.Remove(k);
            }
            // Scouts look for the others: a Ranger if there is one, else the most curious; never the leader.
            var scout = live.Count > 1 && !night
                ? here.Where(k => k != leader && state.Knights[k.EntityId].Adult).OrderByDescending(k => state.Knights[k.EntityId].Ranger ? 10 : Traits(k).Curiosity).FirstOrDefault()
                : null;
            foreach (var k in here)
            {
                if (k == scout)
                {
                    // Out to the meeting place, then a ring round it, then back towards where the others ran.
                    int leg = (int)((snap.TotalDays - g.CampDays) * 24) % 4;
                    var other = live.Where(o => o != g).OrderBy(o => rng.NextDouble()).First();
                    V3 look = leg switch { 0 => rout.Rally, 1 => rout.Rally + new V3(-g.Dir.Z, 0, g.Dir.X) * 50, 2 => rout.OldHome + other.Dir * RoutFleeDistance, _ => rout.Rally - new V3(-g.Dir.Z, 0, g.Dir.X) * 50 };
                    AssignRout(result, k, new Order { Kind = OrderKind.Scout, Target = look, Reason = "search for the others" });
                }
                else if (night) AssignRout(result, k, new Order { Kind = OrderKind.Rest, Target = camp, Reason = "night in the rough camp" });
                else if (k.Pos.HorizontalDistanceTo(camp) > 25) AssignRout(result, k, new Order { Kind = OrderKind.MoveTo, Target = camp, Reason = "to the company's camp" });
                else if (k.Satiety < 0.6 || state.Knights[k.EntityId].Estate == Estate.Serf)
                    AssignRout(result, k, new Order { Kind = OrderKind.Gather, ResourceKind = "food", Quantity = 4, Target = camp, Reason = "forage by the rough camp" });
                else AssignRout(result, k, new Order { Kind = OrderKind.Patrol, Waypoints = Enumerable.Range(0, 4).Select(i => camp + new V3(Math.Cos(i * Math.PI / 2) * 10, 0, Math.Sin(i * Math.PI / 2) * 10)).ToList(), Target = camp, Reason = "keep watch over the company" });
            }
        }
        result.Focus = live.Count > 1 ? $"Scattered: {live.Count} companies searching" : "On the run";
        return true;
    }

    /// <summary>Hours a lost man searches before he settles to keeping himself alive.</summary>
    public double LostSearchDays { get; set; } = 0.3;

    /// <summary>
    /// Bill: a man lost alone tries to find someone for a while, then tries to survive alone. While searching he
    /// heads for where his company was going (then the meeting place); after that he forages, rests where he is, and
    /// every so often walks toward the meeting place again in case. Anyone of ours who comes within sight takes him in
    /// (the companies' sighting check covers him, as he is still on his company's roll).
    /// </summary>
    private void LostOrders(WorldSnapshot snap, KnightState k, V3? companyCamp, RoutState rout, bool night, ThinkResult result)
    {
        double lost = snap.TotalDays - rout.LostSince[k.EntityId];
        if (lost < LostSearchDays)
        {
            V3 look = lost < LostSearchDays / 2 && companyCamp is V3 cc ? cc : rout.Rally;
            if (night) AssignRout(result, k, new Order { Kind = OrderKind.Rest, Target = k.Pos, Reason = "lost, sleeps where he is" });
            else AssignRout(result, k, new Order { Kind = OrderKind.Scout, Target = look, Reason = "lost, looking for the company" });
            return;
        }
        if (lost - LostSearchDays < 0.01 && !aloneNoted.Contains(k.EntityId))
        {
            aloneNoted.Add(k.EntityId);
            if (MindsEnabled) MindOf(state.Knights[k.EntityId]).Remember(new Memory { Day = snap.TotalDays, Kind = "alone", Feeling = -0.4, Text = "Nobody came. I keep myself alive." });
        }
        if (night) AssignRout(result, k, new Order { Kind = OrderKind.Rest, Target = k.Pos, Reason = "alone in the wild" });
        else if (k.Satiety < 0.7) AssignRout(result, k, new Order { Kind = OrderKind.Gather, ResourceKind = "food", Quantity = 4, Target = k.Pos, Reason = "alone, finds food" });
        // Each morning he tries the meeting place once more (and sees anyone on the way).
        else if ((int)(snap.TotalDays * 4) % 4 == 1) AssignRout(result, k, new Order { Kind = OrderKind.Scout, Target = rout.Rally, Reason = "alone, tries the meeting place" });
        else AssignRout(result, k, new Order { Kind = OrderKind.Gather, ResourceKind = "sticks", Quantity = 4, Target = k.Pos, Reason = "alone, gathers for a fire" });
    }
    private readonly HashSet<long> aloneNoted = new();

    private void AssignRout(ThinkResult result, KnightState k, Order o)
    {
        // A man in a fight finishes it (or runs by the battle's own orders); otherwise the company's word goes.
        if (current.TryGetValue(k.EntityId, out var cur) && cur.Kind == OrderKind.Fight && !k.JobFinishedOrFailed) return;
        if (current.TryGetValue(k.EntityId, out cur) && SameIntent(cur, o) && cur.Reason == o.Reason
            && (cur.Target is not V3 ct || o.Target is not V3 ot || ct.HorizontalDistanceTo(ot) < 8) && !k.JobFinishedOrFailed) return;
        Assign(result, k.EntityId, o, force: true);
    }

    /// <summary>Companies that never found the rest: (leader, camp, members). They are granted their camp as a holding.</summary>
    private readonly List<(long Leader, V3 Camp, List<long> Members)> lostCompanies = new();

    /// <summary>Once there is a home again, a lost company led by a lord holds the ground it camped on as a fief.</summary>
    private void SettleLostCompanies(WorldSnapshot snap)
    {
        if (lostCompanies.Count == 0 || state.Home is not BlockPos3 home || lastTerrain == null) return;
        foreach (var (leaderId, camp, members) in lostCompanies.ToList())
        {
            lostCompanies.RemoveAll(x => x.Leader == leaderId);
            var lord = members.Select(id => state.Knights.GetValueOrDefault(id)).Where(p => p != null && p.Estate.IsLord() && p.FiefName == null).OrderByDescending(p => p!.Estate.Rank()).FirstOrDefault();
            if (lord == null) continue;
            var bp = camp.ToBlock();
            var site = new BlockPos3(bp.X, lastTerrain.GroundY(bp.X, bp.Z), bp.Z);
            var gate = (home.Center - camp).HorizontalNormalized();
            var used = state.Fiefs.Select(f => f.Name).ToHashSet();
            string name = FiefNames.FirstOrDefault(x => !used.Contains(x)) ?? "New " + lord.Surname;
            var fief = new Fief { Name = name, LordId = lord.EntityId, House = lord.Surname, Center = site, Gate = gate, FoundedDays = snap.TotalDays, LastCourtDays = snap.TotalDays,
                Layout = CastlePlanner.Layout(site, lastTerrain.GroundY, gate, 4).Take(4).ToList() };
            state.Fiefs.Add(fief);
            lord.Title = "Lord of " + name;
            foreach (var id in members) if (state.Knights.TryGetValue(id, out var p)) { p.FiefName = name; current.Remove(id); }
            D.Note($"{lord.Styled}'s company never found the rest of us. They hold the ground they fled to, and call it {name}.");
        }
    }

    /// <summary>Test hook.</summary>
    internal void StartRoutForTest(WorldSnapshot snap, string cause, string threat, V3 at)
    {
        var alive = snap.Knights.Where(k => k.Alive && state.Knights.ContainsKey(k.EntityId)).ToList();
        StartRout(snap, alive, cause, threat, at);
    }
}

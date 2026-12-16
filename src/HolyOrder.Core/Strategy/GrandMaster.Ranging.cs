using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// The founding Rangers' first work: range out and find what the land holds (flint, workable stone, clay, ore,
/// and ruins of those who came before), then bring word home. Nothing seen far from home is known to the Order until
/// the man who saw it gets back; if he dies out there, it dies with him.
/// </summary>
public sealed partial class GrandMaster
{
    /// <summary>Beyond this many blocks from home, what a man sees stays in his head until he returns.</summary>
    public double FarFromHome { get; set; } = 64;
    /// <summary>Kinds the Rangers look for while the Order is young.</summary>
    /// Reeds (the first chest, roots), surface copper and tin (the first metal) are what a new player hunts for too.
    public static readonly string[] ProspectKinds = { "flint", "knapstone", "reeds", "clay", "copper", "tin", "ore", "peat", "ruin", "cave", "halite" };

    /// <summary>Kinds of find brought home and told, since the start (for /holyorder score).</summary>
    public int FindsReported { get; private set; }
    /// <summary>Finds carried by Rangers not yet home, and by how many men.</summary>
    public (int Finds, int Men) FindsUntold => (state.UntoldFinds.Values.Sum(l => l.Count), state.UntoldFinds.Count(kv => kv.Value.Count > 0));

    private double chestSpotsRevivedAt = -1;

    /// <summary>
    /// No chest yet and every reed (or clay) spot known has been given up: the three nearest home get one more try, once
    /// every 0.2 day (bench08135: 27 reed and 31 clay spots known, all given up after failures since fixed, and nobody
    /// went for either in the last 30 minutes while the chest waited on reeds).
    /// </summary>
    private void ReviveChestSpots(WorldSnapshot snap, V3 home)
    {
        if (state.CompletedStage >= 1 || snap.TotalDays - chestSpotsRevivedAt < 0.2) return;
        bool any = false;
        foreach (var kind in new[] { "reeds", "clay" })
        {
            if (Known(kind)) continue;
            var dead = state.Resources.Where(r => KindIs(r.Kind, kind) && r.Failures >= 3 && r.Note != NoWayNote).OrderBy(r => r.Pos.Center.HorizontalDistanceTo(home)).Take(3).ToList();
            foreach (var r in dead) { r.Failures = 2; any = true; }
            if (dead.Count > 0) D.Note($"The {kind} beds were given up, but the chest waits on them: we try the nearest {dead.Count} again.");
        }
        if (any) { chestSpotsRevivedAt = snap.TotalDays; staleUntil.Clear(); pursuedSince.Clear(); itemFor.Clear(); planEpoch++; }
    }

    private void TellFinds(WorldSnapshot snap, Dictionary<long, V3> where)
    {
        if (Hearth is not V3 home) return;
        ReviveChestSpots(snap, home);
        foreach (var id in state.UntoldFinds.Keys.ToList())
        {
            if (!state.Knights.ContainsKey(id)) { state.UntoldFinds.Remove(id); continue; } // died (or left) with it
            if (!where.TryGetValue(id, out var at) || at.HorizontalDistanceTo(home) > 40) continue;
            var finds = state.UntoldFinds[id];
            state.UntoldFinds.Remove(id);
            var added = new HashSet<string>();
            foreach (var f in finds) if (AddFind(f)) added.Add(f.Kind);
            var told = finds.GroupBy(f => f.Kind).ToList(); // Bill (12-09): every resource is reported
            foreach (var g in told) toldKinds[g.Key] = (toldKinds.TryGetValue(g.Key, out var tk) ? tk : 0) + g.Count();
            if (told.Count == 0) continue;
            FindsReported += told.Count;
            // Reeds or clay found: a chest given up for want of them is worth trying again at once.
            if ((added.Contains("reeds") || added.Contains("clay")) && staleUntil.Count > 0) { staleUntil.Clear(); pursuedSince.Clear(); itemFor.Clear(); planEpoch++; }
            string Where(ResourceMemory m) => $"{m.Pos.X - home.X:+0;-0} {m.Pos.Z - home.Z:+0;-0}";
            D.Note($"{state.Knights[id].Styled} comes home and reports " + string.Join(", ", told.Select(g => g.Key switch
            {
                "ruin" => $"ruins of an older people at {Where(g.First())}",
                "cave" => $"a cave at {Where(g.First())}",
                "ore" => $"ore in the rock at {Where(g.First())}",
                "knapstone" => $"hard stone fit for knapping at {Where(g.First())}",
                "copper" => $"copper lying on the ground at {Where(g.First())}",
                "tin" => $"tinstone (cassiterite) on the ground at {Where(g.First())}",
                "reeds" => $"a reed bed at {Where(g.First())}",
                "peat" => $"peat in the bog at {Where(g.First())}",
                "game" => $"game ({string.Join(", ", g.Select(x => x.Note).Where(n => n != null).Distinct().Take(3).DefaultIfEmpty("tracks"))}) at {Where(g.First())}",
                "fish" => $"fish in the water at {Where(g.First())}",
                "food" => $"berries and wild food at {Where(g.First())}",
                "sedge" or "fiber" => $"grass and sedge for fibre at {Where(g.First())}",
                "roots" => $"roots to dig at {Where(g.First())}",
                "stones" => $"loose stones at {Where(g.First())}",
                "sticks" => $"fallen sticks at {Where(g.First())}",
                "wood" => $"timber at {Where(g.First())}",
                _ => $"{g.Key} at {Where(g.First())}"
            })) + ".");
        }
    }

    /// <summary>
    /// While the Order is young (or still lacks something it needs), the Rangers prospect: each takes a quarter and
    /// ranges further out each day, then comes home with what he saw.
    /// </summary>
    private readonly Dictionary<string, int> toldKinds = new();

    /// <summary>For /holyorder jobs: where the chest's makings stand (known at home, carried by Rangers, looked for).</summary>
    public string ChestHunt(WorldSnapshot? snap = null)
    {
        snap ??= thinkSnap;
        if (snap == null || snap.HomeChestExists) return "";
        string K(string kind)
        {
            int carried = state.UntoldFinds.Values.Count(l => l.Any(x => x.Kind == kind));
            int looking = current.Values.Count(o => o.Reason == $"find {kind} for the chest");
            int spots = state.Resources.Count(r => r.Kind == kind && r.Failures < 3), lost = state.Resources.Count(r => r.Kind == kind && r.Failures >= 3);
            return $"{kind} {(Known(kind) ? "known" : "unknown")} ({spots} spots, {lost} given up, {(toldKinds.TryGetValue(kind, out var tk) ? tk : 0)} told so far{(lastGatherFailure.TryGetValue(kind, out var gf) ? $"; last gather failed: {gf}" : "")}){(carried > 0 ? $", {carried} Ranger(s) bringing word" : "")}{(looking > 0 ? $", {looking} looking" : "")}";
        }
        return $"chest makings: {K("reeds")}; {K("clay")}";
    }

    private void PlanProspectingRangers(WorldSnapshot snap, List<KnightState> rangers, V3 home, List<Job> jobs)
    {
        bool lacking = ProspectKinds.Where(k => k != "ruin" && k != "cave" && k != "halite").Any(k => !Known(k));
        if (!Founding && !lacking) return;
        // Someone carrying finds goes home with them first.
        // Someone carrying finds goes home with them first: a full head (6), or anything at all once his round is done.
        bool chestWanted = !snap.HomeChestExists && state.CompletedStage < 1;
        foreach (var k in rangers.Where(k => state.UntoldFinds.TryGetValue(k.EntityId, out var f) && (f.Count(x => ProspectKinds.Contains(x.Kind)) >= 6 || f.Count > 0 && k.JobFinishedOrFailed
                                                 || chestWanted && f.Any(x => x.Kind is "reeds" or "clay" && !Known(x.Kind)))))
        {
            long id = k.EntityId;
            // Bill (12-09): the makings of the chest are vital at the start. A Ranger who has seen reeds or clay before
            // the Order knows of any turns for home at once with the word, ahead of anything else he might do.
            if (chestWanted && state.UntoldFinds[id].Any(x => x.Kind is "reeds" or "clay" && !Known(x.Kind)))
            {
                jobs.Add(new Job { Label = $"Ranger's finds for the chest ({state.Knights[id].FirstName})", Priority = 9.5, Slots = 1, CanDo = kk => kk.EntityId == id,
                    Make = _ => new Order { Kind = OrderKind.MoveTo, Target = home, Reason = "bring word of the chest's makings" } });
                continue;
            }
            // News outranks more ranging (bench0881: finds carried about for an hour, never told, while the same men
            // went on looking for reeds at the same water).
            jobs.Add(new Job { Label = $"Ranger's finds ({state.Knights[id].FirstName})", Priority = 7, Slots = 1, CanDo = kk => kk.EntityId == id,
                Make = _ => new Order { Kind = OrderKind.MoveTo, Target = home, Reason = "bring word of what the land holds" } });
        }
        // No chest yet, and the makings of the early ones (reeds for a basket, clay for a fired vessel) not known: a
        // Ranger goes looking for each, toward the nearest water anyone has seen (reeds grow at the water's edge; clay
        // lies in the banks), else out along a quarter, far beyond the camp gatherers' rings (bench0868: both chest
        // options given up in 30 minutes while all five Rangers worked in camp).
        if (!snap.HomeChestExists && state.CompletedStage < 1)
        {
            int n = 0;
            foreach (var kind in new[] { "reeds", "clay" })
            {
                if (Known(kind)) continue;
                double tries = fruitless.TryGetValue(kind, out var fr) ? fr.Count : 0;
                double far = Math.Min(200, 120 + 40 * tries);
                var water = snap.WaterSeen.Where(w => w.HorizontalDistanceTo(home) > 70 && w.HorizontalDistanceTo(home) < far + 100 && D.Danger.At(w, snap.TotalDays) <= 1.5)
                    .OrderBy(w => w.HorizontalDistanceTo(home)).Cast<V3?>().FirstOrDefault();
                double ang = (n++ * 2.4 + snap.TotalDays * 3.1) % (Math.PI * 2);
                V3 to = water ?? home + new V3(Math.Cos(ang), 0, Math.Sin(ang)) * far;
                string k2 = kind;
                jobs.Add(new Job { Label = $"Rangers: find {kind} for the chest", Priority = 8.5, Slots = 1,
                    // Not the man with the prospecting pick: any other Ranger can look for reeds and clay (testkit08172:
                    // Arnulf, pick in pack, on "find clay for the chest" x5 and never read the ground).
                    CanDo = k => state.Knights[k.EntityId].Ranger && !k.Carried.Keys.Any(x => Glob.Match(equipment.PropickItem, x)), PracticeKey = "scout", Affinity = t => 0.5 + t.Curiosity * 0.5,
                    Make = _ => new Order { Kind = OrderKind.Patrol, Waypoints = Ring(to, 30, 6), Target = to, Reason = $"find {k2} for the chest" } });
            }
        }
        double age = state.FoundedDays >= 0 ? snap.TotalDays - state.FoundedDays : 0;
        // Out to a few hundred blocks (Bill): 150 at first, further each day, rounds alternating near and far.
        double reach = Math.Min(420, 150 + 60 * age) * ((int)(age * 3) % 2 == 0 ? 1 : 0.6);
        // Until the chest stands, the land near home matters most and word has to come back quickly (bench08114: Rangers
        // 300-600 out and the word of reeds never reached the camp): they keep within 160.
        if (!snap.HomeChestExists && state.CompletedStage < 1) reach = Math.Min(reach, 160);
        string[] dirs = { "east", "south", "west", "north" };
        for (int q = 0; q < 4; q++)
        {
            double ang = q * Math.PI / 2 + (age * 0.7 % 1) * 0.8; // a little further round each day
            var c = home + new V3(Math.Cos(ang), 0, Math.Sin(ang)) * reach;
            if (D.Danger.At(c, snap.TotalDays) > 2) continue;
            string d = dirs[q];
            jobs.Add(new Job { Label = $"Rangers: prospect the {d}", Priority = Founding ? 5 : 3.8, Slots = Math.Max(1, (rangers.Count + 3) / 4),
                CanDo = k => state.Knights[k.EntityId].Ranger, PracticeKey = "scout", Affinity = t => 0.5 + t.Curiosity * 0.5,
                Make = _ => new Order { Kind = OrderKind.Patrol, Waypoints = Ring(c, 35, 6), Target = c, Reason = $"prospect the {d}" } });
        }
    }
}

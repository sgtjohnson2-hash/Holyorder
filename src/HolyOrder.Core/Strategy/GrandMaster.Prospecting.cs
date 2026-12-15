using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// Finding what the land has. When a man searches for a resource and finds none, the Order remembers it: plans that
/// need that resource cost more (so knapping local basalt beats waiting for flint that isn't there), and a few men are
/// sent out further each time to look for it. What they see on the way goes into the Order's map like any sighting.
/// </summary>
public sealed partial class GrandMaster
{
    /// <summary>Resource kind -> (day of the last fruitless search, how many in a row).</summary>
    private readonly Dictionary<string, (double Day, int Count)> fruitless = new();
    private readonly Dictionary<long, string> notedSearch = new();

    private void NoteFruitlessSearch(KnightState k, double now)
    {
        if (k.LastJobFailure == null) return;
        if (!current.TryGetValue(k.EntityId, out var o) || o.Kind != OrderKind.Gather || o.ResourceKind is not string kind) return;
        // "spot empty" at a guessed place (no spot known there) is a search in vain too; at a known spot it is a bed dug out.
        bool guessEmpty = k.LastJobFailure.Contains("spot empty") && o.Target is V3 gt
                          && !state.Resources.Any(r => r.Kind == kind && r.Pos.Center.HorizontalDistanceTo(gt) < 16);
        if (!k.LastJobFailure.Contains("none found") && !guessEmpty) return;
        if (notedSearch.TryGetValue(k.EntityId, out var seen) && seen == o.Id) return; // this failure is already counted
        notedSearch[k.EntityId] = o.Id;
        int n = fruitless.TryGetValue(kind, out var f) && now - f.Day < 2 ? f.Count + 1 : 1;
        fruitless[kind] = (now, n);
        planEpoch++;
        // The place he was sent to has none: forget it.
        if (o.Target is V3 t) foreach (var r in state.Resources.Where(r => r.Kind == kind && r.Pos.Center.HorizontalDistanceTo(t) < 8)) r.Failures = Math.Max(r.Failures, 3);
        if (n == 1 || kind is "reeds" or "clay") D.Note($"No {kind} to be found near {(o.Target is V3 tt ? $"{tt.X:0},{tt.Z:0}" : "home")}. We must look further afield.");
    }

    /// <summary>Known, usable places to get a kind (seen, and not given up on).</summary>
    private bool Known(string kind) => state.Resources.Any(r => KindIs(r.Kind, kind) && r.Failures < 3);

    /// <summary>Knappable loose stones are stones too.</summary>
    private static bool KindIs(string have, string want) => have == want || (want == "stones" && have == "knapstone");

    /// <summary>True when the last search for a kind found nothing and nobody has seen any since.</summary>
    private bool SearchFailed(string kind) => fruitless.TryGetValue(kind, out var f) && currentDayExact - f.Day < 3
                                              && !state.Resources.Any(r => KindIs(r.Kind, kind) && r.Failures < 3 && r.SeenDays > f.Day);

    private double GatherPenalty(string kind) => SearchFailed(kind) ? 12 : Known(kind) ? 0 : 1;

    /// <summary>
    /// For each kind the plans want but nobody knows where to get, a small party goes looking, further out each time
    /// a search fails. Owned by the gang that works that kind.
    /// </summary>
    private void PlanProspecting(WorldSnapshot snap, List<Job> jobs)
    {
        if (state.Home == null) return;
        var wanted = new Dictionary<string, double>();
        foreach (var j in jobs)
        {
            int g = j.Label.IndexOf(" gather ", StringComparison.Ordinal);
            if (g < 0) continue;
            string kind = j.Label[(g + 8)..];
            if (!SearchFailed(kind)) continue; // never looked: the gatherer searches around where he is sent first
            wanted[kind] = Math.Max(wanted.TryGetValue(kind, out var v) ? v : 0, j.Priority);
        }
        foreach (var (kind, pri) in wanted)
        {
            int tries = fruitless.TryGetValue(kind, out var f) ? f.Count : 0;
            double reach = Math.Min(220, 40 + 35 * tries); // further each time
            string owner = KindFocus(kind) ?? Quarry;
            string k2 = kind;
            jobs.Add(new Job { Label = $"{owner}: seek {kind}", Priority = pri + 0.1, Slots = 2, PracticeKey = "scout",
                Affinity = t => 0.4 + t.Curiosity,
                Make = k =>
                {
                    V3 origin = HomeV ?? k.Pos;
                    // Prefer directions nobody has died in, and where we have not looked for this before.
                    double ang = rng.NextDouble() * Math.PI * 2;
                    V3 dest = origin + new V3(Math.Cos(ang), 0, Math.Sin(ang)) * reach;
                    for (int i = 0; i < 6 && (D.Danger.At(dest, snap.TotalDays) > 1.5 || Unreachable(dest)); i++)
                    {
                        ang = rng.NextDouble() * Math.PI * 2;
                        dest = origin + new V3(Math.Cos(ang), 0, Math.Sin(ang)) * reach;
                    }
                    return new Order { Kind = OrderKind.Scout, Target = dest, Reason = $"look for {k2}" };
                } });
        }
    }

    /// <summary>
    /// With a prospecting pick the Order reads the ground as a player does: three samples struck into the rock at a spot,
    /// at least four blocks apart, give the ore density under it (1.22.7 ItemProspectingPick density mode), and where the
    /// world allows a node search the ore blocks within a few blocks of the last sample. Spots are taken in rings round
    /// home, nearest first, never twice (a "prospected" mark is left at each), away from danger. What is found goes on
    /// the map as copper, tin or ore, at the depth it lies, and the miners cut a stair down to it.
    /// </summary>
    private void PlanPropick(WorldSnapshot snap, List<Job> jobs)
    {
        if (HomeV is not V3 home) return;
        bool carried = snap.Knights.Any(k => k.Carried.Keys.Any(key => Glob.Match(equipment.PropickItem, key)));
        if (!carried && CountMatching(snap.Stockpile, equipment.PropickItem) == 0) return;
        var done = state.Resources.Where(r => r.Kind == ProspectedKind).Select(r => r.Pos.Center).ToList();
        V3? spot = null;
        foreach (double ring in new[] { 40.0, 80, 120, 160 })
        {
            for (int i = 0; i < 8 && spot == null; i++)
            {
                double a = i * Math.PI / 4 + ring / 97.0; // rings staggered so they don't line up
                var p = home + new V3(Math.Cos(a) * ring, 0, Math.Sin(a) * ring);
                if (done.Any(d => d.HorizontalDistanceTo(p) < 24) || InDanger(p, snap) || Unreachable(p)) continue;
                spot = p;
            }
            if (spot != null) break;
        }
        if (spot is not V3 at) return;
        bool oreKnown = state.Resources.Any(r => r.Kind is "copper" or "tin" or "ore" && r.Failures < 3);
        // A Ranger's work (testkit08151: at 1.6 below everything else it was never taken, and Rangers, the men out on the
        // land anyway, may only take Ranger work). Surface bits seen are not a vein read: still worth the pick.
        // testkit08159: at 3.0 the pick-holder (Osric) took patrols and the other Ranger work all run and never read
        // the ground once; only one man can do this, and every other Ranger job has fifteen takers.
        // testkit08166: at 4.6 Ranger Edmund, pick in pack, still went on Hunt x4 and Gather flint x3 and never read once.
        // CanDo already limits it to the one man with the pick, so it can sit above the food and gathering boards.
        jobs.Add(new Job { Label = "Ranger: prospect with the pick", Priority = 9.0, // over "find reeds/clay" 8.5: only he can do this, any of 15 can do that
            Slots = 1, PracticeKey = "scout", Where = at,
            Affinity = _ => 1.2, // his job whatever his temper (a low-curiosity man scored it under "find clay")
            // The man with the pick; anyone else only when nobody carries one (it is in the chest). Tester 0.8.154: seven
            // serfs and a squire took it and failed "no prospecting pick" while Ranger Roger had it in his pack.
            CanDo = k => k.Carried.Keys.Any(key => Glob.Match(equipment.PropickItem, key)) || !carried && snap.HomeChestExists,
            Make = _ => new Order { Kind = OrderKind.Prospect, Target = at, ResourceKind = equipment.PropickItem, Reason = "read the ground for ore" } });
    }

    /// <summary>Marks a spot read with the prospecting pick (Resources kind, never gathered).</summary>
    public const string ProspectedKind = "prospected";
}

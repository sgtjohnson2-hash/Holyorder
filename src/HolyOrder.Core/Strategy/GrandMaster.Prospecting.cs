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
        if (k.LastJobFailure == null || !k.LastJobFailure.Contains("none found")) return;
        if (!current.TryGetValue(k.EntityId, out var o) || o.Kind != OrderKind.Gather || o.ResourceKind is not string kind) return;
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
}

using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// Men who fail at a task do not try the very same thing again a second later. Each man remembers what he failed at
/// and leaves it a while (longer each time it fails again); a task many men fail at in a short time is given less
/// weight for everyone until something changes. Searches for something nobody knows where to find go outward, further
/// each time, instead of round and round the same empty ground at home.
/// </summary>
public sealed partial class GrandMaster
{
    /// <summary>Knight -> label of the job his current order came from.</summary>
    private readonly Dictionary<long, string> jobOf = new();
    /// <summary>(knight, job label) -> (barred until day, failures in a row).</summary>
    private readonly Dictionary<(long, string), (double Until, int Count)> knightBackoff = new();
    /// <summary>Job label -> (failures, day of the first in this run).</summary>
    private readonly Dictionary<string, (int Count, double Since)> labelFailures = new();

    /// <summary>First retry after about 15 game minutes, doubling up to half a day.</summary>
    public const double FirstBackoffDays = 0.01;
    public const double MaxBackoffDays = 0.5;

    private void NoteJobFailure(KnightState k, double now)
    {
        if (!jobOf.TryGetValue(k.EntityId, out var label)) return;
        jobOf.Remove(k.EntityId);
        var key = (k.EntityId, label);
        int n = knightBackoff.TryGetValue(key, out var b) && now - b.Until < MaxBackoffDays ? b.Count + 1 : 1;
        knightBackoff[key] = (now + Math.Min(MaxBackoffDays, FirstBackoffDays * Math.Pow(2, n - 1)), n);
        var lf = labelFailures.TryGetValue(label, out var f) && now - f.Since < 0.25 ? (f.Count + 1, f.Since) : (1, now);
        labelFailures[label] = lf;
        if (knightBackoff.Count > 5000) foreach (var old in knightBackoff.Where(kv => kv.Value.Until < now).Select(kv => kv.Key).ToList()) knightBackoff.Remove(old);
    }

    private void NoteJobSucceeded(long id)
    {
        if (!jobOf.TryGetValue(id, out var label)) return;
        jobOf.Remove(id);
        knightBackoff.Remove((id, label));
        labelFailures.Remove(label);
    }

    /// <summary>Is this man leaving this task alone for now, after failing at it?</summary>
    private bool BackingOff(long id, string label) => knightBackoff.TryGetValue((id, label), out var b) && b.Until > currentDayExact;

    /// <summary>A task many men failed at lately weighs less (a third, after five failures in a quarter day).</summary>
    private double FailureFactor(string label) =>
        labelFailures.TryGetValue(label, out var f) && currentDayExact - f.Since < 0.25 ? (f.Count >= 5 ? 0.33 : f.Count >= 3 ? 0.6 : 1) : 1;

    /// <summary>
    /// Where to send a gatherer: the nearest place the Order knows of, or, if it knows none, a point out in the
    /// country, further each time a search for that kind came back empty.
    /// </summary>
    private V3? GatherTarget(string kind)
    {
        V3 from = gatherOrigin ?? HomeV ?? V3.Zero;
        var known = state.Resources.Where(r => KindIs(r.Kind, kind) && r.Failures < 3)
            .OrderBy(r => r.Pos.Center.HorizontalDistanceTo(from) + D.Danger.At(r.Pos.Center, r.SeenDays) * 30)
            .Select(r => (V3?)r.Pos.Center).FirstOrDefault();
        if (known != null) return known;
        if (gatherOrigin == null && HomeV == null) return null; // no home yet: he looks about him where he stands
        // Reeds grow at the water's edge: with none known, go to the nearest water anyone has seen, not a random bearing.
        if (kind == "reeds" && thinkSnap != null)
        {
            V3 o = from;
            int tried = fruitless.TryGetValue(kind, out var fr) && currentDayExact - fr.Day < 3 ? fr.Count : 0;
            var water = thinkSnap.WaterSeen.Where(w => w.HorizontalDistanceTo(o) < 250 && D.Danger.At(w, currentDayExact) <= 1.5)
                .OrderBy(w => w.HorizontalDistanceTo(o)).Skip(tried).FirstOrDefault();
            if (water != default) return water;
        }
        int tries = fruitless.TryGetValue(kind, out var f) && currentDayExact - f.Day < 3 ? f.Count : 0;
        double reach = Math.Min(200, 28 + 30 * tries);
        V3 dest = from;
        for (int i = 0; i < 6; i++)
        {
            double ang = rng.NextDouble() * Math.PI * 2;
            dest = from + new V3(Math.Cos(ang), 0, Math.Sin(ang)) * (reach * (0.7 + rng.NextDouble() * 0.3));
            if (D.Danger.At(dest, currentDayExact) <= 1.5 && !Unreachable(dest)) break;
        }
        return dest;
    }
}

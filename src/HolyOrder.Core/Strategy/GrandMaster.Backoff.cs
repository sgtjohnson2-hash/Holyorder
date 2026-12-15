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

    // ------------------------------------------------------------------ stuck detection (Bill's plan, item 2)
    // Orders that don't come from the job board (eating, resting, fleeing, answering a muster, rout orders) had no
    // backoff: a man could fail the same one every few seconds for twenty minutes (stall0865: "Eat [failed: no path]"
    // at the same spot). Any order he fails StuckFailures times in StuckWindowSeconds of real time is barred to him
    // for StuckBarSeconds; he takes whatever comes next.
    public const int StuckFailures = 3;
    public const double StuckWindowSeconds = 60, StuckBarSeconds = 120;
    private readonly Dictionary<(long, string), List<double>> failTimes = new();
    private readonly Dictionary<(long, string), double> stuckUntil = new();
    private readonly Dictionary<long, Order> lastCountedFailure = new();
    private double realNow;
    public int StuckCount => stuckUntil.Count(kv => kv.Value > realNow);

    private static string StuckKey(Order o) => o.Kind + ":" + o.Reason;

    private void NoteStuck(KnightState k)
    {
        if (!current.TryGetValue(k.EntityId, out var o) || o.Kind == OrderKind.Fight) return; // fights end on their own
        if (lastCountedFailure.TryGetValue(k.EntityId, out var seen) && ReferenceEquals(seen, o)) return; // the same failure, seen again
        lastCountedFailure[k.EntityId] = o;
        var key = (k.EntityId, StuckKey(o));
        if (!failTimes.TryGetValue(key, out var list)) failTimes[key] = list = new();
        list.Add(realNow);
        list.RemoveAll(t => realNow - t > StuckWindowSeconds);
        if (list.Count >= StuckFailures)
        {
            stuckUntil[key] = realNow + StuckBarSeconds;
            list.Clear();
            stuckNotes++;
            stuckByKind[key.Item2] = stuckByKind.GetValueOrDefault(key.Item2) + 1;
        }
        if (failTimes.Count > 5000) failTimes.Clear();
        if (stuckUntil.Count > 5000) foreach (var old in stuckUntil.Where(kv => kv.Value < realNow).Select(kv => kv.Key).ToList()) stuckUntil.Remove(old);
    }
    private int stuckNotes;
    private readonly Dictionary<string, int> stuckByKind = new();
    /// <summary>Which orders men got stuck on and dropped, since the start, most first.</summary>
    public IEnumerable<KeyValuePair<string, int>> StuckByOrder => stuckByKind.OrderByDescending(kv => kv.Value);
    /// <summary>Men who got stuck on an order and dropped it, since the start.</summary>
    public int StuckDropped => stuckNotes;

    /// <summary>Is this man barred from this order for now, having failed it over and over?</summary>
    private bool Stuck(long id, Order o) => stuckUntil.TryGetValue((id, StuckKey(o)), out var u) && u > realNow;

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
        // Food and roots: not a known patch 150+ out either (testkit08166: food/roots targets up to 168 away past the 96 cap).
        double knownReach = kind is "food" or "roots" ? 120 : double.MaxValue;
        var known = state.Resources.Where(r => KindIs(r.Kind, kind) && r.Failures < 3 && r.Pos.Center.HorizontalDistanceTo(from) <= knownReach)
            .OrderBy(r => r.Pos.Center.HorizontalDistanceTo(from) + D.Danger.At(r.Pos.Center, r.SeenDays) * 30)
            .Select(r => (V3?)r.Pos.Center).FirstOrDefault();
        if (known != null) return known;
        if (gatherOrigin == null && HomeV == null) return null;
        // The chest's makings are found by the Rangers, not guessed at: with no reed bed or clay bank known, gatherers
        // look about home (rings of 32-64), and nobody is sent to open water or a bearing at home height (bench08150-08154:
        // every "reed spot" and "clay spot" that failed was such a guess: rock, air, open water; none a Ranger's find).
        if (kind is "reeds" or "clay") return from; // no home yet: he looks about him where he stands
        // Reeds grow at the water's edge: with none known, go to the nearest water anyone has seen, not a random bearing.
        if (kind == "reeds" && thinkSnap != null)
        {
            V3 o = from;
            int tried = fruitless.TryGetValue(kind, out var fr) && currentDayExact - fr.Day < 3 ? fr.Count : 0;
            var water = thinkSnap.WaterSeen.Where(w => w.HorizontalDistanceTo(o) < 250 && D.Danger.At(w, currentDayExact) <= 1.5 && !GuessTried(kind, w))
                .OrderBy(w => w.HorizontalDistanceTo(o)).Skip(tried).FirstOrDefault();
            if (water != default) return water;
        }
        int tries = fruitless.TryGetValue(kind, out var f) && currentDayExact - f.Day < 3 ? f.Count : 0;
        double reach = Math.Min(kind is "food" or "roots" ? 96 : 200, 28 + 30 * tries); // roots too (testkit08168: 1,087 far targets were roots, 228 out) // food: not 180 out alone (testkit08161 far targets: 655 of 1125 were food gathers)
        V3 dest = from;
        for (int i = 0; i < 6; i++)
        {
            double ang = rng.NextDouble() * Math.PI * 2;
            dest = from + new V3(Math.Cos(ang), 0, Math.Sin(ang)) * (reach * (0.7 + rng.NextDouble() * 0.3));
            if (D.Danger.At(dest, currentDayExact) <= 1.5 && !Unreachable(dest) && !GuessTried(kind, dest)) break;
        }
        return dest;
    }

    /// <summary>
    /// Places men were sent on a guess (no spot known: the nearest water for reeds, a bearing for the rest) and found
    /// nothing, by kind, with the day. bench08150: the "reed spots" and "clay spot" that failed run after run were not
    /// Ranger finds at all but these guesses (water over gravel, a gravel bank), and as no spot was remembered there
    /// nothing was ever given up: five men went to the same stretch of water in five minutes.
    /// </summary>
    private readonly List<(string Kind, V3 At, double Day)> triedGuesses = new();
    internal V3? GatherTargetForTest(string kind) => GatherTarget(kind);
    internal void GuessTriedForTest(string kind, V3 at) => NoteGuessTried(kind, at);
    private bool GuessTried(string kind, V3 at) => triedGuesses.Any(g => g.Kind == kind && currentDayExact - g.Day < 2 && g.At.HorizontalDistanceTo(at) < 24);
    private void NoteGuessTried(string kind, V3 at)
    {
        triedGuesses.RemoveAll(g => currentDayExact - g.Day >= 2);
        if (triedGuesses.Count < 500) triedGuesses.Add((kind, at, currentDayExact));
    }
}

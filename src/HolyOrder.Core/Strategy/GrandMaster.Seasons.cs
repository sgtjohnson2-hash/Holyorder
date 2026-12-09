using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// The year and the storms, as players learn them (research 12-09: wiki Guide:Prepare for Winter, Temporal storm;
/// forum "how do you survive temporal storms", "tips for dealing with temporal storms for beginners").
///
/// Winter: in a temperate climate about five months are too cold to farm. Players lay in food from late summer
/// (cellar, storage vessels, sealed crocks) so the larder carries them to spring; the Order does the same from autumn.
///
/// Temporal storms: announced about 0.35 day ahead, lasting a few hours; drifters (the strongest kinds too) spawn
/// around the living, even in lit rooms. Players come home, stay together in a closed room with food and weapons, and
/// fight from a narrow way in. The Order: on the warning, everyone but the Rangers comes within the camp and no one
/// takes work far out until it has passed; Rangers far out stop where they are and wait it out together.
/// </summary>
public sealed partial class GrandMaster
{
    /// <summary>The warning comes 0.35 day ahead (SystemTemporalStability broadcasts it then).</summary>
    public double StormWarningDays { get; set; } = 0.35;
    /// <summary>Within this of home a man is already in shelter; beyond it he comes in.</summary>
    public double StormShelterRange { get; set; } = 30;
    private bool stormNoted;
    /// <summary>Men under a storm order this think (coming in or holed up): not handed other work.</summary>
    private readonly HashSet<long> stormBound = new();

    /// <summary>
    /// Days of food the larder should hold now: a few days' margin, and in autumn and winter enough for the rest of the
    /// cold. The game only says which season it is, so autumn plans for a whole autumn and winter still ahead and winter
    /// for a whole winter (more than needed late in each: food over is better than food short).
    /// </summary>
    internal double LarderTargetDays(WorldSnapshot snap)
    {
        const double margin = 6;
        double season = Math.Max(4, snap.DaysPerMonth) * 3.0;
        return snap.Season switch { 2 => margin + 2 * season, 3 => margin + season, _ => margin };
    }

    internal static bool StormNear(WorldSnapshot snap, double warning) =>
        snap.StormActive || snap.StormInDays is double d && d < warning;

    private void TemporalStorm(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        stormBound.Clear();
        if (!StormNear(snap, StormWarningDays)) { stormNoted = false; return; }
        if (!stormNoted)
        {
            stormNoted = true;
            D.Note(snap.StormActive ? "The storm is on us. Keep together, weapons to hand." : "A storm of time is coming. All in to the camp before it breaks.");
        }
        if (HomeV is not V3 home) return;
        foreach (var k in alive)
        {
            if (!state.Knights.TryGetValue(k.EntityId, out var prof)) continue;
            if (current.TryGetValue(k.EntityId, out var cur) && cur.Kind == OrderKind.Fight) continue; // the fight comes first
            double d = k.Pos.HorizontalDistanceTo(home);
            if (prof.Ranger)
            {
                // Far out, a Ranger doesn't race the storm home through the drifters: he stops and waits it out.
                if (d <= 120) continue;
                stormBound.Add(k.EntityId);
                if (!(cur?.Reason == "waits out the storm" && !k.JobFinishedOrFailed))
                    Assign(result, k.EntityId, new Order { Kind = OrderKind.Rest, Target = k.Pos, Reason = "waits out the storm", Priority = 7 }, force: true);
                continue;
            }
            if (d <= StormShelterRange) continue;
            stormBound.Add(k.EntityId);
            if (cur?.Reason == "in from the storm" && !k.JobFinishedOrFailed) continue;
            Assign(result, k.EntityId, new Order { Kind = OrderKind.MoveTo, Target = home, Reason = "in from the storm", Priority = 8 }, force: true);
        }
    }

    /// <summary>No work far out while a storm is near: only what is done within the camp, and answering a fight.</summary>
    private void StormJobs(WorldSnapshot snap, List<Job> jobs)
    {
        if (!StormNear(snap, StormWarningDays) || HomeV is not V3 home) return;
        jobs.RemoveAll(j => !j.Label.StartsWith("Answer the call")
            && (j.Where is V3 w && w.HorizontalDistanceTo(home) > StormShelterRange + 10
                || j.Label.StartsWith("Scout") || j.Label.StartsWith("Explore") || j.Label.StartsWith("Rangers") || j.Label.StartsWith("Patrol")
                || j.Label.StartsWith("Ride") || j.Label.StartsWith("Crusade") || j.Label.StartsWith("Hunt")
                || j.Where == null && (j.Label.Contains("gather") || j.Label.StartsWith("Forage"))));
    }
}

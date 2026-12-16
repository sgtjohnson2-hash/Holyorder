using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Tactics;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// The opening (Bill): the founders do not plant a banner on the first flat ground. They find shelter first (a cave,
/// or the ruins of an older people) and take it, so there is a roof before there is a castle. The Rangers range out
/// for it (they bring word back to the band as they would to a castle); everyone else stays together, forages and
/// looks about as they go. From the shelter the castle site is chosen close by, and the founders sleep in the
/// shelter until the camp's beds stand. If none is found in ShelterSearchDays they make do in the open.
/// </summary>
public sealed partial class GrandMaster
{
    /// <summary>Off for old saves and tests that expect founding on the first survey.</summary>
    public bool ShelterFirst { get; set; } = true;
    /// <summary>
    /// Game days before the band gives up and camps in the open. 0.5 was 24 real minutes at the default day length:
    /// the 0.8.5 local run found no cave in 10 minutes and built nothing. 0.15 is about 7 minutes.
    /// </summary>
    public double ShelterSearchDays { get; set; } = 0.15;
    public double ShelterSearchRadius { get; set; } = 200;
    /// <summary>Real seconds of searching (this session) after which they camp in the open, whatever the calendar says.</summary>
    public double ShelterSearchRealSeconds { get; set; } = 240;
    private double searchStartReal = -1;
    private int emptySurveys;

    /// <summary>The mod looks for caves while this is true (before the camp's beds stand).</summary>
    public bool WantsShelter => state.Shelter == null && state.Home == null;

    /// <summary>Where the band is (no home yet) or home is: where finds are told.</summary>
    private V3? Hearth => HomeV ?? state.BandAt;

    /// <summary>Before a home exists. Returns true while still searching (the think ends with these orders).</summary>
    private bool SeekShelter(WorldSnapshot snap, List<KnightState> alive, List<KnightState> free, ThinkResult result)
    {
        var centroid = BattleCommander.Centroid(alive.Select(k => k.Pos));
        if (state.ArrivedDays < 0) state.ArrivedDays = snap.TotalDays;
        state.BandAt ??= centroid;
        if (searchStartReal < 0 || snap.RealSeconds < searchStartReal) searchStartReal = snap.RealSeconds;
        if (state.Shelter == null)
        {
            var found = state.Resources.Where(r => (r.Kind == "cave" || r.Kind == "ruin") && r.Failures < 3 && r.Pos.Center.HorizontalDistanceTo(state.BandAt.Value) < ShelterSearchRadius
                                                   && !state.Lairs.Any(l => l.HorizontalDistanceTo(r.Pos.Center) < LairKeepAway))
                .OrderBy(r => r.Pos.Center.HorizontalDistanceTo(state.BandAt.Value) * (r.Kind == "cave" ? 1 : 0.8) + D.Danger.At(r.Pos.Center, snap.TotalDays) * 40)
                .FirstOrDefault();
            if (found != null)
            {
                state.Shelter = found.Pos; state.ShelterKind = found.Kind;
                D.Note(found.Kind == "cave" ? $"A cave at {found.Pos}: a roof over our heads. We take shelter there." : $"Old ruins at {found.Pos}: walls of a people before us. We take shelter there.");
            }
            else if (snap.TotalDays - state.ArrivedDays > ShelterSearchDays
                     || (searchStartReal >= 0 ? snap.RealSeconds - searchStartReal : 0) > ShelterSearchRealSeconds)
            {
                // Under the sky, but not under a lair: step off to LairKeepAway from the nearest one.
                if (state.Lairs.Where(l => l.HorizontalDistanceTo(centroid) < LairKeepAway).OrderBy(l => l.HorizontalDistanceTo(centroid)).Cast<V3?>().FirstOrDefault() is V3 lr)
                {
                    var away = new V3(centroid.X - lr.X, 0, centroid.Z - lr.Z);
                    double len = Math.Max(1, Math.Sqrt(away.X * away.X + away.Z * away.Z));
                    centroid = new V3(lr.X + away.X / len * (LairKeepAway + 10), centroid.Y, lr.Z + away.Z / len * (LairKeepAway + 10));
                }
                state.Shelter = new BlockPos3((int)centroid.X, (int)centroid.Y, (int)centroid.Z); state.ShelterKind = "open";
                D.Note("No cave, no ruin within a day's ranging. We make our camp under the sky.");
            }
        }
        if (state.Shelter is BlockPos3 sh)
        {
            // Now choose the site close by the shelter.
            if (snap.SiteCandidates.Count == 0 && ++emptySurveys < 5)
            {
                result.RequestSiteSurveyAround = sh.Center; MoveBandTo(sh.Center, free, result, "take shelter");
                // Those already there don't stand about while the ground is surveyed: each to his trade.
                var tj = new List<Job>();
                TradeJobs(snap, sh.Center, tj);
                AssignJobs(result, free.Where(k => !result.Orders.ContainsKey(k.EntityId) && (!current.ContainsKey(k.EntityId) || k.JobFinishedOrFailed)).ToList(), tj, fallback: false);
                LastJobs = tj.Select(j => (j.Label, j.Priority, j.Make)).ToList();
                result.Focus = "Taking shelter; choosing the site";
                return true;
            }
            if (snap.SiteCandidates.Count == 0)
            {
                // The survey found no good ground near the shelter: build beside it on what there is, on a side not
                // already given up as unreachable; if every side is, the shelter itself is cut off: find another.
                var spot = new[] { (6, 0), (-6, 0), (0, 6), (0, -6), (14, 0), (-14, 0), (0, 14), (0, -14) }
                    .Select(o => new BlockPos3(sh.X + o.Item1, lastTerrain!.GroundY(sh.X + o.Item1, sh.Z + o.Item2), sh.Z + o.Item2))
                    .Where(p => !state.AbandonedSites.Any(a => a.Center.HorizontalDistanceTo(p.Center) < 5))
                    .Where(p => p.Y > 1 && Math.Abs(p.Y - sh.Y) < 24) // a column not loaded reads no ground (bench0875: y=-11)
                    .Select(p => (BlockPos3?)p).FirstOrDefault();
                if (spot is not BlockPos3 sp) { state.Shelter = null; emptySurveys = 0; D.Note("Every side of the shelter is cut off. We look for another."); return true; }
                Found(new SiteSurvey { Center = sp, Flatness = 0 }, lastTerrain!,
                    Math.Max(1, alive.Count(k => state.Knights[k.EntityId].Estate != Estate.Serf)), snap.TotalDays);
                return false;
            }
            var near = snap.SiteCandidates.Where(c => c.Center.Center.HorizontalDistanceTo(sh.Center) < 48).ToList();
            var site = CastlePlanner.ChooseSite(near.Count > 0 ? near : snap.SiteCandidates, D, KnownSpots("reeds"), KnownSpots("clay"))!;
            Found(site, lastTerrain!, Math.Max(1, alive.Count(k => state.Knights[k.EntityId].Estate != Estate.Serf)), snap.TotalDays);
            return false;
        }

        // Still searching: the band moves slowly together, foraging; Rangers range out; a few sharp-eyed men look about.
        var night = snap.HourOfDay < 5 || snap.HourOfDay > 21;
        var jobs = new List<Job>();
        var rangers = alive.Where(k => state.Knights[k.EntityId].Ranger).ToList();
        if (!night)
        {
            PlanProspectingRangers(snap, rangers, state.BandAt.Value, jobs);
            for (int q = 0; q < 6; q++)
            {
                double a = q * Math.PI / 3 + rng.NextDouble() * 0.4;
                var c = state.BandAt.Value + new V3(Math.Cos(a), 0, Math.Sin(a)) * (35 + 15 * q % 3);
                jobs.Add(new Job { Label = $"Look for shelter ({q})", Priority = 5.5, Slots = 2, PracticeKey = "scout", Affinity = t => 0.4 + t.Curiosity * 0.8,
                    // The serfs work at their trades from the first hour (Bill); the men and the Rangers look.
                    CanDo = k => state.Knights[k.EntityId].Adult && state.Knights[k.EntityId].Trade == null,
                    Make = _ => new Order { Kind = OrderKind.Scout, Target = c, Reason = "look for a cave or a ruin" } });
            }
            // Game in sight and a weapon in hand: meat while we search (fresh0865: 46 prey in sight, nobody hunted until
            // the camp stood).
            var prey = snap.Sightings.Where(s => s.Stance == Stance.Prey && s.Pos.HorizontalDistanceTo(state.BandAt.Value) < 80)
                .OrderBy(s => s.Pos.HorizontalDistanceTo(state.BandAt.Value)).FirstOrDefault();
            if (prey != null)
                jobs.Add(new Job { Label = "Hunt while we search", Priority = 5.2, Slots = 3, PracticeKey = "hunt", Where = prey.Pos, Affinity = t => 0.6 + t.Courage * 0.6,
                    CanDo = k => k.Weapon.Class != WeaponClass.None,
                    Make = _ => new Order { Kind = OrderKind.Hunt, TargetEntityId = prey.EntityId, Target = prey.Pos, Reason = "meat while we search" } });
            TradeJobs(snap, state.BandAt.Value, jobs);
            jobs.Add(new Job { Label = "Forage while we search", Priority = 5, Slots = Math.Max(4, alive.Count / 2), PracticeKey = "gather:food", Affinity = t => 0.5 + t.Diligence * 0.5,
                CanDo = k => k.FreeSlots > 0, Make = k => new Order { Kind = OrderKind.Gather, ResourceKind = "food", Quantity = 4, Target = k.Pos, Reason = "forage while we search" } });
            jobs.Add(new Job { Label = "Gather sticks and stones while we search", Priority = 4.6, Slots = Math.Max(2, alive.Count / 6), PracticeKey = "gather:stones",
                CanDo = k => k.FreeSlots > 1, Make = k => new Order { Kind = OrderKind.Gather, ResourceKind = "stones", Quantity = 6, Target = k.Pos, Reason = "gather stones for knapping" } });
            // Nobody stands about (Bill, hosted 0.8.9: "they are just standing in a group"): the rest gather what any camp
            // will need, sticks and flint, near the band.
            jobs.Add(new Job { Label = "Gather sticks while we search", Priority = 4.4, Slots = Math.Max(2, alive.Count / 4), PracticeKey = "gather:sticks",
                CanDo = k => k.FreeSlots > 1, Make = k => new Order { Kind = OrderKind.Gather, ResourceKind = "sticks", Quantity = 8, Target = k.Pos, Reason = "gather sticks for the camp" } });
            jobs.Add(new Job { Label = "Look for flint while we search", Priority = 4.2, Slots = Math.Max(2, alive.Count / 8), PracticeKey = "gather:flint",
                CanDo = k => k.FreeSlots > 1, Make = k => new Order { Kind = OrderKind.Gather, ResourceKind = "flint", Quantity = 4, Target = k.Pos, Reason = "look for flint" } });
            AssignJobs(result, free.Where(k => !current.TryGetValue(k.EntityId, out var o) || k.JobFinishedOrFailed || o.Reason == "keep with the band").ToList(), jobs, fallback: false);
        }
        LastJobs = jobs.Select(j => (j.Label, j.Priority, j.Make)).ToList(); // so /holyorder jobs shows the search
        // Stragglers come back to the band; at night all sleep together.
        foreach (var k in free.Where(k => !result.Orders.ContainsKey(k.EntityId) && (night || k.Pos.HorizontalDistanceTo(state.BandAt.Value) > 60 && !state.Knights[k.EntityId].Ranger)))
            Assign(result, k.EntityId, night ? new Order { Kind = OrderKind.Rest, Target = state.BandAt, Reason = "night in the open" }
                                             : new Order { Kind = OrderKind.MoveTo, Target = state.BandAt, Reason = "keep with the band" });
        result.Focus = $"Looking for shelter ({Math.Max(0, ShelterSearchDays - (snap.TotalDays - state.ArrivedDays)) * 24:0.0} h left before we camp in the open)";
        return true;
    }

    private void MoveBandTo(V3 at, List<KnightState> free, ThinkResult result, string why)
    {
        state.BandAt = at;
        foreach (var k in free.Where(k => k.Pos.HorizontalDistanceTo(at) > 12 && !IsBusyWith(k, OrderKind.MoveTo)))
            Assign(result, k.EntityId, new Order { Kind = OrderKind.MoveTo, Target = at, Reason = why });
    }

    /// <summary>Where the founders sleep while the camp's beds are not yet made: the shelter.</summary>
    private V3? ShelterBed => state.Shelter is BlockPos3 s && state.CompletedStage < 0 && state.ShelterKind != "open" ? s.Center : null;
}

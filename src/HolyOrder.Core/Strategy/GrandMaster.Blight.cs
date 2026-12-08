using HolyOrder.Core.Building;
using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// The Murmur: a blight that spreads over the ground, breeds thralls and crawlers, and turns the infected into
/// thralls. To the Order it is an abomination to be purged by fire. Hearts first (only fire kills them, and they feed
/// the rest), then pods (they hatch crawlers), then rot near home and fields. Burners carry a lit torch, work in
/// pairs on hearts, and nobody already sickened is sent back onto the rot.
/// </summary>
public sealed partial class GrandMaster
{
    public const string TorchPattern = "game:torch-*";
    public const double BurnerInfectionLimit = 0.25;

    private bool notedNoHearthForBurning;

    /// <summary>
    /// A heart, pod or spire of the Murmur near home does not wait for the morning: a few volunteers go out with
    /// torches by night while the rest sleep. Rot further off waits for daylight.
    /// </summary>
    private void NightBurning(WorldSnapshot snap, List<KnightState> alive, List<KnightState> free, List<KnightState> watchers, ThinkResult result)
    {
        if (HomeV is not V3 home || !state.Blight.Values.Any(b => (b.Heart || b.Pod || b.Tower) && b.Pos.Center.HorizontalDistanceTo(home) < NightBurnRange)) return;
        var burning = free.Where(k => IsBusyWith(k, OrderKind.Burn)).ToList();
        var jobs = new List<Job>();
        PlanBlight(snap, alive, jobs);
        jobs.RemoveAll(j => !j.Label.StartsWith("Burn the blight") || j.Where is not V3 w || w.HorizontalDistanceTo(home) >= NightBurnRange);
        foreach (var j in jobs) j.Slots = Math.Max(0, j.Slots - burning.Count(k => current.TryGetValue(k.EntityId, out var o) && o.Target is V3 t && j.Where is V3 jw && t.HorizontalDistanceTo(jw) < 2));
        var volunteers = free.Where(k => !watchers.Contains(k) && !burning.Contains(k) && state.Knights[k.EntityId].Adult
                                         && (!current.TryGetValue(k.EntityId, out var o) || o.Kind is OrderKind.Rest or OrderKind.Idle || k.JobFinishedOrFailed)).ToList();
        if (jobs.Count > 0 && volunteers.Count > 0) AssignJobs(result, volunteers, jobs, fallback: false);
        free.RemoveAll(k => (result.Orders.TryGetValue(k.EntityId, out var n) && n.Kind == OrderKind.Burn) || IsBusyWith(k, OrderKind.Burn));
    }

    /// <summary>How near home the Murmur must be for men to go out against it by night.</summary>
    public const double NightBurnRange = 80;

    private void PlanBlight(WorldSnapshot snap, List<KnightState> alive, List<Job> jobs)
    {
        var clouds = snap.Blight.Where(b => b.SporeCloud).Select(b => b.Pos.Center).ToList();
        foreach (var b in snap.Blight.Where(b => !b.SporeCloud))
        {
            string key = FactionState.Key(b.Pos);
            if (!state.Blight.TryGetValue(key, out var site))
            {
                state.Blight[key] = site = new BlightSite { Pos = b.Pos };
                if (b.Heart) D.Note($"A heart of the Murmur beats at {b.Pos}. It must burn.");
                if (b.Tower) D.Note($"A spire of rot stands at {b.Pos}. It must be burned at its foot.");
                D.Danger.Add(b.Pos.Center, b.Heart ? 1.0 : 0.3, snap.TotalDays);
            }
            site.Heart |= b.Heart; site.Pod |= b.Pod; site.Tower |= b.Tower; site.Tree |= b.Tree; site.Size = b.Size; site.LastSeenDays = snap.TotalDays;
        }
        // Forget patches a knight stands near and no longer sees: they burned or withered.
        foreach (var key in state.Blight.Where(kv => alive.Any(k => k.Pos.HorizontalDistanceTo(kv.Value.Pos.Center) < 10)
                                                     && !snap.Blight.Any(b => b.Pos.Center.HorizontalDistanceTo(kv.Value.Pos.Center) < 4))
                                         .Select(kv => kv.Key).ToList())
            state.Blight.Remove(key);
        if (state.Blight.Count == 0) return;

        V3 centre = HomeV ?? (alive.Count > 0 ? Tactics.BattleCommander.Centroid(alive.Select(k => k.Pos)) : V3.Zero);
        DigForTheHeart(snap, centre, jobs);
        int torches = CountMatching(snap.Stockpile, TorchPattern);
        if (torches < 2)
        {
            var plan = planner.Plan(TorchPattern, 4, snap.Stockpile);
            if (plan != null) AddPlanJobs(plan, 4.5, "Torches for the burning", jobs);
        }
        if (torches == 0) return;
        // A torch is lit at a burning hearth: with no firepit standing (and no torch already burning), sending men to
        // burn the rot only sends them to fail. The hearth is planned with the workshops.
        if (!stationsBuilt.Contains(StationKind.Firepit) && CountMatching(snap.Stockpile, "game:torch-*-lit-*") == 0)
        {
            if (!notedNoHearthForBurning) { D.Note("We have torches but no hearth to light them at. The burning waits for the firepit."); notedNoHearthForBurning = true; }
            return;
        }
        notedNoHearthForBurning = false;

        var targets = state.Blight.Values
            .Where(s => s.BurnAttempts < 8 && s.Pos.Center.HorizontalDistanceTo(centre) < 200)
            .Where(s => clouds.All(c => c.HorizontalDistanceTo(s.Pos.Center) > SporeCloudBerth)) // not under a spore cloud
            .OrderByDescending(s => (s.Heart ? 3 : s.Pod || s.Tower ? 2 : 1) * 100 - s.Pos.Center.HorizontalDistanceTo(centre))
            .Take(3).ToList();
        foreach (var site in targets)
        {
            var s = site;
            double near = s.Pos.Center.HorizontalDistanceTo(centre);
            string what = s.Heart ? "heart" : s.Pod ? "pod" : s.Tower ? "spire" : s.Tree ? "rotted tree" : "rot";
            jobs.Add(new Job
            {
                Label = $"Burn the blight {FactionState.Key(s.Pos)}",
                Priority = 4 + (s.Heart ? 2 : s.Pod || s.Tower ? 1 : 0) + (near < 60 ? 2 : 0),
                Slots = s.Heart ? 2 : 1,
                PracticeKey = "burn",
                Where = s.Pos.Center,
                // Holy work: the pious and the zealous want it most.
                Affinity = t => 0.6 + t.Piety * 0.6 + t.Zeal * 0.3,
                CanDo = k => k.Infection < BurnerInfectionLimit && (!s.Heart || k.Weapon.Class != Tactics.WeaponClass.None),
                Make = _ => { s.BurnAttempts++; return new Order { Kind = OrderKind.Burn, Target = s.Pos.Center, ResourceKind = what, Reason = $"purge the {what} with fire", Priority = 7 }; }
            });
        }
    }

    /// <summary>Knights sickened by the rot are pulled off whatever they do and kept off it until it fades.</summary>
    /// <summary>How far a man keeps from a spore cloud.</summary>
    public const double SporeCloudBerth = 8;

    /// <summary>
    /// A spore cloud can't be fought: whoever is within its berth walks out of it, upwind of nothing in particular,
    /// straight away from it. Fighting men too: the cloud kills more surely than the enemy.
    /// </summary>
    private HashSet<long> AvoidSporeClouds(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        var fled = new HashSet<long>();
        var clouds = snap.Blight.Where(b => b.SporeCloud).Select(b => b.Pos.Center).ToList();
        if (clouds.Count == 0) return fled;
        foreach (var k in alive)
        {
            var c = clouds.OrderBy(c => c.HorizontalDistanceTo(k.Pos)).First();
            double d = c.HorizontalDistanceTo(k.Pos);
            if (d > SporeCloudBerth) continue;
            var away = (k.Pos - c).HorizontalNormalized();
            if (away.Equals(V3.Zero)) away = new V3(1, 0, 0);
            var to = k.Pos + away * (SporeCloudBerth * 2 - d);
            Assign(result, k.EntityId, new Order { Kind = OrderKind.MoveTo, Target = to, Priority = 9, Reason = "away from the spore cloud" }, force: true);
            fled.Add(k.EntityId);
        }
        return fled;
    }

    private void KeepTheSickOffTheRot(List<KnightState> alive, ThinkResult result)
    {
        if (state.Blight.Count == 0 && alive.All(k => k.Infection <= 0)) return;
        foreach (var k in alive.Where(k => k.Infection >= 0.4))
            if (!current.TryGetValue(k.EntityId, out var o) || o.Reason != "the rot is in him")
                Assign(result, k.EntityId, new Order { Kind = OrderKind.Rest, Target = ClearOfRot(HomeV ?? k.Pos), Reason = "the rot is in him" }, force: true);
    }

    /// <summary>How far from the rot a man must lie down to be clear of it.</summary>
    public const double RotBerth = 14;

    /// <summary>
    /// A place near this one that is clear of the rot: the place itself if nothing is near, else the point around it
    /// (out to 60 blocks) furthest from any known blight. Nobody is sent to rest on the rot, even at home.
    /// </summary>
    private V3 ClearOfRot(V3 p)
    {
        if (state.Blight.Count == 0) return p;
        double Near(V3 q) => state.Blight.Values.Min(b => b.Pos.Center.HorizontalDistanceTo(q));
        if (Near(p) >= RotBerth) return p;
        V3 best = p; double bestD = Near(p);
        foreach (double r in new[] { 20.0, 35, 50, 60 })
            for (int i = 0; i < 12; i++)
            {
                double a = i * Math.PI / 6;
                var q = p + new V3(Math.Cos(a), 0, Math.Sin(a)) * r;
                if (Unreachable(q)) continue;
                double d = Near(q) - r * 0.05; // a little nearer home is better
                if (d > bestD) { bestD = d; best = q; }
            }
        if (!notedRotAtHome && p.HorizontalDistanceTo(HomeV ?? p) < 1)
        {
            notedRotAtHome = true;
            D.Note("The rot has come to our very door. The people are bidden to sleep clear of it until it is burned.");
        }
        return best;
    }
    private bool notedRotAtHome;

    /// <summary>
    /// The Murmur near home and no fire to burn it with: the hearth, torches and firewood come before everything but
    /// food and war. (Without this the camp went on knapping spears while the rot crept in.)
    /// </summary>
    private void FireBeforeTheRot(WorldSnapshot snap, List<Job> jobs)
    {
        if (HomeV is not V3 home || !state.Blight.Values.Any(b => b.Pos.Center.HorizontalDistanceTo(home) < NightBurnRange)) return;
        bool hearth = stationsBuilt.Contains(StationKind.Firepit);
        foreach (var j in jobs)
        {
            if (!hearth && (j.Label.StartsWith("Hearth") || j.Label == $"Set up the {StationKind.Firepit}")) j.Priority = Math.Max(j.Priority, 7.5);
            if (j.Label.StartsWith("Torches for the burning")) j.Priority = Math.Max(j.Priority, 7);
        }
    }

    /// <summary>
    /// Murmur 0.3.1 buries its prime heart up to 4 blocks under the soil, out of sight. The Order finds it as a player
    /// would: where the rot lies thickest and no heart has been seen, men dig a stepped trench down five blocks (a
    /// shovel's work) and look. Nothing tells them where it is; each fruitless trench is remembered and the next is
    /// dug a little further round the middle of the rot.
    /// </summary>
    private void DigForTheHeart(WorldSnapshot snap, V3 centre, List<Job> jobs)
    {
        var rot = state.Blight.Values.Where(b => !b.Heart && !b.Pod && b.Pos.Center.HorizontalDistanceTo(centre) < 200).ToList();
        if (rot.Count < 4 || state.Blight.Values.Any(b => b.Heart)) return;
        // The middle of the rot, weighted by how thick each patch is.
        double w = rot.Sum(b => Math.Max(1, b.Size));
        var mid = new V3(rot.Sum(b => b.Pos.X * Math.Max(1, b.Size)) / w, rot.Average(b => b.Pos.Y), rot.Sum(b => b.Pos.Z * Math.Max(1, b.Size)) / w);
        // A trench in hand: keep at it until it is dug.
        if (state.HeartDig is CastleStage dig)
        {
            if (PlanPlacements(dig.Placements, "trench into the rot", 5.5, snap, jobs, "Dig for the Murmur's heart")) return;
            state.HeartDigsDone.Add(dig.Placements[0].Pos);
            state.HeartDig = null;
            D.Note("The trench is dug into the rot. No heart there.");
            return; // a heart there would have been seen from the bottom and is now known
        }
        int n = state.HeartDigsDone.Count;
        if (n >= 12) return; // a dozen trenches: it is not here, or not this deep
        double ang = n * 2.4, r = n == 0 ? 0 : 3 + 2.5 * Math.Sqrt(n);
        int x = (int)Math.Round(mid.X + Math.Cos(ang) * r), z = (int)Math.Round(mid.Z + Math.Sin(ang) * r);
        if (lastTerrain == null) return;
        var cells = new List<Placement>();
        // Five cells in a line, each a block deeper: a stair a man can walk down, and the head of the trench he can see from.
        for (int i = 0; i < 5; i++)
        {
            int cx = x + i, g = lastTerrain.GroundY(cx, z);
            for (int y = g - 1; y >= g - 1 - i - 1 && y >= g - 6; y--) cells.Add(new Placement(new BlockPos3(cx, y, z), Material.Ditch, 70));
        }
        state.HeartDig = new CastleStage(70, "Heart trench", cells);
        D.Note(n == 0 ? "No heart shows in the rot. It must lie underground: we dig where the rot is thickest." : "We dig again, further round the rot.");
        PlanPlacements(cells, "trench into the rot", 5.5, snap, jobs, "Dig for the Murmur's heart");
    }
}

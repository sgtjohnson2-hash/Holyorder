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
        int torches = CountMatching(snap.Stockpile, TorchPattern);
        if (torches < 2)
        {
            var plan = planner.Plan(TorchPattern, 4, snap.Stockpile);
            if (plan != null) AddPlanJobs(plan, 4.5, "Torches for the burning", jobs);
        }
        if (torches == 0) return;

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
                Assign(result, k.EntityId, new Order { Kind = OrderKind.Rest, Target = HomeV ?? k.Pos, Reason = "the rot is in him" }, force: true);
    }
}

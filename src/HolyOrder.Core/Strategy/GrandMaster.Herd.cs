using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// Husbandry and horses. A paddock outside the walls, animals led in on a rope, a trough kept full so they breed
/// and tame over generations, rideable animals saddled, bridled and broken (the game throws the rider until the
/// animal accepts him, so this costs real falls), and broken mounts assigned to knights by rank.
/// </summary>
public sealed partial class GrandMaster
{
    public const int HerdPerPaddock = 8;

    private void PlanHerd(WorldSnapshot snap, List<KnightState> alive, double foodDays, List<Job> jobs)
    {
        if (state.Home is not BlockPos3 home || lastTerrain == null) return;

        // Forget animals that died or wandered off for good.
        var seen = new HashSet<long>(snap.Animals.Select(a => a.EntityId));
        foreach (var id in state.Herd.Keys.Where(id => !seen.Contains(id)).ToList())
            if (snap.TotalDays - state.Herd[id].AcquiredDays > 0.5) state.Herd.Remove(id);

        // The Order's own beasts (the founders' horses among them) are tacked, broken and ridden from the start: that
        // needs no paddock, only saddle and bridle made for real (the 0.8.0 live run: horses stood by untouched for
        // want of a ringwork and a paddock).
        {
            var herd = snap.Animals.Where(a => state.Herd.ContainsKey(a.EntityId)).ToList();
            if (herd.Count > 0)
            {
                // Mounts: saddle, bridle, break. Then assign by rank.
                foreach (var a in herd.Where(a => a.Rideable && !a.IsBaby))
                {
                    var animal = a;
                    if (!a.HasSaddle || !a.HasBridle)
                    {
                        var need = !a.HasSaddle ? equipment.SaddlePatterns : equipment.BridlePatterns;
                        if (Have(snap.ChestStock, need) > 0)
                            jobs.Add(new Job { Label = "Tack up a mount", Priority = 2.9, PracticeKey = "herd", Where = a.Pos,
                                Make = _ => new Order { Kind = OrderKind.Tend, Animal = AnimalTask.Saddle, TargetEntityId = animal.EntityId, Target = animal.Pos, Reason = "saddle and bridle" } });
                        else
                        {
                            var plan = need.Select(p => CachedPlan(snap, p, 1)).FirstOrDefault(p => p != null);
                            if (plan != null) AddPlanJobs(plan, 2.4, "Tack", jobs);
                        }
                        continue;
                    }
                    if (a.SaddleBreaksLeft > 0 && snap.TotalDays - a.LastSaddleBreakDays > 1)
                    {
                        // Breaking a horse is for the brave: the animal throws its rider, and the fall hurts.
                        jobs.Add(new Job { Label = "Break a mount", Priority = 2.7, PracticeKey = "riding", Where = a.Pos,
                            Affinity = t => 0.2 + t.Courage * 1.2,
                            CanDo = k => k.HealthFraction > 0.8 && state.Knights.TryGetValue(k.EntityId, out var p) && p.Estate.Rank() >= Estate.ManAtArms.Rank(),
                            Make = _ => new Order { Kind = OrderKind.Tend, Animal = AnimalTask.SaddleBreak, TargetEntityId = animal.EntityId, Target = animal.Pos, Reason = "break the beast to the saddle" } });
                    }
                }
                AssignMounts(herd, alive);
            }
            // Before there is a paddock, the beasts keep with us: led back on a rope if they stray.
            if (Hearth is V3 hv && CountMatching(snap.Stockpile, equipment.RopeItem) > 0)
                foreach (var a in herd.Where(a => !state.Herd[a.EntityId].Penned && a.LeadBy == null && a.RiderId == null && a.Pos.HorizontalDistanceTo(hv) > 30).Take(2))
                {
                    var animal = a;
                    jobs.Add(new Job { Label = $"Lead a {Family(a.Code)} back", Priority = 3, PracticeKey = "herd", Where = a.Pos,
                        Make = _ => new Order { Kind = OrderKind.Tend, Animal = AnimalTask.Lead, TargetEntityId = animal.EntityId, Target = hv, Reason = $"lead the {Family(animal.Code)} back to the camp" } });
                }
        }
        // Pens are stone-age work (wattle from sticks and a knife, rough-hewn fence from logs and an axe): the paddock
        // is marked once the camp stands, not after the ringwork.
        if (state.CompletedStage < 0) { HerdStatus = $"paddock and herdsmen wait for the camp (stage {state.CompletedStage}); hunting and butchering go on meanwhile. Beasts in sight: {snap.Animals.Count}, prey sighted: {snap.Sightings.Count(s => s.Stance == Stance.Prey)}"; return; }
        ChooseHerdsmen(snap, alive);
        bool interesting = snap.Animals.Any(a => a.CanLead || a.Rideable || a.TrapSmall || a.TrapLarge) || state.Herd.Count > 0;
        if (state.Paddocks.Count == 0 && interesting)
        {
            state.Paddocks.Add(CastlePlanner.Paddock(0, home, lastTerrain.GroundY, state.GateDirection, Math.Max(state.Knights.Count, 6)));
            D.Note("The reeve marks out a paddock. Beasts are wealth.");
        }
        if (state.Paddocks.Count == 0) { HerdStatus = $"no paddock: no beast seen that can be led, ridden or trapped (beasts in sight: {snap.Animals.Count})"; return; }
        if (state.Herd.Count >= state.Paddocks.Count * HerdPerPaddock && state.Paddocks.Count < 3)
            state.Paddocks.Add(CastlePlanner.Paddock(state.Paddocks.Count, home, lastTerrain.GroundY, state.GateDirection, Math.Max(state.Knights.Count, 6)));

        bool paddockOpen = true;
        foreach (var pd in state.Paddocks)
            if (PlanPlacements(pd.Placements, pd.Name, 2.4, snap, jobs, $"Build {pd.Name}")) paddockOpen = false;
        var pen = state.Paddocks[0];
        V3 penCentre = pen.Placements.First(p => p.Material == Material.Station).Pos.Center;
        if (!paddockOpen) { HerdStatus = $"building {pen.Name} ({pen.Placements.Count(p => state.Placed.Contains(FactionState.Key(p.Pos)))}/{pen.Placements.Count} placed)"; return; }
        HerdStatus = $"paddock ready; {state.Herd.Count} kept beasts, {snap.Animals.Count} in sight, {state.Traps.Count} traps set";

        // Capture. The game's rope only holds animals of generation 2 and up (ropetieable minGeneration 2): a wild
        // beast can't be led. Strays of our own blood are led back on a rope; wild fowl and young are taken in baited
        // traps, as a player does (reed basket trap: hens 50%, lambs/kids/piglets 30%; trap crate: young beasts 70%).
        int room = state.Paddocks.Count * HerdPerPaddock - state.Herd.Count;
        PlanTraps(snap, home, penCentre, room, jobs);
        var wild = snap.Animals.Where(a => a.CanLead && !state.Herd.ContainsKey(a.EntityId) && a.LeadBy == null
                                           && a.Pos.HorizontalDistanceTo(home.Center) < 80)
            .OrderByDescending(a => (a.Rideable ? 3 : 0) + (a.Milkable ? 1 : 0) - a.Pos.HorizontalDistanceTo(home.Center) / 40).ToList();
        if (room > 0 && wild.Count > 0)
        {
            if (CountMatching(snap.Stockpile, equipment.RopeItem) == 0)
            {
                var plan = CachedPlan(snap, equipment.RopeItem, 2);
                if (plan != null) AddPlanJobs(plan, 2.3, "Rope for the herd", jobs);
            }
            else
            {
                foreach (var a in wild.Take(Math.Min(room, 2)))
                {
                    var animal = a;
                    jobs.Add(new Job { Label = $"Bring in a {Family(a.Code)}", Priority = a.Rideable ? 3.2 : 2.4, PracticeKey = "herd", Where = a.Pos,
                        Affinity = t => 0.5 + t.Diligence * 0.3 + t.Courage * 0.3, CanDo = HerdHand,
                        Make = _ => new Order { Kind = OrderKind.Tend, Animal = AnimalTask.Lead, TargetEntityId = animal.EntityId, Target = penCentre,
                            Reason = $"lead the {Family(animal.Code)} to the paddock" } });
                }
            }
        }
        // Led animals arrive: the mod releases them inside; record them here once they stand in the pen.
        foreach (var a in snap.Animals.Where(a => a.Pos.HorizontalDistanceTo(penCentre) < 5 && !state.Herd.ContainsKey(a.EntityId)))
            state.Herd[a.EntityId] = new KeptAnimal { EntityId = a.EntityId, Code = a.Code, AcquiredDays = snap.TotalDays, Penned = true };

        var herdNow = snap.Animals.Where(a => state.Herd.ContainsKey(a.EntityId)).ToList();
        if (herdNow.Count == 0) return;
        AssignMounts(herdNow, alive); // beasts just penned can be given out at once

        // Feeding: a fed herd breeds, and each generation born in captivity is tamer.
        bool troughBuilt = stationsBuilt.Contains(StationKind.Trough);
        if (troughBuilt && herdNow.Any(a => a.Hungry))
        {
            if (Have(snap.Stockpile, equipment.FeedPatterns) > 0)
                jobs.Add(new Job { Label = "Feed the herd", Priority = 2.8, PracticeKey = "herd", Where = penCentre, CanDo = HerdHand,
                    Make = _ => new Order { Kind = OrderKind.Tend, Animal = AnimalTask.Feed, Target = penCentre, Reason = "fill the trough" } });
            else
            {
                // Fodder is a crop: grain or roots from the fields (or wild crops) - never dry grass.
                var plan = equipment.FeedPatterns.Select(f => CachedPlan(snap, f, 8)).FirstOrDefault(pl => pl != null);
                if (plan != null) AddPlanJobs(plan, 2.2, "Fodder", jobs);
            }
        }


        PlanHusbandry(snap, herdNow, penCentre, foodDays, jobs);
    }

    /// <summary>Broken, tacked mounts go to the knights by estate (nobles, then knights, then squires), then by seniority.</summary>
    private void AssignMounts(List<AnimalSighting> herd, List<KnightState> alive)
    {
        var ready = herd.Where(a => a.Rideable && a.HasSaddle && a.HasBridle && a.SaddleBreaksLeft == 0).ToList();
        var aliveIds = new HashSet<long>(alive.Select(k => k.EntityId));
        foreach (var kept in state.Herd.Values)
            if (kept.RiderId is long r && !aliveIds.Contains(r)) kept.RiderId = null;
        var riders = state.Knights.Values.Where(p => aliveIds.Contains(p.EntityId) && p.Estate.Rank() >= Estate.ManAtArms.Rank()
                                                     && !state.Herd.Values.Any(h => h.RiderId == p.EntityId))
            .OrderByDescending(p => p.Estate.Rank()).ThenBy(p => p.JoinedTotalDays).ToList();
        foreach (var a in ready.Where(a => state.Herd[a.EntityId].RiderId == null))
        {
            if (riders.Count == 0) break;
            var p = riders[0]; riders.RemoveAt(0);
            state.Herd[a.EntityId].RiderId = p.EntityId;
            D.Note($"{p.Styled} is given a {Family(a.Code)} to ride.");
        }
    }

    /// <summary>A beast that is ours from the start (the founders' horses and stock): kept, not yet penned.</summary>
    public void AdoptAnimal(long id, string code, double day)
    {
        if (!state.Herd.ContainsKey(id)) state.Herd[id] = new KeptAnimal { EntityId = id, Code = code, AcquiredDays = day, Penned = false };
    }

    /// <summary>The mount assigned to a knight, if any.</summary>
    public long? MountOf(long knightId) => state.Herd.Values.FirstOrDefault(h => h.RiderId == knightId)?.EntityId;

    private static string Family(string code)
    {
        string path = code.Contains(':') ? code[(code.IndexOf(':') + 1)..] : code;
        int dash = path.IndexOf('-');
        return dash > 0 ? path[..dash] : path;
    }
}

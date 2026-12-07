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
        if (state.Home is not BlockPos3 home || lastTerrain == null || state.CompletedStage < 1) return;

        // Forget animals that died or wandered off for good.
        var seen = new HashSet<long>(snap.Animals.Select(a => a.EntityId));
        foreach (var id in state.Herd.Keys.Where(id => !seen.Contains(id)).ToList())
            if (snap.TotalDays - state.Herd[id].AcquiredDays > 0.5) state.Herd.Remove(id);

        bool interesting = snap.Animals.Any(a => a.CanLead || a.Rideable);
        if (state.Paddocks.Count == 0 && interesting)
        {
            state.Paddocks.Add(CastlePlanner.Paddock(0, home, lastTerrain.GroundY, state.GateDirection, Math.Max(state.Knights.Count, 6)));
            D.Note("The reeve marks out a paddock. Beasts are wealth.");
        }
        if (state.Paddocks.Count == 0) return;
        if (state.Herd.Count >= state.Paddocks.Count * HerdPerPaddock && state.Paddocks.Count < 3)
            state.Paddocks.Add(CastlePlanner.Paddock(state.Paddocks.Count, home, lastTerrain.GroundY, state.GateDirection, Math.Max(state.Knights.Count, 6)));

        bool paddockOpen = true;
        foreach (var pd in state.Paddocks)
            if (PlanPlacements(pd.Placements, pd.Name, 2.4, snap, jobs, $"Build {pd.Name}")) paddockOpen = false;
        var pen = state.Paddocks[0];
        V3 penCentre = pen.Placements.First(p => p.Material == Material.Station).Pos.Center;
        if (!paddockOpen) return;

        // Capture: lead wild animals in on a rope. Riding animals first, then milk and wool beasts, then the rest.
        int room = state.Paddocks.Count * HerdPerPaddock - state.Herd.Count;
        var wild = snap.Animals.Where(a => a.CanLead && !state.Herd.ContainsKey(a.EntityId) && a.LeadBy == null
                                           && a.Pos.HorizontalDistanceTo(home.Center) < 80)
            .OrderByDescending(a => (a.Rideable ? 3 : 0) + (a.Milkable ? 1 : 0) - a.Pos.HorizontalDistanceTo(home.Center) / 40).ToList();
        if (room > 0 && wild.Count > 0)
        {
            if (CountMatching(snap.Stockpile, equipment.RopeItem) == 0)
            {
                var plan = planner.Plan(equipment.RopeItem, 2, snap.Stockpile);
                if (plan != null) AddPlanJobs(plan, 2.3, "Rope for the herd", jobs);
            }
            else
            {
                foreach (var a in wild.Take(Math.Min(room, 2)))
                {
                    var animal = a;
                    jobs.Add(new Job { Label = $"Bring in a {Family(a.Code)}", Priority = a.Rideable ? 3.2 : 2.4, PracticeKey = "herd", Where = a.Pos,
                        Affinity = t => 0.5 + t.Diligence * 0.3 + t.Courage * 0.3,
                        Make = _ => new Order { Kind = OrderKind.Tend, Animal = AnimalTask.Lead, TargetEntityId = animal.EntityId, Target = penCentre,
                            Reason = $"lead the {Family(animal.Code)} to the paddock" } });
                }
            }
        }
        // Led animals arrive: the mod releases them inside; record them here once they stand in the pen.
        foreach (var a in snap.Animals.Where(a => a.Pos.HorizontalDistanceTo(penCentre) < 5 && !state.Herd.ContainsKey(a.EntityId)))
            state.Herd[a.EntityId] = new KeptAnimal { EntityId = a.EntityId, Code = a.Code, AcquiredDays = snap.TotalDays, Penned = true };

        var herd = snap.Animals.Where(a => state.Herd.ContainsKey(a.EntityId)).ToList();
        if (herd.Count == 0) return;

        // Feeding: a fed herd breeds, and each generation born in captivity is tamer.
        bool troughBuilt = stationsBuilt.Contains(StationKind.Trough);
        if (troughBuilt && herd.Any(a => a.Hungry))
        {
            if (Have(snap.Stockpile, equipment.FeedPatterns) > 0)
                jobs.Add(new Job { Label = "Feed the herd", Priority = 2.8, PracticeKey = "herd", Where = penCentre,
                    Make = _ => new Order { Kind = OrderKind.Tend, Animal = AnimalTask.Feed, Target = penCentre, Reason = "fill the trough" } });
            else
            {
                var plan = planner.Plan(equipment.FeedPatterns[0], 8, snap.Stockpile) ?? planner.Plan("game:drygrass", 8, snap.Stockpile);
                if (plan != null) AddPlanJobs(plan, 2.2, "Fodder", jobs);
            }
        }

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
                    var plan = need.Select(p => planner.Plan(p, 1, snap.Stockpile)).FirstOrDefault(p => p != null);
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

        // Slaughter surplus when the larder is empty: the herd is a food reserve too (never the mounts).
        if (foodDays < 1.5 && herd.Count > 4)
        {
            var spare = herd.Where(a => !a.Rideable && !a.IsBaby).OrderByDescending(a => a.Health).FirstOrDefault();
            if (spare != null)
                jobs.Add(new Job { Label = "Slaughter", Priority = 5, PracticeKey = "hunt", Where = spare.Pos,
                    CanDo = k => k.Weapon.Class != Tactics.WeaponClass.None || k.HasKnife,
                    Make = _ => new Order { Kind = OrderKind.Hunt, TargetEntityId = spare.EntityId, Target = spare.Pos, Reason = "the larder is empty" } });
        }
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

    /// <summary>The mount assigned to a knight, if any.</summary>
    public long? MountOf(long knightId) => state.Herd.Values.FirstOrDefault(h => h.RiderId == knightId)?.EntityId;

    private static string Family(string code)
    {
        string path = code.Contains(':') ? code[(code.IndexOf(':') + 1)..] : code;
        int dash = path.IndexOf('-');
        return dash > 0 ? path[..dash] : path;
    }
}

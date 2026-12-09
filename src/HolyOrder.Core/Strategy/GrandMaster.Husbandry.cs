using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// The herdsmen: a standing group of serfs whose work is the beasts, done the way the game wants it done (1.22.7
/// entities/animal/*): wild fowl and young taken in baited traps, a trough of grain or vegetables kept full (ten
/// portions eaten before a ewe, nanny or sow will breed again, four for a hen), one male kept to five females,
/// eggs taken from the hen boxes once the flock is big enough (hens left their eggs to hatch until then),
/// mothers milked into a pail within 21 days of giving birth and the milk poured into a barrel, and the surplus
/// slaughtered and butchered with a knife (meat, hide, fat) rather than eaten into the breeding stock.
/// </summary>
public sealed partial class GrandMaster
{
    private int herdsmenAlive;

    /// <summary>Where the herd planning stopped on the last think, for /holyorder herd.</summary>
    public string HerdStatus { get; private set; } = "not thought yet";

    /// <summary>Any herd job: a herdsman, or anyone while the Order has none.</summary>
    private bool HerdHand(KnightState k) => herdsmenAlive == 0 || state.Herdsmen.Contains(k.EntityId);

    private void ChooseHerdsmen(WorldSnapshot snap, List<KnightState> alive)
    {
        var aliveIds = new HashSet<long>(alive.Select(k => k.EntityId));
        state.Herdsmen.RemoveWhere(id => !aliveIds.Contains(id) || !state.Knights.ContainsKey(id));
        int beasts = Math.Max(state.Herd.Count, state.Traps.Count);
        int want = beasts == 0 && state.Paddocks.Count == 0 ? 0 : Math.Max(2, (int)Math.Ceiling(beasts / (double)Math.Max(1, equipment.AnimalsPerHerdsman)));
        if (state.Herdsmen.Count < want)
        {
            // Serfs first (the reeve's men), the ones who like the work; men-at-arms only if there are no serfs.
            var pool = state.Knights.Values.Where(p => aliveIds.Contains(p.EntityId) && p.Adult && !state.Herdsmen.Contains(p.EntityId)
                                                      && p.Estate == Estate.Serf && !p.Ranger).ToList();
            foreach (var p in pool.OrderByDescending(p => (p.Mind?.Like("herd") ?? 0) + p.Traits.Diligence * 0.5)
                         .Take(want - state.Herdsmen.Count))
            {
                state.Herdsmen.Add(p.EntityId);
                D.Note($"{p.Styled} is made a herdsman.");
            }
        }
        while (state.Herdsmen.Count > want && want > 0) state.Herdsmen.Remove(state.Herdsmen.First());
        herdsmenAlive = state.Herdsmen.Count;
    }

    /// <summary>Set baited traps where wild trappable animals graze; check them; carry the catch home.</summary>
    private void PlanTraps(WorldSnapshot snap, BlockPos3 home, V3 penCentre, int room, List<Job> jobs)
    {
        // Check what's set: twice a day, or as soon as it has stood half a day.
        foreach (var t in state.Traps.ToList())
        {
            if (snap.TotalDays - t.CheckedDays < 0.5) continue;
            var trap = t;
            jobs.Add(new Job { Label = $"Check the {trap.For} trap", Priority = 2.9, PracticeKey = "herd", Where = trap.Pos.Center, CanDo = HerdHand,
                Make = _ => { trap.CheckedDays = snap.TotalDays; return new Order { Kind = OrderKind.Tend, Animal = AnimalTask.CheckTrap, Target = trap.Pos.Center,
                    Waypoints = new() { penCentre }, Reason = $"see if the {trap.For} trap has caught anything" }; } });
        }
        state.Traps.RemoveAll(t => snap.TotalDays - t.SetDays > 6); // the mod picks the trap up when it checks; a lost one is forgotten

        if (room <= state.Traps.Count) return;
        var game = snap.Animals.Where(a => !state.Herd.ContainsKey(a.EntityId) && !a.CanLead && (a.TrapSmall || a.TrapLarge)
                                           && a.Pos.HorizontalDistanceTo(home.Center) < 96
                                           && !state.Traps.Any(t => t.Pos.Center.HorizontalDistanceTo(a.Pos) < 12))
            .OrderBy(a => a.Pos.HorizontalDistanceTo(home.Center)).ToList();
        if (game.Count == 0) return;
        var target = game[0];
        string trapItem = target.TrapSmall ? equipment.SmallTrap : equipment.LargeTrap;
        bool haveTrap = CountMatching(snap.Stockpile, trapItem) > 0;
        bool haveBait = Have(snap.Stockpile, equipment.TrapBaitPatterns) > 0;
        if (!haveTrap)
        {
            var plan = CachedPlan(snap, trapItem, 1);
            if (plan != null) AddPlanJobs(plan, 2.6, "Make a trap", jobs);
            return;
        }
        if (!haveBait)
        {
            var plan = equipment.TrapBaitPatterns.Select(b => CachedPlan(snap, b, 2)).FirstOrDefault(pl => pl != null);
            if (plan != null) AddPlanJobs(plan, 2.4, "Bait for the traps", jobs);
            return;
        }
        string kind = Family(target.Code);
        var at = new BlockPos3((int)Math.Floor(target.Pos.X) + 2, (int)Math.Floor(target.Pos.Y), (int)Math.Floor(target.Pos.Z) + 2);
        jobs.Add(new Job { Label = $"Set a trap for a {kind}", Priority = 2.7, PracticeKey = "herd", Where = target.Pos, CanDo = HerdHand,
            Affinity = t => 0.5 + t.Diligence * 0.4,
            Make = _ =>
            {
                state.Traps.Add(new TrapRecord { Pos = at, SetDays = snap.TotalDays, CheckedDays = snap.TotalDays, For = kind });
                return new Order { Kind = OrderKind.Tend, Animal = AnimalTask.SetTrap, Target = at.Center, ResourceKind = trapItem, Reason = $"bait a trap for the {kind}" };
            } });
    }

    private void PlanHusbandry(WorldSnapshot snap, List<AnimalSighting> herd, V3 penCentre, double foodDays, List<Job> jobs)
    {
        var byKind = herd.GroupBy(a => Family(a.Code)).ToDictionary(g => g.Key, g => g.ToList());

        // Eggs: hens sit their eggs (5 days) when a rooster is near. Until the flock is big enough, leave them.
        if (stationsBuilt.Contains(StationKind.Henbox) && byKind.TryGetValue("chicken", out var fowl) && fowl.Count >= equipment.BreedTo
            && snap.TotalDays - lastEggDays > 0.5)
            jobs.Add(new Job { Label = "Collect eggs", Priority = foodDays < 3 ? 4 : 2.6, PracticeKey = "herd", Where = penCentre, CanDo = HerdHand,
                Make = _ => { lastEggDays = snap.TotalDays; return new Order { Kind = OrderKind.Tend, Animal = AnimalTask.CollectEggs, Target = penCentre,
                    ResourceKind = fowl.Count >= equipment.BreedTo * 2 ? "all" : null, Reason = "take the eggs from the hen boxes" }; } });

        // Milk: mothers in milk, once a day each, into a pail and then a barrel.
        bool pail = CountMatching(snap.Stockpile, equipment.MilkPail) > 0;
        bool barrel = stationsBuilt.Contains(StationKind.Barrel);
        foreach (var a in herd.Where(a => a.CanMilkNow).Take(2))
        {
            if (!pail || !barrel) break;
            var animal = a;
            jobs.Add(new Job { Label = $"Milk the {Family(a.Code)}", Priority = 2.7, PracticeKey = "herd", Where = a.Pos, CanDo = k => HerdHand(k) && k.FreeSlots > 0,
                Make = _ => new Order { Kind = OrderKind.Tend, Animal = AnimalTask.Milk, TargetEntityId = animal.EntityId, Target = animal.Pos,
                    Waypoints = new() { penCentre }, Reason = $"milk the {Family(animal.Code)}" } });
        }
        if (herd.Any(a => a.CanMilkNow) && !pail && barrel)
        {
            var plan = CachedPlan(snap, equipment.MilkPail, 1);
            if (plan != null) AddPlanJobs(plan, 2.2, "A milk pail", jobs);
        }

        // Breeding stock and the table. Keep one male to FemalesPerMale females of each kind; surplus males, and
        // anything past the paddocks' room, are slaughtered. When the larder is low, more goes, never the last pair.
        int room = state.Paddocks.Count * HerdPerPaddock;
        var cull = new List<AnimalSighting>();
        foreach (var (kind, beasts) in byKind)
        {
            var adults = beasts.Where(b => !b.IsBaby && !b.Rideable && state.Herd.TryGetValue(b.EntityId, out var kept) && kept.RiderId == null).ToList();
            var males = adults.Where(b => b.Male).OrderBy(b => b.Health).ToList();
            var females = adults.Where(b => b.Female).ToList();
            int keepMales = Math.Max(1, (int)Math.Ceiling(females.Count / (double)Math.Max(1, equipment.FemalesPerMale)));
            if (females.Count > 0) cull.AddRange(males.Skip(keepMales));
            // Starving: the herd is a larder too, down to a breeding pair.
            if (foodDays < 1.5 && beasts.Count > 2)
                cull.AddRange(adults.Except(cull).Where(b => !(b.Male && males.IndexOf(b) == 0) && !(b.Female && females.IndexOf(b) == 0)).Take(1));
        }
        if (herd.Count > room) cull.AddRange(herd.Where(b => !b.IsBaby && !b.Rideable && !cull.Contains(b)).Take(herd.Count - room));
        foreach (var a in cull.Distinct().Take(2))
        {
            var animal = a;
            jobs.Add(new Job { Label = $"Slaughter a {Family(a.Code)}", Priority = foodDays < 1.5 ? 5 : foodDays < 4 ? 3.6 : 2.4, PracticeKey = "hunt", Where = a.Pos,
                // Killing is any armed hand's; butchering takes a knife.
                CanDo = k => HerdHand(k) && k.HasKnife,
                Make = _ => new Order { Kind = OrderKind.Hunt, TargetEntityId = animal.EntityId, Target = animal.Pos, Reason = $"slaughter the {Family(animal.Code)} for meat and hide" } });
        }

        // The herdsmen's standing work when nothing else is asked: by the herd, keeping watch.
        if (herdsmenAlive > 0)
            jobs.Add(new Job { Label = "Watch the herd", Priority = 1.2, Slots = Math.Max(1, herdsmenAlive / 2), PracticeKey = "herd", Where = penCentre,
                CanDo = k => state.Herdsmen.Contains(k.EntityId),
                Make = _ => new Order { Kind = OrderKind.Tend, Animal = AnimalTask.Watch, Target = penCentre, Reason = "watch over the beasts" } });
    }

    private double lastEggDays = -1;
}

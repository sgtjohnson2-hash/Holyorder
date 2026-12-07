using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Economy;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// The crafts: workshops, unattended processes (kiln, barrel, charcoal), using up perishable stock (cook the meat,
/// tan the hides), and climbing the gear ladder from flint to bronze to iron. All of it goes through the recipe
/// planner over the server's real recipes, so a modded server changes what the Order makes without code changes.
/// </summary>
public sealed partial class GrandMaster
{
    private readonly Dictionary<string, (double At, List<PlanStep>? Plan, string? Target)> ladderCache = new();
    private HashSet<string> stationsBuilt = new();

    private static string CraftVerb(string method) => method switch
    {
        "grid" => "craft",
        "knap" => "knap",
        "clayform" => "shape clay",
        "kiln" => "fire the kiln",
        "foundry" => "smelt and cast",
        "smith" => "smith",
        "bloomery" => "smelt iron",
        "roast" => "cook",
        "meal" => "cook a meal",
        "barrel" => "fill a barrel",
        "charcoal" => "burn charcoal",
        "quern" => "grind",
        "ship" => "build a ship",
        _ => method
    };

    private bool StationBusy(string station)
    {
        string fam = StationKind.Family(station);
        // Interchangeable copies: busy only if every built copy of the family has a running process.
        var copies = state.StationSpots.Keys.Where(k => StationKind.Family(k) == fam && (stationsBuilt.Contains(k) || recipes.StationItem(fam) == null)).ToList();
        if (copies.Count == 0) return false;
        return copies.All(c => state.Processes.Any(p => !p.Collected && p.Station == c));
    }

    /// <summary>Assign workshop spots, place station items that are ready, keep a firepit going.</summary>
    private void PlanWorkshops(WorldSnapshot snap, List<Job> jobs)
    {
        stationsBuilt = new HashSet<string>(snap.StationsBuilt);
        planner.StationsAvailable = new HashSet<string>(snap.StationsBuilt.Select(StationKind.Family)
            .Concat(state.StationSpots.Keys.Where(k => recipes.StationItem(StationKind.Family(k)) == null).Select(StationKind.Family)));
        if (state.Home is not BlockPos3 home || lastTerrain == null) return;
        if (state.StationSpots.Count == 0)
            state.StationSpots = CastlePlanner.Workshop(home, lastTerrain.GroundY, state.GateDirection, Math.Max(state.Knights.Count, 6));

        foreach (var (kind, spot) in state.StationSpots)
        {
            if (stationsBuilt.Contains(kind)) continue;
            string fam = StationKind.Family(kind);
            if (recipes.StationItem(fam) == null) continue; // a dug spot (kiln pit, charcoal pit): nothing to place
            // Second copies only once the first is standing and busy.
            if (kind != fam && (!stationsBuilt.Contains(fam) || !StationBusy(fam))) continue;
            var placement = new Placement(spot, Material.Station, 30) { StationKind = kind };
            if (materials.ItemForPlacement(placement) is not (string key, int qty)) continue;
            bool Has(string k, int q) => CountMatching(snap.ChestStock, k) >= q || CountMatching(snap.Stockpile, k) >= q;
            bool have = Has(key, qty);
            var missingExtra = materials.ExtrasForPlacement(placement).FirstOrDefault(e => !Has(e.MatchKey, e.Quantity));
            if (have && missingExtra.MatchKey != null)
            {
                var ep = planner.Plan(missingExtra.MatchKey, missingExtra.Quantity, snap.Stockpile);
                if (ep != null) AddPlanJobs(ep, 3.0, "Hearth", jobs);
                continue;
            }
            if (have)
            {
                jobs.Add(new Job { Label = $"Set up the {fam}", Priority = 3.6, PracticeKey = "build", Where = spot.Center,
                    Make = _ => new Order { Kind = OrderKind.Build, Placements = new() { placement }, Target = spot.Center, Reason = $"set up the {fam}" } });
            }
            else if (fam == StationKind.Firepit && state.CompletedStage >= 0)
            {
                // The hearth is the first workshop of any household: cooking, and later smelting.
                var plan = planner.Plan(key, qty, snap.Stockpile);
                if (plan != null) AddPlanJobs(plan, 3.0, "Hearth", jobs);
            }
        }
    }

    /// <summary>Fetch what finished in the kiln, barrel or charcoal pit.</summary>
    private void PlanCollect(WorldSnapshot snap, List<Job> jobs)
    {
        state.Processes.RemoveAll(p => p.Collected && snap.TotalDays - p.ReadyDays > 1);
        foreach (var p in state.Processes.Where(p => !p.Collected && p.ReadyDays <= snap.TotalDays))
        {
            var proc = p;
            jobs.Add(new Job { Label = $"Collect from the {StationKind.Family(p.Station)}", Priority = 3.4, PracticeKey = "collect", Where = p.Pos.Center,
                CanDo = k => k.FreeSlots >= 2,
                Make = _ => new Order { Kind = OrderKind.Collect, RecipeId = proc.Id, Target = proc.Pos.Center, Reason = "the work is done" } });
        }
    }

    /// <summary>Use perishable stock: cook raw food, tan hides. Brew with surplus. Keep charcoal for the smithy.</summary>
    private void PlanUseStock(WorldSnapshot snap, int population, double foodDays, List<Job> jobs)
    {
        if (state.Home == null) return;
        // Cooking: raw meat rots and is not edible raw; the firepit turns it into food.
        if (stationsBuilt.Contains(StationKind.Firepit) && !StationBusy(StationKind.Firepit))
        {
            foreach (var r in recipes.ByMethod("roast"))
            {
                var input = r.Inputs.FirstOrDefault(i => !i.IsTool);
                if (input == null || !equipment.RawFoodPatterns.Any(p => Glob.Match(p, input.MatchKey) || Glob.Match(input.MatchKey, p))) continue;
                int have = CountMatching(snap.Stockpile, input.MatchKey);
                if (have < input.Quantity) continue;
                var plan = planner.Plan(r.OutputKey, Math.Min(have / Math.Max(1, input.Quantity), r.MaxBatch) * r.OutputQuantity, snap.Stockpile);
                if (plan != null) AddPlanJobs(plan, foodDays < 2 ? 6 : 4, "Cook", jobs);
                break; // one dish at a time per hearth
            }
        }
        // Hides: tan them before they spoil; leather is needed for tack, armour and bags.
        if (equipment.HidePatterns.Any(p => Have(snap.Stockpile, new() { p }) > 0))
        {
            var plan = planner.Plan(equipment.LeatherItem, 1, snap.Stockpile);
            if (plan != null) AddPlanJobs(plan, 2.6, "Tannery", jobs);
        }
        // Brewing: only with a food surplus. Ale for the Sabbath table and for trade.
        if (foodDays > 8 && population >= 4)
        {
            foreach (var target in equipment.BrewTargets)
            {
                if (CountMatching(snap.Stockpile, target) >= 10) break;
                var plan = planner.Plan(target, 10, snap.Stockpile);
                if (plan == null) continue;
                AddPlanJobs(plan, 1.6, "Brewhouse", jobs);
                break;
            }
        }
    }

    /// <summary>
    /// The armoury climbs the ladder: for each slot find the worst-equipped fighter, and plan the best item above
    /// his rung that the Order can actually make (cheapest reachable recipe chain wins). Plans are cached a while
    /// because a full chain (ore to smelted, cast, smithed, assembled) is expensive to search every second.
    /// </summary>
    private void PlanArmoury(WorldSnapshot snap, List<KnightState> alive, double threat, List<Job> jobs)
    {
        var fighters = alive.Where(k => state.Knights.TryGetValue(k.EntityId, out var p) && p.IsFighter).ToList();
        if (fighters.Count == 0 || state.CompletedStage < 1) return;

        void Climb(GearSlot slot, double pri, bool everyone)
        {
            var ladder = equipment.Preferences[slot];
            var who = everyone ? alive : fighters;
            if (who.Count == 0) return;
            int Rank(KnightState k)
            {
                for (int i = 0; i < ladder.Count; i++)
                    if (k.Carried.Keys.Any(key => Glob.Match(ladder[i], key))) return i;
                return ladder.Count;
            }
            var worst = who.OrderByDescending(Rank).First();
            int worstRank = Rank(worst);
            if (worstRank == 0) return;

            // Something better already in the chest? Hand it out.
            for (int i = 0; i < worstRank; i++)
                if (CountMatching(snap.ChestStock, ladder[i]) > 0)
                {
                    long id = worst.EntityId;
                    jobs.Add(new Job { Label = $"Arm ({slot})", Priority = pri + 1, CanDo = k => k.EntityId == id,
                        Make = _ => new Order { Kind = OrderKind.Equip, Target = HomeV, Reason = $"better {slot} in the armoury" } });
                    return;
                }

            string cacheKey = slot + ":" + worstRank;
            if (!ladderCache.TryGetValue(cacheKey, out var cached) || snap.RealSeconds - cached.At > 15)
            {
                cached = (snap.RealSeconds, null, null);
                // Never search the generic wildcard rungs: those are only there to recognise what we have.
                for (int i = 0; i < worstRank && i < ladder.Count; i++)
                {
                    if (ladder[i].EndsWith("-*") && ladder[i].Count(c => c == '-') <= 1) break;
                    var plan = planner.Plan(ladder[i], 1, snap.Stockpile);
                    if (plan != null) { cached = (snap.RealSeconds, plan, ladder[i]); break; }
                }
                ladderCache[cacheKey] = cached;
            }
            if (cached.Plan != null) AddPlanJobs(cached.Plan, pri, $"Make {slot}", jobs);
        }

        Climb(GearSlot.Weapon, 3.2 + threat * 0.6, false);
        Climb(GearSlot.Body, 2.8 + threat * 0.5, false);
        Climb(GearSlot.Head, 2.6 + threat * 0.4, false);
        Climb(GearSlot.Legs, 2.4 + threat * 0.4, false);
        Climb(GearSlot.Shield, 2.3 + threat * 0.4, false);
        Climb(GearSlot.Pickaxe, 2.2, false);
        Climb(GearSlot.Axe, 2.0, false);
        Climb(GearSlot.Knife, 1.6, false);
        Climb(GearSlot.Hoe, 1.4, false);

        // Ammunition for every kind of ranged weapon in use (bows and, on a gun server, the guns).
        foreach (var (weapon, ammo) in equipment.AmmoFor.Concat(equipment.WaddingFor))
        {
            int users = alive.Count(k => k.Carried.Keys.Any(key => Glob.Match(weapon, key)));
            if (users == 0) continue;
            if (CountMatching(snap.Stockpile, ammo) >= users * 12) continue;
            var plan = planner.Plan(ammo, Math.Min(users * 12, 24), snap.Stockpile);
            if (plan != null) AddPlanJobs(plan, 3 + threat * 0.5, "Ammunition", jobs);
        }
    }
}

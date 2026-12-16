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
    /// <summary>
    /// Plans, failures included. A failed chain (leather, ale, a station item) burns the planner's whole search budget,
    /// and live 0.8.4 spent over a second a think re-running them all every think. A failure is kept 20 real seconds;
    /// a plan that worked is kept while the stock it was made against is unchanged (at most 20 s), else 5 s.
    /// </summary>
    private readonly Dictionary<string, (double At, long Stamp, long Know, List<PlanStep>? Plan)> planCache = new();
    /// <summary>Bumped when what the Order knows changes the planner's answers (a search failed).</summary>
    private long planEpoch;
    /// <summary>Stock changed from outside (the tester's kit): plans and material choices are worked out afresh.</summary>
    public void PlanChanged() { planEpoch++; itemFor.Clear(); staleUntil.Clear(); pursuedSince.Clear(); }
    private long KnowledgeStamp() => planEpoch * 1_000_003L + state.Resources.Count * 7919L + planner.StationsAvailable.Count * 104_729L
                                     + state.Resources.Count(r => r.Failures >= 3) * 15_485_863L;
    private const double FailedPlanSeconds = 20, StalePlanSeconds = 5;
    private WorldSnapshot? stampSnap;
    private const int ReplansPerThink = 3;
    private int replansLeft;
    private long knowStamp, knowEpoch;
    private readonly Dictionary<Dictionary<string, int>, long> stockStamps = new(ReferenceEqualityComparer.Instance);
    private static long StockStamp(IReadOnlyDictionary<string, int> stock)
    {
        long h = stock.Count;
        foreach (var kv in stock) h += (long)StringComparer.Ordinal.GetHashCode(kv.Key) * 31 + kv.Value * 1_000_003L;
        return h;
    }
    private long planTicks;
    /// <summary>Single plans over 20 ms: target#quantity -> (worst ms in the last 5 real minutes, when). For /holyorder load.</summary>
    public Dictionary<string, (double Ms, double At)> SlowPlans { get; } = new();
    /// <summary>Planning time allowed per think (30 ms).</summary>
    private static readonly long PlanBudgetTicks = System.Diagnostics.Stopwatch.Frequency * 30 / 1000;

    private List<PlanStep>? CachedPlan(WorldSnapshot snap, string target, int quantity, Dictionary<string, int>? stock = null)
    {
        stock ??= snap.Stockpile;
        string key = target + "#" + quantity + (ReferenceEquals(stock, snap.Stockpile) ? "" : "#own");
        // Stamps once per think and stock (0.8.7 live: hashing the stock and counting Resources on every call grew
        // PlanConstruction, PlanVillage and PlanHerd to 40-90 ms a think as the finds piled up).
        if (!ReferenceEquals(stampSnap, snap)) { stampSnap = snap; stockStamps.Clear(); knowStamp = KnowledgeStamp(); knowEpoch = planEpoch; replansLeft = ReplansPerThink; planTicks = 0; }
        else if (knowEpoch != planEpoch) { knowStamp = KnowledgeStamp(); knowEpoch = planEpoch; }
        if (!stockStamps.TryGetValue(stock, out long stamp)) stockStamps[stock] = stamp = StockStamp(stock);
        long know = knowStamp;
        bool had = planCache.TryGetValue(key, out var c);
        if (had && c.Know == know)
        {
            double age = snap.RealSeconds - c.At;
            if (age >= 0 && age < FailedPlanSeconds && (c.Plan == null || c.Stamp == stamp || age < StalePlanSeconds)) return c.Plan;
        }
        // Spread the re-planning: a few stale plans are redone each think, the rest keep their old answer a little
        // longer (0.8.8 live: PlanConstruction spiked to 94 ms when every camp material re-planned in the same think).
        if (had)
        {
            if (replansLeft <= 0) return c.Plan;
            replansLeft--;
        }
        // A time budget for planning per think (local 0.8.17, 212 souls: PlanEquipment up to 329 ms and
        // PlanConstruction up to 147 ms in single thinks). Past it, the rest wait for the next think.
        if (planTicks > PlanBudgetTicks) return had ? c.Plan : null;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        var plan = planner.Plan(target, quantity, stock);
        long took = System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        planTicks += took;
        double ms = took * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        if (ms > 20)
            SlowPlans[key] = SlowPlans.TryGetValue(key, out var sp) && snap.RealSeconds - sp.At < 300 && sp.Ms > ms ? sp : (ms, snap.RealSeconds);
        foreach (var gone in SlowPlans.Where(kv => snap.RealSeconds - kv.Value.At >= 300).Select(kv => kv.Key).ToList()) SlowPlans.Remove(gone);
        planCache[key] = (snap.RealSeconds, stamp, know, plan);
        if (planCache.Count > 512)
            foreach (var old in planCache.Where(kv => snap.RealSeconds - kv.Value.At >= FailedPlanSeconds).Select(kv => kv.Key).ToList())
                planCache.Remove(old);
        return plan;
    }
    private List<RecipeOption>? roastRecipes, mealRecipes;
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
    private int firepitMoves;

    private void PlanWorkshops(WorldSnapshot snap, List<Job> jobs)
    {
        stationsBuilt = new HashSet<string>(snap.StationsBuilt);
        firepitWhy = state.Home == null ? "no home yet" : "no firepit spot";
        lastSnapStock = snap.Stockpile;
        planner.StationsAvailable = new HashSet<string>(snap.StationsBuilt.Select(StationKind.Family)
            .Concat(state.StationSpots.Keys.Where(k => recipes.StationItem(StationKind.Family(k)) == null).Select(StationKind.Family)));
        if (state.Home is not BlockPos3 home || lastTerrain == null) return;
        // Home moved (re-sited, routed and refounded): the old workshop spots stay behind with the old camp
        // (bench08166: the firepit job sent serfs 157 back to the abandoned site for 25 minutes after the move).
        if (state.StationSpots.Count > 0 && state.StationSpots.Values.Any(sp => sp.Center.HorizontalDistanceTo(home.Center) > 28)) // spots lie within ~20
            state.StationSpots = new();
        if (state.StationSpots.Count == 0)
            state.StationSpots = CastlePlanner.Workshop(home, lastTerrain.GroundY, state.GateDirection, Math.Max(state.Knights.Count, 6));

        // The firepit's spot can't be reached or built on (a hole, a ledge, inside the dig): after 4 failed set-ups in a
        // quarter day it is moved round home, 4-6 out, to a spot nobody has failed to reach (bench08170: after the move the
        // set-up job stayed stuck all run; overnight "Build: no path" x24-33).
        string fpLabel = $"Set up the {StationKind.Firepit}";
        if (!stationsBuilt.Contains(StationKind.Firepit) && labelFailures.TryGetValue(fpLabel, out var fpf) && currentDayExact - fpf.Since < 0.25 && fpf.Count >= 4
            && state.StationSpots.TryGetValue(StationKind.Firepit, out var oldFp))
        {
            firepitMoves++;
            for (int i = 0; i < 8; i++)
            {
                double ang = (firepitMoves * 3 + i) * Math.PI / 4;
                double rad = 4 + (firepitMoves + i) % 3;
                int x = home.X + (int)Math.Round(Math.Cos(ang) * rad), z = home.Z + (int)Math.Round(Math.Sin(ang) * rad);
                var cand = new BlockPos3(x, lastTerrain.GroundY(x, z), z);
                if (Unreachable(cand.Center) || Math.Abs(cand.Y - home.Y) > 2 || cand.Center.HorizontalDistanceTo(oldFp.Center) < 2) continue;
                state.StationSpots[StationKind.Firepit] = cand;
                break;
            }
            labelFailures.Remove(fpLabel);
        }
        foreach (var (kind, spot) in state.StationSpots)
        {
            if (stationsBuilt.Contains(kind)) continue;
            string fam = StationKind.Family(kind);
            if (recipes.StationItem(fam) == null) continue; // a dug spot (kiln pit, charcoal pit): nothing to place
            // Second copies only once the first is standing and busy.
            if (kind != fam && (!stationsBuilt.Contains(fam) || !StationBusy(fam))) continue;
            var placement = new Placement(spot, Material.Station, 30) { StationKind = kind };
            if (ItemFor(placement) is not (string key, int qty)) continue;
            bool Has(string k, int q) => CountMatching(snap.ChestStock, k) >= q || CountMatching(snap.Stockpile, k) >= q;
            bool have = Has(key, qty);
            var missingExtra = materials.ExtrasForPlacement(placement).FirstOrDefault(e => !Has(e.MatchKey, e.Quantity));
            if (fam == StationKind.Firepit)
                firepitWhy = have ? (missingExtra.MatchKey != null ? $"{Short(key)} in hand, missing {Short(missingExtra.MatchKey)} x{missingExtra.Quantity}{(CachedPlan(snap, missingExtra.MatchKey, missingExtra.Quantity) == null ? " (no plan)" : "")}" : $"{Short(key)} in hand, set-up job posted")
                    : $"{Short(key)} {CountMatching(snap.Stockpile, key)}/{qty}{(CachedPlan(snap, key, qty) is { } fp ? "; plan: " + string.Join(", ", fp.Select(StepText)) : " (no plan to get it)")}";
            if (have && missingExtra.MatchKey != null)
            {
                var ep = CachedPlan(snap, missingExtra.MatchKey, missingExtra.Quantity);
                if (ep != null) AddPlanJobs(ep, fam == StationKind.Firepit ? 7.0 : 3.0, "Hearth", jobs);
                continue;
            }
            if (have)
            {
                jobs.Add(new Job { Label = $"Set up the {fam}", Priority = fam == StationKind.Firepit ? 7.2 : 3.6, PracticeKey = "build", Where = spot.Center,
                    Make = _ => new Order { Kind = OrderKind.Build, Placements = new() { placement }, Target = spot.Center, Reason = $"set up the {fam}" } });
            }
            else if (fam == StationKind.Oven && state.CompletedStage >= 0 && BreadMakings(snap) >= 8)
            {
                // A clay oven once there is grain to spare: bread feeds a quarter more than porridge from the same grain
                // (1.22.7: a perfect loaf 300 satiety from one flour, porridge 240 a grain), and keeps.
                var plan = CachedPlan(snap, key, qty);
                if (plan != null) AddPlanJobs(plan, 1.8, "An oven for bread", jobs);
            }
            else if (fam == StationKind.Firepit)
            {
                // The hearth is the first workshop of any household: cooking, and later smelting. A player lays one on
                // day one from a few sticks and firewood; it doesn't wait for the camp's stage (tester 0.8.154: a pot in
                // the stores and "no firepit built yet" for the whole run, as the camp never finished).
                var plan = CachedPlan(snap, key, qty);
                // Above the camp's own building work (2.6 lost to it all run in testkit08158: "no firepit built yet" x8).
                // testkit08161: at 3.3 it sat on the board all run under "Build Camp" 12.0, which the gangs take at 1.8x.
                // No fire at all is worse than a slow wall: one man, one log, one axe, first.
                if (plan != null) AddPlanJobs(plan, 7.0, "Hearth", jobs);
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
    /// <summary>Grain, flour and dough in store: what could become bread.</summary>
    private int BreadMakings(WorldSnapshot snap) => CountMatching(snap.Stockpile, "game:dough-*") + CountMatching(snap.Stockpile, "game:flour-*")
        + CountMatching(snap.Stockpile, "game:grain-*");

    /// <summary>Why the hearth is or isn't cooking a pot meal (for /holyorder kitchen).</summary>
    public string KitchenStatus { get; private set; } = "not thought yet";
    private string firepitWhy = "no home or no firepit spot";
    private string StepText(PlanStep st) => st switch
    {
        GatherStep g => $"gather {g.Kind} x{g.Quantity}",
        CraftStep c => $"{c.Recipe.Method} {Short(c.Recipe.Id)} x{c.Times} ({string.Join(" ", c.Recipe.Inputs.Select(i => $"{Short(i.MatchKey)} {(lastSnapStock == null ? 0 : CountMatching(lastSnapStock, i.MatchKey))}/{(i.IsTool ? 1 : i.Quantity * c.Times)}"))}{(c.Recipe.Station != null && StationBusy(c.Recipe.Station) ? ", station busy" : "")})",
        _ => st.GetType().Name
    };
    private Dictionary<string, int>? lastSnapStock;

    private void PlanUseStock(WorldSnapshot snap, int population, double foodDays, List<Job> jobs)
    {
        if (state.Home == null) return;
        // Salting: raw meat cooked keeps five days, salted in a barrel it keeps a year. Players salt what they can't eat
        // soon, and everything they lay in for the winter (wiki Barrel, Guide:Prepare for Winter). Only with salt in
        // hand: salt is ground halite, which is found, not planned for.
        string? curing = null;
        int salt = CountMatching(snap.Stockpile, equipment.SaltItem);
        if (salt >= equipment.SaltPerCut && (snap.Season is 2 or 3 || foodDays > 10))
            foreach (var (raw, cured) in equipment.CureTargets)
            {
                int have = CountMatching(snap.Stockpile, raw);
                if (have < 2) continue;
                var plan = CachedPlan(snap, cured, Math.Min(have, salt / equipment.SaltPerCut));
                if (plan == null) continue;
                AddPlanJobs(plan, 3.2, "Salt the meat", jobs);
                curing = raw;
                break;
            }
        // Salt for it: when meat waits on salt and halite is known (a Ranger saw a salt dome or a dry lake bed) or in hand,
        // the halite is fetched and ground (wiki Halite: a dome never runs out; a dry lake bed lies a few blocks down).
        if (curing == null && (snap.Season is 2 or 3 || foodDays > 10)
            && (CountMatching(snap.Stockpile, equipment.SaltSource) > 0 || state.Resources.Any(r => r.Kind == equipment.SaltKind && r.Failures < 3)))
        {
            int meat = equipment.CureTargets.Keys.Sum(raw => CountMatching(snap.Stockpile, raw));
            int want = Math.Max(16, meat * equipment.SaltPerCut) - salt;
            if (want > 0 && CachedPlan(snap, equipment.SaltItem, Math.Min(want, 32)) is { } saltPlan) AddPlanJobs(saltPlan, 2.4, "Salt for the barrel", jobs);
        }
        // Meals: with a fired pot at home the hearth cooks a pot of porridge or stew from what is in store (most
        // servings first), before any roasting: a meal feeds more from the same food, and grain feeds no one otherwise.
        // No pot yet: one is made (shaped and fired) while the roasting goes on.
        // Bread: with an oven standing and free, grain, flour or dough in store is baked, four loaves a firing (the dough
        // is kneaded with water in a bowl or bucket, the flour ground at the quern; the planner works the chain back).
        if (stationsBuilt.Contains(StationKind.Oven) && !StationBusy(StationKind.Oven) && BreadMakings(snap) >= 2)
        {
            int loaves = Math.Min(4, BreadMakings(snap));
            if (CachedPlan(snap, equipment.BreadItem, loaves) is { } breadPlan) AddPlanJobs(breadPlan, foodDays < 2 ? 6.0 : 4.4, "Bake bread", jobs);
        }
        bool cookedMeal = false;
        int potsHere = CountMatching(snap.Stockpile, equipment.PotItem);
        KitchenStatus = !stationsBuilt.Contains(StationKind.Firepit) ? $"no firepit built yet (pots {potsHere}; {firepitWhy})"
            : StationBusy(StationKind.Firepit) ? $"firepit busy (pots {potsHere})" : $"firepit free, pots {potsHere}";
        if (stationsBuilt.Contains(StationKind.Firepit) && !StationBusy(StationKind.Firepit))
        {
            mealRecipes ??= recipes.ByMethod("meal").ToList();
            RecipeOption? best = null;
            int bestServings = 0;
            foreach (var r in mealRecipes)
            {
                var food = r.Inputs.Where(i => !i.IsTool && !i.MatchKey.Contains("firewood")).ToList();
                if (food.Count == 0) continue;
                if (curing != null && food.Any(i => Glob.Match(i.MatchKey, curing) || Glob.Match(curing, i.MatchKey))) continue; // going to the barrel
                int servings = Math.Min(r.MaxBatch, food.Min(i => CountMatching(snap.Stockpile, i.MatchKey) / Math.Max(1, i.Quantity)));
                if (servings > bestServings) { best = r; bestServings = servings; }
            }
            KitchenStatus += $"; {mealRecipes.Count} meal recipes, best {(best == null ? "none in store" : $"{best.OutputKey} x{bestServings}")} (needs {(foodDays < 2 ? 1 : 2)})";
            if (best != null && bestServings >= (foodDays < 2 ? 1 : 2))
            {
                if (CountMatching(snap.Stockpile, equipment.PotItem) > 0)
                {
                    var plan = CachedPlan(snap, best.OutputKey, bestServings);
                    if (plan != null) { AddPlanJobs(plan, foodDays < 2 ? 6.2 : 4.2, "Cook a meal", jobs); cookedMeal = true; }
                }
                else if (CachedPlan(snap, equipment.PotItem, 1) is { } potPlan) AddPlanJobs(potPlan, foodDays < 2 ? 3.0 : 2.2, "A cooking pot", jobs);
            }
            // With a pot at home: crocks to serve it into and seal for the winter, and bowls for the table.
            if (CountMatching(snap.Stockpile, equipment.PotItem) + CountMatching(snap.Stockpile, "game:claypot-*-cooked") > 0)
            {
                int crocksWanted = equipment.CrocksWanted + (snap.Season is 2 or 3 ? equipment.WinterCrocks : 0);
                int crocks = CountMatching(snap.Stockpile, equipment.CrockItem);
                if (crocks < crocksWanted && CachedPlan(snap, equipment.CrockItem, Math.Min(4, crocksWanted - crocks)) is { } crockPlan)
                    AddPlanJobs(crockPlan, snap.Season is 2 ? 2.6 : 1.8, "Crocks for the larder", jobs);
                int bowls = CountMatching(snap.Stockpile, equipment.BowlItem);
                KitchenStatus += $"; crocks {crocks}/{crocksWanted}, bowls {bowls}/{equipment.BowlsWanted} (made only when short)";
                if (bowls < equipment.BowlsWanted && CachedPlan(snap, equipment.BowlItem, Math.Min(4, equipment.BowlsWanted - bowls)) is { } bowlPlan)
                    AddPlanJobs(bowlPlan, 1.4, "Bowls for the table", jobs);
            }
        }
        // Cooking: raw meat rots and is not edible raw; the firepit turns it into food.
        if (!cookedMeal && stationsBuilt.Contains(StationKind.Firepit) && !StationBusy(StationKind.Firepit))
        {
            roastRecipes ??= recipes.ByMethod("roast").Where(r =>
            {
                var i0 = r.Inputs.FirstOrDefault(i => !i.IsTool);
                return i0 != null && equipment.RawFoodPatterns.Any(p => Glob.Match(p, i0.MatchKey) || Glob.Match(i0.MatchKey, p));
            }).ToList();
            foreach (var r in roastRecipes)
            {
                var input = r.Inputs.First(i => !i.IsTool);
                if (curing != null && (Glob.Match(input.MatchKey, curing) || Glob.Match(curing, input.MatchKey))) continue; // going to the barrel
                int have = CountMatching(snap.Stockpile, input.MatchKey);
                if (have < input.Quantity) continue;
                var plan = CachedPlan(snap, r.OutputKey, Math.Min(have / Math.Max(1, input.Quantity), r.MaxBatch) * r.OutputQuantity);
                // What the roast is and how it would be done (bench08176: "6.2 Cook: cook bushmeat-charred" on the board 18
                // times and nothing cooked; with Expanded Foods the firepit chars raw meat, and the plan wasn't visible).
                KitchenStatus += $"; roast {Short(input.MatchKey)} {have} -> {Short(r.OutputKey)}: {(plan == null ? "no plan" : string.Join(", ", plan.Select(StepText)))}"
                    + $"; firestarter {CountMatching(snap.Stockpile, "game:firestarter")} (chest {CountMatching(snap.ChestStock, "game:firestarter")})";
                if (plan != null) AddPlanJobs(plan, foodDays < 2 ? 6 : 4, "Cook", jobs);
                break; // one dish at a time per hearth
            }
        }
        // Hides: tan them before they spoil; leather is needed for tack, armour and bags.
        if (equipment.HidePatterns.Any(p => Have(snap.Stockpile, new() { p }) > 0))
        {
            var plan = CachedPlan(snap, equipment.LeatherItem, 1);
            if (plan != null) AddPlanJobs(plan, 2.6, "Tannery", jobs);
        }
        // Brewing: only with a food surplus. Ale for the Sabbath table and for trade.
        if (foodDays > 8 && population >= 4)
        {
            foreach (var target in equipment.BrewTargets)
            {
                if (CountMatching(snap.Stockpile, target) >= 10) break;
                var plan = CachedPlan(snap, target, 10);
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
        if (fighters.Count == 0) return;
        // Before the ringwork: only a fighting man with no real weapon (his spear broke: bench08134, four copper spears in
        // 30 min, Osric died empty-handed) gets one, from the chest if there is one, else the cheapest that can be made.
        // At every stage, not only before the ringwork (bench08176: twelve weapons broke, four men died to one wolf with
        // weapon=none and a shield on the arm; the ladder below handed out one weapon at a time at priority ~3).
        var bareMen = fighters.Where(k => !k.RealWeapon && !(state.Knights.TryGetValue(k.EntityId, out var bp) && (bp.Ranger || bp.Female))).ToList();
        if (bareMen.Count > 0 || state.CompletedStage < 1)
        {
            var bare = bareMen;
            if (bare.Count == 0) return;
            var wl = equipment.Preferences[GearSlot.Weapon];
            int inChest = wl.Where(p => !(p.EndsWith("-*") && p.Count(c => c == '-') <= 1)).Sum(p => CountMatching(snap.ChestStock, p));
            if (inChest > 0)
            {
                // As many as the chest holds, each his own job, above camp work: an unarmed soldier is a dead one.
                foreach (var bk in bare.Take(inChest))
                {
                    long id = bk.EntityId;
                    jobs.Add(new Job { Label = $"Arm (Weapon) {id}", Priority = 18.6 + threat, CanDo = k => k.EntityId == id,
                        Make = _ => new Order { Kind = OrderKind.Equip, Target = HomeV, Reason = "a weapon from the armoury: his broke" } });
                }
                if (bare.Count <= inChest) { if (state.CompletedStage >= 1) goto climb; return; }
            }
            const string key = "early-weapon";
            if (!ladderCache.TryGetValue(key, out var ew) || snap.RealSeconds - ew.At > 30)
            {
                ew = (snap.RealSeconds, null, null);
                // From the cheapest named rung up: whatever can be made soonest.
                foreach (var rung in wl.AsEnumerable().Reverse().Where(r => !(r.EndsWith("-*") && r.Count(c => c == '-') <= 1)))
                {
                    var plan = CachedPlan(snap, rung, Math.Min(bare.Count, 3));
                    if (plan != null) { ew = (snap.RealSeconds, plan, rung); break; }
                }
                ladderCache[key] = ew;
            }
            // Above the camp's own work (Build Camp 12-18): men whose spears broke were left bare for the whole run.
            if (ew.Plan != null) AddPlanJobs(ew.Plan, 12.5 + threat, "Make Weapon (a broken one)", jobs);
            if (state.CompletedStage < 1) return;
        }
        climb:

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
                    var plan = CachedPlan(snap, ladder[i], 1);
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
            var plan = CachedPlan(snap, ammo, Math.Min(users * 12, 24));
            if (plan != null) AddPlanJobs(plan, 3 + threat * 0.5, "Ammunition", jobs);
        }
    }
}

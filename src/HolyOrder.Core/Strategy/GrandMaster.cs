using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Economy;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Learning;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Strategy;

public sealed class ThinkResult
{
    /// <summary>New orders, only for knights whose order should change this tick.</summary>
    public Dictionary<long, Order> Orders { get; } = new();
    /// <summary>The Order would like a new brother (the mod decides if the cost can be paid).</summary>
    public bool WantsRecruit { get; set; }
    /// <summary>Lines the knights say out loud (warnings to outsiders, battle cries). knightId -> text.</summary>
    public List<(long KnightId, string Text)> Speech { get; } = new();
    /// <summary>Ask the mod to survey candidate castle sites around this point.</summary>
    public V3? RequestSiteSurveyAround { get; set; }
    public string Focus { get; set; } = "";
}

/// <summary>
/// The strategic brain. Each think tick it scores the Order's needs (eat, arm, build, defend, expand, crusade),
/// turns the winners into concrete jobs, and hands jobs to the brothers best suited and closest to them.
/// Nothing here is scripted as a fixed build order: the sequence emerges from needs, stock, threats and doctrine.
/// </summary>
public sealed class GrandMaster
{
    private readonly FactionState state;
    private readonly Relations relations;
    private readonly EquipmentPolicy equipment;
    private readonly IRecipeBook recipes;
    private readonly RecipePlanner planner;
    private readonly IMaterialCatalog materials;
    private readonly Rng rng;
    private readonly BattleCommander marshal;
    private readonly Dictionary<long, Order> current = new();
    private readonly Dictionary<long, double> warnedAt = new();

    public FactionState State => state;
    public BattleCommander Marshal => marshal;
    public IReadOnlyDictionary<long, Order> CurrentOrders => current;

    public GrandMaster(FactionState state, Relations relations, EquipmentPolicy equipment, IRecipeBook recipes,
        IEnumerable<string> supportedCraftMethods, IMaterialCatalog materials, Rng rng)
    {
        this.state = state;
        this.relations = relations;
        this.equipment = equipment;
        this.recipes = recipes;
        this.materials = materials;
        this.rng = rng;
        planner = new RecipePlanner(recipes, supportedCraftMethods);
        marshal = new BattleCommander(rng);
    }

    private Doctrine D => state.Doctrine;
    private V3? HomeV => state.Home?.Center;

    public void RegisterKnight(long entityId, double nowDays)
    {
        if (state.Knights.ContainsKey(entityId)) return;
        var p = KnightProfile.Create(entityId, rng, nowDays);
        state.Knights[entityId] = p;
        state.TotalRecruited++;
        state.GrandMasterId ??= entityId;
    }

    public ThinkResult Think(WorldSnapshot snap, ITerrain terrain)
    {
        var result = new ThinkResult();
        var alive = snap.Knights.Where(k => k.Alive && state.Knights.ContainsKey(k.EntityId)).ToList();

        Remember(snap);
        HandleDeaths(snap);
        if (alive.Count == 0) return result;

        foreach (var s in snap.Sightings)
            s.Stance = relations.Classify(s.Code, s.PlayerName, state.Knights.ContainsKey(s.EntityId));

        // 1. War comes first.
        V3? gate = state.Home is BlockPos3 h ? h.Center + state.GateDirection.HorizontalNormalized() * 9 : null;
        bool haveKeep = state.CompletedStage >= 3;
        var combat = marshal.Tick(snap, state.Knights, D, HomeV, haveKeep, gate, OnBattleFinished);
        foreach (var kv in combat) Assign(result, kv.Key, kv.Value, force: true);

        WarnOutsiders(snap, alive, result);

        var free = alive.Where(k => !combat.ContainsKey(k.EntityId)).ToList();
        if (marshal.Current == null)
            foreach (var k in alive.Where(k => current.TryGetValue(k.EntityId, out var o) && o.Kind == OrderKind.Fight))
                current.Remove(k.EntityId); // battle over, back to work

        // 2. Personal needs: eat, deposit full packs.
        double food = snap.Stockpile.TryGetValue(EquipmentPolicy.FoodKey, out int f) ? f : 0;
        foreach (var k in free.ToList())
        {
            if (k.Satiety < 0.3 && food > 0)
            {
                Assign(result, k.EntityId, new Order { Kind = OrderKind.Eat, Reason = "hungry", Target = HomeV });
                free.Remove(k);
            }
            else if (k.FreeSlots == 0 && snap.HomeChestExists && !IsBusyWith(k, OrderKind.Deposit))
            {
                Assign(result, k.EntityId, new Order { Kind = OrderKind.Deposit, Reason = "pack full", Target = HomeV });
                free.Remove(k);
            }
        }

        // 3. Founding: no home yet -> survey and pick a site.
        if (state.Home == null)
        {
            if (snap.SiteCandidates.Count == 0)
            {
                result.RequestSiteSurveyAround = BattleCommander.Centroid(alive.Select(k => k.Pos));
            }
            else
            {
                var site = CastlePlanner.ChooseSite(snap.SiteCandidates, D)!;
                Found(site, terrain, alive.Count, snap.TotalDays);
            }
        }

        // 4. Night: most rest at home, the watchful keep watch. (A human Order sleeps; so do they.)
        bool night = snap.HourOfDay < 5 || snap.HourOfDay > 21;
        if (night && marshal.Current == null && state.Home != null)
        {
            var watchers = free.OrderByDescending(k => Traits(k).Discipline + Traits(k).Piety).Take(Math.Max(1, free.Count / 4)).ToList();
            foreach (var k in free)
            {
                if (watchers.Contains(k)) Assign(result, k.EntityId, PatrolOrder("night watch"));
                else if (!IsBusyWith(k, OrderKind.Rest)) Assign(result, k.EntityId, new Order { Kind = OrderKind.Rest, Target = HomeV, Reason = "night" });
            }
            result.Focus = "Night watch";
            return result;
        }

        // 5. Build the job list from needs, then hand out jobs to whoever is free.
        var jobs = new List<Job>();
        PlanFood(snap, alive.Count, food, jobs);
        PlanEquipment(snap, alive, jobs);
        PlanConstruction(snap, jobs);
        PlanMilitary(snap, alive, jobs);
        PlanScouting(snap, jobs);

        var needOrders = free.Where(k => !current.ContainsKey(k.EntityId) || k.JobFinishedOrFailed || current[k.EntityId].Kind is OrderKind.Idle or OrderKind.Rest).ToList();
        foreach (var k in free.Where(k => k.JobFinishedOrFailed && k.LastJobFailure != null)) LearnFromJobFailure(k);

        AssignJobs(result, needOrders, jobs);
        result.Focus = jobs.Count > 0 ? jobs.OrderByDescending(j => j.Priority).First().Label : "Idle";

        // 6. Growth.
        result.WantsRecruit = snap.BedsAvailable > alive.Count
                              && food > equipment.SatietyPerKnightPerDay * (alive.Count + 1) * 3
                              && snap.TotalDays - state.LastRecruitDays > 2;
        return result;
    }

    // ---------------------------------------------------------------- needs -> jobs

    private sealed class Job
    {
        public string Label = "";
        public double Priority;
        public int Slots = 1;
        public Func<KnightState, Order> Make = null!;
        public Func<Traits, double> Affinity = _ => 1;
        public string PracticeKey = "";
        public V3? Where;
        public Func<KnightState, bool>? CanDo;
    }

    private void PlanFood(WorldSnapshot snap, int n, double food, List<Job> jobs)
    {
        double days = food / Math.Max(1, equipment.SatietyPerKnightPerDay * n);
        if (days > 6) return;
        double pri = days < 1 ? 9 : days < 3 ? 6 : 3;

        var prey = snap.Sightings.Where(s => s.Stance == Stance.Prey).OrderBy(s => HomeV is V3 h ? s.Pos.HorizontalDistanceTo(h) : 0).FirstOrDefault();
        if (prey != null)
            jobs.Add(new Job { Label = "Hunt", Priority = pri, Slots = 2, Where = prey.Pos, PracticeKey = "hunt",
                Affinity = t => 0.6 + t.Courage * 0.6,
                CanDo = k => k.Weapon.Class != WeaponClass.None,
                Make = _ => new Order { Kind = OrderKind.Hunt, TargetEntityId = prey.EntityId, Target = prey.Pos, Reason = "we need meat" } });

        jobs.Add(new Job { Label = "Forage", Priority = pri - 0.5, Slots = Math.Max(1, n / 3), PracticeKey = "gather:food",
            Affinity = t => 0.6 + t.Diligence * 0.6,
            Make = _ => new Order { Kind = OrderKind.Gather, ResourceKind = "food", Quantity = 8, Target = NearestKnown("food"), Reason = "the larder is thin" } });
    }

    private void PlanEquipment(WorldSnapshot snap, List<KnightState> alive, List<Job> jobs)
    {
        int unarmed = alive.Count(k => k.Weapon.Class == WeaponClass.None);
        int noAxe = alive.Count(k => !k.HasAxe);
        int noKnife = alive.Count(k => !k.HasKnife);
        int noShovel = alive.Count(k => !k.HasShovel);
        int noBow = alive.Count(k => !(k.Weapon.IsRanged || (k.Sidearm?.IsRanged ?? false)));
        double threat = Math.Min(3, state.Intel.Values.Sum(i => i.MaxSeenTogether * 0.2 + i.RaidsOnUs * 0.5));

        void Want(GearSlot slot, int missing, double basePriority)
        {
            if (missing <= 0 || !equipment.BootstrapTargets.TryGetValue(slot, out var target)) return;
            // If someone could equip from the chest, tell them to go and fetch it.
            if (Have(snap, equipment.Preferences[slot]) > 0)
            {
                jobs.Add(new Job { Label = $"Arm ({slot})", Priority = basePriority + 1, Slots = missing,
                    Make = _ => new Order { Kind = OrderKind.Equip, Target = HomeV, Reason = $"take {slot} from the armoury" } });
                return;
            }
            var plan = planner.Plan(target, Math.Min(missing, 3), snap.Stockpile);
            if (plan == null) return; // no known way with our current crafts; the Order will not cheat
            AddPlanJobs(plan, basePriority, $"Make {slot}", jobs);
        }

        Want(GearSlot.Knife, noKnife, 5.5);          // a knife unlocks food (cattails, butchering) and fiber
        Want(GearSlot.Axe, noAxe, 5);               // an axe unlocks logs, which unlock the palisade
        Want(GearSlot.Weapon, unarmed, 4.5 + threat);
        Want(GearSlot.Shovel, Math.Min(1, noShovel), 3);
        if (alive.Count >= 3) Want(GearSlot.Bow, Math.Max(0, alive.Count / 3 - (alive.Count - noBow)), 3 + threat * 0.5);
        int arrows = Have(snap, equipment.Preferences[GearSlot.Ammo]);
        if (alive.Count - noBow > 0 && arrows < 10 * (alive.Count - noBow)) Want(GearSlot.Ammo, 4, 3 + threat * 0.5);
    }

    private void PlanConstruction(WorldSnapshot snap, List<Job> jobs)
    {
        if (state.Home == null || state.Layout.Count == 0) return;
        int next = state.CompletedStage + 1;
        if (next >= state.Layout.Count) { PlanRepairs(snap, jobs); return; }

        var stage = state.Layout[next];
        var todo = stage.Placements.Where(p => !state.Placed.Contains(FactionState.Key(p.Pos))).ToList();
        if (todo.Count == 0)
        {
            state.CompletedStage = next;
            D.Note($"The {stage.Name} is complete.");
            return;
        }

        // How much do we want this stage right now? Walls matter more when enemies are about.
        double threat = state.Intel.Values.Count(i => snap.TotalDays - i.LastSeenDays < 3);
        double pri = next switch { 0 => 6, 1 => 4 + threat, 2 => 3.5, 3 => 3 + threat * 0.7, 4 => 2.5 + threat, _ => 2 } * D.FortifyUrgency;

        // Materials: which are missing for the remaining blocks?
        var need = new Dictionary<string, int>();
        foreach (var p in todo)
            if (materials.ItemFor(p.Material) is (string key, int q)) need[key] = (need.TryGetValue(key, out int v) ? v : 0) + q;

        var buildable = new List<Placement>();
        var virtualStock = new Dictionary<string, int>(snap.Stockpile);
        foreach (var p in todo.OrderBy(p => p.Pos.Y))
        {
            if (materials.ItemFor(p.Material) is not (string key, int q)) continue;
            if (TakeVirtual(virtualStock, key, q)) buildable.Add(p);
        }

        if (buildable.Count > 0)
        {
            int crews = Math.Clamp(buildable.Count / 12 + 1, 1, 4);
            var chunks = buildable.Chunk(Math.Max(1, buildable.Count / crews)).ToList();
            foreach (var chunk in chunks)
            {
                var list = chunk.ToList();
                jobs.Add(new Job { Label = $"Build {stage.Name}", Priority = pri, PracticeKey = "build", Where = list[0].Pos.Center,
                    Affinity = t => 0.5 + t.Diligence * 0.5 + t.Piety * 0.2,
                    Make = _ => new Order { Kind = OrderKind.Build, Placements = list, Target = list[0].Pos.Center, Reason = $"raise the {stage.Name}" } });
            }
        }

        foreach (var (key, qty) in need)
        {
            int have = CountMatching(snap.Stockpile, key);
            int missing = qty - have;
            if (missing <= 0) continue;
            var plan = planner.Plan(key, Math.Min(missing, 32), snap.Stockpile);
            if (plan != null) AddPlanJobs(plan, pri - 0.3, $"Materials for {stage.Name}", jobs);
        }
    }

    private void PlanRepairs(WorldSnapshot snap, List<Job> jobs)
    {
        // Once everything is built, broken blocks show up as missing (the mod removes them from Placed).
        // Nothing to do here beyond what PlanConstruction does for the last stage; kept for clarity.
    }

    private void PlanMilitary(WorldSnapshot snap, List<KnightState> alive, List<Job> jobs)
    {
        // Patrol when enemies were seen lately.
        bool recentThreat = state.Intel.Values.Any(i => snap.TotalDays - i.LastSeenDays < 2);
        if (state.Home != null && (recentThreat || alive.Count >= 4))
            jobs.Add(new Job { Label = "Patrol", Priority = recentThreat ? 4 : 1.5, Slots = recentThreat ? 2 : 1, PracticeKey = "patrol",
                Affinity = t => 0.4 + t.Discipline * 0.6 + t.Zeal * 0.3,
                Make = _ => PatrolOrder("walk the walls") });

        // Crusade: take the fight to a known enemy home when we're strong and our own home is safe.
        if (state.CompletedStage < 3 || alive.Count < 5 || snap.TotalDays - state.LastCrusadeDays < 4) return;
        var target = state.Intel.Values
            .Where(i => i.Sightings >= 3 && snap.TotalDays - i.LastSeenDays < 10)
            .OrderByDescending(i => i.RaidsOnUs * 2 + i.MaxSeenTogether)
            .FirstOrDefault();
        if (target == null) return;
        int armed = alive.Count(k => k.Weapon.Class != WeaponClass.None && k.HealthFraction > 0.8);
        double ourStrength = alive.Where(k => k.Weapon.Class != WeaponClass.None).Sum(BattleCommander.KnightStrength);
        double estEnemy = target.MaxSeenTogether * 15 * 2 * D.ThreatOf(target.Group); // 15hp * ~2dps per head, scaled by what we learned
        double ratio = Math.Sqrt(ourStrength / Math.Max(1, estEnemy));
        if (armed < 4 || ratio < D.EngageRatio * 1.2) return;

        state.LastCrusadeDays = snap.TotalDays;
        D.Note($"The Grand Master proclaims a crusade against the {target.Group}. Odds by our reckoning: {ratio:0.00}.");
        var host = alive.Where(k => k.Weapon.Class != WeaponClass.None && k.HealthFraction > 0.8).OrderByDescending(k => k.ArmorCoverage).Skip(1).ToList();
        foreach (var k in host)
            jobs.Add(new Job { Label = $"Crusade vs {target.Group}", Priority = 8, Slots = 1,
                CanDo = kk => kk.EntityId == k.EntityId,
                Make = _ => new Order { Kind = OrderKind.MoveTo, Target = target.LastSeen, Reason = $"crusade against the {target.Group}", Priority = 8 } });
    }

    private void PlanScouting(WorldSnapshot snap, List<Job> jobs)
    {
        // Explore when we don't know where to get what we need, or rarely out of curiosity.
        bool lacking = !state.Resources.Any(r => r.Kind == "wood") || !state.Resources.Any(r => r.Kind == "stone");
        double pri = lacking ? 3 : 1;
        jobs.Add(new Job { Label = "Scout", Priority = pri, Slots = 1, PracticeKey = "scout",
            Affinity = t => 0.3 + t.Curiosity,
            Make = k =>
            {
                double ang = rng.NextDouble() * Math.PI * 2;
                V3 origin = HomeV ?? k.Pos;
                V3 dest = origin + new V3(Math.Cos(ang), 0, Math.Sin(ang)) * (40 + rng.Next(60));
                for (int tries = 0; tries < 5 && D.Danger.At(dest, snap.TotalDays) > 1.5; tries++)
                {
                    ang = rng.NextDouble() * Math.PI * 2;
                    dest = origin + new V3(Math.Cos(ang), 0, Math.Sin(ang)) * (40 + rng.Next(60));
                }
                return new Order { Kind = OrderKind.Scout, Target = dest, Reason = "survey the land" };
            } });
    }

    private void AddPlanJobs(List<PlanStep> plan, double pri, string label, List<Job> jobs)
    {
        // Crafting can only happen when its inputs exist, so only the first craft whose inputs are all gathered is offered.
        foreach (var step in plan)
        {
            switch (step)
            {
                case GatherStep g:
                    string kind = g.Kind;
                    jobs.Add(new Job { Label = $"{label}: gather {kind}", Priority = pri, Slots = Math.Clamp(g.Quantity / 8, 1, 3),
                        PracticeKey = "gather:" + kind, Where = NearestKnown(kind),
                        Affinity = t => 0.5 + t.Diligence * 0.7,
                        CanDo = k => ToolOk(kind, k),
                        Make = _ => new Order { Kind = OrderKind.Gather, ResourceKind = kind, Quantity = Math.Min(g.Quantity, 16), Target = NearestKnown(kind), Reason = label } });
                    break;
                case CraftStep c when !plan.OfType<GatherStep>().Any() && c == plan.OfType<CraftStep>().First():
                    jobs.Add(new Job { Label = $"{label}: craft", Priority = pri + 0.2, Slots = 1, PracticeKey = "craft:" + c.Recipe.Method,
                        Affinity = t => 0.5 + t.Diligence * 0.5,
                        Make = _ => new Order { Kind = OrderKind.Craft, RecipeId = c.Recipe.Id, Quantity = c.Times, Target = HomeV, Reason = label } });
                    break;
            }
        }
    }

    // ---------------------------------------------------------------- assignment

    private void AssignJobs(ThinkResult result, List<KnightState> idle, List<Job> jobs)
    {
        // Merge duplicate jobs (same label) by priority, then greedy: highest (priority * fit) pair first.
        var open = jobs.GroupBy(j => j.Label).Select(g => g.OrderByDescending(j => j.Priority).First()).ToList();
        // Some job kinds legitimately appear multiple times (build chunks): keep those.
        open.AddRange(jobs.Where(j => j.Label.StartsWith("Build") || j.Label.StartsWith("Crusade")).Except(open));
        var slots = open.ToDictionary(j => j, j => j.Slots);
        var remaining = new List<KnightState>(idle);

        while (remaining.Count > 0 && slots.Values.Any(v => v > 0))
        {
            double best = double.NegativeInfinity; KnightState? bk = null; Job? bj = null;
            foreach (var k in remaining)
            {
                var traits = Traits(k);
                var prof = state.Knights[k.EntityId];
                foreach (var j in open)
                {
                    if (slots[j] <= 0 || (j.CanDo != null && !j.CanDo(k))) continue;
                    double practice = 1 + Math.Min(0.3, prof.PracticeIn(j.PracticeKey) * 0.01);
                    double dist = j.Where is V3 w ? k.Pos.HorizontalDistanceTo(w) : 0;
                    double noise = 0.9 + rng.NextDouble() * 0.2; // brothers are not identical machines
                    double score = j.Priority * j.Affinity(traits) * practice * noise - dist / 80.0;
                    if (score > best) { best = score; bk = k; bj = j; }
                }
            }
            if (bk == null || bj == null) break;
            Assign(result, bk.EntityId, bj.Make(bk));
            slots[bj]--;
            remaining.Remove(bk);
        }

        foreach (var k in remaining)
            if (!current.ContainsKey(k.EntityId) || k.JobFinishedOrFailed)
                Assign(result, k.EntityId, state.Home != null ? PatrolOrder("nothing better to do") : new Order { Kind = OrderKind.Idle, Reason = "awaiting orders" });
    }

    private void Assign(ThinkResult r, long id, Order o, bool force = false)
    {
        if (!force && current.TryGetValue(id, out var cur) && SameIntent(cur, o)) return;
        current[id] = o;
        r.Orders[id] = o;
    }

    private static bool SameIntent(Order a, Order b) =>
        a.Kind == b.Kind && a.ResourceKind == b.ResourceKind && a.RecipeId == b.RecipeId && a.TargetEntityId == b.TargetEntityId && a.Kind != OrderKind.Fight;

    private bool IsBusyWith(KnightState k, OrderKind kind) => current.TryGetValue(k.EntityId, out var o) && o.Kind == kind && !k.JobFinishedOrFailed;

    public void ReportJobDone(long knightId, Order o)
    {
        if (!state.Knights.TryGetValue(knightId, out var p)) return;
        string key = o.Kind switch
        {
            OrderKind.Gather => "gather:" + o.ResourceKind,
            OrderKind.Build => "build",
            OrderKind.Hunt => "hunt",
            OrderKind.Scout => "scout",
            OrderKind.Craft => "craft",
            OrderKind.Patrol => "patrol",
            _ => o.Kind.ToString().ToLowerInvariant()
        };
        p.AddPractice(key);
        current.Remove(knightId);
    }

    public void ReportPlaced(BlockPos3 pos) => state.Placed.Add(FactionState.Key(pos));
    public void ReportDestroyed(BlockPos3 pos)
    {
        if (!state.Placed.Remove(FactionState.Key(pos))) return;
        int stage = state.Layout.FindIndex(s => s.Placements.Any(p => p.Pos.Equals(pos)));
        if (stage >= 0 && stage <= state.CompletedStage) state.CompletedStage = stage - 1; // rebuild from there
    }

    // ---------------------------------------------------------------- memory & learning

    private void Remember(WorldSnapshot snap)
    {
        foreach (var r in snap.NewResources)
        {
            var existing = state.Resources.FirstOrDefault(m => m.Kind == r.Kind && m.Pos.Equals(r.Pos));
            if (existing != null) existing.SeenDays = r.SeenAtDays;
            else state.Resources.Add(new ResourceMemory { Kind = r.Kind, Pos = r.Pos, SeenDays = r.SeenAtDays });
        }
        if (state.Resources.Count > 400)
            state.Resources = state.Resources.OrderByDescending(m => m.SeenDays - m.Failures * 5).Take(300).ToList();

        foreach (var group in snap.Sightings.Where(s => s.Stance is Stance.Unclean).GroupBy(s => s.GroupKey))
        {
            if (!state.Intel.TryGetValue(group.Key, out var intel)) state.Intel[group.Key] = intel = new EnemyIntel { Group = group.Key };
            intel.LastSeen = BattleCommander.Centroid(group.Select(s => s.Pos));
            intel.LastSeenDays = snap.TotalDays;
            intel.Sightings++;
            intel.MaxSeenTogether = Math.Max(intel.MaxSeenTogether, group.Count());
        }
        if (snap.TotalDays % 1 < 0.01) D.Danger.Prune(snap.TotalDays);
    }

    private void HandleDeaths(WorldSnapshot snap)
    {
        foreach (var d in snap.Deaths)
        {
            if (!state.Knights.TryGetValue(d.KnightId, out var p)) continue;
            state.TotalFallen++;
            D.LearnFromDeath(d.Pos, d.Cause, snap.TotalDays);
            D.Note($"{p.Name} has fallen ({d.Cause}{(d.KillerGroup != null ? ", by the " + d.KillerGroup : "")}). Requiescat.");
            if (d.KillerGroup != null && state.Intel.TryGetValue(d.KillerGroup, out var intel) && HomeV is V3 h && h.HorizontalDistanceTo(d.Pos) < 30)
            {
                intel.RaidsOnUs++;
                D.LearnFromRaidOnHome(d.KillerGroup, 1);
            }
            state.Knights.Remove(d.KnightId);
            current.Remove(d.KnightId);
            if (state.GrandMasterId == d.KnightId)
            {
                var successor = state.Knights.Values.OrderByDescending(k => k.BattlesSurvived * 3 + k.Kills + k.Traits.Piety).FirstOrDefault();
                state.GrandMasterId = successor?.EntityId;
                if (successor != null) D.Note($"{successor.Name} takes up the Grand Master's seal.");
            }
        }
        foreach (var k in snap.Kills)
            if (state.Knights.TryGetValue(k.KnightId, out var p)) p.Kills++;
    }

    private void OnBattleFinished(BattleOutcome o)
    {
        foreach (var id in o.Participants)
            if (state.Knights.TryGetValue(id, out var p)) { p.BattlesSurvived++; p.UpdateRank(id == state.GrandMasterId); }
        if (state.Intel.TryGetValue(o.EnemyGroup, out var intel))
        {
            if (o.Won) intel.TimesWeBeatThem++; else intel.TimesTheyBeatUs++;
            if (o.NearHome && !o.WeInitiated) intel.RaidsOnUs++;
        }
    }

    private void LearnFromJobFailure(KnightState k)
    {
        if (!current.TryGetValue(k.EntityId, out var o)) return;
        if (o.Kind == OrderKind.Gather && o.Target is V3 t)
        {
            var mem = state.Resources.Where(r => r.Kind == o.ResourceKind).OrderBy(r => r.Pos.Center.HorizontalDistanceTo(t)).FirstOrDefault();
            if (mem != null && ++mem.Failures >= 3) state.Resources.Remove(mem); // depleted or unreachable
        }
        current.Remove(k.EntityId);
    }

    private void WarnOutsiders(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        if (HomeV is not V3 home) return;
        foreach (var s in snap.Sightings.Where(s => s.Stance == Stance.Suspect && s.IsPlayer && s.Pos.HorizontalDistanceTo(home) < 40))
        {
            if (warnedAt.TryGetValue(s.EntityId, out var t) && snap.RealSeconds - t < 60) continue;
            warnedAt[s.EntityId] = snap.RealSeconds;
            var speaker = alive.OrderBy(k => k.Pos.HorizontalDistanceTo(s.Pos)).First();
            string line = s.Pos.HorizontalDistanceTo(home) < 16
                ? $"{s.PlayerName}! You stand on consecrated ground. Leave, or be cut down."
                : $"Turn back, {s.PlayerName}. These lands belong to the {state.Name}.";
            result.Speech.Add((speaker.EntityId, line));
        }
    }

    // ---------------------------------------------------------------- helpers

    private void Found(SiteSurvey site, ITerrain terrain, int population, double nowDays)
    {
        state.Home = site.Center;
        // Gate faces away from where we have died most, else towards water/default south.
        V3 gate = new(0, 0, 1);
        double worst = 0;
        foreach (var dir in new[] { new V3(1, 0, 0), new V3(-1, 0, 0), new V3(0, 0, 1), new V3(0, 0, -1) })
        {
            double danger = D.Danger.At(site.Center.Center + dir * 24, nowDays);
            if (danger > worst) { worst = danger; gate = dir * -1; }
        }
        state.GateDirection = gate;
        state.Layout = CastlePlanner.Layout(site.Center, terrain.GroundY, gate, Math.Max(population, 6));
        state.FoundedDays = nowDays;
        D.Note($"The Order plants its banner at {site.Center}. Here we build.");
    }

    private Order PatrolOrder(string why)
    {
        V3 h = HomeV ?? V3.Zero;
        double r = 12;
        var wps = Enumerable.Range(0, 4).Select(i => h + new V3(Math.Cos(i * Math.PI / 2) * r, 0, Math.Sin(i * Math.PI / 2) * r)).ToList();
        if (rng.Next(2) == 0) wps.Reverse();
        return new Order { Kind = OrderKind.Patrol, Waypoints = wps, Target = wps[0], Reason = why };
    }

    private V3? NearestKnown(string kind)
    {
        V3 from = HomeV ?? V3.Zero;
        return state.Resources.Where(r => r.Kind == kind && r.Failures < 3)
            .OrderBy(r => r.Pos.Center.HorizontalDistanceTo(from) + D.Danger.At(r.Pos.Center, r.SeenDays) * 30)
            .Select(r => (V3?)r.Pos.Center).FirstOrDefault() ?? HomeV;
    }

    /// <summary>Same tool rules a player lives with: no axe, no logs; no pickaxe, no rock.</summary>
    public static bool ToolOk(string kind, KnightState k) => kind switch
    {
        "wood" => k.HasAxe,
        "rock" or "ore" => k.HasPickaxe,
        "fiber" => k.HasKnife,
        _ => true
    };

    private Traits Traits(KnightState k) => state.Knights.TryGetValue(k.EntityId, out var p) ? p.Traits : new Traits();

    private int Have(WorldSnapshot snap, List<string> patterns) => snap.Stockpile.Where(kv => patterns.Any(p => Glob.Match(p, kv.Key))).Sum(kv => kv.Value);

    private int CountMatching(Dictionary<string, int> stock, string key) => stock.Where(kv => recipes.Matches(key, kv.Key)).Sum(kv => kv.Value);

    private bool TakeVirtual(Dictionary<string, int> stock, string key, int qty)
    {
        foreach (var k in stock.Keys.ToList())
        {
            if (!recipes.Matches(key, k) || stock[k] < qty) continue;
            stock[k] -= qty;
            return true;
        }
        return false;
    }
}

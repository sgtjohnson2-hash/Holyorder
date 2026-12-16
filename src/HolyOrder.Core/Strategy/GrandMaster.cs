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
    /// <summary>Bands that just broke away as kingdoms: the mod gives each its own Grand Master (see FoundKingdom).</summary>
    public List<string> NewKingdoms { get; } = new();
    /// <summary>Ask the mod to survey candidate castle sites around this point.</summary>
    public V3? RequestSiteSurveyAround { get; set; }
    public string Focus { get; set; } = "";
    /// <summary>Messages the mod sends straight to one player (entering the Order's lands, tithe reminders).</summary>
    public List<Notice> Notices { get; } = new();
    /// <summary>Members sitting down to a feast: the mod takes the food from the chest and feeds them (it is a meal, not a gift).</summary>
    public List<long> Feast { get; } = new();
    /// <summary>Children due to be born: the mod pays the food, spawns them by the mother and calls RegisterChild.</summary>
    public List<BirthDue> Births { get; } = new();
    /// <summary>Food (satiety) the dovecotes ate since the last think, by seat: the mod takes it from that seat's chest.</summary>
    public List<(string Seat, double Satiety)> BirdFeed { get; } = new();
    /// <summary>Things members say in local chat to a player nearby: (speaker, player, text).</summary>
    public List<(long KnightId, string Player, string Text)> Talk { get; } = new();
    /// <summary>Members held by an ork clan (wyrmbond) whom our men have just freed: the mod removes the captive marks.</summary>
    public List<long> FreeCaptives { get; } = new();
    /// <summary>Answers to ork envoys (wyrmbond): "refuse" or "attack" (an "accept" is given by the trader at the envoy).</summary>
    public List<(long EnvoyId, string Answer)> EnvoyAnswers { get; } = new();
    /// <summary>The Grand Master's word to an ork clan: "truce" or "war".</summary>
    public List<(int ClanId, string Word)> ClanDeclarations { get; } = new();
}

/// <summary>
/// The strategic brain. Each think tick it scores the Order's needs (eat, arm, build, defend, expand, crusade),
/// turns the winners into concrete jobs, and hands jobs to the brothers best suited and closest to them.
/// Nothing here is scripted as a fixed build order: the sequence emerges from needs, stock, threats and doctrine.
/// </summary>
public sealed partial class GrandMaster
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
    /// <summary>Time spent in each part of the think, smoothed ms (for /holyorder load and the load tests).</summary>
    public Dictionary<string, double> PhaseMs { get; } = new();
    private PhaseTimer Phase(string name) => new(this, name);
    internal readonly struct PhaseTimer : IDisposable
    {
        private readonly GrandMaster gm; private readonly string name; private readonly long t0;
        public PhaseTimer(GrandMaster gm, string name) { this.gm = gm; this.name = name; t0 = System.Diagnostics.Stopwatch.GetTimestamp(); }
        public void Dispose()
        {
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            gm.PhaseMs[name] = gm.PhaseMs.GetValueOrDefault(name) * 0.8 + ms * 0.2;
        }
    }
    /// <summary>Server headroom 0..1 from the shared load governor (the mod sets it each think). Growth that adds standing work far from home waits while it is low.</summary>
    public double Headroom { get; set; } = 1;
    public BattleCommander Marshal => marshal;
    /// <summary>Family tunables (the mod copies them from its config).</summary>
    public FamilyRules Families { get; } = new();
    public IReadOnlyDictionary<long, Order> CurrentOrders => current;
    /// <summary>Short "Rank - doing what" for an overlay (Spectator Orb); null if not a member.</summary>
    public string? DoingLabel(long id)
    {
        if (!state.Knights.TryGetValue(id, out var p)) return null;
        string rank = p.Ranger ? "Ranger" : !p.Adult ? "Child" : p.Clergy != ClergyRank.None ? p.Clergy.ToString() : p.Estate switch
        { Estate.ManAtArms => "Man-at-arms", var e => e.ToString() };
        string doing = current.TryGetValue(id, out var o) ? (string.IsNullOrEmpty(o.Reason) ? o.Kind.ToString() : o.Reason) : "idle";
        if (jobOf.TryGetValue(id, out var label) && label.Length < 48) doing = label;
        return $"{rank} - {doing}";
    }

    public GrandMaster(FactionState state, Relations relations, EquipmentPolicy equipment, IRecipeBook recipes,
        IEnumerable<string> supportedCraftMethods, IMaterialCatalog materials, Rng rng)
    {
        this.state = state;
        this.relations = relations;
        this.equipment = equipment;
        this.recipes = recipes;
        this.materials = materials;
        this.rng = rng;
        planner = new RecipePlanner(recipes, supportedCraftMethods) { GatherPenalty = GatherPenalty };
        marshal = new BattleCommander(rng);
    }

    private Doctrine D => state.Doctrine;
    private V3? HomeV => state.Home?.Center;

    /// <param name="estate">The estate a founder starts in; null: a knight if the Order is not founded yet, else a serf.</param>
    public void RegisterKnight(long entityId, double nowDays, bool female = false, Estate? estate = null)
    {
        if (state.Knights.ContainsKey(entityId)) return;
        var p = KnightProfile.Create(entityId, rng, nowDays, female);
        state.Knights[entityId] = p;
        state.People[entityId] = new PersonRecord { Id = entityId, Name = p.Name, Female = female, JoinedDays = nowDays };
        state.TotalRecruited++;
        // The founders are knights (the first of them Grand Master); everyone recruited later starts as a serf.
        if (estate is Estate e) { p.Estate = e; p.EstateSinceDays = nowDays; }
        else if (state.FoundedDays < 0) { p.Estate = Estate.Knight; p.EstateSinceDays = nowDays; }
        state.GrandMasterId ??= entityId;
    }

    /// <summary>A child is born: the mod spawned it next to the mother after paying the food.</summary>
    public KnightProfile RegisterChild(long entityId, BirthDue birth, double nowDays)
    {
        state.Knights.TryGetValue(birth.MotherId, out var mother);
        KnightProfile? father = birth.FatherId is long f && state.Knights.TryGetValue(f, out var fp) ? fp : null;
        string surname = father?.Surname is { Length: > 0 } s ? s : mother?.Surname is { Length: > 0 } ms ? ms : rng.Pick(KnightProfile.Surnames);
        var child = KnightProfile.Create(entityId, rng, nowDays, birth.Female, surname);
        child.Name = $"{KnightProfile.PickGiven(rng, birth.Female)} {surname}";
        child.Adult = false;
        child.BornDays = nowDays;
        child.FatherId = birth.FatherId;
        child.MotherId = birth.MotherId;
        // A child takes after the parents, with its own temper on top.
        if (mother != null && father != null)
        {
            var t = child.Traits; var a = mother.Traits; var b = father.Traits;
            double Mix(double x, double y, double own) => Math.Clamp((x + y) / 2 * 0.6 + own * 0.4, 0.05, 1);
            child.Traits = new Traits { Zeal = Mix(a.Zeal, b.Zeal, t.Zeal), Courage = Mix(a.Courage, b.Courage, t.Courage), Discipline = Mix(a.Discipline, b.Discipline, t.Discipline),
                Diligence = Mix(a.Diligence, b.Diligence, t.Diligence), Curiosity = Mix(a.Curiosity, b.Curiosity, t.Curiosity), Piety = Mix(a.Piety, b.Piety, t.Piety) };
        }
        state.Knights[entityId] = child;
        state.People[entityId] = new PersonRecord { Id = entityId, Name = child.Name, Female = birth.Female, FatherId = birth.FatherId, MotherId = birth.MotherId, BornDays = nowDays, JoinedDays = nowDays };
        state.TotalBorn++;
        if (mother != null) mother.PregnantSinceDays = null;
        D.Note($"A {(birth.Female ? "daughter" : "son")}, {child.FirstName}, is born to {mother?.FirstName ?? "a mother"}{(father != null ? " and " + father.Styled : "")}. We are {state.Knights.Count}.");
        return child;
    }

    /// <summary>Households the Order can house: one per finished cottage for commoners; the castle (and later fief halls) for lords.</summary>
    private (int Common, int Lordly) Dwellings()
    {
        int cottages = state.Village.Count(h => h.Placements.All(p => state.Placed.Contains(FactionState.Key(p.Pos))));
        int lordly = state.CompletedStage >= 3 ? 3 : state.CompletedStage >= 1 ? 1 : 0;
        // A fief's ringwork houses its lord's household; its hall (stage 3, after camp, ringwork, motte), two serf households more.
        lordly += state.Fiefs.Count(f => f.CompletedStage >= 1);
        cottages += state.Fiefs.Count(f => f.CompletedStage >= 3) * 2;
        return (cottages, lordly);
    }

    private bool chestExists;
    /// <summary>Before the first chest: what the men within CampPoolRange of the camp carry between them.</summary>
    private Dictionary<string, int> campPool = new();
    private List<KnightState> lastAlive = new();
    public const double CampPoolRange = 6;

    /// <summary>Before there is a chest, men carrying materials come to the camp so the crafter can be handed them.</summary>
    private void BringToCamp(V3 camp, List<Job> jobs)
    {
        if (jobs.Any(j => j.Label == "Bring what you carry to the camp")) return;
        var carriers = lastAlive.Where(k => k.Pos.HorizontalDistanceTo(camp) > CampPoolRange - 1 && k.Carried.Any(kv => kv.Key != EquipmentPolicy.FoodKey && kv.Value > 0)).Select(k => k.EntityId).ToHashSet();
        if (carriers.Count == 0) return;
        jobs.Add(new Job { Label = "Bring what you carry to the camp", Priority = 6.2, Slots = carriers.Count, Where = camp, CanDo = k => carriers.Contains(k.EntityId),
            Make = _ => new Order { Kind = OrderKind.MoveTo, Target = camp + new V3(rng.NextDouble() * 4 - 2, 0, rng.NextDouble() * 4 - 2), Reason = "bring what I carry to the camp" } });
    }
    /// <summary>
    /// Before there is a chest, the camp's food is whatever is in the packs of the men who come in. bench0875: 23 men
    /// on "Eat: hungry" at once with 139,720 satiety of food in packs, because the hungry chase the carriers about the
    /// work sites. When men at the camp are hungry, those carrying plenty (and not hungry themselves) bring it in; the
    /// hungry eat from those beside them.
    /// </summary>
    /// <summary>
    /// Before there is a chest, two men keep the camp's stores in their packs: they stay at the camp, everyone coming in
    /// hands them his spare food (the mod moves the real items), and the hungry eat from them there. A band with no
    /// chest pools its food in someone's keeping; bench0883 had 42 hungry men walking after carriers across the work
    /// sites while the food sat in packs.
    /// </summary>
    public HashSet<long> StoreKeepers { get; } = new();

    private void KeepTheStores(V3 camp, List<Job> jobs)
    {
        StoreKeepers.RemoveWhere(id => !lastAlive.Any(k => k.EntityId == id) || !state.Knights.ContainsKey(id));
        // Keepers: serfs (never a Ranger or a fighting man), fed, with room in their packs; the ones carrying most food first.
        if (StoreKeepers.Count < 2)
            foreach (var k in lastAlive.Where(k => state.Knights.TryGetValue(k.EntityId, out var p) && p.Estate == Estate.Serf && p.Adult && !p.Ranger
                                                   && k.Satiety >= 0.4 && k.FreeSlots >= 4 && !StoreKeepers.Contains(k.EntityId))
                                       .OrderByDescending(k => k.PackFood).ThenBy(k => k.Pos.HorizontalDistanceTo(camp)).Take(2 - StoreKeepers.Count).ToList())
                StoreKeepers.Add(k.EntityId);
        var keepers = StoreKeepers.ToHashSet();
        jobs.Add(new Job { Label = "Keep the camp's stores", Priority = 18.4, Slots = keepers.Count, Where = camp, CanDo = k => keepers.Contains(k.EntityId),
            Make = k => new Order { Kind = OrderKind.MoveTo, Target = camp + new V3(k.EntityId % 2 == 0 ? 2 : -2, 0, 1), Reason = "keep the camp's stores" } });
    }

    private void BringFoodToCamp(V3 camp, List<Job> jobs)
    {
        if (jobs.Any(j => j.Label == "Bring food to the camp")) return;
        int hungryNear = lastAlive.Count(k => k.Satiety < 0.35 && k.PackFood < 1 && k.Pos.HorizontalDistanceTo(camp) < 40);
        if (hungryNear == 0) return;
        var carriers = lastAlive.Where(k => k.Satiety >= 0.5 && k.PackFood >= FoodCarrierSurplus && k.Pos.HorizontalDistanceTo(camp) > CampPoolRange
                                            && k.Pos.HorizontalDistanceTo(camp) < 160 && !(state.Knights.TryGetValue(k.EntityId, out var p) && p.Ranger))
            .OrderByDescending(k => k.PackFood).Take(Math.Max(1, (hungryNear + 3) / 4)).Select(k => k.EntityId).ToHashSet();
        if (carriers.Count == 0) return;
        jobs.Add(new Job { Label = "Bring food to the camp", Priority = 18.5, /* hungry men come before the camp's building (it is a short walk)*/ Slots = carriers.Count, Where = camp, CanDo = k => carriers.Contains(k.EntityId),
            Make = _ => new Order { Kind = OrderKind.MoveTo, Target = camp + new V3(rng.NextDouble() * 3 - 1.5, 0, rng.NextDouble() * 3 - 1.5), Reason = "bring food: men at the camp are hungry" } });
    }
    /// <summary>Satiety a man must carry before he is sent in with it (a little over a day's eating for one).</summary>
    public const double FoodCarrierSurplus = 1500;
    private HashSet<long> guardRoster = new();
    private int currentYear;

    /// <summary>
    /// Castle-guard: knights owed garrison duty in rotation. Each day a different share of the fighters stands guard
    /// (more under threat); the Steward always stays. The Grand Master is exempt.
    /// </summary>
    private HashSet<long> GarrisonRoster(List<KnightState> alive, int day, double threat)
    {
        var fighters = alive.Where(k => state.Knights.TryGetValue(k.EntityId, out var p) && p.IsFighter && !p.Ranger && p.FiefName == null && k.EntityId != state.GrandMasterId) // rangers range; they don't stand guard
            .OrderBy(k => k.EntityId).ToList();
        // No walls yet, nothing to garrison: everyone works (a camp keeps only the night watch).
        if (state.Home == null || fighters.Count == 0 || state.CompletedStage < 1) return new();
        int n = Math.Clamp((int)Math.Ceiling(fighters.Count * (threat > 0.5 ? 0.5 : 0.25)), 1, fighters.Count);
        var roster = new HashSet<long>();
        for (int i = 0; i < n; i++) roster.Add(fighters[(day * n + i) % fighters.Count].EntityId);
        var steward = state.Knights.Values.FirstOrDefault(p => p.Office == Office.Steward);
        if (steward != null && alive.Any(k => k.EntityId == steward.EntityId)) roster.Add(steward.EntityId);
        // The constable commands the garrison: he is always on the roster.
        var constable = state.Knights.Values.FirstOrDefault(p => p.Office == Office.Constable);
        if (constable != null && alive.Any(k => k.EntityId == constable.EntityId)) roster.Add(constable.EntityId);
        return roster;
    }
    private ITerrain? lastTerrain;
    private readonly Dictionary<long, WeaponClass> lastWeapon = new();

    public ThinkResult Think(WorldSnapshot snap, ITerrain terrain)
    {
        if (!chestExists && snap.HomeChestExists && stickyChoice.FirstOrDefault(kv => kv.Key.Item1 == Material.Chest).Value is var made && made.MatchKey != null)
            LessonsFromChest(made.MatchKey, made: true);
        chestExists = snap.HomeChestExists;
        itemFor.Clear();
        thinkSnap = snap;
        lastAlive = snap.Knights;
        campPool = new();
        if (!chestExists && HomeV is V3 campAt)
            foreach (var k in snap.Knights.Where(k => k.Pos.HorizontalDistanceTo(campAt) < CampPoolRange))
                foreach (var (code, n) in k.Carried) campPool[code] = campPool.GetValueOrDefault(code) + n;
        currentDay = (int)Math.Floor(snap.TotalDays);
        currentDayExact = snap.TotalDays;
        currentYear = snap.Year;
        lastTerrain = terrain;
        var result = new ThinkResult();
        // The Order's own beasts (the founding herd, adopted, bred) are never game or foes (testkit08171: a Ranger on "meat
        // while we search" shot the founding bighorn ewes 40 s after they were set down; the ewe killed him at the chest).
        if (state.Herd.Count > 0) snap.Sightings.RemoveAll(s => state.Herd.ContainsKey(s.EntityId));
        foreach (var k in snap.Knights) lastWeapon[k.EntityId] = k.Weapon.Class;
        using (Phase("Remember")) Remember(snap);
        using (Phase("CountTrappedDoves")) CountTrappedDoves(snap);
        using (Phase("NoteBurnedHalls")) NoteBurnedHalls(snap);
        using (Phase("HandleDeaths")) HandleDeaths(snap);
        using (Phase("ReflectMinds")) ReflectMinds(snap);
        var alive = snap.Knights.Where(k => k.Alive && state.Knights.ContainsKey(k.EntityId)).ToList();
        posOf.Clear(); foreach (var k in alive) posOf[k.EntityId] = k.Pos;
        if (alive.Count == 0) return result;
        alive = HoldCaptives(snap, alive, result); // men in an ork pen take no work and do not fight
        snap.Knights.RemoveAll(k => k.Captive); // nor does the marshal count them in a battle
        // Fruitless searches are noted whatever else this hour brings (prayer, night), or they'd be missed.
        realNow = snap.RealSeconds;
        failedNow.Clear();
        foreach (var k in alive.Where(k => k.JobFinishedOrFailed && k.LastJobFailure != null)) { failedNow.Add(k.EntityId); NoteStuck(k); NoteFruitlessSearch(k, snap.TotalDays); NoteJobFailure(k, snap.TotalDays); }
        foreach (var k in alive.Where(k => k.JobFinishedOrFailed && k.LastJobFailure == null)) NoteJobSucceeded(k.EntityId);

        relations.Subjects.Clear();
        foreach (var sub in state.Subjects.Values) if (sub.IsProtected(snap.TotalDays)) relations.Subjects.Add(sub.Name);
        foreach (var s in snap.Sightings)
            s.Stance = relations.Classify(s.Code, s.PlayerName, state.Knights.ContainsKey(s.EntityId));
        // Men of the mod's other factions (the Order, a rival kingdom) are enemies, known by their realm's name.
        using (Phase("PolityStances")) PolityStances(snap);
        foreach (var s in snap.Sightings.Where(s => s.Faction != null && s.Faction != state.Name)) { s.GroupKey = s.Faction!; s.Stance = Stance.Unclean; }
        // A tamed or bonded beast (a player's dragon) is left alone unless it has gone for one of ours.
        foreach (var s in snap.Sightings.Where(s => s.Tamed && s.TargetingEntityId == null && s.Stance != Stance.Tolerated)) s.Stance = Stance.Tolerated;
        // Small wild things that go for nobody (a dove, a songbird, a crow, a frog) are no foe: nobody runs or musters
        // for them (testkit08180: the Ranger Benedikt fell from y112 to 78 running from a dove). One that bites is a foe.
        foreach (var s in snap.Sightings.Where(s => s.Stance == Stance.Unclean && !s.IsPlayer && s.Faction == null && !s.Tamed
                     && (s.TargetingEntityId == null || !state.Knights.ContainsKey(s.TargetingEntityId.Value))
                     && (s.MaxHealth > 0 && s.MaxHealth <= HarmlessMaxHealth || Glob.AnyMatch(HarmlessCodes, s.Code))))
            s.Stance = Stance.Tolerated;
        using (Phase("NoteLairs")) NoteLairs(snap);
        using (Phase("MarkOutlaws")) MarkOutlaws(snap);
        using (Phase("ReportSightings")) ReportSightings(snap); // after the stances are known (before, the mod's sightings were never classified in time)

        // 0. The estates: promotions, knighthood, nobility.
        double threatLevel = Math.Min(3, state.Intel.Values.Count(i => snap.TotalDays - i.LastSeenDays < 3) + state.Intel.Values.Sum(i => i.RaidsOnUs) * 0.2);
        // Only a weapon in the chest arms a new man-at-arms: nothing hands one over from a brother's pack, and a Ranger's
        // knife beside his bow counted as a "spare" (bench08132: serfs taken into the lances fought with picks and shovels).
        bool armoury = Have(snap.ChestStock, equipment.Preferences[GearSlot.Weapon]) > 0;
        using (Phase("NoteBefore")) NoteBefore();
        Society.Update(state.Knights, state.GrandMasterId, threatLevel, armoury, HoldingsWithoutLord(), snap.TotalDays, D);
        Society.AssignOffices(state.Knights, state.GrandMasterId, D);
        using (Phase("GrantFiefs")) GrantFiefs(snap, alive);
        using (Phase("Strife")) Strife(snap, alive, result);
        using (Phase("Towns")) Towns(snap, alive, result);
        using (Phase("Money")) Money(snap, alive);
        using (Phase("PolityDaily")) PolityDaily(snap, alive, result);
        using (Phase("Repute")) Repute(snap, alive);
        using (Phase("CultsDaily")) CultsDaily(snap, alive, result);
        alive = alive.Where(k => state.Knights.ContainsKey(k.EntityId)).ToList(); // the exiled and condemned are gone
        alive = alive.Where(k => state.Knights.ContainsKey(k.EntityId)).ToList(); // rebels and deserters have gone
        using (Phase("ChooseRangers")) ChooseRangers(snap.TotalDays, alive.Count);
        using (Phase("OutlawOrders")) OutlawOrders(snap, result);
        foreach (var k in alive)
        {
            var p = state.Knights[k.EntityId];
            p.Arm = ArmName(k);
            p.Female = k.Female;
            if (p.Surname == "") p.Surname = rng.Pick(KnightProfile.Surnames); // saves from before families
            if (!state.People.TryGetValue(k.EntityId, out var rec))
                state.People[k.EntityId] = rec = new PersonRecord { Id = k.EntityId, Name = p.Name, Female = p.Female, JoinedDays = p.JoinedTotalDays };
            rec.Female = p.Female;
            if (p.Estate.Rank() >= Estate.Squire.Rank() || p.Office != Office.None) rec.HighestStyle = p.Styled;
            if (p.Estate == Estate.Noble && p.Adult && !state.Houses.ContainsKey(p.Surname)) HouseFor(p, snap.TotalDays);
        }

        // 0b. Families: weddings, conceptions, births, coming of age.
        {
            double food0 = snap.Stockpile.TryGetValue(EquipmentPolicy.FoodKey, out int f0) ? f0 : 0;
            double foodDays0 = food0 / Math.Max(1, equipment.SatietyPerKnightPerDay * alive.Count);
            double elapsed = state.LastFamilyDays < 0 ? 0 : Math.Clamp(snap.TotalDays - state.LastFamilyDays, 0, 1);
            state.LastFamilyDays = snap.TotalDays;
            var (common, lordly) = Dwellings();
            double lw = state.LastWeddingDays;
            var aliveIds = alive.Select(k => k.EntityId).ToHashSet();
            using (Phase("UpdateHouses")) UpdateHouses(snap.TotalDays);
            using (Phase("Courtship")) Courtship(snap.TotalDays, aliveIds);
            result.Births.AddRange(Knights.Family.Update(state.Knights, aliveIds, state.GrandMasterId, snap.TotalDays, elapsed,
                foodDays0, common, lordly, Families, rng, D, ref lw, state.People, HouseStanding, MayWed));
            using (Phase("SettleBetrothals")) SettleBetrothals(aliveIds);
            state.LastWeddingDays = lw;
        }
        using (Phase("RitesForChanges")) RitesForChanges();
        using (Phase("PlanClergy")) PlanClergy(snap.TotalDays);
        Social.GrantEpithets(state.Knights.Values, rng, D);
        // A man who has come to hate his lord asks to serve another.
        foreach (var p in state.Knights.Values.Where(p => p.ServesKnightId is long l && p.BondWith(l) <= -40).ToList())
        {
            D.Note($"{p.FirstName} will no longer serve {state.Knights[p.ServesKnightId!.Value].Styled} and asks for another lord.");
            var other = Society.LordWithRoom(state.Knights.Where(kv => kv.Key != p.ServesKnightId).ToDictionary(kv => kv.Key, kv => kv.Value), p.FiefName);
            p.ServesKnightId = other?.EntityId;
        }
        int day = (int)Math.Floor(snap.TotalDays);
        guardRoster = GarrisonRoster(alive, day, threatLevel);

        using (Phase("RangerTeams")) FormRangerTeams(snap);
        // 1. War comes first. Only squires, knights and nobles stand in the line; serfs run for the walls.
        V3? gate = state.Home is BlockPos3 h ? h.Center + state.GateDirection.HorizontalNormalized() * 9 : null;
        bool haveKeep = state.CompletedStage >= 3;
        // Rangers are the Order's eyes, not its line: an alarm at home doesn't pull them back from the marches (live: every
        // alarm drew them home to "hold the line", so they never ranged and nothing was ever found). A Ranger fights
        // only what is on him (going for him, or within 8), and never joins the line: bench0875 showed Rangers back at camp
        // to report or eat being counted "in contact" (an enemy within 20) and sent to hold the line with everyone else.
        var kpos = snap.Knights.ToDictionary(k => k.EntityId, k => k.Pos);
        Sighting? OnRanger(long id) => kpos.TryGetValue(id, out var rp)
            ? snap.Sightings.Where(x => x.Stance == Stance.Unclean && !x.Tamed && (x.TargetingEntityId == id || x.Pos.HorizontalDistanceTo(rp) < 8))
                .OrderBy(x => x.TargetingEntityId == id ? 0 : 1).ThenBy(x => x.Pos.HorizontalDistanceTo(rp)).FirstOrDefault()
            : null;
        var fighterIds = new HashSet<long>(state.Knights.Values.Where(p => p.IsFighter && !p.Ranger && !Knights.Family.Confined(p, snap.TotalDays, Families)).Select(p => p.EntityId));
        bool levy = fighterIds.Count == 0; // no fighters at all: every man takes up arms
        var levied = RaiseLevy(snap, alive, fighterIds);
        var warSnap = new WorldSnapshot
        {
            TotalDays = snap.TotalDays, HourOfDay = snap.HourOfDay, RealSeconds = snap.RealSeconds,
            Knights = snap.Knights.Where(k => levy || fighterIds.Contains(k.EntityId) || levied.Contains(k.EntityId)).ToList(),
            Sightings = snap.Sightings, Deaths = snap.Deaths, Kills = snap.Kills,
            DamageDealt = snap.DamageDealt, DamageTaken = snap.DamageTaken
        };
        // Our people at work who are being set upon (a beast going for them, or on top of them).
        var beset = alive.Where(k => !fighterIds.Contains(k.EntityId) && snap.Sightings.Any(x => x.Stance == Stance.Unclean && !x.Tamed
                && (x.TargetingEntityId == k.EntityId || x.Pos.HorizontalDistanceTo(k.Pos) < 5))).Select(k => k.Pos).ToList();
        var combat = marshal.Tick(warSnap, state.Knights, D, HomeV, haveKeep, gate, OnBattleFinished, state.GrandMasterId, beset);
        foreach (var shout in marshal.Shouts) result.Speech.Add(shout);
        foreach (var kv in combat) Assign(result, kv.Key, kv.Value, force: true);
        // A Ranger fights his own fight, as a skirmisher with his team (GrandMaster.RangerTeams.cs): shoot and give
        // ground, fall back shooting, or run, as the odds are; never the line.
        if (!levy) using (Phase("RangerSkirmish")) RangerSkirmish(snap, alive, result);
        if (marshal.Current is Battle battle && !levy)
        {
            // A keep to run to if there is one; else the shelter if the fight isn't at its mouth; else simply away from
            // the enemy (local 0.8.22: with no keep, serfs were sent "to the keep" at the fight itself, found no path
            // thousands of times and stood there while wargs killed 18 of them).
            V3? shelter = state.Shelter is BlockPos3 sh ? sh.Center : null;
            V3 RefugeFor(KnightState k) =>
                haveKeep && HomeV is V3 hv ? hv
                : shelter is V3 sv && sv.HorizontalDistanceTo(battle.Anchor) > 30 ? sv
                : k.Pos - battle.Facing * 30;
            // Against beasts (wolves, bears), running is what gets a man pulled down: bench0868, four wolves killed 26 as
            // 44 serfs "fled the fight" one by one across open ground. The unarmed close up behind the armed men
            // instead, and one a beast is on fights back with whatever he has, beside the others.
            bool beasts = (!D.IsHated(battle.EnemyGroup) || ThreatKind(battle.EnemyGroup) == "creatures") && !snap.Sightings.Any(x => x.GroupKey == battle.EnemyGroup && (x.IsPlayer || x.WeaponClass is WeaponClass.Ranged or WeaponClass.Firearm));
            var armedHere = alive.Where(k => fighterIds.Contains(k.EntityId) && k.Weapon.Class != WeaponClass.None && k.Pos.HorizontalDistanceTo(battle.Anchor) < 40).ToList();
            // Close up only against small beasts (wolves): against a bear the crowd behind the line is just more to kill (bench0898: 82 serfs closed up behind the line as two bears took the camp).
            bool smallBeasts = beasts && snap.Sightings.Where(x => x.GroupKey == battle.EnemyGroup).All(x => x.MaxHealth <= 22.5);
            V3? behindLine = smallBeasts && !battle.Broken && armedHere.Count > 0 ? BattleCommander.Centroid(armedHere.Select(k => k.Pos)) - battle.Facing * 4 : null;
            // Against beasts only those near them need to move; the rest of the camp works on (bench0868: 87 of 91 in
            // Fight for twenty minutes over four wolves).
            var beastPos = beasts ? snap.Sightings.Where(x => x.GroupKey == battle.EnemyGroup).Select(x => x.Pos).ToList() : null;
            // The line stood down (a beast fight that went nowhere): serfs go back to work too, but one it goes for gets clear.
            foreach (var serf in alive.Where(k => !fighterIds.Contains(k.EntityId) && !levied.Contains(k.EntityId)
                                                  && (!battle.StoodDown || snap.Sightings.Any(x => x.TargetingEntityId == k.EntityId))
                                                  && !(state.Knights.TryGetValue(k.EntityId, out var sp) && sp.Ranger) && k.Pos.HorizontalDistanceTo(battle.Anchor) < 60
                                                  && (beastPos == null || beastPos.Any(b => b.HorizontalDistanceTo(k.Pos) < 25))))
            {
                // A serf with only his tools is no fighter: one a beast is going for gets away from it, and fights back only
                // when cornered (it is on him: no outrunning it then). One with a real weapon stands, as before.
                if (beasts && snap.Sightings.FirstOrDefault(x => x.TargetingEntityId == serf.EntityId && x.Pos.HorizontalDistanceTo(serf.Pos) < 6) is Sighting chasing
                    && serf.Weapon.Class == WeaponClass.None && chasing.Pos.HorizontalDistanceTo(serf.Pos) >= 2.5)
                {
                    var away = (serf.Pos - chasing.Pos).HorizontalNormalized();
                    if (double.IsNaN(away.X) || away.HorizontalLength < 0.5) away = battle.Facing * -1;
                    // Toward the armed men if they are not past the beast, else straight away.
                    V3 to = behindLine is V3 bl0 && ((bl0 - serf.Pos).HorizontalNormalized().X * away.X + (bl0 - serf.Pos).HorizontalNormalized().Z * away.Z) > 0 ? bl0 : serf.Pos + away * 30;
                    Assign(result, serf.EntityId, new Order { Kind = OrderKind.Fight, Reason = "only his tools: he gets away from it",
                        Combat = new CombatOrder { BattleId = battle.Id, Stance = CombatStance.FallBack, FallBackTo = to, Anchor = to, Facing = battle.Facing } }, force: true);
                    continue;
                }
                if (beasts && snap.Sightings.FirstOrDefault(x => x.TargetingEntityId == serf.EntityId && x.Pos.HorizontalDistanceTo(serf.Pos) < 6) is Sighting onHim)
                {
                    Assign(result, serf.EntityId, new Order { Kind = OrderKind.Fight, Reason = serf.Weapon.Class == WeaponClass.None ? "cornered: he fights back with what he has" : "a beast is on him: he fights back", TargetEntityId = onHim.EntityId,
                        Combat = new CombatOrder { BattleId = battle.Id, Stance = CombatStance.Engage, TargetId = onHim.EntityId, Anchor = serf.Pos, Facing = battle.Facing } }, force: true);
                    continue;
                }
                // bench08134: 96-99 serfs "close up behind the line" for 20 minutes over four wolves, the camp stopped at
                // 2/348. Against beasts only those within 10 of one close up; the rest keep working (it goes for the nearest).
                void BackToWork0() { if (current.TryGetValue(serf.EntityId, out var co) && co.Kind == OrderKind.Fight) { current.Remove(serf.EntityId); result.Orders[serf.EntityId] = StandDown(); } else result.Orders.Remove(serf.EntityId); }
                if (beasts && beastPos!.All(b => b.HorizontalDistanceTo(serf.Pos) > 10)) { BackToWork0(); continue; }
                if (behindLine is V3 bl)
                {
                    var spot = bl + new V3(rng.NextDouble() * 4 - 2, 0, rng.NextDouble() * 4 - 2);
                    Assign(result, serf.EntityId, new Order { Kind = OrderKind.Fight, Reason = "serfs close up behind the line",
                        Combat = new CombatOrder { BattleId = battle.Id, Stance = CombatStance.FallBack, FallBackTo = spot, Anchor = spot, Facing = battle.Facing } }, force: true);
                    continue;
                }
                // bench08108: "serfs flee the fight" x78 over a fox and a piglet, "stuck" x165 a window: men who could not get
                // away stood in Fight for the whole battle and the camp stopped. A small beast not close to him is no reason
                // to drop his work; and one whose flight keeps failing goes back to work for two minutes.
                void BackToWork() { if (current.TryGetValue(serf.EntityId, out var co) && co.Kind == OrderKind.Fight) { current.Remove(serf.EntityId); result.Orders[serf.EntityId] = StandDown(); } else result.Orders.Remove(serf.EntityId); }
                if (beasts && beastPos!.All(b => b.HorizontalDistanceTo(serf.Pos) > 10)) { BackToWork(); continue; }
                string fleeReason = haveKeep ? "serfs to the keep" : "serfs flee the fight";
                if (fleeBarred.TryGetValue(serf.EntityId, out var fb) && snap.TotalDays < fb.Until && fb.Fails >= 3) { BackToWork(); continue; }
                if (current.TryGetValue(serf.EntityId, out var prevFlee) && prevFlee.Reason == fleeReason && serf.JobFinishedOrFailed
                    && serf.Pos.HorizontalDistanceTo(RefugeFor(serf)) > 8)
                {
                    int fails = (fleeBarred.TryGetValue(serf.EntityId, out var f0) && snap.TotalDays < f0.Until ? f0.Fails : 0) + 1;
                    fleeBarred[serf.EntityId] = (fails, snap.TotalDays + 0.04);
                    if (fails >= 3) { BackToWork(); continue; }
                }
                V3 refuge = RefugeFor(serf);
                Assign(result, serf.EntityId, new Order { Kind = OrderKind.Fight, Reason = fleeReason,
                    Combat = new CombatOrder { BattleId = battle.Id, Stance = CombatStance.FallBack, FallBackTo = refuge, Anchor = refuge, Facing = battle.Facing } }, force: true);
            }
        }
        // Back to work: a serf whose flight order is not renewed this think (he is clear of it: bench08111, 79 serfs on
        // "serfs flee the fight" for 50 min), and, once the line has stood down, any man it no longer needs.
        if (marshal.Current is Battle bt && !levy)
            foreach (var k in alive)
                if (!result.Orders.ContainsKey(k.EntityId) && current.TryGetValue(k.EntityId, out var fo) && fo.Kind == OrderKind.Fight
                    && fo.Combat?.BattleId != "ranger"
                    && (bt.StoodDown || fo.Reason is "serfs flee the fight" or "serfs to the keep" or "serfs close up behind the line" or "only his tools: he gets away from it")
                    // Well clear only (a margin past the 25/60 blocks that put him in flight), or he flips between flight and
                    // work every think, re-pathing each time (bench08130: "Fight: no path, going straight" x2096 in 5 min).
                    && (bt.StoodDown || !snap.Sightings.Any(x => x.GroupKey == bt.EnemyGroup && x.Pos.HorizontalDistanceTo(k.Pos) < 35) && k.Pos.HorizontalDistanceTo(bt.Anchor) > 70))
                { current.Remove(k.EntityId); result.Orders[k.EntityId] = StandDown(); }
        using (Phase("DragonComing")) DragonComing(snap, alive, result);
        using (Phase("TemporalStorm")) TemporalStorm(snap, alive, result);
        using (Phase("StandByOurOwn")) StandByOurOwn(snap, alive, result);
        using (Phase("NoteAttacks")) NoteAttacks(snap);
        var inCombat = new HashSet<long>(result.Orders.Where(o => o.Value.Kind == OrderKind.Fight).Select(o => o.Key));

        using (Phase("WarnOutsiders")) WarnOutsiders(snap, alive, result);
        using (Phase("AskPassersBy")) AskPassersBy(snap, alive, result);
        using (Phase("Chatter")) Chatter(snap, alive, result);
        using (Phase("FireTalk")) FireTalk(snap, alive, result);
        using (Phase("Orks")) OrkDealings(snap, alive, result);

        var free = alive.Where(k => !inCombat.Contains(k.EntityId)).ToList();
        using (Phase("AnswerMuster")) AnswerMuster(free, result);
        free.RemoveAll(k => result.Orders.TryGetValue(k.EntityId, out var mo) && mo.Reason.StartsWith("answer the muster"));
        using (Phase("SpreadNews")) SpreadNews(snap, alive, free, result);
        using (Phase("Calls")) Calls(snap, alive);
        // A rider with a letter keeps riding until he is there.
        free.RemoveAll(k => current.TryGetValue(k.EntityId, out var lo) && lo.Reason.StartsWith("carry a letter")
                            && (!k.JobFinishedOrFailed || result.Orders.ContainsKey(k.EntityId)));
        // Territory before the night: subjects are defended at any hour.
        var territoryJobs = new List<Job>();
        using (Phase("PlanTerritory")) PlanTerritory(snap, alive, free, result, territoryJobs);
        result.Notices.AddRange(notices); notices.Clear();
        if (marshal.Current == null)
            foreach (var k in alive.Where(k => current.TryGetValue(k.EntityId, out var o) && o.Kind == OrderKind.Fight))
            {
                current.Remove(k.EntityId); // battle over, back to work
                // ...and the man is told so: dropping it here alone left his body on the old Fight order whenever no job
                // came his way (bench08114: 78 "fighting" and 29 "fleeing" unchanged for 14 min after the fight).
                if (!result.Orders.ContainsKey(k.EntityId)) result.Orders[k.EntityId] = StandDown();
            }

        // Hours, holy days and rites (the faith of the Ashen Sun). War comes first: none of it runs during a battle.
        if (marshal.Current == null) MusterOrders(free, result); // a call to arms goes before prayers and feasts
        if (marshal.Current == null && state.Home != null && KeepTheDay(snap, free, result) && !(snap.HourOfDay < 5 || snap.HourOfDay > 21))
        {
            result.Focus = today != null ? today.Name : "Prayer";
            return result;
        }

        // 2. Personal needs: eat, deposit full packs.
        double food = snap.Stockpile.TryGetValue(EquipmentPolicy.FoodKey, out int f) ? f : 0;
        double hungry = today?.Kind == "Fast" ? 0.2 : 0.3; // a fast day: only the truly hungry eat
        foreach (var k in free.ToList())
        {
            if (k.Satiety < hungry && !snap.HomeChestExists && current.TryGetValue(k.EntityId, out var last) && last.Kind == OrderKind.Eat
                && k.JobFinishedOrFailed && k.LastJobFailure != null)
            {
                // Nothing in his pack and no stores yet: he finds his own food, then eats it.
                Assign(result, k.EntityId, new Order { Kind = OrderKind.Gather, ResourceKind = "food", Quantity = 4, Target = GatherTarget("food") ?? k.Pos, Reason = "hungry: find food" });
                free.Remove(k);
            }
            else if (k.Satiety < hungry && Stuck(k.EntityId, new Order { Kind = OrderKind.Eat, Reason = "hungry" }))
            {
                // He can't get to the food (stall0865): he finds his own for now.
                Assign(result, k.EntityId, new Order { Kind = OrderKind.Gather, ResourceKind = "food", Quantity = 4, Target = GatherTarget("food") ?? k.Pos, Reason = "hungry: find food" });
                free.Remove(k);
            }
            else if (k.Satiety < hungry && (food > 0 || !snap.HomeChestExists))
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

        // 2a. A camp under a beast's lair: once it has killed three of us there, we move, whatever stands (live 0.8.56: a
        // red dragon's lair 57 blocks from home, 34 dead in eight minutes).
        if (state.Home is BlockPos3 lairHome && state.CompletedStage < 1 && lairKills >= 3
            && state.Lairs.Any(l => l.HorizontalDistanceTo(lairHome.Center) < LairKeepAway))
        {
            var lairAt = state.Lairs.OrderBy(l => l.HorizontalDistanceTo(lairHome.Center)).First();
            StartRout(snap, alive, "beast", "beast", lairAt);
        }
        // 2a''. Three fallen to their deaths at a camp not yet past its first stage: the ground is a death trap (fresh0859:
        // a shaft under the shelter cave took 29). Give the site up and choose another, as for an unreachable one.
        if (state.Home is BlockPos3 fallHome && state.CompletedStage < 1 && campFalls >= 3)
        {
            state.AbandonedSites.Add(fallHome);
            state.Home = null; state.Layout = new(); state.Fields = new(); state.Shelter = null;
            finishedLists.Clear(); emptySurveys = 0; campFalls = 0;
            D.Note($"Three of us have fallen to our deaths at the camp at {fallHome}. The ground there is hollow. We go elsewhere.");
        }
        // 2a'. The camp is lost (overrun, burning): scatter, camp rough, search for each other, regroup (Bill).
        using (Phase("Rout"))
        {
            CheckRout(snap, alive);
            if (RoutOrders(snap, alive, result)) return result;
        }
        // 2b. A camp nobody can walk to: give it up before it starves them (local 0.8.28: the site sat in ground with no
        // route in; 15 of 310 blocks placed in an hour, the hungry could not reach the food, 26 dead).
        // Only a site nobody has built on: once blocks stand there, men plainly got in (fresh world 0.8.48: two sites at
        // 75/485 and 61/575 were dropped over builders' failed routes to single awkward cells, and the work started over).
        if (state.Home is BlockPos3 oldHome && state.CompletedStage < 0 && !snap.HomeChestExists && snap.HomeNoPathRecent >= SiteUnreachableReports
            && state.Layout.SelectMany(st => st.Placements).Count(pl => state.Placed.Contains(FactionState.Key(pl.Pos))) < SiteProgressKeeps)
        {
            state.AbandonedSites.Add(oldHome);
            state.Home = null;
            state.Layout = new();
            state.Fields = new();
            finishedLists.Clear();
            emptySurveys = 0;
            D.Note($"No road leads into the camp at {oldHome}: {snap.HomeNoPathRecent} times men could not find their way in. We give the site up and choose another.");
        }
        MoveForChest(snap);
        if (state.AbandonedSites.Count > 0)
            snap.SiteCandidates.RemoveAll(c => state.AbandonedSites.Any(a => a.Center.HorizontalDistanceTo(c.Center.Center) < 16));
        // Never settle within LairKeepAway of a known lair (Bill).
        if (state.Lairs.Count > 0)
            snap.SiteCandidates.RemoveAll(c => state.Lairs.Any(l => l.HorizontalDistanceTo(c.Center.Center) < LairKeepAway));

        // 3. Founding: no home yet -> survey and pick a site.
        if (state.Home == null)
        {
            // Shelter first (a cave or a ruin), then the site beside it (Bill). Old saves with no shelter phase found as before.
            lastTerrain = terrain;
            if (ShelterFirst)
            {
                bool seeking;
                using (Phase("SeekShelter")) seeking = SeekShelter(snap, alive, free, result);
                if (seeking) return result;
            }
            else if (snap.SiteCandidates.Count == 0)
            {
                result.RequestSiteSurveyAround = BattleCommander.Centroid(alive.Select(k => k.Pos));
            }
            else
            {
                var site = CastlePlanner.ChooseSite(snap.SiteCandidates, D, KnownSpots("reeds"), KnownSpots("clay"))!;
                using (Phase("Found")) Found(site, terrain, Math.Max(1, alive.Count(k => state.Knights[k.EntityId].Estate != Estate.Serf)), snap.TotalDays); // the castle is sized for the fighting men; serfs get cottages
            }
        }

        SettleLostCompanies(snap);

        // 4. Night: most rest at home, the watchful keep watch. (A human Order sleeps; so do they.)
        bool night = snap.HourOfDay < 5 || snap.HourOfDay > 21;
        if (night && marshal.Current == null && state.Home != null)
        {
            var watchers = free.Where(k => guardRoster.Contains(k.EntityId)).ToList();
            if (watchers.Count == 0) watchers = NightWatch(free, snap);
            // The vigil of arms: a squire to be dubbed in the morning spends the night before the altar.
            foreach (var c in state.Ceremonies.Where(c => c.Kind == "Dubbing" && c.DueDays - snap.TotalDays < 0.6))
                foreach (var k in free.Where(k => c.Principals.Contains(k.EntityId)).ToList())
                {
                    if (!IsBusyWith(k, OrderKind.MoveTo)) Assign(result, k.EntityId, new Order { Kind = OrderKind.MoveTo, Target = AltarPos() ?? HomeV, Reason = "the vigil of arms" });
                    free.Remove(k);
                }
            using (Phase("MusterOrders")) MusterOrders(free, result);
            using (Phase("CultNight")) CultNight(snap, free, watchers, result);
            using (Phase("NightBurning")) NightBurning(snap, alive, free, watchers, result);
            foreach (var k in free)
            {
                bool afield = state.Knights[k.EntityId].Ranger && HomeV is V3 hv0 && k.Pos.HorizontalDistanceTo(hv0) > 70;
                // A Ranger far out sleeps at a lodge if one is near, else where he is: a walk home every night kept them close.
                var seat = state.Knights[k.EntityId].Ranger && RangerShelter(k) is V3 lodge ? lodge
                         : afield ? k.Pos
                         : ShelterBed is V3 cave && state.Knights[k.EntityId].Seat == null ? cave : SeatOf(state.Knights[k.EntityId]);
                if (watchers.Contains(k)) Assign(result, k.EntityId, PatrolOrder("night watch", center: seat));
                else if (!IsBusyWith(k, OrderKind.Rest))
                {
                    // No way to his bed (walled in, a ravine, a door he can't open): he sleeps where he stands rather than
                    // set out for it again every second (387 such failures in ten minutes in the 0.5.0 live test).
                    bool noWay = k.JobFinishedOrFailed && k.LastJobFailure?.Contains("no path") == true && current.TryGetValue(k.EntityId, out var lastRest) && lastRest.Kind == OrderKind.Rest;
                    Assign(result, k.EntityId, new Order { Kind = OrderKind.Rest, Target = noWay ? ClearOfRot(k.Pos) : ClearOfRot(seat), Reason = noWay ? "night (no way home)" : "night" });
                }
            }
            result.Focus = "Night watch";
            return result;
        }


        // 5. Build the job list from needs, then hand out jobs to whoever is free.
        var jobs = new List<Job>(territoryJobs);
        using (Phase("GuardJobs")) GuardJobs(jobs);
        double foodDays = food / Math.Max(1, equipment.SatietyPerKnightPerDay * alive.Count);
        using (Phase("PlanWorkshops")) PlanWorkshops(snap, jobs);
        using (Phase("PlanCollect")) PlanCollect(snap, jobs);
        using (Phase("PlanFood")) PlanFood(snap, alive.Count, food, jobs);
        if (!snap.HomeChestExists && HomeV is V3 campV) { KeepTheStores(campV, jobs); BringFoodToCamp(campV, jobs); }
        else StoreKeepers.Clear();
        if (HomeV is V3 mineNear) using (Phase("PlanMining")) PlanMining(snap, mineNear, jobs, founding: state.CompletedStage < 1);
        using (Phase("PlanHunters")) PlanHunters(snap, alive, food, jobs);
        using (Phase("PlanTech")) PlanTech(snap, alive, jobs);
        using (Phase("PlanEquipment")) PlanEquipment(snap, alive, jobs);
        using (Phase("PlanUseStock")) PlanUseStock(snap, alive.Count, foodDays, jobs);
        using (Phase("PlanArmoury")) PlanArmoury(snap, alive, threatLevel, jobs);
        using (Phase("PlanHerd")) PlanHerd(snap, alive, foodDays, jobs);
        using (Phase("PlanSea")) PlanSea(snap, alive, foodDays, jobs);
        using (Phase("NoteStrongholds")) NoteStrongholds(snap);
        using (Phase("PlanSiege")) PlanSiege(snap, alive, jobs);
        using (Phase("PlanBlight")) PlanBlight(snap, alive, jobs);
        using (Phase("PlanConstruction")) PlanConstruction(snap, jobs);
        using (Phase("PlanFarming")) PlanFarming(snap, alive, food, jobs);
        using (Phase("PlanVillage")) PlanVillage(snap, jobs);
        using (Phase("PlanTown")) PlanTown(snap, jobs);
        using (Phase("PlanMint")) PlanMint(snap, jobs);
        using (Phase("PlanPayouts")) PlanPayouts(jobs);
        using (Phase("PlanFiefs")) PlanFiefs(snap, alive, jobs);
        using (Phase("PlanFaithBuildings")) PlanFaithBuildings(snap, jobs);
        using (Phase("PlanRoads")) PlanRoads(snap, alive, jobs);
        using (Phase("PlanTrade")) PlanTrade(snap, alive, jobs);
        using (Phase("PlanLofts")) PlanLofts(snap, jobs, result);
        using (Phase("PlanLetterRiders")) PlanLetterRiders(snap.TotalDays, alive, jobs);
        using (Phase("PlanStrife")) PlanStrife(snap, alive, jobs);
        using (Phase("PlanRangers")) PlanRangers(snap, alive, jobs);
        using (Phase("PlanRangerPlaces")) PlanRangerPlaces(snap, alive, jobs);
        using (Phase("PlanRoutine")) PlanRoutine(snap, jobs);
        using (Phase("PlanMarchWatch")) PlanMarchWatch(snap.TotalDays, alive, jobs);
        using (Phase("PlanMusters")) PlanMusters(snap.TotalDays, jobs);
        using (Phase("PlanLivery")) PlanLivery(snap, alive, jobs);
        using (Phase("PlanMilitary")) PlanMilitary(snap, alive, jobs);
        using (Phase("PlanScouting")) PlanScouting(snap, jobs);
        using (Phase("PlanProspecting")) PlanProspecting(snap, jobs);
        using (Phase("PlanPropick")) PlanPropick(snap, jobs);
        using (Phase("PlanParties")) PlanParties(snap, alive, jobs, result);
        // The Lord's day: no servile work. Guards still guard, the hungry still eat, the sick still get food.
        if (Society.IsSabbath(day) || today != null) jobs.RemoveAll(j => Society.IsLabour(j.Label) && !j.Label.Contains("Forage") && !j.Label.StartsWith("Hunt"));

        var needOrders = free.Where(k => !current.ContainsKey(k.EntityId) || k.JobFinishedOrFailed || current[k.EntityId].Kind is OrderKind.Idle or OrderKind.Rest).ToList();
        foreach (var k in free.Where(k => k.JobFinishedOrFailed && k.LastJobFailure != null)) { LearnFromJobFailure(k); LearnUnreachable(k); }

        StormJobs(snap, jobs);
        LastJobs = jobs.Select(j => (j.Label, j.Priority, j.Make)).ToList();
        if (state.Rule != null) foreach (var j in jobs) j.Priority *= PolityPriority(j.Label);
        using (Phase("FireBeforeTheRot")) FireBeforeTheRot(snap, jobs);
        var fleeing = AvoidSporeClouds(snap, alive, result);
        needOrders.RemoveAll(k => fleeing.Contains(k.EntityId) || stormBound.Contains(k.EntityId));
        using (Phase("AssignJobs")) AssignJobs(result, needOrders, jobs);
        using (Phase("KeepTheSickOffTheRot")) KeepTheSickOffTheRot(alive, result);
        using (Phase("KeepRangerTeams")) KeepRangerTeams(snap, alive, result);
        result.Focus = jobs.Count > 0 ? jobs.OrderByDescending(j => j.Priority).First().Label : "Idle";

        // 6. Growth.
        // The mod enforces the population cap (castle size) and pays the food cost from the chest.
        result.WantsRecruit = snap.HomeChestExists
                              && food > equipment.SatietyPerKnightPerDay * (alive.Count + 1) * 3
                              && snap.TotalDays - state.LastRecruitDays > 2;
        return result;
    }

    // ---------------------------------------------------------------- needs -> jobs

    /// <summary>The jobs planned on the last day think (label, priority, how its order is made), for debugging and tests.</summary>
    public IReadOnlyList<(string Label, double Priority, Func<KnightState, Order> Make)> LastJobs { get; private set; } = Array.Empty<(string, double, Func<KnightState, Order>)>();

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
        /// <summary>The fief whose people do this job; null = the motherhouse's people.</summary>
        public string? Fief;
    }

    /// <summary>Wild creatures this frail (or of these kinds) that attack nobody of ours are let be (see Think).</summary>
    public const float HarmlessMaxHealth = 5;
    public static readonly string[] HarmlessCodes = { "*dove*", "*pigeon*", "*sparrow*", "*songbird*", "*crow*", "*raven*", "*gull*", "*finch*", "*robin*", "*bird-*", "*frog*", "*toad*", "*butterfly*", "*moth*", "*dragonfly*" };

    private bool InDanger(V3 p, WorldSnapshot snap) => D.Danger.At(p, snap.TotalDays) > 1.5;

    private void PlanFood(WorldSnapshot snap, int n, double food, List<Job> jobs)
    {
        double days = food / Math.Max(1, equipment.SatietyPerKnightPerDay * n);
        // From late summer the larder is filled to last until spring (players' winter prep); otherwise a few days' margin.
        if (days > LarderTargetDays(snap)) return;
        double pri = days < 1 ? 9 : days < 3 ? 6 : days <= 6 ? 3 : 2.2;

        bool alivePeopleHaveKnives = snap.Knights.Any(k => k.HasKnife && k.Weapon.Class != WeaponClass.None);
        var prey = snap.Sightings.Where(s => s.Stance == Stance.Prey).OrderBy(s => HomeV is V3 h ? s.Pos.HorizontalDistanceTo(h) : 0).FirstOrDefault();
        if (prey != null)
            jobs.Add(new Job { Label = "Hunt", Priority = pri, Slots = 2, Where = prey.Pos, PracticeKey = "hunt",
                Affinity = t => 0.6 + t.Courage * 0.6,
                // A kill is only meat if someone can butcher it: a knife is needed (the carcass gives nothing to bare hands).
                // Big game (a buck, a boar: twice a man's health or more) fights back: a spear, bow or real blade, not a
                // knife (bench08154: two serfs hunting whitetail bucks with only knives were killed).
                CanDo = k => k.Weapon.Class != WeaponClass.None && (k.HasKnife || !alivePeopleHaveKnives)
                             // Wild pigs too (bench08158: two serfs with knives killed by pigs; 15 hp, but they charge when hurt):
                             // only small game (a hare, a hen, a piglet: under 8 hp) is taken with a knife.
                             && (prey.MaxHealth < 8 || k.Weapon.CanShoot || k.Weapon.Class == WeaponClass.Polearm || k.Weapon.Class == WeaponClass.Melee && k.Weapon.Damage >= 3),
                Make = _ => new Order { Kind = OrderKind.Hunt, TargetEntityId = prey.EntityId, Target = prey.Pos, Reason = "we need meat" } });
        else if (state.Resources.Where(r => r.Kind == "game" && snap.TotalDays - r.SeenDays < 1 && r.Failures < 3 && !InDanger(r.Pos.Center, snap))
                     .OrderBy(r => HomeV is V3 h ? r.Pos.Center.HorizontalDistanceTo(h) : 0).FirstOrDefault() is { } game)
            // No game in sight, but someone saw signs of a herd: the hunters go there, and hunt what they find.
            jobs.Add(new Job { Label = "Hunt: track the game", Priority = pri, Slots = 2, Where = game.Pos.Center, PracticeKey = "hunt",
                Affinity = t => 0.6 + t.Courage * 0.6,
                CanDo = k => k.Weapon.Class != WeaponClass.None && (k.HasKnife || !alivePeopleHaveKnives),
                Make = _ => { game.Failures++; return new Order { Kind = OrderKind.Scout, Target = game.Pos.Center, Reason = "track the game" }; } });

        // A third of everyone only when it is truly short (under a day); else a sixth (bench08102: 53 of 133 foraging with
        // nearly two days' food in hand while the camp stood at 46 of 310 blocks).
        // Slots are places still open: those already out foraging count against them (bench08104: 46 foraging with a cap
        // of 23, as each think's slots were handed out afresh while the men on it kept going).
        int foraging = snap.Knights.Count(k => !k.JobFinishedOrFailed && current.TryGetValue(k.EntityId, out var fo) && fo.Reason == "the larder is thin");
        int forageOpen = Math.Max(1, days < 1 ? n / 3 : n / 6) - foraging;
        if (forageOpen > 0)
        jobs.Add(new Job { Label = "Forage", Priority = pri - 0.5, Slots = forageOpen, PracticeKey = "gather:food",
            Affinity = t => 0.6 + t.Diligence * 0.6,
            Make = _ => new Order { Kind = OrderKind.Gather, ResourceKind = "food", Quantity = 8, Target = GatherTarget("food"), Reason = "the larder is thin" } });

        // Berries alone can't feed a band (60 satiety a berry against ~1200 a man a day). What an experienced player
        // lives on in the first days: reed roots roasted at the fire (a reed bed cut with a knife leaves stalks whose
        // roots dig up by hand or shovel) and meat from the spear. Roots only once there's a fire to roast them.
        if (stationsBuilt.Contains(StationKind.Firepit) || snap.StationsBuilt.Contains(StationKind.Firepit))
        {
            int roots = CountMatching(snap.Stockpile, "game:cattailroot") + CountMatching(snap.Stockpile, "game:papyrusroot");
            if (roots < n * 4)
                jobs.Add(new Job { Label = "Forage: dig reed roots", Priority = pri - 0.3, Slots = Math.Max(1, n / 4), PracticeKey = "gather:food",
                    Affinity = t => 0.6 + t.Diligence * 0.6,
                    Make = _ => new Order { Kind = OrderKind.Gather, ResourceKind = "roots", Quantity = 12, Target = GatherTarget("roots"), Reason = "roots to roast" } });
        }
    }

    /// <summary>
    /// Hunters need spears. A flint or stone spear is two knaps and a stick (spearhead + stick), the cheapest weapon
    /// in the game and the one that brings meat and keeps wolves off. When food runs short, at least a fifth of the
    /// band (two at least) carry one, ahead of the camp work.
    /// </summary>
    private void PlanHunters(WorldSnapshot snap, List<KnightState> alive, double food, List<Job> jobs)
    {
        double days = food / Math.Max(1, equipment.SatietyPerKnightPerDay * Math.Max(1, alive.Count));
        if (days > 3 || alive.Count == 0) return;
        int armed = alive.Count(k => k.Weapon.Class != WeaponClass.None);
        int want = Math.Max(2, alive.Count / 5) - armed;
        if (want <= 0 || !equipment.BootstrapTargets.TryGetValue(GearSlot.Weapon, out var spear)) return;
        if (Have(snap.ChestStock, equipment.Preferences[GearSlot.Weapon]) > 0) return; // PlanEquipment hands them out
        var plan = CachedPlan(snap, spear, Math.Min(want, 3));
        if (plan != null) AddPlanJobs(plan, days < 1 ? 7 : 5.8, "Make spears for the hunt", jobs);
    }

    private void PlanEquipment(WorldSnapshot snap, List<KnightState> alive, List<Job> jobs)
    {
        int unarmed = alive.Count(k => k.Weapon.Class == WeaponClass.None);
        int noAxe = alive.Count(k => !k.HasAxe);
        int noKnife = alive.Count(k => !k.HasKnife);
        int noShovel = alive.Count(k => !k.HasShovel);
        int noBow = alive.Count(k => !(k.Weapon.IsRanged || (k.Sidearm?.IsRanged ?? false)));
        double threat = Math.Min(3, state.Intel.Values.Sum(i => i.MaxSeenTogether * 0.2 + i.RaidsOnUs * 0.5));
        // Before the camp stands (a chest to keep things in, a fire), spears wait unless the enemy is actually at hand:
        // in the 0.5.0 live test the founders knapped weapons for ten minutes against thralls seen far off.
        if (state.CompletedStage < 0 && !ArmsFirst && HomeV is V3 hv && !snap.Sightings.Any(s => s.Stance == Stance.Unclean && s.Pos.HorizontalDistanceTo(hv) < 40))
            threat = Math.Min(threat, 0.5);
        if (ArmsFirst && state.CompletedStage < 1) threat = Math.Max(threat, 1); // a lesson from before: spears before bears

        void Want(GearSlot slot, int missing, double basePriority)
        {
            if (missing <= 0 || !equipment.BootstrapTargets.TryGetValue(slot, out var target)) return;
            // If someone could equip from the chest, tell them to go and fetch it.
            if (Have(snap.ChestStock, equipment.Preferences[slot]) > 0)
            {
                jobs.Add(new Job { Label = $"Arm ({slot})", Priority = basePriority + 1, Slots = missing,
                    Make = _ => new Order { Kind = OrderKind.Equip, Target = HomeV, Reason = $"take {slot} from the armoury" } });
                return;
            }
            var plan = CachedPlan(snap, target, Math.Min(missing, 3));
            if (plan == null) return; // no known way with our current crafts; the Order will not cheat
            AddPlanJobs(plan, basePriority, $"Make {slot}", jobs);
        }

        Want(GearSlot.Knife, noKnife, 5.5);          // a knife unlocks food (cattails, butchering) and fiber
        Want(GearSlot.Axe, noAxe, 5);               // an axe unlocks logs, which unlock the palisade
        Want(GearSlot.Weapon, unarmed, 4.5 + threat);
        Want(GearSlot.Shovel, Math.Min(1, noShovel), 3);
        if (state.Fields.Count > 0 && !alive.Any(k => k.HasHoe)) Want(GearSlot.Hoe, 1, 4);
        if (alive.Count >= 3) Want(GearSlot.Bow, Math.Max(0, alive.Count / 3 - (alive.Count - noBow)), 3 + threat * 0.5);
        int arrows = Have(snap.Stockpile, equipment.Preferences[GearSlot.Ammo]);
        if (alive.Count - noBow > 0 && arrows < 10 * (alive.Count - noBow)) Want(GearSlot.Ammo, 4, 3 + threat * 0.5);
    }

    /// <summary>For /holyorder jobs: what the next castle stage is waiting on, from the last think.</summary>
    public string StageWhy { get; private set; } = "";
    private string LastPlacementWhy = "";

    private void PlanConstruction(WorldSnapshot snap, List<Job> jobs)
    {
        StageWhy = "not planned (no home, no layout, or stage gated)";
        if (state.Home == null || state.Layout.Count == 0) return;
        if (state.CompletedStage >= 3) { PlanRepairs(snap, jobs); PlanCellar(snap, jobs); }
        int next = state.CompletedStage + 1;
        if (next >= state.Layout.Count) return;

        // The concentric ring is a luxury of large, threatened Orders. Skip it otherwise (it stays available later).
        if (next == 7 && state.Knights.Count < 14 && D.FortifyUrgency < 2) return;

        var stage = state.Layout[next];
        // The stores are their own goal, not a gate on the camp (research 12-09: players carry everything for the first
        // days, eat from the pack, stack firewood and sticks on the ground, and make the reed chest when they reach a
        // reed bed. bench08130-0.8.135: the camp sat at a third built, its barracks waiting on a basket whose reeds
        // never came). The camp's chest is planned on its own until it stands, above the rest of the camp, and the
        // stage is done without it; the Order pools what it carries meanwhile (CampPoolRange).
        var placements = stage.Placements;
        string storesWhy = "";
        if (!snap.HomeChestExists && state.Layout[0].Placements.FirstOrDefault(p => p.Material == Material.Chest) is Placement campChest)
        {
            if (!ReferenceEquals(storesFor, campChest)) { storesFor = campChest; storesList = new List<Placement> { campChest }; }
            LastPlacementWhy = "";
            PlanPlacements(storesList!, "stores", Math.Max(12, 6 * D.FortifyUrgency) + 0.5, snap, jobs, label: "Build Camp: the stores");
            storesWhy = LastPlacementWhy;
            if (next == 0)
            {
                if (!ReferenceEquals(campRestOf, stage.Placements)) { campRestOf = stage.Placements; campRest = stage.Placements.Where(p => !ReferenceEquals(p, campChest)).ToList(); }
                placements = campRest!;
            }
        }
        double threat = state.Intel.Values.Count(i => snap.TotalDays - i.LastSeenDays < 3);
        double pri = next switch { 0 => 6, 1 => 4 + threat, 2 => 3.5 + threat * 0.5, 3 => 3.2, 4 => 3 + threat * 0.7, 5 => 2.5 + threat, 6 => 2.2, _ => 2 } * D.FortifyUrgency;
        // The first camp is the Order's life at the start, however the fighting has gone (bench08111: with only 2 dead the
        // urgency stayed at 1, Build Camp ranked 9 and sat at 28/301 for 30 min). At least 12: above the calls (7.8) and the larder (9). The jobs around it
        // (store keepers 18.4, bring food 18.5) were set against 18.
        if (next == 0) pri = Math.Max(pri, 12);
        LastPlacementWhy = "";
        bool more = PlanPlacements(placements, stage.Name, pri, snap, jobs, label: $"Build {stage.Name}");
        StageWhy = $"{stage.Name} (pri {pri:0.0}): {(LastPlacementWhy.Length > 0 ? LastPlacementWhy : more ? "?" : "done")}"
                   + (storesWhy.Length > 0 ? $"\n  stores (no chest yet): {storesWhy}" : "")
                   + (ChestHunt(snap) is { Length: > 0 } ch ? "\n  " + ch : "");
        if (!more)
        {
            state.CompletedStage = next;
            D.Note(next switch
            {
                1 => "The ringwork is dug and palisaded. We are a castle now, if a humble one.",
                2 => "The motte is raised from the ditch's spoil and a tower crowns it. Motte and bailey.",
                4 => "Stone rings the motte top: a shell keep.",
                5 => "The palisade gives way to stone. The gatehouse towers stand.",
                7 => "A second ring of walls. Any foe must now breach twice.",
                _ => $"The {stage.Name} is complete."
            });
        }
    }

    /// <summary>Remembered spots of a kind that haven't failed us much (for siting the camp by its makings).</summary>
    /// <summary>Game days a camp may wait with no chest and no reed or clay spot within reach before it moves.</summary>
    public double ChestMoveDays { get; set; } = 0.6;
    /// <summary>A known spot counts as within reach of the camp inside this many blocks.</summary>
    public double ChestMaterialReach { get; set; } = 64;
    /// <summary>How many times a young camp may move for its chest's makings.</summary>
    public int MaxChestMoves { get; set; } = 3;

    /// <summary>
    /// The camp's chest needs reeds (a basket) or clay (a fired vessel), and a new Order has no other way to a chest. If
    /// none of either is known within reach of the camp after ChestMoveDays, but a spot is known further off (a Ranger
    /// found it), the camp moves there: the site is given up and the band shelters by the spot and founds beside it, as
    /// a player whose spawn has no reeds or clay walks to where there are (bench08148-08153: the site had none the men
    /// could reach, Rangers reported the only clay on a rise nobody could climb to, and no bench ever got a chest).
    /// </summary>
    private void MoveForChest(WorldSnapshot snap)
    {
        if (state.Home is not BlockPos3 home || state.CompletedStage >= 0 || snap.HomeChestExists || state.ChestMoves >= MaxChestMoves) return;
        if (state.HomeSinceDays < 0) { state.HomeSinceDays = snap.TotalDays; return; } // older save: start the clock now
        if (snap.TotalDays - state.HomeSinceDays < ChestMoveDays) return;
        // A chest in hand needs no reeds or clay: it only wants setting down (testkit08158: the camp moved with the kit basket in a pack).
        if (snap.Stockpile != null && materials?.OptionsFor(Material.Chest)?.Any(o => Have(snap.Stockpile, new List<string> { o.MatchKey }) >= o.Quantity) == true) return;
        bool Usable(ResourceMemory r) => (r.Kind == "reeds" || r.Kind == "clay") && r.Failures < 3 && r.Note != NoWayNote;
        if (state.Resources.Any(r => Usable(r) && r.Pos.Center.HorizontalDistanceTo(home.Center) < ChestMaterialReach)) return;
        var to = state.Resources.Where(r => Usable(r) && r.Pos.Center.HorizontalDistanceTo(home.Center) < 500
                                            && !InDanger(r.Pos.Center, snap)
                                            && !state.Lairs.Any(l => l.HorizontalDistanceTo(r.Pos.Center) < LairKeepAway)
                                            && !state.AbandonedSites.Any(a => a.Center.HorizontalDistanceTo(r.Pos.Center) < 32))
            .OrderBy(r => r.Pos.Center.HorizontalDistanceTo(home.Center) * (r.Kind == "reeds" ? 1 : 1.3)) // reeds: a basket by hand, no kiln
            .FirstOrDefault();
        if (to == null) return;
        state.AbandonedSites.Add(home);
        state.Home = null; state.Layout = new(); state.Fields = new();
        state.Shelter = to.Pos; state.ShelterKind = "open"; state.BandAt = to.Pos.Center;
        state.ChestMoves++;
        finishedLists.Clear(); emptySurveys = 0; staleUntil.Clear(); pursuedSince.Clear(); itemFor.Clear(); planEpoch++;
        D.Note($"No {(to.Kind == "reeds" ? "reeds" : "clay")} for a chest within reach of the camp at {home}. We move to the {(to.Kind == "reeds" ? "reed bed" : "clay bank")} at {to.Pos} and make camp beside it.");
    }

    private List<V3> KnownSpots(string kind) => state.Resources.Where(r => KindIs(r.Kind, kind) && r.Failures < 3).Select(r => r.Pos.Center).ToList();

    private Placement? storesFor;
    private List<Placement>? storesList, campRest, campRestOf;
    private List<Placement>? cellarChest;

    /// <summary>
    /// The cellar dug beside the hall (CastlePlanner.Cellar) gets its chest once the hole is there: the chest spot was
    /// one of the dug cells, so it is handed back once and the chest planned on it. A storage vessel or crock is what
    /// a player keeps food in down there; which container it is falls to the stock (Chest options).
    /// </summary>
    private void PlanCellar(WorldSnapshot snap, List<Job> jobs)
    {
        if (state.CompletedStage < 3 || state.Layout.Count <= 3) return;
        var spot = state.Layout[3].Placements.FirstOrDefault(p => p.Material == Material.Ditch && p.Tag == CastlePlanner.CellarChestTag);
        if (spot == null) return; // a layout from before 0.8.139: no cellar
        if (!state.CellarChestPlanned)
        {
            state.Placed.Remove(FactionState.Key(spot.Pos));
            state.CellarChestPlanned = true;
        }
        cellarChest ??= new List<Placement> { new(spot.Pos, Material.Chest, 3) { Tag = CastlePlanner.CellarTag } };
        PlanPlacements(cellarChest, "cellar", 2.4, snap, jobs, label: "Build Hall: the cellar's stores");

        // The door. A 1.22 room only counts when it is closed, and only a solid plank door closes one (a crude door
        // doesn't), so an open cellar keeps food no better than the yard. Nothing else waits on it: the door is made
        // when the Order can (planks need a saw) and hung on the doorway, which is handed back once for it.
        var doorway = state.Layout[3].Placements.FirstOrDefault(p => p.Material == Material.Ditch && p.Tag == CastlePlanner.CellarDoorTag);
        if (doorway == null || !state.Placed.Contains(FactionState.Key(doorway.Pos)) && !state.CellarDoorPlanned) return; // not dug yet
        if (materials.ItemFor(Material.Door) is not (string doorKey, int doorQty)) return; // this server has no door
        if (!state.CellarDoorPlanned)
        {
            state.Placed.Remove(FactionState.Key(doorway.Pos));
            state.CellarDoorPlanned = true;
        }
        if (state.Placed.Contains(FactionState.Key(doorway.Pos))) return; // hung
        if (CountMatching(snap.Stockpile, doorKey) >= doorQty)
        {
            cellarDoor ??= new List<Placement> { new(doorway.Pos, Material.Door, 3) { Tag = CastlePlanner.CellarTag } };
            PlanPlacements(cellarDoor, "cellar door", 2.3, snap, jobs, label: "Build Hall: the cellar's door");
        }
        else if (CachedPlan(snap, doorKey, doorQty) is { } plan) AddPlanJobs(plan, 1.6, "Make a door for the cellar", jobs);
    }
    private List<Placement>? cellarDoor;

    /// <summary>
    /// Shared by castle stages, village houses and counter-castles. Adds dig jobs (needs a shovel, yields earth),
    /// build jobs for what the stockpile can cover, and gathering plans for the rest. Returns false if nothing is left.
    /// </summary>
    private bool PlanPlacements(List<Placement> placements, string name, double pri, WorldSnapshot snap, List<Job> jobs, string label,
        Dictionary<string, int>? stockFrom = null)
    {
        // A finished building stays finished until a block of it is reported destroyed (the 0.8.0 live run spent
        // 80-170 ms a think re-checking 27 finished cottages block by block).
        if (finishedLists.Contains(placements)) return false;
        var have = stockFrom ?? snap.Stockpile;
        var todo = placements.Where(p => !state.Placed.Contains(FactionState.Key(p.Pos))).ToList();
        foreach (var p in todo.Where(p => !MaterialRules.IsDig(p.Material) && ItemFor(p) == null))
            state.Placed.Add(FactionState.Key(p.Pos)); // openings (doors in v0.1), and things this server has no item for
        todo.RemoveAll(p => state.Placed.Contains(FactionState.Key(p.Pos)));
        if (todo.Count == 0) { finishedLists.Add(placements); return false; }

        // Dig first: the ditch comes before the bank and the motte is made of its spoil.
        var digs = todo.Where(p => MaterialRules.IsDig(p.Material)).OrderByDescending(p => p.Pos.Y).ToList();
        if (digs.Count > 0)
        {
            // No shovel in the whole band yet: soil and gravel come up by hand, slowly, as a player's would
            // (local 0.8.8: Build Camp: dig sat ten minutes behind a shovel nobody could knap for want of flint).
            foreach (var chunk in digs.Chunk(8).Take(4)) // smaller lists, more men at once
            {
                var list = chunk.ToList();
                // bench08105: "dig 0/11" for 30 min while building went on. Only shovel holders could dig once any man had one
                // (the founding kit deals one to a serf, who is usually busy at his trade), and only with 3 free slots.
                // Now anyone with room digs (by hand if need be, slowly), and the dig goes just ahead of the build at equal priority.
                jobs.Add(new Job { Label = $"{label}: dig", Priority = pri + 0.05, PracticeKey = "dig", Where = list[0].Pos.Center,
                    Affinity = t => 0.5 + t.Diligence * 0.6,
                    CanDo = k => (list[0].Material == Material.Breach ? k.HasPickaxe || k.HasAxe : true) && k.FreeSlots > 0,
                    Make = _ => new Order { Kind = OrderKind.Build, Placements = list, Target = list[0].Pos.Center, Reason = list[0].Material == Material.Breach ? $"breach the {name}" : $"dig the ditch of the {name}" } });
            }
            if (!snap.Knights.Any(k => k.HasShovel)) Wanted(GearSlot.Shovel, pri + 0.5, snap, jobs);
        }

        var need = new Dictionary<string, int>();
        foreach (var p in todo.Where(p => !MaterialRules.IsDig(p.Material)))
            if (ItemFor(p) is (string key, int q)) need[key] = (need.TryGetValue(key, out int v) ? v : 0) + q;

        var stock = new Dictionary<string, int>(have);
        var buildable = todo.Where(p => !MaterialRules.IsDig(p.Material)).OrderBy(p => p.Pos.Y)
            .Where(p => ItemFor(p) is (string key, int q) && TakeVirtual(stock, key, q)).ToList();
        if (buildable.Count > 0)
        {
            int crews = Math.Clamp(buildable.Count / 12 + 1, 1, 4);
            foreach (var chunk in buildable.Chunk(Math.Max(1, buildable.Count / crews)))
            {
                var list = chunk.ToList();
                bool road = list.Any(p => p.Material == Material.Road);
                jobs.Add(new Job { Label = label, Priority = pri, PracticeKey = "build", Where = list[0].Pos.Center,
                    Affinity = t => 0.5 + t.Diligence * 0.5 + t.Piety * 0.2,
                    CanDo = road ? k => k.HasShovel : null, // the turf is cut before the road is laid
                    Make = _ => new Order { Kind = OrderKind.Build, Placements = list, Target = list[0].Pos.Center, Reason = $"raise the {name}" } });
            }
        }

        // The chest first: until the Order has somewhere to keep things, every hand goes to the one chest, not to
        // the timber of a dormitory for twenty (live 0.8.x: twenty minutes of gathering for everything, no chest).
        // (If no way to the chest is known yet, everything the stage needs is gathered as before.)
        if (todo.FirstOrDefault(p => p.Material == Material.Chest) is Placement firstChest && !snap.HomeChestExists && ItemFor(firstChest) is (string ck, int cq)
            && (CountMatching(have, ck) >= cq || !IsStale(ck) && CachedPlan(snap, ck, cq, have) != null))
        {
            // The chest goes first, but the rest is not left waiting on it (bench08109: camp stuck at 36/327 for 40 min,
            // 4 men on the chest's materials and the rest on patrol "nothing better to do"): its materials rank lower.
            var rest = need.Where(kv => kv.Key != ck).ToList();
            need = new Dictionary<string, int> { [ck] = cq };
            foreach (var (key, qty) in rest)
            {
                int missing = qty - CountMatching(have, key);
                if (missing <= 0) continue;
                var plan = CachedPlan(snap, key, Math.Min(missing, 32), have);
                if (plan != null) AddPlanJobs(plan, pri - 0.6, $"Materials for {name}", jobs);
            }
        }
        bool chestFirst = need.Count == 1 && todo.Any(p => p.Material == Material.Chest) && !snap.HomeChestExists;
        var why = new List<string>();
        foreach (var (key, qty) in need)
        {
            int missing = qty - CountMatching(have, key);
            if (missing <= 0) continue;
            var plan = CachedPlan(snap, key, Math.Min(missing, 32), have);
            if (plan != null) AddPlanJobs(plan, pri - 0.3, $"Materials for {name}", jobs);
            why.Add($"{key} {CountMatching(have, key)}/{qty}{(plan == null ? " NO PLAN" : "")}");
        }
        LastPlacementWhy = $"{todo.Count} to do, {digs.Count} digs, {buildable.Count} buildable from stock{(chestFirst ? ", chest first (only its material pursued)" : "")}"
            + (why.Count == 0 ? "" : "; short: " + string.Join(", ", why.Take(8)) + (why.Count > 8 ? $" (+{why.Count - 8} more)" : ""));
        return true;
    }

    private void Wanted(GearSlot slot, double pri, WorldSnapshot snap, List<Job> jobs)
    {
        if (!equipment.BootstrapTargets.TryGetValue(slot, out var target)) return;
        var plan = CachedPlan(snap, target, 1);
        if (plan != null) AddPlanJobs(plan, pri, $"Make {slot}", jobs);
    }

    private void PlanRepairs(WorldSnapshot snap, List<Job> jobs)
    {
        // Counter-castles on contested ground, one at a time.
        foreach (var op in state.Outposts)
            if (PlanPlacements(op.Layout.Placements, $"counter-castle at {op.Name}", 2.5, snap, jobs, $"Build counter-castle {op.Name}")) break;
    }

    /// <summary>
    /// Demesne plots are worked as week-work on the three-field rotation (one plot fallow each year).
    /// When crops are ripe the whole community turns out to reap (boon work). Serfs work their own strips on their own days.
    /// </summary>
    private void PlanFarming(WorldSnapshot snap, List<KnightState> alive, double food, List<Job> jobs)
    {
        if (state.Fields.Count == 0 || state.Home == null) return;
        int seeds = Have(snap.Stockpile, new List<string> { EquipmentPolicy.SeedPattern });
        bool canTill = alive.Any(k => k.HasHoe) && snap.FieldsUntilled > 0;
        // Only in sowing weather: seed sown into the frost, or too late to ripen before it, dies (and is lost).
        bool canSow = seeds > 0 && snap.FieldsEmpty > 0 && (snap.SowableSeeds ?? seeds) > 0;
        bool canFeed = snap.FieldsHungry > 0 && Have(snap.Stockpile, equipment.FertilizerPatterns) > 0;
        bool canReap = snap.FieldsRipe > 0;
        // Fields wear out: every crop eats one nutrient (N, P or K) and fallow only slowly gives it back. Keep a little
        // fertiliser in store (bone meal from the butchering's bones, compost from rotten food); the farmer spreads it
        // where a cell runs low, and sows each cell with the crop whose nutrient is richest there (crop rotation).
        if (snap.FieldsHungry > 0 && Have(snap.Stockpile, equipment.FertilizerPatterns) < equipment.FertilizerStock)
        {
            var fert = equipment.FertilizerPatterns.Select(f => CachedPlan(snap, f, 8)).FirstOrDefault(pl => pl != null);
            if (fert != null) AddPlanJobs(fert, 1.8, "Fertiliser for the fields", jobs);
        }
        if (!canTill && !canSow && !canReap && !canFeed) return;
        double days = food / Math.Max(1, equipment.SatietyPerKnightPerDay * alive.Count);
        foreach (var plot in state.Fields)
        {
            bool fallow = plot.IsFallow(currentYear);
            if (fallow && !canReap && !canFeed) continue;
            string label = canReap && snap.FieldsRipe >= 8 && plot.Demesne ? "Farm: boon harvest of the demesne"
                         : plot.Demesne ? "Farm: demesne" : "Farm: own strips";
            double pri = label.Contains("boon") ? 7 : canReap ? 5.5 : days < 4 ? 4.5 : 3;
            var placements = plot.Cells.Select(c => new Placement(c, Material.Floor, -1)).ToList();
            var center = plot.Cells[plot.Cells.Count / 2].Center;
            jobs.Add(new Job { Label = label, Priority = pri, Slots = label.Contains("boon") ? 4 : 1, PracticeKey = "farm", Where = center,
                Affinity = t => 0.6 + t.Diligence * 0.6,
                CanDo = k => k.FreeSlots > 1 && (canReap || canSow || canFeed || k.HasHoe),
                Make = _ => new Order { Kind = OrderKind.Farm, Placements = placements, Target = center,
                    ResourceKind = fallow ? "fallow" : "sow", Reason = fallow ? $"reap the {plot.Name}, then let it lie fallow" : $"work the {plot.Name}" } });
        }
    }

    private void PlanVillage(WorldSnapshot snap, List<Job> jobs)
    {
        if (state.Home == null || lastTerrain == null) return;
        int serfs = state.Knights.Values.Count(k => k.Estate == Estate.Serf && k.Adult);
        // Before the ringwork, cottages only for serfs who came with the founders (they need roofs from the start).
        if (state.CompletedStage < 1 && serfs == 0) return;
        // Not before the camp itself stands: its builders and materials come first (bench08102: 12 men on cottages at 46/310).
        if (state.CompletedStage < 0) return;
        int commonCouples = state.Knights.Values.Count(k => !k.Female && k.SpouseId != null && !k.Estate.IsLord());
        // A cottage per household, one spare for the next wedding, and room for unmarried serfs: the village grows
        // with the Order, without a cap. Houses go up one at a time, so growth is limited by the builders and materials.
        int wanted = Math.Max(2, Math.Max(commonCouples + 1, (serfs + 1) / 2));
        while (state.Village.Count(h => !h.Name.EndsWith(" hall")) < wanted) // guild halls stand in the village but house no one
        {
            var cottage = CastlePlanner.Cottage(state.Village.Count, state.Home.Value, lastTerrain.GroundY, state.GateDirection, state.Knights.Count);
            state.Village.Add(cottage);
            state.Fields.Add(CastlePlanner.Strip(cottage, lastTerrain.GroundY));
        }
        // One house at a time for a small village; a big founding band raises two at once.
        int atOnce = serfs >= 16 ? 2 : 1;
        foreach (var house in state.Village)
            if (PlanPlacements(house.Placements, house.Name, 2.8, snap, jobs, $"Build {house.Name}") && --atOnce <= 0) break;
    }

    private List<string> HoldingsWithoutLord()
    {
        var holdings = new List<string>();
        var lords = state.Knights.Values.Where(k => k.Title != null).Select(k => k.Title!).ToHashSet();
        int builtHouses = state.Village.Count(h => h.Placements.All(p => state.Placed.Contains(FactionState.Key(p.Pos))));
        if (builtHouses >= 2 && !lords.Contains("Lord of " + state.VillageName)) holdings.Add(state.VillageName);
        for (int i = 0; i < state.Outposts.Count; i++)
        {
            if (string.IsNullOrEmpty(state.Outposts[i].Name)) state.Outposts[i].Name = new[] { "the Eastern March", "the Western March", "the Northern Watch", "the Southern Reach" }[i % 4];
            if (!lords.Contains("Lord of " + state.Outposts[i].Name)) holdings.Add(state.Outposts[i].Name);
        }
        return holdings;
    }

    private void PlanMilitary(WorldSnapshot snap, List<KnightState> alive, List<Job> jobs)
    {
        // Patrol when enemies were seen lately.
        bool recentThreat = state.Intel.Values.Any(i => snap.TotalDays - i.LastSeenDays < 2);
        if (state.Home != null && (recentThreat || alive.Count >= 4))
            jobs.Add(new Job { Label = "Patrol", Priority = recentThreat ? 4 : 1.5, Slots = recentThreat ? 2 : 1, PracticeKey = "patrol",
                Affinity = t => 0.4 + t.Discipline * 0.6 + t.Zeal * 0.3,
                Make = _ => PatrolOrder(recentThreat ? "ride the bounds" : "walk the walls", mounted: recentThreat) });

        // Crusade: take the fight to a known enemy home when we're strong and our own home is safe.
        if (state.CompletedStage < 3 || alive.Count < 5 || snap.TotalDays - state.LastCrusadeDays < 4) return;
        var target = state.Intel.Values
            .Where(i => i.Sightings >= 3 && snap.TotalDays - i.LastSeenDays < 10)
            .OrderByDescending(i => (D.IsHated(i.Group) ? 10 : 0) + (i.Group.StartsWith("rebels of") || i.Group == "risen serfs" ? 12 : 0) + i.RaidsOnUs * 2 + i.MaxSeenTogether)
            .FirstOrDefault();
        if (target == null) return;
        int armed = alive.Count(k => k.Weapon.Class != WeaponClass.None && k.HealthFraction > 0.8);
        double ourStrength = alive.Where(k => k.Weapon.Class != WeaponClass.None).Sum(BattleCommander.KnightStrength);
        double estEnemy = target.MaxSeenTogether * 15 * 2 * D.ThreatOf(target.Group); // 15hp * ~2dps per head, scaled by what we learned
        double ratio = Math.Sqrt(ourStrength / Math.Max(1, estEnemy));
        if (armed < 4 || ratio < D.EngageRatioVs(target.Group) * 1.2) return;

        // The council debates it first. Refused: they ask again in a day or so.
        string foe = target.Group; double odds = ratio;
        if (!CouncilAgrees($"war against the {foe}", c => CrusadeLean(c, foe, odds), snap.TotalDays)) { state.LastCrusadeDays = snap.TotalDays - 3; return; }
        state.LastCrusadeDays = snap.TotalDays;
        if (TryStartSiege(target, ratio, snap.TotalDays)) return; // behind walls: a siege, not a march
        var marshalName = state.Knights.Values.FirstOrDefault(p => p.Office == Office.Marshal)?.Styled ?? "the Grand Master";
        D.Note(D.IsHated(target.Group)
            ? $"Crusade! The {target.Group} defile the land. {marshalName} leads the host. Odds by our reckoning: {ratio:0.00}."
            : $"The Grand Master proclaims a crusade against the {target.Group}, led by {marshalName}. Odds by our reckoning: {ratio:0.00}.");
        // The castle-guard and the Steward stay home; the rest of the fighting men ride.
        var keepers = state.Fiefs.Select(f => FiefKeeper(f.Name)).Where(x => x != null).Select(x => x!.Value).ToHashSet();
        var host = alive.Where(k => k.Weapon.Class != WeaponClass.None && k.HealthFraction > 0.8 && !guardRoster.Contains(k.EntityId) && !keepers.Contains(k.EntityId)
                                    && state.Knights.TryGetValue(k.EntityId, out var hp) && hp.IsFighter && hp.Office != Office.Steward)
            .OrderByDescending(k => k.ArmorCoverage).ToList();
        // Across water the host goes by ship, as many as the ships carry.
        var ship = Unreachable(target.LastSeen) ? snap.Boats.FirstOrDefault(b => !b.UnderConstruction && b.Occupied == 0) : null;
        if (Unreachable(target.LastSeen) && ship == null) { D.Note($"The {target.Group} lie beyond water we cannot cross. We need ships."); return; }
        if (ship != null) host = host.Take(Math.Max(1, ship.Seats)).ToList();
        foreach (var k in host)
            jobs.Add(new Job { Label = $"Crusade vs {target.Group}", Priority = 8, Slots = 1,
                CanDo = kk => kk.EntityId == k.EntityId,
                Make = _ => ship != null
                    ? new Order { Kind = OrderKind.Sail, BoatId = ship.EntityId, Target = target.LastSeen, Waypoints = new() { target.LastSeen }, Reason = $"crusade over the water against the {target.Group}", Priority = 8 }
                    : new Order { Kind = OrderKind.MoveTo, Target = target.LastSeen, Mounted = true, Reason = $"crusade against the {target.Group}", Priority = 8 } });
    }

    private void PlanScouting(WorldSnapshot snap, List<Job> jobs)
    {
        // Explore when we don't know where to get what we need, or rarely out of curiosity.
        bool lacking = !state.Resources.Any(r => r.Kind == "wood") || !state.Resources.Any(r => r.Kind is "stones" or "knapstone");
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
                    // Reeds or clay with no spot known, and home already searched without finding any: the Rangers look
                    // farther out; gatherers aren't sent round home again (testkit08159: four reed searches at Home).
                    if (kind is "reeds" or "clay" && !Known(kind) && HomeV is V3 hv1 && GuessTried(kind, hv1)) break;
                    // The camp's own materials are the one thing holding everything up: more hands on them (bench08102: 4 on fibre).
                    jobs.Add(new Job { Label = $"{label}: gather {kind}", Priority = pri, Slots = Math.Clamp(g.Quantity / 8, 1, state.CompletedStage < 0 && label.StartsWith("Materials for") ? 8 : 3),
                        PracticeKey = "gather:" + kind, Where = NearestKnown(kind),
                        Affinity = t => 0.5 + t.Diligence * 0.7,
                        CanDo = k => ToolOk(kind, k) && k.FreeSlots > 0,
                        Make = _ => new Order { Kind = OrderKind.Gather, ResourceKind = kind, Quantity = Math.Min(g.Quantity, 16), Target = GatherTarget(kind), Reason = label } });
                    break;
                case CraftStep c when !plan.OfType<GatherStep>().Any() && c == plan.OfType<CraftStep>().First():
                    var recipe = c.Recipe;
                    V3? craftAt = c.Recipe.Station != null && state.StationSpots.TryGetValue(c.Recipe.Station, out var sp0) ? sp0.Center : HomeV;
                    var toolLenders = thinkSnap == null || craftAt is not V3 ca ? new HashSet<string>()
                        : recipe.Inputs.Where(i => i.IsTool && thinkSnap.Knights.Any(o => o.Pos.HorizontalDistanceTo(ca) < 40
                              && o.Carried.Any(kv => kv.Value > 0 && recipes.Matches(i.MatchKey, kv.Key)))).Select(i => i.MatchKey).ToHashSet();
                    // A process waiting on its station (a kiln firing, a sealed barrel) can't take a second batch.
                    if (c.Recipe.Station != null && StationBusy(c.Recipe.Station)) break;
                    // The thing made in the label (testkit08161: "Hearth: craft" was on the board all run and nobody could tell it was the firewood).
                    jobs.Add(new Job { Label = $"{label}: {CraftVerb(c.Recipe.Method)} {Short(c.Recipe.OutputKey)}", Priority = pri + 0.2, Slots = 1, PracticeKey = "craft:" + c.Recipe.Method,
                        Affinity = t => 0.5 + t.Diligence * 0.5,
                        // Without a chest the crafter must carry the ingredients himself.
                        // Or, before the first chest, the men gathered at the camp hand him what he lacks (the 0.6.1 live
                        // test: no one man ever carried a whole recipe, so the camp was never begun).
                        // What he carries and what the men at the camp hold count together (stall0865: the top job on the
                        // board, "Materials for Camp: craft", went to nobody for 20 minutes: the tool was in one man's pack
                        // and the stuff at the camp, and neither half alone passed).
                        // With a chest: a tool the recipe needs must be in his own pack or in the chest (testkit08172:
                        // firewood "craft missing: *:*(tool) 0/1" x7, 30 minutes for the firepit, the 9 axes all out with
                        // the woodcutters; the crafter had none and no brother within 48 had one).
                        // ...or carried by a brother within 40 of where the work is done: the crafter borrows it (the mod
                        // lends within 48). Bench 0.8.175: with only own-pack-or-chest, the firewood job stood on the board 44
                        // times for 37 minutes, nobody passing it, while the axes were in packs at the camp.
                        // And the makings themselves (bench08176: firewood took 30 minutes, the crafters "log-* 0/1" with the
                        // axe in hand, the logs in woodcutters' packs out in the woods): in the chest, his pack, or a pack
                        // within 40 of the work (the mod has him fetch from that brother).
                        CanDo = k => chestExists ? recipe.Inputs.Where(i => i.IsTool).All(i =>
                                k.Carried.Any(kv => kv.Value > 0 && recipes.Matches(i.MatchKey, kv.Key))
                                || thinkSnap != null && thinkSnap.ChestStock.Any(kv => kv.Value > 0 && recipes.Matches(i.MatchKey, kv.Key))
                                || toolLenders.Contains(i.MatchKey))
                              && recipe.Inputs.Where(i => !i.IsTool).All(i => thinkSnap == null ||
                                k.Carried.Where(kv => recipes.Matches(i.MatchKey, kv.Key)).Sum(kv => kv.Value)
                                + thinkSnap.ChestStock.Where(kv => recipes.Matches(i.MatchKey, kv.Key)).Sum(kv => kv.Value)
                                + (craftAt is V3 ca2 ? thinkSnap.Knights.Where(o => o.EntityId != k.EntityId && o.Pos.HorizontalDistanceTo(ca2) < 40)
                                    .Sum(o => o.Carried.Where(kv => recipes.Matches(i.MatchKey, kv.Key)).Sum(kv => kv.Value)) : 0)
                                >= i.Quantity)
                            : recipe.Inputs.All(i =>
                        {
                            int own = k.Carried.Where(kv => recipes.Matches(i.MatchKey, kv.Key)).Sum(kv => kv.Value);
                            int pool = campPool.Where(kv => recipes.Matches(i.MatchKey, kv.Key)).Sum(kv => kv.Value);
                            bool atCamp = HomeV is V3 hv0 && k.Pos.HorizontalDistanceTo(hv0) < CampPoolRange;
                            return (atCamp ? pool : own + pool) >= (i.IsTool ? 1 : i.Quantity);
                        }),
                        Make = _ => new Order { Kind = OrderKind.Craft, RecipeId = c.Recipe.Id, ResourceKind = c.Recipe.Method, Quantity = Math.Min(c.Times, c.Recipe.MaxBatch),
                        Target = c.Recipe.Station != null && state.StationSpots.TryGetValue(c.Recipe.Station, out var sp) ? sp.Center : HomeV, Reason = label } });
                    if (!chestExists && HomeV is V3 camp) BringToCamp(camp, jobs);
                    break;
            }
        }
    }

    // ---------------------------------------------------------------- assignment

    private int currentDay;
    private double currentDayExact;

    private void GuardJobs(List<Job> jobs)
    {
        if (state.Home == null) return;
        foreach (var id in guardRoster)
        {
            long gid = id;
            jobs.Add(new Job { Label = "Castle guard", Priority = 6, Slots = 1, PracticeKey = "patrol",
                CanDo = k => k.EntityId == gid,
                Make = _ => PatrolOrder("castle-guard duty") });
        }
    }

    private void AssignJobs(ThinkResult result, List<KnightState> idle, List<Job> jobs, bool fallback = true)
    {
        // Merge duplicate jobs (same label) by priority, then greedy: highest (priority * fit) pair first.
        var open = jobs.GroupBy(j => j.Label).Select(g => g.OrderByDescending(j => j.Priority).First()).ToList();
        // Some job kinds legitimately appear multiple times (build chunks): keep those.
        open.AddRange(jobs.Where(j => j.Label.StartsWith("Build") || j.Label.StartsWith("Crusade") || j.Label == "Castle guard" || j.Label.StartsWith("Farm")).Except(open));
        var slots = open.ToDictionary(j => j, j => j.Slots);
        var remaining = new List<KnightState>(idle);
        var assignedTo = new Dictionary<Job, List<long>>();

        // Each man's fit for each job is worked out once (it was once per man per job per round: with a hundred
        // souls idle at dawn that alone could cost the server a second).
        var baseScore = new Dictionary<long, double[]>();
        foreach (var k in remaining)
        {
            var row = new double[open.Count];
            var traits = Traits(k);
            var prof = state.Knights[k.EntityId];
            bool light = !prof.Adult || Knights.Family.Confined(prof, currentDayExact, Families);
            bool cleric = prof.Clergy != ClergyRank.None;
            for (int ji = 0; ji < open.Count; ji++)
            {
                var j = open[ji];
                row[ji] = double.NaN;
                if (j.CanDo != null && !j.CanDo(k)) continue;
                if (light && !Knights.Family.ChildWork(j.Label)) continue;
                // Children and women near their time keep within call of home (bench08154: two children gathering at a
                // reed pond out of sight of the camp were killed by goblins).
                if (light && j.Where is V3 cw && HomeV is V3 ch && cw.HorizontalDistanceTo(ch) > 40) continue;
                // Clergy don't bear arms; they work, craft and keep the hours.
                if (cleric && (j.Label.StartsWith("Patrol") || j.Label.StartsWith("Crusade") || j.Label.StartsWith("Siege") || j.Label.StartsWith("Ride")
                               || j.Label.StartsWith("Guard") || j.Label == "Castle guard" || j.Label.StartsWith("Hunt") || j.Label.StartsWith("Scout"))) continue;
                // Ladies keep to the camp (Bill 12-09): no arms, no ranging, no work more than 40 blocks out.
                if (prof.IsLady && (j.Label.StartsWith("Patrol") || j.Label.StartsWith("Crusade") || j.Label.StartsWith("Siege") || j.Label.StartsWith("Ride")
                                    || j.Label.StartsWith("Guard") || j.Label == "Castle guard" || j.Label.StartsWith("Hunt") || j.Label.StartsWith("Scout")
                                    || j.Label.StartsWith("Answer the call") || j.Label.StartsWith("Night watch") || j.Label.StartsWith("Rangers")
                                    || j.Where is V3 lw && HomeV is V3 lh && lw.HorizontalDistanceTo(lh) > 40)) continue;
                // Each household works its own land; war and the Grand Master's summons reach everyone.
                if (j.Fief != prof.Seat && !(j.Label.StartsWith("Crusade") || j.Label.StartsWith("Siege") || j.Label.StartsWith("Answer the call"))) continue;
                // On strike: no bread, no work (they still forage and hunt for themselves).
                if (TownExempt(prof, j)) continue;
                if (prof.Estate == Estate.Serf && state.StrikeUntilDays > currentDayExact && Society.IsLabour(j.Label) && !j.Label.StartsWith("Forage") && !j.Label.Contains("food")) continue;
                // Rangers range (Bill): the camp's labour is not theirs (bench0868: all five Rangers sat within 80 of home on
                // "gather fiber", because camp jobs outrank prospecting). They take Ranger work, hunting, scouting,
                // meals, the fire, the tavern and their own errands; nothing else.
                if (prof.Ranger && !RangerWork(j.Label)) continue;
                // Out on the march he eats and sits by his own fire: walking home for the midday meal and the evening fire
                // held bench0875's Rangers within 50 of camp.
                if (prof.Ranger && (j.Label == "The midday meal" || j.Label == "Evening by the fire") && HomeV is V3 rh && k.Pos.HorizontalDistanceTo(rh) > 70) continue;
                // He failed at this a moment ago: he leaves it a while.
                if (BackingOff(k.EntityId, j.Label)) continue;
                // What his cult forbids him, he will not do (a worshipper of the Murmur does not burn it).
                double cult = CultFactor(k.EntityId, j.Label);
                if (cult <= 0) continue;
                double practice = 1 + Math.Min(0.3, prof.PracticeIn(j.PracticeKey) * 0.01);
                double dist = j.Where is V3 w ? k.Pos.HorizontalDistanceTo(w) : 0;
                double noise = 0.9 + rng.NextDouble() * 0.2; // brothers are not identical machines
                double office = Society.OfficeAffinity(prof.Office, j.Label);
                row[ji] = j.Priority * j.Affinity(traits) * EstateWorkAffinity(prof, j) * GangFactor(prof, j) * Society.WeekWorkFactor(prof.Estate, currentDay, j.Label)
                          * office * practice * GuildFactor(prof, j) * FailureFactor(j.Label) * HonourFactor(prof, j.Label) * cult * noise * MindFactor(prof, j) - dist / 80.0;
            }
            baseScore[k.EntityId] = row;
        }

        // Greedy, best (man, job) pair first, as before, but with a heap instead of rescanning every man and job after
        // each assignment (that was men x men x jobs: 0.7 s a think at a thousand souls). A pair's key is an upper
        // bound of its score (the crew factor is at most 1.15, and 0.8 for a negative score); when it comes up, its
        // real score with the crew as it stands now is worked out, and it is taken if nothing left can beat it.
        var heap = new PriorityQueue<(int K, int J), double>();
        var byIndex = remaining.ToArray();
        var taken = new bool[byIndex.Length];
        for (int ki = 0; ki < byIndex.Length; ki++)
        {
            var row = baseScore[byIndex[ki].EntityId];
            for (int ji = 0; ji < open.Count; ji++)
                if (!double.IsNaN(row[ji])) heap.Enqueue((ki, ji), -(row[ji] >= 0 ? row[ji] * 1.15 : row[ji] * 0.8));
        }
        var tries = new Dictionary<(int, int), int>();
        while (heap.TryDequeue(out var e, out var negKey))
        {
            var j = open[e.J];
            if (taken[e.K] || slots[j] <= 0) continue;
            var k = byIndex[e.K];
            var prof = state.Knights[k.EntityId];
            double score = baseScore[k.EntityId][e.J];
            // Friends like to work together; men who hate each other don't.
            if (assignedTo.TryGetValue(j, out var crew) && crew.Count > 0)
            {
                int bond = crew.Max(c => prof.BondWith(c)), worst = crew.Min(c => prof.BondWith(c));
                score *= worst <= Social.Grudge ? 0.8 : bond >= Social.Friend ? 1.15 : 1;
            }
            bool beatsRest = !heap.TryPeek(out _, out var nextNeg) || score >= -nextNeg - 1e-9;
            int n = tries.GetValueOrDefault(e);
            if (!beatsRest && n < 3) { tries[e] = n + 1; heap.Enqueue(e, -score); continue; }
            var made = j.Make(k);
            // A job with no fixed place (roots to roast, the larder) gets its spot when made: a child or a woman near her
            // time is not sent past 40 from home by it (testkit08168: children on "roots to roast" 115-159 out; one of
            // them, back on "Rest: a child at home", rested where she stood, 159 out).
            if ((!prof.Adult || prof.IsLady || Knights.Family.Confined(prof, currentDayExact, Families)) && made.Target is V3 mt && HomeV is V3 mh
                && j.Where == null && made.Kind is OrderKind.Gather or OrderKind.Scout or OrderKind.MoveTo && mt.HorizontalDistanceTo(mh) > 40)
                made = new Order { Kind = made.Kind, Target = mh + (mt - mh).HorizontalNormalized() * 30, ResourceKind = made.ResourceKind, Quantity = made.Quantity,
                                   RecipeId = made.RecipeId, TargetEntityId = made.TargetEntityId, Reason = made.Reason, Priority = made.Priority };
            Assign(result, k.EntityId, made);
            jobOf[k.EntityId] = j.Label;
            if (j.PracticeKey.Length > 0) lastWorkKey[k.EntityId] = Minds.Key(j.PracticeKey);
            if (!assignedTo.TryGetValue(j, out var cr)) assignedTo[j] = cr = new List<long>();
            cr.Add(k.EntityId);
            slots[j]--;
            taken[e.K] = true;
        }
        remaining = byIndex.Where((_, i) => !taken[i]).ToList();

        if (fallback)
        foreach (var k in remaining)
            if (!current.ContainsKey(k.EntityId) || k.JobFinishedOrFailed)
            {
                var p = state.Knights[k.EntityId];
                if (state.Home != null && (!p.Adult || Knights.Family.Confined(p, currentDayExact, Families)))
                    Assign(result, k.EntityId, new Order { Kind = OrderKind.Rest, Target = SeatOf(p), Reason = p.Adult ? "near her time" : "a child at home" });
                else
                    Assign(result, k.EntityId, state.Home != null ? (MindsEnabled ? OwnTime(k, p) : PatrolOrder("nothing better to do", center: SeatOf(p))) : new Order { Kind = OrderKind.Idle, Reason = "awaiting orders" });
            }
    }

    /// <summary>Serfs whose flight from a fight keeps failing: count, and until when (days) they are left to their work.</summary>
    private readonly Dictionary<long, (int Fails, double Until)> fleeBarred = new();

    /// <summary>Told to leave the fight; any job given out later this think replaces it.</summary>
    private static Order StandDown() => new Order { Kind = OrderKind.Idle, Reason = "stands down from the fight" };

    /// <summary>How near a known lair work is never sent (a dragon at rest burned a man 13 from it).</summary>
    private const double LairWorkKeepAway = 80;

    internal Order? AssignForTest(long id, Order o) { var r = new ThinkResult(); Assign(r, id, o, force: true); return r.Orders.TryGetValue(id, out var x) ? x : null; }

    private void Assign(ThinkResult r, long id, Order o, bool force = false)
    {
        if (fleeingDragon.Contains(id) && o.Reason != "flee the dragon") return; // nothing else matters until he is clear
        // Work out in the country is never sent at a known dragon's lair: the spot is moved out to 90 from it
        // (testkit08171: Squire Reynald on "Scout: look for fiber" sent 30 from the red dragon's lair, walked straight
        // after no path, burned from 15 hp in one second, 13 from the idle dragon).
        if (o.Kind is OrderKind.Gather or OrderKind.Scout or OrderKind.Explore && o.Target is V3 lt && state.Lairs.Count > 0
            && state.Lairs.Where(l => l.HorizontalDistanceTo(lt) < LairWorkKeepAway).OrderBy(l => l.HorizontalDistanceTo(lt)).Cast<V3?>().FirstOrDefault() is V3 lair)
        {
            var from = HomeV ?? (posOf.TryGetValue(id, out var me) ? me : lt);
            var dir = (lt - lair).HorizontalNormalized();
            if (double.IsNaN(dir.X) || dir.HorizontalLength < 0.5) dir = (from - lair).HorizontalNormalized();
            if (double.IsNaN(dir.X) || dir.HorizontalLength < 0.5) dir = new V3(1, 0, 0);
            var moved = lair + dir * (LairWorkKeepAway + 10);
            // Still nearer another lair, or the way there runs past it: the work is dropped for a patrol round home.
            if (state.Lairs.Any(l => l.HorizontalDistanceTo(moved) < LairWorkKeepAway)) return;
            o = new Order { Kind = o.Kind, Target = new V3(moved.X, lt.Y, moved.Z), ResourceKind = o.ResourceKind, Quantity = o.Quantity, RecipeId = o.RecipeId,
                            TargetEntityId = o.TargetEntityId, Reason = o.Reason + " (away from the lair)", Priority = o.Priority, Waypoints = o.Waypoints };
        }
        // He has failed this over and over: he does something useful where he stands instead of standing about.
        // A man who can't get to his bed lies down where he is: rest is never "stuck" (bench08102: Rest (night) stuck x41,
        // each turned into foraging in the dark).
        if (!force && o.Kind == OrderKind.Rest && Stuck(id, o) && posOf.TryGetValue(id, out var restHere))
            o = new Order { Kind = OrderKind.Rest, Target = restHere, Reason = o.Reason.StartsWith("night") ? "night: sleeps where he is" : "rests where he is" };
        else if (!force && Stuck(id, o))
        {
            var instead = new Order { Kind = OrderKind.Gather, ResourceKind = "food", Quantity = 4, Target = posOf.TryGetValue(id, out var at) ? at : null, Reason = "stuck: forage here instead" };
            if (Stuck(id, instead) || current.TryGetValue(id, out var c0) && SameIntent(c0, instead))
            {
                // Foraging here fails too (bench0875: "stuck: forage here instead [failed]"): the spot itself is the trouble.
                // He walks a little way off and starts over from there; if even that is barred, he waits it out.
                if (posOf.TryGetValue(id, out var here))
                {
                    double a = rng.NextDouble() * Math.PI * 2;
                    var step = new Order { Kind = OrderKind.MoveTo, Target = here + new V3(Math.Cos(a) * 16, 0, Math.Sin(a) * 16), Reason = "stuck: tries another spot" };
                    if (!Stuck(id, step) && !(current.TryGetValue(id, out var c1) && c1.Reason == step.Reason && !failedNow.Contains(id))) { current[id] = step; r.Orders[id] = step; }
                }
                return;
            }
            o = instead;
        }
        // The same order again is no new order, unless the last one failed: then it is a fresh try (and counts toward stuck).
        if (!force && current.TryGetValue(id, out var cur) && SameIntent(cur, o) && !failedNow.Contains(id)) return;
        current[id] = o;
        r.Orders[id] = o;
    }

    private readonly HashSet<long> failedNow = new();

    private static bool RangerWork(string label) =>
        label.StartsWith("Ranger") || label.StartsWith("Hunt") || label.StartsWith("Scout") || label.StartsWith("Seek") || label.StartsWith("Look")
        || label.StartsWith("An evening") || label == "The midday meal" || label == "Evening by the fire" || label.StartsWith("Bring what you carry")
        || label.StartsWith("Answer the call") || label.StartsWith("Crusade") || label.Contains("Ranger") || label.StartsWith("Explore");

    private static bool SameIntent(Order a, Order b) =>
        a.Kind == b.Kind && a.ResourceKind == b.ResourceKind && a.RecipeId == b.RecipeId && a.TargetEntityId == b.TargetEntityId && a.Kind != OrderKind.Fight
        && (a.Kind != OrderKind.Patrol && a.Kind != OrderKind.MoveTo || a.Reason == b.Reason); // a patrol for a new purpose is a new order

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
            OrderKind.Craft => "craft" + (o.ResourceKind != null ? ":" + o.ResourceKind : ""),
            OrderKind.Patrol => "patrol",
            OrderKind.Farm => "farm",
            _ => o.Kind.ToString().ToLowerInvariant()
        };
        p.AddPractice(key);
        lastWorkKey[knightId] = Minds.Key(key);
        MindJobOutcome(knightId, true, null);
        PayPieceRate(p, o);
        if (o.Kind == OrderKind.Hunt && lastWeapon.TryGetValue(knightId, out var wc) && wc == WeaponClass.Ranged) p.AddPractice("bow");
        current.Remove(knightId);
    }

    public void ReportPlaced(BlockPos3 pos) => state.Placed.Add(FactionState.Key(pos));
    /// <summary>Placement lists known to be complete (by reference); cleared when anything is destroyed.</summary>
    private readonly HashSet<List<Placement>> finishedLists = new(ReferenceEqualityComparer.Instance);
    /// <summary>The item a placement needs, looked up once per think per kind (the mod's lookup globs the whole stockpile).</summary>
    private readonly Dictionary<(Material, string?), (string, int)?> itemFor = new();
    private (string MatchKey, int Quantity)? ItemFor(Placement p)
    {
        var key = (p.Material, p.StationKind ?? p.Tag);
        if (!itemFor.TryGetValue(key, out var v))
        {
            v = materials.ItemForPlacement(p);
            var opts = materials.OptionsFor(p.Material);
            // Only the camp chest switches materials: walls, beds and the rest wait for their own (live 0.8.56: logs and
            // hay beds were "waited too long" for within half an hour, and the chain ran dry).
            if (p.Material == Material.Chest && opts.All(o => IsStale(o.MatchKey)))
                foreach (var o in opts) staleUntil.Remove(o.MatchKey); // every option given up: start the round again
            // A chest already in hand (made, found, or the test kit's basket) is the chest, whatever was being worked
            // toward (testkit08158: the kit basket sat in a pack while the camp kept waiting on the vessel it had chosen).
            if (thinkSnap != null && opts.Count > 1 && p.Material == Material.Chest
                && opts.FirstOrDefault(o => Have(thinkSnap.Stockpile, new List<string> { o.MatchKey }) >= o.Quantity) is { MatchKey: not null } inHand)
            {
                stickyChoice[key] = inHand; pursuedSince.Remove(inHand.MatchKey); staleUntil.Remove(inHand.MatchKey);
                itemFor[key] = inHand;
                return inHand;
            }
            if (v is (string k0, int q0) && thinkSnap != null && opts.Count > 1 && p.Material == Material.Chest)
            {
                // Once chosen, an option sticks until it is given up (live 0.8.50: the camp chest flipped between reeds
                // and clay every two minutes as plans ran out of think time or a sighting came and went, so neither
                // was ever gathered). Given up = never in hand for StaleDays, or every search for it fruitless.
                if (stickyChoice.TryGetValue(key, out var held) && !IsStale(held.MatchKey))
                {
                    if (Have(thinkSnap.Stockpile, new List<string> { held.MatchKey }) >= held.Quantity) pursuedSince.Remove(held.MatchKey);
                    else
                    {
                        if (!pursuedSince.TryGetValue(held.MatchKey, out var since)) pursuedSince[held.MatchKey] = since = currentDayExact;
                        var plan = CachedPlan(thinkSnap, held.MatchKey, held.Quantity);
                        bool hopeless = plan != null && plan.OfType<GatherStep>().Any(g => Hopeless(g.Kind));
                        // Its makings are known (a Ranger found a reed bed far off): the gatherers have a long walk;
                        // give them three times as long before giving it up.
                        bool allKnown = plan != null && plan.OfType<GatherStep>().Any() && plan.OfType<GatherStep>().All(g => Known(g.Kind));
                        if (currentDayExact - since > StaleDays * (allKnown ? 3 : 1) || hopeless)
                        {
                            staleUntil[held.MatchKey] = currentDayExact + 1;
                            pursuedSince.Remove(held.MatchKey);
                            LessonsFromChest(held.MatchKey, made: false);
                            D.Note($"We have waited too long for {Short(held.MatchKey)}. We make do with something else.");
                        }
                    }
                }
                if (stickyChoice.TryGetValue(key, out held) && !IsStale(held.MatchKey)) v = held;
                else
                {
                    // The catalog's first choice may be out of reach (a wooden chest needs metal nails, which a new
                    // Order cannot make). Take the first that can be had: in stock, or with a way to make it whose
                    // gathering isn't hopeless; failing that, anything with a plan that hasn't been given up.
                    // What earlier Orders learned comes first: a chest they made before, never one they only gave up on.
                    var ranked = opts.OrderBy(o => Lessons.ChestRank(o.MatchKey)).ThenBy(o => o.MatchKey == k0 ? 0 : 1).ToList();
                    (string MatchKey, int Quantity) pick = ranked.FirstOrDefault(o => Lessons.ChestRank(o.MatchKey) == 0 && Obtainable(o.MatchKey, o.Quantity));
                    if (pick.MatchKey == null && Lessons.ChestRank(k0) < 2 && Obtainable(k0, q0)) pick = (k0, q0);
                    if (pick.MatchKey == null) pick = ranked.FirstOrDefault(o => o.MatchKey != k0 && Obtainable(o.MatchKey, o.Quantity));
                    if (pick.MatchKey == null && Obtainable(k0, q0)) pick = (k0, q0);
                    if (pick.MatchKey == null)
                        pick = opts.FirstOrDefault(o => !IsStale(o.MatchKey) && CachedPlan(thinkSnap, o.MatchKey, o.Quantity) != null);
                    // Still nothing: something that can be made at all, given up on or not, rather than the catalog's
                    // first choice with no way to make it (bench 0.8.148 lived-in world: "chest-* 0/2 NO PLAN" for good).
                    if (pick.MatchKey == null && CachedPlan(thinkSnap, k0, q0) == null)
                    {
                        // The one already being worked toward first, so the camp doesn't flip between two set-aside
                        // chests (bench08150: basket <-> vessel 4 times in an hour, neither gathered).
                        if (stickyChoice.TryGetValue(key, out var was) && CachedPlan(thinkSnap, was.MatchKey, was.Quantity) != null) pick = was;
                        else pick = ranked.FirstOrDefault(o => CachedPlan(thinkSnap, o.MatchKey, o.Quantity) != null);
                    }
                    if (pick.MatchKey != null) { v = pick; stickyChoice[key] = pick; pursuedSince.TryAdd(pick.MatchKey, currentDayExact); }
                }
            }
            itemFor[key] = v;
        }
        return v;
    }
    private readonly Dictionary<(Material, string?), (string MatchKey, int Quantity)> stickyChoice = new();

    /// <summary>Note on a resource spot that men were sent to and found no road to.</summary>
    public const string NoWayNote = "no way";

    /// <summary>
    /// A find told: refreshed if already known; not added again beside a spot of that kind already given up (bench08150:
    /// Rangers re-reported blocks of the same unreachable bed every few minutes, each a new spot with no failures, so
    /// "no way to the spot" x40 and not one spot ever given up).
    /// </summary>
    private bool AddFind(ResourceMemory f)
    {
        var existing = state.Resources.FirstOrDefault(m => m.Kind == f.Kind && m.Pos.Equals(f.Pos));
        if (existing != null) { existing.SeenDays = Math.Max(existing.SeenDays, f.SeenDays); return false; }
        if (state.Resources.FirstOrDefault(m => m.Kind == f.Kind && m.Failures >= 3 && m.Pos.Center.HorizontalDistanceTo(f.Pos.Center) < 12) is ResourceMemory dead)
        { dead.SeenDays = Math.Max(dead.SeenDays, f.SeenDays); return false; }
        state.Resources.Add(f);
        return true;
    }

    /// <summary>
    /// In store, or a plan exists whose gathering isn't hopeless. A kind searched for in vain 4+ times in two days
    /// with no known place for it is hopeless for now (live 0.8.34: the camp sat at 1061/2068 for 10 minutes, every
    /// party "seek reeds" and "none found": no reeds near that site, and the chest waited on them).
    /// </summary>
    private bool Obtainable(string key, int qty)
    {
        if (thinkSnap == null) return false;
        if (Have(thinkSnap.Stockpile, new List<string> { key }) >= qty) return true;
        if (IsStale(key)) return false;
        var plan = CachedPlan(thinkSnap, key, qty);
        return plan != null && !plan.OfType<GatherStep>().Any(g => Hopeless(g.Kind));
    }

    /// <summary>Test hooks: the item a placement would take this think, and a run of fruitless searches.</summary>
    internal (string MatchKey, int Quantity)? ItemForTest(Placement p, WorldSnapshot snap) { itemFor.Clear(); thinkSnap = snap; return ItemFor(p); }
    internal void FruitlessForTest(string kind, int count) => fruitless[kind] = (currentDayExact, count);

    /// <summary>Game days a chosen material may go unobtained before the next option is tried.</summary>
    public double StaleDays { get; set; } = 0.3;
    private readonly Dictionary<string, double> pursuedSince = new(), staleUntil = new();
    private bool IsStale(string key) => staleUntil.TryGetValue(key, out var u) && u > currentDayExact;
    internal void SetDayForTest(double day) => currentDayExact = day;

    private bool Hopeless(string kind) =>
        fruitless.TryGetValue(kind, out var f) && currentDayExact - f.Day < 2 && f.Count >= 4
        && !state.Resources.Any(r => KindIs(r.Kind, kind) && r.Failures < 3);
    private WorldSnapshot? thinkSnap;
    public void ReportDestroyed(BlockPos3 pos)
    {
        finishedLists.Clear();
        if (!state.Placed.Remove(FactionState.Key(pos))) return;
        // The cellar's chest stands on a dug cell of the hall: losing it means a new chest, not a new hall.
        if (state.CellarChestPlanned && state.Layout.Count > 3
            && state.Layout[3].Placements.Any(p => p.Tag == CastlePlanner.CellarChestTag && p.Pos.Equals(pos))) return;
        if (state.CellarDoorPlanned && state.Layout.Count > 3
            && state.Layout[3].Placements.Any(p => p.Tag == CastlePlanner.CellarDoorTag && p.Pos.Equals(pos))) return;
        int stage = state.Layout.FindIndex(s => s.Placements.Any(p => p.Pos.Equals(pos)));
        if (stage >= 0 && stage <= state.CompletedStage) state.CompletedStage = stage - 1; // rebuild from there
    }

    // ---------------------------------------------------------------- memory & learning

    private void Remember(WorldSnapshot snap)
    {
        var where = snap.Knights.ToDictionary(k => k.EntityId, k => k.Pos);
        if (state.Home == null && state.BandAt == null && snap.Knights.Count > 0) state.BandAt = BattleCommander.Centroid(snap.Knights.Select(k => k.Pos));
        foreach (var r in snap.NewResources)
        {
            // Seen far from home: he carries it in his head until he is back.
            if (Hearth is V3 hv && r.SeenBy is long by && where.TryGetValue(by, out var at) && at.HorizontalDistanceTo(hv) > FarFromHome)
            {
                if (!state.UntoldFinds.TryGetValue(by, out var list)) state.UntoldFinds[by] = list = new();
                if (!list.Any(m => m.Kind == r.Kind && m.Pos.Center.HorizontalDistanceTo(r.Pos.Center) < 6)) list.Add(new ResourceMemory { Kind = r.Kind, Pos = r.Pos, SeenDays = r.SeenAtDays });
                continue;
            }
            AddFind(new ResourceMemory { Kind = r.Kind, Pos = r.Pos, SeenDays = r.SeenAtDays });
        }
        RangersReadGame(snap);
        TellFinds(snap, where);
        // Trim the common finds only (wood, sticks, stones, game...). Since every find is told (0.8.113) the list filled with
        // them and the reed beds and clay banks the Rangers reported were dropped with the rest (bench08116: "reeds unknown
        // (0 spots)" all run with Rangers bringing word home).
        if (state.Resources.Count > 400)
        {
            // Spots read with the prospecting pick are kept too, or they would be read again.
            var keep = state.Resources.Where(m => (ProspectKinds.Contains(m.Kind) || m.Kind == ProspectedKind) && m.Failures < 3).ToList();
            var rest = state.Resources.Where(m => !((ProspectKinds.Contains(m.Kind) || m.Kind == ProspectedKind) && m.Failures < 3))
                .OrderByDescending(m => m.SeenDays - m.Failures * 5).Take(Math.Max(100, 300 - keep.Count));
            state.Resources = keep.Concat(rest).ToList();
        }

        if (snap.TotalDays % 1 < 0.01) D.Danger.Prune(snap.TotalDays);
    }

    /// <summary>
    /// A Ranger who sees game notes where it is and what (a herd keeps to its grazing; it is there again tomorrow).
    /// Far out, he carries it home in his head like any other find; near home, the hunters know at once.
    /// </summary>
    private void RangersReadGame(WorldSnapshot snap)
    {
        var rangers = snap.Knights.Where(k => state.Knights.TryGetValue(k.EntityId, out var p) && p.Ranger).ToList();
        if (rangers.Count == 0) return;
        foreach (var s in snap.Sightings.Where(s => s.Stance == Stance.Prey))
        {
            var by = rangers.Where(r => r.Pos.HorizontalDistanceTo(s.Pos) < 48).OrderBy(r => r.Pos.HorizontalDistanceTo(s.Pos)).FirstOrDefault();
            if (by == null) continue;
            string what = s.Code.Contains(':') ? s.Code[(s.Code.IndexOf(':') + 1)..] : s.Code;
            what = what.Split('-')[0];
            var pos = new BlockPos3((int)s.Pos.X, (int)s.Pos.Y, (int)s.Pos.Z);
            bool far = Hearth is V3 hv && by.Pos.HorizontalDistanceTo(hv) > FarFromHome;
            var list = far ? (state.UntoldFinds.TryGetValue(by.EntityId, out var l) ? l : state.UntoldFinds[by.EntityId] = new()) : state.Resources;
            var old = list.FirstOrDefault(m => m.Kind == "game" && m.Pos.Center.HorizontalDistanceTo(s.Pos) < 24);
            if (old != null) { old.SeenDays = snap.TotalDays; old.Note ??= what; continue; }
            list.Add(new ResourceMemory { Kind = "game", Pos = pos, SeenDays = snap.TotalDays, Note = what });
        }
    }

    private void HandleDeaths(WorldSnapshot snap)
    {
        foreach (var d in snap.Deaths)
        {
            if (!state.Knights.TryGetValue(d.KnightId, out var p)) continue;
            state.TotalFallen++;
            D.LearnFromDeath(d.Pos, d.Cause, snap.TotalDays);
            LessonsFromDeath(d, snap.TotalDays);
            if (p.Ranger && d.Cause == "battle") rangerLostDays = snap.TotalDays; // Rangers are being picked off: they go in fives
            D.Note($"{p.Name} has fallen ({d.Cause}{(d.KillerGroup != null ? ", by the " + d.KillerGroup : "")}). Requiescat.");
            // Falls at the camp: the ground itself is the danger (a shaft under the camp).
            if (d.Cause == "fall" && state.Home is BlockPos3 fh && d.Pos.HorizontalDistanceTo(fh.Center) < 40) campFalls++;
            // Killed by the beast that keeps a lair near our home: the lair's owner itself, not any creature that happens
            // to be near a lair (bench0887: three raccoon kills near a dragon's lair 80 out were counted, and the camp fled).
            if (state.Home is BlockPos3 hh && d.Pos.HorizontalDistanceTo(hh.Center) < LairKeepAway && d.KillerId is long kid
                && snap.Sightings.Any(x => x.EntityId == kid && x.Lair != null))
                lairKills++;
            if (d.KillerGroup != null && !d.KillerGroup.StartsWith("player:") && d.KillerGroup != "the Murmur")
            {
                // Our people killed on our own lands is a raid on us, not only at the gate (local 0.8.25: orks killed 7
                // brothers within 100 blocks of home and no call to arms was ever made).
                bool onOurLands = Seats().Any(st => st.Center.HorizontalDistanceTo(d.Pos) < (st.Seat == Motherhouse ? CallSettings.MotherhouseMarch : CallSettings.FiefMarch));
                if (onOurLands)
                {
                    if (!state.Intel.TryGetValue(d.KillerGroup, out var intel)) state.Intel[d.KillerGroup] = intel = new EnemyIntel { Group = d.KillerGroup, LastSeen = d.Pos, LastSeenDays = snap.TotalDays };
                    intel.RaidsOnUs++;
                    D.LearnFromRaidOnHome(d.KillerGroup, 1);
                    // Whoever saw it carries the word: blood calls for an answer, so it is news of its own.
                    var seers = snap.Knights.Where(k => k.Alive && k.EntityId != d.KnightId && state.Knights.ContainsKey(k.EntityId) && k.Pos.HorizontalDistanceTo(d.Pos) < 40).ToList();
                    if (seers.Count > 0)
                    {
                        int seen = snap.Sightings.Count(x => x.GroupKey == d.KillerGroup && x.Pos.HorizontalDistanceTo(d.Pos) < 40);
                        var n = new NewsItem { Id = ++state.LastNewsId, Kind = "killing", Group = d.KillerGroup, Pos = d.Pos, Count = Math.Max(1, seen), SeenDays = snap.TotalDays, SeenBy = seers[0].EntityId };
                        Witness(n, seers, snap.TotalDays);
                    }
                }
            }
            if (state.People.TryGetValue(d.KnightId, out var rec)) { rec.DiedDays = snap.TotalDays; rec.HighestStyle ??= p.Styled; }
            if (p.SpouseId is long sp && state.Knights.TryGetValue(sp, out var widow)) widow.SpouseId = null;
            if (p.Estate.IsLord()) OnLordDied(p, snap.TotalDays);
            NoteVenerable(p, d.KillerGroup, snap.TotalDays);
            if (d.Cause == "the Murmur")
            {
                // What rises is not our brother: the thrall is fought like any other (it is Unclean by its code).
                D.Danger.Add(d.Pos, 1.0, snap.TotalDays);
                D.Note($"{p.Name} was taken by the Murmur. What rises from the body is not our brother. Burn it.");
                foreach (var c in state.Cults.Where(c => !c.Ended && c.Kind == "blight" && c.Members.Contains(d.KnightId))) c.History.Add($"day {snap.TotalDays:0}: {p.Name} went into the Choir.");
            }
            Mourn(p, d.KillerGroup != null ? "slain by the " + d.KillerGroup : "");
            MindsOnDeath(p, d.KillerGroup, d.Pos);
            state.Knights.Remove(d.KnightId);
            current.Remove(d.KnightId);
            if (state.GrandMasterId == d.KnightId && state.Rule != null) { Succession(p, snap); continue; }
            if (state.Rule?.RegentId == d.KnightId && state.Rule.HeirMinorId is long minor && state.Knights.TryGetValue(minor, out var child))
            {
                // The regent is dead: the realm's first lord takes the regency.
                var next = state.Knights.Values.Where(c => c.Adult && c.Clergy == ClergyRank.None).OrderByDescending(c => c.Estate.Rank() * 10 + c.Renown).FirstOrDefault();
                state.Rule.RegentId = next?.EntityId; state.GrandMasterId = next?.EntityId;
                if (next != null) { next.Title = $"Regent of {RealmName}"; D.Note($"{next.Name} takes up the regency for young {child.FirstName}."); }
                continue;
            }
            if (state.GrandMasterId == d.KnightId)
            {
                var successor = state.Knights.Values.Where(k => k.Adult && k.Clergy == ClergyRank.None).OrderByDescending(k => k.BattlesSurvived * 3 + k.Kills + k.Traits.Piety).FirstOrDefault();
                state.GrandMasterId = successor?.EntityId;
                if (successor != null) D.Note($"{successor.Name} takes up the Grand Master's seal.");
            }
        }
        foreach (var k in snap.Kills)
            if (state.Knights.TryGetValue(k.KnightId, out var p))
            {
                p.Kills++; p.Renown++;
                var ks = snap.Knights.FirstOrDefault(x => x.EntityId == k.KnightId);
                p.AddPractice(ks?.Weapon.Class is WeaponClass.Ranged ? "bow" : "sword");
            }
    }

    private void OnBattleFinished(BattleOutcome o)
    {
        MindsOnBattle(o, null);
        foreach (var id in o.Participants)
            if (state.Knights.TryGetValue(id, out var p))
            {
                p.BattlesSurvived++;
                p.Renown += o.Won ? 2 : 1;
                // A house gains prestige from its members' victories.
                if (o.Won && state.Houses.TryGetValue(p.Surname, out var house)) house.Prestige++;
            }
        // What is told of it: a won field is valour for the houses that stood in it; a lost one, cowardice for the
        // timid who came home whole. Those who fought carry the tale home.
        var fought = o.Participants.Where(state.Knights.ContainsKey).ToList();
        foreach (var g in fought.Select(id => state.Knights[id]).Where(p => p.Adult).GroupBy(p => (BirthHouseOf(p) ?? HouseOf(p))?.Surname).Where(g => g.Key != null))
        {
            var bravest = g.OrderByDescending(p => p.Traits.Courage).First();
            if (o.Won) NoteDeed(bravest, "valour", Math.Min(2, 0.5 + 0.25 * g.Count()) * (o.WeInitiated && !o.NearHome ? 1.5 : 1), o.Where, fought, currentDayExact);
            else if (g.Where(p => p.Traits.Courage < 0.3).OrderBy(p => p.Traits.Courage).FirstOrDefault() is KnightProfile timid && rng.NextDouble() < 0.5)
                NoteDeed(timid, "cowardice", 1, o.Where, fought, currentDayExact);
        }
        // A won crusade far from home: plant an outpost on the taken ground.
        if (o.Won && o.WeInitiated && !o.NearHome && lastTerrain != null && o.Where is V3 w && state.Outposts.Count < 4
            && state.Outposts.All(p => p.Center.Center.HorizontalDistanceTo(w) > 48))
        {
            var c = w.ToBlock();
            c = new BlockPos3(c.X, lastTerrain.GroundY(c.X, c.Z), c.Z);
            state.Outposts.Add(new Outpost { Center = c, Layout = CastlePlanner.Outpost(c, lastTerrain.GroundY) });
            D.Note($"We hold the field at {c}. An outpost will be raised there.");
        }
        // Comrades: those who stood together grow closer, most of all within a lance.
        var men = o.Participants.Where(state.Knights.ContainsKey).Take(16).ToList();
        for (int i = 0; i < men.Count; i++)
            for (int j = i + 1; j < men.Count; j++)
                Social.Bond(state.Knights, men[i], men[j], BattleCommander.LanceOf(men[i], state.Knights) == BattleCommander.LanceOf(men[j], state.Knights) ? 4 : 2);
        if (state.Intel.TryGetValue(o.EnemyGroup, out var intel))
        {
            if (o.Won) intel.TimesWeBeatThem++; else intel.TimesTheyBeatUs++;
            if (o.NearHome && !o.WeInitiated) intel.RaidsOnUs++;
        }
    }

    /// <summary>Last reason a gather of each kind failed (for /holyorder jobs).</summary>
    private readonly Dictionary<string, string> lastGatherFailure = new();

    private void LearnFromJobFailure(KnightState k)
    {
        MindJobOutcome(k.EntityId, false, k.LastJobFailure);
        if (!current.TryGetValue(k.EntityId, out var o)) return;
        if (o.Kind == OrderKind.Gather && o.Target is V3 t)
        {
            // The spot he was sent to (not merely the nearest one anywhere), marked given up after three failures but kept
            // in memory as such (bench08119: reed beds the Rangers reported vanished from "spots" without ever showing as
            // "given up", removed here after gatherers failed at or near them).
            var mem = state.Resources.Where(r => r.Kind == o.ResourceKind && r.Pos.Center.HorizontalDistanceTo(t) < 16).OrderBy(r => r.Pos.Center.HorizontalDistanceTo(t)).FirstOrDefault();
            if (mem != null) mem.Failures++;
            // Sent on a guess, no spot known there: that place is crossed off for the kind (whatever the failure).
            else if (o.ResourceKind is string gk) NoteGuessTried(gk, t);
            // No road there: the bed is marked so, and isn't tried again when the chest's spots are revived.
            // Every spot of the bed shares the road, so each counts the failure (bench08150: one bed, many spots).
            if (k.LastJobFailure?.Contains("no way to the spot") == true)
                foreach (var r in state.Resources.Where(r => r.Kind == o.ResourceKind && r.Pos.Center.HorizontalDistanceTo(t) < 12))
                {
                    if (r != mem) r.Failures++;
                    r.Note = NoWayNote;
                }
            // Dug or cut out: every spot of that kind there is given up now (the man stood on it and saw none within 20).
            if (k.LastJobFailure?.Contains("spot empty") == true)
                foreach (var r in state.Resources.Where(r => r.Kind == o.ResourceKind && r.Pos.Center.HorizontalDistanceTo(t) < 16)) r.Failures = Math.Max(r.Failures, 3);
            if (o.ResourceKind is string rk && k.LastJobFailure is string why) lastGatherFailure[rk] = why;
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

    /// <summary>How many failed routes to the camp (in 3 real minutes, before the first chest) make the Order give the site up.</summary>
    public int SiteUnreachableReports { get; set; } = 30;
    /// <summary>Blocks placed at a camp site after which it is never given up as unreachable.</summary>
    public int SiteProgressKeeps { get; set; } = 5;
    private readonly HashSet<string> quietBeast = new();
    private readonly HashSet<long> warnedVendetta = new();

    /// <summary>
    /// A dragon wounded by our men is flying to our land to burn it (wyrmbond vendetta, phase 2) or burning it now
    /// (phase 3). Everyone within 60 of where it is going gets clear: 90 blocks out on the far side from the lair, or
    /// simply away. They come back when it has gone. No muster: they cannot hold it, and a second wound only starts
    /// it over. (Strong enough to kill it, the call to arms decides as for any foe.)
    /// </summary>
    private readonly HashSet<long> fleeingDragon = new();
    private void DragonComing(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        fleeingDragon.Clear();
        foreach (var v in snap.Vendettas.Where(v => v.Phase >= 2))
        {
            var target = v.Target;
            if (!Seats().Any(st => st.Center.HorizontalDistanceTo(target) < 80)) continue;
            if (warnedVendetta.Add(v.DragonId * 10 + v.Phase))
            {
                D.Note(v.Phase == 2 ? $"The dragon we wounded is coming for our home at {target.X:0},{target.Z:0}. Everyone out, now." : $"The dragon burns our home at {target.X:0},{target.Z:0}.");
                D.Danger.Add(target, 2.0, snap.TotalDays);
            }
            var lair = state.Lairs.OrderBy(l => l.HorizontalDistanceTo(target)).Cast<V3?>().FirstOrDefault();
            foreach (var k in alive.Where(k => k.Pos.HorizontalDistanceTo(target) < 60))
            {
                fleeingDragon.Add(k.EntityId);
                if (current.TryGetValue(k.EntityId, out var cur) && cur.Reason == "flee the dragon" && !k.JobFinishedOrFailed) continue;
                V3 from = lair ?? target;
                var dir = new V3(k.Pos.X - from.X, 0, k.Pos.Z - from.Z);
                double len = Math.Sqrt(dir.X * dir.X + dir.Z * dir.Z);
                if (len < 1) dir = new V3(1, 0, 0); else dir = new V3(dir.X / len, 0, dir.Z / len);
                var to = new V3(target.X + dir.X * 90, k.Pos.Y, target.Z + dir.Z * 90);
                Assign(result, k.EntityId, new Order { Kind = OrderKind.MoveTo, Target = to, Reason = "flee the dragon", Priority = 9 }, force: true);
            }
        }
    }

    /// <summary>Blocks from a known lair within which the Order never settles (Bill: about 150).</summary>
    public double LairKeepAway { get; set; } = 150;
    private int lairKills, campFalls;
    private bool badGroundNoted;

    private void Found(SiteSurvey site, ITerrain terrain, int population, double nowDays)
    {
        // Never at the world's floor or under it: that height came from ground that wasn't loaded (bench0875).
        if (site.Center.Y <= 1 || terrain.GroundY(site.Center.X, site.Center.Z) <= 1)
        {
            if (!badGroundNoted) { badGroundNoted = true; D.Note("The ground there could not be read. We look again."); }
            return;
        }
        state.Home = site.Center;
        state.HomeSinceDays = nowDays;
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
        // Any part of the plan on ground that couldn't be read (an unloaded column): not yet; try again when it can be.
        if (state.Layout.Any(st => st.Placements.Any(p => p.Pos.Y <= 1)))
        {
            state.Home = null; state.Layout = new();
            if (!badGroundNoted) { badGroundNoted = true; D.Note("The ground there could not be read. We look again."); }
            return;
        }
        state.FoundedDays = nowDays;
        state.Fields = CastlePlanner.Fields(site.Center, terrain.GroundY, gate, Math.Max(population, 6));
        state.VillageName = rng.Pick(new[] { "Ashford", "Saint Odo's Rest", "Candlemere", "Holyhollow", "Greywater", "Bellchurch", "Penance Field" });
        D.Note($"The Order plants its banner at {site.Center}. Here we build.");
    }

    private static string? ArmName(KnightState k) => k.Weapon.Class switch
    {
        WeaponClass.Firearm => "gunner",
        WeaponClass.Ranged => k.Weapon.ItemCode.Contains("crossbow") ? "crossbowman" : "archer",
        WeaponClass.Polearm => "pikeman",
        _ => null
    };

    private bool levyRaised;

    /// <summary>
    /// The levy: when enemies are at the walls and they outnumber the fighting men at home, every armed serf near
    /// home is called out to stand with them. Unarmed serfs still run for the keep. Serfs are never levied for a
    /// crusade; they owe defence of their home, not service abroad.
    /// </summary>
    private HashSet<long> RaiseLevy(WorldSnapshot snap, List<KnightState> alive, HashSet<long> fighterIds)
    {
        var raised = new HashSet<long>();
        if (HomeV is not V3 home) return raised;
        int foes = snap.Sightings.Count(s => s.Stance == Stance.Unclean && s.Pos.HorizontalDistanceTo(home) < 40);
        int defenders = alive.Count(k => fighterIds.Contains(k.EntityId) && k.Pos.HorizontalDistanceTo(home) < 60);
        if (foes == 0 || foes < defenders) { levyRaised = false; return raised; }
        foreach (var k in alive.Where(k => !fighterIds.Contains(k.EntityId) && k.Weapon.Class != WeaponClass.None && k.HealthFraction > 0.5
                                           && k.Pos.HorizontalDistanceTo(home) < 60 && state.Knights[k.EntityId].IsAdult && !state.Knights[k.EntityId].Ranger && !Knights.Family.Confined(state.Knights[k.EntityId], snap.TotalDays, Families)))
            raised.Add(k.EntityId);
        if (raised.Count > 0 && !levyRaised)
        {
            levyRaised = true;
            D.Note($"The enemy is at the walls and outnumbers the garrison. The levy is raised: {raised.Count} serfs take up arms.");
        }
        return raised;
    }

    /// <summary>
    /// The camp's night watch before there are walls to garrison (Bill: night watch). One armed man for every eight
    /// sleepers (at least one, more under threat), in two shifts (dusk to 1, 1 to dawn), taken in turn so the same men
    /// don't stand every night. Men with a weapon first; with none armed, the most dutiful stand it bare-handed.
    /// </summary>
    internal List<KnightState> NightWatch(List<KnightState> free, WorldSnapshot snap)
    {
        if (free.Count == 0) return new();
        var armed = free.Where(k => state.Knights.TryGetValue(k.EntityId, out var p) && p.IsFighter && !p.Ranger && k.Weapon.Class != WeaponClass.None)
            .OrderBy(k => k.EntityId).ToList();
        // Rangers keep no camp watch (bench0875: with no armed man left, the fallback put Ranger Benedikt on it).
        var pool = armed.Count > 0 ? armed
                 : free.Where(k => state.Knights.TryGetValue(k.EntityId, out var p) && p.IsFighter && !p.Ranger).OrderBy(k => k.EntityId).ToList();
        if (pool.Count == 0) return free.Where(k => !(state.Knights.TryGetValue(k.EntityId, out var p) && p.Ranger)).OrderByDescending(k => Traits(k).Discipline + Traits(k).Piety).Take(1).ToList();
        bool threat = HomeV is V3 hv && snap.Sightings.Any(x => x.Stance == Stance.Unclean && x.Pos.HorizontalDistanceTo(hv) < 80);
        int n = Math.Clamp((int)Math.Ceiling(free.Count / (threat ? 5.0 : 8.0)), 1, pool.Count);
        // Which watch of which night: the evening of day d is shift 2d, the small hours after it 2d+1.
        int night = snap.HourOfDay > 12 ? currentDay : currentDay - 1;
        int shift = night * 2 + (snap.HourOfDay > 12 ? 0 : 1);
        var watch = new List<KnightState>();
        for (int i = 0; i < n; i++) watch.Add(pool[(int)(((long)shift * n + i) % pool.Count)]);
        return watch.Distinct().ToList();
    }

    private Order PatrolOrder(string why, bool mounted = false, V3? center = null)
    {
        V3 h = center ?? HomeV ?? V3.Zero;
        double r = 12;
        var wps = Enumerable.Range(0, 4).Select(i => h + new V3(Math.Cos(i * Math.PI / 2) * r, 0, Math.Sin(i * Math.PI / 2) * r)).ToList();
        if (rng.Next(2) == 0) wps.Reverse();
        return new Order { Kind = OrderKind.Patrol, Waypoints = wps, Target = wps[0], Reason = why, Mounted = mounted };
    }

    /// <summary>While planning a fief's works, gathering is sought near the fief instead of the motherhouse.</summary>
    private V3? gatherOrigin;

    private V3? NearestKnown(string kind)
    {
        V3 from = gatherOrigin ?? HomeV ?? V3.Zero;
        return state.Resources.Where(r => KindIs(r.Kind, kind) && r.Failures < 3)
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

    private static int Have(Dictionary<string, int> stock, List<string> patterns) => stock.Where(kv => patterns.Any(p => Glob.Match(p, kv.Key))).Sum(kv => kv.Value);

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

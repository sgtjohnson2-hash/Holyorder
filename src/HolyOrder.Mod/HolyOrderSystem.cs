using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Learning;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// Server side glue: owns the faction state, runs the Grand Master once a second, builds the snapshot from
/// what the knights can perceive, hands orders to the knights, and saves everything (including what the Order
/// has learned) with the world.
/// </summary>
public class HolyOrderSystem : ModSystem
{
    public static HolyOrderSystem Instance { get; private set; }
    private const string SaveKey = "holyorder-state";
    private const string KingdomsKey = "holyorder-kingdoms";
    private const string KnightCode = "holyorder:knight";

    public HolyOrderConfig Config { get; private set; }
    public WorldSense Sense { get; private set; }
    public VsRecipeBook Recipes { get; private set; }
    public VsMaterialCatalog Materials { get; private set; }
    /// <summary>
    /// One realm the mod runs: the Order, or a rebel kingdom that broke away from it (or from another kingdom). Each
    /// has its own state, Grand Master, chest and senses; all run on the same rules.
    /// </summary>
    public sealed class Faction
    {
        public FactionState State;
        public GrandMaster Master;
        public BlockPos HomeChest;
        public Tithe Tithe;
        public readonly List<DeathReport> Deaths = new();
        public readonly List<KillReport> Kills = new();
        public readonly List<ResourceSighting> NewResources = new();
        public readonly Dictionary<long, (long knightId, double at)> Attackers = new();
        public List<SiteSurvey> SiteCandidates = new();
        public float DamageDealt, DamageTaken;
        public Dictionary<string, int> LastStock = new();
        public string LastFocus = "";
        public int FieldTimer, SurveyTick;
        public HashSet<string> StationsBuilt = new();
        public List<AnimalSighting> Animals = new();
        public List<TraderSighting> Traders = new();
        public List<BoatSighting> Boats = new();
        public List<StructureSighting> Structures = new();
        public List<V3> WaterSeen = new();
        public BlockPos3? Shore;
        public List<BlightSighting> Blight = new();
        public (int untilled, int empty, int ripe, int hungry) FieldStatus;
        public double BirdFeedOwed;
    }

    private readonly Faction order = new();
    private readonly List<Faction> kingdoms = new();
    private Faction curField;
    /// <summary>The faction being thought for right now; the Order outside a think.</summary>
    private Faction cur { get => curField ?? order; set => curField = value; }
    private IEnumerable<Faction> AllFactions() { yield return order; foreach (var k in kingdoms) yield return k; }
    /// <summary>The realm a person belongs to (a kingdom's own people, else the Order, which also tracks outlaws).</summary>
    public Faction FactionOf(long id) => kingdoms.FirstOrDefault(f => f.State?.Knights.ContainsKey(id) == true) ?? order;
    private KnightProfile ProfileOf(long id)
    {
        foreach (var f in AllFactions())
            if (f.State != null && (f.State.Knights.TryGetValue(id, out var p) || f.State.Outlaws.TryGetValue(id, out p))) return p;
        return null;
    }

    public GrandMaster Master { get => cur.Master; private set => cur.Master = value; }
    public BlockPos HomeChest { get => cur.HomeChest; private set => cur.HomeChest = value; }
    public Vec3d HomeCenter => state.Home is BlockPos3 h ? new Vec3d(h.X + 0.5, Sense.GroundY(h.X, h.Z), h.Z + 0.5) : null;
    public GrandMaster MasterOf(long id) => FactionOf(id).Master;
    public BlockPos HomeChestOf(long id) => FactionOf(id).HomeChest;
    /// <summary>A lady or a child: does not fight (Bill 12-09), only gets clear.</summary>
    public bool NoFighting(long id) => FactionOf(id).State?.Knights.TryGetValue(id, out var p) == true && (p.IsLady || !p.Adult);
    public bool IsRanger(long id) => FactionOf(id).State?.Knights.TryGetValue(id, out var p) == true && p.Ranger;

    /// <summary>Is this spot within r blocks of his faction's shelter (the cave or ruin the founders took)?</summary>
    public bool NearShelter(long id, Vec3d pos, double r) =>
        FactionOf(id).State?.Shelter is BlockPos3 sh && Math.Abs(sh.X + 0.5 - pos.X) < r && Math.Abs(sh.Z + 0.5 - pos.Z) < r && Math.Abs(sh.Y - pos.Y) < 10;
    public Vec3d HomeCenterOf(long id) => FactionOf(id).State?.Home is BlockPos3 h ? new Vec3d(h.X + 0.5, Sense.GroundY(h.X, h.Z), h.Z + 0.5) : null;

    private ICoreServerAPI sapi;
    private readonly Rng rng = new();
    private FactionState state { get => cur.State; set => cur.State = value; }
    private Tithe tithe => cur.Tithe;
    private List<DeathReport> deaths => cur.Deaths;
    private List<KillReport> kills => cur.Kills;
    private List<ResourceSighting> newResources => cur.NewResources;
    private Dictionary<long, (long knightId, double at)> attackers => cur.Attackers;
    private List<SiteSurvey> siteCandidates { get => cur.SiteCandidates; set => cur.SiteCandidates = value; }
    private float damageDealt { get => cur.DamageDealt; set => cur.DamageDealt = value; }
    private float damageTaken { get => cur.DamageTaken; set => cur.DamageTaken = value; }
    private Dictionary<string, int> lastStock { get => cur.LastStock; set => cur.LastStock = value; }
    private string lastFocus { get => cur.LastFocus; set => cur.LastFocus = value; }
    private int fieldTimer { get => cur.FieldTimer; set => cur.FieldTimer = value; }
    private Survey survey;
    private int surveyTick { get => cur.SurveyTick; set => cur.SurveyTick = value; }
    private HashSet<string> stationsBuilt { get => cur.StationsBuilt; set => cur.StationsBuilt = value; }
    private List<AnimalSighting> animals { get => cur.Animals; set => cur.Animals = value; }
    private List<TraderSighting> traders { get => cur.Traders; set => cur.Traders = value; }
    private List<BoatSighting> boats { get => cur.Boats; set => cur.Boats = value; }
    private List<StructureSighting> structures { get => cur.Structures; set => cur.Structures = value; }
    private List<V3> waterSeen { get => cur.WaterSeen; set => cur.WaterSeen = value; }
    private BlockPos3? shore { get => cur.Shore; set => cur.Shore = value; }
    private List<BlightSighting> blight { get => cur.Blight; set => cur.Blight = value; }
    private (int untilled, int empty, int ripe, int hungry) fieldStatus { get => cur.FieldStatus; set => cur.FieldStatus = value; }
    private double birdFeedOwed { get => cur.BirdFeedOwed; set => cur.BirdFeedOwed = value; }

    private Dictionary<string, int> ChestStock()
    {
        var d = new Dictionary<string, int>();
        if (HomeChest != null && Items.ContainerAt(sapi.World, HomeChest) is IInventory chest)
            foreach (var s in Items.Slots(chest)) if (!s.Empty) Items.Add(d, s.Itemstack);
        return d;
    }

    private (int, int, int, int) SurveyFields()
    {
        int untilled = 0, empty = 0, ripe = 0, hungry = 0;
        if (state?.Fields == null) return (0, 0, 0, 0);
        var ba = sapi.World.BlockAccessor;
        foreach (var plot in state.Fields)
            foreach (var c in plot.Cells)
            {
                var pos = WorldSense.B(c);
                var g = ba.GetBlock(pos);
                var up = ba.GetBlock(pos.UpCopy());
                if (ba.GetBlockEntity(pos) is BlockEntityFarmland fl && fl.Nutrients.Min() < EntityBehaviorKnightBrain.HungrySoil) hungry++;
                if (up is BlockCrop crop) { if (crop.CurrentCropStage >= crop.CropProps.GrowthStages) ripe++; }
                else if (g.Code?.Path.StartsWith("soil") == true) untilled++;
                else if (g.Code?.Path.StartsWith("farmland") == true && !plot.IsFallow(sapi.World.Calendar.Year)) empty++;
            }
        return (untilled, empty, ripe, hungry);
    }

    public override bool ShouldLoad(EnumAppSide forSide) => true;

    public override void Start(ICoreAPI api)
    {
        api.RegisterEntity("EntityHolyKnight", typeof(EntityKnight));
        api.RegisterEntityBehaviorClass("holyorder.knightinventory", typeof(EntityBehaviorKnightInventory));
        api.RegisterEntityBehaviorClass("holyorder.knightbrain", typeof(EntityBehaviorKnightBrain));
        api.RegisterEntityBehaviorClass("holyorder.physics", typeof(EntityBehaviorKnightPhysics));
    }

    public override void StartServerSide(ICoreServerAPI api)
    {
        Instance = this;
        sapi = api;
        Config = LoadConfig(api);
        Weapons.Init(Config);
        Sense = new WorldSense(api, Config) { ScansPerSecond = Math.Max(1, Config.BlockScansPerSecond) };
        survey = new Survey(api, Config);
        order.Tithe = new Tithe(api, Config, () => order.Master);
        Materials = new VsMaterialCatalog(Config) { Stock = () => lastStock, BlockExists = code => api.World.GetBlock(new AssetLocation(code)) != null };

        api.Event.SaveGameLoaded += OnLoaded;
        api.Event.GameWorldSave += Save;
        api.Event.OnEntityDeath += OnAnyEntityDeath;
        api.Event.OnEntityDespawn += OnAnyEntityDespawn;
        api.Event.PlayerChat += OnPlayerChat;
        api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, () =>
        {
            // The Rangers' banner by their lodges, only if ashenregalia is there to make it (else the spot is skipped).
            if (api.ModLoader.IsModEnabled("ashenregalia") && !Config.Materials.ContainsKey("Banner"))
                Config.Materials["Banner"] = new() { new("ashenregalia:orderbanner-ranger-ground-north", 1) };
            LoadArmsRoll(api);
            Recipes = new VsRecipeBook(api, Config);
            foreach (var f in AllFactions()) { cur = f; Master = NewMaster(); }
            cur = order;
            Watchdog.Start(api.Logger);
            if (Config.KeepWorldRunningWhenEmpty) KeepWorldRunning(api);
            api.Event.RegisterGameTickListener(Think, 1000, 2000);
            api.Event.RegisterGameTickListener(MeasureLoad, 1000, 1000);
            Gov.BudgetMsPerSecond = Config.GovernorBudgetMsPerSecond; Gov.LagLowMs = Config.GovernorLagLowMs; Gov.LagHighMs = Config.GovernorLagHighMs;
            Gov.Install(api);
            // Spectator Orb overlay: what a member is doing now ("Serf - gather reeds"), null for non-members.
            api.ObjectCache["holyorder.job"] = (System.Func<long, string>)(id => { try { return FactionOf(id)?.Master?.DoingLabel(id); } catch { return null; } });
            if (Config.WakeCreaturesNearKnights > 0)
            {
                CreatureWaker.Install(api);
                api.Event.RegisterGameTickListener(_ => CreatureWaker.Refresh(api, LoadedKnights(), Config.WakeCreaturesNearKnights), 1000, 500);
            }
        });
        RegisterCommands(api);
    }

    public override void Dispose() { CreatureWaker.Uninstall(); if (sapi != null) Gov.Uninstall(sapi); base.Dispose(); }

    /// <summary>PassTimeWhenEmpty isn't in the public API (IServerConfig), so set it on the server's config object by name.</summary>
    private static void KeepWorldRunning(ICoreServerAPI api)
    {
        try
        {
            var cfg = api.Server.Config;
            var prop = cfg?.GetType().GetProperty("PassTimeWhenEmpty");
            if (prop == null) { api.Logger.Warning("[HolyOrder] Can't find PassTimeWhenEmpty; set it to true in serverconfig.json or the Order freezes while the server is empty."); return; }
            if (!(bool)prop.GetValue(cfg))
            {
                prop.SetValue(cfg, true);
                api.Logger.Notification("[HolyOrder] PassTimeWhenEmpty switched on so the Order keeps living while nobody is online (config KeepWorldRunningWhenEmpty).");
            }
        }
        catch (Exception e) { api.Logger.Warning("[HolyOrder] Could not switch on PassTimeWhenEmpty: {0}", e.Message); }
    }

    private static HolyOrderConfig LoadConfig(ICoreAPI api)
    {
        HolyOrderConfig cfg = null;
        // Read the file with ObjectCreationHandling.Replace. The game's LoadModConfig appends a file's list entries to
        // the defaults the class already holds, and the config is saved back each start: every restart added another
        // copy of every founding animal (local 0.8.9: 15 herds at founding, 325 horses).
        try
        {
            string path = System.IO.Path.Combine(GamePaths.ModConfig, "holyorder.json");
            if (System.IO.File.Exists(path))
                cfg = JsonConvert.DeserializeObject<HolyOrderConfig>(System.IO.File.ReadAllText(path),
                    new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace });
            else cfg = api.LoadModConfig<HolyOrderConfig>("holyorder.json"); // a data path we didn't find: the game's reader, deduplicated below
        }
        catch (Exception e) { api.Logger.Error("[HolyOrder] Bad config, using defaults: {0}", e.Message); }
        cfg ??= new HolyOrderConfig();
        // Replace would drop keys a newer version added to a dictionary the file already has (materials, livery):
        // add the defaults the file doesn't name.
        var defaults = new HolyOrderConfig();
        foreach (var f in typeof(HolyOrderConfig).GetFields())
            if (f.GetValue(cfg) is System.Collections.IDictionary have && f.GetValue(defaults) is System.Collections.IDictionary def)
                foreach (System.Collections.DictionaryEntry e in def)
                    if (!have.Contains(e.Key)) have[e.Key] = e.Value;
        // Files already grown by that bug: keep one of each.
        int before = (cfg.FoundingAnimals?.Count ?? 0) + (cfg.FoundingRations?.Count ?? 0);
        if (cfg.FoundingAnimals != null)
        {
            foreach (var a in cfg.FoundingAnimals) a.Patterns = a.Patterns?.Distinct().ToList() ?? new();
            cfg.FoundingAnimals = cfg.FoundingAnimals.GroupBy(a => string.Join("|", a.Patterns)).Select(g => g.First()).ToList();
        }
        if (cfg.FoundingRations != null) cfg.FoundingRations = cfg.FoundingRations.GroupBy(r => r.Code).Select(g => g.First()).ToList();
        foreach (var f in typeof(HolyOrderConfig).GetFields())
            if (f.FieldType == typeof(List<string>) && f.GetValue(cfg) is List<string> ls) f.SetValue(cfg, ls.Distinct().ToList());
        int after = (cfg.FoundingAnimals?.Count ?? 0) + (cfg.FoundingRations?.Count ?? 0);
        if (after < before) api.Logger.Notification("[HolyOrder] Config had {0} duplicated founding entries (an old load bug); kept one of each.", before - after);
        // 0.8.0, Bill: no caps on any numbers. Old configs still carry the old limits; lift them once (a 0 = "none" is kept).
        // 0.8.3: Feverstone's tamed horses first (an old file still lists "feverstonehorses:*", which can pick a wild horse or foal).
        var horses = cfg.FoundingAnimals?.FirstOrDefault(a => a.Patterns.Any(p => p.Contains("horse") || p.Contains("elk")));
        if (horses != null && !horses.Patterns.Contains("feverstonehorses:horse-tamed-*"))
        {
            horses.Patterns.RemoveAll(p => p == "feverstonehorses:*");
            horses.Patterns.Insert(0, "feverstonehorses:horse-tamed-*");
        }
        // 0.8.33: reeds are their own kind (the reed chest), and tall grass is fibre only with a knife. Old configs had
        // cattails under "fiber", so the chest's plan sent men to tall grass that gives nothing by hand.
        if (cfg.KeepLoadedSince < 3 && cfg.ResourceBlocks != null)
        {
            if (cfg.ResourceBlocks.TryGetValue("fiber", out var fib)) fib.Remove("game:tallplant-*");
            var defs = new HolyOrderConfig();
            var rebuilt = new Dictionary<string, List<string>> { ["reeds"] = defs.ResourceBlocks["reeds"] };
            foreach (var kv in cfg.ResourceBlocks) if (kv.Key != "reeds") rebuilt[kv.Key] = kv.Value; // reeds first: KindOf takes the first match
            cfg.ResourceBlocks = rebuilt;
            if (cfg.GatherableItems != null) { cfg.GatherableItems["game:cattailtops"] = "reeds"; cfg.GatherableItems["game:papyrustops"] = "reeds"; }
        }
        // 0.8.34: the reed chest is game:stationarybasket-* (type "reed"); game:basket-* is the wearable basket and
        // can't be placed as a camp chest. Swap it, and put the reed basket second, right after the wooden chest.
        if (cfg.KeepLoadedSince < 4 && cfg.Materials != null && cfg.Materials.TryGetValue("Chest", out var chestOpts))
        {
            chestOpts.RemoveAll(o => o.Item == "game:basket-*" || o.Item == "game:stationarybasket-*");
            chestOpts.Insert(Math.Min(1, chestOpts.Count), new MaterialOption("game:stationarybasket-*", 1));
        }
        // 0.8.40: real 1.22.7 drops. Standing reeds only ("-normal-": a cut stalk gives a root, not tops), brown sedge
        // is hand fibre, surface copper and tin are their own kinds, and the kinds go in the default order because
        // KindOf takes the first match (looseores must be "copper"/"tin" before the catch-all "ore").
        if (cfg.KeepLoadedSince < 5 && cfg.ResourceBlocks != null)
        {
            var defs = new HolyOrderConfig();
            var rebuilt = new Dictionary<string, List<string>>();
            foreach (var kv in defs.ResourceBlocks)
                rebuilt[kv.Key] = kv.Key is "reeds" or "roots" or "sedge" or "fiber" or "copper" or "tin" or "ore" || !cfg.ResourceBlocks.TryGetValue(kv.Key, out var mine) ? kv.Value : mine;
            foreach (var kv in cfg.ResourceBlocks) if (!rebuilt.ContainsKey(kv.Key)) rebuilt[kv.Key] = kv.Value;
            cfg.ResourceBlocks = rebuilt;
            if (cfg.Stations != null && cfg.Stations.TryGetValue("bloomery", out var bl) && bl.Item == "game:bloomery-*")
            { bl.Item = "game:bloomerybase-*"; bl.Block = "game:bloomerybase-*"; }
        }
        // 0.8.45 (and 0.8.40's policy changes, which an existing config file kept the old values of): the Equipment
        // policy is saved in the file, so its old lists won. Stone axes are axe-{rock}, roasted reed roots are food,
        // troughs take grain/vegetables (not hay or dry grass).
        if (cfg.PolicyMigrated < 1 && cfg.Equipment != null)
        {
            var defEq = new EquipmentPolicy();
            var eq = cfg.Equipment;
            if (eq.BootstrapTargets.TryGetValue(GearSlot.Axe, out var axe) && axe == "game:axe-felling-*") eq.BootstrapTargets[GearSlot.Axe] = defEq.BootstrapTargets[GearSlot.Axe];
            if (eq.Preferences.TryGetValue(GearSlot.Axe, out var axes) && !axes.Contains("game:axe-*")) eq.Preferences[GearSlot.Axe] = defEq.Preferences[GearSlot.Axe];
            foreach (var r in defEq.RawFoodPatterns) if (!eq.RawFoodPatterns.Contains(r)) eq.RawFoodPatterns.Insert(Math.Max(0, eq.RawFoodPatterns.Count - 1), r);
            if (eq.FeedPatterns.Any(f => f.Contains("hay") || f.Contains("drygrass"))) eq.FeedPatterns = defEq.FeedPatterns;
        }
        // 0.8.48: 1.22 berry bushes (fruitingbush-*) and all wholesome mushrooms are food; the old list named legacy blocks.
        if (cfg.PolicyMigrated < 2 && cfg.ResourceBlocks != null && cfg.ResourceBlocks.TryGetValue("food", out var foodBlocks))
            foreach (var f in new HolyOrderConfig().ResourceBlocks["food"]) if (!foodBlocks.Contains(f)) foodBlocks.Insert(0, f);
        // 0.8.73: founding animal codes were in the wrong order for 1.22 (goat-nubian-female-adult never matched).
        if (cfg.PolicyMigrated < 3 && cfg.FoundingAnimals != null)
        {
            var defs = new HolyOrderConfig().FoundingAnimals;
            if (cfg.FoundingAnimals.Any(a => a.Patterns.Any(p => p.EndsWith("-female-adult") || p.EndsWith("-male-adult") || p == "game:pig-wild-female" || p == "game:sheep-bighorn-female" || p == "game:elk-*")))
                cfg.FoundingAnimals = defs;
        }
        // 0.8.145: halite (salt) is a resource; it must come before "stones" and "rock", whose patterns also match it.
        if (cfg.PolicyMigrated < 4 && cfg.ResourceBlocks != null)
        {
            var halite = new HolyOrderConfig().ResourceBlocks["halite"];
            var rebuilt = new Dictionary<string, List<string>> { ["halite"] = cfg.ResourceBlocks.TryGetValue("halite", out var h) ? h : halite };
            foreach (var (k, v) in cfg.ResourceBlocks) if (k != "halite") rebuilt[k] = v;
            cfg.ResourceBlocks = rebuilt;
            if (cfg.GatherableItems != null) cfg.GatherableItems["game:stone-halite"] = "halite";
        }
        // 0.8.148: the prospecting pick is a tech milestone (after the anvil).
        if (cfg.PolicyMigrated < 6 && cfg.Equipment?.TechMilestones != null && !cfg.Equipment.TechMilestones.Any(m => m.Target.Contains("prospectingpick")))
            cfg.Equipment.TechMilestones.Add(new EquipmentPolicy().TechMilestones.First(m => m.Target.Contains("prospectingpick")));
        // 0.8.146: pot meals are a craft method (porridge, stews at the firepit).
        if (cfg.PolicyMigrated < 5 && cfg.CraftMethods != null && !cfg.CraftMethods.Contains("meal")) cfg.CraftMethods.Add("meal");
        // 0.8.26: plain leaves give sticks too (sites with no loose sticks starved the camp).
        if (cfg.ResourceBlocks != null && cfg.ResourceBlocks.TryGetValue("sticks", out var sticks) && !sticks.Contains("game:leaves-grown-*") && cfg.KeepLoadedSince < 2)
            sticks.Add("game:leaves-grown-*");
        // 0.8.17: the world lives with nobody online. Old configs said 0 (knights freeze when no player is near).
        if (cfg.KeepLoadedSince < 1)
        {
            if (cfg.KeepLoadedRadius <= 0) cfg.KeepLoadedRadius = 1;
            cfg.KeepLoadedSince = 1;
        }
        // 0.8.67: the shelter search ran most of a 30-minute test; camp in the open sooner.
        if (cfg.KeepLoadedSince < 6 && cfg.ShelterSearchDays > 0.08) cfg.ShelterSearchDays = 0.08;
        if (cfg.KeepLoadedSince < 6) cfg.KeepLoadedSince = 6;
        // 0.8.81 (Bill 12-08): fifteen founding Rangers, and peat is a kind the Rangers look for.
        if (cfg.KeepLoadedSince < 7)
        {
            if (cfg.FoundingRangers < 15) cfg.FoundingRangers = 15;
            if (cfg.ResourceBlocks != null && !cfg.ResourceBlocks.ContainsKey("peat")) cfg.ResourceBlocks["peat"] = new() { "game:peat-*" };
            cfg.KeepLoadedSince = 7;
        }
        // 0.8.126 (Bill 12-09): armour in the founding kit, plate for the nobles, padded for men-at-arms, leather for Rangers. Saved configs replace the default lists, so it is added to them once.
        if (cfg.KeepLoadedSince < 9)
        {
            foreach (var a in cfg.FoundingArms ?? new())
            {
                // 0.8.126 shipped guessed codes for a few minutes: replace them with the real ones.
                if (cfg.KeepLoadedSince == 8) a.Items.RemoveAll(i => i.Patterns.Any(p => p.Contains("armor-")));
                if (!a.Items.Any(i => i.Patterns.Any(p => p.Contains("armor-"))))
                {
                    if (a.Role == "lord") a.Items.AddRange(HolyOrderConfig.PlateArmour());
                    else if (a.Role == "man") a.Items.AddRange(HolyOrderConfig.PaddedArmour());
                    else if (a.Role == "ranger") a.Items.AddRange(HolyOrderConfig.LeatherArmour());
                }
            }
            cfg.KeepLoadedSince = 9;
        }
        // 0.8.129/0.8.130 (Bill 12-09): shields in the founding kit for nobles and men-at-arms (0.8.130: the real 1.22.7 codes
        // and attributes replace 0.8.129's guesses).
        if (cfg.KeepLoadedSince < 11)
        {
            foreach (var a in cfg.FoundingArms ?? new())
            {
                if (a.Role is not ("lord" or "man")) continue;
                a.Items.RemoveAll(i => i.Patterns.Any(p => p.Contains("shield-")) && i.Attributes == null);
                if (!a.Items.Any(i => i.Patterns.Any(p => p.Contains("shield-")))) a.Items.Add(a.Role == "lord" ? HolyOrderConfig.NobleShield() : HolyOrderConfig.ManShield());
            }
            cfg.KeepLoadedSince = 11;
        }
        if (cfg.KeepLoadedSince < 5) cfg.KeepLoadedSince = 5; // also marks the 0.8.26 sticks, 0.8.33 reeds, 0.8.34 chest and 0.8.40 kinds migrations done
        if (cfg.PolicyMigrated < 6) cfg.PolicyMigrated = 6; // 0.8.148 prospecting pick milestone
        if (cfg.PolicyMigrated < 5) cfg.PolicyMigrated = 5; // 0.8.146 "meal" craft method
        if (cfg.PolicyMigrated < 7 && cfg.CraftMethods != null && !cfg.CraftMethods.Contains("oven")) cfg.CraftMethods.Add("oven");
        if (cfg.PolicyMigrated < 7) cfg.PolicyMigrated = 7; // 0.8.157 clay oven bread
        if (cfg.PolicyMigrated < 4) cfg.PolicyMigrated = 4; // 0.8.145 halite first among the resource kinds
        if (cfg.PolicyMigrated < 3) cfg.PolicyMigrated = 3; // 0.8.45 equipment lists, 0.8.48 food blocks, 0.8.73 founding animal codes (own counter, so it can't clash with KeepLoadedSince numbers in other branches)
        if (!cfg.CapsLifted)
        {
            if (cfg.MaxFiefs > 0) cfg.MaxFiefs = -1;
            if (cfg.MaxWaystationsPerRoad > 0) cfg.MaxWaystationsPerRoad = -1;
            if (cfg.MaxOutlawBands > 0) cfg.MaxOutlawBands = -1;
            if (cfg.PopulationHardCap > 0) cfg.PopulationHardCap = -1;
            if (cfg.Cults != null && cfg.Cults.MaxCults > 0) cfg.Cults.MaxCults = -1;
            cfg.CapsLifted = true;
        }
        ModCompat.ApplyToConfig(cfg);
        api.StoreModConfig(cfg, "holyorder.json");
        return cfg;
    }

    /// <summary>
    /// The roll of arms that ashenregalia makes cloth for (banners, tabards). New houses take arms from it; houses
    /// raised before it existed are confirmed in roll arms once, the Order's first and the realms' by the same name.
    /// </summary>
    private void LoadArmsRoll(ICoreAPI api)
    {
        Heraldry.Roll = new();
        if (!api.ModLoader.IsModEnabled("ashenregalia")) return;
        try
        {
            var asset = api.Assets.TryGet(new AssetLocation("ashenregalia", "config/arms-roll.json"));
            if (asset == null) { api.Logger.Warning("[HolyOrder] ashenregalia has no arms roll; houses keep arms without banners."); return; }
            var arr = Newtonsoft.Json.Linq.JArray.Parse(asset.ToText());
            Heraldry.Roll = arr.Select(t => new ArmsRollEntry((string)t["code"], (string)t["blazon"])).Where(r => !string.IsNullOrEmpty(r.Code) && !string.IsNullOrEmpty(r.Blazon)).ToList();
        }
        catch (Exception e) { api.Logger.Error("[HolyOrder] Could not read the arms roll: {0}", e.Message); return; }
        if (state == null) return;
        var rng = new HolyOrder.Core.Rng(Environment.TickCount);
        int n = Heraldry.Confirm(state.Houses.Values, rng);
        foreach (var k in kingdoms)
        {
            foreach (var h in k.State.Houses.Values)
                if (Heraldry.CodeOf(h.Arms) == null && state.Houses.TryGetValue(h.Surname, out var oh) && Heraldry.CodeOf(oh.Arms) != null) { h.Arms = oh.Arms; n++; }
            n += Heraldry.Confirm(k.State.Houses.Values, rng);
        }
        api.Logger.Notification("[HolyOrder] Arms roll: {0} arms with cloth; {1} houses confirmed in new arms.", Heraldry.Roll.Count, n);
    }

    /// <summary>", next Camp 12/80 placed (dig 3/20)": how far the stage being built has come.</summary>
    /// <summary>
    /// The benchmark line (Bill's plan, item 1): everything a fixed-seed run needs to say whether a build is better.
    /// The first line is key=value pairs for a script to read; the rest is for people.
    /// </summary>
    private string Score()
    {
        if (Master == null) return "No Grand Master.";
        double now = sapi.World.Calendar.TotalDays;
        double age = state.FoundedDays >= 0 ? now - state.FoundedDays : 0;
        int alive = 0, idle = 0, fighting = 0, resting = 0, hungry = 0, carrying = 0, missing = 0;
        double packFood = 0, farFood = 0;
        var homeC = HomeCenter;
        var reasons = new Dictionary<string, int>();
        foreach (var id in state.Knights.Keys)
        {
            if (sapi.World.GetEntityById(id) is not EntityKnight { Alive: true } ek) { missing++; continue; }
            alive++;
            var br = ek.GetBehavior<EntityBehaviorKnightBrain>();
            if (br != null && br.Satiety < Config.MaxSatiety * 0.3f) hungry++;
            double pf = Items.Slots(ek.KnightInv.Inventory, KnightSlots.FirstCarry).Where(s => !s.Empty).Sum(s => (double)Items.Satiety(s.Itemstack, sapi.World, ek) * s.StackSize);
            if (pf > 0) { carrying++; packFood += pf; if (homeC != null && ek.Pos.XYZ.HorizontalSquareDistanceTo(homeC) > 96 * 96) farFood += pf; }
            var o = br?.Order;
            if (o == null || br.Finished || br.Failure != null) idle++;
            else if (o.Kind == OrderKind.Fight) fighting++;
            else if (o.Kind == OrderKind.Rest) resting++;
            string r = o == null ? "(none)" : $"{o.Kind}: {o.Reason}" + (br.Failure != null ? " [failed]" : "");
            reasons[r] = reasons.GetValueOrDefault(r) + 1;
        }
        int deaths = state.DeathCauses.Values.Sum();
        int stage = state.CompletedStage, placed = 0, total = 0;
        if (state.Layout != null && stage + 1 >= 0 && stage + 1 < state.Layout.Count)
        {
            var pl = state.Layout[stage + 1].Placements;
            total = pl.Count; placed = pl.Count(p => state.Placed.Contains(FactionState.Key(p.Pos)));
        }
        int food = lastStock != null && lastStock.TryGetValue(EquipmentPolicy.FoodKey, out var fv) ? fv : 0;
        double idleShare = alive > 0 ? idle / (double)alive : 0;
        var head = $"score age={age:0.00} alive={alive} dead={deaths} home={(state.Home != null ? 1 : 0)} stage={stage} placed={placed}/{total} chest={(HomeChest != null ? 1 : 0)} " +
                   $"idle={idleShare:0.00} fighting={fighting} resting={resting} food={food} stuck={Master.StuckCount} stuckdropped={Master.StuckDropped} notloaded={missing} unloadedsince={Unloaded}";
        var lines = new List<string> { head };
        lines.Add("Deaths: " + (deaths == 0 ? "none" : string.Join(", ", state.DeathCauses.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}"))));
        lines.Add($"Hunger: {hungry} hungry; food in packs {packFood:0} carried by {carrying}, {farFood:0} of it more than 96 from home");
        lines.Add("Stuck on: " + string.Join("; ", Master.StuckByOrder.Take(6).Select(kv => $"{kv.Key} x{kv.Value}")));
        {
            var rd = state.Knights.Values.Where(p => p.Ranger).Select(p => sapi.World.GetEntityById(p.EntityId)).OfType<EntityKnight>()
                .Select(e => homeC == null ? 0 : Math.Sqrt(e.Pos.XYZ.HorizontalSquareDistanceTo(homeC))).OrderBy(d => d).ToList();
            var (untold, carriers) = Master.FindsUntold;
            lines.Add($"Rangers: {rd.Count} loaded, from home median {(rd.Count > 0 ? rd[rd.Count / 2] : 0):0} max {(rd.Count > 0 ? rd[^1] : 0):0}; finds carried {untold} by {carriers}, reported {Master.FindsReported}; known: "
                      + string.Join(", ", state.Resources.GroupBy(r => r.Kind).Where(g => g.Key is "flint" or "knapstone" or "clay" or "reeds" or "peat" or "copper" or "tin" or "ore" or "game" or "ruin" or "cave").Select(g => $"{g.Key} {g.Count()}")));
        }
        lines.Add("Doing: " + string.Join("; ", reasons.OrderByDescending(kv => kv.Value).Take(8).Select(kv => $"{kv.Key} x{kv.Value}")));
        return string.Join("\n", lines);
    }

    private string StageProgress()
    {
        int next = state.CompletedStage + 1;
        if (state.Layout == null || next < 0 || next >= state.Layout.Count) return "";
        var pl = state.Layout[next].Placements;
        int done = pl.Count(p => state.Placed.Contains(FactionState.Key(p.Pos)));
        var digs = pl.Where(p => MaterialRules.IsDig(p.Material)).ToList();
        int dug = digs.Count(p => state.Placed.Contains(FactionState.Key(p.Pos)));
        return $", next {state.Layout[next].Name} {done}/{pl.Count} placed (dig {dug}/{digs.Count})";
    }

    private void OnLoaded()
    {
        var bytes = sapi.WorldManager.SaveGame.GetData(SaveKey);
        state = null;
        if (bytes != null)
        {
            try { state = JsonConvert.DeserializeObject<FactionState>(System.Text.Encoding.UTF8.GetString(bytes), JsonSettings); }
            catch (Exception e) { sapi.Logger.Error("[HolyOrder] Could not read saved state ({0}). Starting fresh.", e.Message); }
        }
        state ??= new FactionState();
        if (state.Home is BlockPos3 h) FindHomeChest();
        kingdoms.Clear();
        var kb = sapi.WorldManager.SaveGame.GetData(KingdomsKey);
        if (kb != null)
        {
            try
            {
                foreach (var ks in JsonConvert.DeserializeObject<List<FactionState>>(System.Text.Encoding.UTF8.GetString(kb), JsonSettings) ?? new())
                {
                    var f = NewFaction(ks);
                    kingdoms.Add(f);
                    cur = f; FindHomeChest(); cur = order;
                }
            }
            catch (Exception e) { sapi.Logger.Error("[HolyOrder] Could not read the rebel kingdoms ({0}); they are lost.", e.Message); }
        }

        // Re-force the columns kept loaded last session, otherwise knights out of player range never load again.
        var forced = sapi.WorldManager.SaveGame.GetData(SaveKey + "-forced");
        if (forced != null && Config.KeepLoadedRadius > 0)
            foreach (var key in JsonConvert.DeserializeObject<long[]>(System.Text.Encoding.UTF8.GetString(forced)) ?? Array.Empty<long>())
                if (forcedColumns.TryAdd(key, sapi.World.ElapsedMilliseconds / 1000.0))
                    sapi.WorldManager.LoadChunkColumnPriority((int)(key >> 32), (int)(uint)key, new ChunkLoadOptions { KeepLoaded = true });
    }

    private static readonly JsonSerializerSettings JsonSettings = new() { TypeNameHandling = TypeNameHandling.None, ObjectCreationHandling = ObjectCreationHandling.Replace };

    private Lessons lessonsBook;
    /// <summary>The lessons file, shared by every Order and kingdom on the server (holyorder-lessons.json in ModConfig).</summary>
    private Lessons LessonsBook()
    {
        if (lessonsBook != null) return lessonsBook;
        try { lessonsBook = sapi.LoadModConfig<Lessons>("holyorder-lessons.json"); } catch (Exception e) { sapi.Logger.Warning("[HolyOrder] lessons file unreadable, starting afresh: {0}", e.Message); }
        return lessonsBook ??= new Lessons();
    }
    private void SaveLessons(bool carryThreats)
    {
        if (lessonsBook == null) return;
        if (carryThreats) try { Master?.CarryThreats(); } catch { }
        if (lessonsBook.TakeDirty()) try { sapi.StoreModConfig(lessonsBook, "holyorder-lessons.json"); } catch (Exception e) { sapi.Logger.Warning("[HolyOrder] lessons not saved: {0}", e.Message); }
    }

    private void Save()
    {
        SaveLessons(carryThreats: true);
        if (state == null) return;
        sapi.WorldManager.SaveGame.StoreData(SaveKey, System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(state, JsonSettings)));
        sapi.WorldManager.SaveGame.StoreData(KingdomsKey, System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(kingdoms.Select(k => k.State).ToList(), JsonSettings)));
        sapi.WorldManager.SaveGame.StoreData(SaveKey + "-forced", System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(forcedColumns.Keys.ToArray())));
    }

    // ------------------------------------------------------------------ the think loop

    private IEnumerable<EntityKnight> LoadedKnights() =>
        sapi.World.LoadedEntities.Values.OfType<EntityKnight>().Where(k => k.Alive && !Sense.Blighted(k));

    /// <summary>
    /// Murmur 0.5 (Murmur thread, 12-08): one of ours fully taken keeps his body and walks on as the Murmur's. To the
    /// Order he is dead (the same report as a death by the Murmur: mourned, off every roster and job), his body is no
    /// longer driven by us (Murmur's own AI tasks drive it), and he is seen as a thrall from now on.
    /// </summary>
    private void TakenByTheMurmur()
    {
        foreach (var k in sapi.World.LoadedEntities.Values.OfType<EntityKnight>())
        {
            if (!k.Alive || !Sense.Blighted(k) || !takenSeen.Add(k.EntityId)) continue;
            var f = FactionOf(k.EntityId);
            if (f.State == null) continue;
            bool member = f.State.Knights.ContainsKey(k.EntityId);
            if (!member && !f.State.Outlaws.ContainsKey(k.EntityId)) continue;
            k.GetBehavior<EntityBehaviorKnightBrain>()?.Release();
            if (member)
            {
                f.Deaths.Add(new DeathReport(k.EntityId, WorldSense.V(k.Pos), "murmur:blight", "thrall", "the Murmur", null));
                f.State.DeathCauses["the Murmur"] = f.State.DeathCauses.GetValueOrDefault("the Murmur") + 1;
            }
            else f.State.Outlaws.Remove(k.EntityId);
            sapi.Logger.Notification("[HolyOrder] death: {0} taken by the Murmur at {1:0},{2:0},{3:0} (body kept; now the Murmur's)", k.EntityId, k.Pos.X, k.Pos.Y, k.Pos.Z);
        }
    }
    private readonly HashSet<long> takenSeen = new();
    /// <summary>Each member's health at his last snapshot (and when), for the death-state log line.</summary>
    private readonly Dictionary<long, (float hp, double at)> lastHealth = new();

    /// <summary>
    /// No chest yet: a man beside a store-keeper at the camp hands him the food he carries beyond a day's eating for
    /// himself (real items, pack to pack). The hungry then find it all in one place.
    /// </summary>
    private void HandOverFood(List<EntityKnight> knights)
    {
        if (HomeChest != null || Master.StoreKeepers.Count == 0 || HomeCenter is not Vec3d home) return;
        foreach (var keeper in knights.Where(k => Master.StoreKeepers.Contains(k.EntityId) && k.Pos.XYZ.HorizontalSquareDistanceTo(home) < 10 * 10))
        {
            var keep = Items.Slots(keeper.KnightInv.Inventory, KnightSlots.FirstCarry).ToList();
            foreach (var other in knights.Where(o => o != keeper && !Master.StoreKeepers.Contains(o.EntityId) && o.Pos.XYZ.SquareDistanceTo(keeper.Pos.XYZ) < 5 * 5))
            {
                double mine = 0;
                foreach (var s in Items.Slots(other.KnightInv.Inventory, KnightSlots.FirstCarry).Where(s => !s.Empty).ToList())
                {
                    float sat = Items.Satiety(s.Itemstack, sapi.World, other);
                    if (sat <= 0) continue;
                    // He keeps about a day's food for himself, the rest goes into the stores.
                    double stackSat = sat * s.StackSize;
                    if (mine + stackSat <= Config.SatietyPerDay) { mine += stackSat; continue; }
                    int keepN = (int)Math.Max(0, (Config.SatietyPerDay - mine) / sat);
                    mine += keepN * sat;
                    int give = s.StackSize - keepN;
                    if (give <= 0) continue;
                    var st = s.TakeOut(give);
                    var left = Items.Give(keep, st, sapi.World);
                    if (left != null) Items.Give(new[] { s }, left, sapi.World); // the keeper's pack is full: he keeps it
                    s.MarkDirty();
                }
            }
        }
    }

    private int thinkCount;
    private long nameTagTurn;
    private void Think(float dt)
    {
        try { TakenByTheMurmur(); } catch (Exception e) { if (surveyErrorsLogged.Add("murmur-taken")) sapi.Logger.Warning("[HolyOrder] murmur check failed: {0}", e.Message); }
        if (thinkCount % 50 == 0) SaveLessons(carryThreats: false);
        // With no headroom, the brains think every other second unless a battle is on.
        if (Gov.Factor < 0.3 && ++thinkCount % 2 == 1 && AllFactions().All(f => f.Master?.Marshal.Current == null)) return;
        Watchdog.Enter("Think (snapshot)");
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try { RefreshPlayerDistances(); HearTheMurmur(); ThinkInner(); }
        finally
        {
            Watchdog.Exit();
            OuterMs["bodies (per s)"] = OuterMs.TryGetValue("bodies (per s)", out var ob) ? ob * 0.8 + BodyMs * 0.2 : BodyMs;
            OuterMs["of which path searches"] = OuterMs.GetValueOrDefault("of which path searches") * 0.8 + PathMs * 0.2;
            PathsPerSecond = PathsPerSecond * 0.8 + PathCount * 0.2; PathMs = 0; PathCount = 0;
            foreach (var key in BodyParts.Keys.Union(bodyPartsNow.Keys).ToList())
                BodyParts[key] = BodyParts.GetValueOrDefault(key) * 0.8 + bodyPartsNow.GetValueOrDefault(key) * 0.2;
            bodyPartsNow.Clear();
            Gov.Report("holyorder", System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds + BodyMs); BodyMs = 0;
        }
    }

    private void ThinkInner()
    {
        if (order.Master == null || order.State == null) return;
        var all = LoadedKnights().ToList();
        var kingdomIds = kingdoms.SelectMany(f => f.State.Knights.Keys).ToHashSet();
        foreach (var f in AllFactions().ToList())
        {
            if (f.Master == null) continue;
            cur = f;
            try { ThinkFaction(f == order ? all.Where(k => !kingdomIds.Contains(k.EntityId)).ToList() : all.Where(k => f.State.Knights.ContainsKey(k.EntityId)).ToList()); }
            catch (Exception e) when (f != order) { sapi.Logger.Error("[HolyOrder] {0} could not think: {1}", f.State.Name, e); }
            finally { cur = order; }
        }
        SyncKingdoms();
        PublishTerritories();
        ReleaseColumns();
    }

    /// <summary>
    /// For other mods (wyrmbond's ork clans) without a DLL reference: the Order's and its realms' lands, as
    /// List&lt;double[]&gt; {x, z, radius, dimension} in sapi.ObjectCache["holyorder.territories"]. Refreshed every think.
    /// </summary>
    private void PublishTerritories()
    {
        var list = new List<double[]>();
        foreach (var f in AllFactions())
            if (f.Master != null)
                foreach (var c in f.Master.Territory()) list.Add(new[] { c.Center.X, c.Center.Z, c.Radius, 0.0 });
        sapi.ObjectCache["holyorder.territories"] = list;
    }

    private void ThinkFaction(List<EntityKnight> knights)
    {
        if (knights.Count == 0 && state.Knights.Count == 0) return;
        if (Config.KeepLoadedRadius > 0)
        {
            // Asked for again 5 s after the unload, not on the next think: reloaded at once, the column's saved men came back
            // while their old bodies were still on the books ("duplicate entityid" for knight 117, bench08116) and the game
            // dropped them, so they never returned (notloaded=9 at the end).
            long nowR = sapi.World.ElapsedMilliseconds;
            foreach (var ((rx, rz), at) in reloadAt.ToList())
            {
                if (nowR - at < 5000) continue;
                reloadAt.Remove((rx, rz));
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                        Hold(rx + dx, rz + dz);
            }
            foreach (var k in knights)
            {
                // A man on the move gets a wider ring: a column asked for is loaded a moment later, not at once, and a
                // man running from a fight crossed into one still loading (bench0881: three unloaded on the flight path
                // with their column already asked for).
                var ok = k.GetBehavior<EntityBehaviorKnightBrain>()?.Order?.Kind;
                bool moving = ok is OrderKind.MoveTo or OrderKind.Fight or OrderKind.Patrol or OrderKind.Scout or OrderKind.Explore or OrderKind.Hunt;
                KeepLoadedAround(k.Pos.XYZ, moving ? 2 : 1);
                lastSeenAt[k.EntityId] = k.Pos.XYZ;
            }
            // A member on the roll whose body is not in the world: load the ground where he was last seen, so that if
            // the game saved him there he comes back (bench0878). Once a minute; dead men are off the roll already.
            if (sapi.World.ElapsedMilliseconds - lastRecall > 60_000)
            {
                lastRecall = sapi.World.ElapsedMilliseconds;
                var here = knights.Select(k => k.EntityId).ToHashSet();
                foreach (var id in state.Knights.Keys.Concat(state.Outlaws.Keys))
                    if (!here.Contains(id) && lastSeenAt.TryGetValue(id, out var where)) KeepLoadedAround(where);
            }
            if (state.Home is BlockPos3 hk) KeepLoaded(new Vec3d(hk.X, hk.Y, hk.Z));
            foreach (var fief in state.Fiefs) KeepLoaded(new Vec3d(fief.Center.X, fief.Center.Y, fief.Center.Z));
        }

        // Knights whose chunk is unloaded keep their profile; we only command loaded ones.
        if (cur == order)
            foreach (var k in knights.ToList())
            {
                if (state.Knights.ContainsKey(k.EntityId) || state.Outlaws.ContainsKey(k.EntityId)) continue;
                // A body nobody has on record: before 0.8.20 it was taken in. But bodies left unloaded when the Order
                // was reset came back on the next founding and were counted in (local runs grew 100 -> 212 -> 345).
                if (state.FoundingId != null && k.WatchedAttributes.GetString(FoundingAttr) != state.FoundingId)
                {
                    k.Die(EnumDespawnReason.Removed);
                    knights.Remove(k);
                    if (++orphansRemoved % 10 == 1) sapi.Logger.Notification("[HolyOrder] Removed {0} bodies left over from an Order that was reset.", orphansRemoved);
                    continue;
                }
                Master.RegisterKnight(k.EntityId, sapi.World.Calendar.TotalDays, IsFemale(k));
            }

        long tOuter = System.Diagnostics.Stopwatch.GetTimestamp();
        var stock = CountStock(knights);
        lastStock = stock;
        if (fieldTimer-- <= 0) { fieldTimer = 10; fieldStatus = SurveyFields(); }
        // Slower surveys, staggered so no single second does all of them.
        surveyTick++;
        // Each survey on its own: one throwing (live 0.8.29: "survey failed: Object reference...") must not starve the rest.
        Try("stations", () => { if (surveyTick % 5 == 0) stationsBuilt = survey.StationsBuilt(state); });
        Try("cellar", () => { if (surveyTick % 5 == 3) state.Cellar = survey.Cellar(state); });
        Try("animals", () => { if (surveyTick % 5 == 1) animals = survey.Animals(knights.Where(k => k.Alive && k.World != null), state.Home); });
        Try("traders", () => { if (surveyTick % 30 == 7 && Config.TradeWithTraders) traders = survey.Traders(state.Home); });
        Try("boats", () => { if (surveyTick % 5 == 2) boats = survey.Boats(knights.Where(k => k.Alive && k.World != null), state.Home); });
        Try("water", () => { if (surveyTick % 20 == 3) (waterSeen, shore) = survey.Water(knights.Where(k => k.Alive && k.World != null), state.Home); });
        Try("structures", () => { if (surveyTick % 30 == 4) structures = survey.Structures(knights.Where(k => k.Alive && k.World != null), state); });
        Try("blight", () => { if (surveyTick % 5 == 0) blight = Blight.Survey(sapi, knights); });
        void Try(string name, Action a)
        {
            try { a(); }
            catch (Exception e)
            {
                // The whole trace once per survey, so the cause can be found from a server log; after that one line.
                if (surveyErrorsLogged.Add(name)) sapi.Logger.Warning("[HolyOrder] survey {0} failed: {1}", name, e);
                else if (++surveyErrors % 50 == 1) sapi.Logger.Warning("[HolyOrder] survey {0} failed again: {1}", name, e.Message);
            }
        }
        foreach (var (liquid, n) in state.Cellar) stock[liquid] = (stock.TryGetValue(liquid, out int have) ? have : 0) + n;
        Outer("stock+surveys", ref tOuter);
        var seenNow = TagFactions(Sense.Perceive(knights, new HashSet<long>(state.Knights.Keys), attackers, sapi.World.ElapsedMilliseconds / 1000.0));
        ParleyStances(seenNow);
        Outer("perceive", ref tOuter);
        var snap = new WorldSnapshot
        {
            TotalDays = sapi.World.Calendar.TotalDays,
            HourOfDay = sapi.World.Calendar.HourOfDay,
            Year = sapi.World.Calendar.Year,
            DayOfYear = sapi.World.Calendar.DayOfYear,
            DaysPerMonth = sapi.World.Calendar.DaysPerMonth,
            Season = SeasonAtHome(),
            SowableSeeds = SowableAtHome(stock),
            StormInDays = StormInDays(out bool stormActive),
            StormActive = stormActive,
            RealSeconds = sapi.World.ElapsedMilliseconds / 1000.0,
            HomeNoPathRecent = HomeNoPathRecent(),
            Vendettas = Vendettas(),
            LairsSeen = LairsSeen(knights),
            OrkClans = OrkClans(),
            OrkEnvoys = OrkEnvoysSeen(knights),
            OrkMusters = OrkMustersSeen(knights),
            Knights = knights.Select(KnightStateOf).ToList(),
            Sightings = seenNow,
            NewResources = newResources.ToList(),
            SiteCandidates = siteCandidates,
            Stockpile = stock,
            HomeChestExists = HomeChest != null,
            ChestStock = ChestStock(),
            FieldsUntilled = fieldStatus.untilled,
            FieldsEmpty = fieldStatus.empty,
            FieldsRipe = fieldStatus.ripe,
            FieldsHungry = fieldStatus.hungry,
            Deaths = deaths.ToList(),
            Kills = kills.ToList(),
            DamageDealt = damageDealt,
            DamageTaken = damageTaken,
            StationsBuilt = stationsBuilt,
            Animals = animals,
            Boats = boats,
            Structures = structures,
            WaterSeen = waterSeen,
            ShoreNearHome = shore,
            Blight = blight,
            TitheChestItems = tithe.Watch(state),
            FiefStock = FiefStock(knights),
            Traders = traders,
            PlayerCamps = PlayerCamps()
        };
        newResources.Clear(); deaths.Clear(); kills.Clear(); damageDealt = damageTaken = 0;

        Outer("snapshot", ref tOuter);
        Watchdog.Enter("GrandMaster.Think");
        Master.Headroom = Gov.Factor;
        var result = Master.Think(snap, Sense);
        try { HandOverFood(knights); } catch (Exception e) { if (surveyErrorsLogged.Add("stores")) sapi.Logger.Warning("[HolyOrder] handing food to the stores failed: {0}", e.Message); }
        Outer("brain", ref tOuter);
        Watchdog.Enter("Think (applying orders)");

        if (result.RequestSiteSurveyAround is V3 around)
            siteCandidates = Sense.SurveySites(around, state.Doctrine, snap.TotalDays)
                .Where(c => !Sense.HoleNear(new BlockPos(c.Center.X, c.Center.Y, c.Center.Z, 0), Master?.ShaftKeepAway ?? 10)).ToList(); // no camp over a shaft (further once learned)
        if (state.Home != null) siteCandidates = new();

        foreach (var (id, order) in result.Orders)
        {
            var k = knights.FirstOrDefault(x => x.EntityId == id);
            k?.GetBehavior<EntityBehaviorKnightBrain>()?.SetOrder(order);
        }
        foreach (var (id, text) in result.Speech)
            if (knights.FirstOrDefault(x => x.EntityId == id) is EntityKnight speaker) Say(speaker, text);
        foreach (var (id, _, text) in result.Talk)
            if (knights.FirstOrDefault(x => x.EntityId == id) is EntityKnight asker) Say(asker, text, Config.TalkHearRange, GlobalConstants.GeneralChatGroup);

        if (result.WantsRecruit && cur == order) TryRecruit(knights, stock);
        foreach (var name in result.NewKingdoms) FoundKingdom(cur, name);
        foreach (var birth in result.Births) TryBirth(knights, birth);
        // Freed from an ork pen by our men (wyrmbond's marks: both removed means free).
        foreach (var id in result.FreeCaptives)
            if (knights.FirstOrDefault(k => k.EntityId == id) is EntityKnight freed)
            {
                freed.WatchedAttributes.RemoveAttribute("wyrmbondCaptiveOf");
                freed.WatchedAttributes.RemoveAttribute("wyrmbondPen");
                freed.WatchedAttributes.MarkPathDirty("wyrmbondCaptiveOf");
            }
        // Wyrmbond ork clans: answers to envoys and the Grand Master's word (truce or war).
        if (result.EnvoyAnswers.Count > 0 && sapi.ObjectCache.TryGetValue("wyrmbond.answerEnvoy", out var ae) && ae is Delegate answerEnvoy)
            foreach (var (eid, ans) in result.EnvoyAnswers) try { answerEnvoy.DynamicInvoke(eid, ans); } catch (Exception e) { sapi.Logger.Warning("[HolyOrder] answerEnvoy failed: {0}", e.InnerException?.Message ?? e.Message); }
        if (result.ClanDeclarations.Count > 0 && sapi.ObjectCache.TryGetValue("wyrmbond.orderDeclares", out var od) && od is Delegate declare)
            foreach (var (cid, word) in result.ClanDeclarations) try { declare.DynamicInvoke(cid, word); } catch (Exception e) { sapi.Logger.Warning("[HolyOrder] orderDeclares failed: {0}", e.InnerException?.Message ?? e.Message); }
        if (result.Feast.Count > 0) GiveFeast(knights, result.Feast);
        // Dovecotes eat real food from the stores (paid in lumps; unfed for long, the birds are lost).
        birdFeedOwed += result.BirdFeed.Sum(b => b.Satiety);
        if (birdFeedOwed >= 100)
        {
            if (PayFood(knights, (float)birdFeedOwed)) birdFeedOwed = 0;
            else if (birdFeedOwed > 1500) { Master.BirdsStarve(); birdFeedOwed = 0; }
        }
        foreach (var n in result.Notices)
            (sapi.World.AllOnlinePlayers.FirstOrDefault(p => p.PlayerName == n.PlayerName) as IServerPlayer)?.SendMessage(GlobalConstants.GeneralChatGroup, $"<strong>{state.Name}:</strong> {n.Text}", EnumChatType.Notification);
        Outer("apply orders", ref tOuter);
        // Name tags and outfits: a tenth of the people each think (they change rarely).
        nameTagTurn++;
        foreach (var k in knights) if ((k.EntityId + nameTagTurn) % 10 == 0) UpdateNameTag(k);
        Outer("name tags", ref tOuter);
        if (result.Focus != lastFocus && Config.DebugChat) sapi.Logger.Notification("[HolyOrder] {0} focus: {1}", state.Name, result.Focus);
        lastFocus = result.Focus;
    }

    /// <summary>Marks what is seen of another realm's people (the Order's men to a kingdom, a kingdom's to the Order).</summary>
    private List<Sighting> TagFactions(List<Sighting> seen)
    {
        if (kingdoms.Count == 0) return seen;
        foreach (var s in seen)
        {
            var f = FactionOf(s.EntityId);
            if (f == cur) continue;
            if (f != order || order.State.Knights.ContainsKey(s.EntityId)) s.Faction = f.State.Name;
        }
        return seen;
    }

    private Faction NewFaction(FactionState s)
    {
        var f = new Faction { State = s };
        f.Tithe = new Tithe(sapi, Config, () => f.Master);
        return f;
    }

    /// <summary>
    /// A band broke away as a kingdom: from now on it is a realm of its own with its own Grand Master. It takes what
    /// its founders knew (their realm's doctrine as it stood) and nothing else.
    /// </summary>
    private void FoundKingdom(Faction parent, string bandName)
    {
        if (!Config.RebelKingdoms) return;
        var ks = parent.Master.FoundKingdom(bandName, sapi.World.Calendar.TotalDays);
        if (ks == null) return;
        try { ks.Doctrine = JsonConvert.DeserializeObject<Doctrine>(JsonConvert.SerializeObject(parent.State.Doctrine, JsonSettings), JsonSettings) ?? new(); }
        catch (Exception) { ks.Doctrine = new(); }
        var f = NewFaction(ks);
        var prev = cur;
        cur = f;
        try { Master = NewMaster(); FindHomeChest(); }
        finally { cur = prev; }
        kingdoms.Add(f);
        sapi.Logger.Notification("[HolyOrder] {0} broke from {1} with {2} people.", ks.Name, parent.State.Name, ks.Knights.Count);
    }

    /// <summary>
    /// After every think: each kingdom's people are told to the realm it broke from (who are its rebels now). A
    /// kingdom whose band is gone there (it submitted, or was destroyed) dissolves; whoever is left takes to the woods.
    /// </summary>
    private void SyncKingdoms()
    {
        double now = sapi.World.Calendar.TotalDays;
        foreach (var f in kingdoms.ToList())
        {
            var parent = AllFactions().FirstOrDefault(p => p != f && p.State?.Name == f.State.ParentFaction);
            if (parent?.Master == null || f.State.BandName == null) continue; // its old liege is gone: it simply goes on
            var seat = f.State.Home is BlockPos3 h ? new V3(h.X, h.Y, h.Z) : default;
            if (parent.Master.SyncKingdom(f.State.BandName, f.State.Knights.Values.ToList(), seat, f.State.GrandMasterId, now)) continue;
            kingdoms.Remove(f);
            parent.Master.TakeRemnants(f.State.BandName, f.State.Knights.Values.ToList(), seat, now);
            foreach (var sub in kingdoms.Where(x => x.State.ParentFaction == f.State.Name)) sub.State.ParentFaction = parent.State.Name;
            sapi.Logger.Notification("[HolyOrder] {0} is no more.", f.State.Name);
        }
    }

    private KnightState KnightStateOf(EntityKnight k)
    {
        var brain = k.GetBehavior<EntityBehaviorKnightBrain>();
        var hb = k.GetBehavior<EntityBehaviorHealth>();
        var inv = k.KnightInv.Inventory;
        var all = Items.Slots(inv).Where(s => !s.Empty).ToList();
        var right = k.RightHandItemSlot;
        var weapon = Weapons.Profile(k, right);
        var sidearmSlot = Items.Slots(inv, KnightSlots.FirstCarry).FirstOrDefault(s => !s.Empty && Weapons.IsWeapon(s.Itemstack));
        int armour = new[] { KnightSlots.Head, KnightSlots.Body, KnightSlots.Legs }.Count(i => !inv[i].Empty);
        bool Has(EnumTool t) => all.Any(s => Weapons.ToolOf(s.Itemstack) == t);
        if (hb != null && hb.Health > 0) lastHealth[k.EntityId] = (hb.Health, sapi.World.ElapsedMilliseconds / 1000.0);
        return new KnightState
        {
            EntityId = k.EntityId,
            Pos = WorldSense.V(k.Pos),
            Health = hb?.Health ?? 15,
            MaxHealth = hb?.MaxHealth ?? 15,
            Alive = k.Alive,
            Weapon = weapon.Class == WeaponClass.None && sidearmSlot != null ? Weapons.Profile(k, sidearmSlot) : weapon,
            Sidearm = sidearmSlot != null ? Weapons.Profile(k, sidearmSlot) : null,
            HasShield = k.LeftHandItemSlot?.Itemstack?.ItemAttributes?["shield"].Exists == true,
            RealWeapon = all.Any(s => Weapons.IsWeapon(s.Itemstack) && (s.Itemstack.Collectible is ItemBow || Weapons.IsFirearm(s.Itemstack)
                                      || s.Itemstack.Collectible.Tool is EnumTool.Sword or EnumTool.Spear or EnumTool.Club
                                      || s.Itemstack.Collectible.Tool == null && s.Itemstack.Collectible.Code.Path.StartsWith("blade-"))),
            ArmorCoverage = armour / 3.0,
            Satiety = (brain?.Satiety ?? Config.MaxSatiety) / Config.MaxSatiety,
            FreeSlots = k.KnightInv.FreeCarrySlots(),
            HasAxe = Has(EnumTool.Axe),
            HasPickaxe = Has(EnumTool.Pickaxe),
            HasShovel = Has(EnumTool.Shovel),
            HasKnife = Has(EnumTool.Knife),
            HasHoe = Has(EnumTool.Hoe),
            PackFood = Items.Slots(k.KnightInv.Inventory, KnightSlots.FirstCarry).Where(s => !s.Empty).Sum(s => (double)Items.Satiety(s.Itemstack, sapi.World, k) * s.StackSize),
            Carried = all.GroupBy(s => Items.Key(s.Itemstack)).ToDictionary(g => g.Key, g => g.Sum(s => s.StackSize)),
            MountId = k.MountedOn?.Entity is EntityBoat ? null : k.MountedOn?.Entity?.EntityId,
            InBoat = k.MountedOn?.Entity is EntityBoat,
            Infection = Blight.InfectionOf(k),
            // wyrmbond (soft dependency): a man taken by an ork clan and held in its pen.
            Captive = !string.IsNullOrEmpty(k.WatchedAttributes.GetString("wyrmbondCaptiveOf")),
            Pen = k.WatchedAttributes.GetTreeAttribute("wyrmbondPen") is ITreeAttribute pen && pen.HasAttribute("x")
                ? new V3(pen.GetDouble("x"), pen.GetDouble("y"), pen.GetDouble("z")) : null,
            Female = IsFemale(k),
            Livery = new HashSet<string>(Items.Slots(k.KnightInv.Inventory).Where(x => !x.Empty && Config.IsLiveryItem(x.Itemstack.Collectible.Code.ToString())).Select(x => x.Itemstack.Collectible.Code.ToString())),
            CurrentJobId = brain?.Order?.Id,
            JobFinishedOrFailed = brain?.Finished ?? true,
            LastJobFailure = brain?.Failure
        };
    }

    private Dictionary<string, int> CountStock(List<EntityKnight> knights)
    {
        var stock = new Dictionary<string, int>();
        float satiety = 0;
        void AddSlot(ItemSlot s, Entity forE)
        {
            if (s.Empty) return;
            Items.Add(stock, s.Itemstack);
            satiety += Items.Satiety(s.Itemstack, sapi.World, forE) * s.StackSize;
        }
        foreach (var k in knights) foreach (var s in Items.Slots(k.KnightInv.Inventory)) AddSlot(s, k);
        if (HomeChest != null && Items.ContainerAt(sapi.World, HomeChest) is IInventory chest)
            foreach (var s in Items.Slots(chest)) AddSlot(s, knights.FirstOrDefault());
        else HomeChest = null;
        // The cellar's stores are the Order's too.
        if (CellarOf(state) is BlockPos cel && Items.ContainerAt(sapi.World, cel) is IInventory cellarInv)
            foreach (var s in Items.Slots(cellarInv)) AddSlot(s, knights.FirstOrDefault());
        stock[EquipmentPolicy.FoodKey] = (int)satiety;
        return stock;
    }

    /// <summary>The motherhouse's cellar stores (0.8.139: the hall stage's dug cellar, its chest spot tagged), once a container stands there.</summary>
    public BlockPos CellarChestFor(EntityKnight k)
    {
        var state = FactionOf(k.EntityId).State;
        if (state != null && state.Knights.TryGetValue(k.EntityId, out var p) && p.FiefName != null) return null; // a fief keeps its own
        return CellarOf(state);
    }

    private BlockPos CellarOf(FactionState st)
    {
        if (st == null || !st.CellarChestPlanned || st.Layout.Count <= 3) return null;
        var spot = st.Layout[3].Placements.FirstOrDefault(x => x.Tag == HolyOrder.Core.Building.CastlePlanner.CellarChestTag);
        if (spot == null) return null;
        var bp = new BlockPos(spot.Pos.X, spot.Pos.Y, spot.Pos.Z, 0);
        return Items.ContainerAt(sapi.World, bp) != null ? bp : null;
    }

    /// <summary>The chest a member fetches from and stores into: his fief's own chest once it stands, else the motherhouse's.</summary>
    public BlockPos ChestFor(EntityKnight k)
    {
        var realm = FactionOf(k.EntityId);
        var state = realm.State;
        if (state != null && state.Knights.TryGetValue(k.EntityId, out var p) && p.FiefName != null
            && state.Fiefs.FirstOrDefault(f => f.Name == p.FiefName) is Fief f
            && f.Layout.FirstOrDefault()?.Placements.FirstOrDefault(x => x.Material == Material.Chest) is Placement c
            && state.Placed.Contains(FactionState.Key(c.Pos)))
        {
            var bp = new BlockPos(c.Pos.X, c.Pos.Y, c.Pos.Z, 0);
            if (Items.ContainerAt(sapi.World, bp) != null) return bp;
        }
        if (state != null && state.Outlaws.ContainsKey(k.EntityId))
        {
            // A rebel lives off his own castle's stores; a brigand has no chest at all.
            var hold = state.Bands.FirstOrDefault(b => b.Members.Contains(k.EntityId))?.Hold;
            var hc = hold?.Layout.FirstOrDefault()?.Placements.FirstOrDefault(x => x.Material == Material.Chest);
            if (hc == null) return null;
            var hp = new BlockPos(hc.Pos.X, hc.Pos.Y, hc.Pos.Z, 0);
            return Items.ContainerAt(sapi.World, hp) != null ? hp : null;
        }
        return realm.HomeChest;
    }

    private Dictionary<string, Dictionary<string, int>> FiefStock(List<EntityKnight> knights)
    {
        var all = new Dictionary<string, Dictionary<string, int>>();
        foreach (var f in state.Fiefs)
        {
            if (f.Layout.FirstOrDefault()?.Placements.FirstOrDefault(x => x.Material == Material.Chest) is not Placement c || !state.Placed.Contains(FactionState.Key(c.Pos))) continue;
            if (Items.ContainerAt(sapi.World, new BlockPos(c.Pos.X, c.Pos.Y, c.Pos.Z, 0)) is not IInventory inv) continue;
            var stock = new Dictionary<string, int>();
            float sat = 0;
            foreach (var s in Items.Slots(inv).Where(s => !s.Empty)) { Items.Add(stock, s.Itemstack); sat += Items.Satiety(s.Itemstack, sapi.World, knights.FirstOrDefault()) * s.StackSize; }
            stock[EquipmentPolicy.FoodKey] = (int)sat;
            all[f.Name] = stock;
        }
        return all;
    }

    /// <summary>Chunk columns we hold loaded, with the real second someone last needed each.</summary>
    private readonly Dictionary<long, double> forcedColumns = new();
    private readonly Dictionary<long, Vec3d> lastSeenAt = new();
    /// <summary>Columns a member was unloaded from, to be asked for again on the next think (not inside the unload).</summary>
    private readonly Dictionary<(int, int), long> reloadAt = new();
    private long lastRecall;
    private double lastRelease;

    /// <summary>
    /// Let go of columns nobody of ours has stood in for 2 real minutes (a column a man only walked through), unless a
    /// player is close: otherwise every column a man ever crossed would stay loaded for good and the server would fill up.
    /// </summary>
    private double lastTouch;
    private System.Reflection.FieldInfo touchChunk, touchMap;
    private bool touchLooked;

    /// <summary>
    /// The 1.22.7 server chunk has no keep-loaded flag (the full member dump, bench0894): ServerChunk has Int64
    /// lastReadOrWrite and ServerMapChunk Byte UnloadGeneration, which look like what the unloader goes by. GUESS: every
    /// 10 s each held column's chunks are marked read now and its map chunk's unload count set back to 0, as if a player
    /// were using them. Reloading columns that do drop (0.8.85) stays as the safety net.
    /// </summary>
    private void TouchHeld(double now)
    {
        if (now - lastTouch < 10 || forcedColumns.Count == 0) return;
        lastTouch = now;
        // The decompiled 1.22.7 server (tester, 12-09): the only thing that keeps a column loaded with no player near is
        // ServerMain.forceLoadedChunkColumns, which LoadChunkColumnPriority(..., KeepLoaded) adds to even when the column is
        // already loaded. It is not saved across a restart, and any mod's UnloadChunkColumn takes the column out of it. So
        // every 10 s each held column is put back in it (adding is idempotent; for a loaded column it only re-marks it).
        foreach (long key in forcedColumns.Keys.ToList())
        {
            int cx0 = (int)(key >> 32), cz0 = (int)(uint)key;
            try { sapi.WorldManager.LoadChunkColumnPriority(cx0, cz0, new ChunkLoadOptions { KeepLoaded = true }); } catch { }
        }
        int cs = GlobalConstants.ChunkSize, height = sapi.WorldManager.MapSizeY / cs;
        long ms = sapi.World.ElapsedMilliseconds;
        const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        foreach (long key in forcedColumns.Keys)
        {
            int cx = (int)(key >> 32), cz = (int)(uint)key;
            var mc = sapi.WorldManager.GetMapChunk(cx, cz);
            if (mc == null) continue;
            // Looked up from the first column that has a chunk to look at (bench0898: the first column looked at had
            // none loaded, and the lookup was never tried again: "no lastReadOrWrite").
            if (!touchLooked)
            {
                touchMap ??= FieldUp(mc.GetType(), "UnloadGeneration");
                var c0 = Enumerable.Range(0, height).Select(cy => sapi.WorldManager.GetChunk(cx, cy, cz)).FirstOrDefault(c => c != null);
                if (c0 != null)
                {
                    touchLooked = true;
                    touchChunk = FieldUp(c0.GetType(), "lastReadOrWrite");
                    sapi.Logger.Notification("[HolyOrder] held columns touched by: {0} on {1}, {2}", touchChunk?.Name ?? "no lastReadOrWrite", c0.GetType().FullName, touchMap?.Name ?? "no UnloadGeneration");
                }
            }
            try
            {
                if (touchMap != null && touchMap.FieldType == typeof(byte)) touchMap.SetValue(mc, (byte)0);
                if (touchChunk != null && touchChunk.FieldType == typeof(long))
                    for (int cy = 0; cy < height; cy++)
                        // Never set back: if the field counts in another clock than the world's, this does nothing rather than harm.
                        if (sapi.WorldManager.GetChunk(cx, cy, cz) is { } c && (long)touchChunk.GetValue(c) < ms) touchChunk.SetValue(c, ms);
            }
            catch { }
        }
    }

    /// <summary>A field by name on the type or any of its bases, public or not.</summary>
    private static System.Reflection.FieldInfo FieldUp(Type t, string name)
    {
        const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly;
        for (; t != null; t = t.BaseType)
            if (t.GetField(name, all) is { } f) return f;
        return null;
    }

    private void ReleaseColumns()
    {
        double now = sapi.World.ElapsedMilliseconds / 1000.0;
        // Live view of our held columns, key (long)cx << 32 | (uint)cz, for wyrmbond to check before it releases one.
        if (!sapi.ObjectCache.ContainsKey("holyorder.heldColumns")) sapi.ObjectCache["holyorder.heldColumns"] = forcedColumns.Keys;
        TouchHeld(now);
        if (now - lastRelease < 30) return;
        lastRelease = now;
        int cs = GlobalConstants.ChunkSize;
        var players = sapi.World.AllOnlinePlayers.Where(p => p.Entity != null).Select(p => ((int)p.Entity.Pos.X / cs, (int)p.Entity.Pos.Z / cs)).ToList();
        // Other mods' held columns (wyrmbond's orks): ours to let go of only when nobody else holds them.
        // (wyrmbond's orks, and the mages' roads: magesguild.heldColumns, same key layout)
        var others = sapi.ObjectCache.TryGetValue("wyrmbond.heldColumns", out var wo) ? wo as ICollection<long> : null;
        var mages = sapi.ObjectCache.TryGetValue("magesguild.heldColumns", out var mo) ? mo as ICollection<long> : null;
        foreach (var (key, t) in forcedColumns.ToList())
        {
            if (now - t < 120) continue;
            if (others != null) { try { if (others.Contains(key)) { forcedColumns.Remove(key); continue; } } catch { } }
            if (mages != null) { try { if (mages.Contains(key)) { forcedColumns.Remove(key); continue; } } catch { } }
            int cx = (int)(key >> 32), cz = (int)(uint)key;
            if (players.Any(p => Math.Abs(p.Item1 - cx) <= 12 && Math.Abs(p.Item2 - cz) <= 12)) continue;
            // UnloadChunkColumn also takes the column out of the server's force-loaded set, whoever put it there: another
            // mod's people (wyrmbond's orks, the mages, our own men of another faction) standing in it would be unloaded with
            // it. Not while any modded creature is in it; it stays held until they leave.
            var mid = new Vec3d(cx * cs + cs / 2.0, sapi.WorldManager.MapSizeY / 2.0, cz * cs + cs / 2.0);
            if (sapi.World.GetEntitiesAround(mid, cs * 0.75f, sapi.WorldManager.MapSizeY, e => e.Alive && e is not EntityPlayer && e.Code?.Domain != "game").Length > 0)
            { forcedColumns[key] = now - 60; continue; }
            forcedColumns.Remove(key);
            MarkKeepLoaded(cx, cz, false);
            sapi.WorldManager.UnloadChunkColumn(cx, cz);
        }
    }

    /// <summary>Config KeepLoadedRadius: force-load the chunk columns around a point so the Order lives with nobody around.</summary>
    /// <summary>
    /// A member away from the seats: his own column, plus the next one only when he is within 8 blocks of its edge, so
    /// he never walks into unloaded ground (local 0.8.24: 3x3 around everyone held 262 columns at minute 20).
    /// </summary>
    private void KeepLoadedAround(Vec3d at, int ring = 1)
    {
        if (Config.KeepLoadedRadius <= 0 || at == null) return;
        int cs = GlobalConstants.ChunkSize, cx = (int)at.X / cs, cz = (int)at.Z / cs;
        // The whole 3x3 around him (bench0878: with only the edge neighbour held, 37 men running from bears outpaced the
        // think and the asynchronous load, walked into unloaded ground and were gone). Men stand together, so most of
        // these columns are shared.
        for (int dx = -ring; dx <= ring; dx++)
            for (int dz = -ring; dz <= ring; dz++)
                Hold(cx + dx, cz + dz);
    }

    private void Hold(int cx, int cz)
    {
        long key = ((long)cx << 32) | (uint)cz;
        bool had = forcedColumns.ContainsKey(key);
        forcedColumns[key] = sapi.World.ElapsedMilliseconds / 1000.0;
        bool loaded = sapi.WorldManager.GetMapChunk(cx, cz) != null;
        // A load request does nothing for a column that is already loaded ("No effect when already loaded"), so its
        // KeepLoaded never took: the game unloaded "held" columns with 41 men in them in one second (bench0883). An
        // already-loaded column is marked keep-loaded directly; one that has gone is asked for again.
        if (!had && loaded) MarkKeepLoaded(cx, cz, true);
        if (!had || !loaded) sapi.WorldManager.LoadChunkColumnPriority(cx, cz, new ChunkLoadOptions { KeepLoaded = true });
    }

    private static readonly Dictionary<Type, System.Reflection.MemberInfo> keepLoadedMember = new();
    private bool keepLoadedReported;
    /// <summary>
    /// Sets the server chunk's own keep-loaded flag (the one ChunkLoadOptions.KeepLoaded sets on a fresh load). The
    /// server type is not in the API, so it is found by name once; what was found is logged once. GUESS at the name
    /// (any bool field or property whose name contains "KeepLoaded").
    /// </summary>
    private void MarkKeepLoaded(int cx, int cz, bool keep)
    {
        int cs = GlobalConstants.ChunkSize, height = sapi.WorldManager.MapSizeY / cs;
        int marked = 0;
        for (int cy = 0; cy < height; cy++)
        {
            var c = sapi.WorldManager.GetChunk(cx, cy, cz);
            if (c == null) continue;
            var t = c.GetType();
            if (!keepLoadedMember.TryGetValue(t, out var m))
            {
                const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                // bench0887: no "KeepLoaded" member on ServerChunk. Wider net (guesses): any writable bool named for keeping,
                // persisting or force-loading.
                bool Fits(string n) => new[] { "keeploaded", "keepload", "persist", "forceload", "forced", "noUnload", "dontunload", "pinned" }
                    .Any(w => n.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
                m = (System.Reflection.MemberInfo)t.GetFields(all).FirstOrDefault(f => f.FieldType == typeof(bool) && Fits(f.Name))
                    ?? t.GetProperties(all).FirstOrDefault(p => p.PropertyType == typeof(bool) && p.CanWrite && Fits(p.Name));
                if (m == null) DumpChunkMembers(t, sapi.WorldManager.GetMapChunk(cx, cz)?.GetType());
                keepLoadedMember[t] = m;
                if (!keepLoadedReported)
                {
                    keepLoadedReported = true;
                    sapi.Logger.Notification("[HolyOrder] keep-loaded flag on {0}: {1}", t.FullName, m?.Name ?? "NONE FOUND (held columns may still unload; reloaded when a member unloads)");
                }
            }
            try
            {
                if (m is System.Reflection.FieldInfo fi) { fi.SetValue(c, keep); marked++; }
                else if (m is System.Reflection.PropertyInfo pi) { pi.SetValue(c, keep); marked++; }
            }
            catch { }
        }
    }

    private bool chunkMembersDumped;

    /// <summary>Once: every bool and number member of the server chunk and map chunk types, so the real keep/unload mechanism can be found from the log.</summary>
    private void DumpChunkMembers(Type chunk, Type mapChunk)
    {
        if (chunkMembersDumped) return;
        chunkMembersDumped = true;
        const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        foreach (var t in new[] { chunk, mapChunk }.Where(x => x != null))
        {
            var names = t.GetFields(all).Where(f => f.FieldType.IsPrimitive || f.FieldType.IsEnum).Select(f => f.FieldType.Name + " " + f.Name)
                .Concat(t.GetProperties(all).Where(p => p.PropertyType.IsPrimitive || p.PropertyType.IsEnum).Select(p => p.PropertyType.Name + " " + p.Name + (p.CanWrite ? " {set}" : "")));
            sapi.Logger.Notification("[HolyOrder] chunk members of {0}: {1}", t.FullName, string.Join(", ", names));
        }
    }

    private void KeepLoaded(Vec3d at)
    {
        int r = Config.KeepLoadedRadius;
        if (r <= 0 || at == null) return;
        int cs = GlobalConstants.ChunkSize, cx = (int)at.X / cs, cz = (int)at.Z / cs;
        for (int dx = -r; dx <= r; dx++)
            for (int dz = -r; dz <= r; dz++)
            {
                long key = ((long)(cx + dx) << 32) | (uint)(cz + dz);
                bool had = forcedColumns.ContainsKey(key);
                forcedColumns[key] = sapi.World.ElapsedMilliseconds / 1000.0;
                if (had) continue;
                sapi.WorldManager.LoadChunkColumnPriority(cx + dx, cz + dz, new ChunkLoadOptions { KeepLoaded = true });
            }
    }

    private void FindHomeChest()
    {
        HomeChest = null;
        if (state?.Home is not BlockPos3 h) return;
        foreach (var stage in state.Layout)
            foreach (var p in stage.Placements.Where(p => p.Material == Material.Chest))
            {
                var pos = WorldSense.B(p.Pos);
                if (sapi.World.BlockAccessor.GetBlockEntity(pos) is BlockEntityContainer) { HomeChest = pos; return; }
            }
    }

    /// <summary>The season at home (GetSeason: hemisphere and the server's calendar applied).</summary>
    private int? SeasonAtHome()
    {
        try { return state?.Home is BlockPos3 h ? (int)sapi.World.Calendar.GetSeason(new BlockPos(h.X, h.Y, h.Z)) : null; }
        catch { return null; }
    }

    private (double Day, int? N) sowableCache;
    /// <summary>
    /// How many of the seed in store would ripen if sown at home now (SowingWeather: no frost or heat death before
    /// harvest, warm enough to grow). Read twice a game day. Null when there is no home.
    /// </summary>
    private int? SowableAtHome(Dictionary<string, int> stock)
    {
        if (state?.Home is not BlockPos3 h) return null;
        double now = sapi.World.Calendar.TotalDays;
        if (now - sowableCache.Day < 0.5 && sowableCache.N != null) return sowableCache.N;
        var pos = new BlockPos(h.X, h.Y, h.Z);
        int n = 0;
        foreach (var (key, count) in stock)
        {
            if (count <= 0 || !key.StartsWith("game:seeds-")) continue;
            var item = sapi.World.GetItem(new AssetLocation(key));
            var crop = item != null ? SowingWeather.CropOf(new ItemStack(item), sapi.World) : null;
            if (crop != null && SowingWeather.Fits(crop, pos, sapi.World)) n += count;
        }
        sowableCache = (now, n);
        return n;
    }

    /// <summary>Days to the next temporal storm, as the game's own warning knows it (everyone hears the warning in chat).</summary>
    private double? StormInDays(out bool active)
    {
        active = false;
        if (sapi.World.Config.GetString("temporalStorms", "sometimes") == "off") return null;
        var data = sapi.ModLoader.GetModSystem<SystemTemporalStability>()?.StormData;
        if (data == null) return null;
        active = data.nowStormActive;
        return data.nextStormTotalDays - sapi.World.Calendar.TotalDays;
    }

    public void OnChestPlaced(BlockPos pos)
    {
        // Only the motherhouse's own chest (the camp's) becomes the home chest; the tithe chest and fief chests don't.
        if (sapi.World.BlockAccessor.GetBlockEntity(pos) is not BlockEntityContainer) return;
        foreach (var f in AllFactions())
        {
            var homeSpot = f.State?.Layout.FirstOrDefault()?.Placements.FirstOrDefault(p => p.Material == Material.Chest)?.Pos;
            if (homeSpot is BlockPos3 hs && (hs.X != pos.X || hs.Y != pos.Y || hs.Z != pos.Z)) continue;
            if (homeSpot == null && f != order) continue;
            f.HomeChest = pos.Copy();
            return;
        }
    }

    /// <summary>Both in the Order, or both in the same outlaw band.</summary>
    public bool SameSide(long a, long b)
    {
        var fa = FactionOf(a);
        if (fa != FactionOf(b)) return false;
        var state = fa.State;
        if (state == null) return true;
        if (state.Knights.ContainsKey(a) && state.Knights.ContainsKey(b)) return true;
        return state.Bands.Any(x => x.Members.Contains(a) && x.Members.Contains(b));
    }

    public bool WantsArcher(EntityKnight k)
    {
        var state = FactionOf(k.EntityId).State;
        if (state != null && state.Knights.TryGetValue(k.EntityId, out var rp) && rp.Ranger) return true; // a Ranger always carries his bow
        if (state != null && state.Outlaws.ContainsKey(k.EntityId)) return false;
        // Roughly a third of the Order carries a bow as a second weapon; the more disciplined ones.
        if (state == null || !state.Knights.TryGetValue(k.EntityId, out var p)) return false;
        var ranked = state.Knights.Values.OrderByDescending(x => x.Traits.Discipline).Select(x => x.EntityId).ToList();
        return ranked.IndexOf(k.EntityId) < Math.Max(1, ranked.Count / 3);
    }

    // ------------------------------------------------------------------ events from knights

    public void NoteResources(List<ResourceSighting> list)
    {
        foreach (var g in list.GroupBy(r => FactionOf(r.SeenBy ?? 0)))
            lock (g.Key.NewResources) g.Key.NewResources.AddRange(g);
    }

    public void OnJobDone(EntityKnight k, Order o) => MasterOf(k.EntityId)?.ReportJobDone(k.EntityId, o);

    public void OnDamageDealt(EntityKnight k, Entity target, float amount) => FactionOf(k.EntityId).DamageDealt += amount;

    public void OnKnightDamaged(EntityKnight k, Entity attacker, float amount)
    {
        var f = FactionOf(k.EntityId);
        f.DamageTaken += amount;
        if (attacker != null && (attacker is not EntityKnight || !SameSide(k.EntityId, attacker.EntityId)))
            f.Attackers[attacker.EntityId] = (k.EntityId, sapi.World.ElapsedMilliseconds / 1000.0);
    }

    /// <summary>Members who leave the world without dying (bench0878: 37 vanished in five minutes, none of them dead).</summary>
    public int Unloaded { get; private set; }
    private int despawnLogged;
    private void OnAnyEntityDespawn(Entity e, EntityDespawnData d)
    {
        if (e is not EntityKnight k || d?.Reason == EnumDespawnReason.Death) return;
        if (FactionOf(k.EntityId).State?.Knights.ContainsKey(k.EntityId) != true) return;
        int cs0 = GlobalConstants.ChunkSize;
        // Whether his column was held when he went (worked out before the keys below are dropped; bench0894's 42 lines of
        // "held: False" were read after them, so they said nothing).
        bool wasHeld = forcedColumns.ContainsKey(((long)((int)k.Pos.X / cs0) << 32) | (uint)((int)k.Pos.Z / cs0));
        if (d?.Reason == EnumDespawnReason.Unload)
        {
            Unloaded++;
            // His column went anyway: ask for it again (a little later, see ThinkFaction), so he is back once it loads. The
            // held keys stay: dropping them here made every other man unloaded in the same column log "held: False"
            // (bench08116: 8 of 9), which was only this, not columns we failed to hold.
            int cs = GlobalConstants.ChunkSize, cx = (int)k.Pos.X / cs, cz = (int)k.Pos.Z / cs;
            reloadAt.TryAdd((cx, cz), sapi.World.ElapsedMilliseconds);
        }
        if (despawnLogged++ < 40 || despawnLogged % 10 == 0)
            sapi.Logger.Notification("[HolyOrder] despawn: {0} {1} at {2:0},{3:0},{4:0} (column held: {5}; {6} so far)", k.EntityId, d?.Reason,
                k.Pos.X, k.Pos.Y, k.Pos.Z, wasHeld, despawnLogged);
    }

    public void OnKnightDied(EntityKnight k, DamageSource src)
    {
        var killer = src?.GetCauseEntity();
        // Breath, fire or a fall after a blow carry no killer: take whoever hit him last within 15 s (live 0.8.56:
        // 34 brothers died in 8 minutes beside a dragon's lair and the Order never knew who killed them).
        if (killer == null)
        {
            var fa0 = FactionOf(k.EntityId);
            double now0 = sapi.World.ElapsedMilliseconds / 1000.0;
            var last = fa0.Attackers.Where(a => a.Value.knightId == k.EntityId && now0 - a.Value.at < 15).OrderByDescending(a => a.Value.at).FirstOrDefault();
            if (last.Key != 0) killer = sapi.World.GetEntityById(last.Key);
        }
        // bench08108: a lord's death was put on a Ranger who was already dead, 107 blocks off. A brother as killer only
        // counts if he is alive and within bowshot; otherwise the killer is not known (and no one is blamed).
        if (killer is EntityKnight bro && bro != k && FactionOf(bro.EntityId) == FactionOf(k.EntityId)
            && (!bro.Alive || bro.Pos.DistanceTo(k.Pos) > 40))
        {
            sapi.Logger.Notification("[HolyOrder] death of {0}: stale killer {1} ({2}, alive {3}, {4:0.0} away) ignored; source {5}",
                k.EntityId, bro.GetName(), bro.EntityId, bro.Alive, bro.Pos.DistanceTo(k.Pos), src?.SourceEntity?.Code?.ToString() ?? src?.Source.ToString() ?? "?");
            killer = null;
        }
        string cause = src?.Type switch
        {
            EnumDamageType.Gravity => "fall",
            EnumDamageType.Hunger => "starvation",
            EnumDamageType.Suffocation => "drown",
            EnumDamageType.Fire => "fire",
            _ => killer != null ? "battle" : "unknown"
        };
        // Fully taken by the Murmur (it kills at about 0.99 infection and raises a thrall): nothing here stops that death.
        var inf = k.WatchedAttributes.GetAttribute("murmur:infection");
        double infection = inf is FloatAttribute fa ? fa.value : inf is DoubleAttribute da ? da.value : 0;
        if (infection >= 0.9) cause = "the Murmur";
        string playerName = (killer as EntityPlayer)?.Player?.PlayerName;
        var f = FactionOf(k.EntityId);
        // Killed by one of his own (a stray arrow, his own arrow): an accident, not an enemy. No call to arms against
        // "knight" (bench08102: 18 men answering the call against our own knights after friendly arrows).
        bool ownSide = killer is EntityKnight ok0 && FactionOf(ok0.EntityId) == f;
        if (ownSide && cause == "battle") cause = "accident";
        string group = ownSide ? null : killer is EntityKnight kk && FactionOf(kk.EntityId) is var kf && kf != f ? kf.State.Name
            : killer != null ? Relations.GroupKeyFor(killer.Code.ToString(), playerName) : null;
        f.Deaths.Add(new DeathReport(k.EntityId, WorldSense.V(k.Pos), killer?.Code.ToString(), group, cause, killer?.EntityId));
        if (f.State != null) { string key = cause == "battle" && group != null ? "battle: " + group : cause; f.State.DeathCauses[key] = f.State.DeathCauses.GetValueOrDefault(key) + 1; }
        sapi.Logger.Notification("[HolyOrder] death: {0} ({1}) at {2}: {3}, killer {4} ({5})", k.GetName(), k.EntityId, k.Pos.XYZ, cause,
            killer?.Code.ToString() ?? "none", src?.Type.ToString() ?? "?");
        // The state he died in (bench0883: the tester could not tell whether the Rangers raccoons killed were starving or knife-only).
        var brainD = k.GetBehavior<EntityBehaviorKnightBrain>();
        string held = k.RightHandItemSlot?.Itemstack?.Collectible?.Code?.ToString() ?? "none";
        double satD = (brainD?.Satiety ?? Config.MaxSatiety) / Config.MaxSatiety;
        string before = lastHealth.TryGetValue(k.EntityId, out var lh) ? $"{lh.hp:0.0} ({sapi.World.ElapsedMilliseconds / 1000.0 - lh.at:0}s before)" : "?";
        var p = f.State != null && f.State.Knights.TryGetValue(k.EntityId, out var prof) ? prof : null;
        string role = p == null ? "?" : p.Ranger ? "Ranger" : p.Estate.ToString();
        string ord = brainD?.Order is Order o ? $"{o.Kind}:{o.Reason}" : "none";
        // Who killed him, if one of ours (bench08100: three Rangers killed by "holyorder:knight-male" and no telling which).
        string by = "";
        if (killer is EntityKnight kk2)
        {
            var kfac = FactionOf(kk2.EntityId);
            var kp = kfac.State != null && kfac.State.Knights.TryGetValue(kk2.EntityId, out var kprof) ? kprof : null;
            var ko = kk2.GetBehavior<EntityBehaviorKnightBrain>()?.Order;
            by = $" killer={kk2.GetName()} ({kk2.EntityId}) killer-role={(kp == null ? "?" : kp.Ranger ? "Ranger" : kp.Estate.ToString())} killer-weapon={kk2.RightHandItemSlot?.Itemstack?.Collectible?.Code?.ToString() ?? "none"} killer-order={(ko == null ? "none" : ko.Kind + ":" + ko.Reason)} killer-distance={kk2.Pos.DistanceTo(k.Pos):0.0}";
        }
        sapi.Logger.Notification("[HolyOrder] death-state: {0} ({1}) role={2} weapon={3} hungry={4} satiety={5:0.00} health-before={6} order={7}{8} gear=[{9}]",
            k.GetName(), k.EntityId, role, held, satD < 0.3 ? "yes" : "no", satD, before, ord, by, GearOf(k));
        lastHealth.Remove(k.EntityId);
    }

    private void OnAnyEntityDeath(Entity e, DamageSource src)
    {
        if (src?.GetCauseEntity() is not EntityKnight k) return;
        var f = FactionOf(k.EntityId);
        if (e is EntityKnight victim)
        {
            // A man of another realm (a kingdom against the Order, or the other way): a kill in that war.
            var vf = FactionOf(victim.EntityId);
            if (vf != f) f.Kills.Add(new KillReport(k.EntityId, e.EntityId, e.Code.ToString(), vf.State.Name));
            return;
        }
        string playerName = (e as EntityPlayer)?.Player?.PlayerName;
        f.Kills.Add(new KillReport(k.EntityId, e.EntityId, e.Code.ToString(), Relations.GroupKeyFor(e.Code.ToString(), playerName)));
    }

    private void UpdateNameTag(EntityKnight k)
    {
        if (!state.Knights.TryGetValue(k.EntityId, out var p) && !state.Outlaws.TryGetValue(k.EntityId, out p)) return;
        var tag = k.GetBehavior<EntityBehaviorNameTag>();
        string styled = p.Styled + (p.Office != Office.None ? $" ({p.Office})" : "");
        if (tag != null && tag.DisplayName != styled) tag.SetName(styled);
        var livery = Items.Slots(k.KnightInv.Inventory).Where(x => !x.Empty && x.Itemstack.Collectible.Code.Domain == "ashenregalia" || !x.Empty && Config.LiveryItems().Contains(x.Itemstack.Collectible.Code.ToString()))
            .Select(x => x.Itemstack.Collectible.Code.ToString()).ToHashSet();
        string rank = Master.LiveryRank(p);
        string look = $"{p.Estate}/{p.Office}/{p.Clergy}/{state.GrandMasterId == k.EntityId}/{p.Ranger}/{p.OutlawTitle != null}/{rank}:{string.Join(",", livery.OrderBy(x => x))}";
        if (k.WatchedAttributes.GetString("holyorder-look") != look)
        {
            bool smith = p.Practice.TryGetValue("craft:smith", out var sp) && sp >= 3;
            Outfits.Apply(k, p, state.GrandMasterId == k.EntityId, smith, Config.OutfitsByRank ??= Outfits.Defaults(),
                Config.Livery && rank == "House" && Master.HouseLiveryItem() is string tabard && livery.Contains(tabard)
                    ? new List<LiveryPiece> { new(tabard, "upperbodyover", "upperbodyover-{sex}-ashen-house-" + tabard[HolyOrderConfig.HouseTabardPrefix.Length..]) }
                : Config.Livery && rank != null && Config.LiveryByRank.TryGetValue(rank, out var pieces) ? pieces.Where(pc => livery.Contains(pc.Item)).ToList() : null);
            k.WatchedAttributes.SetString("holyorder-look", look);
        }
    }

    /// <summary>
    /// Local chat: a player speaks; the nearest member within TalkRange (or one he names) may answer, a moment later,
    /// to the players within TalkHearRange, on the channel the player used (so proximity-chat mods' tabs get it too).
    /// </summary>
    private void OnPlayerChat(IServerPlayer byPlayer, int channelId, ref string message, ref string data, Vintagestory.API.Datastructures.BoolRef consumed)
    {
        if (Master == null || state == null || byPlayer?.Entity == null || !Config.Conversations) return;
        string name = byPlayer.PlayerName;
        string text = System.Text.RegularExpressions.Regex.Replace(message ?? "", "<[^>]+>", "");
        if (text.StartsWith(name + ":")) text = text[(name.Length + 1)..];
        text = text.Trim();
        if (text.Length == 0 || text.StartsWith("/")) return;
        var pos = WorldSense.V(byPlayer.Entity.Pos);
        var close = LoadedKnights().Where(k => k.Pos.DistanceTo(byPlayer.Entity.Pos) < Config.TalkRange + 2).OrderBy(k => k.Pos.DistanceTo(byPlayer.Entity.Pos)).ToList();
        if (close.Count == 0) return;
        // Whoever stands nearest answers for his own realm; a king's man knows his king's news, not the Order's.
        var realm = FactionOf(close[0].EntityId);
        if (realm.Master == null) return;
        var near = close.Where(k => FactionOf(k.EntityId) == realm).Select(k => (k.EntityId, WorldSense.V(k.Pos))).ToList();
        // Money talk goes to the counting house: deposit, withdraw N, borrow N, repay, balance.
        var bank = System.Text.RegularExpressions.Regex.Match(text, @"\b(deposit|withdraw|borrow|repay|balance)\b(?:\D{0,16}(\d+))?", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (bank.Success && Config.Money)
        {
            string answer = realm.Master.Bank(name, bank.Groups[1].Value.ToLowerInvariant(), bank.Groups[2].Success ? double.Parse(bank.Groups[2].Value) : 0, sapi.World.Calendar.TotalDays);
            long banker = close[0].EntityId;
            if (answer.Length > 0)
                sapi.Event.RegisterCallback(_ =>
                {
                    if (LoadedKnights().FirstOrDefault(k => k.EntityId == banker) is EntityKnight speaker) Say(speaker, answer, Config.TalkHearRange, channelId, reply: true);
                }, 800);
            return;
        }
        var said = realm.Master.Hear(name, pos, text, near, sapi.World.ElapsedMilliseconds / 1000.0, sapi.World.Calendar.TotalDays);
        if (said is not (long id, string reply) || reply.Length == 0) return;
        int channel = channelId;
        sapi.Event.RegisterCallback(_ =>
        {
            if (LoadedKnights().FirstOrDefault(k => k.EntityId == id) is EntityKnight speaker) Say(speaker, reply, Config.TalkHearRange, channel, reply: true);
        }, 600 + rng.Next(900));
    }

    /// <summary>Status and debug lines: server log only, never chat (Bill: no bot spam in chat).</summary>
    public void Debug(EntityKnight k, string text)
    {
        if (!Config.DebugChat) return;
        string name = ProfileOf(k.EntityId)?.Styled ?? "knight";
        sapi.Logger.Notification("[HolyOrder] {0} ({1}): {2}", name, k.EntityId, text);
    }

    private readonly Dictionary<long, double> lastSaidMs = new();
    private double lastAnySaidMs;

    /// <summary>In-character speech: heard only by players close by, in local range, and sparingly.</summary>
    public void Say(EntityKnight k, string text) => Say(k, text, Config.TalkHearRange, GlobalConstants.GeneralChatGroup);

    public void Say(EntityKnight k, string text, double range, int channel, bool reply = false)
    {
        string name = ProfileOf(k.EntityId)?.Styled ?? "A knight";
        double now = sapi.World.ElapsedMilliseconds;
        // Rate limit: one line per knight per SpeechCooldownSeconds, and one line from the whole Order every few
        // seconds, except a direct reply to a player who spoke to him.
        if (!reply)
        {
            if (lastSaidMs.TryGetValue(k.EntityId, out var t) && now - t < Config.SpeechCooldownSeconds * 1000) return;
            if (now - lastAnySaidMs < Config.OrderSpeechGapSeconds * 1000) return;
        }
        var hearers = sapi.World.AllOnlinePlayers.OfType<IServerPlayer>()
            .Where(plr => plr.Entity != null && plr.Entity.Pos.Dimension == k.Pos.Dimension && plr.Entity.Pos.DistanceTo(k.Pos) < Math.Min(range, Config.TalkHearRange)).ToList();
        if (hearers.Count == 0) return;
        lastSaidMs[k.EntityId] = now;
        lastAnySaidMs = now;
        foreach (var plr in hearers) plr.SendMessage(channel, $"<strong>{name}:</strong> {text}", EnumChatType.OthersMessage);
    }

    // ------------------------------------------------------------------ growth

    private GrandMaster NewMaster()
    {
        var m = new GrandMaster(state, Config.Relations, Config.Equipment, Recipes, Config.CraftMethods, Materials, rng);
        var f = m.Families;
        f.GestationDays = Config.GestationDays;
        f.ChildhoodDays = Config.ChildhoodDays;
        f.ConceptionChancePerDay = Config.ConceptionChancePerDay;
        f.BirthSpacingDays = Config.BirthSpacingDays;
        var fr = m.FiefSettings;
        fr.MaxFiefs = Config.MaxFiefs;
        fr.MinPopulation = Config.FiefMinPopulation;
        fr.RetinueMenAtArms = Config.FiefRetinueMenAtArms;
        fr.RetinueSerfs = Config.FiefRetinueSerfs;
        fr.Distance = Config.FiefDistance;
        var tr = m.TerritorySettings;
        tr.HomeBase = Config.TerritoryHomeBase; tr.HomePerStage = Config.TerritoryHomePerStage; tr.HomeMax = Config.TerritoryHomeMax;
        tr.FiefBase = Config.TerritoryFiefBase; tr.FiefPerStage = Config.TerritoryFiefPerStage;
        m.NewsSettings.Enabled = Config.NewsTravels;
        m.NewsSettings.MessengerBirds = Config.MessengerBirds;
        m.NewsSettings.GarbleChance = Config.RumourGarbleChance;
        m.NewsSettings.BirdLoss = Config.BirdLossChance;
        m.LiverySettings.ItemsByRank = Config.Livery ? Config.LiveryByRank.ToDictionary(kv => kv.Key, kv => kv.Value.Select(pc => pc.Item).Distinct().ToList()) : new();
        m.LiverySettings.HouseItemPrefix = Config.Livery && sapi.ModLoader.IsModEnabled("ashenregalia") ? HolyOrderConfig.HouseTabardPrefix : null;
        m.ShelterSearchDays = Config.ShelterSearchDays;
        // Lessons from earlier Orders on this server (Bill's plan, item 4).
        m.Lessons = LessonsBook();
        m.ApplyLessons(announce: false);
        m.MindsEnabled = Config.Minds;
        m.TalkSettings.Enabled = Config.Conversations;
        m.TalkSettings.Range = Config.TalkRange;
        m.TalkSettings.AskEverySeconds = Config.AskPlayersEverySeconds;
        m.StrifeSettings.Enabled = Config.Strife;
        var call = Config.Calls ?? new CallRules();
        m.CallSettings.Enabled = call.Enabled; m.CallSettings.FiefMarch = call.FiefMarch; m.CallSettings.MotherhouseMarch = call.MotherhouseMarch;
        m.CallSettings.BannerReach = call.BannerReach; m.CallSettings.Margin = call.Margin; m.CallSettings.FieldDays = call.FieldDays;
        var cr = Config.Cults ?? new CultRules();
        m.CultSettings.Enabled = cr.Enabled; m.CultSettings.FormChancePerDay = cr.FormChancePerDay; m.CultSettings.MaxCults = cr.MaxCults;
        m.CultSettings.RiteEveryDays = cr.RiteEveryDays; m.CultSettings.RecruitChancePerDay = cr.RecruitChancePerDay;
        if (cr.BeastCodes?.Count > 0) m.CultSettings.BeastCodes = cr.BeastCodes;
        m.TownSettings.Enabled = Config.Towns;
        m.MoneySettings.Enabled = Config.Money;
        m.MoneySettings.SilverCoin = Config.SilverCoin;
        m.MoneySettings.GoldCoin = Config.GoldCoin;
        m.MoneySettings.Gear = m.TradeSettings.Money;
        m.MoneySettings.LoanInterestPerMonth = Config.LoanInterestPerMonth;
        // Coin first, so a broad pattern (metalbit-*) in the value table doesn't price the Order's own pennies.
        m.BaseValues = new Dictionary<string, double> { [Config.SilverCoin] = 1, [Config.GoldCoin] = m.MoneySettings.GoldWorth };
        foreach (var (k, v) in Config.TitheItemValues) m.BaseValues.TryAdd(k, v);
        m.TownSettings.TownAirDays = Config.TownAirDays;
        m.TownSettings.CharterCottages = Config.TownCharterCottages;
        m.TownSettings.CharterCommoners = Config.TownCharterCommoners;
        m.TownSettings.BurgherShare = Config.TownBurgherShare;
        m.StrifeSettings.MinFiefsForRebellion = Config.MinFiefsForRebellion;
        m.StrifeSettings.RebellionChancePerDay = Config.RebellionChancePerDay;
        m.StrifeSettings.DesertionChancePerDay = Config.DesertionChancePerDay;
        m.StrifeSettings.StrikeAfterHungryDays = Config.StrikeAfterHungryDays;
        m.StrifeSettings.FleeChancePerDay = Config.SerfsFleeChancePerDay;
        m.StrifeSettings.RiseAfterHungryDays = Config.SerfsRiseAfterHungryDays;
        m.StrifeSettings.MaxBands = Config.MaxOutlawBands;
        m.StrifeSettings.RuinsDeterrence = Config.RuinsDeterrence;
        m.StrifeSettings.RuinsMemoryDays = Config.RuinsMemoryDays;
        m.StrifeSettings.RangerShare = Config.RangerShare;
        m.TradeSettings.Enabled = Config.TradeWithTraders;
        m.TradeSettings.KeepAtLeast = Config.TradeKeepAtLeast;
        var rd = m.RoadSettings;
        rd.WaystationEvery = Config.WaystationEvery; rd.MaxWaystationsPerRoad = Config.MaxWaystationsPerRoad; rd.PostDays = Config.WaystationPostDays; rd.FiefFoodDays = Config.FiefFoodDays;
        tr.TitheValue = Config.TitheValue; tr.TithePeriodDays = Config.TithePeriodDays; tr.GraceDays = Config.TitheGraceDays; tr.AidDistance = Config.SubjectAidDistance;
        return m;
    }

    /// <summary>Each online player's camp: his spawn point (his bed, if he has set one).</summary>
    private Dictionary<string, V3> PlayerCamps()
    {
        var camps = new Dictionary<string, V3>();
        foreach (var p in sapi.World.AllOnlinePlayers.OfType<IServerPlayer>())
        {
            try { var sp = p.GetSpawnPosition(false); if (sp != null) camps[p.PlayerName] = new V3(sp.X, sp.Y, sp.Z); }
            catch (Exception) { /* no spawn set */ }
        }
        return camps;
    }

    /// <summary>
    /// A feast is a meal: FeastSatietyPerHead of real food per guest comes out of the chest, and each guest's hunger
    /// is filled by the same amount (up to full). If the chest can't feed everyone, nobody feasts.
    /// </summary>
    private void GiveFeast(List<EntityKnight> knights, List<long> guests)
    {
        var present = knights.Where(k => guests.Contains(k.EntityId)).ToList();
        if (present.Count == 0 || !PayFood(knights, Config.FeastSatietyPerHead * present.Count))
        {
            state.Doctrine.Note("The stores could not bear a feast. The Order eats plainly.");
            return;
        }
        foreach (var k in present)
            if (k.GetBehavior<EntityBehaviorKnightBrain>() is { } b) b.Satiety += Config.FeastSatietyPerHead;
    }

    private static bool IsFemale(Entity e) => e.Code.Path.EndsWith("female");

    /// <summary>
    /// A birth: the mother's extra keep during the pregnancy is paid now, in real food from the chest. If the chest
    /// can't pay, the birth waits (the brain asks again next tick). No population cap applies to births.
    /// </summary>
    private void TryBirth(List<EntityKnight> knights, BirthDue birth)
    {
        if (knights.FirstOrDefault(k => k.EntityId == birth.MotherId) is not EntityKnight mother) return;
        if (Config.BirthFoodCost > 0 && !PayFood(knights, Config.BirthFoodCost)) return;
        var child = Spawn(mother.Pos.XYZ.AddCopy(0.5, 0, 0.5), birth.Female);
        if (child == null) return;
        Master.RegisterChild(child.EntityId, birth, sapi.World.Calendar.TotalDays);
    }

    /// <summary>Takes food worth this much satiety out of the home chest, all or nothing.</summary>
    private bool PayFood(List<EntityKnight> knights, float cost)
    {
        if (HomeChest == null || Items.ContainerAt(sapi.World, HomeChest) is not IInventory chest) return false;
        float paid = 0;
        var toTake = new List<(ItemSlot, int)>();
        foreach (var s in Items.Slots(chest))
        {
            if (paid >= cost) break;
            if (s.Empty || Items.IsMeal(s.Itemstack)) continue; // a pot of stew is not paid out whole (the pot would go with it)
            float sat = Items.Satiety(s.Itemstack, sapi.World, knights.FirstOrDefault());
            if (sat <= 0) continue;
            int n = Math.Min(s.StackSize, (int)Math.Ceiling((cost - paid) / sat));
            toTake.Add((s, n));
            paid += n * sat;
        }
        if (paid < cost) return false;
        foreach (var (s, n) in toTake) { s.TakeOut(n); s.MarkDirty(); }
        return true;
    }

    // ------------------------------------------------------------------ the Murmur's voice (murmur 0.3, soft dependency)

    private bool murmurHooked;
    private void HearTheMurmur()
    {
        if (murmurHooked || !sapi.ObjectCache.TryGetValue("murmur.voice.listeners", out var o) || o is not List<Action<long, string, string>> listeners) return;
        murmurHooked = true;
        listeners.Add((id, kind, text) =>
        {
            if (kind != "join" || !sapi.ObjectCache.TryGetValue("murmur.answer", out var a) || a is not Action<long, string, bool> answer) return;
            var f = AllFactions().FirstOrDefault(f => f.State?.Knights.ContainsKey(id) == true);
            if (f?.Master == null) return;
            var inf = sapi.World.GetEntityById(id)?.WatchedAttributes.GetAttribute("murmur:infection");
            double infection = inf is FloatAttribute fa ? fa.value : inf is DoubleAttribute da ? da.value : 0;
            answer(id, kind, f.Master.AnswerTheMurmur(id, infection));
        });
        sapi.Logger.Notification("[HolyOrder] Listening for the Murmur's voice: blight cultists answer it.");
    }

    // ------------------------------------------------------------------ load valve

    /// <summary>The shared load governor (see Game/Governor.cs): one headroom figure for every faction mod on the server.</summary>
    public readonly Governor Gov = new();
    /// <summary>Ms the members' own ticks spent since the last think (summed here, reported once a second).</summary>
    public double BodyMs;
    public double PathMs;
    public int PathCount;
    public double PathsPerSecond;
    /// <summary>Body time by part (scan, each order kind), ms per second, smoothed. For /holyorder load.</summary>
    public readonly Dictionary<string, double> BodyParts = new();
    private readonly Dictionary<string, double> bodyPartsNow = new();
    /// <summary>Why work failed, counts over the last 5 real minutes (reset then). For /holyorder jobs.</summary>
    private readonly Dictionary<string, int> failTally = new();
    private double failTallySince;
    public void NoteFail(string what)
    {
        double now = sapi.World.ElapsedMilliseconds / 1000.0;
        if (now - failTallySince > 300) { failTally.Clear(); failTallySince = now; }
        string key = System.Text.RegularExpressions.Regex.Replace(what, @"-?\d+", "#");
        failTally[key] = failTally.GetValueOrDefault(key) + 1;
    }
    /// <summary>Failed routes to spots near home, by real second, per faction state (for giving up an unreachable camp).</summary>
    /// <summary>wyrmbond 0.5.15: ObjectCache "wyrmbond.vendettas" = List&lt;double[]&gt; {x, z, dragonId, phase, side}; side 1 = the Order.</summary>
    private List<DragonVendetta> Vendettas()
    {
        var list = new List<DragonVendetta>();
        try
        {
            if (sapi.ObjectCache.TryGetValue("wyrmbond.vendettas", out var o) && o is IEnumerable<double[]> all)
                foreach (var v in all.ToList())
                    if (v != null && v.Length >= 5 && (int)v[4] == 1)
                        list.Add(new DragonVendetta(new V3(v[0], 0, v[1]), (long)v[2], (int)v[3]));
        }
        catch (Exception e) { if (surveyErrorsLogged.Add("vendettas")) sapi.Logger.Warning("[HolyOrder] reading wyrmbond.vendettas failed: {0}", e.Message); }
        return list;
    }
    /// <summary>
    /// wyrmbond 0.5.17: ObjectCache "wyrmbond.lairs" = List&lt;double[]&gt; {x, y, z, dragonId}. The Order only learns a lair
    /// when one of its people comes within 48 blocks of it (knowledge, not a map handed down).
    /// </summary>
    // ------------------------------------------------------------------ wyrmbond ork clans (0.5.19 contract)

    private static double D0(object o) => o switch { double d => d, float f => f, int i => i, long l => l, _ => Convert.ToDouble(o) };

    /// <summary>"wyrmbond.clans": List&lt;object[]&gt; {int id, string name, x, z, radius, int pop, standing, bool feud, int bloodOwed, bool met, y}. Met clans only; their numbers are not ours to know.</summary>
    private List<OrkClan> OrkClans()
    {
        var list = new List<OrkClan>();
        try
        {
            if (!sapi.ObjectCache.TryGetValue("wyrmbond.clans", out var o) || o is not System.Collections.IEnumerable all) return list;
            foreach (var x in all.Cast<object>().ToList())
                if (x is object[] c && c.Length >= 10 && c[9] is bool met && met)
                    list.Add(new OrkClan((int)D0(c[0]), c[1] as string ?? "a clan", new V3(D0(c[2]), c.Length > 10 ? D0(c[10]) : 0, D0(c[3])), D0(c[4]), D0(c[6]), c[7] is bool f && f, (int)D0(c[8])));
        }
        catch (Exception e) { if (surveyErrorsLogged.Add("clans")) sapi.Logger.Warning("[HolyOrder] reading wyrmbond.clans failed: {0}", e.Message); }
        return list;
    }

    /// <summary>"wyrmbond.envoys": List&lt;object[]&gt; {int clanId, long envoyId, x, z, int phase, string goodsCode, int qty}; only those one of ours can see.</summary>
    private List<OrkEnvoy> OrkEnvoysSeen(List<EntityKnight> knights)
    {
        var list = new List<OrkEnvoy>();
        try
        {
            if (!sapi.ObjectCache.TryGetValue("wyrmbond.envoys", out var o) || o is not System.Collections.IEnumerable all) return list;
            foreach (var x in all.Cast<object>().ToList())
                if (x is object[] e && e.Length >= 7 && knights.Any(k => Math.Abs(k.Pos.X - D0(e[2])) < 48 && Math.Abs(k.Pos.Z - D0(e[3])) < 48))
                    list.Add(new OrkEnvoy((int)D0(e[0]), (long)D0(e[1]), new V3(D0(e[2]), 0, D0(e[3])), (int)D0(e[4]), e[5] as string ?? "", (int)D0(e[6])));
        }
        catch (Exception e) { if (surveyErrorsLogged.Add("envoys")) sapi.Logger.Warning("[HolyOrder] reading wyrmbond.envoys failed: {0}", e.Message); }
        return list;
    }

    /// <summary>"wyrmbond.musters": List&lt;double[]&gt; {x, z, clanId, warriors, phase, targetX, targetZ}; only those one of ours can see.</summary>
    private List<OrkMuster> OrkMustersSeen(List<EntityKnight> knights)
    {
        var list = new List<OrkMuster>();
        try
        {
            if (!sapi.ObjectCache.TryGetValue("wyrmbond.musters", out var o) || o is not IEnumerable<double[]> all) return list;
            foreach (var m in all.ToList())
                if (m != null && m.Length >= 7 && knights.Any(k => Math.Abs(k.Pos.X - m[0]) < 48 && Math.Abs(k.Pos.Z - m[1]) < 48))
                    list.Add(new OrkMuster((int)m[2], new V3(m[0], 0, m[1]), (int)m[3], (int)m[4], new V3(m[5], 0, m[6])));
        }
        catch (Exception e) { if (surveyErrorsLogged.Add("musters")) sapi.Logger.Warning("[HolyOrder] reading wyrmbond.musters failed: {0}", e.Message); }
        return list;
    }

    /// <summary>
    /// Envoys under parley are not struck (unless the Grand Master said so); orks on the land of a clan at truce are
    /// watched, not attacked on sight. Any ork going for one of ours is fair game whatever was said.
    /// </summary>
    private void ParleyStances(List<Sighting> seen)
    {
        if (Master == null || !sapi.ObjectCache.ContainsKey("wyrmbond.envoys")) return;
        HashSet<long> envoys = null;
        try
        {
            if (sapi.ObjectCache["wyrmbond.envoys"] is System.Collections.IEnumerable all)
                envoys = all.Cast<object>().OfType<object[]>().Where(e => e.Length >= 2).Select(e => (long)D0(e[1])).ToHashSet();
        }
        catch { }
        var truce = Master.TruceClans.Count == 0 ? null : OrkClans().Where(c => Master.TruceClans.Contains(c.Id)).ToList();
        foreach (var s in seen)
        {
            if (s.Stance != Stance.Unclean || s.TargetingEntityId is long t && state.Knights.ContainsKey(t)) continue;
            if (envoys?.Contains(s.EntityId) == true && !Master.StrikeEnvoys.Contains(s.EntityId)) { s.Stance = Stance.Tolerated; continue; }
            if (truce != null && truce.Any(c => s.Pos.HorizontalDistanceTo(c.Center) < c.Radius + 8)) s.Stance = Stance.Suspect;
        }
    }

    private List<V3> LairsSeen(List<EntityKnight> knights)
    {
        var list = new List<V3>();
        try
        {
            if (!sapi.ObjectCache.TryGetValue("wyrmbond.lairs", out var o) || o is not IEnumerable<double[]> all) return list;
            foreach (var l in all.ToList())
                if (l != null && l.Length >= 3 && knights.Any(k => Math.Abs(k.Pos.X - l[0]) < 48 && Math.Abs(k.Pos.Z - l[2]) < 48))
                    list.Add(new V3(l[0], l[1], l[2]));
        }
        catch (Exception e) { if (surveyErrorsLogged.Add("lairs")) sapi.Logger.Warning("[HolyOrder] reading wyrmbond.lairs failed: {0}", e.Message); }
        return list;
    }
    /// <summary>
    /// Living Wild (soft dependency): ObjectCache "livingwild.near"(x, z, r) -> List&lt;object[]&gt; {"sp-type", x, y, z,
    /// count, id, name}. A man reads the signs of herds within 40 blocks of him (tracks, a herd on the next slope), as
    /// a hunter would; nothing further off. Each is noted as "game" for the hunters.
    /// </summary>
    public bool IsRanger(EntityKnight k) => FactionOf(k.EntityId).State?.Knights.TryGetValue(k.EntityId, out var p) == true && p.Ranger;

    public List<ResourceSighting> HerdSigns(EntityKnight k, double days)
    {
        if (!sapi.ObjectCache.TryGetValue("livingwild.near", out var o) || o is not Delegate near) return null;
        try
        {
            if (near.DynamicInvoke(k.Pos.X, k.Pos.Z, 40.0) is not System.Collections.IEnumerable herds) return null;
            var list = new List<ResourceSighting>();
            foreach (var h in herds)
                if (h is object[] a && a.Length >= 4)
                {
                    int x = (int)Convert.ToDouble(a[1]), y = (int)Convert.ToDouble(a[2]), z = (int)Convert.ToDouble(a[3]);
                    list.Add(new ResourceSighting("game", new BlockPos3(x, y, z), days, k.EntityId));
                }
            // Living Wild 0.2: shoals in the water near him (seen from the bank, within 24 blocks).
            if (sapi.ObjectCache.TryGetValue("livingwild.fish", out var fo) && fo is Delegate fish
                && fish.DynamicInvoke(k.Pos.X, k.Pos.Z, 24.0) is System.Collections.IEnumerable shoals)
                foreach (var f in shoals)
                    if (f is object[] a && a.Length >= 4)
                        list.Add(new ResourceSighting("fish", new BlockPos3((int)Convert.ToDouble(a[1]), (int)Convert.ToDouble(a[2]), (int)Convert.ToDouble(a[3])), days, k.EntityId));
            return list;
        }
        catch (Exception e)
        {
            if (surveyErrorsLogged.Add("livingwild")) sapi.Logger.Warning("[HolyOrder] reading livingwild.near failed: {0}", e.InnerException?.Message ?? e.Message);
            return null;
        }
    }
    private readonly HashSet<string> surveyErrorsLogged = new();
    private int surveyErrors;
    private readonly Dictionary<FactionState, Queue<(double At, long Who)>> homeNoPath = new();
    /// <summary>When each faction's current camp site was chosen (real seconds), so a site is given a fair trial.</summary>
    private readonly Dictionary<FactionState, double> homeChosenAt = new();
    public void NoteNoPathTo(EntityKnight k, Vec3d target)
    {
        var f = AllFactions().FirstOrDefault(x => x.State != null && x.State.Knights.ContainsKey(k.EntityId));
        if (f?.State?.Home is not BlockPos3 h) return;
        if (Math.Abs(target.X - h.X) > 10 || Math.Abs(target.Z - h.Z) > 10) return;
        // A man who is underground (fell into a cave or ravine) can't reach anywhere: his failures say nothing about
        // the site (live 0.8.29: trapped men at y=15..86 gave up 16 camp sites in 30 minutes).
        if (k.Pos.Y <= Sense.GroundY((int)Math.Floor(k.Pos.X), (int)Math.Floor(k.Pos.Z)) - 3) return;
        if (!homeNoPath.TryGetValue(f.State, out var q)) homeNoPath[f.State] = q = new Queue<(double, long)>();
        q.Enqueue((sapi.World.ElapsedMilliseconds / 1000.0, k.EntityId));
    }
    /// <summary>Real seconds a new camp site is kept before failed routes can make the Order give it up.</summary>
    public const double SiteTrialSeconds = 600;
    /// <summary>Distinct men on the surface who must have failed to reach the site before it counts as unreachable.</summary>
    public const int SiteUnreachableMen = 4;
    private int HomeNoPathRecent()
    {
        double now = sapi.World.ElapsedMilliseconds / 1000.0;
        if (!homeNoPathFor.TryGetValue(state, out var was) || !Equals(was, state.Home))
        {
            homeChosenAt[state] = now; // a new site: start counting afresh, and give it its trial
            if (homeNoPath.TryGetValue(state, out var old)) old.Clear();
        }
        homeNoPathFor[state] = state.Home;
        if (!homeNoPath.TryGetValue(state, out var q)) return 0;
        while (q.Count > 0 && now - q.Peek().At > 180) q.Dequeue();
        if (now - homeChosenAt.GetValueOrDefault(state, now) < SiteTrialSeconds) return 0;
        if (q.Select(e => e.Who).Distinct().Count() < SiteUnreachableMen) return 0;
        return q.Count;
    }
    private readonly Dictionary<FactionState, BlockPos3?> homeNoPathFor = new();
    public void AddBodyPart(string part, double ms) => bodyPartsNow[part] = bodyPartsNow.GetValueOrDefault(part) + ms;
    /// <summary>Smoothed ms of the parts of a second's work outside the brain (perceive, surveys, bodies...), for /holyorder load.</summary>
    public readonly Dictionary<string, double> OuterMs = new();
    private void Outer(string part, ref long since)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double ms = (now - since) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        OuterMs[part] = OuterMs.TryGetValue(part, out var old) ? old * 0.8 + ms * 0.2 : ms;
        since = now;
    }
    private readonly Dictionary<long, double> playerDist = new();
    private double pathTokens;
    private long pathTokenTicks = System.Diagnostics.Stopwatch.GetTimestamp();

    /// <summary>Once a second: how far each loaded member is from the nearest player (for the thinking tiers).</summary>
    private void RefreshPlayerDistances()
    {
        playerDist.Clear();
        var players = sapi.World.AllOnlinePlayers.Where(p => p.Entity != null).Select(p => p.Entity.Pos.XYZ).ToList();
        foreach (var k in LoadedKnights())
        {
            double best = double.MaxValue;
            foreach (var p in players) best = Math.Min(best, p.DistanceTo(k.Pos.XYZ));
            playerDist[k.EntityId] = best;
        }
    }

    /// <summary>The founders have no roof yet: members look for caves as they go (Bill: shelter first).</summary>
    public bool WantsShelter => order.Master?.WantsShelter ?? false;

    /// <summary>Other living members of the same faction within range of a member.</summary>
    public IEnumerable<EntityKnight> MembersNear(EntityKnight k, double range)
    {
        var f = FactionOf(k.EntityId);
        foreach (var o in LoadedKnights())
            if (o.EntityId != k.EntityId && o.Pos.DistanceTo(k.Pos) < range && FactionOf(o.EntityId) == f) yield return o;
    }

    public double PlayerDistance(EntityKnight k) => playerDist.TryGetValue(k.EntityId, out var d) ? d : double.MaxValue;

    /// <summary>
    /// Thinking by distance (level of detail). Fighting, hunting, sailing and burning men, and anyone within
    /// LodNear of a player, act every tick. Further out they act every Nth tick (time added up, so they walk and
    /// work at the same speed, only in coarser steps), N growing as the server's headroom shrinks; idle or resting men
    /// far away the least often. With full headroom everyone within LodFar acts every tick.
    /// </summary>
    public int ThinkEvery(EntityKnight k, Order? o)
    {
        if (!Config.ThrottleWhenSlow) return 1;
        // Hurt in the last few seconds: he acts every tick, whatever he was doing (bench08157: serfs killed by wolves at work).
        if (k.LastBittenMs > 0 && k.World.ElapsedMilliseconds - k.LastBittenMs < 6000) return 1;
        // Fighting men act every tick while there is headroom; at none, every other (local 0.8.8: a standing line at headroom 0).
        if (o != null && o.Kind is OrderKind.Fight or OrderKind.Hunt or OrderKind.Sail or OrderKind.Burn) return Gov.Factor >= 0.3 ? 1 : 2;
        double d = PlayerDistance(k), f = Gov.Factor;
        // Near a player too, once the server has no headroom left (the 0.8.0 run sat at 0 with everyone acting every tick).
        // 0.8.7 live: a player walked up to the band and all 96 acted every tick at headroom 0.3-0.45 (12-37 overloads a minute).
        if (d < Config.LodNear) return f >= 0.6 ? 1 : f >= 0.3 ? 2 : 3;
        bool quiet = o == null || o.Kind is OrderKind.Rest or OrderKind.Idle;
        int n = d < Config.LodFar ? 1 + (int)Math.Round((1 - f) * 3) : 2 + (int)Math.Round((1 - f) * 10);
        return quiet ? n * 2 : n;
    }

    /// <summary>
    /// Path searches are budgeted: PathSearchesPerSecond at full headroom, a quarter of that when there is none. Men near
    /// a player or fighting always get theirs; the rest wait a tick and ask again.
    /// </summary>
    public bool TryPathSearch(EntityKnight k, Order? o)
    {
        // Fights skip the queue; hunting no longer does (it re-pathed after running game every tick).
        if (PlayerDistance(k) < Config.LodNear || o?.Kind is OrderKind.Fight) return true;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double secs = (now - pathTokenTicks) / (double)System.Diagnostics.Stopwatch.Frequency;
        pathTokenTicks = now;
        double perSec = Config.PathSearchesPerSecond * (0.25 + 0.75 * Gov.Factor);
        pathTokens = Math.Min(perSec, pathTokens + secs * perSec);
        if (pathTokens < 1) return false;
        pathTokens -= 1;
        return true;
    }

    /// <summary>Seconds the 1 s tick listener ran late, smoothed. Above Config.SlowServerLagSeconds the server is struggling.</summary>
    public double ServerLag { get; private set; }
    public bool ServerSlow => Config.ThrottleWhenSlow && (ServerLag > Config.SlowServerLagSeconds || Gov.Factor < 0.5);
    private string foundLoadColumn;
    private int foundLoadTries;

    private void MeasureLoad(float dt) => ServerLag = ServerLag * 0.8 + Math.Max(0, dt - 1) * 0.2;

    /// <summary>A knight that may think less often: the server is slow, he isn't fighting, and no player is near him.</summary>
    public bool MayThrottle(EntityKnight k, Order? o)
    {
        if (!ServerSlow || o == null || o.Kind is OrderKind.Fight or OrderKind.Hunt or OrderKind.Sail or OrderKind.Burn) return false;
        foreach (var plr in sapi.World.AllOnlinePlayers)
            if (plr.Entity != null && plr.Entity.Pos.DistanceTo(k.Pos) < Config.ThrottleBeyondPlayerDistance) return false;
        return true;
    }

    private void TryRecruit(List<EntityKnight> knights, Dictionary<string, int> stock)
    {
        if (HomeChest == null || state.Home is not BlockPos3 home) return;
        int cap = Math.Min(Config.PopulationHardCap < 0 ? int.MaxValue : Config.PopulationHardCap, Config.PopulationBase + Config.PopulationPerStage * Math.Max(0, state.CompletedStage + 1));
        if (state.Knights.Values.Count(m => m.BornDays == null) >= cap) return; // only newcomers count; births have no cap
        // Bill's rule: newcomers only for the founding band; after that the Order grows by births alone.
        if (state.Recruited < 0) state.Recruited = state.Knights.Values.Count(m => m.BornDays == null);
        if (state.Recruited >= Config.FoundingKnights + Config.FoundingSerfs + Config.FoundingRangers + Config.RecruitsAfterFounding) return;
        if (sapi.World.Calendar.TotalDays - state.LastRecruitDays < Config.RecruitIntervalDays) return;

        // Pay the cost in real food from the chest. If we can't, no recruit.
        if (!PayFood(knights, Config.RecruitFoodCost)) return;

        var k = Spawn(new Vec3d(home.X + 0.5, Sense.GroundY(home.X, home.Z), home.Z + 2.5));
        state.LastRecruitDays = sapi.World.Calendar.TotalDays;
        if (k != null)
        {
            Master.RegisterKnight(k.EntityId, sapi.World.Calendar.TotalDays, IsFemale(k));
            state.Recruited++;
            state.Doctrine.Note($"{state.Knights[k.EntityId].Name} takes the vows. We are {state.Knights.Count}.");
        }
    }

    /// <summary>
    /// The founders' one gift (Bill): rations in every pack, and a few beasts led along. Children carry less.
    /// Returns how many food items and animals were given.
    /// </summary>
    /// <summary>The founders' arms, once, when Config.FoundingWeapons is on (Bill). Returns the number of items given.</summary>
    /// <summary>
    /// /holyorder testkit: the tester's shortcut past the camp chest to the features behind it (coordinator 12-14: no
    /// bench got past the chest, so 0.8.146-0.8.149 never ran). Free items, so never part of a fair run: logged loudly.
    /// The goods go into the packs of members nearest home, the reed chest first, and the Order places it the normal way.
    /// </summary>
    private string GiveTestKit()
    {
        if (state == null || state.Knights.Count == 0) return "No Order has been founded.";
        if (state.Home == null) return "No home yet: the Order is still looking for its camp site. Run this again once /holyorder jobs shows a home.";
        var kit = new (string[] Codes, int N, string Type)[]
        {
            (new[] { "game:stationarybasket-east" }, 1, "reed"),
            (new[] { "game:prospectingpick-copper" }, 1, null),
            (new[] { "game:claypot-blue-fired", "game:claypot-red-fired", "game:claypot-fire-fired" }, 1, null),
            (new[] { "game:crock-blue-fired", "game:crock-red-fired", "game:crock-fire-fired" }, 4, null),
            (new[] { "game:bowl-blue-fired", "game:bowl-red-fired", "game:bowl-fire-fired" }, 6, null),
            (new[] { "game:fat" }, 4, null),
        };
        V3? home = state.Home is BlockPos3 h ? h.Center : null;
        var men = state.Knights.Keys.Select(id => sapi.World.GetEntityById(id) as EntityKnight).Where(k => k != null && k.Alive)
            .OrderBy(k => home is V3 hv ? k.Pos.XYZ.SquareDistanceTo(hv.X, hv.Y, hv.Z) : 0.0).Take(12).ToList();
        if (men.Count == 0) return "No member is loaded; stand near the Order and try again.";
        var said = new List<string>();
        int m = 0;
        foreach (var (codes, n, type) in kit)
        {
            CollectibleObject c = null;
            foreach (var code in codes) { c = (CollectibleObject)sapi.World.GetItem(new AssetLocation(code)) ?? sapi.World.GetBlock(new AssetLocation(code)); if (c != null) break; }
            if (c == null) { said.Add($"{codes[0]}: not on this server"); continue; }
            int left = n;
            // The pick to a Ranger: prospecting is Ranger work.
            if (c.Code.Path.StartsWith("prospectingpick")
                && state.Knights.Keys.Select(id => sapi.World.GetEntityById(id) as EntityKnight).FirstOrDefault(x => x != null && x.Alive && IsRanger(x)) is EntityKnight rg)
            {
                var left0 = Items.Give(Items.Slots(rg.KnightInv.Inventory, KnightSlots.FirstCarry), new ItemStack(c, 1), sapi.World);
                if (left0 == null || left0.StackSize == 0) { said.Add($"{c.Code} x1 (to {rg.GetName()})"); continue; }
            }
            // Things that stack to 1 (crocks, bowls, the pot) one at a time, spread over the men.
            for (int tries = 0; left > 0 && tries < men.Count * n; tries++)
            {
                var k = men[m++ % men.Count];
                var st = new ItemStack(c, Math.Min(left, Math.Max(1, c.MaxStackSize)));
                if (type != null) st.Attributes.SetString("type", type);
                int want = st.StackSize;
                var rest = Items.Give(Items.Slots(k.KnightInv.Inventory, KnightSlots.FirstCarry), st, sapi.World);
                left -= want - (rest?.StackSize ?? 0);
            }
            said.Add($"{c.Code} x{n - left}{(left > 0 ? $" ({left} no room)" : "")}");
        }
        sapi.Logger.Warning("[HolyOrder] TEST KIT given (free items, not a fair run): {0}", string.Join(", ", said));
        Master.PlanChanged();
        return "Test kit given to the men nearest home (not a fair run from here): " + string.Join(", ", said);
    }

    private int FoundingArms()
    {
        int given = 0;
        var resolved = new Dictionary<string, CollectibleObject>();
        CollectibleObject Resolve(List<string> patterns)
        {
            string key = string.Join("|", patterns);
            if (resolved.TryGetValue(key, out var hit)) return hit;
            foreach (var pat in patterns)
            {
                hit = pat.Contains('*')
                    ? (CollectibleObject)sapi.World.Items.FirstOrDefault(i => i?.Code != null && Glob.Match(pat, i.Code.ToString()))
                      ?? sapi.World.Blocks.FirstOrDefault(b => b?.Code != null && Glob.Match(pat, b.Code.ToString()))
                    : (CollectibleObject)sapi.World.GetItem(new AssetLocation(pat)) ?? sapi.World.GetBlock(new AssetLocation(pat));
                if (hit != null) break;
            }
            if (hit == null) sapi.Logger.Warning("[HolyOrder] Founding arms: nothing on this server matches {0}; skipped.", key);
            return resolved[key] = hit;
        }
        var trades = Config.FoundingArms?.Where(a => a.Role == "serf").ToList() ?? new();
        int dealt = 0;
        var tradeCount = new Dictionary<string, int>();
        foreach (var id in state.Knights.Keys.OrderBy(i => i).ToList())
        {
            if (sapi.World.GetEntityById(id) is not EntityKnight k || !state.Knights.TryGetValue(id, out var p) || !p.Adult || p.Clergy != ClergyRank.None) continue;
            string role = p.Ranger ? "ranger" : p.Female ? "serf" : p.Estate.IsLord() ? "lord" : p.Estate.IsRetainer() ? "man" : "serf";
            ArmsConfig arms;
            if (role == "serf")
            {
                // Trades dealt in turn, so the camp has a bit of everything (Bill: the tool of their trade).
                if (trades.Count == 0) continue;
                arms = trades[dealt++ % trades.Count];
                if (!string.IsNullOrEmpty(arms.Practice))
                {
                    p.Practice[arms.Practice] = p.PracticeIn(arms.Practice) + 10;
                    p.Trade = arms.Practice;
                    p.Mind?.Nudge(arms.Practice, 0.4);
                }
                tradeCount[arms.Trade] = tradeCount.GetValueOrDefault(arms.Trade) + 1;
            }
            else arms = Config.FoundingArms?.FirstOrDefault(a => a.Role == role);
            if (arms == null) continue;
            var kitItems = arms.Items.AsEnumerable(); // ladies: a trade, no armour (Bill 12-09)
            foreach (var it in kitItems)
            {
                var item = Resolve(it.Patterns);
                if (item == null) continue;
                int n = Math.Max(1, it.Count);
                // A fighting man's weapon goes in his hand, not his pack (bench0868: kit carried, never wielded).
                // Armour is worn, not carried.
                int wearAt = item.Code.Path.StartsWith("armor-head") ? KnightSlots.Head : item.Code.Path.StartsWith("armor-body") ? KnightSlots.Body
                           : item.Code.Path.StartsWith("armor-legs") ? KnightSlots.Legs : -1;
                if (wearAt >= 0 && k.KnightInv.Inventory[wearAt].Empty)
                {
                    k.KnightInv.Inventory[wearAt].Itemstack = new ItemStack(item, 1); k.KnightInv.Inventory[wearAt].MarkDirty(); given++;
                    continue;
                }
                // A shield goes on the left arm.
                if (item.Code.Path.StartsWith("shield") && k.LeftHandItemSlot is { Empty: true } lh)
                {
                    var sh = new ItemStack(item, 1);
                    if (it.Attributes != null) foreach (var (ak, av) in it.Attributes) sh.Attributes.SetString(ak, av);
                    lh.Itemstack = sh; lh.MarkDirty(); given++;
                    continue;
                }
                var hand = k.RightHandItemSlot;
                if (role != "serf" && it == arms.Items[0] && hand != null && hand.Empty && n == 1)
                {
                    hand.Itemstack = new ItemStack(item, 1); hand.MarkDirty(); given++;
                    continue;
                }
                var left = Items.Give(Items.Slots(k.KnightInv.Inventory, KnightSlots.FirstCarry), new ItemStack(item, n), sapi.World);
                given += n - (left?.StackSize ?? 0);
            }
        }
        // Bill 12-09: what each fighting man was given to wear and carry (the tester could not see it otherwise).
        foreach (var id in state.Knights.Keys)
            if (sapi.World.GetEntityById(id) is EntityKnight gk && state.Knights.TryGetValue(id, out var gp) && (gp.Ranger || gp.IsFighter))
                sapi.Logger.Notification("[HolyOrder] founding gear: {0} ({1}) {2}: {3}", gk.GetName(), id, gp.Ranger ? "Ranger" : gp.Estate.ToString(), GearOf(gk));
        if (tradeCount.Count > 0)
            state.Doctrine.Note("The serfs come with the tools of their trades: " + string.Join(", ", tradeCount.Select(kv => $"{kv.Value} {kv.Key}{(kv.Value == 1 ? "" : "s")}")) + ".");
        return given;
    }

    /// <summary>
    /// Columns where a man fell more than 6 blocks (an open shaft, a cliff): every straight walk stops short of them after
    /// that, as a man who saw a brother go down a hole keeps clear of it (bench08130: Hildegard fell 29 into a shaft 50 W of
    /// home, the third fatal fall). Not saved: the next fall marks it again.
    /// </summary>
    private readonly HashSet<(int, int)> knownDrops = new();
    public void NoteDrop(int x, int z) { if (knownDrops.Count < 2000 && knownDrops.Add((x, z)) && knownDrops.Count % 25 == 1) sapi.Logger.Notification("[HolyOrder] known drop marked at {0},{1} ({2} marked)", x, z, knownDrops.Count); }
    public bool HasKnownDrops => knownDrops.Count > 0;
    public bool KnownDrop(int x, int z) => knownDrops.Count > 0 && knownDrops.Contains((x, z));

    private readonly Dictionary<string, long> searchLogged = new();
    public bool ShouldLogSearch(string kind)
    {
        long now = sapi.World.ElapsedMilliseconds;
        if (searchLogged.TryGetValue(kind, out var t) && now - t < 60_000) return false;
        searchLogged[kind] = now; return true;
    }

    /// <summary>An item's code, with the attributes that make its variant (round shields: metal, wood, deco).</summary>
    private static string StackName(ItemStack st)
    {
        if (st == null) return "none";
        string code = st.Collectible?.Code?.ToString() ?? "?";
        var parts = new[] { "metal", "wood", "deco" }.Where(a => st.Attributes?.HasAttribute(a) == true).Select(a => $"{a}:{st.Attributes.GetString(a)}").ToList();
        return parts.Count == 0 ? code : $"{code}{{{string.Join(",", parts)}}}";
    }

    /// <summary>Hand, offhand and worn gear, for logs and /holyorder gear.</summary>
    public static string GearOf(EntityKnight k)
    {
        var inv = k.KnightInv?.Inventory;
        if (inv == null) return "no inventory";
        string S(int i) => inv[i].Empty ? "none" : StackName(inv[i].Itemstack);
        // Weapons and tools in the pack too (bench08132: Lord Reynald died with an empty hand; was his spear in the pack,
        // or gone?).
        var pack = Items.Slots(inv, KnightSlots.FirstCarry).Where(s => !s.Empty && (Weapons.IsWeapon(s.Itemstack) || s.Itemstack.Collectible.Tool != null))
            .Select(s => StackName(s.Itemstack)).ToList();
        return $"hand {S(KnightSlots.RightHand)}, offhand {S(KnightSlots.LeftHand)}, head {S(KnightSlots.Head)}, body {S(KnightSlots.Body)}, legs {S(KnightSlots.Legs)}, pack arms/tools [{string.Join(", ", pack)}]";
    }

    private (int Rations, int Beasts) FoundingProvisions(Vec3d at)
    {
        int rations = 0, beasts = 0;
        var people = state.Knights.Keys.Select(id => sapi.World.GetEntityById(id) as EntityKnight).Where(k => k != null).ToList();
        foreach (var r in Config.FoundingRations)
        {
            CollectibleObject item = sapi.World.GetItem(new AssetLocation(r.Code));
            item ??= sapi.World.GetBlock(new AssetLocation(r.Code));
            if (item == null) { sapi.Logger.Warning("[HolyOrder] Founding ration {0} does not exist on this server; skipped.", r.Code); continue; }
            foreach (var k in people)
            {
                int n = state.Knights[k.EntityId].Adult ? r.PerAdult : r.PerChild;
                if (n <= 0) continue;
                var left = Items.Give(Items.Slots(k.KnightInv.Inventory, KnightSlots.FirstCarry), new ItemStack(item, n), sapi.World);
                rations += n - (left?.StackSize ?? 0);
            }
        }
        foreach (var a in Config.FoundingAnimals)
        {
            EntityProperties type = null;
            // Every grown type that matches the first pattern that matches anything, so a herd gets both sexes and
            // the breeds the mod has (Feverstone: horse-tamed-{male|female}-{shire|quarter|donkey}), not four of one.
            var types = new List<EntityProperties>();
            foreach (var pat in a.Patterns)
            {
                types = sapi.World.EntityTypes.Where(t => Glob.Match(pat, t.Code.ToString()) && !t.Code.Path.Split('-').Any(seg => BabyWords.Contains(seg))).ToList();
                if (types.Count > 0) break;
                if (pat != a.Patterns[^1])
                    sapi.Logger.Notification("[HolyOrder] Founding animals: nothing matches {0} here{1}", pat,
                        pat.Contains(':') && !sapi.ModLoader.IsModEnabled(pat[..pat.IndexOf(':')]) ? $" (mod '{pat[..pat.IndexOf(':')]}' is not loaded)" : "");
            }
            type = types.FirstOrDefault() ?? LooseAnimalMatch(a.Patterns);
            if (types.Count == 0 && type != null) types.Add(type);
            if (type != null) sapi.Logger.Notification("[HolyOrder] Founding animals ({0}x) from: {1}", a.Count, string.Join(", ", types.Select(t => t.Code.ToString())));
            if (type == null)
            {
                var species = a.Patterns.Select(SpeciesOf).Where(s => s != null).Distinct().ToList();
                var near = sapi.World.EntityTypes.Where(t => species.Any(s => t.Code.Path.Contains(s))).Select(t => t.Code.ToString()).Take(12).ToList();
                sapi.Logger.Warning("[HolyOrder] No founding animal matches {0} on this server; skipped. Entity codes here with that name: {1}",
                    string.Join(", ", a.Patterns), near.Count > 0 ? string.Join(", ", near) : "none");
                continue;
            }
            // Alternate the sexes first, then the breeds.
            var ordered = types.GroupBy(t => FemaleWords.Any(w => t.Code.Path.Split('-').Contains(w)))
                .SelectMany(g => g.Select((t, i) => (t, i))).OrderBy(x => x.i).Select(x => x.t).ToList();
            for (int i = 0; i < a.Count; i++)
            {
                type = ordered[i % ordered.Count];
                var e = sapi.World.ClassRegistry.CreateEntity(type);
                if (Config.FoundingAnimalGeneration > 0) e.WatchedAttributes.SetInt("generation", Config.FoundingAnimalGeneration);
                e.Pos.SetPos(at.AddCopy(rng.NextDouble() * 8 - 4, 0, rng.NextDouble() * 8 - 4));
                e.Pos.SetFrom(e.Pos);
                sapi.World.SpawnEntity(e);
                Master?.AdoptAnimal(e.EntityId, e.Code.ToString(), sapi.World.Calendar.TotalDays); // the founders' own beasts
                beasts++;
            }
        }
        return (rations, beasts);
    }

    /// <summary>The animal named in a pattern ("game:goat-*-female-adult" -> "goat").</summary>
    private static string SpeciesOf(string pattern)
    {
        string path = pattern.Contains(':') ? pattern[(pattern.IndexOf(':') + 1)..] : pattern;
        string s = path.Split('-')[0];
        return s.Length == 0 || s.Contains('*') ? null : s;
    }

    private static readonly string[] FemaleWords = { "female", "hen", "ewe", "sow", "doe", "mare", "cow", "nanny" };
    private static readonly string[] MaleWords = { "male", "rooster", "ram", "boar", "buck", "stallion", "bull", "billy" };

    /// <summary>
    /// When the exact codes don't exist (the game renames its animals between versions): any grown animal of the same
    /// kind and sex, whatever the order of the parts of its code.
    /// </summary>
    private EntityProperties LooseAnimalMatch(List<string> patterns)
    {
        foreach (var pat in patterns)
        {
            string species = SpeciesOf(pat);
            if (species == null) continue;
            var parts = pat.Split('-');
            bool female = parts.Contains("female"), male = parts.Contains("male");
            var hit = sapi.World.EntityTypes.Where(t =>
            {
                var segs = t.Code.Path.Split('-');
                if (segs[0] != species || segs.Any(BabyWords.Contains)) return false;
                if (female && !segs.Any(FemaleWords.Contains)) return false;
                if (male && !segs.Any(MaleWords.Contains)) return false;
                return true;
            }).OrderBy(t => t.Code.Domain == "game" ? 0 : 1).ThenBy(t => t.Code.Path.Length).FirstOrDefault();
            if (hit != null) { sapi.Logger.Notification("[HolyOrder] Founding animal {0}: using {1}.", pat, hit.Code); return hit; }
        }
        return null;
    }

    private static readonly string[] BabyWords = { "baby", "calf", "lamb", "kid", "foal", "piglet", "chick", "pup", "cub" };

    private const string FoundingAttr = "holyorderFounding";
    private int orphansRemoved;

    private EntityKnight Spawn(Vec3d at, bool? female = null)
    {
        bool fem = female ?? rng.Next(2) == 1;
        var type = sapi.World.GetEntityType(new AssetLocation(KnightCode + (fem ? "-female" : "-male")));
        if (type == null) { sapi.Logger.Error("[HolyOrder] Entity type {0} not found", KnightCode); return null; }
        var e = (EntityKnight)sapi.World.ClassRegistry.CreateEntity(type);
        e.Pos.SetPos(at);
        e.Pos.SetFrom(e.Pos);
        if (order?.State?.FoundingId is string fid) e.WatchedAttributes.SetString(FoundingAttr, fid);
        sapi.World.SpawnEntity(e);
        return e;
    }

    // ------------------------------------------------------------------ commands

    /// <summary>Founds the Order at a loaded spot (the founders, their households and provisions). Returns the report.</summary>
    private string FoundAt(ICoreServerAPI api, Vec3d at)
    {
        foundLoadTries = 0;
        at = new Vec3d(at.X, Sense.GroundY((int)at.X, (int)at.Z), at.Z);
        if (state.FoundedDays >= 0)
        {
            // The old Order died out. A new one is founded by knights, not by the serfs a living Order
            // recruits; it keeps the chronicle and the lessons of the old one, nothing else.
            var lessons = state.Doctrine;
            state = new FactionState { Doctrine = lessons };
            Master = NewMaster();
            HomeChest = null;
            lessons.Note("The Order had died out. It is founded anew.");
        }
        state.FoundingId = Guid.NewGuid().ToString("N");
        // The men first (the first of them is Grand Master), then the serfs, spread over a few blocks.
        int men = Math.Max(1, Config.FoundingKnights), lords = Math.Clamp(Config.FoundingLords, 1, men), serfs = Math.Max(0, Config.FoundingSerfs);
        double now = api.World.Calendar.TotalDays;
        Vec3d Near(Vec3d c, double spread) => c.AddCopy(rng.NextDouble() * 2 * spread - spread, 0, rng.NextDouble() * 2 * spread - spread);
        for (int i = 0; i < men + serfs; i++)
        {
            // The fighting men are men (Bill: "20 men"); the serfs are men and women.
            var k = Spawn(Near(at, i < men ? 1.5 : 4), i < men ? false : null);
            var estate = i < lords ? Estate.Noble : i < men ? Estate.ManAtArms : Estate.Serf;
            if (k != null) Master.RegisterKnight(k.EntityId, now, IsFemale(k), estate);
        }
        // The Rangers: men-at-arms of proven woodcraft, sworn into the lances, sent out at once.
        for (int i = 0; i < Math.Max(0, Config.FoundingRangers); i++)
        {
            var r = Spawn(Near(at, 1.5), false);
            if (r == null) continue;
            Master.RegisterKnight(r.EntityId, now, false, Estate.ManAtArms);
            var rp = state.Knights[r.EntityId];
            rp.Ranger = true; rp.RangerSinceDays = now;
        }
        // Their households: every lord brings a wife, most bring children; some men-at-arms and serfs too.
        int wives = 0, children = 0;
        if (Config.FoundingFamilies)
        {
            var ff = Master.FoundingFamilies;
            ff.MenAtArmsMarried = Config.FoundingMenAtArmsMarried; ff.SerfsMarried = Config.FoundingSerfsMarried;
            ff.MaxChildrenLord = Config.FoundingMaxChildrenLord; ff.MaxChildrenCommon = Config.FoundingMaxChildrenCommon;
            var byId = new Dictionary<long, EntityKnight>();
            foreach (var id in state.Knights.Keys) if (api.World.GetEntityById(id) is EntityKnight ek) byId[id] = ek;
            foreach (var h in Master.PlanFoundingHouseholds())
            {
                var where = byId.TryGetValue(h.HusbandId, out var hb) ? hb.Pos.XYZ : at;
                long? wifeId = h.WifeId;
                if (wifeId == null)
                {
                    var w = Spawn(Near(where, 1), true);
                    if (w == null) continue;
                    Master.RegisterKnight(w.EntityId, now, true, h.WifeEstate);
                    wifeId = w.EntityId; wives++;
                }
                Master.MarryFounders(h.HusbandId, wifeId.Value);
                foreach (var (female, age) in h.Children)
                {
                    var c = Spawn(Near(where, 1.5), female);
                    if (c == null) continue;
                    Master.RegisterFoundingChild(c.EntityId, h.HusbandId, wifeId, female, age, now);
                    children++;
                }
            }
        }
        var (rations, beasts) = FoundingProvisions(at);
        int arms = Config.FoundingWeapons ? FoundingArms() : 0;
        state.Recruited = state.Knights.Count;
        state.Doctrine.Note($"They bring {rations} rations in their packs and {beasts} beasts. After this, nothing comes that they do not make.");
        state.Doctrine.Note(Config.FoundingWeapons
            ? $"They come armed and tooled ({arms} weapons, arrows and tools among them: FoundingWeapons is on)."
            : "They come with no weapons or tools but their hands (FoundingWeapons is off): they must knap and craft their own.");
        try { Master?.ApplyLessons(announce: true); } catch (Exception e) { sapi.Logger.Warning("[HolyOrder] lessons: {0}", e.Message); }
        state.Doctrine.Note($"The {state.Name} is founded: {lords} lords, {men - lords} men-at-arms, {Config.FoundingRangers} Rangers and {serfs} serfs, with {wives} wives who came with their husbands and {children} children, and nothing else.");
        return ($"Founded with {men} men ({lords} lords), {Config.FoundingRangers} Rangers, {serfs} serfs, {wives} more wives and {children} children: {state.Knights.Count} souls.");
    }

    /// <summary>
    /// The spot isn't loaded: load it and found there as soon as it is (players and the PC tester ran /holyorder found,
    /// got "loading, try again" and never did). Checks once a second for half a minute.
    /// </summary>
    /// <summary>
    /// The founding spot and its 8 neighbouring columns are loaded down to the ground, so the height map is real.
    /// The 0.8.14 stub Order: the height map of a half-loaded column reads 0, the founders were put at the bottom of
    /// the world, and the Order on record had nobody in it.
    /// </summary>
    private bool AreaReady(ICoreServerAPI api, Vec3d at)
    {
        int cs = GlobalConstants.ChunkSize, cx = (int)at.X / cs, cz = (int)at.Z / cs;
        for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++)
                if (api.WorldManager.GetMapChunk(cx + dx, cz + dz) == null) return false;
        int h = api.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos((int)at.X, 0, (int)at.Z));
        if (h <= 1) return false;
        return api.World.BlockAccessor.GetChunkAtBlockPos(new BlockPos((int)at.X, h, (int)at.Z)) != null;
    }

    /// <summary>A few seconds after founding: if none of the founders is in the world, the founding failed; clear it.</summary>
    private void CheckFounding(ICoreServerAPI api, IServerPlayer caller)
    {
        api.Event.RegisterCallback(_ =>
        {
            if (state.Knights.Count == 0 || FoundersLoaded() > 0) return;
            string msg = $"Founding failed: none of the {state.Knights.Count} founders is in the world (the ground there may not have loaded). The record is cleared; run /holyorder found again.";
            api.Logger.Warning("[HolyOrder] " + msg);
            caller?.SendMessage(GlobalConstants.GeneralChatGroup, msg, EnumChatType.CommandSuccess);
            ClearOrder();
        }, 5000);
    }

    private int FoundersLoaded() => state.Knights.Keys.Count(id => sapi.World.GetEntityById(id) is EntityKnight { Alive: true });

    private void ClearOrder()
    {
        foreach (var k in LoadedKnights().ToList()) k.Die(EnumDespawnReason.Removed);
        state = new FactionState();
        Master = NewMaster();
        HomeChest = null;
        kingdoms.Clear();
    }

    private void FoundWhenLoaded(ICoreServerAPI api, Vec3d at, IServerPlayer caller, int tries = 0)
    {
        void Tell(string msg)
        {
            api.Logger.Notification("[HolyOrder] " + msg);
            caller?.SendMessage(GlobalConstants.GeneralChatGroup, msg, EnumChatType.CommandSuccess);
        }
        if (state.Knights.Count > 0) return;
        if (AreaReady(api, at))
        {
            try { Tell(FoundAt(api, at)); CheckFounding(api, caller); }
            catch (Exception e) { Tell("Founding failed: " + e.Message); api.Logger.Error(e); }
            return;
        }
        if (tries >= 30) { Tell("The area still hasn't loaded after 30 seconds. Stand there and run /holyorder found without coordinates, or pick another place."); return; }
        if (tries % 5 == 0)
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                    api.WorldManager.LoadChunkColumnPriority((int)at.X / GlobalConstants.ChunkSize + dx, (int)at.Z / GlobalConstants.ChunkSize + dz);
        api.Event.RegisterCallback(_ => FoundWhenLoaded(api, at, caller, tries + 1), 1000);
    }

    private void RegisterCommands(ICoreServerAPI api)
    {
        var p = api.ChatCommands.Parsers;
        api.ChatCommands.Create("tithe")
            .WithDescription("Your standing with the Holy Order: tithe paid and protection.")
            .RequiresPrivilege(Privilege.chat)
            .RequiresPlayer()
            .HandleWith(args =>
            {
                if (state == null || Master == null) return TextCommandResult.Success("There is no Order here.");
                double now = sapi.World.Calendar.TotalDays;
                string where = state.TitheChest is BlockPos3 tc && state.Placed.Contains(FactionState.Key(tc)) ? $"The tithe chest stands at {tc.X - sapi.World.DefaultSpawnPosition.AsBlockPos.X}, {tc.Y}, {tc.Z - sapi.World.DefaultSpawnPosition.AsBlockPos.Z}." : "The Order has no tithe chest yet.";
                if (!state.Subjects.TryGetValue(args.Caller.Player.PlayerName, out var sub) || !sub.IsProtected(now))
                    return TextCommandResult.Success($"You are not under the Order's protection. {Master.TerritorySettings.TitheValue:0} worth of goods buys {Master.TerritorySettings.TithePeriodDays:0} days. {where}");
                return TextCommandResult.Success($"You are a protected subject until day {sub.PaidUntilDays:0} (today {now:0}). Paid in all: {sub.TotalPaid:0.#}. {where}");
            });
        api.ChatCommands.Create("holyorder")
            .WithDescription("The Holy Order AI faction")
            .RequiresPrivilege(Privilege.controlserver)
            .BeginSubCommand("found")
                .WithDescription("Found the Order at your position, or at x y z: map coordinates as the in-game map shows them (relative to spawn), or =x =y =z for absolute ones.")
                .WithArgs(p.OptionalWorldPosition("pos"))
                .HandleWith(args =>
                {
                    if (state.Knights.Count > 0)
                    {
                        // A founding that left a record and nobody in the world (founded less than 2 days ago, no
                        // member loaded anywhere) is cleared and redone rather than blocking for good.
                        bool stub = FoundersLoaded() == 0 && (state.FoundedDays < 0 || api.World.Calendar.TotalDays - state.FoundedDays < 2);
                        if (!stub) return TextCommandResult.Error("The Order already exists. Use /holyorder reset first.");
                        api.Logger.Warning("[HolyOrder] Clearing a failed founding ({0} on record, none in the world) and founding again.", state.Knights.Count);
                        ClearOrder();
                    }
                    var at = args.Parsers[0].IsMissing ? args.Caller.Entity?.Pos.XYZ : args[0] as Vec3d;
                    if (at == null) return TextCommandResult.Error("No position. From the console give one: /holyorder found x y z");
                    // Plain numbers are map coordinates (relative to spawn, as the in-game map shows them); =x =y =z are
                    // absolute. Absolute numbers typed plain land far outside the world: take them as absolute instead.
                    var spawn = api.World.DefaultSpawnPosition.XYZ;
                    bool Inside(Vec3d v) => v.X >= 0 && v.Z >= 0 && v.X < api.WorldManager.MapSizeX && v.Z < api.WorldManager.MapSizeZ;
                    if (!Inside(at) && !args.Parsers[0].IsMissing)
                    {
                        var asAbsolute = new Vec3d(at.X - spawn.X, at.Y, at.Z - spawn.Z);
                        if (!Inside(asAbsolute))
                            return TextCommandResult.Error("That position is outside the world. Give map coordinates (as the map shows them) or absolute ones as =x =y =z.");
                        at = asAbsolute;
                    }
                    KeepLoaded(at);
                    if (!AreaReady(api, at))
                    {
                        FoundWhenLoaded(api, at, args.Caller.Player as IServerPlayer);
                        return TextCommandResult.Success("That area isn't loaded yet. Loading it now; the Order will be founded there as soon as it is ready (up to 30 seconds).");
                    }
                    var report = FoundAt(api, at);
                    CheckFounding(api, args.Caller.Player as IServerPlayer);
                    return TextCommandResult.Success(report);
                })
            .EndSubCommand()
            .BeginSubCommand("mind")
                .WithDescription("One person's mind: mood, what they want, likes, fears and memories. By full name (\"Dame Margery Coldwell\"), part of it, or entity id.")
                .WithArgs(p.All("name"))
                .HandleWith(args =>
                {
                    string q = ((string)args[0] ?? "").Trim().ToLowerInvariant();
                    if (q.Length == 0) return TextCommandResult.Error("Give a name or an id.");
                    if (long.TryParse(q, out long id))
                        return state.Knights.TryGetValue(id, out var byId) ? TextCommandResult.Success(Master.DescribeMind(byId)) : TextCommandResult.Error("Nobody with that id.");
                    int Score(KnightProfile k)
                    {
                        string n = k.Name.ToLowerInvariant(), st = k.Styled.ToLowerInvariant();
                        return n == q || st == q ? 0 : k.FirstName.ToLowerInvariant() == q ? 1 : st.StartsWith(q) || n.StartsWith(q) ? 2 : 3;
                    }
                    var who = state.Knights.Values.Where(k => k.Name.ToLowerInvariant().Contains(q) || k.Styled.ToLowerInvariant().Contains(q))
                        .OrderBy(Score).ThenBy(k => k.EntityId).ToList();
                    if (who.Count == 0) return TextCommandResult.Error("Nobody of that name.");
                    return TextCommandResult.Success(Master.DescribeMind(who[0]) + (who.Count > 1
                        ? $"\n({who.Count - 1} others match; use the id: {string.Join(", ", who.Skip(1).Take(6).Select(k => $"{k.Name} #{k.EntityId}"))})" : ""));
                })
            .EndSubCommand()
            .BeginSubCommand("moods")
                .WithDescription("How the people feel, by estate, and what they most want.")
                .HandleWith(_ =>
                {
                    var lines = state.Knights.Values.GroupBy(k => k.Estate).Select(g => $"{g.Key}: mood {g.Average(k => Master.MindOf(k).Mood):+0.00;-0.00} ({g.Count()}); most want {string.Join(", ", g.GroupBy(k => k.Mind?.Ambition ?? "-").OrderByDescending(x => x.Count()).Take(3).Select(x => $"{x.Key} {x.Count()}"))}");
                    return TextCommandResult.Success(string.Join("\n", lines));
                })
            .EndSubCommand()
            .BeginSubCommand("testkit")
                .WithDescription("TESTING ONLY, breaks the no-free-items rule: hands the founders a reed chest, a copper prospecting pick, a cooking pot, 4 crocks, 6 bowls and 4 fat, so later features (pot meals, serving, sealing, prospecting) can be tested without waiting on the chest. Logged as a test kit.")
                .HandleWith(_ => TextCommandResult.Success(GiveTestKit()))
            .EndSubCommand()
            .BeginSubCommand("cullfounding")
                .WithDescription("Admin cleanup for worlds founded before 0.8.10: removes the founding animals beyond one herd (the config bug spawned a herd per restart). Loaded animals only; run again near the others.")
                .HandleWith(_ =>
                {
                    if (state.FoundedDays < 0) return TextCommandResult.Error("No Order has been founded.");
                    var founders = state.Herd.Values.Where(h => Math.Abs(h.AcquiredDays - state.FoundedDays) < 0.05).OrderBy(h => h.EntityId).ToList();
                    var kept = new Dictionary<AnimalConfig, int>();
                    int removed = 0, unloaded = 0, keptN = 0;
                    foreach (var h in founders)
                    {
                        var cfgFor = Config.FoundingAnimals.FirstOrDefault(a => a.Patterns.Any(pt => Glob.Match(pt, h.Code)))
                                     ?? Config.FoundingAnimals.FirstOrDefault(a => a.Patterns.Select(SpeciesOf).Any(sp => sp != null && h.Code.Contains(sp)));
                        int have = cfgFor != null && kept.TryGetValue(cfgFor, out var n) ? n : 0;
                        if (cfgFor != null && have < cfgFor.Count) { kept[cfgFor] = have + 1; keptN++; continue; }
                        if (h.RiderId != null) { keptN++; continue; } // a knight's own mount stays
                        var e = sapi.World.GetEntityById(h.EntityId);
                        if (e == null) { unloaded++; continue; }
                        e.Die(EnumDespawnReason.Removed);
                        state.Herd.Remove(h.EntityId);
                        removed++;
                    }
                    return TextCommandResult.Success($"Founding herd: kept {keptN}, removed {removed}, {unloaded} more are not loaded (stand near them and run this again).");
                })
            .EndSubCommand()
            .BeginSubCommand("status")
                .WithDescription("What the Order is doing and planning.")
                .HandleWith(_ => TextCommandResult.Success(Status()))
            .EndSubCommand()
            .BeginSubCommand("chronicle")
                .WithDescription("The last entries of the Order's chronicle: what it has learned.")
                .WithArgs(p.OptionalInt("count", 15))
                .HandleWith(args =>
                {
                    int n = (int)args[0];
                    return TextCommandResult.Success(string.Join("\n", state.Doctrine.Chronicle.TakeLast(n)));
                })
            .EndSubCommand()
            .BeginSubCommand("territory")
                .WithDescription("The Order's lands and the players who pay the tithe.")
                .HandleWith(_ =>
                {
                    double now = sapi.World.Calendar.TotalDays;
                    var lands = Master.Territory().Select(c => $"{c.Name}: radius {c.Radius:0} around {c.Center.X:0},{c.Center.Z:0}");
                    var subs = state.Subjects.Values.Select(s => $"{s.Name}: {(s.IsProtected(now) ? $"protected to day {s.PaidUntilDays:0}" : "not paying")}, paid {s.TotalPaid:0.#}");
                    return TextCommandResult.Success(string.Join("\n", lands.Concat(subs)));
                })
            .EndSubCommand()
            .BeginSubCommand("jobs")
                .WithDescription("The work the Grand Master planned on his last think, by priority.")
                .HandleWith(_ => TextCommandResult.Success(Master == null ? "No Grand Master." :
                    $"Home {(state.Home is BlockPos3 jh ? jh.ToString() : "none")}, shelter {(state.Shelter is BlockPos3 js ? $"{state.ShelterKind} {js}" : "none")}, stage done {state.CompletedStage}{StageProgress()}, chest {(HomeChest != null ? "yes" : "no")}\n" +
                    $"Stage: {Master.StageWhy}\n" +
                    string.Join("\n", Master.LastJobs.GroupBy(j => j.Label).Select(g => (g.Key, g.Max(j => j.Priority), g.Count()))
                        .OrderByDescending(x => x.Item2).Select(x => $"{x.Item2:0.0}  {x.Key}" + (x.Item3 > 1 ? $" (x{x.Item3})" : ""))) +
                    (failTally.Count == 0 ? "" : "\nFailures, last 5 min: " + string.Join("; ", failTally.OrderByDescending(kv => kv.Value).Take(6).Select(kv => $"{kv.Key} x{kv.Value}")))))
            .EndSubCommand()
            .BeginSubCommand("score")
                .WithDescription("One-screen benchmark score: camp, chest, souls, deaths by cause, idle share, food, stuck orders.")
                .HandleWith(_ => TextCommandResult.Success(Score()))
            .EndSubCommand()
            .BeginSubCommand("kitchen")
                .WithDescription("Pot meals: firepit, pot, meal recipes and what in store would fill the pot, crocks and bowls.")
                .HandleWith(_ => TextCommandResult.Success(Master == null ? "No Grand Master." : "Kitchen: " + Master.KitchenStatus
                    + "\n" + string.Join("\n", Master.LastJobs.Where(j => j.Label.Contains("meal") || j.Label.Contains("pot") || j.Label.Contains("Crocks") || j.Label.Contains("Bowls") || j.Label.Contains("Serve")).Take(8).Select(j => $"{j.Label} pri {j.Priority:0.0}"))))
            .EndSubCommand()
            .BeginSubCommand("herd")
                .WithDescription("Herd and herdsmen: why the herd planning stopped, paddocks, kept beasts, herdsmen, traps and what was done.")
                .HandleWith(_ =>
                {
                    if (Master == null) return TextCommandResult.Success("No Grand Master.");
                    var lines = new List<string> { "Herd planning: " + Master.HerdStatus };
                    foreach (var pd in state.Paddocks)
                        lines.Add($"{pd.Name}: {pd.Placements.Count(p => state.Placed.Contains(FactionState.Key(p.Pos)))}/{pd.Placements.Count} placed");
                    lines.Add("Kept: " + (state.Herd.Count == 0 ? "none" : string.Join(", ", state.Herd.Values.GroupBy(a => a.Code.Split(':').Last().Split('-')[0]).Select(g => $"{g.Count()} {g.Key}"))));
                    lines.Add("Herdsmen: " + (state.Herdsmen.Count == 0 ? "none" : string.Join(", ", state.Herdsmen.Select(id => state.Knights.TryGetValue(id, out var p) ? p.Name : "#" + id))));
                    lines.Add("Traps: " + (state.Traps.Count == 0 ? "none" : string.Join("; ", state.Traps.Select(t => $"{t.For} at {t.Pos.X},{t.Pos.Z}"))));
                    var herdJobs = Master.LastJobs.Where(j => j.Label.Contains("herd") || j.Label.Contains("trap") || j.Label.Contains("Milk") || j.Label.Contains("eggs") || j.Label.Contains("Slaughter")
                        || j.Label.Contains("addock") || j.Label.Contains("Feed") || j.Label.Contains("Bring in") || j.Label.Contains("Fertiliser") || j.Label.Contains("milk pail")).Select(j => $"{j.Priority:0.0} {j.Label}").Distinct().ToList();
                    lines.Add("Jobs now: " + (herdJobs.Count == 0 ? "none" : string.Join("; ", herdJobs)));
                    lock (EntityBehaviorKnightBrain.HusbandryTally)
                        lines.Add("Done since start: " + (EntityBehaviorKnightBrain.HusbandryTally.Count == 0 ? "nothing" : string.Join(", ", EntityBehaviorKnightBrain.HusbandryTally.Select(kv => $"{kv.Key} {kv.Value}"))));
                    return TextCommandResult.Success(string.Join("\n", lines));
                })
            .EndSubCommand()
            .BeginSubCommand("houses")
                .WithDescription("The noble houses: heads, heirs, prestige, alliances and rivalries, betrothals.")
                .HandleWith(_ =>
                {
                    string Who(long? id) => id is long i && state.Knights.TryGetValue(i, out var p) ? p.Styled : "none";
                    var lines = state.Houses.Values.OrderByDescending(h => h.Prestige).Select(h =>
                        $"{h.Name}{(h.ParentHouse != null ? $" (cadet of House {h.ParentHouse})" : "")}{(h.Abroad ? " (abroad, kin by marriage)" : "")}: {h.Arms}. Head {Who(h.HeadId)}, heir {Who(h.HeirId)}, prestige {h.Prestige}, lands {(h.Fiefs.Count > 0 ? string.Join(", ", h.Fiefs) : "none")}; {Master.KnownFor(h)} (worth {Master.NameWorth(h):0.#})").ToList();
                    foreach (var p in state.Knights.Values.Where(p => p.Upbringing is "driven to redeem the name" or "bitter at the name" or "raised proud")) lines.Add($"{p.Styled}: {p.Upbringing}");
                    foreach (var (key, v) in state.HouseRelations.Where(kv => Math.Abs(kv.Value) >= 30)) lines.Add($"{key.Replace("|", " and ")}: {(v > 0 ? "allied" : "rivals")} ({v})");
                    foreach (var b in state.Betrothals) lines.Add($"Betrothed: {Who(b.ManId)} and {Who(b.WomanId)}, dowry {b.DowryMarks} marks pledged");
                    return TextCommandResult.Success(lines.Count > 0 ? string.Join("\n", lines) : "No noble houses yet.");
                })
            .EndSubCommand()
            .BeginSubCommand("cults")
                .WithDescription("Secret cults among the people (admin's eye: the Church knows only the names it has).")
                .HandleWith(_ =>
                {
                    if (state.Cults.Count == 0) return TextCommandResult.Success("No cults have formed.");
                    string Who(long id) => state.Knights.TryGetValue(id, out var p) || state.Outlaws.TryGetValue(id, out p) ? p.Name : "#" + id;
                    return TextCommandResult.Success(string.Join("\n", state.Cults.OrderBy(c => c.Ended).Select(c =>
                        $"{c.Name} ({c.Kind}{(c.Ended ? ", ended" : c.Approved ? ", sanctioned" : "")}): {c.Object}. " +
                        $"{c.Members.Count} members{(c.LeaderId is long l ? ", led by " + Who(l) : "")}; known to the Church: {(c.Known.Count > 0 ? string.Join(", ", c.Known.Select(Who)) : "none")}; " +
                        $"suspicion {c.Suspicion:0}; {c.Rites} rites{(c.MeetingSpot is V3 m ? $" at {m.X:0},{m.Z:0}" : "")}" +
                        string.Concat(c.History.TakeLast(3).Select(h => "\n  " + h)))));
                })
            .EndSubCommand()
            .BeginSubCommand("load")
                .WithDescription("The shared load governor: headroom, timer lag, ms per second by mod, and how members are thinking.")
                .HandleWith(_ =>
                {
                    var ks = LoadedKnights().ToList();
                    var tiers = ks.GroupBy(k => ThinkEvery(k, k.GetBehavior<EntityBehaviorKnightBrain>()?.Order)).OrderBy(g => g.Key).Select(g => $"every {g.Key}: {g.Count()}");
                    return TextCommandResult.Success($"Headroom {Gov.Factor:0.00} (lag {Gov.LagMs:0.0} ms -> {Gov.LagFactor:0.00}, budget -> {Gov.BudgetFactor:0.00} of {Gov.BudgetMsPerSecond:0} ms/s)\n" +
                        "Ms per second: " + string.Join(", ", Gov.Rates.Select(kv => $"{kv.Key} {kv.Value:0.0}")) + "\n" +
                        "Slowest parts of the think (ms): " + string.Join(", ", Master.PhaseMs.OrderByDescending(kv => kv.Value).Take(6).Select(kv => $"{kv.Key} {kv.Value:0.0}")) + "\n" +
                        "Whole second (ms): " + string.Join(", ", OuterMs.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value:0.0}")) + "\n" +
                        $"Members loaded: {ks.Count}; thinking {string.Join(", ", tiers)}; rangers' places {state.RangerPlaces.Count(p => p.Done)}/{state.RangerPlaces.Count}\n" +
                        $"Bodies by part (ms/s): {string.Join(", ", BodyParts.Where(kv => kv.Value >= 0.5).OrderByDescending(kv => kv.Value).Take(8).Select(kv => $"{kv.Key} {kv.Value:0}"))}; path searches {PathsPerSecond:0.0}/s\n" +
                        "Slowest single plans, last 5 min (ms): " + (Master.SlowPlans.Count == 0 ? "none over 20" : string.Join(", ", Master.SlowPlans.OrderByDescending(kv => kv.Value.Ms).Take(5).Select(kv => $"{kv.Key} {kv.Value.Ms:0}"))) + "\n" +
                        $"Members on record: {state.Knights.Count}; chunk columns held loaded: {forcedColumns.Count} (radius {Config.KeepLoadedRadius}); players online: {sapi.World.AllOnlinePlayers.Length}");
                })
            .EndSubCommand()
            .BeginSubCommand("calls")
                .WithDescription("Calls to arms: who was asked, who answered, who refused, and how it ended.")
                .HandleWith(_ =>
                {
                    string Who(long? id) => id is long i && state.Knights.TryGetValue(i, out var p) ? p.Styled : "unknown";
                    var lines = state.Musters.OrderByDescending(m => m.CalledDays).Take(12).Select(m =>
                        $"#{m.Id} {(m.Seat == GrandMaster.Motherhouse ? "the motherhouse" : m.Seat)} vs {m.Group} at {m.Target.X:0},{m.Target.Z:0}: {m.Men.Count} ({m.Force}) under {Who(m.LeaderId)}, asked by {Who(m.RequesterId)}; " +
                        $"called day {m.CalledDays:0.0}, set out {m.DepartDays:0.0}{(m.ArrivedDays >= 0 ? $", there {m.ArrivedDays:0.0}" : "")}; {(m.Done ? m.Outcome : "in the field")}").ToList();
                    lines.AddRange(state.Doctrine.Chronicle.Where(c => c.Contains("will not send men") || c.Contains("calls for help")).TakeLast(6));
                    return TextCommandResult.Success(lines.Count > 0 ? string.Join("\n", lines) : "No calls to arms yet.");
                })
            .EndSubCommand()
            .BeginSubCommand("council")
                .WithDescription("Who sits on the Grand Master's council and what it last decided.")
                .HandleWith(_ =>
                {
                    var offices = state.Knights.Values.Where(p => p.Office != Office.None).OrderBy(p => p.Office).Select(p => $"{p.Office}: {p.Styled}");
                    return TextCommandResult.Success(string.Join("\n", offices.Concat(state.CouncilLog.TakeLast(10))));
                })
            .EndSubCommand()
            .BeginSubCommand("news")
                .WithDescription("What the motherhouse and each fief know, letters on the road, birds in the air, dovecotes.")
                .HandleWith(_ =>
                {
                    var lines = new List<string>();
                    double now = sapi.World.Calendar.TotalDays;
                    foreach (var (seat, known) in state.SeatNews)
                    {
                        lines.Add($"{(seat == GrandMaster.Motherhouse ? "The motherhouse" : seat)} knows:");
                        foreach (var h in known.Values.OrderByDescending(h => h.Seen).Take(8))
                            if (state.NewsItems.TryGetValue(h.Id, out var n))
                                lines.Add($"  {n.Kind} {n.Group} x{h.Count} at {h.Pos.X:0},{h.Pos.Z:0}, seen {(now - h.Seen) * 24:0}h ago, heard {(now - h.HeardDays) * 24:0}h ago{(h.Hops > 0 ? $", rumour ({h.Hops} tellings)" : "")}");
                    }
                    foreach (var l in state.Letters) lines.Add($"Letter {l.From} -> {l.To}: {(l.RiderId == -1 ? "by bird" : l.RiderId is long r && state.Knights.TryGetValue(r, out var p) ? "carried by " + p.Styled : "waiting for a rider")}");
                    foreach (var f in state.Flights) lines.Add($"A bird is flying to {f.To}, due in {(f.ArriveDays - now) * 24 * 60:0} game minutes.");
                    foreach (var lo in state.Lofts) lines.Add($"Dovecote at {lo.Seat}: {(lo.Done ? $"{lo.Birds} of its own birds home, holding {string.Join(", ", lo.Holding.Select(kv => kv.Value + " of " + kv.Key))}" : "being built")}");
                    lines.Add($"{state.Carrying.Count(c => c.Value.Count > 0)} members carry news in their heads.");
                    return TextCommandResult.Success(string.Join("\n", lines));
                })
            .EndSubCommand()
            .BeginSubCommand("strife")
                .WithDescription("Rebels, brigands, risings, slightings, ruins, Rangers and the serfs' hunger.")
                .HandleWith(_ =>
                {
                    var lines = new List<string>();
                    double now = sapi.World.Calendar.TotalDays;
                    foreach (var b in state.Bands)
                        lines.Add($"{b.GroupKey} ({b.Kind}): {b.Members.Count} of {b.StartCount} left, camp {b.Camp.X:0},{b.Camp.Z:0}{(b.LeaderId is long l && state.Outlaws.TryGetValue(l, out var lp) ? ", led by " + lp.Styled : "")}{(b.WarDeclared ? ", at war with the Order" : "")}{(b.Robberies > 0 ? $", {b.Robberies} killed on the roads" : "")}");
                    foreach (var sl in state.Slightings) lines.Add($"Slighting {sl.Name}: {sl.Breaches.Count(x => state.Placed.Contains(FactionState.Key(x)))}/{sl.Breaches.Count} breached, hall {(sl.HallBurned ? "burned" : "standing")}");
                    foreach (var r in state.Ruins) lines.Add($"Ruins of {r.Name} ({r.Traitor}), razed {now - r.RazedDays:0} days ago");
                    lines.Add("Rangers: " + string.Join(", ", state.Knights.Values.Where(p => p.Ranger).Select(p => p.Styled).DefaultIfEmpty("none yet")));
                    lines.Add($"Hunger: {state.HungryDays:0.0} days{(state.StrikeUntilDays > now ? ", the serfs are on strike" : "")}");
                    return TextCommandResult.Success(string.Join("\n", lines));
                })
            .EndSubCommand()
            .BeginSubCommand("roads")
                .WithDescription("Roads, waystations and who holds them.")
                .HandleWith(_ => TextCommandResult.Success(string.Join("\n",
                    state.Roads.Select(r => $"Road to {r.To}: {r.Cells.Count(c => state.Placed.Contains(FactionState.Key(c.Pos)))}/{r.Cells.Count} laid{(r.Done ? ", finished" : "")}")
                    .Concat(state.Waystations.Select(w => $"{w.Name}: {(w.Done ? "raised" : "building")}, held by {(w.GarrisonId is long g && state.Knights.TryGetValue(g, out var p) ? p.Styled : "nobody")}"))
                    .DefaultIfEmpty("No roads yet: the first is surveyed when a fief's ringwork stands."))))
            .EndSubCommand()
            .BeginSubCommand("calendar")
                .WithDescription("The holy days of the Ashen Sun, and any rites on the calendar.")
                .HandleWith(_ =>
                {
                    int dpm = sapi.World.Calendar.DaysPerMonth;
                    var lines = new List<string>();
                    for (int m = 1; m <= 12; m++)
                        for (int d = 1; d <= dpm; d++)
                            if (GrandMaster.HolyDayOn(m, d, dpm, state.FoundedMonth, state.FoundedDayOfMonth) is HolyDay h) lines.Add($"Month {m}, day {d}: {h.Name} ({h.Kind})");
                    lines.Add("Every 7th day: the Sabbath. Daily: Kindling at dawn, Zenith at noon, Embers at dusk, Vigil at night.");
                    foreach (var c in state.Ceremonies) lines.Add($"Coming: {c.Title} on day {c.DueDays:0.0}.");
                    return TextCommandResult.Success(string.Join("\n", lines));
                })
            .EndSubCommand()
            .BeginSubCommand("gear")
                .WithDescription("What a member has on: right hand, offhand, head, body, legs (with shield attributes). 'all' sums the Order.")
                .WithArgs(p.Word("name"))
                .HandleWith(args =>
                {
                    string q = (string)args[0];
                    var bodies = state.Knights.Keys.Select(id => sapi.World.GetEntityById(id) as EntityKnight).Where(k => k != null).ToList();
                    if (q == "all")
                    {
                        var tally = new Dictionary<string, int>();
                        foreach (var k in bodies)
                            foreach (var idx in new[] { KnightSlots.LeftHand, KnightSlots.Head, KnightSlots.Body, KnightSlots.Legs })
                                if (!k.KnightInv.Inventory[idx].Empty) { string c = StackName(k.KnightInv.Inventory[idx].Itemstack); tally[c] = tally.GetValueOrDefault(c) + 1; }
                        return TextCommandResult.Success(tally.Count == 0 ? "Nobody wears armour or carries a shield." : string.Join("\n", tally.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Value} x {kv.Key}")));
                    }
                    var hits = bodies.Where(k => (state.Knights.TryGetValue(k.EntityId, out var pr) ? pr.Name : k.GetName()).Contains(q, StringComparison.OrdinalIgnoreCase)).Take(6).ToList();
                    if (hits.Count == 0) return TextCommandResult.Error("No loaded member of that name.");
                    return TextCommandResult.Success(string.Join("\n", hits.Select(k => $"{k.GetName()} ({k.EntityId}): {GearOf(k)}")));
                })
            .EndSubCommand()
            .BeginSubCommand("person")
                .WithDescription("A member's standing: rank, renown, house, friends and grudges.")
                .WithArgs(p.Word("name"))
                .HandleWith(args =>
                {
                    string q = (string)args[0];
                    var hits = state.Knights.Values.Where(k => k.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(6).ToList();
                    if (hits.Count == 0) return TextCommandResult.Error("No living member of that name.");
                    string N(long id) => state.Knights.TryGetValue(id, out var o) ? o.FirstName : "?";
                    return TextCommandResult.Success(string.Join("\n", hits.Select(k =>
                        $"{k.Styled}: renown {k.Renown}, {k.BattlesSurvived} battles, {k.Kills} kills" +
                        $"{(state.Houses.ContainsKey(k.Surname) ? ", of House " + k.Surname : "")}{(k.FiefName != null ? ", lives at " + k.FiefName : "")}. " +
                        $"Friends: {string.Join(", ", k.Bonds.Where(b => b.Value >= Social.Friend).Select(b => N(b.Key)))}. " +
                        $"Grudges: {string.Join(", ", k.Bonds.Where(b => b.Value <= Social.Grudge).Select(b => N(b.Key)))}.")));
                })
            .EndSubCommand()
            .BeginSubCommand("town")
                .WithDescription("The town: charter, mayor, liberties, grievance, guilds and their members, merchant houses.")
                .HandleWith(_ =>
                {
                    var t = state.Town;
                    if (t == null) return TextCommandResult.Success($"{state.VillageName} has no charter yet ({state.Village.Count} houses planned).");
                    string Who(long? id) => id is long i && state.Knights.TryGetValue(i, out var p) ? p.Styled : "none";
                    var lines = new List<string> { $"{t.Name}, chartered day {t.ChartedDays:0}. Mayor: {Who(t.MayorId)}. Liberties: {(t.Liberties.Count > 0 ? string.Join(", ", t.Liberties) : "none")}. Grievance {t.Grievance:0}/100. Market every week (day {t.MarketDay}), fair on day {t.FairDayOfYear} of the year.",
                        $"Burghers: {state.Knights.Values.Count(p => p.Estate == Estate.Burgher)}." };
                    foreach (var g in state.Guilds)
                    {
                        var m = state.Knights.Values.Where(p => p.GuildCraft == g.Craft).ToList();
                        lines.Add($"{g.Name}: warden {Who(g.WardenId)}; {m.Count(p => p.GuildRank == GuildRank.Master)} masters, {m.Count(p => p.GuildRank == GuildRank.Journeyman)} journeymen, {m.Count(p => p.GuildRank == GuildRank.Apprentice)} apprentices; hall {(g.Hall == null ? "none" : state.Village.FirstOrDefault(h => h.Name == g.Hall)?.Placements.All(pl => state.Placed.Contains(FactionState.Key(pl.Pos))) == true ? "built" : "building")}");
                    }
                    foreach (var h in state.MerchantHouses) lines.Add($"Merchant house of {h.Surname}, head {Who(h.HeadId)}");
                    return TextCommandResult.Success(string.Join("\n", lines));
                })
            .EndSubCommand()
            .BeginSubCommand("treasury")
                .WithDescription("The counting house: coin in the treasury, what is held for others, accounts, loans, last paydays, prices of what is in store.")
                .HandleWith(_ =>
                {
                    if (Master == null) return TextCommandResult.Success("No Grand Master.");
                    var lines = new List<string> { $"Treasury: the Order's own {Master.Treasury:0.#} pennies; held for others {Master.Owed:0.#}. Coin since day {(state.MoneyStartedDays < 0 ? "never" : state.MoneyStartedDays.ToString("0"))}." };
                    foreach (var (key, a) in state.Ledger.Where(kv => kv.Value.Balance > 0.01 || kv.Value.Loan > 0).OrderByDescending(kv => kv.Value.Balance).Take(25))
                    {
                        string who = key.StartsWith("p:") && state.Knights.TryGetValue(long.Parse(key[2..]), out var p) ? p.Styled : key;
                        lines.Add($" {who}: {a.Balance:0.#}{(a.Loan > 0 ? $", owes {a.Loan:0.#} by day {a.LoanDueDays:0}" : "")}{(a.Arrears > 0 ? $", {a.Arrears} in arrears" : "")}");
                    }
                    lines.AddRange(state.CouncilLog.Where(l => l.Contains("Payday")).TakeLast(3));
                    lines.Add("Prices in store: " + string.Join(", ", lastStock.Where(kv => kv.Value > 0 && kv.Key != EquipmentPolicy.FoodKey).OrderByDescending(kv => kv.Value).Take(12)
                        .Select(kv => $"{kv.Key.Split(':').Last()} {Master.Price(kv.Key, lastStock):0.##}")));
                    return TextCommandResult.Success(string.Join("\n", lines));
                })
            .EndSubCommand()
            .BeginSubCommand("kingdoms")
                .WithDescription("The rebel kingdoms run as realms of their own: ruler, seat, people, works, focus.")
                .HandleWith(_ => TextCommandResult.Success(kingdoms.Count == 0 ? "No realm has broken away." : string.Join("\n", kingdoms.Select(k =>
                {
                    var ks = k.State;
                    string ruler = ks.GrandMasterId is long id && ks.Knights.TryGetValue(id, out var r) ? r.Styled : "no ruler";
                    return $"{ks.Name} (broke from {ks.ParentFaction}): {ruler}; seat {ks.Home?.ToString() ?? "none"}; {ks.Knights.Count} people " +
                        $"({string.Join(", ", ks.Knights.Values.GroupBy(p => p.Estate).Select(g => $"{g.Count()} {g.Key}"))}); " +
                        $"{(ks.CompletedStage >= 0 && ks.CompletedStage < ks.Layout.Count ? ks.Layout[ks.CompletedStage].Name : "no works")}; fiefs {ks.Fiefs.Count}; " +
                        $"chest {(k.HomeChest != null ? "yes" : "no")}; focus: {k.LastFocus}" +
                        (ks.Rule is Polity pol ? $"\n  {GrandMaster.Describe(pol.Form)}, succession by {GrandMaster.Describe(pol.Law)}; the ruler is {pol.Style}; legitimacy {pol.Legitimacy:0}" +
                            (pol.RegentId != null ? "; a regency" : "") + (pol.WelcomesStrangers ? "; strangers welcome" : "") +
                            string.Concat(pol.History.TakeLast(4).Select(h => "\n  " + h)) : "");
                }))))
            .EndSubCommand()
            .BeginSubCommand("fiefs")
                .WithDescription("The fiefs: lord, place, works, household.")
                .HandleWith(_ =>
                {
                    if (state.Fiefs.Count == 0) return TextCommandResult.Success("No fiefs granted yet.");
                    return TextCommandResult.Success(string.Join("\n", state.Fiefs.Select(f =>
                        $"{f.Name} at {f.Center.X},{f.Center.Y},{f.Center.Z}: " +
                        $"{(f.LordId is long id && state.Knights.TryGetValue(id, out var lp) ? lp.Styled : f.MinorHeirId != null ? "held for a minor" : "no lord")}; " +
                        $"{(f.CompletedStage >= 0 ? f.Layout[f.CompletedStage].Name + " done" : "nothing built yet")}; " +
                        $"{state.Knights.Values.Count(p => p.FiefName == f.Name)} souls.")));
                })
            .EndSubCommand()
            .BeginSubCommand("family")
                .WithDescription("Lineage of a member, living or dead, by part of the name (e.g. /holyorder family Varne).")
                .WithArgs(p.Word("name"))
                .HandleWith(args =>
                {
                    string q = (string)args[0];
                    var hits = state.People.Values.Where(r => r.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(12).ToList();
                    if (hits.Count == 0) return TextCommandResult.Error("Nobody of that name in the rolls.");
                    return TextCommandResult.Success(string.Join("\n", hits.Select(r => Family.Describe(r.Id, state.People))));
                })
            .EndSubCommand()
            .BeginSubCommand("doctrine")
                .WithDescription("Learned tactical preferences.")
                .HandleWith(_ => TextCommandResult.Success(DoctrineText()))
            .EndSubCommand()
            .BeginSubCommand("testgive")
                .WithDescription("TEST ONLY (breaks the no-free-items rule): give items to knights. /holyorder testgive <code> [qty] [knightId: 0 first, -1 all] [slot: pack|hand|left|head|body|legs]")
                .WithArgs(p.Word("code"), p.OptionalInt("qty", 1), p.OptionalLong("knight", 0), p.OptionalWord("slot"))
                .HandleWith(args =>
                {
                    var code = new AssetLocation((string)args[0]);
                    CollectibleObject c = (CollectibleObject)api.World.GetItem(code) ?? api.World.GetBlock(code);
                    if (c == null) return TextCommandResult.Error("No such item or block: " + code);
                    long id = (long)args[2];
                    string slotName = (args[3] as string) ?? "pack";
                    var targets = LoadedKnights().Where(x => id <= 0 || x.EntityId == id).ToList();
                    if (id == 0) targets = targets.Take(1).ToList();
                    if (targets.Count == 0) return TextCommandResult.Error("No loaded knight" + (id > 0 ? " with id " + id : ""));
                    int slotIdx = slotName switch { "hand" => KnightSlots.RightHand, "left" => KnightSlots.LeftHand, "head" => KnightSlots.Head, "body" => KnightSlots.Body, "legs" => KnightSlots.Legs, _ => -1 };
                    foreach (var k in targets)
                    {
                        var st = new ItemStack(c, (int)args[1]);
                        if (slotIdx >= 0) { k.KnightInv.Inventory[slotIdx].Itemstack = st; k.KnightInv.Inventory[slotIdx].MarkDirty(); }
                        else Items.Give(Items.Slots(k.KnightInv.Inventory, KnightSlots.FirstCarry), st, api.World);
                        api.Logger.Notification("[HolyOrder] TEST: gave {0}x {1} to knight {2} ({3})", args[1], code, k.EntityId, slotName);
                    }
                    return TextCommandResult.Success($"Gave {args[1]}x {code} to {targets.Count} knight(s) ({slotName})");
                })
            .EndSubCommand()
            .BeginSubCommand("testkill")
                .WithDescription("TEST ONLY: kill an entity by id (e.g. the commander). /holyorder testkill <entityId>")
                .WithArgs(p.Long("id"))
                .HandleWith(args =>
                {
                    if (!api.World.LoadedEntities.TryGetValue((long)args[0], out var e)) return TextCommandResult.Error("Not loaded");
                    e.Die(EnumDespawnReason.Death, new DamageSource { Source = EnumDamageSource.Unknown, Type = EnumDamageType.PiercingAttack });
                    api.Logger.Notification("[HolyOrder] TEST: killed {0} {1}", e.Code, e.EntityId);
                    return TextCommandResult.Success($"Killed {e.Code} {e.EntityId}");
                })
            .EndSubCommand()
            .BeginSubCommand("testspawn")
                .WithDescription("TEST ONLY: spawn an entity a few blocks from the first knight. /holyorder testspawn <entitycode> [distance]")
                .WithArgs(p.Word("code"), p.OptionalInt("distance", 12), p.OptionalInt("lift", 0))
                .HandleWith(args =>
                {
                    var type = api.World.GetEntityType(new AssetLocation((string)args[0]));
                    if (type == null) return TextCommandResult.Error("No such entity type: " + args[0]);
                    var k = LoadedKnights().FirstOrDefault();
                    if (k == null) return TextCommandResult.Error("No loaded knight");
                    int d = (int)args[1];
                    var e = api.World.ClassRegistry.CreateEntity(type);
                    double x = k.Pos.X + d, z = k.Pos.Z;
                    e.Pos.SetPos(new Vec3d(x, Sense.GroundY((int)x, (int)z) + (int)args[2], z));
                    e.Pos.SetFrom(e.Pos);
                    api.World.SpawnEntity(e);
                    api.Logger.Notification("[HolyOrder] TEST: spawned {0} id {1} {2} blocks from knight {3}", type.Code, e.EntityId, d, k.EntityId);
                    return TextCommandResult.Success($"Spawned {type.Code} ({e.EntityId}) {d} blocks east of knight {k.EntityId}");
                })
            .EndSubCommand()
            .BeginSubCommand("testmurmur")
                .WithDescription("TEST ONLY: /murmur needs a player. Console stand-ins: testmurmur seed <dx> <dz> (a heart that far from home), testmurmur stats")
                .WithArgs(p.Word("what"), p.OptionalInt("dx", 20), p.OptionalInt("dz", 0))
                .HandleWith(args =>
                {
                    var ms = api.ModLoader.Mods.Select(m => m.Systems).SelectMany(x => x).FirstOrDefault(x => x.GetType().FullName == "Murmur.MurmurSystem");
                    if (ms == null) return TextCommandResult.Error("Murmur is not installed.");
                    var t = ms.GetType();
                    if ((string)args[0] == "seed")
                    {
                        if (state.Home is not BlockPos3 h) return TextCommandResult.Error("No home.");
                        var g = new BlockPos(h.X + (int)args[1], 0, h.Z + (int)args[2]);
                        g.Y = api.World.BlockAccessor.GetTerrainMapheightAt(g);
                        // Murmur changes this signature between versions (0.3.0 broke the fixed 3-argument call): fill
                        // each parameter by type, so any version works. BlockPos -> the spot, bool -> true (force), the rest default.
                        var m = t.GetMethods().Where(x => x.Name == "TryCreateHeart").OrderByDescending(x => x.GetParameters().Length).FirstOrDefault();
                        if (m == null) return TextCommandResult.Error("This Murmur has no TryCreateHeart.");
                        var ps = m.GetParameters();
                        var a = ps.Select(pp =>
                        {
                            var pt = pp.ParameterType.IsByRef ? pp.ParameterType.GetElementType() : pp.ParameterType;
                            if (pt == typeof(BlockPos)) return (object)g;
                            if (pt == typeof(Vec3d)) return new Vec3d(g.X + 0.5, g.Y, g.Z + 0.5);
                            if (pt == typeof(bool) && !pp.IsOut) return true;
                            if (pp.HasDefaultValue) return pp.DefaultValue;
                            return pt.IsValueType ? Activator.CreateInstance(pt) : null;
                        }).ToArray();
                        var res = m.Invoke(ms, a);
                        bool ok = res is bool rb ? rb : res != null;
                        string why = string.Join(" ", a.Where((v, i) => ps[i].IsOut && v != null));
                        return ok ? TextCommandResult.Success($"Heart planted at {g}") : TextCommandResult.Error("Could not plant: " + why);
                    }
                    var hearts = (System.Collections.ICollection)t.GetProperty("Hearts").GetValue(ms);
                    var knights = LoadedKnights().Select(k => $"{k.EntityId}:{(float?)t.GetMethod("InfectionOf").Invoke(null, new object[] { k }):0.00}");
                    return TextCommandResult.Success($"Hearts {hearts.Count}, infected tracked {t.GetProperty("InfectedCount").GetValue(ms)}, burn queue {t.GetProperty("BurnQueueSize").GetValue(ms)}; knight infection {string.Join(" ", knights)}");
                })
            .EndSubCommand()
            .BeginSubCommand("testscan")
                .WithDescription("TEST ONLY: count blocks matching a code pattern within a radius of home (or the first knight). /holyorder testscan <pattern> [radius]")
                .WithArgs(p.Word("pattern"), p.OptionalInt("radius", 48))
                .HandleWith(args =>
                {
                    string pat = (string)args[0]; int r = (int)args[1];
                    var at = state.Home is BlockPos3 h ? new Vec3d(h.X, h.Y, h.Z) : LoadedKnights().FirstOrDefault()?.Pos.XYZ;
                    if (at == null) return TextCommandResult.Error("No home and no knight.");
                    var ba = api.World.BlockAccessor; var counts = new Dictionary<string, int>(); var pos = new BlockPos(0);
                    for (int dx = -r; dx <= r; dx++) for (int dz = -r; dz <= r; dz++)
                    {
                        int top = ba.GetTerrainMapheightAt(pos.Set((int)at.X + dx, 0, (int)at.Z + dz));
                        for (int y = top - 8; y <= top + 12; y++)
                        {
                            var b = ba.GetBlock(pos.Set((int)at.X + dx, y, (int)at.Z + dz));
                            if (b.Id != 0 && Vintagestory.API.Util.WildcardUtil.Match(new AssetLocation(pat), b.Code)) { var k = b.Code.ToShortString(); counts[k] = counts.GetValueOrDefault(k) + 1; }
                        }
                    }
                    return TextCommandResult.Success($"{pat} within {r}: " + (counts.Count == 0 ? "none" : string.Join(", ", counts.OrderByDescending(c => c.Value).Take(12).Select(c => $"{c.Key} x{c.Value}"))));
                })
            .EndSubCommand()
            .BeginSubCommand("testwatch")
                .WithDescription("TEST ONLY: position and physics state of any loaded entity. /holyorder testwatch <entityId>")
                .WithArgs(p.Long("id"))
                .HandleWith(args =>
                {
                    if (!api.World.LoadedEntities.TryGetValue((long)args[0], out var e)) return TextCommandResult.Error("Not loaded");
                    return TextCommandResult.Success($"{e.Code} {e.EntityId}: pos {e.Pos.XYZ}, state {e.State}, onGround {e.OnGround}, motion {e.Pos.Motion}");
                })
            .EndSubCommand()
            .BeginSubCommand("debug")
                .WithDescription("Toggle chat debug output.")
                .HandleWith(_ => { Config.DebugChat = !Config.DebugChat; return TextCommandResult.Success("Debug " + Config.DebugChat); })
            .EndSubCommand()
            .BeginSubCommand("items")
                .WithDescription("List item/entity codes matching a pattern, with weapon-relevant attributes. For filling the Firearms config.")
                .WithArgs(p.Word("pattern"))
                .HandleWith(args => TextCommandResult.Success(DumpCodes((string)args[0])))
            .EndSubCommand()
            .BeginSubCommand("forget")
                .WithDescription("Wipe what the Order has learned (keeps knights and castle).")
                .HandleWith(_ => { state.Doctrine = new(); return TextCommandResult.Success("Doctrine reset."); })
            .EndSubCommand()
            .BeginSubCommand("reset")
                .WithDescription("Kill all knights and wipe the faction state. Cannot be undone.")
                .HandleWith(_ =>
                {
                    ClearOrder();
                    return TextCommandResult.Success("The Order is no more.");
                })
            .EndSubCommand();
    }

    /// <summary>Writes matching collectibles and entity types to the server log and returns a short summary.</summary>
    private string DumpCodes(string pattern)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in sapi.World.Collectibles)
        {
            if (c?.Code == null || !HolyOrder.Core.Knowledge.Glob.Match(pattern, c.Code.ToString())) continue;
            sb.Append(c.Code).Append("  class=").Append(c.Class).Append(" tool=").Append(c.Tool)
              .Append(" attackPower=").Append(c.AttackPower).Append(" range=").Append(c.AttackRange);
            var attrs = c.Attributes?.Token?.ToString(Newtonsoft.Json.Formatting.None);
            if (attrs != null) sb.Append(" attrs=").Append(attrs.Length > 400 ? attrs[..400] + "..." : attrs);
            sb.AppendLine();
        }
        foreach (var e in sapi.World.EntityTypes)
            if (HolyOrder.Core.Knowledge.Glob.Match(pattern, e.Code.ToString())) sb.Append("entity ").Append(e.Code).Append(" class=").AppendLine(e.Class);
        string text = sb.ToString();
        sapi.Logger.Notification("[HolyOrder] /holyorder items {0}:\n{1}", pattern, text);
        var lines = text.Split('\n');
        return lines.Length > 40 ? string.Join("\n", lines.Take(40)) + $"\n... {lines.Length - 40} more in server-main.log" : text;
    }

    private string Status()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"{state.Name}: {state.Knights.Count} brothers, {state.TotalFallen} fallen. Focus: {lastFocus}");
        sb.AppendLine($"Home: {(state.Home?.ToString() ?? "none")}, castle: {(state.CompletedStage >= 0 ? CastlePlanner.StageNames[state.CompletedStage] : "none")}, chest: {(HomeChest != null ? "yes" : "no")}, village: {state.VillageName} ({state.Village.Count} cottages), counter-castles: {state.Outposts.Count}");
        sb.AppendLine($"Estates: {string.Join(", ", state.Knights.Values.GroupBy(k => k.Estate).Select(g => $"{g.Count()} {g.Key}"))}. Fields: {fieldStatus.untilled} untilled, {fieldStatus.empty} to sow, {fieldStatus.ripe} ripe.");
        sb.AppendLine($"Food: {(lastStock.TryGetValue(EquipmentPolicy.FoodKey, out var f) ? f : 0)} satiety. Recipes known: {Recipes?.Count}");
        foreach (var k in LoadedKnights())
        {
            var o = k.GetBehavior<EntityBehaviorKnightBrain>()?.Order;
            string name = state.Knights.TryGetValue(k.EntityId, out var p) ? p.Styled + (p.Office != Office.None ? $" [{p.Office}]" : "") : k.EntityId.ToString();
            var br = k.GetBehavior<EntityBehaviorKnightBrain>();
            string st = br == null ? "" : br.Finished ? (br.Failure != null ? $" [failed: {br.Failure}]" : " [done]") : "";
            var held = k.RightHandItemSlot?.Itemstack?.Collectible.Code.ToString() ?? "empty hand";
            int carried = Items.Slots(k.KnightInv.Inventory).Count(s => !s.Empty);
            sb.AppendLine($" - {name}: {o?.ToString() ?? "idle"}{st} at {(int)k.Pos.X},{(int)k.Pos.Y},{(int)k.Pos.Z}, holding {held}, {carried} stacks, hp {k.GetBehavior<EntityBehaviorHealth>()?.Health:0.0}");
            if (Config.DebugChat)
            {
                var ba = sapi.World.BlockAccessor; var bp = k.Pos.AsBlockPos;
                sb.AppendLine($"     debug: state {k.State}, alwaysActive {k.AlwaysActive}, onGround {k.OnGround}, motion {k.Pos.Motion}, feet {ba.GetBlock(bp).Code}, below {ba.GetBlock(bp.DownCopy()).Code}, head {ba.GetBlock(bp.UpCopy()).Code}, pathActive {k.GetBehavior<EntityBehaviorTaskAI>()?.PathTraverser?.Active}, physicsTicks {k.GetBehavior<EntityBehaviorKnightPhysics>()?.PhysicsTicks.ToString() ?? "n/a"}");
            }
        }
        foreach (var g in Master.Parties)
            sb.AppendLine($" Gang of {(state.Knights.TryGetValue(g.LeaderId, out var gl) ? gl.Styled : g.LeaderId.ToString())}: {g.Focus}, {g.Size} people");
        foreach (var i in state.Intel.Values) sb.AppendLine($" Intel: {i.Group} seen {i.Sightings}x, max {i.MaxSeenTogether} together, raids on us {i.RaidsOnUs}");
        return sb.ToString();
    }

    private string DoctrineText()
    {
        var d = state.Doctrine;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Battles {d.BattlesWon}/{d.BattlesFought} won. Engage at odds >= {d.EngageRatio:0.00}. Rotate out at {d.RetreatHealth:P0} health. Fortify urgency {d.FortifyUrgency:0.0}.");
        foreach (var t in d.ThreatFactor) sb.AppendLine($" Threat {t.Key}: x{t.Value:0.00}");
        foreach (var ctx in d.PlanArms)
            sb.AppendLine($" {ctx.Key}: " + string.Join(", ", ctx.Value.OrderByDescending(a => a.Value.Mean).Select(a => $"{a.Key} {a.Value.Mean:0.00} ({a.Value.Uses})")));
        return sb.ToString();
    }
}

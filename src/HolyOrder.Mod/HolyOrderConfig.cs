using System.Linq;
using System.Collections.Generic;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;

namespace HolyOrder.Mod;

/// <summary>
/// ModConfig/holyorder.json. Every number that touches fairness lives here so both players can audit it.
/// Values marked GUESS need checking against the final mod list / in-game testing.
/// </summary>
/// <summary>Food each founder carries in his pack at the founding (the one gift; nothing after).</summary>
public class ArmsConfig
{
    /// <summary>lord (knights and nobles), man (men-at-arms, sergeants, squires), ranger, or serf (one trade per entry).</summary>
    public string Role = "";
    /// <summary>Serf trades: the work this trade is practised in (a Mind work kind: gather:wood, dig, farm, hunt, craft, gather:stones...).</summary>
    public string Trade = "";
    public string Practice = "";
    public List<ArmsItem> Items = new();
}

public class ArmsItem
{
    public List<string> Patterns = new();
    public int Count = 1;
    /// <summary>Itemstack attributes (1.22 round shields take metal/wood/deco from these, not from the code).</summary>
    public Dictionary<string, string> Attributes;
}

public class RationConfig
{
    public string Code = "";
    public int PerAdult;
    public int PerChild;
}

/// <summary>Beasts the founders bring: the first entity type matching any pattern (adults only), this many.</summary>
public class AnimalConfig
{
    public List<string> Patterns = new();
    public int Count;
}

public class StationConfig
{
    public string? Item;
    public int Quantity = 1;
    public string? Block;
}

public class HolyOrderConfig
{
    // ---------------- founding & growth
    /// <summary>
    /// How many fighting men /holyorder found spawns (Bill: 20). The first <see cref="FoundingLords"/> are knights (the
    /// first of them Grand Master); the rest are men-at-arms sworn into their lances. They arrive empty-handed and
    /// build a barracks for themselves first.
    /// </summary>
    public int FoundingKnights = 20;
    /// <summary>Lords (nobles, the first of them Grand Master) among the founding men. Each leads a work gang at the start (gangs of about 10).</summary>
    public int FoundingLords = 6;
    /// <summary>Serfs who come with the founders (Bill: 50). Empty-handed too; they build their own cottages, two to a house.</summary>
    public int FoundingSerfs = 50;
    /// <summary>
    /// The founders come with their families (Bill): every lord married, most with children; some men-at-arms marry
    /// wives who come along; some serfs come as couples. Wives and children are extra people (more load on the server).
    /// </summary>
    public bool FoundingFamilies = true;
    /// <summary>Rangers who come with the founders (Bill: 5), on top of the men and serfs. From day one they range out for flint, stone, clay, ore and ruins and bring word home.</summary>
    public int FoundingRangers = 15; // Bill 12-08: fifteen at the start
    /// <summary>
    /// Rations in each founder's pack, once, at the founding (Bill: "enough to get them started"). Roughly 4-5 days of
    /// food a head with the defaults. A code that doesn't exist on the server is skipped with a warning.
    /// </summary>
    public List<RationConfig> FoundingRations = new()
    {
        new() { Code = "game:bread-spelt-perfect", PerAdult = 6, PerChild = 3 },
        new() { Code = "game:redmeat-cured", PerAdult = 4, PerChild = 2 },
    };
    /// <summary>
    /// Bill (12-08): the founders may come armed and tooled. ON: at the founding, once, lords and knights get a sword (or
    /// the best spear the server has), men-at-arms, sergeants and squires a spear, Rangers a bow with arrows and a knife,
    /// and every adult serf the tool of a trade dealt to them (axe, shovel, hoe, knife, hammer, pick, scythe, saw). This
    /// is the one exception to "nothing they don't make", so it's a switch: false = they arm themselves by knapping and
    /// crafting like everyone else. The founding chronicle says which way it ran. Patterns are tried in order; the
    /// first item code that exists on the server is given (codes are guesses for 1.22.7; check with /holyorder items).
    /// </summary>
    public bool FoundingWeapons = true;
    // Founding kit armour (Bill 12-09). 1.22.7 codes read from the real assets (tester): game:armor-{head|body|legs}-{construction}-{material}.
    // There is no "plate" in vanilla; iron scale (then iron brigandine, then any scale or brigandine) is the nearest.
    private static List<ArmsItem> Set(params string[] kinds) => new[] { "head", "body", "legs" }
        .Select(part => new ArmsItem { Patterns = kinds.Select(k => $"game:armor-{part}-{k}").ToList() }).ToList();
    /// <summary>Bill (12-09): shields in the kit, on the left arm. 1.22.7 (tester, shield.json/roundshield.json): all block 0.2 passive,
    /// 0.9 active; variants are itemstack attributes. Nobles an iron metal shield (absorbs 5), men-at-arms an iron-rimmed
    /// wood shield (4); a crude shield if the round ones are missing.</summary>
    public static ArmsItem NobleShield() => new() { Patterns = new() { "game:shield-metal", "game:shield-woodmetal", "game:shield-crude" },
        Attributes = new() { ["metal"] = "iron", ["wood"] = "generic", ["deco"] = "none" } };
    public static ArmsItem ManShield() => new() { Patterns = new() { "game:shield-woodmetal", "game:shield-crude" },
        Attributes = new() { ["metal"] = "iron", ["wood"] = "generic", ["deco"] = "none" } };
    /// <summary>Lords: the best the game has short of steel.</summary>
    public static List<ArmsItem> PlateArmour() => Set("scale-iron", "brigandine-iron", "scale-*", "brigandine-*", "sewn-linen");
    /// <summary>Men-at-arms: the gambeson (sewn linen).</summary>
    public static List<ArmsItem> PaddedArmour() => Set("sewn-linen", "sewn-leather");
    /// <summary>Rangers: sewn leather, quiet and light.</summary>
    public static List<ArmsItem> LeatherArmour() => Set("sewn-leather", "jerkin-leather");
    public List<ArmsConfig> FoundingArms = new()
    {
        new() { Role = "lord", Items = new List<ArmsItem> { new() { Patterns = new() { "game:blade-longsword-iron", "game:blade-falx-iron", "game:blade-longsword-*", "game:blade-falx-copper", "game:blade-falx-*", "game:spear-generic-copper", "game:spear-generic-flint" }, Count = 1 } }.Concat(PlateArmour()).Append(NobleShield()).ToList() },
        new() { Role = "man", Items = new List<ArmsItem> { new() { Patterns = new() { "game:spear-generic-copper", "game:spear-generic-iron", "game:spear-generic-flint", "game:spear-generic-*" }, Count = 1 } }.Concat(PaddedArmour()).Append(ManShield()).ToList() },
        new() { Role = "ranger", Items = new List<ArmsItem>
        {
            new() { Patterns = new() { "game:bow-recurve", "game:bow-long", "game:bow-simple", "game:bow-*" }, Count = 1 },
            new() { Patterns = new() { "game:arrow-copper", "game:arrow-flint", "game:arrow-*" }, Count = 24 },
            new() { Patterns = new() { "game:knife-generic-flint", "game:knife-generic-*" }, Count = 1 },
        }.Concat(LeatherArmour()).ToList() },
        // Serfs (Bill 12-08): each adult serf (and each wife who is no fighter) is given a trade, dealt out in turn, and
        // its tool. The trade also starts them practised in that work, so they take it up first.
        new() { Role = "serf", Trade = "woodcutter", Practice = "gather:wood", Items = new() { new() { Patterns = new() { "game:axe-felling-copper", "game:axe-felling-flint", "game:axe-felling-*" } } } },
        new() { Role = "serf", Trade = "digger", Practice = "dig", Items = new() { new() { Patterns = new() { "game:shovel-copper", "game:shovel-flint", "game:shovel-*" } } } },
        new() { Role = "serf", Trade = "husbandman", Practice = "farm", Items = new() { new() { Patterns = new() { "game:hoe-copper", "game:hoe-flint", "game:hoe-*" } } } },
        new() { Role = "serf", Trade = "hunter", Practice = "hunt", Items = new() { new() { Patterns = new() { "game:knife-generic-copper", "game:knife-generic-flint", "game:knife-generic-*" } } } },
        new() { Role = "serf", Trade = "smith", Practice = "craft", Items = new() { new() { Patterns = new() { "game:hammer-copper", "game:hammer-*" } } } },
        new() { Role = "serf", Trade = "quarryman", Practice = "gather:stones", Items = new() { new() { Patterns = new() { "game:pickaxe-copper", "game:pickaxe-*" } } } },
        new() { Role = "serf", Trade = "reaper", Practice = "gather:food", Items = new() { new() { Patterns = new() { "game:scythe-copper", "game:scythe-*" } } } },
        new() { Role = "serf", Trade = "carpenter", Practice = "build", Items = new() { new() { Patterns = new() { "game:saw-copper", "game:saw-*" } } } },
    };
    /// <summary>
    /// Animals that come with the founders, once. Vanilla 1.22 codes for goats, sheep, pigs and chickens; horses only
    /// if the server has a horse (vanilla or a mod) matching one of the patterns, else skipped with a warning.
    /// </summary>
    public List<AnimalConfig> FoundingAnimals = new()
    {
        // 1.22.7 codes are {animal}-{type}-{age}-{gender} (goat-nubian-adult-female); tamed elk is tameddeer-elk-{gender}-adult.
        new() { Patterns = new() { "feverstonehorses:horse-tamed-*", "game:tameddeer-elk-*", "game:tameddeer-*" }, Count = 4 },
        new() { Patterns = new() { "game:goat-nubian-adult-female", "game:goat-*-adult-female" }, Count = 3 },
        new() { Patterns = new() { "game:goat-nubian-adult-male", "game:goat-*-adult-male" }, Count = 1 },
        new() { Patterns = new() { "game:sheep-bighorn-adult-female", "game:sheep-*-adult-female" }, Count = 3 },
        new() { Patterns = new() { "game:sheep-bighorn-adult-male", "game:sheep-*-adult-male" }, Count = 1 },
        new() { Patterns = new() { "game:pig-eurasian-adult-female", "game:pig-*-adult-female" }, Count = 2 },
        new() { Patterns = new() { "game:pig-eurasian-adult-male", "game:pig-*-adult-male" }, Count = 1 },
        new() { Patterns = new() { "game:chicken-hen" }, Count = 5 },
        new() { Patterns = new() { "game:chicken-rooster" }, Count = 1 },
    };
    /// <summary>
    /// Generation the founders' beasts are born at. They are the Order's own long-kept stock, not wild animals: at
    /// generation 2+ the game's rope takes them (ropetieable minGeneration 2). 0 makes them as wild as any in the woods.
    /// </summary>
    public int FoundingAnimalGeneration = 3;
    public double FoundingMenAtArmsMarried = 0.4;
    /// <summary>Share of the founding serfs who are married couples (paired among the 50).</summary>
    public double FoundingSerfsMarried = 0.5;
    public int FoundingMaxChildrenLord = 4;
    public int FoundingMaxChildrenCommon = 3;
    /// <summary>Recruiting a brother costs this much satiety worth of food taken from the Order's chests. GUESS.</summary>
    public float RecruitFoodCost = 3000;
    public double RecruitIntervalDays = 2;
    /// <summary>
    /// Newcomers who take the vows (recruits from outside): base + perStage * completed stages, never above the hard cap.
    /// Children born in the Order don't count and have no cap: births are limited by food, cottages and a chaplain.
    /// </summary>
    public int PopulationBase = 4;
    public int PopulationPerStage = 2;
    /// <summary>-1 = no limit.</summary>
    public int PopulationHardCap = -1;

    // ---------------- families (in-game days; a vanilla month is 9 days, a year 108)
    /// <summary>Conception to birth. GUESS: a month, so growth is visible; a real nine months would be ~80 days.</summary>
    public double GestationDays = 9;
    /// <summary>Birth to coming of age. GUESS.</summary>
    public double ChildhoodDays = 27;
    public double ConceptionChancePerDay = 0.2;
    public double BirthSpacingDays = 6;
    /// <summary>Food (satiety) taken from the chest when a child is born: the mother's extra keep. 0 = none. GUESS.</summary>
    public float BirthFoodCost = 1500;

    // ---------------- fiefs
    /// <summary>
    /// Most fiefs the Grand Master will grant. Each fief is a lord's household working and pathing far from the
    /// motherhouse. -1 = no limit (default since 0.8.0: the load governor holds new grants back while the server is loaded). 0 = no fiefs.
    /// </summary>
    public int MaxFiefs = -1;
    /// <summary>The Order must number this many before it grants land.</summary>
    public int FiefMinPopulation = 12;
    public int FiefRetinueMenAtArms = 2;
    public int FiefRetinueSerfs = 2;
    /// <summary>Blocks from the motherhouse where fiefs are planted.</summary>
    public int FiefDistance = 90;

    // ---------------- territory and tithe
    /// <summary>Lands claimed around the motherhouse: base + perStage * finished castle stages, up to max. Blocks.</summary>
    public int TerritoryHomeBase = 48, TerritoryHomePerStage = 12, TerritoryHomeMax = 128;
    public int TerritoryFiefBase = 32, TerritoryFiefPerStage = 12;
    /// <summary>Tithe worth this much buys TithePeriodDays of protection (pro rata). GUESS: agree it with your players.</summary>
    public double TitheValue = 20;
    public double TithePeriodDays = 9;
    /// <summary>Days a non-payer may stay in the lands after first being told before knights call him unwelcome.</summary>
    public double TitheGraceDays = 2;
    /// <summary>How the tithe is reckoned: food by satiety (this much satiety = 1), listed goods by value each, anything else at the default.</summary>
    public float TitheSatietyPerValue = 100;
    public double TitheDefaultItemValue = 0.25;
    public Dictionary<string, double> TitheItemValues = new()
    {
        ["game:ingot-*"] = 5, ["game:metalbit-*"] = 0.5, ["game:gear-rusty"] = 10, ["game:gear-temporal"] = 25,
        ["game:nugget-*"] = 0.5, ["game:gem-*"] = 8, ["game:leather-*"] = 2, ["game:log-*"] = 0.5, ["game:plank-*"] = 0.1,
        ["game:stone-*"] = 0.05, ["game:arrow-*"] = 0.3, ["game:bread-*"] = 1, ["game:flaxtwine"] = 0.5
    };
    /// <summary>How far knights ride to the aid of a paying subject who is attacked inside the Order's lands.</summary>
    public int SubjectAidDistance = 96;

    // ---------------- faith and feasts
    /// <summary>Food (satiety) per guest at a feast, taken from the chest and eaten. GUESS.</summary>
    public float FeastSatietyPerHead = 400;

    // ---------------- roads and logistics
    public int WaystationEvery = 40;
    /// <summary>-1 = no limit.</summary>
    public int MaxWaystationsPerRoad = -1;
    /// <summary>Days a man holds a waystation before he is relieved.</summary>
    public double WaystationPostDays = 3;
    /// <summary>Days of food porters keep in each fief's chest.</summary>
    public double FiefFoodDays = 3;

    // ---------------- trade
    /// <summary>Knights sell surplus to traders near home and buy arms and armour they lack, at the traders' own prices, in rusty gears.</summary>
    public bool TradeWithTraders = true;
    /// <summary>The Order keeps at least this many of anything before selling it.</summary>
    public int TradeKeepAtLeast = 48;

    // ---------------- news
    /// <summary>News travels by word of mouth, riders and birds; the Grand Master and lords act only on what has reached them. Off: all-knowing.</summary>
    public bool NewsTravels = true;
    /// <summary>Dovecotes at seats with a motte; birds are trapped wild, bred, fed from the stores and carried between seats by riders.</summary>
    public bool MessengerBirds = true;
    public double RumourGarbleChance = 0.2;
    public double BirdLossChance = 0.1;

    // ---------------- livery (Regalia of the Ashen Sun, modid ashenregalia; does nothing if that mod isn't installed)
    /// <summary>Members wear their rank's livery once they carry the crafted item; the Order crafts it from cloth and twine.</summary>
    public bool Livery = true;
    public Dictionary<string, List<LiveryPiece>> LiveryByRank = new()
    {
        ["Knight"] = new() { new("ashenregalia:surcoat-knight", "upperbodyover", "upperbodyover-{sex}-ashen-surcoat-knight"), new("ashenregalia:mantle-knight", "neck", "neck-ashen-mantle-knight") },
        ["Noble"] = new() { new("ashenregalia:surcoat-noble", "upperbodyover", "upperbodyover-{sex}-ashen-surcoat-noble"), new("ashenregalia:mantle-noble", "neck", "neck-ashen-mantle-noble") },
        ["GrandMaster"] = new() { new("ashenregalia:surcoat-noble", "upperbodyover", "upperbodyover-{sex}-ashen-surcoat-noble"), new("ashenregalia:mantle-grandmaster", "neck", "neck-ashen-mantle-grandmaster") },
        ["Sergeant"] = new() { new("ashenregalia:surcoat-sergeant", "upperbodyover", "upperbodyover-{sex}-ashen-surcoat-sergeant"), new("ashenregalia:mantle-sergeant", "neck", "neck-ashen-mantle-sergeant") },
        ["ManAtArms"] = new() { new("ashenregalia:surcoat-manatarms", "upperbodyover", "upperbodyover-{sex}-ashen-surcoat-manatarms") },
        ["Squire"] = new() { new("ashenregalia:surcoat-squire", "upperbodyover", "upperbodyover-{sex}-ashen-surcoat-squire") },
        ["Ranger"] = new() { new("ashenregalia:rangerjerkin", "upperbodyover", "upperbodyover-{sex}-ashen-ranger-jerkin"), new("ashenregalia:rangercloak", "neck", "neck-ashen-ranger-cloak"),
            new("ashenregalia:quiver-ranger", "waist", "waist-ashen-quiver-ranger") },
        ["Chaplain"] = new() { new("ashenregalia:robe-chaplain", "upperbodyover", "upperbodyover-{sex}-ashen-robe-chaplain"), new("ashenregalia:coif-white", "head", "head-ashen-coif-white") },
    };
    private HashSet<string> liveryItems;
    public HashSet<string> LiveryItems() => liveryItems ??= LiveryByRank.Values.SelectMany(v => v).Select(v => v.Item).ToHashSet();
    /// <summary>A rank's livery, or a house tabard (rebel realms dress in their king's colours).</summary>
    public bool IsLiveryItem(string code) => LiveryItems().Contains(code) || code.StartsWith(HouseTabardPrefix);
    public const string HouseTabardPrefix = "ashenregalia:housetabard-";

    // ---------------- conversations (local chat, rule-based)
    /// <summary>Members answer players who speak near them and ask them simple yes/no questions.</summary>
    public bool Conversations = true;
    /// <summary>Blocks: how close a player must stand to talk to a member.</summary>
    public double TalkRange = 8;
    /// <summary>Blocks: players this close hear the member's answer.</summary>
    public double TalkHearRange = 16;
    /// <summary>Real seconds between questions a member puts to the same player.</summary>
    public double AskPlayersEverySeconds = 600;

    // ---------------- strife: rebels, brigands, risings, Rangers
    public bool Strife = true;
    /// <summary>No baron rebels until the Order holds at least this many fiefs.</summary>
    public int MinFiefsForRebellion = 2;
    /// <summary>Daily chance for a wholly discontented baron; a content one is near zero (it scales with discontent squared).</summary>
    public double RebellionChancePerDay = 0.04;
    public double DesertionChancePerDay = 0.03;
    public double StrikeAfterHungryDays = 1.5;
    public double SerfsFleeChancePerDay = 0.35;
    public double SerfsRiseAfterHungryDays = 4;
    /// <summary>-1 = no limit.</summary>
    public int MaxOutlawBands = -1;
    /// <summary>A rebel baron's band becomes a realm of its own with its own Grand Master, stores and works (false: the Order runs it as a band, as before 0.3.1).</summary>
    public bool RebelKingdoms = true;
    /// <summary>Towns: the village may be chartered; craftsmen become burghers and form guilds; merchant houses; market and fair; liberties.</summary>
    public bool Towns = true;
    /// <summary>Money: coin struck from the Order's own silver and gold, wages, rents, a counting house for players (deposits, payouts, loans).</summary>
    public bool Money = true;
    /// <summary>The Order's coin (GUESS: vanilla metal bits, made from an ingot with a chisel). Worth 1 penny (silver) and 10 (gold).</summary>
    public string SilverCoin = "game:metalbit-silver";
    public string GoldCoin = "game:metalbit-gold";
    public double LoanInterestPerMonth = 0.05;
    /// <summary>Days a craftsman must live under the charter to be free ("a year and a day"). Below 0: one game year and a day.</summary>
    public double TownAirDays = -1;
    public int TownCharterCottages = 8;
    public int TownCharterCommoners = 20;
    public double TownBurgherShare = 0.35;
    /// <summary>A fresh ruin makes rebellion this much less likely, fading over RuinsMemoryDays.</summary>
    public double RuinsDeterrence = 0.8;
    public double RuinsMemoryDays = 60;
    public double RangerShare = 0.15;

    // ---------------- load valve (no population cap, so this is what protects a slow server)
    /// <summary>When the server falls behind, members far from players and not fighting think and scan less often.</summary>
    public bool ThrottleWhenSlow = true;
    /// <summary>Smoothed lateness of a 1-second timer, in seconds, above which the server counts as slow.</summary>
    public double SlowServerLagSeconds = 0.15;
    /// <summary>Members within this distance of a player are never throttled.</summary>
    public double ThrottleBeyondPlayerDistance = 96;
    /// <summary>Throttled members act on every Nth game tick (with the time added up), and scan resources N times less often.</summary>
    public int ThrottleEveryNthTick = 4;
    /// <summary>Block searches (a gatherer looking about him for wood, stone, food) allowed per real second across all members.
    /// Lower it on a weak CPU; men whose search would go over it wait a moment.</summary>
    public int BlockScansPerSecond = 12;
    /// <summary>
    /// The shared load governor (Holy Order, wyrmbond, Mages Guild; see README). Milliseconds of main-thread time per
    /// real second all faction mods together may use before they start doing less (200 = a fifth of one core).
    /// </summary>
    public double GovernorBudgetMsPerSecond = 200;
    /// <summary>Set once 0.8.0 has lifted the old fixed limits in this file. Leave it.</summary>
    public bool CapsLifted;
    /// <summary>How late a 100 ms timer may fire (smoothed, ms) before the governor cuts back, and the lateness at which headroom is 0. GUESS: tune from /holyorder load.</summary>
    public double GovernorLagLowMs = 20, GovernorLagHighMs = 80;
    /// <summary>Thinking by distance: within LodNear of a player a member acts every tick; between LodNear and LodFar, every 1-4 ticks; beyond, every 2-12 (by headroom).</summary>
    public double LodNear = 48, LodFar = 128;
    /// <summary>Game days the founders look for a cave or ruin before camping in the open (0.15 = about 7 real minutes at the default day length).</summary>
    public double ShelterSearchDays = 0.08;
    /// <summary>Each person has their own likes, hopes, memories and mood, which shape what work they take and what they say.</summary>
    public bool Minds = true;
    /// <summary>New path searches per real second across all members out of players' sight (scaled down to a quarter by headroom).</summary>
    public double PathSearchesPerSecond = 20;
    /// <summary>Secret cults among the people, and the Church's inquiries (see README).</summary>
    public CultRules Cults = new();
    /// <summary>Calls to arms: when lords send men against an enemy seen near their lands (see README).</summary>
    public CallRules Calls = new();
    /// <summary>
    /// Chunk columns (radius, in chunks) kept loaded around every knight, so the Order keeps living with no player
    /// nearby, plus the home and every fief seat. 0 = off (vanilla behaviour: knights and their chunks unload when no
    /// player is near, and the Order stops). Columns nobody has needed for 5 real minutes are let go again.
    /// </summary>
    public int KeepLoadedRadius = 1;
    /// <summary>Search walking routes off the game thread (the game's NavigateTo_Async), as vanilla creatures do. False = the old synchronous search.</summary>
    public bool AsyncPathfinding = true;
    /// <summary>One-time migration marker: 1 = KeepLoadedRadius was switched on for old configs (0.8.17).</summary>
    public int KeepLoadedSince;
    /// <summary>Policy-list migrations done (1 = 0.8.45 equipment/feed lists).</summary>
    public int PolicyMigrated;
    /// <summary>Knights keep moving and working when no player is within simulation range (vanilla freezes them).</summary>
    public bool KnightsAlwaysActive = true;
    /// <summary>
    /// The Order always runs: on startup the mod switches the server's PassTimeWhenEmpty on (in memory, not written
    /// to serverconfig.json), because with it off the server pauses time and physics while nobody is online.
    /// Set false to leave the server setting alone.
    /// </summary>
    public bool KeepWorldRunningWhenEmpty = true;
    /// <summary>
    /// Vanilla only simulates a creature (AI, physics) within its SimulationRange of a player. Without this, enemies
    /// near the Order stand frozen when no player is close, and the knights cut down statues. Creatures within this
    /// many blocks of a living knight are kept awake. 0 turns it off.
    /// </summary>
    public int WakeCreaturesNearKnights = 48;
    /// <summary>
    /// Knights shoot over and past their brothers. Without line-of-fire checks, a line of archers hit each other
    /// (18 arrow hits on brothers in one test battle), so arrows and shot from a knight don't hurt knights. Set true
    /// to let them.
    /// </summary>
    public bool FriendlyFire = false;
    /// <summary>
    /// A knight whose every route has failed for this long while 3+ blocks under the surface digs a stair out with his
    /// own pick or shovel. Nobody rescues him: without a tool that can break the way, he stays (and starves).
    /// </summary>
    public float TrappedDigOutAfterSeconds = 45;
    /// <summary>Old setting, no longer used: nobody joins after the founding (see <see cref="RecruitsAfterFounding"/>).</summary>
    public int FoundingRecruits = 20;
    /// <summary>Newcomers who may join for food after the founding. 0: the Order grows by births only (Bill's rule).</summary>
    public int RecruitsAfterFounding = 0;

    // ---------------- body (player-equivalent, never higher)
    /// <summary>Vanilla player max health is 15. Knights get exactly the same.</summary>
    public float MaxHealth = 15;
    public bool RequireFood = true;
    /// <summary>Satiety a knight burns per in-game day; roughly a player's. GUESS.</summary>
    public float SatietyPerDay = 1200;
    public float MaxSatiety = 1500;
    /// <summary>Health lost per in-game hour while starving.</summary>
    public float StarvationDamagePerHour = 0.5f;
    /// <summary>Health regained per in-game hour when fed (players regen while satiated). GUESS.</summary>
    public float RegenPerHour = 0.6f;
    /// <summary>Walk/run speeds passed to the pathfinder. GUESS: tune to match a walking/sprinting player.</summary>
    public float WalkSpeed = 0.02f;
    public float RunSpeed = 0.032f;
    /// <summary>Carry slots besides hands and armour. A player has 10 hotbar slots plus bags.</summary>
    public int CarrySlots = 14;

    // ---------------- senses
    public float SightRange = 40;
    public float HearingRange = 8;   // sees through walls only this close (footsteps, noise)
    public float ResourceScanRadius = 12;
    /// <summary>How far a Ranger reads the surface about him (loose ore, flint, clay, reeds, peat, ruins).</summary>
    public float RangerScanRadius = 40;

    // ---------------- combat timing (player-equivalent)
    /// <summary>Seconds between melee swings. A player clicking as fast as the swing animation allows is about this.</summary>
    public float MeleeCooldown = 0.9f;
    /// <summary>Bow draw time before release. Vanilla requires at least 0.65 s of draw.</summary>
    public float BowDrawSeconds = 1.0f;
    /// <summary>Aim error in degrees (1 standard deviation). Players are not aimbots, neither are knights.</summary>
    public float AimErrorDegrees = 2.5f;

    // ---------------- weapons from other mods
    /// <summary>Firearms. Filled in once the server's gun mod is picked. See README "Guns".</summary>
    public List<FirearmConfig> Firearms = new()
    {
        // Gearlock Firearms 2.0.0 (forgottenfirearms). Damage is read from the gun's own "damage" attribute times the
        // rangedWeaponsDamage stat, as the mod does. Cartridge sizes per gun and reload times are INFERRED / GUESSES.
        new() { Gun = "forgottenfirearms:gearlock-rifle*", Ammo = "forgottenfirearms:paper-cartridge-large", Hitscan = true, ShotsPerLoad = 1, ReloadSeconds = 8, EffectiveRange = 40 },
        new() { Gun = "forgottenfirearms:gearlock-doublebarrel*", Ammo = "forgottenfirearms:paper-cartridge-medium", Hitscan = true, ShotsPerLoad = 2, ReloadSeconds = 9, EffectiveRange = 25 },
        new() { Gun = "forgottenfirearms:gearlock-repeater*", Ammo = "forgottenfirearms:paper-cartridge-*", Hitscan = true, ShotsPerLoad = 4, ReloadSeconds = 12, EffectiveRange = 30 },
        new() { Gun = "forgottenfirearms:gearlock-pistol*", Ammo = "forgottenfirearms:paper-cartridge-small", Hitscan = true, ShotsPerLoad = 1, ReloadSeconds = 6, EffectiveRange = 20 },
        // Smoke and Powder (riflemod), from the 1.20.4 fork's assets: damage = 1 + gun + ammo, with a lead ball. Load times are
        // the mod's own. Fired as hitscan with ball cartridges only (buckshot is 6 pellets, not modelled). Ranges are GUESSES.
        new() { Gun = "riflemod:rifle-*", Ammo = "riflemod:cartridge-ball-*", Hitscan = true, Wadding = null, ShotsPerLoad = 1, ReloadSeconds = 0.85f, Damage = 10f, EffectiveRange = 45 },
        new() { Gun = "riflemod:musket-*", Ammo = "riflemod:cartridge-ball-*", Hitscan = true, Wadding = null, ShotsPerLoad = 1, ReloadSeconds = 2.25f, Damage = 8.5f, EffectiveRange = 35 },
        new() { Gun = "riflemod:pistol-*", Ammo = "riflemod:cartridge-ball-*", Hitscan = true, Wadding = null, ShotsPerLoad = 1, ReloadSeconds = 1.5f, Damage = 5.5f, EffectiveRange = 15 },
        // The same guns under the 1.22 port's modid (riflemod122), which is what the server runs.
        new() { Gun = "riflemod122:rifle-*", Ammo = "riflemod122:cartridge-ball-*", Hitscan = true, Wadding = null, ShotsPerLoad = 1, ReloadSeconds = 0.85f, Damage = 10f, EffectiveRange = 45 },
        new() { Gun = "riflemod122:musket-*", Ammo = "riflemod122:cartridge-ball-*", Hitscan = true, Wadding = null, ShotsPerLoad = 1, ReloadSeconds = 2.25f, Damage = 8.5f, EffectiveRange = 35 },
        new() { Gun = "riflemod122:pistol-*", Ammo = "riflemod122:cartridge-ball-*", Hitscan = true, Wadding = null, ShotsPerLoad = 1, ReloadSeconds = 1.5f, Damage = 5.5f, EffectiveRange = 15 },
    };
    /// <summary>
    /// Items that are guns even when not configured above (some gun mods mark guns as pickaxes). These are never used as
    /// tools or clubs. Gearlock Firearms 2.0.0 guns are listed by default.
    /// </summary>
    public List<string> FirearmPatterns = new() { "riflemod:rifle-*", "riflemod:musket-*", "riflemod:pistol-*", "riflemod122:rifle-*", "riflemod122:musket-*", "riflemod122:pistol-*", "forgottenfirearms:gearlock-rifle*", "forgottenfirearms:gearlock-doublebarrel*", "forgottenfirearms:gearlock-pistol*", "forgottenfirearms:gearlock-repeater*" };

    // ---------------- world mapping
    /// <summary>Block code pattern -> resource kind the planner understands.</summary>
    public Dictionary<string, List<string>> ResourceBlocks = new()
    {
        ["wood"] = new() { "game:log-grown-*", "game:log-resin-*", "game:log-resinharvested-*" },
        // Branchy leaves always drop a stick; plain leaves sometimes do (GUESS at the odds), and low bushes are in reach.
        ["sticks"] = new() { "game:loosestick*", "game:leavesbranchy-grown*", "game:leaves-grown-*" },
        // Loose stones of rock hard enough to knap (stone tools where there is no flint). Listed before "stones" so they
        // are known apart; a search for plain stones takes these too.
        // Halite (1.22.7: rock-halite in salt domes and desert dry lake beds, loose halite stones on top): ground in a
        // quern, one stone gives two salt, for salting meat and brine. Before "knapstone"/"stones"/"rock" (first match wins).
        ["halite"] = new() { "game:rock-halite", "game:loosestones-halite-*" },
        ["knapstone"] = new() { "game:loosestones-granite-*", "game:loosestones-andesite-*", "game:loosestones-basalt-*", "game:loosestones-chert-*", "game:loosestones-peridotite-*", "game:loosestones-obsidian-*" },
        ["stones"] = new() { "game:loosestones-*" },
        ["flint"] = new() { "game:looseflints-*" },
        ["clay"] = new() { "game:rawclay-*" },
        ["rock"] = new() { "game:rock-*" },
        // Cattails and papyrus (1.22.7 blocktypes/plant/reedpapyrus.json): a standing reed ("-normal-") drops one
        // cattailtops/papyrustops to bare hands, a knife or a scythe. With a knife the stalk is left standing
        // ("-harvested-") and grows back; by hand the whole plant is gone. 24 tops make the reed chest
        // (stationarybasket, 8 x 3 tops), the one chest a new Order can make (the wooden one needs metal nails).
        ["reeds"] = new() { "game:tallplant-coopersreed-*-normal-*", "game:tallplant-papyrus-*-normal-*" },
        // A cut reed bed: breaking the stalk gives the root (cattailroot/papyrusroot), food once roasted at a firepit.
        ["roots"] = new() { "game:tallplant-coopersreed-*-harvested-*", "game:tallplant-papyrus-*-harvested-*" },
        // Brown sedge drops dry grass to bare hands (the only hand source of fibre; listed before "fiber" so a man
        // without a knife can be sent to it). Tall grass gives dry grass only to a knife or scythe.
        ["sedge"] = new() { "game:tallplant-brownsedge-land-normal-*" },
        ["fiber"] = new() { "game:tallgrass-*" },
        // Surface ore bits (looseores), picked up by hand: 1-3 nuggets each, 5 units of metal a nugget, 20 to an
        // ingot. The first copper and tin of every playthrough; mined ore needs a copper pick (tin, iron: bronze).
        ["copper"] = new() { "game:looseores-nativecopper-*", "game:looseores-malachite-*" },
        ["tin"] = new() { "game:looseores-cassiterite-*" },
        // 1.22 berry bushes are fruitingbush-{wild|grown}-{type}-{cover}: ripeness is in the block entity (checked when
        // searching). The smallberrybush/bigberrybush codes are legacy blocks new worlds don't generate (0.8.45 and
        // before foraged for those, so forage found nothing). Mushrooms: wholesome kinds only (checked by nutrition).
        ["food"] = new() { "game:fruitingbush-*", "game:mushroom-*-normal*", "game:smallberrybush-*-ripe", "game:bigberrybush-*-ripe" },
        // Peat by the bogs and lakes (fuel before charcoal), seen at the surface.
        ["peat"] = new() { "game:peat-*" },
        ["sand"] = new() { "game:sand-*" },
        ["gravel"] = new() { "game:gravel-*" },
        ["soil"] = new() { "game:soil-*" },
        ["crop"] = new() { "game:crop-*" },
        // Ore showing in the rock near the surface (mined only with a pickaxe).
        ["ore"] = new() { "game:ore-*", "game:looseores-*" },
        // Signs of ruins: aged timber and the old pots found in them. GUESS at the codes; extend if the server's ruins use others.
        ["ruin"] = new() { "game:*-aged*", "game:lootvessel-*", "game:agedwood*" },
    };

    /// <summary>Item pattern -> resource kind (what gathering a kind yields). Used by the recipe planner.</summary>
    public Dictionary<string, string> GatherableItems = new()
    {
        ["game:log-placed-*"] = "wood",
        ["game:log-*"] = "wood",
        ["game:stick"] = "sticks",
        ["game:stone-halite"] = "halite",
        ["game:stone-granite"] = "knapstone",
        ["game:stone-andesite"] = "knapstone",
        ["game:stone-basalt"] = "knapstone",
        ["game:stone-chert"] = "knapstone",
        ["game:stone-peridotite"] = "knapstone",
        ["game:stone-obsidian"] = "knapstone",
        ["game:stone-*"] = "stones",
        ["game:flint"] = "flint",
        ["game:clay-*"] = "clay",
        ["game:rock-*"] = "rock",
        ["game:drygrass"] = "fiber",
        ["game:cattailroot"] = "roots",
        ["game:papyrusroot"] = "roots",
        ["game:nugget-nativecopper"] = "copper",
        ["game:nugget-malachite"] = "copper",
        ["game:nugget-cassiterite"] = "tin",
        // Mined ore chunks (ore-{grade}-{ore}-{rock}): a pickaxe of the ore's tier.
        ["game:ore-*"] = "ore",
        ["game:cattailtops"] = "reeds",
        ["game:papyrustops"] = "reeds",
        ["game:fruit-*"] = "food",
        ["game:mushroom-*"] = "food",
        ["game:sand-*"] = "sand",
        ["game:gravel-*"] = "gravel",
        ["game:soil-*"] = "soil",
        ["game:seeds-*"] = "crop",
    };

    /// <summary>Building material -> list of acceptable items, best first. The item itself is placed (it must be a block).</summary>
    public Dictionary<string, List<MaterialOption>> Materials = new()
    {
        // Added at startup only when ashenregalia is installed: ["Banner"] = ashenregalia:orderbanner-ranger-ground-north.
        ["WoodWall"] = new() { new("game:log-placed-*-ud", 1), new("game:log-placed-*", 1) },
        ["StoneWall"] = new() { new("game:cobblestone-*", 1), new("game:stonebricks-*", 1), new("game:rock-*", 1) },
        ["Floor"] = new() { new("game:planks-*", 1), new("game:log-placed-*-ud", 1) },
        ["Roof"] = new() { new("game:planks-*", 1), new("game:log-placed-*-ud", 1) },
        ["Chest"] = new() { new("game:chest-*", 1), new("game:trunk-*", 1), new("game:stationarybasket-*", 1), new("game:storagevessel-*", 1) },
        ["Torch"] = new() { new("game:torch-*", 1) },
        ["Ladder"] = new() { new("game:ladder-*", 1) },
        ["Altar"] = new() { new("game:cobblestone-*", 1), new("game:rock-*", 1) },
        // Earthworks: the motte is heaped from the soil dug out of the ditch.
        ["Earth"] = new() { new("game:soil-*", 1), new("game:gravel-*", 1), new("game:sand-*", 1) },
        // Roads: the turf is cut and the surface laid in gravel (or cobble if there is no gravel). GUESS: change to a path block if you have one.
        ["Road"] = new() { new("game:gravel-*", 1), new("game:cobblestone-*", 1) },
        // Beds (barracks): a crafted bed, laid foot and head along the planned direction. Hay beds are the cheapest.
        ["Bed"] = new() { new("game:bed-hay-head-*", 1), new("game:bed-woodaged-head-*", 1), new("game:bed-wood-head-*", 1) },
        // Pens (1.22.7 recipes): wattle = knife + 5 sticks -> 5 (stone age), rough-hewn fence = axe + log + 2 sticks
        // -> 8, plank fence after the saw. Before 0.8.45 there was no Fence entry at all, so paddock fences were
        // skipped as "nothing to place" and the pen was only a trough in the open.
        ["Fence"] = new() { new("game:wattle-sticks-*", 1), new("game:roughhewnfence-*", 1), new("game:woodenfence-*", 1) },
        ["FenceGate"] = new() { new("game:wattlegate-*", 1), new("game:roughhewnfencegate-*", 1), new("game:woodenfencegate-*", 1) },
        // Doors (1.22.7, notes/doors-1.22.7.md): the solid plank door seals a room (crude and ruined ones don't). Hung
        // only when the Order has one in hand; otherwise a doorway is left open (nothing waits on a door).
        ["Door"] = new() { new("game:door-solid-*", 1) },
    };

    public EquipmentPolicy Equipment = new();
    public Relations Relations = new();

    /// <summary>Recipe methods the knights can execute. Others (smithing, clay forming, cooking) are planned for later versions.</summary>
    /// <summary>
    /// Class traits the knights count as having for trait-locked recipes. Vanilla locks the crude bow and the crude
    /// arrow behind the hunter class's "bowyer"; a knight has no class, so none by default (they make the simple bow
    /// from flax twine like any other player).
    /// </summary>
    public List<string> CraftTraits = new();
    public List<string> CraftMethods = new() { "grid", "knap", "clayform", "kiln", "roast", "foundry", "bloomery", "smith", "barrel", "quern", "charcoal", "ship", "meal", "oven" };

    /// <summary>Workshop blocks: the item consumed to set one up (null item = a dug spot), and the block that marks it built.</summary>
    public Dictionary<string, StationConfig> Stations = new()
    {
        ["firepit"] = new() { Item = "game:firewood", Quantity = 4, Block = "game:firepit-*" },
        ["anvil"] = new() { Item = "game:anvil-*", Quantity = 1, Block = "game:anvil-*" },
        ["forge"] = new() { Item = "game:forge", Quantity = 1, Block = "game:forge" },
        ["barrel"] = new() { Item = "game:barrel", Quantity = 1, Block = "game:barrel" },
        ["quern"] = new() { Item = "game:quern-*", Quantity = 1, Block = "game:quern-*" },
        // Clay oven (clayformed, no firing): bread baked perfect (1.22.7 BlockEntityOven).
        ["oven"] = new() { Item = "game:clayoven-*", Quantity = 1, Block = "game:clayoven-*" },
        // 1.22.7: the bloomery is bloomerybase-{side} (7 fire bricks, recipes/grid/bloomerybase.json) with a
        // bloomerychimney (4 fire bricks) on top. "game:bloomery-*" matched nothing, so no bloomery was ever set up.
        ["bloomery"] = new() { Item = "game:bloomerybase-*", Quantity = 1, Block = "game:bloomerybase-*" },
        ["trough"] = new() { Item = "game:trough-*-small*", Quantity = 1, Block = "game:trough-*" },
        // Hen box (planks + dry grass): where hens lay (1.22.7 BlockEntityHenBox).
        ["henbox"] = new() { Item = "game:henbox", Quantity = 1, Block = "game:henbox" },
        ["kiln"] = new() { Item = null, Block = null },
        ["charcoal"] = new() { Item = null, Block = null },
        ["dock"] = new() { Item = null, Block = null },
    };
    /// <summary>Seconds per voxel stroke when knapping or clay forming, done voxel by voxel on the real work block (GUESS: a player clicks 3-4 a second).</summary>
    public float VoxelStrokeSeconds = 0.3f;
    /// <summary>Real seconds a knight tends a firepit before giving up on food that won't cook (casting gets twice this).</summary>
    public float HearthGiveUpSeconds = 600;
    /// <summary>Seconds between hammer strokes at the anvil (GUESS: a player strikes about twice a second).</summary>
    public float HammerStrokeSeconds = 0.5f;
    /// <summary>Damage from handling hot metal without tongs (GUESS, players are burned too).</summary>
    public float HotMetalBurn = 1f;
    /// <summary>Seconds a knight spends on one grid craft (moving items around).</summary>
    public float GridCraftSeconds = 3;
    /// <summary>Seconds a knight needs to place one block (players place ~3-4 per second when stocked; knights are slower and walk). </summary>
    public float PlaceSeconds = 0.6f;

    /// <summary>Seconds per field cell to till, sow or reap (walking included separately).</summary>
    public float FarmCellSeconds = 1.5f;

    /// <summary>Clothing per estate/office (cosmetic only). Null = built-in defaults from base game villager clothes.</summary>
    public Dictionary<string, Dictionary<string, string[]>>? OutfitsByRank = null;

    /// <summary>Debug lines (failures, focus, workshop notes) go to the server log when on. Never to chat.</summary>
    public bool DebugChat = false;
    /// <summary>Seconds before the same knight may speak again (replies to a player excepted).</summary>
    public float SpeechCooldownSeconds = 45;
    /// <summary>Seconds between any two lines from the whole Order (replies to a player excepted).</summary>
    public float OrderSpeechGapSeconds = 6;
}

public class MaterialOption
{
    public string Item;
    public int Quantity;
    public MaterialOption() { }
    public MaterialOption(string item, int qty) { Item = item; Quantity = qty; }
}

public class FirearmConfig
{
    /// <summary>Item code pattern of the gun, e.g. "maltiezfirearms:musket-*".</summary>
    public string Gun;
    /// <summary>Item code pattern of its ammunition.</summary>
    public string Ammo;
    /// <summary>Entity code spawned as the projectile. If null, ammo item attribute "projectileEntity" is tried.</summary>
    public string ProjectileEntity;
    /// <summary>
    /// Damage per shot. Leave at -1 to read it from the gun's/ammo's own item attributes ("damage").
    /// Only set by hand if the gun mod stores damage elsewhere, and then copy the gun mod's number exactly.
    /// </summary>
    public float Damage = -1;
    public float ReloadSeconds = 8;
    public float MuzzleVelocity = 2.5f;
    public float EffectiveRange = 30;
    public int DamageTier = 4;
    /// <summary>The gun hits instantly along the line of fire (no projectile entity), like Gearlock.</summary>
    public bool Hitscan;
    /// <summary>Wadding consumed with each cartridge on reload (Gearlock: dry grass).</summary>
    public string Wadding = "game:drygrass";
    /// <summary>Rounds per load (Gearlock: attribute MaxShots, else 1).</summary>
    public int ShotsPerLoad = 1;
}

using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>A lord and the people working under him on one kind of work.</summary>
public sealed class WorkParty
{
    public long LeaderId { get; set; }
    /// <summary>One of the <see cref="GrandMaster"/> party focus names (Timber, Quarry, Food, Tools, Works, Housing, Fields).</summary>
    public string Focus { get; set; } = "";
    public List<long> Members { get; set; } = new();
    public double SinceDays { get; set; }
    public int Size => Members.Count + 1;
}

/// <summary>
/// Work parties. A founding band does not wait for chores one at a time: the lords split the people into gangs, each
/// lord takes his gang to one kind of work (felling, quarrying, foraging and hunting, knapping tools, raising the
/// camp and the castle, building the serfs' cottages, the fields) and works alongside them. How many gangs go to
/// each kind of work follows what the Order needs at the time, and gangs are sent elsewhere as needs shift.
/// Medieval works were organised this way: a master or overseer per gang, and lords led their own households.
/// Nothing here is free: a gang only does the same jobs a single man could, with the same tool rules.
/// </summary>
public sealed partial class GrandMaster
{
    public const string Timber = "Timber", Quarry = "Quarry", Food = "Food", Tools = "Tools", Works = "Works", Housing = "Housing", Fields = "Fields";
    private static readonly string[] Focuses = { Timber, Quarry, Food, Tools, Works, Housing, Fields };

    /// <summary>People per gang the lords aim for.</summary>
    public int PartySize { get; set; } = 10;
    /// <summary>How often (in game days) gangs may be sent to other work, so they are not shuffled every tick.</summary>
    public double PartyReplanDays { get; set; } = 0.1;

    private List<WorkParty> parties = new();
    private readonly Dictionary<long, WorkParty> partyOf = new();
    private double lastPartyPlan = double.NegativeInfinity;
    private readonly Rng speechRng = new(1187); // its own dice, so gang talk doesn't shift the Order's other choices

    public IReadOnlyList<WorkParty> Parties => parties;

    /// <summary>The founding years: until the hall stands, lords dig and fell with their men.</summary>
    private bool Founding => state.CompletedStage < 3;

    private static string? KindFocus(string kind) => kind switch
    {
        "wood" or "sticks" => Timber,
        "stones" or "knapstone" or "rock" or "flint" or "clay" or "sand" or "gravel" or "soil" or "ore" => Quarry,
        "food" or "fiber" => Food,
        _ => null
    };

    /// <summary>Which gang a job belongs to, from what it is; null for jobs no gang owns (patrols, letters, rites).</summary>
    private static string? FocusOf(Job j)
    {
        string l = j.Label;
        if (l.StartsWith("Farm")) return Fields;
        if (l == "Forage" || l.StartsWith("Hunt")) return Food;
        if (l.StartsWith("Make ")) return Tools;
        if (l.Contains("Cottage")) return Housing;
        if (l.StartsWith("Build counter-castle")) return null;
        if (l.StartsWith("Build")) return Works;
        if (l.StartsWith("Materials for"))
        {
            int g = l.IndexOf(": gather ", StringComparison.Ordinal);
            return g >= 0 ? KindFocus(l[(g + 9)..]) ?? Works : Works; // the castle's own crafts (planks) stay with the builders
        }
        int colon = l.IndexOf(':');
        if (colon > 0 && Focuses.Contains(l[..colon])) return l[..colon]; // a gang's own stockpiling
        return null;
    }

    /// <summary>
    /// Forms or updates the gangs of the motherhouse and gives each a kind of work, in proportion to the needs in
    /// <paramref name="jobs"/>. Then adds each gang's standing work (stockpiling what the next works will need) so
    /// nobody stands about while there is work, and widens gathering jobs so a whole gang can work them.
    /// </summary>
    private void PlanParties(WorldSnapshot snap, List<KnightState> alive, List<Job> jobs, ThinkResult result)
    {
        var home = alive.Where(k => state.Knights.TryGetValue(k.EntityId, out var p) && p.Seat == null && p.Adult && !p.Ranger // rangers range
                                    && !Knights.Family.Confined(p, snap.TotalDays, Families)).ToList();
        partyOf.Clear();
        if (state.Home == null || home.Count < 3) { parties.Clear(); return; }

        // Leaders: the lords of the motherhouse, senior first; enough of them for gangs of about PartySize.
        var byId = home.ToDictionary(k => k.EntityId, k => state.Knights[k.EntityId]);
        var lords = byId.Values.Where(p => p.Estate.IsLord() && p.Clergy == ClergyRank.None)
            .OrderByDescending(p => parties.Any(x => x.LeaderId == p.EntityId)) // keep the gangs they have
            .ThenByDescending(p => p.Estate.Rank()).ThenBy(p => p.EntityId).ToList();
        if (lords.Count == 0) // no lord at home: the senior man leads
            lords = byId.Values.Where(p => p.Clergy == ClergyRank.None).OrderByDescending(p => p.Estate.Rank()).ThenBy(p => p.EntityId).Take(1).ToList();
        if (lords.Count == 0) { parties.Clear(); return; }
        int n = Math.Clamp((int)Math.Ceiling(home.Count / (double)PartySize), 1, lords.Count);
        var leaders = lords.Take(n).Select(p => p.EntityId).ToList();

        var old = parties.ToDictionary(p => p.LeaderId);
        var next = leaders.Select(id => old.TryGetValue(id, out var op)
            ? new WorkParty { LeaderId = id, Focus = op.Focus, SinceDays = op.SinceDays }
            : new WorkParty { LeaderId = id, SinceDays = snap.TotalDays }).ToList();
        var byLeader = next.ToDictionary(p => p.LeaderId);
        var oldParty = old.Values.SelectMany(p => p.Members.Select(m => (m, p.LeaderId))).GroupBy(x => x.m).ToDictionary(g => g.Key, g => g.First().LeaderId);

        // Sworn men go with their lord; everyone else keeps his gang if it still exists, else joins the smallest.
        foreach (var p in byId.Values.Where(p => !byLeader.ContainsKey(p.EntityId)).OrderBy(p => p.EntityId))
        {
            WorkParty? to = null;
            if (p.ServesKnightId is long lord && byLeader.TryGetValue(lord, out var lp)) to = lp;
            else if (oldParty.TryGetValue(p.EntityId, out var ol) && byLeader.TryGetValue(ol, out var op2)) to = op2;
            to ??= next.OrderBy(x => x.Members.Count).First();
            to.Members.Add(p.EntityId);
        }
        // Even out gangs that drifted apart (deaths, new lords): move unsworn people from the biggest to the smallest.
        for (int guard = 0; guard < 200; guard++)
        {
            var big = next.OrderByDescending(x => x.Members.Count).First();
            var small = next.OrderBy(x => x.Members.Count).First();
            if (big.Members.Count - small.Members.Count <= 2) break;
            var mover = big.Members.Where(id => byId[id].ServesKnightId != big.LeaderId).OrderByDescending(id => id).FirstOrDefault();
            if (mover == 0) break;
            big.Members.Remove(mover);
            small.Members.Add(mover);
        }

        // What each kind of work is worth now: the priority of its open jobs, weighted by how many hands they take.
        var weight = Focuses.ToDictionary(f => f, _ => 0.0);
        foreach (var j in jobs)
            if (FocusOf(j) is string f) weight[f] += Math.Max(0, j.Priority) * Math.Min(Math.Max(1, j.Slots), 4);
        // Some stockpiling is always worth doing, so a gang is never left with nothing.
        foreach (var f in new[] { Timber, Quarry, Food }) weight[f] = Math.Max(weight[f], 0.5);

        bool replan = snap.TotalDays - lastPartyPlan >= PartyReplanDays || next.Any(p => p.Focus == "" || weight[p.Focus] <= 0.5 && p.Focus is not (Timber or Quarry or Food));
        if (replan)
        {
            lastPartyPlan = snap.TotalDays;
            // Highest-averages share-out (D'Hondt): the most needed work gets the first gang, and so on.
            var seats = Focuses.ToDictionary(f => f, _ => 0);
            for (int i = 0; i < next.Count; i++)
            {
                var f = Focuses.OrderByDescending(x => weight[x] / (seats[x] + 1)).First();
                seats[f]++;
            }
            var unplaced = new List<WorkParty>();
            foreach (var p in next)
            {
                if (p.Focus != "" && seats.TryGetValue(p.Focus, out int s) && s > 0) seats[p.Focus]--;
                else unplaced.Add(p);
            }
            foreach (var p in unplaced)
            {
                var f = seats.Where(kv => kv.Value > 0).OrderByDescending(kv => weight[kv.Key]).First().Key;
                seats[f]--;
                bool changed = p.Focus != f;
                p.Focus = f;
                p.SinceDays = snap.TotalDays;
                if (changed && byId.TryGetValue(p.LeaderId, out var lead)) result.Speech.Add((p.LeaderId, LeaderLine(f)));
            }
        }
        bool formed = parties.Count == 0 && next.Count > 0;
        parties = next;
        foreach (var p in parties) { partyOf[p.LeaderId] = p; foreach (var m in p.Members) partyOf[m] = p; }
        if (formed)
            D.Note("The lords divide the people into gangs: " + string.Join("; ", parties.Select(p => $"{state.Knights[p.LeaderId].Styled} takes {p.Size} to {FocusWork(p.Focus)}")) + ".");

        AddStandingWork(snap, jobs);
        WidenForGangs(jobs);
    }

    private string LeaderLine(string focus) => focus switch
    {
        Timber => speechRng.Pick(new[] { "With me, to the trees. We'll want timber before anything else stands.", "Axes and backs, lads. The woods won't come to us." }),
        Quarry => speechRng.Pick(new[] { "Stones and flint, every piece you see. Fill your arms.", "Down to the stream bed. Stone for the walls, flint for the blades." }),
        Food => speechRng.Pick(new[] { "We eat or we fail. Berries, roots, anything that runs.", "Spread out and bring back food. Nobody starves on my watch." }),
        Tools => speechRng.Pick(new[] { "Knives and axes first. Without them we're beggars with our bare hands.", "Sit, knap, and mind your fingers. Every man needs a blade." }),
        Works => speechRng.Pick(new[] { "To the works. Dig, carry, raise. The camp won't build itself.", "Every log on the wall is a night we sleep safe. To work." }),
        Housing => speechRng.Pick(new[] { "Roofs over the families before the rains. Come.", "Our people need houses. We build them now." }),
        Fields => speechRng.Pick(new[] { "To the fields. Bread comes from the ground, not from prayer alone.", "Hoes and seed. The harvest won't wait on us." }),
        _ => "To work."
    };

    private static string FocusWork(string focus) => focus switch
    {
        Timber => "the woods", Quarry => "the stones and flint", Food => "forage and hunt", Tools => "make tools",
        Works => "raise the camp and the castle", Housing => "build cottages", Fields => "the fields", _ => focus
    };

    /// <summary>
    /// Each gang's standing work when its kind of work has nothing more urgent: stockpiling, up to a cap, what the
    /// next works will need. Same tool rules as anyone (no axe, no logs; no pickaxe, no rock).
    /// </summary>
    private void AddStandingWork(WorldSnapshot snap, List<Job> jobs)
    {
        double food = snap.Stockpile.TryGetValue(EquipmentPolicy.FoodKey, out int fv) ? fv : 0;
        double foodDays = food / Math.Max(1, equipment.SatietyPerKnightPerDay * Math.Max(1, state.Knights.Count));
        var stock = new List<(string Focus, string Kind, string Key, int Cap, Func<KnightState, bool>? Can)>
        {
            (Timber, "wood", "game:log-*", 192, k => k.HasAxe),
            (Timber, "sticks", "game:stick", 64, null),
            (Quarry, "stones", "game:stone-*", 192, null),
            (Quarry, "flint", "game:flint", 48, null),
            (Quarry, "clay", "game:clay-*", 64, null),
            (Quarry, "rock", "game:rock-*", 128, k => k.HasPickaxe),
            (Food, "fiber", "game:drygrass", 48, k => k.HasKnife),
            (Tools, "flint", "game:flint", 64, null),
            (Tools, "knapstone", "game:stone-basalt", 64, null), // knappable stone where flint is scarce (counted by one rock; good enough for a cap)
            (Tools, "sticks", "game:stick", 64, null),
            (Works, "wood", "game:log-*", 256, k => k.HasAxe),
            (Works, "stones", "game:stone-*", 256, null),
            (Works, "sticks", "game:stick", 64, null),
            (Housing, "wood", "game:log-*", 256, k => k.HasAxe),
            (Housing, "sticks", "game:stick", 64, null),
            (Fields, "fiber", "game:drygrass", 48, k => k.HasKnife),
        };
        foreach (var party in parties.Select(p => p.Focus).Distinct())
        {
            if ((party is Food or Fields) && foodDays < 30)
                jobs.Add(new Job { Label = $"{party}: gather food", Priority = 1.2, Slots = 1, PracticeKey = "gather:food", Where = NearestKnown("food"),
                    Affinity = t => 0.6 + t.Diligence * 0.6,
                    Make = _ => new Order { Kind = OrderKind.Gather, ResourceKind = "food", Quantity = 8, Target = GatherTarget("food"), Reason = "lay in food" } });
            foreach (var s in stock.Where(s => s.Focus == party))
            {
                if (CountMatching(snap.Stockpile, s.Key) >= s.Cap || SearchFailed(s.Kind)) continue;
                string kind = s.Kind;
                var can = s.Can;
                jobs.Add(new Job { Label = $"{party}: gather {kind}", Priority = 1.0, Slots = 1, PracticeKey = "gather:" + kind, Where = NearestKnown(kind),
                    Affinity = t => 0.5 + t.Diligence * 0.7,
                    CanDo = k => (can == null || can(k)) && ToolOk(kind, k) && k.FreeSlots > 0,
                    Make = _ => new Order { Kind = OrderKind.Gather, ResourceKind = kind, Quantity = 16, Target = GatherTarget(kind), Reason = $"stockpile {kind}" } });
            }
        }
    }

    /// <summary>Gathering can take as many hands as a gang has; building chunks and crafts stay as they are.</summary>
    private void WidenForGangs(List<Job> jobs)
    {
        foreach (var focus in parties.GroupBy(p => p.Focus))
        {
            int hands = focus.Sum(p => p.Size);
            var gathers = jobs.Where(j => FocusOf(j) == focus.Key && (j.Label.Contains("gather") || j.Label == "Forage")).ToList();
            if (gathers.Count == 0) continue;
            int each = (int)Math.Ceiling(hands / (double)gathers.Count);
            foreach (var j in gathers) j.Slots = Math.Max(j.Slots, each);
            foreach (var j in jobs.Where(j => FocusOf(j) == focus.Key && j.Label.StartsWith("Hunt"))) j.Slots = Math.Max(j.Slots, Math.Min(3, hands));
        }
    }

    /// <summary>How much a man wants a job given his gang: his gang's work first, other gangs' work less.</summary>
    private double GangFactor(KnightProfile p, Job j)
    {
        if (parties.Count < 2 || !partyOf.TryGetValue(p.EntityId, out var party)) return 1; // one gang is just the Order at work
        string? f = FocusOf(j);
        // A lord with a gang to lead in the founding years leaves the lookout and the errands to his men.
        if (f == null) return Founding && party.LeaderId == p.EntityId && !j.Label.StartsWith("Crusade") && !j.Label.StartsWith("Siege") ? 0.4 : 1;
        if (f == party.Focus) return 1.8;
        return parties.Any(x => x.Focus == f) ? 0.7 : 1;
    }

    /// <summary>
    /// In the founding years a lord works with his gang (the Order's founders were few and the work was everything);
    /// his usual distaste for labour does not hold for his own gang's work.
    /// </summary>
    private double EstateWorkAffinity(KnightProfile p, Job j)
    {
        double a = Society.WorkAffinity(p.Estate, j.Label);
        if (Founding && parties.Count >= 2 && partyOf.TryGetValue(p.EntityId, out var party) && FocusOf(j) == party.Focus) a = Math.Max(a, 1.1);
        return a;
    }
}

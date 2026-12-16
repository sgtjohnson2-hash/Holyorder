using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Learning;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Strategy;

/// <summary>Men sent to answer a call to arms: who, against what, where, and when they set out.</summary>
public sealed class Muster
{
    public int Id { get; set; }
    /// <summary>The seat that answered (a fief, or the motherhouse).</summary>
    public string Seat { get; set; } = "";
    public string Group { get; set; } = "";
    public V3 Target { get; set; }
    /// <summary>"garrison", "levies" or "knights".</summary>
    public string Force { get; set; } = "";
    public List<long> Men { get; set; } = new();
    public long? LeaderId { get; set; }
    /// <summary>Who asked (the man who saw the enemy, or the lord who wrote for help).</summary>
    public long? RequesterId { get; set; }
    public double CalledDays { get; set; }
    /// <summary>When they set out: a willing lord sends at once, a grudging one takes his time.</summary>
    public double DepartDays { get; set; }
    public double ArrivedDays { get; set; } = -1;
    public bool Done { get; set; }
    public string Outcome { get; set; } = "";
    public int WinsBefore { get; set; }
}

public sealed class CallRules
{
    public bool Enabled = true;
    /// <summary>How far from a fief's seat an enemy must be for its lord to take it as his business.</summary>
    public double FiefMarch = 110;
    /// <summary>How far from the motherhouse the Grand Master sends men without being asked.</summary>
    public double MotherhouseMarch = 170;
    /// <summary>The Grand Master's call reaches fiefs within this distance of the enemy.</summary>
    public double BannerReach = 260;
    /// <summary>Strength wanted against the enemy's (estimated) strength.</summary>
    public double Margin = 1.4;
    /// <summary>A muster gives up after this many days in the field.</summary>
    public double FieldDays = 2;
}

/// <summary>
/// Calls to arms. Whoever sees the enemy (a Ranger out on the marches, a patrol, a woodcutter) carries the word home
/// like any news. When it reaches a seat, that seat's holder weighs it: a fief lord sends his household for a small
/// band and calls up his levies for a bigger one; if that is not enough he writes for help to the motherhouse and his
/// neighbour; the Grand Master sends the castle guard, then the knights, then calls the banners of the fiefs. Every
/// letter goes by rider (or bird), so help comes only when the word has really arrived. Each lord answers as he
/// sees fit: his bond with whoever asks, the standing between their houses and the asker's name, how near the enemy is
/// to his own lands, his courage and zeal, how many men he can spare. He may refuse, send too few, or come late; the
/// asker and his liege remember it. Nothing is conjured: the men walk or ride there and fight with what they have.
/// </summary>
public sealed partial class GrandMaster
{
    public CallRules CallSettings { get; } = new();
    private readonly List<(string Seat, int NewsId)> pendingCalls = new();

    /// <summary>A seat has just learned of an enemy, or received a summons: weigh it on this think.</summary>
    private void NoteCall(string seat, NewsItem n)
    {
        if (!CallSettings.Enabled) return;
        if (n.Kind is "enemy" or "captive" or "killing" || n.Kind == "summons" && n.Place == seat) pendingCalls.Add((seat, n.Id));
    }

    /// <summary>Every one of the group we see is no bigger than 1.5x a man (fox, raccoon, piglet, wolf pup).</summary>
    private bool SmallGroup(string group)
    {
        var seen = thinkSnap?.Sightings.Where(x => x.GroupKey == group).ToList();
        return seen != null && seen.Count > 0 && seen.All(x => x.MaxHealth > 0 && x.MaxHealth <= 22.5);
    }

    /// <summary>What a group is, for the purpose of answering it.</summary>
    private static string ThreatKind(string group)
    {
        string g = group.ToLowerInvariant();
        // The young of the orks' war beasts are just animals (bench08108: 18 men answered a call against a warboar piglet).
        if (g.Contains("piglet") || g.Contains("pup") || g.Contains("cub") || g.Contains("calf") || g.Contains("foal")) return "creatures";
        // A warg or warboar on its own (no ork with it: then the group is the ork band's) is a beast, hated as the orks'
        // mount but answered like any big beast (bench08111: one wild warboar held 17 men on a call and 55 in Fight for 20 min).
        if (g.Contains("orc") || g.Contains("ork") || g.Contains("goblin")) return "orcs";
        if (g.Contains("warg") || g.Contains("warboar")) return "creatures";
        // Fantasy Creatures / Primitive Survival / Runelore undead: hated, fought like the blight's thralls.
        if (Doctrine.IsAbomination(g)) return "undead";
        // Fantasy Creatures treants and ent shepherds: walking trees with a giant's health.
        if (g.StartsWith("treant") || g == "ent") return "beast";
        if (g.Contains("dragon") || g.Contains("wyvern") || g.Contains("drake") || g.Contains("wyrm") || g.Contains("troll") || g.Contains("giant")) return "beast";
        if (g.Contains("mage") || g.Contains("wizard") || g.Contains("sorcer") || g.Contains("necro") || g.Contains("warlock") || g.Contains("witch") || g.Contains("cultist")) return "mages";
        if (g.Contains("brigand") || g.Contains("outlaw") || g.Contains("bandit") || g.Contains("highwaymen") || g.Contains("wolfshead") || g.Contains("exile") || g.Contains("follower")) return "outlaws";
        if (g.Contains("thrall") || g.Contains("crawler") || g.Contains("murmur")) return "blight";
        if (g.StartsWith("rebels of") || g.StartsWith("risen") || g.StartsWith("commoners of")) return "rebels";
        return "creatures";
    }

    /// <summary>The enemy's strength by our reckoning: heads seen, how dangerous we have learned they are, and what they are.</summary>
    private double ThreatStrength(string group, int count)
    {
        double kind = ThreatKind(group) switch { "beast" => 8, "mages" => 2.5, "orcs" => 1.3, "blight" => 1.2, "undead" => 1.2, _ => 1 };
        return Math.Max(1, count) * 30 * D.ThreatOf(group) * kind;
    }

    /// <summary>Who decides for a seat: its lord; at the motherhouse the Grand Master (else his marshal).</summary>
    private KnightProfile? HolderOf(string seat) =>
        seat == Motherhouse
            ? (state.GrandMasterId is long g && state.Knights.TryGetValue(g, out var gm) ? gm : state.Knights.Values.FirstOrDefault(p => p.Office == Office.Marshal))
            : state.Fiefs.FirstOrDefault(f => f.Name == seat)?.LordId is long l && state.Knights.TryGetValue(l, out var lord) ? lord : null;

    /// <summary>The called men go, by night, on holy days, whatever the hour: war does not keep hours.</summary>
    private void MusterOrders(List<KnightState> free, ThinkResult result)
    {
        var jobs = new List<Job>();
        PlanMusters(currentDayExact, jobs);
        if (jobs.Count == 0) return;
        var men = jobs.SelectMany(j => free.Where(k => j.CanDo!(k))).Distinct().ToList();
        var need = men.Where(k => !current.TryGetValue(k.EntityId, out var o) || k.JobFinishedOrFailed || !o.Reason.Contains("against the")).ToList();
        if (need.Count > 0) AssignJobs(result, need, jobs, fallback: false);
        free.RemoveAll(men.Contains);
    }

    /// <summary>Who that seat can send: (garrison, levies, knights), each already busy with nothing more pressing.</summary>
    private (List<KnightState> Garrison, List<KnightState> Levies, List<KnightState> Knights) ForcesOf(string seat, List<KnightState> alive)
    {
        var busy = state.Musters.Where(m => !m.Done).SelectMany(m => m.Men).ToHashSet();
        var mine = alive.Where(k => state.Knights.TryGetValue(k.EntityId, out var p) && HomeSeatOf(p) == seat && p.Adult && p.Clergy == ClergyRank.None
                                    && !busy.Contains(k.EntityId) && k.HealthFraction > 0.6 && k.Infection < 0.3 && k.Weapon.Class != WeaponClass.None).ToList();
        bool Fighter(KnightState k) => state.Knights[k.EntityId].IsFighter && !state.Knights[k.EntityId].Ranger;
        if (seat == Motherhouse)
        {
            var guard = mine.Where(k => Fighter(k) && guardRoster.Contains(k.EntityId)).ToList();
            var knights = mine.Where(k => Fighter(k) && !guardRoster.Contains(k.EntityId) && k.EntityId != state.GrandMasterId).ToList();
            var levies = mine.Where(k => !Fighter(k) && state.Knights[k.EntityId].Estate is Estate.Serf or Estate.Burgher).ToList();
            return (guard, levies, knights);
        }
        return (mine.Where(Fighter).ToList(), mine.Where(k => !Fighter(k)).ToList(), new());
    }

    /// <summary>
    /// How willing the holder of a seat is to send men at this asker's call: duty to the asker (his liege, or a
    /// fellow lord), their bond, the standing of their houses and the asker's name, the enemy near his own lands,
    /// his courage and zeal, and how far his men would have to go.
    /// </summary>
    private double Willingness(KnightProfile holder, KnightProfile? asker, string seat, string group, V3 at, double strength, double spare)
    {
        V3 seatC = SeatCenter(seat) ?? at;
        double dist = seatC.HorizontalDistanceTo(at);
        bool liege = asker != null && asker.EntityId == state.GrandMasterId;
        bool vassal = asker != null && holder.EntityId == state.GrandMasterId; // the Grand Master owes his own people protection
        double w = asker == null || asker.EntityId == holder.EntityId ? 0.7 // his own men saw it: his own business
            : vassal ? 0.65 + holder.BondWith(asker.EntityId) / 150.0
            : liege ? 0.55 + holder.BondWith(asker.EntityId) / 150.0
            : 0.35 + holder.BondWith(asker.EntityId) / 150.0 + HouseStanding(holder, asker) / 200.0 + Math.Clamp(NameWorth(HouseOf(asker)) / 25.0, -0.25, 0.25);
        if (dist < 100 || vassal && Seats().Any(s => s.Center.HorizontalDistanceTo(at) < CallSettings.FiefMarch)) w += 0.3; // his own lands are threatened
        w += (D.IsHated(group) ? holder.Traits.Zeal * 0.3 : 0) + holder.Traits.Courage * 0.2 - 0.1;
        w -= dist / 400;
        if (spare < strength * 0.5 && dist >= 100) w -= 0.2; // he will not throw his few men away on another man's war
        if (CultOf(holder.EntityId) is { Kind: "beast" } && ThreatKind(group) == "beast") w -= 0.6; // he worships it
        return w;
    }

    /// <summary>Each think: seats weigh the calls that reached them; musters set out, arrive, and come home.</summary>
    private void Calls(WorldSnapshot snap, List<KnightState> alive)
    {
        if (!CallSettings.Enabled || state.Home == null) { pendingCalls.Clear(); return; }
        double now = snap.TotalDays;
        foreach (var (seat, id) in pendingCalls.ToList())
        {
            pendingCalls.Remove((seat, id));
            if (state.NewsItems.TryGetValue(id, out var n)) Weigh(seat, n, alive, now);
        }
        // Musters: arrival, the end of the matter.
        foreach (var m in state.Musters.Where(m => !m.Done))
        {
            m.Men.RemoveAll(id => !state.Knights.ContainsKey(id));
            var there = alive.Where(k => m.Men.Contains(k.EntityId) && k.Pos.HorizontalDistanceTo(m.Target) < 20).ToList();
            if (m.ArrivedDays < 0 && there.Count > 0) { m.ArrivedDays = now; D.Note($"The men of {SeatName(m.Seat)} reach the {m.Group}'s ground."); }
            bool enemyNear = snap.Sightings.Any(s => s.GroupKey == m.Group && s.Stance != Stance.Tolerated && s.Pos.HorizontalDistanceTo(m.Target) < 48);
            if (enemyNear && m.ArrivedDays >= 0) m.ArrivedDays = now; // still fighting: keep the field
            int wins = state.Intel.TryGetValue(m.Group, out var intel) ? intel.TimesWeBeatThem : 0;
            string? end = m.Men.Count == 0 ? "none of them came back"
                : ThreatKind(m.Group) == "creatures" && SmallGroup(m.Group) ? "it was only a small beast; those on hand will deal with it"
                : m.ArrivedDays >= 0 && !enemyNear && now - m.ArrivedDays > (ThreatKind(m.Group) == "creatures" ? 0.04 : 0.25) ? (wins > m.WinsBefore ? "the enemy is beaten" : "the enemy is gone from there")
                : now - m.DepartDays > CallSettings.FieldDays ? "they turned for home, the enemy not found" : null;
            if (end == null) continue;
            m.Done = true; m.Outcome = end;
            D.Note($"The muster of {SeatName(m.Seat)} against the {m.Group} is over: {end}.");
            // The asker remembers who came.
            if (m.RequesterId is long r && state.Knights.ContainsKey(r) && m.LeaderId is long lead && state.Knights.ContainsKey(lead) && r != lead)
                Social.Bond(state.Knights, r, lead, end == "the enemy is beaten" ? 12 : 6);
        }
        state.Musters.RemoveAll(m => m.Done && now - m.DepartDays > 30);
    }

    private void Weigh(string seat, NewsItem n, List<KnightState> alive, double now)
    {
        string group = n.Group;
        V3 at = n.Pos;
        int count = KnownAt(seat).TryGetValue(n.Id, out var h) ? h.Count : n.Count;
        V3? seatC = SeatCenter(seat);
        if (seatC is not V3 sc) return;
        bool summoned = n.Kind == "summons";
        // An enemy seen far from this seat is someone else's business, unless he was asked.
        if (!summoned && sc.HorizontalDistanceTo(at) > (seat == Motherhouse ? CallSettings.MotherhouseMarch : CallSettings.FiefMarch)) return;
        if (now - n.SeenDays > 1.5) return; // stale
        // A fox or a raccoon is cut down by whoever meets it; nobody calls the banners for one (local 0.8.19: the
        // whole Order spent nine minutes "answering the call" against a fox). Wild creatures earn a call when they
        // come as a pack, have raided us, or have taught us to fear them.
        if (!summoned && ThreatKind(group) == "creatures")
        {
            var intel = state.Intel.TryGetValue(group, out var iv) ? iv : null;
            if (count < 3 && (intel?.RaidsOnUs ?? 0) == 0 && D.ThreatOf(group) <= 1.5) return;
            // Small beasts (fox, raccoon, piglet) never call the banners, even after a killing: those on hand deal with
            // them (bench08108: open calls against a fox x17 and a piglet x18 kept 129 of 140 in Fight and the camp stopped).
            if (SmallGroup(group) && count < 4) return;
        }
        // Already answered by this seat, or men already on their way there.
        if (state.Musters.Any(m => !m.Done && m.Group == group && m.Target.HorizontalDistanceTo(at) < 60 && (m.Seat == seat || !summoned && m.Men.Count >= 3))) return;
        if (state.Bands.Any(b => b.IsRealm && b.GroupKey == group) && !summoned) return; // a realm at war is the council's business
        var holder = HolderOf(seat);
        if (holder == null || !state.Knights.ContainsKey(holder.EntityId)) return;
        var asker = state.Knights.TryGetValue(n.SeenBy, out var ak) ? ak : null;
        double strength = ThreatStrength(group, count);
        double need = strength * CallSettings.Margin;
        var (garrison, levies, knights) = ForcesOf(seat, alive);
        double S(IEnumerable<KnightState> ks) => ks.Sum(BattleCommander.KnightStrength);
        double spare = S(garrison) + S(levies) + S(knights);
        // A beast that keeps a lair (a dragon) is not fought unless we can surely kill it: one wounded and let live
        // follows its attackers home and burns it (wyrmbond 0.5.15, Bill).
        if (thinkSnap?.Sightings.Any(x => x.GroupKey == group && x.Lair != null) == true && spare < strength * 3)
        {
            if (!quietBeast.Contains(group)) { quietBeast.Add(group); D.Note($"The {group} is too great for us. Nobody is to strike it: a wounded beast comes back for its hunters' home."); }
            return;
        }
        double w = Willingness(holder, asker, seat, group, at, strength, spare);
        if (n.Kind == "killing") w += 0.35; // they have killed our people: few lords sit on that
        string who = asker != null && asker.EntityId != holder.EntityId ? asker.Name : "his own men";
        double roll = rng.NextDouble();
        if (roll > w + 0.15)
        {
            // Refused.
            D.Note($"{holder.Styled} will not send men against the {group} at {(int)sc.HorizontalDistanceTo(at)} blocks{(asker != null && asker.EntityId != holder.EntityId ? " at the call of " + asker.Name : "")}.");
            if (asker != null && asker.EntityId != holder.EntityId)
            {
                Social.Bond(state.Knights, asker.EntityId, holder.EntityId, -15);
                if (asker.EntityId == state.GrandMasterId) { NoteDeed(holder, "cowardice", 0.4, null, null, now); D.Note($"The Grand Master marks that {holder.Styled} did not answer his summons."); }
            }
            return;
        }
        bool grudging = w < 0.45;
        double delay = rng.NextDouble() * Math.Max(0, 1 - w) * 0.5 * (grudging ? 2 : 1);
        // Size the answer: the least that will do, from the castle guard up to the knights.
        var sent = new List<KnightState>(); string force;
        double want = need * (grudging ? 0.4 : 1);
        IEnumerable<KnightState> Take(List<KnightState> pool) { foreach (var k in pool.OrderByDescending(BattleCommander.KnightStrength)) { if (S(sent) >= want) yield break; yield return k; } }
        sent.AddRange(Take(garrison).ToList());
        force = "garrison";
        if (S(sent) < want && seat == Motherhouse && knights.Count > 0) { sent.AddRange(Take(knights).ToList()); force = "knights"; }
        if (S(sent) < want && levies.Count > 0) { sent.AddRange(Take(levies).ToList()); force = force == "knights" ? "knights and levies" : "levies"; }
        // Keep two at home if he can.
        if (garrison.Count + levies.Count + knights.Count - sent.Count < 2 && sent.Count > 2 && sc.HorizontalDistanceTo(at) > 40) sent = sent.Take(sent.Count - 1).ToList();
        if (sent.Count > 0)
        {
            var lead = sent.Select(k => state.Knights[k.EntityId]).OrderByDescending(p => p.Estate.Rank() * 10 + p.Renown).First();
            var m = new Muster
            {
                Id = ++state.LastMusterId, Seat = seat, Group = group, Target = at, Force = force, Men = sent.Select(k => k.EntityId).ToList(), LeaderId = lead.EntityId,
                RequesterId = asker?.EntityId, CalledDays = now, DepartDays = now + delay, WinsBefore = state.Intel.TryGetValue(group, out var i) ? i.TimesWeBeatThem : 0
            };
            state.Musters.Add(m);
            string how = grudging ? (S(sent) < need * 0.6 ? "sends a few men, grudgingly" : "sends men, in his own time") : delay > 0.15 ? "sends men, late" : "sends men at once";
            D.Note($"{holder.Styled} {how}: {sent.Count} ({force}) under {lead.Styled} against {count} of the {group}{(asker != null && asker.EntityId != holder.EntityId ? ", at the call of " + asker.Name : "")}.");
            if (asker != null && asker.EntityId != holder.EntityId && grudging) Social.Bond(state.Knights, asker.EntityId, holder.EntityId, -5);
        }
        // Not enough: write for help (the letter goes by rider or bird, like any news).
        if (S(sent) < need && !grudging)
        {
            var to = new List<string>();
            if (seat != Motherhouse) to.Add(Motherhouse);
            foreach (var f in state.Fiefs.Where(f => f.Name != seat && f.Center.Center.HorizontalDistanceTo(at) < CallSettings.BannerReach && f.LordId != null)
                         .OrderBy(f => f.Center.Center.HorizontalDistanceTo(at)).Take(seat == Motherhouse ? 4 : 1))
                to.Add(f.Name);
            foreach (var t in to)
            {
                if (state.NewsItems.Values.Any(x => x.Kind == "summons" && x.Place == t && x.Group == group && now - x.SeenDays < 1)) continue;
                var s = new NewsItem { Id = ++state.LastNewsId, Kind = "summons", Place = t, Group = group, Pos = at, Count = count, SeenDays = now, SeenBy = holder.EntityId };
                state.NewsItems[s.Id] = s;
                ApplyAtSeat(seat, s, new Heard { Id = s.Id, Pos = at, Count = count, HeardDays = now, Seen = now }, now);
                if (!NewsSettings.Enabled) ApplyAtSeat(t, s, new Heard { Id = s.Id, Pos = at, Count = count, HeardDays = now, Seen = now }, now);
            }
            if (to.Count > 0) D.Note($"{holder.Styled} calls for help against the {group}: word goes to {string.Join(", ", to.Select(SeatName))}.");
        }
    }

    /// <summary>The men of a muster ride out (once their lord lets them go) and hold the ground until it is over.</summary>
    private void PlanMusters(double now, List<Job> jobs)
    {
        foreach (var m in state.Musters.Where(m => !m.Done && now >= m.DepartDays))
        {
            var muster = m;
            foreach (var id in m.Men)
            {
                long me = id;
                jobs.Add(new Job { Label = $"Answer the call vs {m.Group} #{m.Id}", Priority = 7.8, Slots = 1, PracticeKey = "patrol",
                    CanDo = k => k.EntityId == me,
                    Make = k => k.Pos.HorizontalDistanceTo(muster.Target) > 15
                        ? new Order { Kind = OrderKind.MoveTo, Target = muster.Target, Mounted = true, Priority = 7, Reason = $"answer the call against the {muster.Group}" }
                        : new Order { Kind = OrderKind.Patrol, Target = muster.Target, Waypoints = Ring(muster.Target, 14, 5), Priority = 7, Reason = $"hold the ground against the {muster.Group}" } });
            }
        }
    }

    /// <summary>The Rangers keep watch on each fief's march too: they are the eyes that start every call.</summary>
    private void PlanMarchWatch(double now, List<KnightState> alive, List<Job> jobs)
    {
        if (state.Fiefs.Count == 0) return;
        var f = state.Fiefs[(int)(now * 2) % state.Fiefs.Count];
        var c = f.Center.Center;
        jobs.Add(new Job { Label = $"Rangers: watch the march of {f.Name}", Priority = 3.2, Slots = 1, PracticeKey = "scout",
            CanDo = k => state.Knights.TryGetValue(k.EntityId, out var p) && p.Ranger,
            Affinity = t => 0.5 + t.Curiosity * 0.4 + t.Discipline * 0.2,
            Make = _ => new Order { Kind = OrderKind.Patrol, Target = c, Waypoints = Ring(c, 60, 6), Reason = $"watch the march of {f.Name}" } });
    }
}

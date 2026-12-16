using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Learning;
using HolyOrder.Core.Strategy;

namespace HolyOrder.Core.Tactics;

/// <summary>Command and control state of one battle: who commands, who can hear him, what each man last heard.</summary>
public sealed class CommandState
{
    public long? CommanderId { get; set; }
    /// <summary>The commander was reported dead this tick.</summary>
    public bool CommanderDied { get; set; }
    public string CommanderName { get; set; } = "";
    /// <summary>After the commander falls, nobody gives orders until this time (men act on their last orders).</summary>
    public double LeaderlessUntil { get; set; }
    public int CommandersLost { get; set; }
    /// <summary>The orders the commander wanted, newest first: an order relayed through n knights is n seconds old.</summary>
    public List<Dictionary<long, Order>> Issued { get; } = new();
    public Dictionary<long, Order> LastHeard { get; } = new();
    public Dictionary<long, double> LastHeardAt { get; } = new();
    /// <summary>Hops from the commander for each man this tick (0 = hears him directly, -1 = out of touch).</summary>
    public Dictionary<long, int> Hops { get; } = new();
    public double LastReview { get; set; }
    public int PlanChanges { get; set; }
    public Dictionary<string, double> LastShout { get; } = new();
    /// <summary>"X is down! I have command": called out by the successor once the leaderless moment is over.</summary>
    public string? PendingSuccessionCall { get; set; }
}

/// <summary>
/// The commander is a man on the field, not a voice from the sky. He is the marshal if the marshal is there (else the
/// Grand Master, else the senior knight); he stands behind the line where he can see it; his orders carry as far as a
/// shout (VoiceRange), and further only when a knight within earshot passes them on, a second late per relay. Men who
/// can't hear him keep their last orders for a while, then fight whoever is closest or rally on him. If he falls,
/// there is a moment with no orders at all, the next senior man takes over, and the host's nerve suffers.
/// </summary>
public sealed partial class BattleCommander
{
    public const double VoiceRange = 20;
    public const double LastOrdersSeconds = 15;
    public const double LeaderlessSeconds = 4;
    public const double ReviewSeconds = 8;

    private IReadOnlyDictionary<long, KnightProfile> tickProfiles = new Dictionary<long, KnightProfile>();

    /// <summary>The lance a man stands with: his lord's id, or his own if he is a lord or sworn to no one.</summary>
    public static long LanceOf(long id, IReadOnlyDictionary<long, KnightProfile> profiles) =>
        profiles.GetValueOrDefault(id)?.ServesKnightId is long lord && profiles.ContainsKey(lord) ? lord : id;

    /// <summary>What the commander shouted this tick (speaker id, words). The Grand Master hands these to the mod.</summary>
    public List<(long Speaker, string Text)> Shouts { get; } = new();

    private static double Seniority(KnightProfile? p, long id, long? grandMasterId) =>
        p == null ? 0 :
        (p.Office == Office.Marshal ? 1000 : 0) + (id == grandMasterId ? 800 : 0)
        + p.Estate switch { Estate.Noble => 300, Estate.Knight => 200, Estate.Sergeant => 80, Estate.Squire => 50, Estate.ManAtArms => 20, _ => 0 }
        + p.BattlesSurvived * 5 + p.Kills;

    /// <summary>Who passes orders on: knights, nobles and sergeants.</summary>
    private static bool IsOfficer(KnightProfile? p) => p != null && p.Estate is Estate.Knight or Estate.Noble or Estate.Sergeant;

    /// <summary>A man follows his own lord's banner further than he can hear a stranger's shout.</summary>
    public const double BannerRange = 2 * VoiceRange;

    private void Shout(Battle b, long speaker, string key, string text, double now, double every = 8)
    {
        if (now < b.Command.LeaderlessUntil) return; // nobody is giving orders yet
        if (b.Command.LastShout.TryGetValue(key, out var at) && now - at < every) return;
        b.Command.LastShout[key] = now;
        Shouts.Add((speaker, text));
    }

    /// <summary>Pick (or replace) the commander. Returns his state, or null if no one is left.</summary>
    private KnightState? EnsureCommander(Battle b, List<KnightState> fighters, IEnumerable<KnightState> alive,
        IReadOnlyDictionary<long, KnightProfile> profiles, long? grandMasterId, Doctrine doctrine, double now)
    {
        var c = b.Command;
        var current = c.CommanderId is long cid ? fighters.FirstOrDefault(f => f.EntityId == cid) : null;
        if (current != null) return current;
        // Still alive and still near the fight, though not among this moment's responders: he keeps command (bench0898:
        // a sergeant and a squire handed it back and forth twelve times as each dropped in and out of the responders).
        if (!c.CommanderDied && c.CommanderId is long cid2 && alive.FirstOrDefault(k => k.EntityId == cid2 && k.Alive) is { } near
            && (near.Pos.HorizontalDistanceTo(b.Anchor) < 60 || fighters.Count > 0 && fighters.Min(f => f.Pos.HorizontalDistanceTo(near.Pos)) < 40))
            return near;
        // He fell only if he is dead. A commander who is alive but has left the field (gone off after a straggler,
        // or the fight moved away from him) hands over without the leaderless pause.
        bool fell = c.CommanderId is long gone && (c.CommanderDied || !alive.Any(k => k.EntityId == gone && k.Alive));
        c.CommanderDied = false;
        bool handover = c.CommanderId != null && !fell;
        var next = fighters.OrderByDescending(f => Seniority(profiles.GetValueOrDefault(f.EntityId), f.EntityId, grandMasterId)).FirstOrDefault();
        if (next == null) return null;
        string name = profiles.GetValueOrDefault(next.EntityId)?.Styled ?? "a brother";
        if (fell)
        {
            c.CommandersLost++;
            c.LeaderlessUntil = now + LeaderlessSeconds;
            doctrine.Note($"{c.CommanderName} fell; for a moment the host had no voice. {name} took command.");
            c.PendingSuccessionCall = $"{c.CommanderName} is down! I have command. On me!";
        }
        else if (handover)
        {
            doctrine.Note($"{c.CommanderName} was away from the fight; {name} took command.");
            Shout(b, next.EntityId, "take-command", "I have the line! Form on me!", now, 0);
        }
        else Shout(b, next.EntityId, "take-command", "To me, brothers! Form on me!", now, 0);
        c.CommanderId = next.EntityId;
        c.CommanderName = name;
        return next;
    }

    /// <summary>The successor speaks up once the moment without a voice is over.</summary>
    private void CallSuccession(Battle b, KnightState commander, double now)
    {
        var c = b.Command;
        if (c.PendingSuccessionCall == null || now < c.LeaderlessUntil) return;
        Shout(b, commander.EntityId, "succession", c.PendingSuccessionCall, now, 0);
        c.PendingSuccessionCall = null;
    }

    /// <summary>
    /// Who hears the commander, and through how many relays. Knights, nobles and sergeants relay orders. A man of a
    /// lance whose lord is in touch follows his lord's banner from further off (BannerRange), as if his lord had relayed it.
    /// </summary>
    private static void ComputeReach(Battle b, KnightState commander, List<KnightState> fighters, IReadOnlyDictionary<long, KnightProfile> profiles, double now)
    {
        var c = b.Command;
        c.Hops.Clear();
        foreach (var f in fighters) c.Hops[f.EntityId] = -1;
        if (now < c.LeaderlessUntil) return;
        var relays = new List<(KnightState K, int Hops)> { (commander, 0) };
        c.Hops[commander.EntityId] = 0;
        for (int i = 0; i < relays.Count; i++)
        {
            var (r, h) = relays[i];
            foreach (var f in fighters)
            {
                if (c.Hops[f.EntityId] >= 0 || f.Pos.HorizontalDistanceTo(r.Pos) > VoiceRange) continue;
                c.Hops[f.EntityId] = h;
                if (IsOfficer(profiles.GetValueOrDefault(f.EntityId))) relays.Add((f, h + 1));
            }
            if (!IsOfficer(profiles.GetValueOrDefault(r.EntityId))) continue;
            foreach (var f in fighters)
            {
                if (c.Hops[f.EntityId] >= 0 || profiles.GetValueOrDefault(f.EntityId)?.ServesKnightId != r.EntityId) continue;
                if (f.Pos.HorizontalDistanceTo(r.Pos) > BannerRange) continue;
                c.Hops[f.EntityId] = h; // he hears what his lord heard, passed on by his lord
            }
        }
    }

    /// <summary>
    /// Turn what the commander wants into what each man actually does: the commander goes to his post, orders
    /// travel by voice and relay, and men out of touch use their last orders or their own judgement.
    /// </summary>
    private Dictionary<long, Order> Deliver(Battle b, Dictionary<long, Order> wanted, KnightState commander, List<KnightState> fighters,
        List<Sighting> hostiles, double now)
    {
        var c = b.Command;
        c.Issued.Insert(0, wanted);
        if (c.Issued.Count > 5) c.Issued.RemoveAt(c.Issued.Count - 1);

        // The commander's own place: behind the centre where he can see the line, unless he leads a wedge from
        // the front or there are too few men for a separate post. He still defends himself.
        if (wanted.TryGetValue(commander.EntityId, out var own) && b.Plan != BattlePlan.WedgeCharge && fighters.Count >= 4
            && own.Combat?.Stance is CombatStance.HoldSlot or CombatStance.Shoot or CombatStance.Engage or CombatStance.Reload
            && !hostiles.Any(s => s.Pos.HorizontalDistanceTo(commander.Pos) < 3))
        {
            double depth = Math.Max(2, Math.Ceiling(fighters.Count / 6.0)) * FormationGeometry.Spacing + 3;
            wanted[commander.EntityId] = Make(b, CombatStance.HoldSlot, commander, null, null, new V3(0, 0, -depth), "commanding from behind the line");
        }

        var result = new Dictionary<long, Order>();
        foreach (var f in fighters)
        {
            int hops = c.Hops.TryGetValue(f.EntityId, out var h) ? h : -1;
            Order? heard = null;
            if (hops >= 0)
                for (int age = Math.Min(hops, c.Issued.Count - 1); age < c.Issued.Count && heard == null; age++)
                    c.Issued[age].TryGetValue(f.EntityId, out heard);
            if (heard != null)
            {
                c.LastHeard[f.EntityId] = heard;
                c.LastHeardAt[f.EntityId] = now;
                result[f.EntityId] = heard;
                continue;
            }
            result[f.EntityId] = OwnJudgement(b, f, commander, hostiles, now, BannerOf(f, fighters, commander));
        }
        return result;
    }

    /// <summary>
    /// The banner a man out of touch rallies on (chain of command; bench0894: five lords dead, and their men went on
    /// "rallying on my lord's banner" with no lord, or walked across the field to a far commander). His own lord if he
    /// is still on the field; else the senior man left of his lord's lance; else the nearest officer (knight, noble,
    /// sergeant) within earshot; else the commander. The senior man of a fallen lord's lance takes up its banner.
    /// </summary>
    private KnightState? BannerOf(KnightState f, List<KnightState> fighters, KnightState commander)
    {
        var p = tickProfiles.GetValueOrDefault(f.EntityId);
        if (p?.ServesKnightId is long lid)
        {
            if (fighters.FirstOrDefault(x => x.EntityId == lid) is { } lord) return lord;
            var heir = fighters.Where(x => x.EntityId == f.EntityId || tickProfiles.GetValueOrDefault(x.EntityId)?.ServesKnightId == lid)
                .OrderByDescending(x => Seniority(tickProfiles.GetValueOrDefault(x.EntityId), x.EntityId, null)).ThenBy(x => x.EntityId).First();
            if (heir.EntityId != f.EntityId) return heir; // the lance's senior man has its banner; he himself looks to an officer
        }
        var officer = fighters.Where(x => x.EntityId != f.EntityId && IsOfficer(tickProfiles.GetValueOrDefault(x.EntityId)) && x.Pos.HorizontalDistanceTo(f.Pos) < VoiceRange * 1.5)
            .OrderBy(x => x.Pos.HorizontalDistanceTo(f.Pos)).FirstOrDefault();
        return officer;
    }

    /// <summary>Out of touch: keep the last order for a while (fight back if struck at), then fight the nearest or rally on his own lord (else the commander).</summary>
    private Order OwnJudgement(Battle b, KnightState f, KnightState commander, List<Sighting> hostiles, double now, KnightState? lord = null)
    {
        var c = b.Command;
        var nearest = hostiles.OrderBy(s => s.Pos.HorizontalDistanceTo(f.Pos)).FirstOrDefault();
        double d = nearest?.Pos.HorizontalDistanceTo(f.Pos) ?? 999;
        // The fight is being given up, or he is badly hurt with something bigger than he is on him: he runs, his own way.
        bool big = nearest != null && nearest.MaxHealth > Math.Max(1, f.MaxHealth) * 1.5;
        // bench08109: 3 lords killed by bears on "hurt, he runs from it" at ~3 hp: at 0.4 it was too late. Now 0.65.
        // bench0894: the Grand Master, hurt and holding a pickaxe, went "engaging the nearest" bear. Nobody without a weapon
        // walks up to a big beast; anyone badly hurt gets away from one.
        // Armed and the big beast already on him (within 3, after him): running gives it his back (bench08166: a lord with
        // a falx killed "running from it" by a bear). He fights for his life.
        if (nearest != null && big && d < 3 && f.Weapon.Class != WeaponClass.None && nearest.TargetingEntityId == f.EntityId)
            return Make(b, CombatStance.Engage, f, nearest.EntityId, null, V3.Zero, "no orders: it is on him, no outrunning it: fighting for his life");
        if (nearest != null && d < 15 && (b.Avoiding || big && (f.HealthFraction < 0.65 || f.Weapon.Class == WeaponClass.None)))
        {
            var away = (f.Pos - nearest.Pos).HorizontalNormalized();
            if (double.IsNaN(away.X) || away.HorizontalLength < 0.5) away = b.Facing * -1;
            var to = f.Pos + away * 40;
            return Make(b, CombatStance.FallBack, f, null, to, V3.Zero, b.Avoiding ? "no orders: everyone is falling back, so does he" : "no orders: hurt, he runs from it");
        }
        if (nearest != null && d < 4)
            return Make(b, f.Weapon.CanShoot && d > 2 ? CombatStance.Shoot : CombatStance.Engage, f, nearest.EntityId, null, V3.Zero, "no orders: fighting for my life");
        // Badly hurt or bare-handed, a beast within 15: not back into the line on his last orders (testkit08172: Squire
        // Raymond, bare-handed at 0.9 hp, put back on "hold the line" and killed by a wolf). He gives ground toward his
        // commander, striking as it comes on (a wolf outruns a man), or 30 away from it if he is the commander.
        if (nearest != null && d < 15 && (f.HealthFraction < 0.35 || f.Weapon.Class == WeaponClass.None))
        {
            V3 to;
            if (commander.EntityId != f.EntityId && commander.Pos.HorizontalDistanceTo(f.Pos) > 4) to = commander.Pos;
            else
            {
                var aw = (f.Pos - nearest.Pos).HorizontalNormalized();
                if (double.IsNaN(aw.X) || aw.HorizontalLength < 0.5) aw = b.Facing * -1;
                to = f.Pos + aw * 30;
            }
            return Make(b, CombatStance.Engage, f, nearest.EntityId, to, V3.Zero, f.Weapon.Class == WeaponClass.None ? "no orders, bare-handed: he gives ground to his commander" : "no orders, badly hurt: he gives ground to his commander");
        }
        if (c.LastHeard.TryGetValue(f.EntityId, out var last) && now - c.LastHeardAt.GetValueOrDefault(f.EntityId) < LastOrdersSeconds)
            return last;
        if (nearest != null && d < 10)
            return Make(b, f.Weapon.CanShoot ? CombatStance.Shoot : CombatStance.Engage, f, nearest.EntityId, null, V3.Zero, "no orders: engaging the nearest");
        if (lord != null)
        {
            bool own = tickProfiles.GetValueOrDefault(f.EntityId)?.ServesKnightId == lord.EntityId;
            bool lanceHeir = !own && tickProfiles.GetValueOrDefault(lord.EntityId)?.ServesKnightId is long ll && ll == tickProfiles.GetValueOrDefault(f.EntityId)?.ServesKnightId;
            string whose = own ? "my lord's banner" : lanceHeir ? $"{tickProfiles.GetValueOrDefault(lord.EntityId)?.FirstName ?? "the senior man"}, who {(tickProfiles.GetValueOrDefault(f.EntityId)?.ServesKnightId is long myLord && tickProfiles.ContainsKey(myLord) ? "carries our banner while our lord is off the field" : "has taken up our fallen lord's banner")}" : $"the nearest officer, {tickProfiles.GetValueOrDefault(lord.EntityId)?.FirstName ?? "a brother"}";
            return Make(b, CombatStance.FallBack, f, null, lord.Pos, V3.Zero, "out of touch: rallying on " + whose);
        }
        return Make(b, CombatStance.FallBack, f, null, commander.Pos, V3.Zero, "out of touch: rallying on the commander");
    }

    /// <summary>
    /// The commander watches the fight and changes the plan when it stops fitting: the horse is gone, the odds
    /// collapsed, the guns are silent, or the enemy is breaking. Never more often than every ReviewSeconds.
    /// </summary>
    private void Review(Battle b, KnightState commander, List<KnightState> fighters, double ratio, ArmsMix mix, bool nearHome, bool haveKeep,
        Doctrine doctrine, V3 enemyCentre, V3? gatePos, double now)
    {
        var c = b.Command;
        if (b.Avoiding || now - c.LastReview < ReviewSeconds || now < c.LeaderlessUntil) return;
        c.LastReview = now;
        var fit = Doctrine.Candidates(ratio, mix, nearHome, haveKeep).ToList();
        bool aggressive = b.Plan is BattlePlan.WedgeCharge or BattlePlan.LineAdvance or BattlePlan.FixAndFlank or BattlePlan.CavalryCharge;
        string? why = null;
        if (!fit.Contains(b.Plan)) why = $"we can no longer field a {b.Plan}";
        else if (aggressive && ratio < b.StartRatio * 0.6 && ratio < 1) why = "the odds have turned against us";
        else if (!aggressive && ratio > Math.Max(1.6, b.StartRatio * 1.5) && fit.Contains(BattlePlan.LineAdvance)) why = "they are breaking";
        if (why == null) return;
        var old = b.Plan;
        var choices = fit.Where(p => p != old).ToList();
        if (why == "they are breaking") b.Plan = fit.Contains(BattlePlan.CavalryCharge) ? BattlePlan.CavalryCharge : BattlePlan.LineAdvance;
        else if (why == "the odds have turned against us")
            b.Plan = choices.Contains(BattlePlan.FallBackToKeep) ? BattlePlan.FallBackToKeep : choices.Contains(BattlePlan.Schiltron) ? BattlePlan.Schiltron : BattlePlan.LineHold;
        else b.Plan = doctrine.ChoosePlan(rng, b.ContextKey, ratio, mix, nearHome, haveKeep);
        if (b.Plan == old) return;
        b.Formation = FormationFor(b.Plan);
        if (b.Plan == BattlePlan.FallBackToKeep && gatePos is V3 g) b.Anchor = g;
        b.FlankGroup.Clear();
        c.PlanChanges++;
        doctrine.Note($"{c.CommanderName} changed the plan from {old} to {b.Plan}: {why}.");
        Shout(b, commander.EntityId, "plan", PlanCall(b.Plan), now, 0);
    }

    private static string PlanCall(BattlePlan p) => p switch
    {
        BattlePlan.LineHold => "Shields! Hold the line!",
        BattlePlan.LineAdvance => "Forward, in line! Keep your ranks!",
        BattlePlan.WedgeCharge => "Wedge! On me, we break them!",
        BattlePlan.FixAndFlank => "Hold them here! Flankers, round the side!",
        BattlePlan.Schiltron => "Close up! Spears out, form the ring!",
        BattlePlan.SkirmishKite => "Bows! Loose and give ground!",
        BattlePlan.FallBackToKeep => "Back to the gate! Hold the gate!",
        BattlePlan.CombinedArms => "Foot hold, archers loose, horse to the wing!",
        BattlePlan.CavalryCharge => "Horse, form up! Charge on my word!",
        BattlePlan.PikeAndShot => "Pikes forward! Shot, make ready, by ranks!",
        _ => "Hold!"
    };

    /// <summary>The calls that go with what the men are doing this tick: volleys, charges, rallies, retreat.</summary>
    private void Calls(Battle b, KnightState commander, Dictionary<long, Order> orders, double now)
    {
        var stances = orders.Values.Select(o => o.Combat?.Stance).ToList();
        if (stances.Contains(CombatStance.Charge)) Shout(b, commander.EntityId, "charge", "Horse, CHARGE! God wills it!", now);
        else if (stances.Contains(CombatStance.Rally)) Shout(b, commander.EntityId, "rally", "Horse, rally on the wing!", now);
        if (orders.Values.Any(o => o.Reason == "front rank, give fire!")) Shout(b, commander.EntityId, "volley", "Front rank... GIVE FIRE!", now, 4);
        else if (stances.Contains(CombatStance.Shoot)) Shout(b, commander.EntityId, "loose", "Archers, loose!", now, 10);
        if (orders.Values.Count(o => o.Reason == "retreat!") > orders.Count / 2) Shout(b, commander.EntityId, "retreat", "Fall back! Fall back to the walls!", now, 20);
    }
}

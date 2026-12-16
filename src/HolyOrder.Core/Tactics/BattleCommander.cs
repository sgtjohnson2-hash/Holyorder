using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Learning;
using HolyOrder.Core.Strategy;

namespace HolyOrder.Core.Tactics;

/// <summary>State of one ongoing engagement.</summary>
public sealed class Battle
{
    public string Id { get; } = Guid.NewGuid().ToString("N")[..6];
    public string EnemyGroup { get; set; } = "";
    public string ContextKey { get; set; } = "";
    public BattlePlan Plan { get; set; }
    public Formation Formation { get; set; }
    public V3 Anchor { get; set; }
    public V3 Facing { get; set; }
    public bool WeInitiated { get; set; }
    public bool NearHome { get; set; }
    public bool Avoiding { get; set; }
    /// <summary>The fight went so badly that we broke it off: no turning back to it this battle, and every man makes off his own way.</summary>
    public bool Broken { get; set; }
    /// <summary>A beast fight that dragged on with nothing killed: the line stands down and goes back to work; only those
    /// it goes for fight it (bench08111: one warboar kept up to 132 of 144 in Fight for 50 min, never killed, never gone).</summary>
    public bool StoodDown { get; set; }
    public double StartSeconds { get; set; }
    public double StartRatio { get; set; }
    public double StartDays { get; set; }
    public double LastContactSeconds { get; set; }
    public double PredictedDamageTaken { get; set; }
    public double DamageTaken { get; set; }
    public double DamageDealt { get; set; }
    public HashSet<long> OurFighters { get; } = new();
    public HashSet<long> EnemiesSeen { get; } = new();
    public int OurDeaths { get; set; }
    public int EnemyDeaths { get; set; }
    /// <summary>Real seconds of the last enemy killed (0 = none yet).</summary>
    public double LastEnemyDeathSeconds { get; set; }
    public HashSet<long> RotatedToRear { get; } = new();
    public HashSet<long> FlankGroup { get; } = new();
    /// <summary>Cavalry cycle per rider: waiting on the wing, charging, or rallying back to re-form.</summary>
    public Dictionary<long, (CombatStance Phase, double Since)> Horse { get; } = new();
    /// <summary>Which rank of gunners fires next (pike and shot countermarch).</summary>
    public int VolleyRank { get; set; }
    public double LastVolleySeconds { get; set; }
    public ArmsMix Mix { get; set; }
    public CommandState Command { get; } = new();
}

/// <summary>Arm of service, from what the knight carries and whether he is mounted.</summary>
public enum ServiceArm { Foot, Pike, Archer, Shot, Horse, HorseArcher }

/// <summary>
/// The marshal. Turns sightings into a battle decision (fight, hold, avoid), picks a plan from doctrine,
/// keeps the formation, assigns targets, rotates the wounded, and reports the outcome to the doctrine at the end.
/// Everything here is decision making; strikes and shots are executed by the game's normal rules.
/// </summary>
public sealed partial class BattleCommander
{
    public const double DetectRadius = 40;
    public const double BattleEndQuietSeconds = 12;
    /// <summary>Real seconds a fight with beasts may go on with none of them killed before the men stand down.</summary>
    public double BeastStalemateSeconds { get; set; } = 180;
    /// <summary>Real seconds a wild (not hated) beast may stand in view doing nothing before the men stand down.</summary>
    public double StandDownSeconds { get; set; } = 60;
    private readonly Dictionary<long, double> firstSeen = new(), lastThreat = new();
    private readonly HashSet<long> watched = new();

    private readonly Rng rng;
    public Battle? Current { get; private set; }

    public BattleCommander(Rng rng) { this.rng = rng; }

    public static double KnightStrength(KnightState k)
    {
        double hp = Math.Max(0.5, k.Health) * (1 + 0.6 * k.ArmorCoverage + (k.HasShield ? 0.25 : 0));
        var w = k.Weapon.CanShoot ? k.Weapon : (k.Sidearm ?? k.Weapon);
        // A mounted man is worth more: speed to choose where to strike, and the mount's own body between him and harm.
        // The bonus is a judgement for planning only; in the fight the game's own rules decide every blow.
        return hp * Math.Max(0.5, w.Dps) * (k.IsMounted ? 1.4 : 1.0);
    }

    public static ServiceArm ArmOf(KnightState k)
    {
        if (k.IsMounted) return k.Weapon.CanShoot ? ServiceArm.HorseArcher : ServiceArm.Horse;
        if (k.Weapon.Class == WeaponClass.Firearm && k.Weapon.CanShoot) return ServiceArm.Shot;
        if (k.Weapon.CanShoot) return ServiceArm.Archer;
        if (k.Weapon.Class == WeaponClass.Polearm) return ServiceArm.Pike;
        return ServiceArm.Foot;
    }

    public static ArmsMix MixOf(IReadOnlyCollection<KnightState> fighters)
    {
        if (fighters.Count == 0) return default;
        double n = fighters.Count;
        var arms = fighters.Select(ArmOf).ToList();
        return new ArmsMix(
            arms.Count(a => a is ServiceArm.Archer or ServiceArm.Shot or ServiceArm.HorseArcher) / n,
            arms.Count(a => a is ServiceArm.Horse or ServiceArm.HorseArcher) / n,
            arms.Count(a => a == ServiceArm.Shot) / n,
            fighters.Count)
        {
            FootShare = arms.Count(a => a is ServiceArm.Foot or ServiceArm.Pike) / n,
            PikeShare = arms.Count(a => a == ServiceArm.Pike) / n,
            Armour = fighters.Average(k => k.ArmorCoverage),
            Shields = fighters.Count(k => k.HasShield) / n
        };
    }

    private static string ArmsTag(ArmsMix m) => m.FirearmShare >= 0.25 ? "shot" : m.CavalryShare >= 0.15 ? "horse" : "foot";

    public static double EnemyStrength(Sighting s, Doctrine d)
    {
        double dps = Math.Max(0.5, s.WeaponDamage) / (s.WeaponClass == WeaponClass.Firearm ? 3.0 : 1.2);
        return Math.Max(1, s.Health) * dps * d.ThreatOf(s.GroupKey);
    }

    /// <summary>
    /// Called every think tick. Returns combat orders for the knights involved (others keep their jobs),
    /// or an empty dictionary if there is no fight.
    /// </summary>
    /// <summary>How many times the enemy's strength we send against it (the rest keep working).</summary>
    public double ResponseOvermatch { get; set; } = 2.5;
    public int MinResponders { get; set; } = 3;

    public Dictionary<long, Order> Tick(WorldSnapshot snap, IReadOnlyDictionary<long, KnightProfile> profiles,
        Doctrine doctrine, V3? home, bool haveKeep, V3? gatePos, Action<BattleOutcome> onFinished, long? grandMasterId = null,
        IReadOnlyList<V3>? beset = null)
    {
        // beset: where our own people who are no fighters (a woodcutter, a miner, a man at a reed bed) are being set
        // upon right now. A beast there is our fight too, though no fighting man stands near it (bench0881: bears and
        // wolves killed 22 serfs at their trades out of sight of the line, and nobody went).
        beset ??= Array.Empty<V3>();
        Shouts.Clear();
        tickProfiles = profiles;
        var orders = new Dictionary<long, Order>();
        var aliveKnights = snap.Knights.Where(k => k.Alive).ToList();
        V3 refPoint = home ?? (aliveKnights.Count > 0 ? Centroid(aliveKnights.Select(k => k.Pos)) : V3.Zero);

        var hostiles = snap.Sightings.Where(s => IsHostileNow(s, snap, home)).ToList();
        // Only threats near us or near home matter for a battle.
        hostiles = hostiles.Where(s => aliveKnights.Any(k => k.Pos.HorizontalDistanceTo(s.Pos) < DetectRadius)
                                       || (home is V3 h && h.HorizontalDistanceTo(s.Pos) < DetectRadius)
                                       || beset.Any(p => p.HorizontalDistanceTo(s.Pos) < 12)).ToList();

        // A wild beast that only stands about is watched, not fought for ever (stall0865: three bear alarms, "seen"
        // 2552 times, held 25 men in line or rallying at a shaft for twenty minutes while the camp stood still). Once
        // one has been in view StandDownSeconds without going for anyone, coming within 6 of a man or 12 of home, the
        // men stand down; the moment it does any of that it is a fight again. The hated (orcs, thralls) are never let be.
        {
            double nowS = snap.RealSeconds;
            foreach (var s in hostiles)
            {
                firstSeen.TryAdd(s.EntityId, nowS);
                bool threat = s.TargetingEntityId is long tt && aliveKnights.Any(k => k.EntityId == tt)
                              || aliveKnights.Any(k => k.Pos.DistanceTo(s.Pos) < 6)
                              || home is V3 hm && hm.HorizontalDistanceTo(s.Pos) < 12
                              || snap.DamageTaken > 0 && aliveKnights.Any(k => k.Pos.DistanceTo(s.Pos) < 10);
                if (threat) { lastThreat[s.EntityId] = nowS; watched.Remove(s.EntityId); }
            }
            bool Idle(Sighting s) => !doctrine.IsHated(s.GroupKey) && s.Stance != Stance.Suspect
                && nowS - firstSeen[s.EntityId] > StandDownSeconds
                && nowS - (lastThreat.TryGetValue(s.EntityId, out var lt) ? lt : firstSeen[s.EntityId]) > StandDownSeconds;
            int before = hostiles.Count;
            var idle = hostiles.Where(Idle).ToList();
            if (idle.Count > 0)
            {
                hostiles = hostiles.Except(idle).ToList();
                foreach (var s in idle)
                    if (watched.Add(s.EntityId)) doctrine.Note($"The {s.GroupKey} keeps its distance; the men stand down and keep an eye on it.");
            }
            if (firstSeen.Count > 500) { firstSeen.Clear(); lastThreat.Clear(); watched.Clear(); }
        }

        if (Current != null)
        {
            // Every one of ours killed at the fight counts, serfs closing up behind the line too (bench0898: 28 dead
            // to two bears at home before the break, the serfs' deaths not counted).
            foreach (var d in snap.Deaths)
                if (Current.OurFighters.Contains(d.KnightId) || d.Pos.HorizontalDistanceTo(Current.Anchor) < 40 && d.KillerGroup == Current.EnemyGroup) Current.OurDeaths++;
            // The commander's death is seen as his death (bench0898: two commanders died and only "away from the fight" handovers were logged).
            if (Current.Command.CommanderId is long cmd && snap.Deaths.Any(d => d.KnightId == cmd)) Current.Command.CommanderDied = true;
            foreach (var k in snap.Kills) if (Current.EnemiesSeen.Contains(k.VictimId)) { Current.EnemyDeaths++; Current.LastEnemyDeathSeconds = snap.RealSeconds; }
            Current.DamageTaken += snap.DamageTaken;
            Current.DamageDealt += snap.DamageDealt;
        }

        if (hostiles.Count == 0)
        {
            if (Current != null && snap.RealSeconds - Current.LastContactSeconds > BattleEndQuietSeconds)
                Finish(doctrine, aliveKnights, onFinished);
            return orders;
        }

        // Fighters: everyone except knights far away working who are not needed. Defending home pulls everyone.
        V3 enemyCentre = Centroid(hostiles.Select(s => s.Pos));
        bool nearHome = home is V3 hh && hh.HorizontalDistanceTo(enemyCentre) < DetectRadius;
        bool besetHere = beset.Any(p => p.HorizontalDistanceTo(enemyCentre) < 16);
        var fighters = aliveKnights.Where(k => nearHome || k.Pos.HorizontalDistanceTo(enemyCentre) < (besetHere ? 120 : DetectRadius * 1.5)).ToList();
        if (fighters.Count == 0) return orders;
        // Send what the fight needs, not everyone (a lone crawler drew 37 men in the 0.6.1 live test, and 30 of them
        // spent the fight "rallying" out of touch while the work stood still). The nearest go first until we overmatch
        // the enemy ResponseOvermatch times; anyone within 5 blocks of a foe, or attacked, fights regardless.
        {
            double need = Math.Max(1, hostiles.Sum(s => EnemyStrength(s, doctrine))) * ResponseOvermatch;
            var chosen = new List<KnightState>();
            double have = 0;
            // With no armed man among them, the bare-handed don't go looking for the beast; only those it is already on
            // fight back (local 0.8.28: bears killed 19 founders in the first 150 s as the whole band closed on them).
            bool anyArmed = fighters.Any(k => k.Weapon.Class != WeaponClass.None);
            // Men with only a work tool stay out of the line while men with real arms are there to hold it; they fight
            // only what is already on them, or if the armed are too few to make the odds (they make up the numbers last).
            bool Kitted(KnightState k) => k.RealWeapon && k.Weapon.Class != WeaponClass.None;
            bool anyKitted = fighters.Any(Kitted);
            // In the camp itself, though, a beast picks them off one by one if only its victim fights back (stall0859:
            // one brown bear killed six by Home). Enough bare hands together can bring it down: if all within 30 make
            // the odds, they all go at it. If they can't, nobody stands to be picked off (they withdraw, below).
            bool mob = false;
            if (!anyArmed && nearHome)
            {
                double all = fighters.Where(k => hostiles.Min(s => s.Pos.HorizontalDistanceTo(k.Pos)) < 30).Sum(KnightStrength);
                mob = Math.Sqrt(all / Math.Max(0.1, hostiles.Sum(s => EnemyStrength(s, doctrine)))) >= 1;
                if (mob) anyArmed = true;
            }
            // Armed men answer first; the empty-handed only make up the numbers (local 0.8.8: the lords stood in line bare-handed).
            foreach (var k in fighters.OrderBy(k => k.Weapon.Class == WeaponClass.None ? 2 : Kitted(k) ? 0 : 1).ThenBy(k => hostiles.Min(s => s.Pos.HorizontalDistanceTo(k.Pos))))
            {
                bool inContact = hostiles.Any(s => s.Pos.HorizontalDistanceTo(k.Pos) < 5 || s.TargetingEntityId == k.EntityId);
                // The man with the prospecting pick is not called off to every fight (testkit08159: Osric answered ten
                // bear alarms and never read the ground); he fights what comes on him.
                if (!inContact && k.Carried.Keys.Any(x => x.Contains("prospectingpick"))) continue;
                if (!inContact && have >= need && chosen.Count >= MinResponders) continue;
                if (!inContact && !anyArmed) continue;
                if (!inContact && anyKitted && !Kitted(k) && have >= need) continue;
                chosen.Add(k); have += KnightStrength(k);
            }
            if (chosen.Count == 0) chosen.Add(fighters.OrderBy(k => k.Carried.Keys.Any(x => x.Contains("prospectingpick")) ? 1 : 0) // not the pick-holder (testkit08168: Fight x20, never read)
                .ThenBy(k => hostiles.Min(s => s.Pos.HorizontalDistanceTo(k.Pos))).First()); // someone keeps an eye on it
            fighters = chosen;
        }

        double ours = fighters.Sum(KnightStrength);
        double theirs = hostiles.Sum(s => EnemyStrength(s, doctrine));
        double ratio = Math.Sqrt(ours / Math.Max(0.1, theirs)); // Lanchester square law: strength scales with numbers squared
        bool beingAttacked = hostiles.Any(s => s.TargetingEntityId is long t && fighters.Any(f => f.EntityId == t)) || nearHome;
        double enemyRanged = hostiles.Count(s => s.WeaponClass is WeaponClass.Ranged or WeaponClass.Firearm) / (double)hostiles.Count;
        double ourRanged = fighters.Count(k => k.Weapon.CanShoot) / (double)fighters.Count;
        var mix = MixOf(fighters);
        string group = hostiles.GroupBy(s => s.GroupKey).OrderByDescending(g => g.Count()).First().Key;

        if (Current == null)
        {
            Current = new Battle
            {
                EnemyGroup = group,
                StartDays = snap.TotalDays,
                StartRatio = ratio,
                NearHome = nearHome,
                WeInitiated = !beingAttacked,
                ContextKey = Doctrine.ContextKey(group, ratio, enemyRanged, nearHome, ArmsTag(mix)),
                Mix = mix,
                Facing = (enemyCentre - Centroid(fighters.Select(f => f.Pos))).HorizontalNormalized()
            };
            double ourDps = fighters.Sum(k => (k.Weapon.CanShoot ? k.Weapon : (k.Sidearm ?? k.Weapon)).Dps);
            double theirDps = hostiles.Sum(s => Math.Max(0.5, s.WeaponDamage) / 1.2 * doctrine.ThreatOf(s.GroupKey));
            double theirHp = hostiles.Sum(s => Math.Max(1, s.Health));
            Current.PredictedDamageTaken = theirDps * (theirHp / Math.Max(0.5, ourDps));

            bool bareHanded = fighters.All(k => k.Weapon.Class == WeaponClass.None);
            if ((!beingAttacked || bareHanded && ratio < 1) && ratio < doctrine.EngageRatioVs(group))
            {
                Current.Avoiding = true;
                doctrine.Note($"Sighted {hostiles.Count} {group}. Odds {ratio:0.00} below our rule of {doctrine.EngageRatioVs(group):0.00}: we withdraw and watch.");
            }
            else
            {
                Current.Plan = doctrine.ChoosePlan(rng, Current.ContextKey, ratio, mix, nearHome, haveKeep);
                Current.Formation = FormationFor(Current.Plan);
                Current.Anchor = InitialAnchor(Current.Plan, fighters, enemyCentre, gatePos);
                doctrine.Note($"Battle joined vs {hostiles.Count} {group} at odds {ratio:0.00}. Plan: {Current.Plan}.");
            }
        }

        var b = Current;
        if (b.StartSeconds <= 0) b.StartSeconds = snap.RealSeconds;
        bool beastsOnly = hostiles.All(h => !h.IsPlayer && h.WeaponClass is not (WeaponClass.Ranged or WeaponClass.Firearm) && !h.GroupKey.Contains("orc") && !h.GroupKey.Contains("ork") && !h.GroupKey.Contains("goblin"));
        // Three minutes with no beast killed, counted from the start or the last kill (bench08134: one wolf of a pack
        // killed early and the "none killed" rule never fired; 120+ in Fight for 20 minutes).
        if (!b.StoodDown && beastsOnly && snap.RealSeconds - Math.Max(b.StartSeconds, b.LastEnemyDeathSeconds) > BeastStalemateSeconds)
        {
            b.StoodDown = true;
            doctrine.Note($"Three minutes and the {group} is neither killed nor gone. The men stand down and go back to work; whoever it goes for fights it off.");
        }
        if (b.StoodDown)
        {
            var pool = fighters;
            fighters = fighters.Where(k => hostiles.Any(s => s.TargetingEntityId == k.EntityId || s.Pos.HorizontalDistanceTo(k.Pos) < 4)).ToList();
            b.LastContactSeconds = snap.RealSeconds;
            foreach (var k in fighters)
            {
                var foe = hostiles.Where(s => s.TargetingEntityId == k.EntityId || s.Pos.HorizontalDistanceTo(k.Pos) < 4).OrderBy(s => s.Pos.HorizontalDistanceTo(k.Pos)).First();
                orders[k.EntityId] = Make(b, k.Weapon.CanShoot && foe.Pos.HorizontalDistanceTo(k.Pos) > 4 ? CombatStance.Shoot : CombatStance.Engage, k, foe.EntityId, null, V3.Zero,
                    k.Weapon.Class == WeaponClass.None ? "the line stood down: it went for him, he fights it off" : "the line stood down: it went for him, he fights it");
                // A big beast on one man: the three nearest sound, armed brothers within 20 go in with him, so it is
                // never one spear alone (testkit08175: one she-bear killed Wystan, Hermann and Reynald one at a time
                // near Home over 10 minutes, each alone "fighting for his life", and was never killed).
                if (foe.MaxHealth > 22 && !foe.IsPlayer)
                    foreach (var h in pool.Where(o => !orders.ContainsKey(o.EntityId) && o.RealWeapon && o.MaxHealth > 0 && o.Health / o.MaxHealth >= 0.6
                                                      && o.Pos.HorizontalDistanceTo(k.Pos) < 20)
                                          .OrderBy(o => o.Pos.HorizontalDistanceTo(k.Pos)).Take(3).ToList())
                        orders[h.EntityId] = Make(b, h.Weapon.CanShoot ? CombatStance.Shoot : CombatStance.Engage, h, foe.EntityId, null, V3.Zero,
                            "the line stood down, but it is on a brother: he goes in with him");
            }
            return orders;
        }
        b.LastContactSeconds = snap.RealSeconds;
        foreach (var f in fighters) b.OurFighters.Add(f.EntityId);
        foreach (var h in hostiles) b.EnemiesSeen.Add(h.EntityId);
        double now = snap.RealSeconds;
        var commander = EnsureCommander(b, fighters, aliveKnights, profiles, grandMasterId, doctrine, now);
        if (commander == null) return orders;
        CallSuccession(b, commander, now);
        ComputeReach(b, commander, fighters, profiles, now);
        if (b.Command.Issued.Count == 0 && !b.Avoiding) Shout(b, commander.EntityId, "plan", PlanCall(b.Plan), now, 0);

        // If we were avoiding but they come at us, we fight: unless we are bare-handed and outmatched, when standing
        // only feeds it one man at a time.
        bool hopelessBare = fighters.All(k => k.Weapon.Class == WeaponClass.None) && ratio < 1;
        // Losses and nothing to show for them: break it off (bench0894: one brown bear killed 34 in two and a half minutes,
        // one every few seconds, while the line kept feeding men into it). Four dead, or a sixth of those who fought,
        // for fewer than a third as many of theirs.
        // Against big beasts (a bear) the bar is lower: three dead, or a tenth.
        bool bigBeasts = hostiles.All(h => !h.IsPlayer && h.MaxHealth > 22);
        int breakAt = bigBeasts ? Math.Max(3, b.OurFighters.Count / 10) : Math.Max(4, b.OurFighters.Count / 6);
        if (!b.Broken && b.OurDeaths >= breakAt && b.EnemyDeaths * 3 < b.OurDeaths)
        {
            b.Broken = true; b.Avoiding = true;
            doctrine.Note($"{b.OurDeaths} of ours dead and {b.EnemyDeaths} of the {group}: we break off the fight and scatter.");
            Shout(b, commander.EntityId, "break", "Break off! Every man away, scatter!", now, 0);
        }
        if (b.Avoiding && beingAttacked && !hopelessBare && !b.Broken)
        {
            b.Avoiding = false;
            b.Plan = doctrine.ChoosePlan(rng, b.ContextKey, ratio, mix, nearHome, haveKeep);
            b.Formation = FormationFor(b.Plan);
            b.Anchor = InitialAnchor(b.Plan, fighters, enemyCentre, gatePos);
        }

        if (b.Avoiding)
        {
            // Home, unless the foe is at home: then simply away from it.
            V3 safe = home is V3 hs && hs.HorizontalDistanceTo(enemyCentre) > 30 ? hs
                : Centroid(fighters.Select(f => f.Pos)) - (enemyCentre - Centroid(fighters.Select(f => f.Pos))).HorizontalNormalized() * 40;
            foreach (var f in fighters)
            {
                var to = safe;
                if (b.Broken)
                {
                    // Scattered: each his own way out, all away from it, so it can run down one at most, not the crowd.
                    var away = (f.Pos - enemyCentre).HorizontalNormalized();
                    if (double.IsNaN(away.X) || away.HorizontalLength < 0.5) away = (safe - enemyCentre).HorizontalNormalized();
                    double ang = ((f.EntityId * 37) % 100 / 100.0 - 0.5) * 1.6;
                    to = f.Pos + new V3(away.X * Math.Cos(ang) - away.Z * Math.Sin(ang), 0, away.X * Math.Sin(ang) + away.Z * Math.Cos(ang)) * 45;
                }
                orders[f.EntityId] = new Order { Kind = OrderKind.Fight, Reason = b.Broken ? "break off and scatter" : "withdraw from superior foe",
                    Combat = new CombatOrder { BattleId = b.Id, Stance = CombatStance.FallBack, FallBackTo = to, Anchor = to, Facing = b.Facing } };
            }
            Shout(b, commander.EntityId, "withdraw", "Too many. Back, quietly. We watch them.", now, 30);
            return Deliver(b, orders, commander, fighters, hostiles, now);
        }

        // The commander looks at the fight and changes the plan if it no longer fits what we have or how it goes.
        Review(b, commander, fighters, ratio, mix, nearHome, haveKeep, doctrine, enemyCentre, gatePos, now);

        // Update anchor and facing.
        b.Facing = (enemyCentre - b.Anchor).HorizontalNormalized();
        double distToEnemy = b.Anchor.HorizontalDistanceTo(enemyCentre);
        switch (b.Plan)
        {
            case BattlePlan.CavalryCharge:
            case BattlePlan.LineAdvance:
            case BattlePlan.FixAndFlank:
                if (distToEnemy > 3) b.Anchor += b.Facing * Math.Min(1.5, distToEnemy - 3); // walking pace, ranks kept
                break;
            case BattlePlan.WedgeCharge:
                var weakest = hostiles.OrderBy(s => s.Health / Math.Max(1, s.MaxHealth) + IsolationPenalty(s, hostiles)).First();
                b.Facing = (weakest.Pos - b.Anchor).HorizontalNormalized();
                if (b.Anchor.HorizontalDistanceTo(weakest.Pos) > 2) b.Anchor += b.Facing * 3.0; // the charge
                break;
            case BattlePlan.SkirmishKite:
                double nearestMelee = hostiles.Where(s => s.WeaponClass is WeaponClass.Melee or WeaponClass.Polearm or WeaponClass.None)
                    .Select(s => s.Pos.HorizontalDistanceTo(b.Anchor)).DefaultIfEmpty(99).Min();
                if (nearestMelee < 10) b.Anchor -= b.Facing * 2.0; // give ground, keep shooting
                else if (distToEnemy > 18) b.Anchor += b.Facing * 1.5;
                break;
        }

        // Slots. Horse fights apart from the foot in the combined-arms plans; gunners are handled by ranks below.
        bool horseApart = b.Plan is BattlePlan.CombinedArms or BattlePlan.CavalryCharge or BattlePlan.PikeAndShot or BattlePlan.LineHold or BattlePlan.LineAdvance;
        var horse = horseApart ? fighters.Where(f => f.IsMounted && f.HealthFraction >= doctrine.RetreatHealth).ToList() : new List<KnightState>();
        int rangedCount = fighters.Count(f => f.Weapon.CanShoot && !horse.Contains(f));
        var mainBody = fighters.Where(f => !horse.Contains(f)).ToList();
        if (b.Plan == BattlePlan.FixAndFlank && fighters.Count >= 4)
        {
            if (b.FlankGroup.Count == 0)
                foreach (var f in fighters.Where(f => !f.Weapon.IsRanged).OrderByDescending(f => f.HealthFraction).Take(fighters.Count / 3))
                    b.FlankGroup.Add(f.EntityId);
            mainBody = mainBody.Where(f => !b.FlankGroup.Contains(f.EntityId)).ToList();
        }
        bool pikeAndShot = b.Plan == BattlePlan.PikeAndShot;
        var shot = pikeAndShot ? mainBody.Where(f => ArmOf(f) == ServiceArm.Shot).ToList() : new List<KnightState>();
        if (pikeAndShot) mainBody = mainBody.Where(f => !shot.Contains(f)).ToList();
        if (pikeAndShot) rangedCount = mainBody.Count(f => f.Weapon.CanShoot);

        var slots = FormationGeometry.Slots(b.Formation, mainBody.Count, rangedCount);
        var assignment = FormationGeometry.Assign(mainBody, slots, id => LanceOf(id, profiles));

        double lineHalfWidth = Math.Max(2, mainBody.Count * 0.6 * FormationGeometry.Spacing / 2);
        var horseOrders = HorseOrders(b, horse, hostiles, mainBody, enemyCentre, lineHalfWidth, snap.RealSeconds);
        var shotOrders = pikeAndShot ? ShotOrders(b, shot, hostiles, snap.RealSeconds) : new Dictionary<long, Order>();

        foreach (var k in fighters)
        {
            if (horseOrders.TryGetValue(k.EntityId, out var ho)) { orders[k.EntityId] = ho; continue; }
            if (shotOrders.TryGetValue(k.EntityId, out var so)) { orders[k.EntityId] = so; continue; }
            profiles.TryGetValue(k.EntityId, out var prof);
            double discipline = prof?.Traits.Discipline ?? 0.5;
            double zeal = prof?.Traits.Zeal ?? 0.5;

            // Wounded rotate out. Brave and zealous knights stay a little longer, as people do.
            double retreatAt = doctrine.RetreatHealth * (1.15 - 0.3 * zeal);
            // A big beast (a bear) takes a man from 60% to dead in a few blows: against one he leaves the front early (bench08109).
            if (hostiles.Any(h => h.MaxHealth > Math.Max(1, k.MaxHealth) * 1.5 && h.Pos.HorizontalDistanceTo(k.Pos) < 20)) retreatAt = Math.Max(retreatAt, 0.6);
            // A beast already on a wounded man runs him down if he turns his back (bench0878: five armed men killed by
            // raccoons, one at a time, on their way to the rear). He stands and fights it, as a player would.
            // Only a small beast (a raccoon, a fox, a wolf: no bigger than half again a man). A wounded man who stands
            // against a bear dies (bench0894: 31 of a bear's 34 victims were wounded men told to stand and fight it).
            var onHim = k.HealthFraction < retreatAt
                ? hostiles.FirstOrDefault(h => h.TargetingEntityId == k.EntityId && !h.IsPlayer && h.WeaponClass is not (WeaponClass.Ranged or WeaponClass.Firearm)
                                               && h.Pos.HorizontalDistanceTo(k.Pos) < 4 && h.MaxHealth <= Math.Max(1, k.MaxHealth) * 1.5)
                : null;
            if (onHim != null)
            {
                orders[k.EntityId] = Make(b, CombatStance.Engage, k, onHim.EntityId, null, V3.Zero, "wounded, but it is on him: he fights it");
                continue;
            }
            // A big beast after a wounded man follows him to the rear and into the crowd (bench0898: lords killed on
            // "rotating to the rear"). He runs well clear his own way; the line goes at the beast from behind.
            if (k.HealthFraction < retreatAt && hostiles.FirstOrDefault(h => h.TargetingEntityId == k.EntityId && h.MaxHealth > Math.Max(1, k.MaxHealth) * 1.5) is { } after)
            {
                var away = (k.Pos - after.Pos).HorizontalNormalized();
                if (double.IsNaN(away.X) || away.HorizontalLength < 0.5) away = b.Facing * -1;
                // A man cannot outrun a bear (bench08109: men died on "he runs clear"). If sound armed men are near and not
                // past the beast, he gets behind them and they take it on the spears; else he runs clear as before.
                var sound = fighters.Where(o => o.EntityId != k.EntityId && o.Weapon.Class != WeaponClass.None && o.HealthFraction >= 0.6
                                                && o.Pos.HorizontalDistanceTo(k.Pos) < 30).ToList();
                // Already in its jaws, armed, and no sound man within 6 to take it off him: a bear runs faster than a man
                // (bench08166: a spearman on "gets behind the spears" and a lord with a falx "running from it" both
                // killed from behind by the same bear). He turns and fights; running only gives it his back.
                if (after.Pos.HorizontalDistanceTo(k.Pos) < 3 && k.Weapon.Class != WeaponClass.None
                    && !sound.Any(o => o.Pos.HorizontalDistanceTo(k.Pos) < 6))
                {
                    orders[k.EntityId] = Make(b, CombatStance.Engage, k, after.EntityId, null, V3.Zero, $"wounded, the {after.GroupKey} on him and no outrunning it: he turns and fights");
                    continue;
                }
                // The spears must be near enough to reach before it does: 12, not 30.
                sound = sound.Where(o => o.Pos.HorizontalDistanceTo(k.Pos) < 12).ToList();
                if (sound.Count >= 2)
                {
                    var c0 = Centroid(sound.Select(o => o.Pos));
                    var toLine = (c0 - k.Pos).HorizontalNormalized();
                    bool notPast = c0.HorizontalDistanceTo(after.Pos) > 3 && (double.IsNaN(toLine.X) || toLine.X * away.X + toLine.Z * away.Z > -0.3);
                    var behind = (c0 - after.Pos).HorizontalNormalized();
                    if (notPast && !double.IsNaN(behind.X))
                    {
                        orders[k.EntityId] = Make(b, CombatStance.FallBack, k, null, c0 + behind * 6, V3.Zero, $"wounded, the {after.GroupKey} after him: he gets behind the spears");
                        continue;
                    }
                }
                orders[k.EntityId] = Make(b, CombatStance.FallBack, k, null, k.Pos + away * 45, V3.Zero, $"wounded, the {after.GroupKey} after him: he runs clear");
                continue;
            }
            if (k.HealthFraction < retreatAt)
            {
                b.RotatedToRear.Add(k.EntityId);
                V3 rear = b.Anchor - b.Facing * (FormationGeometry.Spacing * 5);
                // Toward home when home is near enough to matter, never further out (testkit08172: "rotating to the rear"
                // walked a wounded squire from 102 to 148 out, straight after no path, alone).
                if (home is V3 hr && hr.HorizontalDistanceTo(k.Pos) is > 12 and < 200 && hr.HorizontalDistanceTo(rear) > hr.HorizontalDistanceTo(k.Pos))
                {
                    var toHome = (hr - k.Pos).HorizontalNormalized();
                    if (!double.IsNaN(toHome.X)) rear = k.Pos + toHome * 12;
                }
                orders[k.EntityId] = Make(b, CombatStance.FallBack, k, null, rear, V3.Zero, "wounded, rotating to the rear");
                continue;
            }

            var target = ChooseTarget(k, hostiles, fighters);
            double distToTarget = target != null ? k.Pos.HorizontalDistanceTo(target.Pos) : 999;

            if (b.FlankGroup.Contains(k.EntityId) && target != null)
            {
                // Go wide around the side, then hit.
                V3 side = b.Facing.RightPerpendicular() * 8;
                V3 flankPoint = enemyCentre + side;
                bool arrived = k.Pos.HorizontalDistanceTo(flankPoint) < 4 || distToTarget < 5;
                orders[k.EntityId] = arrived
                    ? Make(b, CombatStance.Engage, k, target.EntityId, null, V3.Zero, "flank attack")
                    : Make(b, CombatStance.HoldSlot, k, null, null, flankPoint - b.Anchor, "moving to flank");
                continue;
            }

            // Alone against a pack (two or more beasts on him, no armed brother within 6), or bare-handed against a beast:
            // he fights his way to the nearest armed brother, or home, striking as they come on (bench08154/08157: Squire
            // Aldric, spear and shield, and serfs Sibyl, Reynald, Ida, Gisela and Wynflaed killed by wolves one at a time).
            // Wolves outrun a man, so he never just turns and runs: he gives ground between blows.
            if (!k.Weapon.CanShoot && target != null && !target.IsPlayer && target.WeaponClass is not (WeaponClass.Ranged or WeaponClass.Firearm)
                && target.MaxHealth <= Math.Max(1, k.MaxHealth) * 1.5)
            {
                var onHimNow = hostiles.Where(h => !h.IsPlayer && h.Pos.HorizontalDistanceTo(k.Pos) < 8).ToList();
                bool helped = aliveKnights.Any(o => o.EntityId != k.EntityId && o.Weapon.Class != WeaponClass.None && o.Pos.HorizontalDistanceTo(k.Pos) < 6);
                // Bare hands with armed brothers close by: he gets behind them instead of standing in the line
                // (bench08171: three men with weapon=none killed fighting wolves and bears; 11 weapons broke that run).
                if (onHimNow.Count > 0 && helped && k.Weapon.Class == WeaponClass.None)
                {
                    var guard = aliveKnights.Where(o => o.EntityId != k.EntityId && o.Weapon.Class != WeaponClass.None && o.Pos.HorizontalDistanceTo(k.Pos) < 6)
                        .OrderBy(o => o.Pos.HorizontalDistanceTo(k.Pos)).First();
                    var beast = onHimNow.OrderBy(h => h.Pos.HorizontalDistanceTo(k.Pos)).First();
                    var back = (guard.Pos - beast.Pos).HorizontalNormalized();
                    if (double.IsNaN(back.X)) back = b.Facing * -1;
                    orders[k.EntityId] = Make(b, CombatStance.Engage, k, beast.EntityId, guard.Pos + back * 4, V3.Zero,
                        $"bare-handed: he gets behind the armed, away from the {beast.GroupKey}");
                    continue;
                }
                if (onHimNow.Count > 0 && !helped && (onHimNow.Count >= 2 || k.Weapon.Class == WeaponClass.None))
                {
                    var friend = aliveKnights.Where(o => o.EntityId != k.EntityId && o.Weapon.Class != WeaponClass.None
                                                         && o.Pos.HorizontalDistanceTo(k.Pos) is >= 6 and < 40)
                        .OrderBy(o => o.Pos.HorizontalDistanceTo(k.Pos)).FirstOrDefault();
                    V3? to = friend?.Pos ?? (home is V3 hm && hm.HorizontalDistanceTo(k.Pos) is > 8 and < 60 ? hm : null);
                    // Bare-handed, nobody armed near and home far: he still gives ground, 30 away from it, never stands.
                    if (to == null && k.Weapon.Class == WeaponClass.None)
                    {
                        var aw = (k.Pos - onHimNow.OrderBy(h => h.Pos.HorizontalDistanceTo(k.Pos)).First().Pos).HorizontalNormalized();
                        if (!double.IsNaN(aw.X)) to = k.Pos + aw * 30;
                    }
                    if (to is V3 dest)
                    {
                        var nearest = onHimNow.OrderBy(h => h.Pos.HorizontalDistanceTo(k.Pos)).First();
                        orders[k.EntityId] = Make(b, CombatStance.Engage, k, nearest.EntityId, dest, V3.Zero,
                            friend != null ? $"beset by the {nearest.GroupKey}: he fights his way to his brothers" : $"beset by the {nearest.GroupKey}: he fights his way home");
                        continue;
                    }
                }
            }

            if (!assignment.TryGetValue(k.EntityId, out var slot))
                slot = new FormationSlot(-1, V3.Zero, false);

            if (k.Weapon.CanShoot && target != null)
            {
                var shootTarget = hostiles.Where(s => s.Pos.HorizontalDistanceTo(k.Pos) <= k.Weapon.EffectiveRange)
                    .OrderBy(s => s.Pos.HorizontalDistanceTo(b.Anchor)).FirstOrDefault();
                orders[k.EntityId] = shootTarget != null
                    ? Make(b, CombatStance.Shoot, k, shootTarget.EntityId, null, slot.Offset, "loose at will")
                    : Make(b, CombatStance.HoldSlot, k, null, null, slot.Offset, "ranged, holding");
                continue;
            }

            // Bare hands or a tool against a big beast is no fight (bench0898: noble ladies, a constable and a sergeant
            // with weapon=none killed on "strike" by bears). They keep well back of the line, out of its reach.
            if (k.Weapon.Class == WeaponClass.None && target != null && target.MaxHealth > Math.Max(1, k.MaxHealth) * 1.5)
            {
                var away = (k.Pos - target.Pos).HorizontalNormalized();
                if (double.IsNaN(away.X) || away.HorizontalLength < 0.5) away = b.Facing * -1;
                var back = target.Pos.HorizontalDistanceTo(k.Pos) < 12 ? k.Pos + away * 25 : b.Anchor - b.Facing * 14;
                orders[k.EntityId] = Make(b, CombatStance.FallBack, k, null, back, V3.Zero, $"no weapon against the {target.GroupKey}: he keeps back");
                continue;
            }
            // Melee: hold the slot until the enemy reaches the line. Undisciplined knights break ranks earlier.
            double engageDistance = b.Plan == BattlePlan.WedgeCharge ? 8 : 2.5 + (1 - discipline) * 3;
            double slotToTarget = target != null ? FormationGeometry.ToWorld(b.Anchor, b.Facing, slot.Offset).HorizontalDistanceTo(target.Pos) : 999;
            orders[k.EntityId] = target != null && (slotToTarget < engageDistance || distToTarget < k.Weapon.Reach + 1)
                ? Make(b, CombatStance.Engage, k, target.EntityId, null, slot.Offset, "strike")
                : Make(b, CombatStance.HoldSlot, k, null, null, slot.Offset, "hold the line");
        }

        // Rout: we lost more than half and the rest are hurt. Fall back home and record the defeat when it ends.
        // Losing the commander shakes a host: with him gone and the fight going badly, it breaks sooner.
        bool shaken = b.Command.CommandersLost > 0 && ratio < 0.8 && b.OurDeaths * 3 >= b.OurFighters.Count;
        if (b.OurDeaths > 0 && (shaken || (b.OurDeaths * 2 >= b.OurFighters.Count && fighters.Average(f => f.HealthFraction) < 0.5)))
        {
            V3 safe = gatePos ?? home ?? (b.Anchor - b.Facing * 30);
            foreach (var f in fighters)
                orders[f.EntityId] = Make(b, CombatStance.FallBack, f, null, safe, V3.Zero, "retreat!");
        }
        Calls(b, commander, orders, now);
        return Deliver(b, orders, commander, fighters, hostiles, now);
    }

    /// <summary>
    /// The horse. Waits on a wing out of bow range of the enemy's front, charges when the foot has pinned the enemy
    /// (or at once in a cavalry charge), drives through, then rallies back to re-form and charges again: the
    /// charge-rally cycle that heavy cavalry used because a horse stopped in a melee is a horse lost.
    /// Horse archers skirmish on their own.
    /// </summary>
    private static Dictionary<long, Order> HorseOrders(Battle b, List<KnightState> horse, List<Sighting> hostiles,
        List<KnightState> foot, V3 enemyCentre, double lineHalfWidth, double now)
    {
        var orders = new Dictionary<long, Order>();
        if (horse.Count == 0) return orders;
        // Which wing: the side where the enemy is thinner (fewer of them right of their centre or left).
        V3 right = b.Facing.RightPerpendicular();
        int onRight = hostiles.Count(s => (s.Pos - enemyCentre).X * right.X + (s.Pos - enemyCentre).Z * right.Z > 0);
        double side = onRight <= hostiles.Count - onRight ? 1 : -1;
        V3 wing = b.Anchor + right * side * (lineHalfWidth + 6) - b.Facing * 2;
        bool pinned = foot.Count == 0 || hostiles.Any(s => s.Pos.HorizontalDistanceTo(b.Anchor) < 5)
                      || b.Plan == BattlePlan.CavalryCharge || b.EnemyDeaths * 3 >= Math.Max(1, b.EnemiesSeen.Count);

        int i = 0;
        foreach (var k in horse)
        {
            V3 slot = new((i % 3 - 1) * FormationGeometry.Spacing * 1.5, 0, -(i / 3) * FormationGeometry.Spacing * 1.5);
            i++;
            if (k.Weapon.CanShoot)
            {
                // Horse archer: keep 12-20 blocks from the nearest enemy, shoot, ride off when approached.
                var tgt = hostiles.OrderBy(s => s.Pos.HorizontalDistanceTo(k.Pos)).First();
                double d = tgt.Pos.HorizontalDistanceTo(k.Pos);
                orders[k.EntityId] = d < 10
                    ? Make(b, CombatStance.FallBack, k, null, k.Pos + (k.Pos - tgt.Pos).HorizontalNormalized() * 8, V3.Zero, "horse archers wheel away", mounted: true)
                    : d <= k.Weapon.EffectiveRange
                        ? Make(b, CombatStance.Shoot, k, tgt.EntityId, null, V3.Zero, "shoot from the saddle", mounted: true)
                        : Make(b, CombatStance.Pursue, k, tgt.EntityId, null, V3.Zero, "close to bow range", mounted: true);
                continue;
            }

            var (phase, since) = b.Horse.TryGetValue(k.EntityId, out var st) ? st : (CombatStance.HoldSlot, now);
            // Charge at the enemy's flank: archers and gunners first (horse is their bane), else the nearest to the wing.
            var target = hostiles.OrderBy(s => (s.WeaponClass is WeaponClass.Ranged or WeaponClass.Firearm ? -10 : 0) + s.Pos.HorizontalDistanceTo(wing)).First();
            switch (phase)
            {
                case CombatStance.HoldSlot when pinned:
                case CombatStance.Rally when now - since > 6 && k.Pos.HorizontalDistanceTo(wing) < 6 && pinned:
                    phase = CombatStance.Charge; since = now; break;
                case CombatStance.Charge when now - since > 8:
                    phase = CombatStance.Rally; since = now; break; // drove through or got stuck: break off before it becomes a melee
            }
            b.Horse[k.EntityId] = (phase, since);
            orders[k.EntityId] = phase switch
            {
                CombatStance.Charge => Make(b, CombatStance.Charge, k, target.EntityId, null, V3.Zero, "charge!", mounted: true),
                CombatStance.Rally => Make(b, CombatStance.Rally, k, null, wing + right * side * slot.X - b.Facing * slot.Z, V3.Zero, "rally on the wing", mounted: true),
                _ => Make(b, CombatStance.HoldSlot, k, null, null, new V3(side * (lineHalfWidth + 6) + slot.X, 0, -2 + slot.Z), "horse waits on the wing", mounted: true)
            };
        }
        return orders;
    }

    /// <summary>
    /// Pike and shot. Gunners stand in ranks; one rank fires a volley, then files to the rear to reload while the
    /// next steps up (the countermarch). If enemy melee closes inside 8 blocks the gunners fall back behind the
    /// pikes and shields and fire from there.
    /// </summary>
    private static Dictionary<long, Order> ShotOrders(Battle b, List<KnightState> shot, List<Sighting> hostiles, double now)
    {
        var orders = new Dictionary<long, Order>();
        if (shot.Count == 0) return orders;
        int ranks = Math.Clamp((int)Math.Ceiling(shot.Count / 4.0), 1, 3);
        double reload = shot.Max(s => s.Weapon.CooldownSeconds);
        if (now - b.LastVolleySeconds >= reload / ranks)
        {
            b.VolleyRank = (b.VolleyRank + 1) % ranks;
            b.LastVolleySeconds = now;
        }
        bool rushed = hostiles.Any(s => (s.WeaponClass is WeaponClass.Melee or WeaponClass.Polearm or WeaponClass.None) && s.Pos.HorizontalDistanceTo(b.Anchor) < 8);
        double frontZ = rushed ? -FormationGeometry.Spacing * 2 : FormationGeometry.Spacing * 1.5;
        var ordered = shot.OrderBy(s => s.EntityId).ToList();
        int perRank = (int)Math.Ceiling(ordered.Count / (double)ranks);
        for (int i = 0; i < ordered.Count; i++)
        {
            var k = ordered[i];
            int rank = i / perRank;
            // The firing rank is always the front one; the others queue behind it in order.
            int place = (rank - b.VolleyRank + ranks) % ranks;
            V3 slot = new((i % perRank - (perRank - 1) / 2.0) * FormationGeometry.Spacing, 0, frontZ - place * FormationGeometry.Spacing);
            var target = hostiles.Where(s => s.Pos.HorizontalDistanceTo(k.Pos) <= k.Weapon.EffectiveRange)
                .OrderBy(s => s.Pos.HorizontalDistanceTo(b.Anchor)).FirstOrDefault();
            orders[k.EntityId] = place == 0 && target != null && k.Weapon.CanShoot
                ? Make(b, CombatStance.Shoot, k, target.EntityId, null, slot, rushed ? "fire from behind the pikes" : "front rank, give fire!")
                : Make(b, CombatStance.Reload, k, null, null, slot, place == 0 ? "make ready" : "file to the rear and reload");
        }
        return orders;
    }

    private static Order Make(Battle b, CombatStance stance, KnightState k, long? target, V3? fallBack, V3 slotOffset, string why, bool mounted = false) => new()
    {
        Kind = OrderKind.Fight,
        Mounted = mounted || k.IsMounted,
        Reason = why,
        TargetEntityId = target,
        Combat = new CombatOrder { BattleId = b.Id, Anchor = b.Anchor, Facing = b.Facing, SlotOffset = slotOffset, Stance = stance, TargetId = target, FallBackTo = fallBack }
    };

    /// <summary>Focus fire: prefer whoever is attacking a brother, then the most wounded, then the closest.</summary>
    private static Sighting? ChooseTarget(KnightState k, List<Sighting> hostiles, List<KnightState> fighters) =>
        hostiles.OrderBy(s =>
            k.Pos.HorizontalDistanceTo(s.Pos)
            // A beast hurt below a third runs (1.22.7 wolves and most game: fleeondamage below 0.3): let it go rather than
            // chase it out of the line and into the rest of the pack, unless it is still on a brother.
            + (Fleeing(s) && s.TargetingEntityId == null && s.Pos.HorizontalDistanceTo(k.Pos) > 4 ? 30 : 0)
            - (s.TargetingEntityId is long t && fighters.Any(f => f.EntityId == t) ? 4 : 0)
            - 3 * (1 - s.Health / Math.Max(1, s.MaxHealth)))
        .FirstOrDefault();

    private static bool Fleeing(Sighting s) => !s.IsPlayer && s.MaxHealth > 0 && s.Health / s.MaxHealth < 0.3f
                                               && s.WeaponClass is not (WeaponClass.Ranged or WeaponClass.Firearm);

    private static double IsolationPenalty(Sighting s, List<Sighting> all) =>
        -0.1 * all.Count(o => o.EntityId != s.EntityId && o.Pos.HorizontalDistanceTo(s.Pos) > 6);

    private static bool IsHostileNow(Sighting s, WorldSnapshot snap, V3? home) => s.Stance switch
    {
        Stance.Unclean => true,
        // Suspect humans: only if inside our walls or striking a brother.
        Stance.Suspect => (home is V3 h && h.HorizontalDistanceTo(s.Pos) < 16)
                          || (s.TargetingEntityId is long t && snap.Knights.Any(k => k.EntityId == t)),
        Stance.Tolerated => s.TargetingEntityId is long t2 && snap.Knights.Any(k => k.EntityId == t2),
        _ => false
    };

    private static Formation FormationFor(BattlePlan p) => p switch
    {
        BattlePlan.WedgeCharge => Formation.Wedge,
        BattlePlan.Schiltron => Formation.Schiltron,
        BattlePlan.SkirmishKite => Formation.Skirmish,
        BattlePlan.FallBackToKeep => Formation.HoldGate,
        BattlePlan.CavalryCharge => Formation.Line,
        BattlePlan.PikeAndShot => Formation.Line,
        _ => Formation.Line
    };

    private static V3 InitialAnchor(BattlePlan p, List<KnightState> fighters, V3 enemy, V3? gate)
    {
        if (p == BattlePlan.FallBackToKeep && gate is V3 g) return g;
        V3 c = Centroid(fighters.Select(f => f.Pos));
        // Form up a few blocks ahead of where we stand, not on top of the enemy.
        return c + (enemy - c).HorizontalNormalized() * Math.Min(4, c.HorizontalDistanceTo(enemy) / 3);
    }

    private void Finish(Doctrine doctrine, List<KnightState> alive, Action<BattleOutcome> onFinished)
    {
        var b = Current!;
        Current = null;
        if (b.Avoiding && b.OurDeaths == 0 && b.EnemyDeaths == 0) return; // nothing happened, nothing to learn
        int fighters = Math.Max(1, b.OurFighters.Count);
        bool won = b.OurDeaths * 2 < fighters && (b.EnemyDeaths > 0 || b.DamageDealt >= b.DamageTaken);
        var outcome = new BattleOutcome
        {
            ContextKey = b.ContextKey, EnemyGroup = b.EnemyGroup, Plan = b.Plan, Won = won, WeInitiated = b.WeInitiated,
            NearHome = b.NearHome, StartRatio = b.StartRatio, OurFighters = fighters, OurDeaths = b.OurDeaths,
            EnemyFighters = Math.Max(1, b.EnemiesSeen.Count), EnemyDeaths = b.EnemyDeaths, DamageTaken = b.DamageTaken,
            DamageDealt = b.DamageDealt, PredictedDamageTaken = b.PredictedDamageTaken, RotationsToRear = b.RotatedToRear.Count,
            Participants = b.OurFighters.Where(id => alive.Any(k => k.EntityId == id)).ToList(),
            Where = b.Anchor
        };
        if (!b.Avoiding) doctrine.LearnFromBattle(outcome);
        onFinished(outcome);
    }

    public static V3 Centroid(IEnumerable<V3> pts)
    {
        double x = 0, y = 0, z = 0; int n = 0;
        foreach (var p in pts) { x += p.X; y += p.Y; z += p.Z; n++; }
        return n == 0 ? V3.Zero : new V3(x / n, y / n, z / n);
    }
}

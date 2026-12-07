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
    public HashSet<long> RotatedToRear { get; } = new();
    public HashSet<long> FlankGroup { get; } = new();
}

/// <summary>
/// The marshal. Turns sightings into a battle decision (fight, hold, avoid), picks a plan from doctrine,
/// keeps the formation, assigns targets, rotates the wounded, and reports the outcome to the doctrine at the end.
/// Everything here is decision making; strikes and shots are executed by the game's normal rules.
/// </summary>
public sealed class BattleCommander
{
    public const double DetectRadius = 40;
    public const double BattleEndQuietSeconds = 12;

    private readonly Rng rng;
    public Battle? Current { get; private set; }

    public BattleCommander(Rng rng) { this.rng = rng; }

    public static double KnightStrength(KnightState k)
    {
        double hp = Math.Max(0.5, k.Health) * (1 + 0.6 * k.ArmorCoverage + (k.HasShield ? 0.25 : 0));
        var w = k.Weapon.CanShoot ? k.Weapon : (k.Sidearm ?? k.Weapon);
        return hp * Math.Max(0.5, w.Dps);
    }

    public static double EnemyStrength(Sighting s, Doctrine d)
    {
        double dps = Math.Max(0.5, s.WeaponDamage) / (s.WeaponClass == WeaponClass.Firearm ? 3.0 : 1.2);
        return Math.Max(1, s.Health) * dps * d.ThreatOf(s.GroupKey);
    }

    /// <summary>
    /// Called every think tick. Returns combat orders for the knights involved (others keep their jobs),
    /// or an empty dictionary if there is no fight.
    /// </summary>
    public Dictionary<long, Order> Tick(WorldSnapshot snap, IReadOnlyDictionary<long, KnightProfile> profiles,
        Doctrine doctrine, V3? home, bool haveKeep, V3? gatePos, Action<BattleOutcome> onFinished)
    {
        var orders = new Dictionary<long, Order>();
        var aliveKnights = snap.Knights.Where(k => k.Alive).ToList();
        V3 refPoint = home ?? (aliveKnights.Count > 0 ? Centroid(aliveKnights.Select(k => k.Pos)) : V3.Zero);

        var hostiles = snap.Sightings.Where(s => IsHostileNow(s, snap, home)).ToList();
        // Only threats near us or near home matter for a battle.
        hostiles = hostiles.Where(s => aliveKnights.Any(k => k.Pos.HorizontalDistanceTo(s.Pos) < DetectRadius)
                                       || (home is V3 h && h.HorizontalDistanceTo(s.Pos) < DetectRadius)).ToList();

        if (Current != null)
        {
            foreach (var d in snap.Deaths) if (Current.OurFighters.Contains(d.KnightId)) Current.OurDeaths++;
            foreach (var k in snap.Kills) if (Current.EnemiesSeen.Contains(k.VictimId)) Current.EnemyDeaths++;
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
        var fighters = aliveKnights.Where(k => nearHome || k.Pos.HorizontalDistanceTo(enemyCentre) < DetectRadius * 1.5).ToList();
        if (fighters.Count == 0) return orders;

        double ours = fighters.Sum(KnightStrength);
        double theirs = hostiles.Sum(s => EnemyStrength(s, doctrine));
        double ratio = Math.Sqrt(ours / Math.Max(0.1, theirs)); // Lanchester square law: strength scales with numbers squared
        bool beingAttacked = hostiles.Any(s => s.TargetingEntityId is long t && fighters.Any(f => f.EntityId == t)) || nearHome;
        double enemyRanged = hostiles.Count(s => s.WeaponClass is WeaponClass.Ranged or WeaponClass.Firearm) / (double)hostiles.Count;
        double ourRanged = fighters.Count(k => k.Weapon.CanShoot) / (double)fighters.Count;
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
                ContextKey = Doctrine.ContextKey(group, ratio, enemyRanged, nearHome),
                Facing = (enemyCentre - Centroid(fighters.Select(f => f.Pos))).HorizontalNormalized()
            };
            double ourDps = fighters.Sum(k => (k.Weapon.CanShoot ? k.Weapon : (k.Sidearm ?? k.Weapon)).Dps);
            double theirDps = hostiles.Sum(s => Math.Max(0.5, s.WeaponDamage) / 1.2 * doctrine.ThreatOf(s.GroupKey));
            double theirHp = hostiles.Sum(s => Math.Max(1, s.Health));
            Current.PredictedDamageTaken = theirDps * (theirHp / Math.Max(0.5, ourDps));

            if (!beingAttacked && ratio < doctrine.EngageRatioVs(group))
            {
                Current.Avoiding = true;
                doctrine.Note($"Sighted {hostiles.Count} {group}. Odds {ratio:0.00} below our rule of {doctrine.EngageRatioVs(group):0.00}: we withdraw and watch.");
            }
            else
            {
                Current.Plan = doctrine.ChoosePlan(rng, Current.ContextKey, ratio, ourRanged, nearHome, haveKeep);
                Current.Formation = FormationFor(Current.Plan);
                Current.Anchor = InitialAnchor(Current.Plan, fighters, enemyCentre, gatePos);
                doctrine.Note($"Battle joined vs {hostiles.Count} {group} at odds {ratio:0.00}. Plan: {Current.Plan}.");
            }
        }

        var b = Current;
        b.LastContactSeconds = snap.RealSeconds;
        foreach (var f in fighters) b.OurFighters.Add(f.EntityId);
        foreach (var h in hostiles) b.EnemiesSeen.Add(h.EntityId);

        // If we were avoiding but they come at us, we fight.
        if (b.Avoiding && beingAttacked)
        {
            b.Avoiding = false;
            b.Plan = doctrine.ChoosePlan(rng, b.ContextKey, ratio, ourRanged, nearHome, haveKeep);
            b.Formation = FormationFor(b.Plan);
            b.Anchor = InitialAnchor(b.Plan, fighters, enemyCentre, gatePos);
        }

        if (b.Avoiding)
        {
            V3 safe = home ?? (Centroid(fighters.Select(f => f.Pos)) - (enemyCentre - Centroid(fighters.Select(f => f.Pos))).HorizontalNormalized() * 30);
            foreach (var f in fighters)
                orders[f.EntityId] = new Order { Kind = OrderKind.Fight, Reason = "withdraw from superior foe",
                    Combat = new CombatOrder { BattleId = b.Id, Stance = CombatStance.FallBack, FallBackTo = safe, Anchor = safe, Facing = b.Facing } };
            return orders;
        }

        // Update anchor and facing.
        b.Facing = (enemyCentre - b.Anchor).HorizontalNormalized();
        double distToEnemy = b.Anchor.HorizontalDistanceTo(enemyCentre);
        switch (b.Plan)
        {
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

        // Slots
        int rangedCount = fighters.Count(f => f.Weapon.CanShoot);
        var mainBody = fighters;
        if (b.Plan == BattlePlan.FixAndFlank && fighters.Count >= 4)
        {
            if (b.FlankGroup.Count == 0)
                foreach (var f in fighters.Where(f => !f.Weapon.IsRanged).OrderByDescending(f => f.HealthFraction).Take(fighters.Count / 3))
                    b.FlankGroup.Add(f.EntityId);
            mainBody = fighters.Where(f => !b.FlankGroup.Contains(f.EntityId)).ToList();
        }

        var slots = FormationGeometry.Slots(b.Formation, mainBody.Count, rangedCount);
        var assignment = FormationGeometry.Assign(mainBody, slots);

        foreach (var k in fighters)
        {
            profiles.TryGetValue(k.EntityId, out var prof);
            double discipline = prof?.Traits.Discipline ?? 0.5;
            double zeal = prof?.Traits.Zeal ?? 0.5;

            // Wounded rotate out. Brave and zealous knights stay a little longer, as people do.
            double retreatAt = doctrine.RetreatHealth * (1.15 - 0.3 * zeal);
            if (k.HealthFraction < retreatAt)
            {
                b.RotatedToRear.Add(k.EntityId);
                V3 rear = b.Anchor - b.Facing * (FormationGeometry.Spacing * 5);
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

            // Melee: hold the slot until the enemy reaches the line. Undisciplined knights break ranks earlier.
            double engageDistance = b.Plan == BattlePlan.WedgeCharge ? 8 : 2.5 + (1 - discipline) * 3;
            double slotToTarget = target != null ? FormationGeometry.ToWorld(b.Anchor, b.Facing, slot.Offset).HorizontalDistanceTo(target.Pos) : 999;
            orders[k.EntityId] = target != null && (slotToTarget < engageDistance || distToTarget < k.Weapon.Reach + 1)
                ? Make(b, CombatStance.Engage, k, target.EntityId, null, slot.Offset, "strike")
                : Make(b, CombatStance.HoldSlot, k, null, null, slot.Offset, "hold the line");
        }

        // Rout: we lost more than half and the rest are hurt. Fall back home and record the defeat when it ends.
        if (b.OurDeaths > 0 && b.OurDeaths * 2 >= b.OurFighters.Count && fighters.Average(f => f.HealthFraction) < 0.5)
        {
            V3 safe = gatePos ?? home ?? (b.Anchor - b.Facing * 30);
            foreach (var f in fighters)
                orders[f.EntityId] = Make(b, CombatStance.FallBack, f, null, safe, V3.Zero, "retreat!");
        }
        return orders;
    }

    private static Order Make(Battle b, CombatStance stance, KnightState k, long? target, V3? fallBack, V3 slotOffset, string why) => new()
    {
        Kind = OrderKind.Fight,
        Reason = why,
        TargetEntityId = target,
        Combat = new CombatOrder { BattleId = b.Id, Anchor = b.Anchor, Facing = b.Facing, SlotOffset = slotOffset, Stance = stance, TargetId = target, FallBackTo = fallBack }
    };

    /// <summary>Focus fire: prefer whoever is attacking a brother, then the most wounded, then the closest.</summary>
    private static Sighting? ChooseTarget(KnightState k, List<Sighting> hostiles, List<KnightState> fighters) =>
        hostiles.OrderBy(s =>
            k.Pos.HorizontalDistanceTo(s.Pos)
            - (s.TargetingEntityId is long t && fighters.Any(f => f.EntityId == t) ? 4 : 0)
            - 3 * (1 - s.Health / Math.Max(1, s.MaxHealth)))
        .FirstOrDefault();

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

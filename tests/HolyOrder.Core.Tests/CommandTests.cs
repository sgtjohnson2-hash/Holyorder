using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Learning;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

public class CommandTests
{
    private static KnightProfile P(long id, Estate e, Office o = Office.None) => new() { EntityId = id, Name = "Brother " + id, Estate = e, Office = o };

    private static KnightState Armed(long id, double x, double z = 0, double armour = 0.6, bool shield = true) => new()
    {
        EntityId = id, Pos = new V3(x, 100, z), Health = 15, MaxHealth = 15, ArmorCoverage = armour, HasShield = shield, FreeSlots = 4,
        Weapon = new WeaponProfile(WeaponClass.Polearm, "game:spear-generic-flint", 4, 3, 0, 1.0f, false, 0)
    };
    private static KnightState Bowman(long id, double x, double z = 0) => Make.Knight(id, x, z, w: new WeaponProfile(WeaponClass.Ranged, "game:bow-long", 5, 1, 30, 1.2f, true, 20));
    private static KnightState Rider(long id, double x, double z = 0) => new()
    {
        EntityId = id, Pos = new V3(x, 100, z), Health = 15, MaxHealth = 15, ArmorCoverage = 0.6, MountId = 1000 + id, FreeSlots = 4,
        Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1.0f, false, 0)
    };

    private static List<Sighting> Orcs(int n, double x, long? targeting = null)
    {
        var l = Enumerable.Range(0, n).Select(i => Make.Orc(100 + i, x + i % 3, i / 3, targeting)).ToList();
        foreach (var o in l) o.Stance = Stance.Unclean;
        return l;
    }

    [Fact]
    public void PlansFitWhatTheOrderCanField()
    {
        // Bowmen only: no wedge, no flanking party, no advance in line; they skirmish.
        var archers = BattleCommander.MixOf(Enumerable.Range(1, 6).Select(i => Bowman(i, i)).ToList());
        var a = Doctrine.Candidates(1.5, archers, false, false).ToList();
        Assert.Contains(BattlePlan.SkirmishKite, a);
        Assert.DoesNotContain(BattlePlan.WedgeCharge, a);
        Assert.DoesNotContain(BattlePlan.FixAndFlank, a);
        Assert.DoesNotContain(BattlePlan.CavalryCharge, a);

        // Unarmoured levy without shields or spears: no wedge (nobody to lead it), no shield ring.
        var levy = BattleCommander.MixOf(Enumerable.Range(1, 6).Select(i => Make.Knight(i, i, w: new WeaponProfile(WeaponClass.Melee, "game:club", 3, 2, 0, 1, false, 0))).ToList());
        var l = Doctrine.Candidates(1.0, levy, false, false).ToList();
        Assert.DoesNotContain(BattlePlan.WedgeCharge, l);
        Assert.DoesNotContain(BattlePlan.Schiltron, l);

        // Armoured spearmen with shields: wedge and schiltron are open to them.
        var foot = BattleCommander.MixOf(Enumerable.Range(1, 6).Select(i => Armed(i, i)).ToList());
        Assert.Contains(BattlePlan.WedgeCharge, Doctrine.Candidates(1.0, foot, false, false));
        Assert.Contains(BattlePlan.Schiltron, Doctrine.Candidates(1.0, foot, false, false));

        // Mostly horse: the charge.
        var horse = BattleCommander.MixOf(Enumerable.Range(1, 6).Select(i => i <= 4 ? Rider(i, i) : Armed(i, i)).ToList());
        Assert.Contains(BattlePlan.CavalryCharge, Doctrine.Candidates(1.2, horse, false, false));

        // Two men: no formations that need numbers.
        var pair = BattleCommander.MixOf(new List<KnightState> { Armed(1, 0), Armed(2, 1) });
        Assert.DoesNotContain(BattlePlan.FixAndFlank, Doctrine.Candidates(2, pair, false, false));
        Assert.DoesNotContain(BattlePlan.WedgeCharge, Doctrine.Candidates(2, pair, false, false));
    }

    [Fact]
    public void TheMarshalCommandsFromBehindTheLineAndShoutsThePlan()
    {
        var bc = new BattleCommander(new Rng(4)) { ResponseOvermatch = double.PositiveInfinity };
        var profiles = new Dictionary<long, KnightProfile>
        {
            [1] = P(1, Estate.Noble), [2] = P(2, Estate.Knight, Office.Marshal), [3] = P(3, Estate.Squire), [4] = P(4, Estate.Squire), [5] = P(5, Estate.Squire)
        };
        var knights = Enumerable.Range(1, 5).Select(i => Armed(i, i, 0)).ToList();
        var orders = bc.Tick(new WorldSnapshot { RealSeconds = 0, Knights = knights, Sightings = Orcs(3, 25) }, profiles, new Doctrine(), null, false, null, _ => { }, grandMasterId: 1);
        Assert.Equal(2, bc.Current!.Command.CommanderId); // the marshal outranks even the Grand Master in the field
        if (bc.Current.Plan != BattlePlan.WedgeCharge)
            Assert.Equal("commanding from behind the line", orders[2].Reason);
        Assert.Contains(bc.Shouts, s => s.Speaker == 2);
    }

    [Fact]
    public void ABearThatOnlyStandsAboutIsWatchedNotFoughtForEverButAnOrcIs()
    {
        var bc = new BattleCommander(new Rng(4));
        var profiles = Enumerable.Range(1, 5).ToDictionary(i => (long)i, i => P(i, Estate.Squire));
        var knights = Enumerable.Range(1, 5).Select(i => Armed(i, i, 0)).ToList();
        Sighting Bear(long? t = null) => new() { EntityId = 77, Code = "game:bear-male-brown", Pos = new V3(30, 100, 0), Health = 40, MaxHealth = 40,
            WeaponClass = WeaponClass.Melee, WeaponDamage = 6, GroupKey = "bear", TargetingEntityId = t, Stance = Stance.Unclean };
        var d = new Doctrine();
        bc.Tick(new WorldSnapshot { RealSeconds = 0, Knights = knights, Sightings = new() { Bear() } }, profiles, d, null, false, null, _ => { });
        Assert.NotNull(bc.Current);
        // A minute and more of it standing there, going for nobody: the men stand down.
        for (double t = 10; t <= 70; t += 10) bc.Tick(new WorldSnapshot { RealSeconds = t, Knights = knights, Sightings = new() { Bear() } }, profiles, d, null, false, null, _ => { });
        Assert.Empty(bc.Tick(new WorldSnapshot { RealSeconds = 90, Knights = knights, Sightings = new() { Bear() } }, profiles, d, null, false, null, _ => { }));
        Assert.Null(bc.Current);
        // It turns on one of them: a fight again.
        bc.Tick(new WorldSnapshot { RealSeconds = 95, Knights = knights, Sightings = new() { Bear(t: 2) } }, profiles, d, null, false, null, _ => { });
        Assert.NotNull(bc.Current);
        // Orcs are never let be.
        var bc2 = new BattleCommander(new Rng(4));
        for (double t = 0; t <= 90; t += 10)
        {
            bc2.Tick(new WorldSnapshot { RealSeconds = t, Knights = knights, Sightings = Orcs(1, 30) }, profiles, d, null, false, null, _ => { });
            Assert.NotNull(bc2.Current);
        }
    }

    [Fact]
    public void OrdersTravelByVoiceAndRelay()
    {
        var bc = new BattleCommander(new Rng(4)) { ResponseOvermatch = double.PositiveInfinity };
        var profiles = new Dictionary<long, KnightProfile>
        {
            [1] = P(1, Estate.Knight, Office.Marshal), [2] = P(2, Estate.Knight), [3] = P(3, Estate.Squire), [4] = P(4, Estate.Squire), [5] = P(5, Estate.Squire)
        };
        // 1 commands at x=0. 2 (a knight) stands 15 away and relays to 3 at 30. 4 is a squire at 15 who can't relay,
        // and 5 is 55 away, beyond everybody.
        var knights = new List<KnightState> { Armed(1, 0), Armed(2, 15), Armed(3, 30), Armed(4, 0, 15), Armed(5, 55) };
        var orcs = Orcs(3, 40, targeting: 5);
        bc.Tick(new WorldSnapshot { RealSeconds = 0, Knights = knights, Sightings = orcs }, profiles, new Doctrine(), null, false, null, _ => { });
        var hops = bc.Current!.Command.Hops;
        Assert.Equal(0, hops[1]);
        Assert.Equal(0, hops[2]);
        Assert.Equal(0, hops[4]);
        Assert.Equal(1, hops[3]); // passed on by Sir 2, a second later
        Assert.Equal(-1, hops[5]); // nobody within earshot
    }

    [Fact]
    public void ManOutOfTouchKeepsLastOrdersThenRalliesOnTheCommander()
    {
        var bc = new BattleCommander(new Rng(4)) { ResponseOvermatch = double.PositiveInfinity };
        var profiles = new Dictionary<long, KnightProfile> { [1] = P(1, Estate.Knight, Office.Marshal), [2] = P(2, Estate.Squire), [3] = P(3, Estate.Squire) };
        var d = new Doctrine();
        var orcs = Orcs(2, 30);
        var k = new List<KnightState> { Armed(1, 0), Armed(2, 2), Armed(3, 4) };
        var first = bc.Tick(new WorldSnapshot { RealSeconds = 0, Knights = k, Sightings = orcs }, profiles, d, null, false, null, _ => { });
        // Squire 3 wanders 40 blocks off (within the battle's reach, outside earshot).
        var k2 = new List<KnightState> { Armed(1, 0), Armed(2, 2), Armed(3, 4, 40) };
        var second = bc.Tick(new WorldSnapshot { RealSeconds = 1, Knights = k2, Sightings = orcs }, profiles, d, null, false, null, _ => { });
        Assert.Same(first[3], second[3]); // last orders
        var later = bc.Tick(new WorldSnapshot { RealSeconds = 20, Knights = k2, Sightings = orcs }, profiles, d, null, false, null, _ => { });
        Assert.Equal("out of touch: rallying on the commander", later[3].Reason);
    }

    [Fact]
    public void WhenTheCommanderFallsTheNextSeniorTakesOverAfterAPause()
    {
        var bc = new BattleCommander(new Rng(4)) { ResponseOvermatch = double.PositiveInfinity };
        var profiles = new Dictionary<long, KnightProfile>
        {
            [1] = P(1, Estate.Knight, Office.Marshal), [2] = P(2, Estate.Knight), [3] = P(3, Estate.Squire), [4] = P(4, Estate.Squire)
        };
        var d = new Doctrine();
        var orcs = Orcs(3, 20);
        bc.Tick(new WorldSnapshot { RealSeconds = 0, Knights = Enumerable.Range(1, 4).Select(i => Armed(i, i)).ToList(), Sightings = orcs }, profiles, d, null, false, null, _ => { });
        var survivors = Enumerable.Range(2, 3).Select(i => Armed(i, i)).ToList();
        bc.Tick(new WorldSnapshot { RealSeconds = 1, Knights = survivors, Sightings = orcs, Deaths = { new DeathReport(1, new V3(1, 100, 0), "orc", "orc", "slain") } }, profiles, d, null, false, null, _ => { });
        var c = bc.Current!.Command;
        Assert.Equal(2, c.CommanderId);
        Assert.Equal(1, c.CommandersLost);
        Assert.DoesNotContain(bc.Shouts, s => s.Text.Contains("I have command")); // a moment with no voice at all
        Assert.All(survivors, s => Assert.Equal(-1, c.Hops[s.EntityId])); // and no orders
        bc.Tick(new WorldSnapshot { RealSeconds = 3, Knights = survivors, Sightings = orcs }, profiles, d, null, false, null, _ => { });
        Assert.DoesNotContain(bc.Shouts, s => s.Text.Contains("I have command"));
        bc.Tick(new WorldSnapshot { RealSeconds = 5.5, Knights = survivors, Sightings = orcs }, profiles, d, null, false, null, _ => { });
        Assert.Contains(bc.Shouts, s => s.Speaker == 2 && s.Text.Contains("I have command"));
        Assert.Equal(0, bc.Current!.Command.Hops[2]);
    }

    [Fact]
    public void TheGrandMasterTakesCommandWhenTheMarshalFalls()
    {
        var bc = new BattleCommander(new Rng(4)) { ResponseOvermatch = double.PositiveInfinity };
        var profiles = new Dictionary<long, KnightProfile>
        {
            [1] = P(1, Estate.Noble), [2] = P(2, Estate.Knight, Office.Marshal), [3] = P(3, Estate.Noble), [4] = P(4, Estate.Noble), [5] = P(5, Estate.Knight)
        };
        profiles[3].Kills = 40; profiles[3].BattlesSurvived = 10;
        var d = new Doctrine();
        var orcs = Orcs(3, 20);
        bc.Tick(new WorldSnapshot { RealSeconds = 0, Knights = Enumerable.Range(1, 5).Select(i => Armed(i, i)).ToList(), Sightings = orcs }, profiles, d, null, false, null, _ => { }, grandMasterId: 1);
        var survivors = new[] { 1, 3, 4, 5 }.Select(i => Armed(i, i)).ToList();
        bc.Tick(new WorldSnapshot { RealSeconds = 1, Knights = survivors, Sightings = orcs }, profiles, d, null, false, null, _ => { }, grandMasterId: 1);
        Assert.Equal(1, bc.Current!.Command.CommanderId);
    }
}

/// <summary>
/// Whole battles, ticked second by second against a crude stand-in for the game: men walk 4 blocks/s (horse 8),
/// melee lands its weapon damage once per second within 2 blocks, arrows within range land 60% of the time.
/// Orcs walk at the nearest knight and hit for 3. It checks the brain end to end: a battle starts, is commanded,
/// is fought to a finish, and is learned from, with no exceptions and every man always under some order.
/// </summary>
public class BattleSimulationTests
{
    private sealed class Man
    {
        public long Id; public V3 Pos; public float Hp = 15; public WeaponProfile W = null!; public bool Horse; public double Armour = 0.5; public bool Shield;
        public KnightState State => new() { EntityId = Id, Pos = Pos, Health = Hp, MaxHealth = 15, Weapon = W, ArmorCoverage = Armour, HasShield = Shield, MountId = Horse ? 1000 + Id : null, FreeSlots = 4 };
    }

    private static V3 Step(V3 from, V3 to, double speed)
    {
        double d = from.HorizontalDistanceTo(to);
        return d <= speed ? new V3(to.X, from.Y, to.Z) : from + (to - from).HorizontalNormalized() * speed;
    }

    private static int lastLost;
    private static (BattleOutcome? outcome, BattleCommander bc, int ticks, int kills) Run(List<Man> ours, int orcs, Dictionary<long, KnightProfile> profiles, int seed, long? killCommanderAt = null)
    {
        var rng = new Random(seed);
        var bc = new BattleCommander(new Rng(seed)) { ResponseOvermatch = double.PositiveInfinity };
        var d = new Doctrine();
        var enemy = Enumerable.Range(0, orcs).Select(i => new Man { Id = 100 + i, Pos = new V3(30 + i % 4, 100, (i / 4) * 2 - 2), W = WeaponProfile.Unarmed }).ToList();
        BattleOutcome? outcome = null;
        int kills = 0, t;
        lastLost = 0;
        for (t = 0; t < 400 && outcome == null; t++)
        {
            var deaths = new List<DeathReport>(); var killed = new List<KillReport>();
            if (killCommanderAt == t && bc.Current?.Command.CommanderId is long cid && ours.FirstOrDefault(m => m.Id == cid) is Man boss) boss.Hp = 0;
            foreach (var m in ours.Where(m => m.Hp <= 0).ToList()) { ours.Remove(m); deaths.Add(new DeathReport(m.Id, m.Pos, "orc", "orc", "slain")); }
            var sightings = enemy.Select(e =>
            {
                var near = ours.OrderBy(o => o.Pos.HorizontalDistanceTo(e.Pos)).FirstOrDefault();
                return new Sighting { EntityId = e.Id, Code = "orcwarband:orc-grunt", Pos = e.Pos, Health = e.Hp, MaxHealth = 15, WeaponClass = WeaponClass.Melee,
                    WeaponDamage = 3, GroupKey = "orc", Stance = Stance.Unclean, TargetingEntityId = near?.Id };
            }).ToList();
            var snap = new WorldSnapshot { RealSeconds = t, Knights = ours.Select(m => m.State).ToList(), Sightings = sightings, Deaths = deaths };
            var orders = bc.Tick(snap, profiles, d, null, false, null, o => outcome = o);
            lastLost = Math.Max(lastLost, bc.Current?.Command.CommandersLost ?? 0);
            if (bc.Current != null && enemy.Count > 0)
                Assert.All(ours, m => Assert.True(orders.ContainsKey(m.Id), $"man {m.Id} has no order at t={t}"));

            foreach (var m in ours)
            {
                if (!orders.TryGetValue(m.Id, out var o) || o.Combat == null) continue;
                var c = o.Combat;
                var target = c.TargetId is long tid ? enemy.FirstOrDefault(e => e.Id == tid) : null;
                double speed = m.Horse ? 8 : 4;
                switch (c.Stance)
                {
                    case CombatStance.Engage or CombatStance.Charge or CombatStance.Pursue when target != null:
                        if (m.Pos.HorizontalDistanceTo(target.Pos) > 2) m.Pos = Step(m.Pos, target.Pos, speed);
                        else target.Hp -= m.W.Damage * (c.Stance == CombatStance.Charge ? 1.5f : 1f);
                        break;
                    case CombatStance.Shoot when target != null:
                        m.Pos = Step(m.Pos, c.SlotWorld, speed);
                        if (m.Pos.HorizontalDistanceTo(target.Pos) <= m.W.EffectiveRange && rng.NextDouble() < 0.6) target.Hp -= m.W.Damage;
                        break;
                    case CombatStance.FallBack or CombatStance.Rally when c.FallBackTo is V3 fb:
                        m.Pos = Step(m.Pos, fb, speed); break;
                    default:
                        m.Pos = Step(m.Pos, c.SlotWorld, speed); break;
                }
            }
            foreach (var e in enemy.Where(e => e.Hp <= 0).ToList()) { enemy.Remove(e); kills++; killed.Add(new KillReport(ours.FirstOrDefault()?.Id ?? 0, e.Id, "orc-grunt", "orc")); }
            foreach (var e in enemy)
            {
                var near = ours.OrderBy(o => o.Pos.HorizontalDistanceTo(e.Pos)).FirstOrDefault();
                if (near == null) break;
                if (e.Pos.HorizontalDistanceTo(near.Pos) > 2) e.Pos = Step(e.Pos, near.Pos, 3.5);
                else near.Hp -= (float)(3 * (1 - 0.4 * near.Armour) * (near.Shield ? 0.8 : 1));
            }
            // kills are reported on the next snapshot, like the mod does
            if (killed.Count > 0)
                bc.Tick(new WorldSnapshot { RealSeconds = t + 0.5, Knights = ours.Select(m => m.State).ToList(),
                    Sightings = enemy.Select(e => new Sighting { EntityId = e.Id, Code = "orcwarband:orc-grunt", Pos = e.Pos, Health = e.Hp, MaxHealth = 15, GroupKey = "orc", Stance = Stance.Unclean, WeaponDamage = 3 }).ToList(),
                    Kills = killed }, profiles, d, null, false, null, o => outcome = o);
            if (ours.Count == 0) break;
        }
        return (outcome, bc, t, kills);
    }

    private static WeaponProfile Spear => new(WeaponClass.Polearm, "game:spear-generic-copper", 5, 3, 0, 1.0f, false, 0);
    private static WeaponProfile Bow => new(WeaponClass.Ranged, "game:bow-long", 5, 1, 30, 1.2f, true, 20);

    private static Dictionary<long, KnightProfile> Host(int n) => Enumerable.Range(1, n).ToDictionary(i => (long)i,
        i => new KnightProfile { EntityId = i, Name = "Brother " + i, Estate = i == 1 ? Estate.Knight : i <= 3 ? Estate.Knight : Estate.Squire, Office = i == 1 ? Office.Marshal : Office.None });

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void FootAndBowsBeatASmallerWarbandAndLearn(int seed)
    {
        var ours = Enumerable.Range(1, 8).Select(i => new Man { Id = i, Pos = new V3(i % 4, 100, i / 4), W = i > 6 ? Bow : Spear, Shield = i <= 6, Armour = 0.6 }).ToList();
        var (outcome, bc, ticks, kills) = Run(ours, 5, Host(8), seed);
        Assert.NotNull(outcome);
        Assert.True(outcome!.Won, $"lost with plan {outcome.Plan} after {ticks}s");
        Assert.Equal(5, kills);
        Assert.Null(bc.Current);
    }

    [Fact]
    public void CavalryHostChargesAndWins()
    {
        var ours = Enumerable.Range(1, 6).Select(i => new Man { Id = i, Pos = new V3(i % 3, 100, i / 3), W = Spear, Horse = i <= 4, Armour = 0.7, Shield = true }).ToList();
        var (outcome, bc, _, _) = Run(ours, 4, Host(6), 5);
        Assert.NotNull(outcome);
        Assert.True(outcome!.Won);
    }

    [Fact]
    public void LosingTheCommanderMidBattleIsSurvivedAndRecorded()
    {
        var ours = Enumerable.Range(1, 8).Select(i => new Man { Id = i, Pos = new V3(i % 4, 100, i / 4), W = Spear, Shield = true, Armour = 0.6 }).ToList();
        var (outcome, bc, _, _) = Run(ours, 4, Host(8), 9, killCommanderAt: 4);
        Assert.Equal(1, lastLost); // the marshal fell and the next man took command
        Assert.NotNull(outcome);
        Assert.Null(bc.Current);
    }

}

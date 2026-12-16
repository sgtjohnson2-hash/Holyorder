using System;
using System.Collections.Generic;
using System.Linq;

using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Learning;

/// <summary>A battle plan the commander can pick. The geometry lives in Formations; this is the intent.</summary>
public enum BattlePlan
{
    LineHold,      // form line, let them come, ranged fire as they approach
    LineAdvance,   // form line, advance at walking pace keeping ranks
    WedgeCharge,   // wedge aimed at the weakest/most isolated enemy
    Schiltron,     // ring, used when outnumbered or facing fast flankers
    SkirmishKite,  // ranged harass, back off when melee closes
    FixAndFlank,   // line pins them, a third of the force hits the side
    FallBackToKeep, // withdraw to the castle and hold the gate
    CombinedArms,  // foot line holds, archers shoot over it, horse waits on a wing and charges the flank once they are pinned
    CavalryCharge, // the horse charges in a wedge, breaks through, wheels, rallies and charges again; foot follows up
    PikeAndShot    // gunners fire by ranks and reload behind the pikes/shields; foot screen closes only if rushed
}

/// <summary>What our side brings to a fight. Drives which plans make sense (you do not charge without horses).</summary>
public readonly record struct ArmsMix(double RangedShare, double CavalryShare, double FirearmShare, int Count)
{
    public static ArmsMix Foot(double rangedShare) => new(rangedShare, 0, 0, 0);
    /// <summary>Share of men fighting on foot with hand weapons (null: unknown, don't restrict).</summary>
    public double? FootShare { get; init; }
    /// <summary>Share carrying spears/pikes (a schiltron is a pike ring).</summary>
    public double? PikeShare { get; init; }
    /// <summary>Average armour coverage 0..1 (the wedge needs armoured men at its point).</summary>
    public double? Armour { get; init; }
    /// <summary>Share with shields.</summary>
    public double? Shields { get; init; }
}

/// <summary>Beta posterior for one (context, plan) pair. Thompson sampling picks plans.</summary>
public sealed class Arm
{
    public double Alpha { get; set; } = 1;
    public double Beta { get; set; } = 1;
    public int Uses { get; set; }
    public double Mean => Alpha / (Alpha + Beta);
}

/// <summary>
/// Everything the Order has learned. Persisted between server restarts.
/// Learning only changes decisions (which plan, when to retreat, how scared to be of whom, where not to go),
/// never stats. A veteran Order is smarter, not stronger.
/// </summary>
public sealed class Doctrine
{
    public int Version { get; set; } = 1;

    /// <summary>contextKey -> plan -> arm</summary>
    public Dictionary<string, Dictionary<BattlePlan, Arm>> PlanArms { get; set; } = new();

    /// <summary>Minimum estimated strength ratio (ours/theirs) before we choose to attack rather than hold or avoid.</summary>
    public double EngageRatio { get; set; } = 1.1;
    /// <summary>Health fraction at which a knight rotates out of the front rank.</summary>
    public double RetreatHealth { get; set; } = 0.35;
    /// <summary>How eagerly the Order invests in walls vs. other work. Rises when the home is attacked.</summary>
    public double FortifyUrgency { get; set; } = 1.0;
    /// <summary>Learned multiplier on our estimate of each enemy group's fighting strength. 1 = take stats at face value.</summary>
    public Dictionary<string, double> ThreatFactor { get; set; } = new();
    /// <summary>Weights for picking a castle site, adjusted when the chosen site performs badly.</summary>
    public Dictionary<string, double> SiteWeights { get; set; } = new()
    {
        ["flatness"] = 1.0, ["elevation"] = 0.6, ["water"] = 0.8, ["wood"] = 0.7, ["stone"] = 0.7, ["danger"] = 1.2
    };
    public DangerMap Danger { get; set; } = new();
    public List<string> Chronicle { get; set; } = new();
    public int BattlesFought { get; set; }
    public int BattlesWon { get; set; }

    /// <summary>
    /// Sworn enemies. The Order will accept slightly worse odds against them and seeks them out for crusade first.
    /// Hatred moves the threshold a little; it does not make the Order stupid.
    /// </summary>
    public List<string> HatedGroups { get; set; } = new() { "orc*", "*orc", "ork*", "uruk*", "*goblin*", "thrall", "crawler", "warg", "warboar" };
    public bool IsHated(string group) => HatedGroups.Any(h => Glob.Match(h, group)) || IsAbomination(group);

    /// <summary>
    /// The walking dead of the server's other mods (Fantasy Creatures skeletons, Primitive Survival's living dead,
    /// Runelore's risen). A holy order holds them unclean whatever its saved doctrine lists, so old saves get them too.
    /// "risen serfs" (a rising) is not "risen": globs match the whole group key.
    /// </summary>
    public static readonly string[] Abominations = { "skeleton*", "surface_skeleton", "livingdead", "skullofthedead", "risen" };
    public static bool IsAbomination(string group) => Abominations.Any(h => Glob.Match(h, group));
    public double EngageRatioVs(string group) => EngageRatio - (IsHated(group) ? 0.15 : 0);

    public double ThreatOf(string group) => ThreatFactor.TryGetValue(group, out var v) ? v : 1.0;

    public static string ContextKey(string enemyGroup, double ratio, double enemyRangedShare, bool nearHome, string ourArms = "")
    {
        string r = ratio < 0.7 ? "outnumbered" : ratio < 1.3 ? "even" : "superior";
        string rg = enemyRangedShare > 0.3 ? "ranged" : "melee";
        return $"{enemyGroup}|{r}|{rg}|{(nearHome ? "home" : "field")}{(ourArms.Length > 0 ? "|" + ourArms : "")}";
    }

    /// <summary>Plans that make sense at all in a context. Knowledge, not learning: you don't kite without bows.</summary>
    public static IEnumerable<BattlePlan> Candidates(double ratio, double ourRangedShare, bool nearHome, bool haveKeep) =>
        Candidates(ratio, ArmsMix.Foot(ourRangedShare), nearHome, haveKeep);

    /// <summary>
    /// The plans this host can actually carry out, from what it fields: no charge without horses, no pike ring
    /// without pikes or shields, no wedge without armoured men to lead it, no flanking party from a handful.
    /// </summary>
    public static IEnumerable<BattlePlan> Candidates(double ratio, ArmsMix mix, bool nearHome, bool haveKeep)
    {
        double ourRangedShare = mix.RangedShare;
        double foot = mix.FootShare ?? 1, pikes = mix.PikeShare ?? 1, armour = mix.Armour ?? 1, shields = mix.Shields ?? 1;
        if (mix.Count is > 0 and < 3)
        {
            // A handful of men: stand together, shoot if they can, or get behind the walls.
            yield return BattlePlan.LineHold;
            if (ourRangedShare >= 0.3) yield return BattlePlan.SkirmishKite;
            if (haveKeep) yield return BattlePlan.FallBackToKeep;
            yield break;
        }
        // Combined arms needs at least two of the three arms in useful numbers.
        int arms = (mix.RangedShare >= 0.2 ? 1 : 0) + (mix.CavalryShare >= 0.15 ? 1 : 0) + (1 - mix.RangedShare - mix.CavalryShare >= 0.25 ? 1 : 0);
        if (arms >= 2 && mix.Count >= 4) yield return BattlePlan.CombinedArms;
        if (mix.CavalryShare >= 0.3 && ratio >= 0.8) yield return BattlePlan.CavalryCharge;
        // Shot needs a screen of pikes or shields to stand behind; without one, gunners skirmish.
        if (mix.FirearmShare >= 0.25 && (foot >= 0.2 || mix.CavalryShare >= 0.2)) yield return BattlePlan.PikeAndShot;
        yield return BattlePlan.LineHold;
        if (foot + mix.CavalryShare >= 0.4) yield return BattlePlan.LineAdvance;
        if (ratio >= 0.9 && foot >= 0.5 && armour >= 0.34) yield return BattlePlan.WedgeCharge;
        if (ratio >= 1.2 && foot >= 0.4 && (mix.Count == 0 || mix.Count >= 5)) yield return BattlePlan.FixAndFlank;
        if (ratio < 1.2 && (pikes >= 0.25 || shields >= 0.5)) yield return BattlePlan.Schiltron;
        if (ourRangedShare >= 0.3) yield return BattlePlan.SkirmishKite;
        if (haveKeep && (nearHome || ratio < 0.8)) yield return BattlePlan.FallBackToKeep;
    }

    /// <summary>Prior knowledge: what a sensible marshal would try first before having any experience.</summary>
    private static (double a, double b) Prior(BattlePlan plan, double ratio, double ourRangedShare, bool nearHome) => plan switch
    {
        BattlePlan.LineHold => (2, 1.5),
        BattlePlan.LineAdvance => ratio >= 1 ? (2, 1.5) : (1, 2),
        BattlePlan.WedgeCharge => ratio >= 1.3 ? (2.5, 1.2) : (1, 1.5),
        BattlePlan.FixAndFlank => (2, 1.2),
        BattlePlan.Schiltron => ratio < 0.8 ? (2.5, 1.2) : (1, 1.5),
        BattlePlan.SkirmishKite => ourRangedShare >= 0.5 ? (2.5, 1.2) : (1.2, 1.5),
        BattlePlan.FallBackToKeep => nearHome ? (2.5, 1) : (1.5, 1.5),
        // Drill-book knowledge: combined arms is the doctrine of every successful medieval and early modern army.
        BattlePlan.CombinedArms => (3, 1.2),
        BattlePlan.CavalryCharge => ratio >= 1.2 ? (2.8, 1.2) : (1.6, 1.5),
        BattlePlan.PikeAndShot => (3, 1.2),
        _ => (1, 1)
    };

    public BattlePlan ChoosePlan(Rng rng, string context, double ratio, double ourRangedShare, bool nearHome, bool haveKeep) =>
        ChoosePlan(rng, context, ratio, ArmsMix.Foot(ourRangedShare), nearHome, haveKeep);

    public BattlePlan ChoosePlan(Rng rng, string context, double ratio, ArmsMix mix, bool nearHome, bool haveKeep)
    {
        double ourRangedShare = mix.RangedShare;
        if (!PlanArms.TryGetValue(context, out var arms)) PlanArms[context] = arms = new();
        BattlePlan best = BattlePlan.LineHold;
        double bestSample = -1;
        foreach (var plan in Candidates(ratio, mix, nearHome, haveKeep))
        {
            if (!arms.TryGetValue(plan, out var arm))
            {
                var (a, b) = Prior(plan, ratio, ourRangedShare, nearHome);
                arms[plan] = arm = new Arm { Alpha = a, Beta = b };
            }
            double s = rng.Beta(arm.Alpha, arm.Beta);
            if (s > bestSample) { bestSample = s; best = plan; }
        }
        return best;
    }

    /// <summary>
    /// Learn from a finished engagement. Reward is in [0,1]: 1 = decisive cheap win, 0 = rout.
    /// Also updates threat estimates and the willingness to engage.
    /// </summary>
    public void LearnFromBattle(BattleOutcome o)
    {
        BattlesFought++;
        if (o.Won) BattlesWon++;

        if (!PlanArms.TryGetValue(o.ContextKey, out var arms)) PlanArms[o.ContextKey] = arms = new();
        if (!arms.TryGetValue(o.Plan, out var arm)) arms[o.Plan] = arm = new Arm();
        double r = o.Reward;
        arm.Alpha += r;
        arm.Beta += 1 - r;
        arm.Uses++;
        // Forget slowly so the Order can adapt if the enemy changes tactics (the orc player will iterate too).
        if (arm.Alpha + arm.Beta > 40) { arm.Alpha *= 0.9; arm.Beta *= 0.9; }

        // Threat calibration: compare damage actually taken per enemy to what we predicted.
        if (o.PredictedDamageTaken > 0.5)
        {
            double surprise = Math.Clamp(o.DamageTaken / o.PredictedDamageTaken, 0.33, 3.0);
            double old = ThreatOf(o.EnemyGroup);
            ThreatFactor[o.EnemyGroup] = Math.Clamp(old * Math.Pow(surprise, 0.25), 0.4, 4.0);
            if (surprise > 1.6) Note($"The {o.EnemyGroup} fought harder than we judged. We will respect them more.");
            if (surprise < 0.6) Note($"The {o.EnemyGroup} were weaker than we feared.");
        }

        // Willingness to engage. Lost after choosing to attack: be more careful. Cheap wins at low odds: be bolder.
        if (o.WeInitiated && !o.Won) EngageRatio = Math.Min(2.5, EngageRatio + 0.1);
        else if (o.Won && o.StartRatio < EngageRatio && o.OurDeaths == 0) EngageRatio = Math.Max(0.7, EngageRatio - 0.05);

        // Retreat threshold. Many deaths with no one pulling back: pull back earlier. Lost because men left the line: hold longer.
        if (o.OurDeaths > 0 && o.RotationsToRear == 0) RetreatHealth = Math.Min(0.6, RetreatHealth + 0.04 * o.OurDeaths);
        else if (!o.Won && o.RotationsToRear > o.OurFighters / 2) RetreatHealth = Math.Max(0.15, RetreatHealth - 0.03);

        if (o.NearHome && o.OurDeaths > 0) FortifyUrgency = Math.Min(3, FortifyUrgency + 0.25 * o.OurDeaths);

        Note($"Battle vs {o.EnemyGroup} ({o.ContextKey.Split('|')[1]}), plan {o.Plan}: " +
             $"{(o.Won ? "victory" : "defeat")}, lost {o.OurDeaths}, slew {o.EnemyDeaths}. Plan score now {arm.Mean:0.00}.");
    }

    public void LearnFromDeath(V3 where, string cause, double nowDays)
    {
        Danger.Add(where, 1.0, nowDays);
        if (cause == "fall") Note("A brother fell to his death. We will keep away from cliffs there.");
        if (cause == "drown") Note("A brother drowned. Deep water is to be avoided.");
    }

    public void LearnFromRaidOnHome(string group, int ourDeaths)
    {
        FortifyUrgency = Math.Min(3, FortifyUrgency + 0.3 + 0.2 * ourDeaths);
        SiteWeights["elevation"] = Math.Min(2, SiteWeights["elevation"] + 0.05);
        Note($"The {group} struck at our home. Walls before comfort.");
    }

    public void Note(string text)
    {
        Chronicle.Add(text);
        if (Chronicle.Count > 200) Chronicle.RemoveRange(0, Chronicle.Count - 200);
    }
}

public sealed class BattleOutcome
{
    public string ContextKey { get; init; } = "";
    public string EnemyGroup { get; init; } = "";
    public BattlePlan Plan { get; init; }
    public bool Won { get; init; }
    public bool WeInitiated { get; init; }
    public bool NearHome { get; init; }
    public double StartRatio { get; init; }
    public int OurFighters { get; init; }
    public int OurDeaths { get; init; }
    public int EnemyFighters { get; init; }
    public int EnemyDeaths { get; init; }
    public double DamageTaken { get; init; }
    public double DamageDealt { get; init; }
    public double PredictedDamageTaken { get; init; }
    public int RotationsToRear { get; init; }
    public IReadOnlyCollection<long> Participants { get; init; } = Array.Empty<long>();
    public V3? Where { get; init; }

    /// <summary>Win matters most, then cost. Kills matter a little: killing is not the goal, holding is.</summary>
    public double Reward
    {
        get
        {
            double lossShare = OurFighters == 0 ? 0 : (double)OurDeaths / OurFighters;
            double killShare = EnemyFighters == 0 ? 0 : (double)EnemyDeaths / EnemyFighters;
            double r = (Won ? 0.6 : 0.0) + 0.25 * (1 - lossShare) + 0.15 * killShare;
            return Math.Clamp(r, 0, 1);
        }
    }
}

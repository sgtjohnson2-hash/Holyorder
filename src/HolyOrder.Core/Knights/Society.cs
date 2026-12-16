using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Learning;

namespace HolyOrder.Core.Knights;

/// <summary>
/// The feudal side of the Order: who is a serf, who is taken as squire, who earns the accolade, who is raised to
/// lord a holding. Promotions are earned by service and need real gear in the armoury; none of them changes stats.
/// A knight is no stronger than a serf with the same sword; he is just trusted with it.
/// </summary>
public static class Society
{
    /// <summary>Wanted share of fighters (men-at-arms, sergeants, squires, knights, nobles) given the threat level. The rest work the land.</summary>
    public static double DesiredFighterShare(double threat) => Math.Clamp(0.25 + 0.1 * threat, 0.25, 0.7);

    public const int BattlesForAccolade = 2;
    public const int KillsForAccolade = 3;
    public const double DaysAsSquireForAccolade = 3;
    public const int ServiceForNobility = 30;

    /// <summary>
    /// Applies promotions for this tick. Needs to know whether the armoury can equip a new knight
    /// (a knight without arms is not dubbed) and how many holdings need a lord.
    /// </summary>
    public static void Update(Dictionary<long, KnightProfile> members, long? grandMasterId, double threat, bool armouryCanEquip,
        IList<string> holdingsWithoutLord, double nowDays, Doctrine chronicle)
    {
        if (members.Count == 0) return;

        // The Grand Master is always the first noble.
        if (grandMasterId is long gm && members.TryGetValue(gm, out var master) && master.Estate != Estate.Noble)
        {
            master.Estate = Estate.Noble;
            master.Title = "Grand Master";
            master.EstateSinceDays = nowDays;
        }

        // Serf -> Man-at-arms: when the Order needs more fighting men, the boldest serf is taken into paid service.
        int fighters = members.Values.Count(m => m.IsFighter);
        double want = DesiredFighterShare(threat) * members.Values.Count(m => m.Adult); // children don't count
        // Only with arms to give him (bench0898: serfs taken into lances in the middle of a bear attack fought it with a
        // hoe). A man-at-arms with nothing in his hands is a serf who will die standing in the line.
        if (fighters < want && armouryCanEquip)
        {
            var serf = members.Values.Where(m => m.Estate == Estate.Serf && m.IsAdult)
                .OrderByDescending(m => m.Traits.Courage + m.Traits.Zeal + m.Traits.Discipline * 0.5 + m.Kills * 0.3).FirstOrDefault();
            if (serf != null)
            {
                serf.Estate = Estate.ManAtArms;
                serf.EstateSinceDays = nowDays;
                serf.ServesKnightId = LordWithRoom(members, serf.FiefName)?.EntityId;
                var lord = serf.ServesKnightId is long l ? members[l] : null;
                chronicle.Note($"{serf.FirstName} leaves the plough and takes up arms{(lord != null ? " in the lance of " + lord.Styled : "")}.");
            }
        }

        // Each knight takes one squire: a promising man-at-arms (or, failing that, a serf lad).
        foreach (var knight in members.Values.Where(m => m.Estate.IsLord()).ToList())
        {
            if (members.Values.Any(s => s.Estate == Estate.Squire && s.ServesKnightId == knight.EntityId)) continue;
            var lad = members.Values.Where(m => m.Estate == Estate.ManAtArms && m.IsAdult)
                          .OrderByDescending(m => (m.ServesKnightId == knight.EntityId ? 2 : 0) + m.Traits.Discipline + m.Traits.Piety + m.BattlesSurvived * 0.5).FirstOrDefault();
            if (lad == null) break;
            lad.Estate = Estate.Squire;
            lad.EstateSinceDays = nowDays;
            lad.ServesKnightId = knight.EntityId;
            chronicle.Note($"{lad.FirstName} is made squire to {knight.Styled}.");
        }

        // Man-at-arms -> Sergeant: one for every four men-at-arms, the steadiest veteran. Sergeants pass on orders.
        int men = members.Values.Count(m => m.Estate == Estate.ManAtArms);
        int sergeants = members.Values.Count(m => m.Estate == Estate.Sergeant);
        if (men >= 3 && sergeants < (men + 3) / 4)
        {
            var vet = members.Values.Where(m => m.Estate == Estate.ManAtArms && m.BattlesSurvived >= 1)
                .OrderByDescending(m => m.Traits.Discipline * 3 + m.BattlesSurvived + m.Kills * 0.5).FirstOrDefault();
            if (vet != null)
            {
                vet.Estate = Estate.Sergeant;
                vet.EstateSinceDays = nowDays;
                chronicle.Note($"{vet.FirstName} is made sergeant. The men will hear the orders through him.");
            }
        }

        // Squire -> Knight: the accolade, after proving himself, and only if there are arms to give him.
        // A man-at-arms or sergeant of great deeds may be knighted on the field, but the bar is higher.
        if (armouryCanEquip)
        {
            var worthy = members.Values.Where(m => m.Estate == Estate.Squire && nowDays - m.EstateSinceDays >= DaysAsSquireForAccolade
                                                   && (m.BattlesSurvived >= BattlesForAccolade || m.Kills >= KillsForAccolade))
                .OrderByDescending(m => m.BattlesSurvived * 2 + m.Kills).FirstOrDefault()
                ?? members.Values.Where(m => m.Estate is Estate.ManAtArms or Estate.Sergeant
                                             && m.BattlesSurvived >= BattlesForAccolade * 2 && m.Kills >= KillsForAccolade * 2)
                .OrderByDescending(m => m.BattlesSurvived * 2 + m.Kills).FirstOrDefault();
            if (worthy != null)
            {
                bool squire = worthy.Estate == Estate.Squire;
                worthy.Estate = Estate.Knight;
                worthy.EstateSinceDays = nowDays;
                worthy.ServesKnightId = null;
                chronicle.Note(squire ? $"{worthy.FirstName} kneels a squire and rises Sir {worthy.Name}. Deus vult."
                                      : $"For his deeds, {worthy.FirstName} of the common soldiers is knighted on the field: Sir {worthy.Name}.");
            }
        }

        // Knight -> Noble: a veteran is given a holding that has no lord (a village or an outpost).
        foreach (var holding in holdingsWithoutLord)
        {
            var veteran = members.Values.Where(m => m.Estate == Estate.Knight && m.BattlesSurvived * 3 + m.Kills >= ServiceForNobility)
                .OrderByDescending(m => m.BattlesSurvived * 3 + m.Kills + m.Traits.Piety).FirstOrDefault();
            if (veteran == null) break;
            veteran.Estate = Estate.Noble;
            veteran.Title = "Lord of " + holding;
            veteran.EstateSinceDays = nowDays;
            chronicle.Note($"Sir {veteran.Name} is raised to the nobility as Lord of {holding}.");
        }

        // Retainers whose lord is gone (dead, or himself raised) swear to a lord with room in his lance.
        foreach (var r in members.Values.Where(m => m.Estate.IsRetainer() && (m.ServesKnightId is not long sk || !members.TryGetValue(sk, out var lk) || !lk.Estate.IsLord())))
        {
            var lord = r.Estate == Estate.Squire
                ? members.Values.Where(m => m.Estate.IsLord() && m.FiefName == r.FiefName && !members.Values.Any(s => s.Estate == Estate.Squire && s.ServesKnightId == m.EntityId)).FirstOrDefault()
                : LordWithRoom(members, r.FiefName);
            if (lord == null && r.Estate == Estate.Squire) lord = LordWithRoom(members, r.FiefName);
            r.ServesKnightId = lord?.EntityId;
        }
        // Serfs owe no lance service; sworn lords that vanished are cleared.
        foreach (var m in members.Values.Where(m => m.Estate == Estate.Serf || m.Estate.IsLord())) m.ServesKnightId = null;
    }

    /// <summary>Men-at-arms and sergeants in one knight's lance, besides his squire.</summary>
    public const int LanceSize = 4;

    /// <summary>The lord whose lance has the most room (ties: the senior). Null if every lance is full or there are no lords.</summary>
    public static KnightProfile? LordWithRoom(Dictionary<long, KnightProfile> members, string? fief = null)
    {
        int Sworn(KnightProfile k) => members.Values.Count(s => s.ServesKnightId == k.EntityId && s.Estate is Estate.ManAtArms or Estate.Sergeant);
        // A man swears to a lord who lives where he does; if there is none there, to any lord.
        var here = members.Values.Where(m => m.Estate.IsLord() && m.FiefName == fief).ToList();
        if (here.Count == 0) here = members.Values.Where(m => m.Estate.IsLord()).ToList();
        return here
            .Select(k => (k, n: Sworn(k))).Where(x => x.n < LanceSize)
            .OrderBy(x => x.n).ThenByDescending(x => x.k.Estate.Rank()).Select(x => x.k).FirstOrDefault()
            // every lance full: the overflow serves in the Grand Master's (or senior lord's) household
            ?? here.OrderByDescending(m => m.Estate.Rank()).FirstOrDefault();
    }

    /// <summary>Lances as the brain sees them: lord id -> sworn men (squire first).</summary>
    public static Dictionary<long, List<KnightProfile>> Lances(Dictionary<long, KnightProfile> members) =>
        members.Values.Where(m => m.Estate.IsLord()).ToDictionary(l => l.EntityId,
            l => members.Values.Where(m => m.ServesKnightId == l.EntityId).OrderByDescending(m => m.Estate == Estate.Squire).ThenByDescending(m => m.Estate.Rank()).ToList());

    /// <summary>Fills empty offices with the best-suited member of the right estate.</summary>
    public static void AssignOffices(Dictionary<long, KnightProfile> members, long? grandMasterId, Doctrine chronicle)
    {
        void Fill(Office office, Func<KnightProfile, bool> eligible, Func<KnightProfile, double> score, string announce)
        {
            var holder = members.Values.FirstOrDefault(m => m.Office == office);
            if (holder != null && eligible(holder)) return;
            if (holder != null) holder.Office = Office.None;
            var pick = members.Values.Where(m => m.Office == Office.None && m.EntityId != grandMasterId && eligible(m)).OrderByDescending(score).FirstOrDefault();
            if (pick == null) return;
            pick.Office = office;
            chronicle.Note(string.Format(announce, pick.Styled));
        }
        Fill(Office.Marshal, m => m.Estate is Estate.Knight or Estate.Noble, m => m.BattlesSurvived * 2 + m.Kills + m.Traits.Courage * 3, "{0} is named Marshal of the host.");
        Fill(Office.Steward, m => m.Estate is Estate.Knight or Estate.Noble or Estate.Squire, m => m.Traits.Diligence * 3 + m.Traits.Discipline, "{0} is named Steward and keeps the castle when the Grand Master rides out.");
        bool priests = members.Values.Any(x => x.Clergy >= ClergyRank.Priest);
        Fill(Office.Chaplain, m => priests ? m.Clergy >= ClergyRank.Priest : m.Estate != Estate.Serf && m.Adult, m => m.Traits.Piety * 4 + (int)m.Clergy, "{0} is named Chaplain and keeps the hours.");
        Fill(Office.Reeve, m => m.Estate == Estate.Serf, m => m.Traits.Diligence * 3 + m.PracticeIn("farm") * 0.05, "The serfs choose {0} as their reeve.");
        // The lesser household offices, once the Order is big enough to need them.
        int adults = members.Values.Count(m => m.Adult);
        if (adults < 24) return; // a small Order makes do with four officers
        bool Lord(KnightProfile m) => m.Estate is Estate.Knight or Estate.Noble && m.Adult && m.Clergy == ClergyRank.None && !m.Ranger;
        Fill(Office.Seneschal, m => m.Estate == Estate.Noble && Lord(m), m => m.Traits.Discipline * 3 + m.Traits.Diligence * 2 + m.Renown * 0.02, "{0} is named Seneschal: he keeps the household and sits in the Grand Master's place.");
        Fill(Office.Constable, Lord, m => m.Traits.Discipline * 3 + m.Traits.Courage + m.BattlesSurvived, "{0} is named Constable and holds the gate and the garrison.");
        Fill(Office.Chamberlain, m => (Lord(m) || m.Estate == Estate.Squire) && m.Adult, m => m.Traits.Diligence * 3 + m.Traits.Piety, "{0} is named Chamberlain and keeps the stores.");
        if (adults < 40) return;
        Fill(Office.Almoner, m => m.Adult && m.Estate != Estate.Serf && (m.Clergy != ClergyRank.None || m.Traits.Piety > 0.6), m => m.Traits.Piety * 4 + (int)m.Clergy, "{0} is named Almoner: the hungry and the poor are his charge.");
        Fill(Office.Herald, m => m.Adult && m.Estate.Rank() >= Estate.Squire.Rank() && m.Clergy == ClergyRank.None, m => m.Traits.Curiosity * 2 + m.Traits.Discipline + m.PracticeIn("ride") * 0.05, "{0} is named Herald and carries word between the lords.");
        Fill(Office.MasterOfHorse, m => m.Adult && m.Estate != Estate.Serf && m.Clergy == ClergyRank.None, m => m.PracticeIn("ride") * 0.1 + m.PracticeIn("herd") * 0.1 + m.Traits.Diligence, "{0} is named Master of the Horse and keeps the stables.");
    }

    /// <summary>What each office is for: its holder is drawn to that work above others.</summary>
    public static double OfficeAffinity(Office o, string label) => o switch
    {
        Office.Reeve when label.StartsWith("Farm") => 1.4,
        Office.Steward when label.Contains("craft") || label.StartsWith("Build") || label.StartsWith("Works") => 1.4,
        Office.Seneschal when label.StartsWith("Build") || label.StartsWith("Works") || label.StartsWith("Materials") => 1.3,
        Office.Constable when label == "Castle guard" || label.StartsWith("Patrol") => 1.6,
        Office.Chamberlain when label.Contains("craft") || label.StartsWith("Make") || label.Contains("stockpile") => 1.35,
        Office.Almoner when label == "Forage" || label.Contains("gather food") || label.StartsWith("Hunt") => 1.5,
        Office.Herald when label.StartsWith("Ride with a letter") => 1.8,
        Office.MasterOfHorse when label.StartsWith("Bring in") || label.Contains("herd") || label.Contains("mount") => 1.8,
        _ => 1
    };


    public static bool IsLabour(string jobLabel) =>
        jobLabel.StartsWith("Farm") || jobLabel.StartsWith("Forage") || jobLabel.Contains("gather") || jobLabel.StartsWith("Build")
        || jobLabel.StartsWith("Materials") || jobLabel.StartsWith("Logs") || jobLabel.Contains("craft") || jobLabel.StartsWith("Make");

    /// <summary>
    /// Week-work: serfs owe the lord labour on roughly three days in six (castle works and demesne fields);
    /// on the other days they work their own strips and gather for their households.
    /// </summary>
    public static bool IsDemesneDay(int day) => (day % 7) is 0 or 2 or 4;
    public static bool IsSabbath(int day) => day % 7 == 6;

    public static double WeekWorkFactor(Estate e, int day, string jobLabel)
    {
        if (e != Estate.Serf) return 1;
        bool castleWork = (jobLabel.StartsWith("Build") && !jobLabel.Contains("Cottage")) || jobLabel.StartsWith("Materials") || jobLabel.Contains("demesne") || jobLabel.Contains("boon");
        bool ownWork = jobLabel.Contains("Cottage") || jobLabel.Contains("own strips") || jobLabel.StartsWith("Forage") || jobLabel.StartsWith("Logs for");
        if (jobLabel.Contains("boon")) return 1.6; // everyone reaps at harvest
        return IsDemesneDay(day) ? (castleWork ? 1.5 : ownWork ? 0.6 : 1) : (ownWork ? 1.5 : castleWork ? 0.5 : 1);
    }

    /// <summary>How much each estate likes each kind of work. Multiplies job affinity.</summary>
    public static double WorkAffinity(Estate e, string jobLabel)
    {
        bool labour = jobLabel.StartsWith("Farm") || jobLabel.StartsWith("Forage") || jobLabel.Contains("gather") || jobLabel.StartsWith("Build") || jobLabel.StartsWith("Materials") || jobLabel.StartsWith("Logs");
        bool craft = jobLabel.Contains("craft");
        bool martial = jobLabel.StartsWith("Patrol") || jobLabel.StartsWith("Hunt") || jobLabel.StartsWith("Crusade") || jobLabel.StartsWith("Scout");
        return e switch
        {
            Estate.Serf => labour ? 1.5 : craft ? 1.1 : martial ? (jobLabel.StartsWith("Hunt") ? 0.6 : 0.15) : 1,
            Estate.ManAtArms => labour ? 0.8 : craft ? 0.9 : martial ? 1.4 : 1,
            Estate.Burgher => labour ? 0.6 : craft ? 1.6 : martial ? 0.2 : jobLabel.StartsWith("Trade") || jobLabel.StartsWith("Carry") ? 1.4 : 1,
            Estate.Sergeant => labour ? 0.6 : craft ? 0.8 : martial ? 1.5 : 1,
            Estate.Squire => labour ? 1.0 : craft ? 1.0 : martial ? 1.1 : 1,
            Estate.Knight => labour ? 0.45 : craft ? 0.8 : martial ? 1.6 : 1,
            Estate.Noble => labour ? 0.2 : craft ? 0.5 : martial ? 1.3 : 1,
            _ => 1
        };
    }
}

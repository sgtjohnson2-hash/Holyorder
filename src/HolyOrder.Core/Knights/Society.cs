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
    /// <summary>Wanted share of fighters (squires + knights + nobles) given the threat level. The rest work the land.</summary>
    public static double DesiredFighterShare(double threat) => Math.Clamp(0.35 + 0.1 * threat, 0.35, 0.7);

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

        // Serf -> Squire: when the Order needs more fighting men, take the boldest serf into service under a knight.
        int fighters = members.Values.Count(m => m.IsFighter);
        double want = DesiredFighterShare(threat) * members.Count;
        if (fighters < want)
        {
            var serf = members.Values.Where(m => m.Estate == Estate.Serf)
                .OrderByDescending(m => m.Traits.Courage + m.Traits.Zeal + m.Traits.Discipline * 0.5 + m.Kills * 0.3).FirstOrDefault();
            if (serf != null)
            {
                serf.Estate = Estate.Squire;
                serf.EstateSinceDays = nowDays;
                var lord = members.Values.Where(m => m.Estate is Estate.Knight or Estate.Noble)
                    .OrderBy(k => members.Values.Count(s => s.ServesKnightId == k.EntityId)).FirstOrDefault();
                serf.ServesKnightId = lord?.EntityId;
                chronicle.Note($"{serf.Name.Split(' ')[0]} is taken from the fields to serve as squire{(lord != null ? " to " + lord.Styled : "")}.");
            }
        }

        // Squire -> Knight: the accolade, after proving himself, and only if there are arms to give him.
        if (armouryCanEquip)
        {
            var worthy = members.Values.Where(m => m.Estate == Estate.Squire && nowDays - m.EstateSinceDays >= DaysAsSquireForAccolade
                                                   && (m.BattlesSurvived >= BattlesForAccolade || m.Kills >= KillsForAccolade))
                .OrderByDescending(m => m.BattlesSurvived * 2 + m.Kills).FirstOrDefault();
            if (worthy != null)
            {
                worthy.Estate = Estate.Knight;
                worthy.EstateSinceDays = nowDays;
                worthy.ServesKnightId = null;
                chronicle.Note($"{worthy.Name.Split(' ')[0]} kneels a squire and rises Sir {worthy.Name}. Deus vult.");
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

        // Orphaned squires find a new knight.
        foreach (var sq in members.Values.Where(m => m.Estate == Estate.Squire && (m.ServesKnightId == null || !members.ContainsKey(m.ServesKnightId.Value))))
            sq.ServesKnightId = members.Values.Where(m => m.Estate is Estate.Knight or Estate.Noble).Select(m => (long?)m.EntityId).FirstOrDefault();
    }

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
        Fill(Office.Chaplain, m => m.Estate != Estate.Serf, m => m.Traits.Piety * 4, "{0} is named Chaplain and keeps the hours.");
        Fill(Office.Reeve, m => m.Estate == Estate.Serf, m => m.Traits.Diligence * 3 + m.PracticeIn("farm") * 0.05, "The serfs choose {0} as their reeve.");
    }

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
            Estate.Squire => labour ? 1.0 : craft ? 1.0 : martial ? 1.1 : 1,
            Estate.Knight => labour ? 0.45 : craft ? 0.8 : martial ? 1.6 : 1,
            Estate.Noble => labour ? 0.2 : craft ? 0.5 : martial ? 1.3 : 1,
            _ => 1
        };
    }
}

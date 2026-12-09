using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Learning;

namespace HolyOrder.Core.Knights;

/// <summary>Tunables for family life. The mod fills these from its config. Times are in-game days.</summary>
public sealed class FamilyRules
{
    /// <summary>From conception to birth. Short on purpose: a real nine months is ~80 game days. GUESS.</summary>
    public double GestationDays = 9;
    /// <summary>From birth to coming of age (then a serf, free to take service and marry). GUESS.</summary>
    public double ChildhoodDays = 27;
    /// <summary>Chance per day that a married, fed, housed couple conceive. GUESS.</summary>
    public double ConceptionChancePerDay = 0.2;
    /// <summary>Rest between a birth and the next conception.</summary>
    public double BirthSpacingDays = 6;
    /// <summary>Days of food in store the Order wants before couples marry or conceive.</summary>
    public double FoodDaysToMarry = 3;
    public double FoodDaysToConceive = 2;
    /// <summary>At most one wedding per this many days.</summary>
    public double DaysBetweenWeddings = 1;
}

/// <summary>Someone who ever lived in the Order: the lineage outlives the living.</summary>
public sealed class PersonRecord
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public bool Female { get; set; }
    public long? FatherId { get; set; }
    public long? MotherId { get; set; }
    public List<long> Spouses { get; set; } = new();
    public double? BornDays { get; set; }
    public double JoinedDays { get; set; }
    public double? DiedDays { get; set; }
    public string? HighestStyle { get; set; }
}

/// <summary>A birth the brain wants: the mod pays the cost, spawns the child beside the mother and calls RegisterChild.</summary>
public sealed record BirthDue(long MotherId, long? FatherId, bool Female);

/// <summary>
/// Marriage, children, coming of age. Nothing here creates food or goods: a couple marries only with a chaplain to
/// bless it, a dwelling for the household and food in store; a child is born only if the mod can pay the birth's
/// food from the chest, and then eats like everyone else. There is no population cap. Growth stops on its own when
/// houses, food or a chaplain run short.
/// </summary>
public static class Family
{
    public static bool CanMarry(KnightProfile p, long? grandMasterId) =>
        p.Adult && p.SpouseId == null && p.Office != Office.Chaplain && p.Clergy == ClergyRank.None && p.EntityId != grandMasterId;

    /// <summary>Late in pregnancy a woman stays out of battle and heavy work.</summary>
    public static bool Confined(KnightProfile p, double now, FamilyRules r) =>
        p.PregnantSinceDays is double s && now - s > r.GestationDays * 0.6;

    /// <summary>Work children are given: light field work, foraging, fibre and sticks, tending beasts.</summary>
    public static bool ChildWork(string label) =>
        label.StartsWith("Farm") || label.StartsWith("Forage") || label.Contains("gather fiber") || label.Contains("gather stick")
        || label.Contains("gather reeds") || label.Contains("gather berries") || label.StartsWith("Tend") || label.StartsWith("Herd");

    /// <summary>
    /// Runs once per think. dwellingsCommon/dwellingsLordly: households the Order can house (cottages; castle and fief halls).
    /// Returns births that are due. houseTie: how the two families' houses stand (alliances favour a match, rivalries spoil it).
    /// </summary>
    public static List<BirthDue> Update(Dictionary<long, KnightProfile> members, ISet<long> alive, long? grandMasterId,
        double now, double elapsedDays, double foodDays, int dwellingsCommon, int dwellingsLordly, FamilyRules r, Rng rng,
        Doctrine chronicle, ref double lastWeddingDays, Dictionary<long, PersonRecord> people,
        Func<KnightProfile, KnightProfile, int>? houseTie = null, Func<KnightProfile, KnightProfile, bool>? mayWed = null)
    {
        var births = new List<BirthDue>();

        // Coming of age.
        foreach (var c in members.Values.Where(m => !m.Adult && m.BornDays is double b && now - b >= r.ChildhoodDays))
        {
            c.Adult = true;
            chronicle.Note($"{c.FirstName} {c.Surname} comes of age and takes a place among the serfs.");
        }

        // Weddings, blessed by the chaplain.
        var chaplain = members.Values.FirstOrDefault(m => m.Office == Office.Chaplain && alive.Contains(m.EntityId));
        if (chaplain != null && foodDays >= r.FoodDaysToMarry && now - lastWeddingDays >= r.DaysBetweenWeddings)
        {
            bool Lordly(KnightProfile p) => p.Estate.IsLord();
            var couples = members.Values.Where(m => !m.Female && m.SpouseId is long w && members.ContainsKey(w)).ToList();
            int lordlyHouseholds = couples.Count(c => Lordly(c) || Lordly(members[c.SpouseId!.Value]));
            int commonHouseholds = couples.Count - lordlyHouseholds;
            var free = members.Values.Where(m => alive.Contains(m.EntityId) && CanMarry(m, grandMasterId)).ToList();
            (KnightProfile Man, KnightProfile Woman, double Score)? best = null;
            foreach (var man in free.Where(m => !m.Female))
            foreach (var woman in free.Where(m => m.Female))
            {
                if (Math.Abs(man.Estate.Rank() - woman.Estate.Rank()) > 1) continue; // nobility marries nobility
                if (Kin(man, woman)) continue;
                if (mayWed != null && !mayWed(man, woman)) continue; // lords wed whom their houses have promised them
                bool lordly = Lordly(man) || Lordly(woman);
                if (lordly ? lordlyHouseholds >= dwellingsLordly : commonHouseholds >= dwellingsCommon) continue;
                double score = 2 + (man.BondWith(woman.EntityId) + (houseTie?.Invoke(man, woman) ?? 0)) / 50.0 - Math.Abs(man.Traits.Piety - woman.Traits.Piety) - Math.Abs(man.Traits.Diligence - woman.Traits.Diligence) * 0.5 + rng.NextDouble() * 0.5 + (mayWed != null && (man.Estate.IsLord() || woman.Estate.IsLord()) ? 10 : 0); // a betrothed pair first
                if (best == null || score > best.Value.Score) best = (man, woman, score);
            }
            if (best is var (m1, w1, _))
            {
                m1.SpouseId = w1.EntityId;
                w1.SpouseId = m1.EntityId;
                w1.MaidenSurname ??= w1.Surname;
                w1.Surname = m1.Surname;
                w1.Name = $"{w1.FirstName} {m1.Surname}";
                lastWeddingDays = now;
                if (people.TryGetValue(m1.EntityId, out var pm)) pm.Spouses.Add(w1.EntityId);
                if (people.TryGetValue(w1.EntityId, out var pw)) { pw.Spouses.Add(m1.EntityId); pw.Name = w1.Name; }
                chronicle.Note($"{chaplain.Styled} joins {m1.Styled} and {w1.FirstName} in marriage before the altar of the Ashen Sun.");
            }
        }

        // Conception and birth.
        foreach (var w in members.Values.Where(m => m.Female && m.Adult && m.SpouseId is long h && alive.Contains(m.EntityId)).ToList())
        {
            if (w.PregnantSinceDays is double since)
            {
                if (now - since >= r.GestationDays) births.Add(new BirthDue(w.EntityId, w.SpouseId, rng.Next(2) == 0));
                continue;
            }
            if (!members.TryGetValue(w.SpouseId!.Value, out var husband) || !alive.Contains(husband.EntityId)) continue;
            if (foodDays < r.FoodDaysToConceive) continue;
            double lastBirth = members.Values.Where(c => c.MotherId == w.EntityId && c.BornDays != null).Select(c => c.BornDays!.Value).DefaultIfEmpty(-1e9).Max();
            if (now - lastBirth < r.BirthSpacingDays) continue;
            if (rng.NextDouble() < 1 - Math.Pow(1 - r.ConceptionChancePerDay, Math.Max(0, elapsedDays)))
                w.PregnantSinceDays = now;
        }
        return births;
    }

    /// <summary>Parents, children and siblings don't marry.</summary>
    public static bool Kin(KnightProfile a, KnightProfile b) =>
        a.FatherId == b.EntityId || a.MotherId == b.EntityId || b.FatherId == a.EntityId || b.MotherId == a.EntityId
        || (a.FatherId != null && a.FatherId == b.FatherId) || (a.MotherId != null && a.MotherId == b.MotherId);

    /// <summary>Lines like "Odo Varne, son of Sir Hugh Varne and Adela Varne; father of Edith, Konrad".</summary>
    public static string Describe(long id, Dictionary<long, PersonRecord> people)
    {
        if (!people.TryGetValue(id, out var p)) return "unknown";
        string N(long? i) => i is long x && people.TryGetValue(x, out var q) ? (q.HighestStyle ?? q.Name) : "?";
        var parts = new List<string> { (p.HighestStyle ?? p.Name) + (p.DiedDays != null ? " (dead)" : "") };
        if (p.FatherId != null || p.MotherId != null) parts.Add($"{(p.Female ? "daughter" : "son")} of {N(p.FatherId)} and {N(p.MotherId)}");
        if (p.Spouses.Count > 0) parts.Add("wed to " + string.Join(", ", p.Spouses.Select(s => N(s))));
        var kids = people.Values.Where(c => c.FatherId == id || c.MotherId == id).Select(c => c.Name.Split(' ')[0]).ToList();
        if (kids.Count > 0) parts.Add($"{(p.Female ? "mother" : "father")} of {string.Join(", ", kids)}");
        return string.Join("; ", parts);
    }
}

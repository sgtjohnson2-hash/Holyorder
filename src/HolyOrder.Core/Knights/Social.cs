using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Learning;

namespace HolyOrder.Core.Knights;

/// <summary>
/// Friendships, grudges, renown and the standing between noble houses. None of it changes how hard anyone hits or
/// how much they carry: it changes who works beside whom, who marries whom, whose lance a man will serve in, and
/// to whom the Grand Master grants land.
/// </summary>
public static class Social
{
    public const int MaxBonds = 12;
    public const int Friend = 30, Grudge = -30;

    public static void Bond(Dictionary<long, KnightProfile> m, long a, long b, int delta)
    {
        if (a == b || !m.TryGetValue(a, out var pa) || !m.TryGetValue(b, out var pb)) return;
        Set(pa, b, delta); Set(pb, a, delta);
    }

    private static void Set(KnightProfile p, long other, int delta)
    {
        p.Bonds[other] = Math.Clamp(p.BondWith(other) + delta, -100, 100);
        if (p.Bonds.Count > MaxBonds)
        {
            var weakest = p.Bonds.OrderBy(kv => Math.Abs(kv.Value)).First().Key;
            p.Bonds.Remove(weakest);
        }
    }

    /// <summary>How two people take to each other on meeting (at a feast, in a ceremony): like tempers draw, unlike grate.</summary>
    public static int Meeting(KnightProfile a, KnightProfile b, Rng rng)
    {
        double diff = Math.Abs(a.Traits.Piety - b.Traits.Piety) + Math.Abs(a.Traits.Zeal - b.Traits.Zeal) + Math.Abs(a.Traits.Discipline - b.Traits.Discipline);
        return (int)Math.Round(6 - diff * 6 + (rng.NextDouble() - 0.5) * 6);
    }

    /// <summary>
    /// Earned names: once renown passes a mark the Order starts calling a fighter by what he is known for.
    /// </summary>
    public static void GrantEpithets(IEnumerable<KnightProfile> members, Rng rng, Doctrine chronicle)
    {
        foreach (var p in members.Where(p => p.Epithet == null && p.Adult && p.Renown >= 25))
        {
            p.Epithet = p.Clergy != ClergyRank.None ? (p.Traits.Piety > 0.7 ? "the Devout" : "the Learned")
                : p.Kills >= 12 ? rng.Pick(new[] { "Orcbane", "the Red", "Ironhand", "the Bold" })
                : p.BattlesSurvived >= 8 ? rng.Pick(new[] { "the Steadfast", "the Unbending", "Oathkeeper" })
                : p.PracticeIn("build") >= 200 ? "the Builder"
                : p.Traits.Piety > 0.75 ? "the Pious"
                : KnightProfile.PickEpithet(rng);
            chronicle.Note($"The brothers have begun to call {p.FirstName} {p.Surname} \"{p.Epithet}\".");
        }
    }

    public static string HouseKey(string a, string b) => string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a;
}

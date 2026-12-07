using System;
using System.Collections.Generic;
using System.Linq;

namespace HolyOrder.Core.Tactics;

/// <summary>
/// Formations the Order knows. Which one gets used in a given situation is learned (see Doctrine),
/// the geometry is fixed knowledge, like a drill manual.
/// </summary>
public enum Formation
{
    Line,        // two ranks, shields front, ranged behind. Default pitched battle.
    Wedge,       // spearhead aimed at the enemy's weakest point. Aggressive charge when we outnumber.
    Schiltron,   // ring facing outward. Used when outnumbered or surrounded.
    Skirmish,    // loose spread, ranged keep distance. Used against slow melee enemies.
    Column,      // marching order, two abreast.
    HoldGate     // packed block at a chokepoint (the castle gate)
}

public sealed record FormationSlot(int Index, V3 Offset, bool FrontRank);

public static class FormationGeometry
{
    public const double Spacing = 1.6; // blocks between shoulders: enough for a swing, close enough to cover each other

    /// <summary>
    /// Slot offsets relative to the anchor, in a frame where +Z is "forward" (towards the enemy) and +X is right.
    /// Front-rank slots come first so the commander can fill them with the healthiest melee knights.
    /// </summary>
    public static List<FormationSlot> Slots(Formation f, int count, int rangedCount = 0)
    {
        var slots = new List<FormationSlot>();
        if (count <= 0) return slots;
        switch (f)
        {
            case Formation.Line:
            {
                int melee = Math.Max(1, count - rangedCount);
                int front = (int)Math.Ceiling(melee * 0.6);
                AddRank(slots, front, 0, true);
                AddRank(slots, melee - front, -Spacing, false);
                AddRank(slots, count - melee, -Spacing * 2.5, false);
                break;
            }
            case Formation.Wedge:
            {
                int placed = 0, row = 0;
                while (placed < count)
                {
                    int inRow = Math.Min(row + 1, count - placed);
                    for (int i = 0; i < inRow; i++)
                    {
                        double x = (i - (inRow - 1) / 2.0) * Spacing;
                        slots.Add(new FormationSlot(slots.Count, new V3(x, 0, -row * Spacing), row <= 1));
                    }
                    placed += inRow; row++;
                }
                break;
            }
            case Formation.Schiltron:
            {
                double radius = Math.Max(1.5, count * Spacing / (2 * Math.PI));
                int outer = Math.Max(1, count - rangedCount);
                for (int i = 0; i < outer; i++)
                {
                    double a = 2 * Math.PI * i / outer;
                    slots.Add(new FormationSlot(slots.Count, new V3(Math.Sin(a) * radius, 0, Math.Cos(a) * radius), true));
                }
                for (int i = 0; i < count - outer; i++)
                {
                    double a = 2 * Math.PI * i / Math.Max(1, count - outer);
                    slots.Add(new FormationSlot(slots.Count, new V3(Math.Sin(a) * 0.8, 0, Math.Cos(a) * 0.8), false));
                }
                break;
            }
            case Formation.Skirmish:
            {
                for (int i = 0; i < count; i++)
                {
                    double x = (i - (count - 1) / 2.0) * Spacing * 2.2;
                    double z = (i % 2 == 0) ? 0 : -Spacing * 1.5;
                    slots.Add(new FormationSlot(slots.Count, new V3(x, 0, z), i % 2 == 0));
                }
                break;
            }
            case Formation.Column:
            {
                for (int i = 0; i < count; i++)
                    slots.Add(new FormationSlot(i, new V3((i % 2 == 0 ? -0.5 : 0.5) * Spacing, 0, -(i / 2) * Spacing), i < 2));
                break;
            }
            case Formation.HoldGate:
            {
                int width = 3;
                for (int i = 0; i < count; i++)
                    slots.Add(new FormationSlot(i, new V3((i % width - 1) * Spacing * 0.8, 0, -(i / width) * Spacing * 0.8), i < width));
                break;
            }
        }
        return slots;
    }

    private static void AddRank(List<FormationSlot> slots, int n, double z, bool front)
    {
        for (int i = 0; i < n; i++)
            slots.Add(new FormationSlot(slots.Count, new V3((i - (n - 1) / 2.0) * Spacing, 0, z), front));
    }

    /// <summary>Converts a local slot offset to a world position given anchor and facing direction.</summary>
    public static V3 ToWorld(V3 anchor, V3 facing, V3 local)
    {
        V3 fwd = facing.HorizontalNormalized();
        V3 right = fwd.RightPerpendicular();
        return anchor + right * local.X + fwd * local.Z;
    }

    /// <summary>
    /// Assigns knights to slots. Front slots get the healthiest, best-armoured melee fighters; ranged go to back slots.
    /// Wounded knights rotate to the rear, as a real line would.
    /// </summary>
    /// <summary>
    /// Fills the slots: the healthy, armoured and shielded to the front rank, the bows behind. With lanceOf, each
    /// rank is then reordered from left to right so the men of one lance stand together beside their knight.
    /// </summary>
    public static Dictionary<long, FormationSlot> Assign(IReadOnlyList<Knowledge.KnightState> knights, List<FormationSlot> slots, Func<long, long>? lanceOf = null)
    {
        var result = new Dictionary<long, FormationSlot>();
        double FrontScore(Knowledge.KnightState k) =>
            (k.Weapon.IsRanged ? -10 : 0) + k.HealthFraction * 2 + k.ArmorCoverage + (k.HasShield ? 1 : 0);

        var ordered = knights.OrderByDescending(FrontScore).ToList();
        var frontSlots = slots.Where(s => s.FrontRank).ToList();
        var backSlots = slots.Where(s => !s.FrontRank).ToList();
        int fi = 0, bi = 0;
        foreach (var k in ordered)
        {
            bool wantsFront = !k.Weapon.IsRanged && k.HealthFraction > 0.4;
            if (wantsFront && fi < frontSlots.Count) result[k.EntityId] = frontSlots[fi++];
            else if (bi < backSlots.Count) result[k.EntityId] = backSlots[bi++];
            else if (fi < frontSlots.Count) result[k.EntityId] = frontSlots[fi++];
        }
        if (lanceOf == null) return result;
        // Same slots, same ranks; only who stands where along each rank changes.
        foreach (var rank in result.GroupBy(kv => Math.Round(kv.Value.Offset.Z, 1)).ToList())
        {
            var rankSlots = rank.Select(kv => kv.Value).OrderBy(s => s.Offset.X).ToList();
            var men = rank.Select(kv => kv.Key).OrderBy(id => lanceOf(id)).ThenBy(id => lanceOf(id) == id ? 0 : 1).ThenBy(id => id).ToList();
            for (int i = 0; i < men.Count; i++) result[men[i]] = rankSlots[i];
        }
        return result;
    }
}

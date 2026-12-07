using System;
using System.Collections.Generic;

namespace HolyOrder.Core.Learning;

/// <summary>
/// Coarse memory of where brothers died or were ambushed (16x16 block cells).
/// Used to steer gathering, scouting and site choice away from places that keep killing us.
/// Memories fade over in-game weeks.
/// </summary>
public sealed class DangerMap
{
    public const int CellSize = 16;
    public const double HalfLifeDays = 12;

    public Dictionary<string, DangerCell> Cells { get; set; } = new();

    public sealed class DangerCell
    {
        public double Weight { get; set; }
        public double LastDays { get; set; }
    }

    private static string Key(V3 p) => $"{(int)Math.Floor(p.X / CellSize)},{(int)Math.Floor(p.Z / CellSize)}";

    public void Add(V3 where, double weight, double nowDays)
    {
        string k = Key(where);
        if (!Cells.TryGetValue(k, out var c)) Cells[k] = c = new DangerCell { LastDays = nowDays };
        c.Weight = Decayed(c, nowDays) + weight;
        c.LastDays = nowDays;
    }

    public double At(V3 where, double nowDays)
    {
        // Include neighbours at half weight so we avoid the area, not just the exact cell.
        int cx = (int)Math.Floor(where.X / CellSize), cz = (int)Math.Floor(where.Z / CellSize);
        double sum = 0;
        for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++)
                if (Cells.TryGetValue($"{cx + dx},{cz + dz}", out var c))
                    sum += Decayed(c, nowDays) * (dx == 0 && dz == 0 ? 1 : 0.5);
        return sum;
    }

    private static double Decayed(DangerCell c, double nowDays) =>
        c.Weight * Math.Pow(0.5, Math.Max(0, nowDays - c.LastDays) / HalfLifeDays);

    public void Prune(double nowDays)
    {
        var dead = new List<string>();
        foreach (var kv in Cells) if (Decayed(kv.Value, nowDays) < 0.05) dead.Add(kv.Key);
        foreach (var k in dead) Cells.Remove(k);
    }
}

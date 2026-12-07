using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Learning;

namespace HolyOrder.Core.Building;

/// <summary>
/// Abstract building materials. The mod maps each to concrete block codes and the items they consume,
/// based on what exists on the server (vanilla or modded). Nothing is ever placed without consuming the item.
/// </summary>
public enum Material { WoodWall, StoneWall, Floor, Roof, Door, Gate, Chest, Bed, Torch, Ladder, Altar }

public sealed record Placement(BlockPos3 Pos, Material Material, int Stage);

public sealed record CastleStage(int Index, string Name, List<Placement> Placements);

/// <summary>
/// Procedural castle layout. Size follows the number of brothers, orientation follows the terrain and the
/// learned danger direction, so two Orders on two maps will not build the same castle.
/// Stages are built in order; the Grand Master decides when each is worth starting.
/// </summary>
public static class CastlePlanner
{
    public static readonly string[] StageNames = { "Camp", "Palisade", "Hall", "Keep", "Curtain wall", "Chapel" };

    /// <summary>Choose the best site among surveyed candidates, using learned weights.</summary>
    public static SiteSurvey? ChooseSite(IEnumerable<SiteSurvey> candidates, Doctrine d)
    {
        double W(string k) => d.SiteWeights.TryGetValue(k, out var v) ? v : 1;
        return candidates
            .Select(s => (s, score:
                W("flatness") * s.Flatness
                + W("elevation") * Math.Clamp(s.RelativeElevation / 6.0, -1, 1)
                + W("water") * (1 - Math.Clamp(s.WaterDistance / 40.0, 0, 1))
                + W("wood") * s.WoodDensity
                + W("stone") * s.StoneAccess
                - W("danger") * Math.Min(2, s.DangerNearby)))
            .OrderByDescending(x => x.score)
            .Select(x => x.s)
            .FirstOrDefault();
    }

    /// <param name="center">Ground-level centre of the site.</param>
    /// <param name="groundY">Ground height lookup (top solid block Y + 1) for x,z.</param>
    /// <param name="gateDir">Direction the gate faces (unit-ish, horizontal); away from known danger.</param>
    /// <param name="brothers">Current or expected population; sets the radius.</param>
    public static List<CastleStage> Layout(BlockPos3 center, Func<int, int, int> groundY, V3 gateDir, int brothers)
    {
        int r = Math.Clamp(7 + brothers / 2, 7, 14);
        var stages = new List<CastleStage>();
        var gd = gateDir.HorizontalNormalized();
        // Snap gate direction to an axis so walls are straight.
        (int gx, int gz) = Math.Abs(gd.X) > Math.Abs(gd.Z) ? (Math.Sign(gd.X), 0) : (0, gd.Z >= 0 ? 1 : -1);

        // Stage 0: camp. Chest at centre, a torch, beds for everyone.
        var camp = new List<Placement>
        {
            new(At(center.X, center.Z, groundY), Material.Chest, 0),
            new(At(center.X + 1, center.Z, groundY), Material.Torch, 0)
        };
        for (int i = 0; i < Math.Min(brothers, 8); i++)
            camp.Add(new(At(center.X - 3 + (i % 4) * 2, center.Z - 3 - (i / 4) * 2 - gz * 0, groundY), Material.Bed, 0));
        stages.Add(new CastleStage(0, StageNames[0], camp));

        // Stage 1: log palisade ring, 3 high, with a 3-wide gate gap.
        var pal = new List<Placement>();
        foreach (var (x, z) in SquareRing(center.X, center.Z, r))
        {
            if (IsGate(x - center.X, z - center.Z, r, gx, gz, 1)) continue;
            int y0 = groundY(x, z);
            for (int h = 0; h < 3; h++) pal.Add(new(new BlockPos3(x, y0 + h, z), Material.WoodWall, 1));
        }
        stages.Add(new CastleStage(1, StageNames[1], pal));

        // Stage 2: wooden hall near the back wall: 7x5, walls 3 high, plank roof, door facing the gate.
        var hall = new List<Placement>();
        int hx = center.X - gx * (r - 4), hz = center.Z - gz * (r - 4);
        int hy = groundY(hx, hz);
        BuildBox(hall, hx, hy, hz, 3, 2, 3, Material.WoodWall, Material.Roof, 2, doorDir: (gx, gz));
        stages.Add(new CastleStage(2, StageNames[2], hall));

        // Stage 3: stone keep 7x7, 8 high, with an interior ladder and a mid floor. Built offset to one side of the hall.
        var keep = new List<Placement>();
        int kx = center.X + (gz != 0 ? (r - 5) : 0), kz = center.Z + (gx != 0 ? (r - 5) : 0);
        int ky = groundY(kx, kz);
        BuildBox(keep, kx, ky, kz, 3, 3, 8, Material.StoneWall, Material.Floor, 3, doorDir: (gx, gz));
        for (int h = 0; h < 8; h++) keep.Add(new(new BlockPos3(kx - 2, ky + h, kz - 2), Material.Ladder, 3));
        for (int dx = -2; dx <= 2; dx++)
            for (int dz = -2; dz <= 2; dz++)
                if (!(dx == -2 && dz == -2)) keep.Add(new(new BlockPos3(kx + dx, ky + 4, kz + dz), Material.Floor, 3));
        // Crenellations on top
        foreach (var (x, z) in SquareRing(kx, kz, 3))
            if (((x + z) & 1) == 0) keep.Add(new(new BlockPos3(x, ky + 9, z), Material.StoneWall, 3));
        keep.RemoveAll(p => p.Material == Material.Floor && p.Pos.X == kx - 2 && p.Pos.Z == kz - 2); // hatch above the ladder
        stages.Add(new CastleStage(3, StageNames[3], keep));

        // Stage 4: stone curtain wall one block outside the palisade, 4 high, corner towers 6 high, crenels.
        var curtain = new List<Placement>();
        int cr = r + 1;
        foreach (var (x, z) in SquareRing(center.X, center.Z, cr))
        {
            if (IsGate(x - center.X, z - center.Z, cr, gx, gz, 1)) continue;
            int y0 = groundY(x, z);
            bool corner = Math.Abs(x - center.X) >= cr - 1 && Math.Abs(z - center.Z) >= cr - 1;
            int height = corner ? 6 : 4;
            for (int h = 0; h < height; h++) curtain.Add(new(new BlockPos3(x, y0 + h, z), Material.StoneWall, 4));
            if (((x + z) & 1) == 0) curtain.Add(new(new BlockPos3(x, y0 + height, z), Material.StoneWall, 4));
        }
        // Gate leaves
        foreach (var off in new[] { -1, 0, 1 })
        {
            int x = center.X + gx * cr + (gz != 0 ? off : 0), z = center.Z + gz * cr + (gx != 0 ? off : 0);
            curtain.Add(new(At(x, z, groundY), Material.Gate, 4));
        }
        stages.Add(new CastleStage(4, StageNames[4], curtain));

        // Stage 5: chapel, small stone room with an altar, opposite the keep.
        var chapel = new List<Placement>();
        int cx = center.X - (gz != 0 ? (r - 5) : 0), cz = center.Z - (gx != 0 ? (r - 5) : 0);
        int cy = groundY(cx, cz);
        BuildBox(chapel, cx, cy, cz, 2, 3, 4, Material.StoneWall, Material.Roof, 5, doorDir: (gx, gz));
        chapel.Add(new(new BlockPos3(cx - gx * 2, cy, cz - gz * 2), Material.Altar, 5));
        stages.Add(new CastleStage(5, StageNames[5], chapel));

        // Later placements win where shapes overlap (e.g. crenels on a tower corner).
        return stages.Select(st => st with { Placements = st.Placements.GroupBy(p => p.Pos).Select(g => g.Last()).ToList() }).ToList();
    }

    /// <summary>Small fortified outpost on conquered ground: ring of logs radius 4 with a chest.</summary>
    public static CastleStage Outpost(BlockPos3 center, Func<int, int, int> groundY)
    {
        var list = new List<Placement> { new(At(center.X, center.Z, groundY), Material.Chest, 0), new(At(center.X + 1, center.Z, groundY), Material.Torch, 0) };
        foreach (var (x, z) in SquareRing(center.X, center.Z, 4))
        {
            if (z - center.Z == 4 && Math.Abs(x - center.X) <= 1) continue;
            int y0 = groundY(x, z);
            for (int h = 0; h < 2; h++) list.Add(new(new BlockPos3(x, y0 + h, z), Material.WoodWall, 1));
        }
        return new CastleStage(1, "Outpost", list);
    }

    private static BlockPos3 At(int x, int z, Func<int, int, int> groundY) => new(x, groundY(x, z), z);

    private static IEnumerable<(int x, int z)> SquareRing(int cx, int cz, int r)
    {
        for (int i = -r; i <= r; i++)
        {
            yield return (cx + i, cz - r);
            yield return (cx + i, cz + r);
        }
        for (int i = -r + 1; i <= r - 1; i++)
        {
            yield return (cx - r, cz + i);
            yield return (cx + r, cz + i);
        }
    }

    private static bool IsGate(int dx, int dz, int r, int gx, int gz, int halfWidth) =>
        gx != 0 ? (dx == gx * r && Math.Abs(dz) <= halfWidth) : (dz == gz * r && Math.Abs(dx) <= halfWidth);

    /// <summary>Walls of a (2hx+1)x(2hz+1) box, `height` tall, with a roof/top layer and a 1x2 door.</summary>
    private static void BuildBox(List<Placement> list, int cx, int y0, int cz, int hx, int hz, int height,
        Material wall, Material top, int stage, (int x, int z) doorDir)
    {
        int doorX = cx + doorDir.x * hx, doorZ = cz + doorDir.z * hz;
        for (int dx = -hx; dx <= hx; dx++)
            for (int dz = -hz; dz <= hz; dz++)
            {
                bool edge = Math.Abs(dx) == hx || Math.Abs(dz) == hz;
                if (!edge) continue;
                for (int h = 0; h < height; h++)
                {
                    int x = cx + dx, z = cz + dz;
                    if (x == doorX && z == doorZ && h < 2)
                    {
                        if (h == 0) list.Add(new(new BlockPos3(x, y0, z), Material.Door, stage));
                        continue;
                    }
                    list.Add(new(new BlockPos3(x, y0 + h, z), wall, stage));
                }
            }
        for (int dx = -hx; dx <= hx; dx++)
            for (int dz = -hz; dz <= hz; dz++)
                list.Add(new(new BlockPos3(cx + dx, y0 + height, cz + dz), top, stage));
    }
}

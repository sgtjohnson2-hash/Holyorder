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
public enum Material { WoodWall, StoneWall, Floor, Roof, Door, Gate, Chest, Bed, Torch, Ladder, Altar, Earth, Ditch,
    /// <summary>A workshop block (firepit, anvil, forge, barrel, quern, trough...). Which one is in Placement.StationKind.</summary>
    Station,
    Fence, FenceGate,
    /// <summary>Remove whatever block is here (breaching an enemy wall, clearing a path). Needs the right tool.</summary>
    Breach,
    /// <summary>A road surface: the turf at ground level is cut with a shovel and replaced (gravel by default).</summary>
    Road,
    /// <summary>A standing banner (ashenregalia's Ranger banner). Skipped when the server has no banner item configured.</summary>
    Banner }

public static class MaterialRules
{
    /// <summary>Ditch placements are dug out, not filled: they need a shovel and no material, and yield earth.</summary>
    public static bool IsDig(Material m) => m is Material.Ditch or Material.Breach;
}

public sealed record Placement(BlockPos3 Pos, Material Material, int Stage)
{
    public string? StationKind { get; init; }
    /// <summary>For a bed: the direction (x, z) from the foot cell, which is this placement, to the head cell.</summary>
    public (int X, int Z)? Facing { get; init; }
    /// <summary>For a banner: whose ("house:{code}", "outlaws", "rising"); null = the Order's own.</summary>
    public string? Tag { get; init; }
}

public sealed record CastleStage(int Index, string Name, List<Placement> Placements);

/// <summary>
/// Procedural castle layout. Size follows the number of brothers, orientation follows the terrain and the
/// learned danger direction, so two Orders on two maps will not build the same castle.
/// Stages are built in order; the Grand Master decides when each is worth starting.
/// </summary>
public static class CastlePlanner
{
    public static readonly string[] StageNames = { "Camp", "Ringwork", "Motte", "Hall", "Shell keep", "Stone curtain", "Chapel", "Concentric wall" };

    /// <summary>Choose the best site among surveyed candidates, using learned weights.</summary>
    /// <param name="reeds">Known reed beds (cattail, papyrus) and <paramref name="clay"/> clay banks. The players' day one
    /// (wiki Starter Guide, forum "first 5 days"): camp by a lake with cattails, because the first chest, baskets and
    /// the clay pots all come from the shore. A site within 48 blocks of both is worth about as much as a flat one.</param>
    public static SiteSurvey? ChooseSite(IEnumerable<SiteSurvey> candidates, Doctrine d, IReadOnlyCollection<V3>? reeds = null, IReadOnlyCollection<V3>? clay = null)
    {
        double W(string k) => d.SiteWeights.TryGetValue(k, out var v) ? v : k switch { "reeds" => 0.9, "clay" => 0.6, _ => 1 };
        static double Near(BlockPos3 c, IReadOnlyCollection<V3>? spots) =>
            spots == null || spots.Count == 0 ? 0 : 1 - Math.Clamp(spots.Min(s => s.HorizontalDistanceTo(c.Center)) / 48.0, 0, 1);
        return candidates
            .Select(s => (s, score:
                W("flatness") * s.Flatness
                + W("elevation") * Math.Clamp(s.RelativeElevation / 6.0, -1, 1)
                + W("water") * (1 - Math.Clamp(s.WaterDistance / 40.0, 0, 1))
                + W("wood") * s.WoodDensity
                + W("stone") * s.StoneAccess
                + W("reeds") * Near(s.Center, reeds)
                + W("clay") * Near(s.Center, clay)
                - W("danger") * Math.Min(2, s.DangerNearby)))
            .OrderByDescending(x => x.score)
            .Select(x => x.s)
            .FirstOrDefault();
    }

    /// <summary>
    /// The castle grows the way Norman-era castles did:
    ///  0 Camp: a stockpile and fire.
    ///  1 Ringwork: a ditch dug around the site, the spoil kept, a timber palisade inside it (the oldest castle form).
    ///  2 Motte: the ditch spoil heaped into a stepped mound in the rear of the enclosure, a timber tower on top.
    ///     The ring becomes the bailey: motte and bailey.
    ///  3 Hall: the lord's hall and stores in the bailey.
    ///  4 Shell keep: the timber tower replaced by a stone ring on the motte top.
    ///  5 Stone curtain: the palisade line rebuilt in stone, corner towers, a twin-towered gatehouse.
    ///  6 Chapel.
    ///  7 Concentric outer wall: a second, lower ring (only worth it for a large Order under threat).
    /// Sources: worldhistory.org "Motte and Bailey Castle" and "Medieval Castle".
    /// </summary>
    public static List<CastleStage> Layout(BlockPos3 center, Func<int, int, int> groundY, V3 gateDir, int brothers)
    {
        int r = Math.Clamp(7 + brothers / 2, 7, 14);
        var stages = new List<CastleStage>();
        var gd = gateDir.HorizontalNormalized();
        (int gx, int gz) = Math.Abs(gd.X) > Math.Abs(gd.Z) ? (Math.Sign(gd.X), 0) : (0, gd.Z >= 0 ? 1 : -1);

        // 0 Camp: the stockpile and fire, then a barracks for the founding band (one bed each, Templar fashion:
        // the Rule had every brother sleep in the common dormitory, lit through the night).
        var camp = new List<Placement>
        {
            new(At(center.X, center.Z, groundY), Material.Chest, 0),
            new(At(center.X + 1, center.Z, groundY), Material.Torch, 0)
        };
        bool barracks = r >= 12;
        // The long side wall opposite the workshops, running from front to back of the bailey.
        (int sx, int sz) = (fz2(gx, gz), fx2(gx, gz)); // left of the gate direction
        if (barracks)
        {
            // The dormitory, designed for the band and fitted to the ground, against the side wall of the bailey, door to the yard.
            int bx = center.X + sx * (r - 5), bz = center.Z + sz * (r - 5);
            camp.AddRange(Architect.Design(new ArchRequest { Purpose = "barracks", At = new BlockPos3(bx, 0, bz), Front = (-sx, -sz), Occupants = Math.Clamp(brothers, 2, 2 * (r - 2)),
                Wealth = 0.3, Seed = center.X * 31 + center.Z, Stage = 0 }, groundY).Placements);
        }
        stages.Add(new CastleStage(0, StageNames[0], camp.GroupBy(p => p.Pos).Select(g => g.Last()).ToList()));

        // 1 Ringwork: ditch two wide, two deep, at r+2..r+3 (causeway left at the gate), palisade at r.
        var ring = new List<Placement>();
        foreach (int dr in new[] { 2, 3 })
            foreach (var (x, z) in SquareRing(center.X, center.Z, r + dr))
            {
                if (IsGate(x - center.X, z - center.Z, r + dr, gx, gz, 1)) continue;
                int top = groundY(x, z) - 1;
                ring.Add(new(new BlockPos3(x, top, z), Material.Ditch, 1));
                ring.Add(new(new BlockPos3(x, top - 1, z), Material.Ditch, 1));
            }
        foreach (var (x, z) in SquareRing(center.X, center.Z, r))
        {
            if (IsGate(x - center.X, z - center.Z, r, gx, gz, 1)) continue;
            int y0 = groundY(x, z);
            for (int h = 0; h < 3; h++) ring.Add(new(new BlockPos3(x, y0 + h, z), Material.WoodWall, 1));
        }
        stages.Add(new CastleStage(1, StageNames[1], ring));

        // 2 Motte: stepped earth mound (9x9, 7x7, 5x5 layers) at the rear of the bailey, timber tower on top.
        int mx = center.X - gx * (r - 5), mz = center.Z - gz * (r - 5);
        int my = groundY(mx, mz);
        var motte = new List<Placement>();
        for (int layer = 0; layer < 3; layer++)
        {
            int half = 4 - layer;
            for (int dx = -half; dx <= half; dx++)
                for (int dz = -half; dz <= half; dz++)
                    motte.Add(new(new BlockPos3(mx + dx, my + layer, mz + dz), Material.Earth, 2));
        }
        int towerY = my + 3;
        BuildBox(motte, mx, towerY, mz, 1, 1, 4, Material.WoodWall, Material.Floor, 2, doorDir: (gx, gz));
        stages.Add(new CastleStage(2, StageNames[2], motte));

        // 3 Hall in the bailey, to one side of the motte.
        var hall = new List<Placement>();
        int hx = center.X + (gz != 0 ? (r - 4) : 0), hz = center.Z + (gx != 0 ? (r - 4) : 0);
        (int, int) hallDoor = (gz != 0 ? -1 : 0, gx != 0 ? -1 : 0);
        if (barracks)
        {
            // The barracks has that side wall; the hall goes to the front corner on the workshop side, door facing in.
            hx = center.X - sx * (r - 6) + gx * (r - 5);
            hz = center.Z - sz * (r - 6) + gz * (r - 5);
            hallDoor = (sx, sz);
        }
        BuildBox(hall, hx, groundY(hx, hz), hz, 2, 3, 3, Material.WoodWall, Material.Roof, 3, doorDir: hallDoor);
        hall.Add(new(At(hx, hz, groundY), Material.Chest, 3)); // the stores
        stages.Add(new CastleStage(3, StageNames[3], hall));

        // 4 Shell keep: stone ring around the motte top, three high, crenellated.
        var shell = new List<Placement>();
        foreach (var (x, z) in SquareRing(mx, mz, 2))
        {
            if (x == mx + gx * 2 && z == mz + gz * 2) continue; // entrance facing the bailey
            for (int h = 0; h < 3; h++) shell.Add(new(new BlockPos3(x, towerY + h, z), Material.StoneWall, 4));
            if (((x + z) & 1) == 0) shell.Add(new(new BlockPos3(x, towerY + 3, z), Material.StoneWall, 4));
        }
        stages.Add(new CastleStage(4, StageNames[4], shell));

        // 5 Stone curtain on the palisade line + corner towers + twin-towered gatehouse.
        var curtain = new List<Placement>();
        int cr = r + 1;
        foreach (var (x, z) in SquareRing(center.X, center.Z, cr))
        {
            if (IsGate(x - center.X, z - center.Z, cr, gx, gz, 1)) continue;
            int y0 = groundY(x, z);
            bool corner = Math.Abs(x - center.X) >= cr - 1 && Math.Abs(z - center.Z) >= cr - 1;
            int height = corner ? 6 : 4;
            for (int h = 0; h < height; h++) curtain.Add(new(new BlockPos3(x, y0 + h, z), Material.StoneWall, 5));
            if (((x + z) & 1) == 0) curtain.Add(new(new BlockPos3(x, y0 + height, z), Material.StoneWall, 5));
        }
        foreach (int side in new[] { -1, 1 })
        {
            int tx = center.X + gx * cr + (gz != 0 ? side * 3 : 0), tz = center.Z + gz * cr + (gx != 0 ? side * 3 : 0);
            int ty = groundY(tx, tz);
            foreach (var (x, z) in SquareRing(tx, tz, 1))
                for (int h = 0; h < 6; h++) curtain.Add(new(new BlockPos3(x, ty + h, z), Material.StoneWall, 5));
        }
        foreach (var off in new[] { -1, 0, 1 })
        {
            int x = center.X + gx * cr + (gz != 0 ? off : 0), z = center.Z + gz * cr + (gx != 0 ? off : 0);
            curtain.Add(new(At(x, z, groundY), Material.Gate, 5));
        }
        stages.Add(new CastleStage(5, StageNames[5], curtain));

        // 6 Chapel opposite the hall.
        var chapel = new List<Placement>();
        int px = center.X - (gz != 0 ? (r - 4) : 0), pz = center.Z - (gx != 0 ? (r - 4) : 0);
        int py = groundY(px, pz);
        BuildBox(chapel, px, py, pz, 2, 2, 4, Material.StoneWall, Material.Roof, 6, doorDir: (gz != 0 ? 1 : 0, gx != 0 ? 1 : 0));
        chapel.Add(new(new BlockPos3(px, py, pz), Material.Altar, 6));
        stages.Add(new CastleStage(6, StageNames[6], chapel));

        // 7 Concentric outer wall beyond the ditch, three high.
        var outer = new List<Placement>();
        int or = r + 6;
        foreach (var (x, z) in SquareRing(center.X, center.Z, or))
        {
            if (IsGate(x - center.X, z - center.Z, or, gx, gz, 1)) continue;
            int y0 = groundY(x, z);
            for (int h = 0; h < 3; h++) outer.Add(new(new BlockPos3(x, y0 + h, z), Material.StoneWall, 7));
        }
        stages.Add(new CastleStage(7, StageNames[7], outer));

        // Later placements win where shapes overlap.
        {
            // The hall's cellar, kept clear of everything else in the bailey (camp, barracks, motte, keep, chapel, workshops).
            var taken = stages.Where(st => st.Index != 1).SelectMany(st => st.Placements).Select(p => (p.Pos.X, p.Pos.Z))
                .Concat(Workshop(center, groundY, gateDir, brothers).Values.Select(v => (v.X, v.Z))).ToHashSet();
            hall.AddRange(Cellar(hx, hz, center, r, groundY, 3, taken));
        }
        return stages.Select(st => st with { Placements = st.Placements.GroupBy(p => p.Pos).Select(g => g.Last()).ToList() }).ToList();
    }

    /// <summary>
    /// The demesne: three 6x6 plots outside the walls on the gate side, for the three-field rotation.
    /// Cells are the soil blocks that become farmland.
    /// </summary>
    public static List<Strategy.FieldPlot> Fields(BlockPos3 center, Func<int, int, int> groundY, V3 gateDir, int brothers)
    {
        int r = Math.Clamp(7 + brothers / 2, 7, 14) + 7; // beyond the ditch (and the future outer wall)
        var gd = gateDir.HorizontalNormalized();
        (int gx, int gz) = Math.Abs(gd.X) > Math.Abs(gd.Z) ? (Math.Sign(gd.X), 0) : (0, gd.Z >= 0 ? 1 : -1);
        var plots = new List<Strategy.FieldPlot>();
        string[] names = { "North field", "Middle field", "South field" };
        for (int plot = 0; plot < 3; plot++)
        {
            int side = plot - 1; // -1, 0, +1 across the front, the road runs between
            int ox = center.X + gx * (r + 3) + (gz != 0 ? side * 9 : 0);
            int oz = center.Z + gz * (r + 3) + (gx != 0 ? side * 9 : 0);
            if (side == 0) { ox += gx * 9; oz += gz * 9; } // middle plot further out, leaving the road clear
            var cells = new List<BlockPos3>();
            for (int dx = -2; dx <= 3; dx++)
                for (int dz = -2; dz <= 3; dz++)
                {
                    int x = ox + dx, z = oz + dz;
                    cells.Add(new BlockPos3(x, groundY(x, z) - 1, z));
                }
            plots.Add(new Strategy.FieldPlot { Name = names[plot], Demesne = true, RotationIndex = plot, Cells = cells });
        }
        return plots;
    }

    /// <summary>A household strip beside a cottage (4x4).</summary>
    public static Strategy.FieldPlot Strip(CastleStage cottage, Func<int, int, int> groundY)
    {
        var walls = cottage.Placements.Where(p => p.Material == Material.WoodWall).ToList();
        int minX = walls.Min(p => p.Pos.X), maxZ = walls.Max(p => p.Pos.Z);
        var cells = new List<BlockPos3>();
        for (int dx = 0; dx < 4; dx++)
            for (int dz = 2; dz < 6; dz++)
            {
                int x = minX + dx, z = maxZ + dz;
                cells.Add(new BlockPos3(x, groundY(x, z) - 1, z));
            }
        return new Strategy.FieldPlot { Name = cottage.Name + " strip", Demesne = false, Cells = cells };
    }

    /// <summary>A serf's cottage: 3x3 inside, log walls two high, plank roof, an opening for a door.</summary>
    public static CastleStage Cottage(int index, BlockPos3 center, Func<int, int, int> groundY, V3 gateDir, int brothers,
        int occupants = 4, double wealth = 0.25, string culture = "order", bool stone = false)
    {
        int r = Math.Clamp(7 + brothers / 2, 7, 14) + 4;
        var gd = gateDir.HorizontalNormalized();
        (int gx, int gz) = Math.Abs(gd.X) > Math.Abs(gd.Z) ? (Math.Sign(gd.X), 0) : (0, gd.Z >= 0 ? 1 : -1);
        // Houses line the road beyond the fields: alternate sides, step outwards.
        int side = index % 2 == 0 ? -1 : 1;
        int along = r + 20 + (index / 2) * 7;
        int hx = center.X + gx * along + (gz != 0 ? side * 5 : 0);
        int hz = center.Z + gz * along + (gx != 0 ? side * 5 : 0);
        // Each house is designed for its household (Architect): size, form and walls by who lives there, on its own plot.
        return Architect.Design(new ArchRequest { Purpose = "house", At = new BlockPos3(hx, 0, hz), Front = (gz != 0 ? -side : 0, gx != 0 ? -side : 0),
            Occupants = occupants, Wealth = wealth, Culture = culture, Stone = stone, Seed = index * 7919 + center.X * 31 + center.Z, Stage = 10 + index, Name = $"Cottage {index + 1}" }, groundY);
    }

    /// <summary>
    /// Where the workshops go. Hot and smoky work (kiln, charcoal, bloomery) outside the walls downwind of the hall;
    /// smithy, larder and brewhouse inside the bailey along the side wall; the paddock outside on the other flank.
    /// </summary>
    public static Dictionary<string, BlockPos3> Workshop(BlockPos3 center, Func<int, int, int> groundY, V3 gateDir, int brothers)
    {
        int r = Math.Clamp(7 + brothers / 2, 7, 14);
        var gd = gateDir.HorizontalNormalized();
        (int fx, int fz) = Math.Abs(gd.X) > Math.Abs(gd.Z) ? (Math.Sign(gd.X), 0) : (0, gd.Z >= 0 ? 1 : -1);
        (int rx, int rz) = (-fz, fx); // right of the gate direction
        var spots = new Dictionary<string, BlockPos3>();
        void Spot(string kind, int right, int forward)
        {
            int x = center.X + rx * right + fx * forward, z = center.Z + rz * right + fz * forward;
            spots[kind] = new BlockPos3(x, groundY(x, z), z);
        }
        int inner = r - 2;
        Spot(Strategy.StationKind.Firepit, inner, 0);
        Spot(Strategy.StationKind.Forge, inner, 2);
        Spot(Strategy.StationKind.Anvil, inner - 1, 2);
        Spot(Strategy.StationKind.Barrel, inner, -2);
        Spot(Strategy.StationKind.Barrel2, inner, -3);
        Spot(Strategy.StationKind.Barrel3, inner - 1, -3);
        Spot(Strategy.StationKind.Quern, inner - 1, -1);
        Spot(Strategy.StationKind.Firepit2, inner - 2, 0);
        Spot(Strategy.StationKind.Oven, inner - 2, 2); // the clay oven by the hearth
        // Outside the walls (fire risk): beyond the ditch on the right flank.
        Spot(Strategy.StationKind.Kiln, r + 6, 0);
        Spot(Strategy.StationKind.Charcoal, r + 6, 3);
        Spot(Strategy.StationKind.Bloomery, r + 6, -3);
        return spots;
    }

    /// <summary>A fenced paddock with a gate and a trough, outside the walls on the left flank.</summary>
    public static CastleStage Paddock(int index, BlockPos3 center, Func<int, int, int> groundY, V3 gateDir, int brothers)
    {
        int r = Math.Clamp(7 + brothers / 2, 7, 14);
        var gd = gateDir.HorizontalNormalized();
        (int fx, int fz) = Math.Abs(gd.X) > Math.Abs(gd.Z) ? (Math.Sign(gd.X), 0) : (0, gd.Z >= 0 ? 1 : -1);
        (int rx, int rz) = (-fz, fx);
        int cx = center.X - rx * (r + 10) + fx * index * 10, cz = center.Z - rz * (r + 10) + fz * index * 10;
        var list = new List<Placement>();
        foreach (var (x, z) in SquareRing(cx, cz, 4))
        {
            bool gate = (x - cx) * rx + (z - cz) * rz == 4 && Math.Abs((x - cx) * fx + (z - cz) * fz) == 0; // gate faces the castle
            list.Add(new(new BlockPos3(x, groundY(x, z), z), gate ? Material.FenceGate : Material.Fence, 20 + index));
        }
        list.Add(new(new BlockPos3(cx, groundY(cx, cz), cz), Material.Station, 20 + index) { StationKind = Strategy.StationKind.Trough });
        // Hens lay in a hen box when there is one (else on the bare ground, where the eggs are hard to find).
        if (index == 0) list.Add(new(new BlockPos3(cx - rx * 3 - fx * 3, groundY(cx - rx * 3 - fx * 3, cz - rz * 3 - fz * 3), cz - rz * 3 - fz * 3), Material.Station, 20) { StationKind = Strategy.StationKind.Henbox });
        return new CastleStage(20 + index, index == 0 ? "Paddock" : $"Paddock {index + 1}", list);
    }

    /// <summary>
    /// Counter-castle on contested ground (historically: a fort raised in a rival's territory to block him).
    /// A small ringwork: ditch, palisade, a lookout tower, a chest for supplies.
    /// </summary>
    public static CastleStage Outpost(BlockPos3 center, Func<int, int, int> groundY)
    {
        var list = new List<Placement> { new(At(center.X, center.Z, groundY), Material.Chest, 0), new(At(center.X + 1, center.Z, groundY), Material.Torch, 0) };
        foreach (var (x, z) in SquareRing(center.X, center.Z, 6))
        {
            if (z - center.Z == 6 && Math.Abs(x - center.X) <= 1) continue;
            int top = groundY(x, z) - 1;
            list.Add(new(new BlockPos3(x, top, z), Material.Ditch, 1));
        }
        foreach (var (x, z) in SquareRing(center.X, center.Z, 4))
        {
            if (z - center.Z == 4 && Math.Abs(x - center.X) <= 1) continue;
            int y0 = groundY(x, z);
            for (int h = 0; h < 3; h++) list.Add(new(new BlockPos3(x, y0 + h, z), Material.WoodWall, 1));
        }
        int ty = groundY(center.X - 2, center.Z - 2);
        BuildBox(list, center.X - 2, ty, center.Z - 2, 1, 1, 4, Material.WoodWall, Material.Floor, 1, doorDir: (0, 1));
        return new CastleStage(1, "Counter-castle", list.GroupBy(p => p.Pos).Select(g => g.Last()).ToList());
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
    /// <summary>
    /// The village church: a timber nave with a stone east end and an altar, beside the road on the gate side,
    /// clear of the demesne fields. Stage id 30.
    /// </summary>
    public static CastleStage Church(BlockPos3 center, Func<int, int, int> groundY, V3 gateDir, int brothers)
    {
        int r = Math.Clamp(7 + brothers / 2, 7, 14) + 7;
        var gd = gateDir.HorizontalNormalized();
        (int gx, int gz) = Math.Abs(gd.X) > Math.Abs(gd.Z) ? (Math.Sign(gd.X), 0) : (0, gd.Z >= 0 ? 1 : -1);
        int cx = center.X + gx * (r + 10) + gz * 20, cz = center.Z + gz * (r + 10) + gx * 20;
        int y = groundY(cx, cz);
        var list = new List<Placement>();
        // Nave 5 wide, 9 long along the road, door facing the road.
        BuildBox(list, cx, y, cz, gz != 0 ? 4 : 2, gz != 0 ? 2 : 4, 4, Material.WoodWall, Material.Roof, 30, doorDir: (gz != 0 ? 0 : -1, gz != 0 ? -1 : 0));
        // Stone east end (the sanctuary wall) and the altar before it.
        int ex = cx + (gz != 0 ? 4 : 0), ez = cz + (gz != 0 ? 0 : 4);
        for (int w = -2; w <= 2; w++)
            for (int h = 0; h < 4; h++)
                list.Add(new(new BlockPos3(ex + (gz != 0 ? 0 : w), y + h, ez + (gz != 0 ? w : 0)), Material.StoneWall, 30));
        list.Add(new(new BlockPos3(ex - (gz != 0 ? 2 : 0), y, ez - (gz != 0 ? 0 : 2)), Material.Altar, 30));
        return new CastleStage(30, "Village church", list.GroupBy(p => p.Pos).Select(g => g.Last()).ToList());
    }

    /// <summary>
    /// The cathedral, behind the castle on the side away from the gate: the great stone work of a mature Order, raised
    /// in four campaigns (footings and floor, nave walls, west towers, roof and high altar). Stage ids 40-43.
    /// </summary>
    public static List<CastleStage> Cathedral(BlockPos3 center, Func<int, int, int> groundY, V3 gateDir, int brothers)
    {
        int r = Math.Clamp(7 + brothers / 2, 7, 14);
        var gd = gateDir.HorizontalNormalized();
        (int gx, int gz) = Math.Abs(gd.X) > Math.Abs(gd.Z) ? (Math.Sign(gd.X), 0) : (0, gd.Z >= 0 ? 1 : -1);
        // Nave runs away from the castle; west front (with the towers) faces it.
        int along = r + 6 + 6 + 10; // past the outer wall's line
        int cx = center.X - gx * along, cz = center.Z - gz * along;
        int y = groundY(cx, cz);
        int hw = 4, hl = 9; // 9 wide, 19 long
        (int x, int z) At(int across, int len) => (cx + (gz != 0 ? across : -gx * len), cz + (gx != 0 ? across : -gz * len));
        var floor = new List<Placement>(); var walls = new List<Placement>(); var towers = new List<Placement>(); var roof = new List<Placement>();
        for (int a = -hw; a <= hw; a++)
            for (int l = -hl; l <= hl; l++)
            {
                var (x, z) = At(a, l);
                floor.Add(new(new BlockPos3(x, y - 1, z), Material.Floor, 40));
                bool edge = Math.Abs(a) == hw || Math.Abs(l) == hl;
                bool door = l == -hl && Math.Abs(a) <= 1;
                if (edge)
                    for (int h = 0; h < 7; h++)
                    {
                        if (door && h < 3) continue;
                        walls.Add(new(new BlockPos3(x, y + h, z), Material.StoneWall, 41));
                    }
                roof.Add(new(new BlockPos3(x, y + 7, z), Material.Roof, 43));
            }
        foreach (int side in new[] { -1, 1 })
            for (int a = -1; a <= 1; a++)
                for (int l = -1; l <= 1; l++)
                {
                    if (a == 0 && l == 0) continue;
                    var (x, z) = At(side * (hw + 2) + a, -hl + l);
                    for (int h = 0; h < 12; h++) towers.Add(new(new BlockPos3(x, y + h, z), Material.StoneWall, 42));
                }
        var (ax, az) = At(0, hl - 2);
        roof.Add(new(new BlockPos3(ax, y, az), Material.Altar, 43));
        roof.Add(new(new BlockPos3(At(0, hl - 1).x, y, At(0, hl - 1).z), Material.Torch, 43));
        return new List<CastleStage>
        {
            new(40, "Cathedral footings", floor),
            new(41, "Cathedral nave", walls.GroupBy(p => p.Pos).Select(g => g.Last()).ToList()),
            new(42, "Cathedral towers", towers.GroupBy(p => p.Pos).Select(g => g.Last()).ToList()),
            new(43, "Cathedral roof and high altar", roof.GroupBy(p => p.Pos).Select(g => g.Last()).ToList()),
        };
    }

    /// <summary>A road from a to b: the surface block (ground - 1) of each column on the straight line, one wide. Stage id 50.</summary>
    public static List<Placement> Road(V3 a, V3 b, Func<int, int, int> groundY, int skipNear = 0)
    {
        var cells = new List<Placement>();
        double len = a.HorizontalDistanceTo(b);
        int steps = (int)Math.Ceiling(len);
        var seen = new HashSet<(int, int)>();
        for (int i = 0; i <= steps; i++)
        {
            double t = steps == 0 ? 0 : (double)i / steps;
            int x = (int)Math.Floor(a.X + (b.X - a.X) * t), z = (int)Math.Floor(a.Z + (b.Z - a.Z) * t);
            if (!seen.Add((x, z))) continue;
            if (i < skipNear || i > steps - skipNear) continue; // inside the castles' own ground
            cells.Add(new Placement(new BlockPos3(x, groundY(x, z) - 1, z), Material.Road, 50));
        }
        return cells;
    }

    /// <summary>A waystation: a small timber tower (3x3, three high, roofed) with a torch, by the road. Stage id 51.</summary>
    public static CastleStage Waystation(BlockPos3 at, Func<int, int, int> groundY)
    {
        var list = new List<Placement>();
        int y = groundY(at.X, at.Z);
        BuildBox(list, at.X, y, at.Z, 1, 1, 3, Material.WoodWall, Material.Roof, 51, doorDir: (0, 1));
        list.Add(new(new BlockPos3(at.X, y, at.Z + 2), Material.Torch, 51));
        return new CastleStage(51, "Waystation", list.GroupBy(p => p.Pos).Select(g => g.Last()).ToList());
    }

    /// <summary>A small timber dovecote, raised on posts (stage 52).</summary>
    public static CastleStage Dovecote(BlockPos3 at, Func<int, int, int> groundY)
    {
        var list = new List<Placement>();
        int y = groundY(at.X, at.Z);
        BuildBox(list, at.X, y, at.Z, 1, 1, 4, Material.WoodWall, Material.Roof, 52, doorDir: (0, 1));
        list.Add(new(new BlockPos3(at.X, y, at.Z), Material.Ladder, 52));
        return new CastleStage(52, "Dovecote", list.GroupBy(p => p.Pos).Select(g => g.Last()).ToList());
    }

    /// <summary>A Rangers' lodge: a log hut (5x5 outside, three high, roofed) with two beds, a chest and a torch. Stage 60.</summary>
    public static CastleStage RangerLodge(BlockPos3 at, Func<int, int, int> groundY)
    {
        var list = new List<Placement>();
        int y = groundY(at.X, at.Z);
        BuildBox(list, at.X, y, at.Z, 2, 2, 3, Material.WoodWall, Material.Roof, 60, doorDir: (0, 1));
        list.Add(new(new BlockPos3(at.X - 1, y, at.Z), Material.Bed, 60) { Facing = (0, -1) });
        list.Add(new(new BlockPos3(at.X + 1, y, at.Z), Material.Bed, 60) { Facing = (0, -1) });
        list.Add(new(new BlockPos3(at.X, y, at.Z - 1), Material.Chest, 60));
        list.Add(new(new BlockPos3(at.X + 1, y, at.Z + 1), Material.Torch, 60));
        list.Add(new(new BlockPos3(at.X + 2, y, at.Z + 4), Material.Banner, 60)); // outside, by the door: this is the Rangers' house
        return new CastleStage(60, "Lodge", list.GroupBy(p => p.Pos).Select(g => g.Last()).ToList());
    }

    /// <summary>
    /// A banner on a seat's own ground: three to five blocks from the centre toward the gate, in the first cell no other
    /// placement of the layout uses. Added to the given stage (a lord raises his banner over his ringwork).
    /// </summary>
    public static void AddBanner(List<CastleStage> layout, int stage, BlockPos3 center, V3 gate, Func<int, int, int> groundY, string? tag)
    {
        if (layout.Count == 0) return;
        stage = Math.Clamp(stage, 0, layout.Count - 1);
        var taken = layout.SelectMany(s => s.Placements).Select(p => (p.Pos.X, p.Pos.Z)).ToHashSet();
        var g = gate.HorizontalNormalized();
        for (int d = 3; d <= 8; d++)
            for (int side = 0; side <= 3; side++)
                foreach (int sgn in new[] { 1, -1 })
                {
                    int x = center.X + (int)Math.Round(g.X * d - g.Z * side * sgn), z = center.Z + (int)Math.Round(g.Z * d + g.X * side * sgn);
                    if (taken.Contains((x, z))) continue;
                    layout[stage].Placements.Add(new Placement(new BlockPos3(x, groundY(x, z), z), Material.Banner, layout[stage].Index) { Tag = tag });
                    return;
                }
    }

    /// <summary>A hideout: a low sod hut (earth walls, two high, turf-and-thatch roof), a bed and a chest, no light. Stage 61.</summary>
    public static CastleStage Hideout(BlockPos3 at, Func<int, int, int> groundY)
    {
        var list = new List<Placement>();
        int y = groundY(at.X, at.Z);
        BuildBox(list, at.X, y, at.Z, 2, 1, 2, Material.Earth, Material.Roof, 61, doorDir: (0, 1));
        list.Add(new(new BlockPos3(at.X - 1, y, at.Z), Material.Bed, 61) { Facing = (1, 0) });
        list.Add(new(new BlockPos3(at.X + 1, y, at.Z), Material.Chest, 61));
        return new CastleStage(61, "Hideout", list.GroupBy(p => p.Pos).Select(g => g.Last()).ToList());
    }

    /// <summary>The village tavern: a log hall (9x7 outside, three high), a chest for the tavern's stores and torches. Stage 62.</summary>
    public static CastleStage Tavern(BlockPos3 at, Func<int, int, int> groundY)
    {
        var list = new List<Placement>();
        int y = groundY(at.X, at.Z);
        BuildBox(list, at.X, y, at.Z, 4, 3, 3, Material.WoodWall, Material.Roof, 62, doorDir: (0, 1));
        list.Add(new(new BlockPos3(at.X - 3, y, at.Z - 2), Material.Chest, 62));
        list.Add(new(new BlockPos3(at.X + 3, y, at.Z - 2), Material.Torch, 62));
        list.Add(new(new BlockPos3(at.X - 3, y, at.Z + 2), Material.Torch, 62));
        return new CastleStage(62, "Tavern", list.GroupBy(p => p.Pos).Select(g => g.Last()).ToList());
    }

    private static int fz2(int gx, int gz) => gz;   // left of (gx, gz) is (gz, -gx)
    private static int fx2(int gx, int gz) => -gx;

    /// <summary>
    /// The barracks: a long log hall against the side wall of the bailey, one bed per brother (up to 20) in two rows,
    /// heads to the walls and an aisle down the middle, a door at the front end, a torch inside.
    /// </summary>
    private static List<Placement> Barracks(BlockPos3 center, Func<int, int, int> groundY, int r, int gx, int gz, int sx, int sz, int brothers)
    {
        int beds = Math.Clamp(brothers, 2, 2 * (r - 4));
        int perSide = (beds + 1) / 2;
        int halfLen = (perSide + 1) / 2 + 1; // bed rows run -(halfLen-1)..(halfLen-1); the ends stay clear for the door and the torch
        int bx = center.X + sx * (r - 5), bz = center.Z + sz * (r - 5);
        int y0 = groundY(bx, bz);
        var list = new List<Placement>();
        // Long axis along the gate direction; the hall is 3 wide inside (bed, aisle, bed; a bed is 2 long, so 5 wide inside).
        int hxW = gx != 0 ? halfLen + 1 : 3, hzW = gz != 0 ? halfLen + 1 : 3;
        BuildBox(list, bx, y0, bz, hxW, hzW, 3, Material.WoodWall, Material.Roof, 0, doorDir: (gx, gz));
        int n = 0;
        for (int i = -(halfLen - 1); i <= halfLen - 1 && n < beds; i++)
        {
            foreach (int side in new[] { -1, 1 })
            {
                if (n >= beds) break;
                // Foot one cell off the aisle, head against the wall.
                int fx = bx + gx * i + sx * side * 1, fz = bz + gz * i + sz * side * 1;
                list.Add(new(new BlockPos3(fx, y0, fz), Material.Bed, 0) { Facing = (sx * side, sz * side) });
                n++;
            }
        }
        list.Add(new(new BlockPos3(bx - gx * halfLen, y0, bz - gz * halfLen), Material.Torch, 0)); // on the floor at the far end of the aisle
        return list;
    }

    /// <summary>
    /// A food cellar beside the hall, on the bailey side: a 3x3 room two high, dug out under the turf so the natural
    /// soil is its walls and roof, with a stepped trench down to its opening. This is how players keep food in 1.22
    /// (wiki Guide:Cellar): a room no bigger than 7x7x7 whose walls are mostly stone, soil or ceramic and that lets in
    /// no sky is cooler than outside, down to about a quarter of the spoil rate with storage vessels in it. A room only
    /// counts once a real door closes it (a crude door does not); the Order leaves door cells open for now, so the
    /// cellar is only cool once a door is hung. Its chest is placed after the dig, tagged "cellar": food goes there.
    /// Digs are within the reach of a man standing on the turf (3 down), so nothing here needs tunnelling.
    /// </summary>
    public const string CellarChestTag = "cellar-chest", CellarTag = "cellar", CellarDoorTag = "cellar-door";

    public static List<Placement> Cellar(int hx, int hz, BlockPos3 center, int r, Func<int, int, int> groundY, int stage, ISet<(int, int)> taken)
    {
        // Room cells a = 0..2 out from the hall, b = -1..1 across, starting 4 out from the hall's centre (clear of its
        // wall), then the steps at a = 3..5. The first side that fits inside the palisade and clear of everything else:
        // toward the middle of the bailey first, then either flank, then behind.
        int dxc = center.X - hx, dzc = center.Z - hz;
        (int, int) main = Math.Abs(dxc) >= Math.Abs(dzc) ? (Math.Sign(dxc) == 0 ? 1 : Math.Sign(dxc), 0) : (0, Math.Sign(dzc));
        var sides = new[] { main, (-main.Item2, main.Item1), (main.Item2, -main.Item1), (-main.Item1, -main.Item2) };
        foreach (var (ax, az) in sides)
        foreach (int shift in new[] { 0, -2, 2, -4, 4 }) // slid along the hall's side if something is in the way
        {
            (int bx, int bz) = (-az, ax);
            int ox = hx + ax * 4 + bx * shift, oz = hz + az * 4 + bz * shift;
            (int x, int z) C(int a, int b) => (ox + ax * a + bx * b, oz + az * a + bz * b);
            bool fits = true;
            for (int a = 0; a <= 5 && fits; a++)
                for (int b = -1; b <= 1 && fits; b++)
                {
                    if (a >= 3 && b != 0) continue;
                    var (x, z) = C(a, b);
                    fits = Math.Abs(x - center.X) <= r - 1 && Math.Abs(z - center.Z) <= r - 1 && !taken.Contains((x, z));
                }
            if (fits) return CellarAt(C, groundY(C(1, 0).x, C(1, 0).z), stage);
        }
        return new List<Placement>(); // no room in this bailey
    }

    private static List<Placement> CellarAt(Func<int, int, (int x, int z)> C, int g, int stage)
    {
        // g: first air above the turf at the room's middle.
        var list = new List<Placement>();
        for (int a = 0; a <= 2; a++)
            for (int b = -1; b <= 1; b++)
            {
                var (x, z) = C(a, b);
                list.Add(new(new BlockPos3(x, g - 2, z), Material.Ditch, stage));
                // The corner where the cellar's chest will stand once the hole is dug (a placement holds one block, so
                // the chest is planned after the stage is done, on this spot: see GrandMaster.PlanCellar).
                list.Add(new(new BlockPos3(x, g - 3, z), Material.Ditch, stage) { Tag = a == 0 && b == -1 ? CellarChestTag : null });
            }
        // The way in, from the far side (toward the yard): steps of one block down to the room's floor.
        // a=3 opening (3 deep under open sky so a man can walk in upright), a=4 two deep, a=5 one deep, then the yard.
        foreach (var (a, depth) in new[] { (3, 3), (4, 2), (5, 1) })
        {
            var (x, z) = C(a, 0);
            // The opening's bottom cell (a=3, 3 down) is where the cellar's door hangs once the Order has one.
            for (int d = 1; d <= depth; d++) list.Add(new(new BlockPos3(x, g - d, z), Material.Ditch, stage) { Tag = a == 3 && d == 3 ? CellarDoorTag : null });
        }
        return list;
    }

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

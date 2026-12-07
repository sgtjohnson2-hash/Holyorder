using System;
using System.Collections.Generic;
using System.Linq;

namespace HolyOrder.Core.Building;

/// <summary>What a builder is asked for: why, where, for whom, with what means and in which manner.</summary>
public sealed record ArchRequest
{
    /// <summary>house, barracks, store, hall, longhouse.</summary>
    public string Purpose { get; init; } = "house";
    public BlockPos3 At { get; init; }
    /// <summary>The way the front door faces (the street, the bailey).</summary>
    public (int X, int Z) Front { get; init; } = (0, 1);
    public int Occupants { get; init; } = 2;
    /// <summary>0 poor .. 1 rich: size, rooms, material, ornament.</summary>
    public double Wealth { get; init; } = 0.3;
    /// <summary>The builders' manner: "order" (austere, martial), "council", "theocracy", "commune", "tyranny", "folk".</summary>
    public string Culture { get; init; } = "order";
    /// <summary>Stone can be quarried and dressed (a mason and the tools exist).</summary>
    public bool Stone { get; init; }
    /// <summary>Per site: two builders never make the same house.</summary>
    public int Seed { get; init; }
    public int Stage { get; init; }
    public string Name { get; init; } = "";
}

/// <summary>
/// Emergent building (0.9 core): need -> program (rooms) -> form (how the rooms are massed) -> modules (walls,
/// roofs, openings, furniture) -> placements, fitted to the ground. Every placement is still built by hand by the
/// crews like any castle stage. Forms are historical medieval types (cottage, long-house with byre, hall-house,
/// L-plan, tower house), chosen by purpose, wealth, culture and a per-site seed so neighbours differ.
/// </summary>
public static class Architect
{
    public sealed record Room(string Name, int W, int D, int Beds, bool Chest, bool Torch);

    /// <summary>The rooms a purpose needs for this many people at this wealth.</summary>
    public static List<Room> Program(ArchRequest r, Random rng)
    {
        var rooms = new List<Room>();
        switch (r.Purpose)
        {
            case "barracks":
            {
                // A dormitory: one bed per man in two rows down an aisle (the Rule's common dormitory), lit at night.
                int perRow = Math.Max(1, (r.Occupants + 1) / 2);
                rooms.Add(new Room("dormitory", perRow + 2, 5, r.Occupants, true, true));
                if (r.Wealth > 0.5) rooms.Add(new Room("armoury", 3, 5, 0, true, false));
                break;
            }
            case "store":
                rooms.Add(new Room("store", 3 + Math.Min(9, r.Occupants / 4), 3 + (r.Wealth > 0.4 ? 1 : 0), 0, true, false));
                break;
            case "hall":
                rooms.Add(new Room("hall", 7 + (int)(r.Wealth * 6), 5 + (int)(r.Wealth * 2), 0, false, true));
                rooms.Add(new Room("solar", 4, 4, 2, true, true));
                if (r.Wealth > 0.5) rooms.Add(new Room("service", 3, 4, 0, true, false));
                break;
            default: // house
            {
                int beds = Math.Clamp((r.Occupants + 1) / 2, 1, 6);
                rooms.Add(new Room("hall-room", 3 + Math.Min(4, r.Occupants / 2) + (int)(r.Wealth * 2), 3 + (r.Wealth > 0.5 ? 1 : 0), beds, true, true));
                if (r.Wealth > 0.45 || r.Occupants > 5) rooms.Add(new Room("chamber", 3, 3, Math.Max(0, beds - 2), false, false));
                break;
            }
        }
        return rooms;
    }

    /// <summary>How the rooms are massed. Returns the form's name.</summary>
    public static string ChooseForm(ArchRequest r, List<Room> rooms, Random rng)
    {
        if (r.Purpose == "barracks" || r.Purpose == "store") return "range";
        if (r.Purpose == "house" && r.Wealth < 0.35 && r.Culture is "folk" or "commune" && rng.NextDouble() < 0.5) return "longhouse";
        if (rooms.Count == 1) return "range";
        if (r.Wealth > 0.7 && r.Stone && rng.NextDouble() < (r.Culture is "order" or "tyranny" ? 0.6 : 0.3)) return "tower";
        return rng.NextDouble() < 0.5 ? "L" : "range";
    }

    public static CastleStage Design(ArchRequest r, Func<int, int, int> groundY)
    {
        var rng = new Random(r.Seed ^ (r.At.X * 73856093) ^ (r.At.Z * 19349663));
        var rooms = Program(r, rng);
        string form = ChooseForm(r, rooms, rng);
        // Walls: cob or sod for the poor folk, log for most, stone for the rich where it can be dressed.
        Material wall = r.Stone && r.Wealth > 0.6 ? Material.StoneWall : r.Wealth < 0.2 && r.Culture is "folk" or "commune" ? Material.Earth : Material.WoodWall;
        var list = new List<Placement>();
        var (fx, fz) = r.Front;
        // Long axis across the front (a house faces its street with its long side), rooms laid side by side.
        (int ax, int az) = (fz != 0 ? 1 : 0, fx != 0 ? 1 : 0); // along the front
        int x0 = r.At.X, z0 = r.At.Z;
        // The range is centred on the plot: rooms side by side, sharing party walls.
        int total = form == "L" ? rooms[0].W + 2 : rooms.Sum(rm => rm.W + 1) + 1;
        int offset = -total / 2;
        int height = form == "tower" ? 7 : r.Purpose == "hall" ? 4 : 3;
        for (int i = 0; i < rooms.Count; i++)
        {
            var room = rooms[i];
            int w = room.W + 2, d = room.D + 2; // outer size
            int cx, cz;
            if (form == "L" && i > 0)
            {
                // The cross-wing: set back behind the end of the main range.
                cx = x0 + ax * offset - fx * (d / 2 + 1);
                cz = z0 + az * offset - fz * (d / 2 + 1);
            }
            else
            {
                cx = x0 + ax * (offset + w / 2);
                cz = z0 + az * (offset + w / 2);
            }
            int hx = ax != 0 ? w / 2 : d / 2, hz = ax != 0 ? d / 2 : w / 2;
            int h = form == "tower" && i == 0 ? height : Math.Min(height, 4);
            int floor = FitPlot(list, cx, cz, hx, hz, groundY, r.Stage, r.Stone ? Material.StoneWall : Material.Earth);
            Walls(list, cx, floor, cz, hx, hz, h, wall, r.Stage, (fx, fz), windows: r.Wealth > 0.3, door: i == 0 || form == "L");
            GableRoof(list, cx, floor + h, cz, hx, hz, ax != 0, r.Stage, wall);
            Furnish(list, room, cx, floor, cz, hx, hz, (fx, fz), r.Stage);
            if (form == "tower" && i == 0) Floors(list, cx, floor, cz, hx, hz, h, r.Stage);
            if (form == "longhouse") { list.AddRange(Byre(cx + ax * (w / 2 + 2), floor, cz + az * (w / 2 + 2), r.Stage)); }
            offset += form == "L" && i > 0 ? 0 : w - 1; // rooms share their party wall
        }
        string name = string.IsNullOrEmpty(r.Name) ? $"{r.Purpose} ({form})" : r.Name;
        return new CastleStage(r.Stage, name, list.GroupBy(p => p.Pos).Select(g => g.Last()).ToList());
    }

    /// <summary>
    /// Fits the footprint to the ground: the floor sits at the median ground height; high ground inside is cut away
    /// (Breach), low ground under the walls is built up (a plinth of earth, or stone where it can be had).
    /// Returns the floor height (the first wall course).
    /// </summary>
    public static int FitPlot(List<Placement> list, int cx, int cz, int hx, int hz, Func<int, int, int> groundY, int stage, Material plinth)
    {
        var heights = new List<int>();
        for (int dx = -hx; dx <= hx; dx++) for (int dz = -hz; dz <= hz; dz++) heights.Add(groundY(cx + dx, cz + dz));
        heights.Sort();
        int floor = heights[heights.Count / 2];
        for (int dx = -hx; dx <= hx; dx++)
            for (int dz = -hz; dz <= hz; dz++)
            {
                int g = groundY(cx + dx, cz + dz);
                for (int y = floor; y < g; y++) list.Add(new(new BlockPos3(cx + dx, y, cz + dz), Material.Ditch, stage)); // cut into the slope with a shovel
                for (int y = g; y < floor; y++) list.Add(new(new BlockPos3(cx + dx, y, cz + dz), plinth, stage));      // build up the low side
            }
        return floor;
    }

    private static void Walls(List<Placement> list, int cx, int y0, int cz, int hx, int hz, int height, Material wall, int stage, (int x, int z) front, bool windows, bool door)
    {
        int doorX = cx + front.x * hx, doorZ = cz + front.z * hz;
        for (int dx = -hx; dx <= hx; dx++)
            for (int dz = -hz; dz <= hz; dz++)
            {
                if (Math.Abs(dx) != hx && Math.Abs(dz) != hz) continue;
                bool corner = Math.Abs(dx) == hx && Math.Abs(dz) == hz;
                for (int h = 0; h < height; h++)
                {
                    int x = cx + dx, z = cz + dz;
                    if (door && x == doorX && z == doorZ && h < 2) { if (h == 0) list.Add(new(new BlockPos3(x, y0, z), Material.Door, stage)); continue; }
                    // Windows: an opening at eye height every third block of a long wall, never at a corner.
                    int run = Math.Abs(dz) == hz ? dx : dz;
                    if (windows && !corner && h == 1 && run % 3 == 0 && height >= 3) continue;
                    list.Add(new(new BlockPos3(x, y0 + h, z), wall, stage));
                }
            }
    }

    /// <summary>A pitched roof: courses stepping in from the eaves to the ridge, gable ends walled up.</summary>
    private static void GableRoof(List<Placement> list, int cx, int y, int cz, int hx, int hz, bool ridgeAlongX, int stage, Material gable)
    {
        int span = ridgeAlongX ? hz : hx;
        for (int k = 0; k <= span; k++)
        {
            for (int dx = -hx; dx <= hx; dx++)
                for (int dz = -hz; dz <= hz; dz++)
                {
                    int across = ridgeAlongX ? Math.Abs(dz) : Math.Abs(dx);
                    int along = ridgeAlongX ? Math.Abs(dx) : Math.Abs(dz);
                    int alongMax = ridgeAlongX ? hx : hz;
                    if (across == span - k) list.Add(new(new BlockPos3(cx + dx, y + k, cz + dz), Material.Roof, stage));
                    else if (across < span - k && along == alongMax) list.Add(new(new BlockPos3(cx + dx, y + k, cz + dz), gable, stage)); // gable
                }
        }
    }

    private static void Floors(List<Placement> list, int cx, int y0, int cz, int hx, int hz, int height, int stage)
    {
        for (int level = 3; level < height; level += 3)
            for (int dx = -hx + 1; dx < hx; dx++)
                for (int dz = -hz + 1; dz < hz; dz++)
                {
                    bool stair = dx == -hx + 1 && dz == -hz + 1;
                    list.Add(new(new BlockPos3(cx + dx, y0 + level, cz + dz), stair ? Material.Ladder : Material.Floor, stage));
                }
        for (int h = 0; h < height - 1; h++) list.Add(new(new BlockPos3(cx - hx + 1, y0 + h, cz - hz + 1), Material.Ladder, stage));
    }

    private static void Furnish(List<Placement> list, Room room, int cx, int y0, int cz, int hx, int hz, (int x, int z) front, int stage)
    {
        // Beds against the back wall, heads to it; then the side walls.
        int placed = 0;
        int backX = cx - front.x * (hx - 1), backZ = cz - front.z * (hz - 1);
        var spots = new List<(int X, int Z, (int, int) Head)>();
        int alongHalf = front.z != 0 ? hx - 1 : hz - 1;
        for (int a = -alongHalf; a <= alongHalf; a++)
            spots.Add(front.z != 0 ? (cx + a, backZ + front.z, (0, -front.z)) : (backX + front.x, cz + a, (-front.x, 0)));
        foreach (var s in spots)
        {
            if (placed >= room.Beds) break;
            list.Add(new(new BlockPos3(s.X, y0, s.Z), Material.Bed, stage) { Facing = s.Head });
            placed++;
        }
        // Rows facing the first: the dormitory's second row.
        if (placed < room.Beds)
            foreach (var s in spots)
            {
                if (placed >= room.Beds) break;
                int fx2 = front.z != 0 ? s.X : s.X + front.x * 2, fz2 = front.z != 0 ? s.Z + front.z * 2 : s.Z; // across the aisle
                list.Add(new(new BlockPos3(fx2, y0, fz2), Material.Bed, stage) { Facing = (front.x, front.z) });
                placed++;
            }
        if (room.Chest) list.Add(new(new BlockPos3(cx + (front.z != 0 ? hx - 1 : 0), y0, cz + (front.x != 0 ? hz - 1 : 0)), Material.Chest, stage));
        if (room.Torch) list.Add(new(new BlockPos3(cx - (front.z != 0 ? hx - 1 : 0), y0, cz - (front.x != 0 ? hz - 1 : 0)), Material.Torch, stage));
    }

    /// <summary>The long-house's byre: a fenced pen against the gable end where the household's beasts are kept.</summary>
    private static IEnumerable<Placement> Byre(int cx, int y0, int cz, int stage)
    {
        for (int dx = -2; dx <= 2; dx++)
            for (int dz = -2; dz <= 2; dz++)
                if (Math.Abs(dx) == 2 || Math.Abs(dz) == 2)
                    yield return new(new BlockPos3(cx + dx, y0, cz + dz), dx == 0 && dz == 2 ? Material.FenceGate : Material.Fence, stage);
    }
}

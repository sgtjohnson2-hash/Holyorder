using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Knights;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// Mining and the serfs' trades from the first day (Bill: "serfs should know how to mine, dig shafts, they should
/// start gathering immediately"). Loose ore lying on the ground (malachite, native copper, cassiterite) is the sign a
/// player reads: the vein lies under it. A serf with a pick cuts a stairway down beside it (the mod's Mine order:
/// one forward and one down a step, so nobody falls) and takes what shows in the walls. With no sign known, the
/// quarryman cuts a trial stair a little way from the camp, as a new player digs down looking for ore.
/// </summary>
public sealed partial class GrandMaster
{
    /// <summary>Steps a miner cuts in one go before coming up with his pack.</summary>
    public int MineStepsPerTrip { get; set; } = 12;
    /// <summary>Trips down one stair before it is left (12 steps a trip: some 70 blocks down at most).</summary>
    public int MineTripsPerStair { get; set; } = 6;
    private readonly Dictionary<(int, int), int> mineTrips = new();
    private int Trips(V3 h) => mineTrips.GetValueOrDefault(((int)h.X, (int)h.Z));
    private void Tripped(V3 h) => mineTrips[((int)h.X, (int)h.Z)] = Trips(h) + 1;

    private void PlanMining(WorldSnapshot snap, V3 near, List<Job> jobs, bool founding)
    {
        if (!snap.Knights.Any(k => k.HasPickaxe)) return;
        var signs = state.Resources.Where(r => (r.Kind is "copper" or "tin" or "ore") && r.Failures < 3 && r.Pos.Center.HorizontalDistanceTo(near) < 160
                                               && !InDanger(r.Pos.Center, snap))
            .OrderBy(r => r.Pos.Center.HorizontalDistanceTo(near)).ToList();
        // One stair per vein: signs within 12 of one another are the same.
        var veins = new List<ResourceMemory>();
        foreach (var s in signs) if (veins.All(v => v.Pos.Center.HorizontalDistanceTo(s.Pos.Center) > 12)) veins.Add(s);
        int n = 0;
        foreach (var v in veins.Take(2))
        {
            // A node found deep with the prospecting pick: the stair starts as far off as the ore lies deep, pointing at it.
            int depth = lastTerrain is { } lt ? lt.GroundY(v.Pos.X, v.Pos.Z) - v.Pos.Y : 0;
            var head = depth > 4 ? DeepStairHead(v.Pos, depth) : StairHead(v.Pos.Center + new V3(3, 0, 0));
            int trips = Math.Max(MineTripsPerStair, (depth + 6) / Math.Max(1, MineStepsPerTrip) + 2);
            if (head is not V3 h || Trips(h) >= trips) continue;
            string what = v.Kind == "tin" ? "tin" : v.Kind == "copper" ? "copper" : "ore";
            var vein = v;
            jobs.Add(new Job { Label = $"Mine (gather ore): follow the {what} down ({++n})", Priority = founding ? 5.8 : 4.8, Slots = 1, Where = h, PracticeKey = "gather:stones",
                Affinity = t => 0.6 + t.Diligence * 0.5,
                CanDo = k => k.HasPickaxe && k.FreeSlots >= 3 && !state.Knights[k.EntityId].Ranger,
                Make = _ => { Tripped(h); return new Order { Kind = OrderKind.Mine, Target = h, Quantity = MineStepsPerTrip, ResourceKind = "ore", Reason = $"mine the {what} under the loose ore" }; } });
        }
        // A trial stair only while the Order is new and knows no vein: once it has walls, stone comes from the quarry.
        if (n == 0 && founding)
        {
            // A trial stair: off the camp's ground (beyond 24), on the side away from danger.
            double a = (state.FoundingId?.GetHashCode() ?? 7) % 4 * Math.PI / 2;
            var head = StairHead(near + new V3(Math.Cos(a) * 28, 0, Math.Sin(a) * 28));
            if (head is V3 h && Trips(h) < MineTripsPerStair)
                jobs.Add(new Job { Label = "Mine (gather ore): a trial stair", Priority = 6, Slots = 1, Where = h, PracticeKey = "gather:stones",
                    Affinity = t => 0.5 + t.Diligence * 0.5,
                    CanDo = k => k.HasPickaxe && k.FreeSlots >= 3 && !state.Knights[k.EntityId].Ranger,
                    Make = _ => { Tripped(h); return new Order { Kind = OrderKind.Mine, Target = h, Quantity = MineStepsPerTrip, ResourceKind = "ore", Reason = "cut a trial stair for ore" }; } });
        }
    }

    /// <summary>
    /// Where to start a stair that reaches a block lying depth down: depth blocks off horizontally, in one of the four
    /// directions, at a spot whose stair runs toward the ore (the mod picks a stair's heading from the spot, (31x + z) mod 4
    /// over north, east, south, west), shifted sideways a block or two when needed (the stair takes ore in its walls).
    /// </summary>
    private V3? DeepStairHead(BlockPos3 ore, int depth)
    {
        var dirs = new (int dx, int dz)[] { (0, -1), (1, 0), (0, 1), (-1, 0) }; // N E S W, the mod's BlockFacing.HORIZONTALS
        for (int d = 0; d < 4; d++)
            foreach (int side in new[] { 0, 1, -1, 2, -2 })
            {
                var (dx, dz) = dirs[d];
                int x = ore.X - dx * depth + dz * side, z = ore.Z - dz * depth - dx * side;
                if ((int)((uint)(x * 31 + z) % 4) != d) continue;
                if (StairHead(new V3(x + 0.5, ore.Y, z + 0.5)) is V3 h) return h;
            }
        return null;
    }

    /// <summary>The ground at a spot, if it can be read (never a column that isn't loaded, never inside the camp).</summary>
    private V3? StairHead(V3 at)
    {
        int x = (int)Math.Floor(at.X), z = (int)Math.Floor(at.Z);
        int y = lastTerrain?.GroundY(x, z) ?? (int)at.Y;
        if (y <= 1) return null;
        if (HomeV is V3 home && new V3(x, y, z).HorizontalDistanceTo(home) < 20) return null;
        return new V3(x + 0.5, y, z + 0.5);
    }

    /// <summary>
    /// Each serf's own trade, from the first hour (the founding kit dealt them out: woodcutter, digger, husbandman,
    /// hunter, smith, quarryman, reaper, carpenter). A man does what he knows, near the band, while the others look
    /// for shelter and the site; the camp's own jobs take over once it is planned.
    /// </summary>
    private void TradeJobs(WorldSnapshot snap, V3 near, List<Job> jobs)
    {
        string? TradeOf(KnightState k) => state.Knights.TryGetValue(k.EntityId, out var p) && p.Estate == Estate.Serf ? p.Trade : null;
        void Add(string label, string practice, double pri, Func<KnightState, Order> make, Func<KnightState, bool>? also = null) =>
            jobs.Add(new Job { Label = label, Priority = pri, Slots = Math.Max(2, snap.Knights.Count / 8), PracticeKey = practice,
                CanDo = k => TradeOf(k) == practice && k.FreeSlots > 1 && (also == null || also(k)), Make = make });
        Add("Serf trade, gather: fell timber", "gather:wood", 5.7, k => new Order { Kind = OrderKind.Gather, ResourceKind = "wood", Quantity = 8, Target = near, Reason = "fell timber for the camp" });
        Add("Serf trade, gather: dig clay", "dig", 5.7, k => new Order { Kind = OrderKind.Gather, ResourceKind = "clay", Quantity = 8, Target = GatherTarget("clay") ?? near, Reason = "dig clay for pots and molds" });
        Add("Serf trade, gather: cut grass for twine", "gather:food", 5.7, k => new Order { Kind = OrderKind.Gather, ResourceKind = "fiber", Quantity = 8, Target = near, Reason = "cut grass for twine" });
        Add("Serf trade, gather: forage", "farm", 5.6, k => new Order { Kind = OrderKind.Gather, ResourceKind = "food", Quantity = 6, Target = near, Reason = "forage and look for seed" });
        Add("Serf trade, gather: gather stones", "gather:stones", 5.5, k => new Order { Kind = OrderKind.Gather, ResourceKind = "stones", Quantity = 8, Target = near, Reason = "gather stones" }, k => !k.HasPickaxe);
        Add("Serf trade, gather: gather flint", "craft", 5.6, k => new Order { Kind = OrderKind.Gather, ResourceKind = "flint", Quantity = 6, Target = near, Reason = "gather flint for tools" });
        Add("Serf trade, gather: gather sticks", "build", 5.6, k => new Order { Kind = OrderKind.Gather, ResourceKind = "sticks", Quantity = 10, Target = near, Reason = "gather sticks for building" });
        PlanMining(snap, near, jobs, founding: true);
    }
}

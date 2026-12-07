using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// Sieges, the way they mostly went: invest the place, raise a siege camp (a counter-castle) within sight of it,
/// then assault: sappers open a breach with picks and axes at real block-breaking speed while ladders go up where
/// the wall is high, and the host stands ready to storm in. No siege engines: vanilla has none, and the Order
/// does not get what players don't.
/// </summary>
public sealed partial class GrandMaster
{
    private void NoteStrongholds(WorldSnapshot snap)
    {
        foreach (var s in snap.Structures)
        {
            if (!state.Intel.TryGetValue(s.Group, out var intel)) continue;
            if (s.BlockCount < 12) continue;
            bool first = intel.Stronghold == null;
            intel.Stronghold = s.Center;
            intel.StrongholdSize = s.BlockCount;
            intel.StrongholdWallHeight = s.WallHeight;
            if (s.Walls.Count > 0) intel.StrongholdWalls = s.Walls.Take(64).ToList();
            if (first) D.Note($"Scouts found the {s.Group}'s hold: {s.BlockCount} worked blocks, walls {s.WallHeight} high.");
        }
    }

    /// <summary>Decide to besiege instead of marching straight in: when the enemy sits behind walls.</summary>
    private bool TryStartSiege(EnemyIntel target, double ratio, double nowDays)
    {
        if (target.Stronghold is not V3 hold || target.StrongholdWallHeight < 2) return false;
        if (state.Sieges.Any(s => s.Phase != "done")) return true; // already at it
        state.Sieges.Add(new SiegeState { Group = target.Group, Target = hold, StartedDays = nowDays, Phase = "invest" });
        D.Note($"The {target.Group} hide behind walls. We invest their hold and dig in (odds {ratio:0.00}).");
        return true;
    }

    private void PlanSiege(WorldSnapshot snap, List<KnightState> alive, List<Job> jobs)
    {
        var siege = state.Sieges.FirstOrDefault(s => s.Phase != "done");
        if (siege == null || state.Home is not BlockPos3 home || lastTerrain == null) return;
        state.Intel.TryGetValue(siege.Group, out var intel);
        var host = alive.Where(k => k.Weapon.Class != WeaponClass.None && k.HealthFraction > 0.6 && !guardRoster.Contains(k.EntityId)
                                    && state.Knights.TryGetValue(k.EntityId, out var p) && p.IsFighter && p.Office != Office.Steward).ToList();

        // A siege that has bled us white is lifted. Knowing when to give up is part of the craft.
        if (host.Count < 3 || snap.TotalDays - siege.StartedDays > 12)
        {
            siege.Phase = "done";
            D.Note($"The siege of the {siege.Group} hold is lifted. {(host.Count < 3 ? "Too few of us remain fit to fight." : "It has dragged on too long.")}");
            if (intel != null) intel.TimesTheyBeatUs++;
            return;
        }

        V3 toHome = (home.Center - siege.Target).HorizontalNormalized();
        switch (siege.Phase)
        {
            case "invest":
            {
                V3 c = siege.Target + toHome * 30;
                var campPos = new BlockPos3((int)Math.Floor(c.X), lastTerrain.GroundY((int)Math.Floor(c.X), (int)Math.Floor(c.Z)), (int)Math.Floor(c.Z));
                siege.Camp = campPos;
                state.Outposts.Add(new Outpost { Center = campPos, Name = $"the siege camp before the {siege.Group}", Layout = CastlePlanner.Outpost(campPos, lastTerrain.GroundY), FoundedDays = snap.TotalDays });
                siege.Phase = "camp";
                break;
            }
            case "camp":
            {
                var camp = state.Outposts.FirstOrDefault(o => siege.Camp is BlockPos3 cp && o.Center.Equals(cp));
                int placed = camp?.Layout.Placements.Count(p => state.Placed.Contains(FactionState.Key(p.Pos))) ?? 0;
                int total = Math.Max(1, camp?.Layout.Placements.Count ?? 1);
                // The host camps there while sappers and carpenters work; storm when the camp can hold.
                foreach (var k in host.Take(Math.Max(2, host.Count / 2)))
                {
                    long id = k.EntityId;
                    jobs.Add(new Job { Label = "Siege: hold the camp", Priority = 5, CanDo = kk => kk.EntityId == id,
                        Make = _ => new Order { Kind = OrderKind.MoveTo, Target = siege.Camp!.Value.Center, Mounted = true, Reason = "man the siege lines" } });
                }
                if (placed * 2 >= total || snap.TotalDays - siege.StartedDays > 2)
                {
                    siege.Phase = "assault";
                    siege.Assaults++;
                    PlanBreach(siege, intel);
                    D.Note($"Assault on the {siege.Group} hold. Sappers to the wall{(intel?.StrongholdWallHeight >= 3 ? ", ladders up" : "")}!");
                }
                break;
            }
            case "assault":
            {
                // Breach and ladders are placements like any building work, done at the game's own speed.
                bool breachLeft = siege.Breach.Count > 0 && PlanPlacements(siege.Breach.Select(b => new Placement(b, Material.Breach, 40)).ToList(),
                    $"{siege.Group} wall", 7, snap, jobs, "Siege: breach");
                var ladders = LadderSpots(siege, intel);
                bool laddersLeft = ladders.Count > 0 && PlanPlacements(ladders, $"{siege.Group} wall", 6.5, snap, jobs, "Siege: ladders");
                V3 rally = siege.Breach.Count > 0 ? siege.Breach[0].Center + toHome * 4 : siege.Target + toHome * 8;
                V3 dest = breachLeft && laddersLeft ? rally : siege.Target;
                foreach (var k in host)
                {
                    long id = k.EntityId;
                    jobs.Add(new Job { Label = breachLeft && laddersLeft ? "Siege: form up for the storm" : "Siege: storm the hold", Priority = 7.5,
                        CanDo = kk => kk.EntityId == id,
                        Make = _ => new Order { Kind = OrderKind.MoveTo, Target = dest, Reason = dest == siege.Target ? "storm!" : "form up below the wall" } });
                }
                // Inside, and no enemy left to see: the hold is ours.
                bool inside = alive.Count(k => k.Pos.HorizontalDistanceTo(siege.Target) < 8) >= 2;
                bool enemyHere = snap.Sightings.Any(s => s.GroupKey == siege.Group && s.Pos.HorizontalDistanceTo(siege.Target) < 30);
                if (inside && !enemyHere)
                {
                    siege.Phase = "done";
                    if (intel != null) { intel.TimesWeBeatThem++; intel.Stronghold = null; }
                    D.Note($"The {siege.Group} hold has fallen. The siege camp becomes our march fort.");
                }
                break;
            }
        }
    }

    /// <summary>Two blocks wide, up to three high, at the wall block nearest the camp (the gate if we saw one).</summary>
    private static void PlanBreach(SiegeState siege, EnemyIntel? intel)
    {
        var walls = intel?.StrongholdWalls ?? new List<BlockPos3>();
        if (walls.Count == 0) return;
        V3 from = siege.Camp?.Center ?? siege.Target;
        var start = walls.OrderBy(w => w.Center.HorizontalDistanceTo(from)).First();
        var gap = walls.Where(w => Math.Abs(w.X - start.X) <= 1 && Math.Abs(w.Z - start.Z) <= 1 && w.Y >= start.Y && w.Y <= start.Y + 2)
            .OrderBy(w => w.Center.HorizontalDistanceTo(start.Center)).Take(6).ToList();
        siege.Breach = gap.Count > 0 ? gap : new() { start };
    }

    /// <summary>Ladders where the wall stands three or more high, on our side, two places apart from the breach.</summary>
    private List<Placement> LadderSpots(SiegeState siege, EnemyIntel? intel)
    {
        var list = new List<Placement>();
        if (intel == null || intel.StrongholdWallHeight < 3 || intel.StrongholdWalls.Count == 0) return list;
        V3 from = siege.Camp?.Center ?? siege.Target;
        var bases = intel.StrongholdWalls.GroupBy(w => (w.X, w.Z)).Select(g => g.OrderBy(w => w.Y).First())
            .Where(w => !siege.Breach.Any(b => Math.Abs(b.X - w.X) + Math.Abs(b.Z - w.Z) < 3))
            .OrderBy(w => w.Center.HorizontalDistanceTo(from)).Take(2);
        foreach (var w in bases)
        {
            V3 outward = (from - w.Center).HorizontalNormalized();
            int ox = Math.Abs(outward.X) > Math.Abs(outward.Z) ? Math.Sign(outward.X) : 0;
            int oz = ox == 0 ? Math.Sign(outward.Z) : 0;
            for (int h = 0; h < intel.StrongholdWallHeight; h++)
                list.Add(new Placement(new BlockPos3(w.X + ox, w.Y + h, w.Z + oz), Material.Ladder, 41));
        }
        return list;
    }
}

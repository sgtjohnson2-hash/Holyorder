using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HolyOrder.Core;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// Prospecting as a player does it with the prospecting pick (1.22.7 ItemProspectingPick). In density mode he strikes
/// three samples into the rock, each at least four blocks from the others (the game counts closer samples as less than
/// one), digging through the soil to the rock where he must. The reading is the game's own for that spot (the ore maps
/// of the region). Where the world sets a node search radius (propickNodeSearchRadius, 6 in "survive and build"), he
/// searches round the last sample for ore blocks as node mode does. Struck rock is broken without drops, as the pick
/// breaks it. Finds go on the Order's map at the depth they lie, and the spot is marked as read.
/// </summary>
public partial class EntityBehaviorKnightBrain
{
    private readonly List<BlockPos> propickSamples = new();
    private int propickStep;
    private BlockPos propickRock;
    private float propickTimer;

    private static readonly MethodInfo GenProbeResults = typeof(ItemProspectingPick).GetMethod("GenProbeResults", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    /// <summary>Order kind of an ore type (the "type" variant of ore blocks and the ore map codes).</summary>
    public static string OreKindOf(string type) => type switch
    {
        "nativecopper" or "malachite" => "copper",
        "cassiterite" => "tin",
        "limonite" or "magnetite" or "hematite" or "galena" or "sphalerite" or "bismuthinite" or "nativegold" or "nativesilver"
            or "chromite" or "ilmenite" or "pentlandite" or "rhodochrosite" or "wolframite" or "uranium" => "ore",
        _ => null
    };

    private void Prospect(float dt)
    {
        var world = entity.World; var ba = world.BlockAccessor;
        string pick = Order.ResourceKind ?? "game:prospectingpick-*";
        if (Order.Target is not V3 t) { Fail("nowhere to prospect"); return; }
        switch (phase)
        {
            case 0:
                if (Items.Find(Pack, pick) == null)
                {
                    if (ChestInv == null) { Fail("no prospecting pick"); return; }
                    AtChest(() =>
                    {
                        foreach (var st in Items.Take(Items.Slots(ChestInv), pick, 1)) GiveOrDrop(st);
                        if (Items.Find(Pack, pick) == null) Fail("no prospecting pick");
                        else phase = 1;
                    });
                    return;
                }
                phase = 1;
                return;
            case 1:
                // Three sample columns, 5 apart (5, 5 and 7 blocks: each pair counts in full).
                propickSamples.Clear();
                int x = (int)Math.Floor(t.X), z = (int)Math.Floor(t.Z);
                foreach (var (dx, dz) in new[] { (0, 0), (5, 0), (0, 5) }) propickSamples.Add(new BlockPos(x + dx, 0, z + dz));
                propickStep = 0; propickRock = null;
                phase = 2;
                return;
            case 2:
            {
                if (propickStep >= propickSamples.Count) { phase = 4; return; }
                var col = propickSamples[propickStep];
                var stand = new V3(col.X + 0.5, ba.GetTerrainMapheightAt(col) + 1, col.Z + 0.5);
                if (!Reached(stand, 2.5)) { MoveTo(stand, Cfg.WalkSpeed, 1.5f); return; }
                StopMoving();
                if (propickRock == null)
                {
                    // The first rock under the column (or beside it), the shallowest within six below the surface (no deeper: a narrow shaft is a fall for the next man): a player digs
                    // down through the soil to strike rock (testkit08180: 28 spots marked read, not one reading; four was too
                    // shallow where the soil lies deep).
                    int bestDepth = int.MaxValue;
                    foreach (var (dx, dz) in new[] { (0, 0), (1, 0), (0, 1), (-1, 0), (0, -1), (2, 0), (0, 2), (-2, 0), (0, -2) })
                    {
                        var c = new BlockPos(col.X + dx, 0, col.Z + dz);
                        int top = ba.GetTerrainMapheightAt(c);
                        for (int y = top; y >= top - 6 && top - y < bestDepth; y--)
                        {
                            var b = ba.GetBlock(new BlockPos(c.X, y, c.Z));
                            if (b.Attributes?["propickable"].AsBool(false) == true) { propickRock = new BlockPos(c.X, y, c.Z); bestDepth = top - y; break; }
                        }
                        if (bestDepth <= 1) break;
                    }
                    if (propickRock == null)
                    {
                        var top0 = ba.GetBlock(new BlockPos(col.X, ba.GetTerrainMapheightAt(col), col.Z)).Code?.Path ?? "?";
                        world.Logger.Notification("[HolyOrder] {0} ({1}): no rock within 6 to prospect at {2},{3} (top {4})", K.GetName(), K.EntityId, col.X, col.Z, top0);
                        MarkProspected(t, "no rock near the surface"); Fail("no rock near the surface here"); return;
                    }
                    propickTimer = 1.5f;
                }
                // Soil over the rock comes off first (kept, as any digging).
                for (int y = ba.GetTerrainMapheightAt(propickRock); y > propickRock.Y; y--)
                {
                    var above = new BlockPos(propickRock.X, y, propickRock.Z);
                    var ab = ba.GetBlock(above);
                    if (ab.Id == 0 || ab.Replaceable >= 6000) continue;
                    var dug = BreakAt(above, dt);
                    if (dug == null) return;
                    if (dug == false) { MarkProspected(t, "couldn't dig to the rock"); Fail("couldn't dig to the rock"); return; }
                    return;
                }
                // The strike: the pick breaks the rock it samples (no drops from stone, as the game does it).
                if (!SwapIntoHand(st => Items.Matches(st, pick))) { Fail("no prospecting pick"); return; }
                Face(propickRock.ToVec3d().Add(0.5, 0.5, 0.5));
                K.AnimManager.StartAnimation("hit");
                propickTimer -= dt;
                if (propickTimer > 0) return;
                var rock = ba.GetBlock(propickRock);
                float drops = rock.BlockMaterial is EnumBlockMaterial.Stone or EnumBlockMaterial.Ore ? 0 : 1;
                rock.OnBlockBroken(world, propickRock, null, drops);
                var hand = K.RightHandItemSlot;
                if (hand?.Itemstack != null) { hand.Itemstack.Collectible.DamageItem(world, K, hand, 1); hand.MarkDirty(); }
                propickSamples[propickStep] = propickRock.Copy();
                propickRock = null;
                propickStep++;
                return;
            }
            case 4:
            {
                var finds = new List<ResourceSighting>();
                double now = world.Calendar.TotalDays;
                var first = propickSamples[0];
                string readout = "";
                var pickItem = Items.Find(Pack, pick)?.Itemstack?.Collectible as ItemProspectingPick;
                // Density: the game's reading for the first sample's column.
                if (pickItem != null && GenProbeResults != null)
                {
                    try
                    {
                        if (GenProbeResults.Invoke(pickItem, new object[] { world, first }) is PropickReading reading)
                            foreach (var (code, r) in reading.OreReadings.OrderByDescending(kv => kv.Value.TotalFactor))
                            {
                                if (r.TotalFactor <= 0.025) continue;
                                readout += $" {code} {r.TotalFactor:0.00} ({r.PartsPerThousand:0.#}‰)";
                                // A decent reading (0.15+, "poor" and up) of a metal ore: worth a stair here even without a node.
                                if (r.TotalFactor >= 0.15 && OreKindOf(code) is string kind)
                                    finds.Add(new ResourceSighting(kind, new BlockPos3(first.X, ba.GetTerrainMapheightAt(first), first.Z), now, entity.EntityId));
                            }
                    }
                    catch (Exception e) { Sys.Debug(K, "propick reading failed: " + e.Message); }
                }
                // Node search round the last sample, where the world allows it.
                int.TryParse(world.Config.GetString("propickNodeSearchRadius", null), out int radius);
                if (radius > 0)
                {
                    var last = propickSamples[^1];
                    var nearest = new Dictionary<string, (BlockPos Pos, double D, int N)>();
                    var p = new BlockPos(0, 0, 0);
                    for (int dx = -radius; dx <= radius; dx++)
                        for (int dy = -radius; dy <= radius; dy++)
                            for (int dz = -radius; dz <= radius; dz++)
                            {
                                p.Set(last.X + dx, last.Y + dy, last.Z + dz);
                                var b = ba.GetBlock(p);
                                if (b.BlockMaterial != EnumBlockMaterial.Ore || b.Variant == null || !b.Variant.TryGetValue("type", out var type)) continue;
                                if (OreKindOf(type) is not string kind) continue;
                                double d = dx * dx + dy * dy + dz * dz;
                                nearest.TryGetValue(type, out var had);
                                nearest[type] = had.Pos == null || d < had.D ? (p.Copy(), d, had.N + 1) : (had.Pos, had.D, had.N + 1);
                            }
                    foreach (var (type, n) in nearest)
                    {
                        readout += $" node {type} x{n.N}";
                        finds.Add(new ResourceSighting(OreKindOf(type), WorldSense.B3(n.Pos), now, entity.EntityId));
                    }
                }
                MarkProspected(t, readout.Length > 0 ? readout.Trim() : "nothing");
                if (finds.Count > 0) Sys.NoteResources(finds);
                // Always logged (rare: one line per reading). Was Sys.Debug, so with DebugChat off no reading ever showed.
                world.Logger.Notification("[HolyOrder] {0} ({1}): Prospected at {2},{3}:{4}", K.GetName(), K.EntityId, first.X, first.Z, readout.Length > 0 ? readout : " nothing worth digging");
                Done();
                return;
            }
        }
    }

    private void MarkProspected(V3 at, string note) =>
        Sys.NoteResources(new List<ResourceSighting> { new(GrandMaster.ProspectedKind, new BlockPos3((int)Math.Floor(at.X), (int)Math.Floor(at.Y), (int)Math.Floor(at.Z)), entity.World.Calendar.TotalDays, entity.EntityId) });
}

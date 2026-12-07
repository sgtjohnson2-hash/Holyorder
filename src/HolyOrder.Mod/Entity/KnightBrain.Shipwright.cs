using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// Shipbuilding the game's way: five rollers laid on a slipway by the water (the game's own site test), then each
/// construction stage's planks, logs, cloth and rope added to the hull in turn, then the launch, where the game rolls
/// the hull into the water and makes the boat. The game's stage handler reads a player's hotbar, so the knight's
/// pack is used instead, with the same ingredient matching and the same stage bookkeeping.
/// A half-built hull stays on its rollers; whoever comes next carries on from that stage.
/// </summary>
public partial class EntityBehaviorKnightBrain
{
    private long hullId;
    private float shipWait;
    private bool shipLaunched;
    private static readonly FieldInfo HullRcc = typeof(EntityBoatConstruction).GetField("rcc", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo HullLauncher = typeof(EntityBoatConstruction).GetField("launchingEntity", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo HullLaunchPos = typeof(EntityBoatConstruction).GetField("launchStartPos", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo HullCenter = typeof(EntityBoatConstruction).GetMethod("getCenterPos", BindingFlags.Instance | BindingFlags.NonPublic);

    private void StartShip() { hullId = 0; shipWait = 0; shipLaunched = false; }

    /// <summary>The game's slipway test (ItemRoller.suitableLocation) for a ground block and a facing.</summary>
    private bool Slipway(BlockPos cpos, int orient)
    {
        if (ItemRoller.siteListByFacing.Count < 4) return false;
        var ba = entity.World.BlockAccessor;
        var site = ItemRoller.siteListByFacing[orient];
        var edge = ItemRoller.waterEdgeByFacing[orient];
        bool ok = true;
        var minG = site[0].AddCopy(0, 1, 0).Add(cpos); var maxG = site[1].AddCopy(-1, 0, -1).Add(cpos); maxG.Y = minG.Y;
        ba.WalkBlocks(minG, maxG, (b, x, y, z) => { if (!b.SideIsSolid(new BlockPos(x, y, z), BlockFacing.UP.Index)) ok = false; });
        if (!ok) return false;
        var minA = site[0].AddCopy(0, 2, 0).Add(cpos); var maxA = site[1].AddCopy(-1, 1, -1).Add(cpos);
        ba.WalkBlocks(minA, maxA, (b, x, y, z) => { var c = b.GetCollisionBoxes(ba, new BlockPos(x, y, z)); if (c != null && c.Length > 0) ok = false; });
        if (!ok) return false;
        var minW = edge[0].AddCopy(0, 1, 0).Add(cpos); var maxW = edge[1].AddCopy(-1, 0, -1).Add(cpos);
        for (int x = Math.Min(minW.X, maxW.X); x <= Math.Max(minW.X, maxW.X); x++)
            for (int y = Math.Min(minW.Y, maxW.Y); y <= Math.Max(minW.Y, maxW.Y); y++)
                for (int z = Math.Min(minW.Z, maxW.Z); z <= Math.Max(minW.Z, maxW.Z); z++)
                    if (!ba.GetBlock(new BlockPos(x, y, z, cpos.dimension), BlockLayersAccess.Fluid).IsLiquid()) return false;
        return true;
    }

    private bool Shipwright(WorkRecipe w, float dt)
    {
        var world = entity.World;
        var hull = hullId != 0 ? world.GetEntityById(hullId) as EntityBoatConstruction : null;
        if (hull == null)
        {
            // Carry on with a hull already on the slipway, else lay rollers for a new one.
            hull = world.GetEntitiesAround(K.Pos.XYZ, 16, 6, e => e is EntityBoatConstruction).OfType<EntityBoatConstruction>()
                .OrderBy(e => e.Pos.SquareDistanceTo(K.Pos.XYZ)).FirstOrDefault();
            if (hull == null)
            {
                var rollers = Items.Find(Pack, "game:roller");
                if (rollers == null || Items.Count(Pack, "game:roller") < 5) { Fail("needs five rollers"); return true; }
                var here = K.Pos.AsBlockPos;
                BlockPos site = null; int orient = 0;
                for (int r = 0; r <= 8 && site == null; r++)
                    for (int dx = -r; dx <= r && site == null; dx++)
                        for (int dz = -r; dz <= r && site == null; dz++)
                        {
                            if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != r) continue;
                            for (int dy = -2; dy <= 1 && site == null; dy++)
                                for (int o = 0; o < 4; o++)
                                {
                                    var c = here.AddCopy(dx, dy, dz);
                                    if (Slipway(c, o)) { site = c; orient = o; break; }
                                }
                        }
                if (site == null) { Fail("no slipway by the water here"); return true; }
                Items.Take(Pack, "game:roller", 5);
                var type = world.GetEntityType(new AssetLocation("boatconstruction-sailed-oak"));
                if (type == null) { Fail("no boat construction"); return true; }
                var e = world.ClassRegistry.CreateEntity(type);
                e.Pos.SetPos(site.ToVec3d().AddCopy(0.5, 1, 0.5));
                e.Pos.Yaw = -GameMath.PIHALF + orient * GameMath.PIHALF;
                world.SpawnEntity(e);
                world.PlaySoundAt(new AssetLocation("sounds/block/planks"), K, null, true, 16);
                hullId = e.EntityId;
                return false;
            }
            hullId = hull.EntityId;
        }
        var rcc = HullRcc?.GetValue(hull) as RightClickConstruction;
        if (rcc == null) { Fail("hull"); return true; }
        if (!Reached(WorldSense.V(hull.Pos.XYZ), 4)) { MoveTo(WorldSense.V(hull.Pos.XYZ), Cfg.WalkSpeed, 3); return false; }
        StopMoving();
        Face(hull.Pos.XYZ);
        shipWait -= dt;
        if (shipWait > 0) return false;
        shipWait = Cfg.PlaceSeconds * 4;

        if (hull.AnimManager.IsAnimationActive("launch")) return false; // rolling down into the water
        int stage = rcc.CurrentCompletedStage;
        if (shipLaunched) return stage == 0; // the game rolled it in, made the boat and reset the slipway
        if (stage >= rcc.Stages.Length - 2)
        {
            HullLauncher?.SetValue(hull, K);
            if (HullCenter?.Invoke(hull, null) is Vec3f c) HullLaunchPos?.SetValue(hull, c);
            hull.StartAnimation("launch");
            shipLaunched = true;
            if (Cfg.DebugChat) Sys.Say(K, "Launching the ship.");
            return false;
        }

        // The next stage's ingredients, matched the way the game matches them.
        var next = rcc.Stages[stage + 1];
        var take = new List<(ItemSlot, int)>();
        var store = new Dictionary<string, string>();
        foreach (var req0 in next.RequireStacks ?? Array.Empty<ConstructionIngredient>())
        {
            var req = req0.Clone();
            foreach (var kv in rcc.StoredWildCards) req.FillPlaceHolder(kv.Key, kv.Value);
            if (!req.Resolve(world, "holyorder ship stage") && req.MatchingType == EnumRecipeMatchType.Exact) { Fail("unknown ship part"); return true; }
            int need = req.Quantity;
            foreach (var slot in Pack.Where(s => !s.Empty && req.SatisfiesAsIngredient(s.Itemstack, false)))
            {
                int n = Math.Min(need, slot.StackSize - take.Where(t => t.Item1 == slot).Sum(t => t.Item2));
                if (n <= 0) continue;
                take.Add((slot, n));
                need -= n;
                if (req.StoreWildCard != null) store[req.StoreWildCard] = slot.Itemstack.Collectible.Variant[req.StoreWildCard];
                if (need <= 0) break;
            }
            if (need > 0) { Fail("missing " + (req.Code?.ToString() ?? "ship timber")); return true; }
        }
        foreach (var kv in store) rcc.StoredWildCards[kv.Key] = kv.Value;
        foreach (var (slot, n) in take) { slot.TakeOut(n); slot.MarkDirty(); }
        rcc.CurrentCompletedStage++;
        hull.WatchedAttributes.SetInt("currentStage", rcc.CurrentCompletedStage);
        rcc.ToTreeAttributes(hull.WatchedAttributes);
        hull.WatchedAttributes.MarkPathDirty("wildcards");
        hull.WatchedAttributes.MarkPathDirty("currentStage");
        K.AnimManager.StartAnimation("hit");
        world.PlaySoundAt(new AssetLocation("sounds/block/planks"), K, null, true, 16);
        return false;
    }
}

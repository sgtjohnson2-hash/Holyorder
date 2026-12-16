using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// Barrel work as a player does it: water fetched in a bucket from real water and poured in, other liquids carried
/// over in the bucket from the barrel that holds them, the solids put in, the barrel sealed. The game's barrel decides
/// when the recipe is done. Liquids stay in the barrel they were made in: the barrels are the cellar.
/// </summary>
public partial class EntityBehaviorKnightBrain
{
    private int barrelStep;
    private BlockPos fetchPos;
    private static readonly MethodInfo BarrelFind = typeof(BlockEntityBarrel).GetMethod("FindMatchingRecipe", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null);

    private void StartBarrel() { barrelStep = 0; fetchPos = null; }

    private ItemSlot Bucket() => Pack.FirstOrDefault(s => !s.Empty && s.Itemstack.Collectible is BlockLiquidContainerBase lc && lc.CapacityLitres >= 1 && Items.Matches(s.Itemstack, "game:woodbucket*"))
        ?? Pack.FirstOrDefault(s => !s.Empty && s.Itemstack.Collectible is BlockLiquidContainerBase lc && lc.CapacityLitres >= 1 && !(lc is BlockBarrel));

    /// <summary>
    /// A grid recipe that wants water in its container (dough): a bucket in his pack (from the chest if need be) holding
    /// the litres, filled at the nearest water within 32. True when it holds enough; false while he fetches (or failed).
    /// </summary>
    private bool FillForGrid(float litres)
    {
        var bucket = Bucket();
        if (bucket == null && ChestInv is IInventory chest)
        {
            var inChest = Items.Slots(chest).FirstOrDefault(s => !s.Empty && s.Itemstack.Collectible is BlockLiquidContainerBase lc0 && !(lc0 is BlockBarrel) && lc0.CapacityLitres >= litres);
            if (inChest != null) { var st = inChest.TakeOut(1); inChest.MarkDirty(); var left = Items.Give(Pack, st, entity.World); if (left != null) { inChest.Itemstack = left; inChest.MarkDirty(); } }
            bucket = Bucket();
        }
        if (bucket == null) return true; // a bowl of water, or nothing: CraftGrid says what is missing
        var lc = (BlockLiquidContainerBase)bucket.Itemstack.Collectible;
        if (lc.GetCurrentLitres(bucket.Itemstack) + 0.01 >= litres && Items.Matches(lc.GetContent(bucket.Itemstack), "game:waterportion*")) return true;
        if (lc.GetCurrentLitres(bucket.Itemstack) > 0 && !Items.Matches(lc.GetContent(bucket.Itemstack), "game:waterportion*")) return true; // holds something else
        fetchPos ??= FindBlockNear(K.Pos.AsBlockPos, 32, b => b.IsLiquid() && b.LiquidCode == "water");
        if (fetchPos == null) { Fail("no water for the dough"); return false; }
        var at = WorldSense.V(fetchPos.ToVec3d().Add(0.5, 0.5, 0.5));
        if (!Reached(at, 2.5)) { MoveTo(at, Cfg.WalkSpeed, 2); return false; }
        StopMoving();
        Face(fetchPos.ToVec3d().Add(0.5, 0.5, 0.5));
        if (!lc.TryFillFromBlock(bucket, K, fetchPos)) { Fail("can't fill the bucket"); return false; }
        bucket.MarkDirty();
        fetchPos = null;
        // Back to the chest (or camp) to craft: start the craft over from the walk there.
        phase = 0;
        return false;
    }

    private bool Barrel(WorkRecipe w, float dt)
    {
        var world = entity.World; var ba = world.BlockAccessor;
        if (stationPos == null || ba.GetBlockEntity(stationPos) is not BlockEntityBarrel be || ba.GetBlock(stationPos) is not BlockLiquidContainerBase barrelBlock)
        { Fail("no barrel"); return true; }
        if (be.Sealed) { Fail("the barrel is sealed"); return true; }
        var o = w.Option;
        var liquidIns = o.Inputs.Where(i => !i.IsTool && IsLiquid(i.MatchKey)).ToList();
        var solidIns = o.Inputs.Where(i => !i.IsTool && !IsLiquid(i.MatchKey)).ToList();
        switch (barrelStep)
        {
            case 0:
            {
                // Water first, a bucket at a time, from the nearest water he can reach.
                float haveL = be.Inventory[1].Empty || !Items.Matches(be.Inventory[1].Itemstack, "game:waterportion*") ? 0
                    : barrelBlock.GetCurrentLitres(stationPos);
                if (!be.Inventory[1].Empty && !Items.Matches(be.Inventory[1].Itemstack, "game:waterportion*") && w.WaterLitres > 0) { Fail("the barrel holds something else"); return true; }
                if (haveL + 0.01 >= w.WaterLitres) { barrelStep = 1; return false; }
                var bucket = Bucket();
                if (bucket == null) { Fail("no bucket"); return true; }
                var lc = (BlockLiquidContainerBase)bucket.Itemstack.Collectible;
                if (lc.GetCurrentLitres(bucket.Itemstack) <= 0)
                {
                    fetchPos ??= FindBlockNear(stationPos, 16, b => b.IsLiquid() && b.LiquidCode == "water");
                    if (fetchPos == null) { Fail("no water near the barrel"); return true; }
                    if (!Reached(WorldSense.V(fetchPos.ToVec3d().Add(0.5, 0.5, 0.5)), 2.5)) { MoveTo(WorldSense.V(fetchPos.ToVec3d().Add(0.5, 0.5, 0.5)), Cfg.WalkSpeed, 2); return false; }
                    StopMoving();
                    Face(fetchPos.ToVec3d().Add(0.5, 0.5, 0.5));
                    if (!lc.TryFillFromBlock(bucket, K, fetchPos)) { Fail("can't fill the bucket"); return true; }
                    bucket.MarkDirty();
                    return false;
                }
                if (!Reached(WorldSense.V(stationPos.ToVec3d().Add(0.5, 0.5, 0.5)), 2.5)) { MoveTo(WorldSense.V(stationPos.ToVec3d().Add(0.5, 0.5, 0.5)), Cfg.WalkSpeed, 2); return false; }
                StopMoving();
                Pour(bucket, lc, barrelBlock, w.WaterLitres - haveL);
                return false;
            }
            case 1:
            {
                // Other liquids: carried over in the bucket from whichever barrel of ours holds them.
                foreach (var li in liquidIns)
                {
                    int needItems = li.Quantity * workTimes;
                    int inBarrel = !be.Inventory[1].Empty && Items.Matches(be.Inventory[1].Itemstack, li.MatchKey) ? be.Inventory[1].StackSize : 0;
                    if (inBarrel >= needItems) continue;
                    var bucket = Bucket();
                    if (bucket == null) { Fail("no bucket"); return true; }
                    var lc = (BlockLiquidContainerBase)bucket.Itemstack.Collectible;
                    var carried = lc.GetContent(bucket.Itemstack);
                    if (carried == null || !Items.Matches(carried, li.MatchKey))
                    {
                        if (carried != null) { Fail("the bucket is full of something else"); return true; }
                        var src = SourceBarrel(li.MatchKey, stationPos);
                        if (src == null) { Fail("no barrel holds " + li.MatchKey); return true; }
                        if (!Reached(WorldSense.V(src.ToVec3d().Add(0.5, 0.5, 0.5)), 2.5)) { MoveTo(WorldSense.V(src.ToVec3d().Add(0.5, 0.5, 0.5)), Cfg.WalkSpeed, 2); return false; }
                        StopMoving();
                        var srcBlock = (BlockLiquidContainerBase)ba.GetBlock(src);
                        var taken = srcBlock.TryTakeContent(src, Math.Min(needItems - inBarrel, (int)(lc.CapacityLitres * PerLitre(srcBlock.GetContent(src)))));
                        if (taken == null) { Fail("couldn't draw it"); return true; }
                        int put = lc.TryPutLiquid(bucket.Itemstack, taken, lc.CapacityLitres);
                        bucket.MarkDirty();
                        if (put < taken.StackSize) { taken.StackSize -= put; srcBlock.TryPutLiquid(src, taken, 999); }
                        return false;
                    }
                    if (!Reached(WorldSense.V(stationPos.ToVec3d().Add(0.5, 0.5, 0.5)), 2.5)) { MoveTo(WorldSense.V(stationPos.ToVec3d().Add(0.5, 0.5, 0.5)), Cfg.WalkSpeed, 2); return false; }
                    StopMoving();
                    Pour(bucket, lc, barrelBlock, 999);
                    return false;
                }
                barrelStep = 2;
                return false;
            }
            case 2:
            {
                // The solids, then seal it.
                if (!Reached(WorldSense.V(stationPos.ToVec3d().Add(0.5, 0.5, 0.5)), 2.5)) { MoveTo(WorldSense.V(stationPos.ToVec3d().Add(0.5, 0.5, 0.5)), Cfg.WalkSpeed, 2); return false; }
                StopMoving();
                if (!be.Inventory[0].Empty && !solidIns.Any(si => Items.Matches(be.Inventory[0].Itemstack, si.MatchKey))) { Fail("the barrel has something in it"); return true; }
                // Salt and the like (barrelMoveToLiquidSlot) go in first: the barrel moves them to its second slot, then the
                // meat takes the first. The other way round the salt can't join the meat's slot and nothing matches.
                foreach (var si in solidIns.OrderBy(si => Items.Find(Pack, si.MatchKey)?.Itemstack?.Collectible?.Attributes?.IsTrue("barrelMoveToLiquidSlot") == true ? 0 : 1))
                {
                    var src = Items.Find(Pack, si.MatchKey);
                    if (src == null) { Fail("missing " + si.MatchKey); return true; }
                    Move(src, be.Inventory[0], si.Quantity * workTimes, world);
                }
                BarrelFind?.Invoke(be, null);
                if (be.CurrentRecipe == null) { Fail("that makes nothing in a barrel"); return true; }
                be.SealBarrel();
                Face(stationPos.ToVec3d().Add(0.5, 0.8, 0.5));
                K.AnimManager.StartAnimation("hit");
                LeaveBurning(w, stationPos, Math.Max(0.1, be.CurrentRecipe.SealHours) + 0.1);
                return true;
            }
        }
        return true;
    }

    private static float PerLitre(ItemStack liquid) =>
        liquid?.Collectible.Attributes?["waterTightContainerProps"]["itemsPerLitre"].AsFloat(100) ?? 100;

    private void Pour(ItemSlot bucket, BlockLiquidContainerBase lc, BlockLiquidContainerBase barrel, float litres)
    {
        var content = lc.GetContent(bucket.Itemstack);
        if (content == null) return;
        int moved = barrel.TryPutLiquid(stationPos, content, Math.Max(0.1f, litres));
        if (moved > 0) lc.TryTakeContent(bucket.Itemstack, moved);
        bucket.MarkDirty();
        Face(stationPos.ToVec3d().Add(0.5, 0.8, 0.5));
        K.AnimManager.StartAnimation("hit");
    }

    /// <summary>One of our barrels (not the one being filled) holding this liquid, nearest first.</summary>
    private BlockPos SourceBarrel(string key, BlockPos notThis)
    {
        var ba = entity.World.BlockAccessor;
        foreach (var spot in Master.State.StationSpots.Where(kv => StationKind.Family(kv.Key) == StationKind.Barrel).Select(kv => WorldSense.B(kv.Value)))
        {
            var p = FindBlockNear(spot, 1, b => b is BlockBarrel);
            if (p == null || p.Equals(notThis)) continue;
            if (ba.GetBlockEntity(p) is BlockEntityBarrel be && !be.Sealed && !be.Inventory[1].Empty && Items.Matches(be.Inventory[1].Itemstack, key)) return p;
        }
        return null;
    }

    /// <summary>Open a barrel whose time is up and take the solid result; liquid results stay in the barrel.</summary>
    private bool? CollectFromBarrel(TimedProcess proc)
    {
        var ba = entity.World.BlockAccessor;
        var pos = WorldSense.B(proc.Pos);
        if (ba.GetBlockEntity(pos) is not BlockEntityBarrel be) return true;
        if (be.Sealed) return false;
        if (!be.Inventory[0].Empty) { GiveOrDrop(be.Inventory[0].TakeOutWhole()); be.Inventory[0].MarkDirty(); be.MarkDirty(true); }
        return true;
    }
}

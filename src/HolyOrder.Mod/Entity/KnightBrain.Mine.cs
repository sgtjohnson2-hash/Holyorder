using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Strategy;
using HolyOrder.Core;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace HolyOrder.Mod;

/// <summary>
/// Mining as a careful player does it (Bill: "serfs should know how to mine, dig shafts"): never straight down, never
/// the block underfoot. A one-wide stairway, one block forward and one down per step, three blocks of headroom cleared
/// before he steps, so he walks down and back up and never falls. He stops where the floor ahead is hollow (a cave
/// below), where water or lava shows in the cut, or where the rock is too hard for his pick, and takes any ore that
/// shows in the walls of his stair (never below the floor). Everything he cuts is real drops in his pack. The same
/// spot gives the same stair, so the next man down walks the cut steps and carries on from the bottom.
/// </summary>
public partial class EntityBehaviorKnightBrain
{
    private BlockPos mineStep;
    private BlockFacing mineDir;
    private int mineDepth;
    private readonly List<BlockPos> mineQueue = new();
    private int mineNextPhase;
    private float mineStuck;

    private static readonly HashSet<string> OreKinds = new() { "ore", "copper", "tin" };

    private void Mine(float dt)
    {
        var ba = entity.World.BlockAccessor;
        int want = Math.Max(4, Order.Quantity);
        switch (phase)
        {
            case 0: // to the head of the stair
            {
                if (Order.Target is not V3 t) { Fail("no place to dig"); return; }
                if (!Reached(t, 1.6)) { MoveTo(t, Cfg.WalkSpeed, 1f); return; }
                StopMoving();
                mineStep = K.Pos.AsBlockPos.Copy();
                // The same spot always gives the same direction, so one stair is deepened, not a warren of holes.
                mineDir = BlockFacing.HORIZONTALS[(int)((uint)((int)Math.Floor(t.X) * 31 + (int)Math.Floor(t.Z)) % 4)];
                mineDepth = 0; mineQueue.Clear();
                phase = 1;
                return;
            }
            case 1: // plan the next step
            {
                if (mineDepth >= want || K.KnightInv.FreeCarrySlots() == 0) { phase = 5; return; }
                var next = mineStep.AddCopy(mineDir).Down();
                var floor = next.DownCopy();
                var fb = ba.GetBlock(floor);
                if (fb.Id == 0 || fb.IsLiquid() || !fb.SideSolid[BlockFacing.UP.Index]) { Sys?.NoteFail("Mine: hollow ground ahead, the stair stops"); phase = 5; return; }
                var cut = new[] { next.UpCopy(2), next.UpCopy(1), next };
                if (cut.Any(p => WetNear(p))) { Sys?.NoteFail("Mine: water in the cut, the stair stops"); phase = 5; return; }
                mineQueue.Clear();
                mineQueue.AddRange(cut.Where(p => ba.GetBlock(p).Id != 0 && ba.GetBlock(p).Replaceable < 6000));
                mineNextPhase = 4;
                workPos = next;
                phase = mineQueue.Count > 0 ? 2 : 4;
                mineStuck = 0;
                return;
            }
            case 2: // set to the next block of the cut
            {
                if (mineQueue.Count == 0) { phase = mineNextPhase; return; }
                var p = mineQueue[0];
                var b = ba.GetBlock(p);
                if (b.Id == 0) { mineQueue.RemoveAt(0); return; }
                ToolUpFor(b, p);
                timer = BreakSeconds(p);
                if (timer < 0)
                {
                    // Too hard for what he holds: the stair ends here (or never starts).
                    if (mineDepth == 0 && mineNextPhase == 4) { Fail("the rock is too hard for his pick"); return; }
                    mineQueue.Clear(); phase = mineNextPhase == 4 ? 5 : 1; return;
                }
                Face(p.ToVec3d().Add(0.5, 0.5, 0.5));
                phase = 3;
                return;
            }
            case 3: // cut it
            {
                var p = mineQueue[0];
                var b = ba.GetBlock(p);
                K.AnimManager.StartAnimation("hit");
                timer -= dt;
                if (timer > 0) return;
                if (b.Id != 0) gathered += Harvest(p, b);
                mineQueue.RemoveAt(0);
                PickUpNearby(3);
                phase = 2;
                return;
            }
            case 4: // step down onto the cut step
            {
                var c = workPos.ToVec3d().Add(0.5, 0, 0.5);
                mineStuck += dt;
                if (K.Pos.XYZ.HorizontalSquareDistanceTo(c.X, c.Z) < 0.5 * 0.5 && Math.Abs(K.Pos.Y - workPos.Y) < 0.6)
                {
                    StopMoving();
                    mineStep = workPos.Copy();
                    mineDepth++;
                    // Ore in the walls of the stair, at the step or above it: never below the floor he stands on.
                    mineQueue.Clear();
                    foreach (var off in BlockFacing.HORIZONTALS)
                        for (int dy = 0; dy <= 1; dy++)
                        {
                            var w = mineStep.AddCopy(off).Up(dy);
                            if (OreKinds.Contains(Sys.Sense.KindOf(ba.GetBlock(w)) ?? "") && !WetNear(w)) mineQueue.Add(w);
                        }
                    mineNextPhase = 1;
                    phase = mineQueue.Count > 0 ? 2 : 1;
                    return;
                }
                if (mineStuck > 8) { Sys?.NoteFail("Mine: could not step down"); phase = 5; return; }
                StepTo(c, Cfg.WalkSpeed * 0.6f, 0.2f);
                return;
            }
            case 5: // back up the stair
            {
                if (Order.Target is V3 top && !Reached(top, 2.5)) { MoveTo(top, Cfg.WalkSpeed, 1.5f); if (Failure != null) { Failure = null; Done(); } return; }
                Done();
                return;
            }
        }
    }

    /// <summary>Water or lava in or beside a block: cutting it would let it in.</summary>
    private bool WetNear(BlockPos p)
    {
        var ba = entity.World.BlockAccessor;
        if (ba.GetBlock(p, BlockLayersAccess.Fluid)?.IsLiquid() == true) return true;
        foreach (var f in BlockFacing.ALLFACES)
            if (ba.GetBlock(p.AddCopy(f), BlockLayersAccess.Fluid)?.IsLiquid() == true) return true;
        return false;
    }
}

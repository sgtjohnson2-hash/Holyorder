using System;
using System.Linq;
using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// Knapping and clay forming done the way a player does them, on the game's own work blocks: a stone laid on the
/// ground and struck into a knapping surface, a lump of clay pressed into a clay form, then the work shaped one voxel
/// per stroke until it matches the recipe. The game's player-only click handlers are replaced by the same voxel edits
/// they make (read from the game's source); the strokes take time; material is the real stone and clay from his pack.
/// </summary>
public partial class EntityBehaviorKnightBrain
{
    private BlockPos handworkPos;
    private float strokeTimer;
    private static readonly FieldInfo KnapRecipeField = typeof(BlockEntityKnappingSurface).GetField("selectedRecipeId", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo ClaySelect = typeof(BlockEntityClayForm).GetMethod("setSelectedRecipe", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    /// <summary>An open spot beside him on solid ground, for a work block.</summary>
    private BlockPos WorkSpotBeside()
    {
        var ba = entity.World.BlockAccessor;
        var here = K.Pos.AsBlockPos;
        foreach (var f in BlockFacing.HORIZONTALS)
        {
            var p = here.AddCopy(f);
            if (ba.GetBlock(p).Replaceable < 6000 || ba.GetBlock(p).IsLiquid()) continue;
            var below = ba.GetBlock(p.DownCopy());
            if (below.SideSolid[BlockFacing.UP.Index]) return p;
        }
        return null;
    }

    /// <summary>Returns null while working, the finished stack when done, or fails the order.</summary>
    private bool Knap(KnappingRecipe r, float dt, out ItemStack made)
    {
        made = null;
        var world = entity.World; var ba = world.BlockAccessor;
        if (handworkPos == null)
        {
            // Two stones of the kind: one laid down and knapped away, one in the hand to strike with.
            var stones = Pack.Where(s => !s.Empty && r.Ingredient.SatisfiesAsIngredient(s.Itemstack, false)).ToList();
            // Flint goes down on any ground (ItemFlint); rock needs a second stone of the kind to knap on (ItemStone).
            bool flint = stones.Count > 0 && stones[0].Itemstack.Collectible is ItemFlint;
            if (stones.Sum(s => s.StackSize) < (flint ? 1 : 2)) { Fail(flint || stones.Count == 0 ? "no stone to knap" : "needs two stones to knap"); return false; }
            var spot = WorkSpotBeside();
            if (spot == null) { Fail("no room to knap"); return false; }
            var stone = stones[0].Itemstack.Collectible;
            var surface = world.GetBlock(new AssetLocation("knappingsurface"));
            if (surface == null) { Fail("no knapping surface block"); return false; }
            var laid = stones[0].TakeOut(1); stones[0].MarkDirty();
            ba.SetBlock(surface.BlockId, spot);
            if (ba.GetBlockEntity(spot) is not BlockEntityKnappingSurface be) { GiveOrDrop(laid); Fail("knapping surface"); return false; }
            be.BaseMaterial = laid; be.BaseMaterial.StackSize = 1;
            be.CreateInitialWorkItem();
            KnapRecipeField?.SetValue(be, r.RecipeId);
            be.MarkDirty(true);
            handworkPos = spot;
            strokeTimer = Cfg.VoxelStrokeSeconds;
            Face(spot.ToVec3d().Add(0.5, 0, 0.5));
            return false;
        }
        if (ba.GetBlockEntity(handworkPos) is not BlockEntityKnappingSurface ks) { handworkPos = null; Fail("the work was lost"); return false; }
        strokeTimer -= dt;
        if (strokeTimer > 0) return false;
        strokeTimer = Cfg.VoxelStrokeSeconds;
        K.AnimManager.StartAnimation("hit");
        // One flake off: the first voxel that isn't part of the tool.
        for (int x = 0; x < 16; x++)
            for (int z = 0; z < 16; z++)
                if (ks.Voxels[x, z] && !r.Voxels[x, 0, z])
                {
                    ks.Voxels[x, z] = false;
                    ks.MarkDirty(true);
                    world.PlaySoundAt(new AssetLocation("sounds/player/knap" + (world.Rand.Next(2) + 1)), K, null, true, 12);
                    return false;
                }
        // Shaped: the game drops the tool and the surface goes.
        made = r.Output.ResolvedItemStack.Clone();
        ba.SetBlock(0, handworkPos);
        handworkPos = null;
        return true;
    }

    /// <summary>Clay forming, layer by layer from the bottom: press clay where the recipe wants it, pinch it away where it doesn't.</summary>
    private bool ClayForm(ClayFormingRecipe r, float dt, out ItemStack made)
    {
        made = null;
        var world = entity.World; var ba = world.BlockAccessor;
        ItemSlot Clay() => Pack.FirstOrDefault(s => !s.Empty && r.Ingredient.SatisfiesAsIngredient(s.Itemstack, false));
        if (handworkPos == null)
        {
            var clay = Clay();
            if (clay == null) { Fail("no clay"); return false; }
            var spot = WorkSpotBeside();
            if (spot == null) { Fail("no room to work clay"); return false; }
            var form = world.GetBlock(new AssetLocation("clayform"));
            if (form == null) { Fail("no clay form block"); return false; }
            ba.SetBlock(form.BlockId, spot);
            if (ba.GetBlockEntity(spot) is not BlockEntityClayForm cf) { Fail("clay form"); return false; }
            cf.PutClay(clay);
            ClaySelect?.Invoke(cf, new object[] { r.RecipeId });
            cf.MarkDirty(true);
            handworkPos = spot;
            strokeTimer = Cfg.VoxelStrokeSeconds;
            Face(spot.ToVec3d().Add(0.5, 0, 0.5));
            return false;
        }
        if (ba.GetBlockEntity(handworkPos) is not BlockEntityClayForm f) { handworkPos = null; Fail("the work was lost"); return false; }
        strokeTimer -= dt;
        if (strokeTimer > 0) return false;
        strokeTimer = Cfg.VoxelStrokeSeconds;
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
                for (int z = 0; z < 16; z++)
                {
                    bool want = r.Voxels[x, y, z];
                    if (f.Voxels[x, y, z] == want) continue;
                    if (want && f.AvailableVoxels <= 0)
                    {
                        // Another lump of clay pressed on (25 voxels' worth), from his pack.
                        var more = Clay();
                        if (more == null) { Fail("ran out of clay"); return false; }
                        f.PutClay(more);
                    }
                    f.Voxels[x, y, z] = want;
                    f.AvailableVoxels += want ? -1 : 1;
                    f.MarkDirty(true);
                    K.AnimManager.StartAnimation("hit");
                    world.PlaySoundAt(new AssetLocation("sounds/player/clayform"), K, null, true, 8);
                    return false;
                }
        // Matches the recipe: the game turns the form into the piece.
        made = r.Output.ResolvedItemstack.Clone();
        ba.SetBlock(0, handworkPos);
        handworkPos = null;
        return true;
    }
}

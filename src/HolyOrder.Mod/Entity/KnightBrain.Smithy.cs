using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HolyOrder.Core.Strategy;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// Smithing at a real forge and anvil: charcoal in the forge, lit with a firestarter, the ingot (or the half-made
/// work item) heated in it until the game says it is workable, laid on the anvil, and hammered one voxel per stroke
/// while it stays hot. When it cools it goes back into the forge, voxels and all, as a player would ditch and reheat it.
/// More ingots are added when the piece needs more metal. Each stroke wears the hammer.
/// Simplification (said plainly): a stroke moves one surplus voxel straight to a missing place, or splits a surplus
/// one off. A player gets there by hits and upsets that push metal about; the metal used and the strokes counted
/// are the same order, but the knight does not reproduce the exact push physics.
/// Hot metal without tongs burns: he takes a little damage each time he handles it bare-handed.
/// </summary>
public partial class EntityBehaviorKnightBrain
{
    private int smithStep;
    private BlockPos forgePos;
    private float strokeWait;
    private ItemStack smithHeld;

    private static readonly FieldInfo AnvilWorkItem = typeof(BlockEntityAnvil).GetField("workItemStack", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo AnvilReturnStack = typeof(BlockEntityAnvil).GetField("returnOnCancelStack", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo AnvilRegen = typeof(BlockEntityAnvil).GetMethod("RegenMeshAndSelectionBoxes", BindingFlags.Instance | BindingFlags.NonPublic);

    private void StartSmithy() { smithStep = 0; forgePos = null; strokeWait = 0; smithHeld = null; igniteSeconds = 0; hearthWait = 0; }

    private void HandleHot(ItemStack st)
    {
        if (st == null || st.Collectible.GetTemperature(entity.World, st) < 100) return;
        if (Items.Find(Pack, "game:tongs*") != null) return;
        K.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Block, Type = EnumDamageType.Fire }, Cfg.HotMetalBurn);
    }

    private bool Smith(WorkRecipe w, float dt)
    {
        var world = entity.World; var ba = world.BlockAccessor;
        if (stationPos == null || ba.GetBlockEntity(stationPos) is not BlockEntityAnvil anvil) { Fail("no anvil"); return true; }
        forgePos ??= FindBlockNear(stationPos, 4, b => b is BlockForge);
        if (forgePos == null || ba.GetBlockEntity(forgePos) is not BlockEntityForge forge) { Fail("no forge"); return true; }
        if (!Sys.Recipes.SmithById.TryGetValue(w.Option.Id, out var recipe)) { Fail("unknown smithing recipe"); return true; }
        var metalIng = w.Option.Inputs.First(i => !i.IsTool && !i.MatchKey.Contains("charcoal"));

        // Keep the forge fed and burning.
        if (!forge.IsBurning)
        {
            if (forge.FuelSlot.StackSize < 2)
            {
                var coal = Items.Find(Pack, "game:charcoal") ?? Items.Find(Pack, "game:coke");
                if (coal != null) Move(coal, forge.FuelSlot, Math.Min(4, coal.StackSize), world);
                forge.MarkDirty(true);
            }
            if (forge.FuelLevel <= 0) { Fail("no charcoal for the forge"); return true; }
            var lit = HoldFirestarter(forgePos, dt);
            if (lit == null) return false;
            if (lit == false) { Fail("can't light the forge"); return true; }
            return false;
        }

        switch (smithStep)
        {
            case 0:
            {
                // Into the forge: the half-made piece if he is holding one, else a fresh ingot.
                if (!forge.WorkItemSlot.Empty) { Fail("the forge is in use"); return true; }
                var piece = smithHeld;
                if (piece == null)
                {
                    var src = Items.Find(Pack, metalIng.MatchKey);
                    if (src == null) { Fail("no metal to smith"); return true; }
                    piece = src.TakeOut(1); src.MarkDirty();
                }
                smithHeld = null;
                HandleHot(piece);
                forge.WorkItemSlot.Itemstack = piece;
                forge.WorkItemSlot.MarkDirty();
                forge.MarkDirty(true);
                hearthWait = 0;
                smithStep = 1;
                return false;
            }
            case 1:
            {
                // Wait for working heat (the game's own test for this metal).
                Face(forgePos.ToVec3d().Add(0.5, 0.5, 0.5));
                hearthWait += dt;
                var st = forge.WorkItemSlot.Itemstack;
                if (st == null) { Fail("the metal is gone from the forge"); return true; }
                var workable = st.Collectible.GetCollectibleInterface<IAnvilWorkable>();
                if (workable == null) { Fail("that can't be smithed"); return true; }
                if (!workable.CanWork(st)) { if (hearthWait > Cfg.HearthGiveUpSeconds) { Fail("the forge won't get it hot"); return true; } return false; }
                smithHeld = forge.WorkItemSlot.TakeOutWhole();
                forge.WorkItemSlot.MarkDirty(); forge.MarkDirty(true);
                HandleHot(smithHeld);
                smithStep = 2;
                return false;
            }
            case 2:
            {
                // Onto the anvil.
                var workable = smithHeld.Collectible.GetCollectibleInterface<IAnvilWorkable>();
                if (workable.GetRequiredAnvilTier(smithHeld) > anvil.OwnMetalTier) { GiveOrDrop(smithHeld); smithHeld = null; Fail("this anvil is too poor for that metal"); return true; }
                bool fresh = anvil.WorkItemStack == null;
                var placed = workable.TryPlaceOn(smithHeld, anvil);
                if (placed == null) { GiveOrDrop(smithHeld); smithHeld = null; Fail("it won't go on the anvil"); return true; }
                if (fresh)
                {
                    AnvilWorkItem.SetValue(anvil, placed);
                    anvil.rotation = placed.Attributes.GetInt("rotation");
                    if (anvil.SelectedRecipeId < 0 || anvil.SelectedRecipe == null) anvil.SelectedRecipeId = recipe.RecipeId;
                    var one = smithHeld.Clone(); one.StackSize = 1;
                    AnvilReturnStack?.SetValue(anvil, one);
                }
                smithHeld = null;
                AnvilRegen?.Invoke(anvil, null);
                anvil.MarkDirty(true);
                strokeWait = 0;
                smithStep = 3;
                return false;
            }
            case 3:
            {
                Face(stationPos.ToVec3d().Add(0.5, 0.7, 0.5));
                strokeWait -= dt;
                if (strokeWait > 0) return false;
                strokeWait = Cfg.HammerStrokeSeconds;
                if (anvil.WorkItemStack == null)
                {
                    // Finished: the game put the piece down beside the anvil.
                    PickUpNearby(3);
                    return true;
                }
                if (!anvil.CanWorkCurrent)
                {
                    // Gone cold: back into the forge with it, voxels and all.
                    anvil.ditchWorkItemStack(null);
                    PickUpNearby(3);
                    var wi = Pack.FirstOrDefault(s => !s.Empty && s.Itemstack.Collectible is ItemWorkItem);
                    if (wi == null) { Fail("lost the work piece"); return true; }
                    smithHeld = wi.TakeOutWhole(); wi.MarkDirty();
                    smithStep = 0;
                    return false;
                }
                if (!SwapIntoHand(st => st.Collectible.Tool == EnumTool.Hammer)) { Fail("no hammer"); return true; }
                var want = anvil.recipeVoxels;
                if (want == null) { Fail("no recipe on the anvil"); return true; }
                var surplus = new List<Vec3i>(); var missing = new List<Vec3i>();
                for (int y = 0; y < 6; y++)
                    for (int x = 0; x < 16; x++)
                        for (int z = 0; z < 16; z++)
                        {
                            var m = (EnumVoxelMaterial)anvil.Voxels[x, y, z];
                            bool need = want[x, y, z];
                            if (m == EnumVoxelMaterial.Slag || (m == EnumVoxelMaterial.Metal && !need)) surplus.Add(new Vec3i(x, y, z));
                            else if (m == EnumVoxelMaterial.Empty && need) missing.Add(new Vec3i(x, y, z));
                        }
                if (missing.Count > 0 && !surplus.Any(v => anvil.Voxels[v.X, v.Y, v.Z] == (byte)EnumVoxelMaterial.Metal))
                {
                    // Not enough metal: another ingot goes on, heated first.
                    if (Items.Find(Pack, metalIng.MatchKey) == null) { Fail("not enough metal"); return true; }
                    smithStep = 0;
                    // Leave the piece on the anvil only if it stays hot enough; simpler to keep it there and heat the new ingot.
                    return false;
                }
                if (missing.Count > 0)
                {
                    var to = missing.OrderBy(v => v.Y).ThenBy(v => v.X).ThenBy(v => v.Z).First();
                    var from = surplus.Where(v => anvil.Voxels[v.X, v.Y, v.Z] == (byte)EnumVoxelMaterial.Metal)
                        .OrderByDescending(v => v.Y).ThenBy(v => Math.Abs(v.X - to.X) + Math.Abs(v.Z - to.Z)).First();
                    anvil.Voxels[from.X, from.Y, from.Z] = (byte)EnumVoxelMaterial.Empty;
                    anvil.Voxels[to.X, to.Y, to.Z] = (byte)EnumVoxelMaterial.Metal;
                }
                else if (surplus.Count > 0)
                {
                    var cut = surplus.OrderByDescending(v => v.Y).First();
                    anvil.Voxels[cut.X, cut.Y, cut.Z] = (byte)EnumVoxelMaterial.Empty; // split off
                }
                K.AnimManager.StartAnimation("hit");
                world.PlaySoundAt(new AssetLocation("sounds/effect/anvilhit" + (world.Rand.Next(3) + 1)), stationPos.X + 0.5, stationPos.Y + 0.5, stationPos.Z + 0.5, null, true, 16);
                var hammer = K.RightHandItemSlot;
                hammer.Itemstack.Collectible.DamageItem(world, K, hammer, 1);
                hammer.MarkDirty();
                AnvilRegen?.Invoke(anvil, null);
                anvil.MarkDirty(true);
                anvil.CheckIfFinished(null);
                return false;
            }
        }
        return true;
    }
}

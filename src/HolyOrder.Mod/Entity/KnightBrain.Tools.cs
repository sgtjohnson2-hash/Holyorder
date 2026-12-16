using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Strategy;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// The right tool for the work, as a player would use it (Bill: "use tools and weapons appropriately, and as they have
/// them"). Before each block he takes the tool that block wants: an axe for wood, a pick for stone and ore, a shovel
/// for soil, sand, gravel and clay, a knife (or scythe, sickle) for grass, reeds and crops. Of several, the best: the
/// highest tier, then the least worn. Lacking one, he asks a man beside him who has a spare, or takes one from the
/// chest if he stands at it; failing that he works by hand, as slowly as a player would. The tools wear as a player's
/// do (each block, each blow), break when worn out, and the Grand Master's equipment planning sees the gap and has
/// another made. For a fight, patrol or watch he takes up his weapon; a bow with no arrows is put away for a blade.
/// </summary>
public partial class EntityBehaviorKnightBrain
{
    private double lastBorrowAt;

    /// <summary>The tool a block wants; null where a bare hand does as well (most plants without a knife rule).</summary>
    private EnumTool? ToolWanted(Block b, BlockPos pos)
    {
        var mat = b.GetBlockMaterial(entity.World.BlockAccessor, pos);
        string path = b.Code?.Path ?? "";
        if (b is BlockReeds || path.StartsWith("tallgrass") || path.StartsWith("tallplant")) return EnumTool.Knife;
        if (b is BlockCrop) return null; // a ripe crop is picked by hand as well as with a scythe; the scythe is preferred below
        return mat switch
        {
            EnumBlockMaterial.Stone or EnumBlockMaterial.Ore or EnumBlockMaterial.Brick or EnumBlockMaterial.Ceramic or EnumBlockMaterial.Metal => EnumTool.Pickaxe,
            EnumBlockMaterial.Wood => EnumTool.Axe,
            EnumBlockMaterial.Soil or EnumBlockMaterial.Gravel or EnumBlockMaterial.Sand or EnumBlockMaterial.Snow => EnumTool.Shovel,
            EnumBlockMaterial.Leaves => EnumTool.Knife,
            _ => null
        };
    }

    /// <summary>Score a tool: tier first, then how much life it has left.</summary>
    private static double ToolScore(ItemSlot s)
    {
        var c = s.Itemstack.Collectible;
        int max = Math.Max(1, c.GetMaxDurability(s.Itemstack));
        double left = c.GetRemainingDurability(s.Itemstack) / (double)max;
        return c.ToolTier * 10 + left;
    }

    /// <summary>Has he one of these, in hand or pack?</summary>
    private bool Carries(EnumTool t) =>
        Weapons.ToolOf(K.RightHandItemSlot?.Itemstack) == t || Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry).Any(s => !s.Empty && Weapons.ToolOf(s.Itemstack) == t);

    /// <summary>Take the best tool of this kind he carries into his hand. True if he holds one afterwards.</summary>
    private bool Wield(EnumTool t)
    {
        var hand = K.RightHandItemSlot;
        if (hand == null) return false;
        var best = Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry).Where(s => !s.Empty && Weapons.ToolOf(s.Itemstack) == t).OrderByDescending(ToolScore).FirstOrDefault();
        bool holding = Weapons.ToolOf(hand.Itemstack) == t;
        if (best == null) return holding;
        if (holding && ToolScore(hand) >= ToolScore(best)) return true;
        (hand.Itemstack, best.Itemstack) = (best.Itemstack, hand.Itemstack);
        hand.MarkDirty(); best.MarkDirty();
        return true;
    }

    /// <summary>
    /// Lacking a tool: a brother within 5 blocks with a spare in his pack (or busy at work that doesn't want it) hands
    /// it over; or, standing at the chest, he takes one. Real items moved between real packs, once every 10 s at most.
    /// </summary>
    private bool Borrow(EnumTool t)
    {
        double now = entity.World.ElapsedMilliseconds / 1000.0;
        if (now - lastBorrowAt < 10) return false;
        lastBorrowAt = now;
        var pack = Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry).ToList();
        if (!pack.Any(s => s.Empty)) return false;
        foreach (var o in Sys.MembersNear(K, 5))
        {
            var theirs = Items.Slots(o.KnightInv.Inventory, KnightSlots.FirstCarry).Where(s => !s.Empty && Weapons.ToolOf(s.Itemstack) == t).ToList();
            bool inUse = Weapons.ToolOf(o.RightHandItemSlot?.Itemstack) == t;
            var theirOrder = o.GetBehavior<EntityBehaviorKnightBrain>()?.Order;
            bool needsIt = theirOrder?.Kind is OrderKind.Gather or OrderKind.Build or OrderKind.Farm;
            if (theirs.Count == 0 || needsIt && !inUse && theirs.Count < 2) continue;
            var lend = theirs.OrderBy(ToolScore).First(); // he lends the worse one
            var st = lend.TakeOutWhole(); lend.MarkDirty();
            if (Items.Give(pack, st, entity.World) is ItemStack back) { Items.Give(Items.Slots(o.KnightInv.Inventory, KnightSlots.FirstCarry), back, entity.World); continue; }
            Sys.Debug(K, $"borrowed a {t.ToString().ToLowerInvariant()} from {o.GetName()}");
            return true;
        }
        if (ChestInv is { } chest && Sys.HomeChestOf(K.EntityId) is BlockPos cp && K.Pos.XYZ.SquareDistanceTo(cp.ToVec3d().Add(0.5, 0, 0.5)) < 6 * 6)
        {
            var slot = Items.Slots(chest).Where(s => !s.Empty && Weapons.ToolOf(s.Itemstack) == t).OrderByDescending(ToolScore).FirstOrDefault();
            if (slot != null)
            {
                var st = slot.TakeOutWhole(); slot.MarkDirty();
                if (Items.Give(pack, st, entity.World) is ItemStack back) { Items.Give(Items.Slots(chest), back, entity.World); return false; }
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Before working this block: the right tool in hand, borrowed if need be. Grass with no knife, a stone with no
    /// pick: by hand if a hand will do (BreakSeconds says how long, or that it can't be done).
    /// </summary>
    private void ToolUpFor(Block b, BlockPos pos)
    {
        if (b is BlockCrop) { if (!Wield(EnumTool.Scythe) && !Wield(EnumTool.Sickle)) Wield(EnumTool.Knife); return; }
        if (ToolWanted(b, pos) is not EnumTool t) return;
        if (Wield(t)) return;
        if (Borrow(t) && Wield(t)) return;
        // Next best: a pick or axe will break most things a shovel would, slowly; a knife wants nothing else.
        if (t is EnumTool.Shovel) { if (!Wield(EnumTool.Pickaxe)) Wield(EnumTool.Axe); }
        else if (t is EnumTool.Axe) Wield(EnumTool.Pickaxe);
    }

    /// <summary>Hurt by something: whatever tool is in hand goes back in the pack for his weapon, if he carries one.</summary>
    public void WeaponOutWhenHurt()
    {
        var inHand = K.RightHandItemSlot?.Itemstack;
        if (inHand != null && Weapons.IsWeapon(inHand) && inHand.Collectible.Tool is not (EnumTool.Axe or EnumTool.Shovel or EnumTool.Pickaxe or EnumTool.Hoe or EnumTool.Knife)) return;
        try { WieldWeapon(); } catch { }
    }

    /// <summary>For a fight, patrol or watch: his weapon in hand (a loaded bow for a Ranger, else a blade or spear).</summary>
    private void WieldWeapon()
    {
        var hand = K.RightHandItemSlot;
        if (hand == null) return;
        bool HasArrows() => Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry).Any(s => !s.Empty && s.Itemstack.Collectible.Code.Path.StartsWith("arrow-"));
        var all = Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry).Concat(new[] { hand }).Where(s => !s.Empty && Weapons.IsWeapon(s.Itemstack)).ToList();
        if (all.Count == 0) return;
        bool ranger = Sys.IsRanger(K.EntityId);
        var pick = all.OrderByDescending(s =>
                (s.Itemstack.Collectible is ItemBow ? (ranger && HasArrows() ? 3 : -1) : 0)
                + (s.Itemstack.Collectible.Tool is EnumTool.Sword or EnumTool.Spear ? 2 : 0)
                + (Weapons.IsFirearm(s.Itemstack) ? 1 : 0))
            .ThenByDescending(s => s.Itemstack.Collectible.GetAttackPower(s.Itemstack)).First();
        if (pick == hand) return;
        (hand.Itemstack, pick.Itemstack) = (pick.Itemstack, hand.Itemstack);
        hand.MarkDirty(); pick.MarkDirty();
    }
}

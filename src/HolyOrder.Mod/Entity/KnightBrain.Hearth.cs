using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Strategy;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// Cooking and casting at a real firepit, the way a player does it: fuel laid in the fuel slot, the food (or a crucible
/// of ore) in the input slot, the fire lit with a firestarter held to it, the game's own firepit doing the heating, then
/// the result taken out. Molten metal is poured from the crucible into a mold set on the ground beside the hearth, left to
/// harden, and broken out. Nothing finishes on a timer of ours: the game's firepit and mold decide.
/// </summary>
public partial class EntityBehaviorKnightBrain
{
    private int hearthStep;
    private float hearthWait, igniteSeconds, pourTimer;
    private BlockPos moldPos;
    private ItemStack crucibleHeld;

    private const string Firestarter = "game:firestarter";

    private void StartHearth() { hearthStep = 0; hearthWait = 0; igniteSeconds = 0; pourTimer = 0; moldPos = null; crucibleHeld = null; }

    /// <summary>Lay fuel and keep the fire going. Returns false (and fails) if it cannot be lit.</summary>
    private bool TendFire(BlockEntityFirepit fp, string fuelKey, float dt)
    {
        if (fp.fuelSlot.Empty || fp.fuelSlot.StackSize < 2)
        {
            var fuel = Items.Find(Pack, fuelKey) ?? Pack.FirstOrDefault(s => !s.Empty && s.Itemstack.Collectible.CombustibleProps?.BurnDuration > 0
                && !Weapons.IsWeapon(s.Itemstack) && s.Itemstack.Collectible.Tool == null);
            if (fuel != null)
            {
                var op = new ItemStackMoveOperation(entity.World, EnumMouseButton.Left, 0, EnumMergePriority.DirectMerge, Math.Min(4, fuel.StackSize));
                fuel.TryPutInto(fp.fuelSlot, ref op);
                fuel.MarkDirty(); fp.fuelSlot.MarkDirty();
            }
        }
        if (fp.IsBurning || fp.IsSmoldering) { igniteSeconds = 0; return true; }
        if (fp.fuelSlot.Empty) { Fail("no fuel for the fire"); return false; }
        // Hold the firestarter to it, as a player does, until it catches (the game wants a little over 3 seconds).
        var starter = Items.Find(Pack, Firestarter);
        if (starter == null) { Fail("no firestarter"); return false; }
        var ign = fp.Block.GetInterface<IIgnitable>(entity.World, fp.Pos);
        if (ign == null) { Fail("the hearth won't take fire"); return false; }
        igniteSeconds += dt;
        K.AnimManager.StartAnimation("hit");
        var st = ign.OnTryIgniteBlock(K, fp.Pos, igniteSeconds);
        if (st == EnumIgniteState.IgniteNow)
        {
            starter.Itemstack.Collectible.DamageItem(entity.World, K, starter, 1);
            starter.MarkDirty();
            EnumHandling h = EnumHandling.PassThrough;
            ign.OnTryIgniteBlockOver(K, fp.Pos, igniteSeconds, ref h);
            igniteSeconds = 0;
        }
        else if (st is EnumIgniteState.NotIgnitable or EnumIgniteState.NotIgnitablePreventDefault && igniteSeconds > 10) { Fail("the fire won't catch"); return false; }
        return true;
    }

    private static void Move(ItemSlot from, ItemSlot to, int qty, IWorldAccessor world)
    {
        var op = new ItemStackMoveOperation(world, EnumMouseButton.Left, 0, EnumMergePriority.DirectMerge, qty);
        from.TryPutInto(to, ref op);
        from.MarkDirty(); to.MarkDirty();
    }

    /// <summary>Roasting at the firepit. Returns true when finished (outputs delivered) or failed.</summary>
    private bool Roast(WorkRecipe w, float dt)
    {
        if (stationPos == null || entity.World.BlockAccessor.GetBlockEntity(stationPos) is not BlockEntityFirepit fp) { Fail("no firepit"); return true; }
        var o = w.Option;
        var raw = o.Inputs.First(i => !i.IsTool && !i.MatchKey.Contains("firewood"));
        Face(stationPos.ToVec3d().Add(0.5, 0.3, 0.5));
        switch (hearthStep)
        {
            case 0:
                // Whatever is cooked and waiting comes out first; then the food goes in.
                if (!fp.outputSlot.Empty) { GiveOrDrop(fp.outputSlot.TakeOutWhole()); fp.outputSlot.MarkDirty(); }
                if (!fp.inputSlot.Empty && !Items.Matches(fp.inputSlot.Itemstack, raw.MatchKey)) { Fail("the hearth is in use"); return true; }
                var food = Items.Find(Pack, raw.MatchKey);
                if (food == null && fp.inputSlot.Empty) { Fail("nothing to cook"); return true; }
                if (food != null) Move(food, fp.inputSlot, raw.Quantity * workTimes, entity.World);
                hearthStep = 1;
                return false;
            case 1:
                if (!TendFire(fp, "game:firewood", dt)) return true;
                hearthWait += dt;
                if (!fp.outputSlot.Empty)
                {
                    GiveOrDrop(fp.outputSlot.TakeOutWhole());
                    fp.outputSlot.MarkDirty();
                }
                if (fp.inputSlot.Empty) return true; // all cooked and taken
                if (hearthWait > Cfg.HearthGiveUpSeconds) { Fail("it won't cook"); return true; }
                return false;
        }
        return true;
    }

    /// <summary>Casting: ore into the crucible, the crucible into the fire, molten metal poured into a mold, broken out once hard.</summary>
    private bool Cast(WorkRecipe w, float dt)
    {
        var world = entity.World; var ba = world.BlockAccessor;
        if (stationPos == null || ba.GetBlockEntity(stationPos) is not BlockEntityFirepit fp) { Fail("no firepit"); return true; }
        var o = w.Option;
        var moldIng = o.Inputs.First(i => i.IsTool && i.MatchKey.Contains("mold"));
        var crucibleIng = o.Inputs.First(i => i.IsTool && !i.MatchKey.Contains("mold") && i.MatchKey != Firestarter);
        var ores = o.Inputs.Where(i => !i.IsTool && !i.MatchKey.Contains("charcoal")).ToList();
        hearthWait += dt;
        switch (hearthStep)
        {
            case 0:
            {
                // Set the mold down beside the hearth.
                var moldSlot = Items.Find(Pack, moldIng.MatchKey);
                if (moldSlot == null) { Fail("no mold"); return true; }
                var spot = WorkSpotBeside();
                if (spot == null) { Fail("no room for the mold"); return true; }
                var moldStack = moldSlot.TakeOut(1); moldSlot.MarkDirty();
                ba.SetBlock(moldStack.Block.Id, spot, moldStack);
                if (ba.GetBlockEntity(spot) is BlockEntityIngotMold im && im.MoldLeft == null) { im.MoldLeft = moldStack.Clone(); im.MarkDirty(true); }
                moldPos = spot;
                hearthStep = 1;
                return false;
            }
            case 1:
            {
                // Crucible in the input slot, the ore in its four cooking slots.
                if (!fp.outputSlot.Empty || (!fp.inputSlot.Empty && fp.inputSlot.Itemstack.Collectible is not BlockSmeltingContainer)) { Fail("the hearth is in use"); return true; }
                var cr = Items.Find(Pack, crucibleIng.MatchKey);
                if (cr == null && fp.inputSlot.Empty) { Fail("no crucible"); return true; }
                if (cr != null) Move(cr, fp.inputSlot, 1, world);
                var cooking = fp.otherCookingSlots;
                foreach (var ore in ores)
                {
                    int left = ore.Quantity;
                    foreach (var dst in cooking)
                    {
                        if (left <= 0) break;
                        var src = Items.Find(Pack, ore.MatchKey);
                        if (src == null) break;
                        if (!dst.Empty && !Items.Matches(dst.Itemstack, ore.MatchKey)) continue;
                        int before = src.StackSize;
                        Move(src, dst, left, world);
                        left -= before - (src.Empty ? 0 : src.StackSize);
                    }
                }
                hearthWait = 0;
                hearthStep = 2;
                return false;
            }
            case 2:
                // Charcoal to reach melting heat; the game's firepit melts it when it is hot enough for long enough.
                Face(stationPos.ToVec3d().Add(0.5, 0.3, 0.5));
                if (!TendFire(fp, "game:charcoal", dt)) return true;
                if (!fp.outputSlot.Empty && fp.outputSlot.Itemstack.Collectible is BlockSmeltedContainer)
                {
                    crucibleHeld = fp.outputSlot.TakeOutWhole();
                    fp.outputSlot.MarkDirty();
                    hearthStep = 3;
                    return false;
                }
                if (hearthWait > Cfg.HearthGiveUpSeconds * 2) { Fail("the ore won't melt"); return true; }
                return false;
            case 3:
            {
                // Pour, a couple of units a moment, as fast as a player tips it.
                if (moldPos == null || ba.GetBlockEntity(moldPos) is not ILiquidMetalSink sink || crucibleHeld?.Collectible is not BlockSmeltedContainer sc)
                { if (crucibleHeld != null) GiveOrDrop(crucibleHeld); Fail("the mold is gone"); return true; }
                Face(moldPos.ToVec3d().Add(0.5, 0.2, 0.5));
                pourTimer -= dt;
                if (pourTimer > 0) return false;
                pourTimer = 0.1f;
                var contents = sc.GetContents(world, crucibleHeld);
                float temp = sc.GetTemperature(world, crucibleHeld);
                if (contents.Key == null || contents.Value <= 0 || !sink.CanReceive(contents.Key) || temp < 0.8f * contents.Key.Collectible.GetMeltingPoint(world, null, new DummySlot(contents.Key)))
                {
                    // Nothing more will run out (empty, mold full, or it cooled in the crucible).
                    if (contents.Value <= 0) crucibleHeld = Emptied(sc, world) ?? crucibleHeld;
                    hearthWait = 0;
                    hearthStep = 4;
                    return false;
                }
                int amount = Math.Min(6, contents.Value), offered = amount;
                sink.ReceiveLiquidMetal(contents.Key, ref amount, temp);
                int poured = offered - amount;
                if (poured <= 0) { hearthWait = 0; hearthStep = 4; return false; }
                crucibleHeld.Attributes.SetInt("units", contents.Value - poured);
                if (contents.Value - poured <= 0) crucibleHeld = Emptied(sc, world) ?? crucibleHeld;
                return false;
            }
            case 4:
            {
                // Wait for it to harden, then break it out of the mold and take the mold up.
                if (moldPos == null) return true;
                var be = ba.GetBlockEntity(moldPos);
                ItemStack[] got = null;
                if (be is BlockEntityToolMold tm)
                {
                    if (tm.MetalContent != null && !tm.IsHardened) return Waiting();
                    if (tm.IsFull || tm.Shattered) got = tm.GetStateAwareMoldedStacks();
                    tm.MetalContent = null; tm.FillLevel = 0; tm.MarkDirty(true);
                    if (!tm.Shattered) GiveOrDrop(new ItemStack(tm.Block));
                }
                else if (be is BlockEntityIngotMold im)
                {
                    if (im.ContentsLeft != null && !im.IsHardenedLeft) return Waiting();
                    im.IsRightSideSelected = false;
                    var drop = im.GetSelectedStateAwareContents();
                    if (drop != null) got = new[] { drop };
                    im.ContentsLeft = null; im.FillLevelLeft = 0; im.MarkDirty(true);
                    if (!im.ShatteredLeft && im.MoldLeft != null) GiveOrDrop(im.MoldLeft.Clone());
                }
                ba.SetBlock(0, moldPos);
                moldPos = null;
                if (crucibleHeld != null) { GiveOrDrop(crucibleHeld); crucibleHeld = null; }
                if (got != null) foreach (var g in got) GiveOrDrop(g);
                else Fail("the pour came short");
                return true;
            }
        }
        return true;

        bool Waiting()
        {
            if (hearthWait > Cfg.HearthGiveUpSeconds * 2) { Fail("the casting won't cool"); return true; }
            return false;
        }
    }

    private static ItemStack Emptied(BlockSmeltedContainer sc, IWorldAccessor world)
    {
        string code = sc.Attributes?["emptiedBlockCode"].AsString();
        var b = code == null ? null : world.GetBlock(AssetLocation.Create(code, sc.Code.Domain));
        return b == null ? null : new ItemStack(b);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// Herdsmen's work as a player does it in 1.22.7: milking into a bucket (EntityBehaviorMilkable.MilkingComplete)
/// and pouring it into a barrel, taking eggs out of hen boxes, setting and baiting basket traps and crate traps,
/// carrying a caught beast home in its trap and letting it out in the paddock, butchering a carcass with a knife,
/// and opening and shutting the paddock gate on the way through.
/// </summary>
public partial class EntityBehaviorKnightBrain
{
    /// <summary>What the herd and field work has actually done since the server started (for /holyorder herd).</summary>
    public static readonly Dictionary<string, int> HusbandryTally = new();
    private static void Tally(string what, int n = 1) { lock (HusbandryTally) HusbandryTally[what] = HusbandryTally.GetValueOrDefault(what) + n; }

    // ------------------------------------------------------------------ paddock gates

    private BlockPos openGate;
    private int penCacheCount = -1;
    private List<(int x0, int z0, int x1, int z1, List<BlockPos> gates)> penBoxes = new();

    /// <summary>The paddocks as boxes (inside = strictly within the fence line), with their gate cells.</summary>
    private List<(int x0, int z0, int x1, int z1, List<BlockPos> gates)> Pens()
    {
        var pads = Master?.State.Paddocks;
        if (pads == null) return penBoxes;
        if (pads.Count == penCacheCount) return penBoxes;
        penCacheCount = pads.Count;
        penBoxes = new();
        foreach (var pd in pads)
        {
            var fence = pd.Placements.Where(p => p.Material is Material.Fence or Material.FenceGate).ToList();
            if (fence.Count < 8) continue;
            penBoxes.Add((fence.Min(p => p.Pos.X), fence.Min(p => p.Pos.Z), fence.Max(p => p.Pos.X), fence.Max(p => p.Pos.Z),
                fence.Where(p => p.Material == Material.FenceGate).Select(p => WorldSense.B(p.Pos)).ToList()));
        }
        return penBoxes;
    }

    private int PenOf(double x, double z)
    {
        var pens = Pens();
        for (int i = 0; i < pens.Count; i++)
        {
            var b = pens[i];
            if (x > b.x0 + 1 && x < b.x1 && z > b.z0 + 1 && z < b.z1) return i;
        }
        return -1;
    }

    /// <summary>
    /// A closed gate is a wall to the route search. When the target is in a different pen (or outside while he is
    /// in one), he goes to that pen's gate first and opens it; it is shut again once he is through and clear.
    /// Returns the gate to walk to, or null to carry on to the target.
    /// </summary>
    private Vec3d PenDetour(Vec3d target)
    {
        CloseGateBehind();
        int to = PenOf(target.X, target.Z), at = PenOf(K.Pos.X, K.Pos.Z);
        if (to == at) return null;
        var pens = Pens();
        int via = at >= 0 ? at : to;
        if (via < 0 || via >= pens.Count || pens[via].gates.Count == 0) return null;
        var ba = entity.World.BlockAccessor;
        var gate = pens[via].gates.OrderBy(g => g.DistanceSqTo(K.Pos.X, K.Pos.Y, K.Pos.Z)).First();
        var gb = ba.GetBlock(gate);
        if (gb is not BlockBaseDoor door) return null; // no gate block there (not built, or a gap): walk on
        if (door.IsOpened()) { openGate ??= gate.Copy(); return null; }
        var at3 = gate.ToVec3d().Add(0.5, 0, 0.5);
        if (K.Pos.XYZ.HorizontalSquareDistanceTo(at3.X, at3.Z) > 2.2 * 2.2) return at3;
        StopMoving();
        Face(at3.AddCopy(0, 0.5, 0));
        SetGate(gate, true);
        openGate = gate.Copy();
        Tally("gate openings");
        return null;
    }

    private void CloseGateBehind()
    {
        if (openGate == null) return;
        if (ropeAttached) return; // the beast on the rope still has to come through
        var g = openGate.ToVec3d().Add(0.5, 0, 0.5);
        if (K.Pos.XYZ.HorizontalSquareDistanceTo(g.X, g.Z) < 3 * 3) return;
        SetGate(openGate, false);
        openGate = null;
    }

    private void SetGate(BlockPos pos, bool open)
    {
        var ba = entity.World.BlockAccessor;
        if (ba.GetBlock(pos) is not BlockBaseDoor door || door.IsOpened() == open) return;
        var args = new TreeAttribute();
        args.SetBool("opened", open);
        try
        {
            door.Activate(entity.World, new Caller { Entity = K, Type = EnumCallerType.Entity }, new BlockSelection { Position = pos.Copy(), Face = BlockFacing.UP }, args);
        }
        catch (Exception e)
        {
            // Fall back to the same swap the game's gate does (state-opened / state-closed).
            var other = entity.World.GetBlock(door.CodeWithVariant("state", open ? "opened" : "closed"));
            if (other != null) ba.ExchangeBlock(other.Id, pos);
            else entity.World.Logger.Debug("[HolyOrder] gate: {0}", e.Message);
        }
        ba.MarkBlockDirty(pos);
    }

    // ------------------------------------------------------------------ milking

    private void Milk(EntityAgent animal, float dt)
    {
        var eq = Cfg.Equipment;
        if (animal == null || !animal.Alive) { Done(); return; }
        var milk = animal.GetBehavior<EntityBehaviorMilkable>();
        if (milk == null) { Fail("not a milking beast"); return; }
        switch (phase)
        {
            case 0:
                if (!Fetch(new() { eq.MilkPail + "*" }, 1, ref fetchedA)) return;
                if (Pail() == null) { Fail("no empty bucket"); return; }
                phase = 1;
                return;
            case 1:
                if (K.Pos.XYZ.DistanceTo(animal.Pos.XYZ) > 1.8) { MoveTo(WorldSense.V(animal.Pos), Cfg.WalkSpeed * 0.7f, 1.2f); return; }
                StopMoving();
                if (!SwapIntoHand(s => s.Collectible is BlockLiquidContainerBase lc && !(lc is BlockBarrel) && lc.GetContent(s) == null)) { Fail("no empty bucket"); return; }
                Face(animal.Pos.XYZ);
                // The game's own test (calm, in milk, not milked today); a player has to hold still ~3 s.
                if (!milk.TryBeginMilking()) { Fail("she won't let down her milk"); return; }
                K.AnimManager.StartAnimation("hit");
                timer = 3.5f;
                phase = 2;
                return;
            case 2:
                timer -= dt;
                StopMoving();
                if (K.Pos.XYZ.DistanceTo(animal.Pos.XYZ) > 2.5) { phase = 1; return; } // she walked off
                if (timer > 0) return;
                var hand = K.RightHandItemSlot;
                if (hand?.Itemstack?.Collectible is not BlockLiquidContainerBase) { Fail("dropped the bucket"); return; }
                milk.MilkingComplete(hand, K);
                hand.MarkDirty();
                Tally("milkings");
                phase = 3;
                return;
            default:
            {
                // Into a barrel: an open one that is empty or already holds milk.
                var bucket = Pack.Concat(new[] { K.RightHandItemSlot }).FirstOrDefault(s => s?.Itemstack?.Collectible is BlockLiquidContainerBase lc && !(lc is BlockBarrel)
                    && lc.GetContent(s.Itemstack) is ItemStack c && c.Collectible.Code.Path.StartsWith("milk"));
                if (bucket == null) { Done(); return; }
                var lcb = (BlockLiquidContainerBase)bucket.Itemstack.Collectible;
                var barrelPos = MilkBarrel(lcb.GetContent(bucket.Itemstack));
                if (barrelPos == null) { Fail("no open barrel for the milk"); return; }
                var at = barrelPos.ToVec3d().Add(0.5, 0.5, 0.5);
                if (!Reached(WorldSense.V(at), 2.5)) { MoveTo(WorldSense.V(at), Cfg.WalkSpeed, 2); return; }
                StopMoving();
                var barrel = (BlockLiquidContainerBase)entity.World.BlockAccessor.GetBlock(barrelPos);
                var content = lcb.GetContent(bucket.Itemstack);
                int moved = barrel.TryPutLiquid(barrelPos, content, 999);
                if (moved > 0) lcb.TryTakeContent(bucket.Itemstack, moved);
                bucket.MarkDirty();
                Face(at.AddCopy(0, 0.3, 0));
                K.AnimManager.StartAnimation("hit");
                if (moved <= 0) { Fail("the barrel is full"); return; }
                Done();
                return;
            }
        }
    }

    private ItemSlot Pail() => Pack.Concat(new[] { K.RightHandItemSlot }).FirstOrDefault(s => s?.Itemstack?.Collectible is BlockLiquidContainerBase lc && !(lc is BlockBarrel)
        && lc.CapacityLitres >= 1 && lc.GetContent(s.Itemstack) == null);

    private BlockPos MilkBarrel(ItemStack milk)
    {
        var ba = entity.World.BlockAccessor;
        BlockPos best = null;
        double bestD = double.MaxValue;
        foreach (var spot in Master.State.StationSpots.Where(kv => StationKind.Family(kv.Key) == StationKind.Barrel).Select(kv => WorldSense.B(kv.Value)))
        {
            var p = FindBlockNear(spot, 1, b => b is BlockBarrel);
            if (p == null || ba.GetBlockEntity(p) is not BlockEntityBarrel be || be.Sealed) continue;
            if (!be.Inventory[0].Empty) continue; // solids in it: it's set for a recipe
            var held = be.Inventory[1].Itemstack;
            if (held != null && !held.Equals(entity.World, milk, GlobalConstants.IgnoredStackAttributes)) continue;
            double d = p.DistanceSqTo(K.Pos.X, K.Pos.Y, K.Pos.Z);
            if (d < bestD) { bestD = d; best = p; }
        }
        return best;
    }

    // ------------------------------------------------------------------ eggs

    private int eggBox;

    private void CollectEggs(float dt)
    {
        var eq = Cfg.Equipment;
        var boxes = Master.State.StationSpots.Where(kv => StationKind.Family(kv.Key) == StationKind.Henbox)
            .Select(kv => FindBlockNear(WorldSense.B(kv.Value), 1, b => b.Code.Path.StartsWith("henbox"))).Where(p => p != null).ToList();
        if (eggBox >= boxes.Count)
        {
            if (ChestInv == null || !Pack.Any(s => !s.Empty && Items.Matches(s.Itemstack, eq.EggPattern))) { Done(); return; }
            StoreAndDone();
            return;
        }
        var pos = boxes[eggBox];
        var at = pos.ToVec3d().Add(0.5, 0.3, 0.5);
        if (!Reached(WorldSense.V(at), 2)) { MoveTo(WorldSense.V(at), Cfg.WalkSpeed, 1.5f); return; }
        StopMoving();
        Face(at);
        if (entity.World.BlockAccessor.GetBlockEntity(pos) is BlockEntityHenBox box)
        {
            // Fertile eggs (a rooster's) are left to hatch unless the flock is already big enough (Order.ResourceKind "all").
            bool takeFertile = Order.ResourceKind == "all";
            bool any = false;
            foreach (var slot in box.Inventory)
            {
                if (slot.Empty) continue;
                if (!takeFertile && slot.Itemstack.Attributes["chick"] is ITreeAttribute) continue;
                Tally("eggs", slot.StackSize);
                GiveOrDrop(slot.TakeOutWhole());
                any = true;
            }
            if (any) { box.MarkDirty(true); K.AnimManager.StartAnimation("hit"); }
        }
        eggBox++;
    }

    // ------------------------------------------------------------------ traps

    private BlockPos trapPos;

    /// <summary>Set a trap from the pack at the spot (or the nearest standable cell to it) and bait it.</summary>
    private void SetTrap(float dt)
    {
        var eq = Cfg.Equipment;
        string trapKey = Order.ResourceKind ?? eq.SmallTrap;
        if (phase == 0)
        {
            if (!Fetch(new() { trapKey }, 1, ref fetchedA)) return;
            if (!Fetch(eq.TrapBaitPatterns, 2, ref fetchedB)) return;
            if (Items.Find(Pack, trapKey) == null) { Fail("no trap"); return; }
            if (!Pack.Any(s => !s.Empty && eq.TrapBaitPatterns.Any(p => Items.Matches(s.Itemstack, p)))) { Fail("no bait"); return; }
            phase = 1;
            return;
        }
        var spot = Order.Target ?? WorldSense.V(K.Pos);
        if (phase == 1)
        {
            if (!Reached(spot, 2.5)) { MoveTo(spot, Cfg.WalkSpeed, 2); return; }
            StopMoving();
            var ba = entity.World.BlockAccessor;
            var c = new BlockPos((int)Math.Floor(spot.X), (int)Math.Floor(spot.Y), (int)Math.Floor(spot.Z));
            trapPos = null;
            for (int r = 0; r <= 3 && trapPos == null; r++)
                for (int dx = -r; dx <= r && trapPos == null; dx++)
                    for (int dz = -r; dz <= r && trapPos == null; dz++)
                        for (int dy = -2; dy <= 2; dy++)
                        {
                            var p = c.AddCopy(dx, dy, dz);
                            if (ba.GetBlock(p).Replaceable >= 6000 && !ba.GetBlock(p).IsLiquid() && ba.GetBlock(p.DownCopy()).SideSolid[BlockFacing.UP.Index])
                            { trapPos = p; break; }
                        }
            if (trapPos == null) { Fail("no ground for a trap"); return; }
            var slot = Items.Find(Pack, trapKey);
            if (slot?.Itemstack?.Block is not BlockAnimalTrap) { Fail("no trap"); return; }
            var placed = slot.TakeOut(1); slot.MarkDirty();
            if (ba.GetBlock(trapPos).Id != 0) ba.SetBlock(0, trapPos); // the grass he stands it in
            ba.SetBlock(placed.Block.Id, trapPos, placed);
            ba.TriggerNeighbourBlockUpdate(trapPos);
            if (placed.Block.Sounds != null) entity.World.PlaySoundAt(placed.Block.Sounds.Place, trapPos, 0);
            Face(trapPos.ToVec3d().Add(0.5, 0.3, 0.5));
            K.AnimManager.StartAnimation("hit");
            phase = 2;
            return;
        }
        // Bait it, as tryReadyTrap does: the game decides what bait suits this trap.
        if (entity.World.BlockAccessor.GetBlockEntity(trapPos) is not BlockEntityAnimalTrap be || be.Block is not BlockAnimalTrap tb) { Fail("the trap is gone"); return; }
        var bait = Pack.FirstOrDefault(s => !s.Empty && eq.TrapBaitPatterns.Any(p => Items.Matches(s.Itemstack, p))
            && tb.IsAppetizingBait(entity.World.Api, s.Itemstack) && tb.CanFitBait(entity.World.Api, s.Itemstack));
        if (bait == null) { Fail("no bait this trap takes"); return; }
        be.Inventory[0].Itemstack = bait.TakeOut(1);
        bait.MarkDirty();
        be.TrapState = EnumTrapState.Ready;
        be.MarkDirty(true);
        Tally("traps set");
        // Where the Order thinks the trap is: the cell actually used.
        var rec = Master.State.Traps.OrderBy(t => Math.Abs(t.Pos.X - trapPos.X) + Math.Abs(t.Pos.Z - trapPos.Z)).FirstOrDefault();
        if (rec != null && Math.Abs(rec.Pos.X - trapPos.X) + Math.Abs(rec.Pos.Z - trapPos.Z) <= 8) rec.Pos = WorldSense.B3(trapPos);
        Done();
    }

    /// <summary>
    /// Walk the trap. Caught: take the trap up with the beast in it, carry it to the paddock and let it out there.
    /// Sprung empty: take the trap up and set it again. Broken: break it up for what's left. Still set: leave it.
    /// </summary>
    private void CheckTrap(float dt)
    {
        var eq = Cfg.Equipment;
        var ba = entity.World.BlockAccessor;
        var spot = Order.Target ?? WorldSense.V(K.Pos);
        var pos = new BlockPos((int)Math.Floor(spot.X), (int)Math.Floor(spot.Y), (int)Math.Floor(spot.Z));
        if (phase == 0)
        {
            if (!Reached(spot, 2.5)) { MoveTo(spot, Cfg.WalkSpeed, 2); return; }
            StopMoving();
            var p = FindBlockNear(pos, 1, b => b is BlockAnimalTrap);
            if (p == null || ba.GetBlockEntity(p) is not BlockEntityAnimalTrap be) { ForgetTrap(pos); Done(); return; }
            Face(p.ToVec3d().Add(0.5, 0.3, 0.5));
            K.AnimManager.StartAnimation("hit");
            switch (be.TrapState)
            {
                case EnumTrapState.Ready:
                    Done();
                    return;
                case EnumTrapState.Destroyed:
                    ba.BreakBlock(p, null);
                    ForgetTrap(pos);
                    timer = 3; phase = 9;
                    return;
                case EnumTrapState.Trapped when !be.Inventory[0].Empty:
                {
                    var caught = be.Inventory[0].Itemstack;
                    be.Inventory[0].Itemstack = null;
                    ba.SetBlock(0, p);
                    GiveOrDrop(caught);
                    ForgetTrap(pos);
                    Tally("trap catches");
                    phase = 1;
                    return;
                }
                default:
                {
                    // Sprung with nothing in it (or still empty): take it up and set it again.
                    var json = be.Block.Attributes?["creatureContainer"]?.AsObject<JsonItemStack>(null);
                    json?.Resolve(entity.World, "holyorder trap");
                    var back = be.TrapState == EnumTrapState.Empty ? new ItemStack(be.Block) : json?.ResolvedItemstack?.Clone() ?? new ItemStack(be.Block);
                    ba.SetBlock(0, p);
                    GiveOrDrop(back);
                    ForgetTrap(pos);
                    Done();
                    return;
                }
            }
        }
        if (phase == 9) { timer -= dt; PickUpNearby(4); if (timer <= 0) Done(); return; }
        // Carry the beast home and let it out inside the fence.
        var cage = Pack.FirstOrDefault(s => !s.Empty && s.Itemstack.Attributes.HasAttribute("animalSerialized"));
        if (cage == null) { Done(); return; }
        var pen = Order.Waypoints?.FirstOrDefault() ?? spot;
        if (!Reached(pen, 2.5)) { MoveTo(pen, Cfg.WalkSpeed, 2); return; }
        StopMoving();
        var ground = new BlockPos((int)Math.Floor(K.Pos.X), (int)Math.Floor(K.Pos.Y) - 1, (int)Math.Floor(K.Pos.Z));
        var sel = new BlockSelection { Position = ground, Face = BlockFacing.UP, HitPosition = new Vec3d(0.5, 1, 0.5) };
        bool ok;
        try { ok = BlockBehaviorCreatureContainer.ReleaseCreature(cage, sel, K); }
        catch (Exception e) { entity.World.Logger.Debug("[HolyOrder] release: {0}", e.Message); ok = false; }
        cage.MarkDirty();
        if (!ok) { Fail("no room to let it out"); return; }
        Tally("beasts let into the paddock");
        K.AnimManager.StartAnimation("hit");
        Done();
    }

    private void ForgetTrap(BlockPos near)
    {
        Master.State.Traps.RemoveAll(t => Math.Abs(t.Pos.X - near.X) <= 4 && Math.Abs(t.Pos.Z - near.Z) <= 4);
    }

    // ------------------------------------------------------------------ watching

    /// <summary>Stand by the herd a while: he answers anything that comes at the beasts through the usual fight call.</summary>
    private void Watch(float dt)
    {
        var at = Order.Target ?? WorldSense.V(K.Pos);
        if (phase == 0) { timer = 60; phase = 1; }
        if (!Reached(at, 6)) { MoveTo(at, Cfg.WalkSpeed, 4); return; }
        StopMoving();
        timer -= dt;
        if (timer <= 0) Done();
    }

    // ------------------------------------------------------------------ butchering

    private static readonly FieldInfo HarvestDrops = typeof(EntityBehaviorHarvestable).GetField("jsonDrops", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly PropertyInfo HarvestMul = typeof(EntityBehaviorHarvestable).GetProperty("dropQuantityMultiplier", BindingFlags.Instance | BindingFlags.NonPublic);
    private float butcherLeft = -1;

    /// <summary>
    /// Butcher a carcass with a knife, as a player does: the game's harvest needs a player for the drops roll, so
    /// the same roll is made here from the carcass's own drop list, weight (lean beasts give less meat) and death
    /// cause, with the knife as the tool. Returns true while he is at it.
    /// </summary>
    private bool Butcher(Entity carcass, float dt)
    {
        var h = carcass.GetBehavior<EntityBehaviorHarvestable>();
        if (h == null || h.IsHarvested || h.DropsGenerated || HarvestDrops == null) return false;
        if (!Pack.Concat(new[] { K.RightHandItemSlot }).Any(s => s?.Itemstack != null && Weapons.ToolOf(s.Itemstack) == EnumTool.Knife))
        {
            if (butcherLeft > -2) { Tally("carcasses left (no knife)"); butcherLeft = -2; }
            return false;
        }
        if (K.Pos.XYZ.DistanceTo(carcass.Pos.XYZ) > 1.8)
        {
            if (K.Pos.XYZ.DistanceTo(carcass.Pos.XYZ) > 24) return false;
            MoveTo(WorldSense.V(carcass.Pos), Cfg.WalkSpeed, 1.2f);
            return true;
        }
        StopMoving();
        if (butcherLeft < 0)
        {
            butcherLeft = -1;
            if (!SwapIntoHand(s => Weapons.ToolOf(s) == EnumTool.Knife)) return false;
            butcherLeft = Math.Max(2f, h.GetHarvestDuration(K.RightHandItemSlot, K));
        }
        Face(carcass.Pos.XYZ);
        K.AnimManager.StartAnimation("hit");
        butcherLeft -= dt;
        if (butcherLeft > 0) return true;
        butcherLeft = -1;
        var drops = HarvestDrops.GetValue(h) as BlockDropItemStack[] ?? Array.Empty<BlockDropItemStack>();
        float mul = HarvestMul?.GetValue(h) is float f ? f : 1f;
        int got = 0;
        foreach (var d in drops)
        {
            if (d.Tool.HasValue && d.Tool != EnumTool.Knife) continue;
            d.Resolve(entity.World, "holyorder butcher", carcass.Code);
            if (d.ResolvedItemstack == null) continue;
            var c = d.ResolvedItemstack.Collectible;
            float w = 1f;
            bool food = c.GetNutritionProperties(entity.World, d.ResolvedItemstack, K) != null
                || c.GetCombustibleProperties(entity.World, d.ResolvedItemstack, null)?.SmeltedStack?.ResolvedItemstack?.Collectible?.GetNutritionProperties(entity.World, null, K) != null;
            if (food) w *= h.AnimalWeight;
            var st = d.GetNextItemStack(mul * w);
            if (st == null || st.StackSize <= 0) continue;
            GiveOrDrop(st);
            got += st.StackSize;
            if (d.LastDrop) break;
        }
        h.DropsGenerated = true;
        carcass.WatchedAttributes.SetBool("harvested", true);
        carcass.WatchedAttributes.MarkPathDirty("harvested");
        gathered += got;
        Tally("carcasses butchered");
        Tally("items from butchering", got);
        return false;
    }

    // ------------------------------------------------------------------ soil

    /// <summary>Below this (of 100) a nutrient is low enough to spread fertiliser for it.</summary>
    public const float HungrySoil = 40;
    private static readonly FieldInfo SlowRelease = typeof(BlockEntitySoilNutrition).GetField("slowReleaseNutrients", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo PermaBoostsField = typeof(BlockEntitySoilNutrition).GetField("PermaBoosts", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>The fertiliser in his pack that best feeds this cell's lowest nutrient, if it is low and not already waiting there.</summary>
    private ItemSlot FertilizerFor(BlockEntityFarmland fl)
    {
        var n = fl.Nutrients;
        int low = n[0] <= n[1] && n[0] <= n[2] ? 0 : n[1] <= n[2] ? 1 : 2;
        if (n[low] >= HungrySoil) return null;
        if (SlowRelease?.GetValue(fl) is float[] slow && slow[low] >= 100) return null; // already fed, still releasing
        ItemSlot best = null;
        float bestAmt = 0;
        foreach (var s in Pack)
        {
            if (s.Empty) continue;
            var fp = s.Itemstack.Collectible.Attributes?["fertilizerProps"]?.AsObject<FertilizerProps>(null);
            if (fp == null) continue;
            float amt = low == 0 ? fp.N : low == 1 ? fp.P : fp.K;
            if (amt > bestAmt) { bestAmt = amt; best = s; }
        }
        return bestAmt >= 5 ? best : null;
    }

    /// <summary>Spread one fertiliser on the cell: the same arithmetic as BlockEntitySoilNutrition.OnBlockInteract (cap 150 waiting per nutrient).</summary>
    private void Fertilise(BlockEntityFarmland fl, ItemSlot slot)
    {
        var fp = slot.Itemstack.Collectible.Attributes?["fertilizerProps"]?.AsObject<FertilizerProps>(null);
        if (fp == null || SlowRelease?.GetValue(fl) is not float[] slow) return;
        slow[0] += Math.Min(Math.Max(0, 150 - slow[0]), fp.N);
        slow[1] += Math.Min(Math.Max(0, 150 - slow[1]), fp.P);
        slow[2] += Math.Min(Math.Max(0, 150 - slow[2]), fp.K);
        if (fp.PermaBoost != null && PermaBoostsField?.GetValue(fl) is HashSet<string> boosts && !boosts.Contains(fp.PermaBoost.Code))
        {
            fl.OriginalFertility[0] += fp.PermaBoost.N;
            fl.OriginalFertility[1] += fp.PermaBoost.P;
            fl.OriginalFertility[2] += fp.PermaBoost.K;
            boosts.Add(fp.PermaBoost.Code);
        }
        slot.TakeOut(1);
        slot.MarkDirty();
        fl.MarkDirty(true);
        Tally("field cells fertilised");
        entity.World.PlaySoundAt(new AssetLocation("sounds/block/dirt"), fl.Pos, 0.25);
    }

    /// <summary>Crop rotation as the soil asks for it: of the seeds he carries, the crop that feeds on the nutrient richest in this cell.</summary>
    private ItemSlot SeedFor(BlockEntityFarmland fl)
    {
        ItemSlot best = null;
        float bestN = -1;
        foreach (var s in Pack)
        {
            if (s.Empty || !Items.Matches(s.Itemstack, "game:seeds-*")) continue;
            var crop = entity.World.GetBlock(s.Itemstack.Collectible.CodeWithPath("crop-" + s.Itemstack.Collectible.Variant["type"] + "-1")) as BlockCrop;
            if (crop?.CropProps == null) continue;
            if (!SowingWeather.Fits(crop, fl.Pos, entity.World)) continue; // it would die of frost or heat before it ripens
            float have = fl.Nutrients[(int)crop.CropProps.RequiredNutrient];
            if (have > bestN) { bestN = have; best = s; }
        }
        return best;
    }
}

public static class SowingWeather
{
    /// <summary>
    /// Whether a crop sown at pos now will live to ripen, by the game's own rules (1.22.7 BlockEntityFarmland): an unripe
    /// crop dies after 48 hours below its ColdDamageBelow or above its HeatDamageAbove, and growth stalls more and more
    /// below 10 °C (none at 0). The temperature the climate gives for now, half way and at harvest (its growing months)
    /// must stay 2 °C clear of both limits, and average 8 °C or more. A greenhouse (roomed farmland) is 5 °C warmer.
    /// </summary>
    public static bool Fits(BlockCrop crop, BlockPos pos, IWorldAccessor world)
    {
        if (crop?.CropProps == null) return false;
        try
        {
            double now = world.Calendar.TotalDays;
            double grow = crop.CropProps.TotalGrowthMonths * world.Calendar.DaysPerMonth;
            float bonus = world.BlockAccessor.GetBlockEntity(pos) is BlockEntityFarmland fl && fl.Roomness > 0 ? 5 : 0;
            float min = float.MaxValue, max = float.MinValue, sum = 0;
            foreach (double d in new[] { 0, grow / 2, grow })
            {
                float t = world.BlockAccessor.GetClimateAt(pos, EnumGetClimateMode.ForSuppliedDate_TemperatureOnly, now + d).Temperature + bonus;
                min = Math.Min(min, t); max = Math.Max(max, t); sum += t;
            }
            return min >= crop.CropProps.ColdDamageBelow + 2 && max <= crop.CropProps.HeatDamageAbove - 2 && sum / 3 >= 8;
        }
        catch { return true; } // climate unreadable: sow as before
    }

    public static BlockCrop CropOf(ItemStack seed, IWorldAccessor world) =>
        seed?.Collectible.Variant?["type"] is string type ? world.GetBlock(seed.Collectible.CodeWithPath("crop-" + type + "-1")) as BlockCrop : null;
}

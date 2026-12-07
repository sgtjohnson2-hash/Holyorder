using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HolyOrder.Core;
using HolyOrder.Core.Strategy;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// The slow fires, built and lit the way a player does it, on the game's own blocks:
///  - pit kiln: a hole dug, the raw pots set in it, dry grass, sticks and firewood laid on stage by stage, lit;
///  - charcoal pit: a hole dug two deep, a firewood pile at the bottom, a firepit built over it and turned into the pit
///    with one more log, lit, and sealed with earth;
///  - bloomery: ore and charcoal fed in, lit under its chimney, the bloom broken out afterwards.
/// The game's blocks do the burning and decide what comes out. The knight leaves and someone comes back for it.
/// Player-only entry points (hotbar, IPlayer) are replaced by the same inventory moves they make; a few protected
/// fields (build stage, bloomery inventory) are set by reflection because the game only exposes them to players.
/// </summary>
public partial class EntityBehaviorKnightBrain
{
    private int fireStep;
    private BlockPos firePos, breakingPos;
    private float breakTimer;

    private static readonly FieldInfo KilnStageField = typeof(BlockEntityPitKiln).GetField("currentBuildStage", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo KilnSelective = typeof(BlockEntityPitKiln).GetMethod("updateSelectiveElements", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo BloomeryInv = typeof(BlockEntityBloomery).GetField("bloomeryInv", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    private void StartFurnace() { fireStep = 0; firePos = null; breakingPos = null; igniteSeconds = 0; hearthWait = 0; }

    /// <summary>The planned spot of this family nearest to him (the ground cell over a dug spot).</summary>
    private BlockPos SpotOf(string family)
    {
        var spots = Sys.Master.State.StationSpots.Where(kv => StationKind.Family(kv.Key) == family).Select(kv => kv.Value).ToList();
        if (spots.Count == 0) return null;
        var s = spots.OrderBy(v => K.Pos.XYZ.SquareDistanceTo(v.X + 0.5, v.Y, v.Z + 0.5)).First();
        return WorldSense.B(s);
    }

    /// <summary>Break one block with the proper tool. Returns null while working, true when gone, false if he can't.</summary>
    private bool? BreakAt(BlockPos pos, float dt, bool asPlayerBreaks = false)
    {
        var ba = entity.World.BlockAccessor;
        var b = ba.GetBlock(pos);
        if (b.Id == 0 || b.Replaceable >= 6000) { breakingPos = null; return true; }
        if (breakingPos == null || !breakingPos.Equals(pos))
        {
            var want = ToolForBlock(b, pos);
            if (!SwapIntoHand(st => Weapons.ToolOf(st) == want)) return false;
            breakTimer = BreakSeconds(pos);
            if (breakTimer < 0) return false;
            breakingPos = pos.Copy();
        }
        Face(pos.ToVec3d().Add(0.5, 0.5, 0.5));
        K.AnimManager.StartAnimation("hit");
        breakTimer -= dt;
        if (breakTimer > 0) return null;
        if (asPlayerBreaks)
        {
            // The game's own break: the block and whatever it holds drop as items (the bloomery spills its bloom).
            ba.BreakBlock(pos, null);
            var tool = K.RightHandItemSlot;
            if (tool?.Itemstack?.Collectible.Tool != null) { tool.Itemstack.Collectible.DamageItem(entity.World, K, tool, 1); tool.MarkDirty(); }
        }
        else Harvest(pos, b);
        breakingPos = null;
        return true;
    }

    /// <summary>Hold the firestarter to a block until it catches. null = still trying, true = lit, false = can't.</summary>
    private bool? HoldFirestarter(BlockPos pos, float dt, Action lightIt = null)
    {
        var starter = Items.Find(Pack, Firestarter);
        if (starter == null) return false;
        var ign = entity.World.BlockAccessor.GetBlock(pos).GetInterface<IIgnitable>(entity.World, pos);
        if (ign == null) return false;
        igniteSeconds += dt;
        Face(pos.ToVec3d().Add(0.5, 0.3, 0.5));
        K.AnimManager.StartAnimation("hit");
        var st = ign.OnTryIgniteBlock(K, pos, igniteSeconds);
        if (st == EnumIgniteState.IgniteNow)
        {
            starter.Itemstack.Collectible.DamageItem(entity.World, K, starter, 1);
            starter.MarkDirty();
            if (lightIt != null) lightIt();
            else { EnumHandling h = EnumHandling.PassThrough; ign.OnTryIgniteBlockOver(K, pos, igniteSeconds, ref h); }
            igniteSeconds = 0;
            return true;
        }
        if (st is EnumIgniteState.NotIgnitable or EnumIgniteState.NotIgnitablePreventDefault && igniteSeconds > 10) return false;
        return null;
    }

    private void LeaveBurning(WorkRecipe w, BlockPos at, double hours)
    {
        var state = Sys.Master.State;
        string family = StationKind.Family(w.Option.Station ?? "");
        string spotKey = state.StationSpots.Where(kv => StationKind.Family(kv.Key) == family)
            .OrderBy(kv => K.Pos.XYZ.SquareDistanceTo(kv.Value.X, kv.Value.Y, kv.Value.Z)).Select(kv => kv.Key).FirstOrDefault() ?? family;
        double now = entity.World.Calendar.TotalDays;
        // No outputs are recorded: whoever collects takes what the game's block actually made.
        state.Processes.Add(new TimedProcess { RecipeId = w.Option.Id, Station = spotKey, Pos = WorldSense.B3(at), StartDays = now, ReadyDays = now + hours / 24.0, Times = workTimes });
        if (Cfg.DebugChat) Sys.Say(K, $"The {family} is lit; ready in about {hours:0.#} h.");
    }

    private static bool SoundPit(IBlockAccessor ba, BlockPos pos)
    {
        foreach (var face in BlockFacing.HORIZONTALS.Append(BlockFacing.DOWN))
        {
            var n = pos.AddCopy(face);
            var b = ba.GetBlock(n);
            if (b.Id == 0 || b.Replaceable >= 5000 || b.IsLiquid() || !b.SideSolid[face.Opposite.Index] || b.CombustibleProps != null) return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ pit kiln

    /// <summary>Returns true when the kiln is lit and left (or the work failed).</summary>
    private bool PitKiln(WorkRecipe w, float dt)
    {
        var world = entity.World; var ba = world.BlockAccessor;
        var raw = w.Option.Inputs.First(i => !i.IsTool);
        switch (fireStep)
        {
            case 0:
            {
                var spot = SpotOf(StationKind.Kiln);
                if (spot == null) { Fail("no kiln spot"); return true; }
                firePos = spot.DownCopy();
                if (!Reached(WorldSense.V(firePos.ToVec3d().Add(0.5, 1, 0.5)), 3)) { MoveTo(WorldSense.V(firePos.ToVec3d().Add(0.5, 1, 0.5)), Cfg.WalkSpeed, 2); return false; }
                StopMoving();
                var here = ba.GetBlock(firePos);
                if (here is BlockPitkiln || ba.GetBlockEntity(firePos) is BlockEntityGroundStorage) { Fail("the kiln is in use"); return true; }
                // Dig the pit (one block into the ground; the spoil is kept).
                var dug = BreakAt(firePos, dt);
                if (dug == null) return false;
                if (dug == false) { Fail("no shovel for the kiln pit"); return true; }
                if (!SoundPit(ba, firePos) || ba.GetBlock(firePos.UpCopy()).Replaceable < 6000) { Fail("the kiln pit isn't sound"); return true; }
                fireStep = 1;
                return false;
            }
            case 1:
            {
                // Set the raw ware in the pit, as ground storage.
                var src = Items.Find(Pack, raw.MatchKey);
                if (src == null) { Fail("no raw ware"); return true; }
                var gsBlock = world.GetBlock(new AssetLocation("groundstorage"));
                ba.SetBlock(gsBlock.Id, firePos);
                if (ba.GetBlockEntity(firePos) is not BlockEntityGroundStorage gs) { Fail("ground storage"); return true; }
                gs.DetermineStorageProperties(src);
                var props = gs.StorageProps;
                if (props == null) { ba.SetBlock(0, firePos); Fail("can't set that down"); return true; }
                if (props.Layout == EnumGroundStorageLayout.Quadrants)
                    for (int i = 0; i < 4; i++) { var s = Items.Find(Pack, raw.MatchKey); if (s == null) break; Move(s, gs.Inventory[i], 1, world); }
                else Move(src, gs.Inventory[0], Math.Max(1, props.MaxFireable), world);
                gs.DetermineStorageProperties(null);
                gs.MarkDirty(true);
                if (!gs.OnTryCreateKiln()) { Fail("that won't fire in a pit kiln"); return true; }
                // Dry grass on top turns it into a pit kiln (the game's first build stage).
                var kilnBlock = world.Blocks.OfType<BlockPitkiln>().FirstOrDefault();
                if (kilnBlock == null) { Fail("no pit kiln"); return true; }
                var prev = gs.Inventory;
                var stacks = Enumerable.Range(0, prev.Count).Select(i => prev[i].Itemstack).ToArray();
                ba.SetBlock(kilnBlock.Id, firePos);
                if (ba.GetBlockEntity(firePos) is not BlockEntityPitKiln pk) { Fail("pit kiln"); return true; }
                for (int i = 0; i < stacks.Length && i < pk.Inventory.Count; i++) pk.Inventory[i].Itemstack = stacks[i];
                pk.DetermineBuildStages();
                pk.DetermineStorageProperties(null);
                fireStep = 2;
                hearthWait = 0;
                return false;
            }
            case 2:
            {
                if (ba.GetBlockEntity(firePos) is not BlockEntityPitKiln pk) { Fail("the kiln is gone"); return true; }
                hearthWait -= dt;
                if (hearthWait > 0) return false;
                hearthWait = Cfg.PlaceSeconds * 2;
                int stage = (int)KilnStageField.GetValue(pk);
                if (pk.IsComplete) { fireStep = 3; return false; }
                var bs = pk.NextBuildStage;
                // Grass, then sticks, then firewood: whichever accepted material he carries.
                foreach (var mat in bs.Materials)
                {
                    var want = mat.ItemStack;
                    if (want == null) continue;
                    var src = Pack.FirstOrDefault(s => !s.Empty && s.Itemstack.Equals(world, want, GlobalConstants.IgnoredStackAttributes) && s.StackSize >= want.StackSize);
                    if (src == null) continue;
                    int toMove = want.StackSize;
                    for (int j = 4; j < pk.Inventory.Count && toMove > 0; j++) toMove -= src.TryPutInto(world, pk.Inventory[j], toMove);
                    src.MarkDirty();
                    KilnStageField.SetValue(pk, stage + 1);
                    KilnSelective?.Invoke(pk, null);
                    pk.MarkMeshesDirty();
                    pk.MarkDirty(true);
                    Face(firePos.ToVec3d().Add(0.5, 0.5, 0.5));
                    K.AnimManager.StartAnimation("hit");
                    return false;
                }
                Fail("missing " + (bs.Materials.FirstOrDefault()?.ItemStack?.Collectible.Code.ToString() ?? "kiln fuel"));
                return true;
            }
            case 3:
            {
                if (ba.GetBlockEntity(firePos) is not BlockEntityPitKiln pk) { Fail("the kiln is gone"); return true; }
                var lit = HoldFirestarter(firePos, dt, () => pk.TryIgnite(null));
                if (lit == null) return false;
                if (lit == false) { Fail("can't light the kiln"); return true; }
                LeaveBurning(w, firePos, pk.BurnTimeHours);
                return true;
            }
        }
        return true;
    }

    // ------------------------------------------------------------------ charcoal pit

    private bool CharcoalPit(WorkRecipe w, float dt)
    {
        var world = entity.World; var ba = world.BlockAccessor;
        var spot = firePos ??= SpotOf(StationKind.Charcoal);
        if (spot == null) { Fail("no charcoal spot"); return true; }
        var pile = spot.DownCopy(2);
        var top = spot.DownCopy();
        switch (fireStep)
        {
            case 0:
            {
                if (!Reached(WorldSense.V(spot.ToVec3d().Add(0.5, 0, 0.5)), 3)) { MoveTo(WorldSense.V(spot.ToVec3d().Add(0.5, 0, 0.5)), Cfg.WalkSpeed, 2); return false; }
                StopMoving();
                if (ba.GetBlockEntity(top) is BlockEntityCharcoalPit) { Fail("the charcoal pit is burning"); return true; }
                // Dig two deep; whatever charcoal is still lying there is gathered first.
                foreach (var p in new[] { top, pile })
                {
                    var r = BreakAt(p, dt);
                    if (r == null) return false;
                    if (r == false) { Fail("no shovel for the charcoal pit"); return true; }
                }
                if (!SoundPit(ba, pile)) { Fail("the charcoal pit isn't sound"); return true; }
                fireStep = 1;
                return false;
            }
            case 1:
            {
                // The firewood pile, as much as one pile holds.
                var wood = Items.Find(Pack, "game:firewood");
                if (wood == null) { Fail("no firewood"); return true; }
                var gsBlock = world.GetBlock(new AssetLocation("groundstorage"));
                ba.SetBlock(gsBlock.Id, pile);
                if (ba.GetBlockEntity(pile) is not BlockEntityGroundStorage gs) { Fail("ground storage"); return true; }
                gs.DetermineStorageProperties(wood);
                int cap = gs.StorageProps?.StackingCapacity ?? 32;
                int keep = 5; // four for the firepit, one to turn it into the pit
                int put = Math.Min(cap, Items.Count(Pack, "game:firewood") - keep);
                if (put <= 0) { ba.SetBlock(0, pile); Fail("not enough firewood"); return true; }
                while (put > 0 && Items.Find(Pack, "game:firewood") is ItemSlot s)
                {
                    int before = gs.Inventory[0].StackSize;
                    Move(s, gs.Inventory[0], put, world);
                    int moved = gs.Inventory[0].StackSize - before;
                    if (moved <= 0) break;
                    put -= moved;
                }
                gs.DetermineStorageProperties(null);
                gs.MarkDirty(true);
                fireStep = 2;
                hearthWait = 0;
                return false;
            }
            case 2:
            {
                // A firepit built over the pile, then one more log turns it into the charcoal pit (the game's own rule).
                hearthWait -= dt;
                if (hearthWait > 0) return false;
                hearthWait = Cfg.PlaceSeconds;
                var here = ba.GetBlock(top);
                if (here is BlockFirepit fp && fp.Stage >= 4)
                {
                    var wood = Items.Find(Pack, "game:firewood");
                    var pitBlock = world.GetBlock(new AssetLocation("charcoalpit"));
                    if (wood == null || pitBlock == null || !BlockFirepit.IsFirewoodPile(world, pile)) { Fail("can't make the charcoal pit"); return true; }
                    wood.TakeOut(1); wood.MarkDirty();
                    ba.SetBlock(pitBlock.Id, top);
                    (ba.GetBlockEntity(top) as BlockEntityCharcoalPit)?.Init(null);
                    fireStep = 3;
                    return false;
                }
                if (LayFirepit(top, Pack.ToList()) == null) { Fail("no grass or wood for the firepit"); return true; }
                Face(top.ToVec3d().Add(0.5, 0.5, 0.5));
                K.AnimManager.StartAnimation("hit");
                return false;
            }
            case 3:
            {
                var lit = HoldFirestarter(top, dt);
                if (lit == null) return false;
                if (lit == false) { Fail("can't light the charcoal pit"); return true; }
                fireStep = 4;
                return false;
            }
            case 4:
                // Seal it: earth over the top, from the spoil in his pack.
                if (!PlaceFromPack(spot)) { Fail("nothing to seal the pit with"); return true; }
                LeaveBurning(w, top, 18.5);
                return true;
        }
        return true;
    }

    // ------------------------------------------------------------------ bloomery

    private bool Bloomery(WorkRecipe w, float dt)
    {
        var world = entity.World; var ba = world.BlockAccessor;
        if (stationPos == null || ba.GetBlockEntity(stationPos) is not BlockEntityBloomery be) { Fail("no bloomery"); return true; }
        if (!ba.GetBlock(stationPos.UpCopy()).Code.Path.Contains("bloomerychimney"))
        {
            // The chimney goes on top before it will light.
            var ch = Items.Find(Pack, "game:bloomerychimney*");
            if (ch == null) { Fail("no bloomery chimney"); return true; }
            var chimney = ch.TakeOut(1); ch.MarkDirty();
            ba.SetBlock(chimney.Block.Id, stationPos.UpCopy());
            return false;
        }
        var inv = BloomeryInv?.GetValue(be) as InventoryGeneric;
        if (inv == null) { Fail("bloomery"); return true; }
        var fuelSlot = inv[0]; var oreSlot = inv[1]; var outSlot = inv[2];
        switch (fireStep)
        {
            case 0:
            {
                if (be.IsBurning) { Fail("the bloomery is burning"); return true; }
                if (!outSlot.Empty) { Fail("the bloom is still in it"); return true; }
                var ore = w.Option.Inputs.First(i => !i.IsTool && !i.MatchKey.Contains("charcoal"));
                foreach (var src in Pack.Where(s => !s.Empty && Items.Matches(s.Itemstack, ore.MatchKey)).ToList())
                    if (be.CanAdd(src.Itemstack, 1)) Move(src, oreSlot, Math.Min(src.StackSize, ore.Quantity * workTimes), world);
                foreach (var src in Pack.Where(s => !s.Empty && Items.Matches(s.Itemstack, "game:charcoal")).ToList())
                {
                    int need = (int)Math.Ceiling(oreSlot.StackSize / 2.0) - fuelSlot.StackSize;
                    if (need > 0 && be.CanAdd(src.Itemstack, 1)) Move(src, fuelSlot, need, world);
                }
                be.MarkDirty(true);
                if (!be.CanIgnite()) { Fail("ore and charcoal don't balance"); return true; }
                fireStep = 1;
                return false;
            }
            case 1:
            {
                var lit = HoldFirestarter(stationPos, dt);
                if (lit == null) return false;
                if (lit == false || !be.IsBurning) { Fail("can't light the bloomery"); return true; }
                LeaveBurning(w, stationPos, 10.5);
                return true;
            }
        }
        return true;
    }

    // ------------------------------------------------------------------ collecting what the fire made

    /// <summary>
    /// Takes what a real kiln, charcoal pit or bloomery produced. Returns null while working, true when done,
    /// false if it isn't finished yet.
    /// </summary>
    private bool? CollectFromFire(TimedProcess proc, float dt)
    {
        var world = entity.World; var ba = world.BlockAccessor;
        var pos = WorldSense.B(proc.Pos);
        string family = StationKind.Family(proc.Station);
        if (family == StationKind.Barrel) return CollectFromBarrel(proc);
        if (family == StationKind.Kiln)
        {
            if (ba.GetBlockEntity(pos) is BlockEntityPitKiln) return false; // still burning (or never lit)
            if (ba.GetBlockEntity(pos) is BlockEntityGroundStorage gs)
            {
                foreach (var slot in Items.Slots(gs.Inventory).Where(s => !s.Empty)) { GiveOrDrop(slot.TakeOutWhole()); slot.MarkDirty(); }
                ba.SetBlock(0, pos);
            }
            return true;
        }
        if (family == StationKind.Charcoal)
        {
            if (ba.GetBlockEntity(pos) is BlockEntityCharcoalPit) return false;
            // Uncover and dig out the charcoal piles (the cover first, then down the column).
            var cover = pos.UpCopy();
            foreach (var p in new[] { cover, pos, pos.DownCopy() })
            {
                var b = ba.GetBlock(p);
                if (b.Id == 0) continue;
                if (p.Equals(cover) || b.Code.Path.StartsWith("charcoalpile"))
                {
                    var r = BreakAt(p, dt);
                    if (r == null) return null;
                    if (r == false) return true;
                }
            }
            PickUpNearby(3);
            return true;
        }
        if (family == StationKind.Bloomery)
        {
            if (ba.GetBlockEntity(pos) is not BlockEntityBloomery be) return true;
            if (be.IsBurning) return false;
            // The bloom is broken out: break the bloomery and set it back up.
            var block = ba.GetBlock(pos);
            var chimney = ba.GetBlock(pos.UpCopy());
            var r = BreakAt(pos, dt, asPlayerBreaks: true);
            if (r == null) return null;
            PickUpNearby(3);
            var bl = Items.Find(Pack, block.Code.ToString());
            if (bl != null) { bl.TakeOut(1); bl.MarkDirty(); ba.SetBlock(block.Id, pos); }
            var ch = Items.Find(Pack, chimney.Code?.ToString() ?? "game:bloomerychimney*");
            if (bl != null && ch != null && chimney.Code?.Path.Contains("bloomerychimney") == true) { ch.TakeOut(1); ch.MarkDirty(); ba.SetBlock(chimney.Id, pos.UpCopy()); }
            return true;
        }
        return true;
    }
}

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
/// Workshops, animals, riding, fishing and boats. Same rule as the rest of the brain: every item that goes in is
/// taken from the Order's own stores, every item that comes out is what the game's recipe gives, and every action
/// takes time. Where a game mechanic only works for a player (clay and smithing mini-games, the pit kiln's
/// lighting, boat stage clicks), the knight pays the same inputs and spends the labour time instead; the README
/// lists each of these.
/// </summary>
public partial class EntityBehaviorKnightBrain
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    // ------------------------------------------------------------------ mounts

    private float rideTimer;
    private int mountTries;
    private Vec3d lastMountPos;
    private int speedUps;

    /// <summary>Sitting on a living mount (not a boat).</summary>
    private bool Riding => K.MountedOn?.Entity?.GetBehavior<EntityBehaviorRideable>() != null;
    private bool InBoat => K.MountedOn?.Entity is EntityBoat;

    /// <summary>
    /// Get on the assigned horse for mounted orders, get off it for work on foot. Returns false while
    /// the knight is still walking to his horse.
    /// </summary>
    private bool PrepareMount()
    {
        bool wantRide = Order.Mounted && Order.Kind is OrderKind.MoveTo or OrderKind.Patrol or OrderKind.Explore or OrderKind.Fight or OrderKind.Scout;
        if (!wantRide)
        {
            if (Riding && Order.Kind != OrderKind.Tend) { RideStop(); K.TryUnmount(); }
            return true;
        }
        if (K.MountedOn != null || mountTries > 3) return true;
        if (Master.MountOf(K.EntityId) is not long mid || entity.World.GetEntityById(mid) is not EntityAgent mount || !mount.Alive) return true;
        double d = K.Pos.XYZ.DistanceTo(mount.Pos.XYZ);
        if (d > (Order.Kind == OrderKind.Fight ? 12 : 40)) return true; // the horse is too far: go on foot rather than fetch it
        if (d > 2.5) { MoveTo(WorldSense.V(mount.Pos), Cfg.WalkSpeed, 1.5f); return false; }
        StopMoving();
        mountTries++;
        if (!MountOn(mount)) return true;
        speedUps = 0;
        return true;
    }

    private bool MountOn(Entity mount)
    {
        var bh = mount.GetBehavior<EntityBehaviorSeatable>();
        if (bh?.Seats == null) return false;
        var seat = bh.Seats.FirstOrDefault(s => s.Passenger == null && s.Config?.Controllable == true) ?? bh.Seats.FirstOrDefault(s => s.Passenger == null);
        return seat != null && K.TryMount(seat);
    }

    /// <summary>
    /// Ride towards a point: the gait is chosen by distance (the game lets only the client change gait, so the
    /// knight does what the client would), and turning goes through the seat controls like a player's A/D keys.
    /// </summary>
    private void RideTo(Vec3d target, float stopDist)
    {
        var seat = K.MountedOn;
        var mount = seat?.Entity;
        var rb = mount?.GetBehavior<EntityBehaviorRideable>();
        var gait = mount?.GetBehavior<EntityBehaviorGait>();
        if (seat == null || rb == null || gait == null) return;
        moving = true;
        moveTarget = target;
        double dx = target.X - mount.Pos.X, dz = target.Z - mount.Pos.Z;
        double dist = Math.Sqrt(dx * dx + dz * dz);
        if (dist < stopDist) { RideStop(); moving = false; return; }

        Steer(seat.Controls, mount, Math.Atan2(dx, dz));
        seat.Controls.Forward = true;

        rideTimer -= 0.05f;
        if (rideTimer > 0) return;
        rideTimer = 1.5f;
        // walk when close, canter or gallop when far (horse stamina is the game's business)
        int wanted = dist > 30 ? 3 : dist > 12 ? 2 : 1;
        if (gait.IsIdle) { rb.SpeedUp(false); speedUps = 1; }
        else if (speedUps < wanted) { rb.SpeedUp(false); speedUps++; }
        else if (speedUps > wanted) { rb.SlowDown(); speedUps--; }
    }

    private void RideStop()
    {
        var seat = K.MountedOn;
        var mount = seat?.Entity;
        if (seat == null || mount == null) return;
        seat.Controls.Forward = seat.Controls.Left = seat.Controls.Right = false;
        mount.GetBehavior<EntityBehaviorGait>()?.SetIdle();
        speedUps = 0;
    }

    /// <summary>
    /// Turn left or right towards a heading. Uses the direction of actual travel when moving (so a model whose
    /// yaw is offset from its travel direction still steers right), else the yaw.
    /// </summary>
    private void Steer(EntityControls c, Entity vehicle, double wantHeading)
    {
        double heading = vehicle.Pos.Yaw;
        if (lastMountPos != null)
        {
            double mx = vehicle.Pos.X - lastMountPos.X, mz = vehicle.Pos.Z - lastMountPos.Z;
            if (mx * mx + mz * mz > 0.0004) heading = Math.Atan2(mx, mz);
        }
        lastMountPos = vehicle.Pos.XYZ;
        double diff = GameMath.AngleRadDistance((float)heading, (float)wantHeading);
        c.Left = diff > 0.12;   // left increases yaw in the rideable/boat code
        c.Right = diff < -0.12;
    }

    // ------------------------------------------------------------------ workshops

    private WorkRecipe work;
    private int workTimes;
    private BlockPos stationPos;
    private readonly List<ItemStack> consumed = new();

    private HashSet<string> LiquidCodes => Sys.Recipes.Liquids;
    private Dictionary<string, int> Cellar => Master.State.Cellar;
    private IEnumerable<ItemSlot> Pack => Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry);

    private bool IsLiquid(string key) => LiquidCodes.Contains(key) || LiquidCodes.Any(l => Glob.Match(key, l));

    private void WorkCraft(WorkRecipe w, float dt)
    {
        var o = w.Option;
        switch (phase)
        {
            case 0:
                work = w;
                workTimes = Math.Max(1, Math.Min(Order.Quantity, o.MaxBatch));
                if (ChestInv == null) { phase = 1; return; }
                // Food kept in the cellar chest (the stores go there first since 0.8.140): the cook goes down for it before
                // the main chest (testkit08168: "Craft (Cook): nothing to cook" x7, the raw meat in the cellar).
                if (!cellarDone && Sys.CellarChestFor(K) is BlockPos cel && Items.ContainerAt(entity.World, cel) is IInventory cellarInv
                    && o.Inputs.Any(i => !i.IsTool && !IsLiquid(i.MatchKey) && Items.Count(Pack, i.MatchKey) < i.Quantity * workTimes && Items.Count(Items.Slots(cellarInv), i.MatchKey) > 0))
                {
                    var cc = cel.ToVec3d().Add(0.5, 0, 0.5);
                    if (cellarSince == 0) cellarSince = entity.World.ElapsedMilliseconds;
                    if (entity.World.ElapsedMilliseconds - cellarSince > 60_000) { cellarDone = true; return; }
                    if (K.Pos.XYZ.SquareDistanceTo(cc) > 4.5 * 4.5 && !NearEnough(cc)) { MoveTo(WorldSense.V(cc), Cfg.WalkSpeed, 3.5f); return; }
                    StopMoving(); Face(cc);
                    foreach (var ing in o.Inputs.Where(i => !i.IsTool && !IsLiquid(i.MatchKey)))
                    {
                        int need = ing.Quantity * workTimes - Items.Count(Pack, ing.MatchKey);
                        if (need <= 0) continue;
                        foreach (var st in Items.Take(Items.Slots(cellarInv), ing.MatchKey, need))
                        {
                            var left = Items.Give(Pack, st, entity.World);
                            if (left != null) { Items.Give(Items.Slots(cellarInv), left, entity.World); break; }
                        }
                    }
                    cellarDone = true;
                    return;
                }
                AtChest(() =>
                {
                    // Take the inputs (and tools) to the workshop.
                    foreach (var ing in o.Inputs.Where(i => !IsLiquid(i.MatchKey)))
                    {
                        int need = (ing.IsTool ? 1 : ing.Quantity * workTimes) - Items.Count(Pack, ing.MatchKey);
                        if (need <= 0) continue;
                        foreach (var st in Items.Take(Items.Slots(ChestInv), ing.MatchKey, need))
                        {
                            var left = Items.Give(Pack, st, entity.World);
                            if (left != null) { Items.Give(Items.Slots(ChestInv), left, entity.World); break; }
                        }
                    }
                    // A cook also takes crocks, fat or beeswax to seal them, and bowls, to serve the pot into.
                    if (o.Method == "meal") Items.TakeVessels(Items.Slots(ChestInv), Pack, workTimes, entity.World);
                    phase = 1;
                });
                return;
            case 1:
                // To a free cell with a floor beside the station, not into the station's own block (testkit08172: the cook
                // "Craft (Cook): no path" x6, sent at the firepit block itself; the game's route search won't end in it).
                if (Order.Target is V3 t && !Reached(t, 3.5))
                {
                    if (standFor == null || !standFor.Equals(t)) { standFor = t; standAt = Sys.Sense.DryStandNear(new BlockPos((int)Math.Floor(t.X), (int)Math.Floor(t.Y), (int)Math.Floor(t.Z), 0)); }
                    MoveTo(standAt != null ? WorldSense.V(standAt.ToVec3d().Add(0.5, 0, 0.5)) : t, Cfg.WalkSpeed, 2);
                    return;
                }
                StopMoving();
                phase = 2;
                return;
            case 2:
            {
                string station = o.Station;
                stationPos = null;
                if (station != null && Cfg.Stations.TryGetValue(StationKind.Family(station), out var sc) && sc.Block != null)
                {
                    stationPos = FindBlockNear(K.Pos.AsBlockPos, 8, b => Glob.Match(sc.Block, b.Code.ToString()) && !(b is BlockFirepit fpc && fpc.Stage < 5));
                    if (stationPos == null) { Fail("no " + station); return; }
                }
                if (o.Method == "ship")
                {
                    StartShip();
                    phase = 12;
                    return;
                }
                if (o.Method == "quern")
                {
                    quernWork = 0;
                    phase = 11;
                    return;
                }
                if (o.Method == "barrel")
                {
                    StartBarrel();
                    phase = 10;
                    return;
                }
                if (o.Method == "smith" && Sys.Recipes.SmithById.ContainsKey(o.Id))
                {
                    StartSmithy();
                    phase = 9;
                    return;
                }
                if (o.Method is "kiln" or "charcoal" or "bloomery")
                {
                    // Built and lit at the real pit or furnace; the game's block burns it; someone collects later.
                    StartFurnace();
                    phase = 8;
                    return;
                }
                if (o.Method is "roast" or "foundry" or "meal" or "oven")
                {
                    // Done at the real firepit: the game's hearth cooks and melts, the knight feeds it, lights it, pours.
                    StartHearth();
                    phase = 7;
                    return;
                }
                if (Sys.Recipes.ClayById.ContainsKey(o.Id))
                {
                    // Clay is shaped by hand on a clay form beside him, voxel by voxel; the clay comes out of his pack as he presses it on.
                    clayMade = 0;
                    phase = 6;
                    return;
                }
                // Check everything is there before taking anything.
                foreach (var ing in o.Inputs)
                {
                    int need = ing.IsTool ? 1 : ing.Quantity * workTimes;
                    int have = IsLiquid(ing.MatchKey) ? Cellar.Where(kv => Glob.Match(ing.MatchKey, kv.Key)).Sum(kv => kv.Value) : Items.Count(Pack, ing.MatchKey);
                    if (have < need) { Fail("missing " + ing.MatchKey); return; }
                }
                consumed.Clear();
                foreach (var ing in o.Inputs)
                {
                    if (ing.IsTool)
                    {
                        var ts = Items.Find(Pack, ing.MatchKey);
                        if (ts?.Itemstack?.Collectible.Durability > 1) { ts.Itemstack.Collectible.DamageItem(entity.World, K, ts, 1); ts.MarkDirty(); }
                        continue;
                    }
                    int need = ing.Quantity * workTimes;
                    if (IsLiquid(ing.MatchKey)) { Fail("liquids are only worked in a barrel"); return; }
                    consumed.AddRange(Items.Take(Pack, ing.MatchKey, need));
                }
                timer = (float)Math.Max(3, o.LabourSeconds * workTimes);
                Face(stationPos?.ToVec3d().Add(0.5, 0.5, 0.5) ?? K.Pos.XYZ.AheadCopy(1, 0, K.Pos.Yaw));
                phase = 3;
                return;
            }
            case 12:
                if (Shipwright(w, dt) && !Finished) phase = 4;
                return;
            case 11:
                StopMoving();
                if (Quern(w, dt) && !Finished) phase = 4;
                return;
            case 10:
                if (Barrel(w, dt) && !Finished) phase = 4;
                return;
            case 9:
                StopMoving();
                if (Smith(w, dt) && !Finished) phase = 4;
                return;
            case 8:
            {
                bool done = o.Method switch { "kiln" => PitKiln(w, dt), "charcoal" => CharcoalPit(w, dt), _ => Bloomery(w, dt) };
                if (done && !Finished) phase = 4;
                return;
            }
            case 7:
                StopMoving();
                if (o.Method switch { "roast" => Roast(w, dt), "meal" => Pot(w, dt), "oven" => Oven(w, dt), _ => Cast(w, dt) }) { if (!Finished) phase = 4; }
                return;
            case 6:
                StopMoving();
                if (!ClayForm(Sys.Recipes.ClayById[o.Id], dt, out var shaped)) return;
                Deliver(new[] { shaped });
                if (++clayMade >= workTimes) phase = 4;
                return;
            case 3:
                timer -= dt;
                if ((int)(timer * 2) % 3 == 0) K.AnimManager.StartAnimation("hit");
                if (timer > 0) return;
                Finish(w);
                return;
            default:
                if (Pack.Any(s => !s.Empty && !Weapons.IsWeapon(s.Itemstack) && s.Itemstack.Collectible.Tool == null) && ChestInv != null)
                    StoreAndDone();
                else Done();
                return;
        }
    }

    private int clayMade;
    private V3? standFor; private BlockPos standAt;

    private void Finish(WorkRecipe w)
    {
        var o = w.Option;
        var outputs = new List<ItemStack>();
        for (int i = 0; i < workTimes; i++) outputs.AddRange(w.Outputs.Select(s => s.Clone()));
        if (o.WaitHours > 0)
        {
            // Left to fire / soak / burn; someone collects it later.
            var state = Master.State;
            string spotKey = state.StationSpots.Where(kv => StationKind.Family(kv.Key) == StationKind.Family(o.Station ?? ""))
                .OrderBy(kv => K.Pos.XYZ.SquareDistanceTo(kv.Value.X, kv.Value.Y, kv.Value.Z)).Select(kv => kv.Key).FirstOrDefault() ?? o.Station ?? "";
            var spot = state.StationSpots.TryGetValue(spotKey, out var sp) ? sp : WorldSense.B3(K.Pos.AsBlockPos);
            double now = entity.World.Calendar.TotalDays;
            state.Processes.Add(new TimedProcess
            {
                RecipeId = o.Id, Station = spotKey, Pos = spot, StartDays = now, ReadyDays = now + o.WaitHours / 24.0, Times = workTimes,
                Outputs = outputs.Select(Store).ToList()
            });
            Sys.Debug(K, $"Left {o.OutputKey} at the {spotKey}; ready in {o.WaitHours:0.#} h.");
        }
        else Deliver(outputs);
        phase = 4;
    }

    private void Deliver(IEnumerable<ItemStack> outputs)
    {
        foreach (var st in outputs)
        {
            string key = Items.Key(st);
            if (LiquidCodes.Contains(key)) continue; // liquids only live in barrels now
            else GiveOrDrop(st);
        }
    }

    private static StoredStack Store(ItemStack s) => new()
    {
        Code = s.Collectible.Code.ToString(), Quantity = s.StackSize, IsBlock = s.Class == EnumItemClass.Block,
        Attributes = Convert.ToBase64String(s.ToBytes())
    };

    private ItemStack Restore(StoredStack s)
    {
        try
        {
            if (s.Attributes != null)
            {
                var st = new ItemStack(Convert.FromBase64String(s.Attributes));
                if (st.ResolveBlockOrItem(entity.World)) return st;
            }
        }
        catch (Exception) { /* fall back to the code */ }
        CollectibleObject c = s.IsBlock ? entity.World.GetBlock(new AssetLocation(s.Code)) : entity.World.GetItem(new AssetLocation(s.Code));
        return c == null ? null : new ItemStack(c, s.Quantity);
    }

    /// <summary>Fetch what a finished process made (fired pots, leather, charcoal, bloom) and bring it home.</summary>
    private void Collect(float dt)
    {
        if (Order.ResourceKind == "tithe") { CollectTithe(); return; }
        var proc = Master.State.Processes.FirstOrDefault(p => p.Id == Order.RecipeId);
        if (phase == 0)
        {
            if (proc == null || proc.Collected) { Done(); return; }
            if (proc.ReadyDays > entity.World.Calendar.TotalDays) { Fail("not ready"); return; }
            var at = proc.Pos.Center;
            if (!Reached(at, 3)) { MoveTo(at, Cfg.WalkSpeed, 2); return; }
            StopMoving();
            K.AnimManager.StartAnimation("hit");
            if (proc.Outputs.Count == 0)
            {
                // A real fire: take what the game's kiln, pit or bloomery made, once it has finished.
                var r = CollectFromFire(proc, dt);
                if (r == null) return;
                if (r == false) { proc.ReadyDays = entity.World.Calendar.TotalDays + 2 / 24.0; Fail("not finished yet"); return; }
            }
            else Deliver(proc.Outputs.Select(Restore).Where(s => s != null)); // older saves: what was recorded then
            proc.Collected = true;
            phase = 1;
            return;
        }
        if (ChestInv == null) { Done(); return; }
        StoreAndDone();
    }

    /// <summary>Empty the tithe chest into his pack (as far as it holds), then into the stores.</summary>
    private void CollectTithe()
    {
        if (phase == 0)
        {
            if (Order.Target is not V3 at) { Done(); return; }
            if (!Reached(at, 3)) { MoveTo(at, Cfg.WalkSpeed, 2); return; }
            StopMoving();
            var inv = Items.ContainerAt(entity.World, new BlockPos((int)Math.Floor(at.X), (int)Math.Floor(at.Y), (int)Math.Floor(at.Z), 0));
            if (inv == null) { Fail("no tithe chest"); return; }
            K.AnimManager.StartAnimation("hit");
            // Coin laid out for depositors to collect stays where it is (Order.Quantity pennies of the Order's silver).
            int leave = Order.Quantity;
            string penny = Master?.MoneySettings.SilverCoin;
            foreach (var s in Items.Slots(inv).Where(s => !s.Empty))
            {
                if (leave > 0 && penny != null && HolyOrder.Core.Knowledge.Glob.Match(penny, Items.Key(s.Itemstack)))
                {
                    int keep = Math.Min(leave, s.StackSize);
                    leave -= keep;
                    if (keep == s.StackSize) continue;
                    var part = s.TakeOut(s.StackSize - keep);
                    var rest = Items.Give(Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry), part, entity.World);
                    if (rest != null) { s.Itemstack.StackSize += rest.StackSize; }
                    s.MarkDirty();
                    continue;
                }
                var left = Items.Give(Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry), s.Itemstack, entity.World);
                s.Itemstack = left;
                s.MarkDirty();
            }
            phase = 1;
            return;
        }
        if (ChestInv == null) { Done(); return; }
        StoreAndDone();
    }

    private BlockPos FindBlockNear(BlockPos around, int r, System.Func<Block, bool> match)
    {
        var ba = entity.World.BlockAccessor;
        BlockPos best = null;
        double bestD = double.MaxValue;
        var p = new BlockPos(around.dimension);
        for (int dx = -r; dx <= r; dx++)
            for (int dy = -2; dy <= 2; dy++)
                for (int dz = -r; dz <= r; dz++)
                {
                    p.Set(around.X + dx, around.Y + dy, around.Z + dz);
                    var b = ba.GetBlock(p);
                    if (b?.Code == null || !match(b)) continue;
                    double d = dx * dx + dy * dy + dz * dz;
                    if (d < bestD) { bestD = d; best = p.Copy(); }
                }
        return best;
    }

    // ------------------------------------------------------------------ ships

    private float sailTimer;
    private int sailLeg;

    /// <summary>Board the boat; the first knight aboard steers through the waypoints, the others ride along.</summary>
    private void Sail(float dt)
    {
        var boat = Order.BoatId is long id ? entity.World.GetEntityById(id) as EntityBoat : null;
        var route = Order.Waypoints ?? (Order.Target is V3 t0 ? new List<V3> { t0 } : new List<V3>());
        if (boat == null || !boat.Alive || route.Count == 0) { if (InBoat) K.TryUnmount(); Done(); return; }
        if (!InBoat)
        {
            if (phase > 0) { Done(); return; } // fell out or was put ashore
            if (K.Pos.XYZ.DistanceTo(boat.Pos.XYZ) > 2.5) { MoveTo(WorldSense.V(boat.Pos), Cfg.WalkSpeed, 1.5f); return; }
            StopMoving();
            if (!MountOn(boat)) { Fail("no seat"); return; }
            SwapIntoHand(s => s.Collectible.Code.Path.Contains("oar") || s.Collectible.Code.Path.Contains("paddle"));
            phase = 1; sailLeg = 0; sailTimer = 0;
            return;
        }
        var seat = K.MountedOn;
        bool steering = seat.Config?.Controllable == true && boat.GetBehavior<EntityBehaviorSeatable>()?.Controller?.EntityId is long c ? c == K.EntityId : seat.Config?.Controllable == true;
        sailTimer += dt;
        if (!steering)
        {
            // A passenger: get off when the boat has stopped near the end of the route, or after a long while.
            var end = route[^1];
            if ((boat.Pos.XYZ.HorizontalSquareDistanceTo(end.X, end.Z) < 10 * 10 && sailTimer > 20) || sailTimer > 900) { K.TryUnmount(); Done(); }
            return;
        }
        if (sailLeg >= route.Count)
        {
            boat.WatchedAttributes.SetInt("sailPosition", 0);
            seat.Controls.Forward = seat.Controls.Left = seat.Controls.Right = false;
            K.TryUnmount();
            Done();
            return;
        }
        var wp = route[sailLeg];
        double dx = wp.X - boat.Pos.X, dz = wp.Z - boat.Pos.Z, dist = Math.Sqrt(dx * dx + dz * dz);
        if (dist < 6 || sailTimer > 300) { sailLeg++; sailTimer = 0; return; }
        // Full sail in open water, half sail near the mark, furled with the oars in the last stretch.
        int sail = dist > 25 ? 2 : dist > 10 ? 1 : 0;
        if (boat.WatchedAttributes.GetInt("sailPosition") != sail) boat.WatchedAttributes.SetInt("sailPosition", sail);
        seat.Controls.Forward = sail == 0;
        Steer(seat.Controls, boat, Math.Atan2(dx, dz));
        Master.State.Explored[$"{Math.Floor(boat.Pos.X / 64)},{Math.Floor(boat.Pos.Z / 64)}"] = entity.World.Calendar.TotalDays;
    }

    /// <summary>Ride or walk a list of waypoints. What is seen along the way reaches the Grand Master through perception.</summary>
    private void Explore()
    {
        var route = Order.Waypoints ?? new List<V3>();
        if (waypointIndex >= route.Count) { RideStop(); Done(); return; }
        var wp = route[waypointIndex];
        if (Reached(wp, 4)) { waypointIndex++; return; }
        MoveTo(wp, Cfg.WalkSpeed * 1.2f, 3);
    }

    // ------------------------------------------------------------------ fishing

    private long bobberId;
    private static readonly FieldInfo BobberStateField = typeof(EntityBobber).GetField("bobberState", AnyInstance);

    private void Fish(float dt)
    {
        var eq = Cfg.Equipment;
        int want = Math.Max(4, Order.Quantity);
        switch (phase)
        {
            case 0:
            {
                bool hasRod = eq.FishingRodPatterns.Any(p => Items.Find(Items.Slots(K.KnightInv.Inventory), p) != null);
                bool hasBait = eq.BaitPatterns.Any(p => Items.Find(Pack, p) != null);
                if (hasRod && hasBait) { phase = 1; return; }
                if (ChestInv == null) { Fail("no rod or bait"); return; }
                AtChest(() =>
                {
                    if (!hasRod)
                        foreach (var p in eq.FishingRodPatterns)
                        {
                            var got = Items.Take(Items.Slots(ChestInv), p, 1);
                            if (got.Count > 0) { GiveOrDrop(got[0]); break; }
                        }
                    if (!hasBait)
                        foreach (var p in eq.BaitPatterns)
                            foreach (var st in Items.Take(Items.Slots(ChestInv), p, 8)) GiveOrDrop(st);
                    phase = 1;
                });
                return;
            }
            case 1:
                if (Order.Target is V3 t && !Reached(t, 4)) { MoveTo(t, Cfg.WalkSpeed, 3); return; }
                StopMoving();
                phase = 2;
                return;
            case 2:
            {
                // Cast: bait on the hook, bobber into the nearest open water.
                if (gathered >= want) { phase = 4; return; }
                if (!SwapIntoHand(s => eq.FishingRodPatterns.Any(p => Items.Matches(s, p)))) { Fail("no rod"); return; }
                var baitSlot = eq.BaitPatterns.Select(p => Items.Find(Pack, p)).FirstOrDefault(s => s != null);
                if (baitSlot == null) { phase = 4; return; }
                var water = FindBlockNear(K.Pos.AsBlockPos, 6, b => b.IsLiquid() && b.LiquidCode == "water");
                if (water == null) { Fail("no water"); return; }
                var rod = K.RightHandItemSlot;
                var bait = baitSlot.TakeOut(1); baitSlot.MarkDirty();
                var type = entity.World.GetEntityType(new AssetLocation("bobber-normal"));
                if (type == null || entity.World.ClassRegistry.CreateEntity(type) is not EntityBobber bob) { Fail("no bobber"); return; }
                var aim = water.ToVec3d().Add(0.5, 1, 0.5);
                Face(aim);
                var from = K.Pos.XYZ.Add(0, K.LocalEyePos.Y, 0);
                var v = (aim - from);
                double len = Math.Max(0.1, v.Length());
                bob.FiredBy = K;
                bob.DropOnImpactChance = 0;
                bob.Pos.SetPosWithDimension(from);
                bob.Pos.Motion.Set(v.X / len * 0.35, 0.15, v.Z / len * 0.35);
                bob.World = entity.World;
                bob.AttachedToEntityId = K.EntityId;
                bob.BaitStack = bait;
                bob.PreInitialize();
                entity.World.SpawnPriorityEntity(bob);
                bobberId = bob.EntityId;
                rod.Itemstack?.Attributes.SetLong("bobberEntityId", bob.EntityId);
                K.AnimManager.StartAnimation("fishingpole-idle");
                timer = 120;
                phase = 3;
                return;
            }
            case 3:
            {
                var bob = entity.World.GetEntityById(bobberId) as EntityBobber;
                timer -= dt;
                PickUpNearby(3);
                if (bob == null) { phase = 2; return; }
                int st = BobberStateField != null ? Convert.ToInt32(BobberStateField.GetValue(bob)) : 0;
                bool bite = bob.caughtFish != null || st == (int)EnumBobberState.NoEntityFishCatch || st == (int)EnumBobberState.JunkCatch;
                if (!bite && timer > 0) return;
                if (bite) { bob.TryCatchFish(K); gathered++; }
                bob.Die(EnumDespawnReason.Removed);
                K.RightHandItemSlot?.Itemstack?.Attributes.RemoveAttribute("bobberEntityId");
                K.AnimManager.StopAnimation("fishingpole-idle");
                timer = 2;
                phase = bite ? 5 : 2;
                return;
            }
            case 5:
                // pick up the catch (it lands at his feet), then cast again
                timer -= dt;
                PickUpNearby(4);
                if (timer <= 0) phase = 2;
                return;
            default:
                K.AnimManager.StopAnimation("fishingpole-idle");
                if (ChestInv == null) { Done(); return; }
                StoreAndDone();
                return;
        }
    }

    // ------------------------------------------------------------------ animals

    private bool ropeAttached;
    private float leadTimer;

    private void Tend(float dt)
    {
        CloseGateBehind();
        var animal = Order.TargetEntityId is long id ? entity.World.GetEntityById(id) as EntityAgent : null;
        var eq = Cfg.Equipment;
        switch (Order.Animal)
        {
            case AnimalTask.Lead: Lead(animal, dt); return;
            case AnimalTask.Feed: Feed(dt); return;
            case AnimalTask.Saddle: Tack(animal, eq.SaddlePatterns.Concat(eq.BridlePatterns).ToList()); return;
            case AnimalTask.SaddleBreak: SaddleBreak(animal, dt); return;
            case AnimalTask.Mount:
                if (animal == null) { Done(); return; }
                if (!Riding && K.Pos.XYZ.DistanceTo(animal.Pos.XYZ) > 2.5) { MoveTo(WorldSense.V(animal.Pos), Cfg.WalkSpeed, 1.5f); return; }
                if (!Riding) MountOn(animal);
                Done();
                return;
            case AnimalTask.Dismount:
                RideStop(); K.TryUnmount(); Done(); return;
            case AnimalTask.Milk: Milk(animal, dt); return;
            case AnimalTask.CollectEggs: CollectEggs(dt); return;
            case AnimalTask.SetTrap: SetTrap(dt); return;
            case AnimalTask.CheckTrap: CheckTrap(dt); return;
            case AnimalTask.Watch: Watch(dt); return;
            default: Done(); return;
        }
    }

    private static bool OwnedBySomeone(Entity e) => e.WatchedAttributes.GetTreeAttribute("ownedby") != null;

    /// <summary>Fetch items matching the patterns from the chest into the pack. Returns false while walking.</summary>
    private bool Fetch(List<string> patterns, int qty, ref bool fetched)
    {
        if (fetched) return true;
        if (patterns.Any(p => Items.Find(Items.Slots(K.KnightInv.Inventory), p) != null) || ChestInv == null) { fetched = true; return true; }
        bool done = false;
        AtChest(() =>
        {
            foreach (var p in patterns)
            {
                var got = Items.Take(Items.Slots(ChestInv), p, qty);
                foreach (var st in got) GiveOrDrop(st);
                if (got.Count > 0) break;
            }
            done = true;
        });
        fetched = done;
        return done;
    }

    private bool fetchedA, fetchedB;

    /// <summary>
    /// Lead an animal on a rope to the paddock, like a player does (the game's rope works for a knight: its ownership
    /// check only applies to players). If the rope won't hold it and it can be ridden, he rides it in. Nothing is
    /// steered without a rope or a rider.
    /// </summary>
    private void Lead(EntityAgent animal, float dt)
    {
        if (animal == null || !animal.Alive) { ReleaseRope(null); Done(); return; }
        if (OwnedBySomeone(animal)) { Fail("someone's animal"); return; }
        string rope = Cfg.Equipment.RopeItem;
        if (phase == 0)
        {
            if (!Fetch(new() { rope }, 1, ref fetchedA)) return;
            if (Items.Find(Items.Slots(K.KnightInv.Inventory), rope) == null) { Fail("no rope"); return; }
            phase = 1;
            return;
        }
        if (phase == 1)
        {
            if (K.Pos.XYZ.DistanceTo(animal.Pos.XYZ) > 2) { MoveTo(WorldSense.V(animal.Pos), Cfg.WalkSpeed, 1.2f); return; }
            StopMoving();
            SwapIntoHand(s => Items.Matches(s, rope));
            ropeAttached = TryRope(animal);
            if (!ropeAttached)
            {
                // No rope will hold it: if it can be ridden (tame, saddled), he rides it in instead.
                if (animal.GetBehavior<EntityBehaviorRideable>() != null && MountOn(animal)) { phase = 3; return; }
                Fail("the rope won't take on that animal");
                return;
            }
            phase = 2;
            return;
        }
        if (phase == 3)
        {
            var pen3 = Order.Target ?? WorldSense.V(K.Pos);
            if (!Riding) { Fail("thrown off"); return; }
            var target = new Vec3d(pen3.X, pen3.Y, pen3.Z);
            if (K.Pos.XYZ.HorizontalSquareDistanceTo(target.X, target.Z) < 3 * 3) { RideStop(); K.TryUnmount(); Done(); return; }
            RideTo(target, 2.5f);
            return;
        }
        var pen = Order.Target ?? WorldSense.V(K.Pos);
        if (Reached(pen, 2) && animal.Pos.XYZ.HorizontalSquareDistanceTo(pen.X, pen.Z) < 4 * 4)
        {
            ReleaseRope(animal);
            Done();
            return;
        }
        if (animal.Pos.XYZ.DistanceTo(K.Pos.XYZ) > 12) { StopMoving(); phase = 1; return; } // it broke away: catch it again
        // Walk slowly so the animal keeps up.
        if (animal.Pos.XYZ.DistanceTo(K.Pos.XYZ) > 5) StopMoving();
        else MoveTo(pen, Cfg.WalkSpeed * 0.7f, 1.5f);
    }

    private bool TryRope(EntityAgent animal)
    {
        var slot = K.RightHandItemSlot;
        if (slot?.Itemstack?.Collectible is not ItemRope ir) return false;
        var handling = EnumHandHandling.NotHandled;
        try
        {
            ir.OnHeldInteractStart(slot, K, null, new EntitySelection { Entity = animal, Position = animal.Pos.XYZ, HitPosition = new Vec3d(0.5, 0.5, 0.5) }, true, ref handling);
        }
        catch (Exception e) { entity.World.Logger.Debug("[HolyOrder] rope: {0}", e.Message); return false; }
        return slot.Itemstack?.Attributes.GetInt("clothId") != 0 || K.RightHandItemSlot?.Itemstack?.Attributes.GetInt("clothId") != 0;
    }

    private void ReleaseRope(EntityAgent animal)
    {
        if (!ropeAttached || animal == null) { ropeAttached = false; return; }
        var slot = K.RightHandItemSlot;
        if (slot?.Itemstack?.Collectible is ItemRope ir)
        {
            var handling = EnumHandHandling.NotHandled;
            try { ir.OnHeldInteractStart(slot, K, null, new EntitySelection { Entity = animal, Position = animal.Pos.XYZ }, true, ref handling); }
            catch (Exception) { /* rope already gone */ }
        }
        ropeAttached = false;
        PickUpNearby(3);
    }

    private void Feed(float dt)
    {
        var eq = Cfg.Equipment;
        if (phase == 0)
        {
            if (!Fetch(eq.FeedPatterns, 16, ref fetchedA)) return;
            phase = 1;
            return;
        }
        var pen = Order.Target ?? WorldSense.V(K.Pos);
        if (!Reached(pen, 4)) { MoveTo(pen, Cfg.WalkSpeed, 3); return; }
        StopMoving();
        var trough = FindBlockNear(K.Pos.AsBlockPos, 6, b => b.Code.Path.StartsWith("trough"));
        var be = trough == null ? null : entity.World.BlockAccessor.GetBlockEntity(trough) as BlockEntityTrough;
        if (be == null) { Fail("no trough"); return; }
        Face(trough.ToVec3d().Add(0.5, 0.5, 0.5));
        foreach (var src in Pack.Where(s => !s.Empty && eq.FeedPatterns.Any(p => Items.Matches(s.Itemstack, p))))
        {
            foreach (var dst in be.Inventory)
            {
                if (src.Empty) break;
                if (dst.CanHold(src) || (!dst.Empty && dst.Itemstack.Equals(entity.World, src.Itemstack, GlobalConstants.IgnoredStackAttributes)))
                    src.TryPutInto(entity.World, dst, src.StackSize);
            }
        }
        be.MarkDirty(true);
        K.AnimManager.StartAnimation("hit");
        Done();
    }

    /// <summary>Put saddle and bridle on: the same slots a player fills. Never someone else's animal.</summary>
    private void Tack(EntityAgent animal, List<string> patterns)
    {
        if (animal == null || !animal.Alive) { Done(); return; }
        if (OwnedBySomeone(animal)) { Fail("someone's animal"); return; }
        if (phase == 0)
        {
            var eq = Cfg.Equipment;
            if (!Fetch(eq.SaddlePatterns, 1, ref fetchedA) || !Fetch(eq.BridlePatterns, 1, ref fetchedB)) return;
            phase = 1;
            return;
        }
        if (K.Pos.XYZ.DistanceTo(animal.Pos.XYZ) > 2) { MoveTo(WorldSense.V(animal.Pos), Cfg.WalkSpeed, 1.2f); return; }
        StopMoving();
        Face(animal.Pos.XYZ);
        var att = animal.GetBehavior<EntityBehaviorAttachable>();
        if (att == null) { Fail("cannot be tacked"); return; }
        bool any = false;
        foreach (var src in Pack.Where(s => !s.Empty && patterns.Any(p => Items.Matches(s.Itemstack, p))).ToList())
        {
            var iatta = IAttachableToEntity.FromCollectible(src.Itemstack.Collectible);
            if (iatta == null || !iatta.IsAttachable(animal, src.Itemstack)) continue;
            foreach (var dst in att.Inventory)
            {
                if (!dst.Empty || !dst.CanHold(src)) continue;
                if (src.TryPutInto(entity.World, dst, 1) > 0) { any = true; break; }
            }
        }
        if (any)
        {
            typeof(EntityBehaviorAttachable).GetMethod("storeInv", AnyInstance)?.Invoke(att, null);
            K.AnimManager.StartAnimation("hit");
        }
        Done();
    }

    /// <summary>Breaking a horse: sit on it until it throws him. The game counts the breaks and does the throwing.</summary>
    private void SaddleBreak(EntityAgent animal, float dt)
    {
        if (animal == null || !animal.Alive) { Done(); return; }
        if (phase == 0)
        {
            if (K.Pos.XYZ.DistanceTo(animal.Pos.XYZ) > 2.2) { MoveTo(WorldSense.V(animal.Pos), Cfg.WalkSpeed, 1.2f); return; }
            StopMoving();
            if (!MountOn(animal)) { Fail("would not let him on"); return; }
            timer = 15;
            phase = 1;
            return;
        }
        timer -= dt;
        if (!Riding) { Done(); return; } // thrown: that was one break
        if (timer <= 0) { K.TryUnmount(); Done(); }
    }

    // ------------------------------------------------------------------ stations

    /// <summary>Set up a workshop: place the station block taken from the pack. The hearth is built from firewood.</summary>
    private bool PlaceStation(Placement pl, BlockPos pos, List<ItemSlot> pack)
    {
        if (Sys.Materials.ItemForPlacement(pl) is not (string key, int qty)) return true; // a dug spot: nothing to place
        var slot = Items.Find(pack, key);
        if (slot == null || Items.Count(pack, key) < qty) return false;
        Block block;
        if (StationKind.Family(pl.StationKind ?? "") == StationKind.Firepit)
            block = entity.World.GetBlock(new AssetLocation("firepit-cold")) ?? entity.World.GetBlock(new AssetLocation("firepit-construct4"));
        else block = slot.Itemstack.Block;
        if (block == null) return false;
        var placed = slot.Itemstack.Clone();
        placed.StackSize = 1;
        bool fromItem = block == slot.Itemstack.Block;
        Items.Take(pack, key, qty);
        var ba = entity.World.BlockAccessor;
        if (fromItem) ba.SetBlock(block.Id, pos, placed); else ba.SetBlock(block.Id, pos);
        ba.TriggerNeighbourBlockUpdate(pos);
        if (block.Sounds != null) entity.World.PlaySoundAt(block.Sounds.Place, pos, 0);
        if (block is BlockBloomery && Items.Find(pack, "game:bloomerychimney*") is ItemSlot ch && ba.GetBlock(pos.UpCopy()).Replaceable >= 6000)
        {
            // Its chimney on top, as a player sets it.
            var chimney = ch.TakeOut(1); ch.MarkDirty();
            ba.SetBlock(chimney.Block.Id, pos.UpCopy());
        }
        return true;
    }

    /// <summary>
    /// One step of building a firepit: dry grass makes firepit-construct1, each firewood moves it one stage on,
    /// the fourth makes it a cold firepit (the game's own stages). Returns the stage now reached (5 = done), or null.
    /// </summary>
    private int? LayFirepit(BlockPos pos, List<ItemSlot> pack)
    {
        var ba = entity.World.BlockAccessor;
        var here = ba.GetBlock(pos);
        if (here is BlockFirepit fp)
        {
            if (fp.Stage >= 5) return 5;
            var wood = Items.Find(pack, "game:firewood");
            if (wood == null) return null;
            var next = entity.World.GetBlock(fp.CodeWithParts(fp.NextStageCodePart));
            if (next == null) return null;
            wood.TakeOut(1); wood.MarkDirty();
            ba.ExchangeBlock(next.Id, pos);
            ba.MarkBlockDirty(pos);
            if (next.Sounds != null) entity.World.PlaySoundAt(next.Sounds.Place, pos, 0);
            return (next as BlockFirepit)?.Stage ?? 5;
        }
        var grass = Items.Find(pack, "game:drygrass");
        var first = entity.World.GetBlock(new AssetLocation("firepit-construct1"));
        if (grass == null || first == null) return null;
        grass.TakeOut(1); grass.MarkDirty();
        ba.SetBlock(first.Id, pos);
        if (first.Sounds != null) entity.World.PlaySoundAt(first.Sounds.Place, pos, 0);
        return 1;
    }

    /// <summary>The right tool for a block: pickaxe for stone, axe for wood, shovel for earth.</summary>
    private EnumTool ToolForBlock(Block b, BlockPos pos)
    {
        var mat = b.GetBlockMaterial(entity.World.BlockAccessor, pos);
        return mat switch
        {
            EnumBlockMaterial.Stone or EnumBlockMaterial.Ore or EnumBlockMaterial.Brick or EnumBlockMaterial.Ceramic or EnumBlockMaterial.Metal or EnumBlockMaterial.Mantle => EnumTool.Pickaxe,
            EnumBlockMaterial.Wood or EnumBlockMaterial.Leaves => EnumTool.Axe,
            _ => EnumTool.Shovel
        };
    }

    // ------------------------------------------------------------------ the Murmur

    private const string LitTorch = "game:torch-*-lit-*";
    private bool IsLitTorch(ItemStack s) => s != null && Items.Matches(s, LitTorch);

    /// <summary>
    /// Light an extinct torch from a burning hearth, as a player does by touching it to the fire. Needs a lit firepit
    /// (or any fire) within reach. Returns true if a lit torch is now in the pack.
    /// </summary>
    private float smoulderWait;

    private bool LightTorchAt(BlockPos firePos)
    {
        var be = entity.World.BlockAccessor.GetBlockEntity(firePos) as BlockEntityFirepit;
        var fireBlock = entity.World.BlockAccessor.GetBlock(firePos);
        if (be?.IsBurning != true && fireBlock?.Code?.Path != "fire") return false;
        var slot = Items.Slots(K.KnightInv.Inventory).FirstOrDefault(s => !s.Empty && s.Itemstack.Block is BlockTorch t && t.IsExtinct
                                                                             && s.Itemstack.Block.Variant["state"] == "extinct");
        if (slot == null) return false;
        var lit = entity.World.GetBlock(slot.Itemstack.Block.CodeWithVariant("state", "lit"));
        if (lit == null) return false;
        var one = slot.TakeOut(1); slot.MarkDirty();
        GiveOrDrop(new ItemStack(lit));
        entity.World.PlaySoundAt(new AssetLocation("sounds/torch-ignite"), K, null, false, 16);
        return true;
    }

    /// <summary>
    /// Purge a patch of the Murmur: fetch a lit torch (or light one at the hearth), walk up to the blight without
    /// standing in it, and set it alight like a player right-clicking it with the torch. Then step back from the fire.
    /// </summary>
    private void Burn(float dt)
    {
        var target = Order.Target is V3 t ? WorldSense.B(new BlockPos3((int)Math.Floor(t.X), (int)t.Y, (int)Math.Floor(t.Z))) : null;
        if (target == null) { Done(); return; }
        switch (phase)
        {
            case 0:
            {
                if (Items.Slots(K.KnightInv.Inventory).Any(s => IsLitTorch(s.Itemstack))) { phase = 2; return; }
                if (ChestInv == null) { phase = 1; return; }
                AtChest(() =>
                {
                    var got = Items.Take(Items.Slots(ChestInv), LitTorch, 1);
                    if (got.Count == 0)
                    {
                        // An extinct torch, and what it takes to light a hearth for it if none is burning.
                        got = Items.Take(Items.Slots(ChestInv), "game:torch-*-extinct-*", 1);
                        if (Items.Find(Pack, "game:firewood") == null) got.AddRange(Items.Take(Items.Slots(ChestInv), "game:firewood", 2));
                        if (Items.Find(Pack, Firestarter) == null) got.AddRange(Items.Take(Items.Slots(ChestInv), Firestarter, 1));
                    }
                    foreach (var st in got) GiveOrDrop(st);
                    phase = 1;
                });
                return;
            }
            case 1:
            {
                // An extinct torch is lit at the nearest burning hearth.
                if (Items.Slots(K.KnightInv.Inventory).Any(s => IsLitTorch(s.Itemstack))) { phase = 2; return; }
                var spot = Master.State.StationSpots.Where(kv => StationKind.Family(kv.Key) == StationKind.Firepit).Select(kv => kv.Value).Cast<BlockPos3?>().FirstOrDefault();
                if (spot is not BlockPos3 sp) { Fail("no lit torch"); return; }
                if (!Reached(sp.Center, 3)) { MoveTo(sp.Center, Cfg.WalkSpeed, 2); return; }
                StopMoving();
                var fp = FindBlockNear(K.Pos.AsBlockPos, 4, b => b.Code.Path.StartsWith("firepit") || b.Code.Path == "fire");
                if (fp == null) { Fail("no firepit built at the hearth"); return; }
                // A smouldering hearth catches again on its own: wait by it a while rather than give up.
                if (entity.World.BlockAccessor.GetBlockEntity(fp) is BlockEntityFirepit sm && sm.IsSmoldering && !sm.IsBurning)
                {
                    smoulderWait += dt;
                    if (smoulderWait > 30) { smoulderWait = 0; Fail("the hearth only smoulders"); }
                    return;
                }
                smoulderWait = 0;
                if (entity.World.BlockAccessor.GetBlockEntity(fp) is BlockEntityFirepit f && !f.IsBurning && !f.IsSmoldering)
                {
                    // Light the hearth as a player does: firewood laid in, a firestarter held to it.
                    if (f.fuelSlot.Empty)
                    {
                        var wood = Items.Find(Pack, "game:firewood");
                        if (wood == null) { Fail("no firewood for the hearth"); return; }
                        Move(wood, f.fuelSlot, 2, entity.World);
                    }
                    var lit = HoldFirestarter(fp, dt);
                    if (lit == null) return;
                    if (lit == false) { Fail("can't light the hearth"); return; }
                    return; // the game lights the fuel on its next tick
                }
                if (!LightTorchAt(fp)) { Fail(Items.Slots(K.KnightInv.Inventory).Any(s => !s.Empty && s.Itemstack.Block is BlockTorch) ? "the torch won't take the fire" : "no torch to light"); return; }
                phase = 2;
                return;
            }
            case 2:
            {
                // Close in on the edge of the blight, not onto it: the rot sickens whoever stands on it.
                var aim = target.ToVec3d().Add(0.5, 0.5, 0.5);
                if (K.Pos.XYZ.HorizontalSquareDistanceTo(aim.X, aim.Z) > 3.5 * 3.5)
                {
                    var standOn = K.Pos.AsBlockPos.DownCopy();
                    if (Blight.IsBlightBlock(entity.World.Api, standOn) && K.Pos.XYZ.HorizontalSquareDistanceTo(aim.X, aim.Z) < 6 * 6) { StopMoving(); phase = 3; return; }
                    MoveTo(WorldSense.V(aim), Cfg.WalkSpeed, 3);
                    return;
                }
                StopMoving();
                phase = 3;
                return;
            }
            case 3:
            {
                if (!SwapIntoHand(s => IsLitTorch(s))) { phase = 0; return; }
                if (Order.ResourceKind == "hall")
                {
                    // A slighting: put the torch to the timber of the rebel's hall.
                    var wood = FindBlockNear(target, 4, b => b.BlockMaterial == EnumBlockMaterial.Wood || (b.CombustibleProps?.BurnTemperature ?? 0) > 0 && b.BlockMaterial != EnumBlockMaterial.Air);
                    if (wood == null) { Done(); return; } // nothing left to burn
                    Face(wood.ToVec3d().Add(0.5, 0.5, 0.5));
                    K.AnimManager.StartAnimation("hit");
                    Slight.SetAlight(entity.World, wood);
                    timer = 2;
                    phase = 4;
                    return;
                }
                // The nearest blight block to the mark within reach is what the torch touches.
                var touch = Blight.IsBlightBlock(entity.World.Api, target) ? target
                    : FindBlockNear(target, 3, b => b.Code.Domain == "murmur");
                if (touch == null) { Done(); return; } // already burned or withered
                Face(touch.ToVec3d().Add(0.5, 0.5, 0.5));
                K.AnimManager.StartAnimation("hit");
                Blight.Ignite(entity.World.Api, touch);
                timer = 2;
                phase = 4;
                return;
            }
            case 4:
            {
                // Step back from the fire, upwind of nothing in particular: away from the mark.
                timer -= dt;
                var away = K.Pos.XYZ + (K.Pos.XYZ - target.ToVec3d().Add(0.5, 0, 0.5)).Normalize() * 8;
                if (timer > 0) { StepTo(away, Cfg.RunSpeed, 1); return; }
                Done();
                return;
            }
        }
    }

    /// <summary>
    /// Against the Murmur's creatures: fire does three times the harm, so a knight with a lit torch strikes first
    /// with it to set the thing alight, then fights on with his weapon.
    /// </summary>
    private void PreferFireAgainst(Entity target)
    {
        if (!Blight.IsBlightEntity(target)) return;
        if (!target.IsOnFire) SwapIntoHand(s => IsLitTorch(s));
        else if (IsLitTorch(K.RightHandItemSlot?.Itemstack)) SwapIntoHand(s => Weapons.IsWeapon(s) && s.Collectible is not ItemBow && !Weapons.IsFirearm(s));
    }
}

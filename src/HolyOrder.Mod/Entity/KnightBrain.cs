using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Essentials;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// Executes the Grand Master's orders with the knight's own hands and feet: walking with the game's pathfinder,
/// breaking blocks at the speed the tool allows, placing blocks taken from the pack, striking through the
/// normal attack code. This is the only place a knight touches the world.
/// </summary>
public partial class EntityBehaviorKnightBrain : EntityBehavior
{
    private EntityKnight K => (EntityKnight)entity;
    private HolyOrderSystem Sys => HolyOrderSystem.Instance;
    /// <summary>The Grand Master this man answers to: the Order's, or his king's.</summary>
    private GrandMaster Master => Sys.MasterOf(K.EntityId);
    private HolyOrderConfig Cfg => Sys.Config;
    private WaypointsTraverser path;

    public Order Order { get; private set; }
    private const float CloseQuarters = 3.5f;
    /// <summary>
    /// Shield raised (the game's active block chance instead of the passive one), as a player holds it up between blows:
    /// in the line, and (Bill 12-09: blocking) in any melee while his arm is coming back from a strike and he is facing
    /// the foe, not while he turns to give ground. He cannot strike and block at once.
    /// </summary>
    public bool ShieldUp => Order?.Kind == OrderKind.Fight && (Order.Combat?.Stance == CombatStance.HoldSlot
        || attackCooldown > 0.25f && entity.World.ElapsedMilliseconds / 1000.0 >= giveGroundUntil);
    public bool Finished { get; private set; }
    public string Failure { get; private set; }

    // execution state
    private int phase;
    private float timer;
    private float attackCooldown;
    private float drawTimer;
    private BlockPos workPos;
    private int gathered;
    private int waypointIndex;
    private int placementIndex;
    private Vec3d moveTarget;
    private bool moving;
    private int stuckCount;
    private float scanTimer;
    private float hungerTimer;
    private readonly HashSet<string> badBlocks = new();
    private long badBlocksClearAt;
    private bool gatherStraight, badRetried;
    private int gatherStraightTries;
    private string currentAnim;

    public EntityBehaviorKnightBrain(Entity entity) : base(entity) { }
    public override string PropertyName() => "holyorder.knightbrain";

    public override void AfterInitialized(bool onFirstSpawn)
    {
        path = entity.GetBehavior<EntityBehaviorTaskAI>()?.PathTraverser;
        if (!entity.WatchedAttributes.HasAttribute("holyorder:satiety"))
            entity.WatchedAttributes.SetFloat("holyorder:satiety", Sys?.Config.MaxSatiety ?? 1500);
    }

    public float Satiety
    {
        get => entity.WatchedAttributes.GetFloat("holyorder:satiety", 1500);
        set => entity.WatchedAttributes.SetFloat("holyorder:satiety", Math.Clamp(value, 0, Cfg.MaxSatiety));
    }

    /// <summary>Lying down asleep (a night rest at his place). Animation "sleep" from the humanoid shape: a GUESS that the
    /// villager shape has it; if not, he just stands still as before.</summary>
    private bool asleep;
    private void Wake() { if (!asleep) return; asleep = false; K.AnimManager.StopAnimation("sleep"); }

    public void SetOrder(Order o)
    {
        if (!(o.Kind == OrderKind.Rest && Order?.Kind == OrderKind.Rest)) Wake();
        // Combat orders are refreshed every second; keep footwork and timers flowing instead of restarting.
        if (Order?.Kind == OrderKind.Fight && o.Kind == OrderKind.Fight && !Finished) { Order = o; return; }
        bool sameRest = Order?.Kind == OrderKind.Rest && o.Kind == OrderKind.Rest && Equals(Order.Target, o.Target);
        if (Order != null && !(Order.Kind == o.Kind && Order.Reason == o.Reason)) { orderTrail.Enqueue($"{Order.Kind}:{Order.Reason}"); while (orderTrail.Count > 4) orderTrail.Dequeue(); }
        Order = o;
        if (o.Kind is OrderKind.Fight or OrderKind.Patrol or OrderKind.Warn || o.Kind == OrderKind.MoveTo && o.Reason?.Contains("flee") == true) try { WieldWeapon(); } catch { }
        if (o.Kind != OrderKind.Fight) fleeDirect = false;
        Finished = false;
        Failure = null;
        phase = 0; buildFetchUntil = 0; buildCarrier = 0;
        handworkPos = null; // a half-knapped stone or half-formed pot is left where it lies, as a player would leave it
        timer = 0;
        gathered = 0;
        scanWait = 0;
        waypointIndex = 0;
        placementIndex = 0;
        workPos = null;
        mountTries = 0;
        goodsCheck = goodsWaited = 0; toolBorrowTries = 0; borrowWalk = 0; stuckNear = null;
        searchRing = 0;
        cellarDone = storingCellar = false; cellarSince = 0;
        gatherStraight = false; gatherStraightTries = 0; badRetried = false;
        // Blocks he couldn't get at are forgotten after a while: the way may be open now, or he was somewhere else
        // (bench08132: searches matched up to 52 reeds and every one was on his "can't reach" list from earlier jobs).
        if (entity.World.ElapsedMilliseconds > badBlocksClearAt) { badBlocks.Clear(); badBlocksClearAt = entity.World.ElapsedMilliseconds + 300_000; }
        if (!sameRest) { travelBlocked = false; restStraight = false; } // the same rest order again: he still can't get home
        fetchedA = fetchedB = false;
        ropeAttached = false;
        consumed.Clear();
        StopMoving();
    }

    /// <summary>Set when the body is no longer ours to drive (taken by the Murmur): the brain does nothing from then on.</summary>
    private bool released;
    public void Release() { if (released) return; StopMoving(); Order = null; Finished = true; released = true; }

    private void Done() { Finished = true; StopMoving(); Sys?.OnJobDone(K, Order); }
    private void Fail(string why) { Sys?.NoteFail($"{Order?.Kind} ({Order?.Reason}): {why}"); Finished = true; Failure = why; StopMoving(); Sys?.Debug(K, $"[{Order?.Kind}] failed: {why}"); }

    private float throttledDt;
    private int throttleCount;

    private double fallCheckAt, fallFromY = double.NaN;
    private bool fallLogged;

    /// <summary>
    /// bench08119: Sgt Cedric dropped 40 blocks straight down in 4 s, 213 out from home, nothing else logged about him. Once a
    /// second: if he has dropped more than 6 since the last look, say where, what he was doing and what is under him (and
    /// whether the chunks there are loaded), so the next such death can be told apart: a shaft, a mount, or unloaded ground.
    /// </summary>
    private void WatchForFall()
    {
        double now = entity.World.ElapsedMilliseconds / 1000.0;
        if (now < fallCheckAt) return;
        fallCheckAt = now + 1;
        double y = K.Pos.Y;
        if (!double.IsNaN(fallFromY) && fallFromY - y > 6 && !fallLogged)
        {
            fallLogged = true;
            var ba = entity.World.BlockAccessor;
            var at = K.Pos.AsBlockPos;
            // The hole he went down: his column and the ones round it (he fell from somewhere along his line in).
            // (Only the low ground below the lip is marked, by the look below: the landing 3x3 was marked whatever it was,
            // flat ground by the chest included - testkit08166.)
            // The whole mouth of it, not only where he landed: every column within 6 whose ground lies more than 4 below
            // the ground he fell from (bench 0.8.148: men kept walking into the same two
            // holes, the marks being only at the bottom, 1-2 columns off the lip they stepped over).
            if (!K.Swimming && Sys != null)
            {
                int lip = (int)Math.Floor(fallFromY);
                for (int ox = -6; ox <= 6; ox++)
                    for (int oz = -6; oz <= 6; oz++)
                    {
                        int h = Sys.Sense.GroundY(at.X + ox, at.Z + oz);
                        if (h > 1 && lip - h > 4) Sys.NoteDrop(at.X + ox, at.Z + oz);
                    }
            }
            var under = at.DownCopy();
            string below = "";
            for (int i = 0; i < 4 && under.Y > 0; i++, under.Y--) below += (ba.GetChunkAtBlockPos(under) == null ? "unloaded" : ba.GetBlock(under).Code?.ToString() ?? "?") + (i < 3 ? ", " : "");
            entity.World.Logger.Notification("[HolyOrder] fall: {0} ({1}) dropped {2:0.0} in 1 s to {3:0.0},{4:0.0},{5:0.0}; order {6}; mounted {7}; under him: {8}; ground map y {9}",
                K.GetName(), K.EntityId, fallFromY - y, K.Pos.X, y, K.Pos.Z, Order == null ? "none" : Order.Kind + ":" + Order.Reason,
                K.MountedOn != null, below, ba.GetTerrainMapheightAt(at));
        }
        else if (!double.IsNaN(fallFromY) && fallFromY - y <= 1) fallLogged = false;
        fallFromY = y;
    }

    /// <summary>
    /// Four times a second while he walks: a step ahead along the way he is moving, is there ground within 4 blocks below
    /// his feet, and is it a column where a man has fallen before? If not he stops at the lip, the spot is remembered and
    /// he takes it as "no way through" (a scout then goes straight, with the drop checks). bench08133: a scout on the
    /// game's own path search walked into the same shaft 50 W of home that killed a serf in bench08130, after a man had
    /// already fallen down it that run; the remembered drops were only looked at by straight walks.
    /// </summary>
    private void LipGuard()
    {
        if (!moving || Riding || InBoat || K.Swimming || !K.OnGround) return;
        long now = entity.World.ElapsedMilliseconds;
        if (now < lipCheckAt) return;
        lipCheckAt = now + 250;
        double mx = K.ServerPos.Motion.X, mz = K.ServerPos.Motion.Z, ml = Math.Sqrt(mx * mx + mz * mz);
        if (ml < 0.005) return;
        double ax = K.Pos.X + mx / ml * 1.0, az = K.Pos.Z + mz / ml * 1.0;
        int bx = (int)Math.Floor(ax), bz = (int)Math.Floor(az), feet = (int)Math.Floor(K.Pos.Y);
        if (bx == (int)Math.Floor(K.Pos.X) && bz == (int)Math.Floor(K.Pos.Z)) return;
        if (entity.World.BlockAccessor.GetChunkAtBlockPos(new BlockPos(bx, feet, bz, 0)) == null) return;
        int floor = Sys.Sense.FloorBelow(bx, feet + 1, bz, 8);
        int drop = feet - 1 - floor;
        bool known = Sys.KnownDrop(bx, bz);
        if (drop <= 4 && !(known && drop > 2)) return;
        StopMoving();
        Sys.NoteDrop(bx, bz);
        if (now - lipLoggedAt > 30_000)
        {
            lipLoggedAt = now;
            entity.World.Logger.Notification("[HolyOrder] drop ahead: {0} ({1}) stopped at {2:0},{3:0},{4:0}; drop {5}{6}; order {7}",
                K.GetName(), K.EntityId, K.Pos.X, K.Pos.Y, K.Pos.Z, drop, known ? " (known)" : "", Order == null ? "none" : Order.Kind + ":" + Order.Reason);
        }
        OnNoPath();
    }
    private long lipCheckAt, lipLoggedAt;

    /// <summary>
    /// A door's turn: toward the outside, a quarter turn. The outside is the side of the doorway with open ground (no
    /// wall or roof cell planned there); the angle points along +z for 0, as the game reads atan2(dx, dz). A guess where
    /// both sides look alike: it then faces south or east.
    /// </summary>
    private float DoorAngle(BlockPos pos)
    {
        var ba = entity.World.BlockAccessor;
        bool Solid(int x, int z) { var b = ba.GetBlock(new BlockPos(x, pos.Y, z, pos.dimension)); return b.Id != 0 && b.SideSolid[BlockFacing.UP.Index]; }
        // The wall runs through the doorway: walls either side along x, or along z.
        bool wallAlongX = Solid(pos.X - 1, pos.Z) || Solid(pos.X + 1, pos.Z);
        if (wallAlongX)
        {
            // Out is +z or -z: the side whose next cell up is open sky (no roof over it).
            bool southOpen = ba.GetRainMapHeightAt(pos.X, pos.Z + 1) <= pos.Y + 1;
            return southOpen ? 0f : GameMath.PI;
        }
        bool eastOpen = ba.GetRainMapHeightAt(pos.X + 1, pos.Z) <= pos.Y + 1;
        return eastOpen ? GameMath.PIHALF : -GameMath.PIHALF;
    }

    /// <summary>Does the straight line to there (its first 48 blocks) cross a column where a man has fallen?</summary>
    private bool CrossesKnownDrop(Vec3d to)
    {
        double dx = to.X - K.Pos.X, dz = to.Z - K.Pos.Z, len = Math.Sqrt(dx * dx + dz * dz);
        if (len < 1) return false;
        for (double d = 1; d <= Math.Min(len, 48); d += 0.7)
            if (Sys.KnownDrop((int)Math.Floor(K.Pos.X + dx / len * d), (int)Math.Floor(K.Pos.Z + dz / len * d))) return true;
        return false;
    }

    /// <summary>
    /// The way to his mark runs over a known drop: aim to one side of it first, bent 40 then 80 degrees either way at
    /// up to 24 blocks, so the route search goes round (bench08135: a marked shaft stopped 12 men, all routed along the
    /// same line into it). Null if the line is clear or no bend is.
    /// </summary>
    private Vec3d DropDetour(Vec3d target)
    {
        if (!Sys.HasKnownDrops || !CrossesKnownDrop(target)) return null;
        double dx = target.X - K.Pos.X, dz = target.Z - K.Pos.Z, len = Math.Sqrt(dx * dx + dz * dz);
        double leg = Math.Min(len, 24), a0 = Math.Atan2(dz, dx);
        foreach (double deg in new[] { 40.0, -40.0, 80.0, -80.0 })
        {
            double a = a0 + deg * Math.PI / 180;
            double x = K.Pos.X + Math.Cos(a) * leg, z = K.Pos.Z + Math.Sin(a) * leg;
            int gy = Sys.Sense.GroundY((int)Math.Floor(x), (int)Math.Floor(z));
            if (gy <= 1) continue;
            var bend = new Vec3d(x, gy, z);
            if (!CrossesKnownDrop(bend) && !Sys.KnownDrop((int)Math.Floor(x), (int)Math.Floor(z))) return bend;
        }
        return null;
    }

    public override void OnGameTick(float dt)
    {
        if (entity.World.Side != EnumAppSide.Server || !entity.Alive || Sys == null || path == null || released) return;
        WatchForFall();
        WatchFarOut();
        LipGuard();
        // Load valve: on a struggling server, members far from players and not fighting act every Nth tick.
        int every = Sys.ThinkEvery(K, Finished ? null : Order);
        if (every > 1)
        {
            throttledDt += dt;
            if (++throttleCount % every != 0) return;
            dt = throttledDt;
        }
        throttledDt = 0;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try { Act(dt, every); }
        finally { Sys.BodyMs += System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds; }
    }

    private void Act(float dt, int every)
    {
        attackCooldown -= dt;
        Body(dt);

        scanTimer -= dt;
        if (scanTimer <= 0)
        {
            scanTimer = (6 + (float)entity.World.Rand.NextDouble() * 3) * Math.Max(1, every) * (Sys.ServerSlow ? Math.Max(1, Cfg.ThrottleEveryNthTick) : 1);
            long st0 = System.Diagnostics.Stopwatch.GetTimestamp();
            Watchdog.Enter($"knight {entity.EntityId} scanning resources");
            Sys.NoteResources(Sys.Sense.ScanResources(K, entity.World.Calendar.TotalDays));
            // A Ranger reads the country far about him (bench runs: Rangers ranged for an hour and recorded nothing,
            // because they only ever saw the 12 blocks about their feet).
            if (Sys.IsRanger(K)) Sys.NoteResources(Sys.Sense.ScanSurface(K, entity.World.Calendar.TotalDays, (int)Cfg.RangerScanRadius, 3));
            // Tracks, droppings, a herd on the next slope: game he can read from where he stands (Living Wild herds).
            if (Sys.HerdSigns(K, entity.World.Calendar.TotalDays) is { Count: > 0 } signs) Sys.NoteResources(signs);
            // Before the Order has a roof, everyone keeps an eye out for one (Bill: shelter in a cave or ruin first).
            if (Sys.WantsShelter && Sys.Sense.TakeScan() && Sys.Sense.FindShelter(K) is BlockPos cave)
                Sys.NoteResources(new List<HolyOrder.Core.Knowledge.ResourceSighting> { new("cave", WorldSense.B3(cave), entity.World.Calendar.TotalDays, entity.EntityId) });
            Watchdog.Exit();
            Sys.AddBodyPart("scan", System.Diagnostics.Stopwatch.GetElapsedTime(st0).TotalMilliseconds);
        }

        if (asyncCancelled && path.Active && !moving) { path.Stop(); asyncCancelled = false; }
        if (diggingOut && DigOut(dt)) return;
        if (Reflex(dt)) return;
        if (Order == null || Finished) { Animate(null); return; }
        Watchdog.Enter($"knight {entity.EntityId} executing {Order.Kind} ({Order.Reason})");
        long et0 = System.Diagnostics.Stopwatch.GetTimestamp();
        var kind = Order.Kind;
        try { Execute(dt); }
        catch (Exception e)
        {
            entity.World.Logger.Warning("[HolyOrder] {0} failed executing {1}: {2}", entity.EntityId, Order, e);
            Fail("exception");
        }
        finally { Watchdog.Exit(); Sys.AddBodyPart(kind.ToString(), System.Diagnostics.Stopwatch.GetElapsedTime(et0).TotalMilliseconds); }
        Animate(Riding || InBoat ? null : moving ? (Order.Kind == OrderKind.Fight || Order.Kind == OrderKind.Hunt ? "run" : "walk") : null);
    }

    /// <summary>
    /// Bitten at work: he turns on it at once, as a player does, until the Grand Master's fight order reaches him (a
    /// second or two, longer far from players). bench08154/08157: serfs carrying loads and at work were killed by wolves
    /// while still walking their errand; Ida went from full health to dead in a second. A wolf runs half again as fast
    /// as a man (1.22.7: 0.045 against 0.032), so turning his back is no escape from one: he stands and strikes, with
    /// whatever he holds. Against a beast much bigger than him with no real weapon, he gets clear by a way with no drop.
    /// </summary>
    private bool Reflex(float dt)
    {
        long now = entity.World.ElapsedMilliseconds;
        if (K.LastBiterId == 0 || now - K.LastBittenMs > 3000) return false;
        if (Order != null && !Finished && Order.Kind is OrderKind.Fight or OrderKind.Hunt) return false;
        var biter = entity.World.GetEntityById(K.LastBiterId);
        if (biter == null || !biter.Alive || biter is EntityPlayer || biter is EntityKnight || biter.Pos.DistanceTo(K.Pos) > 6) return false;
        var mine = K.GetBehavior<EntityBehaviorHealth>();
        var its = biter.GetBehavior<EntityBehaviorHealth>();
        bool big = mine != null && its != null && its.MaxHealth > mine.MaxHealth * 1.5f;
        var held = K.RightHandItemSlot?.Itemstack;
        bool armed = held != null && Weapons.IsWeapon(held) && held.Collectible.Tool is EnumTool.Sword or EnumTool.Spear or EnumTool.Axe;
        if (big && !armed || Sys.NoFighting(K.EntityId)) { StepTo(KiteSpot(biter, 0), Cfg.RunSpeed, 0.8f); Animate("run"); return true; }
        Attack(biter, dt, chase: false);
        Animate(moving ? "run" : null);
        return true;
    }

    // ------------------------------------------------------------------ hunger and healing, like a player's

    private void Body(float dt)
    {
        hungerTimer += dt;
        if (hungerTimer < 5) return;
        double hours = hungerTimer * entity.World.Calendar.SpeedOfTime * entity.World.Calendar.CalendarSpeedMul / 3600.0;
        hungerTimer = 0;
        var hb = entity.GetBehavior<EntityBehaviorHealth>();
        if (Cfg.RequireFood)
        {
            Satiety -= (float)(Cfg.SatietyPerDay * hours / 24.0);
            if (Satiety <= 0 && hb != null)
                entity.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Internal, Type = EnumDamageType.Hunger }, (float)(Cfg.StarvationDamagePerHour * hours));
        }
        if (hb != null && (!Cfg.RequireFood || Satiety > Cfg.MaxSatiety * 0.25f) && hb.Health < hb.MaxHealth)
            hb.Health = Math.Min(hb.MaxHealth, hb.Health + (float)(Cfg.RegenPerHour * hours));
    }

    // ------------------------------------------------------------------ dispatcher

    private void Execute(float dt)
    {
        if (!PrepareMount()) return;
        switch (Order.Kind)
        {
            case OrderKind.Idle: break;
            case OrderKind.MoveTo:
            case OrderKind.Scout:
                if (Order.Target is V3 t)
                {
                    if (Reached(t, 3)) Done();
                    // A scout with no route walks straight out and looks at what he passes; he stops where the land stops him.
                    else if (fleeDirect) { if (!moving) { if (directTries++ > 4) Done(); else StepTo(WorldSense.Vd(t), Cfg.WalkSpeed, 2); } } // 48-block looks, up to 5
                    else MoveTo(t, Cfg.WalkSpeed, 2);
                }
                else Done();
                break;
            case OrderKind.Rest:
                if (Order.Target is V3 h && !Reached(h, 5) && !travelBlocked) { MoveTo(h, Cfg.WalkSpeed, 3); Wake(); }
                // Far from home with no road: walk straight home (checked for drops, 48 at a time, up to 5 looks) rather
                // than sleep out there (testkit08168: a child on "Rest: a child at home" rested 159 out; adults 104-118 out).
                // Far out, the road home failed and the straight walk ran out: look for a road again every minute (the
                // ground between may be loaded now, or he has drifted). bench08173: children left at the old camp after the
                // move rested there all run, 189 out, "Rest: a child at home" seen ~15 times each.
                else if (Order.Target is V3 h3 && travelBlocked && !restStraight && !ReachedXZ(h3, 40) && entity.World.ElapsedMilliseconds > restRetryAt)
                {
                    restRetryAt = entity.World.ElapsedMilliseconds + 60_000;
                    travelBlocked = false;
                }
                else if (Order.Target is V3 h2 && restStraight && !Reached(h2, 5))
                {
                    Wake();
                    if (!moving) { if (restStraightTries++ > 4) restStraight = false; else StepTo(WorldSense.Vd(h2), Cfg.WalkSpeed, 3); }
                }
                else
                {
                    StopMoving();
                    // At night, at his place (or where he had to stop): he lies down and sleeps. Anyone hurt or
                    // given another order gets up (SetOrder, OnHurt).
                    if (Order.Reason?.StartsWith("night") == true && !asleep) { asleep = true; K.AnimManager.StartAnimation("sleep"); }
                }
                break;
            case OrderKind.Patrol: Patrol(); break;
            case OrderKind.Gather: Gather(dt); break;
            case OrderKind.Hunt: Hunt(dt); break;
            case OrderKind.Deposit: StoreAndDone(); break;
            case OrderKind.Equip: AtChest(() => { EquipFromChest(); Done(); }); break;
            case OrderKind.Eat: Eat(); break;
            case OrderKind.Craft: Craft(dt); break;
            case OrderKind.Build: Build(dt); break;
            case OrderKind.Farm: Farm(dt); break;
            case OrderKind.Fight: Fight(dt); break;
            case OrderKind.Collect: Collect(dt); break;
            case OrderKind.Tend: Tend(dt); break;
            case OrderKind.Fish: Fish(dt); break;
            case OrderKind.Sail: Sail(dt); break;
            case OrderKind.Explore: Explore(); break;
            case OrderKind.Burn: Burn(dt); break;
            case OrderKind.Haul: Haul(); break;
            case OrderKind.Trade: Trade(); break;
            case OrderKind.Mine: Mine(dt); break;
            case OrderKind.Prospect: Prospect(dt); break;
            default: Done(); break;
        }
    }

    // ------------------------------------------------------------------ movement

    /// <summary>
    /// Over the spot, whatever the height: a gathering ground is a place on the map, and its height is often a guess
    /// (testkit08166: 28 roots gathers "no way to the spot" standing 0 blocks from it, 7-9 above the y it was given).
    /// </summary>
    private bool ReachedXZ(V3 t, double within) => K.Pos.XYZ.HorizontalSquareDistanceTo(t.X, t.Z) < within * within;
    private bool Reached(V3 t, double within) => ReachedStrict(t, within) || (within >= 2.5 && NearEnough(WorldSense.Vd(t)));
    private bool ReachedStrict(V3 t, double within) => K.Pos.XYZ.HorizontalSquareDistanceTo(t.X, t.Z) < within * within && Math.Abs(K.Pos.Y - t.Y) < 4;

    private double lastPathAt = -1e9;
    private bool asyncPending, asyncCancelled;
    /// <summary>In this fight, the route search failed: move in a straight line instead (reset with a new non-fight order).</summary>
    private bool fleeDirect;
    private bool restStraight; private int restStraightTries; private long restRetryAt;
    /// <summary>This gathering trip: no route to the place he was sent; he searches where he is.</summary>
    private bool travelBlocked;
    private long eatCarrier;
    private readonly Dictionary<long, long> noWayTo = new();
    private int searchRing, directTries;

    /// <summary>Blocks per leg of a long trip.</summary>
    private const double LegLength = 40;

    private void MoveTo(V3 t, float speed, float targetDist)
    {
        var target = WorldSense.Vd(t);
        // Far targets from the strategy layer (scout points, patrol rounds) carry the home's height, which is inside a
        // hill or in mid-air elsewhere, and the pathfinder refuses them. Walk to the ground at that spot instead.
        if (target.HorizontalSquareDistanceTo(K.Pos.X, K.Pos.Z) > 6 * 6
            && entity.World.BlockAccessor.GetChunkAtBlockPos(target.AsBlockPos) != null)
            target = new Vec3d(target.X, Sys.Sense.GroundY((int)Math.Floor(target.X), (int)Math.Floor(target.Z)), target.Z);
        NoteFarTarget(target, "route");
        if (Riding) { RideTo(target, Math.Max(1.5f, targetDist)); return; }
        if (InBoat) return;
        if (PenDetour(target) is Vec3d gate) { target = gate; targetDist = 1.5f; }
        if (DropDetour(target) is Vec3d round) { target = round; targetDist = Math.Max(targetDist, 2); }
        // Long trips go in legs: the game's route search looks at a limited number of steps, so a route of 100+
        // blocks over rough ground often came back "no path" though a man could walk it. He heads for a spot on the
        // ground about LegLength along the way, and from there searches the next leg (as a player picks a landmark).
        double far = target.HorizontalSquareDistanceTo(K.Pos.X, K.Pos.Z);
        // Rangers (Bill: "better pathfinding, climbing and movement"): woodsmen who know how to cross country. They
        // search routes five times deeper and take longer legs, and on a long trip go at a run, as a player sprints.
        // Nothing beyond what a player's own body does: same step, same climb, same fall.
        bool ranger = Sys.IsRanger(K.EntityId);
        double legLen = ranger ? LegLength * 1.6 : LegLength;
        if (ranger && far > 40 * 40 && Order?.Kind != OrderKind.Fight) speed = Math.Max(speed, Cfg.RunSpeed);
        if (far > legLen * legLen * 1.5 && entity.World.BlockAccessor.GetChunkAtBlockPos(target.AsBlockPos) != null)
        {
            double d = Math.Sqrt(far);
            // The leg's end on open ground, not at the bottom of a ravine on the way.
            foreach (double leg in new[] { legLen, legLen * 0.6, legLen * 1.4 })
            {
                double f = leg / d;
                double lx = K.Pos.X + (target.X - K.Pos.X) * f, lz = K.Pos.Z + (target.Z - K.Pos.Z) * f;
                var legAt = new BlockPos((int)Math.Floor(lx), 0, (int)Math.Floor(lz), 0);
                if (entity.World.BlockAccessor.GetChunkAtBlockPos(legAt.X, 1, legAt.Z) == null) continue;
                legAt.Y = Sys.Sense.GroundY(legAt.X, legAt.Z);
                if (leg != legLen * 1.4 && Sys.Sense.InPit(legAt)) continue;
                target = new Vec3d(lx, legAt.Y, lz);
                break;
            }
            targetDist = Math.Max(targetDist, 3);
        }
        if (moving && moveTarget != null && moveTarget.SquareDistanceTo(target) < 1 && path.Active) return;
        // A moving target (a hunted deer, a man to follow): keep the route while it is still close to the mark, and
        // re-plan at most once a second (local 0.8.21: "bodies" 760-960 ms/s with 122 people; hunters re-pathed every tick).
        double nowS = entity.World.ElapsedMilliseconds / 1000.0;
        if (moving && path.Active && moveTarget != null && (moveTarget.SquareDistanceTo(target) < 9 || nowS - lastPathAt < 1)) return;
        if (asyncPending && !path.Active && nowS - lastPathAt < 3 && moveTarget != null && moveTarget.SquareDistanceTo(target) < 9) return; // still being worked out off-thread
        if (!Sys.TryPathSearch(K, Order)) return; // over the path budget: ask again next tick
        // Never down into a shaft or ravine he couldn't climb out of, whatever he was sent for: a deer that fell in, a
        // bed cell over the drop, a foe at the bottom (stall0859: 31 men trapped in one shaft beside the camp).
        if (target.HorizontalSquareDistanceTo(K.Pos.X, K.Pos.Z) > 4 * 4)
        {
            var tb = new BlockPos((int)Math.Floor(target.X), (int)Math.Floor(target.Y), (int)Math.Floor(target.Z), 0);
            if (Sys.Sense.InPit(tb) && !Sys.Sense.InPit(K.Pos.AsBlockPos))
            {
                lastPathAt = nowS;
                StopMoving();
                if (Order?.Kind != OrderKind.Fight) { Sys.NoteFail($"{Order?.Kind}: target down a pit, not going"); if (!SkipUnreachableWork()) Fail("down a pit"); }
                return;
            }
        }
        lastPathAt = nowS;
        moveTarget = target;
        moving = true;
        long pt0 = System.Diagnostics.Stopwatch.GetTimestamp();
        if (Cfg.AsyncPathfinding)
        {
            // The route is searched off the game thread, as the game's own creatures do (the synchronous search was
            // the bulk of the "bodies" time). Walking starts when it comes back.
            asyncPending = true; asyncCancelled = false;
            path.NavigateTo_Async(target, speed, targetDist,
                () => { asyncPending = false; moving = false; trappedSince = -1; },
                () => { asyncPending = false; OnStuck(); },
                () => { asyncPending = false; moving = false; OnNoPath(); },
                ranger ? 5000 : 999, 0, null);
            Sys.PathMs += System.Diagnostics.Stopwatch.GetElapsedTime(pt0).TotalMilliseconds; Sys.PathCount++;
            return;
        }
        bool ok = path.NavigateTo(target, speed, targetDist,
            () => { moving = false; trappedSince = -1; },
            () => OnStuck(),
            onNoPath: () => { moving = false; OnNoPath(); },
            giveUpWhenNoPath: true);
        Sys.PathMs += System.Diagnostics.Stopwatch.GetElapsedTime(pt0).TotalMilliseconds; Sys.PathCount++;
        if (!ok) { moving = false; target = SafeLine(target); path.WalkTowards(target, speed, targetDist, () => moving = false, () => moving = false); moving = true; }        if (Cfg.DebugChat) entity.World.Logger.Notification("[HolyOrder] knight {0} ({1}) at {2} navigate to {3} speed {4} dist {5}: NavigateTo={6} active={7}",
            entity.EntityId, Order?.Kind, K.Pos.XYZ.ToString(), target, speed, targetDist, ok, path.Active);
    }

    private double trappedSince = -1;
    /// <summary>Digging himself out: set when every route has failed for a while well below the surface.</summary>
    private bool diggingOut;
    private BlockPos digOutBlock;
    private float digOutTimer;
    private int digOutDir = -1;
    private double digOutRetryAt;
    /// <summary>The height he has to reach to be out: the surface for a pit or cave, the lowest rim for a hollow.</summary>
    private int digOutTargetY;

    /// <summary>
    /// Every route out failing while well below the surface: he's in a pit, a cave or a ravine. Nobody comes for him.
    /// After TrappedDigOutAfterSeconds he digs a stair to the surface with his own pick or shovel, block by block at
    /// the real breaking speed. Without a tool that can break what's in the way, he stays there.
    /// </summary>
    /// <summary>Where the walk last stuck within 5 of its mark: that mark counts as reached (see NearEnough).</summary>
    private Vec3d stuckNear;
    private long stuckLoggedAt;

    /// <summary>
    /// The game's walker gave up: he stopped moving toward the next step. Within 5 of the mark (a crowd round the
    /// hearth, a step at the firepit's edge) he works from where he stands, as a player reaches over; further off it
    /// counts toward "stuck". testkit08166: "Build (set up the firepit): stuck" x63 and "Craft (Cook): stuck" x28 per
    /// 5 min, the firepit built at last and never cooked at. Logged with what is in front of him, once a minute.
    /// </summary>
    private void OnStuck()
    {
        moving = false;
        var t = moveTarget;
        // At a workshop (the cook at the hearth, a crafter at the chest) a little further: he works across the crowd round
        // the fire as a player reaches over it (testkit08180: "Craft (Cook): stuck" x50 in 30 min, the meal never cooked).
        double nearR = Order?.Kind == OrderKind.Craft ? 7 : 5;
        bool near = t != null && t.HorizontalSquareDistanceTo(K.Pos.X, K.Pos.Z) < nearR * nearR && Math.Abs(t.Y - K.Pos.Y) < 3;
        long now = entity.World.ElapsedMilliseconds;
        if (now - stuckLoggedAt > 60_000)
        {
            stuckLoggedAt = now;
            var ba = entity.World.BlockAccessor;
            double yaw = K.Pos.Yaw;
            int fx = (int)Math.Floor(K.Pos.X + Math.Sin(yaw)), fz = (int)Math.Floor(K.Pos.Z + Math.Cos(yaw)), fy = (int)Math.Floor(K.Pos.Y);
            string At(int dy) => ba.GetBlock(new BlockPos(fx, fy + dy, fz, 0)).Code?.Path ?? "?";
            int crowd = entity.World.GetEntitiesAround(K.Pos.XYZ, 1.5f, 2, e => e != K && e is EntityKnight).Length;
            entity.World.Logger.Notification("[HolyOrder] stuck: {0} ({1}) at {2:0.0},{3:0.0},{4:0.0}; mark {5}; {6}; ahead feet {7}, head {8}, below {9}; brothers within 1.5: {10}; order {11}",
                K.GetName(), K.EntityId, K.Pos.X, K.Pos.Y, K.Pos.Z, t == null ? "none" : $"{t.X:0.0},{t.Y:0.0},{t.Z:0.0} ({Math.Sqrt(t.HorizontalSquareDistanceTo(K.Pos.X, K.Pos.Z)):0.0} away, dy {t.Y - K.Pos.Y:0.0})",
                near ? "works from here" : $"try {stuckCount + 1}", At(0), At(1), At(-1), crowd, Order == null ? "none" : Order.Kind + ":" + Order.Reason);
        }
        if (near) { stuckNear = t.Clone(); return; }
        // A watch or patrol point he can't get up to (on a cliff top, in the rock: bench08173 night watch marks 11-16 above
        // him): the next point, as on no path.
        if (Order?.Kind == OrderKind.Patrol) { waypointIndex++; if (Order.Waypoints == null || waypointIndex >= Order.Waypoints.Count) Done(); return; }
        stuckCount++;
        if (stuckCount > 4) { stuckCount = 0; NoteNoPath(); if (!SkipUnreachableWork()) Fail("stuck"); }
    }

    /// <summary>His walk to this mark stuck within 5 of it: close enough to work.</summary>
    private bool NearEnough(Vec3d c)
    {
        if (stuckNear == null || stuckNear.HorizontalSquareDistanceTo(c.X, c.Z) >= 2.5 * 2.5 || Math.Abs(c.Y - K.Pos.Y) >= 3.5) return false;
        double r = Order?.Kind == OrderKind.Craft ? 7.5 : 5.5;
        return c.HorizontalSquareDistanceTo(K.Pos.X, K.Pos.Z) < r * r;
    }

    private void NoteNoPath()
    {
        if (Riding || InBoat || diggingOut) return;
        double now = entity.World.ElapsedMilliseconds / 1000.0;
        int x = (int)Math.Floor(K.Pos.X), y = (int)Math.Floor(K.Pos.Y + 0.01), z = (int)Math.Floor(K.Pos.Z);
        int surface = Sys.Sense.GroundY(x, z);
        // Trapped is about where he is, not what he was sent to do: deep below the surface, or in a hollow whose
        // walls are too high to step up on any side (a sinkhole, a rock basin, a pit he fell in).
        // Open sky straight above him (under a tree, on a ledge, in a ravine) is not "underground": the surface
        // height can be a canopy or an overhang top. Then only the hollow test applies.
        bool skyOpen = !RockRoof(x, y, z, surface);
        bool deep = K.Pos.Y <= surface - 3 && !skyOpen;
        // In the Order's own shelter cave he is home, not trapped (live 0.8.45: men sleeping there dug stairs out of it).
        if (Sys.NearShelter(K.EntityId, K.Pos.XYZ, 16)) { trappedSince = -1; return; }
        int rim = deep ? surface : RimHeight(x, y, z);
        if (!deep && rim < 0) { trappedSince = -1; return; }
        digOutTargetY = rim;
        if (trappedSince < 0) { trappedSince = now; return; }
        if (now - trappedSince < Cfg.TrappedDigOutAfterSeconds) return;
        diggingOut = true; digOutDir = -1; digOutBlock = null;
        entity.World.Logger.Notification("[HolyOrder] knight {0} is trapped at {1}, {2:0} blocks under the surface; digging out", entity.EntityId, K.Pos.XYZ, surface - K.Pos.Y);
    }

    /// <summary>Is there earth or rock (not leaves, plants or water) overhead between his head and the surface?</summary>
    private bool RockRoof(int x, int y, int z, int surface)
    {
        var ba = entity.World.BlockAccessor; var p = new BlockPos(x, 0, z, 0);
        for (int yy = y + 2; yy <= Math.Min(surface + 1, y + 40); yy++)
        {
            p.Y = yy;
            var b = ba.GetBlock(p);
            if (b.Id == 0 || b.IsLiquid() || b.Replaceable >= 5000) continue;
            var m = b.BlockMaterial;
            if (m is EnumBlockMaterial.Leaves or EnumBlockMaterial.Plant or EnumBlockMaterial.Wood or EnumBlockMaterial.Snow) continue;
            return true;
        }
        return false;
    }

    private static readonly int[,] Dirs = { { 1, 0 }, { 0, 1 }, { -1, 0 }, { 0, -1 } };

    /// <summary>One tick of digging a stair upward. Returns true while he is busy with it (his order waits).</summary>
    private bool DigOut(float dt)
    {
        if (!diggingOut) return false;
        var world = entity.World; var ba = world.BlockAccessor;
        double now = world.ElapsedMilliseconds / 1000.0;
        int x = (int)Math.Floor(K.Pos.X), y = (int)Math.Floor(K.Pos.Y + 0.01), z = (int)Math.Floor(K.Pos.Z);
        int surface = Math.Max(digOutTargetY, 0);
        if (y >= surface - 1 && ba.GetBlock(new BlockPos(x, y + 1, z, 0)).Id == 0)
        {
            diggingOut = false; trappedSince = -1;
            world.Logger.Notification("[HolyOrder] knight {0} dug himself out at {1}", entity.EntityId, K.Pos.XYZ);
            return false;
        }
        if (now < digOutRetryAt) return true; // nothing he can break: he waits, and hungers
        StopMoving();

        // Choose the way up: towards home if he can, else whichever side he can actually dig.
        if (digOutDir < 0)
        {
            var home = Sys.HomeCenterOf(K.EntityId);
            var order = Enumerable.Range(0, 4).OrderBy(i => home == null ? i : -(Dirs[i, 0] * (home.X - K.Pos.X) + Dirs[i, 1] * (home.Z - K.Pos.Z))).ToList();
            digOutDir = order.FirstOrDefault(i => CanDigStep(x, y, z, i), -1);
            if (digOutDir < 0)
            {
                // Can't dig: climb through the cave instead, towards any higher floor (tried every 20 s).
                if (ClimbCave(x, y, z)) { digOutRetryAt = now + 20; return true; }
                digOutRetryAt = now + 60;
                world.Logger.Notification("[HolyOrder] knight {0} is trapped at {1} and has no tool that can break his way out", entity.EntityId, K.Pos.XYZ);
                return true;
            }
        }
        int dx = Dirs[digOutDir, 0], dz = Dirs[digOutDir, 1];
        // The stair: headroom above him, then the two blocks of the next step up.
        var need = new[] { new BlockPos(x, y + 2, z, 0), new BlockPos(x + dx, y + 1, z + dz, 0), new BlockPos(x + dx, y + 2, z + dz, 0), new BlockPos(x + dx, y + 3, z + dz, 0) }
            .Where(p => Solid(p)).ToList();
        if (need.Count > 0)
        {
            var p = need[0];
            if (digOutBlock == null || !digOutBlock.Equals(p))
            {
                var b = ba.GetBlock(p);
                if (b.IsLiquid()) { digOutDir = -1; return true; }
                var want = ToolForBlock(b, p);
                if (!SwapIntoHand(st => Weapons.ToolOf(st) == want) && !SwapIntoHand(st => Weapons.ToolOf(st) is EnumTool.Pickaxe or EnumTool.Shovel or EnumTool.Axe)
                    && !ByHand(b, p))
                { digOutDir = -1; digOutRetryAt = now + 20; return true; }
                digOutTimer = BreakSeconds(p);
                if (digOutTimer < 0) { digOutDir = -1; digOutRetryAt = now + 20; return true; } // too hard for what he holds
                digOutBlock = p.Copy();
                Face(p.ToVec3d().Add(0.5, 0.5, 0.5));
            }
            K.AnimManager.StartAnimation("hit");
            digOutTimer -= dt;
            if (digOutTimer > 0) return true;
            Harvest(digOutBlock, ba.GetBlock(digOutBlock));
            digOutBlock = null;
            return true;
        }
        // The step must have something to stand on: if it's open below, he fills it with spoil from his pack, as a player would.
        var floor = new BlockPos(x + dx, y, z + dz, 0);
        if (!Solid(floor) && !PlaceFromPack(floor)) { digOutDir = (digOutDir + 1) % 4; return true; }
        path.WalkTowards(new Vec3d(x + dx + 0.5, y + 1, z + dz + 0.5), Cfg.WalkSpeed, 0.3f, () => { }, () => { });
        return true;

        bool Solid(BlockPos p) { var b = ba.GetBlock(p); return b.Id != 0 && b.Replaceable < 5000 && !b.IsLiquid(); }
    }

    /// <summary>
    /// Walks out from where he stands in the four directions over the ground heights. Returns -1 if some direction
    /// lets him walk out (no step up of more than one block within 10 blocks); else the lowest wall top around him,
    /// which is the height a stair has to reach.
    /// </summary>
    private int RimHeight(int x, int y, int z)
    {
        int lowest = int.MaxValue;
        for (int d = 0; d < 4; d++)
        {
            int prev = y, top = -1;
            for (int i = 1; i <= 10; i++)
            {
                int h = Sys.Sense.GroundY(x + Dirs[d, 0] * i, z + Dirs[d, 1] * i);
                if (top < 0 && h - prev > 1) top = h; // a wall: how high does it go?
                else if (top >= 0) { if (h > top) top = h; else break; }
                if (top < 0) prev = h;
            }
            if (top < 0) return -1; // open this way
            lowest = Math.Min(lowest, top);
        }
        return lowest;
    }

    /// <summary>Blocks a player can break with an empty hand at the normal (slow) speed: earth, sand, gravel, leaves, snow.</summary>
    private bool ByHand(Block b, BlockPos p)
    {
        if (b.GetRequiredMiningTier(entity.World, p) > 0) return false;
        var mat = b.GetBlockMaterial(entity.World.BlockAccessor, p);
        return mat is EnumBlockMaterial.Soil or EnumBlockMaterial.Sand or EnumBlockMaterial.Gravel or EnumBlockMaterial.Leaves
            or EnumBlockMaterial.Snow or EnumBlockMaterial.Plant;
    }

    /// <summary>
    /// No tool for the rock around him: look for a way up through the cave itself. Picks the highest open standing
    /// spot he can see within 20 blocks and above him, and walks there by a real route; from there he tries again.
    /// </summary>
    private bool ClimbCave(int x, int y, int z)
    {
        var ba = entity.World.BlockAccessor; var rand = entity.World.Rand;
        Vec3d best = null; int bestY = y;
        for (int i = 0; i < 40; i++)
        {
            int cx = x + rand.Next(-20, 21), cz = z + rand.Next(-20, 21);
            for (int cy = y + 12; cy > bestY; cy--)
            {
                var feet = new BlockPos(cx, cy, cz, 0);
                if (!Open(feet) || !Open(feet.UpCopy())) continue;
                var under = ba.GetBlock(feet.DownCopy());
                if (under.Id == 0 || under.IsLiquid() || !under.SideSolid[BlockFacing.UP.Index]) continue;
                best = new Vec3d(cx + 0.5, cy, cz + 0.5); bestY = cy; break;
            }
        }
        if (best == null) return false;
        path.NavigateTo_Async(best, Cfg.WalkSpeed, 1.2f, () => { moving = false; }, () => { moving = false; }, () => { moving = false; }, 999, 0, null);
        moving = true; moveTarget = best;
        return true;

        bool Open(BlockPos p) { var b = ba.GetBlock(p); return b.Id == 0 || b.Replaceable >= 5000 && !b.IsLiquid(); }
    }

    private bool CanDigStep(int x, int y, int z, int dir)
    {
        var ba = entity.World.BlockAccessor;
        int dx = Dirs[dir, 0], dz = Dirs[dir, 1];
        foreach (var p in new[] { new BlockPos(x, y + 2, z, 0), new BlockPos(x + dx, y + 1, z + dz, 0), new BlockPos(x + dx, y + 2, z + dz, 0) })
        {
            var b = ba.GetBlock(p);
            if (b.Id == 0 || b.Replaceable >= 5000) continue;
            if (b.IsLiquid()) return false;
            if (ByHand(b, p)) continue; // soil, sand, gravel, leaves: a player scrapes through these bare-handed
            var want = ToolForBlock(b, p);
            var tool = Items.Slots(K.KnightInv.Inventory).FirstOrDefault(s => !s.Empty && (Weapons.ToolOf(s.Itemstack) == want || Weapons.ToolOf(s.Itemstack) == EnumTool.Pickaxe));
            if (tool == null) return false;
            int required = b.GetRequiredMiningTier(entity.World, p);
            if (required > 0 && tool.Itemstack.Collectible.GetToolTier(tool) < required) return false;
        }
        return true;
    }

    /// <summary>Places one block of soil, gravel or stone he carries (spoil from his digging) at pos. No block, no step.</summary>
    private bool PlaceFromPack(BlockPos pos)
    {
        var slot = Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry).FirstOrDefault(s => !s.Empty && s.Itemstack.Block is Block b && b.SideSolid.All
            && (b.BlockMaterial is EnumBlockMaterial.Soil or EnumBlockMaterial.Gravel or EnumBlockMaterial.Stone or EnumBlockMaterial.Sand));
        if (slot == null) return false;
        var block = slot.Itemstack.Block;
        entity.World.BlockAccessor.SetBlock(block.Id, pos);
        slot.TakeOut(1); slot.MarkDirty();
        return true;
    }

    /// <summary>
    /// Walking to one block to gather it and there's no way there: try the next block of that kind instead of
    /// abandoning the job (the order failed 753 times in ten minutes over unreachable leaves before this).
    /// </summary>
    private void OnNoPath()
    {
        if (storingCellar) { storingCellar = false; cellarDone = true; if (Order?.Kind == OrderKind.Eat) travelBlocked = true; Sys?.NoteFail("Store: no path to the cellar, to the chest instead"); return; }
        if (moveTarget != null) Sys?.NoteNoPathTo(K, moveTarget);
        // Whatever he was sent to do, a man below ground whose every route fails is trapped: start the dig-out clock
        // now (before, only some jobs reached it, and trapped men failed "Gather: no path" thousands of times).
        if (Order?.Kind != OrderKind.Fight) NoteNoPath();
        // No way home to rest: rest where he is (local 0.8.24: "Rest (a child at home): no path" x1264 in 5 min).
        if (Order?.Kind == OrderKind.Rest)
        {
            travelBlocked = true; StopMoving();
            if (Order.Target is V3 rt && !ReachedXZ(rt, 40)) { restStraight = true; restStraightTries = 0; Sys?.NoteFail("Rest: no path home from far out, walking straight"); return; }
            Sys?.NoteFail("Rest: no path home, resting here"); return;
        }
        // No way to the brother with the food: try another (each one he can't reach is skipped for two minutes).
        if (Order?.Kind == OrderKind.Eat && eatCarrier != 0) { noWayTo[eatCarrier] = entity.World.ElapsedMilliseconds + 120_000; eatCarrier = 0; StopMoving(); Sys?.NoteFail("Eat: no path to a brother with food, trying another"); return; }
        if (Order?.Kind == OrderKind.Eat && !travelBlocked) { travelBlocked = true; Sys?.NoteFail("Eat: no path to the camp"); return; }
        if (Order?.Kind is OrderKind.Scout or OrderKind.MoveTo && !fleeDirect) { fleeDirect = true; directTries = 0; Sys?.NoteFail($"{Order.Kind}: no path, walking straight"); return; }
        // A watch or patrol point he can't get to (a tree, the water): skip it and walk the next one.
        if (Order?.Kind == OrderKind.Patrol) { waypointIndex++; if (Order.Waypoints == null || waypointIndex >= Order.Waypoints.Count) Done(); return; }
        if (Order?.Kind == OrderKind.Fight) { fleeDirect = true; fleeDirectUntil = entity.World.ElapsedMilliseconds + 20_000; Sys?.NoteFail("Fight: no path, going straight"); return; }
        // On the way to a gathering ground he can't reach: look for the stuff where he is instead of giving up
        // (local 0.8.22: "Gather: no path" was the top failure, 93 in 5 min).
        // No road to where the Ranger saw it: first walk straight for it, as a scout does, a checked 48 blocks at a time
        // (bench08132: 27 of 32 reed/clay "none found" were men 40-312 blocks short of the spot, searching where they stood).
        if (Order?.Kind == OrderKind.Gather && phase == 0 && !travelBlocked && !gatherStraight) { gatherStraight = true; gatherStraightTries = 0; Sys?.NoteFail("Gather: no path to the ground, walking straight"); return; }
        if (Order?.Kind == OrderKind.Gather && phase == 0 && !travelBlocked) { travelBlocked = true; scanWait = 0; Sys?.NoteFail("Gather: no path to the ground, searching here"); return; }
        if (Order?.Kind == OrderKind.Fight) NoteNoPath();
        if (!SkipUnreachableWork()) Fail("no path");
    }

    private bool SkipUnreachableWork()
    {
        if (Order?.Kind != OrderKind.Gather || phase != 1 || workPos == null) return false;
        // The block is gone (another man took the loose stones; bench 0.8.175: Baldwin walking straight for an air
        // block): strike it off and take the next, no straight walk for nothing.
        if (entity.World.BlockAccessor.GetBlock(workPos)?.Id is null or 0)
        {
            badBlocks.Add($"{workPos.X},{workPos.Y},{workPos.Z}");
            phase = 0;
            return true;
        }
        // Still far from the block: it is the road that failed, not the block (bench 0.8.148: a reed bed 31 strong,
        // every reed struck off one after another from 60+ blocks away as each long route came back "no path").
        // Walk straight for it once before the block is given up.
        if (!gatherStraight && K.Pos.XYZ.SquareDistanceTo(workPos.ToVec3d()) > 16 * 16)
        {
            gatherStraight = true; gatherStraightTries = 0; StopMoving();
            Sys?.NoteFail("Gather: no road to the block, walking straight");
            if (Sys != null && Sys.ShouldLogSearch("noroad-" + Order.ResourceKind))
                entity.World.Logger.Notification("[HolyOrder] no road to block: {0} by {1} ({2}) at {3:0},{4:0},{5:0}; block {6} at {7},{8},{9}, {10:0} away, dy {11:0}; order target {12}",
                    Order.ResourceKind, K.GetName(), K.EntityId, K.Pos.X, K.Pos.Y, K.Pos.Z, entity.World.BlockAccessor.GetBlock(workPos).Code?.Path ?? "?",
                    workPos.X, workPos.Y, workPos.Z, Math.Sqrt(K.Pos.XYZ.SquareDistanceTo(workPos.ToVec3d())), workPos.Y - K.Pos.Y,
                    Order.Target is V3 gt ? $"{gt.X:0},{gt.Y:0},{gt.Z:0}" : "none");
            return true;
        }
        badBlocks.Add($"{workPos.X},{workPos.Y},{workPos.Z}");
        phase = 0;
        return true;
    }

    /// <summary>
    /// A move inside a fight: by the road while there is one; once the road search has failed, straight for it for 20 s
    /// before the pathfinder is tried again. Before, only the fall-back stance looked at that, and rally, skirmish and
    /// Ranger runs searched again every second (bench08130: "Fight: no path, going straight" x2096 in 5 min).
    /// </summary>
    private void FightMoveTo(V3 t, float speed, float dist)
    {
        if (fleeDirect && entity.World.ElapsedMilliseconds > fleeDirectUntil) fleeDirect = false;
        if (fleeDirect) StepTo(WorldSense.Vd(t), speed, dist);
        else MoveTo(t, speed, dist);
    }
    private long fleeDirectUntil;

    /// <summary>
    /// A man who isn't a Ranger heading more than 100 blocks from home: say why, once a minute (bench08159: Serf
    /// Gunther went from gathering beside Home to dead at a dragon's lair 195 blocks out in 5 minutes, on "Build:
    /// raise the Camp", with nothing in the log to say how).
    /// </summary>
    private void NoteFarTarget(Vec3d target, string how)
    {
        long now = entity.World.ElapsedMilliseconds;
        if (now < farLoggedAt) return;
        if (Sys.HomeCenterOf(K.EntityId) is not Vec3d home || target.HorizontalSquareDistanceTo(home.X, home.Z) < 100 * 100 || Sys.IsRanger(K.EntityId)) return;
        farLoggedAt = now + 60_000;
        entity.World.Logger.Notification("[HolyOrder] far target: {0} ({1}) at {2:0},{3:0},{4:0} heads {5} to {6:0},{7:0},{8:0}, {9:0} from home; order {10}:{11} phase {12}; fight {13}{14}",
            K.GetName(), K.EntityId, K.Pos.X, K.Pos.Y, K.Pos.Z, how, target.X, target.Y, target.Z,
            Math.Sqrt(target.HorizontalSquareDistanceTo(home.X, home.Z)), Order?.Kind.ToString() ?? "none", Order?.Reason ?? "", phase,
            Order?.Combat?.Stance.ToString() ?? "-", fleeDirect ? " (straight after no path)" : gatherStraight ? " (gather straight)" : "");
    }
    private long farLoggedAt;

    /// <summary>His last few orders, for the far-out line.</summary>
    private readonly Queue<string> orderTrail = new();
    private long farOutAt;

    /// <summary>
    /// "[HolyOrder] far out:" when a man who is no Ranger is himself 100+ from home (once every 2 min each), with his
    /// order and the orders before it. testkit08166: Young Raymond (a child, on "Rest: a child at home") fell down a
    /// shaft 210 from home; his target was home, so the far-target line never fired and nothing showed how he got out there.
    /// </summary>
    private void WatchFarOut()
    {
        long now = entity.World.ElapsedMilliseconds;
        if (now < farOutAt) return;
        farOutAt = now + 10_000;
        if (Sys.IsRanger(K.EntityId) || Sys.HomeCenterOf(K.EntityId) is not Vec3d home) return;
        double d = Math.Sqrt(home.HorizontalSquareDistanceTo(K.Pos.X, K.Pos.Z));
        // A child or a lady out past 60 on work (not fleeing): the work is dropped and the next order brings them home
        // (overnight 0.8.170/171: children 260-331 out on "Gather: roots to roast"; Bill: ladies and children stay at camp).
        if (d > 60 && Sys.NoFighting(K.EntityId) && Order != null && !Finished && Order.Kind is OrderKind.Gather or OrderKind.Scout or OrderKind.Hunt or OrderKind.Fish
            && Order.Target is V3 ot && (Math.Sqrt(home.HorizontalSquareDistanceTo(ot.X, ot.Z)) > 45 || travelBlocked || gatherStraight))
        {
            entity.World.Logger.Notification("[HolyOrder] too far for a child or lady: {0} ({1}) {2:0} from home on {3}:{4}, sent to {5:0},{6:0}; dropped",
                K.GetName(), K.EntityId, d, Order.Kind, Order.Reason, ot.X, ot.Z);
            Fail("too far from home");
            return;
        }
        if (d < 100) return;
        farOutAt = now + 120_000;
        entity.World.Logger.Notification("[HolyOrder] far out: {0} ({1}) at {2:0},{3:0},{4:0}, {5:0} from home; ground map y {6}; order {7}:{8} phase {9}; before: {10}",
            K.GetName(), K.EntityId, K.Pos.X, K.Pos.Y, K.Pos.Z, d, entity.World.BlockAccessor.GetTerrainMapheightAt(K.Pos.AsBlockPos),
            Order?.Kind.ToString() ?? "none", Order?.Reason ?? "", phase, orderTrail.Count == 0 ? "-" : string.Join(" <- ", orderTrail.Reverse()));
    }

    /// <summary>
    /// "[HolyOrder] no way:" with where he stands, where he was sent, how far, and what stops a straight line there: the
    /// first drop of more than 3 (and what lies at its foot), water, or the 48-block look ending first. Asked for by the
    /// tester (bench08161: reed and clay gathers failed "no way to the spot" 27 times in 5 minutes, no coordinates).
    /// Once a minute per kind.
    /// </summary>
    private void LogNoWay(string kind, V3 to)
    {
        if (!Sys.ShouldLogSearch(kind + "-noway")) return;
        var t = WorldSense.Vd(to);
        double dx = t.X - K.Pos.X, dz = t.Z - K.Pos.Z, len = Math.Sqrt(dx * dx + dz * dz);
        string block = "none within 48";
        if (len > 0.5)
        {
            double ux = dx / len, uz = dz / len;
            double d = FirstDrop(ux, uz, Math.Min(48, len), out int floor);
            if (d >= 0)
            {
                int bx = (int)Math.Floor(K.Pos.X + ux * d), bz = (int)Math.Floor(K.Pos.Z + uz * d);
                int foot = Sys.Sense.FloorBelow(bx, floor + 2, bz, 40);
                block = $"drop at {d:0.0} ({bx},{bz}: floor {floor} -> {foot}{(Sys.Sense.WaterAt(bx, bz) ? ", water" : "")}{(Sys.KnownDrop(bx, bz) ? ", known drop" : "")})";
            }
            else
            {
                for (double s2 = 1; s2 <= Math.Min(48, len); s2 += 1)
                    if (Sys.Sense.WaterAt((int)Math.Floor(K.Pos.X + ux * s2), (int)Math.Floor(K.Pos.Z + uz * s2))) { block = $"water at {s2:0}"; break; }
            }
        }
        entity.World.Logger.Notification("[HolyOrder] no way: {0} by {1} ({2}) at {3:0},{4:0},{5:0}; sent to {6:0},{7:0},{8:0}, {9:0} away; route blocked {10}, straight walk tried {11}; straight line: {12}",
            kind, K.GetName(), K.EntityId, K.Pos.X, K.Pos.Y, K.Pos.Z, to.X, to.Y, to.Z, len, travelBlocked, gatherStraight, block);
    }

    /// <summary>Short-range direct movement for combat footwork.</summary>
    private void StepTo(Vec3d target, float speed, float dist)
    {
        if (Riding) { RideTo(target, Math.Max(1.2f, dist)); return; }
        if (InBoat) return;
        target = SafeLine(target);
        NoteFarTarget(target, "straight");
        moveTarget = target;
        moving = true;
        path.WalkTowards(target, speed, dist, () => moving = false, () => moving = false);
    }

    /// <summary>
    /// A straight walk ignores the ground, and the pathfinder isn't there to stop him: men walked off cliff edges and
    /// into ravines and ended up 100 blocks down with no way out (live 0.8.29: 15 trapped at y=15..86). Cut the line
    /// short at the first drop of more than 3 blocks. Underground (already below the surface) the map heights mean
    /// nothing, so the line is left alone.
    /// </summary>
    private Vec3d SafeLine(Vec3d target)
    {
        double dx = target.X - K.Pos.X, dz = target.Z - K.Pos.Z, len = Math.Sqrt(dx * dx + dz * dz);
        if (len < 2) return target;
        double ux = dx / len, uz = dz / len;
        // Only the first 48 blocks are looked at, so he walks no farther than that on one look (bench08130: a scout's
        // straight walk past the checked stretch ended 29 blocks down a shaft). The caller re-issues the walk from there.
        if (len > 48) { target = new Vec3d(K.Pos.X + ux * 48, target.Y, K.Pos.Z + uz * 48); len = 48; }
        double d = FirstDrop(ux, uz, len, out int prev);
        if (d < 0) return target;
        double back = Math.Max(0, d - 1.5);
        if (back < 0.5) return K.Pos.XYZ.Clone(); // he stands at the lip: don't step off
        return new Vec3d(K.Pos.X + ux * back, prev, K.Pos.Z + uz * back);
    }

    /// <summary>
    /// How far along a straight line from where he stands the first drop of more than 3 blocks is (-1: none within len).
    /// The floor is found by looking down from his own level (bench0894: the height map reads a tree canopy or an
    /// overhang, not the ground he walks on). Half-block steps, and his body's width either side of the line (bench0868:
    /// whole-block samples stepped over a one-block shaft). A drop is measured from the highest floor of the last block
    /// and a half, not only the step before (bench08154: Ranger Osric ran off a ledge fleeing a warg; two 3-block steps
    /// half a block apart passed as two small drops). Underground the heights mean the same, so it holds there too.
    /// </summary>
    private double FirstDrop(double ux, double uz, double len, out int floorBefore)
    {
        int prev = (int)Math.Floor(K.Pos.Y) - 1;
        floorBefore = prev;
        int h1 = prev, h2 = prev, h3 = prev; // the floors of the last three samples (1.5 blocks)
        int steps = (int)(len * 2);
        for (int i = 1; i <= steps; i++)
        {
            double d = i * 0.5, px = K.Pos.X + ux * d, pz = K.Pos.Z + uz * d;
            int h = int.MaxValue;
            foreach (var (ox, oz) in new[] { (0.0, 0.0), (-uz * 0.4, ux * 0.4), (uz * 0.4, -ux * 0.4) })
                h = Math.Min(h, Sys.Sense.FloorBelow((int)Math.Floor(px + ox), prev + 2, (int)Math.Floor(pz + oz), 8));
            int top = Math.Max(h1, Math.Max(h2, h3));
            // A marked column only counts where the ground there steps down (testkit08166: flat ground by the chest, "floor
            // 113 -> 113, known drop", had been marked round a fall's landing and blocked every straight walk across it).
            if (top - h > 3 || (top - h > 1 && Sys.KnownDrop((int)Math.Floor(px), (int)Math.Floor(pz)))) { floorBefore = prev; return d; }
            h3 = h2; h2 = h1; h1 = h;
            prev = h;
        }
        floorBefore = prev;
        return -1;
    }

    private void StopMoving()
    {
        if (Riding) RideStop();
        else if (moving) path?.Stop();
        if (asyncPending) { asyncPending = false; asyncCancelled = true; } // a route still being searched: drop it when it lands
        moving = false;
        moveTarget = null;
    }

    private void Face(Vec3d at)
    {
        float yaw = (float)Math.Atan2(at.X - K.Pos.X, at.Z - K.Pos.Z);
        K.Pos.Yaw = yaw;
        K.BodyYaw = yaw;
    }

    private void Animate(string anim)
    {
        if (anim == currentAnim) return;
        if (currentAnim != null) K.AnimManager.StopAnimation(currentAnim);
        if (anim != null) K.AnimManager.StartAnimation(anim);
        currentAnim = anim;
    }

    // ------------------------------------------------------------------ patrol

    private void Patrol()
    {
        var wps = Order.Waypoints;
        if (wps == null || wps.Count == 0) { Done(); return; }
        var wp = wps[waypointIndex % wps.Count];
        if (Reached(wp, 2.5))
        {
            waypointIndex++;
            if (waypointIndex >= wps.Count) { Done(); return; }
        }
        else MoveTo(wp, Cfg.WalkSpeed, 1.5f);
    }

    // ------------------------------------------------------------------ gathering

    private float scanWait;
    private WorldSense.SearchStats firstStats;
    private BlockPos bankFor, bankStand;

    /// <summary>On his way to the gathering ground: by the road, or straight for it once the road search has failed.</summary>
    private void GatherWalk(V3 to)
    {
        if (!gatherStraight) { MoveTo(to, Cfg.WalkSpeed, 3); return; }
        if (moving) return;
        if (gatherStraightTries++ > 6) { travelBlocked = true; scanWait = 0; Sys?.NoteFail("Gather: straight walk stopped short, searching here"); return; }
        StepTo(WorldSense.Vd(to), Cfg.WalkSpeed, 3);
    }

    private void Gather(float dt)
    {
        string kind = Order.ResourceKind;
        var inv = K.KnightInv;
        if (inv.FreeCarrySlots() == 0 || gathered >= Math.Max(1, Order.Quantity))
        {
            if (Sys.ChestFor(K) != null && phase != 9) { phase = 9; }
            if (phase == 9) { StoreAndDone(); return; }
            Done();
            return;
        }

        switch (phase)
        {
            case 0: // find
            {
                // On the way to where he was sent, look about him only every few seconds, not every tick.
                var goal = travelBlocked ? null : Order.Target;
                if (goal is V3 far && !ReachedXZ(far, 6) && (scanWait -= dt) > 0) { GatherWalk(far); return; }
                // The searches of all the men share a budget each second; if it is spent he waits a moment.
                if (!Sys.Sense.TakeScan()) { scanWait = 0.3f + (float)entity.World.Rand.NextDouble() * 0.7f; return; }
                scanWait = 4;
                var near = goal is V3 t ? WorldSense.Vd(t) : K.Pos.XYZ;
                // Tall grass gives fibre only to a knife; without one he goes to the brown sedge, which gives it by hand.
                if (kind == "fiber" && !HasToolInPack(EnumTool.Knife)) kind = "sedge";
                workPos = Sys.Sense.FindNearest(kind, K.Pos.XYZ.SquareDistanceTo(near) < 24 * 24 ? K.Pos.XYZ : near, 20, badBlocks);
                firstStats = Sys.Sense.LastSearch;
                workPos ??= Sys.Sense.FindNearest(kind, K.Pos.XYZ, searchRing switch { 0 => 32, 1 => 48, _ => 64 }, badBlocks);
                if (workPos == null)
                {
                    if (goal is V3 tt && !ReachedXZ(tt, 6)) { GatherWalk(tt); return; }
                    // Every block he found is one he failed at before: forget those once and look again.
                    if (!badRetried && badBlocks.Count > 0 && (firstStats.Excluded > 0 || Sys.Sense.LastSearch.Excluded > 0)) { badRetried = true; badBlocks.Clear(); scanWait = 0; return; }
                    // Look further before giving up, as a player would (local 0.8.25: "none found" for sticks, fibre
                    // and tool stone within 32 blocks stalled the camp for 40 minutes).
                    if (searchRing < 2) { searchRing++; scanWait = 0; return; }
                    // bench08130: every reeds/clay gather "none found" at spots the Rangers reported. Say why, once a minute per kind.
                    if (kind is "reeds" or "clay" && Sys.ShouldLogSearch(kind))
                    {
                        var st = Sys.Sense.LastSearch;
                        entity.World.Logger.Notification("[HolyOrder] none found: {0} by {1} at {2:0},{3:0},{4:0}; sent to {5}; {6:0} from it; route blocked {7}; last search matched {8}, excluded {9}, unreachable {10}, all in pits {11}, cached empty {12}; near search matched {13}, excluded {14}, unreachable {15}, pits {16}, cached {17}; straight walk tried {18}",
                            kind, K.EntityId, K.Pos.X, K.Pos.Y, K.Pos.Z, Order.Target is V3 tg ? $"{tg.X:0},{tg.Y:0},{tg.Z:0}" : "nowhere",
                            Order.Target is V3 tg2 ? K.Pos.XYZ.DistanceTo(WorldSense.Vd(tg2)) : -1, travelBlocked, st.Matched, st.Excluded, st.Unreachable, st.PitOnly, st.Cached,
                            firstStats.Matched, firstStats.Excluded, firstStats.Unreachable, firstStats.PitOnly, firstStats.Cached, gatherStraight);
                    }
                    // Standing at the spot he was sent to and nothing of the kind within 20: it has been dug or cut out
                    // (bench08133: clay "matched 0" two blocks from a bank by the shelter, the bank long since dug).
                    // Said so, the spot is given up at once instead of after three more trips.
                    // Sent to look about home (no spot known: 0.8.158) is a search, not a spot: nothing there is "none found"
                    // (bench08158: 9 of 22 "spot empty" lines were Home's own block, air over forest floor).
                    bool aboutHome = Order.Target is V3 ah && Sys.HomeCenterOf(K.EntityId) is Vec3d hc0 && Math.Abs(hc0.X - ah.X) < 3 && Math.Abs(hc0.Z - ah.Z) < 3;
                    if (!aboutHome && Order.Target is V3 sent && ReachedXZ(sent, 8) && firstStats.Matched == 0 && !firstStats.Cached)
                    {
                        // What is at the reported block now (bench 0.8.150: Ranger reed/clay spots matched 0 from 4-6 away
                        // run after run; was it never there, cut/dug since, or a different code?).
                        if (kind is "reeds" or "clay" && Sys.ShouldLogSearch(kind + "-spot"))
                        {
                            var ba = entity.World.BlockAccessor;
                            var sp = new BlockPos((int)Math.Floor(sent.X), (int)Math.Floor(sent.Y), (int)Math.Floor(sent.Z), 0);
                            string At(int dy) { var q = sp.AddCopy(0, dy, 0); var b = ba.GetBlock(q); var f = ba.GetBlock(q, BlockLayersAccess.Fluid); return $"{b.Code}{(f.Id != 0 ? "+" + f.Code : "")} ({Sys.Sense.KindOf(b) ?? "-"})"; }
                            entity.World.Logger.Notification("[HolyOrder] spot empty: {0} at {1},{2},{3}; he stands at {4:0.0},{5:0.0},{6:0.0}; block there now: y+1 {7}; y {8}; y-1 {9}",
                                kind, sp.X, sp.Y, sp.Z, K.Pos.X, K.Pos.Y, K.Pos.Z, At(1), At(0), At(-1));
                        }
                        Fail("spot empty"); return;
                    }
                    // Never got there (no road, straight walk stopped short): that says nothing about the spot, so not
                    // "none found", which strikes the spot off at once and counts the kind as searched for in vain
                    // (bench 0.8.148: reed and clay spots the Rangers had found given up by men who never reached them).
                    if (!aboutHome && Order.Target is V3 notThere && !ReachedXZ(notThere, 12)) { LogNoWay(kind, notThere); Fail("no way to the spot"); return; }
                    Fail("none found"); return;
                }
                EquipToolFor(kind);
                phase = 1;
                break;
            }
            case 1: // walk there
            {
                var c = workPos.ToVec3d().Add(0.5, 0, 0.5);
                // Up to 3 blocks overhead counts as in reach (low branches); walk to the ground under it, not into the air.
                var stand = Sys.Sense.StandBelow(workPos) ?? workPos;
                // In the water (reeds): from the bank, at arm's length.
                bool wet = entity.World.BlockAccessor.GetBlock(stand, BlockLayersAccess.Fluid) is { } fl && fl.IsLiquid();
                if (wet)
                {
                    if (bankFor == null || !bankFor.Equals(workPos)) { bankFor = workPos.Copy(); bankStand = Sys.Sense.DryStandNear(workPos); }
                    if (bankStand != null) stand = bankStand;
                }
                double reach = workPos.Y > stand.Y || wet ? 3.8 : 2.8;
                if (K.Pos.XYZ.SquareDistanceTo(c) < reach * reach) { StopMoving(); ToolUpFor(entity.World.BlockAccessor.GetBlock(workPos), workPos); phase = 2; timer = BreakSeconds(workPos); Face(c); break; }
                var standAt = WorldSense.V(stand.ToVec3d().Add(0.5, 0, 0.5));
                if (gatherStraight && K.Pos.XYZ.SquareDistanceTo(c) > 10 * 10)
                {
                    // Neither road nor straight walk gets him there: the place is out of reach, not this one block
                    // (bench08150: 109 clay blocks struck off one by one on a rise he couldn't climb).
                    if (gatherStraightTries > 6) { if (Order.Target is V3) { Fail("no way to the spot"); return; } badBlocks.Add($"{workPos.X},{workPos.Y},{workPos.Z}"); gatherStraightTries = 0; phase = 0; break; }
                    GatherWalk(standAt);
                }
                else MoveTo(standAt, Cfg.WalkSpeed, 2f);
                if (Failure != null) { badBlocks.Add($"{workPos.X},{workPos.Y},{workPos.Z}"); Finished = false; Failure = null; phase = 0; }
                break;
            }
            case 2: // work the block (takes as long as it would take a player with this tool)
            {
                var block = entity.World.BlockAccessor.GetBlock(workPos);
                if (!WorldSense.KindFits(Sys.Sense.KindOf(block), kind) || (kind == "food" && !Sys.Sense.FoodReady(workPos, block))) { phase = 3; timer = 2; break; }
                if (timer < 0) { badBlocks.Add($"{workPos.X},{workPos.Y},{workPos.Z}"); phase = 0; break; } // can't mine with this tool tier
                K.AnimManager.StartAnimation("hit");
                timer -= dt;
                if (timer > 0) break;
                gathered += Harvest(workPos, block);
                phase = 3; timer = 2.5f;
                break;
            }
            case 3: // pick up drops lying around (felled trees drop everything)
                timer -= dt;
                PickUpNearby(6);
                if (timer <= 0) phase = 0;
                break;
            case 9: break;
        }
    }

    private bool HasToolInPack(EnumTool tool) =>
        K.RightHandItemSlot?.Itemstack?.Collectible.Tool == tool
        || Items.Slots(K.KnightInv.Inventory, 0).Any(s => !s.Empty && s.Itemstack.Collectible.Tool == tool);

    private void EquipToolFor(string kind)
    {
        EnumTool? tool = kind switch
        {
            "wood" => EnumTool.Axe,
            "rock" or "ore" => EnumTool.Pickaxe,
            "clay" or "sand" or "gravel" => EnumTool.Shovel,
            "fiber" or "reeds" => EnumTool.Knife,
            "roots" => EnumTool.Shovel,
            _ => null
        };
        if (tool != null) SwapIntoHand(s => Weapons.ToolOf(s) == tool);
    }

    /// <summary>Seconds to break a block, same formula as the player: resistance / tool mining speed (trees scale with size).</summary>
    private float BreakSeconds(BlockPos pos)
    {
        var world = entity.World;
        var block = world.BlockAccessor.GetBlock(pos);
        if (block.GetBehavior<BlockBehaviorHarvestable>() != null) return 1.2f;
        var slot = K.RightHandItemSlot;
        int required = block.GetRequiredMiningTier(world, pos);
        int tier = slot?.Itemstack?.Collectible.GetToolTier(slot) ?? 0;
        if (required > 0 && tier < required) return -1;
        float speed = 1;
        var mat = block.GetBlockMaterial(world.BlockAccessor, pos);
        var speeds = slot?.Itemstack?.Collectible.GetMiningSpeeds(slot);
        if (speeds != null && speeds.TryGetValue(mat, out float s)) speed = s * GlobalConstants.ToolMiningSpeedModifier;
        float resistance = block.GetResistance(world.BlockAccessor, pos);
        if (slot?.Itemstack?.Collectible is ItemAxe axe && mat == EnumBlockMaterial.Wood)
        {
            axe.FindTree(world, pos, out int baseResistance, out _);
            resistance *= (float)Math.Max(1, Math.Sqrt(baseResistance / 1.45));
        }
        return Math.Max(0.3f, resistance / Math.Max(0.1f, speed));
    }

    private int Harvest(BlockPos pos, Block block)
    {
        var world = entity.World;
        var slot = K.RightHandItemSlot;
        int got = 0;

        // A 1.22 berry bush: picking takes the fruit and leaves the bush (it ripens again). Same yield roll the game
        // uses for an animal feeding on it (ConsumeOnePortion: drops at the bush, bush back to "mature").
        var bush = world.BlockAccessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorFruitingBush>();
        if (bush != null)
        {
            if (bush.BState?.Growthstate != EnumFruitingBushGrowthState.Ripe) return 0;
            bush.ConsumeOnePortion(K);
            return PickUpNearby(3);
        }

        var harvestable = block.GetBehavior<BlockBehaviorHarvestable>();
        if (harvestable?.harvestedStacks != null)
        {
            foreach (var drop in harvestable.harvestedStacks)
            {
                var st = drop?.GetNextItemStack();
                if (st == null) continue;
                got += st.StackSize;
                GiveOrDrop(st);
            }
            // harvestedBlockCode is private in 1.22; read it by reflection so we can swap the bush to its picked state.
            var code = typeof(BlockBehaviorHarvestable).GetField("harvestedBlockCode", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(harvestable) as AssetLocation;
            var after = code != null ? world.GetBlock(code) : null;
            if (after != null) world.BlockAccessor.SetBlock(after.Id, pos);
            else world.BlockAccessor.SetBlock(0, pos); // unknown picked state: the plant is consumed
            return got;
        }

        var sel = new BlockSelection { Position = pos.Copy(), Face = BlockFacing.UP, HitPosition = new Vec3d(0.5, 0.5, 0.5) };
        if (slot?.Itemstack?.Collectible is ItemAxe axe && block.BlockMaterial == EnumBlockMaterial.Wood && block.Code.Path.StartsWith("log"))
        {
            axe.OnBlockBrokenWith(world, K, slot, sel); // fells the tree exactly like for a player; drops land as items
            slot.MarkDirty();
            return 1;
        }

        var drops = (block.GetDrops(world, pos, null) ?? Array.Empty<ItemStack>()).ToList();
        // Drops the game gives only to a tool in the breaker's hand (tall grass -> dry grass with a knife or scythe):
        // GetDrops without a player skips them all, so a knight with a knife got nothing from grass (0.8.35 and before).
        EnumTool? held = slot?.Itemstack?.Collectible.Tool;
        if (held != null && block.Drops != null)
            foreach (var d in block.Drops)
                if (d?.Tool == held && d.GetNextItemStack(1) is ItemStack ts) drops.Add(ts);
        // A reed cut with a knife (or scythe/sickle) leaves its stalk ("-harvested-"), which grows back and later gives
        // the root; pulled by hand the plant is gone. Same rule as BlockReeds.OnBlockBroken for a player.
        Block cutTo = null;
        if (block is BlockReeds && block.Variant["state"] == "normal" && held is EnumTool.Knife or EnumTool.Sickle or EnumTool.Scythe)
            cutTo = world.GetBlock(block.CodeWithVariants(new[] { "habitat", "state" }, new[] { "land", "harvested" }));
        world.BlockAccessor.SetBlock(cutTo?.BlockId ?? 0, pos);
        world.BlockAccessor.TriggerNeighbourBlockUpdate(pos);
        if (block.Sounds != null) world.PlaySoundAt(block.Sounds.GetBreakSound(null), pos, 0);
        foreach (var d in drops) { got += d.StackSize; GiveOrDrop(d); }
        if (slot?.Itemstack != null && slot.Itemstack.Collectible.Tool != null)
        {
            slot.Itemstack.Collectible.DamageItem(world, K, slot, 1);
            slot.MarkDirty();
        }
        return got;
    }

    private void GiveOrDrop(ItemStack st)
    {
        var left = Items.Give(Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry), st, entity.World);
        if (left != null) entity.World.SpawnItemEntity(left, K.Pos.XYZ);
    }

    private int PickUpNearby(float range)
    {
        int n = 0;
        foreach (var e in entity.World.GetEntitiesAround(K.Pos.XYZ, range, 3, e => e is EntityItem ei && ei.Alive && ei.Itemstack != null))
        {
            var ei = (EntityItem)e;
            if (K.Pos.XYZ.SquareDistanceTo(ei.Pos.XYZ) > 2.2 * 2.2) { StepTo(ei.Pos.XYZ, Cfg.WalkSpeed, 1f); continue; }
            var stack = ei.Itemstack.Clone();
            int before = stack.StackSize;
            var left = Items.Give(Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry), stack, entity.World);
            if (left == null) ei.Die(EnumDespawnReason.PickedUp);
            else { ei.Itemstack.StackSize = left.StackSize; }
            n += before - (left?.StackSize ?? 0);
        }
        gathered += n;
        return n;
    }

    // ------------------------------------------------------------------ hunting

    private void Hunt(float dt)
    {
        var target = Order.TargetEntityId is long id ? entity.World.GetEntityById(id) : null;
        if (phase == 0) { phase = 1; huntChase = 0; Tally("hunts started"); }
        if (target == null || !target.Alive)
        {
            if (phase < 5) { phase = 5; timer = 6; butcherLeft = -1; scavenged = null; if (target != null) Tally("kills"); }
            // Butcher the carcass with a knife (that is where meat and hide come from; a kill drops nothing).
            if (target != null && Butcher(target, dt)) return;
            // Then any other unbutchered carcass close by (wolves' kills, a beast that died of its wounds).
            scavenged ??= entity.World.GetEntitiesAround(K.Pos.XYZ, 16, 4, e => !e.Alive && e != target
                && e.GetBehavior<EntityBehaviorHarvestable>() is EntityBehaviorHarvestable hv && !hv.IsHarvested && !hv.DropsGenerated).FirstOrDefault() ?? target;
            if (scavenged != null && scavenged != target && Butcher(scavenged, dt)) return;
            timer -= dt;
            PickUpNearby(8);
            if (timer <= 0) Done();
            return;
        }
        // A beast in a paddock: through the gate, not into the fence.
        if (PenOf(target.Pos.X, target.Pos.Z) != PenOf(K.Pos.X, K.Pos.Z)) { MoveTo(WorldSense.V(target.Pos), Cfg.RunSpeed, 1.5f); return; }
        // A beast that outruns him is let go after a while, so he can be sent after one he can catch (a man on foot
        // doesn't run down a deer; he waits for one that's grazing near, or a slow pig or hen).
        huntChase += dt;
        if (huntChase > 90 && K.Pos.XYZ.DistanceTo(target.Pos.XYZ) > 6) { Tally("prey got away"); Fail("it got away"); return; }
        // A bowman stalks (at a walk, so as not to start it) to within a long bowshot and shoots from there, rather than
        // running it down: game is taken from ambush. Once it is hit and bolts, or comes at him, it is as any fight.
        // bench08133: two kitted Rangers died hunting, to pigs and a bear, one with his flint knife in hand. A big beast
        // (not the prey) that comes for him ends the hunt: the fight is the Grand Master's (Ranger skirmish, battle) to
        // order, not a hunter's to stand in with a knife.
        var myHp = K.GetBehavior<EntityBehaviorHealth>();
        if (myHp != null && entity.World.GetEntitiesAround(K.Pos.XYZ, 8, 4, e => e != target && e.Alive && e is EntityAgent && e is not EntityKnight && e is not EntityPlayer
                && !e.Code.Path.Contains("tamed") && !e.WatchedAttributes.HasAttribute("ownedby")
                && new[] { "bear", "wolf", "hyena", "boar", "pig-wild-male", "warg", "lion", "tiger", "troll", "dragon", "drake" }.Any(w => e.Code.Path.Contains(w))
                && e.GetBehavior<EntityBehaviorHealth>() is { } eh && eh.MaxHealth > myHp.MaxHealth * 1.5f).Length > 0)
        { Tally("hunts broken off"); Fail("a beast came on him"); return; }
        if (BowFirst())
        {
            double hd = K.Pos.XYZ.DistanceTo(target.Pos.XYZ);
            if (hd > 16 || !Sys.Sense.CanSee(K, target)) { StepTo(target.Pos.XYZ, Cfg.WalkSpeed, 14); drawTimer = 0; return; }
            if (hd > CloseQuarters) { Shoot(target, dt, fromHere: true); return; }
            // It has turned and is on him (a wounded pig charges): a bowman gives ground and shoots again rather than
            // knife it, while he is sound; hurt, he lets it go.
            // testkit08159: Ranger Hermann killed hunting a bighorn ram (19 hp, butts hard once hurt). Game his size or
            // bigger that has turned on him is never knifed: he gives ground by a way with no drop, and lets it go once
            // it has cost him a quarter of his health.
            bool stoutPrey = (target.GetBehavior<EntityBehaviorHealth>()?.MaxHealth ?? 0) >= 15;
            if (myHp != null && myHp.Health < myHp.MaxHealth * (stoutPrey ? 0.75f : 0.5f)) { Tally("prey got away"); Fail("it turned on him: he lets it go"); return; }
            if (stoutPrey || entity.World.ElapsedMilliseconds - K.LastBittenMs > 1500)
            {
                StepTo(KiteSpot(target, 0), Cfg.RunSpeed, 0.6f);
                drawTimer = 0;
                return;
            }
        }
        Attack(target, dt, chase: true);
    }

    // ------------------------------------------------------------------ skirmish (Rangers)

    private Vec3d kiteSpot, coverSpot;
    private double kiteUntil, coverUntil;
    private long coverFor;

    /// <summary>A spot within 4 blocks, no nearer the foe, with cover beside it and a clear shot; null if where he stands is as good.</summary>
    private Vec3d CoverSpot(Entity foe)
    {
        var me = K.Pos.XYZ;
        int myGround = Sys.Sense.GroundY((int)Math.Floor(me.X), (int)Math.Floor(me.Z));
        double here = CoverScore(me.X, myGround, me.Z, foe), foeDist = me.DistanceTo(foe.Pos.XYZ);
        Vec3d best = null; double bestScore = here + 1;
        for (int dx = -4; dx <= 4; dx++)
            for (int dz = -4; dz <= 4; dz++)
            {
                if (dx * dx + dz * dz > 16 || dx == 0 && dz == 0) continue;
                double x = Math.Floor(me.X) + dx + 0.5, z = Math.Floor(me.Z) + dz + 0.5;
                if (Math.Sqrt((x - foe.Pos.X) * (x - foe.Pos.X) + (z - foe.Pos.Z) * (z - foe.Pos.Z)) < foeDist - 1) continue;
                int g = Sys.Sense.GroundY((int)Math.Floor(x), (int)Math.Floor(z));
                if (g < 0 || Math.Abs(g - myGround) > 2) continue;
                double sc = CoverScore(x, g, z, foe) - Math.Sqrt(dx * dx + dz * dz) * 0.2;
                if (sc > bestScore) { bestScore = sc; best = new Vec3d(x, g + 1, z); }
            }
        return best;
    }

    /// <summary>
    /// Bill (12-09): Rangers are skirmishers. Keep range and shoot; when the foe closes, give ground to a better spot
    /// (higher if there is one, a little to his own side so the team is spread and one beast can't pin them all) and shoot
    /// again; a blade only when it is on him. With a fall-back point: shoot while falling back toward it.
    /// </summary>
    private void Skirmish(Entity target, CombatOrder c, float dt)
    {
        double now = entity.World.ElapsedMilliseconds / 1000.0;
        bool bow = BowFirst() || Weapons.Profile(K, K.RightHandItemSlot).CanShoot;
        if (target == null || !target.Alive)
        {
            if (c.FallBackTo is V3 home && !Reached(home, 4)) FightMoveTo(home, Cfg.RunSpeed, 3); else StopMoving();
            return;
        }
        double d = K.Pos.XYZ.DistanceTo(target.Pos.XYZ);
        // On him: no room to draw. Blade out (a knife will do) and fight it off; his team is shooting it meanwhile.
        // Within 3.5 he never shoots (bench08102: Rangers shot themselves at close, low raccoons): blade, or bow-butt if he has nothing else.
        // bench08105: 4 Rangers died knifing a raccoon or fox. Against a small beast that has not bitten him in the last 4 s
        // he keeps backing off and lets the team's arrows do it; only once it has its teeth in him does the blade come out.
        bool smallFoe = (target.GetBehavior<EntityBehaviorHealth>()?.MaxHealth ?? 99) <= 22.5f;
        bool bitten = entity.World.ElapsedMilliseconds - K.LastBittenMs < 4000 && K.LastBittenMs > 0;
        // bench08108: 6 of 9 dead Rangers died knife in hand against a fox or wolf at ~3 hp. Below half health he keeps
        // giving ground even when bitten and leaves the kill to his team's arrows (guess: better odds than a knife at 3 hp).
        var hpB = K.GetBehavior<EntityBehaviorHealth>();
        bool low = hpB != null && hpB.MaxHealth > 0 && hpB.Health / hpB.MaxHealth < 0.5f;
        if (d < CloseQuarters && bow && smallFoe && (!bitten || low))
        {
            if (kiteSpot == null || now > kiteUntil || K.Pos.XYZ.HorizontalSquareDistanceTo(kiteSpot.X, kiteSpot.Z) < 1.5 * 1.5)
            { kiteSpot = KiteSpot(target, c.SlotOffset.X); kiteUntil = now + 2.5; }
            drawTimer = 0;
            StepTo(kiteSpot, Cfg.RunSpeed, 0.8f);
            return;
        }
        if (d < CloseQuarters || !bow && c.FallBackTo == null) { kiteSpot = null; Attack(target, dt, chase: !bow); return; }
        bool falling = c.FallBackTo is V3 fb && !Reached(fb, 6);
        // Too close to draw (or he is to fall back and it is not yet in bowshot): give ground.
        if (d < 8 || falling && (d > 24 || !Sys.Sense.CanSee(K, target)))
        {
            if (kiteSpot == null || now > kiteUntil || K.Pos.XYZ.HorizontalSquareDistanceTo(kiteSpot.X, kiteSpot.Z) < 1.5 * 1.5)
            {
                kiteSpot = falling ? StepToward(WorldSense.Vd(c.FallBackTo!.Value), target, c.SlotOffset.X) : KiteSpot(target, c.SlotOffset.X);
                kiteUntil = now + 2.5;
            }
            drawTimer = 0;
            StepTo(kiteSpot, Cfg.RunSpeed, 0.8f);
            return;
        }
        kiteSpot = null;
        if (!bow) { if (falling) FightMoveTo(c.FallBackTo!.Value, Cfg.RunSpeed, 3); else StopMoving(); return; }
        // Time in hand (it is well off): to cover within a few steps if there is some and he is not in it, then shoot.
        if (!falling && d > 12)
        {
            if (coverFor != target.EntityId || now > coverUntil)
            {
                coverFor = target.EntityId; coverUntil = now + 6;
                coverSpot = CoverSpot(target);
            }
            if (coverSpot != null && K.Pos.XYZ.HorizontalSquareDistanceTo(coverSpot.X, coverSpot.Z) > 0.8 * 0.8) { drawTimer = 0; StepTo(coverSpot, Cfg.RunSpeed, 0.4f); return; }
        }
        Shoot(target, dt, fromHere: true);
    }

    /// <summary>A spot about 7 blocks off, away from the foe, preferring higher ground and his own side (lateral: -1 left .. +1 right).</summary>
    private Vec3d KiteSpot(Entity foe, double lateral)
    {
        var me = K.Pos.XYZ;
        double ax = me.X - foe.Pos.X, az = me.Z - foe.Pos.Z, len = Math.Sqrt(ax * ax + az * az);
        if (len < 0.01) { double r = entity.World.Rand.NextDouble() * Math.PI * 2; ax = Math.Cos(r); az = Math.Sin(r); len = 1; }
        ax /= len; az /= len;
        int myGround = Sys.Sense.GroundY((int)Math.Floor(me.X), (int)Math.Floor(me.Z));
        Vec3d best = null; double bestScore = double.NegativeInfinity;
        double bias = Math.Clamp(lateral, -1, 1) * 30;
        for (int a = -75; a <= 75; a += 15)
        {
            double rad = (a + bias) * Math.PI / 180, dx = ax * Math.Cos(rad) - az * Math.Sin(rad), dz = ax * Math.Sin(rad) + az * Math.Cos(rad);
            double x = me.X + dx * 7, z = me.Z + dz * 7;
            int g = Sys.Sense.GroundY((int)Math.Floor(x), (int)Math.Floor(z));
            if (g < 0) continue;
            int dy = g - myGround;
            if (dy > 3 || dy < -3) continue; // a cliff he can't climb or a drop that would hurt him
            double score = Math.Sqrt((x - foe.Pos.X) * (x - foe.Pos.X) + (z - foe.Pos.Z) * (z - foe.Pos.Z)) + dy * 1.5 - Math.Abs(a) * 0.02
                           + CoverScore(x, g, z, foe);
            // Nor a run with a drop on the way or just past the spot (bench08154: Osric, fleeing a warg, ran off a ledge
            // the height map at the end of the run did not show). Checked only for a spot that would win.
            if (score > bestScore && FirstDrop(dx, dz, 8.5, out _) < 0) { bestScore = score; best = new Vec3d(x, me.Y + dy, z); }
        }
        // Nowhere clear to run: he holds where he is (and fights) rather than run at a drop.
        return best ?? (FirstDrop(ax, az, 7, out _) >= 0 ? me.Clone() : new Vec3d(me.X + ax * 6, me.Y, me.Z + az * 6));
    }

    /// <summary>
    /// How good a spot is to shoot from (Bill: cover). A trunk or rock beside him at chest height, on the side toward the
    /// foe or just off it, is cover he can lean out from: +4. A clear eye line to the foe is needed to shoot at all: -6
    /// without one. Wading in water is bad footing: -5.
    /// </summary>
    private double CoverScore(double x, int ground, double z, Entity foe)
    {
        int bx = (int)Math.Floor(x), bz = (int)Math.Floor(z), y = ground + 1;
        double fx = foe.Pos.X - x, fz = foe.Pos.Z - z, fl = Math.Max(0.01, Math.Sqrt(fx * fx + fz * fz));
        fx /= fl; fz /= fl;
        double score = 0;
        // The blocks on the foe's side: straight at it, and half left/right of it.
        foreach (var (ox, oz) in new[] { (fx, fz), (fx * 0.7 - fz * 0.7, fz * 0.7 + fx * 0.7), (fx * 0.7 + fz * 0.7, fz * 0.7 - fx * 0.7), (-fz, fx), (fz, -fx) })
            if (Sys.Sense.Cover((int)Math.Floor(x + ox * 1.1), y, (int)Math.Floor(z + oz * 1.1))) { score += 4; break; }
        var eye = new Vec3d(x, y + 0.6, z);
        if (!Sys.Sense.LineClear(eye, foe.Pos.XYZ.Add(0, (foe.LocalEyePos?.Y ?? 1) * 0.8, 0))) score -= 6;
        if (Sys.Sense.WaterAt(bx, bz)) score -= 5;
        return score;
    }

    private Vec3d runSpot;
    private double runUntil;
    private bool runSwim;

    /// <summary>
    /// A Ranger running from something too strong for him (Bill: line of sight, water). Every few seconds he picks where
    /// to make for, out of the way the Grand Master sent him:
    /// - water within 25 the far side of which is land: he swims across (beasts that won't follow are left on the bank;
    ///   which beasts swim is the game's, not his to know: a guess that it helps);
    /// - else a spot 12-22 out with no eye line from the beast (behind a rise, rocks or trunks): out of sight, then away;
    /// - else straight for the fall-back point.
    /// </summary>
    private void RangerRun(Entity foe, CombatOrder c)
    {
        double now = entity.World.ElapsedMilliseconds / 1000.0;
        if (runSpot == null || now > runUntil || K.Pos.XYZ.HorizontalSquareDistanceTo(runSpot.X, runSpot.Z) < 2 * 2)
        {
            (runSpot, runSwim) = EscapeSpot(foe, c.FallBackTo is V3 fb ? WorldSense.Vd(fb) : null);
            runUntil = now + (runSwim ? 12 : 3);
        }
        // Across water there is no road: he swims straight for the far bank.
        if (runSwim) StepTo(runSpot, Cfg.RunSpeed, 1.5f); // straight, with the drop check (a bank can be a cliff)
        else FightMoveTo(WorldSense.V(runSpot), Cfg.RunSpeed, 1.5f);
    }

    private (Vec3d spot, bool swim) EscapeSpot(Entity foe, Vec3d fallBack)
    {
        var me = K.Pos.XYZ;
        double ax = me.X - foe.Pos.X, az = me.Z - foe.Pos.Z, al = Math.Max(0.01, Math.Sqrt(ax * ax + az * az));
        ax /= al; az /= al;
        // Lean toward the fall-back point if it is roughly away.
        if (fallBack != null)
        {
            double bx = fallBack.X - me.X, bz = fallBack.Z - me.Z, bl = Math.Sqrt(bx * bx + bz * bz);
            if (bl > 4 && (bx * ax + bz * az) / bl > 0) { ax = ax + bx / bl * 0.5; az = az + bz / bl * 0.5; double l = Math.Sqrt(ax * ax + az * az); ax /= l; az /= l; }
        }
        var foeEye = foe.Pos.XYZ.Add(0, (foe.LocalEyePos?.Y ?? 1) * 0.8, 0);
        // 1. Water to swim across.
        for (int a = -60; a <= 60; a += 20)
        {
            double r = a * Math.PI / 180, dx = ax * Math.Cos(r) - az * Math.Sin(r), dz = ax * Math.Sin(r) + az * Math.Cos(r);
            int enter = -1;
            for (int d = 2; d <= 25 && enter < 0; d++)
                if (Sys.Sense.WaterAt((int)Math.Floor(me.X + dx * d), (int)Math.Floor(me.Z + dz * d))) enter = d;
            if (enter < 0) continue;
            for (int d = enter + 1; d <= enter + 40; d++)
            {
                int x = (int)Math.Floor(me.X + dx * d), z = (int)Math.Floor(me.Z + dz * d);
                if (Sys.Sense.WaterAt(x, z)) continue;
                int g = Sys.Sense.GroundY(x, z);
                if (g < 0) break;
                if (d - enter >= 3) return (new Vec3d(x + 0.5 + dx * 2, g + 1, z + 0.5 + dz * 2), true); // a real crossing, not a puddle
                break;
            }
        }
        // 2. Out of its sight.
        Vec3d best = null; double bestScore = double.NegativeInfinity;
        int myGround = Sys.Sense.GroundY((int)Math.Floor(me.X), (int)Math.Floor(me.Z));
        foreach (int dist in new[] { 12, 17, 22 })
            for (int a = -70; a <= 70; a += 14)
            {
                double r = a * Math.PI / 180, dx = ax * Math.Cos(r) - az * Math.Sin(r), dz = ax * Math.Sin(r) + az * Math.Cos(r);
                double x = me.X + dx * dist, z = me.Z + dz * dist;
                int g = Sys.Sense.GroundY((int)Math.Floor(x), (int)Math.Floor(z));
                if (g < 0 || Math.Abs(g - myGround) > 6 || Sys.Sense.WaterAt((int)Math.Floor(x), (int)Math.Floor(z))) continue;
                bool hidden = !Sys.Sense.LineClear(new Vec3d(x, g + 1.6, z), foeEye);
                double score = (hidden ? 15 : 0) + Math.Sqrt((x - foe.Pos.X) * (x - foe.Pos.X) + (z - foe.Pos.Z) * (z - foe.Pos.Z)) - Math.Abs(a) * 0.05;
                if (score > bestScore) { bestScore = score; best = new Vec3d(x, g + 1, z); }
            }
        return (best ?? fallBack ?? new Vec3d(me.X + ax * 20, me.Y, me.Z + az * 20), false);
    }

    /// <summary>The next bound toward where he falls back to, edged away from the foe and to his own side.</summary>
    private Vec3d StepToward(Vec3d to, Entity foe, double lateral)
    {
        var me = K.Pos.XYZ;
        double tx = to.X - me.X, tz = to.Z - me.Z, tl = Math.Max(0.01, Math.Sqrt(tx * tx + tz * tz));
        double fx = me.X - foe.Pos.X, fz = me.Z - foe.Pos.Z, fl = Math.Max(0.01, Math.Sqrt(fx * fx + fz * fz));
        double x = tx / tl * 0.75 + fx / fl * 0.25 - tz / tl * lateral * 0.2, z = tz / tl * 0.75 + fz / fl * 0.25 + tx / tl * lateral * 0.2;
        double l = Math.Max(0.01, Math.Sqrt(x * x + z * z));
        double step = Math.Min(10, tl);
        return new Vec3d(me.X + x / l * step, me.Y, me.Z + z / l * step);
    }

    private float huntChase;
    private Entity scavenged;

    // ------------------------------------------------------------------ combat

    private long nextFightBite;

    private void Fight(float dt)
    {
        var c = Order.Combat;
        if (c == null) { Done(); return; }
        var target = c.TargetId is long id ? entity.World.GetEntityById(id) : null;
        // bench08108: 92 hungry while carrying 274,120 food, because a Fight order outranks eating. Hungry and nothing
        // within 10 blocks (his target farther, nothing has hurt him in 8 s): he eats a bite from his own pack where he stands (one item every 5 s, real food out of a real pack).
        if (Satiety < Cfg.MaxSatiety * 0.3f && entity.World.ElapsedMilliseconds > nextFightBite
            && (target == null || !target.Alive || target.Pos.DistanceTo(K.Pos) > 10)
            && entity.World.ElapsedMilliseconds - K.LastBittenMs > 8000)
        {
            nextFightBite = entity.World.ElapsedMilliseconds + 5000;
            foreach (var s in Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry))
            {
                if (s.Empty) continue;
                float sat = Items.Bite(s, entity.World, entity);
                if (sat <= 0) continue;
                Satiety += sat;
                entity.World.PlaySoundAt(new AssetLocation("sounds/player/eat"), K, null);
                break;
            }
        }
        switch (c.Stance)
        {
            case CombatStance.HoldSlot:
            {
                var slot = WorldSense.Vd(c.SlotWorld);
                if (K.Pos.XYZ.HorizontalSquareDistanceTo(slot.X, slot.Z) > 1.2 * 1.2) StepTo(slot, Cfg.RunSpeed, 0.6f);
                else { StopMoving(); Face(WorldSense.Vd(c.Anchor + c.Facing * 10)); }
                break;
            }
            case CombatStance.Engage:
            case CombatStance.Pursue:
                if (target == null || !target.Alive) { StopMoving(); break; }
                // A bowman with arrows and no sword or spear (a Ranger) shoots while it is still coming and takes his
                // blade, even a knife, only when it is on him (bench0887: six Rangers killed by raccoons and wargs, hitting
                // them with their bows at arm's length).
                if (BowFirst() && K.Pos.XYZ.DistanceTo(target.Pos.XYZ) > CloseQuarters + 1.5) { Shoot(target, dt, fromHere: true); break; }
                // Fighting his way to his brothers (beset by a pack): a blow when it is in reach and his arm is ready,
                // else a few steps toward them. It follows, and meets the next man's spear.
                if (c.FallBackTo is V3 toward && !Reached(toward, 3))
                {
                    var wp = Weapons.Profile(K, K.RightHandItemSlot);
                    bool canHit = attackCooldown <= 0 && K.Pos.XYZ.DistanceTo(target.Pos.XYZ) < wp.Reach + target.SelectionBox.XSize / 2;
                    if (!canHit) { FightMoveTo(toward, Cfg.RunSpeed, 2); break; }
                    Attack(target, dt, chase: false);
                    break;
                }
                Attack(target, dt, chase: true);
                break;
            case CombatStance.Shoot:
                if (target == null || !target.Alive) break;
                Shoot(target, dt);
                break;
            case CombatStance.Skirmish:
                Skirmish(target, c, dt);
                break;
            case CombatStance.Charge:
                // Knee to knee at the gallop into the pinned enemy; on foot it is a running charge.
                if (target == null || !target.Alive) { StopMoving(); break; }
                Attack(target, dt, chase: true);
                break;
            case CombatStance.Rally:
            {
                // Ride clear, re-form at the rally point, then charge again (the commander decides when).
                var at = c.FallBackTo ?? c.SlotWorld;
                if (!Reached(at, 3)) FightMoveTo(at, Cfg.RunSpeed, 2); else { StopMoving(); Face(WorldSense.Vd(c.Anchor + c.Facing * 10)); }
                break;
            }
            case CombatStance.Reload:
            {
                // Countermarch: this rank reloads behind the one firing. Stand in the slot, weapon down.
                var slot = WorldSense.Vd(c.SlotWorld);
                if (K.Pos.XYZ.HorizontalSquareDistanceTo(slot.X, slot.Z) > 1.2 * 1.2) StepTo(slot, Cfg.RunSpeed, 0.6f);
                else { StopMoving(); Face(WorldSense.Vd(c.Anchor + c.Facing * 10)); }
                drawTimer = 0;
                if (Weapons.For(K.RightHandItemSlot?.Itemstack) is FirearmAdapter gun) gun.Reload(K, K.RightHandItemSlot);
                break;
            }
            case CombatStance.FallBack when c.BattleId == "ranger" && target != null && target.Alive:
                RangerRun(target, c);
                break;
            case CombatStance.FallBack:
                if (c.FallBackTo is V3 fb)
                {
                    if (Reached(fb, 2)) StopMoving();
                    // No route there: run straight for it rather than stand (and re-search) in the fight.
                    else FightMoveTo(fb, Cfg.RunSpeed, 1.5f);
                }
                break;
        }
    }

    /// <summary>Anything he can cut or stab with: a weapon that is not a bow or gun, or at worst his knife.</summary>
    private static bool Blade(ItemStack st) => st != null && (Weapons.IsWeapon(st) && st.Collectible is not ItemBow && !Weapons.IsFirearm(st) || st.Collectible.Tool == EnumTool.Knife);

    /// <summary>Much bigger than him: half again his health (a bear, a moose), not a man or player.</summary>
    private bool BigBeast(Entity target)
    {
        if (target is EntityPlayer || target is EntityKnight) return false;
        var itsHp = target.GetBehavior<EntityBehaviorHealth>();
        var myHp = K.GetBehavior<EntityBehaviorHealth>();
        return itsHp != null && myHp != null && itsHp.MaxHealth > myHp.MaxHealth * 1.5f;
    }

    /// <summary>A real melee weapon (sword, spear, any non-tool weapon) on him, not only a knife.</summary>
    private bool HasSidearm() =>
        Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry).Concat(new[] { K.RightHandItemSlot })
            .Any(sl => sl != null && !sl.Empty && Blade(sl.Itemstack) && sl.Itemstack.Collectible.Tool is not (EnumTool.Knife or EnumTool.Axe or EnumTool.Shovel or EnumTool.Pickaxe or EnumTool.Hoe));

    /// <summary>He fights with the bow first: a bow and arrows, and no sword or spear.</summary>
    private bool BowFirst()
    {
        var slots = Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry).Concat(new[] { K.RightHandItemSlot }).Where(s => s != null && !s.Empty).ToList();
        return slots.Any(s => s.Itemstack.Collectible is ItemBow) && slots.Any(s => s.Itemstack.Collectible.Code.Path.StartsWith("arrow-"))
               && !slots.Any(s => s.Itemstack.Collectible.Tool is EnumTool.Sword or EnumTool.Spear);
    }

    private void Attack(Entity target, float dt, bool chase)
    {
        // Melee needs a melee weapon in hand: put the bow away if needed, and take up a sword or spear carried in the
        // pack (bench0868: the founding weapons sat in packs while their owners fought wolves bare-handed or with a
        // shovel in hand). The best melee weapon he has, by attack power.
        var inHand = K.RightHandItemSlot?.Itemstack;
        bool meleeInHand = inHand != null && Blade(inHand)
                           && inHand.Collectible.Tool is not (EnumTool.Axe or EnumTool.Shovel or EnumTool.Pickaxe or EnumTool.Hoe);
        // A knife in hand is kept only if there is nothing better to swap for.
        if (!meleeInHand || inHand.Collectible.Tool == EnumTool.Knife)
        {
            var best = Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry).Where(s => !s.Empty && Blade(s.Itemstack))
                .OrderByDescending(s => s.Itemstack.Collectible.Tool is EnumTool.Sword or EnumTool.Spear ? 2 : s.Itemstack.Collectible.Tool == EnumTool.Knife ? 0 : 1)
                .ThenByDescending(s => s.Itemstack.Collectible.GetAttackPower(s.Itemstack)).FirstOrDefault();
            if (best != null && meleeInHand && best.Itemstack.Collectible.Tool == EnumTool.Knife) best = null;
            if (best != null) { var code = best.Itemstack.Collectible.Code; SwapIntoHand(st => st.Collectible.Code == code); }
        }
        PreferFireAgainst(target);
        var w = Weapons.Profile(K, K.RightHandItemSlot);
        double dist = K.Pos.XYZ.DistanceTo(target.Pos.XYZ);
        // His weapon just broke and he has no other: he gets out of the line to the rear for a while rather than stand
        // there bare-handed (bench08134: Osric's copper spear broke and he died empty-handed). Only if it is not on him
        // right now; the Grand Master no longer counts him as armed, and his rearming is planned.
        if (entity.World.ElapsedMilliseconds - weaponBrokeMs < 30_000 && K.RightHandItemSlot?.Empty != false
            && entity.World.ElapsedMilliseconds - K.LastBittenMs > 1500)
        {
            var back = K.Pos.XYZ.SubCopy(target.Pos.XYZ); back.Y = 0;
            if (back.Length() > 0.01) { back.Normalize(); StepTo(K.Pos.XYZ.AddCopy(back.X * 8, 0, back.Z * 8), Cfg.RunSpeed, 1f); return; }
        }
        double reach = w.Reach + target.SelectionBox.XSize / 2;
        // A big beast (a bear: one swipe took Godfrey and Walter from 15 hp to dead, bench08116/08119) is not stood toe to
        // toe with: strike at full reach, then give ground while the arm comes back, so it has to come on to reach him and
        // the next man takes it in the flank. A spear's length is the point of it here.
        double now0 = entity.World.ElapsedMilliseconds / 1000.0;
        var myHp = K.GetBehavior<EntityBehaviorHealth>();
        var itsHp = target.GetBehavior<EntityBehaviorHealth>();
        bool bigBeast = target is not EntityPlayer && target is not EntityKnight && itsHp != null && myHp != null && itsHp.MaxHealth > myHp.MaxHealth * 1.5f;
        // Dodging (Bill 12-09): with a big beast in reach and his own arm still coming back, he does not stand square to it
        // but steps aside across its line, a different side each time, as a player strafes round a bear's swipe. Its next
        // blow has to turn to find him, and the men beside him get its flank.
        if (bigBeast && now0 >= giveGroundUntil && attackCooldown > 0.2f && dist < reach + 1.5 && now0 >= nextDodge)
        {
            nextDodge = now0 + 1.2;
            dodgeLeft = !dodgeLeft;
            var toIt = target.Pos.XYZ.SubCopy(K.Pos.XYZ); toIt.Y = 0;
            if (toIt.Length() > 0.01)
            {
                toIt.Normalize();
                double sx = dodgeLeft ? -toIt.Z : toIt.Z, sz = dodgeLeft ? toIt.X : -toIt.X;
                var spot = K.Pos.XYZ.AddCopy(sx * 2.2, 0, sz * 2.2);
                // Not off a ledge or into water (the same footing check as the run-aways).
                if (Sys.Sense.GroundY((int)Math.Floor(spot.X), (int)Math.Floor(spot.Z)) is int gy && gy >= 0 && Math.Abs(gy + 1 - K.Pos.Y) <= 1.5
                    && !Sys.Sense.WaterAt((int)Math.Floor(spot.X), (int)Math.Floor(spot.Z)))
                {
                    StepTo(spot, Cfg.RunSpeed, 0.4f);
                    return;
                }
            }
        }
        if (bigBeast && now0 < giveGroundUntil)
        {
            var away = K.Pos.XYZ.SubCopy(target.Pos.XYZ); away.Y = 0;
            if (away.Length() < 0.01) away.Set(1, 0, 0);
            away.Normalize();
            StepTo(K.Pos.XYZ.AddCopy(away.X * 3, 0, away.Z * 3), Cfg.RunSpeed, 0.6f);
            return;
        }
        if (dist > reach)
        {
            if (chase) StepTo(target.Pos.XYZ, Cfg.RunSpeed, (float)reach * 0.8f);
            return;
        }
        StopMoving();
        Face(target.Pos.XYZ);
        if (attackCooldown > 0 || !Sys.Sense.CanSee(K, target)) return;
        attackCooldown = w.CooldownSeconds;
        K.AnimManager.StartAnimation(w.Class == WeaponClass.Polearm ? "spear-attack" : "hit");
        bool armedBefore = K.RightHandItemSlot?.Empty == false;
        float dealt = MeleeAdapter.Strike(K, target);
        if (armedBefore && K.RightHandItemSlot?.Empty != false) weaponBrokeMs = entity.World.ElapsedMilliseconds;
        Sys.OnDamageDealt(K, target, dealt);
        if (bigBeast) giveGroundUntil = now0 + w.CooldownSeconds * 0.7;
    }

    private double giveGroundUntil, nextDodge;
    private long weaponBrokeMs = -100_000;
    private bool dodgeLeft;

    private void Shoot(Entity target, float dt, bool fromHere = false)
    {
        // The enemy at arm's length: no time to draw. Sidearm (even a knife) out and fight him (Attack swaps the bow away).
        // With no blade at all, keep shooting point-blank rather than punching with a bow.
        // At arm's length he never looses, blade or no blade (an arrow at a target that close went into his own body).
        if (K.Pos.XYZ.DistanceTo(target.Pos.XYZ) < CloseQuarters)
        {
            drawTimer = 0;
            // A bear or anything else much bigger than him, and nothing better than a knife: a Ranger gets clear and
            // keeps his bow rather than stab at it (bench08133 Reynald, bench 0.8.148 Anselm: both swapped the bow for
            // the flint knife against a bear and died). He backs off, out of its reach, then shoots again.
            if (Sys.IsRanger(K.EntityId) && BigBeast(target) && !HasSidearm())
            {
                // Not straight back: the way with no drop on it (bench08158: Ranger Benedikt died running from a bear).
                StepTo(KiteSpot(target, (K.EntityId & 1) == 0 ? 0.5 : -0.5), Cfg.RunSpeed, 1);
                return;
            }
            Attack(target, dt, chase: false);
            return;
        }
        var slot = K.RightHandItemSlot;
        if (slot?.Itemstack == null || Weapons.For(slot.Itemstack) is MeleeAdapter)
            if (!SwapIntoHand(s => Weapons.For(s) is BowAdapter or FirearmAdapter)) { Attack(target, dt, true); return; }
        slot = K.RightHandItemSlot;
        var w = Weapons.Profile(K, slot);
        if (!w.CanShoot) { Attack(target, dt, true); return; }
        if (!fromHere)
        {
            var stand = WorldSense.Vd(Order.Combat.SlotWorld);
            if (K.Pos.XYZ.HorizontalSquareDistanceTo(stand.X, stand.Z) > 1.5 * 1.5) { StepTo(stand, Cfg.RunSpeed, 0.6f); drawTimer = 0; return; }
        }
        // Out of sight or beyond bow range: close in to shoot.
        if (fromHere && (!Sys.Sense.CanSee(K, target) || K.Pos.XYZ.DistanceTo(target.Pos.XYZ) > 24)) { StepTo(target.Pos.XYZ, Cfg.RunSpeed, 12); drawTimer = 0; return; }
        StopMoving();
        Face(target.Pos.XYZ);
        if (!Sys.Sense.CanSee(K, target)) { drawTimer = 0; return; }
        if (attackCooldown > 0) return;
        // Never shoot into a melee (bench08100: three Rangers shot by their own team while a raccoon was on them; a
        // small beast tangled with a man is a miss into the man). He goes in with his blade instead, or, out hunting, waits.
        // (Only where friendly fire is on in the config: by default a brother's arrow glances off, so it is no reason to hold.)
        if (Sys.Config.FriendlyFire && FriendNear(target, 3.5))
        {
            drawTimer = 0;
            if (Order?.Combat?.Stance == CombatStance.Skirmish) Attack(target, dt, chase: true); else StopMoving();
            return;
        }
        // Never loose with a man in the line (bench0894: six Rangers hunting the same game shot dead by their own
        // teammates). Someone in the way: he steps aside to clear the line instead.
        if (Sys.Config.FriendlyFire && InLineOfFire(target) is Entity inWay)
        {
            drawTimer = 0;
            double fx = target.Pos.X - K.Pos.X, fz = target.Pos.Z - K.Pos.Z, fl = Math.Max(0.01, Math.Sqrt(fx * fx + fz * fz));
            double side = ((inWay.Pos.X - K.Pos.X) * -fz + (inWay.Pos.Z - K.Pos.Z) * fx) / fl >= 0 ? -1 : 1; // away from the man in the way
            StepTo(new Vec3d(K.Pos.X - fz / fl * 3 * side, K.Pos.Y, K.Pos.Z + fx / fl * 3 * side), Cfg.RunSpeed, 0.5f);
            return;
        }
        drawTimer += dt;
        if (drawTimer < (w.Class == WeaponClass.Firearm ? 0.4f : Cfg.BowDrawSeconds)) return;
        drawTimer = 0;
        attackCooldown = w.CooldownSeconds;
        bool fired = Weapons.For(slot.Itemstack)?.Fire(K, slot, target) ?? false;
        if (!fired && w.Class == WeaponClass.Firearm) attackCooldown = 0.5f; // still loading: check again shortly
        else if (!fired)
        {
            // No clear flight (something in the way): a couple of steps to the side for a clear shot.
            attackCooldown = 0.6f;
            double fx = target.Pos.X - K.Pos.X, fz = target.Pos.Z - K.Pos.Z, fl = Math.Max(0.01, Math.Sqrt(fx * fx + fz * fz));
            double side = (K.EntityId & 1) == 0 ? 1 : -1;
            StepTo(new Vec3d(K.Pos.X - fz / fl * 2.5 * side, K.Pos.Y, K.Pos.Z + fx / fl * 2.5 * side), Cfg.RunSpeed, 0.5f);
        }
    }

    private bool FriendNear(Entity target, double r) =>
        entity.World.GetEntitiesAround(target.Pos.XYZ, (float)r, 3, e => e.Alive && e != entity && e != target && (e is EntityKnight || e is EntityPlayer)).Length > 0;

    /// <summary>A man (ours, anyone's, or a player) within 1.6 of the line from his eyes to the target, short of it; null if the line is clear.</summary>
    private Entity InLineOfFire(Entity target)
    {
        var a = K.Pos.XYZ.Add(0, K.LocalEyePos.Y, 0);
        var b = target.Pos.XYZ.Add(0, (target.LocalEyePos?.Y ?? 1) * 0.6, 0);
        var ab = b - a;
        double len = ab.Length();
        if (len < 1) return null;
        var mid = (a + b) / 2;
        foreach (var e in entity.World.GetEntitiesAround(mid, (float)(len / 2 + 2), (float)(len / 2 + 3), e => e.Alive && e != entity && e != target && (e is EntityKnight || e is EntityPlayer)))
        {
            var p = e.Pos.XYZ.Add(0, 0.9, 0);
            double t = ((p.X - a.X) * ab.X + (p.Y - a.Y) * ab.Y + (p.Z - a.Z) * ab.Z) / (len * len);
            // A miss flies on well past the target (bench0894: a seventh Ranger shot while hunting): the line counts out to
            // twice the range, and it widens with distance, as aim errors do.
            if (t < 0.02 || t > 2.0) continue;
            double cx = a.X + ab.X * t - p.X, cy = a.Y + ab.Y * t - p.Y, cz = a.Z + ab.Z * t - p.Z;
            double width = 1.6 + len * t * 0.06;
            if (cx * cx + cy * cy + cz * cz < width * width) return e;
        }
        return null;
    }

    /// <summary>Swap the first pack item matching into the right hand. Returns true if the hand holds a match afterwards.</summary>
    private bool SwapIntoHand(System.Func<ItemStack, bool> match)
    {
        var hand = K.RightHandItemSlot;
        if (hand?.Itemstack != null && match(hand.Itemstack)) return true;
        var src = Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry).FirstOrDefault(s => !s.Empty && match(s.Itemstack));
        if (src == null || hand == null) return false;
        var tmp = hand.Itemstack;
        hand.Itemstack = src.Itemstack;
        src.Itemstack = tmp;
        hand.MarkDirty(); src.MarkDirty();
        return true;
    }

    // ------------------------------------------------------------------ chest work

    private void AtChest(Action whenThere)
    {
        var chest = Sys.ChestFor(K);
        if (chest == null) { Fail("no chest"); return; }
        var c = chest.ToVec3d().Add(0.5, 0, 0.5);
        // Within arm's reach of a player (about 4.5), not 3 (testkit08168: 14-37 brothers within 1.5 of men stuck at
        // the chest; 976 "stuck" lines, most there).
        if (K.Pos.XYZ.SquareDistanceTo(c) > 4.5 * 4.5 && !NearEnough(c)) { MoveTo(WorldSense.V(c), Cfg.WalkSpeed, 3.5f); return; }
        StopMoving();
        Face(c);
        whenThere();
    }

    /// <summary>His chest: his fief's, once it has one, else the motherhouse's.</summary>
    private IInventory ChestInv => Sys.ChestFor(K) is BlockPos c ? Items.ContainerAt(entity.World, c) : null;

    /// <summary>Everything into the chest except the tools and weapons this knight uses.</summary>
    /// <summary>
    /// Home with what he carries: food first down to the cellar's stores if they stand (Bill's early-game storage thread,
    /// 0.8.139: the hall's dug cellar keeps food cool once its door is hung), then the rest into the chest as before.
    /// No route to the cellar, or it is full: everything goes to the chest.
    /// </summary>
    private void StoreAndDone()
    {
        if (!cellarDone && Sys.CellarChestFor(K) is BlockPos cel && CarriesFood())
        {
            var c = cel.ToVec3d().Add(0.5, 0, 0.5);
            if (cellarSince == 0) cellarSince = entity.World.ElapsedMilliseconds;
            if (entity.World.ElapsedMilliseconds - cellarSince > 60_000) { cellarDone = true; }
            else if (K.Pos.XYZ.SquareDistanceTo(c) > 3 * 3) { storingCellar = true; MoveTo(WorldSense.V(c), Cfg.WalkSpeed, 2); return; }
            else
            {
                StopMoving(); Face(c);
                if (Items.ContainerAt(entity.World, cel) is IInventory cellar)
                    foreach (var s in Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry))
                    {
                        if (s.Empty || Items.Satiety(s.Itemstack, entity.World, entity) <= 0) continue;
                        s.Itemstack = Items.Give(Items.Slots(cellar), s.Itemstack, entity.World);
                        s.MarkDirty();
                    }
                cellarDone = true;
            }
        }
        storingCellar = false;
        AtChest(() => { DepositAll(); Done(); });
    }
    private bool cellarDone, storingCellar;
    private long cellarSince;
    private bool CarriesFood() => Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry).Any(s => !s.Empty && Items.Satiety(s.Itemstack, entity.World, entity) > 0);

    public void DepositAll()
    {
        var chest = ChestInv;
        if (chest == null) return;
        var keepTools = new HashSet<EnumTool>();
        foreach (var s in Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry))
        {
            if (s.Empty) continue;
            var st = s.Itemstack;
            if (Weapons.ToolOf(st) is EnumTool t && keepTools.Add(t)) continue;           // keep one of each tool
            if (st.Collectible is ItemBow) continue;
            if (Cfg.IsLiveryItem(st.Collectible.Code.ToString())) continue;        // his livery stays with him
            if (st.Collectible.Code.Path.StartsWith("arrow-") && Items.Count(K.KnightInv.Inventory.Take(2), "game:bow-*") > 0) continue;
            var left = Items.Give(Items.Slots(chest), st, entity.World);
            s.Itemstack = left;
            s.MarkDirty();
        }
    }

    private void EquipFromChest()
    {
        var chest = ChestInv;
        if (chest == null) return;
        var pack = Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry).ToList();
        var pref = Cfg.Equipment.Preferences;

        void TakeBest(GearSlot gs, ItemSlot into)
        {
            if (!pref.TryGetValue(gs, out var list)) return;
            foreach (var pattern in list)
            {
                if (into != null && !into.Empty && list.IndexOf(pattern) >= list.FindIndex(p => Items.Matches(into.Itemstack, p))) return; // already as good
                var got = Items.Take(Items.Slots(chest), pattern, 1);
                if (got.Count == 0) continue;
                if (into != null)
                {
                    if (!into.Empty) Items.Give(Items.Slots(chest), into.Itemstack, entity.World);
                    into.Itemstack = got[0];
                    into.MarkDirty();
                }
                else Items.Give(pack, got[0], entity.World);
                return;
            }
        }

        var inv = K.KnightInv.Inventory;
        // Livery: take the piece he was sent for, if he hasn't one (carried in the pack; worn as his outfit).
        if (Order?.ResourceKind is string rk && rk.StartsWith("livery:"))
        {
            string code = rk["livery:".Length..];
            if (!Items.Slots(inv).Any(s => !s.Empty && s.Itemstack.Collectible.Code.ToString() == code))
                foreach (var st in Items.Take(Items.Slots(chest), code, 1)) Items.Give(pack, st, entity.World);
        }
        TakeBest(GearSlot.Weapon, inv[KnightSlots.RightHand]);
        TakeBest(GearSlot.Shield, inv[KnightSlots.LeftHand]);
        TakeBest(GearSlot.Head, inv[KnightSlots.Head]);
        TakeBest(GearSlot.Body, inv[KnightSlots.Body]);
        TakeBest(GearSlot.Legs, inv[KnightSlots.Legs]);
        foreach (var t in new[] { (GearSlot.Axe, EnumTool.Axe), (GearSlot.Pickaxe, EnumTool.Pickaxe), (GearSlot.Knife, EnumTool.Knife), (GearSlot.Shovel, EnumTool.Shovel) })
            if (!inv.Any(s => !s.Empty && Weapons.ToolOf(s.Itemstack) == t.Item2)) TakeBest(t.Item1, null);
        bool hasBow = inv.Any(s => !s.Empty && (s.Itemstack.Collectible is ItemBow || Weapons.For(s.Itemstack) is FirearmAdapter));
        if (!hasBow && Sys.WantsArcher(K)) TakeBest(GearSlot.Bow, null);
        if (inv.Any(s => !s.Empty && s.Itemstack.Collectible is ItemBow))
        {
            int arrows = Items.Count(pack, "game:arrow-*");
            if (arrows < 20) foreach (var p in pref[GearSlot.Ammo]) foreach (var st in Items.Take(Items.Slots(chest), p, 20 - arrows)) Items.Give(pack, st, entity.World);
        }
        foreach (var f in Cfg.Firearms)
            if (inv.Any(s => Items.Matches(s.Itemstack, f.Gun)) && f.Ammo != null)
            {
                int have = Items.Count(pack, f.Ammo);
                if (have < 20) foreach (var st in Items.Take(Items.Slots(chest), f.Ammo, 20 - have)) Items.Give(pack, st, entity.World);
                if (f.Wadding != null && Items.Count(pack, f.Wadding) < 20)
                    foreach (var st in Items.Take(Items.Slots(chest), f.Wadding, 20 - Items.Count(pack, f.Wadding))) Items.Give(pack, st, entity.World);
            }
    }

    private void Eat()
    {
        bool TryEat(IEnumerable<ItemSlot> slots)
        {
            foreach (var s in slots)
            {
                if (s.Empty) continue;
                float sat = Items.Bite(s, entity.World, entity);
                if (sat <= 0) continue;
                Satiety += sat;
                entity.World.PlaySoundAt(new AssetLocation("sounds/player/eat"), K, null);
                return true;
            }
            return false;
        }
        if (TryEat(Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry))) { if (Satiety > Cfg.MaxSatiety * 0.8f) Done(); return; }
        if (Sys.ChestFor(K) == null)
        {
            // No chest yet: the food is in the packs of the others. Those beside him share (real food out of real
            // packs); otherwise he goes to the camp where the others come in (local 0.8.26: "Eat: no chest" x2881 in
            // 5 min while 56,000 satiety of food sat in packs, and 20 starved or fell).
            foreach (var other in Sys.MembersNear(K, 8))
                if (TryEat(Items.Slots(other.KnightInv.Inventory, KnightSlots.FirstCarry))) { if (Satiety > Cfg.MaxSatiety * 0.8f) Done(); return; }
            // The nearest brother who carries food, wherever he is working (0.8.40 run: "no food at hand" x949 in five
            // minutes while 8,400 satiety sat in packs out of reach of the camp).
            // Not one he has just failed to reach, nor one down a pit (stall0865: thirty hungry men walked again and again at
            // the men in a shaft, "Eat: no path" at the same spots, while the larder held 6,150 satiety).
            long nowMs = entity.World.ElapsedMilliseconds;
            var carrier = Sys.MembersNear(K, 96).Where(o => o != K && !(noWayTo.TryGetValue(o.EntityId, out var until) && until > nowMs)
                    && !Sys.Sense.InPit(o.Pos.AsBlockPos) && Items.Slots(o.KnightInv.Inventory, KnightSlots.FirstCarry).Any(s => !s.Empty && Items.Satiety(s.Itemstack, entity.World, entity) > 0))
                .OrderBy(o => o.Pos.SquareDistanceTo(K.Pos.XYZ)).FirstOrDefault();
            if (carrier != null) { eatCarrier = carrier.EntityId; MoveTo(WorldSense.V(carrier.Pos), Cfg.WalkSpeed, 2.5f); return; }
            eatCarrier = 0;
            if (Order.Target is V3 camp && !Reached(camp, 4) && !travelBlocked) { MoveTo(camp, Cfg.WalkSpeed, 3); return; }
            Fail("no food at hand"); return;
        }
        // The food may be down in the cellar (StoreAndDone puts it there first): he eats there if the chest has none.
        if (Sys.CellarChestFor(K) is BlockPos cel && !(ChestInv is IInventory ci && Items.Slots(ci).Any(s => !s.Empty && Items.Satiety(s.Itemstack, entity.World, entity) > 0))
            && !travelBlocked && Items.ContainerAt(entity.World, cel) is IInventory cellar)
        {
            var c = cel.ToVec3d().Add(0.5, 0, 0.5);
            if (K.Pos.XYZ.SquareDistanceTo(c) > 3 * 3) { storingCellar = true; MoveTo(WorldSense.V(c), Cfg.WalkSpeed, 2); return; }
            StopMoving(); Face(c); storingCellar = false;
            while (Satiety < Cfg.MaxSatiety * 0.8f && TryEat(Items.Slots(cellar))) { }
            Done();
            return;
        }
        AtChest(() =>
        {
            var chest = ChestInv;
            while (Satiety < Cfg.MaxSatiety * 0.8f && chest != null && TryEat(Items.Slots(chest))) { }
            Done();
        });
    }

    // ------------------------------------------------------------------ crafting

    private void Craft(float dt)
    {
        if (Sys.Recipes.WorkById.TryGetValue(Order.RecipeId ?? "", out var workshop)) { WorkCraft(workshop, dt); return; }
        // A player crafts knives and axes in his own inventory grid; so does a knight with no chest yet (the chest
        // itself needs tools, so requiring one deadlocked a new Order at "no chest").
        if (phase == 0)
        {
            if (Sys.HomeChestOf(K.EntityId) != null) { AtChest(() => phase = 1); return; }
            // No chest yet: go to the camp, where the others bring what they carry.
            if (Order.Target is V3 camp && !Reached(camp, 3)) { MoveTo(camp, Cfg.WalkSpeed, 2); return; }
            StopMoving(); phase = 1; return;
        }
        if (phase == 1)
        {
            if (goodsCheck > 0) { goodsCheck -= dt; return; }
            var chest = ChestInv;
            var own = Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry);
            var sources = (chest != null ? Items.Slots(chest).Concat(own) : own).ToList();
            // The men standing by hand him what he lacks (real items, from their packs): before the first chest, and
            // after it too, for what isn't in it (testkit08163: "Craft (Hearth): missing ingredients" x11-35 per 5 min
            // at the chest, the axes all in the serfs' packs from the founding kit, none in the chest).
            foreach (var other in Sys.MembersNear(K, GrandMaster.CampPoolRange))
                if (other != K) sources.AddRange(Items.Slots(other.KnightInv.Inventory, KnightSlots.FirstCarry));
            ItemStack output = null;
            if (Sys.Recipes.KnapById.TryGetValue(Order.RecipeId ?? "", out var knap))
            {
                // Knapping is done on the ground: bring the stones into his own pack first (two of rock, one of flint),
                // from the chest or, before there is one, from the men standing by (fresh-world 0.8.48: the stones were
                // in other packs and "needs two stones to knap" failed x68 in five minutes).
                int want = knap.Ingredient.Code.Path.StartsWith("stone") ? 2 : 1;
                int have = own.Where(s2 => !s2.Empty && knap.Ingredient.SatisfiesAsIngredient(s2.Itemstack, false)).Sum(s2 => s2.StackSize);
                if (have < want)
                    foreach (var src in sources.Except(own).Where(s2 => !s2.Empty && knap.Ingredient.SatisfiesAsIngredient(s2.Itemstack, false)).ToList())
                    {
                        if (have >= want) break;
                        var st = src.TakeOut(Math.Min(want - have, src.StackSize)); src.MarkDirty();
                        have += st.StackSize;
                        var left = Items.Give(own, st, entity.World);
                        if (left != null) entity.World.SpawnItemEntity(left, K.Pos.XYZ);
                    }
                if (have < want)
                {
                    if (chest == null && goodsWaited < 60) { goodsWaited += 3; goodsCheck = 3; return; }
                    Fail(want == 2 ? "needs two stones to knap" : "no stone to knap"); return;
                }
                phase = 5;
                return;
            }
            // Water in the bucket or bowl first, for a recipe that wants it (dough): he fills it at the nearest water.
            if (Sys.Recipes.GridWater.TryGetValue(Order.RecipeId ?? "", out float wantL) && !FillForGrid(wantL)) return;
            if (Sys.Recipes.GridById.TryGetValue(Order.RecipeId ?? "", out var grid)) output = CraftGrid(grid, sources);
            if (output == null && grid != null)
            {
                // What is missing? A tool (the axe for firewood) is borrowed from the nearest brother within 48 who
                // carries one: he walks over and takes it into his own pack, as men lend tools.
                var missing = grid.ResolvedIngredients.Where(i => i != null).GroupBy(i => $"{i.Code}|{i.Tags}|{i.IsTool}")
                    .FirstOrDefault(g => sources.Where(s2 => !s2.Empty && g.First().SatisfiesAsIngredient(s2.Itemstack, false)).Sum(s2 => s2.StackSize)
                                         < (g.First().IsTool ? 1 : g.Sum(x => x.Quantity)))?.First();
                // What is missing (the axe, or the logs: bench08176 "log-* 0/1" with the axe in hand) is fetched from the
                // nearest brother within 48 who carries it: he walks over and takes it into his own pack, as men hand
                // each other things. A tool one; makings up to what the recipe still lacks.
                if (missing != null)
                {
                    bool Fits(ItemSlot s2) => s2 != null && !s2.Empty && missing.SatisfiesAsIngredient(s2.Itemstack, false);
                    string mk = $"{missing.Code}|{missing.Tags}|{missing.IsTool}";
                    int want = missing.IsTool ? 1 : grid.ResolvedIngredients.Where(i => i != null && $"{i.Code}|{i.Tags}|{i.IsTool}" == mk).Sum(i => i.Quantity)
                                                    - sources.Where(Fits).Sum(s2 => s2.StackSize);
                    var lender = Sys.MembersNear(K, 48).Where(o => o != K && Items.Slots(o.KnightInv.Inventory, KnightSlots.FirstCarry).Concat(new[] { o.RightHandItemSlot }).Any(Fits))
                        .OrderBy(o => o.Pos.SquareDistanceTo(K.Pos.XYZ)).FirstOrDefault();
                    if (want > 0 && lender != null && toolBorrowTries++ < 4)
                    {
                        if (lender.Pos.DistanceTo(K.Pos) > 3) { MoveTo(WorldSense.V(lender.Pos), Cfg.WalkSpeed, 2); goodsCheck = 2; toolBorrowTries--; borrowWalk++; if (borrowWalk > 40) { borrowWalk = 0; toolBorrowTries += 2; } return; }
                        borrowWalk = 0;
                        string got = null;
                        foreach (var from in Items.Slots(lender.KnightInv.Inventory, KnightSlots.FirstCarry).Concat(new[] { lender.RightHandItemSlot }).Where(Fits).ToList())
                        {
                            if (want <= 0) break;
                            var st = from.TakeOut(Math.Min(want, from.StackSize)); from.MarkDirty();
                            want -= st.StackSize; got ??= st.Collectible.Code.Path;
                            var left = Items.Give(own, st, entity.World);
                            if (left != null) { Items.Give(Items.Slots(lender.KnightInv.Inventory, KnightSlots.FirstCarry), left, entity.World); break; }
                        }
                        Sys.NoteFail($"Craft: {(missing.IsTool ? "borrowed" : "fetched")} {got} from a brother");
                        phase = 0; // back to the chest with it
                        return;
                    }
                }
                if (Sys.ShouldLogSearch("craft-missing-" + Order.RecipeId))
                    entity.World.Logger.Notification("[HolyOrder] craft missing: {0} ({1}) for {2} ({3}): {4}", K.GetName(), K.EntityId, Order.RecipeId, Order.Reason, GridShortfall(grid, sources));
            }
            if (output == null)
            {
                // No chest yet: what he needs is in the packs of men still out gathering or on their way in ("Bring what
                // you carry"). Wait at the camp for them a while, looking again every few seconds, before giving up
                // (local 0.8.22: "Craft: missing ingredients" x54 in 5 min, each one a crafter sent off and back).
                if (chest == null && goodsWaited < 60) { goodsWaited += 3; goodsCheck = 3; return; }
                Fail("missing ingredients"); return;
            }
            pendingOutput = output;
            timer = Cfg.GridCraftSeconds;
            phase = 2;
            K.AnimManager.StartAnimation("hit");
            return;
        }
        if (phase == 5)
        {
            StopMoving();
            if (!Knap(Sys.Recipes.KnapById[Order.RecipeId], dt, out var knapped)) return;
            pendingOutput = knapped;
            timer = 0;
            phase = 2;
            return;
        }
        if (phase == 2)
        {
            timer -= dt;
            if (timer > 0) return;
            var chest = ChestInv;
            var left = chest != null ? Items.Give(Items.Slots(chest), pendingOutput, entity.World) : pendingOutput;
            if (left != null) GiveOrDrop(left);
            pendingOutput = null;
            gathered++;
            if (gathered < Math.Max(1, Order.Quantity)) phase = 1; else Done();
        }
    }

    private ItemStack pendingOutput;
    private float goodsCheck, goodsWaited;

    /// <summary>Consumes ingredients for a grid recipe exactly as the crafting grid would (tools lose durability).</summary>
    /// <summary>
    /// The grid craft, as a player lays it: each ingredient from whichever slots hold it, several slots together when no
    /// one stack is big enough (testkit/bench 0.8.171: "Craft (Cook): missing ingredients" with no "craft missing" line:
    /// the firestarter's sticks were in the stores one or two to a slot, and each ingredient had to come from a single
    /// slot holding the whole amount).
    /// </summary>
    private ItemStack CraftGrid(GridRecipe r, List<ItemSlot> sources)
    {
        var plan = new List<(ItemSlot slot, CraftingRecipeIngredient ing, int qty)>();
        var reserved = new Dictionary<ItemSlot, int>();
        int Free(ItemSlot s) => s.StackSize - (reserved.TryGetValue(s, out int rsv) ? rsv : 0);
        foreach (var ing in r.ResolvedIngredients)
        {
            if (ing == null) continue;
            bool holds = ing.RecipeAttributes?["requiresContent"]?.Exists == true;
            float litres = holds ? ing.RecipeAttributes["requiresLitres"].AsFloat(1) : 0;
            bool Fits(ItemSlot s) => !s.Empty && ing.SatisfiesAsIngredient(s.Itemstack, false)
                && (!holds || s.Itemstack.Collectible is BlockLiquidContainerBase lq && lq.GetCurrentLitres(s.Itemstack) + 0.01 >= litres
                              && Items.Matches(lq.GetContent(s.Itemstack), "game:" + ing.RecipeAttributes["requiresContent"]["code"].AsString("waterportion") + "*"));
            if (ing.IsTool || holds)
            {
                var slot = sources.FirstOrDefault(s => Fits(s) && Free(s) >= 1);
                if (slot == null) return null;
                if (!ing.IsTool) reserved[slot] = (reserved.TryGetValue(slot, out int v) ? v : 0) + 1;
                plan.Add((slot, ing, 1));
                continue;
            }
            int left = ing.Quantity;
            var parts = new List<(ItemSlot, int)>();
            foreach (var s in sources)
            {
                if (left <= 0) break;
                if (!Fits(s)) continue;
                int take = Math.Min(left, Free(s));
                if (take <= 0) continue;
                parts.Add((s, take)); left -= take;
                reserved[s] = (reserved.TryGetValue(s, out int v2) ? v2 : 0) + take;
            }
            if (left > 0) return null;
            foreach (var (s, q) in parts) plan.Add((s, ing, q));
        }
        var returned = new HashSet<CraftingRecipeIngredient>();
        foreach (var (slot, ing, qty) in plan)
        {
            if (ing.IsTool) slot.Itemstack.Collectible.DamageItem(entity.World, K, slot, ing.ToolDurabilityCost);
            else if (ing.RecipeAttributes?["requiresContent"]?.Exists == true && slot.Itemstack.Collectible is BlockLiquidContainerBase lq)
                lq.TryTakeLiquid(slot.Itemstack, ing.RecipeAttributes["requiresLitres"].AsFloat(1)); // the water goes in, the container stays
            else
            {
                if (ing.ReturnedStack?.ResolvedItemstack != null && returned.Add(ing)) GiveOrDrop(ing.ReturnedStack.ResolvedItemstack.Clone());
                slot.TakeOut(qty);
            }
            slot.MarkDirty();
        }
        return r.Output.ResolvedItemStack.Clone();
    }

    /// <summary>For the craft-missing line: each ingredient, how many the sources hold of it against what is wanted.</summary>
    private static string GridShortfall(GridRecipe r, List<ItemSlot> sources) =>
        // One entry per kind of ingredient, the grid cells added up (testkit08175: "rope 2/1" printed thrice for the
        // fishing pole's three rope cells: it needs 3, there were 2; the per-cell lines read as a false shortfall).
        string.Join(", ", r.ResolvedIngredients.Where(i => i != null)
            .GroupBy(i => $"{i.Code}|{i.Tags}|{i.IsTool}")
            .Select(g =>
            {
                var i = g.First();
                int need = i.IsTool ? 1 : g.Sum(x => x.Quantity);
                int have = sources.Where(s => !s.Empty && i.SatisfiesAsIngredient(s.Itemstack, false)).Sum(s => s.StackSize);
                return $"{i.Code}{(i.IsTool ? "(tool)" : "")} {have}/{need}{(have < need ? " SHORT" : "")}";
            }));

    // ------------------------------------------------------------------ building

    private long buildCarrier, buildFetchUntil;
    private int toolBorrowTries, borrowWalk;

    /// <summary>True when he has what he can get (or gives up looking); false while he walks to a brother who has it.</summary>
    private bool FetchFromBrothers(List<Placement> list, IEnumerable<ItemSlot> pack)
    {
        long nowMs = entity.World.ElapsedMilliseconds;
        if (buildFetchUntil == 0) buildFetchUntil = nowMs + 60_000;
        if (nowMs > buildFetchUntil) { buildFetchUntil = 0; buildCarrier = 0; return true; }
        var wants = new Dictionary<string, int>();
        foreach (var p in list.Skip(placementIndex).Take(16))
            if (!MaterialRules.IsDig(p.Material) && Sys.Materials.ItemForPlacement(p) is (string key, int q))
                wants[key] = (wants.TryGetValue(key, out int w) ? w : 0) + q;
        bool Short(out string key)
        {
            foreach (var (k0, n) in wants) if (Items.Count(pack, k0) < n) { key = k0; return true; }
            key = null; return false;
        }
        if (!Short(out _)) { buildFetchUntil = 0; buildCarrier = 0; return true; }
        // Those beside him hand it over.
        foreach (var other in Sys.MembersNear(K, 5))
        {
            if (other == K) continue;
            var theirs = Items.Slots(other.KnightInv.Inventory, KnightSlots.FirstCarry).ToList();
            foreach (var (k0, n) in wants)
            {
                int need = n - Items.Count(pack, k0);
                if (need <= 0) continue;
                foreach (var st in Items.Take(theirs, k0, need))
                {
                    var left = Items.Give(pack, st, entity.World);
                    if (left != null) { Items.Give(theirs, left, entity.World); break; }
                }
            }
        }
        if (!Short(out var missing)) { buildFetchUntil = 0; buildCarrier = 0; return true; }
        if (Items.Count(pack, missing) > 0 && K.KnightInv.FreeCarrySlots() == 0) { buildFetchUntil = 0; return true; } // pack full: build with what he has
        // The nearest brother who carries it.
        var carrier = buildCarrier != 0 ? entity.World.GetEntityById(buildCarrier) as EntityKnight : null;
        if (carrier == null || !carrier.Alive || Items.Count(Items.Slots(carrier.KnightInv.Inventory, KnightSlots.FirstCarry), missing) == 0)
        {
            // Only men at the camp (within 48 of home): a builder who followed a carrier out on his own errand walked
            // 195 blocks to a dragon's lair in 5 minutes (bench08159, Serf Gunther, "Build: raise the Camp").
            var campAt = Sys.HomeCenterOf(K.EntityId);
            carrier = Sys.MembersNear(K, 96).Where(o => o != K && !(noWayTo.TryGetValue(o.EntityId, out var until) && until > nowMs)
                    && (campAt == null || o.Pos.XYZ.HorizontalSquareDistanceTo(campAt.X, campAt.Z) < 48 * 48)
                    && !Sys.Sense.InPit(o.Pos.AsBlockPos) && Items.Count(Items.Slots(o.KnightInv.Inventory, KnightSlots.FirstCarry), missing) > 0)
                .OrderBy(o => o.Pos.SquareDistanceTo(K.Pos.XYZ)).FirstOrDefault();
            buildCarrier = carrier?.EntityId ?? 0;
        }
        if (carrier == null) { buildFetchUntil = 0; return true; } // nobody near has it: he places what he can
        // The carrier has since walked off from the camp: let him go.
        if (Sys.HomeCenterOf(K.EntityId) is Vec3d hc && carrier.Pos.XYZ.HorizontalSquareDistanceTo(hc.X, hc.Z) > 48 * 48) { buildCarrier = 0; buildFetchUntil = 0; return true; }
        MoveTo(WorldSense.V(carrier.Pos), Cfg.WalkSpeed, 3f);
        return false;
    }

    private void Build(float dt)
    {
        var list = Order.Placements;
        if (list == null || list.Count == 0) { Done(); return; }
        var pack = Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry);

        bool digOnly = list.All(p => MaterialRules.IsDig(p.Material));
        if (phase == 0 && digOnly) phase = 1;
        // No chest yet: the camp's stock is in the others' packs (bench08114: "buildable from stock" 78 while nothing was
        // placed, because the builder's own pack was empty and he gave up at once). He gets the material from brothers
        // beside him, or walks to the nearest one carrying it (real items, handed over, as the eaters do).
        if (phase == 0 && Sys.ChestFor(K) == null) { if (FetchFromBrothers(list, pack)) phase = 1; return; }
        if (phase == 0)
        {
            // Fetch materials from the chest for as many placements as fit in the pack.
            AtChest(() =>
            {
                var chest = ChestInv;
                foreach (var grp in list.Skip(placementIndex).GroupBy(p => (p.Material, p.StationKind)))
                {
                    if (Sys.Materials.ItemForPlacement(grp.First()) is not (string key, int q)) continue;
                    var wants = new List<(string, int)> { (key, q) };
                    wants.AddRange(((IMaterialCatalog)Sys.Materials).ExtrasForPlacement(grp.First()));
                    foreach (var (wkey, wq) in wants)
                    {
                        int need = grp.Count() * wq - Items.Count(pack, wkey);
                        if (need <= 0) continue;
                        foreach (var st in Items.Take(Items.Slots(chest), wkey, need))
                        {
                            var left = Items.Give(pack, st, entity.World);
                            if (left != null) { Items.Give(Items.Slots(chest), left, entity.World); break; }
                        }
                    }
                }
                phase = 1;
            });
            return;
        }

        if (placementIndex >= list.Count) { Done(); return; }
        var pl = list[placementIndex];
        var pos = WorldSense.B(pl.Pos);
        var ba = entity.World.BlockAccessor;
        var existing = ba.GetBlock(pos);
        if (MaterialRules.IsDig(pl.Material)) { Dig(pl, pos, existing, dt); return; }
        if (pl.Material == Material.Road && RoadSurface(pl, pos, existing, dt)) return;
        if (existing.Id != 0 && existing.Replaceable < 5000 && !(existing is BlockFirepit half && half.Stage < 5))
        {
            // Something solid is already there (terrain, an earlier wall): count it, it does the job of a wall.
            Master.ReportPlaced(pl.Pos);
            placementIndex++;
            return;
        }
        var c = pos.ToVec3d().Add(0.5, 0, 0.5);
        if ((K.Pos.XYZ.HorizontalSquareDistanceTo(c.X, c.Z) > 4 * 4 || Math.Abs(K.Pos.Y - c.Y) > 4) && !NearEnough(c)) { MoveTo(WorldSense.V(c), Cfg.WalkSpeed, 3); return; }
        StopMoving();
        if (EntityInTheWay(pos)) return; // wait until it moves
        timer -= dt;
        if (timer > 0) return;
        timer = Cfg.PlaceSeconds;

        if (pl.Material == Material.Station && StationKind.Family(pl.StationKind ?? "") == StationKind.Firepit)
        {
            // As a player builds one: dry grass on the ground, then four firewood laid on it one by one.
            int? stage = LayFirepit(pos, pack.ToList());
            if (stage == null) { Done(); return; } // out of grass or wood: back to the Grand Master
            Face(c);
            K.AnimManager.StartAnimation("hit");
            if (stage < 5) return;
            Master.ReportPlaced(pl.Pos);
            placementIndex++;
            return;
        }
        if (pl.Material == Material.Station)
        {
            if (!PlaceStation(pl, pos, pack.ToList())) { Done(); return; } // no station item: back to the Grand Master
            Face(c);
            K.AnimManager.StartAnimation("hit");
            Master.ReportPlaced(pl.Pos);
            placementIndex++;
            return;
        }

        if (Sys.Materials.ItemFor(pl.Material) is not (string matKey, int qty)) { placementIndex++; return; }
        var slot = Items.Find(pack, matKey);
        if (slot == null || slot.StackSize < qty || slot.Itemstack.Block == null)
        {
            if (phase == 1 && Items.Count(pack, matKey) == 0) { Done(); return; } // out of material: back to the Grand Master
            placementIndex++;
            return;
        }
        var stack = slot.Itemstack.Clone();
        stack.StackSize = 1;
        if (pl.Material == Material.Bed && pl.Facing is (int bfx, int bfz))
        {
            // As the game lays a bed: the head on the far cell, the foot here, both named for the side the foot faces.
            var headPos = pos.AddCopy(bfx, 0, bfz);
            var face = BlockFacing.HORIZONTALS.First(f => f.Normali.X == bfx && f.Normali.Z == bfz);
            var head = entity.World.GetBlock(stack.Block.CodeWithParts("head", face.Opposite.Code));
            var foot = entity.World.GetBlock(stack.Block.CodeWithParts("feet", face.Opposite.Code));
            if (head == null || foot == null || ba.GetBlock(headPos).Replaceable < 5000) { placementIndex++; return; }
            slot.TakeOut(qty);
            slot.MarkDirty();
            ba.SetBlock(head.Id, headPos);
            ba.SetBlock(foot.Id, pos);
            if (head.Sounds != null) entity.World.PlaySoundAt(head.Sounds.Place, pos, 0);
            Face(c);
            K.AnimManager.StartAnimation("hit");
            Master.ReportPlaced(pl.Pos);
            placementIndex++;
            return;
        }
        // A 1.22 door (door-solid-*: block behaviour Door, a filler block above). Not through TryPlaceBlock (it needs a
        // player for the turn); set as the storage thread found in the decompiled game (notes/doors-1.22.7.md).
        if (stack.Block?.GetBehavior<BlockBehaviorDoor>() is BlockBehaviorDoor doorBeh)
        {
            var above = pos.UpCopy();
            if (ba.GetBlock(pos).Replaceable < 5000 || ba.GetBlock(above).Replaceable < 5000) { placementIndex++; return; }
            slot.TakeOut(qty); slot.MarkDirty();
            ba.SetBlock(stack.Block.Id, pos);
            if (ba.GetBlockEntity(pos)?.GetBehavior<BEBehaviorDoor>() is BEBehaviorDoor bd)
            {
                bd.RotateYRad = DoorAngle(pos);
                try
                {
                    typeof(BEBehaviorDoor).GetMethod("SetupRotationsAndColSelBoxes", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
                        ?.Invoke(bd, new object[] { true });
                }
                catch (Exception e) { entity.World.Logger.Warning("[HolyOrder] door turn: {0}", e.Message); }
                doorBeh.placeMultiblockParts(entity.World, pos);
                bd.Blockentity.MarkDirty(true);
            }
            if (stack.Block.Sounds != null) entity.World.PlaySoundAt(stack.Block.Sounds.Place, pos, 0);
            Face(c);
            K.AnimManager.StartAnimation("hit");
            Master.ReportPlaced(pl.Pos);
            placementIndex++;
            return;
        }
        slot.TakeOut(qty);
        slot.MarkDirty();
        var setBlock = stack.Block;
        if (setBlock is BlockBaseDoor && setBlock.Variant["type"] != null && setBlock.Variant["state"] != null)
        {
            // A gate turned to sit in the fence line (the player's facing decides this in the game).
            bool lineEW = Master.State.Paddocks.Any(pd => pd.Placements.Any(q => q.Material is Material.Fence or Material.FenceGate
                && q.Pos.Z == pl.Pos.Z && Math.Abs(q.Pos.X - pl.Pos.X) == 1));
            var turned = entity.World.GetBlock(setBlock.CodeWithVariants(new[] { "type", "state" }, new[] { lineEW ? "n" : "w", "closed" }));
            if (turned != null) setBlock = turned;
        }
        if (setBlock == stack.Block) ba.SetBlock(setBlock.Id, pos, stack); else ba.SetBlock(setBlock.Id, pos);
        ba.TriggerNeighbourBlockUpdate(pos);
        // A fence picks its connections when placed (TryPlaceBlock); set down directly, it asks its neighbours itself.
        if (ba.GetBlock(pos) is BlockFence fence) fence.OnNeighbourBlockChange(entity.World, pos, pos.UpCopy());
        if (stack.Block.Sounds != null) entity.World.PlaySoundAt(stack.Block.Sounds.Place, pos, 0);
        Face(c);
        K.AnimManager.StartAnimation("hit");
        Master.ReportPlaced(pl.Pos);
        if (pl.Material == Material.Chest) Sys.OnChestPlaced(pos);
        placementIndex++;
    }

    /// <summary>
    /// A road cell: already a road surface (or rock, or a log) counts as done; turf, soil and sand are cut with a
    /// shovel first (the spoil kept); then the surface is laid by the ordinary placement below. Returns true while
    /// it is busy with this cell.
    /// </summary>
    private bool RoadSurface(Placement pl, BlockPos pos, Block existing, float dt)
    {
        string path = existing.Code?.Path ?? "";
        if (existing.Id == 0 || existing.Replaceable >= 5000 || existing.IsLiquid()) return false; // a hollow: fill it
        if (Sys.Materials.ItemFor(Material.Road) is (string key, _) && HolyOrder.Core.Knowledge.Glob.Match(key, existing.Code.ToString())) { Master.ReportPlaced(pl.Pos); placementIndex++; return true; }
        bool turf = path.StartsWith("soil") || path.StartsWith("forestfloor") || path.StartsWith("sand") || path.StartsWith("gravel") || path.StartsWith("peat") || path.StartsWith("clay");
        if (!turf) { Master.ReportPlaced(pl.Pos); placementIndex++; return true; } // rock or something built: leave it, walk on it
        var c = pos.ToVec3d().Add(0.5, 0, 0.5);
        if (K.Pos.XYZ.HorizontalSquareDistanceTo(c.X, c.Z) > 3 * 3 || Math.Abs(K.Pos.Y - pos.Y) > 3) { MoveTo(WorldSense.V(c), Cfg.WalkSpeed, 2); return true; }
        StopMoving();
        if (workPos == null || !workPos.Equals(pos))
        {
            if (!SwapIntoHand(s => Weapons.ToolOf(s) == EnumTool.Shovel)) { Fail("no shovel"); return true; }
            workPos = pos.Copy();
            timer = BreakSeconds(pos);
            if (timer < 0) { Master.ReportPlaced(pl.Pos); placementIndex++; workPos = null; return true; }
            Face(c);
        }
        K.AnimManager.StartAnimation("hit");
        timer -= dt;
        if (timer > 0) return true;
        Harvest(pos, existing);
        workPos = null;
        timer = 0;
        return false; // now air: lay the surface
    }

    /// <summary>
    /// Trading as a player would: take the goods (or the gears) from the chest, walk to the trader, and deal at his
    /// listed price while he still has stock or demand and money. Gears paid go into his till; gears earned come out
    /// of it. The proceeds go back to the chest.
    /// </summary>
    /// <summary>
    /// Trade with a wyrmbond ork envoy (0.5.19): take the payment from the chest (or his pack), walk out to the envoy,
    /// lay it down within reach, say yes; the envoy leaves its goods and takes ours home. He picks up what it left.
    /// </summary>
    private void TradeWithEnvoy()
    {
        var pack = Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry);
        string code = Order.ResourceKind;
        if (phase == 0)
        {
            if (Sys.HomeChestOf(K.EntityId) == null) { phase = 1; return; }
            AtChest(() =>
            {
                if (ChestInv is { } chest)
                    foreach (var st in Items.Take(Items.Slots(chest), code, Order.Quantity))
                    {
                        var left = Items.Give(pack, st, entity.World);
                        if (left != null) { Items.Give(Items.Slots(chest), left, entity.World); break; }
                    }
                phase = 1;
            });
            return;
        }
        var envoy = entity.World.GetEntityById(Order.TargetEntityId ?? 0);
        if (phase == 1)
        {
            if (envoy == null || !envoy.Alive) { Fail("the envoy is gone"); return; }
            if (!Reached(WorldSense.V(envoy.Pos), 3.5)) { MoveTo(WorldSense.V(envoy.Pos), Cfg.WalkSpeed, 2.5f); return; }
            StopMoving();
            Face(envoy.Pos.XYZ);
            var pay = Items.Take(pack, code, Order.Quantity);
            if (pay.Count == 0) { Fail("nothing to pay with"); return; }
            foreach (var st in pay) entity.World.SpawnItemEntity(st, envoy.Pos.XYZ.Add(0, 0.5, 0));
            if (entity.Api.ObjectCache.TryGetValue("wyrmbond.answerEnvoy", out var ae) && ae is Delegate answer)
                try { answer.DynamicInvoke(envoy.EntityId, "accept"); } catch (Exception e) { entity.Api.Logger.Warning("[HolyOrder] answerEnvoy accept failed: {0}", e.InnerException?.Message ?? e.Message); }
            waitLeft = 4; phase = 2; return;
        }
        if (phase == 2)
        {
            if (waitLeft > 0) { waitLeft -= 0.5f; return; }
            // Pick up what the envoy laid down (and not what we paid, if it is still lying there).
            foreach (var ei in entity.World.GetEntitiesAround(K.Pos.XYZ, 7, 3, e => e is EntityItem).OfType<EntityItem>().ToList())
            {
                if (ei.Itemstack == null || HolyOrder.Core.Knowledge.Glob.Match(code, ei.Itemstack.Collectible.Code.ToString())) continue;
                var left = Items.Give(pack, ei.Itemstack, entity.World);
                if (left == null) ei.Die(EnumDespawnReason.PickedUp); else ei.Itemstack = left;
            }
            Done();
        }
    }
    private float waitLeft;

    private void Trade()
    {
        if (Order.RecipeId == "envoy") { TradeWithEnvoy(); return; }
        var pack = Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry);
        string money = Master.TradeSettings.Money;
        bool selling = Order.RecipeId == "sell";
        string code = Order.ResourceKind;
        if (phase == 0)
        {
            AtChest(() =>
            {
                var chest = ChestInv;
                if (chest != null)
                {
                    int want = selling ? Order.Quantity : 64;
                    foreach (var st in Items.Take(Items.Slots(chest), selling ? code : money, want))
                    {
                        var left = Items.Give(pack, st, entity.World);
                        if (left != null) { Items.Give(Items.Slots(chest), left, entity.World); break; }
                    }
                }
                phase = 1;
            });
            return;
        }
        if (phase == 1)
        {
            var trader = entity.World.GetEntityById(Order.TargetEntityId ?? 0) as EntityTradingHumanoid;
            if (trader == null || !trader.Alive) { phase = 2; return; }
            var at = WorldSense.V(trader.Pos);
            if (!Reached(at, 3)) { MoveTo(at, Cfg.WalkSpeed, 2); return; }
            StopMoving();
            Face(trader.Pos.XYZ);
            var inv = trader.Inventory;
            int done = 0;
            if (selling)
            {
                var slot = inv.BuyingSlots.FirstOrDefault(s => s?.TradeItem?.Stack != null && s.TradeItem.Stack.Collectible.Code.ToString() == code);
                while (slot != null && done < Order.Quantity && slot.TradeItem.Stock > 0 && inv.GetTraderAssets() >= slot.TradeItem.Price)
                {
                    var mine = Items.Take(pack, code, 1);
                    if (mine.Count == 0) break;
                    slot.TradeItem.Stock--;
                    inv.DeductFromTrader(slot.TradeItem.Price);
                    var coins = entity.World.GetItem(new AssetLocation(money));
                    if (coins != null) GiveOrDrop(new ItemStack(coins, slot.TradeItem.Price));
                    done++;
                }
            }
            else
            {
                var slot = inv.SellingSlots.FirstOrDefault(s => s?.TradeItem?.Stack != null && s.TradeItem.Stack.Collectible.Code.ToString() == code);
                while (slot != null && done < Order.Quantity && slot.TradeItem.Stock > 0 && Items.Count(pack, money) >= slot.TradeItem.Price)
                {
                    Items.Take(pack, money, slot.TradeItem.Price);
                    inv.GiveToTrader(slot.TradeItem.Price);
                    slot.TradeItem.Stock--;
                    GiveOrDrop(slot.TradeItem.Stack.Clone());
                    done++;
                }
            }
            inv.MarkSlotDirty(0);
            K.AnimManager.StartAnimation("hit");
            if (done > 0) Master.State.Doctrine.Note($"{(selling ? "Sold" : "Bought")} {done} {code.Split(':').Last()} {(selling ? "to" : "from")} a trader.");
            phase = 2;
            return;
        }
        StoreAndDone();
    }

    /// <summary>Porter: take goods from one chest, carry them to another (a fief's), unload them there.</summary>
    private void Haul()
    {
        var pack = Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry);
        if (phase == 0)
        {
            if (Order.Waypoints is not { Count: > 0 } || Order.Target is not V3) { Done(); return; }
            var from = Order.Waypoints[0];
            if (!Reached(from, 3)) { MoveTo(from, Cfg.WalkSpeed, 2); return; }
            StopMoving();
            var inv = Items.ContainerAt(entity.World, WorldSense.B(from.ToBlock()));
            if (inv == null) { Fail("no chest to load from"); return; }
            int left = Math.Max(1, Order.Quantity);
            foreach (var s in Items.Slots(inv).Where(s => !s.Empty).ToList())
            {
                if (left <= 0) break;
                bool want = Order.ResourceKind == "food" ? Items.Satiety(s.Itemstack, entity.World, entity) > 0 : Items.Matches(s.Itemstack, Order.ResourceKind);
                if (!want) continue;
                int n = Math.Min(left, s.StackSize);
                var taken = s.TakeOut(n);
                s.MarkDirty();
                var rest = Items.Give(pack, taken, entity.World);
                if (rest != null) { Items.Give(Items.Slots(inv), rest, entity.World); break; }
                left -= n;
            }
            K.AnimManager.StartAnimation("hit");
            phase = 1;
            return;
        }
        var to = Order.Target.Value;
        if (!Reached(to, 3)) { MoveTo(to, Cfg.WalkSpeed, 2); return; }
        StopMoving();
        var dest = Items.ContainerAt(entity.World, WorldSense.B(to.ToBlock()));
        if (dest == null) { Fail("no chest to unload into"); return; }
        foreach (var s in pack.Where(s => !s.Empty).ToList())
        {
            bool cargo = Order.ResourceKind == "food" ? Items.Satiety(s.Itemstack, entity.World, entity) > 0 : Items.Matches(s.Itemstack, Order.ResourceKind);
            if (!cargo) continue;
            s.Itemstack = Items.Give(Items.Slots(dest), s.Itemstack, entity.World);
            s.MarkDirty();
        }
        K.AnimManager.StartAnimation("hit");
        Done();
    }

    /// <summary>Digging the ditch: break the block with a shovel at player speed, keep the spoil (it becomes the motte).</summary>
    private void Dig(Placement pl, BlockPos pos, Block existing, float dt)
    {
        if (existing.Id == 0 || existing.Replaceable >= 5000 || existing.IsLiquid())
        {
            Master.ReportPlaced(pl.Pos);
            placementIndex++; workPos = null;
            return;
        }
        if (K.KnightInv.FreeCarrySlots() == 0) { Done(); return; } // pack full of spoil: the Grand Master sends him to the chest
        var c = pos.ToVec3d().Add(0.5, 0, 0.5);
        // Walk to the ground over the cell, not into the soil he is to dig (the pathfinder refuses a solid target).
        if (K.Pos.XYZ.HorizontalSquareDistanceTo(c.X, c.Z) > 3 * 3 || Math.Abs(K.Pos.Y - pos.Y) > 3)
        { MoveTo(WorldSense.V(new Vec3d(c.X, Math.Max(pos.Y + 1, Sys.Sense.GroundY(pos.X, pos.Z)), c.Z)), Cfg.WalkSpeed, 2); return; }
        StopMoving();
        if (workPos == null || !workPos.Equals(pos))
        {
            var want = pl.Material == Material.Breach ? ToolForBlock(existing, pos) : EnumTool.Shovel;
            if (!Wield(want) && Borrow(want)) Wield(want);
            if (!SwapIntoHand(s => Weapons.ToolOf(s) == want)
                && !(want != EnumTool.Shovel && SwapIntoHand(s => Weapons.ToolOf(s) is EnumTool.Pickaxe or EnumTool.Axe))
                && want != EnumTool.Shovel) // no shovel: soil by hand, at a bare hand's speed (BreakSeconds uses what is held)
            { Fail("no " + want.ToString().ToLowerInvariant()); return; }
            // Never dig through the roof of a hollow: under this block is a drop (a cave, a shaft) men would fall into
            // (fresh0859: 29 died falling into one column under the camp).
            {
                int air = 0; var below = pos.DownCopy();
                for (int i = 0; i < 6; i++, below.Y--) { var bb = entity.World.BlockAccessor.GetBlock(below); if (bb.Id == 0 || bb.Replaceable >= 5000 && !bb.IsLiquid()) air++; else break; }
                if (air >= 3) { Sys.NoteFail("Dig: a drop under the cell, left alone"); Master.ReportPlaced(pl.Pos); placementIndex++; workPos = null; return; }
            }
            workPos = pos.Copy();
            timer = BreakSeconds(pos);
            if (timer < 0) { Master.ReportPlaced(pl.Pos); placementIndex++; workPos = null; return; } // too hard (rock): leave it
            Face(c);
        }
        K.AnimManager.StartAnimation("hit");
        timer -= dt;
        if (timer > 0) return;
        Harvest(pos, existing);
        Master.ReportPlaced(pl.Pos);
        placementIndex++;
        workPos = null;
    }

    // ------------------------------------------------------------------ farming

    /// <summary>
    /// Works field cells in order: reap ripe crops (drops go to the pack), till soil with a hoe, sow seed.
    /// Fallow plots are reaped but not sown. Uses the same farmland and crop blocks as a player's hoe and seeds.
    /// </summary>
    private void Farm(float dt)
    {
        var cells = Order.Placements;
        if (cells == null || placementIndex >= cells.Count) { Done(); return; }
        if (phase == 0)
        {
            bool needSeed = Order.ResourceKind != "fallow" && Items.Find(Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry), "game:seeds-*") == null
                            && ChestInv != null && Items.Find(Items.Slots(ChestInv), "game:seeds-*") != null;
            bool needHoe = !HasTool(EnumTool.Hoe) && ChestInv != null && Items.Find(Items.Slots(ChestInv), "game:hoe-*") != null;
            var ferts = Cfg.Equipment.FertilizerPatterns;
            bool needFert = ChestInv != null && !ferts.Any(f => Items.Find(Pack, f) != null) && ferts.Any(f => Items.Find(Items.Slots(ChestInv), f) != null);
            if (needSeed || needHoe || needFert)
            {
                AtChest(() =>
                {
                    // A few of each kind of seed, so each cell can get the crop its soil suits.
                    if (Order.ResourceKind != "fallow")
                        foreach (var kind in Items.Slots(ChestInv).Where(s => !s.Empty && Items.Matches(s.Itemstack, "game:seeds-*")).Select(s => Items.Key(s.Itemstack)).Distinct().ToList())
                            foreach (var st in Items.Take(Items.Slots(ChestInv), kind, 8)) GiveOrDrop(st);
                    foreach (var f in ferts) foreach (var st in Items.Take(Items.Slots(ChestInv), f, 8)) GiveOrDrop(st);
                    if (!HasTool(EnumTool.Hoe)) foreach (var st in Items.Take(Items.Slots(ChestInv), "game:hoe-*", 1)) GiveOrDrop(st);
                    phase = 1;
                });
                return;
            }
            phase = 1;
        }
        if (K.KnightInv.FreeCarrySlots() == 0) { Done(); return; }
        var ba = entity.World.BlockAccessor;
        var pos = WorldSense.B(cells[placementIndex].Pos);
        var up = pos.UpCopy();
        var ground = ba.GetBlock(pos);
        var above = ba.GetBlock(up);

        string action = null;
        if (above is BlockCrop crop && crop.CurrentCropStage >= crop.CropProps.GrowthStages) action = "reap";
        else if (ground.Code.Path.StartsWith("soil") && (above.Id == 0 || above.Replaceable >= 5000) && HasTool(EnumTool.Hoe)) action = "till";
        else if (ground.Code.Path.StartsWith("farmland") && ba.GetBlockEntity(pos) is BlockEntityFarmland hungry && FertilizerFor(hungry) != null) action = "feed";
        else if (ground.Code.Path.StartsWith("farmland") && above.Id == 0 && Order.ResourceKind != "fallow" && SeedSlot() != null) action = "sow";
        if (action == null) { placementIndex++; return; }

        var c = pos.ToVec3d().Add(0.5, 1, 0.5);
        if (K.Pos.XYZ.HorizontalSquareDistanceTo(c.X, c.Z) > 2.5 * 2.5) { MoveTo(WorldSense.V(c), Cfg.WalkSpeed, 1.5f); return; }
        StopMoving();
        Face(c);
        timer -= dt;
        if (timer > 0) return;
        timer = Cfg.FarmCellSeconds;
        K.AnimManager.StartAnimation("hit");

        switch (action)
        {
            case "reap":
            {
                // A scythe or sickle if he has one (a knife will do); worn like a player's.
                if (!Wield(EnumTool.Scythe) && !Wield(EnumTool.Sickle)) Wield(EnumTool.Knife);
                var rh = K.RightHandItemSlot;
                if (Weapons.ToolOf(rh?.Itemstack) is EnumTool.Scythe or EnumTool.Sickle or EnumTool.Knife) { rh.Itemstack.Collectible.DamageItem(entity.World, K, rh, 1); rh.MarkDirty(); }
            }
                foreach (var d in above.GetDrops(entity.World, up, null) ?? Array.Empty<ItemStack>()) { GiveOrDrop(d); gathered += d.StackSize; }
                ba.SetBlock(0, up);
                ba.TriggerNeighbourBlockUpdate(up);
                break;
            case "till":
            {
                // Tilling wants a hoe, as for a player: his own, or one lent or taken from the chest.
                if (!Wield(EnumTool.Hoe) && !(Borrow(EnumTool.Hoe) && Wield(EnumTool.Hoe))) { Fail("no hoe"); return; }
                string fertility = ground.LastCodePart(1);
                var farmland = entity.World.GetBlock(new AssetLocation("farmland-dry-" + fertility));
                if (farmland == null) { placementIndex++; return; }
                if (above.Id != 0) ba.SetBlock(0, up); // clear grass
                ba.SetBlock(farmland.BlockId, pos);
                (ba.GetBlockEntity(pos) as BlockEntityFarmland)?.OnCreatedFromSoil(ground, null);
                ba.MarkBlockDirty(pos);
                var hand = K.RightHandItemSlot;
                hand.Itemstack?.Collectible.DamageItem(entity.World, K, hand, 1);
                hand.MarkDirty();
                return; // sow on the next pass
            }
            case "feed":
            {
                if (ba.GetBlockEntity(pos) is BlockEntityFarmland fl0 && FertilizerFor(fl0) is ItemSlot fs) Fertilise(fl0, fs);
                return; // sow on the next pass
            }
            case "sow":
            {
                // Only seed whose crop will live to ripen in the weather to come (SeedFor checks it); none: the cell waits.
                SeedSlot();
                var seed = ba.GetBlockEntity(pos) is BlockEntityFarmland flr ? SeedFor(flr) : null;
                if (seed == null) break;
                string type = seed.Itemstack.Collectible.Variant["type"];
                var cropBlock = entity.World.GetBlock(seed.Itemstack.Collectible.CodeWithPath("crop-" + type + "-1"));
                if (cropBlock != null && ba.GetBlockEntity(pos) is BlockEntityFarmland fl && fl.TryPlant(cropBlock, seed, K, new BlockSelection { Position = pos.Copy(), Face = BlockFacing.UP }))
                {
                    seed.TakeOut(1);
                    seed.MarkDirty();
                    entity.World.PlaySoundAt(new AssetLocation("sounds/block/plant"), pos, 0.4375);
                }
                break;
            }
        }
        placementIndex++;
    }

    private bool HasTool(EnumTool t) => Items.Slots(K.KnightInv.Inventory).Any(s => !s.Empty && Weapons.ToolOf(s.Itemstack) == t);

    private ItemSlot SeedSlot()
    {
        var own = Items.Find(Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry), "game:seeds-*");
        if (own != null) return own;
        // Fetch seed from the chest if we're near it on the way; otherwise sow what we carry only.
        if (ChestInv != null && Sys.HomeChestOf(K.EntityId) != null && K.Pos.XYZ.SquareDistanceTo(Sys.HomeChestOf(K.EntityId).ToVec3d()) < 6 * 6)
            foreach (var st in Items.Take(Items.Slots(ChestInv), "game:seeds-*", 16)) GiveOrDrop(st);
        return Items.Find(Items.Slots(K.KnightInv.Inventory, KnightSlots.FirstCarry), "game:seeds-*");
    }

    private bool EntityInTheWay(BlockPos pos)
    {
        var box = new Cuboidd(pos.X, pos.Y, pos.Z, pos.X + 1, pos.Y + 1, pos.Z + 1);
        return entity.World.GetEntitiesAround(pos.ToVec3d().Add(0.5, 0.5, 0.5), 2, 2, e => e.Alive && e.IsCreature)
            .Any(e => e.SelectionBox.ToDouble().Translate(e.Pos.X, e.Pos.Y, e.Pos.Z).Intersects(box));
    }

    // ------------------------------------------------------------------ damage & death

    public override void OnEntityReceiveDamage(DamageSource src, ref float damage)
    {
        if (entity.World.Side != EnumAppSide.Server || Sys == null) return;
        // Armour and shield were already taken off in EntityKnight.ReceiveDamage, before the health behaviour runs.
        var attacker = src.GetCauseEntity();
        Wake(); // nobody sleeps through being hit
        Sys.OnKnightDamaged(K, attacker, damage);
    }

    public override void OnEntityDeath(DamageSource src)
    {
        if (entity.World.Side != EnumAppSide.Server || Sys == null) return;
        Sys.OnKnightDied(K, src);
    }
}

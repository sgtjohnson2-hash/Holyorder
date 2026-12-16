using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Tactics;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// Turns whatever is in a knight's hand into a WeaponProfile, and fires ranged weapons the same way the
/// item would for a player: same damage numbers, same ammo consumption, same durability loss.
/// New weapon mods plug in by adding an adapter (see FirearmAdapter / config "Firearms").
/// </summary>
public interface IWeaponAdapter
{
    bool Handles(ItemStack stack);
    WeaponProfile Profile(EntityKnight knight, ItemSlot slot);
    /// <summary>Releases one shot towards target. Returns false if it could not (no ammo, not ready).</summary>
    bool Fire(EntityKnight knight, ItemSlot slot, Entity target);
}

public static class Weapons
{
    public static readonly List<IWeaponAdapter> Adapters = new();
    private static HolyOrderConfig cfg;
    private static Random rand = new();

    public static void Init(HolyOrderConfig config)
    {
        cfg = config;
        Adapters.Clear();
        foreach (var f in config.Firearms) Adapters.Add(new FirearmAdapter(f, config));
        Adapters.Add(new BowAdapter(config));
        Adapters.Add(new MeleeAdapter(config));
    }

    public static IWeaponAdapter For(ItemStack stack) => stack == null ? null : Adapters.FirstOrDefault(a => a.Handles(stack));

    public static WeaponProfile Profile(EntityKnight k, ItemSlot slot)
    {
        if (slot == null || slot.Empty) return WeaponProfile.Unarmed with { CooldownSeconds = cfg?.MeleeCooldown ?? 0.9f };
        return For(slot.Itemstack)?.Profile(k, slot) ?? WeaponProfile.Unarmed;
    }

    /// <summary>A gun, configured or not. Guns are never tools and never clubs.</summary>
    public static bool IsFirearm(ItemStack s) =>
        s != null && (Adapters.OfType<FirearmAdapter>().Any(a => a.Handles(s)) || (cfg?.FirearmPatterns?.Any(p => Items.Matches(s, p)) ?? false));

    /// <summary>The tool kind of an item, ignoring guns that a mod marks as pickaxes.</summary>
    public static EnumTool? ToolOf(ItemStack s) => s == null || IsFirearm(s) ? null : s.Collectible.Tool;

    /// <summary>Is this item something worth holding as a weapon?</summary>
    public static bool IsWeapon(ItemStack s)
    {
        if (s == null) return false;
        if (Adapters.OfType<FirearmAdapter>().Any(a => a.Handles(s))) return true;
        if (IsFirearm(s)) return false; // a gun the Order doesn't know how to load is not a club
        if (s.Collectible is ItemBow) return true;
        var t = s.Collectible.Tool;
        return t is EnumTool.Sword or EnumTool.Spear or EnumTool.Club or EnumTool.Axe || s.Collectible.GetAttackPower(s) >= 2.5f;
    }

    /// <summary>Shoots a projectile entity from the knight's eyes with a human-like aim error.</summary>
    internal static bool Launch(EntityKnight k, Entity target, string projectileCode, ItemStack projectileStack,
        float damage, int tier, float speed, float dropOnImpactChance, ItemStack weaponStack)
    {
        var type = k.World.GetEntityType(new AssetLocation(projectileCode));
        if (type == null) return false;
        var e = k.World.ClassRegistry.CreateEntity(type);
        if (e is IProjectile p)
        {
            p.FiredBy = k;
            p.Damage = damage;
            p.DamageTier = tier;
            p.ProjectileStack = projectileStack;
            p.DropOnImpactChance = dropOnImpactChance;
            p.WeaponStack = weaponStack;
        }

        Vec3d from = k.Pos.XYZ.Add(0, k.LocalEyePos.Y, 0);
        Vec3d to = target.Pos.XYZ.Add(0, target.LocalEyePos.Y * 0.7, 0);
        double dist = from.DistanceTo(to);
        double yaw = Math.Atan2(to.X - from.X, to.Z - from.Z);
        double pitch = Math.Atan2(to.Y - from.Y, Math.Sqrt((to.X - from.X) * (to.X - from.X) + (to.Z - from.Z) * (to.Z - from.Z)));
        // Nobody shoots almost straight down or at arm's length: it goes into his own feet.
        if (dist < 3.5 || pitch < -50 * GameMath.DEG2RAD) return false;
        pitch += 0.0045 * dist / Math.Max(0.3, speed); // arc compensation, a rule of thumb not a solver. GUESS: tune in game.
        double err = cfg.AimErrorDegrees * GameMath.DEG2RAD;
        yaw += Gauss() * err;
        pitch += Gauss() * err;
        var dir = new Vec3d(Math.Sin(yaw) * Math.Cos(pitch), Math.Sin(pitch), Math.Cos(yaw) * Math.Cos(pitch));

        // Out of his own body first (bench08102: four Rangers killed by their own arrows, killer = himself at distance 0:
        // the arrow was born inside his own hitbox, and at a close, low target it struck him on the way out).
        from = from.AddCopy(dir.X * 1.0, dir.Y * 1.0, dir.Z * 1.0);
        // A block between him and the mark (he shoots from beside cover, a trunk, a rise): the arrow would strike it and
        // can glance back into him (bench08104: one more Ranger killed by his own arrow, standing by cover against wolves).
        if (!ClearFlight(k.World, from, to)) return false;
        e.Pos.SetPosWithDimension(from);
        e.Pos.Motion.Set(dir.X * speed, dir.Y * speed, dir.Z * speed);
        e.World = k.World;
        (e as IProjectile)?.PreInitialize();
        k.World.SpawnPriorityEntity(e);
        k.Pos.Yaw = (float)yaw;
        return true;
    }

    /// <summary>No solid block on the straight line between the two points (half-block steps).</summary>
    private static bool ClearFlight(IWorldAccessor world, Vec3d a, Vec3d b)
    {
        var ba = world.BlockAccessor;
        double dist = a.DistanceTo(b);
        var step = (b - a) / Math.Max(1, dist * 2);
        var p = a.Clone();
        var bp = new BlockPos(0);
        for (int i = 0; i <= dist * 2; i++)
        {
            bp.Set((int)Math.Floor(p.X), (int)Math.Floor(p.Y), (int)Math.Floor(p.Z));
            var block = ba.GetBlock(bp);
            if (block.Id != 0 && block.CollisionBoxes != null && block.CollisionBoxes.Length > 0) return false;
            p.Add(step);
        }
        return true;
    }

    internal static double GaussPublic() => Gauss();

    private static double Gauss()
    {
        double u1 = 1.0 - rand.NextDouble(), u2 = rand.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Sin(2.0 * Math.PI * u2);
    }
}

public class MeleeAdapter : IWeaponAdapter
{
    private readonly HolyOrderConfig cfg;
    public MeleeAdapter(HolyOrderConfig cfg) { this.cfg = cfg; }

    public bool Handles(ItemStack stack) => true;

    public WeaponProfile Profile(EntityKnight k, ItemSlot slot)
    {
        var s = slot.Itemstack;
        var c = s.Collectible;
        if (Weapons.IsFirearm(s)) return WeaponProfile.Unarmed with { CooldownSeconds = cfg.MeleeCooldown }; // an unloaded gun is no club
        var cls = c.Tool == EnumTool.Spear ? WeaponClass.Polearm : WeaponClass.Melee;
        return new WeaponProfile(cls, Items.Key(s), c.GetAttackPower(s), Math.Max(1.5f, c.GetAttackRange(s)), 0, cfg.MeleeCooldown, false, 0);
    }

    public bool Fire(EntityKnight knight, ItemSlot slot, Entity target) => false;

    /// <summary>
    /// A melee strike goes through exactly the same code path as a player's left click on an entity
    /// (Entity.OnInteract with Attack mode): same attack power, same tier, same armour handling on the target.
    /// </summary>
    public static float Strike(EntityKnight k, Entity target)
    {
        var slot = k.RightHandItemSlot;
        // A gun used in melee hits like a bare fist: its attack power is its shot, not a butt stroke. (cautious; the gun mod may differ)
        if (Weapons.IsFirearm(slot?.Itemstack)) slot = null;
        float before = target.WatchedAttributes.GetTreeAttribute("health")?.GetFloat("currenthealth") ?? 0;
        var hit = target.SelectionBox != null ? new Vec3d(0, target.SelectionBox.Y2 * 0.6, 0) : new Vec3d(0, 1, 0);
        // Vanilla EntityAgent.OnInteract(Attack) in 1.22.7 does "(byEntity as EntityPlayer).Player" without a null check,
        // so it throws for any non-player attacker (seen live: every knight swing failed with a NullReferenceException).
        // This is the same attack code path (damage, tier, stat multipliers, item hooks), minus the player-only parts.
        var stack = slot?.Itemstack;
        float damage = stack == null ? 0.5f : stack.Collectible.GetAttackPower(stack);
        int tier = stack == null ? 0 : stack.Collectible.GetToolTier(slot);
        damage *= k.Stats.GetBlended("meleeWeaponsDamage");
        if (target.Properties.Attributes?["isMechanical"].AsBool() == true) damage *= k.Stats.GetBlended("mechanicalsDamage");
        bool crit = false;
        if (stack != null) damage = stack.Collectible.GetDamageToEntity(damage, target, stack, ref crit);
        var src = new DamageSource
        {
            Source = EnumDamageSource.Entity, SourceEntity = k, CauseEntity = k, Type = EnumDamageType.BluntAttack, // as vanilla 1.22.7
            HitPosition = hit, DamageTier = tier
        };
        if (target.ReceiveDamage(src, damage) && target is EntityAgent victim) k.DidAttack(src, victim);
        if (slot != null && !slot.Empty)
        {
            string had = slot.Itemstack.Collectible.Code?.ToString();
            slot.Itemstack.Collectible.OnAttackingWith(k.World, k, target, slot);
            slot.MarkDirty();
            // Worn out on that blow, as a player's would be (bench08132: a lord died with an empty hand; this tells a
            // broken weapon apart from a lost one).
            if (slot.Empty) k.World.Logger.Notification("[HolyOrder] weapon broke: {0} ({1}) {2}", k.GetName(), k.EntityId, had);
        }
        float after = target.WatchedAttributes.GetTreeAttribute("health")?.GetFloat("currenthealth") ?? 0;
        return Math.Max(0, before - after);
    }
}

public class BowAdapter : IWeaponAdapter
{
    private readonly HolyOrderConfig cfg;
    public BowAdapter(HolyOrderConfig cfg) { this.cfg = cfg; }

    public bool Handles(ItemStack stack) => stack.Collectible is ItemBow;

    private static ItemSlot NextArrow(EntityKnight k) =>
        Items.Slots(k.KnightInv.Inventory, KnightSlots.FirstCarry).FirstOrDefault(s => !s.Empty && s.Itemstack.Collectible.Code.Path.StartsWith("arrow-"));

    public WeaponProfile Profile(EntityKnight k, ItemSlot slot)
    {
        int ammo = Items.Slots(k.KnightInv.Inventory, KnightSlots.FirstCarry).Where(s => !s.Empty && s.Itemstack.Collectible.Code.Path.StartsWith("arrow-")).Sum(s => s.StackSize);
        float dmg = slot.Itemstack.Collectible.Attributes?["damage"].AsFloat(0) ?? 0;
        var arrow = NextArrow(k);
        if (arrow != null) dmg += arrow.Itemstack.Collectible.Attributes?["damage"].AsFloat(0) ?? 0;
        return new WeaponProfile(WeaponClass.Ranged, Items.Key(slot.Itemstack), dmg, 1.5f, 24, cfg.BowDrawSeconds + 0.3f, true, ammo);
    }

    public bool Fire(EntityKnight k, ItemSlot slot, Entity target)
    {
        var arrowSlot = NextArrow(k);
        if (arrowSlot == null) return false;
        if (k.Pos.XYZ.DistanceTo(target.Pos.XYZ) < 3.5) return false; // never at arm's length (the arrow is kept)
        var bow = slot.Itemstack.Collectible;
        float damage = (bow.Attributes?["damage"].AsFloat(0) ?? 0) + (arrowSlot.Itemstack.Collectible.Attributes?["damage"].AsFloat(0) ?? 0);
        var stack = arrowSlot.TakeOut(1);
        arrowSlot.MarkDirty();
        float breakChance = stack.ItemAttributes?["breakChanceOnImpact"].AsFloat(0.5f) ?? 0.5f;
        string code = stack.ItemAttributes?["arrowEntityCode"].AsString("arrow-" + stack.Collectible.Variant["material"]) ?? "arrow-flint";
        float strength = k.Stats.GetBlended("bowDrawingStrength");
        if (strength <= 0) strength = 1;
        k.World.PlaySoundAt(new AssetLocation("sounds/bow-release"), k, null, false, 8);
        bool ok = Weapons.Launch(k, target, code, stack, damage, bow.Attributes?["damageTier"].AsInt(0) ?? 0, strength, 1 - breakChance, slot.Itemstack);
        if (!ok)
        {
            // Not loosed: the arrow goes back in the quiver.
            if (arrowSlot.Empty) arrowSlot.Itemstack = stack; else arrowSlot.Itemstack.StackSize += stack.StackSize;
            arrowSlot.MarkDirty();
            return false;
        }
        bow.DamageItem(k.World, k, slot);
        slot.MarkDirty();
        return ok;
    }
}

/// <summary>
/// Generic gun support driven by config, because the gun mod is not chosen yet.
/// Fires the gun mod's own projectile entity with the gun mod's own damage (read from item attributes by default).
/// Once the gun mod is known, a dedicated adapter that calls its API is the better option.
/// </summary>
public class FirearmAdapter : IWeaponAdapter
{
    private readonly FirearmConfig f;
    private readonly HolyOrderConfig cfg;
    public FirearmAdapter(FirearmConfig f, HolyOrderConfig cfg) { this.f = f; this.cfg = cfg; }

    public bool Handles(ItemStack stack) => f.Gun != null && Items.Matches(stack, f.Gun);

    private int Ammo(EntityKnight k) => Items.Count(Items.Slots(k.KnightInv.Inventory, KnightSlots.FirstCarry), f.Ammo ?? "-");
    private int Wadding(EntityKnight k) => f.Wadding == null ? int.MaxValue : Items.Count(Items.Slots(k.KnightInv.Inventory, KnightSlots.FirstCarry), f.Wadding);
    private static int Loaded(ItemStack gun) => gun.Attributes.GetBool("isLoaded") ? Math.Max(1, gun.Attributes.GetInt("shotsRemaining", 1)) : 0;

    private float DamageOf(ItemStack gun, ItemStack ammo)
    {
        if (f.Damage >= 0) return f.Damage;
        float d = gun.Collectible.Attributes?["damage"].AsFloat(0) ?? 0;
        if (ammo != null) d += ammo.Collectible.Attributes?["damage"].AsFloat(0) ?? 0;
        return d;
    }

    private float ShotDamage(EntityKnight k, ItemStack gun)
    {
        float stat = k.Stats.GetBlended("rangedWeaponsDamage");
        return DamageOf(gun, null) * (stat > 0 ? stat : 1);
    }

    public WeaponProfile Profile(EntityKnight k, ItemSlot slot)
    {
        var ammoSlot = Items.Find(Items.Slots(k.KnightInv.Inventory, KnightSlots.FirstCarry), f.Ammo ?? "-");
        if (f.Hitscan)
        {
            int rounds = Loaded(slot.Itemstack) + (Wadding(k) > 0 ? Ammo(k) * f.ShotsPerLoad : 0);
            return new WeaponProfile(WeaponClass.Firearm, Items.Key(slot.Itemstack), ShotDamage(k, slot.Itemstack),
                1.5f, f.EffectiveRange, f.ReloadSeconds / Math.Max(1, f.ShotsPerLoad), rounds > 0, rounds);
        }
        return new WeaponProfile(WeaponClass.Firearm, Items.Key(slot.Itemstack), DamageOf(slot.Itemstack, ammoSlot?.Itemstack),
            1.5f, f.EffectiveRange, f.ReloadSeconds, true, Ammo(k));
    }

    public bool Fire(EntityKnight k, ItemSlot slot, Entity target)
    {
        if (f.Hitscan) return FireHitscan(k, slot, target);
        var taken = Items.Take(Items.Slots(k.KnightInv.Inventory, KnightSlots.FirstCarry), f.Ammo ?? "-", 1);
        if (taken.Count == 0) return false;
        var ammo = taken[0];
        string proj = f.ProjectileEntity ?? ammo.ItemAttributes?["projectileEntity"].AsString(null);
        if (proj == null) { k.Api.Logger.Warning("[HolyOrder] No projectile entity configured for {0}", f.Gun); return false; }
        bool ok = Weapons.Launch(k, target, proj, ammo, DamageOf(slot.Itemstack, ammo), f.DamageTier, f.MuzzleVelocity, 0, slot.Itemstack);
        slot.Itemstack.Collectible.DamageItem(k.World, k, slot);
        slot.MarkDirty();
        return ok;
    }

    /// <summary>
    /// Gearlock-style guns: loading is a player-only GUI, so the knight does what it does: one cartridge and one wad of
    /// dry grass per load, the reload time spent (GUESS), then the gun's own isLoaded/shotsRemaining set. A shot hits
    /// instantly along the line of fire, with the same aim error as the bow, the gun's own damage times the
    /// rangedWeaponsDamage stat, and line of sight required.
    /// </summary>
    private bool FireHitscan(EntityKnight k, ItemSlot slot, Entity target)
    {
        var gun = slot.Itemstack;
        if (Loaded(gun) == 0) { Reload(k, slot); return false; }
        return Discharge(k, slot, target);
    }

    /// <summary>Work the loading: start (paying cartridge and wad), wait, then mark the gun loaded. Safe to call every tick.</summary>
    public void Reload(EntityKnight k, ItemSlot slot)
    {
        var gun = slot?.Itemstack;
        if (gun == null || !f.Hitscan || Loaded(gun) > 0) return;
        long now = k.World.ElapsedMilliseconds;
        {
            long until = gun.Attributes.GetLong("holyorder:reloadUntil");
            if (until == 0)
            {
                var pack = Items.Slots(k.KnightInv.Inventory, KnightSlots.FirstCarry).ToList();
                if (Ammo(k) == 0 || Wadding(k) == 0) return;
                Items.Take(pack, f.Ammo, 1);
                if (f.Wadding != null) Items.Take(pack, f.Wadding, 1);
                gun.Attributes.SetLong("holyorder:reloadUntil", now + (long)(f.ReloadSeconds * 1000));
                slot.MarkDirty();
                if (cfg.DebugChat) k.Api.Logger.Notification("[HolyOrder] knight {0} reloading {1} ({2} + {3}, {4}s)", k.EntityId, gun.Collectible.Code, f.Ammo, f.Wadding, f.ReloadSeconds);
                return;
            }
            if (now < until) return;
            int shots = gun.Collectible.Attributes?["MaxShots"].AsInt(f.ShotsPerLoad) ?? f.ShotsPerLoad;
            gun.Attributes.RemoveAttribute("holyorder:reloadUntil");
            gun.Attributes.SetBool("isLoaded", true);
            gun.Attributes.SetInt("shotsRemaining", Math.Max(1, shots));
            slot.MarkDirty();
            if (cfg.DebugChat) k.Api.Logger.Notification("[HolyOrder] knight {0} loaded {1}: {2} shot(s)", k.EntityId, gun.Collectible.Code, Math.Max(1, shots));
        }
    }

    private bool Discharge(EntityKnight k, ItemSlot slot, Entity target)
    {
        var gun = slot.Itemstack;
        int left = Loaded(gun) - 1;
        gun.Attributes.SetInt("shotsRemaining", left);
        gun.Attributes.SetBool("isLoaded", left > 0);
        k.World.PlaySoundAt(new AssetLocation("sounds/effect/explosion"), k, null, false, 32, 0.4f);
        gun.Collectible.DamageItem(k.World, k, slot);
        slot.MarkDirty();

        Vec3d from = k.Pos.XYZ.Add(0, k.LocalEyePos.Y, 0);
        Vec3d to = target.Pos.XYZ.Add(0, target.LocalEyePos.Y * 0.7, 0);
        double dist = from.DistanceTo(to);
        void Log(string what) { if (cfg.DebugChat) k.Api.Logger.Notification("[HolyOrder] knight {0} fired {1} at {2} ({3:0.0} blocks): {4}", k.EntityId, gun.Collectible.Code, target.Code, dist, what); }
        if (dist > f.EffectiveRange * 1.5) { Log("out of range"); return true; } // out of range: the ball falls short
        // Aim error as an angle; the target is hit if the error is inside its silhouette seen from here.
        double err = Math.Abs(Weapons.GaussPublic()) * cfg.AimErrorDegrees * GameMath.DEG2RAD;
        double halfWidth = Math.Max(0.3, (target.SelectionBox?.XSize ?? 0.6) / 2);
        if (Math.Atan2(halfWidth, dist) < err) { Log("missed"); return true; } // missed
        target.ReceiveDamage(new DamageSource
        {
            Source = EnumDamageSource.Entity, SourceEntity = k, CauseEntity = k, SourcePos = k.Pos.XYZ,
            Type = EnumDamageType.PiercingAttack, DamageTier = f.DamageTier
        }, ShotDamage(k, gun));
        Log($"hit for {ShotDamage(k, gun):0.0}, target health now {target.GetBehavior<Vintagestory.GameContent.EntityBehaviorHealth>()?.Health:0.0}");
        return true;
    }
}

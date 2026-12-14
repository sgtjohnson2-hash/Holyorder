using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// The knight body. Built on the vanilla dressed humanoid (villager look and outfits),
/// but with its own inventory: two hands, three armour slots and a carry pack.
/// </summary>
public class EntityKnight : EntityDressedHumanoid
{
    private EntityBehaviorKnightInventory inv;

    public EntityBehaviorKnightInventory KnightInv => inv ??= GetBehavior<EntityBehaviorKnightInventory>();
    public override ItemSlot RightHandItemSlot => KnightInv?.Inventory[KnightSlots.RightHand];
    public override ItemSlot LeftHandItemSlot => KnightInv?.Inventory[KnightSlots.LeftHand];

    /// <summary>Knights never despawn: they are a faction, not wildlife.</summary>
    public override bool ShouldDespawn => !Alive && base.ShouldDespawn;

    /// <summary>
    /// Vanilla only runs physics and path-following for entities within SimulationRange of a player; outside it the
    /// knights hung in place and every path failed. The Order has to live while nobody watches, so stay active
    /// (config KnightsAlwaysActive, default on).
    /// </summary>
    public override bool AlwaysActive => HolyOrderSystem.Instance?.Config?.KnightsAlwaysActive ?? true;

    /// <summary>
    /// Getting on a horse. The game's seat refuses anything that isn't a player (EntityRideableSeat.CanMount starts
    /// with "is not EntityPlayer: no"), which kept cavalry on foot. A knight is let on by the same rules a player
    /// meets, checked here: a free seat, an animal tame enough to ride (the game's own MinGeneration), and not owned
    /// by a player. Saddle and bridle are still the game's business: without them the horse won't move (its own
    /// CanRide checks), and an unbroken horse still bucks and throws him. Then the same mounting steps the game takes.
    /// </summary>
    public override bool TryMount(IMountableSeat onmount)
    {
        if (onmount == null) return false;
        if (onmount.CanMount(this)) return base.TryMount(onmount);
        var mount = onmount.Entity;
        var rideable = mount?.GetBehavior<EntityBehaviorRideable>();
        if (rideable == null || !mount.Alive) return false;
        if (onmount.Passenger != null && onmount.Passenger != this) return false;
        if (mount.WatchedAttributes.GetInt("generation") < rideable.MinGeneration) return false;
        if (mount.WatchedAttributes.GetTreeAttribute("ownedby")?.GetString("uid") != null) return false;

        onmount.Controls.FromInt(Controls.ToInt());
        if (MountedOn != null && MountedOn != onmount)
        {
            if (!TryUnmount()) return false;
        }
        doMount(onmount);
        var tree = new TreeAttribute();
        onmount.MountableToTreeAttributes(tree);
        WatchedAttributes["mountedOn"] = tree;
        if (World.Side == EnumAppSide.Server)
        {
            var sebh = MountedOn?.MountSupplier.OnEntity?.GetBehavior("seatable");
            if (sebh != null)
            {
                sebh.ToBytes(true);
                MountedOn?.MountSupplier.OnEntity.WatchedAttributes.MarkPathDirty("seatdata");
            }
            WatchedAttributes.MarkPathDirty("mountedOn");
        }
        return true;
    }

    /// <summary>An arrow or ball loosed by a knight (vanilla sets CauseEntity, but read the projectile too).</summary>
    private bool FromABrothersShot(DamageSource src)
    {
        if (src.SourceEntity is EntityKnight) return false; // a blow, not a shot
        var shooter = src.CauseEntity ?? (src.SourceEntity as IProjectile)?.FiredBy ?? (src.SourceEntity as EntityProjectile)?.FiredBy;
        var by = shooter as EntityKnight ?? (src.SourceEntity as IProjectile)?.FiredBy as EntityKnight ?? (src.SourceEntity as EntityProjectile)?.FiredBy as EntityKnight;
        // Only a shot from his own side glances off: rebels and brigands are fair game, and so are we to them.
        // His own arrow never hurts him either (bench0894-08105: every "friendly fire" death was a man killed by his own
        // arrow, killer = himself at distance 0; his brothers' shots already glanced off).
        return by != null && (by == this || (HolyOrderSystem.Instance?.SameSide(by.EntityId, EntityId) ?? true));
    }

    /// <summary>World ms when he last took real damage (0 = never). Rangers use it: a small beast that has not bitten him is kited, not fought.</summary>
    public long LastBittenMs;
    /// <summary>Who hurt him last (entity id; 0 = nobody).</summary>
    public long LastBiterId;

    public override bool ReceiveDamage(DamageSource damageSource, float damage)
    {
        if (World.Side == EnumAppSide.Server && HolyOrderSystem.Instance?.Config?.FriendlyFire != true && FromABrothersShot(damageSource))
        {
            if (HolyOrderSystem.Instance?.Config?.DebugChat == true)
                World.Logger.Notification("[HolyOrder] knight {0}: a brother's shot glanced off ({1:0.0} ignored)", EntityId, damage);
            return false;
        }
        // Armour must come off before the health behaviour subtracts hp, which runs before the brain behaviour.
        if (World.Side == EnumAppSide.Server && Alive)
            damage = Armor.Apply(this, damage, damageSource, GetBehavior<EntityBehaviorKnightBrain>()?.ShieldUp ?? false);
        bool hurt = base.ReceiveDamage(damageSource, damage);
        if (hurt && World.Side == EnumAppSide.Server && damage > 0)
        {
            LastBittenMs = World.ElapsedMilliseconds;
            if ((damageSource.SourceEntity ?? damageSource.CauseEntity) is { } biter && biter != this) LastBiterId = biter.EntityId;
            // Struck while working with a tool in hand: weapon out at once (tester 0.8.153: Sergeant Geoffrey and
            // Leofric died to wolves with no weapon in hand; the fight order comes a think later).
            if (Alive && damageSource.SourceEntity is { } src && src != this) GetBehavior<EntityBehaviorKnightBrain>()?.WeaponOutWhenHurt();
        }
        if (World.Side == EnumAppSide.Server && HolyOrderSystem.Instance?.Config?.DebugChat == true)
        {
            var by = damageSource.SourceEntity ?? damageSource.CauseEntity;
            World.Logger.Notification("[HolyOrder] knight {0} took {1:0.0} {2} after armour from {3} (hurt {4}, hp now {5:0.0})",
                EntityId, damage, damageSource.Type, by?.Code?.ToString() ?? damageSource.Source.ToString(), hurt,
                GetBehavior<EntityBehaviorHealth>()?.Health ?? -1);
        }
        return hurt;
    }
}

public static class KnightSlots
{
    public const int RightHand = 0;
    public const int LeftHand = 1;
    public const int Head = 2;
    public const int Body = 3;
    public const int Legs = 4;
    public const int FirstCarry = 5;
}

public class EntityBehaviorKnightInventory : EntityBehaviorContainer
{
    private InventoryGeneric inv;

    public EntityBehaviorKnightInventory(Entity entity) : base(entity) { }

    public override InventoryBase Inventory => inv;
    public override string InventoryClassName => "holyorderknightinv";
    public override string PropertyName() => "holyorder.knightinventory";

    // Hands are rendered by the held-item renderer, armour as gear, the pack stays invisible.
    protected override bool ShouldAddGearToShape(ItemSlot slot)
    {
        int idx = inv.GetSlotId(slot);
        return idx >= KnightSlots.Head && idx <= KnightSlots.Legs;
    }

    public override void Initialize(EntityProperties properties, JsonObject attributes)
    {
        Api = entity.World.Api;
        int carry = attributes["carrySlots"].AsInt(14);
        inv = new InventoryGeneric(KnightSlots.FirstCarry + carry, null, null);
        inv.LateInitialize(InventoryClassName + "-" + entity.EntityId, Api);
        loadInv();
        base.Initialize(properties, attributes);
    }

    public int FreeCarrySlots()
    {
        int n = 0;
        for (int i = KnightSlots.FirstCarry; i < inv.Count; i++) if (inv[i].Empty) n++;
        return n;
    }
}

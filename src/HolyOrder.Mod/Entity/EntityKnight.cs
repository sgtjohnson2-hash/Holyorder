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

    /// <summary>An arrow or ball loosed by a knight (vanilla sets CauseEntity, but read the projectile too).</summary>
    private bool FromABrothersShot(DamageSource src)
    {
        if (src.SourceEntity is EntityKnight) return false; // a blow, not a shot
        var shooter = src.CauseEntity ?? (src.SourceEntity as IProjectile)?.FiredBy ?? (src.SourceEntity as EntityProjectile)?.FiredBy;
        var by = shooter as EntityKnight ?? (src.SourceEntity as IProjectile)?.FiredBy as EntityKnight ?? (src.SourceEntity as EntityProjectile)?.FiredBy as EntityKnight;
        // Only a shot from his own side glances off: rebels and brigands are fair game, and so are we to them.
        return by != null && by != this && (HolyOrderSystem.Instance?.SameSide(by.EntityId, EntityId) ?? true);
    }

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

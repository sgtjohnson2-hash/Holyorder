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

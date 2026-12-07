using System;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace HolyOrder.Mod;

/// <summary>
/// Vanilla armour and shields only protect players, because the code reads the player's character inventory.
/// This is a line-by-line port of ModSystemWearableStats.handleDamaged / applyShieldProtection (1.22.7)
/// pointed at the knight's own armour slots. Same formula, same random hit location, same durability loss.
/// It gives knights exactly what a player wearing the same gear gets, nothing more.
/// </summary>
public static class Armor
{
    public static float Apply(EntityKnight k, float damage, DamageSource src, bool shieldActive)
    {
        damage = Shield(k, damage, src, shieldActive);
        if (damage <= 0) return 0;
        var type = src.Type;
        if (type != EnumDamageType.BluntAttack && type != EnumDamageType.PiercingAttack && type != EnumDamageType.SlashingAttack) return damage;
        if (src.Source == EnumDamageSource.Internal || src.Source == EnumDamageSource.Suicide) return damage;

        var inv = k.KnightInv?.Inventory;
        if (inv == null) return damage;
        double rnd = k.World.Rand.NextDouble();
        ItemSlot slot = (rnd -= 0.2) < 0 ? inv[KnightSlots.Head] : (rnd -= 0.5) < 0 ? inv[KnightSlots.Body] : inv[KnightSlots.Legs];

        if (slot.Empty
            || slot.Itemstack.Collectible.GetCollectibleInterface<IWearableStatsSupplier>() is not IWearableStatsSupplier ws
            || !ws.IsArmorType(slot)
            || slot.Itemstack.Collectible.GetRemainingDurability(slot.Itemstack) <= 0)
            return damage;

        var prot = ws.GetProtectionModifiers(slot);
        int weaponTier = src.DamageTier;
        float flat = prot.FlatDamageReduction;
        float perc = prot.RelativeProtection;
        for (int tier = 1; tier <= weaponTier; tier++)
        {
            bool above = tier > prot.ProtectionTier;
            float flatLoss = above ? prot.PerTierFlatDamageReductionLoss[1] : prot.PerTierFlatDamageReductionLoss[0];
            float percLoss = above ? prot.PerTierRelativeProtectionLoss[1] : prot.PerTierRelativeProtectionLoss[0];
            if (above && prot.HighDamageTierResistant) { flatLoss /= 2; percLoss /= 2; }
            flat -= flatLoss;
            perc *= 1 - percLoss;
        }
        float durabilityLoss = 0.5f + damage * Math.Max(0.5f, (weaponTier - prot.ProtectionTier) * 3);
        int durLoss = GameMath.RoundRandom(k.World.Rand, durabilityLoss);
        damage = Math.Max(0, damage - flat);
        damage *= 1 - Math.Max(0, perc);
        slot.Itemstack.Collectible.DamageItem(k.World, k, slot, durLoss);
        slot.MarkDirty();
        return damage;
    }

    private static float Shield(EntityKnight k, float damage, DamageSource src, bool active)
    {
        foreach (var slot in new[] { k.LeftHandItemSlot, k.RightHandItemSlot })
        {
            var attr = slot?.Itemstack?.ItemAttributes?["shield"];
            if (attr == null || !attr.Exists) continue;
            bool projectile = src.SourceEntity?.Properties.Attributes?["isProjectile"].AsBool(false) ?? false;
            string use = active ? "active" : "passive";
            float chance, absorb;
            if (projectile && attr["protectionChance"][use + "-projectile"].Exists)
            {
                chance = attr["protectionChance"][use + "-projectile"].AsFloat(0);
                absorb = attr["projectileDamageAbsorption"].AsFloat(2);
            }
            else
            {
                chance = attr["protectionChance"][use].AsFloat(0);
                absorb = attr["damageAbsorption"].AsFloat(2);
            }
            if (!src.GetAttackAngle(k.Pos.XYZ, out var attackYaw, out var attackPitch)) break;
            bool vertical = Math.Abs(attackPitch) > 65 * GameMath.DEG2RAD;
            bool inRange = vertical
                ? Math.Abs(GameMath.AngleRadDistance((float)(GameMath.PI - k.Pos.Pitch), (float)attackPitch)) < 30 * GameMath.DEG2RAD
                : Math.Abs(GameMath.AngleRadDistance(k.Pos.Yaw, (float)attackYaw)) < 60 * GameMath.DEG2RAD;
            if (!inRange) continue;
            if (k.World.Rand.NextDouble() < chance)
            {
                damage = Math.Max(0, damage - absorb);
                k.World.PlaySoundAt(new AssetLocation("sounds/held/shieldblock-wood-light"), k, null);
            }
            slot.Itemstack.Collectible.DamageItem(k.World, src.SourceEntity, slot, 1);
            slot.MarkDirty();
        }
        return damage;
    }
}

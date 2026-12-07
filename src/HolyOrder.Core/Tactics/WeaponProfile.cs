namespace HolyOrder.Core.Tactics;

public enum WeaponClass { None, Melee, Polearm, Ranged, Firearm }

/// <summary>
/// What a weapon can do, read from the item itself by the mod (attack power, range, reload).
/// The brain only uses this to decide positioning and target choice; damage is always applied by the game's own numbers.
/// </summary>
public sealed record WeaponProfile(
    WeaponClass Class,
    string ItemCode,
    float Damage,        // as the game reports it for this item (attackpower, or bow+arrow damage)
    float Reach,         // melee reach in blocks
    float EffectiveRange,// ranged: distance the AI is willing to shoot from
    float CooldownSeconds,
    bool NeedsAmmo,
    int AmmoAvailable)
{
    public static readonly WeaponProfile Unarmed = new(WeaponClass.None, "", 1, 1.6f, 0, 0.8f, false, 0);

    public bool IsRanged => Class is WeaponClass.Ranged or WeaponClass.Firearm;
    public bool CanShoot => IsRanged && (!NeedsAmmo || AmmoAvailable > 0);
    /// <summary>Rough damage-per-second used only for strength estimates.</summary>
    public double Dps => CooldownSeconds <= 0 ? Damage : Damage / CooldownSeconds;
}

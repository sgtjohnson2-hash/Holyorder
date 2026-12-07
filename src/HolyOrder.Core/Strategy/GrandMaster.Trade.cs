using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>Trade settings (the mod copies them from its config).</summary>
public sealed class TradeRules
{
    public bool Enabled = true;
    /// <summary>The Order keeps at least this many of anything before it sells the surplus.</summary>
    public int KeepAtLeast = 48;
    /// <summary>Days of food it keeps before it sells food.</summary>
    public double KeepFoodDays = 6;
    public string Money = "game:gear-rusty";
}

public sealed partial class GrandMaster
{
    public TradeRules TradeSettings { get; } = new();

    /// <summary>
    /// Trade with traders near home at their own prices: sell what the Order has beyond its needs for gears; buy, with
    /// gears it has earned (or been given as tithe), the arms and armour it lacks and can't yet make. Nothing is
    /// created: every item and every gear comes out of someone's inventory.
    /// </summary>
    private void PlanTrade(WorldSnapshot snap, List<KnightState> alive, List<Job> jobs)
    {
        var t = TradeSettings;
        if (!t.Enabled || HomeV is not V3 home || snap.Traders.Count == 0 || !snap.HomeChestExists) return;
        int gears = CountMatching(snap.ChestStock, t.Money);
        double foodDays = (snap.Stockpile.GetValueOrDefault(EquipmentPolicy.FoodKey)) / Math.Max(1, equipment.SatietyPerKnightPerDay * alive.Count);

        foreach (var tr in snap.Traders.Where(x => x.Pos.HorizontalDistanceTo(home) < 150))
        {
            long tid = tr.EntityId; var at = tr.Pos;
            // Sell the best-paying surplus he still wants.
            var sell = tr.Buys.Where(b => b.Value.Stock > 0 && b.Value.Price > 0 && tr.Assets >= b.Value.Price)
                .Select(b => (Code: b.Key, b.Value.Price, b.Value.Stock, Have: CountMatching(snap.ChestStock, b.Key)))
                .Where(x => x.Have > t.KeepAtLeast && !(IsFood(x.Code) && foodDays < t.KeepFoodDays))
                .OrderByDescending(x => x.Price).FirstOrDefault();
            if (sell.Code != null)
            {
                int n = Math.Min(Math.Min(sell.Have - t.KeepAtLeast, sell.Stock), Math.Max(1, tr.Assets / sell.Price));
                n = Math.Min(n, 32);
                jobs.Add(new Job { Label = $"Trade: sell {Short(sell.Code)}", Priority = 2.2, Slots = 1, PracticeKey = "trade", Where = at,
                    Affinity = tt => 0.5 + tt.Diligence * 0.3 + tt.Curiosity * 0.3,
                    CanDo = k => k.FreeSlots >= 3 && state.Knights[k.EntityId].Adult,
                    Make = _ => new Order { Kind = OrderKind.Trade, TargetEntityId = tid, Target = at, RecipeId = "sell", ResourceKind = sell.Code, Quantity = n, Reason = $"sell {Short(sell.Code)} to the trader" } });
            }
            // Buy what the armoury lacks: weapons, then armour and shields, then bows; never more than it can pay.
            if (gears <= 0) continue;
            var unarmed = alive.Count(k => k.Weapon.Class == Tactics.WeaponClass.None && state.Knights[k.EntityId].IsFighter);
            var unarmoured = alive.Count(k => k.ArmorCoverage < 0.34 && state.Knights[k.EntityId].IsFighter);
            var wants = new List<string>();
            if (unarmed > 0) wants.AddRange(equipment.Preferences[GearSlot.Weapon]);
            if (unarmoured > 0)
                foreach (var slot in new[] { GearSlot.Body, GearSlot.Head, GearSlot.Legs, GearSlot.Shield })
                    if (equipment.Preferences.TryGetValue(slot, out var prefs)) wants.AddRange(prefs);
            var buy = tr.Sells.Where(s => s.Value.Stock > 0 && s.Value.Price <= gears && wants.Any(w => Glob.Match(w, s.Key)))
                .OrderBy(s => wants.FindIndex(w => Glob.Match(w, s.Key))).ThenBy(s => s.Value.Price).FirstOrDefault();
            if (buy.Key != null)
            {
                string code = buy.Key; int price = buy.Value.Price;
                jobs.Add(new Job { Label = $"Trade: buy {Short(code)}", Priority = 3.5, Slots = 1, PracticeKey = "trade", Where = at,
                    CanDo = k => k.FreeSlots >= 2 && state.Knights[k.EntityId].Adult,
                    Make = _ => new Order { Kind = OrderKind.Trade, TargetEntityId = tid, Target = at, RecipeId = "buy", ResourceKind = code, Quantity = 1, Reason = $"buy {Short(code)} for {price} gears" } });
            }
        }
    }

    private static bool IsFood(string code) => code.Contains("bread") || code.Contains("meat") || code.Contains("fruit") || code.Contains("vegetable") || code.Contains("grain") || code.Contains("fish");
    private static string Short(string code) => code.Split(':').Last().Replace("-*", "").Replace("*", "");
}

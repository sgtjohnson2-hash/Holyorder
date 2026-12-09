using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace HolyOrder.Mod;

/// <summary>
/// The tithe chest by the gate. A player's payment is what he leaves in it: the chest's value when he closes it minus
/// its value when he opened it (so taking goods back out takes back the credit). The Order gets only what players
/// actually put in; a serf carries it to the stores.
/// </summary>
public sealed class Tithe
{
    private readonly ICoreServerAPI api;
    private readonly HolyOrderConfig cfg;
    private readonly Func<GrandMaster?> master;
    private IInventory? hooked;
    private readonly Dictionary<string, double> valueAtOpen = new();
    private readonly Dictionary<string, double> coinAtOpen = new();

    public Tithe(ICoreServerAPI api, HolyOrderConfig cfg, Func<GrandMaster?> master) { this.api = api; this.cfg = cfg; this.master = master; }

    /// <summary>Hooks the chest's open/close (the inventory object is new each time its chunk loads). Returns items waiting in it.</summary>
    public int Watch(FactionState state)
    {
        if (state.TitheChest is not BlockPos3 p || !state.Placed.Contains(FactionState.Key(p))) return 0;
        var inv = Items.ContainerAt(api.World, new BlockPos(p.X, p.Y, p.Z, 0));
        if (inv == null) return 0;
        if (!ReferenceEquals(inv, hooked) && inv is InventoryBase ib)
        {
            ib.OnInventoryOpened += plr => { if (plr != null) { valueAtOpen[plr.PlayerName] = ValueOf(inv, true); coinAtOpen[plr.PlayerName] = CoinOf(inv); } };
            ib.OnInventoryClosed += plr =>
            {
                if (plr == null || !valueAtOpen.Remove(plr.PlayerName, out double before)) return;
                double goods = ValueOf(inv, true) - before;
                double coin = CoinOf(inv) - (coinAtOpen.Remove(plr.PlayerName, out double c0) ? c0 : 0);
                if (Math.Abs(goods) < 0.01 && Math.Abs(coin) < 0.01 || master() is not GrandMaster gm) return;
                // The chest by the gate is the counting house too: deposits, repayments and payouts are booked there.
                double paidBefore = state.Subjects.TryGetValue(plr.PlayerName, out var s0) ? s0.TotalPaid : 0;
                gm.CreditCountingChest(plr.PlayerName, goods + coin, coin, api.World.Calendar.TotalDays);
                var sp = plr as IServerPlayer;
                if (state.Subjects.TryGetValue(plr.PlayerName, out var sub) && Math.Abs(sub.TotalPaid - paidBefore) >= 0.01)
                {
                    double tithe = sub.TotalPaid - paidBefore;
                    sp?.SendMessage(0, tithe > 0
                        ? $"The {state.Name} records your tithe ({tithe:0.#}). You are under its protection until day {sub.PaidUntilDays:0} (today is {api.World.Calendar.TotalDays:0})."
                        : $"You took back goods worth {-tithe:0.#}. Protection now runs until day {sub.PaidUntilDays:0}.", EnumChatType.Notification);
                }
                if (Math.Abs(coin) >= 0.01) sp?.SendMessage(0, $"The {state.Name}'s counting house: {gm.Bank(plr.PlayerName, "balance", 0, api.World.Calendar.TotalDays)}", EnumChatType.Notification);
            };
            hooked = inv;
        }
        return Items.Slots(inv).Where(s => !s.Empty).Sum(s => s.StackSize);
    }

    /// <summary>Coin in the chest, in pennies: the Order's silver and gold, and gears.</summary>
    public double CoinOf(IInventory inv)
    {
        if (master() is not GrandMaster gm) return 0;
        var m = gm.MoneySettings;
        double v = 0;
        foreach (var s in Items.Slots(inv).Where(s => !s.Empty))
        {
            string key = Items.Key(s.Itemstack);
            if (Glob.Match(m.SilverCoin, key)) v += s.StackSize;
            else if (Glob.Match(m.GoldCoin, key)) v += s.StackSize * m.GoldWorth;
            else if (Glob.Match(m.Gear, key)) v += s.StackSize * m.GearWorth;
        }
        return v;
    }

    /// <summary>Food by satiety (TitheSatietyPerValue each), listed goods by TitheItemValues, anything else 1 per item.</summary>
    public double ValueOf(IInventory inv, bool exceptCoin = false)
    {
        double v = 0;
        var m = master()?.MoneySettings;
        foreach (var s in Items.Slots(inv).Where(s => !s.Empty))
        {
            var st = s.Itemstack;
            string key = Items.Key(st);
            if (exceptCoin && m != null && m.Enabled && (Glob.Match(m.SilverCoin, key) || Glob.Match(m.GoldCoin, key) || Glob.Match(m.Gear, key))) continue;
            var listed = cfg.TitheItemValues.FirstOrDefault(kv => Glob.Match(kv.Key, key));
            if (listed.Key != null) { v += listed.Value * st.StackSize; continue; }
            float sat = Items.Satiety(st, api.World, null);
            v += sat > 0 ? sat * st.StackSize / Math.Max(1, cfg.TitheSatietyPerValue) : st.StackSize * cfg.TitheDefaultItemValue;
        }
        return v;
    }
}

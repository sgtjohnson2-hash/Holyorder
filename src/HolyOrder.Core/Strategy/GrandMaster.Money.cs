using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Economy;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>Someone's money held by the Order: a member, a guild, a player. Every coin behind it lies in the treasury chest.</summary>
public sealed class Account
{
    public string Holder { get; set; } = "";
    /// <summary>Silver pennies the Order owes the holder (his deposit, or wages paid into his keeping).</summary>
    public double Balance { get; set; }
    /// <summary>What a borrower owes back, interest included, and when.</summary>
    public double Loan { get; set; }
    public double LoanDueDays { get; set; } = -1;
    public double LoanTakenDays { get; set; } = -1;
    /// <summary>Paydays missed (wage earners) or rents missed (burghers).</summary>
    public int Arrears { get; set; }
    /// <summary>A player said "deposit": the coin he next leaves in the counting chest is his deposit, not tithe.</summary>
    public bool DepositNext { get; set; }
    /// <summary>Coin put out in the counting chest for him to collect (already taken off his balance).</summary>
    public double AwaitingCollection { get; set; }
    /// <summary>Coin still to be carried from the treasury to the counting chest for him.</summary>
    public double ToCarry { get; set; }
}

public sealed class MoneyRules
{
    public bool Enabled { get; set; } = true;
    /// <summary>The Order's coin: struck (chiselled) from real ingots. Values in silver pennies. GUESS: vanilla metal bit codes.</summary>
    public string SilverCoin { get; set; } = "game:metalbit-silver";
    public string GoldCoin { get; set; } = "game:metalbit-gold";
    public double GoldWorth { get; set; } = 10;
    /// <summary>Gears are what traders (and many players) pay in; the counting house takes them at this worth.</summary>
    public string Gear { get; set; } = "game:gear-rusty";
    public double GearWorth { get; set; } = 10;
    /// <summary>Weekly wages, in pennies, before the bread-price index. Knights and clergy took vows, not wages; serfs owe service.</summary>
    public double WageManAtArms { get; set; } = 3;
    public double WageSergeant { get; set; } = 5;
    public double WageRanger { get; set; } = 4;
    public double WageJourneyman { get; set; } = 2;
    /// <summary>Per craft job done by a burgher or a guildsman.</summary>
    public double PieceRate { get; set; } = 1;
    /// <summary>Weekly rent and dues a burgher owes for his house and his place at the market.</summary>
    public double BurgherRent { get; set; } = 1;
    public double MasterFee { get; set; } = 10;
    /// <summary>Strike coin until the treasury holds this many weeks of wages (plus a floor).</summary>
    public double ReserveWeeks { get; set; } = 4;
    public double ReserveFloor { get; set; } = 20;
    /// <summary>A loan costs this much per 30 days; it is due after LoanDays and called in LoanGraceDays later.</summary>
    public double LoanInterestPerMonth { get; set; } = 0.05;
    public double LoanDays { get; set; } = 30;
    public double LoanGraceDays { get; set; } = 7;
    /// <summary>A subject may borrow up to this share of what he has ever paid the Order (tithe and deposits), and never more than the Order can spare.</summary>
    public double LoanToPaid { get; set; } = 0.5;
}

/// <summary>
/// Money, as the medieval Templars kept it. Coin is struck from silver and gold the Order mines and smelts itself,
/// and only from that: every penny in anyone's account lies in the treasury chest. The Order pays wages to the men who
/// serve for pay, piece rates to its townsmen, and takes rent and dues back. It keeps deposits for players, pays them
/// out at the counting chest by the gate, and lends at interest to subjects in good standing. Prices follow scarcity in
/// the Order's own stores.
/// </summary>
public sealed partial class GrandMaster
{
    public MoneyRules MoneySettings { get; } = new();
    /// <summary>Base worth in pennies of goods (the mod passes its item value table).</summary>
    public Dictionary<string, double> BaseValues { get; set; } = new();
    private double lastVault;

    /// <summary>All coin in the treasury chest, in pennies.</summary>
    private double Vault(Dictionary<string, int> chest)
    {
        var m = MoneySettings;
        return CountMatching(chest, m.SilverCoin) + CountMatching(chest, m.GoldCoin) * m.GoldWorth + CountMatching(chest, m.Gear) * m.GearWorth;
    }

    /// <summary>What the Order owes to account holders.</summary>
    public double Owed => state.Ledger.Values.Sum(a => Math.Max(0, a.Balance) + a.ToCarry);

    /// <summary>The Order's own coin: the treasury less what it holds for others.</summary>
    public double Treasury => lastVault - Owed;

    private Account AccountOf(string key)
    {
        if (!state.Ledger.TryGetValue(key, out var a)) state.Ledger[key] = a = new Account { Holder = key };
        return a;
    }
    private static string Member(long id) => "p:" + id;
    private static string PlayerKey(string name) => "player:" + name;

    /// <summary>Moves coin from the Order to an account (wages, piece rates). False if the Order can't cover it.</summary>
    private bool PayFromTreasury(string to, double amount)
    {
        if (amount <= 0 || Treasury < amount) return false;
        AccountOf(to).Balance += amount;
        return true;
    }

    /// <summary>Moves coin between accounts or back to the Order (to == null). False if the payer lacks it.</summary>
    private bool Transfer(string from, string? to, double amount)
    {
        var a = AccountOf(from);
        if (amount <= 0 || a.Balance < amount) return false;
        a.Balance -= amount;
        if (to != null) AccountOf(to).Balance += amount;
        return true;
    }

    /// <summary>Price in pennies: base worth scaled by scarcity in the Order's stores (scarce dear, plentiful cheap).</summary>
    public double Price(string key, Dictionary<string, int> stock, int wanted = 16)
    {
        double b = BaseValues.FirstOrDefault(kv => Glob.Match(kv.Key, key)).Value;
        if (b <= 0) b = 0.25;
        int have = CountMatching(stock, key);
        return b * Math.Clamp(Math.Sqrt((wanted + 1.0) / (have + 1.0)), 0.25, 4);
    }

    /// <summary>Bread price index: wages follow the cost of food. 1 with two weeks of food in store; up to 3 in famine.</summary>
    private double BreadIndex(WorldSnapshot snap, int mouths)
    {
        double food = snap.Stockpile.TryGetValue(EquipmentPolicy.FoodKey, out int f) ? f : 0;
        double days = food / Math.Max(1, equipment.SatietyPerKnightPerDay * Math.Max(1, mouths));
        return Math.Clamp(Math.Sqrt(14 / Math.Max(0.5, days)), 0.7, 3);
    }

    private double WageOf(KnightProfile p)
    {
        var m = MoneySettings;
        if (!p.Adult || p.Clergy != ClergyRank.None || p.Estate.IsLord() || p.Estate is Estate.Squire or Estate.Serf && p.GuildRank != GuildRank.Journeyman) return 0;
        if (p.Ranger) return m.WageRanger;
        return p.Estate switch { Estate.ManAtArms => m.WageManAtArms, Estate.Sergeant => m.WageSergeant, _ => p.GuildRank == GuildRank.Journeyman ? m.WageJourneyman : 0 };
    }

    /// <summary>Once a think: the treasury, paydays, rents, loans.</summary>
    private void Money(WorldSnapshot snap, List<KnightState> alive)
    {
        var m = MoneySettings;
        if (!m.Enabled) return;
        double now = snap.TotalDays;
        lastVault = Vault(snap.ChestStock);
        if (state.MoneyStartedDays < 0)
        {
            if (lastVault <= 0) return;
            state.MoneyStartedDays = now; state.LastPaydayDays = now;
            D.Note("The first coin of the Order is struck and laid in the treasury. From now on the men-at-arms will be paid.");
        }
        foreach (var gone in state.Ledger.Keys.Where(k => k.StartsWith("p:") && !state.Knights.ContainsKey(long.Parse(k[2..]))).ToList())
        {
            // A dead man's money goes to his heirs (his spouse, else his eldest child), else to the Order.
            var acc = state.Ledger[gone];
            long id = long.Parse(gone[2..]);
            var heir = state.Knights.Values.Where(p => p.SpouseId == id || p.FatherId == id || p.MotherId == id).OrderByDescending(p => p.SpouseId == id).ThenBy(p => p.BornDays ?? 0).FirstOrDefault();
            if (heir != null && acc.Balance > 0) AccountOf(Member(heir.EntityId)).Balance += acc.Balance;
            state.Ledger.Remove(gone);
        }

        // Payday, weekly: wages by the bread price; rents and dues back from the burghers.
        if (now - state.LastPaydayDays >= 7)
        {
            state.LastPaydayDays = now;
            double index = BreadIndex(snap, state.Knights.Count);
            int paid = 0, unpaid = 0; double total = 0;
            foreach (var p in state.Knights.Values.ToList())
            {
                double w = Math.Round(WageOf(p) * index * PolityWageFactor, 1);
                if (w <= 0) continue;
                var acc = AccountOf(Member(p.EntityId));
                if (PayFromTreasury(acc.Holder, w)) { paid++; total += w; acc.Arrears = 0; if (state.GrandMasterId is long g) p.Bonds[g] = Math.Min(100, p.BondWith(g) + 2); }
                else
                {
                    unpaid++; acc.Arrears++;
                    // A missed payday or two is borne; after that a paid man feels cheated, and cheated men desert.
                    if (acc.Arrears >= 3 && state.GrandMasterId is long g) p.Bonds[g] = p.BondWith(g) - 8;
                    if (acc.Arrears >= 3 && p.ServesKnightId is long l) p.Bonds[l] = p.BondWith(l) - 8;
                }
            }
            int rents = 0;
            foreach (var p in state.Knights.Values.Where(p => p.Estate == Estate.Burgher && p.Adult))
            {
                var acc = AccountOf(Member(p.EntityId));
                if (Transfer(acc.Holder, null, m.BurgherRent * PolityRentFactor)) rents++;
                else { acc.Arrears++; if (state.Town != null) state.Town.Grievance = Math.Min(100, state.Town.Grievance + 1); }
            }
            Log($"Payday: {paid} paid {total:0.#} pennies (bread at {index:0.00}), {unpaid} unpaid; {rents} burgher rents taken. Treasury {Treasury:0.#}, held for others {Owed:0.#}.", now);
            if (unpaid > 0 && paid == 0) D.Note("Payday comes and the chest cannot meet it. The paid men go without.");
        }

        // Loans: interest by the month; called in past the grace; a defaulter loses the Order's protection.
        foreach (var (key, acc) in state.Ledger.Where(kv => kv.Key.StartsWith("player:") && kv.Value.Loan > 0).ToList())
        {
            string name = key[7..];
            if (now <= acc.LoanDueDays + m.LoanGraceDays) continue;
            if (acc.Balance > 0) { double take = Math.Min(acc.Balance, acc.Loan); acc.Balance -= take; acc.Loan -= take; } // his deposit answers for his debt first
            if (acc.Loan <= 0.001) { acc.Loan = 0; continue; }
            if (state.Subjects.TryGetValue(name, out var sub) && sub.PaidUntilDays > now)
            {
                sub.PaidUntilDays = now;
                D.Note($"{name} has not repaid the Order's loan ({acc.Loan:0.#} owed). He is no longer under its protection.");
                notices.Add(new Notice(name, $"Your loan of the {state.Name} is overdue ({acc.Loan:0.#} pennies). Until it is repaid you are not under our protection."));
            }
        }
    }

    /// <summary>Strike coin when the treasury runs low: the whole chain is real (ore, smelting, ingot, chisel).</summary>
    private void PlanMint(WorldSnapshot snap, List<Job> jobs)
    {
        var m = MoneySettings;
        if (!m.Enabled || state.Home == null || state.CompletedStage < 1) return;
        double bill = state.Knights.Values.Sum(WageOf);
        double target = bill * m.ReserveWeeks + m.ReserveFloor + Owed;
        if (Vault(snap.ChestStock) >= target) return;
        var plan = planner.Plan(m.SilverCoin, (int)Math.Min(40, Math.Ceiling(target - Vault(snap.ChestStock))), snap.Stockpile);
        if (plan != null) AddPlanJobs(plan, state.MoneyStartedDays < 0 ? 2.2 : 2.8, "Strike coin", jobs);
    }

    /// <summary>Coin a depositor asked for is carried from the treasury to the counting chest by the gate.</summary>
    private void PlanPayouts(List<Job> jobs)
    {
        if (state.TitheChest is not BlockPos3 counting || !state.Placed.Contains(FactionState.Key(counting)) || HomeChestPos is not BlockPos3 home) return;
        foreach (var acc in state.Ledger.Values.Where(a => a.ToCarry >= 1))
        {
            var a = acc;
            int n = (int)Math.Floor(a.ToCarry);
            jobs.Add(new Job { Label = $"Pay out {n} to {a.Holder[7..]}", Priority = 4.2, Slots = 1, PracticeKey = "trade", Where = home.Center,
                CanDo = k => k.FreeSlots >= 2,
                Make = _ => { a.ToCarry -= n; a.AwaitingCollection += n;
                    return new Order { Kind = OrderKind.Haul, ResourceKind = MoneySettings.SilverCoin, Quantity = n, Waypoints = new() { home.Center }, Target = counting.Center, Reason = "pay out a deposit" }; } });
        }
    }

    /// <summary>A craft job by a townsman or guildsman earns the piece rate.</summary>
    private void PayPieceRate(KnightProfile p, Order o)
    {
        if (!MoneySettings.Enabled || state.MoneyStartedDays < 0 || o.Kind != OrderKind.Craft) return;
        if (p.Estate != Estate.Burgher && p.GuildCraft == null) return;
        PayFromTreasury(Member(p.EntityId), MoneySettings.PieceRate * (p.GuildRank == GuildRank.Master ? 1.5 : 1));
    }

    /// <summary>A journeyman pays his master's fee to the guild box before he is admitted (when there is coin at all).</summary>
    private bool PaysMasterFee(KnightProfile p, Guild g) =>
        !MoneySettings.Enabled || state.MoneyStartedDays < 0 || Transfer(Member(p.EntityId), "guild:" + g.Craft, MoneySettings.MasterFee);

    /// <summary>
    /// A player speaks to the Order about money (the mod routes "deposit", "withdraw N", "borrow N", "repay", "balance").
    /// Returns the reply, in the speaker's voice.
    /// </summary>
    public string Bank(string player, string verb, double amount, double now)
    {
        var m = MoneySettings;
        if (!m.Enabled) return "We keep no counting house.";
        var acc = AccountOf(PlayerKey(player));
        var sub = state.Subjects.GetValueOrDefault(player);
        switch (verb)
        {
            case "balance":
                return $"We hold {acc.Balance:0.#} pennies of yours{(acc.Loan > 0 ? $", and you owe us {acc.Loan:0.#}, due by day {acc.LoanDueDays:0}" : "")}{(acc.AwaitingCollection + acc.ToCarry > 0 ? $"; {acc.AwaitingCollection + acc.ToCarry:0} wait for you at the counting chest by the gate" : "")}.";
            case "deposit":
                acc.DepositNext = true;
                return "Leave your coin or gears in the chest by the gate, and the Order will keep them for you. Ask for them again at any time.";
            case "repay":
                acc.DepositNext = true;
                return acc.Loan > 0 ? $"You owe {acc.Loan:0.#}. Leave it in the chest by the gate." : "You owe us nothing.";
            case "withdraw":
                if (amount <= 0) amount = Math.Floor(acc.Balance);
                if (amount > acc.Balance) return $"We hold only {acc.Balance:0.#} of yours.";
                if (state.TitheChest == null) return "We have no counting chest yet. Come back when the gate is built.";
                if (lastVault - state.Ledger.Values.Sum(a => a.ToCarry) < amount) return "The treasury cannot pay that out today. Come back in a few days.";
                acc.Balance -= amount; acc.ToCarry += amount;
                return $"{amount:0} pennies will be laid in the chest by the gate for you. Take only what is yours.";
            case "borrow":
                if (sub == null || !sub.IsProtected(now)) return "The Order lends only to those under its protection.";
                if (acc.Loan > 0) return "Repay what you owe first.";
                double limit = Math.Floor(Math.Min(sub.TotalPaid * m.LoanToPaid, Math.Max(0, Treasury - state.Knights.Values.Sum(WageOf) * 2)));
                if (amount <= 0 || amount > limit) return limit < 1 ? "We cannot lend to you now." : $"We can lend you up to {limit:0}.";
                acc.Loan = Math.Round(amount * (1 + m.LoanInterestPerMonth * m.LoanDays / 30), 1);
                acc.LoanTakenDays = now; acc.LoanDueDays = now + m.LoanDays;
                acc.ToCarry += amount;
                D.Note($"The Order lends {player} {amount:0} pennies, {acc.Loan:0.#} to be repaid by day {acc.LoanDueDays:0}.");
                return $"So be it: {amount:0} now, {acc.Loan:0.#} back by day {acc.LoanDueDays:0}. It will be in the chest by the gate.";
        }
        return "";
    }

    /// <summary>
    /// The mod reports a player's dealings with the counting chest by the gate: goods and coin he left (or took).
    /// Coin he said was a deposit, or that repays his loan, is booked to his account; coin laid out for him and taken
    /// is struck off; the rest is tithe, as before.
    /// </summary>
    public void CreditCountingChest(string player, double value, double coin, double now)
    {
        if (!MoneySettings.Enabled) { CreditTithe(player, value, now); return; }
        var acc = AccountOf(PlayerKey(player));
        if (coin > 0 && (acc.DepositNext || acc.Loan > 0))
        {
            double toLoan = Math.Min(acc.Loan, coin);
            acc.Loan -= toLoan;
            if (toLoan > 0 && acc.Loan <= 0.001) { acc.Loan = 0; D.Note($"{player} has repaid the Order's loan."); }
            if (acc.DepositNext) acc.Balance += coin - toLoan;
            else if (coin - toLoan > 0) CreditTithe(player, coin - toLoan, now);
            acc.DepositNext = false;
            value -= coin;
        }
        else if (coin < 0 && acc.AwaitingCollection > 0)
        {
            double taken = Math.Min(acc.AwaitingCollection, -coin);
            acc.AwaitingCollection -= taken;
            value += taken;
        }
        if (Math.Abs(value) >= 0.01) CreditTithe(player, value, now);
    }
}

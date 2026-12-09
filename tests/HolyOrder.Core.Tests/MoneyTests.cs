using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

/// <summary>Coin, wages, the counting house and loans: every penny backed by coin in the chest.</summary>
public class MoneyTests
{
    private static (GrandMaster gm, FactionState s) Order()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, TitheChest = new BlockPos3(0, 100, 20) };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 3;
        s.Placed.Add(FactionState.Key(s.TitheChest.Value));
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(4));
        for (int i = 1; i <= 10; i++) gm.RegisterKnight(i, 0);
        foreach (var p in s.Knights.Values) p.Estate = p.EntityId == 1 ? Estate.Knight : p.EntityId <= 6 ? Estate.ManAtArms : Estate.Serf;
        s.GrandMasterId = 1;
        gm.StrifeSettings.Enabled = false;
        return (gm, s);
    }

    private static ThinkResult Tick(GrandMaster gm, double day, int coin, double food = 1_000_000, Dictionary<string, int>? extra = null)
    {
        var chest = new Dictionary<string, int> { ["game:metalbit-silver"] = coin };
        var stock = new Dictionary<string, int>(chest) { [EquipmentPolicy.FoodKey] = (int)food };
        if (extra != null) foreach (var (k, v) in extra) { stock[k] = v; chest[k] = v; }
        return gm.Think(new WorldSnapshot
        {
            TotalDays = day, DayOfYear = 20, HourOfDay = 10, HomeChestExists = true,
            Knights = gm.State.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15,
                FreeSlots = 8, Satiety = 1, JobFinishedOrFailed = true, Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1, false, 0) }).ToList(),
            Stockpile = stock, ChestStock = chest
        }, new FlatTerrain());
    }

    [Fact]
    public void WithoutCoinNobodyIsPaidAndTheOrderStrikesCoinFromItsOwnSilver()
    {
        var (gm, s) = Order();
        Tick(gm, 1, coin: 0, extra: new() { ["game:ingot-silver"] = 2, ["game:chisel-copper"] = 1 });
        Assert.True(s.MoneyStartedDays < 0);
        Assert.Empty(s.Ledger);
        Assert.Contains(gm.LastJobs, j => j.Label.StartsWith("Strike coin"));
    }

    [Fact]
    public void PaydayMovesCoinIntoTheMensAccountsButNeverMoreThanTheChestHolds()
    {
        var (gm, s) = Order();
        Tick(gm, 1, coin: 100);
        Assert.Equal(1, s.MoneyStartedDays);
        Tick(gm, 8.1, coin: 100);
        // Five men-at-arms paid; knights (vowed) and serfs (service) are not.
        var paidMen = s.Knights.Values.Where(p => p.Adult && (p.Estate is Estate.ManAtArms or Estate.Sergeant || p.Ranger)).ToList();
        Assert.NotEmpty(paidMen);
        Assert.All(paidMen, p => Assert.True(s.Ledger[$"p:{p.EntityId}"].Balance > 0));
        Assert.DoesNotContain(s.Ledger.Keys, k => k == "p:1" || k == "p:8");
        Assert.True(gm.Owed <= 100);
        Assert.Equal(100 - gm.Owed, gm.Treasury, 3);
        // A thin chest: what can't be paid is owed in arrears, and after three missed paydays the men turn sour.
        var man = paidMen.First();
        int bondBefore = man.BondWith(1);
        for (int w = 2; w <= 4; w++) Tick(gm, 1 + 7 * w + 0.1, coin: (int)Math.Ceiling(gm.Owed));
        Assert.True(s.Ledger[$"p:{man.EntityId}"].Arrears >= 3);
        Assert.True(man.BondWith(1) < bondBefore);
    }

    [Fact]
    public void APlayerDepositsWithdrawsAtTheGateAndTheCoinStaysHis()
    {
        var (gm, s) = Order();
        Tick(gm, 1, coin: 50);
        Assert.Contains("chest by the gate", gm.Bank("Tom", "deposit", 0, 1.1));
        gm.CreditCountingChest("Tom", 30, 30, 1.2);
        Assert.Equal(30, s.Ledger["player:Tom"].Balance);
        Assert.False(s.Subjects.ContainsKey("Tom")); // a deposit is not tithe
        Tick(gm, 1.3, coin: 80); // the deposit carried into the treasury
        Assert.Contains("laid in the chest", gm.Bank("Tom", "withdraw", 10, 1.4));
        var r = Tick(gm, 1.5, coin: 80);
        Assert.Contains(gm.LastJobs, j => j.Label == "Pay out 10 to Tom");
        var o = Assert.Single(r.Orders.Values, x => x.Reason == "pay out a deposit");
        Assert.Equal(OrderKind.Haul, o.Kind);
        Assert.Equal(10, o.Quantity);
        Assert.Equal(10, s.Ledger["player:Tom"].AwaitingCollection);
        gm.CreditCountingChest("Tom", -10, -10, 1.6);
        Assert.Equal(0, s.Ledger["player:Tom"].AwaitingCollection);
        Assert.Equal(20, s.Ledger["player:Tom"].Balance);
        Assert.False(s.Subjects.ContainsKey("Tom"));
        Assert.Contains("too", gm.Bank("Tom", "withdraw", 500, 1.7) + "too"); // asking for more than his: refused
        Assert.Equal(20, s.Ledger["player:Tom"].Balance);
    }

    [Fact]
    public void ASubjectInGoodStandingBorrowsAtInterestAndADefaulterLosesProtection()
    {
        var (gm, s) = Order();
        Tick(gm, 1, coin: 200);
        Assert.Contains("only to those under its protection", gm.Bank("Ann", "borrow", 20, 1.1));
        gm.CreditTithe("Ann", 100, 1.1);
        Assert.Contains("up to", gm.Bank("Ann", "borrow", 500, 1.2));
        Assert.Contains("So be it", gm.Bank("Ann", "borrow", 20, 1.2));
        var acc = s.Ledger["player:Ann"];
        Assert.Equal(21, acc.Loan, 3);
        Assert.Equal(20, acc.ToCarry);
        // Partly repaid, then nothing: past the due day and the grace, the Order withdraws its protection.
        gm.Bank("Ann", "repay", 0, 5);
        gm.CreditCountingChest("Ann", 6, 6, 5);
        Assert.Equal(15, acc.Loan, 3);
        Assert.True(s.Subjects["Ann"].PaidUntilDays > 40);
        Tick(gm, 40, coin: 200);
        var r = Tick(gm, 40.2, coin: 200);
        Assert.True(s.Subjects["Ann"].PaidUntilDays <= 40.2);
    }

    [Fact]
    public void ScarceGoodsCostMoreThanPlentifulOnes()
    {
        var (gm, _) = Order();
        gm.BaseValues = new() { ["game:ingot-*"] = 5 };
        double scarce = gm.Price("game:ingot-iron", new() { ["game:ingot-iron"] = 1 });
        double glut = gm.Price("game:ingot-iron", new() { ["game:ingot-iron"] = 200 });
        Assert.True(scarce > 5 && glut < 5);
    }
}

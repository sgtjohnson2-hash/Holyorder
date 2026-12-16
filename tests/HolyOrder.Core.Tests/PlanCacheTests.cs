using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core;
using HolyOrder.Core.Economy;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Tactics;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Building;
using Xunit;

namespace HolyOrder.Core.Tests;

/// <summary>Live 0.8.4: PlanUseStock re-ran failing leather/brew plans every think and cost over a second.</summary>
public class PlanCacheTests
{
    private sealed class CountingBook : IRecipeBook
    {
        private readonly FakeRecipeBook inner = new();
        public int Calls;
        public List<string> Who = new();
        public IEnumerable<RecipeOption> WaysToMake(string k) { Calls++; Who.Add(k + " " + string.Join("<", new System.Diagnostics.StackTrace().GetFrames().Skip(1).Take(6).Select(f => f.GetMethod()?.Name))); return inner.WaysToMake(k); }
        public string? GatherKindFor(string k) => inner.GatherKindFor(k);
        public bool Matches(string k, string i) => inner.Matches(k, i);
    }

    [Fact]
    public void FailedPlansAreNotSearchedAgainEveryThink()
    {
        var book = new CountingBook();
        var gm = new GrandMaster(new FactionState { Home = new BlockPos3(0, 100, 0) }, new Relations(), new EquipmentPolicy(), book,
            new[] { "grid", "knap" }, new FakeMaterials(), new Rng(7)) { ShelterFirst = false };
        gm.State.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 4);
        for (int i = 1; i <= 4; i++) gm.RegisterKnight(i, 0);
        WorldSnapshot Snap(double sec, int sticks) => new()
        {
            HourOfDay = 9, TotalDays = 1 + sec / 2400, RealSeconds = sec,
            Knights = Enumerable.Range(1, 4).Select(i => new KnightState { EntityId = i, Pos = new V3(i, 100, 0), Health = 15, MaxHealth = 15,
                Weapon = WeaponProfile.Unarmed, FreeSlots = 8, Satiety = 1 }).ToList(),
            Stockpile = { [EquipmentPolicy.FoodKey] = 1_000_000, ["game:hide-raw-small"] = 3, ["game:stick"] = sticks },
        };
        gm.Think(Snap(1, 1), new FlatTerrain());
        // The first think lays out the workshop, which changes what can be made; re-planning is spread a few a think.
        for (int i = 1; i <= 10; i++) gm.Think(Snap(1 + i * 0.05, 1), new FlatTerrain());
        book.Calls = 0; book.Who.Clear();
        gm.Think(Snap(2, 1), new FlatTerrain());
        int sameStock = book.Calls;
        var who = string.Join(" || ", book.Who.Distinct());
        book.Calls = 0;
        gm.Think(Snap(3, 2), new FlatTerrain()); // stock changed: plans that worked are redone after 5 s, failures after 20 s
        Assert.True(sameStock == 0, $"re-planned with unchanged stock: {sameStock} lookups " + who);
        book.Calls = 0;
        gm.Think(Snap(30, 3), new FlatTerrain());
        Assert.True(book.Calls > 0, "plans must be refreshed after the window");
    }
}

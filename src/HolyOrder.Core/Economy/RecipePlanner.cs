using System;
using System.Collections.Generic;
using System.Linq;

namespace HolyOrder.Core.Economy;

/// <summary>An ingredient line from a real game recipe. MatchKey can be a wildcard ("game:stick", "game:log-*").</summary>
public sealed record Ingredient(string MatchKey, int Quantity, bool IsTool = false);

/// <summary>
/// One way to make an item, extracted by the mod from the game's own recipe registries.
/// Method tells the mod which executor runs it (grid, knapping, ...). The planner never invents recipes.
/// </summary>
public sealed record RecipeOption(string Id, string OutputKey, int OutputQuantity, string Method, List<Ingredient> Inputs);

public interface IRecipeBook
{
    IEnumerable<RecipeOption> WaysToMake(string matchKey);
    /// <summary>Resource kind a knight can gather to obtain this item directly (e.g. "game:flint" -> "flint"), or null.</summary>
    string? GatherKindFor(string matchKey);
    bool Matches(string matchKey, string itemKey);
}

public abstract record PlanStep;
public sealed record GatherStep(string Kind, string MatchKey, int Quantity) : PlanStep;
public sealed record CraftStep(RecipeOption Recipe, int Times) : PlanStep;

/// <summary>
/// Backward-chaining planner over real recipes: "I want a pickaxe" becomes
/// gather flint, gather sticks, knap a pickaxe head, craft pickaxe. Picks the option needing the least gathering.
/// </summary>
public sealed class RecipePlanner
{
    private readonly IRecipeBook book;
    private readonly ISet<string> supportedMethods;
    public int MaxDepth { get; set; } = 6;

    public RecipePlanner(IRecipeBook book, IEnumerable<string> supportedMethods)
    {
        this.book = book;
        this.supportedMethods = new HashSet<string>(supportedMethods);
    }

    /// <summary>Returns steps in execution order, or null if the item can't be obtained with known methods.</summary>
    public List<PlanStep>? Plan(string matchKey, int quantity, IReadOnlyDictionary<string, int> stockpile)
    {
        var virtualStock = new Dictionary<string, int>(stockpile);
        var steps = new List<PlanStep>();
        return Expand(matchKey, quantity, virtualStock, steps, 0, new HashSet<string>()) ? Merge(steps) : null;
    }

    /// <summary>Estimated number of gather actions to get the item. Used to compare options and to prioritise.</summary>
    public double Cost(string matchKey, int quantity, IReadOnlyDictionary<string, int> stockpile)
    {
        var plan = Plan(matchKey, quantity, stockpile);
        if (plan == null) return double.PositiveInfinity;
        return plan.Sum(s => s switch { GatherStep g => g.Quantity, CraftStep c => 0.5 * c.Times, _ => 0 });
    }

    private bool Expand(string key, int qty, Dictionary<string, int> stock, List<PlanStep> steps, int depth, HashSet<string> visiting)
    {
        int have = TakeFromStock(key, qty, stock);
        int need = qty - have;
        if (need <= 0) return true;
        if (depth > MaxDepth || visiting.Contains(key)) return false;

        // Option A: gather directly.
        string? kind = book.GatherKindFor(key);
        double gatherCost = kind != null ? need : double.PositiveInfinity;

        // Option B: cheapest recipe, trial-planned on a copy of the stockpile.
        List<PlanStep>? bestSteps = null;
        Dictionary<string, int>? bestStock = null;
        double bestCost = double.PositiveInfinity;
        visiting.Add(key);
        foreach (var r in book.WaysToMake(key).Where(r => supportedMethods.Contains(r.Method)))
        {
            int times = (int)Math.Ceiling(need / (double)Math.Max(1, r.OutputQuantity));
            var trialStock = new Dictionary<string, int>(stock);
            var trialSteps = new List<PlanStep>();
            bool ok = true;
            foreach (var ing in r.Inputs)
            {
                int ingQty = ing.IsTool ? 1 : ing.Quantity * times;
                if (!Expand(ing.MatchKey, ingQty, trialStock, trialSteps, depth + 1, visiting)) { ok = false; break; }
                if (ing.IsTool) Return(ing.MatchKey, trialStock); // tools are not consumed
            }
            if (!ok) continue;
            trialSteps.Add(new CraftStep(r, times));
            double c = trialSteps.Sum(s => s is GatherStep g ? g.Quantity : 0.5);
            if (c < bestCost) { bestCost = c; bestSteps = trialSteps; bestStock = trialStock; }
        }
        visiting.Remove(key);

        if (bestSteps != null && bestCost <= gatherCost)
        {
            steps.AddRange(bestSteps);
            foreach (var kv in bestStock!) stock[kv.Key] = kv.Value;
            // surplus output (e.g. 4 arrows from one craft) goes back to virtual stock
            return true;
        }
        if (kind != null)
        {
            steps.Add(new GatherStep(kind, key, need));
            return true;
        }
        return false;
    }

    private int TakeFromStock(string key, int qty, Dictionary<string, int> stock)
    {
        int taken = 0;
        foreach (var itemKey in stock.Keys.ToList())
        {
            if (taken >= qty) break;
            if (!book.Matches(key, itemKey)) continue;
            int t = Math.Min(stock[itemKey], qty - taken);
            stock[itemKey] -= t;
            taken += t;
        }
        return taken;
    }

    private void Return(string key, Dictionary<string, int> stock) =>
        stock[key] = (stock.TryGetValue(key, out int v) ? v : 0) + 1;

    private static List<PlanStep> Merge(List<PlanStep> steps)
    {
        // Merge duplicate gather steps of the same kind and key, keep crafting order.
        var result = new List<PlanStep>();
        foreach (var s in steps)
        {
            if (s is GatherStep g && result.OfType<GatherStep>().FirstOrDefault(x => x.Kind == g.Kind && x.MatchKey == g.MatchKey) is { } prev)
                result[result.IndexOf(prev)] = prev with { Quantity = prev.Quantity + g.Quantity };
            else result.Add(s);
        }
        // Gathering first, then crafts in dependency order.
        return result.OfType<GatherStep>().Cast<PlanStep>().Concat(result.OfType<CraftStep>()).ToList();
    }
}

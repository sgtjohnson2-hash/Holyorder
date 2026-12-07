using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Economy;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// Reads the server's real recipe registries (vanilla plus whatever mods add) so the planner works with the
/// recipes players use. Nothing is hard-coded: if the server's mods change a recipe, the knights adapt.
/// </summary>
public class VsRecipeBook : IRecipeBook
{
    private readonly ICoreAPI api;
    private readonly HolyOrderConfig cfg;
    private readonly List<RecipeOption> options = new();
    public readonly Dictionary<string, GridRecipe> GridById = new();
    public readonly Dictionary<string, KnappingRecipe> KnapById = new();

    public VsRecipeBook(ICoreAPI api, HolyOrderConfig cfg)
    {
        this.api = api;
        this.cfg = cfg;
        Build();
    }

    public int Count => options.Count;

    private void Build()
    {
        foreach (var r in api.World.GridRecipes)
        {
            if (!r.Enabled || r.Output?.ResolvedItemStack == null || r.ResolvedIngredients == null) continue;
            string id = "grid:" + (r.Name?.ToString() ?? r.Output.ResolvedItemStack.Collectible.Code.ToString()) + "#" + GridById.Count;
            var inputs = r.ResolvedIngredients.Where(i => i != null)
                .GroupBy(i => (key: i.Code.ToString(), tool: i.IsTool))
                .Select(g => new Ingredient(g.Key.key, g.Sum(i => i.Quantity), g.Key.tool))
                .ToList();
            GridById[id] = r;
            options.Add(new RecipeOption(id, r.Output.ResolvedItemStack.Collectible.Code.ToString(), r.Output.ResolvedItemStack.StackSize, "grid", inputs));
        }

        int k = 0;
        foreach (var r in api.GetKnappingRecipes())
        {
            var outStack = r.Output?.ResolvedItemStack;
            if (!r.Enabled || outStack == null || r.Ingredient == null) continue;
            string id = "knap:" + outStack.Collectible.Code + "#" + k++;
            KnapById[id] = r;
            options.Add(new RecipeOption(id, outStack.Collectible.Code.ToString(), outStack.StackSize, "knap",
                new List<Ingredient> { new(r.Ingredient.Code.ToString(), Math.Max(1, r.Ingredient.Quantity)) }));
        }
        api.Logger.Notification("[HolyOrder] Recipe book: {0} grid, {1} knapping recipes known.", GridById.Count, KnapById.Count);
    }

    public IEnumerable<RecipeOption> WaysToMake(string matchKey) =>
        options.Where(o => Glob.Match(matchKey, o.OutputKey));

    public string GatherKindFor(string matchKey)
    {
        foreach (var (pattern, kind) in cfg.GatherableItems)
            if (Glob.Match(pattern, matchKey) || Glob.Match(matchKey, pattern)) return kind;
        return null;
    }

    public bool Matches(string matchKey, string itemKey) => Glob.Match(matchKey, itemKey);
}

public class VsMaterialCatalog : IMaterialCatalog
{
    private readonly HolyOrderConfig cfg;
    public Func<Dictionary<string, int>> Stock = () => new();
    public VsMaterialCatalog(HolyOrderConfig cfg) { this.cfg = cfg; }

    /// <summary>Picks the first acceptable item the Order already has, else the first (preferred) option.</summary>
    public (string MatchKey, int Quantity)? ItemFor(Material m)
    {
        if (!cfg.Materials.TryGetValue(m.ToString(), out var opts) || opts.Count == 0) return null;
        var stock = Stock();
        foreach (var o in opts)
            if (stock.Any(kv => kv.Value >= o.Quantity && Glob.Match(o.Item, kv.Key))) return (o.Item, o.Quantity);
        return (opts[0].Item, opts[0].Quantity);
    }
}

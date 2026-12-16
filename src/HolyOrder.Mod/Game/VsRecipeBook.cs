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
    /// <summary>Clay forming recipes by option id, worked voxel by voxel on a real clay form.</summary>
    public readonly Dictionary<string, ClayFormingRecipe> ClayById = new();
    /// <summary>Smithing recipes by option id, worked on a real anvil.</summary>
    public readonly Dictionary<string, SmithingRecipe> SmithById = new();
    /// <summary>Workshop recipes (everything that is not grid or knapping), by id.</summary>
    public readonly Dictionary<string, WorkRecipe> WorkById = new();
    /// <summary>Codes of liquids (anything stored in a barrel/bucket rather than a chest slot).</summary>
    public readonly HashSet<string> Liquids = new();
    /// <summary>Grid recipes whose container must hold this many litres of water when crafting (dough).</summary>
    public readonly Dictionary<string, float> GridWater = new();

    public VsRecipeBook(ICoreAPI api, HolyOrderConfig cfg)
    {
        this.api = api;
        this.cfg = cfg;
        Build();
    }

    public int Count => options.Count;

    private void Build()
    {
        int traitSkipped = 0, tagSkipped = 0;
        foreach (var r in api.World.GridRecipes)
        {
            if (!r.Enabled || r.Output?.ResolvedItemStack == null || r.ResolvedIngredients == null) continue;
            // Class-locked recipes (crude bow and arrows need the hunter's "bowyer" trait): a knight has no class.
            if (!string.IsNullOrEmpty(r.RequiresTrait) && !cfg.CraftTraits.Contains(r.RequiresTrait)) { traitSkipped++; continue; }
            string id = "grid:" + (r.Name?.ToString() ?? r.Output.ResolvedItemStack.Collectible.Code.ToString()) + "#" + GridById.Count;
            var keyed = r.ResolvedIngredients.Where(i => i != null).Select(i => (ing: i, key: KeyOf(i))).ToList();
            if (keyed.Any(x => x.key == null)) { tagSkipped++; continue; }
            // A container that must hold a liquid (dough: a bucket or bowl with 1 L of water) is not used up: it is a
            // tool to the planner, and the crafter fills it at the water (requiresContent; vanilla returns the container).
            float litres = 0;
            foreach (var x in keyed)
                if (x.ing.RecipeAttributes?["requiresContent"]?.Exists == true) litres = Math.Max(litres, x.ing.RecipeAttributes["requiresLitres"].AsFloat(1));
            var inputs = keyed
                .GroupBy(x => (x.key, tool: x.ing.IsTool || x.ing.RecipeAttributes?["requiresContent"]?.Exists == true))
                .Select(g => new Ingredient(g.Key.key, g.Sum(x => x.ing.Quantity), g.Key.tool))
                .ToList();
            GridById[id] = r;
            if (litres > 0) GridWater[id] = litres;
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
                // Rock is knapped on a second stone of the kind (ItemStone: a stone in hand onto loose stones), so the
                // knapper needs two; flint is knapped on any ground (ItemFlint), one is enough. With one stone planned,
                // the knapper failed "needs two stones to knap" x68 in five minutes (fresh-world 0.8.48).
                new List<Ingredient> { new(r.Ingredient.Code.ToString(), Math.Max(r.Ingredient.Code.Path.StartsWith("stone") ? 2 : 1, r.Ingredient.Quantity)) }));
        }
        api.Logger.Notification("[HolyOrder] Tool tags read as: {0}. Skipped {1} class-locked and {2} unreadable grid recipes.",
            string.Join(", ", tagPatterns.Select(kv => $"{kv.Key} -> {kv.Value ?? "none"}")), traitSkipped, tagSkipped);
        try { BuildWorkshops(); }
        catch (Exception e) { api.Logger.Error("[HolyOrder] Reading workshop recipes failed, workshops disabled: {0}", e); }
        api.Logger.Notification("[HolyOrder] Recipe book: {0} grid, {1} knapping, {2} workshop recipes known ({3}).",
            GridById.Count, KnapById.Count, WorkById.Count,
            string.Join(", ", WorkById.Values.GroupBy(w => w.Option.Method).Select(g => $"{g.Count()} {g.Key}")));
    }

    private void AddWork(RecipeOption o, List<ItemStack> outputs, string liquidOut = null, int waterLitres = 0, float waterPortionsPerLitre = 100)
    {
        if (WorkById.ContainsKey(o.Id)) return;
        WorkById[o.Id] = new WorkRecipe { Option = o, Outputs = outputs, WaterLitres = waterLitres, WaterPortionsPerLitre = waterPortionsPerLitre };
        options.Add(o);
    }

    private static string K(CollectibleObject c) => c.Code.ToString();

    // Tag -> item pattern ("tool-axe" -> "game:axe-*"), worked out once from what the registry actually tags.
    private readonly Dictionary<string, string> tagPatterns = new();

    /// <summary>
    /// The planner's key for a recipe ingredient. 1.22 names most tools by tag ({ tags: ["tool-axe"], isTool: true })
    /// and leaves the code at its default "*:*". Read as a code, that is "any item at all": the planner then thought a
    /// log or a stick was an axe, planned firewood with no axe, and the craft failed at the grid (0.8.35 and before).
    /// A tag becomes the code pattern shared by the items that carry it; null if there is none (the recipe is skipped).
    /// </summary>
    private string KeyOf(CraftingRecipeIngredient i)
    {
        bool anyCode = i.Code == null || i.Code.Path == "*";
        if (!anyCode || i.Tags.IsEmpty) return anyCode && i.Tags.IsEmpty ? null : i.Code.ToString();
        string tagKey = i.Type + ":" + i.Tags.ToString();
        if (tagPatterns.TryGetValue(tagKey, out var known)) return known;
        var codes = new List<AssetLocation>();
        foreach (var c in api.World.Collectibles)
        {
            if (c?.Code == null || c.ItemClass != i.Type) continue;
            try { if (CraftingRecipeIngredient.CheckTags(i.Tags, new ItemStack(c), c)) codes.Add(c.Code); }
            catch { /* odd collectibles that can't make a plain stack */ }
        }
        // Group by the first code part (knife, shears for "tool-trimming"); the biggest family stands for the tag.
        var family = codes.GroupBy(c => (c.Domain, head: c.Path.Split('-')[0])).OrderByDescending(g => g.Count()).FirstOrDefault();
        string pattern = family == null ? null
            : family.Count() == 1 && !family.First().Path.Contains('-') ? family.First().ToString()
            : $"{family.Key.Domain}:{family.Key.head}-*";
        tagPatterns[tagKey] = pattern;
        return pattern;
    }

    /// <summary>
    /// Every workshop process the game has, turned into planner options: clay forming, pit-kiln firing, roasting,
    /// smelting and casting (pure metals and alloys), bloomery iron, smithing, barrels, querns, charcoal and ships.
    /// Inputs, outputs and quantities come from the game's own data; times are marked where they are estimates.
    /// </summary>
    private void BuildWorkshops()
    {
        var world = api.World;
        var all = world.Collectibles.Where(c => c?.Code != null).ToList();
        foreach (var c in all) if (c.Attributes?["waterTightContainerProps"].Exists == true) Liquids.Add(K(c));

        // ---- Clay forming: clay voxels, 25 per clay item. The labour estimate is only for planning; the knight shapes each voxel on a real clay form.
        foreach (var r in api.GetClayformingRecipes())
        {
            var outStack = r.Output?.ResolvedItemstack;
            var ing = r.Ingredient;
            if (!r.Enabled || outStack == null || ing == null) continue;
            int voxels = CountVoxels(r.Voxels);
            int clay = Math.Max(1, (int)Math.Ceiling(voxels / 25.0));
            string clayKey = ing.Code.ToString();
            ClayById["clay:" + K(outStack.Collectible) + ":" + r.RecipeId] = r;
            AddWork(new RecipeOption("clay:" + K(outStack.Collectible) + ":" + r.RecipeId, K(outStack.Collectible), outStack.StackSize, "clayform",
                new() { new Ingredient(clayKey, clay) }) { LabourSeconds = voxels * 0.12 }, new() { outStack });
        }

        // ---- Pit kiln: anything whose combustible props say "fire" (raw pottery). Fuel from the pit kiln's build stages.
        var kilnFuel = new List<Ingredient>();
        var pitkiln = world.Blocks.OfType<BlockPitkiln>().FirstOrDefault();
        if (pitkiln != null && pitkiln.BuildStagesByBlock.Count > 0)
        {
            var stages = pitkiln.BuildStagesByBlock.TryGetValue("*", out var st) ? st : pitkiln.BuildStagesByBlock.Values.First();
            foreach (var g in stages.Skip(1).Select(x => x.Materials?.FirstOrDefault()?.ItemStack).Where(x => x != null).GroupBy(x => K(x.Collectible)))
                kilnFuel.Add(new Ingredient(g.Key, g.Sum(x => x.StackSize)));
            // the first stage is the dry grass under the pots
            var first = stages[0].Materials?.FirstOrDefault()?.ItemStack;
            if (first != null) kilnFuel.Insert(0, new Ingredient(K(first.Collectible), first.StackSize));
        }
        foreach (var c in all)
        {
            var cp = c.CombustibleProps;
            if (cp?.SmeltedStack?.ResolvedItemstack == null) continue;
            var outStack = cp.SmeltedStack.ResolvedItemstack;
            int ratio = Math.Max(1, cp.SmeltedRatio);
            switch (cp.SmeltingType)
            {
                case EnumSmeltType.Fire:
                    // A pit kiln holds 4 items (fuel is paid per firing, so planning charges it per item: a cautious overestimate).
                    var inputs = new List<Ingredient> { new(K(c), ratio) };
                    // Fuel is laid per firing (a whole kiln's worth); planning charges it per item, a cautious overestimate.
                    inputs.AddRange(kilnFuel.Select(f => f with { Quantity = Math.Max(1, (int)Math.Ceiling(f.Quantity / 4.0)) }));
                    inputs.Add(new("game:firestarter", 1, IsTool: true));
                    AddWork(new RecipeOption("kiln:" + K(c), K(outStack.Collectible), outStack.StackSize, "kiln", inputs)
                        { Station = StationKind.Kiln, WaitHours = 20, MaxBatch = 4 }, new() { outStack });
                    break;
                case EnumSmeltType.Cook:
                case EnumSmeltType.Bake:
                case EnumSmeltType.Convert:
                    if (cp.RequiresContainer || cp.MeltingPoint > 900) break; // needs a pot or an oven
                    AddWork(new RecipeOption("roast:" + K(c), K(outStack.Collectible), outStack.StackSize, "roast",
                        new() { new(K(c), ratio), new("game:firewood", 2), new("game:firestarter", 1, IsTool: true) })
                        { Station = StationKind.Firepit, LabourSeconds = Math.Clamp(cp.MeltingDuration, 5, 60), MaxBatch = 6 }, new() { outStack });
                    break;
            }
        }

        // ---- Metals: what smelts into which ingot, how many units per item.
        var metalSources = new Dictionary<string, List<(string Item, double Units, float MeltingPoint)>>();
        foreach (var c in all)
        {
            var cp = c.CombustibleProps;
            var ingot = cp?.SmeltedStack?.ResolvedItemstack;
            if (cp == null || ingot == null || cp.SmeltingType != EnumSmeltType.Smelt || !ingot.Collectible.Code.Path.StartsWith("ingot-")) continue;
            string metal = ingot.Collectible.LastCodePart();
            double units = 100.0 * ingot.StackSize / Math.Max(1, cp.SmeltedRatio);
            if (!metalSources.TryGetValue(metal, out var l)) metalSources[metal] = l = new();
            l.Add((K(c), units, cp.MeltingPoint));
        }
        string crucible = all.OfType<BlockSmeltingContainer>().Select(K).FirstOrDefault(k => k.Contains("burned") || k.Contains("fired"));
        // Firepit with charcoal reaches about 1300C (GUESS from game data); iron needs the bloomery.
        const float firepitMax = 1300;
        var molds = all.OfType<Block>().Where(b => (b is BlockToolMold || b is BlockIngotMold)
            && (b.Code.Path.Contains("burned") || b.Code.Path.Contains("fired"))).ToList();
        foreach (var mold in molds)
        {
            int required = mold is BlockIngotMold ? 100 : mold.Attributes?["requiredUnits"].AsInt(100) ?? 100;
            JsonItemStack drop = mold is BlockIngotMold ? new JsonItemStack { Type = EnumItemClass.Item, Code = new AssetLocation("ingot-{metal}") }
                : mold.Attributes?["drop"].Exists == true ? mold.Attributes["drop"].AsObject<JsonItemStack>(null, mold.Code.Domain) : null;
            if (drop == null || crucible == null) continue;
            foreach (var (metal, sources) in metalSources)
            {
                var src = sources.Where(s => s.MeltingPoint <= firepitMax).OrderBy(s => s.Item.Contains("nugget") ? 0 : 1).FirstOrDefault();
                if (src.Item == null) continue;
                var outStack = ResolveDrop(drop, metal);
                if (outStack == null) continue;
                int qty = (int)Math.Ceiling(required / src.Units);
                AddWork(new RecipeOption($"cast:{K(mold)}:{metal}", K(outStack.Collectible), outStack.StackSize, "foundry", new()
                    {
                        new(src.Item, qty), new(crucible, 1, IsTool: true), new(K(mold), 1, IsTool: true), new("game:charcoal", Math.Max(4, required / 25)),
                        new("game:firestarter", 1, IsTool: true)
                    }) { Station = StationKind.Firepit, LabourSeconds = 40 + required / 10.0, MaxBatch = 1 }, new() { outStack });
            }
            // Alloys: mix the cheapest sources at the middle of each allowed ratio.
            foreach (var alloy in api.GetMetalAlloys().Where(a => a.Enabled && a.Output?.ResolvedItemstack != null))
            {
                string metal = alloy.Output.ResolvedItemstack.Collectible.LastCodePart();
                var inputs = new List<Ingredient>();
                bool ok = true;
                foreach (var part in alloy.Ingredients)
                {
                    string partMetal = part.ResolvedItemstack?.Collectible.LastCodePart();
                    var src = partMetal != null && metalSources.TryGetValue(partMetal, out var l) ? l.Where(s => s.MeltingPoint <= firepitMax).OrderBy(s => s.Item.Contains("nugget") ? 0 : 1).FirstOrDefault() : default;
                    if (src.Item == null) { ok = false; break; }
                    double share = (part.MinRatio + part.MaxRatio) / 2;
                    inputs.Add(new(src.Item, (int)Math.Ceiling(required * share / src.Units)));
                }
                var outStack = ok ? ResolveDrop(drop, metal) : null;
                if (outStack == null) continue;
                inputs.Add(new(crucible, 1, IsTool: true));
                inputs.Add(new(K(mold), 1, IsTool: true));
                inputs.Add(new("game:charcoal", Math.Max(4, required / 25)));
                inputs.Add(new("game:firestarter", 1, IsTool: true));
                AddWork(new RecipeOption($"alloy:{K(mold)}:{metal}", K(outStack.Collectible), outStack.StackSize, "foundry", inputs)
                    { Station = StationKind.Firepit, LabourSeconds = 50 + required / 10.0, MaxBatch = 1 }, new() { outStack });
            }
        }

        // ---- Bloomery: iron ore + charcoal -> iron bloom, smithed into an ingot on the anvil. Quantities are a GUESS.
        var bloom = world.GetItem(new AssetLocation("ironbloom"));
        if (bloom != null && metalSources.TryGetValue("iron", out var ironSrc))
        {
            var src = ironSrc.OrderBy(s => s.Item.Contains("nugget") ? 0 : 1).First();
            int oreQ = (int)Math.Ceiling(100 / src.Units);
            AddWork(new RecipeOption("bloomery:" + src.Item, K(bloom), 1, "bloomery",
                new() { new(src.Item, oreQ), new("game:charcoal", Math.Clamp((oreQ + 1) / 2, 1, 6)), new("game:firestarter", 1, IsTool: true) })
                { Station = StationKind.Bloomery, WaitHours = 10, MaxBatch = 1 }, new() { new ItemStack(bloom) });
        }

        // ---- Smithing on the anvil: one ingot is 42 voxels; a hit moves about one voxel (about 0.4 s, GUESS).
        foreach (var r in api.GetSmithingRecipes())
        {
            var outStack = r.Output?.ResolvedItemstack;
            var ing = r.Ingredient;
            if (!r.Enabled || outStack == null || ing == null) continue;
            int voxels = CountVoxels(r.Voxels);
            int work = Math.Max(1, (int)Math.Ceiling(voxels / 42.0));
            SmithById["smith:" + K(outStack.Collectible) + ":" + r.RecipeId] = r;
            AddWork(new RecipeOption("smith:" + K(outStack.Collectible) + ":" + r.RecipeId, K(outStack.Collectible), outStack.StackSize, "smith",
                new() { new(ing.Code.ToString(), work), new("game:hammer-*", 1, IsTool: true), new("game:charcoal", 2 + work), new("game:firestarter", 1, IsTool: true) })
                { Station = StationKind.Anvil, LabourSeconds = voxels * 0.4, MaxBatch = 1 }, new() { outStack });
        }

        // ---- Barrels: soaking, tanning, brewing. Water is drawn by the worker with a bucket; other liquids come from the cellar.
        foreach (var r in api.GetBarrelRecipes())
        {
            if (!r.Enabled || r.Output?.ResolvedItemstack == null || r.Ingredients == null) continue;
            var outStack = r.Output.ResolvedItemstack.Clone();
            bool liquidOut = Liquids.Contains(K(outStack.Collectible));
            var inputs = new List<Ingredient>();
            int water = 0;
            float perLitre = 100;
            bool ok = true;
            foreach (var ing in r.Ingredients)
            {
                var rs = ing.ResolvedItemStack;
                if (rs == null) { ok = false; break; }
                string key = ing.Code.ToString();
                bool liquid = Liquids.Contains(K(rs.Collectible)) || ing.Litres > 0;
                if (liquid)
                {
                    perLitre = rs.Collectible.Attributes?["waterTightContainerProps"]["itemsPerLitre"].AsFloat(100) ?? 100;
                    float litres = ing.Litres > 0 ? ing.Litres : ing.Quantity / perLitre;
                    if (key.Contains("waterportion")) { water = (int)Math.Ceiling(litres); continue; }
                    inputs.Add(new(key, (int)Math.Ceiling(litres * perLitre)));
                }
                else inputs.Add(new(key, ing.ConsumeQuantity ?? ing.Quantity));
            }
            if (!ok) continue;
            if (water > 0) inputs.Add(new("game:woodbucket*", 1, IsTool: true));
            if (liquidOut && r.Output.Litres > 0)
                outStack.StackSize = (int)Math.Ceiling(r.Output.Litres * (outStack.Collectible.Attributes?["waterTightContainerProps"]["itemsPerLitre"].AsFloat(100) ?? 100));
            // Solids only (salting meat: 2 salt and 1 raw meat, 20 days sealed): a barrel takes as many at once as its slots
            // hold, as a player fills it, not one cut a run. Anything with water or another liquid stays at one batch (the
            // water poured is for one batch).
            int batch = 1;
            if (water == 0 && !r.Ingredients.Any(i => i.Litres > 0 || Liquids.Contains(K(i.ResolvedItemStack.Collectible))))
                batch = Math.Max(1, r.Ingredients.Min(i => i.ResolvedItemStack.Collectible.MaxStackSize / Math.Max(1, i.ConsumeQuantity ?? i.Quantity)));
            AddWork(new RecipeOption("barrel:" + (r.Code ?? K(outStack.Collectible)) + ":" + r.RecipeId, K(outStack.Collectible), outStack.StackSize, "barrel", inputs)
                { Station = StationKind.Barrel, WaitHours = Math.Max(0.1, r.SealHours), MaxBatch = batch }, new() { outStack }, liquidOut ? K(outStack.Collectible) : null, water, perLitre);
        }

        // ---- Quern: grinding (grain to flour and the like).
        foreach (var c in all)
        {
            var gp = c.GrindingProps;
            var outStack = gp?.GroundStack?.ResolvedItemstack;
            if (outStack == null) continue;
            AddWork(new RecipeOption("quern:" + K(c), K(outStack.Collectible), outStack.StackSize, "quern", new() { new(K(c), 1) })
                { Station = StationKind.Quern, LabourSeconds = 4, MaxBatch = 16 }, new() { outStack });
        }

        // ---- Pot meals: the game's cooking recipes (porridge, meaty and vegetable stew, scrambled eggs) cooked in a fired
        // clay pot on the firepit. Each required ingredient fills its own cooking slot with one portion per serving; the
        // game's firepit decides whether it matches and how many servings come out. In a meal raw meat counts 420
        // satiety a portion where roasted it is 280, and grain is no food at all outside a meal or bread (1.22.7 assets).
        AddMeals(all);
        AddOven(all);

        // ---- Charcoal pit: firewood stacked, covered, burned. About 1 charcoal per firewood at good efficiency (game: firewood/4*efficiency per column-height, GUESS).
        var charcoal = world.GetItem(new AssetLocation("charcoal"));
        if (charcoal != null)
            // A pile of firewood in a pit two deep, a firepit over it (dry grass + 4 firewood) turned into the pit with one more,
            // lit and sealed with the spoil. The game decides the yield (about firewood / 4 x 0.5-1); 6 is the planning estimate.
            AddWork(new RecipeOption("charcoal", K(charcoal), 6, "charcoal", new() { new("game:firewood", 37), new("game:drygrass", 1), new("game:firestarter", 1, IsTool: true) })
                { Station = StationKind.Charcoal, WaitHours = 19, MaxBatch = 1 }, new() { new ItemStack(charcoal, 6) });

        // ---- Ships: the sailed boat's construction stages, plus 5 rollers to build it on.
        foreach (var et in world.EntityTypes.Where(e => e.Code.Path.StartsWith("boatconstruction-")))
        {
            var stages = et.Attributes?["stages"].AsArray<ConstructionStage>();
            if (stages == null) continue;
            var inputs = new List<Ingredient> { new("game:roller", 5) };
            foreach (var stage in stages)
                foreach (var req in stage.RequireStacks ?? Array.Empty<ConstructionIngredient>())
                {
                    string key = req.Code?.ToString();
                    if (key == null) continue;
                    var prev = inputs.FindIndex(i => i.MatchKey == key);
                    if (prev >= 0) inputs[prev] = inputs[prev] with { Quantity = inputs[prev].Quantity + req.Quantity };
                    else inputs.Add(new(key, req.Quantity));
                }
            string kind = et.Code.Path.Replace("boatconstruction-", "").Split('-')[0];
            AddWork(new RecipeOption("ship:" + et.Code, "holyorder:ship-" + kind, 1, "ship", inputs)
                { Station = StationKind.Dock, LabourSeconds = 120, MaxBatch = 1 }, new());
            break; // one ship design is enough
        }
    }

    /// <summary>Pot meal options by id: one entry per cooking slot to fill (item code, portions per serving).</summary>
    public readonly Dictionary<string, List<(string Code, int PerServing)>> MealSlots = new();

    /// <summary>
    /// Bread in the clay oven: every dough with bakingProperties, followed through its baking chain (dough -> part-baked ->
    /// perfect) to the perfect loaf. Up to four loaves a firing, on six firewood (BlockEntityOven bakeableCapacity 4,
    /// fuelitemCapacity 6).
    /// </summary>
    private void AddOven(List<CollectibleObject> all)
    {
        // Expanded Foods gives raw meat a baking chain too (raw -> partbaked -> cooked), and makes the firepit char it
        // (redmeat-raw smelts into redmeat-charred), so with EF the oven is where meat is properly cooked.
        static bool Done(CollectibleObject c) => c.Code.Path.EndsWith("-perfect") || c.Code.Path.EndsWith("-cooked");
        foreach (var d in all.OfType<Item>().Where(c => (c.Code.Path.StartsWith("dough-") || c.Code.Path.EndsWith("-raw")) && c.Attributes?["bakingProperties"].Exists == true))
        {
            CollectibleObject cur = d;
            for (int step = 0; step < 4 && cur != null && !Done(cur); step++)
            {
                string next = cur.Attributes?["bakingProperties"]["resultCode"].AsString();
                if (next == null) { cur = null; break; }
                if (!next.Contains(':')) next = cur.Code.Domain + ":" + next;
                cur = api.World.GetItem(new AssetLocation(next));
            }
            if (cur == null || !Done(cur) || cur == d) continue;
            var inputs = new List<Ingredient> { new(K(d), 1), new("game:firewood", 2), new("game:firestarter", 1, IsTool: true) };
            AddWork(new RecipeOption("oven:" + K(d), K(cur), 1, "oven", inputs) { Station = StationKind.Oven, LabourSeconds = 20, MaxBatch = 4 }, new());
        }
    }

    private void AddMeals(List<CollectibleObject> all)
    {
        var potBlock = all.OfType<BlockCookingContainer>().FirstOrDefault(b => b.Code.Path.StartsWith("claypot-") && b.Code.Path.EndsWith("-fired"));
        var recipes = api.GetCookingRecipes();
        if (potBlock == null || recipes == null) return;
        int potSlots = potBlock.Attributes?["cookingContainerSlots"].AsInt(4) ?? 4;
        int slotMax = potBlock.Attributes?["maxContainerSlotStackSize"].AsInt(6) ?? 6;
        string potKey = "game:claypot-*-fired";
        var foods = all.OfType<Item>().Where(c => c.NutritionProps != null || c.Attributes?["nutritionPropsWhenInMeal"].Exists == true)
            .Where(c => !(c.NutritionProps?.Health < 0) && !(c.Attributes?["nutritionPropsWhenInMeal"]["health"].AsFloat(0) < 0)).ToList();
        foreach (var r in recipes)
        {
            // IsFood only means something for recipes that cook into an item (glue, dye...); meals have no CooksInto and
            // IsFood false, so testing it threw every meal away ("0 meal recipes" in every 1.22.7 run).
            if (!r.Enabled || r.CooksInto != null || r.Ingredients == null || r.Code == null) continue;
            var req = r.Ingredients.Where(i => i.MinQuantity > 0).ToList();
            if (req.Count == 0 || req.Sum(i => i.MinQuantity) > potSlots) continue;
            // The game's own matcher decides what fits each ingredient; liquids (soup's water, jam's honey) are left out.
            var fits = req.Select(i => foods.Where(c =>
            {
                var st = new ItemStack(c);
                return i.GetMatchingStack(st) != null && BlockLiquidContainerBase.GetContainableProps(st) == null;
            }).ToList()).ToList();
            if (fits.Any(l => l.Count == 0)) continue;
            foreach (var lead in fits[0])
            {
                var slots = new List<(string Code, int PerServing)>();
                for (int j = 0; j < req.Count; j++)
                {
                    var c = fits[j].Contains(lead) ? lead : fits[j][0];
                    int per = Math.Max(1, req[j].GetMatchingStack(new ItemStack(c))?.StackSize ?? 1);
                    for (int q = 0; q < req[j].MinQuantity; q++) slots.Add((K(c), per));
                }
                var inputs = slots.GroupBy(sl => sl.Code).Select(g => new Ingredient(g.Key, g.Sum(sl => sl.PerServing))).ToList();
                inputs.Add(new(potKey, 1, IsTool: true));
                inputs.Add(new("game:firewood", 1));
                inputs.Add(new("game:firestarter", 1, IsTool: true));
                int batch = Math.Max(1, Math.Min(potBlock.MaxServingSize, slots.Min(sl => slotMax / sl.PerServing)));
                string id = "meal:" + r.Code + ":" + K(lead);
                AddWork(new RecipeOption(id, "meal:" + r.Code, 1, "meal", inputs)
                    { Station = StationKind.Firepit, LabourSeconds = 10, MaxBatch = batch }, new());
                MealSlots[id] = slots;
            }
        }
    }

    private ItemStack ResolveDrop(JsonItemStack drop, string metal)
    {
        var j = drop.Clone();
        j.Code = j.Code.Clone();
        j.Code.Path = j.Code.Path.Replace("{metal}", metal);
        return j.Resolve(api.World, "holyorder mold drop", false) ? j.ResolvedItemstack : null;
    }

    private static int CountVoxels(bool[,,] v)
    {
        if (v == null) return 64;
        int n = 0;
        foreach (bool b in v) if (b) n++;
        return Math.Max(1, n);
    }

    public string StationItem(string station) => cfg.Stations.TryGetValue(station, out var item) ? item.Item : null;
    public IEnumerable<RecipeOption> ByMethod(string method) => options.Where(o => o.Method == method);

    // The planner asks the same keys thousands of times a second; scanning all ~15,000 options per call was the
    // other half of the startup freeze. The registry doesn't change after load, so cache per key.
    private readonly Dictionary<string, List<RecipeOption>> waysCache = new();
    public IEnumerable<RecipeOption> WaysToMake(string matchKey)
    {
        if (!waysCache.TryGetValue(matchKey, out var list))
            waysCache[matchKey] = list = options.Where(o => Glob.Match(matchKey, o.OutputKey)).ToList();
        return list;
    }

    public string GatherKindFor(string matchKey)
    {
        // A concrete item first ("game:stone-basalt" is knapstone), then a wildcard want ("game:stone-*" is any stones).
        foreach (var (pattern, kind) in cfg.GatherableItems)
            if (pattern == matchKey) return kind; // the exact item wins over an earlier wildcard ("game:stone-halite")
        foreach (var (pattern, kind) in cfg.GatherableItems)
            if (Glob.Match(pattern, matchKey)) return kind;
        foreach (var (pattern, kind) in cfg.GatherableItems)
            if (Glob.Match(matchKey, pattern)) return kind;
        return null;
    }

    public bool Matches(string matchKey, string itemKey) => Glob.Match(matchKey, itemKey);
}

/// <summary>A workshop recipe with the real output stacks (with attributes) the mod hands out when it is done.</summary>
public class WorkRecipe
{
    public RecipeOption Option;
    public List<ItemStack> Outputs = new();
    public int WaterLitres;
    public float WaterPortionsPerLitre = 100;
}

public class VsMaterialCatalog : IMaterialCatalog
{
    private readonly HolyOrderConfig cfg;
    public Func<Dictionary<string, int>> Stock = () => new();
    /// <summary>Whether a block exists on this server (the house banners only exist with ashenregalia 0.3+).</summary>
    public System.Func<string, bool> BlockExists = _ => false;
    public VsMaterialCatalog(HolyOrderConfig cfg) { this.cfg = cfg; }

    /// <summary>Picks the first acceptable item the Order already has, else the first (preferred) option.</summary>
    public (string MatchKey, int Quantity)? ItemForPlacement(Placement p)
    {
        if (p.Material == Material.Station && p.StationKind != null)
            return cfg.Stations.TryGetValue(StationKind.Family(p.StationKind), out var st) && st.Item != null ? (st.Item, st.Quantity) : null;
        if (p.Material == Material.Banner && p.Tag != null && cfg.Materials.ContainsKey("Banner"))
        {
            // A seat's colours (ashenregalia): the lord's house, the commoners' flails, or the Order's sun.
            string code = p.Tag.StartsWith("house:") ? $"ashenregalia:housebanner-{p.Tag[6..]}-ground-north"
                : p.Tag is "rising" or "outlaws" ? $"ashenregalia:housebanner-{p.Tag}-ground-north"
                : "ashenregalia:orderbanner-sun-ground-north";
            if (BlockExists(code)) return (code, 1);
        }
        // A door is hung only when the Order has one in hand; otherwise the doorway is left open, as before 0.8.141, so no
        // building waits on planks and a saw.
        if (p.Material == Material.Door)
            return ItemFor(p.Material) is (string dk, int dq) && Stock().Where(kv => Glob.Match(dk, kv.Key)).Sum(kv => kv.Value) >= dq ? (dk, dq) : null;
        // The cellar's stores: a storage vessel keeps food as a player keeps it down there; any other chest if the Order
        // has one in hand and no vessel.
        if (p.Material == Material.Chest && p.Tag == "cellar" && cfg.Materials.TryGetValue("Chest", out var chests)
            && chests.FirstOrDefault(o => o.Item.Contains("storagevessel")) is { } vessel)
        {
            var have = Stock();
            if (have.Keys.Any(k => Glob.Match(vessel.Item, k))) return (vessel.Item, vessel.Quantity);
            var other = ItemFor(p.Material);
            if (other is (string ok, _) && have.Keys.Any(k => Glob.Match(ok, k))) return other;
            return (vessel.Item, vessel.Quantity);
        }
        return ItemFor(p.Material);
    }

    public IReadOnlyList<(string MatchKey, int Quantity)> ExtrasForPlacement(Placement p) =>
        p.Material == Material.Station && StationKind.Family(p.StationKind ?? "") == StationKind.Firepit
            ? new[] { ("game:drygrass", 1) }
            : p.Material == Material.Station && StationKind.Family(p.StationKind ?? "") == StationKind.Bloomery
            ? new[] { ("game:bloomerychimney", 1) } : Array.Empty<(string, int)>();

    public IReadOnlyList<(string MatchKey, int Quantity)> OptionsFor(Material m) =>
        cfg.Materials.TryGetValue(m.ToString(), out var opts) ? opts.Select(o => (o.Item, o.Quantity)).ToList() : new List<(string, int)>();

    public (string MatchKey, int Quantity)? ItemFor(Material m)
    {
        if (!cfg.Materials.TryGetValue(m.ToString(), out var opts) || opts.Count == 0) return null;
        var stock = Stock();
        foreach (var o in opts)
            if (stock.Any(kv => kv.Value >= o.Quantity && Glob.Match(o.Item, kv.Key))) return (o.Item, o.Quantity);
        return (opts[0].Item, opts[0].Quantity);
    }
}

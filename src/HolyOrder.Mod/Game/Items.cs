using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knowledge;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>Inventory helpers. Every item a knight uses is taken out of a real slot; nothing is conjured.</summary>
public static class Items
{
    public static string Key(ItemStack s) => s.Collectible.Code.ToString();

    public static bool Matches(ItemStack s, string pattern) => s != null && Glob.Match(pattern, Key(s));

    public static IEnumerable<ItemSlot> Slots(IInventory inv, int from = 0)
    {
        for (int i = from; i < inv.Count; i++) yield return inv[i];
    }

    public static int Count(IEnumerable<ItemSlot> slots, string pattern) =>
        slots.Where(s => !s.Empty && Matches(s.Itemstack, pattern)).Sum(s => s.StackSize);

    public static ItemSlot Find(IEnumerable<ItemSlot> slots, string pattern) =>
        slots.FirstOrDefault(s => !s.Empty && Matches(s.Itemstack, pattern));

    /// <summary>Removes up to qty matching items, returns what was removed (possibly several stacks).</summary>
    public static List<ItemStack> Take(IEnumerable<ItemSlot> slots, string pattern, int qty)
    {
        var got = new List<ItemStack>();
        foreach (var s in slots)
        {
            if (qty <= 0) break;
            if (s.Empty || !Matches(s.Itemstack, pattern)) continue;
            int n = Math.Min(qty, s.StackSize);
            got.Add(s.TakeOut(n));
            s.MarkDirty();
            qty -= n;
        }
        return got;
    }

    /// <summary>Puts a stack into the first slots that accept it. Returns the leftover (null if all fit).</summary>
    public static ItemStack Give(IEnumerable<ItemSlot> slots, ItemStack stack, IWorldAccessor world)
    {
        if (stack == null) return null;
        var list = slots.ToList();
        foreach (var s in list.Where(s => !s.Empty && s.Itemstack.Equals(world, stack, GlobalConstants.IgnoredStackAttributes)))
        {
            int space = s.Itemstack.Collectible.MaxStackSize - s.StackSize;
            if (space <= 0) continue;
            int move = Math.Min(space, stack.StackSize);
            s.Itemstack.StackSize += move;
            stack.StackSize -= move;
            s.MarkDirty();
            if (stack.StackSize <= 0) return null;
        }
        foreach (var s in list.Where(s => s.Empty))
        {
            int move = Math.Min(stack.Collectible.MaxStackSize, stack.StackSize);
            var part = stack.Clone();
            part.StackSize = move;
            s.Itemstack = part;
            stack.StackSize -= move;
            s.MarkDirty();
            if (stack.StackSize <= 0) return null;
        }
        return stack;
    }

    public static IInventory ContainerAt(IWorldAccessor world, BlockPos pos) =>
        (world.BlockAccessor.GetBlockEntity(pos) as BlockEntityContainer)?.Inventory;

    public static void Add(Dictionary<string, int> stock, ItemStack s)
    {
        if (s == null) return;
        string k = Key(s);
        stock[k] = (stock.TryGetValue(k, out int v) ? v : 0) + s.StackSize;
    }

    /// <summary>
    /// Food value of a whole stack item: for plain food one item's satiety; for a meal container (a cooked pot, a bowl
    /// of stew, a sealed crock) every serving in it. Meals report no nutrition of their own (BlockMeal.GetNutritionProperties
    /// is null); the game sums the contents per serving (BlockMeal.GetContentNutritionProperties), and so do we.
    /// </summary>
    public static float Satiety(ItemStack s, IWorldAccessor world, Entity forEntity)
    {
        if (s.Collectible is IBlockMealContainer)
        {
            float per = ServingSatiety(s, world, forEntity, out float servings);
            return per * servings;
        }
        var props = s.Collectible.GetNutritionProperties(world, s, forEntity);
        return props == null || props.Satiety <= 0 || props.Health < 0 ? 0 : props.Satiety;
    }

    public static bool IsMeal(ItemStack s) => s?.Collectible is IBlockMealContainer;

    /// <summary>Satiety of one serving of a meal container, and how many servings it holds. 0 if empty, rotten or harmful.</summary>
    public static float ServingSatiety(ItemStack s, IWorldAccessor world, Entity forEntity, out float servings)
    {
        servings = 0;
        if (s?.Collectible is not IBlockMealContainer mc) return 0;
        servings = mc.GetQuantityServings(world, s);
        if (servings <= 0) return 0;
        var contents = mc.GetNonEmptyContents(world, s);
        if (contents == null || contents.Length == 0) return 0;
        var props = BlockMeal.GetContentNutritionProperties(world, new DummySlot(s), contents, forEntity as EntityAgent);
        if (props == null) return 0;
        float sat = 0, hp = 0;
        foreach (var p in props) { if (p == null) continue; sat += p.Satiety; hp += p.Health; }
        return sat <= 0 || hp < 0 ? 0 : sat;
    }

    /// <summary>Fat or beeswax: what a player presses onto a filled crock to seal it (item attribute canSealCrock).</summary>
    public static bool Seals(ItemStack s) => s?.ItemAttributes?["canSealCrock"].AsBool(false) == true;

    public static bool IsEmptyCrock(ItemStack s, IWorldAccessor world) =>
        s?.Collectible is BlockCrock c && c.GetQuantityServings(world, s) <= 0 && !s.Attributes.GetBool("sealed", false);

    public static bool IsEmptyBowl(ItemStack s) => s?.Block is Block b && b.Code.Path.StartsWith("bowl-") && b.Code.Path.EndsWith("-fired");

    /// <summary>
    /// Takes from a store what a cook serves a pot into: empty crocks (4 servings each), something to seal them,
    /// and bowls for what is left. Returns how many things were taken.
    /// </summary>
    public static int TakeVessels(IEnumerable<ItemSlot> store, IEnumerable<ItemSlot> pack, int servings, IWorldAccessor world)
    {
        var from = store.ToList(); var to = pack.ToList();
        int taken = 0;
        int crocks = (int)Math.Ceiling(servings / 4.0) - to.Count(s => IsEmptyCrock(s.Itemstack, world));
        int seals = crocks + to.Count(s => IsEmptyCrock(s.Itemstack, world)) - to.Where(s => Seals(s.Itemstack)).Sum(s => s.StackSize);
        int bowls = servings - to.Where(s => IsEmptyBowl(s.Itemstack)).Sum(s => s.StackSize);
        void Move(System.Func<ItemStack, bool> want, int n)
        {
            foreach (var s in from)
            {
                if (n <= 0) return;
                if (s.Empty || !want(s.Itemstack)) continue;
                var part = s.TakeOut(Math.Min(n, s.StackSize));
                s.MarkDirty();
                int got = part.StackSize;
                var left = Give(to, part, world);
                if (left != null) { Give(new[] { s }, left, world); got -= left.StackSize; n = 0; }
                n -= got; taken += got;
            }
        }
        Move(st => IsEmptyCrock(st, world), crocks);
        if (crocks > 0 || to.Any(s => IsEmptyCrock(s.Itemstack, world))) Move(Seals, Math.Max(0, seals));
        Move(IsEmptyBowl, bowls);
        return taken;
    }

    /// <summary>
    /// Serves a cooked pot out as a player does (the game's own BlockCookedContainerBase.ServeIntoStack): into empty
    /// crocks first, each sealed with fat or beeswax if there is any (a sealed meal spoils at a tenth of the rate), then
    /// into bowls one at a time. The empty pot is left for the next meal. Returns the number of vessels filled.
    /// </summary>
    public static int ServeOut(IEnumerable<ItemSlot> slotsIn, ItemSlot potSlot, IWorldAccessor world)
    {
        var slots = slotsIn.Where(s => s != potSlot).ToList();
        int served = 0;
        for (int guard = 0; guard < 12; guard++)
        {
            if (potSlot.Empty || potSlot.Itemstack.Collectible is not BlockCookedContainerBase pot || pot is BlockCrock) break;
            if (pot.GetQuantityServings(world, potSlot.Itemstack) <= 0.01f) break;
            var target = slots.FirstOrDefault(s => IsEmptyCrock(s.Itemstack, world));
            bool crock = target != null;
            if (target == null)
            {
                // ServeIntoStack overwrites the target with a stack of one: one bowl goes into a slot of its own first.
                var bowls = slots.FirstOrDefault(s => IsEmptyBowl(s.Itemstack));
                var free = slots.FirstOrDefault(s => s.Empty);
                if (bowls == null || free == null) break;
                free.Itemstack = bowls.TakeOut(1);
                bowls.MarkDirty(); free.MarkDirty();
                target = free;
            }
            if (!pot.ServeIntoStack(target, potSlot, world))
            {
                if (!crock) { var b = target.TakeOutWhole(); target.MarkDirty(); Give(slots, b, world); }
                break;
            }
            served++;
            if (crock)
            {
                var seal = slots.FirstOrDefault(s => Seals(s.Itemstack));
                if (seal != null && target.Itemstack != null)
                {
                    target.Itemstack.Attributes.SetBool("sealed", true);
                    seal.TakeOut(1);
                    seal.MarkDirty();
                }
            }
            target.MarkDirty();
        }
        return served;
    }

    /// <summary>
    /// Eats one bite from a slot and returns the satiety gained (0 if it isn't food). Plain food: one item. A meal
    /// container: one serving, the pot, bowl or crock kept; the last serving leaves the empty vessel (the block's own
    /// emptiedBlockCode / eatenBlock), as when a player eats or serves the last of it. The only place a serving is taken.
    /// </summary>
    public static float Bite(ItemSlot slot, IWorldAccessor world, Entity forEntity)
    {
        if (slot == null || slot.Empty) return 0;
        var st = slot.Itemstack;
        if (st.Collectible is IBlockMealContainer mc)
        {
            float per = ServingSatiety(st, world, forEntity, out float servings);
            if (per <= 0) return 0;
            float take = Math.Min(1f, servings);
            float left = servings - take;
            if (left <= 0.01f)
            {
                string code = st.Collectible.Attributes?["emptiedBlockCode"].AsString(null) ?? st.Collectible.Attributes?["eatenBlock"].AsString(null);
                if (code != null && st.Collectible.Variant?["color"] is string color) code = code.Replace("{color}", color);
                var empty = code != null ? world.GetBlock(new AssetLocation(code)) : null;
                if (empty != null) slot.Itemstack = new ItemStack(empty);
                else mc.SetQuantityServings(world, st, 0);
            }
            else mc.SetQuantityServings(world, st, left);
            slot.MarkDirty();
            return per * take;
        }
        float sat = Satiety(st, world, forEntity);
        if (sat <= 0) return 0;
        slot.TakeOut(1);
        slot.MarkDirty();
        return sat;
    }

    public static bool IsTool(ItemStack s, EnumTool tool) => s?.Collectible.Tool == tool;
}

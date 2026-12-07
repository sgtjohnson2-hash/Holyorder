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

    public static float Satiety(ItemStack s, IWorldAccessor world, Entity forEntity)
    {
        var props = s.Collectible.GetNutritionProperties(world, s, forEntity);
        return props == null || props.Satiety <= 0 || props.Health < 0 ? 0 : props.Satiety;
    }

    public static bool IsTool(ItemStack s, EnumTool tool) => s?.Collectible.Tool == tool;
}

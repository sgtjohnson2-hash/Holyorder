using System;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// Pot meals at a real firepit, as a player cooks them: the fired clay pot in the hearth's input slot, each ingredient
/// in its own cooking slot (one portion per serving, every slot the same count), firewood laid and lit, and the game's
/// firepit cooking it into a pot of porridge or stew (BlockCookingContainer.DoSmelt), which he takes out. The servings
/// are eaten from the pot one at a time (Items.Bite); the last leaves the empty pot for the next meal.
/// </summary>
public partial class EntityBehaviorKnightBrain
{
    private const string PotKey = "game:claypot-*-fired";

    private bool Pot(WorkRecipe w, float dt)
    {
        var world = entity.World;
        if (stationPos == null || world.BlockAccessor.GetBlockEntity(stationPos) is not BlockEntityFirepit fp) { Fail("no firepit"); return true; }
        if (!Sys.Recipes.MealSlots.TryGetValue(w.Option.Id, out var slots)) { Fail("no such meal"); return true; }
        Face(stationPos.ToVec3d().Add(0.5, 0.3, 0.5));
        switch (hearthStep)
        {
            case 0:
            {
                // Whatever is done in the hearth comes out first; a hearth with something else cooking is not his.
                if (!fp.outputSlot.Empty) { GiveOrDrop(fp.outputSlot.TakeOutWhole()); fp.outputSlot.MarkDirty(); }
                if (!fp.inputSlot.Empty || fp.otherCookingSlots.Any(s => !s.Empty)) { Fail("the hearth is in use"); return true; }
                var cooking = fp.otherCookingSlots;
                if (cooking.Length < slots.Count) { Fail("the hearth takes too few"); return true; }
                // As many servings as the order asks and his pack allows (every slot must hold the same count).
                var need = slots.GroupBy(s => s.Code).ToDictionary(g => g.Key, g => g.Sum(x => x.PerServing));
                int servings = Math.Min(workTimes, need.Min(kv => Items.Count(Pack, kv.Key) / kv.Value));
                if (servings < 1) { Fail("missing " + need.First(kv => Items.Count(Pack, kv.Key) < kv.Value).Key); return true; }
                var pot = Items.Find(Pack, PotKey);
                if (pot == null) { Fail("no pot"); return true; }
                Move(pot, fp.inputSlot, 1, world);
                for (int i = 0; i < slots.Count; i++)
                {
                    int want = slots[i].PerServing * servings;
                    var dst = cooking[i];
                    while (want > 0)
                    {
                        var src = Items.Find(Pack, slots[i].Code);
                        if (src == null) break;
                        int before = src.StackSize;
                        Move(src, dst, want, world);
                        int moved = before - (src.Empty ? 0 : src.StackSize);
                        if (moved <= 0) break;
                        want -= moved;
                    }
                    if (want > 0) { TakeBackPot(fp); Fail("the pot won't take " + slots[i].Code); return true; }
                }
                hearthWait = 0;
                hearthStep = 1;
                return false;
            }
            case 1:
                if (!TendFire(fp, "game:firewood", dt)) { TakeBackPot(fp); return true; }
                hearthWait += dt;
                if (!fp.outputSlot.Empty)
                {
                    // The cooked pot (it stacks to one: it goes into a slot of its own), served out into the crocks and
                    // bowls he brought: sealed crocks keep for the winter, and the pot is free for the next meal.
                    GiveOrDrop(fp.outputSlot.TakeOutWhole());
                    fp.outputSlot.MarkDirty();
                    var cooked = Pack.FirstOrDefault(s => !s.Empty && s.Itemstack.Collectible is BlockCookedContainer);
                    if (cooked != null)
                    {
                        int n = Items.ServeOut(Pack, cooked, world);
                        if (n > 0) Sys.Debug(K, $"Served the {w.Option.OutputKey.Replace("meal:", "")} into {n} vessels.");
                    }
                    return true;
                }
                if (fp.inputSlot.Empty) return true; // someone else took it out
                if (hearthWait > Cfg.HearthGiveUpSeconds) { TakeBackPot(fp); Fail("it won't cook"); return true; }
                return false;
        }
        return true;
    }

    /// <summary>The pot and what was put in it back into his pack (a meal that couldn't be cooked).</summary>
    private void TakeBackPot(BlockEntityFirepit fp)
    {
        foreach (var s in fp.otherCookingSlots.Where(s => !s.Empty)) { GiveOrDrop(s.TakeOutWhole()); s.MarkDirty(); }
        if (!fp.inputSlot.Empty && fp.inputSlot.Itemstack.Collectible is BlockCookingContainer) { GiveOrDrop(fp.inputSlot.TakeOutWhole()); fp.inputSlot.MarkDirty(); }
    }
}

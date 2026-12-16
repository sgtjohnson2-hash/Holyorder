using System;
using System.Linq;
using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// Bread in a real clay oven, as a player bakes it (1.22.7 BlockEntityOven): up to six firewood laid in the empty oven
/// and lit; when the fuel has burnt away the hot oven takes up to four loaves of dough, which the game bakes (dough,
/// part-baked, perfect, then charred if left). He takes each loaf out once it is perfect, or when the oven has gone
/// cold. The oven's own add-fuel and put-in methods are protected, so they are called as the oven itself would.
/// </summary>
public partial class EntityBehaviorKnightBrain
{
    private static readonly MethodInfo OvenAddFuel = typeof(BlockEntityOven).GetMethod("TryAddFuel", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
    private static readonly MethodInfo OvenPut = typeof(BlockEntityOven).GetMethod("TryPut", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    private bool Oven(WorkRecipe w, float dt)
    {
        var world = entity.World;
        if (stationPos == null || world.BlockAccessor.GetBlockEntity(stationPos) is not BlockEntityOven ov) { Fail("no oven"); return true; }
        if (OvenAddFuel == null || OvenPut == null) { Fail("this oven can't be worked (game version)"); return true; }
        var inv = ov.Inventory;
        var dough = w.Option.Inputs.First(i => !i.IsTool && !i.MatchKey.Contains("firewood"));
        Face(stationPos.ToVec3d().Add(0.5, 0.3, 0.5));
        bool Bakeable(ItemSlot s) => !s.Empty && s.Itemstack.Collectible.Attributes?["bakingProperties"].Exists == true;
        switch (hearthStep)
        {
            case 0:
            {
                // Loaves left in a cold oven from before come out; an oven already burning or baking is someone else's.
                if (ov.IsBurning) { Fail("the oven is in use"); return true; }
                if (Enumerable.Range(0, 4).Any(i => Bakeable(inv[i]))) { Fail("the oven is full"); return true; }
                if (Items.Count(Pack, dough.MatchKey) < 1) { Fail("missing " + dough.MatchKey); return true; }
                // Fuel: up to six firewood, one at a time as the oven takes them.
                for (int n = 0; n < 6 && ov.FuelSlot.StackSize < 6; n++)
                {
                    var fw = Items.Find(Pack, "game:firewood");
                    if (fw == null || !(bool)OvenAddFuel.Invoke(ov, new object[] { fw })) break;
                    fw.MarkDirty();
                }
                if (!ov.HasFuel) { Fail("no firewood for the oven"); return true; }
                igniteSeconds = 0; hearthWait = 0;
                hearthStep = 1;
                return false;
            }
            case 1:
            {
                // Light it, a firestarter held to it as at the hearth (about 3 s).
                var starter = Items.Find(Pack, Firestarter);
                if (starter == null) { Fail("no firestarter"); return true; }
                igniteSeconds += dt;
                K.AnimManager.StartAnimation("hit");
                if (igniteSeconds < 3.2f) return false;
                starter.Itemstack.Collectible.DamageItem(world, K, starter, 1); starter.MarkDirty();
                if (!ov.TryIgnite()) { Fail("the oven won't light"); return true; }
                hearthStep = 2;
                return false;
            }
            case 2:
            {
                // The wood burns down (about a minute), and the oven holds its heat.
                hearthWait += dt;
                if (ov.IsBurning || ov.HasFuel) { if (hearthWait > Cfg.HearthGiveUpSeconds) { Fail("the oven fire won't burn down"); return true; } return false; }
                int put = 0;
                for (int n = 0; n < Math.Min(4, Math.Max(1, workTimes)); n++)
                {
                    var src = Items.Find(Pack, dough.MatchKey);
                    if (src == null || !(bool)OvenPut.Invoke(ov, new object[] { src })) break;
                    src.MarkDirty(); put++;
                }
                if (put == 0) { Fail("the oven won't take the dough"); return true; }
                Sys.Debug(K, $"{put} loaves into the oven at {ov.ovenTemperature:0} C.");
                hearthWait = 0;
                hearthStep = 3;
                return false;
            }
            case 3:
            {
                // Each loaf out once it is perfect; all out once nothing is still baking or the oven has gone cold.
                hearthWait += dt;
                bool baking = false;
                for (int i = 0; i < 4; i++)
                {
                    var s = inv[i];
                    if (s.Empty) continue;
                    string path = s.Itemstack.Collectible.Code.Path;
                    if (path.Contains("-perfect") || path.Contains("-charred")) { GiveOrDrop(s.TakeOutWhole()); s.MarkDirty(); ov.MarkDirty(true); }
                    else baking = true;
                }
                if (!baking) return true;
                if (ov.ovenTemperature < 100 || hearthWait > Cfg.HearthGiveUpSeconds * 2)
                {
                    // Gone cold before they were done: out they come, part-baked (they can go in again with the next fire).
                    for (int i = 0; i < 4; i++) if (!inv[i].Empty) { GiveOrDrop(inv[i].TakeOutWhole()); inv[i].MarkDirty(); }
                    ov.MarkDirty(true);
                    return true;
                }
                return false;
            }
        }
        return true;
    }
}

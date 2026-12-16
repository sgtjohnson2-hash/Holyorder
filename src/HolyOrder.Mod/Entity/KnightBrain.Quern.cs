using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// Grinding at a real quern: the grain goes in, and he turns the stone. The game grinds at a player's speed while
/// someone is turning it; the knight is registered as the one turning (the game keys that by a player id, so a
/// knight's own id is used, set through reflection) and he keeps at it until the input is gone.
/// </summary>
public partial class EntityBehaviorKnightBrain
{
    private float quernWork;
    private static readonly FieldInfo QuernGrinders = typeof(BlockEntityQuern).GetField("playersGrinding", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo QuernGrinderCount = typeof(BlockEntityQuern).GetField("quantityPlayersGrinding", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo QuernUpdate = typeof(BlockEntityQuern).GetMethod("updateGrindingState", BindingFlags.Instance | BindingFlags.NonPublic);

    private void Turning(BlockEntityQuern q, bool on)
    {
        if (QuernGrinders?.GetValue(q) is not Dictionary<string, long> d) return;
        string uid = "holyorder-knight-" + entity.EntityId;
        if (on) d[uid] = entity.World.ElapsedMilliseconds; else d.Remove(uid);
        QuernGrinderCount?.SetValue(q, d.Count);
        QuernUpdate?.Invoke(q, null);
    }

    private bool Quern(WorkRecipe w, float dt)
    {
        var world = entity.World;
        if (stationPos == null || world.BlockAccessor.GetBlockEntity(stationPos) is not BlockEntityQuern q) { Fail("no quern"); return true; }
        var input = w.Option.Inputs.First(i => !i.IsTool);
        var inv = q.Inventory;
        if (quernWork == 0)
        {
            if (!inv[0].Empty && !Items.Matches(inv[0].Itemstack, input.MatchKey)) { Fail("the quern is in use"); return true; }
            var src = Items.Find(Pack, input.MatchKey);
            if (src != null) Move(src, inv[0], input.Quantity * workTimes, world);
        }
        quernWork += dt;
        Face(stationPos.ToVec3d().Add(0.5, 0.7, 0.5));
        if (!inv[1].Empty) { GiveOrDrop(inv[1].TakeOutWhole()); inv[1].MarkDirty(); }
        if (inv[0].Empty)
        {
            Turning(q, false);
            quernWork = 0;
            return true;
        }
        if (quernWork > Cfg.HearthGiveUpSeconds) { Turning(q, false); quernWork = 0; Fail("the quern won't grind it"); return true; }
        Turning(q, true);
        if ((int)(quernWork * 2) % 2 == 0) K.AnimManager.StartAnimation("hit");
        return false;
    }
}

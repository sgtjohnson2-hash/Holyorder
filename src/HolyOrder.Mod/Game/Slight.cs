using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>Setting a timber hall alight the way a player's torch does: a fire block beside the wood, burning into it.</summary>
public static class Slight
{
    /// <summary>
    /// GUESS (untested in game): places game:fire in an open cell next to the wood and tells its burning behaviour
    /// which side its fuel is on, as vanilla ignition does. Whether it spreads to the rest of the hall depends on the
    /// world's fire-spread setting.
    /// </summary>
    public static bool SetAlight(IWorldAccessor world, BlockPos wood)
    {
        var fire = world.GetBlock(new AssetLocation("game:fire"));
        if (fire == null) return false;
        foreach (var face in BlockFacing.ALLFACES)
        {
            var at = wood.AddCopy(face);
            if (world.BlockAccessor.GetBlock(at).Id != 0) continue;
            world.BlockAccessor.SetBlock(fire.Id, at);
            var be = world.BlockAccessor.GetBlockEntity(at);
            be?.GetBehavior<BEBehaviorBurning>()?.OnFirePlaced(face.Opposite, null);
            return true;
        }
        return false;
    }
}

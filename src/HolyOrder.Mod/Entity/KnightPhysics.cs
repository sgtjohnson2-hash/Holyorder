using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// Vanilla controlled physics, with one change: the server's PhysicsManager skips physics for any entity no
/// connected player is tracking (Entity.IsTracked == 0). With nobody nearby the knights hung in mid-air, never
/// landed and every path failed. The manager runs this behavior's OnGameTick just before that check, so the
/// knight marks itself low-res tracked when it is meant to stay active (config KnightsAlwaysActive).
/// Also counts physics ticks for /holyorder status.
/// </summary>
public class EntityBehaviorKnightPhysics : EntityBehaviorControlledPhysics
{
    public long PhysicsTicks;
    public EntityBehaviorKnightPhysics(Entity entity) : base(entity) { }

    public override void OnGameTick(float deltaTime)
    {
        if (entity.World.Side == EnumAppSide.Server && entity.IsTracked == 0 && entity.AlwaysActive && entity.Alive) entity.IsTracked = 1;
        base.OnGameTick(deltaTime);
    }

    public override void OnPhysicsTick(float dt) { PhysicsTicks++; base.OnPhysicsTick(dt); }
}

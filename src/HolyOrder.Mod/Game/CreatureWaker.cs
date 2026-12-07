using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Server;

namespace HolyOrder.Mod;

/// <summary>
/// Keeps creatures near the knights simulated when no player is nearby.
/// Vanilla (PhysicsManager.UpdateTrackedEntityState) marks an entity Inactive and untracked unless a player is within
/// its SimulationRange, or it is AlwaysActive. Orks spawned beside the Order therefore never moved or swung.
/// We keep a set of "awake" entity ids, refreshed every second around each knight, and patch two spots:
/// Entity.AlwaysActive (so the state stays Active) and UpdateTrackedEntityState (so physics still runs: IsTracked).
/// </summary>
public static class CreatureWaker
{
    private static HashSet<long> awake = new();
    private static Harmony harmony;

    public static void Install(ICoreServerAPI api)
    {
        if (harmony != null) return;
        try
        {
            harmony = new Harmony("holyorder.creaturewaker");
            var getter = AccessTools.PropertyGetter(typeof(Entity), nameof(Entity.AlwaysActive));
            harmony.Patch(getter, postfix: new HarmonyMethod(typeof(CreatureWaker), nameof(AlwaysActivePostfix)));
            var track = AccessTools.Method("Vintagestory.Server.PhysicsManager:UpdateTrackedEntityState");
            if (track != null) harmony.Patch(track, postfix: new HarmonyMethod(typeof(CreatureWaker), nameof(TrackPostfix)));
            else api.Logger.Warning("[HolyOrder] PhysicsManager.UpdateTrackedEntityState not found; creatures near knights will think but not move.");
            api.Logger.Notification("[HolyOrder] Creatures near knights are kept awake.");
        }
        catch (Exception e) { api.Logger.Error("[HolyOrder] Could not install the creature waker: {0}", e); }
    }

    public static void Uninstall() { harmony?.UnpatchAll("holyorder.creaturewaker"); harmony = null; awake = new(); }

    public static void Refresh(ICoreServerAPI api, IEnumerable<EntityKnight> knights, int radius)
    {
        var next = new HashSet<long>();
        foreach (var k in knights)
        {
            foreach (var e in api.World.GetEntitiesAround(k.Pos.XYZ, radius, radius, e => e.Alive && e is EntityAgent && e is not EntityPlayer && e is not EntityKnight))
            {
                next.Add(e.EntityId);
                if (e.State != EnumEntityState.Active) e.State = EnumEntityState.Active;
                if (e.IsTracked == 0) e.IsTracked = 1;
            }
        }
        awake = next; // swap; readers on other threads see either set, both fine
    }

    private static void AlwaysActivePostfix(Entity __instance, ref bool __result)
    {
        if (!__result && awake.Contains(__instance.EntityId)) __result = true;
    }

    private static void TrackPostfix(Entity __0)
    {
        if (__0 != null && __0.IsTracked == 0 && awake.Contains(__0.EntityId)) __0.IsTracked = 1;
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HolyOrder.Core;
using HolyOrder.Core.Knowledge;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;

namespace HolyOrder.Mod;

/// <summary>
/// Bridge to the Murmur blight mod, by reflection so the Order runs with or without it. Uses only Murmur's public
/// threat API: IsMurmurBlock, Ignite, Hearts, InfectionOf. If Murmur isn't installed everything here is a no-op.
/// </summary>
public static class Blight
{
    public const string InfectionAttr = "murmur:infection";
    private static object system;
    private static MethodInfo isBlock, ignite;
    private static PropertyInfo hearts;
    private static bool looked;

    private static object Sys(ICoreAPI api)
    {
        if (system != null) return system;
        if (looked) return null;
        looked = true;
        var t = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Murmur.MurmurSystem", false)).FirstOrDefault(x => x != null);
        if (t == null) return null;
        system = t.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        isBlock = t.GetMethod("IsMurmurBlock", new[] { typeof(BlockPos) });
        ignite = t.GetMethod("Ignite", new[] { typeof(BlockPos), typeof(string) });
        hearts = t.GetProperty("Hearts");
        if (system != null) api.Logger.Notification("[HolyOrder] Murmur found: the Order will burn the blight.");
        else looked = false; // the mod is there but not started yet; try again later
        return system;
    }

    public static bool Present(ICoreAPI api) => Sys(api) != null;

    public static bool IsBlightEntity(Entity e) => e?.Code?.Domain == "murmur";

    public static float InfectionOf(Entity e) => e?.WatchedAttributes?.GetFloat(InfectionAttr) ?? 0f;

    public static bool IsBlightBlock(ICoreAPI api, BlockPos pos)
    {
        var s = Sys(api);
        if (s != null && isBlock != null) return (bool)isBlock.Invoke(s, new object[] { pos });
        return api.World.BlockAccessor.GetBlock(pos)?.Code?.Domain == "murmur";
    }

    /// <summary>Set the blight alight, as a player does with a lit torch. The caller must hold one.</summary>
    public static bool Ignite(ICoreAPI api, BlockPos pos)
    {
        var s = Sys(api);
        if (s == null || ignite == null) return false;
        ignite.Invoke(s, new object[] { pos, null });
        return true;
    }

    private static IEnumerable<(BlockPos3 pos, List<BlockPos3> pods)> Hearts(ICoreAPI api)
    {
        var s = Sys(api);
        if (s == null || hearts?.GetValue(s) is not IEnumerable list) yield break;
        foreach (var h in list)
        {
            var ht = h.GetType();
            int x = (int)ht.GetField("X").GetValue(h), y = (int)ht.GetField("Y").GetValue(h), z = (int)ht.GetField("Z").GetValue(h);
            var pods = (ht.GetField("Pods")?.GetValue(h) as IEnumerable)?.OfType<int[]>().Where(p => p.Length >= 3).Select(p => new BlockPos3(p[0], p[1], p[2])).ToList() ?? new();
            yield return (new BlockPos3(x, y, z), pods);
        }
    }

    /// <summary>
    /// What the knights can see of the blight: hearts and pods within 40 blocks of a knight, and rot on the ground
    /// within 24 blocks, grouped into 8-block patches.
    /// </summary>
    public static List<BlightSighting> Survey(ICoreAPI api, IEnumerable<EntityKnight> knights)
    {
        var result = new List<BlightSighting>();
        if (!Present(api)) return result;
        var ks = knights.ToList();
        bool Seen(BlockPos3 p) => ks.Any(k => k.Pos.XYZ.SquareDistanceTo(p.X + 0.5, p.Y, p.Z + 0.5) < 40 * 40);
        foreach (var (heart, pods) in Hearts(api))
        {
            if (Seen(heart)) result.Add(new BlightSighting { Pos = heart, Heart = true, Size = 1 });
            foreach (var p in pods.Where(Seen)) result.Add(new BlightSighting { Pos = p, Pod = true, Size = 1 });
        }
        var ba = api.World.BlockAccessor;
        var patches = new Dictionary<(int, int), (BlockPos3 first, int n)>();
        var pos = new BlockPos(0);
        var done = new HashSet<(int, int)>();
        foreach (var k in ks)
        {
            int cx = (int)k.Pos.X, cz = (int)k.Pos.Z;
            for (int dx = -24; dx <= 24; dx += 2)
                for (int dz = -24; dz <= 24; dz += 2)
                {
                    int x = cx + dx, z = cz + dz;
                    if (!done.Add((x, z))) continue;
                    int top = ba.GetRainMapHeightAt(x, z);
                    for (int y = top; y >= top - 1; y--)
                    {
                        pos.Set(x, y, z);
                        if (!IsBlightBlock(api, pos)) continue;
                        var cell = ((int)Math.Floor(x / 8.0), (int)Math.Floor(z / 8.0));
                        patches[cell] = patches.TryGetValue(cell, out var c) ? (c.first, c.n + 1) : (new BlockPos3(x, y, z), 1);
                        break;
                    }
                }
        }
        foreach (var (first, n) in patches.Values) result.Add(new BlightSighting { Pos = first, Size = n });
        return result;
    }
}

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
    private static MethodInfo isBlock, ignite, isSporeCloud, isHidden;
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
        isHidden = t.GetMethods().FirstOrDefault(m => m.Name == "IsHeartHidden" && m.GetParameters().Length == 1); // Murmur 0.3.1
        isSporeCloud = t.GetMethod("IsSporeCloud", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Entity) }, null); // Murmur 0.2+
        if (system != null) api.Logger.Notification("[HolyOrder] Murmur found: the Order will burn the blight.");
        else looked = false; // the mod is there but not started yet; try again later
        return system;
    }

    public static bool Present(ICoreAPI api) => Sys(api) != null;

    public static bool IsBlightEntity(Entity e) => e?.Code?.Domain == "murmur";

    /// <summary>A Murmur spore cloud (0.2+): not a foe to strike, a place to stay out of.</summary>
    public static bool IsSporeCloud(Entity e)
    {
        if (e?.Code == null || e.Code.Domain != "murmur") return false;
        if (isSporeCloud != null) { try { return (bool)isSporeCloud.Invoke(null, new object[] { e }); } catch (Exception) { } }
        return e.Code.Path.StartsWith("sporecloud");
    }

    public static float InfectionOf(Entity e) => e?.WatchedAttributes?.GetFloat(InfectionAttr) ?? 0f;

    public static bool IsBlightBlock(ICoreAPI api, BlockPos pos)
    {
        var s = Sys(api);
        // Rotted forest and rot spires (Murmur 0.2) are blight too, whether or not IsMurmurBlock names them.
        var block = api.World.BlockAccessor.GetBlock(pos);
        if (block?.Code?.Domain == "murmur" || block?.Attributes?["murmurThreat"].AsBool(false) == true) return true;
        if (s != null && isBlock != null) return (bool)isBlock.Invoke(s, new object[] { pos });
        return false;
    }

    /// <summary>Set the blight alight, as a player does with a lit torch. The caller must hold one.</summary>
    public static bool Ignite(ICoreAPI api, BlockPos pos)
    {
        var s = Sys(api);
        if (s == null || ignite == null) return false;
        ignite.Invoke(s, new object[] { pos, null });
        return true;
    }

    private static IEnumerable<(BlockPos3 pos, List<BlockPos3> pods, bool hidden)> Hearts(ICoreAPI api)
    {
        var s = Sys(api);
        if (s == null || hearts?.GetValue(s) is not IEnumerable list) yield break;
        foreach (var h in list)
        {
            var ht = h.GetType();
            int x = (int)ht.GetField("X").GetValue(h), y = (int)ht.GetField("Y").GetValue(h), z = (int)ht.GetField("Z").GetValue(h);
            var pods = (ht.GetField("Pods")?.GetValue(h) as IEnumerable)?.OfType<int[]>().Where(p => p.Length >= 3).Select(p => new BlockPos3(p[0], p[1], p[2])).ToList() ?? new();
            bool hidden = false;
            if (isHidden != null) { try { hidden = isHidden.IsStatic ? (bool)isHidden.Invoke(null, new[] { h }) : (bool)isHidden.Invoke(s, new[] { h }); } catch (Exception) { } }
            yield return (new BlockPos3(x, y, z), pods, hidden);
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
        // A buried heart (Murmur 0.3.1) is seen only by a man who has dug down to it: within 4 blocks across and 3 up or down.
        bool Uncovered(BlockPos3 p) => ks.Any(k => Math.Abs(k.Pos.X - p.X - 0.5) < 4 && Math.Abs(k.Pos.Z - p.Z - 0.5) < 4 && Math.Abs(k.Pos.Y - p.Y) <= 3);
        foreach (var (heart, pods, hidden) in Hearts(api))
        {
            if (hidden ? Uncovered(heart) : Seen(heart)) result.Add(new BlightSighting { Pos = heart, Heart = true, Size = 1 });
            foreach (var p in pods.Where(Seen)) result.Add(new BlightSighting { Pos = p, Pod = true, Size = 1 });
        }
        var ba = api.World.BlockAccessor;
        // Spore clouds near any knight: where they drift, nobody goes.
        foreach (var k in ks)
            foreach (var e in api.World.GetEntitiesAround(k.Pos.XYZ, 32, 16, IsSporeCloud))
                if (result.All(r => !r.SporeCloud || r.Pos.X != (int)e.Pos.X || r.Pos.Z != (int)e.Pos.Z))
                    result.Add(new BlightSighting { Pos = new BlockPos3((int)e.Pos.X, (int)e.Pos.Y, (int)e.Pos.Z), SporeCloud = true, Size = 1 });
        var patches = new Dictionary<(int, int), (BlockPos3 first, int n, bool tower, bool tree)>();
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
                        // A spire or a rotted tree burns from the foot: follow it down to its lowest blighted block.
                        string path = ba.GetBlock(pos).Code?.Path ?? "";
                        bool tower = path.StartsWith("rotspire"), tree = path.StartsWith("rotleaves") || path.StartsWith("rotlog");
                        int foot = y;
                        if (tower || tree)
                            for (int dy = 1; dy < 48; dy++)
                            {
                                pos.Set(x, y - dy, z);
                                var below = ba.GetBlock(pos);
                                if (below?.Code?.Domain == "murmur" || below?.Id == 0 || below?.BlockMaterial == EnumBlockMaterial.Leaves) { if (below?.Code?.Domain == "murmur") foot = y - dy; continue; }
                                break;
                            }
                        var cell = ((int)Math.Floor(x / 8.0), (int)Math.Floor(z / 8.0));
                        var at = new BlockPos3(x, foot, z);
                        patches[cell] = patches.TryGetValue(cell, out var c)
                            ? ((tower && !c.tower) || (tree && !c.tower && at.Y < c.first.Y) ? at : c.first, c.n + 1, c.tower || tower, c.tree || tree)
                            : (at, 1, tower, tree);
                        break;
                    }
                }
        }
        foreach (var (first, n, tower, tree) in patches.Values) result.Add(new BlightSighting { Pos = first, Size = n, Tower = tower, Tree = tree && !tower });
        return result;
    }
}

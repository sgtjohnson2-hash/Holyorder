using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// The slower half of perception: workshops standing at home, animals and boats near the knights, water and shore,
/// and enemy forts. Everything is limited to what a knight is close enough to see.
/// </summary>
public class Survey
{
    private readonly ICoreAPI api;
    private readonly HolyOrderConfig cfg;
    public Survey(ICoreAPI api, HolyOrderConfig cfg) { this.api = api; this.cfg = cfg; }

    private IBlockAccessor Ba => api.World.BlockAccessor;

    /// <summary>The cellar is the barrels themselves: what liquid stands in each of the Order's barrels, counted as items.</summary>
    public Dictionary<string, int> Cellar(FactionState state)
    {
        var cellar = new Dictionary<string, int>();
        foreach (var (kind, spot) in state.StationSpots)
        {
            if (StationKind.Family(kind) != StationKind.Barrel) continue;
            var p = new BlockPos(0);
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        p.Set(spot.X + dx, spot.Y + dy, spot.Z + dz);
                        if (Ba.GetBlockEntity(p) is not BlockEntityBarrel be || be.Inventory[1].Empty) continue;
                        var st = be.Inventory[1].Itemstack;
                        string key = st.Collectible.Code.ToString();
                        cellar[key] = cellar.GetValueOrDefault(key) + st.StackSize;
                    }
        }
        return cellar;
    }

    public HashSet<string> StationsBuilt(FactionState state)
    {
        var built = new HashSet<string>();
        foreach (var (kind, spot) in state.StationSpots)
        {
            if (!cfg.Stations.TryGetValue(StationKind.Family(kind), out var sc) || sc.Block == null)
            {
                // A dug spot (kiln pit, charcoal pit, dock) exists once it has been marked out.
                if (state.Placed.Contains(FactionState.Key(spot))) built.Add(kind);
                continue;
            }
            var p = new BlockPos(0);
            bool found = false;
            for (int dx = -1; dx <= 1 && !found; dx++)
                for (int dy = -1; dy <= 1 && !found; dy++)
                    for (int dz = -1; dz <= 1 && !found; dz++)
                    {
                        p.Set(spot.X + dx, spot.Y + dy, spot.Z + dz);
                        var b = Ba.GetBlock(p);
                        if (b?.Code != null && Glob.Match(sc.Block, b.Code.ToString()) && !(b is Vintagestory.GameContent.BlockFirepit fp && fp.Stage < 5)) found = true;
                    }
            if (found) built.Add(kind);
        }
        return built;
    }

    private static readonly string[] BabyWords = { "baby", "calf", "lamb", "kid", "foal", "piglet", "chick", "pup", "cub" };

    /// <summary>Traders within 150 blocks of home: their buy and sell lists, prices and stock, as a player would see them.</summary>
    public List<TraderSighting> Traders(BlockPos3? home)
    {
        var list = new List<TraderSighting>();
        if (home is not BlockPos3 h) return list;
        foreach (var e in api.World.GetEntitiesAround(new Vec3d(h.X + 0.5, h.Y, h.Z + 0.5), 150, 40, e => e is EntityTradingHumanoid && e.Alive))
        {
            var tr = (EntityTradingHumanoid)e;
            var inv = tr.Inventory;
            if (inv == null) continue;
            var buys = new Dictionary<string, (int, int)>();
            var sells = new Dictionary<string, (int, int)>();
            // 1.22 traders that have not been opened yet have no trade lists (null slots): nothing to read until they do.
            if (inv.BuyingSlots == null || inv.SellingSlots == null) continue;
            // A trade item whose block or item isn't resolved (a removed mod, a trader mid-refresh) has no Collectible
            // (bench0881: "survey traders failed: NullReferenceException"). Skip that line, not the trader.
            foreach (var s in inv.BuyingSlots) if (s?.TradeItem?.Stack?.Collectible?.Code != null) buys[s.TradeItem.Stack.Collectible.Code.ToString()] = (s.TradeItem.Price, s.TradeItem.Stock);
            foreach (var s in inv.SellingSlots) if (s?.TradeItem?.Stack?.Collectible?.Code != null) sells[s.TradeItem.Stack.Collectible.Code.ToString()] = (s.TradeItem.Price, s.TradeItem.Stock);
            int assets = 0;
            try { assets = inv.GetTraderAssets(); } catch (Exception) { }
            list.Add(new TraderSighting { EntityId = e.EntityId, Pos = WorldSense.V(e.Pos), Assets = assets, Buys = buys, Sells = sells });
        }
        return list;
    }

    public List<AnimalSighting> Animals(IEnumerable<EntityKnight> knights, BlockPos3? home)
    {
        var seen = new Dictionary<long, AnimalSighting>();
        var points = knights.Select(k => (k.Pos.XYZ, 32f)).ToList();
        if (home is BlockPos3 h) points.Add((new Vec3d(h.X + 0.5, h.Y, h.Z + 0.5), 60f));
        foreach (var (at, r) in points)
            foreach (var e in api.World.GetEntitiesAround(at, r, 12, e => e is EntityAgent && e.Alive && e is not EntityPlayer && e is not EntityKnight))
            {
                if (seen.ContainsKey(e.EntityId)) continue;
                var rope = e.GetBehavior<EntityBehaviorRopeTieable>();
                // Wild stock (generation 0-1) can't take a rope in 1.22 (minGeneration 2): it has to be trapped first.
                bool lead = rope != null && rope.CanAttach();
                var rb = e.GetBehavior<EntityBehaviorRideable>();
                var trap = e.Properties?.Attributes?["trappable"];
                bool trapSmall = trap?["small"]?["trapChance"]?.AsFloat(0) > 0, trapLarge = trap?["large"]?["trapChance"]?.AsFloat(0) > 0;
                if (rope == null && rb == null && !trapSmall && !trapLarge) continue;
                if (e.WatchedAttributes.GetTreeAttribute("ownedby") != null) continue; // someone's beast: not ours to take
                bool saddle = false, bridle = false;
                var att = e.GetBehavior<EntityBehaviorAttachable>();
                if (att?.Inventory != null)
                    foreach (var s in att.Inventory)
                    {
                        if (s.Itemstack == null) continue;
                        // By attribute (vanilla) or by name (Feverstone: saddle-{type}, bridle-{type}).
                        string ip = s.Itemstack.Collectible.Code.Path;
                        var a = s.Itemstack.Collectible.Attributes;
                        saddle |= a?.IsTrue("isSaddle") == true || ip.Contains("saddle");
                        bridle |= a?.IsTrue("isBridle") == true || ip.Contains("bridle") || ip.Contains("reins");
                    }
                var seats = e.GetBehavior<EntityBehaviorSeatable>()?.Seats;
                string path = e.Code.Path;
                seen[e.EntityId] = new AnimalSighting
                {
                    EntityId = e.EntityId,
                    Code = e.Code.ToString(),
                    Pos = WorldSense.V(e.Pos),
                    Generation = e.WatchedAttributes.GetInt("generation"),
                    IsBaby = path.Split('-').Any(seg => BabyWords.Contains(seg)), // by word: "chicken-hen" is no chick
                    CanLead = lead,
                    Rideable = rb != null,
                    HasSaddle = saddle,
                    HasBridle = bridle,
                    SaddleBreaksLeft = rb?.RemainingSaddleBreaks ?? 0,
                    LastSaddleBreakDays = rb?.LastSaddleBreakTotalDays ?? 0,
                    RiderId = seats?.FirstOrDefault(s => s.Passenger != null)?.Passenger.EntityId,
                    Milkable = e.HasBehavior("milkable"),
                    CanMilkNow = CanMilkNow(e),
                    Male = path.Split('-').Any(seg => seg == "male" || seg == "rooster"),
                    Female = path.Split('-').Any(seg => seg == "female" || seg == "hen"),
                    TrapSmall = trapSmall,
                    TrapLarge = trapLarge,
                    Health = e.GetBehavior<EntityBehaviorHealth>()?.Health ?? 0
                };
            }
        return seen.Values.ToList();
    }

    /// <summary>Same test as EntityBehaviorMilkable.CanMilk (1.22.7): calm, gave birth within the lactation window, not milked today.</summary>
    bool CanMilkNow(Entity e)
    {
        if (!e.HasBehavior("milkable")) return false;
        var mul = e.GetBehavior<EntityBehaviorMultiply>();
        if (mul == null) return false;
        if (e.WatchedAttributes.GetFloat("stressLevel") > 0.1f) return false;
        var cal = e.World.Calendar;
        if (Math.Max(0, cal.TotalDays - mul.TotalDaysLastBirth) >= 21) return false; // lactatingDaysAfterBirth default; vanilla goats/sheep keep it
        return cal.TotalHours - e.WatchedAttributes.GetFloat("lastMilkedTotalHours") >= cal.HoursPerDay;
    }

    public List<BoatSighting> Boats(IEnumerable<EntityKnight> knights, BlockPos3? home)
    {
        var seen = new Dictionary<long, BoatSighting>();
        var points = knights.Select(k => (k.Pos.XYZ, 40f)).ToList();
        if (home is BlockPos3 h) points.Add((new Vec3d(h.X + 0.5, h.Y, h.Z + 0.5), 150f));
        foreach (var (at, r) in points)
            foreach (var e in api.World.GetEntitiesAround(at, r, 30, e => e is EntityBoat || e is EntityBoatConstruction))
            {
                if (seen.ContainsKey(e.EntityId)) continue;
                var seats = e.GetBehavior<EntityBehaviorSeatable>()?.Seats ?? Array.Empty<IMountableSeat>();
                seen[e.EntityId] = new BoatSighting
                {
                    EntityId = e.EntityId,
                    Code = e.Code.ToString(),
                    Pos = WorldSense.V(e.Pos),
                    Seats = seats.Length,
                    Occupied = seats.Count(s => s.Passenger != null),
                    UnderConstruction = e is EntityBoatConstruction,
                    ConstructionStage = e.WatchedAttributes.GetInt("currentStage")
                };
            }
        return seen.Values.ToList();
    }

    /// <summary>Water surface points seen near the knights (every 12 blocks), and the nearest shore to home.</summary>
    public (List<V3> water, BlockPos3? shore) Water(IEnumerable<EntityKnight> knights, BlockPos3? home)
    {
        var water = new List<V3>();
        var done = new HashSet<(int, int)>();
        foreach (var k in knights)
        {
            int cx = (int)k.Pos.X, cz = (int)k.Pos.Z;
            for (int dx = -48; dx <= 48; dx += 12)
                for (int dz = -48; dz <= 48; dz += 12)
                {
                    int x = (cx + dx) / 12 * 12, z = (cz + dz) / 12 * 12;
                    if (!done.Add((x, z))) continue;
                    if (IsWaterSurface(x, z, out int y)) water.Add(new V3(x + 0.5, y, z + 0.5));
                }
        }
        BlockPos3? shore = null;
        if (home is BlockPos3 h)
        {
            double best = double.MaxValue;
            for (int dx = -64; dx <= 64; dx += 2)
                for (int dz = -64; dz <= 64; dz += 2)
                {
                    int x = h.X + dx, z = h.Z + dz;
                    if (!IsWaterSurface(x, z, out int y)) continue;
                    // a dry, solid block next to the water is the landing
                    foreach (var f in BlockFacing.HORIZONTALS)
                    {
                        int lx = x + f.Normali.X, lz = z + f.Normali.Z;
                        int gy = Ba.GetRainMapHeightAt(lx, lz);
                        var g = Ba.GetBlock(new BlockPos(lx, gy, lz));
                        if (g.IsLiquid() || g.Id == 0 || Math.Abs(gy - y) > 2) continue;
                        double d = dx * dx + dz * dz;
                        if (d < best) { best = d; shore = new BlockPos3(lx, gy + 1, lz); }
                    }
                }
        }
        return (water, shore);
    }

    private bool IsWaterSurface(int x, int z, out int y)
    {
        y = Ba.GetRainMapHeightAt(x, z);
        if (y <= 0) return false;
        var b = Ba.GetBlock(new BlockPos(x, y, z), BlockLayersAccess.Fluid);
        return b != null && b.IsLiquid() && b.LiquidCode == "water";
    }

    private static readonly string[] Worked = { "planks", "cobblestone", "stonebricks", "brick", "palisade", "woodenfence", "fence-", "door", "log-placed", "debarkedlog", "plaster", "daub", "clayshingle", "thatch", "trapdoor", "gate" };

    /// <summary>
    /// A fort is a cluster of worked blocks (planks, masonry, palisade, doors) where an enemy group gathers. Only
    /// places a knight is near enough to see are surveyed. Walls are the worked blocks on the side facing home.
    /// </summary>
    public List<StructureSighting> Structures(IEnumerable<EntityKnight> knights, FactionState state)
    {
        var list = new List<StructureSighting>();
        var ks = knights.ToList();
        foreach (var intel in state.Intel.Values)
        {
            var c = intel.LastSeen;
            if (!ks.Any(k => k.Pos.XYZ.HorizontalSquareDistanceTo(c.X, c.Z) < 48 * 48)) continue;
            var found = new List<BlockPos3>();
            var p = new BlockPos(0);
            for (int dx = -16; dx <= 16; dx++)
                for (int dz = -16; dz <= 16; dz++)
                {
                    int x = (int)c.X + dx, z = (int)c.Z + dz;
                    int top = Ba.GetRainMapHeightAt(x, z);
                    for (int y = top; y >= top - 8 && y > 0; y--)
                    {
                        p.Set(x, y, z);
                        var path = Ba.GetBlock(p)?.Code?.Path;
                        if (path != null && Worked.Any(w => path.Contains(w))) found.Add(new BlockPos3(x, y, z));
                    }
                }
            if (found.Count == 0) continue;
            var centre = new V3(found.Average(b => b.X) + 0.5, found.Average(b => b.Y), found.Average(b => b.Z) + 0.5);
            int wallHeight = found.GroupBy(b => (b.X, b.Z)).Max(g => g.Count());
            var home = state.Home?.Center ?? centre;
            double hx = home.X - centre.X, hz = home.Z - centre.Z;
            var walls = found.Where(b => (b.X + 0.5 - centre.X) * hx + (b.Z + 0.5 - centre.Z) * hz > 0)
                .OrderBy(b => Math.Pow(b.X + 0.5 - home.X, 2) + Math.Pow(b.Z + 0.5 - home.Z, 2)).Take(64).ToList();
            list.Add(new StructureSighting { Group = intel.Group, Center = centre, BlockCount = found.Count, Walls = walls, WallHeight = wallHeight });
        }
        return list;
    }
}

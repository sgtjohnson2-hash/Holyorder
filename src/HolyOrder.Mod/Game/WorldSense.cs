using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Learning;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace HolyOrder.Mod;

/// <summary>
/// What knights can perceive. Sight needs line of sight (blocks in the way hide you), hearing works through
/// walls only at short range. They know nothing a player standing in the same place could not see.
/// </summary>
public class WorldSense : ITerrain
{
    private readonly ICoreAPI api;
    private readonly HolyOrderConfig cfg;
    public WorldSense(ICoreAPI api, HolyOrderConfig cfg) { this.api = api; this.cfg = cfg; }

    public static V3 V(Vec3d v) => new(v.X, v.Y, v.Z);
    public static V3 V(EntityPos p) => new(p.X, p.Y, p.Z);
    public static Vec3d Vd(V3 v) => new(v.X, v.Y, v.Z);
    public static BlockPos B(BlockPos3 p) => new(p.X, p.Y, p.Z);
    public static BlockPos3 B3(BlockPos p) => new(p.X, p.Y, p.Z);

    public bool CanSee(Entity from, Entity to)
    {
        var a = from.Pos.XYZ.Add(0, from.LocalEyePos.Y, 0);
        var b = to.Pos.XYZ.Add(0, (to.LocalEyePos?.Y ?? 1) * 0.8, 0);
        double dist = a.DistanceTo(b);
        if (dist <= cfg.HearingRange) return true;
        if (dist > cfg.SightRange) return false;
        var ba = api.World.BlockAccessor;
        var step = (b - a) / Math.Max(1, dist * 2);
        var p = a.Clone();
        var bp = new BlockPos(0);
        for (int i = 1; i < dist * 2; i++)
        {
            p.Add(step);
            bp.Set((int)Math.Floor(p.X), (int)Math.Floor(p.Y), (int)Math.Floor(p.Z));
            var block = ba.GetBlock(bp);
            if (block.Id != 0 && block.SideOpaque.All && block.CollisionBoxes != null) return false;
        }
        return true;
    }

    /// <summary>Nothing opaque between the two points (an eye line).</summary>
    public bool LineClear(Vec3d a, Vec3d b)
    {
        double dist = a.DistanceTo(b);
        var ba = api.World.BlockAccessor;
        var step = (b - a) / Math.Max(1, dist * 2);
        var p = a.Clone();
        var bp = new BlockPos(0);
        for (int i = 1; i < dist * 2; i++)
        {
            p.Add(step);
            bp.Set((int)Math.Floor(p.X), (int)Math.Floor(p.Y), (int)Math.Floor(p.Z));
            var block = ba.GetBlock(bp);
            if (block.Id != 0 && block.SideOpaque.All && block.CollisionBoxes != null) return false;
        }
        return true;
    }

    /// <summary>
    /// The block a man would stand on at column (x, z), looking down from fromY: the first solid block or water surface
    /// at or below it, within depth; fromY - depth if none (a drop at least that deep).
    /// </summary>
    public int FloorBelow(int x, int fromY, int z, int depth)
    {
        var ba = api.World.BlockAccessor;
        var bp = new BlockPos(x, fromY, z);
        for (int y = fromY; y >= fromY - depth; y--)
        {
            bp.Y = y;
            var b = ba.GetBlock(bp);
            if (b.Id != 0 && b.CollisionBoxes != null && b.CollisionBoxes.Length > 0) return y;
            if (ba.GetBlock(bp, BlockLayersAccess.Fluid) is { } f && f.IsLiquid()) return y; // he swims, he doesn't fall
        }
        return fromY - depth;
    }

    /// <summary>A block a man can hide behind at chest height: solid, opaque (a trunk, a rock, a wall).</summary>
    public bool Cover(int x, int y, int z)
    {
        var b = api.World.BlockAccessor.GetBlock(new BlockPos(x, y, z));
        return b.Id != 0 && b.SideOpaque.All && b.CollisionBoxes != null && !b.IsLiquid();
    }

    /// <summary>Water at the surface here (a man would swim).</summary>
    public bool WaterAt(int x, int z)
    {
        int g = GroundY(x, z);
        if (g < 0) return false;
        var ba = api.World.BlockAccessor;
        for (int y = g - 1; y <= g + 1; y++)
            if (ba.GetBlock(new BlockPos(x, y, z), BlockLayersAccess.Fluid) is { } f && f.IsLiquid() && f.LiquidCode == "water") return true;
        return false;
    }

    /// <summary>Everything any knight currently perceives, deduplicated.</summary>
    public List<Sighting> Perceive(IEnumerable<EntityKnight> knights, HashSet<long> memberIds, Dictionary<long, (long knightId, double at)> lastAttackers, double now)
    {
        var seen = new Dictionary<long, Sighting>();
        // Men standing together see the same things: two lookouts per 12-block cell are enough (a band of 120 in a
        // clump made 120 entity searches a second of the same few hundred creatures).
        var lookouts = knights.GroupBy(k => ((int)Math.Floor(k.Pos.X / 12), (int)Math.Floor(k.Pos.Z / 12))).SelectMany(g => g.Take(2));
        foreach (var k in lookouts)
        {
            var around = api.World.GetEntitiesAround(k.Pos.XYZ, cfg.SightRange, 12, e => e.Alive && e is EntityAgent && e.EntityId != k.EntityId);
            foreach (var e in around)
            {
                if (seen.ContainsKey(e.EntityId) || memberIds.Contains(e.EntityId) || Blight.IsSporeCloud(e)) continue;
                if (!CanSee(k, e)) continue;
                var ag = (EntityAgent)e;
                string playerName = (e as EntityPlayer)?.Player?.PlayerName;
                if (e is EntityPlayer ep && (ep.Player?.WorldData?.CurrentGameMode == EnumGameMode.Creative || ep.Player?.WorldData?.CurrentGameMode == EnumGameMode.Spectator)) continue;
                var health = e.WatchedAttributes.GetTreeAttribute("health");
                var held = ag.RightHandItemSlot?.Itemstack;
                var wclass = held == null ? WeaponClass.Melee
                    : held.Collectible is ItemBow ? WeaponClass.Ranged
                    : cfg.Firearms.Any(f => Items.Matches(held, f.Gun)) ? WeaponClass.Firearm
                    : held.Collectible.Tool == EnumTool.Spear ? WeaponClass.Polearm : WeaponClass.Melee;
                float wdmg = held?.Collectible.GetAttackPower(held) ?? 0;
                if (held == null || wdmg < 1) wdmg = EstimateCreatureDamage(e);
                long? targeting = lastAttackers.TryGetValue(e.EntityId, out var la) && now - la.at < 15 ? la.knightId : null;
                seen[e.EntityId] = new Sighting
                {
                    EntityId = e.EntityId,
                    Code = e.Code.ToString(),
                    PlayerName = playerName,
                    Pos = V(e.Pos),
                    Health = health?.GetFloat("currenthealth") ?? 10,
                    MaxHealth = health?.GetFloat("maxhealth") ?? 10,
                    WeaponClass = wclass,
                    WeaponDamage = wdmg,
                    GroupKey = Relations.GroupKeyFor(e.Code.ToString(), playerName),
                    TargetingEntityId = targeting,
                    // wyrmbond (soft dependency, read by name): tamed dragons and the lairs of wild ones.
                    // Also anyone's owned beast, and tamed stock of any mod by code (warbeasts warboar-tamed-*,
                    // feverstonehorses horse-tamed-*): a tame beast is not an enemy unless it goes for someone.
                    // A dragon the Murmur has taken ("wyrmbondBlighted") is nobody's beast any more: it attacks everyone.
                    Tamed = !Blighted(e)
                        && (e.WatchedAttributes.GetBool("wyrmbondTamed") || e.WatchedAttributes.GetTreeAttribute("ownedby") != null
                        || e.Code.Path.Contains("-tamed") || e.Code.Path.Contains("-semitamed")),
                    Lair = e.WatchedAttributes.GetTreeAttribute("wyrmbondLair") is ITreeAttribute lair && lair.HasAttribute("x")
                        ? new V3(lair.GetDouble("x"), lair.GetDouble("y"), lair.GetDouble("z")) : null
                };
                // Murmur 0.5: a creature (or one of our own) fully taken keeps its body. It is the Murmur's now: a thrall
                // to us whatever it was, fought as one and burned.
                if (e is not EntityPlayer && Blighted(e))
                {
                    var sb = seen[e.EntityId];
                    seen[e.EntityId] = new Sighting
                    {
                        EntityId = sb.EntityId, Code = "murmur:thrall-blighted", Pos = sb.Pos, Health = sb.Health, MaxHealth = sb.MaxHealth,
                        WeaponClass = sb.WeaponClass, WeaponDamage = sb.WeaponDamage, GroupKey = "thrall", TargetingEntityId = sb.TargetingEntityId
                    };
                }
            }
        }
        return seen.Values.ToList();
    }

    /// <summary>Taken by the Murmur blight (Murmur owns this; wyrmbond dragons included): attrs murmur:blighted /
    /// murmur:turned, or Murmur's own test ObjectCache "murmur.isBlighted" (Func&lt;Entity,bool&gt;) when loaded.</summary>
    public bool Blighted(Entity e)
    {
        if (e.WatchedAttributes.GetBool("murmur:blighted") || e.WatchedAttributes.GetBool("murmur:turned") || e.WatchedAttributes.GetBool("wyrmbondBlighted")) return true;
        try { return api.ObjectCache.TryGetValue("murmur.isBlighted", out var f) && f is System.Func<Entity, bool> test && test(e); }
        catch { return false; }
    }

    /// <summary>Creatures don't hold weapons; read the damage of their melee AI task from their own JSON if present.</summary>
    private static float EstimateCreatureDamage(Entity e)
    {
        try
        {
            var tasks = e.Properties.Server?.BehaviorsAsJsonObj?.FirstOrDefault(b => b["code"].AsString() == "taskai")?["aitasks"];
            if (tasks != null)
                foreach (var t in tasks.AsArray())
                    if (t["code"].AsString("").Contains("meleeattack")) return t["damage"].AsFloat(3);
        }
        catch { }
        return 3;
    }

    /// <summary>Notes harvestable blocks near a knight.</summary>
    public List<ResourceSighting> ScanResources(EntityKnight k, double nowDays)
    {
        var list = new List<ResourceSighting>();
        int r = (int)cfg.ResourceScanRadius;
        var ba = api.World.BlockAccessor;
        var center = k.Pos.AsBlockPos;
        var pos = new BlockPos(0);
        var found = new Dictionary<string, int>();
        int pitChecks = 0;
        // Coarse scan (every other column) to keep it cheap.
        for (int dx = -r; dx <= r; dx += 2)
            for (int dz = -r; dz <= r; dz += 2)
                for (int dy = -4; dy <= 8; dy++)
                {
                    pos.Set(center.X + dx, center.Y + dy, center.Z + dz);
                    var block = ba.GetBlock(pos);
                    if (block.Id == 0) continue;
                    string kind = KindOf(block);
                    if (kind == null) continue;
                    if (found.TryGetValue(kind, out int n) && n >= 3) continue;
                    if (!ReachableFromGround(pos)) continue;
                    if (pitChecks++ < 30 && InPit(pos)) continue; // down a ravine: not a place to send men
                    found[kind] = n + 1;
                    list.Add(new ResourceSighting(kind, B3(pos), nowDays, k.EntityId));
                }
        return list;
    }

    /// <summary>
    /// A Ranger's eye over open country (Bill: "train the rangers in what they need to know to find things"). What a
    /// player reads from the surface, out to <paramref name="radius"/>: loose stones and flint, loose ore bits
    /// (malachite and native copper, cassiterite, quartz: the vein lies under them), clay in the banks, reed beds and
    /// peat at the water, exposed ore, ruins. Only the top few blocks of each column (from the height map, so it is
    /// cheap), every <paramref name="step"/> blocks. Bare-handed men (ScanResources) see only what is close about them.
    /// </summary>
    public List<ResourceSighting> ScanSurface(EntityKnight k, double nowDays, int radius, int step)
    {
        var list = new List<ResourceSighting>();
        var ba = api.World.BlockAccessor;
        int cx = (int)k.Pos.X, cz = (int)k.Pos.Z;
        var found = new Dictionary<string, int>();
        var pos = new BlockPos(0);
        var col = new BlockPos(0);
        for (int dx = -radius; dx <= radius; dx += step)
            for (int dz = -radius; dz <= radius; dz += step)
            {
                if (dx * dx + dz * dz > radius * radius) continue;
                col.Set(cx + dx, 0, cz + dz);
                if (ba.GetChunkAtBlockPos(new BlockPos(col.X, (int)k.Pos.Y, col.Z)) == null) continue;
                int top = ba.GetTerrainMapheightAt(col);
                if (top <= 1) continue;
                for (int dy = -3; dy <= 2; dy++)
                {
                    pos.Set(col.X, top + dy, col.Z);
                    var block = ba.GetBlock(pos);
                    if (block.Id == 0) continue;
                    string kind = KindOf(block);
                    if (kind == null || !RangerKinds.Contains(kind)) continue;
                    if (found.TryGetValue(kind, out int n) && n >= 2) continue;
                    if (kind != "clay" && kind != "peat" && !ReachableFromGround(pos)) continue;
                    found[kind] = n + 1;
                    list.Add(new ResourceSighting(kind, B3(pos), nowDays, k.EntityId));
                }
            }
        return list;
    }

    /// <summary>What a Ranger looks for over open country.</summary>
    /// Bill (12-09): Rangers report every resource they find, not only the prospector's kinds.
    public static readonly HashSet<string> RangerKinds = new() { "flint", "knapstone", "clay", "reeds", "halite", "peat", "copper", "tin", "ore", "ruin",
        "food", "sedge", "fiber", "roots", "stones", "sticks", "wood" };

    /// <summary>
    /// The block a knight would stand in to work pos: the first open space above solid, non-leaf ground under (or at)
    /// pos, at most 4 below it. Null when pos is up in a canopy or over a drop, where nobody standing can reach it.
    /// </summary>
    public BlockPos StandBelow(BlockPos pos)
    {
        var ba = api.World.BlockAccessor;
        var p = pos.Copy();
        for (int i = 0; i <= 4; i++)
        {
            p.Y = pos.Y - i;
            var below = ba.GetBlock(p.DownCopy());
            bool ground = below.Id != 0 && below.SideSolid[BlockFacing.UP.Index] && below.BlockMaterial != EnumBlockMaterial.Leaves;
            if (ground) return p.Copy();
        }
        return null;
    }

    /// <summary>
    /// Dry footing within 3 blocks of a block that stands in water (a reed in the shallows): two free blocks, no water,
    /// solid under, no more than 2 above or 3 below it. Nearest first. A reed's own cell is in the water, and the road
    /// search into the water failed for every reed in a bed until the man had given each one up (bench08134: reed
    /// searches "matched 50, excluded 50", every block on his can't-reach list).
    /// </summary>
    public BlockPos DryStandNear(BlockPos pos)
    {
        var ba = api.World.BlockAccessor;
        var p = new BlockPos(0);
        BlockPos best = null; int bestD = int.MaxValue;
        bool Free(BlockPos q) { var b = ba.GetBlock(q); return (b.Id == 0 || b.CollisionBoxes == null || b.CollisionBoxes.Length == 0) && !(ba.GetBlock(q, BlockLayersAccess.Fluid) is { } f && f.IsLiquid()); }
        for (int dx = -3; dx <= 3; dx++)
            for (int dz = -3; dz <= 3; dz++)
            {
                int d = dx * dx + dz * dz;
                if (d == 0 || d > 10 || d >= bestD) continue;
                for (int dy = 2; dy >= -3; dy--)
                {
                    p.Set(pos.X + dx, pos.Y + dy, pos.Z + dz);
                    var below = ba.GetBlock(p.DownCopy());
                    if (below.Id == 0 || !below.SideSolid[BlockFacing.UP.Index] || below.BlockMaterial == EnumBlockMaterial.Leaves) continue;
                    if (!Free(p) || !Free(p.UpCopy())) continue;
                    best = p.Copy(); bestD = d; break;
                }
            }
        return best;
    }

    /// <summary>Can a man standing on the ground reach this block (eye ~1.4, reach ~3)?</summary>
    public bool ReachableFromGround(BlockPos pos) => StandBelow(pos) is BlockPos st && pos.Y - st.Y <= 3;

    // Block id -> resource kind. Matching a block code against the glob lists is costly and a search reads tens of
    // thousands of blocks, so each block type is matched once.
    private readonly Dictionary<int, string> kindById = new();

    /// <summary>A block of kind "have" serves a search for "want": any loose stone for walls, brown sedge for fibre.</summary>
    public static bool KindFits(string have, string want) => have == want || (want == "stones" && have == "knapstone") || (want == "fiber" && have == "sedge")
        || (want == "food" && have == "crop"); // a ripe wild crop is food (vegetables and seed)

    private readonly Dictionary<int, bool> wholesome = new();

    /// <summary>
    /// Food blocks are only worth the walk when there is food on them now: a 1.22 berry bush (fruitingbush-*) keeps
    /// its ripeness in its block entity, not its code; a crop only at its last stage; mushrooms only the wholesome
    /// kinds (no health loss, no visions).
    /// </summary>
    public bool FoodReady(BlockPos pos, Block block)
    {
        var ba = api.World.BlockAccessor;
        if (block is BlockCrop crop) return crop.CropProps != null && crop.CurrentCropStage >= crop.CropProps.GrowthStages;
        if (block.Code.Path.StartsWith("fruitingbush"))
            return ba.GetBlockEntity(pos)?.GetBehavior<BEBehaviorFruitingBush>()?.BState?.Growthstate == EnumFruitingBushGrowthState.Ripe;
        if (!wholesome.TryGetValue(block.Id, out bool ok))
        {
            var np = block.GetNutritionProperties(api.World, new ItemStack(block), null);
            ok = np == null || (np.Health >= 0 && np.Satiety > 0);
            if (ok && block.Code.Path.StartsWith("mushroom"))
            {
                // Psychedelic caps (goldcap, libertycap...) carry no health loss but are no food for working men.
                ok = !(block.Code.Path.Contains("goldcap") || block.Code.Path.Contains("libertycap") || block.Code.Path.Contains("wavycap") || block.Code.Path.Contains("bluemeanie"));
            }
            wholesome[block.Id] = ok;
        }
        return ok;
    }

    public string KindOf(Block block)
    {
        if (block == null) return null;
        if (kindById.TryGetValue(block.Id, out var known)) return known;
        string code = block.Code?.ToString();
        string found = null;
        if (code != null)
            foreach (var (kind, patterns) in cfg.ResourceBlocks)
                if (patterns.Any(p => Glob.Match(p, code))) { found = kind; break; }
        kindById[block.Id] = found;
        return found;
    }

    // (kind, 16-block cell, radius) -> real time of a search there that found nothing. Searching the same empty ground
    // again a moment later is the costliest thing a gatherer can do; for a minute the answer is the same.
    private readonly Dictionary<(string, int, int, int), long> emptySearches = new();

    /// <summary>Finds the closest block of a kind near a point that a knight can reach.</summary>
    // Block searches allowed per real second across all the Order's men: a hundred souls starting work at dawn must
    // not all read fifty thousand blocks in the same second. Who finds the budget spent waits a moment.
    public int ScansPerSecond = 12;
    private long scanSecond;
    private int scansThisSecond;

    /// <summary>True (and counted) if a block search may run now.</summary>
    public bool TakeScan()
    {
        long sec = api.World.ElapsedMilliseconds / 1000;
        if (sec != scanSecond) { scanSecond = sec; scansThisSecond = 0; }
        if (scansThisSecond >= ScansPerSecond) return false;
        scansThisSecond++;
        return true;
    }

    /// <summary>What the last FindNearest saw (for the "none found" diagnostics).</summary>
    public struct SearchStats { public int Matched, Excluded, Unreachable; public bool PitOnly, Cached; }
    public SearchStats LastSearch;

    public BlockPos FindNearest(string kind, Vec3d near, int radius, HashSet<string> exclude)
    {
        var ba = api.World.BlockAccessor;
        var c = new BlockPos((int)near.X, (int)near.Y, (int)near.Z);
        var cell = (kind, c.X >> 4, c.Z >> 4, radius);
        long nowMs = api.World.ElapsedMilliseconds;
        LastSearch = default;
        // Not for the chest's makings: few men look for them and a stale "nothing here" sends them all away (bench08132:
        // men 4 blocks from a reported clay bank "matched 0").
        bool rare = kind is "reeds" or "clay";
        if (!rare && emptySearches.TryGetValue(cell, out var at) && nowMs - at < 60_000) { LastSearch.Cached = true; return null; }
        if (emptySearches.Count > 4096) emptySearches.Clear();
        var pos = new BlockPos(0);
        BlockPos best = null;
        double bestD = double.MaxValue;
        var cands = new List<(double D, BlockPos P)>();
        for (int dx = -radius; dx <= radius; dx++)
            for (int dz = -radius; dz <= radius; dz++)
            {
                if (dx * dx + dz * dz > radius * radius) continue;
                for (int dy = -6; dy <= 10; dy++)
                {
                    pos.Set(c.X + dx, c.Y + dy, c.Z + dz);
                    var block = ba.GetBlock(pos);
                    if (block.Id == 0) continue;
                    string bk = KindOf(block);
                    if (!KindFits(bk, kind)) continue; // any loose stone will do for walls
                    LastSearch.Matched++;
                    if (kind == "food" && !FoodReady(pos, block)) continue;
                    if (exclude.Contains($"{pos.X},{pos.Y},{pos.Z}")) { LastSearch.Excluded++; continue; }
                    if (!ReachableFromGround(pos)) { LastSearch.Unreachable++; continue; } // canopy leaves, cliff faces
                    // Trees: cut from the bottom log, the axe fells the rest.
                    if (kind == "wood" && KindOf(ba.GetBlock(pos.DownCopy())) == "wood") continue;
                    double d = dx * dx + dz * dz + dy * dy * 2;
                    if (d < bestD) { bestD = d; best = pos.Copy(); cands.Add((d, best)); }
                    else if (cands.Count < 400) cands.Add((d, pos.Copy()));
                }
            }
        // The nearest that isn't down a pit he couldn't climb out of (checked only for the few best, it costs heights).
        // Not for reeds: they grow at the water in the low ground, which the pit test reads as a pit (bench08130: every
        // reed gather "none found" at beds the Rangers had reported; guess, the diagnostics below will say).
        if (best != null && kind != "reeds" && !InPit(c))
        {
            best = null;
            foreach (var (_, p) in cands.OrderBy(x => x.D).Take(12))
                if (!InPit(p)) { best = p; break; }
            if (best == null) LastSearch.PitOnly = true;
        }
        if (best == null && (exclude == null || exclude.Count == 0)) emptySearches[cell] = nowMs;
        return best;
    }

    /// <summary>
    /// A ravine, shaft or sinkhole: the ground here is more than 6 blocks below the ground 8 blocks away on at least
    /// three sides. A man who goes down for a stone or a reed there has no way back up without a pick (live 0.8.40:
    /// six men in one shaft beside the camp, 15-29 blocks down, "no tool that can break his way out").
    /// </summary>
    /// <summary>A hole (shaft, sinkhole, ravine) within r blocks: ground more than 6 below the ground at p.</summary>
    public bool HoleNear(BlockPos p, int r)
    {
        int g = GroundY(p.X, p.Z);
        for (int dx = -r; dx <= r; dx += 2)
            for (int dz = -r; dz <= r; dz += 2)
            {
                int h = GroundY(p.X + dx, p.Z + dz);
                if (h > 1 && g - h > 6) return true; // a column not loaded is not a hole (bench0875: every site "over a shaft")
            }
        return false;
    }

    public bool InPit(BlockPos p)
    {
        int g = Math.Min(GroundY(p.X, p.Z), p.Y);
        int higher = 0;
        foreach (var (ox, oz) in new[] { (8, 0), (-8, 0), (0, 8), (0, -8) })
            if (GroundY(p.X + ox, p.Z + oz) - g > 6) higher++;
        if (higher < 3) return false;
        // Low ground he can walk out of is not a pit: a lake shore or clay bank at the foot of a valley side rises
        // more than 6 in 8 blocks too, one step at a time (bench 0.8.148: every reed of a bed by the shelter was
        // "down a pit" to MoveTo and struck off, and the clay was "all in pits"). A way out = a line in any of 8
        // directions where no column is more than one block above the last, for 8 blocks.
        foreach (var (ox, oz) in Escapes)
        {
            int last = g, i = 1;
            for (; i <= 8; i++)
            {
                int h = GroundY(p.X + ox * i, p.Z + oz * i);
                if (h < 0) break; // not loaded: no way known
                if (h - last > 1) break;
                last = h;
            }
            if (i > 8) return false;
        }
        return true;
    }
    private static readonly (int, int)[] Escapes = { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1) };

    /// <summary>
    /// Looks for a cave or deep overhang near a man: a space two high under solid rock, with at least
    /// MinCaveCells such spaces joined together and an opening to the sky. Samples a few columns, not the whole
    /// area, so it is cheap; called with the resource scan. Returns the inner floor spot (feet) or null.
    /// </summary>
    public BlockPos FindShelter(EntityKnight k, int samples = 10, int radius = 28)
    {
        var ba = api.World.BlockAccessor;
        var rand = api.World.Rand;
        var p = new BlockPos(0);
        for (int s = 0; s < samples; s++)
        {
            int x = (int)k.Pos.X + rand.Next(-radius, radius + 1), z = (int)k.Pos.Z + rand.Next(-radius, radius + 1);
            if (ba.GetChunkAtBlockPos(new BlockPos(x, 1, z)) == null) continue;
            int top = GroundY(x, z);
            // Down the column from the surface: the first two-high air pocket with solid ground under it.
            for (int y = top - 2; y >= top - 14; y--)
            {
                p.Set(x, y, z);
                if (!Open(ba, p) || !Open(ba, p.UpCopy()) || !Solid(ba, p.DownCopy())) continue;
                var room = CoveredRoom(ba, p, 90);
                // A cave with a shaft or a drop in its floor kills people in the dark (fresh0859: the shelter under the
                // camp had one, 29 fell). Not a shelter, and not the ground for a camp beside it.
                if (room.Cells >= MinCaveCells && room.Mouth && !room.Drop && !HoleNear(room.Inner, 8)) return room.Inner;
                break;
            }
        }
        return null;
    }

    public int MinCaveCells = 16;

    private static bool Open(IBlockAccessor ba, BlockPos p) { var b = ba.GetBlock(p); return b.Id == 0 || b.Replaceable >= 5000 && !b.IsLiquid(); }
    private static bool Solid(IBlockAccessor ba, BlockPos p) { var b = ba.GetBlock(p); return b.Id != 0 && b.SideSolid[BlockFacing.UP.Index]; }

    /// <summary>Flood fill over two-high standing spaces that have solid rock within two blocks overhead.</summary>
    private (int Cells, bool Mouth, BlockPos Inner, bool Drop) CoveredRoom(IBlockAccessor ba, BlockPos start, int limit)
    {
        bool drop = false;
        var seen = new HashSet<(int, int, int)>();
        var q = new Queue<BlockPos>();
        q.Enqueue(start.Copy());
        seen.Add((start.X, start.Y, start.Z));
        int cells = 0; bool mouth = false; BlockPos inner = start.Copy(); int innerDepth = -1;
        while (q.Count > 0 && cells < limit)
        {
            var c = q.Dequeue();
            int roof = -1;
            for (int h = 2; h <= 3 && roof < 0; h++) if (Solid(ba, c.UpCopy(h))) roof = h;
            // Open to the sky above here: this is the way in. A tall cave ceiling deep underground is not a mouth
            // (live 0.8.29: men sheltered in caves far below and could not get out).
            if (roof < 0) { if (GroundY(c.X, c.Z) <= c.Y + 1) mouth = true; continue; }
            cells++;
            // The spot with the most rock over it is the back of the cave.
            int depth = 0;
            for (int h = roof; h < roof + 6 && Solid(ba, c.UpCopy(h)); h++) depth++;
            if (depth > innerDepth) { innerDepth = depth; inner = c.Copy(); }
            foreach (var f in BlockFacing.HORIZONTALS)
                foreach (int dy in new[] { 0, -1, 1 })
                {
                    var n = c.AddCopy(f).Add(0, dy, 0);
                    if (seen.Contains((n.X, n.Y, n.Z))) continue;
                    // Stay near the level he came in at: a cave that winds down into the deep is not a shelter, and
                    // its "back" was picked 100 blocks under the surface (live 0.8.29: men slept there and never got out).
                    if (Math.Abs(n.Y - start.Y) > 4) continue;
                    if (Open(ba, n) && Open(ba, n.UpCopy()) && !Solid(ba, n.DownCopy()) && dy == 0)
                    {
                        // Open floor beside a cell: how far down does it go?
                        int fall = 0; var d = n.DownCopy();
                        while (fall < 5 && Open(ba, d)) { fall++; d.Y--; }
                        if (fall >= 4) drop = true;
                    }
                    if (!Open(ba, n) || !Open(ba, n.UpCopy()) || !Solid(ba, n.DownCopy())) continue;
                    seen.Add((n.X, n.Y, n.Z));
                    q.Enqueue(n);
                }
        }
        return (cells, mouth, inner, drop);
    }

    public int GroundY(int x, int z)
    {
        var ba = api.World.BlockAccessor;
        int y = ba.GetTerrainMapheightAt(new BlockPos(x, 0, z));
        // An unloaded or ungenerated column reads height 0 and air all the way down: the walk below then returned -11
        // (bench0875: the camp was planted at y=-11, under the world, 5,522 blocks of digging). If the column's chunk at
        // that height isn't there, say so with -1 rather than invent ground; if the height map is blank but the chunk
        // is, find the surface from the top.
        if (y <= 0)
        {
            int top = ba.MapSizeY - 1;
            var probe = new BlockPos(x, Math.Min(top, 110), z);
            if (ba.GetChunkAtBlockPos(probe) == null) return -1;
            var p2 = new BlockPos(x, top, z);
            while (p2.Y > 1)
            {
                if (ba.GetChunkAtBlockPos(p2) == null) { p2.Y -= 32; continue; }
                var b2 = ba.GetBlock(p2);
                if (b2.Id != 0 && b2.Replaceable < 5000) return p2.Y + 1;
                p2.Y--;
            }
            return -1;
        }
        var pos = new BlockPos(x, y, z);
        // Walk up through plants/snow, down through air, to the first solid surface.
        for (int i = 0; i < 12; i++)
        {
            var b = ba.GetBlock(pos);
            if (b.Id == 0 || b.Replaceable >= 5000) { if (pos.Y <= 1) return -1; pos.Y--; continue; }
            break;
        }
        return pos.Y + 1;
    }

    /// <summary>Measures candidate castle sites in rings around a point.</summary>
    public List<SiteSurvey> SurveySites(V3 around, Doctrine d, double nowDays)
    {
        var list = new List<SiteSurvey>();
        var ba = api.World.BlockAccessor;
        for (int ring = 0; ring <= 64; ring += 16)
        {
            int count = ring == 0 ? 1 : 8;
            for (int i = 0; i < count; i++)
            {
                double a = 2 * Math.PI * i / count;
                int cx = (int)(around.X + Math.Cos(a) * ring), cz = (int)(around.Z + Math.Sin(a) * ring);
                if (!ba.IsValidPos(new BlockPos(cx, 1, cz)) || ba.GetChunkAtBlockPos(new BlockPos(cx, 1, cz)) == null) continue;
                var heights = new List<int>();
                for (int dx = -12; dx <= 12; dx += 4)
                    for (int dz = -12; dz <= 12; dz += 4) heights.Add(GroundY(cx + dx, cz + dz));
                double mean = heights.Average();
                double std = Math.Sqrt(heights.Average(h => (h - mean) * (h - mean)));
                var outer = new List<int>();
                for (int j = 0; j < 8; j++) outer.Add(GroundY(cx + (int)(Math.Cos(j * Math.PI / 4) * 36), cz + (int)(Math.Sin(j * Math.PI / 4) * 36)));
                int cy = GroundY(cx, cz);
                if (cy <= 1 || heights.Any(h => h <= 1)) continue; // ground not loaded there yet: no reading, no site
                outer.RemoveAll(h => h <= 1);
                if (outer.Count == 0) outer.Add(cy);
                bool underwater = ba.GetBlock(new BlockPos(cx, cy, cz), BlockLayersAccess.Fluid).IsLiquid();
                if (underwater) continue;
                list.Add(new SiteSurvey
                {
                    Center = new BlockPos3(cx, cy, cz),
                    Flatness = Math.Clamp(1 - std / 4.0, 0, 1),
                    RelativeElevation = mean - outer.Average(),
                    WaterDistance = WaterDistance(cx, cy, cz),
                    WoodDensity = Density(cx, cy, cz, "wood"),
                    StoneAccess = Math.Max(Density(cx, cy, cz, "stones"), Density(cx, cy, cz, "rock") * 0.5),
                    DangerNearby = d.Danger.At(new V3(cx, cy, cz), nowDays)
                });
            }
        }
        return list;
    }

    private double WaterDistance(int x, int y, int z)
    {
        var ba = api.World.BlockAccessor;
        for (int r = 4; r <= 48; r += 4)
            for (int j = 0; j < 8; j++)
            {
                int px = x + (int)(Math.Cos(j * Math.PI / 4) * r), pz = z + (int)(Math.Sin(j * Math.PI / 4) * r);
                int py = GroundY(px, pz);
                if (ba.GetBlock(new BlockPos(px, py, pz), BlockLayersAccess.Fluid).IsLiquid() ||
                    ba.GetBlock(new BlockPos(px, py - 1, pz), BlockLayersAccess.Fluid).IsLiquid()) return r;
            }
        return 64;
    }

    private double Density(int x, int y, int z, string kind)
    {
        var ba = api.World.BlockAccessor;
        int hits = 0, samples = 0;
        var pos = new BlockPos(0);
        for (int dx = -24; dx <= 24; dx += 6)
            for (int dz = -24; dz <= 24; dz += 6)
            {
                samples++;
                int gy = GroundY(x + dx, z + dz);
                for (int dy = -1; dy <= 3; dy++)
                {
                    pos.Set(x + dx, gy + dy, z + dz);
                    if (KindOf(ba.GetBlock(pos)) == kind) { hits++; break; }
                }
            }
        return samples == 0 ? 0 : Math.Min(1, hits * 3.0 / samples);
    }
}

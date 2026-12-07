using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>A place of the Rangers out in the wilds: a lodge (an outpost they hold openly) or a hideout (a secret one).</summary>
public sealed class RangerPlace
{
    public string Kind { get; set; } = "lodge";
    public string Name { get; set; } = "";
    public BlockPos3 Center { get; set; }
    public CastleStage Layout { get; set; } = new(60, "Lodge", new());
    public double FoundedDays { get; set; }
    public bool Done { get; set; }
    /// <summary>A hideout: who knows where it is. If one of them turns outlaw, it is no longer secret.</summary>
    public HashSet<long> KnownTo { get; set; } = new();
    public bool Abandoned { get; set; }
}

/// <summary>
/// The Rangers' own places. Lodges: log huts with beds and a chest out on the marches, where Rangers far from home
/// sleep instead of walking back every night. Hideouts: sod huts in the wild, known only to Rangers; if one of those
/// who knows turns outlaw, the place is given up and another made. The tavern in the village, where Rangers and
/// whoever likes their company spend the evening: word passes between them (as news does anywhere men meet), friendships
/// grow, and a man who drinks with the Rangers is more readily called to them. Everything is built by hand from
/// the Order's stores; no ale is conjured (the evening is company, not drink).
/// Also: men held captive by wyrmbond's ork clans, and their rescue.
/// </summary>
public sealed partial class GrandMaster
{
    private static readonly string[] LodgeNames = { "Hart's Rest", "Greywatch", "the Ashen Lodge", "Owl Lodge", "Thornwatch", "Fernhollow" };
    private static readonly string[] HideNames = { "the Foxhole", "the Badger's Sett", "the Old Hollow", "Crow's Nest", "the Barrow" };

    private void PlanRangerPlaces(WorldSnapshot snap, List<KnightState> alive, List<Job> jobs)
    {
        if (HomeV is not V3 home || lastTerrain == null || state.CompletedStage < 1) return;
        double now = snap.TotalDays;
        var rangerIds = state.Knights.Values.Where(p => p.Ranger).Select(p => p.EntityId).ToHashSet();
        if (rangerIds.Count < 2) return;
        // A hideout someone has betrayed is given up.
        foreach (var h in state.RangerPlaces.Where(h => h.Kind == "hideout" && !h.Abandoned && h.KnownTo.Any(state.Outlaws.ContainsKey)))
        {
            h.Abandoned = true;
            D.Note($"{h.Name} is known to outlaws now. The Rangers give it up and will make another.");
        }
        foreach (var h in state.RangerPlaces.Where(h => h.Kind == "hideout" && !h.Abandoned)) h.KnownTo.UnionWith(rangerIds);

        double reach = Territory().Select(c => c.Radius).DefaultIfEmpty(48).First() + 80;
        // A lodge for every three Rangers and a hideout for every four, no fixed limit; new ones wait while the server is loaded.
        int lodges = rangerIds.Count / 3 + 1, hideouts = rangerIds.Count / 4 + (rangerIds.Count >= 3 ? 1 : 0);
        if (Headroom < 0.3 || state.RangerPlaces.Any(p => !p.Done && !p.Abandoned)) { } // one at a time
        else if (state.RangerPlaces.Count(p => p.Kind == "lodge" && !p.Abandoned) < lodges) NewRangerPlace("lodge", home, reach, now);
        else if (state.RangerPlaces.Count(p => p.Kind == "hideout" && !p.Abandoned) < hideouts && state.RangerPlaces.Any(p => p.Kind == "lodge" && p.Done))
            NewRangerPlace("hideout", home, reach + 40, now);

        foreach (var place in state.RangerPlaces.Where(p => !p.Done && !p.Abandoned).Take(1))
        {
            int before = jobs.Count;
            if (!PlanPlacements(place.Layout.Placements, place.Name, 2.6, snap, jobs, $"Rangers: build {place.Name}"))
            {
                place.Done = true;
                D.Note(place.Kind == "lodge" ? $"The Rangers' lodge at {place.Name} stands." : $"The Rangers have a hiding place now. Only they know where.");
                continue;
            }
            // Only Rangers build their places (a hideout's secret is theirs).
            foreach (var j in jobs.Skip(before).Where(j => j.Label.StartsWith("Rangers: build")))
            {
                var can = j.CanDo;
                j.CanDo = k => rangerIds.Contains(k.EntityId) && (can == null || can(k));
            }
        }

        // The tavern, once there is a village to have one.
        if (state.Tavern == null && state.CompletedStage >= 2 && state.Village.Count >= 2)
        {
            var c = state.Village[0].Placements.First().Pos;
            var at = new BlockPos3(c.X + 9, lastTerrain.GroundY(c.X + 9, c.Z + 9), c.Z + 9);
            state.Tavern = CastlePlanner.Tavern(at, lastTerrain.GroundY);
            state.TavernCenter = at;
            D.Note("A tavern is to be raised in the village.");
        }
        if (state.Tavern != null && !state.TavernDone && !PlanPlacements(state.Tavern.Placements, "the tavern", 1.6, snap, jobs, "Build the tavern"))
        { state.TavernDone = true; D.Note("The tavern stands. The Rangers have somewhere to drink when they are home."); }
        if (state.TavernDone && state.TavernCenter is BlockPos3 tc && snap.HourOfDay >= 18 && snap.HourOfDay < 21.5)
        {
            var t = tc.Center;
            jobs.Add(new Job { Label = "An evening at the tavern", Priority = 2.4, Slots = 8, Where = t,
                CanDo = k => state.Knights.TryGetValue(k.EntityId, out var p) && p.Adult && p.Clergy == ClergyRank.None && k.Pos.HorizontalDistanceTo(t) < 90,
                Affinity = tr => 0.3 + tr.Curiosity * 0.5 + (1 - tr.Piety) * 0.3,
                Make = k => new Order { Kind = OrderKind.MoveTo, Target = t + new V3(rng.NextDouble() * 4 - 2, 0, rng.NextDouble() * 4 - 2), Reason = "an evening at the tavern" } });
            // Rangers who are home go first.
            foreach (var id in rangerIds)
            {
                long me = id;
                jobs.Add(new Job { Label = $"An evening at the tavern (Ranger {me})", Priority = 3.6, Slots = 1, Where = t,
                    CanDo = k => k.EntityId == me && k.Pos.HorizontalDistanceTo(t) < 90,
                    Make = _ => new Order { Kind = OrderKind.MoveTo, Target = t, Reason = "an evening at the tavern" } });
            }
        }
        TavernCompany(snap, alive);
    }

    private void NewRangerPlace(string kind, V3 home, double reach, double now)
    {
        if (lastTerrain == null) return;
        var used = state.RangerPlaces.Select(p => p.Center.Center).ToList();
        V3 best = home; double bestScore = double.NegativeInfinity;
        for (int i = 0; i < 16; i++)
        {
            double a = rng.NextDouble() * Math.PI * 2;
            var q = home + new V3(Math.Cos(a), 0, Math.Sin(a)) * (reach * (0.9 + rng.NextDouble() * 0.3));
            if (Unreachable(q)) continue;
            double score = -D.Danger.At(q, now) * 50 + Math.Min(200, used.Select(u => u.HorizontalDistanceTo(q)).DefaultIfEmpty(200).Min())
                           - (state.Blight.Values.Any(b => b.Pos.Center.HorizontalDistanceTo(q) < 40) ? 300 : 0) - (state.Lairs.Any(l => l.HorizontalDistanceTo(q) < 60) ? 300 : 0);
            if (score > bestScore) { bestScore = score; best = q; }
        }
        var c = new BlockPos3((int)Math.Round(best.X), lastTerrain.GroundY((int)Math.Round(best.X), (int)Math.Round(best.Z)), (int)Math.Round(best.Z));
        var names = kind == "lodge" ? LodgeNames : HideNames;
        string name = names.FirstOrDefault(n => state.RangerPlaces.All(p => p.Name != n)) ?? $"{kind} {state.RangerPlaces.Count + 1}";
        var place = new RangerPlace { Kind = kind, Name = name, Center = c, FoundedDays = now,
            Layout = kind == "lodge" ? CastlePlanner.RangerLodge(c, lastTerrain.GroundY) : CastlePlanner.Hideout(c, lastTerrain.GroundY) };
        if (kind == "hideout") place.KnownTo.UnionWith(state.Knights.Values.Where(p => p.Ranger).Select(p => p.EntityId));
        state.RangerPlaces.Add(place);
        D.Note(kind == "lodge" ? $"The Rangers will raise a lodge out on the marches: {name}." : "The Rangers go to make a hiding place in the wild. They do not say where.");
    }

    /// <summary>Where a Ranger far from home sleeps: the nearest standing lodge or hideout within 80 blocks.</summary>
    private V3? RangerShelter(KnightState k)
    {
        if (HomeV is V3 home && k.Pos.HorizontalDistanceTo(home) < 70) return null;
        return state.RangerPlaces.Where(p => p.Done && !p.Abandoned && p.Center.Center.HorizontalDistanceTo(k.Pos) < 80)
            .OrderBy(p => p.Center.Center.HorizontalDistanceTo(k.Pos)).Select(p => (V3?)p.Center.Center).FirstOrDefault();
    }

    /// <summary>At the tavern of an evening: those there grow closer, and a man who keeps the Rangers' company is noted.</summary>
    private void TavernCompany(WorldSnapshot snap, List<KnightState> alive)
    {
        if (!state.TavernDone || state.TavernCenter is not BlockPos3 tc || snap.HourOfDay < 19.5 || snap.HourOfDay >= 21.5) return;
        if (snap.TotalDays - state.LastTavernNightDays < 0.5) return;
        var here = alive.Where(k => k.Pos.HorizontalDistanceTo(tc.Center) < 7 && state.Knights.ContainsKey(k.EntityId)).Select(k => state.Knights[k.EntityId]).ToList();
        if (here.Count < 2) return;
        state.LastTavernNightDays = snap.TotalDays;
        for (int i = 0; i < here.Count; i++)
            for (int j = i + 1; j < here.Count; j++) Social.Bond(state.Knights, here[i].EntityId, here[j].EntityId, 2);
        if (here.Any(p => p.Ranger))
            foreach (var p in here.Where(p => !p.Ranger)) p.TavernNights++;
    }

    // ---------------------------------------------------------------- captives (wyrmbond)

    /// <summary>
    /// Men held in an ork clan's pen stay there and do not fight. Once one of ours sees him there, it is news like an
    /// enemy sighting: the seat it reaches sends men to the pen, and they free him when no ork is within 8 blocks.
    /// </summary>
    private List<KnightState> HoldCaptives(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        var captives = alive.Where(k => k.Captive).ToList();
        if (captives.Count == 0) return alive;
        double now = snap.TotalDays;
        foreach (var c in captives)
        {
            V3 pen = c.Pen ?? c.Pos;
            if (c.Pos.HorizontalDistanceTo(pen) > 5)
                Assign(result, c.EntityId, new Order { Kind = OrderKind.MoveTo, Target = pen, Reason = "a captive: kept at the pen" }, force: !current.TryGetValue(c.EntityId, out var o) || o.Reason != "a captive: kept at the pen");
            else if (!current.TryGetValue(c.EntityId, out var o2) || o2.Kind != OrderKind.Rest) Assign(result, c.EntityId, new Order { Kind = OrderKind.Rest, Target = pen, Reason = "a captive" }, force: true);
            // Seen by one of ours who is free: word of it goes home.
            var seer = alive.FirstOrDefault(k => !k.Captive && k.Pos.HorizontalDistanceTo(pen) < 40);
            if (seer != null && !state.NewsItems.Values.Any(n => n.Kind == "captive" && n.SeenBy == c.EntityId && now - n.SeenDays < 1))
            {
                var orcs = snap.Sightings.Where(s => s.Pos.HorizontalDistanceTo(pen) < 30 && s.Stance == Stance.Unclean).ToList();
                var n = new NewsItem { Id = ++state.LastNewsId, Kind = "captive", Group = orcs.GroupBy(s => s.GroupKey).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "orc",
                    Place = state.Knights.TryGetValue(c.EntityId, out var p) ? p.Name : "one of ours", Pos = pen, Count = Math.Max(3, orcs.Count), SeenDays = now, SeenBy = c.EntityId };
                Witness(n, new[] { seer }, now);
                D.Note($"{state.Knights[seer.EntityId].FirstName} has seen {n.Place} held in a pen of the {n.Group}.");
            }
            // Once no ork stands near the pen, the nearest free man of ours within 25 blocks goes to cut him loose.
            bool clear = !snap.Sightings.Any(s => s.Stance == Stance.Unclean && s.Pos.HorizontalDistanceTo(c.Pos) < 15);
            var rescuer = clear ? alive.Where(k => !k.Captive && k.Pos.HorizontalDistanceTo(c.Pos) < 25).OrderBy(k => k.Pos.HorizontalDistanceTo(c.Pos)).FirstOrDefault() : null;
            if (rescuer != null && rescuer.Pos.HorizontalDistanceTo(c.Pos) >= 3 && (!current.TryGetValue(rescuer.EntityId, out var ro) || ro.Reason != "cut the captive loose"))
                Assign(result, rescuer.EntityId, new Order { Kind = OrderKind.MoveTo, Target = c.Pos, Reason = "cut the captive loose" }, force: true);
            // Freed by our men standing over him, with no ork near.
            if (alive.Any(k => !k.Captive && k.EntityId != c.EntityId && k.Pos.HorizontalDistanceTo(c.Pos) < 3)
                && !snap.Sightings.Any(s => s.Stance == Stance.Unclean && s.Pos.HorizontalDistanceTo(c.Pos) < 8))
            {
                result.FreeCaptives.Add(c.EntityId);
                if (state.Knights.TryGetValue(c.EntityId, out var freed)) D.Note($"{freed.Name} is freed from the pen.");
            }
        }
        return alive.Where(k => !k.Captive).ToList();
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Strategy;

/// <summary>News settings (the mod copies them from its config).</summary>
public sealed class NewsRules
{
    /// <summary>Off: everything any member sees is known everywhere at once (the old behaviour).</summary>
    public bool Enabled = true;
    /// <summary>A seat hears whatever is seen or told within this many blocks of it: from the walls, at the gate.</summary>
    public double SeatRadius = 32;
    /// <summary>Two people this close share what they know.</summary>
    public double TalkRange = 6;
    /// <summary>Chance that a retelling garbles the count or the place.</summary>
    public double GarbleChance = 0.2;
    /// <summary>Retellings after which a rumour is no longer passed on.</summary>
    public int MaxHops = 4;
    /// <summary>News older than this (days) is no longer passed on or written.</summary>
    public double StaleDays = 4;
    public bool MessengerBirds = true;
    /// <summary>Fraction of birds lost on a flight (hawks, weather).</summary>
    public double BirdLoss = 0.1;
    /// <summary>Blocks a bird covers per game day (a homing pigeon at ~80 km/h, on the game's scale: a guess).</summary>
    public double BirdBlocksPerDay = 20000;
    public int MaxBirdsPerLoft = 12;
    /// <summary>Days for a pair to raise a squab.</summary>
    public double BirdBreedDays = 3;
    /// <summary>Food (satiety) one bird eats a day, paid from the seat's chest.</summary>
    public double BirdFeedPerDay = 20;
}

/// <summary>Something that happened, as first seen. Copies of it travel and may be garbled on the way.</summary>
public sealed class NewsItem
{
    public int Id { get; set; }
    /// <summary>"enemy" (a band seen), "attack" (a seat is attacked), "muster" (the Grand Master calls the host).</summary>
    public string Kind { get; set; } = "enemy";
    public string Group { get; set; } = "";
    /// <summary>Where it happened: a seat name for attacks and musters.</summary>
    public string Place { get; set; } = "";
    public V3 Pos { get; set; }
    public int Count { get; set; }
    public double SeenDays { get; set; }
    public long SeenBy { get; set; }
}

/// <summary>One person's or one seat's version of a piece of news.</summary>
public sealed class Heard
{
    public int Id { get; set; }
    public V3 Pos { get; set; }
    public int Count { get; set; }
    public int Hops { get; set; }
    public double HeardDays { get; set; }
    /// <summary>When the thing itself was seen, in this version (a band seen again is the same news, newer).</summary>
    public double Seen { get; set; }
    public Heard Copy(double now) => new() { Id = Id, Pos = Pos, Count = Count, Hops = Hops, HeardDays = now, Seen = Seen };
}

public sealed class Letter
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public List<int> Items { get; set; } = new();
    public double WrittenDays { get; set; }
    public long? RiderId { get; set; }
}

public sealed class Flight
{
    public string To { get; set; } = "";
    public List<Heard> Items { get; set; } = new();
    public double ArriveDays { get; set; }
}

/// <summary>A dovecote at a seat. Homing birds only fly home, so each loft keeps birds of the other lofts too, brought by riders.</summary>
public sealed class Loft
{
    public string Seat { get; set; } = "";
    public BlockPos3 Center { get; set; }
    public CastleStage Layout { get; set; } = new(52, "Dovecote", new());
    public bool Done { get; set; }
    /// <summary>Birds of this loft that are at home.</summary>
    public int Birds { get; set; }
    /// <summary>Birds of other lofts kept here, by their home seat: they carry news back there.</summary>
    public Dictionary<string, int> Holding { get; set; } = new();
    public double LastBredDays { get; set; }
    public double LastFedDays { get; set; }
}

public sealed partial class GrandMaster
{
    public NewsRules NewsSettings { get; } = new();
    public const string Motherhouse = "motherhouse";
    private readonly List<Flight> landed = new();

    private IEnumerable<(string Seat, V3 Center)> Seats()
    {
        if (HomeV is V3 h) yield return (Motherhouse, h);
        foreach (var f in state.Fiefs) yield return (f.Name, f.Center.Center);
    }

    private V3? SeatCenter(string seat) => seat == Motherhouse ? HomeV : state.Fiefs.FirstOrDefault(f => f.Name == seat)?.Center.Center;
    private static string SeatName(string seat) => seat == Motherhouse ? "the motherhouse" : seat;
    private string HomeSeatOf(KnightProfile p) => p.FiefName ?? Motherhouse;

    private Dictionary<int, Heard> KnownAt(string seat) => state.SeatNews.TryGetValue(seat, out var d) ? d : state.SeatNews[seat] = new();
    private Dictionary<int, Heard> CarriedBy(long id) => state.Carrying.TryGetValue(id, out var d) ? d : state.Carrying[id] = new();

    /// <summary>Does this seat know of an attack on that seat in the last half day?</summary>
    public bool KnowsOfAttack(string seat, string on, double now) =>
        !NewsSettings.Enabled || KnownAt(seat).Keys.Any(id => state.NewsItems.TryGetValue(id, out var n) && n.Kind is "attack" or "muster" && n.Place == on && now - n.SeenDays < 0.5);

    /// <summary>
    /// A member saw something. He knows it; anyone near enough to a seat tells it there at once (or it was seen from the walls).
    /// With news off, the Grand Master simply knows.
    /// </summary>
    private void Witness(NewsItem n, IEnumerable<KnightState> witnesses, double now)
    {
        state.NewsItems[n.Id] = n;
        var h = new Heard { Id = n.Id, Pos = n.Pos, Count = n.Count, HeardDays = now, Seen = n.SeenDays };
        if (!NewsSettings.Enabled) { ApplyAtSeat(Motherhouse, n, h, now); return; }
        foreach (var k in witnesses) CarriedBy(k.EntityId)[n.Id] = h.Copy(now);
    }

    /// <summary>Sightings of the unclean become news, merged per band per half day.</summary>
    private void ReportSightings(WorldSnapshot snap)
    {
        foreach (var group in snap.Sightings.Where(s => s.Stance is Stance.Unclean).GroupBy(s => s.GroupKey))
        {
            var at = BattleCommander.Centroid(group.Select(s => s.Pos));
            var seers = snap.Knights.Where(k => k.Alive && state.Knights.ContainsKey(k.EntityId) && k.Pos.HorizontalDistanceTo(at) < 48).ToList();
            if (seers.Count == 0) seers = snap.Knights.Where(k => k.Alive && state.Knights.ContainsKey(k.EntityId)).OrderBy(k => k.Pos.HorizontalDistanceTo(at)).Take(1).ToList();
            if (seers.Count == 0) continue;
            var same = state.NewsItems.Values.FirstOrDefault(n => n.Kind == "enemy" && n.Group == group.Key && snap.TotalDays - n.SeenDays < 0.5 && n.Pos.HorizontalDistanceTo(at) < 40);
            var n = same ?? new NewsItem { Id = ++state.LastNewsId, Kind = "enemy", Group = group.Key, SeenBy = seers[0].EntityId };
            n.Pos = at; n.SeenDays = snap.TotalDays; n.Count = Math.Max(same?.Count ?? 0, group.Count());
            Witness(n, seers, snap.TotalDays);
        }
    }

    /// <summary>A seat learns something: the Grand Master's picture (Intel) or the fief's.</summary>
    private void ApplyAtSeat(string seat, NewsItem n, Heard h, double now)
    {
        var known = KnownAt(seat);
        if (known.TryGetValue(n.Id, out var old) && old.Seen >= h.Seen && old.Hops <= h.Hops && old.Count >= h.Count) return;
        known[n.Id] = h.Copy(now);
        if (old == null) NoteCall(seat, n);
        if (seat == Motherhouse && n.Kind == "deed" && old == null) { OnDeedNewsArrived(n); return; }
        if (seat != Motherhouse || n.Kind != "enemy") return;
        if (!state.Intel.TryGetValue(n.Group, out var intel)) state.Intel[n.Group] = intel = new EnemyIntel { Group = n.Group };
        if (n.SeenDays >= intel.LastSeenDays - 0.01)
        {
            intel.LastSeen = h.Pos;
            intel.LastSeenDays = n.SeenDays; // when it happened, not when it was told
        }
        if (old == null || h.Seen > old.Seen) intel.Sightings++;
        intel.MaxSeenTogether = Math.Max(intel.MaxSeenTogether, h.Count);
        if (old == null && NewsSettings.Enabled && now - n.SeenDays > 0.05)
            D.Note($"Word reaches the motherhouse{(h.Hops > 0 ? " (a rumour, told " + h.Hops + " times)" : "")}: {h.Count} of the {n.Group} near {Where(h.Pos)}, {Ago(now - n.SeenDays)} ago.");
    }

    private string Where(V3 pos)
    {
        var (seat, c) = Seats().OrderBy(s => s.Center.HorizontalDistanceTo(pos)).FirstOrDefault();
        if (seat == null) return "the camp";
        double d = c.HorizontalDistanceTo(pos);
        return d < 40 ? SeatName(seat) : $"{(int)d} blocks {Compass(pos - c)} of {SeatName(seat)}";
    }
    private static string Compass(V3 v) => Math.Abs(v.X) > Math.Abs(v.Z) ? (v.X > 0 ? "east" : "west") : (v.Z > 0 ? "south" : "north");
    private static string Ago(double days) => days < 1 / 24.0 ? "within the hour" : days < 1 ? $"{days * 24:0} hours" : $"{days:0.0} days";

    /// <summary>
    /// Each think: people who meet share what they know (and garble some of it); anyone at a seat tells it there;
    /// seats write letters to the seats that need to know and give them to a rider, or send a bird when they hold one.
    /// </summary>
    private double lastWordOfMouth = -1e9, lastWordOfMouthDay = -1e9;

    private void SpreadNews(WorldSnapshot snap, List<KnightState> alive, List<KnightState> free, ThinkResult result)
    {
        var nr = NewsSettings;
        if (!nr.Enabled) return;
        double now = snap.TotalDays;
        // The dead carry nothing further; old news is forgotten.
        var aliveIds = alive.Select(k => k.EntityId).ToHashSet();
        foreach (var id in state.Carrying.Keys.Where(id => !aliveIds.Contains(id)).ToList()) state.Carrying.Remove(id);
        foreach (var c in state.Carrying.Values)
            foreach (var id in c.Keys.Where(id => !state.NewsItems.TryGetValue(id, out var n) || now - n.SeenDays > nr.StaleDays).ToList()) c.Remove(id);
        foreach (var n in state.NewsItems.Values.Where(n => now - n.SeenDays > nr.StaleDays * 3).ToList())
        {
            state.NewsItems.Remove(n.Id);
            foreach (var s in state.SeatNews.Values) s.Remove(n.Id);
        }

        // Who is at a seat (one lookup per think, not per man).
        var seats = Seats().ToList();
        var seatOf = new Dictionary<long, string>();
        foreach (var k in alive)
            foreach (var st in seats)
                if (st.Center.HorizontalDistanceTo(k.Pos) < nr.SeatRadius) { seatOf[k.EntityId] = st.Seat; break; }

        // Word of mouth: every few seconds, between neighbours (a grid, not everyone against everyone)
        // (local 0.8.19, 346 souls: 50-62 ms a think).
        if (snap.RealSeconds - lastWordOfMouth >= 3 || snap.RealSeconds < lastWordOfMouth || snap.TotalDays - lastWordOfMouthDay >= 0.001)
        {
            lastWordOfMouth = snap.RealSeconds; lastWordOfMouthDay = snap.TotalDays;
            double cell = Math.Max(4, nr.TalkRange);
            var grid = new Dictionary<(int, int), List<KnightState>>();
            foreach (var k in alive)
            {
                var key = ((int)Math.Floor(k.Pos.X / cell), (int)Math.Floor(k.Pos.Z / cell));
                if (!grid.TryGetValue(key, out var l)) grid[key] = l = new List<KnightState>();
                l.Add(k);
            }
            var withNews = alive.Where(k => state.Carrying.TryGetValue(k.EntityId, out var c) && c.Count > 0).ToList();
            foreach (var a in withNews)
            {
                int gx = (int)Math.Floor(a.Pos.X / cell), gz = (int)Math.Floor(a.Pos.Z / cell);
                var tellList = CarriedBy(a.EntityId).Values.ToList();
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (!grid.TryGetValue((gx + dx, gz + dz), out var near)) continue;
                        foreach (var b in near)
                        {
                if (a.EntityId == b.EntityId || a.Pos.HorizontalDistanceTo(b.Pos) > nr.TalkRange) continue;
                var hear = CarriedBy(b.EntityId);
                foreach (var h in tellList)
                {
                    if (h.Hops >= nr.MaxHops || (hear.TryGetValue(h.Id, out var had) && had.Seen >= h.Seen && had.Hops <= h.Hops + 1)) continue;
                    var told = h.Copy(now); told.Hops++;
                    if (rng.NextDouble() < nr.GarbleChance)
                    {
                        told.Count = Math.Max(1, (int)Math.Round(h.Count * (0.6 + rng.NextDouble() * 1.2)));
                        told.Pos = h.Pos + new V3(rng.NextDouble() * 30 - 15, 0, rng.NextDouble() * 30 - 15);
                    }
                    hear[h.Id] = told;
                }
                        }
                    }
            }
        }

        // At a seat, what one knows the seat knows; and the seat's news is told to those who live there.
        foreach (var k in alive)
        {
            if (!seatOf.TryGetValue(k.EntityId, out var seat)) continue;
            var c = CarriedBy(k.EntityId);
            foreach (var h in c.Values.ToList())
                if (state.NewsItems.TryGetValue(h.Id, out var n)) ApplyAtSeat(seat, n, h, now);
            foreach (var h in KnownAt(seat).Values)
                if ((!c.TryGetValue(h.Id, out var mine) || mine.Seen < h.Seen) && state.NewsItems.TryGetValue(h.Id, out var n) && now - n.SeenDays < nr.StaleDays) c[h.Id] = h.Copy(now);
        }

        // Birds that have landed.
        foreach (var f in state.Flights.Where(f => f.ArriveDays <= now).ToList())
        {
            state.Flights.Remove(f);
            var loft = state.Lofts.FirstOrDefault(l => l.Seat == f.To);
            if (loft != null) loft.Birds++;
            foreach (var h in f.Items) if (state.NewsItems.TryGetValue(h.Id, out var n)) ApplyAtSeat(f.To, n, h, now);
            D.Note($"A bird comes home to {SeatName(f.To)} with a letter.");
        }

        // Letters.
        state.Letters.RemoveAll(l => l.Items.All(id => KnownAt(l.To).ContainsKey(id)) || now - l.WrittenDays > 2);
        foreach (var (from, _) in Seats().ToList())
            foreach (var (to, toCenter) in Seats().Where(s => s.Seat != from).ToList())
            {
                var news = KnownAt(from).Values.Where(h => !KnownAt(to).ContainsKey(h.Id) && state.NewsItems.TryGetValue(h.Id, out var n) && Worth(n, to, toCenter, now)).ToList();
                if (news.Count == 0 || state.Letters.Any(l => l.From == from && l.To == to && news.All(h => l.Items.Contains(h.Id)))) continue;
                // A bird, if this seat keeps one of theirs.
                var loft = state.Lofts.FirstOrDefault(l => l.Seat == from && l.Done);
                if (nr.MessengerBirds && loft != null && loft.Holding.GetValueOrDefault(to) > 0)
                {
                    loft.Holding[to]--;
                    var fromC = SeatCenter(from) ?? toCenter;
                    // Mark it sent (RiderId -1: by bird) so the same news isn't sent twice. Nobody knows a bird is lost,
                    // so a lost bird's news is only sent again if it is still worth sending after 2 days.
                    if (rng.NextDouble() >= nr.BirdLoss)
                        state.Flights.Add(new Flight { To = to, Items = news.Select(h => h.Copy(now)).ToList(), ArriveDays = now + fromC.HorizontalDistanceTo(toCenter) / nr.BirdBlocksPerDay });
                    state.Letters.Add(new Letter { From = from, To = to, Items = news.Select(h => h.Id).ToList(), WrittenDays = now, RiderId = -1 });
                    D.Note($"{SeatName(from)} sends a bird to {SeatName(to)}: {string.Join("; ", news.Select(h => Describe(h)))}.");
                    continue;
                }
                state.Letters.Add(new Letter { From = from, To = to, Items = news.Select(h => h.Id).ToList(), WrittenDays = now });
                D.Note($"{SeatName(from)} writes to {SeatName(to)}: {string.Join("; ", news.Select(h => Describe(h)))}.");
            }
        // Urgent letters (an attack, a muster) go at once, day or night, with the nearest fit man of that seat.
        foreach (var l in state.Letters.Where(l => l.RiderId == null && IsUrgent(l)))
        {
            if (SeatCenter(l.To) is not V3 dest || SeatCenter(l.From) is not V3 src) continue;
            var k = free.Where(k => HomeSeatOf(state.Knights[k.EntityId]) == l.From && state.Knights[k.EntityId].Adult && k.Pos.HorizontalDistanceTo(src) < 60)
                .OrderBy(k => k.Pos.HorizontalDistanceTo(src)).FirstOrDefault();
            if (k == null) continue;
            Assign(result, k.EntityId, SendRider(l, k, dest, now));
            free.Remove(k);
        }
    }

    private bool IsUrgent(Letter l) => l.Items.Any(id => state.NewsItems.TryGetValue(id, out var n) && n.Kind is "attack" or "muster" or "summons");

    private Order SendRider(Letter letter, KnightState k, V3 dest, double now)
    {
        letter.RiderId = k.EntityId;
        var bag = CarriedBy(k.EntityId);
        foreach (var id in letter.Items) if (KnownAt(letter.From).TryGetValue(id, out var h)) bag[id] = h.Copy(now);
        CarryBirds(letter.From, letter.To);
        bool urgent = IsUrgent(letter);
        D.Note($"{state.Knights[k.EntityId].Styled} rides for {SeatName(letter.To)} with a letter.");
        return new Order { Kind = OrderKind.MoveTo, Target = dest, Mounted = true, Priority = urgent ? 7 : 3, Reason = $"carry a letter to {SeatName(letter.To)}" };
    }

    /// <summary>Riders for ordinary letters: a job like any other, for a man of the writing seat.</summary>
    private void PlanLetterRiders(double now, List<KnightState> alive, List<Job> jobs)
    {
        if (!NewsSettings.Enabled) return;
        // Riders for unsent letters.
        foreach (var l in state.Letters.Where(l => l.RiderId != -1))
        {
            if (l.RiderId is long r && alive.Any(k => k.EntityId == r) && current.TryGetValue(r, out var o) && o.Reason.StartsWith("carry a letter")) continue;
            l.RiderId = null;
            if (SeatCenter(l.To) is not V3 dest) continue;
            var letter = l; bool urgent = IsUrgent(l);
            jobs.Add(new Job { Label = $"Ride with a letter to {SeatName(l.To)}", Priority = urgent ? 7 : 4, Slots = 1, Fief = l.From == Motherhouse ? null : l.From,
                Affinity = t => 0.5 + t.Discipline * 0.4 + t.Courage * 0.2, PracticeKey = "patrol",
                CanDo = k => state.Knights[k.EntityId].Adult && Knights.Family.Confined(state.Knights[k.EntityId], now, Families) == false,
                Make = k => SendRider(letter, k, dest, now) });
        }
    }

    private bool Worth(NewsItem n, string to, V3 toCenter, double now)
    {
        if (now - n.SeenDays > NewsSettings.StaleDays / 2) return false;
        return n.Kind switch
        {
            "attack" => true,
            "muster" => to != Motherhouse,
            "summons" => to == n.Place,
            _ => n.Count >= 3 || n.Pos.HorizontalDistanceTo(toCenter) < 120 || (to == Motherhouse && D.IsHated(n.Group))
        };
    }

    private string Describe(Heard h)
    {
        if (!state.NewsItems.TryGetValue(h.Id, out var n)) return "";
        return n.Kind switch
        {
            "attack" => $"{SeatName(n.Place)} is attacked by the {n.Group}",
            "muster" => $"the host is called to {SeatName(n.Place)}",
            "summons" => $"{SeatName(n.Place)} is asked for men against {h.Count} of the {n.Group}",
            _ => $"{h.Count} of the {n.Group} near {Where(h.Pos)}"
        };
    }

    /// <summary>A rider or porter going from one seat to another takes two of the home loft's birds, to fly news back.</summary>
    private void CarryBirds(string from, string to)
    {
        if (!NewsSettings.MessengerBirds) return;
        var home = state.Lofts.FirstOrDefault(l => l.Seat == from && l.Done);
        var there = state.Lofts.FirstOrDefault(l => l.Seat == to && l.Done);
        if (home == null || there == null || home.Birds < 3) return; // keep a breeding pair
        int n = Math.Min(2, home.Birds - 2);
        home.Birds -= n;
        there.Holding[from] = there.Holding.GetValueOrDefault(from) + n;
    }

    /// <summary>A battle at a seat is news there at once, and the seat writes for help.</summary>
    private void NoteAttacks(WorldSnapshot snap)
    {
        if (marshal.Current is not Battle b) return;
        var (seat, c) = Seats().OrderBy(s => s.Center.HorizontalDistanceTo(b.Anchor)).FirstOrDefault();
        if (seat == null || c.HorizontalDistanceTo(b.Anchor) > 50) return;
        if (state.NewsItems.Values.Any(n => n.Kind == "attack" && n.Place == seat && snap.TotalDays - n.SeenDays < 0.5)) return;
        var group = snap.Sightings.Where(s => s.Stance is Stance.Unclean).GroupBy(s => s.GroupKey).OrderByDescending(g => g.Count()).FirstOrDefault();
        var n = new NewsItem { Id = ++state.LastNewsId, Kind = "attack", Place = seat, Group = group?.Key ?? "enemy", Pos = b.Anchor, Count = group?.Count() ?? 0, SeenDays = snap.TotalDays };
        state.NewsItems[n.Id] = n;
        ApplyAtSeat(seat, n, new Heard { Id = n.Id, Pos = n.Pos, Count = n.Count, Seen = n.SeenDays }, snap.TotalDays);
        // The motherhouse also calls the fiefs' men to it.
        if (seat == Motherhouse)
        {
            var m = new NewsItem { Id = ++state.LastNewsId, Kind = "muster", Place = Motherhouse, Group = n.Group, Pos = b.Anchor, Count = n.Count, SeenDays = snap.TotalDays };
            state.NewsItems[m.Id] = m;
            ApplyAtSeat(Motherhouse, m, new Heard { Id = m.Id, Pos = m.Pos, Count = m.Count, Seen = m.SeenDays }, snap.TotalDays);
        }
    }

    /// <summary>Dovecotes: one at the motherhouse and at each fief once its motte stands; trapped wild birds, fed from the stores.</summary>
    private void PlanLofts(WorldSnapshot snap, List<Job> jobs, ThinkResult result)
    {
        var nr = NewsSettings;
        if (!nr.Enabled || !nr.MessengerBirds || lastTerrain == null) return;
        double now = snap.TotalDays;
        foreach (var (seat, c) in Seats().ToList())
        {
            int stage = seat == Motherhouse ? state.CompletedStage : state.Fiefs.First(f => f.Name == seat).CompletedStage;
            if (stage < 2 || state.Lofts.Any(l => l.Seat == seat)) continue;
            var at = new BlockPos3((int)Math.Round(c.X) - 7, (int)c.Y, (int)Math.Round(c.Z) + 7);
            state.Lofts.Add(new Loft { Seat = seat, Center = at, Layout = CastlePlanner.Dovecote(at, lastTerrain.GroundY), LastBredDays = now, LastFedDays = now });
            D.Note($"A dovecote is planned at {SeatName(seat)}.");
        }
        state.Lofts.RemoveAll(l => l.Seat != Motherhouse && state.Fiefs.All(f => f.Name != l.Seat));
        foreach (var l in state.Lofts)
        {
            string? fief = l.Seat == Motherhouse ? null : l.Seat;
            if (!l.Done)
            {
                if (!PlanPlacements(l.Layout.Placements, $"dovecote at {SeatName(l.Seat)}", 1.8, snap, jobs, $"Build the dovecote at {SeatName(l.Seat)}",
                        fief != null ? FiefStockOrNull(snap, fief) : null))
                { l.Done = true; D.Note($"The dovecote at {SeatName(l.Seat)} stands."); }
                if (fief != null) foreach (var j in jobs.Where(j => j.Label.Contains($"dovecote at {l.Seat}") && j.Fief == null)) j.Fief = fief;
                continue;
            }
            int all = l.Birds + l.Holding.Values.Sum();
            // Feed.
            if (all > 0) result.BirdFeed.Add((l.Seat, all * nr.BirdFeedPerDay * Math.Max(0, now - l.LastFedDays)));
            l.LastFedDays = now;
            // Breed (only a loft's own birds at home breed).
            if (l.Birds >= 2 && l.Birds < nr.MaxBirdsPerLoft && now - l.LastBredDays > nr.BirdBreedDays) { l.Birds++; l.LastBredDays = now; }
            else if (l.Birds < 2) l.LastBredDays = now;
            // Trap a wild pair to start the loft.
            if (l.Birds < 2)
            {
                var c = l.Center.Center; var loft = l;
                jobs.Add(new Job { Label = $"Forage: trap wild doves for {SeatName(l.Seat)}", Priority = 1.7, Slots = 1, Fief = fief, Where = c, PracticeKey = "hunt",
                    Affinity = t => 0.4 + t.Curiosity * 0.4 + t.Diligence * 0.2,
                    Make = _ => new Order { Kind = OrderKind.Patrol, Target = c, Waypoints = Ring(c, 30, 6), Reason = $"trap wild doves for {SeatName(loft.Seat)}" } });
            }
        }
    }

    /// <summary>The stores could not feed the dovecotes: half the birds starve or fly off.</summary>
    public void BirdsStarve()
    {
        foreach (var l in state.Lofts)
        {
            l.Birds /= 2;
            foreach (var k in l.Holding.Keys.ToList()) l.Holding[k] /= 2;
        }
        D.Note("There was no grain for the doves. Half the birds are gone.");
    }

    /// <summary>Doves trapped: the trapper finished his round without failing.</summary>
    private void CountTrappedDoves(WorldSnapshot snap)
    {
        foreach (var k in snap.Knights.Where(k => k.JobFinishedOrFailed && k.LastJobFailure == null))
            if (current.TryGetValue(k.EntityId, out var o) && o.Reason.StartsWith("trap wild doves for "))
            {
                var seatName = o.Reason["trap wild doves for ".Length..];
                var loft = state.Lofts.FirstOrDefault(l => SeatName(l.Seat) == seatName);
                if (loft != null && loft.Birds < 2) { loft.Birds += 2; D.Note($"A pair of wild doves is trapped for the dovecote at {seatName}."); }
                current.Remove(k.EntityId);
            }
    }

    private Dictionary<string, int>? FiefStockOrNull(WorldSnapshot snap, string fief) => snap.FiefStock.TryGetValue(fief, out var s) ? s : null;

    private static List<V3> Ring(V3 c, double r, int n) =>
        Enumerable.Range(0, n).Select(i => c + new V3(Math.Cos(i * 2 * Math.PI / n) * r, 0, Math.Sin(i * 2 * Math.PI / n) * r)).ToList();
}

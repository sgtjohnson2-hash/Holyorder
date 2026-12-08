using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Strategy;

/// <summary>A rite with a time, a place, people at its centre and words to be said.</summary>
public sealed class Ceremony
{
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public double DueDays { get; set; }
    public V3 Place { get; set; }
    public List<long> Principals { get; set; } = new();
    public long? OfficiantId { get; set; }
    /// <summary>Everyone free at home attends (great rites, holy-day services); otherwise family, lord and friends.</summary>
    public bool AllNear { get; set; }
    public List<string> Lines { get; set; } = new();
    public int Spoken { get; set; }
    public double StartedRealSeconds { get; set; } = -1;
    /// <summary>Rank to give when it's done ("Knight", "Priest", "Bishop"), for rites that make someone something.</summary>
    public string? Confers { get; set; }
}

/// <summary>A day of the Order's own calendar (the faith of the Ashen Sun is invented for this mod).</summary>
public sealed record HolyDay(string Name, string Kind, string Sermon);

public sealed partial class GrandMaster
{
    /// <summary>The Order's year (months and days as the server's calendar counts them). Kind: Feast, Fast or Vigil.</summary>
    public static HolyDay? HolyDayOn(int month, int day, int daysPerMonth, int foundedMonth, int foundedDay)
    {
        int last = Math.Max(1, daysPerMonth);
        if (month == foundedMonth && day == foundedDay) return new("Feast of the First Banner", "Feast", "On this day our banner was planted and the first fire lit. Remember the founders.");
        return (month, day) switch
        {
            (1, 1) => new("Kindling Day", "Feast", "The sun is kindled anew. As it rises from the ash, so do we."),
            (3, 5) => new("Day of Cinders", "Fast", "We are ash and to ash we go. Fast, and remember what burns away."),
            (5, 3) => new("Watch of Saint Odo", "Vigil", "Odo held the gate alone through the long night. Keep watch as he did."),
            (6, _) when day == last => new("Midsummer Blaze", "Feast", "The sun stands highest. Give thanks for its strength in our arms."),
            (9, 5) => new("Harvest Home", "Feast", "The fields have given. Bless the hands that reaped them."),
            (11, 1) => new("Night of the Fallen", "Vigil", "We read the names of those who fell this year. The sun remembers them."),
            (12, _) when day == last => new("Longest Night", "Vigil", "The dark is deepest before the kindling. Hold fast."),
            _ => null
        };
    }

    private HolyDay? today;
    private bool feastGiven;
    private int lastHolyDayIndex = -1;

    /// <summary>Where the faithful gather: the cathedral, else the church, else the chapel, else the banner at home.</summary>
    private V3? AltarPos(KnightProfile? p = null)
    {
        if (p?.FiefName != null && FiefOf(p) is Fief f && f.CompletedStage >= 3) return f.Center.Center; // the fief hall
        V3? Done(List<CastleStage> stages, int doneIndex) =>
            stages.Count > 0 && doneIndex >= stages.Count - 1 ? stages.SelectMany(s => s.Placements).FirstOrDefault(x => x.Material == Material.Altar)?.Pos.Center : null;
        if (Done(state.Cathedral, state.CathedralStage) is V3 c) return c;
        if (state.Church != null && state.ChurchDone) return state.Church.Placements.FirstOrDefault(x => x.Material == Material.Altar)?.Pos.Center;
        if (state.CompletedStage >= 6) return state.Layout[6].Placements.FirstOrDefault(x => x.Material == Material.Altar)?.Pos.Center;
        return HomeV;
    }

    private KnightProfile? Officiant(bool great)
    {
        var bishop = state.Knights.Values.FirstOrDefault(p => p.Clergy == ClergyRank.Bishop);
        if (great && bishop != null) return bishop;
        return state.Knights.Values.FirstOrDefault(p => p.Office == Office.Chaplain)
               ?? state.Knights.Values.FirstOrDefault(p => p.Clergy >= ClergyRank.Priest)
               ?? bishop
               ?? (state.GrandMasterId is long gm && state.Knights.TryGetValue(gm, out var g) ? g : null);
    }

    /// <summary>Puts a rite on the calendar at the next mid-morning (10:00), or at the given hour.</summary>
    private void Schedule(string kind, string title, IEnumerable<long> principals, bool great, bool allNear, List<string> lines, string? confers = null, double hour = 10, V3? place = null)
    {
        double now = currentDayExact;
        double due = Math.Floor(now) + hour / 24.0;
        if (due < now + 0.02) due += 1;
        var off = Officiant(great);
        state.Ceremonies.Add(new Ceremony { Kind = kind, Title = title, DueDays = due, Place = place ?? AltarPos() ?? V3.Zero, Principals = principals.ToList(),
            OfficiantId = off?.EntityId, AllNear = allNear, Lines = lines, Confers = confers });
    }

    // ---------------------------------------------------------------- events that call for a rite

    private Dictionary<long, (Estate Estate, long? Spouse)> before = new();

    private void NoteBefore() => before = state.Knights.ToDictionary(kv => kv.Key, kv => (kv.Value.Estate, kv.Value.SpouseId));

    /// <summary>After the estates and families have moved: dubbings for new knights, weddings for new couples, envy of the passed-over.</summary>
    private void RitesForChanges()
    {
        var gm = state.GrandMasterId is long g && state.Knights.TryGetValue(g, out var gp) ? gp : null;
        foreach (var p in state.Knights.Values)
        {
            if (!before.TryGetValue(p.EntityId, out var was)) continue;
            if (p.Estate == Estate.Knight && was.Estate != Estate.Knight && was.Estate != Estate.Noble)
            {
                var off = Officiant(true);
                Schedule("Dubbing", $"the dubbing of {p.FirstName}", new[] { p.EntityId }, great: true, allNear: true, new List<string>
                {
                    $"{p.FirstName} {p.Surname}, you have kept the vigil of arms. Kneel.",
                    "Do you swear to keep the fire, to shield the weak of this Order, and never to give ground to the unclean?",
                    "I swear it, on the ash and the flame.",
                    $"Then rise, {(p.Female ? "Dame" : "Sir")} {p.Name}. Be brave. Be true. Be burning.",
                }, confers: "Knight");
                p.Renown += 5;
                // The passed-over: senior squires and men-at-arms of zeal resent it.
                foreach (var rival in state.Knights.Values.Where(x => x.Estate is Estate.Squire or Estate.Sergeant && x.Adult && x.EstateSinceDays < p.EstateSinceDays - 1 && x.Traits.Zeal > 0.6))
                    Social.Bond(state.Knights, rival.EntityId, p.EntityId, -8);
            }
            if (p.SpouseId is long sp && was.Spouse == null && !p.Female && state.Knights.TryGetValue(sp, out var wife))
            {
                bool noble = p.Estate.IsLord() || wife.Estate.IsLord();
                Schedule("Wedding", $"the wedding of {p.FirstName} and {wife.FirstName}", new[] { p.EntityId, sp }, great: noble, allNear: noble, new List<string>
                {
                    $"We stand before the fire to join {p.FirstName} and {wife.FirstName}.",
                    "Two embers kept together do not go out. Will you keep each other's fire?",
                    "We will.",
                    "Then the sun sees you wed. Go in its light.",
                }, hour: 16);
                Social.Bond(state.Knights, p.EntityId, sp, 60);
                // Houses joined by marriage draw together.
                HouseTie(p.Surname, PrevSurname(wife), 25, $"the marriage of {p.FirstName} and {wife.FirstName}");
            }
        }
    }

    /// <summary>The family a wife was born into: her father's family name, if he is in the rolls.</summary>
    private string PrevSurname(KnightProfile wife) =>
        wife.MaidenSurname ?? (wife.FatherId is long f && state.Knights.TryGetValue(f, out var father) ? father.Surname : wife.Surname);

    /// <summary>Alliance (+) or rivalry (-) between two houses. Announced when it crosses ±30.</summary>
    private void HouseTie(string a, string b, int delta, string why)
    {
        if (a == b || !state.Houses.ContainsKey(a) || !state.Houses.ContainsKey(b)) return;
        string key = Social.HouseKey(a, b);
        int old = state.HouseRelations.TryGetValue(key, out int v) ? v : 0;
        int now = Math.Clamp(old + delta, -100, 100);
        state.HouseRelations[key] = now;
        if (old < 30 && now >= 30) D.Note($"House {a} and House {b} are allied, after {why}.");
        if (old > -30 && now <= -30) D.Note($"House {a} and House {b} are rivals now, after {why}.");
    }

    private int HouseStanding(KnightProfile a, KnightProfile b) =>
        state.HouseRelations.TryGetValue(Social.HouseKey(a.MaidenSurname ?? a.Surname, b.MaidenSurname ?? b.Surname), out int v) ? v : 0;

    // ---------------------------------------------------------------- clergy and church building

    /// <summary>
    /// The clergy grow with the Order: one priest for the motherhouse, one for the village church, one for each fief
    /// hall, and the bishop once the cathedral stands. The pious and unmarried are taken as acolytes, ordained after
    /// three days of learning the rites.
    /// </summary>
    private void PlanClergy(double now)
    {
        int needed = 1 + (state.ChurchDone ? 1 : 0) + state.Fiefs.Count(f => f.CompletedStage >= 3) + (CathedralDone ? 2 : 0);
        int clergy = state.Knights.Values.Count(p => p.Clergy != ClergyRank.None);
        if (clergy < needed && state.Knights.Count >= 6)
        {
            var cand = state.Knights.Values.Where(p => p.Adult && p.SpouseId == null && p.Clergy == ClergyRank.None && !p.Estate.IsLord()
                                                       && p.Office == Office.None && p.Traits.Piety >= 0.6 && p.EntityId != state.GrandMasterId)
                .OrderByDescending(p => p.Traits.Piety + p.Traits.Diligence * 0.3).FirstOrDefault();
            if (cand != null)
            {
                cand.Clergy = ClergyRank.Acolyte;
                cand.ClergySinceDays = now;
                cand.ServesKnightId = null;
                D.Note($"{cand.FirstName} {cand.Surname} leaves {(cand.Estate == Estate.Serf ? "the fields" : "arms")} to learn the rites of the Ashen Sun.");
            }
        }
        foreach (var a in state.Knights.Values.Where(p => p.Clergy == ClergyRank.Acolyte && now - p.ClergySinceDays >= 3).ToList())
        {
            if (state.Ceremonies.Any(c => c.Principals.Contains(a.EntityId) && c.Kind == "Ordination")) continue;
            Schedule("Ordination", $"the ordination of {a.FirstName}", new[] { a.EntityId }, great: true, allNear: false, new List<string>
            {
                $"{a.FirstName}, you have learned the hours and the rites. Will you tend the fire for all who come to it?",
                "I will tend it.",
                $"Then take the ash upon your brow. You are a priest of the Ashen Sun.",
            }, confers: "Priest");
        }
        if (CathedralDone && !state.Knights.Values.Any(p => p.Clergy == ClergyRank.Bishop) && !state.Ceremonies.Any(c => c.Kind == "Consecration"))
        {
            var senior = state.Knights.Values.Where(p => p.Clergy == ClergyRank.Priest).OrderByDescending(p => p.Office == Office.Chaplain).ThenBy(p => p.ClergySinceDays).FirstOrDefault();
            if (senior != null)
                Schedule("Consecration", $"the consecration of {senior.FirstName} as bishop", new[] { senior.EntityId }, great: false, allNear: true, new List<string>
                {
                    "The great house of the Ashen Sun is raised, and it must have a shepherd.",
                    $"{senior.FirstName}, take the seat of this cathedral. Keep the fire for the whole Order.",
                    "I take it, and I will keep it.",
                }, confers: "Bishop");
        }
        // Each priest tends a church, a chapel or a fief hall: the fief's priest goes to live there.
        foreach (var f in state.Fiefs.Where(f => f.CompletedStage >= 3))
            if (!state.Knights.Values.Any(p => p.FiefName == f.Name && p.Clergy >= ClergyRank.Priest))
            {
                var spare = state.Knights.Values.Where(p => p.Clergy == ClergyRank.Priest && p.FiefName == null && p.Office != Office.Chaplain).FirstOrDefault();
                if (spare != null) { spare.FiefName = f.Name; D.Note($"{spare.Styled} goes to serve the hall at {f.Name}."); }
            }
    }

    private bool CathedralDone => state.Cathedral.Count > 0 && state.CathedralStage >= state.Cathedral.Count - 1;

    /// <summary>The village church once the village has a few houses; the cathedral, a long stone work, once the Order is great.</summary>
    private void PlanFaithBuildings(WorldSnapshot snap, List<Job> jobs)
    {
        if (state.Home == null || lastTerrain == null) return;
        int cottages = state.Village.Count(h => h.Placements.All(p => state.Placed.Contains(FactionState.Key(p.Pos))));
        if (!state.ChurchDone && state.CompletedStage >= 2 && cottages >= 3)
        {
            state.Church ??= CastlePlanner.Church(state.Home.Value, lastTerrain.GroundY, state.GateDirection, state.Knights.Count);
            if (!PlanPlacements(state.Church.Placements, $"church of {state.VillageName}", 2.6, snap, jobs, "Build the village church"))
            {
                state.ChurchDone = true;
                D.Note($"The church of {state.VillageName} is finished.");
                Schedule("Consecration of the church", $"the hallowing of the church of {state.VillageName}", Array.Empty<long>(), great: true, allNear: true, new List<string>
                {
                    "We hallow this house to the Ashen Sun. Let its fire never fail.",
                    $"Let {state.VillageName} come here to be wed, to be named, and to be mourned.",
                });
            }
            return;
        }
        if (!state.ChurchDone || state.CompletedStage < 6 || state.Knights.Count < 25) return;
        if (state.Cathedral.Count == 0)
        {
            state.Cathedral = CastlePlanner.Cathedral(state.Home.Value, lastTerrain.GroundY, state.GateDirection, state.Knights.Count);
            D.Note("The Grand Master resolves to raise a cathedral to the Ashen Sun. It will be the work of years.");
        }
        int next = state.CathedralStage + 1;
        if (next >= state.Cathedral.Count) return;
        var stage = state.Cathedral[next];
        if (!PlanPlacements(stage.Placements, stage.Name.ToLowerInvariant(), 2.0, snap, jobs, $"Build the {stage.Name.ToLowerInvariant()}"))
        {
            state.CathedralStage = next;
            D.Note(next == state.Cathedral.Count - 1 ? "The cathedral is finished. The Order has a bishop's seat." : $"The {stage.Name.ToLowerInvariant()} is finished.");
            if (next == state.Cathedral.Count - 1)
                Schedule("Consecration of the cathedral", "the hallowing of the cathedral", Array.Empty<long>(), great: false, allNear: true, new List<string>
                {
                    "Stone on stone, year on year, the brothers raised this house.",
                    "We hallow it to the Ashen Sun, and set here the seat of the Order's bishop.",
                });
        }
    }

    // ---------------------------------------------------------------- the day: hours, holy days, feasts, rites

    /// <summary>
    /// The hours of the Ashen Sun: Kindling at dawn (everyone not on guard), Zenith at noon and Embers at dusk (the
    /// clergy; on holy days everyone at Embers), Vigil at night (the clergy). Rites and holy-day services. Returns true
    /// if the hour takes the whole Order (the caller stops planning work).
    /// </summary>
    private bool KeepTheDay(WorldSnapshot snap, List<KnightState> free, ThinkResult result)
    {
        double now = snap.TotalDays, h = snap.HourOfDay;
        // Holy day of the Order's calendar.
        int dpm = Math.Max(1, snap.DaysPerMonth);
        int month = snap.DayOfYear / dpm + 1, dom = snap.DayOfYear % dpm + 1;
        if (state.FoundedDays >= 0 && state.FoundedMonth == 0)
        {
            // The founding's place in the year, from the calendar's offset between total days and day of year.
            int dpy = dpm * 12;
            int offset = ((snap.DayOfYear - (int)Math.Floor(now) % dpy) % dpy + dpy) % dpy;
            int fdoy = ((int)Math.Floor(state.FoundedDays) + offset) % dpy;
            state.FoundedMonth = fdoy / dpm + 1; state.FoundedDayOfMonth = fdoy % dpm + 1;
        }
        // Holy days are kept once the Order is settled (the ringwork stands); a camp in the wild works every day it can.
        today = state.CompletedStage >= 1 ? HolyDayOn(month, dom, dpm, state.FoundedMonth, state.FoundedDayOfMonth) : null;
        if (today != null && today.Name == "Feast of the First Banner" && now - state.FoundedDays < 2) today = null; // not on the day itself
        int dayIndex = (int)Math.Floor(now);
        if (dayIndex != lastHolyDayIndex)
        {
            lastHolyDayIndex = dayIndex;
            feastGiven = false;
            if (today != null && state.Home != null)
            {
                D.Note($"{today.Name}. {(today.Kind == "Fast" ? "The Order fasts." : today.Kind == "Vigil" ? "The Order keeps vigil." : "The Order feasts.")}");
                var lines = new List<string> { $"Brothers and sisters, this is {today.Name}.", today.Sermon };
                if (today.Name == "Night of the Fallen")
                    lines.AddRange(state.People.Values.Where(p => p.DiedDays is double d && now - d < 120).Take(12).Select(p => $"We remember {p.HighestStyle ?? p.Name}."));
                Schedule("Service", $"the service of {today.Name}", Array.Empty<long>(), great: true, allNear: true, lines, hour: 10);
            }
        }

        bool busy = RunCeremonies(snap, free, result);

        var clergy = free.Where(k => state.Knights[k.EntityId].Clergy != ClergyRank.None).ToList();
        string? hour = h is >= 6 and < 6.5 ? "Kindling" : h is >= 12 and < 12.3 ? "Zenith" : h is >= 18 and < 18.5 ? "Embers" : h is >= 22 and < 22.5 ? "Vigil" : null;
        if (hour == null) return busy;
        bool everyone = hour == "Kindling" && AltarPos() != HomeV || (hour == "Embers" && today != null);
        var who = everyone ? free.Where(k => !guardRoster.Contains(k.EntityId)).ToList() : clergy;
        foreach (var k in who)
        {
            var p = state.Knights[k.EntityId];
            if (AltarPos(p) is not V3 altar) continue;
            if (!IsBusyWith(k, OrderKind.MoveTo)) Assign(result, k.EntityId, new Order { Kind = OrderKind.MoveTo, Target = altar, Reason = $"the hour of {hour}" });
        }
        free.RemoveAll(k => who.Contains(k));
        // The feast: at Embers on a feast day, if the stores can bear it. The mod pays the food and feeds them.
        if (hour == "Embers" && today?.Kind == "Feast" && !feastGiven)
        {
            feastGiven = true;
            result.Feast.AddRange(who.Select(k => k.EntityId));
            MindsOnFeast(who.Select(k => k.EntityId));
            var guests = who.Select(k => state.Knights[k.EntityId]).ToList();
            for (int i = 0; i < Math.Min(20, guests.Count * 2); i++)
            {
                var a = guests[rng.Next(guests.Count)]; var b = guests[rng.Next(guests.Count)];
                if (a == b) continue;
                Social.Bond(state.Knights, a.EntityId, b.EntityId, Social.Meeting(a, b, rng));
            }
            // The chaplain makes peace between those who quarrel.
            var peacemaker = guests.FirstOrDefault(g => g.Clergy >= ClergyRank.Priest);
            if (peacemaker != null)
                foreach (var g in guests)
                    foreach (var (other, v) in g.Bonds.Where(b => b.Value <= Social.Grudge).ToList())
                        if (guests.Any(x => x.EntityId == other))
                        {
                            Social.Bond(state.Knights, g.EntityId, other, 10);
                            D.Note($"At the feast {peacemaker.Styled} makes peace between {g.FirstName} and {state.Knights[other].FirstName}.");
                        }
            D.Note($"The {today.Name} feast: {who.Count} sit at table.");
        }
        return everyone || busy;
    }

    /// <summary>Gathers the people for any rite due now and speaks its words in turn. Returns true while a great rite is on.</summary>
    private bool RunCeremonies(WorldSnapshot snap, List<KnightState> free, ThinkResult result)
    {
        double now = snap.TotalDays;
        bool great = false;
        foreach (var c in state.Ceremonies.ToList())
        {
            if (c.Spoken >= c.Lines.Count && now > c.DueDays + 0.25 / 24) { Complete(c, snap); state.Ceremonies.Remove(c); continue; }
            if (now > c.DueDays + 6.0 / 24) { Complete(c, snap); state.Ceremonies.Remove(c); continue; } // never gathered (war): done quietly
            if (now < c.DueDays - 0.5 / 24) continue;
            if (marshal.Current != null) continue; // war first
            var principals = c.Principals.ToHashSet();
            var family = state.Knights.Values.Where(p => principals.Any(x => p.SpouseId == x || p.FatherId == x || p.MotherId == x
                || (state.Knights.TryGetValue(x, out var px) && (px.FatherId == p.EntityId || px.MotherId == p.EntityId || px.ServesKnightId == p.EntityId || px.BondWith(p.EntityId) >= Social.Friend))))
                .Select(p => p.EntityId).ToHashSet();
            var attend = free.Where(k => principals.Contains(k.EntityId) || k.EntityId == c.OfficiantId || family.Contains(k.EntityId)
                                         || (c.AllNear && !guardRoster.Contains(k.EntityId) && k.Pos.HorizontalDistanceTo(c.Place) < 80)).ToList();
            foreach (var k in attend)
                if (!IsBusyWith(k, OrderKind.MoveTo)) Assign(result, k.EntityId, new Order { Kind = OrderKind.MoveTo, Target = c.Place, Reason = $"attend {c.Title}" });
            free.RemoveAll(k => attend.Contains(k));
            great |= c.AllNear;
            if (now < c.DueDays) continue;
            if (c.StartedRealSeconds < 0) c.StartedRealSeconds = snap.RealSeconds;
            // One line every 8 seconds, by the officiant (or a principal for the answers).
            while (c.Spoken < c.Lines.Count && snap.RealSeconds - c.StartedRealSeconds >= c.Spoken * 8)
            {
                string line = c.Lines[c.Spoken];
                bool answer = line.StartsWith("I ") || line.StartsWith("We will") || line.StartsWith("I swear");
                long? speaker = answer && c.Principals.Count > 0 ? c.Principals[0] : c.OfficiantId;
                if (speaker is long sp && attend.Any(k => k.EntityId == sp)) result.Speech.Add((sp, line));
                c.Spoken++;
            }
        }
        return great;
    }

    private void Complete(Ceremony c, WorldSnapshot snap)
    {
        foreach (var id in c.Principals)
        {
            if (!state.Knights.TryGetValue(id, out var p)) continue;
            p.Renown += 3;
            switch (c.Confers)
            {
                case "Priest": p.Clergy = ClergyRank.Priest; p.ClergySinceDays = snap.TotalDays; D.Note($"{p.FirstName} {p.Surname} is ordained priest."); break;
                case "Bishop":
                    p.Clergy = ClergyRank.Bishop; p.Title = "Bishop of the Ashen Sun"; p.FiefName = null;
                    if (p.Office == Office.Chaplain) p.Office = Office.None;
                    D.Note($"{p.FirstName} {p.Surname} is consecrated bishop and takes the cathedral seat.");
                    break;
            }
            if (c.OfficiantId is long o) Social.Bond(state.Knights, id, o, 4);
        }
        if (c.Spoken > 0) D.Note($"{char.ToUpper(c.Title[0])}{c.Title[1..]} is done.");
    }

    /// <summary>A death is mourned: a funeral at the altar for the household and friends; the whole Order for a lord or cleric.</summary>
    private void Mourn(KnightProfile dead, string cause)
    {
        bool great = dead.Estate.IsLord() || dead.Clergy != ClergyRank.None || dead.EntityId == state.GrandMasterId;
        var mourners = state.Knights.Values.Where(p => p.SpouseId == dead.EntityId || p.FatherId == dead.EntityId || p.MotherId == dead.EntityId
                                                     || dead.FatherId == p.EntityId || dead.MotherId == p.EntityId || p.BondWith(dead.EntityId) >= Social.Friend).Select(p => p.EntityId).ToList();
        foreach (var m in mourners.Where(m => state.Knights[m].BondWith(dead.EntityId) >= 60)) D.Note($"{state.Knights[m].FirstName} grieves for {dead.FirstName}.");
        Schedule("Funeral", $"the funeral of {dead.FirstName} {dead.Surname}", mourners.Take(1), great: great, allNear: great, new List<string>
        {
            $"{dead.Styled} has gone into the fire before us{(cause.Length > 0 ? ", " + cause : "")}.",
            "What was ash returns to ash. What was flame returns to the sun.",
            $"We will remember {dead.FirstName}.",
        }, hour: 17);
    }
}

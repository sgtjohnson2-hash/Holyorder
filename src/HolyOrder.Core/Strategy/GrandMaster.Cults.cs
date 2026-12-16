using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>A secret fellowship among the Order's own people, worshipping what the Church forbids.</summary>
public sealed class Cult
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>"blight" (the Murmur), "lore" (forbidden knowledge), "heresy" (of the Ashen Sun), "saint" (a dead holy one),
    /// "beast" (a great creature seen near), "prophet" (a living preacher).</summary>
    public string Kind { get; set; } = "";
    /// <summary>What they hold sacred, in words.</summary>
    public string Object { get; set; } = "";
    public long FounderId { get; set; }
    public long? LeaderId { get; set; }
    public HashSet<long> Members { get; set; } = new();
    /// <summary>Members the Church has a name for (seen at a rite, reported, or named under questioning).</summary>
    public HashSet<long> Known { get; set; } = new();
    public double FoundedDays { get; set; }
    public V3? MeetingSpot { get; set; }
    public double LastRiteDays { get; set; }
    public double RiteNightDays { get; set; } = -1;
    public int Rites { get; set; }
    /// <summary>How much the Church suspects. 0..100; an inquiry opens at 50.</summary>
    public double Suspicion { get; set; }
    /// <summary>A saint's cult the Church has sanctioned: open devotion, no longer hunted.</summary>
    public bool Approved { get; set; }
    /// <summary>A saint's cult: the saint's house, whose name gains by a sanctioned devotion.</summary>
    public string? SaintSurname { get; set; }
    public bool Ended { get; set; }
    public List<string> History { get; set; } = new();
}

public sealed class CultRules
{
    public bool Enabled = true;
    /// <summary>Daily chance a cult forms when its conditions hold (per kind). Rare: most years see none.</summary>
    public double FormChancePerDay = 0.02;
    /// <summary>Below 0 = no limit.</summary>
    public int MaxCults = -1;
    /// <summary>Days between rites.</summary>
    public double RiteEveryDays = 7;
    /// <summary>Daily chance each member tries to draw in a friend.</summary>
    public double RecruitChancePerDay = 0.15;
    /// <summary>Creature codes (globs) that can draw worshippers when seen near the Order: great beasts from other mods.</summary>
    public List<string> BeastCodes = new() { "*dragon*", "*wyvern*", "*drake*", "*wyrm*", "*leviathan*" };
}

/// <summary>A holy one who died: the seed of a saint's cult.</summary>
public sealed class Venerable
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Surname { get; set; } = "";
    public double DiedDays { get; set; }
    public bool Martyr { get; set; }
    public bool Clergy { get; set; }
}

/// <summary>
/// Cults form among the people, never on a schedule: a curious, faithless man near the Murmur comes to hear a god in
/// it; a zealot who hates the priests preaches the true fire; the mourners of a holy one pray to her instead of for
/// her; a great beast seen near the walls gets offerings; a fiery commoner preaches in a hungry year. They draw in their
/// friends in secret (one who refuses may report them), meet by night at a hidden spot (they really walk there, and a
/// watchman nearby really sees them), and act on what they believe. The Church watches; at enough suspicion it opens
/// an inquiry, the known members are questioned and may name others, and each is judged: penance, exile, or the fire,
/// carried out by the Order's own men. A saint's cult may instead be sanctioned. History: the Cathars and the
/// Albigensian inquisition, the Lollards, the Free Spirit, flagellants, the Münster prophets, local saints' cults.
/// </summary>
public sealed partial class GrandMaster
{
    public CultRules CultSettings { get; } = new();

    private static readonly string[] Heresies =
    {
        "the Pale Ember (the Sun's fire burns in every soul; no priest stands between)",
        "the Penitents of the Last Ember (the world ends in fire; scourge the flesh now)",
        "the Ninefold Ash (the Sun is nine and the Church worships one)",
        "the Sun-Eaters (the Sun is dying and must be fed)"
    };

    private bool InAnyCult(long id) => state.Cults.Any(c => !c.Ended && c.Members.Contains(id));
    private Cult? CultOf(long id) => state.Cults.FirstOrDefault(c => !c.Ended && c.Members.Contains(id));

    /// <summary>A holy one died: the pious who loved him may come to pray to him.</summary>
    private void NoteVenerable(KnightProfile dead, string? killerGroup, double now)
    {
        bool martyr = killerGroup != null && dead.Traits.Piety > 0.6;
        if (dead.Traits.Piety < 0.8 && !martyr) return;
        if (dead.Clergy == ClergyRank.None && dead.Renown < 10 && !martyr) return;
        if (state.Cults.Any(c => c.Kind == "saint" && c.FounderId == dead.EntityId)) return;
        state.Venerable.Add(new Venerable { Id = dead.EntityId, Name = dead.Name, Surname = dead.Surname, DiedDays = now, Martyr = martyr, Clergy = dead.Clergy != ClergyRank.None });
        if (state.Venerable.Count > 12) state.Venerable.RemoveAt(0);
    }

    private void CultsDaily(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        if (!CultSettings.Enabled || state.Home == null) return;
        double now = snap.TotalDays;
        foreach (var c in state.Cults.Where(c => !c.Ended)) c.Members.RemoveWhere(id => !state.Knights.ContainsKey(id));
        foreach (var c in state.Cults.Where(c => !c.Ended && c.Members.Count == 0).ToList()) EndCult(c, now, "it has no members left");
        foreach (var c in state.Cults.Where(c => !c.Ended && (c.LeaderId is not long l || !c.Members.Contains(l))))
            c.LeaderId = c.Members.Select(id => state.Knights[id]).OrderByDescending(p => p.Traits.Zeal + p.Renown / 20.0).First().EntityId;
        foreach (var b in snap.Sightings.Where(s => !s.Tamed && CultSettings.BeastCodes.Any(g => Glob.Match(g, s.Code)) && HomeV is V3 h && s.Pos.HorizontalDistanceTo(h) < 150))
        { state.BeastSeen = b.Code; state.BeastSeenDays = now; state.BeastPos = b.Lair ?? b.Pos; }

        if (now - state.LastCultDays < 1) return;
        double days = state.LastCultDays < 0 ? 1 : Math.Min(5, now - state.LastCultDays);
        state.LastCultDays = now;
        var infected = alive.Where(k => k.Infection > 0.2).Select(k => k.EntityId).ToHashSet();
        FormCults(now, days, infected);
        foreach (var c in state.Cults.Where(c => !c.Ended && !c.Approved).ToList()) Recruit(c, now, days);
        foreach (var c in state.Cults.Where(c => !c.Ended).ToList()) CultAims(c, snap, alive, now);
        Inquisition(snap, now);
    }

    /// <summary>Who could found a cult of each kind, and does one now?</summary>
    private void FormCults(double now, double days, HashSet<long> infected)
    {
        if (CultSettings.MaxCults >= 0 && state.Cults.Count(c => !c.Ended) >= CultSettings.MaxCults) return;
        var people = state.Knights.Values.Where(p => p.Adult && !InAnyCult(p.EntityId) && p.EntityId != state.GrandMasterId).ToList();
        double chance = CultSettings.FormChancePerDay * days;
        double hardTimes = (state.HungryDays > 0.5 ? 1 : 0) + Math.Min(1, state.Intel.Values.Sum(i => i.TimesTheyBeatUs) * 0.2) + (state.Blight.Count > 3 ? 0.5 : 0);

        // The Murmur: the faithless and curious who live near it, the sick most of all.
        if (state.Blight.Values.Any(b => b.Heart || b.Tower || b.Pod) && !state.Cults.Any(c => !c.Ended && c.Kind == "blight"))
        {
            var f = people.Where(p => p.Clergy == ClergyRank.None && (p.Traits.Piety < 0.35 && p.Traits.Curiosity > 0.55 || infected.Contains(p.EntityId) && p.Traits.Piety < 0.6))
                .OrderByDescending(p => (infected.Contains(p.EntityId) ? 1 : 0) + p.Traits.Curiosity - p.Traits.Piety).FirstOrDefault();
            if (f != null && rng.NextDouble() < chance * (infected.Contains(f.EntityId) ? 2 : 1))
                Found("blight", "the Choir of the Murmur", "the Murmur, which they call the Choir that sings under the earth", f, now);
        }
        // Forbidden lore: the very curious who have little faith.
        if (!state.Cults.Any(c => !c.Ended && c.Kind == "lore"))
        {
            var f = people.Where(p => p.Traits.Curiosity > 0.8 && p.Traits.Piety < 0.45).OrderByDescending(p => p.Traits.Curiosity).FirstOrDefault();
            if (f != null && rng.NextDouble() < chance * 0.7)
                Found("lore", $"the Circle of the {(rng.NextDouble() < 0.5 ? "Hidden Lamp" : "Seventh Key")}", "forbidden knowledge: the old powers, the craft the Church calls sorcery", f, now);
        }
        // Heresy: a zealous believer who has turned against the priests, most of all in hard times.
        if (!state.Cults.Any(c => !c.Ended && c.Kind == "heresy"))
        {
            var priests = state.Knights.Values.Where(p => p.Clergy >= ClergyRank.Priest).Select(p => p.EntityId).ToList();
            var f = people.Where(p => p.Traits.Piety > 0.7 && p.Traits.Zeal > 0.7 && p.Clergy <= ClergyRank.Acolyte
                                      && (priests.Count == 0 || priests.Any(c => p.BondWith(c) <= -20) || hardTimes >= 1)).OrderByDescending(p => p.Traits.Zeal).FirstOrDefault();
            if (f != null && rng.NextDouble() < chance * (0.5 + hardTimes))
            {
                string doctrine = Heresies[rng.Next(Heresies.Length)];
                Found("heresy", doctrine[..doctrine.IndexOf(" (", StringComparison.Ordinal)], "a heresy of the Ashen Sun: " + doctrine, f, now);
            }
        }
        // A saint: those who loved a holy one who died pray to him.
        foreach (var v in state.Venerable.Where(v => now - v.DiedDays < 60).ToList())
        {
            var f = people.Where(p => p.BondWith(v.Id) >= 50 && p.Traits.Piety > 0.55).OrderByDescending(p => p.BondWith(v.Id)).FirstOrDefault();
            if (f == null || rng.NextDouble() >= chance * (v.Martyr ? 3 : 1.5)) continue;
            state.Venerable.Remove(v);
            var c = Found("saint", $"the devotion of {v.Name}", $"{v.Name}, {(v.Martyr ? "slain for the faith" : "who died holy")}, whom they call a saint", f, now);
            c.FounderId = v.Id; // the saint, not the first devotee
            c.SaintSurname = v.Surname;
            c.MeetingSpot = AltarPos() ?? HomeV;
        }
        // A great beast seen near: the frightened bring it offerings.
        if (state.BeastSeen != null && now - state.BeastSeenDays < 10 && !state.Cults.Any(c => !c.Ended && c.Kind == "beast"))
        {
            var f = people.Where(p => p.Traits.Courage < 0.35 && p.Traits.Piety < 0.5 || p.Traits.Zeal > 0.8 && p.Traits.Piety < 0.3).OrderBy(p => p.Traits.Courage).FirstOrDefault();
            if (f != null && rng.NextDouble() < chance * 1.5)
                Found("beast", $"the Keepers of the {BeastWord(state.BeastSeen)}", $"the {BeastWord(state.BeastSeen)} seen near our walls, to be appeased", f, now);
        }
        // A prophet: a fiery commoner preaching in hard times.
        if (hardTimes > 0 && !state.Cults.Any(c => !c.Ended && c.Kind == "prophet"))
        {
            var f = people.Where(p => p.Estate is Estate.Serf or Estate.ManAtArms or Estate.Burgher && p.Clergy == ClergyRank.None && p.Traits.Zeal > 0.8 && p.Traits.Curiosity > 0.5)
                .OrderByDescending(p => p.Traits.Zeal + p.Renown / 20.0).FirstOrDefault();
            if (f != null && rng.NextDouble() < chance * hardTimes)
                Found("prophet", $"the Followers of {f.FirstName}", $"{f.Name}, who says the end is near and the lords are damned", f, now);
        }
    }

    /// <summary>A wild beast's lair, once seen, is a known danger (and a place the frightened may bring offerings).</summary>
    private void NoteLairs(WorldSnapshot snap)
    {
        foreach (var s in snap.Sightings.Where(s => !s.Tamed && s.Lair != null))
        {
            var lair = s.Lair!.Value;
            if (state.Lairs.Any(l => l.HorizontalDistanceTo(lair) < 16)) continue;
            state.Lairs.Add(lair);
            D.Danger.Add(lair, 1.5, snap.TotalDays);
            D.Note($"A {BeastWord(s.Code).ToLowerInvariant()} has its lair at {lair.X:0},{lair.Z:0}. Keep clear of it unless we go in strength.");
        }
        foreach (var lair in snap.LairsSeen)
        {
            if (state.Lairs.Any(l => l.HorizontalDistanceTo(lair) < 16)) continue;
            state.Lairs.Add(lair);
            D.Danger.Add(lair, 1.5, snap.TotalDays);
            D.Note($"A beast's lair at {lair.X:0},{lair.Z:0}: bones, scorched stone. Keep clear of it unless we go in strength.");
        }
    }

    private static string BeastWord(string code)
    {
        string path = code.Contains(':') ? code[(code.IndexOf(':') + 1)..] : code;
        string w = path.Split('-')[0];
        return w.Length > 0 ? char.ToUpperInvariant(w[0]) + w[1..] : "Beast";
    }

    private Cult Found(string kind, string name, string obj, KnightProfile founder, double now)
    {
        var c = new Cult { Id = ++state.LastCultId, Kind = kind, Name = name, Object = obj, FounderId = founder.EntityId, LeaderId = founder.EntityId, FoundedDays = now, LastRiteDays = now };
        c.Members.Add(founder.EntityId);
        c.MeetingSpot = MeetingSpotFor(kind);
        c.History.Add($"day {now:0}: {founder.Name} begins to keep {obj}.");
        state.Cults.Add(c);
        // The Church does not know: the chronicle only learns of it when it is found out. The record is in the cult.
        return c;
    }

    /// <summary>Somewhere out of sight: in the woods away from the walls; near the Murmur for its worshippers; toward the beast.</summary>
    private V3? MeetingSpotFor(string kind)
    {
        if (HomeV is not V3 home) return null;
        if (kind == "blight" && state.Blight.Values.Where(b => b.Heart || b.Tower || b.Pod).OrderBy(b => b.Pos.Center.HorizontalDistanceTo(home)).FirstOrDefault() is BlightSite s
            && s.Pos.Center.HorizontalDistanceTo(home) < 150)
        {
            var away = s.Pos.Center - home; double len = Math.Max(1, Math.Sqrt(away.X * away.X + away.Z * away.Z));
            return s.Pos.Center - new V3(away.X / len, 0, away.Z / len) * 12; // at the edge of the rot, on the side facing home
        }
        if (kind == "beast" && state.BeastPos is V3 b) return home + (b - home) * 0.5;
        if (kind == "saint") return AltarPos() ?? home;
        double ang = rng.NextDouble() * Math.PI * 2;
        return home + new V3(Math.Cos(ang), 0, Math.Sin(ang)) * (35 + rng.NextDouble() * 25);
    }

    /// <summary>Each member may try a friend. A refusal from a devout and dutiful man can mean the Church hears of it.</summary>
    private void Recruit(Cult c, double now, double days)
    {
        foreach (var id in c.Members.ToList())
        {
            if (!state.Knights.TryGetValue(id, out var m) || rng.NextDouble() >= CultSettings.RecruitChancePerDay * days) continue;
            var target = m.Bonds.Where(b => b.Value >= Social.Friend && state.Knights.TryGetValue(b.Key, out var t) && t.Adult && !InAnyCult(b.Key) && b.Key != state.GrandMasterId)
                .Select(b => state.Knights[b.Key]).OrderBy(_ => rng.NextDouble()).FirstOrDefault();
            if (target == null) continue;
            var t = target.Traits;
            double grievance = (state.GrandMasterId is long g ? Math.Max(0, -target.BondWith(g)) / 100.0 : 0) + (state.HungryDays > 0.5 ? 0.2 : 0);
            double lean = c.Kind switch
            {
                "blight" => 0.5 - t.Piety + t.Curiosity * 0.4,
                "lore" => t.Curiosity - t.Piety * 0.6,
                "heresy" => t.Piety * 0.4 + t.Zeal * 0.5 - t.Discipline * 0.4 + grievance,
                "saint" => t.Piety * 0.8 - 0.2,
                "beast" => 0.4 - t.Courage * 0.5 - t.Piety * 0.3,
                _ => t.Zeal * 0.5 - t.Discipline * 0.3 + grievance * 1.5 + (target.Estate == Estate.Serf ? 0.15 : 0)
            } + target.BondWith(id) / 200.0 + (target.Clergy != ClergyRank.None ? -0.6 : 0);
            if (rng.NextDouble() < Math.Clamp(lean, 0.02, 0.8))
            {
                c.Members.Add(target.EntityId);
                c.Suspicion += 2;
                Social.Bond(state.Knights, id, target.EntityId, 8);
                if (c.Members.Count is 5 or 10 or 20) c.History.Add($"day {now:0}: {c.Members.Count} keep it now.");
            }
            else if (t.Piety * 0.6 + t.Discipline * 0.6 + (target.Clergy != ClergyRank.None ? 0.5 : 0) - target.BondWith(id) / 150.0 > 0.75 + rng.NextDouble() * 0.3)
            {
                // He goes to the priest.
                c.Suspicion += 25;
                c.Known.Add(id);
                Social.Bond(state.Knights, id, target.EntityId, -40);
                c.History.Add($"day {now:0}: {target.Name} would not join, and told the Church of {m.FirstName}.");
                D.Note($"{target.Name} brings word to the Church: {m.Name} keeps company with {c.Name}.");
            }
        }
    }

    /// <summary>What they do for what they believe (by day). Rites are by night (see <see cref="CultNight"/>).</summary>
    private void CultAims(Cult c, WorldSnapshot snap, List<KnightState> alive, double now)
    {
        switch (c.Kind)
        {
            case "heresy":
                // The heretics turn from the priests.
                foreach (var id in c.Members)
                    foreach (var pr in state.Knights.Values.Where(p => p.Clergy >= ClergyRank.Priest)) if (state.Knights.TryGetValue(id, out var m)) m.Bonds[pr.EntityId] = Math.Max(-100, m.BondWith(pr.EntityId) - 1);
                break;
            case "prophet":
                // A big enough following in a hungry year goes out into the wilds behind its prophet.
                int people = state.Knights.Values.Count(p => p.Adult);
                if (c.Members.Count >= Math.Max(6, people / 5) && (state.HungryDays > 1 || c.Known.Count > 0) && c.LeaderId is long lid && state.Knights.TryGetValue(lid, out var prophet))
                    GoIntoTheWilds(c, prophet, now, "the end is near; we go out from among the damned");
                break;
            case "saint":
                if (c.Approved) foreach (var id in c.Members) if (state.Knights.TryGetValue(id, out var m)) m.Traits.Piety = Math.Min(1, m.Traits.Piety + 0.002);
                break;
        }
    }

    /// <summary>A cult leaves the Order: its people become an outlaw band in the wilds.</summary>
    private void GoIntoTheWilds(Cult c, KnightProfile leader, double now, string why)
    {
        V3 home = HomeV ?? V3.Zero;
        double ang = rng.NextDouble() * Math.PI * 2;
        var band = new OutlawBand { Name = c.Name, Kind = "bandits", LeaderId = leader.EntityId, Camp = home + new V3(Math.Cos(ang), 0, Math.Sin(ang)) * 140, FormedDays = now };
        state.Bands.Add(band);
        var going = c.Members.Where(state.Knights.ContainsKey).Select(id => state.Knights[id]).ToList();
        Outlaw(going, band, now, c.Kind == "prophet" ? "Follower" : "Cultist");
        c.History.Add($"day {now:0}: {going.Count} go out into the wilds behind {leader.Name}: {why}.");
        D.Note($"{leader.Name} leads {going.Count} of our people out into the wilds as {c.Name}: {why}.");
        EndCult(c, now, "it went into the wilds");
    }

    private void EndCult(Cult c, double now, string how)
    {
        c.Ended = true;
        c.History.Add($"day {now:0}: the end of it: {how}.");
    }

    /// <summary>Should this man take this job? A blight cultist will not burn the Murmur; the lore circle likes to wander.</summary>
    internal double CultFactor(long id, string label)
    {
        if (state.Cults.Count == 0 || CultOf(id) is not Cult c) return 1;
        return c.Kind switch
        {
            "blight" when label.StartsWith("Burn the blight") => 0,
            "lore" when label.StartsWith("Scout") || label.StartsWith("Explore") || label.Contains(": seek") => 1.3,
            "beast" when label.StartsWith("Hunt") => 0.6,
            _ => 1
        };
    }

    /// <summary>
    /// The night of a rite: members slip away (a real walk to the meeting place) while the others sleep. A watchman
    /// or anyone else near the place sees them. Returns the members who went, to be left out of the night's rest.
    /// </summary>
    private void CultNight(WorldSnapshot snap, List<KnightState> free, List<KnightState> watchers, ThinkResult result)
    {
        if (!CultSettings.Enabled) return;
        double now = snap.TotalDays, hour = snap.HourOfDay;
        foreach (var c in state.Cults.Where(c => !c.Ended && c.MeetingSpot != null))
        {
            bool tonight = c.RiteNightDays >= 0 && now - c.RiteNightDays < 0.4;
            if (!tonight && hour >= 22 && now - c.LastRiteDays >= CultSettings.RiteEveryDays) { c.RiteNightDays = now; tonight = true; }
            if (!tonight) continue;
            V3 spot = c.MeetingSpot!.Value;
            bool during = hour >= 22 || hour < 2;
            if (!during)
            {
                // The rite is over: they are bound closer.
                c.RiteNightDays = -1; c.LastRiteDays = now; c.Rites++;
                var ids = c.Members.ToList();
                for (int i = 0; i < ids.Count; i++) for (int j = i + 1; j < ids.Count; j++) Social.Bond(state.Knights, ids[i], ids[j], 3);
                if (!c.Approved) c.Suspicion += 1 + c.Members.Count * 0.3; // empty beds are noticed
                continue;
            }
            foreach (var k in free.Where(k => c.Members.Contains(k.EntityId) && !watchers.Contains(k)).ToList())
            {
                if (!IsBusyWith(k, OrderKind.MoveTo) || current[k.EntityId].Target is not V3 t || t.HorizontalDistanceTo(spot) > 3)
                    Assign(result, k.EntityId, new Order { Kind = OrderKind.MoveTo, Target = spot, Reason = c.Approved ? $"keep vigil for {c.Name}" : "slip away in the night" });
                free.Remove(k);
            }
            if (c.Approved) continue;
            // Seen? Anyone not of the cult within sight of two or more of them at the spot.
            var there = snap.Knights.Where(k => k.Alive && c.Members.Contains(k.EntityId) && k.Pos.HorizontalDistanceTo(spot) < 6).ToList();
            if (there.Count < 2) continue;
            var witness = snap.Knights.FirstOrDefault(k => k.Alive && !c.Members.Contains(k.EntityId) && state.Knights.ContainsKey(k.EntityId)
                                                         && k.Pos.HorizontalDistanceTo(spot) < (watchers.Any(w => w.EntityId == k.EntityId) ? 24 : 12));
            if (witness == null || c.Known.IsSupersetOf(there.Select(k => k.EntityId))) continue;
            var w = state.Knights[witness.EntityId];
            // A witness who is a friend of theirs, or of little faith, may keep quiet.
            if (there.Any(k => w.BondWith(k.EntityId) >= 50) && rng.NextDouble() < 0.6 || w.Traits.Piety < 0.3 && rng.NextDouble() < 0.5) continue;
            foreach (var k in there) c.Known.Add(k.EntityId);
            c.Suspicion += 30;
            c.History.Add($"day {now:0}: {w.Name} saw {there.Count} of them at their rite by night.");
            D.Note($"{w.Name} saw {there.Count} of our people at a rite by night, out past the walls. The Church is told.");
        }
    }

    /// <summary>The inquisitor: a bishop, else a priest, else the chaplain, else the Grand Master himself.</summary>
    private KnightProfile? Inquisitor() =>
        state.Knights.Values.Where(p => p.Clergy >= ClergyRank.Priest).OrderByDescending(p => (int)p.Clergy * 10 + p.Traits.Zeal).FirstOrDefault()
        ?? state.Knights.Values.FirstOrDefault(p => p.Office == Office.Chaplain)
        ?? (state.GrandMasterId is long g && state.Knights.TryGetValue(g, out var gm) ? gm : null);

    /// <summary>How hard the Church comes down on a kind of cult.</summary>
    private static double Gravity(string kind) => kind switch { "blight" => 3, "lore" => 2.5, "prophet" => 2, "heresy" => 1.8, "beast" => 1.5, _ => 0.6 };

    private void Inquisition(WorldSnapshot snap, double now)
    {
        foreach (var c in state.Cults.Where(c => !c.Ended && !c.Approved && c.Suspicion >= 50).ToList())
        {
            var inq = Inquisitor();
            if (inq == null || c.Members.Contains(inq.EntityId)) { c.Suspicion = 40; continue; } // the Church is blind when its own man is one of them
            // A tolerant crown leaves all but the Murmur's worshippers alone; a merchant republic is lax.
            if (state.Rule?.WelcomesStrangers == true && c.Kind != "blight") { c.Suspicion = 20; continue; }
            // A saint's cult is judged, not hunted: sanctioned, or put down as superstition.
            if (c.Kind == "saint")
            {
                double p = 0.3 + inq.Traits.Piety * 0.3 + (c.Object.Contains("slain") ? 0.25 : 0) + (state.Rule?.Form == RuleForm.Theocracy ? 0.1 : 0);
                if (rng.NextDouble() < p)
                {
                    c.Approved = true; c.Suspicion = 0;
                    c.History.Add($"day {now:0}: {inq.Name} declares the devotion lawful.");
                    D.Note($"{inq.Name} has looked into {c.Name} and finds it holy. It may be kept openly.");
                    if (c.SaintSurname != null) ApplyDeed(c.SaintSurname, "piety", 2, null);
                    continue;
                }
            }
            // Questioning: each known member may name others, those he cares for least first.
            var known = c.Known.Where(c.Members.Contains).ToList();
            if (known.Count == 0) { c.Suspicion = 35; continue; } // rumours, no names
            foreach (var id in known.ToList())
                foreach (var other in c.Members.Where(o => !c.Known.Contains(o)).ToList())
                    if (rng.NextDouble() < 0.5 - state.Knights[id].BondWith(other) / 200.0 - state.Knights[id].Traits.Discipline * 0.2) c.Known.Add(other);
            var accused = c.Known.Where(c.Members.Contains).Select(id => state.Knights[id]).ToList();
            double severity = (0.3 + inq.Traits.Zeal * 0.5 + inq.Traits.Piety * 0.3 - inq.Traits.Curiosity * 0.2) * (state.Rule?.Form == RuleForm.Theocracy ? 1.3 : 1);
            c.History.Add($"day {now:0}: {inq.Name} opens an inquiry. {accused.Count} are named: {string.Join(", ", accused.Select(a => a.FirstName))}.");
            D.Note($"{inq.Name} opens an inquiry into {c.Name}. {string.Join(", ", accused.Select(a => a.Name))} {(accused.Count == 1 ? "is" : "are")} brought before the Church.");
            var burn = new List<KnightProfile>(); var exile = new List<KnightProfile>();
            foreach (var a in accused)
            {
                bool leader = a.EntityId == c.LeaderId;
                double fire = Gravity(c.Kind) * severity * (leader ? 1.5 : 1) * (1.1 - a.Traits.Piety * 0.4);
                double penance = 1 + a.Traits.Piety + (a.Estate.IsLord() ? 0.5 : 0); // a lord's blood pleads for him
                double roll = rng.NextDouble() * (fire + penance + 0.6);
                if (roll < fire && fire > 1.2) burn.Add(a);
                else if (roll < fire + 0.6) exile.Add(a);
                else
                {
                    c.Members.Remove(a.EntityId); c.Known.Remove(a.EntityId);
                    a.Traits.Piety = Math.Min(1, a.Traits.Piety + 0.1); a.Renown = Math.Max(0, a.Renown - 5);
                    a.Bonds[inq.EntityId] = Math.Min(a.BondWith(inq.EntityId), -20);
                    c.History.Add($"day {now:0}: {a.Name} abjures and does penance.");
                }
                NoteDeed(a, "heresy", leader ? 1.5 : 0.7, null, null, now);
            }
            if (exile.Count > 0)
            {
                foreach (var a in exile) { c.Members.Remove(a.EntityId); c.Known.Remove(a.EntityId); }
                var band = new OutlawBand { Name = $"the exiles of {c.Name}", Kind = "bandits", Camp = (HomeV ?? V3.Zero) + new V3(rng.NextDouble() * 200 - 100, 0, 160), FormedDays = now };
                state.Bands.Add(band);
                Outlaw(exile, band, now, "Exile");
                c.History.Add($"day {now:0}: exiled: {string.Join(", ", exile.Select(a => a.Name))}.");
            }
            if (burn.Count > 0)
            {
                foreach (var a in burn) { c.Members.Remove(a.EntityId); c.Known.Remove(a.EntityId); }
                // The sentence is carried out by the Order's own men, as with the hangings after a rising.
                var stake = (HomeV ?? V3.Zero) + new V3(-8, 0, 8);
                var condemned = state.Bands.FirstOrDefault(b => b.Kind == "condemned") ?? new OutlawBand { Name = "the condemned", Kind = "condemned", Camp = stake, FormedDays = now, WarDeclared = true };
                if (!state.Bands.Contains(condemned)) state.Bands.Add(condemned);
                Outlaw(burn, condemned, now, "Condemned");
                NoteDeed(inq, "piety", 0.5, null, null, now);
                c.History.Add($"day {now:0}: condemned to the fire: {string.Join(", ", burn.Select(a => a.Name))}.");
                D.Note($"The Church gives {string.Join(", ", burn.Select(a => a.Name))} over to the Order for the fire.");
            }
            c.Suspicion = 15;
            if (c.Members.Count == 0) EndCult(c, now, "broken by the inquiry");
            else c.MeetingSpot = MeetingSpotFor(c.Kind); // the survivors find a new place
            // The people remember the fire: bitterness among the kin and friends of the condemned.
            foreach (var a in burn.Concat(exile))
                foreach (var p in state.Knights.Values.Where(p => p.BondWith(a.EntityId) >= Social.Friend || p.FatherId == a.EntityId || p.MotherId == a.EntityId || p.SpouseId == a.EntityId))
                    p.Bonds[inq.EntityId] = p.BondWith(inq.EntityId) - 15;
        }
    }

    /// <summary>
    /// The Murmur (its 0.3 hive mind) asks an infected member "will you carry us?". A blight cultist says yes; a man of
    /// little faith far gone with the rot sometimes does; everyone else refuses. Returns the answer.
    /// </summary>
    public bool AnswerTheMurmur(long id, double infection)
    {
        if (!state.Knights.TryGetValue(id, out var p)) return false;
        bool cultist = state.Cults.Any(c => !c.Ended && c.Kind == "blight" && c.Members.Contains(id));
        bool yes = cultist || p.Traits.Piety < 0.25 && infection > 0.5 && rng.NextDouble() < 0.15;
        if (yes) D.Note($"{p.Name} has given himself to the voice in the rot.");
        return yes;
    }
}

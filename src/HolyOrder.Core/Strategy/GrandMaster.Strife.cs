using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Strategy;

/// <summary>Rebellion, revolt and brigandage settings (the mod copies them from its config).</summary>
public sealed class StrifeRules
{
    public bool Enabled = true;
    /// <summary>No baron rebels until the Order has at least this many fiefs ("after a few other castles").</summary>
    public int MinFiefsForRebellion = 2;
    /// <summary>Daily chance that a wholly discontented baron (no love for the Grand Master, ambitious, undisciplined) breaks away.</summary>
    public double RebellionChancePerDay = 0.04;
    /// <summary>Daily chance that a man who hates his lord deserts to the woods.</summary>
    public double DesertionChancePerDay = 0.03;
    /// <summary>Days of hunger before the serfs lay down their tools.</summary>
    public double StrikeAfterHungryDays = 1.5;
    /// <summary>Daily chance, while the serfs are starving and on strike, that a group of them flees to become brigands.</summary>
    public double FleeChancePerDay = 0.35;
    /// <summary>Days of hunger after which the serfs rise in arms.</summary>
    public double RiseAfterHungryDays = 4;
    /// <summary>Below 0 = no limit.</summary>
    public int MaxBands = -1;
    /// <summary>Ruins frighten would-be rebels: up to this much less likely, fading over RuinsMemoryDays.</summary>
    public double RuinsDeterrence = 0.8;
    public double RuinsMemoryDays = 60;
    /// <summary>No fief is ever granted within this many blocks of a ruin.</summary>
    public double RuinExclusion = 60;
    /// <summary>Share of the fighting men who may be Rangers.</summary>
    public double RangerShare = 0.15;
    public int RangerBow = 3, RangerWoodcraft = 4, RangerSword = 2;
    public int RangersFromMembers = 8;
}

/// <summary>A splinter of the Order: a petty kingdom under a rebel baron, a band of brigands, or rising serfs.</summary>
public sealed class OutlawBand
{
    public string Name { get; set; } = "";
    /// <summary>"kingdom", "bandits", "rising", "commune" (risen serfs who took land) or "condemned" (ringleaders awaiting the rope).</summary>
    public string Kind { get; set; } = "bandits";
    public long? LeaderId { get; set; }
    public HashSet<long> Members { get; set; } = new();
    public V3 Camp { get; set; }
    /// <summary>The rebel's castle (a kingdom only): the fief as it stood when he broke away.</summary>
    public Fief? Hold { get; set; }
    public double FormedDays { get; set; }
    public int StartCount { get; set; }
    public bool WarDeclared { get; set; }
    /// <summary>A kingdom that runs itself (its own Grand Master in the mod); this faction only watches it and fights it.</summary>
    public bool Independent { get; set; }
    public int Robberies { get; set; }
    public string GroupKey => Kind switch { "kingdom" => "rebels of " + Name, "rising" => "risen serfs", "commune" => "commoners of " + Name, "condemned" => "the condemned", _ => Name };
    /// <summary>A rising: the fief whose serfs rose (null = the motherhouse's), and when terms were last weighed.</summary>
    public string? Place { get; set; }
    public double LastReckonDays { get; set; } = -1;
    /// <summary>A realm with a seat (a rebel kingdom or a peasant commune) rather than a band in the woods.</summary>
    public bool IsRealm => Kind is "kingdom" or "commune";
    /// <summary>A rising of the town's commons rather than the field serfs.</summary>
    public bool Town { get; set; }
}

/// <summary>A slighted castle, left as it fell.</summary>
public sealed class Ruin
{
    public string Name { get; set; } = "";
    public V3 Center { get; set; }
    public double RazedDays { get; set; }
    public string Traitor { get; set; } = "";
}

/// <summary>A fallen rebel hold being slighted: walls breached, gates torn out, towers toppled, the hall burned.</summary>
public sealed class Slighting
{
    public string Name { get; set; } = "";
    public V3 Center { get; set; }
    public List<BlockPos3> Breaches { get; set; } = new();
    public V3? Hall { get; set; }
    public int BurnAttempts { get; set; }
    public bool HallBurned { get; set; }
    public string Traitor { get; set; } = "";
}

public sealed partial class GrandMaster
{
    public StrifeRules StrifeSettings { get; } = new();

    /// <summary>Outlaws' sightings carry their band's name and are enemies; call after the stances are classified.</summary>
    private void MarkOutlaws(WorldSnapshot snap)
    {
        foreach (var s in snap.Sightings)
        {
            var band = state.Bands.FirstOrDefault(b => b.Members.Contains(s.EntityId));
            if (band == null) continue;
            s.GroupKey = band.GroupKey;
            s.Stance = Stance.Unclean;
        }
    }

    /// <summary>Once a day: barons weigh rebellion, men who hate their lords weigh desertion, hungry serfs strike, flee or rise.</summary>
    private void Strife(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        var sr = StrifeSettings;
        double now = snap.TotalDays;
        // Hunger is tracked every think.
        double food = snap.Stockpile.TryGetValue(EquipmentPolicy.FoodKey, out int f) ? f : 0;
        double foodDays = food / Math.Max(1, equipment.SatietyPerKnightPerDay * alive.Count);
        double dt = state.LastHungerCheckDays < 0 ? 0 : Math.Clamp(now - state.LastHungerCheckDays, 0, 1);
        state.LastHungerCheckDays = now;
        state.HungryDays = foodDays < 0.5 && state.Home != null ? state.HungryDays + dt : Math.Max(0, state.HungryDays - dt * 2);

        if (!sr.Enabled || state.Home == null || now - state.LastStrifeDays < 1) return;
        state.LastStrifeDays = now;
        double fear = Deterrence(now);
        MaybeRevokeCharter(now);

        // Barons.
        if (state.Fiefs.Count >= sr.MinFiefsForRebellion && state.GrandMasterId is long gm && state.Knights.TryGetValue(gm, out var master))
            foreach (var fief in state.Fiefs.Where(x => x.CompletedStage >= 2 && x.LordId is long).ToList())
            {
                if (!state.Knights.TryGetValue(fief.LordId!.Value, out var lord) || !lord.Adult) continue;
                double d = Discontent(lord, master, fief);
                if (rng.NextDouble() < sr.RebellionChancePerDay * d * d * (1 - fear) * RebellionFactor()) Rebel(fief, lord, master, snap, alive, result);
            }

        // Deserters: men who have come to hate their lord.
        foreach (var p in state.Knights.Values.Where(p => p.Adult && p.Estate is Estate.Serf or Estate.ManAtArms && p.ServesKnightId is long l && p.BondWith(l) <= -40).ToList())
            if (rng.NextDouble() < sr.DesertionChancePerDay * (1 - fear * 0.5) && alive.FirstOrDefault(k => k.EntityId == p.EntityId) is KnightState k)
            {
                NoteDeed(p, "treachery", 0.5, k.Pos, null, now); // a deserter's kin hear of it at once: the lord sends word
                Outlaw(new[] { p }, JoinOrFoundBand(k.Pos, snap, $"{p.Styled} deserts his lord and takes to the woods"), now, "Brigand");
            }

        // Serfs: strike, flee, rise.
        var serfs = state.Knights.Values.Where(p => p.Estate == Estate.Serf && p.Adult && p.Clergy == ClergyRank.None).ToList();
        double ease = CharterEase(now);
        // Sour common folk rise sooner; content ones bear more (mean mood -1 halves the hungry days they bear).
        if (MindsEnabled && serfs.Count > 0) ease *= Math.Clamp(1 + serfs.Average(p => MindOf(p).Mood) * 0.5, 0.5, 1.5);
        if (state.HungryDays >= sr.StrikeAfterHungryDays * ease && serfs.Count > 0)
        {
            if (state.StrikeUntilDays < now) D.Note("No bread, no work: the serfs lay down their tools.");
            state.StrikeUntilDays = now + 1;
            if (state.HungryDays >= sr.RiseAfterHungryDays * ease && serfs.Count >= 4 && state.Bands.All(b => b.Kind != "rising") && rng.NextDouble() >= fear)
            {
                // The ones who hate their lords most rise first.
                var risers = serfs.Where(p => rng.NextDouble() < Math.Clamp(0.6 - p.BondWith(p.ServesKnightId ?? state.GrandMasterId ?? 0) / 200.0, 0.2, 0.95)).ToList();
                if (risers.Count >= 3)
                {
                    // Where they rise: the fief most of them live on, else the motherhouse.
                    var place = risers.GroupBy(p => p.FiefName).OrderByDescending(g => g.Count()).First();
                    var fief = place.Key != null && place.Count() * 2 >= risers.Count ? state.Fiefs.FirstOrDefault(f => f.Name == place.Key) : null;
                    var seat = fief?.Center.Center ?? HomeV!.Value;
                    var camp = seat + new V3(rng.NextDouble() * 2 - 1, 0, rng.NextDouble() * 2 - 1).HorizontalNormalized() * (fief != null ? 20 : 30);
                    var band = new OutlawBand { Name = "the risen serfs", Kind = "rising", Camp = camp, FormedDays = now, Place = fief?.Name, LastReckonDays = now };
                    state.Bands.Add(band);
                    D.Note($"The serfs rise! {risers.Count} of them take up flails and billhooks and gather outside {(fief != null ? "the walls of " + fief.Name : "the walls")}.");
                    Outlaw(risers, band, now, "Risen");
                }
            }
            else if (rng.NextDouble() < sr.FleeChancePerDay && serfs.Count >= 2)
            {
                var fleeing = serfs.OrderBy(p => p.BondWith(p.ServesKnightId ?? 0)).Take(Math.Min(serfs.Count / 2, 2 + rng.Next(3))).ToList();
                var at = alive.FirstOrDefault(k => k.EntityId == fleeing[0].EntityId)?.Pos ?? HomeV!.Value;
                Outlaw(fleeing, JoinOrFoundBand(at, snap, $"{fleeing.Count} starving serfs flee the Order's lands"), now, "Brigand");
            }
        }
    }

    /// <summary>How the ruins of past rebellions weigh on men: 0 none, up to RuinsDeterrence just after a razing.</summary>
    private double Deterrence(double now)
    {
        double ruins = state.Ruins.Count == 0 ? 0 : StrifeSettings.RuinsDeterrence * Math.Exp(-(now - state.Ruins.Max(r => r.RazedDays)) / StrifeSettings.RuinsMemoryDays);
        double gallows = state.LastReprisalDays < 0 ? 0 : StrifeSettings.RuinsDeterrence * Math.Exp(-(now - state.LastReprisalDays) / StrifeSettings.RuinsMemoryDays);
        return Math.Max(ruins, gallows);
    }

    /// <summary>0 (loyal) .. 1 (ripe for rebellion): his bond with the Grand Master, their houses, his discipline and his ambition.</summary>
    private double Discontent(KnightProfile lord, KnightProfile master, Fief fief)
    {
        double bond = lord.BondWith(master.EntityId) / 100.0;           // -1..1
        double houses = HouseStanding(lord, master) / 100.0;             // -1..1
        double ambition = Math.Min(1, lord.Renown / 40.0) * 0.5 + lord.Traits.Zeal * 0.2;
        double restraint = lord.Traits.Discipline * 0.4 + lord.Traits.Piety * 0.2;
        double strength = Math.Min(0.3, state.Knights.Values.Count(p => p.FiefName == fief.Name) * 0.05);
        // A lord who is miserable in himself (grief, hopes dashed, hunger) is readier to throw it all over.
        double mood = MindsEnabled ? MindOf(lord).Mood : 0;
        return Math.Clamp(0.25 - bond * 0.6 - houses * 0.4 + ambition + strength - restraint - mood * 0.2, 0, 1);
    }

    private void Rebel(Fief fief, KnightProfile lord, KnightProfile master, WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        double now = snap.TotalDays;
        var band = new OutlawBand { Name = fief.Name, Kind = "kingdom", LeaderId = lord.EntityId, Camp = fief.Center.Center, Hold = fief, FormedDays = now };
        // An oath broken: the whole realm will speak of it.
        NoteDeed(lord, "rebellion", 2, null, null, now);
        NoteDeed(lord, "treachery", 1, null, null, now);
        state.Bands.Add(band);
        var rebels = new List<KnightProfile> { lord };
        var loyal = new List<KnightProfile>();
        foreach (var p in state.Knights.Values.Where(p => p.FiefName == fief.Name && p.EntityId != lord.EntityId).ToList())
        {
            double stay = Math.Clamp(0.3 + (p.BondWith(master.EntityId) - p.BondWith(lord.EntityId)) / 100.0 + p.Traits.Piety * 0.2, 0.05, 0.85);
            if (rng.NextDouble() < stay) loyal.Add(p); else rebels.Add(p);
        }
        state.Fiefs.Remove(fief);
        foreach (var key in fief.Layout.SelectMany(st => st.Placements).Select(pl => FactionState.Key(pl.Pos))) state.Placed.Remove(key); // theirs now
        if (state.Houses.TryGetValue(lord.Surname, out var house)) house.Fiefs.Remove(fief.Name);
        HouseTie(lord.Surname, master.Surname, -80, $"{lord.Styled} rose against the Grand Master");
        string king = $"{lord.Name}, self-styled {(lord.Female ? "Queen" : "King")} of {fief.Name}";
        Outlaw(rebels, band, now, "Rebel");
        lord.OutlawTitle = king;
        result.NewKingdoms.Add(band.Name);
        D.Note($"Treason! {lord.Name} renounces his fealty and proclaims himself {(lord.Female ? "Queen" : "King")} of {fief.Name}. {rebels.Count - 1} follow him; {loyal.Count} stay true.");

        // The news: those who stay true ride for the motherhouse with it.
        var n = new NewsItem { Id = ++state.LastNewsId, Kind = "rebellion", Place = fief.Name, Group = band.GroupKey, Pos = fief.Center.Center, Count = rebels.Count, SeenDays = now };
        state.NewsItems[n.Id] = n;
        foreach (var p in loyal)
        {
            p.FiefName = null; p.ServesKnightId = null;
            if (!NewsSettings.Enabled) continue;
            CarriedBy(p.EntityId)[n.Id] = new Heard { Id = n.Id, Pos = n.Pos, Count = n.Count, HeardDays = now, Seen = now };
            if (alive.Any(k => k.EntityId == p.EntityId) && HomeV is V3 h)
                Assign(result, p.EntityId, new Order { Kind = OrderKind.MoveTo, Target = h, Mounted = true, Priority = 7, Reason = "carry a letter to the motherhouse" }, force: true);
        }
        if (!NewsSettings.Enabled) ApplyAtSeat(Motherhouse, n, new Heard { Id = n.Id, Pos = n.Pos, Count = n.Count, Seen = now }, now);
    }

    /// <summary>Move members out of the Order into a band.</summary>
    private void Outlaw(IEnumerable<KnightProfile> who, OutlawBand band, double now, string style)
    {
        foreach (var p in who.ToList())
        {
            state.Knights.Remove(p.EntityId);
            state.Outlaws[p.EntityId] = p;
            band.Members.Add(p.EntityId);
            band.StartCount++;
            p.Office = Office.None; p.Ranger = false; p.PostedAt = null;
            p.OutlawTitle = band.Kind == "kingdom" ? $"{style} {p.Name}" : $"{style} {p.FirstName}";
            current.Remove(p.EntityId);
            foreach (var other in state.Knights.Values.Where(o => o.ServesKnightId == p.EntityId)) other.ServesKnightId = null;
        }
        if (state.GrandMasterId is long g && !state.Knights.ContainsKey(g)) state.GrandMasterId = null;
    }

    private OutlawBand JoinOrFoundBand(V3 near, WorldSnapshot snap, string why)
    {
        var existing = state.Bands.Where(b => b.Kind == "bandits").OrderBy(b => b.Camp.HorizontalDistanceTo(near)).FirstOrDefault();
        if (existing != null && (StrifeSettings.MaxBands >= 0 && state.Bands.Count(b => b.Kind == "bandits") >= StrifeSettings.MaxBands || existing.Camp.HorizontalDistanceTo(near) < 150))
        {
            D.Note($"{why}, and joins {existing.Name}.");
            return existing;
        }
        // A camp in the wild, near a road if there is one, away from every seat.
        V3 home = HomeV ?? near;
        V3 camp = home;
        for (int i = 0; i < 16; i++)
        {
            var road = state.Roads.Where(r => r.Done).SelectMany(r => r.Cells).Select(c => c.Pos.Center).ToList();
            V3 basis = road.Count > 0 && rng.NextDouble() < 0.7 ? road[rng.Next(road.Count)] : home;
            double a = rng.NextDouble() * Math.PI * 2;
            camp = basis + new V3(Math.Cos(a), 0, Math.Sin(a)) * (road.Count > 0 ? 30 : 90);
            if (Seats().All(s => s.Center.HorizontalDistanceTo(camp) > 60)) break;
        }
        var band = new OutlawBand { Name = $"the {rng.Pick(BandNames)} {rng.Pick(BandKinds)}", Kind = "bandits", Camp = camp, FormedDays = snap.TotalDays };
        state.Bands.Add(band);
        D.Note($"{why}. They call themselves {band.Name}.");
        return band;
    }

    private static readonly string[] BandNames = { "Blackwood", "Fenwood", "Crowmoor", "Ashdale", "Gallowsfield", "Wolfholt", "Redditch", "Hollowmere" };
    private static readonly string[] BandKinds = { "brigands", "highwaymen", "outlaws", "wolfsheads" };

    /// <summary>
    /// The outlaws' own minds, simple and selfish: a petty king holds his castle and strikes at whoever comes near;
    /// brigands lurk by the roads and fall on lone travellers, and run from a real fight; risen serfs hold their camp.
    /// </summary>
    private void OutlawOrders(WorldSnapshot snap, ThinkResult result)
    {
        double now = snap.TotalDays;
        bool night = snap.HourOfDay < 5 || snap.HourOfDay > 21;
        var loyal = snap.Knights.Where(k => k.Alive && state.Knights.ContainsKey(k.EntityId)).ToList();
        var fighters = loyal.Where(k => state.Knights[k.EntityId].IsFighter).ToList();
        foreach (var d in snap.Deaths.Where(d => state.Outlaws.ContainsKey(d.KnightId)))
        {
            var p = state.Outlaws[d.KnightId];
            if (!state.Bands.Any(b => b.Independent && b.Members.Contains(d.KnightId))) D.Note($"{p.Styled} is dead.");
            state.Outlaws.Remove(d.KnightId);
            foreach (var b in state.Bands) b.Members.Remove(d.KnightId);
        }
        foreach (var band in state.Bands.ToList())
        {
            var men = snap.Knights.Where(k => k.Alive && band.Members.Contains(k.EntityId)).ToList();
            if (band.Members.Count == 0) { EndBand(band, now, "scattered"); continue; }
            foreach (var k in band.Independent ? new List<KnightState>() : men)
            {
                var near = loyal.Where(l => l.Pos.HorizontalDistanceTo(k.Pos) < 20).OrderBy(l => l.Pos.HorizontalDistanceTo(k.Pos)).ToList();
                Order o;
                // Outlaws feed themselves: from their packs (and a rebel's own stores), or by poaching.
                if (k.Satiety < 0.3 && near.Count == 0)
                {
                    var game = snap.Animals.Where(a => !a.IsBaby && a.Pos.HorizontalDistanceTo(k.Pos) < 40).OrderBy(a => a.Pos.HorizontalDistanceTo(k.Pos)).FirstOrDefault();
                    o = game != null && band.Kind != "kingdom"
                        ? new Order { Kind = OrderKind.Hunt, TargetEntityId = game.EntityId, Target = game.Pos, Reason = "poach" }
                        : new Order { Kind = OrderKind.Eat, Target = band.Camp, Reason = "hungry" };
                }
                else if (band.Kind == "condemned")
                    o = new Order { Kind = OrderKind.Rest, Target = band.Camp, Reason = "bound, awaiting the rope" };
                else if (band.Kind == "bandits")
                {
                    int theirFighters = near.Count(l => fighters.Contains(l));
                    int ours = men.Count(m => m.Pos.HorizontalDistanceTo(k.Pos) < 20);
                    var prey = near.FirstOrDefault(l => loyal.Count(x => x.Pos.HorizontalDistanceTo(l.Pos) < 10) <= 2);
                    if (theirFighters > ours) o = new Order { Kind = OrderKind.MoveTo, Target = band.Camp, Priority = 7, Reason = "flee to the woods" };
                    else if (prey != null) o = new Order { Kind = OrderKind.Hunt, TargetEntityId = prey.EntityId, Target = prey.Pos, Priority = 7, Reason = "rob the traveller" };
                    else if (night) o = new Order { Kind = OrderKind.Rest, Target = band.Camp, Reason = "the outlaws' camp" };
                    else o = new Order { Kind = OrderKind.MoveTo, Target = Ambush(band), Reason = "lurk by the road" };
                }
                else
                {
                    V3 hold = band.Camp;
                    var foe = loyal.Where(l => l.Pos.HorizontalDistanceTo(hold) < 28 || l.Pos.HorizontalDistanceTo(k.Pos) < 10).OrderBy(l => l.Pos.HorizontalDistanceTo(k.Pos)).FirstOrDefault();
                    if (foe != null) o = new Order { Kind = OrderKind.Hunt, TargetEntityId = foe.EntityId, Target = foe.Pos, Priority = 7, Reason = band.Kind == "kingdom" ? "defend the usurper's hold" : "fight for bread" };
                    else if (night) o = new Order { Kind = OrderKind.Rest, Target = hold, Reason = "night" };
                    else o = PatrolOrder(band.Kind == "kingdom" ? "hold the walls for the usurper" : "hold the camp", center: hold);
                }
                if (current.TryGetValue(k.EntityId, out var cur) && cur.Reason == o.Reason && cur.TargetEntityId == o.TargetEntityId && !k.JobFinishedOrFailed) continue;
                Assign(result, k.EntityId, o, force: true);
            }
            // A robbery: a lone member of the Order killed by brigands.
            // (The dead are already off the rolls by now: HandleDeaths ran first. The roll of all who ever lived still has them.)
            foreach (var d in snap.Deaths.Where(d => (d.KillerGroup == band.GroupKey || d.KillerId is long kid && band.Members.Contains(kid)) && state.People.ContainsKey(d.KnightId) && !state.Outlaws.ContainsKey(d.KnightId)))
                band.Robberies++;
            if (band.Kind == "rising") { Reckon(band, snap, fighters, result); continue; }
            if (band.Kind == "condemned" && band.Members.Count == 0) { EndBand(band, now, "hanged"); continue; }
            // A petty kingdom whose king has fallen, or that has lost two thirds of its men while the Order is at its gates, yields.
            if (band.IsRealm)
            {
                bool kingDead = band.LeaderId is long l && !band.Members.Contains(l);
                bool besieged = fighters.Count(x => x.Pos.HorizontalDistanceTo(band.Camp) < 35) >= 3;
                if ((kingDead || band.Members.Count * 3 <= band.StartCount) && besieged) Submit(band, now);
            }
        }
    }

    private V3 Ambush(OutlawBand band)
    {
        var cell = state.Roads.Where(r => r.Done).SelectMany(r => r.Cells).Select(c => c.Pos.Center)
            .OrderBy(c => c.HorizontalDistanceTo(band.Camp)).FirstOrDefault();
        if (cell.Equals(default(V3))) return band.Camp;
        return cell + (band.Camp - cell).HorizontalNormalized() * 6; // in the trees, beside the road
    }

    /// <summary>The survivors throw down their arms. They are taken back as serfs; the usurper is attainted.</summary>
    private void Submit(OutlawBand band, double now)
    {
        foreach (var id in band.Members.ToList())
        {
            if (!state.Outlaws.TryGetValue(id, out var p)) continue;
            state.Outlaws.Remove(id);
            bool usurper = band.LeaderId == id;
            p.OutlawTitle = null; p.FiefName = null; p.ServesKnightId = null; p.Estate = Estate.Serf; p.Office = Office.None;
            p.Epithet = usurper ? "the Attainted" : null;
            p.Renown = 0;
            if (state.GrandMasterId is long g) p.Bonds[g] = Math.Min(p.BondWith(g), -20);
            state.Knights[id] = p;
        }
        string who = band.LeaderId is long l && state.Knights.TryGetValue(l, out var lord) ? lord.Name : "";
        D.Note(band.Kind == "kingdom"
            ? $"The rebels of {band.Name} throw down their arms. {(who != "" ? who + " is attainted and made a serf; " : "")}the rest are taken back in bondage."
            : band.Kind == "commune" ? $"The commune of {band.Name} is broken. Its people are taken back in bondage."
            : "The risen serfs throw down their flails. They are taken back, and fed.");
        band.Members.Clear();
        EndBand(band, now, "submitted");
    }

    private void EndBand(OutlawBand band, double now, string how)
    {
        state.Bands.Remove(band);
        if (band.IsRealm && band.Hold != null && band.Hold.Layout.Count > 0)
        {
            var lordName = band.LeaderId is long l ? (state.Knights.TryGetValue(l, out var p) ? p.Name : state.People.TryGetValue(l, out var r) ? r.Name : "") : "";
            state.Slightings.Add(PlanSlighting(band.Hold, lordName));
            D.Note($"{band.Name} has fallen. The Grand Master orders it slighted and left in ruins, as a warning to any who would rebel.");
        }
        else if (band.Kind == "bandits" && how == "scattered") D.Note($"{band.Name} are no more.");
        else if (band.Kind == "condemned") D.Note("The last of the ringleaders is dead. The gallows stand empty, and the serfs remember.");
        foreach (var s in state.Sieges.Where(s => s.Group == band.GroupKey)) s.Phase = "done";
        state.Intel.Remove(band.GroupKey);
    }

    /// <summary>
    /// What a slighting meant: the walls breached in places, every gate and door torn out, the towers' tops thrown down,
    /// the hall burned. Only the castle the rebel's people built (its layout) is touched, never anyone else's work.
    /// </summary>
    private Slighting PlanSlighting(Fief hold, string traitor)
    {
        var all = hold.Layout.SelectMany(st => st.Placements).ToList();
        var breaches = new List<BlockPos3>();
        int ground = hold.Center.Y;
        // Walls: a two-wide gap every eight blocks along the perimeter, full height.
        var walls = all.Where(p => p.Material is Material.WoodWall or Material.StoneWall).ToList();
        var columns = walls.GroupBy(p => (p.Pos.X, p.Pos.Z)).OrderBy(g => Math.Atan2(g.Key.Z - hold.Center.Z, g.Key.X - hold.Center.X)).ToList();
        for (int i = 0; i < columns.Count; i++)
            if (i % 8 < 2) breaches.AddRange(columns[i].Select(p => p.Pos));
        // Gates and doors.
        breaches.AddRange(all.Where(p => p.Material is Material.Gate or Material.Door).Select(p => p.Pos));
        // Towers: anything standing more than 5 above the ground loses its top courses.
        breaches.AddRange(walls.Where(p => p.Pos.Y >= ground + 5).Select(p => p.Pos));
        var hallStage = hold.Layout.LastOrDefault(st => st.Name.Contains("Hall")) ?? hold.Layout.Last();
        V3? hall = hallStage.Placements.Count > 0 ? BattleCommander.Centroid(hallStage.Placements.Select(p => p.Pos.Center)) : null;
        return new Slighting { Name = hold.Name, Center = hold.Center.Center, Breaches = breaches.Distinct().ToList(), Hall = hall, Traitor = traitor };
    }

    /// <summary>The war against rebels and brigands: declare it once word arrives; slight what has fallen.</summary>
    private void PlanStrife(WorldSnapshot snap, List<KnightState> alive, List<Job> jobs)
    {
        double now = snap.TotalDays;
        foreach (var band in state.Bands.Where(b => b.Kind != "bandits" && !b.WarDeclared))
        {
            bool known = band.Kind == "rising"
                || KnownAt(Motherhouse).Keys.Any(id => state.NewsItems.TryGetValue(id, out var n) && n.Kind == "rebellion" && n.Place == band.Name)
                || state.Intel.ContainsKey(band.GroupKey);
            if (!known) continue;
            band.WarDeclared = true;
            if (!state.Intel.TryGetValue(band.GroupKey, out var intel)) state.Intel[band.GroupKey] = intel = new EnemyIntel { Group = band.GroupKey };
            intel.LastSeen = band.Camp; intel.LastSeenDays = now; intel.Sightings = Math.Max(intel.Sightings, 3);
            intel.MaxSeenTogether = Math.Max(intel.MaxSeenTogether, band.Members.Count);
            if (band.Hold != null)
            {
                var walls = band.Hold.Layout.SelectMany(st => st.Placements).Where(p => p.Material is Material.WoodWall or Material.StoneWall or Material.Gate).Select(p => p.Pos).ToList();
                intel.Stronghold = band.Camp;
                intel.StrongholdWalls = walls.OrderBy(w => w.Center.HorizontalDistanceTo(HomeV ?? band.Camp)).Take(64).ToList();
                intel.StrongholdSize = walls.Count;
                intel.StrongholdWallHeight = walls.Count == 0 ? 0 : walls.GroupBy(w => (w.X, w.Z)).Max(g => g.Count());
                D.Note($"The Grand Master declares {band.Hold.Name}'s lord a traitor and vows to pull down his walls.");
            }
            else D.Note("The Grand Master sends the knights to put down the rising.");
            state.LastCrusadeDays = -100; // the host may march at once
        }

        PlanReprisals(snap, jobs);

        // Slighting: breaching, like a siege's sappers, then the hall is burned. What is left is left.
        foreach (var sl in state.Slightings.ToList())
        {
            var placements = sl.Breaches.Select(b => new Placement(b, Material.Breach, 60)).ToList();
            bool more = placements.Count > 0 && PlanPlacements(placements, $"walls of {sl.Name}", 3.5, snap, jobs, $"Slight {sl.Name}");
            if (!sl.HallBurned && sl.Hall is V3 hall)
            {
                var s = sl;
                jobs.Add(new Job { Label = $"Slight {sl.Name}: burn the hall", Priority = 3.6, Slots = 1, Where = hall,
                    CanDo = k => state.Knights[k.EntityId].Adult,
                    Make = _ => { s.BurnAttempts++; if (s.BurnAttempts >= 3) s.HallBurned = true; return new Order { Kind = OrderKind.Burn, Target = hall, ResourceKind = "hall", Reason = $"burn the hall of {s.Name}", Priority = 4 }; } });
            }
            if (!more && (sl.HallBurned || sl.Hall == null))
            {
                state.Slightings.Remove(sl);
                state.Ruins.Add(new Ruin { Name = sl.Name, Center = sl.Center, RazedDays = now, Traitor = sl.Traitor });
                D.Note($"{sl.Name} is slighted: walls breached, gates torn out, towers thrown down, the hall burned. The ruins are left standing as a warning. None shall build there.");
            }
        }
    }

    /// <summary>Hall burned: the man came back from the fire.</summary>
    private void NoteBurnedHalls(WorldSnapshot snap)
    {
        foreach (var k in snap.Knights.Where(k => k.JobFinishedOrFailed && k.LastJobFailure == null))
            if (current.TryGetValue(k.EntityId, out var o) && o.Kind == OrderKind.Burn && o.ResourceKind == "hall")
            {
                var sl = state.Slightings.FirstOrDefault(s => o.Reason.EndsWith(s.Name));
                if (sl != null) sl.HallBurned = true;
            }
    }

    // ---------------------------------------------------------------- the Rangers

    /// <summary>
    /// The Rangers: not knights, men of any birth who have proven the bow, the woods and the sword. Chosen once a day,
    /// up to a share of the fighting men.
    /// </summary>
    private void ChooseRangers(double now, int members)
    {
        var sr = StrifeSettings;
        if (members < sr.RangersFromMembers) return;
        var fighters = state.Knights.Values.Where(p => p.IsFighter).ToList();
        int cap = Math.Max(2, (int)(fighters.Count * sr.RangerShare)); // at least two: a Ranger never ranges alone (Bill)
        int have = fighters.Count(p => p.Ranger);
        var lords = state.Fiefs.Select(f => f.LordId).ToHashSet();
        foreach (var p in fighters.Where(p => !p.Ranger && p.Office == Office.None && !lords.Contains(p.EntityId) && p.EntityId != state.GrandMasterId)
                     .Where(p => Bow(p) >= sr.RangerBow && Woodcraft(p) + Math.Min(2, p.TavernNights / 4) >= sr.RangerWoodcraft && Sword(p) >= sr.RangerSword)
                     .OrderByDescending(p => Bow(p) + Woodcraft(p) + Sword(p) + Math.Min(3, p.TavernNights / 3)))
        {
            if (have >= cap) break;
            p.Ranger = true; p.RangerSinceDays = now; have++;
            D.Note($"{p.Name}, {(p.Estate == Estate.Serf ? "born a serf" : "a " + p.Estate.ToString().ToLowerInvariant())}, is called to the Rangers: proven with the bow, in the woods and with the sword.");
        }
    }

    private static int Bow(KnightProfile p) => p.PracticeIn("bow") + (p.Arm is "archer" or "crossbowman" ? 1 : 0);
    private static int Woodcraft(KnightProfile p) => p.PracticeIn("hunt") + p.PracticeIn("scout") + p.PracticeIn("gather:wood") / 4;
    private static int Sword(KnightProfile p) => p.PracticeIn("sword") + p.BattlesSurvived;

    /// <summary>Ranger work: range the marches, hunt the brigands, harry the rebels, and bring word home.</summary>
    private void PlanRangers(WorldSnapshot snap, List<KnightState> alive, List<Job> jobs)
    {
        if (HomeV is not V3 home) return;
        double now = snap.TotalDays;
        var rangers = alive.Where(k => state.Knights[k.EntityId].Ranger).ToList();
        if (rangers.Count == 0) return;
        bool IsRanger(KnightState k) => state.Knights[k.EntityId].Ranger;
        double reach = Territory().Select(c => c.Radius).DefaultIfEmpty(48).First() + 60;
        PlanProspectingRangers(snap, rangers, home, jobs);

        // Bring word: a ranger who knows what the Grand Master doesn't goes home with it.
        foreach (var k in rangers.Where(k => NewsSettings.Enabled && CarriedBy(k.EntityId).Keys.Any(id => !KnownAt(Motherhouse).ContainsKey(id))))
        {
            long id = k.EntityId;
            jobs.Add(new Job { Label = $"Ranger's report ({state.Knights[id].FirstName})", Priority = 6, Slots = 1, CanDo = kk => kk.EntityId == id,
                Make = _ => new Order { Kind = OrderKind.MoveTo, Target = home, Reason = "bring word to the Grand Master" } });
        }
        // Hunt the brigands the Order has word of.
        foreach (var i in state.Intel.Values.Where(i => (i.Group.Contains("brigands") || i.Group.Contains("highwaymen") || i.Group.Contains("outlaws") || i.Group.Contains("wolfsheads")) && now - i.LastSeenDays < 3))
        {
            var at = i.LastSeen; string g = i.Group;
            jobs.Add(new Job { Label = $"Rangers: hunt {g}", Priority = 5.5, Slots = Math.Min(4, Math.Max(2, i.MaxSeenTogether + 1)), CanDo = IsRanger, PracticeKey = "hunt",
                Make = _ => new Order { Kind = OrderKind.Patrol, Waypoints = Ring(at, 18, 5), Target = at, Reason = $"hunt {g}" } });
        }
        // Harry the rebels: skirmish around their walls, pick off whoever comes out, watch for a sally.
        foreach (var b in state.Bands.Where(b => b.WarDeclared && b.IsRealm))
        {
            var at = b.Camp; string name = b.Name;
            jobs.Add(new Job { Label = $"Rangers: harry the rebels of {name}", Priority = 4.5, Slots = 2, CanDo = IsRanger, PracticeKey = "scout",
                Make = _ => new Order { Kind = OrderKind.Patrol, Waypoints = Ring(at, 40, 6), Target = at, Reason = $"skirmish around {name}" } });
        }
        // Range the marches beyond the Order's lands: the eyes and ears of the Grand Master.
        string[] dirs = { "east", "south", "west", "north" };
        int quarter = (int)(now * 2) % 4;
        var c = home + new V3(Math.Cos(quarter * Math.PI / 2), 0, Math.Sin(quarter * Math.PI / 2)) * reach;
        jobs.Add(new Job { Label = $"Rangers: range the {dirs[quarter]}ern marches", Priority = 3.5, Slots = Math.Max(1, rangers.Count / 2), CanDo = IsRanger, PracticeKey = "scout",
            Affinity = t => 0.5 + t.Curiosity * 0.5,
            Make = _ => new Order { Kind = OrderKind.Patrol, Waypoints = Ring(c, 30, 6), Target = c, Reason = $"range the {dirs[quarter]}ern marches" } });
    }
}

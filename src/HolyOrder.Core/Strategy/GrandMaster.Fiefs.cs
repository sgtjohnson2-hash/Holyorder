using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Strategy;

/// <summary>A knight's own holding: granted by the Grand Master, built by his household, owed service in return.</summary>
public sealed class Fief
{
    public string Name { get; set; } = "";
    public long? LordId { get; set; }
    /// <summary>A lord's heir who is still a child: the fief is held for him until he comes of age.</summary>
    public long? MinorHeirId { get; set; }
    public string House { get; set; } = "";
    public BlockPos3 Center { get; set; }
    public V3 Gate { get; set; } = new(0, 0, 1);
    /// <summary>Ringwork, motte, hall: the same history the motherhouse went through, smaller.</summary>
    public List<CastleStage> Layout { get; set; } = new();
    public int CompletedStage { get; set; } = -1;
    public double FoundedDays { get; set; }
    public double LastCourtDays { get; set; }
}

/// <summary>Fief settings (the mod copies them from its config).</summary>
public sealed class FiefRules
{
    /// <summary>Most fiefs the Order will grant; below 0 = no limit (Bill: no caps; the load governor's headroom gates new grants instead). 0 = none.</summary>
    public int MaxFiefs = -1;
    /// <summary>The Order must be at least this big before it grants land.</summary>
    public int MinPopulation = 12;
    /// <summary>Knights and nobles who must remain at the motherhouse after a grant.</summary>
    public int LordsKeptHome = 2;
    public int RetinueMenAtArms = 2;
    public int RetinueSerfs = 2;
    /// <summary>How far from the motherhouse fiefs are planted (blocks).</summary>
    public int Distance = 90;
    public double DaysBetweenGrants = 3;
    public double DaysBetweenCourts = 3;
}

public sealed partial class GrandMaster
{
    public FiefRules FiefSettings { get; } = new();

    private static readonly string[] FiefNames =
    {
        "Hollowmere", "Saint Wystan's Ford", "Cinderfold", "Ravensholt", "Bellmarch", "Greyfen", "Ashcombe",
        "Candlewick Hill", "Thornwatch", "Penitent's Rest", "Emberdale", "Saltcross", "Wardenmoor", "Brightwater"
    };

    private double lastGrantDays = -100;
    private int fiefCursor;

    private Fief? FiefOf(KnightProfile p) => p.FiefName == null ? null : state.Fiefs.FirstOrDefault(f => f.Name == p.FiefName);
    private V3 SeatOf(KnightProfile p) =>
        (p.PostedAt != null ? state.Waystations.FirstOrDefault(w => w.Name == p.PostedAt)?.Center.Center : null) ?? FiefOf(p)?.Center.Center ?? HomeV ?? V3.Zero;

    /// <summary>Raises (or finds) the house of a newly made noble.</summary>
    private NobleHouse HouseFor(KnightProfile noble, double now)
    {
        if (string.IsNullOrEmpty(noble.Surname)) noble.Surname = rng.Pick(KnightProfile.Surnames);
        if (!state.Houses.TryGetValue(noble.Surname, out var h))
        {
            h = new NobleHouse { Surname = noble.Surname, Arms = Heraldry.NewArms(rng, state.Houses.Values.Select(x => x.Arms)), HeadId = noble.EntityId, FoundedDays = now };
            state.Houses[noble.Surname] = h;
            D.Note($"{h.Name} is raised among the nobility of the Order. Its arms: {h.Arms}.");
        }
        if (h.HeadId is not long head || !state.Knights.ContainsKey(head)) h.HeadId = noble.EntityId;
        return h;
    }

    /// <summary>
    /// As the Order grows, knights want land of their own. The Grand Master grants a fief to the most deserving
    /// landless knight; he rides out with his squire, a few men-at-arms and serf households to raise a ringwork,
    /// then a motte, then a hall. A taken counter-castle that has no lord is granted first.
    /// </summary>
    private void GrantFiefs(WorldSnapshot snap, List<KnightState> alive)
    {
        var r = FiefSettings;
        if (state.Home == null || lastTerrain == null || marshal.Current != null) return;
        if (state.CompletedStage < 2 || alive.Count < r.MinPopulation || r.MaxFiefs >= 0 && state.Fiefs.Count >= r.MaxFiefs || Headroom < 0.5) return;
        if (snap.TotalDays - lastGrantDays < r.DaysBetweenGrants) return;
        var aliveIds = alive.Select(k => k.EntityId).ToHashSet();
        var homeLords = state.Knights.Values.Where(p => p.Estate.IsLord() && p.FiefName == null && aliveIds.Contains(p.EntityId)).ToList();
        if (homeLords.Count <= r.LordsKeptHome) return;
        // Landless lords without an office. The Grand Master balances the houses: one whose house already holds land counts for less.
        double Merit(KnightProfile p) => p.BattlesSurvived * 3 + p.Kills + p.Renown * 0.5 + p.Traits.Zeal + p.Traits.Courage - 6 * state.Fiefs.Count(f => f.House == p.Surname);
        var candidates = homeLords.Where(p => p.Title == null && p.Office == Office.None && p.EntityId != state.GrandMasterId && p.Adult && !p.Female && !p.Ranger)
            .OrderByDescending(Merit).Take(3).ToList();
        if (candidates.Count == 0) return;
        var knight = CouncilChooses("the grant of new land", candidates, Merit, snap.TotalDays);

        // Where: an unlorded counter-castle, else open ground away from danger, home and other fiefs.
        BlockPos3 site; V3 gate;
        var outpost = state.Outposts.FirstOrDefault(o => !state.Knights.Values.Any(k => k.Title == "Lord of " + o.Name));
        string name;
        if (outpost != null)
        {
            site = outpost.Center; name = string.IsNullOrEmpty(outpost.Name) ? rng.Pick(FiefNames) : outpost.Name;
            state.Outposts.Remove(outpost);
            gate = (HomeV!.Value - site.Center).HorizontalNormalized(); // the gate faces home
        }
        else
        {
            V3 home = HomeV!.Value;
            V3? best = null; double bestScore = double.MaxValue;
            for (int i = 0; i < 12; i++)
            {
                double a = i * Math.PI / 6 + rng.NextDouble() * 0.2;
                V3 p = home + new V3(Math.Cos(a), 0, Math.Sin(a)) * r.Distance;
                if (Unreachable(p)) continue;
                if (state.Fiefs.Any(f => f.Center.Center.HorizontalDistanceTo(p) < r.Distance * 0.7)) continue;
                if (state.Ruins.Any(ru => ru.Center.HorizontalDistanceTo(p) < StrifeSettings.RuinExclusion)) continue; // nobody builds on a traitor's ruin
                if (state.Bands.Any(b => b.Camp.HorizontalDistanceTo(p) < StrifeSettings.RuinExclusion)) continue;
                double score = D.Danger.At(p, snap.TotalDays) * 10 - state.Resources.Count(m => m.Pos.Center.HorizontalDistanceTo(p) < 40) * 0.5 + rng.NextDouble();
                if (score < bestScore) { bestScore = score; best = p; }
            }
            if (best is not V3 b) return;
            var bp = b.ToBlock();
            site = new BlockPos3(bp.X, lastTerrain.GroundY(bp.X, bp.Z), bp.Z);
            gate = (home - b).HorizontalNormalized();
            var used = state.Fiefs.Select(f => f.Name).ToHashSet();
            name = FiefNames.Where(n => !used.Contains(n)).DefaultIfEmpty("New " + knight.Surname).ElementAt(rng.Next(Math.Max(1, FiefNames.Count(n => !used.Contains(n)))));
        }

        var fief = new Fief
        {
            Name = name, LordId = knight.EntityId, House = knight.Surname, Center = site, Gate = gate, FoundedDays = snap.TotalDays, LastCourtDays = snap.TotalDays,
            // Camp (its own chest and fire), ringwork, motte, hall.
            Layout = CastlePlanner.Layout(site, lastTerrain.GroundY, gate, 4).Take(4).ToList()
        };
        state.Fiefs.Add(fief);
        lastGrantDays = snap.TotalDays;
        knight.Estate = Estate.Noble;
        knight.Title = "Lord of " + name;
        knight.EstateSinceDays = snap.TotalDays;
        MaybeFoundCadet(knight, name, snap.TotalDays);
        fief.House = knight.Surname;
        var house = HouseFor(knight, snap.TotalDays);
        house.Fiefs.Add(name);
        CastlePlanner.AddBanner(fief.Layout, 1, site, gate, lastTerrain.GroundY, Heraldry.HouseTag(house.Arms) ?? "order");

        // His household: wife and children, his squire, a few of his men-at-arms, and serf families to work the land.
        var going = new List<KnightProfile> { knight };
        going.AddRange(state.Knights.Values.Where(p => p.SpouseId == knight.EntityId || p.FatherId == knight.EntityId && !p.Adult || p.MotherId == knight.SpouseId && !p.Adult && p.MotherId != null));
        going.AddRange(state.Knights.Values.Where(p => p.ServesKnightId == knight.EntityId && p.Estate == Estate.Squire));
        going.AddRange(state.Knights.Values.Where(p => p.ServesKnightId == knight.EntityId && p.Estate is Estate.ManAtArms or Estate.Sergeant).Take(r.RetinueMenAtArms));
        var serfs = state.Knights.Values.Where(p => p.Estate == Estate.Serf && p.Adult && p.FiefName == null && p.Office == Office.None && !p.Female)
            .OrderByDescending(p => p.SpouseId != null).ThenByDescending(p => p.Traits.Diligence).Take(r.RetinueSerfs).ToList();
        foreach (var s in serfs)
        {
            going.Add(s);
            going.AddRange(state.Knights.Values.Where(p => p.SpouseId == s.EntityId || (p.FatherId == s.EntityId && !p.Adult)));
        }
        foreach (var p in going.Where(p => aliveIds.Contains(p.EntityId) || !p.Adult).Distinct()) { p.FiefName = name; current.Remove(p.EntityId); }
        D.Note($"The Grand Master grants {name} to {knight.Styled} of {house.Name}. He rides out with {going.Count - 1} souls to raise a ringwork there.");
        knight.Renown += 5;
        Schedule("Fealty", $"the oath of fealty of {knight.Styled}", new[] { knight.EntityId }, great: true, allNear: true, new List<string>
        {
            $"{knight.FirstName} {knight.Surname}, the Order grants you {name}, to hold of the Grand Master.",
            "Will you be his man, answer his muster, attend his court and keep the land clean of the unclean?",
            "I will, on my blood and on the ash.",
            $"Then hold {name} for the Order, Lord {knight.FirstName}.",
        }, place: HomeV);
        // Houses without land of their own resent the grant.
        foreach (var other in state.Houses.Values.Where(h => h.Surname != house.Surname && h.Fiefs.Count == 0))
            HouseTie(other.Surname, house.Surname, -10, $"the grant of {name}");
    }

    /// <summary>Building, guarding and court duty for the fiefs. One fief's works are planned per think, to spare the CPU.</summary>
    private void PlanFiefs(WorldSnapshot snap, List<KnightState> alive, List<Job> jobs)
    {
        if (state.Fiefs.Count == 0) return;
        var aliveIds = alive.Select(k => k.EntityId).ToHashSet();
        foreach (var f in state.Fiefs)
        {
            // An heir under age is raised when he comes of age.
            if (f.LordId == null && f.MinorHeirId is long mh && state.Knights.TryGetValue(mh, out var minor) && minor.Adult)
                RaiseToFief(f, minor, snap.TotalDays, "comes of age and takes up his inheritance");

            var lordAlive = f.LordId is long lid && aliveIds.Contains(lid);
            // Court: every few days the lord rides home to attend the Grand Master and renew his fealty.
            if (lordAlive && snap.TotalDays - f.LastCourtDays >= FiefSettings.DaysBetweenCourts && snap.HourOfDay is > 9 and < 15 && HomeV is V3 home)
            {
                long lord = f.LordId!.Value; var fief = f;
                jobs.Add(new Job { Label = $"Court at the motherhouse ({f.Name})", Priority = 5, Fief = f.Name, CanDo = k => k.EntityId == lord,
                    Make = _ => { fief.LastCourtDays = currentDayExact; D.Note($"{state.Knights[lord].Styled} attends the Grand Master's court and renews his fealty."); return new Order { Kind = OrderKind.MoveTo, Target = home, Mounted = true, Reason = "attend the Grand Master's court" }; } });
            }
            // Its people find food near it once they have a chest to bring it to.
            if (FiefChest(f) != null)
            {
                var fc = f.Center.Center; var fname = f.Name;
                jobs.Add(new Job { Label = $"Forage at {f.Name}", Priority = 2.6, Slots = 2, Fief = f.Name, PracticeKey = "gather:food", Where = fc,
                    Affinity = t => 0.5 + t.Diligence * 0.5,
                    Make = _ => { gatherOrigin = fc; var o = new Order { Kind = OrderKind.Gather, ResourceKind = "food", Quantity = 8, Target = GatherTarget("food") ?? fc, Reason = $"food for {fname}" }; gatherOrigin = null; return o; } });
            }
            // A man of the fief guards it.
            var fiefName = f.Name; var c = f.Center.Center;
            jobs.Add(new Job { Label = $"Guard {f.Name}", Priority = 2.5, Slots = 1, Fief = f.Name, PracticeKey = "patrol", Where = c,
                CanDo = k => state.Knights.TryGetValue(k.EntityId, out var p) && p.IsFighter,
                Make = _ => PatrolOrder($"guard {fiefName}", center: c) });
        }

        // Works: round robin, one fief per think.
        var fw = state.Fiefs[fiefCursor++ % state.Fiefs.Count];
        int next = fw.CompletedStage + 1;
        if (next >= fw.Layout.Count) return;
        var stage = fw.Layout[next];
        int before = jobs.Count;
        gatherOrigin = fw.Center.Center;
        bool more;
        // Once the fief has its own chest, its works are paid from it (porters and its own gatherers fill it).
        var fiefStock = FiefChest(fw) != null && snap.FiefStock.TryGetValue(fw.Name, out var fs) ? fs : null;
        try { more = PlanPlacements(stage.Placements, $"{stage.Name} at {fw.Name}", 3.2, snap, jobs, $"Build {stage.Name} at {fw.Name}", fiefStock); }
        finally { gatherOrigin = null; }
        for (int i = before; i < jobs.Count; i++) jobs[i].Fief = fw.Name;
        if (!more)
        {
            fw.CompletedStage = next;
            D.Note($"The {stage.Name.ToLowerInvariant()} at {fw.Name} is finished.");
            if (state.Houses.TryGetValue(fw.House, out var h)) h.Prestige += 2;
        }
    }

    private void RaiseToFief(Fief f, KnightProfile heir, double now, string how)
    {
        f.LordId = heir.EntityId;
        f.MinorHeirId = null;
        heir.Estate = Estate.Noble;
        heir.Title = "Lord of " + f.Name;
        heir.EstateSinceDays = now;
        heir.FiefName = f.Name;
        heir.ServesKnightId = null;
        f.House = heir.Surname;
        var h = HouseFor(heir, now);
        if (!h.Fiefs.Contains(f.Name)) h.Fiefs.Add(f.Name);
        D.Note($"{heir.Styled} {how}.");
    }

    /// <summary>A lord died: his fief and the headship of his house pass to his heir, or are held for a child heir, or return to the Order.</summary>
    private void OnLordDied(KnightProfile dead, double now)
    {
        var living = state.Knights.Values.Where(p => p.EntityId != dead.EntityId).ToList();
        if (state.Houses.TryGetValue(dead.Surname, out var house) && house.HeadId == dead.EntityId)
        {
            var next = Heraldry.HeirOf(dead, living) ?? living.Where(p => p.Surname == dead.Surname && p.Adult).OrderByDescending(p => p.Estate.Rank()).FirstOrDefault();
            house.HeadId = next?.EntityId;
            if (next != null) D.Note($"{next.FirstName} {next.Surname} is now head of {house.Name}.");
        }
        foreach (var f in state.Fiefs.Where(f => f.LordId == dead.EntityId))
        {
            f.LordId = null;
            var heir = Heraldry.HeirOf(dead, living);
            if (heir != null) { RaiseToFief(f, heir, now, $"inherits {f.Name}"); continue; }
            var child = Heraldry.HeirOf(dead, living, adultsOnly: false);
            if (child != null) { f.MinorHeirId = child.EntityId; D.Note($"{f.Name} is held for young {child.FirstName} until {(child.Female ? "she" : "he")} comes of age."); continue; }
            // No heir: the land returns to the Order. Its people stay on it until a new lord is granted it.
            state.Fiefs.Remove(f);
            foreach (var p in state.Knights.Values.Where(p => p.FiefName == f.Name)) p.FiefName = null;
            state.Outposts.Add(new Outpost { Center = f.Center, Name = f.Name, Layout = new CastleStage(1, "Counter-castle", f.Layout.Take(Math.Max(0, f.CompletedStage + 1)).SelectMany(s => s.Placements).ToList()) });
            D.Note($"{dead.Styled} died without heir. {f.Name} returns to the Order.");
            break; // collection changed
        }
    }

    /// <summary>Service owed: when the motherhouse is attacked, the fiefs' fighting men ride to its aid.</summary>
    private void AnswerMuster(List<KnightState> free, ThinkResult result)
    {
        if (marshal.Current is not Battle b || HomeV is not V3 home || b.Anchor.HorizontalDistanceTo(home) > 50) return;
        foreach (var k in free)
        {
            var p = state.Knights[k.EntityId];
            if (p.FiefName == null || !p.IsFighter || k.Pos.HorizontalDistanceTo(home) < 30) continue;
            if (FiefKeeper(p.FiefName) == p.EntityId) continue; // one man holds the fief
            // Only once the call has reached them: by rider, by bird, or a man who was there.
            if (!KnowsOfAttack(p.FiefName, Motherhouse, currentDayExact) && !CarriedBy(k.EntityId).Keys.Any(id => state.NewsItems.TryGetValue(id, out var n) && n.Kind is "attack" or "muster" && n.Place == Motherhouse)) continue;
            Assign(result, k.EntityId, new Order { Kind = OrderKind.MoveTo, Target = home, Mounted = true, Priority = 8, Reason = "answer the muster: the motherhouse is attacked" });
        }
    }

    /// <summary>The man who stays to hold the fief when its lord rides to war: its lowest-ranked fighter.</summary>
    private long? FiefKeeper(string fief) =>
        state.Knights.Values.Where(p => p.FiefName == fief && p.IsFighter).OrderBy(p => p.Estate.Rank()).ThenBy(p => p.EntityId).Select(p => (long?)p.EntityId).FirstOrDefault();
}

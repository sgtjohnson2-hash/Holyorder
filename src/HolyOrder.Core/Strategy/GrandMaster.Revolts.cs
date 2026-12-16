using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Strategy;

/// <summary>Terms won by risen serfs. Its effects are real in the simulation; the Order may later tear it up.</summary>
public sealed class Charter
{
    public double GrantedDays { get; set; }
    public string Terms { get; set; } = "";
    public bool Revoked { get; set; }
    public double RevokedDays { get; set; } = -1;
}

/// <summary>
/// How a peasant rising ends. The outcomes are the ones medieval risings actually had, and which one happens is weighed
/// from the situation, not rolled from a table:
/// <list type="bullet">
/// <item>Crushed, with a pardon: the rising breaks, the serfs are taken back and fed. A merciful lord, a fed realm.</item>
/// <item>Crushed, with reprisal (the Jacquerie, 1358; the German Peasants' War, 1525): the ringleaders are hanged by the
/// Order's own men. That is terror that deters the next rising for a while, and bitterness that feeds desertion.</item>
/// <item>A charter (the English rising of 1381; the Catalan remences, won in 1486): the Order, too weak or too merciful
/// to fight it out, grants terms. Chartered serfs endure hunger longer before striking or rising. A strong, hard Order
/// may later tear the charter up, as Richard II did in 1381, and the next rising comes sooner and angrier.</item>
/// <item>Expulsion and land seizure, and a free commune (Dithmarschen; the Frisian freedom; the Swiss forest cantons):
/// risers who are winning in the field drive out the lord of their fief and hold it, or claim the land around their
/// camp, under an elder of their own choosing. They become a realm of their own that farms, builds and fights. Some
/// such communes lasted for centuries; others, like the Stedinger in 1234, were put down by a crusade.</item>
/// </list>
/// </summary>
public sealed partial class GrandMaster
{
    private static readonly string[] CommuneNames = { "Ashmoor", "Wydfen", "Breckland", "Oxholm", "Thornmarsh", "Ellerdale", "Saltmarsh", "Rushmere" };

    /// <summary>Chartered serfs bear hunger longer (x1.5). For 30 days after a charter is torn up, they bear it less (x0.75).</summary>
    private double CharterEase(double now) => state.Charter switch
    {
        { Revoked: false } => 1.5,
        { Revoked: true } c when now - c.RevokedDays < 30 => 0.75,
        _ => 1
    };

    /// <summary>The Grand Master's mercy, 0..1: piety tempers, zeal hardens.</summary>
    private double Mercy(KnightProfile? p) => p == null ? 0.5 : Math.Clamp(0.3 + p.Traits.Piety * 0.7 - p.Traits.Zeal * 0.4 + PolityMercyShift(p), 0, 1);

    /// <summary>Twice a day while a rising stands: is it broken, does the Order offer terms, or do the serfs take the land?</summary>
    private void Reckon(OutlawBand band, WorldSnapshot snap, List<KnightState> fighters, ThinkResult result)
    {
        double now = snap.TotalDays;
        if (band.Members.Count == 0) { EndBand(band, now, "scattered"); return; }
        var gm = state.GrandMasterId is long g && state.Knights.TryGetValue(g, out var gp) ? gp : null;
        double mercy = Mercy(gm);
        int risers = band.Members.Count, lost = band.StartCount - risers;
        bool besieged = fighters.Count(x => x.Pos.HorizontalDistanceTo(band.Camp) < 35) >= 3;

        // Broken: two thirds of them down with the knights among them.
        if (risers * 3 <= band.StartCount && besieged)
        {
            double hang = 1 + (1 - mercy) * 2 + (state.HungryDays > 0.5 ? 0 : 0.5) + band.Robberies * 0.3; // blood they spilled is answered
            double spare = 1 + mercy * 2 + (state.HungryDays < 0.5 ? 1 : 0);
            if (rng.NextDouble() * (hang + spare) < hang) Reprisal(band, now);
            else Submit(band, now);
            return;
        }
        if (now - band.FormedDays < 1 || now - band.LastReckonDays < 0.5) return; // the first day is for shouting, not terms
        band.LastReckonDays = now;

        // Winning in the field, or facing too few knights: the serfs seize the land.
        double strength = fighters.Count / (double)Math.Max(1, risers);
        double winning = (band.Robberies - lost) / (double)Math.Max(1, band.StartCount);
        if (winning > 0.15 || strength < 0.6)
        {
            Seize(band, snap, result);
            return;
        }
        // Otherwise the Order weighs terms against fighting on.
        double fightOn = strength * (0.5 + (1 - mercy));
        double terms = mercy * 1.5 + (strength < 1.5 ? 1 : 0) + (state.HungryDays < 0.5 ? 0.5 : 0) + (risers >= 8 ? 0.5 : 0);
        if (state.Charter is { Revoked: true }) terms *= 0.3; // a lord who tore up one charter is not trusted to keep another
        if (rng.NextDouble() * (fightOn + terms) >= terms) return;
        if (!CouncilAgrees("granting the risen serfs a charter", c => Mercy(c) - 0.45 + (c.Estate == Estate.Noble ? -0.1 : 0), now)) return;
        GrantCharter(band, now);
    }

    /// <summary>The ringleaders are kept for the rope; the rest are taken back. The Order's own men must do the hanging.</summary>
    private void Reprisal(OutlawBand band, double now)
    {
        var all = band.Members.Where(state.Outlaws.ContainsKey).Select(id => state.Outlaws[id]).ToList();
        var ringleaders = all.Where(p => p.Adult).OrderBy(p => p.BondWith(state.GrandMasterId ?? 0)).ThenByDescending(p => p.Traits.Courage)
            .Take(Math.Clamp(all.Count / 4, 1, 3)).ToList();
        foreach (var p in ringleaders) band.Members.Remove(p.EntityId);
        // The lord who orders the hanging of beaten men is remembered for it.
        if (state.GrandMasterId is long gm && state.Knights.TryGetValue(gm, out var ruler)) NoteDeed(ruler, "cruelty", 1 + ringleaders.Count * 0.5, null, null, now);
        Submit(band, now);
        // Fear, and bitterness: every serf's bond with the Grand Master sours, the pardoned most.
        if (state.GrandMasterId is long gid)
            foreach (var p in state.Knights.Values.Where(k => k.Estate == Estate.Serf))
                p.Bonds[gid] = all.Contains(p) ? Math.Min(p.BondWith(gid), -10) : p.BondWith(gid) - 10;
        var gallows = (HomeV ?? band.Camp) + new V3(8, 0, 8);
        var condemned = new OutlawBand { Name = "the condemned", Kind = "condemned", Camp = gallows, FormedDays = now, WarDeclared = true };
        state.Bands.Add(condemned);
        foreach (var p in ringleaders) { condemned.Members.Add(p.EntityId); condemned.StartCount++; p.OutlawTitle = $"Condemned {p.FirstName}"; }
        state.LastReprisalDays = now;
        D.Note($"The Grand Master will have an example made. {string.Join(", ", ringleaders.Select(p => p.Name))} {(ringleaders.Count == 1 ? "is" : "are")} to hang; the rest are taken back in bondage.");
    }

    /// <summary>Terms: the risers come home free tenants under a charter, and the realm is easier on hungry men.</summary>
    private void GrantCharter(OutlawBand band, double now)
    {
        var members = band.Members.Where(state.Outlaws.ContainsKey).Select(id => state.Outlaws[id]).ToList();
        foreach (var p in members)
        {
            state.Outlaws.Remove(p.EntityId);
            p.OutlawTitle = null; p.Chartered = true;
            if (state.GrandMasterId is long g) p.Bonds[g] = p.BondWith(g) + 20;
            if (p.ServesKnightId is long l) p.Bonds[l] = p.BondWith(l) + 15;
            state.Knights[p.EntityId] = p;
        }
        foreach (var p in state.Knights.Values.Where(x => x.Estate == Estate.Serf)) p.Chartered = true; // a charter is for all the serfs
        if (band.Town && state.Town is Town town)
        {
            // A town's rising wins its liberties, all at once, as the Flemish and Italian towns won theirs.
            foreach (var l in TownLiberties) if (!town.Liberties.Contains(l)) town.Liberties.Add(l);
            town.Grievance = 0; town.MayorId = null;
            band.Members.Clear(); state.Bands.Remove(band); state.Intel.Remove(band.GroupKey);
            D.Note($"The Grand Master yields to {town.Name}: every liberty it asked for is sealed. {members.Count} who rose go home.");
            return;
        }
        state.Charter = new Charter { GrantedDays = now, Terms = "bread from the stores before the knights eat in a famine; no forfeit for a hungry man's idleness" };
        band.Members.Clear();
        state.Bands.Remove(band);
        foreach (var s in state.Sieges.Where(s => s.Group == band.GroupKey)) s.Phase = "done";
        state.Intel.Remove(band.GroupKey);
        D.Note($"The Grand Master seals a charter for the serfs. {members.Count} who rose come home free tenants, and every serf holds by it.");
    }

    /// <summary>Once a day: a strong, hard Order may tear up the charter it was forced to give.</summary>
    private void MaybeRevokeCharter(double now)
    {
        if (state.Charter is not { Revoked: false } c || now - c.GrantedDays < 10) return;
        var gm = state.GrandMasterId is long g && state.Knights.TryGetValue(g, out var gp) ? gp : null;
        int fighters = state.Knights.Values.Count(p => p.Adult && p.IsFighter);
        int serfs = state.Knights.Values.Count(p => p.Adult && p.Estate == Estate.Serf);
        if (fighters < serfs * 0.6 || rng.NextDouble() >= 0.03 * (1 - Mercy(gm))) return;
        c.Revoked = true; c.RevokedDays = now;
        foreach (var p in state.Knights.Values.Where(p => p.Chartered))
            if (state.GrandMasterId is long id) p.Bonds[id] = p.BondWith(id) - 40;
        D.Note("Now the realm is strong again, the Grand Master declares the serfs' charter void, wrung from him by force. The serfs will not forget it.");
    }

    /// <summary>
    /// The risers take the land: the lord of their fief and those who stood by him are driven out, or they claim the land
    /// round their camp, and they choose an elder. They are a free commune now, at war with the Order.
    /// </summary>
    private void Seize(OutlawBand band, WorldSnapshot snap, ThinkResult result)
    {
        double now = snap.TotalDays;
        string oldKey = band.GroupKey;
        var fief = band.Place != null ? state.Fiefs.FirstOrDefault(f => f.Name == band.Place) : null;
        if (fief != null)
        {
            var expelled = state.Knights.Values.Where(p => p.FiefName == fief.Name).ToList();
            foreach (var p in expelled)
            {
                p.FiefName = null; p.ServesKnightId = null;
                if (HomeV is V3 h && snap.Knights.Any(k => k.EntityId == p.EntityId && k.Alive))
                    Assign(result, p.EntityId, new Order { Kind = OrderKind.MoveTo, Target = h, Mounted = true, Priority = 8, Reason = "flee to the motherhouse" }, force: true);
            }
            state.Fiefs.Remove(fief);
            foreach (var key in fief.Layout.SelectMany(st => st.Placements).Select(pl => FactionState.Key(pl.Pos))) state.Placed.Remove(key);
            foreach (var house in state.Houses.Values) house.Fiefs.Remove(fief.Name);
            band.Hold = fief;
            band.Name = fief.Name;
            band.Camp = fief.Center.Center;
            D.Note($"The serfs of {fief.Name} drive out their lord and {expelled.Count - 1} who stood by him, and hold the fief for themselves.");
        }
        else
        {
            var free = CommuneNames.Where(n => state.Bands.All(b => b.Name != n)).ToList();
            string name = free.Count > 0 ? free[rng.Next(free.Count)] : $"the Free Marsh {state.Bands.Count}";
            int x = (int)Math.Floor(band.Camp.X), z = (int)Math.Floor(band.Camp.Z);
            int y = lastTerrain?.GroundY(x, z) ?? (int)band.Camp.Y;
            band.Hold = new Fief { Name = name, Center = new BlockPos3(x, y, z), CompletedStage = -1 };
            band.Name = name;
            D.Note($"The risen serfs will not go back. They claim the land about their camp as {name}, free of any lord.");
        }
        band.Kind = "commune";
        band.Place = null;
        var elder = band.Members.Where(state.Outlaws.ContainsKey).Select(id => state.Outlaws[id]).Where(p => p.Adult)
            .OrderByDescending(p => p.Renown + p.Traits.Courage * 10 + p.Traits.Discipline * 5).FirstOrDefault();
        band.LeaderId = elder?.EntityId;
        foreach (var id in band.Members) if (state.Outlaws.TryGetValue(id, out var p)) p.OutlawTitle = $"Commoner {p.FirstName}";
        if (elder != null) elder.OutlawTitle = $"{elder.Name}, Elder of {band.Name}";
        if (state.Intel.Remove(oldKey, out var intel)) { intel.Group = band.GroupKey; state.Intel[band.GroupKey] = intel; }
        foreach (var s in state.Sieges.Where(s => s.Group == oldKey)) s.Group = band.GroupKey;
        result.NewKingdoms.Add(band.Name);
    }

    /// <summary>The hanging: the Order's own men take the condemned. Real blows, no conjured deaths.</summary>
    private void PlanReprisals(WorldSnapshot snap, List<Job> jobs)
    {
        foreach (var band in state.Bands.Where(b => b.Kind == "condemned"))
            foreach (var k in snap.Knights.Where(k => k.Alive && band.Members.Contains(k.EntityId)))
            {
                long id = k.EntityId; var at = k.Pos;
                string name = state.Outlaws.TryGetValue(id, out var p) ? p.FirstName : "the ringleader";
                jobs.Add(new Job { Label = $"Reprisal: hang {name}", Priority = 5, Slots = 2, Where = at,
                    CanDo = kk => kk.Weapon.Class != WeaponClass.None && state.Knights.TryGetValue(kk.EntityId, out var q) && q.IsFighter,
                    Affinity = t => 0.5 + t.Zeal * 0.5 + t.Discipline * 0.3 - t.Piety * 0.3,
                    Make = _ => new Order { Kind = OrderKind.Hunt, TargetEntityId = id, Target = at, Priority = 6, Reason = "carry out the sentence" } });
            }
    }
}

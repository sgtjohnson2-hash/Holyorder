using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// A rebel baron's petty kingdom as a realm of its own. Once he has broken away, his hold, his people and what they
/// know become a separate faction with its own Grand Master (the mod runs it like the Order): it farms, builds on
/// from the hall to stone, raises fiefs for its own lords, breeds, and makes war on the Order's lands to carve out
/// more. Nothing is given to it that the rebels did not take with them. The faction it broke from only watches it
/// (its men are "rebels of ...") and fights it; if it is beaten, its men submit or scatter.
/// </summary>
public sealed partial class GrandMaster
{
    /// <summary>
    /// Builds the new realm's state from a band that just broke away (the band stays here, marked independent, so this
    /// faction still knows its men as rebels). Null if the band or its hold is unknown.
    /// </summary>
    public FactionState? FoundKingdom(string bandName, double now)
    {
        var band = state.Bands.FirstOrDefault(b => b.Name == bandName && b.IsRealm && !b.Independent);
        if (band?.Hold == null || lastTerrain == null) return null;
        band.Independent = true;
        var hold = band.Hold;
        var members = band.Members.Where(state.Outlaws.ContainsKey).Select(id => state.Outlaws[id]).ToList();
        var ks = new FactionState
        {
            Name = band.Kind == "commune" ? $"Free Commune of {band.Name}" : $"Kingdom of {band.Name}", Polity = band.Kind, ParentFaction = state.Name, BandName = band.Name,
            Home = hold.Center, GateDirection = hold.Gate, FoundedDays = now, VillageName = band.Name,
            // The same plan the fief was laid out on (so what stands is recognised), carried on to keep and curtain.
            Layout = CastlePlanner.Layout(hold.Center, lastTerrain.GroundY, hold.Gate, 4),
            CompletedStage = hold.CompletedStage,
            Fields = CastlePlanner.Fields(hold.Center, lastTerrain.GroundY, hold.Gate, Math.Max(members.Count, 6)),
            Recruited = int.MaxValue // nobody joins a usurper from outside; it grows by births
        };
        for (int i = 0; i <= hold.CompletedStage && i < hold.Layout.Count; i++)
            foreach (var pl in hold.Layout[i].Placements) ks.Placed.Add(FactionState.Key(pl.Pos));
        foreach (var p in members)
        {
            p.FiefName = null; p.PostedAt = null; p.OutlawTitle = null;
            ks.Knights[p.EntityId] = p;
            if (state.People.TryGetValue(p.EntityId, out var rec)) ks.People[p.EntityId] = rec;
            if (state.Houses.TryGetValue(p.Surname, out var h) && !ks.Houses.ContainsKey(p.Surname))
                ks.Houses[p.Surname] = new NobleHouse { Surname = h.Surname, Arms = h.Arms, HeadId = h.HeadId, FoundedDays = h.FoundedDays, Prestige = h.Prestige, Honour = h.Honour, HeirId = h.HeirId, ParentHouse = h.ParentHouse, Fame = new Dictionary<string, double>(h.Fame) };
        }
        ks.GrandMasterId = band.LeaderId;
        if (band.LeaderId is long l && ks.Knights.TryGetValue(l, out var king))
        {
            if (band.Kind == "commune") king.Title = $"Elder of {band.Name}"; // chosen by the commoners, not born to it
            else { king.Estate = Estate.Noble; king.Title = $"{(king.Female ? "Queen" : "King")} of {band.Name}"; }
        }
        ChoosePolity(ks, band, rng);
        // The new realm flies its own colours: the king's house, or the commoners' crossed flails.
        string? colours = band.Kind == "commune" ? "rising"
            : band.LeaderId is long kl && ks.Knights.TryGetValue(kl, out var kp) && ks.Houses.TryGetValue(kp.Surname, out var kh) ? Heraldry.HouseTag(kh.Arms) : null;
        if (colours != null) CastlePlanner.AddBanner(ks.Layout, Math.Max(1, ks.CompletedStage + 1), hold.Center, hold.Gate, lastTerrain.GroundY, colours);
        // What they knew of the land, and the Order now as an enemy.
        ks.Resources = state.Resources.Select(r => new ResourceMemory { Kind = r.Kind, Pos = r.Pos, SeenDays = r.SeenDays, Failures = r.Failures }).ToList();
        if (HomeV is V3 home)
            ks.Intel[state.Name] = new EnemyIntel { Group = state.Name, LastSeen = home, LastSeenDays = now, Sightings = 3, MaxSeenTogether = Math.Max(1, state.Knights.Values.Count(p => p.IsFighter)) };
        foreach (var (key, v) in state.HouseRelations)
            if (key.Split('|').All(ks.Houses.ContainsKey)) ks.HouseRelations[key] = v;
        D.Note($"{band.Name} is {Describe(ks.Rule!.Form)} now, under {Describe(ks.Rule.Law)}, ruled from its hold by {ks.Knights.GetValueOrDefault(band.LeaderId ?? 0)?.Name ?? "a usurper"}. It will grow, or be put down.");
        return ks;
    }

    /// <summary>
    /// Every tick, from the mod: the kingdom's current people (births, deaths) so its men are still known here as rebels.
    /// Returns false once the band is gone here (it submitted or was destroyed): the mod then dissolves the kingdom.
    /// </summary>
    public bool SyncKingdom(string bandName, IReadOnlyCollection<KnightProfile> people, V3 seat, long? king, double now)
    {
        var band = state.Bands.FirstOrDefault(b => b.Name == bandName && b.Independent);
        if (band == null) return false;
        var ids = people.Select(p => p.EntityId).ToHashSet();
        foreach (var gone in band.Members.Where(id => !ids.Contains(id)).ToList()) { band.Members.Remove(gone); state.Outlaws.Remove(gone); }
        foreach (var p in people) { band.Members.Add(p.EntityId); state.Outlaws[p.EntityId] = p; }
        band.Camp = seat;
        if (king is long kid && ids.Contains(kid)) band.LeaderId = kid; // a crowned heir: the realm does not fall with one man
        if (band.Members.Count == 0) { EndBand(band, now, "died out"); return false; }
        return true;
    }

    /// <summary>A kingdom dissolved with men still at large: they take to the woods as brigands.</summary>
    public void TakeRemnants(string bandName, IEnumerable<KnightProfile> remnants, V3 near, double now)
    {
        var list = remnants.Where(p => !state.Knights.ContainsKey(p.EntityId)).ToList();
        if (list.Count == 0) return;
        var band = new OutlawBand { Name = $"the last of {bandName}", Kind = "bandits", Camp = near, FormedDays = now };
        state.Bands.Add(band);
        foreach (var p in list) { state.Outlaws[p.EntityId] = p; band.Members.Add(p.EntityId); band.StartCount++; p.OutlawTitle = $"Outlaw {p.FirstName}"; }
        D.Note($"{list.Count} of {bandName}'s men will not bend the knee. They take to the woods.");
    }
}

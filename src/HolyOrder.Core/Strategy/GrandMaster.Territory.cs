using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Strategy;

/// <summary>Territory and tithe settings (the mod copies them from its config).</summary>
public sealed class TerritoryRules
{
    /// <summary>Radius claimed around the motherhouse at founding, and per finished castle stage. Blocks.</summary>
    public int HomeBase = 48, HomePerStage = 12, HomeMax = 128;
    public int FiefBase = 32, FiefPerStage = 12;
    /// <summary>Tithe value that buys TithePeriodDays of protection (value is reckoned by the mod: food by satiety, goods by count).</summary>
    public double TitheValue = 20;
    public double TithePeriodDays = 9;
    /// <summary>Days a non-paying player may stay in the Order's lands after the first warning before he is told he is unwelcome.</summary>
    public double GraceDays = 2;
    /// <summary>How far knights ride to the aid of a subject attacked inside the Order's lands.</summary>
    public int AidDistance = 96;
}

/// <summary>A piece of claimed land: a circle around the motherhouse or a fief.</summary>
public readonly record struct Claim(string Name, V3 Center, double Radius);

/// <summary>A message for one player, sent by the mod directly (not spoken by a knight).</summary>
public sealed record Notice(string PlayerName, string Text);

public sealed partial class GrandMaster
{
    public TerritoryRules TerritorySettings { get; } = new();

    /// <summary>The Order's lands: a circle around the motherhouse that grows with the castle, and one around each fief.</summary>
    public List<Claim> Territory()
    {
        var t = TerritorySettings;
        var claims = new List<Claim>();
        if (HomeV is V3 h) claims.Add(new Claim(state.Name, h, Math.Min(t.HomeMax, t.HomeBase + t.HomePerStage * Math.Max(0, state.CompletedStage))));
        foreach (var f in state.Fiefs) claims.Add(new Claim(f.Name, f.Center.Center, t.FiefBase + t.FiefPerStage * Math.Max(0, f.CompletedStage)));
        return claims;
    }

    /// <summary>The claim a point lies in; where lands overlap, the one whose centre is nearest (a fief inside the home lands is its own).</summary>
    public Claim? ClaimAt(V3 p) => Territory().Where(c => c.Center.HorizontalDistanceTo(p) <= c.Radius).OrderBy(c => c.Center.HorizontalDistanceTo(p)).Cast<Claim?>().FirstOrDefault();

    /// <summary>
    /// The mod credits (or, if goods were taken back out, debits) a player's dealings with the tithe chest.
    /// Paying TitheValue buys TithePeriodDays of protection, pro rata, counted from today or from the end of what he already paid.
    /// </summary>
    public void CreditTithe(string player, double value, double now)
    {
        if (!state.Subjects.TryGetValue(player, out var s)) state.Subjects[player] = s = new Subject { Name = player };
        var t = TerritorySettings;
        bool was = s.IsProtected(now);
        s.TotalPaid += value;
        double days = value / Math.Max(0.01, t.TitheValue) * t.TithePeriodDays;
        s.PaidUntilDays = value >= 0 ? Math.Max(s.PaidUntilDays, now) + days : s.PaidUntilDays + days;
        if (!was && s.IsProtected(now)) D.Note($"{player} pays the tithe and is taken under the Order's protection until day {s.PaidUntilDays:0}.");
        else if (was && !s.IsProtected(now)) D.Note($"{player} took back his tithe. The Order's protection is withdrawn.");
    }

    private readonly List<Notice> notices = new();

    /// <summary>
    /// Territory and subjects, once per think: who is a protected subject; warnings to those in the lands who haven't
    /// paid; knights sent to the aid of subjects under attack; patrols on the border and past subjects' camps;
    /// collecting the tithe chest; building it.
    /// </summary>
    private void PlanTerritory(WorldSnapshot snap, List<KnightState> alive, List<KnightState> free, ThinkResult result, List<Job> jobs)
    {
        double now = snap.TotalDays;
        var t = TerritorySettings;
        relations.Subjects.Clear();
        foreach (var s in state.Subjects.Values) if (s.IsProtected(now)) relations.Subjects.Add(s.Name);
        foreach (var (name, camp) in snap.PlayerCamps)
            if (state.Subjects.TryGetValue(name, out var s)) s.Camp = camp;
        if (HomeV is not V3 home) return;
        var claims = Territory();
        Claim? Inside(V3 p) => claims.Where(c => c.Center.HorizontalDistanceTo(p) <= c.Radius).OrderBy(c => c.Center.HorizontalDistanceTo(p)).Cast<Claim?>().FirstOrDefault();

        // Players in the lands: welcome subjects, warn the rest. Non-payers are not attacked for not paying.
        foreach (var p in snap.Sightings.Where(s => s.IsPlayer && s.Stance != Stance.Brother))
        {
            string name = p.PlayerName!;
            if (!state.Subjects.TryGetValue(name, out var sub)) state.Subjects[name] = sub = new Subject { Name = name };
            var claim = Inside(p.Pos);
            bool inside = claim != null;
            if (inside && !sub.WasInside)
                notices.Add(new Notice(name, sub.IsProtected(now)
                    ? $"You are in {claim!.Value.Name}'s lands, under the Order's protection until day {sub.PaidUntilDays:0}."
                    : $"You have entered the lands of the {state.Name}. Pay the tithe at the chest by the gate ({t.TitheValue:0} worth of goods buys {t.TithePeriodDays:0} days of protection), or pass through quickly."));
            sub.WasInside = inside;
            if (!inside || sub.IsProtected(now)) { if (sub.IsProtected(now)) sub.FirstSeenUnpaidDays = -1; continue; }
            if (sub.FirstSeenUnpaidDays < 0) sub.FirstSeenUnpaidDays = now;
            if (now - sub.FirstSeenUnpaidDays > t.GraceDays && snap.RealSeconds - sub.LastWarnedSeconds > 120)
            {
                var speaker = alive.Where(k => k.Pos.HorizontalDistanceTo(p.Pos) < 24).OrderBy(k => k.Pos.HorizontalDistanceTo(p.Pos)).FirstOrDefault();
                if (speaker != null)
                {
                    sub.LastWarnedSeconds = snap.RealSeconds;
                    result.Speech.Add((speaker.EntityId, $"{name}, you have lived off these lands {now - sub.FirstSeenUnpaidDays:0} days and paid nothing. Pay the tithe or be gone. The Order will not raise a sword for you."));
                }
            }
        }

        // To the aid of subjects: unclean creatures on or near a protected player or his camp, inside our lands.
        foreach (var sub in state.Subjects.Values.Where(s => s.IsProtected(now)))
        {
            var player = snap.Sightings.FirstOrDefault(s => s.IsPlayer && string.Equals(s.PlayerName, sub.Name, StringComparison.OrdinalIgnoreCase));
            var spots = new List<V3>();
            if (player != null) spots.Add(player.Pos);
            if (sub.Camp is V3 camp) spots.Add(camp);
            foreach (var spot in spots)
            {
                if (Inside(spot) == null) continue;
                var threats = snap.Sightings.Where(s => s.Stance == Stance.Unclean
                    && (s.Pos.HorizontalDistanceTo(spot) < 14 || (player != null && s.TargetingEntityId == player.EntityId))).ToList();
                if (threats.Count == 0) continue;
                var already = result.Orders.Values.Count(o => o.Reason.StartsWith("to the aid of " + sub.Name));
                var riders = free.Where(k => state.Knights[k.EntityId].IsFighter && k.Weapon.Class != WeaponClass.None && k.HealthFraction > 0.5
                                             && k.Pos.HorizontalDistanceTo(spot) < t.AidDistance && !result.Orders.ContainsKey(k.EntityId))
                    .OrderBy(k => k.Pos.HorizontalDistanceTo(spot)).Take(Math.Max(0, Math.Min(6, threats.Count + 2) - already)).ToList();
                foreach (var k in riders)
                {
                    Assign(result, k.EntityId, new Order { Kind = OrderKind.MoveTo, Target = threats[0].Pos, Mounted = true, Priority = 8,
                        Reason = $"to the aid of {sub.Name}, who pays the tithe" }, force: true);
                    free.Remove(k);
                }
                if (riders.Count > 0) D.Note($"{riders.Count} ride to the aid of {sub.Name}, beset by {threats[0].GroupKey} {(spot == sub.Camp ? "at his camp" : "in our lands")}.");
                break;
            }
        }

        // Border patrols: riders on the edge of the home lands; another past the camps of our subjects.
        var homeClaim = claims[0];
        bool threat = state.Intel.Values.Any(i => now - i.LastSeenDays < 2);
        // Only once there is a castle to come back to and enough hands that the work doesn't stop for it.
        if (alive.Count >= 6 && state.CompletedStage >= 1)
        {
            var ring = Enumerable.Range(0, 8).Select(i => homeClaim.Center + new V3(Math.Cos(i * Math.PI / 4), 0, Math.Sin(i * Math.PI / 4)) * (homeClaim.Radius * 0.9)).ToList();
            jobs.Add(new Job { Label = "Ride the border", Priority = threat ? 3.5 : 1.8, Slots = alive.Count >= 10 ? 2 : 1, PracticeKey = "patrol",
                Affinity = tr => 0.4 + tr.Discipline * 0.5 + tr.Curiosity * 0.3,
                CanDo = k => state.Knights[k.EntityId].IsFighter,
                Make = _ => { var w = rng.Next(2) == 0 ? ring : Enumerable.Reverse(ring).ToList(); return new Order { Kind = OrderKind.Patrol, Waypoints = w, Target = w[0], Mounted = true, Reason = "ride the border of our lands" }; } });
        }
        var camps = state.Subjects.Values.Where(s => s.IsProtected(now) && s.Camp is V3 c && Inside(c) != null).Select(s => s.Camp!.Value).ToList();
        if (camps.Count > 0 && alive.Count >= 4)
            jobs.Add(new Job { Label = "Patrol the subjects' camps", Priority = threat ? 3.2 : 2, Slots = 1, PracticeKey = "patrol",
                Affinity = tr => 0.4 + tr.Discipline * 0.5 + tr.Piety * 0.2,
                CanDo = k => state.Knights[k.EntityId].IsFighter,
                Make = _ => new Order { Kind = OrderKind.Patrol, Waypoints = camps.Append(home).ToList(), Target = camps[0], Mounted = true, Reason = "look in on the camps of those who pay the tithe" } });

        // The tithe chest: built outside the gate once the ringwork stands, emptied into the stores by a serf.
        if (state.CompletedStage >= 1 && lastTerrain != null)
        {
            if (state.TitheChest == null)
            {
                var g = (home + state.GateDirection.HorizontalNormalized() * (homeClaim.Radius > 60 ? 24 : 20)).ToBlock();
                state.TitheChest = new BlockPos3(g.X, lastTerrain.GroundY(g.X, g.Z), g.Z);
            }
            var tc = state.TitheChest.Value;
            var place = new List<Placement> { new(tc, Material.Chest, 0) };
            PlanPlacements(place, "tithe chest", 2.6, snap, jobs, "Build the tithe chest");
            if (snap.TitheChestItems > 0 && state.Placed.Contains(FactionState.Key(tc)))
                jobs.Add(new Job { Label = "Forage: carry in the tithe", Priority = 2.4 + Math.Min(2, snap.TitheChestItems / 16.0), Slots = 1, Where = tc.Center,
                    CanDo = k => k.FreeSlots >= 4,
                    Make = _ => new Order { Kind = OrderKind.Collect, ResourceKind = "tithe", Target = tc.Center, Reason = "carry the tithe to the stores",
                        Quantity = (int)Math.Ceiling(state.Ledger.Values.Sum(a => a.AwaitingCollection)) } }); // coin laid out for depositors stays
        }
    }
}

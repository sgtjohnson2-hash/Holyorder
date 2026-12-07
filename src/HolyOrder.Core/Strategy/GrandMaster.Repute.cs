using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// What a house's name is known for. Deeds of its members (valour, piety, justice; treachery, cowardice, cruelty,
/// rebellion) become news; once the news reaches the seat of the realm, the deed is part of the name. Names are
/// remembered for generations: good fame fades over months, a stain of treachery over years. Others judge a man by
/// his name: in marriages, alliances, council votes and elections. Proud houses guard their name: they insult
/// houses with foul ones and feuds follow; a shamed house seeks deeds to wash its name clean. And the name raises
/// the children: a shamed name can make a son driven to redeem it, or bitter; a glorious one can make him proud.
/// </summary>
public sealed partial class GrandMaster
{
    /// <summary>How each kind of deed weighs on a name, and how many days it takes for half of it to be forgotten.</summary>
    public static readonly Dictionary<string, (double Weight, double HalfLife)> Deeds = new()
    {
        ["valour"] = (1.0, 200), ["piety"] = (0.8, 200), ["justice"] = (0.8, 200),
        ["treachery"] = (-2.0, 400), ["cowardice"] = (-1.5, 150), ["cruelty"] = (-0.6, 300), ["rebellion"] = (-1.2, 300), ["heresy"] = (-1.5, 300)
    };

    /// <summary>The worth of a house's name: positive, a name men are glad to be tied to; negative, a stain.</summary>
    public double NameWorth(NobleHouse? h) => h == null ? 0 : h.Fame.Sum(kv => Deeds.TryGetValue(kv.Key, out var d) ? kv.Value * d.Weight : 0);

    /// <summary>The worth of a person's birth name.</summary>
    private double NameWorth(KnightProfile p) => NameWorth(BirthHouseOf(p));

    /// <summary>What a name is known for, in words.</summary>
    public string KnownFor(NobleHouse h)
    {
        var top = h.Fame.Where(kv => kv.Value >= 1).OrderByDescending(kv => kv.Value * Math.Abs(Deeds.GetValueOrDefault(kv.Key).Weight)).Take(2).Select(kv => kv.Key).ToList();
        if (top.Count == 0) return "an untried name";
        double w = NameWorth(h);
        return $"{(w >= 5 ? "a proud name" : w <= -5 ? "a stained name" : "a name")} known for {string.Join(" and ", top)}";
    }

    /// <summary>
    /// A member did something that will be told of him and his name. The deed travels as news: those near him carry
    /// it, and it becomes part of the name when it reaches the realm's seat (at once, if news does not travel).
    /// </summary>
    internal void NoteDeed(KnightProfile doer, string kind, double weight, V3? where, IEnumerable<long>? carriers, double now)
    {
        var h = BirthHouseOf(doer) ?? HouseOf(doer);
        if (h == null || weight <= 0) return;
        if (!NewsSettings.Enabled || where is not V3 at || carriers == null) { ApplyDeed(h.Surname, kind, weight, doer.Name); return; }
        var n = new NewsItem { Id = ++state.LastNewsId, Kind = "deed", Group = kind, Place = h.Surname, Pos = at, Count = (int)Math.Ceiling(weight * 10), SeenDays = now, SeenBy = doer.EntityId };
        state.NewsItems[n.Id] = n;
        var heard = new Heard { Id = n.Id, Pos = at, Count = n.Count, HeardDays = now, Seen = now };
        foreach (var id in carriers) CarriedBy(id)[n.Id] = heard.Copy(now);
        deedDoers[n.Id] = doer.Name;
        if (HomeV is V3 home && home.HorizontalDistanceTo(at) < 40) ApplyAtSeat(Motherhouse, n, heard, now);
    }

    private readonly Dictionary<int, string> deedDoers = new();

    /// <summary>The deed is known at the seat: it is part of the name now.</summary>
    private void ApplyDeed(string surname, string kind, double weight, string? doer)
    {
        if (!state.Houses.TryGetValue(surname, out var h)) return;
        double before = NameWorth(h);
        h.Fame[kind] = h.Fame.GetValueOrDefault(kind) + weight;
        double after = NameWorth(h);
        if (before > -5 && after <= -5) D.Note($"The name of House {surname} is stained: men speak of its {kind}{(doer != null ? ", since " + doer : "")}.");
        else if (before < 5 && after >= 5) D.Note($"House {surname} is a proud name now, known for its {kind}.");
    }

    private void OnDeedNewsArrived(NewsItem n) =>
        ApplyDeed(n.Place, n.Group, n.Count / 10.0, deedDoers.TryGetValue(n.Id, out var d) ? d : null);

    /// <summary>Daily: fame fades, the proud guard their names, the shamed seek redemption, children grow into their names.</summary>
    private void Repute(WorldSnapshot snap, List<KnightState> alive)
    {
        double now = snap.TotalDays;
        if (now - state.LastReputeDays < 1) return;
        double days = state.LastReputeDays < 0 ? 1 : Math.Min(5, now - state.LastReputeDays);
        state.LastReputeDays = now;

        // Steady deeds: priests and almoners of a house, a just or cruel ruler.
        foreach (var p in state.Knights.Values.Where(p => p.Adult))
        {
            if (p.Clergy >= ClergyRank.Priest || p.Office == Office.Almoner) ApplyQuiet(p, "piety", 0.05 * days);
            if (p.EntityId == state.GrandMasterId && state.Rule?.Style == "cruel") ApplyQuiet(p, "cruelty", 0.05 * days);
            if (p.EntityId == state.GrandMasterId && state.Rule?.Style == "just") ApplyQuiet(p, "justice", 0.05 * days);
        }
        // Memory fades, slowly; a stain more slowly than glory.
        foreach (var h in state.Houses.Values)
            foreach (var k in h.Fame.Keys.ToList())
            {
                double half = Deeds.TryGetValue(k, out var d) ? d.HalfLife : 200;
                h.Fame[k] *= Math.Pow(0.5, days / half);
                if (h.Fame[k] < 0.05) h.Fame.Remove(k);
            }

        // Pride: a proud house looks down on a stained one. A proud head may insult it; a proud insulted head answers;
        // between them a feud grows (rivals: no marriages, votes against, no work side by side).
        var houses = state.Houses.Values.Where(h => !h.Abroad && h.HeadId is long id && state.Knights.ContainsKey(id)).ToList();
        foreach (var proud in houses.Where(h => NameWorth(h) >= 5))
            foreach (var low in houses.Where(h => h != proud && NameWorth(h) <= -3))
            {
                var ph = state.Knights[proud.HeadId!.Value]; var lh = state.Knights[low.HeadId!.Value];
                if (rng.NextDouble() >= 0.15 * days * (0.5 + ph.Traits.Zeal)) continue;
                HouseTie(proud.Surname, low.Surname, -12, $"{ph.Name} spoke of House {low.Surname}'s {WorstOf(low)}");
                Social.Bond(state.Knights, ph.EntityId, lh.EntityId, -10);
                if (lh.Traits.Zeal + lh.Traits.Courage > 1.2 && state.HouseRelations.GetValueOrDefault(Social.HouseKey(proud.Surname, low.Surname)) <= -60)
                {
                    foreach (var a in state.Knights.Values.Where(x => x.Surname == proud.Surname && x.Adult))
                        foreach (var b in state.Knights.Values.Where(x => x.Surname == low.Surname && x.Adult)) Social.Bond(state.Knights, a.EntityId, b.EntityId, -15);
                    D.Note($"House {low.Surname} will not bear House {proud.Surname}'s words. There is a feud between them.");
                }
            }
        // Good names draw together; men keep their distance from a stained one.
        for (int i = 0; i < houses.Count; i++)
            for (int j = i + 1; j < houses.Count; j++)
            {
                double a = NameWorth(houses[i]), b = NameWorth(houses[j]);
                if (a >= 3 && b >= 3 && rng.NextDouble() < 0.1 * days) HouseTie(houses[i].Surname, houses[j].Surname, 3, "the high regard of two good names");
            }

        // Children grow into their names when they come of age.
        foreach (var p in state.Knights.Values.Where(p => p.Adult && p.BornDays != null && p.Upbringing == null).ToList()) RaiseUnderName(p);
    }

    private void ApplyQuiet(KnightProfile p, string kind, double w)
    {
        if ((BirthHouseOf(p) ?? HouseOf(p)) is NobleHouse h) h.Fame[kind] = h.Fame.GetValueOrDefault(kind) + w;
    }

    private static string WorstOf(NobleHouse h) =>
        h.Fame.Where(kv => Deeds.GetValueOrDefault(kv.Key).Weight < 0).OrderBy(kv => kv.Value * Deeds[kv.Key].Weight).Select(kv => kv.Key).FirstOrDefault() ?? "lowness";

    /// <summary>
    /// The name shapes the child: a tendency, never a sentence. A shamed name makes most sons and daughters driven to
    /// redeem it, and some bitter; a glorious one makes some proud and some worthy of it; a pious or cruel house
    /// passes on its ways.
    /// </summary>
    internal void RaiseUnderName(KnightProfile p)
    {
        var h = BirthHouseOf(p);
        var t = p.Traits;
        double Nudge(double v, double by) => Math.Clamp(v + by * (0.6 + rng.NextDouble() * 0.8), 0.05, 1);
        if (h == null) { p.Upbringing = "common"; return; }
        double worth = NameWorth(h);
        double piety = h.Fame.GetValueOrDefault("piety"), cruelty = h.Fame.GetValueOrDefault("cruelty"), valour = h.Fame.GetValueOrDefault("valour");
        if (worth <= -4)
        {
            if (rng.NextDouble() < 0.65)
            {
                p.Upbringing = "driven to redeem the name";
                t.Zeal = Nudge(t.Zeal, 0.15); t.Discipline = Nudge(t.Discipline, 0.12); t.Courage = Nudge(t.Courage, 0.1);
            }
            else
            {
                p.Upbringing = "bitter at the name";
                t.Discipline = Nudge(t.Discipline, -0.15); t.Piety = Nudge(t.Piety, -0.1);
                if (state.GrandMasterId is long g) p.Bonds[g] = p.BondWith(g) - 15;
            }
        }
        else if (worth >= 5)
        {
            if (rng.NextDouble() < 0.5) { p.Upbringing = "raised proud"; t.Zeal = Nudge(t.Zeal, 0.1); t.Discipline = Nudge(t.Discipline, -0.1); p.Renown += 3; }
            else { p.Upbringing = "raised to be worthy of the name"; t.Discipline = Nudge(t.Discipline, 0.1); t.Courage = Nudge(t.Courage, 0.08); }
        }
        else p.Upbringing = "raised plainly";
        // A house's ways pass down: its piety, its cruelty, its valour.
        if (piety >= 2) t.Piety = Nudge(t.Piety, 0.1);
        if (cruelty >= 2) { t.Zeal = Nudge(t.Zeal, 0.08); t.Piety = Nudge(t.Piety, -0.08); }
        if (valour >= 3) t.Courage = Nudge(t.Courage, 0.08);
        if (p.Upbringing is "driven to redeem the name" or "raised proud")
            D.Note($"{p.Name} comes of age, {p.Upbringing} of House {h.Surname}.");
    }

    /// <summary>A shamed house's members seek the deeds that wash a name: war against the realm's enemies, the burning of the blight.</summary>
    internal double HonourFactor(KnightProfile p, string label)
    {
        if (state.Houses.Count == 0) return 1;
        bool redeem = p.Upbringing == "driven to redeem the name" || NameWorth(p) <= -3;
        if (!redeem) return 1;
        return label.StartsWith("Crusade") || label.StartsWith("Siege") || label.StartsWith("Burn the blight") || label.StartsWith("Rangers: hunt") ? 1.3 : 1;
    }
}

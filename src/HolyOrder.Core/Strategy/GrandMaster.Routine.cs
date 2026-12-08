using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// The shape of an ordinary day (Bill's plan, item 3: daily routines and conversations). Work by day; the midday meal
/// for those who need it; the hours at the altar (Faith); at dusk the day's work ends and people gather at the fire,
/// where they talk. Talk is where minds meet: stories of what they have seen pass fear and hatred on, the grieving are
/// comforted, people who want the same things grow close, and those who hate each other quarrel. Nothing is given or
/// conjured: the meal is real food from the store, the fire is the camp's own hearth.
/// </summary>
public sealed partial class GrandMaster
{
    public const double EveningStart = 19, EveningEnd = 21;
    private double lastFireTalkDays = -1;
    private double lastFireLineSeconds = -1e9;
    /// <summary>Conversations at the fire since the start (for tests and /holyorder score).</summary>
    public int FireTalks { get; private set; }

    private V3? FireAt => state.CompletedStage >= 0 && HomeV is V3 h ? h : Hearth;

    private void PlanRoutine(WorldSnapshot snap, List<Job> jobs)
    {
        if (!MindsEnabled || state.Home == null && state.BandAt == null || marshal.Current != null || state.Rout != null) return;
        double h = snap.HourOfDay;
        // The midday meal: whoever is getting hungry eats from the store with the others (not only when nearly starving).
        if (h >= 11.5 && h < 12.5 && snap.HomeChestExists && snap.Stockpile.TryGetValue(EquipmentPolicy.FoodKey, out int food) && food > 0 && today?.Kind != "Fast")
            jobs.Add(new Job { Label = "The midday meal", Priority = 6.5, Slots = 999, Where = HomeV,
                CanDo = k => k.Satiety < 0.75 && HomeV is V3 hv && k.Pos.HorizontalDistanceTo(hv) < 60,
                Make = _ => new Order { Kind = OrderKind.Eat, Target = HomeV, Reason = "the midday meal" } });
        // Evening by the fire. In the first desperate days only those with nothing pressing come; once there is a
        // roof, the day's work ends at dusk for everyone but the watch.
        if (h >= EveningStart && h < EveningEnd && FireAt is V3 fire)
        {
            double pri = state.CompletedStage >= 0 ? 6.0 : 3.0;
            jobs.Add(new Job { Label = "Evening by the fire", Priority = pri, Slots = 999, Where = fire,
                CanDo = k => state.Knights.TryGetValue(k.EntityId, out var p) && !p.Ranger && k.Pos.HorizontalDistanceTo(fire) < 80,
                Affinity = t => 0.6 + (1 - t.Curiosity) * 0.3 + (1 - t.Diligence) * 0.3,
                Make = _ => new Order { Kind = OrderKind.MoveTo, Target = fire + new V3(rng.NextDouble() * 8 - 4, 0, rng.NextDouble() * 8 - 4), Reason = "evening by the fire" } });
        }
    }

    /// <summary>A few conversations at the fire each evening (every 0.02 day), among those sitting there.</summary>
    private void FireTalk(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        if (!MindsEnabled || snap.HourOfDay < EveningStart || snap.HourOfDay >= EveningEnd + 0.5 || FireAt is not V3 fire) return;
        if (snap.TotalDays - lastFireTalkDays < 0.02) return;
        lastFireTalkDays = snap.TotalDays;
        var here = alive.Where(k => k.Pos.HorizontalDistanceTo(fire) < 10 && state.Knights.ContainsKey(k.EntityId)).Select(k => state.Knights[k.EntityId]).ToList();
        if (here.Count < 2) return;
        bool playerNear = snap.Sightings.Any(x => x.IsPlayer && x.Pos.HorizontalDistanceTo(fire) < 16);
        for (int n = 0; n < Math.Min(4, here.Count / 2 + 1); n++)
        {
            var a = here[mindRng.Next(here.Count)];
            // Most talk to someone they know; now and then to whoever sits beside them.
            var b = here.Where(x => x != a).OrderByDescending(x => a.BondWith(x.EntityId) + mindRng.NextDouble() * 60).First();
            string? line = Converse(a, b, snap.TotalDays);
            FireTalks++;
            if (line != null && playerNear && snap.RealSeconds - lastFireLineSeconds > 45)
            {
                lastFireLineSeconds = snap.RealSeconds;
                result.Speech.Add((a.EntityId, line));
            }
        }
    }

    /// <summary>
    /// One conversation: a tells b what is on their mind; how it lands depends on who they are to each other.
    /// Returns a line a passer-by might overhear, or null.
    /// </summary>
    internal string? Converse(KnightProfile a, KnightProfile b, double now)
    {
        var ma = MindOf(a); var mb = MindOf(b);
        // Two who hate each other don't talk at the fire, they quarrel.
        if (a.BondWith(b.EntityId) <= Social.Grudge && b.BondWith(a.EntityId) <= Social.Grudge)
        {
            Social.Bond(state.Knights, a.EntityId, b.EntityId, -3);
            ma.Remember(new Memory { Day = now, Kind = "quarrel", Who = b.EntityId, Feeling = -0.4, Weight = 0.5, Text = $"Words with {b.FirstName} at the fire." });
            mb.Remember(new Memory { Day = now, Kind = "quarrel", Who = a.EntityId, Feeling = -0.4, Weight = 0.5, Text = $"Words with {a.FirstName} at the fire." });
            return $"Keep your opinions to yourself, {b.FirstName}.";
        }
        int meet = Social.Meeting(a, b, mindRng);
        Social.Bond(state.Knights, a.EntityId, b.EntityId, Math.Clamp(meet / 3 + 1, -3, 4));
        var vivid = ma.Vivid(now, 1).FirstOrDefault();
        // A story of something they saw: the listener takes on some of the teller's fear or hatred of it.
        if (vivid?.Group is string g && ma.Feelings.TryGetValue(g, out var fa) && fa < -0.2)
        {
            double before = mb.Feelings.TryGetValue(g, out var fb) ? fb : 0;
            double trust = Math.Clamp(0.2 + b.BondWith(a.EntityId) / 200.0, 0.05, 0.6);
            mb.Feelings[g] = Math.Round(Math.Clamp(before + (fa - before) * trust, -1, 0), 2);
            mb.Remember(new Memory { Day = now, Kind = "story", Who = a.EntityId, Group = g, Feeling = -0.2, Weight = 0.3, Text = $"{a.FirstName} told of the {g}." });
            return $"I tell you, {b.FirstName}, I've seen what the {g} do. Never again.";
        }
        // Grief shared: the listener comforts them, and they are closer for it.
        if (vivid != null && vivid.Kind is "loss" && vivid.Feeling < -0.3)
        {
            Social.Bond(state.Knights, a.EntityId, b.EntityId, 3);
            ma.Mood = Math.Clamp(ma.Mood + 0.05, -1, 1);
            return vivid.Who is long w && state.People.TryGetValue(w, out var dead) ? $"I keep thinking of {dead.Name}." : "Some days I can't stop thinking of the dead.";
        }
        // The same hopes: friends in the making.
        if (ma.Ambition != null && ma.Ambition == mb.Ambition)
        {
            Social.Bond(state.Knights, a.EntityId, b.EntityId, 3);
            return $"So you want {AmbitionWords(ma.Ambition)} too, {b.FirstName}? So do I.";
        }
        // Gossip: whom a feels strongly about, b comes to feel a little the same (if b trusts a).
        if (b.BondWith(a.EntityId) >= 0)
            foreach (var (c, v) in a.Bonds.Where(x => x.Key != b.EntityId && Math.Abs(x.Value) >= 50).Take(1).ToList())
                if (state.Knights.TryGetValue(c, out var pc))
                {
                    b.Bonds[c] = Math.Clamp(b.BondWith(c) + Math.Sign(v) * 3, -100, 100);
                    return v > 0 ? $"{pc.FirstName}'s a good sort, whatever they say." : $"Don't trust {pc.FirstName}. I mean it.";
                }
        return null;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Learning;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// Each person's own mind (Bill, overnight goal: "emergent, life like, not like bots ... goals and aspirations,
/// memories, likes and dislikes"). The Grand Master still says what must be done; minds decide who reaches for
/// which work, where the frightened will not go, who swears vengeance, who sours and who is content, and what they
/// say about it. Reflection runs once a game day per person, spread over the day; the per-think cost is a lookup.
/// </summary>
public sealed partial class GrandMaster
{
    public bool MindsEnabled { get; set; } = true;
    /// <summary>The kind of work each person was last set to, so its outcome can shape their liking for it.</summary>
    private readonly Dictionary<long, string> lastWorkKey = new();
    private readonly Dictionary<long, int> failStreak = new();

    /// <summary>Minds draw on their own dice, so the rest of the Grand Master's choices don't shift when minds are added.</summary>
    private readonly Rng mindRng = new(1729);

    public Mind MindOf(KnightProfile p)
    {
        if (p.Mind != null) return p.Mind;
        var own = new Rng(unchecked((int)(p.EntityId * 2654435761L)));
        p.Mind = Minds.Born(p, own);
        p.Mind.KnownSpouse = p.SpouseId;
        p.Mind.Ambition = Minds.ChooseAmbition(p, p.Mind, own, currentDayExact);
        p.Mind.AmbitionSince = currentDayExact;
        return p.Mind;
    }

    /// <summary>Where everyone stood this think (for errands to a friend).</summary>
    private readonly Dictionary<long, V3> posOf = new();

    /// <summary>
    /// Time of their own (no job wants them): each spends it as they are inclined. A man keeps company with his wife
    /// or a friend, the pious pray alone at the altar, the would-be knight practises at arms, the restless walk out to
    /// look at the land, the forager picks what grows. Every one of these is a real walk or a real job, nothing
    /// is conjured; idleness looks like a life, not a machine waiting for orders.
    /// </summary>
    private Order OwnTime(KnightState k, KnightProfile p)
    {
        var m = MindOf(p);
        var seat = SeatOf(p);
        var options = new List<(double W, Func<Order> Make)>();
        // Company: the spouse first, then the closest friend nearby.
        long? dear = p.SpouseId is long sp && posOf.ContainsKey(sp) ? sp
            : p.Bonds.Where(b => b.Value >= Social.Friend && posOf.ContainsKey(b.Key)).OrderByDescending(b => b.Value).Select(b => (long?)b.Key).FirstOrDefault();
        if (dear is long d && posOf[d].HorizontalDistanceTo(k.Pos) < 80 && state.Knights.TryGetValue(d, out var dp))
            options.Add((1.0 + (p.SpouseId == d ? 0.6 : 0), () =>
            {
                if (posOf[d].HorizontalDistanceTo(k.Pos) < 6) Social.Bond(state.Knights, p.EntityId, d, 1); // time spent together
                return new Order { Kind = OrderKind.MoveTo, Target = posOf[d], Reason = $"keeps company with {dp.FirstName}" };
            }));
        if (p.Traits.Piety > 0.55 && AltarPos(p) is V3 altar)
            options.Add((p.Traits.Piety * 1.2 + (m.Ambition == "holiness" ? 0.8 : 0), () => new Order { Kind = OrderKind.MoveTo, Target = altar, Reason = "prays alone at the altar" }));
        if (p.IsFighter && k.Weapon.Class != Tactics.WeaponClass.None && (m.Ambition is "knighthood" or "renown" || m.Ambition?.StartsWith("vengeance:") == true || m.Like("patrol") > 0.3))
            options.Add((1.2, () => PatrolOrder("practises at arms", center: seat)));
        if (p.Traits.Curiosity > 0.55 || m.Ambition == "wander")
            options.Add((p.Traits.Curiosity + (m.Ambition == "wander" ? 0.8 : 0), () =>
            {
                double a = mindRng.NextDouble() * Math.PI * 2;
                var to = seat + new V3(Math.Cos(a), 0, Math.Sin(a)) * (30 + mindRng.NextDouble() * 30);
                return new Order { Kind = OrderKind.Scout, Target = to, Reason = "walks out to look at the land" };
            }));
        if (m.Like("gather:food") > 0.2 && k.FreeSlots > 1 && !Society.IsSabbath(currentDay) && today == null) // no servile work on holy days
            options.Add((0.6 + m.Like("gather:food"), () => new Order { Kind = OrderKind.Gather, ResourceKind = "food", Quantity = 3, Target = k.Pos, Reason = "picks what grows nearby" }));
        options.Add((0.5, () => PatrolOrder("nothing better to do", center: seat)));
        double total = options.Sum(o => o.W), roll = mindRng.NextDouble() * total;
        foreach (var (w, make) in options) { roll -= w; if (roll <= 0) return make(); }
        return options[^1].Make();
    }

    /// <summary>Test hook: as if this person had last been set to this work, standing here.</summary>
    internal void NoteWorkFor(long id, string practiceKey, V3 pos) { lastWorkKey[id] = Minds.Key(practiceKey); posOf[id] = pos; }

    internal double MindFactorFor(KnightProfile p, string practiceKey, string label, V3 where) =>
        MindFactor(p, new Job { Label = label, PracticeKey = practiceKey, Where = where });

    private double MindFactor(KnightProfile p, Job j)
    {
        if (!MindsEnabled) return 1;
        var m = MindOf(p);
        double f = Minds.WorkFactor(m, j.PracticeKey, j.Label);
        // Nobody wants to work beside a man he can't stand: a job where one he hates is already at it, close by, is
        // the less welcome (the lords notice who quarrels and keep them apart the same way).
        if (j.Where is V3 jw && j.PracticeKey is string pk)
            foreach (var (other, bond) in p.Bonds)
                if (bond <= Social.Grudge && lastWorkKey.TryGetValue(other, out var ok) && ok == Minds.Key(pk)
                    && posOf.TryGetValue(other, out var op) && op.HorizontalDistanceTo(jw) < 20) { f *= 0.7; break; }
        // Places that frightened them: the timid shy away from where they were hurt or saw a friend fall.
        if (j.Where is V3 w && p.Traits.Courage < 0.5)
            foreach (var mem in m.Memories)
                if (mem.X is double x && mem.Z is double z && mem.Feeling < -0.5 && Math.Abs(w.X - x) < 16 && Math.Abs(w.Z - z) < 16
                    && Mind.Faded(mem, currentDayExact) > 0.4) { f *= 0.6; break; }
        return f;
    }

    /// <summary>The outcome of a job: liking grows a little with work that goes well and sours with work that keeps failing.</summary>
    private void MindJobOutcome(long id, bool success, string? why)
    {
        if (!MindsEnabled || !state.Knights.TryGetValue(id, out var p) || !lastWorkKey.TryGetValue(id, out var key)) return;
        var m = MindOf(p);
        if (success) { m.Nudge(key, 0.015); failStreak.Remove(id); return; }
        m.Nudge(key, -0.03);
        int n = failStreak[id] = failStreak.GetValueOrDefault(id) + 1;
        if (n == 4) m.Remember(new Memory { Day = currentDayExact, Kind = "toil", Feeling = -0.3, Weight = 0.6, Text = $"Nothing went right at {Minds.Plain(key)} ({why})." });
    }

    private void MindsOnDeath(KnightProfile dead, string? killerGroup, V3 where)
    {
        if (!MindsEnabled) return;
        foreach (var p in state.Knights.Values)
        {
            if (p.EntityId == dead.EntityId) continue;
            bool kin = p.SpouseId == dead.EntityId || p.FatherId == dead.EntityId || p.MotherId == dead.EntityId || dead.FatherId == p.EntityId || dead.MotherId == p.EntityId;
            int bond = p.BondWith(dead.EntityId);
            if (!kin && bond < Social.Friend) continue;
            var m = MindOf(p);
            double grief = kin ? 1.0 : Math.Min(1, bond / 80.0);
            m.Remember(new Memory { Day = currentDayExact, Kind = "loss", Who = dead.EntityId, Group = killerGroup, X = where.X, Z = where.Z,
                Feeling = -0.9 * grief, Weight = 1 + grief * 0.5, Text = $"{dead.FirstName} died{(killerGroup != null ? " at the hands of the " + killerGroup : "")}." });
            if (killerGroup != null) m.Feelings[killerGroup] = Math.Clamp(m.Feelings.GetValueOrDefault(killerGroup) - 0.4 * grief, -1, 0);
            // Grief turns to an oath in the hot-blooded, there and then.
            if (killerGroup != null && kin && p.Adult && p.Traits.Zeal + p.Traits.Courage > 1.0 && m.Ambition?.StartsWith("vengeance:") != true)
            {
                m.Ambition = "vengeance:" + killerGroup; m.AmbitionSince = currentDayExact;
                D.Note($"{p.FirstName} {p.Surname} swears vengeance on the {killerGroup} for {dead.FirstName}.");
            }
        }
    }

    private void MindsOnBattle(BattleOutcome o, V3? where)
    {
        if (!MindsEnabled) return;
        foreach (var id in o.Participants)
        {
            if (!state.Knights.TryGetValue(id, out var p)) continue;
            var m = MindOf(p);
            m.Remember(new Memory { Day = currentDayExact, Kind = o.Won ? "victory" : "defeat", Group = o.EnemyGroup, X = where?.X, Z = where?.Z,
                Feeling = o.Won ? 0.5 : -0.6, Weight = 0.9, Text = o.Won ? $"We beat the {o.EnemyGroup}." : $"The {o.EnemyGroup} beat us." });
            // Victory makes fighting sweeter for the bold; defeat teaches the timid fear of that foe.
            if (o.Won) m.Nudge("patrol", 0.05 * p.Traits.Courage);
            else if (p.Traits.Courage < 0.5) m.Feelings[o.EnemyGroup] = Math.Clamp(m.Feelings.GetValueOrDefault(o.EnemyGroup) - 0.2, -1, 0);
            if (m.Ambition is string a && a == "vengeance:" + o.EnemyGroup && o.Won && o.Participants.Count > 0)
            {
                m.Achieved.Add(a); m.Ambition = null;
                m.Remember(new Memory { Day = currentDayExact, Kind = "avenged", Group = o.EnemyGroup, Feeling = 0.7, Weight = 1.2, Text = $"I paid the {o.EnemyGroup} back." });
            }
        }
    }

    private void MindsOnFeast(IEnumerable<long> guests)
    {
        if (!MindsEnabled) return;
        foreach (var id in guests)
            if (state.Knights.TryGetValue(id, out var p))
                MindOf(p).Remember(new Memory { Day = currentDayExact, Kind = "feast", Feeling = 0.4, Weight = 0.5, Text = "A good feast." });
    }

    /// <summary>
    /// Each person reflects once a game day (spread by id so no think does them all): weddings and births are noticed,
    /// mood is worked out, an ambition reached is told and a new one taken up, one long out of reach may be given up.
    /// </summary>
    private void ReflectMinds(WorldSnapshot snap)
    {
        if (!MindsEnabled) return;
        double now = snap.TotalDays;
        WorkCamaraderie(now);
        var sat = snap.Knights.ToDictionary(k => k.EntityId, k => k.Satiety);
        int budget = Math.Max(8, state.Knights.Count / 12); // at most a twelfth of the people per think
        foreach (var p in state.Knights.Values)
        {
            var m = MindOf(p);
            if (now - m.LastReflectDays < 1 && m.LastReflectDays >= 0) continue;
            if (budget-- <= 0) break;
            if (p.SpouseId != m.KnownSpouse)
            {
                if (p.SpouseId is long s && state.Knights.TryGetValue(s, out var sp))
                    m.Remember(new Memory { Day = now, Kind = "wedding", Who = s, Feeling = 0.8, Weight = 1.3, Text = $"I wed {sp.FirstName}." });
                m.KnownSpouse = p.SpouseId;
            }
            foreach (var c in state.Knights.Values.Where(c => (c.FatherId == p.EntityId || c.MotherId == p.EntityId) && c.BornDays is double b && b > m.LastReflectDays && m.LastReflectDays >= 0))
                m.Remember(new Memory { Day = now, Kind = "child", Who = c.EntityId, Feeling = 0.8, Weight = 1.3, Text = $"{c.FirstName} was born to me." });
            Minds.Reflect(p, m, now, sat.TryGetValue(p.EntityId, out var s0) ? s0 : 1, lastWorkKey.TryGetValue(p.EntityId, out var wk) ? wk : null);

            if (m.Ambition is string a && Minds.Reached(a, p))
            {
                m.Achieved.Add(a);
                m.Remember(new Memory { Day = now, Kind = "achieved", Feeling = 0.8, Weight = 1.4, Text = $"I have what I wanted: {a}." });
                if (p.Adult && (a is "knighthood" or "land" or "holiness" or "freedom" || a.StartsWith("mastery:")))
                    D.Note($"{p.FirstName} {p.Surname} has what {(p.Female ? "she" : "he")} longed for: {AmbitionWords(a)}.");
                m.Ambition = null;
            }
            // Out of reach too long, the hope is let go (the vengeful and the zealous hold on longer).
            else if (m.Ambition != null && now - m.AmbitionSince > 60 + p.Traits.Zeal * 60 && mindRng.NextDouble() < 0.1)
            {
                m.Remember(new Memory { Day = now, Kind = "given up", Feeling = -0.3, Weight = 0.7, Text = $"I've let go of {AmbitionWords(m.Ambition)}." });
                m.Achieved.Add(m.Ambition); // not to be chosen again
                m.Ambition = null;
            }
            if (m.Ambition == null && p.Adult) { m.Ambition = Minds.ChooseAmbition(p, m, mindRng, now); m.AmbitionSince = now; }
        }
    }

    private readonly Dictionary<string, double> lastChatterAt = new();

    /// <summary>
    /// A passer-by now and then overhears someone say what is on their mind: grief, a grumble at hated work, pride,
    /// hope. Only near a player (nobody else would hear it), at most once a minute and a half per player, in local chat.
    /// </summary>
    private void Chatter(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        if (!MindsEnabled || !TalkSettings.Enabled) return;
        foreach (var pl in snap.Sightings.Where(x => x.IsPlayer && x.PlayerName != null))
        {
            if (snap.RealSeconds - lastChatterAt.GetValueOrDefault(pl.PlayerName!, -1e9) < 90) continue;
            var near = alive.Where(k => k.Pos.HorizontalDistanceTo(pl.Pos) < 14 && !(current.TryGetValue(k.EntityId, out var o) && o.Kind == OrderKind.Fight)).ToList();
            if (near.Count == 0) continue;
            var k = near[mindRng.Next(near.Count)];
            var p = state.Knights[k.EntityId];
            string? line = Remark(p, MindOf(p), current.TryGetValue(k.EntityId, out var cur) ? cur : null);
            lastChatterAt[pl.PlayerName!] = snap.RealSeconds - (line == null ? 60 : 0); // nothing to say: try someone else soon
            if (line != null) result.Speech.Add((k.EntityId, line));
        }
    }

    private string? Remark(KnightProfile p, Mind m, Order? doing)
    {
        double now = currentDayExact;
        var vivid = m.Vivid(now, 1).FirstOrDefault(x => Mind.Faded(x, now) > 0.5);
        string? key = doing == null ? null : doing.Kind switch
        {
            OrderKind.Gather => Minds.Key("gather:" + doing.ResourceKind), OrderKind.Build => "build", OrderKind.Hunt => "hunt",
            OrderKind.Scout => "scout", OrderKind.Patrol => "patrol", OrderKind.Farm => "farm", OrderKind.Craft => "craft", _ => null
        };
        var lines = new List<string>();
        if (vivid?.Kind == "loss" && vivid.Who is long w)
        {
            string name = state.People.TryGetValue(w, out var r) ? r.Name.Split(' ')[0] : "him";
            lines.Add(p.Traits.Piety > 0.6 ? $"The Sun keep you, {name}." : $"{name} should be here.");
        }
        if (vivid?.Kind == "aid" && vivid.Who is long helper && state.Knights.TryGetValue(helper, out var hp))
            lines.Add(p.Traits.Piety > 0.6 ? $"The Sun sent {hp.FirstName} to me that day." : $"{hp.FirstName} stood by me. I won't forget it.");
        if (vivid?.Kind == "quarrel" && vivid.Who is long foe && state.Knights.TryGetValue(foe, out var fp))
            lines.Add(p.Traits.Discipline > 0.6 ? $"I'll hold my tongue about {fp.FirstName}. For now." : $"If {fp.FirstName} says one more word to me...");
        if (vivid?.Kind == "victory") lines.Add($"Did you see them run? The {vivid.Group} won't forget us.");
        if (vivid?.Kind is "wedding") lines.Add("Wed, at my age. Who'd have thought it.");
        if (vivid?.Kind is "child") lines.Add("The little one kept us up all night.");
        if (key != null && m.Like(key) < -0.4) lines.Add(key switch
        {
            "dig" or "build" => "My back. Always my back.", "gather:wood" => "More wood. Always more wood.", "gather:stones" => "Stones, stones.",
            "patrol" => "Round and round the walls.", "hunt" => "I'm no hunter.", "farm" => "Mud to the knees.", _ => "I hate this work."
        });
        if (key != null && m.Like(key) > 0.5) lines.Add(key switch
        {
            "build" => "Straight and true. That'll stand.", "scout" => "Fine country out here.", "hunt" => "Fresh tracks. Good.", "farm" => "Good soil, this.", _ => "Good work, this."
        });
        if (m.Mood < -0.5) lines.Add(p.Estate == Estate.Serf ? "Bread or not, we work." : "Hard days.");
        if (m.Mood > 0.5) lines.Add("A fine day.");
        if (m.Ambition?.StartsWith("vengeance:") == true) lines.Add($"The {m.Ambition["vengeance:".Length..]} will pay.");
        if (m.Ambition == "knighthood" && p.Traits.Zeal > 0.5) lines.Add("One day they'll dub me. You'll see.");
        return lines.Count == 0 ? null : lines[mindRng.Next(lines.Count)];
    }

    private readonly Dictionary<(long, long), double> cameToAid = new();

    /// <summary>
    /// People stand by their own, and fear what has hurt them. When something goes for a man, his armed kin and friends
    /// close by come to him whether or not the marshal sent them (the brave and the close sooner); and someone who has
    /// learned to dread a kind of creature runs from it when it comes near, unless it is already on him.
    /// </summary>
    private void StandByOurOwn(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        if (!MindsEnabled) return;
        var hunted = snap.Sightings.Where(s => s.TargetingEntityId is long t && state.Knights.ContainsKey(t) && s.Stance != Stance.Tolerated).ToList();
        bool Fighting(long id) => result.Orders.TryGetValue(id, out var o) && o.Kind == OrderKind.Fight && o.Combat?.Stance != CombatStance.FallBack;
        foreach (var s in hunted)
        {
            long victimId = s.TargetingEntityId!.Value;
            var victim = state.Knights[victimId];
            var vk = alive.FirstOrDefault(k => k.EntityId == victimId);
            if (vk == null) continue;
            foreach (var k in alive)
            {
                if (k.EntityId == victimId || k.Weapon.Class == Tactics.WeaponClass.None || Fighting(k.EntityId) || k.Pos.HorizontalDistanceTo(vk.Pos) > 24) continue;
                if (!state.Knights.TryGetValue(k.EntityId, out var p) || !p.Adult) continue;
                bool kin = Knights.Family.Kin(p, victim) || p.SpouseId == victimId;
                int bond = p.BondWith(victimId);
                if (!kin && bond < Social.Friend) continue;
                if (p.Ranger && !kin && k.Pos.HorizontalDistanceTo(vk.Pos) > 10) continue; // a Ranger runs back only for his own blood
                double will = p.Traits.Courage + (kin ? 0.4 : 0.2) + bond / 200.0 + MindOf(p).Mood * 0.1;
                if (will < 0.75) continue;
                Assign(result, k.EntityId, new Order { Kind = OrderKind.Fight, Reason = $"to {victim.FirstName}'s aid",
                    Combat = new CombatOrder { BattleId = marshal.Current?.Id ?? "aid", Stance = CombatStance.Engage, TargetId = s.EntityId, Anchor = s.Pos, Facing = (s.Pos - k.Pos).HorizontalNormalized() } }, force: true);
                if (!cameToAid.TryGetValue((k.EntityId, victimId), out var when) || snap.RealSeconds - when > 300)
                {
                    cameToAid[(k.EntityId, victimId)] = snap.RealSeconds;
                    Social.Bond(state.Knights, victimId, k.EntityId, 6);
                    MindOf(victim).Remember(new Memory { Day = currentDayExact, Kind = "aid", Who = k.EntityId, Group = s.GroupKey, Feeling = 0.6, Weight = 0.8, Text = $"{p.FirstName} came to my side against the {s.GroupKey}." });
                }
            }
        }
        // Dread: the timid who have learned to fear a kind keep away from it.
        foreach (var k in alive)
        {
            if (Fighting(k.EntityId) || !state.Knights.TryGetValue(k.EntityId, out var p) || p.Traits.Courage >= 0.45) continue;
            var m = p.Mind;
            if (m == null || m.Feelings.Count == 0) continue;
            var dread = snap.Sightings.FirstOrDefault(s => s.Stance != Stance.Tolerated && m.Feelings.GetValueOrDefault(s.GroupKey) <= -0.5 && s.Pos.HorizontalDistanceTo(k.Pos) < 20 && s.TargetingEntityId != k.EntityId);
            if (dread == null) continue;
            var away = k.Pos + (k.Pos - dread.Pos).HorizontalNormalized() * 25;
            Assign(result, k.EntityId, new Order { Kind = OrderKind.Fight, Reason = $"keeps clear of the {dread.GroupKey}",
                Combat = new CombatOrder { BattleId = "dread", Stance = CombatStance.FallBack, FallBackTo = away, Anchor = away, Facing = (dread.Pos - k.Pos).HorizontalNormalized() } }, force: true);
        }
    }

    private int lastCamaraderieDay = -1;

    /// <summary>
    /// Once a day, people who work in the same gang get to know each other: like tempers become friends over weeks,
    /// clashing ones come to dislike each other. Friendships and grudges come out of the work, not out of dice alone.
    /// </summary>
    private void WorkCamaraderie(double now)
    {
        int day = (int)Math.Floor(now);
        if (!MindsEnabled || day == lastCamaraderieDay) return;
        lastCamaraderieDay = day;
        foreach (var party in Parties)
        {
            var ids = party.Members.Where(state.Knights.ContainsKey).ToList();
            if (ids.Count < 2) continue;
            for (int n = 0; n < Math.Min(6, ids.Count); n++)
            {
                long a = ids[mindRng.Next(ids.Count)], b = ids[mindRng.Next(ids.Count)];
                if (a == b) continue;
                int meet = Social.Meeting(state.Knights[a], state.Knights[b], mindRng);
                var pa = state.Knights[a]; var pbb = state.Knights[b];
                // Two who already hate each other, set to the same work: a quarrel, not camaraderie.
                if (pa.BondWith(b) <= Social.Grudge && pbb.BondWith(a) <= Social.Grudge)
                {
                    Social.Bond(state.Knights, a, b, -3);
                    foreach (var (x, y) in new[] { (pa, pbb), (pbb, pa) })
                    {
                        var mx = MindOf(x);
                        mx.Mood = Math.Clamp(mx.Mood - 0.05, -1, 1);
                        mx.Remember(new Memory { Day = now, Kind = "quarrel", Who = y.EntityId, Feeling = -0.4, Weight = 0.5, Text = $"Words with {y.FirstName} again." });
                    }
                    continue;
                }
                // Shared toil softens a little: most come to rub along.
                Social.Bond(state.Knights, a, b, Math.Clamp(meet / 2 + 1, -4, 5));
                // Gossip between friends: whom one hates, the other comes to dislike a little; whom one admires, the other warms to.
                if (state.Knights[a].BondWith(b) >= Social.Friend)
                    foreach (var (c, v) in state.Knights[a].Bonds.Where(x => x.Key != b && Math.Abs(x.Value) >= 50).Take(2).ToList())
                        if (state.Knights.ContainsKey(c)) { var pb = state.Knights[b]; pb.Bonds[c] = Math.Clamp(pb.BondWith(c) + Math.Sign(v) * 2, -100, 100); }
            }
        }
    }

    private static string AmbitionWords(string a) => a switch
    {
        "knighthood" => "the accolade", "land" => "land of a fief", "renown" => "renown", "family" => "a family", "holiness" => "holy orders",
        "freedom" => "freedom", "wander" => "the open road", "wealth" => "a master's seal", "a quiet life" => "a quiet life",
        _ when a.StartsWith("mastery:") => "mastery of " + Minds.Plain(a["mastery:".Length..]),
        _ when a.StartsWith("vengeance:") => "vengeance on the " + a["vengeance:".Length..],
        _ => a
    };

    /// <summary>The people's mood, by estate: a sour common folk make risings likelier; a sour knight is likelier to break away.</summary>
    public double MeanMood(Func<KnightProfile, bool> who)
    {
        var ms = state.Knights.Values.Where(who).Select(p => p.Mind?.Mood ?? 0).ToList();
        return ms.Count == 0 ? 0 : ms.Average();
    }

    /// <summary>A person speaking of themselves (talk, /holyorder mind).</summary>
    public string SpeakMind(KnightProfile p) => Minds.Speak(p, MindOf(p), currentDayExact, id => state.Knights.TryGetValue(id, out var o) ? o.FirstName : state.People.TryGetValue(id, out var r) ? r.Name : null);

    /// <summary>Everything about one mind, for the admin.</summary>
    public string DescribeMind(KnightProfile p)
    {
        var m = MindOf(p);
        string likes = string.Join(", ", m.Likes.OrderByDescending(kv => kv.Value).Select(kv => $"{Minds.Plain(kv.Key)} {(kv.Value > 0 ? "+" : "")}{kv.Value:0.00}"));
        string feel = string.Join(", ", m.Feelings.Where(kv => kv.Value < -0.05).Select(kv => $"{kv.Key} {kv.Value:0.00}"));
        string mems = string.Join("\n  ", m.Memories.OrderByDescending(x => x.Day).Take(8).Select(x => $"day {x.Day:0}: {x.Text} ({x.Feeling:+0.0;-0.0}, {Mind.Faded(x, currentDayExact):0.00})"));
        return $"{p.Styled}: mood {m.Mood:+0.00;-0.00}, wants {(m.Ambition != null ? AmbitionWords(m.Ambition) : "nothing yet")} (since day {m.AmbitionSince:0})"
               + (m.Achieved.Count > 0 ? $", has had {string.Join(", ", m.Achieved.Select(AmbitionWords))}" : "")
               + $"\nLikes: {(likes.Length > 0 ? likes : "nothing in particular")}" + (feel.Length > 0 ? $"\nFears/hates: {feel}" : "")
               + (mems.Length > 0 ? $"\nMemories:\n  {mems}" : "") + $"\nIn {(p.Female ? "her" : "his")} words: \"{SpeakMind(p)}\"";
    }
}

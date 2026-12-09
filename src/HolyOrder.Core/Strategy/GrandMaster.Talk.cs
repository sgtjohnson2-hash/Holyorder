using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>Conversation settings (the mod copies them from its config).</summary>
public sealed class TalkRules
{
    public bool Enabled = true;
    /// <summary>A player must be this close to a member to talk to him (local chat).</summary>
    public double Range = 8;
    /// <summary>Members ask a nearby player a question at most this often (real seconds per player).</summary>
    public double AskEverySeconds = 600;
    /// <summary>An unanswered question is forgotten after this many real seconds.</summary>
    public double AnswerWithinSeconds = 120;
}

/// <summary>A question a member put to a player, waiting for yes or no.</summary>
public sealed record PendingQuestion(long KnightId, string Kind, double AskedSeconds, V3 Where);

/// <summary>
/// Simple, rule-based talk in local chat. No language model: members recognise a handful of questions and yes/no,
/// and answer only from what they themselves know (their own news, their seat's news, the calendar, the tithe roll).
/// </summary>
public sealed partial class GrandMaster
{
    public TalkRules TalkSettings { get; } = new();
    private readonly Dictionary<string, PendingQuestion> pending = new();
    private readonly Dictionary<string, double> lastAsked = new();

    private static readonly Regex Yes = new(@"^\W*(yes|yea|yeah|yep|aye|sure|ok|okay|i will|i shall|i do|i have|very well|of course|indeed)\b", RegexOptions.IgnoreCase);
    private static readonly Regex No = new(@"^\W*(no|nay|nope|never|i won'?t|i will not|i shall not|i don'?t|i do not|i haven'?t|i have not|not)\b", RegexOptions.IgnoreCase);

    /// <summary>A player said something near members. Returns who answers and what, or null if nobody does.</summary>
    public (long KnightId, string Text)? Hear(string player, V3 playerPos, string text, IReadOnlyList<(long Id, V3 Pos)> membersNear, double realSeconds, double nowDays)
    {
        if (!TalkSettings.Enabled) return null;
        text = text.Trim();
        if (text.Length == 0) return null;
        var stance = relations.Classify("game:player", player, false);
        if (stance == Stance.Unclean) return null; // they don't talk with the unclean

        // Which member: one named in the message, else the nearest within range.
        var near = membersNear.Where(m => state.Knights.ContainsKey(m.Id) && m.Pos.HorizontalDistanceTo(playerPos) <= TalkSettings.Range).OrderBy(m => m.Pos.HorizontalDistanceTo(playerPos)).ToList();
        if (near.Count == 0) return null;
        var named = near.FirstOrDefault(m => Regex.IsMatch(text, $@"\b{Regex.Escape(state.Knights[m.Id].FirstName)}\b", RegexOptions.IgnoreCase));
        long id = named.Id != 0 ? named.Id : near[0].Id;
        var me = state.Knights[id];

        // An answer to a question he was asked?
        if (pending.TryGetValue(player, out var q) && realSeconds - q.AskedSeconds < TalkSettings.AnswerWithinSeconds)
        {
            bool yes = Yes.IsMatch(text), no = !yes && No.IsMatch(text);
            if (yes || no)
            {
                pending.Remove(player);
                var speaker = state.Knights.ContainsKey(q.KnightId) ? q.KnightId : id;
                return (speaker, Answered(player, q, yes, playerPos, nowDays));
            }
        }
        return (id, Reply(player, playerPos, text, me, stance, nowDays));
    }

    private string Answered(string player, PendingQuestion q, bool yes, V3 playerPos, double now)
    {
        switch (q.Kind)
        {
            case "tithe":
                return yes
                    ? $"Then put {TerritorySettings.TitheValue:0} worth in the tithe chest by the gate, and you are under our protection for {TerritorySettings.TithePeriodDays:0} days."
                    : "Then you are no subject of ours. Keep clear of the walls, and look to yourself when the unclean come.";
            case "seen":
                if (!yes) return "Good. May it stay that way.";
                // A traveller's word: a rumour, placed where he stands, that travels like any other.
                var n = new NewsItem { Id = ++state.LastNewsId, Kind = "enemy", Group = "unclean (a traveller's word)", Pos = playerPos, Count = 1, SeenDays = now };
                state.NewsItems[n.Id] = n;
                CarriedBy(q.KnightId)[n.Id] = new Heard { Id = n.Id, Pos = n.Pos, Count = 1, Hops = 1, HeardDays = now, Seen = now };
                return "I'll carry word of it to the motherhouse. Our thanks, traveller.";
            case "pray":
                return yes ? "Good. We keep the hours at the altar: Kindling at dawn, Zenith at noon, Embers at dusk." : "As you will. The Sun burns for all the same.";
            default:
                return yes ? "Good." : "So be it.";
        }
    }

    private string Reply(string player, V3 playerPos, string text, KnightProfile me, Stance stance, double now)
    {
        string t = text.ToLowerInvariant();
        bool subject = state.Subjects.TryGetValue(player, out var sub) && sub.IsProtected(now);
        bool question = t.Contains('?') || Regex.IsMatch(t, @"^\W*(are|is|do|does|did|have|has|can|will|would|where|who|what|when|any|how)\b");

        // Danger: answered from what this man himself has heard.
        var danger = Regex.Match(t, @"\b(orcs?|orks?|goblins?|drifters?|unclean|enem(y|ies)|danger|bandits?|brigands?|outlaws?|highwaymen|rebels?|wolves|raiders?)\b");
        if (danger.Success && question) return WhatIHeard(me, danger.Value, playerPos, now);

        if (Regex.IsMatch(t, @"\b(tithe|pay|paid|protect(ed|ion)?|subject)\b"))
        {
            if (sub != null && sub.IsProtected(now)) return $"Yes. You are under our protection for another {sub.PaidUntilDays - now:0.#} days.";
            return "No, you are not under our protection. " + Ask(player, me, "tithe", playerPos);
        }
        if (Regex.IsMatch(t, @"\b(holy ?day|feast|fast|sabbath|today)\b"))
        {
            if (today != null) return $"Yes. Today is {today.Name}. {today.Sermon}";
            return Society.IsSabbath(currentDay) ? "Yes. It is the Sabbath. No servile work today." : "No. It is an ordinary day. We work and keep the hours.";
        }
        if (Regex.IsMatch(t, @"\b(join|enlist|take the vows|become a knight)\b"))
            return "No. The Order raises its own. But a subject who pays the tithe is never turned away from our walls.";
        if (Regex.IsMatch(t, @"\b(lord|master|leads?|leader|in charge|grand master)\b"))
        {
            var gm = state.GrandMasterId is long g && state.Knights.TryGetValue(g, out var gp) ? gp.Styled : "no one, for now";
            var mine = me.ServesKnightId is long l && state.Knights.TryGetValue(l, out var lp) ? $" I serve {lp.Styled}." : "";
            return $"The Grand Master is {gm}.{mine}";
        }
        if (Regex.IsMatch(t, @"\b(castle|motherhouse|home|keep|fort)\b") && Regex.IsMatch(t, @"\bwhere\b") && HomeV is V3 h)
        {
            double d = h.HorizontalDistanceTo(playerPos);
            return d < 30 ? "You're standing in it." : $"The motherhouse lies {d:0} blocks {Compass(h - playerPos)} of here.";
        }
        if (Regex.IsMatch(t, @"\b(trade|buy|sell)\b")) return "No. We don't keep a market. Our steward deals with the travelling traders.";
        if (Regex.IsMatch(t, @"\bare you (a )?knight\b")) return me.Estate.Rank() >= Estate.Knight.Rank() ? "Yes. I have been dubbed." : $"No. I am {Article(me.Estate)}.";
        if (Regex.IsMatch(t, @"\bare you (a )?ranger\b")) return me.Ranger ? "Yes. I keep the woods for the Grand Master." : "No.";
        if (Regex.IsMatch(t, @"\b(pray|prayer|god|sun|faith)\b")) return "The Ashen Sun burns for all. " + Ask(player, me, "pray", playerPos);
        if (Regex.IsMatch(t, @"^\W*(hello|hail|greetings|good (morning|day|evening)|well met|hi)\b"))
        {
            string greet = subject ? $"Well met, {player}." : stance == Stance.Tolerated ? $"Hail, {player}." : "State your business, stranger.";
            return lastRealSeconds - lastAsked.GetValueOrDefault(player, -1e9) > TalkSettings.AskEverySeconds / 4 && !pending.ContainsKey(player) ? greet + " " + Ask(player, me, subject ? "seen" : "tithe", playerPos) : greet;
        }
        // About themselves: they answer from their own mind (what they want, what weighs on them), more freely to friends of the Order.
        if (MindsEnabled && Regex.IsMatch(t, @"\b(how are you|how do you fare|how goes it|how fare you|what do you (want|wish|desire|dream|hope)|what troubles|are you (happy|well|content|sad)|tell me about yourself|who are you|what ails)\b"))
            return stance == Stance.Suspect && me.Traits.Discipline > 0.6 ? "That's my own business, stranger." : $"I am {me.Name}. " + SpeakMind(me);
        if (question) return me.Traits.Zeal > 0.7 ? "That is not for me to say." : "I can't say.";
        return "";
    }

    private static string Article(Estate e) => e switch
    {
        Estate.ManAtArms => "a man-at-arms", Estate.Serf => "a serf of the Order", Estate.Sergeant => "a sergeant", Estate.Squire => "a squire", _ => "a " + e.ToString().ToLowerInvariant()
    };

    /// <summary>What this man knows of danger: his own head and his seat's news, the freshest first.</summary>
    private string WhatIHeard(KnightProfile me, string what, V3 from, double now)
    {
        var known = new Dictionary<int, Heard>(KnownAt(HomeSeatOf(me)));
        foreach (var (k, v) in CarriedBy(me.EntityId)) if (!known.TryGetValue(k, out var had) || had.Seen < v.Seen) known[k] = v;
        if (!NewsSettings.Enabled) foreach (var i in state.Intel.Values) known[-i.Group.GetHashCode()] = new Heard { Pos = i.LastSeen, Count = i.MaxSeenTogether, Seen = i.LastSeenDays };
        string w = what.ToLowerInvariant();
        string[] keys = w switch
        {
            _ when Regex.IsMatch(w, "^(orc|ork|goblin)") => new[] { "orc", "ork", "goblin" },
            _ when Regex.IsMatch(w, "^(bandit|brigand|outlaw|highwaymen|raider)") => new[] { "brigand", "highwaymen", "outlaw", "wolfshead" },
            _ when w.StartsWith("rebel") => new[] { "rebel" },
            _ when w.StartsWith("drifter") => new[] { "drifter" },
            _ when w.StartsWith("wol") => new[] { "wolf" },
            _ => Array.Empty<string>() // the unclean, enemies, danger: anything
        };
        var hits = known.Values.Select(h => (h, n: state.NewsItems.TryGetValue(h.Id, out var n) ? n : null))
            .Where(x => now - x.h.Seen < 2 && x.h.Pos.HorizontalDistanceTo(from) < 200)
            .Where(x => keys.Length == 0 || keys.Any(k => (x.n?.Group ?? "").Contains(k, StringComparison.OrdinalIgnoreCase)) || (x.n?.Kind == "rebellion" && keys.Contains("rebel")))
            .OrderBy(x => x.h.Pos.HorizontalDistanceTo(from)).ToList();
        if (hits.Count == 0) return $"Not that I've heard. {(me.Ranger ? "And I'd have heard." : "But I don't hear everything.")}";
        var (best, item) = hits[0];
        string who = item?.Kind == "rebellion" ? $"the rebels of {item.Place}" : item?.Group ?? what;
        string rumour = best.Hops > 1 ? " So it's said, at least." : best.Hops == 1 ? " I had it from a brother." : " I saw them myself.";
        double d = best.Pos.HorizontalDistanceTo(from);
        return $"Yes. {(best.Count > 1 ? best.Count + " of " : "")}{who}, about {d:0} blocks {Compass(best.Pos - from)} of here, {Ago(now - best.Seen)} ago.{rumour}";
    }

    /// <summary>Put a yes/no question to a player and remember it.</summary>
    private string Ask(string player, KnightProfile me, string kind, V3 where)
    {
        pending[player] = new PendingQuestion(me.EntityId, kind, lastRealSeconds, where);
        lastAsked[player] = lastRealSeconds;
        return kind switch
        {
            "tithe" => "Will you pay the tithe?",
            "seen" => "Have you seen any of the unclean on your road?",
            "pray" => "Will you pray with us?",
            _ => "Well?"
        };
    }

    private double lastRealSeconds;

    /// <summary>Each think: a member near a player he hasn't spoken to lately may ask him something.</summary>
    private void AskPassersBy(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        lastRealSeconds = snap.RealSeconds;
        if (!TalkSettings.Enabled) return;
        foreach (var key in pending.Where(kv => snap.RealSeconds - kv.Value.AskedSeconds > TalkSettings.AnswerWithinSeconds).Select(kv => kv.Key).ToList()) pending.Remove(key);
        foreach (var s in snap.Sightings.Where(s => s.IsPlayer && s.Stance is not Stance.Unclean))
        {
            if (snap.RealSeconds - lastAsked.GetValueOrDefault(s.PlayerName!, -1e9) < TalkSettings.AskEverySeconds) continue;
            var k = alive.Where(k => k.Pos.HorizontalDistanceTo(s.Pos) <= TalkSettings.Range && !(current.TryGetValue(k.EntityId, out var o) && o.Kind == OrderKind.Fight))
                .OrderBy(k => k.Pos.HorizontalDistanceTo(s.Pos)).FirstOrDefault();
            if (k == null) continue;
            var me = state.Knights[k.EntityId];
            bool subject = state.Subjects.TryGetValue(s.PlayerName!, out var sub) && sub.IsProtected(snap.TotalDays);
            bool inLands = ClaimAt(s.Pos) != null;
            string kind = !subject && inLands ? "tithe" : rng.NextDouble() < 0.7 ? "seen" : "pray";
            string lead = kind == "tithe" ? $"You're on the Order's land, {s.PlayerName}." : $"Hail, {s.PlayerName}.";
            result.Talk.Add((k.EntityId, s.PlayerName!, lead + " " + Ask(s.PlayerName!, me, kind, s.Pos)));
        }
    }
}

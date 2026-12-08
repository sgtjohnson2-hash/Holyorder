using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// The rival (Bill's plan, item 6): the Order and the wyrmbond ork clans meet, trade, feud and fight. The Order is
/// xenophobic, so its first answer to an ork is no; but a hungry Order short of what an envoy brings may take the
/// trade, a Grand Master who has buried too many may ask for a truce when the blood debt allows, and a zealous one
/// with the strength for it declares war. Everything is from what our people saw or were told: an envoy is answered
/// only once one of ours can see it, a muster is known only when seen.
/// </summary>
public sealed partial class GrandMaster
{
    /// <summary>Envoys the Order will not strike while they parley (the mod marks them Tolerated).</summary>
    public HashSet<long> ParleyWith { get; } = new();
    /// <summary>Envoys the Order has decided to cut down.</summary>
    public HashSet<long> StrikeEnvoys { get; } = new();
    /// <summary>Clans at truce with the Order now (their orks on their own land are watched, not attacked).</summary>
    public HashSet<int> TruceClans { get; } = new();
    private readonly Dictionary<long, string> envoyAnswered = new();
    private double lastClanCouncilDays = -1;

    private void OrkDealings(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        double now = snap.TotalDays;
        foreach (var c in snap.OrkClans)
        {
            if (!state.Clans.TryGetValue(c.Id, out var d))
            {
                state.Clans[c.Id] = d = new ClanDealings { Name = c.Name, FirstMetDays = now };
                D.Note($"The Order has met the orks of {c.Name}.");
            }
            if (c.Feud) TruceClans.Remove(c.Id);
            else if (d.TruceDays >= 0 && d.TruceDays > d.WarDays) TruceClans.Add(c.Id);
        }
        var clans = snap.OrkClans.ToDictionary(c => c.Id);
        var gmP = state.GrandMasterId is long g && state.Knights.TryGetValue(g, out var gp) ? gp : null;
        double zeal = gmP?.Traits.Zeal ?? 0.5, courage = gmP?.Traits.Courage ?? 0.5;

        // Envoys: answer once one of ours can see one standing at the border (or walking up).
        foreach (var e in snap.OrkEnvoys.Where(e => e.Phase is 2 or 3))
        {
            ParleyWith.Add(e.EnvoyId);
            if (envoyAnswered.ContainsKey(e.EnvoyId)) continue;
            clans.TryGetValue(e.ClanId, out var clan);
            var d = state.Clans.TryGetValue(e.ClanId, out var dd) ? dd : null;
            string goods = e.Goods ?? "";
            int have = goods.Length > 0 ? Have(snap.Stockpile, new List<string> { goods }) : 0;
            bool shortOf = goods.Length > 0 && !IsFoodish(goods) && have < e.Qty * 2; // food only when hungry (below)
            bool hungry = goods.Length > 0 && IsFoodish(goods) && snap.Stockpile.GetValueOrDefault(EquipmentPolicy.FoodKey) < alive.Count * 400;
            string answer;
            if (clan?.Feud == true || zeal > 0.85 && (clan?.Standing ?? 0) < 0) answer = "attack";
            else if ((shortOf || hungry) && (clan?.Standing ?? -20) > -40 && PayFor(snap) is (string pay, int qty))
            {
                answer = "trade";
                // The nearest man who can be spared carries the payment out to the envoy.
                var trader = alive.Where(k => !(current.TryGetValue(k.EntityId, out var o) && o.Kind == OrderKind.Fight) && state.Knights.TryGetValue(k.EntityId, out var p) && p.Adult && !p.Ranger)
                    .OrderBy(k => k.Pos.HorizontalDistanceTo(e.Pos)).FirstOrDefault();
                if (trader == null) answer = "refuse";
                else
                {
                    Assign(result, trader.EntityId, new Order { Kind = OrderKind.Trade, RecipeId = "envoy", TargetEntityId = e.EnvoyId, ResourceKind = pay, Quantity = qty,
                        Target = e.Pos, Reason = $"trade with the envoy of {clan?.Name ?? "the orks"}" }, force: true);
                    if (d != null) d.Trades++;
                    D.Note($"An envoy of {clan?.Name ?? "the orks"} comes with {e.Qty} {Short(goods)}. We are short of it: {state.Knights[trader.EntityId].FirstName} takes {qty} {Short(pay)} out to trade.");
                }
            }
            else answer = "refuse";
            envoyAnswered[e.EnvoyId] = answer;
            if (answer == "refuse") { result.EnvoyAnswers.Add((e.EnvoyId, "refuse")); if (d != null) d.Refusals++; D.Note($"An envoy of {clan?.Name ?? "the orks"} is sent away unheard."); }
            if (answer == "attack")
            {
                ParleyWith.Remove(e.EnvoyId); StrikeEnvoys.Add(e.EnvoyId);
                result.EnvoyAnswers.Add((e.EnvoyId, "attack"));
                if (d != null) d.EnvoysAttacked++;
                D.Note($"An envoy of {clan?.Name ?? "the orks"} comes under a branch. The Grand Master will have none of it: cut him down.");
            }
        }
        foreach (var id in ParleyWith.Where(id => !snap.OrkEnvoys.Any(e => e.EnvoyId == id) && !current.Values.Any(o => o.TargetEntityId == id)).ToList()) ParleyWith.Remove(id);

        // Musters seen: word of it like any sighting of the enemy (the calls to arms answer it).
        foreach (var m in snap.OrkMusters)
        {
            var seers = alive.Where(k => k.Pos.HorizontalDistanceTo(m.Pos) < 48).ToList();
            if (seers.Count == 0) continue;
            var same = state.NewsItems.Values.FirstOrDefault(n => n.Kind == "enemy" && n.Group == "orc" && now - n.SeenDays < 0.5 && n.Pos.HorizontalDistanceTo(m.Pos) < 40);
            var n = same ?? new NewsItem { Id = ++state.LastNewsId, Kind = "enemy", Group = "orc", SeenBy = seers[0].EntityId };
            if (same == null) D.Note($"{state.Knights[seers[0].EntityId].FirstName} sees {m.Warriors} orks of {(clans.TryGetValue(m.ClanId, out var mc) ? mc.Name : "a clan")} gathering for war.");
            n.Pos = m.Pos; n.SeenDays = now; n.Count = Math.Max(n.Count, m.Warriors);
            Witness(n, seers, now);
        }

        // Once a day the Grand Master weighs his word to each clan he knows.
        if (now - lastClanCouncilDays < 1 || gmP == null) return;
        lastClanCouncilDays = now;
        foreach (var c in snap.OrkClans)
        {
            var d = state.Clans[c.Id];
            if (now - d.LastSaidDays < 2) continue;
            int ourDead = state.DeathCauses.Where(kv => kv.Key.Contains("orc") || kv.Key.Contains("ork")).Sum(kv => kv.Value);
            double ours = alive.Where(k => state.Knights.TryGetValue(k.EntityId, out var p) && p.IsFighter && k.Weapon.Class != Tactics.WeaponClass.None).Sum(Tactics.BattleCommander.KnightStrength);
            double theirs = Math.Max(1, (state.Intel.TryGetValue("orc", out var iv) ? iv.MaxSeenTogether : 6)) * 30 * D.ThreatOf("orc") * 1.3;
            if (c.Feud && c.BloodOwed <= 1 && (ourDead >= 6 || courage < 0.4 || ours < theirs))
            {
                result.ClanDeclarations.Add((c.Id, "truce"));
                d.TruceDays = now; d.LastSaidDays = now;
                D.Note($"The Grand Master sends to {c.Name}: enough blood. A truce, for now. Many of the brothers do not like it.");
                foreach (var p in state.Knights.Values.Where(p => p.Traits.Zeal > 0.7)) { var m = MindOf(p); m.Mood = Math.Clamp(m.Mood - 0.05, -1, 1); }
            }
            else if (!c.Feud && c.Standing < -40 && zeal > 0.6 && ours > theirs * 2)
            {
                result.ClanDeclarations.Add((c.Id, "war"));
                d.WarDays = now; d.LastSaidDays = now; TruceClans.Remove(c.Id);
                D.Note($"The Grand Master declares war on {c.Name}. The unclean will be driven from the land.");
            }
        }
    }

    private static bool IsFoodish(string code) =>
        code.Contains("meat") || code.Contains("grain") || code.Contains("bread") || code.Contains("fruit") || code.Contains("vegetable") || code.Contains("fish") || code.Contains("flour");

    /// <summary>What the Order can spare to pay an envoy: its most plentiful plain material (never food, tools or weapons).</summary>
    private (string, int)? PayFor(WorldSnapshot snap)
    {
        var plain = snap.Stockpile.Where(kv => kv.Key != EquipmentPolicy.FoodKey && kv.Value >= 16
                && (kv.Key.Contains("log") || kv.Key.Contains("stone") || kv.Key.Contains("clay") || kv.Key.Contains("firewood") || kv.Key.Contains("plank") || kv.Key.Contains("flint") || kv.Key.Contains("hide") || kv.Key.Contains("fiber")))
            .OrderByDescending(kv => kv.Value).FirstOrDefault();
        return plain.Key == null ? null : (plain.Key, Math.Min(16, plain.Value / 4));
    }
}

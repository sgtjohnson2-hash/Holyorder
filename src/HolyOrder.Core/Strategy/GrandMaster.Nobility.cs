using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knights;

namespace HolyOrder.Core.Strategy;

/// <summary>
/// The nobility as a medieval nobility worked: marriages arranged between houses by their heads, with dowries and
/// betrothals, refusals remembered as slights; houses with heads, heirs by primogeniture, cadet branches founded by
/// younger sons who are given land, and prestige earned by deeds; and the Grand Master's council of great officers
/// and heads of houses, which debates war and grants of land before the Grand Master acts.
/// </summary>
public sealed partial class GrandMaster
{
    private readonly Dictionary<long, double> lastSuit = new();

    // ---------------------------------------------------------------- houses

    /// <summary>Daily: each house's prestige from its members' deeds, its head and its heir.</summary>
    private void UpdateHouses(double now)
    {
        foreach (var h in state.Houses.Values.Where(h => !h.Abroad))
        {
            var members = state.Knights.Values.Where(p => p.Surname == h.Surname).ToList();
            if (members.Count == 0) continue;
            int deeds = members.Sum(p => p.BattlesSurvived * 2 + p.Kills + p.Renown / 5 + (p.Office != Office.None ? 5 : 0));
            h.Prestige = deeds + h.Fiefs.Count * 15 + h.Honour;
            if (h.HeadId is not long head || !state.Knights.ContainsKey(head))
            {
                var next = h.HeirId is long heir && state.Knights.TryGetValue(heir, out var hp) && hp.Adult ? hp
                    : members.Where(p => p.Adult).OrderByDescending(p => p.Estate.Rank()).ThenBy(p => p.BornDays ?? p.JoinedTotalDays).FirstOrDefault();
                if (next != null && next.EntityId != h.HeadId)
                {
                    h.HeadId = next.EntityId;
                    D.Note($"{next.Styled} is now head of {h.Name}.");
                }
            }
            if (h.HeadId is long hd && state.Knights.TryGetValue(hd, out var headP))
                h.HeirId = Heraldry.HeirOf(headP, state.Knights.Values.Where(p => p.EntityId != hd), adultsOnly: false)?.EntityId;
        }
    }

    private NobleHouse? HouseOf(KnightProfile p) => state.Houses.TryGetValue(p.Surname, out var h) ? h : null;
    private NobleHouse? BirthHouseOf(KnightProfile p) => state.Houses.TryGetValue(p.MaidenSurname ?? p.Surname, out var h) ? h : null;
    private int PrestigeOf(NobleHouse? h) => h?.Prestige ?? 0;

    /// <summary>Who answers for a person in a match: the head of her (birth) house, else her father, else herself.</summary>
    private KnightProfile HeadFor(KnightProfile p)
    {
        if (BirthHouseOf(p)?.HeadId is long h && state.Knights.TryGetValue(h, out var head) && head.EntityId != p.EntityId) return head;
        if (p.FatherId is long f && state.Knights.TryGetValue(f, out var father)) return father;
        return p;
    }

    /// <summary>
    /// A younger son given land founds a cadet branch: "Kell of Greyfen", with its own arms differenced from the
    /// parent's, and close ties to it. The head and the heir stay in the main line.
    /// </summary>
    private void MaybeFoundCadet(KnightProfile knight, string fief, double now)
    {
        var parent = HouseOf(knight);
        if (parent == null && knight.FatherId is long f && state.Knights.TryGetValue(f, out var father) && father.Estate == Estate.Noble && father.Surname == knight.Surname)
            parent = HouseFor(father, now);
        if (parent == null || parent.HeadId == knight.EntityId) return;
        if (parent.HeadId is long hd && state.Knights.TryGetValue(hd, out var head))
            parent.HeirId = Heraldry.HeirOf(head, state.Knights.Values.Where(p => p.EntityId != hd), adultsOnly: false)?.EntityId;
        if (parent.HeirId == knight.EntityId) return;
        string old = knight.Surname, cadet = $"{old} of {fief}";
        knight.Surname = cadet;
        knight.Name = $"{knight.FirstName} {cadet}";
        if (state.People.TryGetValue(knight.EntityId, out var rec)) rec.Name = knight.Name;
        foreach (var kin in state.Knights.Values.Where(p => (p.SpouseId == knight.EntityId || p.FatherId == knight.EntityId) && p.Surname == old))
        {
            if (kin.SpouseId == knight.EntityId) kin.MaidenSurname ??= old;
            kin.Surname = cadet; kin.Name = $"{kin.FirstName} {cadet}";
        }
        var h = new NobleHouse { Surname = cadet, Arms = parent.Arms + ", a bordure for difference", HeadId = knight.EntityId, FoundedDays = now, ParentHouse = old };
        state.Houses[cadet] = h;
        state.HouseRelations[Social.HouseKey(old, cadet)] = 60;
        D.Note($"{knight.Styled} founds a cadet branch of {parent.Name}: {h.Name}. Its arms: {h.Arms}.");
    }

    // ---------------------------------------------------------------- courtship

    /// <summary>
    /// Daily: unmarried lords seek matches through the heads of houses. A suit is weighed by the standing of the two
    /// houses, how they stand with each other and the people themselves; an accepted suit is a betrothal with a dowry
    /// pledged, a refused one a slight that both houses remember.
    /// </summary>
    private void Courtship(double now, ISet<long> aliveIds)
    {
        SettleBetrothals(aliveIds);
        CourtshipRound(now, aliveIds);
    }

    /// <summary>Betrothals that ended: wed (the dowry's honour passes), or broken (a slight between the houses).</summary>
    private void SettleBetrothals(ISet<long> aliveIds)
    {
        foreach (var b in state.Betrothals.ToList())
        {
            if (!state.Knights.TryGetValue(b.ManId, out var m) || !state.Knights.TryGetValue(b.WomanId, out var w)
                || !aliveIds.Contains(b.ManId) || !aliveIds.Contains(b.WomanId)) { state.Betrothals.Remove(b); continue; }
            if (m.SpouseId == w.EntityId)
            {
                // Wed: the dowry's honour passes to the groom's house.
                state.Betrothals.Remove(b);
                if (HouseOf(m) is NobleHouse gh) gh.Honour += b.DowryMarks / 2;
                continue;
            }
            bool broken = m.SpouseId != null || w.SpouseId != null || m.Clergy != ClergyRank.None || w.Clergy != ClergyRank.None
                          || HouseStanding(m, w) <= -30 || m.BondWith(w.EntityId) <= -40
                          // His name was stained since the promise, and her proud kin will not have it.
                          || (NameWorth(HouseOf(m)) <= -6 && NameWorth(BirthHouseOf(w)) >= 0 && HeadFor(w).Traits.Zeal > 0.6);
            if (broken)
            {
                state.Betrothals.Remove(b);
                HouseTie(m.Surname, w.MaidenSurname ?? w.Surname, -10, $"the broken betrothal of {m.FirstName} and {w.FirstName}");
                D.Note($"The betrothal of {m.Styled} and {w.FirstName} is broken.");
            }
        }

    }

    private void CourtshipRound(double now, ISet<long> aliveIds)
    {
        if (now - state.LastCourtshipDays < 1) return;
        state.LastCourtshipDays = now;
        var promised = state.Betrothals.SelectMany(b => new[] { b.ManId, b.WomanId }).ToHashSet();
        var free = state.Knights.Values.Where(p => aliveIds.Contains(p.EntityId) && Knights.Family.CanMarry(p, state.GrandMasterId) && !promised.Contains(p.EntityId)).ToList();
        foreach (var suitor in free.Where(p => !p.Female && p.Estate.IsLord()).OrderByDescending(p => p.Estate.Rank()).ToList())
        {
            if (promised.Contains(suitor.EntityId)) continue;
            if (lastSuit.TryGetValue(suitor.EntityId, out var ls) && now - ls < 2) continue;
            var choices = free.Where(w => w.Female && !promised.Contains(w.EntityId) && Math.Abs(w.Estate.Rank() - suitor.Estate.Rank()) <= 1
                                          && !Knights.Family.Kin(suitor, w) && (w.MaidenSurname ?? w.Surname) != suitor.Surname).ToList();
            if (choices.Count == 0) continue;
            var bride = choices.OrderByDescending(w => PrestigeOf(BirthHouseOf(w)) * 0.05 + NameWorth(BirthHouseOf(w)) * 0.05 + HouseStanding(suitor, w) * 0.03 + suitor.BondWith(w.EntityId) * 0.02 + rng.NextDouble()).First();
            lastSuit[suitor.EntityId] = now;
            var hisHead = HeadFor(suitor);
            var herHead = HeadFor(bride);
            int his = PrestigeOf(HouseOf(suitor)), hers = PrestigeOf(BirthHouseOf(bride));
            double p = 0.45 + (his - hers) / 200.0 + HouseStanding(suitor, bride) / 150.0 + herHead.BondWith(suitor.EntityId) / 200.0 + bride.BondWith(suitor.EntityId) / 150.0;
            // A name is judged: a good one opens doors, a stained one closes them, and a proud house will hardly
            // give a daughter to a name it despises.
            double hisName = NameWorth(HouseOf(suitor)), herName = NameWorth(BirthHouseOf(bride));
            p += Math.Clamp(hisName / 40.0, -0.25, 0.15);
            if (herName >= 5 && hisName <= -3) p *= 0.3;
            int dowry = 10 + Math.Max(0, hers) / 4;
            string asker = hisHead.EntityId == suitor.EntityId ? suitor.Styled : $"{hisHead.Styled}, for {suitor.FirstName},";
            string answerer = herHead.EntityId == bride.EntityId ? bride.FirstName : herHead.Styled;
            if (rng.NextDouble() < Math.Clamp(p, 0.05, 0.95))
            {
                state.Betrothals.Add(new Betrothal { ManId = suitor.EntityId, WomanId = bride.EntityId, SinceDays = now, DowryMarks = dowry });
                promised.Add(suitor.EntityId); promised.Add(bride.EntityId);
                Social.Bond(state.Knights, suitor.EntityId, bride.EntityId, 15);
                HouseTie(suitor.Surname, bride.MaidenSurname ?? bride.Surname, 8, $"the betrothal of {suitor.FirstName} and {bride.FirstName}");
                D.Note($"{asker} asks for the hand of {bride.FirstName}. {answerer} agrees: they are betrothed, a dowry of {dowry} marks pledged.");
            }
            else
            {
                Social.Bond(state.Knights, suitor.EntityId, herHead.EntityId, -20);
                HouseTie(suitor.Surname, bride.MaidenSurname ?? bride.Surname, -10, $"the refused suit of {suitor.FirstName}");
                D.Note($"{asker} asks for the hand of {bride.FirstName}. {answerer} refuses him. It is not forgotten.");
            }
        }

        // Allies whose heads have come to hate each other drift apart.
        foreach (var (key, v) in state.HouseRelations.ToList())
        {
            if (v < 30) continue;
            var parts = key.Split('|');
            if (parts.Length != 2 || !state.Houses.TryGetValue(parts[0], out var a) || !state.Houses.TryGetValue(parts[1], out var b)) continue;
            if (a.HeadId is long ha && b.HeadId is long hb && state.Knights.TryGetValue(ha, out var pa) && pa.BondWith(hb) <= -40)
                HouseTie(a.Surname, b.Surname, -5, $"the quarrel of {pa.FirstName} and {state.Knights[hb].FirstName}");
        }
    }

    /// <summary>Family.Update's gate on weddings: a lord marries only the one he is betrothed to; a betrothed person no one else.</summary>
    private bool MayWed(KnightProfile man, KnightProfile woman)
    {
        var b = state.Betrothals.FirstOrDefault(x => x.ManId == man.EntityId || x.WomanId == woman.EntityId || x.ManId == woman.EntityId || x.WomanId == man.EntityId);
        if (b != null) return b.ManId == man.EntityId && b.WomanId == woman.EntityId;
        return !(man.Estate.IsLord() || woman.Estate.IsLord());
    }

    // ---------------------------------------------------------------- the council

    /// <summary>The Grand Master's council: the great officers and the heads of the houses, at the motherhouse.</summary>
    private List<KnightProfile> CouncilMembers(ISet<long>? aliveIds = null)
    {
        var great = new[] { Office.Seneschal, Office.Marshal, Office.Steward, Office.Constable, Office.Chamberlain, Office.Chaplain };
        var heads = state.Houses.Values.Where(h => !h.Abroad && h.HeadId != null).Select(h => h.HeadId!.Value).ToHashSet();
        var extra = ExtraCounsellors().Select(p => p.EntityId).ToHashSet();
        return state.Knights.Values.Where(p => p.Adult && (p.EntityId == state.GrandMasterId || great.Contains(p.Office) || heads.Contains(p.EntityId) || extra.Contains(p.EntityId))
                                               && (aliveIds == null || aliveIds.Contains(p.EntityId)))
            .OrderByDescending(p => p.EntityId == state.GrandMasterId).ThenByDescending(p => p.Estate.Rank()).ToList();
    }

    /// <summary>
    /// The council debates a yes-or-no question. Each counsellor leans by his own temper and interests; the Grand
    /// Master's voice counts double. Fewer than three counsellors: the Grand Master decides alone (he leans yes).
    /// </summary>
    private bool CouncilAgrees(string question, Func<KnightProfile, double> lean, double now)
    {
        var council = CouncilMembers();
        if (council.Count < 3) return true;
        var ayes = new List<string>(); var nays = new List<string>();
        double score = 0;
        foreach (var c in council)
        {
            double v = lean(c) + (rng.NextDouble() - 0.5) * 0.4;
            double w = c.EntityId == state.GrandMasterId ? RulerVoice : 1;
            score += Math.Sign(v) * w;
            (v > 0 ? ayes : nays).Add(c.FirstName);
        }
        bool carried = score > 0;
        NoteCouncilVerdict(carried, lean);
        Log($"Council on {question}: for {(ayes.Count > 0 ? string.Join(", ", ayes) : "none")}; against {(nays.Count > 0 ? string.Join(", ", nays) : "none")}. {(carried ? "Carried." : "Refused.")}", now);
        return carried;
    }

    /// <summary>The council chooses among candidates: each counsellor backs the one he favours (merit, blood, friendship, house).</summary>
    private KnightProfile CouncilChooses(string question, List<KnightProfile> candidates, Func<KnightProfile, double> merit, double now)
    {
        var council = CouncilMembers();
        if (council.Count < 3 || candidates.Count == 1) return candidates[0];
        var votes = candidates.ToDictionary(c => c.EntityId, _ => 0.0);
        var backers = candidates.ToDictionary(c => c.EntityId, _ => new List<string>());
        foreach (var m in council.Where(m => !candidates.Contains(m))) // no man votes on his own claim
        {
            var pick = candidates.OrderByDescending(c => merit(c) + (c.Surname == m.Surname ? 3 : 0) + m.BondWith(c.EntityId) / 25.0
                                                         + Math.Clamp(NameWorth(BirthHouseOf(c) ?? HouseOf(c)) / 20.0, -1, 1) // a good name is trusted
                                                         + HouseStanding(m, c) / 25.0 + rng.NextDouble()).First();
            votes[pick.EntityId] += m.EntityId == state.GrandMasterId ? Math.Min(RulerVoice, 4) : 1;
            backers[pick.EntityId].Add(m.FirstName);
        }
        var won = candidates.OrderByDescending(c => votes[c.EntityId]).ThenByDescending(merit).First();
        Log($"Council on {question}: " + string.Join("; ", candidates.Select(c => $"{c.Styled} ({string.Join(", ", backers[c.EntityId].DefaultIfEmpty("no one"))})")) + $". {won.Styled} is chosen.", now);
        // Those passed over remember who spoke against them.
        foreach (var c in candidates.Where(c => c != won))
            foreach (var m in council.Where(m => backers[won.EntityId].Contains(m.FirstName))) Social.Bond(state.Knights, c.EntityId, m.EntityId, -5);
        return won;
    }

    private void Log(string line, double now)
    {
        state.CouncilLog.Add($"day {now:0.0}: {line}");
        if (state.CouncilLog.Count > 30) state.CouncilLog.RemoveRange(0, state.CouncilLog.Count - 30);
        D.Note(line);
    }

    /// <summary>How a counsellor leans on a crusade: zeal and courage for it, prudence and the home offices against.</summary>
    private double CrusadeLean(KnightProfile c, string enemy, double odds) =>
        (c.Traits.Zeal + c.Traits.Courage) - 1.0 + Math.Clamp(odds - 1.2, 0, 1) * 0.5 + (D.IsHated(enemy) ? 0.3 : 0)
        + c.Office switch { Office.Chaplain => 0.3, Office.Marshal => 0.2, Office.Seneschal or Office.Steward or Office.Chamberlain => -0.25, _ => 0 };
}

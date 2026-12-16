using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;

namespace HolyOrder.Core.Strategy;

/// <summary>How a realm is ruled. Each form is one that real medieval and early modern realms had.</summary>
public enum RuleForm
{
    /// <summary>Feudal monarchy (Capetian France, Norman England): the king rules with and through his great vassals.</summary>
    Feudal,
    /// <summary>Absolute monarchy (Louis XIV; earlier, the strong Angevins): the crown decides; the council advises; crown lands, heavy taxes.</summary>
    Absolute,
    /// <summary>Elective monarchy (the Holy Roman Empire, Poland-Lithuania, Bohemia): the great lords choose each king.</summary>
    Elective,
    /// <summary>Limited monarchy (Magna Carta, 1215; the Golden Bull of Hungary, 1222): the king needs his barons' consent for war and taxes.</summary>
    Limited,
    /// <summary>Theocracy or prince-bishopric (the Papal States, the prince-bishops of the Empire, the Teutonic Order's state): ruled by a cleric chosen by clerics.</summary>
    Theocracy,
    /// <summary>Merchant republic (Venice, Genoa, Novgorod): an elected doge, a council of merchants, trade before war.</summary>
    MerchantRepublic,
    /// <summary>Tyranny (the Italian signori, usurpers like Richard III): power held by force and fear; legitimacy thin.</summary>
    Tyranny,
    /// <summary>Warrior kingship (Viking and steppe kings): the king is the best fighter; raiding feeds the hall; the strongest succeeds.</summary>
    Warrior,
    /// <summary>A tolerant, cosmopolitan crown (Norman Sicily under Roger II, Castile of the three faiths, Frederick II): strangers, scholars and traders welcome.</summary>
    Tolerant,
    /// <summary>A peasant league (the Swiss forest cantons, Dithmarschen): an assembly of free men and an elder it chooses.</summary>
    PeasantLeague
}

/// <summary>Who inherits the crown.</summary>
public enum SuccessionLaw
{
    /// <summary>Sons first, by age, then daughters (England, Castile): queens regnant when there is no son.</summary>
    MalePreference,
    /// <summary>Salic law (France): only men, and only through men; a daughter never reigns.</summary>
    Agnatic,
    /// <summary>The eldest child, son or daughter.</summary>
    Cognatic,
    /// <summary>The great lords elect, from the realm's nobles and knights.</summary>
    Elective,
    /// <summary>Tanistry (Gaelic Ireland and Scotland): a kinsman is chosen as heir (tanist) in the king's own lifetime.</summary>
    Tanistry,
    /// <summary>The strongest: the most renowned warrior of the royal kin or the hall. Ties make civil wars.</summary>
    Strongest,
    /// <summary>A chapter of clerics chooses one of its own.</summary>
    Chapter,
    /// <summary>All free adults (or the merchants) choose in assembly.</summary>
    Assembly
}

/// <summary>A realm's constitution and the temper of its present ruler, with its history.</summary>
public sealed class Polity
{
    public RuleForm Form { get; set; }
    public SuccessionLaw Law { get; set; }
    /// <summary>The present ruler's style, from his own nature: just, cruel, pious, warlike, builder, learned, weak.</summary>
    public string Style { get; set; } = "";
    /// <summary>0..100: how far the realm accepts the ruler's right. Low legitimacy breeds rebellion.</summary>
    public double Legitimacy { get; set; } = 50;
    public double ReignSinceDays { get; set; }
    public int Reigns { get; set; } = 1;
    /// <summary>A minor heir and the regent ruling for him; a tanist chosen in the king's lifetime.</summary>
    public long? HeirMinorId { get; set; }
    public long? RegentId { get; set; }
    public long? TanistId { get; set; }
    /// <summary>Strangers and their arts (scholars, mages) are welcome here. Other mods may read this.</summary>
    public bool WelcomesStrangers { get; set; }
    /// <summary>Recent council refusals of the ruler's will, and elections a single house has won in a row.</summary>
    public int Refusals { get; set; }
    public string? LastElectedHouse { get; set; }
    public int HouseElectedInARow { get; set; }
    public double LastYearlyDays { get; set; }
    public List<string> History { get; set; } = new();
}

/// <summary>
/// Kingdoms of every kind. A realm that breaks from the Order takes a form of rule from the man who led it and the
/// people who followed him, and its rulers' natures, wars and successions can change it over the generations: a
/// strong king may make himself absolute, beaten barons force a charter on a weak one, an elective crown can
/// become hereditary once one house keeps winning it, a usurper's grandson is a lawful king. The Order itself is
/// unchanged (it has no Polity).
/// </summary>
public sealed partial class GrandMaster
{
    private Polity? P => state.Rule;

    private static readonly string[] Styles = { "just", "cruel", "pious", "warlike", "builder", "learned", "weak" };

    /// <summary>The ruler's style from his own traits.</summary>
    public static string StyleOf(KnightProfile p)
    {
        var t = p.Traits;
        var score = new Dictionary<string, double>
        {
            ["just"] = t.Discipline + t.Piety * 0.6 - t.Zeal * 0.3,
            ["cruel"] = t.Zeal + (1 - t.Piety) * 0.8 - t.Discipline * 0.4,
            ["pious"] = t.Piety * 1.4,
            ["warlike"] = t.Courage * 0.8 + t.Zeal * 0.7,
            ["builder"] = t.Diligence * 1.4,
            ["learned"] = t.Curiosity * 1.4,
            ["weak"] = (1 - t.Diligence) + (1 - t.Discipline) - 0.4
        };
        return score.OrderByDescending(kv => kv.Value).First().Key;
    }

    private static string EpithetFor(string style) => style switch
    {
        "just" => "the Just", "cruel" => "the Cruel", "pious" => "the Pious", "warlike" => "the Conqueror",
        "builder" => "the Builder", "learned" => "the Learned", _ => "the Unready"
    };

    private string RulerTitle(KnightProfile ruler, string realm) =>
        P!.RegentId == ruler.EntityId ? $"Regent of {realm}" : TitleFor(P.Form, ruler.Female, realm);

    public static string TitleFor(RuleForm form, bool female, string realm)
    {
        return form switch
        {
            RuleForm.Theocracy => $"Prince-Bishop of {realm}",
            RuleForm.MerchantRepublic => $"Doge of {realm}",
            RuleForm.PeasantLeague => $"Elder of {realm}",
            RuleForm.Tyranny => $"Lord of {realm}",
            _ => $"{(female ? "Queen" : "King")} of {realm}"
        };
    }

    private string RealmName => state.BandName ?? state.VillageName;

    /// <summary>
    /// At a realm's founding: its form of rule, weighed from its founder and its people (a weighted draw, so two
    /// similar founders can still go different ways).
    /// </summary>
    internal void ChoosePolity(FactionState ks, OutlawBand band, Rng r)
    {
        var founder = band.LeaderId is long l && ks.Knights.TryGetValue(l, out var f) ? f : null;
        var people = ks.Knights.Values.ToList();
        int lords = people.Count(p => p.Estate.IsLord() && p.Adult);
        int clergy = people.Count(p => p.Clergy != ClergyRank.None);
        int burghers = people.Count(p => p.Estate == Estate.Burgher);
        var t = founder?.Traits ?? new Traits { Zeal = 0.5, Courage = 0.5, Discipline = 0.5, Diligence = 0.5, Curiosity = 0.5, Piety = 0.5 };
        RuleForm form;
        if (band.Kind == "commune")
            form = burghers * 3 >= people.Count || band.Town ? RuleForm.MerchantRepublic : RuleForm.PeasantLeague;
        else
        {
            var w = new Dictionary<RuleForm, double>
            {
                [RuleForm.Feudal] = 1.0 + lords * 0.15,
                [RuleForm.Absolute] = Math.Max(0, t.Discipline - 0.4) * 2 + Math.Max(0, t.Diligence - 0.5) + (lords <= 1 ? 0.5 : 0),
                [RuleForm.Elective] = lords >= 3 ? 0.4 + lords * 0.1 + Math.Max(0, 0.5 - (founder?.Renown ?? 0) / 40.0) : 0.05,
                [RuleForm.Limited] = lords >= 3 ? 0.3 + Math.Max(0, 0.5 - t.Discipline) : 0.05,
                [RuleForm.Theocracy] = (founder?.Clergy != ClergyRank.None ? 2 : 0) + Math.Max(0, t.Piety - 0.7) * 3 + clergy * 0.2,
                [RuleForm.MerchantRepublic] = burghers * 0.3 + (founder?.PracticeIn("trade") ?? 0) / 20.0,
                [RuleForm.Tyranny] = Math.Max(0, t.Zeal - 0.6) * 2 + Math.Max(0, 0.4 - t.Piety) * 2 + Math.Max(0, 0.4 - t.Discipline),
                [RuleForm.Warrior] = Math.Max(0, t.Courage + t.Zeal - 1.2) * 2 + (founder?.Kills ?? 0) / 10.0,
                [RuleForm.Tolerant] = Math.Max(0, t.Curiosity - 0.6) * 3 + Math.Max(0, 0.45 - t.Piety) * 1.5
            };
            double roll = r.NextDouble() * w.Values.Sum();
            form = w.First(kv => (roll -= kv.Value) <= 0 || kv.Key == RuleForm.Tolerant).Key;
        }
        var law = form switch
        {
            RuleForm.Elective => SuccessionLaw.Elective,
            RuleForm.Theocracy => SuccessionLaw.Chapter,
            RuleForm.MerchantRepublic or RuleForm.PeasantLeague => SuccessionLaw.Assembly,
            RuleForm.Warrior => r.NextDouble() < 0.5 ? SuccessionLaw.Strongest : SuccessionLaw.Tanistry,
            _ => r.NextDouble() switch { < 0.55 => SuccessionLaw.MalePreference, < 0.85 => SuccessionLaw.Agnatic, < 0.93 => SuccessionLaw.Tanistry, _ => SuccessionLaw.Cognatic }
        };
        ks.Rule = new Polity
        {
            Form = form, Law = law, Style = founder != null ? StyleOf(founder) : "just",
            Legitimacy = form is RuleForm.PeasantLeague or RuleForm.MerchantRepublic ? 60 : 40, // a usurper's crown, a people's choice
            ReignSinceDays = ks.FoundedDays, LastYearlyDays = ks.FoundedDays,
            WelcomesStrangers = form is RuleForm.Tolerant or RuleForm.MerchantRepublic
        };
        if (founder != null)
        {
            founder.Epithet ??= EpithetFor(ks.Rule.Style);
            founder.Title = TitleFor(form, founder.Female, band.Name);
            if (form is RuleForm.PeasantLeague or RuleForm.MerchantRepublic) founder.Estate = founder.Estate == Estate.Noble ? Estate.Burgher : founder.Estate;
            if (form == RuleForm.Theocracy) founder.Clergy = founder.Clergy == ClergyRank.None ? ClergyRank.Priest : founder.Clergy;
        }
        ks.Rule.History.Add($"day {ks.FoundedDays:0}: founded as {Describe(form)}, succession by {Describe(law)}; its first ruler is {ks.Rule.Style}.");
    }

    public static string Describe(RuleForm f) => f switch
    {
        RuleForm.Feudal => "a feudal monarchy", RuleForm.Absolute => "an absolute monarchy", RuleForm.Elective => "an elective monarchy",
        RuleForm.Limited => "a monarchy bound by charter", RuleForm.Theocracy => "a prince-bishopric", RuleForm.MerchantRepublic => "a merchant republic",
        RuleForm.Tyranny => "a tyranny", RuleForm.Warrior => "a warrior kingdom", RuleForm.Tolerant => "a tolerant crown", _ => "a league of free peasants"
    };

    public static string Describe(SuccessionLaw l) => l switch
    {
        SuccessionLaw.MalePreference => "male-preference primogeniture", SuccessionLaw.Agnatic => "Salic law", SuccessionLaw.Cognatic => "the eldest child",
        SuccessionLaw.Elective => "election by the great lords", SuccessionLaw.Tanistry => "tanistry", SuccessionLaw.Strongest => "the strongest",
        SuccessionLaw.Chapter => "election by the clergy", _ => "election in assembly"
    };

    // ---------------------------------------------------------------- effects

    /// <summary>What the realm's form and its ruler's nature put first.</summary>
    private double PolityPriority(string label)
    {
        if (P is not Polity p) return 1;
        bool war = label.StartsWith("Crusade") || label.StartsWith("Siege") || label.StartsWith("Patrol") || label.StartsWith("Ride") || label.StartsWith("Rangers: harry");
        bool build = label.StartsWith("Build") || label.StartsWith("Materials");
        bool faith = label.Contains("church") || label.Contains("chapel") || label.Contains("cathedral") || label.StartsWith("Burn the blight");
        bool trade = label.StartsWith("Trade") || label.StartsWith("Carry") || label.StartsWith("Strike coin") || label.StartsWith("Market") || label.StartsWith("Fair");
        bool learn = label.StartsWith("Scout") || label.StartsWith("Explore") || label.StartsWith("Rangers: range");
        double f = 1;
        f *= p.Form switch
        {
            RuleForm.Warrior => war ? 1.35 : 1,
            RuleForm.Absolute => build ? 1.15 : war ? 1.1 : 1,
            RuleForm.Theocracy => faith ? 1.4 : war && label.StartsWith("Crusade") ? 1.15 : 1,
            RuleForm.MerchantRepublic => trade ? 1.5 : war ? 0.85 : 1,
            RuleForm.Tolerant => trade || learn ? 1.2 : 1,
            RuleForm.PeasantLeague => label.StartsWith("Farm") || label.StartsWith("Herd") ? 1.15 : war && label.StartsWith("Crusade") ? 0.8 : 1,
            RuleForm.Tyranny => label == "Castle guard" || label.StartsWith("Patrol") ? 1.2 : 1,
            _ => 1
        };
        f *= p.Style switch
        {
            "warlike" => war ? 1.2 : 1, "builder" => build ? 1.2 : 1, "pious" => faith ? 1.25 : 1,
            "learned" => learn || trade ? 1.15 : 1, "weak" => 0.97, _ => 1
        };
        return f;
    }

    /// <summary>The ruler's voice in council, and who sits there, by the form of rule.</summary>
    private double RulerVoice => P?.Form switch
    {
        null or RuleForm.Feudal or RuleForm.Warrior or RuleForm.Tolerant => 2,
        RuleForm.Absolute => 100, // the council advises; the crown decides
        RuleForm.Tyranny => 4,
        _ => 1 // elective, limited, theocracy (the chapter), republics
    };

    /// <summary>Extra counsellors by form: the merchants in a republic, every free man in a league, the clergy in a theocracy.</summary>
    private IEnumerable<KnightProfile> ExtraCounsellors() => P?.Form switch
    {
        RuleForm.MerchantRepublic => state.Knights.Values.Where(p => p.Adult && (p.Estate == Estate.Burgher && p.GuildRank == GuildRank.Master || state.MerchantHouses.Any(m => m.HeadId == p.EntityId))),
        RuleForm.PeasantLeague => state.Knights.Values.Where(p => p.Adult),
        RuleForm.Theocracy => state.Knights.Values.Where(p => p.Adult && p.Clergy != ClergyRank.None),
        _ => Enumerable.Empty<KnightProfile>()
    };

    /// <summary>Mercy of the ruler, shifted by his style (and, in a tyranny, by the need to be feared).</summary>
    private double PolityMercyShift(KnightProfile p) => P is not Polity pol || p.EntityId != state.GrandMasterId ? 0
        : (pol.Style == "cruel" ? -0.3 : pol.Style == "just" ? 0.15 : pol.Style == "pious" ? 0.1 : 0) + (pol.Form == RuleForm.Tyranny ? -0.2 : 0);

    /// <summary>How likely barons are to rebel: tyranny and thin legitimacy breed it; a charter or a strong crown damps it.</summary>
    private double RebellionFactor()
    {
        if (P is not Polity p) return 1;
        double f = p.Form switch
        {
            RuleForm.Tyranny => 1.5, RuleForm.Absolute => 0.8, RuleForm.Limited => 0.7, RuleForm.Elective => 1.15,
            RuleForm.Theocracy => 0.9, RuleForm.Warrior => 1.2, _ => 1
        };
        f *= p.Legitimacy < 30 ? 1.4 : p.Legitimacy > 75 ? 0.8 : 1;
        if (p.RegentId != null) f *= 1.25; // a child on the throne tempts the great
        if (p.Style == "weak") f *= 1.2;
        return f;
    }

    /// <summary>How the realm leans on a town's asks.</summary>
    private double PolityTownBias => P?.Form switch
    {
        RuleForm.MerchantRepublic => 0.5, RuleForm.Limited => 0.1, RuleForm.Tolerant => 0.15, RuleForm.Absolute => -0.15, RuleForm.Theocracy => -0.1,
        RuleForm.Tyranny => -0.2, _ => 0
    };

    /// <summary>Rents: an absolute crown taxes hard, a republic lightly. Wages: a warrior king or a republic pays its men well.</summary>
    private double PolityRentFactor => P?.Form switch { RuleForm.Absolute => 1.5, RuleForm.Tyranny => 1.5, RuleForm.MerchantRepublic => 0.5, RuleForm.PeasantLeague => 0.5, _ => 1 };
    private double PolityWageFactor => P?.Form switch { RuleForm.Warrior => 1.25, RuleForm.MerchantRepublic => 1.25, _ => 1 };

    /// <summary>A tolerant crown or a republic does not treat strangers as suspects: unknown players and travellers are tolerated.</summary>
    private void PolityStances(WorldSnapshot snap)
    {
        if (P is not { WelcomesStrangers: true }) return;
        foreach (var s in snap.Sightings.Where(s => s.Stance == Stance.Suspect && s.Faction == null && !s.GroupKey.Contains("orc")))
            s.Stance = Stance.Tolerated;
    }

    // ---------------------------------------------------------------- succession

    /// <summary>The ruler is dead: the realm's law decides who rules, or fails to, and a crisis follows.</summary>
    private void Succession(KnightProfile dead, WorldSnapshot snap)
    {
        var p = P!;
        double now = snap.TotalDays;
        var living = state.Knights.Values.Where(k => k.EntityId != dead.EntityId).ToList();
        string realm = RealmName;
        p.Reigns++;
        KnightProfile? heir = null;
        bool lawful = true;
        List<KnightProfile> Kids(KnightProfile x) => living.Where(c => c.FatherId == x.EntityId || c.MotherId == x.EntityId).OrderBy(c => c.BornDays ?? c.JoinedTotalDays).ToList();
        List<KnightProfile> Siblings(KnightProfile x) => living.Where(c => c.FatherId != null && c.FatherId == x.FatherId || c.MotherId != null && c.MotherId == x.MotherId).OrderBy(c => c.BornDays ?? c.JoinedTotalDays).ToList();
        switch (p.Law)
        {
            case SuccessionLaw.MalePreference:
                heir = Kids(dead).OrderBy(c => c.Female).FirstOrDefault() ?? Siblings(dead).OrderBy(c => c.Female).FirstOrDefault();
                break;
            case SuccessionLaw.Agnatic:
                heir = Kids(dead).FirstOrDefault(c => !c.Female && dead.Female == false) ?? Siblings(dead).FirstOrDefault(c => !c.Female)
                       ?? living.Where(c => !c.Female && c.Surname == dead.Surname && c.Adult).OrderByDescending(c => c.Estate.Rank()).FirstOrDefault();
                break;
            case SuccessionLaw.Cognatic:
                heir = Kids(dead).FirstOrDefault() ?? Siblings(dead).FirstOrDefault();
                break;
            case SuccessionLaw.Tanistry:
                heir = p.TanistId is long tan ? living.FirstOrDefault(c => c.EntityId == tan) : null;
                heir ??= living.Where(c => c.Surname == dead.Surname && c.Adult && !c.Female).OrderByDescending(c => c.Renown).FirstOrDefault();
                break;
            case SuccessionLaw.Strongest:
            {
                var strong = living.Where(c => c.Adult && c.IsFighter).OrderByDescending(c => c.Renown + c.Kills).ToList();
                heir = strong.FirstOrDefault();
                // Two near-equal champions: the hall splits (a crisis is settled below).
                if (strong.Count > 1 && strong[0].Renown + strong[0].Kills - (strong[1].Renown + strong[1].Kills) <= 2) lawful = false;
                break;
            }
            case SuccessionLaw.Elective:
            {
                var cands = living.Where(c => c.Adult && c.Estate.IsLord() && c.Clergy == ClergyRank.None).OrderByDescending(c => c.Renown).Take(4).ToList();
                if (cands.Count > 0) heir = CouncilChooses($"electing the next king of {realm}", cands, c => c.Renown / 10.0 + (state.Houses.TryGetValue(c.Surname, out var h) ? h.Prestige / 20.0 : 0), now);
                break;
            }
            case SuccessionLaw.Chapter:
            {
                var cands = living.Where(c => c.Adult && c.Clergy != ClergyRank.None).OrderByDescending(c => (int)c.Clergy * 2 + c.Traits.Piety).Take(4).ToList();
                if (cands.Count == 0) cands = living.Where(c => c.Adult).OrderByDescending(c => c.Traits.Piety).Take(3).ToList();
                if (cands.Count > 0) heir = CouncilChooses($"the chapter's election of a prince-bishop of {realm}", cands, c => (int)c.Clergy + c.Traits.Piety * 2, now);
                break;
            }
            case SuccessionLaw.Assembly:
            {
                var cands = living.Where(c => c.Adult).OrderByDescending(c => c.Renown + (p.Form == RuleForm.MerchantRepublic ? c.PracticeIn("trade") : c.PracticeIn("farm") / 5)).Take(4).ToList();
                if (cands.Count > 0) heir = CouncilChooses($"the assembly's choice of {(p.Form == RuleForm.MerchantRepublic ? "a doge" : "an elder")} of {realm}", cands, c => c.Renown / 10.0 + c.Traits.Discipline, now);
                break;
            }
        }

        // No lawful heir: a crisis. The council picks between the strongest claimants; the loser may take up arms.
        if (heir == null || !lawful)
        {
            var claimants = living.Where(c => c.Adult && (c.Estate.IsLord() || c.Surname == dead.Surname)).OrderByDescending(c => c.Renown + c.Estate.Rank() * 3).Take(2).ToList();
            if (claimants.Count == 0) claimants = living.Where(c => c.Adult).OrderByDescending(c => c.Renown).Take(1).ToList();
            if (claimants.Count == 0) { state.GrandMasterId = null; return; }
            heir = CouncilChooses($"the succession to {realm}, which the law does not settle", claimants, c => c.Renown / 10.0 + c.Estate.Rank(), now);
            p.Legitimacy = 35;
            Chronicle(p, now, $"{dead.Name} died with no clear heir. The crown passes to {heir.Name}, but not everyone accepts it.");
            foreach (var loser in claimants.Where(c => c != heir))
            {
                loser.Bonds[heir.EntityId] = Math.Min(loser.BondWith(heir.EntityId), -60);
                // A disappointed claimant with land and men may raise his banner (as in England's Anarchy, 1138-53).
                if (loser.FiefName != null && state.Fiefs.FirstOrDefault(f => f.Name == loser.FiefName) is Fief lf && lf.CompletedStage >= 1 && rng.NextDouble() < 0.6)
                    pendingClaimantRevolts.Add(loser.EntityId);
            }
            if (p.Style == "cruel" || heir.Traits.Zeal > 0.75 && heir.Traits.Piety < 0.35) ChangeForm(RuleForm.Tyranny, now, $"{heir.Name} holds the crown by force");
        }
        else p.Legitimacy = Math.Clamp(p.Legitimacy + (p.Law is SuccessionLaw.Elective or SuccessionLaw.Chapter or SuccessionLaw.Assembly ? 5 : 15), 30, 90);

        // A child heir: a regency, by the mother if she lives, else the realm's first lord.
        if (!heir.Adult)
        {
            var regent = living.FirstOrDefault(c => c.Adult && c.EntityId == heir.MotherId) ?? living.FirstOrDefault(c => c.Adult && c.EntityId == heir.FatherId)
                         ?? living.Where(c => c.Adult && c.Clergy == ClergyRank.None).OrderByDescending(c => c.Estate.Rank() * 10 + c.Renown).FirstOrDefault();
            p.HeirMinorId = heir.EntityId;
            p.RegentId = regent?.EntityId;
            state.GrandMasterId = regent?.EntityId;
            if (regent != null) { regent.Title = $"Regent of {realm}"; p.Style = StyleOf(regent); }
            Chronicle(p, now, $"Young {heir.FirstName} is the heir; {regent?.Name ?? "no one"} rules as regent until {(heir.Female ? "she" : "he")} comes of age.");
            return;
        }
        Crown(heir, now, lawful);
        // Generations change a realm.
        Evolve(now, dead);
    }

    private readonly List<long> pendingClaimantRevolts = new();

    private void Crown(KnightProfile heir, double now, bool lawful)
    {
        var p = P!;
        state.GrandMasterId = heir.EntityId;
        p.Style = StyleOf(heir);
        p.ReignSinceDays = now;
        p.RegentId = null; p.HeirMinorId = null;
        if (heir.Estate.Rank() < Estate.Noble.Rank() && p.Form is not (RuleForm.PeasantLeague or RuleForm.MerchantRepublic or RuleForm.Theocracy)) heir.Estate = Estate.Noble;
        heir.Title = RulerTitle(heir, RealmName);
        heir.Epithet ??= EpithetFor(p.Style);
        if (heir.Female && p.Form is not (RuleForm.PeasantLeague or RuleForm.MerchantRepublic or RuleForm.Theocracy))
            Chronicle(p, now, $"{heir.Name} is crowned, a queen regnant in her own right.");
        else Chronicle(p, now, $"{heir.Name} {(p.Form is RuleForm.MerchantRepublic or RuleForm.PeasantLeague ? "is chosen to lead" : "takes the crown of")} {RealmName}{(lawful ? "" : ", though some say by no right")}. They will call {(heir.Female ? "her" : "him")} {heir.Epithet}.");
        // Elections: one house winning again and again makes the crown hereditary in all but name (the Habsburgs).
        if (p.Law is SuccessionLaw.Elective)
        {
            p.HouseElectedInARow = p.LastElectedHouse == heir.Surname ? p.HouseElectedInARow + 1 : 1;
            p.LastElectedHouse = heir.Surname;
        }
    }

    private void Chronicle(Polity p, double now, string text)
    {
        p.History.Add($"day {now:0}: {text}");
        if (p.History.Count > 40) p.History.RemoveAt(0);
        D.Note(text);
    }

    private void ChangeForm(RuleForm to, double now, string why)
    {
        var p = P!;
        if (p.Form == to) return;
        var from = p.Form;
        p.Form = to;
        p.WelcomesStrangers = to is RuleForm.Tolerant or RuleForm.MerchantRepublic || p.WelcomesStrangers && to != RuleForm.Theocracy && to != RuleForm.Tyranny;
        if (to == RuleForm.Elective) p.Law = SuccessionLaw.Elective;
        if (from == RuleForm.Elective && to != RuleForm.Elective) p.Law = SuccessionLaw.MalePreference;
        if (state.GrandMasterId is long g && state.Knights.TryGetValue(g, out var ruler)) ruler.Title = RulerTitle(ruler, RealmName);
        Chronicle(p, now, $"{why}: {RealmName} becomes {Describe(to)} (it was {Describe(from)}).");
    }

    /// <summary>How realms changed between generations, weighed from what happened in the last reign.</summary>
    private void Evolve(double now, KnightProfile? lastRuler)
    {
        var p = P!;
        double reign = now - p.ReignSinceDays;
        var ruler = state.GrandMasterId is long g && state.Knights.TryGetValue(g, out var r) ? r : null;
        if (ruler == null) return;
        switch (p.Form)
        {
            case RuleForm.Tyranny when p.Law is not SuccessionLaw.Strongest && p.Legitimacy >= 50:
                ChangeForm(RuleForm.Feudal, now, $"The usurper's line has held long enough to be a dynasty"); break;
            case RuleForm.Elective when p.HouseElectedInARow >= 3:
                ChangeForm(RuleForm.Feudal, now, $"House {ruler.Surname} has won the crown three times running; it is theirs by custom now"); break;
            case RuleForm.Warrior when state.Fiefs.Count >= 2 && rng.NextDouble() < 0.5:
                ChangeForm(RuleForm.Feudal, now, "The war-band has settled on the land it took, and its chiefs are lords now"); break;
            case RuleForm.Feudal when (p.Style is "warlike" or "builder" or "just") && ruler.Traits.Discipline > 0.65 && p.Legitimacy >= 70 && rng.NextDouble() < 0.3:
                ChangeForm(RuleForm.Absolute, now, $"{ruler.Name} gathers the realm's power into the crown"); break;
            case RuleForm.Limited when p.Style == "warlike" && p.Legitimacy >= 80 && rng.NextDouble() < 0.1:
                ChangeForm(RuleForm.Absolute, now, $"{ruler.Name} sets the barons' charter aside"); break;
            case RuleForm.Feudal or RuleForm.Absolute or RuleForm.Tolerant when p.Style == "learned" && ruler.Traits.Piety < 0.5 && rng.NextDouble() < 0.25:
                ChangeForm(RuleForm.Tolerant, now, $"{ruler.Name} opens the court to scholars and strangers"); break;
            case RuleForm.Tolerant when p.Style == "pious" && rng.NextDouble() < 0.5:
                ChangeForm(RuleForm.Feudal, now, $"{ruler.Name} closes the court to strangers' ways"); break;
        }
    }

    /// <summary>Daily and yearly: legitimacy, regencies ending, tanists, and the barons forcing a charter.</summary>
    private void PolityDaily(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        if (P is not Polity p) return;
        double now = snap.TotalDays;
        var ruler = state.GrandMasterId is long g && state.Knights.TryGetValue(g, out var r) ? r : null;
        // Claimants who lost the crown and hold land rise now (needs the full think's context).
        foreach (var id in pendingClaimantRevolts.ToList())
        {
            pendingClaimantRevolts.Remove(id);
            if (ruler == null || !state.Knights.TryGetValue(id, out var claimant) || claimant.FiefName == null) continue;
            if (state.Fiefs.FirstOrDefault(f => f.Name == claimant.FiefName) is Fief fief) Rebel(fief, claimant, ruler, snap, alive, result);
        }
        if (now - p.LastYearlyDays < 1) return;
        double days = now - p.LastYearlyDays;
        p.LastYearlyDays = now;
        // Legitimacy: time makes a crown lawful; a tyrant's does not grow; a regency wears thin.
        p.Legitimacy = Math.Clamp(p.Legitimacy + days * (p.Form == RuleForm.Tyranny ? -0.05 : p.RegentId != null ? -0.1 : 0.1), 5, 95);
        // The minor heir comes of age; an ambitious regent may not step aside.
        if (p.HeirMinorId is long h && state.Knights.TryGetValue(h, out var heir) && heir.Adult)
        {
            var regent = p.RegentId is long rid && state.Knights.TryGetValue(rid, out var rr) ? rr : null;
            if (regent != null && regent.EntityId != heir.MotherId && regent.Traits.Zeal > 0.7 && regent.Traits.Piety < 0.4 && regent.BondWith(heir.EntityId) < 0)
            {
                p.HeirMinorId = null; p.RegentId = null;
                p.Legitimacy = 25;
                heir.Bonds[regent.EntityId] = -80;
                regent.Title = null;
                NoteDeed(regent, "treachery", 2, null, null, now);
                Crown(regent, now, lawful: false);
                ChangeForm(RuleForm.Tyranny, now, $"The regent {regent.Name} will not give up the crown to young {heir.FirstName}");
            }
            else
            {
                if (regent != null && regent.Title?.StartsWith("Regent") == true) regent.Title = null;
                Crown(heir, now, lawful: true);
            }
        }
        else if (p.HeirMinorId is long gone && !state.Knights.ContainsKey(gone)) { p.HeirMinorId = null; if (ruler != null) Crown(ruler, now, lawful: false); }
        // Tanistry: the kin choose the tanist in the king's lifetime.
        if (p.Law == SuccessionLaw.Tanistry && ruler != null && (p.TanistId is not long t || !state.Knights.ContainsKey(t)))
        {
            var kin = state.Knights.Values.Where(c => c.Adult && !c.Female && c.EntityId != ruler.EntityId && c.Surname == ruler.Surname).OrderByDescending(c => c.Renown + c.Traits.Courage * 5).FirstOrDefault();
            if (kin != null) { p.TanistId = kin.EntityId; Chronicle(p, now, $"{kin.Name} is named tanist, heir to {ruler.Name}."); }
        }
        // The barons force a charter on a ruler who has lost their trust (Runnymede, 1215).
        if (p.Form is RuleForm.Feudal or RuleForm.Absolute or RuleForm.Tyranny && ruler != null && p.Refusals >= 3
            && state.Knights.Values.Count(c => c.Adult && c.Estate.IsLord() && c.EntityId != ruler.EntityId && c.BondWith(ruler.EntityId) < 0) >= 2)
        {
            p.Refusals = 0;
            p.Legitimacy = Math.Max(p.Legitimacy, 50);
            ChangeForm(RuleForm.Limited, now, $"The barons of {RealmName} make {ruler.Name} seal a charter of their liberties");
        }
    }

    /// <summary>The council's verdict on the ruler's own wish: refusals add up (they matter for the Magna Carta path).</summary>
    private void NoteCouncilVerdict(bool carried, Func<KnightProfile, double> lean)
    {
        if (P is not Polity p || carried || state.GrandMasterId is not long g || !state.Knights.TryGetValue(g, out var ruler)) return;
        if (lean(ruler) > 0) p.Refusals++;
    }
}

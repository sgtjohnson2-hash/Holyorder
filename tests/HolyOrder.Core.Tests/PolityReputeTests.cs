using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

/// <summary>Breakaway realms take many forms of rule, and pass the crown by their own law.</summary>
public class PolityTests
{
    /// <summary>A small realm: King 1, his elder daughter 2, his younger son 3, his queen 4, lords 5 and 6, a few others.</summary>
    internal static (GrandMaster gm, FactionState s) Realm(RuleForm form, SuccessionLaw law, int seed = 3)
    {
        var s = new FactionState { Name = "Greyfen", BandName = "Greyfen", Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = 2 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(seed));
        for (int i = 1; i <= 10; i++) gm.RegisterKnight(i, 0, female: i is 2 or 4, estate: i <= 6 ? Estate.Noble : Estate.ManAtArms);
        var k = s.Knights;
        foreach (var id in new long[] { 1, 2, 3, 4 }) k[id].Surname = "Ashby";
        k[2].FatherId = 1; k[2].MotherId = 4; k[2].BornDays = -60;
        k[3].FatherId = 1; k[3].MotherId = 4; k[3].BornDays = -40;
        k[1].SpouseId = 4; k[4].SpouseId = 1;
        s.GrandMasterId = 1;
        s.Rule = new Polity { Form = form, Law = law, Style = "just", Legitimacy = 50, LastYearlyDays = 0 };
        return (gm, s);
    }

    internal static ThinkResult Tick(GrandMaster gm, FactionState s, double day, List<DeathReport>? deaths = null, List<Sighting>? seen = null) =>
        gm.Think(new WorldSnapshot
        {
            TotalDays = day, DayOfYear = 20, HourOfDay = 10, HomeChestExists = true,
            Knights = s.Knights.Keys.Concat(deaths?.Select(d => d.KnightId) ?? Enumerable.Empty<long>()).Distinct().Select(id => new KnightState
            {
                EntityId = id, Pos = new V3(id, 100, 0), Health = deaths?.Any(d => d.KnightId == id) == true ? 0 : 15, MaxHealth = 15, Alive = deaths?.Any(d => d.KnightId == id) != true,
                FreeSlots = 8, Satiety = 1, JobFinishedOrFailed = true, Weapon = new WeaponProfile(WeaponClass.Melee, "game:blade-falx-iron", 6, 2.5f, 0, 1, false, 0)
            }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Deaths = deaths ?? new(), Sightings = seen ?? new()
        }, new FlatTerrain());

    private static List<DeathReport> KingDies() => new() { new DeathReport(1, new V3(1, 100, 0), null, null, "fever") };

    [Fact]
    public void UnderCognaticLawTheEldestDaughterIsQueenRegnant()
    {
        var (gm, s) = Realm(RuleForm.Feudal, SuccessionLaw.Cognatic);
        Tick(gm, s, 1, KingDies());
        Assert.Equal(2, s.GrandMasterId);
        Assert.Equal("Queen of Greyfen", s.Knights[2].Title);
    }

    [Fact]
    public void SalicLawPassesOverTheDaughter()
    {
        var (gm, s) = Realm(RuleForm.Feudal, SuccessionLaw.Agnatic);
        Tick(gm, s, 1, KingDies());
        Assert.Equal(3, s.GrandMasterId);
        Assert.Equal("King of Greyfen", s.Knights[3].Title);
    }

    [Fact]
    public void MalePreferencePutsTheYoungerSonFirst()
    {
        var (gm, s) = Realm(RuleForm.Feudal, SuccessionLaw.MalePreference);
        Tick(gm, s, 1, KingDies());
        Assert.Equal(3, s.GrandMasterId);
    }

    [Fact]
    public void AChildHeirIsRuledForByARegentUntilComingOfAge()
    {
        var (gm, s) = Realm(RuleForm.Feudal, SuccessionLaw.MalePreference);
        s.Knights[2].FatherId = null; s.Knights[2].MotherId = null; // not his
        s.Knights[3].Adult = false; s.Knights[3].BornDays = -5;
        Tick(gm, s, 1, KingDies());
        Assert.Equal(3, s.Rule!.HeirMinorId);
        Assert.Equal(4, s.Rule.RegentId); // the queen mother
        Assert.Equal(4, s.GrandMasterId);
        // He comes of age; his mother hands over.
        s.Knights[3].Adult = true;
        Tick(gm, s, 3);
        Assert.Equal(3, s.GrandMasterId);
        Assert.Null(s.Rule.RegentId);
    }

    [Fact]
    public void AnAmbitiousRegentMayKeepTheCrownAsATyrant()
    {
        var (gm, s) = Realm(RuleForm.Feudal, SuccessionLaw.MalePreference);
        s.Knights[2].FatherId = null; s.Knights[2].MotherId = null;
        s.Knights[3].Adult = false; s.Knights[3].BornDays = -5; s.Knights[3].MotherId = null; s.Knights[4].SpouseId = null;
        s.Knights.Remove(4);
        var uncle = s.Knights[5];
        uncle.Estate = Estate.Noble; uncle.Renown = 50; uncle.Traits.Zeal = 0.9; uncle.Traits.Piety = 0.1; uncle.Bonds[3] = -30;
        Tick(gm, s, 1, KingDies());
        Assert.Equal(5, s.Rule!.RegentId);
        s.Knights[3].Adult = true;
        Tick(gm, s, 3);
        Assert.Equal(5, s.GrandMasterId);
        Assert.Equal(RuleForm.Tyranny, s.Rule.Form);
    }

    [Fact]
    public void BaronsWhoAreRefusedTooOftenForceACharter()
    {
        var (gm, s) = Realm(RuleForm.Feudal, SuccessionLaw.MalePreference);
        s.Rule!.Refusals = 3;
        s.Knights[5].Bonds[1] = -30; s.Knights[6].Bonds[1] = -30;
        Tick(gm, s, 2);
        Assert.Equal(RuleForm.Limited, s.Rule.Form);
        Assert.Contains(s.Rule.History, h => h.Contains("charter"));
    }

    [Fact]
    public void ATolerantCrownToleratesStrangersButNotOrcs()
    {
        var (gm, s) = Realm(RuleForm.Tolerant, SuccessionLaw.MalePreference);
        s.Rule!.WelcomesStrangers = true;
        var stranger = new Sighting { EntityId = 900, Code = "game:player", PlayerName = "Wanderer", Pos = new V3(40, 100, 0), Health = 15, MaxHealth = 15 };
        var orc = Make.Orc(901, 60, 0);
        Tick(gm, s, 1, seen: new() { stranger, orc });
        Assert.Equal(Stance.Tolerated, stranger.Stance);
        Assert.NotEqual(Stance.Tolerated, orc.Stance);
    }

    [Fact]
    public void AFounderShapesTheFormOfRule()
    {
        int theocracies = 0, warriors = 0;
        for (int seed = 0; seed < 60; seed++)
        {
            var (gm, _) = Realm(RuleForm.Feudal, SuccessionLaw.MalePreference);
            // A pious priest-lord founds one realm; a fierce, bloodied captain another.
            var pious = new FactionState { BandName = "Holyfen" };
            pious.Knights[1] = new KnightProfile { EntityId = 1, Name = "Anselm", Estate = Estate.Noble, Clergy = ClergyRank.Priest, Traits = new Traits { Piety = 0.95, Zeal = 0.5, Courage = 0.4, Discipline = 0.6, Diligence = 0.5, Curiosity = 0.3 } };
            gm.ChoosePolity(pious, new OutlawBand { Name = "Holyfen", Kind = "kingdom", LeaderId = 1 }, new Rng(seed));
            if (pious.Rule!.Form == RuleForm.Theocracy) theocracies++;
            var fierce = new FactionState { BandName = "Redmoor" };
            fierce.Knights[1] = new KnightProfile { EntityId = 1, Name = "Ulf", Estate = Estate.Noble, Kills = 30, Traits = new Traits { Piety = 0.5, Zeal = 0.9, Courage = 0.95, Discipline = 0.5, Diligence = 0.5, Curiosity = 0.3 } };
            gm.ChoosePolity(fierce, new OutlawBand { Name = "Redmoor", Kind = "kingdom", LeaderId = 1 }, new Rng(seed));
            if (fierce.Rule!.Form == RuleForm.Warrior) warriors++;
        }
        Assert.True(theocracies > 30, $"{theocracies} of 60 pious founders made a prince-bishopric");
        Assert.True(warriors > 20, $"{warriors} of 60 fierce founders made a warrior kingdom");
    }

    [Fact]
    public void AFreedTownBecomesAMerchantRepublic()
    {
        var (gm, _) = Realm(RuleForm.Feudal, SuccessionLaw.MalePreference);
        var ks = new FactionState { BandName = "Saltmarket" };
        for (int i = 1; i <= 6; i++) ks.Knights[i] = new KnightProfile { EntityId = i, Name = "B" + i, Estate = Estate.Burgher };
        gm.ChoosePolity(ks, new OutlawBand { Name = "Saltmarket", Kind = "commune", LeaderId = 1 }, new Rng(1));
        Assert.Equal(RuleForm.MerchantRepublic, ks.Rule!.Form);
        Assert.Equal(SuccessionLaw.Assembly, ks.Rule.Law);
        Assert.Equal("Doge of Saltmarket", ks.Knights[1].Title);
        Assert.True(ks.Rule.WelcomesStrangers);
    }
}

/// <summary>A house's name: what its members did, what others think of it, and what it makes of its children.</summary>
public class ReputeTests
{
    private static (GrandMaster gm, FactionState s) Houses()
    {
        var (gm, s) = PolityTests.Realm(RuleForm.Feudal, SuccessionLaw.MalePreference);
        s.Rule = null; // the Order itself: no crown
        s.Knights[5].Surname = "Vane"; s.Knights[6].Surname = "Thorne";
        s.Houses["Ashby"] = new NobleHouse { Surname = "Ashby", HeadId = 1 };
        s.Houses["Vane"] = new NobleHouse { Surname = "Vane", HeadId = 5 };
        s.Houses["Thorne"] = new NobleHouse { Surname = "Thorne", HeadId = 6 };
        return (gm, s);
    }

    [Fact]
    public void ADeedFarAwayBecomesPartOfTheNameWhenTheNewsReachesHome()
    {
        var (gm, s) = Houses();
        gm.NewsSettings.Enabled = true;
        gm.NoteDeed(s.Knights[5], "valour", 2, new V3(300, 100, 0), new long[] { 5 }, 1);
        Assert.False(s.Houses["Vane"].Fame.ContainsKey("valour")); // not yet told at home
        // He comes home and tells it.
        PolityTests.Tick(gm, s, 1.1);
        Assert.True(s.Houses["Vane"].Fame.GetValueOrDefault("valour") > 1.5);
        Assert.True(gm.NameWorth(s.Houses["Vane"]) > 0);
    }

    [Fact]
    public void GloryFadesFasterThanAStain()
    {
        var (gm, s) = Houses();
        gm.NewsSettings.Enabled = false;
        gm.NoteDeed(s.Knights[5], "valour", 4, null, null, 0);
        gm.NoteDeed(s.Knights[6], "treachery", 4, null, null, 0);
        for (int d = 1; d <= 100; d++) PolityTests.Tick(gm, s, d);
        double valour = s.Houses["Vane"].Fame.GetValueOrDefault("valour") / 4, treachery = s.Houses["Thorne"].Fame.GetValueOrDefault("treachery") / 4;
        Assert.True(valour < treachery, $"valour kept {valour:P0}, treachery {treachery:P0}");
        Assert.True(treachery > 0.7);
    }

    [Fact]
    public void AProudHouseInsultsAStainedOneAndAFeudFollows()
    {
        var (gm, s) = Houses();
        gm.NewsSettings.Enabled = false;
        gm.NoteDeed(s.Knights[5], "valour", 8, null, null, 0);    // Vane: proud
        gm.NoteDeed(s.Knights[6], "treachery", 3, null, null, 0); // Thorne: stained
        s.Knights[5].Traits.Zeal = 1; s.Knights[6].Traits.Zeal = 0.9; s.Knights[6].Traits.Courage = 0.9;
        for (int d = 1; d <= 30; d++) PolityTests.Tick(gm, s, d);
        Assert.True(s.HouseRelations.GetValueOrDefault(Social.HouseKey("Vane", "Thorne")) <= -40, $"relation {s.HouseRelations.GetValueOrDefault(Social.HouseKey("Vane", "Thorne"))}");
        Assert.True(s.Knights[6].BondWith(5) < -20);
    }

    [Fact]
    public void AShamedNameMostlyRaisesChildrenDrivenToRedeemIt()
    {
        int redeem = 0, bitter = 0;
        for (int seed = 0; seed < 40; seed++)
        {
            var (gm, s) = PolityTests.Realm(RuleForm.Feudal, SuccessionLaw.MalePreference, seed);
            s.Rule = null;
            s.Houses["Ashby"] = new NobleHouse { Surname = "Ashby", HeadId = 1, Fame = { ["treachery"] = 4 } };
            var child = s.Knights[3];
            double zeal = child.Traits.Zeal;
            gm.RaiseUnderName(child);
            if (child.Upbringing == "driven to redeem the name") { redeem++; Assert.True(child.Traits.Zeal >= zeal); }
            else if (child.Upbringing == "bitter at the name") bitter++;
        }
        Assert.Equal(40, redeem + bitter);
        Assert.True(redeem > bitter, $"{redeem} redeem, {bitter} bitter");
        Assert.True(bitter > 0, "always the same outcome: should be a tendency");
    }

    [Fact]
    public void AGloriousNameRaisesProudOrWorthyHeirs()
    {
        var kinds = new HashSet<string>();
        for (int seed = 0; seed < 20; seed++)
        {
            var (gm, s) = PolityTests.Realm(RuleForm.Feudal, SuccessionLaw.MalePreference, seed);
            s.Houses["Ashby"] = new NobleHouse { Surname = "Ashby", HeadId = 1, Fame = { ["valour"] = 8 } };
            gm.RaiseUnderName(s.Knights[3]);
            kinds.Add(s.Knights[3].Upbringing!);
        }
        Assert.Equal(new HashSet<string> { "raised proud", "raised to be worthy of the name" }, kinds);
    }

    [Fact]
    public void TheShamedSeekDeedsOfWar()
    {
        var (gm, s) = Houses();
        s.Houses["Thorne"].Fame["treachery"] = 3;
        Assert.Equal(1.3, gm.HonourFactor(s.Knights[6], "Crusade against the orc"));
        Assert.Equal(1.0, gm.HonourFactor(s.Knights[6], "Forage"));
        Assert.Equal(1.0, gm.HonourFactor(s.Knights[5], "Crusade against the orc"));
    }

    [Fact]
    public void ANameIsKnownForItsDeeds()
    {
        var (gm, s) = Houses();
        s.Houses["Vane"].Fame["valour"] = 8;
        s.Houses["Thorne"].Fame["treachery"] = 4;
        Assert.True(gm.NameWorth(s.Houses["Vane"]) >= 5);
        Assert.True(gm.NameWorth(s.Houses["Thorne"]) <= -5);
        Assert.Contains("stained", gm.KnownFor(s.Houses["Thorne"]));
        Assert.Contains("treachery", gm.KnownFor(s.Houses["Thorne"]));
    }
}

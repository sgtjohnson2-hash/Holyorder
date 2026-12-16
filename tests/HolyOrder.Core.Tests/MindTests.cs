using HolyOrder.Core;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Strategy;
using HolyOrder.Core.Tactics;
using Xunit.Abstractions;

namespace HolyOrder.Core.Tests;

/// <summary>Bill's overnight goal: people with their own likes, hopes, memories and moods, that change what they do.</summary>
public class MindTests
{
    private readonly ITestOutputHelper output;
    public MindTests(ITestOutputHelper o) => output = o;

    private static (GrandMaster gm, FactionState s) Order(int n = 12)
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        s.Layout = CastlePlanner.Layout(new BlockPos3(0, 100, 0), (_, _) => 100, new V3(0, 0, 1), 8);
        s.CompletedStage = 3;
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid", "knap" }, new FakeMaterials(), new Rng(3)) { ShelterFirst = false };
        for (int i = 1; i <= n; i++) gm.RegisterKnight(i, 0, female: false, estate: i <= 2 ? Estate.Knight : i <= 6 ? Estate.ManAtArms : Estate.Serf);
        return (gm, s);
    }

    private static ThinkResult Tick(GrandMaster gm, double day, List<DeathReport>? deaths = null, double satiety = 1) => gm.Think(new WorldSnapshot
    {
        TotalDays = day, HourOfDay = 10, RealSeconds = day * 2400, HomeChestExists = true, Deaths = deaths ?? new(),
        Knights = gm.State.Knights.Keys.Where(id => deaths?.Any(d => d.KnightId == id) != true).Select(id => new KnightState { EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15,
            FreeSlots = 8, Satiety = satiety, JobFinishedOrFailed = true, Weapon = WeaponProfile.Unarmed }).ToList(),
        Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }
    }, new FlatTerrain());

    [Fact]
    public void AtDuskTheyGoToTheFireAndTalkAndAStoryPassesFearOn()
    {
        var (gm, s) = Order(8);
        var teller = s.Knights[3]; var listener = s.Knights[4];
        var mt = gm.MindOf(teller); mt.Feelings["bear"] = -0.9;
        mt.Remember(new Memory { Day = 0.9, Kind = "loss", Group = "bear", Feeling = -0.9, Weight = 2, Text = "The bear took Hugh." });
        teller.Bonds[4] = 60; listener.Bonds[3] = 60;
        // Evening: everyone is sent to the fire.
        var r = gm.Think(new WorldSnapshot
        {
            TotalDays = 1.82, HourOfDay = 19.5, RealSeconds = 5000, HomeChestExists = true,
            Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(30 + id, 100, 0), Health = 15, MaxHealth = 15, FreeSlots = 8, Satiety = 1, JobFinishedOrFailed = true, Weapon = WeaponProfile.Unarmed }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }
        }, new FlatTerrain());
        Assert.True(gm.CurrentOrders.Values.Count(o => o.Reason == "evening by the fire") >= 4);
        // Sitting at the fire, they talk; over an evening the teller's fear reaches his friend.
        for (int i = 0; i < 30 && !gm.MindOf(listener).Feelings.ContainsKey("bear"); i++)
            gm.Think(new WorldSnapshot
            {
                TotalDays = 1.83 + i * 0.021, HourOfDay = 19.6, RealSeconds = 5100 + i * 20, HomeChestExists = true,
                Knights = new[] { 3L, 4L }.Select(id => new KnightState { EntityId = id, Pos = new V3(id, 100, 1), Health = 15, MaxHealth = 15, FreeSlots = 8, Satiety = 1, Weapon = WeaponProfile.Unarmed }).ToList(),
                Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }
            }, new FlatTerrain());
        Assert.True(gm.FireTalks > 0);
        Assert.True(gm.MindOf(listener).Feelings.GetValueOrDefault("bear") < -0.1);
    }

    [Fact]
    public void EveryoneHasTheirOwnLeaningsAndAHope()
    {
        var (gm, s) = Order(30);
        Tick(gm, 1);
        var minds = s.Knights.Values.Select(gm.MindOf).ToList();
        Assert.All(minds, m => Assert.False(string.IsNullOrEmpty(m.Ambition)));
        Assert.True(minds.Select(m => m.Ambition).Distinct().Count() >= 4, string.Join(", ", minds.Select(m => m.Ambition)));
        Assert.True(minds.Count(m => m.Likes.Count > 0) >= 20);
        // Men-at-arms dream of the accolade more than serfs do; serfs of freedom, never of knighthood.
        Assert.DoesNotContain(s.Knights.Values.Where(p => p.Estate == Estate.Serf), p => p.Mind!.Ambition == "knighthood");
        output.WriteLine(gm.DescribeMind(s.Knights[3]));
    }

    [Fact]
    public void LikedWorkIsReachedForAndWorkThatKeepsFailingSours()
    {
        var m = new Mind();
        m.Likes["build"] = 0.9; m.Likes["hunt"] = -0.8;
        Assert.True(Minds.WorkFactor(m, "build", "Build Camp") > 1.2);
        Assert.True(Minds.WorkFactor(m, "hunt", "Hunt") < 0.8);
        Assert.Equal(1, Minds.WorkFactor(null, "hunt", "Hunt"));
        // Ambition pulls: a would-be knight is keen on patrols.
        var squire = new Mind { Ambition = "knighthood" };
        Assert.True(Minds.WorkFactor(squire, "patrol", "Patrol") > Minds.WorkFactor(squire, "build", "Build Camp"));
    }

    [Fact]
    public void AKinsmansDeathIsGrievedFearedAndAvenged()
    {
        var (gm, s) = Order();
        s.Knights[4].FatherId = 3; // 4 is 3's son
        s.Knights[4].Traits.Zeal = 0.9; s.Knights[4].Traits.Courage = 0.9;
        s.Knights[5].Bonds[3] = 70; s.Knights[3].Bonds[5] = 70; // 5 was 3's friend
        Tick(gm, 1);
        Tick(gm, 1.1, deaths: new() { new DeathReport(3, new V3(40, 100, 40), "game:ork-normal", "orcs", "battle") });
        var son = gm.MindOf(s.Knights[4]);
        Assert.Contains(son.Memories, x => x.Kind == "loss" && x.Who == 3 && x.Group == "orcs");
        Assert.Equal("vengeance:orcs", son.Ambition);
        Assert.True(son.Feelings["orcs"] < 0);
        Assert.Contains(gm.State.Doctrine.Chronicle, l => l.Contains("swears vengeance"));
        var friend = gm.MindOf(s.Knights[5]);
        Assert.Contains(friend.Memories, x => x.Kind == "loss" && x.Who == 3);
        // Next morning the grief shows in their mood.
        Tick(gm, 2.2);
        Assert.True(son.Mood < 0, $"mood {son.Mood}");
        output.WriteLine(gm.DescribeMind(s.Knights[4]));
        Assert.Contains("orcs", gm.SpeakMind(s.Knights[4]));
    }

    [Fact]
    public void AHopeFulfilledIsRememberedAndANewOneTakesItsPlace()
    {
        var (gm, s) = Order();
        Tick(gm, 1);
        var p = s.Knights[5];
        var m = gm.MindOf(p);
        m.Ambition = "knighthood"; m.AmbitionSince = 1;
        p.Estate = Estate.Knight; // dubbed
        Tick(gm, 2.5);
        Assert.Contains("knighthood", m.Achieved);
        Assert.NotEqual("knighthood", m.Ambition);
        Assert.Contains(m.Memories, x => x.Kind == "achieved");
        Assert.Contains(gm.State.Doctrine.Chronicle, l => l.Contains("longed for"));
    }

    [Fact]
    public void HungerSoursEveryone()
    {
        var (gm, s) = Order();
        Tick(gm, 1);
        Tick(gm, 2.2, satiety: 0.1);
        Assert.True(gm.MeanMood(_ => true) < -0.2, $"mean {gm.MeanMood(_ => true)}");
    }
}

public class MindTalkTests
{
    [Fact]
    public void AskedHowTheyFareTheyAnswerFromTheirOwnMind()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid" }, new FakeMaterials(), new Rng(3));
        gm.RegisterKnight(1, 0, female: false, estate: Estate.ManAtArms);
        var m = gm.MindOf(s.Knights[1]);
        m.Ambition = "land";
        var r = gm.Hear("Bill", new V3(1, 100, 0), "What do you want, friend?", new List<(long, V3)> { (1, new V3(0, 100, 0)) }, 10, 1);
        Assert.NotNull(r);
        Assert.Contains("Land of my own", r!.Value.Text);
    }
}

public class ChatterTests
{
    private static ThinkResult Tick(GrandMaster gm, FactionState s, double day, double secs, V3? player) =>
        gm.Think(new WorldSnapshot
        {
            TotalDays = day, DayOfYear = 20, HourOfDay = 10, HomeChestExists = true, RealSeconds = secs,
            Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = new V3(id, 100, 0), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, JobFinishedOrFailed = true }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 },
            Sightings = player is V3 p ? new() { new Sighting { EntityId = 500, Code = "player", PlayerName = "Bill", Pos = p, Health = 15, MaxHealth = 15, Stance = Stance.Tolerated } } : new()
        }, new FlatTerrain());

    private static (GrandMaster, FactionState) Band()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = 1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid" }, new FakeMaterials(), new Rng(3));
        gm.RegisterKnight(1, 0, estate: Estate.ManAtArms);
        gm.MindOf(s.Knights[1]).Mood = 0.9;
        return (gm, s);
    }

    [Fact]
    public void APasserByOverhearsWhatIsOnTheirMindButNotEveryThink()
    {
        var (gm, s) = Band();
        var said = Tick(gm, s, 1.0, 100, new V3(3, 100, 0)).Speech.Where(x => x.KnightId == 1).ToList();
        Assert.Contains(said, x => x.Text.Length > 0);
        var again = Tick(gm, s, 1.001, 110, new V3(3, 100, 0)).Speech.Count(x => x.KnightId == 1);
        Assert.True(again < said.Count, "chatter is rate-limited per player");
    }

    [Fact]
    public void NobodyTalksToThemselvesWithNoOneAround()
    {
        var (gm, s) = Band();
        Assert.DoesNotContain(Tick(gm, s, 1.0, 100, null).Speech, x => x.KnightId == 1);
    }
}

public class StandByOurOwnTests
{
    private static ThinkResult Tick(GrandMaster gm, FactionState s, List<Sighting> seen, Func<long, V3> where, Func<long, WeaponProfile> arms) =>
        gm.Think(new WorldSnapshot
        {
            TotalDays = 1, DayOfYear = 20, HourOfDay = 10, RealSeconds = 100, HomeChestExists = true,
            Knights = s.Knights.Keys.Select(id => new KnightState { EntityId = id, Pos = where(id), Health = 15, MaxHealth = 15, Satiety = 1, FreeSlots = 8, Weapon = arms(id) }).ToList(),
            Stockpile = new() { [EquipmentPolicy.FoodKey] = 1_000_000 }, Sightings = seen
        }, new FlatTerrain());

    private static WeaponProfile Spear => new(WeaponClass.Melee, "game:spear-generic-flint", 4, 2.5f, 0, 1, false, 0);

    [Fact]
    public void ABrotherComesToHisFriendsAidUnbidden()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = 1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid" }, new FakeMaterials(), new Rng(3));
        for (int i = 1; i <= 6; i++) gm.RegisterKnight(i, 0, estate: Estate.ManAtArms);
        s.Knights[2].Bonds[1] = 80; s.Knights[2].Traits.Courage = 0.7;
        // Man 1 is far out at 200; a wolf goes for him; his friend 2 works 10 blocks off. Home is far: the marshal's call is not the point.
        var wolf = new Sighting { EntityId = 900, Code = "game:wolf-male", GroupKey = "wolf", Pos = new V3(203, 100, 0), Health = 10, MaxHealth = 10, WeaponDamage = 4, Stance = Stance.Unclean, TargetingEntityId = 1 };
        // Others stand nearer the wolf, so the marshal has enough men without him.
        Tick(gm, s, new() { wolf }, id => id == 1 ? new V3(200, 100, 0) : id == 2 ? new V3(182, 100, 0) : new V3(201 + id, 100, 2), _ => Spear);
        Assert.True(gm.CurrentOrders.TryGetValue(2, out var o) && o.Kind == OrderKind.Fight && o.Combat!.Stance != CombatStance.FallBack, $"friend does {o?.Reason}");
    }

    [Fact]
    public void TheTimidKeepClearOfWhatKilledTheirKin()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = 1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid" }, new FakeMaterials(), new Rng(3));
        for (int i = 1; i <= 3; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        s.Knights[3].Traits.Courage = 0.2;
        gm.MindOf(s.Knights[3]).Feelings["bear"] = -0.8;
        var bear = new Sighting { EntityId = 901, Code = "game:bear-male-brown", GroupKey = "bear", Pos = new V3(150, 100, 10), Health = 40, MaxHealth = 40, WeaponDamage = 8, Stance = Stance.Unclean };
        Tick(gm, s, new() { bear }, id => new V3(140 + id, 100, 0), _ => WeaponProfile.Unarmed);
        Assert.True(gm.CurrentOrders.TryGetValue(3, out var o) && o.Reason == "keeps clear of the bear", $"timid one does {o?.Reason}");
        var to = o!.Combat!.FallBackTo!.Value;
        Assert.True(to.HorizontalDistanceTo(bear.Pos) > 25);
    }
}

public class GrudgeTests
{
    [Fact]
    public void NobodyWantsToWorkBesideAManHeHates()
    {
        var s = new FactionState { Home = new BlockPos3(0, 100, 0), FoundedDays = 0, CompletedStage = 1 };
        var gm = new GrandMaster(s, new Relations(), new EquipmentPolicy(), new FakeRecipeBook(), new[] { "grid" }, new FakeMaterials(), new Rng(3));
        for (int i = 1; i <= 2; i++) gm.RegisterKnight(i, 0, estate: Estate.Serf);
        double before = gm.MindFactorFor(s.Knights[1], "gather:wood", "Gather wood", new V3(50, 100, 0));
        s.Knights[1].Bonds[2] = -60;
        gm.NoteWorkFor(2, "gather:wood", new V3(55, 100, 0));
        double after = gm.MindFactorFor(s.Knights[1], "gather:wood", "Gather wood", new V3(50, 100, 0));
        Assert.True(after < before * 0.8, $"{before:0.00} -> {after:0.00}");
        // The same work far from him is no matter.
        Assert.Equal(before, gm.MindFactorFor(s.Knights[1], "gather:wood", "Gather wood", new V3(200, 100, 0)), 3);
    }
}

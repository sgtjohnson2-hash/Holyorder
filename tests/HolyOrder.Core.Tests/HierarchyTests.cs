using HolyOrder.Core;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Learning;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Tests;

public class HierarchyTests
{
    private static KnightProfile P(long id, Estate e) => new() { EntityId = id, Name = "Odo" + id + " the Grey", Estate = e, Traits = new Traits { Courage = 0.5, Discipline = 0.5 } };

    [Fact]
    public void SerfsBecomeMenAtArmsSwornIntoLancesAndEachKnightTakesASquire()
    {
        var m = new Dictionary<long, KnightProfile> { [1] = P(1, Estate.Noble), [2] = P(2, Estate.Knight) };
        for (long i = 3; i <= 14; i++) m[i] = P(i, Estate.Serf);
        var d = new Doctrine();
        for (int t = 0; t < 10; t++) Society.Update(m, 1, threat: 2, armouryCanEquip: false, new List<string>(), t, d);

        var men = m.Values.Where(p => p.Estate is Estate.ManAtArms or Estate.Sergeant).ToList();
        Assert.NotEmpty(men);
        Assert.All(men, p => Assert.True(p.ServesKnightId is 1 or 2));
        // One squire per lord, sworn to him.
        Assert.Equal(1, m.Values.Count(p => p.Estate == Estate.Squire && p.ServesKnightId == 1));
        Assert.Equal(1, m.Values.Count(p => p.Estate == Estate.Squire && p.ServesKnightId == 2));
        // Lances are filled evenly, not all to one lord.
        var lances = Society.Lances(m);
        Assert.True(Math.Abs(lances[1].Count - lances[2].Count) <= 1);
        Assert.Contains(m.Values, p => p.Estate == Estate.Serf); // the fields are not emptied
    }

    [Fact]
    public void VeteranMenAtArmsGetASergeantAndCanBeKnightedForGreatDeeds()
    {
        var m = new Dictionary<long, KnightProfile> { [1] = P(1, Estate.Noble) };
        for (long i = 2; i <= 6; i++) { m[i] = P(i, Estate.ManAtArms); m[i].ServesKnightId = 1; m[i].BattlesSurvived = 1; }
        m[7] = P(7, Estate.Squire); m[7].ServesKnightId = 1;
        m[6].BattlesSurvived = 5; m[6].Kills = 8;
        Society.Update(m, 1, 0, armouryCanEquip: true, new List<string>(), 10, new Doctrine());
        Society.Update(m, 1, 0, armouryCanEquip: false, new List<string>(), 11, new Doctrine());
        Assert.Equal(Estate.Knight, m[6].Estate); // knighted on the field (no squire was ready)
        Assert.Contains(m.Values, p => p.Estate == Estate.Sergeant);
        Assert.Equal("Sergeant", m.Values.First(p => p.Estate == Estate.Sergeant).Styled.Split(' ')[0]);
    }

    [Fact]
    public void ALanceStandsTogetherInTheLine()
    {
        var profiles = new Dictionary<long, KnightProfile> { [1] = P(1, Estate.Knight), [2] = P(2, Estate.Knight) };
        // Retainers alternate between the two lords so a plain assignment would mix them.
        for (long i = 3; i <= 10; i++) { profiles[i] = P(i, Estate.ManAtArms); profiles[i].ServesKnightId = i % 2 == 0 ? 2 : 1; }
        var men = profiles.Keys.Select(id => Make.Knight(id, id)).ToList();
        var slots = FormationGeometry.Slots(Formation.Line, men.Count, 0);
        var a = FormationGeometry.Assign(men, slots, id => BattleCommander.LanceOf(id, profiles));
        foreach (var rank in a.GroupBy(kv => Math.Round(kv.Value.Offset.Z, 1)))
        {
            var lanceOrder = rank.OrderBy(kv => kv.Value.Offset.X).Select(kv => BattleCommander.LanceOf(kv.Key, profiles)).ToList();
            int switches = lanceOrder.Zip(lanceOrder.Skip(1)).Count(p => p.First != p.Second);
            Assert.True(switches <= 1, $"lances interleaved: {string.Join(",", lanceOrder)}");
        }
    }

    [Fact]
    public void AManFollowsHisLordsBannerBeyondShoutingRange()
    {
        var bc = new BattleCommander(new Rng(2)) { ResponseOvermatch = double.PositiveInfinity };
        var profiles = new Dictionary<long, KnightProfile> { [1] = P(1, Estate.Noble), [2] = P(2, Estate.Knight), [3] = P(3, Estate.ManAtArms), [4] = P(4, Estate.ManAtArms) };
        profiles[3].ServesKnightId = 2;
        // 1 commands at 0; his knight 2 is 15 off; 3 (sworn to 2) and 4 (sworn to nobody nearby) stand 45 off, 30 from knight 2.
        var knights = new List<KnightState> { Make.Knight(1, 0), Make.Knight(2, 15), Make.Knight(3, 45), Make.Knight(4, 45, 1) };
        var orcs = Enumerable.Range(0, 3).Select(i => { var o = Make.Orc(100 + i, 30 + i, 10); o.Stance = Stance.Unclean; return o; }).ToList();
        bc.Tick(new WorldSnapshot { RealSeconds = 0, Knights = knights, Sightings = orcs }, profiles, new Doctrine(), null, false, null, _ => { }, 1);
        var hops = bc.Current!.Command.Hops;
        Assert.Equal(1, hops[3]); // via his lord's banner
        Assert.Equal(-1, hops[4]); // a stranger's shout doesn't carry that far
    }
}

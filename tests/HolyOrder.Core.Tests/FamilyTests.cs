using HolyOrder.Core;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Learning;

namespace HolyOrder.Core.Tests;

public class FamilyTests
{
    private static KnightProfile P(long id, Estate e, bool female, Office o = Office.None) =>
        new() { EntityId = id, Name = (female ? "Agnes" : "Hugh") + id + " Varne" + id, Surname = "Varne" + id, Estate = e, Female = female, Office = o, Traits = new Traits { Piety = 0.5, Diligence = 0.5 } };

    private static (Dictionary<long, KnightProfile> m, HashSet<long> alive) Village(bool chaplain = true)
    {
        var m = new Dictionary<long, KnightProfile>
        {
            [1] = P(1, Estate.Noble, false), // Grand Master: does not marry
            [2] = P(2, Estate.Serf, false), [3] = P(3, Estate.Serf, true),
            [4] = P(4, Estate.Knight, false), [5] = P(5, Estate.Squire, true),
        };
        if (chaplain) m[6] = P(6, Estate.Knight, false, Office.Chaplain);
        return (m, m.Keys.ToHashSet());
    }

    private static List<BirthDue> Run(Dictionary<long, KnightProfile> m, HashSet<long> alive, double now, double elapsed, ref double lw, int common = 2, int lordly = 1, double food = 10, int seed = 1)
        => Family.Update(m, alive, 1, now, elapsed, food, common, lordly, new FamilyRules(), new Rng(seed), new Doctrine(), ref lw, new Dictionary<long, PersonRecord>());

    [Fact]
    public void CouplesMarryOnlyWithAChaplainHouseAndFood()
    {
        var (m, alive) = Village(chaplain: false);
        double lw = -100;
        Run(m, alive, 0, 0, ref lw);
        Assert.All(m.Values, p => Assert.Null(p.SpouseId)); // no chaplain, no wedding

        (m, alive) = Village();
        lw = -100;
        Run(m, alive, 0, 0, ref lw, food: 0.5);
        Assert.All(m.Values, p => Assert.Null(p.SpouseId)); // hungry: no wedding

        for (int d = 0; d < 3; d++) Run(m, alive, d * 1.5, 0, ref lw);
        Assert.Equal(3, m[2].SpouseId); // serf marries serf
        Assert.Equal(5, m[4].SpouseId); // knight marries squire (one estate apart)
        Assert.Equal(m[2].Surname, m[3].Surname); // she takes his name
        Assert.Null(m[1].SpouseId); Assert.Null(m[6].SpouseId); // Grand Master and chaplain stay unwed

        // No cottage: commoners can't set up a household.
        (m, alive) = Village();
        lw = -100;
        for (int d = 0; d < 3; d++) Run(m, alive, d * 1.5, 0, ref lw, common: 0);
        Assert.Null(m[2].SpouseId);
    }

    [Fact]
    public void MarriedCouplesHaveChildrenWhoComeOfAge()
    {
        var (m, alive) = Village();
        double lw = -100;
        var births = new List<BirthDue>();
        for (double day = 0; day < 40 && births.Count == 0; day += 0.5) births = Run(m, alive, day, 0.5, ref lw, seed: (int)(day * 10));
        Assert.NotEmpty(births);
        var b = births[0];
        Assert.True(m[b.MotherId].Female);
        Assert.Equal(m[b.MotherId].SpouseId, b.FatherId);

        // The child grows up into a serf.
        var child = new KnightProfile { EntityId = 50, Name = "Edith Varne2", Adult = false, BornDays = 10, MotherId = 3, FatherId = 2, Female = true };
        m[50] = child; alive.Add(50);
        Assert.False(child.IsFighter);
        Assert.StartsWith("Young", child.Styled);
        Run(m, alive, 10 + new FamilyRules().ChildhoodDays + 0.1, 0.1, ref lw);
        Assert.True(child.Adult);
        Assert.Equal(Estate.Serf, child.Estate);
    }

    [Fact]
    public void KinDoNotMarry()
    {
        var a = new KnightProfile { EntityId = 10, FatherId = 2, MotherId = 3 };
        var b = new KnightProfile { EntityId = 11, FatherId = 2, MotherId = 3, Female = true };
        Assert.True(Family.Kin(a, b));
        Assert.True(Family.Kin(a, new KnightProfile { EntityId = 3, Female = true }));
        Assert.False(Family.Kin(a, new KnightProfile { EntityId = 12, FatherId = 7 }));
    }

    [Fact]
    public void ChildrenOnlyDoLightWork()
    {
        Assert.True(Family.ChildWork("Forage"));
        Assert.True(Family.ChildWork("Farm demesne"));
        Assert.False(Family.ChildWork("Build Ringwork"));
        Assert.False(Family.ChildWork("Patrol"));
    }
}

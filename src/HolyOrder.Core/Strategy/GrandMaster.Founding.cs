using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Knights;

namespace HolyOrder.Core.Strategy;

/// <summary>One household the founders bring with them: a husband, his wife (already among them, or to be spawned), their children.</summary>
public sealed class FoundingHousehold
{
    public long HusbandId { get; init; }
    /// <summary>The wife if she is already one of the founders (serf couples); null if she comes with him (spawn her).</summary>
    public long? WifeId { get; set; }
    public Estate WifeEstate { get; init; }
    /// <summary>Children by sex and age in game days (all under age; the eldest close to coming of age).</summary>
    public List<(bool Female, double AgeDays)> Children { get; } = new();
}

public sealed class FoundingFamilySettings
{
    /// <summary>Lords (knights and nobles) all come married (Bill). This share of them brings children.</summary>
    public double LordsWithChildren = 0.85;
    public double MenAtArmsMarried = 0.4;
    /// <summary>Share of the serfs who come as married couples (paired among the founding serfs).</summary>
    public double SerfsMarried = 0.5;
    public int MaxChildrenLord = 4;
    public int MaxChildrenCommon = 3;
}

/// <summary>
/// The founding households. A medieval lord came to new land with his family and household; so did many of his
/// men. Nobility marries nobility: a lord's wife is a lady of his estate and joins his house. Commoners marry
/// commoners. Children are under age (they come of age as any child born here does) and carry their father's name.
/// </summary>
public sealed partial class GrandMaster
{
    public FoundingFamilySettings FoundingFamilies { get; } = new();

    /// <summary>Decides the founding households from the founders registered so far. The mod spawns the wives and children.</summary>
    public List<FoundingHousehold> PlanFoundingHouseholds()
    {
        var s = FoundingFamilies;
        var list = new List<FoundingHousehold>();
        var men = state.Knights.Values.Where(p => p.Adult && !p.Female && p.SpouseId == null).OrderBy(p => p.EntityId).ToList();
        foreach (var lord in men.Where(p => p.Estate.IsLord()))
        {
            var h = new FoundingHousehold { HusbandId = lord.EntityId, WifeEstate = lord.Estate };
            if (rng.NextDouble() < s.LordsWithChildren) AddChildren(h, 1 + rng.Next(Math.Max(1, s.MaxChildrenLord)));
            list.Add(h);
        }
        foreach (var man in men.Where(p => p.Estate is Estate.ManAtArms or Estate.Sergeant or Estate.Squire))
        {
            if (rng.NextDouble() >= s.MenAtArmsMarried) continue;
            var h = new FoundingHousehold { HusbandId = man.EntityId, WifeEstate = Estate.Serf };
            AddChildren(h, rng.Next(s.MaxChildrenCommon + 1));
            list.Add(h);
        }
        var serfMen = men.Where(p => p.Estate == Estate.Serf).ToList();
        var serfWomen = state.Knights.Values.Where(p => p.Adult && p.Female && p.SpouseId == null && p.Estate == Estate.Serf).OrderBy(p => p.EntityId).ToList();
        int serfs = state.Knights.Values.Count(p => p.Estate == Estate.Serf && p.Adult);
        int couples = Math.Min(Math.Min(serfMen.Count, serfWomen.Count), (int)Math.Round(serfs * s.SerfsMarried / 2));
        for (int i = 0; i < couples; i++)
        {
            var h = new FoundingHousehold { HusbandId = serfMen[i].EntityId, WifeId = serfWomen[i].EntityId, WifeEstate = Estate.Serf };
            AddChildren(h, rng.Next(s.MaxChildrenCommon + 1));
            list.Add(h);
        }
        return list;
    }

    private void AddChildren(FoundingHousehold h, int n)
    {
        // Spaced like real births: the eldest up to just under age, each younger one at least a birth-spacing apart.
        double age = Families.ChildhoodDays * (0.4 + rng.NextDouble() * 0.55);
        for (int i = 0; i < n && age > 0.5; i++)
        {
            h.Children.Add((rng.Next(2) == 0, age));
            age -= Families.BirthSpacingDays * (1 + rng.NextDouble());
        }
    }

    /// <summary>Marries two founders (no rite: they came married).</summary>
    public void MarryFounders(long husbandId, long wifeId)
    {
        if (!state.Knights.TryGetValue(husbandId, out var m) || !state.Knights.TryGetValue(wifeId, out var w)) return;
        m.SpouseId = w.EntityId;
        w.SpouseId = m.EntityId;
        w.Surname = m.Surname;
        w.Name = $"{w.FirstName} {m.Surname}";
        if (state.People.TryGetValue(m.EntityId, out var pm) && !pm.Spouses.Contains(w.EntityId)) pm.Spouses.Add(w.EntityId);
        if (state.People.TryGetValue(w.EntityId, out var pw)) { if (!pw.Spouses.Contains(m.EntityId)) pw.Spouses.Add(m.EntityId); pw.Name = w.Name; }
        // A lady comes from a noble house of her own, abroad: the marriage made an alliance before the Order set out.
        if (w.Estate.IsLord() && m.Estate.IsLord())
        {
            var taken = state.Houses.Keys.Concat(state.Knights.Values.Select(p => p.Surname)).ToHashSet();
            string maiden = KnightProfile.Surnames.Where(x => !taken.Contains(x)).DefaultIfEmpty(w.FirstName + "son").ElementAt(rng.Next(Math.Max(1, KnightProfile.Surnames.Count(x => !taken.Contains(x)))));
            w.MaidenSurname = maiden;
            if (!state.Houses.ContainsKey(maiden))
                state.Houses[maiden] = new NobleHouse { Surname = maiden, Arms = Heraldry.NewArms(rng, state.Houses.Values.Select(x => x.Arms)), FoundedDays = 0, Abroad = true };
            if (!state.Houses.ContainsKey(m.Surname))
                state.Houses[m.Surname] = new NobleHouse { Surname = m.Surname, Arms = Heraldry.NewArms(rng, state.Houses.Values.Select(x => x.Arms)), HeadId = m.EntityId, FoundedDays = 0 };
            state.HouseRelations[Social.HouseKey(m.Surname, maiden)] = 35;
        }
        else w.MaidenSurname ??= null;
    }

    /// <summary>A child who came with the founders: under age, of the father's name, born ageDays ago.</summary>
    public KnightProfile RegisterFoundingChild(long entityId, long fatherId, long? motherId, bool female, double ageDays, double nowDays)
    {
        state.Knights.TryGetValue(fatherId, out var father);
        string surname = father?.Surname is { Length: > 0 } sn ? sn : rng.Pick(KnightProfile.Surnames);
        var child = KnightProfile.Create(entityId, rng, nowDays, female, surname);
        child.Adult = false;
        child.BornDays = nowDays - ageDays;
        child.FatherId = fatherId;
        child.MotherId = motherId;
        child.Estate = Estate.Serf;
        state.Knights[entityId] = child;
        state.People[entityId] = new PersonRecord { Id = entityId, Name = child.Name, Female = female, FatherId = fatherId, MotherId = motherId, BornDays = child.BornDays, JoinedDays = nowDays };
        state.TotalRecruited++;
        return child;
    }
}

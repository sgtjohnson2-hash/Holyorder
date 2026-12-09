using System;
using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Building;
using HolyOrder.Core.Knights;
using HolyOrder.Core.Knowledge;
using HolyOrder.Core.Tactics;

namespace HolyOrder.Core.Strategy;

/// <summary>A chartered town: its liberties, its mayor, its market and fair, and how sore it is with its lord.</summary>
public sealed class Town
{
    public string Name { get; set; } = "";
    public double ChartedDays { get; set; }
    public long? MayorId { get; set; }
    public List<string> Liberties { get; set; } = new();
    /// <summary>0..100: refused petitions, hunger and forced labour. At 80 the town rises.</summary>
    public double Grievance { get; set; }
    public double LastDayDays { get; set; } = -1;
    public double LastPetitionDays { get; set; }
    /// <summary>Day of the week (0..5; 6 is the Lord's day) the market is held, and the day of the year of the fair.</summary>
    public int MarketDay { get; set; } = 3;
    public int FairDayOfYear { get; set; }
}

/// <summary>A craft guild: masters, journeymen and apprentices of one craft, with a warden and (in time) a hall.</summary>
public sealed class Guild
{
    public string Craft { get; set; } = "";
    public string Name { get; set; } = "";
    public double FoundedDays { get; set; }
    public long? WardenId { get; set; }
    /// <summary>The guild hall: the name of its building in the village plan, once one is planned.</summary>
    public string? Hall { get; set; }
}

/// <summary>A burgher family that lives by trade: it takes the Order's trading and carrying.</summary>
public sealed class MerchantHouse
{
    public string Surname { get; set; } = "";
    public long? HeadId { get; set; }
    public double FoundedDays { get; set; }
}

public sealed class TownRules
{
    public bool Enabled { get; set; } = true;
    /// <summary>A village becomes a town (if the council grants a charter) with this many built cottages and adult commoners.</summary>
    public int CharterCottages { get; set; } = 8;
    public int CharterCommoners { get; set; } = 20;
    /// <summary>"Town air makes free after a year and a day": days a craftsman must live under the charter. Below 0: one game year and a day.</summary>
    public double TownAirDays { get; set; } = -1;
    /// <summary>At most this share of the commoners may be burghers; the fields need hands.</summary>
    public double BurgherShare { get; set; } = 0.35;
    public int JourneymanPractice { get; set; } = 8;
    public int MasterPractice { get; set; } = 25;
    public int ApprenticesPerMaster { get; set; } = 2;
    public int GuildMinMembers { get; set; } = 3;
    public double PetitionEveryDays { get; set; } = 7;
}

/// <summary>
/// Towns, guilds and merchant houses, after the medieval pattern: a village that has grown and holds craftsmen asks
/// its lord for a charter; under it, a serf who lives by a craft for a year and a day is free (a burgher). Each
/// craft with enough hands forms a guild that ranks its people apprentice, journeyman and master, and is a closed
/// shop: masters vote on new masters, favouring their own kin, and outsiders get the craft's work last. Burgher
/// families who trade become merchant houses. The town holds a weekly market and a yearly fair, chooses or is given
/// a mayor, and petitions for liberties: its lords and the Church lean against, the steward for. Refused too often,
/// or starved, the town rises like the serfs do. Coin, prices and toll freedom come with money.
/// </summary>
public sealed partial class GrandMaster
{
    public TownRules TownSettings { get; } = new();

    /// <summary>Liberties a town asks for, in order, and what each one does.</summary>
    public static readonly string[] TownLiberties =
    {
        "elect its own mayor",           // the masters choose the mayor; else the Grand Master names one
        "freedom from castle works",     // burghers are not set to the lord's building
        "its own court"                  // the town settles its own quarrels: grievance grows half as fast
    };

    private void Towns(WorldSnapshot snap, List<KnightState> alive, ThinkResult result)
    {
        var tr = TownSettings;
        if (!tr.Enabled || state.Home == null) return;
        double now = snap.TotalDays;
        var t = state.Town;
        if (t != null && now - t.LastDayDays < 1) return;
        if (t != null) t.LastDayDays = now;
        var commoners = state.Knights.Values.Where(p => p.Adult && p.Clergy == ClergyRank.None && p.Estate is Estate.Serf or Estate.Burgher).ToList();
        string? CraftOf(KnightProfile p) => p.Practice.Where(kv => kv.Key.StartsWith("craft:") && kv.Key != "craft:grid" && kv.Key != "craft:knap")
            .OrderByDescending(kv => kv.Value).Select(kv => kv.Key[6..]).FirstOrDefault();

        // The charter.
        if (t == null)
        {
            if (now - state.LastTownPetitionDays < tr.PetitionEveryDays) return;
            int built = state.Village.Count(h => h.Placements.All(p => state.Placed.Contains(FactionState.Key(p.Pos))));
            int crafters = commoners.Count(p => CraftOf(p) is string c && p.PracticeIn("craft:" + c) >= tr.JourneymanPractice);
            if (built < tr.CharterCottages || commoners.Count < tr.CharterCommoners || crafters < 3) return;
            state.LastTownPetitionDays = now;
            if (!CouncilAgrees($"granting {state.VillageName} a town charter", c => TownLean(c, 0.25), now)) { D.Note($"The people of {state.VillageName} ask for a charter. The council refuses it, for now."); return; }
            state.Town = t = new Town { Name = state.VillageName, ChartedDays = now, LastDayDays = now, LastPetitionDays = now,
                MarketDay = 3, FairDayOfYear = snap.DayOfYear };
            D.Note($"{t.Name} is granted a charter and is a town now, with a market every week and a fair each year on this day.");
        }

        // Town air makes free: a craftsman who has lived under the charter a year and a day.
        double air = tr.TownAirDays >= 0 ? tr.TownAirDays : snap.DaysPerMonth * 12 + 1;
        int maxBurghers = (int)(commoners.Count * tr.BurgherShare);
        if (now - t.ChartedDays >= air)
            foreach (var p in commoners.Where(p => p.Estate == Estate.Serf && p.Office == Office.None && p.FiefName == null && CraftOf(p) is string c && p.PracticeIn("craft:" + c) >= tr.JourneymanPractice)
                                       .OrderByDescending(p => p.Practice.Where(kv => kv.Key.StartsWith("craft:")).Sum(kv => kv.Value)).ToList())
            {
                if (commoners.Count(x => x.Estate == Estate.Burgher) >= maxBurghers) break;
                p.Estate = Estate.Burgher; p.ServesKnightId = null;
                D.Note($"{p.Name} has lived by a craft in {t.Name} a year and a day: free, a burgher of the town.");
            }

        UpdateGuilds(now, commoners, CraftOf);
        UpdateMerchants(now);
        TownPolitics(snap, t, commoners);
    }

    /// <summary>How a counsellor leans on the town's asks: the steward for (a rich town pays), lords and the Church against.</summary>
    private double TownLean(KnightProfile c) => TownLean(c, 0);

    /// <summary>bias: a charter itself pays (rents, market dues) and is easier to grant than each liberty after it.</summary>
    private double TownLean(KnightProfile c, double bias) => bias + PolityTownBias +
        (c.Office == Office.Steward || c.Office == Office.Chamberlain ? 0.35 : 0)
        + Mercy(c) * 0.6 - 0.25
        - (c.Clergy != ClergyRank.None || c.Office == Office.Chaplain ? 0.3 : 0)
        - (c.Estate == Estate.Noble ? 0.15 : 0);

    private void UpdateGuilds(double now, List<KnightProfile> commoners, Func<KnightProfile, string?> craftOf)
    {
        var tr = TownSettings;
        // Founding: a craft with enough skilled hands forms a guild; its best hands are its first masters.
        foreach (var g in commoners.Where(p => craftOf(p) != null && p.PracticeIn("craft:" + craftOf(p)) >= tr.JourneymanPractice).GroupBy(p => craftOf(p)!))
        {
            if (state.Guilds.Any(x => x.Craft == g.Key) || g.Count() < tr.GuildMinMembers) continue;
            var guild = new Guild { Craft = g.Key, Name = GuildName(g.Key), FoundedDays = now };
            state.Guilds.Add(guild);
            var first = g.OrderByDescending(p => p.PracticeIn("craft:" + g.Key)).ToList();
            foreach (var p in first) { p.GuildCraft = g.Key; p.GuildRank = GuildRank.Journeyman; }
            foreach (var p in first.Where(p => p.PracticeIn("craft:" + g.Key) >= tr.MasterPractice).DefaultIfEmpty(first[0]).Take(Math.Max(1, first.Count / 3)))
                p.GuildRank = GuildRank.Master;
            D.Note($"The {guild.Name} is founded: {first.Count(p => p.GuildRank == GuildRank.Master)} master(s), {first.Count(p => p.GuildRank == GuildRank.Journeyman)} journeymen.");
        }
        foreach (var guild in state.Guilds)
        {
            string key = "craft:" + guild.Craft;
            var members = state.Knights.Values.Where(p => p.GuildCraft == guild.Craft).ToList();
            var masters = members.Where(p => p.GuildRank == GuildRank.Master).ToList();
            // Apprentices: the young (or the new) who have begun the craft, bound to a master with room.
            foreach (var p in state.Knights.Values.Where(p => p.GuildCraft == null && p.Clergy == ClergyRank.None && p.Estate is Estate.Serf or Estate.Burgher
                                                              && p.PracticeIn(key) >= 1 && p.PracticeIn(key) < tr.JourneymanPractice
                                                              && (p.Adult || p.BornDays is double b && now - b >= Families.ChildhoodDays * 0.6)).ToList())
            {
                var m = masters.Where(m => members.Count(a => a.MasterId == m.EntityId && a.GuildRank == GuildRank.Apprentice) < tr.ApprenticesPerMaster)
                    .OrderByDescending(m => m.Surname == p.Surname ? 1 : 0).ThenByDescending(m => m.BondWith(p.EntityId)).FirstOrDefault();
                if (m == null) break;
                p.GuildCraft = guild.Craft; p.GuildRank = GuildRank.Apprentice; p.MasterId = m.EntityId;
                members.Add(p);
            }
            // Journeymen: an apprentice who has learned enough is free to work for wages (when there are wages).
            foreach (var p in members.Where(p => p.GuildRank == GuildRank.Apprentice && p.Adult && p.PracticeIn(key) >= tr.JourneymanPractice))
            { p.GuildRank = GuildRank.Journeyman; p.MasterId = null; }
            // Masters: the masters vote, and they guard their trade. Kin of a master is favoured; more masters, more refusals.
            foreach (var p in members.Where(p => p.GuildRank == GuildRank.Journeyman && p.PracticeIn(key) >= tr.MasterPractice).ToList())
            {
                if (masters.Count == 0) { p.GuildRank = GuildRank.Master; masters.Add(p); continue; }
                double closed = masters.Count / (double)Math.Max(1, members.Count);
                int ayes = masters.Count(m => (m.Surname == p.Surname ? 0.8 : 0) + m.BondWith(p.EntityId) / 100.0 + 0.45 - closed + (rng.NextDouble() - 0.5) * 0.3 > 0);
                if (ayes * 2 > masters.Count && PaysMasterFee(p, guild)) { p.GuildRank = GuildRank.Master; masters.Add(p); D.Note($"{p.Name} is made a master of the {guild.Name}."); }
            }
            // The warden: the most practised master.
            guild.WardenId = masters.OrderByDescending(m => m.PracticeIn(key)).FirstOrDefault()?.EntityId;
            // A hall once the guild is four strong: a real building in the town, raised like any cottage.
            if (guild.Hall == null && members.Count >= 4 && state.Home is BlockPos3 home && lastTerrain != null)
            {
                var hall = CastlePlanner.Cottage(state.Village.Count, home, lastTerrain.GroundY, state.GateDirection, state.Knights.Count) with { Name = $"{guild.Name} hall" };
                state.Village.Add(hall);
                guild.Hall = hall.Name;
                D.Note($"The {guild.Name} will raise a hall of its own.");
            }
        }
    }

    private static string GuildName(string craft) => craft switch
    {
        "smith" => "Smiths' Guild", "foundry" or "bloomery" => "Founders' Guild", "clayform" or "kiln" => "Potters' Guild",
        "roast" or "meal" or "quern" => "Bakers' and Cooks' Guild", "barrel" => "Brewers' and Coopers' Guild", "charcoal" => "Colliers' Guild",
        "ship" => "Shipwrights' Guild", _ => $"Guild of the {char.ToUpper(craft[0]) + craft[1..]} craft"
    };

    /// <summary>Burgher families that have done the trading and carrying become merchant houses.</summary>
    private void UpdateMerchants(double now)
    {
        foreach (var fam in state.Knights.Values.Where(p => p.Estate == Estate.Burgher && p.Adult).GroupBy(p => p.Surname))
        {
            if (state.MerchantHouses.Any(m => m.Surname == fam.Key) || state.Houses.ContainsKey(fam.Key)) continue;
            int trade = fam.Sum(p => p.PracticeIn("trade"));
            if (trade < 12) continue;
            var head = fam.OrderByDescending(p => p.PracticeIn("trade")).First();
            state.MerchantHouses.Add(new MerchantHouse { Surname = fam.Key, HeadId = head.EntityId, FoundedDays = now });
            D.Note($"The {fam.Key} family has grown rich in the Order's trade: a merchant house of {state.Town?.Name}, headed by {head.Name}.");
        }
        foreach (var m in state.MerchantHouses)
            if (m.HeadId is not long h || !state.Knights.ContainsKey(h))
                m.HeadId = state.Knights.Values.Where(p => p.Surname == m.Surname && p.Adult && p.Estate == Estate.Burgher).OrderByDescending(p => p.PracticeIn("trade")).FirstOrDefault()?.EntityId;
    }

    private void TownPolitics(WorldSnapshot snap, Town t, List<KnightProfile> commoners)
    {
        double now = snap.TotalDays;
        var burghers = state.Knights.Values.Where(p => p.Estate == Estate.Burgher && p.Adult).ToList();
        bool ownCourt = t.Liberties.Contains("its own court");
        double grow = ownCourt ? 0.5 : 1;
        // Daily: hunger sours the town; time and full stores soothe it.
        t.Grievance = Math.Clamp(t.Grievance + (state.HungryDays > 0.5 ? 4 * grow : -1), 0, 100);

        // The mayor: chosen by the masters if the town has that liberty, else named by the Grand Master.
        if (t.MayorId is not long mid || !state.Knights.TryGetValue(mid, out var mayor) || mayor.Estate != Estate.Burgher)
        {
            if (t.MayorId is long old && state.Knights.TryGetValue(old, out var o) && o.Title?.StartsWith("Mayor") == true) o.Title = null;
            var pick = t.Liberties.Contains("elect its own mayor")
                ? burghers.OrderByDescending(p => (p.GuildRank == GuildRank.Master ? 20 : 0) + p.Renown + p.Bonds.Where(b => burghers.Any(x => x.EntityId == b.Key)).Sum(b => b.Value) / 50.0).FirstOrDefault()
                : burghers.OrderByDescending(p => state.GrandMasterId is long g ? p.BondWith(g) : 0).FirstOrDefault();
            t.MayorId = pick?.EntityId;
            if (pick != null)
            {
                pick.Title = $"Mayor of {t.Name}";
                D.Note($"{pick.Name} is {(t.Liberties.Contains("elect its own mayor") ? "chosen by the masters as" : "named by the Grand Master")} Mayor of {t.Name}.");
            }
        }

        // Petitions: one liberty at a time.
        if (burghers.Count > 0 && now - t.LastPetitionDays >= TownSettings.PetitionEveryDays && TownLiberties.FirstOrDefault(l => !t.Liberties.Contains(l)) is string ask)
        {
            t.LastPetitionDays = now;
            if (CouncilAgrees($"{t.Name}'s petition to {ask}", TownLean, now))
            {
                t.Liberties.Add(ask);
                t.Grievance = Math.Max(0, t.Grievance - 20);
                if (ask == "elect its own mayor") t.MayorId = null; // they choose again, themselves
                D.Note($"The council grants {t.Name} the liberty to {ask}.");
            }
            else
            {
                t.Grievance = Math.Min(100, t.Grievance + 15 * grow);
                D.Note($"{t.Name} petitions to {ask}. The council refuses, and the town grumbles.");
            }
        }

        // Too much: the town rises, burghers and the guildsmen with them.
        if (t.Grievance >= 80 && state.Bands.All(b => b.Kind != "rising") && HomeV is V3 home)
        {
            var risers = state.Knights.Values.Where(p => p.Adult && p.Office == Office.None && (p.Estate == Estate.Burgher || p.GuildCraft != null && p.Estate == Estate.Serf)).ToList();
            if (risers.Count < 3) return;
            var camp = home + new V3(rng.NextDouble() * 2 - 1, 0, rng.NextDouble() * 2 - 1).HorizontalNormalized() * 30;
            var band = new OutlawBand { Name = $"the commons of {t.Name}", Kind = "rising", Camp = camp, FormedDays = now, LastReckonDays = now, Town = true };
            state.Bands.Add(band);
            D.Note($"The bells of {t.Name} ring. {risers.Count} burghers and guildsmen take up arms against the Order.");
            Outlaw(risers, band, now, "Risen");
            t.Grievance = 50;
        }
    }

    /// <summary>A guild keeps its craft: its masters are first to the work, then journeymen, and outsiders last.</summary>
    private double GuildFactor(KnightProfile p, Job j)
    {
        if (!j.PracticeKey.StartsWith("craft:") || state.Guilds.Count == 0) return 1;
        string craft = j.PracticeKey[6..];
        if (state.Guilds.All(g => g.Craft != craft)) return 1;
        if (p.GuildCraft != craft) return 0.7;
        return p.GuildRank switch { GuildRank.Master => 1.4, GuildRank.Journeyman => 1.2, _ => 1.05 };
    }

    /// <summary>A town free of castle works: its burghers aren't set to the lord's building.</summary>
    private bool TownExempt(KnightProfile p, Job j) =>
        p.Estate == Estate.Burgher && state.Town?.Liberties.Contains("freedom from castle works") == true
        && (j.Label.StartsWith("Materials") || j.Label.StartsWith("Build") && !j.Label.Contains("Cottage") && !j.Label.Contains("hall"));

    /// <summary>Market day each week (morning) and the fair each year (all day): the town gathers in its square.</summary>
    private void PlanTown(WorldSnapshot snap, List<Job> jobs)
    {
        var t = state.Town;
        if (t == null || state.Village.Count == 0) return;
        int day = (int)Math.Floor(snap.TotalDays);
        bool fair = snap.DayOfYear == t.FairDayOfYear && snap.HourOfDay is >= 8 and < 18;
        bool market = day % 7 == t.MarketDay && snap.HourOfDay is >= 7 and < 11;
        if (!fair && !market) return;
        var cells = state.Village.SelectMany(h => h.Placements).Select(p => p.Pos.Center).ToList();
        var square = new V3(cells.Average(c => c.X), cells.Average(c => c.Y), cells.Average(c => c.Z));
        int people = state.Knights.Values.Count(p => p.Adult && p.Estate is Estate.Burgher or Estate.Serf);
        string what = fair ? $"the fair at {t.Name}" : $"market day in {t.Name}";
        jobs.Add(new Job { Label = fair ? $"Fair at {t.Name}" : $"Market day in {t.Name}", Priority = fair ? 3.4 : 2.9, Slots = Math.Max(2, fair ? people : people / 3), Where = square,
            PracticeKey = "trade", Affinity = tr => 0.6 + tr.Curiosity * 0.6,
            CanDo = k => state.Knights.TryGetValue(k.EntityId, out var p) && (p.Estate == Estate.Burgher || fair || p.Estate == Estate.Serf),
            Make = _ => new Order { Kind = OrderKind.MoveTo, Target = square + new V3(rng.NextDouble() * 6 - 3, 0, rng.NextDouble() * 6 - 3), Reason = what } });
    }
}

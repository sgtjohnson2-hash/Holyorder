using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Server;

namespace HolyOrder.Mod;

/// <summary>
/// One load governor for every faction mod on the server (Holy Order and its kingdoms, wyrmbond's ork clans, the
/// Mages Guild), so none of them assumes it has the whole CPU. There are no fixed caps on heads: instead each mod
/// asks how much headroom there is and does less (thinks less often far from players, searches and paths less,
/// grows more slowly) as it shrinks.
///
/// Published in sapi.ObjectCache, so the other mods need no DLL reference:
///   "holyorder.governor.factor" Func&lt;double&gt;          headroom 0..1 for the whole server (1 idle, 0 overloaded)
///   "holyorder.governor.report" Action&lt;string,double&gt; consumer name, milliseconds spent (summed per second)
///   "holyorder.governor.share"  Func&lt;string,double&gt;  a consumer's own headroom: the factor, lowered while it uses
///                                                     more than an even split of the budget among active consumers
/// Headroom is the lower of: main-thread lag (how late a 100 ms timer fires) and the reported ms against the budget.
/// </summary>
public sealed class Governor
{
    public const string FactorKey = "holyorder.governor.factor", ReportKey = "holyorder.governor.report", ShareKey = "holyorder.governor.share";

    private readonly object gate = new();
    private readonly Dictionary<string, double> spent = new(), rate = new(), lastActive = new();
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private double windowStart;
    private double factor = 1;

    public double BudgetMsPerSecond { get; set; } = 200;
    public double LagLowMs { get; set; } = 20;
    public double LagHighMs { get; set; } = 80;
    /// <summary>Smoothed lateness of the 100 ms timer, ms.</summary>
    public double LagMs { get; private set; }
    public double Factor { get { lock (gate) return factor; } }
    public double LagFactor => Math.Clamp(1 - (LagMs - LagLowMs) / Math.Max(1, LagHighMs - LagLowMs), 0, 1);
    public double BudgetFactor
    {
        get
        {
            lock (gate)
            {
                double total = rate.Values.Sum();
                return Math.Clamp(1 - (total - 0.6 * BudgetMsPerSecond) / Math.Max(1, 0.4 * BudgetMsPerSecond), 0, 1);
            }
        }
    }

    private double Now => clock.Elapsed.TotalSeconds;

    public void Install(ICoreServerAPI api)
    {
        api.ObjectCache[FactorKey] = (Func<double>)(() => Factor);
        api.ObjectCache[ReportKey] = (Action<string, double>)Report;
        api.ObjectCache[ShareKey] = (Func<string, double>)Share;
        api.Event.RegisterGameTickListener(Tick, 100);
    }

    public void Uninstall(ICoreServerAPI api)
    {
        api.ObjectCache.Remove(FactorKey);
        api.ObjectCache.Remove(ReportKey);
        api.ObjectCache.Remove(ShareKey);
    }

    public void Report(string consumer, double ms)
    {
        if (string.IsNullOrEmpty(consumer) || double.IsNaN(ms) || ms <= 0) return;
        lock (gate)
        {
            spent[consumer] = spent.GetValueOrDefault(consumer) + ms;
            lastActive[consumer] = Now;
        }
    }

    public double Share(string consumer)
    {
        lock (gate)
        {
            double now = Now;
            int active = Math.Max(1, lastActive.Count(kv => now - kv.Value < 5));
            double fair = BudgetMsPerSecond / active;
            double mine = rate.GetValueOrDefault(consumer);
            return mine <= fair ? factor : factor * Math.Clamp(fair / mine, 0, 1);
        }
    }

    /// <summary>Per consumer: smoothed ms per real second.</summary>
    public IReadOnlyDictionary<string, double> Rates { get { lock (gate) return new Dictionary<string, double>(rate); } }

    private void Tick(float dt)
    {
        // One long stall (vanilla's chunk-unload GC took 36 of 53 slow ticks in a test with nobody online) counts as
        // 250 ms at most: otherwise a single hiccup pinned the shared headroom at 0 for half a minute and throttled
        // every mod sharing it (Living Wild saw "headroom 0.00" through a whole run).
        double late = Math.Min(250, Math.Max(0, dt * 1000 - 100));
        LagMs = LagMs * 0.9 + late * 0.1;
        double now = Now;
        lock (gate)
        {
            if (now - windowStart >= 1)
            {
                double span = now - windowStart;
                foreach (var name in rate.Keys.Union(spent.Keys).ToList())
                    rate[name] = rate.GetValueOrDefault(name) * 0.6 + spent.GetValueOrDefault(name) / span * 0.4;
                spent.Clear();
                windowStart = now;
            }
            double total = rate.Values.Sum();
            double budget = Math.Clamp(1 - (total - 0.6 * BudgetMsPerSecond) / Math.Max(1, 0.4 * BudgetMsPerSecond), 0, 1);
            double target = Math.Min(LagFactor, budget);
            // Fall fast, recover slowly, so the factions don't all surge back at once.
            factor = target < factor ? target : factor + (target - factor) * 0.1;
        }
    }
}

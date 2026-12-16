using System.Collections.Generic;
using System.Linq;
using HolyOrder.Core.Strategy;

namespace HolyOrder.Mod;

/// <summary>
/// Cross-mod fixes for the full server mod set, applied to the saved config every start. Idempotent (no migration counter,
/// so it can't clash with the version counters other branches bump): it only adds what is missing.
/// </summary>
public static class ModCompat
{
    /// <summary>Old modid -> the modid the server actually runs. Smoke and Powder's 1.22 port is "riflemod122".</summary>
    static readonly (string from, string to)[] Renamed = { ("riflemod:", "riflemod122:") };

    public static void ApplyToConfig(HolyOrderConfig cfg)
    {
        if (cfg.Firearms != null)
        {
            var have = cfg.Firearms.Select(f => f.Gun).ToHashSet();
            var defaults = new HolyOrderConfig().Firearms;
            // Saved files may predate a gun entirely (testkit 12-15: no riflemod entries at all): take the defaults' new modid entries.
            foreach (var d in defaults) if (Renamed.Any(r => d.Gun.StartsWith(r.to)) && !have.Contains(d.Gun)) cfg.Firearms.Add(d);
        }
        cfg.FirearmPatterns = Twin(cfg.FirearmPatterns);
        var eq = cfg.Equipment;
        if (eq == null) return;
        foreach (var slot in eq.Preferences.Keys.ToList()) eq.Preferences[slot] = Twin(eq.Preferences[slot]);
        foreach (var kv in eq.AmmoFor.ToList())
            foreach (var (from, to) in Renamed)
                if (kv.Key.StartsWith(from) && !eq.AmmoFor.ContainsKey(to + kv.Key[from.Length..]))
                    eq.AmmoFor[to + kv.Key[from.Length..]] = kv.Value.StartsWith(from) ? to + kv.Value[from.Length..] : kv.Value;
    }

    /// <summary>Each old-modid pattern gets its renamed twin right after it (order is preference order).</summary>
    static List<string> Twin(List<string> list)
    {
        if (list == null) return null;
        var outp = new List<string>();
        foreach (var p in list)
        {
            if (!outp.Contains(p)) outp.Add(p);
            foreach (var (from, to) in Renamed)
                if (p.StartsWith(from)) { var t = to + p[from.Length..]; if (!list.Contains(t) && !outp.Contains(t)) outp.Add(t); }
        }
        return outp;
    }
}

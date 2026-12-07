using System;
using System.Threading;
using Vintagestory.API.Common;

namespace HolyOrder.Mod;

/// <summary>
/// Hang finder. The mod marks what it is doing on the game thread; a background thread logs the mark if the
/// game thread stays in the same mod step for more than a few seconds (an infinite loop shows up as one line
/// naming the step, instead of a silent frozen server).
/// </summary>
public static class Watchdog
{
    private static volatile string phase;
    private static long since;
    private static Timer timer;
    private static string reported;

    public static void Start(ILogger log)
    {
        timer?.Dispose();
        timer = new Timer(_ =>
        {
            var p = phase;
            if (p == null) { reported = null; return; }
            double secs = (Environment.TickCount64 - Interlocked.Read(ref since)) / 1000.0;
            if (secs > 5 && reported != p)
            {
                reported = p;
                log.Error("[HolyOrder] Game thread stuck for {0:0}s in: {1}", secs, p);
            }
        }, null, 2000, 2000);
    }

    public static void Enter(string what) { Interlocked.Exchange(ref since, Environment.TickCount64); phase = what; }
    public static void Exit() => phase = null;
}

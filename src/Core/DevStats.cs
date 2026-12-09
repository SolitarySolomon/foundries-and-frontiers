using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Counters for the things this mod intends to drive toward zero.
    ///
    /// The design calls for villagers that walk rather than teleport, and builds that
    /// finish rather than stall. Neither is verifiable by watching, so they need a number
    /// that trends. Instrumented from the first day rather than bolted on once something
    /// already feels wrong.
    /// </summary>
    public static class DevStats
    {
        private static readonly Dictionary<string, long> counters = new Dictionary<string, long>();
        private static DateTime since = DateTime.UtcNow;

        // Names are declared here rather than passed as loose strings, so a typo
        // can't silently create a second counter that nobody ever reads.
        public const string RecoveryTeleports = "path.recovery_teleports";
        public const string PathsFailed = "path.failed";
        public const string PathsFound = "path.found";
        public const string TasksStarted = "ai.tasks_started";
        public const string BuildsStalled = "build.stalled_no_materials";
        public const string DepositsMade = "work.deposits";
        public const string VillagersSpawned = "village.villagers_spawned";
        public const string VillagersDied = "village.villagers_died";

        public static void Bump(string counter, long by = 1)
        {
            lock (counters)
            {
                counters.TryGetValue(counter, out long current);
                counters[counter] = current + by;
            }
        }

        public static long Get(string counter)
        {
            lock (counters)
            {
                counters.TryGetValue(counter, out long current);
                return current;
            }
        }

        public static void Reset()
        {
            lock (counters) { counters.Clear(); }
            ResetTiming();
            since = DateTime.UtcNow;
        }

        /// <summary>Zeroes the timers only, leaving the counters alone.</summary>
        public static void ResetTiming()
        {
            lock (timers)
            {
                foreach (PerfTimer t in timers.Values) t.Clear();
            }
            timingSince = DateTime.UtcNow;
        }

        // --- timing ------------------------------------------------------------------
        //
        // Wall time spent in each of the mod's systems, so the cost of a village can be
        // read in game instead of guessed at. Every site asks for its timer once, when it
        // is built or first used, and keeps the object: the per-call cost is two reads of
        // the high resolution clock and four field writes, with no lookup, no lock and no
        // allocation. Nothing at all when Performance.MeasureTiming is off.

        private static readonly Dictionary<string, PerfTimer> timers = new Dictionary<string, PerfTimer>();
        private static DateTime timingSince = DateTime.UtcNow;

        /// <summary>Whether timers record. Set from config at load and on reload.</summary>
        public static bool TimingOn = true;

        // The system-level timers. Declared after the dictionary on purpose: static
        // fields initialise in the order they are written. AI tasks get theirs by class,
        // from FFTaskBase.
        public static readonly PerfTimer PathSearch = Timer("path.search");
        public static readonly PerfTimer DayCheck = Timer("day.check_every_5s");
        public static readonly PerfTimer DaySimulate = Timer("day.simulate");
        public static readonly PerfTimer WorkScan = Timer("scan.work_targets");
        public static readonly PerfTimer FacilityScan = Timer("scan.facilities");
        public static readonly PerfTimer ClaimPlot = Timer("scan.plot_claim_and_siting");
        public static readonly PerfTimer Save = Timer("save.registry");
        public static readonly PerfTimer BuildSettle = Timer("build.settle_falling");
        public static readonly PerfTimer Warmth = Timer("villager.warmth");

        /// <summary>The timer of this name, made on first ask. Call once and keep it.</summary>
        public static PerfTimer Timer(string name)
        {
            lock (timers)
            {
                if (!timers.TryGetValue(name, out PerfTimer t))
                {
                    t = new PerfTimer(name);
                    timers[name] = t;
                }
                return t;
            }
        }

        /// <summary>
        /// The timing table: calls, share of wall time, average and worst single call,
        /// most expensive first.
        /// </summary>
        public static string TimingReport()
        {
            if (!TimingOn) return "Timing is off (Performance.MeasureTiming in the config).";

            double seconds = Math.Max(1.0, (DateTime.UtcNow - timingSince).TotalSeconds);
            var rows = new List<PerfTimer>();
            lock (timers)
            {
                foreach (PerfTimer t in timers.Values) if (t.Calls > 0) rows.Add(t);
            }
            if (rows.Count == 0) return "No timings recorded yet.";

            rows.Sort((a, b) => b.Ticks.CompareTo(a.Ticks));

            var sb = new StringBuilder();
            sb.AppendLine("Timings over " + (int)seconds + " s. ms/s is milliseconds of server time per real");
            sb.AppendLine("second: the server has 1000 to spend, about 33 per tick.");
            sb.AppendLine("  " + "system".PadRight(36) + "calls".PadLeft(9) + "ms/s".PadLeft(9)
                          + "avg us".PadLeft(10) + "max ms".PadLeft(9));

            double total = 0;
            foreach (PerfTimer t in rows)
            {
                double ms = t.Ticks * 1000.0 / Stopwatch.Frequency;
                double maxMs = t.MaxTicks * 1000.0 / Stopwatch.Frequency;
                double avgUs = ms * 1000.0 / t.Calls;
                total += ms;
                sb.AppendLine("  " + t.Name.PadRight(36) + t.Calls.ToString().PadLeft(9)
                              + (ms / seconds).ToString("0.000").PadLeft(9)
                              + avgUs.ToString("0.0").PadLeft(10)
                              + maxMs.ToString("0.00").PadLeft(9));
            }

            // Plot siting can run inside a work task's think, and a work scan inside a
            // work task's tick, so the rows overlap and the sum is an upper bound.
            sb.Append("  " + "total (upper bound, rows overlap)".PadRight(45)
                      + (total / seconds).ToString("0.000").PadLeft(9));
            return sb.ToString();
        }

        public static string Report()
        {
            lock (counters)
            {
                if (counters.Count == 0) return "No counters recorded yet.";

                var sb = new StringBuilder();
                sb.AppendLine("Counters (since " + since.ToString("HH:mm:ss") + " UTC, "
                              + (int)(DateTime.UtcNow - since).TotalMinutes + " min):");

                var keys = new List<string>(counters.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (string k in keys)
                {
                    sb.AppendLine("  " + k.PadRight(34) + counters[k]);
                }

                // The ratio that actually matters: how often pathfinding gives up.
                long found = Get(PathsFound), failed = Get(PathsFailed);
                if (found + failed > 0)
                {
                    float rate = 100f * failed / (found + failed);
                    sb.AppendLine("  path failure rate               " + rate.ToString("0.0") + "%");
                }
                return sb.ToString().TrimEnd();
            }
        }
    }

    /// <summary>
    /// Accumulated wall time for one system. Main thread only, like everything it times.
    /// </summary>
    public sealed class PerfTimer
    {
        public readonly string Name;
        public long Calls;
        public long Ticks;
        public long MaxTicks;

        internal PerfTimer(string name) { Name = name; }

        /// <summary>The start stamp to hand back to End, or zero when timing is off.</summary>
        public long Begin() => DevStats.TimingOn ? Stopwatch.GetTimestamp() : 0;

        public void End(long started)
        {
            if (started == 0) return;
            long took = Stopwatch.GetTimestamp() - started;
            Calls++;
            Ticks += took;
            if (took > MaxTicks) MaxTicks = took;
        }

        internal void Clear() { Calls = 0; Ticks = 0; MaxTicks = 0; }
    }
}

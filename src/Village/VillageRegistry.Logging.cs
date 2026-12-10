using System;
using System.Collections.Generic;
using System.Text;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// What the registry writes to the mod's log file (FFLog) on its own account: one
    /// summary line per village per simulated day, and the heartbeat, a status line for
    /// every loaded village and villager every few real minutes, so a world left running
    /// leaves a record of what everyone was doing without anybody watching.
    /// </summary>
    public partial class VillageRegistry
    {
        private bool heartbeatHooked;

        private void HookLogging()
        {
            if (heartbeatHooked) return;
            FFLog.Heartbeat += OnHeartbeat;
            heartbeatHooked = true;
        }

        public override void Dispose()
        {
            // The event is static and outlives this world; a registry from the last world
            // must not keep answering it.
            if (heartbeatHooked) FFLog.Heartbeat -= OnHeartbeat;
            heartbeatHooked = false;
            base.Dispose();
        }

        /// <summary>The day's line in the village's day log: what it ate, holds and is doing.</summary>
        private void LogDaySummary(Village v, float eaten, float needed, bool observed, bool forced)
        {
            // The clock moves LastSimulatedDay on before it simulates, so the day that
            // closed is the one before; a forced day is an extra one and has no number.
            var sb = new StringBuilder();
            if (forced) sb.Append("An extra day forced by command closed");
            else sb.Append("Day ").Append((int)v.LastSimulatedDay - 1).Append(" closed").Append(observed ? "" : " (not watched)");
            sb
              .Append(": tier ").Append(v.Tier).Append(" for ").Append(v.DaysAtCurrentTier).Append(" day(s), ")
              .Append(v.MemberIds.Count).Append(" people (").Append(LoadedMembers(v.Id).Count).Append(" loaded)");
            if (!forced) sb.Append(", ate ").Append(eaten.ToString("0.#")).Append(" of ").Append(needed.ToString("0.#")).Append(" food");
            sb.Append(". Stores: ").Append(Stores(v));
            sb.Append(". ").Append(Sites(v));
            sb.Append(". Plots: ").Append(v.Plots.Count);
            // A day nobody watched (caught up after a load) is Verbose, so a week away is
            // not a week of lines pushing the real events out of the day log.
            if (observed || forced) FFLog.Village(v, FFLog.Cat.Day, "{0}: {1}", v.Name, sb.ToString());
            else FFLog.VillageVerbose(v, FFLog.Cat.Day, "{0}: {1}", v.Name, sb.ToString());
        }

        private static string Stores(Village v)
        {
            var parts = new List<string>();
            foreach (EnumVillageResource r in Enum.GetValues(typeof(EnumVillageResource)))
            {
                float have = v.Ledger.Get(r);
                if (have > 0.05f) parts.Add(r.ToString().ToLowerInvariant() + " " + have.ToString("0.#"));
            }
            return parts.Count == 0 ? "empty" : string.Join(", ", parts);
        }

        private static string Sites(Village v)
        {
            int done = 0;
            var open = new List<string>();
            foreach (var s in v.BuildSites)
            {
                if (s.State == EnumBuildState.Done) done++;
                else if (s.State != EnumBuildState.Abandoned)
                {
                    open.Add(s.PlanCode + " " + s.State.ToString().ToLowerInvariant()
                             + (string.IsNullOrEmpty(s.Holdup) ? "" : " (" + s.Holdup + ")"));
                }
            }
            return done + " building(s) standing" + (open.Count == 0 ? ", nothing going up" : "; going up: " + string.Join("; ", open));
        }

        /// <summary>Every loaded village and villager, one line each.</summary>
        private void OnHeartbeat()
        {
            if (sapi == null) return;

            // The timing table and the counters, so a slow world can be read from the file
            // without anybody typing /ff debug perf at the right moment.
            if (FFLog.On(FFLog.Cat.Perf))
            {
                FFLog.Info(FFLog.Cat.Perf, "{0}\n{1}", DevStats.TimingReport(), DevStats.Report());
            }

            if (!FFLog.On(FFLog.Cat.Heartbeat)) return;
            int shown = 0;
            foreach (Village v in All)
            {
                if (!IsLoaded(v)) continue;
                shown++;
                int audits = FFLog.AuditOpenCount(v);
                FFLog.Info(FFLog.Cat.Heartbeat, "{0} (#{1}, {2}, tier {3}): {4} people, stores {5}. {6}.{7}",
                    v.Name, v.Id, v.CultureCode, v.Tier, v.MemberIds.Count, Stores(v), Sites(v),
                    audits > 0 ? " " + audits + " AUDIT problem(s) open." : "");
                foreach (FFVillager m in LoadedMembers(v.Id))
                {
                    BlockPos p = m.Pos.AsBlockPos;
                    FFLog.Info(FFLog.Cat.Heartbeat, "  {0}{1} at {2},{3},{4}{5}: {6}",
                        m.LogName, m.IsChild ? " (child)" : "", p.X, p.Y, p.Z,
                        v.Contains(p) ? "" : " OUTSIDE the claim", m.DebugState());
                }
            }
            if (shown == 0) FFLog.Info(FFLog.Cat.Heartbeat, "No village loaded ({0} in the world).", byId.Count);
        }
    }
}

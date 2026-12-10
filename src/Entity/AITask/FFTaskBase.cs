using System;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Base class for every Foundries and Frontiers AI task.
    ///
    /// Exists mainly to make the expensive parts cheap by default. A village is dozens of
    /// entities each running several tasks, and `ShouldExecute` is called constantly - so
    /// the cost of *deciding not to act* dominates everything else. Three defences, all
    /// applied before a subclass is consulted:
    ///
    ///  1. **Staggered thinking.** Each villager evaluates on its own offset derived from
    ///     its entity id, so thirty villagers never all run their checks on the same tick.
    ///  2. **Think interval.** Subclasses declare how often they *need* to be asked. Most
    ///     village work is fine being reconsidered once a second, not sixty times.
    ///  3. **Distance culling.** Work nobody can see runs at a fraction of the rate, or
    ///     not at all, depending on the task.
    ///
    /// Subclasses override ShouldRun / OnStart / OnTick / OnStop rather than the engine's
    /// methods directly, so none of the above can be forgotten by accident.
    /// </summary>
    public abstract class FFTaskBase : AiTaskBase
    {
        /// <summary>How often this task wants its ShouldRun asked, in seconds.</summary>
        protected virtual float ThinkIntervalSec => 1.0f;

        /// <summary>
        /// Beyond this distance from the nearest player, the task is throttled hard.
        /// Negative means "always think", for work that must continue unobserved.
        /// </summary>
        protected virtual float ObservedRangeBlocks => FFConfig.Current.Performance.ObservedRangeBlocks;

        /// <summary>Multiplier applied to the think interval when nobody is watching.</summary>
        protected virtual float UnobservedThrottle => FFConfig.Current.Performance.UnobservedThrottle;

        protected FFVillager Villager => entity as FFVillager;

        /// <summary>
        /// Nobody to give a job to: a child, or somebody on their way out. Every job and
        /// the tool fetch ask this first.
        /// </summary>
        protected bool NotAWorker => Villager == null || Villager.IsChild || Villager.IsLeaving || Villager.CaravanId != 0;

        /// <summary>
        /// How fast this village works today: slower while it is hungry, as a share of
        /// normal. Divides the time a piece of work takes.
        /// </summary>
        protected static float WorkPace(Village village)
        {
            if (village == null || !village.IsHungry) return 1f;
            return GameMath.Clamp(FFConfig.Current.Population.HungryWorkRate, 0.1f, 1f);
        }

        /// <summary>
        /// The village's pace times this villager's aptitude for the trade they are doing
        /// (D6): a smith sent to the fields in a famine is slow there. Never below a tenth,
        /// so a work time divided by it stays finite.
        /// </summary>
        protected float MyPace(Village village)
            => Math.Max(0.1f, WorkPace(village) * (Villager?.Aptitude ?? 1f) * (Villager?.WoundPace ?? 1f) * (Villager?.ColdPace ?? 1f));

        private VillageRegistry registryCache;

        /// <summary>
        /// The village registry, looked up once per task instead of on every access. Null
        /// on the client, as the lookups it replaces were.
        /// </summary>
        protected VillageRegistry CachedRegistry
            => ModSystemCache.Get(entity.Api as ICoreServerAPI, ref registryCache);

        private SystemTemporalStability stabilityCache;
        private BlockPos phasePos;

        /// <summary>
        /// VillageSchedule.PhaseFor(entity.Api, entity.Pos.AsBlockPos), without its two
        /// costs: the stability system is kept in a field rather than looked up per call,
        /// and the position is one reused BlockPos filled exactly as AsBlockPos fills a
        /// new one. The sleep task asks this on every tick all night.
        /// </summary>
        protected EnumDayPhase CurrentPhase()
        {
            EntityPos p = entity.Pos;
            phasePos ??= new BlockPos(0, 0, 0, 0);
            phasePos.Set((int)p.X, (int)p.Y, (int)p.Z);
            phasePos.dimension = p.Dimension;
            EnumDayPhase phase = VillageSchedule.PhaseFor(entity.Api, phasePos, ref stabilityCache);
            // A child is filed under some trade but keeps a child's hours.
            return Villager == null || Villager.IsChild ? phase : VillageSchedule.ForTrade(phase, Villager.Trade);
        }

        private double lastThoughtAt = double.NegativeInfinity;
        private readonly float stagger;

        protected FFTaskBase(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig)
        {
            // Deterministic per entity, so a villager keeps the same phase across reloads
            // and the load stays evenly spread rather than re-clumping.
            stagger = (entity.EntityId % 97) / 97f;

            // One lookup per task per villager, here, so the hot path only ever touches
            // the timer objects themselves.
            string name = "ai." + GetType().Name.Replace("AiTaskVillager", "").ToLowerInvariant();
            thinkTimer = DevStats.Timer(name + ".think");
            startTimer = DevStats.Timer(name + ".start");
            tickTimer = DevStats.Timer(name + ".tick");

            baseConfig(taskConfig);
        }

        private readonly PerfTimer thinkTimer;
        private readonly PerfTimer startTimer;
        private readonly PerfTimer tickTimer;

        private void baseConfig(JsonObject cfg)
        {
            // Nothing yet - here so subclasses have one obvious place to add shared config.
        }

        public sealed override bool ShouldExecute()
        {
            if (entity?.World?.Side != EnumAppSide.Server) return false;
            if (!entity.Alive) return false;

            float interval = ThinkIntervalSec * FFConfig.Current.Performance.ThinkIntervalMultiplier;
            bool culled = ObservedRangeBlocks > 0;

            // **The clock before the player search, never after.** The engine asks every
            // task that could take its slot on every tick, about thirty times a second,
            // and all but one of those asks end at the interval check below. Asking
            // NearestPlayer first meant a scan of every connected player, and a Vec3d,
            // per culled task per villager per tick, for an answer that was then thrown
            // away. The throttle only ever multiplies the interval, so a call that is
            // too early for the shortest interval it could have is too early for any of
            // them, and leaving now gives exactly the answer the full check would. The
            // Math.Min covers a config that sets the throttle below one, where it would
            // shorten the interval instead; NaN or a negative falls through to the old
            // path untouched. Not on the first call, which has to back-date the clock
            // with the full interval.
            if (culled && !double.IsNegativeInfinity(lastThoughtAt))
            {
                double early = entity.World.ElapsedMilliseconds / 1000.0;
                if (early - lastThoughtAt < interval * Math.Min(1f, UnobservedThrottle)) return false;
            }

            if (culled && !IsObserved())
            {
                interval *= UnobservedThrottle;
            }

            // Real elapsed time, not a count of calls.
            //
            // The engine only asks a task whether it wants to run when it could actually
            // win the slot, so counting calls measured a task's interval in *eligible*
            // ticks. A low priority task froze completely while something else held the
            // slot, then had to wait its full interval again from the moment the slot
            // freed, by which point a higher priority task with a shorter interval had
            // already taken it. The tether lost that race every time.
            double now = entity.World.ElapsedMilliseconds / 1000.0;

            // First time through, back-date the clock by the villager's own offset so
            // thirty of them do not all think on the same tick for the rest of the save.
            if (double.IsNegativeInfinity(lastThoughtAt)) lastThoughtAt = now - stagger * interval;

            if (now - lastThoughtAt < interval) return false;
            lastThoughtAt = now;

            // Not counted here. ShouldExecute is a bid: the engine can still refuse it
            // (an OnShouldExecuteTask veto) and, with the list out of priority order, a
            // task could start and be cancelled the same tick. StartExecute is the start.
            if (now < brokenUntil) return false;
            long t0 = thinkTimer.Begin();
            try { return ShouldRun(); }
            catch (Exception e) { Broken(e, "deciding whether to start"); return false; }
            finally { thinkTimer.End(t0); }
        }

        // --- test build: errors and loops (Logging) ------------------------------------

        /// <summary>Real seconds until this task may be offered again after it threw.</summary>
        private double brokenUntil;
        private bool failedThisRun;

        /// <summary>
        /// An exception in one of this task's own methods: written with who, which task,
        /// where, and the stack, and the task rested for a minute so one bad state is not
        /// thousands of identical errors. The engine would otherwise log it bare, or not at all.
        /// </summary>
        private sealed class ErrorSeen { public double WrittenAt; public int Since; }

        /// <summary>
        /// Errors by task, exception and top stack frame, across every villager: one bug hits
        /// all thirty, and thirty stacks a minute would bury it. The first is written in full;
        /// after that a count every five minutes. Main thread only, like the AI.
        /// </summary>
        private static readonly System.Collections.Generic.Dictionary<string, ErrorSeen> errorsSeen = new System.Collections.Generic.Dictionary<string, ErrorSeen>();

        private void Broken(Exception e, string doing)
        {
            double now = entity.World.ElapsedMilliseconds / 1000.0;
            brokenUntil = now + 60;
            failedThisRun = true;
            // A walk left set would hold the villager for its give-up time with nothing walking it.
            if (this is AiTaskVillagerGoto) { try { Villager?.OnGotoFailed("the walking task threw"); } catch (Exception) { } }
            string top = (e.StackTrace ?? "").Split('\n')[0].Trim();
            string ek = GetType().Name + "|" + e.GetType().Name + "|" + top;
            if (errorsSeen.TryGetValue(ek, out ErrorSeen seen))
            {
                seen.Since++;
                if (now - seen.WrittenAt < 300 && now >= seen.WrittenAt) return;
                FFLog.Warn(FFLog.Cat.Ai, "ERROR again in {0} while {1}: {2}: {3}, {4} more time(s) in the last {5:0} s across all villagers, latest {6} (village #{7}).",
                    GetType().Name, doing, e.GetType().Name, e.Message, seen.Since, now - seen.WrittenAt,
                    Villager?.LogName ?? "#" + entity.EntityId, Villager?.VillageId ?? 0);
                seen.WrittenAt = now;
                seen.Since = 0;
                return;
            }
            errorsSeen[ek] = new ErrorSeen { WrittenAt = now };
            BlockPos p = entity.Pos.AsBlockPos;
            string stack = e.StackTrace ?? "";
            string[] lines = stack.Split('\n');
            if (lines.Length > 14) stack = string.Join("\n", lines, 0, 14) + "\n   ...";
            FFLog.Warn(FFLog.Cat.Ai, "ERROR in {0} while {1}, for {2} at {3},{4},{5} (village #{6}, trade {7}): {8}: {9}\n{10}",
                GetType().Name, doing, Villager?.LogName ?? "#" + entity.EntityId, p.X, p.Y, p.Z,
                Villager?.VillageId ?? 0, Villager?.Trade.ToString() ?? "?", e.GetType().Name, e.Message, stack);
        }

        private readonly System.Collections.Generic.Queue<double> shortRuns = new System.Collections.Generic.Queue<double>();
        private double loopReportedAt = double.NegativeInfinity;

        /// <summary>
        /// Bug class 2, caught as it happens: a task that keeps starting and ending in seconds.
        /// Logging.LoopRuns short runs (under Logging.LoopShortSeconds) inside
        /// Logging.LoopWindowSeconds is written once, as a warning starting LOOP, and not
        /// again for half an hour for this villager and task.
        /// </summary>
        /// <summary>
        /// False for tasks that are short and frequent by design (walking one leg, reacting in
        /// a fight), which would otherwise be written as loops all day.
        /// </summary>
        protected virtual bool CountsForLoops => true;

        private void WatchForLoop(double secs, bool cancelled)
        {
            var cfg = FFConfig.Current.Logging;
            if (cfg.LoopRuns <= 0 || !cfg.TestBuild || !CountsForLoops) return;
            // Pulled off by something more urgent is the AI manager working, not a loop: only
            // a task that ends itself almost as soon as it starts, again and again, is one.
            if (cancelled) return;
            double now = entity.World.ElapsedMilliseconds / 1000.0;
            if (secs >= cfg.LoopShortSeconds) { shortRuns.Clear(); return; }
            shortRuns.Enqueue(now);
            while (shortRuns.Count > 0 && now - shortRuns.Peek() > cfg.LoopWindowSeconds) shortRuns.Dequeue();
            if (shortRuns.Count < cfg.LoopRuns || now - loopReportedAt < 1800) return;
            loopReportedAt = now;
            BlockPos p = entity.Pos.AsBlockPos;
            string label;
            try { label = DebugLabel(); } catch (Exception) { label = "?"; }
            FFLog.Warn(FFLog.Cat.Ai, "LOOP: {0} ({1}, village #{2}) started {3} {4} times in {5:0} s, each over in under {6:0} s; last {7}, at {8},{9},{10}, label '{11}', last goto result {12}.",
                Villager?.LogName ?? "#" + entity.EntityId, Villager?.Trade.ToString() ?? "?", Villager?.VillageId ?? 0,
                GetType().Name.Replace("AiTaskVillager", "").ToLowerInvariant(), shortRuns.Count, cfg.LoopWindowSeconds,
                cfg.LoopShortSeconds, cancelled ? "pulled off" : "finished", p.X, p.Y, p.Z, label, Villager?.LastGotoResult ?? "none");
        }

        /// <summary>Cheap check for whether any player is close enough for this to matter.</summary>
        protected bool IsObserved()
        {
            IPlayer plr = entity.World.NearestPlayer(entity.Pos.X, entity.Pos.Y, entity.Pos.Z);
            if (plr?.Entity == null) return false;

            // The same sum EntityPos.SquareDistanceTo(Vec3d) does, written out so it does
            // not need entity.Pos.XYZ, which allocates a Vec3d every call.
            EntityPos a = plr.Entity.Pos, b = entity.Pos;
            double dx = a.X - b.X, dy = a.InternalY - b.InternalY, dz = a.Z - b.Z;
            return dx * dx + dy * dy + dz * dz
                   <= ObservedRangeBlocks * ObservedRangeBlocks;
        }

        public sealed override void StartExecute()
        {
            DevStats.Bump(DevStats.TasksStarted);
            startedAtMs = entity.World.ElapsedMilliseconds;
            failedThisRun = false;
            base.StartExecute();
            long t0 = startTimer.Begin();
            try { OnStart(); }
            catch (Exception e) { Broken(e, "starting"); }
            finally { startTimer.End(t0); }
        }

        /// <summary>
        /// A task giving up on getting somewhere, as distinct from the pathfinder failing
        /// to find a way. Both used to go into path.failed, so its failure rate mixed one
        /// refused search with a two minute walk that ended in a give-up.
        /// </summary>
        protected const string StatGaveUpWalking = "task.gave_up_walking";

        public sealed override bool ContinueExecute(float dt)
        {
            if (failedThisRun) return false;
            long t0 = tickTimer.Begin();
            try { return OnTick(dt); }
            catch (Exception e) { Broken(e, "working"); return false; }
            finally { tickTimer.End(t0); }
        }

        private long startedAtMs;

        public sealed override void FinishExecute(bool cancelled)
        {
            // Every start and stop, at Verbose. A task that starts and stops every second
            // (bug class 2) shows as one line and a repeat count, which is the point.
            if (FFLog.On(FFLog.Cat.Ai, FFLog.Level.Verbose))
            {
                // Durations in buckets, not to the tenth: identical lines are what the
                // repeat counter collapses, and a loop's runs differ by milliseconds.
                double secs = (entity.World.ElapsedMilliseconds - startedAtMs) / 1000.0;
                string took = secs < 2 ? "under 2s" : secs < 10 ? "under 10s" : secs < 60 ? "under a minute" : (int)(secs / 60) + " min";
                FFLog.Verbose(FFLog.Cat.Ai, "{0} {1} {2} after {3}.",
                    Villager?.LogName ?? "#" + entity.EntityId, cancelled ? "was pulled off" : "finished",
                    GetType().Name.Replace("AiTaskVillager", "").ToLowerInvariant(), took);
            }
            // A run that threw did not finish: tasks that book a completion on !cancelled must not book this one.
            try { OnStop(cancelled || failedThisRun); }
            catch (Exception e) { Broken(e, "stopping"); }
            try { WatchForLoop((entity.World.ElapsedMilliseconds - startedAtMs) / 1000.0, cancelled); }
            catch (Exception) { }
            base.FinishExecute(cancelled);
        }

        // --- what subclasses actually implement -------------------------------------

        /// <summary>Should this task start now? Called at most once per think interval.</summary>
        protected abstract bool ShouldRun();

        protected virtual void OnStart() { }

        /// <summary>Return false to end the task.</summary>
        protected virtual bool OnTick(float dt) => false;

        protected virtual void OnStop(bool cancelled) { }

        /// <summary>One short line for the debug overlay.</summary>
        public virtual string DebugLabel() => GetType().Name.Replace("AiTaskFF", "").ToLowerInvariant();
    }
}

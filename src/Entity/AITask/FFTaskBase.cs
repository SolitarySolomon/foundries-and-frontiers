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
            long t0 = thinkTimer.Begin();
            try { return ShouldRun(); }
            finally { thinkTimer.End(t0); }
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
            base.StartExecute();
            long t0 = startTimer.Begin();
            try { OnStart(); }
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
            long t0 = tickTimer.Begin();
            try { return OnTick(dt); }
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
            OnStop(cancelled);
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

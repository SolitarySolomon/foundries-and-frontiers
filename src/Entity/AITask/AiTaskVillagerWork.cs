using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The shape every producing job has: find something to work on, walk to it, work at
    /// it for a while, carry what comes off it, and take that home.
    ///
    /// Every job in the mod is that loop with three questions answered differently: what
    /// counts as a target, what happens when you get there, and what to do afterwards. So
    /// this class owns the loop and the subclasses answer the questions. The alternative,
    /// which is four jobs each with their own travel and hauling code, is four places for
    /// the same bug to live.
    ///
    /// The loop is a small state machine rather than a chain of nested callbacks because
    /// it has to survive being interrupted at any point. A villager can be attacked, sent
    /// to bed, or dragged home by the tether in the middle of any state, and when the job
    /// starts again it has to pick up somewhere sensible rather than from the beginning.
    ///
    /// Two rules it inherits from the rest of the mod, both learned the hard way:
    ///  - Walking belongs to ffgoto. This task asks for a journey and then leaves it
    ///    alone. It never cancels a walk on being stopped, only when its own job is done.
    ///  - Report outcome, not intent. Every failure path counts something or logs
    ///    something, so a job that quietly does nothing shows up as a number rather than
    ///    as a villager standing in a field.
    /// </summary>
    public abstract class AiTaskVillagerWork : FFTaskBase
    {
        protected enum EnumWorkStep
        {
            /// <summary>Looking for something in the plot worth doing.</summary>
            Choosing = 0,

            /// <summary>Walking to it.</summary>
            Travelling = 1,

            /// <summary>Standing at it, working.</summary>
            Working = 2,

            /// <summary>Walking to the storehouse with full hands.</summary>
            Hauling = 3
        }

        /// <summary>Which trade does this job. Anyone else is not asked.</summary>
        protected abstract EnumTrade Trade { get; }

        /// <summary>
        /// Whether a villager of this trade may run this job right now. Their own trade,
        /// by default. The forager overrides it to take in workers whose own job cannot
        /// run, so a quarrier with no pickaxe gathers loose stone instead of standing still.
        /// </summary>
        protected virtual bool ServesTrade(EnumTrade trade) => trade == Trade;

        /// <summary>Which kind of plot this job needs. The village sites one if it can.</summary>
        protected abstract EnumPlotKind PlotKind { get; }

        /// <summary>
        /// Whether this job works a plot at all.
        ///
        /// Most do: a lumberjack without a woodlot should be idle, not loose in the
        /// forest. The trickle jobs are the exception. A forager picking berries is
        /// working the whole claim by definition, and giving them a rectangle to stand in
        /// would turn the one job that keeps a badly sited village alive into another
        /// thing that needs ground the village has not got.
        /// </summary>
        protected virtual bool NeedsPlot => true;

        /// <summary>
        /// Whether this block is worth working on. Called for candidates inside the plot,
        /// so it does not need to check bounds, only substance.
        /// </summary>
        protected abstract bool IsTarget(Block block, BlockPos pos);

        /// <summary>
        /// Do the work on one block. Return true if something actually happened, which is
        /// what decides whether the plot gets credited with a day's use.
        ///
        /// Whatever comes off it should go into the villager's hands via Harvest, not
        /// straight into the ledger, because a village should only own what somebody
        /// carried home.
        /// </summary>
        protected abstract bool Work(BlockPos pos);

        /// <summary>Optional: put something back, once the block has been worked.</summary>
        protected virtual void AfterWork(BlockPos pos) { }

        /// <summary>
        /// Whether this job has unfinished business at a position whose block no longer
        /// looks like a target.
        ///
        /// Almost every job says no: the block is gone, so the work is done. The
        /// exception is work that takes down more than the block it started on.
        /// </summary>
        protected virtual bool StillBusyAt(BlockPos pos) => false;

        /// <summary>
        /// Whether the plot this worker holds is not to be worked for now, without that
        /// counting as finding it empty. The job stands aside and keeps the plot; nothing
        /// strikes it out. An earth pit while no building waits on earth is the one user.
        /// </summary>
        protected virtual bool PlotPaused(VillagePlot plot) => false;

        /// <summary>
        /// How much a successful Work call counts toward the plot's yield and its "worked
        /// recently" stamp. One by default. A job whose work comes in several steps, such
        /// as felling a tree and then gathering it, credits the step that produced
        /// something and not the clean-up after it, or one tree books as five.
        /// </summary>
        protected virtual float PlotCreditFor(BlockPos done) => 1f;

        /// <summary>
        /// How far out from the plot's recorded ground level to look. Most jobs work at
        /// the surface; a quarry cuts down into it.
        /// </summary>
        protected virtual int VerticalSearch => 6;

        protected override float ThinkIntervalSec => 1.5f;

        /// <summary>
        /// Villages must keep producing whether or not a player is nearby, or a village
        /// only ever grows while it is being watched, which is the exact failure the whole
        /// design exists to avoid.
        /// </summary>
        protected override float ObservedRangeBlocks => -1f;

        protected EnumWorkStep Step { get; private set; }
        protected BlockPos Target { get; private set; }
        protected VillagePlot Plot { get; private set; }

        private double stepStartedAt;
        private double nextActionAt;
        private double nextPlotAttemptAt;
        private float workedThisVisit;
        private int failuresHere;
        private int idleStrikes;

        /// <summary>
        /// Targets given up on in a row because no walk to them would start. Reset the
        /// moment one is reached. Drives the backoff and keeps the log to two lines.
        /// </summary>
        private int unreachableStreak;

        /// <summary>When a re-ordered walk to the same target may be asked for again.</summary>
        private double nextGotoRetryAt;

        /// <summary>
        /// How long a refused walk waits before the same target is asked for again. The
        /// pathfinder remembers a refused start and goal for twenty seconds and answers
        /// again at once, so retrying on the next tick, as this did, spent all four tries
        /// on the cached refusal inside a second.
        /// </summary>
        private const double GotoRetrySec = 2;

        /// <summary>Given-up targets in a row before the one summary line is logged.</summary>
        private const int UnreachableStreakReport = 5;

        /// <summary>The longest pause between targets during a run of unreachable ones.</summary>
        private const double UnreachableBackoffMaxSec = 120;

        /// <summary>How long to leave it before trying to site a plot again after a failure.</summary>
        private const double PlotRetrySeconds = 30;

        /// <summary>
        /// Blocks not to pick again for a while, and when they come back into play.
        ///
        /// Without this the loop livelocks, because the search always returns the nearest
        /// match and nothing remembers that the nearest match was just given up on. A
        /// villager who cannot reach a block, or who reaches it and finds there is
        /// nothing to be done with it after all, would walk to it again immediately and
        /// keep doing so until the world changed.
        ///
        /// A timed skip rather than a permanent one, because the reasons are all
        /// temporary: a path opens up, a nest box empties, another villager moves.
        /// </summary>
        private readonly Dictionary<BlockPos, double> skipUntil = new Dictionary<BlockPos, double>();

        private const double SkipUnreachableSec = 90;
        private const double SkipUnworkableSec = 45;

        /// <summary>
        /// Where the last scan stopped, so the next one carries on rather than starting
        /// from the same corner and running out of budget in the same place.
        /// </summary>
        private int scanCursorX = int.MinValue;

        /// <summary>The row half of the scan cursor. See scanCursorX.</summary>
        private int scanCursorZ = int.MinValue;

        /// <summary>
        /// Whether the last scan stopped short of having covered the plot, rather than
        /// having looked everywhere and found nothing. "I have not finished looking" and
        /// "there is nothing here" are different answers and only one of them is grounds
        /// for giving a plot up.
        /// </summary>
        protected bool scanTruncated;

        /// <summary>
        /// Columns looked at since the last time anything was found, across passes.
        ///
        /// One pass is capped at MaxColumnsPerScan. On the shipped plot sizes the
        /// largest box, a woodlot at 17 by 17, is 289 columns and fits inside that cap,
        /// so today every pass covers the whole plot and this is belt and braces. It
        /// stops being belt and braces the moment a plot size goes up or the cap comes
        /// down, and it is the forager's 29 by 29 box already.
        ///
        /// What it buys is that "the whole plot is empty" becomes a statement the code
        /// can actually make: once this reaches the size of the box, every column in it
        /// has had a look, however many passes that took.
        /// </summary>
        private int columnsSinceFind;

        /// <summary>
        /// Times round the loop finding nothing before the worker lets the plot go.
        ///
        /// Letting go matters: the day clock only retires a plot that has no workers on
        /// it, so a lumberjack who sits on a felled-out woodlot forever keeps it on the
        /// books and stops the village siting a replacement.
        /// </summary>
        private const int IdleStrikesBeforeReleasing = 4;

        /// <summary>How long to stand down for after finding nothing to do.</summary>
        private const double IdleBackoffSec = 20;

        protected ICoreServerAPI Sapi => entity.Api as ICoreServerAPI;

        protected VillageRegistry Registry => CachedRegistry;

        private ResourceTable tableCache;
        private WorldCatalogue catalogueCache;

        /// <summary>The storehouse resource table, looked up once.</summary>
        protected ResourceTable CachedTable => ModSystemCache.Get(Sapi, ref tableCache);

        /// <summary>The world catalogue, looked up once.</summary>
        protected WorldCatalogue CachedCatalogue => ModSystemCache.Get(Sapi, ref catalogueCache);

        protected Village Home => Registry?.Get(Villager?.VillageId ?? 0);

        protected AiTaskVillagerWork(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        // --- deciding whether to work at all ----------------------------------------

        protected override bool ShouldRun()
        {
            if (NotAWorker || !ServesTrade(Villager.Trade)) return false;
            if (Villager.VillageId == 0) return false;

            // Somebody with fuller hands than this is already moving them.
            if (Villager.GotoTarget != null && Step == EnumWorkStep.Choosing) return false;

            if (CurrentPhase() != EnumDayPhase.Work) return false;

            Village village = Home;
            if (village == null) return false;

            // Not while they are lost.
            //
            // This is the fix for the tether never working. The AI manager starts tasks in
            // the order the entity file lists them and re-reads the slot each time, so a
            // job listed after the tether preempts it on the same tick it starts, before
            // its retry logic has run once. It restarts, gets preempted again, and the
            // villager stands in a field forever with the log filling up.
            //
            // Priority alone cannot settle it, because a job genuinely should outrank
            // going home during working hours. What settles it is that a villager outside
            // their own claim has no business working: whatever they are standing next to
            // is not the village's to take. So the jobs stand aside and the tether gets
            // its slot.
            if (!AiTaskVillagerReturnHome.WithinTether(village, entity.Pos.AsBlockPos)) return false;

            // Carrying a full load is itself a reason to run: the job is not finished
            // until it is in the storehouse.
            if (Villager.CarriedCount >= HaulThreshold) return true;

            if (!NeedsPlot) return true;

            // Already have somewhere to work: cheap, and the common case.
            VillagePlot held = Registry.WorkablePlotOf(village, entity.EntityId, PlotKind);
            if (held != null) return !PlotPaused(held);

            // Siting a new plot scans a good deal of world, so a village with nowhere
            // left to put a woodlot must not try again every second. Failing to find
            // ground is a slow-changing fact, so it is fine to believe it for a while.
            if (Now < nextPlotAttemptAt) return false;
            nextPlotAttemptAt = Now + PlotRetrySeconds;

            return Registry.ClaimPlot(village, Villager, PlotKind) != null;
        }

        protected override void OnStart()
        {
            Village village = Home;
            // Only a job that works a plot takes one. A plotless job used to pick up
            // whatever plot the villager held for their own trade, which nothing noticed
            // until a quarrier with a broken pickaxe started foraging: the forager then
            // searched only the quarry pit, found nothing, struck four times, and
            // retired the quarry for good as "worked out".
            Plot = village == null || !NeedsPlot ? null : Registry.WorkablePlotOf(village, entity.EntityId, PlotKind);

            stepStartedAt = Now;
            failuresHere = 0;
            workedThisVisit = 0;

            // A villager who came back with full hands finishes the delivery first.
            Step = Villager.CarriedCount >= HaulThreshold ? EnumWorkStep.Hauling : EnumWorkStep.Choosing;
        }

        protected override bool OnTick(float dt)
        {
            if (Villager == null) return false;

            Village village = Home;
            if (village == null) return false;

            switch (Step)
            {
                case EnumWorkStep.Choosing: return TickChoosing(village);
                case EnumWorkStep.Travelling: return TickTravelling();
                case EnumWorkStep.Working: return TickWorking(village);
                case EnumWorkStep.Hauling: return TickHauling(village);
                default: return false;
            }
        }

        protected override void OnStop(bool cancelled)
        {
            // The walk belongs to ffgoto. Cancelling it here would tear up a journey that
            // the next tick of this same job is going to want, which is exactly the bug
            // that kept villagers from ever reaching their beds.
            //
            // The step does get reset, though. It is what ShouldRun reads to decide
            // whether somebody else is already moving this villager, and leaving it on
            // whatever the last run happened to end with meant that guard was answering a
            // question about a run that finished minutes ago.
            Step = Villager != null && Villager.CarriedCount >= HaulThreshold
                ? EnumWorkStep.Hauling
                : EnumWorkStep.Choosing;
        }

        // --- the steps ---------------------------------------------------------------

        private bool TickChoosing(Village village)
        {
            // A short breath between blocks. Without it a villager works at exactly the
            // rate the timer allows and reads as a machine rather than a person.
            if (Now < nextActionAt) return true;

            if (NeedsPlot)
            {
                Plot = Registry.WorkablePlotOf(village, entity.EntityId, PlotKind)
                    ?? Registry.ClaimPlot(village, Villager, PlotKind);

                if (Plot == null)
                {
                    Note("has no " + PlotKind.ToString().ToLowerInvariant() + " to work");
                    return false;
                }

                // Held but not wanted today: stop without a strike, and keep the plot.
                if (PlotPaused(Plot)) return false;
            }

            scanTruncated = false;

            long scanStarted = DevStats.WorkScan.Begin();
            BlockPos found;
            try { found = FindWork(village, Plot); }
            finally { DevStats.WorkScan.End(scanStarted); }
            if (found == null)
            {
                // Whatever is in the hands goes home before anything else is concluded. A
                // load only went home at HaulAtCarriedCount, so a worker who ran out of work
                // with nine soil in hand kept them, struck out, and the village never saw
                // them: a small earth pit dug out and its building still short, so a second
                // pit was dug. Not a strike: nothing has been looked at that was not before.
                // Only with somewhere to take it, or a village with no storehouse would
                // rescan, fail to haul and rescan without ever backing off.
                if (Villager.IsCarrying && StorehousePos(village) != null)
                {
                    Step = EnumWorkStep.Hauling;
                    stepStartedAt = Now;
                    return true;
                }

                // Nothing to do here today. Not a failure, and not worth walking to the
                // middle of an empty field to discover again in ten seconds. Back off
                // hard, because searching costs real work and finding nothing twice in a
                // row means the answer is unlikely to change in the next second.
                nextActionAt = Now + IdleBackoffSec;

                // **A scan that ran out of budget is not an empty plot.**
                //
                // A pass that stopped on its column budget has not looked everywhere, so
                // counting it as a strike would let a worker give a plot up as barren
                // having never looked at most of it. The cursor means the next pass
                // carries on from where this one stopped, so the honest answer is to come
                // back rather than to strike.
                if (!scanTruncated) idleStrikes++;

                OnNothingToDo(village, Plot);

                if (Plot != null && !scanTruncated && idleStrikes >= IdleStrikesBeforeReleasing)
                {
                    entity.Api.Logger.Notification(
                        "[F&F] {0} has run out of work in plot #{1} and is giving it up.",
                        Label(), Plot.Id);

                    // Tell the village, not just this villager. Releasing alone put the
                    // plot back at the front of the queue for whoever claimed next, which
                    // was usually the same person a moment later.
                    Registry.NotePlotEmpty(village, Plot);
                    Registry.ReleasePlot(village, entity.EntityId);
                    Plot = null;
                    idleStrikes = 0;
                    columnsSinceFind = 0;
                    scanCursorX = int.MinValue;
                    scanCursorZ = int.MinValue;
                    nextPlotAttemptAt = Now + PlotRetrySeconds;
                }

                return false;
            }

            idleStrikes = 0;
            Target = found;
            // Retries count for this target only. WalkGoalFor alternates the goal level on
            // the count, so a count carried over from the last target skipped levels or
            // gave this one up on its first refusal.
            failuresHere = 0;
            nextGotoRetryAt = 0;
            Step = EnumWorkStep.Travelling;
            stepStartedAt = Now;
            Villager.OrderGoto(WalkGoalFor(Target), MoveSpeeds.Walk);
            return true;
        }

        private bool TickTravelling()
        {
            if (Target == null) { Step = EnumWorkStep.Choosing; return true; }

            if (WithinReach(Target))
            {
                Villager.CancelGoto();
                failuresHere = 0;
                nextGotoRetryAt = 0;
                Step = EnumWorkStep.Working;
                stepStartedAt = Now;
                nextActionAt = Now + WorkTimeSec;
                FaceTarget();
                if (unreachableStreak >= UnreachableStreakReport)
                {
                    Note("reached work again after " + unreachableStreak + " unreachable target(s)");
                }
                unreachableStreak = 0;
                return true;
            }

            if (Now - stepStartedAt > FFConfig.Current.Work.GiveUpAfterSec)
            {
                string reason = Villager.GotoTarget == null ? Villager.LastGotoResult : "still walking";
                Villager.CancelGoto();
                DevStats.Bump(StatGaveUpWalking);
                GiveUpOnTarget("could not reach " + Target + " in time", reason);
                return true;
            }

            // The walk ended without arriving. Ask again rather than standing here: a
            // single refused path used to leave a villager idle for the whole timeout.
            // But not on the very next tick: the refusal is cached for the same start
            // and goal, so an immediate retry is the same answer again.
            if (Villager.GotoTarget == null && Now >= nextGotoRetryAt)
            {
                failuresHere++;
                if (failuresHere > 3)
                {
                    GiveUpOnTarget("gave up on " + Target + " after " + failuresHere + " tries ("
                                   + Villager.LastGotoResult + ")", Villager.LastGotoResult);
                    return true;
                }
                nextGotoRetryAt = Now + GotoRetrySec;
                Villager.OrderGoto(WalkGoalFor(Target, failuresHere), MoveSpeeds.Walk);
            }

            return true;
        }

        /// <summary>
        /// Drops a target no walk will reach, and **backs off and goes quiet when it keeps
        /// happening.**
        ///
        /// On a superflat world seven farmers each logged "gave up on x, 2, z after 4
        /// tries" several times a second: every target in the field was refused, the
        /// four retries all hit the pathfinder's cached refusal inside a second, and the
        /// next target was chosen at once and refused the same way. (The refusals
        /// themselves were the goal cell: see <see cref="WalkGoalFor"/>.) Now the first
        /// give-up of a run is logged, then one line at the fifth with the pathfinder's
        /// last reason, and nothing more until a target is reached; and each give-up in a
        /// row doubles the pause before the next target is chosen, from 5 seconds to 2
        /// minutes.
        ///
        /// The target is skipped for longer than the pause. With the skip shorter, from
        /// the sixth give-up on every target came back into play before the next choice,
        /// and a worker who had not moved alternated between the same two nearest
        /// unreachable targets for good, never trying a reachable one further off.
        /// </summary>
        /// <summary>
        /// Whether giving up on this target counts toward the unreachable streak and its
        /// doubling pause. A moving target (an animal) refuses paths for reasons that say
        /// nothing about the next target, so a job that chases one can say no.
        /// </summary>
        protected virtual bool EscalatesBackoff(BlockPos target) => true;

        private void GiveUpOnTarget(string why, string gotoReason)
        {
            if (Target != null && !EscalatesBackoff(Target))
            {
                Note(why);
                Skip(Target, SkipUnreachableSec);
                Target = null;
                failuresHere = 0;
                Step = EnumWorkStep.Choosing;
                return;
            }

            unreachableStreak++;

            if (unreachableStreak == 1) Note(why);
            else if (unreachableStreak == UnreachableStreakReport)
            {
                Note("cannot reach any of its last " + unreachableStreak + " targets"
                     + (Plot != null ? " in plot #" + Plot.Id : "")
                     + ", last because: " + gotoReason
                     + ". Slowing down and not saying so again until one is reached");
            }

            double pause = Math.Min(UnreachableBackoffMaxSec, 5.0 * Math.Pow(2, Math.Min(unreachableStreak - 1, 10)));

            Skip(Target, Math.Max(SkipUnreachableSec, pause * 3));
            Target = null;
            failuresHere = 0;
            Step = EnumWorkStep.Choosing;

            nextActionAt = Math.Max(nextActionAt, Now + pause);
        }

        /// <summary>
        /// Where to send a worker to act on a block. The block itself, except for a field
        /// worker, who is sent to the cell its feet will be in when it stands at the
        /// target's column.
        ///
        /// **The pathfinder only arrives at its goal cell exactly, it moves nodes only
        /// sideways, and where a node sits depends on where it came from.** Over
        /// full-height ground a node sits in the air above it. Stepping onto a block
        /// shorter than one (farmland, a snow layer) leaves the node inside that block's
        /// own cell, and from there it carries on at that level across more farmland; but
        /// arriving at farmland from grass or a path, the node stays a block up and never
        /// drops into the farmland's cell. So the same field square is reached at the
        /// farmland's own level by a farmer already standing on farmland at that level,
        /// and one block up by everybody else. A till target is the soil itself, which is
        /// only ever reached from above; that is what the superflat farmers could never
        /// reach.
        ///
        /// The level is picked from where the worker stands now, and a retry
        /// (<paramref name="attempt"/> odd) tries the other one, so a path that changes
        /// level on the way costs a retry rather than the target. The proper fix is an
        /// arrival test in the pathfinder that accepts the column within a block of the
        /// goal; that file belongs to the pathfinding work, so this works round it.
        ///
        /// Every other trade keeps the old goal. Hen boxes, troughs and loose stones are
        /// short blocks reached at their own cell, and a digger, quarrier or miner sent on
        /// top of the block it is about to cut would cut the ground from under itself.
        /// </summary>
        private BlockPos WalkGoalFor(BlockPos target, int attempt = 0)
        {
            if (target == null || PlotKind != EnumPlotKind.Field) return target;
            IBlockAccessor ba = entity.World.BlockAccessor;

            // The ground of the column: the target itself, or under a crop.
            BlockPos ground = CollisionTop(ba, target) > 0f ? target : target.DownCopy();
            float groundTop = CollisionTop(ba, ground);
            if (groundTop <= 0f) return target;

            bool lowerOk = groundTop < 1f;

            BlockPos upper = ground.UpCopy();
            bool upperOk = ba.GetBlock(upper, BlockLayersAccess.Fluid)?.IsLiquid() != true
                           && CollisionTop(ba, upper) < 1f
                           && CollisionTop(ba, upper.UpCopy()) <= 0f;

            bool wantLower = lowerOk && (int)Math.Floor(entity.Pos.Y) == ground.Y;
            if (attempt % 2 == 1) wantLower = !wantLower;

            if (wantLower && lowerOk) return ground;
            if (upperOk) return upper;
            return lowerOk ? ground : target;
        }

        /// <summary>
        /// The top of a block's collision in its own cell: 0 for nothing solid, 1 for a
        /// full block, between for a slab, farmland or a snow layer.
        /// </summary>
        private static float CollisionTop(IBlockAccessor ba, BlockPos pos)
        {
            Block b = ba.GetBlock(pos);
            if (b == null || b.Id == 0) return 0f;
            Cuboidf[] boxes = b.GetCollisionBoxes(ba, pos);
            if (boxes == null) return 0f;
            float top = 0f;
            foreach (Cuboidf box in boxes)
            {
                if (box != null && box.Y2 > top) top = box.Y2;
            }
            return top;
        }

        private bool TickWorking(Village village)
        {
            if (Target == null) { Step = EnumWorkStep.Choosing; return true; }

            // The world moved: somebody else took it, or it burned down.
            //
            // Unless the job says it is still busy here. A lumberjack cuts the base of a
            // trunk first and the rest of the tree comes down after it, so the block that
            // was the target is gone while the work very much is not.
            Block block = entity.World.BlockAccessor.GetBlock(Target);
            if ((!IsTarget(block, Target) && !StillBusyAt(Target)) || SafeDrops.Throws(block))
            {
                Target = null;
                Step = EnumWorkStep.Choosing;
                return true;
            }

            if (!WithinReach(Target))
            {
                Step = EnumWorkStep.Travelling;
                stepStartedAt = Now;
                Villager.OrderGoto(WalkGoalFor(Target), MoveSpeeds.Walk);
                return true;
            }

            // A villager has one pair of hands, so a stack of logs and a stack of soil
            // cannot both be in them. Rather than break the block and watch the drop fall
            // on the floor, take what is already held home first and come back. The
            // target is kept, so nothing is lost by the detour.
            if (Villager.IsCarrying && !HandsCanTake(block, Target))
            {
                Step = EnumWorkStep.Hauling;
                stepStartedAt = Now;
                return true;
            }

            if (Now < nextActionAt) { SwingAnimation(); return true; }

            // The plot was let go while this worker walked (a claim laid over part of it,
            // or a removal). Its ground is no longer the village's to work, the unclaimed
            // part included, so nothing more is done on it: no swing, no gathering, no
            // replanting against a plot that no longer exists.
            if (NeedsPlot && Plot != null && Registry.PlotById(village, Plot.Id) != Plot)
            {
                Plot = null;
                Target = null;
                Step = EnumWorkStep.Choosing;
                return true;
            }

            // Asked again at the swing: a claim can be laid between the scan and the walk
            // ending. Not a failure of this block, so it is skipped for the long spell an
            // unworkable one gets, and the next scan leaves the column alone anyway.
            if (!LandClaims.AreaAllows(village, Target.X, Target.Z, Target.X, Target.Z))
            {
                Skip(Target, SkipUnworkableSec);
                Target = null;
                Step = EnumWorkStep.Choosing;
                return true;
            }

            BlockPos done = Target;
            DeferForFullHands = false;
            bool did = Work(done);
            if (did)
            {
                workedThisVisit++;
                AfterWork(done);
                float credit = PlotCreditFor(done);
                if (credit > 0) Registry.NotePlotWorked(village, Plot, credit);
            }
            else if (DeferForFullHands && Villager.IsCarrying)
            {
                // Nothing happened, and it is not this block's fault. A job whose output
                // is decided when the swing lands cannot be asked in advance whether it
                // will fit, so this is how it says "take what I have home first". Skipping
                // here instead would blacklist the one spot the job has to work, and a
                // quarry face nobody may stand at is a quarry that quietly stops.
                DeferForFullHands = false;
                Step = EnumWorkStep.Hauling;
                stepStartedAt = Now;
                return true;
            }
            else
            {
                // It looked like work and turned out not to be. Leave it alone for a
                // while or it stays the nearest target forever and nothing else in the
                // plot ever gets touched.
                Skip(done, SkipUnworkableSec);
            }

            nextActionAt = Now + PauseAfter(done);

            // Unfinished business here means stay here.
            //
            // Clearing the target unconditionally was how a lumberjack halfway through a
            // large tree wandered off to the next one and carried on felling the first
            // one from across the woodlot, dropping its logs at the old stump and
            // planting the sapling there too. StillBusyAt is what the guard at the top of
            // this method reads, and it never got the chance to read it.
            if (did && StillBusyAt(done))
            {
                Target = done;
                return true;
            }

            Target = null;
            Step = Villager.CarriedCount >= HaulThreshold ? EnumWorkStep.Hauling : EnumWorkStep.Choosing;
            if (Step == EnumWorkStep.Hauling) stepStartedAt = Now;
            return true;
        }

        private bool TickHauling(Village village)
        {
            if (!Villager.IsCarrying) { Step = EnumWorkStep.Choosing; return true; }

            BlockPos drop = StorehousePos(village);
            if (drop == null)
            {
                Note("has nowhere to put " + Villager.CarriedCount + " items");
                return false;
            }

            // Far from the stores, with a courier to fetch it: put it down and get back to work.
            if (!WithinReach(drop, 3.0) && Registry.ShouldPile(village, Villager, drop)
                && Registry.PileCarried(village, Villager, out string piled))
            {
                Villager.CancelGoto();
                Note(piled);
                Step = EnumWorkStep.Choosing;
                stepStartedAt = Now;
                return true;
            }

            if (WithinReach(drop, 3.0))
            {
                Villager.CancelGoto();
                if (Registry.DepositCarried(Villager, out string outcome))
                {
                    entity.Api.Logger.VerboseDebug("[F&F] {0} delivered {1}", Label(), outcome);
                    // At the stores anyway: take a better tool off the rack if the smith made one (E6).
                    Village home = Registry.Get(Villager.VillageId);
                    if (home != null && Registry.RackHasBetterToolFor(home, Villager)) Registry.TryCollectTool(home, Villager, out _);
                }
                else
                {
                    // The village cannot use it. Put it down at the storehouse door
                    // rather than keeping hold of it.
                    //
                    // This branch is the one that used to wedge a villager forever: full
                    // hands are themselves a reason to run, so a worker holding something
                    // nothing would accept came back here every second for the rest of
                    // the save. Whatever ends up in their hands, they must always be able
                    // to empty them.
                    ItemStack unwanted = Villager.TakeCarried();
                    if (unwanted != null)
                    {
                        entity.World.SpawnItemEntity(unwanted, drop.ToVec3d().Add(0.5, 1, 0.5));
                    }

                    Note("put down " + (unwanted?.GetName() ?? "something") + ": " + outcome);
                    Step = EnumWorkStep.Choosing;
                    return true;
                }

                Step = EnumWorkStep.Choosing;
                stepStartedAt = Now;
                return true;
            }

            if (Now - stepStartedAt > FFConfig.Current.Work.GiveUpAfterSec)
            {
                Note("could not get home to the storehouse");
                Villager.CancelGoto();
                return false;
            }

            if (Villager.GotoTarget == null) Villager.OrderGoto(drop, MoveSpeeds.Laden);
            return true;
        }

        /// <summary>
        /// What to do when the plot has nothing left worth working.
        ///
        /// The default is to say so and stop. A job with something else to offer, like a
        /// lumberjack who can plant where he has felled, overrides this.
        /// </summary>
        protected virtual void OnNothingToDo(Village village, VillagePlot plot)
        {
            entity.Api.Logger.VerboseDebug(
                "[F&F] {0} found nothing to do in {1}",
                Label(), plot == null ? "the claim" : "plot #" + plot.Id);
        }

        // --- finding something to work on --------------------------------------------

        /// <summary>
        /// Nearest first, so a villager works outward from where they are standing rather
        /// than crossing the plot for every block. Scanning is capped: a big plot is
        /// thousands of columns and this runs on the server tick.
        /// </summary>
        protected virtual BlockPos FindWork(Village village, VillagePlot plot)
        {
            IBlockAccessor ba = entity.World.BlockAccessor;

            int minX, minZ, maxX, maxZ;
            if (plot != null)
            {
                // **The plot is the boundary, and for most jobs it is a hard one.**
                //
                // This used to add SearchSlackBlocks to every side for every job, so a
                // farmer tilled and sowed a two-block ring of the player's meadow around
                // every field and a lumberjack felled the player's trees just outside the
                // woodlot. The ground belongs to the player: a village may shape its own
                // plot and nothing beyond it. Slack is only ever right for a job that
                // takes something loose off the ground without changing it, which is why
                // it is opt-in per job now rather than on by default.
                int slack = PlotSearchSlack;

                minX = plot.MinX - slack; maxX = plot.MaxX + slack;
                minZ = plot.MinZ - slack; maxZ = plot.MaxZ + slack;
            }
            else
            {
                // No plot means the whole claim, searched outward from wherever the
                // villager is standing rather than from a corner, so a forager works the
                // patch in front of them instead of walking to the boundary every time.
                int reach = ForageRadius;
                var here = entity.Pos.AsBlockPos;
                minX = Math.Max(here.X - reach, village.CentreX - village.ClaimRadius);
                maxX = Math.Min(here.X + reach, village.CentreX + village.ClaimRadius);
                minZ = Math.Max(here.Z - reach, village.CentreZ - village.ClaimRadius);
                maxZ = Math.Min(here.Z + reach, village.CentreZ + village.ClaimRadius);
            }

            int width = maxX - minX + 1;
            int depth = maxZ - minZ + 1;
            int totalColumns = width * depth;

            // An empty box, which the forager's branch can produce for a villager who has
            // wandered clean outside their own claim. Through Finish rather than straight
            // out, so the strike bookkeeping is not quietly bypassed on one path.
            if (width <= 0 || depth <= 0) return Finish(null, 0, 0);

            // Carry on from exactly where the last scan ran out of budget. Without a
            // cursor the scan restarts at the same corner every time, so anything past
            // the budget in a large box is never looked at at all.
            //
            // One index over the whole box rather than a pair of nested loops with a
            // cursor on the outer one. That version resumed at the start of the *next*
            // column, so the rest of the column it had stopped halfway down was skipped
            // until the cursor came all the way round again, while the columns it had
            // looked at were still booked as covered. One index cannot do that: the
            // resume point is the exact square it stopped on.
            if (scanCursorX < minX || scanCursorX > maxX) { scanCursorX = minX; scanCursorZ = minZ; }
            if (scanCursorZ < minZ || scanCursorZ > maxZ) scanCursorZ = minZ;

            int startIndex = (scanCursorX - minX) * depth + (scanCursorZ - minZ);

            BlockPos best = null;
            double bestDist = double.MaxValue;
            int checkedColumns = 0;
            var probe = new BlockPos(0, 0, 0, 0);
            var cell = new BlockPos(0, 0, 0, 0);

            for (int step = 0; step < totalColumns; step++)
            {
                int index = (startIndex + step) % totalColumns;
                int x = minX + index / depth;
                int z = minZ + index % depth;

                if (checkedColumns >= MaxColumnsPerScan)
                {
                    // Next thought starts on this square, not past it.
                    scanCursorX = x;
                    scanCursorZ = z;
                    return Finish(best, checkedColumns, totalColumns);
                }

                checkedColumns++;

                // Skip most of a distant column before touching the world at all.
                double dx = x + 0.5 - entity.Pos.X;
                double dz = z + 0.5 - entity.Pos.Z;
                double flat = dx * dx + dz * dz;
                if (flat >= bestDist) continue;

                // Nothing in a player's land claim is work, at any height in the column.
                // One dictionary lookup for a column no claim reaches. See LandClaims.
                if (!LandClaims.AreaAllows(village, x, z, x, z)) continue;

                // **Per column, and walked to the ground that is actually there.**
                //
                // Two mistakes have been made at this line. The first was reading
                // GetTerrainMapheightAt raw: that is the worldgen surface, and the
                // engine's own docs say it is not updated after a block is placed or
                // removed. When it came back low the whole search window went
                // underground, which is how a field full of farmers ended up
                // hammering at y=2 and failing to path to bedrock a thousand times a
                // minute.
                //
                // The second was fixing that by anchoring the whole box on Plot.Y.
                // Plot.Y is the ground under the plot's **centre column only**, and
                // siting allows the ground to rise and fall by FlatnessTolerance
                // across a plot, on a sample of roughly every fourth column at that.
                // A single flat anchor with a window of two or three either side
                // therefore stops looking at the high end of any sloped field. The
                // crops up there are never reaped, the trees up there are never
                // felled, and the plot reads as empty while it is full of work.
                //
                // So: hint per column from the map, sanity-check that hint against
                // the floor the plot was actually sited on, then walk to real ground.
                int hint = ba.GetTerrainMapheightAt(probe.Set(x, 0, z));

                if (Plot != null && Plot.Y > 1
                    && (hint <= 1 || Math.Abs(hint - Plot.Y) > PlotHeightSanity))
                {
                    // A map height that cannot be reconciled with the floor this plot
                    // was sited on is a read from an unloaded or stale chunk, not a
                    // cliff in the middle of a field.
                    hint = Plot.Y;
                }

                if (hint <= 1) continue;

                int top = Ground.InColumn(ba, probe, x, z, hint, GroundProbeSlack);

                // Minus one means no ground within reach of the hint, which is what
                // an unloaded chunk looks like. Not a reason to scan the underworld.
                if (top <= 1) continue;

                for (int y = top + VerticalSearch; y >= top - VerticalSearch; y--)
                {
                    // One scratch position for the whole scan, copied only when it wins.
                    // This used to be a new BlockPos for every block looked at, up to
                    // 13 a column and 400 columns a pass. No IsTarget keeps the position
                    // it is handed; they read the world at it and return.
                    var pos = cell.Set(x, y, z);
                    if (IsSkipped(pos)) continue;

                    Block block = ba.GetBlock(pos);
                    if (block == null || block.Id == 0) continue;
                    if (SafeDrops.Throws(block) || !IsTarget(block, pos)) continue;

                    // EntityPos.SquareDistanceTo(pos.ToVec3d().Add(0.5, 0, 0.5)) written
                    // out, without the Vec3d. Dimension 0, so the block's InternalY is y.
                    double ex = entity.Pos.X - (x + 0.5);
                    double ey = entity.Pos.InternalY - y;
                    double ez = entity.Pos.Z - (z + 0.5);
                    double d = ex * ex + ey * ey + ez * ez;
                    if (d >= bestDist) continue;

                    bestDist = d;
                    best = pos.Copy();
                    break;
                }
            }

            // The whole box fitted in the budget, so start fresh next time.
            scanCursorX = minX;
            scanCursorZ = minZ;
            return Finish(best, checkedColumns, totalColumns);
        }

        /// <summary>
        /// Books a scan's columns and decides whether finding nothing counts as having
        /// looked. Every exit from FindWork's own scan goes through here so the two
        /// cannot drift.
        ///
        /// A subclass that replaces FindWork wholesale, as the mine and the quarry do,
        /// never calls this, and that is correct rather than merely tolerated: those two
        /// look at one working rather than sweeping a box, so a null from them really
        /// does mean there is nothing to do. scanTruncated is cleared before every call
        /// to FindWork, so they strike normally.
        /// </summary>
        private BlockPos Finish(BlockPos best, int checkedColumns, int totalColumns)
        {
            if (best != null)
            {
                columnsSinceFind = 0;
                scanTruncated = false;
                return best;
            }

            columnsSinceFind += checkedColumns;

            // A box with no columns in it is not an unfinished sweep. There was nothing
            // to look at, which is a real answer and should strike like one, or a job
            // whose box has collapsed never reports anything at all.
            if (totalColumns <= 0 || columnsSinceFind >= totalColumns)
            {
                // Every column of the box has now had a look across these passes and
                // none of them held anything. That is a real answer, so let it strike.
                columnsSinceFind = 0;
                scanTruncated = false;
            }
            else
            {
                scanTruncated = true;
            }

            return null;
        }

        // --- skipping targets that did not work out ----------------------------------

        private void Skip(BlockPos pos, double seconds)
        {
            if (pos == null) return;

            // Keep it small. A worker who has given up on two hundred blocks is a worker
            // whose plot is finished, and the idle path handles that properly.
            if (skipUntil.Count > 64) skipUntil.Clear();

            skipUntil[pos.Copy()] = Now + seconds;
        }

        /// <summary>
        /// How long to wait after finishing with one target before starting the next.
        ///
        /// A breath between blocks, normally, because the real cost of a block was paid
        /// on arrival. A job that never moves between swings has to charge the full
        /// working time here instead, or it works at four times the rate every other job
        /// does and nobody notices until the storehouse is full of stone.
        /// </summary>
        protected virtual float PauseAfter(BlockPos done)
            => FFConfig.Current.Work.BetweenBlocksSec;

        /// <summary>
        /// Set by Work() when it produced nothing because the villager's hands are full
        /// or hold something else. Read once, immediately, by the step that called Work.
        /// </summary>
        protected bool DeferForFullHands;

        /// <summary>
        /// Whether the villager holds a tool that breaking blocks wears down, which is
        /// exactly the condition under which WearTool costs anything.
        /// </summary>
        protected bool HoldsToolThatWears()
        {
            ItemSlot slot = entity.RightHandItemSlot;
            if (slot?.Itemstack?.Collectible?.Tool == null) return false;
            if (slot.Itemstack.Collectible.GetDamagedBy(slot) is not EnumItemDamageSource[] by) return false;
            return Array.IndexOf(by, EnumItemDamageSource.BlockBreaking) >= 0;
        }

        /// <summary>
        /// Puts a swing's worth of wear on whatever the villager is holding.
        ///
        /// Jobs that break blocks through the block accessor rather than through the
        /// game's own tool code have to do this by hand, or the tool never wears out and
        /// the whole tool economy is decoration: the rack fills up, nobody ever needs
        /// anything off it, and a village that cannot afford pickaxes never finds out.
        ///
        /// The lumberjack does not call this. Its swing goes through the axe itself,
        /// which damages the slot on the way past.
        /// </summary>

        /// <summary>
        /// Whether the villager holds the kind of tool their trade works with
        /// (config/tools.json), and it is one that wears. A quarrier with a shovel does
        /// not have a pickaxe, and asking only "does it wear" let one start the workings
        /// and stand at a face it could never use, with no fallback.
        /// </summary>
        protected bool HoldsTradeTool()
        {
            if (!HoldsToolThatWears()) return false;
            EnumTool? wants = CachedCatalogue?.ToolFor(Villager.Trade)?.Tool;
            return wants == null || entity.RightHandItemSlot.Itemstack.Collectible.Tool == wants;
        }

        protected void WearTool(int amount = 1)
        {
            ItemSlot slot = entity.RightHandItemSlot;
            if (slot?.Itemstack?.Collectible == null) return;
            if (slot.Itemstack.Collectible.GetDamagedBy(slot) is not EnumItemDamageSource[] by) return;
            if (Array.IndexOf(by, EnumItemDamageSource.BlockBreaking) < 0) return;

            slot.Itemstack.Collectible.DamageItem(entity.World, entity, slot, amount);
            Villager?.RefreshHands();
        }

        /// <summary>
        /// Whether the villager is carrying enough tool to break this block at all.
        ///
        /// Vintage Story gates rock and ore behind a mining tier, and breaking a block
        /// straight through the block accessor walks past that gate without asking. A
        /// bare handed quarrier cutting granite is free stone, which is exactly the kind
        /// of quiet economy hole this mod keeps having to close.
        /// </summary>
        protected bool ToolIsGoodEnough(Block block, BlockPos pos)
        {
            if (block == null) return false;

            int needed = block.GetRequiredMiningTier(entity.World, pos);
            if (needed <= 0) return true;

            return (Villager?.ToolTier ?? 0) >= needed;
        }

        /// <summary>
        /// Whether this block has been given up on recently.
        ///
        /// Protected because a job that finds its own targets has to ask: the base scan
        /// consults this itself, but a task with its own FindWork would otherwise keep
        /// handing back the same unreachable block forever.
        /// </summary>
        protected bool IsSkipped(BlockPos pos)
        {
            if (!skipUntil.TryGetValue(pos, out double until)) return false;
            if (Now < until) return true;

            skipUntil.Remove(pos);
            return false;
        }

        /// <summary>
        /// A hard cap on how much world one scan may look at.
        ///
        /// A 17x17 woodlot with a 13 block vertical window is nearly four thousand block
        /// lookups, and thirty villagers doing that on the same tick is a visible stall.
        /// The cap makes a large plot get scanned in pieces across several thoughts,
        /// which is slower to decide and invisible to play.
        /// </summary>
        private const int MaxColumnsPerScan = 400;

        /// <summary>
        /// How far a column's worldgen height may sit from the plot's recorded floor
        /// before it is treated as a bad read rather than as terrain.
        ///
        /// Comfortably more than FlatnessTolerance plus anything a digger cuts, and
        /// comfortably less than the distance to bedrock, which is the number that
        /// matters: this exists to throw out zeroes and stale reads, not to flatten a
        /// slope the plot legitimately sits on.
        ///
        /// Deliberately the same number as the walk's reach. A hint accepted as plausible
        /// but further away than the walk can travel fails silently: the walk gives up,
        /// the column is skipped, and nothing anywhere says so. Tying them together means
        /// every hint this accepts is a hint the walk can actually reach.
        /// </summary>
        private const int PlotHeightSanity = GroundProbeSlack;

        /// <summary>
        /// How far outside its plot this job may look, in blocks.
        ///
        /// Zero, and nothing currently overrides it. It is a property rather than a
        /// constant because the judgement it encodes is per job: a job that breaks or
        /// places a block must stay inside its plot, and a job that only picks something
        /// loose off the ground could argue for a block or two of reach. No job in the
        /// mod is in the second category today.
        /// </summary>
        protected virtual int PlotSearchSlack => 0;

        /// <summary>
        /// How far the per-column ground walk may travel from its hint.
        ///
        /// It normally settles in one or two block reads. This is the ceiling for the
        /// case where it does not, and it is deliberately small: this runs for every
        /// column of a scan, on the server tick.
        /// </summary>
        private const int GroundProbeSlack = 12;

        /// <summary>How far a plotless job looks around itself for something to do.</summary>
        protected virtual int ForageRadius => 14;

        // --- shared helpers ----------------------------------------------------------

        /// <summary>
        /// Puts what came off a block into the villager's hands, if the village has any
        /// use for it.
        ///
        /// The filter is the important half. A villager has one pair of hands, and
        /// anything in them that no pool accepts cannot be put down in a storehouse. A
        /// digger who picked up a flower on the way through a terrace used to end up
        /// unable to carry soil and unable to deliver the flower, standing at the
        /// storehouse door for the rest of the save. So things the village would refuse
        /// never go into a villager's hands in the first place, and are left to fall on
        /// the ground where a player can have them.
        /// </summary>
        protected int Harvest(ItemStack stack)
        {
            if (stack == null || stack.StackSize <= 0) return 0;

            var table = CachedTable;
            if (table != null && table.Classify(stack) == null) return 0;

            return Villager.TryCarry(stack);
        }

        /// <summary>
        /// Whether breaking this block would give the village anything at all.
        ///
        /// For the gathering jobs this is the whole test. A forager should walk past a
        /// deathcap rather than pick it, find it worthless, drop it and walk back to it
        /// again in a minute, and the resource table already knows which mushrooms a
        /// village will eat.
        /// </summary>
        protected bool WorthTaking(Block block, BlockPos pos)
        {
            if (block == null) return false;

            var table = CachedTable;
            if (table == null) return true;

            ItemStack[] drops = SafeDrops.Of(block, entity.World, pos);
            if (drops == null) return false;

            foreach (ItemStack drop in drops)
            {
                if (drop != null && table.Classify(drop) != null) return true;
            }
            return false;
        }

        /// <summary>
        /// Whether whatever this block would give could join what the villager is already
        /// holding. Asked before breaking anything, so the answer can be "go home first"
        /// rather than "drop it on the floor".
        /// </summary>
        protected bool HandsCanTake(Block block, BlockPos pos)
        {
            if (!Villager.IsCarrying) return true;
            if (block == null) return true;

            ItemStack[] drops = SafeDrops.Of(block, entity.World, pos);
            if (drops == null || drops.Length == 0) return true;

            var table = CachedTable;
            ItemStack held = Villager.CarriedStack;

            bool anythingUseful = false;
            foreach (ItemStack drop in drops)
            {
                if (drop == null) continue;
                if (table != null && table.Classify(drop) == null) continue;

                anythingUseful = true;
                if (held.Satisfies(drop)) return true;
            }

            // Nothing it gives is worth anything, so full hands are no obstacle.
            return !anythingUseful;
        }

        /// <summary>
        /// Breaks a block properly and carries what it drops.
        ///
        /// Going through the game's own break rather than swapping the block to air means
        /// drop tables, tool tiers and block behaviours all apply, so a village gets
        /// exactly what a player would have got. Anything that will not fit in their hands
        /// is left where it fell rather than deleted.
        /// </summary>
        /// <summary>
        /// A chance to take some of a drop before it goes to the pools, answering how
        /// many were taken. Zero by default: most jobs want the whole thing valued and
        /// carried home.
        /// </summary>
        protected virtual int ClaimFromDrop(ItemStack drop) => 0;

        protected int BreakAndCarry(BlockPos pos)
        {
            IBlockAccessor ba = entity.World.BlockAccessor;
            Block block = ba.GetBlock(pos);
            if (block == null || block.Id == 0) return 0;

            // **And the claim gate.** Every job that breaks through here has already asked
            // in its scan and at the swing; this is the last word, so a job that one day
            // forgets cannot take a block out of a player's claim.
            if (!LandClaims.AreaAllows(Home, pos.X, pos.Z, pos.X, pos.Z)) return 0;

            // **The tool gate lives here, not in each job.** Every block on the digger's
            // and the forager's lists is tier 0 today, so leaving the gate to the callers
            // only held by luck: the first rock or ore prefix added to either IsTarget
            // would have opened a free-material hole with no warning.
            if (!ToolIsGoodEnough(block, pos)) return 0;

            ItemStack[] drops = SafeDrops.Of(block, entity.World, pos) ?? Array.Empty<ItemStack>();

            // A block that threw when asked for its drops throws again inside the engine's
            // own break, which asks the same question, so it is left standing. The scan and
            // the target check skip it from now on.
            if (SafeDrops.Throws(block)) return 0;

            // Break it with a drop multiplier of zero, because we have already taken the
            // drops above and are about to put them in the villager's hands. Breaking it
            // normally spawns a second set on the ground, which is a village that doubles
            // its own harvest and litters the plot doing it.
            // BreakBlock already triggers the neighbour update itself, so doing it again
            // here doubles the relight and decay cascade on every block a village breaks.
            entity.World.BlockAccessor.BreakBlock(pos, null, 0f);

            // And the wear, for the same reason, and only once the block is really gone.
            // A player breaking this block with this tool would wear it; so does a
            // villager. Before this the digger's shovel and the forager's knife never
            // wore at all, which made the tool economy decoration for the two jobs that
            // run all day.
            if ((ba.GetBlock(pos)?.Id ?? 0) != block.Id) WearTool();

            int taken = 0;
            foreach (ItemStack drop in drops)
            {
                if (drop == null) continue;

                // A job may want part of a drop for something other than the pools. The
                // farmer takes the seed out of a reaped crop this way, so how much seed a
                // harvest returns is the crop's own drop table rather than a number
                // somebody picked.
                int claimed = ClaimFromDrop(drop);
                if (claimed >= drop.StackSize) { taken += claimed; continue; }
                if (claimed > 0) drop.StackSize -= claimed;

                int got = Harvest(drop);
                taken += got;

                if (got < drop.StackSize)
                {
                    ItemStack rest = drop.Clone();
                    rest.StackSize = drop.StackSize - got;
                    entity.World.SpawnItemEntity(rest, pos.ToVec3d().Add(0.5, 0.5, 0.5));
                }
            }

            return taken;
        }

        /// <summary>
        /// Where to take a load home to.
        ///
        /// The crate when there is one, and the village centre when there is not.
        ///
        /// The fallback matters more than it looks. The stores live in the ledger, not in
        /// the box, so the box is the player's window onto them rather than a requirement
        /// for them. Without this a village whose storehouse got broken could not deliver,
        /// could not earn, and so could never afford to rebuild the storehouse: one swing
        /// of an axe would kill a settlement permanently. Villagers carry on regardless
        /// and the crate goes back up when the village can pay for it.
        /// </summary>
        protected BlockPos StorehousePos(Village village)
        {
            if (village == null) return null;

            if (village.HasStorehouse)
            {
                return new BlockPos(village.StorehouseX, village.StorehouseY, village.StorehouseZ, 0);
            }

            return village.Centre;
        }

        protected bool WithinReach(BlockPos pos, double reach = -1)
        {
            if (pos == null) return false;
            double r = reach > 0 ? reach : FFConfig.Current.Work.ReachBlocks;
            // EntityPos.SquareDistanceTo(pos.ToVec3d().Add(0.5, 0.5, 0.5)) written out.
            // The travelling, working and hauling steps ask this every tick, and the
            // Vec3d it used to build each time was the only allocation on that path.
            double dx = entity.Pos.X - (pos.X + 0.5);
            double dy = entity.Pos.InternalY - (pos.InternalY + 0.5);
            double dz = entity.Pos.Z - (pos.Z + 0.5);
            return dx * dx + dy * dy + dz * dz <= r * r;
        }

        /// <summary>
        /// How long one block takes. Better tools are faster, with a floor, because a
        /// steel axe should feel like an upgrade and not like a cheat.
        /// </summary>
        protected virtual float WorkTimeSec
        {
            get
            {
                var cfg = FFConfig.Current.Work;
                float factor = 1f - cfg.ToolTierSpeedBonus * Villager.ToolTier;
                factor = Math.Max(cfg.MinWorkTimeFraction, factor);
                return cfg.SecondsPerBlock * factor / MyPace(Home);
            }
        }

        protected int HaulThreshold
            => Math.Min(FFConfig.Current.Work.HaulAtCarriedCount, VillagerCarry.CarryCapacity);

        protected double Now => entity.World.ElapsedMilliseconds / 1000.0;

        private void FaceTarget()
        {
            if (Target == null) return;
            double dx = Target.X + 0.5 - entity.Pos.X;
            double dz = Target.Z + 0.5 - entity.Pos.Z;
            entity.Pos.Yaw = (float)Math.Atan2(dx, dz);
            if (entity is EntityAgent agent) agent.BodyYaw = entity.Pos.Yaw;
        }

        private void SwingAnimation()
        {
            if (entity.AnimManager?.IsAnimationActive("hit") == true) return;
            entity.AnimManager?.StartAnimation("hurt");
        }

        protected string Label()
            => (Villager.GivenName == "" ? "#" + entity.EntityId : Villager.GivenName)
             + " the " + Trade.ToString().ToLowerInvariant();

        private void Note(string what)
            => entity.Api.Logger.Notification("[F&F] {0} {1}.", Label(), what);

        public override string DebugLabel()
        {
            string kind = Trade.ToString().ToLowerInvariant();
            switch (Step)
            {
                case EnumWorkStep.Choosing: return kind + ": looking for work";
                case EnumWorkStep.Travelling: return kind + ": walking to " + Target;
                case EnumWorkStep.Working: return kind + ": working (" + (int)workedThisVisit + " done)";
                case EnumWorkStep.Hauling: return kind + ": hauling " + Villager.CarriedCount;
                default: return kind;
            }
        }
    }
}

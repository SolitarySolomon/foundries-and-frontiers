using System;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Walks a villager back inside their claim when they have drifted out of it.
    ///
    /// This is the tether. Until now a villager was held near wherever it happened to
    /// spawn, which is right by accident on the day it is born and wrong from then on.
    /// A village is a place, so the anchor is the claim.
    ///
    /// It deliberately does not fence them in. Leaving is allowed and will be required
    /// later for a job site outside the walls, a caravan, a raid, or running away. What
    /// it does is make leaving need a reason: with nothing else to do, a villager who
    /// finds themselves outside walks home.
    /// </summary>
    public class AiTaskVillagerReturnHome : FFTaskBase
    {
        private BlockPos target;
        private double startedAt;
        private double retryAt;

        /// <summary>Orders given this trip, for the log. Reset every time the task starts.</summary>
        private int tries;

        /// <summary>
        /// Direct journeys home refused in a row, capped at <see cref="StageAfterRefusals"/>.
        ///
        /// Survives a restart on purpose: staged journeys begin after a couple of
        /// refusals, and zeroing this every time the task started made that recovery
        /// unreachable for exactly the villager who needed it, the one too far out to
        /// path home in one hop. Reset when they get home.
        ///
        /// This used to be one counter doing both jobs. It counted every re-order, so
        /// it ran to about twenty-three a trip, and was folded back to 3 whenever it
        /// passed 6 and never reset on a give-up. The warning said "after 4 tries"
        /// whatever the real count, and every trip after the first started already
        /// past the staging threshold, so the direct journey was never tried again.
        /// </summary>
        private int directRefusals;

        /// <summary>Whether the order in flight is the direct one, so its result can be read.</summary>
        private bool aimedDirect;

        private const int StageAfterRefusals = 2;

        /// <summary>
        /// Longest stage to try next. Shortened past the last stage tried whenever one
        /// fails, so the next try aims nearer rather than asking for the same refused
        /// leg again from the same cell. Over a lake the furthest ground is often the far
        /// shore, no more reachable than home.
        /// </summary>
        private double stageLimit = StageMaxBlocks;

        /// <summary>How far out the stage in flight was, so a failure can shorten past it.</summary>
        private double lastStageDist;

        /// <summary>Wait this long before asking for a path again after one fails.</summary>
        private const double RetryDelaySeconds = 4;

        /// <summary>Give up rather than walk forever if the way home is blocked.</summary>
        private const double GiveUpAfterSeconds = 90;

        public AiTaskVillagerReturnHome(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        protected override float ThinkIntervalSec => 3f;

        /// <summary>
        /// Runs whether or not anyone is watching. A villager quietly wandering off the
        /// edge of the world while nobody is looking is exactly the failure this exists
        /// to stop, and checking a distance every few seconds costs nothing.
        /// </summary>
        protected override float ObservedRangeBlocks => -1;

        /// <summary>
        /// How long to leave a stranded villager alone after giving up on walking them
        /// home.
        ///
        /// The give-up used to end the task and nothing else, and the engine offers a
        /// freed slot again on the next tick, so it restarted at once: a full pathfind
        /// every four seconds and a warning in the log every ninety, forever, for a
        /// villager with no route home. Waiting is not a fix for being stranded, but it
        /// is honest about it and it stops one lost villager costing the server real work.
        /// </summary>
        private const double GaveUpStandDownSec = 120;

        private double standDownUntil;

        protected override bool ShouldRun()
        {
            if (Villager == null || Villager.VillageId == 0) return false;
            if (Villager.CaravanId != 0) return false;   // away with a caravan, not lost
            if (entity.World.ElapsedMilliseconds / 1000.0 < standDownUntil) return false;

            // Somebody already told them where to be. That counts as a reason.
            if (Villager.GotoTarget != null) return false;

            Village village = Home;
            if (village == null) return false;

            if (WithinTether(village, entity.Pos.AsBlockPos))
            {
                // Home by whatever means, a job's walk or a stroll as much as this task.
                // Only resetting in this task's own OnTick left a villager who gave up and
                // later got in some other way starting their next trip already staged.
                directRefusals = 0;
                return false;
            }
            return true;
        }

        protected override void OnStart()
        {
            Village village = Home;
            if (village == null) return;

            // Head for the centre rather than the nearest edge. Aiming at the boundary
            // leaves them standing on the line, one step from doing this again.
            target = village.Centre;
            startedAt = entity.World.ElapsedMilliseconds / 1000.0;
            retryAt = 0;

            tries = 0;
            stageLimit = StageMaxBlocks;
            OrderLeg(village);

            entity.Api.Logger.Notification(
                "[F&F] {0} is {1} blocks outside {2} and heading home.",
                Villager.GivenName == "" ? "#" + entity.EntityId : Villager.GivenName,
                (int)village.HorizontalDistanceTo(entity.Pos.XYZ),
                village.Name);
        }

        protected override bool OnTick(float dt)
        {
            Village village = Home;
            if (village == null) return false;

            // Home means home, not the boundary.
            //
            // Ending the moment they cross the line left them standing on it, one step
            // from being dragged back, which kept them in exactly the region where the
            // job tasks and this one fight over the slot. Carry on to somewhere properly
            // inside instead.
            if (WellInside(village, entity.Pos.AsBlockPos))
            {
                Villager.CancelGoto();
                directRefusals = 0;
                return false;
            }

            double now = entity.World.ElapsedMilliseconds / 1000.0;

            if (now - startedAt > GiveUpAfterSeconds)
            {
                Villager.CancelGoto();
                DevStats.Bump(StatGaveUpWalking);
                entity.Api.Logger.Warning(
                    "[F&F] Gave up walking {0} home after {1} tries. Still {2} blocks out.",
                    Villager.GivenName == "" ? "#" + entity.EntityId : Villager.GivenName,
                    tries, (int)village.HorizontalDistanceTo(entity.Pos.XYZ));

                standDownUntil = now + GaveUpStandDownSec;
                return false;
            }

            // The walk finished or failed and they are still out here, so ask again.
            // Ordering the journey only once meant a single failed path left them
            // standing in a field for the rest of the timeout doing nothing at all.
            if (Villager.GotoTarget == null)
            {
                if (now < retryAt) return true;
                retryAt = now + RetryDelaySeconds;

                // Read how the last leg ended before ordering the next one.
                bool failed = Villager.LastGotoResult.StartsWith("failed");
                if (aimedDirect && failed)
                {
                    directRefusals = Math.Min(StageAfterRefusals, directRefusals + 1);
                }
                else if (!aimedDirect && failed)
                {
                    // That stage was no more reachable than home. Aim nearer next time.
                    // Halved rather than stepped: each new stage is a new goal, so the
                    // pathfinder's memory of refusals does not cover it and every try is a
                    // full search. 48, 24, 12 is three searches; 8-block steps were six.
                    stageLimit = lastStageDist / 2;
                }
                else if (!aimedDirect)
                {
                    // A stage landed. From nearer in the direct journey may work now, so
                    // allow it one more go before staging again, with full-length stages.
                    directRefusals = Math.Min(directRefusals, StageAfterRefusals - 1);
                    stageLimit = StageMaxBlocks;
                }

                string previous = Villager.LastGotoResult;
                BlockPos aim = OrderLeg(village);

                // Debug, not notification: this fires every few seconds for a villager
                // with no way home, and the start and the give-up are already logged.
                entity.Api.Logger.VerboseDebug(
                    "[F&F] Retry {0} getting {1} home, aiming at {2} ({3}).",
                    tries,
                    Villager.GivenName == "" ? "#" + entity.EntityId : Villager.GivenName,
                    aim, previous);
            }

            return true;
        }

        /// <summary>
        /// Orders the next leg home and says where it aimed.
        ///
        /// A long way from home is a long way for a pathfinder. After a couple of refused
        /// direct journeys, aim at a point part of the way back instead and make the
        /// journey in stages. With no ground anywhere along the way to aim at, the direct
        /// order is all that is left; the pathfinder remembers refusing it, so asking
        /// again costs a lookup, and the give-up ends it.
        /// </summary>
        private BlockPos OrderLeg(Village village)
        {
            BlockPos aim = directRefusals >= StageAfterRefusals ? PartWayHome(village) : null;
            aimedDirect = aim == null;
            if (aim == null) aim = target;

            tries++;
            Villager.OrderGoto(aim, MoveSpeeds.Walk);
            return aim;
        }

        protected override void OnStop(bool cancelled)
        {
            // Same rule as the sleep task: the walk is not this task's to tear up. It is
            // cancelled in OnTick when the villager is actually home, and being stopped
            // because something more important came along is not a reason to abandon a
            // journey that something else is carrying out.
            target = null;
        }

        /// <summary>Longest single leg of a staged journey home. A choice, not a measurement:
        /// short enough that the pathfinder's own limits are not the problem.</summary>
        private const double StageMaxBlocks = 48;

        /// <summary>Shortest leg worth ordering. Closer than this is not a stage.</summary>
        private const double StageMinBlocks = 8;

        /// <summary>
        /// A point on the ground between here and the village, or null if there is none
        /// along the way. Splitting an impossible journey into possible ones beats
        /// standing still, and beats teleporting.
        ///
        /// Tries the furthest leg first and steps back toward the villager. This used to
        /// try the midpoint only and fall back to the village centre when it was not
        /// ground, and over open water the midpoint never is, so the staged recovery
        /// handed back the very target that had just failed, in exactly the case it was
        /// written for.
        /// </summary>
        private BlockPos PartWayHome(Village village)
        {
            Vec3d here = entity.Pos.XYZ;
            double dx = village.CentreX + 0.5 - here.X;
            double dz = village.CentreZ + 0.5 - here.Z;
            double dist = Math.Sqrt(dx * dx + dz * dz);
            if (dist < StageMinBlocks * 2) return null;

            dx /= dist;
            dz /= dist;

            for (double d = Math.Min(dist / 2, stageLimit); d >= StageMinBlocks; d -= StageMinBlocks)
            {
                lastStageDist = d;
                int x = (int)Math.Floor(here.X + dx * d);
                int z = (int)Math.Floor(here.Z + dz * d);

                // Real ground rather than the worldgen map. This is the recovery path for a
                // villager who could not path home in one hop, so handing it a y that has
                // been wrong since the first terrace was cut makes the recovery fail in
                // exactly the case it exists for.
                int y = Ground.StandableIn(entity.World.BlockAccessor, x, z);
                if (y > 0) return new BlockPos(x, y, z, 0);
            }

            return null;
        }

        private Village Home
            => CachedRegistry?.Get(Villager.VillageId);

        /// <summary>
        /// Inside the claim, plus a little slack so rounding a corner or stepping over a
        /// fence does not yank them back mid-stride.
        /// </summary>
        public static bool WithinTether(Village village, BlockPos pos)
        {
            int slack = FFConfig.Current.Village.TetherSlackBlocks;
            return InBox(village, pos, village.ClaimRadius + slack);
        }

        /// <summary>
        /// Properly back, rather than just over the line. The tether stops here, which is
        /// far enough in that a stroll does not immediately trip it again.
        /// </summary>
        private static bool WellInside(Village village, BlockPos pos)
        {
            int slack = FFConfig.Current.Village.TetherSlackBlocks;
            return InBox(village, pos, Math.Max(4, village.ClaimRadius + slack / 2));
        }

        private static bool InBox(Village village, BlockPos pos, int r)
        {
            return pos.X >= village.CentreX - r && pos.X <= village.CentreX + r
                && pos.Z >= village.CentreZ - r && pos.Z <= village.CentreZ + r;
        }

        public override string DebugLabel() => "going home";
    }
}

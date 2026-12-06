using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Ambling about the village.
    ///
    /// Replaces the game's own wander task, which anchors to wherever an entity spawned.
    /// That is right by accident on the day a villager is born and wrong every day after,
    /// and it is why a village looked like a crowd standing where it was put rather than
    /// people living somewhere. A village is a place, so the anchor is the claim.
    ///
    /// This is the bottom of the pile. Anything with an actual reason to move outranks
    /// it, and it only fills the time when nothing else wants the villager.
    /// </summary>
    public class AiTaskVillagerWander : FFTaskBase
    {
        private double nextWanderAt;
        private double abandonAt;

        /// <summary>The stroll this task ordered, so it can withdraw that and only that.</summary>
        private BlockPos strollTarget;

        public AiTaskVillagerWander(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        protected override float ThinkIntervalSec => 2f;

        /// <summary>Nobody watching means nobody to see them stroll. Throttle hard.</summary>
        protected override float ObservedRangeBlocks => 48f;
        protected override float UnobservedThrottle => 20f;

        protected override bool ShouldRun()
        {
            if (Villager == null) return false;

            // Something else is already moving them, or it is not a strolling hour.
            if (Villager.GotoTarget != null) return false;

            EnumDayPhase phase = VillageSchedule.PhaseFor(entity.Api, entity.Pos.AsBlockPos);
            if (phase == EnumDayPhase.Sleep || phase == EnumDayPhase.Shelter) return false;

            // Outside their own claim, getting back is the tether's business, not a
            // stroll's. Strolls aim inside the claim, so out here one was an order to
            // walk the whole way home every few seconds, and it walked straight through
            // the tether's stand-down: the tether gives up on a villager with no route
            // home precisely so the server stops paying for that search, and this then
            // asked for the same search on its own schedule.
            Village village = HomeVillage();
            if (village != null && !AiTaskVillagerReturnHome.WithinTether(village, entity.Pos.AsBlockPos)) return false;

            return entity.World.ElapsedMilliseconds / 1000.0 >= nextWanderAt;
        }

        protected override void OnStart()
        {
            var cfg = FFConfig.Current.Movement;
            BlockPos target = PickSomewhereToGo();

            nextWanderAt = entity.World.ElapsedMilliseconds / 1000.0
                         + entity.World.Rand.NextDouble()
                           * (cfg.WanderCooldownMaxSec - cfg.WanderCooldownMinSec)
                         + cfg.WanderCooldownMinSec;

            strollTarget = null;
            if (target == null) return;

            abandonAt = entity.World.ElapsedMilliseconds / 1000.0 + cfg.WanderGiveUpSec;
            Villager.OrderGoto(target, MoveSpeeds.Stroll);
            strollTarget = target;
        }

        protected override bool OnTick(float dt)
        {
            // Give up on a stroll that is not working out. Nothing important is riding
            // on it, and standing there failing to path somewhere looks worse than
            // simply going somewhere else in a minute.
            if (entity.World.ElapsedMilliseconds / 1000.0 > abandonAt)
            {
                Villager.CancelGoto();
                return false;
            }

            return Villager.GotoTarget != null;
        }

        protected override void OnStop(bool cancelled)
        {
            // Preempted means something more important wants this villager, and a stroll
            // has no purpose of its own to finish. Leaving it standing was how a bedless
            // villager at lights-out walked off across the village on a stroll ordered a
            // minute before: sleep took the slot, found no bed, stood down, and ffgoto
            // carried on with the stroll. Pending, it also made ffhome decline.
            //
            // Withdraw it only if it is still ours. Whatever preempted this task may
            // already have ordered a walk of its own, and that one is not ours to cancel.
            if (cancelled && strollTarget != null && strollTarget.Equals(Villager?.GotoTarget))
            {
                Villager.CancelGoto();
            }
            strollTarget = null;
        }

        /// <summary>
        /// Somewhere inside the claim, on the ground.
        ///
        /// A villager with no village strolls around wherever they happen to be, which
        /// is the right behaviour for an orphan: they have nowhere to belong yet.
        /// </summary>
        private Village HomeVillage()
        {
            if (Villager.VillageId == 0) return null;
            var registry = (entity.Api as ICoreServerAPI)?.ModLoader.GetModSystem<VillageRegistry>();
            return registry?.Get(Villager.VillageId);
        }

        private BlockPos PickSomewhereToGo()
        {
            Village village = HomeVillage();

            int cx, cz, radius;
            if (village != null)
            {
                cx = village.CentreX;
                cz = village.CentreZ;

                // Just inside the claim, so a stroll does not constantly end on the
                // boundary and hand them straight to the tether.
                radius = (int)(village.ClaimRadius * FFConfig.Current.Movement.WanderClaimFraction);
            }
            else
            {
                BlockPos here = entity.Pos.AsBlockPos;
                cx = here.X;
                cz = here.Z;
                radius = FFConfig.Current.Movement.WanderRadiusWithoutVillage;
            }

            if (radius < 2) radius = 2;

            for (int attempt = 0; attempt < 6; attempt++)
            {
                int x = cx + entity.World.Rand.Next(-radius, radius + 1);
                int z = cz + entity.World.Rand.Next(-radius, radius + 1);

                // Not the raw worldgen height. That map is written once when the world
                // is made and never updated after a block moves, so in a village that
                // has terraced a slope or raised a wall it names a spot that is now
                // either buried or in mid-air, and the walk fails before it starts.
                int y = Ground.StandableIn(entity.World.BlockAccessor, x, z);
                if (y <= 0) continue;

                var target = new BlockPos(x, y, z, 0);

                // Do not set off for somewhere already standing in. Picking the spot you
                // are on reads as a villager twitching rather than strolling.
                if (target.HorDistanceSqTo(entity.Pos.X, entity.Pos.Z) < 9) continue;

                return target;
            }

            return null;
        }

        public override string DebugLabel() => "wandering";
    }
}

using System;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Walks a caravan member along the route (BUILD_ORDER E19). The registry decides where
    /// the caravan is and where each member should aim (a little ahead of the slowest, so
    /// they keep together); this only walks there, leg by leg, and keeps doing it. Below
    /// being attacked, so guards fight and traders run as they would at home, and above
    /// sleep, the tether and every job, none of which apply to somebody on the road.
    /// </summary>
    public class AiTaskVillagerCaravan : FFTaskBase
    {
        private double retargetAt;
        private BlockPos lastTarget;

        public AiTaskVillagerCaravan(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        protected override float ThinkIntervalSec => 1f;

        /// <summary>Always: a caravan in the world walks whether or not it is watched closely.</summary>
        protected override float ObservedRangeBlocks => -1;

        /// <summary>
        /// Whenever their caravan is in the world, target or not: with no way on found they
        /// stand where they are, rather than letting the tether or bedtime walk them home.
        /// </summary>
        protected override bool ShouldRun()
            => Villager != null && Villager.CaravanId != 0 && CachedRegistry != null
               && CachedRegistry.OnCaravanInWorld(Villager);

        protected override void OnStart()
        {
            // Off a bed; not off their caravan's raft, which the registry seats them in.
            if (Villager.MountedOn != null && !CachedRegistry.CrossingRole(Villager, out _, out _)) Villager.TryUnmount();
            if (Villager.HoldingOar && !CachedRegistry.CrossingRole(Villager, out _, out _)) Villager.StowOar();
            retargetAt = 0;
            lastTarget = null;
        }

        protected override bool OnTick(float dt)
        {
            if (Villager == null || !CachedRegistry.OnCaravanInWorld(Villager)) return false;
            double now = entity.World.ElapsedMilliseconds / 1000.0;

            // Crossing water: the paddler steers every tick, a passenger sits, anyone still
            // ashore walks to their raft (the registry seats them when they reach it).
            if (CachedRegistry.CrossingRole(Villager, out Entity raft, out bool paddles))
            {
                if (paddles) { CachedRegistry.SteerRaft(Villager); return true; }
                if (Villager.MountedOn != null) return true;
                if (now >= retargetAt)
                {
                    retargetAt = now + 3;
                    BlockPos bank = CachedRegistry.BoardingSpot(Villager, raft);
                    if (bank != null) Villager.OrderGoto(bank, MoveSpeeds.Walk);
                }
                return true;
            }
            // Not crossing: nobody stays on a caravan raft or keeps its oar.
            Villager.LeaveStaleMount();
            if (Villager.MountedOn?.Entity?.WatchedAttributes.GetLong(VillageRegistry.AttrCaravanRaft, 0) is long r && r != 0) Villager.TryUnmount();
            if (Villager.HoldingOar) Villager.StowOar();
            if (now < retargetAt) return true;
            retargetAt = now + 3;

            if (!CachedRegistry.CaravanTargetFor(Villager, out BlockPos target))
            {
                Villager.CancelGoto();
                return true;
            }
            double dx = target.X + 0.5 - entity.Pos.X, dz = target.Z + 0.5 - entity.Pos.Z;
            if (dx * dx + dz * dz < 9)
            {
                // Ahead of the others: wait for them.
                Villager.CancelGoto();
                return true;
            }
            if (Villager.GotoTarget == null || lastTarget == null || !lastTarget.Equals(target))
            {
                Villager.OrderGoto(target, MoveSpeeds.Walk);
                lastTarget = target;
            }
            return true;
        }

        protected override void OnStop(bool cancelled)
        {
            Villager?.CancelGoto();
        }

        public override string DebugLabel() => "with a caravan";
    }
}

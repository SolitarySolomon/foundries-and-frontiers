using System;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Walks a villager who is leaving a hungry village off its claim, then takes them out
    /// of the world.
    ///
    /// **They walk.** Somebody who gives up on a village packs up and goes, and the rule
    /// here is that magic which moves a villager is not cheap: a person does not blink out
    /// of the square. They are already off the roster (VillageRegistry.StartDeparture),
    /// so no job, tether or bed holds them, and this task outranks the wander that would
    /// otherwise have them mill about.
    ///
    /// They are removed once they are past the claim's edge, or when the walk has gone on
    /// for PopulationConfig.DepartGiveUpSec, because a villager hemmed in by water or
    /// cliffs must not stand at the edge of the claim for ever. The removal is an
    /// expiry, not a death: no body, no drops, no death count.
    /// </summary>
    public class AiTaskVillagerDepart : FFTaskBase
    {
        private const string AttrLeaveX = "ffLeaveX";
        private const string AttrLeaveZ = "ffLeaveZ";

        private double startedAt;
        private double retryAt;
        private int tries;

        private const double RetryDelaySec = 4;

        /// <summary>Close enough to where they were heading to call it gone.</summary>
        private const double ArrivedBlocks = 4;

        public AiTaskVillagerDepart(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        protected override float ThinkIntervalSec => 2f;

        /// <summary>Always, observed or not: leaving is not something to do only while watched.</summary>
        protected override float ObservedRangeBlocks => -1;

        /// <summary>Where a leaver is heading, written when they set off.</summary>
        public static void SetDestination(FFVillager villager, int x, int z)
        {
            villager.WatchedAttributes.SetInt(AttrLeaveX, x);
            villager.WatchedAttributes.SetInt(AttrLeaveZ, z);
        }

        private bool TryDestination(out int x, out int z)
        {
            x = z = 0;
            var attrs = entity.WatchedAttributes;
            if (!attrs.HasAttribute(AttrLeaveX) || !attrs.HasAttribute(AttrLeaveZ)) return false;
            x = attrs.GetInt(AttrLeaveX);
            z = attrs.GetInt(AttrLeaveZ);
            return true;
        }

        protected override bool ShouldRun() => Villager != null && Villager.IsLeaving;

        protected override void OnStart()
        {
            // Out of bed first. The sleep task only unmounts in its own bid, which is never
            // asked while this holds the slot, so a leaver reloaded in a bed lay there until
            // the give-up and vanished from it.
            if (Villager.MountedOn != null) Villager.TryUnmount();

            startedAt = Now;
            retryAt = 0;
            tries = 0;
            OrderLeg();
        }

        protected override bool OnTick(float dt)
        {
            if (Villager == null || !Villager.IsLeaving) return false;

            bool haveDest = TryDestination(out int x, out int z);
            bool gone = !haveDest || HorizontalDistance(x, z) <= ArrivedBlocks;
            float giveUp = Math.Max(10f, FFConfig.Current.Population.DepartGiveUpSec);

            if (gone || Now - startedAt > giveUp)
            {
                Villager.CancelGoto();
                entity.Api.Logger.Notification(
                    "[F&F] {0} has left{1}.",
                    Villager.GivenName == "" ? "#" + entity.EntityId : Villager.GivenName,
                    gone ? "" : " (could not walk all the way out, and went anyway)");
                entity.Die(EnumDespawnReason.Expire);
                return false;
            }

            // A leg ended, arrived or failed, short of the destination: order the next.
            if (Villager.GotoTarget == null && Now >= retryAt)
            {
                retryAt = Now + RetryDelaySec;
                OrderLeg();
            }
            return true;
        }

        protected override void OnStop(bool cancelled) { }

        private double Now => entity.World.ElapsedMilliseconds / 1000.0;

        private double HorizontalDistance(int x, int z)
        {
            double dx = x + 0.5 - entity.Pos.X, dz = z + 0.5 - entity.Pos.Z;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>
        /// The whole way if it can be stood on, otherwise part of it. Each failed try
        /// shortens the leg, so a path that will not reach the far point in one search
        /// still makes progress toward it.
        /// </summary>
        private void OrderLeg()
        {
            if (!TryDestination(out int x, out int z)) return;
            tries++;

            double dx = x + 0.5 - entity.Pos.X, dz = z + 0.5 - entity.Pos.Z;
            double dist = Math.Sqrt(dx * dx + dz * dz);
            if (dist < 0.5) return;

            double leg = Math.Min(dist, 48.0 / Math.Min(4, tries));
            for (double d = leg; d >= 4; d -= 4)
            {
                int tx = (int)Math.Floor(entity.Pos.X + dx / dist * d);
                int tz = (int)Math.Floor(entity.Pos.Z + dz / dist * d);
                int y = Ground.StandableIn(entity.World.BlockAccessor, tx, tz);
                if (y <= 0) continue;

                Villager.OrderGoto(new BlockPos(tx, y, tz, 0), MoveSpeeds.Walk);
                return;
            }
        }
    }
}

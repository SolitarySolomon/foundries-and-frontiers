using System;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// A guard's working day (E12): walk the village from light to light, or street to
    /// street, and stand a while at each. Spotting and fighting are not here: the watch
    /// runs on the villager's own tick (FFVillager.Watch) and the fight is ffreact's.
    /// A guard makes nothing, which is the point: the ledger feeds them for being there.
    /// </summary>
    public class AiTaskVillagerGuard : FFTaskBase
    {
        protected override float ThinkIntervalSec => 2f;
        private BlockPos post;
        private double startedAt, arrivedAt, restUntil;
        private const double StandSec = 30, GiveUpSec = 90;

        public AiTaskVillagerGuard(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        private double Now => entity.World.ElapsedMilliseconds / 1000.0;

        protected override bool ShouldRun()
        {
            if (NotAWorker || !FFVillager.IsGuard(Villager.Trade) || Villager.VillageId == 0) return false;
            if (!FFConfig.Current.Guards.Enabled || Now < restUntil) return false;
            if (CurrentPhase() != EnumDayPhase.Work) return false;
            Village v = CachedRegistry?.Get(Villager.VillageId);
            return v != null && AiTaskVillagerReturnHome.WithinTether(v, entity.Pos.AsBlockPos);
        }

        protected override void OnStart()
        {
            Village v = CachedRegistry.Get(Villager.VillageId);
            post = PickPost(v);
            startedAt = Now;
            arrivedAt = -1;
            if (post == null) { restUntil = Now + 60; return; }
            Villager.OrderGoto(post, MoveSpeeds.Walk);
        }

        private BlockPos PickPost(Village v)
        {
            if (v == null) return null;
            var rand = entity.World.Rand;
            int x, z;
            if (v.Lights != null && v.Lights.Count > 0)
            {
                VillageLight l = v.Lights[rand.Next(v.Lights.Count)];
                x = l.X; z = l.Z;
            }
            else
            {
                // No lights yet: somewhere near the middle, where people are.
                x = v.CentreX + rand.Next(-12, 13);
                z = v.CentreZ + rand.Next(-12, 13);
            }
            int y = Ground.StandableIn(entity.World.BlockAccessor, x, z);
            if (y <= 0) return null;
            var p = new BlockPos(x, y, z, 0);
            return v.Contains(p) ? p : null;
        }

        protected override bool OnTick(float dt)
        {
            if (post == null || CurrentPhase() != EnumDayPhase.Work) return false;
            double dx = entity.Pos.X - (post.X + 0.5), dz = entity.Pos.Z - (post.Z + 0.5);
            if (dx * dx + dz * dz > 9)
            {
                if (Villager.GotoTarget == null || Now - startedAt > GiveUpSec)
                {
                    // Could not get there: stand down a while rather than retry at once.
                    Villager.CancelGoto();
                    restUntil = Now + 20;
                    return false;
                }
                return true;
            }
            if (arrivedAt < 0) { arrivedAt = Now; Villager.CancelGoto(); }
            return Now - arrivedAt < StandSec;
        }

        protected override void OnStop(bool cancelled) => post = null;

        public override string DebugLabel() => post == null ? "on guard" : "on guard at " + post.X + "," + post.Z;
    }
}

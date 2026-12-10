using System;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// A trader at home keeps the stall (E19): through the working day they stand beside the
    /// village's storehouse, where a player can find them to trade. Trading itself works
    /// wherever they are (VillageRegistry.Stall); this is so there is a place to look.
    /// Ends when the working day does, or when they are sent with a caravan.
    /// </summary>
    public class AiTaskVillagerStall : FFTaskBase
    {
        protected override float ThinkIntervalSec => 5f;
        private BlockPos spot;
        private double standDownUntil, lastGoto, tryingSince;

        public AiTaskVillagerStall(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        private double Now => entity.World.ElapsedMilliseconds / 1000.0;
        private Village Home => CachedRegistry?.Get(Villager?.VillageId ?? 0);

        protected override bool ShouldRun()
        {
            if (NotAWorker || Villager.Trade != EnumTrade.Trader || Villager.VillageId == 0) return false;
            if (!FFConfig.Current.Stall.Enabled || Now < standDownUntil) return false;
            if (CurrentPhase() != EnumDayPhase.Work) return false;
            // Something in hand goes home first: only the work tasks deliver.
            if (Villager.IsCarrying) return false;
            Village v = Home;
            if (v == null || !v.HasStorehouse) return false;
            spot = CachedRegistry?.StallSpotAtStore(v) ?? StallSpot(v);
            if (spot == null) { standDownUntil = Now + 300; return false; }
            return true;
        }

        /// <summary>Somewhere to stand on the same level beside the storehouse crate.</summary>
        private BlockPos StallSpot(Village v)
        {
            IBlockAccessor ba = entity.World.BlockAccessor;
            for (int r = 1; r <= 2; r++)
                foreach (BlockFacing f in BlockFacing.HORIZONTALS)
                {
                    int x = v.StorehouseX + f.Normali.X * r, z = v.StorehouseZ + f.Normali.Z * r;
                    int y = Ground.StandableIn(ba, x, z);
                    if (y > 0 && Math.Abs(y - v.StorehouseY) <= 1) return new BlockPos(x, y, z, 0);
                }
            return null;
        }

        protected override void OnStart()
        {
            lastGoto = tryingSince = Now;
            Villager.OrderGoto(spot, MoveSpeeds.Walk);
        }

        protected override bool OnTick(float dt)
        {
            if (NotAWorker || spot == null || CurrentPhase() != EnumDayPhase.Work) return false;
            double dx = entity.Pos.X - (spot.X + 0.5), dz = entity.Pos.Z - (spot.Z + 0.5);
            if (dx * dx + dz * dz <= 2.25) { Villager.CancelGoto(); tryingSince = Now; return true; }
            // Cannot get there: stop trying for a while rather than walk in place all day.
            if (Now - tryingSince > 90) { Villager.CancelGoto(); standDownUntil = Now + 300; return false; }
            if (Villager.GotoTarget == null && Now - lastGoto > 3)
            {
                lastGoto = Now;
                Villager.OrderGoto(spot, MoveSpeeds.Walk);
            }
            return true;
        }

        protected override void OnStop(bool cancelled) => spot = null;

        public override string DebugLabel() => spot == null ? "trader: stall" : "trader: at the stall by " + spot.X + "," + spot.Z;
    }
}

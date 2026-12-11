using System;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The preserver at work (E8, VillageRegistry.Preserving): walk to a barrel in the
    /// preserving house, work there Preserving.SecPerCrock over pace, and make a crock or seal
    /// food that would rot into one. Ends after each crock. With nothing to do they forage.
    /// </summary>
    public class AiTaskVillagerPreserver : FFTaskBase
    {
        protected override float ThinkIntervalSec => 5f;
        protected override float ObservedRangeBlocks => -1f;

        private BlockPos station;
        private bool atCuringHouse;
        private double startedAt, arrivedAt, standDownUntil;

        public AiTaskVillagerPreserver(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        private double Now => entity.World.ElapsedMilliseconds / 1000.0;
        private Village Home => CachedRegistry?.Get(Villager?.VillageId ?? 0);

        protected override bool ShouldRun()
        {
            if (NotAWorker || Villager.Trade != EnumTrade.Preserver || Villager.VillageId == 0) return false;
            if (!FFConfig.Current.Preserving.Spoil || Now < standDownUntil || CurrentPhase() != EnumDayPhase.Work) return false;
            Village v = Home;
            if (v == null || !AiTaskVillagerReturnHome.WithinTether(v, entity.Pos.AsBlockPos)) return false;
            return NearestStation(v, out _) != null;
        }

        private static bool IsCuring(VillageRegistry.PreserveJob j) => j == VillageRegistry.PreserveJob.Cure || j == VillageRegistry.PreserveJob.Smoke;

        /// <summary>
        /// The barrel for the job there is: a curing house barrel for meat, any preserver barrel
        /// for crocks. Meat with no curing house barrel loaded falls back to crock work.
        /// </summary>
        private BlockPos NearestStation(Village v, out bool atCuring)
        {
            atCuring = false;
            VillageRegistry.PreserveJob job = CachedRegistry.NextPreserveJob(v);
            if (job == VillageRegistry.PreserveJob.None) return null;
            if (IsCuring(job))
            {
                BlockPos c = Nearest(CachedRegistry.CuringStations(v));
                if (c != null) { atCuring = true; return c; }
                if (CachedRegistry.NextPreserveJob(v, curing: false) == VillageRegistry.PreserveJob.None) return null;
            }
            return Nearest(CachedRegistry.WorkshopStations(v, Villager.Trade));
        }

        private BlockPos Nearest(System.Collections.Generic.List<BlockPos> stations)
        {
            BlockPos best = null;
            double bestD = double.MaxValue;
            foreach (BlockPos p in stations)
            {
                double d = entity.Pos.SquareDistanceTo(p.X + 0.5, p.Y, p.Z + 0.5);
                if (d < bestD) { bestD = d; best = p; }
            }
            return best;
        }

        protected override void OnStart()
        {
            Village v = Home;
            station = v == null ? null : NearestStation(v, out atCuringHouse);
            startedAt = Now;
            arrivedAt = -1;
            if (station == null) { standDownUntil = Now + 60; return; }
            BlockPos stand = Beside(station);
            if (stand == null) { standDownUntil = Now + 300; station = null; return; }
            Villager.OrderGoto(stand, MoveSpeeds.Walk);
        }

        /// <summary>A spot beside the station a person can stand on, on its own floor.</summary>
        private BlockPos Beside(BlockPos at)
        {
            foreach (BlockFacing f in BlockFacing.HORIZONTALS)
            {
                int x = at.X + f.Normali.X, z = at.Z + f.Normali.Z;
                int y = Ground.StandableIn(entity.World.BlockAccessor, x, z);
                if (y > 0 && Math.Abs(y - at.Y) <= 1) return new BlockPos(x, y, z, 0);
            }
            return null;
        }

        protected override bool OnTick(float dt)
        {
            Village v = Home;
            if (v == null || station == null || CurrentPhase() != EnumDayPhase.Work) return false;

            double dx = entity.Pos.X - (station.X + 0.5), dz = entity.Pos.Z - (station.Z + 0.5);
            if (dx * dx + dz * dz > 4.0 || Math.Abs(entity.Pos.Y - station.Y) > 1.5)
            {
                if (Now - startedAt > FFConfig.Current.Work.GiveUpAfterSec || (Villager.GotoTarget == null && Now - startedAt > 3))
                {
                    Villager.CancelGoto();
                    standDownUntil = Now + 120;
                    return false;
                }
                return true;
            }

            if (arrivedAt < 0)
            {
                Villager.CancelGoto();
                arrivedAt = Now;
                entity.Pos.Yaw = (float)Math.Atan2(station.X + 0.5 - entity.Pos.X, station.Z + 0.5 - entity.Pos.Z);
            }

            float pace = Math.Max(0.1f, MyPace(v));
            if (Now - arrivedAt < FFConfig.Current.Preserving.SecPerCrock / pace) return true;

            // Meat only at the curing house's barrel; crocks at any.
            VillageRegistry.PreserveJob job = CachedRegistry.NextPreserveJob(v, atCuringHouse);
            string outcome = "nothing wanted any more";
            bool made = job != VillageRegistry.PreserveJob.None && CachedRegistry.DoPreserveJob(v, job, out outcome, atCuringHouse);

            if (made) FFLog.VillageVerbose(v, FFLog.Cat.Work, "{0} at the {1}: {2}.", Villager.LogName, FFVillager.TradeLabel(Villager.Trade) + "'s station", outcome);
            else
            {
                FFLog.VillageOnChange(v, FFLog.Cat.Work, "preserver", outcome, "{0}'s {1} cannot work: {2}.", v.Name, FFVillager.TradeLabel(Villager.Trade), outcome);
                standDownUntil = Now + 300;
            }
            return false;
        }

        protected override void OnStop(bool cancelled)
        {
            station = null;
            atCuringHouse = false;
        }

        public override string DebugLabel() => station == null ? "preserver" : "preserver: at work";
    }
}

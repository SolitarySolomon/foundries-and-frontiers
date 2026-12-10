using System;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The clothier and the leatherworker at work (E7a, VillageRegistry.Clothes): walk to a
    /// station in the trade's own workshop (a mannequin for the clothier, a tool rack for the
    /// leatherworker), work there <c>Clothes.SecPerPiece</c> over pace, and finish one garment
    /// for the clothes store, or for the leatherworker with no garment wanted, a leather jerkin
    /// for a guard with nothing on. Ends after each piece. With nothing wanted they forage.
    /// </summary>
    public class AiTaskVillagerTailor : FFTaskBase
    {
        protected override float ThinkIntervalSec => 5f;
        protected override float ObservedRangeBlocks => -1f;

        private BlockPos station;
        private double startedAt, arrivedAt, standDownUntil;

        public AiTaskVillagerTailor(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        private double Now => entity.World.ElapsedMilliseconds / 1000.0;
        private Village Home => CachedRegistry?.Get(Villager?.VillageId ?? 0);

        protected override bool ShouldRun()
        {
            if (NotAWorker || !VillageRegistry.IsGarmentMaker(Villager.Trade) || Villager.VillageId == 0) return false;
            if (!FFConfig.Current.Clothes.Enabled || Now < standDownUntil || CurrentPhase() != EnumDayPhase.Work) return false;
            Village v = Home;
            if (v == null || !AiTaskVillagerReturnHome.WithinTether(v, entity.Pos.AsBlockPos)) return false;
            if (NearestStation(v) == null) return false;
            return NextJob(v) != null;
        }

        /// <summary>A garment of this maker's kind, or for the leatherworker a guard's jerkin.</summary>
        private Item NextJob(Village v)
            => CachedRegistry.NextGarmentJob(v, Villager.Trade)
               ?? (Villager.Trade == EnumTrade.Tanner ? CachedRegistry.NextArmourJob(v, EnumTrade.Tanner) : null);

        private BlockPos NearestStation(Village v)
        {
            BlockPos best = null;
            double bestD = double.MaxValue;
            foreach (BlockPos p in CachedRegistry.WorkshopStations(v, Villager.Trade))
            {
                double d = entity.Pos.SquareDistanceTo(p.X + 0.5, p.Y, p.Z + 0.5);
                if (d < bestD) { bestD = d; best = p; }
            }
            return best;
        }

        protected override void OnStart()
        {
            Village v = Home;
            station = v == null ? null : NearestStation(v);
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
            if (Now - arrivedAt < FFConfig.Current.Clothes.SecPerPiece / pace) return true;

            string outcome = null;
            bool made = false;
            Item garment = CachedRegistry.NextGarmentJob(v, Villager.Trade);
            if (garment != null) made = CachedRegistry.MakeGarment(v, Villager.Trade, garment, out outcome);
            else if (Villager.Trade == EnumTrade.Tanner && CachedRegistry.NextArmourJob(v, EnumTrade.Tanner) is Item jerkin)
                made = CachedRegistry.SmithMakeArmour(v, jerkin, out outcome, EnumTrade.Tanner);
            else outcome = "nothing wanted any more";

            if (made) FFLog.VillageVerbose(v, FFLog.Cat.Work, "{0} at the {1}: {2}.", Villager.LogName, FFVillager.TradeLabel(Villager.Trade) + "'s station", outcome);
            else
            {
                FFLog.VillageOnChange(v, FFLog.Cat.Work, "tailor" + Villager.Trade, outcome, "{0}'s {1} cannot work: {2}.", v.Name, FFVillager.TradeLabel(Villager.Trade), outcome);
                standDownUntil = Now + 300;
            }
            return false;
        }

        protected override void OnStop(bool cancelled)
        {
            station = null;
        }

        public override string DebugLabel() => station == null ? FFVillager.TradeLabel(Villager?.Trade ?? EnumTrade.Clothier) : FFVillager.TradeLabel(Villager.Trade) + ": at work";
    }
}

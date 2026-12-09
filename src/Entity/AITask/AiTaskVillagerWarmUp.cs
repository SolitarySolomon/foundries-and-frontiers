using System;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// A cold villager goes indoors to warm up (E10). By the engine's own sum, which
    /// FFVillager.Warmth reproduces, anyone awake in an enclosed room gains at least one
    /// degree an hour, doubled to two because it is over half a degree; so a worker who
    /// has cooled to WarmUpBelow under normal spends about an hour at home and goes back
    /// out. Their home is the room their bed is in. With no bed in a room there is
    /// nowhere to go, and that villager's cold days count towards leaving.
    /// </summary>
    public class AiTaskVillagerWarmUp : FFTaskBase
    {
        protected override float ThinkIntervalSec => 3f;
        private BlockPos target;
        private double startedAt, restUntil;
        private const double GiveUpSec = 120, MaxStaySec = 240;
        private bool arrived;
        private double arrivedAt, nearBedSince;

        public AiTaskVillagerWarmUp(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        private double Now => entity.World.ElapsedMilliseconds / 1000.0;

        protected override bool ShouldRun()
        {
            var cfg = FFConfig.Current.Warmth;
            if (Villager == null || !cfg.Enabled || Villager.VillageId == 0 || Now < restUntil) return false;
            if (CurrentPhase() == EnumDayPhase.Sleep) return false;
            if (FFVillager.NormalBodyTemp - Villager.BodyTemperature < cfg.WarmUpBelow) return false;
            if (Villager.WarmthInRoom) return false;
            return WarmRoomBed() != null;
        }

        /// <summary>Their bed, if it stands in an enclosed room.</summary>
        private BlockPos WarmRoomBed()
        {
            Village v = CachedRegistry?.Get(Villager.VillageId);
            VillageFacility bed = v == null ? null : VillageRegistry.BedOf(v, entity.EntityId);
            if (bed == null) return null;
            var pos = new BlockPos(bed.X, bed.Y, bed.Z, 0);
            if (entity.World.BlockAccessor.GetChunkAtBlockPos(pos) == null) return null;
            FFVillager.HeatAt(entity.Api, pos, bed.X + 0.5, bed.Y + 0.9, bed.Z + 0.5, out bool inRoom);
            return inRoom ? pos : null;
        }

        protected override void OnStart()
        {
            target = WarmRoomBed();
            startedAt = Now;
            arrived = false;
            nearBedSince = -1;
            if (target == null) { restUntil = Now + 60; return; }
            Villager.OrderGoto(target, MoveSpeeds.Walk);
        }

        protected override bool OnTick(float dt)
        {
            if (target == null || CurrentPhase() == EnumDayPhase.Sleep) return false;
            var cfg = FFConfig.Current.Warmth;
            if (!arrived)
            {
                // In the room by the game's own test, not near the bed: a doorway is near
                // the bed in a small hovel, and standing in it holds the room open.
                // A fresh reading where they stand: the stored one is up to ten seconds old.
                FFVillager.HeatAt(entity.Api, entity.Pos.AsBlockPos, entity.Pos.X, entity.Pos.Y + 0.9, entity.Pos.Z, out bool inRoomNow);
                if (inRoomNow)
                {
                    arrived = true;
                    arrivedAt = Now;
                    Villager.CancelGoto();
                    return true;
                }
                if (entity.Pos.SquareDistanceTo(target.ToVec3d().Add(0.5, 0, 0.5)) < 4)
                {
                    // By the bed and the reading still says outside: give it one warmth
                    // reading's time, then let it be.
                    if (nearBedSince < 0) nearBedSince = Now;
                    else if (Now - nearBedSince > FFConfig.Current.Warmth.IntervalSec * 2 + 2)
                    {
                        Villager.CancelGoto();
                        restUntil = Now + 300;
                        return false;
                    }
                }
                bool nearBed = entity.Pos.SquareDistanceTo(target.ToVec3d().Add(0.5, 0, 0.5)) < 4;
                if ((Villager.GotoTarget == null && !nearBed) || Now - startedAt > GiveUpSec)
                {
                    Villager.CancelGoto();
                    restUntil = Now + 120;
                    return false;
                }
                return true;
            }
            // Warm again, or long enough: back to work. A stay is capped so a room that
            // does not warm them (the room test said yes at the bed, not where they stand)
            // cannot hold them all day.
            if (FFVillager.NormalBodyTemp - Villager.BodyTemperature <= 1f) return false;
            if (Now - arrivedAt > MaxStaySec) { restUntil = Now + 60; return false; }
            return true;
        }

        protected override void OnStop(bool cancelled) => target = null;

        public override string DebugLabel() => "warming up indoors";
    }
}

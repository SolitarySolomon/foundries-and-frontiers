using System;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// A badly wounded villager lies up in the infirmary (E14, VillageRegistry.Infirmary).
    /// From <c>Wounds.ConvalesceAbove</c> they leave work in waking hours, walk to a free straw
    /// bed, lie on it, and stay until the wound is down to half that, healing
    /// <c>Wounds.InfirmaryRate</c> times as fast while they lie there. Bed time is the bed's,
    /// not the infirmary's: at night they go home to sleep and come back in the morning
    /// (<see cref="FFVillager.LyingUp"/> keeps the stay open until the wound is down to half).
    /// With no infirmary, or every bed taken, they carry on working wounded as before.
    /// </summary>
    public class AiTaskVillagerConvalesce : FFTaskBase
    {
        protected override float ThinkIntervalSec => 5f;

        /// <summary>Villages must keep working whether or not a player is watching.</summary>
        protected override float ObservedRangeBlocks => -1f;

        private BlockPos bed;
        private double startedAt, restUntil, lastReckon;
        private bool lying;
        private const double ReckonEverySec = 10, StandDownSec = 120;

        public AiTaskVillagerConvalesce(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        private double Now => entity.World.ElapsedMilliseconds / 1000.0;
        private Village Home => CachedRegistry?.Get(Villager?.VillageId ?? 0);

        protected override bool ShouldRun()
        {
            var cfg = FFConfig.Current.Wounds;
            if (Villager == null || !cfg.Enabled || Villager.VillageId == 0 || Now < restUntil) return false;
            if (CurrentPhase() == EnumDayPhase.Sleep) return false;
            // The wound is otherwise reckoned once a day: bring it up to date before judging it.
            if (Villager.Wound > 0) Villager.HealWoundSoFar();
            if (Villager.LyingUp && Villager.Wound < cfg.ConvalesceAbove / 2f) Villager.LyingUp = false;
            float from = Villager.LyingUp ? cfg.ConvalesceAbove / 2f : cfg.ConvalesceAbove;
            if (Villager.Wound < from || Villager.IsThreatened || Villager.IsLeaving) return false;
            Village v = Home;
            if (v == null || !AiTaskVillagerReturnHome.WithinTether(v, entity.Pos.AsBlockPos)) return false;
            return CachedRegistry.FreeInfirmaryBed(v, Villager) != null;
        }

        protected override void OnStart()
        {
            Village v = Home;
            bed = v == null ? null : CachedRegistry.FreeInfirmaryBed(v, Villager);
            startedAt = Now;
            lying = false;
            if (bed == null) { restUntil = Now + StandDownSec; return; }
            CachedRegistry.ClaimInfirmaryBed(bed, Villager);
            Villager.LyingUp = true;
            // Straw bedding is a full block: the patient lies on top of it, so walk to the space above.
            Villager.OrderGoto(bed.UpCopy(), MoveSpeeds.Walk);
        }

        protected override bool OnTick(float dt)
        {
            var cfg = FFConfig.Current.Wounds;
            if (bed == null || Villager.IsThreatened || CurrentPhase() == EnumDayPhase.Sleep) return false;
            // The bed must still be there.
            if (entity.World.BlockAccessor.GetBlock(bed)?.Code?.Path?.Contains("strawbedding") != true)
            {
                restUntil = Now + StandDownSec;
                return false;
            }

            if (!lying)
            {
                // At the bed: beside it on its floor, or already on top. The walker calls a walk
                // done about a block short of the last cell, so it never puts anyone on the bed
                // itself; the last step up is taken here.
                double dx = entity.Pos.X - (bed.X + 0.5), dz = entity.Pos.Z - (bed.Z + 0.5);
                bool atBed = dx * dx + dz * dz <= 1.5 * 1.5 && entity.Pos.Y >= bed.Y - 0.2 && entity.Pos.Y < bed.Y + 1.6;
                if (!atBed)
                {
                    if (Now - startedAt > FFConfig.Current.Work.GiveUpAfterSec || (Villager.GotoTarget == null && Now - startedAt > 3))
                    {
                        Villager.CancelGoto();
                        restUntil = Now + StandDownSec;
                        FFLog.Info(FFLog.Cat.Work, "{0} could not get to an infirmary bed at {1}.", Villager.LogName, bed);
                        return false;
                    }
                    return true;
                }
                Villager.CancelGoto();
                // One step, from the floor beside it onto a block-high straw bed.
                if (entity.Pos.Y < bed.Y + 0.9) entity.TeleportToDouble(bed.X + 0.5, bed.Y + 1, bed.Z + 0.5);
                Villager.HealWoundSoFar();   // the walk there heals at the plain rate
                Villager.Convalescing = true;
                lying = true;
                lastReckon = Now;
                entity.AnimManager?.StartAnimation("sleep");
                Village v = Home;
                if (v != null) FFLog.VillageVerbose(v, FFLog.Cat.People, "{0} is lying up in the infirmary ({1:0}% hurt).", Villager.LogName, Villager.Wound * 100);
                return true;
            }

            if (Now - lastReckon >= ReckonEverySec)
            {
                lastReckon = Now;
                Villager.HealWoundSoFar();
            }
            return Villager.Wound >= cfg.ConvalesceAbove / 2f;
        }

        protected override void OnStop(bool cancelled)
        {
            if (lying)
            {
                Villager.HealWoundSoFar();   // the time on the bed at the infirmary rate
                Villager.Convalescing = false;
                entity.AnimManager?.StopAnimation("sleep");
            }
            Villager.Convalescing = false;
            if (!lying && bed != null) Villager.CancelGoto();   // stopped on the way: do not keep walking there
            CachedRegistry?.ReleaseInfirmaryBed(Villager);
            if (Villager.Wound < FFConfig.Current.Wounds.ConvalesceAbove / 2f) Villager.LyingUp = false;
            if (lying && Villager.Wound < FFConfig.Current.Wounds.ConvalesceAbove / 2f)
            {
                Village v = Home;
                if (v != null) FFLog.VillageVerbose(v, FFLog.Cat.People, "{0} is up from the infirmary.", Villager.LogName);
            }
            lying = false;
            bed = null;
        }

        public override string DebugLabel() => bed == null ? "convalescing" : lying ? "lying up in the infirmary" : "going to the infirmary";
    }
}

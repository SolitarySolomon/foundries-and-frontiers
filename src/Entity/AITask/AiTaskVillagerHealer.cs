using System;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The healer's round (BUILD_ORDER E14). Walks to the nearest loaded villager of the
    /// village with a wound nobody has tended today, tends it, and ends; the AI manager offers
    /// it again while there is someone to see. A tended wound heals
    /// <see cref="FFConfig.WoundConfig.TendedRate"/> times as fast for a day.
    ///
    /// The healer walks there because the faster healing is a person going to a person:
    /// magic that moves a villager is not cheap. With nobody hurt, the healer forages.
    /// </summary>
    public class AiTaskVillagerHealer : FFTaskBase
    {
        protected override float ThinkIntervalSec => 4f;

        private const float ReachBlocks = 2.5f;
        private const double StandDownSec = 60;
        private const double TendSec = 6;

        private FFVillager patient;
        private double startedWalkAt, tendingSince, standDownUntil, lastOrderAt;
        private Vec3d orderedTo;

        /// <summary>Patients the healer could not reach, and the day; skipped until tomorrow.</summary>
        private readonly System.Collections.Generic.Dictionary<long, double> unreachable = new System.Collections.Generic.Dictionary<long, double>();

        public AiTaskVillagerHealer(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        private double Now => entity.World.ElapsedMilliseconds / 1000.0;

        protected override bool ShouldRun()
        {
            if (NotAWorker || Villager.Trade != EnumTrade.Healer || Villager.VillageId == 0) return false;
            if (!FFConfig.Current.Wounds.Enabled) return false;
            if (CurrentPhase() != EnumDayPhase.Work || Now < standDownUntil) return false;
            Village village = CachedRegistry?.Get(Villager.VillageId);
            if (village == null || !AiTaskVillagerReturnHome.WithinTether(village, entity.Pos.AsBlockPos)) return false;
            return NextPatient(village) != null;
        }

        /// <summary>The nearest loaded villager of this village with an untended wound, inside the tether.</summary>
        private FFVillager NextPatient(Village village)
        {
            double nowDays = entity.World.Calendar.TotalDays, today = Math.Floor(nowDays);
            FFVillager best = null;
            double bestD = double.MaxValue;
            foreach (FFVillager m in CachedRegistry.LoadedMembers(village.Id))
            {
                if (m == null || m == Villager || !m.Alive || m.Wound <= 0) continue;
                if (m.State != EnumEntityState.Active || m.IsLeaving || m.IsThreatened) continue;
                if (m.WoundTendedDay >= 0 && nowDays - m.WoundTendedDay < 1) continue;
                if (unreachable.TryGetValue(m.EntityId, out double failedDay) && failedDay >= today) continue;
                if (!AiTaskVillagerReturnHome.WithinTether(village, m.Pos.AsBlockPos)) continue;
                double d = m.Pos.SquareDistanceTo(entity.Pos);
                if (d < bestD) { bestD = d; best = m; }
            }
            return best;
        }

        protected override void OnStart()
        {
            Village village = CachedRegistry?.Get(Villager.VillageId);
            patient = village == null ? null : NextPatient(village);
            tendingSince = -1;
            startedWalkAt = Now;
            if (patient != null) WalkToPatient();
            else standDownUntil = Now + StandDownSec;
        }

        private void WalkToPatient()
        {
            orderedTo = patient.Pos.XYZ.Clone();
            lastOrderAt = Now;
            Villager.OrderGoto(patient.Pos.AsBlockPos, MoveSpeeds.Walk);
        }

        protected override bool OnTick(float dt)
        {
            if (patient == null || !patient.Alive || patient.Wound <= 0) return false;
            if (patient.State != EnumEntityState.Active || patient.IsLeaving || patient.IsThreatened) return false;
            if (CurrentPhase() != EnumDayPhase.Work) return false;

            double d2 = patient.Pos.SquareDistanceTo(entity.Pos);
            if (d2 > ReachBlocks * ReachBlocks)
            {
                tendingSince = -1;
                if (Now - startedWalkAt > FFConfig.Current.Work.GiveUpAfterSec)
                {
                    Villager.CancelGoto();
                    standDownUntil = Now + StandDownSec;
                    unreachable[patient.EntityId] = Math.Floor(entity.World.Calendar.TotalDays);
                    FFLog.Info(FFLog.Cat.Work, "{0} could not get to {1} to tend them.", Villager.LogName, patient.LogName);
                    return false;
                }
                // A patient walks about. Follow them, but not on every tick.
                bool moved = orderedTo == null || patient.Pos.XYZ.SquareDistanceTo(orderedTo) > 9;
                if ((Villager.GotoTarget == null || moved) && Now - lastOrderAt > 2)
                {
                    // Following someone who walks off is not failing to reach them: the
                    // give-up clock runs from the last time they moved on.
                    if (moved) startedWalkAt = Now;
                    WalkToPatient();
                }
                return true;
            }

            Villager.CancelGoto();
            if (tendingSince < 0)
            {
                tendingSince = Now;
                entity.AnimManager?.StartAnimation("hurt");
                return true;
            }
            if (Now - tendingSince < TendSec / MyPace(CachedRegistry?.Get(Villager.VillageId))) return true;

            // Heal what has healed so far at the old rate, then start the tended day.
            patient.HealWoundSoFar();
            patient.WoundTendedDay = entity.World.Calendar.TotalDays;
            Village village = CachedRegistry?.Get(Villager.VillageId);
            if (village != null)
                FFLog.VillageVerbose(village, FFLog.Cat.People, "{0} tended {1}'s wound ({2:0}% hurt).",
                    Villager.LogName, patient.LogName, patient.Wound * 100);
            return false;
        }

        protected override void OnStop(bool cancelled)
        {
            patient = null;
            orderedTo = null;
        }

        public override string DebugLabel()
            => patient == null ? "healer: looking for the hurt" : "healer: tending " + patient.LogName;
    }
}

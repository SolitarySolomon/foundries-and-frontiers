using System;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The fire tender's round (BUILD_ORDER E9): walk to the nearest of the village's lights
    /// that is planned, burned out or gone, and set a lit torch there, paid for from the
    /// store. Ends after each light; the AI manager offers it again while one is dark.
    /// Every light is walked to: a torch in the right place is a person who put it there.
    /// </summary>
    public class AiTaskVillagerFireTender : FFTaskBase
    {
        protected override float ThinkIntervalSec => 4f;

        /// <summary>Lights burn out whether or not anyone is watching, and are relit the same way.</summary>
        protected override float ObservedRangeBlocks => -1f;

        private const float ReachBlocks = 3f;
        private const double StandDownSec = 120;

        private VillageLight target;
        private double startedWalkAt, standDownUntil, arrivedAt;
        private int retries;

        public AiTaskVillagerFireTender(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        private double Now => entity.World.ElapsedMilliseconds / 1000.0;
        private Village Home => CachedRegistry?.Get(Villager?.VillageId ?? 0);

        protected override bool ShouldRun()
        {
            if (NotAWorker || Villager.Trade != EnumTrade.FireTender || Villager.VillageId == 0) return false;
            if (!FFConfig.Current.Lights.Enabled || Now < standDownUntil) return false;
            if (CurrentPhase() == EnumDayPhase.Sleep) return false;
            Village village = Home;
            if (village == null || village.Lights == null || village.Lights.Count == 0) return false;
            if (!AiTaskVillagerReturnHome.WithinTether(village, entity.Pos.AsBlockPos)) return false;
            BlockPos me = entity.Pos.AsBlockPos;
            if (CachedRegistry.NextLight(village, me.X, me.Z) == null) return false;
            // A broke village is not worth the walk to find out it is still broke.
            if (!CachedRegistry.CanAffordTorch(village)) { standDownUntil = Now + StandDownSec; return false; }
            return true;
        }

        protected override void OnStart()
        {
            Village village = Home;
            BlockPos me = entity.Pos.AsBlockPos;
            target = village == null ? null : CachedRegistry.NextLight(village, me.X, me.Z);
            retries = 0;
            arrivedAt = -1;
            startedWalkAt = Now;
            if (target != null) WalkTo();
            else standDownUntil = Now + StandDownSec;
        }

        private void WalkTo()
        {
            int y = Ground.StandableIn(entity.World.BlockAccessor, target.X, target.Z);
            if (y <= 0) y = target.Y;
            Villager.OrderGoto(new BlockPos(target.X, y, target.Z, 0), MoveSpeeds.Walk);
        }

        protected override bool OnTick(float dt)
        {
            Village village = Home;
            if (village == null || target == null) return false;
            if (CurrentPhase() == EnumDayPhase.Sleep) return false;

            double dx = entity.Pos.X - (target.X + 0.5), dz = entity.Pos.Z - (target.Z + 0.5);
            if (dx * dx + dz * dz > ReachBlocks * ReachBlocks)
            {
                if (Now - startedWalkAt > FFConfig.Current.Work.GiveUpAfterSec) { GiveUp(village, "could not get there in time"); return false; }
                if (Villager.GotoTarget == null)
                {
                    if (++retries > 3) { GiveUp(village, Villager.LastGotoResult ?? "no way there"); return false; }
                    WalkTo();
                }
                return true;
            }

            Villager.CancelGoto();
            if (arrivedAt < 0) { arrivedAt = Now; entity.AnimManager?.StartAnimation("hurt"); return true; }
            if (Now - arrivedAt < 2.0 / MyPace(village)) return true;

            if (CachedRegistry.TryLight(village, target, out string why))
            {
                FFLog.VillageVerbose(village, FFLog.Cat.Work, "{0} lit the torch at {1},{2},{3}.", Villager.LogName, target.X, target.Y, target.Z);
                return false;
            }
            if (why == "already burning" || why == "something else stands there" || why == "nothing to stand on"
                || why == "claimed land" || why == "the spot is no longer free" || why == "raining" || why == "its torch keeps being taken") return false;

            // Short of stores or no torch at all: it will be the same next time.
            FFLog.VillageOnChange(village, FFLog.Cat.Work, "lighting", why ?? "unknown",
                "{0} cannot light its streets: {1}.", village.Name, why ?? "no reason given");
            standDownUntil = Now + StandDownSec;
            return false;
        }

        private void GiveUp(Village village, string why)
        {
            Villager.CancelGoto();
            // That light is left a while; the round goes on to the others.
            if (target != null) target.SkipUntil = Now + 600;
            standDownUntil = Now + 10;
            FFLog.Info(FFLog.Cat.Work, "{0} gave up on the light at {1},{2}: {3}.", Villager.LogName, target?.X, target?.Z, why);
        }

        protected override void OnStop(bool cancelled) => target = null;

        public override string DebugLabel()
            => target == null ? "fire tender: on the round" : "fire tender: light at " + target.X + "," + target.Z;
    }
}

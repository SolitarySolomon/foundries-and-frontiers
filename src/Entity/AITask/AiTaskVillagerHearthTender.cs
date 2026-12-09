using System;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The fire tender's other round (E9): on a cold day, walk to each of the village's
    /// firepits that is low or out, load it with firewood from the store and light it.
    /// Ends after each hearth. Listed before the street round, so warmth comes first.
    /// </summary>
    public class AiTaskVillagerHearthTender : FFTaskBase
    {
        protected override float ThinkIntervalSec => 4f;
        protected override float ObservedRangeBlocks => -1f;
        private VillageLight target;
        private double startedAt, arrivedAt, standDownUntil;

        public AiTaskVillagerHearthTender(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        private double Now => entity.World.ElapsedMilliseconds / 1000.0;
        private Village Home => CachedRegistry?.Get(Villager?.VillageId ?? 0);

        protected override bool ShouldRun()
        {
            if (NotAWorker || Villager.Trade != EnumTrade.FireTender || Villager.VillageId == 0) return false;
            if (!FFConfig.Current.Lights.Enabled || Now < standDownUntil) return false;
            if (CurrentPhase() == EnumDayPhase.Sleep) return false;
            Village v = Home;
            if (v == null || (v.HearthsFound && v.Hearths.Count == 0) || !CachedRegistry.ColdEnoughForFires(v)) return false;
            if (!AiTaskVillagerReturnHome.WithinTether(v, entity.Pos.AsBlockPos)) return false;
            BlockPos me = entity.Pos.AsBlockPos;
            return CachedRegistry.NextHearth(v, me.X, me.Z) != null;
        }

        protected override void OnStart()
        {
            Village v = Home;
            BlockPos me = entity.Pos.AsBlockPos;
            target = v == null ? null : CachedRegistry.NextHearth(v, me.X, me.Z);
            startedAt = Now;
            arrivedAt = -1;
            if (target == null) { standDownUntil = Now + 60; return; }
            // Beside the pit, not on it: a lit pit burns whoever stands in it (BlockFirepit.OnEntityInside).
            BlockPos stand = null;
            foreach (BlockFacing f in BlockFacing.HORIZONTALS)
            {
                int sx = target.X + f.Normali.X, sz = target.Z + f.Normali.Z;
                int sy = Ground.StandableIn(entity.World.BlockAccessor, sx, sz);
                if (sy > 0 && Math.Abs(sy - target.Y) <= 1) { stand = new BlockPos(sx, sy, sz, 0); break; }
            }
            if (stand == null) { target.SkipUntil = Now + 600; target = null; standDownUntil = Now + 10; return; }
            Villager.OrderGoto(stand, MoveSpeeds.Walk);
        }

        protected override bool OnTick(float dt)
        {
            Village v = Home;
            if (v == null || target == null || CurrentPhase() == EnumDayPhase.Sleep) return false;
            double dx = entity.Pos.X - (target.X + 0.5), dz = entity.Pos.Z - (target.Z + 0.5);
            // Same floor, not through a wall from the street or the room above.
            if (dx * dx + dz * dz > 6.25 || Math.Abs(entity.Pos.Y - target.Y) > 1.5)
            {
                if (Now - startedAt > FFConfig.Current.Work.GiveUpAfterSec || (Villager.GotoTarget == null && Now - startedAt > 3))
                {
                    Villager.CancelGoto();
                    target.SkipUntil = Now + 600;
                    standDownUntil = Now + 10;
                    return false;
                }
                return true;
            }
            Villager.CancelGoto();
            if (arrivedAt < 0) { arrivedAt = Now; entity.AnimManager?.StartAnimation("hurt"); return true; }
            if (Now - arrivedAt < 2.0 / MyPace(v)) return true;

            if (CachedRegistry.TryFeedHearth(v, target, out string why))
                FFLog.VillageVerbose(v, FFLog.Cat.Work, "{0} fed the fire at {1},{2},{3}.", Villager.LogName, target.X, target.Y, target.Z);
            else if (why != null && why.StartsWith("short of"))
            {
                FFLog.VillageOnChange(v, FFLog.Cat.Work, "hearths", why, "{0} cannot feed its fires: {1}.", v.Name, why);
                standDownUntil = Now + 300;
            }
            else target.SkipUntil = Now + 600;
            return false;
        }

        protected override void OnStop(bool cancelled) => target = null;

        public override string DebugLabel() => target == null ? "fire tender: hearths" : "fire tender: fire at " + target.X + "," + target.Z;
    }
}

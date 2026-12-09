using System;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// A builder with nothing to build paves the village's queued street columns
    /// (BUILD_ORDER D3). Walks to the nearest queued column, paves the queued ones within
    /// reach a few seconds apart, and ends; the AI manager offers it again while there is
    /// paving to do. Below the builder, so a site always comes first.
    ///
    /// Every column is a block placed in the world, so it is walked to: the rule is that
    /// magic in a ledger is cheap and magic that moves a villager is not.
    /// </summary>
    public class AiTaskVillagerPaver : FFTaskBase
    {
        protected override float ThinkIntervalSec => 3f;

        /// <summary>Streets are built whether or not anyone is watching, like buildings.</summary>
        protected override float ObservedRangeBlocks => -1f;

        private const float ReachBlocks = 3.5f;
        private const double StandDownSec = 120;

        private (int X, int Z)? target;
        private double startedWalkAt, nextAt, standDownUntil;
        private int pavedThisVisit, retries;

        public AiTaskVillagerPaver(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        private double Now => entity.World.ElapsedMilliseconds / 1000.0;

        private Village Home => CachedRegistry?.Get(Villager?.VillageId ?? 0);

        protected override bool ShouldRun()
        {
            if (NotAWorker || Villager.Trade != EnumTrade.Builder || Villager.VillageId == 0) return false;
            if (!FFConfig.Current.Streets.Enabled) return false;
            if (CurrentPhase() != EnumDayPhase.Work || Now < standDownUntil) return false;

            Village village = Home;
            if (village == null || village.StreetQueue.Count == 0) return false;
            if (!AiTaskVillagerReturnHome.WithinTether(village, entity.Pos.AsBlockPos)) return false;

            // A site waiting for a builder is the builder task's, not this one's.
            if (CachedRegistry.OpenSiteFor(village, entity.EntityId) != null) return false;

            // Something actually in reach of being walked to: a queue all in unloaded
            // ground started and ended this task every think.
            BlockPos me = entity.Pos.AsBlockPos;
            return CachedRegistry.NextStreetColumn(village, me.X, me.Z) != null;
        }

        protected override void OnStart()
        {
            Village village = Home;
            BlockPos me = entity.Pos.AsBlockPos;
            target = village == null ? null : CachedRegistry.NextStreetColumn(village, me.X, me.Z);
            pavedThisVisit = 0;
            retries = 0;
            nextAt = 0;
            startedWalkAt = Now;
            if (target != null) WalkTo(target.Value);
            else standDownUntil = Now + StandDownSec;
        }

        private void WalkTo((int X, int Z) c)
        {
            int y = Ground.StandableIn(entity.World.BlockAccessor, c.X, c.Z);
            if (y <= 0) y = entity.Pos.AsBlockPos.Y;
            Villager.OrderGoto(new BlockPos(c.X, y, c.Z, 0), MoveSpeeds.Walk);
        }

        protected override bool OnTick(float dt)
        {
            Village village = Home;
            if (village == null || target == null) return false;
            if (CurrentPhase() != EnumDayPhase.Work) return false;

            (int tx, int tz) = target.Value;
            double ddx = entity.Pos.X - (tx + 0.5), ddz = entity.Pos.Z - (tz + 0.5);
            if (ddx * ddx + ddz * ddz > ReachBlocks * ReachBlocks)
            {
                if (Now - startedWalkAt > FFConfig.Current.Work.GiveUpAfterSec)
                {
                    GiveUp(village, "could not get to it in time");
                    return false;
                }
                if (Villager.GotoTarget == null)
                {
                    if (++retries > 3) { GiveUp(village, Villager.LastGotoResult ?? "no way there"); return false; }
                    WalkTo(target.Value);
                }
                return true;
            }

            Villager.CancelGoto();
            if (Now < nextAt) return true;

            if (pavedThisVisit >= Math.Max(1, FFConfig.Current.Streets.ColumnsPerVisit)) return false;

            // The queued column in reach nearest to where they stand.
            BlockPos me = entity.Pos.AsBlockPos;
            var next = CachedRegistry.NextStreetColumn(village, me.X, me.Z);
            if (next == null) return false;
            (int nx, int nz) = next.Value;

            // Measured the way the arrival test above measures it, so a column that test
            // called in reach is never sent off on a new walk to itself.
            double ndx = entity.Pos.X - (nx + 0.5), ndz = entity.Pos.Z - (nz + 0.5);
            if (ndx * ndx + ndz * ndz > ReachBlocks * ReachBlocks)
            {
                // Out of reach: walk on to it, as a new leg.
                target = next;
                startedWalkAt = Now;
                retries = 0;
                WalkTo(next.Value);
                return true;
            }

            entity.AnimManager?.StartAnimation("hurt");
            if (CachedRegistry.TryPave(village, nx, nz, out string why))
            {
                pavedThisVisit++;
                nextAt = Now + FFConfig.Current.Streets.SecondsPerColumn / MyPace(village);
                return true;
            }

            // Dropped from the queue (cannot be paved here) is fine: go on. Anything else
            // (short of stores, no street block, no price) will be the same next time.
            if (why != null && why.StartsWith(VillageRegistry.PaveDropped))
            {
                nextAt = Now + 0.5;
                return true;
            }
            FFLog.VillageOnChange(village, FFLog.Cat.Build, "paving", why ?? "unknown",
                "{0} cannot pave its streets: {1}.", village.Name, why ?? "no reason given");
            standDownUntil = Now + StandDownSec;
            return false;
        }

        private void GiveUp(Village village, string why)
        {
            Villager.CancelGoto();
            standDownUntil = Now + StandDownSec;
            if (target != null)
            {
                // Not dropped at once, since a shut door or someone in the way passes, but
                // dropped after a few misses (the paver picks the nearest column, so one it
                // cannot reach would be picked again after every stand-down).
                CachedRegistry.NoteUnreachableStreet(village, target.Value.X, target.Value.Z);
                FFLog.Info(FFLog.Cat.Work, "{0} gave up paving at {1},{2}: {3}.", Villager.LogName, target.Value.X, target.Value.Z, why);
            }
        }

        protected override void OnStop(bool cancelled)
        {
            target = null;
        }

        public override string DebugLabel()
            => target == null ? "builder: paving" : "builder: paving at " + target.Value.X + "," + target.Value.Z + " (" + pavedThisVisit + " done)";
    }
}

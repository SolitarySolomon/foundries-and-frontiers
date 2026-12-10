using System;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The smith at work (E6): walk to the village's anvil, hammer at it, and finish one metal
    /// tool, which is paid for from the ledger and put on the rack. Ends after each tool, so
    /// the AI manager can offer something more urgent between them. Only for a tool somebody
    /// needs (VillageRegistry.NextSmithJob): bare hands first, then an upgrade. With no tool
    /// wanted, a piece of a guard's armour (VillageRegistry.Armour), into the armour store.
    /// The time at the anvil is authored (Villager.SmithSecPerTool), scaled by the smith's pace.
    /// </summary>
    public class AiTaskVillagerSmith : FFTaskBase
    {
        protected override float ThinkIntervalSec => 5f;
        protected override float ObservedRangeBlocks => -1f;

        private BlockPos anvil;
        private bool job;
        private double startedAt, arrivedAt, nextHit, standDownUntil;

        public AiTaskVillagerSmith(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        private double Now => entity.World.ElapsedMilliseconds / 1000.0;
        private Village Home => CachedRegistry?.Get(Villager?.VillageId ?? 0);

        protected override bool ShouldRun()
        {
            if (NotAWorker || Villager.Trade != EnumTrade.Smith || Villager.VillageId == 0) return false;
            if (Now < standDownUntil || CurrentPhase() != EnumDayPhase.Work) return false;
            Village v = Home;
            if (v == null || !AiTaskVillagerReturnHome.WithinTether(v, entity.Pos.AsBlockPos)) return false;
            if (!VillageRegistry.HasHammer(Villager)) return false;
            if (CachedRegistry.SmithToolsLeftToday(v) <= 0) return false;
            if (CachedRegistry.SmithStation(v) == null) return false;
            return HasWork(v);
        }

        protected override void OnStart()
        {
            Village v = Home;
            anvil = v == null ? null : CachedRegistry.SmithStation(v);
            job = v != null && HasWork(v);
            startedAt = Now;
            arrivedAt = -1;
            if (anvil == null || !job) { standDownUntil = Now + 60; anvil = null; return; }

            BlockPos stand = Beside(anvil);
            if (stand == null) { standDownUntil = Now + 300; anvil = null; return; }
            Villager.OrderGoto(stand, MoveSpeeds.Walk);
        }

        /// <summary>A tool somebody needs, or else a guard's armour (VillageRegistry.Armour): tools first.</summary>
        private bool HasWork(Village v)
            => CachedRegistry.NextSmithJob(v, out _) != null || CachedRegistry.NextArmourJob(v) != null;

        /// <summary>A spot beside the anvil a person can stand on, on its own floor.</summary>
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
            if (v == null || anvil == null || !job) return false;
            if (CurrentPhase() != EnumDayPhase.Work) return false;

            double dx = entity.Pos.X - (anvil.X + 0.5), dz = entity.Pos.Z - (anvil.Z + 0.5);
            if (dx * dx + dz * dz > 4.0 || Math.Abs(entity.Pos.Y - anvil.Y) > 1.5)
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
                nextHit = Now;
                entity.Pos.Yaw = (float)Math.Atan2(anvil.X + 0.5 - entity.Pos.X, anvil.Z + 0.5 - entity.Pos.Z);
                entity.AnimManager?.StartAnimation("smith");
            }

            // The anvil must still be there, and the hammer still in hand.
            if (entity.World.BlockAccessor.GetBlock(anvil)?.FirstCodePart() != "anvil") { standDownUntil = Now + 60; return false; }
            if (!VillageRegistry.HasHammer(Villager)) { standDownUntil = Now + 60; return false; }

            if (Now >= nextHit)
            {
                nextHit = Now + 1.1;
                entity.World.PlaySoundAt(new AssetLocation("game", "sounds/effect/anvilhit" + (1 + entity.World.Rand.Next(3))),
                    anvil.X + 0.5, anvil.Y + 1, anvil.Z + 0.5, null, true, 16f);
            }

            float pace = Math.Max(0.1f, MyPace(v));
            if (Now - arrivedAt < FFConfig.Current.Villager.SmithSecPerTool / pace) return true;

            if (CachedRegistry.NextSmithJob(v, out _) is EnumTrade now)
            {
                if (CachedRegistry.SmithMakeTool(v, now, out string outcome))
                {
                    WearHammer();
                    FFLog.VillageVerbose(v, FFLog.Cat.Work, "{0} at the anvil: {1}.", Villager.LogName, outcome);
                }
                else
                {
                    FFLog.VillageOnChange(v, FFLog.Cat.Work, "smith", outcome, "{0}'s smith cannot work: {1}.", v.Name, outcome);
                    standDownUntil = Now + 300;
                }
            }
            else if (CachedRegistry.NextArmourJob(v) is Item piece)
            {
                if (CachedRegistry.SmithMakeArmour(v, piece, out string outcome))
                {
                    WearHammer();
                    FFLog.VillageVerbose(v, FFLog.Cat.Work, "{0} at the anvil: {1}.", Villager.LogName, outcome);
                }
                else
                {
                    FFLog.VillageOnChange(v, FFLog.Cat.Work, "smith", outcome, "{0}'s smith cannot work: {1}.", v.Name, outcome);
                    standDownUntil = Now + 300;
                }
            }
            return false;
        }

        /// <summary>The smith's own hammer wears with each tool, as a worker's tool does with work.</summary>
        private void WearHammer()
        {
            ItemSlot slot = entity.RightHandItemSlot;
            if (slot?.Itemstack?.Collectible?.Tool != EnumTool.Hammer) return;
            slot.Itemstack.Collectible.DamageItem(entity.World, entity, slot, 1);
            Villager?.RefreshHands();
        }

        protected override void OnStop(bool cancelled)
        {
            entity.AnimManager?.StopAnimation("smith");
            anvil = null;
            job = false;
        }

        public override string DebugLabel() => anvil == null ? "smith" : "smith: at the anvil";
    }
}

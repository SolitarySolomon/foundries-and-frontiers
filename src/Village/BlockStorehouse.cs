using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The storehouse block. Thin on purpose: everything interesting is in the block
    /// entity, and this exists to hand a right click to it.
    /// </summary>
    public class BlockStorehouse : Block
    {
        /// <summary>
        /// The hover text. The base block does not go and ask the block entity, so the
        /// crate was showing nothing at all when you looked at it.
        /// </summary>
        public override string GetPlacedBlockInfo(IWorldAccessor world, BlockPos pos, IPlayer forPlayer)
        {
            var be = world.BlockAccessor.GetBlockEntity(pos) as BlockEntityStorehouse;
            if (be == null) return base.GetPlacedBlockInfo(world, pos, forPlayer);

            var sb = new System.Text.StringBuilder();
            be.GetBlockInfo(forPlayer, sb);

            // Never hand back an empty string. An empty result reads as "this block has
            // nothing to say" and the hover panel shows nothing at all, which is exactly
            // what it was doing.
            string text = sb.ToString().Trim();
            return text.Length > 0 ? text : base.GetPlacedBlockInfo(world, pos, forPlayer);
        }

        /// <summary>
        /// A blast obeys the same rules as a pickaxe.
        ///
        /// The break refusal hangs off the player break event, and an explosion never
        /// raises it: ServerMain.CreateExplosion calls OnBlockExploded on every block its
        /// rays reach, and the default removes the block, drops it, and then calls the
        /// block entity's OnBlockBroken. So a bomb next to a living village's crate dropped
        /// a free storehouse block, and the safety net then put the crate back, leaving a
        /// spare in the world. Refusing here works the way the game's own reinforcement
        /// does, by not running the default at all.
        ///
        /// A crate that is not the one on record (a copy) goes quietly: no drop, and its
        /// shelf copy is emptied rather than spilled. A ruin or a crate nobody owns is an
        /// ordinary box and explodes like one.
        /// </summary>
        public override void OnBlockExploded(IWorldAccessor world, BlockPos pos, BlockPos explosionCenter,
                                             EnumBlastType blastType, string ignitedByPlayerUid)
        {
            if (world.Side == EnumAppSide.Server
                && world.BlockAccessor.GetBlockEntity(pos) is BlockEntityStorehouse be
                && !be.Abandoned && be.VillageId != 0)
            {
                var registry = world.Api.ModLoader.GetModSystem<VillageRegistry>();
                if (registry != null)
                {
                    if (registry.Get(be.VillageId) != null)
                    {
                        if (!registry.IsUnrecordedStorehouse(be)) return;

                        be.Inventory?.Clear();
                        world.BulkBlockAccessor.SetBlock(0, pos);
                        return;
                    }

                    // A dead village's crate waiting to be settled is held, as it is against
                    // a pickaxe: its shelves are a ledger copy, not anybody's goods.
                    if (registry.MustHoldCrateOf(be.VillageId)) return;

                    // A dead village's crate with no instructions is settled on load by a
                    // queued task. A blast that lands first would spill the whole ledger copy
                    // rather than the share a ruin keeps, so settle it now and blow up what
                    // that leaves.
                    registry.SettleOrphan(be);
                    if (world.BlockAccessor.GetBlockEntity(pos) is not BlockEntityStorehouse) return;
                }
            }

            base.OnBlockExploded(world, pos, explosionCenter, blastType, ignitedByPlayerUid);
        }

        public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
        {
            var be = world.BlockAccessor.GetBlockEntity(blockSel.Position) as BlockEntityStorehouse;
            if (be != null) return be.OnPlayerRightClick(byPlayer, blockSel);

            return base.OnBlockInteractStart(world, byPlayer, blockSel);
        }
    }
}

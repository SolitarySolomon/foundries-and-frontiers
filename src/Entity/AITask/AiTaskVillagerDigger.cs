using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Cuts a terrace: levels a patch of ground to one height and keeps the spoil.
    ///
    /// This is the piece that makes the earth pool worth having, and it is the answer to
    /// a question worth writing down because it took two wrong answers to get to. Earth
    /// is not what a village builds its walls out of. Walls are wood and stone. What
    /// earth is for is cob and daub, which the game's own recipes make out of soil and
    /// dry grass, and which is what tier 1 and tier 2 houses are built from.
    ///
    /// So the spoil from levelling a building site is not waste to be carted off. It is
    /// the material the building is made of. A village that works its ground can put up
    /// cob houses before it has found a scrap of clay, and levelling the site and
    /// gathering the material are the same job rather than two.
    ///
    /// It cuts down to the plot's recorded ground level and no further. A digger with no
    /// floor to stop at will happily excavate to bedrock.
    /// </summary>
    public class AiTaskVillagerDigger : AiTaskVillagerWork
    {
        protected override EnumTrade Trade => EnumTrade.Builder;

        protected override EnumPlotKind PlotKind => EnumPlotKind.Terrace;

        /// <summary>
        /// Only ever look above the floor. The whole point is that this never digs below
        /// the level it is cutting to.
        /// </summary>
        protected override int VerticalSearch => 8;

        public AiTaskVillagerDigger(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        /// <summary>
        /// Anything standing above the terrace floor that can be dug out by hand.
        ///
        /// Rock is deliberately excluded. Cutting a terrace through a hillside of soil is
        /// a day's work with a shovel; cutting one through granite is a quarry, and that
        /// is a different plot with a different worker.
        /// </summary>
        protected override bool IsTarget(Block block, BlockPos pos)
        {
            // A floor of zero means the plot was sited without a real height reading, and
            // "everything above bedrock is spoil" is not an instruction anyone wants
            // carried out. Refuse rather than dig.
            if (Plot == null || Plot.Y <= 1) return false;
            if (pos.Y <= Plot.Y) return false;
            if (block == null || block.Id == 0) return false;
            if (block.IsLiquid()) return false;

            // Never touch anything the village put there itself, or anything a player
            // built. A digger that levels the storehouse is not a digger.
            //
            // EntityClass alone. This used to be ANDed with BlockEntityBehaviors != null,
            // which the engine never leaves null, so it read like a second condition and
            // was not one.
            if (block.EntityClass != null) return false;

            string path = block.Code?.Path;
            if (path == null) return false;

            // A block a player set down is theirs, whatever it is made of: soil looks the
            // same placed as generated. Per position, never cached.
            if (PlayerPlacements.Server?.IsPlayerPlaced(pos) == true) return false;

            // An earth pit is dug for a shortfall and stops when it is met, rather than
            // taking the whole pit because it was sited. Over by at most what is in the
            // digger's hands when the last load tips the balance.
            if (Plot.IsEarthPit && !EarthStillWanted()) return false;

            // **Whole block codes, with the hyphen, not bare prefixes.** The bare ones took
            // things people build: "clay" matched no natural block at all in 1.22.7 (the
            // ground is rawclay) and only matched claybricks, clay shingles, chimneys,
            // ovens, planters and pots; "peat" matched peatbrick and peatpile; "flower"
            // matched flowerpot; "fern" matched ferntree. Codes read from the 1.22.7
            // blocktypes.
            //
            // Kept per block id (see BlockIdCache): the list reads nothing but the code,
            // and asking it fresh was up to twelve culture-aware StartsWith calls for
            // every solid block of every scan.
            if (spoilCodes.TryGet(block, out bool known)) return known;
            return spoilCodes.Remember(block,
                   path.StartsWith("soil-") || path.StartsWith("sand-") || path.StartsWith("sandwavy-")
                || path.StartsWith("gravel-") || path.StartsWith("forestfloor-")
                || path.StartsWith("peat-") || path == "muddygravel"   // no variants, so no hyphen
                || path.StartsWith("rawclay-")
                || path.StartsWith("tallgrass-") || path.StartsWith("flower-")
                || path.StartsWith("fern-") || path.StartsWith("mushroom-"));
        }

        private readonly BlockIdCache spoilCodes = new BlockIdCache();

        /// <summary>
        /// An earth pit is left alone, not struck out, while no building waits on earth, so
        /// the same pit is taken up again next time rather than a new one dug beside it.
        /// </summary>
        protected override bool PlotPaused(VillagePlot plot) => plot != null && plot.IsEarthPit && !EarthStillWanted();

        private double earthAskedAt = double.NegativeInfinity;
        private bool earthWanted;

        /// <summary>Whether a building still waits on earth, asked every few seconds rather than per block.</summary>
        private bool EarthStillWanted()
        {
            if (Now - earthAskedAt >= 5)
            {
                earthAskedAt = Now;
                Village home = Home;
                earthWanted = home != null && Registry != null
                           && Registry.ABuildingWaitsOn(home, EnumVillageResource.Earth);
            }
            return earthWanted;
        }

        protected override bool Work(BlockPos pos)
        {
            // Dig from the top down, or the digger stands under an overhang taking the
            // block beneath it and falls into its own hole.
            BlockPos top = HighestDiggableAbove(pos);
            if (top == null)
            {
                entity.Api.Logger.VerboseDebug(
                    "[F&F] {0} left the column at {1}: it rises out of reach and digging under it would undercut it.",
                    Label(), pos);
                return false;
            }

            int before = entity.World.BlockAccessor.GetBlock(top)?.Id ?? 0;
            BreakAndCarry(top);
            int after = entity.World.BlockAccessor.GetBlock(top)?.Id ?? 0;

            // Judged on whether the ground came down, not on whether anything went into
            // the villager's hands. Clearing a flower off a building site is real work
            // even though a flower is worth nothing to the village, and treating it as a
            // failure would leave the terrace permanently un-level.
            return after != before;
        }

        /// <summary>
        /// Walks up the column from the target and returns the highest block that still
        /// wants digging, so a column comes down in the order gravity expects.
        ///
        /// **Only the unbroken stack resting on the target, and only what is in reach.**
        /// This used to step over air and keep climbing, so a block floating further up
        /// the column, a ledge or an overhang, became the "top" and the column came down
        /// out of order, which is what digging top down exists to prevent. It also
        /// climbed the full eight blocks of the search with no thought for whether the
        /// villager could reach that high. A gap ends the stack.
        ///
        /// Null when the stack carries on above what the villager can reach. Digging the
        /// reachable part of it would undercut the rest, which is the overhang this whole
        /// method exists to avoid, so the column is left alone instead.
        /// </summary>
        private BlockPos HighestDiggableAbove(BlockPos pos)
        {
            IBlockAccessor ba = entity.World.BlockAccessor;
            BlockPos best = pos;

            for (int y = pos.Y + 1; y <= pos.Y + VerticalSearch; y++)
            {
                var at = new BlockPos(pos.X, y, pos.Z, pos.dimension);
                Block block = ba.GetBlock(at);
                if (block == null || block.Id == 0) break;
                if (!IsTarget(block, at)) break;
                if (!WithinReach(at)) return null;
                best = at;
            }

            return best;
        }

        /// <summary>
        /// A terrace that has been cut flat is finished, and saying so is the point: the
        /// plot goes quiet, the day clock eventually calls it exhausted, and the village
        /// is free to site the next one somewhere it still has a slope.
        /// </summary>
        protected override void OnNothingToDo(Village village, VillagePlot plot)
        {
            base.OnNothingToDo(village, plot);

            if (plot != null && plot.State == EnumPlotState.Active)
            {
                entity.Api.Logger.VerboseDebug(
                    "[F&F] Terrace #{0} is level at y{1}.", plot.Id, plot.Y);
            }
        }
    }
}

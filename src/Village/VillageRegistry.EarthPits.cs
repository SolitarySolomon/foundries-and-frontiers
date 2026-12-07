using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Earth pits: where a village on flat ground gets the earth its beds cost.
    ///
    /// Earth came only from levelling: the builder cutting a sloped building site, and
    /// the digger cutting a terrace plot down to its floor. On flat ground neither has
    /// anything to cut, and every bed costs earth, so a village founded on a plain could
    /// never house anyone. Foragers now cut tall grass for dry grass, which covers most
    /// flat ground in a normal world. A vanilla superflat world has no grass at all, nor
    /// sticks or loose stone (its generator lays claystone and soil and runs no vegetation
    /// pass), and this is for that case and anywhere else like it.
    ///
    /// **It is a terrace, not a new plot kind.** The digger already cuts a terrace down to
    /// its recorded floor and keeps the spoil, through BreakAndCarry: the game's own drops,
    /// the claim gate, the tool gate, shovel wear, and the spoil valued at the storehouse's
    /// deposit price when it is handed in. An earth pit is a terrace plot sited the usual
    /// way, inside the usual plot caps and grid, then shrunk to the size the village needs
    /// and given a floor one block below the ground, so there is one layer of soil above it
    /// to dig. One block deep, so nobody who walks in is trapped, and the ground left is
    /// still flat enough to build on.
    ///
    /// **Only when it is wanted:** a sited, unpaid building waits on earth, the terrace has
    /// nothing above its floor to level, and there is no cuttable grass in the claim for a
    /// forager to take. The digger stops cutting the moment no building waits on earth,
    /// so it takes what is short and not a whole field of soil. Then the pit runs out of
    /// work and is retired like any finished terrace.
    ///
    /// **A village with no builder** never needs one: siting a building at all needs a
    /// builder (StartBuild returns early without one), so without one nothing waits on
    /// earth. The digger is the builder's job, so the builder is always who digs.
    /// </summary>
    public partial class VillageRegistry
    {
        /// <summary>How many columns the grass look samples at most, on a grid across the claim.</summary>
        private const int GrassSampleColumns = 400;

        /// <summary>
        /// How long a village leaves terrace ground alone after finding only flat ground
        /// with nothing to dig, in game days. Not saved: a restart simply looks once more.
        /// Skipped as soon as a building is short of earth, since that is when a flat
        /// terrace becomes a pit.
        /// </summary>
        private const double FlatTerraceRetryDays = 0.5;

        private readonly Dictionary<long, double> noTerraceUntil = new Dictionary<long, double>();

        /// <summary>
        /// How long a village leaves clay ground alone after finding none in its claim, in
        /// game days. Not saved, like the terrace stamp. A claim's clay does not appear
        /// overnight, but the claim can grow, and a day is cheap.
        /// </summary>
        private const double NoClayRetryDays = 1.0;

        private readonly Dictionary<long, double> noClayUntil = new Dictionary<long, double>();

        /// <summary>
        /// Whether this village has no clay pit to give a potter: its culture refuses the
        /// ground, or it looked lately and found no clay. A potter in such a village
        /// forages instead of standing at the storehouse.
        /// </summary>
        public void NoteNoClay(Village village)
        {
            if (village == null) return;
            noClayUntil[village.Id] = sapi.World.Calendar.TotalDays + NoClayRetryDays;
        }

        public bool NoClayGround(Village village)
        {
            if (village == null) return false;
            if (Refuses(village, EnumPlotKind.ClayPit, out string _)) return true;
            return noClayUntil.TryGetValue(village.Id, out double until)
                && sapi.World.Calendar.TotalDays < until;
        }

        /// <summary>
        /// Called on a terrace plot just sited. Turns it into an earth pit, sized to the
        /// shortfall, when that is the only way the village will get its earth; otherwise
        /// leaves it an ordinary terrace.
        /// </summary>
        private void MaybeMakeEarthPit(Village village, VillagePlot plot)
        {
            if (village == null || plot == null || plot.Kind != EnumPlotKind.Terrace || plot.IsEarthPit) return;

            float short_ = ShortOf(village, EnumVillageResource.Earth);
            if (short_ <= 0) return;

            // Something above the floor is a slope to level: an ordinary terrace, whose
            // spoil is the earth.
            if (HasSpoilAbove(plot)) return;

            // Grass a forager will cut. Only counted when the village has a forager.
            if (HasForager(village) && GrassInClaim(village)) return;

            // What one block of the pit's ground is worth to the earth pool, read off the
            // block's own drops at the storehouse's deposit price. Ground that is not earth
            // (rock, gravel valued elsewhere) is not a pit.
            int cx = (plot.MinX + plot.MaxX) / 2, cz = (plot.MinZ + plot.MaxZ) / 2;
            float perBlock = EarthPerBlockAt(cx, plot.Y, cz);
            if (perBlock <= 0) return;

            // Blocks needed, one layer deep, as a square no bigger than the terrace that was
            // sited: side = ceil(sqrt(n)), and a half of side / 2 gives a square at least that wide.
            int need = (int)Math.Ceiling(short_ / perBlock);
            int side = (int)Math.Ceiling(Math.Sqrt(Math.Max(1, need)));
            int maxHalf = Math.Min((plot.MaxX - plot.MinX) / 2, (plot.MaxZ - plot.MinZ) / 2);
            int half = GameMath.Clamp(side / 2, 1, Math.Max(1, maxHalf));

            int ground = plot.Y;
            plot.MinX = cx - half; plot.MaxX = cx + half;
            plot.MinZ = cz - half; plot.MaxZ = cz + half;
            plot.EarthPitGroundY = ground;
            plot.Y = ground - 1;
            RefreshShownPlots(village.Id);

            sapi.Logger.Notification(
                "[F&F] {0} is short {1:0.#} earth and has no slope to level or grass to cut: digging a {2}x{2} earth pit at {3}, {4} ({5:0.##} earth a block).",
                village.Name, short_, half * 2 + 1, cx, cz, perBlock);
        }

        /// <summary>Whether any sampled column of the plot has ground above its floor.</summary>
        private bool HasSpoilAbove(VillagePlot plot)
        {
            for (int x = plot.MinX; x <= plot.MaxX; x += 2)
            {
                for (int z = plot.MinZ; z <= plot.MaxZ; z += 2)
                {
                    int g = GroundAt(x, z);
                    if (g > plot.Y) return true;
                }
            }
            return false;
        }

        private bool HasForager(Village village)
        {
            foreach (FFVillager v in LoadedMembers(village.Id))
            {
                // A forager with no knife cuts no grass, so it is no reason to skip a pit.
                if (v.Trade == EnumTrade.Forager
                    && v.RightHandItemSlot?.Itemstack?.Collectible?.Tool == EnumTool.Knife) return true;
            }
            return false;
        }

        /// <summary>
        /// Whether a grid sample of the claim finds cuttable tall grass standing on the
        /// ground. A sample, not a census: the question is "is this a grassland", and on
        /// one the sample hits grass at once.
        /// </summary>
        private bool GrassInClaim(Village village)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            int r = Math.Max(1, village.ClaimRadius - FFConfig.Current.Plots.ClaimEdgeMarginBlocks);
            int span = 2 * r + 1;
            int step = Math.Max(1, (int)Math.Ceiling(span / Math.Sqrt(GrassSampleColumns)));
            var pos = new BlockPos(0, 0, 0, 0);

            for (int x = village.CentreX - r; x <= village.CentreX + r; x += step)
            {
                for (int z = village.CentreZ - r; z <= village.CentreZ + r; z += step)
                {
                    int g = GroundAt(x, z);
                    if (g <= 1) continue;
                    pos.Set(x, g + 1, z);
                    if (!AiTaskVillagerForager.IsCuttableGrassType(sapi.World, ba.GetBlock(pos))) continue;

                    // Only grass the forager would actually cut: not in a land claim, not
                    // set down by a player. Counting those would talk the village out of a
                    // pit for grass nobody may touch.
                    if (!LandClaims.Allows(village, pos)) continue;
                    if (PlayerPlacements.Server?.IsPlayerPlaced(pos) == true) continue;
                    return true;
                }
            }
            return false;
        }

        /// <summary>The earth a block of ground here gives, at the deposit price, or 0.</summary>
        private float EarthPerBlockAt(int x, int y, int z)
        {
            ResourceTable table = sapi.ModLoader.GetModSystem<ResourceTable>();
            if (table == null) return 0;

            var pos = new BlockPos(x, y, z, 0);
            Block ground = sapi.World.BlockAccessor.GetBlock(pos);
            ItemStack[] drops = SafeDrops.Of(ground, sapi.World, pos);
            if (drops == null) return 0;

            float value = 0;
            foreach (ItemStack d in drops)
            {
                if (d == null || table.Classify(d) != EnumVillageResource.Earth) continue;
                value += table.ValueOf(d);
            }
            return value;
        }
    }
}

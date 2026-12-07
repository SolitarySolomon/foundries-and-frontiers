using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Works a clay pit: cuts one shallow stepped pit into a clay bank, then digs clay out
    /// of its face for as long as the village wants clay.
    ///
    /// Until this existed no job earned clay at all. Every clay building, and every tier
    /// that asks for one, could only be paid for by a player emptying their own pockets
    /// into the crate.
    ///
    /// **The same rule as the quarry and the mine.** The pit is cut once, to a fixed
    /// shape inside its own plot, and after that the potter stands at the face and works
    /// it. A clay deposit is something a player wants too, often badly, early on, and a
    /// village that dug out every clay bank in its claim block by block would be taking
    /// it from them. So the hole is the village's and the clay around it is left in the
    /// ground.
    ///
    /// **What it gives comes from what the pit is cut through.** Once the pit is open the
    /// potter reads the undug ground beside it and writes down how much of it is raw
    /// clay. A shift at the face gives clay at that share and the soil the clay sits in
    /// the rest of the time, which goes to the earth pool. Both are sampled from the
    /// blocks' own drops, so blue clay gives blue clay and fire clay gives fire clay.
    ///
    /// **A shovel is required, and rock is never cut.** Raw clay comes up by hand in the
    /// game, but a face that breaks nothing must cost a tool, or the village gets its
    /// clay for free. A pit that reaches rock before it is open was sited on a thin band
    /// and is given up rather than worked with the wrong tool.
    ///
    /// This is the potter's job until the potter has a wheel and a kiln to stand at
    /// (BUILD_ORDER E7). Digging your own clay is where a potter starts.
    /// </summary>
    public class AiTaskVillagerClayPit : AiTaskVillagerWorkings
    {
        protected override EnumTrade Trade => EnumTrade.Potter;

        protected override EnumPlotKind PlotKind => EnumPlotKind.ClayPit;

        protected override int WantedDepth => FFConfig.Current.Work.ClayPitDepthBlocks;

        public AiTaskVillagerClayPit(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        /// <summary>
        /// Ground the workings may cut, less rock. Rock under a clay bank is the bottom of
        /// the bank, and a potter with a shovel stops there. Refusing it as not this job's
        /// ground, rather than as too hard for the tool, matters: a tool refusal is waited
        /// on for ever in case a better tool comes, and no shovel will ever cut granite.
        /// So the face reads as blocked, the pit strikes out, and the village sites its
        /// clay pit somewhere the clay is deeper.
        /// </summary>
        protected override bool IsGroundToCut(Block block)
        {
            if (!base.IsGroundToCut(block)) return false;

            // Bedrock by the face test, not by material. Loose stones, flints, crystals and
            // half the surface scatter are Stone material too, and refusing those blocked a
            // pit on one pebble. The base already leaves ore standing.
            return !CompatLists.IsFaceRock(block);
        }

        /// <summary>A turn at the face: clay at the surveyed share, the soil around it otherwise.</summary>
        protected override ItemStack YieldAtFace(Village village, VillagePlot plot, out Block source)
        {
            source = null;
            BlockPos face = FacePos(plot);
            if (face == null || plot == null) return null;

            // Not surveyed yet, or the survey found no clay and gave the plot up. Either
            // way there is nothing to give, and Prepare has already said why.
            if (plot.ClayShare <= 0 || plot.ClayBlock == null) return null;

            int per = System.Math.Max(1, FFConfig.Current.Work.ClayPitPerTurn);

            bool noSoil = plot.OverburdenBlock == null;
            if (!noSoil && entity.World.Rand.NextDouble() >= plot.ClayShare)
            {
                ItemStack soil = Sample(plot.OverburdenBlock, face, out source);
                if (soil != null) return Per(soil, per);

                // Recorded as sampling at survey time and not now: another mod's table
                // changed under it. Same answer as no soil at all.
                noSoil = true;
            }

            ItemStack got = Sample(plot.ClayBlock, face, out source);
            if (got == null) return null;

            // **No soil worth anything in the walls.** The survey records only a soil whose
            // drop the village takes, so this is a pit whose walls are clay and rock, or
            // clay and dirt nobody wants (bony soil). Giving clay on every turn there was
            // free clay: the share said a quarter of the walls, the face gave all of it. So
            // every turn gives the clay's share of a block's worth instead, which is the
            // same clay the survey promised, at the same rate, without a turn that gives
            // nothing and gets the face skipped.
            if (noSoil)
            {
                got.StackSize = System.Math.Max(1, (int)System.Math.Round(got.StackSize * plot.ClayShare));
            }
            return Per(got, per);
        }

        private ItemStack Sample(string code, BlockPos face, out Block source)
        {
            source = null;
            if (code == null) return null;

            Block block = entity.World.GetBlock(new AssetLocation(code));
            ItemStack got = SampleDropOf(block, face);
            if (got != null) source = block;
            return got;
        }

        private static ItemStack Per(ItemStack stack, int per)
        {
            if (stack == null) return null;
            stack.StackSize = System.Math.Max(1, stack.StackSize) * System.Math.Max(1, per);
            return stack;
        }

        // --- the survey -----------------------------------------------------------------

        /// <summary>How long to leave a survey that read nothing before trying it again.</summary>
        private const double FailedSurveyRetrySec = 120;

        private double nextSurveyAt;

        /// <summary>Surveys in a row that read nothing, for the plot named beside it.</summary>
        private int failedSurveys;
        private int failedSurveyPlot = int.MinValue;

        /// <summary>About ten minutes of retries at two minutes each. Enough for chunks to load.</summary>
        private const int MaxFailedSurveys = 5;

        /// <summary>
        /// Gives the pit up for good, and tells the village to leave clay alone for a while.
        /// A pit fails its survey on the rim of a deposit or over thin clay, and siting puts
        /// the next one beside the last, so without the pause a village dug a row of
        /// failed pits one after another.
        /// </summary>
        private void GiveUp(Village village, VillagePlot plot)
        {
            plot.ClayShare = 0;
            Registry?.NotePlotEmpty(village, plot);
            Registry?.NoteNoClay(village);
        }

        /// <summary>
        /// Reads the undug ground beside the finished pit, over the heights the pit was
        /// cut through, and writes down how much of it is raw clay.
        ///
        /// The undug columns, never the cut ones: a cut column is air down to its floor
        /// and whatever lies under that, and reading it measures what the pit stands on
        /// rather than what it was cut out of. The quarry learned that the hard way.
        /// </summary>
        protected override void Prepare(Village village, VillagePlot plot)
        {
            if (plot == null || plot.ClayShare >= 0) return;
            if (Now < nextSurveyAt) return;

            IBlockAccessor ba = entity.World.BlockAccessor;
            int clay = 0, soil = 0, other = 0;
            var clays = new Dictionary<string, int>();
            var soils = new Dictionary<string, int>();
            var clayPick = new Dictionary<string, string>();
            var soilPick = new Dictionary<string, string>();
            bool anyUntouched = false;

            int bottom = plot.Y - Depth;

            for (int x = plot.MinX; x <= plot.MaxX; x++)
            {
                for (int z = plot.MinZ; z <= plot.MaxZ; z++)
                {
                    if (CutDepthAt(plot, x, z) > 0) continue;
                    anyUntouched = true;

                    for (int y = plot.Y; y > bottom; y--)
                    {
                        Block block = ba.GetBlock(new BlockPos(x, y, z, 0));
                        if (block == null || block.Id == 0 || block.IsLiquid()) continue;

                        string path = block.Code?.Path ?? "";
                        if (path.StartsWith("rawclay-"))
                        {
                            clay++;
                            Tally(clays, clayPick, block.Code);
                            continue;
                        }

                        // Natural ground only, the same allowlist the quarry samples its
                        // overburden from, because the face is sampled for ever and never
                        // broken. Cob, packed dirt and anything built is not counted at
                        // all: it is not what the pit was cut out of.
                        if (CompatLists.IsOverburden(block))
                        {
                            soil++;
                            Tally(soils, soilPick, block.Code);
                        }
                        else if (block.BlockMaterial == EnumBlockMaterial.Stone
                              || block.BlockMaterial == EnumBlockMaterial.Ore)
                        {
                            other++;
                        }
                    }
                }
            }

            if (!anyUntouched)
            {
                // The pit fills its whole plot (a plot size configured below the pit's
                // depth), so there is no undug ground to read and there never will be. An
                // unsurveyed face is waited on, so retrying this held the plot for ever.
                plot.ClayShare = 0;
                entity.Api.Logger.Warning(
                    "[F&F] Clay pit #{0} is all pit and no wall, so it cannot be surveyed (Plots.HalfSizeByKind too small for Work.ClayPitDepthBlocks?). Giving it up.",
                    plot.Id);
                GiveUp(village, plot);
                return;
            }

            if (clay + soil + other <= 0)
            {
                // Waited on, because an unsurveyed face is an unfinished look, so it needs
                // an end: walls of nothing but built ground read as nothing every time, and
                // only unloaded chunks are worth waiting out.
                if (failedSurveyPlot != plot.Id) { failedSurveyPlot = plot.Id; failedSurveys = 0; }
                if (++failedSurveys >= MaxFailedSurveys)
                {
                    entity.Api.Logger.Notification(
                        "[F&F] Clay pit #{0} has read as nothing {1} times. Giving it up.", plot.Id, failedSurveys);
                    GiveUp(village, plot);
                    return;
                }

                nextSurveyAt = Now + FailedSurveyRetrySec;
                entity.Api.Logger.Notification(
                    "[F&F] Could not size up clay pit #{0}: {1}. Will look again.",
                    plot.Id,
                    anyUntouched
                        ? "read no ground at all, chunks probably not loaded"
                        : "the pit fills its whole plot, so there is no undug ground to compare it to");
                return;
            }

            // Rock in the walls is neither: the face gives clay or soil, and the share
            // is of the two. Rock below the clay is why the pit is shallow, not something
            // a shovel turns up.
            float share = clay + soil > 0 ? clay / (float)(clay + soil) : 0f;
            float floor = GameMath.Clamp(FFConfig.Current.Work.ClayPitMinShare, 0f, 1f);

            if (clay == 0 || share < floor)
            {
                // Sited on clay at the surface (siting insists on it) and found little or
                // none in the walls: a deposit one block thin, the rim of one, or clay dug
                // away by somebody else since. Working it would make the potter an earth
                // digger with an occasional lump of clay. Given up, so the village looks
                // for clay somewhere else.
                plot.ClayShare = 0;
                entity.Api.Logger.Notification(
                    "[F&F] {0} found {1:0}% clay in the walls of clay pit #{2}, under the {3:0}% worth working. Giving it up.",
                    Label(), share * 100f, plot.Id, floor * 100f);
                GiveUp(village, plot);
                return;
            }

            plot.ClayShare = share;
            plot.ClayBlock = FirstThatSamples(clays, clayPick, FacePos(plot));
            plot.OverburdenBlock = FirstThatSamples(soils, soilPick, FacePos(plot));

            if (plot.ClayBlock == null)
            {
                // Raw clay that gives nothing the clay pool takes: a resource table edited
                // to drop clay, or another mod's clay. Not a pit worth working.
                plot.ClayShare = 0;
                entity.Api.Logger.Warning(
                    "[F&F] The clay in clay pit #{0} gives nothing the village stores (resources.json?). Giving it up.",
                    plot.Id);
                GiveUp(village, plot);
                return;
            }

            entity.Api.Logger.Notification(
                "[F&F] {0} sized up clay pit #{1}: {2:0}% of it is clay, mostly {3}{4}.",
                Label(), plot.Id, plot.ClayShare * 100f, plot.ClayBlock,
                plot.OverburdenBlock == null ? "" : ", the rest " + plot.OverburdenBlock);
        }

        /// <summary>
        /// Counts a block under its material and grade (soil-medium-normal and -none are
        /// one soil in three coats of grass), remembering the first full code seen for
        /// each, so a minority of gravel cannot out-vote a split majority of soil.
        /// </summary>
        private static void Tally(Dictionary<string, int> counts, Dictionary<string, string> pick, AssetLocation code)
        {
            string key = AiTaskVillagerQuarrier.Grouped(code);
            counts[key] = counts.TryGetValue(key, out int n) ? n + 1 : 1;
            if (!pick.ContainsKey(key)) pick[key] = code.ToString();
        }

        /// <summary>
        /// The most common group whose block actually gives something the village keeps.
        /// Bony soil is natural ground but the earth pool refuses it, and recording it
        /// left every non-clay shift with nothing to give.
        /// </summary>
        private string FirstThatSamples(Dictionary<string, int> counts, Dictionary<string, string> pick, BlockPos at)
        {
            var order = new List<KeyValuePair<string, int>>(counts);
            order.Sort((a, b) => b.Value.CompareTo(a.Value));

            foreach (var kv in order)
            {
                if (!pick.TryGetValue(kv.Key, out string code)) continue;
                Block block = entity.World.GetBlock(new AssetLocation(code));
                if (SampleDropOf(block, at) != null) return code;
            }
            return null;
        }

        /// <summary>
        /// The base's answer, less two trips that could only fail.
        ///
        /// A face whose survey has not run yet gives nothing, and a turn that gives
        /// nothing gets the face skipped and, after enough of those, the plot struck out
        /// for good: a clay pit never regrows. So an unsurveyed face is an unfinished look,
        /// waited on until the survey reads the ground.
        ///
        /// And a pit the survey has just given up is not walked to. Prepare runs inside
        /// the base's FindWork and hands the face back regardless.
        /// </summary>
        protected override BlockPos FindWork(Village village, VillagePlot plot)
        {
            BlockPos found = base.FindWork(village, plot);
            if (found == null || plot == null) return found;

            if (!plot.IsWorkable) return null;

            BlockPos face = FacePos(plot);
            if (face != null && found.Equals(face) && plot.ClayShare < 0)
            {
                scanTruncated = true;
                return null;
            }
            return found;
        }

        protected override string BlockedFaceHint
            => "A potter never cuts rock, so the clay here is too thin over it; the pit will be given up.";

        /// <summary>A clay pit with no face worth working was sited on the wrong ground.</summary>
        protected override void OnNothingToDo(Village village, VillagePlot plot)
        {
            base.OnNothingToDo(village, plot);

            if (plot != null && plot.State == EnumPlotState.Active)
            {
                entity.Api.Logger.VerboseDebug(
                    "[F&F] Clay pit #{0} has no face worth working. Rock too close under the clay?",
                    plot.Id);
            }
        }
    }
}

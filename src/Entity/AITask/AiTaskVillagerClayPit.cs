using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Works a clay pit: a plot laid on a clay deposit, worked where it lies, for as long
    /// as the village wants clay.
    ///
    /// Until this existed no job earned clay at all. Every clay building, and every tier
    /// that asks for one, could only be paid for by a player emptying their own pockets
    /// into the crate.
    ///
    /// **Nothing in the deposit is ever broken.** The first version cut a pit into the
    /// clay, which took real clay blocks out of the deposit, and a clay deposit is the
    /// player's as much as an ore seam is. So it works like the mine: the potter surveys
    /// the clay under the plot and works it abstractly from the surface. The clay the
    /// village gets is the village's; the deposit stays in the ground for anybody with a
    /// shovel. All that is cleared is whatever stands on the spot the potter works from:
    /// tall grass, snow, a loose stone.
    ///
    /// **What it gives comes from what is under it.** The survey reads the whole plot,
    /// from the surface down through the depth worldgen lays clay to, and writes down how
    /// much of the diggable ground is raw clay. A shift gives clay at that share and the
    /// soil the clay sits in the rest of the time, which goes to the earth pool. Both are
    /// sampled from the blocks' own drops, so blue clay gives blue clay. The survey is
    /// read again once a game day, so a deposit a player has dug out stops paying.
    ///
    /// **A shovel is required and worn.** A face that breaks nothing must cost a tool, or
    /// the village gets its clay for free.
    ///
    /// This is the potter's job until the potter has a wheel and a kiln to stand at
    /// (BUILD_ORDER E7). Digging your own clay is where a potter starts.
    /// </summary>
    public class AiTaskVillagerClayPit : AiTaskVillagerWorkings
    {
        protected override EnumTrade Trade => EnumTrade.Potter;

        protected override EnumPlotKind PlotKind => EnumPlotKind.ClayPit;

        /// <summary>No pit, so no depth. The potter works from the surface.</summary>
        protected override bool DigsPit => false;

        protected override int WantedDepth => 0;

        public AiTaskVillagerClayPit(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        /// <summary>
        /// What may be cleared off the spot the potter works from. The base already limits
        /// the scan to that one column above the ground; this refuses the deposit and
        /// bedrock outright as well, so no change to the scan can ever take them.
        /// </summary>
        protected override bool IsGroundToCut(Block block)
        {
            if (!base.IsGroundToCut(block)) return false;
            if (block.Code?.Path?.StartsWith("rawclay-") == true) return false;
            return !CompatLists.IsFaceRock(block);
        }

        /// <summary>
        /// A turn at the face: the clay's share of a block's worth of clay.
        ///
        /// Clay only. With no pit there is no spoil, and a plot that paid earth out of
        /// ground nobody dug would be soil for nothing. The share does the work instead: a
        /// shift is one block's drop scaled by how much of the ground is clay, with the
        /// fraction carried to the next shift, so over many shifts the village gets exactly
        /// the rate the survey found, and no shift gives nothing (which would get the face
        /// skipped as unworkable).
        /// </summary>
        protected override ItemStack YieldAtFace(Village village, VillagePlot plot, out Block source)
        {
            source = null;
            BlockPos face = FacePos(plot);
            if (face == null || plot == null) return null;

            // Not surveyed yet, or the survey found no clay and gave the plot up. Either
            // way there is nothing to give, and Prepare has already said why.
            if (plot.ClayShare <= 0 || plot.ClayBlock == null) return null;

            ItemStack got = Sample(plot.ClayBlock, face, out source);
            if (got == null) return null;

            // What is owed is carried from shift to shift, debt included, so a shift that has
            // to give one clay to give anything at all is paid back by the next. Rounding
            // each shift on its own overpaid at a low share: at 0.1 every shift gave 1 where
            // the survey promised 0.45.
            // Settled in FaceTurnPaid, only once the clay is in hand.
            if (owedForPlot != plot.Id) { owedForPlot = plot.Id; owed = 0; }
            double total = owed + got.StackSize * (double)plot.ClayShare;
            int whole = System.Math.Max(1, (int)System.Math.Floor(total));
            owedIfPaid = total - whole;

            got.StackSize = whole * System.Math.Max(1, FFConfig.Current.Work.ClayPitPerTurn);
            return got;
        }

        /// <summary>Clay earned by the survey and not yet handed over, for the plot named beside it.</summary>
        private double owed;
        private double owedIfPaid;
        private int owedForPlot = int.MinValue;

        protected override void FaceTurnPaid() => owed = owedIfPaid;



        private ItemStack Sample(string code, BlockPos face, out Block source)
        {
            source = null;
            if (code == null) return null;

            Block block = entity.World.GetBlock(new AssetLocation(code));
            ItemStack got = SampleDropOf(block, face);
            if (got != null) source = block;
            return got;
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

        /// <summary>When the survey under this task's current plot was last read, in game days.</summary>
        private int surveyedPlot = int.MinValue;
        private double surveyedDay = double.NegativeInfinity;

        /// <summary>
        /// Reads the ground under the whole plot, from the surface down through the depth
        /// worldgen lays clay to, and writes down how much of it is raw clay.
        ///
        /// Read once when the plot is new and again each game day after, since nothing the
        /// village does changes the ground but a player digging the deposit does. A few
        /// hundred block reads, once a day.
        /// </summary>
        protected override void Prepare(Village village, VillagePlot plot)
        {
            if (plot == null) return;
            if (Now < nextSurveyAt) return;

            bool due = plot.ClayShare < 0
                    || surveyedPlot != plot.Id
                    || entity.World.Calendar.TotalDays - surveyedDay >= 1.0;
            if (!due) return;

            IBlockAccessor ba = entity.World.BlockAccessor;
            int clay = 0, soil = 0, other = 0;
            var clays = new Dictionary<string, int>();
            var clayPick = new Dictionary<string, string>();

            int depth = System.Math.Max(1, FFConfig.Current.Work.ClayPitSurveyDepthBlocks);
            int bottom = plot.Y - depth;

            for (int x = plot.MinX; x <= plot.MaxX; x++)
            {
                for (int z = plot.MinZ; z <= plot.MaxZ; z++)
                {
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
                        // all: it is not the deposit.
                        if (CompatLists.IsOverburden(block))
                        {
                            soil++;
                        }
                        else if (block.BlockMaterial == EnumBlockMaterial.Stone
                              || block.BlockMaterial == EnumBlockMaterial.Ore)
                        {
                            other++;
                        }
                    }
                }
            }

            if (clay + soil + other <= 0)
            {
                // A re-read that sees nothing is unloaded chunks, not a vanished deposit.
                // Keep the last answer and look again tomorrow.
                if (plot.ClayShare >= 0)
                {
                    surveyedPlot = plot.Id;
                    surveyedDay = entity.World.Calendar.TotalDays;
                    return;
                }

                // Waited on, because an unsurveyed face is an unfinished look, so it needs
                // an end: ground of nothing but built blocks reads as nothing every time,
                // and only unloaded chunks are worth waiting out.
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
                    "[F&F] Could not size up clay pit #{0}: read no ground at all, chunks probably not loaded. Will look again.",
                    plot.Id);
                return;
            }

            // The share is of the diggable ground: clay against the soil around it. Rock
            // under the deposit is neither, so a thin disc over rock is not penalised for
            // the rock.
            float share = clay + soil > 0 ? clay / (float)(clay + soil) : 0f;
            float floor = GameMath.Clamp(FFConfig.Current.Work.ClayPitMinShare, 0f, 1f);

            if (clay == 0 || share < floor)
            {
                // Sited on clay at the surface (siting insists on it) and found little or
                // none under it: a deposit one block thin, the rim of one, or clay a player
                // has dug out since the last look. Working it would be a shift a lump. Given up,
                // so the village looks for clay somewhere else.
                plot.ClayShare = 0;
                entity.Api.Logger.Notification(
                    "[F&F] {0} found {1:0}% clay under clay pit #{2}, under the {3:0}% worth working. Giving it up.",
                    Label(), share * 100f, plot.Id, floor * 100f);
                GiveUp(village, plot);
                return;
            }

            surveyedPlot = plot.Id;
            surveyedDay = entity.World.Calendar.TotalDays;
            bool first = plot.ClayShare < 0;
            plot.ClayShare = share;
            plot.ClayBlock = FirstThatSamples(clays, clayPick, FacePos(plot));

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

            if (!first) return;   // the daily re-read is quiet unless it changes the answer

            entity.Api.Logger.Notification(
                "[F&F] {0} sized up clay pit #{1}: {2:0}% of it is clay, mostly {3}.",
                Label(), plot.Id, plot.ClayShare * 100f, plot.ClayBlock);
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
            => "Something stands on the clay that a potter will not clear: a log, a wall, or ground dug away under the spot.";

        /// <summary>A clay pit with no face worth working was sited on the wrong ground.</summary>
        protected override void OnNothingToDo(Village village, VillagePlot plot)
        {
            base.OnNothingToDo(village, plot);

            if (plot != null && plot.State == EnumPlotState.Active)
            {
                entity.Api.Logger.VerboseDebug(
                    "[F&F] Clay pit #{0} has no face worth working. Something built or growing on the spot?",
                    plot.Id);
            }
        }
    }
}

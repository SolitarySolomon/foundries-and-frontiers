using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Works a clay pit: a plot laid on a clay deposit, with a small soil pit cut in its
    /// middle and the village's own clay workings block at the centre of it.
    ///
    /// Until this existed no job earned clay at all. Every clay building, and every tier
    /// that asks for one, could only be paid for by a player emptying their own pockets
    /// into the crate.
    ///
    /// **The deposit is never dug.** The first version cut a pit into the clay and took
    /// real clay blocks out of a deposit the player wants as much as an ore seam. Now:
    /// - The potter cuts a 3x3 pit one block deep, through grass and soil only. Natural
    ///   clay and rock are left standing. The soil dug out is real earth for the village.
    /// - At the centre goes a clay workings block (blocktypes/clayworkings.json), in the
    ///   hole if the centre was soil, on top if it was clay. Nothing natural is replaced.
    /// - The potter stands beside it and works it. Every shift of clay comes off that
    ///   block, at the share of clay surveyed under the plot, so the clay is the village's
    ///   and the deposit stays in the ground for anybody with a shovel. Now and then a
    ///   shift turns up a little soil instead.
    /// - The block drops nothing, so a player cannot farm it, and a broken one is put back.
    ///
    /// **What it gives comes from what is under it.** The survey reads the whole plot, from
    /// the surface down through the depth worldgen lays clay to, and writes down how much of
    /// the diggable ground is raw clay. A shift gives one raw clay block's drop scaled by
    /// that share. The survey is read again once a game day, so a deposit a player has dug
    /// out stops paying.
    ///
    /// **A shovel is required and worn**, on the pit and on every shift.
    ///
    /// This is the potter's job until the potter has a wheel and a kiln to stand at
    /// (BUILD_ORDER E7). Digging your own clay is where a potter starts.
    /// </summary>
    public class AiTaskVillagerClayPit : AiTaskVillagerWorkings
    {
        protected override EnumTrade Trade => EnumTrade.Potter;

        protected override EnumPlotKind PlotKind => EnumPlotKind.ClayPit;

        /// <summary>
        /// Not the workings base's stepped pit. The clay pit cuts its own 3x3 (see
        /// NextPitCut) and the potter stands beside the workings block on the surface.
        /// </summary>
        protected override bool DigsPit => false;

        protected override int WantedDepth => 0;

        /// <summary>The centre holds the workings block, so the potter stands beside it.</summary>
        protected override bool FaceAtCentre => false;

        public AiTaskVillagerClayPit(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        /// <summary>
        /// What the potter may cut: grass, soil and the like, never the deposit, never rock,
        /// never the village's own workings block.
        /// </summary>
        protected override bool IsGroundToCut(Block block)
        {
            if (!base.IsGroundToCut(block)) return false;
            string path = block.Code?.Path ?? "";
            if (path.StartsWith("rawclay-")) return false;
            if (IsWorkings(block)) return false;
            return !CompatLists.IsFaceRock(block);
        }

        private static bool IsWorkings(Block block)
            => block?.Code != null
            && block.Code.Domain == FoundriesFrontiersMod.ModId
            && block.Code.Path.StartsWith("clayworkings-");

        // --- deciding what to do next ---------------------------------------------------

        /// <summary>
        /// The pit first, then the survey, then the face beside the workings block.
        ///
        /// A face whose survey has not run yet gives nothing, and a turn that gives nothing
        /// gets the face skipped and, after enough of those, the plot struck out for good: a
        /// clay pit never regrows. So an unsurveyed face is an unfinished look, waited on
        /// until the survey reads the ground (which has its own end, MaxFailedSurveys).
        /// </summary>
        /// <summary>The last look handed out a pit cut, so the face cache predates it.</summary>
        private bool pitCutting;

        protected override BlockPos FindWork(Village village, VillagePlot plot)
        {
            if (plot == null || plot.Y <= 1) return null;
            if (!HoldsTradeTool()) { scanTruncated = true; return null; }

            BlockPos cut = NextPitCut(plot);
            if (cut != null)
            {
                // The pit changes the ground beside the workings, where the potter stands.
                // Forgotten now and again once the last cut has landed: the walk to and
                // the swing at a cut both ask where the face is, and a face remembered from
                // before the last cut stands over a hole that is not there any more.
                ForgetSurfaceFace();
                pitCutting = true;
                return cut;
            }
            if (pitCutting) { pitCutting = false; ForgetSurfaceFace(); }

            Prepare(village, plot);
            if (!plot.IsWorkable) return null;
            if (plot.ClayShare < 0) { scanTruncated = true; return null; }

            return base.FindWork(village, plot);
        }

        /// <summary>
        /// The next block of the 3x3 soil pit, top down, nearest first. Each column of the
        /// pit is cut down to the plot's ground level and no further, and a column stops at
        /// the first thing that is not this job's to cut: clay, rock, a player's block, the
        /// workings block.
        /// </summary>
        private BlockPos NextPitCut(VillagePlot plot)
        {
            IBlockAccessor ba = entity.World.BlockAccessor;
            BlockPos best = null;
            double bestDist = double.MaxValue;

            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    int x = plot.CentreX + dx, z = plot.CentreZ + dz;
                    if (!plot.Contains(x, z)) continue;

                    for (int y = plot.Y + 2; y >= plot.Y; y--)
                    {
                        var at = new BlockPos(x, y, z, 0);
                        Block block = ba.GetBlock(at);
                        if (block == null || block.Id == 0) continue;
                        if (block.IsLiquid()) break;
                        if (PlayerPlacements.Server?.IsPlayerPlaced(at) == true) break;
                        if (!IsCuttable(block, at)) break;
                        if (IsSkipped(at)) break;

                        double d = entity.Pos.SquareDistanceTo(at.ToVec3d().Add(0.5, 0, 0.5));
                        if (d < bestDist) { bestDist = d; best = at; }
                        break;
                    }
                }
            }
            return best;
        }

        // --- the workings block -----------------------------------------------------------

        /// <summary>
        /// Where the workings block is, or should go: the centre column, one above the
        /// ground there. In the pit if the centre was soil and has been cut, on top of the
        /// clay if the centre is clay. Null if the column has no ground in reach.
        /// </summary>
        private BlockPos WorkingsSpot(VillagePlot plot, out bool present)
        {
            present = false;
            IBlockAccessor ba = entity.World.BlockAccessor;

            // One already standing anywhere in the centre column is the one, wherever the
            // ground has moved to since. Only asking at the ground put a second one down
            // when a player dug the clay out from under the first, or stood a block on it.
            var probe = new BlockPos(plot.CentreX, 0, plot.CentreZ, 0);
            for (int y = plot.Y - 2; y <= plot.Y + 3; y++)
            {
                probe.Y = y;
                if (IsWorkings(ba.GetBlock(probe))) { present = true; return probe.Copy(); }
            }

            int g = Ground.InColumn(ba, new BlockPos(0), plot.CentreX, plot.CentreZ, plot.Y, 4);
            if (g < 0) return null;

            // The workings block is a half slab. Ground may land on it (standable) or under
            // it (not natural terrain), so both are asked.
            var top = new BlockPos(plot.CentreX, g, plot.CentreZ, 0);
            if (IsWorkings(ba.GetBlock(top))) { present = true; return top; }

            BlockPos above = top.UpCopy();
            if (IsWorkings(ba.GetBlock(above))) present = true;
            return above;
        }

        /// <summary>
        /// Makes sure the workings block is standing, putting it there if it is not. Done at
        /// the face, with the potter beside it, not from across the claim.
        ///
        /// Placed only into air, or over grass and snow the potter may clear: never over a
        /// natural block, a player's block or anything with a block entity. A spot something
        /// else has taken stays taken, and the shift gives nothing until it is free.
        /// </summary>
        private bool EnsureWorkings(VillagePlot plot)
        {
            BlockPos spot = WorkingsSpot(plot, out bool present);
            if (spot == null) return false;
            if (present) return true;

            IBlockAccessor ba = entity.World.BlockAccessor;
            Block there = ba.GetBlock(spot);
            bool free = there == null || there.Id == 0
                     || (!there.IsLiquid()
                         && there.BlockMaterial != EnumBlockMaterial.Soil
                         && PlayerPlacements.Server?.IsPlayerPlaced(spot) != true
                         && IsCuttable(there, spot));
            if (!free)
            {
                NoteWorkingsBlocked(plot, spot, there);
                return false;
            }

            Block workings = entity.World.GetBlock(new AssetLocation(
                FoundriesFrontiersMod.ModId, "clayworkings-" + ClayTypeOf(plot)));
            if (workings == null || workings.Id == 0)
            {
                NoteWorkingsBlocked(plot, spot, null);
                return false;
            }

            // Grass, snow or a loose stone on the spot is broken properly, with its drops
            // left on the ground, rather than overwritten into nothing.
            if (there != null && there.Id != 0) ba.BreakBlock(spot, null);

            ba.SetBlock(workings.BlockId, spot);
            ba.TriggerNeighbourBlockUpdate(spot);
            return true;
        }

        /// <summary>
        /// Takes the workings away from a pit given up on its survey. Not done when a plot
        /// is struck out for want of a face: an exhausted plot keeps its ground for ever, so
        /// the block on it stands in nobody's way.
        /// </summary>
        private void RemoveWorkings(VillagePlot plot)
        {
            BlockPos spot = WorkingsSpot(plot, out bool present);
            if (spot == null || !present) return;
            IBlockAccessor ba = entity.World.BlockAccessor;
            ba.SetBlock(0, spot);
            ba.TriggerNeighbourBlockUpdate(spot);
        }

        /// <summary>red, blue or fire, from the clay the survey found. Red when unknown.</summary>
        private static string ClayTypeOf(VillagePlot plot)
        {
            // ClayBlock is e.g. "game:rawclay-blue-none"; the type is the second code part.
            string code = plot?.ClayBlock;
            if (code == null) return "red";
            int colon = code.IndexOf(':');
            string path = colon >= 0 ? code.Substring(colon + 1) : code;
            string[] parts = path.Split('-');
            string type = parts.Length > 1 ? parts[1] : "red";
            return type == "blue" || type == "fire" ? type : "red";
        }

        private double nextWorkingsNoteAt;

        private void NoteWorkingsBlocked(VillagePlot plot, BlockPos spot, Block there)
        {
            if (Now < nextWorkingsNoteAt) return;
            nextWorkingsNoteAt = Now + 120;
            entity.Api.Logger.Notification(
                "[F&F] {0} cannot set up the clay workings of clay pit #{1} at {2}: {3}.",
                Label(), plot.Id, spot,
                there == null ? "the workings block did not resolve" : there.Code + " is in the way");
        }

        // --- a shift ----------------------------------------------------------------------

        /// <summary>
        /// A turn at the workings: the clay's share of a block's worth of clay, or now and
        /// then a little soil instead.
        ///
        /// The share does the work: a shift is one raw clay block's drop scaled by how much
        /// of the ground is clay, with the fraction carried to the next shift, so over many
        /// shifts the village gets exactly the rate the survey found, and no clay shift gives
        /// nothing (which would get the face skipped as unworkable).
        /// </summary>
        protected override ItemStack YieldAtFace(Village village, VillagePlot plot, out Block source)
        {
            source = null;
            BlockPos face = FacePos(plot);
            if (face == null || plot == null) return null;

            // Not surveyed yet, or the survey found no clay and gave the plot up.
            if (plot.ClayShare <= 0 || plot.ClayBlock == null) return null;

            // Nothing to work without the workings.
            if (!EnsureWorkings(plot)) return null;

            owedIfPaid = owedForPlot == plot.Id ? owed : 0;

            // A little earth now and then, the soil the clay sits in.
            float earthChance = GameMath.Clamp(FFConfig.Current.Work.ClayPitEarthChance, 0f, 1f);
            if (plot.OverburdenBlock != null && entity.World.Rand.NextDouble() < earthChance)
            {
                ItemStack soil = Sample(plot.OverburdenBlock, face, out source);
                if (soil != null) return soil;
            }

            ItemStack got = Sample(plot.ClayBlock, face, out source);
            if (got == null) return null;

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

        /// <summary>When the survey under this task's current plot was last read, in game days.</summary>
        private int surveyedPlot = int.MinValue;
        private double surveyedDay = double.NegativeInfinity;

        /// <summary>
        /// Gives the pit up for good, and tells the village to leave clay alone for a while.
        /// A pit fails its survey on the rim of a deposit or over thin clay, and siting puts
        /// the next one beside the last, so without the pause a village sited a row of
        /// failed pits one after another.
        /// </summary>
        private void GiveUp(Village village, VillagePlot plot)
        {
            plot.ClayShare = 0;
            RemoveWorkings(plot);
            Registry?.NotePlotEmpty(village, plot);
            Registry?.NoteNoClay(village);
        }

        /// <summary>
        /// Reads the ground under the whole plot, from the surface down through the depth
        /// worldgen lays clay to, and writes down how much of it is raw clay and which soil
        /// it sits in.
        ///
        /// Read once when the plot is new and again each game day after, since nothing the
        /// village does changes the deposit but a player digging it does. A few hundred
        /// block reads, once a day.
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
            var soils = new Dictionary<string, int>();
            var soilPick = new Dictionary<string, string>();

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
                        // overburden from, because the soil is sampled for ever and never
                        // broken. Cob, packed dirt, the workings block and anything built is
                        // not counted at all: it is not the deposit.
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
                // has dug out since the last look. Given up, so the village looks for clay
                // somewhere else.
                entity.Api.Logger.Notification(
                    "[F&F] {0} found {1:0}% clay under clay pit #{2}, under the {3:0}% worth working. Giving it up.",
                    Label(), share * 100f, plot.Id, floor * 100f);
                GiveUp(village, plot);
                return;
            }

            surveyedPlot = plot.Id;
            surveyedDay = entity.World.Calendar.TotalDays;
            bool first = plot.ClayShare < 0;
            BlockPos at = new BlockPos(plot.CentreX, plot.Y, plot.CentreZ, 0);

            string clayBlock = FirstThatSamples(clays, clayPick, at);
            if (clayBlock == null)
            {
                // Raw clay that gives nothing the clay pool takes: a resource table edited
                // to drop clay, or another mod's clay. Not a pit worth working.
                entity.Api.Logger.Warning(
                    "[F&F] The clay in clay pit #{0} gives nothing the village stores (resources.json?). Giving it up.",
                    plot.Id);
                GiveUp(village, plot);
                return;
            }

            plot.ClayShare = share;
            plot.ClayBlock = clayBlock;
            plot.OverburdenBlock = FirstThatSamples(soils, soilPick, at);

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
        /// Bony soil is natural ground but the earth pool refuses it.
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

        protected override string BlockedFaceHint
            => "There is nowhere beside the clay workings to stand: something built or growing all round it.";

        /// <summary>A clay pit with no face worth working was sited on the wrong ground.</summary>
        protected override void OnNothingToDo(Village village, VillagePlot plot)
        {
            base.OnNothingToDo(village, plot);

            if (plot != null && plot.State == EnumPlotState.Active)
            {
                entity.Api.Logger.VerboseDebug(
                    "[F&F] Clay pit #{0} has no face worth working. Something built or growing round it?",
                    plot.Id);
            }
        }
    }
}

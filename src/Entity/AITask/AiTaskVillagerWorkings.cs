using System;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Shared behaviour for a quarry and a mine: open the workings once, then work the
    /// face for as long as the village wants the material.
    ///
    /// **Why this is not a hole that keeps growing.** The first version of both jobs took
    /// the literal route: real blocks, broken one after another, for as long as there was
    /// rock. It produced a village slowly eating the landscape, and for the mine it meant
    /// villagers consuming the ore seams a player might want to work themselves. That is
    /// the wrong trade. Ground is shared with the player and a village should not swallow
    /// it, so the workings are cut once to a fixed, deliberate shape and after that the
    /// worker stands at the face and works it.
    ///
    /// So the excavation is bounded and the production is abstract, and that split is the
    /// rule rather than an excuse: **the shape of a plot is the village's business and
    /// the world outside it is the player's.** A quarry looks like a quarry, a mine has a
    /// mouth, and neither one keeps chewing.
    ///
    /// **The shape.** A stepped pit: deepest at the centre, one block shallower per ring
    /// outward, so it terraces up to ground level all the way round. That is what a real
    /// quarry looks like, and it matters mechanically too, because a single block step is
    /// something a villager can walk up and down. A sheer pit is a trap.
    ///
    /// The footprint is set by the depth rather than by the plot, so a deep working is a
    /// wider one and neither can spread past the plot's own bounds.
    /// </summary>
    public abstract class AiTaskVillagerWorkings : AiTaskVillagerWork
    {
        protected AiTaskVillagerWorkings(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        /// <summary>
        /// How deep the middle of the workings is cut, below the plot's ground level, as
        /// the job would like it.
        /// </summary>
        protected abstract int WantedDepth { get; }

        /// <summary>
        /// Whether the workings are a pit at all. False for ground that is worked where it
        /// lies: the face is the plot's own centre, the worker stands on it, and nothing
        /// below the surface is ever broken. Only what stands on the face spot (grass,
        /// snow, a loose stone) is cleared so there is room to stand.
        ///
        /// That is the clay pit. A pit cut into a clay deposit takes the deposit, and the
        /// deposit is the player's.
        /// </summary>
        protected virtual bool DigsPit => true;

        /// <summary>
        /// How deep it is actually cut.
        ///
        /// The pit terraces up one block per ring, so a pit D deep needs D rings of room
        /// to reach ground level again. A plot narrower than that gets a sheer wall at its
        /// boundary and a worker who cannot climb out of their own workings, which is the
        /// exact trap the stepping exists to avoid. So the plot has the last word.
        /// </summary>
        protected int Depth
        {
            get
            {
                if (!DigsPit) return 0;

                int wanted = Math.Max(1, WantedDepth);
                VillagePlot plot = Plot;
                if (plot == null) return wanted;

                int room = 1 + Math.Min((plot.Width - 1) / 2, (plot.Length - 1) / 2);
                return Math.Clamp(wanted, 1, Math.Max(1, room));
            }
        }

        /// <summary>
        /// What one turn at the face gives the village. Null means nothing this time.
        ///
        /// <paramref name="source"/> is the block the material is taken out of, and it is
        /// the block the tool gate is asked about. Those two used to be separate answers:
        /// the gate read the floor under the worker's feet and the yield came from a wall
        /// or from the seam, so a bare handed quarrier on a gravel floor took granite out
        /// of the wall forever. Whatever the yield is sampled from has to be named here.
        /// </summary>
        protected abstract ItemStack YieldAtFace(Village village, VillagePlot plot, out Block source);

        /// <summary>
        /// Called once the stack YieldAtFace offered has actually gone into the worker's
        /// hands. A turn refused for the tool or deferred for full hands never gets here, so
        /// anything a job counts per turn is settled here and not in YieldAtFace.
        /// </summary>
        protected virtual void FaceTurnPaid() { }

        /// <summary>How far above the plot's ground level overburden is still cleared.</summary>
        protected virtual int Overburden => 6;

        /// <summary>A cap on one scan of the workings, so a think stays a think.</summary>
        private const int MaxLookupsPerScan = 2600;

        /// <summary>
        /// Whether the face is open and standable, as of the last time a target was chosen.
        ///
        /// Cached rather than asked, because both the swing guard and the swing itself
        /// need the answer and each ask would be another walk of every column in the plot.
        /// It is refreshed in FindWork, which runs before every trip to a target, so it
        /// can never be more than one target out of date.
        ///
        /// **It is not the same question as "is there anything left to cut".** That was
        /// the first version and it was a free-stone hole: a worker whose pickaxe is too
        /// crude for the rock finds nothing it is allowed to cut, which looked exactly
        /// like a finished pit, so it stood on top of the untouched ground and produced
        /// stone out of the rock beneath its feet forever without ever breaking a block or
        /// wearing the tool. The face has to actually be a hole in the ground.
        /// </summary>
        private bool faceReady;

        /// <summary>
        /// Set by the last NextCutBlock when the face column's cut was refused only for
        /// the tool.
        ///
        /// "My pickaxe is too crude" and "this ground is worked out" are different answers.
        /// Treating the first as the second retired the plot permanently, and the village
        /// sited another one somewhere else, cut its topsoil off, failed on the rock again
        /// and left a permanent hole in the landscape each time for no stone.
        /// </summary>
        private bool cutBlockedByTool;

        /// <summary>Set by the last NextCutBlock when a block it wanted was skipped.</summary>
        private bool cutHitASkip;

        /// <summary>Whether the face's last refusal was for the tool, rather than anything else.</summary>
        private bool toolRefusedFace;

        /// <summary>Looks in a row that found only skipped work, since anything last succeeded.</summary>
        private int skippedLooks;

        /// <summary>
        /// How many such looks before a skip stops counting as an unfinished look. A look
        /// comes about every twenty seconds while idle and a skip lasts 45 to 90, so this
        /// is roughly four minutes, three or four retries of the face. A judgement, not a
        /// measurement.
        /// </summary>
        private const int MaxSkippedLooks = 12;

        /// <summary>Which plot skippedLooks and toolRefusedFace describe.</summary>
        private int patienceForPlot = int.MinValue;

        // --- the shape of the workings ------------------------------------------------

        /// <summary>
        /// How deep the column at (x, z) is cut. Zero for ground the workings never touch.
        ///
        /// Chebyshev rings, so the pit is square and every ring is exactly one block
        /// shallower than the one inside it. A villager can walk any of those steps.
        /// </summary>
        protected int CutDepthAt(VillagePlot plot, int x, int z)
        {
            int ring = Math.Max(Math.Abs(x - plot.CentreX), Math.Abs(z - plot.CentreZ));
            return Math.Max(0, Depth - ring);
        }

        /// <summary>The floor of the column at (x, z), which is ground level where untouched.</summary>
        protected int FloorAt(VillagePlot plot, int x, int z) => plot.Y - CutDepthAt(plot, x, z);

        /// <summary>
        /// Where the worker stands: the bottom of the pit, which is also the face.
        /// </summary>
        protected BlockPos FacePos(VillagePlot plot)
        {
            if (plot == null) return null;
            if (DigsPit) return new BlockPos(plot.CentreX, plot.Y - Depth + 1, plot.CentreZ, 0);
            return SurfaceFace(plot);
        }

        // --- the face of workings with no pit ----------------------------------------

        private BlockPos surfaceFace;
        private int surfaceFacePlot = int.MinValue;
        private double surfaceFaceAt = double.NegativeInfinity;

        /// <summary>
        /// Drops the cached surface face, for a job that has just changed the ground it
        /// stood on. A face read before the cut floats in the air after it.
        /// </summary>
        protected void ForgetSurfaceFace() => surfaceFace = null;

        /// <summary>How long a chosen surface face is trusted before the ground is read again.</summary>
        private const double SurfaceFaceTtlSec = 10;

        /// <summary>
        /// Where a worker with no pit stands: on the real ground, at the plot centre or the
        /// nearest spot round it with room to stand once grass and snow are cleared.
        ///
        /// Found rather than fixed. A face pinned to the plot's recorded height floated in
        /// the air over a centre that had been dug out (a clay pit from 0.21.0, which did
        /// cut a pit), and one block set down on the centre spot struck a good plot out for
        /// good, with all its clay still under it. Read from the ground, through Ground,
        /// with the eight columns round the centre to fall back on.
        ///
        /// Cached a few seconds, because every swing, pause and busy check asks for it and
        /// a trip compares the face it set out for with the face it arrives at.
        /// </summary>
        private BlockPos SurfaceFace(VillagePlot plot)
        {
            if (surfaceFace != null && surfaceFacePlot == plot.Id && Now - surfaceFaceAt < SurfaceFaceTtlSec)
            {
                return surfaceFace;
            }

            IBlockAccessor ba = entity.World.BlockAccessor;
            var probe = new BlockPos(0);
            BlockPos chosen = null;

            for (int i = FaceAtCentre ? 0 : 1; i < SurfaceOrder.Length && chosen == null; i++)
            {
                int x = plot.CentreX + SurfaceOrder[i][0];
                int z = plot.CentreZ + SurfaceOrder[i][1];
                if (!plot.Contains(x, z)) continue;

                int g = Ground.InColumn(ba, probe, x, z, plot.Y, 4);
                if (g < 0) continue;

                var foot = new BlockPos(x, g + 1, z, 0);
                var head = new BlockPos(x, g + 2, z, 0);
                if (RoomOrClearable(ba, foot) && RoomOrClearable(ba, head)) chosen = foot;
            }

            // Nowhere to stand. The first spot it may stand on, where FaceIsOpen will say
            // so and the plot strikes as any blocked face does.
            chosen ??= FaceAtCentre
                ? new BlockPos(plot.CentreX, plot.Y + 1, plot.CentreZ, 0)
                : new BlockPos(plot.CentreX + 1, plot.Y + 1, plot.CentreZ, 0);

            surfaceFace = chosen;
            surfaceFacePlot = plot.Id;
            surfaceFaceAt = Now;
            return chosen;
        }

        /// <summary>
        /// Whether a surface face may be the plot centre itself. False when the centre holds
        /// what is being worked, a clay pit's workings block, and the worker stands beside it.
        /// </summary>
        protected virtual bool FaceAtCentre => true;

        /// <summary>The centre first, then the four sides, then the corners.</summary>
        private static readonly int[][] SurfaceOrder =
        {
            new[] { 0, 0 },
            new[] { 1, 0 }, new[] { -1, 0 }, new[] { 0, 1 }, new[] { 0, -1 },
            new[] { 1, 1 }, new[] { -1, 1 }, new[] { 1, -1 }, new[] { -1, -1 },
        };

        private bool RoomOrClearable(IBlockAccessor ba, BlockPos pos)
        {
            Block b = ba.GetBlock(pos);
            if (b == null || b.Id == 0) return true;
            if (b.IsLiquid()) return false;
            return IsCuttable(b, pos);
        }

        // --- deciding what to do next --------------------------------------------------

        /// <summary>
        /// **No pickaxe, no workings.** Not even the soft cut at the top of the pit.
        ///
        /// The face cannot produce without a tool that wears, so a worker without one
        /// who started a pit would strip the topsoil by hand, reach the rock and then
        /// stand in a hole they cannot use, leaving it in the player's landscape. So the
        /// job does not start at all. The forager takes them instead, picking loose stone
        /// and loose ore off the ground, which is the small trickle a village earns its
        /// first pickaxe from. FetchTool sends them to the rack the moment one is made.
        /// </summary>
        protected override bool ShouldRun()
        {
            if (!HoldsTradeTool()) return false;
            return base.ShouldRun();
        }

        protected override BlockPos FindWork(Village village, VillagePlot plot)
        {
            if (plot == null || plot.Y <= 1) return null;

            // The tool broke partway through a run. Stop here, and say it is an
            // unfinished look so the plot is kept for when the next pickaxe comes.
            if (!HoldsTradeTool())
            {
                scanTruncated = true;
                return null;
            }

            // Patience belongs to a plot. A new one starts with all of it, and with no
            // memory of a tool refusal at somebody else's face.
            if (plot.Id != patienceForPlot)
            {
                patienceForPlot = plot.Id;
                skippedLooks = 0;
                toolRefusedFace = false;
            }

            // Cutting comes first. A face that is not open yet cannot be worked.
            faceReady = false;

            BlockPos cut = NextCutBlock(plot);
            if (cut != null) return cut;

            BlockPos face = FacePos(plot);
            if (face == null) return null;

            if (IsSkipped(face))
            {
                // A skip is temporary, so a skipped face is not proof of an empty plot.
                // Striking on the first one retired quarries for good after a minute of a
                // flooded or briefly unreachable pit, and Quarry and MineHead never regrow,
                // so the village dug a new hole somewhere else.
                //
                // But a skip that never clears is a dead face, and treating that as
                // unfinished forever held the plot for the rest of the save, because the
                // day clock never retires a plot with a worker on it. So patience runs out:
                // a face refused for the tool is waited on indefinitely, which is the
                // honest state of a village with no pickaxe; anything else gets a few
                // minutes and then strikes as it always did.
                if (toolRefusedFace || ++skippedLooks <= MaxSkippedLooks) scanTruncated = true;
                return null;
            }

            if (!FaceIsOpen(plot, face))
            {
                // Blocked only by the pickaxe is not blocked for good. Say it is an
                // unfinished look so the base does not strike the plot as empty.
                if (cutBlockedByTool) scanTruncated = true;

                // A cut skipped as unreachable may be what is holding the face shut. Same
                // patience as a skipped face, and no more.
                else if (cutHitASkip && ++skippedLooks <= MaxSkippedLooks) scanTruncated = true;

                // Nothing left that this worker may cut, and the face is still in the
                // ground. Something is in the way that the job will not touch: rock above
                // the pickaxe it is carrying, water, a seam of ore it is leaving alone, or
                // a wall somebody built. Say so rather than stand on the roof of the pit
                // pretending to work it.
                NoteBlockedFace(plot, face);
                return null;
            }

            faceReady = true;
            Prepare(village, plot);
            return face;
        }

        /// <summary>
        /// Whether the face is a hole a person can stand in: air at head height, air at
        /// foot height, and something solid underfoot.
        ///
        /// Two reads and a third, against a scan of the whole plot. Cheap enough to be the
        /// thing that is actually trusted.
        /// </summary>
        private bool FaceIsOpen(VillagePlot plot, BlockPos face)
        {
            IBlockAccessor ba = entity.World.BlockAccessor;

            Block at = ba.GetBlock(face);
            if (at != null && at.Id != 0 && !at.IsLiquid()) return false;

            Block head = ba.GetBlock(face.UpCopy());
            if (head != null && head.Id != 0 && !head.IsLiquid()) return false;

            Block under = ba.GetBlock(face.DownCopy());
            return under != null && under.Id != 0;
        }

        private double nextBlockedNoteAt;

        private void NoteBlockedFace(VillagePlot plot, BlockPos face, Block at = null)
        {
            if (Now < nextBlockedNoteAt) return;
            nextBlockedNoteAt = Now + 120;

            at ??= entity.World.BlockAccessor.GetBlock(face);
            entity.Api.Logger.Notification(
                "[F&F] {0} cannot open the face of plot #{1}: {2} is in the way and will not be cut. {3}",
                Label(), plot.Id, at?.Code?.ToString() ?? "something", BlockedFaceHint);
        }

        /// <summary>The likely reason a face will not open, said after the block in the way.</summary>
        protected virtual string BlockedFaceHint
            => "Usually the rock needs a better pickaxe than tier " + (Villager?.ToolTier ?? 0) + ".";

        /// <summary>
        /// Anything the job wants done once, the first time the face is ready. The mine
        /// surveys its seam here. Called on every trip, so it must be cheap when there is
        /// nothing to do.
        /// </summary>
        protected virtual void Prepare(Village village, VillagePlot plot) { }

        /// <summary>
        /// The highest block still standing above where the workings want the ground.
        ///
        /// Top down, always. Taking the block under an overhang drops a column of gravel
        /// on somebody's head and leaves them standing in a hole with the rest of the
        /// face out of reach.
        /// </summary>
        private BlockPos NextCutBlock(VillagePlot plot)
        {
            IBlockAccessor ba = entity.World.BlockAccessor;
            int looked = 0;
            cutBlockedByTool = false;
            cutHitASkip = false;

            // **No pit: only the room to stand.** The two blocks at the face, head first so
            // nothing is left hanging. Nothing higher matters to a person standing there,
            // and scanning the six blocks of overburden above it sent the worker after
            // canopy it could not reach and stopped at any log in the column.
            if (!DigsPit)
            {
                BlockPos foot = FacePos(plot);
                if (foot == null) return null;
                BlockPos[] room = { foot.UpCopy(), foot };
                foreach (BlockPos at in room)
                {
                    Block block = ba.GetBlock(at);
                    if (block == null || block.Id == 0 || block.IsLiquid()) continue;
                    if (!IsCuttable(block, at)) return null;     // FaceIsOpen will say so
                    if (IsSkipped(at)) { cutHitASkip = true; return null; }
                    return at;
                }
                return null;
            }

            BlockPos best = null;
            double bestDist = double.MaxValue;

            for (int x = plot.MinX; x <= plot.MaxX; x++)
            {
                for (int z = plot.MinZ; z <= plot.MaxZ; z++)
                {
                    if (CutDepthAt(plot, x, z) <= 0) continue;

                    double dx = x + 0.5 - entity.Pos.X;
                    double dz = z + 0.5 - entity.Pos.Z;
                    if (dx * dx + dz * dz >= bestDist) continue;

                    int floor = FloorAt(plot, x, z);

                    for (int y = plot.Y + Overburden; y > floor; y--)
                    {
                        if (++looked > MaxLookupsPerScan) return best;

                        var at = new BlockPos(x, y, z, 0);
                        Block block = ba.GetBlock(at);
                        if (block == null || block.Id == 0) continue;

                        // IsCuttable, never IsTarget. IsTarget has to answer for the face
                        // as well, and the face sits in the centre column of this very
                        // scan, so asking it here is a straight recursion into a stack
                        // overflow the first time a worker looks at a finished pit.
                        if (!IsCuttable(block, at))
                        {
                            // Only the face column counts. A ring of hard rock out at the
                            // edge does not stop the face opening, and letting it count
                            // held a worker on a pit blocked by something else entirely,
                            // blaming the pickaxe.
                            if (x == plot.CentreX && z == plot.CentreZ
                                && IsGroundToCut(block) && !ToolIsGoodEnough(block, at)) cutBlockedByTool = true;
                            break;
                        }
                        if (IsSkipped(at))
                        {
                            // Temporarily out of play is not finished, for a while. FindWork
                            // decides how long; see there.
                            cutHitASkip = true;
                            break;
                        }

                        double d = entity.Pos.SquareDistanceTo(at.ToVec3d().Add(0.5, 0, 0.5));
                        if (d < bestDist) { bestDist = d; best = at; }
                        break;
                    }
                }
            }

            return best;
        }

        // --- doing it -------------------------------------------------------------------

        protected override bool Work(BlockPos pos)
        {
            Village village = Home;
            BlockPos face = FacePos(Plot);

            // Standing at the face of a finished working. This is the produce step.
            if (face != null && faceReady && pos.Equals(face))
            {
                // The tool gate again, and it has to be here as well as on the cut.
                //
                // A pit through deep topsoil can be dug by hand all the way to the rock,
                // so a worker with nothing good enough for the rock can reach an open face
                // legitimately. Without this they stand in a finished pit taking stone out
                // of the bed with their fingers, which is free stone and makes the tool
                // rack decoration.
                ItemStack got = YieldAtFace(village, Plot, out Block source);
                if (got == null) { toolRefusedFace = false; return false; }

                // Asked of the block the material actually comes from, never of whatever
                // happens to be underfoot.
                // And a tool in hand that the work wears down. A tier test alone passes
                // for gravel and soil with empty hands, and the face breaks no block, so
                // a bare-handed quarrier on a gravel pit took stone every shift forever
                // with nothing broken and nothing worn. A player digging the same gravel
                // breaks it; a face that never breaks anything must cost a tool instead.
                //
                // A refusal here makes the base skip the face for a while, and FindWork
                // reports a skipped face as an unfinished look, never as an empty plot.
                // "My pickaxe is too crude" is not "this ground is worked out".
                if (!ToolIsGoodEnough(source, face) || !HoldsTradeTool())
                {
                    toolRefusedFace = true;
                    NoteBlockedFace(Plot, face, source);
                    return false;
                }
                toolRefusedFace = false;

                // Asked before producing, because what a face gives is not decided until
                // the swing lands and the base cannot check it in advance the way it does
                // for a block. A miner holding stone who has just struck ore should carry
                // the stone home, not drop the ore on the floor.
                if (Villager.IsCarrying && !Villager.CarriedStack.Satisfies(got))
                {
                    DeferForFullHands = true;
                    return false;
                }

                // Counted rather than assumed. TryCarry reports what is in the hands
                // afterwards rather than what it took, so full hands look like success
                // unless the difference is measured.
                int held = Villager.CarriedCount;
                int wanted = got.StackSize;
                Harvest(got);
                int gained = Villager.CarriedCount - held;

                if (gained <= 0)
                {
                    DeferForFullHands = true;
                    return false;
                }

                // What would not fit falls at the face rather than ceasing to exist. The
                // same thing breaking a block does with a load too big for one pair of
                // hands, and it means a player can walk into a working quarry and find
                // the overspill on the floor.
                if (gained < wanted)
                {
                    ItemStack spill = got.Clone();
                    spill.StackSize = wanted - gained;
                    entity.World.SpawnItemEntity(spill, face.ToVec3d().Add(0.5, 0.5, 0.5));
                }

                WearTool();
                skippedLooks = 0;
                FaceTurnPaid();
                return true;
            }

            int before = entity.World.BlockAccessor.GetBlock(pos)?.Id ?? 0;
            BreakAndCarry(pos);
            int after = entity.World.BlockAccessor.GetBlock(pos)?.Id ?? 0;

            // BreakAndCarry wears the tool itself now, so this only reports the outcome.
            if (after == before) return false;
            skippedLooks = 0;
            return true;
        }

        /// <summary>
        /// A shift at the face costs a full turn of work, not the breath between two
        /// blocks. The base charges the working time on arrival, and a worker who never
        /// goes anywhere would otherwise never pay it again.
        /// </summary>
        protected override float PauseAfter(BlockPos done)
        {
            BlockPos face = FacePos(Plot);
            return face != null && done != null && done.Equals(face)
                ? WorkTimeSec
                : base.PauseAfter(done);
        }

        /// <summary>
        /// Stay at the face until both hands are full, then go and empty them.
        ///
        /// Without the carry check this returns true forever and the worker never hauls,
        /// which reads as a villager standing in a pit swinging at nothing while the
        /// storehouse stays empty.
        /// </summary>
        protected override bool StillBusyAt(BlockPos pos)
        {
            // Only a face that is being worked. A cut can land on the face position too (the
            // quarry's last centre block, or grass on a surface face), and holding on to it
            // there swung at the air it left, failed, and skipped the face for 45 seconds.
            if (!faceReady) return false;

            BlockPos face = FacePos(Plot);
            if (face == null || !pos.Equals(face)) return false;

            return Villager != null && Villager.CarriedCount < HaulThreshold;
        }

        /// <summary>
        /// The base checks this before every swing, and at a finished face the block being
        /// worked is air, so the face has to answer for itself.
        /// </summary>
        protected override bool IsTarget(Block block, BlockPos pos)
        {
            if (Plot == null || Plot.Y <= 1) return false;

            BlockPos face = FacePos(Plot);
            if (face != null && faceReady && pos.Equals(face)) return true;

            return IsCuttable(block, pos);
        }

        /// <summary>Whether this block is part of the ground the workings are shaping.</summary>
        protected virtual bool IsCuttable(Block block, BlockPos pos)
        {
            return IsGroundToCut(block) && ToolIsGoodEnough(block, pos);
        }

        /// <summary>
        /// The first code parts of the blocks worldgen lays down as ground and as what
        /// grows on it, read from the 1.22.7 stone, soil and plant blocktypes. Anything
        /// else in a pit is somebody's, and is left standing.
        /// </summary>
        private static readonly System.Collections.Generic.HashSet<string> NaturalGround =
            new System.Collections.Generic.HashSet<string>
            {
                "rock", "crackedrock", "regolith",
                "gravel", "dirtygravel", "muddygravel", "sludgygravel",
                "sand", "sandwavy",
                "soil", "forestfloor", "bonysoil", "peat", "rawclay",
                "loosestones", "looseboulders", "looseflints",
                "tallgrass", "tallfern", "tallplant", "fern", "flower", "herb", "mushroom",
                "lichen", "hanginglichen", "fallenleaves", "wildvine",
                "leaves", "leavesbranchy", "leavesnarrow",

                // Scatter worldgen leaves lying about, which the old material test cut
                // and which, standing on the face column, read as a blocked face: four of
                // those and the pit was given up as worked out. Several declare no
                // material and so are Stone by default.
                "loosestick", "looseores", "seashell", "bonyremains", "termitemound",
                "stalagsection", "meteorite", "crystal", "saltpeter",
                "sapling", "ferntree", "bamboo", "bambooleaves",
                "barrelcactus", "saguarocactus", "silvertorchcactus",
                "wildvinestatic", "leavesbranchystatic", "mosslayertinted",

                // Snow on the floor of the pit. Weather lays layers on an open face every
                // winter, and worldgen lays one snowblock as the polar surface. Neither was
                // ever cut, so FaceIsOpen saw "not air" and struck the pit out.
                "snowlayer", "snowblock",
            };

        /// <summary>
        /// Whether a block is the kind of ground the workings shape, before asking about
        /// the tool. Split out so that a cut refused for the tool alone can be told apart
        /// from a cut refused because the block is not the workings' business.
        /// </summary>
        protected virtual bool IsGroundToCut(Block block)
        {
            if (block == null || block.Id == 0) return false;
            if (block.IsLiquid()) return false;

            // Never anything with a block entity behind it. That is how a working sited a
            // shade too close to a storehouse eats the storehouse.
            if (block.EntityClass != null) return false;

            string path = block.Code?.Path;
            if (path == null) return false;

            // Ore in the way of the cut is left standing. It belongs to whoever comes
            // down here with a pickaxe of their own.
            if (block.BlockMaterial == EnumBlockMaterial.Ore) return false;
            if (path.StartsWith("ore-")) return false;

            // **Natural ground by code, not by material.** This used to take anything of
            // Stone, Gravel, Sand, Soil, Plant or Leaves material and then name the
            // worked blocks to leave alone, and the list was always short: aged, cracked,
            // mossy and lichen stone bricks, mossy cobblestone, plaster, quartz, stone
            // paths, daub, rockpolished (the real code; the list said polishedrock) and
            // anything with no blockmaterial key, which defaults to Stone. A pit cut every
            // one of them as overburden. Now only what worldgen lays down is cut.
            //
            // A block from another mod passes if config/compat.json or the rock strata
            // vouch for it (CompatLists.MayCutByMaterial), so a modpack's own rock and
            // soil are still worked without being named here.
            //
            // The list below is the game's own, so it applies to the game domain only (plus
            // rock the strata place there). Another mod's block goes by compat.json.
            if (CompatLists.IsVanilla(block))
            {
                if (!NaturalGround.Contains(block.FirstCodePart()) && !CompatLists.IsStrataRock(block)) return false;
            }
            else
            {
                if (!IsGroundMaterial(block.BlockMaterial) || !CompatLists.MayCutByMaterial(block)) return false;
                if (block.BlockMaterial == EnumBlockMaterial.Plant && path.StartsWith("crop")) return false;
            }

            // Leaves a player placed carry "-placed" in their code.
            if (path.Contains("-placed")) return false;

            // Worked stone and the rest of config/compat.json's builtPrefixes, for a modded
            // block that got past the line above. A quarry does not eat walls.
            if (CompatLists.StartsWithAny(path, CompatLists.BuiltPrefixes)) return false;

            return true;
        }

        /// <summary>The materials ground is made of, for a modded block that compat.json vouches for.</summary>
        private static bool IsGroundMaterial(EnumBlockMaterial m) =>
            m == EnumBlockMaterial.Stone || m == EnumBlockMaterial.Gravel || m == EnumBlockMaterial.Sand
            || m == EnumBlockMaterial.Soil || m == EnumBlockMaterial.Plant || m == EnumBlockMaterial.Leaves
            || m == EnumBlockMaterial.Snow;

        /// <summary>
        /// What a block gives without breaking it, used to work out what a face produces.
        ///
        /// Asking the block itself rather than naming an item keeps this working for
        /// modded rock, modded ore and any rock type the game adds later.
        /// </summary>
        protected ItemStack SampleDropOf(Block block, BlockPos pos)
        {
            if (block == null || block.Id == 0) return null;

            ItemStack[] drops = SafeDrops.Of(block, entity.World, pos);
            if (drops == null) return null;

            var table = CachedTable;

            foreach (ItemStack drop in drops)
            {
                if (drop == null || drop.StackSize <= 0) continue;
                if (table != null && table.Classify(drop) == null) continue;
                return drop;
            }

            return null;
        }
    }
}

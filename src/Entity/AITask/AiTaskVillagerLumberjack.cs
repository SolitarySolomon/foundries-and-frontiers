using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Fells trees in the village woodlot, gathers the timber, and plants what comes back.
    ///
    /// **The game already knows how to fell a tree, and it is the axe that does it, not
    /// the block.** `ItemAxe.OnBlockBrokenWith` finds the whole tree from the block being
    /// cut and takes it down, respecting the game's own idea of what one tree is, its
    /// felling groups, the reduced drops from leaves and branchy wood, and the axe's
    /// durability. This task had a flood fill of its own for a while, which was a
    /// reimplementation of something already there and would have drifted out of step
    /// with the real rules the first time the game changed them.
    ///
    /// So the lumberjack swings the axe the way a player does, and the reason a villager
    /// with no axe only gets one log is the same reason a player with no axe only gets
    /// one log. That makes the tool matter for a real reason rather than as a speed
    /// multiplier, and it is why villagers are handed one.
    ///
    /// The timber lands on the ground, because that is what the game's felling does, and
    /// the lumberjack then gathers it. That reads better than logs teleporting into
    /// somebody's arms, and it means a player who wanders past a fresh stump finds what
    /// the villager has not picked up yet.
    ///
    /// Replanting does not run on vanilla luck. Leaf drops are rare enough that a woodlot
    /// living off them thins out and never recovers, so a lumberjack keeps a set number of
    /// saplings from each tree they fell. That is a lumberjack's skill, not a change to
    /// the world: a player breaking the same leaves gets exactly what they always did.
    /// </summary>
    public class AiTaskVillagerLumberjack : AiTaskVillagerWork
    {
        protected override EnumTrade Trade => EnumTrade.Lumberjack;

        /// <summary>The forester (E4) works the woodlot the lumberjack did, from tier 2.</summary>
        protected override bool ServesTrade(EnumTrade trade) => trade == EnumTrade.Lumberjack || trade == EnumTrade.Forester;

        /// <summary>A spot this run means to plant a kept sapling on, when there was no tree to fell.</summary>
        private BlockPos plantAt;

        /// <summary>The planting spot has no soil under it: a bed is laid first, paid in earth (E4).</summary>
        private bool plantNeedsBed;

        /// <summary>What a woodlot's bed is laid with.</summary>
        private const string BedSoilCode = "soil-medium-none";

        protected override EnumPlotKind PlotKind => EnumPlotKind.Woodlot;

        /// <summary>Trunks stand on the ground, so there is no point looking far below it.</summary>
        protected override int VerticalSearch => 3;

        /// <summary>
        /// Felling a whole tree is one long action rather than one block's worth of work.
        /// </summary>
        private const float FellTimeMultiplier = 3f;

        protected override float WorkTimeSec => plantAt != null ? base.WorkTimeSec : base.WorkTimeSec * FellTimeMultiplier;

        /// <summary>The last action was a planting: work, but no yield.</summary>
        private bool lastWasPlant;

        /// <summary>How far from the stump to look for what the tree dropped.</summary>
        private const float GatherRangeBlocks = 7f;

        /// <summary>Ticks spent gathering before giving up on what is left on the ground.</summary>
        private const int GatherAttempts = 4;

        /// <summary>How far from the stump the second and later saplings may go.</summary>
        private const int ReplantSpreadBlocks = 4;

        /// <summary>
        /// How long a tree that would spill over the plot edge is left alone. Long,
        /// because the reason is the tree's shape and trees do not change shape quickly.
        /// It is not forever, because the woodlot or the tree can change.
        /// </summary>
        private const double SpillRefusalSec = 600;

        private BlockPos lastStump;
        private int gathering;

        /// <summary>
        /// When the last tree came down, in world milliseconds. Gathering only picks up
        /// items that appeared after this, so a villager collects what the tree dropped
        /// and not what somebody else left lying in the woodlot.
        /// </summary>
        private long felledAtMs;

        /// <summary>Trees the axe would have taken past the plot edge, and until when.</summary>
        private readonly Dictionary<BlockPos, double> spillsOver = new Dictionary<BlockPos, double>();

        public AiTaskVillagerLumberjack(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        /// <summary>
        /// **No axe, no felling.** Logs need mining tier 1, so a bare-handed swing never
        /// passes ToolIsGoodEnough and takes nothing. A lumberjack without an axe walked
        /// to every tree in turn, skipped each, ran out of targets, and gave a full
        /// woodlot up as empty, which then aged out and sent the village looking for
        /// another. Without an axe the forager takes them instead, and FetchTool sends
        /// them to the rack once one is made.
        /// </summary>
        protected override bool ShouldRun()
        {
            if (AxeSlot() == null) return false;
            return base.ShouldRun();
        }

        protected override BlockPos FindWork(Village village, VillagePlot plot)
        {
            // The axe broke partway through a run. An unfinished look, not an empty plot,
            // so the woodlot is kept for when the next axe comes.
            if (AxeSlot() == null)
            {
                scanTruncated = true;
                return null;
            }
            plantAt = null;
            plantNeedsBed = false;
            BlockPos found = base.FindWork(village, plot);
            if (found != null || scanTruncated) return found;

            // E4: nothing standing to fell, so plant. Only from saplings the village kept,
            // never made up here: a village with none has to wait for one, or trade.
            plantAt = PlantingSpot(village, plot, bed: false);
            if (plantAt == null)
            {
                // A woodlot on bare rock or gravel: lay a soil bed and plant on that, so a
                // village founded on stone is not wood-locked for ever. Paid in earth.
                plantAt = PlantingSpot(village, plot, bed: true);
                plantNeedsBed = plantAt != null;
            }
            return plantAt;
        }

        /// <summary>
        /// A fresh run starts with no tree in progress.
        ///
        /// A lumberjack is interrupted constantly, by sleep, by fetching a tool, by a
        /// fight. Carrying the gathering count across that sent the villager to a new
        /// tree, had them spend four ticks gathering round the old stump, credited each
        /// tick as work, and then blacklisted the new tree, which had never been felled.
        /// </summary>
        protected override void OnStart()
        {
            base.OnStart();
            gathering = 0;
            lastStump = null;
        }

        /// <summary>
        /// A trunk block standing on the ground.
        ///
        /// Only the base counts, so a villager walks to the foot of a tree rather than
        /// trying to reach a branch twenty blocks up, and so the axe is swung at the
        /// block the game expects a tree to be felled from.
        /// </summary>
        protected override bool IsTarget(Block block, BlockPos pos)
        {
            if (!IsLog(block)) return false;
            if (spillsOver.TryGetValue(pos, out double until) && Now < until) return false;

            Block below = entity.World.BlockAccessor.GetBlock(pos.DownCopy());
            return !IsLog(below);
        }

        protected override bool Work(BlockPos pos)
        {
            // Still picking up the last tree, if this is still the last tree. A target
            // anywhere else means the gathering was left unfinished, and the right thing
            // is to let it go rather than gather round a stump fifteen blocks away.
            lastWasGather = false;
            lastWasPlant = false;
            if (plantAt != null && plantAt.Equals(pos))
            {
                plantAt = null;
                lastWasPlant = true;
                if (plantNeedsBed)
                {
                    plantNeedsBed = false;
                    if (!LayBed(pos)) return false;
                }
                bool planted = PlantKept(pos);
                // Planting is tending the woodlot: no yield, but it is not idle, or the
                // village retires the plot while it is being replanted.
                if (planted) Registry?.NotePlotWorked(Home, Plot, 0f);
                return planted;
            }
            if (gathering > 0 && lastStump != null && lastStump.Equals(pos))
            {
                lastWasGather = true;
                gathering--;
                int got = Gather(lastStump);

                // Nothing left on the ground is the end of the gathering, not a reason to
                // stand at the stump for the rest of the count and book each tick as work.
                if (got <= 0) gathering = 0;
                return got > 0;
            }
            gathering = 0;

            ItemSlot axeSlot = AxeSlot();
            if (axeSlot?.Itemstack?.Collectible is ItemAxe axe)
            {
                // **The ground belongs to the player, and the axe does not know where the
                // plot ends.** The game's felling floods out from the stump through every
                // block of the same felling group inside a cone that widens with height,
                // so a trunk near the edge of the woodlot takes its canopy, and any
                // neighbouring tree of the same species, down with it, well past the
                // boundary. The game will say exactly which blocks a swing would take,
                // because FindTree is the same call the swing makes, so ask it first and
                // leave a tree alone if any of it is outside.
                Stack<BlockPos> tree = axe.FindTree(entity.World, pos, out _, out _);
                if (tree.Count > 0 && !AllInsidePlot(tree))
                {
                    spillsOver[pos.Copy()] = Now + SpillRefusalSec;
                    entity.Api.Logger.VerboseDebug(
                        "[F&F] Left the tree at {0} standing: felling it would reach past the woodlot.", pos);
                    return false;
                }

                var selection = new BlockSelection
                {
                    Position = pos.Copy(),
                    Face = BlockFacing.NORTH,
                    HitPosition = new Vec3d(0.5, 0.5, 0.5)
                };

                Block before = entity.World.BlockAccessor.GetBlock(pos);
                List<ItemStack> saplings = SaplingsFor(before);

                // The game's own felling. It breaks the whole tree, damages the axe once
                // per log, and plays the tree-fell sound. It copes with a non-player
                // entity: the player it would have credited simply stays null.
                felledAtMs = entity.World.ElapsedMilliseconds;
                axe.OnBlockBrokenWith(entity.World, entity, axeSlot, selection);

                // The swing damaged the axe, and may have broken it. That happened on the
                // slot, so the villager's own record of what it is holding has to be told.
                Villager.RefreshHands();

                // Report what happened, not what was attempted. The axe can decline a
                // block it does not think is a tree, and then the stump is still there.
                if (IsLog(entity.World.BlockAccessor.GetBlock(pos))) return false;

                entity.Api.Logger.VerboseDebug("[F&F] Felled a tree at {0} with an axe.", pos);

                // Replant now, on the stump, while the stump is known to be the stump.
                // This used to wait for the gathering to finish, and the gathering's last
                // tick decided whether it happened, so most big trees were never replaced.
                Replant(pos, saplings);

                lastStump = pos.Copy();
                gathering = GatherAttempts;
                Gather(pos);
                return true;
            }

            // No axe, so one log at a time, exactly as it would be for a player. The
            // village will notice its wood coming in slowly, which is the pressure that
            // makes a tool worth making.
            return BreakAndCarry(pos) > 0;
        }

        /// <summary>Whether the last Work call was picking up after a fell rather than a fell.</summary>
        private bool lastWasGather;

        /// <summary>
        /// The fell is the work. Picking up after it is not another unit of yield, and
        /// counting it as one booked a single tree five times over and kept clearing the
        /// woodlot's quiet stamp while the lumberjack only stood at a stump.
        /// </summary>
        protected override float PlotCreditFor(BlockPos done) => lastWasGather || lastWasPlant ? 0f : 1f;

        /// <summary>
        /// Whether every block the felling would take is inside this woodlot and outside
        /// every land claim that stops the village. A woodlot is sited clear of claims, but
        /// a claim can be laid over part of one between two day checks, and the whole tree
        /// is asked about, not only its stump: a felling never reaches into a claim.
        /// </summary>
        private bool AllInsidePlot(IEnumerable<BlockPos> blocks)
        {
            VillagePlot plot = Plot;
            if (plot == null) return false;
            Village village = Home;
            foreach (BlockPos p in blocks)
            {
                if (!plot.Contains(p)) return false;
                if (!LandClaims.Allows(village, p)) return false;
            }
            return true;
        }

        /// <summary>
        /// Still gathering counts as unfinished business, so the work loop keeps the
        /// villager at the stump instead of deciding the job is done the moment the block
        /// it sent them to stops being a tree.
        /// </summary>
        protected override bool StillBusyAt(BlockPos pos)
            => (gathering > 0 && lastStump != null && lastStump.Equals(pos)) || (plantAt != null && plantAt.Equals(pos));

        // --- the axe -------------------------------------------------------------------

        /// <summary>
        /// The villager's axe, as a slot the game's own code will accept.
        ///
        /// A real slot rather than a dummy, because the axe damages what it is swung with
        /// and a dummy would mean an axe that never wears out.
        /// </summary>
        private ItemSlot AxeSlot()
        {
            ItemSlot slot = entity.RightHandItemSlot;
            return slot?.Itemstack?.Collectible is ItemAxe ? slot : null;
        }

        // --- picking the timber up -------------------------------------------------------

        /// <summary>
        /// Collects what the felled tree left on the ground.
        ///
        /// Only what the village has a use for, and only what will fit in one pair of
        /// hands. Anything else stays where it fell, which is the right outcome: a
        /// villager is not a vacuum cleaner and a player walking past a fresh stump should
        /// find the leftovers.
        /// </summary>
        private int Gather(BlockPos around)
        {
            if (around == null) return 0;

            VillagePlot plot = Plot;
            if (plot == null) return 0;

            Entity[] loose = entity.World.GetEntitiesAround(
                around.ToVec3d().Add(0.5, 0.5, 0.5),
                GatherRangeBlocks, GatherRangeBlocks,
                e => e is EntityItem);

            int taken = 0;
            foreach (Entity e in loose)
            {
                if (e is not EntityItem drop) continue;

                // Only what this tree dropped, inside this woodlot. A player's dropped
                // pickaxe three blocks from a stump is not timber, and an item that was
                // already lying there before the swing did not come off this tree.
                if (!plot.Contains(drop.Pos.AsBlockPos)) continue;
                if (drop.itemSpawnedMilliseconds < felledAtMs) continue;
                if (!string.IsNullOrEmpty(drop.ByPlayerUid)) continue;

                ItemStack stack = drop.Slot?.Itemstack;
                if (stack == null) continue;

                int got = Harvest(stack);
                if (got <= 0) continue;

                taken += got;
                stack.StackSize -= got;
                if (stack.StackSize <= 0) drop.Die(EnumDespawnReason.PickedUp);
                else drop.Slot.MarkDirty();

                if (Villager.CarriedCount >= VillagerCarry.CarryCapacity) break;
            }

            if (taken > 0)
            {
                entity.Api.Logger.VerboseDebug("[F&F] Gathered {0} from the ground at {1}", taken, around);
            }
            return taken;
        }

        // --- saplings ---------------------------------------------------------------------

        /// <summary>
        /// Takes the saplings a felled tree is worth, before it comes down.
        ///
        /// This is the lumberjack's skill and nothing else. It creates saplings in their
        /// hands rather than changing what leaves drop, so a player breaking the same
        /// leaves gets exactly the same rare chance they always did.
        /// </summary>
        private List<ItemStack> SaplingsFor(Block log)
        {
            var saplings = new List<ItemStack>();

            int want = FFConfig.Current.Work.SaplingsPerTree;
            if (want <= 0) return saplings;

            var catalogue = CachedCatalogue;
            if (catalogue?.HasSaplings != true) return saplings;

            Block sapling = catalogue.SaplingForLog(log, entity.World.Rand);
            if (sapling == null) return saplings;

            for (int i = 0; i < want; i++) saplings.Add(new ItemStack(sapling));
            return saplings;
        }

        /// <summary>
        /// Puts the saplings into the ground: the first on the stump, the rest on free
        /// ground nearby inside the woodlot.
        ///
        /// SaplingsPerTree used to be half fiction. Only one sapling ever went in, on the
        /// stump, and the rest were thrown away. Each one now gets its own roll against
        /// ReplantChance and its own spot. A sapling with nowhere to go is dropped, not
        /// kept, because carrying it to the next tree is how the old version ended up
        /// planting on the wrong stump.
        /// </summary>
        private void Replant(BlockPos stump, List<ItemStack> saplings)
        {
            if (saplings == null || saplings.Count == 0) return;
            VillagePlot plot = Plot;
            if (plot == null) return;

            IBlockAccessor ba = entity.World.BlockAccessor;
            float chance = FFConfig.Current.Work.ReplantChance;
            int planted = 0;

            for (int i = 0; i < saplings.Count; i++)
            {
                Block sapling = saplings[i].Block;
                if (sapling == null) continue;
                if (entity.World.Rand.NextDouble() > chance) continue;

                BlockPos spot = i == 0 ? stump.Copy() : SpotNear(ba, plot, stump, sapling);
                if (spot == null || !CanPlantAt(ba, spot, sapling))
                {
                    // Nowhere for it here: kept, for an empty woodlot later (E4), rather
                    // than thrown away. Only the ones the skill earned, never more.
                    Keep(sapling);
                    continue;
                }

                ba.SetBlock(sapling.BlockId, spot);
                planted++;
            }

            if (planted > 0)
            {
                entity.Api.Logger.VerboseDebug("[F&F] Replanted {0} sapling(s) around {1}", planted, stump);
            }
        }

        private void Keep(Block sapling)
        {
            Village v = Home;
            if (v == null || sapling?.Code == null) return;
            v.SaplingStock ??= new Dictionary<string, int>();
            int total = 0;
            foreach (int n in v.SaplingStock.Values) total += n;
            if (total >= FFConfig.Current.Work.SaplingStockMax) return;
            string code = sapling.Code.ToString();
            v.SaplingStock.TryGetValue(code, out int had);
            v.SaplingStock[code] = had + 1;
        }

        /// <summary>
        /// Puts one soil block under a planting spot, from the village's earth. Only on
        /// natural ground in the woodlot, never over anything with a block entity.
        /// </summary>
        private bool LayBed(BlockPos spot)
        {
            Village v = Home;
            if (v == null || Registry == null) return false;
            IBlockAccessor ba = entity.World.BlockAccessor;
            BlockPos below = spot.DownCopy();
            if (!BedGround(ba, below) || ba.GetBlock(spot)?.Id != 0) return false;
            // A sapling first: earth paid for a bed nobody plants on is earth for nothing.
            bool haveSapling = false;
            foreach (var kv in v.SaplingStock) if (kv.Value > 0) { haveSapling = true; break; }
            if (!haveSapling) return false;
            Block soil = entity.World.GetBlock(new AssetLocation("game", BedSoilCode));
            if (soil == null) return false;
            if (!Registry.PriceOfBlock(soil, out EnumVillageResource pool, out float cost)) return false;
            if (cost > 0 && !Registry.Spend(v, pool, cost))
            {
                FFLog.VillageVerbose(v, FFLog.Cat.Work, "{0} could not lay a soil bed: short of {1}.", Villager.LogName, pool.ToString().ToLowerInvariant());
                return false;
            }
            ba.SetBlock(soil.BlockId, below);
            ba.MarkBlockDirty(below);
            FFLog.VillageVerbose(v, FFLog.Cat.Work, "{0} laid a soil bed at {1} for a sapling.", Villager.LogName, below);
            return true;
        }

        /// <summary>
        /// Bare ground a bed may be laid on: rock, cracked rock, gravel, sand, regolith, or a
        /// strata rock. Nothing else, so never ore, a meteorite, ice or anything built,
        /// which a soil block would delete with no drop.
        /// </summary>
        private static bool BedGround(IBlockAccessor ba, BlockPos pos)
        {
            Block b = ba.GetBlock(pos);
            if (b == null || b.Id == 0 || b.IsLiquid() || !Ground.IsTerrain(b)) return false;
            if (!b.SideSolid[BlockFacing.UP.Index] || ba.GetBlockEntity(pos) != null) return false;
            string first = b.FirstCodePart();
            return first == "rock" || first == "crackedrock" || first == "gravel" || first == "sand"
                || first == "regolith" || CompatLists.IsStrataRock(b);
        }

        /// <summary>Whether any grid point of the woodlot has soil to plant in, trees and skips aside.</summary>
        private bool HasSoilOnGrid(IBlockAccessor ba, VillagePlot plot)
        {
            var probe = new BlockPos(0, 0, 0, entity.Pos.Dimension);
            for (int x = plot.MinX + 1; x <= plot.MaxX - 1; x += 4)
                for (int z = plot.MinZ + 1; z <= plot.MaxZ - 1; z += 4)
                {
                    int g = Ground.SurfaceAt(ba, probe, x, z, 4);
                    if (g < 0) continue;
                    Block b = ba.GetBlock(probe.Set(x, g, z));
                    if (Ground.IsTerrain(b) && b.BlockMaterial == EnumBlockMaterial.Soil) return true;
                }
            return false;
        }

        /// <summary>
        /// A spot in the woodlot for a kept sapling: soil, open, and no trunk or sapling
        /// within three blocks, on a grid so a planted woodlot comes up in rows. With bed,
        /// a spot of bare rock, gravel or sand to lay soil on, and only in a woodlot with
        /// no soil at all on its grid.
        /// </summary>
        private BlockPos PlantingSpot(Village v, VillagePlot plot, bool bed)
        {
            if (plot == null || v?.SaplingStock == null || v.SaplingStock.Count == 0) return null;
            Block sapling = null;
            foreach (var kv in new List<KeyValuePair<string, int>>(v.SaplingStock))
            {
                sapling = kv.Value <= 0 ? null : entity.World.GetBlock(new AssetLocation(kv.Key));
                // A code that no longer resolves (a mod removed) is dropped, not kept for ever.
                if (sapling == null) { v.SaplingStock.Remove(kv.Key); continue; }
                break;
            }
            if (sapling == null) return null;

            IBlockAccessor ba = entity.World.BlockAccessor;
            if (bed)
            {
                // Only when the bed can be paid for: a spot refused for want of earth would
                // otherwise be offered again every pause, for ever.
                Block soil = entity.World.GetBlock(new AssetLocation("game", BedSoilCode));
                if (soil == null || Registry == null || !Registry.PriceOfBlock(soil, out EnumVillageResource pool, out float cost)) return null;
                if (cost > 0 && !v.Ledger.CanAfford(pool, cost)) return null;
                if (HasSoilOnGrid(ba, plot)) return null;
            }
            var probe = new BlockPos(0, 0, 0, entity.Pos.Dimension);
            BlockPos best = null;
            double bestD = double.MaxValue;
            for (int x = plot.MinX + 1; x <= plot.MaxX - 1; x += 4)
            {
                for (int z = plot.MinZ + 1; z <= plot.MaxZ - 1; z += 4)
                {
                    int ground = Ground.SurfaceAt(ba, probe, x, z, 4);
                    if (ground < 0) continue;
                    var spot = new BlockPos(x, ground + 1, z, entity.Pos.Dimension);
                    bool ok = bed
                        ? BedGround(ba, spot.DownCopy()) && ba.GetBlock(spot)?.Id == 0 && ba.GetBlockEntity(spot) == null
                        : CanPlantAt(ba, spot, sapling);
                    if (!ok || IsSkipped(spot) || TreeNear(ba, spot, 3)) continue;
                    double d = spot.DistanceSqTo(entity.Pos.X, entity.Pos.Y, entity.Pos.Z);
                    if (d < bestD) { bestD = d; best = spot; }
                }
            }
            return best;
        }

        private bool TreeNear(IBlockAccessor ba, BlockPos at, int r)
        {
            var p = new BlockPos(at.dimension);
            for (int dx = -r; dx <= r; dx++)
                for (int dz = -r; dz <= r; dz++)
                    for (int dy = 0; dy <= 1; dy++)
                    {
                        Block b = ba.GetBlock(p.Set(at.X + dx, at.Y + dy, at.Z + dz));
                        string c = b?.Code?.Path ?? "";
                        if (IsLog(b) || c.StartsWith("sapling")) return true;
                    }
            return false;
        }

        /// <summary>Plants one kept sapling here, and takes it out of the store. False if it could not.</summary>
        private bool PlantKept(BlockPos pos)
        {
            Village v = Home;
            if (v?.SaplingStock == null) return false;
            IBlockAccessor ba = entity.World.BlockAccessor;
            foreach (var kv in new List<KeyValuePair<string, int>>(v.SaplingStock))
            {
                if (kv.Value <= 0) { v.SaplingStock.Remove(kv.Key); continue; }
                Block sapling = entity.World.GetBlock(new AssetLocation(kv.Key));
                if (sapling == null || !CanPlantAt(ba, pos, sapling)) continue;
                ba.SetBlock(sapling.BlockId, pos);
                if (kv.Value <= 1) v.SaplingStock.Remove(kv.Key); else v.SaplingStock[kv.Key] = kv.Value - 1;
                FFLog.VillageVerbose(v, FFLog.Cat.Work, "{0} planted a kept {1} at {2}.", Villager.LogName, sapling.Code.Path, pos);
                return true;
            }
            return false;
        }

        /// <summary>A free spot near the stump inside the woodlot, or null.</summary>
        private BlockPos SpotNear(IBlockAccessor ba, VillagePlot plot, BlockPos stump, Block sapling)
        {
            var probe = new BlockPos(0, 0, 0, stump.dimension);
            for (int attempt = 0; attempt < 8; attempt++)
            {
                int x = stump.X + entity.World.Rand.Next(-ReplantSpreadBlocks, ReplantSpreadBlocks + 1);
                int z = stump.Z + entity.World.Rand.Next(-ReplantSpreadBlocks, ReplantSpreadBlocks + 1);
                if (!plot.Contains(x, z)) continue;

                int ground = Ground.InColumn(ba, probe, x, z, stump.Y - 1, 3);
                if (ground < 0) continue;

                var spot = new BlockPos(x, ground + 1, z, stump.dimension);
                if (CanPlantAt(ba, spot, sapling)) return spot;
            }
            return null;
        }

        /// <summary>
        /// Soil underneath and nothing in the way. Terrain only, so a sapling never goes
        /// on top of somebody's floor, and the spot must be empty or cover the sapling
        /// would replace anyway.
        /// </summary>
        private static bool CanPlantAt(IBlockAccessor ba, BlockPos spot, Block sapling)
        {
            Block ground = ba.GetBlock(spot.DownCopy());
            if (!Ground.IsTerrain(ground) || ground.BlockMaterial != EnumBlockMaterial.Soil) return false;

            Block here = ba.GetBlock(spot);
            if (here == null) return false;
            if (here.Id != 0 && !here.IsReplacableBy(sapling)) return false;
            return ba.GetBlockEntity(spot) == null;
        }

        /// <summary>
        /// A grown trunk, not a placed one.
        ///
        /// The distinction matters more than it looks: log-placed is what a player builds
        /// a cabin out of, and a lumberjack who cannot tell the difference will eventually
        /// dismantle somebody's house and file it as timber.
        /// </summary>
        private bool IsLog(Block block)
        {
            if (block == null) return false;

            // Per block id: a Contains and two culture-aware StartsWith calls on the code
            // were run for every solid block of every scan.
            if (logCodes.TryGet(block, out bool known)) return known;
            return logCodes.Remember(block, IsLogUncached(block));
        }

        private readonly BlockIdCache logCodes = new BlockIdCache();

        private static bool IsLogUncached(Block block)
        {
            string path = block?.Code?.Path;
            if (path == null) return false;
            // Any placed variant, not just log-placed. Redwood log sections are
            // logsection-placed-* when a player puts them down, and they matched
            // StartsWith("logsection"). They have no felling group, so FindTree finds
            // nothing, the plot check had nothing to check, and the axe's fallback broke
            // the block anyway: a player's redwood wall came down one block at a time.
            if (path.Contains("-placed")) return false;
            if (path.StartsWith("log-grown") || path.StartsWith("logsection-grown")) return true;

            // Another mod's tree. Its trunk need not be called log-grown, so ask the same
            // thing the engine's own felling asks (ItemAxe.FindTree): a wood block that
            // carries a felling group and spreads. A placed log has no felling group.
            if (CompatLists.IsVanilla(block) || block.BlockMaterial != EnumBlockMaterial.Wood) return false;
            if (block.EntityClass != null) return false;
            var attrs = block.Attributes;
            return attrs != null
                && attrs["treeFellingGroupCode"].AsString() != null
                && attrs["treeFellingGroupSpreadIndex"].AsInt(0) >= 2
                && attrs["treeFellingCanChop"].AsBool(true);
        }

        public override string DebugLabel()
        {
            string baseLabel = base.DebugLabel();
            return gathering > 0 ? baseLabel + " (gathering)" : baseLabel;
        }
    }
}

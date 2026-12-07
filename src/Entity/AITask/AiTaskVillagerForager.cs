using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Picks whatever the claim will give: berries, mushrooms, reeds, loose stone.
    ///
    /// This is the job that stops a badly sited village being dead on arrival. Everything
    /// else in the mod needs something the ground has to already have. A settlement
    /// founded on bare rock has no woodlot to fell, no field worth tilling and no clay to
    /// dig, and without this it would simply starve while its lumberjack stood about
    /// waiting for a forest. A forager finds something almost anywhere, slowly.
    ///
    /// Slowly is the design. The yields here are low on purpose: foraging keeps a village
    /// breathing while it gets its real economy going, and a village that could live off
    /// berries forever would never need to farm.
    ///
    /// It works the claim rather than a plot, because the whole claim is the foraging
    /// ground and fencing off a berry patch would be absurd.
    /// </summary>
    public class AiTaskVillagerForager : AiTaskVillagerWork
    {
        protected override EnumTrade Trade => EnumTrade.Forager;

        /// <summary>Never used: a forager has no plot. Declared because the base asks.</summary>
        protected override EnumPlotKind PlotKind => EnumPlotKind.Terrace;

        protected override bool NeedsPlot => false;

        protected override int VerticalSearch => 2;

        /// <summary>
        /// Picking a berry is quicker than felling a tree, and there is a lot of walking
        /// between one bush and the next.
        /// </summary>
        protected override float WorkTimeSec => base.WorkTimeSec * 0.6f;

        public AiTaskVillagerForager(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        private readonly BlockIdCache looseCodes = new BlockIdCache();
        private readonly BlockIdCache gatherCodes = new BlockIdCache();

        /// <summary>
        /// Foragers, and stone workers who have nothing to cut with.
        ///
        /// A quarrier or miner with no pickaxe cannot work a face, and the workings will
        /// not start without one. Rather than stand idle they pick stone and ore up off
        /// the ground: loose stones for the stone pool and loose copper for the metal a
        /// first pickaxe costs. A small trickle by design, because loose stone is sparse
        /// and this job sits below every real one, so it stops the moment a pickaxe is in
        /// hand and the quarry outranks it.
        ///
        /// How long the trickle takes, from the 1.22.7 assets and this mod's defaults:
        /// a loose native copper drops `nugget-nativecopper` at avg 2, var 1, so one to
        /// three nuggets, and the metal pool weighs a nugget at 0.2. That is 0.4 metal a
        /// find on average. A copper pickaxe costs `ToolMetalCostByTier[1]` = 6 metal and
        /// `ToolWoodCost` = 2 wood, so about 15 finds of loose copper. Loose tin
        /// (cassiterite) and the rest are nuggets at the same 0.2; the iron ores are
        /// worth 0.4 a nugget, but a village cannot work iron that early. Rubble is not
        /// part of it: see IsTarget.
        /// </summary>
        protected override bool ServesTrade(EnumTrade trade)
        {
            if (trade == EnumTrade.Forager) return true;
            return IsStoneWorkerWithoutPick(trade);
        }

        private bool IsStoneWorkerWithoutPick(EnumTrade trade)
            => ((trade == EnumTrade.Quarrier || trade == EnumTrade.Miner) && !HoldsTradeTool())
               // A lumberjack with no axe cannot fell anything either, and a stone axe is
               // paid for in stone, which is what foraging brings in.
               || (trade == EnumTrade.Lumberjack && entity.RightHandItemSlot?.Itemstack?.Collectible is not ItemAxe);

        /// <summary>
        /// Whether a block code is one of the loose things worldgen scatters on the
        /// surface and a forager may pick up: stones, boulders, surface ore and sticks.
        /// Code only, so the answer can be cached per block id.
        /// </summary>
        public static bool IsLooseCode(string path)
        {
            if (path == null) return false;
            return path.StartsWith("loosestones-")
                || path.StartsWith("looseboulders-")
                || path.StartsWith("looseores-")
                // Sticks are wood (0.25 each), and every tool costs 2 wood for its handle.
                // Without them a bare-handed lumberjack in a village with no wood could
                // never pay for the axe that would bring wood in.
                || path.StartsWith("loosestick-");
        }

        protected override bool IsTarget(Block block, BlockPos pos)
        {
            if (block == null || block.Id == 0) return false;

            string path = block.Code?.Path;
            if (path == null) return false;

            // The forager works anywhere, not just on the village's plots, so it must never
            // take anything holding state: a modded mushroom pot or a decorative reed bed is
            // somebody's. Berry bushes carry a block entity for their growth and are picked,
            // not broken, so they are the one exception.
            if (block.EntityClass != null && block is not BlockBerryBush) return false;

            // Stone lying loose on the ground. This is where a village's first stone
            // comes from, and until the quarry and the mine exist it is where nearly all
            // of it comes from. A boulder gives two to eight stone, which is enough to
            // keep the cairn standing and put a few stone tools on the rack.
            //
            // Only what is loose. A forager must never take a bite out of the bedrock:
            // that is the quarrier's job, on ground the village has actually claimed.
            //
            // **No rubble.** This list used to say `looserubble`, which is the name of
            // the file and not of the block: in 1.22.7 rubble is `rocktyped-rubble-*`,
            // a BlockRockTyped whose rock and shape live in a block entity. It is never
            // wild scatter either. Worldgen places it only inside ruins and dungeon
            // tiles, as part of the structure. So the prefix matched nothing, and the
            // right fix is to keep it that way: a block entity the village does not own
            // is never broken, and a ruin is somebody's find.
            //
            // Kept per block id (see BlockIdCache): the test reads nothing but the code,
            // and this runs for every block of every scan, as several culture-aware
            // StartsWith calls when it was worked out each time.
            bool loose = looseCodes.TryGet(block, out bool knownLoose)
                ? knownLoose
                : looseCodes.Remember(block, IsLooseCode(path));

            // Never out of a building. The village's own campfire is a ring of loose
            // boulders, and taking them was a broken building and stone for nothing.
            var registry = CachedRegistry;
            if (loose && registry != null && registry.InsideABuilding(pos.X, pos.Z)) return false;

            // A stone worker standing in only gathers stone and ore. Berries and reeds
            // are the forager's, and a quarrier picking mushrooms is not the bootstrap.
            if (Villager != null && Villager.Trade != EnumTrade.Forager)
            {
                return loose && WorthTaking(block, pos);
            }

            // Ripe berries. An unripe bush is left standing, which is the difference
            // between foraging and stripping the countryside.
            if (block is BlockBerryBush)
            {
                return path.EndsWith("-ripe") && EmptyBushFor(block) != null;
            }

            // Mushrooms, reeds and the small ground plants worth bending down for. Worth
            // is not a judgement made here: the resource table already knows which
            // mushrooms a village will eat, so asking it keeps the forager away from the
            // deathcaps without a second list to maintain.
            //
            // No tall grass. It used to be listed, but its drop is gated on a knife and
            // GetDrops with no player returns nothing for it, so WorthTaking always said
            // no and the branch never fired.
            //
            // Per block id too: the type and the code are all it reads.
            bool candidate = loose
                          || (gatherCodes.TryGet(block, out bool knownGather)
                              ? knownGather
                              : gatherCodes.Remember(block,
                                   path.StartsWith("mushroom-")
                                || path.StartsWith("smallberrybush")
                                || ((block is BlockPlant || block is BlockSeaweed)
                                    && (path.Contains("flax") || path.Contains("reed")
                                        || path.Contains("cattail") || path.Contains("papyrus")
                                        || path.Contains("tule") || path.Contains("sedge")))));

            // Everything still has to pass the storehouse. Loose ore is on the list above
            // because it lies about in the same places as loose stone, and whether a
            // nugget is worth bending down for is a question the resource table answers
            // rather than one settled here.
            return candidate && WorthTaking(block, pos);
        }

        protected override bool Work(BlockPos pos)
        {
            Block block = entity.World.BlockAccessor.GetBlock(pos);

            // A berry bush is picked, not pulled up. Breaking it would give one harvest
            // and then nothing forever, which is exactly what a renewable bootstrap must
            // not do. The game already knows how to pick one: it is what a player's right
            // click does, and it leaves the bush behind at its empty stage.
            if (block is BlockBerryBush)
            {
                return Pick(block, pos);
            }

            return BreakAndCarry(pos) > 0;
        }

        /// <summary>Bush codes already reported as unpickable, so each is said once a session.</summary>
        private static readonly System.Collections.Generic.HashSet<string> warnedNoEmpty
            = new System.Collections.Generic.HashSet<string>();

        /// <summary>
        /// The picked state of this bush, or null if it has none. Asked in IsTarget too,
        /// so a bush that cannot be put back is never chosen at all, rather than walked to
        /// and refused every time its skip runs out.
        /// </summary>
        private Block EmptyBushFor(Block bush)
        {
            Block empty = entity.World.GetBlock(bush.CodeWithVariant("state", "empty"));
            if (empty != null && empty.Id != 0) return empty;

            string code = bush.Code?.ToString() ?? "?";
            lock (warnedNoEmpty)
            {
                if (warnedNoEmpty.Add(code))
                {
                    entity.Api.Logger.Warning(
                        "[F&F] {0} has no 'state-empty' variant, so foragers cannot pick it without stripping it, and will leave it alone.",
                        code);
                }
            }
            return null;
        }

        /// <summary>
        /// Takes the fruit and leaves the bush.
        ///
        /// Done by hand rather than through the block's interact handler because that
        /// wants a player, and a villager is not one. Taking the drops and swapping the
        /// bush to its empty variant is the same outcome by the same rules.
        /// </summary>
        private bool Pick(Block bush, BlockPos pos)
        {
            // The empty bush first, before anything is taken. If it does not resolve,
            // the bush cannot be put back to its picked state, and taking the berries
            // anyway left it ripe: a free berry tap on one block, picked every visit,
            // with no log line. Vanilla resolves; a modded bush with a different variant
            // scheme need not.
            Block empty = EmptyBushFor(bush);
            if (empty == null) return false;

            ItemStack[] drops = SafeDrops.Of(bush, entity.World, pos);
            int taken = 0;
            var spill = new System.Collections.Generic.List<ItemStack>();

            if (drops != null)
            {
                foreach (ItemStack drop in drops)
                {
                    if (drop == null || drop.StackSize <= 0) continue;
                    if (drop.Collectible is Block) continue;   // the bush itself, not its fruit

                    int got = Harvest(drop);
                    taken += got;

                    // What would not fit falls by the bush, as it does everywhere else.
                    // This used to be thrown away.
                    if (got < drop.StackSize)
                    {
                        ItemStack rest = drop.Clone();
                        rest.StackSize = drop.StackSize - got;
                        spill.Add(rest);
                    }
                }
            }

            // Nothing went into the hands, so nothing was picked. The berries stay on the
            // bush rather than being knocked onto the floor.
            if (taken == 0) return false;

            foreach (ItemStack rest in spill)
            {
                entity.World.SpawnItemEntity(rest, pos.ToVec3d().Add(0.5, 0.5, 0.5));
            }

            entity.World.BlockAccessor.SetBlock(empty.BlockId, pos);
            entity.World.BlockAccessor.TriggerNeighbourBlockUpdate(pos);
            return true;
        }
    }
}

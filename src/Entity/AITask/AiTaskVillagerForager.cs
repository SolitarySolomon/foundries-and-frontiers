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
            // A trader home between caravans forages (E19) when not at the stall, which
            // outranks this through the working day (ffstall), so in practice in the hours
            // either side of it and when the village has no storehouse.
            // So does a courier with nothing to fetch (ffcourier outranks this when there is).
            if (ForagesWhenIdle(trade)) return true;
            return IsStoneWorkerWithoutPick(trade);
        }

        /// <summary>Trades that forage the whole basket when their own work has nothing to do: the forager, a trader home, a courier with no pile, a clothier or leatherworker with nothing wanted (E7a).</summary>
        private static bool ForagesWhenIdle(EnumTrade t)
            => t == EnumTrade.Forager || t == EnumTrade.Trader || t == EnumTrade.Courier || t == EnumTrade.Clothier || t == EnumTrade.Tanner || t == EnumTrade.Preserver;

        private bool IsStoneWorkerWithoutPick(EnumTrade trade)
            => ((trade == EnumTrade.Quarrier || trade == EnumTrade.Miner
                 // A potter with no shovel cannot open a clay pit, and a stone shovel is
                 // paid for in stone and wood, which is what foraging brings in.
                 || trade == EnumTrade.Potter) && !HoldsTradeTool())
               // A potter in a village with no clay, or whose culture will not dig it, has
               // no pit to go to, shovel or not. Picking stone beats standing about.
               // The pause is village-wide, so a potter with a good pit of their own is left
               // to it: one potter failing to site a pit is no reason to send the other one
               // picking pebbles between shifts.
               || (trade == EnumTrade.Potter && Registry != null && Registry.NoClayGround(Home)
                   && Registry.WorkablePlotOf(Home, entity.EntityId, EnumPlotKind.ClayPit) == null)
               // A lumberjack with no axe cannot fell anything either, and a stone axe is
               // paid for in stone, which is what foraging brings in.
               || ((trade == EnumTrade.Lumberjack || trade == EnumTrade.Forester) && entity.RightHandItemSlot?.Itemstack?.Collectible is not ItemAxe);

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
            // not broken, so they are the exception: the legacy BlockBerryBush, and the
            // 1.22 wild fruiting bush, which is what worldgen actually plants.
            bool wildBush = IsWildFruitingBushType(block);
            if (block.EntityClass != null && block is not BlockBerryBush && !wildBush) return false;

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

            // And never what a player set down, anywhere. A stone a player placed is the
            // same block as one worldgen scattered, so this is a record of where players
            // put them (see PlayerPlacements), read per position and never cached. Asked of
            // everything, not only stones: a cattail or a mushroom a player set beside
            // their house is theirs just the same. One hash lookup, and none at all while
            // the record is empty.
            if (PlayerPlacements.Server?.IsPlayerPlaced(pos) == true) return false;

            // A stone worker standing in only gathers stone and ore. Berries and reeds
            // are the forager's, and a quarrier picking mushrooms is not the bootstrap.
            if (Villager != null && !ForagesWhenIdle(Villager.Trade))
            {
                return loose && !InPlayerClaim(pos) && WorthTaking(block, pos);
            }

            // Tall grass, cut with a knife for dry grass, as a player does. See CutGrass.
            if (IsCuttableGrass(block))
            {
                return GrassWanted() && !InPlayerClaim(pos);
            }

            // Ripe berries. An unripe bush is left standing, which is the difference
            // between foraging and stripping the countryside.
            if (block is BlockBerryBush)
            {
                return path.EndsWith("-ripe") && EmptyBushFor(block) != null && !InPlayerClaim(pos);
            }

            // A wild fruiting bush keeps its ripeness in its block entity, not its code,
            // so this one is read per position and never cached. Once ripe, the game's
            // own GetDrops answers with the fruit, so the storehouse test below works on
            // it unchanged.
            if (wildBush)
            {
                return RipeWildBush(block, pos) != null && !InPlayerClaim(pos) && WorthTaking(block, pos);
            }

            // Mushrooms, reeds and the small ground plants worth bending down for. Worth
            // is not a judgement made here: the resource table already knows which
            // mushrooms a village will eat, so asking it keeps the forager away from the
            // deathcaps without a second list to maintain.
            //
            // Tall grass is handled above, not here: its drop is gated on a knife and
            // GetDrops with no player returns nothing for it, so WorthTaking would always
            // say no.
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
            return candidate && !InPlayerClaim(pos) && WorthTaking(block, pos);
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

            if (IsWildFruitingBushType(block))
            {
                return PickWildBush(block, pos);
            }

            if (IsCuttableGrass(block))
            {
                return CutGrass(block, pos);
            }

            return BreakAndCarry(pos) > 0;
        }

        // --- tall grass ------------------------------------------------------------------

        private readonly BlockIdCache grassTypes = new BlockIdCache();

        /// <summary>
        /// Whether this block type is tall grass a knife can cut: it carries the game's
        /// CuttableTallGrass behaviour, it is not already cut ("eaten"), it is the snowless
        /// cover, and its cut state exists. Only snowless, because in 1.22.7 only
        /// `tallgrass-eaten-free` grows back (transientProps: to medium after 200 in-game
        /// hours, paused below 8 degrees); a cut snowy tuft stays cut. Type only, so cached.
        /// </summary>
        private bool IsCuttableGrass(Block block)
        {
            if (grassTypes.TryGet(block, out bool known)) return known;
            return grassTypes.Remember(block, IsCuttableGrassType(entity.World, block));
        }

        /// <summary>The same test uncached, for the earth pit's look round the claim.</summary>
        public static bool IsCuttableGrassType(IWorldAccessor world, Block block)
        {
            if (block == null || block.Id == 0) return false;
            string height = block.Variant?["tallgrass"];
            return block.GetBehavior<BlockBehaviorCuttableTallGrass>() != null
                && height != null && height != "eaten"
                && block.Variant?["cover"] == "free"
                && CutStateOf(world, block) != null;
        }

        private Block CutStateOf(Block grass) => CutStateOf(entity.World, grass);

        private static Block CutStateOf(IWorldAccessor world, Block grass)
        {
            Block cut = world.GetBlock(grass.CodeWithVariant("tallgrass", "eaten"));
            return cut != null && cut.Id != 0 ? cut : null;
        }

        private double grassAskedAt = double.NegativeInfinity;
        private bool grassWanted;

        /// <summary>
        /// Whether to cut grass now: a forager holding a knife, hands empty or already
        /// holding dry grass, in a village with a house waiting on earth. Grass is on nearly
        /// every block of open ground, so without the last test the nearest target would be
        /// grass for ever and the sticks and stones this same villager is the only source of
        /// would never come in. The village half is asked every few seconds, not per block.
        /// </summary>
        private bool GrassWanted()
        {
            if (Villager == null || (!ForagesWhenIdle(Villager.Trade))) return false;
            if (entity.RightHandItemSlot?.Itemstack?.Collectible?.Tool != EnumTool.Knife) return false;
            if (Villager.IsCarrying && Villager.CarriedStack.Collectible?.Code?.Path != "drygrass") return false;

            if (Now - grassAskedAt >= 5)
            {
                grassAskedAt = Now;
                Village home = Home;
                grassWanted = home != null && Registry != null
                           && Registry.ABuildingWaitsOn(home, EnumVillageResource.Earth);
            }
            return grassWanted;
        }

        /// <summary>
        /// Cuts a tuft of tall grass the way a player with a knife does, and keeps the dry
        /// grass.
        ///
        /// From BlockBehaviorCuttableTallGrass.OnBlockBroken in 1.22.7: with a knife as the
        /// active tool, the block spawns its drops and is replaced by its `eaten` variant
        /// rather than air. The drops are the block's own Drops entries whose tool is a
        /// knife, rolled as BlockDropItemStack.ToRandomItemstackForPlayer rolls them
        /// (GetNextItemStack at a multiplier of 1; the player-stat multiplier is a player's,
        /// and a villager has none). In vanilla that is one dry grass a tuft, every height.
        /// Nothing else on the block is touched, so the tuft grows back.
        /// </summary>
        private bool CutGrass(Block block, BlockPos pos)
        {
            if (!GrassWanted()) return false;
            if (!LandClaims.AreaAllows(Home, pos.X, pos.Z, pos.X, pos.Z)) return false;
            if (PlayerPlacements.Server?.IsPlayerPlaced(pos) == true) return false;

            Block cut = CutStateOf(block);
            if (cut == null || block.Drops == null) return false;

            var rolled = new System.Collections.Generic.List<ItemStack>();
            foreach (BlockDropItemStack drop in block.Drops)
            {
                if (drop?.Tool != EnumTool.Knife) continue;
                ItemStack stack = drop.GetNextItemStack(1f);
                if (stack != null && stack.StackSize > 0) rolled.Add(stack);
            }

            int taken = 0, total = 0;
            var spill = new System.Collections.Generic.List<ItemStack>();
            foreach (ItemStack stack in rolled)
            {
                total += stack.StackSize;
                int got = Harvest(stack);
                taken += got;
                if (got < stack.StackSize)
                {
                    ItemStack rest = stack.Clone();
                    rest.StackSize = stack.StackSize - got;
                    spill.Add(rest);
                }
            }

            // Nothing went into the hands: the grass is left standing rather than cut onto
            // the floor, and full hands are a trip home.
            if (total > 0 && taken == 0)
            {
                if (Villager.IsCarrying) DeferForFullHands = true;
                return false;
            }

            entity.World.BlockAccessor.SetBlock(cut.BlockId, pos);
            if ((entity.World.BlockAccessor.GetBlock(pos)?.Id ?? 0) != cut.Id) return false;

            foreach (ItemStack rest in spill)
            {
                entity.World.SpawnItemEntity(rest, pos.ToVec3d().Add(0.5, 0.5, 0.5));
            }

            // A player's knife wears on every tuft; so does this one.
            WearTool();
            return taken > 0;
        }

        private readonly BlockIdCache wildBushTypes = new BlockIdCache();

        /// <summary>
        /// Whether this position is inside a land claim that stops this village. The mod
        /// never makes claims, so a claim is a player's (a fenced and claimed berry patch,
        /// a claimed garden) or the server's protecting a story structure. The forager takes
        /// from neither, whether or not anybody placed what is there, and whatever the
        /// claim lets everyone else use: taking is Build, not Use. The founder's own claims
        /// follow LandClaims.FounderClaimsOpen, like every other job's.
        ///
        /// Asked after the cheap code tests and before WorthTaking, which rolls drops. The
        /// work loop has already passed over any column a claim reaches into, so this is
        /// the exact answer for the block, on top of that.
        /// </summary>
        private bool InPlayerClaim(BlockPos pos) => !LandClaims.Allows(Home, pos, ClaimAccess.Build);

        /// <summary>
        /// Whether this block type is a wild fruiting bush: the `wild` state of a block
        /// carrying the game's FruitingBush behaviour, which in 1.22.7 is
        /// `fruitingbush-wild-*` with a WildFruitingBush block entity. Read from the
        /// variant and the behaviour, never the position, so it is cached per block id.
        ///
        /// The `grown` state is the one a player gets by planting a cutting
        /// (BlockBehaviorFruitingBushCutting), so it is never a target. Breaking a wild
        /// bush drops leafy plant debris, not the bush, so a player cannot dig one up
        /// and replant it in a garden either.
        /// </summary>
        private bool IsWildFruitingBushType(Block block)
        {
            if (wildBushTypes.TryGet(block, out bool known)) return known;
            return wildBushTypes.Remember(block,
                block.Variant?["state"] == "wild"
                && block.GetBehavior<BlockBehaviorFruitingBush>() != null);
        }

        /// <summary>
        /// The bush's growth behaviour if it is wild and ripe right now, else null.
        ///
        /// The `wild` variant is what keeps a player's bush out: a bush from a cutting is
        /// `grown`. WildBushState is asked as well only as a second check, and it is not
        /// proof on its own: the game also sets it on a grown bush with no soil under it,
        /// and on a wild bush a creative player places. The second case is what
        /// PlayerPlacements is for.
        /// </summary>
        private static BEBehaviorFruitingBush RipeWildBush(Block block, BlockPos pos)
        {
            BEBehaviorFruitingBush bush = block.GetBEBehavior<BEBehaviorFruitingBush>(pos);
            if (bush?.BState == null) return null;
            if (!bush.BState.WildBushState.HasValue) return null;
            if (bush.BState.Growthstate != EnumFruitingBushGrowthState.Ripe) return null;
            return bush;
        }

        /// <summary>
        /// Picks a ripe wild fruiting bush the way a player's right click does, and
        /// leaves the bush standing.
        ///
        /// From BEBehaviorFruitingBush.OnBlockInteractStop in 1.22.7: on the server it
        /// rolls each of the block's harvestedStacks at the bush's yield trait, scales
        /// them by its health, gives them to the player, and calls
        /// setGrowthState(Mature). GetRipeDrops is that same roll, public, and with a
        /// null player it skips only the player's forage stat, which a villager does
        /// not have. setGrowthState is protected, so its three lines are done here in
        /// the same order: the state, then the hours to the next stage worked out for
        /// that state, then the block entity marked dirty with a redraw.
        /// </summary>
        private bool PickWildBush(Block block, BlockPos pos)
        {
            BEBehaviorFruitingBush bush = RipeWildBush(block, pos);
            if (bush == null) return false;

            ItemStack[] fruit = bush.GetRipeDrops(null);
            if (fruit == null) return false;

            int rolled = 0;
            int taken = 0;
            var spill = new System.Collections.Generic.List<ItemStack>();

            foreach (ItemStack stack in fruit)
            {
                if (stack == null || stack.StackSize <= 0) continue;
                rolled += stack.StackSize;

                int got = Harvest(stack);
                taken += got;

                if (got < stack.StackSize)
                {
                    ItemStack rest = stack.Clone();
                    rest.StackSize = stack.StackSize - got;
                    spill.Add(rest);
                }
            }

            // Fruit on the bush and none of it went into the hands. The fruit stays where
            // it is rather than going on the floor, and if the hands are full of
            // something else that is a trip home, not a reason to blacklist the bush.
            if (rolled > 0 && taken == 0)
            {
                if (Villager.IsCarrying) DeferForFullHands = true;
                return false;
            }

            foreach (ItemStack rest in spill)
            {
                entity.World.SpawnItemEntity(rest, pos.ToVec3d().Add(0.5, 0.5, 0.5));
            }

            // Picked, so the bush goes back to Mature exactly as the game does it. A roll
            // of nothing at all (a bush too poor to bear) is still a pick by the game's
            // rules, and resets the same way, but it produced nothing and says so.
            bush.BState.Growthstate = EnumFruitingBushGrowthState.Mature;
            bush.BState.TransitionHoursLeft = bush.GetHoursForNextStage();
            bush.Blockentity.MarkDirty(true);

            if (bush.HarvestableSound != null)
            {
                entity.World.PlaySoundAt(bush.HarvestableSound, pos, 0.0);
            }

            return taken > 0;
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

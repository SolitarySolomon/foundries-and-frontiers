using System;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Works the village field: reaps what is ripe, tills bare ground, sows what the
    /// village can afford, and relays poor soil once the village learns to make better.
    ///
    /// The order matters and is not the order those things appear in a farming tutorial.
    /// Reaping comes first because a ripe crop left standing is the only one of these
    /// that can be lost. Then relaying, because upgrading ground the village has outgrown
    /// is the thing that makes a field visibly improve as a settlement climbs. Then
    /// tilling, then sowing.
    ///
    /// Every block code this touches is looked up through the world catalogue rather than
    /// written here, because farmland variants and crop names are exactly the sort of
    /// thing that changes under you between game versions.
    ///
    /// From tier 2 the farmer rotates against the game's own N, P and K rather than
    /// sowing at random. That is deliberately a rung on the ladder: a village should be
    /// seen to get better at farming, not be born knowing how.
    /// </summary>
    public class AiTaskVillagerFarmer : AiTaskVillagerWork
    {
        protected override EnumTrade Trade => EnumTrade.Farmer;

        protected override EnumPlotKind PlotKind => EnumPlotKind.Field;

        /// <summary>Fields are the surface. Nothing worth farming is six blocks down.</summary>
        protected override int VerticalSearch => 2;

        private WorldCatalogue catalogue;

        public AiTaskVillagerFarmer(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        private WorldCatalogue Catalogue
            => catalogue ??= entity.Api.ModLoader.GetModSystem<WorldCatalogue>();

        protected override void OnStart()
        {
            base.OnStart();

            // The field's higher-tier water, if the village has earned it. Here rather
            // than on the day clock because the daily pass stops looking at a field once
            // its first wells are in, and because a farmer standing in the field is the
            // one moment its chunk is certain to be loaded.
            TryUpgradeWater();
        }

        private void TryUpgradeWater()
        {
            Village village = Home;
            if (village == null || Plot == null) return;

            // A field still missing a founding well gets the whole pass, which digs the
            // missing column now that it is bare and takes the upgrade along with it.
            if (!Plot.Irrigated) { Registry.Irrigate(village, Plot, countTry: false); return; }

            if (Registry.UpgradeDue(village, Plot)) Registry.UpgradeIrrigation(village, Plot);
        }

        /// <summary>
        /// A square the upgrade is waiting to turn to water. Not tilled and not sown,
        /// or the field would never have it bare long enough to dig: the farmer reaps it,
        /// re-sows it a moment later, and the channel waits a whole season more.
        /// </summary>
        private bool ReservedForWater(BlockPos pos)
        {
            Village village = Home;
            if (village == null || Plot == null) return false;
            return Registry.IsReservedForWater(village, Plot, pos.X, pos.Z);
        }

        protected override bool IsTarget(Block block, BlockPos pos)
        {
            if (block == null || block.Id == 0) return false;

            if (IsDeadCrop(block)) return true;
            if (WorldCatalogue.IsRipeCrop(entity.World, block, pos)) return true;
            if (NeedsRelaying(block, pos)) return true;
            if (NeedsTilling(block, pos)) return true;
            if (NeedsSowing(block, pos)) return true;

            // Only a crop that can grow. Below 0.1 moisture the engine never advances
            // one (BlockEntityFarmland), and a dry field kept alive by a crop that will
            // never ripen would never age out for a better one.
            if (block is BlockCrop
                && entity.World.BlockAccessor.GetBlockEntity(pos.DownCopy()) is BlockEntityFarmland under
                && under.MoistureLevel >= 0.1f)
            {
                sawGrowing = true;
            }

            return false;
        }

        /// <summary>Whether the scan that just came up empty walked past a growing crop.</summary>
        private bool sawGrowing;

        /// <summary>
        /// **A sown field with nothing ripe is waiting, not worked out.**
        ///
        /// Sowing earns no credit, so the only thing that kept a field's idle clock from
        /// running was a harvest. A crop slower than the idle limit (spelt on medium
        /// ground, anything on poor ground, anything through a winter) let the field age
        /// out as Exhausted with the crop still standing, and nothing ever reaped it. A
        /// scan that finds crops still growing now counts as the field being in use.
        /// </summary>
        protected override BlockPos FindWork(Village village, VillagePlot plot)
        {
            // Per scan. Left over from a scan that went on to find work, it credited the
            // next empty one with a crop that may since have been reaped.
            sawGrowing = false;
            return base.FindWork(village, plot);
        }

        protected override void OnNothingToDo(Village village, VillagePlot plot)
        {
            if (sawGrowing && village != null && plot != null) Registry.NotePlotWorked(village, plot, 0f);
            sawGrowing = false;
            base.OnNothingToDo(village, plot);
        }

        protected override bool Work(BlockPos pos)
        {
            Block block = entity.World.BlockAccessor.GetBlock(pos);
            if (block == null || block.Id == 0) return false;

            if (IsDeadCrop(block)) return ClearDead(pos);
            if (WorldCatalogue.IsRipeCrop(entity.World, block, pos)) return Reap(pos);
            if (NeedsRelaying(block, pos)) return Relay(pos, block);
            if (NeedsTilling(block, pos)) return Till(pos);
            if (NeedsSowing(block, pos)) return Sow(pos);

            return false;
        }

        // --- reaping -----------------------------------------------------------------

        private bool Reap(BlockPos pos)
        {
            BreakAndCarry(pos);

            // **Did the crop come up, not was it worth anything.**
            //
            // This used to answer "was any of it valued", which is nearly always the same
            // thing and occasionally not: a crop whose only drop is seed pays nothing into
            // the pools, because seed is deliberately excluded from the food table and
            // goes to the seed store instead, and at the seed cap it goes nowhere at all.
            // The square was still reaped. Answering false there tells the task the work
            // did not happen, so the plot is never credited and the farmer skips a square
            // they have just cleared.
            //
            // A field that is reaped and never sown is a field that empties. The next pass
            // over the plot will find bare farmland and put something in it.
            Block now = entity.World.BlockAccessor.GetBlock(pos);
            bool reaped = now == null || now.Id == 0 || !WorldCatalogue.IsRipeCrop(entity.World, now, pos);

            if (reaped && ReservedForWater(pos)) TryUpgradeWater();

            return reaped;
        }

        // --- dead crops --------------------------------------------------------------

        /// <summary>
        /// A crop the weather killed.
        ///
        /// Crops in this game do not die of thirst. Dry ground stops them growing and
        /// leaves them standing. What kills them is two days' worth of temperature below
        /// the crop's own ColdDamageBelow or above its HeatDamageAbove, at which point
        /// the tile becomes a deadcrop block holding the crop it used to be.
        ///
        /// Nothing in the mod knew that block existed, so a farmer walked past a field of
        /// blackened stalks forever and the field never recovered. Clearing one is a
        /// first-class job, ahead of reaping, because until it is cleared that square
        /// produces nothing and cannot be sown.
        /// </summary>
        private bool IsDeadCrop(Block block)
        {
            if (block == null) return false;

            // Per block id: FirstCodePart splits the code into a new string on every
            // call, and the scan asks this of every solid block it looks at.
            if (deadCropCodes.TryGet(block, out bool known)) return known;
            return deadCropCodes.Remember(block, block.Code != null && block.FirstCodePart() == "deadcrop");
        }

        private readonly BlockIdCache deadCropCodes = new BlockIdCache();

        private bool ClearDead(BlockPos pos)
        {
            IBlockAccessor ba = entity.World.BlockAccessor;

            // **Not through BreakAndCarry.** That takes the drops once and then breaks the
            // block with a drop multiplier of zero so the engine does not spawn a second
            // set, which is right for every block in this mod except this one.
            //
            // BlockEntityDeadCrop.GetDrops asks the crop it used to be for its drops, and
            // if none of them is a seed it appends one straight off the crop's own drop
            // table, cloned, **unscaled by the multiplier**. At multiplier zero the first
            // call yields nothing so the fallback always fires, which means breaking a
            // dead crop spawns a seed on the ground however hard you tell it not to. Take
            // the drops once, bank them, and clear the block ourselves.
            Block block = ba.GetBlock(pos);
            if (block == null || block.Id == 0) return false;

            ItemStack[] drops = SafeDrops.Of(block, entity.World, pos) ?? Array.Empty<ItemStack>();

            // Which crop this was, and whether the weather is what killed it, read before
            // the block entity holding both goes away.
            string died = DeadSeedCode(pos, drops, out bool weather);

            // Clear before banking, the same order BreakAndCarry uses. Setting a block in
            // an unloaded chunk is a silent no-op, and doing it the other way round would
            // pay the village for a dead crop still standing, which the farmer would come
            // back and be paid for again.
            ba.SetBlock(0, pos);
            ba.TriggerNeighbourBlockUpdate(pos);

            Block now = ba.GetBlock(pos);
            if (now != null && now.Id != 0 && IsDeadCrop(now)) return false;

            // **Reset the farmland's damage counters, as breaking a living crop does.**
            // They live on the farmland, not the crop, and the one that killed this crop
            // is still above 48. BlockCrop.OnBlockBroken resets them; a dead crop's break
            // does not, and SetBlock calls neither. Left alone, whatever is sown here
            // next dies on the farmland's next update, which is how one field ran
            // through every crop it held in a few seconds.
            ResetCropDamage(pos);

            // Written down after the clear succeeded, not before. The field now knows
            // this crop dies here and will choose something hardier for this square.
            //
            // **Only for the weather.** The engine turns a crop an animal ate into a dead
            // crop too (ConsumeOnePortion, death reason Eaten), and one rabbit banning a
            // crop from a field for a year is not the climate saying anything.
            Village village = Home;
            if (weather && village != null && Plot != null && died != null) Registry.RecordCropDeath(village, Plot, died);

            if (ReservedForWater(pos)) TryUpgradeWater();

            foreach (ItemStack drop in drops)
            {
                if (drop == null) continue;

                int claimed = ClaimFromDrop(drop);
                if (claimed >= drop.StackSize) continue;
                if (claimed > 0) drop.StackSize -= claimed;

                int got = Harvest(drop);
                if (got >= drop.StackSize) continue;

                ItemStack rest = drop.Clone();
                rest.StackSize = drop.StackSize - got;
                entity.World.SpawnItemEntity(rest, pos.ToVec3d().Add(0.5, 0.5, 0.5));
            }

            return true;
        }

        /// <summary>
        /// The seed code of the crop a dead crop block used to be.
        ///
        /// The block entity holds the crop itself, so that is asked first. Failing that,
        /// whatever seed the drops carry. Failing that, the field's own crop, which is
        /// what was sown there in every case but a field that changed crop while this
        /// square stood dead.
        /// </summary>
        private string DeadSeedCode(BlockPos pos, ItemStack[] drops, out bool weather)
        {
            weather = false;

            BlockEntityDeadCrop dead = entity.World.BlockAccessor.GetBlockEntity(pos) as BlockEntityDeadCrop;
            if (dead != null)
            {
                weather = dead.deathReason == EnumCropStressType.TooCold
                    || dead.deathReason == EnumCropStressType.TooHot;
            }

            if (dead != null
                && dead.Inventory != null && dead.Inventory.Count > 0 && !dead.Inventory[0].Empty)
            {
                Block was = dead.Inventory[0].Itemstack?.Block;
                if (was?.Code != null && was.FirstCodePart() == "crop")
                {
                    string code = "seeds-" + was.FirstCodePart(1);
                    if (Catalogue?.CropFor(code) != null) return code;
                }
            }

            foreach (ItemStack drop in drops)
            {
                if (drop?.Item is ItemPlantableSeed && drop.Item.Code?.Path != null) return drop.Item.Code.Path;
            }

            return Plot?.CropCode;
        }

        /// <summary>
        /// Zeroes the damage counters on the farmland under a crop square, through the
        /// engine's own reset (BlockEntitySoilNutrition.OnCropBlockBroken, which
        /// BlockEntityFarmland extends to clear its damage flags too). Safe to call on a
        /// square with no crop: with no crop the farmland's next update zeroes them anyway.
        /// </summary>
        private void ResetCropDamage(BlockPos cropPos)
        {
            if (entity.World.BlockAccessor.GetBlockEntity(cropPos.DownCopy()) is BlockEntityFarmland farm)
            {
                farm.OnCropBlockBroken();
            }
        }

        // --- relaying ----------------------------------------------------------------

        /// <summary>
        /// Farmland the village has outgrown. This is the soil grade ladder made visible:
        /// a hamlet lays very poor ground, and the same field is rich by the time the
        /// place is a town.
        /// </summary>
        private bool NeedsRelaying(Block block, BlockPos pos)
        {
            if (block is not BlockFarmland) return false;

            Village village = Home;
            if (village == null) return false;

            // Not under water. Older saves have four tiles of farmland one level below
            // each of a field's wells, left there by a tilling bug that is now fixed, and
            // without this the village pays to upgrade the soil of all four at every tier
            // step forever. Nothing can grow on them and nothing ever will, so they are
            // not worth two earth apiece.
            Block over = entity.World.BlockAccessor.GetBlock(pos.UpCopy());
            if (over != null && over.IsLiquid()) return false;

            // Not a square about to become water. Two earth for soil that is dug out
            // for a well the next time it is bare.
            if (ReservedForWater(pos)) return false;

            int have = WorldCatalogue.GradeOfFarmland(block);
            int want = WorldCatalogue.GradeForTier(village.Tier);
            if (have < 0 || have >= want) return false;

            // Only if the village can actually pay for the better soil. Ground does not
            // improve because somebody wished it would.
            return village.Ledger.CanAfford(EnumVillageResource.Earth, RelayCost);
        }

        private bool Relay(BlockPos pos, Block old)
        {
            Village village = Home;
            if (village == null) return false;

            Block better = Catalogue?.FarmlandFor(village.Tier);
            Block soil = Catalogue?.SoilFor(village.Tier);
            if (better == null || soil == null || better.BlockId == old.BlockId) return false;

            if (!Registry.Spend(village, EnumVillageResource.Earth, RelayCost)) return false;

            // Carry the old plot's state across rather than starting it from nothing.
            //
            // Replacing the block replaces the block entity with it, and everything a
            // field has earned lives on that block entity: how wet it is, how much of
            // each nutrient it holds, how long since it was last watered. Swapping it out
            // blind means paying to make an established field worse, which is the exact
            // opposite of what relaying is for.
            TreeAttribute carried = null;
            if (entity.World.BlockAccessor.GetBlockEntity(pos) is BlockEntityFarmland was)
            {
                carried = new TreeAttribute();
                was.ToTreeAttributes(carried);

                // OnCreatedFromSoil ignores the soil it is given whenever it is handed a
                // tree: it reloads originalFertility from the tree, and the farmland's
                // next moisture update exchanges the block back to the grade that number
                // names. Without this the new tile reverted to the old grade within
                // seconds and the village paid for the same relay on every pass. So the
                // better ceiling goes into the tree itself. Max, not overwrite, so a
                // permanent boost the tile already earned is never taken away.
                string grade = soil.Variant["fertility"];
                int ceiling = grade != null && BlockEntitySoilNutrition.Fertilities.TryGetValue(grade, out float f)
                    ? (int)f
                    : 25;
                foreach (string key in new[] { "originalFertilityN", "originalFertilityP", "originalFertilityK" })
                {
                    int had = carried.HasAttribute(key) ? carried.GetInt(key) : carried.GetInt("originalFertility");
                    carried.SetInt(key, Math.Max(ceiling, had));
                }
            }

            // The crop, if any, is the block above and is not touched by this.
            entity.World.BlockAccessor.SetBlock(better.BlockId, pos);

            if (entity.World.BlockAccessor.GetBlockEntity(pos) is BlockEntityFarmland now)
            {
                // Restore what it had, then tell it which soil it is made of now. That
                // second call is what raises the fertility it recovers toward, so the
                // field keeps its moisture and its nutrients and gains a better ceiling.
                if (carried != null) now.FromTreeAttributes(carried, entity.World);
                now.OnCreatedFromSoil(soil, carried);
                now.MarkDirty(true);
            }

            return true;
        }

        /// <summary>Earth spent laying one block of better ground.</summary>
        private static float RelayCost => 2f;

        // --- tilling -----------------------------------------------------------------

        /// <summary>
        /// Bare soil with sky above it, inside the field. Not grass, not gravel: the
        /// game's own soil block, because that is what farmland is made from.
        /// </summary>
        private bool NeedsTilling(Block block, BlockPos pos)
        {
            if (block is not BlockSoil) return false;
            if (Catalogue?.FarmlandFor(Home?.Tier ?? 0) == null) return false;

            Block above = entity.World.BlockAccessor.GetBlock(pos.UpCopy());

            // **Not under water.** A field's own irrigation wells are water sitting at
            // ground level, and soil counts as replaceable by water, so without this the
            // farmer digs down beside each well and tills the block under it. That tile
            // is then farmland one level below the field, which reads its moisture on its
            // own level where there is no water, cannot be sown because there is water
            // over it, and still costs the village earth every time the soil grade goes
            // up. Four of them per field, forever.
            if (above != null && above.IsLiquid()) return false;

            if (ReservedForWater(pos)) return false;

            return above == null || above.Id == 0 || above.IsReplacableBy(block);
        }

        private bool Till(BlockPos pos)
        {
            Village village = Home;
            Block farmland = Catalogue?.FarmlandFor(village?.Tier ?? 0);
            if (farmland == null) return false;

            // The soil actually being turned over, before it is replaced. Farmland takes
            // its nutrient levels from the soil it was made from, so this is the thing
            // that decides whether the field grows anything.
            Block soil = entity.World.BlockAccessor.GetBlock(pos);

            // Clear whatever is standing on it first, tall grass and the like, and keep
            // anything it drops. A farmer clearing a field is a farmer gathering thatch.
            BlockPos above = pos.UpCopy();
            Block over = entity.World.BlockAccessor.GetBlock(above);
            if (over != null && over.Id != 0) BreakAndCarry(above);

            entity.World.BlockAccessor.SetBlock(farmland.BlockId, pos);

            // This is the step a hoe does and the one it is easy to leave out. Without
            // it the new farmland has no nutrients and no original fertility to recover
            // toward, so it grows crops at a tenth speed and never improves, while
            // looking in every way like good ground.
            if (entity.World.BlockAccessor.GetBlockEntity(pos) is BlockEntityFarmland farm)
            {
                farm.OnCreatedFromSoil(soil, null);
                farm.MarkDirty(true);
            }

            return true;
        }

        // --- sowing ------------------------------------------------------------------

        /// <summary>Empty farmland, and a village that actually holds seed for it.</summary>
        private bool NeedsSowing(Block block, BlockPos pos)
        {
            if (block is not BlockFarmland) return false;
            if (Catalogue?.CanSow != true) return false;

            Village village = Home;
            if (village == null) return false;

            if (entity.World.BlockAccessor.GetBlockEntity(pos) is not BlockEntityFarmland farm) return false;
            if (!farm.CanPlant()) return false;

            if (ReservedForWater(pos)) return false;

            return PeekSeedForField(village, farm) != null;
        }

        /// <summary>
        /// Which seed goes in this field.
        ///
        /// **One field, one crop.** The plot remembers its crop and every square gets the
        /// same thing, so the spelt is all in one place and the cabbage is all in
        /// another. Choosing per square, which is what this used to do, produced a
        /// patchwork that ripened at six different times and never gave a farmer a run of
        /// work anywhere.
        ///
        /// **Reading this does not change it.** It used to, and it was called from
        /// NeedsSowing, which the scan calls once per square, so a hundred and sixty-nine
        /// reads a pass rewrote the field's crop a hundred and sixty-nine times and the
        /// field ended up growing whatever the last square scanned happened to say. The
        /// choice is committed in one place now, by the farmer who is actually about to
        /// put a seed in the ground.
        /// </summary>
        private string PeekSeedForField(Village village, BlockEntityFarmland farm)
        {
            VillagePlot plot = Plot;
            if (plot == null) return null;

            string chosen = plot.CropCode;

            // **A field that has just lost a crop chooses the way the founding kit does.**
            //
            // The ordinary rules below only ask whether a crop survives here at all, and
            // the crop that died had already passed that test, which is how a farmer
            // clears a frozen field and sows the same thing straight back. So for as long
            // as the field remembers the death it sows the hardiest crop it holds, read
            // at the field itself, and the one that died only if nothing else is left.
            //
            // **Once chosen, it sticks.** A death drops the field's crop, the next sowing
            // asks for the hardiest and writes it down, and every square after that sows
            // the same thing for as long as there is seed and it has not died here too.
            // Asking the hardiest question afresh on every square let the unmeasured
            // fallback, which ranks by seed count, flip between two crops as each sowing
            // took a seed, and the field came up in stripes.
            if (Registry.FieldHasRecentDeath(plot))
            {
                if (chosen != null
                    && Registry.SeedCount(village, chosen) > 0
                    && !Registry.DiedHereRecently(plot, chosen)
                    && !Exhausted(chosen, farm))
                {
                    return chosen;
                }
                return Registry.HardiestSeedFor(village, plot);
            }

            if (chosen != null
                && Registry.SeedCount(village, chosen) > 0
                && Registry.SeedSurvivesHere(village, chosen)
                && !Exhausted(chosen, farm))
            {
                return chosen;
            }

            // Either the field has never been sown, the ground is spent, the climate kills
            // this crop, or the village has run out of it. Work out what it would be
            // instead, without writing it down.
            return Choose(village, farm);
        }

        /// <summary>Peek, then write down what was chosen. Only the sowing itself calls this.</summary>
        private string CommitSeedForField(Village village, BlockEntityFarmland farm)
        {
            string want = PeekSeedForField(village, farm);
            if (want != null && Plot != null) Plot.CropCode = want;
            return want;
        }

        /// <summary>
        /// Whether the ground has run out of what this crop eats.
        ///
        /// **Relative, not absolute.** This used to ask whether the nutrient was below a
        /// flat twenty, which sounds reasonable until you look at what fresh ground
        /// actually holds: tier 0 lays "verylow" farmland, and the game starts all three
        /// of its nutrients at five. Every crop was therefore permanently starving on
        /// every new field, so the field's crop was thrown away and re-picked on every
        /// single square, and a village's first field came up in stripes.
        ///
        /// What actually means "move on" is that this nutrient is the depleted one:
        /// low in absolute terms **and** meaningfully worse than what else is in the
        /// ground. On fresh soil all three are equal, so nothing is exhausted and the
        /// field grows one crop, which is the whole point.
        /// </summary>
        private bool Exhausted(string seedCode, BlockEntityFarmland farm)
        {
            Block crop = Catalogue?.CropFor(seedCode);
            if (crop?.CropProps == null) return false;

            float[] n = farm?.Nutrients;
            if (n == null || n.Length < 3) return false;

            int want = (int)crop.CropProps.RequiredNutrient;
            if (want < 0 || want >= 3) return false;

            float threshold = FFConfig.Current.Work.RotateBelowNutrient;
            if (n[want] >= threshold) return false;

            float bestOther = 0;
            for (int i = 0; i < 3; i++)
            {
                if (i == want) continue;
                if (n[i] > bestOther) bestOther = n[i];
            }

            // Only worth moving on if there is somewhere better to move to.
            return bestOther - n[want] >= threshold / 2f;
        }

        /// <summary>
        /// The crop for a field about to be sown for the first time, or re-sown after the
        /// ground gave out.
        ///
        /// Rotation is a tier gate, not a switch. A hamlet plants whatever it has most
        /// of; a settlement that has been farming a while picks the crop that eats the
        /// nutrient the ground still has spare. Gating it means the village is seen to
        /// get better at farming rather than being born knowing how.
        ///
        /// Either way it can only choose something the village holds seed for **and**
        /// something that survives the winters here. The first stops a farmer planting a
        /// crop nobody in the village has ever owned a seed of. The second stops the
        /// other loop: clear the frozen crop, plant the same thing, watch it freeze.
        /// </summary>
        private string Choose(Village village, BlockEntityFarmland farm)
        {
            if (village?.SeedStock == null || village.SeedStock.Count == 0) return null;

            bool rotates = village.Tier >= FFConfig.Current.Work.RotateCropsFromTier;

            if (rotates && farm?.Nutrients != null && farm.Nutrients.Length >= 3)
            {
                float[] n = farm.Nutrients;
                int best = 0;
                for (int i = 1; i < 3; i++) if (n[i] > n[best]) best = i;
                var spare = (EnumSoilNutrient)best;

                string match = null;
                int matchCount = 0;

                foreach (var kv in village.SeedStock)
                {
                    if (kv.Value <= 0) continue;
                    if (!Registry.SeedSurvivesHere(village, kv.Key)) continue;

                    Block crop = Catalogue?.CropFor(kv.Key);
                    if (crop?.CropProps?.RequiredNutrient != spare) continue;
                    if (kv.Value <= matchCount) continue;

                    match = kv.Key;
                    matchCount = kv.Value;
                }

                if (match != null) return match;
            }

            // Nothing in the store eats what this ground has spare, or the village has
            // not learned to rotate yet. Plant whatever there is most of that will live.
            string fallback = null;
            int fallbackCount = 0;

            foreach (var kv in village.SeedStock)
            {
                if (kv.Value <= fallbackCount) continue;
                if (Catalogue?.CropFor(kv.Key) == null) continue;
                if (!Registry.SeedSurvivesHere(village, kv.Key)) continue;

                fallback = kv.Key;
                fallbackCount = kv.Value;
            }

            return fallback;
        }

        private bool Sow(BlockPos pos)
        {
            Village village = Home;
            if (village == null) return false;

            if (entity.World.BlockAccessor.GetBlockEntity(pos) is not BlockEntityFarmland farm) return false;

            string seedCode = CommitSeedForField(village, farm);
            if (seedCode == null) return false;

            Item seed = Catalogue?.SeedFor(seedCode);
            Block crop = Catalogue?.CropFor(seedCode);
            if (seed == null || crop == null) return false;

            // Seed comes out of the village's own store, one per square. That is what
            // makes sowing a real decision rather than free growth: a village that has
            // eaten its seed corn cannot plant its way out, and that is the pressure the
            // design wants. It also means a farmer can only ever plant something the
            // village has actually got, which is the bug this replaced.
            if (!Registry.TakeSeed(village, seedCode)) return false;

            // **A new crop starts with clean counters.** NeedsSowing has already asked
            // CanPlant, so nothing is standing here and the counters belong to whatever
            // stood here last. If that died and was cleared by anything other than this
            // farmer (a player, another mod, a builder), the counter that killed it is
            // still above 48 and would kill this one on the farmland's next update. With
            // no crop the engine would zero them on that update anyway; this only makes
            // sure it happens before the seed goes in rather than after.
            farm.OnCropBlockBroken();

            var slot = new DummySlot(new ItemStack(seed));
            var selection = new BlockSelection
            {
                Position = pos.Copy(),
                Face = BlockFacing.UP,
                HitPosition = new Vec3d(0.5, 1, 0.5)
            };

            bool planted;
            try
            {
                planted = farm.TryPlant(crop, slot, entity, selection);
            }
            catch (Exception e)
            {
                entity.Api.Logger.Warning("[F&F] Sowing {0} at {1} threw: {2}", crop.Code, pos, e.Message);
                planted = false;
            }

            if (!planted)
            {
                // Give the seed back rather than charging for nothing. Silently eating a
                // village's seed on a failed action is the kind of leak nobody notices
                // until the field is inexplicably bare.
                Registry.AddSeed(village, seedCode, 1);
                return false;
            }

            // After the seed is in the ground, never before.
            Registry.NoteCropSown(Plot, seedCode);

            return true;
        }

        /// <summary>
        /// Seed out of a harvest goes to the seed store, not to the food pool.
        ///
        /// How much comes back is the crop's own drop table, which is the difference
        /// between a village that farms sustainably and one that does not: a good harvest
        /// replaces the seed that planted it and leaves some over, a poor one does not,
        /// and neither outcome is a number anybody typed here.
        /// </summary>
        protected override int ClaimFromDrop(ItemStack drop)
        {
            Village village = Home;
            if (village == null) return 0;
            return Registry.HarvestSeed(village, drop);
        }

        public override string DebugLabel() => base.DebugLabel();
    }
}

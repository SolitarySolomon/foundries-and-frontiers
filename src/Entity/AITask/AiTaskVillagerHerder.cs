using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Keeps the village's animals: fills the troughs out of the village's own grain,
    /// clears the hen boxes, and culls the herd back to what the pasture can carry.
    ///
    /// Feeding is where the cost lives. Animals are a way of turning grain the village
    /// already has into meat and eggs it does not, and the whole point is that this is a
    /// trade rather than free food. A village with nothing in its food pool cannot feed
    /// a herd, the herd stops breeding, and that is a real consequence of poor farming
    /// rather than a number quietly going down somewhere.
    ///
    /// Culling reads the animal's own drop table rather than a list of meat codes here,
    /// so it gives exactly what a player butchering the same animal would get, and works
    /// unchanged for animals added by other mods.
    /// </summary>
    public class AiTaskVillagerHerder : AiTaskVillagerWork
    {
        protected override EnumTrade Trade => EnumTrade.Herder;

        protected override EnumPlotKind PlotKind => EnumPlotKind.Pasture;

        protected override int VerticalSearch => 2;

        /// <summary>
        /// How many animals a pasture will carry per hundred blocks of ground.
        ///
        /// A cap rather than a hard fence: the herd is culled back to it, which is what a
        /// herder does. Without one, a village's pasture fills up until the server is
        /// simulating four hundred chickens.
        /// </summary>
        private const float AnimalsPerHundredBlocks = 6f;

        /// <summary>Never cull below this many, or a herd culls itself out of existence.</summary>
        private const int KeepAtLeast = 4;

        private double nextCullCheckAt;

        public AiTaskVillagerHerder(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        protected override bool IsTarget(Block block, BlockPos pos)
        {
            if (block == null || block.Id == 0) return false;

            BlockEntity be = entity.World.BlockAccessor.GetBlockEntity(pos);
            if (be is BlockEntityTrough trough) return !trough.IsFull && CanAffordFeed();
            // Count what is actually collectable, not what is in the box. A nest holding
            // nothing but fertilised eggs looks full and yields nothing, and asking the
            // wrong question here left a herder walking to the same nest forever.
            if (be is BlockEntityHenBox box) return CollectableEggs(box) > 0;

            return false;
        }

        protected override bool Work(BlockPos pos)
        {
            BlockEntity be = entity.World.BlockAccessor.GetBlockEntity(pos);

            if (be is BlockEntityTrough trough) return FillTrough(trough, pos);
            if (be is BlockEntityHenBox box) return CollectEggs(box, pos);

            return false;
        }

        /// <summary>
        /// A pasture with full troughs and empty nest boxes is not idle: it is time to
        /// look at the herd. Culling is checked here rather than as a target because the
        /// thing being worked on is an animal, not a block, and the work loop deals in
        /// blocks.
        /// </summary>
        protected override void OnNothingToDo(Village village, VillagePlot plot)
        {
            if (Now < nextCullCheckAt) return;
            nextCullCheckAt = Now + 30;

            CullToCap(village, plot);
        }

        // --- feeding ------------------------------------------------------------------

        private bool CanAffordFeed()
        {
            Village village = Home;
            return village != null && village.Ledger.CanAfford(EnumVillageResource.Food, FeedCost);
        }

        /// <summary>
        /// Puts something the trough will accept into it, paid for out of the food pool.
        ///
        /// What goes in comes from the trough's own content list rather than a guess:
        /// each trough declares what it takes and how much of it makes one fill level,
        /// so the right answer is already sitting on the block entity.
        /// </summary>
        private bool FillTrough(BlockEntityTrough trough, BlockPos pos)
        {
            Village village = Home;
            if (village == null) return false;

            ContentConfig[] configs = trough.contentConfigs;
            if (configs == null || configs.Length == 0) return false;

            foreach (ContentConfig config in configs)
            {
                if (config?.Content == null || config.QuantityPerFillLevel <= 0) continue;

                config.Content.Resolve(entity.World, "[F&F] trough feed");
                ItemStack stack = config.Content.ResolvedItemstack?.Clone();
                if (stack == null) continue;

                stack.StackSize = config.QuantityPerFillLevel;

                if (!Registry.Spend(village, EnumVillageResource.Food, FeedCost)) return false;

                ItemSlot slot = trough.Inventory?[0];
                if (slot == null)
                {
                    Registry.Unspend(village, EnumVillageResource.Food, FeedCost);
                    return false;
                }

                if (slot.Empty)
                {
                    slot.Itemstack = stack;
                }
                else if (slot.Itemstack.Satisfies(stack))
                {
                    slot.Itemstack.StackSize += stack.StackSize;
                }
                else
                {
                    Registry.Unspend(village, EnumVillageResource.Food, FeedCost);
                    continue;
                }

                slot.MarkDirty();
                trough.MarkDirty(true);
                entity.Api.Logger.VerboseDebug("[F&F] Trough at {0} filled with {1}", pos, stack.GetName());
                return true;
            }

            return false;
        }

        /// <summary>Food value spent on one fill level of feed.</summary>
        private static float FeedCost => 3f;

        // --- eggs ----------------------------------------------------------------------

        /// <summary>
        /// How many eggs in this nest the village may actually take.
        ///
        /// A fertile egg is a chicken the village has not got yet, so it is left alone.
        /// That makes "how many eggs are here" and "how many can I have" different
        /// questions, and both callers have to ask the second one.
        /// </summary>
        private static int CollectableEggs(BlockEntityHenBox box)
        {
            InventoryBase inv = box?.Inventory;
            if (inv == null) return 0;

            int n = 0;
            for (int i = 0; i < inv.Count; i++)
            {
                ItemStack stack = inv[i]?.Itemstack;
                if (stack == null) continue;
                if (IsFertile(stack)) continue;
                n += stack.StackSize;
            }
            return n;
        }

        private static bool IsFertile(ItemStack stack)
            => stack?.Attributes?.HasAttribute("chick") == true;

        private bool CollectEggs(BlockEntityHenBox box, BlockPos pos)
        {
            InventoryBase inv = box.Inventory;
            if (inv == null) return false;

            int taken = 0;
            for (int i = 0; i < inv.Count; i++)
            {
                ItemSlot slot = inv[i];
                if (slot?.Itemstack == null) continue;
                if (IsFertile(slot.Itemstack)) continue;

                int got = Harvest(slot.Itemstack);
                if (got <= 0) continue;

                slot.Itemstack.StackSize -= got;
                if (slot.Itemstack.StackSize <= 0) slot.Itemstack = null;
                slot.MarkDirty();
                taken += got;
            }

            if (taken > 0) box.MarkDirty(true);
            return taken > 0;
        }

        // --- culling ---------------------------------------------------------------------

        /// <summary>
        /// Takes the herd back down to what the pasture carries.
        ///
        /// Adults only, and never below a floor, so a village culls a surplus rather than
        /// eating its own breeding stock. The drops come from the animal's own table, so
        /// this gives the same meat, hide and fat a player would have got.
        /// </summary>
        private void CullToCap(Village village, VillagePlot plot)
        {
            var herd = new List<Entity>();
            int cap = Math.Max(KeepAtLeast, (int)(plot.Area * AnimalsPerHundredBlocks / 100f));

            Entity[] nearby = entity.World.GetEntitiesAround(
                plot.Centre.ToVec3d().Add(0.5, 0, 0.5),
                Math.Max(plot.Width, plot.Length),
                Math.Max(8, VerticalSearch * 4),
                // A player's animals standing in the pasture are not the village's herd,
                // so they do not count toward its cap either. Counting them would have the
                // village cull its own stock to make room for somebody else's.
                e => IsLivestock(e) && IsTheVillagesToCull(e) && plot.Contains(e.Pos.AsBlockPos));

            foreach (Entity e in nearby) herd.Add(e);

            if (herd.Count <= cap) return;

            // One animal is more than one pair of hands holds, and the hands hold one kind
            // of thing at a time. Starting a cull with them already full of eggs would put
            // every scrap of the carcass on the ground. Take the eggs home first.
            if (Villager.IsCarrying) return;

            int over = herd.Count - cap;
            int culled = 0;
            int carried = 0;
            int spilled = 0;

            foreach (Entity animal in herd)
            {
                if (culled >= over) break;
                if (!IsAdult(animal)) continue;

                // Only the herd's own animals are ever counted, so this is only a second
                // look, taken right before the one thing here that cannot be undone.
                if (!IsTheVillagesToCull(animal)) continue;

                List<ItemStack> carcass = RollCarcass(animal);

                // Removed, not Death. Dying leaves a carcass the game lets anyone harvest
                // for the same table we have just rolled, so a cull would give its meat
                // twice. Removed fires no death event and spawns nothing, which is right
                // only because the drops are in hand by now.
                animal.Die(EnumDespawnReason.Removed);
                culled++;

                foreach (ItemStack stack in carcass)
                {
                    int got = Harvest(stack);
                    carried += got;

                    // What will not fit lands where the animal stood, rather than ceasing
                    // to exist. A player walking through the pasture finds the hide.
                    if (got < stack.StackSize)
                    {
                        ItemStack rest = stack.Clone();
                        rest.StackSize = stack.StackSize - got;
                        spilled += rest.StackSize;
                        entity.World.SpawnItemEntity(rest, animal.Pos.XYZ.Add(0, 0.5, 0));
                    }
                }

                // One carcass a trip. The hands are full after the first.
                if (Villager.IsCarrying) break;
            }

            if (culled > 0)
            {
                entity.Api.Logger.Notification(
                    "[F&F] {0} culled {1} from a herd of {2} (cap {3}): carried {4}, left {5} on the ground.",
                    village.Name, culled, herd.Count, cap, carried, spilled);

                // Credited for what somebody actually carried, not for the count of
                // animals. A cull that produced nothing is not a day's use of a pasture.
                if (carried > 0) Registry.NotePlotWorked(village, plot, culled);
            }
        }

        /// <summary>
        /// What butchering this animal gives, rolled now, while it is still alive.
        ///
        /// **The meat is not in the entity's drop list.** Vintage Story keeps an animal's
        /// meat, hide and fat in its harvestable behaviour, and the top-level `drops` of a
        /// vanilla sheep is an empty array, checked in the 1.22.7 asset. That is why a
        /// killed sheep drops nothing until its carcass is harvested. Reading
        /// `Properties.Drops` alone, which this used to do, culled the whole herd for
        /// nothing and logged a successful cull.
        ///
        /// The game's own roll cannot be called. `EntityBehaviorHarvestable.GenerateDrops`
        /// reads `byPlayer.Entity.Stats` with no null check, so with no player it throws,
        /// and its drop table is a protected field. So this reads the same table from the
        /// same place the behaviour reads it at load (its own entry in the entity's server
        /// behaviours) and rolls it the way GenerateDrops does, with the villager standing
        /// in for the player: the villager's loot stat, the animal's weight on anything
        /// edible, a tool-gated drop only for the tool in hand, LastDrop honoured. Decompiled
        /// from VSEssentials 1.22.7, not remembered.
        ///
        /// The top-level drops are added through `Entity.GetDrops`, which the engine
        /// already makes safe for a null player, so a modded animal with a plain drop list
        /// still gives what it gives.
        /// </summary>
        private List<ItemStack> RollCarcass(Entity animal)
        {
            var result = new List<ItemStack>();
            IWorldAccessor world = entity.World;

            ItemStack[] plain = null;
            try { plain = animal.GetDrops(world, animal.Pos.AsBlockPos, null); }
            catch (Exception ex)
            {
                entity.Api.Logger.Warning("[F&F] {0} threw rolling its drops for a cull: {1}", animal.Code, ex.Message);
            }
            if (plain != null)
            {
                foreach (ItemStack s in plain)
                {
                    if (s != null && s.StackSize > 0) result.Add(s);
                }
            }

            // No early return when this is null: the extras further down still apply to an
            // animal with no harvestable table of its own.
            BlockDropItemStack[] drops = HarvestableDropsOf(animal) ?? Array.Empty<BlockDropItemStack>();

            bool mechanical = animal.Properties?.Attributes?["isMechanical"].AsBool() == true;
            float lootRate = mechanical ? 1f : entity.Stats.GetBlended("animalLootDropRate");
            float weight = animal.GetBehavior<EntityBehaviorHarvestable>()?.AnimalWeight ?? 1f;
            EnumTool? inHand = entity.RightHandItemSlot?.Itemstack?.Collectible?.Tool;

            foreach (BlockDropItemStack drop in drops)
            {
                if (drop == null) continue;
                if (drop.Tool.HasValue && drop.Tool != inHand) continue;
                if (!drop.Resolve(world, "[F&F] herder cull ", animal.Code)) continue;

                ItemStack proto = drop.ResolvedItemstack;
                if (proto?.Collectible == null) continue;

                float mult = 1f;
                if (drop.DropModbyStat != null) mult = entity.Stats.GetBlended(drop.DropModbyStat);

                // The animal's condition only scales what can be eaten, the same as the game.
                bool edible = proto.Collectible.GetNutritionProperties(world, proto, entity) != null;
                if (!edible)
                {
                    ItemStack smelted = proto.Collectible.GetCombustibleProperties(world, proto, null)?.SmeltedStack?.ResolvedItemstack;
                    edible = smelted?.Collectible?.GetNutritionProperties(world, smelted, entity) != null;
                }
                if (edible) mult *= weight;

                ItemStack stack = drop.GetNextItemStack(lootRate * mult);
                if (stack == null || stack.StackSize <= 0) continue;

                if (stack.Collectible is IResolvableCollectible resolvable)
                {
                    var dummy = new DummySlot(stack);
                    resolvable.Resolve(dummy, world);
                    stack = dummy.Itemstack;
                    if (stack == null || stack.StackSize <= 0) continue;
                }

                AddSplit(result, stack);
                if (drop.LastDrop) break;
            }

            // The extras other behaviours add to a harvest, the same as GenerateDrops
            // asks for. Vanilla's antler growth is one: sheep, goats and pigs carry it, and
            // leaving this out lost their horns and tusks. Each is called with no player,
            // which the game never does, so one that cannot cope is logged and skipped
            // rather than allowed to take the cull down with it.
            List<IHarvestableDrops> extras = animal.GetInterfaces<IHarvestableDrops>();
            if (extras != null)
            {
                foreach (IHarvestableDrops extra in extras)
                {
                    try
                    {
                        ItemStack[] more = extra.GetHarvestableDrops(world, animal.Pos.AsBlockPos, null);
                        if (more == null) continue;
                        foreach (ItemStack s in more)
                        {
                            if (s != null && s.StackSize > 0) AddSplit(result, s);
                        }
                    }
                    catch (Exception ex)
                    {
                        entity.Api.Logger.Warning(
                            "[F&F] {0} on {1} threw giving harvest drops with no player: {2}",
                            extra.GetType().Name, animal.Code, ex.Message);
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Adds a stack in pieces no larger than its own maximum, the way GenerateDrops
        /// does, so nothing downstream ever handles an impossible stack.
        /// </summary>
        private static void AddSplit(List<ItemStack> into, ItemStack stack)
        {
            int max = Math.Max(1, stack.Collectible?.MaxStackSize ?? 1);
            while (stack.StackSize > max)
            {
                ItemStack part = stack.GetEmptyClone();
                part.StackSize = max;
                stack.StackSize -= max;
                into.Add(part);
            }
            into.Add(stack);
        }

        /// <summary>The drops entry of this animal's harvestable behaviour, or null.</summary>
        private static BlockDropItemStack[] HarvestableDropsOf(Entity animal)
        {
            JsonObject[] behaviours = animal.Properties?.Server?.BehaviorsAsJsonObj;
            if (behaviours == null) return null;

            foreach (JsonObject b in behaviours)
            {
                if (b == null || b["code"].AsString() != "harvestable") continue;

                // Another mod's animal may write its drops in some other shape, and a throw
                // here comes out of the tick and stalls the herder every tick after.
                try
                {
                    return b["drops"].AsObject<BlockDropItemStack[]>();
                }
                catch (Exception e)
                {
                    animal.World.Logger.Warning("[F&F] Could not read the harvest drops of {0}: {1}", animal.Code, e.Message);
                    return null;
                }
            }
            return null;
        }

        /// <summary>
        /// The kinds of animal a herder keeps. Farm animals only.
        ///
        /// Hare and rabbit used to be on this list. They are wild animals, so a pasture
        /// counted every one that hopped across it toward the cap and then deleted it.
        /// </summary>
        private static bool IsLivestock(Entity e)
        {
            if (e == null || !e.Alive) return false;
            if (e is EntityPlayer || e is FFVillager) return false;

            string path = e.Code?.Path;
            if (path == null) return false;

            // config/compat.json's livestockPrefixes, so a mod's farm animals can be added.
            return CompatLists.StartsWithAny(path, CompatLists.LivestockPrefixes);
        }

        /// <summary>
        /// Whether nobody has laid a claim to this animal that the game can see.
        ///
        /// **The ground belongs to the player, and so do their animals.** A pasture is
        /// sited by the village on ground the player never agreed to, animals wander, and
        /// the cull is a deletion with no death event and no corpse. So any sign a player
        /// has made an animal theirs is a hard no:
        ///
        /// - `ownedby`, the game's own ownership marker, which `EntityBehaviorOwnable`
        ///   reads and clears itself when it is stale, so its presence means it is live.
        /// - `clothIds`, which `EntityBehaviorRopeTieable` writes when the animal is on a
        ///   rope.
        /// - a name tag with a name in it.
        ///
        /// All three attribute names decompiled from the 1.22.7 behaviours. This still
        /// cannot tell a player's unmarked sheep in an unfenced field from the village's
        /// own, because the game records nothing that would. The village does not record
        /// it either yet, and until it does an unmarked animal in a village pasture is
        /// treated as the village's.
        /// </summary>
        private static bool IsTheVillagesToCull(Entity e)
        {
            if (e?.WatchedAttributes == null) return false;

            if (e.WatchedAttributes.GetTreeAttribute("ownedby") != null) return false;
            if (e.WatchedAttributes.HasAttribute("clothIds")) return false;

            string name = e.WatchedAttributes.GetTreeAttribute("nametag")?.GetString("name");
            if (!string.IsNullOrEmpty(name)) return false;

            return true;
        }

        /// <summary>
        /// Grown, by the game's own growth attribute where there is one. Codes ending in
        /// a life stage such as chicken-baby are the other half of the same question.
        /// </summary>
        private static bool IsAdult(Entity e)
        {
            string path = e.Code?.Path ?? "";
            if (path.Contains("-baby") || path.Contains("-chick") || path.Contains("-lamb")) return false;

            ITreeAttribute grow = e.WatchedAttributes?.GetTreeAttribute("grow");
            if (grow == null) return true;

            return grow.GetDouble("timeSpawned", 0) > 0
                ? e.World.Calendar.TotalHours - grow.GetDouble("timeSpawned") > 24
                : true;
        }
    }
}

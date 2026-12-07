using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FoundriesFrontiers
{
    /// <summary>What one block costs a village, and out of which pool.</summary>
    public class BuildCost
    {
        [JsonProperty] public string Pool;
        [JsonProperty] public float Value;
    }

    /// <summary>
    /// Works out what a block costs a village to build with.
    ///
    /// Three answers, tried in order, and the order is the whole point.
    ///
    /// **First, the resource table.** If a village would take the thing off a villager's
    /// hands, it already has a price: a log is four wood because that is what a log is
    /// worth in the storehouse. Nothing else should get a say.
    ///
    /// **Second, the game's own crafting recipe.** A bed, a door, a chest, a block of cob:
    /// nobody carries those into a storehouse, so the table rightly ignores them, but the
    /// game knows exactly what each one is made of. Cob is five soil and four dry grass;
    /// a bed is planks and cloth. Adding up the ingredients gives a real number derived
    /// from the game rather than a number somebody typed, and it updates itself when the
    /// game or another mod changes a recipe.
    ///
    /// **Third, the block's material.** Stone is stone, wood is wood. A rough floor for
    /// anything with no recipe, which is mostly natural blocks and the odd decoration.
    ///
    /// Only when all three fail is a block unpriced, and the catalogue counts those so a
    /// building the village is getting for free is visible rather than discovered later
    /// as an economy that does not bite.
    /// </summary>
    public class BlockPricer
    {
        /// <summary>Material name to what a block of it is worth. The floor.</summary>
        [JsonProperty("byMaterial")] public Dictionary<string, BuildCost> ByMaterial =
            new Dictionary<string, BuildCost>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Hand written prices, for things with no recipe the game can be asked about.
        /// Longest matching code fragment wins. Kept as short as possible: every entry
        /// here is a number nobody derived, which is exactly what the recipe pass exists
        /// to avoid.
        /// </summary>
        [JsonProperty("byCode")] public Dictionary<string, BuildCost> ByCode =
            new Dictionary<string, BuildCost>(StringComparer.OrdinalIgnoreCase);

        [JsonIgnore] private ResourceTable table;
        [JsonIgnore] private ICoreServerAPI api;

        /// <summary>Where a block's price came from. Order matches the rungs.</summary>
        private enum Source { Table, Recipe, Code, Material, Free, None }

        private static readonly int SourceCount = Enum.GetValues(typeof(Source)).Length;

        /// <summary>
        /// Every block's answer, worked out once. The table rung used to run on every
        /// call and never cache, so it was counted per placed block while the other rungs
        /// were counted per kind of block, and the report added the two together.
        /// </summary>
        [JsonIgnore] private readonly Dictionary<int, (Source source, EnumVillageResource pool, float value)> resolved =
            new Dictionary<int, (Source, EnumVillageResource, float)>();

        /// <summary>Placed blocks priced by each source, every position counted.</summary>
        [JsonIgnore] private readonly int[] placed = new int[SourceCount];

        /// <summary>Distinct kinds of block priced by each source.</summary>
        [JsonIgnore] private readonly int[] kinds = new int[SourceCount];

        public void Prepare(ICoreServerAPI serverApi, ResourceTable resourceTable)
        {
            api = serverApi;
            table = resourceTable;
            resolved.Clear();
            Array.Clear(placed, 0, placed.Length);
            Array.Clear(kinds, 0, kinds.Length);
        }

        /// <summary>
        /// The same answer as <see cref="CostOf"/> for a block placed during play rather
        /// than costed into a schematic, so the load report's counts are not moved by it.
        /// </summary>
        public bool PriceOf(Block block, out EnumVillageResource pool, out float value)
        {
            pool = default;
            value = 0;
            if (block?.Code == null || api == null) return false;

            if (!resolved.TryGetValue(block.BlockId, out var answer))
            {
                answer = Resolve(block);
                resolved[block.BlockId] = answer;
            }

            if (answer.source == Source.None) return false;
            pool = answer.pool;
            value = answer.value;
            return true;
        }

        /// <summary>
        /// What this block costs. False means nothing could put a price on it at all.
        ///
        /// True with a value of zero means the config prices it at nothing on purpose,
        /// which is what byMaterial's zero entries (water, snow, ice, lava) are for. That
        /// is counted apart from the blocks nothing could price, because the report tells
        /// whoever reads it to treat the second number as a problem.
        /// </summary>
        public bool CostOf(Block block, out EnumVillageResource pool, out float value)
        {
            pool = default;
            value = 0;
            if (block?.Code == null || api == null) return false;

            if (!resolved.TryGetValue(block.BlockId, out var answer))
            {
                answer = Resolve(block);
                resolved[block.BlockId] = answer;
                kinds[(int)answer.source]++;
            }
            placed[(int)answer.source]++;

            if (answer.source == Source.None) return false;
            pool = answer.pool;
            value = answer.value;
            return true;
        }

        private (Source source, EnumVillageResource pool, float value) Resolve(Block block)
        {
            // 1. Would a village accept one as a deposit? Then that is its price.
            //
            // A table weight of zero or less is not a price. It used to end the walk here
            // and report the block as priced while the caller booked it unpriced, and the
            // block never reached the rungs below. One edited weight would have made a
            // building quietly free. It now falls through like any other miss.
            if (table != null)
            {
                var stack = new ItemStack(block);
                EnumVillageResource? r = table.Classify(stack);
                if (r != null)
                {
                    float v = table.UnitValue(stack, r.Value);
                    if (v > 0 && !float.IsInfinity(v)) return (Source.Table, r.Value, v);
                }
            }

            // 2. What does the game say it is made of?
            if (FromRecipeOf(block, out EnumVillageResource pool, out float value))
            {
                return (Source.Recipe, pool, value);
            }

            // 3. A hand written price, for the handful with no recipe worth having.
            if (FromCodeTable(block, out pool, out value))
            {
                return (Source.Code, pool, value);
            }

            // 4. What it is made of, roughly. Zero here is a decision, not a miss.
            if (ByMaterial.TryGetValue(block.BlockMaterial.ToString(), out BuildCost mat)
                && mat != null
                && VillageResources.Parse(mat.Pool) is EnumVillageResource mr)
            {
                if (mat.Value > 0 && !float.IsInfinity(mat.Value)) return (Source.Material, mr, mat.Value);
                if (mat.Value == 0) return (Source.Free, mr, 0f);
            }

            return (Source.None, default, 0f);
        }

        // --- asking the game --------------------------------------------------------

        /// <summary>
        /// Adds up what a grid recipe for this block consumes.
        ///
        /// Only ingredients that are actually used up count: a recipe that wants a hammer
        /// held in the grid is asking for a tool, not spending one, and charging a village
        /// for the hammer every time it lays a block would be nonsense.
        ///
        /// The result is divided by how many the recipe makes, so four planks from one log
        /// is one wood each rather than four.
        ///
        /// One level deep on purpose. An ingredient that is itself crafted almost always
        /// has a storehouse price already (planks, bricks, logs), and chasing the chain
        /// further risks a loop for very little.
        /// </summary>
        private bool FromRecipeOf(Block block, out EnumVillageResource pool, out float value)
        {
            pool = default;
            value = 0;

            GridRecipe recipe = FindRecipeFor(block);
            if (recipe?.ResolvedIngredients == null) return false;

            var totals = new float[VillageResources.Count];
            bool anything = false;

            foreach (CraftingRecipeIngredient ing in recipe.ResolvedIngredients)
            {
                if (ing == null) continue;
                if (ing.IsTool || !ing.Consume) continue;

                ItemStack stack = ing.ResolvedItemStack;
                if (stack == null) continue;

                EnumVillageResource? r = table?.Classify(stack);
                float per;

                if (r != null)
                {
                    per = table.UnitValue(stack, r.Value);
                }
                else if (stack.Block != null
                         && ByMaterial.TryGetValue(stack.Block.BlockMaterial.ToString(), out BuildCost m)
                         && m != null
                         && VillageResources.Parse(m.Pool) is EnumVillageResource mr2)
                {
                    r = mr2;
                    per = m.Value;
                }
                else continue;

                // A negative weight would subtract from the recipe's total, and a zero one
                // adds nothing: neither is a price to add up.
                if (!(per > 0) || float.IsInfinity(per)) continue;

                int count = Math.Max(1, ing.Quantity);
                totals[(int)r.Value] += per * count;
                anything = true;
            }

            if (!anything) return false;

            int made = Math.Max(1, recipe.Output?.Quantity ?? 1);

            // Charge it to whichever pool the bulk of it came from. A bed is mostly wood
            // with a little cloth, and splitting one block across two pools would make a
            // village unable to build a house for want of a scrap of linen.
            int best = 0;
            for (int i = 1; i < totals.Length; i++) if (totals[i] > totals[best]) best = i;
            if (totals[best] <= 0) return false;

            float sum = 0;
            foreach (float t in totals) sum += t;

            pool = (EnumVillageResource)best;
            value = sum / made;
            return value > 0;
        }

        /// <summary>
        /// The first grid recipe whose output is this block.
        ///
        /// Walked rather than indexed because it happens once per distinct block at load
        /// and the list is a few thousand entries, which is nothing next to reading the
        /// schematics themselves.
        /// </summary>
        private GridRecipe FindRecipeFor(Block block)
        {
            List<GridRecipe> recipes = api?.World?.GridRecipes;
            if (recipes == null) return null;

            foreach (GridRecipe recipe in recipes)
            {
                ItemStack made = recipe?.Output?.ResolvedItemStack;
                if (made?.Block == null) continue;
                if (made.Block.BlockId == block.BlockId) return recipe;
            }
            return null;
        }

        private bool FromCodeTable(Block block, out EnumVillageResource pool, out float value)
        {
            pool = default;
            value = 0;

            string code = block.Code.Path.ToLowerInvariant();

            BuildCost best = null;
            int bestLen = -1;
            foreach (var kv in ByCode)
            {
                // An empty key is contained in every code and a null entry is no price, so
                // neither may win the longest-match and shadow a real entry.
                if (string.IsNullOrEmpty(kv.Key) || kv.Value == null) continue;
                if (kv.Key.Length > bestLen && code.Contains(kv.Key.ToLowerInvariant()))
                {
                    best = kv.Value;
                    bestLen = kv.Key.Length;
                }
            }

            if (best == null) return false;
            if (VillageResources.Parse(best.Pool) is not EnumVillageResource r) return false;
            if (!(best.Value > 0) || float.IsInfinity(best.Value)) return false;

            pool = r;
            value = best.Value;
            return true;
        }

        /// <summary>
        /// Where the prices came from, every figure in the same two units: placed blocks
        /// across every schematic, and in brackets how many distinct kinds of block those
        /// were. The kinds are the number to act on, since one missing fragment in
        /// resources.json fixes every placed copy of a kind at once.
        /// </summary>
        public string Report()
        {
            int total = 0, totalKinds = 0;
            for (int i = 0; i < SourceCount; i++) { total += placed[i]; totalKinds += kinds[i]; }

            return "priced " + total + " placed block(s) of " + totalKinds + " kind(s): "
                 + Part(Source.Table) + " from the storehouse table, "
                 + Part(Source.Recipe) + " from crafting recipes, "
                 + Part(Source.Code) + " from the fallback list, "
                 + Part(Source.Material) + " from material, "
                 + Part(Source.Free) + " free by config, "
                 + Part(Source.None) + " not at all";
        }

        private string Part(Source s) => placed[(int)s] + " (" + kinds[(int)s] + " kind(s))";
    }
}

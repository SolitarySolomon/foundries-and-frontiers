using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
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
    /// hands, it already has a price: what the crate charges to draw one out, which is
    /// the higher of its weight and what the game says it costs to make. A log is four
    /// wood; a cobblestone is eight stones and a clay over two. Nothing else should get
    /// a say, and building and the crate never disagree about a block.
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
            // 1. Would a village accept one as a deposit? Then it costs what drawing one out
            //    of the crate costs: the higher of its weight and its honest cost to make.
            //
            // It used to be the weight alone, so a building paid about 1 stone for a
            // cobblestone that the crate would only hand over for 4.5, and a village could
            // build with what it could never have taken out of its own stores. Building and
            // the crate now agree on every block the table knows.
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
                    float v = table.WithdrawPrice(stack, r.Value);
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
        /// The result is divided by how many the recipe makes, so a planks block made of
        /// four planks costs four planks' worth rather than four blocks'.
        ///
        /// The recipe is read one level deep here, and each ingredient is priced by the
        /// resource table at the higher of its weight and what the game says it costs to
        /// make, which walks further down where it has to and stops on a loop.
        /// </summary>
        private bool FromRecipeOf(Block block, out EnumVillageResource pool, out float value)
        {
            pool = default;
            value = 0;

            // The cheapest recipe that prices, the same rule the storehouse uses. The
            // first one found used to win, which made the answer depend on file order.
            //
            // A recipe priced in full beats one with a gap in it, whatever the figures say.
            // A recipe missing its main ingredient adds up to almost nothing, and taking the
            // cheapest would always pick it.
            bool found = false, foundComplete = false;
            foreach (GridRecipe recipe in RecipesFor(block))
            {
                if (!PriceRecipe(recipe, block, out EnumVillageResource p, out float v, out bool complete)) continue;
                bool better = !found
                    || (complete && !foundComplete)
                    || (complete == foundComplete && v < value);
                if (!better) continue;

                found = true;
                foundComplete = complete;
                pool = p;
                value = v;
            }
            return found;
        }

        /// <summary>
        /// Adds up one recipe. Lenient where the storehouse is strict: an ingredient
        /// nothing can price is left out rather than sinking the recipe, because a
        /// building needs some price for a block more than it needs a perfect one, and
        /// the material rung below is a rougher guess than most partial recipes.
        /// </summary>
        private bool PriceRecipe(GridRecipe recipe, Block block, out EnumVillageResource pool, out float value,
                                 out bool complete)
        {
            pool = default;
            value = 0;
            complete = true;
            if (recipe?.ResolvedIngredients == null) return false;

            var totals = new float[VillageResources.Count];
            float unattributed = 0;
            bool anything = false;

            foreach (CraftingRecipeIngredient ing in recipe.ResolvedIngredients)
            {
                if (ing == null) continue;
                if (ing.IsTool || !ing.Consume || ing.ReturnedStack != null) continue;

                // A bucket of water: the bucket is not used up and the water has no price.
                if (ing.RecipeAttributes?["requiresContent"]?.Exists == true) continue;

                if (!PriceIngredient(ing, out EnumVillageResource? r, out float per)
                    || !(per > 0) || float.IsInfinity(per))
                {
                    // A negative weight would subtract from the total, and a zero or missing
                    // one adds nothing: neither is a price, and the recipe now has a gap.
                    complete = false;
                    continue;
                }

                float cost = per * Math.Max(1, ing.Quantity);
                if (r is EnumVillageResource known) totals[(int)known] += cost;
                else unattributed += cost;
                anything = true;
            }

            if (!anything) return false;

            int made = Math.Max(1, recipe.Output?.ResolvedItemStack?.StackSize ?? recipe.Output?.Quantity ?? 1);

            // Charge it to whichever pool the bulk of it came from. A bed is mostly wood
            // with a little cloth, and splitting one block across two pools would make a
            // village unable to build a house for want of a scrap of linen. An input that
            // belongs to no pool (a crafted part, say) still counts toward the price, but
            // not toward choosing the pool.
            int best = 0;
            for (int i = 1; i < totals.Length; i++) if (totals[i] > totals[best]) best = i;

            if (totals[best] > 0)
            {
                pool = (EnumVillageResource)best;
            }
            else if (ByMaterial.TryGetValue(block.BlockMaterial.ToString(), out BuildCost mat)
                     && mat != null
                     && VillageResources.Parse(mat.Pool) is EnumVillageResource mp)
            {
                pool = mp;
            }
            else return false;

            float sum = unattributed;
            foreach (float t in totals) sum += t;

            value = sum / made;
            return value > 0 && !float.IsInfinity(value);
        }

        /// <summary>
        /// One ingredient's price and pool.
        ///
        /// A wildcard or a tag has no resolved stack, and used to be skipped as if free,
        /// which made linen, planks, mudbrick and cob far too cheap. The resource table
        /// now finds the cheapest real thing that satisfies it, priced at the higher of its
        /// weight and what the game says it costs to make. Only when nothing can price it
        /// does a block fall back to what it is made of.
        /// </summary>
        private bool PriceIngredient(CraftingRecipeIngredient ing, out EnumVillageResource? pool, out float per)
        {
            pool = null;
            per = 0;

            if (table != null && table.CheapestMatch(ing, out CollectibleObject best, out float value))
            {
                per = value;
                pool = table.Classify(new ItemStack(best));
                if (pool == null && best is Block bb && MaterialPool(bb, out EnumVillageResource bp, out _)) pool = bp;
                return true;
            }

            if (ing.ResolvedItemStack?.Block is Block b && MaterialPool(b, out EnumVillageResource mp, out float mv))
            {
                pool = mp;
                per = mv;
                return true;
            }
            return false;
        }

        private bool MaterialPool(Block block, out EnumVillageResource pool, out float value)
        {
            pool = default;
            value = 0;
            if (!ByMaterial.TryGetValue(block.BlockMaterial.ToString(), out BuildCost m) || m == null) return false;
            if (VillageResources.Parse(m.Pool) is not EnumVillageResource r) return false;
            pool = r;
            value = m.Value;
            return true;
        }

        /// <summary>
        /// The grid recipes that make this block, or failing that one of its rotations.
        ///
        /// Recipes make the north-facing (or otherwise default) variant, and a schematic
        /// is full of the other three: a bed facing south, east and west plank stairs,
        /// slanted roofing on every side of a roof. Those never matched a recipe and fell
        /// to the material rung. The block's own rotation and flip answers, which are the
        /// ones WorldEdit and schematic placement use, lead back to the variant a recipe
        /// actually makes.
        /// </summary>
        private List<GridRecipe> RecipesFor(Block block)
        {
            var found = new List<GridRecipe>();
            if (table == null) return found;

            found.AddRange(table.GridRecipesMaking(block));
            if (found.Count > 0) return found;

            var seen = new HashSet<int> { block.BlockId };
            foreach (AssetLocation code in TurnedCodes(block))
            {
                if (code == null) continue;
                Block turned = api.World.GetBlock(code);
                if (turned == null || turned.BlockId == 0 || !seen.Add(turned.BlockId)) continue;
                found.AddRange(table.GridRecipesMaking(turned));
            }
            return found;
        }

        private static IEnumerable<AssetLocation> TurnedCodes(Block block)
        {
            var codes = new List<AssetLocation>();
            foreach (int angle in new[] { 90, 180, 270 })
            {
                try { codes.Add(block.GetRotatedBlockCode(angle)); } catch { }
            }
            try { codes.Add(block.GetHorizontallyFlippedBlockCode(EnumAxis.X)); } catch { }
            try { codes.Add(block.GetHorizontallyFlippedBlockCode(EnumAxis.Z)); } catch { }
            try { codes.Add(block.GetVerticallyFlippedBlockCode()); } catch { }
            return codes;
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

using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// What the game says a thing costs to make.
    ///
    /// The weights in resources.json are what a village pays for a thing that is carried
    /// in. They are typed by hand, and wherever one of them disagrees with the game's own
    /// recipes the storehouse turned into a converter: a log went in at 4 and came back
    /// as 16 planks, because a plank was typed at 0.25 and the saw makes 12 from a log;
    /// a clay went in at 1 and a brick came out at 1.5, when the game wants four clay and
    /// a firing for one brick. This works the number out from the game instead.
    ///
    /// **The cost of a thing** is the cheapest of the ways the game knows to make it:
    /// a grid recipe, a clay forming recipe, a firing or smelt (with a pit kiln's fuel,
    /// shared over the kiln's load, for anything fired in one), a quern grinding, or a
    /// baking step. Each ingredient is priced at the cheaper of its own weight and its
    /// own cost to make, so the answer is what it would take to get the inputs together
    /// the cheapest way and turn them into one.
    ///
    /// **Strict on purpose.** An ingredient nothing can price (mortar, a portion of
    /// water, flint powder) makes that route unpriceable rather than free, because a
    /// route that leaves out one of its inputs reads cheaper than it is. Tools, things
    /// handed back after crafting, and liquids are not ingredients that are used up.
    ///
    /// **Recycling routes do not count.** A planks block saws back into four planks,
    /// and the planks block is typed at 1 wood, so pricing a plank through it would say
    /// a plank costs a quarter and undo the whole point. A route is skipped when one of
    /// its inputs can only be priced by going back through the very thing being made.
    ///
    /// **Server only**, and worked out on first use once the recipes exist. Everything
    /// is cached: a price is a fact about the content, not the world.
    /// </summary>
    /// <remarks>
    /// Read from the 1.22.7 code, not remembered:
    /// <list type="bullet">
    /// <item>Clay forming: the first clay sets out an 8 by 8 base layer (64 voxels) for
    /// nothing, and every clay put in adds 25 voxels (BlockEntityClayForm.PutClay and
    /// CreateInitialWorkItem). What is left over when the piece is finished is lost. So
    /// a piece of V voxels takes max(1, ceil((V - 64) / 25)) clay.</item>
    /// <item>Pit kiln: fires anything whose smelting type is Fire, up to the ground
    /// storage's capacity (1, 2, 4, 12 or the stacking capacity, capped by MaxFireable),
    /// and burns the stage materials named in the pitkiln block's attributes.</item>
    /// <item>A nugget's grid recipe is a template. ItemNugget.OnCreatedByCrafting sets
    /// the real count from the ore's metalUnits, one nugget per five units.</item>
    /// </list>
    /// Not modelled, so their outputs fall back to their weights: barrel recipes, alloys,
    /// smithing, knapping, cooking pots, the pulverizer. Fuel for smelting metal is not
    /// charged either, because charcoal is in no pool.
    /// </remarks>
    public partial class ResourceTable
    {
        private const int RecipeDepthLimit = 12;

        /// <summary>Voxels one clay adds to a forming (BlockEntityClayForm.PutClay).</summary>
        private const int ClayVoxelsPerItem = 25;

        /// <summary>The 8 by 8 base layer a forming starts with (CreateInitialWorkItem).</summary>
        private const int ClayFormFreeVoxels = 64;

        /// <summary>A way to turn one thing into another that is not a crafting grid.</summary>
        private sealed class Transform
        {
            public CollectibleObject Input;

            /// <summary>How many of the input go into one of the output.</summary>
            public float InputsPerOutput;

            /// <summary>Fired in a pit kiln, so the kiln's fuel is part of the cost.</summary>
            public bool KilnFired;
        }

        private bool recipesIndexed;
        private Dictionary<CollectibleObject, List<GridRecipe>> gridByOutput;
        private Dictionary<CollectibleObject, List<ClayFormingRecipe>> clayByOutput;
        private Dictionary<CollectibleObject, List<Transform>> transformsByOutput;

        /// <summary>Settled answers. Null is an answer: nothing can price it.</summary>
        private readonly Dictionary<CollectibleObject, float?> madeCost =
            new Dictionary<CollectibleObject, float?>(ReferenceEqualityComparer.Instance);

        /// <summary>What is being priced right now, so a loop in the recipes ends.</summary>
        private readonly HashSet<CollectibleObject> making =
            new HashSet<CollectibleObject>(ReferenceEqualityComparer.Instance);

        private readonly Dictionary<string, List<CollectibleObject>> matchCache =
            new Dictionary<string, List<CollectibleObject>>(StringComparer.Ordinal);

        private static HashSet<CollectibleObject> NewSet() =>
            new HashSet<CollectibleObject>(ReferenceEqualityComparer.Instance);

        // --- the questions callers ask ------------------------------------------------

        /// <summary>
        /// What one of these costs to make, the cheapest way the game knows, in pool value.
        /// Null when the game has no route that can be priced, which is most raw goods.
        /// </summary>
        public float? RecipeCost(CollectibleObject obj)
        {
            if (obj?.Code == null || !EnsureRecipeIndex()) return null;
            if (madeCost.TryGetValue(obj, out float? known)) return known;

            float? cost = CostToMake(obj, 0, NewSet());

            // Settled at the top whatever the recursion leaned on, because nothing above
            // it was in progress. Deeper answers that leaned on an ancestor are not kept.
            madeCost[obj] = cost;
            return cost;
        }

        /// <summary>
        /// What one item costs to take out of a village: its weight, or what the game says
        /// it costs to make, whichever is more. Never less than the inputs, so the crate
        /// cannot do a free crafting step, and never less than the weight, so a recipe
        /// read wrongly cannot make a thing cheaper than the table says it is.
        /// </summary>
        public float WithdrawPrice(ItemStack stack, EnumVillageResource pool)
        {
            float w = UnitValue(stack, pool);
            float? made = RecipeCost(stack?.Collectible);
            return made is float m && m > w ? m : w;
        }

        /// <summary>
        /// What one item is worth when it is handed in: its weight, or what the game says
        /// it costs to make, whichever is less. Never more than its inputs, so taking the
        /// inputs out, crafting, and handing the result back cannot make value.
        /// </summary>
        public float DepositPrice(ItemStack stack, EnumVillageResource pool)
        {
            float w = UnitValue(stack, pool);
            float? made = RecipeCost(stack?.Collectible);
            return made is float m && m < w ? m : w;
        }

        /// <summary>
        /// The cheapest concrete thing that satisfies this ingredient, and what it is worth.
        /// For the block pricer, which prices one recipe level itself and needs wildcards
        /// and tags resolved to something real rather than skipped as free.
        /// </summary>
        public bool CheapestMatch(CraftingRecipeIngredient ing, out CollectibleObject best, out float value)
        {
            best = null;
            value = 0;
            if (ing == null || !EnsureRecipeIndex()) return false;

            float? bestValue = null;
            foreach (CollectibleObject c in Candidates(ing))
            {
                float? v = CheapestToHave(c);
                if (v is float f && (bestValue == null || f < bestValue))
                {
                    bestValue = f;
                    best = c;
                }
            }
            if (bestValue == null) return false;
            value = bestValue.Value;
            return true;
        }

        /// <summary>The cheaper of a thing's weight and its cost to make, or null if neither exists.</summary>
        public float? CheapestToHave(CollectibleObject obj)
        {
            if (obj?.Code == null) return null;
            float? w = WeightOf(obj);
            float? r = RecipeCost(obj);
            return Min(w, r);
        }

        /// <summary>The grid recipes that make exactly this thing.</summary>
        public IReadOnlyList<GridRecipe> GridRecipesMaking(CollectibleObject obj)
        {
            if (obj == null || !EnsureRecipeIndex()) return Array.Empty<GridRecipe>();
            return gridByOutput.TryGetValue(obj, out List<GridRecipe> list) ? list : Array.Empty<GridRecipe>();
        }

        // --- the recursion ------------------------------------------------------------

        /// <summary>
        /// The cheapest route to one of these. <paramref name="leaned"/> collects anything
        /// in progress further up that this answer depended on through a loop or the depth
        /// limit; an answer that leaned on nothing is a fact and is kept.
        /// </summary>
        private float? CostToMake(CollectibleObject obj, int depth, HashSet<CollectibleObject> leaned)
        {
            if (madeCost.TryGetValue(obj, out float? known)) return known;

            if (depth > RecipeDepthLimit || making.Contains(obj))
            {
                leaned.Add(obj);
                return null;
            }

            making.Add(obj);
            float? best = null;
            HashSet<CollectibleObject> mine = NewSet();

            void Consider(float? cost, HashSet<CollectibleObject> routeLeaned)
            {
                // Made out of itself: a recycling route, not a way to make one.
                if (routeLeaned.Contains(obj)) return;
                mine.UnionWith(routeLeaned);
                if (cost is float c && c >= 0 && float.IsFinite(c) && (best == null || c < best)) best = c;
            }

            try
            {
                if (gridByOutput.TryGetValue(obj, out List<GridRecipe> grids))
                {
                    foreach (GridRecipe recipe in grids)
                    {
                        HashSet<CollectibleObject> l = NewSet();
                        Consider(GridCost(recipe, obj, depth, l), l);
                    }
                }

                if (clayByOutput.TryGetValue(obj, out List<ClayFormingRecipe> clays))
                {
                    foreach (ClayFormingRecipe recipe in clays)
                    {
                        HashSet<CollectibleObject> l = NewSet();
                        Consider(ClayCost(recipe, obj, depth, l), l);
                    }
                }

                if (transformsByOutput.TryGetValue(obj, out List<Transform> transforms))
                {
                    foreach (Transform t in transforms)
                    {
                        HashSet<CollectibleObject> l = NewSet();
                        Consider(TransformCost(t, obj, depth, l), l);
                    }
                }
            }
            finally
            {
                making.Remove(obj);
            }

            mine.Remove(obj);
            leaned.UnionWith(mine);
            if (mine.Count == 0) madeCost[obj] = best;
            return best;
        }

        /// <summary>
        /// One candidate input, priced at the cheaper of its weight and its cost to make.
        /// Null, and nothing added to <paramref name="leaned"/>, when pricing it went back
        /// through <paramref name="forWhat"/>: that input is only reachable by recycling.
        /// </summary>
        private float? Have(CollectibleObject c, CollectibleObject forWhat, int depth, HashSet<CollectibleObject> leaned)
        {
            if (c == null) return null;
            if (ReferenceEquals(c, forWhat)) return null;

            HashSet<CollectibleObject> l = NewSet();
            float? r = CostToMake(c, depth + 1, l);
            if (l.Contains(forWhat)) return null;

            leaned.UnionWith(l);
            return Min(WeightOf(c), r);
        }

        /// <summary>The cheapest candidate for one ingredient, each divided by what it yields.</summary>
        private float? IngredientCost(CraftingRecipeIngredient ing, CollectibleObject forWhat, int depth,
                                      HashSet<CollectibleObject> leaned, System.Func<CollectibleObject, float> yieldOf = null)
        {
            float? best = null;
            foreach (CollectibleObject c in Candidates(ing))
            {
                float? v = Have(c, forWhat, depth, leaned);
                if (v is not float f) continue;
                float per = yieldOf == null ? f : f / Math.Max(1f, yieldOf(c));
                if (best == null || per < best) best = per;
            }
            return best;
        }

        private float? GridCost(GridRecipe recipe, CollectibleObject forWhat, int depth, HashSet<CollectibleObject> leaned)
        {
            if (recipe?.ResolvedIngredients == null || !recipe.Enabled) return null;
            ItemStack made = recipe.Output?.ResolvedItemStack;
            if (made == null) return null;

            // ItemNugget sets its own count from the ore it was crushed from, so the
            // recipe's quantity is a placeholder and the ore's metal units are the yield.
            bool nugget = forWhat is ItemNugget;
            int outQty = nugget ? 1 : Math.Max(1, made.StackSize);

            float total = 0;
            bool anything = false;
            foreach (CraftingRecipeIngredient ing in recipe.ResolvedIngredients)
            {
                if (ing == null) continue;
                if (ing.IsTool || !ing.Consume || ing.ReturnedStack != null) continue;

                // A bucket of water is not used up, the water is, and a portion of water
                // has no price. Unpriceable, not free.
                if (ing.RecipeAttributes?["requiresContent"]?.Exists == true) return null;

                float? each = nugget
                    ? IngredientCost(ing, forWhat, depth, leaned, NuggetsFrom)
                    : IngredientCost(ing, forWhat, depth, leaned);
                if (each is not float e) return null;

                total += e * Math.Max(1, ing.Quantity);
                anything = true;
            }

            return anything ? total / outQty : null;
        }

        /// <summary>How many nuggets ItemNugget makes from one of this ore.</summary>
        private static float NuggetsFrom(CollectibleObject ore)
        {
            if (ore is not ItemOre) return 1;
            int units = ore.Attributes?["metalUnits"]?.AsInt(5) ?? 5;
            return Math.Max(1, units / 5);
        }

        private float? ClayCost(ClayFormingRecipe recipe, CollectibleObject forWhat, int depth, HashSet<CollectibleObject> leaned)
        {
            ItemStack made = recipe?.Output?.ResolvedItemstack;
            CraftingRecipeIngredient ing = recipe?.Ingredient;
            bool[,,] voxels = recipe?.Voxels;
            if (made == null || ing == null || voxels == null) return null;

            int filled = 0;
            foreach (bool v in voxels) if (v) filled++;
            if (filled == 0) return null;

            int clay = Math.Max(1, (int)Math.Ceiling((filled - ClayFormFreeVoxels) / (double)ClayVoxelsPerItem));

            float? each = IngredientCost(ing, forWhat, depth, leaned);
            if (each is not float e) return null;
            return e * clay / Math.Max(1, made.StackSize);
        }

        private float? TransformCost(Transform t, CollectibleObject forWhat, int depth, HashSet<CollectibleObject> leaned)
        {
            float? input = Have(t.Input, forWhat, depth, leaned);
            if (input is not float i) return null;

            float perInput = i;
            if (t.KilnFired)
            {
                float? fuel = KilnFuelPerItem(t.Input, forWhat, depth, leaned);
                if (fuel is not float f) return null;
                perInput += f;
            }
            return perInput * t.InputsPerOutput;
        }

        // --- the pit kiln ---------------------------------------------------------------

        private Block pitKiln;
        private bool pitKilnLooked;

        /// <summary>
        /// The pit kiln's fuel for one load of this item, shared over as many as one load
        /// holds. Null when it cannot go in a pit kiln or its fuel cannot be priced.
        /// </summary>
        private float? KilnFuelPerItem(CollectibleObject input, CollectibleObject forWhat, int depth, HashSet<CollectibleObject> leaned)
        {
            int load = KilnLoad(input);
            if (load <= 0) return null;

            if (!pitKilnLooked)
            {
                pitKilnLooked = true;
                pitKiln = api.World.GetBlock(new AssetLocation("game", "pitkiln"));
            }
            if (pitKiln?.Attributes == null) return null;

            if (pitKiln.Attributes["modelConfigs"]?.Token is not JObject configs) return null;
            if (pitKiln.Attributes["buildMats"]?.Token is not JObject mats) return null;

            // The same choice BlockPitkiln makes: the first model config whose key matches
            // the item's code, in the order the file lists them.
            JToken config = null;
            foreach (JProperty p in configs.Properties())
            {
                if (WildcardUtil.Match(new AssetLocation(p.Name), input.Code)) { config = p.Value; break; }
            }
            if (config?["buildMatCodes"] is not JArray stages || stages.Count == 0) return null;

            float total = 0;
            foreach (JToken stage in stages)
            {
                string matCode = stage?.ToString();
                if (string.IsNullOrEmpty(matCode) || mats[matCode] is not JArray options) return null;

                float? cheapest = null;
                foreach (JToken opt in options)
                {
                    CollectibleObject fuel = Resolve(opt?["type"]?.ToString(), opt?["code"]?.ToString());
                    float? v = Have(fuel, forWhat, depth, leaned);
                    if (v is not float f) continue;
                    int qty = opt?["quantity"]?.Type == JTokenType.Integer ? (int)opt["quantity"] : 1;
                    float cost = f * Math.Max(1, qty);
                    if (cheapest == null || cost < cheapest) cheapest = cost;
                }
                if (cheapest is not float c) return null;
                total += c;
            }

            return total / load;
        }

        /// <summary>How many of this one ground storage pile holds, which is one pit kiln load.</summary>
        private static int KilnLoad(CollectibleObject input)
        {
            GroundStorageProperties props = input.GetBehavior<CollectibleBehaviorGroundStorable>()?.StorageProps;
            if (props == null) return 0;

            // BlockEntityGroundStorage.Capacity, word for word.
            int capacity = props.Layout switch
            {
                EnumGroundStorageLayout.SingleCenter => 1,
                EnumGroundStorageLayout.Halves => 2,
                EnumGroundStorageLayout.WallHalves => 2,
                EnumGroundStorageLayout.Quadrants => 4,
                EnumGroundStorageLayout.Messy12 => 12,
                EnumGroundStorageLayout.Stacking => props.StackingCapacity,
                _ => 1,
            };
            return Math.Max(0, Math.Min(capacity, props.MaxFireable));
        }

        // --- reading the recipes ---------------------------------------------------------

        /// <summary>
        /// Builds the output indexes once the recipes exist. False, with nothing cached,
        /// when it is too early or the wrong side: an index built from an empty recipe
        /// list would answer "no recipe" for everything for the rest of the session.
        /// </summary>
        private bool EnsureRecipeIndex()
        {
            if (recipesIndexed) return true;
            if (api?.Side != EnumAppSide.Server || api.World?.Collectibles == null) return false;

            List<GridRecipe> grid = api.World.GridRecipes;
            if (grid == null || grid.Count == 0) return false;

            gridByOutput = new Dictionary<CollectibleObject, List<GridRecipe>>(ReferenceEqualityComparer.Instance);
            clayByOutput = new Dictionary<CollectibleObject, List<ClayFormingRecipe>>(ReferenceEqualityComparer.Instance);
            transformsByOutput = new Dictionary<CollectibleObject, List<Transform>>(ReferenceEqualityComparer.Instance);

            foreach (GridRecipe recipe in grid)
            {
                CollectibleObject made = recipe?.Output?.ResolvedItemStack?.Collectible;
                if (made != null) Add(gridByOutput, made, recipe);
            }

            List<ClayFormingRecipe> clay = api.ModLoader.GetModSystem<RecipeRegistrySystem>()?.ClayFormingRecipes;
            if (clay != null)
            {
                foreach (ClayFormingRecipe recipe in clay)
                {
                    CollectibleObject made = recipe?.Output?.ResolvedItemstack?.Collectible;
                    if (made != null) Add(clayByOutput, made, recipe);
                }
            }

            foreach (CollectibleObject obj in api.World.Collectibles)
            {
                if (obj?.Code == null || obj.IsMissing) continue;

                // Firing, smelting and baking in a firepit.
                CombustibleProperties cp = obj.CombustibleProps;
                ItemStack smelted = cp?.SmeltedStack?.ResolvedItemstack;
                if (smelted?.Collectible != null && cp.SmeltedRatio > 0)
                {
                    Add(transformsByOutput, smelted.Collectible, new Transform
                    {
                        Input = obj,
                        InputsPerOutput = cp.SmeltedRatio / (float)Math.Max(1, smelted.StackSize),
                        KilnFired = cp.SmeltingType == EnumSmeltType.Fire,
                    });
                }

                // A quern.
                ItemStack ground = obj.GrindingProps?.GroundStack?.ResolvedItemstack;
                if (ground?.Collectible != null)
                {
                    Add(transformsByOutput, ground.Collectible, new Transform
                    {
                        Input = obj,
                        InputsPerOutput = 1f / Math.Max(1, ground.StackSize),
                    });
                }

                // An oven: dough to part baked to bread, one for one.
                string baked = obj.Attributes?["bakingProperties"]?["resultCode"]?.AsString();
                if (!string.IsNullOrEmpty(baked))
                {
                    var loc = AssetLocation.Create(baked, obj.Code.Domain);
                    CollectibleObject result = (CollectibleObject)api.World.GetItem(loc) ?? api.World.GetBlock(loc);
                    if (result?.Code != null && !(result is Block b && b.BlockId == 0) && !ReferenceEquals(result, obj))
                    {
                        Add(transformsByOutput, result, new Transform { Input = obj, InputsPerOutput = 1f });
                    }
                }
            }

            recipesIndexed = true;
            api.Logger.Notification("[F&F] Recipe costs indexed: {0} grid, {1} clay forming, {2} other outputs.",
                gridByOutput.Count, clayByOutput.Count, transformsByOutput.Count);
            return true;
        }

        private static void Add<T>(Dictionary<CollectibleObject, List<T>> index, CollectibleObject key, T value)
        {
            if (!index.TryGetValue(key, out List<T> list)) index[key] = list = new List<T>();
            list.Add(value);
        }

        /// <summary>
        /// Every real item or block an ingredient accepts.
        ///
        /// An exact ingredient is its one resolved stack. A wildcard or a tag used to be
        /// priced at nothing because it has no resolved stack, which made linen, planks and
        /// cob look almost free; the game's own matching is asked of every candidate here.
        /// </summary>
        private List<CollectibleObject> Candidates(CraftingRecipeIngredient ing)
        {
            if (ing.MatchingType == EnumRecipeMatchType.Exact)
            {
                CollectibleObject one = ing.ResolvedItemStack?.Collectible;
                return one == null ? new List<CollectibleObject>() : new List<CollectibleObject> { one };
            }

            string key = ing.Type + "|" + ing.MatchingType + "|" + ing.Code
                       + "|" + (ing.AllowedVariants == null ? "" : string.Join(",", ing.AllowedVariants))
                       + "|" + (ing.SkipVariants == null ? "" : string.Join(",", ing.SkipVariants))
                       + "|" + ing.Tags;
            if (matchCache.TryGetValue(key, out List<CollectibleObject> cached)) return cached;

            // A cheap first cut on the plain part of the code before the game's matcher.
            string prefix = "";
            string domain = null;
            bool plain = ing.MatchingType == EnumRecipeMatchType.Wildcard
                      || ing.MatchingType == EnumRecipeMatchType.NamedWildcard;
            if (plain && ing.Code != null)
            {
                string path = ing.Code.Path ?? "";
                int stop = path.IndexOfAny(new[] { '*', '{', '@' });
                prefix = stop < 0 ? path : path.Substring(0, stop);
                if (ing.Code.Domain != null && ing.Code.Domain.IndexOf('*') < 0) domain = ing.Code.Domain;
            }

            var found = new List<CollectibleObject>();
            foreach (CollectibleObject obj in api.World.Collectibles)
            {
                if (obj?.Code == null || obj.IsMissing) continue;
                if (obj.ItemClass != ing.Type) continue;
                if (obj is Block b && b.BlockId == 0) continue;
                if (prefix.Length > 0 && !obj.Code.Path.StartsWith(prefix, StringComparison.Ordinal)) continue;
                if (domain != null && obj.Code.Domain != domain) continue;

                bool ok;
                try { ok = ing.SatisfiesAsIngredient(new ItemStack(obj), false); }
                catch { ok = false; }
                if (ok) found.Add(obj);
            }

            matchCache[key] = found;
            return found;
        }

        /// <summary>The table's weight for one of these, or null if no pool takes it.</summary>
        private float? WeightOf(CollectibleObject obj)
        {
            var stack = new ItemStack(obj);
            EnumVillageResource? pool = Classify(stack);
            if (pool == null) return null;
            return UnitValue(stack, pool.Value);
        }

        private CollectibleObject Resolve(string type, string code)
        {
            if (string.IsNullOrEmpty(code)) return null;
            var loc = new AssetLocation(code);
            if (string.Equals(type, "block", StringComparison.OrdinalIgnoreCase))
            {
                Block b = api.World.GetBlock(loc);
                return b == null || b.BlockId == 0 ? null : b;
            }
            return api.World.GetItem(loc);
        }

        private static float? Min(float? a, float? b)
        {
            if (a == null) return b;
            if (b == null) return a;
            return Math.Min(a.Value, b.Value);
        }
    }
}

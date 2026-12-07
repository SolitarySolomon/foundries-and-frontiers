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
    /// **A route** is one way the game knows to make a thing: a grid recipe, a clay
    /// forming recipe, a firing or smelt (with a pit kiln's fuel, shared over the kiln's
    /// load, for anything fired in one), a quern grinding, or a baking step. The cost of
    /// a thing is its cheapest route.
    ///
    /// **Two ways to price the inputs**, because the two directions of the crate need
    /// different guarantees:
    /// <list type="bullet">
    /// <item><b>Honest cost</b> (<see cref="CostToMake"/>). Each input is priced at the
    /// higher of its weight and its own honest cost, all the way down. This is what it
    /// takes to make the thing from raw goods, and a weight typed too low on some step
    /// in the middle (flax twine at 0.5 when it is four fibres) cannot make the end
    /// product look cheap. Withdrawals and building costs use this.</item>
    /// <item><b>Least cost</b>. Each input at the lower of its weight and its own least
    /// cost: the cheapest the thing could possibly be put together. Deposits are capped
    /// at this, so taking the inputs out, crafting, and handing the result back can
    /// never make value.</item>
    /// </list>
    ///
    /// **Strict on purpose.** An ingredient nothing can price (mortar, a portion of
    /// water, flint powder) makes that route unpriceable rather than free, because a
    /// route that leaves out one of its inputs reads cheaper than it is. Tools, things
    /// handed back after crafting, and liquids are not ingredients that are used up.
    ///
    /// **Recycling routes do not count.** A planks block saws back into four planks,
    /// and the planks block is typed at 1 wood, so pricing a plank through it would say
    /// a plank costs a quarter and undo the whole point. An input is left out of a route
    /// when it can only be priced by going back through the very thing being made.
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
    /// storage's capacity (1, 2, 4, 12 or the stacking capacity, capped by MaxFireable;
    /// BlockEntityGroundStorage.Capacity and OnTryCreateKiln), and burns the stage
    /// materials named in the pitkiln block's attributes.</item>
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

        /// <summary>How an input is priced inside a route. See the class summary.</summary>
        private enum Pricing { Least = 0, Honest = 1 }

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

        /// <summary>Settled answers per pricing. Null is an answer: nothing can price it.</summary>
        private readonly Dictionary<CollectibleObject, float?>[] madeCost =
        {
            new Dictionary<CollectibleObject, float?>(ReferenceEqualityComparer.Instance),
            new Dictionary<CollectibleObject, float?>(ReferenceEqualityComparer.Instance),
        };

        /// <summary>What is being priced right now, so a loop in the recipes ends.</summary>
        private readonly HashSet<CollectibleObject> making =
            new HashSet<CollectibleObject>(ReferenceEqualityComparer.Instance);

        private readonly Dictionary<string, List<CollectibleObject>> matchCache =
            new Dictionary<string, List<CollectibleObject>>(StringComparer.Ordinal);

        /// <summary>Marks a route that leaned on a recycled input's weight. Never a real collectible.</summary>
        private static readonly CollectibleObject RecycledInput = new Item();

        private static HashSet<CollectibleObject> NewSet() =>
            new HashSet<CollectibleObject>(ReferenceEqualityComparer.Instance);

        // --- the questions callers ask ------------------------------------------------

        /// <summary>
        /// What it honestly takes to make one of these from raw goods, in pool value, by
        /// the cheapest route the game knows. Null when no route can be priced, which is
        /// most raw goods.
        /// </summary>
        public float? CostToMake(CollectibleObject obj) => Settled(obj, Pricing.Honest);

        /// <summary>The least one of these could be put together for. See the class summary.</summary>
        private float? LeastCostToMake(CollectibleObject obj) => Settled(obj, Pricing.Least);

        /// <summary>
        /// What one item costs to take out of a village: the higher of its weight and its
        /// honest cost to make. Never less than the inputs, so the crate cannot do a free
        /// crafting step, and never less than the weight, so a recipe read wrongly cannot
        /// make a thing cheaper than the table says it is.
        /// </summary>
        public float WithdrawPrice(ItemStack stack, EnumVillageResource pool)
        {
            float w = UnitValue(stack, pool);
            float? made = CostToMake(stack?.Collectible);
            return Finite(made is float m && m > w ? m : w);
        }

        /// <summary>
        /// What one item is worth when it is handed in: the lower of its weight and the
        /// least it could be made for. Never more than its inputs, so taking the inputs
        /// out, crafting, and handing the result back cannot make value.
        /// </summary>
        public float DepositPrice(ItemStack stack, EnumVillageResource pool)
        {
            float w = UnitValue(stack, pool);
            float? made = LeastCostToMake(stack?.Collectible);
            return Finite(made is float m && m < w ? m : w);
        }

        /// <summary>A price that cannot poison the ledger: NaN, infinite or negative reads as zero.</summary>
        private static float Finite(float x) => float.IsFinite(x) && x > 0 ? x : 0;

        /// <summary>
        /// The cheapest real thing that satisfies this ingredient, priced at the higher of
        /// its weight and its honest cost to make. For the block pricer, which reads one
        /// recipe level itself and needs wildcards and tags resolved to something real
        /// rather than skipped as free.
        /// </summary>
        public bool CheapestMatch(CraftingRecipeIngredient ing, out CollectibleObject best, out float value)
        {
            best = null;
            value = 0;
            if (ing == null || !EnsureRecipeIndex()) return false;

            float? bestValue = null;
            foreach (CollectibleObject c in Candidates(ing))
            {
                // A thing valued as made is worth its cost, and its typed weight is only the
                // fallback for when no recipe prices it.
                float? v = IsValuedAsMade(c)
                    ? CostToMake(c) ?? WeightOf(c)
                    : Max(WeightOf(c), CostToMake(c));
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

        /// <summary>The grid recipes that make exactly this thing.</summary>
        public IReadOnlyList<GridRecipe> GridRecipesMaking(CollectibleObject obj)
        {
            if (obj == null || !EnsureRecipeIndex()) return Array.Empty<GridRecipe>();
            return gridByOutput.TryGetValue(obj, out List<GridRecipe> list) ? list : Array.Empty<GridRecipe>();
        }

        private float? Settled(CollectibleObject obj, Pricing mode)
        {
            if (obj?.Code == null || !EnsureRecipeIndex()) return null;
            Dictionary<CollectibleObject, float?> memo = madeCost[(int)mode];
            if (memo.TryGetValue(obj, out float? known)) return known;

            float? cost = Make(obj, mode, 0, NewSet());

            // Settled at the top whatever the recursion leaned on, because nothing above
            // it was in progress. Deeper answers that leaned on an ancestor are not kept.
            memo[obj] = cost;
            return cost;
        }

        // --- the recursion ------------------------------------------------------------

        /// <summary>Everything each thing can be made from, through any route at any depth.</summary>
        private readonly Dictionary<CollectibleObject, HashSet<CollectibleObject>> madeFrom =
            new Dictionary<CollectibleObject, HashSet<CollectibleObject>>(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// Whether a settled price for this thing might not hold for the recursion running now,
        /// because something it can be made from is still being priced further up.
        ///
        /// A settled price is the cheapest route with nothing excluded. Inside a recursion the
        /// thing in progress is excluded, so a route through it is not open, and reusing the
        /// settled price walks through it anyway. That made prices depend on the order they
        /// were asked in: priced first, dry grass has no recipe price and a hay bed costs 12;
        /// priced after the bed, dry grass costs the bed over the 18 grass pulling it apart
        /// gives, the bale four of them make costs 5.33, and the same bed 16. A thing that
        /// cannot be made from anything in progress has no such route, and its settled price
        /// is the answer.
        /// </summary>
        private bool MayNeedInProgress(CollectibleObject obj)
            => making.Count > 0 && MadeFrom(obj).Overlaps(making);

        private HashSet<CollectibleObject> MadeFrom(CollectibleObject obj)
        {
            if (madeFrom.TryGetValue(obj, out HashSet<CollectibleObject> known)) return known;

            HashSet<CollectibleObject> all = NewSet();
            var todo = new Stack<CollectibleObject>();
            todo.Push(obj);
            while (todo.Count > 0)
            {
                CollectibleObject o = todo.Pop();
                if (!ReferenceEquals(o, obj) && madeFrom.TryGetValue(o, out HashSet<CollectibleObject> done))
                {
                    all.UnionWith(done);
                    continue;
                }
                foreach (CollectibleObject input in DirectInputs(o))
                {
                    if (all.Add(input)) todo.Push(input);
                }
            }
            madeFrom[obj] = all;
            return all;
        }

        /// <summary>What any one route to this thing takes in, one level down, fuel included.</summary>
        private IEnumerable<CollectibleObject> DirectInputs(CollectibleObject obj)
        {
            if (gridByOutput.TryGetValue(obj, out List<GridRecipe> grids))
            {
                foreach (GridRecipe recipe in grids)
                {
                    if (recipe?.ResolvedIngredients == null) continue;
                    foreach (CraftingRecipeIngredient ing in recipe.ResolvedIngredients)
                    {
                        if (ing == null || ing.IsTool || !ing.Consume || ing.ReturnedStack != null) continue;
                        foreach (CollectibleObject c in Candidates(ing)) yield return c;
                    }
                }
            }

            if (clayByOutput.TryGetValue(obj, out List<ClayFormingRecipe> clays))
            {
                foreach (ClayFormingRecipe recipe in clays)
                {
                    if (recipe?.Ingredient == null) continue;
                    foreach (CollectibleObject c in Candidates(recipe.Ingredient)) yield return c;
                }
            }

            if (transformsByOutput.TryGetValue(obj, out List<Transform> transforms))
            {
                foreach (Transform t in transforms)
                {
                    if (t.Input == null) continue;
                    yield return t.Input;
                    if (!t.KilnFired || !TryKilnStages(t.Input, out JArray stages, out JObject mats)) continue;
                    foreach (JToken stage in stages)
                    {
                        if (mats[stage?.ToString() ?? ""] is not JArray options) continue;
                        foreach (JToken opt in options)
                        {
                            CollectibleObject fuel = Resolve(opt?["type"]?.ToString(), opt?["code"]?.ToString());
                            if (fuel != null) yield return fuel;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// The cheapest route to one of these. <paramref name="leaned"/> collects anything
        /// in progress further up that this answer depended on through a loop or the depth
        /// limit; an answer that leaned on nothing is a fact and is kept.
        /// </summary>
        private float? Make(CollectibleObject obj, Pricing mode, int depth, HashSet<CollectibleObject> leaned)
        {
            Dictionary<CollectibleObject, float?> memo = madeCost[(int)mode];
            if (memo.TryGetValue(obj, out float? known) && !MayNeedInProgress(obj)) return known;

            if (depth > RecipeDepthLimit || making.Contains(obj))
            {
                leaned.Add(obj);
                return null;
            }

            making.Add(obj);
            float? best = null, fallback = null;
            HashSet<CollectibleObject> mine = NewSet();

            // A route that priced an input only by its weight, where that input can only be
            // had by taking this thing apart, is a fallback (see Have).
            void Consider(float? cost, HashSet<CollectibleObject> routeLeaned)
            {
                bool recycled = routeLeaned.Remove(RecycledInput);
                mine.UnionWith(routeLeaned);
                if (cost is not float c || c < 0 || !float.IsFinite(c)) return;
                if (recycled) { if (fallback == null || c < fallback) fallback = c; }
                else if (best == null || c < best) best = c;
            }

            try
            {
                if (gridByOutput.TryGetValue(obj, out List<GridRecipe> grids))
                {
                    foreach (GridRecipe recipe in grids)
                    {
                        HashSet<CollectibleObject> l = NewSet();
                        Consider(GridCost(recipe, obj, mode, depth, l), l);
                    }
                }

                if (clayByOutput.TryGetValue(obj, out List<ClayFormingRecipe> clays))
                {
                    foreach (ClayFormingRecipe recipe in clays)
                    {
                        HashSet<CollectibleObject> l = NewSet();
                        Consider(ClayCost(recipe, obj, mode, depth, l), l);
                    }
                }

                if (transformsByOutput.TryGetValue(obj, out List<Transform> transforms))
                {
                    foreach (Transform t in transforms)
                    {
                        HashSet<CollectibleObject> l = NewSet();
                        Consider(TransformCost(t, obj, mode, depth, l), l);
                    }
                }
            }
            finally
            {
                making.Remove(obj);
            }

            best ??= fallback;

            mine.Remove(obj);
            leaned.UnionWith(mine);
            if (mine.Count == 0) memo[obj] = best;
            return best;
        }

        /// <summary>
        /// One candidate input, priced by <paramref name="mode"/> from its weight and its
        /// own cost to make. Null, and nothing added to <paramref name="leaned"/>, when
        /// its only routes go back through <paramref name="forWhat"/>: that input is only
        /// reachable by recycling the thing being made.
        /// </summary>
        private float? Have(CollectibleObject c, CollectibleObject forWhat, Pricing mode, int depth, HashSet<CollectibleObject> leaned)
        {
            if (c?.Code == null || ReferenceEquals(c, forWhat)) return null;

            // Something further up that is still being priced is never priced at its own
            // weight. Falling back to the weight here let sawing a planks block back down
            // price a plank at the block's weight over four, which is the sixteen planks a
            // log this whole file exists to stop. The route is dropped, and the answer
            // above it is marked as having leaned on the ancestor so it is not memoised.
            if (making.Contains(c))
            {
                leaned.Add(c);
                return null;
            }

            HashSet<CollectibleObject> l = NewSet();
            float? r = Make(c, mode, depth + 1, l);
            // A route through forWhat came back null inside Make, because forWhat is in
            // progress, so r is already the cost by every other route. When there is no
            // other route, the input is only reachable by taking forWhat apart, and its
            // weight is a fallback, not a price: a route that leans on it is marked, and
            // Make uses it only when no unmarked route prices forWhat at all.
            //
            // Both halves matter. Used freely, a planks block's typed weight priced a plank
            // at a quarter of it by sawing the block back down, undercutting the log, which
            // is the sixteen planks a log this file exists to stop; the log route is
            // unmarked and wins. Refused outright, dry grass (weight 0.5, whose only recipe
            // is pulling a hay bale apart) could not price the bale it is baled into, so a
            // bale had no cost and every thatch roof fell through to the material floor.
            if (r == null && l.Contains(forWhat))
            {
                // Still report any other ancestor it leaned on, or forWhat could be memoised
                // with a route that was only missing because that ancestor was in progress.
                l.Remove(forWhat);
                leaned.UnionWith(l);
                float? fallback = WeightOf(c);
                if (fallback == null) return null;
                leaned.Add(RecycledInput);
                return fallback;
            }

            leaned.UnionWith(l);

            // A thing valued as made has no weight of its own to set against its route
            // cost. Its typed figure stands in only when no route prices it.
            float? w = IsValuedAsMade(c) && r != null ? null : WeightOf(c);
            return mode == Pricing.Honest ? Max(w, r) : Min(w, r);
        }

        /// <summary>The cheapest candidate for one ingredient, each divided by what it yields.</summary>
        private float? IngredientCost(CraftingRecipeIngredient ing, CollectibleObject forWhat, Pricing mode, int depth,
                                      HashSet<CollectibleObject> leaned, System.Func<CollectibleObject, float> yieldOf = null)
        {
            float? best = null;
            foreach (CollectibleObject c in Candidates(ing))
            {
                float? v = Have(c, forWhat, mode, depth, leaned);
                if (v is not float f) continue;
                float per = yieldOf == null ? f : f / Math.Max(1f, yieldOf(c));
                if (best == null || per < best) best = per;
            }
            return best;
        }

        private float? GridCost(GridRecipe recipe, CollectibleObject forWhat, Pricing mode, int depth, HashSet<CollectibleObject> leaned)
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
                    ? IngredientCost(ing, forWhat, mode, depth, leaned, NuggetsFrom)
                    : IngredientCost(ing, forWhat, mode, depth, leaned);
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

        private float? ClayCost(ClayFormingRecipe recipe, CollectibleObject forWhat, Pricing mode, int depth, HashSet<CollectibleObject> leaned)
        {
            ItemStack made = recipe?.Output?.ResolvedItemstack;
            CraftingRecipeIngredient ing = recipe?.Ingredient;
            bool[,,] voxels = recipe?.Voxels;
            if (made == null || ing == null || voxels == null) return null;

            int filled = 0;
            foreach (bool v in voxels) if (v) filled++;
            if (filled == 0) return null;

            int clay = Math.Max(1, (int)Math.Ceiling((filled - ClayFormFreeVoxels) / (double)ClayVoxelsPerItem));

            float? each = IngredientCost(ing, forWhat, mode, depth, leaned);
            if (each is not float e) return null;
            return e * clay / Math.Max(1, made.StackSize);
        }

        private float? TransformCost(Transform t, CollectibleObject forWhat, Pricing mode, int depth, HashSet<CollectibleObject> leaned)
        {
            float? input = Have(t.Input, forWhat, mode, depth, leaned);
            if (input is not float i) return null;

            float perInput = i;
            if (t.KilnFired)
            {
                float? fuel = KilnFuelPerItem(t.Input, forWhat, mode, depth, leaned);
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
        private float? KilnFuelPerItem(CollectibleObject input, CollectibleObject forWhat, Pricing mode, int depth,
                                       HashSet<CollectibleObject> leaned)
        {
            int load = KilnLoad(input);
            if (load <= 0) return null;

            if (!TryKilnStages(input, out JArray stages, out JObject mats)) return null;

            float total = 0;
            foreach (JToken stage in stages)
            {
                string matCode = stage?.ToString();
                if (string.IsNullOrEmpty(matCode) || mats[matCode] is not JArray options) return null;

                float? cheapest = null;
                foreach (JToken opt in options)
                {
                    CollectibleObject fuel = Resolve(opt?["type"]?.ToString(), opt?["code"]?.ToString());
                    float? v = Have(fuel, forWhat, mode, depth, leaned);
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

        /// <summary>
        /// The pit kiln's build stages for this item and the fuel options per stage, the same
        /// choice BlockPitkiln makes: the first model config whose key matches the item's code,
        /// in the order the file lists them.
        /// </summary>
        private bool TryKilnStages(CollectibleObject input, out JArray stages, out JObject mats)
        {
            stages = null;
            mats = null;
            if (!pitKilnLooked)
            {
                pitKilnLooked = true;
                pitKiln = api.World.GetBlock(new AssetLocation("game", "pitkiln"));
            }
            if (pitKiln?.Attributes == null) return false;

            if (pitKiln.Attributes["modelConfigs"]?.Token is not JObject configs) return false;
            mats = pitKiln.Attributes["buildMats"]?.Token as JObject;
            if (mats == null) return false;

            JToken config = null;
            foreach (JProperty p in configs.Properties())
            {
                if (WildcardUtil.Match(new AssetLocation(p.Name), input.Code)) { config = p.Value; break; }
            }
            stages = config?["buildMatCodes"] as JArray;
            return stages != null && stages.Count > 0;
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
                if (smelted?.Collectible != null && cp.SmeltedRatio > 0 && !ReferenceEquals(smelted.Collectible, obj))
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
                if (ground?.Collectible != null && !ReferenceEquals(ground.Collectible, obj))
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
            return TypedWeight(stack, pool.Value);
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

        private static float? Max(float? a, float? b)
        {
            if (a == null) return b;
            if (b == null) return a;
            return Math.Max(a.Value, b.Value);
        }

        // --- telling the log --------------------------------------------------------------

        /// <summary>
        /// Writes what every storehouse form costs to take out and is worth handed in,
        /// and the weights that disagree most with the game's recipes, so the numbers can
        /// be checked in a log rather than taken on trust. Server, once, after the
        /// recipes are loaded.
        /// </summary>
        public void ReportRecipePrices()
        {
            if (!EnsureRecipeIndex()) return;

            foreach (var kv in rules)
            {
                foreach (ResourceForm form in kv.Value.Forms)
                {
                    var loc = new AssetLocation(form.Code);
                    CollectibleObject obj = (CollectibleObject)api.World.GetItem(loc) ?? api.World.GetBlock(loc);
                    if (obj == null || obj is Block b && b.BlockId == 0) continue;
                    var stack = new ItemStack(obj);
                    float? made = CostToMake(obj);
                    api.Logger.Notification(
                        "[F&F] Storehouse {0} t{1}: takes {2:0.###} {3} to draw out, {4:0.###} handed in (weight {5:0.###}, cost to make {6}).",
                        form.Code, form.Tier, WithdrawPrice(stack, kv.Key), kv.Key.ToString().ToLowerInvariant(),
                        DepositPrice(stack, kv.Key), UnitValue(stack, kv.Key),
                        made is float m ? m.ToString("0.###") : "none");
                }
            }

            // The weights the game disagrees with by more than a fifth. Each one is a
            // number somebody typed that the recipes say is wrong; worth a look, not an
            // automatic fix, since some (a rock block at 1) are decisions.
            const int Shown = 30;
            var off = new List<(string code, float w, float made)>();
            foreach (CollectibleObject obj in api.World.Collectibles)
            {
                if (obj?.Code == null || obj.IsMissing || obj is Block bl && bl.BlockId == 0) continue;
                var stack = new ItemStack(obj);
                EnumVillageResource? pool = Classify(stack);
                if (pool == null) continue;
                float? made = CostToMake(obj);
                if (made is not float m || m <= 0) continue;
                // A thing valued as made has no typed weight to disagree.
                if (IsValuedAsMade(obj, pool.Value)) continue;
                float w = TypedWeight(stack, pool.Value);
                if (Math.Abs(m - w) > 0.2f * Math.Max(m, w)) off.Add((obj.Code.ToShortString(), w, m));
            }

            off.Sort((a, b) => Math.Abs(b.made - b.w).CompareTo(Math.Abs(a.made - a.w)));
            for (int i = 0; i < off.Count && i < Shown; i++)
            {
                api.Logger.Notification("[F&F] Weight disagrees with recipe: {0} weighs {1:0.###}, costs {2:0.###} to make.",
                    off[i].code, off[i].w, off[i].made);
            }
            if (off.Count > Shown) api.Logger.Notification("[F&F] ...and {0} more weights disagree with their recipes.", off.Count - Shown);
            if (off.Count == 0) api.Logger.Notification("[F&F] Every weighted item that has a recipe agrees with it.");
        }
    }
}

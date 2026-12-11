using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// One concrete thing a village can hand back out of a pool, and when it learns how.
    ///
    /// Pools are abstract value, but a village does not store "sixty wood", it stores
    /// logs and firewood and planks. This is the list of shapes that value can take, and
    /// the tier is what stops a founding hamlet with no saw producing finished planks.
    /// </summary>
    public class ResourceForm
    {
        [JsonProperty] public string Code;

        /// <summary>Earliest tier at which the village can make this.</summary>
        [JsonProperty] public int Tier;

        /// <summary>
        /// Whether this is what the village shows and hands over by default at its tier.
        /// The highest unlocked primary wins, so a village that learns to saw starts
        /// handing out planks where it used to hand out firewood.
        /// </summary>
        [JsonProperty] public bool Primary;
    }

    /// <summary>One pool's matching rules, loaded from config/resources.json.</summary>
    public class ResourceRule
    {
        /// <summary>
        /// An item counts toward this pool if its code contains any of these. Matching on
        /// fragments rather than exact codes means the table keeps working when the base
        /// game adds another kind of plank, and it costs nothing to extend for a mod.
        /// </summary>
        [JsonProperty] public string[] Match = Array.Empty<string>();

        /// <summary>Codes containing any of these never count toward this pool, whatever Match says.</summary>
        [JsonProperty] public string[] Exclude = Array.Empty<string>();

        /// <summary>
        /// Codes that are exactly one of these are excluded, matched whole rather than as
        /// a fragment.
        ///
        /// This exists because "rot" as a fragment also excludes car-rot, which is how a
        /// village came to refuse carrots. Anything short enough to hide inside a real
        /// word belongs here instead.
        /// </summary>
        [JsonProperty] public string[] ExcludeExact = Array.Empty<string>();

        /// <summary>
        /// How much one item is worth to the pool. A log is worth more than a stick, and
        /// without this a village could stockpile kindling and call it a timber yard.
        /// The longest matching fragment wins, so "plank" can override "log".
        /// </summary>
        [JsonProperty] public Dictionary<string, float> Weights = new Dictionary<string, float>();

        /// <summary>Worth per item when nothing in Weights matches.</summary>
        [JsonProperty] public float DefaultWeight = 1f;

        /// <summary>
        /// Codes containing any of these are worth what they melt back down into, read
        /// from the game's own smelting properties rather than typed.
        ///
        /// For things that are made by smithing, which the recipe pricing cannot read, but
        /// that the game melts back into something with a weight: a copper plate melts into
        /// two copper ingots, twenty bits into one. One typed figure for every metal ("a
        /// plate is 4") was wrong for every metal but one, and a plate priced under two
        /// ingots dragged the ingot's own price down through the bits it chisels into.
        /// Only one step: what it melts into must have an ordinary weight in the same pool.
        /// </summary>
        [JsonProperty] public string[] ValueAsSmelted = Array.Empty<string>();

        /// <summary>
        /// Blocks whose code contains any of these are worth what they break into, read
        /// from the block's own drop table rather than typed.
        ///
        /// A granite rock block drops stone-granite at an average of 2.5 (rock.json), so it
        /// is worth two and a half loose stones, and a boulder five. Typing "a rock is 1"
        /// next to "a stone is 1" made a block worth less than what a pickaxe gets out of
        /// it. Only one step: what it drops must have an ordinary weight in the same pool,
        /// and a block that drops itself keeps its typed weight.
        /// </summary>
        [JsonProperty] public string[] ValueAsDrops = Array.Empty<string>();

        /// <summary>
        /// Codes containing any of these have no typed weight of their own: they are worth
        /// what the game says they cost to make, and only fall back to the typed weight
        /// when no recipe can price them.
        ///
        /// For things cut or crafted from something that already has a price. A stone
        /// brick is an eighth of a rock (one rock polishes into one block, chisels into two
        /// slabs, and each slab into four bricks), and a typed weight on it can only drift
        /// away from that. Typed at 1.5 it drew out at 1.5 and handed in at 0.125, a
        /// twelvefold spread between the two directions of the crate.
        /// </summary>
        [JsonProperty] public string[] ValueAsMade = Array.Empty<string>();

        /// <summary>Every shape this pool's value can take, and the tier that unlocks it.</summary>
        [JsonProperty] public ResourceForm[] Forms = Array.Empty<ResourceForm>();
    }

    /// <summary>
    /// Decides which pool an item belongs to, and what it is worth there.
    ///
    /// Kept as data rather than a switch statement because the alternative is a hundred
    /// hardcoded item codes that break whenever the game or another mod adds a food.
    /// </summary>
    public partial class ResourceTable : ModSystem
    {
        private readonly Dictionary<EnumVillageResource, ResourceRule> rules =
            new Dictionary<EnumVillageResource, ResourceRule>();

        /// <summary>
        /// When nothing in the table matches, anything edible still counts as food. The
        /// game already knows what is edible, so this catches every food the table has
        /// not been told about instead of silently dropping it.
        /// </summary>
        private bool foodFallbackFromNutrition = true;

        /// <summary>
        /// Both sides. The server needs it to value deposits, and the client needs it to
        /// know which slot will accept what, because a slot that refuses on the client
        /// never sends anything to the server to be judged.
        /// </summary>
        public override bool ShouldLoad(EnumAppSide side) => true;

        public override double ExecuteOrder() => 0.25;

        private ICoreAPI api;

        public override void AssetsFinalize(ICoreAPI api)
        {
            base.AssetsFinalize(api);
            this.api = api;
            if (api.Side == EnumAppSide.Server) { VillageLedger.FoodLife = PerishHoursOf; VillageLedger.IsMeat = IsCurableMeat; }

            IAsset asset = api.Assets.TryGet(
                new AssetLocation(FoundriesFrontiersMod.ModId, "config/resources.json"));

            if (asset == null)
            {
                api.Logger.Error("[F&F] config/resources.json missing. Deposits will not be classified.");
                return;
            }

            try
            {
                var loaded = JsonConvert.DeserializeObject<Dictionary<string, ResourceRule>>(asset.ToText())
                             ?? new Dictionary<string, ResourceRule>();
                foreach (var kv in loaded)
                {
                    EnumVillageResource? r = VillageResources.Parse(kv.Key);
                    if (r == null)
                    {
                        api.Logger.Warning("[F&F] resources.json has an unknown pool '{0}', ignoring it.", kv.Key);
                        continue;
                    }
                    if (kv.Value == null)
                    {
                        api.Logger.Warning("[F&F] resources.json gives pool '{0}' as null, ignoring it.", kv.Key);
                        continue;
                    }
                    rules[r.Value] = Normalise(kv.Value, kv.Key, api);
                }
                api.Logger.Notification("[F&F] Resource table loaded for {0} pool(s).", rules.Count);
                VerifyForms(api);
                if (api.Side == EnumAppSide.Server)
                {
                    // Diagnostic only. If it throws, the table is already loaded and must
                    // not be reported as having failed to parse.
                    try { ReportOverlaps(api); }
                    catch (Exception e) { api.Logger.Warning("[F&F] Pool overlap check failed: {0}", e.Message); }

                    // Recipes are not loaded yet at this point, so the price report waits
                    // until the world is running.
                    if (api is ICoreServerAPI sapi)
                    {
                        sapi.Event.ServerRunPhase(EnumServerRunPhase.RunGame, () =>
                        {
                            try { ReportRecipePrices(); }
                            catch (Exception e) { sapi.Logger.Warning("[F&F] Storehouse price report failed: {0}", e.Message); }
                        });
                    }
                }
            }
            catch (Exception e)
            {
                api.Logger.Error("[F&F] resources.json failed to parse: {0}", e.Message);
            }
        }

        /// <summary>
        /// Makes a rule safe to read without a null check anywhere else.
        ///
        /// Newtonsoft keeps a field initialiser for a missing key but not for an explicit
        /// null, so a pool written as <c>"exclude": null</c> arrives with a null array,
        /// and a <c>forms</c> list with a stray null in it arrives with a null entry.
        /// Every reader of these fields used to have to remember that, and the ones that
        /// forgot threw inside Classify, which has no try/catch and sits under every
        /// deposit and every block price. Cleaning once at load means none of them has to.
        ///
        /// Weight keys are lowercased here too, and an empty one is dropped: an empty key
        /// is contained in every code, so it would quietly replace the pool's default
        /// weight for anything no other key matched.
        /// </summary>
        private static ResourceRule Normalise(ResourceRule rule, string poolName, ICoreAPI api)
        {
            rule.Match = Clean(rule.Match);
            rule.Exclude = Clean(rule.Exclude);
            rule.ExcludeExact = Clean(rule.ExcludeExact);
            rule.ValueAsSmelted = Clean(rule.ValueAsSmelted);
            rule.ValueAsDrops = Clean(rule.ValueAsDrops);
            rule.ValueAsMade = Clean(rule.ValueAsMade);

            var weights = new Dictionary<string, float>();
            if (rule.Weights != null)
            {
                foreach (var kv in rule.Weights)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key))
                    {
                        api.Logger.Warning("[F&F] resources.json pool '{0}' has an empty weight key, ignoring it.", poolName);
                        continue;
                    }
                    if (!IsWeight(kv.Value))
                    {
                        api.Logger.Warning("[F&F] resources.json pool '{0}' weight '{1}' is {2}, which is not a value. Ignoring it.",
                            poolName, kv.Key, kv.Value);
                        continue;
                    }
                    weights[kv.Key.ToLowerInvariant()] = kv.Value;
                }
            }
            rule.Weights = weights;

            // A negative or NaN weight gives a negative or NaN value, which the ledger then
            // refuses to deposit, and the villager carrying it has already handed it over.
            if (!IsWeight(rule.DefaultWeight))
            {
                api.Logger.Warning("[F&F] resources.json pool '{0}' has defaultWeight {1}, which is not a value. Using 1.",
                    poolName, rule.DefaultWeight);
                rule.DefaultWeight = 1f;
            }

            var forms = new List<ResourceForm>();
            if (rule.Forms != null)
            {
                foreach (ResourceForm form in rule.Forms)
                {
                    if (form == null || string.IsNullOrWhiteSpace(form.Code))
                    {
                        api.Logger.Warning("[F&F] resources.json pool '{0}' has a form with no code, ignoring it.", poolName);
                        continue;
                    }
                    forms.Add(form);
                }
            }
            rule.Forms = forms.ToArray();
            return rule;
        }

        /// <summary>Zero or more and finite. Zero is allowed: it is a decision that a thing is worthless.</summary>
        private static bool IsWeight(float w) => w >= 0 && float.IsFinite(w);

        /// <summary>Drops null and empty entries and lowercases the rest.</summary>
        private static string[] Clean(string[] values)
        {
            if (values == null) return Array.Empty<string>();
            var kept = new List<string>(values.Length);
            foreach (string v in values)
            {
                if (!string.IsNullOrWhiteSpace(v)) kept.Add(v.ToLowerInvariant());
            }
            return kept.ToArray();
        }

        /// <summary>
        /// Checks every form code actually resolves to something in the game.
        ///
        /// A form code with a typo in it does not fail loudly. It produces a storehouse
        /// row that is simply empty, which looks exactly like a village that has none of
        /// that resource, and the only way to tell the difference is to already suspect
        /// the config. Checking once at load turns a silent mystery into a log line.
        /// </summary>
        private void VerifyForms(ICoreAPI api)
        {
            int bad = 0;
            foreach (var kv in rules)
            {
                if (kv.Value.Forms == null) continue;
                foreach (ResourceForm form in kv.Value.Forms)
                {
                    if (form?.Code == null) continue;
                    var loc = new AssetLocation(form.Code);
                    if (api.World.GetItem(loc) != null) continue;
                    if (api.World.GetBlock(loc) != null) continue;

                    bad++;
                    api.Logger.Warning(
                        "[F&F] {0} lists a form '{1}' that is not a real item or block. "
                        + "That row will look empty in the storehouse.",
                        kv.Key.ToString().ToLowerInvariant(), form.Code);
                }
            }
            if (bad == 0) api.Logger.Notification("[F&F] All resource forms resolve.");
        }

        /// <summary>
        /// Logs every item or block in the game that more than one pool would claim.
        ///
        /// Classify takes the first pool that matches, in enum order, and the weights
        /// table only arbitrates inside one pool. So when two pools both match, the
        /// earlier one wins silently and at its own weight. That is how every crock in
        /// the game became stone: "crock-burned" contains "rock-", and stone comes before
        /// clay. The two fragments do not look related in the config, which is why it
        /// was missed, and why this is checked against the real item list rather than
        /// left to whoever edits the file next. Server only, so it is logged once.
        /// </summary>
        private void ReportOverlaps(ICoreAPI api)
        {
            if (api.World?.Collectibles == null) return;

            const int Shown = 20;
            int found = 0;
            var pools = new List<string>();
            foreach (CollectibleObject obj in api.World.Collectibles)
            {
                if (obj?.Code == null) continue;
                string code = obj.Code.ToShortString().ToLowerInvariant();

                pools.Clear();
                foreach (EnumVillageResource r in VillageResources.All)
                {
                    if (rules.TryGetValue(r, out ResourceRule rule) && Matches(rule, code))
                    {
                        pools.Add(r.ToString().ToLowerInvariant());
                    }
                }
                if (pools.Count < 2) continue;

                found++;
                if (found <= Shown)
                {
                    api.Logger.Warning(
                        "[F&F] '{0}' matches {1}. It is filed under {2}; add an exclude to the others if that is wrong.",
                        code, string.Join(" and ", pools), pools[0]);
                }
            }

            if (found > Shown)
            {
                api.Logger.Warning("[F&F] ...and {0} more codes match more than one pool.", found - Shown);
            }
            if (found == 0) api.Logger.Notification("[F&F] No item or block matches more than one resource pool.");
        }

        /// <summary>
        /// Which pool this stack belongs to, or null if the village has no use for it.
        /// Returning null is a real answer: a village does not want your rusty gears.
        /// </summary>
        public EnumVillageResource? Classify(ItemStack stack)
        {
            if (stack?.Collectible?.Code == null) return null;

            // A bowl of stew is food, not a clay bowl. The container is incidental and
            // matching on the code would call it pottery, so ask the game whether there
            // is a meal in it first. An empty bowl has no servings and falls through to
            // the fragment rules, where it correctly reads as clay.
            //
            // A meal with a poisonous ingredient in it is refused outright rather than
            // falling through, because the rules below would read the pot as clay and
            // the village would take a pot of death cap stew as pottery.
            if (ServingsIn(stack) > 0)
            {
                return MealIsPoisonous(stack) ? null : EnumVillageResource.Food;
            }

            string code = stack.Collectible.Code.ToShortString().ToLowerInvariant();
            bool poisonous = IsPoisonous(stack);

            foreach (EnumVillageResource r in VillageResources.All)
            {
                if (!rules.TryGetValue(r, out ResourceRule rule)) continue;
                if (r == EnumVillageResource.Food && poisonous) continue;
                if (Matches(rule, code)) return r;
            }

            // The fallback is for food the table has never heard of. It must not overrule
            // the table on food it has heard of and refused: every exclude entry is there
            // because the thing still looks like food, so it always carries nutrition, and
            // a fallback that only asks "is it edible" fired on exactly the items the food
            // rule had just turned away. Death caps came home as food income that way.
            if (foodFallbackFromNutrition
                && !poisonous
                && stack.Collectible.NutritionProps != null
                && !(rules.TryGetValue(EnumVillageResource.Food, out ResourceRule food) && IsExcluded(food, code)))
            {
                return EnumVillageResource.Food;
            }

            return null;
        }

        /// <summary>
        /// Whether the game says eating this hurts.
        ///
        /// The exclude list names the poisonous mushrooms the config author knew about.
        /// The game already knows all of them: a death cap carries a health of -50 in its
        /// own nutrition properties, and so does every poisonous thing another mod adds.
        /// Reading it catches the ones nobody listed, bitter bolete among them.
        /// </summary>
        private bool IsPoisonous(ItemStack stack)
        {
            FoodNutritionProperties props;
            try
            {
                props = stack.Collectible.GetNutritionProperties(api?.World, stack, null);
            }
            catch
            {
                props = stack.Collectible.NutritionProps;
            }
            return props != null && props.Health < 0;
        }

        /// <summary>
        /// Whether any ingredient in a meal would hurt the eater.
        ///
        /// Asked through the game's own per-ingredient lookup, which is what it uses when
        /// someone eats the meal, so an ingredient poisonous only once cooked (or only
        /// raw) is judged the way the game judges it.
        /// </summary>
        private bool MealIsPoisonous(ItemStack stack)
        {
            if (stack.Collectible is not IBlockMealContainer meal) return false;
            try
            {
                ItemStack[] contents = meal.GetNonEmptyContents(api?.World, stack);
                if (contents == null) return false;
                foreach (ItemStack ingredient in contents)
                {
                    FoodNutritionProperties props =
                        BlockMeal.GetIngredientStackNutritionProperties(api?.World, ingredient, null);
                    if (props != null && props.Health < 0) return true;
                }
            }
            catch
            {
                // Could not see inside. Say so by refusing rather than by guessing that it
                // is safe: a refused meal stays in the player's hands, an accepted one is gone.
                return true;
            }
            return false;
        }

        /// <summary>
        /// How many portions of food are actually in this stack.
        ///
        /// Cooked meals live in a container and carry their remaining servings on the
        /// stack, so a pot holding four helpings of stew and one holding half a helping
        /// are the same item with the same stack size. Bowls, crocks, pots and pies all
        /// answer to the same interface, so one question covers every meal in the game.
        /// Returns 0 for anything that is not a meal, including an empty bowl.
        /// </summary>
        public float ServingsIn(ItemStack stack)
        {
            if (stack?.Collectible is not IBlockMealContainer meal) return 0;

            try
            {
                float servings = meal.GetQuantityServings(api?.World, stack);
                // Math.Max(0, NaN) is NaN, and NaN servings would value the stack at NaN.
                return float.IsFinite(servings) ? Math.Max(0, servings) : 0;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// What a whole stack is worth to its pool.
        ///
        /// Almost everything is worth its unit value times how many of it there are. A
        /// meal is worth its value per serving times how many servings are left, because
        /// a nearly empty pot and a full one are the same item and should not be worth
        /// the same to a hungry village.
        /// </summary>
        public float ValueOf(ItemStack stack) => ValueOf(stack, LifeLeft(stack));

        /// <summary>
        /// What a stack is worth with its freshness given rather than read off it, for the
        /// crate, which has to judge goods that merged into a shelf stack as a group.
        /// </summary>
        public float ValueOf(ItemStack stack, float lifeLeft)
        {
            if (stack == null) return 0;
            EnumVillageResource? r = Classify(stack);
            if (r == null) return 0;
            float life = float.IsFinite(lifeLeft) ? Math.Clamp(lifeLeft, 0f, 1f) : 0f;

            float servings = ServingsIn(stack);
            if (servings > 0) return MealServingValue * servings * stack.StackSize * life;

            // Capped at the least the game says it could be made for, so a weight typed
            // above its recipe cannot be farmed by crafting from goods drawn out of the
            // crate and handing the result back.
            return DepositPrice(stack, r.Value) * stack.StackSize * life;
        }

        private readonly Dictionary<string, (float, float)?> perishHours = new Dictionary<string, (float, float)?>();

        /// <summary>
        /// The game's meat curing recipe, read from its barrel recipes the first time it is
        /// asked (recipes load after assets): the raw meats it takes, salt per meat, the hours
        /// sealed, and the cured item. Null if the game has none (a mod removed it).
        /// </summary>
        public sealed class CuringRecipe
        {
            public HashSet<string> RawCodes = new HashSet<string>();
            public int SaltPerMeat;
            public double SealHours;
            public string CuredCode;
        }

        private CuringRecipe curing;
        private bool curingRead;

        public CuringRecipe Curing
        {
            get
            {
                if (curingRead || api?.World == null) return curing;
                // Asked before the recipes are in: answer nothing now and read them next time.
                var all = api.GetBarrelRecipes();
                if (all == null || all.Count == 0) return null;
                curingRead = true;
                try
                {
                    // The game registers one concrete recipe per meat (RecipeLoader expands the
                    // named ingredient), so each is one raw meat with salt to its own cured item.
                    var found = new CuringRecipe();
                    string firstCured = null;
                    foreach (BarrelRecipe r in api.GetBarrelRecipes())
                    {
                        string outPath = r?.Output?.Code?.Path;
                        if (r?.Ingredients == null || outPath == null || !outPath.EndsWith("-cured") || outPath.Contains("*")) continue;
                        int salt = 0;
                        string raw = null;
                        foreach (BarrelRecipeIngredient ing in r.Ingredients)
                        {
                            string p = ing?.Code?.Path;
                            if (p == null) continue;
                            if (p == "salt") salt = Math.Max(salt, ing.Quantity);
                            else if (p.EndsWith("-raw") && !p.Contains("*")) raw = p;
                        }
                        if (salt <= 0 || raw == null) continue;
                        if (api.World.GetItem(r.Output.Code) == null) continue;
                        found.RawCodes.Add(raw);
                        found.SaltPerMeat = Math.Max(found.SaltPerMeat, salt);
                        found.SealHours = Math.Max(found.SealHours, r.SealHours);
                        string cured = r.Output.Code.ToString();
                        firstCured ??= cured;
                        // Red meat's cured item stands for every lot: the ledger does not keep species.
                        if (raw == "redmeat-raw") found.CuredCode = cured;
                    }
                    found.CuredCode ??= firstCured;
                    if (found.RawCodes.Count > 0 && found.CuredCode != null) curing = found;
                }
                catch (Exception e) { api.Logger.Warning("[F&F] Could not read the game's meat curing recipe: {0}", e.Message); }
                if (curing == null) api.Logger.Warning("[F&F] The game has no meat curing barrel recipe that resolves; villages will smoke meat but never salt-cure it.");
                return curing;
            }
        }

        /// <summary>Whether an item code is a raw meat the game's curing recipe takes.</summary>
        public bool IsCurableMeat(string code)
        {
            if (string.IsNullOrEmpty(code)) return false;
            CuringRecipe c = Curing;
            if (c == null) return false;
            var loc = new AssetLocation(code);
            return loc.Domain == "game" && c.RawCodes.Contains(loc.Path);
        }

        /// <summary>
        /// The game's perish hours for an item code, for the ledger's food lots (E8): the
        /// average FreshHours and TransitionHours of its Perish transition, fresh -1 if it has
        /// none, null if the code is unknown or a meal (whose hours are its recipe's, and a
        /// bare pot has none). Cached by code.
        /// </summary>
        public (float fresh, float trans)? PerishHoursOf(string code)
        {
            if (string.IsNullOrEmpty(code) || api?.World == null) return null;
            if (perishHours.TryGetValue(code, out var known)) return known;
            (float, float)? result = null;
            try
            {
                var loc = new AssetLocation(code);
                CollectibleObject c = (CollectibleObject)api.World.GetItem(loc) ?? api.World.GetBlock(loc);
                if (c != null && c.Id != 0 && c is not IBlockMealContainer)
                {
                    TransitionableProperties[] props = c.GetTransitionableProperties(api.World, new ItemStack(c), null);
                    TransitionableProperties p = props == null ? null : Array.Find(props, x => x?.Type == EnumTransitionType.Perish);
                    if (p == null) result = (-1f, 0f);
                    else
                    {
                        float fresh = p.FreshHours?.avg ?? 36f, trans = p.TransitionHours?.avg ?? 12f;
                        result = float.IsFinite(fresh) && float.IsFinite(trans) ? (Math.Max(0f, fresh), Math.Max(0f, trans)) : null;
                    }
                }
            }
            catch (Exception) { result = null; }
            perishHours[code] = result;
            return result;
        }

        /// <summary>
        /// How much of a perishable thing's life is left, from 1 for fresh to 0 for rot.
        ///
        /// The ledger keeps food as a number that does not spoil, and what comes off the
        /// shelf is a new stack, so without this a loaf one hour from rotting went in at
        /// the price of a fresh one and came back out fresh: a crate that reset the clock
        /// on anything handed to it. Scaling the credit by the life left is the ledger's
        /// way of keeping the transition state: two half-gone loaves buy one fresh one.
        ///
        /// Read straight from the stack's saved transition state rather than through
        /// UpdateAndGetTransitionState, which would first age the stack by every hour since
        /// it was last updated, and a stack that has sat in an unloaded chunk was last
        /// updated days ago. A stack with no state yet has not started to age. Only perishing
        /// counts: drying and curing make a thing better, not worse.
        /// </summary>
        public float LifeLeft(ItemStack stack)
        {
            try
            {
                if (stack?.Collectible == null || api?.World == null) return 1f;
                if (stack.Attributes?["transitionstate"] is not ITreeAttribute state) return 1f;

                TransitionableProperties[] props =
                    stack.Collectible.GetTransitionableProperties(api.World, stack, null);
                if (props == null) return 1f;

                int k = Array.FindIndex(props, p => p?.Type == EnumTransitionType.Perish);
                if (k < 0) return 1f;

                float[] fresh = (state["freshHours"] as FloatArrayAttribute)?.value;
                float[] span = (state["transitionHours"] as FloatArrayAttribute)?.value;
                float[] done = (state["transitionedHours"] as FloatArrayAttribute)?.value;
                if (fresh == null || span == null || done == null) return 1f;
                if (k >= fresh.Length || k >= span.Length || k >= done.Length) return 1f;

                float total = fresh[k] + span[k];
                if (!(total > 0)) return 1f;
                float left = (total - done[k]) / total;
                return float.IsFinite(left) ? Math.Clamp(left, 0f, 1f) : 0f;
            }
            catch (Exception)
            {
                return 1f;
            }
        }

        /// <summary>
        /// What the empty container a meal arrived in is worth, and to which pool.
        ///
        /// A cooked meal is valued as food and then the shelves are rebuilt from the
        /// ledger, which throws the pot away. Crediting the container separately means a
        /// village that is handed a crock of stew keeps the clay as well as the stew,
        /// rather than a player losing a pot every time they donate dinner.
        /// </summary>
        public bool ContainerOf(ItemStack stack, out EnumVillageResource pool, out float value)
        {
            pool = default;
            value = 0;

            if (stack?.Collectible is not IBlockMealContainer) return false;
            if (ServingsIn(stack) <= 0) return false;
            if (stack.Collectible is not Block block) return false;

            // Ask what an empty one of these would be worth, which is the clay question
            // the fragment rules already answer correctly. The empty one is the block the
            // game itself swaps in when the last serving goes, not this block: a cooked
            // pot is "claypot-blue-cooked", and no clay fragment matches a cooked pot.
            Block emptyBlock = EmptiedBlockOf(block);
            if (emptyBlock == null) return false;

            var empty = new ItemStack(emptyBlock);
            EnumVillageResource? asContainer = ClassifyByCode(empty);
            if (asContainer == null) return false;

            pool = asContainer.Value;
            value = UnitValue(empty, pool) * stack.StackSize;
            return value > 0;
        }

        /// <summary>
        /// The block a meal container becomes once it is empty, as the game names it.
        ///
        /// Read in the order the game reads it: a cooking pot and a crock carry
        /// <c>emptiedBlockCode</c>, a bowl of food carries <c>eatenBlock</c>, and the
        /// cooked container's own fallback is the same block with type "fired". Only
        /// when none of those resolves is the block itself used, which is right for a
        /// crock: its contents live in attributes and the block never changes.
        /// </summary>
        private Block EmptiedBlockOf(Block block)
        {
            if (api?.World == null) return block;

            foreach (string key in new[] { "emptiedBlockCode", "eatenBlock" })
            {
                string named = block.Attributes?[key]?.AsString();
                if (string.IsNullOrEmpty(named)) continue;

                // No domain argument on purpose: BlockCookedContainer resolves this same
                // attribute with new AssetLocation(code), so an unprefixed code means the
                // game domain, and asking any other way would disagree with the block the
                // game actually swaps in.
                Block found = api.World.GetBlock(new AssetLocation(named));
                if (found != null && found.Id != 0) return found;
            }

            if (block.Variant != null && block.Variant.ContainsKey("type"))
            {
                Block fired = api.World.GetBlock(block.CodeWithVariant("type", "fired"));
                if (fired != null && fired.Id != 0) return fired;
            }

            return block;
        }

        /// <summary>
        /// Classification by the fragment rules alone, skipping the meal check.
        /// This is what an empty bowl reads as, which is pottery.
        /// </summary>
        private EnumVillageResource? ClassifyByCode(ItemStack stack)
        {
            if (stack?.Collectible?.Code == null) return null;
            string code = stack.Collectible.Code.ToShortString().ToLowerInvariant();

            foreach (EnumVillageResource r in VillageResources.All)
            {
                if (!rules.TryGetValue(r, out ResourceRule rule)) continue;
                if (Matches(rule, code)) return r;
            }
            return null;
        }

        /// <summary>Food value of one serving of a cooked meal.</summary>
        public float MealServingValue => FFConfig.Current.Village.MealServingValue;

        /// <summary>
        /// What one item of this stack is worth to the given pool.
        ///
        /// For a code the pool values as made, that is its honest cost to make, which only
        /// the server can work out (the client has no recipe index). The client falls back
        /// to the typed weight, which is a display figure there and never moves the ledger.
        /// </summary>
        public float UnitValue(ItemStack stack, EnumVillageResource r)
        {
            if (stack?.Collectible != null && IsValuedAsMade(stack.Collectible, r)
                && CostToMake(stack.Collectible) is float made && made > 0 && float.IsFinite(made))
            {
                return made;
            }
            return TypedWeight(stack, r);
        }

        /// <summary>
        /// Whether this pool values the thing by what it costs to make rather than by a
        /// typed weight. Answered from the code alone, so it is cached per collectible and
        /// pool: each pool has its own list.
        /// </summary>
        private bool IsValuedAsMade(CollectibleObject obj, EnumVillageResource r)
        {
            if (obj?.Code == null || !rules.TryGetValue(r, out ResourceRule rule) || rule.ValueAsMade.Length == 0) return false;
            if (madeByCode.TryGetValue((obj, r), out bool known)) return known;
            bool made = ContainsAny(obj.Code.ToShortString().ToLowerInvariant(), rule.ValueAsMade);
            madeByCode[(obj, r)] = made;
            return made;
        }

        /// <summary>The same question for whichever pool takes the thing, if any.</summary>
        private bool IsValuedAsMade(CollectibleObject obj)
        {
            if (obj?.Code == null) return false;
            EnumVillageResource? pool = Classify(new ItemStack(obj));
            return pool != null && IsValuedAsMade(obj, pool.Value);
        }

        private readonly Dictionary<(CollectibleObject, EnumVillageResource), bool> madeByCode =
            new Dictionary<(CollectibleObject, EnumVillageResource), bool>(new MadeKeyComparer());

        private sealed class MadeKeyComparer : IEqualityComparer<(CollectibleObject, EnumVillageResource)>
        {
            public bool Equals((CollectibleObject, EnumVillageResource) a, (CollectibleObject, EnumVillageResource) b)
                => ReferenceEquals(a.Item1, b.Item1) && a.Item2 == b.Item2;
            public int GetHashCode((CollectibleObject, EnumVillageResource) k)
                => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(k.Item1) * 31 + (int)k.Item2;
        }

        /// <summary>
        /// The typed side of a thing's worth: its weight, or what it melts into, or what it
        /// breaks into. Never asks the recipes, so the recipe pricing can lean on it from
        /// inside its own recursion without starting a second one.
        /// </summary>
        private float TypedWeight(ItemStack stack, EnumVillageResource r)
        {
            if (!rules.TryGetValue(r, out ResourceRule rule)) return 1f;
            if (stack?.Collectible?.Code == null) return rule.DefaultWeight;

            string code = stack.Collectible.Code.ToShortString().ToLowerInvariant();

            if (rule.ValueAsSmelted.Length > 0 && ContainsAny(code, rule.ValueAsSmelted)
                && SmeltedValue(stack, r, out float smelted))
            {
                return smelted;
            }

            if (rule.ValueAsDrops.Length > 0 && ContainsAny(code, rule.ValueAsDrops)
                && DropsValue(stack, r, rule, out float dropped))
            {
                return dropped;
            }

            // Longest fragment wins, so a specific rule beats a general one no matter
            // what order the config happens to list them in.
            float best = rule.DefaultWeight;
            int bestLen = -1;
            foreach (var kv in rule.Weights)
            {
                if (kv.Key.Length > bestLen && Subject(code, kv.Key).Contains(kv.Key.ToLowerInvariant()))
                {
                    best = kv.Value;
                    bestLen = kv.Key.Length;
                }
            }
            return best;
        }

        private static bool ContainsAny(string code, string[] fragments)
        {
            foreach (string f in fragments)
            {
                if (Subject(code, f).Contains(f)) return true;
            }
            return false;
        }

        /// <summary>
        /// One of this stack's items, valued as what the game melts it into. False when it
        /// does not melt into anything, or into something that is not an ordinary weighted
        /// member of the same pool, in which case the typed weights decide.
        /// </summary>
        private bool SmeltedValue(ItemStack stack, EnumVillageResource r, out float value)
        {
            value = 0;
            CombustibleProperties cp = stack.Collectible.CombustibleProps;
            ItemStack into = cp?.SmeltedStack?.ResolvedItemstack;
            if (into?.Collectible?.Code == null || cp.SmeltedRatio <= 0) return false;
            if (ReferenceEquals(into.Collectible, stack.Collectible)) return false;

            // One step only, so this can never chase its own tail.
            string intoCode = into.Collectible.Code.ToShortString().ToLowerInvariant();
            if (!rules.TryGetValue(r, out ResourceRule rule) || ContainsAny(intoCode, rule.ValueAsSmelted)) return false;
            if (ClassifyByCode(into) != r) return false;

            value = TypedWeight(new ItemStack(into.Collectible), r) * Math.Max(1, into.StackSize) / cp.SmeltedRatio;
            return IsWeight(value);
        }

        /// <summary>
        /// One of this block, valued as the average of what it drops in this pool. False
        /// when it is not a block, drops nothing this pool takes, or drops itself.
        ///
        /// The count is what the engine hands out on average: BlockDropItemStack rounds
        /// NatFloat.nextFloat with GameMath.RoundRandom, whose expectation is the float
        /// itself, and nextFloat's expectation is offset plus avg for every symmetric
        /// distribution. The three inverse-exponential shapes add var times the mean of a
        /// product of two, three or four uniforms (a quarter, an eighth, a sixteenth).
        /// </summary>
        private bool DropsValue(ItemStack stack, EnumVillageResource r, ResourceRule rule, out float value)
        {
            value = 0;
            if (stack.Collectible is not Block block || block.Drops == null || block.Drops.Length == 0) return false;

            bool any = false;
            foreach (BlockDropItemStack drop in block.Drops)
            {
                ItemStack s = drop?.ResolvedItemstack;
                if (s?.Collectible?.Code == null) continue;

                // A block that drops itself is worth its own weight, not a loop.
                if (ReferenceEquals(s.Collectible, block)) return false;

                // One step: a drop that is itself valued by its drops is skipped.
                string dropCode = s.Collectible.Code.ToShortString().ToLowerInvariant();
                if (ContainsAny(dropCode, rule.ValueAsDrops)) continue;

                // A gem in a rock is not stone. What this pool does not take adds nothing here.
                if (ClassifyByCode(s) != r) continue;

                float count = ExpectedCount(drop.Quantity);
                if (!(count > 0) || !float.IsFinite(count)) continue;

                value += count * TypedWeight(new ItemStack(s.Collectible), r);
                any = true;
            }
            return any && IsWeight(value) && value > 0;
        }

        private static float ExpectedCount(NatFloat q)
        {
            if (q == null) return 1f;
            float extra = q.dist switch
            {
                EnumDistribution.INVEXP => q.var / 4f,
                EnumDistribution.STRONGINVEXP => q.var / 8f,
                EnumDistribution.STRONGERINVEXP => q.var / 16f,
                _ => 0f,
            };
            return q.offset + q.avg + extra;
        }

        /// <summary>
        /// What a village of this tier hands out of this pool.
        ///
        /// The highest unlocked primary form, so the same request gives you firewood from
        /// a hamlet and planks from a place with a sawmill. That is the whole point of
        /// the storehouse working as a converter: you bring a village raw material and
        /// take back whatever it has learned to make, and what it has learned is a
        /// readable measure of how far it has come. It charges what the game says the
        /// shape takes to make, through WithdrawPrice, so the conversion is never free.
        /// </summary>
        public string PrimaryFormFor(EnumVillageResource r, int tier)
        {
            if (!rules.TryGetValue(r, out ResourceRule rule) || rule.Forms == null) return null;

            string best = null;
            int bestTier = -1;
            foreach (ResourceForm form in rule.Forms)
            {
                if (!form.Primary || form.Tier > tier || form.Tier <= bestTier) continue;
                bestTier = form.Tier;
                best = form.Code;
            }
            return best;
        }

        /// <summary>Everything a village of this tier could hand out of this pool.</summary>
        public List<ResourceForm> UnlockedForms(EnumVillageResource r, int tier)
        {
            var found = new List<ResourceForm>();
            if (!rules.TryGetValue(r, out ResourceRule rule) || rule.Forms == null) return found;

            foreach (ResourceForm form in rule.Forms)
            {
                if (form.Tier <= tier) found.Add(form);
            }
            return found;
        }

        /// <summary>Whether a village of this tier knows how to make this item at all.</summary>
        public bool IsUnlocked(EnumVillageResource r, string code, int tier)
        {
            if (!rules.TryGetValue(r, out ResourceRule rule) || rule.Forms == null) return false;
            foreach (ResourceForm form in rule.Forms)
            {
                if (form.Tier <= tier && string.Equals(form.Code, code, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// Whether this pool's rules turn the code away, whatever its match list says.
        /// Separate from Matches because the nutrition fallback needs the refusal on its
        /// own: an excluded code is a decision, not an absence of one.
        /// </summary>
        private static bool IsExcluded(ResourceRule rule, string code)
        {
            foreach (string exact in rule.ExcludeExact)
            {
                if (string.Equals(exact, Subject(code, exact), StringComparison.OrdinalIgnoreCase)) return true;
            }

            foreach (string bad in rule.Exclude)
            {
                if (Subject(code, bad).Contains(bad)) return true;
            }
            return false;
        }

        /// <summary>
        /// The part of a short code a config entry is compared against: the path alone,
        /// unless the entry itself names a domain.
        ///
        /// A short code keeps the domain for anything outside "game", so matching
        /// fragments against all of it matched them against the mod's own id: a mod
        /// called "sailboats" had every item it adds filed as cloth through "sail", and
        /// one with "jam" or "sand" in its id went wholesale into food or earth. Vanilla
        /// short codes carry no domain, so for them this is the same string as before.
        /// </summary>
        private static string Subject(string code, string entry)
        {
            if (entry != null && entry.IndexOf(':') >= 0) return code;
            int colon = code.IndexOf(':');
            return colon < 0 ? code : code.Substring(colon + 1);
        }

        /// <summary>Rules are normalised at load, so every array here is non-null and lowercased.</summary>
        private static bool Matches(ResourceRule rule, string code)
        {
            if (IsExcluded(rule, code)) return false;

            foreach (string frag in rule.Match)
            {
                if (Subject(code, frag).Contains(frag)) return true;
            }
            return false;
        }

        /// <summary>For /ff village table, so the classification is checkable in game.</summary>
        public string Describe()
        {
            var sb = new System.Text.StringBuilder();
            foreach (EnumVillageResource r in VillageResources.All)
            {
                if (!rules.TryGetValue(r, out ResourceRule rule))
                {
                    sb.AppendLine(r.ToString().ToLowerInvariant() + ": no rules loaded");
                    continue;
                }
                sb.AppendLine(r.ToString().ToLowerInvariant() + " (default weight "
                              + rule.DefaultWeight.ToString("0.##") + ")");
                if (rule.Forms != null && rule.Forms.Length > 0)
                {
                    var forms = new List<string>();
                    foreach (ResourceForm f in rule.Forms)
                    {
                        forms.Add(f.Code.Replace("game:", "") + " t" + f.Tier + (f.Primary ? "*" : ""));
                    }
                    sb.AppendLine("  hands out: " + string.Join(", ", forms) + "   (* = default at that tier)");
                }
                sb.AppendLine("  matches: " + string.Join(", ", rule.Match));
                if (rule.Exclude != null && rule.Exclude.Length > 0)
                    sb.AppendLine("  except:  " + string.Join(", ", rule.Exclude));
                if (rule.Weights != null && rule.Weights.Count > 0)
                {
                    var parts = new List<string>();
                    foreach (var kv in rule.Weights) parts.Add(kv.Key + " x" + kv.Value.ToString("0.##"));
                    sb.AppendLine("  weights: " + string.Join(", ", parts));
                }
            }
            return sb.ToString().TrimEnd();
        }
    }
}

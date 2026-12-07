using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace BlueprintForge
{
    /// <summary>
    /// An offline copy of the mod's BlockPricer chain, so a blueprint's cost can be read
    /// before anyone starts the game.
    ///
    ///   1. config/resources.json, through the same Classify rules as ResourceTable, at the
    ///      price the crate charges to draw one out (WithdrawPrice): the higher of the typed
    ///      weight and the honest cost to make, or the cost alone for a code the pool values
    ///      as made. A typed weight reads a block's drop table where the pool says so.
    ///   2. The game's grid recipe for the block (or a turned variant of it), consumed
    ///      ingredients only, each at the cheapest thing that satisfies it, divided by output
    ///      quantity, charged to the pool holding the bulk of it.
    ///   3. buildcosts.json byCode, longest fragment wins.
    ///   4. buildcosts.json byMaterial, from the blocktype's blockmaterial.
    ///
    /// **The honest cost** is ResourceTable.CostToMake, copied: the cheapest route the game
    /// knows (grid, clay forming, firing or smelting with a pit kiln's fuel shared over its
    /// load, quern grinding), each input at the higher of its weight and its own honest cost,
    /// all the way down, a loop dropping the route that closes it.
    ///
    /// Where this can still differ from the game: recipes and types are read from the
    /// install's JSON with this tool's own variant expansion, not the engine's loader; a tag
    /// ingredient that is not a tool is not resolved; barrel recipes, smithing and baking
    /// are not routes here or in game. The in-game "/ff buildings" figure is authoritative.
    /// </summary>
    public class Pricer
    {
        public static readonly string[] Pools = { "food", "wood", "stone", "clay", "metal", "cloth", "earth" };

        private class Rule
        {
            public string[] Match = Array.Empty<string>();
            public string[] Exclude = Array.Empty<string>();
            public string[] ExcludeExact = Array.Empty<string>();
            public string[] ValueAsDrops = Array.Empty<string>();
            public string[] ValueAsMade = Array.Empty<string>();
            public Dictionary<string, float> Weights = new();
            public float DefaultWeight = 1f;
        }

        /// <summary>A collectible: an item or a block, by its code path in the game domain.</summary>
        private readonly record struct Obj(bool Item, string Code)
        {
            public override string ToString() => (Item ? "item " : "") + Code;
        }

        private readonly Rule[] rules = new Rule[Pools.Length];
        private readonly Dictionary<string, (string Pool, float Value)> byCode = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (string Pool, float Value)> byMaterial = new(StringComparer.OrdinalIgnoreCase);
        private readonly GameAssets game;
        private readonly GameAssets items;

        /// <summary>Price a table block at its typed weight, as 0.18.0 did. For comparison only.</summary>
        public static bool TableAtWeight;

        public Pricer(string modAssets, GameAssets game)
        {
            this.game = game;
            items = game.Items;

            var res = GameAssets.ParseText(File.ReadAllText(Path.Combine(modAssets, "config", "resources.json"))) as JObject;
            for (int i = 0; i < Pools.Length; i++)
            {
                if (res?[Pools[i]] is not JObject r) continue;
                rules[i] = new Rule
                {
                    Match = Strings(r["match"]),
                    Exclude = Strings(r["exclude"]),
                    ExcludeExact = Strings(r["excludeExact"]),
                    ValueAsDrops = Strings(r["valueAsDrops"]),
                    ValueAsMade = Strings(r["valueAsMade"]),
                    DefaultWeight = (float?)r["defaultWeight"] ?? 1f,
                    Weights = (r["weights"] as JObject)?.Properties().ToDictionary(p => p.Name.ToLowerInvariant(), p => (float)p.Value)
                              ?? new Dictionary<string, float>()
                };
            }

            var costs = GameAssets.ParseText(File.ReadAllText(Path.Combine(modAssets, "config", "buildcosts.json"))) as JObject;
            foreach (JProperty p in (costs?["byCode"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                byCode[p.Name] = ((string)p.Value["pool"], (float)p.Value["value"]);
            foreach (JProperty p in (costs?["byMaterial"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                byMaterial[p.Name] = ((string)p.Value["pool"], (float)p.Value["value"]);
        }

        private static string[] Strings(JToken t) => t is JArray a ? a.Select(x => ((string)x)?.ToLowerInvariant()).Where(x => !string.IsNullOrEmpty(x)).ToArray() : Array.Empty<string>();

        // --- ResourceTable, copied -------------------------------------------------------

        /// <summary>ResourceTable.Classify on a code. Null when no pool wants it.</summary>
        public int? Classify(string shortCode)
        {
            string code = shortCode.ToLowerInvariant();
            for (int i = 0; i < Pools.Length; i++)
            {
                if (rules[i] != null && Matches(rules[i], code)) return i;
            }
            return null;
        }

        private static bool ContainsAny(string code, string[] fragments) => fragments.Any(f => code.Contains(f));

        /// <summary>ResourceTable.TypedWeight: the drop table where the pool says so, else the longest fragment.</summary>
        private float TypedWeight(Obj o, int pool)
        {
            Rule rule = rules[pool];
            if (rule == null) return 1f;
            string code = o.Code.ToLowerInvariant();

            if (!o.Item && rule.ValueAsDrops.Length > 0 && ContainsAny(code, rule.ValueAsDrops)
                && DropsValue(o, pool, rule, out float dropped))
            {
                return dropped;
            }

            float best = rule.DefaultWeight;
            int bestLen = -1;
            foreach (var kv in rule.Weights)
            {
                if (kv.Key.Length > bestLen && code.Contains(kv.Key))
                {
                    best = kv.Value;
                    bestLen = kv.Key.Length;
                }
            }
            return best;
        }

        /// <summary>ResourceTable.DropsValue: the average of what the block drops into this pool.</summary>
        private bool DropsValue(Obj o, int pool, Rule rule, out float value)
        {
            value = 0;
            if (!game.Resolve(o.Code, out JObject type, out var variant)) return false;
            if (GameAssets.ByType(type, "drops", o.Code) is not JArray drops || drops.Count == 0) return false;

            bool any = false;
            foreach (JObject d in drops.OfType<JObject>())
            {
                string dc = Substitute(GameAssets.StripDomain((string)d["code"]), variant);
                if (string.IsNullOrEmpty(dc)) continue;
                bool isItem = string.Equals((string)d["type"] ?? "block", "item", StringComparison.OrdinalIgnoreCase);
                if (!isItem && string.Equals(dc, o.Code, StringComparison.OrdinalIgnoreCase)) return false;
                if (ContainsAny(dc.ToLowerInvariant(), rule.ValueAsDrops)) continue;
                if (Classify(dc) != pool) continue;

                float count = ExpectedCount(d["quantity"]);
                if (!(count > 0)) continue;
                value += count * TypedWeight(new Obj(isItem, dc), pool);
                any = true;
            }
            return any && value > 0;
        }

        private static float ExpectedCount(JToken q)
        {
            if (q is not JObject n) return q?.Type is JTokenType.Integer or JTokenType.Float ? (float)q : 1f;
            float avg = (float?)n["avg"] ?? 0f, var = (float?)n["var"] ?? 0f, offset = (float?)n["offset"] ?? 0f;
            string dist = ((string)n["dist"] ?? "uniform").ToLowerInvariant();
            float extra = dist switch { "invexp" => var / 4f, "stronginvexp" => var / 8f, "strongerinvexp" => var / 16f, _ => 0f };
            return offset + avg + extra;
        }

        private static string Substitute(string code, Dictionary<string, string> variant)
        {
            if (code == null || variant == null) return code;
            foreach (var kv in variant) code = code.Replace("{" + kv.Key + "}", kv.Value);
            return code;
        }

        private static bool Matches(Rule rule, string code)
        {
            foreach (string exact in rule.ExcludeExact)
                if (string.Equals(exact, code, StringComparison.OrdinalIgnoreCase)) return false;
            foreach (string bad in rule.Exclude)
                if (code.Contains(bad)) return false;
            foreach (string frag in rule.Match)
                if (code.Contains(frag)) return true;
            return false;
        }

        private float? WeightOf(Obj o)
        {
            int? pool = Classify(o.Code);
            return pool == null ? null : TypedWeight(o, pool.Value);
        }

        private bool IsMade(Obj o)
        {
            int? pool = Classify(o.Code);
            return pool != null && rules[pool.Value] != null && ContainsAny(o.Code.ToLowerInvariant(), rules[pool.Value].ValueAsMade);
        }

        /// <summary>ResourceTable.WithdrawPrice for a thing the table takes.</summary>
        private float Withdraw(Obj o, int pool)
        {
            float? made = Honest(o);
            if (IsMade(o) && made is float m && m > 0) return m;
            float w = TypedWeight(o, pool);
            return made is float mm && mm > w ? mm : w;
        }

        /// <summary>ResourceTable.CheapestMatch for one candidate: what the block pricer pays for it as an ingredient.</summary>
        private float? AsIngredient(Obj o)
            => IsMade(o) ? Honest(o) ?? WeightOf(o) : Max(WeightOf(o), Honest(o));

        // --- the honest cost, ResourceTable.Recipes copied ---------------------------------

        private const int DepthLimit = 12;
        private readonly Dictionary<Obj, float?> honest = new();
        private readonly HashSet<Obj> making = new();
        private static readonly Obj Recycled = new(false, "(recycled)");

        private float? Honest(Obj o)
        {
            if (honest.TryGetValue(o, out float? known)) return known;
            float? cost = Make(o, 0, new HashSet<Obj>());
            honest[o] = cost;
            return cost;
        }

        // ResourceTable.MayNeedInProgress: a settled price is reused inside a recursion only
        // when nothing it can be made from is still being priced, or prices depend on the
        // order they were asked in (a hay bed came out at 12 earth or 16).
        private readonly Dictionary<Obj, HashSet<Obj>> madeFrom = new();

        private bool MayNeedInProgress(Obj o) => making.Count > 0 && MadeFrom(o).Overlaps(making);

        private HashSet<Obj> MadeFrom(Obj o)
        {
            if (madeFrom.TryGetValue(o, out var known)) return known;
            var all = new HashSet<Obj>();
            var todo = new Stack<Obj>();
            todo.Push(o);
            while (todo.Count > 0)
            {
                Obj x = todo.Pop();
                if (!x.Equals(o) && madeFrom.TryGetValue(x, out var done)) { all.UnionWith(done); continue; }
                foreach (Obj input in DirectInputs(x)) if (all.Add(input)) todo.Push(input);
            }
            madeFrom[o] = all;
            return all;
        }

        private IEnumerable<Obj> DirectInputs(Obj o)
        {
            foreach (var (_, recipe, names) in GridRecipesMaking(o))
            {
                if (recipe["ingredients"] is not JObject ings) continue;
                foreach (var (key, _) in PatternCounts(recipe))
                {
                    if (ings[key] is not JObject ing || !Consumed(ing)) continue;
                    foreach (Obj c in Candidates(ing, names)) yield return c;
                }
            }
            foreach (var (recipe, names) in ClayRecipesMaking(o))
            {
                if (recipe["ingredient"] is not JObject ing) continue;
                foreach (Obj c in Candidates(ing, names)) yield return c;
            }
            foreach (Transform t in TransformsMaking(o))
            {
                yield return t.Input;
                if (t.KilnLoad <= 0) continue;
                foreach (Obj fuel in KilnFuelOptions(t.Input)) yield return fuel;
            }
        }

        private IEnumerable<Obj> KilnFuelOptions(Obj input)
        {
            if (!game.Resolve("pitkiln", out JObject kiln, out _)) yield break;
            if (kiln["attributes"]?["modelConfigs"] is not JObject configs) yield break;
            if (kiln["attributes"]?["buildMats"] is not JObject mats) yield break;
            JToken config = null;
            foreach (JProperty p in configs.Properties())
            {
                if (GameAssets.WildcardMatch(GameAssets.StripDomain(p.Name), input.Code)) { config = p.Value; break; }
            }
            if (config?["buildMatCodes"] is not JArray stages) yield break;
            foreach (JToken stage in stages)
            {
                if (mats[(string)stage] is not JArray options) continue;
                foreach (JObject opt in options.OfType<JObject>())
                {
                    bool isItem = string.Equals((string)opt["type"] ?? "block", "item", StringComparison.OrdinalIgnoreCase);
                    var fuel = new Obj(isItem, GameAssets.StripDomain((string)opt["code"]));
                    if ((isItem ? items : game).Exists(fuel.Code)) yield return fuel;
                }
            }
        }

        private float? Make(Obj o, int depth, HashSet<Obj> leaned)
        {
            if (honest.TryGetValue(o, out float? known) && !MayNeedInProgress(o)) return known;
            if (depth > DepthLimit || making.Contains(o)) { leaned.Add(o); return null; }

            making.Add(o);
            float? best = null, fallback = null;
            var mine = new HashSet<Obj>();
            void Consider(float? c, HashSet<Obj> l)
            {
                bool recycled = l.Remove(Recycled);
                mine.UnionWith(l);
                if (c is not float v || v < 0 || !float.IsFinite(v)) return;
                if (recycled) { if (fallback == null || v < fallback) fallback = v; }
                else if (best == null || v < best) best = v;
            }

            try
            {
                foreach (var (_, recipe, names) in GridRecipesMaking(o))
                {
                    var l = new HashSet<Obj>();
                    Consider(GridCost(recipe, names, o, depth, l), l);
                }
                foreach (var (recipe, names) in ClayRecipesMaking(o))
                {
                    var l = new HashSet<Obj>();
                    Consider(ClayCost(recipe, names, o, depth, l), l);
                }
                foreach (Transform t in TransformsMaking(o))
                {
                    var l = new HashSet<Obj>();
                    Consider(TransformCost(t, o, depth, l), l);
                }
            }
            finally { making.Remove(o); }
            best ??= fallback;

            mine.Remove(o);
            leaned.UnionWith(mine);
            if (mine.Count == 0) honest[o] = best;
            return best;
        }

        private float? Have(Obj c, Obj forWhat, int depth, HashSet<Obj> leaned)
        {
            if (c.Equals(forWhat)) return null;
            if (making.Contains(c)) { leaned.Add(c); return null; }

            var l = new HashSet<Obj>();
            float? r = Make(c, depth + 1, l);
            if (r == null && l.Contains(forWhat))
            {
                l.Remove(forWhat);
                leaned.UnionWith(l);
                // ResourceTable.Have: the weight of an input only reachable by taking forWhat
                // apart is a fallback, used only when no other route prices forWhat.
                float? fb = WeightOf(c);
                if (fb == null) return null;
                leaned.Add(Recycled);
                return fb;
            }
            leaned.UnionWith(l);
            float? w = IsMade(c) && r != null ? null : WeightOf(c);
            return Max(w, r);
        }

        private float? IngredientCost(JObject ing, Dictionary<string, string> names, Obj forWhat, int depth, HashSet<Obj> leaned)
        {
            float? best = null;
            foreach (Obj c in Candidates(ing, names))
            {
                float? v = Have(c, forWhat, depth, leaned);
                if (v is float f && (best == null || f < best)) best = f;
            }
            return best;
        }

        private float? GridCost(JObject recipe, Dictionary<string, string> names, Obj forWhat, int depth, HashSet<Obj> leaned)
        {
            if (recipe["ingredients"] is not JObject ings) return null;
            float total = 0;
            bool anything = false;
            foreach (var (key, count) in PatternCounts(recipe))
            {
                if (ings[key] is not JObject ing) continue;
                if (!Consumed(ing)) continue;
                if (ing["recipeAttributes"]?["requiresContent"] != null) return null;

                float? each = IngredientCost(ing, names, forWhat, depth, leaned);
                if (each is not float e) return null;
                total += e * Math.Max(1, (int?)ing["quantity"] ?? 1) * count;
                anything = true;
            }
            int made = Math.Max(1, (int?)recipe["output"]?["quantity"] ?? 1);
            return anything ? total / made : null;
        }

        private float? ClayCost(JObject recipe, Dictionary<string, string> names, Obj forWhat, int depth, HashSet<Obj> leaned)
        {
            if (recipe["ingredient"] is not JObject ing || recipe["pattern"] is not JArray layers) return null;
            int filled = 0;
            foreach (JToken layer in layers)
                if (layer is JArray rows)
                    foreach (JToken row in rows) filled += ((string)row ?? "").Count(ch => ch == '#');
            if (filled == 0) return null;

            // BlockEntityClayForm: the first clay lays an 8 x 8 base for nothing, each more adds 25.
            int clay = Math.Max(1, (int)Math.Ceiling((filled - 64) / 25.0));
            float? each = IngredientCost(ing, names, forWhat, depth, leaned);
            if (each is not float e) return null;
            JObject output = recipe["output"] as JObject;
            int made = Math.Max(1, (int?)output?["stacksize"] ?? (int?)output?["quantity"] ?? 1);
            return e * clay / made;
        }

        private float? TransformCost(Transform t, Obj forWhat, int depth, HashSet<Obj> leaned)
        {
            float? input = Have(t.Input, forWhat, depth, leaned);
            if (input is not float i) return null;
            float per = i;
            if (t.KilnLoad > 0)
            {
                float? fuel = KilnFuel(t.Input, forWhat, depth, leaned);
                if (fuel is not float f) return null;
                per += f / t.KilnLoad;
            }
            else if (t.KilnFired) return null;
            return per * t.InputsPerOutput;
        }

        // --- the pit kiln -------------------------------------------------------------------

        private float? KilnFuel(Obj input, Obj forWhat, int depth, HashSet<Obj> leaned)
        {
            if (!game.Resolve("pitkiln", out JObject kiln, out _)) return null;
            if (kiln["attributes"]?["modelConfigs"] is not JObject configs) return null;
            if (kiln["attributes"]?["buildMats"] is not JObject mats) return null;

            JToken config = null;
            foreach (JProperty p in configs.Properties())
            {
                if (GameAssets.WildcardMatch(GameAssets.StripDomain(p.Name), input.Code)) { config = p.Value; break; }
            }
            if (config?["buildMatCodes"] is not JArray stages || stages.Count == 0) return null;

            float total = 0;
            foreach (JToken stage in stages)
            {
                if (mats[(string)stage] is not JArray options) return null;
                float? cheapest = null;
                foreach (JObject opt in options.OfType<JObject>())
                {
                    bool isItem = string.Equals((string)opt["type"] ?? "block", "item", StringComparison.OrdinalIgnoreCase);
                    var fuel = new Obj(isItem, GameAssets.StripDomain((string)opt["code"]));
                    if (!(isItem ? items : game).Exists(fuel.Code)) continue;
                    float? v = Have(fuel, forWhat, depth, leaned);
                    if (v is not float f) continue;
                    float c = f * Math.Max(1, (int?)opt["quantity"] ?? 1);
                    if (cheapest == null || c < cheapest) cheapest = c;
                }
                if (cheapest is not float cc) return null;
                total += cc;
            }
            return total;
        }

        // --- reading the recipes and properties ----------------------------------------------

        private sealed class Transform
        {
            public Obj Input;
            public float InputsPerOutput;
            public bool KilnFired;
            public int KilnLoad;
        }

        private Dictionary<Obj, List<Transform>> transforms;

        private IEnumerable<Transform> TransformsMaking(Obj o)
        {
            if (transforms == null) IndexTransforms();
            return transforms.TryGetValue(o, out var list) ? list : Enumerable.Empty<Transform>();
        }

        private void IndexTransforms()
        {
            transforms = new Dictionary<Obj, List<Transform>>();
            foreach (bool isItem in new[] { false, true })
            {
                GameAssets source = isItem ? items : game;
                foreach (var (code, type, variant) in source.AllBlocks())
                {
                    if (GameAssets.ByType(type, "combustibleProps", code) is JObject cp
                        && cp["smeltedStack"] is JObject ss)
                    {
                        Obj into = StackObj(ss, variant);
                        float ratio = (float?)cp["smeltedRatio"] ?? 1f;
                        if (into.Code != null && ratio > 0 && !into.Equals(new Obj(isItem, code)))
                        {
                            bool fire = string.Equals((string)cp["smeltingType"], "fire", StringComparison.OrdinalIgnoreCase);
                            Add(into, new Transform
                            {
                                Input = new Obj(isItem, code),
                                InputsPerOutput = ratio / Math.Max(1, StackSize(ss)),
                                KilnFired = fire,
                                KilnLoad = fire ? KilnLoad(type, code) : 0,
                            });
                        }
                    }

                    if (GameAssets.ByType(type, "grindingProps", code) is JObject gp && gp["groundStack"] is JObject gs)
                    {
                        Obj into = StackObj(gs, variant);
                        if (into.Code != null && !into.Equals(new Obj(isItem, code)))
                            Add(into, new Transform { Input = new Obj(isItem, code), InputsPerOutput = 1f / Math.Max(1, StackSize(gs)) });
                    }
                }
            }

            void Add(Obj key, Transform t)
            {
                if (!transforms.TryGetValue(key, out var list)) transforms[key] = list = new List<Transform>();
                list.Add(t);
            }
        }

        private static Obj StackObj(JObject stack, Dictionary<string, string> variant)
        {
            bool isItem = string.Equals((string)stack["type"] ?? "block", "item", StringComparison.OrdinalIgnoreCase);
            return new Obj(isItem, Substitute(GameAssets.StripDomain((string)stack["code"]), variant));
        }

        private static int StackSize(JObject stack) => (int?)stack["stacksize"] ?? (int?)stack["stackSize"] ?? (int?)stack["quantity"] ?? 1;

        /// <summary>BlockEntityGroundStorage.Capacity, capped by MaxFireable: how many one pit kiln load holds.</summary>
        private static int KilnLoad(JObject type, string code)
        {
            if (GameAssets.ByType(type, "behaviors", code) is not JArray behaviors) return 0;
            foreach (JObject b in behaviors.OfType<JObject>())
            {
                if (!string.Equals((string)b["name"], "GroundStorable", StringComparison.OrdinalIgnoreCase)) continue;
                JObject props = b["properties"] as JObject;
                if (props == null) return 1;
                string layout = ((string)props["layout"] ?? "").ToLowerInvariant();
                int capacity = layout switch
                {
                    "singlecenter" => 1,
                    "halves" => 2,
                    "wallhalves" => 2,
                    "quadrants" => 4,
                    "messy12" => 12,
                    "stacking" => (int?)props["stackingCapacity"] ?? 1,
                    _ => 1,
                };
                int max = (int?)props["maxFireable"] ?? 9999;
                return Math.Max(0, Math.Min(capacity, max));
            }
            return 0;
        }

        /// <summary>Every grid recipe whose output is this thing, with the names the output binds.</summary>
        private IEnumerable<(string File, JObject Recipe, Dictionary<string, string> Names)> GridRecipesMaking(Obj o)
        {
            foreach (var (file, recipe) in game.GridRecipes)
            {
                if (recipe.GetValue("enabled", StringComparison.OrdinalIgnoreCase)?.Type == JTokenType.Boolean
                    && !(bool)recipe.GetValue("enabled", StringComparison.OrdinalIgnoreCase)) continue;
                if (recipe["output"] is not JObject output) continue;
                bool isItem = string.Equals((string)output["type"] ?? "block", "item", StringComparison.OrdinalIgnoreCase);
                if (isItem != o.Item) continue;
                string outCode = GameAssets.StripDomain((string)output["code"]);
                if (outCode == null || outCode.Contains('*')) continue;
                var names = MatchTemplate(outCode, o.Code);
                if (names == null) continue;

                // GridRecipe.ResolveIngredients disables a recipe whose pattern does not fill its grid.
                string pattern = Flat(recipe);
                int w = (int?)recipe["width"] ?? 3, h = (int?)recipe["height"] ?? 3;
                if (w * h != pattern.Length) continue;

                yield return (file, recipe, names);
            }
        }

        private IEnumerable<(JObject Recipe, Dictionary<string, string> Names)> ClayRecipesMaking(Obj o)
        {
            foreach (var (_, recipe) in game.ClayFormingRecipes)
            {
                if (recipe["output"] is not JObject output) continue;
                bool isItem = string.Equals((string)output["type"] ?? "block", "item", StringComparison.OrdinalIgnoreCase);
                if (isItem != o.Item) continue;
                string outCode = GameAssets.StripDomain((string)output["code"]);
                if (outCode == null || outCode.Contains('*')) continue;
                var names = MatchTemplate(outCode, o.Code);
                if (names != null) yield return (recipe, names);
            }
        }

        private static string Flat(JObject recipe)
            => ((string)recipe["ingredientPattern"] ?? "").Replace(",", "").Replace("\t", "").Replace("\r", "").Replace("\n", "");

        private static IEnumerable<(string Key, int Count)> PatternCounts(JObject recipe)
            => Flat(recipe).Where(ch => ch != ' ' && ch != '_').GroupBy(ch => ch).Select(g => (g.Key.ToString(), g.Count()));

        private static bool Consumed(JObject ing)
            => (bool?)ing["isTool"] != true && (bool?)ing["consume"] != false && ing["returnedStack"] == null;

        private readonly Dictionary<string, List<Obj>> candidateCache = new();

        /// <summary>Every real thing an ingredient accepts, the output's names bound first.</summary>
        private List<Obj> Candidates(JObject ing, Dictionary<string, string> names)
        {
            bool isItem = string.Equals((string)ing["type"] ?? "block", "item", StringComparison.OrdinalIgnoreCase);
            string code = GameAssets.StripDomain((string)ing["code"]);
            if (code == null) return new List<Obj>();   // a tag ingredient: not resolved here
            code = Substitute(code, names);
            string name = (string)ing["name"];
            if (name != null && names != null && names.TryGetValue(name, out string bound) && code.Contains('*'))
            {
                int star = code.IndexOf('*');
                code = code.Substring(0, star) + bound + code.Substring(star + 1);
            }

            string[] allowed = ing["allowedVariants"] is JArray av ? av.Select(x => (string)x).ToArray() : null;
            string[] skip = ing["skipVariants"] is JArray sv ? sv.Select(x => (string)x).ToArray() : null;
            string key = isItem + "|" + code + "|" + (allowed == null ? "" : string.Join(",", allowed)) + "|" + (skip == null ? "" : string.Join(",", skip));
            if (candidateCache.TryGetValue(key, out var hit)) return hit;

            GameAssets source = isItem ? items : game;
            var found = new List<Obj>();
            if (!code.Contains('*'))
            {
                if (source.Exists(code)) found.Add(new Obj(isItem, code));
            }
            else
            {
                int star = code.IndexOf('*');
                string prefix = code.Substring(0, star), suffix = code.Substring(star + 1);
                string baseCode = prefix.TrimEnd('-');
                IEnumerable<string> pool = baseCode.Length > 0 && !baseCode.Contains('*')
                    ? CodesUnder(source, baseCode)
                    : source.AllBlocks().Select(x => x.Code);
                foreach (string c in pool)
                {
                    if (!GameAssets.WildcardMatch(code, c)) continue;
                    if (!suffix.Contains('*') && c.Length >= prefix.Length + suffix.Length)
                    {
                        string part = c.Substring(prefix.Length, c.Length - prefix.Length - suffix.Length);
                        if (allowed != null && !allowed.Contains(part, StringComparer.OrdinalIgnoreCase)) continue;
                        if (skip != null && skip.Contains(part, StringComparer.OrdinalIgnoreCase)) continue;
                    }
                    found.Add(new Obj(isItem, c));
                }
            }
            candidateCache[key] = found;
            return found;
        }

        private static IEnumerable<string> CodesUnder(GameAssets source, string prefix)
        {
            // The base code is some dash-prefix of the pattern; try each, longest first.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] parts = prefix.Split('-');
            for (int n = parts.Length; n >= 1; n--)
            {
                foreach (string c in source.CodesOf(string.Join("-", parts.Take(n))))
                    if (seen.Add(c)) yield return c;
            }
        }

        private static float? Max(float? a, float? b) => a == null ? b : b == null ? a : Math.Max(a.Value, b.Value);

        // --- BlockPricer.CostOf ------------------------------------------------------------

        public class Price
        {
            public int Pool = -1;
            public float Value;
            public string Source;   // table, recipe, code, material, none
            public string Detail;
            public bool Priced => Pool >= 0 && Value > 0;
        }

        private readonly Dictionary<string, Price> cache = new(StringComparer.OrdinalIgnoreCase);

        public Price CostOf(string fullCode)
        {
            if (cache.TryGetValue(fullCode, out Price hit)) return hit;
            Price p = Compute(fullCode);
            cache[fullCode] = p;
            return p;
        }

        private Price Compute(string fullCode)
        {
            string path = GameAssets.StripDomain(fullCode);
            var self = new Obj(false, path);

            // 1. The storehouse table, at what the crate charges to draw one out.
            int? pool = Classify(path);
            if (pool != null)
            {
                float v = TableAtWeight ? TypedWeight(self, pool.Value) : Withdraw(self, pool.Value);
                if (v > 0 && float.IsFinite(v))
                {
                    float w = TypedWeight(self, pool.Value);
                    return new Price
                    {
                        Pool = pool.Value, Value = v, Source = "table",
                        Detail = IsMade(self) ? "valued as made" : Math.Abs(v - w) > 0.0005f ? "weight " + w.ToString("0.###") + ", cost to make " + v.ToString("0.###") : null
                    };
                }
            }

            // 2. The game's recipe, or a turned variant's.
            Price fromRecipe = FromRecipe(path) ?? TurnedCodes(path).Select(FromRecipe).FirstOrDefault(p => p != null);
            if (fromRecipe != null) return fromRecipe;

            // 3. byCode, longest fragment.
            string lower = path.ToLowerInvariant();
            string bestKey = null;
            foreach (var kv in byCode)
                if ((bestKey == null || kv.Key.Length > bestKey.Length) && lower.Contains(kv.Key.ToLowerInvariant())) bestKey = kv.Key;
            if (bestKey != null)
            {
                var bc = byCode[bestKey];
                int bp = Array.IndexOf(Pools, bc.Pool?.ToLowerInvariant());
                if (bp >= 0 && bc.Value > 0) return new Price { Pool = bp, Value = bc.Value, Source = "code", Detail = bestKey };
            }

            // 4. Material.
            string mat = game.MaterialOf(fullCode);
            if (mat != null && byMaterial.TryGetValue(mat, out var m))
            {
                int mp = Array.IndexOf(Pools, m.Pool?.ToLowerInvariant());
                if (mp >= 0 && m.Value > 0) return new Price { Pool = mp, Value = m.Value, Source = "material", Detail = mat };
            }

            return new Price { Source = "none", Detail = mat };
        }

        /// <summary>
        /// The codes Block.GetRotatedBlockCode and the flips would lead to, approximated by
        /// swapping the compass word and up for down. BlockPricer tries these when no recipe
        /// makes the block itself; a bed's feet and a door's filler are not reached this way
        /// in game either.
        /// </summary>
        private IEnumerable<string> TurnedCodes(string code)
        {
            string[] dirs = { "north", "east", "south", "west" };
            string[] parts = code.Split('-');
            for (int i = 0; i < parts.Length; i++)
            {
                if (dirs.Contains(parts[i]))
                {
                    foreach (string d in dirs)
                    {
                        if (d == parts[i]) continue;
                        string[] c = (string[])parts.Clone();
                        c[i] = d;
                        string s = string.Join("-", c);
                        if (game.Exists(s)) yield return s;
                    }
                }
                // NWOrientable (roof ridges) turns between ns and we.
                if (parts[i] == "ns" || parts[i] == "we")
                {
                    string[] c = (string[])parts.Clone();
                    c[i] = parts[i] == "ns" ? "we" : "ns";
                    string s = string.Join("-", c);
                    if (game.Exists(s)) yield return s;
                }
                if (parts[i] == "up" || parts[i] == "down")
                {
                    string[] c = (string[])parts.Clone();
                    c[i] = parts[i] == "up" ? "down" : "up";
                    string s = string.Join("-", c);
                    if (game.Exists(s)) yield return s;
                }
            }
        }

        /// <summary>
        /// BlockPricer.FromRecipeOf: the cheapest recipe that prices, a complete one before
        /// one with a gap, each ingredient at the cheapest thing that satisfies it.
        /// </summary>
        private Price FromRecipe(string path)
        {
            var target = new Obj(false, path);
            Price best = null;
            bool bestComplete = false;

            foreach (var (file, recipe, names) in GridRecipesMaking(target))
            {
                if (recipe["ingredients"] is not JObject ings) continue;
                var totals = new float[Pools.Length];
                float unattributed = 0;
                bool anything = false, complete = true;
                var parts = new List<string>();

                foreach (var (key, count) in PatternCounts(recipe))
                {
                    if (ings[key] is not JObject ing || !Consumed(ing)) continue;
                    if (ing["recipeAttributes"]?["requiresContent"] != null) continue;

                    Obj? pick = null;
                    float? per = null;
                    foreach (Obj c in Candidates(ing, names))
                    {
                        float? v = AsIngredient(c);
                        if (v is float f && (per == null || f < per)) { per = f; pick = c; }
                    }

                    int? ip = null;
                    if (pick is Obj chosen) ip = Classify(chosen.Code) ?? MaterialPool(chosen);
                    else if (Candidates(ing, names).FirstOrDefault(c => !c.Item) is Obj b && b.Code != null
                             && game.MaterialOf(b.Code) is string bm && byMaterial.TryGetValue(bm, out var mm)
                             && Array.IndexOf(Pools, mm.Pool?.ToLowerInvariant()) is int mp && mp >= 0)
                    {
                        ip = mp;
                        per = mm.Value;
                        pick = b;
                    }

                    if (per is not float pv || !(pv > 0)) { complete = false; parts.Add("(unpriced: " + (string)ing["code"] + ")"); continue; }

                    float cost = pv * Math.Max(1, (int?)ing["quantity"] ?? 1) * count;
                    if (ip is int known) totals[known] += cost; else unattributed += cost;
                    anything = true;
                    parts.Add(count + "x " + pick.Value.Code + " @" + pv.ToString("0.###"));
                }

                if (!anything) continue;
                int made = Math.Max(1, (int?)recipe["output"]?["quantity"] ?? 1);
                int bp = 0;
                for (int i = 1; i < totals.Length; i++) if (totals[i] > totals[bp]) bp = i;
                if (totals[bp] <= 0)
                {
                    if (game.MaterialOf(path) is string mat && byMaterial.TryGetValue(mat, out var m2)
                        && Array.IndexOf(Pools, m2.Pool?.ToLowerInvariant()) is int mp2 && mp2 >= 0) bp = mp2;
                    else continue;
                }
                float value = (totals.Sum() + unattributed) / made;
                if (!(value > 0)) continue;

                bool better = best == null || (complete && !bestComplete) || (complete == bestComplete && value < best.Value);
                if (!better) continue;

                string rel = Path.GetRelativePath(game.AssetsRoot, file).Replace('\\', '/');
                best = new Price
                {
                    Pool = bp, Value = value, Source = "recipe",
                    Detail = rel + ": " + string.Join(" + ", parts) + (made > 1 ? " / " + made : "") + (complete ? "" : " [has a gap]")
                };
                bestComplete = complete;
            }
            return best;
        }

        private int? MaterialPool(Obj o)
        {
            if (o.Item) return null;
            string mat = game.MaterialOf(o.Code);
            if (mat == null || !byMaterial.TryGetValue(mat, out var m)) return null;
            int p = Array.IndexOf(Pools, m.Pool?.ToLowerInvariant());
            return p >= 0 ? p : null;
        }

        /// <summary>
        /// Matches a recipe output like "plankstairs-{wood}-up-north-free" against a code,
        /// returning the bound names, or null.
        /// </summary>
        private static Dictionary<string, string> MatchTemplate(string template, string code)
        {
            var names = new List<string>();
            string rx = "^" + Regex.Replace(Regex.Escape(template), @"\\\{(\w+)}", m =>
            {
                names.Add(m.Groups[1].Value);
                return "(?<" + m.Groups[1].Value + ">[^-]+)";
            }).Replace("\\*", ".*") + "$";

            Match match;
            try { match = Regex.Match(code, rx, RegexOptions.IgnoreCase); }
            catch { return null; }
            if (!match.Success) return null;

            var bound = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string n in names) bound[n] = match.Groups[n].Value;
            return bound;
        }

        /// <summary>AssetLocation.ToShortString: the path alone for the game domain.</summary>
        public static string ShortString(string fullCode)
        {
            if (fullCode == null) return null;
            if (fullCode.StartsWith("game:", StringComparison.OrdinalIgnoreCase)) return fullCode.Substring(5);
            return fullCode;
        }

        /// <summary>One collectible's honest cost and withdraw price, for the report.</summary>
        public string Explain(string code, bool isItem)
        {
            var o = new Obj(isItem, code);
            int? pool = Classify(code);
            float? h = Honest(o);
            string w = pool == null ? "no pool" : Pools[pool.Value] + " weight " + TypedWeight(o, pool.Value).ToString("0.###")
                + ", draws out at " + Withdraw(o, pool.Value).ToString("0.###");
            return (isItem ? "item " : "block ") + code + ": " + w + ", cost to make " + (h is float f ? f.ToString("0.###") : "none");
        }
    }
}

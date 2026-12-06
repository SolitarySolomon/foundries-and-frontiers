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
    ///   1. config/resources.json, through the same Matches and UnitValue rules as
    ///      ResourceTable (copied, not approximated).
    ///   2. The game's grid recipe for the block, one level deep, consumed ingredients only,
    ///      divided by output quantity, charged to the pool holding the bulk of it.
    ///   3. buildcosts.json byCode, longest fragment wins.
    ///   4. buildcosts.json byMaterial, from the blocktype's blockmaterial.
    ///
    /// Rung 2 is the one place this can differ from the game. In game the pricer takes the
    /// first recipe in the world's recipe list and reads ingredients the loader already
    /// resolved. Here recipes are read from the asset files in path order, and an
    /// ingredient left as a wildcard after name substitution is priced by its pattern
    /// text. Both are reported per block, so a disagreement is visible rather than silent.
    /// The in-game "/ff buildings" figure is the authoritative one.
    /// </summary>
    public class Pricer
    {
        public static readonly string[] Pools = { "food", "wood", "stone", "clay", "metal", "cloth", "earth" };

        private class Rule
        {
            public string[] Match = Array.Empty<string>();
            public string[] Exclude = Array.Empty<string>();
            public string[] ExcludeExact = Array.Empty<string>();
            public Dictionary<string, float> Weights = new();
            public float DefaultWeight = 1f;
        }

        private readonly Rule[] rules = new Rule[Pools.Length];
        private readonly Dictionary<string, (string Pool, float Value)> byCode = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (string Pool, float Value)> byMaterial = new(StringComparer.OrdinalIgnoreCase);
        private readonly GameAssets game;

        public Pricer(string modAssets, GameAssets game)
        {
            this.game = game;

            var res = GameAssets.ParseText(File.ReadAllText(Path.Combine(modAssets, "config", "resources.json"))) as JObject;
            for (int i = 0; i < Pools.Length; i++)
            {
                if (res?[Pools[i]] is not JObject r) continue;
                rules[i] = new Rule
                {
                    Match = Strings(r["match"]),
                    Exclude = Strings(r["exclude"]),
                    ExcludeExact = Strings(r["excludeExact"]),
                    DefaultWeight = (float?)r["defaultWeight"] ?? 1f,
                    Weights = (r["weights"] as JObject)?.Properties().ToDictionary(p => p.Name, p => (float)p.Value)
                              ?? new Dictionary<string, float>()
                };
            }

            var costs = GameAssets.ParseText(File.ReadAllText(Path.Combine(modAssets, "config", "buildcosts.json"))) as JObject;
            foreach (JProperty p in (costs?["byCode"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                byCode[p.Name] = ((string)p.Value["pool"], (float)p.Value["value"]);
            foreach (JProperty p in (costs?["byMaterial"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                byMaterial[p.Name] = ((string)p.Value["pool"], (float)p.Value["value"]);
        }

        private static string[] Strings(JToken t) => t is JArray a ? a.Select(x => (string)x).ToArray() : Array.Empty<string>();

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

        public float UnitValue(string shortCode, int pool)
        {
            Rule rule = rules[pool];
            if (rule == null) return 1f;
            string code = shortCode.ToLowerInvariant();
            float best = rule.DefaultWeight;
            int bestLen = -1;
            foreach (var kv in rule.Weights)
            {
                if (kv.Key.Length > bestLen && code.Contains(kv.Key.ToLowerInvariant()))
                {
                    best = kv.Value;
                    bestLen = kv.Key.Length;
                }
            }
            return best;
        }

        private static bool Matches(Rule rule, string code)
        {
            foreach (string exact in rule.ExcludeExact)
                if (string.Equals(exact, code, StringComparison.OrdinalIgnoreCase)) return false;
            foreach (string bad in rule.Exclude)
                if (!string.IsNullOrEmpty(bad) && code.Contains(bad.ToLowerInvariant())) return false;
            foreach (string frag in rule.Match)
                if (!string.IsNullOrEmpty(frag) && code.Contains(frag.ToLowerInvariant())) return true;
            return false;
        }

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
            string shortCode = ShortString(fullCode);

            // 1. The storehouse table. Note the engine returns "value > 0" here and does not
            // fall through to the next rung on a zero price, which is ledger item A8.
            int? pool = Classify(shortCode);
            if (pool != null)
            {
                float v = UnitValue(shortCode, pool.Value);
                return new Price { Pool = v > 0 ? pool.Value : -1, Value = v, Source = "table" };
            }

            // 2. The game's recipe.
            Price fromRecipe = FromRecipe(fullCode);
            if (fromRecipe != null) return fromRecipe;

            // 3. byCode, longest fragment.
            string path = GameAssets.StripDomain(fullCode).ToLowerInvariant();
            string bestKey = null;
            foreach (var kv in byCode)
                if ((bestKey == null || kv.Key.Length > bestKey.Length) && path.Contains(kv.Key.ToLowerInvariant())) bestKey = kv.Key;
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

        private Price FromRecipe(string fullCode)
        {
            string target = GameAssets.StripDomain(fullCode);
            var candidates = new List<(string File, Price Price)>();

            foreach (var (file, recipe) in game.GridRecipes)
            {
                if (recipe.GetValue("enabled", StringComparison.OrdinalIgnoreCase)?.Type == JTokenType.Boolean
                    && !(bool)recipe.GetValue("enabled", StringComparison.OrdinalIgnoreCase)) continue;

                if (recipe["output"] is not JObject output) continue;
                // EnumItemClass.Block is 0, so a recipe that leaves "type" out means a block.
                if (!string.Equals((string)output["type"] ?? "block", "block", StringComparison.OrdinalIgnoreCase)) continue;
                string outCode = GameAssets.StripDomain((string)output["code"]);
                if (outCode == null || outCode.Contains('*')) continue;   // a wildcard output never resolves

                Dictionary<string, string> names = MatchTemplate(outCode, target);
                if (names == null) continue;

                if (recipe["ingredients"] is not JObject ings) continue;
                string pattern = ((string)recipe["ingredientPattern"] ?? "")
                    .Replace(",", "").Replace("\t", "").Replace("\r", "").Replace("\n", "");

                // GridRecipe.ResolveIngredients disables a recipe whose pattern does not
                // fill its declared grid.
                int w = (int?)recipe["width"] ?? 3, h = (int?)recipe["height"] ?? 3;
                if (w * h != pattern.Length) continue;

                var totals = new float[Pools.Length];
                bool anything = false;
                var parts = new List<string>();

                foreach (char ch in pattern)
                {
                    if (ch == ' ' || ch == '_') continue;
                    if (ings[ch.ToString()] is not JObject ing) continue;
                    if ((bool?)ing["isTool"] == true) continue;
                    if ((bool?)ing["consume"] == false) continue;

                    string code = GameAssets.StripDomain((string)ing["code"]) ?? "";
                    foreach (var kv in names) code = code.Replace("{" + kv.Key + "}", kv.Value);
                    string ingName = (string)ing["name"];
                    if (ingName != null && names.TryGetValue(ingName, out string bound) && code.Contains('*'))
                    {
                        int star = code.IndexOf('*');
                        code = code.Substring(0, star) + bound + code.Substring(star + 1);
                    }

                    // An unnamed wildcard is never resolved to a stack: Resolve returns
                    // before setting ResolvedItemStack for anything but an exact match, and
                    // BlockPricer skips a null stack. So the game charges nothing for it.
                    // A named one the output does not bind is expanded by the recipe loader
                    // into one recipe per variant; the game prices whichever loaded first,
                    // and the pattern text stands in for that here.
                    if (code.Contains('*') && ingName == null) { parts.Add("(free: " + code + ")"); continue; }

                    int qty = Math.Max(1, (int?)ing["quantity"] ?? 1);
                    int? r = Classify(code);
                    float per;
                    if (r != null) per = UnitValue(code, r.Value);
                    else if (string.Equals((string)ing["type"] ?? "block", "block", StringComparison.OrdinalIgnoreCase)
                             && game.MaterialOf(code.Replace("*", "oak")) is string im
                             && byMaterial.TryGetValue(im, out var mm)
                             && Array.IndexOf(Pools, mm.Pool?.ToLowerInvariant()) is int mp && mp >= 0)
                    {
                        r = mp;
                        per = mm.Value;
                    }
                    else continue;

                    totals[r.Value] += per * qty;
                    anything = true;
                    parts.Add(qty + "x " + code);
                }

                if (!anything) continue;
                int made = Math.Max(1, (int?)output["quantity"] ?? 1);
                int best = 0;
                for (int i = 1; i < totals.Length; i++) if (totals[i] > totals[best]) best = i;
                if (totals[best] <= 0) continue;
                float value = totals.Sum() / made;
                if (value <= 0) continue;

                string rel = Path.GetRelativePath(game.AssetsRoot, file).Replace('\\', '/');
                candidates.Add((rel, new Price
                {
                    Pool = best, Value = value, Source = "recipe",
                    Detail = rel + ": " + string.Join(" + ", parts.GroupBy(x => x).Select(g => g.Count() > 1 ? g.Count() + "*(" + g.Key + ")" : g.Key)) + (made > 1 ? " / " + made : "")
                }));
            }

            if (candidates.Count == 0) return null;
            Price first = candidates[0].Price;
            if (candidates.Select(c => (c.Price.Pool, Math.Round(c.Price.Value, 3))).Distinct().Count() > 1)
            {
                first.Detail += "  [" + candidates.Count + " recipes make this at different prices; the game uses whichever it loaded first]";
            }
            return first;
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
            return fullCode.Contains(':') ? fullCode : fullCode;
        }
    }
}

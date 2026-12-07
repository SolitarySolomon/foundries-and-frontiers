using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BlueprintForge
{
    /// <summary>
    /// The game's own block definitions, read from the install's asset folder rather than
    /// typed from memory.
    ///
    /// Every block code a spec names is checked here against the real blocktype JSON: the
    /// variant groups are expanded the way the engine expands them (multiply, add,
    /// loadFromProperties, skipVariants, allowedVariants), so a code that is not a real
    /// block is an error at generation time instead of an air hole in a village.
    ///
    /// This is a reimplementation of the engine's variant expansion, not a call into it,
    /// because the engine's loader needs a running server. It covers the features the
    /// blocks we use actually have. Anything it cannot read it says so about.
    /// </summary>
    public class GameAssets
    {
        public readonly string AssetsRoot;

        /// <summary>Base code ("planks") to every blocktype file declaring it.</summary>
        private readonly Dictionary<string, List<JObject>> byBase = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Full code to (blocktype, variant values). Built lazily per base code.</summary>
        private readonly Dictionary<string, (JObject Type, Dictionary<string, string> Variant)> known =
            new(StringComparer.OrdinalIgnoreCase);

        private readonly HashSet<string> expandedBases = new(StringComparer.OrdinalIgnoreCase);

        public readonly List<string> Notes = new();

        public readonly HashSet<string> WoodSpecies = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> RockTypes = new(StringComparer.OrdinalIgnoreCase);

        public readonly List<(string File, JObject Recipe)> GridRecipes = new();

        private static readonly JsonLoadSettings Lenient = new()
        {
            CommentHandling = CommentHandling.Ignore,
            DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Replace
        };

        /// <summary>The item types, read and expanded the same way. Null on the items reader itself.</summary>
        public readonly GameAssets Items;

        /// <summary>Every clay forming recipe, for the pricer.</summary>
        public readonly List<(string File, JObject Recipe)> ClayFormingRecipes = new();

        public GameAssets(string assetsRoot) : this(assetsRoot, "blocktypes")
        {
            Items = new GameAssets(assetsRoot, "itemtypes");

            string clay = Path.Combine(assetsRoot, "survival", "recipes", "clayforming");
            if (Directory.Exists(clay))
            {
                foreach (string file in Directory.EnumerateFiles(clay, "*.json", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
                {
                    JToken t = TryParse(file);
                    if (t is JArray arr)
                    {
                        foreach (JToken r in arr) if (r is JObject ro) ClayFormingRecipes.Add((file, ro));
                    }
                    else if (t is JObject one) ClayFormingRecipes.Add((file, one));
                }
            }
        }

        private GameAssets(string assetsRoot, string typesFolder)
        {
            AssetsRoot = assetsRoot;
            bool blocks = typesFolder == "blocktypes";

            foreach (string domain in new[] { "game", "survival" })
            {
                string dir = Path.Combine(assetsRoot, domain, typesFolder);
                if (!Directory.Exists(dir)) continue;
                foreach (string file in Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
                {
                    JObject o = TryParseObject(file);
                    if (o == null)
                    {
                        Notes.Add(Path.GetRelativePath(assetsRoot, file).Replace('\\', '/') + ": did not parse as one JSON object; its blocks are not read");
                        continue;
                    }
                    if (o.GetValue("enabled", StringComparison.OrdinalIgnoreCase)?.Type == JTokenType.Boolean
                        && !(bool)o.GetValue("enabled", StringComparison.OrdinalIgnoreCase)) continue;

                    string code = (string)o.GetValue("code", StringComparison.OrdinalIgnoreCase);
                    if (string.IsNullOrEmpty(code)) continue;
                    o["__file"] = file;
                    if (!byBase.TryGetValue(code, out var list)) byBase[code] = list = new List<JObject>();
                    list.Add(o);
                }
            }

            if (!blocks) return;

            foreach (string s in PropertyStates("block/wood")) WoodSpecies.Add(s);
            foreach (string s in PropertyStates("block/rock")) RockTypes.Add(s);
            foreach (string s in PropertyStates("block/rockwithdeposit")) RockTypes.Add(s);

            string recipes = Path.Combine(assetsRoot, "survival", "recipes", "grid");
            if (Directory.Exists(recipes))
            {
                foreach (string file in Directory.EnumerateFiles(recipes, "*.json", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
                {
                    JToken t = TryParse(file);
                    if (t is JArray arr)
                    {
                        foreach (JToken r in arr) if (r is JObject ro) GridRecipes.Add((file, ro));
                    }
                    else if (t is JObject one) GridRecipes.Add((file, one));
                }
            }
        }

        public int BlockTypeCount => byBase.Count;

        // --- lookup -------------------------------------------------------------------

        /// <summary>Whether a block code (with or without "game:") is a real block.</summary>
        public bool Exists(string code) => Resolve(code, out _, out _);

        public bool Resolve(string code, out JObject type, out Dictionary<string, string> variant)
        {
            type = null;
            variant = null;
            if (string.IsNullOrEmpty(code)) return false;

            string path = StripDomain(code);
            if (known.TryGetValue(path, out var hit))
            {
                type = hit.Type;
                variant = hit.Variant;
                return true;
            }

            // The base code is everything before some dash. Try the longest prefix first,
            // because "cobblestonestairs" and "cobblestone" are different blocktypes.
            string[] parts = path.Split('-');
            for (int n = parts.Length; n >= 1; n--)
            {
                string baseCode = string.Join("-", parts.Take(n));
                if (!byBase.ContainsKey(baseCode) || expandedBases.Contains(baseCode)) continue;
                Expand(baseCode);
            }

            if (known.TryGetValue(path, out hit))
            {
                type = hit.Type;
                variant = hit.Variant;
                return true;
            }
            return false;
        }

        /// <summary>All codes of one blocktype, for "did you mean" messages.</summary>
        public IEnumerable<string> CodesOf(string baseCode)
        {
            if (!expandedBases.Contains(baseCode)) Expand(baseCode);
            return known.Keys.Where(k => k.StartsWith(baseCode + "-", StringComparison.OrdinalIgnoreCase)
                                         || k.Equals(baseCode, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Every blocktype's base code, in file order of first appearance.</summary>
        public IEnumerable<string> BaseCodes => byBase.Keys;

        /// <summary>
        /// Every code every blocktype expands to, with the blocktype and the variant values.
        /// Expands each blocktype on first use, so the first call reads them all.
        /// </summary>
        public IEnumerable<(string Code, JObject Type, Dictionary<string, string> Variant)> AllBlocks()
        {
            foreach (string b in byBase.Keys.ToList())
            {
                if (!expandedBases.Contains(b)) Expand(b);
            }
            foreach (var kv in known.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                yield return (kv.Key, kv.Value.Type, kv.Value.Variant);
            }
        }

        /// <summary>The blocktype's material for this exact code, from blockmaterial or blockmaterialByType.</summary>
        public string MaterialOf(string code)
        {
            if (!Resolve(code, out JObject type, out _)) return null;
            JToken t = ByType(type, "blockmaterial", StripDomain(code));
            // Block.BlockMaterial's own default when a blocktype says nothing.
            return t?.Type == JTokenType.String ? (string)t : "Stone";
        }

        public string EntityClassOf(string code)
        {
            if (!Resolve(code, out JObject type, out _)) return null;
            JToken t = ByType(type, "entityClass", StripDomain(code));
            return t?.Type == JTokenType.String ? (string)t : null;
        }

        public string ClassOf(string code)
        {
            if (!Resolve(code, out JObject type, out _)) return null;
            JToken t = ByType(type, "class", StripDomain(code));
            return t?.Type == JTokenType.String ? (string)t : "Block";
        }

        /// <summary>A door's width and height in blocks, from attributes.widthByType and heightByType (default 1 x 2, as BEBehaviorDoor reads them).</summary>
        public (int Width, int Height) DoorSize(string code)
        {
            if (!Resolve(code, out JObject type, out _)) return (1, 2);
            if (type.GetValue("attributes", StringComparison.OrdinalIgnoreCase) is not JObject attrs) return (1, 2);
            string path = StripDomain(code);
            JToken w = ByType(attrs, "width", path), h = ByType(attrs, "height", path);
            return (w?.Type == JTokenType.Integer ? (int)w : 1, h?.Type == JTokenType.Integer ? (int)h : 2);
        }

        public bool IsFluidLayer(string code)
        {
            if (!Resolve(code, out JObject type, out _)) return false;
            JToken t = ByType(type, "forFluidsLayer", StripDomain(code));
            if (t?.Type == JTokenType.Boolean) return (bool)t;
            // Liquids carry it through their material in practice. Water is the only one we use.
            string mat = MaterialOf(code);
            return string.Equals(mat, "Liquid", StringComparison.OrdinalIgnoreCase)
                || string.Equals(mat, "Water", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A property, honouring the propertyByType form. First matching key wins, as in the engine.</summary>
        public static JToken ByType(JObject type, string property, string codePath)
        {
            JToken byType = type.GetValue(property + "ByType", StringComparison.OrdinalIgnoreCase);
            if (byType is JObject map)
            {
                foreach (JProperty p in map.Properties())
                {
                    if (WildcardMatch(StripDomain(p.Name), codePath)) return p.Value;
                }
            }
            return type.GetValue(property, StringComparison.OrdinalIgnoreCase);
        }

        // --- variant expansion ----------------------------------------------------------

        private void Expand(string baseCode)
        {
            expandedBases.Add(baseCode);
            if (!byBase.TryGetValue(baseCode, out var types)) return;

            foreach (JObject type in types)
            {
                var multiply = new List<(string Code, List<string> States)>();
                var adds = new List<(string Code, string State)>();

                if (type.GetValue("variantgroups", StringComparison.OrdinalIgnoreCase) is JArray groups)
                {
                    foreach (JObject g in groups.OfType<JObject>())
                    {
                        string gcode = (string)g.GetValue("code", StringComparison.OrdinalIgnoreCase);
                        var states = new List<string>();
                        if (g.GetValue("states", StringComparison.OrdinalIgnoreCase) is JArray sa)
                        {
                            states.AddRange(sa.Select(s => (string)s));
                        }
                        string props = (string)g.GetValue("loadFromProperties", StringComparison.OrdinalIgnoreCase);
                        if (!string.IsNullOrEmpty(props))
                        {
                            JObject pf = LoadProperties(props);
                            if (pf == null) Notes.Add(baseCode + ": could not read worldproperties " + props);
                            else
                            {
                                gcode ??= (string)pf.GetValue("code", StringComparison.OrdinalIgnoreCase);
                                if (pf.GetValue("variants", StringComparison.OrdinalIgnoreCase) is JArray va)
                                {
                                    foreach (JToken v in va)
                                    {
                                        string s = v is JObject vo ? (string)vo.GetValue("code", StringComparison.OrdinalIgnoreCase) : (string)v;
                                        if (s != null && !states.Contains(s)) states.Add(s);
                                    }
                                }
                            }
                        }

                        string combine = ((string)g.GetValue("combine", StringComparison.OrdinalIgnoreCase) ?? "multiply").ToLowerInvariant();
                        if (combine == "add")
                        {
                            foreach (string s in states) adds.Add((gcode, s));
                        }
                        else
                        {
                            if (combine != "multiply")
                            {
                                Notes.Add(baseCode + ": variant group '" + gcode + "' uses combine '" + combine
                                    + "', read as multiply. Codes from this blocktype may be over-reported.");
                            }
                            multiply.Add((gcode, states));
                        }
                    }
                }

                var found = new List<(string Code, Dictionary<string, string> Variant)>();

                // Cartesian product of the multiply groups, in declaration order.
                var acc = new List<(List<string> Parts, Dictionary<string, string> Var)>
                {
                    (new List<string>(), new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))
                };
                foreach (var (gcode, states) in multiply)
                {
                    var next = new List<(List<string>, Dictionary<string, string>)>();
                    foreach (var (parts, v) in acc)
                    {
                        foreach (string s in states)
                        {
                            var p2 = new List<string>(parts) { s };
                            var v2 = new Dictionary<string, string>(v, StringComparer.OrdinalIgnoreCase);
                            if (gcode != null) v2[gcode] = s;
                            next.Add((p2, v2));
                        }
                    }
                    acc = next;
                }
                if (multiply.Count > 0 || adds.Count == 0)
                {
                    foreach (var (parts, v) in acc)
                    {
                        string c = parts.Count == 0 ? baseCode : baseCode + "-" + string.Join("-", parts);
                        found.Add((c, v));
                    }
                }

                // "add" states stand alone: door-crude, not door-crude-oak.
                foreach (var (gcode, s) in adds)
                {
                    var v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (gcode != null) v[gcode] = s;
                    found.Add((baseCode + "-" + s, v));
                }

                string[] skip = Patterns(type, "skipVariants");
                string[] allow = Patterns(type, "allowedVariants");

                foreach (var (c, v) in found)
                {
                    if (skip.Any(p => WildcardMatch(p, c))) continue;
                    if (allow.Length > 0 && !allow.Any(p => WildcardMatch(p, c))) continue;
                    known[c] = (type, v);
                }
            }
        }

        private static string[] Patterns(JObject type, string name)
        {
            return type.GetValue(name, StringComparison.OrdinalIgnoreCase) is JArray a
                ? a.Select(x => StripDomain((string)x)).Where(x => x != null).ToArray()
                : Array.Empty<string>();
        }

        private readonly Dictionary<string, JObject> propsCache = new(StringComparer.OrdinalIgnoreCase);

        private JObject LoadProperties(string name)
        {
            if (propsCache.TryGetValue(name, out JObject c)) return c;
            JObject found = null;
            foreach (string domain in new[] { "survival", "game" })
            {
                string f = Path.Combine(AssetsRoot, domain, "worldproperties", name.Replace('/', Path.DirectorySeparatorChar) + ".json");
                if (File.Exists(f)) { found = TryParseObject(f); break; }
            }
            propsCache[name] = found;
            return found;
        }

        public IEnumerable<string> PropertyStates(string name)
        {
            JObject pf = LoadProperties(name);
            if (pf?.GetValue("variants", StringComparison.OrdinalIgnoreCase) is not JArray va) yield break;
            foreach (JToken v in va)
            {
                string s = v is JObject vo ? (string)vo.GetValue("code", StringComparison.OrdinalIgnoreCase) : (string)v;
                if (s != null) yield return s;
            }
        }

        // --- helpers ----------------------------------------------------------------------

        public static string StripDomain(string code)
        {
            if (code == null) return null;
            int i = code.IndexOf(':');
            return i >= 0 ? code.Substring(i + 1) : code;
        }

        /// <summary>The engine's WildcardUtil: "*" globs, a leading "@" is a regex.</summary>
        public static bool WildcardMatch(string pattern, string text)
        {
            if (pattern == null || text == null) return false;
            if (pattern.StartsWith("@"))
            {
                return Regex.IsMatch(text, "^" + pattern.Substring(1) + "$", RegexOptions.IgnoreCase);
            }
            if (!pattern.Contains('*')) return string.Equals(pattern, text, StringComparison.OrdinalIgnoreCase);
            string rx = "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$";
            return Regex.IsMatch(text, rx, RegexOptions.IgnoreCase);
        }

        public static JToken TryParse(string file)
        {
            try
            {
                using var reader = new JsonTextReader(new StringReader(File.ReadAllText(file)));
                return JToken.ReadFrom(reader, Lenient);
            }
            catch
            {
                return null;
            }
        }

        public static JObject TryParseObject(string file) => TryParse(file) as JObject;

        public static JToken ParseText(string text)
        {
            using var reader = new JsonTextReader(new StringReader(text));
            return JToken.ReadFrom(reader, Lenient);
        }
    }
}

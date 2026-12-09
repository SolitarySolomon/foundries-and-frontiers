using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace BlueprintForge
{
    /// <summary>
    /// Loads every schematic in the mod's folder the way BuildingCatalogue does and reports
    /// what the mod would make of it.
    ///
    /// Same steps, same order: GetMany's ".json" filter, the case-insensitive code strip,
    /// the duplicate-name check, BlockSchematic.LoadFromString (the engine's own parser, so
    /// a malformed file fails here exactly as it would in game), the manifest lookup, then
    /// the Cost walk: key 0 skipped, codes through the file's own BlockCodes table, meta-
    /// and filler blocks skipped, only as far as both Indices and BlockIds reach.
    ///
    /// On top of that it checks what the loader takes on trust and the README asks for:
    /// a manifest entry for each file and a file for each entry, culture and trade names
    /// that exist, a bed in housing, the right station in a workshop, door block entities
    /// that decode, nothing in a species other than oak or granite.
    /// </summary>
    public class Checker
    {
        private readonly GameAssets game;
        private readonly Pricer pricer;
        private readonly string modAssets;
        private readonly string repoRoot;

        public int Errors;
        public int Warnings;
        private readonly StringBuilder report = new();

        public Checker(string repoRoot, GameAssets game)
        {
            this.repoRoot = repoRoot;
            this.game = game;
            modAssets = Path.Combine(repoRoot, "assets", "foundriesfrontiers");
            pricer = new Pricer(modAssets, game);
            catalogue = new BlockCatalogue(game, Program.EngineClassesFile(repoRoot));
            decorBySpec = LoadDecor();
        }

        private readonly BlockCatalogue catalogue;
        private readonly Dictionary<string, HashSet<string>> decorBySpec;

        /// <summary>For each spec's code, the palette blocks it marks "decor": true.</summary>
        private Dictionary<string, HashSet<string>> LoadDecor()
        {
            var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            string dir = Path.Combine(repoRoot, "tools", "BlueprintForge", "specs");
            if (!Directory.Exists(dir)) return map;
            foreach (string f in Directory.GetFiles(dir, "*.json"))
            {
                JObject spec;
                try { spec = GameAssets.ParseText(File.ReadAllText(f)) as JObject; } catch { continue; }
                if (spec == null) continue;
                string code = (string)spec["code"] ?? Path.GetFileNameWithoutExtension(f);
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (JProperty p in (spec["palette"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                    if (p.Value is JObject o && (bool?)o["decor"] == true && o["block"] != null)
                        set.Add(GameAssets.StripDomain((string)o["block"]));
                map[code] = set;
            }
            return map;
        }

        public string Report => report.ToString();

        private void Line(string s = "") => report.AppendLine(s);
        private void Error(string s) { Errors++; Line("  ERROR " + s); }
        private void Warn(string s) { Warnings++; Line("  warn  " + s); }

        public void Run()
        {
            string folder = Path.Combine(modAssets, "worldgen", "schematics");
            var manifests = LoadManifests(out bool manifestOk);
            HashSet<string> cultures = LoadCultures();
            HashSet<string> trades = LoadTrades();
            HashSet<string> needs = new(StringComparer.OrdinalIgnoreCase) { "Housing", "Workshop", "Storage", "Amenity", "Defence", "Civic" };
            var stations = LoadStations();

            // GetMany recurses and the loader keeps only names ending .json, case-insensitively.
            var files = Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                    .Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList()
                : new List<string>();

            Line("Schematics in " + Rel(folder) + ": " + files.Count);
            Line("Manifest entries in config/buildings.json: " + manifests.Count + (manifestOk ? "" : " (FILE DID NOT PARSE)"));
            Line();

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var summary = new List<string>();

            foreach (string file in files)
            {
                // Asset names are lowercased at construction, so the code is too.
                string code = Path.GetFileName(file);
                code = code.Substring(0, code.Length - 5).ToLowerInvariant();

                Line("== " + code + "  (" + Rel(file) + ")");
                if (!seen.Add(code))
                {
                    Error("there is more than one schematic called " + code + "; the loader keeps the first");
                    continue;
                }

                string error = null;
                BlockSchematic s = BlockSchematic.LoadFromString(File.ReadAllText(file), ref error);
                if (s == null)
                {
                    Error("would not load: " + (string.IsNullOrEmpty(error) ? "parsed to nothing" : error));
                    continue;
                }

                manifests.TryGetValue(code, out JObject m);
                if (m == null) Error("has no entry in config/buildings.json (the loader would make it Housing, tier 0, every culture; ledger E6)");

                CheckOne(code, s, m, cultures, trades, needs, stations, summary);
                Line();
            }

            foreach (string code in manifests.Keys.Where(k => !seen.Contains(k)))
            {
                Line("== manifest entry " + code);
                Error("names a schematic that does not exist (" + code + ".json)");
                Line();
            }

            Line("Summary  (cost from the offline pricer; /ff buildings in game is authoritative)");
            Line(string.Format("  {0,-16} {1,-9} {2,-5} {3,-9} {4,6} {5,8}  {6}", "code", "need", "tier", "size", "blocks", "unpriced", "cost"));
            foreach (string s in summary) Line("  " + s);
            Line();
            Line("Errors: " + Errors + "   Warnings: " + Warnings);
            if (game.Notes.Count > 0)
            {
                Line();
                Line("Notes on reading the game assets:");
                foreach (string n in game.Notes.Distinct()) Line("  " + n);
            }
        }

        private void CheckOne(string code, BlockSchematic s, JObject m, HashSet<string> cultures, HashSet<string> trades,
            HashSet<string> needs, List<(string Frag, string Trade)> stations, List<string> summary)
        {
            // Every BlockCodes entry, as LoadMetaInformationAndValidate warns about.
            foreach (var kv in s.BlockCodes)
            {
                if (!game.Exists(kv.Value.ToString())) Error("block code " + kv.Value + " is not a block in this install; it would turn into air");
                else if (game.Resolve(kv.Value.ToString(), out _, out var variant))
                {
                    var mres = new Generator.Result();
                    Generator.CheckMaterialContract(kv.Value.ToString(), variant, game, mres);
                    foreach (string e in mres.Errors) Error(e);
                }
            }

            List<int> ids = s.BlockIds ?? new List<int>();

            // LoadMetaInformationAndValidate looks every id up in BlockCodes, key 0 included,
            // and a missing one throws, so the catalogue rejects the whole file.
            foreach (int k in ids.Distinct())
                if (!s.BlockCodes.ContainsKey(k)) Error("block id " + k + " is not in BlockCodes; the loader would reject the whole file");
            BlockPos[] offsets = s.GetJustPositions(new BlockPos(0, 0, 0, 0));
            int n = Math.Min(ids.Count, offsets?.Length ?? 0);
            if (offsets == null || offsets.Length != ids.Count)
                Error("unpacked " + (offsets?.Length ?? 0) + " positions for " + ids.Count + " blocks");

            var bill = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var cost = new float[Pricer.Pools.Length];
            int solid = 0, unpriced = 0, beds = 0;
            var stationTrades = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var occupied = new Dictionary<(int, int, int), string>();
            int maxX = 0, maxY = 0, maxZ = 0;

            for (int i = 0; i < n; i++)
            {
                int key = ids[i];
                if (key == 0) continue;
                if (!s.BlockCodes.TryGetValue(key, out AssetLocation loc) || loc == null) continue;
                string full = loc.ToString();
                if (!game.Exists(full)) continue;
                string path = loc.Path;
                if (path.StartsWith("meta-")) continue;

                BlockPos o = offsets[i];
                maxX = Math.Max(maxX, o.X); maxY = Math.Max(maxY, o.Y); maxZ = Math.Max(maxZ, o.Z);
                bool fluid = game.IsFluidLayer(full);
                var slot = (o.X, o.Y * 2 + (fluid ? 1 : 0), o.Z);
                if (occupied.TryGetValue(slot, out string had)) Error("two blocks at " + o + ": " + had + " and " + full);
                occupied[slot] = full;

                solid++;
                string shortCode = loc.ToShortString();
                bill.TryGetValue(shortCode, out int c);
                bill[shortCode] = c + 1;

                Pricer.Price p = pricer.CostOf(full);
                if (p.Priced) cost[p.Pool] += p.Value; else unpriced++;

                if (path.Contains("bed") && path.Contains("-head-")) beds++;
                string bestFrag = null, bestTrade = null;
                foreach (var (frag, trade) in stations)
                    if ((bestFrag == null || frag.Length > bestFrag.Length) && path.Contains(frag)) { bestFrag = frag; bestTrade = trade; }
                if (bestTrade != null) stationTrades.Add(bestTrade);
                if (path.Contains("storehouse") || loc.Domain == "foundriesfrontiers") Error(full + " is the mod's own block; a village places its storehouse itself");
            }

            // Whether it stands up as drawn, judged by what each block really is (BlockCatalogue).
            // Runs on hand exports too, which have no spec and so no decor list.
            var structural = occupied.Where(kv => kv.Key.Item2 % 2 == 0)
                .ToDictionary(kv => (kv.Key.Item1, kv.Key.Item2 / 2, kv.Key.Item3), kv => kv.Value);
            decorBySpec.TryGetValue(code, out HashSet<string> decor);
            foreach (var p in Structure.Check(structural, catalogue, decor))
                Error(Structure.Describe(p, c => "layer " + c.Y + " row " + c.Z + " col " + c.X));
            if (!catalogue.HasEngineClasses)
                Warn("catalogue/engine-classes.json is missing, so blocks whose class breaks when unsupported were not checked");

            if (s.SizeX != maxX + 1 || s.SizeY != maxY + 1 || s.SizeZ != maxZ + 1)
                Warn("declared size " + s.SizeX + "x" + s.SizeY + "x" + s.SizeZ + " but blocks span " + (maxX + 1) + "x" + (maxY + 1) + "x" + (maxZ + 1));

            // Block entities: each must sit on a block that has one, and must decode. The
            // rotation pass indexes BlocksUnpacked by the entity's position and throws on a miss.
            foreach (var be in s.BlockEntities)
            {
                uint k = be.Key;
                int x = (int)(k & 0x3FF), y = (int)((k >> 20) & 0x3FF), z = (int)((k >> 10) & 0x3FF);
                if (!occupied.TryGetValue((x, y * 2, z), out string on))
                {
                    Error("block entity at " + x + "," + y + "," + z + " has no block under it; rotating this schematic would throw");
                    continue;
                }
                if (game.EntityClassOf(on) == null) Warn("block entity at " + x + "," + y + "," + z + " is on " + on + ", which has no entity class");
                try
                {
                    TreeAttribute t = s.DecodeBlockEntityData(be.Value);
                    string bc = t.GetString("blockCode");
                    string extra = t.HasAttribute("rotateYRad") ? ", rotateYRad " + t.GetFloat("rotateYRad").ToString("0.####") : "";
                    Line("  entity " + on.Replace("game:", "") + " at " + x + "," + y + "," + z + extra);
                    if (bc != null && !game.Exists(bc)) Error("block entity names blockCode " + bc + ", which is not a block");
                }
                catch (Exception e)
                {
                    Error("block entity at " + x + "," + y + "," + z + " does not decode: " + e.Message);
                }
            }

            // Doors carry their facing in the entity. A door without one hangs at angle 0
            // in every village and never turns with the building.
            foreach (var kv in occupied.Where(kv => GameAssets.StripDomain(kv.Value).StartsWith("door-")))
            {
                var (x, y2, z) = kv.Key;
                uint idx = (uint)(((y2 / 2) << 20) | (z << 10) | x);
                if (!s.BlockEntities.ContainsKey(idx)) Warn("door at " + x + "," + (y2 / 2) + "," + z + " has no block entity data, so it will not turn with the building");
            }

            // --- blank sides (D3a) -----------------------------------------------------------
            // A side the manifest calls blank is one another house may be built hard against,
            // so it must have no way through: no door, shutter, window or hatch as the first thing
            // seen from that side, at any depth, and no hole that looks into the building. Sides that are blank but
            // not declared are listed, so a culture's row houses can be found rather than guessed.
            var declaredBlank = new HashSet<string>(((m?["blankSides"] as JArray)?.Select(x => ((string)x ?? "").ToLowerInvariant())
                                                     ?? Enumerable.Empty<string>()), StringComparer.Ordinal);
            var blankFound = new List<string>();
            foreach (string side in new[] { "north", "east", "south", "west" })
            {
                string why = BlankSideProblem(structural, s.SizeX, s.SizeY, s.SizeZ, side);
                if (declaredBlank.Contains(side))
                {
                    if (why != null) Error("manifest calls the " + side + " side blank but " + why);
                }
                else if (why == null) blankFound.Add(side);
            }
            foreach (string d in declaredBlank)
                if (d != "north" && d != "east" && d != "south" && d != "west") Error("blankSides '" + d + "' is not north, east, south or west");
            if (blankFound.Count > 0) Line("  blank but not declared: " + string.Join(", ", blankFound));

            // The front is the side siting turns to the street. A building with a door whose
            // front side has no way in would be put up with its back to the street.
            string front = ((string)m?["front"] ?? "north").ToLowerInvariant();
            if (front != "north" && front != "east" && front != "south" && front != "west")
                Error("manifest front '" + front + "' is not north, east, south or west");
            else if (structural.Values.Any(c => GameAssets.StripDomain(c).StartsWith("door-"))
                     && !FrontHasWayIn(BlankSideProblem(structural, s.SizeX, s.SizeY, s.SizeZ, front)))
                Error("manifest front is " + front + " but there is no way in on that side; siting would turn its back to the street");
            // A door seen from that side, or an open way through (a gate into a court). A
            // shutter on the front is not a way in.

            // --- manifest ----------------------------------------------------------------
            string need = (string)m?["need"] ?? "Housing";
            int tier = (int?)m?["tier"] ?? 0;
            if (m != null)
            {
                if (!needs.Contains(need)) Error("manifest need '" + need + "' is not one of " + string.Join(", ", needs) + "; one bad enum spelling disables every building (ledger E12)");
                if (tier < 0 || tier > 5) Error("manifest tier " + tier + " is outside 0 to 5");
                string houses = (string)m["houses"];
                if (houses != null && !trades.Contains(houses)) Error("manifest houses '" + houses + "' is not a trade");
                foreach (string c in (m["cultures"] as JArray)?.Select(x => (string)x) ?? Enumerable.Empty<string>())
                    if (!cultures.Contains(c)) Error("manifest culture '" + c + "' does not exist; known: " + string.Join(", ", cultures));

                if (need.Equals("Housing", StringComparison.OrdinalIgnoreCase) && beds == 0)
                    Error("housing with no bed head; population growth is gated on beds");
                if (need.Equals("Workshop", StringComparison.OrdinalIgnoreCase))
                {
                    if (houses == null) Error("a workshop must say which trade it houses");
                    else if (!stationTrades.Contains(houses))
                        Error("a workshop for " + houses + " with no " + houses + " station in it; stations here serve: "
                              + (stationTrades.Count == 0 ? "nothing" : string.Join(", ", stationTrades)));
                }
            }

            if (s.SizeX > 15 || s.SizeZ > 15) Warn("larger than 15 across; siting needs ground flat across the whole footprint");
            if (s.SizeX % 2 == 0 || s.SizeZ % 2 == 0) Warn("an even side (" + s.SizeX + "x" + s.SizeZ + ") leaves the middle ambiguous when the building is turned");

            // --- report ------------------------------------------------------------------
            Line("  size " + s.SizeX + " x " + s.SizeY + " x " + s.SizeZ + " (x, y, z)   game version " + s.GameVersion
                 + "   layout blocks " + solid + "   beds " + beds
                 + (stationTrades.Count > 0 ? "   stations for " + string.Join(", ", stationTrades) : ""));
            Line("  bill of blocks:");
            foreach (var kv in bill)
            {
                Pricer.Price p = pricer.CostOf("game:" + kv.Key);
                string how = p.Priced
                    ? (p.Value.ToString("0.###") + " " + Pricer.Pools[p.Pool] + " each, from " + p.Source + (p.Detail != null ? " (" + p.Detail + ")" : ""))
                    : "UNPRICED" + (p.Detail != null ? " (material " + p.Detail + ")" : "");
                Line(string.Format("    {0,4} x {1,-42} {2}", kv.Value, kv.Key, how));
            }
            string costLine = CostLine(cost);
            Line("  ledger cost: " + costLine + (unpriced > 0 ? "   (" + unpriced + " block(s) unpriced)" : ""));

            summary.Add(string.Format("{0,-16} {1,-9} {2,-5} {3,-9} {4,6} {5,8}  {6}",
                code, need, tier, s.SizeX + "x" + s.SizeY + "x" + s.SizeZ, solid, unpriced, costLine));
        }

        /// <summary>
        /// Null if this side of the building has no way through, else what is in the way of
        /// calling it blank. North is row 0, east the last column.
        /// </summary>
        internal static string BlankSideProblem(Dictionary<(int, int, int), string> blocks, int sx, int sy, int sz, string side)
        {
            bool alongX = side == "east" || side == "west";
            int depth = alongX ? sx : sz;     // how far inward a line runs
            int across = alongX ? sz : sx;    // how many lines per layer

            (int, int, int) At(int line, int y, int p)
            {
                switch (side)
                {
                    case "north": return (line, y, p);
                    case "south": return (line, y, sz - 1 - p);
                    case "west": return (p, y, line);
                    default: return (sx - 1 - p, y, line);
                }
            }

            static bool Opening(string code)
            {
                string c = GameAssets.StripDomain(code);
                return c.Contains("door") || c.Contains("shutter") || c.Contains("window") || c.Contains("glass")
                    || c.Contains("trapdoor") || c.Contains("gate") || c.Contains("hatch");
            }

            for (int y = 0; y < sy; y++)
            {
                var first = new int[across];
                int wall = int.MaxValue;
                for (int line = 0; line < across; line++)
                {
                    first[line] = -1;
                    for (int p = 0; p < depth; p++)
                    {
                        if (!blocks.TryGetValue(At(line, y, p), out string code)) continue;
                        // The first thing a line meets, however deep: a door at the end of a
                        // passage is still a way in.
                        if (Opening(code)) return "it has " + GameAssets.StripDomain(code) + " at layer " + y + ", " + p + " in from the face";
                        first[line] = p;
                        break;
                    }
                    if (first[line] >= 0) wall = Math.Min(wall, first[line]);
                }
                if (wall == int.MaxValue) continue;
                // A line that runs right through is sky beside a roof, not a hole. A line that
                // gets well past the wall before it meets anything is looking into the room.
                for (int line = 0; line < across; line++)
                    if (first[line] > wall + 2) return "there is a hole in it at layer " + y + ", " + (alongX ? "row " : "column ") + line;
            }
            return null;
        }

        private static bool FrontHasWayIn(string problem)
            => problem != null && (problem.Contains("has door-") || problem.StartsWith("there is a hole"));

        public static string CostLine(float[] cost)
        {
            var parts = new List<string>();
            for (int i = 0; i < cost.Length; i++)
                if (cost[i] > 0.01f) parts.Add(cost[i].ToString("0.#") + " " + Pricer.Pools[i]);
            return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
        }

        // --- the mod's own config, read as the mod reads it ----------------------------------

        private Dictionary<string, JObject> LoadManifests(out bool ok)
        {
            var found = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
            ok = false;
            string f = Path.Combine(modAssets, "config", "buildings.json");
            if (!File.Exists(f)) { Error("config/buildings.json is missing"); return found; }
            JArray arr;
            try { arr = GameAssets.ParseText(File.ReadAllText(f)) as JArray; }
            catch (Exception e) { Error("config/buildings.json would not parse: " + e.Message); return found; }
            if (arr == null) { Error("config/buildings.json is not a list"); return found; }
            ok = true;
            foreach (JObject o in arr.OfType<JObject>())
            {
                string code = (string)o["code"];
                if (string.IsNullOrWhiteSpace(code)) { Error("a manifest entry has no code"); continue; }
                if (found.ContainsKey(code)) Error("manifest lists " + code + " twice; the last one wins");
                found[code] = o;
            }

            // The generator's own entries, for buildings that config/buildings.json does
            // not list yet. Checked as if they were there, and each one is called out,
            // because until it is pasted in the loader treats that schematic as E6 does.
            string frag = Program.ManifestFragment(repoRoot);
            if (File.Exists(frag) && GameAssets.TryParse(frag) is JArray extra)
            {
                foreach (JObject o in extra.OfType<JObject>())
                {
                    string code = (string)o["code"];
                    if (string.IsNullOrWhiteSpace(code) || found.ContainsKey(code)) continue;
                    Warn(code + ": manifest entry is only in tools/BlueprintForge/manifest-entries.json. "
                         + "Paste it into config/buildings.json before shipping, or the loader treats it as an "
                         + "unlisted schematic (ledger E6).");
                    found[code] = o;
                }
            }
            return found;
        }

        private HashSet<string> LoadCultures()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string dir = Path.Combine(modAssets, "config", "cultures");
            if (!Directory.Exists(dir)) return set;
            foreach (string f in Directory.GetFiles(dir, "*.json"))
            {
                string name = Path.GetFileNameWithoutExtension(f);
                if (name.StartsWith("_")) continue;
                string code = (string)(GameAssets.TryParseObject(f)?["code"]) ?? name;
                set.Add(code);
            }
            return set;
        }

        /// <summary>The trade names, read out of the mod's own enum so this cannot drift.</summary>
        private HashSet<string> LoadTrades()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string f = Path.Combine(repoRoot, "src", "Entity", "EnumTrade.cs");
            if (!File.Exists(f)) return set;
            string src = File.ReadAllText(f);
            Match body = Regex.Match(src, @"enum\s+EnumTrade\s*\{(?<b>[^}]*)\}");
            foreach (Match m in Regex.Matches(body.Groups["b"].Value, @"(?m)^\s*(?<n>[A-Z]\w*)\s*="))
                set.Add(m.Groups["n"].Value);
            return set;
        }

        private List<(string, string)> LoadStations()
        {
            var list = new List<(string, string)>();
            JObject fac = GameAssets.TryParseObject(Path.Combine(modAssets, "config", "facilities.json"));
            foreach (JProperty p in (fac?["workstations"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                list.Add((p.Name.ToLowerInvariant(), (string)p.Value));
            return list;
        }

        private string Rel(string path) => Path.GetRelativePath(repoRoot, path).Replace('\\', '/');
    }
}

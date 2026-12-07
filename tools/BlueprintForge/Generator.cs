using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace BlueprintForge
{
    /// <summary>
    /// Turns one readable spec into one WorldEdit schematic.
    ///
    /// The spec is a stack of text grids, bottom layer first. Each grid is drawn as seen
    /// from above with NORTH AT THE TOP: the first row is the smallest Z, the first column
    /// the smallest X. That is the same orientation every blueprint in this mod must face,
    /// so the front wall of a building is the top row of its grids.
    ///
    /// The output is built on the engine's own BlockSchematic class and written with the
    /// same serializer its Save method uses, so the file is the format /we export writes
    /// rather than an imitation of it.
    /// </summary>
    public static class Generator
    {
        /// <summary>Above a door, the engine places this filler so the upper half is solid.</summary>
        private const string DoorUpperPart = "game:multiblock-monolithic-0-p1-0";

        public class Result
        {
            public string Code;
            public BlockSchematic Schematic;
            public JObject Manifest;
            public readonly List<string> Errors = new();
            public readonly List<string> Warnings = new();
            /// <summary>Codes the spec marks "decor": true, exempt from the course rule.</summary>
            public readonly HashSet<string> Decor = new(StringComparer.OrdinalIgnoreCase);
        }

        private class Cell
        {
            public int X, Y, Z;
            public string Code;          // full code with domain
            public bool Fluid;
            public string DoorFacing;    // set on the lower half of a door
        }

        public static Result Build(string specPath, GameAssets game) => Build(specPath, game, null);

        public static Result Build(string specPath, GameAssets game, BlockCatalogue catalogue)
        {
            var res = new Result();
            JObject spec;
            try
            {
                spec = GameAssets.ParseText(File.ReadAllText(specPath)) as JObject;
            }
            catch (Exception e)
            {
                res.Errors.Add("would not parse: " + e.Message);
                return res;
            }
            if (spec == null) { res.Errors.Add("is not a JSON object"); return res; }

            res.Code = (string)spec["code"] ?? Path.GetFileNameWithoutExtension(specPath);
            res.Manifest = spec["manifest"] as JObject;

            // --- palette ----------------------------------------------------------------
            var palette = new Dictionary<char, JToken>();
            if (spec["palette"] is JObject pal)
            {
                foreach (JProperty p in pal.Properties())
                {
                    if (p.Name.Length != 1) { res.Errors.Add("palette key '" + p.Name + "' must be one character"); continue; }
                    palette[p.Name[0]] = p.Value;
                }
            }

            // --- layers -----------------------------------------------------------------
            var grids = new List<string[]>();
            if (spec["layers"] is not JArray layers) { res.Errors.Add("has no layers"); return res; }
            foreach (JToken layer in layers)
            {
                string[] rows;
                int repeat = 1;
                if (layer is JArray ra) rows = ra.Select(r => (string)r).ToArray();
                else if (layer is JObject lo)
                {
                    rows = (lo["rows"] as JArray)?.Select(r => (string)r).ToArray() ?? Array.Empty<string>();
                    repeat = (int?)lo["repeat"] ?? 1;
                    if (repeat < 1) { res.Errors.Add("a layer has repeat " + repeat + "; it must be 1 or more"); continue; }
                }
                else { res.Errors.Add("a layer is neither a list of rows nor an object"); continue; }
                if (rows.Length == 0) { res.Errors.Add("layer " + grids.Count + " has no rows"); continue; }
                for (int i = 0; i < repeat; i++) grids.Add(rows);
            }

            if (grids.Count == 0) { res.Errors.Add("has no layers"); return res; }
            int depth = grids.Count == 0 ? 0 : grids.Max(g => g.Length);
            int width = grids.Count == 0 ? 0 : grids.Max(g => g.Max(r => r?.Length ?? 0));
            for (int y = 0; y < grids.Count; y++)
            {
                if (grids[y].Length != depth)
                    res.Errors.Add("layer " + y + " has " + grids[y].Length + " rows, others have " + depth);
                for (int z = 0; z < grids[y].Length; z++)
                {
                    if ((grids[y][z]?.Length ?? 0) != width)
                        res.Errors.Add("layer " + y + " row " + z + " is " + (grids[y][z]?.Length ?? 0) + " wide, expected " + width);
                }
            }
            if (res.Errors.Count > 0) return res;

            // --- cells --------------------------------------------------------------------
            var cells = new List<Cell>();
            var at = new Dictionary<(int, int, int), Cell>();

            for (int y = 0; y < grids.Count; y++)
            for (int z = 0; z < depth; z++)
            for (int x = 0; x < width; x++)
            {
                char ch = grids[y][z][x];
                if (ch == '.' || ch == ' ') continue;
                if (!palette.TryGetValue(ch, out JToken entry))
                {
                    res.Errors.Add("layer " + y + " row " + z + " col " + x + ": '" + ch + "' is not in the palette");
                    continue;
                }

                Cell c;
                if (entry is JObject eo && eo["door"] != null)
                {
                    // A door is drawn as tall as it is (heightByType, 2 for an ordinary door).
                    // The lowest cell is the door block, each one above it the multiblock
                    // part 0-pK-0 that the engine fills it with.
                    string doorCode = WithDomain((string)eo["door"]);
                    var (dw, dh) = game.DoorSize(doorCode);
                    int k = 0;
                    while (y - k - 1 >= 0 && grids[y - k - 1][z][x] == ch) k++;
                    if (k > 0)
                    {
                        if (k >= dh)
                        {
                            res.Errors.Add("door '" + ch + "' at col " + x + " row " + z + " is more than " + dh + " layers tall");
                            continue;
                        }
                        c = new Cell { X = x, Y = y, Z = z, Code = k == 1 ? DoorUpperPart : "game:multiblock-monolithic-0-p" + k + "-0" };
                    }
                    else
                    {
                        if (dw != 1)
                            res.Errors.Add(doorCode + " is " + dw + " wide; only one wide doors are supported (a gate's side parts are not generated)");
                        int run = 1;
                        while (y + run < grids.Count && grids[y + run][z][x] == ch) run++;
                        if (run < dh)
                        {
                            res.Errors.Add("door '" + ch + "' at col " + x + " row " + z + " layer " + y + " must be drawn on " + dh + " layers");
                        }
                        string facing = ((string)eo["facing"] ?? "north").ToLowerInvariant();
                        if (Facing(facing) == null) res.Errors.Add("door facing '" + facing + "' is not north, east, south or west");
                        c = new Cell { X = x, Y = y, Z = z, Code = WithDomain((string)eo["door"]), DoorFacing = facing };
                    }
                }
                else if (entry.Type == JTokenType.String)
                {
                    c = new Cell { X = x, Y = y, Z = z, Code = WithDomain((string)entry) };
                }
                else if (entry is JObject bo && bo["block"]?.Type == JTokenType.String)
                {
                    // { "block": code, "decor": true }: a small block laid in a run on purpose,
                    // a ring of stones say, exempt from the course rule.
                    c = new Cell { X = x, Y = y, Z = z, Code = WithDomain((string)bo["block"]) };
                    if ((bool?)bo["decor"] == true) res.Decor.Add(GameAssets.StripDomain(c.Code));
                }
                else
                {
                    res.Errors.Add("palette entry '" + ch + "' is neither a block code nor a door");
                    continue;
                }

                cells.Add(c);
                at[(x, y, z)] = c;
            }

            // --- every code must be a real block, in the authored materials ----------------
            foreach (string code in cells.Select(c => c.Code).Distinct())
            {
                if (!game.Resolve(code, out _, out Dictionary<string, string> variant))
                {
                    string baseGuess = GameAssets.StripDomain(code).Split('-')[0];
                    var near = game.CodesOf(baseGuess).Take(6).ToList();
                    res.Errors.Add(code + " is not a block in this install"
                        + (near.Count > 0 ? ". Some real ones: " + string.Join(", ", near) : ""));
                    continue;
                }
                CheckMaterialContract(code, variant, game, res);
            }

            foreach (Cell c in cells) c.Fluid = game.IsFluidLayer(c.Code);

            CheckBeds(cells, at, res);

            // Whether it stands up as drawn: nothing laid on a block too short to carry it,
            // no course of something too small to be one, everything that needs support has it.
            if (catalogue != null && res.Errors.Count == 0)
            {
                var solidCells = cells.Where(c => !c.Fluid).ToDictionary(c => (c.X, c.Y, c.Z), c => c.Code);
                foreach (var p in Structure.Check(solidCells, catalogue, res.Decor))
                {
                    res.Errors.Add(Structure.Describe(p, cell =>
                        "layer " + cell.Y + " row " + cell.Z + " col " + cell.X + " '" + grids[cell.Y][cell.Z][cell.X] + "'"));
                }
            }

            if (res.Errors.Count > 0) return res;
            if (cells.Count == 0) { res.Errors.Add("has no blocks"); return res; }

            // --- pack, the way BlockSchematic.Pack does ------------------------------------
            // Relative to the minimum over every non-air position, which is what an export
            // of a box with an air margin produces too.
            int minX = cells.Min(c => c.X), minY = cells.Min(c => c.Y), minZ = cells.Min(c => c.Z);
            if (minX > 0 || minY > 0 || minZ > 0)
            {
                res.Warnings.Add("the drawing has an empty margin (x" + minX + " y" + minY + " z" + minZ
                    + "); it is trimmed, as /we export would trim it");
            }

            var schematic = new BlockSchematic();
            var keyOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            // Placement order is the order of these lists, and the mod's builder places a
            // building in that order. Bottom course first, then north to south, west to east,
            // so walls rise from the ground and never hang in the air half built.
            foreach (Cell c in cells.OrderBy(c => c.Y).ThenBy(c => c.Z).ThenBy(c => c.X))
            {
                // Key 0 is skipped by the mod's own loader as "nothing", so the table starts at 1.
                if (!keyOf.TryGetValue(c.Code, out int key))
                {
                    key = keyOf.Count + 1;
                    keyOf[c.Code] = key;
                    schematic.BlockCodes[key] = new AssetLocation(c.Code);
                }

                int x = c.X - minX, y = c.Y - minY, z = c.Z - minZ;
                uint index = (uint)((y << 20) | (z << 10) | x);
                schematic.Indices.Add(index);
                schematic.BlockIds.Add(key);

                schematic.SizeX = Math.Max(schematic.SizeX, x + 1);
                schematic.SizeY = Math.Max(schematic.SizeY, y + 1);
                schematic.SizeZ = Math.Max(schematic.SizeZ, z + 1);

                if (c.DoorFacing != null)
                {
                    schematic.BlockEntities[index] = DoorEntity(schematic, c.Code, x, y, z, c.DoorFacing);
                }
            }

            res.Schematic = schematic;
            return res;
        }

        /// <summary>
        /// The tree a door's block entity exports, as BEBehaviorDoor.ToTreeAttributes writes it.
        ///
        /// A door has no facing in its block code. Which way it hangs lives in this entity as
        /// rotateYRad, and the schematic rotation turns it through IRotatable.OnTransformed.
        /// Without this entry every door would hang at the default angle in every village.
        ///
        /// The angle is the one BEBehaviorDoor.getRotateYRad gives a player standing on the
        /// facing side and placing it: atan2(dx, dz) rounded to a quarter turn.
        /// </summary>
        private static string DoorEntity(BlockSchematic s, string code, int x, int y, int z, string facing)
        {
            float rad = facing switch
            {
                "north" => (float)Math.PI,         // player at smaller Z: atan2(0, -1)
                "south" => 0f,                      // atan2(0, +1)
                "east" => (float)(Math.PI / 2),     // atan2(+1, 0)
                "west" => (float)(-Math.PI / 2),    // atan2(-1, 0)
                _ => 0f
            };

            var tree = new TreeAttribute();
            tree.SetInt("posx", x);
            tree.SetInt("posy", y);
            tree.SetInt("posz", z);
            tree.SetString("blockCode", new AssetLocation(code).ToShortString());
            tree.SetFloat("rotateYRad", rad);
            // Open. Nothing in the mod opens a door: the pathfinder plans straight
            // through door cells, and a closed door has a real collision box, so a
            // villager walked into it, failed as stuck, and never reached the bed behind
            // it. Every house with a door was unsleepable.
            tree.SetBool("opened", true);
            tree.SetBool("invertHandles", false);
            return s.StringEncodeTreeAttribute(tree);
        }

        /// <summary>
        /// The blueprint material contract: oak and granite, nothing else. MaterialRemap only
        /// swaps the "wood" and "rock" variant groups, so a species anywhere else in a code
        /// (slantedroofing-pine, say) is a hardcoded species the remap will never touch.
        /// </summary>
        internal static void CheckMaterialContract(string code, Dictionary<string, string> variant, GameAssets game, Result res)
        {
            foreach (var kv in variant)
            {
                bool woodGroup = kv.Key.Equals("wood", StringComparison.OrdinalIgnoreCase);
                bool rockGroup = kv.Key.Equals("rock", StringComparison.OrdinalIgnoreCase);

                if (woodGroup && !kv.Value.Equals("oak", StringComparison.OrdinalIgnoreCase))
                    res.Errors.Add(code + " is " + kv.Value + ". Blueprints are authored in oak only.");
                else if (rockGroup && !kv.Value.Equals("granite", StringComparison.OrdinalIgnoreCase))
                    res.Errors.Add(code + " is " + kv.Value + ". Blueprints are authored in granite only.");
                else if (!woodGroup && !rockGroup
                         && (game.WoodSpecies.Contains(kv.Value) || game.RockTypes.Contains(kv.Value)))
                    res.Errors.Add(code + " names '" + kv.Value + "' in its '" + kv.Key
                        + "' group, which the material remap does not swap. Use a block with a wood or rock variant group.");
            }
        }

        /// <summary>
        /// A bed is two blocks. BlockBed.TryPlaceBlock puts the head one step along the
        /// player's facing from the feet and gives both halves the opposite side code, so
        /// the feet of a bed with side S are one step toward S from its head.
        /// </summary>
        private static void CheckBeds(List<Cell> cells, Dictionary<(int, int, int), Cell> at, Result res)
        {
            foreach (Cell c in cells)
            {
                string path = GameAssets.StripDomain(c.Code);
                if (!path.StartsWith("bed-")) continue;
                string[] parts = path.Split('-');
                if (parts.Length != 4) continue;
                string material = parts[1], part = parts[2], side = parts[3];
                var d = Facing(side);
                if (d == null) continue;

                (int, int, int) other = part == "head"
                    ? (c.X + d.Value.dx, c.Y, c.Z + d.Value.dz)
                    : (c.X - d.Value.dx, c.Y, c.Z - d.Value.dz);
                string want = "bed-" + material + "-" + (part == "head" ? "feet" : "head") + "-" + side;

                if (!at.TryGetValue(other, out Cell o) || GameAssets.StripDomain(o.Code) != want)
                {
                    res.Errors.Add(path + " at col " + c.X + " row " + c.Z + " layer " + c.Y
                        + " needs " + want + " at col " + other.Item1 + " row " + other.Item3);
                }
            }
        }

        public static (int dx, int dz)? Facing(string f) => f switch
        {
            "north" => (0, -1),
            "south" => (0, 1),
            "east" => (1, 0),
            "west" => (-1, 0),
            _ => null
        };

        private static string WithDomain(string code)
        {
            if (string.IsNullOrEmpty(code)) return code;
            return code.Contains(':') ? code : "game:" + code;
        }

        /// <summary>Exactly what BlockSchematic.Save writes.</summary>
        public static string Serialize(BlockSchematic s) => JsonConvert.SerializeObject(s, Formatting.None);
    }
}

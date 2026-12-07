using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BlueprintForge
{
    /// <summary>
    /// Writes catalogue/blockcatalogue.json: every block code in the install, grouped by
    /// blocktype, with what BlockCatalogue read about it.
    /// </summary>
    public static class CatalogueWriter
    {
        public static JObject ToJson(BlockCatalogue.Info i)
        {
            bool unitCube = i.Collision.Count == 1 && i.Collision[0].SequenceEqual(new double[] { 0, 0, 0, 1, 1, 1 });
            var o = new JObject
            {
                ["kind"] = i.Kind,
                ["fullSolidCube"] = i.FullSolidCube,
                ["box"] = i.Box == null ? null : new JArray(i.Box.Select(v => (object)Math.Round(v, 3))),
                ["fill"] = i.Fill,
                ["topFill"] = i.TopFill,
                ["bottomFill"] = i.BottomFill,
                ["sideSolid"] = Sides(i.SideSolid),
                ["sideOpaque"] = Sides(i.SideOpaque),
                // "cube" is the engine's default unit box; [] is none.
                ["collision"] = unitCube ? "cube" : new JArray(i.Collision.Select(b => new JArray(b.Select(v => (object)v)))),
                ["standHeight"] = i.Standable ? i.StandHeight : null,
                ["material"] = i.Material,
                ["drawType"] = i.DrawType,
            };
            if (i.NeedsSupport != null) o["needsSupport"] = i.NeedsSupport;
            if (i.SupportFaces.Count > 0) o["supportFaces"] = new JArray(i.SupportFaces);
            if (i.AttachSides.Count > 0) o["attachSides"] = new JArray(i.AttachSides);
            if (i.Falls) o["falls"] = true;
            if (i.EntityClass != null) o["blockEntity"] = i.EntityClass;
            if (i.Class != "Block") o["class"] = i.Class;
            if (i.Shape != null) o["shape"] = i.Shape;
            if (i.ShapeRotation != null) o["shapeRotation"] = new JArray(i.ShapeRotation.Select(v => (object)v));
            if (i.Behaviors.Count > 0) o["behaviors"] = new JArray(i.Behaviors);
            if (i.TopTexture != null) o["topTexture"] = i.TopTexture;
            if (i.SideTexture != null && i.SideTexture != i.TopTexture) o["sideTexture"] = i.SideTexture;
            if (i.Textures.Count > 0) o["textures"] = JObject.FromObject(i.Textures);
            if (i.InCreativeInventory) o["creative"] = true;
            if (i.Unknown.Count > 0) o["unknown"] = new JArray(i.Unknown.Distinct());
            return o;
        }

        /// <summary>Six booleans as one compact string, north east south west up down: "NESWUD", a dash for false.</summary>
        private static string Sides(bool[] s)
        {
            const string letters = "NESWUD";
            return new string(Enumerable.Range(0, 6).Select(k => s[k] ? letters[k] : '-').ToArray());
        }

        public static int Write(BlockCatalogue cat, GameAssets game, string outFile)
        {
            var byBase = new SortedDictionary<string, JObject>(StringComparer.Ordinal);
            int n = 0;
            foreach (BlockCatalogue.Info i in cat.All())
            {
                string b = i.BaseCode ?? i.Code;
                if (!byBase.TryGetValue(b, out JObject bt))
                {
                    byBase[b] = bt = new JObject { ["file"] = i.File, ["textureSets"] = new JArray(), ["codes"] = new JObject() };
                }
                JObject e = ToJson(i);
                // Codes of one blocktype mostly share a texture map; keep each distinct one once.
                if (e["textures"] is JObject tm)
                {
                    var sets = (JArray)bt["textureSets"];
                    int idx = -1;
                    for (int k = 0; k < sets.Count; k++) if (JToken.DeepEquals(sets[k], tm)) { idx = k; break; }
                    if (idx < 0) { sets.Add(tm); idx = sets.Count - 1; }
                    e["textures"] = idx;
                }
                ((JObject)bt["codes"])[i.Code] = e;
                n++;
            }

            var root = new JObject
            {
                ["about"] = "Every block code in the Vintage Story install, read from its blocktype and shape JSON by tools/BlueprintForge (command: catalogue). "
                    + "box is the shape's bounding box in voxels (16 to a block, x1 y1 z1 x2 y2 z2, can pass outside 0..16). "
                    + "fill is the fraction of the cell's 4096 voxels the shape covers; topFill and bottomFill the same for the top and bottom voxel layer. "
                    + "sideSolid and sideOpaque are the engine's own flags, north east south west up down, a dash for false; they default to true when the JSON says nothing, "
                    + "so a small block can claim six solid sides (peatbrick does). collision is in block units; empty means things walk through it. "
                    + "standHeight is the top of the highest collision box, null when it cannot be stood on. Fields left out: falls false, no block entity, class Block, needs no support, not in the creative inventory. fullSolidCube is true only when the shape fills the whole cell, every side is solid and the collision box is the whole cell. "
                    + "needsSupport says what holds it up and which engine code says so. unknown lists what could not be read. textures is an index into the blocktype's textureSets.",
                ["gameVersion"] = ReadVersion(game.AssetsRoot),
                ["blockCount"] = n,
                ["blocktypes"] = JObject.FromObject(byBase)
            };
            Directory.CreateDirectory(Path.GetDirectoryName(outFile));
            using (var sw = new StreamWriter(outFile))
            using (var jw = new JsonTextWriter(sw) { Formatting = Formatting.None })
            {
                root.WriteTo(jw);
            }
            // A summary, so a run says what it found and how much it could not read.
            var all = cat.All().ToList();
            foreach (var g in all.GroupBy(x => x.Kind).OrderByDescending(g => g.Count()))
                Console.WriteLine(string.Format("  {0,6}  {1}", g.Count(), g.Key));
            Console.WriteLine(string.Format("  {0,6}  full solid cubes", all.Count(x => x.FullSolidCube)));
            Console.WriteLine(string.Format("  {0,6}  codes with something unread:", all.Count(x => x.Unknown.Count > 0)));
            foreach (var g in all.SelectMany(x => x.Unknown.Distinct().Select(u => System.Text.RegularExpressions.Regex.Replace(u, @"[a-z0-9_:/*.-]*[/:][a-z0-9_:/*.-]*|\b[A-Z][A-Za-z]+\b", "X")))
                                 .GroupBy(u => u).OrderByDescending(g => g.Count()).Take(12))
                Console.WriteLine(string.Format("          {0,6}  {1}", g.Count(), g.Key));
            return n;
        }

        public static string ReadVersion(string assetsRoot)
        {
            string v = Directory.Exists(assetsRoot)
                ? Directory.EnumerateFiles(assetsRoot, "version-*.txt").Select(Path.GetFileNameWithoutExtension).FirstOrDefault()
                : null;
            return v?.Substring("version-".Length) ?? "unknown";
        }
    }
}

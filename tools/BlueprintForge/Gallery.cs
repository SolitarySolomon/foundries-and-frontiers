using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace BlueprintForge
{
    /// <summary>
    /// catalogue/gallery.html: every block family drawn as a box at its real proportions with
    /// its real top and side textures, grouped the way a builder looks for them, with a filter
    /// for full solid cubes. One self-contained file: the textures are embedded, so it opens
    /// anywhere without the game installed.
    ///
    /// The groups are a reading aid and the only hand-written part. Every number on the page
    /// comes from BlockCatalogue.
    /// </summary>
    public static class Gallery
    {
        private static readonly (string Title, string Note, string[] Bases)[] Groups =
        {
            ("Walls", "Full blocks a wall course can be built from.",
                new[] { "cob", "mudbrick", "plaster", "daub", "wattle", "planks", "log", "debarkedlog", "carvedlog", "logsection",
                        "stonebricks", "agedstonebricks", "crackedstonebricks", "mossystonebricks", "cobblestone", "mossycobblestone",
                        "drystone", "rammed", "claybricks", "refractorybricks", "rock", "rockpolished", "polishedrockold",
                        "hay", "stackedbamboo", "agedwallpaperplanks", "burnedplanks", "palisadewall", "glass", "glasspane", "quartz", "quartzpillar" }),
            ("Turf and earth", "What 1.22.7 offers for a turf or sod wall. Peat brick is here to show what it really is: a brick, not a block.",
                new[] { "peat", "peatbrick", "peatpile", "soil", "forestfloor", "packeddirt", "drypackeddirt", "hardenedclay", "creativegrass", "strawbedding" }),
            ("Floors", "Full-block and slab floors, paths and rugs.",
                new[] { "woodenpath", "stonepath", "stonepathfullblock", "stonepathslab", "stonepathstairs", "tile", "tileslab", "plankslab", "mudbrickslab",
                        "cobblestoneslab", "brickslabs", "stonebrickslab", "polishedrockslab", "glassslab", "quartzslab", "rug", "smallcarpet", "mediumcarpet", "rushmat" }),
            ("Roofs", "Slanted roofing (thatch, sod, shingles, clay), shingle blocks and stairs.",
                new[] { "slantedroofing", "slantedroofingridge", "slantedroofingcornerouter", "slantedroofingcornerinner", "slantedroofingtop", "slantedroofingbottom",
                        "slantedroofingtip", "slantedroofingridgeend", "slantedroofinghalfleft", "slantedroofinghalfright", "slantedroofingridgehalfleft",
                        "slantedroofingridgehalfright", "shingleblock", "clayshingleblock", "clayshinglelabs", "clayshinglestairs",
                        "plankstairs", "cobblestonestairs", "stonebrickstairs", "brickstairs", "quartzstairs", "beam-plane", "beam-ridge", "supportbeam" }),
            ("Doors and gates", "", new[] { "door", "irondoor", "metaldoor", "trapdoor", "woodenfencegate", "roughhewnfencegate", "bamboogate", "wattlegate", "doorkiln", "multiblock" }),
            ("Beds", "", new[] { "bed" }),
            ("Firepits and hearths", "", new[] { "firepit", "clayoven", "forge", "stove", "pitkiln", "charcoalpit", "bloomerybase", "bloomerychimney", "claybrickchimney", "fire" }),
            ("Storage", "", new[] { "chest", "trunk", "labeledchest", "crate", "woodencrate", "barrel", "storagevessel", "claypot", "crock", "shelf", "toolrack",
                                    "scrollrack", "cabinet", "displaycase", "talldisplaycase", "bookshelf", "bookshelves", "groundstorage", "henbox", "trough" }),
            ("Fences", "", new[] { "woodenfence", "roughhewnfence", "drystonefence", "fencebamboo", "fencecoral", "palisadestakes", "ironfence" }),
            ("Light", "", new[] { "torch", "torchholder", "lantern", "oillamp", "candle", "bunchocandles", "chandelier", "paperlantern" }),
            ("Furniture and work", "", new[] { "table", "chair", "workbench", "quern", "sieve", "anvil", "barrel", "churn", "fruitpress", "omoktabletop", "sign", "signpost", "ladder", "skep", "stationarybasket" }),
        };

        private const double Px = 4.5;   // pixels per voxel in the drawing

        public static int Write(BlockCatalogue cat, GameAssets game, string outFile, string onlyGroup = null)
        {
            var all = cat.All().ToList();
            var families = all.GroupBy(i => i.BaseCode ?? i.Code).ToDictionary(g => g.Key, g => g.ToList());
            var texClass = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var body = new StringBuilder();
            var used = new HashSet<string>();
            int familyCount = 0;

            body.Append("<nav>");
            foreach (var g in Groups) body.Append("<a href=\"#").Append(Slug(g.Title)).Append("\">").Append(Esc(g.Title)).Append("</a>");
            body.Append("<a href=\"#everything-else\">Everything else</a></nav>");

            foreach (var g in Groups.Where(x => onlyGroup == null || x.Title.Contains(onlyGroup, StringComparison.OrdinalIgnoreCase)))
            {
                body.Append("<section id=\"").Append(Slug(g.Title)).Append("\"><h2>").Append(Esc(g.Title)).Append("</h2>");
                if (g.Note != "") body.Append("<p class=\"note\">").Append(Esc(g.Note)).Append("</p>");
                foreach (string b in g.Bases)
                {
                    if (!families.TryGetValue(b, out var codes)) continue;
                    used.Add(b);
                    Family(body, b, codes, cat, texClass);
                    familyCount++;
                }
                body.Append("</section>");
            }

            body.Append("<section id=\"everything-else\"><h2>Everything else</h2><p class=\"note\">Every other blocktype in the install, A to Z.</p>");
            foreach (var kv in families.OrderBy(k => k.Key, StringComparer.Ordinal).Where(_ => onlyGroup == null))
            {
                if (used.Contains(kv.Key)) continue;
                Family(body, kv.Key, kv.Value, cat, texClass);
                familyCount++;
            }
            body.Append("</section>");

            var css = new StringBuilder();
            foreach (var kv in texClass)
            {
                string file = Path.Combine(game.AssetsRoot, kv.Key.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(file)) continue;
                css.Append(".t").Append(kv.Value).Append("{background-image:url(data:image/png;base64,")
                   .Append(Convert.ToBase64String(File.ReadAllBytes(file))).Append(")}\n");
            }

            string version = CatalogueWriter.ReadVersion(game.AssetsRoot);
            string html = Template
                .Replace("{{VERSION}}", Esc(version))
                .Replace("{{COUNT}}", all.Count.ToString(CultureInfo.InvariantCulture))
                .Replace("{{FAMILIES}}", familyCount.ToString(CultureInfo.InvariantCulture))
                .Replace("{{TEXCSS}}", css.ToString())
                .Replace("{{BODY}}", body.ToString());
            File.WriteAllText(outFile, html);
            return familyCount;
        }

        private static void Family(StringBuilder sb, string baseCode, List<BlockCatalogue.Info> codes, BlockCatalogue cat, Dictionary<string, int> tex)
        {
            // One drawing per distinct shape: same kind, same box, same solidity.
            var sigs = codes.GroupBy(i => i.Kind + "|" + string.Join(",", (i.Box ?? Array.Empty<double>()).Select(v => Math.Round(v, 1))) + "|" + i.FullSolidCube)
                            .OrderByDescending(g => g.Any(x => x.FullSolidCube)).ThenByDescending(g => g.Count())
                            .ToList();
            bool anySolid = codes.Any(i => i.FullSolidCube);
            string file = codes[0].File;

            sb.Append("<div class=\"fam").Append(anySolid ? " hassolid" : "").Append("\" data-codes=\"")
              .Append(Esc(string.Join(" ", codes.Select(c => c.Code).Take(400)))).Append("\">");
            sb.Append("<h3>").Append(Esc(baseCode)).Append(" <span class=\"count\">").Append(codes.Count)
              .Append(codes.Count == 1 ? " code" : " codes").Append("</span> <span class=\"file\">").Append(Esc(file)).Append("</span></h3>");

            // The variant groups and their states, read off the codes themselves.
            var groups = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
            foreach (var c in codes)
                if (c.Variant != null)
                    foreach (var kv in c.Variant)
                    {
                        if (!groups.TryGetValue(kv.Key, out var set)) groups[kv.Key] = set = new SortedSet<string>(StringComparer.Ordinal);
                        set.Add(kv.Value);
                    }
            if (groups.Count > 0)
            {
                sb.Append("<p class=\"vars\">");
                foreach (var kv in groups)
                {
                    sb.Append("<b>").Append(Esc(kv.Key)).Append("</b>: ");
                    var states = kv.Value.ToList();
                    sb.Append(Esc(string.Join(", ", states.Take(24))));
                    if (states.Count > 24) sb.Append(" and ").Append(states.Count - 24).Append(" more");
                    sb.Append(". ");
                }
                sb.Append("</p>");
            }

            sb.Append("<div class=\"reps\">");
            foreach (var g in sigs.Take(10))
            {
                var rep = g.OrderByDescending(Preference).ThenBy(c => c.Code, StringComparer.Ordinal).First();
                Rep(sb, rep, g.Count(), tex);
            }
            if (sigs.Count > 10) sb.Append("<p class=\"more\">and ").Append(sigs.Count - 10).Append(" more shapes</p>");
            sb.Append("</div></div>");
        }

        private static int Preference(BlockCatalogue.Info c)
        {
            int s = 0;
            string code = c.Code;
            if (code.Contains("-oak") || code.Contains("-granite")) s += 8;
            if (code.EndsWith("-free")) s += 4;
            if (code.Contains("-north") || code.EndsWith("-ud") || code.Contains("-down") || code.Contains("-n-")) s += 2;
            if (code.Contains("snow")) s -= 8;
            if (c.InCreativeInventory) s += 1;
            return s;
        }

        private static void Rep(StringBuilder sb, BlockCatalogue.Info i, int shared, Dictionary<string, int> tex)
        {
            double[] b = i.Box ?? new double[6];
            double w = b[3] - b[0], h = b[4] - b[1], d = b[5] - b[2];
            sb.Append("<div class=\"rep").Append(i.FullSolidCube ? " solid" : "").Append("\">");
            sb.Append("<div class=\"stage\"><div class=\"scene\">");
            // The cell, as a dashed outline, then the shape's box inside it.
            sb.Append(Cell());
            if (i.Box != null && w > 0.001 && h >= 0 && d > 0.001)
                sb.Append(Box(b, TexClass(i.TopTexture, tex), TexClass(i.SideTexture, tex)));
            sb.Append("</div></div>");
            sb.Append("<div class=\"code\">").Append(Esc(i.Code)).Append("</div>");
            sb.Append("<div class=\"facts\">");
            if (i.FullSolidCube) sb.Append("<span class=\"badge\">full solid cube</span> ");
            sb.Append(Esc(i.Kind)).Append(", ").Append(F(w)).Append(" x ").Append(F(h)).Append(" x ").Append(F(d)).Append(" voxels, fills ")
              .Append(Math.Round(i.Fill * 100, 1).ToString(CultureInfo.InvariantCulture)).Append("%<br>");
            sb.Append("solid sides <code>").Append(Sides(i.SideSolid)).Append("</code>");
            sb.Append(i.Standable ? ", stand at " + F(i.StandHeight * 16) + "/16" : ", no collision");
            if (i.NeedsSupport != null) sb.Append("<br><span class=\"warn\">needs support: ").Append(Esc(i.NeedsSupport)).Append("</span>");
            if (i.Falls) sb.Append("<br><span class=\"warn\">falls</span>");
            if (i.EntityClass != null) sb.Append("<br>block entity ").Append(Esc(i.EntityClass));
            sb.Append("<br>").Append(Esc(i.Material)).Append(", draw ").Append(Esc(i.DrawType));
            if (shared > 1) sb.Append("<br><i>").Append(shared).Append(" codes share this shape</i>");
            if (i.Unknown.Count > 0) sb.Append("<br><span class=\"unk\">not read: ").Append(Esc(string.Join("; ", i.Unknown.Distinct()))).Append("</span>");
            sb.Append("</div></div>");
        }

        private static string Cell()
        {
            double s = 16 * Px;
            return "<div class=\"cell\" style=\"width:" + P(s) + ";height:" + P(s) + ";transform:translate3d(0," + P(-s) + ",0) rotateX(90deg)\"></div>"
                 + "<div class=\"cell\" style=\"width:" + P(s) + ";height:" + P(s) + ";transform:translate3d(0," + P(-s) + ",0)\"></div>"
                 + "<div class=\"cell\" style=\"width:" + P(s) + ";height:" + P(s) + ";transform:translate3d(0," + P(-s) + ",0) rotateY(-90deg)\"></div>";
        }

        /// <summary>The top, south and east faces of the box, textured so one texture spans one block.</summary>
        private static string Box(double[] b, string topTex, string sideTex)
        {
            double x1 = b[0] * Px, y1 = b[1] * Px, z1 = b[2] * Px, x2 = b[3] * Px, y2 = b[4] * Px, z2 = b[5] * Px;
            double w = x2 - x1, h = y2 - y1, d = z2 - z1, tile = 16 * Px, cellTop = 16 * Px;
            var sb = new StringBuilder();
            // CSS y runs down, so a voxel height y is drawn at -y.
            sb.Append("<div class=\"face top ").Append(topTex).Append("\" style=\"width:").Append(P(w)).Append(";height:").Append(P(d))
              .Append(";background-size:").Append(P(tile)).Append(";background-position:").Append(P(-x1)).Append(' ').Append(P(-z1))
              .Append(";transform:translate3d(").Append(P(x1)).Append(',').Append(P(-y2)).Append(',').Append(P(z1)).Append(") rotateX(90deg)\"></div>");
            if (h > 0.01)
            {
                sb.Append("<div class=\"face south ").Append(sideTex).Append("\" style=\"width:").Append(P(w)).Append(";height:").Append(P(h))
                  .Append(";background-size:").Append(P(tile)).Append(";background-position:").Append(P(-x1)).Append(' ').Append(P(-(cellTop - y2)))
                  .Append(";transform:translate3d(").Append(P(x1)).Append(',').Append(P(-y2)).Append(',').Append(P(z2)).Append(")\"></div>");
                sb.Append("<div class=\"face east ").Append(sideTex).Append("\" style=\"width:").Append(P(d)).Append(";height:").Append(P(h))
                  .Append(";background-size:").Append(P(tile)).Append(";background-position:").Append(P(-z1)).Append(' ').Append(P(-(cellTop - y2)))
                  .Append(";transform:translate3d(").Append(P(x2)).Append(',').Append(P(-y2)).Append(',').Append(P(z1)).Append(") rotateY(-90deg)\"></div>");
            }
            return sb.ToString();
        }

        private static string TexClass(string texFile, Dictionary<string, int> tex)
        {
            if (texFile == null) return "notex";
            if (!tex.TryGetValue(texFile, out int n)) tex[texFile] = n = tex.Count;
            return "t" + n;
        }

        private static string Sides(bool[] s)
        {
            const string letters = "NESWUD";
            return new string(Enumerable.Range(0, 6).Select(k => s[k] ? letters[k] : '-').ToArray());
        }

        private static string F(double v) => Math.Round(v, 2).ToString(CultureInfo.InvariantCulture);
        private static string P(double v) => Math.Round(v, 2).ToString(CultureInfo.InvariantCulture) + "px";
        private static string Esc(string s) => WebUtility.HtmlEncode(s ?? "");
        private static string Slug(string s) => new string(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());

        private const string Template = @"<!DOCTYPE html>
<html lang=""en""><head><meta charset=""utf-8"">
<title>Vintage Story {{VERSION}} block gallery</title>
<style>
body{font:14px/1.4 system-ui,sans-serif;margin:0;background:#f4f1ea;color:#222}
header{position:sticky;top:0;z-index:5;background:#2f2a24;color:#f4f1ea;padding:10px 16px}
header h1{font-size:18px;margin:0 0 4px}
header label{margin-right:16px}
header input[type=search]{width:260px;padding:3px 6px}
nav{padding:8px 16px;background:#e6e0d3}
nav a{margin-right:12px;color:#4a3b22}
section{padding:4px 16px}
h2{border-bottom:2px solid #8a7656;padding-bottom:2px}
.note{color:#555;margin-top:-6px}
.fam{background:#fff;border:1px solid #d8cfbd;border-radius:6px;margin:10px 0;padding:6px 10px}
.fam h3{margin:2px 0;font-size:15px}
.count{font-weight:normal;color:#777;font-size:12px}
.file{font-weight:normal;color:#999;font-size:11px}
.vars{font-size:12px;color:#444;margin:2px 0 6px}
.reps{display:flex;flex-wrap:wrap;gap:10px}
.rep{width:205px;border:1px solid #eee;border-radius:4px;padding:4px;background:#fcfbf8}
.rep.solid{border-color:#5c9b4b;background:#f3faf0}
.stage{height:150px;position:relative;overflow:visible}
.scene{position:absolute;left:62px;top:108px;transform-style:preserve-3d;transform:rotateX(-30deg) rotateY(-45deg)}
.scene div{position:absolute;left:0;top:0;transform-origin:0 0;backface-visibility:visible}
.cell{border:1px dashed #b9ad97;box-sizing:border-box}
.face{image-rendering:pixelated;background-repeat:repeat;background-color:#a0907a;outline:1px solid rgba(0,0,0,.25)}
.face.south{filter:brightness(.85)}
.face.east{filter:brightness(.68)}
.code{font-family:ui-monospace,monospace;font-size:12px;font-weight:600;word-break:break-all}
.facts{font-size:11.5px;color:#444}
.badge{background:#5c9b4b;color:#fff;border-radius:3px;padding:0 4px;font-size:11px}
.warn{color:#a4471c}
.unk{color:#888}
.more{font-size:12px;color:#777}
body.onlysolid .fam:not(.hassolid),body.onlysolid .rep:not(.solid){display:none}
.hidden{display:none}
{{TEXCSS}}
</style></head><body>
<header><h1>Vintage Story {{VERSION}}: what blocks look like and how big they are</h1>
<label><input type=""checkbox"" id=""solid""> Only full solid cubes (good for walls, floors and roofs)</label>
<label>Find a code <input type=""search"" id=""q"" placeholder=""peat, cob, slantedroofing-thatch""></label>
<span style=""font-size:12px;opacity:.8"">{{COUNT}} codes in {{FAMILIES}} blocktypes. Generated by tools/BlueprintForge from the game's own assets.</span>
</header>
<p style=""padding:0 16px;font-size:13px"">Each drawing is the shape's bounding box inside a dashed one-block cell, drawn to scale with the block's own top and side textures. A box can pass outside the cell (doors, snowed stairs, roof edges). ""Solid sides"" are the engine's flags, north east south west up down; the engine defaults them to true when a block's JSON says nothing, so read them with the box, never alone. Peat brick is the example: six solid sides and 2% of its cell.</p>
{{BODY}}
<script>
const b=document.body,q=document.getElementById('q');
document.getElementById('solid').addEventListener('change',e=>b.classList.toggle('onlysolid',e.target.checked));
q.addEventListener('input',()=>{const t=q.value.trim().toLowerCase();
document.querySelectorAll('.fam').forEach(f=>{f.classList.toggle('hidden',t!==''&&!f.dataset.codes.includes(t)&&!f.querySelector('h3').textContent.toLowerCase().includes(t));});});
</script>
</body></html>";
    }
}

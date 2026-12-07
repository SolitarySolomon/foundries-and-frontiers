using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace BlueprintForge
{
    /// <summary>
    /// dotnet run --project tools/BlueprintForge -- build     specs to schematics, then check
    /// dotnet run --project tools/BlueprintForge -- check     check what is in the schematics folder
    /// dotnet run --project tools/BlueprintForge -- show FILE print a schematic back as text layers
    ///
    /// Options: --game PATH (default D:\Vintagestory\assets), --repo PATH (default: found
    /// by walking up to FoundriesFrontiers.csproj).
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            string command = args.FirstOrDefault(a => !a.StartsWith("--")) ?? "help";
            string gamePath = Option(args, "--game") ?? @"D:\Vintagestory\assets";
            string repo = Option(args, "--repo") ?? FindRepo();

            // How 0.18.0 priced a table block (its typed weight alone), for a before-and-after table.
            Pricer.TableAtWeight = args.Contains("--table-at-weight");

            if (command == "help" || repo == null)
            {
                Console.WriteLine("usage: BlueprintForge build|check|show <file> [--game <assets>] [--repo <repo root>]");
                if (repo == null) Console.WriteLine("Could not find the repo root (FoundriesFrontiers.csproj). Pass --repo.");
                return 2;
            }
            if (!Directory.Exists(gamePath))
            {
                Console.WriteLine("Game assets not found at " + gamePath + ". Pass --game <install>/assets.");
                return 2;
            }

            var game = new GameAssets(gamePath);
            Console.WriteLine("Read " + game.BlockTypeCount + " blocktypes and " + game.GridRecipes.Count + " grid recipes from " + gamePath);

            switch (command)
            {
                case "build": return Build(repo, game) | Check(repo, game);
                case "check": return Check(repo, game);
                case "codes":
                    // Every real code of one blocktype, filtered to oak and granite where it
                    // has those groups. The way to look a code up before writing it in a spec.
                    foreach (string b in args.Skip(1).Where(a => !a.StartsWith("--") && a != command))
                    {
                        foreach (string c in game.CodesOf(b).OrderBy(c => c, StringComparer.Ordinal))
                        {
                            game.Resolve(c, out _, out var v);
                            if (v.TryGetValue("wood", out string w) && w != "oak") continue;
                            if (v.TryGetValue("rock", out string r) && r != "granite") continue;
                            Console.WriteLine(c + "   [" + game.MaterialOf(c) + (game.EntityClassOf(c) is string ec ? ", entity " + ec : "") + "]");
                        }
                    }
                    return 0;
                case "catalogue":
                {
                    var cat = new BlockCatalogue(game, EngineClassesFile(repo));
                    if (!cat.HasEngineClasses) Console.WriteLine("warn: " + EngineClassesFile(repo) + " is missing; support from block classes will be reported as unknown");
                    string dir = CatalogueDir(repo);
                    int n = CatalogueWriter.Write(cat, game, Path.Combine(dir, "blockcatalogue.json"));
                    Console.WriteLine("wrote " + n + " block codes to tools/BlueprintForge/catalogue/blockcatalogue.json");
                    foreach (string note in game.Notes) Console.WriteLine("  note: " + note);
                    int g = Gallery.Write(cat, game, Path.Combine(dir, "gallery.html"));
                    Console.WriteLine("wrote " + g + " families to tools/BlueprintForge/catalogue/gallery.html");
                    return 0;
                }
                case "gallery":
                {
                    // One group of the gallery on its own page, for a quick look.
                    string grp = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--") && a != command) ?? "Walls";
                    var cat = new BlockCatalogue(game, EngineClassesFile(repo));
                    string outFile = Option(args, "--out") ?? Path.Combine(CatalogueDir(repo), "gallery-" + grp.ToLowerInvariant().Replace(' ', '-') + ".html");
                    int g = Gallery.Write(cat, game, outFile, grp);
                    Console.WriteLine("wrote " + g + " families to " + outFile);
                    return 0;
                }
                case "kinds":
                {
                    // Which blocktypes fall in a kind (or carry an unread note containing the text).
                    string want = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--") && a != command) ?? "";
                    var cat = new BlockCatalogue(game, EngineClassesFile(repo));
                    foreach (var g in cat.All().Where(i => i.Kind == want || i.Unknown.Any(u => u.Contains(want)))
                                 .GroupBy(i => i.BaseCode).OrderBy(g => g.Key))
                        Console.WriteLine(string.Format("  {0,5}  {1}   e.g. {2}", g.Count(), g.Key, g.First().Code));
                    return 0;
                }
                case "block":
                {
                    // One code's catalogue entry, the quick way to look a block up.
                    var cat = new BlockCatalogue(game, EngineClassesFile(repo));
                    foreach (string c in args.Skip(1).Where(a => !a.StartsWith("--") && a != command))
                    {
                        var info = cat.Get(c);
                        Console.WriteLine(c + ": " + (info == null ? "not a block in this install" : CatalogueWriter.ToJson(info).ToString(Formatting.Indented)));
                    }
                    return 0;
                }
                case "price":
                {
                    // What one item or block costs to draw out and to make, by the offline
                    // pricer. "item:stone-granite" for an item; a bare code is a block.
                    var pricer = new Pricer(Path.Combine(repo, "assets", "foundriesfrontiers"), game);
                    foreach (string c in args.Skip(1).Where(a => !a.StartsWith("--") && a != command))
                    {
                        bool isItem = c.StartsWith("item:", StringComparison.OrdinalIgnoreCase);
                        string code = isItem ? c.Substring(5) : c;
                        Console.WriteLine(pricer.Explain(code, isItem));
                        if (!isItem)
                        {
                            Pricer.Price p = pricer.CostOf("game:" + code);
                            Console.WriteLine("  as a building block: " + (p.Priced
                                ? p.Value.ToString("0.###") + " " + Pricer.Pools[p.Pool] + " from " + p.Source + (p.Detail != null ? " (" + p.Detail + ")" : "")
                                : "unpriced"));
                        }
                    }
                    return 0;
                }
                case "show":
                    string file = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--") && a != command);
                    return file == null ? 2 : Show(file);
                default:
                    Console.WriteLine("unknown command " + command);
                    return 2;
            }
        }

        private static string SpecDir(string repo) => Path.Combine(repo, "tools", "BlueprintForge", "specs");
        private static string OutDir(string repo) => Path.Combine(repo, "assets", "foundriesfrontiers", "worldgen", "schematics");
        public static string CatalogueDir(string repo) => Path.Combine(repo, "tools", "BlueprintForge", "catalogue");
        public static string EngineClassesFile(string repo) => Path.Combine(CatalogueDir(repo), "engine-classes.json");
        public static string ManifestFragment(string repo) => Path.Combine(repo, "tools", "BlueprintForge", "manifest-entries.json");

        private static int Build(string repo, GameAssets game)
        {
            string specs = SpecDir(repo);
            string outDir = OutDir(repo);
            Directory.CreateDirectory(outDir);

            int failed = 0;
            var manifest = new JArray();
            var catalogue = new BlockCatalogue(game, EngineClassesFile(repo));

            foreach (string spec in Directory.GetFiles(specs, "*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                Generator.Result r = Generator.Build(spec, game, catalogue);
                string name = Path.GetFileName(spec);
                foreach (string w in r.Warnings) Console.WriteLine("  " + name + ": warn  " + w);
                if (r.Errors.Count > 0)
                {
                    failed++;
                    foreach (string e in r.Errors) Console.WriteLine("  " + name + ": ERROR " + e);
                    continue;
                }

                string target = Path.Combine(outDir, r.Code + ".json");
                File.WriteAllText(target, Generator.Serialize(r.Schematic));
                Console.WriteLine("wrote " + Path.GetRelativePath(repo, target).Replace('\\', '/')
                                  + "  (" + r.Schematic.SizeX + "x" + r.Schematic.SizeY + "x" + r.Schematic.SizeZ
                                  + ", " + r.Schematic.BlockIds.Count + " blocks)");

                if (r.Manifest != null)
                {
                    var m = new JObject { ["code"] = r.Code };
                    foreach (JProperty p in r.Manifest.Properties()) m[p.Name] = p.Value;
                    manifest.Add(m);
                }
            }

            File.WriteAllText(ManifestFragment(repo), manifest.ToString(Formatting.Indented) + Environment.NewLine);
            Console.WriteLine("wrote " + Path.GetRelativePath(repo, ManifestFragment(repo)).Replace('\\', '/')
                              + " (" + manifest.Count + " entries to paste into config/buildings.json)");
            Console.WriteLine();
            return failed > 0 ? 1 : 0;
        }

        private static int Check(string repo, GameAssets game)
        {
            var checker = new Checker(repo, game);
            checker.Run();
            Console.Write(checker.Report);
            return checker.Errors > 0 ? 1 : 0;
        }

        /// <summary>
        /// Prints a schematic back as layers, north at the top. Works on any export, so it is
        /// also the quickest way to read one of Corey's /we export files.
        /// </summary>
        private static int Show(string file)
        {
            string error = null;
            BlockSchematic s = BlockSchematic.LoadFromString(File.ReadAllText(file), ref error);
            if (s == null) { Console.WriteLine("would not load: " + error); return 1; }

            BlockPos[] pos = s.GetJustPositions(new BlockPos(0, 0, 0, 0));
            var grid = new Dictionary<(int, int, int), int>();
            for (int i = 0; i < Math.Min(pos.Length, s.BlockIds.Count); i++)
            {
                if (!grid.ContainsKey((pos[i].X, pos[i].Y, pos[i].Z))) grid[(pos[i].X, pos[i].Y, pos[i].Z)] = s.BlockIds[i];
            }

            const string symbols = "#ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789@$%&*+=?";
            var sym = new Dictionary<int, char>();
            foreach (int id in s.BlockCodes.Keys.OrderBy(k => k)) sym[id] = symbols[Math.Min(sym.Count, symbols.Length - 1)];

            Console.WriteLine(Path.GetFileName(file) + ": " + s.SizeX + " x " + s.SizeY + " x " + s.SizeZ + " (x, y, z)");
            foreach (var kv in sym) Console.WriteLine("  " + kv.Value + "  " + s.BlockCodes[kv.Key]);
            for (int y = 0; y < s.SizeY; y++)
            {
                Console.WriteLine("layer " + y + "  (north at top)");
                for (int z = 0; z < s.SizeZ; z++)
                {
                    var row = new char[s.SizeX];
                    for (int x = 0; x < s.SizeX; x++) row[x] = grid.TryGetValue((x, y, z), out int id) ? sym[id] : '.';
                    Console.WriteLine("  " + new string(row));
                }
            }
            if (s.BlockEntities.Count > 0) Console.WriteLine(s.BlockEntities.Count + " block entit(ies)");
            return 0;
        }

        private static string Option(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        private static string FindRepo()
        {
            foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                var dir = new DirectoryInfo(start);
                while (dir != null)
                {
                    if (File.Exists(Path.Combine(dir.FullName, "FoundriesFrontiers.csproj"))) return dir.FullName;
                    dir = dir.Parent;
                }
            }
            return null;
        }
    }
}

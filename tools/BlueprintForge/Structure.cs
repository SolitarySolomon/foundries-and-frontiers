using System;
using System.Collections.Generic;
using System.Linq;

namespace BlueprintForge
{
    /// <summary>
    /// Whether a building stands up the way it is drawn, judged by what each block really is
    /// (BlockCatalogue), not by its name.
    ///
    /// Three rules, each one a way shelter-norse went wrong or could have:
    ///
    /// 1. A block can only carry another if its shape reaches the top of its cell. Peat brick
    ///    is 2 voxels tall, so a course laid on it hangs 14 voxels in the air. A slope (stairs
    ///    excepted) counts as stopping short: what is laid on it sits on the slant. Blocks hung
    ///    on a wall, or with no collision, are not "laid on" anything.
    /// 2. A block too small to be a course (item-like, low and flat, a layer, a cross plant),
    ///    without a block entity (beds and firepits are furniture),
    ///    is not laid next to another too-small block. Two peat bricks side by side are a row of
    ///    bricks on the grass, not a wall. A spec can mark an entry decor to allow it.
    /// 3. A block that needs support has it: the face it attaches through (BlockBehaviorUnstable
    ///    attachedToFaces, CanPlantStay, a falling block's floor) is a solid side of the block
    ///    there, by the engine's own SideSolid flag, because that flag is what the engine asks.
    ///    Layer 0 sits on the ground, so "down" from layer 0 is taken as held.
    /// </summary>
    public static class Structure
    {
        public class Problem
        {
            public string Rule;
            public string Code;
            public string Message;
            public List<(int X, int Y, int Z)> Cells = new();
        }

        /// <param name="cells">Every non-fluid block, by schematic position (x east, y up, z south).</param>
        /// <param name="decor">Codes the spec marks as decoration, exempt from rule 2.</param>
        public static List<Problem> Check(IDictionary<(int X, int Y, int Z), string> cells, BlockCatalogue cat, ISet<string> decor = null)
        {
            var problems = new Dictionary<string, Problem>();

            void Add(string rule, string code, string message, (int, int, int) cell)
            {
                string key = rule + "|" + code + "|" + message;
                if (!problems.TryGetValue(key, out Problem p))
                    problems[key] = p = new Problem { Rule = rule, Code = code, Message = message };
                p.Cells.Add(cell);
            }

            BlockCatalogue.Info Info(string code) => cat.Get(code);

            foreach (var kv in cells)
            {
                var (x, y, z) = kv.Key;
                string code = GameAssets.StripDomain(kv.Value);
                if (IsFiller(code)) continue;
                BlockCatalogue.Info me = Info(code);
                if (me == null || me.Box == null || me.Kind == "unknown") continue;

                // --- 1: what sits on me floats if I do not reach the top of my cell ---------
                if (cells.TryGetValue((x, y + 1, z), out string aboveCode) && !IsFiller(GameAssets.StripDomain(aboveCode)))
                {
                    BlockCatalogue.Info above = Info(aboveCode);
                    double top = me.Box[4];
                    // A slope reaches the top only along one edge: a block laid on it sits on the slant.
                    bool slope = me.Kind == "shaped, full size" && me.TopFill < 0.5;
                    // Something hung on a wall, or with no collision, is held by the wall, not by me.
                    bool hung = above != null && above.SupportFaces.Count > 0 && !above.SupportFaces.Contains("down");
                    if (above != null && above.Box != null && above.Box[1] < 0.01 && above.Kind != "unknown" && !hung
                        && above.Collision.Count > 0 && (top < 15.99 || slope))
                    {
                        Add("carries", code,
                            slope
                                ? GameAssets.StripDomain(aboveCode) + " is laid on " + code + ", a slope whose top voxel layer is only "
                                  + Pct(me.TopFill) + " filled, so it sits on the slant. Use a block that fills its cell (catalogue fullSolidCube)."
                                : GameAssets.StripDomain(aboveCode) + " is laid on " + code + ", whose shape is only " + Fmt(top)
                                  + " voxels tall (" + me.Kind + "), so it hangs " + Fmt(16 - top) + " voxels in the air. "
                                  + "Use a block that fills its cell (catalogue fullSolidCube).",
                            (x, y, z));
                    }
                }

                // --- 2: a run of something too small to be a course --------------------------
                // A block with a block entity is furniture or a fitting (beds, firepits), never a course.
                if (TooSmall(me) && !me.HasBlockEntity && (decor == null || !decor.Contains(code)))
                {
                    // Any too-small neighbour counts, so alternating two variants is still a run.
                    bool run = new[] { (1, 0, 0), (-1, 0, 0), (0, 0, 1), (0, 0, -1), (0, 1, 0), (0, -1, 0) }
                        .Any(d => cells.TryGetValue((x + d.Item1, y + d.Item2, z + d.Item3), out string n)
                                  && !IsFiller(GameAssets.StripDomain(n))
                                  && Info(n) is BlockCatalogue.Info ni && TooSmall(ni) && !ni.HasBlockEntity
                                  && (decor == null || !decor.Contains(GameAssets.StripDomain(n))));
                    if (run)
                    {
                        double w = me.Box[3] - me.Box[0], h = me.Box[4] - me.Box[1], d = me.Box[5] - me.Box[2];
                        Add("course", code,
                            code + " is laid as a course (next to another block too small to be one), but it is " + me.Kind + ", "
                            + Fmt(w) + " x " + Fmt(h) + " x " + Fmt(d) + " voxels, " + Pct(me.Fill) + " of its cell. "
                            + "A wall, floor or roof course needs a full block. If this really is decoration, mark the palette entry \"decor\": true.",
                            (x, y, z));
                    }
                }

                // --- 3: something to hold it up ------------------------------------------------
                if (me.NeedsSupport != null)
                {
                    List<string> faces = me.SupportFaces;
                    bool held;
                    string through;
                    if (faces.Count > 0)
                    {
                        held = faces.Any(f => Holds(cells, cat, x, y, z, f));
                        through = string.Join(" or ", faces);
                    }
                    else
                    {
                        // Wall or ground: any solid neighbour face will do.
                        held = new[] { "down", "north", "east", "south", "west", "up" }.Any(f => Holds(cells, cat, x, y, z, f));
                        through = "any side";
                    }
                    if (!held)
                    {
                        Add("support", code,
                            code + " needs support (" + me.NeedsSupport + ") and has no solid face to attach to through "
                            + through + ".",
                            (x, y, z));
                    }
                }
            }

            return problems.Values.OrderBy(p => p.Rule).ThenBy(p => p.Code, StringComparer.Ordinal).ToList();
        }

        /// <summary>Whether the neighbour on this side offers a solid face back toward the block.</summary>
        private static bool Holds(IDictionary<(int, int, int), string> cells, BlockCatalogue cat, int x, int y, int z, string face)
        {
            (int dx, int dy, int dz) = face switch
            {
                "down" => (0, -1, 0),
                "up" => (0, 1, 0),
                "north" => (0, 0, -1),
                "south" => (0, 0, 1),
                "east" => (1, 0, 0),
                "west" => (-1, 0, 0),
                _ => (0, -1, 0)
            };
            // Layer 0 stands on the ground the site was levelled to.
            if (face == "down" && y == 0) return true;
            if (!cells.TryGetValue((x + dx, y + dy, z + dz), out string n)) return false;
            string nc = GameAssets.StripDomain(n);
            if (IsFiller(nc)) return false;
            BlockCatalogue.Info info = cat.Get(nc);
            if (info == null) return false;
            int opposite = face switch
            {
                "down" => 4, "up" => 5, "north" => 2, "south" => 0, "east" => 3, "west" => 1, _ => 4
            };
            // CanAttachBlockAt: the side flag, or a CanAttach behavior listing that side (fences).
            return info.SideSolid[opposite] || info.AttachSides.Contains(Opp(face));
        }

        private static string Opp(string f) => f switch
        {
            "north" => "south", "south" => "north", "east" => "west", "west" => "east", "up" => "down", _ => "up"
        };

        private static bool TooSmall(BlockCatalogue.Info i) =>
            i.Kind == "small, item-like" || i.Kind == "low and flat" || i.Kind == "low and sparse" || i.Kind == "layer"
            || i.Kind == "cross plant" || i.Kind == "surface layer";

        /// <summary>The engine's invisible multiblock filler, which a door's upper half is.</summary>
        public static bool IsFiller(string code) => code.StartsWith("multiblock-", StringComparison.OrdinalIgnoreCase);

        public static string Describe(Problem p, Func<(int X, int Y, int Z), string> where)
        {
            var cells = p.Cells.OrderBy(c => c.Y).ThenBy(c => c.Z).ThenBy(c => c.X).ToList();
            string list = string.Join(", ", cells.Take(10).Select(where));
            if (cells.Count > 10) list += " and " + (cells.Count - 10) + " more";
            return p.Message + " " + cells.Count + (cells.Count == 1 ? " cell: " : " cells: ") + list;
        }

        private static string Fmt(double v) => Math.Round(v, 2).ToString(System.Globalization.CultureInfo.InvariantCulture);
        private static string Pct(double v) => Math.Round(v * 100, 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "%";
    }
}

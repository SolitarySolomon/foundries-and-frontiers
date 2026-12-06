using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Swaps a schematic's authored materials for the ones a village actually has
    /// around it, so one hand-built blueprint becomes an oak house in an oak wood and
    /// a pine house in a pine wood without anybody exporting it twice.
    ///
    /// **Every schematic is authored in oak and granite.** That is a rule for whoever
    /// is building the blueprints, not a preference, and it is the whole mechanism:
    /// oak and granite are the placeholders this looks for.
    ///
    /// The game already does exactly this for its own ruins. Every vanilla stone
    /// structure is built in granite and the worldgen substitutes the local rock at
    /// placement, driven by a table in `assets/survival/worldgen/structures.json`
    /// called `rocktypeRemapGroups` that is nothing more cunning than
    /// `"cobblestone-granite": "cobblestone-{rock}"`. There is no equivalent for wood,
    /// so wood is ours, but it is the same idea and it works for the same reason.
    ///
    /// The substitution goes through the block's own variant table rather than through
    /// string surgery on its code. `CodeWithVariant` rebuilds the code from the first
    /// part plus every variant with one of them replaced, which is the engine's own
    /// machinery, so a block with three variant groups in an order nobody here thought
    /// about still comes out right.
    /// </summary>
    public static class MaterialRemap
    {
        /// <summary>The wood every blueprint is built in.</summary>
        public const string AuthoredWood = "oak";

        /// <summary>The rock every blueprint is built in.</summary>
        public const string AuthoredRock = "granite";

        /// <summary>The variant group a wood-typed block carries.</summary>
        private const string WoodGroup = "wood";

        /// <summary>The variant group a rock-typed block carries.</summary>
        private const string RockGroup = "rock";

        /// <summary>
        /// Answers already worked out, per pair of materials.
        ///
        /// A house is a few hundred blocks and a village builds the same few houses over
        /// and over, so the same handful of questions get asked thousands of times. The
        /// key is the authored block's id, and the table is per material pair, of which a
        /// world has very few.
        ///
        /// **A block id is stable for a world's lifetime, and this is static, which is a
        /// longer life than that.** Block ids are handed out when a world builds its
        /// registry and depend on which mods are installed, so a single player who leaves
        /// to the menu and loads a different world would otherwise get the first world's
        /// Block objects written into the second one's ground. Reset clears it, and the
        /// mod calls Reset when a server starts.
        /// </summary>
        private static readonly Dictionary<string, Dictionary<int, Block>> cache
            = new Dictionary<string, Dictionary<int, Block>>();

        /// <summary>
        /// The same block in the village's own materials, or the block unchanged when
        /// there is nothing to swap.
        /// </summary>
        public static Block Localise(IWorldAccessor world, Block block, string wood, string rock)
        {
            if (world == null || block?.Code == null) return block;
            if (IsAuthored(wood, rock)) return block;

            string key = wood + "/" + rock;

            if (!cache.TryGetValue(key, out Dictionary<int, Block> known))
            {
                known = new Dictionary<int, Block>();
                cache[key] = known;
            }

            if (known.TryGetValue(block.BlockId, out Block cached)) return cached;

            Block one = Swap(world, block, WoodGroup, AuthoredWood, wood);
            Block done = Swap(world, one, RockGroup, AuthoredRock, rock);

            known[block.BlockId] = done;
            return done;
        }

        /// <summary>
        /// A schematic's own block code table, localised. What the engine reads when it
        /// places decors and block entities, so a village's furniture and trim end up in
        /// the same materials as its walls rather than staying stubbornly oak.
        /// </summary>
        public static Dictionary<int, AssetLocation> LocaliseCodes(
            IWorldAccessor world, Dictionary<int, AssetLocation> codes, string wood, string rock)
        {
            if (codes == null) return null;
            if (world == null || IsAuthored(wood, rock)) return codes;

            var swapped = new Dictionary<int, AssetLocation>(codes.Count);

            foreach (var kv in codes)
            {
                Block had = world.GetBlock(kv.Value);
                Block want = had == null ? null : Localise(world, had, wood, rock);
                swapped[kv.Key] = want?.Code ?? kv.Value;
            }

            return swapped;
        }

        /// <summary>
        /// Forgets everything worked out so far. Called when a server starts, because
        /// the ids this is keyed on belong to one world and this object does not.
        /// </summary>
        public static void Reset()
        {
            cache.Clear();
        }

        /// <summary>Whether there is anything to do at all.</summary>
        public static bool IsAuthored(string wood, string rock)
        {
            return (string.IsNullOrEmpty(wood) || wood == AuthoredWood)
                && (string.IsNullOrEmpty(rock) || rock == AuthoredRock);
        }

        /// <summary>
        /// One substitution, refusing quietly rather than loudly.
        ///
        /// Not every block exists in every species or every rock. Pine planks exist,
        /// and a pine something-or-other from another mod might not, and the failure
        /// mode of guessing wrong is a hole in a wall that nothing reports. So a
        /// substitution that does not resolve leaves the authored block alone: an oak
        /// beam in a pine house is a blemish, a missing beam is a bug.
        /// </summary>
        private static Block Swap(IWorldAccessor world, Block block, string group, string authored, string local)
        {
            if (string.IsNullOrEmpty(local) || local == authored) return block;
            if (block.Variant == null) return block;
            if (!block.Variant.TryGetValue(group, out string had) || had != authored) return block;

            Block swapped = world.GetBlock(block.CodeWithVariant(group, local));
            return swapped ?? block;
        }

        /// <summary>
        /// Whether a block is a trunk that grew there, as opposed to one a player placed.
        ///
        /// Every trunk block in 1.22.7 has a `type` variant of grown or placed: `log`,
        /// `logsection`, `lognarrow` and `bamboo`. The placed half is what a player builds
        /// with. `log-resin-*` and `log-resinharvested-*` are the resin-bearing trunks in a
        /// standing pine or acacia and only ever grow. Matching on "log" alone took
        /// `log-placed-*` too, which is a player's cabin wall. The lumberjack has always
        /// drawn this line; this is the same line for everything else.
        /// </summary>
        public static bool IsGrownTrunk(Block b)
        {
            string path = b?.Code?.Path;
            if (path == null) return false;

            return path.StartsWith("log-grown-", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("log-resin-", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("log-resinharvested-", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("logsection-grown-", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("lognarrow-grown-", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("bamboo-grown-", StringComparison.OrdinalIgnoreCase);
        }

        // --- finding out what a village is standing on -------------------------------

        /// <summary>
        /// The wood the trees around here are made of.
        ///
        /// Counted from grown logs rather than from the climate, because what matters is
        /// what a lumberjack will actually be carrying home. Sampled rather than walked
        /// exhaustively: a claim is tens of thousands of columns and this runs once.
        /// </summary>
        public static string SurveyWood(IBlockAccessor ba, BlockPos centre, int radius, int samples = 220)
        {
            if (ba == null || centre == null) return null;

            var tally = new Dictionary<string, int>();
            var probe = new BlockPos(0, 0, 0, 0);
            var rand = new Random(centre.X * 73856093 ^ centre.Z * 19349663);

            for (int i = 0; i < samples; i++)
            {
                int x = centre.X + rand.Next(-radius, radius + 1);
                int z = centre.Z + rand.Next(-radius, radius + 1);

                int ground = Ground.StandableIn(ba, x, z);
                if (ground <= 0) continue;

                // Up rather than down. A trunk stands on the ground, so the base of one is
                // a block or two above whatever the ground search settled on.
                for (int y = ground - 1; y <= ground + 6; y++)
                {
                    probe.Set(x, y, z);
                    Block b = ba.GetBlock(probe);
                    if (b?.Code == null) continue;

                    // Grown trunks only. FirstCodePart() == "log" also took log-placed,
                    // so a village founded beside a player's birch cabin decided its whole
                    // architecture was birch. Bamboo has no wood variant and falls out at
                    // the variant lookup below.
                    if (!IsGrownTrunk(b)) continue;
                    if (b.Variant == null) continue;
                    if (!b.Variant.TryGetValue(WoodGroup, out string wood) || wood == null) continue;

                    tally.TryGetValue(wood, out int had);
                    tally[wood] = had + 1;
                    break;
                }
            }

            // Null, not oak. A claim nobody can see answers with an empty tally, and
            // answering "oak" to that is a guess indistinguishable from a measurement,
            // recorded once and never revisited. The caller comes back instead.
            return Commonest(tally, MinSamples);
        }

        /// <summary>
        /// The rock under here.
        ///
        /// Read from a few shafts rather than one, because a village sited on a seam
        /// boundary should not have its whole architecture decided by the single column
        /// its cairn happens to stand on.
        /// </summary>
        public static string SurveyRock(IBlockAccessor ba, BlockPos centre, int radius, int depth = 24, int shafts = 12)
        {
            if (ba == null || centre == null) return null;

            var tally = new Dictionary<string, int>();
            var probe = new BlockPos(0, 0, 0, 0);
            var rand = new Random(centre.X * 83492791 ^ centre.Z * 29349643);

            int reach = Math.Max(1, radius / 2);

            for (int i = 0; i < shafts; i++)
            {
                int x = i == 0 ? centre.X : centre.X + rand.Next(-reach, reach + 1);
                int z = i == 0 ? centre.Z : centre.Z + rand.Next(-reach, reach + 1);

                int ground = Ground.StandableIn(ba, x, z);
                if (ground <= 0) continue;

                for (int y = ground - 1; y >= Math.Max(1, ground - depth); y--)
                {
                    probe.Set(x, y, z);
                    Block b = ba.GetBlock(probe);
                    if (b?.Code == null) continue;
                    if (b.FirstCodePart() != "rock") continue;
                    if (b.Variant == null) continue;
                    if (!b.Variant.TryGetValue(RockGroup, out string rock) || rock == null) continue;

                    tally.TryGetValue(rock, out int had);
                    tally[rock] = had + 1;
                }
            }

            // Null rather than granite, for the same reason as the wood. See above.
            return Commonest(tally, MinSamples);
        }

        /// <summary>
        /// How many hits a survey needs before it is worth calling a result. One log in
        /// two hundred samples should not decide a village's whole architecture.
        /// </summary>
        private const int MinSamples = 4;

        private static string Commonest(Dictionary<string, int> tally, int atLeast)
        {
            string best = null;
            int bestCount = 0;

            foreach (var kv in tally)
            {
                if (kv.Value <= bestCount) continue;
                best = kv.Key;
                bestCount = kv.Value;
            }

            // The winner's own count, not the total across every species. Four single
            // sightings of four different woods is not four votes for the first one.
            return bestCount >= atLeast ? best : null;
        }
    }
}

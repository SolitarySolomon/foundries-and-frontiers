using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Vintagestory.API.Common;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The block and entity code lists the mod judges the world by, read from
    /// <c>config/compat.json</c> so that a modpack or another mod can extend them.
    ///
    /// Every list here used to be written into the code. They are lists of vanilla names
    /// because that is all anyone could check them against, and a mod that adds its own
    /// soil, its own trees or its own animals had no way to tell a village about them
    /// short of a fork. Another mod extends them with an ordinary JSON patch against
    /// <c>foundriesfrontiers:config/compat.json</c> (for example
    /// <c>{ "op": "add", "path": "/naturalGround/-", "value": "marble" }</c>); the file is
    /// read in <c>AssetsFinalize</c>, after every patch has been applied.
    ///
    /// The built-in defaults below are exactly what the code used before, and they are
    /// what applies when the file is missing or does not parse, so a broken file costs
    /// one warning and changes nothing.
    ///
    /// Static, because the callers are static predicates, but replaced wholesale on every
    /// load, so nothing from one world survives into the next.
    /// </summary>
    public static class CompatLists
    {
        /// <summary>First code parts of ground worldgen lays down. Building over it is allowed.</summary>
        public static HashSet<string> NaturalGround { get; private set; }

        /// <summary>First code parts of Plant-material blocks that grow wild and may be cleared.</summary>
        public static HashSet<string> WildPlants { get; private set; }

        /// <summary>Path prefixes of a standing tree's trunk, as opposed to a log somebody placed.</summary>
        public static string[] GrownTrunkPrefixes { get; private set; }

        /// <summary>
        /// Path prefixes of blocks somebody builds with, which a quarry or a mine never
        /// cuts even though their material says Stone or Soil.
        /// </summary>
        public static string[] BuiltPrefixes { get; private set; }

        /// <summary>
        /// Whether a quarry or a mine may cut a block from another mod on its material
        /// alone. Off by default: <c>EnumBlockMaterial</c> defaults to Stone for any block
        /// that does not declare one, so most modded decor and building blocks read as
        /// rock, and taking the material at its word let a working eat them. With this off
        /// a modded block is cut only when its first code part is in
        /// <see cref="NaturalGround"/> or <see cref="WildPlants"/>.
        /// </summary>
        public static bool TrustModdedGround { get; private set; }

        /// <summary>
        /// First code parts of blocks worldgen places with a block entity (wild beehives,
        /// fruit trees, berry bushes). A village founding itself (E15) treats any other block
        /// entity in its claim as somebody's. Wild plants and grown trunks count as well.
        /// </summary>
        public static HashSet<string> WorldgenBlockEntities { get; private set; }

        /// <summary>
        /// First code parts, beyond natural ground, wild plants and the worldgen block entity
        /// list, of what worldgen leaves on the surface: trees, loose stones, snow, water, sea
        /// life. A village founding itself (E15) reads anything else at the surface of its
        /// claim as somebody's work. A path with "-placed-" in it is always somebody's.
        /// </summary>
        public static HashSet<string> NaturalSurface { get; private set; }

        /// <summary>First code parts of ground cover a street light may simply replace (E9).</summary>
        public static HashSet<string> LightCover { get; private set; }

        /// <summary>Entity code path prefixes of the animals a herder keeps.</summary>
        public static string[] LivestockPrefixes { get; private set; }

        // A static constructor rather than initialisers on the properties: those would run
        // in textual order, before the default arrays declared further down exist.
        static CompatLists() => UseDefaults();

        private static void UseDefaults()
        {
            NaturalGround = Set(DefaultNaturalGround);
            WildPlants = Set(DefaultWildPlants);
            GrownTrunkPrefixes = DefaultGrownTrunkPrefixes;
            BuiltPrefixes = DefaultBuiltPrefixes;
            TrustModdedGround = false;
            LivestockPrefixes = DefaultLivestockPrefixes;
            WorldgenBlockEntities = Set(DefaultWorldgenBlockEntities);
            LightCover = Set(DefaultLightCover);
            NaturalSurface = Set(DefaultNaturalSurface);
        }

        /// <summary>
        /// Short codes of every rock the world generates, read from the rock strata after
        /// patches. A mod that adds rock to worldgen patches that file, so its rock is
        /// natural ground here without anyone listing it, whatever its code looks like.
        /// </summary>
        public static HashSet<string> StrataRock { get; private set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static void LoadStrata(ICoreAPI api)
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                IAsset asset = api.Assets.TryGet(new AssetLocation("game", "worldgen/rockstrata.json"));
                if (asset != null)
                {
                    var strata = Newtonsoft.Json.Linq.JObject.Parse(asset.ToText());
                    if (strata["variants"] is Newtonsoft.Json.Linq.JArray variants)
                    {
                        foreach (var v in variants)
                        {
                            string code = (string)v?["blockcode"];
                            if (!string.IsNullOrWhiteSpace(code)) found.Add(new AssetLocation(code.Trim()).ToShortString());
                        }
                    }
                }
            }
            catch (Exception e)
            {
                api.Logger.Warning("[F&F] Could not read the rock strata ({0}). Modded rock must be listed in compat.json.", e.Message);
            }
            StrataRock = found;
        }
        public static void Load(ICoreAPI api)
        {
            UseDefaults();
            LoadStrata(api);

            IAsset asset = api.Assets.TryGet(new AssetLocation(FoundriesFrontiersMod.ModId, "config/compat.json"));
            if (asset == null)
            {
                api.Logger.Warning("[F&F] config/compat.json is missing. Using the built-in vanilla lists.");
                return;
            }

            CompatFile file;
            try
            {
                file = JsonConvert.DeserializeObject<CompatFile>(asset.ToText());
            }
            catch (Exception e)
            {
                api.Logger.Warning("[F&F] config/compat.json would not parse ({0}). Using the built-in vanilla lists.", e.Message);
                return;
            }

            if (file == null) return;

            // A key left out, or written as null, keeps the default rather than emptying
            // the list: an empty natural ground list would refuse every building site.
            if (file.NaturalGround != null) NaturalGround = Set(file.NaturalGround);
            if (file.WildPlants != null) WildPlants = Set(file.WildPlants);
            if (file.GrownTrunkPrefixes != null) GrownTrunkPrefixes = Clean(file.GrownTrunkPrefixes);
            if (file.BuiltPrefixes != null) BuiltPrefixes = Clean(file.BuiltPrefixes);
            if (file.LivestockPrefixes != null) LivestockPrefixes = Clean(file.LivestockPrefixes);
            if (file.WorldgenBlockEntities != null) WorldgenBlockEntities = Set(file.WorldgenBlockEntities);
            if (file.LightCover != null) LightCover = Set(file.LightCover);
            if (file.NaturalSurface != null) NaturalSurface = Set(file.NaturalSurface);
            TrustModdedGround = file.TrustModdedGround;

            api.Logger.Notification(
                "[F&F] Compat lists: {0} natural ground, {1} wild plant, {2} trunk, {3} built and {5} livestock code(s){4}.",
                NaturalGround.Count, WildPlants.Count, GrownTrunkPrefixes.Length, BuiltPrefixes.Length,
                TrustModdedGround ? ", modded ground trusted by material" : "", LivestockPrefixes.Length);
        }

        /// <summary>Whether a path starts with any of these prefixes, ignoring case.</summary>
        public static bool StartsWithAny(string path, string[] prefixes)
        {
            if (path == null) return false;
            foreach (string p in prefixes)
            {
                if (path.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// Whether a quarry, mine or workings may treat this block as ground on its material:
        /// always for a block in the game domain, and for another mod's block only when it
        /// is a rock the world generates (<see cref="StrataRock"/>), its first code part is
        /// listed as natural ground or a wild plant, or the pack has turned
        /// <see cref="TrustModdedGround"/> on. Modded leaves are let through too: a tree's
        /// leaves are nobody's property, and the callers already refuse placed leaves.
        ///
        /// The strata matter because a pit whose face column meets rock it may not cut is
        /// struck off as empty, and the village opens another pit somewhere else.
        /// </summary>
        public static bool MayCutByMaterial(Block b)
        {
            if (b == null) return false;
            if (b.BlockMaterial == EnumBlockMaterial.Leaves) return true;
            if (IsVanilla(b) || TrustModdedGround) return true;
            if (b.Code != null && StrataRock.Contains(b.Code.ToShortString())) return true;
            string first = b.FirstCodePart();
            return first != null && (NaturalGround.Contains(first) || WildPlants.Contains(first));
        }

        /// <summary>
        /// Whether a block may stand as a quarry or mine face. A face is sampled and never
        /// broken, so whatever passes here produces its drop for as long as the plot is
        /// worked: it must be Stone, hold no block entity (a quern is Stone), not be
        /// something people build with, and pass <see cref="MayCutByMaterial"/>.
        /// </summary>
        public static bool IsFaceRock(Block b)
        {
            if (b == null || b.Id == 0) return false;
            if (b.BlockMaterial != EnumBlockMaterial.Stone) return false;
            if (b.EntityClass != null) return false;
            if (StartsWithAny(b.Code?.Path, BuiltPrefixes)) return false;

            // Game domain: natural rock by code, or rock the strata place (an older rock mod
            // that ships into assets/game/ and patches the strata). Anything else of Stone
            // material is somebody's wall, and a deny list of worked stone always misses
            // some (rockpolished, aged and mossy bricks, plaster, quartz, every block with no
            // material key).
            if (IsVanilla(b))
            {
                string first = b.FirstCodePart();
                return first == "rock" || first == "crackedrock" || IsStrataRock(b);
            }
            return MayCutByMaterial(b);
        }

        /// <summary>
        /// The same for the soil, sand or gravel a quarry samples as its overburden, which
        /// is equally never broken.
        /// </summary>
        public static bool IsOverburden(Block b)
        {
            if (b == null || b.Id == 0) return false;
            if (b.BlockMaterial != EnumBlockMaterial.Soil && b.BlockMaterial != EnumBlockMaterial.Sand
                && b.BlockMaterial != EnumBlockMaterial.Gravel) return false;
            if (b.EntityClass != null) return false;
            if (StartsWithAny(b.Code?.Path, BuiltPrefixes)) return false;

            // Game domain: the same allowlist treatment as the face, for the same reason.
            if (IsVanilla(b)) return VanillaOverburden.Contains(b.FirstCodePart() ?? "");
            return MayCutByMaterial(b);
        }

        /// <summary>First code parts of the game's own natural soil, sand and gravel.</summary>
        private static readonly HashSet<string> VanillaOverburden = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "soil", "bonysoil", "forestfloor", "peat", "rawclay", "regolith",
            "gravel", "dirtygravel", "muddygravel", "sludgygravel", "sand", "sandwavy",
        };

        /// <summary>Whether worldgen places this block as rock strata.</summary>
        public static bool IsStrataRock(Block b) => b?.Code != null && StrataRock.Contains(b.Code.ToShortString());

        /// <summary>Whether a block comes from the base game rather than another mod.</summary>
        public static bool IsVanilla(Block b)
        {
            string domain = b?.Code?.Domain;
            return domain == null || domain == GlobalConstantsDefaultDomain;
        }

        private const string GlobalConstantsDefaultDomain = "game";

        private static HashSet<string> Set(IEnumerable<string> codes)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string c in codes)
            {
                if (!string.IsNullOrWhiteSpace(c)) set.Add(c.Trim());
            }
            return set;
        }

        private static string[] Clean(string[] codes)
        {
            var list = new List<string>();
            foreach (string c in codes)
            {
                if (!string.IsNullOrWhiteSpace(c)) list.Add(c.Trim());
            }
            return list.ToArray();
        }

        // --- the vanilla defaults, read off the 1.22.7 survival assets ----------------

        private static readonly string[] DefaultNaturalGround =
        {
            "soil", "bonysoil", "forestfloor", "gravel", "dirtygravel", "muddygravel", "sludgygravel",
            "sand", "sandwavy", "rock", "crackedrock", "ore", "rawclay", "peat", "regolith",
            "ice", "lakeice", "glacierice", "packedglacierice",
            "seashell", "bonyremains", "termitemound", "stalagsection", "meteorite"
        };

        private static readonly string[] DefaultWildPlants =
        {
            "tallgrass", "flower", "fern", "tallfern", "herb", "lichen", "hanginglichen",
            "mushroom", "sapling", "tallplant", "wildvine", "wildvinestatic",
            "barrelcactus", "saguarocactus", "attachingplant", "mosslayertinted"
        };

        private static readonly string[] DefaultGrownTrunkPrefixes =
        {
            "log-grown-", "log-resin-", "log-resinharvested-",
            "logsection-grown-", "lognarrow-grown-", "bamboo-grown-"
        };

        private static readonly string[] DefaultWorldgenBlockEntities =
        {
            "wildbeehive", "fruittree", "fruitingbush", "bigberrybush", "smallberrybush", "tallgrass", "mushroom", "locustnest"
        };

        private static readonly string[] DefaultNaturalSurface =
        {
            "leaves", "leavesbranchy", "leavesnarrow", "ferntree", "aquatic", "log", "logsection", "lognarrow", "bamboo", "looseboulders", "looseflints", "loosegears", "looseores", "loosestick", "loosestones", "seaweed", "waterlily", "reefblock", "coral", "glowworms", "silvertorchcactus", "aquaticplant", "crop", "snowblock", "snowlayer", "water", "saltwater", "boilingwater", "lava", "icicle", "wildfarmland", "frostedtallgrass", "flotsam"
        };

        private static readonly string[] DefaultLightCover =
        {
            "snowlayer", "tallgrass", "fern", "tallfern", "flower"
        };

        private static readonly string[] DefaultLivestockPrefixes =
        {
            "chicken", "sheep", "pig", "goat", "cow", "bighorn"
        };

        private static readonly string[] DefaultBuiltPrefixes =
        {
            "stonebrick", "cobblestone", "polishedrock", "drystone",
            "cob", "mudbrick", "rammed", "packeddirt", "drypackeddirt",
            "peatbrick", "strawbedding", "hay", "pumpkin",
            "peatpile", "charcoalpile", "coalpile"
        };

        private class CompatFile
        {
            [JsonProperty("naturalGround")] public string[] NaturalGround { get; set; }
            [JsonProperty("wildPlants")] public string[] WildPlants { get; set; }
            [JsonProperty("worldgenBlockEntities")] public string[] WorldgenBlockEntities { get; set; }
            [JsonProperty("lightCover")] public string[] LightCover { get; set; }
            [JsonProperty("naturalSurface")] public string[] NaturalSurface { get; set; }
            [JsonProperty("grownTrunkPrefixes")] public string[] GrownTrunkPrefixes { get; set; }
            [JsonProperty("builtPrefixes")] public string[] BuiltPrefixes { get; set; }
            [JsonProperty("trustModdedGround")] public bool TrustModdedGround { get; set; }
            [JsonProperty("livestockPrefixes")] public string[] LivestockPrefixes { get; set; }
        }
    }

    /// <summary>Loads <see cref="CompatLists"/> once the assets, and every patch to them, are in.</summary>
    public class CompatListsSystem : ModSystem
    {
        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

        public override double ExecuteOrder() => 0.25;

        public override void AssetsFinalize(ICoreAPI api)
        {
            base.AssetsFinalize(api);
            CompatLists.Load(api);
        }
    }
}

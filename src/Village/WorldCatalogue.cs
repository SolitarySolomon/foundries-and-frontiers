using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// What the jobs need to know about the game's own blocks, worked out by looking
    /// rather than by writing codes down.
    ///
    /// This exists because of a mistake made twice already in this project: a block code
    /// typed from memory that turned out not to exist, failing silently and looking like
    /// a logic bug for an hour. Farmland variants, crop stages, sapling types and seed
    /// names all change between game versions and are extended by other mods, so the only
    /// list that stays right is the one read out of the running game.
    ///
    /// Everything here is discovered at asset finalise and logged, so if a future version
    /// renames farmland the log says so on the first boot instead of a farmer standing in
    /// a field doing nothing.
    /// </summary>
    public class WorldCatalogue : ModSystem
    {
        /// <summary>Farmland by fertility name: "verylow", "low", "medium", "compost", "high".</summary>
        private readonly Dictionary<string, Block> farmlandByFertility =
            new Dictionary<string, Block>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Seed item to the crop block it grows into, at its first stage.</summary>
        private readonly Dictionary<string, Block> cropForSeed =
            new Dictionary<string, Block>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Every plantable seed the game knows, for picking one to sow.</summary>
        private readonly List<Item> seeds = new List<Item>();

        /// <summary>
        /// Soil by fertility name.
        ///
        /// Needed because farmland gets its nutrient levels from the soil block it was
        /// made out of, not from its own code. Laying a farmland block without telling it
        /// which soil it came from produces ground with zero fertility that reads as the
        /// best in the game, which is the worst kind of bug: it looks right and grows
        /// nothing.
        /// </summary>
        private readonly Dictionary<string, Block> soilByFertility =
            new Dictionary<string, Block>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Saplings by tree type, so a felled oak can be replaced with an oak.
        ///
        /// Derived by looking rather than by writing codes down, same as everything else
        /// here: the tree types a world offers depend on which mods are installed, and a
        /// hardcoded list would quietly stop covering half of them.
        /// </summary>
        private readonly Dictionary<string, Block> saplingByTree =
            new Dictionary<string, Block>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The cheapest working example of each tool the game offers, by tool type.
        ///
        /// Villagers need real tools rather than a work-rate multiplier, because the game
        /// puts real behaviour on them: an axe fells a whole tree where bare hands take
        /// one log. Found by asking the registry which items are tools and what tier they
        /// are, so a modded axe is as good as a vanilla one.
        /// </summary>
        private readonly Dictionary<EnumTool, Item> basicToolByType =
            new Dictionary<EnumTool, Item>();

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

        /// <summary>After the resource table, before anything asks a question of it.</summary>
        public override double ExecuteOrder() => 0.3;

        public override void AssetsFinalize(ICoreAPI api)
        {
            base.AssetsFinalize(api);

            foreach (Block block in api.World.Blocks)
            {
                string path = block?.Code?.Path;
                if (path == null) continue;

                if (block is BlockFarmland)
                {
                    // Codes look like farmland-dry-medium. The fertility is the last part,
                    // and the dry or moist part is a state the block entity manages itself,
                    // so keep the dry one as what a farmer lays down.
                    string[] parts = path.Split('-');
                    if (parts.Length >= 3 && parts[1] == "dry" && !farmlandByFertility.ContainsKey(parts[2]))
                    {
                        farmlandByFertility[parts[2]] = block;
                    }
                    continue;
                }

                if (block is BlockSapling)
                {
                    // sapling-oak-free, sapling-birch-planted, and so on. The tree type
                    // is the second part whatever the state on the end is.
                    string[] parts = path.Split('-');
                    if (parts.Length >= 2 && !saplingByTree.ContainsKey(parts[1]))
                    {
                        saplingByTree[parts[1]] = block;
                    }
                    continue;
                }

                if (block is BlockSoil)
                {
                    // soil-medium-none: fertility first, ground cover second. Only the
                    // bare variant is worth keeping, since it is the one a farmer would
                    // be turning over.
                    string[] parts = path.Split('-');
                    if (parts.Length >= 3 && parts[2] == "none" && !soilByFertility.ContainsKey(parts[1]))
                    {
                        soilByFertility[parts[1]] = block;
                    }
                }
            }

            foreach (Item item in api.World.Items)
            {
                if (item?.Code != null && item.Tool != null)
                {
                    // The lowest tier of each kind, because a village starting out should
                    // be swinging the cheapest thing that works, not a steel axe.
                    EnumTool kind = item.Tool.Value;
                    // By rank, not the declared tier: hoes, shears and the rest declare none, so
                    // the first registered (scrap, or chert) used to win. Scrap, ruined, gold,
                    // silver and the ornate ones are never a village's plain tool.
                    if (Rank(item) >= 0 && (!basicToolByType.TryGetValue(kind, out Item had)
                        || Rank(item) < Rank(had)
                        || (Rank(item) == Rank(had) && NamedFor(item, kind) && !NamedFor(had, kind))))
                    {
                        basicToolByType[kind] = item;
                    }

                    if (!toolsByType.TryGetValue(kind, out List<Item> list))
                    {
                        list = new List<Item>();
                        toolsByType[kind] = list;
                    }
                    list.Add(item);
                }

                if (item is not ItemPlantableSeed) continue;
                string path = item.Code?.Path;
                if (path == null) continue;

                seeds.Add(item);

                // seeds-turnip grows crop-turnip-1. Checked rather than assumed: if the
                // convention ever changes, this pair is simply missing and says so.
                string crop = path.StartsWith("seeds-") ? path.Substring("seeds-".Length) : null;
                if (crop == null) continue;

                Block first = api.World.GetBlock(new AssetLocation(item.Code.Domain, "crop-" + crop + "-1"));
                if (first != null) cropForSeed[path] = first;
            }

            api.Logger.Notification(
                "[F&F] World catalogue: {0} farmland grade(s), {1} soil grade(s), {2} seed(s), "
                + "{3} of them matched to a crop, {4} sapling type(s), {5} tool type(s).",
                farmlandByFertility.Count, soilByFertility.Count, seeds.Count,
                cropForSeed.Count, saplingByTree.Count, basicToolByType.Count);

            if (farmlandByFertility.Count == 0)
            {
                api.Logger.Warning("[F&F] No farmland blocks found. Farmers will not be able to till.");
            }
            if (cropForSeed.Count == 0)
            {
                api.Logger.Warning("[F&F] No seed matched a crop block. Farmers will not be able to sow.");
            }

            LoadToolTable(api);
        }

        // --- farmland ---------------------------------------------------------------

        /// <summary>
        /// The farmland a village of this tier lays down, as a fertility name.
        ///
        /// This is the soil grade ladder, and it is deliberately the same ladder the
        /// earth pool hands out: a village can only lay down ground it can produce.
        /// </summary>
        public static string FertilityForTier(int tier)
        {
            if (tier >= 5) return "high";
            if (tier >= 3) return "compost";
            if (tier >= 2) return "medium";
            if (tier >= 1) return "low";
            return "verylow";
        }

        /// <summary>
        /// The best farmland this village knows how to lay, falling back down the ladder
        /// when a grade is missing rather than refusing to farm at all.
        /// </summary>
        public Block FarmlandFor(int tier)
        {
            string[] ladder = { "verylow", "low", "medium", "compost", "high" };
            int want = Math.Min(tier >= 5 ? 4 : tier >= 3 ? 3 : tier, ladder.Length - 1);

            for (int i = want; i >= 0; i--)
            {
                if (farmlandByFertility.TryGetValue(ladder[i], out Block block)) return block;
            }
            return null;
        }

        /// <summary>
        /// The soil a village of this tier lays under its fields, which is what tells the
        /// resulting farmland how fertile it is.
        /// </summary>
        public Block SoilFor(int tier)
        {
            string[] ladder = { "verylow", "low", "medium", "compost", "high" };
            int want = GradeForTier(tier);

            for (int i = want; i >= 0; i--)
            {
                if (soilByFertility.TryGetValue(ladder[i], out Block block)) return block;
            }
            return null;
        }

        /// <summary>How good the farmland already at a position is, on the same ladder.</summary>
        public static int GradeOfFarmland(Block block)
        {
            string path = block?.Code?.Path;
            if (path == null) return -1;

            if (path.EndsWith("-verylow")) return 0;
            if (path.EndsWith("-low")) return 1;
            if (path.EndsWith("-medium")) return 2;
            if (path.EndsWith("-compost")) return 3;
            if (path.EndsWith("-high")) return 4;
            return -1;
        }

        /// <summary>Which grade a village of this tier lays, for comparing against the above.</summary>
        public static int GradeForTier(int tier)
            => tier >= 5 ? 4 : tier >= 3 ? 3 : Math.Min(tier, 2);

        // --- tools ------------------------------------------------------------------

        /// <summary>The simplest tool of this kind the game offers, or null.</summary>
        public Item BasicTool(EnumTool kind)
            => basicToolByType.TryGetValue(kind, out Item item) ? item : null;

        /// <summary>Every tool of a kind, cheapest first. For picking one a village can make.</summary>
        private readonly Dictionary<EnumTool, List<Item>> toolsByType =
            new Dictionary<EnumTool, List<Item>>();

        /// <summary>
        /// The best tool of this kind at or below the tier given, or null.
        ///
        /// "At or below" rather than "exactly", because tool tiers are not contiguous in
        /// every world and a village that can make bronze should not be stuck when the
        /// only bronze axe is missing.
        /// </summary>
        public Item ToolUpToTier(EnumTool kind, int maxTier, bool nonMetalOnly = false)
        {
            if (!toolsByType.TryGetValue(kind, out List<Item> list)) return null;

            Item best = null;
            foreach (Item item in list)
            {
                int rank = Rank(item);
                if (rank < 0 || rank > maxTier) continue;
                if (nonMetalOnly && IsMetal(item)) continue;
                if (best == null || rank > Rank(best)
                    || (rank == Rank(best) && NamedFor(item, kind) && !NamedFor(best, kind)))
                {
                    best = item;
                }
            }
            return best;
        }

        /// <summary>
        /// Whether an item is the plain tool of its kind rather than something else that
        /// declares the same kind. The prospecting pick declares itself a Pickaxe at the
        /// same tier as the copper pickaxe (both 2, read from the 1.22.7 itemtypes), and
        /// whichever the item list happened to reach first used to win, so a village
        /// could make prospecting picks for its quarriers. On a tie, the item whose code
        /// names the kind ("pickaxe-copper" for Pickaxe) is preferred.
        /// </summary>
        private static bool NamedFor(Item item, EnumTool kind)
            => item?.Code?.Path?.StartsWith(kind.ToString().ToLowerInvariant() + "-") == true;

        /// <summary>The best tool a village of this tier could make for this trade.</summary>
        public Item ToolFor(EnumTrade trade, int villageTier, bool metalAllowed = true)
        {
            if (!toolByTrade.TryGetValue(trade, out EnumTool kind)) return null;

            int[] ladder = FFConfig.Current.Villager.BestToolTierByVillageTier;
            int max = ladder == null || ladder.Length == 0
                ? 0
                : ladder[Math.Clamp(villageTier, 0, ladder.Length - 1)];

            // E6: no smith, no metal. Judged by the tool's material, not its tier: hoes,
            // shovels and shears declare no tier, so a tier cap let a copper hoe through.
            // A kind with no stone tool at all falls back to BasicTool, the plainest metal.
            if (!metalAllowed) return ToolUpToTier(kind, max, nonMetalOnly: true) ?? BasicTool(kind);
            return ToolUpToTier(kind, max) ?? BasicTool(kind);
        }

        /// <summary>
        /// A tool's place on the village's ladder, for choosing and comparing tools of one kind:
        /// the declared tool tier for stone, and for metal the metal's own step (copper 2,
        /// the bronzes 3, iron 4, steel 5), since most kinds declare no tier at all and every
        /// variant of them reads 0 (1.22.7 itemtypes). -1 for a tool no village makes: scrap,
        /// ruined, gold, silver, the ornate ones, admin. A mod's metal takes its declared
        /// tier, at least copper's.
        /// </summary>
        public static int Rank(Item tool)
        {
            if (tool == null) return -1;
            if (!IsMetal(tool)) return tool.ToolTier;
            switch (tool.Variant?["metal"] ?? tool.Variant?["material"])
            {
                case "copper": return 2;
                case "tinbronze": case "bismuthbronze": case "blackbronze": return 3;
                case "iron": case "meteoriciron": return 4;
                case "steel": return 5;
                case "scrap": case "ruined": case "gold": case "silver": case "ornategold":
                case "ornatesilver": case "admin": case "brass": case "hacking": case "erel":
                    return -1;
                default: return Math.Max(2, tool.ToolTier);
            }
        }

        /// <summary>Whether a tool's head is metal, by its material variant (a smith's work, E6).</summary>
        public static bool IsMetal(Item tool)
        {
            if (tool == null) return false;
            // Anything with a metal variant is metal, whatever the metal (a mod's too).
            if (tool.Variant?["metal"] != null) return true;
            string m = tool.Variant?["material"];
            if (m == null) return tool.ToolTier >= 2;
            // The other way round for "material": name what is not metal, so a mod's metal
            // spear or axe is not taken for stone. From the 1.22.7 tool itemtypes.
            if (m.StartsWith("bone")) return false;
            switch (m)
            {
                case "chert": case "granite": case "andesite": case "basalt": case "obsidian":
                case "peridotite": case "flint": case "wood": case "stone":
                // Armour materials that are not metal: a leather jerkin is the leatherworker's (E7a).
                case "leather": case "linen":
                    return false;
                default:
                    // Unknown: taken as metal, the safe way. A mod stone tool is left to the smith.
                    return true;
            }
        }

        /// <summary>Which tool type each trade works with, loaded from config/tools.json.</summary>
        private readonly Dictionary<EnumTrade, EnumTool> toolByTrade =
            new Dictionary<EnumTrade, EnumTool>();

        /// <summary>
        /// What a villager of this trade works with, or null if their work is not done
        /// with something in the hand.
        ///
        /// A table rather than a switch because it is a balance decision, not a rule:
        /// whether a herder carries shears or a knife is exactly the sort of thing worth
        /// arguing with without a rebuild.
        /// </summary>
        public Item ToolFor(EnumTrade trade)
            => toolByTrade.TryGetValue(trade, out EnumTool kind) ? BasicTool(kind) : null;

        /// <summary>What each trade carries, for the trades listing.</summary>
        public string ToolNameFor(EnumTrade trade)
        {
            Item item = ToolFor(trade);
            if (item != null) return item.Code.ToShortString();

            return toolByTrade.TryGetValue(trade, out EnumTool kind)
                ? "wants a " + kind.ToString().ToLowerInvariant() + ", none in this world"
                : "nothing";
        }

        private void LoadToolTable(ICoreAPI api)
        {
            IAsset asset = api.Assets.TryGet(
                new AssetLocation(FoundriesFrontiersMod.ModId, "config/tools.json"));

            if (asset == null)
            {
                api.Logger.Warning("[F&F] config/tools.json missing. Villagers will work bare handed.");
                return;
            }

            Dictionary<string, string> table;
            try
            {
                table = Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<string, string>>(asset.ToText());
            }
            catch (Exception e)
            {
                api.Logger.Error("[F&F] config/tools.json would not parse: {0}", e.Message);
                return;
            }

            if (table == null) return;

            foreach (var kv in table)
            {
                if (kv.Key.StartsWith("//")) continue;

                if (!Enum.TryParse(kv.Key, true, out EnumTrade trade))
                {
                    api.Logger.Warning("[F&F] tools.json names an unknown trade '{0}'.", kv.Key);
                    continue;
                }
                if (!Enum.TryParse(kv.Value, true, out EnumTool kind))
                {
                    api.Logger.Warning(
                        "[F&F] tools.json gives {0} an unknown tool type '{1}'.", kv.Key, kv.Value);
                    continue;
                }

                toolByTrade[trade] = kind;

                if (BasicTool(kind) == null)
                {
                    api.Logger.Warning(
                        "[F&F] Nothing in this world is a {0}, so a {1} will work bare handed.",
                        kind, trade);
                }
            }

            api.Logger.Notification("[F&F] Tool table: {0} trade(s) carry something.", toolByTrade.Count);
        }

        // --- trees ------------------------------------------------------------------

        public bool HasSaplings => saplingByTree.Count > 0;

        /// <summary>
        /// The sapling for the kind of tree this log came from.
        ///
        /// Log codes look like log-grown-oak-ud, so the tree type is the third part. If
        /// that does not match anything known, any sapling is better than none: a village
        /// that cannot replant is a village that runs out of wood.
        /// </summary>
        public Block SaplingForLog(Block log, Random rand)
        {
            if (saplingByTree.Count == 0) return null;

            string path = log?.Code?.Path;
            if (path != null)
            {
                string[] parts = path.Split('-');
                for (int i = 0; i < parts.Length; i++)
                {
                    if (saplingByTree.TryGetValue(parts[i], out Block match)) return match;
                }
            }

            var any = new List<Block>(saplingByTree.Values);
            return any[rand.Next(any.Count)];
        }

        // --- crops ------------------------------------------------------------------

        public bool CanSow => cropForSeed.Count > 0;

        /// <summary>Every seed code that has a crop block behind it.</summary>
        public IEnumerable<string> SeedCodes => cropForSeed.Keys;

        /// <summary>The crop a seed code grows, or null.</summary>
        public Block CropFor(string seedCode)
        {
            if (seedCode == null) return null;
            return cropForSeed.TryGetValue(seedCode, out Block crop) ? crop : null;
        }

        /// <summary>The seed item behind a seed code, or null.</summary>
        public Item SeedFor(string seedCode)
        {
            Item seed = null;
            return Resolve(seedCode, ref seed) ? seed : null;
        }

        // --- what will actually live here --------------------------------------------

        /// <summary>
        /// Degrees of headroom a crop needs at each end of the year before the mod calls
        /// it viable.
        ///
        /// Crops in this game do not die of thirst. Dry ground stops them growing and
        /// leaves them standing. What kills them is two days' worth of temperature below
        /// the crop's own ColdDamageBelow or above its HeatDamageAbove. There used to be
        /// a second survival test next to this one that nothing called; one number and
        /// one code path, so the founding kit and the re-sowing check cannot disagree
        /// about what lives here.
        /// </summary>
        public const float SurvivalMargin = 2f;

        /// <summary>
        /// The coldest and warmest it gets here over a year, sampled month by month.
        ///
        /// Twelve reads once per village, not per tile per tick. Returns false if the
        /// world will not answer, and the caller should then let the crop through rather
        /// than refuse everything: a village that plants nothing is worse than a village
        /// that plants something risky.
        /// </summary>
        public static bool TemperatureRange(ICoreServerAPI sapi, BlockPos pos, out float low, out float high)
        {
            low = 0;
            high = 0;

            if (sapi?.World?.BlockAccessor == null || pos == null) return false;

            // **Refuse to answer for ground the server has not loaded.**
            //
            // ForSuppliedDate_TemperatureOnly does not return null for an unloaded map
            // region the way every other mode does. It returns a hardcoded four degrees
            // and skips the seasonal handler entirely, so twelve samples all come back as
            // exactly 4.0 and look for all the world like a mild, stable climate. A
            // village founded on that gets a seed kit chosen from an engine placeholder,
            // and the rule in this project is that numbers come from the game rather than
            // from anybody typing them, which an engine fallback constant is not.
            // Asked through the engine rather than by working out which map region this
            // is: every other climate mode returns null for an unloaded region, and only
            // this one substitutes a constant, so a null from WorldGenValues is the
            // engine itself saying it cannot see the ground here.
            if (sapi.World.BlockAccessor.GetClimateAt(pos, EnumGetClimateMode.WorldGenValues) == null)
            {
                return false;
            }

            double year = sapi.World.Calendar.DaysPerYear;
            float hoursPerDay = sapi.World.Calendar.HoursPerDay;
            if (year <= 0 || hoursPerDay <= 0) return false;

            double day0 = Math.Floor(sapi.World.Calendar.TotalDays);

            // **Both ends of the day as well as both ends of the year.**
            //
            // The seasonal handler adds a time-of-day term worth up to nine degrees
            // either side, coldest around the fourth hour. Sampling twelve months at the
            // same hour therefore misses the coldest hour of the coldest night by most of
            // that, and the cold that kills a crop happens at night. Two reads a month:
            // the coldest hour and the warmest.
            double coldHour = 4.0 / hoursPerDay;
            double warmHour = 16.0 / hoursPerDay;

            bool any = false;

            for (int i = 0; i < 12; i++)
            {
                double month = day0 + year * i / 12.0;

                for (int half = 0; half < 2; half++)
                {
                    ClimateCondition c = sapi.World.BlockAccessor.GetClimateAt(
                        pos, EnumGetClimateMode.ForSuppliedDate_TemperatureOnly,
                        month + (half == 0 ? coldHour : warmHour));

                    if (c == null) continue;

                    if (!any) { low = high = c.Temperature; any = true; continue; }

                    if (c.Temperature < low) low = c.Temperature;
                    if (c.Temperature > high) high = c.Temperature;
                }
            }

            return any;
        }

        /// <summary>
        /// The seed codes worth handing a village founded here, best first.
        ///
        /// Ordered by how much room the crop has at both ends of the year, so a village
        /// on a margin gets the hardiest thing that grows there rather than whatever came
        /// first out of the dictionary.
        /// </summary>
        public List<string> SeedsThatSurvive(ICoreServerAPI sapi, BlockPos pos, out bool measured, float margin = SurvivalMargin)
        {
            var ok = new List<string>();
            measured = false;
            if (sapi == null || pos == null) return ok;

            measured = TemperatureRange(sapi, pos, out float low, out float high);

            // Nothing measurable, so nothing to say. An empty list from an unmeasured
            // spot means "ask again later", not "nothing grows here", and the caller has
            // to be able to tell those apart or a village gets written off for standing
            // in an unloaded chunk.
            if (!measured) return ok;

            var scored = new List<(string Code, float Room)>();

            foreach (var kv in cropForSeed)
            {
                BlockCropProperties props = kv.Value?.CropProps;
                if (props == null) continue;

                // SurvivalMargin at both ends, the one number the whole mod judges
                // survival by. A kit chosen to a finer tolerance than the re-sowing check
                // would hand a village crops the same code would later call doomed.
                float coldRoom = low - (props.ColdDamageBelow + margin);
                float heatRoom = (props.HeatDamageAbove - margin) - high;
                if (coldRoom <= 0 || heatRoom <= 0) continue;

                scored.Add((kv.Key, Math.Min(coldRoom, heatRoom)));
            }

            scored.Sort((a, b) => b.Room.CompareTo(a.Room));
            foreach (var one in scored) ok.Add(one.Code);
            return ok;
        }

        /// <summary>
        /// A seed the village would sow, and the crop it becomes.
        ///
        /// Random from what the game has rather than a favourite, because a field of one
        /// crop is both duller to look at and worse for the game's own nutrient system,
        /// which the farmer's rotation will read later.
        /// </summary>
        public bool PickSeed(Random rand, out Item seed, out Block crop)
        {
            seed = null;
            crop = null;
            if (cropForSeed.Count == 0) return false;

            var codes = new List<string>(cropForSeed.Keys);
            string pick = codes[rand.Next(codes.Count)];

            crop = cropForSeed[pick];
            return Resolve(pick, ref seed) && crop != null;
        }

        /// <summary>
        /// The crop this ground most wants: the one that feeds on whatever nutrient the
        /// soil still has most of.
        ///
        /// This is the game's own N, P and K, read off the farmland rather than modelled
        /// separately. Every crop declares which nutrient it eats, so a field that has
        /// been growing cabbage until its nitrogen is gone will be sown with something
        /// that wants phosphorus instead, and the nitrogen recovers while that grows.
        ///
        /// It is the difference between a village that farms and a village that plants
        /// things, and it is deliberately gated on tier: a hamlet scatters seed, a proper
        /// settlement rotates.
        /// </summary>
        public bool PickSeedFor(float[] nutrients, Random rand, out Item seed, out Block crop)
        {
            seed = null;
            crop = null;
            if (cropForSeed.Count == 0) return false;
            if (nutrients == null || nutrients.Length < 3) return PickSeed(rand, out seed, out crop);

            // Whichever of N, P and K is least depleted.
            int best = 0;
            for (int i = 1; i < 3; i++) if (nutrients[i] > nutrients[best]) best = i;
            var want = (EnumSoilNutrient)best;

            var matching = new List<string>();
            foreach (var kv in cropForSeed)
            {
                if (kv.Value?.CropProps?.RequiredNutrient == want) matching.Add(kv.Key);
            }

            // Nothing eats what this ground has spare, so plant anything and let the
            // fertility system do the rest.
            if (matching.Count == 0) return PickSeed(rand, out seed, out crop);

            string pick = matching[rand.Next(matching.Count)];
            crop = cropForSeed[pick];
            return Resolve(pick, ref seed) && crop != null;
        }

        private bool Resolve(string seedCode, ref Item seed)
        {
            foreach (Item item in seeds)
            {
                if (item.Code?.Path == seedCode) { seed = item; return true; }
            }
            return false;
        }

        /// <summary>Whether this block is a crop that is ready to take.</summary>
        public static bool IsRipeCrop(IWorldAccessor world, Block block, Vintagestory.API.MathTools.BlockPos pos)
        {
            if (block is not BlockCrop crop) return false;

            // Ask the farmland underneath rather than reading the stage off the code.
            // A crop can sit on ground with no block entity, in which case fall back to
            // comparing its stage against the last one the block declares.
            if (world.BlockAccessor.GetBlockEntity(pos.DownCopy()) is BlockEntityFarmland farm)
            {
                return farm.HasRipeCrop();
            }

            int stage = crop.CurrentCropStage;
            int last = block.CropProps?.GrowthStages ?? 0;
            return last > 0 && stage >= last;
        }
    }
}

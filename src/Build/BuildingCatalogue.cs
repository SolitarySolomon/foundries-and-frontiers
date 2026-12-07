using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FoundriesFrontiers
{
    /// <summary>
    /// What a village is trying to achieve by putting a building up.
    ///
    /// A settlement does not want "a farmhouse", it wants somewhere for another four
    /// people to sleep, and the farmhouse is one answer. Keeping the need separate from
    /// the building is what lets a culture answer the same need with a different shape,
    /// and what lets the brain reason about a village at all.
    /// </summary>
    public enum EnumBuildingNeed
    {
        /// <summary>Beds. The thing population growth is gated on.</summary>
        Housing = 0,

        /// <summary>A workstation for a trade, which is what makes that trade possible.</summary>
        Workshop = 1,

        /// <summary>Somewhere to keep things.</summary>
        Storage = 2,

        /// <summary>Water, warmth, a well, a fire. The things that make a place liveable.</summary>
        Amenity = 3,

        /// <summary>Walls, gates, towers.</summary>
        Defence = 4,

        /// <summary>The square, the monument, the things a village builds because it can.</summary>
        Civic = 5
    }

    /// <summary>
    /// What a schematic cannot know about itself, written by hand next to it.
    ///
    /// A .json export knows its blocks and its size and nothing else. It does not know
    /// which culture builds it, which need it answers, which trade it houses or how far
    /// up the ladder it belongs. Those are design decisions, so they live in a manifest
    /// rather than being guessed from the file name.
    /// </summary>
    public class BuildingManifest
    {
        /// <summary>Schematic file name without its extension.</summary>
        [JsonProperty] public string Code;

        /// <summary>Shown in game. Falls back to the code.</summary>
        [JsonProperty] public string Name;

        /// <summary>Which cultures build it. Empty means all of them.</summary>
        [JsonProperty] public string[] Cultures = Array.Empty<string>();

        [JsonProperty] public EnumBuildingNeed Need = EnumBuildingNeed.Housing;

        /// <summary>Which trade this houses, for a workshop. Ignored otherwise.</summary>
        [JsonProperty] public EnumTrade Houses = EnumTrade.Headman;

        /// <summary>Earliest tier a village will put this up.</summary>
        [JsonProperty] public int Tier;

        /// <summary>
        /// Roughly how good it is, for the tier gate that reads building quality.
        /// One for a hovel, five for something a town would be proud of.
        /// </summary>
        [JsonProperty] public int Quality = 1;

        /// <summary>How many of these one village will ever want. Zero means no limit.</summary>
        [JsonProperty] public int MaxPerVillage;

        /// <summary>
        /// What this becomes when the village reaches a higher tier: the codes of the
        /// buildings that may replace it on its own ground. A village picks the one its
        /// culture builds and its tier allows, so a list naming every culture's version
        /// (a campfire to each culture's commons firepit) is how one building upgrades
        /// differently in different villages. Empty means it is never replaced.
        /// </summary>
        [JsonProperty] public string[] UpgradesTo = Array.Empty<string>();
    }

    /// <summary>
    /// One building the village knows how to put up: its blocks, its two costs, and what
    /// it is for.
    ///
    /// **Both costs are read out of the schematic and neither is written by hand.** The
    /// bill of blocks is what physically gets placed, fifteen oak logs and six planks.
    /// The ledger cost is what those blocks are worth in pool value, so fifteen logs at
    /// four each plus six planks at one is sixty six wood. The village pays the pool cost
    /// and the builder places the blocks.
    ///
    /// That split is the whole point. It is what lets a village that only has firewood
    /// still afford a log cabin: it has the wood, and turning wood into the shape the
    /// building needs is the craft chain's job, gated by tier. A settlement with no saw
    /// cannot spend its wood on anything that needs planks.
    /// </summary>
    public class BuildingPlan
    {
        public string Code;
        public BuildingManifest Manifest;
        public BlockSchematic Schematic;

        /// <summary>
        /// Whether config/buildings.json has an entry for this schematic. A plan without one
        /// has a placeholder manifest so it can be inspected and built by command, and is
        /// never chosen by a village.
        /// </summary>
        public bool Listed;

        /// <summary>Block code to how many of it the building needs.</summary>
        public readonly Dictionary<string, int> BillOfBlocks = new Dictionary<string, int>();

        /// <summary>Pool value the village must have before work can start.</summary>
        public readonly float[] LedgerCost = new float[VillageResources.Count];

        /// <summary>Blocks that are not air. Drives how long it takes to build.</summary>
        public int SolidBlockCount;

        /// <summary>
        /// Blocks nothing could put a price on. A high number here means a building the
        /// village is getting most of for free, which is worth seeing rather than
        /// discovering later as an economy that does not bite.
        /// </summary>
        public int Unpriced;

        /// <summary>
        /// Where each block goes, relative to the building's corner, and which block it is.
        ///
        /// Decoded once at load through the schematic's own unpacking rather than by
        /// picking the packed integer apart by hand here. The bit layout is an internal
        /// detail of the engine's file format and has no business being reimplemented in
        /// this mod, where it would keep working right up until the day it silently did
        /// not.
        ///
        /// The blocks are resolved, not raw ids. **The numbers in a schematic's BlockIds
        /// are keys into its own BlockCodes table, not block ids in this world**, and
        /// they came from whichever machine exported the file. Treating one as a live id
        /// means building a house out of whatever happens to sit at that slot in the
        /// player's registry, which changes the moment they install another mod. So every
        /// id goes through BlockCodes and back through the world's own lookup.
        /// </summary>
        public readonly List<(BlockPos Offset, Block Block)> Layout =
            new List<(BlockPos, Block)>();

        public int SizeX => Schematic?.SizeX ?? 0;
        public int SizeY => Schematic?.SizeY ?? 0;
        public int SizeZ => Schematic?.SizeZ ?? 0;

        // --- facing ------------------------------------------------------------------

        /// <summary>
        /// The same building, turned. Index 0 to 3 for 0, 90, 180 and 270 degrees.
        ///
        /// Built the first time somebody asks for that angle and kept, because rotating a
        /// schematic unpacks and repacks every block in it and a village will place the
        /// same four houses over and over.
        ///
        /// Slot 0 is the original and is never a copy. The other three are clones, so
        /// nothing here can corrupt the file that was loaded off disk.
        /// </summary>
        private readonly BlockSchematic[] turned = new BlockSchematic[4];

        private readonly List<(BlockPos Offset, Block Block)>[] turnedLayouts
            = new List<(BlockPos, Block)>[4];

        private readonly int[] turnedSizeX = new int[4];
        private readonly int[] turnedSizeZ = new int[4];

        /// <summary>
        /// Degrees to slot. Truncates, so only right angles should ever be passed, which
        /// is all a build site ever stores.
        /// </summary>
        public static int Slot(int angle)
            => ((angle / 90 % 4) + 4) % 4;

        /// <summary>
        /// Whether this building really can be turned to that angle.
        ///
        /// False when the rotation was attempted and failed, in which case the building
        /// is placed facing north and anything that tells a player which way it faces has
        /// to say north. Reporting the angle that was wanted rather than the one that
        /// happened is how a village ends up with a house whose door is in a different
        /// wall from the one the command claims.
        /// </summary>
        public bool CanFace(IWorldAccessor world, int angle)
        {
            int slot = Slot(angle);
            if (slot == 0) return true;

            Build(world, slot);
            return turned[slot] != null;
        }

        public BlockSchematic SchematicFor(IWorldAccessor world, int angle)
        {
            Build(world, Slot(angle));
            return turned[Slot(angle)] ?? Schematic;
        }

        public List<(BlockPos Offset, Block Block)> LayoutFor(IWorldAccessor world, int angle)
        {
            int slot = Slot(angle);
            Build(world, slot);
            return turnedLayouts[slot] ?? Layout;
        }

        public int SizeXFor(IWorldAccessor world, int angle)
        {
            int slot = Slot(angle);
            Build(world, slot);
            return turnedSizeX[slot] > 0 ? turnedSizeX[slot] : SizeX;
        }

        public int SizeZFor(IWorldAccessor world, int angle)
        {
            int slot = Slot(angle);
            Build(world, slot);
            return turnedSizeZ[slot] > 0 ? turnedSizeZ[slot] : SizeZ;
        }

        private void Build(IWorldAccessor world, int slot)
        {
            if (slot == 0 || turnedLayouts[slot] != null || Schematic == null || world == null) return;

            BlockSchematic copy;
            try
            {
                copy = Schematic.ClonePacked();
                copy.Init(world.BlockAccessor);
                copy.TransformWhilePacked(world, EnumOrigin.MiddleCenter, slot * 90);
            }
            catch (Exception e)
            {
                world.Logger.Warning(
                    "[F&F] Could not turn {0} by {1} degrees: {2}. It will be built facing north.",
                    Code, slot * 90, e.Message);
                turnedLayouts[slot] = Layout;
                turnedSizeX[slot] = SizeX;
                turnedSizeZ[slot] = SizeZ;
                return;
            }

            var built = new List<(BlockPos, Block)>();
            List<int> ids = copy.BlockIds;

            // Offsets are already relative to the turned schematic's own corner: the
            // transform ends by repacking against the minimum over every block it holds.
            //
            // Do NOT shift them again here. The obvious looking "pull the corner back to
            // zero" pass is a bug, because the minimum this loop can see is over the
            // FILTERED blocks, with air, meta markers and filler dropped. A schematic
            // with a filler course under it would have its walls moved down a block while
            // the fittings, which come off the same schematic untouched at Finish time,
            // stayed where they were. Every chest and bed in the house would then miss
            // its block and quietly place nothing.
            BlockPos[] offsets = copy.GetJustPositions(new BlockPos(0, 0, 0, 0));
            var codes = copy.BlockCodes;

            int n = Math.Min(ids?.Count ?? 0, offsets?.Length ?? 0);

            for (int i = 0; i < n; i++)
            {
                int key = ids[i];
                if (key == 0) continue;
                if (codes == null || !codes.TryGetValue(key, out AssetLocation code) || code == null) continue;

                Block block = world.GetBlock(code);
                if (block == null || block.Id == 0) continue;
                if (code.Path.StartsWith("meta-")) continue;
                if (copy.IsFillerOrPath(block)) continue;

                built.Add((offsets[i], block));
            }

            if (built.Count == 0)
            {
                turnedLayouts[slot] = Layout;
                turnedSizeX[slot] = SizeX;
                turnedSizeZ[slot] = SizeZ;
                return;
            }

            turned[slot] = copy;
            turnedLayouts[slot] = built;

            // The schematic's own extent, the same measure slot 0 reports. Measuring the
            // filtered blocks instead would give a tighter box for a turned building than
            // for an unturned one, and two neighbours sited at different angles would be
            // checked for overlap against boxes of different kinds.
            turnedSizeX[slot] = copy.SizeX;
            turnedSizeZ[slot] = copy.SizeZ;
        }

        public string Name => string.IsNullOrEmpty(Manifest?.Name) ? Code : Manifest.Name;

        /// <summary>Whether a culture of this name builds it.</summary>
        public bool BuiltBy(string cultureCode)
        {
            if (Manifest?.Cultures == null || Manifest.Cultures.Length == 0) return true;
            foreach (string c in Manifest.Cultures)
            {
                if (string.Equals(c, cultureCode, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public string CostLine()
        {
            var parts = new List<string>();
            foreach (EnumVillageResource r in VillageResources.All)
            {
                float v = LedgerCost[(int)r];
                if (v > 0.01f) parts.Add(v.ToString("0.#") + " " + r.ToString().ToLowerInvariant());
            }
            return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
        }
    }

    /// <summary>
    /// Loads every schematic the mod ships, works out what each one costs, and answers
    /// "what should this village build next".
    ///
    /// Nothing in Phase D can place a building without this. It is deliberately tolerant
    /// of finding no schematics at all: that is the state the mod ships in until the
    /// placeholder structures exist, and a catalogue that threw on an empty folder would
    /// make the mod unloadable in exactly that state.
    /// </summary>
    public class BuildingCatalogue : ModSystem
    {
        private readonly Dictionary<string, BuildingPlan> plans =
            new Dictionary<string, BuildingPlan>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Problems found at load, kept so a command can show them in game.</summary>
        private readonly List<string> complaints = new List<string>();

        private BlockPricer pricer = new BlockPricer();

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

        /// <summary>After the resource table, since costing a building needs it.</summary>
        public override double ExecuteOrder() => 0.35;

        public IEnumerable<BuildingPlan> All => plans.Values;

        /// <summary>
        /// What one block costs the village, priced the way every schematic block is. For
        /// material a site uses beyond its plan, such as fill under a floor.
        /// </summary>
        public bool PriceOf(Block block, out EnumVillageResource pool, out float value)
            => pricer.PriceOf(block, out pool, out value);

        public int Count => plans.Count;

        public IReadOnlyList<string> Complaints => complaints;

        /// <summary>Where the block prices came from, for the report.</summary>
        public string PricingReport => pricer.Report();

        public BuildingPlan Get(string code)
            => code != null && plans.TryGetValue(code, out BuildingPlan p) ? p : null;

        public override void StartServerSide(ICoreServerAPI api)
        {
            base.StartServerSide(api);

            // Loaded here rather than at asset finalise because costing a schematic needs
            // the world's block registry to resolve ids, and that is not ready earlier.
            api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, () => Load(api));
        }

        private void Load(ICoreServerAPI api)
        {
            plans.Clear();
            complaints.Clear();

            pricer = LoadPricer(api);
            pricer.Prepare(api, api.ModLoader.GetModSystem<ResourceTable>());
            Dictionary<string, BuildingManifest> manifests = LoadManifests(api);
            // loadAsset defaults to true and must stay that way. Passing false leaves
            // every asset unhydrated, so ToText returns "" and each schematic fails to
            // parse with no error text at all. That looked exactly like an empty folder.
            //
            // The trailing slash matters: GetMany is an ordinal prefix match with no path
            // boundary, so without it a folder called worldgen/schematics-old would be
            // read as schematics too.
            List<IAsset> all = api.Assets.GetMany("worldgen/schematics/", FoundriesFrontiersMod.ModId);

            // GetMany returns everything under the path, not just schematics, and the
            // folder has a README in it telling whoever builds these how to export one.
            // Feeding that to the schematic parser produced a warning every startup and,
            // worse, meant the "no schematics yet" branch below never fired: the log said
            // "loaded 0" next to a parse failure, which is exactly the looks-broken state
            // this loader was written to avoid.
            var assets = new List<IAsset>();
            if (all != null)
            {
                foreach (IAsset a in all)
                {
                    if (a?.Name != null && a.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        assets.Add(a);
                    }
                }
            }

            // Every complaint gathered from here on is written out at the end, whichever
            // way this goes. The empty-folder branch used to return before the warning
            // loop, and an empty folder is how the mod ships, so a missing or unparsable
            // buildcosts.json or buildings.json said nothing in the log at all.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (assets.Count == 0)
            {
                api.Logger.Notification(
                    "[F&F] No building schematics found. Villages will not build anything until "
                    + "some are exported into assets/foundriesfrontiers/worldgen/schematics/.");
            }
            else
            {
                var table = api.ModLoader.GetModSystem<ResourceTable>();

                foreach (IAsset asset in assets)
                {
                    // Case insensitively, to match the filter above. Stripping ordinally left
                    // a file exported as Cottage.JSON carrying its extension in its code, so it
                    // missed its manifest entry and complained that it had none.
                    string code = asset.Name;
                    if (code.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        code = code.Substring(0, code.Length - 5);
                    }

                    // asset.Name is the bare file name, so two schematics with the same name in
                    // different subfolders would silently overwrite one another and a village
                    // would build whichever won. Checked against every name seen, not every
                    // plan loaded, so a broken first copy does not let a second one in.
                    if (!seen.Add(code))
                    {
                        complaints.Add("There is more than one schematic called " + code
                            + ". Only the first is used; rename the others.");
                        continue;
                    }

                    BuildingPlan plan = LoadOne(api, asset, code, manifests, table);
                    if (plan != null) plans[code] = plan;
                }

                CheckCultures(api);
                CheckUpgrades();

                api.Logger.Notification("[F&F] Loaded {0} building schematic(s).", plans.Count);
                if (plans.Count > 0) api.Logger.Notification("[F&F] Block prices: {0}.", pricer.Report());
            }

            // The other half of "this schematic has no manifest entry": a manifest entry
            // with no schematic, which is a typo in a code or a file that never got
            // exported, and was never checked at all.
            foreach (string code in manifests.Keys)
            {
                if (!seen.Contains(code))
                {
                    complaints.Add("config/buildings.json lists " + code
                        + " but there is no schematic of that name in worldgen/schematics/.");
                }
            }

            foreach (string complaint in complaints) api.Logger.Warning("[F&F] {0}", complaint);
        }

        private BuildingPlan LoadOne(
            ICoreServerAPI api, IAsset asset, string code,
            Dictionary<string, BuildingManifest> manifests, ResourceTable table)
        {
            BlockSchematic schematic;
            try
            {
                string error = null;
                schematic = BlockSchematic.LoadFromString(asset.ToText(), ref error);
                if (schematic == null)
                {
                    complaints.Add(code + " would not load: "
                        + (string.IsNullOrEmpty(error)
                            ? "it parsed to nothing, so the file is probably empty or not a schematic"
                            : error));
                    return null;
                }
            }
            catch (Exception e)
            {
                complaints.Add(code + " threw while loading: " + e.Message);
                return null;
            }

            try
            {
                schematic.Init(api.World.BlockAccessor);
                schematic.LoadMetaInformationAndValidate(api.World.BlockAccessor, api.World, code);
            }
            catch (Exception e)
            {
                complaints.Add(code + " failed validation: " + e.Message);
                return null;
            }

            bool listed = manifests.TryGetValue(code, out BuildingManifest manifest);
            if (!listed)
            {
                // A schematic with no manifest entry still loads and can be inspected, and
                // the build command can still put one up by name, but no village chooses
                // it, because nothing knows what it is for. The comment always said so;
                // the code used to hand it a default manifest that read as an every-culture
                // tier 0 house with no limit, which ranked it near the top for everyone.
                complaints.Add(code + " has no entry in config/buildings.json, so no village will build it.");
                manifest = new BuildingManifest { Code = code, Name = code };
            }

            var plan = new BuildingPlan { Code = code, Manifest = manifest, Schematic = schematic, Listed = listed };
            Cost(api, plan, table);

            // A JSON file that is not a schematic at all deserialises into an empty one
            // without throwing, and an empty one costs nothing and has nothing to place.
            // Kept, it is a free house a village sites every day and abandons every day.
            if (plan.Layout.Count == 0)
            {
                complaints.Add(code + " has no blocks in it that this world knows, so it is not loaded. "
                    + "Is it a schematic?");
                return null;
            }

            return plan;
        }

        /// <summary>
        /// Walks every block in the schematic, counts it, and adds what it is worth to
        /// the pool it belongs to.
        ///
        /// Air is skipped, and so is anything the resource table has no opinion about:
        /// a village should not have to pay for the grass it is building on top of.
        /// </summary>
        private void Cost(ICoreServerAPI api, BuildingPlan plan, ResourceTable table)
        {
            List<int> ids = plan.Schematic.BlockIds;
            if (ids == null) return;

            // Ask the schematic where its own blocks go rather than unpacking the indices
            // by hand. Relative to nothing, so a site can simply add its corner.
            BlockPos[] offsets = plan.Schematic.GetJustPositions(new BlockPos(0, 0, 0, 0));

            // Only walk as far as both lists reach. A truncated file used to be costed in
            // full and built in part, so the village paid for a house and got a wall.
            int n = Math.Min(ids.Count, offsets?.Length ?? 0);
            if (offsets == null || offsets.Length != ids.Count)
            {
                complaints.Add(plan.Code + " unpacked "
                    + (offsets?.Length ?? 0) + " position(s) for " + ids.Count
                    + " block(s). Only the part that has both is costed and built.");
            }

            var codes = plan.Schematic.BlockCodes;
            var missing = new HashSet<string>();

            for (int i = 0; i < n; i++)
            {
                int key = ids[i];
                if (key == 0) continue;

                // The number is a key into the schematic's own table, not a block id.
                if (codes == null || !codes.TryGetValue(key, out AssetLocation code) || code == null) continue;

                Block block = api.World.GetBlock(code);
                if (block == null) { missing.Add(code.ToShortString()); continue; }
                if (block.Id == 0) continue;

                // Markers the exporter left behind rather than material: worldgen's
                // underground and aboveground hints, and the filler and pathway blocks
                // that tell the engine where a structure may be cut into the ground.
                if (code.Path.StartsWith("meta-")) continue;
                if (plan.Schematic.IsFillerOrPath(block)) continue;

                plan.Layout.Add((offsets[i], block));

                string blockCode = code.ToShortString();
                plan.SolidBlockCount++;
                plan.BillOfBlocks.TryGetValue(blockCode, out int had);
                plan.BillOfBlocks[blockCode] = had + 1;

                // Every price is derived. The storehouse table first, then the game's own
                // crafting recipe, then the block's material. Nothing about the cost of a
                // building is asserted here.
                if (pricer.CostOf(block, out EnumVillageResource bpool, out float bvalue))
                {
                    plan.LedgerCost[(int)bpool] += bvalue;
                }
                else
                {
                    plan.Unpriced++;
                }
            }

            // A block this world does not have, usually from a mod that is not installed.
            // The engine logs it once at validation, but the building is still built and
            // costed without those blocks, so it goes up with holes in it and is cheaper
            // than it should be. Said here as well, where /ff buildings shows it.
            if (missing.Count > 0)
            {
                complaints.Add(plan.Code + " uses " + missing.Count + " block code(s) this world does not have, "
                    + "so it is built and costed without them: " + string.Join(", ", missing));
            }
        }

        /// <summary>
        /// Complains about a manifest naming a culture that does not exist.
        ///
        /// A typo here is the quietest possible failure. `BuiltBy` asks whether any listed
        /// culture matches the village's, so "norsee" matches nothing, no village ever
        /// builds that schematic, and there is no error anywhere: it loads, it costs out,
        /// it shows up in the listing, and it is never chosen. Exactly the shape of bug
        /// that costs an evening.
        /// </summary>
        private void CheckCultures(ICoreServerAPI api)
        {
            var cultures = api.ModLoader.GetModSystem<CultureSystem>();
            if (cultures == null || cultures.Codes == null || cultures.Codes.Count == 0) return;

            foreach (BuildingPlan plan in plans.Values)
            {
                string[] wanted = plan.Manifest?.Cultures;
                if (wanted == null) continue;

                foreach (string code in wanted)
                {
                    if (string.IsNullOrWhiteSpace(code)) continue;
                    // Has, not Get. Get falls back to the default culture for anything it
                    // does not know, so it never returns null and this check never fired.
                    // The whole point of it is to catch a typo like "norsee", which Get
                    // would have quietly answered with Norman.
                    if (cultures.Has(code)) continue;

                    complaints.Add(plan.Code + " is for a culture called '" + code
                        + "', which does not exist. No village will ever build it. Known cultures: "
                        + string.Join(", ", cultures.Codes) + ".");
                }
            }
        }

        /// <summary>
        /// Complains about an upgrade that can never happen: a code with no plan, a target no
        /// higher in tier than the building it replaces, or one no culture that builds the
        /// original also builds. Each of those leaves a building standing for ever at its
        /// tier with nothing in the log, which is the same quiet failure the culture check
        /// is there for.
        /// </summary>
        private void CheckUpgrades()
        {
            foreach (BuildingPlan plan in plans.Values)
            {
                string[] targets = plan.Manifest?.UpgradesTo;
                if (targets == null) continue;

                foreach (string code in targets)
                {
                    if (string.IsNullOrWhiteSpace(code)) continue;
                    if (!plans.TryGetValue(code, out BuildingPlan to) || to.Manifest == null)
                    {
                        complaints.Add(plan.Code + " upgrades to '" + code + "', which is not a loaded building with a manifest entry.");
                        continue;
                    }
                    if (to.Manifest.Tier <= (plan.Manifest?.Tier ?? 0))
                    {
                        complaints.Add(plan.Code + " upgrades to " + code + ", which is tier " + to.Manifest.Tier
                            + ", no higher than its own " + plan.Manifest.Tier + ". It will never be used.");
                    }
                }
            }
        }

        /// <summary>
        /// Every building this one could ever become for a village of this culture, at any
        /// tier and whatever the caps: what siting reserves room for, so the upgrade fits
        /// when the village gets there.
        /// </summary>
        public List<BuildingPlan> EventualUpgradeTargets(string cultureCode, BuildingPlan from)
        {
            var found = new List<BuildingPlan>();
            string[] targets = from?.Manifest?.UpgradesTo;
            if (targets == null || targets.Length == 0) return found;

            foreach (string code in targets)
            {
                if (string.IsNullOrWhiteSpace(code) || !plans.TryGetValue(code, out BuildingPlan to)) continue;
                if (to.Manifest == null || !to.Listed || found.Contains(to)) continue;
                if (to.Manifest.Tier <= from.Manifest.Tier) continue;
                if (!to.BuiltBy(cultureCode)) continue;
                found.Add(to);
            }
            return found;
        }

        /// <summary>
        /// The buildings this one may become in this village now, best first: listed in its
        /// <see cref="BuildingManifest.UpgradesTo"/>, built by the village's culture, of a
        /// higher tier than it and no higher than the village's, and under their own cap
        /// (a null <paramref name="countBuilt"/> ignores the caps). Ordered the way
        /// <see cref="RankFor"/> orders variants of one need: higher tier, then fewer already
        /// built, then the village's own taste.
        /// </summary>
        public List<BuildingPlan> UpgradeTargets(Village village, BuildingPlan from, System.Func<BuildingPlan, int> countBuilt)
        {
            var found = new List<BuildingPlan>();
            string[] targets = from?.Manifest?.UpgradesTo;
            if (village == null || targets == null || targets.Length == 0) return found;

            foreach (string code in targets)
            {
                if (string.IsNullOrWhiteSpace(code) || !plans.TryGetValue(code, out BuildingPlan to)) continue;
                if (to.Manifest == null || !to.Listed || found.Contains(to)) continue;
                if (to.Manifest.Tier <= from.Manifest.Tier || to.Manifest.Tier > village.Tier) continue;
                if (!to.BuiltBy(village.CultureCode)) continue;
                if (to.Manifest.MaxPerVillage > 0 && (countBuilt?.Invoke(to) ?? 0) >= to.Manifest.MaxPerVillage) continue;
                found.Add(to);
            }

            found.Sort((a, b) =>
            {
                int byTier = b.Manifest.Tier.CompareTo(a.Manifest.Tier);
                if (byTier != 0) return byTier;
                int byBuilt = (countBuilt?.Invoke(a) ?? 0).CompareTo(countBuilt?.Invoke(b) ?? 0);
                if (byBuilt != 0) return byBuilt;
                return Taste(village, b).CompareTo(Taste(village, a));
            });
            return found;
        }

        private BlockPricer LoadPricer(ICoreServerAPI api)
        {
            IAsset asset = api.Assets.TryGet(
                new AssetLocation(FoundriesFrontiersMod.ModId, "config/buildcosts.json"));

            if (asset == null)
            {
                complaints.Add("config/buildcosts.json is missing, so odd blocks will have no price.");
                return new BlockPricer();
            }

            try
            {
                return JsonConvert.DeserializeObject<BlockPricer>(asset.ToText()) ?? new BlockPricer();
            }
            catch (Exception e)
            {
                complaints.Add("config/buildcosts.json would not parse: " + e.Message);
                return new BlockPricer();
            }
        }

        private Dictionary<string, BuildingManifest> LoadManifests(ICoreServerAPI api)
        {
            var found = new Dictionary<string, BuildingManifest>(StringComparer.OrdinalIgnoreCase);

            IAsset asset = api.Assets.TryGet(
                new AssetLocation(FoundriesFrontiersMod.ModId, "config/buildings.json"));

            if (asset == null)
            {
                complaints.Add("config/buildings.json is missing, so no schematic has a purpose.");
                return found;
            }

            // Parsed as a plain array first and then one entry at a time. Deserialising the
            // whole array in one go meant a single misspelt enum ("Houseing") threw for
            // all of it, and one typo in one entry disabled every building in the game
            // behind a single warning line.
            JArray entries;
            try
            {
                // Comments ignored explicitly: with no settings a comment before the opening
                // bracket comes back as the root token instead of the array.
                JToken root = JToken.Parse(asset.ToText(),
                    new JsonLoadSettings { CommentHandling = CommentHandling.Ignore });
                entries = root as JArray;
                if (entries == null)
                {
                    complaints.Add("config/buildings.json should be a list [ ... ] of entries, and is not.");
                    return found;
                }
            }
            catch (Exception e)
            {
                complaints.Add("config/buildings.json would not parse: " + e.Message);
                return found;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                JToken entry = entries[i];
                if (entry == null || entry.Type == JTokenType.Null)
                {
                    complaints.Add("config/buildings.json entry " + (i + 1) + " is null and was skipped.");
                    continue;
                }

                BuildingManifest m;
                try
                {
                    m = entry.ToObject<BuildingManifest>();
                }
                catch (Exception e)
                {
                    complaints.Add("config/buildings.json entry " + (i + 1) + " would not read and was skipped: "
                        + e.Message);
                    continue;
                }

                if (m == null || string.IsNullOrWhiteSpace(m.Code))
                {
                    complaints.Add("config/buildings.json entry " + (i + 1) + " has no code and was skipped.");
                    continue;
                }

                // Newtonsoft keeps a field initialiser for a missing key but not for an
                // explicit null, so "cultures": null would otherwise reach BuiltBy as null.
                if (m.Cultures == null) m.Cultures = Array.Empty<string>();

                if (found.ContainsKey(m.Code))
                {
                    complaints.Add("config/buildings.json lists " + m.Code
                        + " more than once. The first entry is used; remove the others.");
                    continue;
                }

                found[m.Code] = m;
            }

            return found;
        }

        // --- choosing ------------------------------------------------------------------

        /// <summary>
        /// What this village should put up next, or null if there is nothing it both
        /// wants and can build.
        ///
        /// Housing first, because population growth is gated on beds and a village with
        /// nowhere to sleep cannot grow into anything. Then workshops, then the rest.
        /// Affordability is checked last on purpose: a village that wants a house it
        /// cannot afford should be saving up for a house, not quietly building a shed.
        ///
        /// **This is a placeholder and Phase D's build planner replaces it rather than
        /// extending it.** It ranks a standing need list with no notion of what the
        /// village is actually short of, which is the entire job of D1 and D5.
        ///
        /// What it does do is stop wanting the same thing forever. Ranking need alone
        /// meant housing outscored everything on every pass, so unless a manifest set
        /// MaxPerVillage on a house the village built houses until the end of time and
        /// never put up a single workshop. Each building already standing pushes its own
        /// need down, so a village works through one of each before doubling up.
        /// </summary>
        public BuildingPlan ChooseFor(Village village, System.Func<BuildingPlan, int> countBuilt)
        {
            List<BuildingPlan> ranked = RankFor(village, countBuilt);
            return ranked.Count == 0 ? null : ranked[0];
        }

        /// <summary>
        /// Every building this village would put up, best first.
        ///
        /// A list rather than a single answer because wanting something and being able to
        /// put it anywhere are different questions, and the second one is answered by the
        /// siting code long after this has made its choice. A village whose best idea will
        /// not fit on its ground should build its second best idea, not stand still.
        /// </summary>
        public List<BuildingPlan> RankFor(Village village, System.Func<BuildingPlan, int> countBuilt)
        {
            var ranked = new List<BuildingPlan>();
            if (village == null) return ranked;

            // How many buildings answer each need already. Counted across the whole
            // catalogue first, because two plans can answer the same need and a village
            // with a hovel does not need a second one just because the log house it has
            // never built is a different entry.
            var servingNeed = new int[Enum.GetValues(typeof(EnumBuildingNeed)).Length];
            foreach (BuildingPlan plan in plans.Values)
            {
                if (plan.Manifest == null || !plan.Listed) continue;
                servingNeed[(int)plan.Manifest.Need] += countBuilt?.Invoke(plan) ?? 0;
            }

            var scored = new List<KeyValuePair<int, BuildingPlan>>();

            foreach (BuildingPlan plan in plans.Values)
            {
                if (plan.Manifest == null || !plan.Listed) continue;
                if (plan.Manifest.Tier > village.Tier) continue;
                if (!plan.BuiltBy(village.CultureCode)) continue;

                int built = countBuilt?.Invoke(plan) ?? 0;
                if (plan.Manifest.MaxPerVillage > 0 && built >= plan.Manifest.MaxPerVillage) continue;

                // Never put up something the village would pull down again at once: a tier
                // 1 village that ranked a shelter would build it, then replace it with a hovel.
                // Asked without the targets' caps: a campfire whose commons firepit is built
                // and at its cap has no target left, and would otherwise be ranked and put up
                // again beside the firepit that replaced it.
                if (UpgradeTargets(village, plan, null).Count > 0) continue;

                // Lower need value is more urgent, and a higher tier building of the same
                // need beats a lower one, so a village stops putting up hovels once it
                // knows how to build a house. Then every building already answering this
                // need takes the need down a step, which is what lets a lower ranked need
                // with nothing serving it overtake a well served higher one.
                int score = (10 - (int)plan.Manifest.Need) * 100
                          + plan.Manifest.Tier * 10
                          - servingNeed[(int)plan.Manifest.Need] * 40
                          - built
                          + Taste(village, plan);

                scored.Add(new KeyValuePair<int, BuildingPlan>(score, plan));
            }

            scored.Sort((a, b) => b.Key.CompareTo(a.Key));
            foreach (var kv in scored) ranked.Add(kv.Value);
            return ranked;
        }

        /// <summary>
        /// This village's own preference between buildings that are otherwise equal.
        ///
        /// **Without it, variants are pointless.** Three hovels that answer the same need
        /// at the same tier score identically, so every village works down the list in the
        /// same order and three schematics produce three identical villages rather than
        /// three different ones. Which is the whole reason for drawing three.
        ///
        /// Seeded by the village id and the plan code, so a village has a settled taste
        /// rather than a mood: it picks the same favourite today, tomorrow, and after a
        /// reload, and a site that stalled waiting for materials is still the same
        /// building when the wood turns up.
        ///
        /// Deliberately smaller than the ten points a tier is worth, so taste decides
        /// between equals and never talks a village into a worse building. And small
        /// against the one point each copy already built takes off, so a village leans
        /// toward its favourite for the first few and then spreads out, which reads as a
        /// place with a local style rather than a place with one house repeated.
        /// </summary>
        private static int Taste(Village village, BuildingPlan plan)
        {
            if (village == null || plan?.Code == null) return 0;

            unchecked
            {
                int h = 17;
                h = h * 31 + (int)village.Id;
                foreach (char c in plan.Code) h = h * 31 + c;
                h ^= h >> 15;
                return ((h % 9) + 9) % 9;
            }
        }

        /// <summary>Whether the village's stores cover a plan's ledger cost right now.</summary>
        public static bool CanAfford(Village village, BuildingPlan plan)
        {
            if (village == null || plan == null) return false;

            foreach (EnumVillageResource r in VillageResources.All)
            {
                if (!village.Ledger.CanAfford(r, plan.LedgerCost[(int)r])) return false;
            }
            return true;
        }

        /// <summary>What is missing, for the message a stalled build site shows.</summary>
        public static string Shortfall(Village village, BuildingPlan plan)
        {
            if (village == null || plan == null) return "nothing";

            var parts = new List<string>();
            foreach (EnumVillageResource r in VillageResources.All)
            {
                float short_ = plan.LedgerCost[(int)r] - village.Ledger.Get(r);
                if (short_ > 0.01f)
                {
                    parts.Add(short_.ToString("0.#") + " more " + r.ToString().ToLowerInvariant());
                }
            }
            return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
        }
    }
}

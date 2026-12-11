using System.Collections.Generic;
using Newtonsoft.Json;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// One settlement. This is the record the whole mod hangs off: the brain reads it,
    /// the ledger lives on it, villagers point back at it by id.
    ///
    /// Everything marked JsonProperty is written to world save data, so treat the shape
    /// of this class as a save format. Add fields freely, because a missing field in an
    /// old save just takes its default. Never rename or repurpose one.
    ///
    /// Position is stored as three ints rather than a BlockPos because BlockPos carries
    /// a dimension field and copy semantics that have no business being in a save file.
    /// </summary>
    public class Village
    {
        /// <summary>Unique and never reused, even after a village is removed.</summary>
        [JsonProperty] public long Id;

        [JsonProperty] public string Name = "";

        /// <summary>Culture code, matching a file name in config/cultures/.</summary>
        [JsonProperty] public string CultureCode = CultureSystem.DefaultCulture;

        /// <summary>0 to 6. Drives claim size, buildings and what jobs exist.</summary>
        [JsonProperty] public int Tier;

        /// <summary>Calendar day the village was founded, for age and for the event log.</summary>
        [JsonProperty] public double FoundedTotalDays;

        /// <summary>
        /// The player who founded this village, by uid, or null when nobody did (a
        /// village from before 0.19.0, or one founded by the server). Only land claims
        /// read it: with LandClaims.FounderClaimsOpen on, the founder's own claims do not
        /// stop their village. See LandClaims.
        /// </summary>
        [JsonProperty] public string FounderUid;

        /// <summary>The founder's name when they founded it, for messages only.</summary>
        [JsonProperty] public string FounderName;

        /// <summary>
        /// Positions of beds and workstations left unfiled, or dropped, because a land claim
        /// covered them, as x, y, z. Each is looked at again on every claim change and once
        /// a day, and filed again once the claim lets the village use it and its chunk is
        /// loaded. Saved, so a claim removed while the village is unloaded, or across a
        /// restart, still gives the bed back. A list of positions rather than a full rescan,
        /// because a player's own claimed house inside the village radius stays on it for
        /// good and a full walk on every claim edit is a million blocks at tier 5.
        /// </summary>
        [JsonProperty] public List<int[]> ClaimHeldFacilities = new List<int[]>();

        /// <summary>
        /// The wood the trees round here are made of, and the rock underneath.
        ///
        /// Every blueprint is hand-built in oak and granite and these are what it gets
        /// swapped to when it goes up, so a village in a pine forest on basalt builds
        /// pine houses on basalt footings from the same file as one in an oak wood. Null
        /// until somebody has looked; surveyed once and then kept, because a village
        /// whose architecture changes every time a lumberjack fells a tree is not a
        /// village with a style.
        /// </summary>
        [JsonProperty] public string WoodType;

        /// <summary>See WoodType. Null until surveyed.</summary>
        [JsonProperty] public string RockType;

        /// <summary>
        /// Seed the village holds, by seed code, and how many of each.
        ///
        /// A real store rather than a charge against the food pool. Sowing used to spend
        /// half a unit of food and then plant whatever crop the dictionary handed back,
        /// which is why farmers were seen planting things the village could not possibly
        /// have had seed for. A village now plants what it has, gets seed back when it
        /// reaps, and can run out.
        ///
        /// It is founded with a kit, and the kit is chosen from the crops that actually
        /// survive where the village was put, or a village in the far north starves in a
        /// field full of dead spelt.
        /// </summary>
        [JsonProperty] public Dictionary<string, int> SeedStock = new Dictionary<string, int>();

        /// <summary>
        /// Whether the founding kit has been handed over. Its own flag rather than
        /// "is the store empty", because a village that has spent its kit has an empty
        /// store and must not be given another one.
        /// </summary>
        [JsonProperty] public bool SeedKitGranted;

        /// <summary>
        /// Whether the superflat starting stock of wood and stone has been credited. Set
        /// after the credit, never before, and only ever by founding.
        /// </summary>
        [JsonProperty] public bool StartingStockGranted;

        /// <summary>
        /// Whether the one-off repair of crop deaths written down by the damage-counter
        /// bug has run (VillageRegistry.ForgetCascadeDeaths). Saved, so the repair never
        /// runs over deaths the fixed code recorded. A village founded by the fixed code
        /// starts with it set.
        /// </summary>
        [JsonProperty] public bool CropDeathsRepaired;

        /// <summary>
        /// The seed codes whose crops survive a year here, worked out once from the
        /// crops' own temperature limits and the local climate. Empty until measured.
        /// </summary>
        [JsonProperty] public List<string> ViableSeeds = new List<string>();

        /// <summary>
        /// Whether ViableSeeds is an answer rather than an absence. An empty measured
        /// list means nothing grows here, which is a real result and must not be mistaken
        /// for "nobody has looked".
        /// </summary>
        [JsonProperty] public bool ViableSeedsMeasured;

        [JsonProperty] public int CentreX;
        [JsonProperty] public int CentreY;
        [JsonProperty] public int CentreZ;

        /// <summary>
        /// What the village owns, and what it has actually been earning. Everything the
        /// brain decides is read from here, so it is part of the record rather than a
        /// separate object keyed by village id.
        /// </summary>
        [JsonProperty] public VillageLedger Ledger = new VillageLedger();

        /// <summary>
        /// Observed days held at the current tier. Tier gates require a condition to hold
        /// for a stretch rather than for one lucky morning, so this is what they read.
        ///
        /// Only days the ledger files as observed count, for the same reason the ledger
        /// refuses to invent unwatched days: nobody saw the condition hold on them.
        /// </summary>
        [JsonProperty] public int DaysAtCurrentTier;

        /// <summary>Loaded days in a row this village has met the gate into the next tier (E1).</summary>
        [JsonProperty] public int DaysMeetingNextGate;

        /// <summary>Loaded days in a row this village has failed the gate of the tier it is at (E1).</summary>
        [JsonProperty] public int DaysFailingGate;

        /// <summary>
        /// The highest tier this village has grown to, -1 before tiers were tracked. The claim
        /// keeps that tier's size when the village drops back: its buildings and fields stand
        /// out to the old edge, and shrinking the claim under them would leave them outside
        /// the village that built them.
        /// </summary>
        [JsonProperty] public int PeakTier = -1;

        /// <summary>
        /// The tier was set by command, not grown into. Such a village never drops on its own;
        /// it moves up normally, and from then on it is an ordinary village.
        /// </summary>
        [JsonProperty] public bool TierFromCommand;

        /// <summary>
        /// Food grown and food needed, one pair a measured day, the last week. What the tier
        /// gate reads to tell a village that feeds itself from one that only has nothing left
        /// to lose: the ledger's net flow is never negative for an empty store, because a
        /// village cannot eat food it does not have.
        /// </summary>
        [JsonProperty] public List<float[]> FoodRecord = new List<float[]>();

        public void RecordFood(float grown, float needed)
        {
            FoodRecord ??= new List<float[]>();
            FoodRecord.Add(new[] { System.Math.Max(0f, grown), System.Math.Max(0f, needed) });
            while (FoodRecord.Count > VillageLedger.HistoryDays) FoodRecord.RemoveAt(0);
        }

        /// <summary>
        /// The last whole day this village has been brought up to date for. The day clock
        /// advances it one day at a time, which is also how fast-forward will catch up a
        /// village that was unloaded for a season.
        /// </summary>
        [JsonProperty] public double LastSimulatedDay;

        /// <summary>
        /// Beds and workstations found inside the claim, and who owns them.
        ///
        /// Persisted rather than rescanned on load, because a scan of a large claim is
        /// expensive and because bed ownership is a village decision that should survive
        /// a restart. The world is re-checked only when something changes or somebody asks.
        /// </summary>
        [JsonProperty] public List<VillageFacility> Facilities = new List<VillageFacility>();

        /// <summary>
        /// Ground the village has set aside for a purpose: woodlots, fields, pastures,
        /// quarries, clay pits, mine heads, terraces.
        ///
        /// Every producing job works a plot rather than roaming, which is what stops a
        /// lumberjack clear-cutting the forest a player is standing in and what gives a
        /// village something to improve. A plot is a record, not a block: the ground
        /// itself stays ordinary world.
        /// </summary>
        [JsonProperty] public List<VillagePlot> Plots = new List<VillagePlot>();

        /// <summary>Next plot id. Kept on the village so ids are never reused after a removal.</summary>
        [JsonProperty] public int NextPlotId = 1;

        /// <summary>
        /// Buildings the village has decided on: standing, going up, or waiting on
        /// materials.
        ///
        /// A finished building stays on this list rather than being cleared, because the
        /// list is how the village knows it already has three houses and does not need a
        /// fourth, and how the tier gate counts building quality.
        /// </summary>
        [JsonProperty] public List<VillageBuildSite> BuildSites = new List<VillageBuildSite>();

        [JsonProperty] public int NextBuildSiteId = 1;

        /// <summary>
        /// What the village decided and why, newest last, one line each, stamped with the
        /// in-game day and hour and a category. Written by FFLog.Village, read by
        /// /ff village log, capped at Logging.DayLogLines.
        /// </summary>
        [JsonProperty] public List<string> DayLog = new List<string>();

        /// <summary>Paved street columns, packed x and z (VillageRegistry.PackColumn). D3.</summary>
        [JsonProperty] public List<long> Streets = new List<long>();

        /// <summary>Street columns laid out and waiting for a builder to pave them, in route order.</summary>
        [JsonProperty] public List<long> StreetQueue = new List<long>();

        /// <summary>Streets as a set, built on first use from <see cref="Streets"/>.</summary>
        [JsonIgnore] public HashSet<long> PavedCache;

        /// <summary>Last in-game day a field was moved out to make room for houses (D8).</summary>
        [JsonProperty] public double LastChurnDay = -1e9;

        /// <summary>Blocks added to the tier's claim radius by annexing (E16).</summary>
        [JsonProperty] public int ExtraClaimRadius;

        /// <summary>Observed days in a row on which it looked for room and found none (E16).</summary>
        [JsonProperty] public int NoRoomStreak;

        /// <summary>How many of its people have been killed (E13). Not departures, not unloads.</summary>
        [JsonProperty] public int Deaths;

        /// <summary>The day of the last death, for the readout; -1 for never.</summary>
        [JsonProperty] public double LastDeathDay = -1;

        /// <summary>Ground a field left for houses, kept off the plot search for a while (D8).</summary>
        [JsonProperty] public List<HousingReserve> HousingReserves = new List<HousingReserve>();

        /// <summary>Ground held for houses and yards of formations still being built (D3a).</summary>
        [JsonProperty] public List<FormationReserve> FormationReserves = new List<FormationReserve>();

        /// <summary>Loaded villagers still wounded at the last daily tick (E14). Not saved.</summary>
        [JsonIgnore] public int WoundedToday;

        /// <summary>Founded by the world rather than by a command (E15).</summary>
        [JsonProperty] public bool FoundedByWorld;

        /// <summary>Whether MeasureCoverage has run since loading (E10).</summary>
        [JsonIgnore] public bool WarmthMeasured;

        /// <summary>The lights the village placed or plans (E9), kept so the round never claims a player's torch.</summary>
        [JsonProperty] public List<VillageLight> Lights = new List<VillageLight>();

        /// <summary>Saplings kept from felling that had nowhere to go, by block code (E4).</summary>
        [JsonProperty] public Dictionary<string, int> SaplingStock = new Dictionary<string, int>();

        /// <summary>Firepits in the village's own finished buildings, found once a day (E9). Not saved.</summary>
        [JsonIgnore] public List<VillageLight> Hearths = new List<VillageLight>();

        /// <summary>Whether Hearths has been filled since load. Not saved.</summary>
        [JsonIgnore] public bool HearthsFound;

        /// <summary>Firewood put on the fires on HearthWoodDay (E9), against the daily cap.</summary>
        [JsonProperty] public int HearthWoodToday;
        [JsonProperty] public int HearthWoodDay = -1;

        /// <summary>Metal tools the smiths made on SmithDay (E6), against ToolsPerDayPerSmith.</summary>
        [JsonProperty] public int SmithToolsToday;
        [JsonProperty] public int SmithDay = -1;

        /// <summary>Whether the store has ever held the smithy anvil's metal: from then on tier 3 wants a smithy.</summary>
        [JsonProperty] public bool SmithyMetalSeen;

        /// <summary>The last day a smith finished a tool, or -1.</summary>
        [JsonProperty] public int LastSmithToolDay = -1;

        /// <summary>The day this village's last caravan came home or was lost.</summary>
        [JsonProperty] public int LastCaravanDay = -100000;

        /// <summary>E10, measured daily: loaded villagers who froze for long yesterday, beds in a sealed room, lit open ground. Not saved.</summary>
        [JsonIgnore] public int FrozeYesterday, BedsMeasured, BedsWarm, GroundMeasured, GroundLit;

        /// <summary>
        /// Made tools waiting at the storehouse for whoever needs one.
        ///
        /// A count per item code rather than a pool, because a tool is not fungible value:
        /// six wood of axe is meaningless, and a village with four axes and no hoes is in
        /// a different position from one with two of each.
        ///
        /// This is what a smith fills. Without a rack a broken tool could only be replaced
        /// at the moment somebody needed one and the village happened to be able to pay,
        /// so a place with plenty of metal still had workers standing about bare handed.
        /// A rack means the smith works ahead of the need, which is what a smith is for.
        /// </summary>
        [JsonProperty] public Dictionary<string, int> ToolRack = new Dictionary<string, int>();

        /// <summary>
        /// Days in a row the village could not feed everybody. Zero when fed. A hungry
        /// village works slower and takes no newcomers, and past
        /// PopulationConfig.HungryDaysBeforeLeaving people start to leave.
        /// </summary>
        [JsonProperty] public int HungryDays;

        /// <summary>The first day the village ate, or int.MinValue before it ever has. The hunger grace runs from here.</summary>
        [JsonProperty] public int EatingSinceDay = int.MinValue;

        /// <summary>The day the last newcomer arrived or was born, or int.MinValue.</summary>
        [JsonProperty] public int LastNewcomerDay = int.MinValue;

        /// <summary>The day somebody last changed job, or int.MinValue.</summary>
        [JsonProperty] public int LastJobChangeDay = int.MinValue;

        /// <summary>The day somebody last left for want of food, or int.MinValue.</summary>
        [JsonProperty] public int LastDepartureDay = int.MinValue;

        /// <summary>
        /// The day of the lean spell the village is laying in food for, or int.MinValue: set
        /// when it sees itself short for the coming winter, cleared when the spell starts or
        /// the stores in hand catch up (E8). While set nobody new is taken.
        /// </summary>
        [JsonProperty] public int WinterPrepFor = int.MinValue;

        /// <summary>The year's average crop growth last measured at the village, or -1: the field multiplier's fallback when the centre is unloaded (E8).</summary>
        [JsonProperty] public float MeanGrowthSeen = -1f;

        /// <summary>Whether the last day pass found the village in a lean spell, so its start and end are logged once.</summary>
        [JsonProperty] public bool InLeanSpell;

        /// <summary>Whether the village is short of food right now.</summary>
        [JsonIgnore] public bool IsHungry => HungryDays > 0;

        /// <summary>How many tools are on the rack, of any kind.</summary>
        [JsonIgnore]
        public int ToolsInStock
        {
            get
            {
                int n = 0;
                foreach (int c in ToolRack.Values) n += c;
                return n;
            }
        }

        /// <summary>
        /// Entity ids of everyone who belongs here, including those in unloaded chunks.
        /// A villager's own ffVillage attribute is the authoritative link; this is the
        /// reverse index, so it gets reconciled rather than trusted blindly.
        /// </summary>
        [JsonProperty] public List<long> MemberIds = new List<long>();

        /// <summary>
        /// For each member, how many observed days in a row have closed without them being
        /// loaded once. Past the configured limit they come off the roster, because an id
        /// that never appears while the village itself is being watched is somebody lost
        /// with a chunk, a crash or an admin's kill, not somebody round the corner.
        /// </summary>
        [JsonProperty] public Dictionary<long, int> MemberMissedDays = new Dictionary<long, int>();

        /// <summary>
        /// Whether the centre cairn is currently in the world. A broken cairn does not
        /// destroy the village, it just leaves it unmarked until someone puts one back.
        /// </summary>
        [JsonProperty] public bool HasMarker;

        [JsonProperty] public int MarkerX;
        [JsonProperty] public int MarkerY;
        [JsonProperty] public int MarkerZ;

        /// <summary>
        /// Whether the storehouse crate is standing. Like the cairn, breaking it costs
        /// the village nothing: the stores are in the ledger, not in the box.
        /// </summary>
        [JsonProperty] public bool HasStorehouse;

        [JsonProperty] public int StorehouseX;
        [JsonProperty] public int StorehouseY;
        [JsonProperty] public int StorehouseZ;

        /// <summary>
        /// The finished storage building the storehouse stands in (VillageRegistry.Market),
        /// or 0 when it stands in the open. Its trader keeps the stall outside that door.
        /// </summary>
        [JsonProperty] public int StorehouseInSiteId;

        /// <summary>Loads left far from the stores for the courier (VillageRegistry.Courier). Not in the ledger.</summary>
        [JsonProperty] public List<CourierPile> Piles = new List<CourierPile>();

        /// <summary>Guard armour the smith has made and nobody wears yet, as whole ItemStack bytes, wear kept (VillageRegistry.Armour).</summary>
        [JsonProperty] public List<string> ArmourStore = new List<string>();

        /// <summary>The day the smith last made armour, and how many pieces that day (Guards.ArmourPiecesPerDay).</summary>
        [JsonProperty] public int ArmourDay = -1, ArmourMadeToday;

        /// <summary>Garments made and waiting for whoever needs one, whole ItemStack bytes (VillageRegistry.Clothes).</summary>
        [JsonProperty] public List<string> ClothesStore = new List<string>();

        /// <summary>The day garments were last made, and how many by each maker's trade that day.</summary>
        [JsonProperty] public int GarmentDay = -1, ClothierMadeToday, TannerMadeToday;

        /// <summary>Crocks the preserver has made (E8). Each holds Preserving.CrockHolds of sealed food.</summary>
        [JsonProperty] public int Crocks;

        /// <summary>Salt in the village's store (E8, curing house): from halite brought in, two salt a stone as the quern gives.</summary>
        [JsonProperty] public float Salt;

        /// <summary>Curing batches done today (counted in CrocksToday too), held to half the preservers' day.</summary>
        [JsonProperty] public int CuresToday;

        /// <summary>The last day raw meat stood in the store, or int.MinValue: whether a curing house is worth building.</summary>
        [JsonProperty] public int LastMeatDay = int.MinValue;

        /// <summary>The game hour the food was last aged to. Negative: not yet.</summary>
        [JsonProperty] public double FoodAgedHour = -1;

        /// <summary>The day crocks were last worked, and how many that day.</summary>
        [JsonProperty] public int PreserveDay = -1, CrocksToday;

        /// <summary>Each player's credit with this village at its trader's stall (E19), by player uid. Never negative.</summary>
        [JsonProperty] public Dictionary<string, float> PlayerTabs = new Dictionary<string, float>();

        /// <summary>Rusty gears players have paid in at the stall. The only coin a village ever pays out.</summary>
        [JsonProperty] public int CoinPurse;

        /// <summary>
        /// Standing per player, keyed by player UID.
        ///
        /// A map rather than a single number because two players on one server must be
        /// able to have completely different relationships with the same village. Not
        /// used yet, but the shape is settled now so it never has to be migrated.
        /// </summary>
        [JsonProperty] public Dictionary<string, float> Standing = new Dictionary<string, float>();

        // --- derived ---------------------------------------------------------------

        [JsonIgnore]
        public BlockPos Centre => new BlockPos(CentreX, CentreY, CentreZ, 0);

        /// <summary>How far the claim reaches out from centre at the current tier.</summary>
        [JsonIgnore]
        public int ClaimRadius
        {
            get
            {
                int[] byTier = FFConfig.Current.Village.ClaimRadiusByTier;
                if (byTier == null || byTier.Length == 0) return 32;
                int t = GameMath.Clamp(System.Math.Max(Tier, PeakTier), 0, byTier.Length - 1);

                // Land taken in when it ran out of room (E16), never past the largest
                // tier's claim, which is what founding spaces villages for.
                int largest = 0;
                foreach (int r in byTier) largest = System.Math.Max(largest, r);
                return System.Math.Max(byTier[t], System.Math.Min(largest, byTier[t] + System.Math.Max(0, ExtraClaimRadius)));
            }
        }

        /// <summary>
        /// The claim, as a box. Square rather than circular on purpose: a village is laid
        /// out on a grid later, and every containment test in the mod runs against this.
        /// </summary>
        [JsonIgnore]
        public Cuboidi ClaimBox
        {
            get
            {
                int r = ClaimRadius;
                var cfg = FFConfig.Current.Village;
                return new Cuboidi(
                    CentreX - r, CentreY - cfg.ClaimDepthBelow, CentreZ - r,
                    CentreX + r, CentreY + cfg.ClaimHeightAbove, CentreZ + r);
            }
        }

        public bool Contains(BlockPos pos)
        {
            if (pos == null) return false;
            int r = ClaimRadius;
            var cfg = FFConfig.Current.Village;
            return pos.X >= CentreX - r && pos.X <= CentreX + r
                && pos.Z >= CentreZ - r && pos.Z <= CentreZ + r
                && pos.Y >= CentreY - cfg.ClaimDepthBelow
                && pos.Y <= CentreY + cfg.ClaimHeightAbove;
        }

        /// <summary>Horizontal distance from the centre, ignoring height.</summary>
        public double HorizontalDistanceTo(BlockPos pos)
        {
            if (pos == null) return double.MaxValue;
            double dx = pos.X - CentreX;
            double dz = pos.Z - CentreZ;
            return System.Math.Sqrt(dx * dx + dz * dz);
        }

        public double HorizontalDistanceTo(Vec3d pos)
        {
            if (pos == null) return double.MaxValue;
            double dx = pos.X - CentreX;
            double dz = pos.Z - CentreZ;
            return System.Math.Sqrt(dx * dx + dz * dz);
        }

        public bool IsMember(long entityId) => MemberIds.Contains(entityId);

        public override string ToString()
            => Name + " (#" + Id + ", " + CultureCode + ", tier " + Tier + ")";
    }
}

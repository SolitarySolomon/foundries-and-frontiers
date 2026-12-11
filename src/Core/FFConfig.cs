using System.Collections.Generic;
using Newtonsoft.Json;
using Vintagestory.API.Common;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Every tunable number in the mod, in one file the player can edit.
    ///
    /// Written now rather than at the end because the design's own rule is that every
    /// threshold is config, and there were already 35 hardcoded values by the end of
    /// Phase A. Retrofitting fifty scattered constants later is far more work than
    /// starting from a config object and adding to it - and it means balance passes
    /// don't need a rebuild.
    ///
    /// Lives at VintagestoryData/ModConfig/foundriesfrontiers.json, so it survives a mod
    /// update. Missing values fall back to the defaults declared here.
    /// </summary>
    public class FFConfig
    {
        public const string FileName = "foundriesfrontiers.json";

        [JsonProperty] public MovementConfig Movement = new MovementConfig();
        [JsonProperty] public ChatterConfig Chatter = new ChatterConfig();
        [JsonProperty] public VillagerConfig Villager = new VillagerConfig();
        [JsonProperty] public VillageConfig Village = new VillageConfig();
        [JsonProperty] public ScheduleConfig Schedule = new ScheduleConfig();
        [JsonProperty] public PerformanceConfig Performance = new PerformanceConfig();
        [JsonProperty] public PlotConfig Plots = new PlotConfig();
        [JsonProperty] public WorkConfig Work = new WorkConfig();
        [JsonProperty] public BuildConfig Build = new BuildConfig();
        [JsonProperty] public LandClaimConfig LandClaims = new LandClaimConfig();
        [JsonProperty] public PopulationConfig Population = new PopulationConfig();
        [JsonProperty] public DistrictConfig Districts = new DistrictConfig();
        [JsonProperty] public TierConfig Tiers = new TierConfig();
        [JsonProperty] public LoggingConfig Logging = new LoggingConfig();
        [JsonProperty] public StreetConfig Streets = new StreetConfig();
        [JsonProperty] public ChurnConfig Churn = new ChurnConfig();
        [JsonProperty] public FormationConfig Formations = new FormationConfig();
        [JsonProperty] public SpawnConfig Spawns = new SpawnConfig();
        [JsonProperty] public AnnexConfig Annex = new AnnexConfig();
        [JsonProperty] public WoundConfig Wounds = new WoundConfig();
        [JsonProperty] public WarmthConfig Warmth = new WarmthConfig();
        [JsonProperty] public WorldgenConfig Worldgen = new WorldgenConfig();
        [JsonProperty] public LightConfig Lights = new LightConfig();
        [JsonProperty] public GuardConfig Guards = new GuardConfig();
        [JsonProperty] public CaravanConfig Caravans = new CaravanConfig();
        [JsonProperty] public StallConfig Stall = new StallConfig();
        [JsonProperty] public CourierConfig Courier = new CourierConfig();
        [JsonProperty] public ClothesConfig Clothes = new ClothesConfig();
        [JsonProperty] public PreservingConfig Preserving = new PreservingConfig();
        [JsonProperty] public WinterConfig Winter = new WinterConfig();

        /// <summary>
        /// Tier gates (BUILD_ORDER E1): what a village shows before it moves up a tier on its
        /// own, and how long it has to fail that before it drops back. Corey's rules,
        /// December 2026: growth and upkeep, held three loaded days, 70% of the buildings at
        /// the current tier before the next, and a slow drop. The populations are judgement.
        /// </summary>
        public class TierConfig
        {
            /// <summary>Off leaves tiers to the command alone, as before 0.26.0.</summary>
            [JsonProperty] public bool AutoAdvance = true;

            /// <summary>Loaded days in a row a village must meet the next gate before it moves up.</summary>
            [JsonProperty] public int DaysToAdvance = 3;

            /// <summary>
            /// Whether a village drops a tier at all, and after how many loaded days in a row
            /// failing the gate of the tier it is at.
            /// </summary>
            [JsonProperty] public bool AllowDrop = true;
            [JsonProperty] public int DaysToDrop = 14;

            /// <summary>
            /// Share of a village's finished buildings that must be of its current tier or
            /// better before it moves to the next: 70% tier 1 before tier 2. Not 100%: one
            /// stubborn old hut in a stone town is character.
            /// </summary>
            [JsonProperty] public float BuildingStandard = 0.7f;

            /// <summary>
            /// E10 coverage: from this tier up, this share of the village's beds must stand in
            /// a sealed room, which is where the game lets a sleeper keep warm.
            /// </summary>
            [JsonProperty] public int WarmBedsFromTier = 2;
            [JsonProperty] public float WarmBedsShare = 0.7f;

            /// <summary>
            /// Food grown less food needed, per measured day over the last week, at or above
            /// which the village counts as feeding itself to move up, and how many measured days
            /// it takes to say so. Grown is food deposited less food taken out for anything
            /// but eating, so a player's gift counts and shuffling the shelves does not. Staying at a tier only asks that nobody is hungry.
            /// </summary>
            [JsonProperty] public float MinFoodFlow = 0f;
            [JsonProperty] public int MinFoodDaysMeasured = 3;

            /// <summary>
            /// One gate per tier, for moving into it. A tier with no gate cannot be reached
            /// by growing; the command still sets it.
            /// </summary>
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<TierGate> Gates = new List<TierGate>
            {
                // Tier 0 has two shelters of one bed each, so two people is all it can house.
                new TierGate { Tier = 1, MinPopulation = 2, RequiredNeeds = new[] { "Storage", "Amenity" } },
                new TierGate { Tier = 2, MinPopulation = 8, RequiredNeeds = new[] { "Storage", "Amenity" }, RequiredBuildings = new[] { "headmanshut" } },
                // From tier 3 a town works metal: a smithy with its anvil standing (E6). Each later
                // workshop joins its tier's list when the job that works in it exists.
                new TierGate { Tier = 3, MinPopulation = 14, RequiredNeeds = new[] { "Storage", "Amenity" }, RequiredBuildings = new[] { "headmanshut" }, RequiredWorkshops = new[] { "Smith" } },
                new TierGate { Tier = 4, MinPopulation = 20, RequiredNeeds = new[] { "Storage", "Amenity" }, RequiredBuildings = new[] { "headmanshut" }, RequiredWorkshops = new[] { "Smith" } },
                new TierGate { Tier = 5, MinPopulation = 28, RequiredNeeds = new[] { "Storage", "Amenity" }, RequiredBuildings = new[] { "headmanshut" }, RequiredWorkshops = new[] { "Smith" } }
            };
        }

        public class TierGate
        {
            /// <summary>The tier this gate lets a village into.</summary>
            [JsonProperty] public int Tier;

            /// <summary>Villagers on the roll, children included.</summary>
            [JsonProperty] public int MinPopulation;

            /// <summary>Building needs (Storage, Amenity, ...) that must each have a finished building.</summary>
            [JsonProperty] public string[] RequiredNeeds = System.Array.Empty<string>();

            /// <summary>
            /// Building code prefixes that must each have a finished building: "headmanshut"
            /// is met by any culture's headman's hut. Waived for a culture whose catalogue has
            /// no building starting with it, so a missing schematic cannot lock a village out.
            /// </summary>
            [JsonProperty] public string[] RequiredBuildings = System.Array.Empty<string>();

            /// <summary>
            /// Trades whose workstation must stand in the village: "Smith" is met by a smithy's
            /// anvil, counted by the facility scan, so a smithy whose anvil was taken does not
            /// count. Waived for a culture that builds no workshop for the trade. Missing from an
            /// older config file (null), the shipped gate for the same tier fills it in.
            /// </summary>
            [JsonProperty] public string[] RequiredWorkshops;
        }

        /// <summary>
        /// Districts (BUILD_ORDER D4): houses near houses, fields near fields, workshops
        /// near workshops, with a house or two out among the fields and the workshops.
        /// Every number here is a judgement, not measured.
        /// </summary>
        public class DistrictConfig
        {
            [JsonProperty] public bool Enabled = true;

            /// <summary>
            /// How far a district reaches from its anchor, the first building or plot of it.
            /// Inside another district's reach a site scores worse. Capped at a third of the
            /// claim radius (8 at tier 0): at the full 20 in a claim of 24, the first field's
            /// reach covered nearly every spot a house could take, and the first house was
            /// pushed to the claim edge and anchored the houses there for good.
            /// </summary>
            [JsonProperty] public int RadiusBlocks = 20;

            /// <summary>The chance a new house goes to the farming or crafting district instead.</summary>
            [JsonProperty] public float HouseElsewhereChance = 0.15f;

            /// <summary>Houses a farming or crafting district takes before it is left alone.</summary>
            [JsonProperty] public int MaxHousesElsewhere = 2;

            /// <summary>
            /// Score per block of a district's pull on a building site, where a block of
            /// distance from the square already costs one point.
            /// </summary>
            [JsonProperty] public float BuildingPull = 1f;

            /// <summary>
            /// The same for a field or pasture, where a block of distance from the square
            /// costs 0.02, ground suitability is worth up to 3 and continuing a row 1.5.
            /// </summary>
            [JsonProperty] public float PlotPull = 0.03f;
        }

        /// <summary>
        /// Eating, hunger, newcomers, children and who does which job (BUILD_ORDER D1, D6, D7).
        /// </summary>
        public class PopulationConfig
        {
            /// <summary>
            /// What each forager brings in a day besides what they carry home: a little of every
            /// material, never food (Corey, December 2026). A trickle so a village with no ore or
            /// clay under it is slow rather than shut out, not a living. Counted per grown, loaded
            /// forager up to the trade's cap for the tier. Authored, not measured. A pool missing
            /// here gets nothing.
            /// </summary>
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, float> ForagerTrickle = new Dictionary<string, float>
            {
                ["Wood"] = 0.1f, ["Stone"] = 0.1f, ["Clay"] = 0.1f, ["Metal"] = 0.1f, ["Cloth"] = 0.1f, ["Earth"] = 0.1f
            };

            /// <summary>
            /// Food each adult eats per day the village is loaded, in food-pool units.
            ///
            /// Worked out from the game's own numbers (decompiled EntityBehaviorHunger and
            /// the 1.22.7 food assets), not measured in play:
            /// - A person loses 0.96 saturation per 30 game seconds while active and a
            ///   quarter of that idle, so a game day is 2,765 active or 691 idle.
            /// - Sixteen hours awake and eight asleep: 2,765 x 16/24 + 691 x 8/24 = 2,074.
            /// - One food unit is weighted as one grain (resources.json), and grain in a
            ///   cooked meal is 240 satiety (raw it is 60). 2,074 / 240 = 8.6.
            /// Corey's call (December 2026): the game's rate, valued as cooked food.
            /// </summary>
            [JsonProperty] public float FoodPerAdultPerDay = 8.6f;

            /// <summary>
            /// Days after a village first sits down to eat before going short counts as
            /// hunger. A village starts with no food and nothing planted, and a first carrot
            /// crop takes about 9.3 days at the default month (see Plots.PeopleFedPerField),
            /// so without this every village went hungry on day one and lost its people from
            /// day three. Counted from the first meal rather than the founding, so a save from
            /// before villagers ate gets the same grace. A judgement, not measured.
            /// </summary>
            [JsonProperty] public float HungerGraceDays = 10f;

            /// <summary>What a child eats, as a share of an adult. A judgement, not measured.</summary>
            [JsonProperty] public float ChildFoodShare = 0.5f;

            /// <summary>How fast a village works while it is hungry, as a share of normal.</summary>
            [JsonProperty] public float HungryWorkRate = 0.67f;

            /// <summary>Hungry days in a row before people start to leave, one a day.</summary>
            [JsonProperty] public int HungryDaysBeforeLeaving = 3;

            /// <summary>
            /// A newcomer arrives only while the stores hold this many days of food for
            /// everyone, the newcomer included.
            /// </summary>
            [JsonProperty] public float NewcomerFoodDays = 5f;

            /// <summary>At most one newcomer each this many days.</summary>
            [JsonProperty] public int DaysBetweenNewcomers = 1;

            /// <summary>The chance a newcomer is a birth rather than a walk-in, when a birth is possible.</summary>
            [JsonProperty] public float BirthShare = 0.5f;

            /// <summary>Adults the village needs before anybody is born into it.</summary>
            [JsonProperty] public int AdultsForBirth = 2;

            /// <summary>How long a child takes to grow up, in game days.</summary>
            [JsonProperty] public float ChildGrowDays = 7f;

            /// <summary>How big a newborn is drawn, as a share of an adult.</summary>
            [JsonProperty] public float ChildStartScale = 0.55f;

            /// <summary>At most one villager changes job each this many days.</summary>
            [JsonProperty] public int DaysBetweenJobChanges = 1;

            /// <summary>
            /// How long a departing villager walks before giving up and simply going, in
            /// real seconds.
            /// </summary>
            [JsonProperty] public float DepartGiveUpSec = 240f;

            /// <summary>
            /// The jobs a village wants and in what proportion. Each trade gets the larger
            /// of its minimum and its share of the adults, rounded, once the village has
            /// reached the tier named. Listed in priority order: a small village fills the
            /// first ones first. A trade the culture refuses (its plot kind is in
            /// refusesPlots) is never wanted. Judgement calls, not measured.
            /// </summary>
            // Replace, not the default reuse: Newtonsoft appends a file's list onto the
            // one this initialiser already filled, so every load would double the table.
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<TradeShare> Labour = new List<TradeShare>
            {
                new TradeShare { Trade = "Builder",    MinTier = 0, Min = 1, Share = 0.15f },
                new TradeShare { Trade = "Farmer",     MinTier = 0, Min = 1, Share = 0.30f },
                new TradeShare { Trade = "Lumberjack", MinTier = 0, MaxTier = 1, Min = 1, Share = 0.15f },
                new TradeShare { Trade = "Forester",   MinTier = 2, Min = 1, Share = 0.15f },
                // Fewer foragers as the village grows (Corey, December 2026): a town lives on
                // its fields and workshops, not on what its people pick up.
                new TradeShare { Trade = "Forager",    MinTier = 0, Min = 0, Share = 0.10f, MaxCountByTier = new[] { 4, 4, 3, 2, 2, 1 } },
                new TradeShare { Trade = "Herder",     MinTier = 1, Min = 0, Share = 0.10f },
                new TradeShare { Trade = "Quarrier",   MinTier = 1, Min = 0, Share = 0.10f },
                new TradeShare { Trade = "Potter",     MinTier = 1, Min = 0, Share = 0.05f },
                // One at least from tier 2: tier 3 wants a smithy, and its anvil is metal (E6).
                new TradeShare { Trade = "Miner",      MinTier = 2, Min = 1, Share = 0.05f, FromAdults = 14 },
                new TradeShare { Trade = "Healer",     MinTier = 2, Min = 0, Share = 0.05f },
                // A metal tool is a smith's work (E6): one from tier 2, when copper comes in.
                new TradeShare { Trade = "Smith",      MinTier = 2, Min = 1, Share = 0.04f, FromAdults = 8 },
                new TradeShare { Trade = "FireTender", MinTier = 1, Min = 0, Share = 0.08f },
                // About one guard in ten people (E12). Spearmen until the smith can make swords.
                new TradeShare { Trade = "Spearman",   MinTier = 2, MaxTier = 3, Min = 0, Share = 0.1f },
                new TradeShare { Trade = "Swordsman",  MinTier = 4, Min = 0, Share = 0.1f },
                // Wanted only while work lies far from the stores or loads wait on piles (E19).
                new TradeShare { Trade = "Courier",    MinTier = 0, Min = 1, Share = 0.05f, MaxCountByTier = new[] { 1, 1, 1, 2, 2, 3 } },
                // Caravans (E19). Without one the caravan takes a forager or a spare hand.
                new TradeShare { Trade = "Trader",     MinTier = 2, Min = 0, Share = 0.05f, MaxCountByTier = new[] { 0, 0, 1, 2, 2, 2 } },
                // Clothes and leather (E7a, Corey). One of each from FromAdults whatever the
                // shares say: the rows above take every adult at tier 2.
                // Food that spoils (E8): one preserver from eight adults at tier 2, when the
                // preserving house (a tier 2 building) can be had.
                new TradeShare { Trade = "Preserver",  MinTier = 2, Min = 0, Share = 0.03f, FromAdults = 8, MaxCountByTier = new[] { 0, 0, 1, 1, 2, 2 } },
                new TradeShare { Trade = "Clothier",   MinTier = 2, Min = 0, Share = 0.03f, FromAdults = 10, MaxCountByTier = new[] { 0, 0, 1, 1, 2, 2 } },
                new TradeShare { Trade = "Tanner",     MinTier = 2, Min = 0, Share = 0.03f, FromAdults = 12, MaxCountByTier = new[] { 0, 0, 1, 1, 2, 2 } },
            };
        }

        public class TradeShare
        {
            /// <summary>An EnumTrade name, matched without regard to case.</summary>
            [JsonProperty] public string Trade = "Forager";
            [JsonProperty] public int MinTier;

            /// <summary>
            /// Highest tier that wants it: the forester replaces the lumberjack at 2 (E4).
            /// Left out, it takes the default row's value for the trade, so a config written
            /// before this field existed still retires the lumberjack. For no cap, write 99:
            /// null is read as left out.
            /// </summary>
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public int? MaxTier;

            /// <summary>
            /// The most of this trade a village takes at each tier, 0 to 5 (last entry for any
            /// higher). Left out, the default row's value; no default, no cap.
            /// </summary>
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public int[] MaxCountByTier;

            /// <summary>The cap at a tier, or int.MaxValue for none.</summary>
            public int MaxCountAt(int tier)
                => MaxCountByTier == null || MaxCountByTier.Length == 0
                    ? int.MaxValue
                    : System.Math.Max(0, MaxCountByTier[System.Math.Clamp(tier, 0, MaxCountByTier.Length - 1)]);
            [JsonProperty] public int Min;
            [JsonProperty] public float Share;

            /// <summary>
            /// From this many adults the village keeps one of the trade even when the rows above
            /// have taken everyone, kept down to two fewer once it has one. 0: no such floor.
            /// Left out, the default row's value.
            /// </summary>
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public int? FromAdults;
        }

        public class MovementConfig
        {
            [JsonProperty] public float Stroll = 0.024f;
            [JsonProperty] public float Walk = 0.030f;
            [JsonProperty] public float Laden = 0.024f;
            [JsonProperty] public float Run = 0.045f;

            /// <summary>At or above this speed the run animation is used instead of walk.</summary>
            [JsonProperty] public float RunAnimationThreshold = 0.035f;

            /// <summary>
            /// How much of the claim a villager will stroll across, as a fraction of the
            /// radius. Under 1 so a stroll rarely ends exactly on the boundary and hands
            /// them straight to the tether.
            /// </summary>
            [JsonProperty] public float WanderClaimFraction = 0.85f;

            /// <summary>How far an unaffiliated villager strolls from wherever they are.</summary>
            [JsonProperty] public int WanderRadiusWithoutVillage = 16;

            [JsonProperty] public double WanderCooldownMinSec = 6;
            [JsonProperty] public double WanderCooldownMaxSec = 22;

            /// <summary>Abandon a stroll that has not arrived after this long.</summary>
            [JsonProperty] public double WanderGiveUpSec = 45;
        }

        public class ChatterConfig
        {
            /// <summary>
            /// Per render tick. The engine's own default is 0.0005, which is roughly one
            /// utterance every 30 seconds PER VILLAGER - fine for one, a machine shop for
            /// twenty. Raise it if your villages feel too quiet.
            /// </summary>
            [JsonProperty] public float IdleTalkChance = 0.00009f;

            /// <summary>Villager voice volume, 0 to 1.</summary>
            [JsonProperty] public float VoiceVolume = 0.55f;

            [JsonProperty] public float GreetRangeBlocks = 5f;
            [JsonProperty] public double GreetCooldownSec = 90;

            [JsonProperty] public float ChatRangeBlocks = 6f;
            [JsonProperty] public double ChatCooldownSec = 150;
            [JsonProperty] public double ChatStartChance = 0.04;

            /// <summary>Nobody within this range means no conversations are started at all.</summary>
            [JsonProperty] public float ChatWitnessRangeBlocks = 24f;

            /// <summary>How far away a player can still read what a villager says.</summary>
            [JsonProperty] public double SpeechTextRangeBlocks = 14;

            /// <summary>Set false to silence villager speech in chat entirely.</summary>
            [JsonProperty] public bool SpeechInChat = true;
        }

        public class VillagerConfig
        {
            [JsonProperty] public int CarryCapacity = 16;

            /// <summary>
            /// Whether a villager is handed the basic tool for their trade when they spawn.
            ///
            /// On by default because a tool is not a speed bonus in this game: an axe is
            /// what makes a tree fall rather than a log come off it, so a lumberjack with
            /// empty hands cannot do the job at all. Turn it off once the craft chain can
            /// make tools and villages have to earn them.
            /// </summary>
            [JsonProperty] public bool GiveTradeToolsOnSpawn = true;

            /// <summary>
            /// What the village spends replacing a worn out tool, by what the tool is made
            /// of (not its mining tier). Index 0 is flint and stone, 1 copper, 2 bronze,
            /// gold and silver, 3 iron, 4 steel.
            ///
            /// Paired arrays rather than one number because a stone axe is knapped and an
            /// iron one is smelted, and the pools they come out of are the whole point.
            /// A village with no metal makes stone tools and works slower for it.
            /// </summary>
            [JsonProperty] public float[] ToolMetalCostByTier = { 0, 6, 8, 12, 16, 20 };

            [JsonProperty] public float[] ToolStoneCostByTier = { 4, 0, 0, 0, 0, 0 };

            /// <summary>Every tool needs a handle, whatever it is made of.</summary>
            [JsonProperty] public float ToolWoodCost = 2f;

            /// <summary>
            /// The best tool tier a village of each tier knows how to make.
            ///
            /// A hamlet knaps stone. A place with a bloomery makes iron. This is what
            /// stops a founding village replacing a broken axe with a steel one, and it
            /// is the same ladder the storehouse forms use.
            /// </summary>
            [JsonProperty] public int[] BestToolTierByVillageTier = { 0, 1, 2, 3, 4, 5 };

            /// <summary>
            /// How many made tools the village keeps waiting on the rack.
            ///
            /// A cap rather than unlimited, because a village that turns its entire metal
            /// supply into spare hoes has made a bad decision on its own behalf.
            /// </summary>
            [JsonProperty] public int ToolRackCap = 8;

            /// <summary>
            /// Tools a village can make in a day with nobody whose job it is.
            /// Somebody knaps something in the evening; it is slow and that is the point.
            /// </summary>
            [JsonProperty] public int ToolsPerDayWithoutSmith = 1;

            /// <summary>
            /// Tools each smith turns out in a day.
            ///
            /// This is the whole argument for having a smith. A village that makes four
            /// tools a day gets its workers back on their feet four times as fast after a
            /// bad week, and every one of those days is work nobody else had to lose.
            /// </summary>
            [JsonProperty] public int ToolsPerDayPerSmith = 4;

            /// <summary>Seconds a smith hammers at the anvil for one tool, before pace. Authored.</summary>
            [JsonProperty] public float SmithSecPerTool = 45f;

            /// <summary>
            /// Metal the store keeps back when a smith makes an upgrade (a better tool for
            /// a worker who has one), so upgrades never take what a building needs. A tool
            /// for bare hands keeps none back. Authored.
            /// </summary>
            [JsonProperty] public float SmithUpgradeMetalReserve = 20f;

            /// <summary>
            /// Chance an ordinary villager is bold enough to fight back rather than run.
            /// Low on purpose: a village where every farmer swings at a drifter is a
            /// village that loses its farmers. Guards ignore this and are always bold.
            /// </summary>
            [JsonProperty] public double BoldChance = 0.2;

            /// <summary>Damage a villager with no weapon does when it fights back.</summary>
            [JsonProperty] public float UnarmedDamage = 1.5f;

            /// <summary>Seconds between swings.</summary>
            [JsonProperty] public float AttackIntervalSec = 1.5f;

            /// <summary>How long being hurt keeps a villager frightened or angry.</summary>
            [JsonProperty] public double ThreatMemorySec = 12;

            /// <summary>How close they need to be to swing.</summary>
            [JsonProperty] public float AttackRangeBlocks = 2.2f;

            /// <summary>Extra damage per tool tier they happen to be holding.</summary>
            [JsonProperty] public float DamagePerToolTier = 0.75f;

            /// <summary>
            /// Health fraction below which a fighter will fall back, but only if there is
            /// somebody to fall back behind. Alone, they fight on.
            /// </summary>
            [JsonProperty] public float RetreatBelowHealthFraction = 0.4f;

            /// <summary>How near another fighter has to be to count as support.</summary>
            [JsonProperty] public float SupportRangeBlocks = 12f;

            /// <summary>Work rate by tool tier: none, copper, bronze, iron, steel.</summary>
            [JsonProperty] public float[] WorkRateByToolTier = { 0.55f, 1.00f, 1.25f, 1.45f, 1.55f };
        }

        public class VillageConfig
        {
            /// <summary>
            /// How far a village claims out from its centre, by tier 0 to 5. A claim is
            /// a square, so a radius of 32 is a 65 block wide box.
            ///
            /// Six entries because there are six tiers. A tier-5 town keeps sprawling
            /// after this by appending grid modules rather than by claiming further out.
            /// </summary>
            [JsonProperty] public int[] ClaimRadiusByTier = { 24, 32, 44, 58, 74, 96 };

            /// <summary>How far the claim reaches above the centre block.</summary>
            [JsonProperty] public int ClaimHeightAbove = 40;

            /// <summary>And below, which is what a cellar or a mine head needs later.</summary>
            [JsonProperty] public int ClaimDepthBelow = 24;

            /// <summary>
            /// Two village centres closer than this, measured straight across, are refused.
            ///
            /// This is spacing, not the guard against overlapping claims. Claims are
            /// squares, so two centres 220 apart on a diagonal are only 155 apart along
            /// each axis, which two claims of 96 overlap. Founding separately refuses any
            /// site whose claim could ever meet another's: along at least one axis the
            /// centres must be more than twice the largest ClaimRadiusByTier apart.
            /// </summary>
            [JsonProperty] public float MinBlocksBetweenCentres = 220f;

            /// <summary>
            /// How much of a day a village must have been loaded for before that day is
            /// allowed into its measured production history. Below this the day is not
            /// recorded as zero production, it is not recorded at all.
            /// </summary>
            [JsonProperty] public float ObservedDayThreshold = 0.5f;

            /// <summary>
            /// How much of a dead village's stores are still in the crate when you find
            /// it. A settlement does not fail with a full granary, so the rest is assumed
            /// eaten, carried off by the survivors, or spoiled where it stood.
            /// </summary>
            [JsonProperty] public float RuinLootFraction = 0.4f;

            /// <summary>
            /// Whether a village founded on a superflat world starts with the wood and
            /// stone for its first camp. A vanilla superflat world has no trees, sticks or
            /// loose stone, so without this a village there can never build anything.
            /// The amount is read from the plans' own costs at founding, not set here.
            /// </summary>
            [JsonProperty] public bool SuperflatStartingStock = true;

            /// <summary>
            /// How many of its culture's tier 0 shelters the superflat starting stock pays
            /// for, alongside one of each other tier 0 building. Clamped to 0 to 4.
            /// </summary>
            [JsonProperty] public int SuperflatStartingShelters = 2;

            /// <summary>
            /// How many replacement tier 0 tools the superflat starting stock also pays
            /// for, at ToolStoneCostByTier[0] and ToolWoodCost each. First tools come with
            /// the villager, but the pit digger wears out shovels, and on superflat a tool
            /// made from the ledger takes stone the village can never earn back, which
            /// would leave the campfire short for good. Clamped to 0 to 10.
            /// </summary>
            [JsonProperty] public int SuperflatStartingToolSpares = 3;

            /// <summary>
            /// Food value of one serving of a cooked meal. A pot of stew is worth this
            /// times however many helpings are left in it, which is why a nearly empty
            /// pot and a full one are not worth the same to a village.
            /// </summary>
            /// <summary>
            /// Food value of one serving of a cooked meal.
            ///
            /// Kept at or below what the ingredients were worth on purpose. At two, a
            /// single carrot worth one became a one serving meal worth two, and a village
            /// with a cook could print food by passing it through the crate.
            /// </summary>
            [JsonProperty] public float MealServingValue = 1f;

            /// <summary>
            /// How far above the village centre a bed or workstation still counts as the
            /// village's. Applies to the scan and to beds placed one at a time alike, and
            /// never reaches past ClaimHeightAbove. A bed higher than this, a second storey
            /// on a hill above the cairn say, is not housing until this is raised.
            /// </summary>
            [JsonProperty] public int FacilityScanUp = 20;

            /// <summary>And below, for cellars and anything dug in. Never past ClaimDepthBelow.</summary>
            [JsonProperty] public int FacilityScanDown = 10;

            /// <summary>
            /// How far outside its claim a villager may drift before it turns round and
            /// walks home. A little slack so they can round a corner without being yanked.
            /// </summary>
            [JsonProperty] public int TetherSlackBlocks = 20;

            /// <summary>
            /// Stone the village spends putting its cairn back up.
            ///
            /// Repairs used to be free, which meant a player could break a village's
            /// storehouse every morning and it would appear again by lunchtime out of
            /// nothing. A village that cannot pay stays broken.
            /// </summary>
            [JsonProperty] public float MarkerRepairStone = 8f;

            /// <summary>Wood the village spends rebuilding its storehouse.</summary>
            [JsonProperty] public float StorehouseRepairWood = 16f;

            /// <summary>
            /// Observed days in a row a member may go without being loaded once before the
            /// roster lets them go. Only days the village itself was watched count, so a
            /// village nobody visits never loses anyone this way. A member who turns up
            /// again afterwards is put straight back on.
            ///
            /// A judgement, not a measurement: long enough that somebody who wandered past
            /// the loaded edge for an afternoon keeps their bed, short enough that a
            /// villager lost to a crash does not hold a bed and a plot slot for good.
            /// </summary>
            [JsonProperty] public int MemberMissingObservedDays = 3;
        }

        public class ScheduleConfig
        {
            /// <summary>Hour of day work begins. The game runs a 24 hour clock.</summary>
            [JsonProperty] public float WorkStartHour = 7f;

            /// <summary>And ends. Between this and sleeping, villagers are off duty.</summary>
            [JsonProperty] public float WorkEndHour = 19f;

            /// <summary>Hour they head for bed.</summary>
            [JsonProperty] public float SleepStartHour = 21f;

            /// <summary>And get up. Wraps past midnight, so this is a small number.</summary>
            [JsonProperty] public float SleepEndHour = 6f;

            /// <summary>
            /// Temporal stability below which a storm counts as bad enough to hide from.
            /// The game's own figure, so villagers shelter during the storms a player
            /// would shelter from rather than during ones we invented.
            /// </summary>
            [JsonProperty] public float ShelterBelowStability = 0.7f;

            /// <summary>How close to their bed counts as being in it, if mounting fails.</summary>
            [JsonProperty] public float BedArrivalBlocks = 1.8f;
        }

        /// <summary>Streets (BUILD_ORDER D3): routed from each finished building's door and paved by builders.</summary>
        public class StreetConfig
        {
            [JsonProperty] public bool Enabled = true;

            /// <summary>No new street is laid out while this many columns wait to be paved.</summary>
            [JsonProperty] public int MaxQueued = 400;

            /// <summary>A new building faces the nearest street within this many blocks, else the square.</summary>
            [JsonProperty] public int FaceStreetWithin = 12;

            /// <summary>Columns a builder paves in one go before the task ends and is offered again.</summary>
            [JsonProperty] public int ColumnsPerVisit = 6;

            /// <summary>Seconds per column paved, at a trained, fed builder's pace.</summary>
            [JsonProperty] public float SecondsPerColumn = 4f;

            /// <summary>Siting score for a building in sight of a street (D4), against about one per block from the square.</summary>
            [JsonProperty] public float StreetPull = 8f;
        }

        /// <summary>Houses built against each other on blank walls (BUILD_ORDER D3a).</summary>
        public class FormationConfig
        {
            [JsonProperty] public bool Enabled = true;

            /// <summary>Siting score for standing against another house, against about one per block from the square.</summary>
            [JsonProperty] public float JoinBonus = 20f;

            /// <summary>Days a formation holds its unbuilt ground after its last new house.</summary>
            [JsonProperty] public float HoldDays = 20f;
        }

        /// <summary>
        /// Claim spawn suppression (BUILD_ORDER E11): no hostile runtime spawns on a
        /// village's settled ground. Storm spawns are not affected; the engine spawns those
        /// by its own route.
        /// </summary>
        public class SpawnConfig
        {
            [JsonProperty] public bool Enabled = true;

            /// <summary>Blocks round a standing or rising building that count as its ground.</summary>
            [JsonProperty] public int BuildingMargin = 2;

            /// <summary>Blocks either side of a paved street.</summary>
            [JsonProperty] public int StreetReach = 2;

            /// <summary>Half the width of the square round the storehouse (or the centre).</summary>
            [JsonProperty] public int SquareReach = 6;
        }

        /// <summary>
        /// Wounds and the healer (BUILD_ORDER E14). The engine heals a villager's health in
        /// under a day on its own (EntityBehaviorHealth.ApplyRegenAndHunger, 0.000333 per
        /// game second), so a wound is the mod's own state on top of it. These figures are
        /// design: there is nothing in the game to read a wound's length from.
        /// </summary>
        public class WoundConfig
        {
            [JsonProperty] public bool Enabled = true;

            /// <summary>A hit that leaves health below this share of the maximum wounds.</summary>
            [JsonProperty] public float WoundBelow = 0.5f;

            /// <summary>Days a full wound takes to heal untended.</summary>
            [JsonProperty] public float DaysToHeal = 6f;

            /// <summary>How much faster it heals on a day a healer has tended it.</summary>
            [JsonProperty] public float TendedRate = 3f;

            /// <summary>Work pace lost at a full wound: 0.6 means a badly hurt villager works at 0.4.</summary>
            [JsonProperty] public float PaceCut = 0.6f;

            /// <summary>
            /// Odds a blow that would kill is survived, left on one point of health with a
            /// full wound, when a healer of the village is within <see cref="HealerReach"/>.
            /// Never for a villager already that badly hurt.
            /// </summary>
            [JsonProperty] public float SavedWithHealer = 0.6f;

            /// <summary>Fewest days between two saves from a killing blow for one villager.</summary>
            [JsonProperty] public float SaveEveryDays = 3f;

            /// <summary>The same with no healer near. Zero is the game's own rule: they die.</summary>
            [JsonProperty] public float SavedWithout = 0f;

            [JsonProperty] public int HealerReach = 64;

            /// <summary>Wound at or above which a villager runs from a fight rather than standing.</summary>
            [JsonProperty] public float FleeAbove = 0.5f;

            /// <summary>
            /// Odds a killing blow is survived when the village has a standing infirmary and a
            /// grown herbalist (the Healer trade) anywhere in it, in place of
            /// <see cref="SavedWithHealer"/> when that is lower. Authored: what turns a raid
            /// that costs eight people into one that costs three.
            /// </summary>
            [JsonProperty] public float SavedWithInfirmary = 0.8f;

            /// <summary>How much faster a wound heals while its villager lies in the infirmary. Multiplies the tended rate. Authored.</summary>
            [JsonProperty] public float InfirmaryRate = 2f;

            /// <summary>Wound at or above which a villager stops work and lies up in the infirmary, if there is one. Authored.</summary>
            [JsonProperty] public float ConvalesceAbove = 0.4f;

            /// <summary>Adults from which a village of the Healer row's tier keeps one herbalist whatever the shares say. Authored.</summary>
            [JsonProperty] public int HerbalistFromAdults = 8;
        }

        /// <summary>
        /// Body temperature (BUILD_ORDER E10). The temperature itself is the game's own sum
        /// (see FFVillager.Warmth.cs); what it does to a villager is design.
        /// </summary>
        public class WarmthConfig
        {
            [JsonProperty] public bool Enabled = true;

            /// <summary>Seconds between readings per villager. The game reads a player's every 1 to 3.</summary>
            [JsonProperty] public float IntervalSec = 10f;

            /// <summary>Pace lost at four degrees below normal, the game's freezing line.</summary>
            [JsonProperty] public float PaceCut = 0.5f;

            /// <summary>Hours freezing in a day that count as a day frozen.</summary>
            [JsonProperty] public float FrozenDayHours = 3f;

            /// <summary>Days frozen in a row before a villager leaves.</summary>
            [JsonProperty] public int DaysBeforeLeaving = 3;

            /// <summary>Degrees under normal at which a villager with a bed in a room goes in to warm up.</summary>
            [JsonProperty] public float WarmUpBelow = 3f;

            /// <summary>Whether villagers take the game's own freeze damage, as a player does with harsh winters on.</summary>
            [JsonProperty] public bool FreezeDamage = false;
        }

        /// <summary>The courier (E19). Authored numbers.</summary>
        public class CourierConfig
        {
            [JsonProperty] public bool Enabled = true;

            /// <summary>
            /// A worker further than this from the storehouse (blocks, flat) leaves the load on
            /// a pile for the courier, when the village has one. Authored: about the claim of a
            /// small village, so only the outlying plots use it.
            /// </summary>
            [JsonProperty] public float DropBeyond = 32f;

            /// <summary>A load joins a pile within this many blocks rather than starting a new one.</summary>
            [JsonProperty] public int PileReach = 6;

            /// <summary>
            /// Past this many items on piles for each courier, workers walk loads home
            /// themselves. Authored: about eight courier trips' worth.
            /// </summary>
            [JsonProperty] public int MaxPiledItemsPerCourier = 128;

            public void Normalise()
            {
                if (!float.IsFinite(DropBeyond)) DropBeyond = 32f;
                DropBeyond = System.Math.Clamp(DropBeyond, 8f, 256f);
                PileReach = System.Math.Clamp(PileReach, 1, 16);
                MaxPiledItemsPerCourier = System.Math.Clamp(MaxPiledItemsPerCourier, 16, 4096);
            }
        }

        /// <summary>
        /// Planning for the lean season (E8): fields sized for a year that has a winter in
        /// it, and a village that sees a winter coming and lays in food for it. How fast a
        /// crop grows on a given day is the game's own roll (BlockEntityFastForwardGrowth:
        /// 1 + (temperature - DelayGrowthBelowTemperature) x LossPerDegree, from the farming
        /// config), sampled over the coming year at the village.
        /// </summary>
        public class WinterConfig
        {
            /// <summary>Plan for the lean season at all. Off: fields and farmers as before 0.41.0.</summary>
            [JsonProperty] public bool Plan = true;

            /// <summary>
            /// A day whose average growth chance, as the game rolls it, is under this counts as
            /// lean: crops all but stand still. Authored. 0.25 is about 2.5 degrees with the
            /// game's default farming config.
            /// </summary>
            [JsonProperty] public float LeanGrowth = 0.25f;

            /// <summary>How many days ahead a village starts laying in food for a lean spell. Authored.</summary>
            [JsonProperty] public int LookaheadDays = 27;

            /// <summary>Share of the lean spell's food a village wants in store when it starts. Authored.</summary>
            [JsonProperty] public float Reserve = 1f;

            /// <summary>
            /// The farmers' labour share is multiplied by the field multiplier, up to this share
            /// of the adults, the rise taken from the foragers' share first. Authored.
            /// </summary>
            [JsonProperty] public float MaxFarmerShare = 0.4f;

            /// <summary>A run of lean days shorter than this (on a week's running mean) is weather, not a winter. Authored.</summary>
            [JsonProperty] public int MinLeanDays = 5;

            /// <summary>The most lean days a village stocks for ahead of a spell. Authored.</summary>
            [JsonProperty] public int MaxPlannedLeanDays = 40;

            /// <summary>
            /// Fields are sized for the year's average growth (a field that grows half the
            /// year feeds half as many), up to this many times the summer figure. Authored cap.
            /// </summary>
            [JsonProperty] public float MaxFieldMul = 2.5f;

            public void Normalise()
            {
                if (!float.IsFinite(LeanGrowth)) LeanGrowth = 0.25f;
                LeanGrowth = System.Math.Clamp(LeanGrowth, 0f, 1f);
                LookaheadDays = System.Math.Clamp(LookaheadDays, 0, 400);
                if (!float.IsFinite(Reserve)) Reserve = 1f;
                Reserve = System.Math.Clamp(Reserve, 0f, 5f);
                if (!float.IsFinite(MaxFarmerShare)) MaxFarmerShare = 0.4f;
                MaxFarmerShare = System.Math.Clamp(MaxFarmerShare, 0f, 1f);
                MinLeanDays = System.Math.Clamp(MinLeanDays, 1, 100);
                MaxPlannedLeanDays = System.Math.Clamp(MaxPlannedLeanDays, 1, 400);
                if (!float.IsFinite(MaxFieldMul)) MaxFieldMul = 2.5f;
                MaxFieldMul = System.Math.Clamp(MaxFieldMul, 1f, 10f);
            }
        }

        /// <summary>Food that spoils, and the preserver (E8, VillageLedger.Food, VillageRegistry.Preserving).</summary>
        public class PreservingConfig
        {
            /// <summary>Food in the ledger spoils, lot by lot, at the game's own rates. Off: it keeps for ever, as before 0.40.0.</summary>
            [JsonProperty] public bool Spoil = true;

            /// <summary>
            /// How fast food in a sealed crock ages against the storehouse's own rate. 0.25,
            /// read from the game: BlockCrock.GetContainingTransitionModifierPlaced gives a
            /// sealed crock with no meal recipe 0.25.
            /// </summary>
            [JsonProperty] public float SealedRate = 0.25f;

            /// <summary>Food one crock holds, in ledger units. Authored: a crock is four servings of a meal.</summary>
            [JsonProperty] public float CrockHolds = 16f;

            /// <summary>
            /// Food spent sealing one crock. The game seals a crock with one rendered fat or one
            /// beeswax, neither of which the ledger keeps; this stands for the fat. Authored.
            /// </summary>
            [JsonProperty] public float SealantPerCrock = 1f;

            /// <summary>Crocks (made or sealed) each preserver gets through in a day. Authored.</summary>
            [JsonProperty] public int CrocksPerDayPerPreserver = 8;

            /// <summary>Most crocks a village keeps. Authored.</summary>
            [JsonProperty] public int MaxCrocks = 120;

            /// <summary>Seconds of work at the barrel for one crock, before pace. Authored.</summary>
            [JsonProperty] public float SecPerCrock = 20f;

            /// <summary>The curing house: raw meat salt-cured (the game's recipe) or, without salt, smoked.</summary>
            [JsonProperty] public bool Cure = true;

            /// <summary>Food in one curing batch, one barrel's work; a batch counts against the preserver's day like a crock. Authored.</summary>
            [JsonProperty] public float CureBatch = 16f;

            /// <summary>
            /// Fresh hours of smoked meat. The game has no smoking, so this is authored: three
            /// months at the default calendar, a quarter of the game's cured meat (8760).
            /// </summary>
            [JsonProperty] public float SmokedFreshHours = 2160f;

            /// <summary>Hours smoked meat takes to rot once past fresh. Authored.</summary>
            [JsonProperty] public float SmokedTransHours = 240f;

            /// <summary>Wood per unit of meat food smoked. Authored.</summary>
            [JsonProperty] public float WoodPerSmoked = 0.25f;

            /// <summary>Most salt a village keeps; halite past this goes to the stone pool as before. Authored.</summary>
            [JsonProperty] public float SaltCap = 512f;

            public void Normalise()
            {
                if (!float.IsFinite(SealedRate)) SealedRate = 0.25f;
                SealedRate = System.Math.Clamp(SealedRate, 0f, 1f);
                if (!float.IsFinite(CrockHolds)) CrockHolds = 16f;
                CrockHolds = System.Math.Clamp(CrockHolds, 0.5f, 1000f);
                if (!float.IsFinite(SealantPerCrock)) SealantPerCrock = 1f;
                SealantPerCrock = System.Math.Clamp(SealantPerCrock, 0f, CrockHolds * 0.5f);
                CrocksPerDayPerPreserver = System.Math.Clamp(CrocksPerDayPerPreserver, 0, 200);
                MaxCrocks = System.Math.Clamp(MaxCrocks, 0, 10000);
                if (!float.IsFinite(SecPerCrock)) SecPerCrock = 20f;
                SecPerCrock = System.Math.Clamp(SecPerCrock, 1f, 3600f);
                if (!float.IsFinite(CureBatch)) CureBatch = 16f;
                CureBatch = System.Math.Clamp(CureBatch, 0.5f, 1000f);
                if (!float.IsFinite(SmokedFreshHours)) SmokedFreshHours = 2160f;
                SmokedFreshHours = System.Math.Clamp(SmokedFreshHours, 0f, 100000f);
                if (!float.IsFinite(SmokedTransHours)) SmokedTransHours = 240f;
                SmokedTransHours = System.Math.Clamp(SmokedTransHours, 0f, 100000f);
                if (!float.IsFinite(WoodPerSmoked)) WoodPerSmoked = 0.25f;
                WoodPerSmoked = System.Math.Clamp(WoodPerSmoked, 0f, 100f);
                if (!float.IsFinite(SaltCap)) SaltCap = 512f;
                SaltCap = System.Math.Clamp(SaltCap, 0f, 100000f);
            }
        }

        /// <summary>The clothier and the leatherworker (E7a, VillageRegistry.Clothes).</summary>
        public class ClothesConfig
        {
            [JsonProperty] public bool Enabled = true;

            /// <summary>
            /// A villager's clothes wear as a player's do: the engine takes hours / 1296 off a
            /// garment's condition each update while its wearer is moving
            /// (EntityBehaviorBodyTemperature). Off, they never wear.
            /// </summary>
            [JsonProperty] public bool Wear = true;

            /// <summary>
            /// A garment below this condition is replaced. 0.5, read from the game: warmth is
            /// min(max, condition x 2 x max) (CollectibleBehaviorWearable.GetWarmth), so it is
            /// full down to half condition and falls from there.
            /// </summary>
            [JsonProperty] public float ReplaceBelow = 0.5f;

            /// <summary>Garments each clothier or leatherworker makes in a day. Authored.</summary>
            [JsonProperty] public int PiecesPerDayPerMaker = 2;

            /// <summary>Most finished garments waiting in the store for each body slot. Authored.</summary>
            [JsonProperty] public int PerSlotInStore = 2;

            /// <summary>Seconds of work at the station for one piece, before pace. Authored.</summary>
            [JsonProperty] public float SecPerPiece = 45f;

            /// <summary>Cloth kept back from clothes, for whatever else needs it. Authored.</summary>
            [JsonProperty] public float ClothReserve = 10f;

            public void Normalise()
            {
                if (!float.IsFinite(ReplaceBelow)) ReplaceBelow = 0.5f;
                ReplaceBelow = System.Math.Clamp(ReplaceBelow, 0.05f, 0.95f);
                PiecesPerDayPerMaker = System.Math.Clamp(PiecesPerDayPerMaker, 0, 50);
                PerSlotInStore = System.Math.Clamp(PerSlotInStore, 0, 20);
                if (!float.IsFinite(SecPerPiece)) SecPerPiece = 45f;
                SecPerPiece = System.Math.Clamp(SecPerPiece, 1f, 3600f);
                if (!float.IsFinite(ClothReserve)) ClothReserve = 10f;
                ClothReserve = System.Math.Clamp(ClothReserve, 0f, 10000f);
            }
        }

        /// <summary>The player's trader stall (E19).</summary>
        public class StallConfig
        {
            [JsonProperty] public bool Enabled = true;

            /// <summary>Tier from which a village deals in rusty gears as well as goods. Authored: "a town".</summary>
            [JsonProperty] public int CoinFromTier = 3;

            /// <summary>
            /// The village sells at its scarcity price times this and buys at it times
            /// BuyMarkdown. Authored. The gap has to stay wide enough that buying and selling
            /// back at one stall loses: SellMarkup above 1 and BuyMarkdown below 1.
            /// </summary>
            [JsonProperty] public float SellMarkup = 1.25f;
            [JsonProperty] public float BuyMarkdown = 0.8f;

            /// <summary>
            /// Credit per rusty gear if the game's trade lists cannot be read (fewer than five
            /// entries priced). Normally the value is the median read from them. Authored.
            /// </summary>
            [JsonProperty] public float FallbackGearCredit = 1f;

            /// <summary>Whether players (other than in creative) are kept out of a living village's storehouse and trade at its stall instead.</summary>
            [JsonProperty] public bool StorehouseClosedToPlayers = true;

            /// <summary>Whether the storehouse moves into a finished storage building (the larder, the store shed), with the stall outside its door.</summary>
            [JsonProperty] public bool StorehouseInStore = true;

            /// <summary>
            /// The village stops buying a pool at the stall once it holds this many times what
            /// it wants of it. Authored: 4 is where the scarcity price stops falling, so past it
            /// the stall was a bottomless sink for dirt and stone at a floor price.
            /// </summary>
            [JsonProperty] public float StopBuyingAtWantTimes = 4f;

            public void Normalise()
            {
                CoinFromTier = System.Math.Clamp(CoinFromTier, 0, 6);
                if (!float.IsFinite(SellMarkup)) SellMarkup = 1.25f;
                if (!float.IsFinite(BuyMarkdown)) BuyMarkdown = 0.8f;
                SellMarkup = System.Math.Clamp(SellMarkup, 1.01f, 10f);
                BuyMarkdown = System.Math.Clamp(BuyMarkdown, 0.05f, 0.99f);
                if (!float.IsFinite(FallbackGearCredit) || FallbackGearCredit <= 0) FallbackGearCredit = 1f;
                if (!float.IsFinite(StopBuyingAtWantTimes)) StopBuyingAtWantTimes = 4f;
                StopBuyingAtWantTimes = System.Math.Clamp(StopBuyingAtWantTimes, 1.5f, 100f);
            }
        }

        /// <summary>
        /// Caravans between villages (BUILD_ORDER E19). Every number here is authored, not
        /// measured, except the walking pace, which each caravan measures for itself while
        /// someone watches it and uses from then on.
        /// </summary>
        public class CaravanConfig
        {
            [JsonProperty] public bool Enabled = true;

            /// <summary>
            /// Whether routes travelled often wear paths and then roads (and cut through hills).
            /// Off for players who do not want the ground between villages changed; caravans
            /// still trade and walk.
            /// </summary>
            [JsonProperty] public bool RoadsForm = true;

            /// <summary>
            /// Off (the default): at deep water a caravan leaves the world, even in sight, and the
            /// clock carries it across; it comes back once the route is clear of water. On:
            /// it crosses by raft in sight. The rafts lean on two engine patches and have not
            /// been seen working in game; treat them as experimental.
            /// </summary>
            [JsonProperty] public bool RaftsInSight = false;

            /// <summary>Trips along a route before it wears a dirt path, and before it is a road.</summary>
            [JsonProperty] public int TripsForPath = 5;
            [JsonProperty] public int TripsForRoad = 10;

            /// <summary>The farthest apart, centre to centre, two villages trade. About three worldgen cells.</summary>
            [JsonProperty] public int TradeRangeBlocks = 2300;

            /// <summary>The lowest tier that sends caravans.</summary>
            [JsonProperty] public int MinTier = 1;

            /// <summary>Days a village waits after a caravan comes home before sending another.</summary>
            [JsonProperty] public int DaysBetween = 3;

            [JsonProperty] public int MaxTraders = 2;
            [JsonProperty] public int MaxGuards = 2;

            /// <summary>What one trader carries at most, in pool units.</summary>
            [JsonProperty] public float LoadPerTrader = 20f;

            /// <summary>
            /// Off screen pace until a caravan has walked where someone could see it and
            /// measured its own. Blocks per real second.
            /// </summary>
            [JsonProperty] public float DefaultBlocksPerSec = 1.5f;

            /// <summary>
            /// A caravan is put into the world when a player is this close to it and the
            /// ground there is loaded, and taken out again past this plus 32.
            /// </summary>
            [JsonProperty] public int SeenRangeBlocks = 96;

            /// <summary>
            /// How much of each pool a village wants per head before it calls itself short
            /// (under half of it) or has some to sell (over one and a half times it).
            /// </summary>
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, float> WantPerHead = new Dictionary<string, float>
            {
                ["Food"] = 6f, ["Wood"] = 6f, ["Stone"] = 6f, ["Clay"] = 3f, ["Metal"] = 2f, ["Cloth"] = 1f, ["Earth"] = 2f
            };

            /// <summary>
            /// What a unit of each pool is worth where it is neither short nor plentiful. Scaled
            /// by scarcity at each village (want over stock, between a quarter and four times).
            /// </summary>
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, float> BaseValue = new Dictionary<string, float>
            {
                ["Food"] = 1f, ["Wood"] = 0.5f, ["Stone"] = 0.5f, ["Clay"] = 1f, ["Metal"] = 4f, ["Cloth"] = 2f, ["Earth"] = 0.25f
            };

            public void Normalise()
            {
                TripsForPath = System.Math.Clamp(TripsForPath, 1, 1000);
                TripsForRoad = System.Math.Clamp(TripsForRoad, TripsForPath, 1000);
                TradeRangeBlocks = System.Math.Clamp(TradeRangeBlocks, 64, 20000);
                MinTier = System.Math.Clamp(MinTier, 0, 5);
                DaysBetween = System.Math.Clamp(DaysBetween, 0, 365);
                MaxTraders = System.Math.Clamp(MaxTraders, 1, 4);
                MaxGuards = System.Math.Clamp(MaxGuards, 0, 4);
                if (!float.IsFinite(LoadPerTrader)) LoadPerTrader = 20f;
                LoadPerTrader = System.Math.Clamp(LoadPerTrader, 1f, 500f);
                if (!float.IsFinite(DefaultBlocksPerSec)) DefaultBlocksPerSec = 1.5f;
                DefaultBlocksPerSec = System.Math.Clamp(DefaultBlocksPerSec, 0.2f, 10f);
                SeenRangeBlocks = System.Math.Clamp(SeenRangeBlocks, 32, 256);
                WantPerHead ??= new CaravanConfig().WantPerHead;
                BaseValue ??= new CaravanConfig().BaseValue;
                // A price of nothing or less made stall goods free, or buying them paid.
                foreach (string k in new List<string>(BaseValue.Keys))
                    if (!float.IsFinite(BaseValue[k]) || BaseValue[k] < 0.01f) BaseValue[k] = 0.01f;
            }

            public float Want(EnumVillageResource r) => Read(WantPerHead, r, 0f);
            public float Base(EnumVillageResource r) => Read(BaseValue, r, 1f);

            private static float Read(Dictionary<string, float> d, EnumVillageResource r, float fallback)
            {
                if (d == null) return fallback;
                foreach (var kv in d)
                    if (string.Equals(kv.Key, r.ToString(), System.StringComparison.OrdinalIgnoreCase))
                        return float.IsFinite(kv.Value) && kv.Value >= 0 ? kv.Value : fallback;
                return fallback;
            }
        }

        /// <summary>The garrison (BUILD_ORDER E12).</summary>
        public class GuardConfig
        {
            [JsonProperty] public bool Enabled = true;
            [JsonProperty] public float WatchIntervalSec = 3f;
            [JsonProperty] public float WatchRangeBlocks = 24f;

            /// <summary>The smith makes armour for guards, and guards wear it (VillageRegistry.Armour).</summary>
            [JsonProperty] public bool ArmourFromSmith = true;

            /// <summary>The armour construction made, as the game's item code has it: armor-{part}-{construction}-{metal}. Chain comes in every working metal.</summary>
            [JsonProperty] public string ArmourConstruction = "chain";

            /// <summary>Most pieces the armour store holds before the smith stops making them. Authored.</summary>
            [JsonProperty] public int ArmourStoreCap = 6;

            /// <summary>
            /// Most armour pieces a village's smiths make in a day. Authored. A copper chain body
            /// is about 88 metal by the recipe, and without a cap the smith could empty the store
            /// of metal a building is waiting for in one day.
            /// </summary>
            [JsonProperty] public int ArmourPiecesPerDay = 1;
        }

        /// <summary>Street lights and the fire tender (BUILD_ORDER E9).</summary>
        public class LightConfig
        {
            [JsonProperty] public bool Enabled = true;

            /// <summary>
            /// No two of a village's lights closer than this along either axis. Worked out on
            /// paper from light 14 falling one a block and rifts refused at 3 or more; check in game.
            /// </summary>
            [JsonProperty] public int Spacing = 10;

            [JsonProperty] public int MaxLights = 40;
            [JsonProperty] public int PlannedPerDay = 6;

            /// <summary>Hearths are fed when the village is colder than this (degrees C). Authored.</summary>
            [JsonProperty] public float HearthsBelowC = 10f;

            /// <summary>
            /// Firewood a hearth is topped up to. One piece burns 24 s, 96 s with nothing
            /// cooking (firewood.json, BlockEntityFirepit), so 8 is about 13 real minutes.
            /// </summary>
            [JsonProperty] public int FirewoodPerLoad = 8;

            /// <summary>
            /// Firewood the village will put on its fires in a day, all hearths together. A cold
            /// loaded hearth burns about 37 an hour of real time (24 s a piece, four times that
            /// with nothing cooking), so without a cap the fires eat the wood store. Authored.
            /// </summary>
            [JsonProperty] public int HearthWoodPerDay = 24;
        }

        /// <summary>Villages that found themselves near players (BUILD_ORDER E15).</summary>
        public class WorldgenConfig
        {
            [JsonProperty] public bool Enabled = true;

            /// <summary>Side of the square cells the world is cut into; each gets one roll.</summary>
            [JsonProperty] public int CellBlocks = 768;

            /// <summary>Odds a cell holds a village. Semi-rare by default.</summary>
            [JsonProperty] public float ChancePerCell = 0.35f;

            /// <summary>No player's view may reach the claim: it must lie this far past each player's approved view distance, and never nearer than MinPlayerBlocks.</summary>
            [JsonProperty] public int BeyondViewBlocks = 32;
            [JsonProperty] public int MinPlayerBlocks = 128;

            /// <summary>And no further than this past the nearest player's view, or there is no hurry.</summary>
            [JsonProperty] public int MaxBeyondViewBlocks = 384;

            /// <summary>Most the ground may rise across the middle of the spot.</summary>
            [JsonProperty] public int MaxRise = 3;

            /// <summary>Who walks in with a village that founds itself.</summary>
            [JsonProperty] public string[] FoundingParty = { "Builder", "Farmer", "Lumberjack" };
        }

        /// <summary>Claim growth (BUILD_ORDER E16).</summary>
        public class AnnexConfig
        {
            [JsonProperty] public bool Enabled = true;

            /// <summary>Observed days in a row with no room before it takes in land.</summary>
            [JsonProperty] public int DaysBeforeAnnex = 3;

            /// <summary>Blocks the claim grows by each time.</summary>
            [JsonProperty] public int StepBlocks = 4;
        }

        /// <summary>Cell churn (BUILD_ORDER D8): an idle inner field moves out when houses have no room.</summary>
        public class ChurnConfig
        {
            [JsonProperty] public bool Enabled = true;

            /// <summary>In-game days between two fields moved.</summary>
            [JsonProperty] public float DaysBetween = 2f;

            /// <summary>Only a field within this share of the claim radius of the centre is moved.</summary>
            [JsonProperty] public float InnerShare = 0.5f;

            /// <summary>Days the ground it left is kept for houses.</summary>
            [JsonProperty] public float ReserveDays = 7f;
        }

        /// <summary>
        /// The mod's own log file, Logs/foundriesfrontiers.log (see FFLog). Made for opening
        /// a world, letting it run, and sending the file over.
        /// </summary>
        public class LoggingConfig
        {
            /// <summary>Whether the mod writes its own log file at all.</summary>
            [JsonProperty] public bool Enabled = true;

            /// <summary>The file's name, in the game's Logs folder. The last session's is kept as name.prev.log.</summary>
            [JsonProperty] public string FileName = "foundriesfrontiers.log";

            /// <summary>The file stops growing at this size for the session. A guard against a loop filling a disk.</summary>
            [JsonProperty] public int MaxFileMB = 50;

            /// <summary>
            /// Off, Info or Verbose for each category: General, Day, Plan, Build, Plot, People,
            /// Labour, Tier, Ledger, Ai, Path, Work, Claims, Perf, Heartbeat, Mark. A category not
            /// listed is Info. Warnings and errors are written whatever the level. General is
            /// every older [F&F] line, whose debug lines are Verbose.
            /// </summary>
            [JsonProperty] public Dictionary<string, string> Levels = new Dictionary<string, string>
            {
                { "General", "Verbose" },
                { "Ai", "Info" },
                { "Path", "Info" }
            };

            /// <summary>The same line again within this many real seconds is counted, not written.</summary>
            [JsonProperty] public float RepeatWindowSeconds = 60f;

            /// <summary>Real seconds between status lines for every loaded village and villager. 0 turns them off.</summary>
            [JsonProperty] public int HeartbeatSeconds = 300;

            /// <summary>How many lines each village keeps in its saved day log (/ff village log).</summary>
            [JsonProperty] public int DayLogLines = 300;

            /// <summary>Real seconds a villager may stand on one task in one spot before it is logged as possibly stuck.</summary>
            [JsonProperty] public float StuckSeconds = 120f;

            /// <summary>
            /// The test build's extra logging (on while the mod is being played to find bugs;
            /// **turn the default off before a public release**, H10):
            /// Work, Ledger, Labour, Plan, Build, Trade and People at Verbose unless Levels names
            /// them, and the village self-check (VillageRegistry.Audit) every game hour.
            /// </summary>
            [JsonProperty] public bool TestBuild = true;

            /// <summary>Short runs of one task inside LoopWindowSeconds that are written as a LOOP. 0 turns it off.</summary>
            [JsonProperty] public int LoopRuns = 12;

            /// <summary>A run that ends itself under this many real seconds counts as short.</summary>
            [JsonProperty] public float LoopShortSeconds = 2f;

            /// <summary>Real seconds the short runs are counted over.</summary>
            [JsonProperty] public float LoopWindowSeconds = 600f;
        }

        public class PerformanceConfig
        {
            /// <summary>
            /// Multiplies every AI task's think interval. Above 1 makes villagers think
            /// less often and cost less; below 1 makes them more responsive and cost more.
            /// The first dial to reach for on a struggling server.
            /// </summary>
            [JsonProperty] public float ThinkIntervalMultiplier = 1.0f;

            /// <summary>Think intervals multiply by this when no player is in range.</summary>
            [JsonProperty] public float UnobservedThrottle = 8f;

            /// <summary>Beyond this distance from any player, tasks are throttled.</summary>
            [JsonProperty] public float ObservedRangeBlocks = 48f;

            /// <summary>
            /// Whether the mod times its own systems for /ff debug perf. Costs two clock
            /// reads per timed call, which is nothing next to the work being timed, but a
            /// server that never looks can turn it off.
            /// </summary>
            [JsonProperty] public bool MeasureTiming = true;
        }

        public class PlotConfig
        {
            /// <summary>
            /// Half the width of a new plot, by kind, in the order the enum declares
            /// them: woodlot, field, pasture, quarry, clay pit, mine head, terrace.
            /// A half size of 6 makes a 13x13 plot.
            /// </summary>
            /// The mine head is 3 rather than 2 because the mouth is a stepped pit and
            /// a pit needs one ring of plot per block of depth to terrace back up to
            /// ground level. A half size of 3 is a 7x7 plot, which is exactly enough room
            /// for the default mouth depth of 4.
            [JsonProperty] public int[] HalfSizeByKind = { 8, 6, 7, 5, 4, 3, 6 };

            /// <summary>How many people each kind of plot has room for.</summary>
            [JsonProperty] public int[] WorkerCapByKind = { 2, 2, 1, 2, 1, 2, 3 };

            /// <summary>
            /// How many of each kind a village may hold, by tier. A hamlet with four
            /// quarries is not a hamlet. Indexed by tier, then by kind.
            /// </summary>
            [JsonProperty] public int[] MaxPlotsByTier = { 2, 4, 6, 9, 12, 16 };

            /// <summary>
            /// How many villagers one field feeds. A village keeps fields for its
            /// population divided by this, rounded up, plus its spare
            /// (<see cref="SparePlotsByKind"/>). Clamped to 0.5 to 50.
            ///
            /// Worked out from the game's own numbers (1.22.7 assets and decompiled
            /// EntityBehaviorHunger), not measured in play:
            /// - A person loses 0.96 saturation per real second while active (a quarter
            ///   of that while idle), scaled so that per game day it does not depend on
            ///   calendar speed. A 2,880 second day is 2,765 saturation active, 691 idle.
            /// - A field is 13 by 13, 169 squares, 165 once its four wells are in.
            /// - A carrot square gives 11 carrots at 100 satiety each, every 1.03 months,
            ///   9.3 days at the default 9 days a month, about 118 a day. Onion and parsnip
            ///   are close. So a carrot field gives about 19,500 saturation a day while it
            ///   grows, enough for about 7 people.
            /// - Spelt and rye give 5.5 to 6 grain a square over 1.78 months (16 days),
            ///   and raw grain is 60 satiety, not 100: about 22 a day a square, 3,700 a
            ///   field, enough for about 1.3 people.
            /// The mod does not yet make villagers eat, so nothing in play checks this.
            /// The default of 3 is a design knob between the grain and the carrot figure,
            /// not a measurement. It does not account for winter, when nothing grows.
            /// </summary>
            [JsonProperty] public float PeopleFedPerField = 3f;

            /// <summary>
            /// Plots a village keeps beyond what its people need, by kind, in the enum's
            /// order: woodlot, field, pasture, quarry, clay pit, mine head, terrace. A
            /// spare woodlot or field lets one rest and regrow while the other is worked.
            /// Ground that does not regrow gets no spare, because an idle quarry is the
            /// player's ground taken for nothing.
            /// </summary>
            [JsonProperty] public int[] SparePlotsByKind = { 1, 1, 1, 0, 0, 0, 0 };

            /// <summary>Keep plots this far apart, so work on one does not land on another.</summary>
            [JsonProperty] public int SeparationBlocks = 2;

            /// <summary>Keep plots this far inside the claim edge.</summary>
            [JsonProperty] public int ClaimEdgeMarginBlocks = 6;

            /// <summary>
            /// Keep plots this far from the village centre, so nobody sites a quarry on
            /// the town square. Smaller than it sounds: it is measured from the cairn.
            /// </summary>
            [JsonProperty] public int CentreClearanceBlocks = 10;

            /// <summary>
            /// The most the ground may rise and fall across a plot before it is rejected.
            /// A field on a cliff is not a field.
            /// </summary>
            [JsonProperty] public int FlatnessTolerance = 5;

            /// <summary>How many candidate sites to try before giving up on a plot.</summary>
            [JsonProperty] public int SiteAttempts = 60;

            /// <summary>
            /// How many columns to sample when scoring a candidate. Every column would be
            /// exact and pointless: a 17x17 woodlot is 289 height lookups per candidate
            /// per attempt, and the answer barely moves.
            /// </summary>
            [JsonProperty] public int SampleColumns = 24;

            /// <summary>
            /// A plot nobody has worked for this many days is called exhausted rather
            /// than left on the books as active forever.
            /// </summary>
            [JsonProperty] public int IdleDaysBeforeExhausted = 20;
        }

        public class WorkConfig
        {
            /// <summary>How close a worker must be to a block to act on it.</summary>
            [JsonProperty] public float ReachBlocks = 2.6f;

            /// <summary>
            /// Seconds of work for one block, before tools and skill. Deliberately slow:
            /// a villager who strips a forest in a minute is a machine, not a person.
            /// </summary>
            [JsonProperty] public float SecondsPerBlock = 2.2f;

            /// <summary>Each tool tier takes this fraction off the time.</summary>
            [JsonProperty] public float ToolTierSpeedBonus = 0.12f;

            /// <summary>Fastest a villager may ever work, as a fraction of the base time.</summary>
            [JsonProperty] public float MinWorkTimeFraction = 0.35f;

            /// <summary>
            /// Carry this much before heading for the storehouse. Lower means more
            /// walking and a village that looks busier; higher means fewer trips.
            /// </summary>
            [JsonProperty] public int HaulAtCarriedCount = 12;

            /// <summary>Give up on a job site after this long and pick another.</summary>
            [JsonProperty] public float GiveUpAfterSec = 120f;

            /// <summary>
            /// How many game days a plot that swept up empty is passed over for.
            ///
            /// Long enough that a worker does not walk straight back into the field they
            /// just gave up on, short enough that a woodlot growing back or a field
            /// ripening is picked up again without anyone intervening.
            /// </summary>
            [JsonProperty] public float PlotQuietDays = 1.5f;

            /// <summary>
            /// Move a field on to another crop when the nutrient this one eats falls
            /// below this, out of 100. The game's own N, P and K, read off the ground.
            /// </summary>
            [JsonProperty] public float RotateBelowNutrient = 20f;

            /// <summary>
            /// Whether a village digs wells in its fields. Off means fields are rain-fed,
            /// which in a dry climate means they mostly do not grow.
            /// </summary>
            [JsonProperty] public bool IrrigateFields = true;

            /// <summary>
            /// How far from a field's centre its wells go, in blocks.
            ///
            /// Three is not a taste. The game's moisture falls off as 1 - distance / 4
            /// using the larger of the two horizontal gaps, so four is already zero.
            /// Three at the corners of a thirteen-square field puts every single square
            /// within three of water. Raise it and the middle of the field dries out.
            /// </summary>
            [JsonProperty] public int FieldWellSpacing = 3;

            /// <summary>
            /// What a field's water becomes once the village is big enough:
            /// "channels", "grid" or "none".
            ///
            /// "channels" is two full-length channels at plus and minus
            /// FieldChannelSpacing from the centre. On a 13 by 13 field that is 26 tiles
            /// of water, about 15% of the field. Average floor moisture rises from 0.44
            /// to 0.52, but the field loses 22 more tiles than the four wells do, so
            /// total growth in dry weather falls by about 6%.
            ///
            /// "grid" is a three by three grid of wells at plus and minus
            /// FieldGridSpacing, nine tiles. With the four original wells still in place
            /// that puts every tile within two of water, average floor moisture 0.64, and
            /// total dry-weather growth about 14% above the four wells.
            ///
            /// Both figures come from the game's own formulas: moisture 1 - d/4 on the
            /// Chebyshev distance, and growth rate (moisture * 100/70 - 0.143) ^ 0.35,
            /// both in BlockEntitySoilNutrition.
            /// </summary>
            [JsonProperty] public string FieldIrrigationUpgrade = "channels";

            /// <summary>Village tier at which fields get the upgrade above.</summary>
            [JsonProperty] public int FieldIrrigationUpgradeFromTier = 3;

            /// <summary>How far from a field's centre line its two channels run.</summary>
            [JsonProperty] public int FieldChannelSpacing = 3;

            /// <summary>How far from a field's centre the outer wells of the grid go.</summary>
            [JsonProperty] public int FieldGridSpacing = 4;

            /// <summary>
            /// How long a field remembers that a crop died in it, in game years. While it
            /// remembers, that field sows the hardiest other crop it holds, and that crop
            /// only if nothing else is left. The length of a year comes from the calendar.
            /// </summary>
            [JsonProperty] public float DeadCropMemoryYears = 1f;

            /// <summary>How many kinds of seed a village is founded with.</summary>
            [JsonProperty] public int FoundingSeedKinds = 3;

            /// <summary>How many of each kind. Roughly a field's worth between them.</summary>
            [JsonProperty] public int FoundingSeedEach = 40;

            /// <summary>Most of any one seed a village will hold.</summary>
            [JsonProperty] public int SeedStockCap = 2000;

            /// <summary>Replant this fraction of what gets felled, when the village has seed.</summary>
            [JsonProperty] public float ReplantChance = 1f;

            /// <summary>
            /// Saplings a lumberjack keeps from each tree they fell, regardless of what
            /// the leaves happened to drop.
            ///
            /// Vanilla sapling drops are rare enough that a woodlot living off them thins
            /// out and never recovers, which makes the plot pointless. Two per tree means
            /// a woodlot slowly thickens, which is what a managed one should do. Set it to
            /// zero for vanilla drop rates only.
            /// </summary>
            [JsonProperty] public int SaplingsPerTree = 2;

            /// <summary>Most saplings a village keeps for planting empty woodlots (E4).</summary>
            [JsonProperty] public int SaplingStockMax = 24;

            /// <summary>
            /// The tier at which farmers start rotating crops against the ground's real
            /// nitrogen, phosphorus and potassium instead of sowing at random.
            ///
            /// Set it to 0 to have every village rotate from the day it is founded, or to
            /// something above 5 to turn rotation off entirely.
            /// </summary>
            [JsonProperty] public int RotateCropsFromTier = 2;

            /// <summary>Pause between finishing one block and starting the next, in seconds.</summary>
            [JsonProperty] public float BetweenBlocksSec = 0.6f;

            /// <summary>
            /// How deep the middle of a quarry pit is cut, in blocks.
            ///
            /// This is the only ground a quarry ever disturbs. The pit is stepped, one
            /// block shallower per ring outward, so a depth of 3 is a tidy 5x5 pit that
            /// terraces up to ground level and can be walked in and out of. A depth of N
            /// needs N rings of plot to step back up in, and a plot too narrow for the
            /// depth asked for quietly gets a shallower pit rather than a sheer wall.
            /// After it is
            /// cut the quarrier works the face and digs no further: a quarry is a place a
            /// village goes for stone, not a hole that keeps growing.
            /// </summary>
            [JsonProperty] public int QuarryDepthBlocks = 3;

            /// <summary>How much stone one turn at a quarry face gives, as a multiplier on the rock's own drop.</summary>
            [JsonProperty] public int QuarryStonePerTurn = 2;

            /// <summary>
            /// How deep under a clay pit the survey reads for clay, in blocks. Nothing is
            /// dug: the potter works the plot from the surface and this is only how far
            /// down it counts. Worldgen lays a clay disc 3.3 thick on average, varying by 1
            /// (1.22.7 worldgen/deposits/soil/clay.json), so 4 reads the whole of it.
            /// </summary>
            [JsonProperty] public int ClayPitSurveyDepthBlocks = 4;

            /// <summary>
            /// How much one turn at a clay pit gives, as a multiplier. A shift is one raw
            /// clay block's drop (avg 4.5 clay, 1.22.7 blocktypes/soil/clay.json) scaled by
            /// the surveyed clay share, so at 1 a pit that is half clay gives about 2.25 a
            /// shift. Not 2 like the quarry: clay is worth more to the ledger than stone.
            /// </summary>
            [JsonProperty] public int ClayPitPerTurn = 1;

            /// <summary>
            /// The least share of clay in a clay pit's walls worth working. Below it the
            /// pit is given up and the village looks for clay elsewhere. A judgement, not
            /// a measurement: under a quarter, a shift gives about one clay.
            /// </summary>
            [JsonProperty] public float ClayPitMinShare = 0.25f;

            /// <summary>
            /// The chance a shift at the clay workings turns up a little soil instead of
            /// clay: one block of whatever soil the clay sits in, for the earth pool. Small
            /// on purpose, since the clay pit is for clay. A judgement, not a measurement.
            /// </summary>
            [JsonProperty] public float ClayPitEarthChance = 0.1f;

            /// <summary>
            /// How deep a mine mouth is cut. Same stepped shape as a quarry, smaller.
            ///
            /// Everything below it is surveyed rather than dug, so this number is about
            /// what a mine looks like from the surface and nothing else.
            /// </summary>
            [JsonProperty] public int MineMouthDepth = 4;

            /// <summary>
            /// How far down a village can survey, by tier.
            ///
            /// Depth is what a mine is worth. Vintage Story puts copper and tin near the
            /// surface and iron a long way below, so how far a village can see is what it
            /// can hope to find, and a hamlet that could survey to bedrock on its founding
            /// day would have nothing left to grow into. Tiering up is a reason to look at
            /// the same ground again.
            /// </summary>
            [JsonProperty] public int[] MineDepthByVillageTier = { 12, 20, 32, 48, 64, 80 };

            /// <summary>The deepest a survey ever reads, whatever the tier says.</summary>
            [JsonProperty] public int MineFloorY = 16;

            /// <summary>
            /// How hard the survey's raw finding is scaled into an ore chance.
            ///
            /// Ore is sparse in real ground: one block in a hundred is a good seam by the
            /// game's standards, and a mine that produced ore one shift in a hundred would
            /// not be worth staffing. This turns the true share into a working rate while
            /// keeping rich ground and poor ground properly different from each other.
            /// </summary>
            [JsonProperty] public float SeamRichnessScale = 20f;

            /// <summary>
            /// The most ore any seam will ever give, as a share of shifts.
            ///
            /// A ceiling rather than a target. Without it a village that happens to sit on
            /// an enormous deposit turns into a metal tap, and every other trade stops
            /// mattering.
            /// </summary>
            [JsonProperty] public float MineOreChanceCap = 0.35f;

            /// <summary>
            /// The least ore a seam the survey actually found gives, as a share of shifts
            /// (E5's "nowhere is bricked"). Only for ground with some ore in it: a survey that
            /// found none still gives none, since the ore has to come from somewhere real.
            /// Authored, from the design's 8 to 12 percent.
            /// </summary>
            [JsonProperty] public float MineOreChanceFloor = 0.08f;

            /// <summary>The ore share of shifts for a surveyed seam: scaled, floored, capped.</summary>
            public float OreChance(float seamRichness)
            {
                if (!(seamRichness > 0)) return 0f;
                float cap = System.Math.Clamp(MineOreChanceCap, 0f, 1f);
                return System.Math.Clamp(seamRichness * SeamRichnessScale, System.Math.Min(System.Math.Max(0f, MineOreChanceFloor), cap), cap);
            }
        }

        public class BuildConfig
        {
            /// <summary>How many buildings one village may have going up at once.</summary>
            [JsonProperty] public int MaxSitesAtOnce = 1;

            /// <summary>Candidate spots to try before giving up on siting a building.</summary>
            [JsonProperty] public int SiteAttempts = 80;

            /// <summary>
            /// The most the ground may rise and fall across a footprint. Stricter than a
            /// field: a farm can be lumpy and a house cannot.
            /// </summary>
            [JsonProperty] public int FlatnessTolerance = 2;

            /// <summary>Keep buildings this far apart, and this far off any plot.</summary>
            [JsonProperty] public int SeparationBlocks = 2;

            /// <summary>
            /// Blocks a builder lays per trip to the site. Low on purpose: a building
            /// that goes up over in game days is the point of the whole phase, and one
            /// that appears in a puff is a schematic being pasted.
            /// </summary>
            [JsonProperty] public int BlocksPerVisit = 8;

            /// <summary>Seconds between one batch of blocks and the next.</summary>
            [JsonProperty] public float SecondsPerBatch = 3f;

            /// <summary>How close a builder stands to the site while working.</summary>
            [JsonProperty] public float WorkFromBlocks = 3.5f;

            /// <summary>
            /// How many in-game days a site may sit behind something that is not the
            /// village's before the village gives it up. Long enough for a player who
            /// dropped a torch in the way to notice the holdup and move it; short enough
            /// that one stray block does not hold the village's only build slot for good.
            /// </summary>
            [JsonProperty] public double ObstructedGiveUpDays = 2.0;

            /// <summary>
            /// How many in-game days a site may wait for the village to afford it before the
            /// village gives it up and chooses something it can pay for. Without a limit a
            /// village that wanted a building it could not afford waited for it forever, and
            /// held its only build slot the whole time. Counted from when the site was sited.
            /// </summary>
            [JsonProperty] public double WaitingGiveUpDays = 4.0;
        }

        public class LandClaimConfig
        {
            /// <summary>
            /// Whether a village may work inside land claimed by the player who founded it.
            ///
            /// On (the default): a claim the founder owns, or that grants the founder the
            /// access asked for (by name or through one of their groups), does not stop
            /// that village. Claiming the ground round your own village then protects it
            /// from other players without shutting the village out of it.
            ///
            /// Off: every claim stops every village, the founder's included.
            ///
            /// Every other claim always stops every village: it does not build, dig, fell,
            /// till, harvest, cull or forage inside it, sites nothing that overlaps it, and
            /// opens no door in it unless the claim lets everyone through. A village
            /// founded before 0.19.0 has no founder on record, so every claim stops it.
            /// </summary>
            [JsonProperty] public bool FounderClaimsOpen = true;
        }

        // --- loading ---------------------------------------------------------------

        private static FFConfig current = new FFConfig();

        /// <summary>The live config. Never null.</summary>
        public static FFConfig Current => current;

        /// <summary>
        /// Puts back any section the file set to null.
        ///
        /// Newtonsoft keeps the initialiser for a section the file leaves out, but
        /// "Village": null replaces it with null and deserialises without complaint, so the
        /// catch in Load never saw it and the first read of FFConfig.Current.Village threw
        /// outside it, taking out world load over one word in a text file.
        /// </summary>
        private void FillMissingSections(ICoreAPI api)
        {
            var fixedUp = new System.Collections.Generic.List<string>();

            if (Movement == null) { Movement = new MovementConfig(); fixedUp.Add(nameof(Movement)); }
            if (Chatter == null) { Chatter = new ChatterConfig(); fixedUp.Add(nameof(Chatter)); }
            if (Villager == null) { Villager = new VillagerConfig(); fixedUp.Add(nameof(Villager)); }
            if (Village == null) { Village = new VillageConfig(); fixedUp.Add(nameof(Village)); }
            if (Schedule == null) { Schedule = new ScheduleConfig(); fixedUp.Add(nameof(Schedule)); }
            if (Performance == null) { Performance = new PerformanceConfig(); fixedUp.Add(nameof(Performance)); }
            if (Plots == null) { Plots = new PlotConfig(); fixedUp.Add(nameof(Plots)); }
            if (Work == null) { Work = new WorkConfig(); fixedUp.Add(nameof(Work)); }
            if (Build == null) { Build = new BuildConfig(); fixedUp.Add(nameof(Build)); }
            if (LandClaims == null) { LandClaims = new LandClaimConfig(); fixedUp.Add(nameof(LandClaims)); }
            if (Population == null) { Population = new PopulationConfig(); fixedUp.Add(nameof(Population)); }
            if (Districts == null) { Districts = new DistrictConfig(); fixedUp.Add(nameof(Districts)); }
            if (Tiers == null) { Tiers = new TierConfig(); fixedUp.Add(nameof(Tiers)); }
            if (Logging == null) { Logging = new LoggingConfig(); fixedUp.Add(nameof(Logging)); }
            if (Streets == null) { Streets = new StreetConfig(); fixedUp.Add(nameof(Streets)); }
            if (!float.IsFinite(Streets.StreetPull)) Streets.StreetPull = 8f;
            if (Churn == null) { Churn = new ChurnConfig(); fixedUp.Add(nameof(Churn)); }
            if (Formations == null) { Formations = new FormationConfig(); fixedUp.Add(nameof(Formations)); }
            if (Spawns == null) { Spawns = new SpawnConfig(); fixedUp.Add(nameof(Spawns)); }
            if (Annex == null) { Annex = new AnnexConfig(); fixedUp.Add(nameof(Annex)); }
            if (Wounds == null) { Wounds = new WoundConfig(); fixedUp.Add(nameof(Wounds)); }
            if (Warmth == null) { Warmth = new WarmthConfig(); fixedUp.Add(nameof(Warmth)); }
            if (Worldgen == null) { Worldgen = new WorldgenConfig(); fixedUp.Add(nameof(Worldgen)); }
            if (Lights == null) { Lights = new LightConfig(); fixedUp.Add(nameof(Lights)); }
            if (Guards == null) { Guards = new GuardConfig(); fixedUp.Add(nameof(Guards)); }
            if (Caravans == null) { Caravans = new CaravanConfig(); fixedUp.Add(nameof(Caravans)); }
            Caravans.Normalise();
            if (Stall == null) { Stall = new StallConfig(); fixedUp.Add(nameof(Stall)); }
            Stall.Normalise();
            if (Courier == null) { Courier = new CourierConfig(); fixedUp.Add(nameof(Courier)); }
            if (Clothes == null) { Clothes = new ClothesConfig(); fixedUp.Add(nameof(Clothes)); }
            if (Preserving == null) { Preserving = new PreservingConfig(); fixedUp.Add(nameof(Preserving)); }
            if (Winter == null) { Winter = new WinterConfig(); fixedUp.Add(nameof(Winter)); }
            Winter.Normalise();
            Preserving.Normalise();
            Clothes.Normalise();
            Courier.Normalise();
            Guards.WatchIntervalSec = System.Math.Clamp(Guards.WatchIntervalSec, 0.5f, 60f);
            Guards.WatchRangeBlocks = System.Math.Clamp(Guards.WatchRangeBlocks, 4f, 64f);
            if (string.IsNullOrWhiteSpace(Guards.ArmourConstruction)) Guards.ArmourConstruction = "chain";
            Guards.ArmourConstruction = Guards.ArmourConstruction.Trim().ToLowerInvariant();
            Guards.ArmourStoreCap = System.Math.Clamp(Guards.ArmourStoreCap, 0, 60);
            Guards.ArmourPiecesPerDay = System.Math.Clamp(Guards.ArmourPiecesPerDay, 0, 20);
            Lights.Spacing = System.Math.Clamp(Lights.Spacing, 2, 64);
            Lights.MaxLights = System.Math.Clamp(Lights.MaxLights, 0, 500);
            Lights.PlannedPerDay = System.Math.Clamp(Lights.PlannedPerDay, 0, 100);
            Lights.FirewoodPerLoad = System.Math.Clamp(Lights.FirewoodPerLoad, 1, 64);
            if (!float.IsFinite(Villager.SmithSecPerTool) || Villager.SmithSecPerTool < 1f) Villager.SmithSecPerTool = 45f;
            Lights.HearthWoodPerDay = System.Math.Clamp(Lights.HearthWoodPerDay, 0, 10000);
            if (!float.IsFinite(Lights.HearthsBelowC)) Lights.HearthsBelowC = 10f;
            Worldgen.CellBlocks = System.Math.Clamp(Worldgen.CellBlocks, 128, 8192);
            Worldgen.ChancePerCell = float.IsFinite(Worldgen.ChancePerCell) ? System.Math.Clamp(Worldgen.ChancePerCell, 0f, 1f) : 0.35f;
            Worldgen.MinPlayerBlocks = System.Math.Clamp(Worldgen.MinPlayerBlocks, 0, 2000);
            Worldgen.BeyondViewBlocks = System.Math.Clamp(Worldgen.BeyondViewBlocks, 0, 1000);
            Worldgen.MaxBeyondViewBlocks = System.Math.Clamp(Worldgen.MaxBeyondViewBlocks, 64, 4000);
            Worldgen.MaxRise = System.Math.Clamp(Worldgen.MaxRise, 0, 32);
            Worldgen.FoundingParty ??= System.Array.Empty<string>();
            if (!float.IsFinite(Warmth.IntervalSec) || Warmth.IntervalSec < 1f) Warmth.IntervalSec = 10f;
            Warmth.PaceCut = float.IsFinite(Warmth.PaceCut) ? System.Math.Clamp(Warmth.PaceCut, 0f, 0.9f) : 0.5f;
            if (!float.IsFinite(Warmth.FrozenDayHours) || Warmth.FrozenDayHours < 0.1f) Warmth.FrozenDayHours = 3f;
            Warmth.DaysBeforeLeaving = System.Math.Max(1, Warmth.DaysBeforeLeaving);
            Wounds.WoundBelow = float.IsFinite(Wounds.WoundBelow) ? System.Math.Clamp(Wounds.WoundBelow, 0f, 1f) : 0.5f;
            if (!float.IsFinite(Wounds.DaysToHeal) || Wounds.DaysToHeal < 0.1f) Wounds.DaysToHeal = 6f;
            if (!float.IsFinite(Wounds.SaveEveryDays) || Wounds.SaveEveryDays < 0.1f) Wounds.SaveEveryDays = 3f;
            if (!float.IsFinite(Wounds.TendedRate) || Wounds.TendedRate < 1f) Wounds.TendedRate = 3f;
            Wounds.PaceCut = float.IsFinite(Wounds.PaceCut) ? System.Math.Clamp(Wounds.PaceCut, 0f, 0.9f) : 0.6f;
            Wounds.SavedWithHealer = float.IsFinite(Wounds.SavedWithHealer) ? System.Math.Clamp(Wounds.SavedWithHealer, 0f, 1f) : 0.6f;
            Wounds.SavedWithInfirmary = float.IsFinite(Wounds.SavedWithInfirmary) ? System.Math.Clamp(Wounds.SavedWithInfirmary, 0f, 1f) : 0.8f;
            Wounds.InfirmaryRate = float.IsFinite(Wounds.InfirmaryRate) ? System.Math.Clamp(Wounds.InfirmaryRate, 1f, 20f) : 2f;
            Wounds.HerbalistFromAdults = System.Math.Clamp(Wounds.HerbalistFromAdults, 1, 1000);
            Wounds.ConvalesceAbove = float.IsFinite(Wounds.ConvalesceAbove) ? System.Math.Clamp(Wounds.ConvalesceAbove, 0.05f, 1f) : 0.4f;
            Wounds.SavedWithout = float.IsFinite(Wounds.SavedWithout) ? System.Math.Clamp(Wounds.SavedWithout, 0f, 1f) : 0f;
            Wounds.HealerReach = System.Math.Clamp(Wounds.HealerReach, 0, 256);
            Wounds.FleeAbove = float.IsFinite(Wounds.FleeAbove) ? System.Math.Clamp(Wounds.FleeAbove, 0f, 1.01f) : 0.5f;
            Spawns.BuildingMargin = System.Math.Clamp(Spawns.BuildingMargin, 0, 16);
            Spawns.StreetReach = System.Math.Clamp(Spawns.StreetReach, 0, 8);
            Spawns.SquareReach = System.Math.Clamp(Spawns.SquareReach, 0, 32);
            if (!float.IsFinite(Formations.JoinBonus)) Formations.JoinBonus = 20f;
            if (!float.IsFinite(Formations.HoldDays) || Formations.HoldDays < 1f) Formations.HoldDays = 20f;
            if (!float.IsFinite(Churn.DaysBetween) || Churn.DaysBetween < 0) Churn.DaysBetween = 2f;
            if (!float.IsFinite(Churn.InnerShare)) Churn.InnerShare = 0.5f;
            if (!float.IsFinite(Churn.ReserveDays) || Churn.ReserveDays < 1) Churn.ReserveDays = 7f;
            if (Streets.MaxQueued < 0) Streets.MaxQueued = 0;
            if (Streets.FaceStreetWithin < 0) Streets.FaceStreetWithin = 0;
            if (Streets.ColumnsPerVisit < 1) Streets.ColumnsPerVisit = 1;
            if (!float.IsFinite(Streets.SecondsPerColumn) || Streets.SecondsPerColumn < 0.5f) Streets.SecondsPerColumn = 4f;
            Logging.Levels ??= new Dictionary<string, string>();
            if (!float.IsFinite(Logging.RepeatWindowSeconds) || Logging.RepeatWindowSeconds < 0) Logging.RepeatWindowSeconds = 60f;
            if (!float.IsFinite(Logging.StuckSeconds) || Logging.StuckSeconds < 10) Logging.StuckSeconds = 120f;
            if (Logging.MaxFileMB < 1) Logging.MaxFileMB = 50;
            if (Logging.DayLogLines < 20) Logging.DayLogLines = 300;
            if (Logging.DayLogLines > 5000) Logging.DayLogLines = 5000;
            if (Logging.HeartbeatSeconds < 0) Logging.HeartbeatSeconds = 0;
            if (Logging.LoopRuns < 0) Logging.LoopRuns = 0;
            if (!float.IsFinite(Logging.LoopShortSeconds) || Logging.LoopShortSeconds < 0.5f) Logging.LoopShortSeconds = 2f;
            if (!float.IsFinite(Logging.LoopWindowSeconds) || Logging.LoopWindowSeconds < 30) Logging.LoopWindowSeconds = 600f;
            if (Logging.HeartbeatSeconds > 86400) Logging.HeartbeatSeconds = 86400;
            if (Logging.MaxFileMB > 2000) Logging.MaxFileMB = 2000;
            Tiers.Gates ??= new List<TierGate>();
            Tiers.Gates.RemoveAll(g => g == null);
            var shippedGates = new TierConfig().Gates;
            foreach (TierGate g in Tiers.Gates)
            {
                g.RequiredNeeds ??= System.Array.Empty<string>();
                g.RequiredBuildings ??= System.Array.Empty<string>();
                g.RequiredWorkshops ??= shippedGates.Find(s => s.Tier == g.Tier)?.RequiredWorkshops ?? System.Array.Empty<string>();
            }
            if (!float.IsFinite(Tiers.BuildingStandard)) Tiers.BuildingStandard = 0.7f;
            if (!float.IsFinite(Tiers.WarmBedsShare)) Tiers.WarmBedsShare = 0.7f;
            if (!float.IsFinite(Tiers.MinFoodFlow)) Tiers.MinFoodFlow = 0f;

            // NaN passes Math.Max and Math.Clamp untouched, and a NaN score never loses a
            // comparison, so the last candidate searched would win every siting.
            if (!float.IsFinite(Districts.BuildingPull)) Districts.BuildingPull = 1f;
            if (!float.IsFinite(Districts.PlotPull)) Districts.PlotPull = 0.03f;
            if (!float.IsFinite(Districts.HouseElsewhereChance)) Districts.HouseElsewhereChance = 0.15f;

            // An explicit null keeps no initialiser (Newtonsoft), and every reader walks it.
            Population.Labour ??= new System.Collections.Generic.List<TradeShare>();
            Population.Labour.RemoveAll(t => t == null);

            // A config written by an older version has no row for a trade added since, and
            // the table is replaced whole, so the trade would never be wanted. Add the
            // default row for any trade the file does not mention; rows it does have are
            // kept as written.
            var defaults = new PopulationConfig().Labour;
            var addedTrades = new System.Collections.Generic.List<string>();
            for (int di = 0; di < defaults.Count; di++)
            {
                TradeShare d = defaults[di];
                TradeShare have = Population.Labour.Find(t => string.Equals(t.Trade, d.Trade, System.StringComparison.OrdinalIgnoreCase));
                if (have == null)
                {
                    // At the default's place in the table, since order is priority.
                    Population.Labour.Insert(System.Math.Min(di, Population.Labour.Count), d);
                    addedTrades.Add(d.Trade);
                }
                else
                {
                    if (have.MaxTier == null) have.MaxTier = d.MaxTier;
                    if (have.MaxCountByTier == null) have.MaxCountByTier = d.MaxCountByTier;
                    if (have.FromAdults == null) have.FromAdults = d.FromAdults;
                }
            }
            foreach (TradeShare t in Population.Labour)
                if (t.MaxTier != null && t.MaxTier < t.MinTier) t.MaxTier = t.MinTier;
            if (addedTrades.Count > 0)
                api.Logger.Notification("[F&F] Added trade rows new in this version to Population.Labour: {0}. Delete them again by setting their share and min to 0.",
                    string.Join(", ", addedTrades));

            // Zero or less abandons a site on the first blocked tick, so a dropped torch
            // cancels every build. NaN fails every comparison, so a site would never give up
            // and would hold the village's only build slot for good.
            double giveUp = Build.ObstructedGiveUpDays;
            if (double.IsNaN(giveUp) || double.IsInfinity(giveUp) || giveUp < 0.1)
            {
                api.Logger.Warning("[F&F] Build.ObstructedGiveUpDays {0} is not usable. Using 0.1 days at the least.", giveUp);
                Build.ObstructedGiveUpDays = double.IsNaN(giveUp) || double.IsPositiveInfinity(giveUp) ? 2.0 : 0.1;
            }

            // The same guard for the same reasons: zero abandons every site the day it is
            // sited, before anyone could have paid for it, and NaN never gives up at all.
            double wait = Build.WaitingGiveUpDays;
            if (double.IsNaN(wait) || double.IsInfinity(wait) || wait < 0.1)
            {
                api.Logger.Warning("[F&F] Build.WaitingGiveUpDays {0} is not usable. Using 0.1 days at the least.", wait);
                Build.WaitingGiveUpDays = double.IsNaN(wait) || double.IsPositiveInfinity(wait) ? 4.0 : 0.1;
            }

            if (fixedUp.Count > 0)
            {
                api.Logger.Warning("[F&F] Config section(s) {0} were null in ModConfig/{1}. Using the defaults for them.",
                    string.Join(", ", fixedUp), FileName);
            }
        }

        public static void Load(ICoreAPI api)
        {
            try
            {
                FFConfig loaded = api.LoadModConfig<FFConfig>(FileName);
                if (loaded == null)
                {
                    // First run: write the defaults out so there is something to edit.
                    current = new FFConfig();
                    api.StoreModConfig(current, FileName);
                    api.Logger.Notification("[F&F] Wrote default config to ModConfig/{0}", FileName);
                }
                else
                {
                    loaded.FillMissingSections(api);
                    current = loaded;
                    // Rewrite it so any newly-added settings appear with their defaults
                    // rather than silently missing from an older file.
                    api.StoreModConfig(current, FileName);
                    api.Logger.Notification("[F&F] Loaded config from ModConfig/{0}", FileName);
                }
            }
            catch (System.Exception e)
            {
                current = new FFConfig();
                api.Logger.Error("[F&F] Config failed to load ({0}). Using defaults.", e.Message);
            }

            DevStats.TimingOn = current.Performance?.MeasureTiming ?? true;
        }
    }
}

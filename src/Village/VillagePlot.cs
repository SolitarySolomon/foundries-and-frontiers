using System.Collections.Generic;
using Newtonsoft.Json;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// What a piece of ground has been set aside for.
    ///
    /// Values are permanent. They go into save data, so a value may be appended but
    /// never reordered or reused.
    /// </summary>
    public enum EnumPlotKind
    {
        /// <summary>Trees, felled and replanted. The lumberjack's ground.</summary>
        Woodlot = 0,

        /// <summary>Farmland. Carries a soil grade, which is the thing that improves.</summary>
        Field = 1,

        /// <summary>Fenced grazing. Troughs, animals, culling.</summary>
        Pasture = 2,

        /// <summary>Exposed rock, worked at the surface.</summary>
        Quarry = 3,

        /// <summary>Clay, dug from a bank or a shallow.</summary>
        ClayPit = 4,

        /// <summary>The mouth of a shaft. Everything below it is out of the claim's reach.</summary>
        MineHead = 5,

        /// <summary>Ground being cut level, whose spoil is the village's building material.</summary>
        Terrace = 6
    }

    public enum EnumPlotState
    {
        /// <summary>Chosen but not yet prepared. Nothing has been done to the ground.</summary>
        Planned = 0,

        /// <summary>Being worked.</summary>
        Active = 1,

        /// <summary>
        /// Worked out. A quarry with no rock left in it, a woodlot that has been cut
        /// faster than it grew. Kept rather than deleted, because a village that keeps
        /// siting new plots on ground it has already stripped is a village with no memory.
        /// </summary>
        Exhausted = 2,

        /// <summary>Given up on. Nobody works it and it will not be reassigned.</summary>
        Abandoned = 3
    }

    /// <summary>
    /// A rectangle of ground the village has claimed for a purpose.
    ///
    /// This is deliberately not a block, a block entity, or a set of marker posts. It is
    /// a record on the village, for the same reason facilities are: the ground itself is
    /// ordinary world, and a plot is the village's opinion about it. That means a plot
    /// survives a player rearranging the terrain inside it, and it means siting a plot
    /// costs nothing but a decision.
    ///
    /// Bounds are stored as flat ints rather than a Cuboidi so the save format has no
    /// opinion about which engine type we happened to be using at the time. Y is the
    /// ground level the plot was sited at; work happens near it, not at a fixed height,
    /// because ground is not flat and pretending otherwise is how a farmer ends up tilling
    /// the air.
    /// </summary>
    public class VillagePlot
    {
        /// <summary>Unique within its village, never reused.</summary>
        [JsonProperty] public int Id;

        [JsonProperty] public EnumPlotKind Kind;

        [JsonProperty] public EnumPlotState State = EnumPlotState.Planned;

        [JsonProperty] public int MinX;
        [JsonProperty] public int MinZ;
        [JsonProperty] public int MaxX;
        [JsonProperty] public int MaxZ;

        /// <summary>Ground level when the plot was sited. A reference, not a ceiling.</summary>
        [JsonProperty] public int Y;

        /// <summary>
        /// On a terrace dug as an earth pit: the ground level it was cut from, one above
        /// <see cref="Y"/>. Zero for an ordinary terrace. See VillageRegistry.EarthPits.
        /// </summary>
        [JsonProperty] public int EarthPitGroundY;

        [JsonIgnore] public bool IsEarthPit => EarthPitGroundY != 0;

        /// <summary>
        /// For a field, which grade of soil is laid down: the tier of the earth form the
        /// village used. For everything else, how far the plot has been developed.
        /// Either way it is what makes a plot get better rather than just get used.
        /// </summary>
        [JsonProperty] public int Tier;

        /// <summary>
        /// Everyone assigned here. A list rather than a single owner because a field big
        /// enough to feed a town is not a one person job, and because the alternative is
        /// siting six overlapping fields to employ six farmers.
        /// </summary>
        [JsonProperty] public List<long> WorkerIds = new List<long>();

        /// <summary>
        /// How many people this plot has room for. Stored rather than derived so raising
        /// it later is a decision the village makes, not a silent rule change that
        /// reshuffles every existing plot on load.
        /// </summary>
        [JsonProperty] public int WorkerCap = 1;

        /// <summary>
        /// What the ground under a mine head was found to hold, as a share of the rock
        /// around it. Negative means nobody has looked yet.
        ///
        /// This is a survey, not a store. Nothing is taken out of the seam when it is
        /// read and the ore blocks stay in the world for whoever wants to mine them. What
        /// the village gets out of it is the knowledge, and the knowledge is what sets
        /// how often a shift at the face turns up ore rather than rubble.
        /// </summary>
        [JsonProperty] public float SeamRichness = -1f;

        /// <summary>The block code of whatever ore the seam mostly holds, if any.</summary>
        [JsonProperty] public string SeamOre;

        /// <summary>
        /// How much of a quarry's own pit turned out to be soil and gravel rather than
        /// rock, as a share. Negative means nobody has looked yet.
        ///
        /// The same idea as the mine's seam and for the same reason: what a working gives
        /// should come from what is actually in it. A quarry cut into a bare rock face is
        /// nearly all stone; one cut through a metre of topsoil gives earth alongside it,
        /// which is worth having, because earth is what cob is made of.
        /// </summary>
        [JsonProperty] public float EarthShare = -1f;

        /// <summary>
        /// How much of a clay pit's own walls turned out to be raw clay, as a share of the
        /// diggable ground in them. Negative means nobody has looked yet.
        ///
        /// Same survey as the quarry's overburden, read off the ground beside the pit, and
        /// for the same reason: a shift at the face gives what the pit is actually cut
        /// through, clay at this share and the soil around it the rest of the time.
        /// </summary>
        [JsonProperty] public float ClayShare = -1f;

        /// <summary>The raw clay block the pit's walls mostly hold, sampled for its drop.</summary>
        [JsonProperty] public string ClayBlock;

        /// <summary>The block code of whatever the overburden mostly is, if any.</summary>
        [JsonProperty] public string OverburdenBlock;

        /// <summary>
        /// The village tier the survey was done at. A village that has learned to dig
        /// deeper gets to look again, and may find better ground under the same plot.
        /// </summary>
        [JsonProperty] public int SeamTier = -1;

        [JsonProperty] public double CreatedTotalDays;

        /// <summary>Last day anyone actually did anything here. Drives the exhausted check.</summary>
        [JsonProperty] public double LastWorkedTotalDays;

        /// <summary>
        /// How much has been taken out of here, in pool value. A quarry that has given up
        /// four hundred stone has earned its keep even if it is empty now, and this is
        /// what makes that visible instead of guessed at.
        /// </summary>
        [JsonProperty] public float LifetimeYield;

        // --- derived ---------------------------------------------------------------

        [JsonIgnore] public int Width => MaxX - MinX + 1;
        [JsonIgnore] public int Length => MaxZ - MinZ + 1;
        [JsonIgnore] public int Area => Width * Length;

        [JsonIgnore] public int CentreX => (MinX + MaxX) / 2;
        [JsonIgnore] public int CentreZ => (MinZ + MaxZ) / 2;

        [JsonIgnore] public BlockPos Centre => new BlockPos(CentreX, Y, CentreZ, 0);

        /// <summary>
        /// The one crop this field grows, as a seed code, or null before it has been
        /// decided.
        ///
        /// A field is one crop. Picking per square meant every field came up a patchwork
        /// of six different plants, which looks like a garden centre rather than
        /// agriculture, and made the whole field ripen at six different times so a
        /// farmer never had a run of work in one place.
        ///
        /// It is not forever. It is re-chosen when the ground this crop feeds on runs
        /// low, which is the game's own nutrient system deciding a rotation rather than
        /// a timer.
        /// </summary>
        [JsonProperty] public string CropCode;

        /// <summary>
        /// Whether this field has had its wells dug. Its own flag rather than looking for
        /// water, because a field whose wells a player filled in should not silently have
        /// them dug again every day.
        /// </summary>
        [JsonProperty] public bool Irrigated;

        /// <summary>
        /// Whether this field has had its higher-tier water, the channels or the well
        /// grid, put in. Separate from Irrigated, which is the founding four wells, and
        /// set only once every column of the layout has been seen.
        /// </summary>
        [JsonProperty] public bool IrrigationUpgraded;

        /// <summary>
        /// Crops that died in this field, by seed code, and the game day each last died.
        /// A field remembers this for a while and sows something else while it has
        /// anything else, rather than a crop that has just proved the weather kills it.
        /// </summary>
        [JsonProperty] public Dictionary<string, double> CropDeaths = new Dictionary<string, double>();

        /// <summary>
        /// When this field began its current run of each crop, by seed code, in game
        /// days. Set by the first sowing of a crop with no entry, and removed when a death
        /// of that crop is recorded, so the next sowing starts a new run.
        ///
        /// It is what lets a recorded death be checked against the game's own rule. The
        /// engine kills a crop only after more than 48 net hours outside its temperature
        /// band, so a crop that "died" sooner than that after the field first sowed it
        /// was not killed by the weather, whatever the dead crop block says. See
        /// VillageRegistry.RecordCropDeath for the one way that happened.
        /// </summary>
        [JsonProperty] public Dictionary<string, double> CropSownSince = new Dictionary<string, double>();

        /// <summary>
        /// The crop whose run CropSownSince was last stamped for. Compared against on each
        /// successful sowing, so a switch is noticed even when the first sowing of the new
        /// crop failed after CropCode had already been written.
        /// </summary>
        [JsonProperty] public string CropRunCode;
        /// <summary>
        /// Game day after which this plot is worth looking at again, or negative if it
        /// never went quiet.
        ///
        /// A worker who sweeps a whole plot and finds nothing to do gives it up, which is
        /// right: the day clock only retires a plot with nobody on it. What was wrong was
        /// that the claim then handed the same plot straight back, because the claim picks
        /// the plot of that kind with the fewest workers and the one just released had the
        /// fewest. That is a villager standing in an empty field, striking out, giving it
        /// up, re-claiming it and doing it again, forever, producing nothing and filling
        /// the log. A quiet stamp is what breaks the ring.
        ///
        /// Quiet is not abandoned. Crops grow back and trees grow up, so this expires.
        /// </summary>
        [JsonProperty] public double QuietUntilTotalDays = -1;

        /// <summary>Whether a worker should still be steered away from here.</summary>
        public bool IsQuiet(double totalDays) => QuietUntilTotalDays > totalDays;

        [JsonIgnore] public bool IsWorkable => State == EnumPlotState.Planned || State == EnumPlotState.Active;

        [JsonIgnore] public bool HasRoom => IsWorkable && WorkerIds.Count < WorkerCap;

        public bool Contains(int x, int z) => x >= MinX && x <= MaxX && z >= MinZ && z <= MaxZ;

        public bool Contains(BlockPos pos) => pos != null && Contains(pos.X, pos.Z);

        /// <summary>
        /// Whether two plots share any ground. Checked with a margin, because plots that
        /// merely touch still fight: a lumberjack felling on the boundary drops a tree
        /// into the next field over.
        /// </summary>
        public bool OverlapsWithMargin(VillagePlot other, int margin)
        {
            if (other == null) return false;
            return MinX - margin <= other.MaxX && MaxX + margin >= other.MinX
                && MinZ - margin <= other.MaxZ && MaxZ + margin >= other.MinZ;
        }

        public bool OverlapsWithMargin(int minX, int minZ, int maxX, int maxZ, int margin)
        {
            return MinX - margin <= maxX && MaxX + margin >= minX
                && MinZ - margin <= maxZ && MaxZ + margin >= minZ;
        }

        /// <summary>Every ground column in the plot, for a job that wants to walk it.</summary>
        public IEnumerable<BlockPos> Columns()
        {
            for (int x = MinX; x <= MaxX; x++)
            {
                for (int z = MinZ; z <= MaxZ; z++)
                {
                    yield return new BlockPos(x, Y, z, 0);
                }
            }
        }

        public override string ToString()
            => "#" + Id + " " + Kind.ToString().ToLowerInvariant()
             + " " + Width + "x" + Length + " at " + Centre
             + ", t" + Tier + ", " + State.ToString().ToLowerInvariant()
             + ", " + WorkerIds.Count + "/" + WorkerCap + " working"
             + (SeamRichness >= 0 ? ", " + SeamGrade + " seam" : "")
             + (EarthShare >= 0 ? ", " + (EarthShare * 100f).ToString("0") + "% earth" : "")
             + (ClayShare >= 0 ? ", " + (ClayShare * 100f).ToString("0") + "% clay" : "");

        /// <summary>The survey in one word, which is what anybody actually wants to know.</summary>
        [JsonIgnore] public string SeamGrade
        {
            get
            {
                if (SeamRichness < 0) return "unsurveyed";
                if (SeamRichness <= 0) return "barren";
                if (SeamRichness < 0.004f) return "poor";
                if (SeamRichness < 0.010f) return "fair";
                if (SeamRichness < 0.020f) return "good";
                return "rich";
            }
        }
    }
}

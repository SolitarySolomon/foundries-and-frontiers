using System.Collections.Generic;
using Newtonsoft.Json;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    public enum EnumBuildState
    {
        /// <summary>Chosen, sited, and waiting on materials.</summary>
        Waiting = 0,

        /// <summary>Paid for and going up.</summary>
        Building = 1,

        /// <summary>Standing.</summary>
        Done = 2,

        /// <summary>Given up on. Whatever was placed stays where it is.</summary>
        Abandoned = 3,

        /// <summary>
        /// Being replaced by a better building on the same ground, or already replaced. Set
        /// when the replacement is paid for, so from then on it no longer counts as built;
        /// <see cref="VillageBuildSite.Demolished"/> says whether its blocks are down yet.
        /// </summary>
        Replaced = 4
    }

    /// <summary>
    /// A building the village has decided on, and how far along it is.
    ///
    /// Progress is a block count rather than a percentage, because the thing that
    /// actually happens is that a builder places blocks one at a time and the count is
    /// where they got to. A percentage would be a number derived from that and then
    /// trusted instead of it, which is the shape of most of the bugs this project has
    /// had.
    ///
    /// Materials are paid for **up front, once**, when the site moves out of Waiting.
    /// That is deliberate. Paying per block would mean a village that runs dry halfway
    /// leaves a half built shell it can never finish and can never recover the stone
    /// from, and the design's rule is that a stalled build stalls before it starts.
    /// </summary>
    public class VillageBuildSite
    {
        [JsonProperty] public int Id;

        /// <summary>Schematic code, which is the key into the catalogue.</summary>
        [JsonProperty] public string PlanCode = "";

        [JsonProperty] public EnumBuildState State = EnumBuildState.Waiting;

        /// <summary>North west bottom corner, where the schematic is placed from.</summary>
        [JsonProperty] public int X;
        [JsonProperty] public int Y;
        [JsonProperty] public int Z;

        /// <summary>How many blocks of the schematic have been placed.</summary>
        [JsonProperty] public int Placed;

        /// <summary>How many there are to place. Copied from the plan when the site is made.</summary>
        [JsonProperty] public int Total;

        /// <summary>
        /// How long the plan's layout was when this site was created.
        ///
        /// Placed is an index into a list that is rebuilt from the world's block registry
        /// every startup, so its length can change under a saved site: install another
        /// mod, or re-export the schematic, and the cursor is pointing at something else.
        /// Recording the length is what lets that be noticed rather than quietly marking a
        /// third built house finished.
        /// </summary>
        [JsonProperty] public int LayoutCount;

        /// <summary>
        /// Which way this building faces, in degrees clockwise from the schematic's own
        /// orientation: 0, 90, 180 or 270.
        ///
        /// Schematics are all built and exported facing north, and for a long time that
        /// was also how they were placed, which gave every village a street of houses all
        /// staring the same way regardless of what they stood next to. The rotation is
        /// chosen when the site is sited, from where the building sits relative to the
        /// square, and stored here so a half built house does not turn round on reload.
        /// </summary>
        [JsonProperty] public int Rotation;

        /// <summary>
        /// The footprint as sited, already turned: width along X and depth along Z. Zero
        /// on a site made before this was recorded.
        ///
        /// Kept on the site because the plan can vanish, and a site whose plan has gone
        /// used to collapse to a single block when anything asked how much ground it
        /// covered. A ruin then stopped reserving its ground and the next house was sited
        /// straight through it.
        /// </summary>
        [JsonProperty] public int SizeX;
        [JsonProperty] public int SizeZ;

        /// <summary>Whether the materials have been taken out of the ledger yet.</summary>
        [JsonProperty] public bool Paid;

        /// <summary>
        /// What was actually taken out of the ledger, per resource, when the site was paid
        /// for. Null on a site paid before this was recorded.
        ///
        /// A refund has to come from here and not from the plan. The one time a site is
        /// abandoned for want of a plan is when its schematic has gone, and then there is
        /// no plan to read a cost from; and a re-exported schematic has a different cost
        /// from the one the village paid.
        /// </summary>
        [JsonProperty] public float[] PaidCost;

        /// <summary>
        /// Whether the standing growth inside the footprint has been cut back yet.
        ///
        /// Persisted rather than recomputed, because "is there anything in the way" stops
        /// being true the moment the walls start going up, so a reload would otherwise
        /// decide the site had never been cleared and sweep the half built house.
        /// </summary>
        [JsonProperty] public bool Cleared;

        /// <summary>
        /// Whether the ground inside the footprint has been levelled to the floor and the
        /// gaps under the floor filled. Set only once a pass finds nothing left to cut or
        /// fill and nothing it could not see. A site that already had blocks down when this
        /// was added counts as levelled, for the same reason it counts as cleared.
        /// </summary>
        [JsonProperty] public bool Terraced;

        /// <summary>
        /// What was set aside at payment for the fill under the floor, per resource, and
        /// not yet used. Counted from the hollows actually under the footprint when the site
        /// was paid for, so a village that could only just afford the house does not pay,
        /// cut its pad, stall on the fill and give up, over and over. Fill draws on this
        /// first. What is left is handed back when the site finishes or is given up. Null on
        /// a site with nothing set aside.
        /// </summary>
        [JsonProperty] public float[] FillReserve;

        [JsonProperty] public double StartedTotalDays;

        /// <summary>
        /// When the next block's position was first found taken by something that is not
        /// the village's, or -1 when nothing is in the way. Persisted so that a restart
        /// does not reset the clock on a site that can never finish.
        /// </summary>
        [JsonProperty] public double BlockedSinceTotalDays = -1;

        /// <summary>
        /// How far the first attempt had got, when this site was started again from block
        /// zero because its layout changed, or 0 if it never was. While the cursor is short
        /// of this, placement may write over blocks of its own plan, since those are its own
        /// walls; past it, a matching block is a player's made of the same planks. A refund
        /// counts the larger of this and the cursor, so it never pays for standing walls.
        /// Replaced a flag that, once set, never cleared.
        /// </summary>
        [JsonProperty] public int PlacedBeforeRestart;

        /// <summary>Still inside the stretch the first attempt had already built.</summary>
        [JsonIgnore] public bool Restarted => Placed < PlacedBeforeRestart;

        /// <summary>When it was given up, in total days, or -1 if it never was.</summary>
        [JsonProperty] public double AbandonedTotalDays = -1;

        /// <summary>
        /// Given up because the village could not afford it in time. The next choice then
        /// puts what the village can pay for first, so it does not site the same thing and
        /// wait on it all over again.
        /// </summary>
        [JsonProperty] public bool GaveUpWaiting;

        /// <summary>
        /// The finished building this one replaces on the same ground, when it is an
        /// upgrade, or 0. Its blocks are taken down before this one's go up.
        /// </summary>
        [JsonProperty] public int ReplacesSiteId;

        /// <summary>The site that replaced this one, or 0.</summary>
        [JsonProperty] public int ReplacedBySiteId;

        /// <summary>
        /// The district this was sited for, as an EnumDistrict, or -1 for a site from
        /// before districts (read from its plan instead). A farmstead is a house sited for
        /// the farming district, which is what keeps it from anchoring the houses.
        /// </summary>
        [JsonProperty] public int District = -1;

        /// <summary>
        /// On a replaced building: whether every block of it that was still its own has
        /// been taken down. Set after the pass that found none left and could see them all,
        /// never before, so a reload mid-way carries on where it stopped.
        /// </summary>
        [JsonProperty] public bool Demolished;

        /// <summary>
        /// On a replaced building: whether any block of it has been taken down yet. Set after
        /// the first one is gone. Until then a replacement given up hands the building back to
        /// the village whole, finished and counted, rather than leaving it as a ruin.
        /// </summary>
        [JsonProperty] public bool DemolitionStarted;

        /// <summary>
        /// On an upgrade: why it is to be given up as soon as the old building is down, or
        /// null. Set when a player claims ground the new building would cover but not the
        /// old one, part way through taking the old one down. Giving up there and then would
        /// leave half a house standing as a ruin on village ground for ever; finishing the
        /// demolition credits the rest of it back, and the village builds again elsewhere.
        /// </summary>
        [JsonProperty] public string GiveUpOnceDown;

        /// <summary>
        /// On a replaced building: what taking it down has handed back so far, per
        /// resource. Capped at what it cost, so a block priced higher today than when it was
        /// bought cannot hand back more than was paid. Null until the first block comes down.
        /// </summary>
        [JsonProperty] public float[] Salvaged;

        /// <summary>Who is working on it, or 0 for nobody.</summary>
        [JsonProperty] public long BuilderEntityId;

        /// <summary>
        /// Why it is not progressing, in words, for the block's tooltip and the command.
        /// Set every time something refuses, so a stalled site says what it is short of
        /// rather than simply sitting there.
        /// </summary>
        [JsonProperty] public string Holdup = "";

        /// <summary>Whether a street has been laid out from this building's door (D3), or tried and found impossible.</summary>
        [JsonProperty] public bool Streeted;

        /// <summary>The site this one is built hard against, blank wall to blank wall (D3a), or 0.</summary>
        [JsonProperty] public int JoinedTo;

        /// <summary>
        /// Its last upgrade found no ground, and only because its formation's ground or its
        /// formation's houses were in the way. The tier gate excuses it then (D3a).
        /// </summary>
        [JsonProperty] public bool BoxedInByFormation;

        /// <summary>
        /// Where this site's builder put a firepit, as x,y,z triples (E9). Only these are
        /// the village's fires: a player's pit in a village house is never tended.
        /// </summary>
        [JsonProperty] public List<int> HearthSpots = new List<int>();

        /// <summary>Whether a site finished before HearthSpots existed has been searched for its pits once.</summary>
        [JsonProperty] public bool HearthsBackfilled;

        /// <summary>Where this site's builder put its workshop's station (an anvil), and what it was.</summary>
        [JsonProperty] public List<int> StationSpot;
        [JsonProperty] public string StationCode;

        /// <summary>The blueprint side its entrance is on (manifest front), 0 north.</summary>
        [JsonProperty] public int Front;

        /// <summary>The formation this house belongs to (D3a), by code, or null.</summary>
        [JsonProperty] public string Formation;

        /// <summary>The first house of its formation, which may be this one, or 0.</summary>
        [JsonProperty] public int FormationAnchor;

        /// <summary>Which place in the formation: 0 the anchor, then its slots in order.</summary>
        [JsonProperty] public int FormationSlot;

        /// <summary>On an anchor: until when its formation takes new houses.</summary>
        [JsonProperty] public double FormationUntil;

        [JsonIgnore] public BlockPos Origin => new BlockPos(X, Y, Z, 0);

        [JsonIgnore] public bool IsOpen => State == EnumBuildState.Waiting || State == EnumBuildState.Building;

        [JsonIgnore]
        public float Progress => Total <= 0 ? 0 : GameMath.Clamp(Placed / (float)Total, 0, 1);

        public override string ToString()
            => "#" + Id + " " + PlanCode + " at " + Origin
             + ", facing " + Facing
             + ", " + State.ToString().ToLowerInvariant()
             + ", " + Placed + "/" + Total
             + (Holdup == "" ? "" : " (" + Holdup + ")");

        /// <summary>
        /// Which way the front of this building points, in words.
        ///
        /// Schematics are exported facing north, so an unrotated one faces north and each
        /// quarter turn clockwise carries the front round with it.
        /// </summary>
        [JsonIgnore] public string Facing
        {
            get
            {
                switch ((((Rotation / 90 + Front) % 4) + 4) % 4)
                {
                    case 1: return "east";
                    case 2: return "south";
                    case 3: return "west";
                    default: return "north";
                }
            }
        }
    }
}

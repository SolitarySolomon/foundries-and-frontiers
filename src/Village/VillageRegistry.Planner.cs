using System;
using System.Collections.Generic;
using System.Text;

namespace FoundriesFrontiers
{
    /// <summary>One building the planner would put up, with what it answers.</summary>
    public sealed class PlannedBuilding
    {
        public BuildingPlan Plan;

        /// <summary>How badly the village wants what this building answers. Zero is not at all.</summary>
        public int Demand;

        /// <summary>Demand plus the tie-breakers: tier, beds, the village's own taste, copies built.</summary>
        public int Score;

        /// <summary>Why, in words, for the log and the readout.</summary>
        public string Why = "";
    }

    /// <summary>
    /// The build planner (BUILD_ORDER D5): need, then the culture's catalogue, then what it
    /// can pay for, then where it fits.
    ///
    /// **It replaces the old fixed need order rather than extending it.** That ranked
    /// housing above workshops above storage whatever the village was short of, so a village
    /// with an empty bed in every house still put up hovels until it hit the cap, and the
    /// only thing that ever turned it to anything else was the cap. Now every building is
    /// wanted for a reason the village can be asked about (<c>/ff village plan</c>), and a
    /// building nobody needs is not built at all, however cheap.
    ///
    /// What each need is worth, in the same points as the D1 needs readout:
    /// <list type="bullet">
    /// <item>Housing: 400 a villager without a bed, after counting the beds already going
    /// up. With every bed taken and food in store for one more mouth, 100: room to grow,
    /// because a newcomer needs a spare bed and a village that never builds one never grows.
    /// A house with no bed in its schematic answers none of this and is never chosen for it.</item>
    /// <item>Storage: 300 while nothing stores anything. Amenity: 250 while nothing is the
    /// village's fire. Nothing measures how much storage or warmth a village has, so these
    /// are "one of each", and a second is not wanted.</item>
    /// <item>Workshop: 250 when villagers of its trade have no station, 150 when the labour
    /// plan wants the trade and nobody has it yet, nothing when a station is there or going up.</item>
    /// <item>Civic: 30 for the first, a village building something because it can. Defence:
    /// nothing, because nothing measures a threat yet and a score for an unmeasured thing is
    /// a made-up number.</item>
    /// </list>
    /// Between buildings answering the same need, a higher tier wins (10 a tier), then more of
    /// the beds the village is short (5 a bed, so less than a tier), then the village's own
    /// taste, then fewer copies already built.
    /// </summary>
    public partial class VillageRegistry
    {
        public const int HomelessDemand = 400;
        public const int GrowthDemand = 100;
        public const int StorageDemand = 300;
        public const int AmenityDemand = 250;
        public const int IdleTradeDemand = 250;
        public const int WantedTradeDemand = 150;
        public const int CivicDemand = 30;

        /// <summary>
        /// A building this urgent goes ahead of upgrading one the village already has: people
        /// sleeping outside, or nowhere at all to keep things or to cook.
        /// </summary>
        public const int UrgentDemand = 250;

        private readonly Dictionary<string, int> bedsInPlan = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Beds in a plan's schematic, counted by the same test the facility scan uses, so a
        /// bed the village would not recognise once built is not counted here either.
        /// </summary>
        public int BedsIn(BuildingPlan plan)
        {
            if (plan?.Code == null) return 0;
            if (bedsInPlan.TryGetValue(plan.Code, out int n)) return n;

            n = 0;
            foreach (var (_, block) in plan.Layout)
            {
                if (Recognise(block, out EnumFacilityKind kind, out _) && kind == EnumFacilityKind.Bed) n++;
            }
            bedsInPlan[plan.Code] = n;
            return n;
        }

        private readonly Dictionary<string, int> stationsInPlan = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Workstations for this trade in a plan's schematic, by the facility scan's own test.</summary>
        public int StationsIn(BuildingPlan plan, EnumTrade trade)
        {
            if (plan?.Code == null) return 0;
            string key = plan.Code + "|" + trade;
            if (stationsInPlan.TryGetValue(key, out int n)) return n;

            n = 0;
            foreach (var (_, block) in plan.Layout)
            {
                if (Recognise(block, out EnumFacilityKind kind, out EnumTrade serves)
                    && kind == EnumFacilityKind.Workstation && serves == trade) n++;
            }
            stationsInPlan[key] = n;
            return n;
        }

        /// <summary>
        /// Beds a finished house of the village should have and the village does not count:
        /// its plan's beds less those registered on its ground. A bed whose fitting failed to
        /// go in, or one held back because a player claims that ground, is one of these, and
        /// so is a bed somebody broke. Each is counted as a bed the village has, for deciding
        /// whether to build: otherwise a house that never registers its bed reads as a
        /// homeless villager for ever and the village puts up house after house to the cap.
        /// </summary>
        private int BedsMissingFromFinished(Village v)
        {
            if (v?.BuildSites == null) return 0;
            BuildingCatalogue catalogue = Buildings;
            int missing = 0;
            foreach (VillageBuildSite s in v.BuildSites)
            {
                if (s.State != EnumBuildState.Done) continue;
                // Coming down for a replacement: PendingBeds already nets its beds off the
                // new building's, and a bed it never got will never exist.
                if (AlreadyBeingReplaced(v, s)) continue;
                BuildingPlan plan = catalogue?.Get(s.PlanCode);
                if (plan?.Manifest == null || plan.Manifest.Need != EnumBuildingNeed.Housing) continue;
                missing += Math.Max(0, BedsIn(plan) - BedsStandingOn(v, s, null));
            }
            return missing;
        }

        /// <summary>
        /// Beds the sites going up will add to what the village counts today: each site's
        /// plan's beds, less every bed standing on its ground now. The standing ones are
        /// already in the count, whether a builder has just placed one or it belongs to the
        /// building a replacement is taking down, and read off the ground rather than off
        /// the old plan because a demolition half done has already taken some of them away.
        /// </summary>
        public int PendingBeds(Village v)
        {
            if (v?.BuildSites == null) return 0;
            BuildingCatalogue catalogue = Buildings;
            int net = 0;
            foreach (VillageBuildSite s in v.BuildSites)
            {
                if (!s.IsOpen) continue;
                BuildingPlan plan = catalogue?.Get(s.PlanCode);
                if (plan == null) continue;   // nothing known about it, so no beds either way
                VillageBuildSite old = s.ReplacesSiteId != 0 ? SiteById(v, s.ReplacesSiteId) : null;
                net += BedsIn(plan) - BedsStandingOn(v, s, old);
            }
            return net;
        }

        /// <summary>Beds standing on a site's ground, or on the ground of the building it replaces.</summary>
        private static int BedsStandingOn(Village v, VillageBuildSite s, VillageBuildSite old)
        {
            int n = 0;
            foreach (VillageFacility f in v.Facilities)
            {
                if (f.Kind != EnumFacilityKind.Bed) continue;
                if (Covers(s, f.X, f.Z) || (old != null && Covers(old, f.X, f.Z))) n++;
            }
            return n;
        }

        private static bool Covers(VillageBuildSite s, int x, int z)
            => x >= s.X && x < s.X + Math.Max(1, s.SizeX) && z >= s.Z && z < s.Z + Math.Max(1, s.SizeZ);

        /// <summary>How many beds the village is short (positive) or has spare (negative or zero), counting those going up.</summary>
        private int BedBalance(Village v, out int pending)
        {
            pending = PendingBeds(v);
            return -(SpareBeds(v) + pending);
        }

        /// <summary>What housing is worth to this village today, and why.</summary>
        private int HousingDemand(Village v, out int short_, out string why)
        {
            short_ = BedBalance(v, out int pending);
            string going = pending > 0 ? ", with " + pending + " bed(s) already going up" : "";

            // Only ever against people without a bed, never into a spare one: a bed nobody can
            // sleep in is not room for a newcomer, and counted as spare it stopped the
            // growth house while the newcomer test, which counts real beds, kept anybody coming.
            int missing = short_ > 0 ? Math.Min(short_, BedsMissingFromFinished(v)) : 0;
            if (missing > 0)
            {
                short_ -= missing;
                going += ", and " + missing + " bed(s) its finished houses should have and it cannot count"
                       + " (a fitting that failed, a player's claim, or a bed broken; /ff village beds)";
            }

            if (short_ > 0)
            {
                why = short_ + " villager(s) without a bed" + going;
                return HomelessDemand * short_;
            }
            if (short_ < 0)
            {
                why = (-short_) + " bed(s) spare" + going;
                return 0;
            }

            string cannot = GrowthBlocked(v);
            if (cannot != null)
            {
                why = "every bed taken" + going + ", but no room to grow: " + cannot;
                return 0;
            }
            why = "every bed taken" + going + ", and food in store for one more";
            return GrowthDemand;
        }

        /// <summary>
        /// Why a new bed would not bring anybody, or null if it would. The newcomer test less
        /// its two conditions a house is meant to cure: the missing bed, and the spacing
        /// between arrivals, which says nothing about whether the village can grow.
        /// </summary>
        private string GrowthBlocked(Village v)
        {
            if (v.IsHungry) return "it is hungry";
            return NewcomerFoodShort(v);
        }

        /// <summary>Whether something answering this need is built or going up, over the listed plans.</summary>
        private bool AnyServing(Village v, EnumBuildingNeed need)
        {
            BuildingCatalogue catalogue = Buildings;
            if (catalogue == null) return false;
            foreach (BuildingPlan p in catalogue.All)
            {
                if (p.Manifest == null || p.Manifest.Need != need) continue;
                if (CountBuilt(v, p) > 0) return true;
            }
            return false;
        }

        /// <summary>
        /// Whether a workshop for this trade is going up or already finished.
        /// <paramref name="standing"/> says it is a finished one.
        /// </summary>
        private bool WorkshopGoingUpFor(Village v, EnumTrade trade, out bool standing)
        {
            standing = false;
            BuildingCatalogue catalogue = Buildings;
            bool found = false;
            foreach (VillageBuildSite s in v.BuildSites)
            {
                if (!s.IsOpen && s.State != EnumBuildState.Done) continue;
                BuildingManifest m = catalogue?.Get(s.PlanCode)?.Manifest;
                if (m == null || m.Need != EnumBuildingNeed.Workshop || m.Houses != trade) continue;
                found = true;
                if (s.State == EnumBuildState.Done) standing = true;
            }
            return found;
        }

        /// <summary>What a workshop for this trade is worth today, and why.</summary>
        private int WorkshopDemand(Village v, EnumTrade trade, LabourPlan labour, out string why)
        {
            string name = trade.ToString().ToLowerInvariant();
            if (trade == EnumTrade.Headman)
            {
                why = "its manifest names no trade (set \"houses\")";
                return 0;
            }
            // A herbalist's station is a straw bed in an infirmary: straw bedding a player laid
            // on a barn floor is not one, and counting it meant the infirmary was never built.
            bool station = StationOnlyInWorkshop(trade) ? WorkshopStations(v, trade, loadedOnly: false).Count > 0 : HasStationFor(v, trade);
            if (station || (trade == EnumTrade.Smith && SmithAnvilStanding(v) != null)) { why = "there is a " + name + " station already"; return 0; }
            if (trade == EnumTrade.Smith && !CanGetMetal(v))
            {
                // The anvil is metal: a smithy wanted before there is any is wanted for ever.
                why = "the store has never held the anvil's metal";
                return 0;
            }
            if (WorkshopGoingUpFor(v, trade, out bool standing))
            {
                // A finished one whose station the village cannot count is not a reason to
                // build another, which would fail the same way for ever.
                why = standing
                    ? "a " + name + "'s workshop stands but its station is not counted (a player's claim, or a fitting that failed)"
                    : "a " + name + "'s workshop is going up";
                return 0;
            }

            int working = labour.CountOf(trade);
            if (working > 0)
            {
                why = working + " " + name + "(s) with no station";
                return IdleTradeDemand;
            }
            if (labour.TargetOf(trade) > 0)
            {
                why = "the village wants a " + name + " and has nowhere for one to work";
                return WantedTradeDemand;
            }
            why = "no " + name + " is wanted at tier " + v.Tier;
            return 0;
        }

        /// <summary>
        /// Every building this village wants, best first, each with the reason. Plans it does
        /// not want, cannot build, or has enough of are left out; pass
        /// <paramref name="leftOut"/> to hear about them, for the readout.
        /// </summary>
        public List<PlannedBuilding> PlanBuildings(Village v, List<KeyValuePair<BuildingPlan, string>> leftOut = null)
        {
            var wanted = new List<PlannedBuilding>();
            BuildingCatalogue catalogue = Buildings;
            if (v == null || catalogue == null) return wanted;

            // Read once: each is a walk over the village, and every plan asks.
            int housing = HousingDemand(v, out int bedsShort, out string housingWhy);
            bool storageServed = AnyServing(v, EnumBuildingNeed.Storage);
            bool amenityServed = AnyServing(v, EnumBuildingNeed.Amenity);
            bool civicServed = AnyServing(v, EnumBuildingNeed.Civic);
            LabourPlan labour = PlanLabour(v);

            foreach (BuildingPlan plan in catalogue.All)
            {
                BuildingManifest m = plan.Manifest;
                if (m == null || !plan.Listed) continue;

                // The culture's own catalogue only, and silently: listing every other
                // culture's hovels in the readout would bury the answer.
                if (!plan.BuiltBy(v.CultureCode)) continue;

                void Skip(string why) => leftOut?.Add(new KeyValuePair<BuildingPlan, string>(plan, why));

                if (m.Tier > v.Tier) { Skip("tier " + m.Tier); continue; }

                int built = CountBuilt(v, plan);
                if (m.MaxPerVillage > 0 && built >= m.MaxPerVillage) { Skip("at its cap of " + m.MaxPerVillage); continue; }

                // Never put up something the village would pull down again at once: a tier
                // 1 village that chose a shelter would build it, then replace it with a hovel.
                // Asked without the targets' caps: a campfire whose commons firepit is built
                // and at its cap has no target left, and would otherwise be put up again
                // beside the firepit that replaced it.
                if (catalogue.UpgradeTargets(v, plan, null).Count > 0) { Skip("outgrown: the village builds what it becomes"); continue; }

                int demand;
                string why;
                int beds = 0;
                switch (m.Need)
                {
                    case EnumBuildingNeed.Housing:
                        beds = BedsIn(plan);
                        if (beds <= 0) { demand = 0; why = "no bed in its schematic"; }
                        else { demand = housing; why = housingWhy; }
                        break;
                    case EnumBuildingNeed.Storage:
                        demand = storageServed ? 0 : StorageDemand;
                        why = storageServed ? "the village has somewhere to keep things" : "nowhere to keep things";
                        break;
                    case EnumBuildingNeed.Amenity:
                        demand = amenityServed ? 0 : AmenityDemand;
                        why = amenityServed ? "the village has its fire" : "no fire or common place";
                        break;
                    case EnumBuildingNeed.Workshop:
                        if (m.Houses != EnumTrade.Headman && StationsIn(plan, m.Houses) <= 0)
                        {
                            demand = 0;
                            why = "no " + m.Houses.ToString().ToLowerInvariant() + " station in its schematic";
                        }
                        else if (string.Equals(m.Provides, ProvidesCuring, StringComparison.OrdinalIgnoreCase))
                            demand = CuringDemand(v, labour, out why);
                        else demand = WorkshopDemand(v, m.Houses, labour, out why);
                        break;
                    case EnumBuildingNeed.Civic:
                        demand = civicServed ? 0 : CivicDemand;
                        why = civicServed ? "it has one" : "a village builds one because it can";
                        break;
                    default:
                        demand = 0;
                        why = "nothing measures a threat yet";
                        break;
                }

                if (demand <= 0) { Skip("not wanted: " + why); continue; }

                int bedsAnswered = m.Need == EnumBuildingNeed.Housing ? Math.Min(beds, Math.Max(1, bedsShort)) : 0;
                wanted.Add(new PlannedBuilding
                {
                    Plan = plan,
                    Demand = demand,
                    Score = demand + m.Tier * 10 + bedsAnswered * 5 + BuildingCatalogue.Taste(v, plan) - built,
                    Why = why
                });
            }

            // Ties broken by code, so the order does not hang on dictionary order.
            wanted.Sort((a, b) =>
            {
                int c = b.Score.CompareTo(a.Score);
                return c != 0 ? c : string.CompareOrdinal(a.Plan.Code, b.Plan.Code);
            });
            return wanted;
        }

        /// <summary>
        /// Whether a wanted building jumps the queue: urgent by its demand, and not waited out
        /// inside the waiting window. One the village just failed to afford loses its place
        /// for that window and goes in with the rest, behind what it can pay for and the
        /// upgrades. Kept urgent, it was sited, waited out and sited again for ever, and a
        /// village whose only store cost planks it had no way to earn never built anything else.
        /// </summary>
        private static bool IsUrgent(PlannedBuilding w, HashSet<string> waitedOut)
            => w.Demand >= UrgentDemand && !waitedOut.Contains(w.Plan.Code ?? "");

        /// <summary>
        /// The order StartBuild tries the planner's answers in. Urgent ones (people without a
        /// bed, nowhere to keep things, no fire) all come before the rest, and only within
        /// each of those two bands does a recent give-up reorder things (AfterAGiveUp): what
        /// it can afford today first, what it just waited out last. Reordered across the
        /// bands, a house it had waited out once fell behind a cheap nice-to-have.
        /// </summary>
        private List<BuildingPlan> OrderToTry(Village v, List<PlannedBuilding> wanted)
        {
            HashSet<string> waitedOut = WaitedOutRecently(v);
            var urgent = new List<BuildingPlan>();
            var rest = new List<BuildingPlan>();
            foreach (PlannedBuilding w in wanted) (IsUrgent(w, waitedOut) ? urgent : rest).Add(w.Plan);
            var order = AfterAGiveUp(v, urgent);
            order.AddRange(AfterAGiveUp(v, rest));
            return order;
        }

        /// <summary>The planner readout for /ff village plan.</summary>
        public string DescribePlan(Village v)
        {
            var sb = new StringBuilder();
            if (Buildings == null || Buildings.Count == 0) return "No building schematics are loaded.";

            HousingDemand(v, out int short_, out _);
            int pending = PendingBeds(v);
            sb.AppendLine("Beds       " + CountOf(v, EnumFacilityKind.Bed) + " standing, " + FreeCountOf(v, EnumFacilityKind.Bed)
                        + " free, " + pending + " net going up, "
                        + (short_ > 0 ? short_ + " short" : (-short_) + " spare") + ", for deciding what to build");

            int open = OpenSites(v);
            if (open > 0) sb.AppendLine("Building   " + open + " site(s) open, so nothing new is chosen until they finish");

            var leftOut = new List<KeyValuePair<BuildingPlan, string>>();
            List<PlannedBuilding> wanted = PlanBuildings(v, leftOut);

            sb.AppendLine("Wanted, in the order it will try them:");
            if (wanted.Count == 0) sb.AppendLine("  nothing new");
            var byPlan = new Dictionary<BuildingPlan, PlannedBuilding>();
            foreach (PlannedBuilding w in wanted) byPlan[w.Plan] = w;
            foreach (BuildingPlan p in OrderToTry(v, wanted))
            {
                PlannedBuilding w = byPlan[p];
                string pay = BuildingCatalogue.CanAfford(v, w.Plan) ? "can pay" : "short " + BuildingCatalogue.Shortfall(v, w.Plan);
                sb.AppendLine("  " + w.Score.ToString().PadLeft(5) + "  " + w.Plan.Code + ": " + w.Why + " (" + pay + ")");
            }

            var upgrades = UpgradeCandidates(v);
            if (upgrades.Count > 0)
            {
                sb.AppendLine("Could replace:");
                foreach (var (old, targets) in upgrades)
                {
                    sb.Append("  #" + old.Id + " " + old.PlanCode + " with");
                    foreach (BuildingPlan t in targets) sb.Append(" " + t.Code);
                    sb.AppendLine();
                }
                HashSet<string> waitedOut = WaitedOutRecently(v);
                PlannedBuilding first = null;
                foreach (BuildingPlan p in OrderToTry(v, wanted))
                {
                    if (IsUrgent(byPlan[p], waitedOut)) { first = byPlan[p]; break; }
                }
                sb.AppendLine(first != null
                    ? "  but " + first.Plan.Code + " is more pressing and goes first"
                    : "  a replacement it can pay for goes ahead of anything new");
            }

            if (leftOut.Count > 0)
            {
                sb.AppendLine("Not building:");
                foreach (var kv in leftOut) sb.AppendLine("  " + kv.Key.Code + ": " + kv.Value);
            }
            return sb.ToString().TrimEnd();
        }
    }
}

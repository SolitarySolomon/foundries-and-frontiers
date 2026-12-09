using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Deciding what to build, where to put it, paying for it, and putting it up a few
    /// blocks at a time.
    ///
    /// The important rule, which is the one the whole economy rests on: **the village
    /// pays the ledger cost once, before a single block goes down, and refuses to start
    /// otherwise.** A village that paid per block and ran out halfway would leave a shell
    /// it could neither finish nor recover the materials from, and the design says a
    /// stalled build should stall visibly at the start rather than rot in the middle.
    /// </summary>
    public partial class VillageRegistry
    {
        private BuildingCatalogue Buildings
            => sapi?.ModLoader.GetModSystem<BuildingCatalogue>();

        /// <summary>Why the last building StartBuild chose was wanted, for the log line. Server thread only.</summary>
        private string lastBuildWhy;

        // --- choosing and siting -------------------------------------------------------

        /// <summary>
        /// Decides on the next building for this village and finds it a spot.
        /// Returns null with a reason, which is a real answer: a village may have nothing
        /// it wants, nothing it can afford, or nowhere flat enough left inside its claim.
        /// </summary>
        public VillageBuildSite StartBuild(Village village, out string error)
        {
            error = null;
            if (village == null) { error = "No village."; return null; }

            BuildingCatalogue catalogue = Buildings;
            if (catalogue == null || catalogue.Count == 0)
            {
                error = "No building schematics are loaded, so there is nothing to build.";
                return null;
            }

            if (OpenSites(village) >= FFConfig.Current.Build.MaxSitesAtOnce)
            {
                error = village.Name + " already has "
                      + FFConfig.Current.Build.MaxSitesAtOnce + " building(s) going up.";
                return null;
            }

            // Ranked rather than picked, and tried in order. Choosing one building and
            // giving up when it would not fit meant a village that wanted a workshop its
            // claim had no flat ground for asked for the same workshop every day forever,
            // and never built the cottage it could have put up instead.
            // What the village is short of, then its culture's buildings that answer it
            // (the D5 planner). A building nobody needs is not on the list at all.
            List<PlannedBuilding> wanted = PlanBuildings(village);
            var whyOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> waitedOut = WaitedOutRecently(village);
            var urgent = new HashSet<BuildingPlan>();
            foreach (PlannedBuilding w in wanted)
            {
                whyOf[w.Plan.Code] = w.Why;
                if (IsUrgent(w, waitedOut)) urgent.Add(w.Plan);
            }
            List<BuildingPlan> ranked = OrderToTry(village, wanted);
            lastBuildWhy = null;

            // Replacing a building the village has outgrown shares the one build slot with
            // putting up something new, and goes first when the village can pay for it now:
            // a village that has just reached a tier should live in that tier's houses, not
            // in shelters with hovels beside them. Except when the village needs something
            // urgently: people without a bed, or nowhere at all to cook or store things. That
            // is read from the planner's answers before anything is reordered, so an urgent
            // house waited out once is still urgent and never hands the slot to an upgrade
            // that takes a bed down while people sleep outside.
            //
            // An upgrade it cannot pay for yet goes after the new buildings it can pay for,
            // and before the ones it cannot, urgent ones excepted: saving for a hovel in place
            // of a shelter is a better use of the slot than saving for a hovel beside it, but
            // not better than building something today. One it waited out and gave up on is
            // skipped for the waiting window, like a new building would be.
            bool urgentNew = urgent.Count > 0;
            string upgradeError = null;
            if (!urgentNew)
            {
                VillageBuildSite upgrade = TryStartAnUpgrade(village, true, out upgradeError);
                if (upgrade != null) { lastBuildWhy = "replacing what it has outgrown"; return upgrade; }
            }

            string firstError = null;
            // Only split when there is an upgrade to put between them: a village with nothing
            // to upgrade keeps the plain ranked order, saving up for its best idea.
            bool hasUpgrades = UpgradeCandidates(village).Count > 0;
            var cannotPayYet = new List<BuildingPlan>();
            foreach (BuildingPlan plan in ranked)
            {
                // An urgent building is never put behind an upgrade, paid for or not: saving
                // for a house while people are homeless beats pulling a shelter down.
                if (hasUpgrades && !urgent.Contains(plan) && !BuildingCatalogue.CanAfford(village, plan)) { cannotPayYet.Add(plan); continue; }
                VillageBuildSite site = StartBuild(village, plan, out error);
                if (site != null) { whyOf.TryGetValue(plan.Code, out lastBuildWhy); return site; }
                if (firstError == null) firstError = error;
            }

            {
                // Affordable ones again only if they were not tried above.
                string e1 = null, e2 = null;
                VillageBuildSite upgrade = urgentNew ? TryStartAnUpgrade(village, true, out e1) : null;
                if (upgrade == null) upgrade = TryStartAnUpgrade(village, false, out e2);
                if (upgrade != null) { lastBuildWhy = "replacing what it has outgrown"; return upgrade; }
                upgradeError ??= e1 ?? e2;
            }

            foreach (BuildingPlan plan in cannotPayYet)
            {
                VillageBuildSite site = StartBuild(village, plan, out error);
                if (site != null) { whyOf.TryGetValue(plan.Code, out lastBuildWhy); return site; }
                if (firstError == null) firstError = error;
            }

            if (firstError == null && upgradeError == null && ranked.Count == 0)
            {
                // Not "needs nothing" when people are homeless and every house is at its cap.
                HousingDemand(village, out int bedsShort, out _);
                firstError = bedsShort > 0
                    ? village.Name + " is short " + bedsShort + " bed(s), but every house it can build at tier " + village.Tier + " is at its cap."
                    : village.Name + " needs nothing it knows how to build at tier " + village.Tier + " (/ff village plan says why).";
            }
            error = firstError ?? upgradeError;
            return null;
        }

        /// <summary>Sites a specific building, for the test command and for the brain later.</summary>
        public VillageBuildSite StartBuild(Village village, BuildingPlan plan, out string error)
        {
            error = null;
            if (village == null || plan == null) { error = "Nothing to build."; return null; }

            BlockPos where = FindBuildSite(village, plan, out int rotation, out EnumDistrict sitedFor);
            VillageBuildSite joinPartner = lastJoinPartner;
            if (where == null)
            {
                if (DistrictOf(plan) == EnumDistrict.Housing) housingHadNoRoom = true;
                error = "Found nowhere in the claim flat and clear enough for a "
                      + plan.Name + " (" + plan.SizeX + "x" + plan.SizeZ + ").";
                return null;
            }

            // Record the facing the building will actually have. Turning a schematic can
            // fail, and when it does it is placed facing north, so storing the angle that
            // was wanted would have every command telling a player a door is in a wall it
            // is not in.
            if (!plan.CanFace(sapi.World, rotation))
            {
                sapi.Logger.Notification(
                    "[F&F] {0} could not be turned to face {1} degrees and will face north.",
                    plan.Name, rotation);
                rotation = 0;
            }

            var layout = plan.LayoutFor(sapi.World, rotation);

            var site = new VillageBuildSite
            {
                Id = village.NextBuildSiteId++,
                PlanCode = plan.Code,
                State = EnumBuildState.Waiting,
                X = where.X,
                Y = where.Y,
                Z = where.Z,
                Rotation = rotation,
                SizeX = Math.Max(1, plan.SizeXFor(sapi.World, rotation)),
                SizeZ = Math.Max(1, plan.SizeZFor(sapi.World, rotation)),
                Total = Math.Max(1, layout.Count),
                LayoutCount = layout.Count,
                StartedTotalDays = sapi.World.Calendar.TotalDays,
                District = (int)sitedFor,
                Holdup = "waiting on materials"
            };

            village.BuildSites.Add(site);
            ForgetStreetsUnder(village, site);

            // D3a: built hard against another house's blank wall. Both remember it, so
            // neither is offered to a third house and neither is upgraded out of shape.
            if (joinPartner != null && joinPartner.JoinedTo == 0 && rotation == site.Rotation)
            {
                site.JoinedTo = joinPartner.Id;
                joinPartner.JoinedTo = site.Id;
                FFLog.Village(village, FFLog.Cat.Build, "{0} will build its {1} against the blank wall of its {2} (#{3}).",
                    village.Name, plan.Name, joinPartner.PlanCode, joinPartner.Id);
            }
            return site;
        }

        /// <summary>
        /// Called once a day. If the village has a builder and nothing on the go, it
        /// decides on something.
        ///
        /// This is the smallest piece of autonomy that makes the phase testable: a
        /// village left alone with a builder in it will start putting something up
        /// tomorrow rather than waiting for a command. What it builds is the planner's
        /// answer (VillageRegistry.Planner.cs): the village's shortages, not a standing list.
        /// </summary>
        public void ConsiderBuilding(Village village)
        {
            if (village == null) return;

            // Before the open-site test, because a site waiting on materials is an open
            // site, and the test is what kept a village from ever choosing again.
            ExpireWaitingSites(village);

            if (OpenSites(village) > 0) return;
            if (Buildings == null || Buildings.Count == 0) return;

            bool hasBuilder = false;
            foreach (FFVillager v in LoadedMembers(village.Id))
            {
                if (v.Trade == EnumTrade.Builder) { hasBuilder = true; break; }
            }
            if (!hasBuilder) return;

            housingHadNoRoom = false;
            VillageBuildSite site = StartBuild(village, out string error);
            if (site != null)
            {
                FFLog.Village(village, FFLog.Cat.Build, "{0} has decided to build {1}: {2}.", village.Name, site.PlanCode, lastBuildWhy ?? "no reason recorded");
            }
            else if (error != null)
            {
                FFLog.VillageVerbose(village, FFLog.Cat.Plan, "{0} is not building: {1}", village.Name, error);
            }

            // D8: a house that found no room moves an idle inner field out, and is sited
            // on a later day once the ground is free.
            if (site == null && housingHadNoRoom && RelocateFieldForHouses(village) == null
                && !InHousingReserve(village, int.MinValue / 2, int.MinValue / 2, int.MaxValue / 2, int.MaxValue / 2))
            {
                // E16: nothing to move out of the way either, so the claim is short of land.
                NoteNoRoom(village, "a house");
            }
        }

        /// <summary>
        /// Gives up any site that has waited too long for the village to afford it.
        ///
        /// A site is paid for in one go before the first block, and until then it sits in
        /// Waiting holding the village's build slot. A village that had chosen something
        /// beyond its means therefore never chose again: no time-out, and the daily choice
        /// returns early while any site is open. Nothing was paid, so nothing is refunded,
        /// but the refund path is the ordinary one in case a site was somehow paid and left
        /// in Waiting.
        /// </summary>
        private void ExpireWaitingSites(Village village)
        {
            if (village?.BuildSites == null) return;

            double now = sapi.World.Calendar.TotalDays;
            double limit = FFConfig.Current.Build.WaitingGiveUpDays;

            // A village that can afford nothing gives a site up every waiting period, and the
            // records were never let go: dozens a year, each one walked by every gathering
            // job's InsideABuilding test. Once a waited-out site with nothing built is past
            // the window the next choice looks back over, it is only an idea that was
            // dropped, and it goes. Nothing else is pruned: a ruin reserves its ground, and an
            // unreachable site keeps the next house off the same spot.
            village.BuildSites.RemoveAll(s =>
                s.State == EnumBuildState.Abandoned && s.GaveUpWaiting
                && s.Placed <= 0 && s.PlacedBeforeRestart <= 0
                && s.AbandonedTotalDays >= 0 && now - s.AbandonedTotalDays > 2 * limit);

            foreach (VillageBuildSite s in village.BuildSites)
            {
                if (s.State != EnumBuildState.Waiting || s.Paid) continue;

                // Stamped in the future by a calendar rollback or a restored save: start the
                // wait from today rather than never giving up.
                if (s.StartedTotalDays > now) s.StartedTotalDays = now;
                if (now - s.StartedTotalDays < limit) continue;

                BuildingPlan plan = Buildings?.Get(s.PlanCode);

                // Affordable today means the builder pays for it the moment they arrive.
                // A site that waits for some other reason (nobody to build it, nobody able
                // to reach it) is not one the village is priced out of, and the unreachable
                // case has its own clock.
                // Priced the way TryPayFor prices it, fill under the floor included, or a
                // village that can cover the house but not the fill was never given up.
                // Ground that is not loaded counts no fill; the builder measures it again.
                // A fill nothing can price (null) is never affordable.
                float[] total = null;
                float[] fill = null;
                if (plan != null)
                {
                    fill = FillCost(village, s, plan, out _);
                    total = (float[])plan.LedgerCost.Clone();
                    if (fill != null)
                    {
                        for (int i = 0; i < total.Length && i < fill.Length; i++) total[i] += fill[i];
                        if (CanAffordAll(village, total)) continue;
                    }
                }

                string why = plan == null
                    ? "its plan no longer exists"
                    : fill == null
                        ? "nothing could put a price on the fill its floor needs, for " + limit.ToString("0.#") + " days"
                        : "the village could not afford it for " + limit.ToString("0.#") + " days (short "
                          + ShortfallOf(village, total) + ")";

                Abandon(village, s, why);
                // Only once the abandon really happened: Abandon refuses a site that is not
                // open, and a flag set regardless would mark a plan as waited out that was not.
                if (s.State == EnumBuildState.Abandoned) s.GaveUpWaiting = true;
            }
        }

        /// <summary>
        /// The ranked plans, reordered when the village has recently given up waiting for
        /// something: what it can afford today first, in rank order, then the rest, with
        /// the plans it just gave up on last of all. Without this the plan it gave up on
        /// ranks first again the next morning, is sited again, and is waited on again.
        /// The window is the waiting time itself, after which a village that has saved up
        /// in the meantime may want the expensive building back.
        /// </summary>
        private List<BuildingPlan> AfterAGiveUp(Village village, List<BuildingPlan> ranked)
        {
            if (village?.BuildSites == null || ranked == null || ranked.Count < 2) return ranked;

            HashSet<string> gaveUpOn = WaitedOutRecently(village);
            if (gaveUpOn.Count == 0) return ranked;

            var affordable = new List<BuildingPlan>();
            var rest = new List<BuildingPlan>();
            var last = new List<BuildingPlan>();
            foreach (BuildingPlan p in ranked)
            {
                if (gaveUpOn.Contains(p.Code ?? "")) last.Add(p);
                else if (BuildingCatalogue.CanAfford(village, p)) affordable.Add(p);
                else rest.Add(p);
            }

            affordable.AddRange(rest);
            affordable.AddRange(last);
            return affordable;
        }

        /// <summary>Plan codes the village gave up waiting to afford inside the waiting window.</summary>
        private HashSet<string> WaitedOutRecently(Village village)
        {
            var gaveUpOn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (village?.BuildSites == null) return gaveUpOn;

            double now = sapi.World.Calendar.TotalDays;
            double window = FFConfig.Current.Build.WaitingGiveUpDays;
            foreach (VillageBuildSite s in village.BuildSites)
            {
                if (!s.GaveUpWaiting || s.AbandonedTotalDays < 0) continue;
                double ago = now - s.AbandonedTotalDays;
                if (ago >= 0 && ago < window) gaveUpOn.Add(s.PlanCode ?? "");
            }
            return gaveUpOn;
        }

        public static int OpenSites(Village village)
        {
            if (village?.BuildSites == null) return 0;
            int n = 0;
            foreach (VillageBuildSite s in village.BuildSites) if (s.IsOpen) n++;
            return n;
        }

        public static int CountBuilt(Village village, BuildingPlan plan)
        {
            if (village?.BuildSites == null || plan == null) return 0;
            int n = 0;
            foreach (VillageBuildSite s in village.BuildSites)
            {
                if (s.PlanCode == plan.Code && s.State != EnumBuildState.Abandoned && s.State != EnumBuildState.Replaced) n++;
            }
            return n;
        }

        public VillageBuildSite SiteById(Village village, int id)
        {
            if (village?.BuildSites == null) return null;
            foreach (VillageBuildSite s in village.BuildSites) if (s.Id == id) return s;
            return null;
        }

        /// <summary>The site a builder should be working on, or null if there is none.</summary>
        public VillageBuildSite OpenSiteFor(Village village, long builderId)
        {
            if (village?.BuildSites == null) return null;

            VillageBuildSite free = null;
            foreach (VillageBuildSite s in village.BuildSites)
            {
                if (!s.IsOpen) continue;
                if (s.BuilderEntityId == builderId) return s;
                if (free == null && !HeldByAWorkingBuilder(village, s)) free = s;
            }
            return free;
        }

        /// <summary>
        /// Whether the builder a site names is really there to work it.
        ///
        /// The holder's id is persisted, and nothing clears it if the server stops while a
        /// builder holds a site or if that builder dies or leaves. A site held by somebody
        /// who will never come back stayed open, so the village's one build slot was full,
        /// and it never built anything again with no line in any log. A holder that is not
        /// a loaded, living builder of this village is treated as nobody. One that is
        /// merely unloaded is not working the site either, and whoever is here may take it.
        /// </summary>
        private bool HeldByAWorkingBuilder(Village village, VillageBuildSite s)
        {
            if (s.BuilderEntityId == 0) return false;

            FFVillager holder = sapi.World.GetEntityById(s.BuilderEntityId) as FFVillager;
            return holder != null
                && holder.Alive
                && holder.Trade == EnumTrade.Builder
                && holder.VillageId == village.Id;
        }

        // --- paying --------------------------------------------------------------------

        /// <summary>
        /// Takes the materials out of the ledger, all at once, and lets the site start.
        ///
        /// Returns false and writes the shortfall onto the site when the village cannot
        /// cover it. That message is the whole point of stalling visibly: a player who
        /// walks past a site that has not moved in three days should be able to look at it
        /// and see that the village is forty stone short.
        /// </summary>
        public bool TryPayFor(Village village, VillageBuildSite site)
        {
            if (village == null || site == null) return false;
            if (site.Paid) return true;

            BuildingPlan plan = Buildings?.Get(site.PlanCode);
            if (plan == null)
            {
                site.Holdup = "its plan no longer exists";
                return false;
            }

            // The fill under the floor is part of the price. Left out, a village that could
            // only just afford the house paid, cut its pad, stalled on the fill, gave the
            // site up refunded, and chose the same house again the next day, leaving a new
            // cut pad in its claim every few days and never a house.
            //
            // The village's rock is settled first, because the fill is its own cobblestone
            // and is priced as that. Priced as the authored granite instead, a village whose
            // rock costs more came up short on the last fill block. The builder is standing
            // here, so the ground is loaded.
            EnsureMaterials(village);

            float[] fill = FillCost(village, site, plan, out bool unseen);
            if (unseen)
            {
                site.Holdup = "part of the site is not loaded, so the ground under it cannot be measured yet";
                return false;
            }

            // Hollows to fill and nothing to fill them with at a price. Paying anyway cut the
            // pad, stalled on the first fill and gave the site up, refunded, to choose the same
            // house again: the loop the reserve exists to close. Wait instead, and let the
            // waiting time-out choose something else.
            if (fill == null)
            {
                site.Holdup = "nothing could put a price on the fill its floor needs";
                return false;
            }

            float[] total = (float[])plan.LedgerCost.Clone();
            for (int i = 0; i < total.Length && i < fill.Length; i++) total[i] += fill[i];

            if (!CanAffordAll(village, total))
            {
                site.Holdup = "short " + ShortfallOf(village, total);
                return false;
            }

            // An upgrade looks at the old building again before any money moves. Days can
            // pass between siting and paying, and paying would mark the old building replaced
            // and start taking it down, which is the wrong moment to find a player's chest in it.
            if (site.ReplacesSiteId != 0)
            {
                string problem = UpgradeStillPossible(village, site);
                if (problem != null)
                {
                    Abandon(village, site, "it can no longer replace the old building: " + problem);
                    return false;
                }
            }

            // Everything or nothing. Withdrawing pool by pool and failing partway would
            // charge a village for a building it never gets.
            foreach (EnumVillageResource r in VillageResources.All)
            {
                float cost = total[(int)r];
                if (cost <= 0) continue;

                if (!village.Ledger.Withdraw(r, cost))
                {
                    // Something moved between the check and here. Put back whatever was
                    // taken so far and try again next time.
                    foreach (EnumVillageResource back in VillageResources.All)
                    {
                        if (back == r) break;
                        if (total[(int)back] > 0) village.Ledger.Refund(back, total[(int)back]);
                    }
                    site.Holdup = "short " + ShortfallOf(village, total);
                    return false;
                }
            }

            site.PaidCost = (float[])plan.LedgerCost.Clone();
            site.FillReserve = fill;
            site.Paid = true;
            site.State = EnumBuildState.Building;
            site.Holdup = "";

            // After the money has moved, never before: until then the old building is still
            // the village's house and still counts as built.
            if (site.ReplacesSiteId != 0) MarkReplaced(village, site);

            RefreshStorehouse(village);
            FFLog.Village(village, FFLog.Cat.Build, 
                "{0} paid {1} for a {2} and started building.",
                village.Name, plan.CostLine(), plan.Name);

            return true;
        }

        /// <summary>
        /// Whether a building this village has sited and not yet paid for is waiting on
        /// more of this pool than the storehouse holds. What tells a forager that cutting
        /// grass is worth more today than picking up sticks: only while a house is waiting
        /// on earth, so the grass, which is everywhere, does not crowd out the stone and
        /// wood the same villager is the only source of.
        /// </summary>
        public bool ABuildingWaitsOn(Village village, EnumVillageResource pool) => ShortOf(village, pool) > 0;

        /// <summary>
        /// How much more of this pool the hungriest sited, unpaid building needs than the
        /// storehouse holds, or 0. The plan's own cost; fill under a floor is measured by the
        /// builder when it arrives and is not known here.
        /// </summary>
        public float ShortOf(Village village, EnumVillageResource pool)
        {
            if (village?.BuildSites == null || Buildings == null) return 0;
            float have = village.Ledger.Get(pool);
            float worst = 0;
            foreach (VillageBuildSite s in village.BuildSites)
            {
                if (s.State != EnumBuildState.Waiting || s.Paid) continue;
                BuildingPlan plan = Buildings.Get(s.PlanCode);
                if (plan == null) continue;
                worst = Math.Max(worst, plan.LedgerCost[(int)pool] - have);
            }
            return worst;
        }

        private static bool CanAffordAll(Village village, float[] cost)
        {
            foreach (EnumVillageResource r in VillageResources.All)
            {
                int i = (int)r;
                if (i < cost.Length && !village.Ledger.CanAfford(r, cost[i])) return false;
            }
            return true;
        }

        private static string ShortfallOf(Village village, float[] cost)
        {
            var parts = new List<string>();
            foreach (EnumVillageResource r in VillageResources.All)
            {
                int i = (int)r;
                if (i >= cost.Length) continue;
                float short_ = cost[i] - village.Ledger.Get(r);
                if (short_ > 0.01f) parts.Add(short_.ToString("0.#") + " more " + r.ToString().ToLowerInvariant());
            }
            return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
        }

        /// <summary>
        /// What filling the hollows under this site's floor will cost, per resource: the
        /// hollows levelling would fill, counted now, at the fill block's price. Zero on a
        /// site that is already levelled or has walls up. <paramref name="unseen"/> when part
        /// of the ground under it is not loaded and so could not be counted.
        /// </summary>
        private float[] FillCost(Village village, VillageBuildSite site, BuildingPlan plan, out bool unseen)
        {
            unseen = false;
            var cost = new float[VillageResources.Count];
            if (site.Terraced || site.Placed > 0 || site.PlacedBeforeRestart > 0) return cost;

            var layout = plan.LayoutFor(sapi.World, site.Rotation);
            int w = Math.Max(1, plan.SizeXFor(sapi.World, site.Rotation));
            int d = Math.Max(1, plan.SizeZFor(sapi.World, site.Rotation));
            int floor = FloorOf(layout);
            int maxFill = Math.Max(1, FFConfig.Current.Build.FlatnessTolerance + 1);
            BlockPos origin = site.Origin;

            int hollows = 0;
            for (int dx = 0; dx < w; dx++)
            {
                for (int dz = 0; dz < d; dz++)
                {
                    hollows += HollowDepth(origin.X + dx, origin.Y + floor, origin.Z + dz, maxFill, ref unseen);
                }
            }
            if (hollows == 0) return cost;

            Block fill = FillBlock(village);
            if (fill == null || Buildings == null || !Buildings.PriceOf(fill, out EnumVillageResource pool, out float value))
            {
                // Hollows, and nothing to fill them with at a price. Null, so the caller can
                // refuse to pay rather than pay for a site that will stall on its first fill.
                return null;
            }
            cost[(int)pool] = hollows * value;
            return cost;
        }

        /// <summary>
        /// The building's lowest course, read off the turned layout. Zero for an empty one.
        ///
        /// **One floor for the whole footprint, on purpose.** A per-column floor (the lowest
        /// block the plan puts in each column) was tried and is wrong for every shipped
        /// schematic: none has a floor course, so inside a room the lowest block in a column
        /// is the roof, and the rooms were counted as hollows and packed with cobblestone up
        /// to the rafters. A single floor cannot dig a pit either: schematic offsets are
        /// never negative, cuts only happen at or above this course, and fill only below it.
        /// </summary>
        private static int FloorOf(List<(BlockPos Offset, Block Block)> layout)
        {
            int floor = int.MaxValue;
            foreach ((BlockPos o, Block b) in layout)
            {
                if (b != null && b.Id != 0 && o.Y < floor) floor = o.Y;
            }
            return floor == int.MaxValue ? 0 : floor;
        }

        /// <summary>
        /// How many blocks of hollow lie directly under the floor at (x, floorY, z), down to
        /// solid ground or <paramref name="maxFill"/>. Zero, with <paramref name="unseen"/>
        /// set, if the column is not loaded.
        /// </summary>
        private int HollowDepth(int x, int floorY, int z, int maxFill, ref bool unseen)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var pos = new BlockPos(0, 0, 0, 0);
            int depth = 0;
            for (int k = 1; k <= maxFill; k++)
            {
                pos.Set(x, floorY - k, z);
                if (!ba.IsValidPos(pos)) break;
                if (ba.GetChunkAtBlockPos(pos) == null) { unseen = true; return 0; }
                if (!IsHollow(pos)) break;
                depth = k;
            }
            return depth;
        }

        /// <summary>Cobblestone in the village's own rock, or null if the game has none.</summary>
        private Block FillBlock(Village village)
        {
            Block authored = sapi.World.GetBlock(new AssetLocation("game", "cobblestone-granite"));
            return authored == null ? null : MaterialRemap.Localise(sapi.World, authored, village.WoodType, village.RockType);
        }

        /// <summary>Hands back whatever was set aside for fill and not used.</summary>
        private void ReleaseFillReserve(Village village, VillageBuildSite site)
        {
            if (site?.FillReserve == null) return;
            bool any = false;
            foreach (EnumVillageResource r in VillageResources.All)
            {
                int i = (int)r;
                if (i >= site.FillReserve.Length || !(site.FillReserve[i] > 0)) continue;
                village.Ledger.Refund(r, site.FillReserve[i]);
                any = true;
            }
            site.FillReserve = null;
            if (any) RefreshStorehouse(village);
        }

        // --- putting it up ---------------------------------------------------------------

        /// <summary>
        /// Places the next few blocks of a site.
        ///
        /// A slice at a time rather than the whole schematic in one call, because the
        /// point of Phase C is buildings that go up over days while you watch, and
        /// because placing four hundred blocks on one tick is a stall.
        ///
        /// The schematic is placed in full the first time and then revealed: that is not
        /// what happens here. Blocks are placed individually from the packed data in the
        /// schematic's own order, so a half built house is genuinely half built and
        /// breaking it does what breaking it should.
        ///
        /// Returns how many layout positions this call confirmed: written and read back,
        /// or found already standing. Zero means nothing moved and the site's holdup says
        /// why. The site's own cursor only ever advances past a block that is there.
        /// </summary>
        public int PlaceSlice(Village village, VillageBuildSite site, int blocks, FFVillager builder = null)
        {
            if (village == null || site == null || site.State != EnumBuildState.Building) return 0;

            // A player may have claimed the ground since it was sited. Nothing more is
            // cleared, levelled or built on it: the site is let go, refunded for what
            // was never built, before anything below touches a block.
            // Except an upgrade already told to stop once the old building is down: it only
            // takes down the village's own blocks from here, and asks the claim per block.
            if (site.GiveUpOnceDown == null
                && SiteBounds(site, out int cMinX, out int cMinZ, out int cMaxX, out int cMaxZ)
                && !LandClaims.AreaAllows(village, cMinX, cMinZ, cMaxX, cMaxZ))
            {
                ReleaseClaimedGround(village);
                return 0;
            }

            BuildingPlan plan = Buildings?.Get(site.PlanCode);
            if (plan?.Schematic == null)
            {
                Abandon(village, site, "its plan no longer exists");
                return 0;
            }

            // The layout is rebuilt from the world's block registry every startup, so its
            // length can change under a saved site: install a mod, or re-export the
            // schematic, and the cursor now points somewhere else entirely. Left alone
            // that silently marks a third built house finished. Starting over is cheap,
            // because placing a block that is already there costs nothing.
            var layout = plan.LayoutFor(sapi.World, site.Rotation);

            // Asked of the layout this site is actually built from, not of the unturned
            // one. They are the same length in every case that works, and checking the
            // wrong one is the kind of thing that stays harmless until it is not.
            if (layout.Count == 0)
            {
                Abandon(village, site, "its schematic has no blocks in it");
                return 0;
            }

            if (site.LayoutCount != layout.Count)
            {
                FFLog.Village(village, FFLog.Cat.Build, 
                    "{0} at {1} was built against a {2} block layout and this world has {3}. "
                    + "Starting it again from the beginning.",
                    plan.Name, site.Origin, site.LayoutCount, layout.Count);

                // Its own walls from the first attempt are standing. Remember how far it got,
                // so placement may write over its own blocks until it is past that point and
                // a refund does not pay for walls that are still there; and mark it cleared
                // before the cursor drops to zero, or the clearing pass would treat it as a
                // fresh site.
                if (site.Placed > 0)
                {
                    site.Cleared = true;
                    site.PlacedBeforeRestart = Math.Max(site.PlacedBeforeRestart, site.Placed);
                }
                site.Placed = 0;
                site.LayoutCount = layout.Count;
                site.Total = Math.Max(1, layout.Count);
            }

            // What this village builds out of. Asked here rather than at founding
            // because here the ground is loaded by definition, somebody is standing on
            // it, and a survey of unloaded ground confidently answers "air".
            EnsureMaterials(village);

            IBlockAccessor ba = sapi.World.BlockAccessor;
            BlockPos origin = site.Origin;
            int placed = 0;

            // An upgrade takes the old building down first, a few blocks a visit, roof first.
            // Placement then finds its own ground clear rather than stopping on the old walls.
            if (site.ReplacesSiteId != 0)
            {
                int taken = DemolishSlice(village, site, builder, blocks, out bool demolished);
                if (taken > 0) site.BlockedSinceTotalDays = -1;
                if (!demolished || taken > 0) return taken;
                if (site.State != EnumBuildState.Building) return 0;
            }

            // The old building is down and its value credited; now the upgrade is let go,
            // refunded in full since nothing of it was built.
            if (site.GiveUpOnceDown != null)
            {
                // Unless the claim has gone in the meantime: then the ground is the
                // village's again and the upgrade carries on as if nothing had happened.
                if (SiteBounds(site, out int gx0, out int gz0, out int gx1, out int gz1)
                    && LandClaims.AreaAllows(village, gx0, gz0, gx1, gz1))
                {
                    site.GiveUpOnceDown = null;
                    site.Holdup = "";
                }
                else
                {
                    Abandon(village, site, site.GiveUpOnceDown);
                    return 0;
                }
            }

            // Cut back whatever is standing in the way before the first block goes down.
            //
            // A site that already has blocks on the ground is one that predates this pass,
            // and sweeping it would take the half built house apart: its own walls are the
            // thing standing in the footprint. Treat it as cleared and leave it alone.
            if (!site.Cleared)
            {
                if (site.Placed > 0) site.Cleared = true;
                else if (!ClearFootprint(village, plan, site))
                {
                    // Building now would put the house up through whatever is standing in
                    // the part that could not be seen. Wait until it can.
                    site.Holdup = "part of the site is not loaded, so it cannot be cleared yet";
                    return 0;
                }
            }

            // Then level it: cut the hillside out of the rooms and fill the hollows under
            // the floor, a few blocks a visit, before the first course goes down. Not on a
            // site that already has walls up, for the reason the clearing is not.
            if (!site.Terraced)
            {
                if (site.Placed > 0 || site.PlacedBeforeRestart > 0) site.Terraced = true;
                else
                {
                    // The pass keeps the holdup itself: "levelling the site" while it works,
                    // and the reason when it cannot go on.
                    int worked = TerraceSlice(village, site, plan, layout, builder, blocks);
                    if (worked > 0)
                    {
                        site.BlockedSinceTotalDays = -1;
                        return worked;
                    }
                    // Nothing done and not finished: the holdup says why (unloaded ground,
                    // or no fill it could pay for), and the caller stands the builder down.
                    if (!site.Terraced) return 0;
                }
            }

            // Sand and gravel that would fall, given something to rest on before anything
            // more goes on top of it. Every slice, so what the last slice put down is
            // checked before the next course rests on it.
            SettleFalling(village, site, plan, layout, builder);

            HashSet<int> ownBlocks = null;

            while (site.Placed < layout.Count && placed < blocks)
            {
                (BlockPos offset, Block authored) = layout[site.Placed];
                if (authored == null || authored.Id == 0) { site.Placed++; continue; }

                // Every blueprint is hand-built in oak and granite. This is where those
                // become the wood and the rock this village actually stands in, so one
                // exported file is an oak house in an oak wood and a pine house in a
                // pine one. A block with no local equivalent is left as authored, which
                // is a blemish rather than a hole.
                Block block = MaterialRemap.Localise(sapi.World, authored, village.WoodType, village.RockType);

                var at = new BlockPos(origin.X + offset.X, origin.Y + offset.Y, origin.Z + offset.Z, 0);

                // Water and lava live on their own layer. Writing a fluid into the solid
                // layer erases the block placed underneath it a moment earlier, which is
                // how a well ends up as a hole.
                int layer = block.ForFluidsLayer ? BlockLayersAccess.Fluid : BlockLayersAccess.Solid;

                // Siting checked the footprint, but days can pass between siting and this
                // block, and a player can build in that time. Look before writing:
                // SetBlock over a chest removes its block entity and everything in it with
                // no drops, and nothing would ever say so.
                bool valid = ba.IsValidPos(at);

                // A read in a chunk that is not resident answers air, and a write there is
                // a silent no-op (decompiled: BlockAccessorRelaxed.SetBlock returns on a
                // null chunk). Counting that as placed is how a house came to be logged
                // finished with a wall missing. Wait for it instead. Not a reason to give
                // up: it loads when somebody comes near, and the builder is standing here.
                if (valid && ba.GetChunkAtBlockPos(at) == null)
                {
                    if (placed > 0) site.BlockedSinceTotalDays = -1;
                    site.Holdup = "part of the site, at " + at + ", is not loaded";
                    return placed;
                }

                Block there = valid ? ba.GetBlock(at, layer) : null;
                if (there != null && there.Id == block.BlockId)
                {
                    // Already standing, from before a restart. Nothing to do.
                    site.Placed++;
                    placed++;
                    continue;
                }

                if (there == null || !MayPlaceOver(at, there, layer, site, plan, village, ref ownBlocks))
                {
                    if (placed > 0) site.BlockedSinceTotalDays = -1;
                    Obstructed(village, site, at, there);
                    return placed;
                }

                ba.SetBlock(block.BlockId, at, layer);

                // The cursor is a count of blocks that are standing, not of calls made.
                // Read it back, and do not move on from a block that did not take.
                if (ba.GetBlock(at, layer)?.Id != block.BlockId)
                {
                    if (placed > 0) site.BlockedSinceTotalDays = -1;
                    Stuck(village, site, "the " + block.Code?.ToShortString() + " at " + at + " would not stay placed");
                    return placed;
                }

                site.Placed++;
                placed++;
            }

            if (placed > 0) { site.BlockedSinceTotalDays = -1; site.Holdup = ""; }

            if (site.Placed >= layout.Count)
            {
                // And once more over the last course, so nothing the site itself left can
                // fall out of a building already called finished. Never a reason not to finish.
                SettleFalling(village, site, plan, layout, builder);
                Finish(village, site, plan);
            }

            return placed;
        }

        /// <summary>
        /// Whether the block found at a layout position may be written over: air, growth,
        /// terrain, or a block of this same building left over from an earlier attempt
        /// that was restarted, as long as it holds nothing.
        /// </summary>
        private bool MayPlaceOver(
            BlockPos at, Block there, int layer, VillageBuildSite site, BuildingPlan plan, Village village,
            ref HashSet<int> own)
        {
            if (there.Id == 0) return true;

            if (layer == BlockLayersAccess.Fluid) return there.IsLiquid();

            if (MayBuildOver(at, there)) return true;
            if (sapi.World.BlockAccessor.GetBlockEntity(at) != null) return false;

            // A site whose layout changed under it starts again from block zero, and its
            // own walls are then the thing standing in the way. Those are the village's.
            // Only then: a player's plank wall is made of the same planks as the plan.
            if (!site.Restarted) return false;
            if (own == null)
            {
                own = new HashSet<int>();
                foreach ((BlockPos _, Block b) in plan.LayoutFor(sapi.World, site.Rotation))
                {
                    if (b == null) continue;
                    own.Add(MaterialRemap.Localise(sapi.World, b, village.WoodType, village.RockType).BlockId);
                }
            }
            return own.Contains(there.BlockId);
        }

        /// <summary>
        /// Something that is not the village's is standing where the next block goes.
        /// The site stops and says so, and after a couple of days of that it is given up,
        /// because an open site holds the village's build slot and a site that can never
        /// finish would hold it forever.
        /// </summary>
        private void Obstructed(Village village, VillageBuildSite site, BlockPos at, Block there)
        {
            string what = there?.Code?.ToShortString();
            Stuck(village, site, what == null
                ? "the next block at " + at + " is outside the world"
                : "a " + what + " that is not the village's is in the way at " + at);
        }

        /// <summary>
        /// The site cannot place its next block, for a reason that will not go away by
        /// itself. It says why, and after a couple of in-game days of that it is given up.
        /// </summary>
        private static readonly System.Reflection.MethodInfo DoorUpdateHitBoxes =
            typeof(BEBehaviorDoor).GetMethod("UpdateHitBoxes",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        /// <summary>
        /// Rebuilds a placed door's collision boxes from the rotation its tree just gave
        /// it. Decompiled: BEBehaviorDoor builds them in Initialize, which SetBlock runs
        /// while RotateYRad is still 0, and FromTreeAttributes only rebuilds them on the
        /// client. So on the server, where villagers collide, a door turned east or west
        /// kept boxes for a door facing the other way until its chunk reloaded, and its
        /// open panel sat across the doorway. UpdateHitBoxes is protected, hence the
        /// reflection; a missing method only means the old behaviour.
        /// </summary>
        private void RefreshDoorBoxes(BlockEntity be)
        {
            if (DoorUpdateHitBoxes == null) return;
            BEBehaviorDoor door = be?.GetBehavior<BEBehaviorDoor>();
            if (door == null) return;
            try { DoorUpdateHitBoxes.Invoke(door, null); }
            catch (Exception e)
            {
                sapi.Logger.Warning("[F&F] Could not refresh the door at {0}; it may block villagers until its chunk reloads: {1}",
                    be.Pos, e.Message);
            }
        }

        private const string UnreachableHoldup = "the builder cannot reach the site";

        /// <summary>
        /// The builder gave up walking to the site. Counted on the same give-up clock as a
        /// blocked site, so a site nobody can reach is eventually let go rather than
        /// holding the village's build slot for ever with nothing in its holdup.
        /// </summary>
        public void SiteUnreachable(Village village, VillageBuildSite site)
        {
            if (village == null || site == null || !site.IsOpen) return;

            // Its own clock, not the obstruction one. Sharing BlockedSinceTotalDays let a
            // single arrival reset an obstructed site's clock, so a site that was both
            // obstructed and now and then unreachable never reached its give-up time.
            // Session only: a restart gives an unreachable site one more full period.
            double now = sapi.World.Calendar.TotalDays;
            if (!unreachableSince.TryGetValue(site, out double since) || since > now)
            {
                since = now;
                unreachableSince[site] = since;
            }

            double giveUp = FFConfig.Current.Build.ObstructedGiveUpDays;
            if (now - since >= giveUp)
            {
                unreachableSince.Remove(site);
                Abandon(village, site, UnreachableHoldup + ", for " + giveUp.ToString("0.#") + " days");
                return;
            }

            site.Holdup = UnreachableHoldup;
        }

        /// <summary>The builder got there, so an earlier failure to reach it no longer counts.</summary>
        public void SiteReached(VillageBuildSite site)
        {
            if (site == null) return;
            unreachableSince.Remove(site);
            if (site.Holdup == UnreachableHoldup) site.Holdup = "";
        }

        private readonly Dictionary<VillageBuildSite, double> unreachableSince = new Dictionary<VillageBuildSite, double>();

        private void Stuck(Village village, VillageBuildSite site, string why)
        {
            double now = sapi.World.Calendar.TotalDays;
            // Unset, or stamped in the future by a calendar rollback or a restored save,
            // which would otherwise stop the site from ever giving up.
            if (site.BlockedSinceTotalDays < 0 || site.BlockedSinceTotalDays > now) site.BlockedSinceTotalDays = now;

            double giveUp = FFConfig.Current.Build.ObstructedGiveUpDays;
            if (now - site.BlockedSinceTotalDays >= giveUp)
            {
                Abandon(village, site, why + ", for " + giveUp.ToString("0.#") + " days");
                return;
            }

            site.Holdup = why;
        }

        /// <summary>
        /// Cuts back the growth standing inside a building's footprint, once, before the
        /// first block of it is placed.
        ///
        /// Air is filtered out of a layout on purpose: it is not material, nobody pays
        /// for it and a builder does not place it. The cost of that was that building
        /// only ever *added* blocks, so a house sited on a meadow was built through the
        /// tall grass and a house with a sapling in it was built round the tree. Siting
        /// never caught it either, since it samples five columns for height and water and
        /// has no opinion about what is standing on them.
        ///
        /// **Only growth is cut, never ground.** Grass, flowers, bushes, saplings, leaves
        /// and trunks go; soil, sand, gravel and rock are left exactly where they are.
        /// That line matters twice over. It keeps a schematic with no floor course in it
        /// from excavating a pit under its own walls, and it keeps this from quietly
        /// becoming the levelling job, which is <see cref="TerraceSlice"/>: done a block at
        /// a time with the spoil credited and the tool worn, rather than swept for nothing.
        ///
        /// Nothing drops. A village that got a tree's worth of logs every time it cleared
        /// a site would have found the cheapest forestry in the game, and felling trees is
        /// the lumberjack's work and is paid for in axe wear.
        /// </summary>
        private bool ClearFootprint(Village village, BuildingPlan plan, VillageBuildSite site)
        {
            // The flag is set at the end, and only if every column could be seen. It used
            // to be the first statement here, so a footprint partly in an unloaded chunk
            // read air there, cut nothing, and was marked cleared for good: the house then
            // went up through the grass at chunk boundaries.
            bool unseen = false;

            IBlockAccessor ba = sapi.World.BlockAccessor;
            BlockPos origin = site.Origin;

            int w = Math.Max(1, plan.SizeXFor(sapi.World, site.Rotation));
            int d = Math.Max(1, plan.SizeZFor(sapi.World, site.Rotation));
            int h = Math.Max(1, plan.SizeY);

            var pos = new BlockPos(0, 0, 0, 0);

            // The trees first, while their trunks are still standing to be found from.
            int cut = ClearCanopies(village, plan, site, w, d, h);

            for (int dx = 0; dx < w; dx++)
            {
                for (int dz = 0; dz < d; dz++)
                {
                    for (int dy = 0; dy < h; dy++)
                    {
                        pos.Set(origin.X + dx, origin.Y + dy, origin.Z + dz);
                        if (!ba.IsValidPos(pos)) continue;
                        if (ba.GetChunkAtBlockPos(pos) == null) { unseen = true; continue; }

                        Block b = ba.GetBlock(pos);
                        if (!IsGrowth(pos, b)) continue;

                        ba.SetBlock(0, pos);
                        cut++;
                    }
                }
            }

            if (cut > 0)
            {
                sapi.Logger.VerboseDebug(
                    "[F&F] Cleared {0} block(s) of growth from the {1} site at {2}.",
                    cut, plan.Name, origin);
            }

            if (unseen) return false;

            site.Cleared = true;
            return true;
        }

        // --- levelling the site (C5) --------------------------------------------------------

        private const string LevellingHoldup = "levelling the site";

        /// <summary>
        /// Levels a building's footprint a few blocks at a time, before its first course:
        /// cuts the natural ground standing inside the building above its floor, top down,
        /// and fills the hollows under the floor with the village's own cobblestone.
        /// Returns how many blocks it cut or filled this call. Sets
        /// <see cref="VillageBuildSite.Terraced"/> only when a whole pass found nothing left
        /// to do and could see every block it had to look at.
        ///
        /// Sites are placed from their lowest corner, so on a slope the high side has
        /// hillside standing up to the flatness tolerance into the rooms, and the house was
        /// built round it: earth inside the walls. That was always meant to be this job.
        ///
        /// **What is cut** is natural soil, sand and gravel by code (<see cref="CompatLists.IsOverburden"/>,
        /// the allowlist the workings use), with no block entity, and only above the floor:
        /// every position over the building's lowest course, plus the lowest course's own
        /// positions where the plan puts a block. Ground at floor level where the plan puts
        /// nothing is the floor, and is left. Rock, ice, ore and anything not on the list
        /// stay, which keeps a shovel from doing a quarry's work; so does anything harder
        /// than the builder's tool. The spoil is valued exactly as a digger's delivery is,
        /// by the resource table, and the tool wears once per block. What the village has
        /// no use for is dropped where it was cut rather than deleted.
        ///
        /// **What is filled** is air or loose growth directly under the floor, in the
        /// footprint's own columns, down to solid ground or the flatness tolerance plus one,
        /// from the bottom up. Each block is paid for at the price any schematic block is
        /// priced at. A village that cannot pay stalls with the shortfall in the holdup and
        /// eventually gives the site up, refunded, like any stuck site. Water is never
        /// filled. Cobblestone is a built block by code, so nothing cuts it afterwards.
        ///
        /// Abstract the way placement is: the builder works it from where they stand to
        /// build, and the spoil goes into the ledger without being carried, as placement
        /// takes its material out of the ledger without being carried.
        /// </summary>
        private int TerraceSlice(
            Village village, VillageBuildSite site, BuildingPlan plan,
            List<(BlockPos Offset, Block Block)> layout, FFVillager builder, int budget)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            BlockPos origin = site.Origin;
            int w = Math.Max(1, plan.SizeXFor(sapi.World, site.Rotation));
            int d = Math.Max(1, plan.SizeZFor(sapi.World, site.Rotation));
            int h = Math.Max(1, plan.SizeY);
            int maxFill = Math.Max(1, FFConfig.Current.Build.FlatnessTolerance + 1);
            budget = Math.Max(1, budget);

            int floor = FloorOf(layout);
            var own = new HashSet<(int, int, int)>();
            foreach ((BlockPos o, Block b) in layout)
            {
                if (b != null && b.Id != 0) own.Add((o.X, o.Y, o.Z));
            }

            ResourceTable table = sapi.ModLoader.GetModSystem<ResourceTable>();
            int toolTier = builder?.ToolTier ?? 0;
            var pos = new BlockPos(0, 0, 0, 0);
            bool unseen = false;
            int worked = 0, left = 0;
            bool ledgerMoved = false;

            try
            {
                // Cut, a whole layer at a time from the top, so nothing is ever dug out
                // from under something still standing.
                for (int dy = h - 1; dy >= floor; dy--)
                {
                    for (int dx = 0; dx < w; dx++)
                    {
                        for (int dz = 0; dz < d; dz++)
                        {
                            if (dy == floor && !own.Contains((dx, dy, dz))) continue;

                            pos.Set(origin.X + dx, origin.Y + dy, origin.Z + dz);
                            if (!ba.IsValidPos(pos)) continue;
                            if (ba.GetChunkAtBlockPos(pos) == null) { unseen = true; continue; }

                            Block b = ba.GetBlock(pos);
                            if (!IsTerraceSpoil(pos, b)) continue;

                            if (SafeDrops.Throws(b) || b.GetRequiredMiningTier(sapi.World, pos) > toolTier)
                            {
                                left++;
                                continue;
                            }

                            if (worked >= budget) { site.Holdup = LevellingHoldup; return worked; }

                            if (!CutSpoil(village, pos, b, builder, table))
                            {
                                if (worked == 0) Stuck(village, site, "the " + b.Code?.ToShortString() + " at " + pos + " would not come out");
                                else site.Holdup = LevellingHoldup;
                                return worked;
                            }
                            worked++;
                            ledgerMoved = true;
                        }
                    }
                }

                // Fill, column by column, from the bottom of each hollow up.
                Block fill = null;
                for (int dx = 0; dx < w; dx++)
                {
                    for (int dz = 0; dz < d; dz++)
                    {
                        // The same count the payment reserved for.
                        int depth = HollowDepth(origin.X + dx, origin.Y + floor, origin.Z + dz, maxFill, ref unseen);

                        for (int k = depth; k >= 1; k--)
                        {
                            if (worked >= budget) { site.Holdup = LevellingHoldup; return worked; }

                            pos.Set(origin.X + dx, origin.Y + floor - k, origin.Z + dz);
                            if (!TryFill(village, site, pos, ref fill, out string why))
                            {
                                if (worked == 0) Stuck(village, site, why);
                                else site.Holdup = why;
                                return worked;
                            }
                            worked++;
                            ledgerMoved = true;
                        }
                    }
                }
            }
            finally
            {
                if (ledgerMoved) RefreshStorehouse(village);
            }

            if (unseen)
            {
                site.Holdup = "part of the site is not loaded, so it cannot be levelled yet";
                return worked;
            }

            site.Terraced = true;
            if (site.Holdup == LevellingHoldup) site.Holdup = "";
            if (left > 0)
            {
                sapi.Logger.VerboseDebug(
                    "[F&F] Levelled the {0} site at {1}, leaving {2} block(s) of ground too hard for the builder's tool.",
                    plan.Name, origin, left);
            }
            return worked;
        }

        // --- sand and gravel ------------------------------------------------------------------

        /// <summary>Sites already told about a falling block of their own over designed air, this session.</summary>
        private readonly HashSet<VillageBuildSite> warnedOwnFalling = new HashSet<VillageBuildSite>();

        /// <summary>Sites already told that a falling block could not be shored up, this session.</summary>
        private readonly HashSet<VillageBuildSite> warnedUnshored = new HashSet<VillageBuildSite>();

        /// <summary>How far above the building's own height a falling block is looked for.</summary>
        private const int FallingHeadroomBlocks = 2;

        /// <summary>
        /// Finds the sand, gravel and snow in the building's volume, the two courses over it
        /// and the ground just under it that the game would let fall, and gives each
        /// something to rest on where it can. **Best effort, and never a reason to stop.**
        /// A sand block four rows under the floor over a cave is worldgen's, would only fall
        /// if something beside it changed, and is no reason to abandon a house: an earlier
        /// version marked the site stuck when it could not pay for that fill, and a fully
        /// built house was given up at its last step with no refund and no furniture. The
        /// fill the floor itself needs is reserved at payment and laid by the levelling
        /// pass, which is the one place a failed fill holds a site up.
        ///
        /// Sand and gravel carry the game's UnstableFalling behaviour, and the build writes
        /// blocks with SetBlock, which fires neither the placement nor the neighbour hook
        /// that behaviour listens on. So a sand block left over a hollow passed the
        /// read-back, stayed hanging, and fell the first time anything beside it changed.
        /// Asked before each slice of placing and again before the site is called finished.
        ///
        /// **Only ground**: natural soil, sand and gravel by code, and snow blocks. The
        /// behaviour is on some forty vanilla blocktypes, among them vessels, anvils and a
        /// chandelier hanging from a ceiling the plan has not placed yet, and none of those
        /// is the site's ground.
        ///
        /// **The test is the engine's, read from the 1.22.7 assembly**
        /// (BlockBehaviorUnstableFalling.TryFalling): nothing falls unless the world's
        /// allowFallingBlocks is on; a block falls when it is not attached
        /// (the behaviour's own IsAttached) and the block under it has a replaceable value
        /// over 6000, or, for a block that falls sideways, when a side and the block under
        /// that side are both 6000 or more. The sideways roll is treated as certain.
        ///
        /// What is done about one: under the floor, the hollow beneath it is filled with
        /// cobblestone, as levelling fills, from the reserve and then the stores. Anywhere
        /// else in the footprint, natural spoil is cut and credited, as levelling cuts. A block of the building's own over a position
        /// the plan has yet to place is left, since that block is coming. A block of the
        /// building's own over air the plan means to leave is a fault in the blueprint and is
        /// logged once. A sideways hollow is filled only within a block of the footprint.
        /// Nothing a player placed is cut, and nothing is filled but air and loose growth.
        /// </summary>
        private void SettleFalling(
            Village village, VillageBuildSite site, BuildingPlan plan,
            List<(BlockPos Offset, Block Block)> layout, FFVillager builder)
        {
            long t0 = DevStats.BuildSettle.Begin();
            try { SettleFallingUntimed(village, site, plan, layout, builder); }
            finally { DevStats.BuildSettle.End(t0); }
        }

        private void SettleFallingUntimed(
            Village village, VillageBuildSite site, BuildingPlan plan,
            List<(BlockPos Offset, Block Block)> layout, FFVillager builder)
        {
            if (!sapi.World.Config.GetBool("allowFallingBlocks")) return;

            IBlockAccessor ba = sapi.World.BlockAccessor;
            BlockPos origin = site.Origin;
            int w = Math.Max(1, plan.SizeXFor(sapi.World, site.Rotation));
            int d = Math.Max(1, plan.SizeZFor(sapi.World, site.Rotation));
            int h = Math.Max(1, plan.SizeY);
            int under = Math.Max(1, FFConfig.Current.Build.FlatnessTolerance + 1) + 1;

            int floor = FloorOf(layout);
            var own = new HashSet<(int, int, int)>();
            foreach ((BlockPos o, Block b) in layout)
            {
                if (b != null && b.Id != 0) own.Add((o.X, o.Y, o.Z));
            }

            // The layout positions not yet placed, which are coming whatever is under them.
            var pending = new HashSet<(int, int, int)>();
            for (int i = Math.Max(0, site.Placed); i < layout.Count; i++)
            {
                (BlockPos o, Block b) = layout[i];
                if (b != null && b.Id != 0) pending.Add((o.X, o.Y, o.Z));
            }

            ResourceTable table = null;
            Block fill = null;
            var pos = new BlockPos(0, 0, 0, 0);
            var below = new BlockPos(0, 0, 0, 0);
            bool ledgerMoved = false;

            try
            {
                for (int dy = floor - under; dy < h + FallingHeadroomBlocks; dy++)
                {
                    for (int dx = 0; dx < w; dx++)
                    {
                        for (int dz = 0; dz < d; dz++)
                        {
                            pos.Set(origin.X + dx, origin.Y + dy, origin.Z + dz);
                            if (!ba.IsValidPos(pos) || ba.GetChunkAtBlockPos(pos) == null) continue;

                            Block b = ba.GetBlock(pos);
                            if (b == null || b.Id == 0) continue;
                            if (!CompatLists.IsOverburden(b)
                                && !string.Equals(b.FirstCodePart(), "snowblock", StringComparison.OrdinalIgnoreCase)) continue;

                            var falling = b.GetBehavior<BlockBehaviorUnstableFalling>();
                            if (falling == null) continue;

                            if (!WouldFall(ba, pos, falling, out BlockPos sideways)) continue;

                            below.Set(pos.X, pos.Y - 1, pos.Z);
                            if (sideways != null) below.Set(sideways.X, sideways.Y - 1, sideways.Z);

                            int bdx = below.X - origin.X, bdy = below.Y - origin.Y, bdz = below.Z - origin.Z;

                            bool belowIsUnderFloor = bdy < floor;

                            // Under the floor: fill it if it can be filled, and otherwise leave
                            // it. Never cut it, which would open a hole through the floor down to
                            // whatever is under it (water, or ground not loaded).
                            if (belowIsUnderFloor)
                            {
                                string why = "there is water or unloaded ground under it";
                                if (ba.GetChunkAtBlockPos(below) != null && IsHollow(below)
                                    && TryFill(village, site, below, ref fill, out why))
                                {
                                    ledgerMoved = true;
                                }
                                else if (warnedUnshored.Add(site))
                                {
                                    sapi.Logger.Notification(
                                        "[F&F] The {0} at {1} under the {2} site may fall later: {3}.",
                                        b.Code?.ToShortString(), pos, plan.Name, why);
                                }
                                continue;
                            }

                            if (pending.Contains((bdx, bdy, bdz))) continue;

                            // A block of the building's own, already placed, is never cut:
                            // the village paid for it and the cursor has gone past it, so
                            // cutting it would leave a hole nothing comes back for and hand
                            // its price back as spoil. On a site started again from block
                            // zero, the first attempt's walls stand at positions the cursor
                            // has not reached yet, so every position of the plan counts.
                            bool ownPlaced = own.Contains((dx, dy, dz))
                                && (!pending.Contains((dx, dy, dz)) || site.Restarted);

                            if (!ownPlaced && dy > floor && IsTerraceSpoil(pos, b)
                                && !SafeDrops.Throws(b)
                                && b.GetRequiredMiningTier(sapi.World, pos) <= (builder?.ToolTier ?? 0))
                            {
                                table ??= sapi.ModLoader.GetModSystem<ResourceTable>();
                                if (CutSpoil(village, pos, b, builder, table)) { ledgerMoved = true; continue; }
                            }

                            if (ownPlaced)
                            {
                                if (warnedOwnFalling.Add(site))
                                {
                                    sapi.Logger.Warning(
                                        "[F&F] The {0} blueprint has a {1} at {2} with nothing under it; it will fall when "
                                        + "anything next to it changes. Re-export it with support under that block.",
                                        plan.Code, b.Code?.ToShortString(), pos);
                                }
                                continue;
                            }

                            sapi.Logger.VerboseDebug(
                                "[F&F] The {0} at {1} on the {2} site would fall and nothing here may support it.",
                                b.Code?.ToShortString(), pos, plan.Name);
                        }
                    }
                }
            }
            finally
            {
                if (ledgerMoved) RefreshStorehouse(village);
            }
        }

        /// <summary>
        /// The engine's own fall test for one block, without the dice. When the reason is a
        /// sideways slide, <paramref name="sideways"/> is the side position it would slide
        /// into; otherwise null and the block falls straight down.
        /// </summary>
        private static bool WouldFall(IBlockAccessor ba, BlockPos pos, BlockBehaviorUnstableFalling falling, out BlockPos sideways)
        {
            sideways = null;

            if (!falling.fallSideways && falling.IsAttached(ba, pos)) return false;

            Block under = ba.GetBlock(new BlockPos(pos.X, pos.Y - 1, pos.Z, pos.dimension));
            if (under != null && under.Replaceable > 6000) return true;
            if (!falling.fallSideways) return false;

            foreach (BlockFacing face in BlockFacing.HORIZONTALS)
            {
                var side = new BlockPos(pos.X + face.Normali.X, pos.Y, pos.Z + face.Normali.Z, pos.dimension);
                Block s = ba.GetBlockOrNull(side.X, side.Y, side.Z);
                if (s == null || s.Replaceable < 6000) continue;
                Block sb = ba.GetBlockOrNull(side.X, side.Y - 1, side.Z);
                if (sb == null || sb.Replaceable < 6000) continue;
                sideways = side;
                return true;
            }
            return false;
        }

        /// <summary>Natural soil, sand or gravel that holds nothing: what levelling may cut.</summary>
        private bool IsTerraceSpoil(BlockPos pos, Block b)
        {
            if (b == null || b.Id == 0) return false;
            if (!CompatLists.IsOverburden(b)) return false;
            return sapi.World.BlockAccessor.GetBlockEntity(pos) == null;
        }

        /// <summary>
        /// Empty space a fill may go into: air, or loose growth that is not a tree, with
        /// no liquid in it. Anything else is ground, or somebody's, and ends the hollow.
        /// </summary>
        private bool IsHollow(BlockPos pos)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            Block fluid = ba.GetBlock(pos, BlockLayersAccess.Fluid);
            if (fluid != null && fluid.Id != 0) return false;

            Block b = ba.GetBlock(pos, BlockLayersAccess.Solid);
            if (b == null) return false;
            if (b.Id == 0) return true;
            return IsGrowth(pos, b) && !MaterialRemap.IsGrownTrunk(b)
                && b.BlockMaterial != EnumBlockMaterial.Leaves;
        }

        /// <summary>
        /// Takes one block of spoil out and credits what it gives to the ledger. False when
        /// it would not come out, with nothing credited.
        /// </summary>
        private bool CutSpoil(Village village, BlockPos pos, Block b, FFVillager builder, ResourceTable table)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;

            // Never out of claimed ground. Every caller works inside a footprint siting
            // and PlaceSlice have already checked, so this only matters if one ever does not.
            if (!LandClaims.Allows(village, pos)) return false;

            // Asked before the block goes, as the digger does: the drop table needs the
            // block standing.
            ItemStack[] drops = SafeDrops.Of(b, sapi.World, pos) ?? Array.Empty<ItemStack>();

            ba.SetBlock(0, pos);
            if ((ba.GetBlock(pos)?.Id ?? -1) != 0) return false;

            WearHeldTool(builder);

            foreach (ItemStack drop in drops)
            {
                if (drop == null || drop.StackSize <= 0) continue;

                EnumVillageResource? pool = table?.Classify(drop);
                float value = pool == null ? 0 : table.ValueOf(drop);
                if (pool != null && value > 0 && !float.IsInfinity(value))
                {
                    village.Ledger.Deposit(pool.Value, value, drop.Collectible?.Code?.ToShortString());
                }
                else
                {
                    // At the builder's feet, outside the footprint, rather than where it
                    // was cut, where the walls would go up over it.
                    Vec3d at = builder != null ? builder.Pos.XYZ.AddCopy(0, 0.5, 0) : pos.ToVec3d().Add(0.5, 0.5, 0.5);
                    sapi.World.SpawnItemEntity(drop, at);
                }
            }
            return true;
        }

        /// <summary>
        /// Pays for one block of fill and puts it in. False, with nothing taken, when there
        /// is no fill block, nothing can price it, the village cannot pay, or it would not
        /// stay placed; the reason is in <paramref name="why"/>.
        /// </summary>
        private bool TryFill(Village village, VillageBuildSite site, BlockPos pos, ref Block fill, out string why)
        {
            why = null;
            IBlockAccessor ba = sapi.World.BlockAccessor;

            // Never into claimed ground. A sideways slide in the settling pass can ask for
            // the block next to the footprint, which may be a player's.
            if (!LandClaims.Allows(village, pos))
            {
                why = "the ground at " + pos + " is claimed land";
                return false;
            }

            // Authored granite, turned into the village's own rock the way a blueprint is.
            fill ??= FillBlock(village);
            if (fill == null)
            {
                why = "there is no cobblestone in this game to fill under the floor with";
                return false;
            }

            BuildingCatalogue catalogue = Buildings;
            if (catalogue == null || !catalogue.PriceOf(fill, out EnumVillageResource pool, out float value))
            {
                why = "nothing could put a price on the " + fill.Code?.ToShortString() + " to fill under the floor with";
                return false;
            }

            // From what was set aside at payment first, then from the stores. The reserve
            // is a count of the hollows when the site was paid for; the world can change
            // after that, and a hollow it did not count is paid for as it comes.
            int i = (int)pool;
            bool fromReserve = value > 0 && site.FillReserve != null && i < site.FillReserve.Length
                && site.FillReserve[i] + 0.001f >= value;

            if (fromReserve) site.FillReserve[i] = Math.Max(0, site.FillReserve[i] - value);
            else if (!village.Ledger.Withdraw(pool, value))
            {
                why = "short " + value.ToString("0.#") + " " + pool.ToString().ToLowerInvariant()
                    + " to fill under the floor";
                return false;
            }

            ba.SetBlock(fill.BlockId, pos);
            if (ba.GetBlock(pos)?.Id != fill.BlockId)
            {
                if (fromReserve) site.FillReserve[i] += value;
                else village.Ledger.Refund(pool, value);
                why = "the fill at " + pos + " would not stay placed";
                return false;
            }
            return true;
        }

        /// <summary>
        /// A block's worth of wear on whatever the builder holds, if it is something that
        /// breaking blocks wears. The same rule as the work loop's WearTool.
        /// </summary>
        private void WearHeldTool(FFVillager builder)
        {
            ItemSlot slot = builder?.RightHandItemSlot;
            if (slot?.Itemstack?.Collectible == null) return;
            if (slot.Itemstack.Collectible.GetDamagedBy(slot) is not EnumItemDamageSource[] by) return;
            if (Array.IndexOf(by, EnumItemDamageSource.BlockBreaking) < 0) return;

            slot.Itemstack.Collectible.DamageItem(sapi.World, builder, slot, 1);
            builder.RefreshHands();
        }

        /// <summary>How far past the footprint, sideways, a cleared tree's canopy is taken down.</summary>
        private const int CanopyReachBlocks = 4;

        /// <summary>How far above the building's own height a cleared tree's canopy is taken down.</summary>
        private const int CanopyHeadroomBlocks = 8;

        private ItemAxe anyAxe;
        private bool axeLooked;

        /// <summary>
        /// Any axe the game knows. FindTree is an instance method of ItemAxe that reads
        /// nothing of the instance, so whichever axe comes first will do; a world with no
        /// axe item at all gets no canopy clearing, which is the old behaviour.
        /// </summary>
        private ItemAxe AnyAxe()
        {
            if (axeLooked) return anyAxe;
            axeLooked = true;
            foreach (Item item in sapi.World.Items)
            {
                if (item is ItemAxe axe && item.Code != null) { anyAxe = axe; break; }
            }
            if (anyAxe == null)
            {
                sapi.Logger.Warning("[F&F] No axe item is loaded, so a tree cut out of a building site leaves its canopy.");
            }
            return anyAxe;
        }

        /// <summary>
        /// Takes down the rest of any tree whose trunk stands in the footprint: the part of
        /// its trunk above the building, and its leaves. Returns how many blocks went.
        ///
        /// The clearing pass cuts only inside the building's volume, and cuts with SetBlock,
        /// which does not push the log's testForDecay event, so a short tree whose trunk was
        /// cleared kept its canopy floating over the roof for good. Siting refuses a trunk
        /// that carries on above the roof; this is the canopy that hangs over it anyway.
        ///
        /// **What counts as the tree is the game's answer, not ours.** The axe's own
        /// FindTree, which is what a felling swing takes: the trunk blocks of one felling
        /// group joined to the start inside an upward cone, and the one leaf group most of
        /// them touch. Bounded: nothing further than <see cref="CanopyReachBlocks"/> outside
        /// the footprint or <see cref="CanopyHeadroomBlocks"/> above the building is taken.
        ///
        /// **Only this tree.** FindTree treats a second tree of the same species whose trunk
        /// touches the cone as part of the same tree. A trunk block outside the footprint is
        /// never cut here; when the tree has one, its canopy is held up by that trunk rather
        /// than floating, so only the leaves over the footprint itself are taken.
        ///
        /// Nothing drops, for the reason the rest of the clearing drops nothing.
        /// </summary>
        private int ClearCanopies(Village village, BuildingPlan plan, VillageBuildSite site, int w, int d, int h)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            BlockPos origin = site.Origin;
            var pos = new BlockPos(0, 0, 0, 0);
            HashSet<BlockPos> done = null;
            int cut = 0;

            for (int dx = 0; dx < w; dx++)
            {
                for (int dz = 0; dz < d; dz++)
                {
                    // The lowest trunk block in the column, because the felling cone never
                    // reaches below where it starts.
                    BlockPos start = null;
                    for (int dy = 0; dy < h; dy++)
                    {
                        pos.Set(origin.X + dx, origin.Y + dy, origin.Z + dz);
                        if (!ba.IsValidPos(pos) || ba.GetChunkAtBlockPos(pos) == null) continue;
                        Block b = ba.GetBlock(pos);
                        if (!MaterialRemap.IsGrownTrunk(b) || !IsGrowth(pos, b)) continue;
                        start = pos.Copy();
                        break;
                    }
                    if (start == null || (done != null && done.Contains(start))) continue;

                    ItemAxe axe = AnyAxe();
                    if (axe == null) return cut;

                    Stack<BlockPos> tree;
                    try { tree = axe.FindTree(sapi.World, start, out _, out _); }
                    catch (Exception e)
                    {
                        sapi.Logger.Warning("[F&F] Could not trace the tree at {0} on the {1} site: {2}",
                            start, plan.Name, e.Message);
                        continue;
                    }
                    if (tree == null || tree.Count == 0) continue;

                    done ??= new HashSet<BlockPos>();
                    var parts = new List<(BlockPos at, Block block)>(tree.Count);
                    bool trunkOutside = false;

                    foreach (BlockPos p in tree)
                    {
                        done.Add(p);
                        if (!ba.IsValidPos(p) || ba.GetChunkAtBlockPos(p) == null) continue;
                        Block b = ba.GetBlock(p);
                        bool inside = p.X >= origin.X && p.X < origin.X + w && p.Z >= origin.Z && p.Z < origin.Z + d;
                        if (MaterialRemap.IsGrownTrunk(b) && !inside) trunkOutside = true;
                        parts.Add((p, b));
                    }

                    foreach ((BlockPos p, Block b) in parts)
                    {
                        bool inside = p.X >= origin.X && p.X < origin.X + w && p.Z >= origin.Z && p.Z < origin.Z + d;

                        if (p.Y < origin.Y || p.Y > origin.Y + h + CanopyHeadroomBlocks) continue;
                        if (p.X < origin.X - CanopyReachBlocks || p.X >= origin.X + w + CanopyReachBlocks) continue;
                        if (p.Z < origin.Z - CanopyReachBlocks || p.Z >= origin.Z + d + CanopyReachBlocks) continue;

                        // Never anything with a block entity or anything placed: IsGrowth
                        // says no to both.
                        if (!IsGrowth(p, b)) continue;

                        // And never past the claim: a site on the claim edge would otherwise
                        // reach into ground beyond the village's own, which belongs to the player.
                        if (!inside && !village.Contains(p)) continue;

                        // Nor into a player's land claim, inside the footprint or out.
                        if (!LandClaims.Allows(village, p)) continue;

                        bool leaf = b.BlockMaterial == EnumBlockMaterial.Leaves;
                        bool trunk = MaterialRemap.IsGrownTrunk(b);
                        if (trunk && !inside) continue;
                        if (leaf && !inside && trunkOutside) continue;
                        if (!leaf && !trunk) continue;

                        ba.SetBlock(0, p);
                        cut++;
                    }
                }
            }

            return cut;
        }

        /// <summary>
        /// Whether a block is something growing rather than something the ground is made
        /// of, or something somebody put there. Deliberately narrow: everything it does
        /// not recognise is left alone.
        ///
        /// **`EnumBlockMaterial.Wood` is not the test for a tree.** It also covers chests,
        /// crates, barrels, doors, ladders, beds, fences, signs and toolracks, and the
        /// village's own storehouse. Taking the material at its word meant a site that
        /// happened to be queued over a player's cabin swept the cabin, which is the
        /// opposite of the rule this whole mod is built round. Only trunks qualify, and
        /// they are named as trunks.
        ///
        /// **And "named as a trunk" means grown, not placed.** `log-placed-*` is the block a
        /// player builds a cabin from, and it starts with "log" exactly as a trunk does, so
        /// a prefix test on "log" swept log cabins. Every trunk block in 1.22.7 carries a
        /// `type` variant of grown or placed, and only the grown one is taken. The same
        /// goes for leaves (`leaves-placed-*` is decoration) and for Plant, which is crops
        /// and hay bales as well as grass: Plant is an allow list of wild things by first
        /// code part, because a crop has no block entity and a player's wheat would
        /// otherwise vanish with no drop.
        /// </summary>
        private bool IsGrowth(BlockPos pos, Block b)
        {
            if (b == null || b.Id == 0) return false;
            if (b.IsLiquid()) return false;

            string path = b.Code?.Path;
            if (path == null) return false;

            // The one exception to the rule below. A resin-bearing trunk in a standing pine
            // or acacia carries a block entity for its resin, which is the tree's own state
            // and nobody's property, and refusing it refused every site with such a pine
            // in it. Only the grown resin logs; nothing a player places has this code.
            if (path.StartsWith("log-resin", StringComparison.OrdinalIgnoreCase)) return true;

            // Anything with a block entity is holding state somebody cares about: stored
            // items, a village's ledger crate, a bed somebody sleeps in. Never.
            // Except a wild plant's Transient one, which is only its clock for growing back:
            // grass cut by a forager or grazed by an animal is `tallgrass-eaten-free`, and
            // refusing it as built refused every site with a cut tuft in it for 200 in-game
            // hours, longer below 8 degrees. The siting scan (ReadCover) already allows it.
            BlockEntity be = sapi.World.BlockAccessor.GetBlockEntity(pos);
            if (be != null)
            {
                bool regrowing = be is BlockEntityTransient
                              && b.BlockMaterial == EnumBlockMaterial.Plant
                              && CompatLists.WildPlants.Contains(b.FirstCodePart());
                if (!regrowing) return false;
            }

            switch (b.BlockMaterial)
            {
                case EnumBlockMaterial.Plant:
                    // Wild things only. Not on this list, and so left alone: crop, deadcrop,
                    // hay, pumpkin, cropprop, pineapple, and anything a mod adds.
                    return CompatLists.WildPlants.Contains(b.FirstCodePart());

                case EnumBlockMaterial.Leaves:
                    // leaves-placed, leavesbranchy-placed, leavesnarrow-placed,
                    // bambooleaves-placed: all somebody's decoration.
                    return path.IndexOf("-placed", StringComparison.OrdinalIgnoreCase) < 0;

                case EnumBlockMaterial.Wood:
                    // A grown trunk, and nothing else made of wood.
                    return MaterialRemap.IsGrownTrunk(b);
            }

            // Snow layers and the loose cover the engine itself places straight through:
            // Block.IsReplacableBy answers true for anything at 6000 or above being
            // replaced by a block with a lower number, which is every solid block. So a
            // player placing a block here would erase this too, with no drop. Soil, sand,
            // gravel and stone all sit well below this line and are never touched.
            return b.Replaceable >= 6000;
        }

        // The wild plant list (first code parts of the Plant-material blocks worldgen
        // scatters and nobody plants on purpose) lives in config/compat.json, read by
        // CompatLists, so a mod adding its own wild plants can extend it. A sapling is on
        // it although a player can plant one, because there is no telling the two apart
        // and a sapling costs a player one seed.

        private void Finish(Village village, VillageBuildSite site, BuildingPlan plan)
        {
            // Block entities and decor come last, in one go. They are not blocks in the
            // packed grid and there is no sensible way to reveal a chest one plank at a
            // time, so a finished building gets its furniture when it is finished.
            //
            // **Done is set after this, never before.** It used to be the first thing this
            // did, and the fittings sat in a try/catch that logged and fell through to
            // "finished", so a house whose chests and beds never went in read as Done with
            // no holdup and nothing came back for them.
            string trouble = PlaceFittings(village, site, plan);

            // The fill is all in by now, so what was set aside and not used goes back.
            ReleaseFillReserve(village, site);

            site.State = EnumBuildState.Done;
            site.BuilderEntityId = 0;
            site.BlockedSinceTotalDays = -1;
            site.Holdup = trouble ?? "";

            if (trouble == null)
            {
                FFLog.Village(village, FFLog.Cat.Build, "{0} finished a {1} at {2}.", village.Name, plan.Name, site.Origin);
            }
            else
            {
                sapi.Logger.Warning(
                    "[F&F] {0} finished the walls of a {1} at {2}, but {3}.",
                    village.Name, plan.Name, site.Origin, trouble);
            }

            // A new building almost certainly contains beds or a workstation, and the
            // facility scan is the only thing that knows about them.
            ScanFacilities(village);
        }

        /// <summary>
        /// Puts in a finished building's decor and block entities, then checks every
        /// fitting has a block entity to sit in. Returns null when all of them do, or what
        /// went wrong, in words, for the site's holdup and the log.
        ///
        /// **What that check cannot see**, decompiled rather than assumed: on this accessor
        /// the block entity already exists before the engine imports anything into it,
        /// because placing the block spawned it, and when the import is refused (a class
        /// or block-type mismatch) the engine logs "Could not import block entity data"
        /// and moves on. So a chest that went in empty of its configured data still counts
        /// as present here. The engine's own warning in the server log is the only record
        /// of that, and it is worth searching for when a finished house looks wrong.
        ///
        /// Things a blueprint can carry that are deliberately not handed out. **Entities**
        /// are dropped from the copy before placing: a schematic exported with a dropped
        /// item, an armour stand or an animal in the selection would otherwise mint a fresh
        /// one with every house. **Inventories** are emptied after placing, for containers
        /// and tool racks (the rack keeps its own inventory outside the container
        /// interface). **Item piles** are removed outright, since a pile is nothing but its
        /// items. A block entity that stores items some other way is not covered, and a
        /// blueprint should still be exported with its furniture empty.
        /// </summary>
        private string PlaceFittings(Village village, VillageBuildSite site, BuildingPlan plan)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            BlockSchematic turned;

            try
            {
                // Always a clone: the turned schematic is cached on the plan and shared by
                // every village, and this changes its code table and its entity list.
                BlockSchematic source = plan.SchematicFor(sapi.World, site.Rotation);
                turned = source.ClonePacked();
                turned.Entities = new List<string>();

                // The fittings go through the schematic's own block code table, so the
                // trim and the furniture only follow the walls into the local materials
                // if that table is localised too.
                if (!MaterialRemap.IsAuthored(village.WoodType, village.RockType))
                {
                    turned.BlockCodes = MaterialRemap.LocaliseCodes(
                        sapi.World, source.BlockCodes, village.WoodType, village.RockType);
                }

                turned.PlaceDecors(ba, site.Origin);
                turned.PlaceEntitiesAndBlockEntities(
                    ba, sapi.World, site.Origin,
                    turned.BlockCodes, turned.ItemCodes,
                    false, null, 0, null, true);
            }
            catch (Exception e)
            {
                return "placing its fittings threw: " + e.Message;
            }

            int expected = 0, missing = 0, piles = 0;
            var pos = new BlockPos(0, 0, 0, 0);
            BlockPos origin = site.Origin;

            foreach (uint key in turned.BlockEntities.Keys)
            {
                // The same unpacking the engine uses for these keys.
                int x = (int)(key & 0x3FF);
                int y = (int)((key >> 20) & 0x3FF);
                int z = (int)((key >> 10) & 0x3FF);
                pos.Set(origin.X + x, origin.Y + y, origin.Z + z);
                if (!ba.IsValidPos(pos)) continue;

                expected++;
                BlockEntity be = ba.GetBlockEntity(pos);
                if (be == null) { missing++; continue; }

                RefreshDoorBoxes(be);

                // A pile of items is nothing but the items, so there is no emptying it:
                // the pile goes. Otherwise a blueprint with a firewood stack or an ingot
                // pile in it hands out that stack with every house, unpriced. Ground storage
                // is the same thing, and emptied it would linger as an empty pile.
                if (be is BlockEntityItemPile || be is BlockEntityGroundStorage)
                {
                    ba.SetBlock(0, pos);
                    piles++;
                    continue;
                }

                IInventory inv = (be as IBlockEntityContainer)?.Inventory
                              ?? (be as BlockEntityToolrack)?.inventory;
                if (inv == null) continue;

                bool changed = false;
                foreach (ItemSlot slot in inv)
                {
                    if (slot?.Itemstack == null) continue;
                    slot.Itemstack = null;
                    slot.MarkDirty();
                    changed = true;
                }
                if (changed) be.MarkDirty(true);
            }

            if (piles > 0)
            {
                sapi.Logger.Warning(
                    "[F&F] The {0} blueprint has {1} item pile(s) in it. They were removed from the copy at {2}; "
                    + "re-export it without them.", plan.Code, piles, origin);
            }

            return missing == 0
                ? null
                : missing + " of its " + expected + " fittings have no block to sit in";
        }

        /// <summary>
        /// Gives up on a site, and gives back what it paid for the part that was never built.
        ///
        /// The refund is the part that matters. A village that pays sixty wood for a
        /// house and then abandons the site because its schematic vanished has lost sixty
        /// wood to a bug, and the ledger's whole reason for existing is that nothing in
        /// it moves without a reason anyone can point at.
        /// </summary>
        public void Abandon(Village village, VillageBuildSite site, string why)
        {
            if (village == null || site == null) return;

            // Only an open site can be given up. A finished house turned Abandoned dropped
            // out of CountBuilt, so the village ranked it as never built and wanted another.
            if (!site.IsOpen)
            {
                sapi.Logger.Notification(
                    "[F&F] {0} was asked to give up on {1}, which is already {2}. Nothing changed.",
                    village.Name, site.PlanCode, site.State.ToString().ToLowerInvariant());
                return;
            }

            if (site.Paid)
            {
                // What was paid, as recorded at the time. A site paid before that was
                // recorded falls back to the plan's cost, and if the plan has gone too
                // there is nothing left to say what was paid: that is logged as a loss
                // rather than quietly cleared.
                float[] paid = site.PaidCost ?? Buildings?.Get(site.PlanCode)?.LedgerCost;

                // Only for what was never built. Whatever is standing stays standing, as a
                // ruin a player can salvage, so refunding all of it paid the village twice:
                // once in the ledger and once in the ground. The share is by block count,
                // which is an approximation (a stone course and a thatch course cost
                // different amounts), but it is the measure the site actually keeps, and
                // since the cursor now only moves past blocks that are standing it is a
                // count of what is really there.
                float unbuilt = site.Total <= 0
                    ? 1f
                    : 1f - GameMath.Clamp(Math.Max(site.Placed, site.PlacedBeforeRestart) / (float)site.Total, 0f, 1f);

                if (paid != null)
                {
                    foreach (EnumVillageResource r in VillageResources.All)
                    {
                        int i = (int)r;
                        if (i >= paid.Length || paid[i] <= 0) continue;
                        village.Ledger.Refund(r, paid[i] * unbuilt);
                    }
                    RefreshStorehouse(village);
                }
                else
                {
                    sapi.Logger.Warning(
                        "[F&F] {0} gave up on {1} and cannot be refunded: the site has no record of what it "
                        + "paid and the plan no longer exists.", village.Name, site.PlanCode);
                }

                site.Paid = false;
                site.PaidCost = null;
            }

            // Whatever was set aside for fill and never used, in full: none of it is in
            // the ground.
            ReleaseFillReserve(village, site);

            site.State = EnumBuildState.Abandoned;

            // Nothing built: the street under it, taken up when the site was chosen, is
            // still lying there, so it is the village's street again.
            // The same rule OverlapsASiteOf uses to free the ground, so the two never disagree.
            if (site.Placed <= 0 && !(site.Holdup ?? "").StartsWith(UnreachableHoldup)) RestoreStreetsUnder(village, site);

            // A join with nothing built is no join: the partner's blank wall is free again.
            if (site.JoinedTo != 0 && Math.Max(site.Placed, site.PlacedBeforeRestart) <= 0)
            {
                VillageBuildSite partner = SiteById(village, site.JoinedTo);
                if (partner != null && partner.JoinedTo == site.Id) partner.JoinedTo = 0;
                site.JoinedTo = 0;
            }
            site.AbandonedTotalDays = sapi.World.Calendar.TotalDays;
            site.BuilderEntityId = 0;
            site.Holdup = why ?? "";

            ReplacementGivenUp(village, site);

            FFLog.Village(village, FFLog.Cat.Build, "{0} gave up on {1}: {2}", village.Name, site.PlanCode, site.Holdup);
        }

        // --- where it goes ---------------------------------------------------------------

        /// <summary>Set by StartBuild when a house found nowhere to stand, for D8's field churn.</summary>
        private bool housingHadNoRoom;

        /// <summary>
        /// Somewhere in the claim a building of this size will stand.
        ///
        /// The same shape of search the plots use, and for the same reasons, but stricter:
        /// a field can be a bit lumpy and a house cannot. It also stays off the plots, so
        /// a village does not put a cottage in the middle of its own wheat.
        /// </summary>

        private BlockPos FindBuildSite(Village village, BuildingPlan plan, out int rotation, out EnumDistrict sitedFor)
        {
            var cfg = FFConfig.Current.Build;
            rotation = 0;
            sitedFor = DistrictOf(plan);

            int span = Math.Max(
                Math.Max(plan.SizeXFor(sapi.World, 0), plan.SizeZFor(sapi.World, 0)),
                Math.Max(plan.SizeXFor(sapi.World, 90), plan.SizeZFor(sapi.World, 90)));
            span = Math.Max(1, span);

            int reach = village.ClaimRadius - FFConfig.Current.Plots.ClaimEdgeMarginBlocks - span;
            if (reach < 2) return null;

            BlockPos best = null;
            float bestScore = float.MinValue;
            int rotation_ = 0;

            // Which quarter it goes in, rolled once for the whole search, and where the
            // quarters are, read once rather than per candidate.
            DistrictMap districts = Districts(village);
            EnumDistrict district = DistrictFor(village, plan, districts);
            sitedFor = district;
            float pull = FFConfig.Current.Districts.BuildingPull;
            if (!(pull > 0)) pull = 0f;

            // Only with districts on and pulling: cutting the square's pull with nothing
            // in its place scattered houses across the claim.
            bool districtHasHome = FFConfig.Current.Districts.Enabled && pull > 0
                                && district != EnumDistrict.None && districts.Has(district);

            lastJoinPartner = null;
            VillageBuildSite bestPartner = null;

            // D3a: a house with a blank wall is first tried against every other blank wall
            // in the village, front edges flush, with nothing between. The same tests as
            // any other site decide whether it stands there, except the gap to that one
            // neighbour, and it is worth a good walk to the square.
            string[] myBlank = plan.Manifest?.BlankSides ?? Array.Empty<string>();
            if (myBlank.Length > 0 && FFConfig.Current.Formations.Enabled)
            {
                foreach (VillageBuildSite other in village.BuildSites)
                {
                    if (other.JoinedTo != 0) continue;
                    if (other.State != EnumBuildState.Waiting && other.State != EnumBuildState.Building && other.State != EnumBuildState.Done) continue;
                    BuildingPlan op = Buildings?.Get(other.PlanCode);
                    string[] theirBlank = op?.Manifest?.BlankSides;
                    if (theirBlank == null || theirBlank.Length == 0) continue;
                    int ow = Math.Max(1, other.SizeX), od = Math.Max(1, other.SizeZ);

                    foreach (string ts in theirBlank)
                    {
                        int side = WorldSide(ts, other.Rotation);
                        if (side < 0) continue;
                        int facing = (side + 2) % 4;
                        foreach (string ms in myBlank)
                        {
                            int mine = SideIndex(ms);
                            if (mine < 0) continue;
                            int turn = ((facing - mine + 4) % 4) * 90;
                            // A row, not a pair back to back: a join that would turn this
                            // house away from the one it stands against puts one door on
                            // the wrong side of the street.
                            if (turn != ((other.Rotation % 360) + 360) % 360) continue;
                            if (BuildableTurn(plan, turn) != turn) continue;
                            int w = Math.Max(1, plan.SizeXFor(sapi.World, turn));
                            int d = Math.Max(1, plan.SizeZFor(sapi.World, turn));
                            int x, z;
                            switch (side)
                            {
                                case 0: x = other.X; z = other.Z - d; break;      // their north
                                case 1: x = other.X + ow; z = other.Z; break;     // their east
                                case 2: x = other.X; z = other.Z + od; break;     // their south
                                default: x = other.X - w; z = other.Z; break;     // their west
                            }
                            // The claim-edge margin random candidates keep by their reach.
                            if (Math.Abs(x + w / 2 - village.CentreX) > reach + span / 2
                                || Math.Abs(z + d / 2 - village.CentreZ) > reach + span / 2) continue;
                            Consider(x, z, turn, w, d, other, FFConfig.Current.Formations.JoinBonus);
                        }
                    }
                }
            }

            for (int attempt = 0; attempt < cfg.SiteAttempts; attempt++)
            {
                int x = village.CentreX + sapi.World.Rand.Next(-reach, reach + 1);
                int z = village.CentreZ + sapi.World.Rand.Next(-reach, reach + 1);

                // Which way it faces depends on where it is, so it has to be settled
                // before the footprint is known: turning a building a quarter turn swaps
                // its width and its depth, and checking the overlap against the wrong one
                // is how two houses end up sharing a wall.
                // Twice, because the two answers depend on each other: which way it
                // faces comes from where its middle is, and where its middle is depends
                // on which way it faces, since a quarter turn swaps width and depth. The
                // first pass gets a footprint to find the middle with, the second gets
                // the facing that middle deserves. Anchoring on the corner instead put
                // the door a quarter turn wrong for anything sited near a centre line.
                //
                // And settled to an angle the schematic can actually take. A turn that fails
                // is placed facing north, and asking CanFace only after siting meant a 5x11
                // plan passed the overlap test as 11 by 5 and was then built 5 by 11, six
                // blocks into whatever was next to it.
                int turn = BuildableTurn(plan, FacingStreet(village, x, z) ?? FacingFrom(village, x, z));
                int w = Math.Max(1, plan.SizeXFor(sapi.World, turn));
                int d = Math.Max(1, plan.SizeZFor(sapi.World, turn));

                turn = BuildableTurn(plan, FacingStreet(village, x + w / 2, z + d / 2) ?? FacingFrom(village, x + w / 2, z + d / 2));
                w = Math.Max(1, plan.SizeXFor(sapi.World, turn));
                d = Math.Max(1, plan.SizeZFor(sapi.World, turn));

                Consider(x, z, turn, w, d, null, 0f);
            }

            lastJoinPartner = bestPartner;
            rotation = rotation_;
            return best;

            // Every test a site has to pass, and its score. A partner is the one building
            // it may stand against with no gap.
            void Consider(int x, int z, int turn, int w, int d, VillageBuildSite partner, float bonus)
            {

                // A building that will be upgraded is sited with room for what it becomes,
                // centred as the upgrade will centre it, so the upgrade keeps the full gap
                // from its neighbours when the village gets there. The room is tested like
                // the footprint: clear of plots, buildings, fixtures and claims.
                var g = GrowthRoom(village, plan, turn, w, d);
                int rx = x - g.West, rz = z - g.North;
                int rw = w + g.West + g.East, rd = d + g.North + g.South;

                if (Overlapping(village, rx, rz, rx + rw - 1, rz + rd - 1) != null) return;
                if (OverlapsASite(village, rx, rz, rw, rd, except: partner)) return;

                // The partner is only excused its gap, not its footprint.
                if (partner != null && OverlapsASiteOf(village, x, z, w, d, margin: 0, reserve: false)) return;

                // The plots code has always guarded these and this did not, so a village
                // could put a cottage on top of its own storehouse.
                if (CoversAFixture(village, rx, rz, rx + rw - 1, rz + rd - 1)) return;

                // Never on a player's land claim, at any height. Terracing, clearing and
                // settling all work inside these columns. The canopy clearing reaches
                // further out and asks block by block.
                if (!LandClaims.AreaAllows(village, rx, rz, rx + rw - 1, rz + rd - 1)) return;

                int minY = int.MaxValue, maxY = int.MinValue;
                bool usable = true;

                // The corners and the middle. A house only has to sit on its own footprint,
                // so there is no point sampling it like a field.
                foreach ((int sx, int sz) in Corners(x, z, w, d))
                {
                    // GroundAt answers with the ground block itself. A building stands on
                    // top of that, so the origin, which is where the schematic's bottom
                    // course goes, is one higher.
                    int ground = GroundAt(sx, sz);
                    if (ground <= 1) { usable = false; break; }

                    Block sits = sapi.World.BlockAccessor.GetBlock(new BlockPos(sx, ground, sz, 0));
                    Block above = sapi.World.BlockAccessor.GetBlock(new BlockPos(sx, ground + 1, sz, 0));

                    // Looking at the ground block and the one *below* it, which is what
                    // this did, cannot find water: over a lake the height map answers with
                    // the lakebed and both of those are solid rock. The water is the block
                    // on top. A village could site a house in the middle of a pond.
                    if (sits?.IsLiquid() == true || above?.IsLiquid() == true) { usable = false; break; }

                    int y = ground + 1;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }

                if (!usable) return;
                if (maxY - minY > cfg.FlatnessTolerance) return;

                // Joined houses share a floor line, or the wall between them has a step in it.
                if (partner != null && minY != partner.Y) return;

                // Inside the claim vertically as well. The search only ever bounded x and
                // z, so a house on a steep hillside could stand above or below the claim
                // box while every other system, the facility scan among them, believed it
                // was inside.
                int height = Math.Max(1, plan.SizeY);
                if (!village.Contains(new BlockPos(x, minY, z, 0))) return;
                if (!village.Contains(new BlockPos(x + w - 1, minY + height - 1, z + d - 1, 0))) return;
                if (rw != w || rd != d)
                {
                    if (!village.Contains(new BlockPos(rx, minY, rz, 0))) return;
                    if (!village.Contains(new BlockPos(rx + rw - 1, minY, rz + rd - 1, 0))) return;
                }

                // And inside the facility band, which is narrower than the claim box
                // (10 down and 20 up against 24 and 40 by default). A house sited 11 to
                // 24 below the centre was built, counted as built, and never had its bed
                // or hearth filed, so it housed nobody.
                FacilityBand(village, out int bandMin, out int bandMax);
                if (minY < bandMin || minY + height - 1 > bandMax) return;

                // Near the centre and flat. A village grows outward from its square, so
                // wanting to be close to it is most of what makes a settlement read as one
                // place rather than scattered huts.
                double dx = x - village.CentreX, dz = z - village.CentreZ;
                float score = -(float)Math.Sqrt(dx * dx + dz * dz) - (maxY - minY) * 2f;

                // And in its district. Once a district has an anchor, the pull of the
                // square is cut to a third, so a house sits among the houses rather than
                // halfway between them and the square.
                if (districtHasHome) score += (float)Math.Sqrt(dx * dx + dz * dz) * 0.67f;
                score += DistrictScore(districts, district, x + w / 2, z + d / 2, pull);

                // D4: buildings belong on the streets, fields further out. A site a street
                // can be seen from is worth some walking.
                if (FacingStreet(village, x + w / 2, z + d / 2) != null) score += FFConfig.Current.Streets.StreetPull;
                score += bonus;

                // Only a candidate that would win is worth reading block by block. The
                // walk is the expensive part of this, and doing it after the cheap tests
                // and the score keeps it to a handful of footprints a day.
                if (score <= bestScore) return;

                if (!FootprintIsFree(x, minY, z, w, d, height, cfg.FlatnessTolerance)) return;

                // FootprintIsFree reads the volume the house will fill. This reads the
                // ground under it, column by column, the same test plot siting uses, so a
                // player's paved yard is refused as a house site as well as a field.
                if (!IsUnbuiltFootprint(x, z, x + w - 1, z + d - 1, village)) return;

                {
                    bestScore = score;
                    best = new BlockPos(x, minY, z, 0);
                    rotation_ = turn;
                    bestPartner = partner;
                }
            }
        }

        /// <summary>Set by FindBuildSite: the house the chosen site stands against, if any (D3a).</summary>
        private VillageBuildSite lastJoinPartner;

        /// <summary>North 0, east 1, south 2, west 3; -1 for anything else.</summary>
        private static int SideIndex(string side)
        {
            switch ((side ?? "").Trim().ToLowerInvariant())
            {
                case "north": return 0;
                case "east": return 1;
                case "south": return 2;
                case "west": return 3;
                default: return -1;
            }
        }

        /// <summary>
        /// Which world side a blueprint side ends up on at this turn. Schematics are drawn
        /// facing north and a turn is clockwise, so 90 puts north on the east.
        /// </summary>
        private static int WorldSide(string side, int rotation)
        {
            int i = SideIndex(side);
            if (i < 0) return -1;
            int r = ((rotation % 360) + 360) % 360 / 90;
            return (i + r) % 4;
        }

        /// <summary>
        /// Which way a building at (x, z) should face.
        ///
        /// Toward the square. Schematics are all exported facing north, meaning the front
        /// looks down negative Z, and turning one clockwise moves that front round: 90
        /// faces east, 180 south, 270 west. So a house north of the centre is turned to
        /// look south at it, and a village reads as a place gathered round something
        /// rather than a row of huts all staring the same way.
        ///
        /// The dominant axis wins, because a door has to face one way and a building
        /// that is mostly north and slightly east of the square is a building to the
        /// north. When roads exist this is the line that changes: the thing worth facing
        /// is whatever you step out onto, and until there are roads that is the square.
        /// </summary>
        private static int FacingFrom(Village village, int x, int z)
        {
            int dx = village.CentreX - x;
            int dz = village.CentreZ - z;

            if (dx == 0 && dz == 0) return 0;

            if (Math.Abs(dz) >= Math.Abs(dx)) return dz < 0 ? 0 : 180;
            return dx > 0 ? 90 : 270;
        }

        /// <summary>The angle a building will really be placed at if this one is asked for.</summary>
        private int BuildableTurn(BuildingPlan plan, int wanted)
            => plan.CanFace(sapi.World, wanted) ? wanted : 0;

        private static IEnumerable<(int, int)> Corners(int x, int z, int w, int d)
        {
            yield return (x, z);
            yield return (x + w - 1, z);
            yield return (x, z + d - 1);
            yield return (x + w - 1, z + d - 1);
            yield return (x + w / 2, z + d / 2);
        }

        /// <summary>
        /// Whether every block in a building's volume is something the village may build
        /// over, read block by block.
        ///
        /// Siting used to sample five columns for height and water and never look at what
        /// was standing there, and placement then wrote every block unconditionally. Writing
        /// over a chest removes its block entity with no drops, so a cottage sited across a
        /// player's cabin took the cabin and everything in it, and the log said the village
        /// had finished a cottage.
        ///
        /// What may be built over: air, growth the clearing pass would cut, and terrain.
        /// **Terrain has to pass**, because the origin is the lowest corner, so on any slope
        /// the high side of the footprint has hillside in it, and refusing that would
        /// refuse every site that is not perfectly flat. But only up to the flatness
        /// tolerance: terrain higher than that inside the footprint is a ridge the five
        /// samples missed, and it is refused rather than built through.
        ///
        /// Also refused: liquid anywhere in the volume, a position outside the world, and
        /// any part of the volume in a chunk that is not loaded, because a read there
        /// answers air and air passes everything. And a grown trunk in the course just above
        /// the roof, because the clearing pass cuts only inside the volume and would leave
        /// the rest of the tree floating over the house.
        /// </summary>
        private bool FootprintIsFree(int x, int y, int z, int w, int d, int h, int tolerance)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var pos = new BlockPos(0, 0, 0, 0);
            tolerance = Math.Max(0, tolerance);

            for (int dx = 0; dx < w; dx++)
            {
                for (int dz = 0; dz < d; dz++)
                {
                    for (int dy = 0; dy <= h; dy++)
                    {
                        pos.Set(x + dx, y + dy, z + dz);
                        if (!ba.IsValidPos(pos)) return false;
                        if (ba.GetChunkAtBlockPos(pos) == null) return false;

                        Block b = ba.GetBlock(pos, BlockLayersAccess.Solid);

                        if (dy == h)
                        {
                            if (MaterialRemap.IsGrownTrunk(b)) return false;
                            continue;
                        }

                        Block fluid = ba.GetBlock(pos, BlockLayersAccess.Fluid);
                        if (fluid != null && fluid.Id != 0 && fluid.IsLiquid()) return false;

                        if (b == null || b.Id == 0) continue;

                        if (!MayBuildOver(pos, b)) return false;
                        if (dy >= tolerance && IsNaturalGround(b)) return false;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// Whether a block standing where a building's block is about to go may be
        /// replaced by it: air, growth, or terrain with nothing stored in it. Anything else,
        /// and in particular anything with a block entity, is somebody's and is refused.
        /// </summary>
        private bool MayBuildOver(BlockPos pos, Block b)
        {
            if (b == null || b.Id == 0) return true;
            if (b.IsLiquid()) return false;
            if (IsGrowth(pos, b)) return true;
            if (sapi.World.BlockAccessor.GetBlockEntity(pos) != null) return false;
            return IsNaturalGround(b);
        }

        /// <summary>
        /// Ground worldgen laid down, by name. **Not `Ground.IsTerrain`**, which decides by
        /// material and so also answers yes for cobblestone, stone bricks, polished stone,
        /// plaster, stone paths, mud brick, cob, packed dirt, drystone fences and coal piles,
        /// all of which are Stone, Soil, Gravel or Sand in the 1.22.7 assets. Writing over
        /// "terrain" meant writing over a player's path or wall with no drop. These first
        /// code parts are read off the survival blocktypes; anything not on the list is
        /// treated as somebody's.
        /// </summary>
        private static bool IsNaturalGround(Block b)
        {
            // Snow blocks are the surface layer in the coldest climates. Snow is not terrain
            // to Ground, and below the replaceable line, so without this a cold village
            // could site nothing at all.
            if (b != null && string.Equals(b.FirstCodePart(), "snowblock", StringComparison.OrdinalIgnoreCase)) return true;
            if (!Ground.IsTerrain(b)) return false;
            return CompatLists.NaturalGround.Contains(b.FirstCodePart());
        }

        // The natural ground list lives in config/compat.json, read by CompatLists. It
        // includes the worldgen scatter with no replaceable value, which the engine
        // defaults to Stone and so reads as terrain: seashells on every beach, bones,
        // termite mounds, stalagmites, meteorites. Left off, a beach refused every site.

        /// <summary>
        /// Whether this column is inside the footprint of anything any village has put
        /// blocks down for: a building going up, a finished one, or a ruin. The gathering
        /// jobs ask this so they do not take a building apart for its materials; the
        /// campfire is eight loose boulders round a firepit, and a forager picked it up
        /// as free stone.
        /// </summary>
        public bool InsideABuilding(int x, int z)
        {
            foreach (Village v in byId.Values)
            {
                if (v.BuildSites == null) continue;
                foreach (VillageBuildSite s in v.BuildSites)
                {
                    if (s.Placed <= 0 && s.State != EnumBuildState.Done) continue;
                    // A replaced building that has been taken down is not there any more.
                    if (s.State == EnumBuildState.Replaced && s.Demolished) continue;
                    int w = Math.Max(1, s.SizeX), d = Math.Max(1, s.SizeZ);
                    if (x >= s.X && x < s.X + w && z >= s.Z && z < s.Z + d) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Whether a footprint comes within the separation of any village's site, not
        /// only this one's. Plots already looked across every village; this did not, so in
        /// a save whose claims overlap (from before founding refused that) one village
        /// could site straight over another's waiting site and the two raced block by
        /// block until one was obstructed and abandoned.
        ///
        /// <paramref name="margin"/> overrides the configured gap when not negative.
        /// <paramref name="reserve"/> counts the room each building holds round it for the
        /// building it will be upgraded to, so nothing is put where it would grow.
        /// </summary>
        private bool OverlapsASite(Village village, int x, int z, int w, int d,
                                   VillageBuildSite except = null, VillageBuildSite alsoExcept = null,
                                   int margin = -1, bool reserve = true)
        {
            foreach (Village v in byId.Values)
            {
                if (OverlapsASiteOf(v, x, z, w, d, except, alsoExcept, margin, reserve)) return true;
            }
            return false;
        }

        private bool OverlapsASiteOf(Village village, int x, int z, int w, int d,
                                     VillageBuildSite except = null, VillageBuildSite alsoExcept = null,
                                     int margin = -1, bool reserve = true)
        {
            if (margin < 0) margin = FFConfig.Current.Build.SeparationBlocks;
            if (village.BuildSites == null) return false;
            foreach (VillageBuildSite s in village.BuildSites)
            {
                // The building an upgrade replaces, and the upgrade itself when it is checked
                // again at payment: the one stands where the other is going.
                if (ReferenceEquals(s, except) || ReferenceEquals(s, alsoExcept)) continue;

                // A replaced building that has been taken down holds no ground; its
                // replacement does.
                if (s.State == EnumBuildState.Replaced && s.Demolished) continue;

                // An abandoned site with nothing placed is just a cancelled idea and the
                // ground is free. One with blocks on it is a ruin the village paid for and
                // left standing, so putting a new house through it would
                // cost the player a salvage they were entitled to.
                // Except one given up because nobody could reach it: the ground is as
                // unreachable as it was, and siting (which scores the same spot the same
                // way) would put the next house straight back on it.
                if (s.State == EnumBuildState.Abandoned && s.Placed <= 0
                    && !(s.Holdup ?? "").StartsWith(UnreachableHoldup)) continue;

                // The size recorded when it was sited, because the plan may have gone.
                // A site from before that was recorded asks the plan, and with no plan
                // either there is nothing left that knows, and it counts as one block.
                BuildingPlan other = s.SizeX > 0 && s.SizeZ > 0 ? null : Buildings?.Get(s.PlanCode);
                int ow = s.SizeX > 0 ? s.SizeX : Math.Max(1, other == null ? 1 : other.SizeXFor(sapi.World, s.Rotation));
                int od = s.SizeZ > 0 ? s.SizeZ : Math.Max(1, other == null ? 1 : other.SizeZFor(sapi.World, s.Rotation));

                // And the room it holds for what it will become, so a field or a house is
                // not put where it will grow. Its own village's culture decides that.
                int sx0 = s.X, sz0 = s.Z, sx1 = s.X + ow - 1, sz1 = s.Z + od - 1;
                if (reserve)
                {
                    var g = GrowthRoom(village, s, ow, od);
                    sx0 -= g.West; sz0 -= g.North; sx1 += g.East; sz1 += g.South;
                }

                bool clear = x + w - 1 + margin < sx0
                          || sx1 + margin < x
                          || z + d - 1 + margin < sz0
                          || sz1 + margin < z;

                if (!clear) return true;
            }
            return false;
        }
    }
}

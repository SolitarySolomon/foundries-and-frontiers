using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// What a village does when a player claims ground it is already using.
    ///
    /// Siting refuses claimed ground, but a claim can be laid over a plot or a building
    /// site at any time afterwards. When that happens the village lets go: the plot is
    /// taken off its books and everybody on it is sent off, and an open building site is
    /// given up with the unbuilt share of what was paid refunded, through the same
    /// Abandon a stuck site uses. Nothing in the ground is touched. A field's crops are
    /// left standing, a half-built house stays as it is: the ground is the player's now,
    /// and so is what is on it. Sown seed is not refunded, because the seed is the crop
    /// standing in the field, and paying the village for it as well would let a claim
    /// mint seed.
    ///
    /// Beds and workstations inside the claim are no longer filed as the village's (unless
    /// the claim lets everyone use what is in it), so nobody sleeps or works at them.
    ///
    /// Finished buildings, the cairn and the storehouse are not released. They are the
    /// village's own, a claim laid over them does not take them away, and the jobs that
    /// would change anything inside the claim ask LandClaims block by block anyway.
    ///
    /// Run when LandClaims.Version moves (on the five-second day check), and once a day
    /// per village for the answers that can change without the claims changing (the
    /// founder joining or leaving a group).
    /// </summary>
    public partial class VillageRegistry
    {
        /// <summary>The claims version last acted on. Zero before the first look.</summary>
        private int claimsVersionSeen;

        /// <summary>Called from the day check, every five seconds.</summary>
        private void WatchClaims()
        {
            int now = LandClaims.Poll();
            if (now == claimsVersionSeen) return;
            claimsVersionSeen = now;

            // Copied: a release does not add or remove villages, but nothing below should
            // have to know that.
            foreach (Village v in new List<Village>(byId.Values))
            {
                // One village throwing must not keep the rest from hearing about this change:
                // the version has already been marked seen. The daily pass retries it.
                try
                {
                    ReleaseClaimedGround(v);
                    RecheckHeldFacilities(v);
                }
                catch (System.Exception e)
                {
                    sapi.Logger.Warning("[F&F] Could not check {0} against the land claims: {1}", v?.Name, e.Message);
                }
            }
        }

        /// <summary>
        /// Lets go of every plot and open building site of this village that a claim now
        /// covers. Logs once per thing released and tells the players near the village.
        /// Returns how many were released.
        /// </summary>
        public int ReleaseClaimedGround(Village village)
        {
            if (village == null) return 0;
            var lines = new List<string>();

            if (village.Plots != null)
            {
                // Copied: RemovePlot takes it off the list being walked.
                foreach (VillagePlot plot in new List<VillagePlot>(village.Plots))
                {
                    if (plot == null) continue;
                    LandClaim claim = LandClaims.BlockingInArea(village, plot.MinX, plot.MinZ, plot.MaxX, plot.MaxZ);
                    if (claim == null) continue;

                    string what = "plot #" + plot.Id + " (" + plot.Kind.ToString().ToLowerInvariant() + ")";
                    if (!RemovePlot(village, plot.Id)) continue;
                    lines.Add(what + ", now land claimed by " + LandClaims.OwnerName(claim));
                }
            }

            if (village.BuildSites != null)
            {
                foreach (VillageBuildSite site in new List<VillageBuildSite>(village.BuildSites))
                {
                    if (site == null || !site.IsOpen) continue;
                    if (!SiteBounds(site, out int minX, out int minZ, out int maxX, out int maxZ)) continue;
                    LandClaim claim = LandClaims.BlockingInArea(village, minX, minZ, maxX, maxZ);
                    if (claim == null) continue;

                    string why = "the ground is now land claimed by " + LandClaims.OwnerName(claim);

                    // An upgrade part way through taking the old building down, where the claim
                    // reaches the new building's ground but not the old one's: finish taking it
                    // down first. Let go now, the half that is still standing would be a ruin on
                    // unclaimed village ground for ever, and the village would have lost the
                    // house and what it was worth. The rest is credited as it comes down, then
                    // the upgrade is refunded in full and the village builds again elsewhere.
                    if (FinishDemolitionFirst(village, site))
                    {
                        if (site.GiveUpOnceDown == null)
                        {
                            site.GiveUpOnceDown = why;
                            site.Holdup = "taking down the old building, then giving up: " + why;
                            lines.Add("the " + site.PlanCode + " at " + site.X + ", " + site.Z
                                      + " will be given up once the building it replaces is down, now land claimed by "
                                      + LandClaims.OwnerName(claim));
                        }
                        continue;
                    }

                    // What Abandon will actually do, not what it is meant to: with no record of
                    // the payment and no plan left, it refunds nothing and logs a loss.
                    bool refunded = site.Paid && (site.PaidCost != null || Buildings?.Get(site.PlanCode)?.LedgerCost != null);
                    Abandon(village, site, why);
                    lines.Add("the " + site.PlanCode + " going up at " + site.X + ", " + site.Z
                              + (refunded ? " (what was paid for the part never built refunded)" : "")
                              + ", now land claimed by " + LandClaims.OwnerName(claim));
                }
            }

            // Beds and workstations a claim now covers. The claim says what is in it is the
            // player's to use, so the village stops filing it; a villager who slept there
            // is found another bed the next time beds are handed out.
            if (village.Facilities != null)
            {
                foreach (VillageFacility f in new List<VillageFacility>(village.Facilities))
                {
                    if (f == null) continue;
                    LandClaim claim = LandClaims.BlockingAt(village, f.X, f.Y, f.Z, ClaimAccess.Use);
                    if (claim == null) continue;
                    DropFacility(village, f);
                    HoldForClaim(village, f.X, f.Y, f.Z);
                    lines.Add("the " + f.Kind.ToString().ToLowerInvariant() + " at " + f.X + ", " + f.Y + ", " + f.Z
                              + ", now land claimed by " + LandClaims.OwnerName(claim));
                }
            }

            if (lines.Count == 0) return 0;

            foreach (string line in lines)
            {
                sapi.Logger.Notification("[F&F] {0} let go of {1}.", village.Name, line);
            }

            string told = lines.Count == 1
                ? village.Name + " has let go of " + lines[0] + "."
                : village.Name + " has let go of " + lines.Count + " places on claimed land: " + string.Join("; ", lines) + ".";
            TellNear(village, told);
            return lines.Count;
        }

        /// <summary>Notes a bed or workstation position a claim keeps from the village.</summary>
        private static void HoldForClaim(Village v, int x, int y, int z)
        {
            if (v == null) return;
            v.ClaimHeldFacilities ??= new List<int[]>();
            foreach (int[] p in v.ClaimHeldFacilities)
            {
                if (p != null && p.Length >= 3 && p[0] == x && p[1] == y && p[2] == z) return;
            }
            v.ClaimHeldFacilities.Add(new[] { x, y, z });
        }

        /// <summary>
        /// Files again every held position whose claim now lets the village use it, where
        /// its chunk is loaded. A position whose block is no longer a bed or workstation is
        /// simply forgotten. A position still claimed, or not loaded, stays held. Cheap: a
        /// claim test per position, and a block read only for the ones let go. Returns how
        /// many came back.
        /// </summary>
        /// <summary>For the founder command: RecheckHeldFacilities, from outside.</summary>
        public int RecheckClaimHeld(Village v) => RecheckHeldFacilities(v);

        private int RecheckHeldFacilities(Village v)
        {
            List<int[]> held = v?.ClaimHeldFacilities;
            if (held == null || held.Count == 0) return 0;

            int filed = 0;
            for (int i = held.Count - 1; i >= 0; i--)
            {
                int[] p = held[i];
                if (p == null || p.Length < 3) { held.RemoveAt(i); continue; }
                if (!LandClaims.Allows(v, p[0], p[1], p[2], ClaimAccess.Use)) continue;
                if (!IsChunkLoaded(p[0], p[1], p[2])) continue;

                held.RemoveAt(i);
                var pos = new BlockPos(p[0], p[1], p[2], 0);
                if (FacilityAt(v, pos) != null) continue;

                // The same path a player placing a bed takes: recognised, in the band, in
                // this village's claim, and filed once.
                ReconcileFacilityAt(pos, true);
                if (FacilityAt(v, pos) != null) filed++;
            }

            if (filed > 0)
            {
                AssignBeds(v);
                sapi.Logger.Notification("[F&F] {0} took back {1} bed(s) or workstation(s) a land claim no longer covers.",
                    v.Name, filed);
            }
            return filed;
        }

        /// <summary>
        /// Whether this plot is still the village's to work: no claim that stops the
        /// village reaches into it. Asked by the work tasks before they touch it, so a
        /// claim laid between two day checks stops work at once rather than up to five
        /// seconds later.
        /// </summary>
        public static bool PlotUnclaimed(Village village, VillagePlot plot)
            => plot != null && LandClaims.AreaAllows(village, plot.MinX, plot.MinZ, plot.MaxX, plot.MaxZ);
        /// <summary>
        /// A site's footprint as an inclusive rectangle, from the size recorded when it
        /// was sited, or the plan's when that was not recorded. False with no way to know.
        /// </summary>
        private bool SiteBounds(VillageBuildSite s, out int minX, out int minZ, out int maxX, out int maxZ)
        {
            minX = s.X; minZ = s.Z; maxX = s.X; maxZ = s.Z;
            BuildingPlan plan = s.SizeX > 0 && s.SizeZ > 0 ? null : Buildings?.Get(s.PlanCode);
            int w = s.SizeX > 0 ? s.SizeX : (plan == null ? 0 : plan.SizeXFor(sapi.World, s.Rotation));
            int d = s.SizeZ > 0 ? s.SizeZ : (plan == null ? 0 : plan.SizeZFor(sapi.World, s.Rotation));
            if (w <= 0 || d <= 0) return false;
            maxX = s.X + w - 1;
            maxZ = s.Z + d - 1;
            return true;
        }
    }
}

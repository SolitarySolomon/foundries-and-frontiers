using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Buildings levelling up with their village.
    ///
    /// A village that reaches tier 1 should stop living in its tier 0 shelters, and a new
    /// hovel next to each shelter is not that: the shelters would stand for ever and the
    /// village would sprawl. So a finished building whose manifest names an
    /// <see cref="BuildingManifest.UpgradesTo"/> target the village can now build is replaced
    /// on its own ground. The replacement is an ordinary build site with one extra phase in
    /// front: the old building comes down, a few blocks a visit, before the new one is
    /// cleared, levelled and put up.
    ///
    /// **What it costs.** The new building is paid for in full, up front, like any other,
    /// and taking the old one down hands back what each of its blocks cost, capped at what
    /// the old building was paid. The net is the difference between the two. Paying first
    /// is deliberate: taking the old one down before the village could pay would leave it
    /// with no house and no money to build one.
    ///
    /// **What it may touch.** Only the village's own ground: the old footprint, and for a
    /// bigger building the ring round it, which must pass the same tests a new site does.
    /// Inside the old footprint only blocks that are still exactly the old plan's block at
    /// that position are taken down. Anything else there (a player's chest in the shelter)
    /// refuses the upgrade at siting and again at payment.
    /// </summary>
    public partial class VillageRegistry
    {
        // --- choosing --------------------------------------------------------------------

        /// <summary>
        /// Finished buildings this village could replace now, each with what it could become,
        /// best first. Housing before anything else, then the oldest building first.
        /// </summary>
        private List<(VillageBuildSite Old, List<BuildingPlan> Targets)> UpgradeCandidates(Village village)
        {
            var found = new List<(VillageBuildSite, List<BuildingPlan>)>();
            BuildingCatalogue catalogue = Buildings;
            if (village?.BuildSites == null || catalogue == null) return found;

            foreach (VillageBuildSite s in village.BuildSites)
            {
                if (s.State != EnumBuildState.Done) continue;
                if (AlreadyBeingReplaced(village, s)) continue;

                // D3a: a house built against another is not upgraded. An upgrade is centred
                // on the old ground and grows on every side, into the house next door, and
                // no blueprint yet keeps the same blank wall on the same footprint.
                if (IsJoined(village, s)) continue;

                // The old plan is how its blocks are told from anyone else's. With no plan
                // there is no telling, and nothing of it may be taken down.
                BuildingPlan plan = catalogue.Get(s.PlanCode);
                if (plan?.Manifest == null) continue;

                List<BuildingPlan> targets = catalogue.UpgradeTargets(village, plan, p => CountBuilt(village, p));
                // A target that found no room today is left out, the others kept: a big
                // variant that will not fit says nothing about a smaller one.
                targets.RemoveAll(t => NoRoomRecently(village, s, t));
                if (targets.Count > 0) found.Add((s, targets));
            }

            found.Sort((a, b) =>
            {
                BuildingPlan pa = catalogue.Get(a.Item1.PlanCode), pb = catalogue.Get(b.Item1.PlanCode);
                int byNeed = ((int)pa.Manifest.Need).CompareTo((int)pb.Manifest.Need);
                return byNeed != 0 ? byNeed : a.Item1.Id.CompareTo(b.Item1.Id);
            });
            return found;
        }

        private static bool AlreadyBeingReplaced(Village village, VillageBuildSite old)
        {
            foreach (VillageBuildSite s in village.BuildSites)
            {
                if (s.IsOpen && s.ReplacesSiteId == old.Id) return true;
            }
            return false;
        }

        /// <summary>
        /// Sites the first upgrade this village can fit, or null with the first reason one
        /// would not. <paramref name="affordable"/> picks which half to try: the targets the
        /// village can pay for today, or the ones it cannot. A building whose upgrade was
        /// given up for want of materials inside the waiting window is skipped unless the
        /// village can afford it now, the same rule new buildings follow, or the village would
        /// site it, wait it out, and site it again every morning. That memory is kept by the
        /// building being replaced, not by the target: the targets are a culture's variants,
        /// and keyed by target the village would wait out hovel a, then b, then c, then a.
        /// </summary>
        private VillageBuildSite TryStartAnUpgrade(Village village, bool affordable, out string error)
        {
            error = null;
            Dictionary<int, bool> gaveUpOn = GaveUpOnRecently(village);

            foreach ((VillageBuildSite old, List<BuildingPlan> targets) in UpgradeCandidates(village))
            {
                foreach (BuildingPlan plan in targets)
                {
                    bool canPay = BuildingCatalogue.CanAfford(village, plan);
                    if (canPay != affordable) continue;
                    // Waited out for money: skipped unless it can pay now. Given up for any
                    // other reason (stuck on something, would not come down): skipped for the
                    // window regardless, since the refund makes it affordable at once and it
                    // would be sited and paid for again the next morning.
                    if (gaveUpOn.TryGetValue(old.Id, out bool forMoney) && (!forMoney || !canPay)) continue;

                    VillageBuildSite site = StartUpgrade(village, old, plan, out string why);
                    if (site != null) return site;
                    error ??= why;
                }
            }
            return null;
        }

        /// <summary>
        /// The buildings whose replacement this village gave up on inside the waiting window,
        /// by the old building's site id, each with whether it was given up for want of
        /// materials (true) or for anything else (false).
        /// </summary>
        private Dictionary<int, bool> GaveUpOnRecently(Village village)
        {
            var ids = new Dictionary<int, bool>();
            if (village?.BuildSites == null) return ids;

            double now = sapi.World.Calendar.TotalDays;
            double window = FFConfig.Current.Build.WaitingGiveUpDays;
            foreach (VillageBuildSite s in village.BuildSites)
            {
                if (s.State != EnumBuildState.Abandoned || s.AbandonedTotalDays < 0 || s.ReplacesSiteId == 0) continue;
                double ago = now - s.AbandonedTotalDays;
                if (ago < 0 || ago >= window) continue;
                // Any reason other than money wins: that one is not cured by saving up.
                ids[s.ReplacesSiteId] = ids.TryGetValue(s.ReplacesSiteId, out bool was)
                    ? was && s.GaveUpWaiting
                    : s.GaveUpWaiting;
            }
            return ids;
        }

        /// <summary>
        /// Sites a replacement for a finished building, on its ground. Public for the
        /// command, which names the building to upgrade.
        /// </summary>
        public VillageBuildSite StartUpgrade(Village village, VillageBuildSite old, BuildingPlan plan, out string error)
        {
            error = null;
            if (village == null || old == null || plan == null) { error = "Nothing to upgrade."; return null; }
            if (old.State != EnumBuildState.Done) { error = "Site #" + old.Id + " is not a finished building."; return null; }
            if (AlreadyBeingReplaced(village, old)) { error = "Site #" + old.Id + " is already being replaced."; return null; }
            if (OpenSites(village) >= FFConfig.Current.Build.MaxSitesAtOnce)
            {
                error = village.Name + " already has " + FFConfig.Current.Build.MaxSitesAtOnce + " building(s) going up.";
                return null;
            }

            BuildingPlan oldPlan = Buildings?.Get(old.PlanCode);
            if (oldPlan == null) { error = "The plan for site #" + old.Id + " no longer exists, so its blocks cannot be told apart."; return null; }

            BlockPos where = FindUpgradeSite(village, old, oldPlan, plan, out int rotation, out string why);
            if (where == null)
            {
                noRoomForUpgrade[(village.Id, old.Id, plan.Code ?? "")] = sapi.World.Calendar.TotalDays;
                error = "No room to put a " + plan.Name + " where the " + oldPlan.Name + " #" + old.Id + " stands: " + why;
                return null;
            }

            var layout = plan.LayoutFor(sapi.World, rotation);
            var site = new VillageBuildSite
            {
                Id = village.NextBuildSiteId++,
                PlanCode = plan.Code,
                HearthsBackfilled = true,      // its pits are recorded as placed
                State = EnumBuildState.Waiting,
                X = where.X,
                Y = where.Y,
                Z = where.Z,
                Rotation = rotation,
                Front = FrontIndex(plan),
                SizeX = Math.Max(1, plan.SizeXFor(sapi.World, rotation)),
                SizeZ = Math.Max(1, plan.SizeZFor(sapi.World, rotation)),
                Total = Math.Max(1, layout.Count),
                LayoutCount = layout.Count,
                StartedTotalDays = sapi.World.Calendar.TotalDays,
                ReplacesSiteId = old.Id,
                // Same ground, same quarter.
                District = old.District,
                Holdup = "waiting on materials"
            };

            village.BuildSites.Add(site);
            ForgetStreetsUnder(village, site);
            sapi.Logger.Notification("[F&F] {0} will replace its {1} (#{2}) with a {3}.",
                village.Name, oldPlan.Name, old.Id, plan.Name);
            return site;
        }

        // --- where it goes ------------------------------------------------------------------

        /// <summary>
        /// The gap kept between an upgrade and the buildings and plots round it: one block, a
        /// path a person can walk, rather than the full separation a new building keeps. The
        /// layout it grows into was laid out for the smaller building, two blocks from its
        /// neighbours, and the full gap there refused every upgrade with a neighbour on
        /// opposite sides. Never zero, so an upgrade never shares a wall.
        /// </summary>
        private const int UpgradeSeparation = 1;

        /// <summary>
        /// How far round a building its eventual upgrade will reach on each side, when it is
        /// centred on it as <see cref="FindUpgradeSite"/> centres it: the largest of every
        /// target the village's culture could ever replace it with, each at the turn it would
        /// really be placed at. Zero all round for a building with nothing to become.
        /// </summary>
        private (int West, int North, int East, int South) GrowthRoom(Village village, BuildingPlan from, int rotation, int w, int d)
        {
            if (village == null || from?.Code == null) return default;
            return Spread(TargetSize(village.CultureCode, from.Code, rotation, from), w, d);
        }

        /// <summary>
        /// The room a site holds for the building it will become. Only a site that is going
        /// up or standing: a ruin is not going to be upgraded, and a replaced building's
        /// replacement holds its own ground.
        /// </summary>
        private (int West, int North, int East, int South) GrowthRoom(Village village, VillageBuildSite s, int w, int d)
        {
            if (village == null || s?.PlanCode == null) return default;
            if (s.State != EnumBuildState.Waiting && s.State != EnumBuildState.Building && s.State != EnumBuildState.Done)
                return default;
            return Spread(TargetSize(village.CultureCode, s.PlanCode, s.Rotation, null), w, d);
        }

        /// <summary>
        /// FindUpgradeSite centres the corner at old + floor((old - new) / 2), so the west and
        /// north sides take the larger half of an odd difference.
        /// </summary>
        private static (int, int, int, int) Spread((int W, int D) big, int w, int d)
        {
            int bigW = Math.Max(big.W, w), bigD = Math.Max(big.D, d);
            int west = (bigW - w + 1) / 2, north = (bigD - d + 1) / 2;
            return (west, north, bigW - w - west, bigD - d - north);
        }

        /// <summary>
        /// The widest and deepest of every target this plan could become for this culture,
        /// each at the turn it would really be placed at, or (0, 0) for none. Cached per plan,
        /// turn and culture: the overlap test asks it for every site of every village on every
        /// siting attempt, and the plans do not change while the server runs.
        /// </summary>
        private (int W, int D) TargetSize(string culture, string planCode, int rotation, BuildingPlan from)
        {
            var key = (planCode, rotation, culture ?? "");
            if (targetSizes.TryGetValue(key, out var known)) return known;

            BuildingCatalogue catalogue = Buildings;
            if (catalogue == null) return (0, 0);
            from ??= catalogue.Get(planCode);

            // An unknown plan is not cached: (0, 0) remembered for it would hold no room
            // for the rest of the session even once the catalogue knows the plan.
            if (from == null) return (0, 0);

            int bigW = 0, bigD = 0;
            foreach (BuildingPlan to in catalogue.EventualUpgradeTargets(culture, from))
            {
                int turn = KeepFacing(from, to, rotation);
                bigW = Math.Max(bigW, to.SizeXFor(sapi.World, turn));
                bigD = Math.Max(bigD, to.SizeZFor(sapi.World, turn));
            }
            return targetSizes[key] = (bigW, bigD);
        }

        private readonly Dictionary<(string, int, string), (int, int)> targetSizes = new Dictionary<(string, int, string), (int, int)>();

        /// <summary>
        /// Upgrades, each a building and one target for it, that found no room, and when. Not saved: it only keeps the
        /// village from treating a building that cannot grow as one it is about to replace
        /// (which reorders every choice it makes) for the rest of the day, and a restart
        /// simply asks again.
        /// </summary>
        private readonly Dictionary<(long Village, int Site, string Target), double> noRoomForUpgrade
            = new Dictionary<(long, int, string), double>();

        private bool NoRoomRecently(Village village, VillageBuildSite old, BuildingPlan target)
            => noRoomForUpgrade.TryGetValue((village.Id, old.Id, target.Code ?? ""), out double when)
               && sapi.World.Calendar.TotalDays - when is >= 0 and < 1;

        /// <summary>
        /// Where the replacement's corner goes: the same floor height and facing as the old
        /// building, centred on it, or failing that shifted as little as possible while still
        /// covering it. Null, with the reason for the centred position, when nothing fits.
        /// </summary>
        private BlockPos FindUpgradeSite(Village village, VillageBuildSite old, BuildingPlan oldPlan, BuildingPlan plan,
                                         out int rotation, out string why)
        {
            why = null;
            rotation = KeepFacing(oldPlan, plan, old.Rotation);

            int w = Math.Max(1, plan.SizeXFor(sapi.World, rotation));
            int d = Math.Max(1, plan.SizeZFor(sapi.World, rotation));
            int ow = old.SizeX > 0 ? old.SizeX : Math.Max(1, oldPlan.SizeXFor(sapi.World, old.Rotation));
            int od = old.SizeZ > 0 ? old.SizeZ : Math.Max(1, oldPlan.SizeZFor(sapi.World, old.Rotation));

            // Every corner that keeps the new footprint over the old one along each axis,
            // tried nearest the centred position first.
            int cx = old.X + (int)Math.Floor((ow - w) / 2.0);
            int cz = old.Z + (int)Math.Floor((od - d) / 2.0);
            int x0 = Math.Min(old.X, old.X + ow - w), x1 = Math.Max(old.X, old.X + ow - w);
            int z0 = Math.Min(old.Z, old.Z + od - d), z1 = Math.Max(old.Z, old.Z + od - d);

            var tries = new List<(int X, int Z)>();
            for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++) tries.Add((x, z));
            tries.Sort((a, b) => (Math.Abs(a.X - cx) + Math.Abs(a.Z - cz)).CompareTo(Math.Abs(b.X - cx) + Math.Abs(b.Z - cz)));

            bool boxed = old.FormationAnchor != 0 && tries.Count > 0;
            foreach ((int x, int z) in tries)
            {
                string reason = UpgradeGroundProblem(village, old, oldPlan, x, old.Y, z, w, d, Math.Max(1, plan.SizeY));
                if (reason == null) { old.BoxedInByFormation = false; return new BlockPos(x, old.Y, z, 0); }
                why ??= reason;
                if (reason != FormationGroundReason && reason != TooCloseReason) boxed = false;
            }
            old.BoxedInByFormation = boxed;
            return null;
        }

        /// <summary>
        /// What is wrong with putting a w by d building of height h with its corner here, in
        /// place of the old one, or null if nothing is. The same tests a new site passes,
        /// applied to the ground outside the old footprint; inside it, only air, growth,
        /// natural ground and the old building's own blocks may stand.
        /// </summary>
        private const string TooCloseReason = "it would come too close to another building";
        private const string FormationGroundReason = "it would reach into ground a formation holds";

        private string UpgradeGroundProblem(Village village, VillageBuildSite old, BuildingPlan oldPlan,
                                            int x, int y, int z, int w, int d, int h, VillageBuildSite self = null)
        {
            var cfg = FFConfig.Current.Build;

            // Claimed land is the claimant's, for an upgrade as for a new building: the same
            // bare footprint FindBuildSite, PlaceSlice and the claim release check.
            if (!LandClaims.AreaAllows(village, x, z, x + w - 1, z + d - 1)) return "it would reach onto claimed land";
            // The gap round an upgrade is a path, not the full separation, and the room other
            // buildings hold for their own upgrades does not count against it: this one is
            // growing now, and they may never.
            if (Overlapping(village, x, z, x + w - 1, z + d - 1, UpgradeSeparation) != null) return "it would cover a plot";
            if (OverlapsASite(village, x, z, w, d, old, self, UpgradeSeparation, reserve: false)) return TooCloseReason;
            if (CoversAFixture(village, x, z, x + w - 1, z + d - 1, old?.Id ?? 0)) return "it would cover the cairn or the storehouse";
            // Nor into ground a formation holds, its own included: a yard is a yard, and the
            // place beside an anchor is for the next house in the row.
            if (InFormationReserve(village, x, z, x + w - 1, z + d - 1)) return FormationGroundReason;

            if (!village.Contains(new BlockPos(x, y, z, 0))
                || !village.Contains(new BlockPos(x + w - 1, y + h - 1, z + d - 1, 0))) return "it would reach outside the claim";
            FacilityBand(village, out int bandMin, out int bandMax);
            if (y < bandMin || y + h - 1 > bandMax) return "it would reach outside the claim's height band";

            int ow = Math.Max(1, old.SizeX), od = Math.Max(1, old.SizeZ);
            int ix0 = Math.Max(x, old.X), ix1 = Math.Min(x + w - 1, old.X + ow - 1);
            int iz0 = Math.Max(z, old.Z), iz1 = Math.Min(z + d - 1, old.Z + od - 1);
            bool overlaps = ix0 <= ix1 && iz0 <= iz1;

            // The ground round the old footprint has to be near the old floor, as a new site's
            // corners have to be near each other. Levelling cuts and fills the rest.
            foreach ((int sx, int sz) in Corners(x, z, w, d))
            {
                if (overlaps && sx >= ix0 && sx <= ix1 && sz >= iz0 && sz <= iz1) continue;
                int ground = GroundAt(sx, sz);
                if (ground <= 1) return "the ground at " + sx + ", " + sz + " cannot be read";
                Block sits = sapi.World.BlockAccessor.GetBlock(new BlockPos(sx, ground, sz, 0));
                Block above = sapi.World.BlockAccessor.GetBlock(new BlockPos(sx, ground + 1, sz, 0));
                if (sits?.IsLiquid() == true || above?.IsLiquid() == true) return "there is water at " + sx + ", " + sz;
                if (Math.Abs(ground + 1 - y) > cfg.FlatnessTolerance) return "the ground at " + sx + ", " + sz + " is too far above or below the old floor";
            }

            // Outside the old footprint: the strips of the new one round it, each tested as a
            // new site's footprint is.
            foreach ((int sx0, int sz0, int sx1, int sz1) in Outside(x, z, x + w - 1, z + d - 1, overlaps, ix0, iz0, ix1, iz1))
            {
                if (!FootprintIsFree(sx0, y, sz0, sx1 - sx0 + 1, sz1 - sz0 + 1, h, cfg.FlatnessTolerance))
                    return "something that is not the village's, or a ridge, is in the way";
                if (!IsUnbuiltFootprint(sx0, sz0, sx1, sz1, village))
                    return "the ground round it has been built on";
            }

            if (!overlaps) return null;
            return OldFootprintProblem(village, old, oldPlan, ix0, iz0, ix1, iz1, y, Math.Max(h, Math.Max(1, oldPlan.SizeY)));
        }

        /// <summary>
        /// The parts of the rectangle (x0, z0)-(x1, z1) outside the inner one, as up to four
        /// rectangles: the rows north and south of it, then the columns either side.
        /// </summary>
        private static IEnumerable<(int, int, int, int)> Outside(int x0, int z0, int x1, int z1,
                                                                 bool hasInner, int ix0, int iz0, int ix1, int iz1)
        {
            if (!hasInner) { yield return (x0, z0, x1, z1); yield break; }
            if (iz0 > z0) yield return (x0, z0, x1, iz0 - 1);
            if (iz1 < z1) yield return (x0, iz1 + 1, x1, z1);
            if (ix0 > x0) yield return (x0, iz0, ix0 - 1, iz1);
            if (ix1 < x1) yield return (ix1 + 1, iz0, x1, iz1);
        }

        /// <summary>
        /// What is standing in the old footprint that would stop the replacement, or null.
        /// Air, growth and natural ground are fine, and so is any block that is exactly the
        /// old plan's block at that position, block entity and all: that is the building being
        /// replaced. A container with anything in it is not, because taking it down would
        /// lose what is inside.
        /// </summary>
        private string OldFootprintProblem(Village village, VillageBuildSite old, BuildingPlan oldPlan,
                                           int x0, int z0, int x1, int z1, int y, int h)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var own = OwnBlocksOf(village, old, oldPlan);
            var pos = new BlockPos(0, 0, 0, 0);

            for (int x = x0; x <= x1; x++)
            {
                for (int z = z0; z <= z1; z++)
                {
                    for (int dy = 0; dy < h; dy++)
                    {
                        pos.Set(x, y + dy, z);
                        if (!ba.IsValidPos(pos)) return "part of it is outside the world";
                        if (ba.GetChunkAtBlockPos(pos) == null) return "part of it is not loaded";

                        Block fluid = ba.GetBlock(pos, BlockLayersAccess.Fluid);
                        if (fluid != null && fluid.Id != 0 && fluid.IsLiquid()
                            && !IsOwn(own, x, y + dy, z, fluid))
                            return "there is water in the old building";

                        Block b = ba.GetBlock(pos, BlockLayersAccess.Solid);
                        if (b == null || b.Id == 0) continue;
                        // The village's own storehouse, housed here: it comes down at payment
                        // and a crate goes back in its place (VillageRegistry.Market).
                        if (IsHousedStorehouse(village, old, pos)) continue;
                        if (IsOwn(own, x, y + dy, z, b))
                        {
                            if (HoldsSomething(pos)) return "the " + b.Code?.ToShortString() + " at " + pos + " has things in it";
                            continue;
                        }
                        if (MayBuildOver(pos, b)) continue;
                        return "a " + b.Code?.ToShortString() + " that is not the village's is in the old building at " + pos;
                    }
                }
            }

            // The whole of the old building comes down, not only the part the new one covers,
            // so a container of its own outside the overlap is asked too.
            foreach (KeyValuePair<(int, int, int), (Block Local, Block Authored)> e in own)
            {
                (int ox, int oy, int oz) = e.Key;
                if (ox >= x0 && ox <= x1 && oz >= z0 && oz <= z1 && oy >= y && oy < y + h) continue;
                pos.Set(ox, oy, oz);
                if (!ba.IsValidPos(pos) || ba.GetChunkAtBlockPos(pos) == null) continue;
                Block b = ba.GetBlock(pos, BlockLayersAccess.Solid);
                if (!IsOwn(own, ox, oy, oz, b)) continue;
                if (HoldsSomething(pos)) return "the " + b.Code?.ToShortString() + " at " + pos + " has things in it";
            }
            return null;
        }

        /// <summary>
        /// The old building's blocks by world position: the block this village places there
        /// today, and the block as the plan was authored. Either counts as the village's own,
        /// because the village's wood and rock are read when it is placed and a building put up
        /// before they were known, or before they changed, stands in the plan's oak and granite.
        /// </summary>
        private Dictionary<(int, int, int), (Block Local, Block Authored)> OwnBlocksOf(Village village, VillageBuildSite old, BuildingPlan oldPlan)
        {
            var own = new Dictionary<(int, int, int), (Block, Block)>();
            foreach ((BlockPos o, Block authored) in oldPlan.LayoutFor(sapi.World, old.Rotation))
            {
                if (authored == null || authored.Id == 0) continue;
                Block b = MaterialRemap.Localise(sapi.World, authored, village.WoodType, village.RockType);
                own[(old.X + o.X, old.Y + o.Y, old.Z + o.Z)] = (b, authored);
            }
            return own;
        }

        private static bool IsOwn(Dictionary<(int, int, int), (Block Local, Block Authored)> own, int x, int y, int z, Block there)
            => own.TryGetValue((x, y, z), out var ids) && (SameKind(there, ids.Local) || SameKind(there, ids.Authored));

        private static readonly string[] MaterialKeys = { "wood", "rock" };

        /// <summary>
        /// Whether the block standing here is the plan's block, allowing for the states a
        /// block takes on by itself once placed: snow settling on a fence or on boulders, a
        /// firepit being lit. Those change the code and not what it is. Same domain, same
        /// first code part, and the same wood and rock where the plan's block has one, so a
        /// player's birch fence where the village's oak one stood is not taken.
        /// </summary>
        private static bool SameKind(Block there, Block expected)
        {
            if (there == null || expected == null || there.Id == 0) return false;
            if (there.BlockId == expected.BlockId) return true;
            if (there.Code == null || expected.Code == null) return false;
            if (there.Code.Domain != expected.Code.Domain || there.Code.FirstCodePart() != expected.Code.FirstCodePart()) return false;
            foreach (string key in MaterialKeys)
            {
                string want = expected.Variant?[key];
                if (want != null && there.Variant?[key] != want) return false;
            }
            return true;
        }

        /// <summary>Whether the block entity here has an inventory with anything in it.</summary>
        private bool HoldsSomething(BlockPos pos)
        {
            BlockEntity be = sapi.World.BlockAccessor.GetBlockEntity(pos);
            if (be == null) return false;
            IInventory inv = (be as IBlockEntityContainer)?.Inventory
                          ?? (be as BlockEntityToolrack)?.inventory;
            if (inv == null) return false;
            foreach (ItemSlot slot in inv)
            {
                if (slot?.Itemstack != null) return true;
            }
            return false;
        }

        /// <summary>Drops everything in the block entity's inventory beside it. False if it could not.</summary>
        private bool SpillContents(BlockPos pos)
        {
            BlockEntity be = sapi.World.BlockAccessor.GetBlockEntity(pos);
            IInventory inv = (be as IBlockEntityContainer)?.Inventory
                          ?? (be as BlockEntityToolrack)?.inventory;
            if (inv is not InventoryBase spillable) return false;

            spillable.DropAll(pos.ToVec3d().Add(0.5, 0.5, 0.5));
            return !HoldsSomething(pos);
        }

        // --- paying -------------------------------------------------------------------------

        /// <summary>
        /// Checked again at payment, since days can pass between siting and paying and a
        /// player can put something in the old building meanwhile. Null when the upgrade
        /// may go ahead; otherwise why not.
        /// </summary>
        private string UpgradeStillPossible(Village village, VillageBuildSite site)
        {
            VillageBuildSite old = SiteById(village, site.ReplacesSiteId);
            if (old == null || old.State != EnumBuildState.Done) return "the building it was to replace is no longer standing";

            BuildingPlan oldPlan = Buildings?.Get(old.PlanCode);
            BuildingPlan plan = Buildings?.Get(site.PlanCode);
            if (oldPlan == null || plan == null) return "a plan it needs no longer exists";

            return UpgradeGroundProblem(village, old, oldPlan, site.X, site.Y, site.Z,
                Math.Max(1, site.SizeX), Math.Max(1, site.SizeZ), Math.Max(1, plan.SizeY), site);
        }

        /// <summary>The replacement is paid for: from now on the old building no longer counts as built.</summary>
        private void MarkReplaced(Village village, VillageBuildSite site)
        {
            VillageBuildSite old = SiteById(village, site.ReplacesSiteId);
            if (old == null) return;
            old.State = EnumBuildState.Replaced;
            old.ReplacedBySiteId = site.Id;
            old.BuilderEntityId = 0;
            PassOnFormation(village, old, site);
            old.Holdup = "being replaced by #" + site.Id;
        }

        // --- taking it down -----------------------------------------------------------------

        /// <summary>
        /// Takes down up to <paramref name="budget"/> blocks of the building this site
        /// replaces, roof first, crediting each block's price back to the ledger. Returns how
        /// many came down; <paramref name="done"/> once nothing of it is left standing and
        /// every position could be seen, which is when the old site is marked demolished and
        /// the village's beds and workstations are counted again.
        ///
        /// **Only the old plan's own blocks**, matched by id at their own position: a player's
        /// block where a wall was is left, and placement then stops on it as on any
        /// obstruction. **Nothing drops**, because the value goes to the ledger instead.
        ///
        /// **The tool gate applies to the salvage, not to the taking down.** A block harder
        /// than the builder's tool still comes down, since it is the village's own wall and
        /// the new building cannot go up through it, but nothing is credited for it, as a
        /// player breaking rock by hand gets nothing. A block that is credited wears the tool.
        /// </summary>
        private int DemolishSlice(Village village, VillageBuildSite site, FFVillager builder, int budget, out bool done)
        {
            done = true;
            VillageBuildSite old = SiteById(village, site.ReplacesSiteId);
            if (old == null || old.Demolished || old.State != EnumBuildState.Replaced || old.ReplacedBySiteId != site.Id) return 0;

            BuildingPlan oldPlan = Buildings?.Get(old.PlanCode);
            if (oldPlan == null)
            {
                // Nothing can tell its blocks from anybody else's any more, so none of it may
                // be taken down, and it is not gone either: saying it was would let the new
                // building go up through it. The site waits, and gives up in the usual time;
                // giving up before a block came down hands the old building back intact.
                done = false;
                Stuck(village, site, "the plan for the old building no longer exists, so its blocks cannot be told apart");
                return 0;
            }

            done = false;
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var layout = oldPlan.LayoutFor(sapi.World, old.Rotation);

            // Built against a different layout (a mod added or removed, the schematic
            // re-exported): the offsets no longer point at its blocks, so a pass would find
            // almost nothing and call it gone with the walls still up. Stop instead; giving up
            // before a block came down hands the old building back whole.
            if (old.LayoutCount > 0 && old.LayoutCount != layout.Count)
            {
                Stuck(village, site, "the old " + oldPlan.Name + " was built from a different layout than this world has");
                return 0;
            }
            float[] cap = old.PaidCost ?? oldPlan.LedgerCost;
            old.Salvaged ??= new float[VillageResources.Count];
            int toolTier = builder?.ToolTier ?? 0;
            budget = Math.Max(1, budget);

            // What of it is standing before this visit, and whether each piece would be
            // credited. Taken first because removing one block can take another with it (the
            // other half of a bed or a door), and that one must be credited as well, or the
            // upgrade costs more than the difference.
            int n = layout.Count;
            var standing = new Block[n];
            var where = new BlockPos[n];
            var layers = new int[n];
            var salvageable = new bool[n];
            bool unseen = false;
            for (int i = 0; i < n; i++)
            {
                (BlockPos o, Block authored) = layout[i];
                if (authored == null || authored.Id == 0) continue;

                Block local = MaterialRemap.Localise(sapi.World, authored, village.WoodType, village.RockType);
                var at = new BlockPos(old.X + o.X, old.Y + o.Y, old.Z + o.Z, 0);
                if (!ba.IsValidPos(at)) continue;
                if (ba.GetChunkAtBlockPos(at) == null) { unseen = true; continue; }

                int layer = local.ForFluidsLayer ? BlockLayersAccess.Fluid : BlockLayersAccess.Solid;
                Block there = ba.GetBlock(at, layer);
                // Its own block as this village places it today, or as the plan was drawn.
                if (!SameKind(there, local) && !SameKind(there, authored)) continue;

                standing[i] = there;
                where[i] = at;
                layers[i] = layer;
                // Asked while it is still standing: the mining tier is the block's.
                salvageable[i] = layer == BlockLayersAccess.Fluid
                              || there.GetRequiredMiningTier(sapi.World, at) <= toolTier;
            }

            int taken = 0;
            bool more = false;
            float[] credited = new float[VillageResources.Count];

            void Credit(int i)
            {
                if (!salvageable[i]) return;
                if (!Buildings.PriceOf(layout[i].Item2, out EnumVillageResource pool, out float value) || value <= 0) return;
                int p = (int)pool;
                float room = p < cap.Length ? cap[p] - old.Salvaged[p] : 0;
                float give = Math.Min(value, Math.Max(0, room));
                if (give <= 0) return;
                village.Ledger.Refund(pool, give);
                old.Salvaged[p] += give;
                credited[p] += give;
                WearHeldTool(builder);
            }

            for (int i = n - 1; i >= 0; i--)
            {
                Block there = standing[i];
                if (there == null) continue;
                BlockPos at = where[i];
                int layer = layers[i];

                // Gone already: the other half of something taken down earlier this visit.
                if ((ba.GetBlock(at, layer)?.BlockId ?? -1) != there.BlockId) continue;

                if (taken >= budget) { more = true; break; }

                // The old building is the village's, but a part of it outside the new footprint
                // is not covered by PlaceSlice's claim check. Ask per block.
                if (!LandClaims.Allows(village, at))
                {
                    Stuck(village, site, "the old " + there.Code?.ToShortString() + " at " + at + " stands on claimed land");
                    FinishSalvage(village, credited);
                    return taken;
                }

                // Siting and payment both refuse a building with anything stored in it, so this
                // is something put there since the money moved, and the building is already
                // coming down. What is in it goes on the ground, where whoever put it there can
                // pick it up; SetBlock would delete it with no drop. If it cannot be spilled,
                // the site stops and says so rather than lose it.
                if (HoldsSomething(at) && !SpillContents(at))
                {
                    Stuck(village, site, "the " + there.Code?.ToShortString() + " at " + at + " in the old building has things in it");
                    FinishSalvage(village, credited);
                    return taken;
                }

                ba.SetBlock(0, at, layer);
                if ((ba.GetBlock(at, layer)?.Id ?? -1) != 0)
                {
                    Stuck(village, site, "the old " + there.Code?.ToShortString() + " at " + at + " would not come down");
                    FinishSalvage(village, credited);
                    return taken;
                }

                // The old building has started coming down. Set after the first block is gone,
                // never before: until then giving the upgrade up hands the building back whole.
                old.DemolitionStarted = true;
                taken++;
                Credit(i);
                standing[i] = null;

                // Anything of the same object that went with it, the other half of a bed or a
                // door, is the village's too and is credited here, since the loop will find it
                // gone. Only the same object: a torch that fell off the wall dropped as an item.
                string part = there.Code?.FirstCodePart();
                for (int j = 0; j < n; j++)
                {
                    Block other = standing[j];
                    if (other == null || other.Code?.FirstCodePart() != part) continue;
                    if ((ba.GetBlock(where[j], layers[j])?.Id ?? -1) != 0) continue;
                    Credit(j);
                    standing[j] = null;
                }
            }

            FinishSalvage(village, credited);

            if (more)
            {
                site.Holdup = "taking down the old " + oldPlan.Name;
                return taken;
            }
            if (unseen)
            {
                site.Holdup = "part of the old " + oldPlan.Name + " is not loaded";
                return taken;
            }

            // Set after the pass that found nothing of it left, never before.
            old.Demolished = true;
            old.DemolitionStarted = true;
            old.Holdup = "replaced by #" + site.Id;
            done = true;
            sapi.Logger.Notification("[F&F] {0} has taken down its {1} (#{2}) to build a {3}.",
                village.Name, oldPlan.Name, old.Id, Buildings?.Get(site.PlanCode)?.Name ?? site.PlanCode);

            // Its bed and its hearth are gone, so the facility scan must forget them before a
            // villager walks to a bed that is not there.
            ScanFacilities(village);
            return taken;
        }

        /// <summary>
        /// Whether a paid upgrade that a new land claim has reached should first finish
        /// taking the old building down: it has started, it is not finished, and the claim
        /// misses the old building's own footprint, so every block still to come down is on
        /// village ground. A claim over the old footprint itself is the player claiming the
        /// house, and what stands of it is left to them. Not started is handed back whole by
        /// the give-up, and finished has nothing left to lose.
        /// </summary>
        private bool FinishDemolitionFirst(Village village, VillageBuildSite site)
        {
            if (site == null || site.ReplacesSiteId == 0 || site.State != EnumBuildState.Building) return false;
            VillageBuildSite old = SiteById(village, site.ReplacesSiteId);
            if (old == null || old.State != EnumBuildState.Replaced || old.ReplacedBySiteId != site.Id) return false;
            if (!old.DemolitionStarted || old.Demolished) return false;
            if (!SiteBounds(old, out int minX, out int minZ, out int maxX, out int maxZ)) return false;
            return LandClaims.AreaAllows(village, minX, minZ, maxX, maxZ);
        }

        private void FinishSalvage(Village village, float[] credited)
        {
            foreach (float c in credited)
            {
                if (c > 0) { RefreshStorehouse(village); return; }
            }
        }

        /// <summary>
        /// A replacement given up after it was paid for. If not one block of the old building
        /// has come down, it is still the village's house, whole, and goes back to being a
        /// finished building; the replacement's refund is then the whole price, since nothing
        /// of it was built. Otherwise whatever of the old one is still standing is a ruin the
        /// village paid for, like any other abandoned site with blocks on it, so it keeps its
        /// ground and the foragers keep off it.
        /// </summary>
        private void ReplacementGivenUp(Village village, VillageBuildSite site)
        {
            if (site.ReplacesSiteId == 0) return;
            VillageBuildSite old = SiteById(village, site.ReplacesSiteId);
            if (old == null || old.State != EnumBuildState.Replaced || old.ReplacedBySiteId != site.Id) return;
            if (old.Demolished) return;

            if (!old.DemolitionStarted)
            {
                TakeBackFormation(village, site, old);
                old.State = EnumBuildState.Done;
                old.ReplacedBySiteId = 0;
                old.Holdup = "";
                old.Salvaged = null;
                // Its storehouse came down at payment: back in, free, as it was.
                if (!village.HasStorehouse && village.StorehouseInSiteId == old.Id) HouseStorehouse(village);
                return;
            }

            old.State = EnumBuildState.Abandoned;
            old.AbandonedTotalDays = sapi.World.Calendar.TotalDays;
            old.Holdup = "its replacement #" + site.Id + " was given up while it was being taken down";
            ScanFacilities(village);
        }
    }
}

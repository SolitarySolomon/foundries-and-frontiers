using System;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The storehouse in its own building, with the stall outside (E19).
    ///
    /// A village is founded with its storehouse crate in the open beside the cairn. Once it
    /// has finished a storage building (the camp larder, later the store shed), the
    /// storehouse takes the place of the empty vanilla crate nearest that building's door,
    /// and the trader keeps the stall just outside it. Workers already carry to wherever the
    /// storehouse is, so nothing else needs telling.
    ///
    /// When that building is upgraded, the storehouse comes down at the moment the new one
    /// is paid for, and a plain crate goes back where it stood, so the old building is the
    /// old plan again for the builder to take down. While the new one goes up, workers
    /// deliver at the centre, as for any village without a crate (the ledger is the stores;
    /// the crate is only their face). When the new building is finished the storehouse goes
    /// into it. <see cref="Village.StorehouseInSiteId"/> keeps naming the old building
    /// through all of that, which is what marks the wait.
    /// </summary>
    public partial class VillageRegistry
    {
        /// <summary>
        /// Puts the storehouse in the best finished storage building, if it is not in one.
        /// Runs when a storage building finishes, once a day while someone is near, and from
        /// the repair (<paramref name="repair"/>, already paid for) for a lost storehouse.
        /// Never moves one from building to building: once housed it stays until its
        /// building is replaced. True when it went in.
        /// </summary>
        private bool HouseStorehouse(Village v, bool repair = false)
        {
            if (v == null || !FFConfig.Current.Stall.StorehouseInStore) return false;

            if (v.HasStorehouse)
            {
                if (v.StorehouseInSiteId != 0)
                {
                    VillageBuildSite housed = SiteById(v, v.StorehouseInSiteId);
                    if (housed != null && Inside(housed, v.StorehouseX, v.StorehouseZ)) return false;
                    v.StorehouseInSiteId = 0;   // the record no longer matches where it stands
                }
            }
            else if (v.StorehouseInSiteId == 0 && !repair)
            {
                return false;   // lost: the repair puts it back, at its price
            }

            VillageBuildSite best = null;
            int bestTier = int.MinValue;
            foreach (VillageBuildSite s in v.BuildSites)
            {
                if (s.State != EnumBuildState.Done) continue;
                BuildingPlan p = Buildings?.Get(s.PlanCode);
                if (p?.Manifest == null || p.Manifest.Need != EnumBuildingNeed.Storage) continue;
                // Not into a building about to be taken down: it would only come out again.
                if (ReplacementGoing(v, s.Id)) continue;
                if (p.Manifest.Tier > bestTier) { best = s; bestTier = p.Manifest.Tier; }
            }
            if (best == null) return false;
            return MoveStorehouseInto(v, best);
        }

        private static bool Inside(VillageBuildSite s, int x, int z)
            => x >= s.X && x < s.X + Math.Max(1, s.SizeX) && z >= s.Z && z < s.Z + Math.Max(1, s.SizeZ);

        /// <summary>Whether a site has a replacement waiting or going up.</summary>
        private static bool ReplacementGoing(Village v, int oldId)
        {
            foreach (VillageBuildSite s in v.BuildSites)
                if (s.ReplacesSiteId == oldId && (s.State == EnumBuildState.Waiting || s.State == EnumBuildState.Building)) return true;
            return false;
        }

        /// <summary>
        /// The storehouse is down because its building is being replaced, and will go into
        /// the new one. The repair leaves it alone meanwhile: the village took it down itself.
        /// </summary>
        private static bool StorehouseDownForRebuild(Village v)
            => !v.HasStorehouse && v.StorehouseInSiteId != 0 && ReplacementGoing(v, v.StorehouseInSiteId);

        /// <summary>Whether this block is the village's own storehouse standing in this site (for the upgrade's old-footprint check).</summary>
        private bool IsHousedStorehouse(Village v, VillageBuildSite site, BlockPos pos)
            => v.HasStorehouse && v.StorehouseInSiteId == site.Id
               && pos.X == v.StorehouseX && pos.Y == v.StorehouseY && pos.Z == v.StorehouseZ
               && sapi.World.BlockAccessor.GetBlockEntity(pos) is BlockEntityStorehouse be && be.VillageId == v.Id;

        /// <summary>
        /// The empty vanilla crate in the building nearest its door, on the ground floor by
        /// preference. Not one a player put there, not one with anything in it, not one on
        /// land claimed since.
        /// </summary>
        private BlockPos CrateSpotIn(Village v, VillageBuildSite s, BuildingPlan plan)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            int w = Math.Max(1, s.SizeX), d = Math.Max(1, s.SizeZ), h = Math.Max(1, plan?.SizeY ?? 1);
            if (!IsChunkLoaded(s.X, s.Y, s.Z) || !IsChunkLoaded(s.X + w - 1, s.Y, s.Z + d - 1)) return null;

            // Only a crate the plan itself put there: anything else in the footprint (an older
            // player crate, another mod's) would be put back where the old plan has none when
            // the building is upgraded, and the demolition would stop on it.
            if (plan == null) return null;
            var own = OwnBlocksOf(v, s, plan);
            (int fx, int fz) = FrontOf(s);
            BlockPos best = null;
            int bestDist = int.MaxValue;
            var pos = new BlockPos(0, 0, 0, 0);
            for (int x = s.X; x < s.X + w; x++)
                for (int z = s.Z; z < s.Z + d; z++)
                    for (int y = s.Y; y < s.Y + h; y++)
                    {
                        Block b = ba.GetBlock(pos.Set(x, y, z));
                        if (b?.Code == null || b.Code.Domain != "game" || b.Code.Path != "crate") continue;
                        if (PlayerPlacements.Server?.IsPlayerPlaced(pos) == true) continue;
                        if (!own.TryGetValue((x, y, z), out var mine) || mine.Local?.Code?.Path != "crate") continue;
                        if (ba.GetBlockEntity(pos) is not BlockEntityContainer c || c.Inventory == null || !c.Inventory.Empty) continue;
                        if (LandClaims.BlockingAt(v, x, y, z) != null) continue;
                        // A floor up counts as far: a loft crate over the door is not near it.
                        int dist = (x - fx) * (x - fx) + (z - fz) * (z - fz) + (y - s.Y) * (y - s.Y) * 16;
                        if (dist < bestDist) { bestDist = dist; best = pos.Copy(); }
                    }
            return best;
        }

        /// <summary>
        /// Puts the storehouse where the building's empty crate was, taking the old one out
        /// of the open first if it stands. On any failure both go back as they were.
        /// </summary>
        private bool MoveStorehouseInto(Village v, VillageBuildSite site)
        {
            BuildingPlan plan = Buildings?.Get(site.PlanCode);
            BlockPos target = CrateSpotIn(v, site, plan);
            if (target == null) return false;

            Block store = sapi.World.GetBlock(new AssetLocation(FoundriesFrontiersMod.ModId, "storehouse"));
            if (store == null) return false;
            IBlockAccessor ba = sapi.World.BlockAccessor;

            BlockPos old = null;
            if (v.HasStorehouse)
            {
                old = new BlockPos(v.StorehouseX, v.StorehouseY, v.StorehouseZ, 0);
                if (!IsChunkLoaded(old.X, old.Y, old.Z)) return false;
                if (LandClaims.BlockingAt(v, old.X, old.Y, old.Z) != null) return false;
                if (ba.GetBlockEntity(old) is not BlockEntityStorehouse oldBe || oldBe.Abandoned || oldBe.VillageId != v.Id) return false;

                // Emptied before it goes: the shelves are a copy of the ledger and would spill.
                oldBe.Inventory?.Clear();
                ba.SetBlock(0, old);
                v.HasStorehouse = false;
            }

            int crateId = ba.GetBlock(target).BlockId;
            ba.SetBlock(store.BlockId, target);
            if (ba.GetBlock(target)?.BlockId != store.BlockId || ba.GetBlockEntity(target) is not BlockEntityStorehouse be)
            {
                ba.SetBlock(crateId, target);
                if (old != null) RestoreStorehouse(v, old);
                sapi.Logger.Warning("[F&F] {0}'s storehouse would not stand in its {1} at {2}.",
                    v.Name, plan?.Name ?? site.PlanCode, target);
                return false;
            }

            be.VillageId = v.Id;
            v.StorehouseX = target.X;
            v.StorehouseY = target.Y;
            v.StorehouseZ = target.Z;
            v.HasStorehouse = true;
            v.StorehouseInSiteId = site.Id;
            be.RebuildFromLedger();
            be.MarkDirty(true);

            FFLog.Village(v, FFLog.Cat.Build, "{0} moved its storehouse into the {1} at {2}.", v.Name, plan?.Name ?? site.PlanCode, target);
            return true;
        }

        /// <summary>
        /// Takes the storehouse down out of the building about to be replaced, and puts a
        /// plain crate back where it stood. Called at payment, after every check and just
        /// before the money moves. Null when done; otherwise why not, with nothing changed.
        /// </summary>
        private string TakeStorehouseDownForRebuild(Village v)
        {
            if (!v.HasStorehouse) return null;
            var pos = new BlockPos(v.StorehouseX, v.StorehouseY, v.StorehouseZ, 0);
            if (!IsChunkLoaded(pos.X, pos.Y, pos.Z)) return "its ground is not loaded";
            if (LandClaims.BlockingAt(v, pos.X, pos.Y, pos.Z) != null) return "it stands on land claimed since";

            Block crate = sapi.World.GetBlock(new AssetLocation("game", "crate"));
            if (!ClearStorehouse(v)) return "its ground is not loaded";
            if (crate != null) sapi.World.BlockAccessor.SetBlock(crate.BlockId, pos);

            FFLog.Village(v, FFLog.Cat.Build,
                "{0} took its storehouse down to rebuild site #{1}; deliveries go to the centre until the new building stands.",
                v.Name, v.StorehouseInSiteId);
            return null;
        }

        /// <summary>The payment fell through after the storehouse came down: back into the old building.</summary>
        private void PutStorehouseBack(Village v, VillageBuildSite old)
        {
            if (v.HasStorehouse || old == null || old.State != EnumBuildState.Done) return;
            if (!MoveStorehouseInto(v, old))
                FFLog.Village(v, FFLog.Cat.Build, "{0} could not put its storehouse back in site #{1}; the repair will see to it.", v.Name, old.Id);
        }

        /// <summary>
        /// Where the trader keeps the stall: beside the door of the building the storehouse
        /// stands in, one step to the side so the doorway stays clear. Null when the
        /// storehouse is in the open, or no spot there can be stood on, and the trader then
        /// stands beside the crate.
        /// </summary>
        public BlockPos StallSpotAtStore(Village v)
        {
            if (v == null || !v.HasStorehouse || v.StorehouseInSiteId == 0) return null;
            VillageBuildSite s = SiteById(v, v.StorehouseInSiteId);
            if (s == null || s.State != EnumBuildState.Done || !Inside(s, v.StorehouseX, v.StorehouseZ)) return null;

            IBlockAccessor ba = sapi.World.BlockAccessor;
            (int fx, int fz) = FrontOf(s);
            bool northSouth = fz < s.Z || fz >= s.Z + Math.Max(1, s.SizeZ);
            int[] steps = { 1, -1, 2, -2, 0 };
            foreach (int k in steps)
            {
                int x = northSouth ? fx + k : fx, z = northSouth ? fz : fz + k;
                if (Inside(s, x, z)) continue;
                int y = Ground.StandableIn(ba, x, z);
                if (y > 0 && Math.Abs(y - s.Y) <= 2) return new BlockPos(x, y, z, 0);
            }
            return null;
        }
    }
}

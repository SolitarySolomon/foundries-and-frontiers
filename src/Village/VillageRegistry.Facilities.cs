using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Beds and workstations: finding them, owning them, handing them out.
    ///
    /// Split from the rest of the registry because it is a separate concern with its own
    /// lifecycle, not because it is a separate thing. It is still the same registry.
    /// </summary>
    public partial class VillageRegistry
    {
        private POIRegistry pois;

        /// <summary>Block code fragment to what it is, loaded from config/facilities.json.</summary>
        private readonly Dictionary<string, EnumTrade> workstationCodes =
            new Dictionary<string, EnumTrade>(StringComparer.OrdinalIgnoreCase);

        private readonly List<string> bedCodes = new List<string>();

        private void LoadFacilityConfig(ICoreServerAPI api)
        {
            pois = api.ModLoader.GetModSystem<POIRegistry>();
            if (pois == null) api.Logger.Warning("[F&F] POIRegistry missing. Bed lookups will be slow.");

            IAsset asset = api.Assets.TryGet(
                new AssetLocation(FoundriesFrontiersMod.ModId, "config/facilities.json"));

            if (asset == null)
            {
                api.Logger.Error("[F&F] config/facilities.json missing. No beds will be found.");
                return;
            }

            try
            {
                var root = JsonConvert.DeserializeObject<Dictionary<string, object>>(asset.ToText());

                if (root.TryGetValue("beds", out object bedsRaw))
                {
                    var beds = JsonConvert.DeserializeObject<Dictionary<string, int>>(bedsRaw.ToString());
                    foreach (string code in beds.Keys) bedCodes.Add(code.ToLowerInvariant());
                }

                if (root.TryGetValue("workstations", out object workRaw))
                {
                    var work = JsonConvert.DeserializeObject<Dictionary<string, string>>(workRaw.ToString());
                    foreach (var kv in work)
                    {
                        if (Enum.TryParse(kv.Value, true, out EnumTrade trade))
                        {
                            workstationCodes[kv.Key.ToLowerInvariant()] = trade;
                        }
                        else
                        {
                            api.Logger.Warning("[F&F] facilities.json names an unknown trade '{0}', ignoring it.", kv.Value);
                        }
                    }
                }

                api.Logger.Notification("[F&F] Facilities: {0} bed code(s), {1} workstation code(s).",
                    bedCodes.Count, workstationCodes.Count);
            }
            catch (Exception e)
            {
                api.Logger.Error("[F&F] facilities.json failed to parse: {0}", e.Message);
            }
        }

        // --- recognising things -----------------------------------------------------

        /// <summary>What a block at this position counts as, if anything.</summary>
        private bool Recognise(Block block, out EnumFacilityKind kind, out EnumTrade serves)
        {
            kind = EnumFacilityKind.Bed;
            serves = EnumTrade.Forager;

            string code = block?.Code?.Path?.ToLowerInvariant();
            if (string.IsNullOrEmpty(code)) return false;

            foreach (string bed in bedCodes)
            {
                if (!code.Contains(bed)) continue;

                // A bed is two blocks, a head and a feet. Counting both makes every bed
                // two beds, which is how four beds reported as eight. The head is the
                // canonical half because that is where the block entity lives and where
                // a sleeper has to be standing to get in.
                if (block.Variant != null
                    && block.Variant.TryGetValue("part", out string part)
                    && !string.Equals(part, "head", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                kind = EnumFacilityKind.Bed;
                return true;
            }

            // Longest fragment wins, so "clayoven" beats "oven" and a specific station
            // is not shadowed by a general one just because of dictionary order.
            string bestFragment = null;
            foreach (var kv in workstationCodes)
            {
                if (code.Contains(kv.Key) && (bestFragment == null || kv.Key.Length > bestFragment.Length))
                {
                    bestFragment = kv.Key;
                    serves = kv.Value;
                }
            }

            if (bestFragment != null) { kind = EnumFacilityKind.Workstation; return true; }
            return false;
        }

        // --- scanning ---------------------------------------------------------------

        /// <summary>
        /// Walks a claim and records every bed and workstation in it.
        ///
        /// Deliberately not run on a timer. A full scan of a tier-5 claim is most of a
        /// million blocks, and beds do not move on their own: block placement and
        /// breaking keep the list current between scans. This is for founding, for a
        /// tier change, and for when a player asks.
        /// </summary>
        /// <summary>
        /// Whether the chunk holding this block is in memory.
        ///
        /// Shifts rather than divides: integer division truncates toward zero, so a
        /// negative coordinate lands on the wrong side of the axis and the answer is
        /// wrong for everything west or north of the origin.
        /// </summary>
        private bool IsChunkLoaded(int x, int y, int z)
            => sapi.WorldManager.GetChunk(x >> 5, y >> 5, z >> 5) != null;

        public int ScanFacilities(Village v)
        {
            if (v == null) return 0;

            // Ownership is worth keeping across a rescan. Losing everyone's bed because
            // somebody typed a command would be a poor way to behave.
            var owners = new Dictionary<string, long>();
            foreach (VillageFacility old in v.Facilities)
            {
                if (old.OwnerEntityId != 0) owners[old.X + "," + old.Y + "," + old.Z] = old.OwnerEntityId;
            }

            // Keep everything the scan cannot see.
            //
            // WalkBlocks does not load chunks from disk, it skips them, so a scan only
            // ever covers the part of a claim that happens to be resident. Clearing the
            // list first and rebuilding from the walk therefore deleted every bed in an
            // unloaded corner, and a tier 5 claim is far bigger than the loaded region.
            // The result was a town where most of the population was permanently homeless
            // because a rescan quietly forgot where their beds were.
            var kept = new List<VillageFacility>();
            foreach (VillageFacility old in v.Facilities)
            {
                if (IsChunkLoaded(old.X, old.Y, old.Z)) pois?.RemovePOI(old);
                else kept.Add(old);
            }

            v.Facilities.Clear();
            v.Facilities.AddRange(kept);

            int r = v.ClaimRadius;
            var cfg = FFConfig.Current.Village;
            var min = new BlockPos(v.CentreX - r, Math.Max(1, v.CentreY - cfg.FacilityScanDown), v.CentreZ - r, 0);
            var max = new BlockPos(v.CentreX + r, v.CentreY + cfg.FacilityScanUp, v.CentreZ + r, 0);

            sapi.World.BlockAccessor.WalkBlocks(min, max, (block, x, y, z) =>
            {
                if (!Recognise(block, out EnumFacilityKind kind, out EnumTrade serves)) return;

                var facility = new VillageFacility
                {
                    X = x, Y = y, Z = z,
                    Kind = kind,
                    Serves = serves,
                    BlockCode = block.Code?.ToShortString() ?? "",
                    VillageId = v.Id
                };

                if (owners.TryGetValue(x + "," + y + "," + z, out long owner)) facility.OwnerEntityId = owner;

                // A kept facility from an unloaded chunk could in principle be walked over
                // if that chunk loaded between the two steps, so do not file it twice.
                foreach (VillageFacility already in v.Facilities)
                {
                    if (already.X == x && already.Y == y && already.Z == z) return;
                }

                v.Facilities.Add(facility);
                pois?.AddPOI(facility);
            }, true);

            sapi.Logger.Notification(
                "[F&F] {0}: found {1} bed(s) and {2} workstation(s) ({3} kept from unloaded chunks).",
                v.Name, CountOf(v, EnumFacilityKind.Bed), CountOf(v, EnumFacilityKind.Workstation),
                kept.Count);

            return v.Facilities.Count;
        }

        /// <summary>Re-registers a loaded village's facilities with the point of interest registry.</summary>
        private void RegisterFacilities(Village v)
        {
            foreach (VillageFacility f in v.Facilities) pois?.AddPOI(f);
        }

        private void UnregisterFacilities(Village v)
        {
            foreach (VillageFacility f in v.Facilities) pois?.RemovePOI(f);
        }

        // --- keeping up with the world ----------------------------------------------

        /// <summary>
        /// A block changed somewhere. If it is inside a claim and it is something a
        /// village cares about, the list is corrected on the spot rather than waiting
        /// for the next scan.
        /// </summary>
        /// <summary>
        /// A living village does not let you take its storehouse apart.
        ///
        /// Refused outright rather than made expensive, because the crate is the stores
        /// made visible and knocking it down would read as having destroyed them when the
        /// ledger would carry on regardless. Empty it through the dialog if you want what
        /// is in it. Once the village is dead the crate is an ordinary box and this stops
        /// applying.
        /// </summary>
        private void OnBreakBlock(IServerPlayer byPlayer, BlockSelection sel,
                                  ref float dropQuantityMultiplier, ref EnumHandling handling)
        {
            if (sel?.Position == null) return;
            if (sapi.World.BlockAccessor.GetBlockEntity(sel.Position) is not BlockEntityStorehouse crate) return;
            if (crate.Abandoned || crate.VillageId == 0) return;

            Village owner = Get(crate.VillageId);
            if (owner == null)
            {
                // A dead village's crate that has not been settled yet still holds a copy
                // of a ledger, not anybody's goods. Hold it until it has been turned into
                // what its village left instructions for.
                if (HasRemainsFor(crate.VillageId))
                {
                    handling = EnumHandling.PreventDefault;
                    byPlayer?.SendIngameError("ffstorehouse", "This storehouse is still being settled. Try again in a moment.");
                }
                return;
            }

            // PreventDefault, not PreventSubsequent. Subsequent only stops other handlers
            // from running; Default is the one that stops the block coming apart.
            handling = EnumHandling.PreventDefault;
            byPlayer?.SendIngameError("ffstorehouse", "This belongs to a living village. Empty it if you must.");
            sapi.Logger.Notification("[F&F] Refused a break on {0}'s storehouse at {1}.", owner.Name, sel.Position);
        }

        public void NoticeBlockChanged(BlockPos pos)
        {
            if (pos == null) return;

            Village v = VillageAt(pos);
            if (v == null) return;

            VillageFacility existing = FacilityAt(v, pos);
            Block block = sapi.World.BlockAccessor.GetBlock(pos);
            bool isFacility = Recognise(block, out EnumFacilityKind kind, out EnumTrade serves);

            if (existing != null && !isFacility)
            {
                pois?.RemovePOI(existing);
                v.Facilities.Remove(existing);
                if (existing.OwnerEntityId != 0)
                {
                    sapi.Logger.Notification("[F&F] {0} lost a {1} that somebody was using.",
                        v.Name, existing.Kind.ToString().ToLowerInvariant());
                }
                return;
            }

            if (existing == null && isFacility)
            {
                var facility = new VillageFacility
                {
                    X = pos.X, Y = pos.Y, Z = pos.Z,
                    Kind = kind,
                    Serves = serves,
                    BlockCode = block.Code?.ToShortString() ?? "",
                    VillageId = v.Id
                };
                v.Facilities.Add(facility);
                pois?.AddPOI(facility);
            }
        }

        public static VillageFacility FacilityAt(Village v, BlockPos pos)
        {
            foreach (VillageFacility f in v.Facilities)
            {
                if (f.X == pos.X && f.Y == pos.Y && f.Z == pos.Z) return f;
            }
            return null;
        }

        // --- ownership ---------------------------------------------------------------

        public static int CountOf(Village v, EnumFacilityKind kind)
        {
            int n = 0;
            foreach (VillageFacility f in v.Facilities) if (f.Kind == kind) n++;
            return n;
        }

        public static int FreeCountOf(Village v, EnumFacilityKind kind)
        {
            int n = 0;
            foreach (VillageFacility f in v.Facilities) if (f.Kind == kind && f.IsFree) n++;
            return n;
        }

        /// <summary>The bed belonging to this villager, or null.</summary>
        public static VillageFacility BedOf(Village v, long entityId)
        {
            if (v == null) return null;
            foreach (VillageFacility f in v.Facilities)
            {
                if (f.Kind == EnumFacilityKind.Bed && f.OwnerEntityId == entityId) return f;
            }
            return null;
        }

        /// <summary>
        /// Gives a villager a bed if there is one going, nearest to where they are.
        ///
        /// Nearest rather than first so a village that spreads out does not have everyone
        /// walking past three empty houses to reach the one at the far end.
        /// </summary>
        public VillageFacility AssignBed(Village v, FFVillager villager)
        {
            if (v == null || villager == null) return null;

            VillageFacility already = BedOf(v, villager.EntityId);
            if (already != null) return already;

            VillageFacility best = null;
            double bestDist = double.MaxValue;
            Vec3d at = villager.Pos.XYZ;

            foreach (VillageFacility f in v.Facilities)
            {
                if (f.Kind != EnumFacilityKind.Bed || !f.IsFree) continue;
                double d = f.Position.SquareDistanceTo(at);
                if (d < bestDist) { bestDist = d; best = f; }
            }

            if (best != null)
            {
                best.OwnerEntityId = villager.EntityId;
                sapi.Logger.Notification("[F&F] {0} took the bed at {1}.",
                    villager.GivenName == "" ? "#" + villager.EntityId : villager.GivenName, best.Pos);
            }
            return best;
        }

        /// <summary>Hands out beds to anyone in the village who has not got one.</summary>
        public int AssignBeds(Village v)
        {
            if (v == null) return 0;

            // A bed whose owner is gone is a free bed. Nobody is coming back for it.
            var alive = new HashSet<long>(v.MemberIds);
            foreach (VillageFacility f in v.Facilities)
            {
                if (f.OwnerEntityId != 0 && !alive.Contains(f.OwnerEntityId)) f.OwnerEntityId = 0;
            }

            int given = 0;
            foreach (FFVillager villager in LoadedMembers(v.Id))
            {
                if (BedOf(v, villager.EntityId) != null) continue;
                if (AssignBed(v, villager) != null) given++;
            }
            return given;
        }

        /// <summary>Whether the village has a workstation for this trade at all.</summary>
        public static bool HasStationFor(Village v, EnumTrade trade)
        {
            if (v == null) return false;
            foreach (VillageFacility f in v.Facilities)
            {
                if (f.Kind == EnumFacilityKind.Workstation && f.Serves == trade) return true;
            }
            return false;
        }

        /// <summary>A readable breakdown for the debug output.</summary>
        public static string DescribeFacilities(Village v)
        {
            int beds = CountOf(v, EnumFacilityKind.Bed);
            int freeBeds = FreeCountOf(v, EnumFacilityKind.Bed);

            var byTrade = new Dictionary<EnumTrade, int>();
            foreach (VillageFacility f in v.Facilities)
            {
                if (f.Kind != EnumFacilityKind.Workstation) continue;
                byTrade.TryGetValue(f.Serves, out int n);
                byTrade[f.Serves] = n + 1;
            }

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Beds       " + beds + " total, " + freeBeds + " free, "
                          + (beds - freeBeds) + " taken, population " + v.MemberIds.Count);

            if (byTrade.Count == 0)
            {
                sb.Append("Stations   none");
            }
            else
            {
                var parts = new List<string>();
                foreach (var kv in byTrade) parts.Add(kv.Value + "x " + kv.Key.ToString().ToLowerInvariant());
                sb.Append("Stations   " + string.Join(", ", parts));
            }
            return sb.ToString();
        }
    }
}

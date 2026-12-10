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

        /// <summary>Fragments mapped to "none": not a station, though a shorter fragment inside them is (barrelcactus, barrel).</summary>
        private readonly HashSet<string> notStationCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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
                        if (string.Equals(kv.Value, "none", StringComparison.OrdinalIgnoreCase))
                        {
                            notStationCodes.Add(kv.Key.ToLowerInvariant());
                        }
                        else if (Enum.TryParse(kv.Value, true, out EnumTrade trade))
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

        /// <summary>
        /// Recognise's answer per block id. The answer depends only on the block type and
        /// on facilities.json, which is read once at startup, so it never goes stale.
        ///
        /// A full scan of a tier 5 claim visits over a million positions, and each one used
        /// to lower-case the block's code into a new string and walk every workstation
        /// fragment with a Contains, on the main thread inside SetTier. Almost all of those
        /// positions are a handful of block types, so after the first of each the answer
        /// is one dictionary lookup.
        /// </summary>
        private readonly Dictionary<int, (bool ok, EnumFacilityKind kind, EnumTrade serves)> recognised =
            new Dictionary<int, (bool, EnumFacilityKind, EnumTrade)>();

        /// <summary>Block ids already known not to be a facility. See Recognise.</summary>
        private bool[] notFacility = Array.Empty<bool>();

        /// <summary>What a block at this position counts as, if anything.</summary>
        private bool Recognise(Block block, out EnumFacilityKind kind, out EnumTrade serves)
        {
            if (block == null)
            {
                kind = EnumFacilityKind.Bed;
                serves = EnumTrade.Forager;
                return false;
            }

            // The common answer, "not a facility", from an array before the dictionary.
            // A full scan asks this a million times at tier 5 and almost every ask is a
            // no for one of a few dozen ids, so an array read in place of a hash lookup
            // is most of the scan's own cost. A no from RecogniseUncached always comes
            // with Bed and Forager in its outs, which is what this hands back.
            int id = block.BlockId;
            if (id >= 0 && id < notFacility.Length && notFacility[id])
            {
                kind = EnumFacilityKind.Bed;
                serves = EnumTrade.Forager;
                return false;
            }

            if (!recognised.TryGetValue(block.BlockId, out var answer))
            {
                bool ok = RecogniseUncached(block, out EnumFacilityKind k, out EnumTrade s);
                answer = (ok, k, s);
                recognised[block.BlockId] = answer;
            }

            if (!answer.ok && id >= 0)
            {
                if (id >= notFacility.Length) Array.Resize(ref notFacility, Math.Max(id + 1, Math.Max(1024, notFacility.Length * 2)));
                notFacility[id] = true;
            }

            kind = answer.kind;
            serves = answer.serves;
            return answer.ok;
        }

        /// <summary>Whether this block's block entity is the engine's bed, or a subclass of it.</summary>
        private bool HasBedEntity(Block block)
        {
            if (string.IsNullOrEmpty(block?.EntityClass)) return false;
            Type type = sapi.ClassRegistry.GetBlockEntity(block.EntityClass);
            return type != null && typeof(BlockEntityBed).IsAssignableFrom(type);
        }

        private bool RecogniseUncached(Block block, out EnumFacilityKind kind, out EnumTrade serves)
        {
            kind = EnumFacilityKind.Bed;
            serves = EnumTrade.Forager;

            string code = block?.Code?.Path?.ToLowerInvariant();
            if (string.IsNullOrEmpty(code)) return false;

            foreach (string bed in bedCodes)
            {
                if (!code.Contains(bed)) continue;

                // Something a villager can actually lie in. The sleep task mounts the
                // bed's block entity, so a block that merely has "bed" in its name is not
                // one: vanilla strawbedding matched the fragment and counted as housing.
                //
                // What the sleep task needs is the engine's bed block entity, nothing more:
                // it casts to BlockEntityBed and mounts its seat. So the test is that, not
                // "the block is a BlockBed". The old test refused a modded bed with its own
                // block class that uses the vanilla bed block entity, which works, and
                // accepted a BlockBed subclass with some other block entity, which nobody
                // can get into. Every vanilla bed head is both, so vanilla is unchanged.
                if (!HasBedEntity(block)) continue;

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

            // A longer fragment marked none cancels it.
            if (bestFragment != null)
                foreach (string not in notStationCodes)
                    if (not.Length > bestFragment.Length && code.Contains(not)) { bestFragment = null; break; }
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

        /// <summary>
        /// The heights a village looks for beds and workstations at: the configured scan
        /// band, never reaching outside the claim.
        ///
        /// One answer for both ways a facility gets filed. The scan used CentreY-10 to
        /// CentreY+20 and the incremental path used the whole claim, CentreY-24 to
        /// CentreY+40, so a bed placed 25 up was filed by one and silently dropped by the
        /// other on the next tier change, unhousing its owner with no log line.
        /// </summary>
        private static void FacilityBand(Village v, out int yMin, out int yMax)
        {
            var cfg = FFConfig.Current.Village;
            int down = Math.Max(0, Math.Min(cfg.FacilityScanDown, cfg.ClaimDepthBelow));
            int up = Math.Max(0, Math.Min(cfg.FacilityScanUp, cfg.ClaimHeightAbove));
            yMin = Math.Max(1, v.CentreY - down);
            yMax = v.CentreY + up;
        }

        private static bool InFacilityBand(Village v, int x, int y, int z)
        {
            FacilityBand(v, out int yMin, out int yMax);
            int r = v.ClaimRadius;
            return x >= v.CentreX - r && x <= v.CentreX + r
                && z >= v.CentreZ - r && z <= v.CentreZ + r
                && y >= yMin && y <= yMax;
        }

        public int ScanFacilities(Village v)
        {
            long t0 = DevStats.FacilityScan.Begin();
            try { return ScanFacilitiesUntimed(v); }
            finally { DevStats.FacilityScan.End(t0); }
        }

        private int ScanFacilitiesUntimed(Village v)
        {
            if (v == null) return 0;

            // Ownership is worth keeping across a rescan. Losing everyone's bed because
            // somebody typed a command would be a poor way to behave.
            var owners = new Dictionary<string, long>();
            foreach (VillageFacility old in v.Facilities)
            {
                if (old != null && old.OwnerEntityId != 0) owners[old.X + "," + old.Y + "," + old.Z] = old.OwnerEntityId;
            }

            // Keep everything the scan cannot see.
            //
            // WalkBlocks does not load chunks from disk, it skips them, so a scan only
            // ever covers the part of a claim that happens to be resident. Clearing the
            // list first and rebuilding from the walk therefore deleted every bed in an
            // unloaded corner, and a tier 5 claim is far bigger than the loaded region.
            // The result was a town where most of the population was permanently homeless
            // because a rescan quietly forgot where their beds were.
            //
            // Only inside the facility band, though. A demotion shrinks the claim in one
            // step, from 96 to 74 at the top, and anything in the surrendered ring used to
            // be kept forever whenever its chunk happened to be unloaded, registered as a
            // POI that no later scan's box could reach to clean up.
            var kept = new List<VillageFacility>();
            foreach (VillageFacility old in v.Facilities)
            {
                if (old == null) continue;
                if (!IsChunkLoaded(old.X, old.Y, old.Z) && InFacilityBand(v, old.X, old.Y, old.Z)) kept.Add(old);
                else pois?.RemovePOI(old);
            }

            v.Facilities.Clear();
            v.Facilities.AddRange(kept);

            FacilityBand(v, out int yMin, out int yMax);
            int r = v.ClaimRadius;
            var min = new BlockPos(v.CentreX - r, yMin, v.CentreZ - r, 0);
            var max = new BlockPos(v.CentreX + r, yMax, v.CentreZ + r, 0);

            sapi.World.BlockAccessor.WalkBlocks(min, max, (block, x, y, z) =>
            {
                if (!Recognise(block, out EnumFacilityKind kind, out EnumTrade serves)) return;

                // Where two claims already overlap, from a save made before founding
                // refused that, the spot belongs to the nearer centre only. Otherwise both
                // walks file the same bed with two owners and two POIs at one position.
                if (byId.Count > 1 && VillageAt(new BlockPos(x, y, z, 0)) != v) return;

                // A bed or workstation on a player's land claim is theirs to use, not the
                // village's, unless the claim lets everyone use what is in it.
                if (!LandClaims.Allows(v, x, y, z, ClaimAccess.Use)) { HoldForClaim(v, x, y, z); return; }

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
                // what its village left instructions for, or for the whole session when
                // the village data did not load in full and its village may be alive.
                if (MustHoldCrateOf(crate.VillageId))
                {
                    handling = EnumHandling.PreventDefault;
                    byPlayer?.SendIngameError("ffstorehouse", "This storehouse is still being settled. Try again in a moment.");
                }
                return;
            }

            // A crate that is not the one on record is not the village's storehouse, only
            // something carrying its id (a WorldEdit copy, most likely). Let it come apart:
            // its block entity clears the shelf copy rather than spilling it, and does not
            // put it back, which would repoint the village's storehouse at the copy.
            // Nor does it drop a crate of its own: it was never anybody's to pick up.
            if (IsUnrecordedStorehouse(crate))
            {
                dropQuantityMultiplier = 0;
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

            ReconcileFacilityAt(pos, true);

            // **And the four neighbours.**
            //
            // A bed is two blocks, and only the head is a facility, and the event always
            // names the other half. Breaking the feet fires a break event for the feet,
            // and the engine then takes the head out with a raw SetBlock inside
            // BlockBed.OnBlockRemoved, which fires nothing. So the head's facility and its
            // owner survived with no bed under them: counted as housing, never freed, and
            // slept in by nobody. Placing is the mirror image: BlockBed.TryPlaceBlock puts
            // the feet at the clicked position, which is the one DidPlaceBlock reports,
            // and the head one block along, so a placed bed was never filed until the
            // next full scan. Looking next door after every change, both ways, is how the
            // event that did fire catches the half it did not name.
            foreach (BlockFacing face in BlockFacing.HORIZONTALS)
            {
                ReconcileFacilityAt(pos.AddCopy(face), true);
            }
        }

        /// <summary>
        /// Makes every village's facility list agree with the block now at this spot.
        ///
        /// A facility whose block is gone, or has become a different kind of facility, is
        /// dropped from every village that lists it, not only the nearest. With
        /// <paramref name="mayAdd"/>, a block that is a facility is then filed with the
        /// village whose claim it is in. That second half covers a facility replaced by a
        /// different one in a single placement, which used to do nothing at all because
        /// the old code only acted when "was a facility" and "is a facility" disagreed.
        /// </summary>
        private void ReconcileFacilityAt(BlockPos pos, bool mayAdd)
        {
            Block block = sapi.World.BlockAccessor.GetBlock(pos);
            bool isFacility = Recognise(block, out EnumFacilityKind kind, out EnumTrade serves);

            foreach (Village v in byId.Values)
            {
                VillageFacility existing = FacilityAt(v, pos);
                if (existing == null) continue;

                bool same = isFacility && existing.Kind == kind
                            && (kind == EnumFacilityKind.Bed || existing.Serves == serves);
                if (same) continue;

                DropFacility(v, existing);
            }

            if (!mayAdd || !isFacility) return;

            Village home = VillageAt(pos);
            if (home == null || FacilityAt(home, pos) != null) return;
            if (!InFacilityBand(home, pos.X, pos.Y, pos.Z)) return;
            if (!LandClaims.Allows(home, pos, ClaimAccess.Use)) { HoldForClaim(home, pos.X, pos.Y, pos.Z); return; }

            var facility = new VillageFacility
            {
                X = pos.X, Y = pos.Y, Z = pos.Z,
                Kind = kind,
                Serves = serves,
                BlockCode = block.Code?.ToShortString() ?? "",
                VillageId = home.Id
            };
            home.Facilities.Add(facility);
            pois?.AddPOI(facility);
        }

        private void DropFacility(Village v, VillageFacility f)
        {
            pois?.RemovePOI(f);
            v.Facilities.Remove(f);
            if (f.OwnerEntityId != 0)
            {
                sapi.Logger.Notification("[F&F] {0} lost a {1} at {2} that somebody was using.",
                    v.Name, f.Kind.ToString().ToLowerInvariant(), f.Pos);
            }
        }

        /// <summary>
        /// Drops every facility whose block is no longer what it was, wherever its chunk is
        /// in memory. Once a day.
        ///
        /// The block events only see a player placing or breaking. An explosion, another
        /// mod's SetBlock, WorldEdit or a bed's other half being removed underneath it all
        /// change the world without a word, and before this the only thing that ever
        /// noticed was a full rescan, which happens on founding, on a tier change and when
        /// somebody types the command. A village has a few hundred facilities at most, so
        /// checking each one is cheap; it is the full walk that is not.
        /// </summary>
        private void PruneFacilities(Village v)
        {
            if (v == null || v.Facilities.Count == 0) return;

            IBlockAccessor ba = sapi.World.BlockAccessor;
            var gone = new List<VillageFacility>();

            foreach (VillageFacility f in v.Facilities)
            {
                if (f == null) continue;

                // Claimed since it was filed. No need for the chunk: claims are in memory.
                if (!LandClaims.Allows(v, f.X, f.Y, f.Z, ClaimAccess.Use)) { gone.Add(f); HoldForClaim(v, f.X, f.Y, f.Z); continue; }

                if (!IsChunkLoaded(f.X, f.Y, f.Z)) continue;

                Block block = ba.GetBlock(new BlockPos(f.X, f.Y, f.Z, 0));
                bool still = Recognise(block, out EnumFacilityKind kind, out EnumTrade serves)
                             && kind == f.Kind
                             && (kind == EnumFacilityKind.Bed || serves == f.Serves);
                if (!still) gone.Add(f);
            }

            foreach (VillageFacility f in gone) DropFacility(v, f);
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
                if (f.Kind != EnumFacilityKind.Workstation || f.Serves != trade) continue;
                // A smith works only at an anvil (AiTaskVillagerSmith). A forge, mould or
                // crucible alone, a player's or a ruin's, is not a smithy.
                if (trade == EnumTrade.Smith && (f.BlockCode == null || !f.BlockCode.Contains("anvil"))) continue;
                return true;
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

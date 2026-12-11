using System;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Every village in the world, and the only thing allowed to create or destroy one.
    ///
    /// Server side only. Villages are server state; the client is told what it needs to
    /// see and nothing more.
    ///
    /// Saved into the world file rather than a mod config, because a village belongs to
    /// a world the way a chunk does. Stored as JSON: there are dozens of villages at
    /// most, JSON survives a field being added without a migration step, and when
    /// something goes wrong the save data can be read by a human.
    /// </summary>
    public partial class VillageRegistry : ModSystem
    {
        /// <summary>Bump only if the shape changes in a way old data cannot survive.</summary>
        public const int SaveFormatVersion = 1;

        private const string SaveKey = "foundriesfrontiers:villages";

        private ICoreServerAPI sapi;

        private readonly Dictionary<long, Village> byId = new Dictionary<long, Village>();
        private long nextId = 1;

        /// <summary>
        /// Loaded members per village. Rebuilt from entity load events rather than
        /// persisted, because it only ever describes what is in memory right now.
        /// </summary>
        private readonly Dictionary<long, List<FFVillager>> loadedMembers =
            new Dictionary<long, List<FFVillager>>();

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

        /// <summary>Runs after the culture table is loaded, so village names can use it.</summary>
        public override double ExecuteOrder() => 0.3;

        public override void StartServerSide(ICoreServerAPI api)
        {
            base.StartServerSide(api);
            sapi = api;

            api.Event.SaveGameLoaded += OnSaveGameLoaded;
            api.Event.GameWorldSave += OnGameWorldSave;

            // The day clock. Checked on a real-time timer rather than every tick because
            // a day is the smallest unit anything here cares about, and a village that
            // notices the date five seconds late is indistinguishable from one that does not.
            api.Event.RegisterGameTickListener(OnDayCheck, 5000);

            // E15: villages founding themselves near players, a few cells at a time.
            api.Event.RegisterGameTickListener(OnWorldgenCheck, 15000);
            HookWorldgenRegions();
            HookLogging();

            LoadFacilityConfig(api);

            // Keeping the facility list current as the world changes, so a scan is only
            // ever needed when something happened that these did not see.
            // Refusing a break has to happen here, where the engine is still asking.
            // Doing it in Block.OnBlockBroken is too late: the client has already
            // predicted the break and taken its own block entity apart, which leaves a
            // crate standing that nothing can open.
            api.Event.BreakBlock += OnBreakBlock;

            api.Event.DidPlaceBlock += (player, id, sel, stack) => NoticeBlockChanged(sel?.Position);
            api.Event.DidBreakBlock += (player, id, sel) => NoticeBlockChanged(sel?.Position);

            api.Event.OnEntityLoaded += OnEntityAppeared;
            api.Event.OnEntitySpawn += OnEntityAppeared;
            api.Event.OnEntityDespawn += OnEntityDespawn;
            HookSpawns();
            StartCaravans(api);
            StartRoads(api);
            StartStall(api);
        }

        // --- the collection --------------------------------------------------------

        public IReadOnlyCollection<Village> All => byId.Values;

        public int Count => byId.Count;

        public Village Get(long id) => byId.TryGetValue(id, out Village v) ? v : null;

        /// <summary>
        /// The ids that do exist, for error messages. Ids are never reused, so after a
        /// few rounds of testing they are nowhere near 1 and "no village with id 1" is
        /// only useful if it also says what the ids actually are.
        /// </summary>
        public string IdList()
        {
            if (byId.Count == 0) return "there are no villages at all";
            var parts = new List<string>();
            foreach (Village v in byId.Values) parts.Add("#" + v.Id + " " + v.Name);
            return "existing: " + string.Join(", ", parts);
        }

        /// <summary>
        /// The village whose claim contains this position. If claims overlap, which they
        /// should not but might after a tier bump, the nearer centre wins.
        /// </summary>
        public Village VillageAt(BlockPos pos)
        {
            Village best = null;
            double bestDist = double.MaxValue;

            foreach (Village v in byId.Values)
            {
                if (!v.Contains(pos)) continue;
                double d = v.HorizontalDistanceTo(pos);
                if (d < bestDist) { bestDist = d; best = v; }
            }
            return best;
        }

        /// <summary>Nearest village centre within maxBlocks, claim or no claim.</summary>
        public Village Nearest(BlockPos pos, double maxBlocks = double.MaxValue)
        {
            Village best = null;
            double bestDist = maxBlocks;

            foreach (Village v in byId.Values)
            {
                double d = v.HorizontalDistanceTo(pos);
                if (d <= bestDist) { bestDist = d; best = v; }
            }
            return best;
        }

        /// <summary>
        /// Founds a village. Returns null with a reason if the site is not usable, which
        /// is deliberately the only way to fail: callers should never have to pre-check.
        /// </summary>
        public Village Create(BlockPos centre, string cultureCode, string name, out string error, IPlayer founder = null)
        {
            error = null;

            if (centre == null) { error = "No position given."; return null; }

            // A new id handed out now could be one the unread data already uses, and it
            // would go onto a crate, a cairn and villagers that outlive the session.
            // Unread villages too: their centres and claims are not in memory, so the
            // spacing test below could found a village on top of one.
            if (saveUnreadable || unreadVillages.Count > 0)
            {
                error = "Some village save data did not load, so no village can be founded until it is fixed. The log says why.";
                return null;
            }

            var cultures = sapi.ModLoader.GetModSystem<CultureSystem>();
            if (!cultures.Has(cultureCode))
            {
                // The default was used here without asking whether it exists. If it did
                // not load, every village founded carried a code that resolved to nothing.
                string fallback = cultures.FallbackCode;
                if (fallback == null)
                {
                    error = "No cultures are loaded, so there is nobody to found a village. The log says why.";
                    return null;
                }
                if (!string.IsNullOrWhiteSpace(cultureCode))
                {
                    sapi.Logger.Warning("[F&F] No culture called '{0}'. Founding as {1}.", cultureCode, fallback);
                }
                cultureCode = fallback;
            }

            double minGap = FFConfig.Current.Village.MinBlocksBetweenCentres;

            // **Claims are squares, so spacing has to be tested per axis as well.**
            //
            // The Euclidean gap alone let two centres on a diagonal sit 220 apart and only
            // 155 apart along each axis, and two tier 5 claims of 96 then overlapped by 36
            // blocks a side. In the overlap the same bed was filed by both villages with
            // two owners, and both could site plots on the same ground. Two boxes are
            // apart when they are apart along at least one axis, by more than the two
            // largest claims the config allows put together.
            int widest = LargestClaimRadius();
            int axisGap = widest * 2 + 1;

            foreach (Village other in byId.Values)
            {
                double d = other.HorizontalDistanceTo(centre);
                int along = Math.Max(Math.Abs(other.CentreX - centre.X), Math.Abs(other.CentreZ - centre.Z));

                if (d < minGap)
                {
                    error = "Too close to " + other.Name + " (" + (int)d + " blocks, minimum is " + (int)minGap + ").";
                }
                else if (along < axisGap)
                {
                    error = "Too close to " + other.Name + ": their claims could overlap once both are grown ("
                          + along + " blocks apart along the nearer axis, a claim reaches " + widest
                          + ", so at least " + axisGap + " are needed).";
                }
                else continue;

                sapi.Logger.Notification("[F&F] Refused a village at {0}: {1}", centre, error);
                return null;
            }

            // **Not on somebody else's land.** The cairn and the storehouse go up at the
            // centre, and a village founded inside a player's claim would put both on
            // ground that player has said is theirs. The founder's own claim is fine when
            // the config says so, which is why the check needs to know who is founding.
            LandClaim inClaim = LandClaims.BlockingAt(new Village { FounderUid = founder?.PlayerUID },
                centre.X, centre.Y, centre.Z, ClaimAccess.Build);
            if (inClaim != null)
            {
                error = "That is inside land claimed by " + LandClaims.OwnerName(inClaim) + ". A village is not founded on claimed land.";
                sapi.Logger.Notification("[F&F] Refused a village at {0}: {1}", centre, error);
                return null;
            }

            // The id is fixed before the name is picked. Object initialisers run in source
            // order, so with Id = nextId++ first, the fallback name read an id that had
            // already moved on and village #5 was called "Settlement 6".
            long id = nextId;
            string chosen = string.IsNullOrWhiteSpace(name) ? PickName(cultureCode, id) : name.Trim();
            nextId++;

            var village = new Village
            {
                Id = id,
                CultureCode = cultureCode,
                Name = chosen,
                Tier = 0,
                CropDeathsRepaired = true,
                FoundedTotalDays = sapi.World.Calendar.TotalDays,
                FounderUid = founder?.PlayerUID,
                FounderName = founder?.PlayerName,
                CentreX = centre.X,
                CentreY = centre.Y,
                CentreZ = centre.Z,
                LastSimulatedDay = Math.Floor(sapi.World.Calendar.TotalDays)
            };

            byId[village.Id] = village;
            loadedMembers[village.Id] = new List<FFVillager>();

            PlaceMarker(village);
            PlaceStorehouse(village);
            ScanFacilities(village);
            EnsureFoundingSeed(village);
            GrantStartingStock(village);

            FFLog.Village(village, FFLog.Cat.General, "Founded {0} at {1}", village, centre);
            return village;
        }

        /// <summary>
        /// The village dies but its remains stay in the world.
        ///
        /// This is the path H1 and H2 will use when a settlement fails: the cairn is left
        /// standing as a grave marker with the name still on it, and the storehouse turns
        /// into an ordinary lootable box holding what was not carried away. Removing the
        /// record afterwards is what makes the ground free for a reclamation later.
        ///
        /// Distinct from Remove, which is a clean delete for testing and leaves nothing.
        /// </summary>
        public bool Abandon(long id, out string report)
        {
            report = null;
            if (!byId.TryGetValue(id, out Village v)) return false;

            float fraction = GameMath.Clamp(FFConfig.Current.Village.RuinLootFraction, 0f, 1f);

            // What the ruin is meant to hold, worked out now while the ledger still exists.
            // The crate may not be in memory, and by the time it is the village is gone.
            var loot = new float[VillageResources.Count];
            foreach (EnumVillageResource pool in VillageResources.All)
            {
                loot[(int)pool] = Math.Max(0f, v.Ledger.Get(pool) * fraction);
            }

            var remains = new VillageRemains
            {
                VillageId = v.Id, Name = v.Name, Ruin = true, Tier = v.Tier, Loot = loot
            };

            string storeLine;
            if (!v.HasStorehouse)
            {
                storeLine = "It had no storehouse standing.";
            }
            else
            {
                var pos = new BlockPos(v.StorehouseX, v.StorehouseY, v.StorehouseZ, 0);
                if (!IsChunkLoaded(pos.X, pos.Y, pos.Z))
                {
                    remains.SetStorehouse(pos);
                    storeLine = "Its storehouse is in ground nobody has loaded. What is left of "
                              + Describe(loot) + " will be set out in it when that ground next loads.";
                }
                else if (sapi.World.BlockAccessor.GetBlockEntity(pos) is BlockEntityStorehouse crate
                         && crate.VillageId == v.Id && !crate.Abandoned)
                {
                    // Report what actually went in the box, not what was asked for. The
                    // crate holds at most a row of stacks per pool, so a town with ten
                    // thousand stone does not leave four thousand in one crate.
                    float[] placed = crate.AbandonWith(v.Name, v.Tier, loot);
                    string held = Describe(placed);
                    storeLine = held == null ? "Its storehouse is empty." : "Left in the storehouse: " + held + ".";
                }
                else
                {
                    storeLine = "Its storehouse was already gone.";
                }
            }

            if (v.HasMarker)
            {
                var pos = new BlockPos(v.MarkerX, v.MarkerY, v.MarkerZ, 0);
                if (!IsChunkLoaded(pos.X, pos.Y, pos.Z))
                {
                    remains.SetMarker(pos);
                }
                else if (sapi.World.BlockAccessor.GetBlockEntity(pos) is BlockEntityVillageCairn cairn
                         && cairn.VillageId == v.Id)
                {
                    cairn.RuinedName = v.Name;
                    cairn.VillageId = 0;
                    cairn.MarkDirty(true);
                }
            }

            ReleaseEveryone(v);
            Forget(v);
            KeepRemains(remains);

            report = v.Name + " is abandoned. " + storeLine
                   + (remains.HasMarker ? " Its cairn will be marked as a ruin when that ground next loads." : "");
            sapi.Logger.Notification("[F&F] {0}", report);
            return true;
        }

        /// <summary>"12 stone, 3 wood", or null when every amount is too small to show.</summary>
        private static string Describe(float[] amounts)
        {
            var parts = new List<string>();
            foreach (EnumVillageResource pool in VillageResources.All)
            {
                float amount = amounts != null && (int)pool < amounts.Length ? amounts[(int)pool] : 0;
                if (amount >= 0.05f) parts.Add(amount.ToString("0.#") + " " + pool.ToString().ToLowerInvariant());
            }
            return parts.Count == 0 ? null : string.Join(", ", parts);
        }

        /// <summary>
        /// Lets every loaded member go. Unloaded ones find out when they next load, because
        /// OnEntityAppeared treats a villager whose village is gone as an orphan.
        /// </summary>
        private void ReleaseEveryone(Village v)
        {
            // Copied, because nothing here should depend on the list staying put while
            // villagers are let go.
            foreach (FFVillager villager in new List<FFVillager>(LoadedMembers(v.Id)))
            {
                villager.VillageId = 0;

                // Their plot belonged to the village too. RemovePlot already clears this;
                // Remove and Abandon did not, so the two paths disagreed about whether a
                // villager with no village could still have a plot id.
                villager.ClearPlot();
                villager.RefreshNameTag();
            }
        }

        /// <summary>Drops the record and everything in memory that hangs off it.</summary>
        private void Forget(Village v)
        {
            if ((v.PlayerTabs?.Count ?? 0) > 0 || v.CoinPurse > 0)
                FFLog.Info(FFLog.Cat.Trade, "{0} is gone, and with it {1} gears in its purse and the stall credit of {2} player(s).",
                    v.Name, v.CoinPurse, v.PlayerTabs?.Count ?? 0);
            if ((v.Piles?.Count ?? 0) > 0)
                FFLog.Info(FFLog.Cat.Work, "{0} is gone, and with it {1} pile(s) left for its courier.", v.Name, v.Piles.Count);
            UnregisterFacilities(v);
            HideClaimEverywhere(v.Id);
            HidePlotsEverywhere(v.Id);
            byId.Remove(v.Id);
            loadedMembers.Remove(v.Id);
            seenToday.Remove(v.Id);
            claimWatchedToday.Remove(v.Id);

            // Rate limits keyed by village id. Ids are never reused so these could not
            // misfire, but they were never removed either and simply accumulated.
            surveyRetryDay.Remove(v.Id);
            surveyRetryAttempt.Remove(v.Id);
            repairRefusals.Remove((v.Id, RepairCairn));
            repairRefusals.Remove((v.Id, RepairStorehouse));
            ForgetWellRecords(v.Id);
        }

        /// <summary>
        /// Removes a village and releases everyone in it. Members are not killed: they
        /// become unaffiliated, which is what an orphaned villager is.
        ///
        /// This is the clean delete. A village that actually failed should go through
        /// Abandon instead, which leaves the ruin behind.
        /// </summary>
        public bool Remove(long id)
        {
            if (!byId.TryGetValue(id, out Village v)) return false;

            ReleaseEveryone(v);

            // Either half may be in ground nobody has loaded, and then it cannot be taken
            // out today. It is written down instead and taken out when the ground loads.
            // Before this the record was deleted regardless, and what was left behind was
            // a real cairn and a real, full crate carrying the id of a village that no
            // longer existed, which the break refusal then waved through.
            var remains = new VillageRemains { VillageId = v.Id, Name = v.Name, Ruin = false };
            var markerAt = new BlockPos(v.MarkerX, v.MarkerY, v.MarkerZ, 0);
            var storeAt = new BlockPos(v.StorehouseX, v.StorehouseY, v.StorehouseZ, 0);
            if (!ClearMarker(v)) remains.SetMarker(markerAt);
            if (!ClearStorehouse(v)) remains.SetStorehouse(storeAt);

            Forget(v);
            KeepRemains(remains);

            sapi.Logger.Notification("[F&F] Removed village {0}{1}", v,
                remains.Pending ? ". Its cairn or storehouse is in unloaded ground and will be cleared when that loads." : "");
            return true;
        }

        // --- what a dead village leaves behind ----------------------------------------

        /// <summary>
        /// The parts of a removed or abandoned village that were in unloaded ground when it
        /// went, and what should happen to them.
        ///
        /// Saved with the world, because the ground may not load again until after a
        /// restart, and a crate still holding a dead village's stores must not come back
        /// as anything but what it was meant to become.
        /// </summary>
        public class VillageRemains
        {
            [JsonProperty] public long VillageId;
            [JsonProperty] public string Name = "";

            /// <summary>True for Abandon (leave a ruin), false for Remove (leave nothing).</summary>
            [JsonProperty] public bool Ruin;

            /// <summary>The village's tier when it went, which decides the shape of the loot.</summary>
            [JsonProperty] public int Tier;

            /// <summary>Value per pool the ruin is meant to hold. Ignored for a removal.</summary>
            [JsonProperty] public float[] Loot;

            [JsonProperty] public bool HasStorehouse;
            [JsonProperty] public int StorehouseX, StorehouseY, StorehouseZ;

            [JsonProperty] public bool HasMarker;
            [JsonProperty] public int MarkerX, MarkerY, MarkerZ;

            [JsonIgnore] public bool Pending => HasStorehouse || HasMarker;

            public void SetStorehouse(BlockPos p)
            {
                HasStorehouse = true; StorehouseX = p.X; StorehouseY = p.Y; StorehouseZ = p.Z;
            }

            public void SetMarker(BlockPos p)
            {
                HasMarker = true; MarkerX = p.X; MarkerY = p.Y; MarkerZ = p.Z;
            }
        }

        private readonly List<VillageRemains> remainsPending = new List<VillageRemains>();

        private void KeepRemains(VillageRemains r)
        {
            if (r != null && r.Pending) remainsPending.Add(r);
        }

        /// <summary>
        /// Whether a crate carrying this village id, with no living village behind it,
        /// must be held as it is rather than treated as an ordinary box: its village left
        /// instructions for the storehouse that have not run yet, or the village data did
        /// not load in full and the village may well be alive in the part that was lost.
        /// </summary>
        public bool MustHoldCrateOf(long villageId)
        {
            if (villageId == 0) return false;
            if (!villagesTrusted) return true;
            foreach (VillageRemains r in remainsPending)
            {
                if (r.VillageId == villageId && r.HasStorehouse) return true;
            }
            return false;
        }

        /// <summary>
        /// Deals with every waiting part whose ground is now in memory. Cheap: a dead
        /// village has at most two parts, and there are never many dead villages.
        /// </summary>
        private void SettleRemains()
        {
            if (remainsPending.Count == 0) return;

            for (int i = remainsPending.Count - 1; i >= 0; i--)
            {
                VillageRemains r = remainsPending[i];

                if (r.HasStorehouse && IsChunkLoaded(r.StorehouseX, r.StorehouseY, r.StorehouseZ))
                {
                    SettleStorehouse(r);
                }

                if (r.HasMarker && IsChunkLoaded(r.MarkerX, r.MarkerY, r.MarkerZ))
                {
                    SettleMarker(r);
                }

                if (!r.Pending) remainsPending.RemoveAt(i);
            }
        }

        private void SettleStorehouse(VillageRemains r)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var pos = new BlockPos(r.StorehouseX, r.StorehouseY, r.StorehouseZ, 0);

            // Asked here as well as by the sweep, because SettleOrphan runs from a queued
            // task and the column may have unloaded since. A null block entity from an
            // unloaded chunk is not "the crate is gone", and the instructions are kept.
            if (!IsChunkLoaded(pos.X, pos.Y, pos.Z)) return;

            // Only the crate that was this village's. Anything else standing there now is
            // somebody else's business and is left alone.
            if (ba.GetBlockEntity(pos) is BlockEntityStorehouse crate
                && crate.VillageId == r.VillageId && !crate.Abandoned)
            {
                if (r.Ruin)
                {
                    float[] placed = crate.AbandonWith(r.Name, r.Tier, r.Loot);
                    string held = Describe(placed);
                    sapi.Logger.Notification("[F&F] The ground under {0}'s storehouse loaded. {1}",
                        r.Name, held == null ? "It is empty." : "Left in it: " + held + ".");
                }
                else
                {
                    crate.Inventory?.Clear();
                    ba.SetBlock(0, pos);
                    sapi.Logger.Notification("[F&F] Took {0}'s storehouse out at {1}, now its ground has loaded.", r.Name, pos);
                }
            }

            r.HasStorehouse = false;
        }

        private void SettleMarker(VillageRemains r)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var pos = new BlockPos(r.MarkerX, r.MarkerY, r.MarkerZ, 0);

            if (ba.GetBlockEntity(pos) is BlockEntityVillageCairn cairn && cairn.VillageId == r.VillageId)
            {
                if (r.Ruin)
                {
                    cairn.RuinedName = r.Name;
                    cairn.VillageId = 0;
                    cairn.MarkDirty(true);
                }
                else
                {
                    ba.SetBlock(0, pos);
                }
            }

            r.HasMarker = false;
        }

        /// <summary>
        /// True when a crate carries a living village's id but is not the crate the village
        /// has on record. A WorldEdit copy of a storehouse carries its village id with it,
        /// and until now nothing ever asked whether a crate claiming a village was the one
        /// that village knew about. Says nothing about whether the recorded one still
        /// stands, which is what IsCopyOfLiveStorehouse adds.
        /// </summary>
        public bool IsUnrecordedStorehouse(BlockEntityStorehouse crate)
        {
            if (crate == null || crate.Abandoned || crate.VillageId == 0 || crate.Pos == null) return false;
            Village v = Get(crate.VillageId);
            if (v == null) return false;

            // A village with no storehouse on record has no crate at all, so anything
            // carrying its id is not it. Read the other way, a copy left standing after the
            // real crate went could be put back as the record by the break safety net.
            if (!v.HasStorehouse) return true;
            return v.StorehouseX != crate.Pos.X || v.StorehouseY != crate.Pos.Y || v.StorehouseZ != crate.Pos.Z;
        }

        /// <summary>
        /// True only when the village's recorded crate is loaded, standing, still the
        /// village's, and is not this one. That is the case that can only be a copy: a
        /// crate that legitimately moved was recorded at its new spot by PlaceStorehouse,
        /// and the old one was taken out first. An unloaded recorded crate proves nothing,
        /// so the answer then is false and the crate is left alone.
        /// </summary>
        public bool IsCopyOfLiveStorehouse(BlockEntityStorehouse crate)
        {
            if (!IsUnrecordedStorehouse(crate)) return false;
            Village v = Get(crate.VillageId);
            if (!v.HasStorehouse) return false;
            if (!IsChunkLoaded(v.StorehouseX, v.StorehouseY, v.StorehouseZ)) return false;

            var at = new BlockPos(v.StorehouseX, v.StorehouseY, v.StorehouseZ, 0);
            return sapi.World.BlockAccessor.GetBlockEntity(at) is BlockEntityStorehouse real
                && real != crate && real.VillageId == v.Id && !real.Abandoned;
        }

        /// <summary>
        /// Called by a storehouse that has just loaded pointing at a village that does not
        /// exist. Settles it on the spot if its village left instructions, rather than
        /// leaving it to the next day-clock tick, because until then it is a full crate
        /// that nothing protects.
        ///
        /// A crate with no instructions is a leftover from a build that deleted the record
        /// without them, and nobody can now say whether it was removed or abandoned. It is
        /// treated as abandoned: it keeps RuinLootFraction of what its shelves showed, the
        /// share any ruin keeps, rather than the whole ledger copy, and becomes an ordinary
        /// box. It must not go on looking like a living village's stores.
        ///
        /// Never done when the village data did not load in full. Then the village may be
        /// alive in the part that was lost, and ruining its crate would be permanent.
        /// </summary>
        public void SettleOrphan(BlockEntityStorehouse crate)
        {
            if (crate == null || !villagesTrusted || crate.Abandoned || crate.VillageId == 0) return;
            if (Get(crate.VillageId) != null) return;

            bool recordedElsewhere = false;
            foreach (VillageRemains r in remainsPending)
            {
                if (r.VillageId != crate.VillageId || !r.HasStorehouse) continue;
                if (r.StorehouseX != crate.Pos.X || r.StorehouseY != crate.Pos.Y || r.StorehouseZ != crate.Pos.Z)
                {
                    recordedElsewhere = true;
                    continue;
                }

                SettleStorehouse(r);
                if (!r.Pending) remainsPending.Remove(r);
                return;
            }

            // The dead village's instructions name a different crate, so this one is a copy
            // of it (WorldEdit carries the village id along). Ruining it would set out loot
            // the village never had; the real crate gets its share when its ground loads.
            if (recordedElsewhere)
            {
                sapi.Logger.Warning(
                    "[F&F] The storehouse at {0} claims dead village #{1}, whose storehouse was elsewhere. "
                    + "Treated as a copy: emptied and unlinked.", crate.Pos, crate.VillageId);
                crate.Unbind();
                return;
            }

            float fraction = GameMath.Clamp(FFConfig.Current.Village.RuinLootFraction, 0f, 1f);
            sapi.Logger.Warning(
                "[F&F] The storehouse at {0} belonged to village #{1}, which no longer exists and left no instructions. "
                + "It is a ruin now, keeping {2:0.##} of what it held.",
                crate.Pos, crate.VillageId, fraction);
            crate.BecomeRuinAsItStands(fraction);
        }

        /// <summary>
        /// True once the world's villages have been read in full. False before the save is
        /// read, and false for the whole session if any of it could not be read: a crate
        /// pointing at a missing village may then belong to a living village that was in
        /// the lost part, so no crate is called an orphan and all of them are held.
        /// </summary>
        private bool villagesTrusted;

        /// <summary>The biggest claim radius any tier can reach under the current config.</summary>
        private static int LargestClaimRadius()
        {
            int[] byTier = FFConfig.Current.Village.ClaimRadiusByTier;
            if (byTier == null || byTier.Length == 0) return 32;   // Village.ClaimRadius's own fallback

            int widest = 0;
            foreach (int r in byTier) if (r > widest) widest = r;
            return widest;
        }

        private string PickName(string cultureCode, long id)
        {
            Culture culture = sapi.ModLoader.GetModSystem<CultureSystem>()?.Get(cultureCode);
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Village v in byId.Values) taken.Add(v.Name);

            if (culture != null)
            {
                // A handful of tries at an unused name beats scanning the whole pool,
                // and the fallback below is fine when a culture runs out of names.
                for (int i = 0; i < 12; i++)
                {
                    string candidate = culture.RandomVillageName(sapi.World.Rand);
                    if (candidate != null && !taken.Contains(candidate)) return candidate;
                }
            }

            return "Settlement " + id;
        }

        // --- membership ------------------------------------------------------------

        public IReadOnlyList<FFVillager> LoadedMembers(long villageId)
        {
            if (loadedMembers.TryGetValue(villageId, out List<FFVillager> list)) return list;
            return Array.Empty<FFVillager>();
        }

        /// <summary>Total roster including villagers in unloaded chunks.</summary>
        public int Population(long villageId) => Get(villageId)?.MemberIds.Count ?? 0;

        public bool Join(FFVillager villager, Village village)
        {
            if (villager == null || village == null) return false;

            if (villager.VillageId != 0 && villager.VillageId != village.Id)
            {
                Leave(villager);
            }

            // Taken back in, so no longer on the way out. Left set, a leaver adopted or
            // joined by command was a member who never worked and then expired.
            if (villager.IsLeaving) villager.IsLeaving = false;

            villager.VillageId = village.Id;
            if (!village.MemberIds.Contains(villager.EntityId)) village.MemberIds.Add(villager.EntityId);
            village.MemberMissedDays.Remove(villager.EntityId);
            TrackLoaded(villager, village.Id);

            // An orphan can arrive still carrying a plot id from the village it lost,
            // and plot ids restart at 1 in every village.
            RevalidatePlot(villager, village);
            villager.RefreshNameTag();
            return true;
        }

        public void Leave(FFVillager villager)
        {
            if (villager == null) return;
            LeaveCaravan(villager);

            long id = villager.VillageId;
            if (id != 0)
            {
                Village old = Get(id);
                old?.MemberIds.Remove(villager.EntityId);
                UntrackLoaded(villager, id);

                // And off the old village's plot. Left there, a loaded villager stayed a
                // worker of a plot in a village it no longer belongs to, which kept the
                // plot full and stopped it ever ageing out.
                if (old != null) ReleasePlot(old, villager.EntityId);
            }

            // Whatever plot they held was the old village's. ReleasePlot only clears it
            // when the old village is still on the books.
            if (villager.PlotId != 0) villager.ClearPlot();
            villager.VillageId = 0;
            villager.RefreshNameTag();
        }

        private void TrackLoaded(FFVillager villager, long villageId)
        {
            if (!loadedMembers.TryGetValue(villageId, out List<FFVillager> list))
            {
                list = new List<FFVillager>();
                loadedMembers[villageId] = list;
            }
            if (!list.Contains(villager)) list.Add(villager);
        }

        private void UntrackLoaded(FFVillager villager, long villageId)
        {
            if (loadedMembers.TryGetValue(villageId, out List<FFVillager> list)) list.Remove(villager);
        }

        private void OnEntityAppeared(Entity entity)
        {
            if (entity is not FFVillager villager)
            {
                CheckCaravanRaft(entity);   // a caravan raft left behind
                return;
            }
            villager.LeaveStaleMount();     // before anything that might unmount it
            CheckRaftRider(villager);       // loaded sitting on a caravan raft

            // A caravan member left behind in a chunk when the caravan went out of sight.
            if (IsCaravanGhost(villager)) { RemoveGhost(villager); return; }

            long id = villager.VillageId;
            if (id == 0) return;

            Village village = Get(id);
            if (village == null)
            {
                // Only an orphan if the data says so. While the save is not trusted the
                // village may be alive in the part that did not read, and clearing the id
                // here is saved with the entity, so the villager could never rejoin it.
                if (!villagesTrusted) return;

                // The village this villager remembers is gone. That is an orphan, and
                // the design says orphans look for a new home rather than vanishing.
                // Its plot went with the village.
                villager.VillageId = 0;
                if (villager.PlotId != 0) villager.ClearPlot();
                villager.RefreshNameTag();
                return;
            }

            if (!village.MemberIds.Contains(villager.EntityId)) village.MemberIds.Add(villager.EntityId);
            village.MemberMissedDays.Remove(villager.EntityId);
            TrackLoaded(villager, id);

            // The load-time sweep. A plot removed, retired or handed on while this
            // villager was unloaded could not clear its id, so it is checked here, the
            // first moment the villager is in memory again.
            RevalidatePlot(villager, village);
        }

        private void OnEntityDespawn(Entity entity, EntityDespawnData reason)
        {
            if (entity is not FFVillager villager) return;

            long id = villager.VillageId;
            if (id != 0) UntrackLoaded(villager, id);

            // Taken out of the world by a caravan, or a caravan member's chunk unloading.
            // Before the village check: a caravan record knows them by caravan, not village.
            if (CaravanDespawn(villager, reason)) return;
            if (id == 0) return;

            // A chunk unloading is not leaving the village, so the roster keeps them.
            // Anything else means this villager is not coming back and the roster would
            // otherwise fill up with people who no longer exist.
            //
            // No reason at all is "we do not know", not a death. It used to be filed as
            // one, which took them off the roster and counted a death that may not have
            // happened. Kept on now, and the daily roster check takes them off if they
            // really are gone.
            if (reason == null) return;

            EnumDespawnReason why = reason.Reason;
            bool stillOnRoster =
                why == EnumDespawnReason.Unload ||
                why == EnumDespawnReason.OutOfRange ||
                why == EnumDespawnReason.Disconnect;

            if (!stillOnRoster)
            {
                Village v = Get(id);
                v?.MemberIds.Remove(villager.EntityId);
                v?.MemberMissedDays.Remove(villager.EntityId);

                // Off the plot roster now rather than at the next daily prune, so the
                // worker slot is free for somebody alive today.
                if (v?.Plots != null)
                {
                    foreach (VillagePlot p in v.Plots) p.WorkerIds.Remove(villager.EntityId);
                }
                if (why == EnumDespawnReason.Death)
                {
                    DevStats.Bump(DevStats.VillagersDied);
                    if (v != null) RecordDeath(v, villager, reason.DamageSourceForDeath);
                }
            }
        }

        /// <summary>
        /// A villager killed (E13): their bed and workstation free now rather than at the
        /// next daily bed check, so whoever needs a bed tonight gets it, and the death goes
        /// in the day log with what did it. The roster and plot rolls are cleared by the
        /// caller. What they knew goes with them: if nobody else in the village works or
        /// was trained in their trade, the log says so, since the job allocator will have
        /// to train somebody from scratch.
        /// </summary>
        private void RecordDeath(Village v, FFVillager villager, DamageSource source)
        {
            foreach (VillageFacility f in v.Facilities)
            {
                if (f.OwnerEntityId == villager.EntityId) f.OwnerEntityId = 0;
            }

            v.Deaths++;
            v.LastDeathDay = sapi.World.Calendar.TotalDays;

            // The cause, not the source: for an arrow the source is the arrow.
            Entity killer = source?.GetCauseEntity();
            string cause = source == null ? "unknown causes"
                : killer != null && killer != villager
                    ? (killer is EntityPlayer ep ? ep.Player?.PlayerName ?? "a player"
                       : killer.GetName() ?? killer.Code?.Path ?? "something")
                    : source.Type.ToString().ToLowerInvariant() + " (" + source.Source.ToString().ToLowerInvariant() + ")";

            EnumTrade trade = villager.Trade;
            bool knownElsewhere = false;
            foreach (FFVillager other in LoadedMembers(v.Id))
            {
                if (other == villager || other.EntityId == villager.EntityId) continue;
                if (other.Trade == trade || other.TrainedTrade == trade) { knownElsewhere = true; break; }
            }

            FFLog.Village(v, FFLog.Cat.People, "{0} the {1} was killed by {2}. {3} people left.{4}",
                villager.LogName, trade.ToString().ToLowerInvariant(), cause, v.MemberIds.Count,
                knownElsewhere ? "" : " Nobody loaded knows the trade now.");
        }

        /// <summary>
        /// Members seen loaded since the last observed day closed, per village. In memory
        /// only: it describes the current day, and a restart is a fresh look.
        /// </summary>
        private readonly Dictionary<long, HashSet<long>> seenToday = new Dictionary<long, HashSet<long>>();

        /// <summary>
        /// Villages whose whole claim, plus the distance a villager may stray past it, was in
        /// memory at some moment since the last observed day closed. Only on such a day
        /// does "not seen" mean anything: with only the centre loaded, a villager on the far
        /// side of a tier 5 claim is unloaded and perfectly alive.
        /// </summary>
        private readonly HashSet<long> claimWatchedToday = new HashSet<long>();

        private void NoteMembersSeen(Village v)
        {
            if (!seenToday.TryGetValue(v.Id, out HashSet<long> seen))
            {
                seen = new HashSet<long>();
                seenToday[v.Id] = seen;
            }
            foreach (FFVillager villager in LoadedMembers(v.Id)) seen.Add(villager.EntityId);

            if (!claimWatchedToday.Contains(v.Id))
            {
                var cfg = FFConfig.Current.Village;
                int reach = v.ClaimRadius + Math.Max(0, cfg.TetherSlackBlocks);
                if (AreaLoaded(v.CentreX - reach, v.CentreY - cfg.ClaimDepthBelow, v.CentreZ - reach,
                               v.CentreX + reach, v.CentreY + cfg.ClaimHeightAbove, v.CentreZ + reach))
                {
                    claimWatchedToday.Add(v.Id);
                }
            }
        }

        /// <summary>Forgets who was seen and whether the claim was watched, for a new day.</summary>
        private void ForgetSeen(Village v)
        {
            if (seenToday.TryGetValue(v.Id, out HashSet<long> seen)) seen.Clear();
            claimWatchedToday.Remove(v.Id);
        }

        /// <summary>
        /// **The roster is reconciled against who has actually been seen.**
        ///
        /// MemberIds only ever shrank on a despawn with a reason other than unloading, so
        /// anything else that removed a villager (a crash before save, an admin's kill, an
        /// entity lost with its chunk, a death while the server was down) left the id on
        /// the roster for good. Two places read the roster as "alive": a ghost kept its
        /// bed, so the village read as housed when it was not, and kept its worker slot
        /// on a plot, so two or three ghosts made a plot permanently full and the village
        /// sited replacements staffed by nobody.
        ///
        /// Run only when an observed day closes, and only counts that day against
        /// members who were not loaded at any point in it. A village nobody watches never
        /// loses anyone this way. A member dropped by mistake is put back the moment they
        /// load, by OnEntityAppeared.
        /// </summary>
        private void ReconcileRoster(Village v)
        {
            int limit = Math.Max(1, FFConfig.Current.Village.MemberMissingObservedDays);

            NoteMembersSeen(v);
            seenToday.TryGetValue(v.Id, out HashSet<long> seen);

            // A day on which only part of the claim was ever in memory proves nothing about
            // anybody who was not seen, so it gives no strikes. It does still clear them
            // for anyone who was seen.
            bool wholeClaimWatched = claimWatchedToday.Contains(v.Id);

            var lost = new List<long>();
            foreach (long id in v.MemberIds)
            {
                if ((seen != null && seen.Contains(id)) || OnAnyCaravan(id))
                {
                    // Seen, or away with a caravan, which is not missing.
                    v.MemberMissedDays.Remove(id);
                    continue;
                }

                if (!wholeClaimWatched) continue;

                v.MemberMissedDays.TryGetValue(id, out int missed);
                missed++;
                if (missed >= limit) lost.Add(id);
                else v.MemberMissedDays[id] = missed;
            }

            foreach (long id in lost)
            {
                v.MemberIds.Remove(id);
                v.MemberMissedDays.Remove(id);
                FFLog.Village(v, FFLog.Cat.People, 
                    "{0} let villager #{1} go from its roster: not seen once in {2} watched day(s).",
                    v.Name, id, limit);
            }

            // Anything left in the missed table for somebody no longer on the roster is litter.
            if (v.MemberMissedDays.Count > v.MemberIds.Count)
            {
                var stale = new List<long>();
                foreach (long id in v.MemberMissedDays.Keys) if (!v.MemberIds.Contains(id)) stale.Add(id);
                foreach (long id in stale) v.MemberMissedDays.Remove(id);
            }

            ForgetSeen(v);
        }

        // --- tier --------------------------------------------------------------------

        /// <summary>
        /// Moves a village to a new tier and makes the world show it.
        ///
        /// Tier is not just a number on a record. The claim grows, the marker is rebuilt
        /// at the stage that tier deserves, and anyone looking at the claim outline sees
        /// the new size. E1 calls this when a gate is met; for now the dev command does.
        /// </summary>
        public bool SetTier(Village village, int tier) => SetTier(village, tier, out _);

        /// <summary>
        /// Moves a village to a tier, and reports through <paramref name="landedOn"/> the
        /// tier it actually reached.
        ///
        /// Those two can differ, because a culture may cap itself below the mod's ceiling.
        /// Anything telling a player what happened has to read the second one: reporting
        /// the tier that was asked for is how a Woodfolk village capped at three announced
        /// that it had moved to five.
        /// </summary>
        public bool SetTier(Village village, int tier, out int landedOn) => SetTier(village, tier, out landedOn, keepLand: false);

        /// <param name="keepLand">
        /// Keep the claim at the largest size the village has reached, for a village that
        /// dropped a tier by failing its gate: its buildings still stand out to the old edge.
        /// Off for the command, which is how a tester shrinks a claim back on purpose.
        /// </param>
        public bool SetTier(Village village, int tier, out int landedOn, bool keepLand)
        {
            landedOn = village?.Tier ?? 0;
            if (village == null) return false;

            tier = GameMath.Clamp(tier, 0, MaxTier);

            // A culture may choose a ceiling below the mod's. Enforced here rather than in
            // the command, because this is the only place a tier ever changes and E1's
            // automatic advance has to obey it too.
            Culture culture = sapi.ModLoader.GetModSystem<CultureSystem>()?.Get(village.CultureCode);
            if (culture != null) tier = culture.CapTier(tier);

            // Only worth saying when something was actually going to happen. Logging
            // before this return meant a line every time somebody asked a capped village
            // to do what it was already doing, and it would have become a line a day the
            // moment E1 wires up automatic advance.
            if (tier == village.Tier) return false;

            if (culture != null && culture.MaxTier > 0 && tier == culture.MaxTier)
            {
                FFLog.Village(village, FFLog.Cat.Tier, 
                    "{0} is {1} and will climb no further than tier {2}.",
                    village.Name, culture.DisplayName ?? village.CultureCode, culture.MaxTier);
            }

            string wasStage = StageForTier(village.Tier);
            // The old tier counts toward the peak: a village from before peaks were kept
            // reads -1, and dropping it a tier would otherwise shrink its claim after all.
            village.PeakTier = keepLand ? Math.Max(Math.Max(village.PeakTier, village.Tier), tier) : tier;
            // Set by hand, it stays put until it grows out of it: a tester's tier 3 village
            // used to slide a tier every fortnight because tier 3 has nothing to build.
            village.TierFromCommand = !keepLand;
            village.Tier = tier;
            village.DaysAtCurrentTier = 0;
            village.DaysMeetingNextGate = 0;
            village.DaysFailingGate = 0;
            landedOn = tier;

            // The marker only needs replacing when the stage actually changes, but the
            // claim grew either way, so anyone watching the outline gets a fresh one.
            RefreshStorehouse(village);
            ScanFacilities(village);

            // Only restaged when the old one can actually be taken down. Clearing it blind
            // in an unloaded chunk used to forget the old cairn and put up a second one.
            if ((StageForTier(tier) != wasStage || !village.HasMarker) && MarkerGroundLoaded(village))
            {
                // Never on claimed ground: clearing is a block change in the claim, and the
                // new one would then be refused, leaving no cairn at all. The old one stands.
                if (MarkerUnclaimed(village) && ClearMarker(village)) PlaceMarker(village);
            }

            RefreshShownClaims(village.Id);
            FFLog.Village(village, FFLog.Cat.Tier, "{0} is now tier {1}.", village.Name, tier);
            return true;
        }

        // --- claim outlines --------------------------------------------------------

        /// <summary>
        /// Highlight slot for claim outlines. Any number does, as long as nothing else in
        /// the mod reuses it, because a slot is replaced wholesale each time it is set.
        /// </summary>
        private const int ClaimHighlightSlot = 1701;

        /// <summary>
        /// Who is currently looking at which claim, by player uid.
        ///
        /// This lives here rather than in the command that draws it because the outline
        /// has to disappear when the village does, and only the registry knows when that
        /// happens. A command that draws something the world can outlive is a command
        /// that leaves litter on the ground.
        /// </summary>
        private readonly Dictionary<string, long> claimShownTo = new Dictionary<string, long>();

        public void ShowClaim(IServerPlayer player, Village village)
        {
            if (player == null || village == null) return;

            var blocks = new List<BlockPos>();
            int r = village.ClaimRadius;
            int step = r > 48 ? 2 : 1;

            for (int d = -r; d <= r; d += step)
            {
                AddOutlineBlock(blocks, village.CentreX + d, village.CentreZ - r);
                AddOutlineBlock(blocks, village.CentreX + d, village.CentreZ + r);
                AddOutlineBlock(blocks, village.CentreX - r, village.CentreZ + d);
                AddOutlineBlock(blocks, village.CentreX + r, village.CentreZ + d);
            }

            var colours = new List<int>();
            int colour = ColorUtil.ToRgba(120, 70, 190, 255);
            for (int i = 0; i < blocks.Count; i++) colours.Add(colour);

            sapi.World.HighlightBlocks(player, ClaimHighlightSlot, blocks, colours);
            claimShownTo[player.PlayerUID] = village.Id;
        }

        public void HideClaim(IServerPlayer player)
        {
            if (player == null) return;
            sapi.World.HighlightBlocks(player, ClaimHighlightSlot, new List<BlockPos>());
            claimShownTo.Remove(player.PlayerUID);
        }

        /// <summary>Redraws the outline for anyone looking, after a claim changes size.</summary>
        private void RefreshShownClaims(long villageId)
        {
            Village v = Get(villageId);
            if (v == null) return;

            var watchers = new List<string>();
            foreach (var kv in claimShownTo) if (kv.Value == villageId) watchers.Add(kv.Key);

            foreach (string uid in watchers)
            {
                if (sapi.World.PlayerByUid(uid) is IServerPlayer player) ShowClaim(player, v);
            }
        }

        /// <summary>Clears the outline for anyone currently looking at this village.</summary>
        private void HideClaimEverywhere(long villageId)
        {
            var stale = new List<string>();
            foreach (var kv in claimShownTo) if (kv.Value == villageId) stale.Add(kv.Key);

            foreach (string uid in stale)
            {
                IServerPlayer player = sapi.World.PlayerByUid(uid) as IServerPlayer;
                if (player != null) sapi.World.HighlightBlocks(player, ClaimHighlightSlot, new List<BlockPos>());
                claimShownTo.Remove(uid);
            }
        }

        private void AddOutlineBlock(List<BlockPos> into, int x, int z)
        {
            // Real ground, so the outline is drawn on the village as it is rather than
            // on the shape of the hill before anybody terraced it.
            //
            // A column Ground cannot read is left out rather than guessed. The fallback
            // here used to be the raw worldgen height map, which is a third answer to
            // "where is the ground" and is wrong wherever anybody has dug or built. An
            // unreadable column is an unloaded one, which the client is not drawing either.
            int y = Ground.StandableIn(sapi.World.BlockAccessor, x, z);
            if (y <= 0) return;
            into.Add(new BlockPos(x, y - 1, z, 0));
        }

        // --- the day clock ---------------------------------------------------------

        /// <summary>
        /// Raised once per in game day per village, after its ledger has closed the day.
        /// The brain hangs off this later; right now the ledger is the only listener.
        /// </summary>
        public event Action<Village> OnNewDay;

        /// <summary>
        /// Days are caught up one at a time rather than skipped to, because the whole
        /// point of the ledger is that a day either happened or it did not. This cap
        /// stops a calendar jump of a thousand days from freezing the server, at the
        /// cost of the skipped days simply not being recorded.
        /// </summary>
        private const int MaxDaysCaughtUpAtOnce = 400;

        private void OnDayCheck(float dt)
        {
            long t0 = DevStats.DayCheck.Begin();
            try { OnDayCheckUntimed(); }
            finally { DevStats.DayCheck.End(t0); }
        }

        private void OnDayCheckUntimed()
        {
            int today = (int)sapi.World.Calendar.TotalDays;

            // Dead villages first. Every five seconds rather than once a day, because a
            // crate still holding a removed village's stores should not wait for a
            // morning to stop being lootable.
            SettleRemains();

            // Claims laid over ground the village is using. Every five seconds, but it
            // only does anything when the claims changed.
            WatchClaims();

            // Copied because a day handler is allowed to found or remove a village, and
            // the brain hanging off OnNewDay later will certainly want to.
            var todays = new List<Village>(byId.Values);

            foreach (Village v in todays)
            {
                bool observed = IsLoaded(v);
                v.Ledger.NoteObservation(observed);
                if (observed) NoteMembersSeen(v);
                AgeVillageFood(v, observed);   // E8: before the day rolls, so the day's rot is the day's
                AuditVillage(v, observed);     // test build: the self-check, once a game hour

                // A day counts as measured only if the village was running for enough of
                // it. Below the threshold the day is left out of the history entirely and
                // fast-forward accounts for it instead, which is F1's job.
                bool measurable = v.Ledger.ObservedFractionToday
                                  >= FFConfig.Current.Village.ObservedDayThreshold;

                // **A village ahead of the calendar is brought back to it.**
                //
                // The loop below only runs while the village is behind, so one whose last
                // day is in the future just stopped, silently, until the calendar caught
                // up. Two ways in: /time set backwards, and the old /ff village day, which
                // added a day to the clock every time it was typed. Meanwhile plots read
                // the live calendar, so the two disagreed about what day it was.
                if ((int)v.LastSimulatedDay > today)
                {
                    sapi.Logger.Warning(
                        "[F&F] {0} thought it was day {1} and the calendar says {2}. Going by the calendar.",
                        v.Name, (int)v.LastSimulatedDay, today);
                    v.LastSimulatedDay = today;
                }

                // Measured before the loop moves it, or the warning below reports a
                // number the loop has already eaten into.
                int behind = today - (int)v.LastSimulatedDay;

                int caughtUp = 0;
                while ((int)v.LastSimulatedDay < today && caughtUp < MaxDaysCaughtUpAtOnce)
                {
                    // Only the first day round can possibly have been observed.
                    //
                    // Rolling a day zeroes today's totals, so every later turn of this loop
                    // files an all-zero row. Marking those observed was the old "unwatched
                    // days count as zero production" bug arriving through the back door: a
                    // village a week behind would end up with one real day, six invented
                    // ones, full confidence, and a measured rate a seventh of the truth.
                    bool dayObserved = measurable && caughtUp == 0;

                    // Who was seen is a question about the day that just closed, so it is
                    // forgotten after the first turn whether or not it was asked.
                    bool reconcile = dayObserved;
                    if (!dayObserved && caughtUp == 0) ForgetSeen(v);

                    v.LastSimulatedDay += 1;
                    caughtUp++;

                    SimulateDay(v, dayObserved, reconcile);

                    // A day handler may have removed this village. Carrying on would roll
                    // days onto a deleted record and put a cairn up for it.
                    if (!byId.ContainsKey(v.Id)) break;
                }

                if (behind > MaxDaysCaughtUpAtOnce && byId.ContainsKey(v.Id))
                {
                    sapi.Logger.Warning(
                        "[F&F] {0} was {1} days behind and only {2} were caught up. Skipping to today.",
                        v.Name, behind, caughtUp);
                    v.LastSimulatedDay = today;
                }
            }
        }

        /// <summary>
        /// One day of a village's life, in the one order both the clock and the dev command
        /// use. They used to differ: the command did the day's work before closing the
        /// ledger where the clock did it after, and skipped handing out beds, so what a
        /// tester saw from /ff village day was not what a live day did.
        /// </summary>
        /// <param name="observed">Whether the day goes in the ledger as measured.</param>
        /// <param name="reconcileRoster">
        /// Whether to count the day against members nobody saw. Only for a real watched
        /// day: a forced day takes no time, so nobody had a chance to be seen in it.
        /// </param>
        /// <param name="forced">A day forced by command, which takes no time: nobody eats in it.</param>
        private void SimulateDay(Village v, bool observed, bool reconcileRoster, bool forced = false)
        {
            long t0 = DevStats.DaySimulate.Begin();
            try { SimulateDayUntimed(v, observed, reconcileRoster, forced); }
            finally { DevStats.DaySimulate.End(t0); }
        }

        private void SimulateDayUntimed(Village v, bool observed, bool reconcileRoster, bool forced)
        {
            // The day's meals first, into the day being closed, so eating lands in the same
            // ledger row, kept or dropped by the same observed flag, as what was produced.
            // Eating after the roll put it in the next day's row, which is thrown away if
            // nobody watches that day, so the measured food flow read higher than the truth.
            //
            // Not on a forced day (/ff village day): it takes no time, so nothing was
            // produced in it, and eating a day's food for each one only measured famine.
            //
            // In proportion to how much of the day the village was loaded, not only on a
            // day that counts as measured: work and deposits happen whenever it is loaded,
            // so eating only past the half-day mark gave a village visited for 40% of each
            // day a store that only grew. A caught-up day after the first reads zero.
            float eaten = 0f;
            float needed = forced ? 0f : Feed(v, v.Ledger.ObservedFractionToday, out eaten);

            // What it grew against what it needed, for the tier gate, on a day somebody saw,
            // that took time and that had somebody to feed. Grown is what came in less
            // everything that went out other than eating: counted gross, a player taking
            // bread off the shelf and putting it back twenty times grew twenty loaves.
            // Read before the roll clears the day.
            if (observed && !forced && needed > 0)
            {
                var food = EnumVillageResource.Food;
                float otherOut = Math.Max(0f, v.Ledger.SpentToday(food) - eaten);
                v.RecordFood(Math.Max(0f, v.Ledger.DepositedToday(food) - otherOut), needed);
            }

            v.Ledger.RollDay(observed);

            // Same rule for time at tier. A tier gate asks for a condition to have held
            // for a stretch, and a day nobody watched is a day nobody saw it hold.
            // Counting every caught-up day handed a village unloaded for a season a
            // hundred days at tier in one tick, so the one nobody visits would have
            // cleared the gate faster than the one being played beside. Fast-forward (F1)
            // decides what unwatched time is worth, not this.
            if (observed) v.DaysAtCurrentTier++;

            if (reconcileRoster) ReconcileRoster(v);

            CheckMarkers(v);
            RepairMarkers(v);

            // Also here, not only at founding, so a village that predates the seed store
            // gets its kit rather than standing in a field it can never plant. It is a
            // no-op every day after the first.
            EnsureFoundingSeed(v);

            ReleaseClaimedGround(v);
            RecheckHeldFacilities(v);
            PruneFacilities(v);
            AssignBeds(v);
            TendPopulation(v, observed);
            // Not on a forced day: it takes no time and nobody eats in it, and counting it let
            // /ff village day promote a village three days at a time on a surplus nobody grew.
            ConsiderTier(v, observed && !forced);
            AgePlots(v);
            StockToolRack(v);
            ConsiderBuilding(v);
            if (observed && !forced) PlanStreets(v);
            CloseSpawnDay(v);
            ConsiderAnnexing(v, observed && !forced);
            ExpireFormations(v);
            HealWounds(v);
            TendWarmth(v, observed && !forced);
            if (!forced) TendForagerTrickle(v);   // a forced day takes no time, so nobody foraged in it
            if (observed && !forced) ConsiderCaravan(v);
            if (observed) { PlanLights(v); FindHearths(v); RepairAnvil(v); HouseStorehouse(v); }
            LogDaySummary(v, eaten, needed, observed, forced);
            OnNewDay?.Invoke(v);
        }

        /// <summary>
        /// True when the village centre sits in a chunk the server currently has loaded.
        /// That is the same condition that decides whether its villagers can do anything,
        /// so it is the right definition of "this day happened".
        /// </summary>
        public bool IsLoaded(Village v)
        {
            if (v == null) return false;
            // Shift, not divide. Integer division truncates toward zero, so -10 / 32 is 0
            // rather than -1, and every village at a negative coordinate was asking about
            // a chunk on the wrong side of the axis. That answer feeds the observed-day
            // sampling, so half the map was either inventing production or throwing away
            // days it had genuinely earned.
            return sapi.WorldManager.GetChunk(v.CentreX >> 5, v.CentreY >> 5, v.CentreZ >> 5) != null;
        }

        /// <summary>
        /// A village with people in it puts its own marker back up, and its storehouse
        /// too, within a day of losing them.
        ///
        /// This is standing in for a real builder task. Once B7 and the maintenance job
        /// exist a villager should walk over and rebuild it out of stone the village
        /// actually has, and this goes away. Until then it is gated on the village having
        /// at least one member, because a place with nobody left in it should stay
        /// broken. That is what a ruin is.
        /// </summary>
        /// <summary>
        /// Puts the cairn and the storehouse back when they are missing, and charges the
        /// village for the materials.
        ///
        /// It used to do this for free, which was a hole: a player could break a village's
        /// storehouse every morning and the village would conjure a new one out of nothing
        /// by lunchtime. Everything else in the mod obeys the rule that nothing enters or
        /// leaves the ledger without a reason anyone can point at, and this did not.
        ///
        /// A village that cannot pay stays broken and says so. That is the same visible
        /// stall a half built house has, applied to the two things a village cannot really
        /// do without, which makes losing them matter.
        /// </summary>
        private void RepairMarkers(Village v)
        {
            if (v == null || v.MemberIds.Count == 0) return;

            var cfg = FFConfig.Current.Village;

            // Asked before spending, not only inside the placement. The placement refuses
            // unloaded ground on its own, but charging and refunding every day for a
            // village nobody is near is churn in the ledger for no reason. Tomorrow will
            // do; the ground will be there when somebody is.
            if (v.HasMarker) repairRefusals.Remove((v.Id, RepairCairn));
            else if (!RepairWaiting(v, RepairCairn) && MarkerGroundLoaded(v))
            {
                if (!Spend(v, EnumVillageResource.Stone, cfg.MarkerRepairStone))
                {
                    FFLog.VillageVerbose(v, FFLog.Cat.Ledger, 
                        "{0} wants its stones back up and is short of stone.", v.Name);
                }
                else if (PlaceMarker(v, out string refusal) != null)
                {
                    repairRefusals.Remove((v.Id, RepairCairn));
                    FFLog.Village(v, FFLog.Cat.Ledger, 
                        "{0} put its stones back up for {1} stone.", v.Name, cfg.MarkerRepairStone);
                }
                else
                {
                    // Nowhere to put it. Give the stone back rather than charging for a
                    // cairn that never appeared.
                    Unspend(v, EnumVillageResource.Stone, cfg.MarkerRepairStone);
                    NoteRepairRefused(v, RepairCairn, refusal);
                }
            }

            if (v.HasStorehouse) repairRefusals.Remove((v.Id, RepairStorehouse));
            else if (StorehouseDownForRebuild(v)) { /* taken down on purpose; goes into the new building */ }
            // Taken down by the village itself and a store stands for it: back in, at no charge.
            else if (v.StorehouseInSiteId != 0 && HouseStorehouse(v)) repairRefusals.Remove((v.Id, RepairStorehouse));
            else if (!RepairWaiting(v, RepairStorehouse) && StorehouseGroundLoaded(v))
            {
                if (!Spend(v, EnumVillageResource.Wood, cfg.StorehouseRepairWood))
                {
                    FFLog.VillageVerbose(v, FFLog.Cat.Ledger, 
                        "{0} wants its storehouse back and is short of wood.", v.Name);
                }
                else if (HouseStorehouse(v, repair: true) || PlaceStorehouse(v, out string storeRefusal) != null)
                {
                    repairRefusals.Remove((v.Id, RepairStorehouse));
                    FFLog.Village(v, FFLog.Cat.Ledger, 
                        "{0} rebuilt its storehouse for {1} wood.", v.Name, cfg.StorehouseRepairWood);
                }
                else
                {
                    Unspend(v, EnumVillageResource.Wood, cfg.StorehouseRepairWood);
                    NoteRepairRefused(v, RepairStorehouse, storeRefusal);
                }
            }
        }

        private const string RepairCairn = "cairn";
        private const string RepairStorehouse = "storehouse";

        /// <summary>The longest a refused repair waits before it looks again, in game days.</summary>
        private const int RepairBackoffMaxDays = 8;

        /// <summary>A cairn or storehouse repair the ground refused, and what was said about it.</summary>
        private sealed class RepairRefusal
        {
            public double NotBefore;
            public int Tries;
            public string Reason;
            public bool Told;
        }

        /// <summary>
        /// Repairs the ground has refused, per village and part. Session only: a restart
        /// is a fair reason to look once more, and to say once more why not.
        /// </summary>
        private readonly Dictionary<(long Village, string Part), RepairRefusal> repairRefusals =
            new Dictionary<(long, string), RepairRefusal>();

        /// <summary>
        /// Whether a refused repair is still waiting out its backoff. While it waits, a
        /// reason nobody near has heard yet is offered again, so a player who arrives
        /// halfway through an eight day wait learns why the cairn is missing, and the
        /// skip is logged at debug level so a test that sees nothing happen can find out.
        /// </summary>
        private bool RepairWaiting(Village v, string part)
        {
            if (!repairRefusals.TryGetValue((v.Id, part), out RepairRefusal r)) return false;
            if (sapi.World.Calendar.TotalDays >= r.NotBefore) return false;

            if (!r.Told && r.Reason != null && TellNear(v, v.Name + " cannot put its " + part + " back: " + r.Reason + ".") > 0)
            {
                r.Told = true;
            }

            FFLog.VillageVerbose(v, FFLog.Cat.Ledger, "{0} is not trying its {1} again until day {2:0.#}: {3}",
                v.Name, part, r.NotBefore, r.Reason);
            return true;
        }

        /// <summary>
        /// Forgets the backoff on a village's repairs. A forced day is somebody asking for
        /// the repair to run now, and the calendar does not move for one, so without this
        /// every forced day after a refusal skipped the repair in silence.
        /// Only the wait is lifted. The reason, whether anybody was told, and the try
        /// count stay, so ten forced days on a shoreline are ten quiet retries rather
        /// than ten warnings and ten chat lines.
        /// </summary>
        private void ResetRepairBackoff(Village v)
        {
            if (repairRefusals.TryGetValue((v.Id, RepairCairn), out RepairRefusal c)) c.NotBefore = 0;
            if (repairRefusals.TryGetValue((v.Id, RepairStorehouse), out RepairRefusal s)) s.NotBefore = 0;
        }

        /// <summary>
        /// **A refused repair says why, once, and then asks less often.**
        ///
        /// A cairn whose centre column is open water was refused, refunded and tried
        /// again the next morning, every morning, and nothing anywhere said so: the
        /// player saw a village that had simply lost its cairn. Now the reason goes to
        /// the log and to the players near the village the first time it is given, and
        /// again only if it changes, and the retry waits one day, then two, four and
        /// eight, so ground that will not change is not charged and refunded daily. A
        /// null reason is ground that was not in memory, which is a "not yet" and
        /// neither counts nor backs off.
        /// </summary>
        private void NoteRepairRefused(Village v, string part, string reason)
        {
            if (v == null || reason == null) return;

            var key = (v.Id, part);
            if (!repairRefusals.TryGetValue(key, out RepairRefusal r))
            {
                r = new RepairRefusal();
                repairRefusals[key] = r;
            }

            r.Tries++;
            int days = Math.Min(1 << Math.Min(r.Tries - 1, 4), RepairBackoffMaxDays);
            r.NotBefore = sapi.World.Calendar.TotalDays + days;

            string message = v.Name + " cannot put its " + part + " back: " + reason
                           + ". Nothing was charged. It will look again in " + days
                           + (days == 1 ? " day." : " days.");

            if (r.Reason != reason)
            {
                r.Reason = reason;
                r.Told = false;
                sapi.Logger.Warning("[F&F] {0}", message);
            }

            // Told counts only once somebody has heard it. With nobody near, the next
            // attempt tries again, so the first player to come by learns why.
            if (!r.Told && TellNear(v, message) > 0) r.Told = true;
        }

        /// <summary>Sends a line to every player in or near the village's claim. Returns how many.</summary>
        private int TellNear(Village v, string message)
        {
            double reach = v.ClaimRadius + 32;
            int told = 0;
            foreach (IPlayer plr in sapi.World.AllOnlinePlayers)
            {
                if (plr is not IServerPlayer sp || sp.Entity == null) continue;
                double dx = sp.Entity.Pos.X - v.CentreX;
                double dz = sp.Entity.Pos.Z - v.CentreZ;
                if (Math.Abs(dx) > reach || Math.Abs(dz) > reach) continue;
                sp.SendMessage(GlobalConstants.GeneralChatGroup, message, EnumChatType.Notification);
                told++;
            }
            return told;
        }

        /// <summary>
        /// Makes HasMarker and HasStorehouse agree with what is actually standing, wherever
        /// the ground is in memory. Once a day, before repairs.
        ///
        /// The flags were only ever cleared by a player breaking the block. Anything else
        /// that takes a cairn or a crate out, an explosion, another mod's SetBlock,
        /// WorldEdit, left the village believing it still had one, so the repair never
        /// ran, haulers walked to an empty square, and a crate standing with no link was
        /// one the break refusal could not protect. Also puts the right cairn up when a
        /// tier change could not restage it because its ground was unloaded at the time.
        /// </summary>
        private void CheckMarkers(Village v)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;

            if (v.HasStorehouse && IsChunkLoaded(v.StorehouseX, v.StorehouseY, v.StorehouseZ))
            {
                var pos = new BlockPos(v.StorehouseX, v.StorehouseY, v.StorehouseZ, 0);
                if (!(ba.GetBlockEntity(pos) is BlockEntityStorehouse crate && crate.VillageId == v.Id && !crate.Abandoned))
                {
                    v.HasStorehouse = false;
                    // Lost, not taken down for a rebuild: the repair puts it back, at its price.
                    v.StorehouseInSiteId = 0;
                    FFLog.Village(v, FFLog.Cat.General, "{0}'s storehouse at {1} is gone.", v.Name, pos);
                }
            }

            if (v.HasMarker && IsChunkLoaded(v.MarkerX, v.MarkerY, v.MarkerZ))
            {
                var pos = new BlockPos(v.MarkerX, v.MarkerY, v.MarkerZ, 0);
                if (!(ba.GetBlockEntity(pos) is BlockEntityVillageCairn cairn && cairn.VillageId == v.Id))
                {
                    v.HasMarker = false;
                    FFLog.Village(v, FFLog.Cat.General, "{0}'s cairn at {1} is gone.", v.Name, pos);
                }
                else
                {
                    string stage = null;
                    ba.GetBlock(pos)?.Variant?.TryGetValue("stage", out stage);
                    if (stage != null && stage != StageForTier(v.Tier) && MarkerGroundLoaded(v))
                    {
                        // A restage, not a repair, so it costs nothing, the same as when
                        // SetTier does it. If the new one will not stand, the flag drops
                        // and the paid repair below takes over.
                        if (MarkerUnclaimed(v) && ClearMarker(v)) PlaceMarker(v);
                    }
                }
            }
        }

        /// <summary>
        /// Rolls one extra day by hand, for testing without touching the calendar. Always
        /// filed as observed: you asked for the day, so the day counts.
        ///
        /// It runs exactly what the clock runs, in the same order, and it leaves
        /// LastSimulatedDay alone. It used to add one to it every time, which put the
        /// village a day into the future per use, and the real clock then did nothing for
        /// that village until the calendar caught up. A forced day is an extra day, not
        /// one borrowed from tomorrow.
        ///
        /// Anything that reads the live calendar rather than the village's own count,
        /// plot ageing and quiet stamps, sees no time pass. That is the honest result: no
        /// time did.
        /// </summary>
        public void ForceDay(Village v)
        {
            if (v == null || !byId.ContainsKey(v.Id)) return;
            ResetRepairBackoff(v);
            SimulateDay(v, true, false, forced: true);
        }

        /// <summary>
        /// Spends from a village's stores and keeps the crate honest about it.
        ///
        /// Every withdrawal outside the storehouse dialog must go through here. The crate
        /// caches what it is showing, and anything that debits the ledger behind its back
        /// leaves the shelves displaying the old figure. A player who then empties the row
        /// takes goods the village no longer has, which is items created from nothing.
        /// </summary>
        public bool Spend(Village village, EnumVillageResource r, float amount)
        {
            if (village == null) return false;
            if (!village.Ledger.Withdraw(r, amount)) return false;

            RefreshStorehouse(village);
            return true;
        }

        /// <summary>Puts back a failed spend, and keeps the crate in step.</summary>
        public void Unspend(Village village, EnumVillageResource r, float amount)
        {
            if (village == null) return;
            village.Ledger.Refund(r, amount);
            RefreshStorehouse(village);
        }

        // --- tools -------------------------------------------------------------------

        /// <summary>
        /// Which row of the tool cost tables a tool is priced from: 0 for stone and
        /// flint, 1 copper, 2 the bronzes, gold and silver, 3 iron, 4 steel.
        ///
        /// **By what it is made of, not by its mining tier.** ToolTier was used here, and
        /// the game's tiers do not line up with the rows: a stone axe is tier 1 (so it
        /// cost 6 metal and no stone), copper is 2, steel 5, and shears, knives, chisels,
        /// hoes and shovels declare no tier at all, so copper shears cost 4 stone. A
        /// founding village with no metal could never replace its axe.
        /// </summary>
        /// <summary>What making this tool takes from the ledger.</summary>
        private static void ToolCost(Item tool, out float metal, out float stone, out float wood)
        {
            var cfg = FFConfig.Current.Villager;
            int row = CostRowFor(tool);
            metal = At(cfg.ToolMetalCostByTier, row);
            stone = At(cfg.ToolStoneCostByTier, row);
            wood = cfg.ToolWoodCost;
        }

        private static int CostRowFor(Item tool)
        {
            string material = tool.Variant?["material"] ?? tool.Variant?["metal"];
            switch (material)
            {
                case "copper":
                case "scrap":
                case "ruined":
                    return 1;
                case "tinbronze":
                case "bismuthbronze":
                case "blackbronze":
                case "brass":
                case "gold":
                case "silver":
                case "ornategold":
                case "ornatesilver":
                    return 2;
                case "iron":
                case "meteoriciron":
                    return 3;
                case "steel":
                case "admin":
                    return 4;
                case null:
                    // No material named: the old mapping, shifted so stone (tier 1) is row 0.
                    return Math.Max(0, tool.ToolTier - 1);
                default:
                    // A rock, flint or obsidian; or a mod's metal, priced by its rank so a
                    // smith never makes a metal tool for stone.
                    return WorldCatalogue.IsMetal(tool) ? Math.Clamp(WorldCatalogue.Rank(tool) - 1, 1, 4) : 0;
            }
        }

        /// <summary>
        /// Replaces a villager's tool out of the village's own stores.
        ///
        /// Tools wear out and break. Before this they simply did not come back, so a
        /// lumberjack whose axe gave up quietly stopped felling trees and started taking
        /// one log at a time, and nothing anywhere said why. A village that cannot notice
        /// its own workers going bare handed is a village that silently stops growing.
        ///
        /// The tool is made, not conjured: metal or stone for the head depending on what
        /// the village has learned to work, and wood for the handle either way. A village
        /// that cannot pay leaves them bare handed, which is a real state with a real cost
        /// rather than a hidden one, and it says so in the log.
        /// </summary>
        public bool TryMakeTool(Village village, EnumTrade trade, out string outcome, bool bySmith = false)
        {
            outcome = null;
            if (village == null) { outcome = "no village"; return false; }

            var catalogue = sapi.ModLoader.GetModSystem<WorldCatalogue>();
            // E6: a metal head is a smith's work, made at the anvil (VillageRegistry.Smithing).
            // The daily restock makes stone where the game has a stone tool. Pickaxe, shears,
            // chisel and hammer come only in metal (1.22.7 itemtypes), so those come at the
            // plainest metal, or the quarry, the flock and the smith himself could never start.
            Item tool = catalogue?.ToolFor(trade, village.Tier, metalAllowed: bySmith);
            if (tool == null)
            {
                outcome = trade.ToString().ToLowerInvariant() + " works with nothing in hand";
                return false;
            }

            ToolCost(tool, out float metal, out float stone, out float wood);

            // CanAfford also refuses a negative or NaN cost, so a bad config value cannot
            // hand the tool out free while every Withdraw below quietly answers no.
            if (!village.Ledger.CanAfford(EnumVillageResource.Metal, metal)
                || !village.Ledger.CanAfford(EnumVillageResource.Stone, stone)
                || !village.Ledger.CanAfford(EnumVillageResource.Wood, wood))
            {
                outcome = "cannot afford a " + tool.Code.Path + " (" + Cost(metal, stone, wood) + ")";
                return false;
            }

            // All three or none. Taking the wood and then failing on the metal would
            // charge a village for a tool it never received. CanAfford and Withdraw share
            // one tolerance, so after the check above none of these can refuse.
            village.Ledger.Withdraw(EnumVillageResource.Metal, metal);
            village.Ledger.Withdraw(EnumVillageResource.Stone, stone);
            village.Ledger.Withdraw(EnumVillageResource.Wood, wood);
            RefreshStorehouse(village);

            string code = tool.Code.ToShortString();
            village.ToolRack.TryGetValue(code, out int had);
            village.ToolRack[code] = had + 1;

            outcome = "made a " + tool.Code.Path + " for " + Cost(metal, stone, wood);
            FFLog.Village(village, FFLog.Cat.Ledger, "{0} {1}. The rack now holds {2}.",
                village.Name, outcome, village.ToolsInStock);
            return true;
        }

        /// <summary>
        /// Takes a tool off the rack and puts it in a villager's hands.
        ///
        /// Only ever called with the villager standing at the storehouse. A tool appearing
        /// in somebody's hand from across the village is the poof-magic this design keeps
        /// refusing everywhere else, and it would be no better here.
        /// </summary>
        public bool TryCollectTool(Village village, FFVillager villager, out string outcome)
        {
            outcome = null;
            if (village == null || villager == null) { outcome = "nobody to give it to"; return false; }
            if (villager.ToolStack != null) return TrySwapTool(village, villager, out outcome);

            var catalogue = sapi.ModLoader.GetModSystem<WorldCatalogue>();
            Item wants = catalogue?.ToolFor(villager.Trade, village.Tier);
            if (wants?.Tool == null)
            {
                outcome = villager.Trade.ToString().ToLowerInvariant() + " works with nothing in hand";
                return false;
            }

            // Anything of the right kind will do, best first. A village that knapped a
            // stone axe last month should hand it over rather than refuse because the
            // smith has since learned copper.
            string found = FindOnRack(village, wants.Tool.Value);
            if (found == null)
            {
                outcome = "the rack has no " + wants.Tool.Value.ToString().ToLowerInvariant();
                return false;
            }

            village.ToolRack[found]--;
            if (village.ToolRack[found] <= 0) village.ToolRack.Remove(found);

            Item taken = sapi.World.GetItem(new AssetLocation(found));
            villager.GiveTool(new ItemStack(taken));

            outcome = "took a " + taken.Code.Path + " off the rack";
            sapi.Logger.Notification("[F&F] {0} {1} at {2}. The rack now holds {3}.",
                villager.GivenName == "" ? "#" + villager.EntityId : villager.GivenName,
                outcome, village.Name, village.ToolsInStock);
            return true;
        }

        private string FindOnRack(Village village, EnumTool kind)
        {
            BestOnRack(village, kind, out string found);
            return found;
        }

        /// <summary>
        /// A worker with a tool in hand takes a better one of the same kind off the rack (a
        /// smith's work). The old one goes back on the rack only unworn: the rack keeps codes,
        /// not wear, so anything worn put back would come out new. Otherwise it is scrap.
        /// </summary>
        private bool TrySwapTool(Village village, FFVillager villager, out string outcome)
        {
            ItemStack heldStack = villager.ToolStack;
            Item held = heldStack?.Collectible as Item;
            if (held?.Tool == null) { outcome = "already has one"; return false; }
            Item better = BestOnRack(village, held.Tool.Value, out string code);
            if (!Better(better, held)) { outcome = "nothing better on the rack"; return false; }

            village.ToolRack[code]--;
            if (village.ToolRack[code] <= 0) village.ToolRack.Remove(code);

            int max = held.GetMaxDurability(heldStack), left = held.GetRemainingDurability(heldStack);
            string old = held.Code.ToShortString();
            if ((max <= 0 || left >= max) && village.ToolsInStock < FFConfig.Current.Villager.ToolRackCap)
            {
                village.ToolRack.TryGetValue(old, out int had);
                village.ToolRack[old] = had + 1;
            }
            villager.GiveTool(new ItemStack(better));
            outcome = "swapped a " + held.Code.Path + " for a " + better.Code.Path + " off the rack";
            FFLog.Village(village, FFLog.Cat.Ledger, "{0} {1}.", villager.LogName, outcome);
            return true;
        }

        /// <summary>Whether a grown smith lives in the village and is loaded (E6).</summary>
        public bool HasSmith(Village village)
        {
            foreach (FFVillager m in LoadedMembers(village.Id))
                if (m != null && m.Alive && m.Trade == EnumTrade.Smith && !m.IsChild && !m.IsLeaving) return true;
            return false;
        }

        /// <summary>Whether it is worth a villager walking over for a tool at all.</summary>
        public bool RackHasToolFor(Village village, EnumTrade trade)
        {
            // Read as "worth a walk": for a worker in hand of a tool, RackHasBetterToolFor.
            if (village == null || village.ToolsInStock == 0) return false;

            var catalogue = sapi.ModLoader.GetModSystem<WorldCatalogue>();
            EnumTool? kind = catalogue?.ToolFor(trade, village.Tier)?.Tool;
            return kind != null && FindOnRack(village, kind.Value) != null;
        }

        private static float At(float[] table, int i)
        {
            if (table == null || table.Length == 0) return 0;
            return table[Math.Clamp(i, 0, table.Length - 1)];
        }

        private static string Cost(float metal, float stone, float wood)
        {
            var parts = new List<string>();
            if (metal > 0) parts.Add(metal.ToString("0.#") + " metal");
            if (stone > 0) parts.Add(stone.ToString("0.#") + " stone");
            if (wood > 0) parts.Add(wood.ToString("0.#") + " wood");
            return parts.Count == 0 ? "nothing" : string.Join(" and ", parts);
        }

        /// <summary>
        /// Once a day, re-equip anyone whose tool has worn out.
        ///
        /// A day rather than the moment it breaks, because a village replacing a tool the
        /// instant it snaps reads as magic, and because a worker finishing the afternoon
        /// bare handed and starting fresh in the morning is what actually happens.
        /// </summary>
        private void StockToolRack(Village village)
        {
            if (!FFConfig.Current.Villager.GiveTradeToolsOnSpawn) return;

            var cfg = FFConfig.Current.Villager;
            if (village.ToolsInStock >= cfg.ToolRackCap) return;

            // How many the village can turn out in a day. One without a smith, more with
            // one, which is the whole reason to have a smith: a village that makes four
            // tools a day gets its workers back on their feet four times as fast after a
            // bad week.
            int smiths = 0;
            var catalogue = sapi.ModLoader.GetModSystem<WorldCatalogue>();

            // One entry per bare-handed worker, not per trade. Several trades share a
            // tool kind (axe: lumberjack, forester, charcoal burner; knife: forager,
            // tanner, cook, preserver), so the question is per kind: how many workers of
            // it have nothing in hand, against how many of it are waiting on the rack.
            var wanted = new List<(EnumTrade Trade, EnumTool Kind)>();

            foreach (FFVillager v in LoadedMembers(village.Id))
            {
                // A child is filed as a forager and never fetches; a leaver is going.
                // Counting them made a knife for every child to sit on the rack.
                if (v.IsChild || v.IsLeaving) continue;
                if (v.Trade == EnumTrade.Smith) smiths++;
                if (v.ToolStack != null) continue;

                EnumTool? kind = catalogue?.ToolFor(v.Trade, village.Tier)?.Tool;
                if (kind != null) wanted.Add((v.Trade, kind.Value));
            }

            if (wanted.Count == 0) return;

            // The smith's own hammer last, and not at all while there is no anvil to use it
            // at: a hammer bought for an idle smith is metal the miner's pickaxe needed.
            BlockPos anvil = SmithStation(village);
            wanted.RemoveAll(w => w.Trade == EnumTrade.Smith && anvil == null);
            wanted = wanted.OrderBy(w => w.Trade == EnumTrade.Smith ? 1 : 0).ToList();

            var onRack = new Dictionary<EnumTool, int>();
            foreach (var kv in village.ToolRack)
            {
                if (kv.Value <= 0) continue;
                EnumTool? kind = sapi.World.GetItem(new AssetLocation(kv.Key))?.Tool;
                if (kind == null) continue;
                onRack.TryGetValue(kind.Value, out int n);
                onRack[kind.Value] = n + kv.Value;
            }

            // The smiths make their metal tools at the anvil, one at a time (Smithing). This is
            // the village knapping: stone, or the plainest metal for a kind with no stone tool.
            int canMake = cfg.ToolsPerDayWithoutSmith;
            bool smithWorking = smiths > 0 && SmithsWorking(village);
            int leftForSmith = smithWorking ? SmithToolsLeftToday(village) : 0;
            int made = 0;

            // Make what is actually wanted, which is the tools of whoever is currently
            // bare handed. No point knapping hoes for a village of lumberjacks.
            foreach (var (trade, kind) in wanted)
            {
                if (made >= canMake || village.ToolsInStock >= cfg.ToolRackCap) break;

                // Covered by one already waiting on the rack. A bare-handed worker who had
                // not collected yesterday's tool (a stand-down, the tether, a busier task)
                // used to get another made every day up to the rack cap.
                if (onRack.TryGetValue(kind, out int spare) && spare > 0)
                {
                    onRack[kind] = spare - 1;
                    continue;
                }

                // A smith at an anvil who can make this worker a better tool today, and the
                // village can pay for it: no stopgap, which would be paid for twice. Never
                // the smith's own hammer, which the smith cannot make without one.
                if (smithWorking && trade != EnumTrade.Smith)
                {
                    Item smithBest = catalogue?.ToolFor(trade, village.Tier, metalAllowed: true);
                    Item stopgap = catalogue?.ToolFor(trade, village.Tier, metalAllowed: false);
                    // No more of them than the smiths can make today.
                    if (leftForSmith > 0 && WorldCatalogue.IsMetal(smithBest) && Better(smithBest, stopgap) && CanAffordTool(village, smithBest)) { leftForSmith--; continue; }
                }
                if (TryMakeTool(village, trade, out string why)) made++;
                else FFLog.VillageVerbose(village, FFLog.Cat.Ledger, "{0} did not make a tool: {1}", village.Name, why);
            }
        }

        // --- deposits --------------------------------------------------------------

        /// <summary>
        /// Puts what a villager is carrying into their village's stores.
        ///
        /// This is the only route resources take into a ledger during play, and it runs
        /// off a real stack a real villager really carried. Anything the village cannot
        /// use is left in their hands rather than quietly deleted.
        /// </summary>
        public bool DepositCarried(FFVillager villager, out string outcome)
        {
            outcome = null;

            if (villager == null) { outcome = "No villager."; return false; }
            if (!villager.IsCarrying) { outcome = "Carrying nothing."; return false; }

            Village village = Get(villager.VillageId);
            if (village == null) { outcome = "No village to deposit into."; return false; }

            var table = sapi.ModLoader.GetModSystem<ResourceTable>();
            ItemStack stack = villager.CarriedStack;

            // Salt and what grinds to it (halite) go to the salt store for the curing house (E8).
            if (TryTakeAsSalt(village, stack, out string saltNote))
            {
                villager.TakeCarried();
                RefreshStorehouse(village);
                DevStats.Bump(DevStats.DepositsMade);
                outcome = saltNote;
                return true;
            }

            EnumVillageResource? pool = table?.Classify(stack);
            if (pool == null)
            {
                outcome = village.Name + " has no use for " + stack.GetName() + ".";
                return false;
            }

            float value = table.ValueOf(stack);

            // Deposit silently ignores a zero or NaN value. Without this check the item
            // would then be taken from the villager's hands and destroyed for nothing.
            if (!(value > 0) || float.IsInfinity(value))
            {
                outcome = stack.GetName() + " is worth nothing to " + village.Name + ".";
                return false;
            }

            village.Ledger.Deposit(pool.Value, value, stack.Collectible?.Code?.ToShortString());

            // A meal arrives in something, and the shelves get rebuilt from the ledger, so
            // the pot would otherwise be thrown away for nothing. Credit it separately.
            if (table.ContainerOf(stack, out EnumVillageResource cpool, out float cvalue))
            {
                village.Ledger.Deposit(cpool, cvalue, null);
            }

            int count = stack.StackSize;
            string name = stack.GetName();
            villager.TakeCarried();

            RefreshStorehouse(village);
            DevStats.Bump(DevStats.DepositsMade);
            outcome = count + "x " + name + " into " + pool.Value.ToString().ToLowerInvariant()
                    + " (+" + value.ToString("0.#") + "), " + village.Name + " now holds "
                    + village.Ledger.Get(pool.Value).ToString("0.#") + ".";
            return true;
        }

        // --- the centre cairn ------------------------------------------------------

        /// <summary>
        /// Puts the marker at the village centre, or as close above it as there is room.
        /// Returns where it went, or null if it could not be placed.
        ///
        /// The centre is wherever the founder stood, which may be inside a hillside or a
        /// metre in the air. Rather than refuse, this walks up to find the first spot
        /// that will take a block and settles it onto the ground beneath.
        /// </summary>
        /// <summary>
        /// What this village builds out of, surveyed once and then remembered.
        ///
        /// Lazy rather than done at founding, because a village can be founded into a
        /// chunk that is not loaded yet and a survey of unloaded ground answers "air"
        /// with great confidence. Asking the first time a building actually goes up
        /// means the ground is loaded by definition: somebody is standing on it.
        ///
        /// Both answers are kept even when they come back as the authored defaults, so a
        /// village founded on granite does not re-survey every single build.
        /// </summary>
        /// <summary>
        /// When a village whose survey came back empty may try again. In memory rather
        /// than on the village, because it is a rate limit rather than a fact about the
        /// place, and a reload is a perfectly good reason to look again.
        /// </summary>
        private readonly Dictionary<long, double> surveyRetryDay = new Dictionary<long, double>();

        /// <summary>How many times a village's survey has come back empty.</summary>
        private readonly Dictionary<long, int> surveyRetryAttempt = new Dictionary<long, int>();

        /// <summary>A twentieth of a game day. Long enough not to be a loop, short enough
        /// that a chunk finishing loading is picked up inside one building.</summary>
        private const double SurveySoonDays = 0.05;

        public void EnsureMaterials(Village village)
        {
            if (village == null) return;
            if (village.WoodType != null && village.RockType != null) return;

            IBlockAccessor ba = sapi.World.BlockAccessor;
            BlockPos centre = village.Centre;
            int radius = village.ClaimRadius;

            // **Not more than once a day.**
            //
            // This is called from the block-placing tick, which runs every three seconds
            // while a village is building, and the survey seeds its sampler from the
            // village centre so it looks at the same two hundred and twenty columns every
            // time. A village on a treeless claim would therefore repeat an identical,
            // identically failing ten thousand block reads twenty times a minute, for the
            // life of the save, silently. Coming back later is right. Coming back in
            // three seconds to the same answer is not.
            double now = sapi.World.Calendar.TotalDays;
            if (surveyRetryDay.TryGetValue(village.Id, out double notBefore) && now < notBefore) return;

            // Short the first few times, long after that. A survey usually fails because
            // part of the claim is not loaded yet, which fixes itself in seconds, and
            // waiting a whole game day for that means a house goes up entirely in the
            // authored oak and granite and stays that way. A survey that keeps failing is
            // a treeless claim, and asking that one again quickly is pure waste.
            surveyRetryAttempt.TryGetValue(village.Id, out int tries);
            surveyRetryAttempt[village.Id] = tries + 1;
            surveyRetryDay[village.Id] = now + (tries < 5 ? SurveySoonDays : 1);

            // A survey that saw nothing answers null, and null means come back later, not
            // oak. Recording a guess here would freeze it for the life of the village,
            // and the log line below would report it as a measurement.
            village.WoodType ??= MaterialRemap.SurveyWood(ba, centre, radius);
            village.RockType ??= MaterialRemap.SurveyRock(ba, centre, radius);

            if (village.WoodType == null || village.RockType == null) return;

            surveyRetryDay.Remove(village.Id);
            surveyRetryAttempt.Remove(village.Id);

            FFLog.Village(village, FFLog.Cat.General, 
                "{0} builds in {1} and {2}.", village.Name, village.WoodType, village.RockType);
        }

        public BlockPos PlaceMarker(Village village) => PlaceMarker(village, out _);

        /// <summary>
        /// Puts the cairn up on the centre column. <paramref name="refusal"/> says why
        /// not, in words a player can read, when the ground itself refused it; it stays
        /// null for an unloaded column, which is not a refusal but a "not yet".
        /// </summary>
        public BlockPos PlaceMarker(Village village, out string refusal)
        {
            refusal = null;
            if (village == null) return null;

            IBlockAccessor ba = sapi.World.BlockAccessor;
            BlockPos pos = village.Centre.Copy();

            Block cairn = CairnFor(pos, village.Tier);
            if (cairn == null)
            {
                sapi.Logger.Warning("[F&F] villagecairn block did not resolve. Is the blocktype JSON loading?");
                refusal = "the cairn block is missing from the game, so the mod is not loading properly";
                return null;
            }

            // **Only on ground that is actually in memory.**
            //
            // The day clock repairs every village, loaded or not, and an unloaded chunk
            // answers "air" to every read and silently drops every write. Against one,
            // the climb below ran zero times, the descent ran all eight, SetBlock did
            // nothing, and the village was charged, told it had a cairn eight blocks
            // underground, and never tried again.
            if (!MarkerGroundLoaded(village)) return null;

            // Up out of any solid ground first.
            for (int i = 0; i < 8 && !IsFree(ba, pos); i++) pos.Y++;
            if (!IsFree(ba, pos))
            {
                refusal = "the centre of the village is buried, with no open space within eight blocks above it";
                return null;
            }

            // Then back down onto whatever is under it, so it never floats.
            for (int i = 0; i < 8 && IsFree(ba, pos.DownCopy()); i++) pos.Y--;
            if (OverLiquid(ba, pos))
            {
                refusal = "the centre of the village is in water, and a cairn will not stand on water";
                return null;
            }

            // The centre was not claimed when the village was founded, but a player may
            // have claimed it since. A cairn is never put up on claimed land.
            LandClaim claimed = LandClaims.BlockingAt(village, pos.X, pos.Y, pos.Z, ClaimAccess.Build);
            if (claimed != null)
            {
                refusal = "the centre of the village is now on land claimed by " + LandClaims.OwnerName(claimed);
                return null;
            }

            ba.SetBlock(cairn.BlockId, pos);

            // Read it back rather than trusting the write. Only a cairn that is standing
            // there with its block entity counts as placed.
            if (ba.GetBlock(pos)?.BlockId != cairn.BlockId
                || ba.GetBlockEntity(pos) is not BlockEntityVillageCairn be)
            {
                if (ba.GetBlock(pos)?.BlockId == cairn.BlockId) ba.SetBlock(0, pos);
                sapi.Logger.Warning("[F&F] {0}'s cairn did not take at {1}. Nothing was placed.", village.Name, pos);
                refusal = "the cairn would not stand at " + pos;
                return null;
            }

            be.VillageId = village.Id;
            be.RuinedName = "";
            be.MarkDirty(true);

            village.MarkerX = pos.X;
            village.MarkerY = pos.Y;
            village.MarkerZ = pos.Z;
            village.HasMarker = true;
            return pos;
        }

        /// <summary>
        /// The cairn variant matching the bedrock under this spot, so a village's marker
        /// is built out of the same stone lying around it.
        ///
        /// The rock type comes from the map chunk's top rock map, which is the same thing
        /// worldgen uses to decide what the loose stones on the surface are made of, so
        /// the cairn agrees with its surroundings rather than guessing from whatever
        /// block happens to be directly underneath a patch of soil.
        /// </summary>
        /// <summary>
        /// Which marker a village of this tier gets. Three stones at the founding, a
        /// stacked cairn once it is established, dressed stone when it has a mason, a
        /// monument when it is a town.
        /// </summary>
        public static string StageForTier(int tier)
        {
            if (tier <= 1) return "rough";
            if (tier <= 3) return "cairn";
            if (tier == 4) return "column";
            return "monument";
        }

        /// <summary>
        /// The top of the ladder. Six tiers, 0 to 5, with Town as the capstone.
        ///
        /// There is no tier 6. What a seventh tier was being asked for is density and
        /// activity rather than another material, and that scales continuously with a
        /// town's population instead of unlocking at a stage. See G11 in the build order.
        /// </summary>
        public const int MaxTier = 5;

        private Block CairnFor(BlockPos pos, int tier)
        {
            string rock = "granite";
            string stage = StageForTier(tier);

            try
            {
                IMapChunk mc = sapi.World.BlockAccessor.GetMapChunkAtBlockPos(pos);
                int[] topRock = mc?.TopRockIdMap;
                if (topRock != null && topRock.Length > 0)
                {
                    // Mask rather than modulo, for the same reason. C# leaves the sign on
                    // a negative remainder, so this went negative west or north of origin
                    // and every village over there quietly got a granite cairn whatever
                    // its bedrock was.
                    int index = (pos.Z & 31) * 32 + (pos.X & 31);
                    if (index >= 0 && index < topRock.Length)
                    {
                        Block rockBlock = sapi.World.GetBlock(topRock[index]);
                        if (rockBlock?.Variant != null && rockBlock.Variant.TryGetValue("rock", out string found)
                            && !string.IsNullOrEmpty(found))
                        {
                            rock = found;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                sapi.Logger.Warning("[F&F] Could not read the local rock type at {0}: {1}", pos, e.Message);
            }

            Block cairn = sapi.World.GetBlock(
                new AssetLocation(FoundriesFrontiersMod.ModId, "villagecairn-" + rock + "-" + stage));

            // A rock type with no cairn variant is not worth failing over.
            return cairn ?? sapi.World.GetBlock(
                new AssetLocation(FoundriesFrontiersMod.ModId, "villagecairn-granite-" + stage));
        }

        /// <summary>
        /// Whether every chunk touching this box is in memory.
        ///
        /// WalkBlocks skips a missing chunk, GetBlock answers air from one and SetBlock into
        /// one is a silent no-op, so anything that reads or writes the world has to ask
        /// this first or it will mistake "cannot see" for "nothing there".
        /// </summary>
        private bool AreaLoaded(int x0, int y0, int z0, int x1, int y1, int z1)
        {
            int top = sapi.WorldManager.MapSizeY - 1;
            y0 = GameMath.Clamp(y0, 0, top);
            y1 = GameMath.Clamp(y1, 0, top);

            for (int cx = Math.Min(x0, x1) >> 5; cx <= Math.Max(x0, x1) >> 5; cx++)
            {
                for (int cy = Math.Min(y0, y1) >> 5; cy <= Math.Max(y0, y1) >> 5; cy++)
                {
                    for (int cz = Math.Min(z0, z1) >> 5; cz <= Math.Max(z0, z1) >> 5; cz++)
                    {
                        if (sapi.WorldManager.GetChunk(cx, cy, cz) == null) return false;
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// Everything PlaceMarker can read: the centre column from nine below to eight
        /// above, which is as far as its climb and its descent can reach.
        /// </summary>
        private bool MarkerGroundLoaded(Village v)
            => AreaLoaded(v.CentreX, v.CentreY - 9, v.CentreZ, v.CentreX, v.CentreY + 8, v.CentreZ);

        /// <summary>
        /// Everything PlaceStorehouse can read: the ring four out from the centre, over the
        /// same height band as the cairn.
        /// </summary>
        private bool StorehouseGroundLoaded(Village v)
            => AreaLoaded(v.CentreX - StorehouseReach, v.CentreY - 9, v.CentreZ - StorehouseReach,
                           v.CentreX + StorehouseReach, v.CentreY + 8, v.CentreZ + StorehouseReach);

        /// <summary>
        /// Whether the cairn or the crate may go here. Replaceable alone was not enough:
        /// water (9500), lava (9000), a pumpkin vine (6001) and a knapping surface (6500,
        /// with a block entity holding the player's flint) all pass it. The surface was
        /// deleted outright, and on a shore the descent sank both blocks to the lakebed.
        /// </summary>
        private static bool IsFree(IBlockAccessor ba, BlockPos pos)
        {
            Block b = ba.GetBlock(pos);
            if (b != null && b.BlockId != 0)
            {
                if (b.Replaceable < 6000 || b.EntityClass != null || b.IsLiquid()) return false;
            }

            // A water plant sits in the solid layer with the water in the fluid layer.
            Block fluid = ba.GetBlock(pos, BlockLayersAccess.Fluid);
            return fluid == null || !fluid.IsLiquid();
        }

        /// <summary>Whether what is under this spot is liquid, so a block put here would float on it.</summary>
        private static bool OverLiquid(IBlockAccessor ba, BlockPos pos)
        {
            BlockPos below = pos.DownCopy();
            return ba.GetBlock(below)?.IsLiquid() == true
                || ba.GetBlock(below, BlockLayersAccess.Fluid)?.IsLiquid() == true;
        }

        /// <summary>
        /// Puts the storehouse crate down beside the cairn.
        ///
        /// Beside rather than on top because the cairn is the village's name and the
        /// storehouse is its stores, and in Phase C the storehouse becomes a real
        /// building that wants its own ground.
        /// </summary>
        public BlockPos PlaceStorehouse(Village village) => PlaceStorehouse(village, out _);

        /// <summary>
        /// <see cref="PlaceStorehouse(Village)"/>, saying why not when the ground refused
        /// it. Null for an unloaded ring, which is a "not yet" rather than a refusal.
        /// </summary>
        public BlockPos PlaceStorehouse(Village village, out string refusal)
        {
            refusal = null;
            if (village == null) return null;
            int ringX = village.CentreX, ringY = village.CentreY, ringZ = village.CentreZ;

            Block crate = sapi.World.GetBlock(new AssetLocation(FoundriesFrontiersMod.ModId, "storehouse"));
            if (crate == null)
            {
                sapi.Logger.Warning("[F&F] storehouse block did not resolve. Is the blocktype JSON loading?");
                refusal = "the storehouse block is missing from the game, so the mod is not loading properly";
                return null;
            }

            IBlockAccessor ba = sapi.World.BlockAccessor;

            // Same rule as the cairn: nothing is placed, cleared or recorded against ground
            // that is not in memory. Doing it anyway is how a village paid sixteen wood for
            // a storehouse that never appeared, with every hauler sent eight blocks
            // underground to find it and a crate nobody had linked to the village.
            if (!StorehouseGroundLoaded(village)) return null;

            // Before anything is cleared: if every spot in the ring is claimed land, the new
            // crate would be refused everywhere, and taking the old one out first would leave
            // the village with none. Keep what stands.
            if (!AnyStorehouseSpotUnclaimed(village, ringX, ringZ))
            {
                refusal = "every spot two to four blocks out from the centre is on claimed land";
                return null;
            }

            // Where the old crate stood, if one was cleared, so it can be put back when no new
            // spot takes: replacing a crate with nothing is worse than keeping the old one.
            BlockPos clearedFrom = null;

            // Clear whatever is at the recorded spot first. A crate left in a bad state by
            // an older build would otherwise sit there refusing to be replaced.
            if (village.HasStorehouse)
            {
                var was = new BlockPos(village.StorehouseX, village.StorehouseY, village.StorehouseZ, 0);
                if (!IsChunkLoaded(was.X, was.Y, was.Z)) return null;

                // Taking it out is a block change at its spot, so not on land claimed since.
                LandClaim overOld = LandClaims.BlockingAt(village, was.X, was.Y, was.Z);
                if (overOld != null)
                {
                    refusal = "the storehouse stands on land now claimed by " + LandClaims.OwnerName(overOld) + ", so it is left as it is";
                    return null;
                }
                if (ba.GetBlockEntity(was) is BlockEntityStorehouse stale && !stale.Abandoned
                    && (stale.VillageId == village.Id || stale.VillageId == 0))
                {
                    // Emptied first. The shelves are a copy of the ledger, and a crate
                    // removed with them still on it would spill that copy on the ground.
                    stale.Inventory?.Clear();
                    ba.SetBlock(0, was);
                    clearedFrom = was;
                }
                village.HasStorehouse = false;
            }

            int taken = 0, tried = 0, claimedSpots = 0;

            // Try a ring of spots around the centre rather than one fixed offset, so a
            // village founded against a wall still gets its stores somewhere sensible.
            foreach (BlockFacing facing in BlockFacing.HORIZONTALS)
            {
                for (int dist = 2; dist <= StorehouseReach; dist++)
                {
                    var pos = new BlockPos(
                        ringX + facing.Normali.X * dist,
                        ringY,
                        ringZ + facing.Normali.Z * dist, 0);

                    // **Not inside anything already laid out.** IsFree reads the air in a
                    // house's room as free, so a spot under a building put the crate on
                    // its floor or, after the climb, on its roof; a spot in a field put
                    // it among the crops. Asked here, at the one place a crate is placed,
                    // because a reservation at siting cannot cover a building that
                    // predates it or one placed by hand.
                    tried++;
                    if (StorehouseSpotTaken(village, pos.X, pos.Z)) { taken++; continue; }

                    // Nor on claimed land. Asked for the whole column, the way a plot is,
                    // because the climb and descent below can move the spot up and down.
                    if (!LandClaims.AreaAllows(village, pos.X, pos.Z, pos.X, pos.Z)) { claimedSpots++; continue; }

                    for (int i = 0; i < 8 && !IsFree(ba, pos); i++) pos.Y++;
                    if (!IsFree(ba, pos)) continue;
                    for (int i = 0; i < 8 && IsFree(ba, pos.DownCopy()); i++) pos.Y--;
                    if (OverLiquid(ba, pos)) continue;

                    ba.SetBlock(crate.BlockId, pos);

                    // Read back. A crate with no block entity is a crate the break
                    // refusal cannot see and the ledger cannot fill, so it is not a
                    // storehouse and must not be recorded as one.
                    if (ba.GetBlock(pos)?.BlockId != crate.BlockId
                        || ba.GetBlockEntity(pos) is not BlockEntityStorehouse be)
                    {
                        if (ba.GetBlock(pos)?.BlockId == crate.BlockId) ba.SetBlock(0, pos);
                        sapi.Logger.Warning("[F&F] {0}'s storehouse did not take at {1}. Nothing was placed.", village.Name, pos);
                        refusal = "the storehouse would not stand at " + pos;
                        if (clearedFrom != null) RestoreStorehouse(village, clearedFrom);
                        return null;
                    }

                    be.VillageId = village.Id;
                    village.StorehouseX = pos.X;
                    village.StorehouseY = pos.Y;
                    village.StorehouseZ = pos.Z;
                    village.HasStorehouse = true;
                    village.StorehouseInSiteId = 0;   // out in the open

                    // Filled after it is on record: a crate that is not the recorded one
                    // shows nothing (see BlockEntityStorehouse.RebuildFromLedger).
                    be.RebuildFromLedger();
                    be.MarkDirty(true);
                    return pos;
                }
            }

            sapi.Logger.Notification("[F&F] No room for {0}'s storehouse near {1}.", village.Name, village.Centre);

            // Nothing took. Put the old crate back where it was rather than leave none.
            if (clearedFrom != null && RestoreStorehouse(village, clearedFrom))
            {
                sapi.Logger.Notification("[F&F] Put {0}'s old storehouse back at {1}.", village.Name, clearedFrom);
            }
            refusal = claimedSpots == tried
                ? "every spot two to four blocks out from the centre is on claimed land"
                : claimedSpots > 0 && taken + claimedSpots == tried
                ? "the spots two to four blocks out from the centre are either claimed land, or inside or right against a building or field"
                : taken == tried
                ? "every spot two to four blocks out from the centre is inside a building or a field, or right against one"
                : taken > 0
                    ? "the spots two to four blocks out from the centre are either built or farmed, or not open, dry ground"
                    : "there is no open, dry ground for it two to four blocks out from the centre";
            return null;
        }

        /// <summary>
        /// Whether a crate spot falls in, or too close to, any village's building site
        /// (built or waiting) or live plot.
        ///
        /// The spot alone is asked about. Building sites keep their own separation, the
        /// same gap <c>CoversAFixture</c> holds round the crate, and plots are kept a step
        /// off for a hauler. Asking about the step around the spot as well, as this did,
        /// added the building separation on top of it and refused spots that siting had
        /// left clear for the crate.
        /// </summary>
        private bool AnyStorehouseSpotUnclaimed(Village village, int ringX, int ringZ)
        {
            foreach (BlockFacing facing in BlockFacing.HORIZONTALS)
            {
                for (int dist = 2; dist <= StorehouseReach; dist++)
                {
                    int x = ringX + facing.Normali.X * dist;
                    int z = ringZ + facing.Normali.Z * dist;
                    if (LandClaims.AreaAllows(village, x, z, x, z)) return true;
                }
            }
            return false;
        }

        private bool StorehouseSpotTaken(Village village, int x, int z)
        {
            // Not the room buildings hold for growing: the storehouse spots are a few blocks
            // from the centre, where the campfire and first shelters stand, and their room
            // could take every spot and leave a lost storehouse nowhere to go back.
            if (OverlapsASite(village, x, z, 1, 1, reserve: false)) return true;

            foreach (Village v in byId.Values)
            {
                if (OverlappingIn(v, x, z, x, z, StorehouseAccess) != null) return true;
            }
            return false;
        }

        /// <summary>
        /// Puts a storehouse back exactly as it was: block, block entity and village link.
        ///
        /// The safety net behind the refusal. If a break ever gets past it, this restores
        /// the crate whole rather than leaving one standing with nothing behind it, which
        /// is the state that made it impossible to open.
        /// </summary>
        public bool RestoreStorehouse(Village village, BlockPos pos)
        {
            if (village == null || pos == null) return false;

            Block crate = sapi.World.GetBlock(new AssetLocation(FoundriesFrontiersMod.ModId, "storehouse"));
            if (crate == null) return false;

            IBlockAccessor ba = sapi.World.BlockAccessor;
            ba.SetBlock(crate.BlockId, pos);

            village.StorehouseX = pos.X;
            village.StorehouseY = pos.Y;
            village.StorehouseZ = pos.Z;
            village.HasStorehouse = true;

            // On record first, then filled: an unrecorded crate shows nothing.
            if (ba.GetBlockEntity(pos) is BlockEntityStorehouse be)
            {
                be.VillageId = village.Id;
                be.RebuildFromLedger();
                be.MarkDirty(true);
            }
            return true;
        }

        /// <summary>
        /// Takes the storehouse back out, if it is still there. False when its ground is
        /// not in memory, in which case nothing was done and HasStorehouse is left as it
        /// was: GetBlockEntity answers null from an unloaded chunk, and reading that as
        /// "already gone" is how a removed village left a full crate behind.
        /// </summary>
        public bool ClearStorehouse(Village village)
        {
            if (village == null || !village.HasStorehouse) return true;

            var pos = new BlockPos(village.StorehouseX, village.StorehouseY, village.StorehouseZ, 0);
            if (!IsChunkLoaded(pos.X, pos.Y, pos.Z)) return false;

            if (sapi.World.BlockAccessor.GetBlockEntity(pos) is BlockEntityStorehouse be
                && be.VillageId == village.Id)
            {
                be.Inventory?.Clear();
                sapi.World.BlockAccessor.SetBlock(0, pos);
            }
            village.HasStorehouse = false;
            return true;
        }

        /// <summary>
        /// Pushes the ledger back into the crate, for when something changed the stores
        /// without going through the crate itself.
        /// </summary>
        public void RefreshStorehouse(Village village)
        {
            if (village == null || !village.HasStorehouse) return;

            var pos = new BlockPos(village.StorehouseX, village.StorehouseY, village.StorehouseZ, 0);
            if (sapi.World.BlockAccessor.GetBlockEntity(pos) is BlockEntityStorehouse be
                && be.VillageId == village.Id)
            {
                be.RebuildFromLedger();
            }
        }

        /// <summary>
        /// Takes the cairn back out of the world, if it is still there. False, with nothing
        /// changed, when its ground is not in memory. See ClearStorehouse.
        /// </summary>
        /// <summary>
        /// Whether the cairn may be taken down and put back: no claim that stops the village
        /// covers it. A cairn on ground claimed since is left as it stands, never cleared.
        /// </summary>
        private bool MarkerUnclaimed(Village v)
        {
            if (!v.HasMarker) return LandClaims.Allows(v, v.CentreX, v.CentreY, v.CentreZ);
            return LandClaims.Allows(v, v.MarkerX, v.MarkerY, v.MarkerZ);
        }

        public bool ClearMarker(Village village)
        {
            if (village == null || !village.HasMarker) return true;

            var pos = new BlockPos(village.MarkerX, village.MarkerY, village.MarkerZ, 0);
            if (!IsChunkLoaded(pos.X, pos.Y, pos.Z)) return false;

            if (sapi.World.BlockAccessor.GetBlockEntity(pos) is BlockEntityVillageCairn be
                && be.VillageId == village.Id)
            {
                sapi.World.BlockAccessor.SetBlock(0, pos);
            }
            village.HasMarker = false;
            return true;
        }

        /// <summary>
        /// Every loaded villager standing inside this claim who belongs to nobody.
        /// Adoption is a deliberate act rather than something that happens on a timer,
        /// because a village claiming passers-by automatically would be wrong.
        /// </summary>
        public int AdoptUnaffiliated(Village village)
        {
            if (village == null) return 0;

            int adopted = 0;
            foreach (Entity e in sapi.World.LoadedEntities.Values)
            {
                if (e is not FFVillager villager) continue;
                if (villager.VillageId != 0) continue;
                if (!village.Contains(villager.Pos.AsBlockPos)) continue;

                Join(villager, village);
                adopted++;
            }
            return adopted;
        }

        // --- persistence -----------------------------------------------------------

        private class SaveData
        {
            [JsonProperty] public int Version = SaveFormatVersion;
            [JsonProperty] public long NextId = 1;
            [JsonProperty] public List<Village> Villages = new List<Village>();
            [JsonProperty] public List<VillageRemains> Remains = new List<VillageRemains>();

            /// <summary>Centres, as {x, z}, of every village given the superflat starting stock.</summary>
            [JsonProperty] public List<int[]> StockedCentres = new List<int[]>();
        }

        /// <summary>
        /// Set when the save could not be read as a whole: not parseable at all, no
        /// village list in it. The world still opens, but
        /// nothing this session knows is complete, so the save key is never written over
        /// and no village is founded (its id could collide with one in the lost data, and
        /// crates and villagers in the world carry those ids).
        /// </summary>
        private bool saveUnreadable;

        /// <summary>
        /// Village records that did not read, kept exactly as they were in the save and
        /// written back on every save. Dropping them meant the next autosave deleted
        /// those villages for good, and the session after that called every one of their
        /// crates an orphan and ruined it.
        /// </summary>
        private readonly List<JToken> unreadVillages = new List<JToken>();

        /// <summary>The saved remains list, verbatim, when it did not read. Written back on save.</summary>
        private JToken unreadRemains;

        private bool warnedNotSaving;

        /// <summary>Set once this load has kept, or found, its copy of unreadable data. One per load at most.</summary>
        private bool keptUnreadable;

        private void OnSaveGameLoaded()
        {
            byId.Clear();
            loadedMembers.Clear();
            remainsPending.Clear();
            unreadVillages.Clear();
            unreadRemains = null;
            saveUnreadable = false;
            warnedNotSaving = false;
            keptUnreadable = false;
            nextId = 1;
            stockedCentres.Clear();
            LoadWorldgenCells();

            // Only set when everything below was read. Setting it regardless, as this did,
            // meant a save that half failed turned every crate of every lost village into
            // a ruin the moment its chunk loaded: permanent, and free loot of a whole
            // ledger copy, for villages that were alive and only missing from memory.
            villagesTrusted = false;

            byte[] raw = null;
            try
            {
                raw = sapi.WorldManager.SaveGame.GetData(SaveKey);
                if (raw == null || raw.Length == 0)
                {
                    sapi.Logger.Notification("[F&F] No villages in this world yet.");
                    villagesTrusted = true;
                    return;
                }

                // Read as a tree first and each village on its own. Deserialising the whole
                // SaveData in one call meant a single record with a field of the wrong type
                // threw for the entire file, and the per-village catch below never ran.
                // Dates left as strings. JObject.Parse turns any ISO-date-shaped string into
                // a DateTime and writes it back reformatted, which a village name could be.
                JObject root;
                using (var reader = new JsonTextReader(new System.IO.StringReader(Encoding.UTF8.GetString(raw)))
                       { DateParseHandling = DateParseHandling.None })
                {
                    root = JObject.Load(reader);
                }
                if (root["Villages"] is not JArray list)
                {
                    saveUnreadable = true;
                    KeepUnreadable(raw, Fingerprint(raw));
                    sapi.Logger.Warning("[F&F] Village save data was unreadable. Starting empty, and not saving villages this session.");
                    return;
                }

                int version = ReadOr(root["Version"], SaveFormatVersion);
                if (version > SaveFormatVersion)
                {
                    sapi.Logger.Warning(
                        "[F&F] Village save data is version {0}, this build understands {1}. " +
                        "Loading anyway; anything newer will be ignored.",
                        version, SaveFormatVersion);
                }

                // One village at a time, so one bad record costs that record and not the
                // world's every village.
                bool lostAny = false;
                long highestUnread = 0;
                foreach (JToken t in list)
                {
                    if (t == null || t.Type == JTokenType.Null) continue;

                    Village v = null;
                    try
                    {
                        v = t.ToObject<Village>();
                        if (v == null || v.Id <= 0) continue;
                        Normalise(v);
                        ForgetCascadeDeaths(v);
                        byId[v.Id] = v;
                        loadedMembers[v.Id] = new List<FFVillager>();
                        RegisterFacilities(v);
                    }
                    catch (Exception e)
                    {
                        lostAny = true;
                        if (v != null)
                        {
                            byId.Remove(v.Id);
                            loadedMembers.Remove(v.Id);
                        }
                        unreadVillages.Add(t.DeepClone());
                        long tid = t is JObject o ? ReadOr(o["Id"], 0L) : 0L;
                        if (tid > highestUnread) highestUnread = tid;
                        sapi.Logger.Error(
                            "[F&F] Village #{0} could not be loaded and is left out, but kept in the save as it was: {1}",
                            tid, e);
                    }
                }
                List<VillageRemains> remains = null;
                try
                {
                    remains = root["Remains"]?.ToObject<List<VillageRemains>>();
                }
                catch (Exception e)
                {
                    // Remains are instructions for crates and cairns that have not run yet.
                    // Kept exactly as they were and written back, the same as an unread
                    // village. Not saving at all instead, as this first did, let the villages
                    // run a whole session whose ledger, tool rack and builds were then rolled
                    // back while the players' and villagers' inventories were not: every
                    // withdrawal and every tool handed out came back a second time.
                    unreadRemains = root["Remains"]?.DeepClone();
                    lostAny = true;
                    sapi.Logger.Error("[F&F] Village remains could not be read; they are kept in the save as they were: {0}", e);
                }

                // Once, after both lists have been read, and named after what failed
                // rather than after the whole file: the readable villages change every
                // day, the unread records are written back exactly as they came.
                if (lostAny) KeepUnreadable(raw, UnreadFingerprint());
                if (remains != null)
                {
                    foreach (VillageRemains r in remains)
                    {
                        if (r != null && r.Pending && !byId.ContainsKey(r.VillageId)) remainsPending.Add(r);
                    }
                }

                // Never trust a saved counter over the data itself, including the records
                // that did not read: their ids are still on crates, cairns and villagers.
                nextId = Math.Max(ReadOr(root["NextId"], 1L), 1);
                foreach (long id in byId.Keys) if (id >= nextId) nextId = id + 1;
                foreach (VillageRemains r in remainsPending) if (r.VillageId >= nextId) nextId = r.VillageId + 1;
                if (highestUnread >= nextId) nextId = highestUnread + 1;

                List<int[]> stocked = ReadOr<List<int[]>>(root["StockedCentres"], null);
                if (stocked != null)
                {
                    foreach (int[] c in stocked) if (c != null && c.Length >= 2) stockedCentres.Add(new[] { c[0], c[1] });
                }

                sapi.Logger.Notification("[F&F] Loaded {0} village(s).", byId.Count);

                if (lostAny)
                {
                    sapi.Logger.Warning(
                        "[F&F] Some villages could not be read, so no storehouse will be treated as an orphan this session. "
                        + "Crates pointing at a missing village are held as they are until the data is fixed.");
                }
                else
                {
                    villagesTrusted = true;
                }
            }
            catch (Exception e)
            {
                // Nothing usable came out of the file, so nothing this session holds may be
                // written over it. The next save used to replace every village with an
                // empty list.
                saveUnreadable = true;
                KeepUnreadable(raw, Fingerprint(raw));
                sapi.Logger.Error("[F&F] Village save data failed to load: {0}", e);
                sapi.Logger.Error("[F&F] Continuing with the {0} village(s) read so far so the world still opens. Villages will not be saved this session.", byId.Count);
            }
        }

        private static T ReadOr<T>(JToken token, T fallback)
        {
            if (token == null || token.Type == JTokenType.Null) return fallback;
            try { return token.ToObject<T>(); }
            catch { return fallback; }
        }

        /// <summary>
        /// Keeps a copy of village data that could not be read in full, under its own key,
        /// before the next save writes over it with whatever did load. Recoverable by hand;
        /// without this it was simply gone.
        ///
        /// **Once per failure, not once per load.** The key used to carry the day number,
        /// so every session opened on a new day stored another full copy of the save, and
        /// a world with one bad record grew by the size of its whole village file each
        /// time it was played, for good. The key now names what failed, so the same
        /// failure finds its copy already there and stores nothing; a different failure
        /// gets a copy of its own. The first copy is the one kept, because it is the one
        /// taken before this build had written anything over the readable part.
        /// </summary>
        private void KeepUnreadable(byte[] raw, string fingerprint)
        {
            if (raw == null || raw.Length == 0 || keptUnreadable) return;
            try
            {
                string key = SaveKey + "-unreadable-" + (fingerprint ?? Fingerprint(raw));
                byte[] had = sapi.WorldManager.SaveGame.GetData(key);
                if (had != null && had.Length > 0)
                {
                    sapi.Logger.Warning("[F&F] The unreadable village data is already kept in the save under '{0}'.", key);
                    keptUnreadable = true;
                    return;
                }

                sapi.WorldManager.SaveGame.StoreData(key, raw);
                sapi.Logger.Warning("[F&F] Kept a copy of the unreadable village data in the save under '{0}'.", key);
                keptUnreadable = true;
            }
            catch (Exception e)
            {
                sapi.Logger.Error("[F&F] Could not keep a copy of the unreadable village data: {0}", e.Message);
            }
        }

        /// <summary>A short, stable name for some bytes: the first 16 hex digits of their SHA-256.</summary>
        private static string Fingerprint(byte[] bytes)
        {
            if (bytes == null) return "none";
            byte[] hash = System.Security.Cryptography.SHA256.HashData(bytes);
            return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
        }

        /// <summary>
        /// The fingerprint of what did not read, and nothing else: the unread village
        /// records, and of the remains only the entries that will not read on their own.
        ///
        /// Both are written back verbatim on every save, so the next load sees the same
        /// records and arrives at the same name. The readable remains are left out because
        /// a save appends this session's new ones to the unread list, and counting them
        /// would make every session's failure look new.
        /// </summary>
        private string UnreadFingerprint()
        {
            var sb = new StringBuilder();
            foreach (JToken t in unreadVillages) sb.Append(t.ToString(Formatting.None)).Append('\n');

            sb.Append("remains\n");
            if (unreadRemains is JArray arr)
            {
                foreach (JToken r in arr)
                {
                    bool reads;
                    try { r?.ToObject<VillageRemains>(); reads = true; }
                    catch { reads = false; }
                    if (!reads) sb.Append(r.ToString(Formatting.None)).Append('\n');
                }
            }
            else if (unreadRemains != null)
            {
                sb.Append(unreadRemains.ToString(Formatting.None));
            }

            return Fingerprint(Encoding.UTF8.GetBytes(sb.ToString()));
        }

        /// <summary>
        /// Makes a loaded record safe to use: every collection present, no null entries.
        ///
        /// Newtonsoft keeps a field initialiser for a missing key but not for an explicit
        /// null, so a save holding "Plots": null left the list null where one omitting it
        /// left it empty. Only four of the collections were guarded here, and the rest
        /// were dereferenced unchecked in several places, which meant one bad value in a
        /// save took out world load instead of costing that one field. All of them now,
        /// the same reasoning CultureConfig applies to culture files.
        /// </summary>
        private static void Normalise(Village v)
        {
            v.Name ??= "";
            v.CultureCode ??= CultureSystem.DefaultCulture;

            v.MemberIds ??= new List<long>();
            v.MemberMissedDays ??= new Dictionary<long, int>();
            v.Ledger ??= new VillageLedger();
            v.Ledger.Grow();
            v.Standing ??= new Dictionary<string, float>();

            v.Facilities ??= new List<VillageFacility>();
            v.Facilities.RemoveAll(f => f == null);

            v.Plots ??= new List<VillagePlot>();
            v.Plots.RemoveAll(p => p == null);
            foreach (VillagePlot p in v.Plots) p.WorkerIds ??= new List<long>();

            v.BuildSites ??= new List<VillageBuildSite>();
            v.DayLog ??= new List<string>();
            v.Streets ??= new List<long>();
            v.StreetQueue ??= new List<long>();
            v.PavedCache = null;
            v.HousingReserves ??= new List<HousingReserve>();
            v.HousingReserves.RemoveAll(r => r == null);
            v.FormationReserves ??= new List<FormationReserve>();
            v.FormationReserves.RemoveAll(r => r == null);
            v.Lights ??= new List<VillageLight>();
            v.Lights.RemoveAll(l => l == null);
            v.SaplingStock ??= new Dictionary<string, int>();
            if (!double.IsFinite(v.LastChurnDay)) v.LastChurnDay = -1e9;
            v.DayLog.RemoveAll(l => l == null);
            v.BuildSites.RemoveAll(s => s == null);

            v.SeedStock ??= new Dictionary<string, int>();
            v.ToolRack ??= new Dictionary<string, int>();
            v.ViableSeeds ??= new List<string>();
            v.ViableSeeds.RemoveAll(s => s == null);

            v.ClaimHeldFacilities ??= new List<int[]>();
            v.ClaimHeldFacilities.RemoveAll(p => p == null || p.Length < 3);
        }

        private void OnGameWorldSave()
        {
            SaveWorldgenCells();

            // The file on disk is the only complete copy there is. Writing what this
            // session holds over it would replace every village with what little loaded.
            if (saveUnreadable)
            {
                if (!warnedNotSaving)
                {
                    warnedNotSaving = true;
                    sapi.Logger.Warning("[F&F] Village data did not load, so it is not being saved over. Fix or remove it and reload.");
                }
                return;
            }

            long t0 = DevStats.Save.Begin();
            try
            {
                var data = new SaveData { Version = SaveFormatVersion, NextId = nextId };
                data.Villages.AddRange(byId.Values);
                data.Remains.AddRange(remainsPending);
                data.StockedCentres.AddRange(stockedCentres);

                string json;
                if (unreadVillages.Count == 0 && unreadRemains == null)
                {
                    json = JsonConvert.SerializeObject(data, Formatting.None);
                }
                else
                {
                    // The records that did not read go back exactly as they came, so the
                    // villages in them are still there once the data is fixed.
                    JObject root = JObject.FromObject(data);
                    var list = (JArray)root["Villages"];
                    foreach (JToken t in unreadVillages) list.Add(t.DeepClone());

                    // Unread remains: an array goes back with this session's new ones
                    // added; anything else goes back as it was, and this session's new
                    // remains are lost rather than the old ones.
                    if (unreadRemains is JArray oldRemains)
                    {
                        var merged = (JArray)oldRemains.DeepClone();
                        foreach (JToken r in (JArray)root["Remains"]) merged.Add(r);
                        root["Remains"] = merged;
                    }
                    else if (unreadRemains != null)
                    {
                        root["Remains"] = unreadRemains.DeepClone();
                    }
                    json = root.ToString(Formatting.None);
                }
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                sapi.WorldManager.SaveGame.StoreData(SaveKey, bytes);

                // Summed over saves; divided by save.registry's calls it is the size of one.
                DevStats.Bump("save.registry_bytes", bytes.Length);
            }
            catch (Exception e)
            {
                sapi.Logger.Error("[F&F] Villages failed to save: {0}", e);
            }
            finally
            {
                DevStats.Save.End(t0);
            }
        }
    }
}

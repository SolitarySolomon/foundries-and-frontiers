using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>A light the village placed, or means to (E9).</summary>
    public class VillageLight
    {
        [JsonProperty] public int X, Y, Z;
        /// <summary>Whether it has ever been placed. A planned light is placed by the fire tender's first visit.</summary>
        [JsonProperty] public bool Placed;

        /// <summary>Not tried again before this (server seconds), after the tender could not reach it. Not saved.</summary>
        [JsonIgnore] public double SkipUntil;

        /// <summary>Times this light was found gone (not burned out) and replaced, and the day of the last.</summary>
        [JsonProperty] public int Losses;
        [JsonProperty] public double LastLossDay = -1;

        /// <summary>For a hearth: pieces in the fuel slot after the last feed, and when (server seconds). Not saved.</summary>
        [JsonIgnore] public int FedCount = -1;
        [JsonIgnore] public double FedAt;

        /// <summary>For a hearth: the site that recorded it. Not saved.</summary>
        [JsonIgnore] public VillageBuildSite Site;
    }

    /// <summary>
    /// Street lights and the fire tender's round (BUILD_ORDER E9).
    ///
    /// Once a day the village plans a basic torch beside its streets wherever none of its
    /// lights is within <see cref="FFConfig.LightConfig.Spacing"/> blocks, on open ground
    /// it may build on. Nothing is placed then: the fire tender walks to each planned or
    /// dark light in turn, pays for a lit torch from the store and sets it there. A basic
    /// torch burns 48 in-game hours and then is a burned out torch (torch.json,
    /// transientProps), so a village with no fire tender, or nothing to pay with, goes dark
    /// in two days, which is the first sign of a village in trouble.
    ///
    /// The list is the village's own, recorded when planned. Lights are never found by
    /// scanning for torches, or the round would claim a player's. A spot where something
    /// else now stands is dropped from the list, never cleared.
    ///
    /// Light from the game: a lit torch gives 14, and the engine will not open a rift where
    /// block light is 3 or more (see BUILD_ORDER E9 and docs/vs-engine 03). The spacing
    /// default is worked out from that rule on paper, not measured; check it with F3.
    /// </summary>
    public partial class VillageRegistry
    {
        public const string LitTorchCode = "torch-basic-lit-up";

        /// <summary>What a torch is priced as: the recipes make the unlit one, and the lit one has none.</summary>
        public const string PricedTorchCode = "torch-basic-extinct-up";

        /// <summary>
        /// Whether rain or snow would put a torch here out. A lit torch is TemperatureSensitive
        /// (torch.json): under open sky with precipitation over 0.04 it goes extinct within
        /// seconds (BEBehaviorTemperatureSensitive, decompiled), so lighting it then is paying
        /// for nothing.
        /// </summary>
        private bool RainingOn(VillageLight l)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            if (ba.GetRainMapHeightAt(l.X, l.Z) > l.Y) return false;
            var weather = sapi.ModLoader.GetModSystem<Vintagestory.GameContent.WeatherSystemBase>();
            if (weather == null) return false;
            return weather.GetPrecipitation(new Vec3d(l.X + 0.5, l.Y + 0.5, l.Z + 0.5)) > 0.04;
        }

        /// <summary>Snow, grass and the like a torch may simply replace; never anything with a block entity.</summary>
        private static bool Clearable(IBlockAccessor ba, Block b, BlockPos pos)
            => b != null && b.Id != 0 && !b.IsLiquid() && CompatLists.LightCover.Contains(b.FirstCodePart())
               && (ba.GetBlockEntity(pos) == null || ba.GetBlockEntity(pos) is Vintagestory.GameContent.BlockEntityTransient);

        private void PlanLights(Village v)
        {
            var cfg = FFConfig.Current.Lights;
            if (v == null || !cfg.Enabled) return;
            v.Lights ??= new List<VillageLight>();
            if (v.Lights.Count >= cfg.MaxLights) return;

            HashSet<long> paved = PavedSet(v);
            if (paved.Count == 0) return;
            int spacing = Math.Max(2, cfg.Spacing);
            int added = 0;
            var columns = new List<long>(paved);
            columns.Sort();
            foreach (long c in columns)
            {
                if (v.Lights.Count >= cfg.MaxLights || added >= cfg.PlannedPerDay) break;
                (int x, int z) = UnpackColumn(c);
                if (LightWithin(v, x, z, spacing)) continue;
                // Beside the street rather than on it, so it is never in the way.
                foreach (var (dx, dz) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    int lx = x + dx, lz = z + dz;
                    if (paved.Contains(PackColumn(lx, lz))) continue;
                    if (!LightSpot(v, lx, lz, out int y)) continue;
                    v.Lights.Add(new VillageLight { X = lx, Y = y, Z = lz });
                    added++;
                    break;
                }
            }
            if (added > 0)
                FFLog.VillageVerbose(v, FFLog.Cat.Build, "{0} plans {1} street light(s), {2} in all.", v.Name, added, v.Lights.Count);
        }

        private static bool LightWithin(Village v, int x, int z, int r)
        {
            foreach (VillageLight l in v.Lights)
                if (Math.Abs(l.X - x) <= r && Math.Abs(l.Z - z) <= r) return true;
            return false;
        }

        /// <summary>
        /// Whether a torch may stand on this column, and at what height: solid ground the
        /// village may build on, nothing but air above it, nobody's building, plot or claim.
        /// </summary>
        private bool LightSpot(Village v, int x, int z, out int y)
        {
            y = 0;
            IBlockAccessor ba = sapi.World.BlockAccessor;
            int ground = Ground.SurfaceAt(ba, new BlockPos(0, 0, 0, 0), x, z, 4);
            if (ground <= 0) return false;
            var below = new BlockPos(x, ground, z, 0);
            var at = below.UpCopy();
            Block under = ba.GetBlock(below);
            if (under == null || !under.SideSolid[BlockFacing.UP.Index] || under.IsLiquid()) return false;
            if (ba.GetBlockEntity(below) != null) return false;
            Block atBlock = ba.GetBlock(at);
            if ((atBlock?.Id != 0 && !Clearable(ba, atBlock, at)) || ba.GetBlock(at, BlockLayersAccess.Fluid)?.Id != 0) return false;
            // Not on a street still to be laid either: the paver would find it built on and drop the column.
            if (v.StreetQueue != null && v.StreetQueue.Contains(PackColumn(x, z))) return false;
            if (!v.Contains(at)) return false;
            if (PlotAt(v, at) != null) return false;
            if (OverlapsASiteOf(v, x, z, 1, 1, margin: 0, reserve: false)) return false;
            if (CoversAFixture(v, x, z, x, z)) return false;
            if (InFormationReserve(v, x, z, x, z)) return false;
            if (!LandClaims.AreaAllows(v, x, z, x, z)) return false;
            y = at.Y;
            return true;
        }

        /// <summary>What a light wants: null if it is burning, else "place" or "relight". Drops a light whose spot is taken.</summary>
        public string LightNeeds(Village v, VillageLight l)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var pos = new BlockPos(l.X, l.Y, l.Z, 0);
            if (ba.GetChunkAtBlockPos(pos) == null) return null;
            Block b = ba.GetBlock(pos);
            if (b == null) return null;
            string code = b.Code?.Path ?? "";
            if (b.Id == 0 || Clearable(ba, b, pos)) return l.Placed ? "relight" : "place";
            // A torch the village never placed is somebody else's, not one to adopt.
            if (code.StartsWith("torch-") && !l.Placed) return "taken";
            if (code.StartsWith("torch-") && code.Contains("-lit-")) return null;
            if (b.Code.ToString() == "game:" + PricedTorchCode) return "rekindle";
            if (!code.StartsWith("torch-basic-") || b.Code.Domain != "game") return "taken";
            if (code.StartsWith("torch-")) return "relight";
            return "taken";
        }

        /// <summary>The nearest light that wants the fire tender, inside the claim.</summary>
        public VillageLight NextLight(Village v, int fromX, int fromZ)
        {
            if (v?.Lights == null) return null;
            double now = sapi.World.ElapsedMilliseconds / 1000.0;
            VillageLight best = null;
            long bestD = long.MaxValue;
            for (int i = v.Lights.Count - 1; i >= 0; i--)
            {
                VillageLight l = v.Lights[i];
                string need = LightNeeds(v, l);
                if (need == "taken")
                {
                    v.Lights.RemoveAt(i);
                    FFLog.VillageVerbose(v, FFLog.Cat.Build, "{0} drops its light at {1},{2},{3}: something else stands there.", v.Name, l.X, l.Y, l.Z);
                    continue;
                }
                if (need == null || now < l.SkipUntil || RainingOn(l)) continue;
                long dx = l.X - fromX, dz = l.Z - fromZ, d = dx * dx + dz * dz;
                if (d < bestD) { bestD = d; best = l; }
            }
            return best;
        }

        /// <summary>
        /// Sets a lit torch at a light, paid for from the store. The burned out one, if
        /// there is one, is taken away: it drops nothing in the game either.
        /// </summary>
        public bool TryLight(Village v, VillageLight l, out string why)
        {
            why = null;
            string need = LightNeeds(v, l);
            if (need == null) { why = "already burning"; return false; }
            if (need == "taken") { v.Lights.Remove(l); why = "something else stands there"; return false; }
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var pos = new BlockPos(l.X, l.Y, l.Z, 0);
            Block under = ba.GetBlock(pos.DownCopy());
            if (under == null || !under.SideSolid[BlockFacing.UP.Index]) { v.Lights.Remove(l); why = "nothing to stand on"; return false; }
            if (!LandClaims.AreaAllows(v, l.X, l.Z, l.X, l.Z)) { v.Lights.Remove(l); why = "claimed land"; return false; }
            // A spot planned days ago may have had a house, a plot or a street put on it
            // since: ask the whole question again before setting anything there.
            if (!l.Placed && (!LightSpot(v, l.X, l.Z, out int y) || y != l.Y)) { v.Lights.Remove(l); why = "the spot is no longer free"; return false; }
            if (RainingOn(l)) { why = "raining"; return false; }

            // Gone, not burned out, twice in two days: somebody is taking them. Let it go
            // rather than hand out a torch a day at the store's cost.
            if (l.Placed && ba.GetBlock(pos)?.Id == 0)
            {
                double today = Math.Floor(sapi.World.Calendar.TotalDays);
                l.Losses = l.LastLossDay >= 0 && today - l.LastLossDay <= 2 ? l.Losses + 1 : 1;
                l.LastLossDay = today;
                if (l.Losses >= 2) { v.Lights.Remove(l); why = "its torch keeps being taken"; return false; }
            }

            // Put out by rain, not burned down: lit again from the torch itself, as a player
            // would, at no cost. Only a burned out or missing torch is a new one.
            Block torch = sapi.World.GetBlock(new AssetLocation("game", LitTorchCode));
            if (torch == null) { why = "no torch block is loaded"; return false; }
            EnumVillageResource pool = default;
            float cost = 0;
            if (need != "rekindle" && !TorchPrice(v, out torch, out pool, out cost, out why)) return false;
            if (cost > 0 && !Spend(v, pool, cost)) { why = "short of " + pool.ToString().ToLowerInvariant() + " for a torch"; return false; }

            Block was = ba.GetBlock(pos);
            if (was != null && was.Id != 0 && was.Id != torch.Id && !(was.Code?.Path ?? "").StartsWith("torch-")) ba.SetBlock(0, pos);
            ba.SetBlock(torch.Id, pos);
            // SetBlock already calls OnBlockPlaced, which starts the 48 hour burn from now
            // (ServerWorldMap.SpawnBlockEntity); a second call only sets the same time again.
            ba.GetBlockEntity(pos)?.OnBlockPlaced(null);
            ba.MarkBlockDirty(pos);
            l.Placed = true;
            return true;
        }

        /// <summary>What a block costs the village to place, from the building price table.</summary>
        public bool PriceOfBlock(Block block, out EnumVillageResource pool, out float cost)
        {
            pool = default; cost = 0;
            return block != null && Buildings != null && Buildings.PriceOf(block, out pool, out cost);
        }

        /// <summary>The lit torch, and what one costs, priced as the unlit torch the recipes make.</summary>
        public bool TorchPrice(Village v, out Block torch, out EnumVillageResource pool, out float cost, out string why)
        {
            why = null; pool = default; cost = 0;
            torch = sapi.World.GetBlock(new AssetLocation("game", LitTorchCode));
            Block priced = sapi.World.GetBlock(new AssetLocation("game", PricedTorchCode)) ?? torch;
            if (torch == null) { why = "no torch block is loaded"; return false; }
            if (Buildings == null || !Buildings.PriceOf(priced, out pool, out cost)) { why = "a torch has no price"; return false; }
            return true;
        }

        /// <summary>Whether the store could pay for a torch now, asked before the walk.</summary>
        public bool CanAffordTorch(Village v)
            => TorchPrice(v, out _, out EnumVillageResource pool, out float cost, out _) && (cost <= 0 || v.Ledger.CanAfford(pool, cost));

        public string DescribeLights(Village v)
        {
            if (v.Lights == null || v.Lights.Count == 0) return "none planned";
            int burning = 0, dark = 0, planned = 0, unseen = 0;
            foreach (VillageLight l in v.Lights)
            {
                if (sapi.World.BlockAccessor.GetChunkAtBlockPos(new BlockPos(l.X, l.Y, l.Z, 0)) == null) { unseen++; continue; }
                string n = LightNeeds(v, l);
                if (n == null) burning++;
                else if (!l.Placed) planned++;
                else dark++;
            }
            return burning + " burning, " + dark + " dark, " + planned + " planned" + (unseen > 0 ? ", " + unseen + " not loaded" : "");
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Villages that found themselves (BUILD_ORDER E15).
    ///
    /// The world is cut into square cells (<see cref="FFConfig.WorldgenConfig.CellBlocks"/>).
    /// Each cell gets one roll, fixed by the world seed and the cell, the first time a
    /// player is near enough for it to matter: no village, or a village at a spot in it
    /// fixed the same way. The spot is founded once its ground is loaded and no player is
    /// close enough to watch it appear, by the same <c>Create</c> the command uses, so every
    /// rule a hand-founded village obeys (spacing, land claims, unread save data) holds. Its
    /// culture is picked among those whose climate range (<c>worldgen</c> in the culture
    /// file) takes the spot's worldgen temperature, rainfall and forest, by weight. A small
    /// founding party walks in with it; the rest arrive the way newcomers always do.
    ///
    /// This is not a worldgen pass. Founding needs loaded chunks, block entities and
    /// villagers, none of which the worldgen threads can make, so it runs on the main thread
    /// a few cells around each player. A cell rolled once is never rolled again, whatever
    /// the outcome, and the rolls are saved with the world.
    ///
    /// **Only on ground generated while the mod was running.** Every map region the
    /// engine generates is noted (MapRegionGeneration), and a village founds itself only
    /// where its whole claim lies in noted regions. Ground a player explored before the
    /// mod was added, and the base they built on it, is never offered. Even on fresh
    /// ground the whole claim is refused if it touches a land claim, a structure the
    /// world generated (ruins, traders), or a block entity that is not a plant, which is
    /// what a player's chest, door or bed is.
    ///
    /// A player 128 blocks off may still be able to see it appear: that is inside a normal
    /// view distance. It is rare rather than impossible.
    /// </summary>
    public partial class VillageRegistry
    {
        private const string WorldgenSaveKey = "foundriesfrontiers:worldgenCells";
        private readonly HashSet<long> decidedCells = new HashSet<long>();
        private bool worldgenCellsLoaded;

        /// <summary>Map regions generated since the mod was added. Written on worldgen threads.</summary>
        private readonly HashSet<long> freshRegions = new HashSet<long>();
        private readonly object freshLock = new object();

        /// <summary>The cell size the saved rolls were made with; a different one would re-roll the world.</summary>
        private int savedCellBlocks;
        private bool warnedCellSize;

        private const int WorldgenSaveVersion = 2;

        private void HookWorldgenRegions()
        {
            sapi.Event.MapRegionGeneration(OnMapRegionGenerated, "standard");
            sapi.Event.MapRegionGeneration(OnMapRegionGenerated, "superflat");
        }

        private void OnMapRegionGenerated(IMapRegion region, int regionX, int regionZ, Vintagestory.API.Datastructures.ITreeAttribute chunkGenParams)
        {
            // Known gap: the engine also regenerates an old region whose worldgen version is
            // out of date (pre version 3), through this same event and with its structures
            // put back only afterwards, so such a region counts as fresh. BuiltWithin is then
            // the only guard. A player build with no block entity at all is not seen either.
            lock (freshLock) freshRegions.Add(CellKey(regionX, regionZ));
        }

        /// <summary>
        /// True if every map region under the box was generated since the mod was added,
        /// false if one was not, null if one has not been generated or loaded yet (wait).
        /// </summary>
        private bool? AllFresh(int minX, int minZ, int maxX, int maxZ)
        {
            int rs = sapi.WorldManager.RegionSize;
            for (int rx = (int)Math.Floor(minX / (double)rs); rx <= (int)Math.Floor(maxX / (double)rs); rx++)
                for (int rz = (int)Math.Floor(minZ / (double)rs); rz <= (int)Math.Floor(maxZ / (double)rs); rz++)
                {
                    bool fresh;
                    lock (freshLock) fresh = freshRegions.Contains(CellKey(rx, rz));
                    if (fresh) continue;
                    if (sapi.WorldManager.GetMapRegion(rx, rz) == null) return null;
                    return false;
                }
            return true;
        }

        private static long CellKey(int cx, int cz) => ((long)cx << 32) ^ (uint)cz;

        private void LoadWorldgenCells()
        {
            decidedCells.Clear();
            worldgenCellsLoaded = false;
            try
            {
                byte[] raw = sapi.WorldManager.SaveGame.GetData(WorldgenSaveKey);
                savedCellBlocks = 0;
                lock (freshLock) freshRegions.Clear();
                if (raw != null && raw.Length >= 4)
                {
                    using var br = new BinaryReader(new MemoryStream(raw));
                    int first = br.ReadInt32();
                    if (first == -WorldgenSaveVersion)
                    {
                        savedCellBlocks = br.ReadInt32();
                        int n = br.ReadInt32();
                        for (int i = 0; i < n; i++) decidedCells.Add(br.ReadInt64());
                        int f = br.ReadInt32();
                        lock (freshLock) for (int i = 0; i < f; i++) freshRegions.Add(br.ReadInt64());
                    }
                    // The first version wrote no fresh regions and no cell size; its
                    // decided cells are dropped, since nothing it rolled is fresh anyway.
                }
                worldgenCellsLoaded = true;
            }
            catch (Exception e)
            {
                // Not loaded means not rolled: better no new villages this session than
                // every explored cell rolled a second time.
                sapi.Logger.Warning("[F&F] Could not read which places have had their village roll ({0}). No villages will found themselves this session.", e.Message);
            }
        }

        private void SaveWorldgenCells()
        {
            if (!worldgenCellsLoaded) return;
            using var ms = new MemoryStream();
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(-WorldgenSaveVersion);
                bw.Write(savedCellBlocks > 0 ? savedCellBlocks : Math.Max(128, FFConfig.Current.Worldgen.CellBlocks));
                bw.Write(decidedCells.Count);
                foreach (long k in decidedCells) bw.Write(k);
                long[] fresh;
                lock (freshLock) { fresh = new long[freshRegions.Count]; freshRegions.CopyTo(fresh); }
                bw.Write(fresh.Length);
                foreach (long k in fresh) bw.Write(k);
            }
            sapi.WorldManager.SaveGame.StoreData(WorldgenSaveKey, ms.ToArray());
        }

        /// <summary>A generator fixed by the world seed, the cell and the purpose.</summary>
        private Random CellRandom(int cx, int cz, int salt)
        {
            unchecked
            {
                long h = sapi.World.Seed;
                h = h * 6364136223846793005L + cx * 73856093L;
                h = h * 6364136223846793005L + cz * 19349663L;
                h = h * 6364136223846793005L + salt * 83492791L;
                return new Random((int)(h ^ (h >> 32)));
            }
        }

        private void OnWorldgenCheck(float dt)
        {
            var cfg = FFConfig.Current.Worldgen;
            if (!cfg.Enabled || !worldgenCellsLoaded || saveUnreadable || unreadVillages.Count > 0) return;
            int size = Math.Max(128, cfg.CellBlocks);
            if (savedCellBlocks == 0) savedCellBlocks = size;
            else if (savedCellBlocks != size)
            {
                // A new cell size would put every saved roll on a different grid and roll
                // the whole world again.
                if (!warnedCellSize)
                    sapi.Logger.Warning("[F&F] Worldgen.CellBlocks is {0} but this world was rolled at {1}. No village will found itself until it is set back.", size, savedCellBlocks);
                warnedCellSize = true;
                return;
            }

            foreach (IPlayer p in sapi.World.AllOnlinePlayers)
            {
                if (p?.Entity == null || p is not IServerPlayer sp || sp.ConnectionState != EnumClientState.Playing) continue;
                int pcx = (int)Math.Floor(p.Entity.Pos.X / size), pcz = (int)Math.Floor(p.Entity.Pos.Z / size);
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                        TryCell(pcx + dx, pcz + dz, size, cfg);
            }
        }

        private void TryCell(int cx, int cz, int size, FFConfig.WorldgenConfig cfg)
        {
            long key = CellKey(cx, cz);
            if (decidedCells.Contains(key)) return;

            Random roll = CellRandom(cx, cz, 0);
            if (roll.NextDouble() >= cfg.ChancePerCell) { Decide(key, null); return; }

            // A few spots in the cell, in a fixed order. The first one that is loaded and
            // unwatched is judged; a spot that is not loaded yet is waited for, not skipped.
            int margin = Math.Min(size / 4, LargestClaimRadius() + 8);
            for (int attempt = 0; attempt < 6; attempt++)
            {
                Random at = CellRandom(cx, cz, 1 + attempt);
                int x = cx * size + margin + at.Next(Math.Max(1, size - 2 * margin));
                int z = cz * size + margin + at.Next(Math.Max(1, size - 2 * margin));

                // Ground the world made before the mod was here is never offered.
                int claim = LargestClaimRadius();
                bool? fresh = AllFresh(x - claim, z - claim, x + claim, z + claim);
                if (fresh == null) return;                     // not generated yet: wait
                if (fresh == false) continue;

                var probe = new BlockPos(0, 0, 0, 0);
                int ground = Ground.SurfaceAt(sapi.World.BlockAccessor, probe, x, z, 4);
                if (ground <= 0) return;                       // not loaded: wait

                double nearest = NearestPlayer(x, z);
                if (nearest < cfg.MinPlayerBlocks) return;     // someone would watch it appear: wait
                if (nearest > cfg.MaxPlayerBlocks) return;     // nobody near: no hurry

                string why = SpotProblem(x, ground, z, out string culture, at);
                if (why == NotLoaded) return;                  // wait, do not skip
                if (why != null)
                {
                    FFLog.Verbose(FFLog.Cat.General, "Village roll for cell {0},{1}: {2},{3} refused: {4}.", cx, cz, x, z, why);
                    continue;
                }

                Village v = Create(new BlockPos(x, ground + 1, z, 0), culture, null, out string error);
                if (v == null)
                {
                    FFLog.Verbose(FFLog.Cat.General, "Village roll for cell {0},{1}: {2},{3} not founded: {4}.", cx, cz, x, z, error);
                    continue;
                }
                v.FoundedByWorld = true;
                SpawnFoundingParty(v, cfg);
                FFLog.Info(FFLog.Cat.General, "{0}, a {1} village, founded itself at {2},{3},{4} (cell {5},{6}).",
                    v.Name, culture, x, ground + 1, z, cx, cz);
                Decide(key, v);
                return;
            }
            Decide(key, null);
        }

        private void Decide(long key, Village v) => decidedCells.Add(key);

        private double NearestPlayer(int x, int z)
        {
            double best = double.MaxValue;
            foreach (IPlayer p in sapi.World.AllOnlinePlayers)
            {
                if (p?.Entity == null) continue;
                double dx = p.Entity.Pos.X - x, dz = p.Entity.Pos.Z - z;
                best = Math.Min(best, Math.Sqrt(dx * dx + dz * dz));
            }
            return best;
        }

        /// <summary>
        /// Null if a village could stand here, and which culture; otherwise why not. Dry,
        /// level enough across the middle of the claim, and a climate some culture lives in.
        /// </summary>
        private string SpotProblem(int x, int ground, int z, out string culture, Random rand)
        {
            culture = null;
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var probe = new BlockPos(0, 0, 0, 0);
            int reach = 6, lo = int.MaxValue, hi = int.MinValue;
            for (int dx = -reach; dx <= reach; dx += 3)
            {
                for (int dz = -reach; dz <= reach; dz += 3)
                {
                    int g = Ground.SurfaceAt(ba, probe, x + dx, z + dz, 4);
                    if (g <= 0) return NotLoaded;
                    if (ba.GetBlock(new BlockPos(x + dx, g + 1, z + dz, 0), BlockLayersAccess.Fluid)?.IsLiquid() == true
                        || ba.GetBlock(new BlockPos(x + dx, g, z + dz, 0))?.IsLiquid() == true) return "water";
                    lo = Math.Min(lo, g); hi = Math.Max(hi, g);
                }
            }
            if (hi - lo > FFConfig.Current.Worldgen.MaxRise) return "too steep (" + (hi - lo) + " blocks across the middle)";
            if (ground < sapi.World.SeaLevel) return "below sea level";

            // The whole claim the village could ever grow to: no land claim, no generated
            // structure, nothing anybody built.
            int r = LargestClaimRadius();
            if (LandClaims.BlockingInArea(new Village(), x - r, z - r, x + r, z + r) != null) return "a land claim is within reach";
            string built = BuiltWithin(x - r, z - r, x + r, z + r, ground);
            if (built != null) return built;

            ClimateCondition c = ba.GetClimateAt(new BlockPos(x, ground, z, 0), EnumGetClimateMode.WorldGenValues);
            if (c == null) return "no climate readable here";

            var cultures = sapi.ModLoader.GetModSystem<CultureSystem>();
            var fits = new List<(string Code, float Weight)>();
            float total = 0;
            foreach (string code in cultures.Codes)
            {
                Culture cu = cultures.Get(code);
                var w = cu?.Worldgen;
                if (w == null || !(w.Weight > 0)) continue;
                if (c.Temperature < w.MinTemp || c.Temperature > w.MaxTemp) continue;
                if (c.WorldgenRainfall < w.MinRain || c.WorldgenRainfall > w.MaxRain) continue;
                if (c.ForestDensity < w.MinForest || c.ForestDensity > w.MaxForest) continue;
                fits.Add((code, w.Weight));
                total += w.Weight;
            }
            if (fits.Count == 0)
                return "no culture lives at " + c.Temperature.ToString("0") + "C, rain " + c.WorldgenRainfall.ToString("0.00")
                     + ", forest " + c.ForestDensity.ToString("0.00");

            double pick = rand.NextDouble() * total;
            foreach (var f in fits)
            {
                if (pick < f.Weight) { culture = f.Code; return null; }
                pick -= f.Weight;
            }
            culture = fits[fits.Count - 1].Code;
            return null;
        }

        private const string NotLoaded = "not all loaded";

        /// <summary>
        /// Why this box is somebody's, or null: a structure worldgen placed in it, or a block
        /// entity other than a plant's (berry bushes and the like carry one) in a loaded
        /// chunk. An unloaded chunk is "not all loaded", to be waited for.
        /// </summary>
        private string BuiltWithin(int minX, int minZ, int maxX, int maxZ, int ground)
        {
            // Near the surface only. Worldgen buries ruins, vugs and translocators all
            // through the ground under any claim, and the village never digs to them.
            int minY = ground - 24, maxY = ground + 64;
            IBlockAccessor ba = sapi.World.BlockAccessor;
            int rs = sapi.WorldManager.RegionSize;
            // One region further each way: a structure is recorded only in the region it was
            // generated from, and may reach across the edge into this one.
            for (int rx = (int)Math.Floor(minX / (double)rs) - 1; rx <= (int)Math.Floor(maxX / (double)rs) + 1; rx++)
                for (int rz = (int)Math.Floor(minZ / (double)rs) - 1; rz <= (int)Math.Floor(maxZ / (double)rs) + 1; rz++)
                {
                    IMapRegion reg = sapi.WorldManager.GetMapRegion(rx, rz);
                    if (reg?.GeneratedStructures == null) continue;
                    foreach (GeneratedStructure gs in reg.GeneratedStructures)
                    {
                        Cuboidi c = gs?.Location;
                        if (c == null) continue;
                        if (c.X2 < minX || c.X1 > maxX || c.Z2 < minZ || c.Z1 > maxZ) continue;
                        if (c.Y2 < minY || c.Y1 > maxY) continue;
                        return "a generated structure (" + (gs.Code ?? "unnamed") + ") is within reach";
                    }
                }

            int cy0 = Math.Max(0, minY >> 5), cy1 = Math.Min(sapi.WorldManager.MapSizeY / 32 - 1, maxY >> 5);
            for (int cx = minX >> 5; cx <= maxX >> 5; cx++)
                for (int cz = minZ >> 5; cz <= maxZ >> 5; cz++)
                {
                    if (sapi.WorldManager.GetMapChunk(cx, cz) == null) return NotLoaded;
                    for (int cy = cy0; cy <= cy1; cy++)
                    {
                        IWorldChunk chunk = ba.GetChunk(cx, cy, cz);
                        if (chunk == null) return NotLoaded;
                        if (chunk.BlockEntities == null || chunk.BlockEntities.Count == 0) continue;
                        foreach (var kv in chunk.BlockEntities)
                        {
                            BlockPos p = kv.Key;
                            if (p.X < minX || p.X > maxX || p.Z < minZ || p.Z > maxZ || p.Y < minY || p.Y > maxY) continue;
                            Block b = kv.Value?.Block ?? ba.GetBlock(p);
                            // Judged by code, not material: a wild beehive is Other, a fruit
                            // tree branch Wood, a snowed-on berry bush Snow (compat.json).
                            string first = b?.FirstCodePart() ?? "";
                            string path = b?.Code?.Path ?? "";
                            if (CompatLists.WorldgenBlockEntities.Contains(first) || CompatLists.WildPlants.Contains(first)) continue;
                            bool trunk = false;
                            foreach (string pre in CompatLists.GrownTrunkPrefixes) if (path.StartsWith(pre)) { trunk = true; break; }
                            if (trunk) continue;
                            return "something built at " + p.X + "," + p.Y + "," + p.Z + " (" + (b?.Code?.Path ?? "?") + ")";
                        }
                    }
                }
            return null;
        }

        private void SpawnFoundingParty(Village v, FFConfig.WorldgenConfig cfg)
        {
            if (cfg.FoundingParty == null) return;
            int i = 0;
            foreach (string name in cfg.FoundingParty)
            {
                if (!Enum.TryParse(name, true, out EnumTrade trade) || !Enum.IsDefined(typeof(EnumTrade), trade))
                {
                    sapi.Logger.Warning("[F&F] worldgen.foundingParty names '{0}', which is not a trade. Skipped.", name);
                    continue;
                }
                // Round the centre until there is room to stand: never inside the cairn.
                int x = 0, z = 0, y = 0;
                for (int k = 0; k < 8 && y <= 0; k++)
                {
                    double a = (i + k) * 2.1;
                    int rad = 3 + k / 3;
                    x = v.CentreX + (int)Math.Round(Math.Cos(a) * rad);
                    z = v.CentreZ + (int)Math.Round(Math.Sin(a) * rad);
                    y = Ground.StandableIn(sapi.World.BlockAccessor, x, z);
                }
                i++;
                if (y <= 0) { sapi.Logger.Warning("[F&F] Nowhere to stand for a founder of {0}; skipped.", v.Name); continue; }
                // Bare-handed like any walk-in: their tools come off the rack, out of the
                // starting stock, not out of nothing.
                SpawnVillager(v, new Vec3d(x + 0.5, y, z + 0.5), trade, child: false);
            }
        }
    }
}

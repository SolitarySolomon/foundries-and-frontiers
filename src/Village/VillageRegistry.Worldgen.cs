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
    /// Nobody watches one appear: the spot is chosen beyond every player's approved view
    /// distance, claim and all, and its ground is loaded on request (generated, if it is
    /// new) rather than waited for.
    /// </summary>
    public partial class VillageRegistry
    {
        private const string WorldgenSaveKey = "foundriesfrontiers:worldgenCells";
        private readonly HashSet<long> decidedCells = new HashSet<long>();
        private bool worldgenCellsLoaded;

        /// <summary>
        /// Stamped into every map region as it is generated (the region's own mod data, so
        /// it is saved with the region). The engine rebuilds a region whose worldgen version
        /// is out of date through the same event and then copies the old region's mod data
        /// back over the new one (ServerSystemSupplyChunks.GetOrCreateMapRegionNoStore,
        /// decompiled), so a rebuilt old region loses the stamp and an old one never had it.
        /// </summary>
        private const string BornKey = "foundriesfrontiers:born";

        /// <summary>For each undecided cell, a bit per spot judged and refused. Saved.</summary>
        private readonly Dictionary<long, int> refusedSpots = new Dictionary<long, int>();

        /// <summary>The one ground request in flight, world-wide (its cell), and when it was asked.</summary>
        private long groundCell = long.MinValue;
        private int groundAttempt = -1, groundCx, groundCz, groundSeq;
        private double groundAskedAt;

        /// <summary>How often each spot's ground failed to be there when it was due. Not saved.</summary>
        private readonly Dictionary<(long, int), int> groundAsks = new Dictionary<(long, int), int>();

        /// <summary>Regions 0.30.0 recorded as fresh before regions carried a stamp, to be stamped when they load.</summary>
        private readonly HashSet<long> legacyFresh = new HashSet<long>();

        /// <summary>The cell size the saved rolls were made with; a different one would re-roll the world.</summary>
        private int savedCellBlocks;
        private bool warnedCellSize;

        private const int WorldgenSaveVersion = 3;

        private void HookWorldgenRegions()
        {
            sapi.Event.MapRegionLoaded += (Vec2i at, IMapRegion region) =>
            {
                if (region == null || at == null || legacyFresh.Count == 0) return;
                if (legacyFresh.Remove(CellKey(at.X, at.Y)) && region.GetModdata(BornKey) == null)
                    region.SetModdata(BornKey, new byte[] { 1 });
            };
            sapi.Event.MapRegionGeneration(OnMapRegionGenerated, "standard");
            sapi.Event.MapRegionGeneration(OnMapRegionGenerated, "superflat");
        }

        private void OnMapRegionGenerated(IMapRegion region, int regionX, int regionZ, Vintagestory.API.Datastructures.ITreeAttribute chunkGenParams)
        {
            region?.SetModdata(BornKey, new byte[] { 1 });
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
                    IMapRegion reg = sapi.WorldManager.GetMapRegion(rx, rz);
                    if (reg == null) return null;
                    if (legacyFresh.Remove(CellKey(rx, rz)) && reg.GetModdata(BornKey) == null) reg.SetModdata(BornKey, new byte[] { 1 });
                    byte[] born;
                    // Another mod may write this region's mod data from a worldgen thread.
                    try { born = reg.GetModdata(BornKey); } catch (InvalidOperationException) { return null; }
                    if (born == null) return false;
                }
            return true;
        }

        private static long CellKey(int cx, int cz) => ((long)cx << 32) ^ (uint)cz;

        private void LoadWorldgenCells()
        {
            decidedCells.Clear();
            refusedSpots.Clear();
            groundAsks.Clear();
            groundCell = long.MinValue;
            legacyFresh.Clear();
            worldgenCellsLoaded = false;
            try
            {
                byte[] raw = sapi.WorldManager.SaveGame.GetData(WorldgenSaveKey);
                savedCellBlocks = 0;
                if (raw != null && raw.Length >= 4)
                {
                    using var br = new BinaryReader(new MemoryStream(raw));
                    int first = br.ReadInt32();
                    if (first == -3 || first == -2)
                    {
                        savedCellBlocks = br.ReadInt32();
                        int n = br.ReadInt32();
                        for (int i = 0; i < n; i++) decidedCells.Add(br.ReadInt64());
                        // 0.30.0 kept its fresh regions here; they are stamped as they load.
                        int f = br.ReadInt32();
                        for (int i = 0; i < f; i++) legacyFresh.Add(br.ReadInt64());
                        if (first == -3)
                        {
                            int a = br.ReadInt32();
                            for (int i = 0; i < a; i++) { long k = br.ReadInt64(); refusedSpots[k] = br.ReadInt32(); }
                        }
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
                bw.Write(legacyFresh.Count);
                foreach (long k in legacyFresh) bw.Write(k);
                bw.Write(refusedSpots.Count);
                foreach (var kv in refusedSpots) { bw.Write(kv.Key); bw.Write(kv.Value); }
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
            if (!WorldgenReady(cfg, out int size)) return;

            foreach (IPlayer p in sapi.World.AllOnlinePlayers)
            {
                if (p?.Entity == null || p is not IServerPlayer sp || sp.ConnectionState != EnumClientState.Playing) continue;
                int pcx = (int)Math.Floor(p.Entity.Pos.X / size), pcz = (int)Math.Floor(p.Entity.Pos.Z / size);
                // Out to where a spot could be both out of sight and near enough to matter.
                int reach = (int)Math.Ceiling((ViewOf(sp) + LargestClaimRadius() * 1.5 + cfg.BeyondViewBlocks + cfg.MaxBeyondViewBlocks) / size);
                reach = Math.Clamp(reach, 1, 12);
                for (int dx = -reach; dx <= reach; dx++)
                    for (int dz = -reach; dz <= reach; dz++)
                        TryCell(pcx + dx, pcz + dz, size, cfg);
            }
        }

        /// <param name="arrived">
        /// Set when called from a ground request's OnLoaded: only that spot is judged, and
        /// if its ground is still not there to judge, that is counted as a failed arrival
        /// rather than asked for again. Three failed arrivals refuse the spot.
        /// </param>
        private void TryCell(int cx, int cz, int size, FFConfig.WorldgenConfig cfg, int arrived = -1)
        {
            long key = CellKey(cx, cz);
            if (decidedCells.Contains(key)) return;

            Random roll = CellRandom(cx, cz, 0);
            if (roll.NextDouble() >= cfg.ChancePerCell) { Decide(key, null); return; }

            // A few spots in the cell, in a fixed order. A spot judged and refused is
            // remembered (refusedSpots, saved), so its ground is never loaded again. A spot
            // someone could see, or nobody is near, is passed over for now and comes round
            // again: the cell is decided empty only once every spot has been refused.
            refusedSpots.TryGetValue(key, out int refused);
            int margin = Math.Min(size / 4, LargestClaimRadius() + 8);
            int claim = LargestClaimRadius();
            for (int attempt = 0; attempt < 6; attempt++)
            {
                if ((refused & (1 << attempt)) != 0) continue;
                if (arrived >= 0 && attempt != arrived) continue;
                Random at = CellRandom(cx, cz, 1 + attempt);
                int x = cx * size + margin + at.Next(Math.Max(1, size - 2 * margin));
                int z = cz * size + margin + at.Next(Math.Max(1, size - 2 * margin));

                // Out of everyone's sight, the whole claim, and near enough to someone.
                bool inSight = false, nearSomeone = false;
                foreach (IPlayer p in sapi.World.AllOnlinePlayers)
                {
                    if (p?.Entity == null || p is not IServerPlayer sp) continue;
                    double dx = p.Entity.Pos.X - x, dz = p.Entity.Pos.Z - z;
                    double edge = Math.Sqrt(dx * dx + dz * dz) - claim * 1.42;
                    int view = ViewOf(sp);
                    if (edge < Math.Max(cfg.MinPlayerBlocks, view + cfg.BeyondViewBlocks)) inSight = true;
                    if (edge < view + cfg.BeyondViewBlocks + cfg.MaxBeyondViewBlocks) nearSomeone = true;
                }
                if (inSight || !nearSomeone) continue;

                // Its ground, loaded on request and held until this spot is judged.
                int minX = x - claim, minZ = z - claim, maxX = x + claim, maxZ = z + claim;
                string why = ClaimLoaded(minX, minZ, maxX, maxZ) ? null : NotLoaded;
                string culture = null;
                int ground = 0;
                if (why == null) why = JudgeSpot(x, z, minX, minZ, maxX, maxZ, at, out culture, out ground);
                if (why == NotLoaded)
                {
                    if (arrived >= 0) GroundFailed(key, attempt, cx, cz);
                    else AskForGround(key, attempt, cx, cz, size, minX, minZ, maxX, maxZ);
                    return;
                }
                if (why != null)
                {
                    FFLog.Verbose(FFLog.Cat.General, "Village roll for cell {0},{1}: {2},{3} refused: {4}.", cx, cz, x, z, why);
                    Refuse(key, attempt);
                    refused |= 1 << attempt;
                    continue;
                }

                Village v = Create(new BlockPos(x, ground + 1, z, 0), culture, null, out string error);
                if (v == null)
                {
                    FFLog.Verbose(FFLog.Cat.General, "Village roll for cell {0},{1}: {2},{3} not founded: {4}.", cx, cz, x, z, error);
                    Refuse(key, attempt);
                    refused |= 1 << attempt;
                    continue;
                }
                v.FoundedByWorld = true;
                SpawnFoundingParty(v, cfg);
                FFLog.Info(FFLog.Cat.General, "{0}, a {1} village, founded itself at {2},{3},{4} (cell {5},{6}).",
                    v.Name, culture, x, ground + 1, z, cx, cz);
                Decide(key, v);
                return;
            }
            if (refused == (1 << 6) - 1) Decide(key, null);
        }

        /// <summary>Null if a village may stand here; NotLoaded to wait; otherwise why not.</summary>
        private string JudgeSpot(int x, int z, int minX, int minZ, int maxX, int maxZ, Random at, out string culture, out int ground)
        {
            culture = null;
            ground = 0;
            // Ground the world made before the mod was here is never offered.
            bool? fresh = AllFresh(minX, minZ, maxX, maxZ);
            if (fresh == null) return NotLoaded;
            if (fresh == false) return "ground older than the mod";
            ground = Ground.SurfaceAt(sapi.World.BlockAccessor, new BlockPos(0, 0, 0, 0), x, z, 4);
            if (ground <= 0) return NotLoaded;
            return SpotProblem(x, ground, z, out culture, at);
        }

        private void Decide(long key, Village v)
        {
            decidedCells.Add(key);
            refusedSpots.Remove(key);
            for (int i = 0; i < 6; i++) groundAsks.Remove((key, i));
        }

        /// <summary>Whether villages may found themselves now, and at what cell size.</summary>
        private bool WorldgenReady(FFConfig.WorldgenConfig cfg, out int size)
        {
            size = Math.Max(128, cfg.CellBlocks);
            if (!cfg.Enabled || !worldgenCellsLoaded || saveUnreadable || unreadVillages.Count > 0) return false;
            // No culture loaded is a broken config, not a reason to refuse every spot for good.
            if (sapi.ModLoader.GetModSystem<CultureSystem>()?.FallbackCode == null) return false;
            if (savedCellBlocks == 0) savedCellBlocks = size;
            else if (savedCellBlocks != size)
            {
                // A new cell size would put every saved roll on a different grid and roll
                // the whole world again.
                if (!warnedCellSize)
                    sapi.Logger.Warning("[F&F] Worldgen.CellBlocks is {0} but this world was rolled at {1}. No village will found itself until it is set back.", size, savedCellBlocks);
                warnedCellSize = true;
                return false;
            }
            return true;
        }

        /// <summary>A player's approved view distance in blocks, with a sane floor and ceiling.</summary>
        private static int ViewOf(IServerPlayer sp)
        {
            int v = sp?.WorldData?.LastApprovedViewDistance ?? 0;
            return v <= 0 ? 256 : Math.Clamp(v, 64, 2048);
        }

        private bool ClaimLoaded(int minX, int minZ, int maxX, int maxZ)
        {
            for (int cx = minX >> 5; cx <= maxX >> 5; cx++)
                for (int cz = minZ >> 5; cz <= maxZ >> 5; cz++)
                    if (sapi.WorldManager.GetMapChunk(cx, cz) == null || sapi.World.BlockAccessor.GetChunk(cx, 0, cz) == null) return false;
            return true;
        }

        /// <summary>
        /// Asks the engine to load (or generate) the chunk columns under a spot's claim, one
        /// request in the world at a time, and tries the cell again when they are in.
        /// Loading an area blocks every player's chunk loading while it runs
        /// (ServerSystemSupplyChunks.loadChunkAreaBlocking), hence one at a time.
        ///
        /// The columns are not held loaded. Holding them means letting them go again, and
        /// the engine's UnloadChunkColumn disposes a chunk without saving it and despawns
        /// its entities (WorldAPI, decompiled): a village founded on held ground vanished
        /// the moment it was released. Unheld, the normal unloader saves them and ages them
        /// out. OnLoaded runs on the main thread right after the area is in, well inside the
        /// seconds a fresh column stays loaded. A spot whose ground has been asked for three
        /// times and still is not there to judge is refused, so one spot cannot keep the
        /// request for ever.
        /// </summary>
        private void AskForGround(long key, int attempt, int cx, int cz, int size, int minX, int minZ, int maxX, int maxZ)
        {
            double now = sapi.World.ElapsedMilliseconds / 1000.0;
            if (groundCell != long.MinValue)
            {
                if (now - groundAskedAt < 120) return;
                // Never came back: that counts against the spot it was for.
                GroundFailed(groundCell, groundAttempt, groundCx, groundCz);
            }
            if (decidedCells.Contains(key)) return;
            refusedSpots.TryGetValue(key, out int mask);
            if ((mask & (1 << attempt)) != 0) return;

            int seq = ++groundSeq;
            groundCell = key;
            groundAttempt = attempt;
            groundCx = cx; groundCz = cz;
            groundAskedAt = now;
            sapi.WorldManager.LoadChunkColumnPriority(minX >> 5, minZ >> 5, maxX >> 5, maxZ >> 5, new ChunkLoadOptions
            {
                OnLoaded = () =>
                {
                    if (seq != groundSeq) return;              // timed out and superseded
                    groundCell = long.MinValue;
                    var cfg = FFConfig.Current.Worldgen;
                    if (WorldgenReady(cfg, out int sz) && sz == size && !decidedCells.Contains(key)) TryCell(cx, cz, size, cfg, attempt);
                }
            });
        }

        /// <summary>A spot's ground was asked for and was not there to judge. Three times refuses it.</summary>
        private void GroundFailed(long key, int attempt, int cx, int cz)
        {
            groundCell = long.MinValue;
            if (attempt < 0 || decidedCells.Contains(key)) return;
            var k = (key, attempt);
            groundAsks.TryGetValue(k, out int failed);
            if (++failed < 3) { groundAsks[k] = failed; return; }
            groundAsks.Remove(k);
            FFLog.Verbose(FFLog.Cat.General, "Village roll for cell {0},{1}: spot {2} refused: its ground never came in to be judged.", cx, cz, attempt);
            Refuse(key, attempt);
        }

        /// <summary>A spot judged and refused, remembered so its ground is never asked for again.</summary>
        private void Refuse(long key, int attempt)
        {
            refusedSpots.TryGetValue(key, out int mask);
            refusedSpots[key] = mask | (1 << attempt);
        }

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
            return SurfaceBuilt(minX, minZ, maxX, maxZ);
        }

        /// <summary>
        /// Somebody's work on the surface with no block entity in it (a wall, a path, a
        /// fence): the top block in every other column of the claim and the one on it, read
        /// against what worldgen leaves there. Every other column, because a wall or a path
        /// worth leaving alone is wider than one gap.
        /// </summary>
        private string SurfaceBuilt(int minX, int minZ, int maxX, int maxZ)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var p = new BlockPos(0, 0, 0, 0);
            for (int x = minX; x <= maxX; x += 2)
                for (int z = minZ; z <= maxZ; z += 2)
                {
                    int top = ba.GetRainMapHeightAt(x, z);
                    for (int y = top; y <= top + 1; y++)
                    {
                        Block b = ba.GetBlock(p.Set(x, y, z));
                        if (b == null) return NotLoaded;
                        if (b.Id == 0 || IsNaturalSurface(b)) continue;
                        return "somebody's work at " + x + "," + y + "," + z + " (" + (b.Code?.Path ?? "?") + ")";
                    }
                }
            return null;
        }

        private static bool IsNaturalSurface(Block b)
        {
            string path = b.Code?.Path ?? "";
            if (path.Contains("-placed-")) return false;
            if (b.IsLiquid()) return true;
            string first = b.FirstCodePart();
            if (CompatLists.NaturalGround.Contains(first) || CompatLists.WildPlants.Contains(first)
                || CompatLists.NaturalSurface.Contains(first) || CompatLists.WorldgenBlockEntities.Contains(first)
                || CompatLists.LightCover.Contains(first)) return true;
            foreach (string pre in CompatLists.GrownTrunkPrefixes) if (path.StartsWith(pre)) return true;
            if (CompatLists.IsStrataRock(b)) return true;
            return false;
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

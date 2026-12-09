using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// E11, claim spawn suppression: the ground a village has settled does not spawn
    /// hostile creatures at night. Settled ground is inside a building it has put up (and a
    /// step round it), on or beside its streets, and the square. Everywhere else in the
    /// claim spawns as the game always would.
    ///
    /// The hook is the engine's own <c>OnTrySpawnEntity</c>, and the test is the one vanilla
    /// uses to keep its story structures clear: refuse a spawn whose runtime group is
    /// "hostile". Temporal storm spawns do not go through this event (the storm system
    /// spawns its own round each player), so a storm still brings drifters into the streets,
    /// which is what BUILD_ORDER wants: the storm is the garrison's test.
    ///
    /// Walls (E2a) are not built yet. When they are, the ground inside them joins this.
    /// </summary>
    public partial class VillageRegistry
    {
        private int mainThreadId = -1;

        /// <summary>Hostile spawns refused on each village's ground since the last day closed. In memory.</summary>
        private readonly Dictionary<long, int> spawnsRefused = new Dictionary<long, int>();

        private void HookSpawns()
        {
            mainThreadId = Environment.CurrentManagedThreadId;
            sapi.Event.OnTrySpawnEntity += OnTrySpawnEntity;
        }

        private bool OnTrySpawnEntity(IBlockAccessor ba, ref EntityProperties properties, Vec3d at, long herdId)
        {
            var cfg = FFConfig.Current.Spawns;
            if (!cfg.Enabled || at == null) return true;

            // Worldgen spawning calls this from its own thread, where the village lists can
            // change under us. It never spawns into a village that already stands anyway.
            if (Environment.CurrentManagedThreadId != mainThreadId) return true;

            if (properties?.Server?.SpawnConditions?.Runtime?.Group != "hostile") return true;

            int x = (int)Math.Floor(at.X), y = (int)Math.Floor(at.Y), z = (int)Math.Floor(at.Z);
            var pos = new BlockPos(x, y, z, 0);
            foreach (Village v in byId.Values)
            {
                if (!v.Contains(pos)) continue;
                if (!IsSettledGround(v, x, y, z, cfg)) continue;
                spawnsRefused.TryGetValue(v.Id, out int n);
                spawnsRefused[v.Id] = n + 1;
                return false;
            }
            return true;
        }

        private bool IsSettledGround(Village v, int x, int y, int z, FFConfig.SpawnConfig cfg)
        {
            int m = Math.Max(0, cfg.BuildingMargin);
            foreach (VillageBuildSite s in v.BuildSites)
            {
                if (s.State != EnumBuildState.Done && s.State != EnumBuildState.Building) continue;
                int w = Math.Max(1, s.SizeX), d = Math.Max(1, s.SizeZ), h = Math.Max(1, Buildings?.Get(s.PlanCode)?.SizeY ?? 8);
                if (x < s.X - m || x > s.X + w - 1 + m || z < s.Z - m || z > s.Z + d - 1 + m) continue;
                if (y < s.Y - 2 || y > s.Y + h + 1) continue;
                return true;
            }

            // Streets and the square are open ground, so only at the surface: a cave under
            // the square is not the square.
            // The ground, not the rain map: under a bridge or eaves the rain map's top is
            // the roof, and the street beneath would not count.
            int surface = Ground.SurfaceAt(sapi.World.BlockAccessor, new BlockPos(0, 0, 0, 0), x, z, 4);
            if (surface <= 1 || y < surface + 1 || y > surface + 3) return false;

            (int sx, int sz) = SquareOf(v);
            int sq = Math.Max(0, cfg.SquareReach);
            if (Math.Abs(x - sx) <= sq && Math.Abs(z - sz) <= sq) return true;

            int r = Math.Max(0, cfg.StreetReach);
            if (v.Streets == null || v.Streets.Count == 0) return false;
            HashSet<long> paved = PavedSet(v);
            for (int dx = -r; dx <= r; dx++)
            {
                for (int dz = -r; dz <= r; dz++)
                {
                    if (paved.Contains(PackColumn(x + dx, z + dz))) return true;
                }
            }
            return false;
        }

        /// <summary>For the village readout, and cleared when the day closes.</summary>
        public int SpawnsRefusedToday(Village v)
        {
            return v != null && spawnsRefused.TryGetValue(v.Id, out int n) ? n : 0;
        }

        private void CloseSpawnDay(Village v)
        {
            if (v == null) return;
            int n = SpawnsRefusedToday(v);
            if (n > 0) FFLog.VillageVerbose(v, FFLog.Cat.General, "{0} kept {1} hostile spawns off its streets and out of its houses.", v.Name, n);
            spawnsRefused.Remove(v.Id);
        }
    }
}

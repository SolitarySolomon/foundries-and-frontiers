using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Streets (BUILD_ORDER D3). Not a grid laid down in advance and not schematics: a
    /// route finder. When a building is finished, the village finds a way from its door
    /// to the nearest street it already has, or to the square if it has none, and queues
    /// those columns for paving. A builder with nothing to build walks out and paves them
    /// (AiTaskVillagerPaver), a few at a time, paid for from the stores at the game's own
    /// price for the block. So streets grow out of the doors that need them, and a village
    /// that has been there a while has a web of them where its people actually walk.
    ///
    /// Two blocks wide: each column of the route and the one to its right. Trampled earth
    /// (the game's own "settlement" map colour) to tier 2, stone path from tier 3.
    ///
    /// What a route will not cross, because paving would take it: a building or a site
    /// waiting to be built, a plot, water, a player's land claim, anything outside the
    /// claim, a step of more than one block. What a column will not be paved over: anything
    /// that is not natural ground, anything with a block entity, anything with something
    /// built standing on it. The ground belongs to the player outside the claim; inside it
    /// a street replaces only the top block of natural ground.
    /// </summary>
    public partial class VillageRegistry
    {
        /// <summary>The most columns a route search will look at. A failed search is the expensive one.</summary>
        private const int StreetSearchLimit = 6000;

        public static long PackColumn(int x, int z) => ((long)x << 32) | (uint)z;

        public static (int X, int Z) UnpackColumn(long c) => ((int)(c >> 32), (int)(uint)c);

        private static HashSet<long> PavedSet(Village v)
        {
            if (v.PavedCache == null)
            {
                v.PavedCache = new HashSet<long>(v.Streets ?? new List<long>());
            }
            return v.PavedCache;
        }

        public static bool IsStreet(Village v, int x, int z) => v != null && PavedSet(v).Contains(PackColumn(x, z));

        /// <summary>
        /// The day's street work: route every finished building that has no street yet.
        /// One route a day at most, so a village that has just loaded does not run a dozen
        /// searches in one tick.
        /// </summary>
        private void PlanStreets(Village v)
        {
            if (v == null || !FFConfig.Current.Streets.Enabled) return;
            if (v.StreetQueue.Count >= FFConfig.Current.Streets.MaxQueued) return;

            foreach (VillageBuildSite s in v.BuildSites)
            {
                if (s.State != EnumBuildState.Done || s.Streeted) continue;

                (int fx, int fz) = FrontOf(s);
                List<(int X, int Z)> route = RouteToStreet(v, fx, fz, out string why);

                // Marked done either way, so a building with no way to the square is not
                // searched for again every day. It is not retried later: a building left
                // without a street is still reached on foot, it just has no paved way.
                s.Streeted = true;
                if (route == null)
                {
                    FFLog.VillageVerbose(v, FFLog.Cat.Plan, "{0} found no street for its {1} at {2},{3}: {4}.",
                        v.Name, s.PlanCode, fx, fz, why);
                    return;
                }

                int queued = QueueRoute(v, route);

                // Still joined to the square (a re-check after a cut): nothing to lay, and
                // it does not use up the day's route.
                if (queued == 0) continue;
                FFLog.Village(v, FFLog.Cat.Plan, "{0} laid out a street from its {1} ({2} column(s) to pave).",
                    v.Name, s.PlanCode, queued);
                return;
            }
        }

        /// <summary>
        /// The column just outside a building's front, opposite its door if a door can be
        /// seen on the front row, otherwise the middle of the front. Schematics face north
        /// before turning, and a turn moves the front round clockwise.
        /// </summary>
        private (int X, int Z) FrontOf(VillageBuildSite s)
        {
            int w = Math.Max(1, s.SizeX), d = Math.Max(1, s.SizeZ);
            int rot = ((s.Rotation % 360) + 360) % 360;

            // A door anywhere in the footprint, the one nearest an edge: several blueprints
            // set the door back in a passage, and some face south rather than north. The
            // street starts just outside the edge nearest that door.
            var pos = new BlockPos(0, 0, 0, 0);
            int best = int.MaxValue, bx = -1, bz = -1;
            for (int x = s.X; x < s.X + w; x++)
            {
                for (int z = s.Z; z < s.Z + d; z++)
                {
                    for (int dy = 0; dy <= 2; dy++)
                    {
                        Block b = sapi.World.BlockAccessor.GetBlock(pos.Set(x, s.Y + dy, z));
                        string code = b?.Code?.Path;
                        if (code == null || !code.Contains("door") || code.Contains("trapdoor")) continue;
                        int edge = Math.Min(Math.Min(x - s.X, s.X + w - 1 - x), Math.Min(z - s.Z, s.Z + d - 1 - z));
                        if (edge < best) { best = edge; bx = x; bz = z; }
                        break;
                    }
                }
            }

            if (bx >= 0)
            {
                int west = bx - s.X, east = s.X + w - 1 - bx, north = bz - s.Z, south = s.Z + d - 1 - bz;
                int m = Math.Min(Math.Min(west, east), Math.Min(north, south));
                if (m == north) return (bx, s.Z - 1);
                if (m == south) return (bx, s.Z + d);
                if (m == west) return (s.X - 1, bz);
                return (s.X + w, bz);
            }

            // No door seen: the middle of the face the blueprint calls its front.
            switch (rot)
            {
                case 90: return (s.X + w, s.Z + d / 2);
                case 180: return (s.X + w / 2, s.Z + d);
                case 270: return (s.X - 1, s.Z + d / 2);
                default: return (s.X + w / 2, s.Z - 1);
            }
        }

        /// <summary>Where streets head for when there are none: the storehouse, else the centre.</summary>
        private (int X, int Z) SquareOf(Village v)
        {
            // In its own building, the street goes to that building's door, not into it.
            VillageBuildSite housed = v.HasStorehouse && v.StorehouseInSiteId != 0 ? SiteById(v, v.StorehouseInSiteId) : null;
            if (housed != null && housed.State == EnumBuildState.Done) return FrontOf(housed);
            return v.HasStorehouse ? (v.StorehouseX, v.StorehouseZ) : (v.CentreX, v.CentreZ);
        }

        /// <summary>
        /// The cheapest way from (x, z) to a paved column, or to within two blocks of the
        /// square. Four-connected, so a street has no diagonal steps a person cannot walk.
        /// Paved columns are cheap, which bends new streets onto old ones.
        /// </summary>
        private List<(int X, int Z)> RouteToStreet(Village v, int sx, int sz, out string why)
        {
            why = null;
            HashSet<long> paved = PavedSet(v);
            (int tx, int tz) = SquareOf(v);
            var groundCache = new Dictionary<long, int>();
            int squareReach = StorehouseReach + StorehouseClearance + 1;

            int GroundOrFail(int x, int z)
            {
                long k = PackColumn(x, z);
                if (groundCache.TryGetValue(k, out int y)) return y;
                y = StreetGround(v, x, z);
                groundCache[k] = y;
                return y;
            }

            if (GroundOrFail(sx, sz) == int.MinValue) { why = "the ground in front of the door will not take a street"; return null; }

            var open = new PriorityQueue<long, float>();
            var g = new Dictionary<long, float>();
            var from = new Dictionary<long, long>();
            long start = PackColumn(sx, sz);
            g[start] = 0;
            open.Enqueue(start, H(sx, sz));
            int expanded = 0;

            // The square is ground nothing may be paved on (the crate and the step round it,
            // or the cross kept for a missing crate), so the goal is any column beside it.
            bool BesideSquare(int x, int z)
            {
                if (Math.Max(Math.Abs(x - tx), Math.Abs(z - tz)) > squareReach + 1) return false;
                return CoversAFixture(v, x + 1, z, x + 1, z) || CoversAFixture(v, x - 1, z, x - 1, z)
                    || CoversAFixture(v, x, z + 1, x, z + 1) || CoversAFixture(v, x, z - 1, x, z - 1)
                    || Math.Abs(x - tx) + Math.Abs(z - tz) <= 1;
            }

            // A street only counts as arrived at if it reaches the square. A street cut by a
            // new building leaves a stub, and a route ending on it went nowhere.
            var connected = new HashSet<long>();
            var flood = new Queue<long>();
            foreach (long p in paved)
            {
                (int px, int pz) = UnpackColumn(p);
                if (BesideSquare(px, pz) && connected.Add(p)) flood.Enqueue(p);
            }
            while (flood.Count > 0)
            {
                (int px, int pz) = UnpackColumn(flood.Dequeue());
                foreach (long n in new[] { PackColumn(px + 1, pz), PackColumn(px - 1, pz), PackColumn(px, pz + 1), PackColumn(px, pz - 1) })
                {
                    if (paved.Contains(n) && connected.Add(n)) flood.Enqueue(n);
                }
            }

            // Its door already opens onto a street that reaches the square: nothing to lay.
            if (connected.Contains(start)) return new List<(int X, int Z)>();

            float H(int x, int z) => 0.3f * Math.Max(0, Math.Abs(x - tx) + Math.Abs(z - tz) - 2 * squareReach);

            int[] dx = { 1, -1, 0, 0 }, dz = { 0, 0, 1, -1 };
            while (open.Count > 0)
            {
                long cur = open.Dequeue();
                (int cx, int cz) = UnpackColumn(cur);
                float gc = g[cur];

                if ((connected.Contains(cur) && cur != start) || BesideSquare(cx, cz))
                {
                    var path = new List<(int, int)>();
                    long c = cur;
                    while (true)
                    {
                        path.Add(UnpackColumn(c));
                        if (!from.TryGetValue(c, out long p)) break;
                        c = p;
                    }
                    path.Reverse();
                    return path;
                }

                if (++expanded > StreetSearchLimit) { why = "no way found within " + StreetSearchLimit + " columns"; return null; }

                int cy = GroundOrFail(cx, cz);
                for (int i = 0; i < 4; i++)
                {
                    int nx = cx + dx[i], nz = cz + dz[i];
                    long n = PackColumn(nx, nz);
                    bool isPaved = paved.Contains(n);
                    int ny = GroundOrFail(nx, nz);
                    if (ny == int.MinValue && !isPaved) continue;
                    if (ny != int.MinValue && Math.Abs(ny - cy) > 1) continue;
                    float step = isPaved ? 0.3f : 1f + (ny != cy ? 2f : 0f);
                    float ng = gc + step;
                    if (g.TryGetValue(n, out float old) && old <= ng) continue;
                    g[n] = ng;
                    from[n] = cur;
                    open.Enqueue(n, ng + Math.Max(0f, H(nx, nz)));
                }
            }

            why = "every way is blocked";
            return null;
        }

        /// <summary>
        /// The ground y of a column a street may cross, or int.MinValue if it may not: out
        /// of the claim, unloaded, in a building or a site or a plot, under water, on a
        /// player's claim, or not natural ground (paved columns are tested by the caller).
        /// </summary>
        private int StreetGround(Village v, int x, int z)
        {
            int margin = FFConfig.Current.Plots.ClaimEdgeMarginBlocks;
            if (Math.Abs(x - v.CentreX) > v.ClaimRadius - margin || Math.Abs(z - v.CentreZ) > v.ClaimRadius - margin) return int.MinValue;

            var pos = new BlockPos(x, 0, z, 0);
            IBlockAccessor ba = sapi.World.BlockAccessor;
            if (ba.GetChunkAtBlockPos(pos.Set(x, Math.Max(1, v.CentreY), z)) == null) return int.MinValue;
            if (InsideABuilding(x, z)) return int.MinValue;
            if (OverlapsASiteOf(v, x, z, 1, 1, margin: 0, reserve: false)) return int.MinValue;
            // Every plot on the column, not the first: a given-up plot stays on the list and a
            // live one can be sited over it.
            foreach (VillagePlot p in v.Plots)
            {
                if (p.State == EnumPlotState.Abandoned) continue;
                if (x >= p.MinX && x <= p.MaxX && z >= p.MinZ && z <= p.MaxZ) return int.MinValue;
            }
            if (CoversAFixture(v, x, z, x, z)) return int.MinValue;
            if (!LandClaims.AreaAllows(v, x, z, x, z)) return int.MinValue;

            int y = GroundAt(x, z);
            if (y <= 1) return int.MinValue;
            pos.Set(x, y, z);
            if (!v.Contains(pos)) return int.MinValue;

            Block top = ba.GetBlock(pos);

            // Its own street goes on through. A path block it did not lay is somebody
            // else's path, and taking it over let a house be built across it.
            if (IsStreetBlock(top)) return IsStreet(v, x, z) ? y : int.MinValue;

            // Only plain ground. The natural ground list also holds lake ice, surface clay,
            // peat and ore, and a street over them paved a frozen pond or took a deposit.
            if (top?.Code == null || Array.IndexOf(StreetGrounds, top.FirstCodePart()) < 0) return int.MinValue;
            if (ba.GetBlockEntity(pos) != null) return int.MinValue;

            Block inside = ba.GetBlock(pos, BlockLayersAccess.Fluid);
            if (inside != null && inside.Id != 0 && inside.IsLiquid()) return int.MinValue;
            Block wet = ba.GetBlock(pos.Set(x, y + 1, z), BlockLayersAccess.Fluid);
            if (wet != null && wet.Id != 0 && wet.IsLiquid()) return int.MinValue;
            Block under = ba.GetBlock(pos.Set(x, y - 1, z), BlockLayersAccess.Fluid);
            if (under != null && under.Id != 0 && under.IsLiquid()) return int.MinValue;

            // A tree standing on it: paving would cut the bottom log and leave the rest in
            // the air, since felling lives on the axe, not the block.
            for (int dy = 1; dy <= 2; dy++)
            {
                if (MaterialRemap.IsGrownTrunk(ba.GetBlock(pos.Set(x, y + dy, z)))) return int.MinValue;
            }
            return y;
        }

        /// <summary>The first code parts of the only ground a street replaces.</summary>
        private static readonly string[] StreetGrounds = { "soil", "forestfloor", "gravel", "sand", "muddygravel" };

        private static bool IsStreetBlock(Block b)
        {
            string p = b?.Code?.Path;
            return p != null && (p == "packeddirt-trampledearth" || p.StartsWith("stonepathfullblock"));
        }

        /// <summary>Queues the route two wide, right of the direction of travel. Returns how many columns were new.</summary>
        private int QueueRoute(Village v, List<(int X, int Z)> route)
        {
            HashSet<long> paved = PavedSet(v);
            var queued = new HashSet<long>(v.StreetQueue);
            int added = 0;

            void Add(int x, int z)
            {
                long c = PackColumn(x, z);
                if (paved.Contains(c) || queued.Contains(c)) return;
                queued.Add(c);
                v.StreetQueue.Add(c);
                added++;
            }

            for (int i = 0; i < route.Count; i++)
            {
                (int x, int z) = route[i];
                Add(x, z);
                (int nx, int nz) = i + 1 < route.Count ? route[i + 1] : (i > 0 ? (2 * x - route[i - 1].X, 2 * z - route[i - 1].Z) : (x, z + 1));
                int ddx = nx - x, ddz = nz - z;
                // Right of travel: (dx, dz) turned a quarter clockwise, north being -z.
                int rx = -ddz, rz = ddx;
                if (rx != 0 || rz != 0) Add(x + rx, z + rz);
            }
            return added;
        }

        /// <summary>The queued column nearest (x, z) whose chunk is loaded, or null.</summary>
        public (int X, int Z)? NextStreetColumn(Village v, int x, int z)
        {
            if (v == null || v.StreetQueue.Count == 0) return null;
            long best = 0;
            long bestD = long.MaxValue;
            var pos = new BlockPos(0, Math.Max(1, v.CentreY), 0, 0);
            foreach (long c in v.StreetQueue)
            {
                (int cx, int cz) = UnpackColumn(c);
                long d = (long)(cx - x) * (cx - x) + (long)(cz - z) * (cz - z);
                if (d >= bestD) continue;
                if (sapi.World.BlockAccessor.GetChunkAtBlockPos(pos.Set(cx, pos.Y, cz)) == null) continue;
                best = c; bestD = d;
            }
            return bestD == long.MaxValue ? ((int, int)?)null : UnpackColumn(best);
        }

        /// <summary>
        /// Paves one queued column if it still may be, at the game's price for the block.
        /// Returns true only if a block was placed. A column that can never be paved now
        /// is dropped from the queue; one the village cannot afford stays.
        /// </summary>
        /// <summary>
        /// A new building site over the village's own streets takes them up: they stop being
        /// streets, so no later route ends at a wall and no house turns to face one.
        /// </summary>
        private void ForgetStreetsUnder(Village v, VillageBuildSite s)
        {
            if (v == null || s == null) return;
            int w = Math.Max(1, s.SizeX), d = Math.Max(1, s.SizeZ);
            bool changed = false;
            for (int x = s.X; x < s.X + w; x++)
            {
                for (int z = s.Z; z < s.Z + d; z++)
                {
                    long c = PackColumn(x, z);
                    if (v.Streets.Remove(c)) changed = true;
                    v.StreetQueue.Remove(c);
                }
            }
            if (changed)
            {
                v.PavedCache = null;
                // Whatever was reached through that street may be cut off now: every
                // standing building is routed again, one a day, and a route from one still
                // joined to the square is a step long.
                foreach (VillageBuildSite other in v.BuildSites)
                {
                    if (other.State == EnumBuildState.Done) other.Streeted = false;
                }
            }
        }

        /// <summary>The other half of <see cref="ForgetStreetsUnder"/>, for a site given up with nothing built.</summary>
        private void RestoreStreetsUnder(Village v, VillageBuildSite s)
        {
            if (v == null || s == null) return;
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var pos = new BlockPos(0, 0, 0, 0);
            for (int x = s.X; x < s.X + Math.Max(1, s.SizeX); x++)
            {
                for (int z = s.Z; z < s.Z + Math.Max(1, s.SizeZ); z++)
                {
                    int y = GroundAt(x, z);
                    if (y <= 1) continue;
                    if (IsStreetBlock(ba.GetBlock(pos.Set(x, y, z))) && !IsStreet(v, x, z)) MarkPaved(v, PackColumn(x, z));
                }
            }
        }

        /// <summary>
        /// A queued column the paver could not get to. Three misses and it is dropped from
        /// the queue: the paver picks the nearest column, so one it cannot reach would
        /// otherwise be chosen again after every stand-down.
        /// </summary>
        public void NoteUnreachableStreet(Village v, int x, int z)
        {
            if (v == null) return;
            long c = PackColumn(x, z);
            var key = (v.Id, c);
            paveMisses.TryGetValue(key, out int n);
            if (++n >= 3)
            {
                paveMisses.Remove(key);
                v.StreetQueue.Remove(c);
                FFLog.VillageVerbose(v, FFLog.Cat.Build, "{0} dropped the street column at {1},{2}: nobody can get to it.", v.Name, x, z);
            }
            else paveMisses[key] = n;
        }

        private readonly Dictionary<(long, long), int> paveMisses = new Dictionary<(long, long), int>();

        /// <summary>The start of every TryPave reason that means the column was dropped, not that paving is stuck.</summary>
        public const string PaveDropped = "dropped: ";

        public bool TryPave(Village v, int x, int z, out string why)
        {
            why = null;
            long c = PackColumn(x, z);
            int i = v.StreetQueue.IndexOf(c);
            if (i < 0) { why = PaveDropped + "not queued"; return false; }

            int y = StreetGround(v, x, z);
            if (y == int.MinValue) { v.StreetQueue.RemoveAt(i); why = PaveDropped + "the ground no longer takes a street"; return false; }

            IBlockAccessor ba = sapi.World.BlockAccessor;
            var pos = new BlockPos(x, y, z, 0);
            Block top = ba.GetBlock(pos);
            if (IsStreetBlock(top))
            {
                v.StreetQueue.RemoveAt(i);
                MarkPaved(v, c);
                why = PaveDropped + "already paved";
                return false;
            }
            if (ba.GetBlockEntity(pos) != null) { v.StreetQueue.RemoveAt(i); why = PaveDropped + "something stored there"; return false; }

            // What stands on it has to go first, and only if it is growth.
            var up = new BlockPos(x, y + 1, z, 0);
            Block above = ba.GetBlock(up);
            if (above != null && above.Id != 0 && (!IsGrowth(up, above) || MaterialRemap.IsGrownTrunk(above)))
            {
                v.StreetQueue.RemoveAt(i);
                why = PaveDropped + "something built or a tree stands on it";
                return false;
            }

            Block street = StreetBlockFor(v);
            if (street == null) { why = "no street block is loaded"; return false; }
            if (Buildings == null || !Buildings.PriceOf(street, out EnumVillageResource pool, out float cost)) { why = "the street block has no price"; return false; }
            if (cost > 0 && !Spend(v, pool, cost))
            {
                why = "short of " + pool.ToString().ToLowerInvariant();
                return false;
            }

            if (above != null && above.Id != 0) ba.BreakBlock(up, null, 0f);
            ba.SetBlock(street.Id, pos);
            ba.MarkBlockDirty(pos);
            v.StreetQueue.RemoveAt(i);
            MarkPaved(v, c);
            return true;
        }

        private void MarkPaved(Village v, long c)
        {
            if (PavedSet(v).Add(c)) v.Streets.Add(c);
        }

        private Block StreetBlockFor(Village v)
        {
            string code = v.Tier >= 3 ? "stonepathfullblock" : "packeddirt-trampledearth";
            return sapi.World.GetBlock(new AssetLocation("game", code));
        }

        /// <summary>
        /// Which way a building at (x, z) faces once there are streets: toward the nearest
        /// paved column within reach, by the dominant axis. Null when none is near, and
        /// the caller faces the square instead.
        /// </summary>
        private int? FacingStreet(Village v, int x, int z)
        {
            HashSet<long> paved = PavedSet(v);
            if (paved.Count == 0) return null;
            int reach = FFConfig.Current.Streets.FaceStreetWithin;
            long bestD = long.MaxValue;
            int bx = 0, bz = 0;
            foreach (long c in paved)
            {
                (int cx, int cz) = UnpackColumn(c);
                long d = (long)(cx - x) * (cx - x) + (long)(cz - z) * (cz - z);
                if (d < bestD) { bestD = d; bx = cx; bz = cz; }
            }
            if (bestD > (long)reach * reach) return null;
            int ddx = bx - x, ddz = bz - z;
            if (ddx == 0 && ddz == 0) return null;
            if (Math.Abs(ddz) >= Math.Abs(ddx)) return ddz < 0 ? 0 : 180;
            return ddx > 0 ? 90 : 270;
        }

        public string DescribeStreets(Village v)
        {
            return PavedSet(v).Count + " column(s) paved, " + v.StreetQueue.Count + " waiting"
                   + (v.StreetQueue.Count > 0 ? " (a builder with nothing to build paves them)" : "");
        }
    }
}

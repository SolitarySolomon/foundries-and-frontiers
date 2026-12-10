using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FoundriesFrontiers
{
    /// <summary>
    /// One route between two villages that caravans have worn (E19). Samples run one a block
    /// from village A (the lower id) to village B along the straight line between centres.
    /// A sample's floor and sideways shift are fixed once worked out, so a stretch worked on
    /// one visit joins the stretch worked on the next.
    /// </summary>
    public class CaravanRoute
    {
        [JsonProperty] public long AId, BId;
        [JsonProperty] public int AX, AZ, BX, BZ;

        /// <summary>0 nothing, 1 a dirt path, 2 a stone road.</summary>
        [JsonProperty] public int Level;

        /// <summary>
        /// The road floor at each sample, unrounded. Kept as worked out rather than as the
        /// block Y: rounded values fed back into the next sample's climb allowance could
        /// never climb (70 + 0.25 rounds back to 70), so the road only ever went down.
        /// </summary>
        [JsonProperty] public Dictionary<int, double> FloorF = new Dictionary<int, double>();

        /// <summary>The sideways shift chosen at each sample to get round something, once fixed.</summary>
        [JsonProperty] public Dictionary<int, int> Shift = new Dictionary<int, int>();

        /// <summary>The level each sample has been worn to; -1 refused for good.</summary>
        [JsonProperty] public Dictionary<int, int> Worn = new Dictionary<int, int>();

        [JsonIgnore] public int Cursor;

        [JsonIgnore]
        public int Samples
        {
            get
            {
                double dx = BX - AX, dz = BZ - AZ;
                return (int)Math.Ceiling(Math.Sqrt(dx * dx + dz * dz));
            }
        }

        /// <summary>Lanes: two, three on a diagonal, where two cells would meet only at a corner.</summary>
        [JsonIgnore]
        public int Lanes
        {
            get
            {
                double dx = Math.Abs(BX - AX), dz = Math.Abs(BZ - AZ);
                double len = Math.Max(1e-6, Math.Sqrt(dx * dx + dz * dz));
                return Math.Min(dx, dz) / len > 0.2 ? 3 : 2;
            }
        }

        public void At(int i, out double x, out double z)
        {
            int n = Math.Max(1, Samples);
            double t = Math.Clamp(i / (double)n, 0, 1);
            x = AX + (BX - AX) * t + 0.5;
            z = AZ + (BZ - AZ) * t + 0.5;
        }

        /// <summary>The unit vector to the right of travel from A to B.</summary>
        public void Side(out double sx, out double sz)
        {
            double dx = BX - AX, dz = BZ - AZ;
            double len = Math.Max(1e-6, Math.Sqrt(dx * dx + dz * dz));
            sx = -dz / len;
            sz = dx / len;
        }

        public bool FloorOf(int i, out int y)
        {
            y = 0;
            if (!FloorF.TryGetValue(i, out double f)) return false;
            y = (int)Math.Floor(f);
            return true;
        }
    }

    /// <summary>
    /// Worn routes (E19, Corey, December 2026). A route travelled more than TripsForPath
    /// times wears a dirt path, more than TripsForRoad a stone road. Worked only where the
    /// ground is loaded, a few columns at a time, so nothing is loaded for it.
    ///
    /// **Through a hill, not over it.** The floor follows the ground but may climb no more
    /// than one block in four, from either side; where the ground stands higher the road cuts
    /// down: an open cutting up to three blocks deep, a tunnel three high beyond that. It
    /// never fills: a valley is walked down into. Corey chose this knowing it removes rock
    /// outside any village's plot, against the ground rule for everything else; it is a
    /// config switch (Caravans.RoadsForm).
    ///
    /// **Only natural ground is cut.** Strata rock and the game's own soil, sand and gravel,
    /// judged by block code, plus wild growth. Never ore, never anything built, never a block
    /// entity, never inside a village's claim or a player's land claim, never beside water,
    /// never under a roof of falling sand or gravel. A sample that cannot be laid is shifted
    /// sideways one block at a time from the last, up to six; past that it is a gap. Every
    /// column is checked again each time it is laid, so an upgrade to stone never takes
    /// something built on the path since.
    /// </summary>
    public partial class VillageRegistry
    {
        private const string RoadSaveKey = "foundriesfrontiers:roads";
        private const int RoadWindow = 48;          // samples either side a floor is worked out over
        private const double RoadClimb = 0.25;      // blocks of rise per block along
        private const int OpenCutDepth = 3;
        private const int TunnelHeight = 3;
        private const int MaxShift = 6;
        private const int RoadColumnsPerTick = 16;
        private const int RoadTriesPerTick = 48;

        /// <summary>
        /// The deepest a road cuts below the ground. A window of RoadWindow samples can see
        /// RoadWindow x RoadClimb of rise, so nothing deeper could be planned consistently:
        /// two samples worked out apart could disagree by more and leave a wall between them.
        /// </summary>
        private const int MaxCut = 12;

        /// <summary>Road-safe growth and clutter by first code part, besides the wild plant list.</summary>
        private static readonly HashSet<string> RoadClutter = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "leaves", "leavesbranchy", "leavesnarrow", "loosestones", "looseflints", "looseboulders",
            "loosestick", "snowlayer", "frostedtallgrass"
        };

        private readonly Dictionary<string, CaravanRoute> routes = new Dictionary<string, CaravanRoute>();

        /// <summary>
        /// Every column a route has worn, by PackColumn. A path block is the road's only if its
        /// column is in here: a player's own stone path matches the same block code, and
        /// treating it as road cut it away or wore it down to dirt.
        /// </summary>
        private readonly HashSet<long> wornColumns = new HashSet<long>();

        private bool IsOurRoad(Block b, int x, int z) => IsStreetBlock(b) && wornColumns.Contains(PackColumn(x, z));

        private void RebuildWornColumns()
        {
            wornColumns.Clear();
            foreach (CaravanRoute r in routes.Values)
            {
                r.Side(out double sx, out double sz);
                int lanes = r.Lanes;
                foreach (var kv in r.Worn)
                {
                    if (kv.Value <= 0 || !r.Shift.TryGetValue(kv.Key, out int shift)) continue;
                    r.At(kv.Key, out double x, out double z);
                    for (int lane = 0; lane < lanes; lane++)
                        wornColumns.Add(PackColumn((int)Math.Floor(x + sx * (shift + lane)), (int)Math.Floor(z + sz * (shift + lane))));
                }
            }
        }

        private void StartRoads(ICoreServerAPI api)
        {
            api.Event.SaveGameLoaded += LoadRoads;
            api.Event.GameWorldSave += SaveRoads;
            api.Event.RegisterGameTickListener(OnRoadTick, 10000);
        }

        private void LoadRoads()
        {
            routes.Clear();
            wornColumns.Clear();
            try
            {
                byte[] raw = sapi.WorldManager.SaveGame.GetData(RoadSaveKey);
                if (raw == null) return;
                var list = JsonConvert.DeserializeObject<List<CaravanRoute>>(Encoding.UTF8.GetString(raw));
                if (list == null) return;
                foreach (CaravanRoute r in list)
                {
                    if (r == null) continue;
                    r.FloorF ??= new Dictionary<int, double>();
                    r.Shift ??= new Dictionary<int, int>();
                    r.Worn ??= new Dictionary<int, int>();
                    routes[Caravan.RouteKey(r.AId, r.BId)] = r;
                }
                RebuildWornColumns();
            }
            catch (Exception e)
            {
                FFLog.Warn(FFLog.Cat.Trade, "Worn routes did not read from the save: {0}", e.Message);
            }
        }

        private void SaveRoads()
        {
            try
            {
                sapi.WorldManager.SaveGame.StoreData(RoadSaveKey,
                    Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new List<CaravanRoute>(routes.Values))));
            }
            catch (Exception e)
            {
                sapi.Logger.Error("[F&F] Worn routes could not be saved: {0}", e);
            }
        }

        /// <summary>After a caravan comes home: wear the route if it has been walked enough.</summary>
        private void NoteTrip(long a, long b, int trips)
        {
            var cfg = CaravanCfg;
            if (!cfg.RoadsForm) return;
            int level = trips > cfg.TripsForRoad ? 2 : trips > cfg.TripsForPath ? 1 : 0;
            if (level == 0) return;
            Village va = Get(Math.Min(a, b)), vb = Get(Math.Max(a, b));
            if (va == null || vb == null) return;
            string key = Caravan.RouteKey(a, b);
            if (!routes.TryGetValue(key, out CaravanRoute r))
            {
                r = new CaravanRoute { AId = va.Id, BId = vb.Id, AX = va.CentreX, AZ = va.CentreZ, BX = vb.CentreX, BZ = vb.CentreZ };
                routes[key] = r;
            }
            if (level > r.Level)
            {
                r.Level = level;
                FFLog.Info(FFLog.Cat.Trade, "The route between {0} and {1} has been walked {2} times and is wearing into a {3}.",
                    va.Name, vb.Name, trips, level == 2 ? "road" : "path");
            }
        }

        private void OnRoadTick(float dt)
        {
            if (routes.Count == 0 || !CaravanCfg.RoadsForm || !villagesTrusted) return;
            foreach (var kv in new List<KeyValuePair<string, CaravanRoute>>(routes))
            {
                CaravanRoute r = kv.Value;
                // A route outlives neither end: worn on, it would cut through the ruins.
                if (Get(r.AId) == null || Get(r.BId) == null) { routes.Remove(kv.Key); continue; }
                if (r.Level <= 0) continue;
                try { WorkRoute(r); }
                catch (Exception e) { sapi.Logger.Error("[F&F] Wearing a route failed: {0}", e); }
            }
        }

        /// <summary>Wears a few loaded samples of a route that are behind its level.</summary>
        private void WorkRoute(CaravanRoute r)
        {
            int n = r.Samples;
            if (n <= 0) return;
            int done = 0, tries = 0;
            for (int step = 0; step <= n && done < RoadColumnsPerTick && tries < RoadTriesPerTick; step++)
            {
                int i = r.Cursor;
                r.Cursor = (r.Cursor + 1) % (n + 1);
                if (r.Worn.TryGetValue(i, out int was) && (was < 0 || was >= r.Level)) continue;
                r.At(i, out double x, out double z);
                if (!IsLoadedAt((int)Math.Floor(x), (int)Math.Floor(z))) continue;
                tries++;
                if (WearSample(r, i)) done++;
            }
        }

        private enum Wear { No = -1, NotYet = 0, Yes = 1 }

        private bool WearSample(CaravanRoute r, int i)
        {
            Wear f = FloorAt(r, i);
            if (f == Wear.No) { r.Worn[i] = -1; return false; }
            if (f == Wear.NotYet || !r.FloorOf(i, out int floor)) return false;

            Wear s = ShiftAt(r, i, floor, out int shift);
            if (s == Wear.No) { r.Worn[i] = -1; return false; }
            if (s == Wear.NotYet) return false;

            Block surface = sapi.World.GetBlock(new AssetLocation("game", r.Level >= 2 ? "stonepathfullblock" : "packeddirt-trampledearth"));
            if (surface == null) return false;

            r.At(i, out double x, out double z);
            r.Side(out double sx, out double sz);
            int lanes = r.Lanes;

            // Checked again every time, the shift included: something may have been built on
            // the path since it was worn, and an upgrade must not take it.
            for (int lane = 0; lane < lanes; lane++)
            {
                Wear w = MayWear((int)Math.Floor(x + sx * (shift + lane)), (int)Math.Floor(z + sz * (shift + lane)), floor);
                if (w == Wear.NotYet) return false;
                if (w == Wear.No) { r.Shift.Remove(i); return false; }
            }

            // A stone road is paid for, out of what an end has to spare, never what it needs.
            // A worn path is wear, and free.
            if (r.Level >= 2)
            {
                if (Buildings == null || !Buildings.PriceOf(surface, out EnumVillageResource pool, out float cost)) return false;
                cost *= lanes;
                Village a = Get(r.AId), b = Get(r.BId);
                bool paid = cost <= 0
                    || (a != null && Surplus(a, pool) >= cost && a.Ledger.Withdraw(pool, cost))
                    || (b != null && Surplus(b, pool) >= cost && b.Ledger.Withdraw(pool, cost));
                if (!paid) return false;
                if (a != null) RefreshStorehouse(a);
                if (b != null) RefreshStorehouse(b);
            }

            for (int lane = 0; lane < lanes; lane++)
                LayColumn((int)Math.Floor(x + sx * (shift + lane)), (int)Math.Floor(z + sz * (shift + lane)), floor, surface);
            r.Worn[i] = r.Level;
            return true;
        }

        private int CutTop(int floor, int ground)
            => ground - floor > OpenCutDepth ? floor + TunnelHeight : Math.Max(ground + 1, floor + 2);

        private void LayColumn(int x, int z, int floor, Block surface)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var pos = new BlockPos(x, floor, z, 0);
            int top = CutTop(floor, GroundAt(x, z));
            for (int y = floor + 1; y <= top; y++)
            {
                pos.Set(x, y, z);
                Block b = ba.GetBlock(pos);
                if (b == null || b.Id == 0) continue;
                ba.SetBlock(0, pos);
            }
            pos.Set(x, floor, z);
            Block under = ba.GetBlock(pos);
            // Never wear a stone road back down to dirt (a crossing path).
            bool keepStone = under?.Code?.Path?.StartsWith("stonepathfullblock") == true && surface.Code?.Path?.StartsWith("stonepathfullblock") != true;
            if (!keepStone && (under == null || under.Id != surface.Id)) ba.SetBlock(surface.Id, pos);
            wornColumns.Add(PackColumn(x, z));
            for (int y = floor; y <= top; y++) ba.MarkBlockDirty(pos.Set(x, y, z));
        }

        /// <summary>
        /// The ground height for the floor sum: the water surface over a lake or river, so the
        /// floor beside water is never pulled below it. NaN when it cannot be read.
        /// </summary>
        private double ProfileGround(int x, int z)
        {
            int y = GroundAt(x, z);
            if (y <= 1) return double.NaN;
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var pos = new BlockPos(x, y + 1, z, 0);
            int top = y;
            for (int k = 1; k <= 64; k++)
            {
                Block f = ba.GetBlock(pos.Set(x, y + k, z), BlockLayersAccess.Fluid);
                if (f == null || f.Id == 0 || !f.IsLiquid()) break;
                top = y + k;
            }
            return top;
        }

        /// <summary>
        /// The floor at a sample: the ground, held to one block of rise in four from either
        /// side over a window around it, so a hill is cut through rather than climbed. Needs
        /// both ends of the window loaded.
        /// </summary>
        private Wear FloorAt(CaravanRoute r, int i)
        {
            if (r.FloorF.ContainsKey(i)) return Wear.Yes;
            int n = r.Samples;
            int lo = Math.Max(0, i - RoadWindow), hi = Math.Min(n, i + RoadWindow);
            r.At(lo, out double lx, out double lz);
            r.At(hi, out double hx, out double hz);
            if (!IsLoadedAt((int)Math.Floor(lx), (int)Math.Floor(lz)) || !IsLoadedAt((int)Math.Floor(hx), (int)Math.Floor(hz))) return Wear.NotYet;

            var g = new double[hi - lo + 1];
            for (int k = lo; k <= hi; k++)
            {
                if (r.FloorF.TryGetValue(k, out double f)) { g[k - lo] = f; continue; }
                r.At(k, out double x, out double z);
                int ix = (int)Math.Floor(x), iz = (int)Math.Floor(z);
                if (!IsLoadedAt(ix, iz)) return Wear.NotYet;
                double y = ProfileGround(ix, iz);
                if (double.IsNaN(y))
                {
                    if (k == i) return Wear.No;   // ground that cannot be found: no road here
                    y = double.MaxValue;          // unknown: no constraint from it
                }
                g[k - lo] = y;
            }
            var p = (double[])g.Clone();
            for (int k = 1; k < p.Length; k++) p[k] = Math.Min(p[k], p[k - 1] + RoadClimb);
            for (int k = p.Length - 2; k >= 0; k--) p[k] = Math.Min(p[k], p[k + 1] + RoadClimb);
            double floor = p[i - lo];
            if (floor >= double.MaxValue / 2) return Wear.NotYet;
            if (g[i - lo] - floor > MaxCut) return Wear.No;

            // Held up to the climb from every fixed floor in the window: worked out after its
            // neighbours from a different window, it could otherwise come out lower and leave a
            // wall behind it. Above the ground that would be a fill, so then no road here.
            for (int k = lo; k <= hi; k++)
                if (k != i && r.FloorF.TryGetValue(k, out double nf))
                    floor = Math.Max(floor, nf - RoadClimb * Math.Abs(i - k));
            if (floor > g[i - lo]) return Wear.No;
            // And never a ledge of two blocks to the next sample.
            foreach (int k in new[] { i - 1, i + 1 })
                if (r.FloorF.TryGetValue(k, out double nf) && Math.Abs(Math.Floor(nf) - Math.Floor(floor)) > 1) return Wear.No;

            r.FloorF[i] = floor;
            return Wear.Yes;
        }

        /// <summary>
        /// The sideways shift that gets this sample's lanes round anything they may not touch:
        /// within one of the last sample's, so the road never jumps sideways and leaves two
        /// cuttings that do not meet.
        /// </summary>
        private Wear ShiftAt(CaravanRoute r, int i, int floor, out int shift)
        {
            if (r.Shift.TryGetValue(i, out shift)) return Wear.Yes;
            bool hasL = r.Shift.TryGetValue(i - 1, out int left), hasR = r.Shift.TryGetValue(i + 1, out int right);
            bool havePrev = hasL || hasR;
            int prev = hasL ? left : right;
            r.At(i, out double x, out double z);
            r.Side(out double sx, out double sz);
            int lanes = r.Lanes;
            int lo = -MaxShift, hi = MaxShift - (lanes - 1);
            bool waiting = false;
            int[] order = havePrev ? new[] { prev, prev - 1, prev + 1 } : Spiral(lo, hi);
            foreach (int s in order)
            {
                if (s < lo || s > hi) continue;
                if ((hasL && Math.Abs(s - left) > 1) || (hasR && Math.Abs(s - right) > 1)) continue;
                Wear ok = Wear.Yes;
                for (int lane = 0; lane < lanes && ok == Wear.Yes; lane++)
                    ok = MayWear((int)Math.Floor(x + sx * (s + lane)), (int)Math.Floor(z + sz * (s + lane)), floor);
                if (ok == Wear.NotYet) { waiting = true; continue; }
                if (ok == Wear.No) continue;
                shift = s;
                r.Shift[i] = s;
                return Wear.Yes;
            }
            return waiting ? Wear.NotYet : Wear.No;
        }

        private static int[] Spiral(int lo, int hi)
        {
            var list = new List<int>();
            for (int d = 0; d <= Math.Max(-lo, hi); d++)
            {
                if (d >= lo && d <= hi) list.Add(d);
                if (d != 0 && -d >= lo && -d <= hi) list.Add(-d);
            }
            return list.ToArray();
        }

        /// <summary>
        /// Whether a block is ground a road may cut: strata rock, or the game's own natural
        /// soil, sand and gravel, by block code (IsFaceRock and IsOverburden, which refuse
        /// cobble, brick, polished rock, cob, packed dirt and ore), or wild growth.
        /// </summary>
        private static bool RoadMayCut(Block b)
        {
            if (b == null || b.Id == 0) return true;
            string first = b.FirstCodePart() ?? "";
            string path = b.Code?.Path ?? "";
            // Tall grass carries a transient block entity (it can be eaten); nothing else may.
            if (b.EntityClass != null && !string.Equals(first, "tallgrass", StringComparison.OrdinalIgnoreCase)) return false;
            if (CompatLists.IsFaceRock(b) || CompatLists.IsOverburden(b)) return true;
            if (MaterialRemap.IsGrownTrunk(b)) return false;
            // Growth by code, not by material: hay, pumpkins, thatch and hedges are Plant too.
            if (first.StartsWith("leaves", StringComparison.OrdinalIgnoreCase))
                return path.Contains("-grown") && !path.Contains("-placed");
            if (RoadClutter.Contains(first)) return true;
            return CompatLists.WildPlants != null && CompatLists.WildPlants.Contains(first);
        }

        private bool Falls(Block b) => b != null && b.Id != 0 && b.HasBehavior("UnstableFalling", sapi.ClassRegistry);

        /// <summary>
        /// Whether one column may become road at this floor: loaded, outside every village
        /// claim and every player claim, no water in it or beside it, nothing but natural
        /// ground or growth to cut, and in a tunnel a roof that will not fall.
        /// </summary>
        private Wear MayWear(int x, int z, int floor)
        {
            for (int d = 0; d < 5; d++)
            {
                int nx = x + (d == 1 ? 1 : d == 2 ? -1 : 0), nz = z + (d == 3 ? 1 : d == 4 ? -1 : 0);
                if (!IsLoadedAt(nx, nz)) return Wear.NotYet;
            }
            foreach (Village v in byId.Values)
                if (Math.Abs(x - v.CentreX) <= v.ClaimRadius && Math.Abs(z - v.CentreZ) <= v.ClaimRadius) return Wear.No;
            if (!LandClaims.AreaAllows(null, x, z, x, z)) return Wear.No;

            IBlockAccessor ba = sapi.World.BlockAccessor;
            int ground = GroundAt(x, z);
            var pos = new BlockPos(x, floor, z, 0);
            // One step above a neighbouring sample's road that shares this column is allowed:
            // the step is laid on it. Anything else above the ground is a fill, and refused.
            // One step up onto a neighbouring sample's road that shares this column: our road
            // below, open air at the floor. Works in a tunnel too, where the ground read is the
            // hill above. Anything else above the ground is a fill, and refused.
            Block atFloor = ba.GetBlock(pos.Set(x, floor, z));
            bool stepOnRoad = (atFloor == null || atFloor.Id == 0) && IsOurRoad(ba.GetBlock(pos.Set(x, floor - 1, z)), x, z);
            if (ground <= 1 || (floor > ground && !stepOnRoad)) return Wear.No;
            int top = CutTop(floor, Math.Max(ground, floor));

            // Water in the column or beside the cut: it would run in.
            for (int d = 0; d < 5; d++)
            {
                int nx = x + (d == 1 ? 1 : d == 2 ? -1 : 0), nz = z + (d == 3 ? 1 : d == 4 ? -1 : 0);
                for (int y = floor - 1; y <= top + 1; y++)
                {
                    Block fl = ba.GetBlock(pos.Set(nx, y, nz), BlockLayersAccess.Fluid);
                    if (fl != null && fl.Id != 0 && fl.IsLiquid()) return Wear.No;
                }
            }

            for (int y = floor - 1; y <= top; y++)
            {
                pos.Set(x, y, z);
                if (ba.GetBlockEntity(pos) != null) return Wear.No;
                if (y < floor) continue;
                Block b = ba.GetBlock(pos);
                if (y == floor)
                {
                    if (IsOurRoad(b, x, z) || (stepOnRoad && (b == null || b.Id == 0))) continue;
                    if (b == null || b.Id == 0 || !RoadMayCut(b)) return Wear.No;
                    if (!Ground.IsTerrain(b) && b.BlockMaterial != EnumBlockMaterial.Snow) return Wear.No;
                    continue;
                }
                // A neighbouring sample's road where this one cuts lower is cut away too.
                if (IsOurRoad(b, x, z)) continue;
                if (!RoadMayCut(b)) return Wear.No;
            }

            // Sand and gravel fall, straight and sideways: none over the cut, and none in the
            // walls beside it, or it comes in at the first block update.
            if (Falls(ba.GetBlock(pos.Set(x, top + 1, z)))) return Wear.No;
            for (int d = 1; d < 5; d++)
            {
                int nx = x + (d == 1 ? 1 : d == 2 ? -1 : 0), nz = z + (d == 3 ? 1 : d == 4 ? -1 : 0);
                for (int y = floor + 1; y <= top + 1; y++)
                    if (Falls(ba.GetBlock(pos.Set(nx, y, nz)))) return Wear.No;
            }
            return Wear.Yes;
        }

        /// <summary>
        /// Where a walker on this route should aim near a point: the worn floor, if every sample
        /// from the walker's own to that one is worn, which matters in a tunnel, where the top of
        /// the hill is not the road. Null otherwise, and the caller walks the surface.
        /// </summary>
        public BlockPos RoadFootAt(long homeId, long partnerId, bool fromHome, double walkerAlong, double along, double walkerY)
        {
            if (!routes.TryGetValue(Caravan.RouteKey(homeId, partnerId), out CaravanRoute r)) return null;
            int n = r.Samples;
            bool homeIsA = homeId == r.AId;
            int ToSample(double a) => Math.Clamp((int)Math.Round((homeIsA == fromHome) ? a : n - a), 0, n);
            int from = ToSample(walkerAlong), to = ToSample(along);
            int stepDir = to >= from ? 1 : -1;
            for (int k = from; ; k += stepDir)
            {
                if (!r.Worn.TryGetValue(k, out int w) || w <= 0) return null;
                if (k == to) break;
            }
            if (!r.FloorOf(to, out int floor) || !r.Shift.TryGetValue(to, out int shift)) return null;
            // Only for a walker on the road: one on the hill above a tunnel cannot reach its floor.
            if (!r.FloorOf(from, out int here) || Math.Abs(walkerY - (here + 1)) > 3) return null;
            r.At(to, out double x, out double z);
            r.Side(out double sx, out double sz);
            return new BlockPos((int)Math.Floor(x + sx * shift), floor + 1, (int)Math.Floor(z + sz * shift), 0);
        }

        public string DescribeRoutes()
        {
            if (routes.Count == 0) return "No route has been walked enough to wear.";
            var lines = new List<string>();
            foreach (CaravanRoute r in routes.Values)
            {
                int worn = 0, refused = 0;
                foreach (int w in r.Worn.Values) { if (w < 0) refused++; else if (w >= r.Level) worn++; }
                lines.Add(string.Format("{0} - {1}: {2}, {3} of {4} blocks worn, {5} refused (built on, claimed, water, ore or loose ground)",
                    Get(r.AId)?.Name ?? "?", Get(r.BId)?.Name ?? "?", r.Level >= 2 ? "road" : "path", worn, r.Samples + 1, refused));
            }
            return string.Join(Environment.NewLine, lines);
        }
    }
}

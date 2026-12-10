using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Caravans between villages (BUILD_ORDER E19).
    ///
    /// **Walk when seen.** A caravan is real villagers wherever a player is near and the
    /// ground is loaded. Out of everyone's range its people are taken out of the world as
    /// saved entities (the same bytes the game writes into a chunk) and the record moves
    /// along the route on a clock at the pace the caravan measured while it was watched.
    /// When the record comes near a player again they are put back from those bytes, new
    /// entity ids and all, and the village's roster follows the new ids. Loading a route
    /// to keep them walking would stall chunk loading for everyone.
    ///
    /// A copy left behind in a chunk (the server stopped while they walked, or a chunk
    /// unloaded under one of them) is a ghost: its id is not the member's current one, and
    /// it is removed the moment it loads, without touching the roster.
    ///
    /// **The deal.** The buyer sends the caravan, carrying the payment out and the goods
    /// home, so the payment is at risk going and the goods coming back. Prices come from
    /// scarcity at each end (CaravanConfig.WantPerHead and BaseValue, authored). A member
    /// who dies drops what they carried where they fell.
    /// </summary>
    public partial class VillageRegistry
    {
        private const string CaravanSaveKey = "foundriesfrontiers:caravans";

        private class CaravanSave
        {
            [JsonProperty] public long NextId = 1;
            [JsonProperty] public List<Caravan> Caravans = new List<Caravan>();
            [JsonProperty] public Dictionary<string, int> RouteTrips = new Dictionary<string, int>();
        }

        private readonly List<Caravan> caravans = new List<Caravan>();
        private readonly Dictionary<string, int> routeTrips = new Dictionary<string, int>();
        private long nextCaravanId = 1;

        /// <summary>Entities this code is taking out of the world itself: not a departure, not a death.</summary>
        private readonly HashSet<long> caravanRemoving = new HashSet<long>();

        /// <summary>Set while a member is being put back, so their own spawn is not read as a ghost.</summary>
        private bool caravanSpawning;

        public IReadOnlyList<Caravan> Caravans => caravans;

        public int TripsOn(long a, long b) => routeTrips.TryGetValue(Caravan.RouteKey(a, b), out int n) ? n : 0;

        private static FFConfig.CaravanConfig CaravanCfg => FFConfig.Current.Caravans;

        private void StartCaravans(ICoreServerAPI api)
        {
            api.Event.SaveGameLoaded += LoadCaravans;
            api.Event.GameWorldSave += SaveCaravans;
            api.Event.RegisterGameTickListener(OnCaravanTick, 1000);
            StartCrossings();
        }

        // --- persistence -----------------------------------------------------------

        private void LoadCaravans()
        {
            caravans.Clear();
            routeTrips.Clear();
            nextCaravanId = 1;
            try
            {
                byte[] raw = sapi.WorldManager.SaveGame.GetData(CaravanSaveKey);
                if (raw == null) return;
                var data = JsonConvert.DeserializeObject<CaravanSave>(Encoding.UTF8.GetString(raw));
                if (data == null) return;
                nextCaravanId = Math.Max(1, data.NextId);
                if (data.Caravans != null)
                    foreach (Caravan c in data.Caravans)
                        if (c?.Members != null && c.Members.Count > 0) caravans.Add(c);
                if (data.RouteTrips != null)
                    foreach (var kv in data.RouteTrips) routeTrips[kv.Key] = kv.Value;
            }
            catch (Exception e)
            {
                FFLog.Warn(FFLog.Cat.Trade, "Caravans did not read from the save and are starting empty: {0}", e.Message);
                sapi.Logger.Warning("[F&F] Caravans did not read from the save: {0}", e.Message);
            }
        }

        private void SaveCaravans()
        {
            try
            {
                foreach (Caravan c in caravans) if (!c.Abstract) SnapshotAll(c);
                var data = new CaravanSave { NextId = nextCaravanId, Caravans = caravans, RouteTrips = routeTrips };
                sapi.WorldManager.SaveGame.StoreData(CaravanSaveKey, Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(data)));
            }
            catch (Exception e)
            {
                sapi.Logger.Error("[F&F] Caravans could not be saved: {0}", e);
            }
        }

        // --- lookups ---------------------------------------------------------------

        public Caravan CaravanOf(long entityId)
        {
            foreach (Caravan c in caravans) if (c.MemberById(entityId) != null) return c;
            return null;
        }

        private bool OnAnyCaravan(long entityId) => CaravanOf(entityId) != null;

        /// <summary>Whether this villager is on a caravan that is in the world now.</summary>
        public bool OnCaravanInWorld(FFVillager v)
        {
            if (v == null || v.CaravanId == 0) return false;
            Caravan c = caravans.FirstOrDefault(x => x.Id == v.CaravanId);
            return c != null && !c.Abstract && c.MemberById(v.EntityId) != null;
        }

        public Caravan CaravanFrom(long villageId)
        {
            foreach (Caravan c in caravans) if (c.HomeId == villageId) return c;
            return null;
        }

        /// <summary>
        /// Where a caravan member should walk next, for the caravan task: a little ahead of
        /// the slowest of them along the route, further when they have been stuck. False when
        /// they are not on a caravan that is in the world.
        /// </summary>
        public bool CaravanTargetFor(FFVillager v, out BlockPos target)
        {
            target = null;
            if (v == null || v.CaravanId == 0) return false;
            Caravan c = caravans.FirstOrDefault(x => x.Id == v.CaravanId);
            if (c == null || c.Abstract || c.MemberById(v.EntityId) == null) return false;

            double ahead = 16 + Math.Min(48, c.StuckFor / 20f * 16);
            double along = Math.Min(c.Length, c.Progress + ahead);
            c.PointAt(along, out double x, out double z);
            IBlockAccessor ba = sapi.World.BlockAccessor;
            for (double back = 0; back <= ahead; back += 4)
            {
                double at = Math.Max(0, along - back);
                BlockPos road = RoadFootAt(c.HomeId, c.PartnerId, c.Leg == 0, c.Progress, at, v.Pos.Y);
                if (road != null && ba.GetChunk(road.X >> 5, 0, road.Z >> 5) != null) { target = road; return true; }
                c.PointAt(at, out x, out z);
                int ix = (int)Math.Floor(x), iz = (int)Math.Floor(z);
                if (ba.GetChunk(ix >> 5, 0, iz >> 5) == null) continue;
                int y = Ground.StandableIn(ba, ix, iz);
                if (y <= 0) continue;
                target = new BlockPos(ix, y, iz, 0);
                return true;
            }
            return false;
        }

        // --- deciding to send one ----------------------------------------------------

        private int Heads(Village v) => Math.Max(1, v.MemberIds.Count);

        /// <summary>What a unit of a pool is worth at a village: dearer where there is less of it per head.</summary>
        public float CaravanValue(Village v, EnumVillageResource r)
        {
            var cfg = CaravanCfg;
            float want = cfg.Want(r) * Heads(v);
            float b = cfg.Base(r);
            if (want <= 0) return b;
            float stock = Math.Max(0.01f, v.Ledger.Get(r));
            return b * Math.Clamp(want / stock, 0.25f, 4f);
        }

        /// <summary>Above one and a half times what it wants: what it could sell. Never negative.</summary>
        private float Surplus(Village v, EnumVillageResource r)
        {
            float want = CaravanCfg.Want(r);
            if (want <= 0) return 0;
            return Math.Max(0, v.Ledger.Get(r) - 1.5f * want * Heads(v));
        }

        private bool IsShort(Village v, EnumVillageResource r)
        {
            float want = CaravanCfg.Want(r);
            return want > 0 && v.Ledger.Get(r) < 0.5f * want * Heads(v);
        }

        private static double Distance(Village a, Village b)
        {
            double dx = a.CentreX - b.CentreX, dz = a.CentreZ - b.CentreZ;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>
        /// Once a day for an observed village: if it is short of something and a village in
        /// range has it to spare, strike a deal and send a caravan. Returns what it did, for
        /// the dev command.
        /// </summary>
        public string ConsiderCaravan(Village v, bool force = false)
        {
            var cfg = CaravanCfg;
            if (!cfg.Enabled) return "caravans are off in the config";
            if (v == null) return "no village";
            if (v.Tier < cfg.MinTier && !force) return "below tier " + cfg.MinTier;
            if (CaravanFrom(v.Id) != null) return "a caravan is already out";
            int today = (int)sapi.World.Calendar.TotalDays;
            if (!force && today - v.LastCaravanDay < cfg.DaysBetween) return "the last caravan came home too recently";

            var shorts = VillageResources.All.Where(r => IsShort(v, r))
                .OrderBy(r => v.Ledger.Get(r) / Math.Max(0.01f, cfg.Want(r) * Heads(v))).ToList();
            if (shorts.Count == 0) return "short of nothing";

            List<FFVillager> traders = PickTraders(v);
            if (traders.Count == 0) return "nobody here to send";

            foreach (EnumVillageResource buy in shorts)
            {
                float need = cfg.Want(buy) * Heads(v) - v.Ledger.Get(buy);
                foreach (Village w in byId.Values.Where(w => w.Id != v.Id && Distance(v, w) <= cfg.TradeRangeBlocks).OrderBy(w => Distance(v, w)))
                {
                    float sellable = Surplus(w, buy);
                    if (sellable < 1) continue;

                    // Pay in whatever the buyer has most of, valued at the seller's prices.
                    EnumVillageResource pay = buy;
                    float payWorth = 0;
                    foreach (EnumVillageResource r in VillageResources.All)
                    {
                        if (r == buy || IsShort(v, r)) continue;
                        float worth = Surplus(v, r) * CaravanValue(w, r);
                        if (worth > payWorth) { payWorth = worth; pay = r; }
                    }
                    if (pay == buy || payWorth <= 0) continue;

                    float price = CaravanValue(w, buy) / Math.Max(0.0001f, CaravanValue(w, pay));   // pay units per unit bought
                    float load = traders.Count * cfg.LoadPerTrader;
                    float amount = Math.Min(Math.Min(sellable, need), load);
                    float cost = amount * price;
                    float canPay = Math.Min(Surplus(v, pay), load);
                    if (cost > canPay) { amount = canPay / price; cost = canPay; }
                    if (amount < 1 || cost <= 0) continue;

                    // The buyer must think it a fair deal by its own prices too.
                    if (amount * CaravanValue(v, buy) < cost * CaravanValue(v, pay)) continue;

                    if (!v.Ledger.Withdraw(pay, cost)) continue;
                    FoodBatch paidFood = pay == EnumVillageResource.Food ? v.Ledger.LastTakenFood() : null;
                    RefreshStorehouse(v);
                    Caravan c = Depart(v, w, traders, buy, amount, pay, cost);
                    if (c != null && paidFood != null) c.FoodLot = paidFood;
                    string line = string.Format("{0} sent a caravan to {1} ({2:0} blocks) to buy {3:0.#} {4} for {5:0.#} {6}, with {7}.",
                        v.Name, w.Name, Distance(v, w), amount, Lower(buy), cost, Lower(pay), DescribeMembers(c));
                    FFLog.Village(v, FFLog.Cat.Trade, "{0}", line);
                    return line;
                }
            }
            return "nobody in range has what it is short of to spare, for anything it has to spare";
        }

        private static string Lower(EnumVillageResource r) => r.ToString().ToLowerInvariant();

        private static string DescribeMembers(Caravan c)
        {
            int guards = c.Members.Count(m => m.Guard);
            int traders = c.Members.Count - guards;
            return traders + " trader(s)" + (guards > 0 ? " and " + guards + " guard(s)" : ", unguarded");
        }

        /// <summary>
        /// Who goes: traders by trade first, then foragers, then anybody whose work the
        /// village can spare; never the headman, a builder, the smith, a healer or a guard.
        /// Grown, in the claim, loaded, not leaving, not already away.
        /// </summary>
        private List<FFVillager> PickTraders(Village v)
        {
            int max = CaravanCfg.MaxTraders;
            // Anybody but a trader or a forager only from a trade the village has more of
            // than it needs: the only farmer does not walk off with the caravan.
            LabourPlan plan = PlanLabour(v);
            var spare = new Dictionary<EnumTrade, int>();
            var pool = LoadedMembers(v.Id).Where(m => CanTravel(v, m) && !FFVillager.IsGuard(m.Trade)
                && m.Trade != EnumTrade.Headman && m.Trade != EnumTrade.Builder && m.Trade != EnumTrade.Smith && m.Trade != EnumTrade.Healer)
                .Where(m =>
                {
                    if (m.Trade == EnumTrade.Trader) return true;
                    if (!spare.TryGetValue(m.Trade, out int left)) left = plan.CountOf(m.Trade) - plan.TargetOf(m.Trade);
                    spare[m.Trade] = left - 1;
                    return left > 0;
                }).ToList();
            return pool.OrderBy(m => m.Trade == EnumTrade.Trader ? 0 : m.Trade == EnumTrade.Forager ? 1 : 2)
                .Take(max).ToList();
        }

        private List<FFVillager> PickGuards(Village v)
        {
            var guards = LoadedMembers(v.Id).Where(m => CanTravel(v, m) && FFVillager.IsGuard(m.Trade)).ToList();
            // One stays home when there are two or more.
            int go = Math.Min(CaravanCfg.MaxGuards, guards.Count - 1);
            if (go <= 0) return new List<FFVillager>();
            return guards.Take(go).ToList();
        }

        private bool CanTravel(Village v, FFVillager m)
            => m != null && m.Alive && !m.IsChild && !m.IsLeaving && m.CaravanId == 0 && !m.TooHurtToFight
               && !(FFConfig.Current.Wounds.Enabled && m.Wound >= FFConfig.Current.Wounds.ConvalesceAbove)   // lying up, or should be
               && v.Contains(m.Pos.AsBlockPos);

        private Caravan Depart(Village v, Village w, List<FFVillager> traders, EnumVillageResource buy, float amount, EnumVillageResource pay, float cost)
        {
            var c = new Caravan
            {
                Id = nextCaravanId++,
                HomeId = v.Id, PartnerId = w.Id,
                HomeX = v.CentreX, HomeZ = v.CentreZ, PartnerX = w.CentreX, PartnerZ = w.CentreZ,
                BuyPool = buy, BuyAmount = amount, PayPool = pay, PayAmount = cost,
                DepartedDay = sapi.World.Calendar.TotalDays,
            };
            foreach (FFVillager t in traders) c.Members.Add(NewMember(c, t, guard: false));
            foreach (FFVillager g in PickGuards(v)) c.Members.Add(NewMember(c, g, guard: true));

            // The payment, split between the traders.
            foreach (CaravanMember m in c.Members.Where(m => !m.Guard)) m.Add(pay, cost / traders.Count);
            if (CaravanCfg.RaftsInSight) PackRafts(c, v);

            c.Progress = 0;
            caravans.Add(c);
            return c;
        }

        private CaravanMember NewMember(Caravan c, FFVillager e, bool guard)
        {
            if (e.MountedOn != null) e.TryUnmount();
            e.CaravanId = c.Id;
            var m = new CaravanMember { EntityId = e.EntityId, Name = e.GivenName, Guard = guard, Trade = e.Trade, Code = e.Code?.ToString() };
            Snapshot(m, e);
            return m;
        }

        // --- the clock ----------------------------------------------------------------

        private void OnCaravanTick(float dt)
        {
            // While the village save is not trusted a missing village may only be unread.
            if (!villagesTrusted) return;
            sweepIn -= dt;
            if (sweepIn <= 0) { sweepIn = 10; SweepStaleCaravanIds(); }
            if (caravans.Count == 0) return;
            foreach (Caravan c in caravans.ToList())
            {
                try { TickCaravan(c, dt); }
                catch (Exception e)
                {
                    sapi.Logger.Error("[F&F] Caravan {0} tick failed: {1}", c.Id, e);
                }
            }
        }

        private void TickCaravan(Caravan c, float dt)
        {
            Village home = Get(c.HomeId);
            if (home == null)
            {
                // Nothing to go home to. Whoever is in the world stays where they are, free.
                EndCrossing(c);
                int lost = 0;
                foreach (CaravanMember m in c.Members)
                {
                    if (!c.Abstract && sapi.World.GetEntityById(m.EntityId) is FFVillager e) e.CaravanId = 0;
                    else lost++;
                }
                caravans.Remove(c);
                FFLog.Info(FFLog.Cat.Trade, "Caravan {0}'s village is gone; the caravan broke up{1}.", c.Id,
                    lost > 0 ? ", and " + lost + " of its people out of sight with it are lost" : "");
                return;
            }
            if (c.Members.Count == 0) { Lost(c, home); return; }

            if (c.Leg == 0 && Get(c.PartnerId) == null)
            {
                // The village they were going to is gone: turn round with the payment.
                c.Leg = 1;
                c.Progress = Math.Max(0, c.Length - c.Progress);
                FFLog.Village(home, FFLog.Cat.Trade, "{0}'s caravan turned back: the village it was going to is gone.", home.Name);
            }

            if (c.Abstract) TickAbstract(c, home, dt);
            else TickInWorld(c, home, dt);
        }

        private void TickAbstract(Caravan c, Village home, float dt)
        {
            double nowSec = sapi.World.ElapsedMilliseconds / 1000.0;
            if (c.WaitingHome)
            {
                if (nowSec < c.RetryAt) return;
                if (IsLoadedAt(home.CentreX, home.CentreZ) && PlayerNear(home.CentreX, home.CentreZ, 160))
                {
                    if (PutBack(c, home.CentreX + 0.5, home.CentreZ + 0.5)) Finish(c, home);
                    else c.RetryAt = Math.Max(c.RetryAt, nowSec + 5);
                }
                return;
            }

            float speed = c.MeasuredSpeed > 0 ? c.MeasuredSpeed : CaravanCfg.DefaultBlocksPerSec;
            c.Progress += speed * dt;
            if (c.Progress >= c.Length)
            {
                if (c.Leg == 0) { Exchange(c, home); return; }
                c.Progress = c.Length;
                c.WaitingHome = true;
                return;
            }

            c.PointAt(c.Progress, out double x, out double z);
            if (sapi.World.ElapsedMilliseconds / 1000.0 < c.RetryAt) return;
            if (PlayerNear(x, z, CaravanCfg.SeenRangeBlocks) && IsLoadedAt((int)Math.Floor(x), (int)Math.Floor(z)))
            {
                // Never back into the world on water or just short of it.
                if (WaterNear(c, c.Progress)) { c.RetryAt = Math.Max(c.RetryAt, nowSec + 2); return; }
                if (!PutBack(c, x, z)) c.RetryAt = Math.Max(c.RetryAt, nowSec + 5);
            }
        }

        private void TickInWorld(Caravan c, Village home, float dt)
        {
            var live = new List<FFVillager>();
            foreach (CaravanMember m in c.Members)
                if (sapi.World.GetEntityById(m.EntityId) is FFVillager e && e.Alive) live.Add(e);

            if (live.Count == 0)
            {
                // Unloaded under them, or the server stopped while they walked. The snapshots
                // carry on; anything left in a chunk is a ghost now.
                c.MissingFor += dt;
                if (c.MissingFor >= 10) TakeOut(c, snapshotFirst: false);
                return;
            }
            c.MissingFor = 0;

            c.SnapshotIn -= dt;
            if (c.SnapshotIn <= 0) { SnapshotAll(c); c.SnapshotIn = 10; }

            double prog = live.Min(e => c.Project(e.Pos.X, e.Pos.Z));

            // Pace, measured: progress over half-minute windows, stops and fights included.
            c.SampleDist += (float)Math.Max(0, prog - c.Progress);
            c.SampleSec += dt;
            if (c.SampleSec >= 30)
            {
                if (c.SampleDist > 5)
                {
                    float s = c.SampleDist / c.SampleSec;
                    c.MeasuredSpeed = c.MeasuredSpeed <= 0 ? s : 0.7f * c.MeasuredSpeed + 0.3f * s;
                }
                c.SampleDist = 0; c.SampleSec = 0;
            }

            // Water: by raft, when the caravan carries any.
            if (c.Crossing) TickCrossing(c, home, live);
            else if (CaravanCfg.RaftsInSight && c.Rafts > 0 && Now >= c.NoRaftsUntil) MaybeStartCrossing(c, home, live, prog);
            else if (!live.Any(e => e.IsThreatened) && DeepWaterAhead(c, prog))
            {
                // Water crossed on the clock: out of the world here, back once past it.
                // Not in the middle of a fight: they are not crossing yet, so it can wait.
                FFLog.VillageVerbose(home, FFLog.Cat.Trade, "{0}'s caravan reached water and crossed it out of the world.", home.Name);
                c.Progress = Math.Max(c.Progress, prog);
                TakeOut(c, snapshotFirst: true);
                return;
            }

            // Stuck: lookahead grows (CaravanTargetFor) so the pathfinder tries further on.
            if (c.Crossing) c.StuckFor = 0;
            else if (prog > c.BestProgress + 1) { c.BestProgress = prog; c.StuckFor = 0; }
            else if (!live.Any(e => e.IsThreatened)) c.StuckFor += dt;
            c.Progress = prog;

            if (prog >= c.Length - 6)
            {
                if (c.Crossing) EndCrossing(c);
                if (c.Leg == 0) Exchange(c, home);
                else Finish(c, home);
                return;
            }

            // Out of everyone's sight: the clock takes over. Also after three minutes stuck
            // (water, a cliff) once nobody is close enough to watch it happen.
            c.PointAt(prog, out double x, out double z);
            bool seen = live.Any(e => PlayerNear(e.Pos.X, e.Pos.Z, CaravanCfg.SeenRangeBlocks + 32));
            bool watchedClose = live.Any(e => PlayerNear(e.Pos.X, e.Pos.Z, 32));
            if (!seen || (c.StuckFor > 180 && !watchedClose))
            {
                bool stuck = c.StuckFor > 180;
                if (stuck) FFLog.Village(home, FFLog.Cat.Trade, "{0}'s caravan could not find a way on at {1:0},{2:0} and went on out of sight.", home.Name, x, z);
                TakeOut(c, snapshotFirst: true);
                if (stuck)
                {
                    // Past the obstacle, and not back in the world there for five minutes,
                    // or a watcher just out of range sees them put back into it again.
                    c.Progress = Math.Min(c.Length, c.Progress + 24);
                    c.RetryAt = sapi.World.ElapsedMilliseconds / 1000.0 + 300;
                }
            }
        }

        // --- out of the world and back -----------------------------------------------

        private void Snapshot(CaravanMember m, FFVillager e)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            e.ToBytes(w, false);
            w.Flush();
            m.Snapshot = ms.ToArray();
            m.Code = e.Code?.ToString() ?? m.Code;
            if (!string.IsNullOrEmpty(e.GivenName)) m.Name = e.GivenName;
        }

        private void SnapshotAll(Caravan c)
        {
            foreach (CaravanMember m in c.Members)
                if (sapi.World.GetEntityById(m.EntityId) is FFVillager e && e.Alive) Snapshot(m, e);
        }

        /// <summary>Takes every member out of the world; the record carries on.</summary>
        private void TakeOut(Caravan c, bool snapshotFirst)
        {
            // Off any raft and the oar put away before the snapshot; the rafts packed up.
            if (c.Crossing) EndCrossing(c);
            foreach (CaravanMember m in c.Members)
            {
                if (sapi.World.GetEntityById(m.EntityId) is not FFVillager e || !e.Alive) continue;
                if (e.MountedOn != null) e.TryUnmount();
                if (snapshotFirst) Snapshot(m, e);
                caravanRemoving.Add(e.EntityId);
                sapi.World.DespawnEntity(e, new EntityDespawnData { Reason = EnumDespawnReason.Removed });
            }
            c.Abstract = true;
            c.StuckFor = 0;
            c.BestProgress = -1;
            c.MissingFor = 0;
        }

        /// <summary>
        /// Puts the members back into the world around a point on the route, from their
        /// snapshots, and moves the roster onto their new ids. False if there was no ground
        /// to stand them on there; the caravan stays out of the world and tries again.
        /// </summary>
        private bool PutBack(Caravan c, double x, double z)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            Village home = Get(c.HomeId);
            var spots = new List<Vec3d>();
            for (int i = 0; i < c.Members.Count; i++)
            {
                Vec3d spot = null;
                for (int tries = 0; tries < 12 && spot == null; tries++)
                {
                    int ix = (int)Math.Floor(x) + (i % 3) - 1 + (tries % 4) * 2 - 3;
                    int iz = (int)Math.Floor(z) + (i / 3) - 1 + (tries / 4) * 2 - 2;
                    if (ba.GetChunk(ix >> 5, 0, iz >> 5) == null) continue;
                    int y = Ground.StandableIn(ba, ix, iz);
                    if (y <= 0) continue;
                    Block at = ba.GetBlock(new BlockPos(ix, y, iz, 0), BlockLayersAccess.Fluid);
                    if (at != null && at.IsLiquid()) continue;   // not into a river
                    spot = new Vec3d(ix + 0.5, y, iz + 0.5);
                }
                if (spot == null) return false;
                spots.Add(spot);
            }

            // In the world from here: a member whose spawn throws keeps their old id and
            // snapshot and is put back with the rest next time, rather than the whole
            // caravan being spawned again over the ones that made it.
            c.Abstract = false;
            int put = 0;
            foreach (CaravanMember m in c.Members.ToList())
            {
                Vec3d at = spots[put++];
                try { PutBackOne(c, m, at, home); }
                catch (Exception ex) { sapi.Logger.Error("[F&F] Caravan {0}: putting {1} back failed: {2}", c.Id, m.Name, ex); }
            }
            if (!c.Members.Any(m => sapi.World.GetEntityById(m.EntityId) is FFVillager e && e.Alive))
            {
                // Nobody made it: out of the world again, and a pause before the next try.
                c.Abstract = c.Members.Count > 0;
                c.RetryAt = sapi.World.ElapsedMilliseconds / 1000.0 + 60;
                return false;
            }
            c.MissingFor = 0;
            c.StuckFor = 0;
            c.BestProgress = -1;
            c.SnapshotIn = 10;
            return true;
        }

        private void PutBackOne(Caravan c, CaravanMember m, Vec3d at, Village home)
        {
            {
                FFVillager e = FromSnapshot(m);
                if (e == null)
                {
                    // A snapshot that does not read back: that person is lost, goods and all.
                    FFLog.Warn(FFLog.Cat.Trade, "Caravan {0}: {1} could not be put back into the world and is lost.", c.Id, m.Name);
                    MemberLost(c, m, home);
                    return;
                }
                e.Pos.SetPosWithDimension(at);
                e.Pos.Motion.Set(0, 0, 0);
                e.PositionBeforeFalling.Set(at);
                e.CaravanId = c.Id;

                long old = m.EntityId;
                caravanSpawning = true;
                try { sapi.World.SpawnEntity(e); }
                finally { caravanSpawning = false; }
                if (e.EntityId == 0 || !e.Alive)
                {
                    FFLog.Warn(FFLog.Cat.Trade, "Caravan {0}: the game would not spawn {1}; they are lost.", c.Id, m.Name);
                    MemberLost(c, m, home);
                    return;
                }
                m.EntityId = e.EntityId;
                if (home != null)
                {
                    ReplaceMemberId(home, old, e.EntityId);
                    // The spawn's own plot check ran before the swap and cleared their plot.
                    RevalidatePlot(e, home);
                }
            }
        }

        /// <summary>A member who cannot come back: off the caravan and the roster, plot and bed freed.</summary>
        private void MemberLost(Caravan c, CaravanMember m, Village home)
        {
            c.Members.Remove(m);
            if (home == null) return;
            home.MemberIds.Remove(m.EntityId);
            home.MemberMissedDays.Remove(m.EntityId);
            if (home.Plots != null) foreach (VillagePlot p in home.Plots) p.WorkerIds.Remove(m.EntityId);
            if (home.Facilities != null) foreach (VillageFacility f in home.Facilities) if (f.OwnerEntityId == m.EntityId) f.OwnerEntityId = 0;
            FFLog.Village(home, FFLog.Cat.Trade, "{0} of {1}'s caravan is lost{2}.", m.Name, home.Name,
                m.Goods != null && m.Goods.Count > 0 ? ", with what they carried" : "");
        }

        /// <summary>
        /// A caravan member leaving the village for good (Leave): off the caravan, and what
        /// they carried dropped where they stand.
        /// </summary>
        private void LeaveCaravan(FFVillager e)
        {
            if (e == null || e.CaravanId == 0) return;
            Caravan c = CaravanOf(e.EntityId);
            e.CaravanId = 0;
            CaravanMember m = c?.MemberById(e.EntityId);
            if (m == null) return;
            DropGoods(c, m, e.Pos.XYZ);
            c.Members.Remove(m);
        }

        private FFVillager FromSnapshot(CaravanMember m)
        {
            if (m.Snapshot == null || string.IsNullOrEmpty(m.Code)) return null;
            try
            {
                EntityProperties type = sapi.World.GetEntityType(new AssetLocation(m.Code));
                if (type == null) return null;
                Entity e = sapi.World.ClassRegistry.CreateEntity(type);
                if (e is not FFVillager v) return null;
                using var ms = new MemoryStream(m.Snapshot);
                using var r = new BinaryReader(ms);
                v.FromBytes(r, false);
                return v;
            }
            catch (Exception ex)
            {
                sapi.Logger.Warning("[F&F] A caravan member's snapshot did not read: {0}", ex.Message);
                return null;
            }
        }

        /// <summary>Everything a village keeps by a villager's entity id, moved to their new one.</summary>
        private void ReplaceMemberId(Village v, long old, long now)
        {
            if (old == now) return;
            v.MemberIds.Remove(old);
            if (!v.MemberIds.Contains(now)) v.MemberIds.Add(now);
            v.MemberMissedDays.Remove(old);
            v.MemberMissedDays.Remove(now);
            if (v.Plots != null)
                foreach (VillagePlot p in v.Plots)
                {
                    int i = p.WorkerIds.IndexOf(old);
                    if (i >= 0) p.WorkerIds[i] = now;
                }
            if (v.Facilities != null)
                foreach (VillageFacility f in v.Facilities)
                    if (f.OwnerEntityId == old) f.OwnerEntityId = now;
            if (v.BuildSites != null)
                foreach (var s in v.BuildSites)
                    if (s.BuilderEntityId == old) s.BuilderEntityId = now;
        }

        /// <summary>
        /// A caravan member loading from a chunk who is not the caravan's current self:
        /// left behind when the caravan was taken out of the world. Removed, quietly.
        /// </summary>
        private bool IsCaravanGhost(FFVillager e)
        {
            if (caravanSpawning || e.CaravanId == 0 || !villagesTrusted) return false;
            Caravan c = caravans.FirstOrDefault(x => x.Id == e.CaravanId);
            if (c == null)
            {
                // No such caravan any more: a member who came home or was lost. If they are
                // still on a roster they are a person who got home the slow way; let them in.
                Village v = e.VillageId != 0 ? Get(e.VillageId) : null;
                if (v != null && v.MemberIds.Contains(e.EntityId)) { e.CaravanId = 0; return false; }
                return true;
            }
            return c.Abstract || c.MemberById(e.EntityId) == null;
        }

        private void RemoveGhost(FFVillager e)
        {
            long id = e.EntityId;
            caravanRemoving.Add(id);
            sapi.Event.RegisterCallback(_ =>
            {
                if (e.Alive && sapi.World.GetEntityById(id) == e)
                    sapi.World.DespawnEntity(e, new EntityDespawnData { Reason = EnumDespawnReason.Removed });
                else caravanRemoving.Remove(id);
            }, 1);
        }

        /// <summary>
        /// Called from OnEntityDespawn before the roster is touched. True when the despawn was
        /// this code's own and the roster must be left alone.
        /// </summary>
        private bool CaravanDespawn(FFVillager e, EntityDespawnData reason)
        {
            if (caravanRemoving.Remove(e.EntityId)) return true;
            if (e.CaravanId == 0) return false;
            Caravan c = CaravanOf(e.EntityId);
            if (c == null) return false;
            CaravanMember m = c.MemberById(e.EntityId);

            EnumDespawnReason why = reason?.Reason ?? EnumDespawnReason.Unload;
            if (why == EnumDespawnReason.Unload || why == EnumDespawnReason.OutOfRange || why == EnumDespawnReason.Disconnect)
            {
                // Their chunk went. Keep the freshest snapshot; the tick takes the rest out.
                Snapshot(m, e);
                return true;
            }

            // Killed, or taken out by something else: what they carried falls where they were.
            DropGoods(c, m, e.Pos.XYZ);
            c.Members.Remove(m);
            Village home = Get(c.HomeId);
            if (home != null)
                FFLog.Village(home, FFLog.Cat.Trade, "{0} of {1}'s caravan {2} on the road.", m.Name, home.Name,
                    why == EnumDespawnReason.Death ? "died" : "was lost");
            if (c.Members.Count == 0 && home != null) Lost(c, home);
            else if (home != null && c.Members.All(x => x.Guard) && c.Leg == 0)
            {
                // No trader left: the guards go home.
                c.Leg = 1;
                c.Progress = Math.Max(0, c.Length - c.Progress);
                c.BestProgress = -1;
            }
            return false;   // a real death: the roster takes them off as usual
        }

        private void DropGoods(Caravan c, CaravanMember m, Vec3d at)
        {
            if (m?.Goods == null || m.Goods.Count == 0) return;
            var table = sapi.ModLoader.GetModSystem<ResourceTable>();
            Village home = Get(c.HomeId);
            foreach (var kv in m.Goods.ToList())
            {
                string code = home?.Ledger.DisplayItemCode(kv.Key) ?? table?.PrimaryFormFor(kv.Key, home?.Tier ?? 0);
                CollectibleObject obj = code == null ? null
                    : (CollectibleObject)sapi.World.GetItem(new AssetLocation(code)) ?? sapi.World.GetBlock(new AssetLocation(code));
                if (obj == null || table == null) continue;
                float unit = table.UnitValue(new ItemStack(obj), kv.Key);
                if (!(unit > 0)) continue;
                int count = (int)Math.Floor(kv.Value / unit);
                while (count > 0)
                {
                    int n = Math.Min(count, Math.Max(1, obj.MaxStackSize));
                    sapi.World.SpawnItemEntity(new ItemStack(obj, n), at);
                    count -= n;
                }
            }
            m.Goods.Clear();
        }

        // --- the two ends ---------------------------------------------------------------

        private void Exchange(Caravan c, Village home)
        {
            Village w = Get(c.PartnerId);
            float carried = c.Carrying(c.PayPool);
            string line;
            if (w == null || carried <= 0 || c.BuyAmount <= 0)
            {
                line = string.Format("{0}'s caravan reached the far end with nothing to trade and turned for home.", home.Name);
            }
            else
            {
                float price = c.PayAmount / c.BuyAmount;               // what was agreed, per unit
                int traders = Math.Max(1, c.Members.Count(m => !m.Guard));
                float canBuy = Math.Min(carried / price, traders * CaravanCfg.LoadPerTrader);
                float got = Math.Min(Math.Min(canBuy, c.BuyAmount), Surplus(w, c.BuyPool));
                if (got < 1 || !w.Ledger.Withdraw(c.BuyPool, got))
                {
                    line = string.Format("{0}'s caravan found {1} had no {2} to spare after all and is bringing the {3} home.",
                        home.Name, w.Name, Lower(c.BuyPool), Lower(c.PayPool));
                }
                else
                {
                    float paid = Math.Min(carried, got * price);
                    FoodBatch boughtFood = c.BuyPool == EnumVillageResource.Food ? w.Ledger.LastTakenFood() : null;
                    if (c.PayPool == EnumVillageResource.Food) w.Ledger.DepositFoodLike(paid, c.FoodLot);
                    else w.Ledger.Deposit(c.PayPool, paid);
                    if (boughtFood != null) c.FoodLot = boughtFood;
                    RefreshStorehouse(w);
                    var tradersList = c.Members.Where(m => !m.Guard).ToList();
                    if (tradersList.Count == 0) tradersList = c.Members.ToList();
                    // Take the payment off whoever carries it, and share the goods out.
                    float left = paid;
                    foreach (CaravanMember m in tradersList)
                    {
                        float take = Math.Min(left, m.Carrying(c.PayPool));
                        m.Add(c.PayPool, -take);
                        left -= take;
                    }
                    foreach (CaravanMember m in tradersList) m.Add(c.BuyPool, got / tradersList.Count);
                    line = string.Format("{0}'s caravan bought {1:0.#} {2} from {3} for {4:0.#} {5}.",
                        home.Name, got, Lower(c.BuyPool), w.Name, paid, Lower(c.PayPool));
                    FFLog.Village(w, FFLog.Cat.Trade, "{0} sold {1:0.#} {2} to a caravan from {3} for {4:0.#} {5}.",
                        w.Name, got, Lower(c.BuyPool), home.Name, paid, Lower(c.PayPool));
                }
            }
            FFLog.Village(home, FFLog.Cat.Trade, "{0}", line);
            c.Leg = 1;
            c.Progress = 0;
            c.BestProgress = -1;
            c.StuckFor = 0;
        }

        private void Finish(Caravan c, Village home)
        {
            // Anybody not in the world now (a spawn that failed, a chunk that unloaded under
            // them) is put back at home from their snapshot, or lost, never just dropped.
            foreach (CaravanMember m in c.Members.ToList())
            {
                if (sapi.World.GetEntityById(m.EntityId) is FFVillager live && live.Alive) continue;
                IBlockAccessor ba = sapi.World.BlockAccessor;
                int y = IsLoadedAt(home.CentreX, home.CentreZ) ? Ground.StandableIn(ba, home.CentreX, home.CentreZ) : 0;
                if (y <= 0) { MemberLost(c, m, home); continue; }
                try { PutBackOne(c, m, new Vec3d(home.CentreX + 0.5, y, home.CentreZ + 0.5), home); }
                catch (Exception ex) { sapi.Logger.Error("[F&F] Caravan {0}: putting {1} back at home failed: {2}", c.Id, m.Name, ex); MemberLost(c, m, home); }
            }
            if (c.Crossing) EndCrossing(c);
            UnpackRafts(c, home);
            var got = new List<string>();
            foreach (CaravanMember m in c.Members)
            {
                if (sapi.World.GetEntityById(m.EntityId) is FFVillager paddler) paddler.StowOar();
                foreach (var kv in m.Goods)
                {
                    if (kv.Value <= 0) continue;
                    if (kv.Key == EnumVillageResource.Food) home.Ledger.DepositFoodLike(kv.Value, c.FoodLot);
                    else home.Ledger.Deposit(kv.Key, kv.Value);
                    got.Add(kv.Value.ToString("0.#") + " " + Lower(kv.Key));
                }
                m.Goods.Clear();
                if (sapi.World.GetEntityById(m.EntityId) is FFVillager e) e.CaravanId = 0;
            }
            RefreshStorehouse(home);
            caravans.Remove(c);
            home.LastCaravanDay = (int)sapi.World.Calendar.TotalDays;
            string key = Caravan.RouteKey(c.HomeId, c.PartnerId);
            routeTrips[key] = (routeTrips.TryGetValue(key, out int n) ? n : 0) + 1;
            NoteTrip(c.HomeId, c.PartnerId, routeTrips[key]);
            FFLog.Village(home, FFLog.Cat.Trade, "{0}'s caravan came home{1}.", home.Name,
                got.Count == 0 ? " empty-handed" : " with " + string.Join(", ", got));
        }

        private void Lost(Caravan c, Village home)
        {
            EndCrossing(c);
            caravans.Remove(c);
            home.LastCaravanDay = (int)sapi.World.Calendar.TotalDays;
            FFLog.Village(home, FFLog.Cat.Trade, "{0}'s caravan to {1} was lost on the road.", home.Name, Get(c.PartnerId)?.Name ?? "a village that is gone");
        }

        // --- helpers ------------------------------------------------------------------

        private float sweepIn = 10;

        /// <summary>
        /// The backstop: a loaded villager carrying a caravan id who is not on a caravan in the
        /// world. With no such caravan any more they are home, and the id is cleared; with the
        /// caravan out of sight, or not listing them, they are a copy left behind and removed.
        /// Catches every path a stale id could survive (a spawn that threw, an untrusted session).
        /// </summary>
        private void SweepStaleCaravanIds()
        {
            foreach (List<FFVillager> list in loadedMembers.Values)
                foreach (FFVillager e in list.ToList())
                {
                    if (e == null || !e.Alive || e.CaravanId == 0 || OnCaravanInWorld(e)) continue;
                    Caravan c = caravans.FirstOrDefault(x => x.Id == e.CaravanId);
                    if (c == null) { e.CaravanId = 0; continue; }
                    RemoveGhost(e);
                }
        }

        private bool PlayerNear(double x, double z, double range)
        {
            foreach (IPlayer p in sapi.World.AllOnlinePlayers)
            {
                if (p?.Entity == null || p.Entity.Pos.Dimension != 0) continue;
                double dx = p.Entity.Pos.X - x, dz = p.Entity.Pos.Z - z;
                if (dx * dx + dz * dz <= range * range) return true;
            }
            return false;
        }

        private bool IsLoadedAt(int x, int z) => sapi.World.BlockAccessor.GetChunk(x >> 5, 0, z >> 5) != null;

        /// <summary>For the dev command.</summary>
        public string DescribeCaravan(Caravan c)
        {
            Village home = Get(c.HomeId), w = Get(c.PartnerId);
            string where = c.WaitingHome ? "home, waiting for the village to load"
                : string.Format("{0:0}/{1:0} blocks {2}", c.Progress, c.Length, c.Leg == 0 ? "out" : "back");
            c.PointAt(c.Progress, out double x, out double z);
            var goods = new List<string>();
            foreach (EnumVillageResource r in VillageResources.All)
            {
                float a = c.Carrying(r);
                if (a > 0) goods.Add(a.ToString("0.#") + " " + Lower(r));
            }
            return string.Format("#{0} {1} -> {2}: {3}, {4} at {5:0},{6:0}; {7}; carrying {8}; pace {9}",
                c.Id, home?.Name ?? "?", w?.Name ?? "?", where, c.Abstract ? "out of sight" : "in the world", x, z,
                DescribeMembers(c), goods.Count == 0 ? "nothing" : string.Join(", ", goods),
                c.MeasuredSpeed > 0 ? c.MeasuredSpeed.ToString("0.00") + " b/s measured" : "not yet measured");
        }
    }
}

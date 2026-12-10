using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Caravans crossing water by raft (E19). Every caravan carries one raft kit per two
    /// people, paid at departure at what the game's own grid recipes for the raft and the
    /// crude oar take (each ingredient priced and pooled by the resource table, so the logs
    /// come out of wood and the rope out of cloth), and refunded when it comes home, less
    /// any raft lost. At water in the world the rafts are put in at the shore and held there,
    /// the members walk to them and board, the first on each paddles with an oar in hand, and
    /// each raft is packed up as it lands. Out of sight the clock crosses water anyway.
    ///
    /// Two engine changes, both limited to rafts tagged with a caravan id:
    /// the game lets only players into a boat seat (EntityRideableSeat.CanMount), and it
    /// leaves the physics of a boat with anyone in a driving seat to that rider's client
    /// (EntityBehaviorPassivePhysics.OnPhysicsTick skips it on the server when
    /// MountableUtil.IsBeingControlled), which a villager does not have. Both decompiled.
    /// Players are kept out of caravan rafts. Steering sets the paddler's seat controls,
    /// which is what the boat reads for whoever holds the driving seat (EntityBoat.SeatsToMotion).
    /// </summary>
    public partial class VillageRegistry
    {
        public const string AttrCaravanRaft = "ffCaravanRaft";

        private const double MaxCrossing = 256;
        private const double CrossingGiveUpSec = 300;
        private const double BoardReach = 4;

        /// <summary>The server's answer to "may this villager sit in this raft". Null on a client.</summary>
        internal static System.Func<FFVillager, Entity, bool> ServerMayBoard;

        private void StartCrossings()
        {
            ServerMayBoard = MayBoard;
        }

        private double Now => sapi.World.ElapsedMilliseconds / 1000.0;

        // --- the kit ------------------------------------------------------------------

        private string WoodOf(Village v) => string.IsNullOrEmpty(v?.WoodType) ? "aged" : v.WoodType;

        private Item RaftItem(string wood) => sapi.World.GetItem(new AssetLocation("game", "boat-raft-" + wood)) ?? sapi.World.GetItem(new AssetLocation("game", "boat-raft-aged"));
        private Item OarItem(string wood) => sapi.World.GetItem(new AssetLocation("game", "oar-crude-" + wood)) ?? sapi.World.GetItem(new AssetLocation("game", "oar-crude-aged"));

        /// <summary>
        /// What one raft and one oar take, by pool, read from the first grid recipe the game
        /// has for each. Null if either has no recipe or an ingredient cannot be priced.
        /// </summary>
        private bool kitPriceWarned;

        private Dictionary<EnumVillageResource, float> RaftKitCost(Village v)
        {
            Dictionary<EnumVillageResource, float> cost = RaftKitCostUnlogged(v);
            if (cost == null && !kitPriceWarned)
            {
                kitPriceWarned = true;
                FFLog.Info(FFLog.Cat.Trade, "Raft kits cannot be priced from the game's raft and oar recipes for wood '{0}'; caravans will carry none.", WoodOf(v));
            }
            return cost;
        }

        private Dictionary<EnumVillageResource, float> RaftKitCostUnlogged(Village v)
        {
            var table = sapi.ModLoader.GetModSystem<ResourceTable>();
            if (table == null) return null;
            string wood = WoodOf(v);
            var cost = new Dictionary<EnumVillageResource, float>();
            foreach (CollectibleObject made in new CollectibleObject[] { RaftItem(wood), OarItem(wood) })
            {
                GridRecipe recipe = made == null ? null : table.GridRecipesMaking(made).FirstOrDefault(r => r.ResolvedIngredients != null);
                if (recipe == null) return null;
                float outQty = Math.Max(1, recipe.Output?.Quantity ?? 1);
                foreach (CraftingRecipeIngredient ing in recipe.ResolvedIngredients)
                {
                    if (ing == null) continue;
                    if (!table.CheapestMatch(ing, out CollectibleObject best, out float each) || best == null) return null;
                    if (table.Classify(new ItemStack(best)) is not EnumVillageResource pool) return null;
                    float add = each * Math.Max(1, ing.Quantity) / outQty;
                    if (!(add >= 0) || !float.IsFinite(add)) return null;
                    cost[pool] = cost.GetValueOrDefault(pool) + add;
                }
            }
            return cost.Values.Sum() > 0 ? cost : null;
        }

        /// <summary>Packs raft kits for a caravan if the village can spare every part. Without them deep water in sight stops it.</summary>
        private void PackRafts(Caravan c, Village v)
        {
            int want = (c.Members.Count + 1) / 2;
            Dictionary<EnumVillageResource, float> each = RaftKitCost(v);
            if (want <= 0 || each == null) return;
            if (each.Any(kv => Surplus(v, kv.Key) < kv.Value * want)) return;
            var took = new Dictionary<EnumVillageResource, float>();
            foreach (var kv in each)
            {
                if (!v.Ledger.Withdraw(kv.Key, kv.Value * want))
                {
                    foreach (var t in took) v.Ledger.Deposit(t.Key, t.Value);
                    return;
                }
                took[kv.Key] = kv.Value * want;
            }
            c.Rafts = c.RaftsAtStart = want;
            c.KitCost = took;
        }

        /// <summary>The kits back into the store at home, less the share of any raft lost.</summary>
        private void UnpackRafts(Caravan c, Village home)
        {
            if (c.RaftsAtStart <= 0 || c.KitCost == null) return;
            float share = (float)Math.Max(0, Math.Min(c.Rafts, c.RaftsAtStart)) / c.RaftsAtStart;
            foreach (var kv in c.KitCost)
                if (kv.Value * share > 0) home.Ledger.Deposit(kv.Key, kv.Value * share);
            c.KitCost.Clear();
            c.Rafts = c.RaftsAtStart = 0;
        }

        // --- seeing water ahead -----------------------------------------------------------

        private int WaterTop(int x, int z, out int groundY)
        {
            groundY = GroundAt(x, z);
            if (groundY <= 1) return int.MinValue;
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var pos = new BlockPos(x, groundY + 1, z, 0);
            int top = int.MinValue;
            for (int k = 1; k <= 64; k++)
            {
                Block f = ba.GetBlock(pos.Set(x, groundY + k, z), BlockLayersAccess.Fluid);
                // Water only: a raft on lava burns.
                if (f == null || f.Id == 0 || !f.IsLiquid() || (f.LiquidCode != "water" && f.LiquidCode != "saltwater")) break;
                top = groundY + k;
            }
            return top;
        }

        private bool DeepAt(double x, double z, out int top)
        {
            int ix = (int)Math.Floor(x), iz = (int)Math.Floor(z);
            top = WaterTop(ix, iz, out int g);
            if (top == int.MinValue || top - g < 2) return false;
            // Frozen over (lake ice is a solid block on the water) or roofed: no raft goes there.
            Block over = sapi.World.BlockAccessor.GetBlock(new BlockPos(ix, top + 1, iz, 0), BlockLayersAccess.Solid);
            return over == null || over.Id == 0;
        }

        /// <summary>
        /// Deep water a few blocks ahead, and land on the far side within reach before the
        /// route's end, all of it loaded. Shallows a person wades are not water for this, and
        /// water running on to the village at the end is not a crossing.
        /// </summary>
        private bool WaterAhead(Caravan c, double prog, out double shore, out double lastWater, out double far)
        {
            shore = lastWater = far = 0;
            for (double d = 2; d <= 12; d += 1)
            {
                double a = prog + d;
                if (a >= c.Length - 8) return false;
                c.PointAt(a, out double x, out double z);
                if (!IsLoadedAt((int)Math.Floor(x), (int)Math.Floor(z))) return false;
                if (!DeepAt(x, z, out _)) continue;
                shore = a;
                lastWater = a;
                for (double e = a + 1; e <= a + MaxCrossing; e += 1)
                {
                    if (e >= c.Length - 8) return false;
                    c.PointAt(e, out x, out z);
                    int ix = (int)Math.Floor(x), iz = (int)Math.Floor(z);
                    if (!IsLoadedAt(ix, iz)) return false;
                    if (WaterTop(ix, iz, out _) != int.MinValue) { lastWater = e; continue; }
                    far = e + 2;
                    return true;
                }
                return false;
            }
            return false;
        }

        /// <summary>
        /// Deep water on the route within the next dozen blocks, looked at no more than every
        /// two seconds. Columns not loaded are not water. Water running on to the village at
        /// the end is still water: the clock takes them to the end and Exchange or Finish
        /// happen there as on any other abstract arrival.
        /// </summary>
        private bool DeepWaterAhead(Caravan c, double prog)
        {
            double now = Now;
            if (now < c.NextWaterLook) return false;
            c.NextWaterLook = now + 2;
            return DeepWaterBetween(c, prog + 1, Math.Min(prog + 12, c.Length - 8));   // at the gate they arrive instead
        }

        /// <summary>Deep water on the route from six blocks behind this point to a dozen on, so nobody is put back on the near bank.</summary>
        private bool WaterNear(Caravan c, double along) => DeepWaterBetween(c, along - 6, along + 18);   // reaches past the in-world look, allowing for put-back scatter

        private bool DeepWaterBetween(Caravan c, double from, double to)
        {
            for (double a = Math.Max(0, from); a <= Math.Min(c.Length, to); a += 1)
            {
                c.PointAt(a, out double x, out double z);
                if (!IsLoadedAt((int)Math.Floor(x), (int)Math.Floor(z))) continue;
                if (DeepAt(x, z, out _)) return true;
            }
            return false;
        }

        // --- the crossing ---------------------------------------------------------------

        /// <summary>Called by the in-world tick once a second while not crossing. Looks at most every two seconds.</summary>
        private void MaybeStartCrossing(Caravan c, Village home, List<FFVillager> live, double prog)
        {
            double now = Now;
            if (c.Rafts <= 0 || now < c.NoRaftsUntil || now < c.NextWaterLook) return;
            c.NextWaterLook = now + 2;
            if (c.CrossedLeg == c.Leg && prog < c.CrossedPast) return;   // landed back where they started: on foot or not at all
            if (!WaterAhead(c, prog, out double shore, out double lastWater, out double far)) return;
            if (!StartCrossing(c, home, live, shore, lastWater, far)) c.NoRaftsUntil = now + 30;
        }

        private bool StartCrossing(Caravan c, Village home, List<FFVillager> live, double shore, double lastWater, double far)
        {
            int rafts = (live.Count + 1) / 2;
            if (rafts > c.Rafts) return false;   // not enough seats: the stuck fallback takes it on out of sight

            EntityProperties type = sapi.World.GetEntityType(new AssetLocation("game", "boat-raft-" + WoodOf(home)))
                                    ?? sapi.World.GetEntityType(new AssetLocation("game", "boat-raft-aged"));
            if (type == null) return false;

            double dx = c.Leg == 0 ? c.PartnerX - c.HomeX : c.HomeX - c.PartnerX;
            double dz = c.Leg == 0 ? c.PartnerZ - c.HomeZ : c.HomeZ - c.PartnerZ;
            double len = Math.Max(1e-6, Math.Sqrt(dx * dx + dz * dz));
            double sx = -dz / len, sz = dx / len;

            // Every raft at the first deep water beside the route, side by side, close to the bank.
            var spots = new List<Vec3d>();
            for (int r = 0; r < rafts; r++)
            {
                double off = (r - (rafts - 1) / 2.0) * 3;
                Vec3d at = null;
                for (double a = shore - 2; a <= shore + 3 && at == null; a += 0.5)
                {
                    c.PointAt(a, out double x, out double z);
                    x += sx * off; z += sz * off;
                    if (!IsLoadedAt((int)Math.Floor(x), (int)Math.Floor(z))) continue;
                    if (!DeepAt(x, z, out int top)) continue;
                    at = new Vec3d(Math.Floor(x) + 0.5, top + 0.6, Math.Floor(z) + 0.5);
                }
                if (at == null) return false;
                spots.Add(at);
            }

            EndCrossing(c);   // clean slate
            foreach (Vec3d at in spots)
            {
                Entity raft = sapi.World.ClassRegistry.CreateEntity(type);
                raft.Pos.SetPosWithDimension(at);
                raft.Pos.Yaw = (float)Math.Atan2(dx, dz);
                raft.WatchedAttributes.SetLong(AttrCaravanRaft, c.Id);
                sapi.World.SpawnEntity(raft);
                if (raft.EntityId == 0) { EndCrossing(c); return false; }
                c.RaftIds.Add(raft.EntityId);
                c.RaftAnchor[raft.EntityId] = at.Clone();
                c.RaftLaunch[raft.EntityId] = c.Project(at.X, at.Z);
            }

            // Traders paddle; guards sit in front, or paddle a raft of their own.
            var order = live.OrderBy(e => c.MemberById(e.EntityId)?.Guard == true ? 1 : 0).ToList();
            for (int k = 0; k < order.Count; k++) c.Seating[order[k].EntityId] = (c.RaftIds[k / 2], k % 2);

            c.Crossing = true;
            c.CrossLeg = c.Leg;
            c.RaftsBeforeCrossing = c.Rafts;
            c.LandedAt = double.MaxValue;
            c.ShoreAlong = shore;
            c.LastWaterAlong = lastWater;
            c.FarAlong = far;
            c.CrossStartedAt = Now;
            FFLog.VillageVerbose(home, FFLog.Cat.Trade, "{0}'s caravan put {1} raft(s) in the water to cross.", home.Name, rafts);
            return true;
        }

        private Entity RaftById(long id) => sapi.World.GetEntityById(id) is Entity r && r.Alive ? r : null;

        private static IMountableSeat SeatOf(Entity raft, int seat)
        {
            IMountableSeat[] seats = raft?.GetBehavior<EntityBehaviorSeatable>()?.Seats;
            return seats != null && seat >= 0 && seat < seats.Length ? seats[seat] : null;
        }

        private bool Aboard(FFVillager e, long raftId) => e != null && e.MountedOn?.Entity?.EntityId == raftId;

        /// <summary>Everyone seated on this raft who is alive is on it.</summary>
        private bool RaftManned(Caravan c, long raftId)
        {
            bool any = false;
            foreach (var kv in c.Seating)
            {
                if (kv.Value.Raft != raftId) continue;
                if (sapi.World.GetEntityById(kv.Key) is not FFVillager e || !e.Alive) continue;
                if (!Aboard(e, raftId)) return false;
                any = true;
            }
            return any;
        }

        /// <summary>Once a second while crossing: boarding, holding, landing, losses, giving up.</summary>
        private void TickCrossing(Caravan c, Village home, List<FFVillager> live)
        {
            double now = Now;

            // The way changed under the crossing (turned back): the crossing no longer means anything.
            if (c.Leg != c.CrossLeg) { EndCrossing(c); return; }

            // Given up: long enough to board and paddle the width at a slow pace.
            if (now - c.CrossStartedAt > CrossingGiveUpSec + 2 * Math.Max(0, c.LastWaterAlong - c.ShoreAlong))
            {
                FFLog.Village(home, FFLog.Cat.Trade, "{0}'s caravan could not get across the water and packed its rafts up.", home.Name);
                EndCrossing(c);
                c.NoRaftsUntil = now + 600;
                c.StuckFor = 181;
                c.BestProgress = c.Progress + 32;   // only real headway clears the stuck mark
                return;
            }

            try { TickRafts(c, home, live, now); }
            catch (Exception ex)
            {
                FFLog.Info(FFLog.Cat.Trade, "Caravan {0}'s crossing failed and was called off: {1}", c.Id, ex.Message);
                EndCrossing(c);
                c.NoRaftsUntil = now + 600;
                return;
            }

            if (c.RaftIds.Count == 0)
            {
                bool lostAny = c.Rafts < c.RaftsBeforeCrossing || c.Seating.Count > 0;
                double landedAt = c.LandedAt;
                EndCrossing(c);
                c.CrossedPast = Math.Min(c.LastWaterAlong, landedAt);
                c.CrossedLeg = c.Leg;
                c.NoRaftsUntil = now + (lostAny ? 600 : 20);
                c.BestProgress = -1;
                c.StuckFor = 0;
            }
        }

        private void TickRafts(Caravan c, Village home, List<FFVillager> live, double now)
        {
            foreach (long id in c.RaftIds.ToList())
            {
                Entity raft = RaftById(id);
                if (raft == null)
                {
                    // Broken, burnt or taken: a kit lost. Its people get to the bank as they can.
                    c.RaftIds.Remove(id);
                    c.Rafts = Math.Max(0, c.Rafts - 1);
                    FFLog.Village(home, FFLog.Cat.Trade, "{0}'s caravan lost a raft on the water.", home.Name);
                    foreach (var kv in c.Seating.Where(s => s.Value.Raft == id).ToList())
                    {
                        c.Seating.Remove(kv.Key);
                        if (sapi.World.GetEntityById(kv.Key) is FFVillager m)
                        {
                            if (m.MountedOn?.Passenger == m && m.MountedOn.Entity?.EntityId == id) m.TryUnmount();
                            m.LeaveStaleMount();
                            m.StowOar();
                        }
                    }
                    continue;
                }

                var crew = c.Seating.Where(s => s.Value.Raft == id).ToList();
                var alive = crew.Where(s => sapi.World.GetEntityById(s.Key) is FFVillager m && m.Alive && c.MemberById(s.Key) != null).ToList();
                foreach (var gone in crew.Except(alive)) c.Seating.Remove(gone.Key);
                if (alive.Count == 0) { PackRaft(c, id); continue; }

                // The paddler is gone: whoever is left paddles.
                if (!alive.Any(s => s.Value.Seat == 0))
                {
                    var next = alive[0];
                    c.Seating[next.Key] = (id, 0);
                    if (sapi.World.GetEntityById(next.Key) is FFVillager p && Aboard(p, id)) p.HoldOar(new ItemStack(OarItem(WoodOf(home))));
                }

                if (!RaftManned(c, id))
                {
                    // Held at the bank until everyone for it is aboard.
                    if (c.RaftAnchor.TryGetValue(id, out Vec3d anchor))
                    {
                        raft.Pos.X = anchor.X;
                        raft.Pos.Z = anchor.Z;
                        raft.Pos.Motion.X = raft.Pos.Motion.Z = 0;
                    }
                    continue;
                }
                c.RaftAnchor.Remove(id);

                // A paddler pulled away by something else (a fight) leaves the controls as they were.
                if (!c.SteeredAt.TryGetValue(id, out double steered) || now - steered > 1)
                    foreach (IMountableSeat s in raft.GetBehavior<EntityBehaviorSeatable>()?.Seats ?? Array.Empty<IMountableSeat>())
                        s.Controls.Forward = s.Controls.Backward = s.Controls.Left = s.Controls.Right = false;

                // Landed: past where it was put in, with ground straight ahead, and stopped against it or
                // at the last water. Land to the side (a bank, an islet) is not the far shore.
                double along = c.Project(raft.Pos.X, raft.Pos.Z);
                double launched = c.RaftLaunch.GetValueOrDefault(id, c.ShoreAlong);
                Vec3d here = raft.Pos.XYZ;
                if (!c.RaftStill.TryGetValue(id, out var still) || still.At.HorizontalSquareDistanceTo(here) > 0.25)
                    c.RaftStill[id] = (here, now);
                bool stopped = c.RaftStill.TryGetValue(id, out still) && now - still.Since > 4;
                bool atShore = along >= launched + 2 && LandAhead(c, raft, along);
                if (atShore) c.RaftAtShore.Add(id); else c.RaftAtShore.Remove(id);
                if (atShore && (stopped || along >= c.LastWaterAlong)) Land(c, id, raft, along);   // only with a bank to step onto
            }

            // Anyone seated still ashore: step aboard once they have walked to it.
            foreach (FFVillager e in live)
            {
                if (!c.Seating.TryGetValue(e.EntityId, out var seat) || Aboard(e, seat.Raft)) continue;
                // The paddler boards first, so the raft takes its orders from them.
                if (seat.Seat == 1 && c.Seating.Any(s => s.Value.Raft == seat.Raft && s.Value.Seat == 0
                        && sapi.World.GetEntityById(s.Key) is FFVillager d && d.Alive && !Aboard(d, seat.Raft))) continue;

                Entity raft = RaftById(seat.Raft);
                if (raft == null) continue;
                double dx = raft.Pos.X - e.Pos.X, dz = raft.Pos.Z - e.Pos.Z;
                if (dx * dx + dz * dz > BoardReach * BoardReach || Math.Abs(raft.Pos.Y - e.Pos.Y) > 3) continue;
                IMountableSeat s = FreeSeat(raft, seat.Seat);
                if (s == null) continue;
                e.CancelGoto();
                if (seat.Seat == 0) e.HoldOar(new ItemStack(OarItem(WoodOf(home))));
                if (!e.TryMount(s)) e.StowOar();
            }

        }

        /// <summary>The seat asked for if free, else any free seat on that raft.</summary>
        private static IMountableSeat FreeSeat(Entity raft, int want)
        {
            IMountableSeat s = SeatOf(raft, want);
            if (s != null && s.Passenger == null) return s;
            IMountableSeat[] seats = raft.GetBehavior<EntityBehaviorSeatable>()?.Seats;
            return seats?.FirstOrDefault(x => x.Passenger == null);
        }

        /// <summary>A raft at the far side: everyone off onto the bank, oar away, raft packed.</summary>
        private void Land(Caravan c, long id, Entity raft, double along)
        {
            Vec3d bank = BankAhead(c, raft, along);
            if (bank == null) return;   // deep water still ahead at this raft's offset: paddle on, or the give-up
            c.LandedAt = Math.Min(c.LandedAt, along);
            foreach (var kv in c.Seating.Where(s => s.Value.Raft == id).ToList())
            {
                c.Seating.Remove(kv.Key);
                if (sapi.World.GetEntityById(kv.Key) is not FFVillager m || m.MountedOn?.Entity != raft) continue;
                // Off onto the bank ahead, not the nearest dry block, which may be the side they came from.
                IMountableSeat seat = m.MountedOn;
                seat.DoTeleportOnUnmount = false;
                try { m.TryUnmount(); } finally { seat.DoTeleportOnUnmount = true; }
                m.StowOar();
                m.TeleportTo(bank);
            }
            PackRaft(c, id);
        }

        /// <summary>The raft's sideways offset from the route line at this point.</summary>
        private static void OffsetOf(Caravan c, Entity raft, double along, out double ox, out double oz)
        {
            c.PointAt(along, out double rx, out double rz);
            ox = raft.Pos.X - rx; oz = raft.Pos.Z - rz;
        }

        /// <summary>Dry ground one to three blocks straight on along the route from the raft.</summary>
        private bool LandAhead(Caravan c, Entity raft, double along) => BankAhead(c, raft, along, 3) != null;

        private Vec3d BankAhead(Caravan c, Entity raft, double along, double reach = 4)
        {
            OffsetOf(c, raft, along, out double ox, out double oz);
            for (double a = along + 1; a <= along + reach; a += 0.5)
            {
                c.PointAt(a, out double x, out double z);
                int ix = (int)Math.Floor(x + ox), iz = (int)Math.Floor(z + oz);
                if (!IsLoadedAt(ix, iz) || WaterTop(ix, iz, out _) != int.MinValue) continue;
                int y = Ground.StandableIn(sapi.World.BlockAccessor, ix, iz);
                if (y > 0 && Math.Abs(y - raft.Pos.Y) <= 3) return new Vec3d(ix + 0.5, y, iz + 0.5);
            }
            return null;
        }

        /// <summary>Riders off and oars away, then the raft out of the world. The kit stays on the record.</summary>
        private void PackRaft(Caravan c, long id)
        {
            Entity raft = sapi.World.GetEntityById(id);
            if (raft != null) Unseat(raft);
            if (raft != null && raft.Alive) sapi.World.DespawnEntity(raft, new EntityDespawnData { Reason = EnumDespawnReason.Removed });
            c.RaftIds.Remove(id);
            c.RaftAnchor.Remove(id);
            c.RaftStill.Remove(id);
            c.RaftAtShore.Remove(id);
            c.RaftLaunch.Remove(id);
            c.SteeredAt.Remove(id);
        }

        private static void Unseat(Entity raft)
        {
            IMountableSeat[] seats = raft.GetBehavior<EntityBehaviorSeatable>()?.Seats;
            if (seats == null) return;
            foreach (IMountableSeat s in seats)
                if (s.Passenger is EntityAgent rider)
                {
                    rider.TryUnmount();
                    (rider as FFVillager)?.StowOar();
                }
        }

        /// <summary>Everyone off, oars away, every raft packed up. Safe to call when not crossing.</summary>
        private void EndCrossing(Caravan c)
        {
            foreach (long id in c.RaftIds.ToList()) PackRaft(c, id);
            foreach (CaravanMember m in c.Members)
            {
                if (sapi.World.GetEntityById(m.EntityId) is not FFVillager e || !e.Alive) continue;
                if (e.MountedOn?.Entity?.WatchedAttributes.GetLong(AttrCaravanRaft, 0) is long t && t != 0) e.TryUnmount();
                e.StowOar();
            }
            c.RaftIds.Clear();
            c.Seating.Clear();
            c.RaftAnchor.Clear();
            c.RaftStill.Clear();
            c.RaftAtShore.Clear();
            c.RaftLaunch.Clear();
            c.SteeredAt.Clear();
            c.Crossing = false;
        }

        /// <summary>
        /// On load. A caravan raft no crossing is using: left behind, so its riders get off and
        /// it is removed. A villager sitting on a raft their caravan is not using (the engine
        /// keeps MountedOn set when a saved mount is refused): off it, oar away.
        /// </summary>
        private void CheckCaravanRaft(Entity e)
        {
            long cid = e.WatchedAttributes.GetLong(AttrCaravanRaft, 0);
            if (cid == 0) return;
            long id = e.EntityId;
            sapi.Event.RegisterCallback(dt =>
            {
                if (!e.Alive || sapi.World.GetEntityById(id) != e || caravans.Any(c => c.Crossing && c.RaftIds.Contains(id))) return;
                Unseat(e);
                sapi.World.DespawnEntity(e, new EntityDespawnData { Reason = EnumDespawnReason.Removed });
            }, 1);
        }

        /// <summary>For a villager appearing: off any caravan raft they have no part in.</summary>
        private void CheckRaftRider(FFVillager v)
        {
            if (v.MountedOn == null && !v.HoldingOar && !v.WatchedAttributes.HasAttribute("mountedOn")) return;
            long id = v.EntityId;
            sapi.Event.RegisterCallback(dt =>
            {
                if (!v.Alive || sapi.World.GetEntityById(id) != v) return;
                if (CrossingRole(v, out _, out _)) return;
                v.LeaveStaleMount();
                IMountableSeat on = v.MountedOn;
                if (on != null && (on.Entity == null || !on.Entity.Alive || on.Entity.WatchedAttributes.GetLong(AttrCaravanRaft, 0) != 0)) v.TryUnmount();
                v.StowOar();
            }, 1);
        }

        private bool MayBoard(FFVillager v, Entity raft)
        {
            long cid = raft.WatchedAttributes.GetLong(AttrCaravanRaft, 0);
            Caravan c = caravans.FirstOrDefault(x => x.Id == cid);
            return c != null && c.Crossing && v.CaravanId == cid && c.RaftIds.Contains(raft.EntityId) && c.Seating.ContainsKey(v.EntityId);
        }

        // --- for the walking task ----------------------------------------------------------

        /// <summary>
        /// A member's part in a crossing: the raft they are seated on and whether they paddle
        /// it. False when their caravan is not crossing or they have no seat in it.
        /// </summary>
        public bool CrossingRole(FFVillager v, out Entity raft, out bool paddles)
        {
            raft = null; paddles = false;
            if (v == null || v.CaravanId == 0) return false;
            Caravan c = caravans.FirstOrDefault(x => x.Id == v.CaravanId);
            if (c == null || !c.Crossing || !c.Seating.TryGetValue(v.EntityId, out var seat)) return false;
            raft = RaftById(seat.Raft);
            if (raft == null) return false;
            paddles = seat.Seat == 0 && Aboard(v, seat.Raft);
            return true;
        }

        /// <summary>Where a member still ashore walks to board: the bank nearest their raft.</summary>
        public BlockPos BoardingSpot(FFVillager v, Entity raft)
        {
            Caravan c = caravans.FirstOrDefault(x => x.Id == v.CaravanId);
            if (c == null) return null;
            // Back along the route from the raft to the first dry column.
            double along = c.Project(raft.Pos.X, raft.Pos.Z);

            c.PointAt(along, out double rx, out double rz);
            double offX = raft.Pos.X - rx, offZ = raft.Pos.Z - rz;
            for (double a = along; a >= along - 8; a -= 0.5)
            {
                c.PointAt(a, out double x, out double z);
                x += offX; z += offZ;
                int ix = (int)Math.Floor(x), iz = (int)Math.Floor(z);
                if (!IsLoadedAt(ix, iz)) continue;
                if (DeepAt(x, z, out _)) continue;
                int y = Ground.StandableIn(sapi.World.BlockAccessor, ix, iz);
                if (y > 0) return new BlockPos(ix, y, iz, 0);
            }
            return null;
        }

        /// <summary>
        /// Sets the paddler's seat controls toward the far shore. Called every AI tick by the
        /// paddler's own caravan task. Holds still until all of the raft's people are aboard
        /// and once it is at the bank. The raft goes along minus its view vector; which way
        /// "left" turns it is found by trying, not assumed.
        /// </summary>
        public void SteerRaft(FFVillager driver)
        {
            if (driver?.MountedOn is not IMountableSeat seat) return;
            EntityControls ctl = seat.Controls;
            ctl.Forward = ctl.Backward = ctl.Left = ctl.Right = false;
            Caravan c = caravans.FirstOrDefault(x => x.Id == driver.CaravanId);
            Entity raft = seat.Entity;
            if (c == null || !c.Crossing || raft == null) return;
            c.SteeredAt[raft.EntityId] = Now;
            if (c.RaftAtShore.Contains(raft.EntityId) || !RaftManned(c, raft.EntityId)) return;

            c.PointAt(c.LastWaterAlong + 1, out double tx, out double tz);
            double dx = tx - raft.Pos.X, dz = tz - raft.Pos.Z;
            double dl = Math.Sqrt(dx * dx + dz * dz);
            if (dl < 1) return;
            dx /= dl; dz /= dl;

            double Err(float yaw)
            {
                EntityPos p = raft.Pos.Copy();
                p.Yaw = yaw;
                Vec3f v = p.GetViewVector();
                double fx = -v.X, fz = -v.Z, fl = Math.Sqrt(fx * fx + fz * fz);
                if (fl < 1e-6) return Math.PI;
                return Math.Acos(Math.Clamp((fx * dx + fz * dz) / fl, -1, 1));
            }

            double err = Err(raft.Pos.Yaw);
            bool turnLeft = Err(raft.Pos.Yaw + 0.05f) < err;
            ctl.Left = err > 0.12 && turnLeft;
            ctl.Right = err > 0.12 && !turnLeft;
            ctl.Forward = err < 1.0;
        }
    }

    /// <summary>
    /// Caravan rafts and the engine. A raft tagged with a caravan id seats only members of
    /// that caravan (on the server, only while it is crossing with that raft and has a seat
    /// for them), and its physics run on the server like any unridden boat, since no rider
    /// of it has a client to run them. Untagged boats are left to the game.
    /// </summary>
    public static class CaravanRaftSeatPatch
    {
        public static bool CanMountPrefix(EntityRideableSeat __instance, EntityAgent entityAgent, ref bool __result)
        {
            Entity raft = __instance?.Entity;
            long raftOf = raft?.WatchedAttributes?.GetLong(VillageRegistry.AttrCaravanRaft, 0) ?? 0;
            if (raftOf == 0) return true;
            if (entityAgent is not FFVillager v || v.WatchedAttributes.GetLong("ffCaravan", 0) != raftOf) __result = false;
            else if (raft.World.Side == EnumAppSide.Server) __result = VillageRegistry.ServerMayBoard?.Invoke(v, raft) ?? false;
            else __result = true;   // the client follows the server's seating
            return false;
        }

        public static bool IsBeingControlledPrefix(IMountable mountable, ref bool __result)
        {
            if ((mountable?.OnEntity?.WatchedAttributes?.GetLong(VillageRegistry.AttrCaravanRaft, 0) ?? 0) == 0) return true;
            __result = false;
            return false;
        }

        private static bool Tagged(Entity e) => (e?.WatchedAttributes?.GetLong(VillageRegistry.AttrCaravanRaft, 0) ?? 0) != 0;

        /// <summary>No picking a caravan raft up and nothing put into it: players leave it alone.</summary>
        public static bool OnInteractPrefix(Entity __instance, EntityAgent byEntity) => !(Tagged(__instance) && byEntity is EntityPlayer);

        /// <summary>No breaking a caravan raft down for its logs and rope.</summary>
        public static bool DeconstructPrefix(EntitySelection entitySel) => !Tagged(entitySel?.Entity);

        public static void Apply(Harmony harmony)
        {
            var interact = AccessTools.Method(typeof(EntityBoat), nameof(EntityBoat.OnInteract));
            if (interact != null) harmony.Patch(interact, prefix: new HarmonyMethod(typeof(CaravanRaftSeatPatch), nameof(OnInteractPrefix)));
            foreach (string m in new[] { "OnHeldInteractStart", "OnHeldInteractStep", "OnHeldInteractStop" })
            {
                var d = AccessTools.Method(typeof(CollectibleBehaviorEntityDeconstructTool), m);
                if (d != null) harmony.Patch(d, prefix: new HarmonyMethod(typeof(CaravanRaftSeatPatch), nameof(DeconstructPrefix)));
            }
            var canMount = AccessTools.Method(typeof(EntityRideableSeat), nameof(EntityRideableSeat.CanMount));
            if (canMount != null) harmony.Patch(canMount, prefix: new HarmonyMethod(typeof(CaravanRaftSeatPatch), nameof(CanMountPrefix)));
            var controlled = AccessTools.Method(typeof(MountableUtil), nameof(MountableUtil.IsBeingControlled));
            if (controlled != null) harmony.Patch(controlled, prefix: new HarmonyMethod(typeof(CaravanRaftSeatPatch), nameof(IsBeingControlledPrefix)));
        }
    }
}

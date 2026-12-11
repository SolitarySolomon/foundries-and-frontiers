using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The test build's self-check (Logging.TestBuild). Once a game hour, for every loaded
    /// village, a list of things that should never be true, each written to the log when it
    /// first becomes true and again when it stops (FFLog.Audit, lines starting AUDIT). Meant
    /// for a world that is simply played: the log says what went wrong and when, without
    /// anybody having to notice it in game.
    ///
    /// Each check reads; none of them fixes anything. A check that throws is itself written
    /// as an AUDIT line rather than stopping the others.
    /// </summary>
    public partial class VillageRegistry
    {
        private readonly Dictionary<long, double> auditedAtHour = new Dictionary<long, double>();

        /// <summary>Per build site: what it looked like, and the game day it last changed.</summary>
        private readonly Dictionary<(long, int), (string look, double since)> siteSeen = new Dictionary<(long, int), (string, double)>();

        /// <summary>Per village and trade: the game day a trade was first seen without its station.</summary>
        private readonly Dictionary<(long, EnumTrade), double> stationlessSince = new Dictionary<(long, EnumTrade), double>();

        private void AuditVillage(Village v, bool observed)
        {
            if (!FFConfig.Current.Logging.TestBuild || !observed || v == null) return;
            double hour = sapi.World.Calendar.TotalHours;
            if (auditedAtHour.TryGetValue(v.Id, out double last) && hour - last < 1 && hour >= last) return;
            // A gap (the village unloaded, the player away) is time nothing could happen in:
            // the stall and station clocks start again rather than count it.
            if (last > 0 && (hour - last > 1.5 || hour < last)) ForgetClocks(v.Id);
            auditedAtHour[v.Id] = hour;

            Check(v, "ledger", () => AuditLedger(v));
            Check(v, "food lots", () => AuditFood(v));
            Check(v, "stores", () => AuditStoresKeyed(v));
            Check(v, "members", () => AuditMembersKeyed(v));
            Check(v, "storehouse", () => AuditStorehouseKeyed(v));
            Check(v, "tier", () => AuditTierKeyed(v));
            // Short rations are designed play; hungry with a day's food in the store is not.
            float food = v.Ledger.Get(EnumVillageResource.Food), daily = DailyFood(v);
            FFLog.Audit(v, "hunger", v.HungryDays >= 1 && daily > 0 && food >= daily
                ? "hungry " + v.HungryDays + " day(s) with " + food.ToString("0.#") + " food in the store against " + daily.ToString("0.#") + " a day" : null,
                "hungry with food");
            AuditSites(v);
            AuditStations(v);
        }

        private void ForgetClocks(long villageId)
        {
            foreach (var k in new List<(long, int)>(siteSeen.Keys)) if (k.Item1 == villageId) siteSeen.Remove(k);
            foreach (var k in new List<(long, EnumTrade)>(stationlessSince.Keys)) if (k.Item1 == villageId) stationlessSince.Remove(k);
        }

        /// <summary>A check whose answer is (key, text): the key is what is compared, the text what is written.</summary>
        private void Check(Village v, string name, Func<(string key, string text)?> check)
        {
            (string key, string text)? r;
            try { r = check(); }
            catch (Exception e) { r = ("threw " + e.GetType().Name, "the check itself threw " + e.GetType().Name + ": " + e.Message); }
            FFLog.Audit(v, name, r?.text, r?.key);
        }

        private static (string, string)? AuditLedger(Village v)
        {
            var bad = new List<string>();
            var keys = new List<string>();
            foreach (EnumVillageResource r in VillageResources.All)
            {
                float have = v.Ledger.Get(r);
                if (!float.IsFinite(have)) { bad.Add(r + " is " + have); keys.Add(r + " nan"); }
                else if (have < -0.01f) { bad.Add(r + " is negative (" + have.ToString("0.##") + ")"); keys.Add(r + " neg"); }
            }
            if (!float.IsFinite(v.Salt) || v.Salt < -0.01f) { bad.Add("salt is " + v.Salt); keys.Add("salt"); }
            return bad.Count == 0 ? null : (string.Join(",", keys), string.Join("; ", bad));
        }

        private static (string, string)? AuditFood(Village v)
        {
            if (!FFConfig.Current.Preserving.Spoil) return null;
            float stock = v.Ledger.Get(EnumVillageResource.Food);
            float lots = v.Ledger.FoodLotsRaw(out int count, out int bad);
            var p = new List<string>();
            var keys = new List<string>();
            if (bad > 0) { p.Add(bad + " lot(s) with an impossible amount or age"); keys.Add("bad lots"); }
            // The lots are squared up before every use, so a gap here is one opened since the
            // last food movement: a path that moved the pool without the lots.
            float tol = Math.Max(0.5f, stock * 0.001f);
            if (Math.Abs(lots - stock) > tol && count > 0) { p.Add("lots add to " + lots.ToString("0.#") + " but the pool is " + stock.ToString("0.#")); keys.Add("mismatch"); }
            if (count > 150) { p.Add(count + " lots, over the cap"); keys.Add("too many lots"); }
            float sealedFood = v.Ledger.SealedFood();
            float room = v.Crocks * FFConfig.Current.Preserving.CrockHolds;
            if (sealedFood > room + 0.5f) { p.Add(sealedFood.ToString("0.#") + " food sealed but crocks hold only " + room.ToString("0.#")); keys.Add("over crocks"); }
            return p.Count == 0 ? null : (string.Join(",", keys), string.Join("; ", p));
        }

        private static (string, string)? Keyed(string text)
            => text == null ? null : (System.Text.RegularExpressions.Regex.Replace(text, "[0-9.]+", "#"), text);

        private (string, string)? AuditStoresKeyed(Village v) => Keyed(AuditStores(v));
        private (string, string)? AuditMembersKeyed(Village v) => Keyed(AuditMembers(v));
        private (string, string)? AuditStorehouseKeyed(Village v) => Keyed(AuditStorehouse(v));
        private (string, string)? AuditTierKeyed(Village v) => Keyed(AuditTier(v));

        private string AuditStores(Village v)
        {
            var p = new List<string>();
            int badClothes = 0, badArmour = 0;
            if (v.ClothesStore != null) foreach (string s in v.ClothesStore) if (Decode(s) == null) badClothes++;
            if (v.ArmourStore != null) foreach (string s in v.ArmourStore) if (Decode(s) == null) badArmour++;
            if (badClothes > 0) p.Add(badClothes + " clothes store entr(ies) that do not decode");
            if (badArmour > 0) p.Add(badArmour + " armour store entr(ies) that do not decode");
            if ((v.ArmourStore?.Count ?? 0) > FFConfig.Current.Guards.ArmourStoreCap + 1) p.Add("armour store holds " + v.ArmourStore.Count + ", over its cap");
            return p.Count == 0 ? null : string.Join("; ", p);
        }

        private string AuditMembers(Village v)
        {
            var p = new List<string>();
            var seen = new HashSet<long>();
            int dupes = 0;
            foreach (long id in v.MemberIds) if (!seen.Add(id)) dupes++;
            if (dupes > 0) p.Add(dupes + " duplicate member id(s)");
            int wrongVillage = 0, dead = 0;
            var names = new List<string>();
            foreach (long id in v.MemberIds)
            {
                if (sapi.World.GetEntityById(id) is not FFVillager m) continue;
                if (!m.Alive) { dead++; names.Add(m.LogName + " dead"); }
                else if (m.VillageId != v.Id) { wrongVillage++; names.Add(m.LogName + " thinks it belongs to #" + m.VillageId); }
            }
            if (dead > 0) p.Add(dead + " dead villager(s) still on the roster");
            if (wrongVillage > 0) p.Add(wrongVillage + " member(s) whose own record names another village");
            if (names.Count > 0) p.Add(string.Join(", ", names.GetRange(0, Math.Min(5, names.Count))));
            return p.Count == 0 ? null : string.Join("; ", p);
        }

        private string AuditStorehouse(Village v)
        {
            if (!v.HasStorehouse) return null;
            var pos = new BlockPos(v.StorehouseX, v.StorehouseY, v.StorehouseZ, 0);
            if (sapi.World.BlockAccessor.GetChunkAtBlockPos(pos) == null) return null;
            if (sapi.World.BlockAccessor.GetBlockEntity(pos) is BlockEntityStorehouse) return null;
            Block b = sapi.World.BlockAccessor.GetBlock(pos);
            return "the record says the storehouse is at " + pos.X + "," + pos.Y + "," + pos.Z + " but that is " + (b?.Code?.ToShortString() ?? "nothing");
        }

        private string AuditTier(Village v)
        {
            var culture = sapi.ModLoader.GetModSystem<CultureSystem>()?.Get(v.CultureCode);
            if (culture != null && culture.MaxTier > 0 && v.Tier > culture.MaxTier)
                return "tier " + v.Tier + " is above the culture's cap of " + culture.MaxTier;
            return null;
        }

        /// <summary>A building whose state and progress have not moved in two game days.</summary>
        private void AuditSites(Village v)
        {
            double day = sapi.World.Calendar.TotalDays;
            var stalled = new List<string>();
            var ids = new List<string>();
            foreach (VillageBuildSite s in v.BuildSites)
            {
                var key = (v.Id, s.Id);
                // Waiting is a queue: a poor village's next building waiting on materials is normal.
                if (s.State == EnumBuildState.Done || s.State == EnumBuildState.Abandoned || s.State == EnumBuildState.Waiting) { siteSeen.Remove(key); continue; }
                string look = s.State + "|" + s.Placed + "|" + s.Holdup;
                if (!siteSeen.TryGetValue(key, out var was) || was.look != look) { siteSeen[key] = (look, day); continue; }
                if (day - was.since >= 2) ids.Add(s.Id.ToString());
                if (day - was.since >= 2)
                    stalled.Add(s.PlanCode + " #" + s.Id + " " + s.State.ToString().ToLowerInvariant() + " at " + s.Placed + "/" + s.Total
                                + " for " + (day - was.since).ToString("0.#") + " days" + (string.IsNullOrEmpty(s.Holdup) ? "" : " (" + s.Holdup + ")"));
            }
            FFLog.Audit(v, "stalled builds", stalled.Count == 0 ? null : string.Join("; ", stalled), string.Join(",", ids));
        }

        /// <summary>A trade with workers and, for a day, no station of its own to work at and none being built.</summary>
        private void AuditStations(Village v)
        {
            double day = sapi.World.Calendar.TotalDays;
            var counts = new Dictionary<EnumTrade, int>();
            foreach (FFVillager m in LoadedMembers(v.Id))
                if (m != null && m.Alive && !m.IsChild) counts[m.Trade] = (counts.TryGetValue(m.Trade, out int n) ? n : 0) + 1;
            var lacking = new List<string>();
            var lackingKeys = new List<string>();
            foreach (EnumTrade t in new[] { EnumTrade.Smith, EnumTrade.Healer, EnumTrade.Clothier, EnumTrade.Tanner, EnumTrade.Preserver })
            {
                var key = (v.Id, t);
                bool has = counts.ContainsKey(t)
                    && (t == EnumTrade.Smith ? SmithStation(v) != null || SmithAnvilStanding(v) != null : WorkshopStations(v, t, loadedOnly: false).Count > 0);
                bool building = false;
                foreach (VillageBuildSite s in v.BuildSites)
                {
                    if (s.State == EnumBuildState.Done || s.State == EnumBuildState.Abandoned) continue;
                    if (Buildings?.Get(s.PlanCode)?.Manifest?.Houses == t) { building = true; break; }
                }
                if (!counts.ContainsKey(t) || has || building) { stationlessSince.Remove(key); continue; }
                if (!stationlessSince.TryGetValue(key, out double since)) { stationlessSince[key] = day; continue; }
                // Three days: a trade the labour plan has just filled waits on the planner to site
                // its workshop, which housing can outrank.
                if (day - since >= 3) lackingKeys.Add(t.ToString());
                if (day - since >= 3)
                    lacking.Add(counts[t] + " " + FFVillager.TradeLabel(t) + "(s) for " + (day - since).ToString("0.#") + " days with no station and none going up");
            }
            FFLog.Audit(v, "trades without a station", lacking.Count == 0 ? null : string.Join("; ", lacking), string.Join(",", lackingKeys));
        }
    }
}

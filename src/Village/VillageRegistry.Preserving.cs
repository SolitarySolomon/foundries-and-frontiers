using System;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Food that spoils, and the preserver (E8). The ledger's food is held in lots that age
    /// at the game's perish rates (VillageLedger.Food); this side runs the clock and the
    /// preserver's work.
    ///
    /// **The clock.** Food ages only while the storehouse is loaded, the same as everything
    /// else a village does: an unloaded village is not simulated. The rate is the
    /// storehouse's own (BlockEntityStorehouse.PerishRate), so the season, and a storehouse
    /// in a cool, dark, stone room, slow it exactly as they would for a player's chest there.
    /// A village with no storehouse building keeps its stores in the open: the game's
    /// formula at the outdoor temperature, as a room with no walls.
    ///
    /// **The preserver** makes crocks (clay, priced from the store table) and seals food in
    /// them, which then ages at the sealed crock's rate. Food is sealed only when the village
    /// will not eat it before it rots, judged from what it eats a day and the rate now:
    /// sealing what will be eaten next week saves nothing and costs the fat. Each crock is
    /// sealed with Preserving.SealantPerCrock of food, standing for the fat or beeswax the
    /// game takes. Crocks come back to use as the sealed food is eaten.
    /// </summary>
    public partial class VillageRegistry
    {
        /// <summary>The perish rate for this village's stores now, or a negative number if it cannot be read.</summary>
        public float StoresPerishRate(Village v)
        {
            if (v == null) return -1f;
            var ba = sapi.World.BlockAccessor;
            if (v.HasStorehouse)
            {
                var pos = new BlockPos(v.StorehouseX, v.StorehouseY, v.StorehouseZ, 0);
                if (ba.GetChunkAtBlockPos(pos) == null) return -1f;
                if (ba.GetBlockEntity(pos) is BlockEntityStorehouse be) return WorldPerish(be.PerishRate());
            }
            // In the open: the game's formula with no room, at the temperature where the stores are.
            var at = new BlockPos(v.HasStorehouse ? v.StorehouseX : v.CentreX, sapi.World.SeaLevel, v.HasStorehouse ? v.StorehouseZ : v.CentreZ, 0);
            if (ba.GetChunkAtBlockPos(new BlockPos(at.X, Math.Max(1, v.CentreY), at.Z, 0)) == null) return -1f;
            // GetClimateAt in this mode substitutes 4 degrees for an unloaded region rather than
            // returning null, so the chunk test above is what makes the reading real.
            ClimateCondition c = ba.GetClimateAt(at, EnumGetClimateMode.ForSuppliedDate_TemperatureOnly, sapi.World.Calendar.TotalDays);
            if (c == null || !float.IsFinite(c.Temperature)) return -1f;
            // Open air, as the game reckons a room that is all sky: the sun's warmth on top of
            // the air's, 0.6 a light level above 11 (InWorldContainer.GetPerishRate, no small room,
            // many exits: 0.1 + 0.5 x skylight share of one).
            int light = ba.GetLightLevel(new BlockPos(at.X, Math.Max(1, v.CentreY + 1), at.Z, 0), EnumLightLevelType.OnlySunLight);
            float t = c.Temperature + Math.Clamp(light - 11, 0, 10) * 0.6f;
            return WorldPerish(Math.Max(0.1f, Math.Min(2.4f, (float)Math.Pow(3.0, t / 19f - 1.2) - 0.1f)));
        }

        /// <summary>
        /// The world's own spoilage setting on top (GlobalConstants.PerishSpeedModifier, the
        /// world config the game multiplies every perish rate by). Negative stays negative.
        /// </summary>
        private static float WorldPerish(float rate)
            => rate < 0 ? rate : rate * Math.Max(0f, Vintagestory.API.Config.GlobalConstants.PerishSpeedModifier);

        /// <summary>Ages the village's food by the game hours since it was last aged, while it is loaded.</summary>
        private void AgeVillageFood(Village v, bool observed)
        {
            double now = sapi.World.Calendar.TotalHours;
            if (!FFConfig.Current.Preserving.Spoil || !observed) { v.FoodAgedHour = now; return; }
            float rate = StoresPerishRate(v);
            // Unreadable (part of the storehouse room unloaded): put off, not dropped. The game
            // skips the update and catches the whole gap up on the next one (InWorldContainer.
            // OnTick, UpdateAndGetTransitionStatesNative); the 48 h cap below bounds it.
            if (v.Ledger.RawMeat() > 0.01f) v.LastMeatDay = (int)sapi.World.Calendar.TotalDays;
            if (rate < 0) return;
            // Zero: the world's spoilage is off, and nothing ever spoils.
            if (rate == 0) { v.FoodAgedHour = now; return; }
            if (v.FoodAgedHour < 0 || v.FoodAgedHour > now) { v.FoodAgedHour = now; return; }
            float hours = (float)Math.Min(now - v.FoodAgedHour, 48.0);
            if (hours < 0.25f) return;
            v.FoodAgedHour = now;
            float lost = v.Ledger.AgeFood(hours, rate, FFConfig.Current.Preserving.SealedRate);
            if (lost > 0.01f)
            {
                RefreshStorehouse(v);
                // To the file only: every quarter hour would push the real events out of the day log.
                FFLog.Verbose(FFLog.Cat.Ledger, "{0}: {1:0.#} food rotted over {2:0.#} h at rate {3:0.00}.", v.Name, lost, hours, rate);
            }
        }

        public float FoodAtRisk(Village v, out float rate) => FoodAtRisk(v, out rate, null);

        /// <summary>
        /// Food that will rot before the village gets to it: every lot in the order it is eaten
        /// (soonest to rot first, sealed ones at the crock's rate), each against how long it
        /// lasts at the rate now. Zero when nobody eats or the rate cannot be read.
        /// </summary>
        /// <param name="sealable">If given, filled with the unsealed lots at risk that are worth sealing (a day's life left at the rate now), soonest to rot first, and how much of each.</param>
        public float FoodAtRisk(Village v, out float rate, System.Collections.Generic.List<(FoodBatch lot, float amount)> sealable)
        {
            rate = StoresPerishRate(v);
            float perHour = DailyFood(v) / 24f;
            if (v == null || rate <= 0 || perHour <= 0) return 0f;
            var lots = new System.Collections.Generic.List<FoodBatch>(v.Ledger.FoodBatches);
            lots.Sort((a, b) => a.RotHours.CompareTo(b.RotHours));
            float before = 0, risk = 0, minLeft = 24f * rate;
            foreach (FoodBatch b in lots)
            {
                if (b.Perishes)
                {
                    float rotsIn = b.RotHours / rate;             // game hours
                    float reachedIn = before / perHour;           // game hours until eating gets to it
                    float at = reachedIn > rotsIn ? b.Amount
                        : reachedIn + b.Amount / perHour > rotsIn ? b.Amount - (rotsIn - reachedIn) * perHour : 0f;
                    risk += at;
                    // A crock wants a day's life left, since sealing only slows it; raw meat is
                    // cured or smoked to a fresh life, so it only has to last the hour of work.
                    float need = b.Meat ? rate : minLeft;
                    if (sealable != null && at > 0.01f && !b.Sealed && b.HoursLeft >= need) sealable.Add((b, at));
                }
                before += b.Amount;
            }
            return Math.Max(0f, risk);
        }

        /// <summary>At-risk food that sealing would save now.</summary>
        private float SealableAtRisk(Village v, out System.Collections.Generic.List<(FoodBatch lot, float amount)> lots)
        {
            var all = new System.Collections.Generic.List<(FoodBatch lot, float amount)>();
            FoodAtRisk(v, out float rate, all);
            // For a crock: a day's life left (meat is let in with less, for the curing house),
            // and no raw meat while a curing house stands to take it.
            bool curingHouse = FFConfig.Current.Preserving.Cure && CuringHouseStanding(v);
            lots = new System.Collections.Generic.List<(FoodBatch, float)>();
            float s = 0;
            foreach (var l in all)
            {
                if (l.lot.HoursLeft < 24f * rate || (curingHouse && l.lot.Meat)) continue;
                lots.Add(l);
                s += l.amount;
            }
            return s;
        }

        private int CrocksInUse(Village v)
        {
            float sealedFood = v.Ledger.SealedFood();
            return (int)Math.Ceiling(sealedFood / Math.Max(0.5f, FFConfig.Current.Preserving.CrockHolds) - 1e-4);
        }

        private int CrocksLeftToday(Village v)
        {
            int today = (int)sapi.World.Calendar.TotalDays;
            if (v.PreserveDay != today) { v.PreserveDay = today; v.CrocksToday = 0; v.CuresToday = 0; }
            int makers = 0;
            foreach (FFVillager m in LoadedMembers(v.Id))
                if (m != null && m.Alive && m.Trade == EnumTrade.Preserver && !m.IsChild && !m.IsLeaving) makers++;
            return Math.Max(0, makers * FFConfig.Current.Preserving.CrocksPerDayPerPreserver - v.CrocksToday);
        }

        /// <summary>A crock as the store would price it: the first fired colour the game has.</summary>
        private ItemStack CrockStack()
        {
            Block b = sapi.World.GetBlock(new AssetLocation("game:crock-blue-fired"));
            return b == null || b.Id == 0 ? null : new ItemStack(b);
        }

        private float CrockClay()
        {
            ItemStack s = CrockStack();
            var table = sapi.ModLoader.GetModSystem<ResourceTable>();
            if (s == null || table == null) return -1f;
            if (table.Classify(s) != EnumVillageResource.Clay) return -1f;
            float p = table.ValueOf(s, 1f);
            return float.IsFinite(p) && p > 0 ? p : -1f;
        }

        public enum PreserveJob { None, MakeCrock, Seal, Cure, Smoke }

        /// <summary>What the preserver should do next: seal food that would rot, or make a crock to seal it in.</summary>
        /// <param name="curing">False at a barrel outside the curing house: only crock work there.</param>
        public PreserveJob NextPreserveJob(Village v, bool curing = true)
        {
            var cfg = FFConfig.Current.Preserving;
            if (v == null || !cfg.Spoil || CrocksLeftToday(v) <= 0) return PreserveJob.None;
            // Raw meat first: it rots in a day and a half, and cured or smoked it keeps for months.
            PreserveJob cure = curing ? NextCuringJob(v) : PreserveJob.None;
            if (cure != PreserveJob.None) return cure;
            // Worth a crock: at least half of one that would otherwise rot, and can be sealed.
            if (SealableAtRisk(v, out _) < cfg.CrockHolds * 0.5f) return PreserveJob.None;
            if (v.Crocks - CrocksInUse(v) > 0)
                return v.Ledger.CanAfford(EnumVillageResource.Food, cfg.SealantPerCrock) ? PreserveJob.Seal : PreserveJob.None;
            if (v.Crocks >= cfg.MaxCrocks) return PreserveJob.None;
            float clay = CrockClay();
            return clay > 0 && v.Ledger.CanAfford(EnumVillageResource.Clay, clay) ? PreserveJob.MakeCrock : PreserveJob.None;
        }

        /// <summary>Does one crock's work, re-checking everything. Reports what happened.</summary>
        public bool DoPreserveJob(Village v, PreserveJob job, out string outcome, bool curing = true)
        {
            var cfg = FFConfig.Current.Preserving;
            outcome = "nothing wanted";
            if (v == null || job == PreserveJob.None || CrocksLeftToday(v) <= 0) { outcome = "has done their crocks for today"; return false; }
            if (job != NextPreserveJob(v, curing)) { outcome = "the stores changed"; return false; }
            if (job == PreserveJob.Cure || job == PreserveJob.Smoke) return DoCuringJob(v, job, out outcome);
            if (job == PreserveJob.MakeCrock)
            {
                float clay = CrockClay();
                if (clay <= 0 || !v.Ledger.Withdraw(EnumVillageResource.Clay, clay)) { outcome = "no clay for a crock"; return false; }
                v.Crocks++;
                v.CrocksToday++;
                RefreshStorehouse(v);
                outcome = "made a crock for " + clay.ToString("0.#") + " clay (" + v.Crocks + " now)";
                return true;
            }
            // The sealant first: it is food, and taking it after would eat into what was sealed.
            if (!v.Ledger.Withdraw(EnumVillageResource.Food, cfg.SealantPerCrock)) { outcome = "no fat to seal with"; return false; }
            // The lots that would rot, soonest first, only as much of each as is at risk.
            SealableAtRisk(v, out var lots);
            float sealedNow = 0;
            // With a curing house, raw meat is for it: sealed in a crock it could never be cured.
            bool curingHouse = FFConfig.Current.Preserving.Cure && CuringHouseStanding(v);
            foreach (var l in lots)
            {
                if (curingHouse && l.lot.Meat) continue;
                if (sealedNow >= cfg.CrockHolds - 1e-4f) break;
                sealedNow += v.Ledger.SealPart(l.lot, Math.Min(l.amount, cfg.CrockHolds - sealedNow));
            }
            if (sealedNow <= 0.01f)
            {
                v.Ledger.Refund(EnumVillageResource.Food, cfg.SealantPerCrock);
                outcome = "nothing left that keeps long enough to seal";
                return false;
            }
            v.CrocksToday++;
            RefreshStorehouse(v);
            outcome = "sealed " + sealedNow.ToString("0.#") + " food in a crock";
            return true;
        }
    }
}

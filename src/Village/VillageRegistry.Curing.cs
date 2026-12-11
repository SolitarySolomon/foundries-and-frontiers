using System;
using System.Collections.Generic;
using Vintagestory.API.Common;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The curing house (E8, Corey: salt curing and a smokehouse for villages without salt,
    /// one building). Raw meat in the store lasts a day and a half; the preserver at the
    /// curing house turns it into meat that keeps.
    ///
    /// - With salt, cured by the game's own barrel recipe (ResourceTable.Curing): salt per
    ///   meat and the cured item's shelf life are the game's (two salt a meat, a year fresh in
    ///   vanilla). The 480 sealed hours are not waited out: a batch is the day's work.
    /// - Without, smoked over firewood. The game has no smoking, so the smoked life and the
    ///   wood it takes are authored (Preserving.SmokedFreshHours, WoodPerSmoked).
    ///
    /// Salt is the village's own store (Village.Salt), filled from halite: anything brought
    /// in that the game would grind into salt (halite stone gives two at the quern) is taken
    /// as that salt, and salt itself as salt. A quarry or mine on halite is how a village
    /// gets it.
    /// </summary>
    public partial class VillageRegistry
    {
        /// <summary>The manifest's "provides" for the curing house.</summary>
        public const string ProvidesCuring = "curing";

        private float saltPerFood = -2f;

        /// <summary>Salt per unit of meat food, from the recipe's salt per meat and what one raw meat is worth to the store. -1 if it cannot be read.</summary>
        private float SaltPerFood()
        {
            if (saltPerFood > -2f) return saltPerFood;
            var table = sapi.ModLoader.GetModSystem<ResourceTable>();
            ResourceTable.CuringRecipe c = table?.Curing;
            if (c == null) return -1f;   // not cached: the recipes may not be read yet
            saltPerFood = -1f;
            foreach (string raw in c.RawCodes)
            {
                Item item = sapi.World.GetItem(new AssetLocation("game", raw));
                if (item == null) continue;
                float worth = table.ValueOf(new ItemStack(item), 1f);
                if (!(worth > 0) || float.IsInfinity(worth)) continue;
                saltPerFood = c.SaltPerMeat / worth;
                if (raw == "redmeat-raw") break;
            }
            return saltPerFood;
        }

        /// <summary>A finished curing house in the village.</summary>
        public bool CuringHouseStanding(Village v) => CuringHouse(v, standingOnly: true);

        private bool CuringHouse(Village v, bool standingOnly)
        {
            BuildingCatalogue catalogue = Buildings;
            if (v == null || catalogue == null) return false;
            foreach (VillageBuildSite s in v.BuildSites)
            {
                if (standingOnly ? s.State != EnumBuildState.Done : !s.IsOpen && s.State != EnumBuildState.Done) continue;
                if (string.Equals(catalogue.Get(s.PlanCode)?.Manifest?.Provides, ProvidesCuring, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>What a curing house is worth to the planner today, and why.</summary>
        private int CuringDemand(Village v, LabourPlan labour, out string why)
        {
            var cfg = FFConfig.Current.Preserving;
            if (!cfg.Spoil || !cfg.Cure) { why = "curing is off"; return 0; }
            if (CuringHouse(v, standingOnly: false)) { why = "it has one, or one is going up"; return 0; }
            if (labour.CountOf(EnumTrade.Preserver) == 0 && labour.TargetOf(EnumTrade.Preserver) == 0) { why = "no preserver to work it"; return 0; }
            if (v.LastMeatDay == int.MinValue || Today - v.LastMeatDay > 9) { why = "no raw meat has come in lately"; return 0; }
            why = "raw meat comes in and rots in a day or two";
            return WantedTradeDemand;
        }

        /// <summary>
        /// Takes a carried stack as salt if it is salt or grinds to it, while the store has
        /// room. True if it took it; the caller takes it from the villager's hands.
        /// </summary>
        private bool TryTakeAsSalt(Village v, ItemStack stack, out string outcome)
        {
            outcome = null;
            var cfg = FFConfig.Current.Preserving;
            // Only for a village that can use it: halite quarried with no curing house to
            // salt meat in is stone, as before, not a store of salt nobody will spend.
            if (v == null || stack?.Collectible == null || !cfg.Cure || !cfg.Spoil || v.Salt >= cfg.SaltCap) return false;
            if (!CuringHouse(v, standingOnly: false)) return false;
            CollectibleObject c = stack.Collectible;
            int perItem = 0;
            if (c.Code?.Domain == "game" && c.Code.Path == "salt") perItem = 1;
            else
            {
                ItemStack ground = c.GrindingProps?.GroundStack?.ResolvedItemstack;
                if (ground?.Collectible?.Code?.Domain == "game" && ground.Collectible.Code.Path == "salt") perItem = ground.StackSize;
            }
            if (perItem <= 0) return false;
            // A whole stack is taken or none: what is carried is one stack and the hands are
            // emptied after. Under the cap a stack may run past it by at most one stack.
            int items = stack.StackSize;
            float got = perItem * items;
            v.Salt += got;
            outcome = items + "x " + stack.GetName() + " into salt (+" + got.ToString("0.#") + "), "
                    + v.Name + " now holds " + v.Salt.ToString("0.#") + " salt.";
            FFLog.VillageVerbose(v, FFLog.Cat.Ledger, "{0}: {1}", v.Name, outcome);
            return true;
        }

        /// <summary>
        /// Raw meat that will rot before the village eats it, lot by lot, soonest first, and
        /// how much of each: the same reckoning the crocks use. Meat eaten tomorrow is left
        /// alone, or a herder's daily cull burned a day's wood for nothing.
        /// </summary>
        private List<(FoodBatch lot, float amount)> MeatAtRisk(Village v, out float total)
        {
            var risk = new List<(FoodBatch, float)>();
            FoodAtRisk(v, out _, risk);
            var meat = new List<(FoodBatch lot, float amount)>();
            total = 0;
            foreach (var r in risk) if (r.Item1.Meat) { meat.Add(r); total += r.Item2; }
            return meat;
        }

        /// <summary>Curing batches left today: at most half the preservers' day, so the crocks keep the rest.</summary>
        private int CuringSlotsLeft(Village v)
        {
            int left = CrocksLeftToday(v);           // also rolls the day over
            int total = left + v.CrocksToday;
            return Math.Max(0, Math.Min(left, (total + 1) / 2 - v.CuresToday));
        }

        /// <summary>The curing house's stations: Preserver barrels inside a finished curing house.</summary>
        public List<Vintagestory.API.MathTools.BlockPos> CuringStations(Village v)
            => WorkshopStations(v, EnumTrade.Preserver, provides: ProvidesCuring);

        /// <summary>Curing or smoking worth doing now, or None: the curing house stands, there is meat, and salt or wood for it.</summary>
        private PreserveJob NextCuringJob(Village v)
        {
            var cfg = FFConfig.Current.Preserving;
            if (!cfg.Cure || !CuringHouseStanding(v) || CuringSlotsLeft(v) <= 0) return PreserveJob.None;
            MeatAtRisk(v, out float meat);
            if (meat < Math.Max(0.5f, cfg.CureBatch * 0.25f)) return PreserveJob.None;
            float spf = SaltPerFood();
            float batch = Math.Min(meat, cfg.CureBatch);
            if (spf > 0 && CuredLife().HasValue && v.Salt >= spf * Math.Min(batch, 1f)) return PreserveJob.Cure;
            if (v.Ledger.CanAfford(EnumVillageResource.Wood, batch * cfg.WoodPerSmoked)) return PreserveJob.Smoke;
            return PreserveJob.None;
        }

        private (float fresh, float trans)? CuredLife()
        {
            var table = sapi.ModLoader.GetModSystem<ResourceTable>();
            string code = table?.Curing?.CuredCode;
            var life = code == null ? null : table.PerishHoursOf(code);
            return life.HasValue && life.Value.fresh >= 0 ? life : null;
        }

        /// <summary>One batch at the curing house. Reports what happened.</summary>
        private bool DoCuringJob(Village v, PreserveJob job, out string outcome)
        {
            var cfg = FFConfig.Current.Preserving;
            var atRisk = MeatAtRisk(v, out float meat);
            float batch = Math.Min(meat, cfg.CureBatch);
            if (batch <= 0.01f) { outcome = "no raw meat left"; return false; }

            float fresh, trans, salt = 0, wood = 0;
            if (job == PreserveJob.Cure)
            {
                float spf = SaltPerFood();
                var life = CuredLife();
                if (spf <= 0 || !life.HasValue) { outcome = "the game's curing recipe cannot be read"; return false; }
                batch = Math.Min(batch, v.Salt / spf);
                if (batch <= 0.01f) { outcome = "no salt"; return false; }
                fresh = life.Value.fresh; trans = life.Value.trans;
            }
            else
            {
                wood = batch * cfg.WoodPerSmoked;
                if (wood > 0 && !v.Ledger.Withdraw(EnumVillageResource.Wood, wood)) { outcome = "no firewood to smoke with"; return false; }
                fresh = cfg.SmokedFreshHours; trans = cfg.SmokedTransHours;
            }

            float done = 0;
            foreach (var r in atRisk)
            {
                if (done >= batch - 1e-4f) break;
                done += v.Ledger.CurePart(r.lot, Math.Min(r.amount, batch - done), fresh, trans);
            }

            if (job == PreserveJob.Cure)
            {
                salt = done * SaltPerFood();
                v.Salt = Math.Max(0f, v.Salt - salt);
            }
            else if (wood > 0 && done < batch - 1e-4f)
            {
                // Paid for a batch, smoked less: the rest of the wood goes back.
                float back = wood * (1f - done / batch);
                if (back > 0.001f) v.Ledger.Refund(EnumVillageResource.Wood, back);
                wood -= back;
            }

            if (done <= 0.01f) { outcome = "nothing left to cure"; return false; }
            v.CrocksToday++;
            v.CuresToday++;
            RefreshStorehouse(v);
            outcome = job == PreserveJob.Cure
                ? "salt-cured " + done.ToString("0.#") + " meat for " + salt.ToString("0.#") + " salt (" + v.Salt.ToString("0.#") + " left)"
                : "smoked " + done.ToString("0.#") + " meat over " + wood.ToString("0.#") + " wood";
            FFLog.Village(v, FFLog.Cat.Work, "{0}: {1}.", v.Name, outcome);
            return true;
        }
    }
}

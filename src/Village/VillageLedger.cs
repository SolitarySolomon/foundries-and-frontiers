using System;
using Newtonsoft.Json;

namespace FoundriesFrontiers
{
    /// <summary>
    /// A village's balance sheet: what it has, and what it has actually been earning.
    ///
    /// The important rule here, and the reason this class guards its own fields, is that
    /// <b>flow is measured, never granted</b>. Nothing may write a daily rate directly.
    /// The only way a number moves is a real deposit or a real withdrawal, and the daily
    /// figures are the sum of what happened. Fast-forward simulates an unloaded village
    /// from these rates, so the moment anything is allowed to invent a rate, a village
    /// left alone starts earning resources nobody ever carried anywhere.
    ///
    /// Stored as arrays indexed by EnumVillageResource. Compact in save data, and adding
    /// a seventh pool later just makes the arrays longer.
    /// </summary>
    public partial class VillageLedger
    {
        /// <summary>How many days of measured history the flow average runs over.</summary>
        public const int HistoryDays = 7;

        [JsonProperty] private float[] stock = new float[VillageResources.Count];

        /// <summary>Deposited so far today, per resource.</summary>
        [JsonProperty] private float[] inToday = new float[VillageResources.Count];

        /// <summary>Withdrawn or consumed so far today, per resource.</summary>
        [JsonProperty] private float[] outToday = new float[VillageResources.Count];

        /// <summary>
        /// Net movement per resource for each of the last few days, newest last.
        /// A jagged array rather than a ring buffer because it is written once a day and
        /// read by a human in the debug output, and clarity is worth more than the cycles.
        /// </summary>
        [JsonProperty] private System.Collections.Generic.List<float[]> history =
            new System.Collections.Generic.List<float[]>();

        /// <summary>Total ever deposited, per resource. Never decreases. For the record.</summary>
        [JsonProperty] private float[] lifetimeIn = new float[VillageResources.Count];

        /// <summary>
        /// Samples taken today, and how many of them found the village loaded.
        ///
        /// This exists because a day nobody could produce during is not evidence that the
        /// village produces nothing. Without it, a settlement left alone files a week of
        /// zero days, reads as dead, and is then simulated forward at the rate it was
        /// never given a chance to earn. Only days the village was actually running for
        /// are allowed into the measured history.
        /// </summary>
        [JsonProperty] private int samplesToday;
        [JsonProperty] private int observedSamplesToday;

        /// <summary>How many observed days have ever been filed. Drives confidence.</summary>
        [JsonProperty] private int observedDaysEver;

        /// <summary>
        /// The last thing actually carried in for each pool.
        ///
        /// Pools are abstract numbers, but the storehouse has to show the player real
        /// items on real shelves. Remembering what villagers last brought in means a
        /// timber village's wood row is stacked with the logs they felled rather than
        /// with whatever generic placeholder the config happened to name.
        /// </summary>
        [JsonProperty] private string[] lastItemCode = new string[VillageResources.Count];

        /// <summary>
        /// What Withdraw let a pool off, per pool, and has not yet been kept back.
        ///
        /// Withdraw accepts a pool up to <see cref="Epsilon"/> short and takes what is
        /// there, so a withdrawal can move a hair less than it was asked for. Every
        /// caller refunds the figure it asked for, not the figure that moved, so a
        /// refund used to hand back up to 0.01 more than was ever taken. Remembering the
        /// difference lets Refund keep it, which makes a withdrawal followed by its
        /// refund exactly neutral. Saved, so a restart between the two does not lose it.
        /// </summary>
        [JsonProperty] private float[] forgiven = new float[VillageResources.Count];

        // --- reading ---------------------------------------------------------------

        public float Get(EnumVillageResource r) => At(stock, r);

        public float DepositedToday(EnumVillageResource r) => At(inToday, r);

        public float SpentToday(EnumVillageResource r) => At(outToday, r);

        public float LifetimeDeposited(EnumVillageResource r) => At(lifetimeIn, r);

        /// <summary>Ignored on save: it is just the history length, and writing it twice
        /// only makes the save data bigger and easier to contradict itself.</summary>
        [JsonIgnore] public int DaysRecorded => history.Count;

        /// <summary>Observed days ever filed, across the village's whole life.</summary>
        [JsonIgnore] public int ObservedDaysEver => observedDaysEver;

        /// <summary>
        /// How far today has been watched, 0 to 1. Sampled rather than timed, because the
        /// day clock ticks at a steady real-time interval and the ratio of ticks that
        /// found the village loaded is the fraction of the day it was live for.
        /// </summary>
        [JsonIgnore]
        public float ObservedFractionToday => samplesToday == 0 ? 0 : observedSamplesToday / (float)samplesToday;

        /// <summary>
        /// How much the measured flow is worth trusting, 0 to 1. One observed day is a
        /// hint; a full week is evidence. Fast-forward blends the measured rate toward a
        /// per-tier default in proportion to this, so a village seen once for an hour is
        /// not simulated forward on an hour's worth of luck.
        /// </summary>
        [JsonIgnore]
        public float FlowConfidence => ConfidenceIn(EnumVillageResource.Food);

        /// <summary>
        /// How much the measured flow for one pool is worth trusting, 0 to 1.
        ///
        /// Counted per pool rather than off the history length, because a row filed
        /// before a pool existed covers every pool but that one. Counting it anyway is
        /// how a newly added resource came to read as a fully trusted zero for a week
        /// after an update.
        /// </summary>
        public float ConfidenceIn(EnumVillageResource r) => Math.Min(1f, DaysMeasured(r) / (float)HistoryDays);

        /// <summary>Measured days in the history that cover this pool.</summary>
        public int DaysMeasured(EnumVillageResource r)
        {
            int i = (int)r;
            int covering = 0;
            foreach (float[] day in history)
            {
                if (day != null && i < day.Length) covering++;
            }
            return covering;
        }

        /// <summary>
        /// Average net movement per day over the recorded history. Positive means the
        /// village is accumulating, negative means it is eating into its stores.
        ///
        /// Returns 0 with no history rather than guessing, because a village that has
        /// existed for half a day has no trend and pretending otherwise is how a brand
        /// new settlement talks itself into a famine response.
        /// </summary>
        public float DailyFlow(EnumVillageResource r)
        {
            if (history.Count == 0) return 0;

            int i = (int)r;
            float sum = 0;
            int counted = 0;
            foreach (float[] day in history)
            {
                if (day == null || i >= day.Length) continue;
                sum += day[i];
                counted++;
            }
            return counted == 0 ? 0 : sum / counted;
        }

        /// <summary>
        /// How many days the current stock lasts at the current burn rate, or -1 when
        /// the pool is not shrinking. The number the starvation check reads.
        /// </summary>
        public float DaysOfStockLeft(EnumVillageResource r)
        {
            float flow = DailyFlow(r);
            if (flow >= -0.0001f) return -1;
            return Get(r) / -flow;
        }

        /// <summary>
        /// How far short of a cost a pool may be and still count as covering it.
        ///
        /// Pools are running float sums of quarter and half values, so a row emptied in
        /// one action can sit a few ulps under what was put in. Without a tolerance that
        /// residue made an exact withdrawal fail and fall into the "was short" warning,
        /// whose whole job is to say something is genuinely out of step. Scaled with the
        /// stock because float error is: a single float's spacing at ten thousand is
        /// about a thousandth.
        ///
        /// The floor is 0.01 because that is where BuildingCatalogue.Shortfall stops
        /// listing a pool as short. Anything tighter leaves a band where the payment is
        /// refused and the holdup explaining why reads "short nothing". Callers that
        /// check affordability should ask CanAfford rather than compare Get themselves,
        /// so the two can never disagree.
        /// </summary>
        public const float Epsilon = 0.01f;

        private static float ToleranceAt(float stock) => Math.Max(Epsilon, Math.Abs(stock) * 1e-6f);

        /// <summary>A real, positive quantity: not zero, negative, NaN or infinite.</summary>
        private static bool IsAmount(float amount) => amount > 0 && !float.IsInfinity(amount);

        /// <summary>
        /// Whether the pool covers this cost. A cost of exactly zero is covered. A
        /// negative or non-finite cost is a caller's mistake and is refused, never
        /// answered yes, because yes to a cost that cannot be paid is a job done free
        /// while the code reads as though it was paid for.
        /// </summary>
        public bool CanAfford(EnumVillageResource r, float amount)
        {
            if (amount == 0) return true;
            if (!IsAmount(amount)) return false;
            float have = Get(r);
            return have + ToleranceAt(have) >= amount;
        }

        // --- writing ---------------------------------------------------------------

        /// <summary>
        /// Credits the pool. This is the only way resources enter a village, and it is
        /// called when a villager physically puts something down, not on a timer.
        /// </summary>
        public void Deposit(EnumVillageResource r, float amount, string itemCode = null)
        {
            // Not just "amount <= 0": NaN fails every comparison, so it slipped past that
            // test and would have poisoned the pool, the day's flow and the lifetime total
            // for good.
            if (!IsAmount(amount)) return;
            int i = (int)r;
            Grow();
            if (r == EnumVillageResource.Food) { SquareFood(); AddFood(amount, itemCode); }
            stock[i] += amount;
            inToday[i] += amount;
            lifetimeIn[i] += amount;
            if (!string.IsNullOrEmpty(itemCode)) lastItemCode[i] = itemCode;
        }

        /// <summary>The item code the storehouse should show for this pool, or null.</summary>
        public string DisplayItemCode(EnumVillageResource r)
        {
            Grow();
            return lastItemCode[(int)r];
        }

        /// <summary>
        /// Spends from the pool if there is enough, and reports whether there was.
        ///
        /// Returns false rather than going negative on purpose: a builder who cannot
        /// draw materials must stall visibly at a half finished building, which is the
        /// rule the whole economy rests on.
        ///
        /// A cost of exactly zero is paid by taking nothing, and says so: a job that
        /// costs nothing has been paid for. A negative or non-finite amount is refused.
        /// It used to answer yes and move nothing, so a job asking for a negative cost
        /// ran free while every caller read it as having paid.
        /// </summary>
        public bool Withdraw(EnumVillageResource r, float amount)
        {
            if (amount == 0) return true;
            if (!IsAmount(amount)) return false;
            int i = (int)r;
            Grow();
            if (stock[i] + ToleranceAt(stock[i]) < amount) return false;

            // Within the tolerance the pool may be a hair under the amount. Take what is
            // there rather than leave a negative residue that no later deposit explains.
            float taken = Math.Min(stock[i], amount);
            if (r == EnumVillageResource.Food) { SquareFood(); TakeFood(taken); }
            stock[i] -= taken;
            outToday[i] += taken;
            if (taken < amount) forgiven[i] += amount - taken;
            return true;
        }

        /// <summary>
        /// Puts back something that was withdrawn for a job that then did not happen.
        ///
        /// This is not a deposit and must never be one. A deposit is a claim that somebody
        /// carried something home, and it feeds the measured flow that fast-forward runs
        /// on. Booking a refund as income would have a village that repeatedly fails to
        /// sow a field reporting a rising food yield, which is precisely the invented rate
        /// this whole class exists to make impossible. So the stock comes back and the
        /// spending is unwound, and nothing else moves.
        /// </summary>
        /// <remarks>
        /// A refund never returns more than was taken. Whatever Withdraw let the pool off
        /// under its tolerance that day is kept back out of the next refund to the same pool,
        /// because callers refund the cost they asked for, not the slightly smaller
        /// amount that actually left the pool.
        /// </remarks>
        public void Refund(EnumVillageResource r, float amount)
        {
            if (!IsAmount(amount)) return;
            int i = (int)r;
            Grow();

            float keptBack = Math.Min(amount, Math.Max(0, forgiven[i]));
            forgiven[i] -= keptBack;
            float back = amount - keptBack;
            if (!(back > 0)) return;

            if (r == EnumVillageResource.Food) { SquareFood(); RestoreFood(back); }
            stock[i] += back;
            outToday[i] = Math.Max(0, outToday[i] - back);
        }

        /// <summary>
        /// Spends as much as is available and reports how much that was. For consumption,
        /// where a village short of food eats what it has rather than refusing to eat.
        /// </summary>
        public float WithdrawUpTo(EnumVillageResource r, float amount)
        {
            if (!IsAmount(amount)) return 0;
            int i = (int)r;
            Grow();
            float taken = Math.Max(0, Math.Min(stock[i], amount));
            // Consumption is never refunded; forgetting the take keeps a later refund from restoring a meal.
            if (r == EnumVillageResource.Food) { SquareFood(); TakeFood(taken); lastTaken.Clear(); }
            stock[i] -= taken;
            outToday[i] += taken;
            return taken;
        }

        /// <summary>
        /// Notes whether the village was loaded at this moment. Called by the day clock
        /// on every tick, whether or not the date has changed.
        /// </summary>
        public void NoteObservation(bool observed)
        {
            samplesToday++;
            if (observed) observedSamplesToday++;
        }

        /// <summary>
        /// Closes the day and starts fresh counters.
        ///
        /// The day only enters the measured history if the village was actually running
        /// for it. An unwatched day is not a day of zero production, it is a day with no
        /// measurement, and the difference is the whole reason this class can be trusted.
        /// </summary>
        public void RollDay(bool observed)
        {
            Grow();

            var net = new float[VillageResources.Count];
            for (int i = 0; i < VillageResources.Count; i++)
            {
                net[i] = inToday[i] - outToday[i];
                inToday[i] = 0;
                outToday[i] = 0;

                // A tolerance shortfall is held against a refund for the same job, which
                // comes the same day or not at all in practice. Carried for ever it piled up
                // from withdrawals nobody refunded and docked unrelated refunds days later.
                forgiven[i] = 0;
            }

            samplesToday = 0;
            observedSamplesToday = 0;
            RollFoodDay();

            if (!observed) return;

            observedDaysEver++;
            history.Add(net);
            while (history.Count > HistoryDays) history.RemoveAt(0);
        }

        /// <summary>
        /// Sets a pool outright. Only for the founding kit and for developer commands:
        /// nothing in the simulation may call this, because it writes stock without any
        /// corresponding work having happened.
        /// </summary>
        public void SetDirectly(EnumVillageResource r, float amount)
        {
            Grow();
            stock[(int)r] = float.IsFinite(amount) ? Math.Max(0, amount) : 0;
            if (r == EnumVillageResource.Food) food?.Clear();   // squared up as a lot of the default life
        }

        // --- housekeeping ----------------------------------------------------------

        private static float At(float[] arr, EnumVillageResource r)
        {
            int i = (int)r;
            return arr != null && i < arr.Length ? arr[i] : 0;
        }

        /// <summary>
        /// Brings arrays up to the current pool count. A save written before a resource
        /// was added has shorter arrays, and the missing pools should read as empty
        /// rather than as an index out of range on load.
        /// </summary>
        public void Grow()
        {
            stock = Resize(stock);
            inToday = Resize(inToday);
            outToday = Resize(outToday);
            lifetimeIn = Resize(lifetimeIn);
            forgiven = Resize(forgiven);

            // History rows are deliberately NOT padded.
            //
            // A row filed before a pool existed has nothing to say about that pool, and
            // padding it with a zero turns "no data" into a measured zero. That is worse
            // than the problem it was meant to fix: DailyFlow would then report a
            // confident 0 per day for the new pool, fast-forward would blend toward
            // nothing, and the starvation check could never fire for it. Short rows stay
            // short and every reader treats them as the absence of evidence they are.
            history ??= new System.Collections.Generic.List<float[]>();

            if (lastItemCode == null || lastItemCode.Length != VillageResources.Count)
            {
                var grown = new string[VillageResources.Count];
                if (lastItemCode != null)
                {
                    Array.Copy(lastItemCode, grown, Math.Min(lastItemCode.Length, grown.Length));
                }
                lastItemCode = grown;
            }
        }

        private static float[] Resize(float[] arr)
        {
            if (arr != null && arr.Length == VillageResources.Count) return arr;
            var grown = new float[VillageResources.Count];
            if (arr != null) Array.Copy(arr, grown, Math.Min(arr.Length, grown.Length));
            return grown;
        }

        /// <summary>One line per pool: stock, today's movement, and the measured trend.</summary>
        public string Describe()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("           stock     today      /day");
            foreach (EnumVillageResource r in VillageResources.All)
            {
                float flow = DailyFlow(r);
                string today = (DepositedToday(r) - SpentToday(r)).ToString("+0.#;-0.#;0");
                sb.AppendLine(
                    r.ToString().ToLowerInvariant().PadRight(8)
                    + Get(r).ToString("0.#").PadLeft(8)
                    + today.PadLeft(10)
                    + flow.ToString("+0.#;-0.#;0").PadLeft(10));
            }
            sb.Append(history.Count == 0
                ? "No observed day recorded yet, so every trend reads 0."
                : "Trend averaged over " + history.Count + " observed day(s), confidence "
                  + FlowConfidence.ToString("0.00") + ". " + observedDaysEver + " observed in total.");
            return sb.ToString();
        }
    }
}

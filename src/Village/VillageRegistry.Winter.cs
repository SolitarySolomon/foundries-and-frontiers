using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>What the coming year looks like for crops at a village.</summary>
    public sealed class WinterOutlook
    {
        /// <summary>False when the world would not answer (unloaded ground): every other field is then meaningless.</summary>
        public bool Measured;
        /// <summary>The year's average growth chance, 0 to 1: the share of a summer's harvest a field gives over a year.</summary>
        public float MeanGrowth = 1f;
        /// <summary>Days until the next lean spell starts; 0 when the village is in one; -1 when there is none in the year.</summary>
        public int LeanStartsIn = -1;
        /// <summary>Days the next (or current, from today) lean spell lasts.</summary>
        public int LeanDays;
        /// <summary>Every day of the year is lean: there is no growing season to plan around.</summary>
        public bool AlwaysLean;

        public string Describe()
        {
            if (!Measured) return "not measured (the ground is not loaded)";
            string g = "crops grow at " + (MeanGrowth * 100).ToString("0") + "% of a summer's rate over the year";
            if (AlwaysLean) return g + "; every day is lean";
            if (LeanStartsIn < 0) return g + "; no lean spell";
            if (LeanStartsIn == 0) return g + "; in a lean spell, " + LeanDays + " more day(s)";
            return g + "; a lean spell of " + LeanDays + " day(s) starts in " + LeanStartsIn;
        }
    }

    /// <summary>
    /// Planning for the lean season (E8, finished). Two things change:
    ///
    /// - Fields are sized for the year rather than the summer: PeopleFedPerField is what a
    ///   field gives while it grows, and the year's average growth chance, read from the
    ///   climate at the village, is how much of the year it does.
    ///   The farmers' share rises with it all year (taken from the foragers first), since
    ///   hands put on the fields only in the weeks before a winter grow nothing in time.
    /// - A village that sees a lean spell coming and expects to reach it short (stores plus
    ///   the shrinking side of the measured flow, against the spell's food) lays in for it:
    ///   nobody new is taken until the spell starts or the stores in hand catch up.
    ///
    /// Moving farmers only helps before the spell: once nothing grows, a famine is what the
    /// stores and the preserver are for.
    /// </summary>
    public partial class VillageRegistry
    {
        private static FFConfig.WinterConfig WinterCfg => FFConfig.Current.Winter;

        private static readonly PerfTimer OutlookTimer = DevStats.Timer("winter.outlook");

        private readonly Dictionary<long, (int day, WinterOutlook outlook)> outlooks = new Dictionary<long, (int, WinterOutlook)>();

        /// <summary>The coming year at the village, measured once a game day (four climate reads a day of the year).</summary>
        public WinterOutlook OutlookFor(Village v)
        {
            if (v == null) return new WinterOutlook();
            int today = Today;
            bool haveOld = outlooks.TryGetValue(v.Id, out var had);
            if (haveOld && had.day == today && had.outlook.Measured) return had.outlook;
            long t0 = OutlookTimer.Begin();
            WinterOutlook o;
            try { o = MeasureOutlook(v.Centre, v.InLeanSpell); }
            finally { OutlookTimer.End(t0); }
            // Unloaded ground today: keep the last measured outlook rather than fall back to
            // none, or the field cap drops for a day and good fields are retired as surplus.
            if (!o.Measured && haveOld && had.outlook.Measured) return had.outlook;
            outlooks[v.Id] = (today, o);
            if (o.Measured) v.MeanGrowthSeen = o.MeanGrowth;
            if (o.Measured)
                FFLog.Verbose(FFLog.Cat.Plan, "{0}: winter outlook: {1}.", v.Name, o.Describe());
            return o;
        }

        private WinterOutlook MeasureOutlook(BlockPos pos, bool inLeanAlready)
        {
            var o = new WinterOutlook();
            IBlockAccessor ba = sapi.World.BlockAccessor;
            // ForSuppliedDate_TemperatureOnly answers an unloaded region with a flat 4 degrees
            // (see WorldCatalogue.TemperatureRange); WorldGenValues answers null.
            if (ba.GetClimateAt(pos, EnumGetClimateMode.WorldGenValues) == null) return o;

            int year = sapi.World.Calendar.DaysPerYear;
            float hpd = sapi.World.Calendar.HoursPerDay;
            if (year <= 0 || hpd <= 0) return o;

            FarmingConfig farm = sapi.ModLoader.GetModSystem<ModSystemFarming>()?.Config;
            float delay = farm?.DelayGrowthBelowTemperature ?? 10f;
            float loss = farm?.LossPerDegree ?? 0.1f;

            double day0 = Math.Floor(sapi.World.Calendar.TotalDays);
            var growth = new float[year];
            float sum = 0;
            for (int d = 0; d < year; d++)
            {
                float g = 0;
                int n = 0;
                for (int s = 0; s < 4; s++)
                {
                    ClimateCondition c = ba.GetClimateAt(pos, EnumGetClimateMode.ForSuppliedDate_TemperatureOnly, day0 + d + (2 + 6 * s) / 24.0);
                    if (c == null) continue;
                    g += GameMath.Clamp(1f + (c.Temperature - delay) * loss, 0f, 1f);
                    n++;
                }
                if (n == 0) return o;
                growth[d] = g / n;
                sum += growth[d];
            }

            o.Measured = true;
            o.MeanGrowth = sum / year;

            // The game adds day-to-day temperature noise of a degree or two, so an autumn
            // crosses the line back and forth for days. Judged on a week's running mean
            // (the year wraps), and a spell shorter than MinLeanDays is weather, not winter.
            int half = 3;
            var smooth = new float[year];
            for (int d = 0; d < year; d++)
            {
                float s = 0;
                for (int k = -half; k <= half; k++) s += growth[((d + k) % year + year) % year];
                smooth[d] = s / (2 * half + 1);
            }
            float lean = WinterCfg.LeanGrowth;
            int minLen = Math.Max(1, WinterCfg.MinLeanDays);
            // Runs of lean days, with a thaw shorter than MinLeanDays bridged so a mild week
            // mid-winter does not end the season and start it again.
            var runs = new List<(int s, int e)>();
            for (int d = 0; d < year; )
            {
                if (smooth[d] >= lean) { d++; continue; }
                int e = d;
                while (e < year && smooth[e] < lean) e++;
                if (runs.Count > 0 && d - runs[runs.Count - 1].e < minLen) runs[runs.Count - 1] = (runs[runs.Count - 1].s, e);
                else runs.Add((d, e));
                d = e;
            }
            int start = -1, len = 0;
            foreach (var r in runs)
            {
                // A short run today counts only as the tail of a winter already under way;
                // otherwise a cold snap in autumn would read as the season come and gone.
                if (r.e - r.s >= minLen || (r.s == 0 && inLeanAlready)) { start = r.s; len = r.e - r.s; break; }
            }
            if (start < 0) return o;
            o.LeanStartsIn = start;
            o.LeanDays = len;
            o.AlwaysLean = start == 0 && len == year;
            return o;
        }

        /// <summary>
        /// How many times the summer figure a village's fields have to be, for its fields to
        /// feed it across a year with a winter in it. 1 when unmeasured or planning is off.
        /// </summary>
        public float FieldMulForWinter(Village v)
        {
            if (!WinterCfg.Plan) return 1f;
            WinterOutlook o = OutlookFor(v);
            // Unmeasured since a restart: the last measured year, saved, so the field cap and
            // the farmers' share do not drop for as long as the centre stays unloaded.
            float mean = o.Measured ? o.MeanGrowth : v.MeanGrowthSeen;
            if (mean < 0 || (o.Measured && o.AlwaysLean)) return 1f;
            float cap = WinterCfg.MaxFieldMul;
            return GameMath.Clamp(1f / Math.Max(mean, 1f / cap), 1f, cap);
        }

        /// <summary>
        /// The farmers' labour share for the lean season: the row's share times the field
        /// multiplier, never past MaxFarmerShare, so the extra fields have hands all year
        /// rather than only in the weeks before a winter when it is too late to grow anything.
        /// </summary>
        public float FarmerShareForWinter(Village v, float share)
        {
            float mul = FieldMulForWinter(v);
            if (mul <= 1.001f) return share;
            return Math.Max(share, Math.Min(share * mul, WinterCfg.MaxFarmerShare));
        }

        /// <summary>The food the next lean spell eats, the stores expected when it starts, and whether that is short.</summary>
        private bool WinterShort(Village v, WinterOutlook o, out float reserve, out float expected)
        {
            reserve = 0; expected = 0;
            if (!WinterCfg.Plan || !o.Measured || o.AlwaysLean || o.LeanStartsIn <= 0 || o.LeanStartsIn > WinterCfg.LookaheadDays) return false;
            // A spell longer than the planning horizon is stocked for its first stretch only:
            // a near year-long winter is a reserve no village meets, and planning for it locked
            // newcomers out every year for nothing.
            reserve = DailyFood(v) * Math.Min(o.LeanDays, Math.Max(1, WinterCfg.MaxPlannedLeanDays)) * WinterCfg.Reserve;
            if (reserve <= 0) return false;
            float stock = v.Ledger.Get(EnumVillageResource.Food);
            // Only the shrinking side of the measured flow: harvests come in lumps, a week's
            // average with one in it overstates the run-up, and growth is falling by then
            // anyway. A village too new to have a flow is taken at its stores.
            expected = Math.Max(0f, stock + Math.Min(0f, v.Ledger.DailyFlow(EnumVillageResource.Food)) * o.LeanStartsIn);
            return expected + VillageLedger.Epsilon < reserve;
        }

        /// <summary>True while the village is laying in food for a winter it expects to be short for.</summary>
        public bool PreparingForWinter(Village v) => v != null && WinterCfg.Plan && v.WinterPrepFor != int.MinValue && v.WinterPrepFor > Today;

        /// <summary>
        /// The day pass: notice a winter coming, start or stop laying in for it, and log the
        /// spell's start and end with the stores against what it needs.
        /// </summary>
        private void PlanForWinter(Village v, bool observed)
        {
            if (v == null || !observed || !WinterCfg.Plan || v.MemberIds.Count == 0) return;
            WinterOutlook o = OutlookFor(v);
            if (!o.Measured) return;
            int today = Today;
            float stock = v.Ledger.Get(EnumVillageResource.Food);
            float daily = DailyFood(v);

            bool inLean = o.LeanStartsIn == 0 && !o.AlwaysLean;
            if (inLean != v.InLeanSpell)
            {
                v.InLeanSpell = inLean;
                if (inLean)
                {
                    float need = daily * o.LeanDays;
                    FFLog.Village(v, FFLog.Cat.People, "{0}: the lean season has come, {1} day(s) of it. {2:0.#} food in store against {3:0.#} it will eat{4}.",
                        v.Name, o.LeanDays, stock, need, stock + VillageLedger.Epsilon < need ? ", SHORT by " + (need - stock).ToString("0.#") : "");
                }
                else
                    FFLog.Village(v, FFLog.Cat.People, "{0}: the lean season is over, {1:0.#} food left in store.", v.Name, stock);
            }

            bool short_ = WinterShort(v, o, out float reserve, out float expected);
            bool was = PreparingForWinter(v);
            if (short_ && !was)
            {
                v.WinterPrepFor = today + o.LeanStartsIn;
                FFLog.Village(v, FFLog.Cat.People, "{0} is laying in for the winter: a lean spell of {1} day(s) starts in {2} and wants {3:0.#} food; it has {4:0.#} and expects {5:0.#} by then. No newcomers until it starts or the stores catch up.",
                    v.Name, o.LeanDays, o.LeanStartsIn, reserve, stock, expected);
            }
            else if (was && (inLean || o.LeanStartsIn < 0))
            {
                v.WinterPrepFor = int.MinValue;
            }
            else if (was && !short_ && reserve > 0 && stock >= reserve * 1.25f)
            {
                // Let go only on food in hand and a quarter over, never on a projection, so it
                // does not flip with a harvest coming in or going out of the week's flow.
                v.WinterPrepFor = int.MinValue;
                FFLog.Village(v, FFLog.Cat.People, "{0} has laid in enough for the winter: {1:0.#} food against {2:0.#}.", v.Name, stock, reserve);
            }
        }

        /// <summary>The winter readout line for /ff village people and the needs list.</summary>
        private string DescribeWinter(Village v)
        {
            if (!WinterCfg.Plan) return "planning off";
            WinterOutlook o = OutlookFor(v);
            string s = o.Describe();
            if (o.Measured)
            {
                float mul = FieldMulForWinter(v);
                if (mul > 1.001f) s += "; fields sized x" + mul.ToString("0.##") + " for it";
                if (WinterShort(v, o, out float reserve, out float expected))
                    s += "; expects " + expected.ToString("0.#") + " food at its start against " + reserve.ToString("0.#");
            }
            if (PreparingForWinter(v)) s += "; LAYING IN";
            return s;
        }
    }
}

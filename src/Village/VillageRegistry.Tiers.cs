using System;
using System.Collections.Generic;
using System.Text;
using Vintagestory.API.Common;

namespace FoundriesFrontiers
{
    /// <summary>One gate, checked against one village today: whether it is met, and each condition.</summary>
    public sealed class GateCheck
    {
        public int Tier;
        public bool Exists;
        public bool Met;
        public readonly List<(bool Ok, string Line)> Lines = new List<(bool, string)>();

        public void Add(bool ok, string line)
        {
            Lines.Add((ok, line));
            if (!ok) Met = false;
        }
    }

    /// <summary>
    /// Villages moving up and down the tiers on their own (BUILD_ORDER E1).
    ///
    /// Each tier has a gate (<see cref="FFConfig.TierConfig"/>): enough people, all of them
    /// in a bed, the tier's basic buildings standing, food coming in at least as fast as it
    /// is eaten over the measured week, and 70% of the finished buildings at the current
    /// tier or better. A village that meets the next tier's gate three loaded days running
    /// moves up. One that fails the gate of the tier it is at fourteen loaded days running
    /// drops back, and keeps the claim it had grown to, because its buildings stand on it.
    ///
    /// **Only loaded days count**, both ways: a day nobody watched is a day nobody saw the
    /// gate held or failed. Fast-forward (F1) decides what unwatched time is worth.
    ///
    /// The building standard is what stops a village climbing into a tier it has nothing
    /// for. 70% of its buildings at tier 2 before tier 3 means a culture with no tier 2
    /// buildings in the catalogue stops at tier 2, and starts climbing again the day those
    /// schematics ship, with no code change.
    /// </summary>
    public partial class VillageRegistry
    {
        private static FFConfig.TierConfig TierCfg => FFConfig.Current.Tiers;

        private readonly HashSet<string> warnedTierConfig = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private FFConfig.TierGate GateFor(int tier)
        {
            FFConfig.TierGate found = null;
            foreach (FFConfig.TierGate g in TierCfg.Gates)
            {
                if (g.Tier != tier) continue;
                if (found == null) { found = g; continue; }
                if (warnedTierConfig.Add("dup:" + tier))
                    sapi.Logger.Warning("[F&F] Tiers.Gates has more than one gate for tier {0}. The first is used.", tier);
            }
            return found;
        }

        /// <summary>The tier a village could grow into next, or -1 if none: the top, or its culture's cap.</summary>
        private int NextTier(Village v)
        {
            int next = v.Tier + 1;
            if (next > MaxTier) return -1;
            Culture culture = sapi.ModLoader.GetModSystem<CultureSystem>()?.Get(v.CultureCode);
            if (culture != null && culture.CapTier(next) <= v.Tier) return -1;
            return next;
        }

        /// <summary>Checks the gate into <paramref name="tier"/> against this village as it stands.</summary>
        /// <param name="toStay">
        /// Checking whether a village still deserves the tier it is at, rather than whether it
        /// has earned the next. The only difference is food: staying asks that nobody is
        /// hungry, moving up asks for a surplus. Every winter eats into the stores, and asking
        /// for a surplus to stay dropped every village a tier each winter.
        /// </param>
        public GateCheck CheckGate(Village v, int tier, bool toStay = false)
        {
            var check = new GateCheck { Tier = tier, Met = true };
            FFConfig.TierGate gate = GateFor(tier);
            if (v == null || gate == null)
            {
                check.Met = false;
                check.Lines.Add((false, "no gate is configured for tier " + tier + " (Tiers.Gates)"));
                return check;
            }
            check.Exists = true;

            // People.
            int people = v.MemberIds.Count;
            check.Add(people >= gate.MinPopulation, people + " villager(s), wants " + gate.MinPopulation);

            int homeless = 0;
            foreach (long id in v.MemberIds) if (BedOf(v, id) == null) homeless++;
            if (homeless == 0) check.Add(true, "everyone has a bed");
            else if (toStay && homeless <= Math.Max(0, PendingBeds(v)))
                // A shelter coming down for a hovel takes its bed with it for a few days.
                check.Add(true, homeless + " without a bed while beds are rebuilt");
            else check.Add(false, homeless + " without a bed");

            // Food: not hungry, and over the measured week it grew at least what it ate. Grown
            // against needed, not the store's net movement: an empty store never moves down,
            // so a village with nothing read as breaking even, and one drawing its savings
            // down before a harvest read as failing.
            List<float[]> record = v.FoodRecord ?? new List<float[]>();
            int measured = record.Count;
            int wantDays = Math.Max(0, TierCfg.MinFoodDaysMeasured);
            float grown = 0, needed = 0;
            foreach (float[] day in record) { if (day == null || day.Length < 2) continue; grown += day[0]; needed += day[1]; }
            float perDay = measured > 0 ? (grown - needed) / measured : 0f;
            if (v.IsHungry) check.Add(false, "hungry " + v.HungryDays + " day(s)");
            else if (toStay) check.Add(true, "nobody hungry");
            else if (measured < wantDays) check.Add(false, "food measured on " + measured + " day(s), wants " + wantDays);
            else check.Add(perDay >= TierCfg.MinFoodFlow,
                "grew " + grown.ToString("0.#") + " food and needed " + needed.ToString("0.#") + " over " + measured
                + " measured day(s), " + (perDay >= 0 ? "+" : "") + perDay.ToString("0.#") + " a day, wants "
                + TierCfg.MinFoodFlow.ToString("0.#") + " or better");

            // Warm beds (E10): measured once a day, so a village not measured since loading
            // passes rather than losing its held days to a restart.
            if (tier >= TierCfg.WarmBedsFromTier && FFConfig.Current.Warmth.Enabled)
            {
                float want = Math.Max(0f, Math.Min(1f, TierCfg.WarmBedsShare));
                if (!v.WarmthMeasured) check.Add(true, "beds not measured since loading");
                else if (v.BedsMeasured == 0) check.Add(false, "no bed loaded to measure");
                else check.Add(v.BedsWarm + 1e-4f >= want * v.BedsMeasured,
                    v.BedsWarm + " of " + v.BedsMeasured + " bed(s) in a sealed room, wants " + (want * 100).ToString("0") + "%");
            }

            // The finished buildings, once.
            BuildingCatalogue catalogue = Buildings;
            var done = new List<(VillageBuildSite Site, BuildingPlan Plan)>();
            foreach (VillageBuildSite s in v.BuildSites)
            {
                // A building being replaced still counts as what it was until its replacement
                // is up: the campfire making way for the commons firepit is still the
                // village's fire, and counting neither failed the gate the day after it rose.
                bool standing = s.State == EnumBuildState.Done
                             || (s.State == EnumBuildState.Replaced && ReplacementStillGoing(v, s));
                if (!standing) continue;
                BuildingPlan p = catalogue?.Get(s.PlanCode);
                if (p?.Manifest != null) done.Add((s, p));
            }

            foreach (string name in gate.RequiredNeeds)
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (!Enum.TryParse(name, true, out EnumBuildingNeed need))
                {
                    // Waived rather than failed: a typo that locked every village at its
                    // tier for ever would read as the villages being stuck.
                    if (warnedTierConfig.Add("need:" + name))
                        sapi.Logger.Warning("[F&F] Tiers.Gates names a building need that does not exist: '{0}'. Ignored.", name);
                    check.Add(true, "'" + name + "' is not a building need, ignored");
                    continue;
                }
                bool has = done.Exists(d => d.Plan.Manifest.Need == need);
                check.Add(has, (has ? "has " : "no ") + need.ToString().ToLowerInvariant() + " building finished");
            }

            foreach (string prefix in gate.RequiredBuildings)
            {
                if (string.IsNullOrWhiteSpace(prefix)) continue;
                if (!CultureBuildsAny(v, prefix))
                {
                    check.Add(true, "no '" + prefix + "' for this culture in the catalogue, so not required");
                    continue;
                }
                bool has = done.Exists(d => d.Site.PlanCode != null
                    && d.Site.PlanCode.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                check.Add(has, (has ? "has a finished " : "no finished ") + prefix);
            }

            // Working buildings: each trade's station standing (a smithy's anvil for Smith).
            // Asked to move up, not to stay: a town that lost its smithy rebuilds it rather
            // than sliding down a tier for it.
            foreach (string name in toStay ? Array.Empty<string>() : gate.RequiredWorkshops ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (!Enum.TryParse(name, true, out EnumTrade trade) || !Enum.IsDefined(typeof(EnumTrade), trade))
                {
                    if (warnedTierConfig.Add("workshop:" + name))
                        sapi.Logger.Warning("[F&F] Tiers.Gates names a trade that does not exist: '{0}'. Ignored.", name);
                    check.Add(true, "'" + name + "' is not a trade, ignored");
                    continue;
                }
                string label = trade.ToString().ToLowerInvariant();
                if (!CultureBuildsWorkshopFor(v, trade))
                {
                    check.Add(true, "no " + label + "'s workshop for this culture in the catalogue, so not required");
                    continue;
                }
                if (trade == EnumTrade.Smith && !CanGetMetal(v))
                {
                    // The anvil is metal. A village with no ore under its mine and none in
                    // store cannot build a smithy, and requiring one would hold it here for good.
                    check.Add(true, "the store has never held the anvil's metal, so no smithy required yet");
                    continue;
                }
                bool has = trade == EnumTrade.Smith ? SmithStation(v) != null || SmithAnvilStanding(v) != null
                    : StationOnlyInWorkshop(trade) ? WorkshopStations(v, trade, loadedOnly: false).Count > 0
                    : HasStationFor(v, trade);
                check.Add(has, has ? "has a " + label + "'s workshop with its station" : "no " + label + "'s workshop with its station standing");
            }

            // The building standard: 70% of the finished buildings at the tier being left
            // or better. Every finished building counts, a larder as much as a house, except
            // one built wall to wall in a row (D3a): it can never be upgraded, so counting it
            // would leave a village of terraces stuck at the tier it built them in.
            int below = tier - 1;
            int atOrAbove = 0;
            int counted = 0;
            foreach (var d in done)
            {
                // Round a yard too: its own yard is held, so it cannot grow into it.
                // Round a yard only when its last upgrade was actually refused for the
                // formation's ground or houses, not merely for being in one.
                if (d.Plan.Manifest.Tier < below && (IsJoined(v, d.Site) || (d.Site.FormationAnchor != 0 && d.Site.BoxedInByFormation))) continue;
                counted++;
                if (d.Plan.Manifest.Tier >= below) atOrAbove++;
            }
            float standard = Math.Max(0f, Math.Min(1f, TierCfg.BuildingStandard));
            if (counted == 0)
            {
                // Every finished building excused is a pass: that is what the excuse is for.
                check.Add(standard <= 0 || done.Count > 0, done.Count == 0 ? "no finished buildings" : "every finished building is in a row or round a yard");
            }
            else
            {
                float share = atOrAbove / (float)counted;
                check.Add(share + 1e-4f >= standard,
                    atOrAbove + " of " + counted + " building(s) at tier " + below + " or better ("
                    + (share * 100).ToString("0") + "%), wants " + (standard * 100).ToString("0") + "%");
            }

            return check;
        }

        private bool ReplacementStillGoing(Village v, VillageBuildSite old)
        {
            if (old.ReplacedBySiteId == 0) return false;
            VillageBuildSite next = SiteById(v, old.ReplacedBySiteId);
            return next != null && next.IsOpen;
        }

        /// <summary>
        /// Whether the village has shown it can get the anvil's metal: it has held the anvil's
        /// price in store at least once. Latched, so a store dipping below it as tools are
        /// made does not waive the smithy one day and want it the next. Metal actually banked,
        /// not metal possible: a mine on ore its pickaxe cannot break promises metal it never
        /// delivers, and counting it held a village at tier 2 for good.
        /// </summary>
        private bool CanGetMetal(Village v)
        {
            if (v.SmithyMetalSeen) return true;
            Block anvil = sapi.World.GetBlock(new AssetLocation("game", "anvil-copper"));
            if (anvil != null && PriceOfBlock(anvil, out EnumVillageResource pool, out float cost) && v.Ledger.Get(pool) >= cost)
                v.SmithyMetalSeen = true;
            return v.SmithyMetalSeen;
        }

        /// <summary>Whether this village's culture has any listed workshop for the trade.</summary>
        private bool CultureBuildsWorkshopFor(Village v, EnumTrade trade)
        {
            BuildingCatalogue catalogue = Buildings;
            if (catalogue == null) return false;
            foreach (BuildingPlan p in catalogue.All)
            {
                if (p.Manifest == null || !p.Listed || p.Manifest.Need != EnumBuildingNeed.Workshop) continue;
                if (p.Manifest.Houses == trade && p.BuiltBy(v.CultureCode)) return true;
            }
            return false;
        }

        /// <summary>Whether this village's culture has any listed building whose code starts with the prefix.</summary>
        private bool CultureBuildsAny(Village v, string prefix)
        {
            BuildingCatalogue catalogue = Buildings;
            if (catalogue == null) return false;
            foreach (BuildingPlan p in catalogue.All)
            {
                if (p.Manifest == null || !p.Listed || p.Code == null) continue;
                if (!p.Code.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (p.BuiltBy(v.CultureCode)) return true;
            }
            return false;
        }

        /// <summary>
        /// The daily tier check, after the population is tended and before the village
        /// decides what to build, so a village that has just moved up builds for its new tier.
        /// </summary>
        private void ConsiderTier(Village v, bool observed)
        {
            if (v == null) return;

            // A village from before 0.26.0 got any tier above 0 from the command, because
            // nothing else could set one. Treated as such, once, so an old test village does
            // not slide down a tier a fortnight.
            if (v.PeakTier < 0)
            {
                v.PeakTier = v.Tier;
                if (v.Tier > 0) v.TierFromCommand = true;
            }

            if (!observed) return;
            if (!TierCfg.AutoAdvance)
            {
                v.DaysMeetingNextGate = 0; v.DaysFailingGate = 0;
                FFLog.VillageOnChange(v, FFLog.Cat.Tier, "tierdrop", null, "");
                return;
            }

            int next = NextTier(v);
            GateCheck up = next >= 0 ? CheckGate(v, next) : null;
            if (up != null && up.Exists)
            {
                FFLog.VillageVerbose(v, FFLog.Cat.Tier, "{0}: the gate into tier {1} is {2}.",
                    v.Name, next, up.Met ? "met, day " + (v.DaysMeetingNextGate + 1) + " of " + Math.Max(1, TierCfg.DaysToAdvance)
                                         : "not met: " + FirstFailure(up));
            }
            if (up != null && up.Met)
            {
                v.DaysMeetingNextGate++;
                int need = Math.Max(1, TierCfg.DaysToAdvance);
                if (v.DaysMeetingNextGate >= need)
                {
                    int was = v.Tier;
                    if (SetTier(v, next, out int landed, keepLand: true))
                    {
                        string line = v.Name + " has grown to tier " + landed + ".";
                        FFLog.Village(v, FFLog.Cat.Tier, "{0} met the gate into tier {1} for {2} day(s) and moved up from {3}.",
                            v.Name, landed, need, was);
                        TellNear(v, line);
                    }
                    return;
                }
            }
            else
            {
                v.DaysMeetingNextGate = 0;
            }

            if (!TierCfg.AllowDrop || v.Tier <= 0 || v.TierFromCommand)
            {
                v.DaysFailingGate = 0;
                FFLog.VillageOnChange(v, FFLog.Cat.Tier, "tierdrop", null, "");
                return;
            }

            GateCheck here = CheckGate(v, v.Tier, toStay: true);
            if (!here.Exists || here.Met)
            {
                v.DaysFailingGate = 0;
                FFLog.VillageOnChange(v, FFLog.Cat.Tier, "tierdrop", null, "");
                return;
            }

            v.DaysFailingGate++;
            // On the first failing day and whenever the reason changes; the countdown itself
            // is in /ff village gate.
            FFLog.VillageOnChange(v, FFLog.Cat.Tier, "tierdrop", FirstFailure(here),
                "{0} is below what tier {1} asks, day {2} of {3} before it drops: {4}.",
                v.Name, v.Tier, v.DaysFailingGate, Math.Max(1, TierCfg.DaysToDrop), FirstFailure(here));
            if (v.DaysFailingGate < Math.Max(1, TierCfg.DaysToDrop)) return;

            int from = v.Tier;
            string why = FirstFailure(here);
            if (SetTier(v, from - 1, out int down, keepLand: true))
            {
                // A new countdown at the lower tier is news even with the same reason.
                FFLog.VillageOnChange(v, FFLog.Cat.Tier, "tierdrop", null, "");
                FFLog.Village(v, FFLog.Cat.Tier, "{0} failed the gate of tier {1} for {2} day(s) and dropped to tier {3}: {4}.",
                    v.Name, from, TierCfg.DaysToDrop, down, why);
                TellNear(v, v.Name + " has fallen back to tier " + down + ": " + why + ".");
            }
        }

        private static string FirstFailure(GateCheck check)
        {
            foreach (var l in check.Lines) if (!l.Ok) return l.Line;
            return "nothing recorded";
        }

        /// <summary>The tier readout for /ff village gate.</summary>
        public string DescribeTier(Village v)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Tier " + v.Tier + (v.PeakTier > v.Tier ? " (has been " + v.PeakTier + "; keeps that claim)" : "")
                        + ", " + v.DaysAtCurrentTier + " loaded day(s) at it"
                        + (TierCfg.AutoAdvance ? "" : ". Tiers.AutoAdvance is off: only the command changes tier"));

            int next = NextTier(v);
            if (next < 0)
            {
                sb.AppendLine("No tier above: " + (v.Tier >= MaxTier ? "this is the top" : "its culture stops here"));
            }
            else
            {
                GateCheck up = CheckGate(v, next);
                sb.AppendLine("Into tier " + next + ": " + (up.Met
                    ? "met, " + v.DaysMeetingNextGate + " of " + Math.Max(1, TierCfg.DaysToAdvance) + " day(s) held"
                    : "not met"));
                foreach (var l in up.Lines) sb.AppendLine("  " + (l.Ok ? "ok  " : "NO  ") + l.Line);
            }

            if (v.TierFromCommand && v.Tier > 0)
                sb.AppendLine("Tier set by command: it will not drop on its own until it grows past it");
            else if (TierCfg.AllowDrop && v.Tier > 0)
            {
                GateCheck here = CheckGate(v, v.Tier, toStay: true);
                if (here.Exists && !here.Met)
                {
                    sb.AppendLine("Failing its own tier's gate: " + v.DaysFailingGate + " of " + Math.Max(1, TierCfg.DaysToDrop)
                                + " day(s) before it drops to tier " + (v.Tier - 1));
                    foreach (var l in here.Lines) if (!l.Ok) sb.AppendLine("  NO  " + l.Line);
                }
            }
            return sb.ToString().TrimEnd();
        }
    }
}

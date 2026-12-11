using System;
using System.Collections.Generic;
using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The people side of a village's day: eating, going hungry, leaving, newcomers walking
    /// in or being born, children growing up, and who works which job (BUILD_ORDER D1, D6,
    /// D7). Until this existed a village never grew: every villager came from /ff spawn,
    /// nobody ate, and the food pool only ever went up.
    ///
    /// Everything here runs once a day and only on a day the village was watched. A day
    /// nobody saw is a day nobody worked, so it is also a day nobody ate and nobody came;
    /// fast-forward (F1) is what decides what unwatched time is worth.
    /// </summary>
    public partial class VillageRegistry
    {
        private static FFConfig.PopulationConfig PopCfg => FFConfig.Current.Population;

        private int Today => (int)sapi.World.Calendar.TotalDays;

        private void TendPopulation(Village v, bool observed)
        {
            if (v == null || !observed) return;
            int today = Today;

            // Feed ran at the top of the day, before the ledger rolled (SimulateDayUntimed).
            GrowUpChildren(v);
            Retrain(v);

            PlanForWinter(v, observed);   // E8: before the newcomer check, which reads the latch

            if (v.IsHungry) ConsiderDeparture(v, today);
            else ConsiderNewcomer(v, today);

            ConsiderJobChange(v, today);
        }

        private static string NameOf(FFVillager f)
            => f == null ? "?" : f.GivenName == "" ? "#" + f.EntityId : f.GivenName;

        // --- eating -----------------------------------------------------------------------

        private static float FoodPerAdult => Math.Max(0f, PopCfg.FoodPerAdultPerDay);

        private static float FoodPerChild => FoodPerAdult * GameMath.Clamp(PopCfg.ChildFoodShare, 0f, 1f);

        /// <summary>
        /// Children among the loaded members. An unloaded child is counted as an adult when
        /// the village eats, which overcharges by half a share; the village is loaded on any
        /// day it eats, so nearly everybody is.
        /// </summary>
        private int LoadedChildren(Village v)
        {
            int n = 0;
            foreach (FFVillager m in LoadedMembers(v.Id)) if (m.IsChild) n++;
            return n;
        }

        /// <summary>What the village eats in a day, as it stands.</summary>
        public float DailyFood(Village v)
        {
            if (v == null) return 0;
            int children = Math.Min(LoadedChildren(v), v.MemberIds.Count);
            int adults = v.MemberIds.Count - children;
            return adults * FoodPerAdult + children * FoodPerChild;
        }

        /// <summary>
        /// The day's meals, out of the stores. A village short of food eats what there is
        /// and is hungry for the day; the count of hungry days in a row is what slows its
        /// work, stops newcomers and in the end sends people away.
        /// </summary>
        /// <param name="share">How much of the day the village was loaded, 0 to 1. Nothing is eaten at 0.</param>
        /// <returns>The food the village needed today, whether or not it got it.</returns>
        /// <param name="eaten">What it actually ate.</param>
        private float Feed(Village v, float share, out float eaten)
        {
            eaten = 0f;
            share = GameMath.Clamp(share, 0f, 1f);
            if (share <= 0) return 0f;

            float need = DailyFood(v) * share;
            if (need <= 0) { v.HungryDays = 0; return 0f; }

            int today = Today;
            if (v.EatingSinceDay == int.MinValue || v.EatingSinceDay > today) v.EatingSinceDay = today;

            float got = v.Ledger.WithdrawUpTo(EnumVillageResource.Food, need);
            eaten = got;
            RefreshStorehouse(v);

            bool grace = today - v.EatingSinceDay < Math.Max(0f, PopCfg.HungerGraceDays);
            if (got + VillageLedger.Epsilon < need && grace)
            {
                // Short, but still finding its feet: eats what there is and is not counted
                // hungry, so it neither slows down nor loses anybody while its first crop grows.
                v.HungryDays = 0;
            }
            else if (got + VillageLedger.Epsilon < need)
            {
                v.HungryDays++;
                FFLog.Village(v, FFLog.Cat.People, 
                    "{0} ate {1:0.#} of the {2:0.#} food it needs. Hungry {3} day(s) running.",
                    v.Name, got, need, v.HungryDays);
            }
            else
            {
                if (v.HungryDays > 0)
                {
                    FFLog.Village(v, FFLog.Cat.People, "{0} has enough to eat again.", v.Name);
                }
                v.HungryDays = 0;
            }
            return need;
        }

        // --- leaving ----------------------------------------------------------------------

        /// <summary>
        /// One villager a day walks out of a village that has gone hungry for long enough.
        /// Never a child, and never the last builder, who is the one person who could build
        /// the village out of it.
        /// </summary>
        private void ConsiderDeparture(Village v, int today)
        {
            int after = Math.Max(1, PopCfg.HungryDaysBeforeLeaving);
            if (v.HungryDays < after) return;
            if (v.LastDepartureDay == today) return;

            FFVillager who = ChooseLeaver(v);
            if (who == null) return;

            StartDeparture(v, who, "there is not enough to eat");
            v.LastDepartureDay = today;
        }

        private FFVillager ChooseLeaver(Village v)
        {
            LabourPlan plan = PlanLabour(v);

            FFVillager best = null;
            int bestSurplus = int.MinValue;
            foreach (FFVillager m in LoadedMembers(v.Id))
            {
                if (!plan.Workers.Contains(m)) continue;
                if (m.Trade == EnumTrade.Builder && plan.CountOf(EnumTrade.Builder) <= 1) continue;

                // Hungry people do not send away the ones growing food. Sorting on surplus
                // alone picked farmers first, since a famine moves workers into farming.
                int surplus = plan.CountOf(m.Trade) - plan.TargetOf(m.Trade);
                if (!IsFoodTrade(m.Trade)) surplus += 1000;

                // Fixed means keeps their job, not stays through a famine. Somebody the
                // village took in goes before somebody placed by hand, but a village of
                // nothing but placed villagers still loses people when it starves.
                if (!m.TradeFixed) surplus += 500;
                if (surplus > bestSurplus) { bestSurplus = surplus; best = m; }
            }
            return best;
        }

        /// <summary>
        /// Takes a villager off the roster and sets them walking off the claim. The depart
        /// task does the walking and the leaving; this is the decision.
        /// </summary>
        public void StartDeparture(Village v, FFVillager who, string why)
        {
            if (v == null || who == null) return;

            // Straight out from the centre through where they stand, a little past the
            // edge, so they walk away rather than across the square.
            double dx = who.Pos.X - (v.CentreX + 0.5), dz = who.Pos.Z - (v.CentreZ + 0.5);
            double len = Math.Sqrt(dx * dx + dz * dz);
            if (len < 1)
            {
                double a = sapi.World.Rand.NextDouble() * GameMath.TWOPI;
                dx = Math.Cos(a); dz = Math.Sin(a); len = 1;
            }
            double reach = v.ClaimRadius + 12;
            int x = (int)Math.Floor(v.CentreX + 0.5 + dx / len * reach);
            int z = (int)Math.Floor(v.CentreZ + 0.5 + dz / len * reach);

            // Their bed is free from now: the daily bed pass frees a bed whose owner is
            // off the roster, but a newcomer the same day should be able to have it.
            foreach (VillageFacility f in v.Facilities)
            {
                if (f.OwnerEntityId == who.EntityId) f.OwnerEntityId = 0;
            }
            foreach (VillageBuildSite s in v.BuildSites)
            {
                if (s.BuilderEntityId == who.EntityId) s.BuilderEntityId = 0;
            }

            who.CancelGoto();
            AiTaskVillagerDepart.SetDestination(who, x, z);
            who.IsLeaving = true;
            string armourNote = ReturnArmour(v, who);
            if (armourNote != "") FFLog.Village(v, FFLog.Cat.People, "{0} left their armour behind{1}.", NameOf(who), armourNote.Replace(", and handed back", ":"));
            Leave(who);

            FFLog.Village(v, FFLog.Cat.People, "{0} ({1}) is leaving {2}: {3}.",
                NameOf(who), who.Trade.ToString().ToLowerInvariant(), v.Name, why);
        }

        // --- newcomers ----------------------------------------------------------------------

        /// <summary>Beds nobody holds, less the members still waiting for one.</summary>
        public int SpareBeds(Village v)
        {
            if (v == null) return 0;
            int free = FreeCountOf(v, EnumFacilityKind.Bed);

            int waiting = 0;
            foreach (long id in v.MemberIds) if (BedOf(v, id) == null) waiting++;
            return free - waiting;
        }

        /// <summary>
        /// Why nobody new would come today, or null if somebody could. The same test the
        /// daily pass uses, so the dev readout cannot disagree with it.
        /// </summary>
        public string NewcomerBlocked(Village v, int today, bool ignoreSpacing = false)
        {
            if (v == null) return "no village";
            if (v.IsHungry) return "it is hungry";
            if (PreparingForWinter(v)) return "it is laying in food for the winter";

            int every = Math.Max(1, PopCfg.DaysBetweenNewcomers);
            if (!ignoreSpacing && v.LastNewcomerDay != int.MinValue && today - v.LastNewcomerDay < every)
                return "somebody arrived " + (today - v.LastNewcomerDay) + " day(s) ago";

            if (SpareBeds(v) <= 0) return "no spare bed";
            return NewcomerFoodShort(v);
        }

        /// <summary>
        /// Why the stores could not take one more mouth, or null if they could: food for
        /// everybody and the newcomer for the configured number of days.
        /// </summary>
        private string NewcomerFoodShort(Village v)
        {
            float days = Math.Max(0f, PopCfg.NewcomerFoodDays);
            float need = (DailyFood(v) + FoodPerAdult) * days;
            if (!v.Ledger.CanAfford(EnumVillageResource.Food, need))
                return "the stores hold " + v.Ledger.Get(EnumVillageResource.Food).ToString("0.#")
                     + " food and a newcomer wants " + need.ToString("0.#") + " (" + days.ToString("0.#") + " days for everyone)";
            return null;
        }

        private void ConsiderNewcomer(Village v, int today)
        {
            string blocked = NewcomerBlocked(v, today);
            if (blocked != null)
            {
                FFLog.VillageVerbose(v, FFLog.Cat.People, "{0}: nobody new today, {1}.", v.Name, blocked);
                return;
            }
            if (AddNewcomer(v, null, out string error) != null) v.LastNewcomerDay = today;
            else FFLog.Village(v, FFLog.Cat.People, "{0} had room for somebody new and could not bring them in: {1}.", v.Name, error);
        }

        /// <summary>
        /// A birth or a walk-in. Birth needs enough grown-ups in the village and loaded to
        /// be a parent; a walk-in needs somewhere at the edge of the claim to arrive at.
        /// If the kind chosen cannot happen, the other is tried.
        /// </summary>
        /// <param name="birth">Force one kind, or null to roll.</param>
        public FFVillager AddNewcomer(Village v, bool? birth, out string error)
        {
            error = null;
            FFVillager parent = PickParent(v);
            bool canBirth = parent != null;

            bool wantBirth = birth ?? (canBirth && sapi.World.Rand.NextDouble() < GameMath.Clamp(PopCfg.BirthShare, 0f, 1f));
            if (wantBirth && !canBirth)
            {
                if (birth == true) { error = "a birth needs " + Math.Max(1, PopCfg.AdultsForBirth) + " grown-ups here"; return null; }
                wantBirth = false;
            }

            FFVillager fresh = wantBirth ? SpawnChild(v, parent) : SpawnWalkIn(v);
            if (fresh == null && birth == null)
            {
                fresh = wantBirth ? SpawnWalkIn(v) : canBirth ? SpawnChild(v, parent) : null;
            }
            if (fresh == null) error = "nowhere to put them (no standable, loaded ground)";
            return fresh;
        }

        private FFVillager PickParent(Village v)
        {
            var adults = new List<FFVillager>();
            foreach (FFVillager m in LoadedMembers(v.Id))
            {
                if (m.Alive && !m.IsChild && !m.IsLeaving && m.CaravanId == 0) adults.Add(m);
            }
            if (adults.Count < Math.Max(1, PopCfg.AdultsForBirth)) return null;
            return adults[sapi.World.Rand.Next(adults.Count)];
        }

        private FFVillager SpawnChild(Village v, FFVillager parent)
        {
            if (parent == null) return null;

            // Beside the parent, on standable ground: the parent is standing, so their own
            // spot is the fallback.
            Vec3d at = parent.Pos.XYZ;
            IBlockAccessor ba = sapi.World.BlockAccessor;
            for (int i = 0; i < 4; i++)
            {
                int x = (int)Math.Floor(parent.Pos.X) + (i == 0 ? 1 : i == 1 ? -1 : 0);
                int z = (int)Math.Floor(parent.Pos.Z) + (i == 2 ? 1 : i == 3 ? -1 : 0);
                int y = Ground.StandableIn(ba, x, z, 6);
                if (y > 0 && Math.Abs(y - parent.Pos.Y) <= 2) { at = new Vec3d(x + 0.5, y, z + 0.5); break; }
            }

            FFVillager child = SpawnVillager(v, at, EnumTrade.Forager, child: true);
            if (child != null)
            {
                FFLog.Village(v, FFLog.Cat.People, "{0} was born in {1}, to {2}.", NameOf(child), v.Name, NameOf(parent));
            }
            return child;
        }

        /// <summary>
        /// Somebody walks in from outside: they appear just inside the edge of the claim,
        /// as far from any player as the edge allows, and the tether and their job bring
        /// them in.
        /// </summary>
        private FFVillager SpawnWalkIn(Village v)
        {
            Vec3d at = ArrivalPoint(v);
            if (at == null) return null;

            EnumTrade trade = ChooseTradeFor(v, null);
            FFVillager fresh = SpawnVillager(v, at, trade, child: false);
            if (fresh != null)
            {
                FFLog.Village(v, FFLog.Cat.People, "{0} has come to live in {1} as a {2}.",
                    NameOf(fresh), v.Name, trade.ToString().ToLowerInvariant());
            }
            return fresh;
        }

        private const int ArrivalTries = 16;

        private Vec3d ArrivalPoint(Village v)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            double r = Math.Max(4, v.ClaimRadius - 3);
            double start = sapi.World.Rand.NextDouble() * GameMath.TWOPI;

            Vec3d best = null;
            double bestFar = double.MinValue;
            for (int i = 0; i < ArrivalTries; i++)
            {
                double a = start + i * GameMath.TWOPI / ArrivalTries;
                int x = (int)Math.Floor(v.CentreX + 0.5 + Math.Cos(a) * r);
                int z = (int)Math.Floor(v.CentreZ + 0.5 + Math.Sin(a) * r);

                // StandableIn reads the column's chunks; an unloaded one answers -1.
                int y = Ground.StandableIn(ba, x, z);
                if (y <= 0) continue;
                var pos = new BlockPos(x, y, z, 0);
                if (!v.Contains(pos)) continue;
                if (!LandClaims.Allows(v, x, y, z)) continue;
                if (sapi.WorldManager.GetChunk(x >> 5, y >> 5, z >> 5) == null) continue;

                IPlayer near = sapi.World.NearestPlayer(x + 0.5, y, z + 0.5);
                double far = near?.Entity == null ? 1e6 : near.Entity.Pos.DistanceTo(new Vec3d(x + 0.5, y, z + 0.5));
                if (far > bestFar) { bestFar = far; best = new Vec3d(x + 0.5, y, z + 0.5); }
            }
            return best;
        }

        /// <summary>
        /// Creates a villager of this village's culture and puts them on its roster. The
        /// entity code carries the trade (villager-{gender}-{trade}), which must be a state
        /// in villager.json or the type does not resolve.
        /// </summary>
        private FFVillager SpawnVillager(Village v, Vec3d at, EnumTrade trade, bool child)
        {
            string gender = sapi.World.Rand.NextDouble() < 0.5 ? "male" : "female";
            var code = new AssetLocation(FoundriesFrontiersMod.ModId,
                "villager-" + gender + "-" + trade.ToString().ToLowerInvariant());

            EntityProperties type = sapi.World.GetEntityType(code);
            if (type == null)
            {
                sapi.Logger.Warning("[F&F] Could not add a villager to {0}: entity type {1} did not resolve.", v.Name, code);
                return null;
            }

            Entity entity = sapi.World.ClassRegistry.CreateEntity(type);
            if (entity is not FFVillager fresh)
            {
                sapi.Logger.Warning("[F&F] Could not add a villager to {0}: {1} is not a villager.", v.Name, code);
                return null;
            }

            entity.Pos.SetPosWithDimension(at);
            entity.Pos.Yaw = (float)(sapi.World.Rand.NextDouble() * GameMath.TWOPI);
            entity.PositionBeforeFalling.Set(at);

            // All before SpawnEntity: Initialize names them from the culture, and the
            // spawn hands out a tool unless they are a child.
            fresh.CultureCode = v.CultureCode;
            fresh.Trade = trade;
            fresh.TradeFixed = false;
            if (child)
            {
                fresh.IsChild = true;
                fresh.BornDay = sapi.World.Calendar.TotalDays;
            }
            else
            {
                // Bare-handed: a tool comes off the rack, made from the village's stores.
                // Handed one at the door, every walk-in minted a tool from nothing.
                fresh.ArrivedFromOutside = true;
            }

            sapi.World.SpawnEntity(entity);

            // SpawnEntity returns without spawning in repair mode, and joining then filed
            // entity 0 on the roster.
            if (entity.EntityId == 0 || !entity.Alive) return null;

            DevStats.Bump(DevStats.VillagersSpawned);
            Join(fresh, v);

            // A bed tonight, not tomorrow: beds are handed out earlier in the day pass.
            if (BedOf(v, fresh.EntityId) == null) AssignBed(v, fresh);
            return fresh;
        }

        // --- growing up -------------------------------------------------------------------

        private void GrowUpChildren(Village v)
        {
            foreach (FFVillager m in new List<FFVillager>(LoadedMembers(v.Id)))
            {
                if (!m.ReadyToGrowUp) continue;

                EnumTrade trade = ChooseTradeFor(v, m);
                m.IsChild = false;
                m.Trade = trade;
                m.RefreshNameTag();
                FFLog.Village(v, FFLog.Cat.People, "{0} of {1} has grown up and become a {2}.",
                    NameOf(m), v.Name, trade.ToString().ToLowerInvariant());
            }
        }

        // --- who does which job -----------------------------------------------------------

        /// <summary>
        /// What the village wants of each trade and what it has, over the grown-ups who
        /// are loaded and staying.
        /// </summary>
        private sealed class LabourPlan
        {
            public readonly List<EnumTrade> Order = new List<EnumTrade>();
            public readonly Dictionary<EnumTrade, int> Target = new Dictionary<EnumTrade, int>();
            public readonly Dictionary<EnumTrade, float> Share = new Dictionary<EnumTrade, float>();
            public readonly Dictionary<EnumTrade, int> Count = new Dictionary<EnumTrade, int>();
            public readonly HashSet<FFVillager> Workers = new HashSet<FFVillager>();

            /// <summary>Trades kept at one by a FromAdults floor whatever the shares say.</summary>
            public readonly HashSet<EnumTrade> Floored = new HashSet<EnumTrade>();
            public int Adults;

            public int TargetOf(EnumTrade t) => Target.TryGetValue(t, out int n) ? n : 0;
            public int CountOf(EnumTrade t) => Count.TryGetValue(t, out int n) ? n : 0;
            public bool Wants(EnumTrade t) => Target.ContainsKey(t);

            /// <summary>"farmer 2/3, builder 1/1": has against wants, for the log.</summary>
            public string Describe()
            {
                var parts = new List<string>();
                foreach (EnumTrade t in Order) parts.Add(t.ToString().ToLowerInvariant() + " " + CountOf(t) + "/" + TargetOf(t));
                return parts.Count == 0 ? "no trades wanted" : string.Join(", ", parts);
            }
        }

        /// <summary>The plot a trade works, for the culture's refusals. Null for a trade with none.</summary>
        private static EnumPlotKind? PlotKindOf(EnumTrade trade)
        {
            switch (trade)
            {
                case EnumTrade.Farmer: return EnumPlotKind.Field;
                case EnumTrade.Lumberjack: return EnumPlotKind.Woodlot;
                case EnumTrade.Forester: return EnumPlotKind.Woodlot;
                case EnumTrade.Herder: return EnumPlotKind.Pasture;
                case EnumTrade.Quarrier: return EnumPlotKind.Quarry;
                case EnumTrade.Potter: return EnumPlotKind.ClayPit;
                case EnumTrade.Miner: return EnumPlotKind.MineHead;
                default: return null;
            }
        }

        /// <summary>Whether the village can use a trade at all today, and why not.</summary>
        private bool TradeUsable(Village v, FFConfig.TradeShare entry, out EnumTrade trade)
        {
            trade = EnumTrade.Forager;
            if (entry == null || string.IsNullOrEmpty(entry.Trade)) return false;
            if (!Enum.TryParse(entry.Trade, true, out trade)) return false;
            if (v.Tier < entry.MinTier || v.Tier > (entry.MaxTier ?? 99)) return false;

            EnumPlotKind? kind = PlotKindOf(trade);
            if (kind != null && Refuses(v, kind.Value, out _)) return false;

            // A potter with no clay forages, so wanting one here is wanting a forager. But
            // only while nobody is working a pit: the no-clay stamp is for the whole village
            // and lasts a day, and one failed survey must not move a potter off a good pit.
            if (trade == EnumTrade.Potter && NoClayGround(v) && !AnyClayPitWorked(v)) return false;
            return true;
        }

        private static bool AnyClayPitWorked(Village v)
        {
            foreach (VillagePlot p in v.Plots)
            {
                if (p.Kind == EnumPlotKind.ClayPit && p.IsWorkable && p.WorkerIds.Count > 0) return true;
            }
            return false;
        }

        private bool warnedBadLabour;

        /// <param name="joining">
        /// People about to take a job who are not counted as workers yet (a newcomer, a
        /// child growing up). The targets are sized with them in, so the first person into
        /// an empty village is wanted as its builder rather than sized against nobody.
        /// </param>
        private LabourPlan PlanLabour(Village v, FFVillager leaveOut = null, int joining = 0)
        {
            var plan = new LabourPlan();
            foreach (FFVillager m in LoadedMembers(v.Id))
            {
                // Away with a caravan: counted from the caravan below, never moved or sent off.
                if (m == leaveOut || !m.Alive || m.IsChild || m.IsLeaving || m.CaravanId != 0) continue;
                plan.Workers.Add(m);
                plan.Count[m.Trade] = plan.CountOf(m.Trade) + 1;
            }
            int away = 0;
            Caravan out_ = CaravanFrom(v.Id);
            if (out_ != null)
                foreach (CaravanMember cm in out_.Members)
                {
                    away++;
                    plan.Count[cm.Trade] = plan.CountOf(cm.Trade) + 1;
                }
            plan.Adults = plan.Workers.Count + away + Math.Max(0, joining);

            // Minimums and shares, first entries first, never more targets than people.
            int left = plan.Adults;
            float winterExtra = 0f;
            foreach (FFConfig.TradeShare entry in PopCfg.Labour)
            {
                if (!TradeUsable(v, entry, out EnumTrade trade))
                {
                    if (!warnedBadLabour && entry != null && !Enum.TryParse(entry.Trade, true, out EnumTrade _))
                    {
                        warnedBadLabour = true;
                        sapi.Logger.Warning("[F&F] Population.Labour names a trade that does not exist: '{0}'. Skipped.", entry.Trade);
                    }
                    continue;
                }
                if (plan.Wants(trade)) continue;   // listed twice: the first entry stands

                float share = Math.Max(0f, entry.Share);
                // E8: a year with a winter in it needs more fields, and hands for them all year,
                // taken from the foragers first (food for food) so the rows below are not starved.
                if (trade == EnumTrade.Farmer) { float raised = FarmerShareForWinter(v, share); winterExtra = raised - share; share = raised; }
                else if (trade == EnumTrade.Forager && winterExtra > 0) share = Math.Max(0f, share - winterExtra);
                int want = Math.Max(Math.Max(0, entry.Min), (int)Math.Round(share * plan.Adults));
                want = Math.Min(want, entry.MaxCountAt(v.Tier));
                bool courierNeeded = false;
                if (trade == EnumTrade.Courier)
                {
                    if (!CourierWanted(v)) want = 0;
                    // Loads already on piles are the village's only once someone fetches
                    // them: keep one courier even when earlier rows have taken everyone.
                    else courierNeeded = PilesWaiting(v) && plan.Adults > 0;
                }
                // One herbalist from Wounds.HerbalistFromAdults adults (E14): the rows above take
                // every adult at tier 2 and the share alone almost never came out above zero, so
                // no village wanted an infirmary and one that had built it lost its herbalist.
                // The clothier and leatherworker (E7a) the same way, from their rows' FromAdults.
                int floorFrom = trade == EnumTrade.Healer ? (FFConfig.Current.Wounds.Enabled ? FFConfig.Current.Wounds.HerbalistFromAdults : 0)
                    : (trade == EnumTrade.Clothier || trade == EnumTrade.Tanner) && !FFConfig.Current.Clothes.Enabled ? 0
                    : trade == EnumTrade.Preserver && (!FFConfig.Current.Preserving.Spoil || Vintagestory.API.Config.GlobalConstants.PerishSpeedModifier <= 0) ? 0
                    // A smith with no metal to work has nothing to do (the tier gate says the same).
                    : trade == EnumTrade.Smith && !CanGetMetal(v) ? 0
                    : entry.FromAdults ?? 0;
                bool floorNeeded = floorFrom > 0
                    && entry.MaxCountAt(v.Tier) > 0
                    // Kept down to two fewer, so a death or a caravan's return does not move the
                    // herbalist out and back again around the line.
                    && plan.Adults >= floorFrom - (plan.CountOf(trade) > 0 ? 2 : 0);
                if (floorNeeded) plan.Floored.Add(trade);
                want = Math.Min(want, Math.Max(0, left));
                if (courierNeeded || floorNeeded) want = Math.Max(want, 1);
                left -= want;

                plan.Order.Add(trade);
                plan.Target[trade] = want;
                plan.Share[trade] = share;
            }
            return plan;
        }

        private static bool IsFoodTrade(EnumTrade t)
            => t == EnumTrade.Farmer || t == EnumTrade.Forager || t == EnumTrade.Herder;

        /// <summary>
        /// Whether the village is short of food or about to be: hungry today, or the stores
        /// run out within three days at the measured rate.
        /// </summary>
        private static bool FoodCrisis(Village v)
        {
            if (v.IsHungry) return true;
            float left = v.Ledger.DaysOfStockLeft(EnumVillageResource.Food);
            return left >= 0 && left < 3;
        }

        /// <summary>
        /// The job a newcomer or a grown child should take: farming in a food crisis, else
        /// the trade furthest under its target, else the one whose share is least met.
        /// </summary>
        private EnumTrade ChooseTradeFor(Village v, FFVillager who)
        {
            LabourPlan plan = PlanLabour(v, who, joining: 1);
            if (plan.Order.Count == 0) return EnumTrade.Forager;

            if (FoodCrisis(v) && plan.Wants(EnumTrade.Farmer)) return EnumTrade.Farmer;

            int adultsWith = plan.Adults;
            EnumTrade best = plan.Order[0];
            float bestGap = float.MinValue;
            foreach (EnumTrade t in plan.Order)
            {
                // Never past a trade's cap for the tier (foragers).
                var row = PopCfg.Labour.Find(r => r != null && string.Equals(r.Trade, t.ToString(), StringComparison.OrdinalIgnoreCase));
                if (row != null && plan.CountOf(t) >= row.MaxCountAt(v.Tier)) continue;
                // Whole people short first, then the fraction of a share unmet.
                float gap = (plan.TargetOf(t) - plan.CountOf(t)) * 100f
                          + (plan.Share[t] * adultsWith - plan.CountOf(t));
                if (gap > bestGap) { bestGap = gap; best = t; }
            }
            return best;
        }

        /// <summary>
        /// At most one job change a day: in a food crisis, one worker from a trade that
        /// grows nothing to farming; otherwise one from the most over-filled trade to the
        /// most under-filled, and only when both are a whole person out.
        /// </summary>
        private void ConsiderJobChange(Village v, int today)
        {
            int every = Math.Max(1, PopCfg.DaysBetweenJobChanges);
            if (v.LastJobChangeDay != int.MinValue && today - v.LastJobChangeDay < every) return;

            LabourPlan plan = PlanLabour(v);
            if (plan.Order.Count == 0) return;

            EnumTrade? to = null;
            FFVillager who = null;

            if (FoodCrisis(v) && plan.Wants(EnumTrade.Farmer))
            {
                // Half the grown-ups farming is as far as a famine pushes it. Without a cap
                // it moved one more every day whatever fields there were to work.
                if (plan.CountOf(EnumTrade.Farmer) * 2 < plan.Adults || plan.CountOf(EnumTrade.Farmer) == 0)
                {
                    to = EnumTrade.Farmer;
                    // In a famine whoever farms best goes, not whoever is most spare.
                    // Not from a floored trade: the floor would take someone back the day the
                    // village is fed, and a farmer would follow out a day later.
                    who = PickMovable(v, plan, t => !IsFoodTrade(t) && !plan.Floored.Contains(t), allowLastBuilder: plan.Adults <= 2,
                                      to: EnumTrade.Farmer, aptitudeFirst: true);
                }
            }
            else
            {
                // A floored trade with nobody in it first. Floors run the targets past the
                // adults, so once one is staffed the trade it was taken from is short and,
                // with nobody spare anywhere, the rest of the floors would never be reached.
                // Each empty floor in turn; one nobody can be moved to does not block the rest,
                // nor the ordinary moves below. A donor is someone over target, food trades
                // included, or one of at least two in a trade at target: never the last
                // woodcutter while a farmer stands spare.
                foreach (EnumTrade t in plan.Order)
                {
                    if (!plan.Floored.Contains(t) || plan.CountOf(t) != 0) continue;
                    EnumTrade floor = t;
                    FFVillager pick = PickMovable(v, plan, to: floor, aptitudeFirst: false, allowLastBuilder: false, fromOk:
                        f => f != floor && f != EnumTrade.Courier && !plan.Floored.Contains(f)
                             && (plan.CountOf(f) - plan.TargetOf(f) >= 1
                                 || (!IsFoodTrade(f) && plan.CountOf(f) >= 2 && plan.CountOf(f) - plan.TargetOf(f) >= 0))
                             && !(plan.Adults <= 2 && IsFoodTrade(f)));
                    if (pick != null) { to = floor; who = pick; break; }
                }

                EnumTrade? under = null;
                int deficit = 0;
                if (to == null)
                    foreach (EnumTrade t in plan.Order)
                    {
                        if (plan.Floored.Contains(t) && plan.CountOf(t) == 0) continue;   // tried above
                        int d = plan.TargetOf(t) - plan.CountOf(t);
                        if (d > deficit) { deficit = d; under = t; }
                    }
                if (to == null && under != null)
                {
                    to = under;
                    // A village of one or two does not take its food grower off food when it
                    // is fed again, or a lone villager went builder, farmer, builder with
                    // every turn of the stores, dropping a plot and a tool each time.
                    // Loads waiting on piles with no courier are outside the ledger until
                    // fetched, and a village whose every trade is at target has nobody spare:
                    // then anyone not on food may be taken, once, until the piles are clear.
                    bool fetchPiles = under.Value == EnumTrade.Courier && PilesWaiting(v);
                    who = PickMovable(v, plan, to: under.Value, aptitudeFirst: false, fromOk:
                        t => (fetchPiles
                                ? t != under.Value && t != EnumTrade.Courier && !IsFoodTrade(t) && !plan.Floored.Contains(t) && plan.CountOf(t) - plan.TargetOf(t) >= 0
                                : plan.CountOf(t) - plan.TargetOf(t) >= 1)
                             && !(plan.Adults <= 2 && IsFoodTrade(t)),
                        allowLastBuilder: false);
                }
            }

            if (to == null)
            {
                FFLog.VillageOnChange(v, FFLog.Cat.Labour, "labour", "settled " + FoodCrisis(v) + " " + plan.Describe(), "{0}: {1} ({2}).", v.Name,
                    FoodCrisis(v) ? "short of food and as many on the fields as a famine moves" : "every trade has the hands it wants",
                    plan.Describe());
                return;
            }
            if (who == null)
            {
                // Once while it holds, not every day it holds.
                FFLog.VillageOnChange(v, FFLog.Cat.Labour, "labour", "short " + to.Value + " " + plan.Describe(),
                    "{0} is short of a {1} and nobody can be moved to it ({2}).",
                    v.Name, to.Value.ToString().ToLowerInvariant(), plan.Describe());
                return;
            }
            if (ChangeTrade(v, who, to.Value)) v.LastJobChangeDay = today;
        }

        /// <summary>
        /// Somebody who may be moved off a trade this test accepts, from the most
        /// over-filled trade first. Never anybody placed by a command, never a builder
        /// holding a site, and never the last builder unless the village is starving and
        /// too small to need one: a lone hungry builder who could not farm and could not
        /// leave was a village hungry for good.
        /// </summary>
        private FFVillager PickMovable(Village v, LabourPlan plan, System.Func<EnumTrade, bool> fromOk, bool allowLastBuilder,
                                       EnumTrade to, bool aptitudeFirst)
        {
            LabourPlan counts = plan;
            FFVillager best = null;
            int bestSurplus = int.MinValue;
            float bestApt = -1f;
            foreach (FFVillager m in plan.Workers)
            {
                if (m.TradeFixed) continue;
                if (!fromOk(m.Trade)) continue;
                if (m.Trade == EnumTrade.Builder)
                {
                    if (counts.CountOf(EnumTrade.Builder) <= 1 && !allowLastBuilder) continue;
                    bool holding = false;
                    foreach (VillageBuildSite s in v.BuildSites) if (s.BuilderEntityId == m.EntityId) { holding = true; break; }
                    if (holding) continue;
                }

                // D6: how well they would do the new trade from the start. Somebody going back
                // to what they trained in is as good as anybody.
                int surplus = counts.CountOf(m.Trade) - counts.TargetOf(m.Trade);
                float apt = Aptitude.Base(m.TrainedTrade, to);
                bool better = aptitudeFirst
                    ? apt > bestApt + 0.001f || (Math.Abs(apt - bestApt) <= 0.001f && surplus > bestSurplus)
                    : surplus > bestSurplus || (surplus == bestSurplus && apt > bestApt + 0.001f);
                if (better) { bestSurplus = surplus; bestApt = apt; best = m; }
            }
            return best;
        }

        /// <summary>
        /// Gives a villager a new job: off their plot, and their tool back on the rack if
        /// the new job uses a different one. A tool worn past half goes nowhere: the rack
        /// keeps codes, not wear, and putting a worn tool back would hand it out new.
        /// </summary>
        public bool ChangeTrade(Village v, FFVillager who, EnumTrade to)
        {
            if (v == null || who == null) return false;
            EnumTrade from = who.Trade;
            if (from == to) return false;

            ReleasePlot(v, who.EntityId);
            who.CancelGoto();

            string toolNote = "";
            ItemStack tool = who.ToolStack;
            EnumTool? wants = sapi.ModLoader.GetModSystem<WorldCatalogue>()?.ToolFor(to, v.Tier)?.Tool;
            if (tool?.Collectible != null && tool.Collectible.Tool != wants)
            {
                // Only an unworn tool goes back on the rack. The rack keeps codes, not
                // wear, so anything worn put back there comes out new: a job change a day
                // was a free half a tool a day.
                int max = tool.Collectible.GetMaxDurability(tool);
                int left = tool.Collectible.GetRemainingDurability(tool);
                int cap = FFConfig.Current.Villager.ToolRackCap;
                if ((max <= 0 || left >= max) && v.ToolsInStock < cap)
                {
                    string code = tool.Collectible.Code.ToShortString();
                    v.ToolRack.TryGetValue(code, out int had);
                    v.ToolRack[code] = had + 1;
                    toolNote = ", and put the " + tool.Collectible.Code.Path + " back on the rack";
                }
                else
                {
                    toolNote = ", and threw out a worn " + tool.Collectible.Code.Path;
                }
                who.GiveTool(null);
            }
            if (FFVillager.IsGuard(from) && !FFVillager.IsGuard(to)) toolNote += ReturnArmour(v, who);

            // D6: what they are trained in stays with them, and practice starts today.
            EnumTrade trained = who.TrainedTrade;
            who.TrainedTrade = trained;
            who.Trade = to;
            who.TradeSinceDay = sapi.World.Calendar.TotalDays;
            who.RefreshNameTag();
            float apt = who.Aptitude;
            FFLog.Village(v, FFLog.Cat.Labour, "{0} of {1} has gone from {2} to {3}{4}. {5}",
                NameOf(who), v.Name, from.ToString().ToLowerInvariant(), to.ToString().ToLowerInvariant(), toolNote,
                trained == to ? "It is what they trained in." :
                "Trained as a " + trained.ToString().ToLowerInvariant() + ", they start at " + (int)Math.Round(apt * 100)
                + "% of a trained pace and learn it in " + Aptitude.DaysToRetrain.ToString("0.#") + " days.");
            return true;
        }

        /// <summary>
        /// D6: somebody who has done a trade long enough counts as trained in it, and from
        /// then on is as slow at their old one as anybody else would be.
        /// </summary>
        private void Retrain(Village v)
        {
            double now = sapi.World.Calendar.TotalDays;
            foreach (FFVillager m in LoadedMembers(v.Id))
            {
                if (m.IsChild || m.TrainedTrade == m.Trade || m.CaravanId != 0) continue;
                double since = m.TradeSinceDay;
                if (since >= 0 && now - since < Aptitude.DaysToRetrain) continue;
                EnumTrade was = m.TrainedTrade;
                m.TrainedTrade = m.Trade;
                FFLog.Village(v, FFLog.Cat.Labour, "{0} of {1}, trained as a {2}, is now a trained {3}.",
                    NameOf(m), v.Name, was.ToString().ToLowerInvariant(), m.Trade.ToString().ToLowerInvariant());
            }
        }

        // --- the needs readout (D1) -----------------------------------------------------

        /// <summary>
        /// What the village is short of, scored and ranked, the scale from BUILD_ORDER D1.
        /// Exposure (E10) is scored from the villagers who froze for long yesterday, read
        /// off their own body temperature.
        /// </summary>
        public List<KeyValuePair<int, string>> Needs(Village v)
        {
            var needs = new List<KeyValuePair<int, string>>();
            if (v == null) return needs;

            float daily = DailyFood(v);
            float stock = v.Ledger.Get(EnumVillageResource.Food);
            float daysLeft = v.Ledger.DaysOfStockLeft(EnumVillageResource.Food);
            if (v.IsHungry)
                needs.Add(new KeyValuePair<int, string>(1000, "Starving: hungry " + v.HungryDays + " day(s) running, eats " + daily.ToString("0.#") + " a day"));
            else if (daysLeft >= 0 && daysLeft < 3)
                needs.Add(new KeyValuePair<int, string>(1000, "Food runs out in " + daysLeft.ToString("0.#") + " day(s) at the measured rate"));

            if (PreparingForWinter(v))
                needs.Add(new KeyValuePair<int, string>(300, "Laying in for the winter: " + DescribeWinter(v)));

            int homeless = 0;
            foreach (long id in v.MemberIds) if (BedOf(v, id) == null) homeless++;
            if (homeless > 0)
                needs.Add(new KeyValuePair<int, string>(400 * homeless, homeless + " villager(s) without a bed"));

            if (v.FrozeYesterday > 0)
                needs.Add(new KeyValuePair<int, string>(800 * v.FrozeYesterday, v.FrozeYesterday + " villager(s) froze for hours yesterday"));

            LabourPlan plan = PlanLabour(v);
            foreach (EnumTrade t in plan.Order)
            {
                int gap = plan.TargetOf(t) - plan.CountOf(t);
                if (gap > 0)
                    needs.Add(new KeyValuePair<int, string>(200 * gap, "Short " + gap + " " + t.ToString().ToLowerInvariant()));
            }

            string blocked = NewcomerBlocked(v, Today, ignoreSpacing: true);
            if (blocked == null)
                needs.Add(new KeyValuePair<int, string>(20, "Room to grow: a spare bed and " + stock.ToString("0.#") + " food in store"));

            needs.Sort((a, b) => b.Key.CompareTo(a.Key));
            return needs;
        }

        /// <summary>The population readout for /ff village people.</summary>
        public string DescribePopulation(Village v)
        {
            var sb = new StringBuilder();
            int children = LoadedChildren(v);
            sb.AppendLine("Population " + v.MemberIds.Count + " (" + children + " child(ren) loaded), spare beds " + SpareBeds(v));
            sb.AppendLine("Food       " + v.Ledger.Get(EnumVillageResource.Food).ToString("0.#") + " in store, eats "
                          + DailyFood(v).ToString("0.#") + " a day" + (v.IsHungry ? ", HUNGRY " + v.HungryDays + " day(s)" : ""));
            if (v.EatingSinceDay != int.MinValue)
            {
                float graceLeft = Math.Max(0f, PopCfg.HungerGraceDays) - (Today - v.EatingSinceDay);
                if (graceLeft > 0)
                    sb.AppendLine("Grace      " + graceLeft.ToString("0.#") + " more day(s) before going short counts as hunger");
            }
            sb.AppendLine("Winter     " + DescribeWinter(v));
            string blocked = NewcomerBlocked(v, Today);
            sb.AppendLine("Newcomers  " + (blocked == null ? "one may arrive at the next day" : "none: " + blocked));

            LabourPlan plan = PlanLabour(v);
            sb.Append("Jobs      ");
            foreach (EnumTrade t in plan.Order)
            {
                sb.Append(" " + t.ToString().ToLowerInvariant() + " " + plan.CountOf(t) + "/" + plan.TargetOf(t));
            }
            foreach (var kv in plan.Count)
            {
                if (!plan.Wants(kv.Key)) sb.Append(" " + kv.Key.ToString().ToLowerInvariant() + " " + kv.Value + "/0");
            }
            sb.AppendLine();

            // D6: anybody working a trade they were not trained in, and how far along.
            var learning = new List<string>();
            foreach (FFVillager m in LoadedMembers(v.Id))
            {
                if (m.IsChild || m.TrainedTrade == m.Trade) continue;
                learning.Add(NameOf(m) + " (" + m.TrainedTrade.ToString().ToLowerInvariant() + " working as "
                             + m.Trade.ToString().ToLowerInvariant() + ", " + (int)Math.Round(m.Aptitude * 100) + "%)");
            }
            sb.AppendLine("Deaths     " + (v.Deaths == 0 ? "none"
                : v.Deaths + ", the last on day " + (int)v.LastDeathDay));
            var hurt = new List<string>();
            foreach (FFVillager m in LoadedMembers(v.Id))
            {
                if (m == null || !m.Alive || m.Wound <= 0) continue;
                hurt.Add(NameOf(m) + " " + (int)Math.Round(m.Wound * 100) + "%"
                         + (m.WoundTendedDay >= 0 && sapi.World.Calendar.TotalDays - m.WoundTendedDay < 1 ? " tended" : ""));
            }
            sb.AppendLine("Wounded    " + (hurt.Count == 0 ? "nobody" : string.Join(", ", hurt)));
            sb.AppendLine("Learning   " + (learning.Count == 0 ? "nobody: everyone works what they trained in" : string.Join(", ", learning)));
            sb.AppendLine("Needs, most pressing first:");
            var needs = Needs(v);
            if (needs.Count == 0) sb.AppendLine("  nothing pressing");
            foreach (var n in needs) sb.AppendLine("  " + n.Key.ToString().PadLeft(5) + "  " + n.Value);
            return sb.ToString().TrimEnd();
        }
    }
}

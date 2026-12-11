using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace FoundriesFrontiers
{
    /// <summary>
    /// One lot of food in the ledger: how much, how long the game keeps it fresh and then
    /// lets it rot, and how far along it is (E8). Hours are the game's own perish hours,
    /// already multiplied by the rate it was kept at.
    /// </summary>
    public class FoodBatch
    {
        [JsonProperty] public float Amount;

        /// <summary>The item's FreshHours. Negative: it does not perish.</summary>
        [JsonProperty] public float Fresh = -1;

        /// <summary>The item's TransitionHours: from the end of fresh to rot.</summary>
        [JsonProperty] public float Trans;

        [JsonProperty] public float Age;

        /// <summary>In a sealed crock (the preserver's): ages at the crock's rate.</summary>
        [JsonProperty] public bool Sealed;

        [JsonIgnore] public bool Perishes => Fresh >= 0;

        /// <summary>
        /// Raw meat the curing house can cure or smoke (the game's curedmeat barrel recipe
        /// names which). Cured and smoked lots are not meat in this sense: done once.
        /// </summary>
        [JsonProperty] public bool Meat;

        /// <summary>For a lot standing for a mixed take (a caravan's load): the share of it that never perishes.</summary>
        [JsonProperty] public float KeepsShare;

        /// <summary>Hours left before it is all rot, at a rate of one. Infinite if it does not perish.</summary>
        [JsonIgnore] public float HoursLeft => Perishes ? Math.Max(0f, Fresh + Trans - Age) : float.PositiveInfinity;

        /// <summary>Hours at a storehouse rate of one before it is all rot, sealed lots at the crock's rate.</summary>
        [JsonIgnore] public float RotHours
        {
            get
            {
                if (!Perishes) return float.PositiveInfinity;
                float r = Sealed ? FFConfig.Current.Preserving.SealedRate : 1f;
                return r <= 0 ? float.PositiveInfinity : HoursLeft / r;
            }
        }
    }

    /// <summary>
    /// Food that spoils (E8). Until 0.40.0 the ledger's food was a number that never went
    /// off, so a village could stock a summer's vegetables against a winter, and nothing it
    /// could build for food storage would have meant anything.
    ///
    /// The food pool is now held as lots (<see cref="FoodBatch"/>), each with the perish
    /// hours of the item it came in as, read from the game (<see cref="FoodLife"/>). Lots age
    /// while the storehouse is loaded, at the rate the game itself would spoil food in that
    /// storehouse (its room, its walls, the season's temperature: InWorldContainer.
    /// GetPerishRate), and rot in the game's own shape: untouched for its fresh hours, then
    /// lost evenly over its transition hours. A lot sealed in a crock ages at the crock's
    /// rate. What rots is spent from the pool and counted out like anything eaten.
    ///
    /// Eating and spending take first what will rot first, sealed lots last.
    ///
    /// The lots always add up to the pool. Anything that writes the pool without a lot
    /// (an old save, a developer command) is squared up by <see cref="SquareFood"/>, the
    /// shortfall coming in as a lot of the stock's own average life.
    /// </summary>
    public partial class VillageLedger
    {
        /// <summary>
        /// Perish hours (fresh, transition) for an item code: fresh negative if it does not
        /// perish, null if the code cannot be found. Set by the resource table.
        /// </summary>
        [JsonIgnore] public static Func<string, (float fresh, float trans)?> FoodLife;

        /// <summary>Whether an item code is raw meat the game would cure (set by ResourceTable on the server). Null: nothing is.</summary>
        [JsonIgnore] public static Func<string, bool> IsMeat;

        /// <summary>A lot of unknown food, with no lot to average from. Authored: roughly a vegetable's.</summary>
        public static float DefaultFreshHours = 336f, DefaultTransHours = 72f;

        /// <summary>Most lots kept. Beyond this the two closest in life are merged.</summary>
        private const int MaxBatches = 120;

        [JsonProperty] private List<FoodBatch> food = new List<FoodBatch>();

        [JsonProperty] private float spoiledToday, spoiledYesterday;

        /// <summary>What the last take removed, lot by lot, so a refund can put the same food back.</summary>
        [JsonIgnore] private readonly List<FoodBatch> lastTaken = new List<FoodBatch>();

        /// <summary>Food lost to rot today, and over the last whole day.</summary>
        [JsonIgnore] public float SpoiledToday => spoiledToday;
        [JsonIgnore] public float SpoiledYesterday => spoiledYesterday;

        /// <summary>The lots, oldest first. Read only.</summary>
        [JsonIgnore] public IReadOnlyList<FoodBatch> FoodBatches { get { SquareFood(); return food; } }

        /// <summary>For the self-check: the lots' total and count as they stand, without squaring them up, and any lot that is not a sane number.</summary>
        public float FoodLotsRaw(out int count, out int bad)
        {
            count = food?.Count ?? 0;
            bad = 0;
            float s = 0;
            if (food == null) return 0;
            foreach (FoodBatch b in food)
            {
                if (b == null || !float.IsFinite(b.Amount) || b.Amount < 0 || !float.IsFinite(b.Age) || b.Age < 0) { bad++; continue; }
                s += b.Amount;
            }
            return s;
        }

        /// <summary>How much of the food is sealed in crocks.</summary>
        public float SealedFood()
        {
            SquareFood();
            float s = 0;
            foreach (FoodBatch b in food) if (b.Sealed) s += b.Amount;
            return s;
        }

        /// <summary>
        /// Deposits food that keeps the life and age of a lot it was taken as elsewhere (a
        /// caravan's load), rather than arriving fresh. A real deposit in every other way.
        /// </summary>
        public void DepositFoodLike(float amount, FoodBatch like)
        {
            if (like == null) { Deposit(EnumVillageResource.Food, amount); return; }
            if (!IsAmount(amount)) return;
            int i = (int)EnumVillageResource.Food;
            Grow();
            SquareFood();
            float keeps = like.Perishes ? Math.Clamp(like.KeepsShare, 0f, 1f) * amount : amount;
            if (keeps > 0) food.Add(new FoodBatch { Amount = keeps, Fresh = -1 });
            if (amount - keeps > 0) food.Add(new FoodBatch { Amount = amount - keeps, Fresh = like.Fresh, Trans = like.Trans, Age = like.Age });
            lastTaken.Clear();
            while (food.Count > MaxBatches && MergeClosest()) { }
            stock[i] += amount;
            inToday[i] += amount;
            lifetimeIn[i] += amount;
        }

        /// <summary>The last take as one lot (amount-weighted life and age), or null if it took nothing.</summary>
        public FoodBatch LastTakenFood()
        {
            float amt = 0, f = 0, t = 0, a = 0, keeps = 0;
            bool any = false;
            foreach (FoodBatch b in lastTaken)
            {
                any = true;
                if (!b.Perishes) { keeps += b.Amount; continue; }
                amt += b.Amount; f += b.Fresh * b.Amount; t += b.Trans * b.Amount; a += b.Age * b.Amount;
            }
            if (!any) return null;
            if (amt <= 0) return new FoodBatch { Fresh = -1, KeepsShare = 1f };
            return new FoodBatch { Amount = amt, Fresh = f / amt, Trans = t / amt, Age = a / amt, KeepsShare = keeps / (amt + keeps) };
        }

        /// <summary>
        /// Puts back up to this much of what the last take removed, as it was; the rest as
        /// average food. **A refund must follow its own withdrawal with no food moving in
        /// between**: any deposit, meal, aging or sealing forgets the last take, and the refund
        /// then comes back as average food at age 0.
        /// </summary>
        private void RestoreFood(float amount)
        {
            for (int i = lastTaken.Count - 1; i >= 0 && amount > 1e-6f; i--)
            {
                FoodBatch s = lastTaken[i];
                float back = Math.Min(s.Amount, amount);
                food.Add(new FoodBatch { Amount = back, Fresh = s.Fresh, Trans = s.Trans, Age = s.Age, Sealed = s.Sealed, Meat = s.Meat });
                s.Amount -= back;
                amount -= back;
                if (s.Amount <= 1e-6f) lastTaken.RemoveAt(i);
            }
            if (amount > 1e-6f) AddFood(amount, null);
            while (food.Count > MaxBatches && MergeClosest()) { }
        }

        /// <param name="guessed">The life is a guess at a whole pool (the migration): never flagged raw meat, or a pool of grain could be cured whole.</param>
        private void AddFood(float amount, string itemCode, bool guessed = false)
        {
            if (!(amount > 0)) return;
            lastTaken.Clear();
            food ??= new List<FoodBatch>();
            (float fresh, float trans)? life = null;
            bool known = false;
            if (!string.IsNullOrEmpty(itemCode) && FoodLife != null)
            {
                try { life = FoodLife(itemCode); known = life != null; } catch (Exception) { known = false; }
            }
            float fresh, trans;
            if (known) { fresh = life.Value.fresh; trans = Math.Max(0f, life.Value.trans); }
            else AverageLife(out fresh, out trans);
            bool meat = false;
            if (known && !guessed && fresh >= 0 && IsMeat != null)
            {
                try { meat = IsMeat(itemCode); } catch (Exception) { meat = false; }
            }

            // Into today's lot of the same food, if there is one.
            for (int i = food.Count - 1; i >= 0 && i >= food.Count - 8; i--)
            {
                FoodBatch b = food[i];
                if (!b.Sealed && b.Meat == meat && b.Fresh == fresh && b.Trans == trans && b.Age < 12f)
                {
                    b.Age = (b.Age * b.Amount) / (b.Amount + amount);
                    b.Amount += amount;
                    return;
                }
            }
            food.Add(new FoodBatch { Amount = amount, Fresh = fresh, Trans = trans, Age = 0, Meat = meat });
            while (food.Count > MaxBatches && MergeClosest()) { }
        }

        /// <summary>The stock's average fresh and transition hours, weighted by amount; the default with no stock.</summary>
        private void AverageLife(out float fresh, out float trans)
        {
            float amt = 0, f = 0, t = 0, never = 0;
            if (food != null)
                foreach (FoodBatch b in food)
                {
                    if (!b.Perishes) { never += b.Amount; continue; }
                    amt += b.Amount; f += b.Fresh * b.Amount; t += b.Trans * b.Amount;
                }
            if (amt <= 0 && never > 0) { fresh = -1; trans = 0; return; }
            if (amt <= 0) { fresh = DefaultFreshHours; trans = DefaultTransHours; return; }
            fresh = f / amt;
            trans = t / amt;
        }

        /// <summary>Merges the two most alike lots of one kind (both sealed or not, both perishing or not, both raw meat or not). False if no pair can be.</summary>
        private bool MergeClosest()
        {
            int bi = -1, bj = -1;
            float gap = float.MaxValue;
            for (int i = 0; i < food.Count; i++)
                for (int j = i + 1; j < food.Count; j++)
                {
                    FoodBatch a = food[i], c = food[j];
                    if (a.Sealed != c.Sealed || a.Perishes != c.Perishes || a.Meat != c.Meat) continue;
                    float g = a.Perishes ? Math.Abs(a.HoursLeft - c.HoursLeft) + Math.Abs(a.Fresh - c.Fresh) : 0f;
                    if (g < gap) { gap = g; bi = i; bj = j; }
                }
            if (bi < 0) return false;
            FoodBatch x = food[bi], y = food[bj];
            float total = x.Amount + y.Amount;
            if (total > 0 && x.Perishes)
            {
                x.Fresh = (x.Fresh * x.Amount + y.Fresh * y.Amount) / total;
                x.Trans = (x.Trans * x.Amount + y.Trans * y.Amount) / total;
                x.Age = (x.Age * x.Amount + y.Age * y.Amount) / total;
            }
            x.Amount = total;
            food.RemoveAt(bj);
            return true;
        }

        /// <summary>
        /// Takes food from the lots, first what rots soonest whether sealed or not (a sealed
        /// lot ages at the crock's rate, so is reckoned at it). The pool itself is the caller's.
        /// </summary>
        private void TakeFood(float amount)
        {
            lastTaken.Clear();
            if (!(amount > 0) || food == null) return;
            while (amount > 1e-6f && food.Count > 0)
            {
                int pick = 0;
                for (int i = 1; i < food.Count; i++)
                    if (food[i].RotHours < food[pick].RotHours) pick = i;
                FoodBatch b = food[pick];
                float t = Math.Min(b.Amount, amount);
                lastTaken.Add(new FoodBatch { Amount = t, Fresh = b.Fresh, Trans = b.Trans, Age = b.Age, Sealed = b.Sealed, Meat = b.Meat });
                b.Amount -= t;
                amount -= t;
                if (b.Amount <= 1e-6f) food.RemoveAt(pick);
            }
        }

        /// <summary>
        /// Makes the lots add up to the pool. A shortfall (an old save, a developer command)
        /// comes in as a fresh lot of the average life; an excess is taken from what rots first.
        /// </summary>
        public void SquareFood()
        {
            Grow();
            food ??= new List<FoodBatch>();
            float sum = 0;
            for (int i = food.Count - 1; i >= 0; i--)
            {
                FoodBatch b = food[i];
                if (b == null || !float.IsFinite(b.Amount) || b.Amount <= 0 || !float.IsFinite(b.Age) || !float.IsFinite(b.Fresh) || !float.IsFinite(b.Trans))
                { food.RemoveAt(i); continue; }
                if (b.Trans < 0) b.Trans = 0;
                sum += b.Amount;
            }
            float have = stock[(int)EnumVillageResource.Food];
            float tol = Math.Max(1e-3f, ToleranceAt(have));
            if (sum < have - tol)
            {
                // A save from before lots, or a pool set outright: the item last put in, when
                // it is known, is the best guess at what the stock is.
                string code = food.Count == 0 && lastItemCode != null && lastItemCode.Length > (int)EnumVillageResource.Food
                    ? lastItemCode[(int)EnumVillageResource.Food] : null;
                AddFood(have - sum, code, guessed: true);
            }
            else if (sum > have + tol) { TakeFood(sum - have); lastTaken.Clear(); }
        }

        /// <summary>
        /// Ages the lots by <paramref name="hours"/> of game time at the storehouse's perish
        /// rate, sealed lots at <paramref name="sealedRate"/> of it, and spends what rots.
        /// Returns how much rotted.
        /// </summary>
        public float AgeFood(float hours, float rate, float sealedRate)
        {
            if (!(hours > 0) || !float.IsFinite(rate) || rate <= 0) return 0;
            SquareFood();
            lastTaken.Clear();
            float lost = 0;
            for (int i = food.Count - 1; i >= 0; i--)
            {
                FoodBatch b = food[i];
                if (!b.Perishes) continue;
                float before = b.Age;
                b.Age += hours * rate * (b.Sealed ? sealedRate : 1f);
                float end = b.Fresh + b.Trans;
                if (b.Age <= b.Fresh) continue;
                if (b.Age >= end || b.Trans <= 0) { lost += b.Amount; food.RemoveAt(i); continue; }
                // Evenly over the transition: the share of what was left that this step covered.
                float from = Math.Max(before, b.Fresh);
                float frac = (b.Age - from) / (end - from);
                float gone = b.Amount * Math.Clamp(frac, 0f, 1f);
                b.Amount -= gone;
                lost += gone;
                if (b.Amount <= 1e-6f) food.RemoveAt(i);
            }
            if (lost > 0)
            {
                int f = (int)EnumVillageResource.Food;
                float taken = Math.Min(stock[f], lost);
                stock[f] -= taken;
                outToday[f] += taken;
                spoiledToday += taken;
            }
            return lost;
        }

        /// <summary>
        /// Seals up to <paramref name="amount"/> of one unsealed lot in crocks. Nothing leaves
        /// the pool. Returns what was sealed; zero if the lot is not one of this ledger's.
        /// </summary>
        public float SealPart(FoodBatch lot, float amount)
        {
            if (lot == null || lot.Sealed || !lot.Perishes || !(amount > 0) || food == null || !food.Contains(lot)) return 0;
            lastTaken.Clear();
            float t = Math.Min(lot.Amount, amount);
            if (t >= lot.Amount - 1e-6f) { lot.Sealed = true; return t; }
            lot.Amount -= t;
            food.Add(new FoodBatch { Amount = t, Fresh = lot.Fresh, Trans = lot.Trans, Age = lot.Age, Sealed = true, Meat = lot.Meat });
            while (food.Count > MaxBatches && MergeClosest()) { }
            return t;
        }

        /// <summary>
        /// Cures or smokes up to <paramref name="amount"/> of one raw meat lot: that part
        /// starts again with the life given (cured or smoked meat), no longer raw meat.
        /// Nothing leaves the pool. Returns what was done; zero if the lot is not raw meat of
        /// this ledger's, or is sealed in a crock.
        /// </summary>
        public float CurePart(FoodBatch lot, float amount, float fresh, float trans)
        {
            if (lot == null || !lot.Meat || lot.Sealed || !lot.Perishes || !(amount > 0) || food == null || !food.Contains(lot)) return 0;
            if (!float.IsFinite(fresh) || !float.IsFinite(trans)) return 0;
            lastTaken.Clear();
            float t = Math.Min(lot.Amount, amount);
            if (t >= lot.Amount - 1e-6f)
            {
                lot.Meat = false; lot.Fresh = fresh; lot.Trans = Math.Max(0f, trans); lot.Age = 0;
                return t;
            }
            lot.Amount -= t;
            food.Add(new FoodBatch { Amount = t, Fresh = fresh, Trans = Math.Max(0f, trans), Age = 0 });
            while (food.Count > MaxBatches && MergeClosest()) { }
            return t;
        }

        /// <summary>Raw meat in the store that is not sealed: what the curing house can work.</summary>
        public float RawMeat()
        {
            SquareFood();
            float s = 0;
            if (food != null) foreach (FoodBatch b in food) if (b.Meat && !b.Sealed && b.Perishes) s += b.Amount;
            return s;
        }

        /// <summary>Food that will rot within this many hours at a rate of one, unsealed.</summary>
        public float FoodRottingWithin(float hours)
        {
            SquareFood();
            float s = 0;
            foreach (FoodBatch b in food) if (!b.Sealed && b.Perishes && b.HoursLeft <= hours) s += b.Amount;
            return s;
        }

        private void RollFoodDay()
        {
            spoiledYesterday = spoiledToday;
            spoiledToday = 0;
        }
    }
}

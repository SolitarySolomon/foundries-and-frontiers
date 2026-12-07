using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Keeps the village's animals: fills the troughs out of the village's own grain,
    /// clears the hen boxes, and culls the herd back to what the pasture can carry.
    ///
    /// Feeding is where the cost lives. Animals are a way of turning grain the village
    /// already has into meat and eggs it does not, and the whole point is that this is a
    /// trade rather than free food. A village with nothing in its food pool cannot feed
    /// a herd, the herd stops breeding, and that is a real consequence of poor farming
    /// rather than a number quietly going down somewhere.
    ///
    /// Culling reads the animal's own drop table rather than a list of meat codes here,
    /// so it gives exactly what a player butchering the same animal would get, and works
    /// unchanged for animals added by other mods.
    /// </summary>
    public class AiTaskVillagerHerder : AiTaskVillagerWork
    {
        protected override EnumTrade Trade => EnumTrade.Herder;

        protected override EnumPlotKind PlotKind => EnumPlotKind.Pasture;

        protected override int VerticalSearch => 2;

        /// <summary>
        /// How many animals a pasture will carry per hundred blocks of ground.
        ///
        /// A cap rather than a hard fence: the herd is culled back to it, which is what a
        /// herder does. Without one, a village's pasture fills up until the server is
        /// simulating four hundred chickens.
        /// </summary>
        private const float AnimalsPerHundredBlocks = 6f;

        /// <summary>Never cull below this many, or a herd culls itself out of existence.</summary>
        private const int KeepAtLeast = 4;

        /// <summary>How long to leave the herd alone after a look found nothing to cull.</summary>
        private const double CullCheckSec = 30;

        /// <summary>
        /// Slack added to the usual reach when the herder lays hands on an animal, in
        /// blocks. The walk ends within reach of the block the animal stood in, and the
        /// animal may have moved about this far since. With half a sheep's width on top
        /// the whole is about four blocks, still inside the 4.5 a player can reach.
        /// </summary>
        private const double CullDriftBlocks = 1.0;

        /// <summary>
        /// How many times one animal may be chosen again in one chase after wandering off
        /// before it is left alone for a while. A sheep that keeps walking away is not
        /// worth a shift.
        /// </summary>
        private const int MaxChases = 8;


        /// <summary>How long an animal the herder could not get to is left alone.</summary>
        private const double LeaveAloneSec = 120;

        private double nextCullCheckAt;

        /// <summary>
        /// The animal the herder is walking to, or zero.
        ///
        /// The work loop deals in block positions, so a cull rides it as the block the
        /// animal was standing in when it was chosen. That gets the walk, the give-up and
        /// the haul home from the same machinery every other job uses, rather than a
        /// second copy of them here.
        /// </summary>
        private long cullId;

        /// <summary>Where the chosen animal stood when it was chosen: the loop's target.</summary>
        private BlockPos cullPos;

        /// <summary>What the last cull is worth to the plot: one if anything was carried.</summary>
        private float cullCredit;

        /// <summary>
        /// Where the herder stood when it chose to take what it holds home before a cull.
        /// A target only so the loop's own full-hands path sends it home.
        /// </summary>
        private BlockPos haulPos;

        /// <summary>
        /// Whether the last look at the herd found it over its cap with every candidate
        /// being left alone for now. Work that is waiting, not a pasture with nothing to do.
        /// </summary>
        private bool cullsPending;

        /// <summary>
        /// Per animal in the current chase: times chosen, and when first chosen.
        ///
        /// A chase ends explicitly, never by a gap in time: the walk's own give-up takes
        /// GiveUpAfterSec, so any gap rule short enough to matter also forgives every
        /// failed walk, and an unreachable animal is then chased all shift. Ended when the
        /// task starts afresh (an interruption, a new day), when the herder goes home with
        /// full hands, and when the animal stops being a candidate.
        /// </summary>
        private readonly Dictionary<long, (int count, double since)> chases
            = new Dictionary<long, (int, double)>();

        /// <summary>
        /// Looks at the herd in a row that found culls waiting on animals being left
        /// alone. Capped, so a herd whose surplus nobody can ever reach does not hold its
        /// pasture forever.
        /// </summary>
        private int pendingLooks;

        /// <summary>
        /// How many pending looks, at CullCheckSec apart, before the idle strikes are let
        /// count again. Ten is five minutes.
        /// </summary>
        private const int MaxPendingLooks = 10;

        /// <summary>Animals given up on, and until when.</summary>
        private readonly Dictionary<long, double> leaveAloneUntil = new Dictionary<long, double>();

        public AiTaskVillagerHerder(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        protected override void OnStart()
        {
            base.OnStart();

            // A fresh run is a fresh chase. A walk in progress belongs to one run of the
            // task, so a chase begun before a night's sleep must not be held against the
            // animal in the morning.
            chases.Clear();
        }

        protected override bool IsTarget(Block block, BlockPos pos)
        {
            // The animal stands in air, so this comes before the air test. Asked every
            // tick of the work step: an animal that has walked out of reach sends the
            // herder back to choose again, at wherever it is now, rather than swinging at
            // empty air.
            if (IsCullTarget(pos)) return CullStillOn(out Entity animal) && WithinReachOf(animal);
            if (IsHaulTarget(pos)) return Villager.IsCarrying;

            if (block == null || block.Id == 0) return false;

            BlockEntity be = entity.World.BlockAccessor.GetBlockEntity(pos);
            if (be is BlockEntityTrough trough) return !trough.IsFull && CanAffordFeed();
            // Count what is actually collectable, not what is in the box. A nest holding
            // nothing but fertilised eggs looks full and yields nothing, and asking the
            // wrong question here left a herder walking to the same nest forever.
            if (be is BlockEntityHenBox box) return CollectableEggs(box) > 0;

            return false;
        }

        protected override bool Work(BlockPos pos)
        {
            if (IsCullTarget(pos)) return CullChosen();

            if (IsHaulTarget(pos))
            {
                // Not work: the loop's own way of being told "take what you hold home".
                DeferForFullHands = Villager.IsCarrying;
                return false;
            }

            BlockEntity be = entity.World.BlockAccessor.GetBlockEntity(pos);

            if (be is BlockEntityTrough trough) return FillTrough(trough, pos);
            if (be is BlockEntityHenBox box) return CollectEggs(box, pos);

            return false;
        }

        /// <summary>
        /// Troughs and nests first. A pasture with full troughs and empty nest boxes is
        /// not idle: it is time to look at the herd.
        ///
        /// The cull used to run from OnNothingToDo, which meant it happened at a distance:
        /// the herder stood wherever the scan left them and the animal vanished from across
        /// the field. Now the animal is a target like any other, walked to and checked again
        /// on arrival.
        /// </summary>
        protected override BlockPos FindWork(Village village, VillagePlot plot)
        {
            // Whatever was chosen last time is finished with, one way or another. Cleared
            // before the block scan so no block the scan looks at is taken for an animal.
            cullId = 0;
            cullPos = null;
            cullCredit = 0;
            haulPos = null;

            BlockPos block = base.FindWork(village, plot);
            if (block != null || plot == null) return block;

            return ChooseCull(plot);
        }

        /// <summary>
        /// Only a cull that carried something home counts as a day's use of the pasture.
        /// </summary>
        protected override float PlotCreditFor(BlockPos done)
            => IsCullTarget(done) ? cullCredit : 1f;

        // --- feeding ------------------------------------------------------------------

        private bool CanAffordFeed()
        {
            Village village = Home;
            return village != null && village.Ledger.CanAfford(EnumVillageResource.Food, FeedCost);
        }

        /// <summary>
        /// Puts something the trough will accept into it, paid for out of the food pool.
        ///
        /// What goes in comes from the trough's own content list rather than a guess:
        /// each trough declares what it takes and how much of it makes one fill level,
        /// so the right answer is already sitting on the block entity.
        /// </summary>
        private bool FillTrough(BlockEntityTrough trough, BlockPos pos)
        {
            Village village = Home;
            if (village == null) return false;

            ContentConfig[] configs = trough.contentConfigs;
            if (configs == null || configs.Length == 0) return false;

            foreach (ContentConfig config in configs)
            {
                if (config?.Content == null || config.QuantityPerFillLevel <= 0) continue;

                config.Content.Resolve(entity.World, "[F&F] trough feed");
                ItemStack stack = config.Content.ResolvedItemstack?.Clone();
                if (stack == null) continue;

                stack.StackSize = config.QuantityPerFillLevel;

                if (!Registry.Spend(village, EnumVillageResource.Food, FeedCost)) return false;

                ItemSlot slot = trough.Inventory?[0];
                if (slot == null)
                {
                    Registry.Unspend(village, EnumVillageResource.Food, FeedCost);
                    return false;
                }

                if (slot.Empty)
                {
                    slot.Itemstack = stack;
                }
                else if (slot.Itemstack.Satisfies(stack))
                {
                    slot.Itemstack.StackSize += stack.StackSize;
                }
                else
                {
                    Registry.Unspend(village, EnumVillageResource.Food, FeedCost);
                    continue;
                }

                slot.MarkDirty();
                trough.MarkDirty(true);
                entity.Api.Logger.VerboseDebug("[F&F] Trough at {0} filled with {1}", pos, stack.GetName());
                return true;
            }

            return false;
        }

        /// <summary>Food value spent on one fill level of feed.</summary>
        private static float FeedCost => 3f;

        // --- eggs ----------------------------------------------------------------------

        /// <summary>
        /// How many eggs in this nest the village may actually take.
        ///
        /// A fertile egg is a chicken the village has not got yet, so it is left alone.
        /// That makes "how many eggs are here" and "how many can I have" different
        /// questions, and both callers have to ask the second one.
        /// </summary>
        private static int CollectableEggs(BlockEntityHenBox box)
        {
            InventoryBase inv = box?.Inventory;
            if (inv == null) return 0;

            int n = 0;
            for (int i = 0; i < inv.Count; i++)
            {
                ItemStack stack = inv[i]?.Itemstack;
                if (stack == null) continue;
                if (IsFertile(stack)) continue;
                n += stack.StackSize;
            }
            return n;
        }

        private static bool IsFertile(ItemStack stack)
            => stack?.Attributes?.HasAttribute("chick") == true;

        private bool CollectEggs(BlockEntityHenBox box, BlockPos pos)
        {
            InventoryBase inv = box.Inventory;
            if (inv == null) return false;

            int taken = 0;
            bool handsFull = false;
            for (int i = 0; i < inv.Count; i++)
            {
                ItemSlot slot = inv[i];
                if (slot?.Itemstack == null) continue;
                if (IsFertile(slot.Itemstack)) continue;

                int got = Harvest(slot.Itemstack);
                if (got <= 0)
                {
                    // Holding meat from a cull, or a full load of eggs. Either way this
                    // nest is still worth coming back to.
                    // An egg the village has no pool for is not a reason to go home.
                    if (Villager.IsCarrying && CachedTable?.Classify(slot.Itemstack) != null) handsFull = true;
                    continue;
                }

                slot.Itemstack.StackSize -= got;
                if (slot.Itemstack.StackSize <= 0) slot.Itemstack = null;
                slot.MarkDirty();
                taken += got;
            }

            if (taken > 0) box.MarkDirty(true);

            // Nothing taken because the hands could not take it: tell the loop to go home
            // first, rather than have it skip the nest as unworkable for a while.
            if (taken == 0 && handsFull) DeferForFullHands = true;

            return taken > 0;
        }

        // --- culling ---------------------------------------------------------------------

        /// <summary>An animal that will not be reached says nothing about the next trough or nest.</summary>
        protected override bool EscalatesBackoff(BlockPos target) => !IsCullTarget(target);

        /// <summary>Whether this position is the animal the herder is out to cull.</summary>
        private bool IsCullTarget(BlockPos pos)
            => cullId != 0 && cullPos != null && pos != null && pos.Equals(cullPos);

        /// <summary>The pasture's cap: what its ground carries, never below the floor.</summary>
        private static int CapOf(VillagePlot plot)
            => Math.Max(KeepAtLeast, (int)(plot.Area * AnimalsPerHundredBlocks / 100f));

        /// <summary>
        /// The village's own animals standing in this pasture right now.
        ///
        /// A player's animals standing in the pasture are not the village's herd, so they
        /// do not count toward its cap either. Counting them would have the village cull
        /// its own stock to make room for somebody else's.
        /// </summary>
        private List<Entity> Census(VillagePlot plot)
        {
            Entity[] nearby = entity.World.GetEntitiesAround(
                plot.Centre.ToVec3d().Add(0.5, 0, 0.5),
                Math.Max(plot.Width, plot.Length),
                Math.Max(8, VerticalSearch * 4),
                e => IsLivestock(e) && IsTheVillagesToCull(e) && plot.Contains(e.Pos.AsBlockPos));

            return new List<Entity>(nearby ?? Array.Empty<Entity>());
        }

        /// <summary>
        /// The animals that may be culled from this herd, best first. Adults only, none at
        /// all unless the herd is over its cap, and never one the herd needs to breed.
        ///
        /// **What breeding needs, read from the 1.22.7 assets and EntityBehaviorMultiply.**
        /// A sheep, goat or pig carries its sex in a `gender` variant, so the code ends in
        /// `-male` or `-female`, and a chicken carries it in its `age` variant as `hen` or
        /// `rooster`. The engine has no other notion of sex. Only the female's multiply
        /// behaviour is enabled, and it will not take unless an adult male whose code
        /// matches `requiresNearbyEntityCode(s)` stands within `requiresNearbyEntityRange`
        /// (10 blocks for the hooved animals, 12 for the rooster a hen needs to lay a
        /// fertile egg). The required code carries the female's `{type}`, so a bighorn ewe
        /// needs a bighorn ram and a mouflon ram is no use to her. Hence the grouping by
        /// breed below. A pig's `elder` boar also counts, so a breed's males are counted
        /// whatever their age.
        ///
        /// Within each breed: one male is always kept, the youngest there is. At least
        /// MinFemalesKept females are kept, the youngest there are. Everything else is
        /// surplus, culled in this order: old surplus males, surplus males, old surplus
        /// females, surplus females. An animal whose sex cannot be read (another mod's
        /// livestock with no such variant) takes the female ranks and no floor, which is
        /// exactly how every animal was treated before sex was read at all.
        /// </summary>
        private List<Entity> CullOrder(List<Entity> herd, int cap)
        {
            var order = new List<Entity>();
            int over = herd.Count - cap;
            if (over <= 0) return order;

            var breeds = new Dictionary<string, Breed>();
            foreach (Entity animal in herd)
            {
                if (!IsAdult(animal)) continue;

                string key = BreedOf(animal);
                if (!breeds.TryGetValue(key, out Breed breed)) breeds[key] = breed = new Breed();

                switch (SexOf(animal))
                {
                    case EnumSex.Male: breed.Males.Add(animal); break;
                    case EnumSex.Female: breed.Females.Add(animal); break;
                    default: breed.Unknown.Add(animal); break;
                }
            }

            var ranked = new List<(Entity animal, int rank, int breedSize)>();
            foreach (Breed breed in breeds.Values)
            {
                int size = breed.Males.Count + breed.Females.Count + breed.Unknown.Count;

                // Old first, so what is kept is the young and what is culled is the old.
                // A stable sort keeps the census order among equals, which is what the
                // cull went by before.
                SortOldFirst(breed.Males);
                SortOldFirst(breed.Females);

                // The last male in the list is the youngest, and he stays.
                for (int i = 0; i < breed.Males.Count - 1; i++)
                {
                    Entity m = breed.Males[i];
                    ranked.Add((m, IsOld(m) ? 0 : 1, size));
                }

                for (int i = 0; i < breed.Females.Count - MinFemalesKept; i++)
                {
                    Entity f = breed.Females[i];
                    ranked.Add((f, IsOld(f) ? 2 : 3, size));
                }

                foreach (Entity u in breed.Unknown)
                {
                    ranked.Add((u, IsOld(u) ? 2 : 3, size));
                }
            }

            // Best first by rank; among equals, from the biggest breed, so a pasture with
            // two breeds in it is thinned where it is thickest. Insertion order breaks
            // the last tie so the result does not depend on the sort's mood.
            var indexed = new List<(Entity animal, int rank, int breedSize, int at)>(ranked.Count);
            for (int i = 0; i < ranked.Count; i++)
            {
                indexed.Add((ranked[i].animal, ranked[i].rank, ranked[i].breedSize, i));
            }
            indexed.Sort((a, b) =>
            {
                int c = a.rank.CompareTo(b.rank);
                if (c != 0) return c;
                c = b.breedSize.CompareTo(a.breedSize);
                return c != 0 ? c : a.at.CompareTo(b.at);
            });

            foreach (var r in indexed) order.Add(r.animal);
            return order;
        }

        /// <summary>
        /// Females of each breed never culled. With the one male kept, this is the four
        /// head KeepAtLeast describes: the smallest herd that still breeds.
        /// </summary>
        private const int MinFemalesKept = KeepAtLeast - 1;

        private enum EnumSex { Unknown, Male, Female }

        /// <summary>One breed's adults in a pasture, sorted by sex.</summary>
        private sealed class Breed
        {
            public readonly List<Entity> Males = new List<Entity>();
            public readonly List<Entity> Females = new List<Entity>();
            public readonly List<Entity> Unknown = new List<Entity>();
        }

        /// <summary>
        /// Code segments that say an animal's sex, from the vanilla 1.22.7 entity files:
        /// the `gender` variant of sheep, goat and pig, and the chicken's `age` variant.
        /// </summary>
        private static readonly Dictionary<string, EnumSex> SexWords = new Dictionary<string, EnumSex>
        {
            ["male"] = EnumSex.Male,
            ["female"] = EnumSex.Female,
            ["rooster"] = EnumSex.Male,
            ["hen"] = EnumSex.Female
        };

        /// <summary>Code segments that are a life stage rather than part of the breed.</summary>
        private static readonly HashSet<string> AgeWords = new HashSet<string>
        {
            "adult", "elder", "old", "baby", "juvenile", "henpoult", "roosterpoult"
        };

        /// <summary>
        /// An animal's sex, from its variant if the entity type declares a `gender` or
        /// `sex` group, otherwise from the segments of its code. Unknown when neither
        /// says, which is the fallback for another mod's livestock.
        /// </summary>
        private static EnumSex SexOf(Entity e)
        {
            var variant = e.Properties?.Variant;
            if (variant != null)
            {
                if (variant.TryGetValue("gender", out string g) && SexWords.TryGetValue(g ?? "", out EnumSex s1)) return s1;
                if (variant.TryGetValue("sex", out string x) && SexWords.TryGetValue(x ?? "", out EnumSex s2)) return s2;
            }

            string path = e.Code?.Path;
            if (path == null) return EnumSex.Unknown;

            EnumSex found = EnumSex.Unknown;
            foreach (string seg in path.Split('-'))
            {
                if (!SexWords.TryGetValue(seg, out EnumSex s)) continue;

                // Two different answers in one code is not something to guess at.
                if (found != EnumSex.Unknown && found != s) return EnumSex.Unknown;
                found = s;
            }
            return found;
        }

        /// <summary>
        /// Which animals can breed with which: the code with its sex and life stage taken
        /// out, so sheep-bighorn-adult-male and sheep-bighorn-adult-female are both
        /// sheep-bighorn, and chicken-hen and chicken-rooster are both chicken. This is
        /// the same match the multiply behaviour makes through `{type}`.
        /// </summary>
        private static string BreedOf(Entity e)
        {
            string path = e.Code?.Path ?? "";
            var keep = new List<string>();
            foreach (string seg in path.Split('-'))
            {
                if (SexWords.ContainsKey(seg) || AgeWords.Contains(seg)) continue;
                keep.Add(seg);
            }
            return (e.Code?.Domain ?? "") + ":" + string.Join("-", keep);
        }

        /// <summary>Old, by the game's own life stage. Vanilla has one: the elder pig.</summary>
        private static bool IsOld(Entity e)
        {
            string path = e.Code?.Path;
            if (path == null) return false;
            foreach (string seg in path.Split('-'))
            {
                if (seg == "elder" || seg == "old") return true;
            }
            return false;
        }

        /// <summary>Stable sort, old animals first.</summary>
        private static void SortOldFirst(List<Entity> animals)
        {
            var old = new List<Entity>();
            var young = new List<Entity>();
            foreach (Entity a in animals) (IsOld(a) ? old : young).Add(a);
            animals.Clear();
            animals.AddRange(old);
            animals.AddRange(young);
        }

        /// <summary>
        /// Picks the animal to walk to, if the herd is over its cap, and answers where it
        /// stands. Null when there is nothing to cull or nothing the herder can get to.
        /// </summary>
        private BlockPos ChooseCull(VillagePlot plot)
        {
            if (Now < nextCullCheckAt)
            {
                // Waiting on an animal that is being left alone is still work waiting.
                // Without this the base loop counts each idle look as a strike and gives
                // the pasture up as worked out while its herd is over the cap.
                if (cullsPending) scanTruncated = true;
                return null;
            }

            List<Entity> herd = Census(plot);
            int cap = CapOf(plot);
            List<Entity> order = CullOrder(herd, cap);
            cullsPending = false;

            if (leaveAloneUntil.Count > 64) leaveAloneUntil.Clear();

            // An animal no longer a candidate (culled, grown out of the surplus, roped by
            // a player, wandered off the pasture) is out of its chase.
            if (chases.Count > 0)
            {
                var stillCandidates = new HashSet<long>();
                foreach (Entity a in order) stillCandidates.Add(a.EntityId);
                var ended = new List<long>();
                foreach (long id in chases.Keys) if (!stillCandidates.Contains(id)) ended.Add(id);
                foreach (long id in ended) chases.Remove(id);
            }

            foreach (Entity animal in order)
            {
                long id = animal.EntityId;

                // An animal standing on a player's land claim is not culled, even one that
                // wandered there off the pasture's own ground.
                if (!OnUnclaimedGround(animal)) continue;

                if (leaveAloneUntil.TryGetValue(id, out double until))
                {
                    if (Now < until) continue;
                    leaveAloneUntil.Remove(id);
                }

                // Something to cull, and the hands are not empty. Go home with what is
                // held first, rather than walk to the animal and then home: the carcass
                // needs empty hands. A partial load of eggs would otherwise sit in them
                // for as long as the herd stayed over its cap.
                if (Villager.IsCarrying)
                {
                    // The trip home is not the animals' fault.
                    chases.Clear();
                    haulPos = entity.Pos.AsBlockPos;
                    return haulPos.Copy();
                }

                // Chosen again in the same chase: it wandered off, or the walk to it
                // failed. Limited by count and by time, so one animal cannot eat the shift.
                // The time limit is the walk's own give-up, so an animal nobody can reach
                // is let go after the same wait as an unreachable block.
                (int count, double since) chase = chases.TryGetValue(id, out var c) ? c : (0, Now);
                chase.count++;
                if (chase.count > MaxChases || Now - chase.since > FFConfig.Current.Work.GiveUpAfterSec)
                {
                    chases.Remove(id);
                    leaveAloneUntil[id] = Now + LeaveAloneSec;
                    entity.Api.Logger.Notification(
                        "[F&F] {0} could not get to {1} to cull it and is leaving it alone for now.",
                        Label(), animal.Code);
                    continue;
                }
                chases[id] = chase;

                pendingLooks = 0;
                cullId = id;
                cullPos = SpotOf(animal);
                return cullPos.Copy();
            }

            // Nothing over the cap, or nothing over it the herder may take or reach. The
            // second is work waiting, and says so to the loop.
            if (order.Count > 0 && pendingLooks < MaxPendingLooks)
            {
                pendingLooks++;
                cullsPending = true;
                scanTruncated = true;
            }
            else if (order.Count == 0)
            {
                pendingLooks = 0;
            }
            nextCullCheckAt = Now + CullCheckSec;
            return null;
        }

        /// <summary>
        /// Whether the chosen animal is still there to be culled: alive, still the
        /// village's, still in the pasture, still grown.
        /// </summary>
        private bool CullStillOn(out Entity animal)
        {
            animal = cullId == 0 ? null : entity.World.GetEntityById(cullId);
            if (animal == null || cullPos == null) return false;

            if (!IsLivestock(animal) || !IsTheVillagesToCull(animal) || !IsAdult(animal)) return false;

            // The ground outside the pasture is the player's, and so is anything standing
            // on it. So is anything standing on land a player has claimed.
            return Plot != null && Plot.Contains(animal.Pos.AsBlockPos) && OnUnclaimedGround(animal);
        }

        /// <summary>Whether no land claim that stops this village covers the animal's column.</summary>
        private bool OnUnclaimedGround(Entity animal)
        {
            BlockPos at = animal?.Pos?.AsBlockPos;
            return at != null && LandClaims.AreaAllows(Home, at.X, at.Z, at.X, at.Z);
        }

        /// <summary>
        /// The block to walk to for this animal: the one it stands in, unless that holds a
        /// block entity. A hen sitting in a nest box floors to the box, and a cull that
        /// falls through has the loop skip its target for a while, which would blacklist
        /// the nest. The block above serves as well for walking to.
        /// </summary>
        private BlockPos SpotOf(Entity animal)
        {
            BlockPos pos = animal.Pos.AsBlockPos;
            if (entity.World.BlockAccessor.GetBlockEntity(pos) != null) pos = pos.UpCopy();
            return pos;
        }

        /// <summary>Whether this position is the go-home-first marker.</summary>
        private bool IsHaulTarget(BlockPos pos)
            => haulPos != null && pos != null && pos.Equals(haulPos);

        /// <summary>
        /// Whether the herder is close enough to lay hands on the animal: the usual reach,
        /// plus the drift the work step allows, plus half the animal's own width.
        /// </summary>
        private bool WithinReachOf(Entity animal)
        {
            double r = FFConfig.Current.Work.ReachBlocks + CullDriftBlocks
                + (animal.SelectionBox?.XSize ?? 1f) / 2.0;
            double dx = entity.Pos.X - animal.Pos.X;
            double dy = entity.Pos.Y - animal.Pos.Y;
            double dz = entity.Pos.Z - animal.Pos.Z;
            return dx * dx + dy * dy + dz * dz <= r * r;
        }

        /// <summary>
        /// Culls the animal the herder walked to, standing beside it.
        ///
        /// Everything is asked again first, because the herd can change while the herder
        /// walks: a lamb grows up, a player ropes a ewe, another animal is born and changes
        /// which one is surplus. The drops come from the animal's own table, so this gives
        /// the same meat, hide and fat a player would have got.
        /// </summary>
        private bool CullChosen()
        {
            Village village = Home;
            if (village == null || Plot == null) return false;

            if (!CullStillOn(out Entity animal)) return false;
            if (!WithinReachOf(animal)) return false;

            // Still over the cap, and still one the herd can spare.
            List<Entity> herd = Census(Plot);
            int cap = CapOf(Plot);
            if (!CullOrder(herd, cap).Exists(e => e.EntityId == animal.EntityId)) return false;

            // One animal is more than one pair of hands holds, and the hands hold one kind
            // of thing at a time. Starting a cull with them already full of eggs would put
            // every scrap of the carcass on the ground. Take what is held home first: the
            // loop comes back for the animal afterwards.
            if (Villager.IsCarrying)
            {
                // Rare now that ChooseCull sends full hands home first, but the hands can
                // still fill on the way. Not the animal's fault, so not part of its chase.
                chases.Remove(animal.EntityId);
                DeferForFullHands = true;
                return false;
            }

            List<ItemStack> carcass = RollCarcass(animal);

            // Removed, not Death. Dying leaves a carcass the game lets anyone harvest for
            // the same table we have just rolled, so a cull would give its meat twice.
            // Removed fires no death event and spawns nothing, which is right only because
            // the drops are in hand by now.
            animal.Die(EnumDespawnReason.Removed);
            chases.Remove(animal.EntityId);

            int carried = 0;
            int spilled = 0;
            foreach (ItemStack stack in carcass)
            {
                int got = Harvest(stack);
                carried += got;

                // What will not fit lands where the animal stood, rather than ceasing to
                // exist. A player walking through the pasture finds the hide.
                if (got < stack.StackSize)
                {
                    ItemStack rest = stack.Clone();
                    rest.StackSize = stack.StackSize - got;
                    spilled += rest.StackSize;
                    entity.World.SpawnItemEntity(rest, animal.Pos.XYZ.Add(0, 0.5, 0));
                }
            }

            entity.Api.Logger.Notification(
                "[F&F] {0} culled {1} from a herd of {2} (cap {3}): carried {4}, left {5} on the ground.",
                Label(), animal.Code, herd.Count, cap, carried, spilled);

            // Credited for what somebody actually carried, not for the animal. A cull that
            // produced nothing is not a day's use of a pasture.
            cullCredit = carried > 0 ? 1f : 0f;

            // The animal is gone either way, so this reports that something happened. The
            // credit above is what decides whether the plot was worked.
            return true;
        }

        /// <summary>
        /// What butchering this animal gives, rolled now, while it is still alive.
        ///
        /// **The meat is not in the entity's drop list.** Vintage Story keeps an animal's
        /// meat, hide and fat in its harvestable behaviour, and the top-level `drops` of a
        /// vanilla sheep is an empty array, checked in the 1.22.7 asset. That is why a
        /// killed sheep drops nothing until its carcass is harvested. Reading
        /// `Properties.Drops` alone, which this used to do, culled the whole herd for
        /// nothing and logged a successful cull.
        ///
        /// The game's own roll cannot be called. `EntityBehaviorHarvestable.GenerateDrops`
        /// reads `byPlayer.Entity.Stats` with no null check, so with no player it throws,
        /// and its drop table is a protected field. So this reads the same table from the
        /// same place the behaviour reads it at load (its own entry in the entity's server
        /// behaviours) and rolls it the way GenerateDrops does, with the villager standing
        /// in for the player: the villager's loot stat, the animal's weight on anything
        /// edible, a tool-gated drop only for the tool in hand, LastDrop honoured. Decompiled
        /// from VSEssentials 1.22.7, not remembered.
        ///
        /// The top-level drops are added through `Entity.GetDrops`, which the engine
        /// already makes safe for a null player, so a modded animal with a plain drop list
        /// still gives what it gives.
        /// </summary>
        private List<ItemStack> RollCarcass(Entity animal)
        {
            var result = new List<ItemStack>();
            IWorldAccessor world = entity.World;

            ItemStack[] plain = null;
            try { plain = animal.GetDrops(world, animal.Pos.AsBlockPos, null); }
            catch (Exception ex)
            {
                entity.Api.Logger.Warning("[F&F] {0} threw rolling its drops for a cull: {1}", animal.Code, ex.Message);
            }
            if (plain != null)
            {
                foreach (ItemStack s in plain)
                {
                    if (s != null && s.StackSize > 0) result.Add(s);
                }
            }

            // No early return when this is null: the extras further down still apply to an
            // animal with no harvestable table of its own.
            BlockDropItemStack[] drops = HarvestableDropsOf(animal) ?? Array.Empty<BlockDropItemStack>();

            bool mechanical = animal.Properties?.Attributes?["isMechanical"].AsBool() == true;
            float lootRate = mechanical ? 1f : entity.Stats.GetBlended("animalLootDropRate");
            float weight = animal.GetBehavior<EntityBehaviorHarvestable>()?.AnimalWeight ?? 1f;
            EnumTool? inHand = entity.RightHandItemSlot?.Itemstack?.Collectible?.Tool;

            foreach (BlockDropItemStack drop in drops)
            {
                if (drop == null) continue;
                if (drop.Tool.HasValue && drop.Tool != inHand) continue;
                if (!drop.Resolve(world, "[F&F] herder cull ", animal.Code)) continue;

                ItemStack proto = drop.ResolvedItemstack;
                if (proto?.Collectible == null) continue;

                float mult = 1f;
                if (drop.DropModbyStat != null) mult = entity.Stats.GetBlended(drop.DropModbyStat);

                // The animal's condition only scales what can be eaten, the same as the game.
                bool edible = proto.Collectible.GetNutritionProperties(world, proto, entity) != null;
                if (!edible)
                {
                    ItemStack smelted = proto.Collectible.GetCombustibleProperties(world, proto, null)?.SmeltedStack?.ResolvedItemstack;
                    edible = smelted?.Collectible?.GetNutritionProperties(world, smelted, entity) != null;
                }
                if (edible) mult *= weight;

                ItemStack stack = drop.GetNextItemStack(lootRate * mult);
                if (stack == null || stack.StackSize <= 0) continue;

                if (stack.Collectible is IResolvableCollectible resolvable)
                {
                    var dummy = new DummySlot(stack);
                    resolvable.Resolve(dummy, world);
                    stack = dummy.Itemstack;
                    if (stack == null || stack.StackSize <= 0) continue;
                }

                AddSplit(result, stack);
                if (drop.LastDrop) break;
            }

            // The extras other behaviours add to a harvest, the same as GenerateDrops
            // asks for. Vanilla's antler growth is one: sheep, goats and pigs carry it, and
            // leaving this out lost their horns and tusks. Each is called with no player,
            // which the game never does, so one that cannot cope is logged and skipped
            // rather than allowed to take the cull down with it.
            List<IHarvestableDrops> extras = animal.GetInterfaces<IHarvestableDrops>();
            if (extras != null)
            {
                foreach (IHarvestableDrops extra in extras)
                {
                    try
                    {
                        ItemStack[] more = extra.GetHarvestableDrops(world, animal.Pos.AsBlockPos, null);
                        if (more == null) continue;
                        foreach (ItemStack s in more)
                        {
                            if (s != null && s.StackSize > 0) AddSplit(result, s);
                        }
                    }
                    catch (Exception ex)
                    {
                        entity.Api.Logger.Warning(
                            "[F&F] {0} on {1} threw giving harvest drops with no player: {2}",
                            extra.GetType().Name, animal.Code, ex.Message);
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Adds a stack in pieces no larger than its own maximum, the way GenerateDrops
        /// does, so nothing downstream ever handles an impossible stack.
        /// </summary>
        private static void AddSplit(List<ItemStack> into, ItemStack stack)
        {
            int max = Math.Max(1, stack.Collectible?.MaxStackSize ?? 1);
            while (stack.StackSize > max)
            {
                ItemStack part = stack.GetEmptyClone();
                part.StackSize = max;
                stack.StackSize -= max;
                into.Add(part);
            }
            into.Add(stack);
        }

        /// <summary>The drops entry of this animal's harvestable behaviour, or null.</summary>
        private static BlockDropItemStack[] HarvestableDropsOf(Entity animal)
        {
            JsonObject[] behaviours = animal.Properties?.Server?.BehaviorsAsJsonObj;
            if (behaviours == null) return null;

            foreach (JsonObject b in behaviours)
            {
                if (b == null || b["code"].AsString() != "harvestable") continue;

                // Another mod's animal may write its drops in some other shape, and a throw
                // here comes out of the tick and stalls the herder every tick after.
                try
                {
                    return b["drops"].AsObject<BlockDropItemStack[]>();
                }
                catch (Exception e)
                {
                    animal.World.Logger.Warning("[F&F] Could not read the harvest drops of {0}: {1}", animal.Code, e.Message);
                    return null;
                }
            }
            return null;
        }

        /// <summary>
        /// The kinds of animal a herder keeps. Farm animals only.
        ///
        /// Hare and rabbit used to be on this list. They are wild animals, so a pasture
        /// counted every one that hopped across it toward the cap and then deleted it.
        /// </summary>
        private static bool IsLivestock(Entity e)
        {
            if (e == null || !e.Alive) return false;
            if (e is EntityPlayer || e is FFVillager) return false;

            string path = e.Code?.Path;
            if (path == null) return false;

            // config/compat.json's livestockPrefixes, so a mod's farm animals can be added.
            return CompatLists.StartsWithAny(path, CompatLists.LivestockPrefixes);
        }

        /// <summary>
        /// Whether nobody has laid a claim to this animal that the game can see.
        ///
        /// **The ground belongs to the player, and so do their animals.** A pasture is
        /// sited by the village on ground the player never agreed to, animals wander, and
        /// the cull is a deletion with no death event and no corpse. So any sign a player
        /// has made an animal theirs is a hard no:
        ///
        /// - `ownedby`, the game's own ownership marker, which `EntityBehaviorOwnable`
        ///   reads and clears itself when it is stale, so its presence means it is live.
        /// - `clothIds`, which `EntityBehaviorRopeTieable` writes when the animal is on a
        ///   rope.
        /// - a name tag with a name in it.
        ///
        /// All three attribute names decompiled from the 1.22.7 behaviours. This still
        /// cannot tell a player's unmarked sheep in an unfenced field from the village's
        /// own, because the game records nothing that would. The village does not record
        /// it either yet, and until it does an unmarked animal in a village pasture is
        /// treated as the village's.
        /// </summary>
        private static bool IsTheVillagesToCull(Entity e)
        {
            if (e?.WatchedAttributes == null) return false;

            if (e.WatchedAttributes.GetTreeAttribute("ownedby") != null) return false;
            if (e.WatchedAttributes.HasAttribute("clothIds")) return false;

            string name = e.WatchedAttributes.GetTreeAttribute("nametag")?.GetString("name");
            if (!string.IsNullOrEmpty(name)) return false;

            return true;
        }

        /// <summary>
        /// Grown, by the game's own growth attribute where there is one. Codes ending in
        /// a life stage such as chicken-baby are the other half of the same question.
        ///
        /// A poult is a half-grown chicken (chicken-henpoult, chicken-roosterpoult), which
        /// grows for 72 or 80 hours. The growth test alone called it grown after 24, so the
        /// herder culled young hens and counted a young rooster as the flock's male.
        /// </summary>
        private static bool IsAdult(Entity e)
        {
            string path = e.Code?.Path ?? "";
            if (path.Contains("-baby") || path.Contains("-chick") || path.Contains("-lamb")) return false;
            if (path.EndsWith("poult", StringComparison.Ordinal)) return false;

            ITreeAttribute grow = e.WatchedAttributes?.GetTreeAttribute("grow");
            if (grow == null) return true;

            return grow.GetDouble("timeSpawned", 0) > 0
                ? e.World.Calendar.TotalHours - grow.GetDouble("timeSpawned") > 24
                : true;
        }
    }
}

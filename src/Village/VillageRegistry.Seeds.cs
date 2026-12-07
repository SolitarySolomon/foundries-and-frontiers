using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The seed store: what a village has to plant with, where it came from, and what
    /// happens when it runs out.
    ///
    /// This exists because of a bug that looked like a graphics glitch and was not.
    /// Farmers were seen planting rice and cassava in a temperate valley, crops the
    /// village had never seen a seed of, because sowing charged half a unit of the food
    /// pool and then asked the catalogue for a crop at random. Food is not seed. A
    /// village that has eaten well does not thereby have cassava.
    ///
    /// So seed is a real thing that is counted. It is granted once at founding, spent
    /// one per square sown, and recovered from what a reaped crop actually drops, which
    /// is the game's own drop table rather than a number written here.
    /// </summary>
    public partial class VillageRegistry
    {
        /// <summary>How many seeds a village holds of one kind.</summary>
        public int SeedCount(Village village, string seedCode)
        {
            if (village?.SeedStock == null || seedCode == null) return 0;
            return village.SeedStock.TryGetValue(seedCode, out int had) ? had : 0;
        }

        /// <summary>
        /// Takes one seed, or refuses. Refusing is the point: a village with no seed
        /// cannot plant, and that is a state the design wants to be reachable.
        /// </summary>
        public bool TakeSeed(Village village, string seedCode)
        {
            if (village?.SeedStock == null || seedCode == null) return false;
            if (!village.SeedStock.TryGetValue(seedCode, out int had) || had <= 0) return false;

            if (had <= 1) village.SeedStock.Remove(seedCode);
            else village.SeedStock[seedCode] = had - 1;

            return true;
        }

        /// <summary>
        /// Puts seed in, and answers how many actually went in rather than how many were
        /// offered. The difference matters at the cap: a caller that believes it stored
        /// forty when it stored none has quietly deleted forty seeds.
        /// </summary>
        public int AddSeed(Village village, string seedCode, int count)
        {
            if (village == null || seedCode == null || count <= 0) return 0;
            village.SeedStock ??= new Dictionary<string, int>();

            village.SeedStock.TryGetValue(seedCode, out int had);

            // Capped, because a village that has farmed for ten years should not be
            // sitting on a hundred thousand turnip seeds in a save file.
            //
            // Already at or over the cap does nothing at all. Clamping unconditionally
            // would quietly cut a village's store down to the cap the first time anybody
            // added to it, which is the silent seed deletion this method was rewritten to
            // stop, arriving by the front door.
            int cap = FFConfig.Current.Work.SeedStockCap;
            if (had >= cap) return 0;

            int now = Math.Min(had + count, cap);
            village.SeedStock[seedCode] = now;

            return now - had;
        }

        /// <summary>
        /// The seed code a village would most like to sow right now: whichever of the
        /// kinds it holds it has the most of. Null when the store is empty.
        /// </summary>
        public string BestSeed(Village village)
        {
            if (village?.SeedStock == null) return null;

            string best = null;
            int bestCount = 0;

            foreach (var kv in village.SeedStock)
            {
                if (kv.Value <= bestCount) continue;
                best = kv.Key;
                bestCount = kv.Value;
            }

            return best;
        }

        /// <summary>
        /// The founding kit, chosen for where the village actually is.
        ///
        /// Hardy first. A village on a climate margin gets the crop with the most room
        /// at both ends of the year, not the first one out of a dictionary, and a village
        /// somewhere nothing survives gets no seed at all and has to live off foraging
        /// and hunting. That is a real outcome rather than a bug, and the log says so.
        ///
        /// Runs once. A village that has spent its kit does not get another.
        /// </summary>
        public void EnsureFoundingSeed(Village village)
        {
            if (village == null || village.SeedKitGranted) return;

            var catalogue = sapi.ModLoader.GetModSystem<WorldCatalogue>();
            if (catalogue == null) return;

            List<string> viable = catalogue.SeedsThatSurvive(sapi, village.Centre, out bool measured);

            // **Nothing was measured, so nothing is decided.**
            //
            // The flag used to be set on the first line of this method, before any of
            // this, so every early return below left a village permanently marked as
            // kitted with an empty store. And the day clock runs this for villages whose
            // chunks are not loaded, where the climate read is an engine placeholder
            // rather than a measurement. Between them a village could be written off for
            // nothing more than being far away when the day rolled over. Come back when
            // somebody can actually see the ground.
            if (!measured) return;

            village.SeedKitGranted = true;
            village.SeedStock ??= new Dictionary<string, int>();

            if (viable.Count == 0)
            {
                sapi.Logger.Notification(
                    "[F&F] Nothing {0} could grow survives the winters here. No founding seed; "
                    + "they will have to forage.", village.Name);
                return;
            }

            int kinds = Math.Min(FFConfig.Current.Work.FoundingSeedKinds, viable.Count);
            int each = FFConfig.Current.Work.FoundingSeedEach;

            var granted = new List<string>();
            for (int i = 0; i < kinds; i++)
            {
                AddSeed(village, viable[i], each);
                granted.Add(viable[i].StartsWith("seeds-") ? viable[i].Substring("seeds-".Length) : viable[i]);
            }

            sapi.Logger.Notification(
                "[F&F] {0} was founded with {1} each of {2}.",
                village.Name, each, string.Join(", ", granted));
        }

        /// <summary>
        /// The seeds this village should be planting: what it holds, filtered down to
        /// what will actually live here, worked out once and kept.
        ///
        /// Without this the founding kit's climate check protected the founding path and
        /// nothing else. A crop that froze could be cleared and immediately re-sown from
        /// the same store, forever, which is a farmer spending a village's seed on a
        /// square that has already proved it kills that plant.
        /// </summary>
        public bool SeedSurvivesHere(Village village, string seedCode)
        {
            if (village == null || seedCode == null) return false;

            village.ViableSeeds ??= new List<string>();

            // Its own flag rather than "is the list empty". A spot where genuinely
            // nothing survives has an empty list too, and without the flag that village
            // would re-measure a whole year's climate on every call, which the sowing
            // scan makes once per square.
            if (!village.ViableSeedsMeasured)
            {
                var catalogue = sapi.ModLoader.GetModSystem<WorldCatalogue>();
                if (catalogue == null) return true;

                List<string> viable = catalogue.SeedsThatSurvive(sapi, village.Centre, out bool measured);

                // Cannot see the ground. Let the crop through rather than refusing
                // everything: a village that plants nothing is worse than one that plants
                // something risky.
                if (!measured) return true;

                village.ViableSeeds = viable;
                village.ViableSeedsMeasured = true;
            }

            return village.ViableSeeds.Contains(seedCode);
        }

        // --- crops that died ---------------------------------------------------------

        /// <summary>
        /// The field's own climate read, hardiest crop first, kept for the session.
        ///
        /// Keyed by village and plot together, because plot ids are only unique inside
        /// one village. Not saved: it is a measurement, and measuring again after a
        /// restart costs twenty-four climate reads once per field that has lost a crop.
        /// </summary>
        private readonly Dictionary<(long Village, int Plot), List<string>> fieldClimate =
            new Dictionary<(long, int), List<string>>();

        /// <summary>How long a field remembers a death, in game days, from the world's own calendar.</summary>
        private double DeadCropMemoryDays()
        {
            double year = sapi.World.Calendar.DaysPerYear;
            return Math.Max(0, FFConfig.Current.Work.DeadCropMemoryYears) * year;
        }

        /// <summary>
        /// Writes down that a crop died in this field.
        ///
        /// Called once per dead square, so a frost that takes a whole field calls it a
        /// hundred and sixty-nine times. Only the first in a spell says anything, and the
        /// field's crop is dropped so the next sowing has to choose again rather than
        /// putting the same plant back into the ground that just killed it.
        ///
        /// **Not a death the game's own rule could not have produced.** The engine kills
        /// a crop when a damage counter on the farmland passes 48 hours
        /// (BlockEntityFarmland.updateCropDamage, decompiled 1.22.7). A crop of a kind
        /// this field began sowing less than 48 game hours ago cannot have earned that,
        /// so its death says nothing about the climate and is not written down.
        ///
        /// That is not hypothetical. The counter lives on the farmland, not the crop, and
        /// only breaking a *living* crop resets it (BlockCrop.OnBlockBroken calls
        /// OnCropBlockBroken; BlockEntityDeadCrop.OnBlockBroken is empty). A dead crop
        /// cleared and re-sown before the farmland's next three to four hour update left
        /// the counter above 48, and the new crop died on that update whatever it was.
        /// Each such death switched the field to its next hardiest crop, which died the
        /// same way, and Denvers's field #1 ran through all seven of its crops inside a
        /// third of a game hour. The farmer now resets the counter itself (ClearDead and
        /// Sow); this check is the backstop if anything else clears a dead crop.
        ///
        /// Answers whether the death was recorded.
        /// </summary>
        public bool RecordCropDeath(Village village, VillagePlot plot, string seedCode)
        {
            if (village == null || plot == null || seedCode == null) return false;

            plot.CropDeaths ??= new Dictionary<string, double>();
            plot.CropSownSince ??= new Dictionary<string, double>();

            double now = sapi.World.Calendar.TotalDays;

            bool fresh = !DiedHereRecently(plot, seedCode);

            // Only a crop not already on the field's record. One that is has had its
            // verdict, and a field re-sowing it as a last resort starts a new run, so
            // without this the older squares the same snap killed would be "refused" for
            // the next two days, which changes nothing and logs nonsense.
            if (fresh
                && plot.CropSownSince.TryGetValue(seedCode, out double since)
                && (now - since) * sapi.World.Calendar.HoursPerDay <= SoonestCropDeathHours)
            {
                sapi.Logger.VerboseDebug(
                    "[F&F] A {0} in {1}'s field #{2} died {3:0.0} hours after the field began sowing it, "
                    + "sooner than the game's own {4:0}-hour rule allows. Not counted against the climate.",
                    seedCode, village.Name, plot.Id, (now - since) * sapi.World.Calendar.HoursPerDay,
                    EngineCropDeathHours);
                return false;
            }
            plot.CropDeaths[seedCode] = now;

            // The run that ended. The next sowing of this crop starts a new one.
            plot.CropSownSince.Remove(seedCode);

            if (plot.CropCode == seedCode) plot.CropCode = null;

            if (fresh)
            {
                string name = seedCode.StartsWith("seeds-") ? seedCode.Substring("seeds-".Length) : seedCode;
                sapi.Logger.Notification(
                    "[F&F] The {0} in {1}'s field #{2} died of the weather. For {3:0} days that field will "
                    + "sow the hardiest other crop it holds, and this one only if nothing else is left.",
                    name, village.Name, plot.Id, DeadCropMemoryDays());
            }

            return true;
        }

        /// <summary>
        /// The game's own threshold: BlockEntityFarmland.updateCropDamage turns a crop
        /// into a dead crop when any damage counter is above 48 hours. Hardcoded in the
        /// engine (1.22.7) rather than read from config or the crop, so it is written
        /// here once with its source rather than guessed.
        /// </summary>
        private const double EngineCropDeathHours = 48.0;

        /// <summary>
        /// The soonest after sowing a crop can genuinely die. The farmland's first update
        /// after planting charges a whole interval that may have begun before the seed
        /// went in, and that interval is 3 plus a random fraction of an hour, under 4
        /// (BlockEntityFastForwardGrowth.Update). So up to four hours of a real death can
        /// predate the crop, and the guard allows for them.
        /// </summary>
        private const double SoonestCropDeathHours = EngineCropDeathHours - 4.0;

        /// <summary>
        /// Notes that this field has just sown a crop. Starts a new run of it when there is
        /// no entry or when the last crop this field actually sowed was something else
        /// (after a death, a rotation, or running out), so an entry is never years stale.
        /// Compared against CropRunCode, which only a successful sowing writes, rather than
        /// CropCode, which is written before the seed is taken or planted.
        /// Called by the farmer after a seed has actually gone into the ground.
        /// </summary>
        public void NoteCropSown(VillagePlot plot, string seedCode)
        {
            if (plot == null || seedCode == null) return;
            plot.CropSownSince ??= new Dictionary<string, double>();
            if (plot.CropRunCode != seedCode || !plot.CropSownSince.ContainsKey(seedCode))
            {
                plot.CropSownSince[seedCode] = sapi.World.Calendar.TotalDays;
            }
            plot.CropRunCode = seedCode;
        }

        /// <summary>
        /// One-off repair for fields poisoned by the counter bug, run on the first load
        /// of a village saved before the fix and never again (Village.CropDeathsRepaired).
        ///
        /// Before this fix a field that lost one crop then "lost" every other crop it was
        /// switched to within hours, and wrote each down for a year. Denvers's field #1
        /// has seven crops dated inside a third of a game hour. Left alone, that field
        /// sows its oldest-dead crop for a year and ignores rotation.
        ///
        /// Two different crops cannot both genuinely die in one field within the game's
        /// 48 hours unless both were standing at once, and since 0.14 a field holds one
        /// crop, give or take a field changing crop. So in each spell of deaths closer
        /// than that, only the earliest is kept. Once only, because that premise is loose
        /// enough that it must never be run over deaths the fixed code recorded.
        /// </summary>
        private void ForgetCascadeDeaths(Village village)
        {
            if (village == null || village.CropDeathsRepaired) return;
            village.CropDeathsRepaired = true;
            if (village.Plots == null) return;

            double hoursPerDay = sapi?.World?.Calendar?.HoursPerDay ?? 24f;
            if (hoursPerDay <= 0) hoursPerDay = 24;
            double window = EngineCropDeathHours / hoursPerDay;

            foreach (VillagePlot plot in village.Plots)
            {
                if (plot?.CropDeaths == null || plot.CropDeaths.Count < 2) continue;

                var byTime = new List<KeyValuePair<string, double>>(plot.CropDeaths);
                byTime.Sort((a, b) => a.Value.CompareTo(b.Value));

                double anchor = double.NegativeInfinity;
                var dropped = new List<string>();
                foreach (var kv in byTime)
                {
                    if (kv.Value - anchor < window) { dropped.Add(kv.Key); continue; }
                    anchor = kv.Value;
                }

                if (dropped.Count == 0) continue;

                foreach (string code in dropped) plot.CropDeaths.Remove(code);
                sapi.Logger.Notification(
                    "[F&F] {0}'s field #{1}: forgot {2} crop death(s) recorded within {3:0} hours of an earlier one "
                    + "({4}). Those were the damage-counter bug, not the weather.",
                    village.Name, plot.Id, dropped.Count, EngineCropDeathHours, string.Join(", ", dropped));
            }
        }

        /// <summary>Whether this crop died in this field within the remembered spell.</summary>
        public bool DiedHereRecently(VillagePlot plot, string seedCode)
        {
            if (plot?.CropDeaths == null || seedCode == null) return false;
            if (!plot.CropDeaths.TryGetValue(seedCode, out double when)) return false;

            return sapi.World.Calendar.TotalDays - when < DeadCropMemoryDays();
        }

        /// <summary>Whether this field has lost any crop recently. Cheap, and asked once per square.</summary>
        public bool FieldHasRecentDeath(VillagePlot plot)
        {
            if (plot?.CropDeaths == null || plot.CropDeaths.Count == 0) return false;

            double now = sapi.World.Calendar.TotalDays;
            double span = DeadCropMemoryDays();

            foreach (var kv in plot.CropDeaths)
            {
                if (now - kv.Value < span) return true;
            }
            return false;
        }

        /// <summary>
        /// The seed to re-sow a field that has lost a crop, chosen the way the founding
        /// kit is: hardiest first.
        ///
        /// The ordinary choice goes by how much seed there is, or by what the ground
        /// has spare, and only asks whether a crop survives at all. That is the right
        /// question for a healthy field. For a field where something has just died it
        /// is the wrong one, because the crop that died had already passed it. So this
        /// asks the same thing the kit asks, which crop has the most room at both ends of
        /// the year, and asks it **at the field** rather than at the village centre, since
        /// a field up a hillside is colder than the square.
        ///
        /// Never one the village has no seed of, and not a crop that died here within
        /// the remembered spell while there is anything else to sow.
        ///
        /// **When everything held has died here, the one that died longest ago.** This
        /// used to return nothing and leave the field resting, which sounds prudent and
        /// does not survive contact with the rest of the mod: a field with no work is
        /// struck out and released, goes Exhausted after its idle days (twenty by default,
        /// against a memory of a year), and the village sites a fresh field whose memory
        /// is empty and sows the crop that just died anyway. Sowing the least recently
        /// killed crop keeps the field, and its memory, in use.
        /// </summary>
        public string HardiestSeedFor(Village village, VillagePlot plot)
        {
            if (village?.SeedStock == null || plot == null) return null;

            List<string> order = FieldClimate(village, plot, out bool measured);

            var catalogue = sapi.ModLoader.GetModSystem<WorldCatalogue>();

            if (measured)
            {
                string oldest = null;
                double oldestDeath = double.MaxValue;

                foreach (string code in order)
                {
                    if (SeedCount(village, code) <= 0) continue;
                    if (!DiedHereRecently(plot, code)) return code;

                    double when = plot.CropDeaths[code];
                    if (when < oldestDeath)
                    {
                        oldest = code;
                        oldestDeath = when;
                    }
                }

                return oldest;
            }

            // Nobody can read the climate, here or at the centre. Same rule as
            // SeedSurvivesHere: a village that plants nothing is worse than one that plants
            // something risky, so take whatever there is most of that has not just died
            // here, falling back to the longest-ago death. Only seeds with a crop behind
            // them: the store takes any plantable seed a harvest drops, and one with no
            // crop block would fail to sow on every square forever.
            string best = null;
            int bestCount = 0;
            string fallback = null;
            double fallbackDeath = double.MaxValue;

            foreach (var kv in village.SeedStock)
            {
                if (kv.Value <= 0) continue;
                if (catalogue?.CropFor(kv.Key) == null) continue;

                if (DiedHereRecently(plot, kv.Key))
                {
                    double when = plot.CropDeaths[kv.Key];
                    if (when < fallbackDeath)
                    {
                        fallback = kv.Key;
                        fallbackDeath = when;
                    }
                    continue;
                }

                if (kv.Value <= bestCount) continue;
                best = kv.Key;
                bestCount = kv.Value;
            }

            return best ?? fallback;
        }

        private List<string> FieldClimate(Village village, VillagePlot plot, out bool measured)
        {
            measured = true;

            var key = (village.Id, plot.Id);
            if (fieldClimate.TryGetValue(key, out List<string> had)) return had;

            var catalogue = sapi.ModLoader.GetModSystem<WorldCatalogue>();
            if (catalogue != null)
            {
                List<string> viable = catalogue.SeedsThatSurvive(sapi, plot.Centre, out bool seen);
                if (seen)
                {
                    fieldClimate[key] = viable;
                    return viable;
                }
            }

            // Cannot see the field's own ground. Fall back to the village's read, which
            // is the same measurement taken at the centre and is sorted the same way,
            // hardiest first. Not cached, so the field is measured properly once it can be.
            if (village.ViableSeedsMeasured && village.ViableSeeds != null) return village.ViableSeeds;

            measured = false;
            return new List<string>();
        }

        /// <summary>
        /// Takes the seed out of a stack a harvest produced, and says how many it took.
        ///
        /// Everything else in the stack carries on to the food pool as before. A crop
        /// that drops both grain and seed therefore feeds the village and restocks it,
        /// which is what farming is.
        /// </summary>
        public int HarvestSeed(Village village, ItemStack stack)
        {
            if (village == null || stack?.Item is not ItemPlantableSeed) return 0;

            string code = stack.Item.Code?.Path;
            if (code == null) return 0;

            // What went in, not what was offered. Anything over the cap is left in the
            // stack and carries on to the pools like any other drop, so it is eaten
            // rather than deleted.
            return AddSeed(village, code, stack.StackSize);
        }
    }
}

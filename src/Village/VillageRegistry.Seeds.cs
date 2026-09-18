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

using System;
using System.Collections.Generic;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The wood and stone a village founded on a superflat world starts with.
    ///
    /// A vanilla superflat world is three layers of soil and claystone and nothing else:
    /// the vegetation pass is registered for the standard world type only, so there are no
    /// trees, sticks or loose stones anywhere. Earth comes from a pit
    /// (<see cref="MaybeMakeEarthPit"/>), but every tier 0 building also costs wood and
    /// the campfire costs stone, and nothing on that ground gives either. Without a start
    /// such a village can never build anything.
    ///
    /// So it is given exactly its first camp: the wood and stone of its culture's tier 0
    /// shelters (two by default) and of one of each other tier 0 building, read off the
    /// plans' own costs. Earth is left out on purpose; the pit is how a village gets it.
    /// First tools come with the villager (<c>GiveTradeToolsOnSpawn</c>), but a few spare
    /// tools' worth is added: the pit digger wears out shovels, and a replacement made from
    /// the ledger takes stone superflat never gives back.
    /// </summary>
    public partial class VillageRegistry
    {
        /// <summary>The world type the game's own flat generator answers to (GenBlockLayersFlat).</summary>
        private const string SuperflatWorldType = "superflat";

        /// <summary>
        /// Centres, as {x, z}, of every village that has had the starting stock. Saved with
        /// the villages. A village founded where one already was, after that one was
        /// abandoned or removed, is not given it again: otherwise abandoning and founding
        /// again would mint wood and stone, part of which the ruin hands back as loot.
        /// </summary>
        private readonly List<int[]> stockedCentres = new List<int[]>();

        private bool IsSuperflatWorld()
            => string.Equals(sapi.WorldManager.SaveGame?.WorldType, SuperflatWorldType, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Credits the starting stock once, at founding. Only ever called from founding:
        /// a village founded before this existed, or on another world type, never has it.
        /// </summary>
        private void GrantStartingStock(Village village)
        {
            if (village == null || village.StartingStockGranted) return;
            if (!FFConfig.Current.Village.SuperflatStartingStock) return;
            if (!IsSuperflatWorld()) return;

            double near = FFConfig.Current.Village.MinBlocksBetweenCentres;
            foreach (int[] c in stockedCentres)
            {
                double dx = c[0] - village.CentreX, dz = c[1] - village.CentreZ;
                if (dx * dx + dz * dz < near * near)
                {
                    sapi.Logger.Notification(
                        "[F&F] {0} gets no superflat starting stock: a village founded at {1}, {2} already had it.",
                        village.Name, c[0], c[1]);
                    return;
                }
            }

            int shelters = GameMath.Clamp(FFConfig.Current.Village.SuperflatStartingShelters, 0, 4);
            if (!CampCost(village.CultureCode, shelters, out float wood, out float stone, out string what))
            {
                sapi.Logger.Warning(
                    "[F&F] {0} is on a superflat world but no tier 0 plans for {1} are loaded, so it starts with nothing.",
                    village.Name, village.CultureCode);
                return;
            }

            // Spare tools: a replacement made from the ledger takes stone superflat never
            // gives back, and the first one would otherwise come out of the campfire's.
            var vcfg = FFConfig.Current.Villager;
            int spares = GameMath.Clamp(FFConfig.Current.Village.SuperflatStartingToolSpares, 0, 10);
            float spareStone = Math.Max(0f, At(vcfg.ToolStoneCostByTier, 0)) * spares;
            float spareWood = Math.Max(0f, vcfg.ToolWoodCost) * spares;
            if (float.IsFinite(spareStone)) stone += spareStone;
            if (float.IsFinite(spareWood)) wood += spareWood;
            if (spares > 0) what += " and " + spares + " spare " + (spares == 1 ? "tool" : "tools");

            if (!(wood > 0) && !(stone > 0))
            {
                sapi.Logger.Warning(
                    "[F&F] {0} is on a superflat world but its first camp prices at nothing, so it starts with nothing.",
                    village.Name);
                return;
            }

            // Set, not deposited. Deposit is what a villager carrying something home does,
            // and it files the amount as the day's production: the gift would read as a
            // week of wood and stone coming in. SetDirectly is the ledger's founding-kit door.
            village.Ledger.SetDirectly(EnumVillageResource.Wood, village.Ledger.Get(EnumVillageResource.Wood) + wood);
            village.Ledger.SetDirectly(EnumVillageResource.Stone, village.Ledger.Get(EnumVillageResource.Stone) + stone);
            stockedCentres.Add(new[] { village.CentreX, village.CentreZ });
            village.StartingStockGranted = true;
            RefreshStorehouse(village);

            sapi.Logger.Notification(
                "[F&F] {0} starts with {1:0.#} wood and {2:0.#} stone, the cost of {3}: a superflat world has no trees or loose stone to begin with.",
                village.Name, wood, stone, what);
        }

        /// <summary>
        /// The wood and stone of a culture's first camp, from the catalogue: the dearest of
        /// its tier 0 shelters times <paramref name="shelters"/>, plus one of every other
        /// tier 0 building it builds. The dearest, per pool, because which shelter variant
        /// the village ranks first is not known until it builds. False when no tier 0 plan
        /// for the culture is loaded.
        /// </summary>
        private bool CampCost(string culture, int shelters, out float wood, out float stone, out string what)
        {
            wood = 0; stone = 0; what = null;
            BuildingCatalogue catalogue = Buildings;
            if (catalogue == null) return false;

            float shelterWood = 0, shelterStone = 0;
            bool anyShelter = false;
            int shelterCap = 0;
            var others = new List<string>();

            foreach (BuildingPlan plan in catalogue.All)
            {
                if (plan.Manifest == null || !plan.Listed) continue;
                if (plan.Manifest.Tier != 0 || !plan.BuiltBy(culture)) continue;

                float w = plan.LedgerCost[(int)EnumVillageResource.Wood];
                float s = plan.LedgerCost[(int)EnumVillageResource.Stone];

                if (plan.Manifest.Need == EnumBuildingNeed.Housing)
                {
                    anyShelter = true;
                    shelterWood = Math.Max(shelterWood, w);
                    shelterStone = Math.Max(shelterStone, s);

                    // How many shelters the village could ever put up: each plan's cap,
                    // added up (0 is no cap). Paying for more would be stock for nothing.
                    int cap = plan.Manifest.MaxPerVillage;
                    shelterCap = (shelterCap == int.MaxValue || cap <= 0) ? int.MaxValue : shelterCap + cap;
                }
                else
                {
                    wood += w;
                    stone += s;
                    others.Add(plan.Code);
                }
            }

            if (!anyShelter && others.Count == 0) return false;

            shelters = Math.Min(shelters, shelterCap);
            wood += shelterWood * shelters;
            stone += shelterStone * shelters;

            var parts = new List<string>();
            if (anyShelter && shelters > 0) parts.Add(shelters + (shelters == 1 ? " shelter" : " shelters"));
            parts.AddRange(others);
            what = parts.Count == 0 ? "nothing" : string.Join(", ", parts);
            return true;
        }
    }
}

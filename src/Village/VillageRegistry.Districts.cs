using System;
using System.Collections.Generic;

namespace FoundriesFrontiers
{
    /// <summary>The quarter of a village a building or plot belongs in.</summary>
    public enum EnumDistrict
    {
        /// <summary>Follows its own rule: stores and amenities near the square, quarries on rock.</summary>
        None = 0,
        Housing = 1,
        Farming = 2,
        Crafting = 3
    }

    /// <summary>
    /// Where each district of a village is, and how far each reaches, read once for one
    /// siting search.
    /// </summary>
    public sealed class DistrictMap
    {
        private readonly Dictionary<EnumDistrict, (int X, int Z)> anchors = new Dictionary<EnumDistrict, (int X, int Z)>();

        /// <summary>How far a district reaches from its anchor, in blocks, for this village.</summary>
        public int Radius = 1;

        public void Set(EnumDistrict d, int x, int z) => anchors[d] = (x, z);

        public bool Has(EnumDistrict d) => anchors.ContainsKey(d);

        public bool TryGet(EnumDistrict d, out (int X, int Z) at) => anchors.TryGetValue(d, out at);

        public IEnumerable<KeyValuePair<EnumDistrict, (int X, int Z)>> All => anchors;
    }

    /// <summary>
    /// Districts (BUILD_ORDER D4, Corey's rule, December 2026): the first farm a village
    /// sites makes its neighbourhood the farming district and most later fields and
    /// pastures go there; the same for houses and for workshops. A house or two lands in
    /// the farming and crafting districts on purpose, as a farmstead or a smith living
    /// over the shop.
    ///
    /// **A district is where its first member stands, not a zone drawn in advance.** The
    /// anchor is the oldest building or plot sited for that district still on the books,
    /// so a village lays itself out from its own history and two villages of one culture
    /// come out differently. Each build site records the district it was sited for
    /// (<see cref="VillageBuildSite.District"/>), so a farmstead counts toward the farming
    /// district and can never become the anchor of the houses.
    ///
    /// **Districts only reorder good sites.** They add to a siting score and every rule a
    /// site has to pass still applies, and the push out of another district is kept small
    /// enough that it cannot shove a house to the edge of the claim. The reach scales with
    /// the claim: a district 20 blocks across in a tier 0 claim of 24 was the whole village.
    /// Extraction plots, woodlots and terraces ignore districts, because they have to go
    /// where the ground is, and so do stores and amenities, which belong by the square.
    /// </summary>
    public partial class VillageRegistry
    {
        private static FFConfig.DistrictConfig DistrictCfg => FFConfig.Current.Districts;

        public static EnumDistrict DistrictOf(BuildingPlan plan)
        {
            switch (plan?.Manifest?.Need)
            {
                case EnumBuildingNeed.Housing: return EnumDistrict.Housing;
                case EnumBuildingNeed.Workshop: return EnumDistrict.Crafting;
                default: return EnumDistrict.None;
            }
        }

        public static EnumDistrict DistrictOf(EnumPlotKind kind)
        {
            switch (kind)
            {
                case EnumPlotKind.Field:
                case EnumPlotKind.Pasture:
                    return EnumDistrict.Farming;
                default:
                    return EnumDistrict.None;
            }
        }

        /// <summary>
        /// The district a site was sited for: what it recorded, or, for a site from before
        /// districts, what its plan says.
        /// </summary>
        private EnumDistrict DistrictOf(VillageBuildSite s)
        {
            if (s.District >= 0 && Enum.IsDefined(typeof(EnumDistrict), s.District)) return (EnumDistrict)s.District;
            return DistrictOf(Buildings?.Get(s.PlanCode));
        }

        /// <summary>
        /// Whether a site holds its ground. A replaced building still does until it comes
        /// down, and its replacement then stands on the same spot, so an upgrade never moves
        /// a district.
        /// </summary>
        private static bool HoldsGround(VillageBuildSite s) => s.State != EnumBuildState.Abandoned;

        /// <summary>
        /// Every district's anchor: the oldest building sited for it, else its oldest live
        /// plot, by centre. A plot on or by the square (one placed by command can be) is
        /// never an anchor: the square is everybody's.
        /// </summary>
        public DistrictMap Districts(Village village)
        {
            var map = new DistrictMap();
            if (village == null) return map;

            int configured = Math.Max(1, DistrictCfg.RadiusBlocks);
            map.Radius = Math.Max(4, Math.Min(configured, village.ClaimRadius / 3));

            foreach (VillageBuildSite s in village.BuildSites)
            {
                if (!HoldsGround(s)) continue;
                EnumDistrict d = DistrictOf(s);
                if (d == EnumDistrict.None || map.Has(d)) continue;

                // Only a building of the district's own kind anchors it. A farmstead is a
                // house sited for farming; read first, it took the farming anchor off the
                // first field and new fields were pulled toward a house.
                if (d != DistrictOf(Buildings?.Get(s.PlanCode))) continue;
                map.Set(d, s.X + Math.Max(1, s.SizeX) / 2, s.Z + Math.Max(1, s.SizeZ) / 2);
            }

            long clear = Math.Max(0, FFConfig.Current.Plots.CentreClearanceBlocks);
            foreach (VillagePlot p in village.Plots)
            {
                if (p.State == EnumPlotState.Abandoned) continue;
                EnumDistrict d = DistrictOf(p.Kind);
                if (d == EnumDistrict.None || map.Has(d)) continue;
                if (Dist2(p.CentreX - village.CentreX, p.CentreZ - village.CentreZ) < clear * clear) continue;
                map.Set(d, p.CentreX, p.CentreZ);
            }
            return map;
        }

        /// <summary>
        /// Which district a new building is sited for. Nearly always its own; once the
        /// houses have a district of their own, a house now and then goes to the farming
        /// or crafting district instead, up to a couple in each.
        /// </summary>
        public EnumDistrict DistrictFor(Village village, BuildingPlan plan, DistrictMap map)
        {
            EnumDistrict own = DistrictOf(plan);
            if (own != EnumDistrict.Housing || village == null || !DistrictCfg.Enabled) return own;

            // Never the first house. The first one sets where the houses are.
            if (!map.Has(EnumDistrict.Housing)) return own;

            float chance = DistrictCfg.HouseElsewhereChance;
            if (!(chance > 0) || sapi.World.Rand.NextDouble() >= Math.Min(1f, chance)) return own;

            var options = new List<EnumDistrict>();
            foreach (EnumDistrict d in new[] { EnumDistrict.Farming, EnumDistrict.Crafting })
            {
                if (!map.Has(d)) continue;
                if (HousesSitedFor(village, d) >= Math.Max(0, DistrictCfg.MaxHousesElsewhere)) continue;
                options.Add(d);
            }
            if (options.Count == 0) return own;
            return options[sapi.World.Rand.Next(options.Count)];
        }

        /// <summary>Houses already sited for a district other than the houses', by their record.</summary>
        private int HousesSitedFor(Village village, EnumDistrict district)
        {
            int n = 0;
            foreach (VillageBuildSite s in village.BuildSites)
            {
                if (!HoldsGround(s) || s.State == EnumBuildState.Replaced) continue;
                if (s.District != (int)district) continue;
                if (DistrictOf(Buildings?.Get(s.PlanCode)) != EnumDistrict.Housing) continue;
                n++;
            }
            return n;
        }

        /// <summary>
        /// What a candidate centred at (x, z) is worth to a member of
        /// <paramref name="district"/>: drawn toward its own anchor, pushed out of the other
        /// districts, and, for the first of its district, pushed a little away from the
        /// districts already there so it starts its own quarter rather than crowding one.
        /// </summary>
        /// <param name="weight">Score points one block of pull is worth to the caller. A
        /// block inside another district costs half as much again; a block of distance
        /// from the others, for a new district, earns half.</param>
        public static float DistrictScore(DistrictMap map, EnumDistrict district, int x, int z, float weight)
        {
            if (map == null || district == EnumDistrict.None || !DistrictCfg.Enabled) return 0f;
            if (!(weight > 0)) return 0f;

            int r = Math.Max(1, map.Radius);
            bool hasOwn = map.TryGet(district, out var own);
            float score = 0f;

            if (hasOwn) score -= (float)Math.Sqrt(Dist2(x - own.X, z - own.Z)) * weight;

            foreach (var kv in map.All)
            {
                if (kv.Key == district) continue;
                double d = Math.Sqrt(Dist2(x - kv.Value.X, z - kv.Value.Z));

                // Never reaching past halfway to this district's own anchor. The reach grows
                // with the claim while the anchors stay where tier 0 put them, so from tier 3
                // the farm's reach covered the houses' own anchor and pushed every new house
                // away from it, and the houses crept off tier by tier.
                double reach = r;
                if (hasOwn) reach = Math.Min(reach, Math.Sqrt(Dist2(own.X - kv.Value.X, own.Z - kv.Value.Z)) / 2);

                if (d < reach) score -= (float)(reach - d) * weight * 1.5f;
                else if (!hasOwn) score += (float)Math.Min(d - r, r) * weight * 0.5f;
            }
            return score;
        }
    }
}

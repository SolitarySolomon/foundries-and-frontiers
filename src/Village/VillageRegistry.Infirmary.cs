using System;
using System.Collections.Generic;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The infirmary (E14). A tier 2 workshop for the Healer trade, shown in game as the
    /// herbalist, with straw beds along its walls. It does two things:
    /// <list type="bullet">
    /// <item>A villager wounded past <c>Wounds.ConvalesceAbove</c> stops work and lies up on
    /// one of its beds (task ffconvalesce), healing <c>Wounds.InfirmaryRate</c> times as fast
    /// while there, on top of any tending.</item>
    /// <item>With an infirmary standing and a grown herbalist in the village, a killing blow is
    /// survived at <c>Wounds.SavedWithInfirmary</c> rather than only with a healer close by.</item>
    /// </list>
    /// Only straw bedding inside a finished Healer workshop is an infirmary bed: a player's
    /// straw elsewhere in the claim still counts as a station for the planner, but nobody is
    /// sent to lie on it.
    /// </summary>
    public partial class VillageRegistry
    {
        /// <summary>Infirmary beds in use, by position, and who lies there. Runtime only: a reload frees them all.</summary>
        private readonly Dictionary<(int, int, int), long> infirmaryBedTaken = new Dictionary<(int, int, int), long>();

        /// <summary>The straw beds standing in the village's finished infirmaries, loaded.</summary>
        /// <param name="loadedOnly">False for the planner and the tier gate: an infirmary in an unloaded chunk still stands.</param>
        public List<BlockPos> InfirmaryBeds(Village v, bool loadedOnly = true)
        {
            var beds = new List<BlockPos>();
            if (v?.Facilities == null) return beds;
            BuildingCatalogue catalogue = Buildings;
            var ba = sapi.World.BlockAccessor;
            foreach (VillageFacility f in v.Facilities)
            {
                if (f.Kind != EnumFacilityKind.Workstation || f.Serves != EnumTrade.Healer) continue;
                if (f.BlockCode == null || !f.BlockCode.Contains("strawbedding")) continue;
                bool inInfirmary = false;
                foreach (VillageBuildSite s in v.BuildSites)
                {
                    if (s.State != EnumBuildState.Done || !Inside(s, f.X, f.Z)) continue;
                    BuildingManifest m = catalogue?.Get(s.PlanCode)?.Manifest;
                    if (m != null && m.Need == EnumBuildingNeed.Workshop && m.Houses == EnumTrade.Healer) { inInfirmary = true; break; }
                }
                if (!inInfirmary) continue;
                var pos = new BlockPos(f.X, f.Y, f.Z, 0);
                if (ba.GetChunkAtBlockPos(pos) == null) { if (!loadedOnly) beds.Add(pos); continue; }
                if (ba.GetBlock(pos)?.Code?.Path?.Contains("strawbedding") != true) continue;
                beds.Add(pos);
            }
            return beds;
        }

        /// <summary>Whether the village has an infirmary standing with a grown, loaded herbalist (Healer) who is not leaving.</summary>
        public bool InfirmaryStaffed(Village v)
        {
            if (v == null || InfirmaryBeds(v).Count == 0) return false;
            foreach (FFVillager m in LoadedMembers(v.Id))
                if (m != null && m.Alive && !m.IsChild && !m.IsLeaving && m.Trade == EnumTrade.Healer) return true;
            return false;
        }

        /// <summary>The nearest infirmary bed nobody else is lying on, or null. Does not claim it.</summary>
        public BlockPos FreeInfirmaryBed(Village v, FFVillager who)
        {
            BlockPos best = null;
            double bestD = double.MaxValue;
            foreach (BlockPos b in InfirmaryBeds(v))
            {
                if (infirmaryBedTaken.TryGetValue((b.X, b.Y, b.Z), out long by) && by != who.EntityId && StillLying(v, by, b)) continue;
                double d = who.Pos.SquareDistanceTo(b.X + 0.5, b.Y, b.Z + 0.5);
                if (d < bestD) { bestD = d; best = b; }
            }
            return best;
        }

        /// <summary>A claim holds only while its holder is alive, loaded and still in the village.</summary>
        private bool StillLying(Village v, long id, BlockPos bed)
        {
            foreach (FFVillager m in LoadedMembers(v.Id))
                if (m != null && m.EntityId == id && m.Alive) return true;
            infirmaryBedTaken.Remove((bed.X, bed.Y, bed.Z));
            return false;
        }

        public void ClaimInfirmaryBed(BlockPos bed, FFVillager who)
        {
            ReleaseInfirmaryBed(who);
            infirmaryBedTaken[(bed.X, bed.Y, bed.Z)] = who.EntityId;
        }

        public void ReleaseInfirmaryBed(FFVillager who)
        {
            if (who == null) return;
            (int, int, int)? key = null;
            foreach (var kv in infirmaryBedTaken) if (kv.Value == who.EntityId) { key = kv.Key; break; }
            if (key != null) infirmaryBedTaken.Remove(key.Value);
        }
    }
}

using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Heat and light coverage (BUILD_ORDER E10), the village's half. Each villager keeps
    /// their own body temperature (FFVillager.Warmth.cs); once a day the village reads how
    /// many hours each spent freezing, scores exposure from it (800 a head, D1's scale), and
    /// a villager who froze on enough days running leaves the way a hungry one does.
    ///
    /// Also measured once a day, for the readout and the tier gate: how many beds stand in
    /// an enclosed room (the engine's test: asleep there, a body drifts back to normal), and
    /// how much of the claim's open ground has block light of 3 or more, the level at which
    /// the engine refuses to open a rift (ModSystemRifts.canSpawnRiftAt).
    /// </summary>
    public partial class VillageRegistry
    {
        /// <summary>
        /// The foragers' trickle (Population.ForagerTrickle): a little of every material but
        /// food, per grown loaded forager up to the trade's cap at this tier. Once a day.
        /// </summary>
        private void TendForagerTrickle(Village v)
        {
            var trickle = FFConfig.Current.Population.ForagerTrickle;
            if (v == null || trickle == null || trickle.Count == 0) return;
            int foragers = 0;
            foreach (FFVillager m in LoadedMembers(v.Id))
                if (m != null && m.Alive && !m.IsChild && !m.IsLeaving && m.Trade == EnumTrade.Forager) foragers++;
            var row = FFConfig.Current.Population.Labour?.Find(r => string.Equals(r?.Trade, "Forager", StringComparison.OrdinalIgnoreCase));
            if (row != null) foragers = Math.Min(foragers, row.MaxCountAt(v.Tier));
            if (foragers <= 0) return;

            var got = new List<string>();
            foreach (var kv in trickle)
            {
                if (!Enum.TryParse(kv.Key, true, out EnumVillageResource pool) || !Enum.IsDefined(typeof(EnumVillageResource), pool)) continue;
                if (pool == EnumVillageResource.Food) continue;            // never a living
                if (!float.IsFinite(kv.Value) || kv.Value <= 0) continue;
                float amount = Math.Min(kv.Value, 5f) * foragers;
                v.Ledger.Deposit(pool, amount);
                got.Add(amount.ToString("0.##") + " " + pool.ToString().ToLowerInvariant());
            }
            if (got.Count == 0) return;
            RefreshStorehouse(v);
            FFLog.VillageVerbose(v, FFLog.Cat.Ledger, "{0}'s {1} forager(s) brought in {2}.", v.Name, foragers, string.Join(", ", got));
        }

        private void TendWarmth(Village v, bool observed)
        {
            var cfg = FFConfig.Current.Warmth;
            if (v == null || !cfg.Enabled) return;
            int today = Today;
            int froze = 0;
            FFVillager leaver = null;
            foreach (FFVillager m in LoadedMembers(v.Id))
            {
                if (m == null || !m.Alive) continue;
                float hours = m.FreezingHours;
                m.FreezingHours = 0;
                int days = m.WatchedAttributes.GetInt("ffColdDays", 0);
                if (hours >= cfg.FrozenDayHours) froze++;
                // Only a villager with no bed in an enclosed room counts towards leaving.
                // One who has one can go in and warm up (ffwarmup), and a cold spell is
                // then the village's to weather, not a reason to go.
                bool warmBed = HasWarmBed(v, m);
                if (hours >= cfg.FrozenDayHours && !warmBed) days++; else days = 0;
                m.WatchedAttributes.SetInt("ffColdDays", days);
                if (days < cfg.DaysBeforeLeaving || m.IsChild) continue;
                // Never the last builder: without one no house is ever built to keep the rest warm.
                if (m.Trade == EnumTrade.Builder && CountLoaded(v, EnumTrade.Builder) <= 1) continue;
                if (leaver == null || days > leaver.WatchedAttributes.GetInt("ffColdDays", 0)) leaver = m;
            }
            v.FrozeYesterday = froze;
            if (froze > 0)
                FFLog.Village(v, FFLog.Cat.People, "{0}: {1} villager(s) spent {2}+ hours freezing yesterday.", v.Name, froze, cfg.FrozenDayHours);

            if (observed && leaver != null && v.LastDepartureDay != today)
            {
                StartDeparture(v, leaver, "it is too cold to live here");
                v.LastDepartureDay = today;
            }

            if (observed) MeasureCoverage(v);
        }

        private bool HasWarmBed(Village v, FFVillager m)
        {
            VillageFacility bed = BedOf(v, m.EntityId);
            if (bed == null) return false;
            var pos = new BlockPos(bed.X, bed.Y, bed.Z, 0);
            if (sapi.World.BlockAccessor.GetChunkAtBlockPos(pos) == null) return false;
            FFVillager.HeatAt(sapi, pos, bed.X + 0.5, bed.Y + 0.9, bed.Z + 0.5, out bool inRoom);
            return inRoom;
        }

        private int CountLoaded(Village v, EnumTrade t)
        {
            int n = 0;
            foreach (FFVillager o in LoadedMembers(v.Id)) if (o != null && o.Alive && o.Trade == t) n++;
            return n;
        }

        /// <summary>Warm beds and lit ground, for the readout and the tier gate.</summary>
        private void MeasureCoverage(Village v)
        {
            int beds = 0, warm = 0;
            foreach (VillageFacility f in v.Facilities)
            {
                if (f.Kind != EnumFacilityKind.Bed) continue;
                var pos = new BlockPos(f.X, f.Y, f.Z, 0);
                if (sapi.World.BlockAccessor.GetChunkAtBlockPos(pos) == null) continue;
                beds++;
                FFVillager.HeatAt(sapi, pos, f.X + 0.5, f.Y + 0.9, f.Z + 0.5, out bool inRoom);
                if (inRoom) warm++;
            }
            v.BedsMeasured = beds;
            v.BedsWarm = warm;
            v.WarmthMeasured = true;

            // Open ground on a 4 block grid inside the claim, at the cell a mob would stand in.
            int step = 4, r = v.ClaimRadius, seen = 0, lit = 0;
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var probe = new BlockPos(0, 0, 0, 0);
            for (int dx = -r; dx <= r; dx += step)
            {
                for (int dz = -r; dz <= r; dz += step)
                {
                    int x = v.CentreX + dx, z = v.CentreZ + dz;
                    int ground = Ground.SurfaceAt(ba, probe, x, z, 4);
                    if (ground <= 0) continue;
                    var p = new BlockPos(x, ground + 1, z, 0);
                    if (ba.GetChunkAtBlockPos(p) == null) continue;
                    seen++;
                    if (ba.GetLightLevel(p, EnumLightLevelType.OnlyBlockLight) >= 3) lit++;
                }
            }
            v.GroundMeasured = seen;
            v.GroundLit = lit;
        }

        public string DescribeWarmth(Village v)
        {
            string beds = v.BedsMeasured == 0 ? "beds not measured yet" : v.BedsWarm + " of " + v.BedsMeasured + " bed(s) in a sealed room";
            string ground = v.GroundMeasured == 0 ? "ground not measured yet"
                : (v.GroundLit * 100 / Math.Max(1, v.GroundMeasured)) + "% of open ground lit to 3 or more";
            float coldest = float.MaxValue;
            foreach (FFVillager m in LoadedMembers(v.Id))
                if (m != null && m.Alive) coldest = Math.Min(coldest, m.BodyTemperature);
            string body = coldest == float.MaxValue ? "" : ", coldest villager " + coldest.ToString("0.0") + "C";
            return beds + ", " + ground + ", " + v.FrozeYesterday + " froze yesterday" + body;
        }
    }
}

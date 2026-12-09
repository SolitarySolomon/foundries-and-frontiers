using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>Ground near the middle held for houses after a field moved off it (D8).</summary>
    public class HousingReserve
    {
        [JsonProperty] public int MinX, MinZ, MaxX, MaxZ;
        [JsonProperty] public double UntilTotalDays;
    }

    /// <summary>
    /// Cell churn (BUILD_ORDER D8): what makes a village densify rather than only spread.
    /// When a house finds nowhere to go, an idle field near the middle of the village is
    /// moved out: its farmland goes back to soil, the plot is given up, and its ground is
    /// held for houses for a while so the next field the village needs is sited somewhere
    /// else, which the plot search puts further out because the middle is taken.
    ///
    /// Only a field with nothing growing in it and nobody working it, and only one a day.
    /// A field in crop waits for the harvest; nothing is ever destroyed to make room.
    /// </summary>
    public partial class VillageRegistry
    {
        /// <summary>
        /// Moves one idle inner field out to make room for houses. Returns what it did, or
        /// null if there was nothing it could move.
        /// </summary>
        private string RelocateFieldForHouses(Village v)
        {
            var cfg = FFConfig.Current.Churn;
            if (v == null || !cfg.Enabled || v.Plots == null) return null;

            double today = sapi.World.Calendar.TotalDays;
            if (today - v.LastChurnDay < cfg.DaysBetween) return null;

            // One move at a time: while ground given up for houses is still held and unbuilt,
            // a second field moving out would only be the same failure again. Without this a
            // village whose houses failed for another reason (a hill, the height band) gave
            // up an inner field every two days for nothing.
            if (InHousingReserve(v, int.MinValue / 2, int.MinValue / 2, int.MaxValue / 2, int.MaxValue / 2)) return null;

            // Inner: within this share of the claim radius of the centre.
            double inner = v.ClaimRadius * GameMath.Clamp(cfg.InnerShare, 0.1f, 1f);
            VillagePlot pick = null;
            double pickD = double.MaxValue;
            foreach (VillagePlot p in v.Plots)
            {
                if (p.Kind != EnumPlotKind.Field || !p.IsWorkable || p.WorkerIds.Count > 0) continue;
                // A field not yet tilled has cost nothing and gives nothing back by moving.
                if (p.State == EnumPlotState.Planned) continue;
                double dx = p.CentreX - v.CentreX, dz = p.CentreZ - v.CentreZ;
                double d = Math.Sqrt(dx * dx + dz * dz);
                if (d > inner || d >= pickD) continue;
                if (HasStandingCrop(p) != false) continue;
                if (!FlatEnoughForAHouse(p)) continue;
                pick = p; pickD = d;
            }
            if (pick == null) return null;

            int reverted = RevertFarmland(pick);
            pick.State = EnumPlotState.Abandoned;
            v.LastChurnDay = today;
            v.HousingReserves.Add(new HousingReserve
            {
                MinX = pick.MinX, MinZ = pick.MinZ, MaxX = pick.MaxX, MaxZ = pick.MaxZ,
                UntilTotalDays = today + Math.Max(1, cfg.ReserveDays)
            });
            Retired(v, pick, "moved out to make room for houses (" + reverted + " farmland back to soil); a new field goes further out");
            return "moved field #" + pick.Id + " out";
        }

        /// <summary>
        /// Whether a house could stand on this field's ground at all: its corners within the
        /// building flatness of each other. A field on a slope is no use given up, since a
        /// house would refuse it for the same reason it refused the rest.
        /// </summary>
        private bool FlatEnoughForAHouse(VillagePlot p)
        {
            int lo = int.MaxValue, hi = int.MinValue;
            foreach ((int x, int z) in new[] { (p.MinX, p.MinZ), (p.MaxX, p.MinZ), (p.MinX, p.MaxZ), (p.MaxX, p.MaxZ) })
            {
                int y = GroundAt(x, z);
                if (y <= 1) return false;
                lo = Math.Min(lo, y); hi = Math.Max(hi, y);
            }
            return hi - lo <= FFConfig.Current.Build.FlatnessTolerance;
        }

        /// <summary>Farmland in a plot back to the soil it was made from, same fertility, no grass. Returns how many.</summary>
        private int RevertFarmland(VillagePlot p)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var pos = new BlockPos(0, 0, 0, 0);
            int n = 0;
            for (int x = p.MinX; x <= p.MaxX; x++)
            {
                for (int z = p.MinZ; z <= p.MaxZ; z++)
                {
                    for (int y = p.Y - 3; y <= p.Y + 3; y++)
                    {
                        pos.Set(x, y, z);
                        Block b = ba.GetBlock(pos);
                        if (b?.Code == null || b.FirstCodePart() != "farmland") continue;

                        // A dead crop on it goes too, by SetBlock: its GetDrops mints a seed
                        // out of nothing (CLAUDE.md), and left standing it carries a block
                        // entity that refuses every house over it.
                        var up = new BlockPos(x, y + 1, z, 0);
                        Block on = ba.GetBlock(up);
                        if (on?.Code != null && on.FirstCodePart() == "deadcrop") ba.SetBlock(0, up);

                        string fertility = b.Variant?["fertility"];
                        if (string.IsNullOrEmpty(fertility)) continue;
                        Block soil = sapi.World.GetBlock(new AssetLocation("game", "soil-" + fertility + "-none"));
                        if (soil == null) continue;
                        ba.SetBlock(soil.Id, pos);
                        ba.MarkBlockDirty(pos);
                        n++;
                    }
                }
            }
            return n;
        }

        /// <summary>Whether a plot over this box would sit on ground held for houses.</summary>
        private bool InHousingReserve(Village v, int minX, int minZ, int maxX, int maxZ)
        {
            if (v?.HousingReserves == null || v.HousingReserves.Count == 0) return false;
            double today = sapi.World.Calendar.TotalDays;
            v.HousingReserves.RemoveAll(r => r == null || r.UntilTotalDays < today);
            foreach (HousingReserve r in v.HousingReserves)
            {
                if (maxX < r.MinX || minX > r.MaxX || maxZ < r.MinZ || minZ > r.MaxZ) continue;
                return true;
            }
            return false;
        }
    }
}

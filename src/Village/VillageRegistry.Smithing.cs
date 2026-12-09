using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The smith's work (E6). Metal tools are made one at a time by a smith standing at the
    /// village's anvil (the smithy's station), each one paid for from the ledger as before.
    /// The daily rack restock (StockToolRack) is the village knapping: stone tools, and the
    /// plainest metal tool of the kinds the game makes only in metal (pickaxe, shears,
    /// chisel, hammer), so nobody's trade is dead without a smith.
    ///
    /// A smith makes, in order: a metal tool for a worker with nothing in hand, then a better
    /// one for a worker holding a worse tool of the same kind (stone, or a lower metal). The
    /// better tool goes on the rack and the worker swaps at the rack; the old tool goes back
    /// on the rack only if unworn, otherwise it is scrap.
    /// </summary>
    public partial class VillageRegistry
    {
        /// <summary>Whether one tool beats another of the same kind: a higher tier, or metal over stone where neither has a tier.</summary>
        public static bool Better(Item a, Item b)
        {
            if (a == null) return false;
            if (b == null) return true;
            if (a.Tool != b.Tool) return false;
            return WorldCatalogue.Rank(a) > WorldCatalogue.Rank(b);
        }

        /// <summary>Items by rack code, so a rack walk is not an asset lookup per piece.</summary>
        private readonly Dictionary<string, Item> itemByCode = new Dictionary<string, Item>();

        private Item ItemFor(string code)
        {
            if (!itemByCode.TryGetValue(code, out Item it))
                itemByCode[code] = it = sapi.World.GetItem(new AssetLocation(code));
            return it;
        }

        /// <summary>Whether the village can pay for this tool now, keeping a reserve of metal back for an upgrade.</summary>
        private bool CanAffordTool(Village v, Item tool, float metalReserve = 0f)
        {
            ToolCost(tool, out float metal, out float stone, out float wood);
            return v.Ledger.CanAfford(EnumVillageResource.Metal, metal + Math.Max(0f, metalReserve))
                && v.Ledger.CanAfford(EnumVillageResource.Stone, stone)
                && v.Ledger.CanAfford(EnumVillageResource.Wood, wood);
        }

        /// <summary>
        /// The anvil standing in a finished smithy, looked for in the building itself. The
        /// facility scan only reaches a band round the village's height, and a smithy sited
        /// down a hillside below it had an anvil nothing counted. Remembered per village and
        /// checked again each time it is asked for.
        /// </summary>
        public BlockPos SmithAnvilStanding(Village v)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            if (smithyAnvil.TryGetValue(v.Id, out BlockPos was))
            {
                if (ba.GetChunkAtBlockPos(was) != null && ba.GetBlock(was)?.FirstCodePart() == "anvil") return was;
                smithyAnvil.Remove(v.Id);
            }
            // A miss is remembered for a while: the smith asks every few seconds.
            double nowSec = sapi.World.ElapsedMilliseconds / 1000.0;
            if (smithyAnvilMissUntil.TryGetValue(v.Id, out double until) && nowSec < until) return null;
            BuildingCatalogue catalogue = Buildings;
            var p = new BlockPos(0, 0, 0, 0);
            foreach (VillageBuildSite s in v.BuildSites)
            {
                if (s.State != EnumBuildState.Done) continue;
                BuildingPlan plan = catalogue?.Get(s.PlanCode);
                if (plan?.Manifest == null || plan.Manifest.Need != EnumBuildingNeed.Workshop || plan.Manifest.Houses != EnumTrade.Smith) continue;
                int w = Math.Max(1, s.SizeX), d = Math.Max(1, s.SizeZ), h = Math.Max(4, plan.SizeY);
                for (int x = s.X; x < s.X + w; x++)
                    for (int z = s.Z; z < s.Z + d; z++)
                        for (int y = s.Y - 1; y <= s.Y + h; y++)
                        {
                            p.Set(x, y, z);
                            if (ba.GetChunkAtBlockPos(p) == null) continue;
                            if (ba.GetBlock(p)?.FirstCodePart() != "anvil") continue;
                            var found = p.Copy();
                            smithyAnvil[v.Id] = found;
                            smithyAnvilMissUntil.Remove(v.Id);
                            return found;
                        }
            }
            smithyAnvilMissUntil[v.Id] = nowSec + 300;
            return null;
        }

        private readonly Dictionary<long, BlockPos> smithyAnvil = new Dictionary<long, BlockPos>();
        private readonly Dictionary<long, double> smithyAnvilMissUntil = new Dictionary<long, double>();

        /// <summary>
        /// Whether the smiths are really at work: a loaded smith with a hammer, an anvil, and a
        /// tool made in the last two days (or a smithy new enough not to have had the chance).
        /// Only then does the daily knapping leave a worker for the smith to make a tool for.
        /// </summary>
        public bool SmithsWorking(Village v)
        {
            if (SmithStation(v) == null) return false;
            bool hammer = false;
            foreach (FFVillager m in LoadedMembers(v.Id))
                if (m != null && m.Alive && m.Trade == EnumTrade.Smith && !m.IsChild && !m.IsLeaving && HasHammer(m)) { hammer = true; break; }
            if (!hammer) return false;
            int today = (int)sapi.World.Calendar.TotalDays;
            if (v.LastSmithToolDay < 0) { v.LastSmithToolDay = today; return true; }   // first day of a new smithy
            return today - v.LastSmithToolDay <= 2;
        }

        /// <summary>
        /// Puts a finished smithy's anvil back if it has gone (a player took it, or it never
        /// placed): the spot recorded at placement, empty, paid at the anvil's price. Without
        /// it a village that lost its anvil wanted no new smithy (one stands) and could never
        /// climb past tier 2 again. Once a day, observed.
        /// </summary>
        private void RepairAnvil(Village v)
        {
            if (SmithStation(v) != null) return;
            IBlockAccessor ba = sapi.World.BlockAccessor;
            foreach (VillageBuildSite s in v.BuildSites)
            {
                if (s.State != EnumBuildState.Done || s.StationSpot == null || s.StationSpot.Count < 3) continue;
                var pos = new BlockPos(s.StationSpot[0], s.StationSpot[1], s.StationSpot[2], 0);
                if (ba.GetChunkAtBlockPos(pos) == null) continue;
                Block there = ba.GetBlock(pos);
                if (there == null || there.Id != 0 || ba.GetBlockEntity(pos) != null) continue;   // never over somebody's block
                Block anvil = sapi.World.GetBlock(new AssetLocation(s.StationCode ?? "game:anvil-copper"));
                if (anvil == null || !PriceOfBlock(anvil, out EnumVillageResource pool, out float cost)) continue;
                if (cost > 0 && !Spend(v, pool, cost))
                {
                    FFLog.VillageOnChange(v, FFLog.Cat.Build, "anvil", "short", "{0}'s smithy has lost its anvil and the store is short of {1} {2} to replace it.", v.Name, cost.ToString("0.#"), pool.ToString().ToLowerInvariant());
                    return;
                }
                ba.SetBlock(anvil.BlockId, pos);
                smithyAnvilMissUntil.Remove(v.Id);
                ScanFacilities(v);
                FFLog.Village(v, FFLog.Cat.Build, "{0} put a new anvil in its smithy at {1}, for {2} {3}.", v.Name, pos, cost.ToString("0.#"), pool.ToString().ToLowerInvariant());
                return;
            }
        }

        /// <summary>The village's anvil, if it has one standing and loaded: a counted facility, else one standing in its smithy.</summary>
        public BlockPos SmithStation(Village v)
        {
            if (v == null) return null;
            BlockPos counted = CountedAnvil(v);
            return counted ?? SmithAnvilStanding(v);
        }

        private BlockPos CountedAnvil(Village v)
        {
            if (v?.Facilities == null) return null;
            foreach (VillageFacility f in v.Facilities)
            {
                if (f.Kind != EnumFacilityKind.Workstation || f.Serves != EnumTrade.Smith) continue;
                var pos = new BlockPos(f.X, f.Y, f.Z, 0);
                if (sapi.World.BlockAccessor.GetChunkAtBlockPos(pos) == null) continue;
                if (sapi.World.BlockAccessor.GetBlock(pos)?.FirstCodePart() != "anvil") continue;
                return pos;
            }
            return null;
        }

        /// <summary>Whether a smith lives here and has an anvil to work at.</summary>
        public bool SmithAtWork(Village v) => HasSmith(v) && SmithStation(v) != null;

        /// <summary>Whether this smith has a hammer in hand: no hammer, no smithing.</summary>
        public static bool HasHammer(FFVillager smith) => smith?.ToolStack?.Collectible?.Tool == EnumTool.Hammer;

        /// <summary>Metal tools the smiths have made today, against their daily number.</summary>
        public int SmithToolsLeftToday(Village v)
        {
            int today = (int)sapi.World.Calendar.TotalDays;
            if (v.SmithDay != today) { v.SmithDay = today; v.SmithToolsToday = 0; }
            int smiths = 0;
            foreach (FFVillager m in LoadedMembers(v.Id))
                if (m != null && m.Alive && m.Trade == EnumTrade.Smith && !m.IsChild && !m.IsLeaving) smiths++;
            return Math.Max(0, smiths * FFConfig.Current.Villager.ToolsPerDayPerSmith - v.SmithToolsToday);
        }

        /// <summary>
        /// The trade the smith should make a tool for next, and the tool, or null when nobody
        /// needs one a smith can make better than they have and the rack does not already hold.
        /// </summary>
        public EnumTrade? NextSmithJob(Village v, out Item tool)
        {
            tool = null;
            var catalogue = sapi.ModLoader.GetModSystem<WorldCatalogue>();
            if (v == null || catalogue == null) return null;
            // A full rack takes nothing, and a smith who made a tool for it would hammer for nothing.
            int cap = FFConfig.Current.Villager.ToolRackCap;
            if (v.ToolsInStock >= cap) return null;
            // Upgrades leave two places on the rack for bare hands.
            bool upgradesAllowed = v.ToolsInStock < cap - 2;

            // What the rack already holds, by kind, so each piece covers one worker.
            var onRack = new List<Item>();
            foreach (var kv in v.ToolRack)
            {
                if (kv.Value <= 0) continue;
                Item it = ItemFor(kv.Key);
                if (it?.Tool == null) continue;
                for (int i = 0; i < kv.Value; i++) onRack.Add(it);
            }

            EnumTrade? upgradeFor = null;
            Item upgradeTool = null;
            foreach (FFVillager m in LoadedMembers(v.Id))
            {
                if (m == null || !m.Alive || m.IsChild || m.IsLeaving) continue;
                Item best = catalogue.ToolFor(m.Trade, v.Tier, metalAllowed: true);
                if (best?.Tool == null || !WorldCatalogue.IsMetal(best)) continue;
                Item held = m.ToolStack?.Collectible as Item;
                if (held != null && (held.Tool != best.Tool || !Better(best, held))) continue;

                // Covered by something on the rack at least as good as what they hold.
                int cover = onRack.FindIndex(r => r.Tool == best.Tool && Better(r, held));
                if (cover >= 0) { onRack.RemoveAt(cover); continue; }

                // Only what the village can pay for now: a smith hammering for a tool the store
                // cannot cover would hammer all day for nothing. An upgrade keeps a reserve of
                // metal back, so better tools never eat the metal a building is waiting on.
                if (held == null)
                {
                    if (CanAffordTool(v, best)) { tool = best; return m.Trade; }
                    continue;
                }
                if (upgradesAllowed && upgradeFor == null && CanAffordTool(v, best, FFConfig.Current.Villager.SmithUpgradeMetalReserve))
                { upgradeFor = m.Trade; upgradeTool = best; }
            }
            tool = upgradeTool;
            return upgradeFor;
        }

        /// <summary>A smith's finished tool, paid for and put on the rack.</summary>
        public bool SmithMakeTool(Village v, EnumTrade trade, out string outcome)
        {
            if (SmithToolsLeftToday(v) <= 0) { outcome = "the smiths have made their tools for today"; return false; }
            if (v.ToolsInStock >= FFConfig.Current.Villager.ToolRackCap) { outcome = "the rack is full"; return false; }
            if (!TryMakeTool(v, trade, out outcome, bySmith: true)) return false;
            v.SmithToolsToday++;
            v.LastSmithToolDay = (int)sapi.World.Calendar.TotalDays;
            return true;
        }

        /// <summary>Whether the rack holds something better than the tool this worker has in hand.</summary>
        public bool RackHasBetterToolFor(Village village, FFVillager villager)
        {
            Item held = villager?.ToolStack?.Collectible as Item;
            if (village == null || held?.Tool == null || village.ToolsInStock == 0) return false;
            Item best = BestOnRack(village, held.Tool.Value, out _);
            return Better(best, held);
        }

        /// <summary>The best tool of a kind on the rack, and its code.</summary>
        private Item BestOnRack(Village village, EnumTool kind, out string code)
        {
            code = null;
            Item best = null;
            foreach (var kv in village.ToolRack)
            {
                if (kv.Value <= 0) continue;
                Item it = ItemFor(kv.Key);
                if (it?.Tool != kind) continue;
                if (best == null || Better(it, best)) { best = it; code = kv.Key; }
            }
            return best;
        }
    }
}

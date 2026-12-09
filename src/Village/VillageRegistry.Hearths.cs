using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The village's fires (BUILD_ORDER E9): the firepits its own builders placed, kept
    /// burning on cold days by the fire tender with firewood from the store.
    ///
    /// A firepit is the engine's own heat source (BlockEntityFirepit, an IHeatSource), so a
    /// fed hearth warms its room the way it warms a player. From the 1.22.7 decompile and
    /// assets: firewood burns 24 real seconds, four times that with nothing cooking, and is
    /// worth 1 wood. A pit lights the next piece from its fuel slot only while its
    /// canIgniteFuel flag is set, which only a player's firestarter sets
    /// (BlockFirepit.OnTryIgniteBlockOver); the tender sets it the same way, or a load of
    /// eight would burn one piece. A cold loaded hearth burns about 37 firewood a real hour,
    /// so the fires draw on a daily allowance (Lights.HearthWoodPerDay), not the whole store.
    ///
    /// Only pits recorded at placement (VillageBuildSite.HearthSpots) are tended, so a
    /// player's firepit in a village house is never touched. A pit with anything in its
    /// cooking slot is left alone (that is somebody's cooking on village wood), and one whose
    /// wood went faster than fire can burn it is left for 20 minutes: somebody is taking it
    /// out. A recorded spot found with no firepit is forgotten, so a player's pit built there
    /// later is not taken for the village's.
    /// </summary>
    public partial class VillageRegistry
    {
        /// <summary>Fastest a piece of firewood can burn, real seconds (firewood.json burnDuration).</summary>
        private const double FastestBurnSec = 24;

        private void NoteHearth(Village village, VillageBuildSite site, Block block, BlockPos at)
        {
            if (block?.Code == null) return;
            if (block.FirstCodePart() == "anvil")
            {
                // A smithy's station, so a lost anvil can be put back (RepairAnvil).
                site.StationSpot = new List<int> { at.X, at.Y, at.Z };
                site.StationCode = block.Code.ToShortString();
                return;
            }
            if (block.FirstCodePart() != "firepit") return;
            if (village != null) village.HearthsFound = false;   // look again now, not tomorrow
            site.HearthSpots ??= new List<int>();
            for (int i = 0; i + 2 < site.HearthSpots.Count; i += 3)
                if (site.HearthSpots[i] == at.X && site.HearthSpots[i + 1] == at.Y && site.HearthSpots[i + 2] == at.Z) return;
            site.HearthSpots.Add(at.X); site.HearthSpots.Add(at.Y); site.HearthSpots.Add(at.Z);
        }

        /// <summary>The village's recorded hearths, kept entries carrying their feed record over.</summary>
        private void FindHearths(Village v)
        {
            var old = new Dictionary<(int, int, int), VillageLight>();
            if (v.Hearths != null) foreach (VillageLight h in v.Hearths) old[(h.X, h.Y, h.Z)] = h;
            var found = new List<VillageLight>();
            var seen = new HashSet<(int, int, int)>();
            foreach (VillageBuildSite s in v.BuildSites)
            {
                if (s.State != EnumBuildState.Done) continue;
                s.HearthSpots ??= new List<int>();
                if (!s.HearthsBackfilled) Backfill(s);
                for (int i = 0; i + 2 < s.HearthSpots.Count && found.Count < 64; i += 3)
                {
                    var k = (s.HearthSpots[i], s.HearthSpots[i + 1], s.HearthSpots[i + 2]);
                    if (!seen.Add(k)) continue;
                    VillageLight h = old.TryGetValue(k, out VillageLight was) ? was : new VillageLight { X = k.Item1, Y = k.Item2, Z = k.Item3, Placed = true };
                    h.Site = s;
                    found.Add(h);
                }
            }
            v.Hearths = found;
            v.HearthsFound = true;
        }

        /// <summary>
        /// A site finished before 0.31.0 recorded no hearths. Its footprint is searched once
        /// for a firepit in a finished state, the only kind the blueprints place
        /// (firepit-extinct). Waits for the footprint to be loaded.
        /// </summary>
        private void Backfill(VillageBuildSite s)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var p = new BlockPos(0, 0, 0, 0);
            // Old sites may have no size recorded: the plan's, as the claims code does.
            BuildingPlan plan = Buildings?.Get(s.PlanCode);
            int w = s.SizeX > 0 ? s.SizeX : Math.Max(1, plan?.SizeXFor(sapi.World, s.Rotation) ?? 1);
            int d = s.SizeZ > 0 ? s.SizeZ : Math.Max(1, plan?.SizeZFor(sapi.World, s.Rotation) ?? 1);
            int h = Math.Max(8, plan?.SizeY ?? 16);
            for (int x = s.X; x < s.X + w; x++)
                for (int z = s.Z; z < s.Z + d; z++)
                    if (ba.GetChunkAtBlockPos(p.Set(x, s.Y, z)) == null) return;
            for (int x = s.X; x < s.X + w; x++)
                for (int z = s.Z; z < s.Z + d; z++)
                    for (int y = s.Y - 1; y <= s.Y + h; y++)
                    {
                        Block b = ba.GetBlock(p.Set(x, y, z));
                        // Only what a blueprint places: a lit or cold pit is somebody's fire.
                        if (b?.FirstCodePart() == "firepit" && b.Variant?["burnstate"] == "extinct") NoteHearth(null, s, b, p);
                    }
            s.HearthsBackfilled = true;
        }

        /// <summary>A firepit built and ready to burn, not one a player is still building.</summary>
        private static bool FinishedPit(Block b)
        {
            string state = b?.Variant?["burnstate"];
            return state == "extinct" || state == "lit" || state == "cold";
        }

        /// <summary>Forgets a recorded hearth whose pit is gone, so a player's pit later built there is not adopted.</summary>
        private void ForgetHearth(Village v, VillageLight h)
        {
            v.Hearths?.Remove(h);
            foreach (VillageBuildSite s in v.BuildSites)
            {
                List<int> spots = s.HearthSpots;
                if (spots == null) continue;
                for (int i = spots.Count - 3; i >= 0; i -= 3)
                    if (spots[i] == h.X && spots[i + 1] == h.Y && spots[i + 2] == h.Z) spots.RemoveRange(i, 3);
            }
        }

        /// <summary>Whether it is cold enough at the village for a fire to be worth its wood.</summary>
        public bool ColdEnoughForFires(Village v)
        {
            var c = sapi.World.BlockAccessor.GetClimateAt(v.Centre, EnumGetClimateMode.NowValues);
            return c != null && c.Temperature < FFConfig.Current.Lights.HearthsBelowC;
        }

        /// <summary>Firewood still allowed on the fires today.</summary>
        private int HearthWoodLeft(Village v)
        {
            int today = (int)sapi.World.Calendar.TotalDays;
            if (v.HearthWoodDay != today) { v.HearthWoodDay = today; v.HearthWoodToday = 0; }
            return Math.Max(0, FFConfig.Current.Lights.HearthWoodPerDay - v.HearthWoodToday);
        }

        /// <summary>The nearest hearth that wants wood and may have it, or null.</summary>
        public VillageLight NextHearth(Village v, int fromX, int fromZ)
        {
            if (v == null) return null;
            if (!v.HearthsFound) FindHearths(v);
            if (v.Hearths.Count == 0) return null;
            bool woodLeft = HearthWoodLeft(v) > 0;
            int load = FFConfig.Current.Lights.FirewoodPerLoad;
            double now = sapi.World.ElapsedMilliseconds / 1000.0;
            VillageLight best = null;
            long bestD = long.MaxValue;
            foreach (VillageLight h in new List<VillageLight>(v.Hearths))
            {
                if (now < h.SkipUntil) continue;
                var pos = new BlockPos(h.X, h.Y, h.Z, 0);
                if (sapi.World.BlockAccessor.GetChunkAtBlockPos(pos) == null) continue;
                if (sapi.World.BlockAccessor.GetBlockEntity(pos) is not BlockEntityFirepit pit) { ForgetHearth(v, h); continue; }
                if (!Tendable(v, h, pit, now)) continue;
                ItemStack fuel = pit.fuelSlot?.Itemstack;
                if (fuel != null && fuel.Collectible?.Code?.ToShortString() != "firewood" && fuel.Collectible?.Code?.ToString() != "game:firewood") continue;
                int have = fuel?.StackSize ?? 0;
                if (have * 2 >= load && pit.IsBurning) continue;
                // Past today's allowance only a pit with its own wood left, cold, is worth the walk: relit free.
                if (!woodLeft && (have == 0 || pit.IsBurning)) continue;
                long dx = h.X - fromX, dz = h.Z - fromZ, d = dx * dx + dz * dz;
                if (d < bestD) { bestD = d; best = h; }
            }
            return best;
        }

        /// <summary>
        /// Whether a pit is the village's to feed now: nothing cooking on it, not a pit in a
        /// construction stage, and its wood not gone faster than fire can burn it.
        /// </summary>
        private bool Tendable(Village v, VillageLight h, BlockEntityFirepit pit, double now)
        {
            if (!FinishedPit(pit.Block)) return false;
            if (pit.inputSlot != null && !pit.inputSlot.Empty) return false;
            if (h.FedCount > 0)
            {
                int have = pit.fuelSlot?.Itemstack?.StackSize ?? 0;
                // The burning piece left the slot when it was lit, so one more is allowed.
                int couldBurn = (int)Math.Ceiling((now - h.FedAt) / FastestBurnSec) + 1;
                if (have < h.FedCount - couldBurn)
                {
                    h.SkipUntil = now + 1200;
                    h.FedCount = -1;
                    FFLog.VillageOnChange(v, FFLog.Cat.Work, "hearth-tamper-" + h.X + "," + h.Z, "taken",
                        "The firewood in {0}'s fire at {1},{2},{3} went faster than it could burn. Left alone for a while.", v.Name, h.X, h.Y, h.Z);
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Tops a hearth's fuel slot up to a load of firewood from the store and lights it.
        /// Pays for exactly the pieces put in. Refuses a slot holding some other fuel.
        /// </summary>
        public bool TryFeedHearth(Village v, VillageLight h, out string why)
        {
            why = null;
            var pos = new BlockPos(h.X, h.Y, h.Z, 0);
            double now = sapi.World.ElapsedMilliseconds / 1000.0;
            if (sapi.World.BlockAccessor.GetBlockEntity(pos) is not BlockEntityFirepit pit) { ForgetHearth(v, h); why = "no firepit there now"; return false; }
            if (!Tendable(v, h, pit, now)) { why = "not ours to feed now"; return false; }
            Item firewood = sapi.World.GetItem(new AssetLocation("game", "firewood"));
            if (firewood == null) { why = "no firewood item is loaded"; return false; }

            ItemSlot slot = pit.fuelSlot;
            ItemStack had = slot.Itemstack;
            if (had != null && had.Collectible != firewood) { why = "something else is burning in it"; return false; }
            int load = Math.Min(FFConfig.Current.Lights.FirewoodPerLoad, firewood.MaxStackSize);
            int add = Math.Min(load - (had?.StackSize ?? 0), HearthWoodLeft(v));
            if (add <= 0 && (pit.IsBurning || had == null)) { why = "already fed"; return false; }

            if (add > 0)
            {
                var table = sapi.ModLoader.GetModSystem<ResourceTable>();
                var stack = new ItemStack(firewood, add);
                EnumVillageResource? pool = table?.Classify(stack);
                float cost = table == null ? 0 : table.ValueOf(stack);
                if (pool == null || !(cost > 0)) { why = "firewood has no value in the store"; return false; }
                if (!Spend(v, pool.Value, cost)) { why = "short of " + pool.Value.ToString().ToLowerInvariant() + " for firewood"; return false; }
                if (had == null) slot.Itemstack = stack;
                else had.StackSize += add;
                slot.MarkDirty();
                v.HearthWoodToday += add;
            }
            if (!pit.IsBurning && slot.Itemstack != null)
            {
                // What a firestarter does (BlockFirepit.OnTryIgniteBlockOver): without it the
                // pit lights one piece and never the next.
                pit.canIgniteFuel = true;
                pit.extinguishedTotalHours = sapi.World.Calendar.TotalHours;
                pit.igniteFuel();
            }
            pit.MarkDirty(true);
            h.FedCount = slot.Itemstack?.StackSize ?? 0;
            h.FedAt = now;
            return true;
        }

        public string DescribeHearths(Village v)
        {
            if (!v.HearthsFound) FindHearths(v);
            if (v.Hearths.Count == 0) return "no firepits its builders placed";
            int burning = 0, seen = 0;
            foreach (VillageLight h in v.Hearths)
            {
                if (sapi.World.BlockAccessor.GetBlockEntity(new BlockPos(h.X, h.Y, h.Z, 0)) is not BlockEntityFirepit pit) continue;
                seen++;
                if (pit.IsBurning) burning++;
            }
            return burning + " of " + seen + " firepit(s) burning" + (seen < v.Hearths.Count ? ", " + (v.Hearths.Count - seen) + " not loaded" : "")
                + ", " + v.HearthWoodToday + " firewood today";
        }
    }
}

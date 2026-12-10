using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Goods put down by a worker far from the stores, waiting for a courier (E19). Not in
    /// the ledger: a village owns what is in a pile only once someone has carried it home.
    /// The stacks are kept whole (ItemStack bytes), so what comes out is what went in.
    /// </summary>
    public class CourierPile
    {
        [JsonProperty] public int X;
        [JsonProperty] public int Y;
        [JsonProperty] public int Z;
        [JsonProperty] public List<string> Stacks = new List<string>();
        /// <summary>Items on the pile, all stacks together. Kept so the cap needs no decoding.</summary>
        [JsonProperty] public int Items;
        [JsonIgnore] public BlockPos Pos => new BlockPos(X, Y, Z, 0);
    }

    /// <summary>
    /// The courier (E19). A worker whose loads would have to be walked more than
    /// <see cref="FFConfig.CourierConfig.DropBeyond"/> blocks home puts them down in a pile
    /// where they stand and goes back to work, but only when the village has a courier to
    /// fetch them. The courier walks out, picks a load up and carries it to the storehouse,
    /// where it is deposited the same way any worker's is. Nothing reaches the ledger without
    /// being carried there.
    /// </summary>
    public partial class VillageRegistry
    {
        private static FFConfig.CourierConfig CourierCfg => FFConfig.Current.Courier;

        /// <summary>Where goods are delivered: the storehouse, or the centre when there is none.</summary>
        public BlockPos DeliveryPoint(Village v)
            => v == null ? null : v.HasStorehouse ? new BlockPos(v.StorehouseX, v.StorehouseY, v.StorehouseZ, 0) : v.Centre;

        /// <summary>A courier at home and able to fetch.</summary>
        public bool HasCourier(Village v) => CourierCount(v) > 0;

        private int CourierCount(Village v)
        {
            int n = 0;
            foreach (FFVillager m in LoadedMembers(v.Id))
                if (m.Alive && !m.IsChild && !m.IsLeaving && m.CaravanId == 0 && m.Trade == EnumTrade.Courier) n++;
            return n;
        }

        private static bool PilesWaiting(Village v)
        {
            if (v.Piles == null) return false;
            foreach (CourierPile p in v.Piles) if ((p.Stacks?.Count ?? 0) > 0) return true;
            return false;
        }

        /// <summary>
        /// Whether the labour allocator should want a courier at all: piles waiting, or a
        /// plot of the village's far enough from the stores that its loads would be piled.
        /// </summary>
        private bool CourierWanted(Village v)
        {
            // Piles waiting are fetched even with the courier switched off: only new piling stops.
            if (PilesWaiting(v)) return true;
            if (!CourierCfg.Enabled) return false;
            BlockPos home = DeliveryPoint(v);
            if (home == null || v.Plots == null) return false;
            float far = CourierCfg.DropBeyond;
            foreach (VillagePlot p in v.Plots)
            {
                double dx = p.CentreX - home.X, dz = p.CentreZ - home.Z;
                if (dx * dx + dz * dz > far * far) return true;
            }
            return false;
        }

        private static int PiledItems(Village v)
        {
            int n = 0;
            if (v.Piles != null) foreach (CourierPile p in v.Piles) n += Math.Max(0, p.Items);
            return n;
        }

        /// <summary>
        /// Whether this worker should put the load down for the courier rather than walk it
        /// home. Never a courier's own load, never food (a harvest sitting on a pile is a
        /// village going hungry with food in the fields), never something the village would
        /// refuse at the storehouse (that is put down at the storehouse door as before), and
        /// never past what its couriers can be expected to clear.
        /// </summary>
        public bool ShouldPile(Village v, FFVillager who, BlockPos drop)
        {
            if (v == null || who == null || drop == null || !CourierCfg.Enabled) return false;
            if (who.Trade == EnumTrade.Courier || !who.IsCarrying) return false;
            double dx = who.Pos.X - (drop.X + 0.5), dz = who.Pos.Z - (drop.Z + 0.5);
            if (dx * dx + dz * dz <= CourierCfg.DropBeyond * CourierCfg.DropBeyond) return false;
            int couriers = CourierCount(v);
            if (couriers == 0) return false;
            if (PiledItems(v) + who.CarriedCount > CourierCfg.MaxPiledItemsPerCourier * couriers) return false;

            var table = sapi.ModLoader.GetModSystem<ResourceTable>();
            ItemStack stack = who.CarriedStack;
            EnumVillageResource? pool = table?.Classify(stack);
            if (pool == null || pool == EnumVillageResource.Food) return false;
            float value = table.ValueOf(stack);
            return value > 0 && !float.IsInfinity(value);
        }

        /// <summary>Puts the worker's whole load in the nearest pile within reach, or starts one where they stand.</summary>
        public bool PileCarried(Village v, FFVillager who, out string outcome) => PileCarried(v, who, out outcome, out _);

        public bool PileCarried(Village v, FFVillager who, out string outcome, out CourierPile pile)
        {
            outcome = null;
            pile = null;
            if (v == null || who == null || !who.IsCarrying) return false;
            v.Piles ??= new List<CourierPile>();
            ItemStack stack = who.TakeCarried();
            if (stack == null || stack.StackSize <= 0) return false;

            int x = (int)Math.Floor(who.Pos.X), y = (int)Math.Floor(who.Pos.Y), z = (int)Math.Floor(who.Pos.Z);
            int reach = CourierCfg.PileReach;
            foreach (CourierPile p in v.Piles)
                if (Math.Abs(p.X - x) <= reach && Math.Abs(p.Z - z) <= reach && Math.Abs(p.Y - y) <= 3) { pile = p; break; }
            if (pile == null)
            {
                pile = new CourierPile { X = x, Y = y, Z = z };
                v.Piles.Add(pile);
            }

            AddToPile(pile, stack);
            outcome = "left " + stack.StackSize + "x " + stack.GetName() + " for the courier at " + pile.X + "," + pile.Y + "," + pile.Z;
            FFLog.VillageVerbose(v, FFLog.Cat.Work, "{0} {1}.", who.GetName(), outcome);
            return true;
        }

        private void AddToPile(CourierPile pile, ItemStack stack)
        {
            pile.Stacks ??= new List<string>();
            pile.Items += stack.StackSize;
            for (int i = 0; i < pile.Stacks.Count; i++)
            {
                ItemStack have = Decode(pile.Stacks[i]);
                if (have == null || !have.Satisfies(stack) || !stack.Satisfies(have)) continue;
                have.StackSize += stack.StackSize;
                pile.Stacks[i] = Encode(have);
                return;
            }
            pile.Stacks.Add(Encode(stack));
        }

        private static string Encode(ItemStack s) => Convert.ToBase64String(s.ToBytes());

        private ItemStack Decode(string data)
        {
            try
            {
                var s = new ItemStack(Convert.FromBase64String(data));
                return s.ResolveBlockOrItem(sapi.World) && s.StackSize > 0 ? s : null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>The nearest pile to a position that is not on the skip list.</summary>
        public CourierPile NearestPile(Village v, Vec3d from, System.Func<CourierPile, bool> skip)
        {
            CourierPile best = null;
            double bestD = double.MaxValue;
            if (v?.Piles == null) return null;
            foreach (CourierPile p in v.Piles)
            {
                if (p.Stacks == null || p.Stacks.Count == 0 || (skip != null && skip(p))) continue;
                double dx = p.X + 0.5 - from.X, dz = p.Z + 0.5 - from.Z;
                double d = dx * dx + dz * dz;
                if (d < bestD) { bestD = d; best = p; }
            }
            return best;
        }

        public bool PileStands(Village v, CourierPile p) => p != null && v?.Piles != null && v.Piles.Contains(p) && (p.Stacks?.Count ?? 0) > 0;

        /// <summary>
        /// The courier picks up as much of one kind as they can carry. Returns how many they
        /// actually took, which is what comes off the pile. A stack that no longer resolves
        /// (its mod removed) is dropped from the pile and logged.
        /// </summary>
        public int TakeFromPile(Village v, CourierPile pile, FFVillager who)
        {
            if (!PileStands(v, pile) || who == null) return 0;
            int took = 0;
            for (int i = 0; i < pile.Stacks.Count; i++)
            {
                ItemStack s = Decode(pile.Stacks[i]);
                if (s == null)
                {
                    FFLog.Info(FFLog.Cat.Work, "{0}: a piled stack no longer resolves and is dropped.", v.Name);
                    pile.Stacks.RemoveAt(i--);
                    continue;
                }
                if (who.IsCarrying && !who.CarriedStack.Satisfies(s)) continue;
                int taken = who.TryCarry(s);
                if (taken <= 0) continue;
                took += taken;
                pile.Items = Math.Max(0, pile.Items - taken);
                s.StackSize -= taken;
                if (s.StackSize <= 0) pile.Stacks.RemoveAt(i--);
                else pile.Stacks[i] = Encode(s);
            }
            if (pile.Stacks.Count == 0) v.Piles.Remove(pile);
            return took;
        }

        /// <summary>The courier could not get home with it: back on a pile where they stand. Returns that pile.</summary>
        public CourierPile RepileCarried(Village v, FFVillager who)
        {
            PileCarried(v, who, out _, out CourierPile pile);
            return pile;
        }
    }
}

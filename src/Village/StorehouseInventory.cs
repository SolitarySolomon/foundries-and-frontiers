using System;
using Vintagestory.API.Common;

namespace FoundriesFrontiers
{
    /// <summary>
    /// A slot that only accepts one kind of thing.
    ///
    /// The storehouse shows one row per pool, so the row a stack lands in has to mean
    /// something. Without this a player could drop planks into the food row and the
    /// village would count them as dinner.
    /// </summary>
    public class ItemSlotPool : ItemSlotSurvival
    {
        public readonly EnumVillageResource Pool;
        private ResourceTable table;

        public ItemSlotPool(InventoryBase inventory, EnumVillageResource pool, ResourceTable table)
            : base(inventory)
        {
            Pool = pool;
            this.table = table;
        }

        private bool Accepts(ItemStack stack)
        {
            if (stack == null) return false;
            if (table == null) return false;
            if (inventory is StorehouseInventory s && s.IsSealed != null && s.IsSealed()) return false;
            return table.Classify(stack) == Pool;
        }

        /// <summary>
        /// Hands this slot the table it needs to judge what it will accept.
        ///
        /// Slots are built in the block entity's constructor, before the world is
        /// available, so they start out refusing everything. This is how they are told
        /// what they are for once there is an api to ask.
        /// </summary>
        public void UseTable(ResourceTable resourceTable) => table = resourceTable;

        public override bool CanHold(ItemSlot sourceSlot)
            => Accepts(sourceSlot?.Itemstack) && base.CanHold(sourceSlot);

        public override bool CanTakeFrom(ItemSlot sourceSlot, EnumMergePriority priority = EnumMergePriority.AutoMerge)
            => Accepts(sourceSlot?.Itemstack) && base.CanTakeFrom(sourceSlot, priority);
    }

    /// <summary>
    /// The storehouse's grid: one row per pool, a fixed number of columns.
    ///
    /// This inventory is not the truth. It is a picture of the ledger, rebuilt from it
    /// when someone opens the door and read back into it when they change something.
    /// The ledger has to stay authoritative because a village whose chunks are unloaded
    /// has no block entities at all, and a village's stores cannot stop existing just
    /// because nobody is standing next to the crate.
    /// </summary>
    public class StorehouseInventory : InventoryGeneric
    {
        public const int Columns = 8;

        public static int SlotCount => VillageResources.Count * Columns;

        public StorehouseInventory(string className, string instanceId, ICoreAPI api, ResourceTable table)
            : base(SlotCount, className, instanceId, api,
                   (id, inv) => new ItemSlotPool(inv, PoolForSlot(id), table))
        {
        }

        /// <summary>
        /// Teaches an already built inventory about the world.
        ///
        /// Used instead of replacing the inventory in Initialize, because the engine
        /// loads saved contents into it before Initialize runs and a replacement threw
        /// all of that away.
        /// </summary>
        public void Adopt(ICoreAPI api, ResourceTable table)
        {
            for (int i = 0; i < Count; i++)
            {
                if (this[i] is ItemSlotPool slot) slot.UseTable(table);
            }
        }

        /// <summary>Slots run left to right, one pool per row.</summary>
        public static EnumVillageResource PoolForSlot(int slotId)
        {
            int row = slotId / Columns;
            if (row < 0 || row >= VillageResources.Count) row = 0;
            return VillageResources.All[row];
        }

        public static int FirstSlotOf(EnumVillageResource r) => (int)r * Columns;

        /// <summary>
        /// Says whether the grid is currently a picture of a ledger rather than real goods.
        /// Set by the block entity, which is the only thing that knows.
        /// </summary>
        public Func<bool> IsMirror;

        /// <summary>
        /// Says whether the crate takes nothing at all: one carrying a village's id that is not
        /// the crate on record. Its shelves are emptied on every rebuild, so anything a hopper
        /// pushed into it would be deleted, not credited. Set by the block entity, server side.
        /// </summary>
        public Func<bool> IsSealed;

        /// <summary>
        /// Nothing on a ledger's shelf ages.
        ///
        /// The shelf is a picture. Left to tick, bread on it went stale and then rotten, the
        /// rot replaced the bread in its slot, and the slot change was read back as the bread
        /// being taken out: the village's food quietly drained through a crate nobody had
        /// touched. The ledger's own stores do not spoil, so neither does their picture. This
        /// is what the game's own trader inventory does with its stock. A crate whose village
        /// is gone holds real goods again, and those rot like anything else.
        /// </summary>
        public override float GetTransitionSpeedMul(EnumTransitionType transType, ItemStack stack)
        {
            if (IsMirror != null && IsMirror()) return 0f;
            return base.GetTransitionSpeedMul(transType, stack);
        }
    }
}

using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The village's stores, made physical.
    ///
    /// The ledger is the truth and this is its face. When you open the crate the grid is
    /// built from the ledger; when you move something the ledger is told what changed.
    /// It has to work this way round: an unloaded village has no block entities at all,
    /// and a village's grain cannot stop existing because nobody is standing next to it.
    ///
    /// One row per pool, eight columns, and a slot only accepts things that belong in its
    /// row. What you see is only as much as fits, so the hover text carries the real
    /// totals for a village with more wood than a crate can show.
    /// </summary>
    public class BlockEntityStorehouse : BlockEntityOpenableContainer
    {
        private long roomReadAt = -1;

        /// <summary>
        /// The rate the game would spoil food at in this storehouse: its room, walls, light and
        /// the season (InWorldContainer.GetPerishRate). The ledger's food ages at it (E8). The
        /// room is re-read once a minute, so a cellar built round it counts. Negative while
        /// part of its room is unloaded, when the game spoils nothing there either.
        /// </summary>
        public float PerishRate()
        {
            if (container == null || Api == null) return 1f;
            long now = Api.World.ElapsedMilliseconds;
            if (roomReadAt < 0 || now - roomReadAt > 60000) { container.ReloadRoom(); roomReadAt = now; }
            // The game spoils nothing in a room with a chunk unloaded (InWorldContainer.OnTick).
            Room room = Api.ModLoader.GetModSystem<RoomRegistry>()?.GetRoomForPosition(Pos);
            if (room != null && room.AnyChunkUnloaded != 0) return -1f;
            float r = container.GetPerishRate();
            return float.IsFinite(r) ? r : 1f;
        }

        public long VillageId;

        /// <summary>
        /// Set when the village that owned this died. An abandoned storehouse stops
        /// mirroring a ledger that no longer exists and becomes an ordinary box holding
        /// whatever was left, which anyone can break open and empty.
        /// </summary>
        public bool Abandoned;

        /// <summary>Whose stores these were, for the hover text once they are nobody's.</summary>
        public string RuinedName = "";

        /// <summary>
        /// The village's name, copied here so the client can label the crate. The client
        /// has no village registry to ask, so anything it needs to show has to be sent.
        /// </summary>
        public string VillageName = "";

        private StorehouseInventory inventory;
        private bool rebuilding;

        /// <summary>
        /// What each row was worth the last time the crate was filled from the ledger.
        ///
        /// This has to exist because the shelves hold less than a village can. Comparing
        /// a row against the ledger total would read a full crate belonging to a village
        /// with two thousand wood as somebody having stolen fifteen hundred of it the
        /// moment they picked up a single log. The crate can only ever report the change
        /// in what it was showing.
        /// </summary>
        private readonly float[] shownValue = new float[VillageResources.Count];

        /// <summary>
        /// How many of each shape the last rebuild put on each row, by item code.
        ///
        /// A withdrawal is counted in items, not read back as a change in the row's value,
        /// because a shelf item is priced at what it costs to make and a handed-in one at
        /// the least it is worth, and the two differ. Counting tells them apart.
        /// </summary>
        private readonly Dictionary<string, int>[] shelved = NewShelves();

        /// <summary>What one of each shelved shape costs to draw out, from the last rebuild.</summary>
        private readonly Dictionary<string, float> shelfPrice = new Dictionary<string, float>();

        /// <summary>
        /// Shelf goods taken out and paid for at the shelf price, by code, that may come
        /// back at that price.
        ///
        /// Without it, picking up a stack of cobblestone by mistake and putting it back
        /// would cost a village-full of stone: drawn at 4.5 apiece, which is what eight
        /// stones and a clay make, handed back at the 1 a cobblestone is weighted. Bounded
        /// by what was actually paid, so it can never credit more than it debited, and in
        /// memory only: a reload forgets it, which errs towards the village.
        /// </summary>
        private readonly Dictionary<string, float> returnable = new Dictionary<string, float>();

        private static Dictionary<string, int>[] NewShelves()
        {
            var rows = new Dictionary<string, int>[VillageResources.Count];
            for (int i = 0; i < rows.Length; i++) rows[i] = new Dictionary<string, int>();
            return rows;
        }

        private static string CodeOf(ItemStack stack) => stack?.Collectible?.Code?.ToShortString();

        /// <summary>Totals for the dialog, sent to the client with the block entity.</summary>
        private string[] displayTotals = new string[VillageResources.Count];

        /// <summary>
        /// What the open dialog should be showing for a pool right now.
        ///
        /// Read every frame by the window rather than handed over once when it opens, so
        /// the numbers move as you take things off the shelf instead of being a snapshot
        /// of what was there when you walked up.
        /// </summary>
        public string TotalFor(EnumVillageResource pool)
        {
            int i = (int)pool;
            return displayTotals != null && i < displayTotals.Length ? displayTotals[i] ?? "" : "";
        }

        public override InventoryBase Inventory => inventory;
        public override string InventoryClassName => "ffstorehouse";

        public BlockEntityStorehouse()
        {
            // The table is not available until Initialize, so slots start unrestricted
            // and are replaced once the block entity knows where it lives.
            inventory = new StorehouseInventory(InventoryClassName, "ffstorehouse-0", null, null);
            inventory.IsMirror = () => !Abandoned && VillageId != 0;
        }

        public override void Initialize(ICoreAPI api)
        {
            // Teach the existing inventory about the world rather than replacing it.
            //
            // The engine calls FromTreeAttributes before Initialize, so by the time we get
            // here the constructor's inventory already holds everything that was saved.
            // Swapping in a fresh one threw all of it away, which nobody noticed while a
            // village was alive because the shelves are rebuilt from the ledger anyway.
            // It showed up on the one path where they are not: a ruined crate came back
            // empty after a chunk reload and its loot was gone for good.
            inventory.Adopt(api, api.ModLoader.GetModSystem<ResourceTable>());

            base.Initialize(api);
            inventory.LateInitialize(InventoryClassName + "-" + Pos, api);
            inventory.SlotModified += OnSlotModified;

            if (api.Side == EnumAppSide.Server)
            {
                inventory.IsSealed = () => !Abandoned && VillageId != 0
                    && Registry?.IsUnrecordedStorehouse(this) == true;

                RebuildFromLedger();

                // A crate loading with the id of a village that no longer exists is either
                // one whose village was removed or abandoned while it sat in an unloaded
                // chunk, or a leftover from a build that never cleaned up. Either way it
                // must not go on looking like a living village's stores, so settle it as
                // soon as the chunk is finished loading rather than at the next day tick.
                if (!Abandoned && VillageId != 0 && Village == null)
                {
                    api.Event.EnqueueMainThreadTask(() => Registry?.SettleOrphan(this), "ffsettleorphan");
                }

                // A crate carrying a living village's id that is not the one on record,
                // while the recorded one stands: a WorldEdit copy. Checked once the chunk is
                // in, when the registry can see both.
                if (!Abandoned && VillageId != 0)
                {
                    api.Event.EnqueueMainThreadTask(() =>
                    {
                        if (Api?.World?.BlockAccessor.GetBlockEntity(Pos) != this) return;
                        if (Registry?.IsCopyOfLiveStorehouse(this) != true) return;
                        Api.Logger.Warning(
                            "[F&F] The storehouse at {0} is a copy of {1}'s, which stands elsewhere. Emptied and unlinked.",
                            Pos, Village?.Name ?? ("#" + VillageId));
                        Unbind();
                    }, "ffcheckcopy");
                }
            }
        }

        private VillageRegistry Registry => Api?.ModLoader?.GetModSystem<VillageRegistry>();

        private Village Village => Registry?.Get(VillageId);

        // --- the ledger is the truth ------------------------------------------------

        /// <summary>
        /// Fills the grid from the ledger. Server side only, because the client is shown
        /// the result rather than working it out for itself.
        /// </summary>
        public void RebuildFromLedger()
        {
            Village v = Village;
            if (v == null || Abandoned || Api?.Side != EnumAppSide.Server) return;

            // Not the crate on record: a copy, or one left behind when the record moved.
            // It is not a door into the stores, so it shows nothing and gives nothing.
            // Without this a copy pasted far from its original, whose ground is unloaded
            // so it cannot be proven a copy, was a working window onto the ledger.
            if (Registry?.IsUnrecordedStorehouse(this) == true)
            {
                ShowNothing();
                return;
            }

            rebuilding = true;
            try
            {
                var table = Api.ModLoader.GetModSystem<ResourceTable>();
                int tier = v.Tier;
                VillageName = v.Name;

                foreach (EnumVillageResource pool in VillageResources.All)
                {
                    int first = StorehouseInventory.FirstSlotOf(pool);
                    for (int c = 0; c < StorehouseInventory.Columns; c++) inventory[first + c].Itemstack = null;
                    shelved[(int)pool].Clear();

                    float held = v.Ledger.Get(pool);
                    shownValue[(int)pool] = 0;
                    displayTotals[(int)pool] = held <= 0 ? "" : held.ToString("0.#");
                    if (held <= 0) continue;

                    // Every shape the village has learned to make gets its own slot, so a
                    // place that can saw still offers you firewood and logs rather than
                    // silently replacing them with planks. Taking one debits the pool by
                    // what that shape is worth, and the shelves are refilled straight
                    // after, so you can keep drawing until the pool is empty.
                    var forms = table?.UnlockedForms(pool, tier);
                    if (forms == null || forms.Count == 0) continue;

                    // Each shape gets an equal share of the pool, so offering three of
                    // them never adds up to more than the village actually has and no
                    // single shape starves the others.
                    float budget = held / forms.Count;
                    float placedTotal = 0;
                    int slot = first;

                    foreach (ResourceForm form in forms)
                    {
                        if (slot >= first + StorehouseInventory.Columns) break;

                        ItemStack sample = StackFromCode(form.Code);
                        if (sample == null) continue;

                        // What it costs to make, not what it weighs. A plank is a twelfth
                        // of a log because that is what the saw makes, and a brick is four
                        // clay and its share of a pit kiln's fuel.
                        float perItem = Math.Max(0.01f, table.WithdrawPrice(sample, pool));
                        int count = (int)Math.Floor(budget / perItem);
                        count = Math.Min(count, sample.Collectible.MaxStackSize);
                        if (count <= 0) continue;

                        ItemStack stack = sample.Clone();
                        stack.StackSize = count;
                        inventory[slot].Itemstack = stack;
                        slot++;

                        string code = CodeOf(stack);
                        shelved[(int)pool].TryGetValue(code, out int already);
                        shelved[(int)pool][code] = already + count;
                        shelfPrice[code] = perItem;

                        placedTotal += count * perItem;
                    }

                    shownValue[(int)pool] = placedTotal;

                    // Say so when the shelves hold less than the village does, rather
                    // than letting a partial figure read as the whole.
                    if (placedTotal < held - 0.01f)
                    {
                        displayTotals[(int)pool] = held.ToString("0.#") + " held";
                    }
                }
            }
            finally
            {
                rebuilding = false;
            }

            MarkDirty(true);
        }

        /// <summary>
        /// What a pool comes back out as: whatever the village currently knows how to
        /// make, not whatever went in last.
        ///
        /// The crate is deliberately a converter. Bring a village raw material and take
        /// back the best shape it can put that value into, which for wood is firewood in
        /// a hamlet and planks once it can saw. What it cannot do is hand you something
        /// its tier has not unlocked, so a founding settlement has no planks to give you
        /// however many logs you push across the counter. Nor does it convert for free:
        /// every shape costs what the game says it takes to make (see
        /// ResourceTable.WithdrawPrice), so a log buys the twelve planks a saw makes from
        /// it, not sixteen.
        /// </summary>
        /// <remarks>
        /// The tier is passed in rather than read off the village, because the one caller
        /// that needs it is turning the crate into a ruin, and by then the village may
        /// already be out of the registry or long gone.
        /// </remarks>
        private ItemStack SampleStack(EnumVillageResource pool, int tier)
        {
            var table = Api.ModLoader.GetModSystem<ResourceTable>();
            return StackFromCode(table?.PrimaryFormFor(pool, tier));
        }

        private ItemStack StackFromCode(string code)
        {
            if (string.IsNullOrEmpty(code)) return null;

            var loc = new AssetLocation(code);
            Item item = Api.World.GetItem(loc);
            if (item != null) return new ItemStack(item, 1);

            Block block = Api.World.GetBlock(loc);
            if (block != null && block.BlockId != 0) return new ItemStack(block, 1);

            return null;
        }

        /// <summary>
        /// Somebody moved something. Work out what the row is now worth and tell the
        /// ledger the difference, so taking from a village is recorded as spending on
        /// the day it happened rather than quietly vanishing from the books.
        /// </summary>
        private void OnSlotModified(int slotId)
        {
            // An abandoned crate answers to nobody. What is in it is simply what is in it.
            if (rebuilding || Abandoned || Api?.Side != EnumAppSide.Server) return;

            Village v = Village;
            if (v == null) return;

            // Only the crate on record trades with the ledger. Its shelves were emptied by
            // RebuildFromLedger, so nothing here was ever the village's to pay for.
            if (Registry?.IsUnrecordedStorehouse(this) == true) return;

            EnumVillageResource pool = StorehouseInventory.PoolForSlot(slotId);
            var table = Api.ModLoader.GetModSystem<ResourceTable>();
            if (table == null) return;

            // What is on the row now: shelf shapes counted by code, anything else valued
            // as a fresh deposit. Every slot holds only shelf goods straight after a
            // rebuild, so anything that is not one arrived since.
            Dictionary<string, int> had = shelved[(int)pool];
            var sampleOf = new Dictionary<string, ItemStack>();
            var lifeIn = new Dictionary<string, float>();
            float credit = 0;
            string newestCode = null;
            bool newArrivals = false;

            int first = StorehouseInventory.FirstSlotOf(pool);
            for (int c = 0; c < StorehouseInventory.Columns; c++)
            {
                ItemStack stack = inventory[first + c].Itemstack;
                if (stack == null) continue;
                string code = CodeOf(stack);

                if (code != null && had.ContainsKey(code))
                {
                    sampleOf.TryAdd(code, stack);
                    lifeIn.TryGetValue(code, out float l);
                    lifeIn[code] = l + table.LifeLeft(stack) * stack.StackSize;
                    continue;
                }

                credit += table.ValueOf(stack);
                newestCode ??= code;
                newArrivals = true;
            }

            // Shelf shapes that moved, counted in fresh loaves rather than loaves. The
            // shelf's own goods do not age (see StorehouseInventory), so every unit the
            // rebuild put there is worth exactly one; anything that has aged arrived since.
            // Counting by number alone let a player click a stack of nearly rotten bread
            // onto a full shelf stack, which the engine answers by swapping the two, and
            // walk off with the fresh one for nothing: same code, same count, no change.
            // Perishables merge into the shelf stack and average their state, so newcomers
            // cannot be told apart one by one; this reads the row as a whole.
            //
            // A fall is paid for at the shelf price. A rise comes back at that price up to
            // what was paid for; beyond that it is a deposit like any other.
            float debit = 0;
            bool moved = false;
            var drawn = new Dictionary<string, float>();
            var returned = new Dictionary<string, float>();
            foreach (var kv in had)
            {
                lifeIn.TryGetValue(kv.Key, out float lifeNow);
                float change = lifeNow - kv.Value;
                if (!float.IsFinite(change)) change = -kv.Value;   // unreadable: treat the row as taken
                if (Math.Abs(change) < 1e-3f) continue;
                moved = true;

                float price = shelfPrice.TryGetValue(kv.Key, out float p) ? p : 0;
                if (change < 0)
                {
                    debit += -change * price;
                    drawn[kv.Key] = -change;
                    continue;
                }

                returnable.TryGetValue(kv.Key, out float owed);
                float back = Math.Min(change, owed);
                if (back > 0)
                {
                    credit += back * price;
                    returned[kv.Key] = back;
                }

                float extra = change - back;
                if (extra > 0 && sampleOf.TryGetValue(kv.Key, out ItemStack sample))
                {
                    ItemStack one = sample.Clone();
                    one.StackSize = 1;
                    credit += table.ValueOf(one, 1f) * extra;
                }
                newestCode ??= kv.Key;
            }

            // Nothing that matters changed: a slot was touched without anything moving,
            // which a container does when it refreshes its contents. Rebuilding here
            // would churn the shelves for nothing.
            if (!moved && !newArrivals) return;

            foreach (var kv in returned) returnable[kv.Key] -= kv.Value;

            float delta = credit - debit;

            // The pot a meal came in is paid for whatever else moved in the same click.
            if (newArrivals) CreditContainers(v, pool, first, table);

            if (delta > 0)
            {
                v.Ledger.Deposit(pool, delta, newestCode);
                Api.Logger.Notification("[F&F] {0} was given {1:0.##} {2}.", v.Name, delta, pool);
                OweReturns(drawn);
            }
            else if (delta == 0)
            {
                OweReturns(drawn);
            }
            else
            {
                // Take exactly what left the shelf, or nothing.
                //
                // This used to clamp at whatever the pool had left, which quietly handed
                // out free goods: anything that spends from the ledger without the crate
                // knowing leaves the shelves showing the old figure, and emptying the row
                // then gave a full row of items for a partial debit. Refusing instead
                // means the worst case is a rebuild that puts the goods back, which is
                // visible and costs nobody anything.
                if (!v.Ledger.Withdraw(pool, -delta))
                {
                    // The goods are already in the player's hands by the time this runs,
                    // so refusing outright would hand them over for free and leave the
                    // stock untouched. Take everything that is there instead, and say so:
                    // with every spend now refreshing the crate, a shortfall here means
                    // something is genuinely out of step and is worth seeing in the log.
                    float taken = v.Ledger.WithdrawUpTo(pool, -delta);
                    Api.Logger.Warning(
                        "[F&F] {0} was short on {1}: {2:0.#} left the shelf but only {3:0.#} was there.",
                        v.Name, pool, -delta, taken);
                }
                else
                {
                    // Paid for in full, so these may come back at what they cost. A short
                    // withdrawal is not: the goods left for less than their price, and
                    // crediting them back at full price would pay out the difference.
                    OweReturns(drawn);

                    // No reputation system yet, so this is only recorded. G4 turns it into
                    // a standing hit, and the ledger already knows the stock went down
                    // without anybody depositing it, which is the signal it will read.
                    Api.Logger.Notification("[F&F] {0} lost {1:0.##} {2} from its storehouse.", v.Name, -delta, pool);
                }
            }

            // Put the shelves back to what the village now holds. This is what lets you
            // keep taking stack after stack until the pool is actually empty, and it is
            // what absorbs a deposit larger than a slot could ever show.
            RebuildFromLedger();
        }

        /// <summary>Records shelf goods paid for at the shelf price, so they may come back at it.</summary>
        private void OweReturns(Dictionary<string, float> drawn)
        {
            foreach (var kv in drawn)
            {
                returnable.TryGetValue(kv.Key, out float owed);
                returnable[kv.Key] = owed + kv.Value;
            }
        }

        /// <summary>
        /// Pays for the crocks and bowls a donated meal came in.
        ///
        /// The row is about to be rebuilt from the ledger, which nulls every slot, so
        /// anything that arrived as a container disappears. Without this a player handing
        /// a village a cooking pot of stew loses the pot.
        /// </summary>
        private void CreditContainers(Village v, EnumVillageResource pool, int first, ResourceTable table)
        {
            if (table == null) return;

            for (int c = 0; c < StorehouseInventory.Columns; c++)
            {
                ItemStack stack = inventory[first + c].Itemstack;
                if (stack == null) continue;
                if (!table.ContainerOf(stack, out EnumVillageResource cpool, out float cvalue)) continue;
                if (cpool == pool) continue;   // already counted in this row's delta

                v.Ledger.Deposit(cpool, cvalue, null);
                Api.Logger.Notification(
                    "[F&F] {0} kept the {1} the meal came in (+{2:0.#} {3}).",
                    v.Name, stack.GetName(), cvalue, cpool);
            }
        }

        // --- opening it -------------------------------------------------------------

        /// <summary>
        /// Who may open a living village's stores (E19): anyone in creative, or everyone when
        /// Stall.StorehouseClosedToPlayers is off. Everyone else trades at the stall; standing
        /// with a village (G) is what will open it later. Not even the founder: a free take
        /// sold straight back at the stall was credit, and in multiplayer other players' gears.
        /// Sent to the client as <see cref="openTo"/>, since the client has no
        /// registry; "" is open to all, "-" to nobody.
        /// </summary>
        private string openTo = "";

        private string ComputeOpenTo()
        {
            Village v = Village;
            if (Abandoned || VillageId == 0 || v == null || !FFConfig.Current.Stall.StorehouseClosedToPlayers) return "";
            return "-";
        }

        private bool PlayerMayOpen(IPlayer p, string rule)
        {
            if (p == null) return false;
            if (string.IsNullOrEmpty(rule) || p.WorldData?.CurrentGameMode == EnumGameMode.Creative) return true;
            return false;   // "-": kept out
        }

        /// <summary>
        /// Client side opens the dialog, which asks the server to open the inventory for
        /// real. The base class handles that exchange; all this has to do is name the
        /// window and say how wide the grid is.
        /// </summary>
        public override bool OnPlayerRightClick(IPlayer byPlayer, BlockSelection blockSel)
        {
            if (Api.Side == EnumAppSide.Client && !PlayerMayOpen(byPlayer, openTo))
            {
                (Api as ICoreClientAPI)?.TriggerIngameError(this, "ffstoreclosed",
                    "These are " + (VillageName == "" ? "the village" : VillageName) + "'s stores. Trade with its trader.");
                return true;
            }
            if (Api.Side == EnumAppSide.Client)
            {
                toggleInventoryDialogClient(byPlayer, () => new GuiDialogStorehouse(
                    DialogTitle(), Inventory, Pos, Api as ICoreClientAPI, this));
            }

            return true;
        }

        /// <summary>
        /// Rebuilt from the ledger at the moment someone asks to look inside, so the
        /// crate always shows what the village actually has rather than what it had the
        /// last time a villager walked past.
        ///
        /// This hangs off the open packet because the base class's own OnInventoryOpened
        /// is not virtual, and the packet arrives before the inventory is handed over.
        /// </summary>
        public override void OnReceivedClientPacket(IPlayer player, int packetid, byte[] data)
        {
            if (packetid == (int)EnumBlockEntityPacketId.Open && Api?.Side == EnumAppSide.Server)
            {
                // Kept out (E19): the inventory is never opened for them, so the server
                // drops anything they try to move.
                if (!PlayerMayOpen(player, ComputeOpenTo()))
                {
                    (player as IServerPlayer)?.SendMessage(GlobalConstants.GeneralChatGroup,
                        "These are " + (Village?.Name ?? "the village") + "'s stores. Trade with its trader.", EnumChatType.Notification);
                    return;
                }

                // An orphan is settled before anybody gets a look inside, not after.
                // Settling a removed village's crate takes it out of the world, and then
                // there is nothing left to open.
                if (!Abandoned && VillageId != 0 && Village == null)
                {
                    Registry?.SettleOrphan(this);
                    if (Api.World.BlockAccessor.GetBlockEntity(Pos) != this) return;

                    // **A held crate stays shut.** Its shelves are the last ledger copy
                    // saved with the chunk, and with no village behind it nothing debits
                    // what is taken. When the data is fixed the village rebuilds the
                    // shelves from a ledger that never lost anything, and the goods exist
                    // twice. Breaking it is already refused for the same reason.
                    // The client has already drawn the shelves by now, and the server drops
                    // every click, so say why rather than let the goods look takeable.
                    if (Registry?.MustHoldCrateOf(VillageId) == true)
                    {
                        (player as IServerPlayer)?.SendMessage(GlobalConstants.GeneralChatGroup,
                            "This storehouse is sealed until its village's records are settled.",
                            EnumChatType.Notification);
                        return;
                    }
                }

                // A copy of a living village's crate is not a second door into its stores.
                // Without this a copied crate was a full window onto the ledger anywhere in
                // the world, and breaking it put the village's storehouse record on the copy.
                if (Registry?.IsCopyOfLiveStorehouse(this) == true)
                {
                    string owner = Village?.Name ?? "another village";
                    Unbind();
                    (player as IServerPlayer)?.SendMessage(GlobalConstants.GeneralChatGroup,
                        "This crate is a copy of " + owner + "'s storehouse, which stands elsewhere. It has been emptied and is now an ordinary crate.",
                        EnumChatType.Notification);
                    Api.Logger.Warning("[F&F] Unlinked a copy of {0}'s storehouse at {1}.", owner, Pos);
                    return;
                }

                // Not the crate on record, but the one on record cannot be seen from here
                // to prove it. Kept shut and left linked: if it is a copy it opens nothing,
                // and if the record is the thing that is wrong, nothing has been lost.
                if (Registry?.IsUnrecordedStorehouse(this) == true)
                {
                    ShowNothing();
                    (player as IServerPlayer)?.SendMessage(GlobalConstants.GeneralChatGroup,
                        "This is not " + (Village?.Name ?? "its village") + "'s storehouse on record. It stays shut.",
                        EnumChatType.Notification);
                    return;
                }
                RebuildFromLedger();
            }

            base.OnReceivedClientPacket(player, packetid, data);
        }

        private string DialogTitle()
        {
            Village v = Village;
            return v == null ? "Storehouse" : v.Name + " storehouse";
        }

        // --- persistence and info ---------------------------------------------------

        /// <summary>
        /// Turns this into a ruin: the ledger link is cut, and what the village had left
        /// is written into the box as real items for whoever finds it.
        ///
        /// Only a fraction survives, because a settlement does not fail with its granary
        /// full. What is standing in the crate is the remainder nobody managed to carry
        /// away, which is the right amount of reward for walking into somewhere that died.
        /// </summary>
        /// <param name="villageName">Whose stores these were, for the hover text.</param>
        /// <param name="tier">The village's tier, which decides what shape the goods take.</param>
        /// <param name="wanted">Value per pool the ruin should hold, indexed by pool.</param>
        /// <returns>
        /// Value per pool that actually went in. Less than asked whenever a pool is worth
        /// more than a row of full stacks, or has no shape this tier can make, and the
        /// report has to say this figure rather than the one it asked for.
        /// </returns>
        public float[] AbandonWith(string villageName, int tier, float[] wanted)
        {
            var placed = new float[VillageResources.Count];
            if (Api?.Side != EnumAppSide.Server) return placed;

            var table = Api.ModLoader.GetModSystem<ResourceTable>();

            rebuilding = true;
            try
            {
                for (int i = 0; i < Inventory.Count; i++) Inventory[i].Itemstack = null;

                foreach (EnumVillageResource pool in VillageResources.All)
                {
                    float left = wanted != null && (int)pool < wanted.Length ? wanted[(int)pool] : 0;
                    if (left <= 0) continue;

                    ItemStack sample = SampleStack(pool, tier);
                    if (sample == null) continue;

                    float perItem = Math.Max(0.01f, table?.WithdrawPrice(sample, pool) ?? 1f);
                    int count = (int)Math.Floor(left / perItem);
                    int maxStack = Math.Max(1, sample.Collectible.MaxStackSize);

                    int first = StorehouseInventory.FirstSlotOf(pool);
                    int put = 0;
                    for (int c = 0; c < StorehouseInventory.Columns && count > 0; c++)
                    {
                        int take = Math.Min(count, maxStack);
                        ItemStack stack = sample.Clone();
                        stack.StackSize = take;
                        Inventory[first + c].Itemstack = stack;
                        count -= take;
                        put += take;
                    }

                    placed[(int)pool] = put * perItem;
                }

                RuinedName = villageName ?? "";
            }
            finally
            {
                rebuilding = false;
            }

            Abandoned = true;
            VillageId = 0;
            MarkDirty(true);
            return placed;
        }

        /// <summary>Empties the shelves and forgets what they showed, without touching the ledger.</summary>
        private void ShowNothing()
        {
            rebuilding = true;
            try
            {
                inventory.Clear();
            }
            finally
            {
                rebuilding = false;
            }
            foreach (var row in shelved) row.Clear();
            shelfPrice.Clear();
            returnable.Clear();
            for (int i = 0; i < displayTotals.Length; i++) displayTotals[i] = "";
            Array.Clear(shownValue);
            MarkDirty(true);
        }

        /// <summary>
        /// Cuts this crate loose from a village it only claims to belong to: a copy made
        /// with WorldEdit carries the village id along with the block.
        ///
        /// Its shelves are a copy of the ledger, not goods, so they are emptied rather than
        /// left behind as loot, and it becomes an ordinary empty crate. Nothing is taken
        /// from the ledger: the slot changes happen with the crate already unlinked, and the
        /// rebuilding flag keeps OnSlotModified out of it either way.
        /// </summary>
        public void Unbind()
        {
            VillageId = 0;
            VillageName = "";
            ShowNothing();
        }

        /// <summary>
        /// Cuts the link to a village that no longer exists and keeps only the share a ruin
        /// keeps of what was on the shelves. For a crate found pointing at a dead village
        /// with no instructions about what it should become.
        ///
        /// Not the whole of it. The shelves were a copy of the ledger, up to a row of full
        /// stacks per pool, and handing all of that over is the free stores A4 was about,
        /// with the deletion swapped for a spill. Every stack is cut to the fraction,
        /// rounded down, which never gives more than an abandonment would have.
        /// </summary>
        public void BecomeRuinAsItStands(float survivingFraction)
        {
            if (Api?.Side != EnumAppSide.Server) return;

            float keep = GameMath.Clamp(survivingFraction, 0f, 1f);

            rebuilding = true;
            try
            {
                for (int i = 0; i < Inventory.Count; i++)
                {
                    ItemStack stack = Inventory[i].Itemstack;
                    if (stack == null) continue;

                    int left = (int)Math.Floor(stack.StackSize * keep);
                    if (left <= 0) Inventory[i].Itemstack = null;
                    else stack.StackSize = left;
                    Inventory[i].MarkDirty();
                }
            }
            finally
            {
                rebuilding = false;
            }

            RuinedName = string.IsNullOrEmpty(VillageName) ? "" : VillageName;
            Abandoned = true;
            VillageId = 0;
            MarkDirty(true);
        }

        public override void ToTreeAttributes(ITreeAttribute tree)
        {
            base.ToTreeAttributes(tree);
            tree.SetLong("ffVillage", VillageId);
            tree.SetBool("ffAbandoned", Abandoned);
            for (int i = 0; i < VillageResources.Count; i++)
            {
                tree.SetString("ffTotal" + i, displayTotals[i] ?? "");
            }
            tree.SetString("ffRuinedName", RuinedName ?? "");
            tree.SetString("ffVillageName", VillageName ?? "");
            if (Api?.Side == EnumAppSide.Server) openTo = ComputeOpenTo();
            tree.SetString("ffOpenTo", openTo ?? "");
        }

        public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldForResolve)
        {
            base.FromTreeAttributes(tree, worldForResolve);
            VillageId = tree.GetLong("ffVillage", 0);
            Abandoned = tree.GetBool("ffAbandoned", false);
            for (int i = 0; i < VillageResources.Count; i++)
            {
                displayTotals[i] = tree.GetString("ffTotal" + i, "");
            }
            RuinedName = tree.GetString("ffRuinedName", "");
            VillageName = tree.GetString("ffVillageName", "");
            openTo = tree.GetString("ffOpenTo", "");
        }

        /// <summary>
        /// The hover text, built from figures that travel with the block entity rather
        /// than from the registry, because the registry is server side and the player
        /// looking at the crate is not.
        /// </summary>
        public override void GetBlockInfo(IPlayer forPlayer, System.Text.StringBuilder sb)
        {
            if (Abandoned)
            {
                sb.AppendLine(string.IsNullOrEmpty(RuinedName)
                    ? "An abandoned storehouse."
                    : "What is left of " + RuinedName + "'s storehouse.");
                return;
            }

            sb.AppendLine(string.IsNullOrEmpty(VillageName) ? "Storehouse" : VillageName + " storehouse");

            bool anything = false;
            foreach (EnumVillageResource pool in VillageResources.All)
            {
                string total = displayTotals[(int)pool];
                if (string.IsNullOrEmpty(total)) continue;
                sb.AppendLine("  " + pool.ToString().ToLowerInvariant().PadRight(7) + total);
                anything = true;
            }

            if (!anything) sb.AppendLine("  empty");
        }

        /// <summary>
        /// Breaking the crate must not delete the village's stores. The ledger keeps
        /// them and a new storehouse shows the same contents, so there is nothing here
        /// to spill on the ground.
        /// </summary>
        public override void OnBlockBroken(IPlayer byPlayer = null)
        {
            // A ruin is an ordinary box: whatever is inside spills like anything else.
            if (Abandoned)
            {
                base.OnBlockBroken(byPlayer);
                return;
            }

            // Client side has no registry to ask. The client does not drop anything either,
            // so all it has to do is not spill a copy of a ledger it was shown.
            if (Api?.Side != EnumAppSide.Server)
            {
                if (VillageId != 0) Inventory?.Clear();
                return;
            }

            var registry = Api.ModLoader.GetModSystem<VillageRegistry>();
            Village alive = VillageId != 0 ? registry?.Get(VillageId) : null;

            if (alive != null)
            {
                // The shelves are a copy of the ledger, so they must not spill.
                Inventory?.Clear();

                // Not the crate on record: a copy, or one left behind by a record that moved.
                // Putting it back would repoint the village's storehouse here, so it is let
                // go. The break refusal lets these through on purpose.
                if (registry.IsUnrecordedStorehouse(this)) return;

                // Second line of defence. The break should already have been refused
                // before the engine got this far, so reaching here means something let it
                // through. Put the crate back whole rather than leaving one standing with
                // nothing behind it, which is the state that made it impossible to open.
                BlockPos where = Pos.Copy();
                Api.Event.EnqueueMainThreadTask(() =>
                {
                    registry.RestoreStorehouse(alive, where);
                    Api.Logger.Warning(
                        "[F&F] A break got past the refusal on {0}'s storehouse at {1}. Put it back.",
                        alive.Name, where);
                }, "ffrestorestorehouse");
                return;
            }

            // A dead village's crate still waiting to be settled holds a copy of a ledger
            // that no longer exists. Spilling it would be goods from nowhere.
            if (VillageId != 0 && registry != null && registry.MustHoldCrateOf(VillageId))
            {
                Inventory?.Clear();
                return;
            }

            // A dead village's crate not yet settled holds a whole ledger copy. Settle it
            // first, so what spills is a ruin's share (or nothing, for a copy) rather than
            // everything the village had on its shelves.
            if (VillageId != 0 && registry != null)
            {
                registry.SettleOrphan(this);
            }

            // Nobody's crate: a leftover whose village is gone with no instructions, or
            // one somebody placed by hand. What is in it is real, so it spills like any
            // other box. This used to clear the inventory first and ask questions after,
            // which deleted whatever a player had put in an orphaned crate.
            base.OnBlockBroken(byPlayer);
        }
    }
}

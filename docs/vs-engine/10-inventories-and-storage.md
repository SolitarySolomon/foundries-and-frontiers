# 10. Inventories, slots, containers and storage

How Vintage Story 1.22.7 inventories hold, move, save and sync item stacks, how block-entity
containers and ground storage behave, what happens on break and explosion, and how the F&F
storehouse sits on top of all of it. Read from `decomp/VintagestoryAPI`, `decomp/VSEssentials`,
`decomp/VSSurvivalMod` and `decomp/VintagestoryLib`. F&F code involved:
`src/Village/StorehouseInventory.cs`, `src/Village/BlockEntityStorehouse.cs`,
`src/Village/BlockStorehouse.cs`, `src/Village/VillageRegistry.cs`, `src/Entity/FFVillager.cs`.

---

## 1. `ItemSlot` semantics (VintagestoryAPI)

| Member | What the body does |
|---|---|
| `Itemstack { get; set; }` | bare field assignment. **No event, no dirty flag.** |
| `int MaxSlotStackSize` | default 999999; the effective cap is `min(this, stack.Collectible.MaxStackSize)` |
| `TakeOut(int quantity)` | partial take: splits off a new stack, reduces this one; **does not fire `OnItemSlotModified`**. Taking all of it calls `TakeOutWhole`. |
| `TakeOutWhole()` | clones the stack, **sets the original's `StackSize = 0`**, nulls the slot, fires `OnItemSlotModified`. Code still holding the old stack reference sees size 0. |
| `TryPutInto(IWorldAccessor, ItemSlot sink, int quantity = 1)` | builds an `ItemStackMoveOperation` and calls the ref version |
| `TryPutInto(ItemSlot sink, ref ItemStackMoveOperation op)` | checks `sink.CanTakeFrom(this)` and `CanHold`, merges or moves; fires **sink then source** `OnItemSlotModified` |
| `CanHold(ItemSlot source)`, `CanTakeFrom(ItemSlot source, EnumMergePriority)` | virtual; the hook F&F uses to filter |
| `MarkDirty()` | `inventory?.DidModifyItemSlot(this)`, then, if `inventory.Api` is set, `UpdateAndGetTransitionStates` on the stack. **On a slot with no inventory (a `DummySlot` constructed without one) it does nothing.** |
| `OnItemSlotModified(ItemStack sinkStack)` | `inventory?.DidModifyItemSlot(this, sinkStack)` |

`CollectibleObject.MaxStackSize` defaults to 64. JSON values: grain 64, firewood 32, stones 64
(their `maxstacksize`).

### What this means for F&F

- Any F&F code that writes `slot.Itemstack = ...` must follow it with `slot.MarkDirty()` or
  nothing syncs and nothing listens. `AiTaskVillagerHerder.FillTrough` does this right.
  `BlockEntityStorehouse.RebuildFromLedger` (`BlockEntityStorehouse.cs:112-185`) writes
  `inventory[i].Itemstack` directly and ends with `MarkDirty(true)` on the block entity, which
  resends the whole tree. That works because the tree includes the inventory, but slot-modified
  listeners do not run, which is what the rebuild wants.
- `FFVillager`'s hands are `new DummySlot()` (`FFVillager.cs:627-628`) with no inventory, so
  `MarkDirty` on them is a no-op and nothing is persisted through them.

---

## 2. `InventoryBase` and `InventoryGeneric`

`InventoryBase.DidModifyItemSlot(slot, extractedStack = null)`:
`MarkSlotDirty(slotId)`, `OnItemSlotModified(slot)`, raise `SlotModified(slotId)`, then
`slot.Itemstack?.Collectible.OnModifiedInInventorySlot(world, slot, extractedStack)`.

Other members, read from the bodies:

- `Clear()`: nulls every slot's stack. **No dirty flag, no event.**
- `DropAll(Vec3d pos, int maxStackSize = 0)`: for each non-empty slot, `SpawnItemEntity` at
  `pos`, null the slot, mark it dirty.
- `Open(IPlayer)` / `Close(IPlayer)`: add or remove the player's uid in `openedByPlayerGUIds`
  and fire `OnInventoryOpened` / `OnInventoryClosed`.
- `PutLocked` / `TakeLocked`: refuse puts or takes for players.
- `GetTransitionSpeedMul`: see 09-cooking, section 4.

`InventoryGeneric(int quantitySlots, string className, string instanceId, ICoreAPI api, NewSlotDelegate onNewSlot = null)`.
`ToTreeAttributes` writes `qslots` (slot count) and a `slots` tree keyed by slot index.
`FromTreeAttributes` **reuses the existing slot objects** when the count matches, so custom slot
subclasses survive a load.

### Sync

`ServerSystemInventory.SendDirtySlots` runs on a 30 ms tick and sends the dirty slots of every
inventory a player has open to the players that have it open. Inventories nobody has open are
synced through their owner (block entity tree or entity watched attributes).

---

## 3. Block-entity containers

### `BlockEntityContainer` (VSEssentials)

- `Initialize(api)`: `Inventory.LateInitialize(InventoryClassName + "-" + Pos, api)`, then
  `RegisterGameTickListener(OnTick, 10000)`. `OnTick` runs `InWorldContainer` transition updates
  on every slot, so **food in any block-entity container spoils on a 10 s cadence**, using the
  room-aware perish rate.
- `ToTreeAttributes` / `FromTreeAttributes`: the inventory lives under the tree key
  `"inventory"`.
- `OnBlockBroken(IPlayer byPlayer = null)`: writes an audit line, then
  `Inventory.DropAll(Pos.ToVec3d().Add(0.5, 0.5, 0.5))`.

### `BlockEntityOpenableContainer`

GUI open: the client calls `Inventory.Open(player)` and sends BE packet **1000**. The server
handler checks claim access and calls `player.InventoryManager.OpenInventory(Inventory)`.
Packet **1001** closes. Packet ids below 1000 are inventory slot operations routed to the
inventory. `Dispose` clears `openedByPlayerGUIds`.

### `BlockEntityGenericTypedContainer`

Reads `quantitySlots` (default 16), `inventoryClassName`, `dialogTitleLangCode`, and
`spoilSpeedMulByFoodCat` (copied into `PerishableFactorByFoodCategory`) from the block's
attributes for its `type`.

Measured: chest `normal-generic` 16 slots; storage vessel 12 slots, vegetable 0.75, grain 0.5.
Crates are a separate `BlockCrate` / `BlockEntityCrate`.

### Ground storage (`BlockEntityGroundStorage`)

Slot count by `EnumGroundStorageLayout`: `SingleCenter` 1, `Halves` 2, `Quadrants` 4,
`Messy12` 12, `Stacking` = the item's `StackingCapacity`. Its `OnBlockBroken` override does not
call `DropAll`.

---

## 4. `EntityItem` (dropped items)

- `game/entities/item.json` gives it the `despawn` behaviour with `minSeconds: 600` and **no**
  player-distance or light condition, so a dropped stack lives 600 s of loaded time.
- `CanCollect` applies a 1000 ms pickup delay only when `ByPlayerUid` is set.
- `World.SpawnItemEntity(ItemStack, Vec3d, Vec3d velocity = null)` **does not clone** the stack
  and returns null for a null stack or `StackSize <= 0`. Reusing the passed stack afterwards
  mutates the dropped item.

---

## 5. Entity inventories

- `EntityAgent.LeftHandItemSlot` / `RightHandItemSlot` are virtual auto-properties, null by
  default. `EntityPlayer` maps them to the hotbar; `EntityDressedHumanoid` maps them to its
  behaviour inventory.
- `EntityBehaviorVillagerInv` (vanilla villagers) has 6 slots.
- `EntityBehaviorContainer` persists its inventory into
  `WatchedAttributes[InventoryClassName]`, through `InWorldContainer`, so it saves with the
  entity and syncs to clients that track it.

### What this means for F&F

`FFVillager.TryCarry` (`FFVillager.cs:440-468`) carries one stack type in a `DummySlot`, up to
`VillagerCarry.CarryCapacity`. It is not an inventory: it is not saved by the engine, not
synced by slot, and not dropped on death by the engine. Whatever the villager holds is lost if
F&F does not save or drop it itself.

---

## 6. Breaking and explosions

Normal break: `Block.OnBlockBroken` calls the block entity's `OnBlockBroken(byPlayer)` and then
spawns `GetDrops`.

Explosion: `ServerMain.CreateExplosion` collects blocks and calls `Block.OnBlockExploded` for
each. The default body sets the block to air through a `BulkBlockAccessor` and calls the block
entity's `OnBlockBroken()`, and may spawn the block's drops. The bulk accessor's `Commit()`
happens inside `CreateExplosion` (around line 3232 of `ServerMain`), **before** main-thread
tasks queued during that call run.

---

## 7. The F&F storehouse on top of this

### Shape

- `StorehouseInventory` (`src/Village/StorehouseInventory.cs`): `Columns = 8`,
  `SlotCount = 7 * 8` = 56 slots. Slots are `ItemSlotPool : ItemSlotSurvival`, which override
  `CanHold` / `CanTakeFrom` to accept only stacks where `ResourceTable.Classify == Pool`.
- `BlockEntityStorehouse : BlockEntityOpenableContainer` (`BlockEntityStorehouse.cs`, 521
  lines). `Initialize` (`:83-100`): adopt the village, `base.Initialize` (so the 10 s transition
  tick is registered), `LateInitialize`, `SlotModified += OnSlotModified`, and on the server
  `RebuildFromLedger`.

### The ledger is the truth, the slots are a view

`RebuildFromLedger` (`:112-185`) writes one slot per unlocked form, sized
`min(ledger amount, MaxStackSize)`, directly into `inventory[i].Itemstack`, then
`MarkDirty(true)`. `OnSlotModified` (`:223-291`) compares the slot to `shownValue`, writes
`shownValue` first, returns early if the change is under 0.001 (`:248`), then calls
`Deposit` or `Withdraw` / `WithdrawUpTo` on the ledger, then rebuilds. Packet 1000 (open)
also triggers a rebuild. `AbandonWith` (`:370-416`) fills up to 8 slots of the primary sample.

### Engine consequences

1. **The shelves spoil.** Because the storehouse is a `BlockEntityContainer`, the 10 s
   `OnTick` advances perish states on the shown stacks. When a shown food stack crosses
   `FreshHours + TransitionHours`, `OnTransitionNow` swaps it for rot and calls `MarkDirty`,
   which fires `SlotModified`, which `OnSlotModified` reads as a withdrawal from the ledger.
   This only happens if no rebuild replaces the stack for longer than the item's shelf life;
   every rebuild hands out a new, fresh stack.
2. **Freshness laundering.** The reverse: a player can deposit nearly rotten food and later
   withdraw a fresh stack, because the ledger keeps amounts, not transition states.
3. **Break.** `OnBlockBroken` (`:478-519`) calls `Inventory?.Clear()` (no events, no drops,
   so no double credit) and, while the village is alive, queues `RestoreStorehouse`
   (`VillageRegistry.cs:1260`), which sets the block back and rebuilds. `BlockStorehouse`
   has no `GetDrops` override, so the default block drop still happens on a normal break.
4. **Explosion.** Same `OnBlockBroken` path. The explosion's bulk commit happens first and the
   queued `RestoreStorehouse` runs afterwards on the main thread, so **the restore wins** and
   the storehouse comes back. The explosion may still spawn the storehouse block item through
   the default drop, giving a free block.
5. **Pool filters by code.** `planks-*` blocks are not accepted by the Wood pool's fragments,
   so the slots refuse them.

---

## Ledger cross-check

- **A4 (orphaned storehouse).** Confirmed from the engine side. `RebuildFromLedger`
  (`BlockEntityStorehouse.cs:112-115`) and `OnSlotModified` (`:226-229`) both return when
  `Village` is null, so a reloaded orphan crate is a plain 56-slot container holding whatever
  `FromTreeAttributes` loaded. `OnBlockBroken` calls `Inventory?.Clear()`, and
  `InventoryBase.Clear` nulls the slots with no drop, no event and no dirty flag, so the
  contents are destroyed, as the ledger says. Added: the orphan's food keeps spoiling on the
  10 s `BlockEntityContainer` tick, and since `OnSlotModified` bails, the rot is not recorded
  either.
- **A9 (abandon report).** Confirmed. `AbandonWith` (`:386-404`) fills at most
  `StorehouseInventory.Columns` (8) slots of `min(wanted, MaxStackSize)`. With stone at its
  JSON `maxstacksize` of 64 that is 512 items, matching the ledger's number.
- **A10 first bullet (epsilon).** Confirmed: `shownValue` is written before the 0.001 return
  at `:248`. Settled where a fractional count comes from in vanilla: `quantityServings` is a
  float, and a crock filled from a barrel stores `stack / (itemsPerLitre * 4)` servings (see
  09-cooking), so sub-unit food values are reachable without mods.
- **A10 to A14, `rules` null and `buildcosts.json` bullets.** Mod JSON and mod code only;
  nothing in the engine bears on them.
- **Explosion bullet (unsettled in the ledger).** Settled from code: `Block.OnBlockExploded`
  does not raise `api.Event.BreakBlock`, as the ledger says, and the
  `BulkBlockAccessor.Commit()` happens inside `ServerMain.CreateExplosion` before queued
  main-thread tasks run, so the enqueued `RestoreStorehouse` runs last and **the restore
  wins**. New: the default `OnBlockExploded` may also spawn the block's drops, and
  `BlockStorehouse` has no `GetDrops` override, so an explosion can hand out a free
  storehouse block item.
- **`log-` / `plank-` bullet.** Confirmed: the placed block is `planks-{wood}-{orientation}`,
  which contains neither fragment. For the storehouse this also means `ItemSlotPool.CanHold`
  refuses placed plank blocks (Classify finds no pool), while plank items are accepted.

### Engine facts not in the ledger or CLAUDE.md

- `ItemSlot.TakeOut` (partial) fires no slot-modified event; `TakeOutWhole` does and zeroes the
  original stack.
- Every `BlockEntityContainer` spoils its contents on a 10 s tick, the storehouse included.
- `SpawnItemEntity` does not clone its stack.
- Dropped items despawn after 600 s regardless of players nearby.

### CLAUDE.md engine notes

The note that villager hand slots are `DummySlot`s with no inventory matches
`EntityAgent` (virtual, null by default). Nothing else in the notes covers inventories, and
nothing is contradicted.

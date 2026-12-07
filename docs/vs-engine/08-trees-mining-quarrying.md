# 08. Trees, mining and quarrying

How Vintage Story 1.22.7 fells trees, grows them back, and gates and pays out rock and ore,
read from the decompiled assemblies and the survival asset JSON. Numbers name their source.
Read `02-blocks-and-block-entities.md` first for the general break path (`BreakBlock`,
`GetDrops`, drop multipliers, the tool gate); this file only adds what is specific to trees,
rock and ore.

The headline facts:

- `ItemAxe.OnBlockBrokenWith` fells the tree for any entity, damages the axe once per Wood
  block, never checks the tool tier, and ignores the drop multiplier it is given for logs.
- Every log block needs tool tier 1, and vanilla also needs a `wood` mining speed. A villager
  with no axe cannot take a log at all, not even one.
- Rock is tier 2 for every rock type, and there is no stone pickaxe, so the first pickaxe that
  can cut rock is copper.
- Leaves drop tree seeds, not saplings. A sapling needs 10 to 18 days by default and at least
  5 degrees to grow, and the tree it grows comes out 0.6 to 1.1 of full size.

---

## 1. Tree blocks

### Logs (`blocktypes/wood/woodtyped/log.json`)

- Code `log`, class `BlockLog` (only overrides `OnPickBlock`), groups `type` (`grown`,
  `placed`), `wood` (from `block/wood` plus `aged`), `rotation` (`ud`, `ns`, `we`).
- `blockmaterial: "Wood"`, `requiredMiningTier: 1`, `resistance: 4.5`, `replaceable: 500`.
- Drops `log-placed-{wood}-ud`, `quantity: { avg: 1 }`. A grown log drops a placed log.
- `treeFellingGroupCodeByType: { "log-grown-*": "{wood}" }`. Placed logs have no felling
  group, so the axe never spreads into them.
- `treeFellingGroupSpreadIndexByType`: birch, oak, maple, acacia, walnut 4; pine, kapok,
  baldcypress, larch, redwood, aged 3; ebony 6; purpleheart 5; any other grown log 4.
- Grown logs carry the behaviour `PushEventOnBlockBroken` with `eventName: "testForDecay"`,
  which is what starts leaf decay (section 4).

Other felling-group blocks: `log-section.json` (code `logsection`, redwood 2x2 trunks,
`treeFellingGroupCodeByType: { "*-grown-*": "{wood}" }`, spread index 4, tier 1, drops
`logsection-placed-{wood}-ne-ud`), `log-withresin.json` (code `log`, types `resin` and
`resinharvested`, pine and acacia, spread index 3, drops `log-placed-{wood}-ud`),
`log-narrow.json`, bamboo, ferntree, fruit tree branches and foliage, and the wild beehive in a
log. All `log*` woodtyped variants (carved, debarked, quad, narrow, section, withresin) are
`requiredMiningTier: 1`.

### Leaves (`blocktypes/plant/leaves/normal.json`, `branchy.json`)

- Codes `leaves` and `leavesbranchy`, class `BlockLeaves`, `blockmaterial: "Leaves"` for both.
- Type states `grown`, `grown1` to `grown7`, `placed`. Felling group codes are the leaf group
  digit prefixed to the wood: `"*-grown-*": "0{wood}"`, `"*-grown1-*": "1{wood}"` and so on.
  Placed leaves have none.
- `treeFellingGroupSpreadIndex`: 0 for normal leaves, 1 for branchy.
- `canDecayByType: { "*-grown*-*": true }`.
- Normal leaves drop `treeseed-{wood}` at `avg` 0.05 (pine, acacia), 0.01 (larch,
  crimsonkingmaple), 0.002 (redwood), 0.004 (ebony, purpleheart), 0.02 (all others), plus
  `stick` at 0.02.
- Branchy leaves drop `treeseed-{wood}` at 0.12 (pine, acacia), 0.025 (larch), 0.0325
  (crimsonkingmaple), 0.004 (redwood), 0.01 (ebony, purpleheart), 0.05 (others), plus `stick`
  at 1.

There is no sapling in any leaf drop table. Saplings come from planting a tree seed, from
bamboo (`plant/bamboo.json` drops `sapling-{color}bamboo-free` at 0.08 from non-segment1
parts), or from the creative inventory.

---

## 2. `ItemAxe.FindTree` in full

`ItemAxe.FindTree(world, startPos, out resistance, out woodTier)` (VSSurvivalMod):

1. Read the start block's `treeFellingGroupCode` (`text`) and `treeFellingGroupSpreadIndex`
   (`num`). If `treeFellingCanChop` is false, return empty.
2. If the start block implements `ICustomTreeFellingBehavior`, ask it; `NoChop` returns empty.
3. **If `num < 2` or `text == null`, return empty.** So the start must be a trunk-class block
   (spread index 2 or more). Leaves, placed logs and plain blocks never start a fell.
4. Breadth-first from the start, queue entries carry `(x, y, z, W)` where `W` is the spread
   index of that block. Each dequeued block is pushed onto the result stack and adds `W + 1` to
   `resistance`. `woodTier` is the `W` of the first block (the start's spread index).
   **Stop after 2500 blocks** (`if (stack.Count > 2500) break`).
5. `onTreeBlock` visits all 26 neighbours (`Vec3i.DirectAndIndirectNeighbours`) and skips a
   neighbour if `horizontalDistanceFromStart - 1 >= k * (neighbourY - startY)` with `k = 2`
   (or `k = 0.5` for `ChopSpreadVertical`), or if already visited. That is the cone: at the
   start's own height only the start column passes, and anything below the start is always
   skipped. Horizontal reach is under `2 * dy + 1` blocks at `dy` above the start.
6. A neighbour with the **same** felling group code joins the trunk queue. A neighbour with a
   **different** code is accepted into a separate leaf queue only if it is `Leaves` material,
   its code is exactly one character longer, and ends with the trunk code (so `"3oak"` for
   `"oak"`). The leading digit is counted in `adjacentLeaves[digit - 1]`.
7. Either way the neighbour is enqueued only if the current block's `W >= neighbour's spread
   index`, so spread only flows from higher index to lower or equal. Leaves (0 or 1) can never
   lead back into trunks (3 or more).
8. When the trunk queue is empty, the leaf group digit seen most often wins, and the code
   becomes `digit + text` (for example `"2oak"`). The leaf queue is then flood-filled with that
   single code, still inside the cone, still capped at 2500 total.

So one tree is: the trunk blocks of one species connected to the start and inside the upward
cone, plus the one leaf group most adjacent to them. A second same-species tree whose trunk
touches the cone is part of the same "tree".

### `ItemAxe.OnBlockBreaking` (player only)

Recomputes `FindTree` when the target changes or every 30 counter steps. If the axe's tier is
below `woodTier - 3` it returns `remainingResistance` (no progress). Otherwise it divides `dt`
by `max(1, sqrt(resistance / 1.45))`, so bigger trees take longer to chop. With stone axes at
tier 1, this blocks ebony (6) and purpleheart (5) for stone axes and nothing else. This method
is never called on the villager path.

---

## 3. `ItemAxe.OnBlockBrokenWith` in full

```
player = byEntity is EntityPlayer ? world.PlayerByUid(...) : null;
stack  = FindTree(world, blockSel.Position, ...);
if (stack.Count == 0) return base.OnBlockBrokenWith(...);   // ordinary single-block break
damages = GetDamagedBy(slot) contains BlockBreaking;
leafMul = 1f; branchyMul = 0.8f; count = 0; axeAlive = true;
while (stack.Count > 0) {
    pos = stack.Pop(); block = GetBlock(pos);
    isWood = block.BlockMaterial == Wood;
    if (isWood && !axeAlive) continue;
    count++;
    isBranchy = block.Code.Path.Contains("branchy");
    isLeaves  = block.BlockMaterial == Leaves;
    BlockAccessor.BreakBlock(pos, player, isLeaves ? leafMul : (isBranchy ? branchyMul : 1f));
    if (damages && isWood) { DamageItem(world, byEntity, slot); if (slot.Itemstack == null) axeAlive = false; }
    if (isLeaves && leafMul > 0.03f)     leafMul    *= 0.85f;
    if (isBranchy && branchyMul > 0.015f) branchyMul *= 0.7f;
}
if (count > 35 && axeAlive) play "sounds/effect/treefell";
return true;
```

What follows from the body:

- **Non-player entities work.** `player` is null, every `BreakBlock` gets a null player, and
  `SpawnDropsAndRemoveBlock` spawns drops when `byPlayer == null`. `DamageItem` with a non-player
  `byEntity` works; `DestroyItem` skips the player-only refill.
- **No tier check.** Nothing in this method or in `FindTree` compares the axe's tier with
  anything. A stone axe fells ebony here.
- **The incoming `dropQuantityMultiplier` is ignored** for everything except the empty-stack
  fallback. Logs always break at 1, so a `BreakBlock` event handler that changed the multiplier
  has no effect on a felled tree.
- **Durability: 1 per Wood-material block broken**, nothing for leaves. Durability per tree
  therefore equals the number of log blocks in it. Not measured for any species here.
- **Leaves are popped first.** The leaf queue was pushed last, so it comes off the stack
  first; trunk blocks come off in reverse breadth-first order, farthest first, and the start
  block last.
- **If the axe breaks mid-fell**, the remaining Wood blocks are skipped but leaves are still
  broken. Because the start block is the last popped, the stump and the lowest logs are left
  standing.
- **Leaf drops decay.** `leafMul` starts at 1 and is multiplied by 0.85 after each leaf until
  it is 0.03 or less, so the first leaf drops at full rate and later ones barely drop.
  Vanilla `leavesbranchy` is Leaves material, so it takes the `leafMul` branch; the 0.8/0.7
  `branchyMul` branch only applies to a non-Leaves block with `branchy` in its code, and no
  vanilla felling-group block found matches.
- Items spawn at each block's centre with a velocity of at most 0.05 per axis
  (`EntityItem.FromItemstack`), so timber lands roughly in the column it came from.

### What this means for F&F

- `AiTaskVillagerLumberjack.cs:143-150` calls `FindTree` before swinging and refuses trees
  that leave the plot. That is exact: the swing calls the same method on the same world.
- `AiTaskVillagerLumberjack.cs:192`, the "no axe, one log at a time, exactly as it would be
  for a player" fallback, is wrong about the engine twice. A player with no tool cannot break a
  log at all (tier 1 and no mining speed). And in F&F `BreakAndCarry` refuses it at
  `ToolIsGoodEnough` (`AiTaskVillagerWork.cs:995`) unless the villager holds some tier 1+ tool,
  in which case it takes the log with a pickaxe or saw, which vanilla would not allow without a
  `wood` mining speed. In practice the fallback returns 0 for an empty hand and the base task
  strikes the tree. The class comment at `:21-24` repeats the wrong claim.
- `IsLog` (`AiTaskVillagerLumberjack.cs:390-396`) accepts any path starting `logsection`,
  which includes `logsection-placed-*`, a player-placed redwood section. On that block
  `FindTree` returns empty (placed sections have no felling group), so
  `AllInsidePlot` is skipped (`tree.Count > 0` is false), `OnBlockBrokenWith` falls through to
  `CollectibleObject.OnBlockBrokenWith`, the block is broken with full drops, and the task logs
  "Felled a tree". A woodlot dismantles player-placed log sections one block per swing. Test
  `logsection-grown` instead.
- The axe breaking mid-fell leaves the stump, so `IsLog(GetBlock(pos))` at `:174` is still
  true and the task returns false: correct reporting, but the timber already on the ground is
  never gathered because `gathering` is not set on that path.
- `ItemAxe` damages the slot it is given and may set `slot.Itemstack = null`;
  `Villager.RefreshHands()` at `:170` is needed and present.
- Felled timber outside the plot is now impossible (refused up front), and `Gather`
  (`:258-260`) filters by plot, spawn time and `ByPlayerUid`. `EntityItem.ByPlayerUid` is only
  set for player-thrown items, so tree drops pass.

---

## 4. Leaf decay

`LeafBlockDecay` (VSEssentials, server only) listens for the `testForDecay` event that grown
logs and grown leaves push when broken. It queues the six neighbours; a separate thread
(`leafDecayCheckTickInterval = 10` ms, 100 checks per pass) runs `shouldDecay`: a flood fill
over 26 neighbours from a decayable leaf, failing (no decay) if it meets any block with
`preventsDecay` (grown logs set it; gravel sets it), if it visits more than 600 positions, or if
a non-air block lies more than 4 blocks away on any axis. Decay itself runs on the main thread
every `leafRemovalInterval = 1000` ms, one block per tick, and is `SetBlock(0, pos)`: **no
drops**.

### What this means for F&F

A tree taken apart log by log through `BreakAndCarry` (or by a player without felling) leaves
its canopy to decay at one leaf per second across the whole server, dropping nothing. Only the
axe path breaks leaves with drops.

---

## 5. Saplings and tree growth

### `BlockEntitySapling` (VSSurvivalMod)

- `Initialize`: server side registers `CheckGrow` every 2000 ms.
- `OnBlockPlaced(byItemStack)`: stage is `Seed` if the stack is an `ItemTreeSeed`, otherwise
  `Sapling` (including a null stack, which is what `SetBlock` gives). Then
  `totalHoursTillGrowth = now + days * 24 * GrowthRateMod`.
- `days` is drawn from block attribute `growthDays` for the seed stage (code default
  `UNIFORM 1.5 +/- 0.5`) or `matureDays` for the sapling stage (code default `UNIFORM 7 +/- 2`).
- `GrowthRateMod` is world config `saplingGrowthRate` (default 1; options 0.25 to 16). It
  multiplies the days, so a bigger number is slower.
- The `24` is a literal, not `Calendar.HoursPerDay`.
- `CheckGrow`: does nothing until `TotalHours >= totalHoursTillGrowth` **and**
  `GetClimateAt(Pos, ForSuppliedDate_TemperatureOnly, TotalDays).Temperature >= 5`. A seed then
  becomes a sapling with a fresh timer. A sapling then requires the chunks 32 blocks away in all
  four horizontal directions to be loaded, reads `attributes.treeGen`, sets itself to air and
  calls `TreeGenerators[treeGen].GrowTree(BulkBlockAccessor, Pos.DownCopy(), params)` with
  `size = 0.6 + rand * 0.5`, `skipForestFloor = true`, and vines, moss and other blocks at 0.
  Missing `treeGen` or an unknown generator unregisters the tick for good.
- Saved: `totalHoursTillGrowth`, `growthStage`, `plantedFromSeed`.

### Sapling JSON (`blocktypes/plant/plaintreesapling.json`)

- Code `sapling`, class `BlockSapling` (`: BlockPlant : BlockRequireFertileGround`), groups
  `wood` (from `block/wood` plus bamboo and two ornamental species) and `cover` (`free`,
  `snow`). Bamboo shoots have no block entity.
- `treeGenByType`: birch `silverbirch`, oak `englishoak`, maple `sugarmaple`, pine
  `scotspine`, acacia `acacia`, kapok `kapok`, larch `larch`, redwood `redwoodpine`, baldcypress
  `baldcypress`, ebony `ebony`, purpleheart `purpleheart`, walnut `walnut`, and others. The
  generators are `assets/survival/worldgen/treegen/<name>.json`, loaded by `TreeGeneratorsUtil`.
- `matureDaysByType`: ebony 54 +/- 4, purpleheart 48 +/- 4, walnut 28 +/- 4, redwood 70 +/- 20,
  all others 14 +/- 4. With UNIFORM distribution that is 10 to 18 days for the common woods.
- `sproutDays: { avg: 3, var: 1 }` is **not read by any code**. `BlockEntitySapling` asks for
  `growthDays`, which the JSON does not set, so the seed stage uses the code default of 1 to 2
  days.
- `blockmaterial: "Plant"`, drops itself.

`BlockRequireFertileGround.CanPlantStay`: the block below must have `Fertility > 0` (or, for a
`side` variant, an attachable face). `OnNeighbourBlockChange` re-tests it and `BreakBlock`s the
plant if it fails. `TryPlaceBlock` (player placement) also tests it; `SetBlock` does not.

### What this means for F&F

- `Replant` (`AiTaskVillagerLumberjack.cs:338`) uses `SetBlock`, which skips
  `CanPlantStay`. `CanPlantAt` (`:372-381`) tests `BlockMaterial == Soil` instead, and Soil
  includes zero-fertility blocks: `soil/packeddirt.json` sets `fertility: 0`, and mudbrick,
  charcoal pile and coal pile set no fertility, which defaults to 0 (`BlockType.Fertility`).
  (Cob is fertility 30 and peat 50, so those pass.) A sapling put on a zero-fertility block pops
  off at the next neighbour update. Calling
  `((BlockRequireFertileGround)sapling).CanPlantStay(ba, spot)` is the engine's own test.
- Replanted trees grow at a random 0.6 to 1.1 size. A sapling planted near the woodlot edge can
  grow a canopy that crosses it, and the spill check then refuses that tree for 600 seconds at a
  time, forever (`SpillRefusalSec`, `:66`). Over time the edge band fills with trees the
  lumberjack will never cut. Keeping replant spots well inside the plot (or refusing to replant
  within a margin) avoids it; the margin has to be chosen, it cannot be read from the game.
- `WorldCatalogue.SaplingForLog` (`src/Village/WorldCatalogue.cs:376-392`) splits the log path
  on dashes and picks a random species if no part matches. `log-grown-aged-*` has no sapling and
  gets a random species. `log.Variant["wood"]` with `sapling-{wood}-free` is exact.
- Growth needs 5 degrees from `ForSuppliedDate_TemperatureOnly`, the same mode CLAUDE.md warns
  returns 4 degrees for an unloaded region, so a sapling in a region with no climate data never
  grows rather than growing wrongly.

---

## 6. Rock

`blocktypes/stone/rock.json`:

- Code `rock`, group `rock` from `block/rockwithdeposit`. **No `blockmaterial` key, so it is
  `Stone` by default.** `requiredMiningTier: 2` for every rock type (not ByType).
  `resistance: 8`, `replaceable: 90`.
- Drops `stone-{rock}` at `quantity: { avg: 2.5, var: 0.5 }` (UNIFORM, so 2.0 to 3.0 before
  rounding, 2 or 3 stones, mean 2.5). `rock-suevite` adds `gem-diamond-rough` (potential low) at
  0.005.
- Behaviours `BreakIfFloating` and `UnstableRock` with `collapsedBlock: crackedrock-{rock}` and
  per-rock collapse chances (0.5 for claystone, sandstone, shale, conglomerate, limestone,
  chert, chalk; 0.25 for bauxite, slate, phyllite; 0.2 otherwise). These only matter with the
  `caveIns` world option.
- `crackedrock.json`: same drops, `requiredMiningTier: 2`.

Gravel (`stone/gravel.json`): `blockmaterial: "Gravel"`, no tier, no `drops` key, so it drops
one of itself. Behaviour `UnstableFalling`. Sand likewise. Soil drops `soil-{fertility}-none`,
quantity 1.

Loose surface blocks (all Stone by default, tier 0): `loosestones` 1 `stone-{rock}`;
`looseboulders` `stone-{rock}` at `avg 5, var 3` (2 to 8); `looserubble` `avg 7, var 3`
(4 to 10); `looseflints` `flint` at 1.3; `looseores` one nugget per type.

---

## 7. Ore

All three ore files use class `BlockOre` and `blockmaterial: "Ore"`, `resistance: 8`, and
behaviours `BreakIfFloating` and `UnstableRock`.

### Graded ore (`stone/ore-graded.json`)

Groups `grade` (poor, medium, rich, bountiful), `type` (`block/ore-graded`), `rock`, pruned by
a long `allowedVariants` list. `requiredMiningTierByType`:

| Ore | Tier |
|---|---|
| lignite, nativecopper, malachite, galena, cassiterite, sphalerite, rocksalt_sylvite, bismuthinite, galena_nativesilver | 2 |
| limonite, hematite, magnetite, quartz_nativesilver, quartz_nativegold | 3 |
| pentlandite, uranium, wolframite, rhodochrosite | 4 |
| chromite, platinum, ilmenite | 5 |

Drops: `crystalizedore-{grade}-{type}-{rock}` at 0.01, and `ore-{grade}-{type}-{rock}` at
`avg 1.25, var 0` (1 or 2, mean 1.25).

### Ungraded ore (`stone/ore-ungraded.json`)

`requiredMiningTierByType`: flint 0; lignite, sylvite, lapislazuli, corundum, bismuthinite, alum,
sulfur 2; bituminouscoal, anthracite, borax, cinnabar, quartz, olivine, graphite, kernite,
fluorite, phosphorite 3; diamond, emerald 4. Bituminous coal and anthracite use class
`BlockBituCoal`.

Drops: quartz gives `clearquartz` 0.2 with `lastDrop: true`, else `ore-quartz` 1.25; flint gives
`flint` 1.5; sylvite `ore-{type}` `avg 2.5, var 0.25`; everything else `ore-{type}` 1.25.

### Gem ore (`stone/ore-gem.json`)

`requiredMiningTier: 3`. Groups `potential` (low, medium, high), `type`, `rock`. Drops are a
`lastDrop` chain of `gem-{type}-rough` with potentials, for example `ore-low-*` 0.5 low then
0.9 medium.

### `BlockOre` behaviour

`BlockOre.OnBlockBroken` multiplies the multiplier by the player stat `oreDropRate` (1 with no
player), runs behaviours, spawns `GetDrops` (no stack splitting), sets air, and **only with a
player** turns a flint ore broken with a tier-0 tool back into `rock-<motherrock>`.
`BlockOre.OnBlockExploded` uses `ExplosionDropChance`.

---

## 8. Pickaxe and prospecting pick

There is no `ItemPickaxe` class; `pickaxe.json` uses plain `Item` with `tool: "pickaxe"` and
`damagedby` including block breaking. Tiers, speeds and durability are in file 02, section 6.
The pickaxe variants are metal only (`copper` to `steel`), so tier 2 rock and ore need at least
copper. Player break time at default settings is resistance over speed: rock or ore (8) with
copper (4) is 2 s; with steel (9) about 0.9 s.

`ItemProspectingPick` (`tool: "pickaxe"`, tiers 1 to 5, speeds for stone and ore only):

- `OnBlockBrokenWith` begins with `GetToolMode(itemslot, (byEntity as EntityPlayer).Player,
  blockSel)`. **With a non-player entity that is a null dereference.** Never call it with a
  villager.
- Density mode breaks the block with multiplier 0 for Stone and Ore (no drops), then records
  the sample. Node mode (`propickNodeSearchRadius` > 0, default 0 in worldConfigAttributes,
  6 or 8 in some playstyles) costs 2 durability instead of 1.

### What this means for F&F

- A prospecting pick counts as a tier 2 to 5 tool in `VillagerCarry.ToolTierOf` (it has a
  `tool` and a `toolTier`), so a villager holding one passes F&F's gate on rock and ore. Vanilla
  would let it mine (it has stone and ore speeds) at a lower speed than a pickaxe.
- The tier is the same for all rock types, so "my pickaxe is too crude" on rock only ever means
  "I have no copper-or-better pickaxe". It never depends on which rock the plot sits on. For ore
  it depends on the seam (table above).

---

## 9. The F&F producing jobs against the engine

**Quarry (`AiTaskVillagerQuarrier.cs`, `AiTaskVillagerWorkings.cs`).** One shift at the face
returns `QuarryStonePerTurn` (default 2, `src/Core/FFConfig.cs:466`) times one rock drop (2 or 3
stone) and wears the tool once (`AiTaskVillagerWorkings.cs:347`). A player pays 1 durability per
rock block, which is 2.5 stone on average. The quarry pays 1 durability per about 5 stone, half
the vanilla wear per stone, from those two numbers. The gate is on the source block (`:304`),
which is right.

**Mine (`AiTaskVillagerMiner.cs`).** The seam ore's own tier is now asked (`:204`) and a
too-crude pick falls back to rubble, which is gated in its own right. `Rubble` takes any `Stone`
block below or beside the face (`:243-264`); because Stone is the default material, a face next
to a workbench or a mossy cobble wall would sample those.

**Digger (`AiTaskVillagerDigger.cs`).** Targets by code prefix, all tier 0 in vanilla, so the
gate never bites. `HighestDiggableAbove` still `continue`s past air (`:102`), as B12 says.

**Forager (`AiTaskVillagerForager.cs`).** Loose stones, boulders, rubble and ores are tier 0, so
no gate bites. The berry branch (`:54`, `:99`) only fires for `BlockBerryBush`. In 1.22 that
class is used by `blocktypes/legacy/bigberrybush.json` and `smallberrybush.json`; worldgen
berry patches (`worldgen/blockpatches/berrybush.json`) place `fruitingbush-wild-*-free`
(class `BlockRequireFertileGround`, a `BEBehaviorFruitingBush` behaviour). Legacy bushes still
appear in 9 schematics (the story village and the `trader/outpost/triov1-*` set, for example
`game:bigberrybush-redcurrant-ripe`). On a new world the berry branch only has targets around
trader outposts and the story village, never in the wild.

---

## 10. Ledger cross-check

- **B3 (lumberjack fells outside the plot, pockets player items)**: the ledger's reading of
  `FindTree` is correct (26 neighbours, cone `num - 1 >= 2 * dy`, 2500 cap, same felling group).
  Two details it leaves out: spread only flows to blocks with spread index less than or equal to
  the current one, and leaves join through a separate queue keyed on a one-digit prefix, with
  only the most common leaf group kept. Status in this worktree: fixed, by `FindTree` before the
  swing (`AiTaskVillagerLumberjack.cs:143-150`) and by plot, spawn-time and `ByPlayerUid`
  filters in `Gather` (`:258-260`). **Missing:** `IsLog` accepts `logsection-placed`, which the
  axe breaks as a single block (section 3); and replanted trees near the edge become
  permanently unfellable (section 5).
- **B4 (gate on one block, yield from another)**: confirmed as described; fixed here. Still
  missing the mining-speed half of the vanilla gate (file 02, section 5b). Rock is tier 2
  uniformly, so for the quarry the fix reduces to "has a copper or better pickaxe".
- **B5 (digger and forager never wear a tool)**: confirmed; fixed here in `BreakAndCarry`.
  Every block on both lists is tier 0 in vanilla JSON, as the ledger says.
- **B10 ("too crude" recorded as "worked out")**: the scenario is real given rock tier 2 and no
  stone pickaxe. Addressed here by `crudeAtTier` and `cutBlockedByTool`
  (`AiTaskVillagerWorkings.cs:150-167`), which report the look as unfinished instead of empty.
- **B11 (berry pick when the empty variant does not resolve)**: confirmed for the legacy class;
  less relevant than it looks because 1.22 worldgen spawns `fruitingbush`, which the forager
  did not target before 0.18.0 (section 9). Since 0.18.0 it picks ripe wild fruiting bushes.
- **B12 (digger continues past air)**: confirmed still present (`AiTaskVillagerDigger.cs:102`).
- **B13 (`IsCuttable` accepts Plant and Soil)**: confirmed, and Stone is wider than the ledger
  says because it is the default material (file 02, section 4).
- **B11 to B13 minor, "lumberjack returns true unconditionally after the axe swing"**: fixed
  here (`:174`).
- **E5 (clearing pass destroys placed logs)**: confirmed, still present. `log-placed-*` starts
  with `log`, and so does `logsection-placed-*`; `bamboo-placed-*` also exists and starts with
  `bamboo` (`plant/bamboo.json`). The engine's own marker is the felling group: only grown
  trunks have a `treeFellingGroupCode` attribute, which is a cleaner test than any prefix.

### CLAUDE.md's ItemAxe note

"Tree felling lives on `ItemAxe.OnBlockBrokenWith`, not on the block. It works with a
non-player entity. Chopping the bottom log fells the tree; do not reimplement it." Confirmed,
with four qualifications from the method body: it does not check the axe's tier; it ignores the
drop multiplier for logs; it costs 1 durability per log block; and chopping any trunk block
fells only the part of the tree above it (the cone never goes below the start), which is why it
has to be the bottom log.

### Engine facts not yet in CLAUDE.md or the ledger

1. Every log is `requiredMiningTier: 1` and needs a `wood` mining speed; bare hands and
   pickaxes cannot take logs in vanilla.
2. Rock is tier 2 for all rock types; there is no stone pickaxe.
3. Leaves drop tree seeds, never saplings. `sproutDays` in the sapling JSON is dead data.
4. Saplings need 5 degrees and loaded chunks 32 blocks out on all four sides to grow, and grow
   trees at 0.6 to 1.1 size.
5. Leaf decay removes leaves with `SetBlock(0)`, one per second server-wide, with no drops.
6. `ItemProspectingPick.OnBlockBrokenWith` throws for a non-player entity.
7. If an axe breaks mid-fell, the stump and lowest logs survive.

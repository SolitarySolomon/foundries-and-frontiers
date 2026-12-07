# 02. Blocks and block entities

How a block is defined, named, swapped, broken and remembered in Vintage Story 1.22.7, read
from the decompiled assemblies (VintagestoryAPI, VintagestoryLib, VSEssentials,
VSSurvivalMod) and the asset JSON under `D:\Vintagestory\assets\survival`. Every number below
names the method or the JSON key it came from. Where something could not be found it says so.

The short version for anyone writing F&F code:

- `SetBlock` and `BreakBlock` are different operations. Only `BreakBlock` runs the block's
  break logic, spawns drops and queues a neighbour update. `SetBlock` removes block entities
  without dropping their contents.
- The player's break path checks two things the block accessor never checks: tool tier, and
  whether the tool has a mining speed for the block's material at all. F&F's
  `ToolIsGoodEnough` checks only the first.
- `EnumBlockMaterial` defaults to `Stone` for any block JSON that does not set it.
- `CodeWithVariant` rebuilds a code from `FirstCodePart()` plus the variant values. It is not
  safe on a block whose base code itself contains a dash, and it can name a variant that
  `allowedVariants`/`skipVariants` removed.

---

## 1. Block and CollectibleObject structure

`Block : CollectibleObject : RegistryObject` (VintagestoryAPI). `RegistryObject` carries
`Code`, `VariantStrict` (an ordered dictionary), `Variant` (a read-only wrapper over the same
dictionary) and `Class`.

Fields on `Block` that matter to F&F, with their compiled defaults:

| Field | Default | Source |
|---|---|---|
| `BlockMaterial` | `EnumBlockMaterial.Stone` | `Block.cs:61`, and `BlockType.BlockMaterial = Stone` (`VSEssentials/.../NoObf/BlockType.cs:166`) |
| `RequiredMiningTier` | 0 | `BlockType.cs:170` |
| `Resistance` | 6 | `BlockType.cs:162` |
| `Drops` | if JSON gives none, one of the block itself | `BlockType` around line 597: `if (block.Drops == null) block.Drops = new[]{ new BlockDropItemStack{ Code = block.Code, Type = Block, Quantity = NatFloat.One } }` |
| `EntityClass` | null; set only if the named BE class is registered, otherwise logged and ignored | `BlockType.cs` around line 286 |

`Block.GetRequiredMiningTier(world, pos)` is `return RequiredMiningTier;` and no class in the
five assemblies overrides it (grep for `override int GetRequiredMiningTier` returns nothing).
`Block.GetBlockMaterial(ba, pos, stack)` is `return BlockMaterial;` in the base class;
`BlockMicroBlock` and a few attribute-driven classes override it.

### What this means for F&F

`ToolIsGoodEnough` (`src/Entity/AITask/AiTaskVillagerWork.cs:816`) calls
`GetRequiredMiningTier`, which is the right call and is exact for vanilla. The gap is
elsewhere (section 5).

---

## 2. Variants

### How variants are generated

`ModRegistryObjectTypeLoader.GatherVariants` (VSEssentials):

1. Each variant group contributes states from `states`, from `loadFromProperties` (a world
   property file such as `block/rock`, `block/wood`), or from `loadFromPropertiesCombine`.
2. Groups with `combine: "Multiply"` (the default) are cross-multiplied. `Add` adds states as
   standalone variants. `SelectiveMultiply` with `onVariant` multiplies only under one parent
   state.
3. Each resulting variant's code is `baseCode` plus `-value` for every non-empty value
   (`ResolvedVariant.ResolveCode`: `if (value.Length > 0) Code.Path += "-" + value`).
4. `skipVariants` then removes matching codes (wildcards allowed), and `allowedVariants`
   keeps only matching codes. Both are applied after generation, on the final code.

The block's `Variant` dictionary is the ordered `CodeParts` map from that step
(`BlockType.cs:298`: `block.VariantStrict = Variant`). Its keys are the group codes in JSON
order.

### Reading and rewriting codes (`RegistryObject`)

- `FirstCodePart(n)` / `LastCodePart(n)`: `Code.Path.Split('-')` indexed from the left or
  right. Return null if out of range. With no dash in the path they return the whole path.
- `CodeWithVariant(type, value)`: starts a `StringBuilder` with `FirstCodePart()`, then for
  every entry in `Variant` appends `-` and either the replacement or the existing value.
  Returns `new AssetLocation(Code.Domain, ...)`.
- `CodeWithVariants(Dictionary)` and `CodeWithVariants(string[], string[])`: same, several at
  once.
- `CodeWithParts`, `CodeWithPart`, `CodeWithoutParts`: positional string surgery, ignore the
  variant table.
- `WildCardMatch` uses `WildcardUtil.Match`.

Three traps in `CodeWithVariant`, all visible in the method body:

1. **It drops everything in the base code after the first dash.** It rebuilds from
   `FirstCodePart()`, not from the base code. A block whose JSON `code` contains a dash loses
   the second part. Vanilla example: `creature/termitemound-harvested.json` has
   `code: "termitemound-harvested"` and groups `rock`, `size`. So
   `termitemound-harvested-granite-medium`.CodeWithVariant("rock","andesite") gives
   `termitemound-andesite-medium`, which is a different block (the unharvested mound) and it
   resolves.
2. **It appends empty values.** `ResolveCode` skips an empty state when building the real
   code; `CodeWithVariant` does not, so a block with an empty-string state (possible with
   `SelectiveMultiply`) gets a stray `-`.
3. **It can name a variant that was never registered.** `allowedVariants`/`skipVariants` prune
   after generation, so the rebuilt code may be valid-looking and absent. Ore is the extreme
   case: `stone/ore-graded.json` lists only the `(grade, type, rock)` combinations that exist,
   so `ore-rich-cassiterite-granite`.CodeWithVariant("rock","andesite") does not have to exist.
   `world.GetBlock` returns null for it.

### What this means for F&F

`MaterialRemap.Swap` (`src/Build/MaterialRemap.cs:136-144`) already null-checks the result
and falls back to the authored block, which handles trap 3. It does not guard trap 1: a
rebuilt code that resolves to a different block is accepted. Vanilla has one such block with a
rock group (above) and none found with a wood group, but a modded block with a dashed base
code would remap into the wrong block silently. A cheap guard is to require
`swapped.FirstCodePart() == block.FirstCodePart()` and the same set of variant keys, or to
compare `swapped.Code.Path` against `block.Code.Path` with only the one value changed.

`SurveyWood` (`MaterialRemap.cs:178`) counts any block whose first part is `log`, which
includes `log-placed-*` (a player's cabin) and `log-grown-aged-*`. That biases the survey
toward whatever a player built with, not what the trees are. Requiring
`Variant["type"] == "grown"` fixes it.

---

## 3. Block remapping

There are two unrelated mechanisms with similar names.

### 3a. Structure rock remapping (worldgen)

`assets/survival/worldgen/structures.json` has `rocktypeRemapGroups` with two groups,
`standard` and `underground`. Each entry maps an authored code to a template, for example
`"cobblestone-granite": "cobblestone-{rock}"`. Not all entries are a plain variant swap:
`"crackedrock-granite": "rock-{rock}"` turns cracked rock into solid rock. The `underground`
group also has wildcard keys like `"ore-*-granite": "ore-*-{rock}"`. Each structure picks a
group with `"rockTypeRemapGroup": "standard"` (or `"underground"`).

`WorldGenStructuresConfigBase.ResolveRockTypeRemaps` turns this into
`Dictionary<authoredBlockId, Dictionary<localRockBlockId, replacementBlockId>>`:

- For a plain key it replaces the literal text `{rock}` in the value with
  `rockBlock.LastCodePart()` for every rock in `rockstrata.Variants`, and keeps the entry
  only if `GetBlock` resolves. It also maps `ore-quartz-<rock>` to the same replacement.
- For a wildcard key it calls `World.SearchBlocks(key)` and, for each match,
  `block.CodeWithVariant("rock", rockBlock.LastCodePart())`, again keeping only what resolves.

At placement, `BlockSchematicStructure.PlaceRespectingBlockLayers` and `PlaceReplacingBlocks`
read **one** rock id per structure: `mapChunk.TopRockIdMap[...]` at the schematic's centre
column (`SizeX/2 + startPos.X`, `SizeZ/2 + startPos.Z`). `resolveReplaceRemapsForBlockEntities`
applies the same table to the schematic's `BlockCodes` so block entities and decor follow.

### 3b. Missing block codes and `config/remaps.json`

`ServerSystemRemapperAssistant.AutoRemapBlocksAndItems` loads `config/remaps.json` from every
domain (`GetMany(..., "config/remaps.json")`), merges non-game domains into the game table,
and on an existing world applies every set not yet recorded in
`SaveGameData.RemappingsAppliedByCode`. Each line is a chat command string,
`/bir remapq <newcode> <oldcode> force` for blocks or `/iir ...` for items; the code reads
`array[3]` as the old code and `array[2]` as the new. On a new world every set is marked
applied without running. `DisableAutoRemap` in server config defers them to `/fixmapping`.

When a saved block id has no registered code, `ServerSystemBlockIdRemapper` fills it with a
placeholder `Block { Code = <old code>, IsMissing = true, Textures = "unknown", Replaceable = 1 }`.
`BlockEntity.ToTreeAttributes` and `FromTreeAttributes` keep the raw tree of a block entity
whose block is missing (`missingBlockTree`) so it survives a save while the mod is absent.

Block ids are reassigned when the installed mod set changes (same remapper), which is why ids
must not outlive a world.

### What this means for F&F

- F&F's oak/granite remap is a different mechanism from 3a and does not have to match it, but
  two vanilla habits are worth copying. Vanilla decides the rock once per structure from
  `IMapChunk.TopRockIdMap` at the centre column, which is cheaper than
  `MaterialRemap.SurveyRock`'s twelve shafts and is the same answer vanilla ruins use. Note it
  is worldgen data (set at generation, not updated after digging), the same caveat CLAUDE.md
  records for the height maps. And vanilla treats the table as data, so a mod can add entries.
  F&F hardcodes `wood` and `rock` group names (`MaterialRemap.cs:39,42`).
- `MaterialRemap.Reset` on server start is correct and necessary: ids really do change between
  worlds (3b).
- If F&F ever renames one of its own block or item codes, ship
  `assets/foundriesfrontiers/config/remaps.json` with a named set; the engine merges it and
  applies it once per world.

---

## 4. EnumBlockMaterial: what actually carries each value

`EnumBlockMaterial` (VintagestoryAPI): `Air, Soil, Gravel, Sand, Wood, Leaves, Stone, Ore,
Water, Snow, Ice, Metal, Mantle, Plant, Glass, Ceramic, Cloth, Lava, Brick, Fire, Meta, Other`.

Counts below are survival blocktype files declaring `blockmaterial` directly (a further 18
files use `blockmaterialByType` and are not counted). Gathered by grep over
`assets/survival/blocktypes`.

| Material | Files | Notable members that are not what the name suggests |
|---|---|---|
| Soil | 28 | charcoalpile, coalpile, cheese, egg, clay, **cob**, mudbrick, mudbrickslab, peatbrick, rammed earth, strawbedding, farmland, packeddirt |
| Gravel | 8 | stonepath (all four shapes), regolith |
| Sand | 3 | only sand blocks |
| Wood | 116 | chests, crates, barrels, doors, trapdoors, beds, ladders, signs, toolrack, troughs, firewoodpile, groundstorage, all mechanical power parts, bamboo, ferntree, paper |
| Leaves | 7 | leaves, leavesbranchy, leavesnarrow, bamboo leaves, fruit tree foliage, fallen leaves |
| Stone | 58 explicit, plus every file with no `blockmaterial` | daub (`clay/daub-and-wattle.json`, code `daub`), plaster, forge, stove, quern, coral, command blocks, mossy/lichen cobble and brick, agedstonebricks, crackedstonebricks, quartz blocks |
| Ore | 3 | ore-gem, ore-graded, ore-ungraded only |
| Plant | 65 | every crop, berry bushes, saplings, hay, mushrooms, vines, lichen, reeds |
| Metal | 76 | anvils, lanterns, doors, chutes, ingot piles |
| Ceramic | 60 | brick blocks, shingles, pots, crocks, storage vessels, molds |
| Cloth | 16 | carpets, tapestries, wool, bomb, and some locust-nest decor |
| Other | 11 | soil-chiselable, skep, candles, beehives, spiderweb |
| Brick, Mantle, Meta, Air | 0 | no survival block declares them |

**The default is Stone.** 44 survival blocktype files declare no `blockmaterial` at all and
therefore come out as `Stone` (`BlockType.BlockMaterial = EnumBlockMaterial.Stone`). They
include `stone/rock.json` itself, `crackedrock`, `drystone`, all `loose*` blocks, polished
rock and slabs, and also `wood/workbench.json`, `food/pie.json`, `wood/trapcrate.json`,
`clutter`, `carcass`, `bonyremains`, `seashell`, the bookshelf clutter blocks, microblocks and
chiseled blocks. Pie and trapcrate carry block entities; workbench does not.

### What this means for F&F

CLAUDE.md bug class 10 is right and understates it. `IsGroundToCut`
(`src/Entity/AITask/AiTaskVillagerWorkings.cs:412-446`) accepts any `Stone` block that has no
`EntityClass` and does not start with `stonebrick`, `cobblestone`, `polishedrock` or
`drystone`. That still admits, from vanilla JSON alone: `daub`, `mossycobblestone`,
`lichencobblestone`, `mossystonebricks`, `lichenstonebricks`, `agedstonebricks`,
`crackedstonebricks`, `quartz`, `quartzpillar`, `quartzstairs`, `workbench`, and every slab
and stair whose code starts with something other than the four prefixes. A quarry that
overlaps a player's daub house or mossy wall cuts it. Matching rock by code (`rock-`,
`crackedrock-`, `gravel-`, `sand-`, `soil-`, `forestfloor`) instead of by material closes this.

---

## 5. Block breaking end to end

### 5a. The player path (server side)

`ServerSystemBlockSimulation.HandleBlockPlaceOrBreak` then `TryModifyBlockInWorld`:

1. Land claim check: `WorldMap.TestBlockAccess(player, sel, BuildOrBreak, ...)`. Only here.
2. Tier check: `requiredMiningTier = block.GetRequiredMiningTier(...)`; in survival, if
   `requiredMiningTier > tool.GetToolTier(slot)` the break is rejected and audited. Bare
   hands are tier 0.
3. `float dropQuantityMultiplier = 1f;` then `EventManager.TriggerBreakBlock(player, sel, ref
   dropQuantityMultiplier, ref handling)`. Mods can change the multiplier or cancel here.
4. If not cancelled: with an item in hand,
   `itemstack.Collectible.OnBlockBrokenWith(server, player.Entity, slot, sel, multiplier)`;
   bare-handed, `block.OnBlockBroken(server, pos, player, multiplier)`.
5. Back in `HandleBlockPlaceOrBreak`: `server.TriggerNeighbourBlocksUpdate(pos)` directly,
   then `TriggerDidBreakBlock(player, oldBlockId, sel)`.

**There is no world-config drop multiplier.** The multiplier starts at 1 and only event
handlers and item code change it. The world options that do exist are `toolDurability` and
`toolMiningSpeed` (VSSurvivalMod `ModInfo` worldConfigAttributes). They are applied by the
JSON patch `survival/patches/globmodifiers.json` into `config/general.json`, then
`SurvivalCoreSystem.applyConfig` multiplies every tool's `Durability` by
`ToolDurabilityModifier` at load (server side, `if (collectible.Tool.HasValue)`) and sets
`GlobalConstants.ToolMiningSpeedModifier`.

### 5b. The client side of the same break (timing and the second gate)

`ClientMain` starts `RemainingResistance` at `block.GetResistance(...)` and each frame sets
it to `block.OnGettingBroken(player, sel, slot, remaining, dt, counter)`.

`Block.OnGettingBroken`: if the block's required tier is 0, `remaining -= dt` (bare hands
break at 1 resistance per second). If something is held, the result is replaced by
`item.OnBlockBreaking(...)`.

`CollectibleObject.OnBlockBreaking` is the real second gate:

```
flag2 = requiredMiningTier > 0 && item != null &&
        (GetToolTier(slot) < requiredMiningTier
         || miningSpeeds == null
         || !miningSpeeds.ContainsKey(blockMaterial));
if (flag2) return remainingResistance;              // no progress at all
return remainingResistance - GetMiningSpeed(...) * dt;
```

So for any block with a required tier, vanilla needs **tier high enough and a `miningSpeed`
entry for the block's material**. A copper axe (tier 2, `miningspeed` wood/plant/leaves) makes
no progress on granite (tier 2, Stone). A pickaxe makes no progress on a log (tier 1, Wood).
A bare hand makes no progress on either.

`GetMiningSpeed` = `miningSpeeds[material] * traitRate * GlobalConstants.ToolMiningSpeedModifier`,
where `traitRate` is the player stat `miningSpeedMul` for Stone and Ore only. Break time is
therefore resistance divided by that speed: rock `resistance: 8` with a copper pickaxe
`stone: 4` is 2 seconds at default settings (`stone/rock.json`, `itemtypes/tool/pickaxe.json`).

### 5c. `CollectibleObject.OnBlockBrokenWith` (what a held tool does)

Behaviours first. Then `byPlayer` is resolved only if `byEntity is EntityPlayer`, then
`block.OnBlockBroken(world, pos, byPlayer, dropQuantityMultiplier)` (directly on the block, not
through the accessor, so no neighbour update from here), then
`if (GetDamagedBy(slot) contains BlockBreaking) DamageItem(world, byEntity, slot)` with the
default amount 1. One durability per block, for every block, regardless of whether the tool
suits it.

### 5d. `Block.OnBlockBroken` and `SpawnDropsAndRemoveBlock`

Behaviours may `PreventDefault` or `PreventSubsequent`. Otherwise
`SpawnDropsAndRemoveBlock`:

1. If `EntityClass != null`, `GetBlockEntity(pos)?.OnBlockBroken(byPlayer)`. Containers drop
   their whole inventory here (`BlockEntityContainer.OnBlockBroken`), independent of the
   multiplier.
2. Server side and `byPlayer == null || not creative`: `GetDrops(world, pos, byPlayer,
   multiplier)`, each stack spawned with `world.SpawnItemEntity(stack.Clone(), pos)` (split
   into singles if `SplitDropStacks`). Items spawn at the block centre with a random velocity
   of at most 0.05 per axis (`EntityItem.FromItemstack`).
3. Break sound, particles, then `world.BlockAccessor.SetBlock(0, pos)`.

`BlockOre.OnBlockBroken` overrides this: it multiplies by the player stat `oreDropRate` (1 for
a null player), and after breaking, **only when `byPlayer != null`** and the ore is flint and
the hand tool is tier 0, it puts `rock-<motherrock>` back.

### 5e. `Block.GetDrops` and `BlockDropItemStack`

`Block.GetDrops`: behaviours first (each can add drops, `PreventDefault` returns only theirs,
`PreventSubsequent` returns that behaviour's drops alone). Then, if `Drops == null`, returns
null. Otherwise for each `BlockDropItemStack` calls
`ToRandomItemstackForPlayer(byPlayer, world, multiplier)` and stops after the first non-null
result that has `lastDrop: true`.

`BlockDropItemStack.ToRandomItemstackForPlayer`:

- `if (Tool.HasValue && (byPlayer == null || Tool != byPlayer.InventoryManager.ActiveTool))
  return null;` A tool-gated drop is **always null for a non-player**.
- `DropModbyStat` (a player stat name) applies only with a player.
- `GetNextItemStack(mult)`: `GameMath.RoundRandom(random, Quantity.nextFloat(mult))`, null if
  the result is 0 or less.

`NatFloat.nextFloat(multiplier)` returns `offset + multiplier * (avg + rnd * 2 * var)` for
UNIFORM (the default distribution), so the multiplier scales both mean and spread and a
multiplier of 0 gives 0 (offset is 0 in every vanilla drop). `RoundRandom` rounds down and adds
one with probability equal to the fractional part, so `avg: 1.25` yields 1 three times in four
and 2 one time in four.

53 classes override `GetDrops` (grep). Some ignore or partly ignore the multiplier, for
example `BlockEntityDeadCrop` (already in CLAUDE.md) and `BlockCrop`, which hands the result to
`BlockEntityFarmland.GetDrops(array)` when on farmland.

### 5f. `IBlockAccessor.BreakBlock` vs `SetBlock` vs `ExchangeBlock`

`BlockAccessorBase.BreakBlock(pos, byPlayer, mult)`:

```
GetBlock(pos).OnBlockBroken(worldAccessor, pos, byPlayer, mult);
worldmap.TriggerNeighbourBlockUpdate(pos);
```

No claim check, no tier check, no `BreakBlock`/`DidBreakBlock` event. The neighbour update is
queued, not immediate: `ServerWorldMap.TriggerNeighbourBlockUpdate` enqueues into
`server.UpdatedBlocks`, which `ServerSystemBlockSimulation.HandleDirtyAndUpdatedBlocks` drains
every 100 ms (`RegisterGameTickListener(UpdateEvery100ms, 100)`), at most 500 positions per
drain.

`BlockAccessorRelaxed.SetBlock(id, pos)` (the server's `World.BlockAccessor` is
`RelaxedBlockAccess`, `synchronize: true, relight: true`) goes to `SetSolidBlockInternal`:
writes the id, updates the rain height map, sends to clients, relights, and if the id changed:
`chunk.BreakAllDecorFast(...)`, `oldBlock.OnBlockRemoved(world, pos)`,
`newBlock.OnBlockPlaced(world, pos, byItemstack)`, then displaces or notifies liquid. **No
`OnBlockBroken`, no drops, no neighbour update.** `oldBlock.OnBlockRemoved` removes the block
entity, and `BlockEntity.OnBlockRemoved` only unregisters listeners: a chest replaced by
`SetBlock` loses its contents without dropping them.

`ExchangeBlock(id, pos)` swaps the id in place, calls `be.OnExchanged(newBlock)` on an existing
block entity, relights and syncs. It does not call `OnBlockRemoved` or `OnBlockPlaced`, so the
block entity survives with its state. `BlockEntity.OnExchanged` just sets `Block` and marks
dirty with a redraw if the block changed.

### What this means for F&F

- **`ToolIsGoodEnough` is half the vanilla gate.** `AiTaskVillagerWork.cs:816-824` compares
  tier only. Vanilla also requires `GetMiningSpeeds(slot)` to contain
  `block.GetBlockMaterial(ba, pos)` whenever the required tier is above 0
  (`CollectibleObject.OnBlockBreaking`). Today a villager with a copper axe, copper saw, gold
  hammer or prospecting pick passes the gate on granite and on ore, and one with a pickaxe
  passes on logs. Adding
  `required == 0 || (tier >= required && speeds != null && speeds.ContainsKey(material))`
  reproduces the engine exactly.
- `VillagerCarry.ToolTierOf` (`src/Entity/VillagerCarry.cs:43-48`) reads the `ToolTier` field;
  the engine reads `GetToolTier(slot)`, which a collectible behaviour can override. Same answer
  for every vanilla tool.
- `BreakAndCarry` (`AiTaskVillagerWork.cs:985-1012`): `GetDrops(world, pos, null)` then
  `BreakBlock(pos, null, 0f)` is sound for drop tables, and the neighbour update is real. It is
  not drop-proof: anything dropped from `BlockEntity.OnBlockBroken` (containers, ground
  storage, item piles, toolracks, beds, crocks, meals, pies, 37 classes override it) still
  lands on the ground, on top of whatever `GetDrops` already handed over. Every caller filters
  out block entities today, so this is latent.
- `WearTool` (`AiTaskVillagerWork.cs:797-806`) matches vanilla's rule exactly: 1 durability
  if `GetDamagedBy` contains `BlockBreaking`, nothing otherwise. Do not pass `DamageItem` a
  tool with `Durability` 0: `DamageItem` reads remaining durability as the `durability`
  attribute defaulting to max, subtracts, and destroys the item at 0 or below, so a
  zero-durability collectible is destroyed on first wear. The `GetDamagedBy` check in
  `WearTool` is what prevents this.
- Breaks done through the accessor raise no events. `VillageRegistry.cs:68-71` subscribes to
  `Event.BreakBlock` and `Event.DidBreakBlock`, so nothing F&F's own villagers break (and
  nothing an axe fells beyond the first block, even for a player) reaches
  `NoticeBlockChanged`. Any bookkeeping that must see villager breaks has to be called
  directly.
- The accessor path skips land claims. A villager can break inside a player's claim, so
  every village write asks `src/Core/LandClaims.cs` first. The engine's rule for a null
  player (`WorldMap.GetBlockingLandClaimant`): BuildOrBreak is refused by any claim, Use
  unless `AllowUseEveryone`, Traverse (doors and gates only) unless `AllowTraverseEveryone`
  or `AllowUseEveryone`. Claim areas are max-exclusive (`Cuboidi.Contains`). Nothing in
  the engine stops anyone walking through a claim.
- Farmer and forager `SetBlock` swaps (`AiTaskVillagerFarmer.cs:137,218,278`,
  `AiTaskVillagerForager.cs:133`) respawn the target's block entity from scratch. Where state
  should survive, vanilla uses `ExchangeBlock` (for example
  `BlockBehaviorHarvestable` when `exchangeBlock` is set).

---

## 6. Tool tiers, mining speeds and durability per material

From `assets/survival/itemtypes/tool/*.json`. `toolTier` comes from `tooltierbytype`; a file
with no tier key gives 0. Durability is before the `toolDurability` world multiplier.

| Tool | Tier by material | Durability by material | Mining speed keys |
|---|---|---|---|
| pickaxe (metal only, no stone pickaxe exists) | copper, gold, silver 2; tinbronze, bismuthbronze, blackbronze 3; iron, meteoriciron 4; steel 5 | gold 150, silver 175, copper 300, tinbronze 450, bismuthbronze 500, blackbronze 550, iron 1000, meteoriciron 1300, steel 2500 | ceramic, stone, ore, metal, ice (copper: stone/ore 4; steel: 9) |
| axe-stone | all 1 | flint 60, bone-flint 70, obsidian 90, bone-obsidian 100, bone-chert/andesite/granite/basalt/peridotite 60, other stone 50 | wood 2.6, plant 2.2, leaves 1.7 (flint 2.8; obsidian 3.5) |
| axe-metal | scrap, copper, gold, silver, ruined 2; bronzes 3; iron, meteoriciron 4; steel 5 | felling: gold 125, silver 125, copper 250, tinbronze 400, bismuthbronze 500, blackbronze 600, iron 900, meteoriciron 1200, steel 1800; scrap 125; ruined 15 | wood, plant, leaves (copper felling wood 5.2; steel 11) |
| shovel | **none (0)** | chert/granite/andesite/basalt/peridotite 60, flint 90, obsidian 100, gold 200, silver 200, copper 400, tinbronze 600, bismuthbronze 650, blackbronze 700, iron 1200, meteoriciron 1400, steel 3000 | soil, sand, gravel, snow |
| knife | **none (0)** | generic: stone 90, flint 130, obsidian 160, gold 150, silver 175, copper 300, tinbronze 450, bismuthbronze 500, blackbronze 550, iron 900, meteoriciron 1200, steel 2250 | plant |
| hoe | **none (0)** | stone 30 to 35, obsidian 50, flint 40, gold 90, silver 90, copper 200, tinbronze 280, bismuthbronze 300, blackbronze 330, iron 500, meteoriciron 600, steel 1250 | soil |
| hammer | copper, gold, silver 2; bronzes 3; iron, meteoriciron 4; steel 5 | stone 60, gold 250, silver 250, copper 500, tinbronze 750, bismuthbronze 900, blackbronze 1100, iron 1800, meteoriciron 2100, steel 4500 | none |
| prospectingpick | stone 1; copper, gold, silver 2; bronzes 3; iron, meteoriciron 4; steel 5 | gold 60, silver 80, copper 150, tinbronze 250, bismuthbronze 300, blackbronze 350, iron 650, meteoriciron 900, steel 1625 | stone, ore (copper 2.5) |
| saw | copper, gold, silver 2; bronzes 3; iron, meteoriciron 4; steel 5 | gold 70, silver 90, copper 250, tinbronze 400, bismuthbronze 450, blackbronze 500, iron 900, meteoriciron 1200, steel 2250 | wood, leaves |
| scythe, shears, cleaver, chisel | none (0) | see each JSON `durabilitybytype` | |

Block tiers worth knowing (`requiredMiningTier`): all `log*` variants, `logsection`, bamboo and
ferntree 1; rock, crackedrock, drystone, reef blocks and crystals 2; ore-gem 3; meteorite 4;
devastation blocks 99; ore per type in `08-trees-mining-quarrying.md`. Soil, sand, gravel,
planks, cobblestone and stone bricks set none and are tier 0.

### What this means for F&F

- `VillagerCarry.ToolTierOf` returns 0 for a shovel, knife, hoe, scythe or shears, the same as
  an empty hand. `WorkRateByToolTier` (`src/Core/FFConfig.cs:182`, `{0.55, 1.00, 1.25, 1.45,
  1.55}`) therefore gives a digger with a steel shovel the bare-hand rate of 0.55. Tier is a
  mining gate in the engine, not a quality score. If F&F wants "better tool works faster", the
  engine's own number is `GetMiningSpeeds(slot)[material]`.
- A villager with only a pickaxe cannot legally take a log, and one with only an axe cannot
  take rock. Both pass today (section 5).

---

## 7. BlockEntity lifecycle

Creation (`ServerWorldMap.SpawnBlockEntity(classname, pos, byItemStack)`, reached from
`Block.OnBlockPlaced` when `EntityClass != null`):

1. Remove any existing block entity at that position (`RemoveBlockEntity`, which calls its
   `OnBlockRemoved`).
2. `CreateBlockEntity(classname)`, set `Pos`, `CreateBehaviors(block, world)` (instantiates
   every `entityBehaviors` entry from the block JSON; a missing behaviour class is logged and
   skipped).
3. `Initialize(api)`: sets `Api`, initialises each behaviour with its JSON properties, and if
   `stackForWorldgen` is set calls `OnBlockPlaced(stackForWorldgen)`.
4. `chunk.AddBlockEntity(be)`.
5. `be.OnBlockPlaced(byItemStack)`: base forwards to behaviours. `byItemStack` is null when
   the block came from `SetBlock(id, pos)`.
6. `MarkModified`, `MarkBlockEntityDirty`.

So `Initialize` runs **before** `OnBlockPlaced`, and `Api` is valid in both. On chunk load
the order is `CreateBehaviors`, `FromTreeAttributes` (`ServerChunk.cs:465-466`), and only later
`Initialize` (`ServerSystemSupplyChunks.cs:584`), with no `OnBlockPlaced`. `Api` is still null
inside `FromTreeAttributes` on load; use the `worldAccessForResolve` argument there.

Persistence: `ToTreeAttributes` writes `posx`, `posy` (internal Y), `posz`, `blockCode`, then
behaviours. `FromTreeAttributes` reads the position and calls behaviours. Override both and
call `base`.

Sync: `MarkDirty(redrawOnClient = false)` calls `MarkBlockEntityDirty(Pos)` and, if asked,
`MarkBlockDirty(Pos)`. Dirty block entities are sent by `SendDirtyBlockEntities` on the same
100 ms tick.

Ticking: `RegisterGameTickListener(handler, ms, initialDelayOffsetMs)` returns 0 and registers
nothing if `Dimensions.ShouldNotTick(Pos, Api)`; otherwise it registers with the event system
and records the id in `TickHandlers`. `RegisterDelayedCallback` records into
`CallbackHandlers`.

Teardown: `OnBlockRemoved` (block replaced or broken) unregisters all tick listeners and
callbacks and calls behaviours. `OnBlockUnloaded` (chunk unload) does the same. Removal goes
through `ServerWorldMap.RemoveBlockEntity`, which removes from the chunk first and then calls
`OnBlockRemoved`.

Breaking: `Block.SpawnDropsAndRemoveBlock` calls `be.OnBlockBroken(byPlayer)` before drops,
then `SetBlock(0)` triggers `OnBlockRemoved`. So a broken block entity sees `OnBlockBroken`
then `OnBlockRemoved`; a block entity replaced by `SetBlock` sees only `OnBlockRemoved`.

`OnPlacementBySchematic(api, ba, pos, replaceBlocks, centerrockblockid, layerBlock,
resolveImports)` sets `Pos` and forwards to behaviours; schematic placement uses it instead of
`OnBlockPlaced`.

### What this means for F&F

- Anything an F&F block entity sets up per placement belongs in `OnBlockPlaced` (with a null
  `byItemStack` tolerated) or, if it must also run on load, in `Initialize`. Setting state only
  in `OnBlockPlaced` loses it for blocks placed by schematic.
- `BlockEntitySapling.OnBlockPlaced(null)` (used by the lumberjack's `SetBlock` replant)
  correctly starts a sapling at the sapling stage; see file 08.

---

## 8. Neighbour updates

`ServerMain.TriggerNeighbourBlocksUpdate(pos)`:

- If the fluid at `pos` is a liquid, it gets `OnNeighbourBlockChange` itself.
- Each of the six faces: `OnNeighbourBlockChange(world, neighbourPos, pos)` on the solid
  block there, then `UpdateLiquid`, and for the face above, if not fully solid, liquid updates
  on its four horizontal neighbours.

`Block.OnNeighbourBlockChange` base only walks behaviours. Plants
(`BlockRequireFertileGround.OnNeighbourBlockChange`) re-test `CanPlantStay` (fertility of the
block below > 0) and `BreakBlock(pos, null)` themselves if it fails, with full drops.
`UnstableFalling` and `UnstableRock` behaviours react here too.

Sources of neighbour updates: the player break path (direct), `BreakBlock` (queued), and
`MarkBlockModified` (queued, calls `OnNeighbourBlockChange(pos, pos)` on the block itself).
`SetBlock` and `ExchangeBlock` do not trigger one.

### What this means for F&F

- After any `SetBlock` that a neighbour should notice (removing support from sand or gravel,
  pulling the soil from under a plant, placing water), call
  `ba.TriggerNeighbourBlockUpdate(pos)`. The forager already does this after its bush swap
  (`AiTaskVillagerForager.cs:134`); the clearing pass (`VillageRegistry.Building.cs:404`) and
  the farmer's swaps do not.
- Because `BreakBlock`'s update is queued and capped at 500 per 100 ms tick, a job that breaks
  many blocks in one tick sees the world before the cascade runs.

---

## 9. Ledger cross-check

Items in HANDOFF.md that touch blocks, breaking and block entities. The worktree is at commit
`425f073`, which already contains fixes for some of these; that is noted.

- **B4 (gate on one block, yield from another)**: the engine facts in the ledger are right.
  Fixed in this worktree: `AiTaskVillagerWorkings.cs:304` gates on `source`, and
  `AiTaskVillagerMiner.cs:204` asks the seam ore's own tier. **Missing:** the gate is tier
  only. `CollectibleObject.OnBlockBreaking` also requires a mining speed for the material, so a
  copper axe or saw still mines granite and ore in F&F (section 5b).
- **B5 (digger and forager never wear a tool)**: confirmed against the engine at the time;
  fixed here (`BreakAndCarry` gates at `:995` and wears at `:1012`). Note the gate will rarely
  bite for these jobs because shovels and knives are tier 0 and so are the blocks they take.
- **B11 to B13, "tallgrass branch is dead"**: confirmed. `tallgrass.json` drops `drygrass`
  only with `tool: "knife"` or `tool: "scythe"`, and
  `BlockDropItemStack.ToRandomItemstackForPlayer` returns null for any tool-gated drop when
  `byPlayer == null`.
- **B13 (`IsCuttable` accepts Plant and Soil)**: confirmed and wider than stated. Because
  `Stone` is also the default material, the list of player-built blocks a quarry will cut
  includes daub, mossy and lichen cobble and brick, aged and cracked stone bricks, quartz
  blocks and the workbench (section 4).
- **E5 (clearing pass destroys placed logs)**: confirmed, still present at
  `VillageRegistry.Building.cs:447-451`. The unsettled questions can be closed from JSON:
  `plant/bamboo.json` has `type` states `grown` and `placed`, so `bamboo-placed-*` is a
  player-placeable block that starts with `bamboo` (bamboo fences are `fencebamboo` and stacked
  bamboo is `stackedbamboo`, neither matches). Survival blocks with `replaceable >= 6000`
  declared directly: snowlayer 6100, tallgrass 6000, tallfern 6500, lichen and hanginglichen
  6000, wildvine and wildvine-static 6000, waterlilies 6001, pumpkin motherplant 6001,
  glowworms 7000, devastation growth 6000, fire 6001, saltpeter 6001, sand-layered 6001,
  loosestones, looseboulders, looseflints, looseores and loosestick 6500, knappingsurface 6500,
  and the liquids (lava 9000, water types 9500, filtered by `IsLiquid` first). So the fallback
  also deletes loose ores and boulders without drops, and `SetBlock(0)` there gives no drops
  and no neighbour update (section 5f).
- **Bug class 1 and B6 to B9**: not engine questions.

### CLAUDE.md engine notes the code contradicts or qualifies

- "`BreakBlock(pos, null, 0f)` suppresses drops and already triggers the neighbour update."
  Half right. It zeroes every JSON drop table (`offset + 0 * (...)`), but drops spawned by
  `BlockEntity.OnBlockBroken` (containers and 36 other classes) and by `GetDrops` overrides that
  ignore the multiplier still appear. The neighbour update is real but queued, drained every
  100 ms, 500 per drain.
- "Tool gates are load-bearing... must ask `ToolIsGoodEnough`." Right in spirit; the engine
  gate is tier plus mining-speed-for-material (section 5b).
- Bug class 10 (`EnumBlockMaterial`): right, and the default value is `Stone` for any block
  JSON without `blockmaterial` (44 survival files).

### Engine facts not yet in CLAUDE.md or the ledger

1. `SetBlock` deletes a block entity's contents without dropping them; `BreakBlock` drops them;
   `ExchangeBlock` keeps the block entity.
2. No break done through an accessor fires `Event.BreakBlock` or `Event.DidBreakBlock`, and none
   checks land claims.
3. There is no world-config drop multiplier. `toolDurability` rescales `Durability` at load for
   every collectible with a `tool`.
4. Shovels, knives, hoes, scythes and shears have tool tier 0.
5. `CodeWithVariant` rebuilds from `FirstCodePart()` and can silently resolve to a different
   block when the base code has a dash.
6. Vanilla structure placement picks one rock per structure from `IMapChunk.TopRockIdMap` at
   the schematic's centre column.
7. A mod's own `config/remaps.json` is merged and applied once per world.

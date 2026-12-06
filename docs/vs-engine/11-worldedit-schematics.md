# 11. BlockSchematic, WorldEdit export, and vanilla structure placement

How a schematic file is laid out, how the engine packs, loads, rotates and places it, how block
entities and entities inside it are restored, how vanilla swaps granite for the local rock, and
exactly what the WorldEdit commands do. Read from the decompiled 1.22.7
`Vintagestory.API.Common.BlockSchematic`, `Vintagestory.ServerMods.BlockSchematicStructure`,
`WorldGenStructure`, `WorldGenStructuresConfigBase`, `GenStructures` (VSEssentials), the WorldEdit
classes in VSCreativeMod, and `assets/survival/worldgen/structures.json`.

The short version:

- A schematic never contains air. Export skips it, so every size and offset is measured over the
  non-air blocks, not over the box that was marked.
- `BlockIds` are keys into the file's own `BlockCodes`. Those keys are the exporting world's block
  ids, and after `TransformWhilePacked` they are **this** world's ids, written into the same
  dictionary.
- `TransformWhilePacked` always repacks to the minimum corner of what it holds, so the rotation
  origin argument only matters for entities.
- `PlaceEntitiesAndBlockEntities` restores chest contents and **spawns every entity in the file**,
  every time it is called.
- `meta-filler` and `meta-pathway` blocks mean "make this air" when meta replacement is on.
- `/we start` and `/we end` mark the player's feet position, and export is end-exclusive after a
  ceiling. Standing on the ground when marking the start leaves the ground out; `/we mark` with
  integer coordinates is inclusive on both corners.

---

## 1. The file format

`BlockSchematic` is `[JsonObject(MemberSerialization.OptIn)]`. These are the `[JsonProperty]`
fields, which is everything written to and read from disk:

| Field | Type | Meaning |
|---|---|---|
| `GameVersion` | string | set to `"1.22.7"` by the constructor; used by `Remap()` |
| `SizeX`, `SizeY`, `SizeZ` | int | extent of the packed blocks, `max offset + 1` per axis |
| `BlockCodes` | `Dictionary<int, AssetLocation>` | key to block code |
| `ItemCodes` | `Dictionary<int, AssetLocation>` | item id to code, filled by block entities and entities that store items |
| `Indices` | `List<uint>` | packed position per block entry |
| `BlockIds` | `List<int>` | key into `BlockCodes`, parallel to `Indices` |
| `DecorIndices` | `List<uint>` | packed position per decor |
| `DecorIds` | `List<long>` | `(faceAndSubPosition << 24) + key` |
| `BlockEntities` | `Dictionary<uint, string>` | packed position to Ascii85 of a `TreeAttribute` |
| `Entities` | `List<string>` | Ascii85 of class name plus `Entity.ToBytes` |
| `ReplaceMode` | `EnumReplaceMode` | default `ReplaceAllNoAir` |
| `EntranceRotation` | int | default -1; rotated along with the blocks if set |
| `OriginalPos` | BlockPos | the `start` passed to `AddArea` |

**Fields the brief asked about that do not exist in 1.22.7:** `PackIncludingAir`,
`PathwayBlocks` and `OnPlaceBlockFunc` were not found anywhere in the decompiled assemblies. The
pathway data is computed, not stored: `LoadMetaInformationAndValidate` fills the non-serialised
`PathwayStarts`, `PathwayOffsets`, `PathwaySides`, `UndergroundCheckPositions` and
`AbovegroundCheckPositions` from meta blocks in the grid. The only placement hook is the
overridable set `PlaceReplaceAll`, `PlaceReplaceable`, `PlaceReplaceAllNoAir`,
`PlaceReplaceOnlyAir` (protected virtual, signature `PlaceBlockDelegate`).

**Position packing.** `(y << 20) | (z << 10) | x`, ten bits each, unpacked with `& 0x3FF`
(`PosBitMask = 1023`). `Pack` refuses any area with an offset of 1024 or more on any axis
("Export format does not support areas larger than 1024 blocks", returns false), and
`WorldEditWorkspace.ImportArea` refuses a file with any size of 1024 or more.

**A position with both a solid block and a fluid gets two entries** in `Indices`/`BlockIds`, solid
first, fluid second, at the same packed index (`Pack`). A position whose solid and fluid ids are
the same is stored as fluid only (`AddArea`: `if (num2 == num) num = 0`).

**Non-serialised working state**: `BlocksUnpacked`, `FluidsLayerUnpacked`, `BlockEntitiesUnpacked`,
`EntitiesUnpacked`, `DecorsUnpacked`, `PackedOffset`, `Connectors`, `OmitLiquids`. And the statics
`FillerBlockId`, `PathwayBlockId`, `UndergroundBlockId`, `AbovegroundBlockId`, `ConnectorBlockId`,
which `GenStructures.InitSpecialBlocks` sets from `meta-filler`, `meta-pathway`,
`meta-underground`, `meta-aboveground`, `meta-connector`. It runs from the `InitWorldGenerator`
handlers for `"standard"` and `"superflat"`, so it is set before `RunGame`. `BlockRemaps` and
`ItemRemaps` are statics filled by `ServerSystemRemapperAssistant.OnFinalizeAssets`; they are null
before that, and `Remap()` iterates them without a null check.

### What this means for F&F

`BuildingCatalogue` loads at `EnumServerRunPhase.RunGame`
(`src/Build/BuildingCatalogue.cs:348`), after both the meta block ids and the remap tables exist,
so `Init` and `IsFillerOrPath` are safe there. Loading any earlier would NRE in `Remap()`.

---

## 2. Packing: AddArea and Pack

**`AddArea(world, blockAccess, start, end)`** builds the min and max corners, then loops
`for x = min.X; x < max.X` (and the same for Y and Z). **The max corner is exclusive.** For each
position it reads the solid (layer 1) and fluid (layer 2) ids and **skips the position when both
are 0**. Air is never stored. It encodes any block entity with `ToTreeAttributes` (initialising it
first if `Api` is null) and calls `OnStoreCollectibleMappings(BlockCodes, ItemCodes)` so the block
entity can record the codes of what it holds. It copies decor with `GetSubDecors`. Then it adds
**every non-player entity** in the cuboid (`world.GetEntitiesInsideCuboid(start, end, e => !(e is
EntityPlayer))`): animals, dropped items, armour stands, other mods' NPCs.

**`Pack(world, startPos)`** clears the packed lists, computes the minimum X, Y, Z over
`BlocksUnpacked` keys, and writes each block relative to that minimum. `BlockCodes[id] =
world.BlockAccessor.GetBlock(id).Code` uses the **world block id as the key**. Sizes are the max
offset plus 1. Block entities and decor are written relative to the same minimum. Entities get
`WillExport(startPos)` / `DidImportOrExport(startPos)` around serialisation. `PackedOffset` records
how far the minimum is from `startPos`. Then all the unpacked dictionaries are cleared.

So the packed origin is the minimum corner of the non-air blocks. Marking one block too low, in
air, changes nothing. Marking one block too low into dirt adds a dirt course.

### What this means for F&F

`BlockIds` really are keys into `BlockCodes`, and `BuildingCatalogue.Cost` resolves every key
through the code, which is right (`BuildingCatalogue.cs:497-509`). The keys happen to be the
exporting world's block ids; they are not guaranteed to mean anything in another world, which is
the reason the code route is needed.

---

## 3. Loading: LoadFromFile, LoadFromString, Init, validation

`LoadFromFile(path, ref error)`: appends `.json` if the bare path does not exist and the `.json`
one does, reads the text, `JsonConvert.DeserializeObject<BlockSchematic>`. `LoadFromString` is
only the deserialise. Both catch exceptions into `error` and return null.

Because the class is opt-in and nothing is required, **any JSON object deserialises into an empty
schematic without an error**. A JSON array or a bare value throws inside the try and comes back as
null with an error message.

`Init(blockAccessor)` only calls `Remap()`: for each remap set whose version key is newer than the
file's `GameVersion`, rewrite matching `BlockCodes` and `ItemCodes` paths. It does not resolve
anything. (`BlockSchematicStructure.Init` additionally resolves every block into a `blocksByPos`
grid and picks the replace handler.)

`LoadMetaInformationAndValidate(ba, world, name)`: resolves every block key; codes that do not
resolve are logged once as "uses blocks that could no longer be found. These will turn into air
blocks!", same for items ("unknown items"). It collects the underground and aboveground check
positions, and groups `meta-pathway` blocks into connected paths.

**Missing codes at placement.** `Place` does `blockAccessor.GetBlock(code)`; null means
`continue`, so the block is simply not placed. `TransformWhilePacked` drops a block whose code does
not resolve and removes any block entity at that index.

### What this means for F&F

`LoadOne` calls `Init` then `LoadMetaInformationAndValidate` and catches both
(`BuildingCatalogue.cs:449-457`), so a missing code produces the engine's warning in the log and
the block quietly drops out of the layout. The E6 point about stray JSON files is confirmed by
the engine side: an object that is not a schematic loads as an empty schematic.

---

## 4. TransformWhilePacked

```
TransformWhilePacked(world, EnumOrigin aroundOrigin, int angle, EnumAxis? flipAxis = null)
```

1. Clears every unpacked dictionary. `angle = GameMath.Mod(angle, 360)`. **If the angle is 0 it
   returns here, before the flip code runs**, so a flip with angle 0 does nothing.
2. Rotates `EntranceRotation` if it is set.
3. For each block entry: resolves the code (missing: drop it and its block entity), applies the
   flip to the coordinate (`SizeX - x` and so on) and to the code (`GetHorizontallyFlippedBlockCode`
   / `GetVerticallyFlippedBlockCode`), then asks `GetRotatedBlockCode(angle)`. If the rotated code
   does not resolve it logs "Unable to rotate block" and keeps the unrotated block. The new
   position comes from `GetRotatedPos`. Fluids go to `FluidsLayerUnpacked`, solids to
   `BlocksUnpacked`, keyed by the block's **world id in this world**.
4. Decor: same, plus the decor face is rotated with `GetHorizontalRotated(angle)`.
5. Block entities: position transformed the same way, then a fresh block entity of the target
   block's class is created; if it implements `IRotatable`, `OnTransformed(world, tree, angle,
   BlockCodes, ItemCodes, flipAxis)` rewrites its stored state (facing, mesh angle). The tree gets
   `blockCode` set to the rotated block's code and is re-encoded. It reads
   `BlocksUnpacked[rotatedPos]` with an indexer, so a block entity whose block was dropped or is a
   fluid would throw `KeyNotFoundException`.
6. Entities: positions rotated about the schematic centre (or the start corner for
   `EnumOrigin.StartPos`), yaw reduced by the angle.
7. `Pack(world, new BlockPos(1024, 1024, 1024), skipImportExportForEntities: true)`.

**Rotation direction.** `GetRotatedPos` for 90 maps `(x, z)` to `(-z, x)`. With +X east and +Z
south, that turns east into south: clockwise seen from above. Blocks agree:
`BlockBehaviorHorizontalOrientable.GetRotatedBlockCode` computes
`HORIZONTALS_ANGLEORDER[(HorizontalAngleIndex - angle / 90) mod 4]` over `[east, north, west,
south]`, which turns north into east for 90. Decor faces use `BlockFacing.GetHorizontalRotated`,
`HORIZONTALS[(index + angle / 90) mod 4]` over `[north, east, south, west]`, also clockwise. Only
multiples of 90 move positions (`GetRotatedPos` has cases for 90, 180, 270 only).

**How it repacks.** The start position of 1024 means negative rotated coordinates still pass the
1024 check, and `Pack` normalises to the minimum, so the result always sits at its own corner.
Rotating about the centre or about the corner differs only by a translation, which the repack
removes. **For blocks, `aroundOrigin` makes no difference.** It only changes entity positions and
`PackedOffset`.

**Two edge cases read from the code, not tested in game.**

- The minimum is taken over `BlocksUnpacked` only, and after a transform fluids are not in it. A
  fluid lying strictly outside the bounding box of the solid blocks on some axis would get a
  negative offset, and `(uint)` of a negative int in `Indices` is garbage. A water block below the
  lowest solid course would do it.
- `BlockCodes` is not cleared by `Pack`. After a transform it holds the file's original keys
  (exporter ids) and this world's ids side by side, and a this-world id that equals an exporter id
  overwrites that entry. Block entries are all rewritten, so the blocks are fine. Block entity
  contents that were stored as exporter ids (a chest holding a block) are resolved later through
  the same dictionary by `OnLoadCollectibleMappings`, and could come back as the wrong block.
  Vanilla has the same exposure, since `BlockSchematicStructure.Unpack(api, orientation)` rotates
  structures this way.

### What this means for F&F

`BuildingPlan.Build` (`src/Build/BuildingCatalogue.cs:207-276`) does
`ClonePacked`, `Init`, `TransformWhilePacked(world, EnumOrigin.MiddleCenter, slot * 90)`. The
CLAUDE.md note "do not re-normalise offsets afterwards" is correct, for the reason the code
comment gives: the layout filters out air, meta and filler, so its own minimum can differ from the
packed one, and the fittings are placed from the packed data. `MiddleCenter` versus `BottomCenter`
(vanilla uses `BottomCenter`) is irrelevant for blocks.

Schematics should keep fluids inside the footprint of their solid blocks.

---

## 5. Placing

### EnumReplaceMode, exactly

`EnumReplaceMode { Replaceable, ReplaceAll, ReplaceAllNoAir, ReplaceOnlyAir }`. The per-block
handlers in `BlockSchematic`:

| Mode | Places the schematic block when | Notes |
|---|---|---|
| `ReplaceAll` | always | `Place` first sets **every position of the SizeX x SizeY x SizeZ box to air** with `SetBlock(0)`, then places. This is the only mode that clears |
| `Replaceable` | the block is a fluid, or `GetBlock(pos, 4).Replaceable > newBlock.Replaceable` | i.e. only over things softer than itself |
| `ReplaceAllNoAir` (the default) | `newBlock.BlockId != 0` | overwrites whatever is there, never writes air (and the file has no air anyway) |
| `ReplaceOnlyAir` | `GetMostSolidBlock(pos).BlockId == 0` | |

All four write the solid layer (1) or the fluid layer (2) according to `newBlock.ForFluidsLayer`,
and all four write **air (`empty`, 0) instead of the block when `replaceMeta` is true and the
block is `meta-filler` or `meta-pathway`** (`IsFillerOrPath`). `meta-underground` and
`meta-aboveground` are skipped entirely when `replaceMetaBlocks` is true (`Place`).

### Place

`Place(ba, world, startPos, replaceMetaBlocks = true)` uses the file's `ReplaceMode`, then
`PlaceDecors`. `Place(ba, world, startPos, mode, replaceMetaBlocks)` walks `Indices`, skips
unresolved codes and the two check-position metas, checks `IsValidPos`, calls the handler, and
schedules light only for a worldgen accessor. Then, **unless the accessor is
`IBlockAccessorRevertable`**, it calls `PlaceEntitiesAndBlockEntities`. It returns the sum of the
handler results, which counts calls that wrote, not blocks that landed: with the relaxed accessor a
write into an unloaded chunk still counts 1.

### PlaceEntitiesAndBlockEntities

```
PlaceEntitiesAndBlockEntities(ba, world, startPos, blockCodes, itemCodes,
    replaceBlockEntities = false, replaceBlocks = null, centerrockblockid = 0,
    layerBlockForBlockEntities = null, resolveImports = true)
```

For each stored block entity:

1. Skip if `!IsValidPos`.
2. `be = ba.GetBlockEntity(pos)`. Only a **worldgen** accessor spawns a missing one. With the
   relaxed accessor the block entity must already exist, which it does if the block was placed
   with `SetBlock` (`Block.OnBlockPlaced` spawns it). In an unloaded chunk it is null and the
   entry is skipped without a word.
3. Unless `replaceBlockEntities`, skip with a warning if the block's `EntityClass` does not match
   the existing entity's class ("Probably overlapping ruins").
4. Compare the stored `blockCode` with the block there by **class only**; remap through
   `BlockRemaps` if needed; skip with a warning on mismatch.
5. Overwrite `posx/posy/posz`, `FromTreeAttributes`, then
   `OnLoadCollectibleMappings(world, blockCodes, itemCodes, schematicSeed, resolveImports)`, then
   `OnPlacementBySchematic(sapi, ba, pos, replaceBlocks, centerrockblockid, layerBlock,
   resolveImports)`, then `MarkDirty()` unless worldgen.

For a container, `BlockEntityContainer.OnLoadCollectibleMappings` restores the inventory, so
**whatever was in a chest at export is in it again at every placement**.
`BlockEntityGenericTypedContainer.OnPlacementBySchematic` only resets per-player inventories.

Then, unless the accessor is a mini-dimension, **every stored entity is recreated and spawned**
(`world.SpawnEntity`), with an `importOffset` watched attribute, and its own
`OnLoadCollectibleMappings`. A failure is logged and skipped. Nothing is returned.

### OnPlacementBySchematic and OnLoadCollectibleMappings

Base `BlockEntity.OnPlacementBySchematic` sets `Pos` and forwards to behaviours. Classes that
override it in 1.22.7 include `BlockEntityGenericTypedContainer`, `BlockEntityMicroBlock`,
`BlockEntityBlockRandomizer`, `BlockEntityWorldgenHook`, `BlockEntityBeeHiveKiln`, and behaviours
`BEBehaviorShapeFromAttributes`, `BEBehaviorRockRubbleFromAttributes`, `BEBehaviorMPBase`,
`BEBehaviorControlPointLampNode`, `BEBehaviorElevatorControl`. `replaceBlocks` and
`centerrockblockid` reach them, which is how chiselled blocks and rubble follow the rock remap.

### What this means for F&F

F&F does not call `Place`. `PlaceSlice` writes blocks one at a time from its own layout
(`src/Village/VillageRegistry.Building.cs:327-347`) and `Finish` calls `PlaceDecors` and
`PlaceEntitiesAndBlockEntities` on the turned schematic (`:484-488`). Consequences:

- The file's `ReplaceMode` is ignored; F&F behaves like `ReplaceAllNoAir` (overwrite anything).
- `meta-filler` and `meta-pathway` are dropped from the layout (`BuildingCatalogue.cs:259`,
  `:517`). In the engine they mean "make this air". Honouring them would give blueprint authors a
  way to say "clear this space" (doorways cut into a slope, room interiors) instead of the
  growth-only `ClearFootprint`.
- **Every non-player entity in an exported file is spawned again at every `Finish`.** A schematic
  exported with a chicken, a dropped stick or an item on a shelf mints one per house. And a chest
  exported with anything in it fills again per house. Both are free-resource loops (bug class 3)
  that live in the data, not the code. The WorldEdit export message reports the entity count
  ("N blocks and M Entities exported"), which should be 0. `Finish` could also clear `Entities`
  and empty container trees on its clone before placing.
- `PlaceEntitiesAndBlockEntities` with the relaxed accessor fails silently per block entity when a
  chunk is missing, which compounds E3.

---

## 6. Vanilla structure placement and the rock remap

### The table

`assets/survival/worldgen/structures.json`, key `rocktypeRemapGroups`, has two groups:

- `"standard"`, 43 entries. Every key is a granite code and every value the same code with
  `{rock}`: `cobblestone-granite` to `cobblestone-{rock}`, all the cobblestone slab and stair
  variants, `rock-granite`, **`crackedrock-granite` to `rock-{rock}`** (cracked becomes plain),
  `gravel-granite`, `sand-granite`, `stonebricks`, `agedstonebricks`, `crackedstonebricks`,
  stonebrick stairs and slabs, `polishedrockslab-*`, `rockpolished-granite`, `drystone-granite`,
  `polishedrockold-full-granite`, `polishedrockold-cobbled-granite`, `cobbleskull-granite`,
  `loosestones-granite-free`, `looseflints-granite-free`, `looseboulders-granite-free`.
- `"underground"`, 72 entries: `ore-*-<rock>` to `ore-*-{rock}` for every rock type (wildcard
  keys), the stalagmite sections, plus the same masonry list.

Structures opt in per entry with `"rockTypeRemapGroup"` (16 of the 27 structure entries in that
file do); a structure can also carry its own `RockTypeRemaps`.

### How it is resolved

`WorldGenStructuresConfigBase.ResolveRockTypeRemaps` builds
`Dictionary<int sourceBlockId, Dictionary<int rockBlockId, int targetBlockId>>`. For a plain key,
for every rock in the rock strata config it replaces `{rock}` in the value path with the rock
block's last code part, and maps that rock's block id to the target. It also maps
`ore-quartz-<rock>` to the same target. A key containing `*` is expanded with
`World.SearchBlocks` and mapped with `CodeWithVariant("rock", ...)`. So the remap is keyed by
**the rock block found at the site**, and a site whose rock is not a strata rock gets no remap.

### How it is applied

- `PlaceRespectingBlockLayers` (surface structures): reads `TopRockIdMap` at the **centre column**
  and uses that one rock for the remap of every block (`replaceBlocks[block.Id][num4]`) and for
  block entity code remapping (`resolveReplaceRemapsForBlockEntities` builds
  `BlockCodesTmpForRemap`). Separately, blocks listed in `replacewithblocklayers` are swapped per
  column for the climate's soil layers using that column's own top rock.
- `PlaceReplacingBlocks` (underground): samples up to 10 random positions inside the volume for a
  block with `BlockMaterial == Stone` and uses it, else `TopRockIdMap` at the centre.

### What this means for F&F

`MaterialRemap` (`src/Build/MaterialRemap.cs`) is a broader mechanism than vanilla's: it swaps any
block whose `rock` variant is `granite` (and `wood` is `oak`) through `CodeWithVariant`, where
vanilla swaps only the 43 listed codes. Two differences worth knowing. Vanilla turns
`crackedrock-granite` into plain rock; F&F would give `crackedrock-<local>`. And vanilla never
remaps a block it does not list, so a granite block outside the table stays granite in a vanilla
ruin and becomes local in an F&F house. Neither is wrong; both are choices. The rock F&F picks
comes from `TopRockIdMap` at the cairn (`VillageRegistry.CairnFor`), which is the same source
vanilla uses for surface ruins.

---

## 7. WorldEdit, as registered in VSCreativeMod

All `/we` subcommands sit under `ChatCommands.GetOrCreate("we")` with
`RequiresPrivilege("worldedit")` and the precondition `loadWorkSpace`, which calls
`CanUseWorldEdit`: **the player must be in creative mode** ("Only available in creative mode.")
and hold the `worldedit` privilege.

| Command | Alias | Does |
|---|---|---|
| `/we on`, `/we off` | | turns the tool mode (`workspace.ToolsEnabled`) on or off. Not needed for the commands below |
| `/we start` | `s`, `1` | `workspace.SetStartPos(args.Caller.Pos)` |
| `/we end` | `e`, `2` | `workspace.SetEndPos(args.Caller.Pos)` |
| `/we select x1 y1 z1 x2 y2 z2` | `mark` | sets both corners from world positions |
| `/we resize <dir> [n]`, grow etc. | `res` | moves one face of the selection |
| `/we export <name> [c]` | `exp` | `ExportArea` to the server's `WorldEdit` folder |
| `/we export-client <name> [c]` | `expc` | sends the JSON to the client instead |
| `/we import <name> [origin]` | `imp` | revertable paste |
| `/we importl <name> [origin]` | `impl` | paste through `World.BlockAccessor`, not revertable |
| `/we import-rotation <angle>` | `impr` | -270 to 270 in steps of 90 |
| `/we resolve-meta [on/off]` | `rm` | whether imports replace meta blocks |

**`ms`, `me`, `mex` and friends** exist only inside `if (sapi.World.Config.GetBool("legacywecommands"))`.
CLAUDE.md is right.

**Where the marks come from.** `args.Caller.Pos` is the caller's position as a `Vec3d`: the
player's feet, not the block they look at. `UpdateSelection` then sets
`StartMarker = (int)min(exact)` per axis and `EndMarker = (int)Math.Ceiling(max(exact))` per axis,
clamped inside the map. It takes the min and max of the two marks, so the order of start and end
does not matter. Export calls `CopyArea(StartMarker, EndMarker)`, which is `AddArea` (max
exclusive) then `Pack`.

What that means in blocks, for a player standing on a floor:

- Horizontally, the block you stand in is included at both corners (floor at the start, ceiling
  of a fractional coordinate at the end covers it). An exactly integer X or Z at the end would
  exclude that column; rare when walking.
- Vertically, feet on a surface are at an integer Y. The start corner's Y is that integer, so
  **the block you are standing on is not included**; the first row exported is the one your feet
  are in. The end corner's ceiling of an integer is the same integer and is excluded, so the top
  row exported is the one **below** your feet. Stand on top of the roof to include the roof.
- So a building whose floor course is laid on the ground is exported without the ground, which is
  what F&F wants. A floor course sunk into the ground, level with the surrounding terrain, is left
  out unless the start is marked from one block lower.

`/we select` (`handleMark`) adds 0.5 to a near-integer X (and to all three axes in that case) and
always 0.5 to Y, so integer coordinates give `floor(x + 0.5) = x` for the start and
`ceil(x2 + 0.5) = x2 + 1` for the end, which with the exclusive loop **includes both corners**.
The `c` option of `export` copies a ready-made `/we mark =x =y =z =x2 =y2 =z2` line to the
clipboard for repeating an export exactly.

**Where the file goes.** `WorldEdit.StartServerSide`: `ExportFolderPath =
sapi.GetOrCreateDataPath("WorldEdit")`; `ExportArea` saves to
`Path.Combine(ExportFolderPath, filename)`; `BlockSchematic.Save` appends `.json` if missing and
writes with `Formatting.None`. The success message is `"{blocks} blocks and {entities} Entities
exported"`, where the block count is `BlockIds.Count` and so counts a waterlogged position twice.

**Import** (`PasteBlockData`) clones, `TransformWhilePacked(world, origin, ImportAngle, flip Y if
set)`, `Init`, `Place(..., mode)` where mode is the import tool's `ReplaceMode` or `ReplaceAll`,
then `PlaceDecors`. With the revertable accessor it then places block entities **from the
untransformed schematic** (`blockData`, not the rotated clone), which is a vanilla quirk: a
rotated revertable import puts chest contents at unrotated positions.

### What this means for F&F

CLAUDE.md's WorldEdit section is right, with three additions for the bench instructions: creative
mode is required; marking the start standing on the ground leaves the ground out; and the export
message's entity count must read 0, or the file will spawn those entities into every house.

---

## Ledger cross-check (section E)

**E1** (no refund when the plan is gone). Confirmed in the mod code at
`VillageRegistry.Building.cs:516-528`; no engine involvement.

**E2** (placement overwrites with no check). Confirmed from the engine side. Relaxed `SetBlock`
calls `oldBlock.OnBlockRemoved`, which removes the block entity; a container's contents are only
dropped in `BlockEntityContainer.OnBlockBroken`, which `SetBlock` never calls. So a chest under a
new wall vanishes with everything in it.

**E3** (finished on a counter). Confirmed: relaxed `SetBlock` returns nothing and silently drops
writes to a missing chunk, and `PlaceEntitiesAndBlockEntities` skips a missing block entity without
a log line. The unsettled half is answered in `04-world-and-chunks.md`: yes, possible. Engine
offers two honest counters: the list returned by a bulk accessor's `Commit()`, or a read-back.

**E4.** See `04-world-and-chunks.md`: real, but triggered at the load edge, not by a fully unloaded
column, where `GroundAt` already returns 0.

**E5** (clearing destroys player logs). Confirmed and **wider than stated**:
`assets/survival/blocktypes/plant/bamboo.json` has `variantgroups` `type: ["grown", "placed"]`, so
player bamboo is `bamboo-placed-*` and matches `StartsWith("bamboo")`. The same prefix also matches
`bamboogate-*` (`wood/fence-bamboogate.json`, `blockmaterial: "Wood"`, class
`BlockFenceGateRoughHewn`, no `entityClass`), a player's fence gate, and `bambooleaves-placed-*`.
The unsettled `Replaceable >= 6000` question, from a scan of `replaceable:` values in
`assets/survival/blocktypes` (no `replaceableByType` keys exist there): water, salt water, rapid
water, rivulet and boiling water 9500, lava 9000, glowworms 7000, tall fern, loose stones, loose
flints, loose boulders, **loose ores**, loose stick and **knapping surface** 6500, snow layer 6100,
fire, saltpeter, layered sand, the three water lily blocks and the **pumpkin mother plant** 6001,
tall grass, lichen, hanging lichen, wild vine and devastation growth 6000. Of those only the
knapping surface carries an `entityClass` (`KnappingSurface`), so the block entity guard saves it
and nothing else. A player's pumpkin vine root and surface ore nuggets are destroyed with no drop.

**E6** (stray JSON is choosable). Confirmed on the engine side: `LoadFromString` is a bare
`JsonConvert.DeserializeObject<BlockSchematic>` on an opt-in class with no required members, so
any JSON object yields an empty schematic and no error.

**E7.** Mod-only, no engine involvement.

**E8** (`Cleared` set first). Confirmed; see file 04.

**E9** (sited rotated, built unrotated). Not engine. One engine fact relevant to it:
`TransformWhilePacked` recomputes `SizeX`/`SizeZ` from the rotated blocks, so for 90 and 270 the
turned sizes are the swapped originals only because export already made the box tight.

**E10** (full refund for a 99% built site). Mod-only.

**E11** (slopes and floating canopies). Engine fact that helps: in vanilla, `meta-filler` placed in
a schematic writes air when meta replacement is on, which is the engine's own mechanism for
carving a structure into terrain.

**E12 to E16.** Mod-only, except E15: `MaterialRemap.SurveyWood` counting `log-placed-*` is the
same prefix problem as E5.

**Section E "Clean" claims.** "Rotation always works on a `ClonePacked`, so the file on disk
cannot be corrupted": confirmed, `TransformWhilePacked` mutates only the instance it is called on
and `ClonePacked` copies every list. "Does not re-normalise offsets": correct, and unnecessary since
`Pack` already normalises. "Rotation failure is honest": confirmed for exceptions, but note that a
block whose `GetRotatedBlockCode` returns an unknown code does not throw; the engine logs a
warning and keeps the unrotated variant, so a house can be turned with one block left facing the
old way.

## CLAUDE.md BlockSchematic and WorldEdit notes, checked

- "`BlockSchematic.BlockIds` are keys into that schematic's own `BlockCodes`, not world block ids."
  Confirmed for how they must be used. The numbers themselves are the exporting world's ids, and
  after `TransformWhilePacked` they are the current world's ids, sharing one dictionary.
- "`TransformWhilePacked` repacks to its own corner, so do not re-normalise offsets afterwards."
  Confirmed. The corner is the minimum over solid blocks only, which is where the fluid edge case
  in section 4 comes from.
- "The fittings come off the untouched schematic and will not follow." Qualified: `Finish` places
  fittings from the **turned** schematic (`plan.SchematicFor`), so they do follow the rotation.
  What they do not follow is any extra shift applied to the filtered layout, which is the real
  reason not to re-normalise.
- WorldEdit section: confirmed, including `legacywecommands`, caller position, `.json` appending
  and the `WorldEdit` data folder. Add the creative mode requirement and the exclusive, ceiling
  based vertical extent.

## Engine facts not yet in CLAUDE.md or the ledger

1. Export never stores air; sizes are measured over non-air blocks.
2. Export captures every non-player entity in the box, and `PlaceEntitiesAndBlockEntities` spawns
   them all again at every call. Chest contents are restored the same way.
3. `meta-filler` and `meta-pathway` place air when `replaceMeta` is true.
4. `TransformWhilePacked` with angle 0 ignores the flip.
5. Rotation by a positive angle is clockwise seen from above, for positions, orientable blocks and
   decor faces alike.
6. The rotation origin is irrelevant for blocks once repacked.
7. `Place` counts handler calls, not landed blocks.
8. `ReplaceAll` is the only mode that clears, and it clears the whole box with `SetBlock(0)`.
9. `BlockSchematic.Remap()` NREs if called before `ServerSystemRemapperAssistant.OnFinalizeAssets`.
10. Vanilla's rock remap keys on the rock block at the site (centre `TopRockIdMap` for surface
    structures), and turns cracked rock into plain rock.
11. WorldEdit requires creative mode, and `/we select` with integer coordinates is inclusive on
    both corners.

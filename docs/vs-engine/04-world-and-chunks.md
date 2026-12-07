# 04. The world, chunks, block accessors and height maps

What the engine actually does when F&F reads or writes the world, and especially what it does
when the part of the world being touched is not loaded. Everything here was read from the
decompiled 1.22.7 assemblies (VintagestoryLib, VintagestoryAPI, VSEssentials) and the game's
asset JSON. Class and method names are given so any line can be re-checked. Where a number
appears, its source is next to it. Where something could not be found, it says so.

The short version, for anyone in a hurry:

- `World.BlockAccessor` on the server is a `BlockAccessorRelaxed`. In an unloaded chunk every
  read answers air (block id 0), every write silently does nothing, and nothing anywhere tells
  you. `GetBlockOrNull`, `GetChunkAtBlockPos` and `SearchBlocks(onChunkMissing)` are the three
  calls that do tell you.
- The worldgen height map is frozen after worldgen. The rain height map is the only height map
  that follows block changes at runtime.
- A chunk column unloads roughly 9 to 12 seconds after no player's load radius covers it. A mod
  can pin columns with `LoadChunkColumn(cx, cz, keepLoaded: true)`, but the pin is not saved.
- `ChunkColumnLoaded` fires **before** the column's chunks are registered, so a handler that
  reads blocks through `World.BlockAccessor` sees air.

---

## 1. Sizes and coordinates

**Chunk.** 32 x 32 x 32 blocks. `BlockAccessorBase.chunksize = 32`, `chunksizemask = 31`,
`BlockAccessorBase.ChunkSize => 32`, and server side `MagicNum.ServerChunkSize = 32`
(`MagicNum` static constructor). In-chunk index is `(y * 32 + z) * 32 + x`
(`WorldMap.ChunkSizedIndex3D`).

**Chunk column and map chunk.** A column is every chunk at one (cx, cz). Its per-column data
(height maps, rock map, snow, mod data) lives in a `ServerMapChunk`. Chunks per column is
`chunkMapSizeY = sizey / 32` (`ServerWorldMap.Init`), so 8 for a 256 high world.

**Map region.** `ServerWorldMap.RegionSize => 32 * MagicNum.ChunkRegionSizeInChunks`, and
`ChunkRegionSizeInChunks = 16`, so a region is 512 x 512 blocks (`MagicNum.MapRegionSize =
ChunkRegionSizeInChunks * ServerChunkSize`). Climate, forest, shrub and ore maps, and the list of
generated structures, live on the region (`IMapRegion`).

**Map size.** `ServerConfig` defaults: `MapSizeX = 1024000`, `MapSizeY = 256`,
`MapSizeZ = 1024000`. At world creation `SaveGame.CreateNew` copies them, capping Y at 16384 and
X/Z at 67108864, and from then on `SaveGame.MapSizeY` is what `ServerWorldMap.Init` uses
(`ServerSystemLoadAndSaveGame`, "World size = {0} {1} {2}"). The world customise screen exposes it
as `worldHeight` (`WorldConfig`, token `"worldHeight"`), slider 128 to 512 in steps of 64 in the
normal mode (`GuiScreenWorldCustomize.updateWorldHeightSlider`). So `MapSizeY` is fixed per world
and must always be read, never assumed to be 256.

**Sea level.** `ServerMain.seaLevel = 110` by default, then for world type `"standard"`
`GenTerra.AssetsFinalize` sets it to `(int)(0.4313725490196078 * MapSizeY)` and calls
`SetSeaLevel`. At 256 that is 110. Read it from `sapi.World.SeaLevel`.

**Coordinates are never negative.** This matters for CLAUDE.md bug class 9. Every accessor
rejects a negative coordinate before it does anything (`BlockAccessorRelaxed.GetBlockId`:
`if ((posX | posY | posZ) < 0) return 0;`, same in `SetBlock`), and `WorldMap.IsValidPos` returns
false for any negative component. The map runs from 0 to `MapSizeX`, spawn defaults to the middle
(`ServerSystemLoadConfig` force-loads `ChunkMapSizeX / 2, ChunkMapSizeZ / 2`), and the negative
numbers a player sees on screen are relative to spawn (`BlockPos.ToLocalPosition` subtracts
`DefaultSpawnPosition`). So `>> 5` and `/ 32` give the same answer for every valid position. Using
the shift is harmless, but the failure the comments describe ("every village at a negative
coordinate") cannot happen.

**Dimensions.** `BlockPos.InternalY` folds the dimension in (`InternalY >= 32768` is a
mini-dimension; chunk Y is offset by `dimension * 1024` in `WalkBlocks`). F&F only uses
dimension 0 and always constructs `new BlockPos(x, y, z, 0)`, which is right.

### What this means for F&F

`Ground.InColumn` clamps to `ba.MapSizeY - 2` (`src/Core/Ground.cs:98`) rather than assuming
256, which is correct. The `>> 5` comments in `VillageRegistry.IsLoaded`
(`src/Village/VillageRegistry.cs:633-637`), `VillageRegistry.Facilities.IsChunkLoaded` and
`CairnFor` explain a bug that did not exist. Keep the shifts, fix the comments so nobody wastes
time hunting negative-coordinate bugs.

---

## 2. The block accessors

All of them derive from `BlockAccessorBase`. Factories are in `WorldAPI` (server) and
`GameMain`.

| Accessor | Got from | Reads | Writes | In an unloaded chunk |
|---|---|---|---|---|
| `BlockAccessorRelaxed` (sync on, relight on) | `sapi.World.BlockAccessor` (`ServerMain.BlockAccessor => WorldMap.RelaxedBlockAccess`) | live chunk data | immediate, sends a packet per block, relights per block | read 0 (air), write silently dropped |
| `BlockAccessorRelaxed` (your flags) | `World.GetBlockAccessor(sync, relight, strict: false)` | same | same | same |
| `BlockAccessorStrict` | `GetBlockAccessor(..., strict: true, debug)` | same | same | read 0 and a `VerboseDebug` log line; write logs `VerboseDebug` and drops. With `debug: true` both throw `AccessViolationException` |
| `BlockAccessorRelaxedBulkUpdate` | `GetBlockAccessorBulkUpdate` | live, or staged if `ReadFromStagedByDefault` | staged in a dictionary, applied by `Commit()` | staged writes for missing chunks are skipped by `Commit()` and **left out of the list it returns** |
| `BlockAccessorRevertable` | `GetBlockAccessorRevertable` | as bulk | as bulk, plus undo history | as bulk |
| `BlockAccessorPrefetch` | `GetBlockAccessorPrefetch` | only from the box last passed to `PrefetchBlocks` | as relaxed | prefetch fills air for missing chunks, see below |
| `BlockAccessorCaching` | `GetCachingBlockAccessor` | live, remembers the last two chunks | as relaxed | read 0 and `LastChunkLoaded = false`; **write throws `NullReferenceException`**, see below |
| `BlockAccessorReadLockfree` | `GetLockFreeBlockAccessor` | `GetChunkNonLocking(...).MaybeBlocks` | every write throws `NotImplementedException` | read 0 |
| `BlockAccessorWorldGen` | only inside worldgen handlers | the generating column set | into the generating chunks | logs only if `RuntimeEnv.DebugOutOfRangeBlockAccess` |

### Relaxed, the one F&F uses everywhere

`BlockAccessorRelaxed.GetBlockId(x, y, z, layer)`: negative returns 0;
`worldmap.GetChunkAtPos(...)` null returns 0; otherwise `chunk.UnpackAndReadBlock(index, layer)`.

`BlockAccessorRelaxed.SetBlock(id, pos, stack)` and `SetBlock(id, pos, layer)`: if
`worldmap.GetChunk(pos)` is null, return. No log, no exception, no return value.

`BlockAccessorRelaxed.ExchangeBlock`: same null-chunk early return. When the chunk exists it
writes the id straight into the chunk data, calls `OnExchanged` on an existing block entity, and
does **not** call `OnBlockRemoved` or `OnBlockPlaced`, so the block entity survives.

**Layers** (`BlockLayersAccess`, `ChunkData.GetBlockId`): 0 Default = the solid block, or the
fluid if the solid is air; 1 Solid; 2 Fluid; 3 FluidOrSolid = the fluid if there is one, else the
solid; 4 MostSolid = the fluid only if it has a solid side, else the solid. `GetBlock(BlockPos)`
and `GetBlock(x, y, z)` both read layer 0.

**What a successful `SetBlock` does** (`BlockAccessorBase.SetSolidBlockInternal`): writes the
id, updates the rain height map (section 3), sends the block to clients if `synchronize`,
relights if `relight`, and if the id changed: breaks all decor on the block, calls
`oldBlock.OnBlockRemoved` (which removes the old block entity, so a chest's contents are deleted,
not dropped; dropping is `BlockEntityContainer.OnBlockBroken`), then `newBlock.OnBlockPlaced`
(which spawns the new block's entity via `world.BlockAccessor.SpawnBlockEntity`). It clears the
fluid if the new block displaces liquids. It does **not** call `TriggerNeighbourBlockUpdate`.
Neighbours are not told, so cutting a block next to a pond does not make the water flow in, and
removing the block under sand does not make it fall, until something else updates them.

**`BreakBlock`** (`BlockAccessorBase.BreakBlock`): `GetBlock(pos).OnBlockBroken(...)` then
`worldmap.TriggerNeighbourBlockUpdate(pos)`. `Block.SpawnDropsAndRemoveBlock` calls the block
entity's `OnBlockBroken` (a container spills its whole inventory here whatever the multiplier
is), asks `GetDrops` with the multiplier, plays the sound, spawns particles, then removes the
block with **`world.BlockAccessor.SetBlock(0, pos)`**: the world's relaxed accessor, not the one
`BreakBlock` was called on.

**`GetBlockEntity`** (`ServerWorldMap.GetBlockEntity`): `GetChunk(position)?.GetLocalBlockEntityAtBlockPos(...)`,
so null for an unloaded chunk. `SpawnBlockEntity` and `RemoveBlockEntity` are no-ops when the chunk
is null.

### Bulk update

`SetBlock` only records a `BlockUpdate` in `StagedBlocks` (after a bounds check against
`MapSizeX/Y/Z`). `BreakBlock` only queues a `BlockBreakTask`. `Commit()`:

1. runs break tasks (skipping missing chunks),
2. writes every staged block whose chunk exists, adding it to the returned list,
3. calls `OnBlockRemoved` then `OnBlockPlaced` for changed blocks,
4. places staged decor, relights in bulk, marks chunks dirty, sends one bulk update.

A staged block whose chunk is null hits `continue` before `list.Add`, so **`Commit()` returns
exactly the blocks that landed.** That is the cheapest honest "how many went in" answer the
engine offers. Like relaxed `SetBlock`, commit does not trigger neighbour block updates.
`PostCommitCleanup(list)` exists to nudge water next to changed blocks (`FixWaterfalls`).

### Prefetch

`PrefetchBlocks(min, max)` grows an internal list with air only up to the needed count and then
overwrites it with `WalkBlocks`, which skips missing chunks. So a position in a missing chunk
keeps **whatever an earlier prefetch left in that slot**, not air. `GetBlockId` indexes the list
with no check that the position is inside the prefetched box. Only use it for a box that is fully
loaded, and only read inside that box.

### Caching

`BlockAccessorCaching.GetBlockId` keeps two chunk references, sets `LastChunkLoaded`, and calls
`chunk.MarkFresh()` on read. `SetBlock`, `SetBlock(layer)` and `ExchangeBlock` do
`chunk = worldmap.GetChunk(index); chunk.Unpack();` with no null check, so writing to a chunk that
is not loaded **throws `NullReferenceException`** instead of being a no-op. It also holds chunk
references across calls; `Begin()` resets them and must be called at the start of each batch, or
it can read a chunk that has since unloaded.

### What this means for F&F

F&F uses the relaxed `sapi.World.BlockAccessor` for everything. That is fine, but it means every
write needs a read-back or a residency check, because the accessor never reports failure. The
cheap residency checks are `ba.GetChunkAtBlockPos(pos) != null` and `ba.GetBlockOrNull(x, y, z)
!= null` (relaxed returns null for an unloaded chunk, block otherwise). Do not use the caching
accessor for writes. Consider the bulk accessor for `PlaceSlice`
(`src/Village/VillageRegistry.Building.cs:327-347`): stage the slice, `Commit()`, and advance
`site.Placed` by what came back rather than by calls made.

---

## 3. Height maps

`ServerMapChunk` carries `RainHeightMap` (ushort[1024]), `WorldGenTerrainHeightMap`
(ushort[1024]), `TopRockIdMap` (int[1024]), `SedimentaryThicknessMap`, and `YMax`.

### WorldGenTerrainHeightMap: what it holds and who writes it

`GenTerra` sets each entry to the Y of the highest solid terrain block, which over a lake is the
lakebed, and sets `RainHeightMap` to the water surface (`seaLevel - 1`) there (`GenTerra`,
`worldGenTerrainHeightMap[num13] = (ushort)num16` for solid, `rainHeightMap[...] = num16` at
`seaLevel - 1`). `GenBlockLayers` raises it under the sea for beach material. During worldgen
`BlockAccessorWorldGenUpdateHeightmap.SetBlock` keeps it in step, but only while
`CurrentIncompletePass < EnumWorldGenPass.Vegetation`. After that, nothing writes it. Every
runtime write path (`SetSolidBlockInternal`, bulk `Commit`) updates `RainHeightMap` and `YMax`
only. So the engine docs' "not updated after placing/removing blocks" is confirmed by the code.

### The two readers

```
BlockAccessorBase.GetTerrainMapheightAt(pos):
    mapChunk = GetMapChunk(pos.X / 32, pos.Z / 32)
    if (mapChunk == null || !IsValidPos(pos.X, 0, pos.Z)) return 0;
    return mapChunk.WorldGenTerrainHeightMap[(z % 32) * 32 + x % 32];

ServerWorldMap.GetTerrainGenSurfacePosY(x, z):     // exposed as WorldManager.GetSurfacePosY
    serverChunk = GetServerChunk(x / 32, 0, z / 32)   // the BOTTOM chunk of the column
    if (serverChunk == null || serverChunk.MapChunk == null) return 0;
    return MapChunk.WorldGenTerrainHeightMap[...] + 1;
```

So bug class 8 is right on both counts: the first is the ground block's own Y, the second is one
higher. Two more differences the class does not mention. `GetTerrainMapheightAt` only needs the
**map chunk**; `GetTerrainGenSurfacePosY` needs the column's chunk at Y index 0 to be in
`loadedChunks`. And `IWorldManagerAPI.GetSurfacePosY` is declared `int?` but the implementation
returns a plain int, so it is never null: 0 is the "unloaded" answer.

### When the hint is non-zero but the blocks are not there

A map chunk is put into `loadedMapChunks` by `ServerSystemSupplyChunks.GetOrCreateMapChunk` on the
chunk thread when a column starts loading or generating, and columns are generated with a ring
of partly generated neighbours (`ensurePrettyNeighbourhood`). The chunks only enter
`loadedChunks` later, in `mainThreadLoadChunkColumn`. So at the edge of the loaded area there are
columns where `GetTerrainMapheightAt` returns a real height and every `GetBlock` returns air. A
fully unloaded column (map chunk gone too, because `UnloadChunkColumns` removes both together)
returns 0.

### RainHeightMap: the one that follows the world

`BlockAccessorBase.UpdateRainHeightMap(old, new, pos, mapchunk)` runs on every runtime solid
write. Placing a non-rain-permeable block raises the entry to `max(old, y)`. Removing the block
that **is** the current top walks down (layer 3, FluidOrSolid) until it finds a non-permeable
block. Placing or removing permeable blocks (leaves, grass, most plants, many decorative blocks)
leaves it alone. It also raises `YMax`. `GetRainMapHeightAt` returns 0 for a missing map chunk.

Note that `BlockAccessorBase.GetDistanceToRainFall` returns 0 ("exposed to rain") whenever
`GetRainMapHeightAt(pos) <= pos.Y`, which includes every position in an unloaded column.

### What this means for F&F

`Ground.InColumn` (`src/Core/Ground.cs:93-137`) is the right design: hint from the worldgen map,
walk to real blocks, return -1 if nothing is found. It is correct in a fully unloaded column (hint
0, then `StandableIn` substitutes `MapSizeY / 2`, all reads air, returns -1) and correct at the
load edge (hint real, reads air, returns -1).

`VillageRegistry.Plots.GroundAt` (`src/Village/VillageRegistry.Plots.cs:604-623`) is not. It
returns 0 for a fully unloaded column (good) but returns the raw hint at the load edge
(`:622 return hint;`), which is the E4 case. Replace it with `Ground.InColumn`.

`RainHeightMap` is a better hint than the worldgen map for "highest thing standing here" on ground
a village has changed, because it follows block changes. It is the wrong answer for "where is the
soil" under trees and roofs. Use it as a hint, never as an answer, same as the other one.

`VillageRegistry.cs:547` (`AddOutlineBlock`) falls back to `GetTerrainMapheightAt + 1` when
`StandableIn` returns -1. In an unloaded column that is `0 + 1 = 1`, so an outline block at y=0.
Cosmetic, but it is the same pattern.

---

## 4. Chunk loading and unloading

### Who loads chunks

Players. `ServerSystemUnloadChunks.FindUnloadableChunkColumnCandidates` runs every 3 seconds of
server time (`accum3s >= 3f`). For every connected client it builds an octagon of columns of
radius `GetAllowedChunkRadius(client)` around the player, and calls `MarkFresh()` on each loaded
map chunk inside it. `GetAllowedChunkRadius = min(Config.MaxChunkRadius, ceil(viewDistance /
32))`, except a single-player client gets the uncapped value. `ServerConfig.MaxChunkRadius = 12`.
The fallback view distance when the client has sent none is 128 (`client.WorldData == null ? 128`).
The client's default view distance itself was not found in the server code.

The spawn column is force-loaded at startup (`ServerSystemLoadConfig`:
`AddChunkColumnToForceLoadedList` for the map centre and the default spawn).

### When they unload

`ServerMapChunk.MarkFresh()` sets `UnloadGeneration = 5`, `DoAge()` decrements it, `IsOld()` is
`UnloadGeneration <= 1`. Each 3 second pass, every loaded, fully generated, not force-loaded map
chunk is either added to the unload candidates (if old) or aged. Fresh columns are marked then
aged in the same pass, so a column in range sits at 4. Once out of range it goes 3, 2, 1 over three
passes and is unloaded on the fourth. That is 12 seconds after the last pass that saw it in range,
so between 9 and 12 seconds after the player actually left. Those numbers follow from the code; no
measurement in game.

`UnloadChunkColumns` then, per column: skips force-loaded ones, fires
`ChunkColumnUnloaded` **once** with the column's coordinates (Y = 0), and for each chunk calls
`TryUnloadChunk`: queue it for saving if dirty, remove it from `loadedChunks`, then
`RemoveEntitiesAndBlockEntities`, which despawns every non-player entity with
`EnumDespawnReason.Unload` and calls `OnBlockUnloaded` on every block entity. Finally the map chunk
is removed. Chunk unloading can be switched off server-wide with `/chunk unload false`
(`handleToggleUnload`).

Map regions unload separately (`FindUnusedMapRegions`, every 120 seconds): a region loaded for at
least 120000 ms with no loaded chunk in it is dropped, firing `MapRegionUnloaded`. While a
region is gone, `GetClimateAt` returns null for every mode except
`ForSuppliedDate_TemperatureOnly`, which returns a made-up `Temperature = 4`
(`ServerWorldMap.GetClimateAt`). CLAUDE.md has this right.

### Events, and their order

- `ChunkColumnLoaded(Vec2i, IWorldChunk[])` fires from `mainThreadLoadChunkColumn` **before** the
  loop that inserts the chunks into `server.loadedChunks`. Inside the handler,
  `World.BlockAccessor.GetBlock` on that column returns air and `GetBlockEntity` returns null.
  Read the passed `chunks` array instead, or defer the work with
  `sapi.Event.RegisterCallback(dt => ..., delayMs)`. (`EnqueueMainThreadTask` also works on the server;
  an earlier version of this page said it was client-only, and the decompile says otherwise.)
- `ChunkColumnUnloaded(Vec3i)` fires before the chunks are removed, so the column is still
  readable inside it. The automatic path fires it once per column; `IWorldManagerAPI.UnloadChunkColumn`
  fires it once **per chunk Y** with `new Vec3i(cx, i, cz)`. A handler must tolerate both.
- `BeginChunkColumnLoadChunkThread` runs on the chunk thread, not the main thread.
- `MapRegionLoaded` / `MapRegionUnloaded` for regions.
- `GameWorldSave` (section 7).

### Loading and pinning from a mod

| Call (`sapi.WorldManager`) | What it does |
|---|---|
| `LoadChunkColumn(cx, cz, keepLoaded)` | if `keepLoaded`, adds to `forceLoadedChunkColumns`; if not fully loaded, enqueues on the normal request queue |
| `LoadChunkColumnPriority(cx, cz, ChunkLoadOptions)` | same as `LoadChunkColumnFast`: honours `options.KeepLoaded`; if already fully loaded calls `options.OnLoaded` immediately, else queues on the fast queue |
| `LoadChunkColumnPriority(x1, z1, x2, z2, options)` | rectangle version; always enqueues, even if already loaded |
| `UnloadChunkColumn(cx, cz)` | removes the pin and unloads immediately (despawns entities with `Unload`, calls `OnBlockUnloaded`) |
| `BlockingLoadChunkColumn` | throws `InvalidOperationException` once `RunPhase >= RunGame`; unusable at runtime |
| `TestChunkExists`, `TestMapChunkExists`, `TestMapRegionExists` | async existence check in the database |
| `PeekChunkColumn` | generates a column off to the side for inspection, does not load it |
| `GetChunk(cx, cy, cz)`, `GetMapChunk`, `GetMapRegion` | null if not loaded |

**Can a mod keep chunks loaded? Yes, but only for the session.** `forceLoadedChunkColumns` is a
`HashSet<long>` on `ServerMain` and nothing serialises it (it appears only in `ServerMain` and
`ServerSystemUnloadChunks`). A mod that wants a village resident must re-pin on every startup and
unpin when done. Pinned columns are skipped both by `UnloadChunkColumns` and by
`FindUnloadableChunkColumnCandidates`. Their map region stays loaded too, because
`FindUnusedMapRegions` only drops a region with no loaded chunk.

Pinning keeps blocks readable and writable. Whether entities inside a pinned column keep
ticking is a separate question (entity simulation range, `MagicNum.DefaultSimulationRange = 128`);
see the entity reference, not settled here.

### What this means for F&F

The registry's daily roll runs for every village, loaded or not, and most of its bugs in section C
come from treating "not loaded" as "empty". `IsLoaded` (`VillageRegistry.cs:630-638`) checks only
the centre's chunk. A claim is up to 96 blocks wide each way, so up to 7 columns across, and edge
columns can be unloaded while the centre is loaded. Anything that writes outside the centre column
needs its own check at the write position.

Pinning a village's columns for the duration of a build or a repair is a real option and is
supported. Doing it for every village forever would defeat chunk unloading and is not.

---

## 5. Region walks: IsValidPos, WalkBlocks, SearchBlocks

**`IsValidPos`** (`WorldMap.IsValidPos`): true when no component is negative and X and Z are
inside the map (or the position is in a mini-dimension). **Y is not checked against `MapSizeY`**,
and **loaded-ness is not checked at all**. It is not a residency test. `PlaceSlice` and
`ClearFootprint` use it as their only guard (`VillageRegistry.Building.cs:340` and `:399`).

**`WalkBlocks(min, max, onBlock, centerOrder)`** (`BlockAccessorBase.WalkBlocks`): clamps each axis
to `[0, MapSize]` inclusive, collects the chunks once through `LoadChunksToCache`, which only looks
chunks up (`worldmap.GetChunk`) and never loads them. Missing chunks are skipped without any
callback. For each position it calls `onBlock` **twice when there is a fluid**: once with the fluid,
then once with the solid block (which may be air). Without fluid, once with the solid block.

**`SearchBlocks(min, max, onBlock, onChunkMissing)`**: same clamping and caching, but passes
`onChunkMissing` through, so the caller is told per missing chunk. Reads the solid layer only,
iterates X outermost, and stops when `onBlock` returns false. `SearchFluidBlocks` is the fluid
twin.

**`WalkStructures`** reads `GeneratedStructures` from map regions in range (with 256 blocks of
slack); skips missing regions.

### What this means for F&F

`ScanFacilities` (`VillageRegistry.Facilities.cs:142-180`) uses `WalkBlocks` and correctly keeps
facilities it could not see. If it ever needs to know which parts it could not see, `SearchBlocks`
with `onChunkMissing` is the drop-in. A waterlogged block arrives twice in a `WalkBlocks`
callback, fluid first; the facility recogniser should not count a fluid.

---

## 6. Safe and unsafe in an unloaded chunk

"Unloaded" here means `GetChunkAtBlockPos(pos) == null`, accessor is the relaxed
`World.BlockAccessor`.

| Call | Result | Safe to trust? |
|---|---|---|
| `GetBlock`, `GetBlockId`, `GetMostSolidBlock` | air / 0 | **No.** Indistinguishable from real air |
| `GetBlockOrNull(x, y, z)` | null | **Yes.** The honest read |
| `GetChunkAtBlockPos`, `GetChunk`, `WorldManager.GetChunk` | null | **Yes.** Residency test |
| `GetMapChunk`, `GetMapChunkAtBlockPos` | null if the map chunk is gone; **may be non-null at the load edge** | Only as "map data exists" |
| `GetTerrainMapheightAt`, `GetRainMapHeightAt` | 0 when map chunk gone; real value at the load edge | Hint only |
| `WorldManager.GetSurfacePosY` | 0 (never null) | Hint only |
| `GetBlockEntity` | null | **No** as proof of absence |
| `SetBlock` (both overloads) | nothing happens | **Unsafe**, silent |
| `ExchangeBlock` | nothing happens | Unsafe, silent |
| `BreakBlock` | breaks "air": no drops, particles spawned, `SetBlock(0)` no-op, neighbour update queued | Harmless, but reports nothing |
| `SpawnBlockEntity`, `RemoveBlockEntity` | nothing | Unsafe, silent |
| `SetDecor`, `BreakDecor` | return false | Yes, honest |
| `GetDecors`, `GetSubDecors`, `GetDecor` | null | Yes |
| `GetLightLevel` | `worldAccessor.SunBrightness`, i.e. full sun | **No** |
| `GetDistanceToRainFall` | 0 ("in the rain") | **No** |
| `WalkBlocks` | skips the chunk, no callback | No (silent gap) |
| `SearchBlocks(..., onChunkMissing)` | skips and calls `onChunkMissing` | Yes |
| `GetClimateAt` (region gone) | null, except `ForSuppliedDate_TemperatureOnly` returns 4 degrees | Null is honest; the 4 is not |
| Bulk `Commit()` | skips, omits from returned list | Yes, if you read the list |
| Caching accessor `SetBlock` | `NullReferenceException` | Loud, at least |
| `MarkBlockDirty`, `MarkBlockEntityDirty`, `TriggerNeighbourBlockUpdate` | position queued, no effect | Harmless |

---

## 7. Save format and mod data

The world is a `.vcdbs` file accessed through `SQLiteDbConnectionv2`
(`Vintagestory.Common.Database`). `ServerSystemLoadAndSaveGame.SaveGameWorld` writes player data,
dirty map regions, dirty map chunks, dirty loaded chunks, dirty generating chunks, then
`StoreSaveGame(SaveGameData)`. Unloaded dirty chunks are written by the unload system's separate
thread (`SaveDirtyUnloadedChunks`). Autosave interval is `MagicNum.ServerAutoSave = 300`
(seconds, per `/serverconfig` "Autosave interval is at {0} seconds"), minimum 15
(`MagicNum.Load`). All `MagicNum` values can be overridden by `servermagicnumbers.json`.

**`GameWorldSave` ordering.** `IServerEventAPI.GameWorldSave` adds to
`ModEventManager.OnGameWorldBeingSaved`. `CoreServerEventManager.TriggerGameWorldBeingSaved` runs
the mod manager's handlers first, then the core handler that actually saves. So data a mod stores
in its `GameWorldSave` handler is in the same save. It also fires on shutdown unless the exit is a
hard exit (`OnBeginShutdown`).

**Places a mod can keep data:**

| Where | API | Dirty-marking | Scope |
|---|---|---|---|
| Savegame | `sapi.WorldManager.SaveGame.StoreData/GetData` (`SaveGame.ModData`, a `ConcurrentDictionary<string, byte[]>`) | written with the savegame | whole world |
| Chunk | `IWorldChunk.SetModdata/GetModdata` | `WorldChunk.SetModdata` calls `MarkModified`, which on the server sets `DirtyForSaving` | one 32 cube |
| Chunk, server only | `IServerChunk.SetServerModdata/GetServerModdata` | **does not mark dirty**; call `MarkModified()` yourself | one 32 cube |
| Chunk, not saved | `IWorldChunk.LiveModData` (`Dictionary<string, object>`) | never saved | session |
| Map chunk | `IMapChunk.SetModdata/GetModdata` | `ServerMapChunk.SetModdata` calls `MarkDirty` under a lock | one column |
| Map region | `IMapRegion.SetModdata/GetModdata` | sets `DirtyForSaving` | 512 x 512; **sent to clients** in the region packet (`ServerMapRegion` `packet_MapRegion.SetModdata`) |

All of these only exist while the chunk, column or region is loaded. Writing per-chunk data for a
village means it can only be read when the chunk is resident, which is exactly when the registry
does not need it.

### What this means for F&F

The registry's JSON in `SaveGame.StoreData` (`VillageRegistry.cs:1416-1424`) is the right choice
and the ordering is safe. Per-chunk mod data would only make sense for something tied to blocks
(for example marking blocks a village placed), and even then it is unreadable while unloaded.

---

## Ledger cross-check

**Section C preamble, "Engine facts the reviewer decompiled".** Confirmed: relaxed `SetBlock`
into an unloaded chunk returns silently and `GetBlockId` answers 0. Confirmed: `WalkBlocks` skips
missing chunks and never loads them. Confirmed (asset and code): `BlockBed.OnBlockRemoved` removes
the other half with `world.BlockAccessor.SetBlock(0, pos.AddCopy(facing))`, no break event.

**C-D1** (repair in an unloaded chunk charged and lied about). Confirmed. `IsFree` reads air, so
the climb runs 0 times and the descend runs all 8; `SetBlock` at `VillageRegistry.cs:1093` is a
no-op; `GetBlockEntity` at `:1095` is null; `RepairMarkers` (`:664`) has no residency guard. Fix:
refuse unless `ba.GetChunkAtBlockPos` is non-null for every chunk the 8-block search can touch, and
after `SetBlock` read back `ba.GetBlock(pos).Id == cairn.Id` before setting `HasMarker` or keeping
the stone. Same for `PlaceStorehouse` (`:1232`, `:1268`).

**C-D2** (Remove/Abandon on an unloaded village). Confirmed: `ServerWorldMap.GetBlockEntity`
returns null when the chunk is null, so every `GetBlockEntity(pos) is X` guard is false. The engine
gives two honest options: pin the columns with `LoadChunkColumnPriority(..., new ChunkLoadOptions {
OnLoaded = ... })` and finish in the callback, or refuse with "cannot see the ground".

**C-D14** (raw `GetTerrainMapheightAt`). Confirmed, with a correction to how it fails: see E4.

**E4** (`GroundAt` falls back to the hint in an unloaded chunk). **Partly wrong about the
trigger.** In a fully unloaded column the map chunk is gone too, `GetTerrainMapheightAt` returns
0 and `GroundAt` returns 0 at `Plots.cs:609`, so siting refuses. The fallback at `:622` fires when
the map chunk is resident and the chunks are not, which happens at the edge of the loaded area
while columns load or generate (`GetOrCreateMapChunk` registers the map chunk on the chunk thread
before `mainThreadLoadChunkColumn` registers the chunks). The bug is real and the fix is the same
(use `Ground.InColumn`), but it is an edge-of-loading bug, not an every-unloaded-chunk bug.

**E3, unsettled: can a footprint corner be non-resident while the builder ticks?** Yes, it is
possible. Residency is per column and comes only from players' load octagons and force-load pins;
an entity does not keep its own column loaded, and when its column unloads it is despawned with
`Unload`. A builder standing in a loaded column next to a footprint that crosses into a column
outside every player's radius will write into a missing chunk. How often it happens in play is
not settled by reading code; the logging test the ledger proposes still applies.

**E8** (`Cleared` set before clearing). Confirmed from the engine side: reads in a missing chunk
return air, `IsGrowth(air)` is false, nothing is cut, and `site.Cleared = true` at
`Building.cs:380` latches it.

**C unsettled, bed variant group.** Settled from `assets/survival/blocktypes/wood/bed.json`:
`variantgroups` contains `{ code: "part", states: ["head", "feet"] }`. The `Recognise` test at
`Facilities.cs:96` is keyed correctly.

**C unsettled, facilities claiming player property.** Not an engine question. The engine has no
notion of who placed a bed; anything matched by fragment is matched whatever placed it.

**Bug class 8.** Confirmed in full. Add: `GetTerrainGenSurfacePosY` needs the column's bottom
chunk loaded, `GetTerrainMapheightAt` only needs the map chunk, and both answer 0 for "not loaded".

## Claims in CLAUDE.md the code contradicts or qualifies

- **Bug class 9** ("off-by-one on negative coordinates"). The premise is wrong: valid world
  coordinates are never negative (section 1). Using `>> 5` costs nothing, but no village has ever
  been on the wrong side of an axis.
- **"`BreakBlock(pos, null, 0f)` suppresses drops and already triggers the neighbour update."**
  The neighbour update is confirmed (`BlockAccessorBase.BreakBlock`). Drops are suppressed only
  where the block's `GetDrops` scales by the multiplier (the base `Block.GetDrops` does, through
  `ToRandomItemstackForPlayer`); and the block entity's `OnBlockBroken` runs regardless, so a
  container broken this way still spills its entire inventory.
- **Ground.cs header**, "comes back as zero for a chunk the server has not loaded": true when the
  map chunk is gone, not true at the load edge, where the hint is real and the blocks are not.

## Engine facts not yet in CLAUDE.md or the ledger

1. `ChunkColumnLoaded` fires before the column's chunks are in `loadedChunks`.
2. Relaxed `SetBlock` never triggers neighbour block updates; only `BreakBlock` does.
3. `GetBlockOrNull` returns null for an unloaded chunk and is the cheapest honest read.
4. Bulk `Commit()` returns only the blocks that actually landed.
5. `BlockAccessorCaching` writes throw `NullReferenceException` in an unloaded chunk.
6. `BlockAccessorPrefetch` keeps stale blocks from a previous prefetch where chunks are missing.
7. `IsValidPos` checks neither `MapSizeY` nor loaded-ness.
8. A column unloads about 9 to 12 seconds after leaving every player's radius (derived from
   `MarkFresh` = 5, `IsOld` <= 1, a 3 second pass).
9. Force-load pins (`keepLoaded`) are not persisted across restarts.
10. `IServerChunk.SetServerModdata` does not mark the chunk dirty.
11. `IMapRegion` mod data is sent to clients.
12. `GetLightLevel` reports full sun and `GetDistanceToRainFall` reports "in the rain" for
    unloaded positions.

# Vintage Story 1.22.7 engine reference

This folder is what the game actually does, read from the decompiled 1.22.7 assemblies and
the game's own asset JSON, written down so a session working on Foundries & Frontiers does
not have to decompile the same class twice. It exists to make the house rule cheap to follow:
numbers come from the game, and nobody quotes one they did not measure.

Every file cites its sources as `Class.Method` (and which assembly) or as an asset path and
key. Each section ends with a **What this means for F&F** note, and each file ends with a
**Ledger cross-check** against the December 2026 bug ledger (`docs/HANDOFF.md`) and a check
of `CLAUDE.md`'s engine notes.

Written December 2026 against `refs/` at mod version 0.14.0 (commit `425f073`). Line numbers
into `src/` are from that commit and will drift; the engine facts will not, until the game
version changes. **If the game version moves past 1.22.7, treat every file here as suspect
until re-checked.**

## How far to trust it

The code was read, not run. Where a writer inferred something rather than reading it, the
file says so. Where a doc and the decompiled code disagree, the code wins, and the doc should
be fixed. If you find a mistake here, correct it in place and say what was wrong in the
commit message; a wrong reference is worse than none.

## The files

| File | Covers |
|---|---|
| [01-mod-lifecycle-and-api.md](01-mod-lifecycle-and-api.md) | `ModSystem` call order, sides, `api.Event`, tick listeners, class registration, assets and `GetMany`, JSON patches, mod and world config, `SaveGame` data, chat commands |
| [02-blocks-and-block-entities.md](02-blocks-and-block-entities.md) | Variants and `CodeWithVariant`, remapping, `EnumBlockMaterial` (and its Stone default), breaking end to end, drops, tool tier **and** mining speed gates, durability, block entity lifecycle, neighbour updates |
| [03-entities-ai-pathfinding.md](03-entities-ai-pathfinding.md) | Entity behaviours, `Die` and `EnumDespawnReason`, `AiTaskManager` in full, what `AiTaskBase` does and does not check for you, animations, `WaypointsTraverser`, vanilla `AStar` vs the vendored pathfinder, beds and mounting |
| [04-world-and-chunks.md](04-world-and-chunks.md) | Chunks, map size, the block accessor family, what each call does in an unloaded chunk (with a safe/unsafe table), height maps, chunk load and unload, mod data on chunks |
| [05-climate-seasons-storms.md](05-climate-seasons-storms.md) | Calendar, `GetClimateAt` and every mode (including the 4 degree trap), weather, temporal storms and the world config keys, day and night |
| [06-farming-and-water.md](06-farming-and-water.md) | Farmland fertility, nutrients, moisture formula, growth and catch-up, crop death, dead crops, weeds, tilling, water and ice |
| [07-animals.md](07-animals.md) | Animal JSON, breeding (`EntityBehaviorMultiply`), generations and domestication, ownership and rope, troughs, `EntityBehaviorHarvestable` and the correct cull path |
| [08-trees-mining-quarrying.md](08-trees-mining-quarrying.md) | `ItemAxe.FindTree` and felling, saplings and growth, ores and rock tiers, drops, tool durability by material |
| [09-cooking-and-containers.md](09-cooking-and-containers.md) | Cooking pots, cooked containers and `emptiedBlockCode`, meals, crocks, perishables and rot, `NutritionProps` |
| [10-inventories-and-storage.md](10-inventories-and-storage.md) | `InventoryBase`, `ItemSlot`, slot events, containers and ground storage, persistence and sync, `EntityItem`, entity inventories, how the storehouse uses them |
| [11-worldedit-schematics.md](11-worldedit-schematics.md) | `BlockSchematic` format, packing, loading, `TransformWhilePacked`, placement and replace modes, block entity and entity restoration, `rocktypeRemapGroups`, WorldEdit commands and marks |
| [12-networking-threading-performance.md](12-networking-threading-performance.md) | Watched attributes and block entity sync, network channels, the server tick, threads, simulation range, and the performance traps a village mod walks into |
| [13-block-shapes.md](13-block-shapes.md) | What decides a placed block's size, the side flags that default to solid, what holds a block up, and the pitfalls (peat brick). Backed by the forge's block catalogue |
| [14-health-and-body-temperature.md](14-health-and-body-temperature.md) | Health regen for non-players (fast: a wound cannot be health), the `onDamaged` hook, and the body temperature sum, which does nothing for a non-player and is reproduced for villagers (E10) |

## Corrections to `CLAUDE.md`'s engine notes

The writers checked every engine note in `CLAUDE.md` against the code. These are the ones
that are wrong or incomplete. The detail and the citation are in the file named.

- **`AiTaskManager.StartNewTasks`** (03, 01): the JSON order point is right, but a task's
  `ShouldExecute` is only asked at all when its `Priority` is strictly greater than the slot
  holder's `PriorityForCancel`. Negative priorities are skipped, and there is a `shuffle`
  option. Sorting each slot by descending priority in `villager.json` removes the
  start-then-cancel problem (ledger D6).
- **`BreakBlock(pos, null, 0f)` suppresses drops** (02): only the block's drop table. Block
  entities still drop their contents on break (containers and many other classes). The
  neighbour update is queued, not immediate.
- **`BlockSchematic` fittings "come off the untouched schematic"** (11): `Finish` uses the
  turned schematic from `SchematicFor`. The rule against re-normalising offsets still holds,
  because `Pack` already normalises.
- **Asset paths are lowercased at construction** (01): only through `AssetLocation(string)`.
  `AssetLocation(domain, path)` keeps the case it is given.
- **Farm numbers** (06): the 48 hour crop death count is net (each good hour takes 0.1 back
  off); cold only kills crops that are not yet ripe; salt water inside the 9x9 water search
  kills crops the same way; animals eating a crop also make a dead crop; low moisture delays
  growth without resetting it. "Tier 0 starts at 5" holds only on very low natural soil, and
  there growth runs at 0.1 speed because the nutrient band test is strictly greater than 5.
- **Bug class 9, negative coordinates** (04): absolute world block coordinates are never
  negative in VS (the map starts at 0 and spawn is in the middle), so `/ 32` and `>> 5` agree
  for them. Keep the shift-and-mask habit anyway, because relative offsets (schematic
  offsets, distances from a centre) are negative all the time.
- **`OnCreatedFromSoil` is essential** (06): true, but it ignores the soil block you pass
  whenever you also pass existing fertility data, which matters for relaying (see below).
- Confirmed as written: the `ItemAxe` felling note (02, 08), the dead crop seed trap and the
  `ForSuppliedDate_TemperatureOnly` 4 degree trap (05, 06), the WorldEdit command notes (11),
  `GetTerrainMapheightAt` vs `GetTerrainGenSurfacePosY` (04).

## How to read the engine yourself

The five assemblies are in `refs/` (gitignored). On Corey's machine `ilspycmd` is installed
as a global dotnet tool. One type, by full name:

```powershell
& "$env:USERPROFILE\.dotnet\tools\ilspycmd.cmd" -t Vintagestory.GameContent.EntityBehaviorMultiply -r refs refs\VSEssentials.dll
```

Or decompile a whole assembly to a folder once and grep it, which is how this reference was
written (allow a minute or so per assembly):

```powershell
& "$env:USERPROFILE\.dotnet\tools\ilspycmd.cmd" -p -o "$env:TEMP\vsdecomp\VSSurvivalMod" -r refs refs\VSSurvivalMod.dll
```

Where things live: the API surface and `BlockSchematic` are in `VintagestoryAPI`; block
accessors, chunk loading, the server loop and `ModLoader` are in `VintagestoryLib`;
`AiTaskManager`, `AStar`, `EntityBehaviorHarvestable`, `EntityBehaviorMultiply` and weather
are in `VSEssentials`; farmland, crops, axes, crocks, beds and temporal storms are in
`VSSurvivalMod`; WorldEdit is in `VSCreativeMod`. Game JSON is under
`D:\Vintagestory\assets\survival` (and `game`, `creative`).

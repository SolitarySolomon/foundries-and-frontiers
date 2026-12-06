# 01. Mod lifecycle and the core API

How Vintage Story 1.22.7 loads a code mod, in what order it calls a `ModSystem`, which events
fire when and on which thread, how assets, patches, configs and save data work, and how
commands are registered. Everything here was read out of the decompiled assemblies
(`VintagestoryAPI`, `VintagestoryLib`, `VSEssentials`, `VSSurvivalMod`). Where a claim rests on
a third-party library rather than decompiled game code, it says so.

Read this before adding a `ModSystem`, an event handler, a config field or anything that
touches the save.

---

## 1. The `ModSystem` contract

`Vintagestory.API.Common.ModSystem` (VintagestoryAPI) is a plain abstract class. Every virtual
is empty except these defaults:

- `ShouldLoad(ICoreAPI api)` returns `ShouldLoad(api.Side)`, and `ShouldLoad(EnumAppSide)`
  returns `true`.
- `ExecuteOrder()` returns `0.1`.
- `StartPre`, `Start`, `AssetsLoaded`, `AssetsFinalize`, `StartClientSide`,
  `StartServerSide`, `Dispose` are empty.

`EnumAppSide` is a `[Flags]` enum: `Server = 1`, `Client = 2`, `Universal = 3`.

### How the loader orders and calls systems

`Vintagestory.Common.ModLoader.instantiateMods` collects every system from every enabled mod
and sorts them once with `list.OrderBy(system => system.ExecuteOrder())`. LINQ `OrderBy` is a
stable sort, so systems with equal `ExecuteOrder` keep their discovery order (mods sorted by
dependency in `CheckAndSortDependencies`, then each mod's own systems).

`ModLoader.RunModPhase(phase)` walks that sorted list and, for every system whose
`ShouldLoad(api)` is true, calls the phase method through `TryRunModPhase`. Two things about
`TryRunModPhase` matter:

- **Exceptions are swallowed.** Any exception other than `FormatException` is logged as
  "An exception was thrown when trying to start the mod" and the loader moves on. A system
  whose `Start` threw still gets `AssetsLoaded`, `AssetsFinalize` and so on.
- **Only the `Normal` phase (StartServerSide / StartClientSide) prunes.** A system that throws
  there is dropped from `enabledSystems`, so it is never `Dispose`d and
  `GetModSystem<T>()` no longer finds it. Every other phase leaves it in.

`ShouldLoad` is re-evaluated on every phase call, not once.

### Server order (dedicated server and the server half of single player)

From `ServerMain.Launch` and `ServerSystemModHandler`:

1. `EnterRunPhase(Initialization)` and `EnterRunPhase(Configuration)`. The mod handler fires
   `ServerRunPhase` handlers for these two, but no mod is loaded yet, so a mod can never
   observe them. `ServerSystemLoadAndSaveGame.OnBeginConfiguration` opens the save and calls
   `LoadSaveGame` here, so `SaveGameData` exists before any mod code runs.
2. `EnterRunPhase(LoadAssets)` runs `ServerSystemModHandler.OnLoadAssets`, which does, in order:
   `loader.LoadMods(...)`, then `RunModPhase(Pre)` (**StartPre**), then
   `AssetManager.AddExternalAssets` (mod assets get indexed here), then `Lang.Load`, then
   `RunModPhase(Start)` (**Start**), then `RunModPhase(AssetsLoaded)` (**AssetsLoaded**).
3. `ServerMain.FinalizeAssets` resolves entity drops, fires the obsolete `AssetsFinalizers`
   event, then `EnterRunPhase(AssetsFinalize)` runs **AssetsFinalize**.
4. `EnterRunPhase(LoadGamePre)`. Systems are visited in array order. The mod handler is index 6
   of the 33-entry `Systems` array; `ServerSystemLoadAndSaveGame` is index 28. So:
   `RunModPhase(Normal)` (**StartServerSide**), then `ServerRunPhase(LoadGamePre)` handlers,
   and only later, from index 28, `TriggerSaveGameCreated` (new worlds) and
   **`TriggerSaveGameLoaded`**. A `SaveGameLoaded` handler added in `StartServerSide` is
   therefore always in time.
5. `GameReady`, then `WorldReady` (in that order, `ServerMain` lines around 1272 and 1277), then
   worldgen startup, then `RunGame`, then server threads start.

### Client order

From `ClientSystemStartup` and `SystemModHandler` (client):

1. `PreStartMods` (**StartPre**) then `StartMods` (**Start**). In single player this happens in
   `HandleServerAssets_Initial`; in multiplayer `SystemModHandler` calls `PreStartMods`,
   `StartMods`, `ReloadExternalAssets` back to back.
2. `ReloadExternalAssets` (mod assets indexed). In single player this runs on a thread-pool
   task **after** `Start`.
3. `AfterAssetsLoaded` runs **AssetsLoaded**.
4. `HandleServerReady` runs `StartModsFully` (**StartClientSide**), then sends the join request.
5. The server answers the join with `LevelFinalize` (`ServerMain.HandleRequestJoin`), and
   `HandleLevelFinalize` calls `OnLevelFinalize` on every client system, which is where the
   client runs **AssetsFinalize**.

So on the client **AssetsFinalize runs after StartClientSide**, the reverse of the server.
Anything a client system builds in `AssetsFinalize` is not there yet in `StartClientSide`.

### Mod assets are not available in `Start` on the client

`AssetManager.TryGet(AssetLocation, ...)` throws
`"Coding error: Mods must not get assets before AssetsLoaded stage - do not load assets in a Start() method!"`
while `allAssetsLoaded` is false; that flag is set at the end of `AddExternalAssets`. On the
server `AddExternalAssets` runs before `Start`; on the client it runs after. `GetMany` does not
check the flag at all, it simply will not see mod files that are not indexed yet. Read assets in
`AssetsLoaded` or later.

### Shutdown order, and why `Dispose` comes before the final save

`ServerMain.Stop` calls `EnterRunPhase(Shutdown)`, which visits systems in array order:

1. Index 6, `ServerSystemModHandler.OnBeginShutdown`: fires `ServerRunPhase(Shutdown)` handlers,
   then `loader.Dispose()`, which runs **every mod's `Dispose`**.
2. Index 28, `ServerSystemLoadAndSaveGame.OnBeginShutdown`: calls
   `TriggerGameWorldBeingSaved()`, which fires **`GameWorldSave`** for mods, then the core save.

**On shutdown a mod's `GameWorldSave` handler runs after its own `Dispose`.** Any `Dispose`
that clears state the save handler serialises will write an empty save on every clean exit.

### What this means for F&F

- `FoundriesFrontiersMod` (`src/Core/FoundriesFrontiersMod.cs:37-76`) registers every class in
  `Start`, on both sides. That is correct: block, block entity and entity classes are resolved
  by `ModRegistryObjectTypeLoader.AssetsLoaded` (ExecuteOrder 0.2) on the server and by the
  client when packets arrive, both after `Start`.
- `FFConfig.Load(api)` in `Start` is fine: it reads a file through `LoadModConfig`, not an asset.
- `MaterialRemap.Reset()` in `StartServerSide` (`FoundriesFrontiersMod.cs:86`) runs once per
  server start, which is the right granularity for a cache keyed by block id.
- No F&F system overrides `Dispose` today. **Do not add a `Dispose` to `VillageRegistry` that
  clears `byId`**: the shutdown save in `OnGameWorldSave` (`src/Village/VillageRegistry.cs:1416`)
  runs after it and would write zero villages.
- `VillageRegistry.ExecuteOrder()` is 0.3 with the comment "Runs after the culture table is
  loaded". The culture table loads in `AssetsFinalize` (`src/Culture/CultureConfig.cs:151`),
  and on the server every `AssetsFinalize` completes before any `StartServerSide`, so the
  ordering it relies on holds regardless of the 0.3. It is harmless, not load-bearing.
- `BuildingCatalogue.StartServerSide` (`src/Build/BuildingCatalogue.cs:342-349`) defers loading
  to `ServerRunPhase(RunGame)` "because costing a schematic needs the world's block registry
  ... and that is not ready earlier". That reason is wrong: block ids are created and remapped
  inside `ModRegistryObjectTypeLoader.AssetsLoaded`, which ends with
  `TriggerOnAssetsFirstLoaded()`, the hook `ServerSystemBlockIdRemapper.RemapBlocks` listens on.
  Grid recipes load in `RecipeLoader.AssetsLoaded` at ExecuteOrder 1.0. Both are final before
  `AssetsFinalize`. Deferring to RunGame is harmless, but the comment should not be repeated as
  an engine fact.

---

## 2. Events (`api.Event`)

### How events are dispatched

Most server events go through `EventManager.Trigger<T>`, which wraps **each** delegate in its
own try/catch, logs "Mod exception during event X. Will skip to next event", and continues.
`CoreServerEventManager` runs the core handlers and the mod handlers in a fixed order per event,
for example `TriggerGameWorldBeingSaved` calls mods first and then the core save, and
`TriggerSaveGameLoaded` calls the core first and then mods.

Exceptions to the per-handler try/catch:

- `ServerRunPhase` handlers (`ServerEventAPI.OnServerStage`) are called in a bare `foreach`. An
  exception propagates into `EnterRunPhase` and can abort server start.
- Tick listeners and callbacks: see section 3.

### Events that matter to a village mod

| Event | When it fires, per the code | Thread |
|---|---|---|
| `SaveGameLoaded` | `ServerSystemLoadAndSaveGame.OnBeginModsAndConfigReady`, after every `StartServerSide`. | main |
| `SaveGameCreated` | Same place, only when `SaveGameData.IsNewWorld`. Also from `LoadSaveGame` when no save existed, but that is before mods load. | main |
| `GameWorldSave` | `ServerSystemAutoSaveGame.doAutoSave` and on shutdown (after `Dispose`). | main, server suspended |
| `ServerRunPhase(phase, h)` | Only phases the mod handler announces: Initialization, Configuration, LoadGamePre, GameReady, WorldReady, RunGame, Shutdown. **AssetsReady and AssetsFinalize are never announced**, and Initialization/Configuration happen before mods exist. A handler for a phase already passed never fires; there is no replay. | main |
| `PlayerJoin` | `ServerMain.HandleRequestJoin`, after the player entity is sent and before `LevelFinalize`. The client has not finished loading. | main |
| `PlayerNowPlaying` | `ServerMain.HandleClientLoaded`, once the client reports it has loaded. Use this for anything the player should see. | main |
| `BreakBlock` | Only from `ServerSystemBlockSimulation.TryModifyBlockInWorld`, i.e. a **player** break packet, after the mining-tier check. Any `handling` other than `PassThrough` cancels the break and the server resends the block and its block entity. `PreventSubsequent` also stops later handlers. | main |
| `DidBreakBlock`, `DidPlaceBlock` | Only from `HandleBlockPlaceOrBreak`, i.e. player packets. `DidBreakBlock` fires even when a `BreakBlock` handler refused the break, because `TryModifyBlockInWorld` still returns true. | main |
| `OnEntityDeath` | `Entity.Die` when `reason == Death`, before drops spawn. | main |
| `OnEntityDespawn` | `ServerMain.DespawnEntity`. Chunk unload passes a non-null `EntityDespawnData` with `Reason = Unload` (`ServerChunk.RemoveEntitiesAndBlockEntities`). | main |
| `ChunkColumnLoaded` | `ServerSystemSupplyChunks.mainThreadLoadChunkColumn`. | main |
| `BeginChunkColumnLoadChunkThread` | Same column, earlier, on the chunk thread. | chunk thread |
| `ChunkColumnUnloaded` | `ServerSystemUnloadChunks.UnloadChunkColumns`, fired **before** the column's chunks drop their entities and block entities. Also fired for every loaded chunk on shutdown. | main |

The important consequence: **nothing a mod does through `IBlockAccessor.SetBlock`,
`IWorldAccessor.BreakBlock` or a bulk accessor fires `BreakBlock`, `DidBreakBlock` or
`DidPlaceBlock`.** Those events describe player actions, not world changes.

### What this means for F&F

- `VillageRegistry.StartServerSide` (`src/Village/VillageRegistry.cs:47-76`) hooks
  `DidPlaceBlock`/`DidBreakBlock` into `NoticeBlockChanged`. That sees player edits only. A
  bed placed by the builder, a block removed by a job, a bed half removed by
  `BlockBed.OnBlockRemoved`, an explosion, WorldEdit: none of them reach it. This is the engine
  root of ledger C-D4. The builder compensates with a full `ScanFacilities` after every
  building (`src/Village/VillageRegistry.Building.cs:501`); see doc 12 for its cost.
- `OnBreakBlock` (`src/Village/VillageRegistry.Facilities.cs:238-253`) uses `PreventDefault`.
  Correct per `TryModifyBlockInWorld`: anything not `PassThrough` cancels, and the server marks
  the block and block entity dirty so the client's predicted break is undone.
- `OnSaveGameLoaded` is registered in `StartServerSide`, which is in time (section 1).

---

## 3. Tick listeners and callbacks

`api.Event.RegisterGameTickListener(handler, ms, initialDelayOffsetMs)` lands in
`EventManager.AddGameTickListener`, which stores `LastUpdateMilliseconds = InWorldEllapsedMs +
initialDelayOffsetMs` and reuses the first null slot in `GameTickListenersEntity`.

`EventManager.TriggerGameTick` is called once per server main-loop iteration
(`ServerMain.Process`). For each listener it fires when
`elapsed - LastUpdateMilliseconds > Millisecondinterval` (strictly greater), passes
`dt = (elapsed - LastUpdateMilliseconds) / 1000`, then sets `LastUpdateMilliseconds = elapsed`.
So:

- The period is rounded up to the next main-loop tick and drift accumulates; it is not a fixed
  rate. The main loop targets `ServerConfig.TickTime = 33.333332` ms.
- A late tick never catches up: one call, with a larger `dt`.
- The first call comes after `interval + initialDelayOffsetMs`.

`RegisterCallback(handler, ms)` goes to `AddDelayedCallback`: one shot, fires on the first tick
where `elapsed - CallAtEllapsedMilliseconds >= 0`.

**Exceptions.** `GameTickListener.OnTriggered` rethrows unless you used an overload with an
`errorHandler`. Neither `TriggerGameTick` nor the delayed-callback loop catches, so the exception
reaches the try/catch around the whole tick in `ServerMain.Process`, which logs it at `Fatal` and
abandons the rest of that tick: later listeners, delayed callbacks and `ProcessMain` (client
packets, main-thread tasks). Because `LastUpdateMilliseconds` is assigned after the handler, a
listener that throws is due again on the very next tick and will throw again. A delayed callback
that throws is not removed (it is added to `deletable` after the call) and also re-fires.

`api.Event.Timer(handler, seconds)` and `EnqueueMainThreadTask` are processed in
`ServerMain.ProcessMain`.

### What this means for F&F

- `OnDayCheck` (`src/Village/VillageRegistry.cs:567`) is registered at 5000 ms with no error
  handler and no try/catch inside. One village record that throws (for example a null field the
  load-time normalisation skips, ledger C-D11) will throw every tick from then on, logging
  `Fatal` about 30 times a second and starving every listener registered after it, including
  vanilla ones. Either use the `RegisterGameTickListener(Action<float>, Action<Exception>, int,
  int)` overload or wrap the per-village body in try/catch.

---

## 4. Registering classes

All the `api.Register*` calls forward to `ClassRegistry`, which is a set of plain dictionaries
(`ClassRegistry.RegisterBlockClass` is `BlockClassToTypeMapping[blockClass] = block`). Later
registrations with the same name silently replace earlier ones.

- **Blocks.** `BlockType.CreateBlock` (VSEssentials) looks the class up; if it is missing it
  logs "no such class registered. Will ignore." and creates a plain `Block`. A missing block
  entity class is logged and the block gets no entity. Neither stops the server. This is
  bug-class 4 (silent no-op) as an engine behaviour: grep the server log for "no such class".
- **Entities and behaviours.** `RegisterEntity`, `RegisterEntityBehaviorClass`. The client
  builds entities too, so these must run on both sides, which `Start` does.
- **AI tasks.** `AiTaskRegistry` is a **static** class with two static dictionaries,
  `TaskTypes` and `TaskCodes`; `Register<T>(code)` writes both. It is process-wide, shared by
  client and server in single player, and calling it from both sides is harmless.
  `EntityBehaviorTaskAI` (VSEssentials) builds tasks per entity at initialisation:
  `Activator.CreateInstance(type, entityAgent, taskJson, behaviorJson)`, so a task class needs a
  `(EntityAgent, JsonObject, JsonObject)` constructor. An unknown `code` logs
  "Task with code X ... does not exist, will skip it." and the entity simply lacks that task. A
  constructor that throws is logged and rethrown.
- `AiTaskManager.StartNewTasks` iterates `tasks` in list order (the JSON order) unless
  `Shuffle` is set. A task is considered when `activeTask == null || task.Priority >
  activeTask.PriorityForCancel`; `PriorityForCancel` defaults to `Priority`
  (`AiTaskBase.PriorityForCancel => priorityForCancel ?? Priority`). Only then is
  `ShouldExecute()` called. A winner's `StartExecute` runs immediately, and a later task in the
  same pass can still cancel it.

### What this means for F&F

`FoundriesFrontiersMod.Start` registers 15 task codes. CLAUDE.md's engine note on
`StartNewTasks` is right; the extra detail is that the comparison is against
`PriorityForCancel`, so a task JSON that sets `priorityForCancel` changes who can preempt it.

---

## 5. Assets

### `AssetLocation`

`AssetLocation(string domainAndPath)` lowercases the whole string (`ResolveToDomainAndPath`) and
splits on the first `:`. **`AssetLocation(string domain, string path)` lowercases neither**: it
assigns the private fields directly. `Domain` returns `domain ?? "game"`, so a location built
without a domain is a vanilla location, never the mod's.

### `AssetManager`

- `GetMany(partialPath, domain, loadAsset = true)` walks every indexed asset and keeps those
  where `Location.BeginsWith(domain, partialPath)`. CLAUDE.md already records that this is an
  ordinal prefix match with no path boundary, and recursive.
- `TryGet(location, loadAsset = true)` is a dictionary lookup on the exact location and throws
  before `AddExternalAssets` has run (section 1).
- `GetManyInCategory(categoryCode, pathBegins, domain, loadAsset)` is the same filter over one
  category.

### Categories and sides

`AssetCategory` declares each top-level folder with a side. Server-only: `blocktypes`,
`itemtypes`, `recipes`, `worldgen`, `entities`. Client-only: `shaders`, `shaderincludes`,
`music`, `dialog`. Universal: `lang`, `patches`, `config`, `worldproperties`, `sounds`,
`shapes`, `textures`.

### What this means for F&F

- `src/Build/BuildingCatalogue.cs:362` calls
  `api.Assets.GetMany("worldgen/schematics", ModId)` **without the trailing slash** that
  CLAUDE.md requires. Today it would also return a `worldgen/schematics-old/...` file if one
  were ever added. The `.json` filter below it does not protect against that. Add the slash.
- Every `TryGet` in F&F uses `new AssetLocation(ModId, "config/...")` with lowercase literals.
  That is only correct because the literals are lowercase: the two-argument constructor will not
  fix a capital letter, and the asset index keys are lowercase.
- `config/` is Universal, so `CultureSystem`, `PersonalitySystem` and `ResourceTable`, which load
  in `AssetsFinalize` on both sides, can read their files on the client. `worldgen/` is
  server-only, which matches `BuildingCatalogue.ShouldLoad` returning server only.

---

## 6. JSON patches

`ModJsonPatchLoader` (VSEssentials) is a `ModSystem` on both sides with `ExecuteOrder 0.05`. It
patches in `AssetsLoaded`, so it runs before `ModRegistryObjectTypeLoader` (0.2) parses blocks,
items and entities and before `RecipeLoader` (1.0). It edits the raw asset bytes
(`asset.Data`, `IsPatched = true`), so anything that reads the asset afterwards sees the patched
JSON.

Patch files are every asset under `patches/` in any domain, each a JSON array of `JsonPatch`:

- `op`: `Add`, `AddEach`, `Remove`, `Replace`, `Copy`, `Move`, `AddMerge`
  (`EnumJsonPatchOp`). `Add` is built as an `AddReplaceOperation`, so adding at an existing
  path replaces it. `Add`, `AddEach`, `Replace`, `AddMerge` require `value`; `Copy` and `Move`
  use `fromPath`.
- `file`: an `AssetLocation`; `.json` is appended once if missing. A path ending in `*` is
  expanded with `GetMany(pathWithoutStar, domain, loadAsset: false)`, so the same prefix trap
  applies.
- `path`: a JSON pointer.
- `side`: defaults to `Universal`. The category's side is used only if `side` is explicitly
  null. A patch against a server-only file running on the client logs "not found" at
  VerboseDebug with a hint, not an error.
- `condition`: `{ when, isValue, useValue }` against `api.World.Config` (world config). Missing
  key means skip. `useValue: true` replaces the patch value with the config value.
- `dependsOn`: array of `{ modid, invert }`, all must hold.
- `enabled`: default true.

The loader logs one summary line, "JsonPatch Loader: N patches total, ...".

### What this means for F&F

F&F ships no patches today. If a patch ever targets `foundriesfrontiers:config/cultures/...`,
the culture loader in `AssetsFinalize` will see the patched text. Another mod can extend F&F
cultures with a patch as well as with a new file.

---

## 7. Mod config (`LoadModConfig` / `StoreModConfig`)

`APIBase.LoadModConfig<T>(filename)`:

```
string path = Path.Combine(GamePaths.ModConfig, filename);
if (File.Exists(path)) return JsonConvert.DeserializeObject<T>(File.ReadAllText(path));
return default;
```

`StoreModConfig<T>` writes `JsonConvert.SerializeObject(data, Formatting.Indented)`.
`GamePaths.ModConfig` is `Path.Combine(DataPath, "ModConfig")`. The game does not set
`JsonConvert.DefaultSettings` anywhere (grepped), so these are stock Newtonsoft settings. There
is a non-generic `LoadModConfig(filename)` returning a `JsonObject`, or null if absent.

Consequences:

- A missing file returns `null`. An unparseable file throws out of `LoadModConfig`.
- An empty file: Newtonsoft returns null for empty input (library behaviour, not decompiled).
- `"Section": null` in the file yields a null field (ledger C-D18).
- Each side reads its own disk. In multiplayer the client loads its own `ModConfig` file, which
  can differ from the server's. Nothing syncs it.
- Newtonsoft's default `ObjectCreationHandling.Auto` reuses existing collection instances: a
  `List<T>` or `Dictionary` field with an initialiser gets the file's entries **appended or
  merged** onto the defaults, while arrays are replaced. This is Newtonsoft's documented
  behaviour, not something in the decompiled game code.

### What this means for F&F

- `FFConfig.Load` (`src/Core/FFConfig.cs:548-574`) runs in `Start` on both sides. In single
  player both sides share one process, so the static `FFConfig.current` is replaced by whichever
  side loaded last (the client, which starts later). Same file, so normally the same values.
- Every collection in `FFConfig` is an array, so the Newtonsoft append trap does not bite today.
  **If anyone adds a `List<>` or `Dictionary<>` with default entries, every launch will append
  the file's entries to the defaults, and because `Load` immediately re-stores the merged
  object, the list grows by its own length on every start.** Use arrays, or set
  `ObjectCreationHandling.Replace` on that property.
- `Load` re-stores the file every time. That strips any comments a player wrote and reorders
  nothing else.
- `/ff config reload` (`src/Core/DevCommands.cs:674-682`) calls `FFConfig.Load` and reports
  "Config reloaded" unconditionally. If the edited file has a syntax error, `Load` catches it and
  sets **every** setting back to defaults, and the command still says it reloaded. It should
  report failure and keep the previous config.
- Null sections are not normalised after load (ledger C-D18, confirmed).

---

## 8. World config

`IWorldAccessor.Config` on the server is `SaveGameData?.WorldConfiguration`
(`ServerMain`, line 434), a `TreeAttribute` stored in the save. It is filled once, by
`SaveGame.SetNewWorldConfig`, which `ServerSystemModHandler.OnLoadAssets` calls only when
`SaveGameData.IsNewWorld`. Mods declare options in a `worldconfig.json` file at the mod root
(read by `ModContainer` next to `modinfo.json`). The client receives the tree in the world
metadata packet (`SendWorldMetaData`) and `ClientMain.Config` returns it.

Consequence: a world-config option added by a mod update does not appear in existing worlds; read
it with a default (`Config.GetBool(key, default)`).

F&F has no `worldconfig.json` and does not read `api.World.Config`.

---

## 9. Save data (`StoreData` / `GetData`)

`SaveGame.StoreData(name, byte[])` writes into `ModData`, a
`ConcurrentDictionary<string, byte[]>`, in memory. `GetData(name)` reads it back, null if
absent. The generic overloads use `SerializerUtil` (protobuf). Nothing reaches disk until the
core save runs, which `CoreServerEventManager.TriggerGameWorldBeingSaved` does **after** the mod
`GameWorldSave` handlers. So the pattern is: serialise in `GameWorldSave`, deserialise in
`SaveGameLoaded`.

Autosave (`ServerSystemAutoSaveGame`) checks every 4000 ms and saves when more than
`MagicNum.ServerAutoSave` seconds have passed, default 300, clamped to at least 15
(`MagicNum.Load`). It suspends the server first, so the handler runs with no other server thread
ticking. `MagicNum` reads `servermagicnumbers.json`, so a given server can differ.

### What this means for F&F

`VillageRegistry` saves JSON bytes under one key (`src/Village/VillageRegistry.cs:1360-1428`).
**There is a data-loss path.** `OnSaveGameLoaded` clears `byId` first, and if deserialisation
throws, or `data?.Villages` is null, it logs and returns with an empty registry. The next
`OnGameWorldSave`, at most about five minutes later, serialises that empty registry over the
stored bytes. One bad field in one village destroys every village in the world, and the log line
says "Continuing with no villages so the world still opens." Keep the raw bytes when a load fails
and refuse to overwrite them (or write them to a backup key) until a load has succeeded.

---

## 10. Chat commands

`ChatCommandApi` (VintagestoryLib, `Vintagestory.Common`):

- `Create(name)` lowercases the name. `GetOrCreate(name)` returns the existing command if
  there is one, which is how vanilla systems extend `/chunk` and similar.
- Registering a name twice logs "Command /x already registered" as a warning and keeps going.
- On the server, executing a command with no name or no `RequiresPrivilege` throws
  "Programming error: Incomplete command".
- `Execute(name, IServerPlayer, ...)` wraps the handler in try/catch, logs the exception and
  sends the player "An Exception was thrown while executing Command". A single-line status
  message is passed through `Lang.GetL`.

F&F registers `/ff` in `StartServerSide` through `DevCommands.Register`
(`src/Core/DevCommands.cs:21-24`) with `RequiresPrivilege(Privilege.controlserver)`, which
satisfies the completeness check.

---

## Ledger cross-check

Only items touching this file's systems.

- **C-D18 (null config section takes out world load): confirmed.** `LoadModConfig<T>` is a bare
  `JsonConvert.DeserializeObject<T>`; an explicit `null` produces a null field and nothing in
  `FFConfig.Load` normalises it.
- **C-D4 (bed broken from the foot leaves a phantom): confirmed at the engine level, and wider.**
  `DidBreakBlock`/`DidPlaceBlock` fire only from player packets in
  `ServerSystemBlockSimulation.HandleBlockPlaceOrBreak`. Every non-player change, including the
  mod's own builder, is invisible to `NoticeBlockChanged`.
- **C-D11 (unguarded nulls in the save take out world load): partly wrong about the outcome,
  and worse.** The load body is inside a try/catch (`VillageRegistry.cs:1365-1411`), so a
  null that throws during `OnSaveGameLoaded` does not take out world load; it empties the
  registry, and the next save overwrites the data (section 9). A null that survives load and is
  dereferenced in `OnDayCheck` instead throws inside a tick listener with no error handler, which
  re-throws every tick (section 3).
- **C-D8 (`reason?.Reason ?? Death`):** the engine's own unload path always passes a non-null
  `EntityDespawnData` (`ServerChunk.RemoveEntitiesAndBlockEntities`), so a null reason comes only
  from another mod or a direct `DespawnEntity(e, null)` call. The ledger's point that null should
  not be filed as a death stands.

## Engine facts the ledger and CLAUDE.md do not have yet

1. `GameWorldSave` fires after every mod's `Dispose` on shutdown (system array order in
   `ServerMain.Launch`).
2. Client `AssetsFinalize` runs after `StartClientSide`; server is the other way round.
3. Mod assets cannot be read in `Start` on the client; `TryGet` throws before
   `AddExternalAssets`.
4. A tick listener without an error handler that throws aborts the rest of the server tick and
   re-fires every tick.
5. `ServerRunPhase(AssetsReady)` and `ServerRunPhase(AssetsFinalize)` never fire.
6. `DidBreakBlock` fires even when a `BreakBlock` handler cancelled the break.
7. Newtonsoft appends to initialised `List<>` fields in mod configs (library behaviour).
8. Block ids are final by the end of `AssetsLoaded` (remap runs in `TriggerOnAssetsFirstLoaded`).

## CLAUDE.md "Engine notes" checked against the code

- `StartNewTasks` iterates in JSON order and re-reads the slot each iteration: **correct**, with
  the nuance that the gate is `Priority > PriorityForCancel` and that `Shuffle` can randomise the
  order.
- `GetMany` prefix match, recursion, `loadAsset: false` leaving assets unhydrated: **consistent
  with `AssetManager.GetMany`**.
- "asset paths are lowercased at construction": **only half true.** The single-string
  `AssetLocation` constructor lowercases; `AssetLocation(domain, path)` does not.
- Newtonsoft keeps an initialiser for a missing key but not an explicit null: **consistent** with
  `LoadModConfig` being a bare `DeserializeObject`. The list-append behaviour should be added
  beside it.

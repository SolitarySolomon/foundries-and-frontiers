# 12. Networking, threading and performance

What runs where and how often on a Vintage Story 1.22.7 server, how state gets to clients, and
which API calls are cheap or expensive. Read from the decompiled `VintagestoryLib`,
`VintagestoryAPI` and `VSEssentials`. Every number below is quoted from code with its source.
`MagicNum` values are defaults from `MagicNum`'s static constructor and can be overridden per
server by `servermagicnumbers.json`.

The short version for a village mod: the server is one main thread at about 30 Hz that runs
every entity, every AI task, every tick listener and (by default) all physics. Villagers more
than 128 blocks from every player do not think and do not move. Anything synchronous and large
in an AI task or tick listener stalls the whole server for everyone.

---

## 1. The main loop

`ServerMain.Process` is one iteration:

1. For each of the `Systems` (33 at launch), call `OnServerTick(dt)` if
   `elapsed - millisecondsSinceStart > GetUpdateInterval()`.
2. `EventManager.TriggerGameTick(elapsed, this)`: every tick listener and delayed callback (doc
   01 section 3).
3. `ProcessMain()`: main-thread task queue (`EnqueueMainThreadTask`), queued client packets,
   `Timer`s.
4. Sleep `max(0, Config.TickTime - frameTime)`. `ServerConfig.TickTime` defaults to
   `33.333332` ms, so about 30 iterations per second when the work fits.
5. A frame over 500 ms logs "Server overloaded. A tick took {0}ms to complete." (only after the
   server has been up 5 s).

The whole iteration is in one try/catch that logs at `Fatal` and abandons the rest of the
iteration.

Relevant system intervals (`GetUpdateInterval`):

| System | Interval | Source |
|---|---|---|
| `ServerSystemEntitySimulation` (ticks every loaded entity) | 20 ms | `GetUpdateInterval` returns 20 |
| `ServerSystemBlockSimulation` | `Config.BlockTickInterval`, default 300 ms | `ServerConfig` |
| `ServerSystemUnloadChunks` | 200 ms (column unload pass every 3 s inside) | `GetUpdateInterval`, `accum3s` |
| `ServerSystemAutoSaveGame` | 4000 ms check, save every `MagicNum.ServerAutoSave` = 300 s | |

Because 20 ms is shorter than the 33.3 ms loop, **entities tick once per main-loop iteration**,
so roughly 30 Hz, with `dt` equal to the real time since the previous tick.

### What this means for F&F

Ledger D1 says the stuck sleep task runs "at about 30 Hz". Confirmed: that is the main-loop rate,
and AI tasks tick at it.

---

## 2. Entity simulation, AI and physics

### Who ticks, and when

`ServerSystemEntitySimulation.TickEntities` calls `entity.OnGameTick(dt)` for **every** entity in
`server.LoadedEntities` (unless `Dimensions.ShouldNotTick`), each in its own try/catch.
`Entity.OnGameTick` on the server ticks `ServerBehaviorsMainThread`: every behaviour whose
`ThreadSafe` is false, which is the default (`EntityBehavior.ThreadSafe => false`).
`EntityBehaviorControlledPhysics`, `EntityBehaviorRepulseAgents` and `EntityBehaviorHarvestable`
are `ThreadSafe => true` and are ticked by the physics manager instead.

`EntityBehaviorTaskAI.OnGameTick` does nothing unless
`entity.State == EnumEntityState.Active && entity.Alive`. When active it ticks the path
traverser, then `AiTaskManager.OnGameTick`, which calls `StartNewTasks` then
`ProcessRunningTasks` every tick. `StartNewTasks` calls `ShouldExecute()` on every task that
could take its slot (doc 01 section 4), **every tick**. There is no engine-side throttle; vanilla
tasks throttle themselves with cooldowns.

### Simulation range: when an entity freezes

`Entity.SimulationRange` defaults to `GlobalConstants.DefaultSimulationRange`, set from
`MagicNum.DefaultSimulationRange = 128` blocks. The tracking range used for physics and network
is `MagicNum.DefaultEntityTrackingRange * MagicNum.ServerChunkSize = 4 * 32 = 128` blocks
(`ServerSystemEntitySimulation.trackingRangeSq`).

`PhysicsManager.UpdateTrackedEntityState`, run on the 0.2 s attribute tick for every physics
tickable, computes the squared distance to the nearest client and:

- sets `entity.NearestPlayerDistance` (a public field anyone can read),
- sets `IsTracked = 0` if no client is within `max(trackingRange, SimulationRange)`,
- unless `AlwaysActive`, flips `State` between `Active` and `Inactive` at `SimulationRange`, and
  calls `OnStateChanged` on the entity (and so on `AiTaskManager.OnStateChanged`).

`PhysicsManager.DoWork` skips `OnPhysicsTick` entirely for an entity with `IsTracked == 0`.
`Entity.DoInitialActiveCheck` sets the starting state the same way on load.

So with defaults, **a villager more than 128 blocks from every player is not ticked by its AI,
does not path, and does not move**, even though its chunk is loaded and its main-thread
behaviours still get `OnGameTick`.

### Physics

`PhysicsManager` registers `ServerTick` as a 1 ms tick listener, so it runs every main-loop
iteration. It steps at a fixed `tickInterval = 1f / 30f` (30 Hz), accumulates `dt`, and if the
backlog exceeds 0.4 s it drops the excess ("Over 400ms tick. Skipping {0} physics ticks.").
`maxPhysicsThreads = Math.Clamp(MagicNum.MaxPhysicsThreads, 1, 8)` and `MaxPhysicsThreads`
defaults to 1, and threads are only used when `tickables.Count > 800`. **With defaults, physics
runs on the main thread** (`DoWork(0)`).

### Despawn and unload

Entities are not despawned for being far away. They leave memory when their chunk column
unloads: `ServerSystemUnloadChunks.FindUnloadableChunkColumnCandidates` marks columns within each
player's `GetAllowedChunkRadius` fresh (`UnloadGeneration = 5`) every 3 s and ages the rest;
`IsOld()` is `UnloadGeneration <= 1`, so a column becomes a candidate after four 3-second ageing
passes without a refresh, unless it is in `forceLoadedChunkColumns`. Unloading fires
`ChunkColumnUnloaded`, then `ServerChunk.RemoveEntitiesAndBlockEntities` despawns each
non-player entity with `EnumDespawnReason.Unload`.

`GetAllowedChunkRadius` is `ceil(viewDistance / 32)` capped at `Config.MaxChunkRadius`
(default 12 chunks) for remote clients, and **uncapped for the single-player client**.

### What this means for F&F

- **The "loaded" test does not mean "running".** `VillageRegistry.IsLoaded`
  (`src/Village/VillageRegistry.cs:630-639`) returns true if the centre's chunk is loaded, and
  its comment says this is "the same condition that decides whether its villagers can do
  anything". It is not. Chunks stay loaded out to the view distance (up to 12 chunks, 384
  blocks, on a dedicated server by default, and further in single player), but villagers only
  simulate within 128 blocks. A village 130 to 380 blocks from the player is "observed" by the
  ledger while every villager is frozen, so its day is filed as measured with near-zero
  production: the exact invented-zero failure the ledger is designed to prevent. Test against the
  villagers' `State == Active`, or against `NearestPlayerDistance < SimulationRange` for the
  loaded members, instead of chunk residency.
- `PerformanceConfig.ObservedRangeBlocks = 48` and `UnobservedThrottle = 8`
  (`src/Core/FFConfig.cs:293-299`) only act between 48 and 128 blocks. Beyond 128 the engine
  already stops the AI.
- `FFTaskBase.ShouldExecute` (`src/Entity/AITask/FFTaskBase.cs:62-92`) calls `IsObserved()`
  **before** its interval check, and `IsObserved` calls `World.NearestPlayer` (a loop over all
  clients) and allocates a `Vec3d` (`entity.Pos.XYZ`). Since `StartNewTasks` asks every eligible
  task every tick, that is one player scan and one allocation per eligible task per villager per
  tick, about 30 times a second, almost all of them thrown away by the interval check two lines
  later. Check `now - lastThoughtAt < ThinkIntervalSec * multiplier` first (the throttle only
  ever lengthens the interval), and read `entity.NearestPlayerDistance`, which the physics
  manager refreshes every 0.2 s for free.

---

## 3. Threads

Started in `ServerMain.Launch` and by systems:

| Thread | What it does | Source |
|---|---|---|
| main | Everything in section 1 and 2, all events, all tick listeners | `ServerMain.Process` |
| `chunkdbthread` | Chunk load/save, worldgen queue, `SupplyChunks`, `LoadAndSaveGame`, `UnloadChunks` separate-thread ticks | `ChunkServerThread` |
| worldgen | `GeneratorThreadLoop`, count from `MagicNum.MaxWorldgenThreads` (default 1) | `ServerSystemSupplyChunks` |
| `CompressChunks` | Compresses chunks not touched for `MagicNum.UncompressedChunkTTL` = 15000 ms | `ServerSystemCompressChunks` |
| `Relight` | Lighting | `ServerSystemRelight` |
| `ServerBlockTicks` | Random block ticks: calls `Block.ShouldReceiveServerGameTicks` off-thread and queues positions; `OnServerGameTick` then runs on main, at most `Config.MaxMainThreadBlockTicks` (default 10000) per pass | `ServerSystemBlockSimulation.OnSeparateThreadTick` / `OnServerTick` |
| `physicsManager` workers | Only when `MaxPhysicsThreads > 1` and over 800 tickables | `PhysicsManager` |
| `physicsManagerHelper` | Sends bulk entity attribute packets off-thread | `PhysicsManager.offthreadProcess` |
| `UdpSending`, `clientPacketsParser` | Network | |
| `ai-pathfinding` | Vanilla async A* (see section 6) | `PathfindingAsync` |

`api.Server.AddServerThread(name, IAsyncServerSystem)` lets a mod add its own: the system's
`OnSeparateThreadTick()` is called every `OffThreadInterval()` ms on a dedicated thread, and
`ThreadDispose()` on shutdown. That is exactly how vanilla `PathfindingAsync` gets its thread.

### What is safe off the main thread

- **Block reads.** `BlockAccessorRelaxed.GetBlockId` takes `loadedChunksLock` as a read lock
  (`ServerMain.GetLoadedChunk`) and the chunk's `packUnpackLock` (`WorldChunk.UnpackAndReadBlock`).
  Vanilla A* reads blocks from the `ai-pathfinding` thread through its own caching accessor
  (`AStar` constructor: `api.World.GetCachingBlockAccessor(true, true)`). Reads from a worker
  thread are a pattern the game itself uses, provided each thread owns its accessor.
- **Everything else should be treated as main-thread only.** `SetBlockInternal` writes
  `chunk.Data[index]`, calls `OnBlockRemoved`/`OnBlockPlaced` and queues packets with no lock
  around the whole sequence; entity lists, events, tick listener registration (`List<T>` in
  `EventManager`) and the save dictionary are not synchronised for concurrent writers. From a
  worker, hand results back with `api.Event.EnqueueMainThreadTask(action, code)`, which is a
  locked queue drained in `ProcessMainThreadTasks` on the next iteration. (This is inference
  from the absence of locking; I found no documentation that promises it either way.)
- A custom `Block.ShouldReceiveServerGameTicks` runs on `ServerBlockTicks`, not main.
- `BeginChunkColumnLoadChunkThread` runs on the chunk thread; `ChunkColumnLoaded` on main.

---

## 4. Server to client sync

### Entity `WatchedAttributes`

`SyncedTreeAttribute` (VintagestoryAPI):

- `SetInt`, `SetString`, `SetBool`, `SetLong`, `SetFloat`, `SetDouble`, `SetBytes`,
  `SetAttribute` each call `MarkPathDirty(key)`. There is no "unchanged" check: writing the same
  value still marks it dirty.
- `MarkPathDirty(path)` first calls every registered listener whose path is null or a
  **prefix** of `path` (`path.StartsWithOrdinal(listener.path)`), synchronously, then adds the
  path to a `HashSet` unless the whole tree is already dirty.
- `RemoveAttribute` calls `MarkAllDirty()`, which forces a full resend.
- Writes into a nested tree (`WatchedAttributes.GetTreeAttribute("x").SetInt(...)`) go to a
  plain `TreeAttribute` and mark nothing. You must call `MarkPathDirty("x")` yourself, which is
  what `EntityBehaviorNameTag.SetName` does.

`PhysicsManager.BuildAttributesPackets` runs when `attrUpdateAccum` wraps, which is every
`AttributesToClientsInterval = 0.2f` s: a full entity packet if `AllDirty`, otherwise a partial
packet of the dirty paths, then `MarkClean()`. Packets go only to clients tracking the entity
(within the 128-block tracking range, chunk sent). The client applies them with
`PartialUpdate`, which fires the client's listeners by the same prefix rule.

So: at most five attribute packets a second per entity, and a value set every tick costs the same
as one set every 0.2 s. A value set every tick to the same thing still costs a packet every
0.2 s.

### Block entities

`BlockEntity.MarkDirty(redrawOnClient)` calls `BlockAccessor.MarkBlockEntityDirty(Pos)` and,
if `redrawOnClient`, `MarkBlockDirty(Pos)`. On the server
(`ServerWorldMap.MarkBlockEntityDirty`) this enqueues the position and marks the chunk modified
for saving. `ServerSystemBlockSimulation.SendDirtyBlockEntities`, on a 100 ms listener, drains
the queue, deduplicates positions, builds a **full** packet per block entity with
`BlockEntityToPacket` (which serialises `ToTreeAttributes`), and sends it to every client that
has that chunk. `MarkBlockDirty` additionally sends a set-block packet (`SendSetBlock`), which
makes the client re-tesselate the block. `FromTreeAttributes` is what the client runs on
receipt.

So a block entity marked dirty many times inside 100 ms costs one full packet, but every packet
carries the whole tree. `MarkDirty(true)` doubles that with a block resend.

### Entity packets and custom channels

- `IServerNetworkAPI.BroadcastEntityPacket(entityId, packetId, data)` builds one
  `Packet_EntityPacket` and calls `BroadcastPacket`, which sends it to **every connected client**
  (`BroadcastArbitraryPacket` loops `Clients.Values`), tracked or not.
- `RegisterChannel(name)` on the server assigns the next channel id; `SendChannelsPacket` tells
  each joining client the mapping. `RegisterMessageType<T>()` assigns message ids in
  **registration order** (`messageTypes[typeof(T)] = nextHandlerId++`) on each side
  independently, so both sides must register the same types in the same order. Messages are
  serialised with protobuf-net (`Serializer.Serialize`), so types need `[ProtoContract]`.
  Sending an unregistered type throws "No such message type ... Did you forgot to call
  RegisterMessageType?".

### What this means for F&F

- `FFVillager` writes trade, village id, plot id, personality, culture and courage straight
  into `WatchedAttributes` (`src/Entity/FFVillager.cs:113-167`, `:487`). Fine as long as they
  are written on change, not per tick.
- Debug labels (`FFVillager.cs:946-958`) refresh the name tag once a second through
  `EntityBehaviorNameTag.SetName`, which always marks `nametag` dirty. One partial packet a
  second per villager while debug is on. Acceptable for a debug view.
- `SetHand` re-entrancy (ledger D-lower): confirmed, `MarkPathDirty` runs listeners before it
  returns, on the server as well as the client.
- Villager utterances use `BroadcastEntityPacket` (`FFVillager.cs:562`, `:586`, `:973`, `:979`).
  That goes to every player on the server, including ones thousands of blocks away. Each client
  then ignores packets for entities it does not have, but the bandwidth is spent. On a
  multiplayer server with many villagers, send to players near the entity instead
  (`IServerNetworkChannel.SendPacket` with a player list, or `SendEntityPacket` per player).
- The storehouse calls `MarkDirty(true)` after every rebuild
  (`src/Village/BlockEntityStorehouse.cs:184`, `:415`). Each call is a full inventory tree plus a
  block resend. Fine at once per rebuild, expensive if rebuilds ever happen per tick. `true` is
  only needed if the block's shape changes.

---

## 5. Block access costs

### Single reads

`BlockAccessorRelaxed.GetBlockId(x, y, z, layer)` on the server: `ServerWorldMap.GetChunkAtPos`
then `ServerMain.GetLoadedChunk` (acquire and release `loadedChunksLock` read lock, dictionary
lookup), then `WorldChunk.UnpackAndReadBlock` (take `packUnpackLock`, **decompress the chunk if
it is compressed**, read). Every single `GetBlock` pays two locks and a dictionary lookup.
A chunk not touched for 15000 ms has been compressed by the `CompressChunks` thread, so the first
read after that pays a decompression. An unloaded chunk returns id 0 (air) with no error.

`GetCachingBlockAccessor` returns a `BlockAccessorCaching`, which remembers the last **two**
chunks by index and their objects, so repeated reads within one or two chunks skip the lookup.
It reads `chunk.Data` fresh each call, so it sees block changes immediately. `Begin()` resets the
two cached indices; `Dispose()` drops the references.

### Area walks

`BlockAccessorBase.WalkBlocks(min, max, Action<Block, int, int, int>, centerOrder = false)`:
`LoadChunksToCache` fetches every chunk in the box once (one lookup and `Unpack` per chunk;
**missing chunks become null and are skipped**, never loaded), then reads `ChunkData` directly
in the inner loop. The callback gets plain ints, no `BlockPos` allocation. Where a position has
a fluid, the callback fires **twice**: once for the fluid, once for the solid layer. Coordinates
are clamped to the map. This is far cheaper per block than a `GetBlock` loop.
`SearchBlocks` is the same with an early-exit callback and an optional `onChunkMissing`.

### Writes

`BlockAccessorRelaxed.SetBlock` silently does nothing if the chunk is not loaded. Otherwise
`SetSolidBlockInternal` writes the id, updates the rain heightmap, sends a set-block packet if
`synchronize`, relights if `relight`, calls `OnBlockRemoved`/`OnBlockPlaced` when the id changes,
and marks the chunk dirty. It does **not** trigger neighbour block updates and fires no player
events.

`GetBlockAccessorBulkUpdate(synchronize, relight)` returns a `BlockAccessorRelaxedBulkUpdate`.
`SetBlock` only stages into a `Dictionary<BlockPos, BlockUpdate>`; reads return the world, not
the staged value, unless `ReadFromStagedByDefault` is set. `Commit()` applies all staged blocks
chunk by chunk, **skipping any whose chunk is not loaded** (`if (worldChunk == null) continue`),
calls `OnBlockRemoved`/`OnBlockPlaced`, relights in bulk, marks each touched chunk dirty once and
sends one bulk update. `BreakBlock` on a bulk accessor is queued and run at commit.
`PostCommitCleanup` fixes waterfalls next to removed fluid. One commit of many blocks is much
cheaper than many `SetBlock` calls each sending a packet and relighting.

### What this means for F&F

- `ScanFacilities` (`src/Village/VillageRegistry.Facilities.cs:142-200`) already uses
  `WalkBlocks`, which is the right primitive. Ledger C-D13's count is right: a tier 5 claim is
  `(2*96+1)^2 * (20+10+1) = 1,154,719` positions. The per-block cost is in the mod's callback
  (`Recognise` builds a lowercased string per block) and in the duplicate check, which loops the
  whole facility list for every recognised block. And `VillageRegistry.Finish` calls a full
  `ScanFacilities` after **every** building completes
  (`src/Village/VillageRegistry.Building.cs:501`). Walking only the finished building's
  footprint would find the same new beds at a small fraction of the cost.
- The mod's pathfinder holds one process-lifetime caching accessor
  (`src/ThirdParty/Pathfinding/VillagerPathfind.cs:21`) and never calls `Begin()`. Ledger D-lower
  asked whether the server recycles chunk objects on unload. Answer from the code:
  `ServerSystemUnloadChunks.TryUnloadChunk` calls `chunk.Dispose()` (immediately, or after the
  save for dirty chunks), and `WorldChunk.Dispose` swaps `chunkdata` for the pool's
  `BlackHoleData` and frees the old data to the pool; `Dispose` is one-way (guarded by
  `Interlocked.CompareExchange`). The caching accessor keeps the disposed object for that chunk
  index, so **after a chunk unloads and reloads, the shared pathfinder reads that chunk as air
  until two other chunks displace it from the cache**. Air is impassable to the A*, so paths
  through a freshly reloaded chunk fail. One `Begin()` at the top of `FindPath` fixes it.
- Any builder or digger that places more than a few blocks at once should use a bulk accessor
  and commit once, and must re-check that the chunk is loaded (commit skips silently, the same
  trap as ledger C-D1).

---

## 6. Pathfinding: synchronous vs async

Vanilla `PathfindingAsync` (VSEssentials, `Vintagestory.Essentials`) is a server `ModSystem` and
`IAsyncServerSystem`:

- `StartServerSide` creates two `AStar` instances (one per thread, each with its own caching
  accessor) and calls `api.Server.AddServerThread("ai-pathfinding", this)`.
- `OffThreadInterval()` returns 5; `OnSeparateThreadTick` processes up to 100 queued
  `PathfinderTask`s per call, each in try/catch, setting `task.waypoints` and
  `task.Finished = true`.
- A 20 ms main-thread listener drains the queue on the main thread only if more than one task is
  waiting (up to 1000).
- Callers build a task with `WaypointsTraverser.PreparePathfinderTask` and call
  `EnqueuePathfinderTask`, then poll `Finished` on later ticks.
- `AStar.FindPathOrEscapePath` calls `blockAccess.Begin()` at the start of every search.

### What this means for F&F (ledger D4)

The mod's A* is synchronous on the main thread: `AiTaskVillagerGoto.OnStart`
(`src/Entity/AITask/AiTaskVillagerGoto.cs:77-81`) calls `pf.FindPathAsWaypoints`, which calls
`VillagerAStarNew.FindPath(start, end, searchDepth = 12000)`
(`src/ThirdParty/Pathfinding/VillagerAStarNew.cs:91`). `OnStart` is reached from
`AiTaskManager.StartNewTasks` inside the entity tick. The loop bound is iterations only
(`while (iterations++ < searchDepth && openSet.Count > 0)`), each iteration expands
`Cardinal.ALL` and allocates a node per neighbour. A failed search runs all 12000 iterations
inside one server tick, and every other entity, listener and player packet waits for it.

The engine already provides the fix pattern. Either enqueue onto vanilla `PathfindingAsync`
(its `AStar` is not the villager A*, so this only fits if vanilla's traversal rules are good
enough), or give the villager A* its own `IAsyncServerSystem` thread exactly like
`PathfindingAsync`: a `ConcurrentQueue` of requests, one A* instance and caching accessor owned by
the worker thread, `Begin()` per search, results polled by the Goto task on later ticks. Reads
are safe there for the reasons in section 3. The crowd data (ledger D3) would have to be passed
in per request, which the ledger already says is the correct design.

---

## 7. Entity searches

`GameMain.GetEntitiesAround(position, horRange, vertRange, matches)` (server and client share
it): computes the chunk-coordinate box covering the ranges, and for every chunk in it walks
`chunk.Entities`, testing `entity.State != Despawned && matches(entity) &&
entity.InRangeOf(position, horRangeSq, vertRange)`. Note the order: **the `matches` predicate
runs before the range test**, for every entity in every chunk of the box. Returns a new array.

`GetNearestEntity` on both server and client is
`GetEntitiesAround(...).MinBy(distance)`: the full search plus a sort key per hit, no early out.

`GetEntitiesInsideCuboid` is the same chunk walk with a box test, and also calls `matches`
before the despawn check but after the box test.

An entity's chunk membership is refreshed once a second
(`ServerSystemEntitySimulation.UpdateEvery1000ms` moves it between chunks), so a fast-moving
entity can be missed or found by a chunk-boundary search for up to a second.

`World.NearestPlayer(x, y, z)` loops all clients in `Playing` state.

### What this means for F&F

- `EntityBehaviorVillagerChatter` (`src/Entity/Behavior/BehaviorVillagerChatter.cs:131`) calls
  `GetNearestEntity` with a predicate that does a type test and a `GetBehavior` lookup. It is
  gated behind a cooldown and a random roll first, which is the right order.
- `AiTaskVillagerReact.HasSupportNearby` (`src/Entity/AITask/AiTaskVillagerReact.cs:239`) puts
  cheap tests in the predicate (`e is FFVillager && e != entity && e.Alive`), good, since the
  predicate runs on every entity in range of the chunk box.
- `VillagerAStarNew.RefreshOccupiedCells` asks for `GetEntitiesAround(center, 50f, 10f, ...)` on
  every path search. Dead code today (ledger D3), but if the crowd policy is revived, a 50-block
  radius is a 4x4 chunk area per search; keep it small or reuse the village's loaded-member list.

---

## 8. Other per-tick costs worth knowing

- `ModLoader.GetModSystem<T>()` is `Systems.OfType<T>().FirstOrDefault()`: a LINQ walk over
  every enabled system, vanilla's included, with an enumerator allocation, every
  call. F&F calls it in hot paths: `FFVillager.OnGameTick` on every server tick per villager
  (`src/Entity/FFVillager.cs:949`), `AiTaskVillagerWork.Registry` and
  `AiTaskVillagerBuilder.Registry` properties on every access, `AiTaskVillagerGoto.OnStart`,
  `FFVillager.TalkFrequency`/`Tone` (`:193`, `:197`). Cache the reference once (in `Initialize`
  or `AfterInitialized`, or lazily in a field the way `AiTaskVillagerFarmer.cs:43` already does).
- Tick listener churn: `AddGameTickListener` scans `GameTickListenersEntity` for the first null
  slot, so registering is O(listeners); removal is O(1) via the index dictionary in the common
  case. Many short-lived listeners (one per villager action) cost more than one listener that
  walks a list. F&F registers exactly one (`OnDayCheck`), which is fine.
- Watched attribute and block entity writes are batched per 0.2 s and 0.1 s respectively
  (section 4), so frequency of writes matters less than size of what is written.

---

## Ledger cross-check

- **D4 (synchronous 12,000-expansion A* on the tick thread): confirmed.** `FindPath` defaults to
  12000, loops only on iterations, and is called from `OnStart` inside `StartNewTasks`. The
  "96,000 node allocations" figure is 12000 x 8 neighbours, which matches `Cardinal.ALL` being
  eight directions. The "10^5 to 10^6 block reads" figure is the reviewer's estimate, not a
  measurement; I did not count `traversable`'s reads. The ledger is **missing** that vanilla
  ships an off-thread A* (`PathfindingAsync`, `AddServerThread`) which is the obvious template
  for the fix, and that the shared caching accessor reads reloaded chunks as air (section 5),
  which manufactures exactly the unreachable-goal failures that trigger the worst case.
- **D1 (sleep slot held "at about 30 Hz"): confirmed** by `TickTime = 33.333332` and the 20 ms
  entity-simulation interval.
- **D2 (bed `RestPlayer` on a 200 ms listener): confirmed** (`BlockEntityBed`,
  `RegisterGameTickListener(RestPlayer, 200)`). Small correction: because the listener fires on
  the first main tick strictly after 200 ms, the effective period is rounded up to a whole main
  tick, so "5 Hz" is an upper bound.
- **D-lower, caching accessor staleness: settled.** It caches chunk objects, not values, so
  same-chunk edits are seen immediately (ledger right). Unloaded chunks are disposed, not
  recycled, and a cached disposed chunk reads as air until displaced or `Begin()` is called
  (ledger left this unsettled).
- **D-lower, `MarkPathDirty` re-entrancy and prefix matching: confirmed** in
  `SyncedTreeAttribute.MarkPathDirty`.
- **C-D13 (`ScanFacilities` 1,154,719 positions): confirmed** arithmetic; `WalkBlocks` itself is
  cheap per block, the cost is the callback. Missing: it is re-run after every completed
  building (`VillageRegistry.Building.cs:501`).
- **C engine facts ("SetBlock into an unloaded chunk is a silent no-op", "WalkBlocks skips
  missing chunks"): confirmed** in `BlockAccessorRelaxed.SetBlock` and
  `BlockAccessorBase.LoadChunksToCache`. Add: bulk `Commit()` skips unloaded chunks the same way.
- **C-D3 and the observed-day logic: missing an engine fact.** `IsLoaded` treats chunk residency
  as "running", but AI and physics stop at 128 blocks while chunks stay loaded to the view
  distance (section 2).

## Engine facts the ledger and CLAUDE.md do not have yet

1. Villagers freeze (no AI, no physics) beyond `SimulationRange` 128 blocks; chunks stay loaded
   much further. Single-player chunk radius is not capped by `MaxChunkRadius`.
2. `entity.NearestPlayerDistance` is maintained by the engine every 0.2 s.
3. Physics runs on the main thread by default (`MaxPhysicsThreads = 1`, threading only above 800
   tickables).
4. Watched attributes go out every 0.2 s, block entities every 0.1 s, and any write marks dirty
   even if the value is unchanged.
5. `BroadcastEntityPacket` goes to every connected client, not just those tracking the entity.
6. `GetEntitiesAround` runs the predicate before the range test; `GetNearestEntity` is a full
   search plus `MinBy`.
7. Network message type ids are assigned by registration order on each side.
8. `GetModSystem<T>()` is a LINQ scan of all systems per call.
9. A chunk untouched for 15 s is compressed; the next single `GetBlock` decompresses it.
10. Vanilla off-thread pathfinding exists and calls `Begin()` on its caching accessor per search.

## CLAUDE.md "Engine notes" checked against this file's systems

Nothing in CLAUDE.md's engine notes covers threading, sync or tick rates, so there is nothing for
the code to contradict here. The `GetMany` and `WalkBlocks` notes used above are consistent with
the decompiled code.

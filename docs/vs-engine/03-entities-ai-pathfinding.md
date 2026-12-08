# 03. Entities, AI tasks, animation, movement, pathfinding, beds

Engine reference for Vintage Story 1.22.7, written against the ILSpy decompile of
VintagestoryAPI, VintagestoryLib, VSEssentials and VSSurvivalMod, plus the game's asset
JSON. Every number below is quoted from code or JSON with its source. Where something was
not traced it says so. Mod paths are relative to the repo root; line numbers are from the
`vs-engine-reference` worktree at the time of writing and will drift.

The short version of what matters for F&F:

- `AiTaskBase.ShouldExecute` is abstract. The base class never checks cooldowns, emotion
  states, day frames or execution chance on its own. Every JSON field of that kind is
  silently ignored by `FFTaskBase` tasks.
- `AiTaskManager.StartNewTasks` only calls `ShouldExecute` on a task that could already win
  its slot (`task.Priority > holder.PriorityForCancel`, strict). The CLAUDE.md note is right
  and incomplete; details below.
- `AnimationManager.StartAnimation(string)` looks up the **meta code**,
  `IsAnimationActive(string)` and the active map are keyed by the **shape animation name**.
  The two disagree for any meta whose `code` differs from its `animation`.
- The vendored A* plans straight through closed doors and gates, and nothing in `src/`
  opens a door. Vanilla A* has no door handling either.
- A bed mount is persisted in the entity's `WatchedAttributes["mountedOn"]` and in the bed
  block entity, and is re-established on load. The sleep task's `mounted` flag is not, so a
  villager saved while asleep wakes up still in bed with nothing that will get them out.
- Entities further than `SimulationRange` (default 128 blocks, 3D) from every player are
  `Inactive` and their AI does not tick at all. `ObservedRangeBlocks => -1` in a task does
  not change that.

---

## 1. Entity, EntityAgent, EntityProperties

### How an entity type JSON becomes behaviours

`Entity.Initialize(properties, api, chunkIndex)` (VintagestoryAPI, Entity.cs:475) sets
`World`, `Api`, `Properties`, reads `alive` from `WatchedAttributes.GetInt("entityDead") == 0`,
registers watched-attribute listeners for `onFire` and `entityDead`, runs
`DoInitialActiveCheck`, then calls `Properties.Initialize(this, api)`, loads the animator
(`AnimManager.LoadAnimator(...)` then `AnimManager.OnServerTick(0f)` on the server,
`AnimManager.Init` on the client) and finally `TriggerOnInitialized()`.

`EntityProperties.Initialize` (EntityProperties.cs:142) loads **only the current side's**
behaviour list: `Client.loadBehaviors(...)` on the client, `Server.loadBehaviors(...)` on the
server. `EntitySidedProperties.loadBehaviors` (EntitySidedProperties.cs:45):

```
Behaviors.Clear();
for each JsonObject in BehaviorsAsJsonObj (JSON order):
    code = json["code"]
    if ClassRegistry.GetEntityBehaviorClass(code) != null:
        b = ClassRegistry.CreateEntityBehavior(entity, code)
        Behaviors.Add(b); b.FromBytes(isSync:false); b.Initialize(properties, json)
    else:
        world.Logger.Notification("Entity behavior {0} for entity {1} not found, will not load it.")
```

Consequences:

- Behaviours are constructed and initialised **in JSON list order**, each receiving its own
  JSON object as `attributes`. A behaviour that looks up another one in its `Initialize`
  only finds it if that one is listed earlier. `AiTaskBase`'s constructor calls
  `entity.GetBehavior<EntityBehaviorEmotionStates>()`, and tasks are built inside
  `taskai`'s `Initialize`, so `emotionstates` must be listed before `taskai` or `bhEmo`
  is null for the life of the entity.
- An unknown behaviour code is a `Notification`, not a warning or error. Easy to miss.
- The client and server lists are independent. A behaviour listed only under `client` does
  not exist on the server and vice versa.

`Entity.AfterInitialized(onFirstSpawn)` (Entity.cs:528) calls every behaviour's
`AfterInitialized`, then on the server `CacheServerBehaviors()`.

### Behaviour ticking

`Entity.OnGameTick` (Entity.cs:799): on the client every behaviour in
`Properties.Client.Behaviors` ticks. On the server only `ServerBehaviorsMainThread` ticks
here. `CacheServerBehaviors` (Entity.cs:1376) splits the list on
`EntityBehavior.ThreadSafe`: thread-safe behaviours are ticked from `PhysicsManager`
instead (PhysicsManager.cs:1115, 1212). Thread-safe in vanilla: `controlledphysics`
(EntityBehaviorControlledPhysics.cs:83), `repulseagents` (EntityBehaviorRepulseAgents.cs:37),
`harvestable` (EntityBehaviorHarvestable.cs:44). After the behaviours, if the entity is
`Active` on the server, `AnimManager.OnServerTick(dt)` runs (Entity.cs:916-920).

Tick rate: `ServerSystemEntitySimulation.OnServerTick` calls `TickEntities`, and asks for
`GetUpdateInterval() => 20` ms, but the server main loop sleeps toward
`Config.TickTime`, default `33.333332f` ms (ServerConfig.cs:381). So entity ticks, and
therefore AI ticks, run at about 30 Hz by default. Server physics runs separately at
`tickInterval = 1f / 30f` (PhysicsManager.cs:116).

### EntityBehavior lifecycle (EntityBehavior.cs)

Virtuals relevant to F&F: `Initialize(EntityProperties, JsonObject)`,
`AfterInitialized(bool onFirstSpawn)`, `OnGameTick(float)`, `OnEntitySpawn()`,
`OnEntityLoaded()`, `OnEntityDespawn(EntityDespawnData)`, `OnEntityReceiveDamage(...)`,
`OnEntityDeath(DamageSource)`, `GetDrops(world, pos, byPlayer, ref EnumHandling)`,
`OnStateChanged(...)`, `Notify(string, object)`, `ThreadSafe`.

### Active and inactive entities

`Entity.DoInitialActiveCheck` (Entity.cs:546) and `PhysicsManager.UpdateTrackedEntityState`
(PhysicsManager.cs:472-516): unless `AlwaysActive`, an entity is `Active` only while the
squared 3D distance to the nearest connected client is below
`SimulationRange * SimulationRange`. `SimulationRange` defaults to
`GlobalConstants.DefaultSimulationRange = 128` (GlobalConstants.cs:60, Entity.cs:458).
`EntityBehaviorTaskAI.OnGameTick` returns immediately unless
`entity.State == EnumEntityState.Active && entity.Alive` (EntityBehaviorTaskAI.cs:110).
Physics also returns early for non-active entities (ControlledPhysics.OnPhysicsTick,
line 553).

**What this means for F&F.** No AI task runs on a villager more than 128 blocks from every
player, whatever `ObservedRangeBlocks` says. `FFTaskBase`'s "always think" (`-1`) only means
"within simulation range". `FFVillager` does not set `AlwaysActive` (grep of `src/`). Any
design that assumes villagers keep working unwatched needs either `AlwaysActive` (with the
cost that implies) or the abstract ledger simulation, not the AI. When the state flips back
to `Active`, `AiTaskBase.OnStateChanged` re-rolls `cooldownUntilMs` (AiTaskBase.cs:495-502),
which matters only to tasks that read it.

### Entity.Die and EnumDespawnReason

`EnumDespawnReason` (EnumDespawnReason.cs): `Death, Combusted, OutOfRange, PickedUp, Unload,
Disconnect, Expire, Removed`.

`EntityAgent.Die` (EntityAgent.cs:305) runs first: for `Death` it plays the `death` sound
and audit-logs a player kill; for **any other reason** it sets `AllowDespawn = true`; it
zeroes `WalkVector` and `FlyVector`; then calls `Entity.Die` (Entity.cs:1724):

```
if (!Alive) return;
Alive = false;                               // writes WatchedAttributes "entityDead" = 1
if (reason == Death) {
    Api.Event.TriggerEntityDeath(this, src);
    drops = GetDrops(World, Pos.AsBlockPos, null);   // byPlayer is null
    spawn each drop at Pos + (0, 0.25, 0)
    AnimManager.ActiveAnimationsByAnimCode.Clear(); AnimManager.StartAnimation("die");
    WatchedAttributes deathTotalHours, deathReason, deathDamageType, deathByEntity, deathByPlayer
    foreach behaviour: OnEntityDeath(src)
}
DespawnReason = new EntityDespawnData { Reason = reason, DamageSourceForDeath = src };
```

So only `Death` fires the death event, spawns drops, plays `die` and calls
`OnEntityDeath`. Every other reason just marks the entity dead.

Removal: `EntityAgent.ShouldDespawn` (EntityAgent.cs:113) is `!Alive && AllowDespawn`.
`AllowDespawn` defaults to `true` (EntityAgent.cs:48). Behaviours that keep a corpse set it
to `false`: `deaddecay` in `Initialize` (EntityBehaviorDeadDecay.cs:40, then back to true
after `hoursToDecay`, default `96f`, line 42), `mortallywoundable` in its constructor,
`reviveondeath`. `ServerSystemEntitySimulation.TickEntities` collects every entity with
`ShouldDespawn` after ticking and calls `ServerMain.DespawnEntity`, which calls
`entity.OnEntityDespawn`, removes it from the chunk (unless reason is `Unload`), queues the
despawn packet and fires `EventManager.TriggerEntityDespawned` (ServerMain.cs:2984-2997).

`EntityAgent.OnEntityDespawn` (EntityAgent.cs:325) unmounts on `Removed` only if the entity
is an `EntityHumanoid` or `MountedOn != null`.

`Entity.GetDrops` (Entity.cs:626) walks every behaviour's `GetDrops` with an `EnumHandling`
chain (`PreventSubsequent` returns that behaviour's result, `PreventDefault` returns the last
result), then falls back to `Properties.Drops`, scaled by the player's
`animalLootDropRate` stat when `byPlayer` is non-null and the entity is not
`isMechanical`.

**What this means for F&F.** The villager JSON has no `deaddecay`, `harvestable` or
`mortallywoundable`, so `AllowDespawn` stays true and a villager killed with `Death` is
despawned at the end of the same entity tick. I did not trace whether the client gets to
show the `die` animation before the despawn packet arrives. `VillageRegistry.OnEntityDespawn`
(VillageRegistry.cs:372-393) listens to the despawn event, which fires for every reason,
so it is the right hook; the death event would miss `Removed` and `Unload`.

### WatchedAttributes

`Entity.WatchedAttributes` is a `SyncedTreeAttribute` (SyncedTreeAttribute.cs).

- Every typed setter (`SetInt`, `SetLong`, `SetFloat`, `SetBool`, `SetDouble`, `SetString`,
  `SetBytes`, `SetAttribute`, `GetIntAndIncrement`) calls `MarkPathDirty(key)`
  **unconditionally**, with no "value changed" test (lines 66-128).
- `MarkPathDirty(path)` (line 52) synchronously invokes every listener whose registered
  path is null or a prefix of `path` (`path.StartsWithOrdinal(listener.path)`), on
  whichever side calls it, then records the path for a partial sync.
- `RemoveAttribute(key)` calls `MarkAllDirty()` (line 130). The next attribute send for that
  entity is then a **full entity packet** (`PhysicsManager.BuildAttributesPackets`,
  PhysicsManager.cs:756-760, `ServerPackets.GetEntityPacket`), not a partial update.
- `Entity.Alive`'s setter writes `entityDead` every time it is assigned (Entity.cs:310-321).

**What this means for F&F.** Writing a watched attribute every tick with an unchanged value
still fires listeners and still queues a sync. Removing one forces a full resend. Listener
paths are prefixes, so `"ffPersonality"` also fires for `"ffPersonalityGen"` (ledger D10).

---

## 2. EntityBehaviorTaskAI and AiTaskManager

### Task creation (EntityBehaviorTaskAI.Initialize, EntityBehaviorTaskAI.cs:44-101)

- Logs an error and loads nothing if the entity is not an `EntityAgent`.
- `TaskManager.Shuffle = attributes["shuffle"].AsBool()`.
- `aiCreatureType` parsed as `EnumAICreatureType`, default `Default`, warning on a bad value.
- `PathTraverser = new WaypointsTraverser(entityAgent, creatureType)`. Created whether or
  not any task uses it.
- For each entry of `aitasks`, in order: skip if `enabled` is present and false; error and
  skip if `code` missing or not in `AiTaskRegistry.TaskTypes`; otherwise
  `Activator.CreateInstance(type, entityAgent, taskJson, attributes)`, where `attributes`
  is the whole `taskai` block. A constructor exception is logged and rethrown.
- `AiTaskManager.AddTask` appends to a plain `List<IAiTask>`. **There is no sort.** The list
  order is the JSON order.

`AiTaskRegistry` is a static dictionary pair (AiTaskRegistry.cs). Vanilla registers 34
codes in its static constructor. Registering from `ModSystem.Start` on both sides, as
`FoundriesFrontiersMod.Start` does (FoundriesFrontiersMod.cs:57-75), is fine.

### Tick (EntityBehaviorTaskAI.OnGameTick and AiTaskManager.OnGameTick)

Per entity tick, only if `Active && Alive`:

1. `PathTraverser.OnGameTick(dt)`: the vanilla traverser runs **before** any task.
2. `AiTaskManager.OnGameTick`: if `AiRuntimeConfig.RunAiTasks` is false, all active tasks
   get `FinishExecute(true)` once and nothing else runs. Otherwise: shuffle if `Shuffle`,
   then `StartNewTasks()`, then `ProcessRunningTasks(dt)`, then debug logging.

`StartNewTasks` (AiTaskManager.cs:333-359), complete:

```
foreach task in tasks (list order):
    if task.Priority < 0: continue
    holder = activeTasksBySlot[task.Slot]
    if ((holder == null || task.Priority > holder.PriorityForCancel)
         && task.ShouldExecute() && ShouldExecuteTask(task)):      // OnShouldExecuteTask event veto
        holder?.FinishExecute(cancelled: true); OnTaskStopped(holder)
        activeTasksBySlot[slot] = task
        task.StartExecute(); OnTaskStarted(task)
```

`ProcessRunningTasks` (lines 377-396): for each of the 8 slots, if the task's
`CanContinueExecute()` is true, call `ContinueExecute(dt)`; on false, `FinishExecute(false)`,
`OnTaskStopped`, clear the slot. A task whose `CanContinueExecute()` returns false is neither
continued nor removed; it just sits in the slot.

Facts that follow from the code:

- `ActiveTasksSlotsNumber = 8` (line 15). A `slot` outside 0 to 7 throws.
- **`ShouldExecute` is short-circuited.** It is only called when the slot is empty or the
  task's `Priority` is strictly greater than the holder's `PriorityForCancel`. A task that
  cannot win its slot is never asked, so any clock it keeps inside `ShouldExecute` does not
  advance. Equal priorities never preempt.
- **List order decides who is asked first, and the slot is re-read for each task.** A task
  listed earlier can start, then be cancelled by a later task in the same loop, after its
  `StartExecute` has already run. The final winner is always the highest priority that
  wanted to run, but every earlier loser that also wanted to run executed its
  `StartExecute` and `FinishExecute(cancelled: true)` this tick.
- **The active task is not excluded from the loop.** If a task's `Priority` exceeds its own
  `priorityForCancel`, it is offered its own slot every tick and, if `ShouldExecute` says
  yes, is cancelled and restarted. With `priorityForCancel` omitted it equals `Priority`
  (`AiTaskBase.PriorityForCancel => priorityForCancel ?? Priority`), so this only bites when
  `priorityForCancel` is set lower than `priority`.
- A task started in `StartNewTasks` gets its first `ContinueExecute` in the same tick.
- Different slots never interact. Slot 0 and slot 1 tasks run side by side.
- `Notify("starttask", id)` and `ExecuteTask` force-start a task regardless of priority.
  The generic `Notify` path starts any task whose `Notify` returns true and whose priority
  beats the holder's `PriorityForCancel` (lines 270-290), without calling `ShouldExecute`.

### AiTaskBase (VSEssentials, AiTaskBase.cs)

Constructor (lines 214-290):

- `pathTraverser = entity.GetBehavior<EntityBehaviorTaskAI>().PathTraverser`, throws if
  null. `bhEmo = entity.GetBehavior<EntityBehaviorEmotionStates>()` (null if not listed
  earlier).
- `SetDefaultValues()`, then `taskConfig.Token.Populate(this)`: Newtonsoft fills every
  `[JsonProperty]` member (class is `MemberSerialization.OptIn`): `Priority`, `Slot`, `Id`,
  `priorityForCancel`, `ExecutionChance` (default `1.0`), `TagsAppliedToEntity`,
  `MinCooldownMs` (default 0), `MaxCooldownMs` (default `100`), the obsolete aliases
  `Mincooldown`/`Maxcooldown`, `MinCooldownHours`/`MaxCooldownHours`, `soundRange` (16),
  `soundStartMs`, `soundRepeatMs`, `soundChance` (`1.01f`), `WhenSwimming`,
  `WhenInEmotionStates`/`WhenNotInEmotionStates` (and singular obsolete forms split on `|`),
  `duringDayTimeFrames`, `DayTimeFrameInaccuracy` (`0.15f`), `EntityLightLevels`
  (`{0, 32}`), `EntityLightLevelType`, `TemperatureRange`.
- Initial cooldown: `cooldownUntilMs = now + initialMinCoolDown + Rand.Next(initialMax - initialMin)`,
  defaulting to `MinCooldownMs`/`MaxCooldownMs`. `Rand.Next` of a negative number throws,
  so `maxcooldown < mincooldown` crashes the constructor.
- `timeout` from `timeoutSec`, default `defaultTimeoutSec = 30.0`.
- `animation`: lowercased, looked up in `entity.Properties.Client.Animations` by
  `a.Code == code`. Found: used (cloned if `animationSpeed` given). Not found: a fresh
  `AnimationMetaData { Code = code, Animation = code, AnimationSpeed }` with ease in/out 1.
- `sound`, `finishSound` resolved with prefix `sounds/`.
- Throws on a `temperatureRange` that is not length 2 or `entityLightLevels` not length 2.

`ShouldExecute()` is **abstract** (line 430). The base offers helpers but calls none of them:
`IsOnCooldown()` (ms and calendar-hour cooldown), `PreconditionsSatisfied()` (swimming,
emotion states, generation, temperature, light level, day frames with random inaccuracy),
`IsInEmotionState`, `timeoutExceeded()`. Vanilla tasks call them themselves, for example
`AiTaskIdle.ShouldExecute` checks `cooldownUntilMs`, `ExecutionChance`, then
`PreconditionsSatisfied()` (AiTaskIdle.cs:124-136), and `AiTaskLookAround.ShouldExecute` is
just `cooldownUntilMs < ElapsedMilliseconds` (AiTaskLookAround.cs:28-31).

`StartExecute()` (432-461): starts `animMeta` via `AnimManager.StartAnimation(animMeta)`,
plays `sound` (optionally delayed), stamps `ExecutionStartTimeMs`, applies tags.
`ContinueExecute(dt)` (463-475): repeats sound, returns false when outside
`duringDayTimeFrames`, otherwise true. `FinishExecute(cancelled)` (477-493):
`ResetCooldown()`, stops `animMeta` **unless its code is `"attack"` or `"idle"`**, plays
`finishSound`, removes tags.

There is also a newer family, `AiTaskBaseR` with typed `AiTaskBaseConfig`
(AiTaskBaseR.cs), used by the `*-r` tasks. Not used by F&F.

### EntityBehaviorEmotionStates (EntityBehaviorEmotionStates.cs)

States come from `states` in the behaviour JSON. `OnEntityReceiveDamage` tries
`alarmherdondamage`, `aggressiveondamage` (+ `aggressivealarmondamage`), `fleeondamage`
(+ `fleealarmondamage`), skipping some damage sources and the `creatureHostility: off`
world setting. `OnGameTick` runs its body every `0.33f` s (line 255), decrements each active
state's `Duration` by `10f * deltaTime` (the per-tick dt, not the accumulated time), and
maintains `WatchedAttributes["stressLevel"]`. `IsInEmotionState(code)` is what
`AiTaskBase.IsInEmotionState` calls.

### What this means for F&F

`FFTaskBase` (src/Entity/AITask/FFTaskBase.cs) seals `ShouldExecute`, `StartExecute`,
`ContinueExecute` and `FinishExecute`:

- `ShouldExecute` (62-94) checks side, `Alive`, its own real-time think interval with a
  per-entity stagger `(EntityId % 97) / 97f`, then `ShouldRun()`. It never calls
  `IsOnCooldown`, `PreconditionsSatisfied` or `ExecutionChance`. So for every `ff*` task the
  JSON keys `mincooldown`, `maxcooldown`, `whenInEmotionState(s)`, `duringDayTimeFrames`,
  `entityLightLevels`, `temperatureRange`, `chance`/`executionChance` and `timeoutSec` do
  nothing. What does work from JSON: `priority`, `priorityForCancel`, `slot`, `id`, and,
  because `StartExecute`/`FinishExecute` call `base`, `animation`, `animationSpeed`, `sound`,
  `finishSound` and `tagsAppliedToEntity`. `ffloiter`'s `chance: 0.15`
  (villager.json:449-451) works only because `AiTaskVillagerLoiter`'s constructor reads it
  itself (AiTaskVillagerLoiter.cs:31).
- The comment at FFTaskBase.cs:76-81 ("The engine only asks a task whether it wants to run
  when it could actually win the slot") is correct per `StartNewTasks`.
- Because `ShouldExecute` is only called when the task could win, and FFTaskBase stamps
  `lastThoughtAt` before calling `ShouldRun`, a task's think clock is consumed whenever it is
  asked and says no, including on a tick where an earlier-listed task just took the slot
  with a lower `PriorityForCancel` (ledger D6).
- The villager's slot 0 holds everything except `ffgoto` (slot 1, villager.json:355-359).
  Slot 0 and slot 1 run concurrently, so a job in slot 0 and its walk in slot 1 tick side by
  side. That is the intended design and it works. The comment at
  AiTaskVillagerSleep.cs:176-180 ("ffgoto outranks it, so being stopped is the normal way a
  trip to bed begins") is wrong about the mechanism: ffgoto is in another slot and can
  never stop ffsleep. The conclusion (do not cancel the walk in `OnStop`) is still right for
  other reasons.
- Current villager.json slot 0 list in evaluation order with `priority / priorityForCancel`:
  ffwander 1.0/1.0, lookaround 0.5 (vanilla, cooldown 4000 to 12000 ms), ffreact 1.95/1.95,
  ffsleep 1.8/1.8, ffhome 1.6/1.6, fflumberjack, fffarmer, ffherder, ffdigger, ffquarry,
  ffminer all 1.7/1.7, ffbuilder 1.75/1.75, fffetchtool 1.78/1.78, ffforager 1.65/1.65,
  ffloiter 0.8 (pfc defaults to 0.8). Slot 1: ffgoto 2.0/2.0. Listing slot 0 in descending
  priority order (react, sleep, fetchtool, builder, jobs, forager, home, wander, loiter,
  lookaround) removes every same-tick start-then-cancel, because once a high task holds the
  slot no lower task is even asked.

---

## 3. Animations

### AnimationManager (VintagestoryAPI, AnimationManager.cs)

- `ActiveAnimationsByAnimCode` (line 22) is a case-insensitive dictionary **keyed by
  `AnimationMetaData.Animation`**, the shape animation name, not the meta code.
- `StartAnimation(string configCode)` (176-188) looks the string up in
  `entity.Properties.Client.AnimationsByMetaCode` (built in `EntityClientProperties.Init`,
  EntityClientProperties.cs:91-101, keyed by meta `Code`, case-insensitive) and returns
  false on a miss. No log.
- `StartAnimation(AnimationMetaData)` (131-174): runs `OnStartAnimation` delegates, returns
  false if the **same meta object** is already active under that animation name (so
  re-starting a still-playing one-shot does not restart it), throws on a null `Code`, sets
  `AnimationsDirty = true` and stores it under `animdata.Animation`.
- `TryStartAnimation(meta)` (122) returns false if the animator has no state for that
  shape animation.
- `StopAnimation(string code)` (190-215): marks dirty on the server, tries
  `Remove(code)` as an animation-name key, and if that misses, removes the first entry whose
  meta `Code == code`. So stop accepts either name.
- `IsAnimationActive(params string[])` (91-101) checks **keys only**, i.e. shape animation
  names.
- `OnServerTick` runs `Animator.OnFrame` on the server every active tick.
  `AnimatorBase.OnFrame` (AnimatorBase.cs:100-160) removes any active key that the shape
  has no animation for, logging once per entity code at **Debug** level ("attempted to play
  an animation code which its shape does not have"). When a running animation finishes
  (`ProgressRunningAnimation` false, e.g. `onAnimationEnd: EaseOut`), it is removed from the
  active map on the server as well, and `OnAnimationStopped` fires.

### Server to client

The server sets `AnimationsDirty`; `PhysicsManager` (line 734) and `ServerUdpNetwork`
(line 195) send active animations, and clear the flag. The client's
`OnReceivedServerAnimations` (AnimationManager.cs:229-294) resolves each by CRC32 first in
`AnimationsByCrc32` (meta codes), then in the shape's own animations by CRC, creating an
ad-hoc meta if needed. For non-player entities it then removes any locally active animation
that the server did not send, unless it is `ClientSide` or was started by a trigger.

Client-only triggers: `EntityAgent.OnGameTick` on the client (EntityAgent.cs:513-580)
computes `CurrentControls` from server controls and starts/stops metas with `triggeredBy`
(`onControls`, `defaultAnim`). The `defaultAnim` meta (the villager's `idle`) is stopped while
any non-default `Average`-blend animation is active and restarted otherwise.

### Engine-started animations

- `Entity.ReceiveDamage` starts meta `"hurt"` when damage is above `0.05f` (Entity.cs:750-756).
- `Entity.Die(Death)` clears the active map and starts `"die"` (Entity.cs:1742-1743).
- `EntityAgent.doMount` calls `AnimManager.StopAllAnimations()` then starts the seat's
  `SuggestedAnimation` (EntityAgent.cs:249-262). `EntityAgent.OnGameTick` keeps the mounted
  animation in step with `MountedOn.SuggestedAnimation` (lines 491-511). `TryUnmount` stops
  it.

### Why an animation may never play

1. `StartAnimation("name")` was given a shape animation name instead of a meta code. It
   returns false silently.
2. The shape has no animation by that name. Removed on the next frame, Debug log only.
3. The task JSON `animation` names a code not in the entity's `animations` list. AiTaskBase
   builds a meta whose `Animation` is the same string, so it plays only if the shape has an
   animation with exactly that name.
4. Restarting the identical meta while it is still active returns false.
5. A mount (`doMount`) or death stops everything.
6. `AiTaskBase.FinishExecute` never stops metas coded `attack` or `idle`.

### What this means for F&F

villager.json:295-312 declares `hurt -> hit`, `run -> sprint`, `sleep -> lie`,
`sit -> sitidle`, `hammer -> hammerhit`, `mine -> pickaxe`, `smith -> smithing`. The seraph
shape (assets/game/shapes/entity/humanoid/seraph-faceless.json) has all of `hit`, `sprint`,
`lie`, `sitidle`, `hammerhit`, `pickaxe`, `smithing`, plus `swordhit`, `axechop`, `hoe`,
`shoveldig`, `scythe` and its own `hurt`. Shape `hit` is 15 frames,
`onActivityStopped: PlayTillEnd`, `onAnimationEnd: EaseOut`; shape `hurt` is 30 frames with
the same handling.

- `StartAnimation("hit")` at AiTaskVillagerReact.cs:103, AiTaskVillagerBuilder.cs:164 and
  AiTaskVillagerWork.cs:1104 always returns false (D5). `IsAnimationActive("hit")` at
  AiTaskVillagerWork.cs:1103 is the correct guard **after** the fix, because the active map
  is keyed by shape name.
- The fix should not be `StartAnimation("hurt")`: the engine already fires `hurt` on every
  hit taken, so the villager's swing would look exactly like flinching, and while a hurt is
  still playing a swing cannot restart it (same meta object). Add a dedicated meta, for
  example `{ code: "swing", animation: "swordhit" }` or `axechop`/`hammerhit` per trade, and
  start it by that code.
- `AiTaskVillagerGoto` starts `walk`/`run` by meta code (AiTaskVillagerGoto.cs:99) and stops
  them on stop and on replan. `run` maps to `sprint`, and stop works by meta code thanks to
  `StopAnimation`'s fallback.

---

## 4. Movement: PathTraverserBase and WaypointsTraverser

### PathTraverserBase (VSEssentials, PathTraverserBase.cs)

Fields: `target`, `OnGoalReached`, `OnStuck`, `stuckCounter`, `Active`, `movingSpeed`,
`curTurnRadPerSec`, `TargetDistance`. The short `NavigateTo(target, speed, onGoal, onStuck,
onNoPath, mhdistanceTolerance, creatureType)` forwards with `targetDistance = 0.12f`,
`giveUpWhenNoPath = false`, `searchDepth = 10000` (line 37). The base `NavigateTo` just
`WalkTowards`. `WalkTowards` resets `stuckCounter`, stores callbacks and speed, sets
`Active = true`, calls `BeginGo()`.

### WaypointsTraverser (VSEssentials, Vintagestory.Essentials/WaypointsTraverser.cs)

- Constructor reads `Properties.Server.Attributes["pathfinder"]` for `minTurnAnglePerSec`
  and `maxTurnAnglePerSec`, defaults `250` and `450` (lines 91-99).
- `NavigateTo(..., searchDepth = 999, ...)` (112-132): if the entity's own block
  `IsNotTraversable`, `HandleNoPath()`. Otherwise **synchronous** `FindPath` through
  `PathfindSystem.FindPathAsWaypoints`, then `AfterFoundPath()`.
- `FindPath` (208-214): `stepHeight = ControlledPhysics.StepHeight ?? 0.6f`;
  `maxFallHeight = FallDamage ? min(8, round(3.51 / max(0.01, FallDamageMultiplier))) - (int)(movingSpeed * 30) : 8`.
  Note `movingSpeed` here is the previous journey's speed; the new one is in
  `movingSpeed_New` until `AfterFoundPath`.
- `NavigateTo_Async` (156-180) enqueues a `PathfinderTask` on `PathfindingAsync` and returns
  true immediately; `OnGameTick` waits for `Finished`. Its `PreparePathfinderTask` uses a
  different fall rule: `4 - (int)(movingSpeed * 30)` with fall damage, or `12` if
  `attributes.reckless` (lines 224-242).
- `AfterFoundPath` appends the exact desired target as the final waypoint.
  `HandleNoPath` makes a one-waypoint list of the target, starts walking straight at it,
  and if an `onNoPath` callback was given sets `Active = false` and calls it.
- `BeginGo` sets `Controls.Forward` and `ServerControls.Forward`, picks a turn rate between
  min and max times `0.87266463f`.
- `OnGameTick` (342-480):
  - Waypoint reached test `IsNearTarget` checks the current and next two waypoints:
    horizontal squared distance plus `max(0, dy² - (entity above ? 1.0 : 0.5))`, against
    `TargetDistance²`.
  - When the index passes the end: `Stop()` then `OnGoalReached`.
  - Stuck detection: per tick `stuckCounter++` if collided horizontally while not rising,
    if near horizontally but not reached (land animals), or if collided horizontally with
    no waypoint progress for `2000` ms, or randomly when barely moved over the last 0.2 s.
    Every `2` s, if the squared distance to target changed by under `0.1`, add `30`.
    `stuckCounter > 60 / OverallSpeedMultiplier` (`OverallSpeedMultiplier = 1f`,
    GlobalConstants.cs:42) calls `Stop()` and `OnStuck`.
  - Steering: yaw turns at most `curTurnRadPerSec * dt * movingSpeed`; `WalkVector` is set
    to the facing direction times `speed / max(1, |angleDiff| * 3)`, slowed to
    `movingSpeed * max(sqDist, 0.2)` inside 1 block. Swimming and underwater habitats set
    `FlyVector`.
- `Stop()` clears `Forward`, zeroes `WalkVector`, resets counters.

The traverser does not start or stop any animation. Vanilla tasks do that via their
`animation` field.

### Step height (EntityBehaviorControlledPhysics)

`SetProperties` reads `stepHeight` (default `0.6f`), `stepUpSpeed` (`0.07f`),
`climbUpSpeed` (`0.07f`), `climbDownSpeed` (`0.035f`), `climbAnywhereStepThreshold`
(`0.375f`) from the behaviour JSON (ControlledPhysics.cs:164-170). On the server the
behaviour registers itself with `AddPhysicsTickable`; `OnPhysicsTick` returns early for a
mounted entity after snapping it to `MountedOn.SeatPosition` (550-565, 583-600).
`PModuleOnGround` turns `controls.WalkVector` into motion (PModuleOnGround.cs:62-79).

### What this means for F&F

F&F does not use `WaypointsTraverser`. `AiTaskVillagerGoto` steers directly: snaps
`Pos.Yaw` to the waypoint each tick, sets `Controls.WalkVector` to `moveSpeed` in that
direction (AiTaskVillagerGoto.cs:131-136), counts a node reached at horizontal squared
distance `1.4` and arrival at `2.0` (lines 31-32), and fails "stuck" after 3 consecutive
`1.5` s windows with under `0.09` squared blocks of movement (33-34, 148-164). Differences
from vanilla worth knowing:

- No turn rate limit and no slow-down near nodes. Fine for villagers, but a yaw snap every
  tick is why they can pivot on the spot.
- Node and arrival tests ignore Y entirely. A waypoint on the floor above or below counts
  as reached when standing under or over it.
- Speeds are not multiplied by `GlobalConstants.OverallSpeedMultiplier`, unlike vanilla.
- The vanilla traverser still exists on every villager and is ticked first each tick; it is
  inert while `Active` is false.
- villager.json sets `controlledphysics.stepHeight: 1.05` on both sides
  (villager.json:290, 324), while the vendored A* hardcodes `stepHeight = 1.2f`
  (VillagerAStarNew.cs:40). The A* will plan onto ledges whose collision top is between 1.05
  and 1.2 above the floor that physics cannot climb. Vanilla reads the behaviour's value.

---

## 5. Pathfinding: Vintagestory.Essentials

### PathfindSystem (PathfindSystem.cs)

Server-only ModSystem owning one `AStar`. Signatures:

```
List<PathNode> FindEscapePath(start, fleeFromPos, minFleeDist, maxFallHeight, stepHeight, collBox,
                              int searchDepth = 9999, creatureType)   // ignores searchDepth, passes 9999
List<PathNode> FindPath(start, end, maxFallHeight, stepHeight, collBox, creatureType)
                              // fixed searchDepth 9999, mhdistanceTolerance 1
List<Vec3d>    FindPathAsWaypoints(start, end, minFleeDist, maxFallHeight, stepHeight, collBox,
                              int searchDepth = 9999, int mhdistanceTolerance = 0, creatureType)
```

It runs on the calling thread. Called from an AI task, that is the server main thread.

### AStar (AStar.cs)

- Constructor: its own `GetCachingBlockAccessor(synchronize: true, relight: true)`.
- `FindPathOrEscapePath` (58-118):
  - refuses a collision box over 100 on any axis;
  - **`blockAccess.Begin()`** at the start of every search;
  - random probe offset `0.3 + rand * 0.4` in X and Z;
  - open set is a `PathNodeSet` (4 buckets, linear scan of bucket tails), closed set a
    `HashSet<PathNode>`;
  - loop ends with null when `NodesChecked++ > searchDepth` (one count per expansion);
  - goal test: exact node, or within `mhdistanceTolerance` on all three axes; flee mode
    returns the first node further than `minFleeDist` from start;
  - 8 neighbours from `Cardinal.ALL` (Cardinal.cs:28), all with `Y = 0`. **No vertical
    neighbour generator**: vertical movement only comes from the step-up and fall handling
    inside `traversable`. Vanilla A* cannot path up a ladder either.
- Cost: `PathNode.distanceTo` is octile in X/Z, ignoring Y
  (`straight + 1.4142137 * diagonal`, PathNode.cs:68-77). `g = parent.g + dist + extraCost`;
  `h = distanceTo(goal)` (flee mode: `1 + minFleeDist - dist`). Ties broken on `hCost`.
- `traversable(node, stepHeight, maxFallHeight, collBox, fromDir, ref extraCost)` (127-267):
  - If the box at the node does not collide: walk down. Each level reads the solid layer
    below; `!CanStep` fails. **A liquid in the fluid layer below is accepted as a floor**
    (swimming), adding its traversal cost (`BlockWater.GetTraversalCost` returns `5f`, or
    `99999f` if boiling, BlockWater.cs:182-193). Ice counts as the floor block. A block with
    collision boxes is the floor (adds its cost). Otherwise drop one, fail if the box now
    collides, decrement `maxFallHeight`, fail below zero.
  - Diagonals: probe half a block back toward the parent and fail on collision; for
    `Humanoid`, add the traversal costs of the two corner cells minus 1 each.
  - If the box collides at the node: step-up attempt. Reads the most-solid layer
    (`GetBlock(pos, 4)`), fails on `!CanStep` or cost over `10000f`, takes the block's
    highest collision `Y2`, tests the box at `node.Y + stepHeight + (Y2 - 1)`, and on
    success raises the node by `(int)(1 + Y2 - 1)`.
- `Block.GetTraversalCost` default (Block.cs:1463): `humanoidTraversalCost` for Humanoid
  (from block attribute, default `1f`, Block.cs:269), else `(1 - WalkSpeedMultiplier) * 2`.
  Survival assets set `humanoidTraversalCost: 100` on chairs, chests, firepits, storage
  vessels and slanted roofing, `1000` on palisade stakes (assets/survival/blocktypes, 24
  files). Anything over `10000` is impassable.
- **No door handling at all.** Closed doors have collision boxes from
  `BEBehaviorDoor.ColSelBoxes` (BlockBehaviorDoor.cs:373-377), so vanilla paths treat them
  as walls.

### PathfindingAsync (PathfindingAsync.cs)

Server ModSystem implementing `IAsyncServerSystem`, with two `AStar` instances (one per
thread). `AddServerThread("ai-pathfinding", this)` with `OffThreadInterval() => 5` ms;
the thread processes up to `100` queued tasks per pass. **But** a main-thread listener every
`20` ms drains the queue itself whenever it holds more than one task, up to `1000` per call
(lines 102-126), and that path omits the creature type. Under load, "async" paths run on the
main thread.

### What this means for F&F: the vendored pathfinder

`src/Core/PathfindingSystem.cs` owns one `VillagerPathfind` for the server, which owns one
`VillagerAStarNew` and one `ICachingBlockAccessor(synchronize: true, relight: false)`
(VillagerPathfind.cs:21). The only caller is `AiTaskVillagerGoto.OnStart`
(AiTaskVillagerGoto.cs:81-82), which runs inside `StartNewTasks` or from `OnTick` on a
replan. Compared with vanilla:

| | vanilla `AStar` | `VillagerAStarNew` |
|---|---|---|
| search limit | `searchDepth` param, 999 via traverser, 9999 via PathfindSystem | `12000` default (VillagerAStarNew.cs:91) |
| `Begin()` on the cache | every search | never |
| step height | from `controlledphysics` | const `1.2f` (line 40) |
| max fall | formula, 4 for a default humanoid at walk speed | const `2` (line 44) |
| collision box | `entity.CollisionBox` | hardcoded `(-0.4,0,-0.4)-(0.4,1.8,0.4)` (line 54); villager hitbox is `0.6 x 1.85` (villager.json:7) |
| block below | solid layer, fluid layer checked separately | `GetBlock(pos)` = layer 0: solid if non-air, else fluid |
| water | liquid surface is a floor, cost 5 | water reads as no collision, so treated as a drop; deeper than 2 is impassable; foot liquid +150, head liquid +100 |
| heuristic | octile X/Z | Euclidean 3D (admissible, weaker) |
| doors | none | `door`, `gate`, `multiblock` codes skip the collision probe (lines 81-82, 296); locked doors rejected via reinforcement (300) |
| goal block | must be traversable | `traversable` returns true for the target block with no checks at all (270-273) |

Findings:

- **Closed doors are planned through and never opened.** `forceTraversable` skips
  `CollisionTester` for any block whose code contains `door`, `gate`, `ladder` or
  `multiblock`. Nothing in `src/` calls `BEBehaviorDoor.ToggleDoorState` or otherwise opens
  a door (grep for `door` outside `ThirdParty`). Physics then collides with the closed door
  and `AiTaskVillagerGoto` fails "stuck" after about 4.5 s. Also, `trapdoor` contains
  `door`, and `multiblock` matches every multiblock filler, not just large gates.
  To open a door: `BEBehaviorDoor.ToggleDoorState(IPlayer byPlayer, bool opened)`
  (BEBehaviorDoor.cs:311). It dereferences `byPlayer.WorldData` when the
  `breakOnTriggerChance` roll succeeds, and `door-crude` has `0.08`
  (assets/survival/blocktypes/wood/woodtyped/door.json:54-56), so passing null can throw
  for crude doors.
- **Stale chunk reads.** `BlockAccessorCaching.GetBlockId` (BlockAccessorCaching.cs:31-84)
  reuses a cached chunk object while the chunk index matches. On unload the server calls
  `WorldChunk.Dispose()`, which swaps its data for `datapool.BlackHoleData`, an empty
  `ChunkData` (WorldChunk.cs:442-454, ChunkDataPool.cs:40; called from
  ServerSystemUnloadChunks.cs:248). A held reference therefore reads as all air until the
  cache moves to another chunk. `Begin()` (line 220) resets both indices. One call at the
  top of `FindPath` settles ledger D13.
- The closed-set test runs before `traversable()`, which then moves the node up or down
  (lines 125, 128, 367, 423). A node that was stepped or dropped can therefore re-enter the
  open set at a Y already closed. Vanilla has the same ordering.
- The A* only runs on the main thread, one shared instance, synchronously from task start.
  Vanilla shows the off-thread pattern is acceptable for block reads: `PathfindingAsync`
  gives each thread its own `AStar` with its own caching accessor. A port would need a
  per-thread `VillagerAStarNew` and an owner passed per call, which also fixes D3.

---

## 6. Mounting, beds, sleep

### Interfaces

`IMountable` (IMountable.cs): `Seats`, `Position`, `StepPitch`, `Controller`, `OnEntity`,
`ControllingControls`, `AnyMounted()`. `IMountableSeat`: `SeatId`, `PassengerEntityIdForInit`,
`DoTeleportOnUnmount`, `Passenger`, `MountSupplier`, `SuggestedAnimation`,
`SkipIdleAnimation`, `SeatPosition`, `Controls`, `MountableToTreeAttributes`, `DidMount`,
`DidUnmount`, `CanMount`, `CanUnmount`.

### EntityAgent mount flow (EntityAgent.cs)

- `TryMount(seat)` (178-216): fails if `!seat.CanMount(this)`; copies controls; if already
  mounted elsewhere, unmounts first (suppressing that seat's teleport); `doMount(seat)`;
  writes `WatchedAttributes["mountedOn"]` from `MountableToTreeAttributes` and marks it dirty.
  **No distance check.** Nothing requires the entity to be near the seat.
- `doMount` (247-262): `MountedOn = seat`, `controls.StopAllMovement()`,
  `AnimManager.StopAllAnimations()`, start `SuggestedAnimation`, `seat.DidMount(this)`.
- `TryUnmount()` (266-302): fails if `!CanUnmount`; stops the mounted animation; clears
  `MountedOn`; `seat.DidUnmount(this)`; `WatchedAttributes.RemoveAttribute("mountedOn")`,
  which marks **all** watched attributes dirty.
- On load, `EntityAgent.Initialize` (143-155) registers the `mountedOn` listener and, if the
  attribute is present, resolves the seat through `ClassRegistry.GetMountable` and calls
  `TryMount` again. `ToBytes` (674-688) rewrites the attribute from `MountedOn` on save.
- `EntityAgent.OnGameTick` keeps the seat's suggested animation running (491-511).

### BlockBed and BlockEntityBed (VSSurvivalMod)

- Asset: `bed-{material}-{part}-{side}`, `part` in `head, feet`, block entity only on the
  head: `entityClassByType: { "*-head-*": "Bed" }`
  (assets/survival/blocktypes/wood/bed.json:4-9).
- Placement (`BlockBed.TryPlaceBlock`, BlockBed.cs:22-50): head at `feet + dir`, both coded
  with `dir.Opposite`. So from the feet, the head is at
  `feetPos.AddCopy(BlockFacing.FromCode(LastCodePart()).Opposite)`, which is what
  `OnBlockInteractStart` uses (line 59). `BlockBed.GetMountable` uses `AddCopy(facing)` for
  feet (line 20), which is the wrong direction, but it is only ever called with the head
  position written by `MountableToTreeAttributes`, so that branch never runs.
- Player use (`OnBlockInteractStart`, 52-92): claim check, head lookup, refuse if
  `MountedBy != null`, refuse if `tiredness <= 8`, refuse in a temporal storm when
  `temporalStormSleeping` is `0`, else `TryMount`. These checks are in the block's interact
  path only. Calling `TryMount` on the block entity directly, as F&F does, skips all of
  them except `CanMount`.
- Removal (`OnBlockRemoved`, 94-112): the head unmounts its sleeper; whichever half is
  removed clears the other half with `BlockAccessor.SetBlock(0, otherPos)`.
- `BlockEntityBed` (BlockEntityBed.cs):
  - `SuggestedAnimation` is its own meta `{ Code = "sleep", Animation = "lie" }` (37-41),
    not the entity's.
  - `CanMount => !AnyMounted()`, `CanUnmount => true` (313-326).
  - `DidMount` (262-301): if someone else is in it, unmounts the newcomer; otherwise records
    `mountedByEntityId`/`mountedByPlayerUid`, registers `RestPlayer` every `200` ms on the
    server, and `MarkDirty()`.
  - `RestPlayer` (174-196): if `temporalStormSleeping` is `0` and
    `SystemTemporalStability.StormStrength > 0`, `MountedBy.TryUnmount()`. If the sleeper
    has a `tiredness` behaviour, reduces it and unmounts at zero. **An entity without
    `tiredness` is never woken by the bed.**
  - `DidUnmount` (227-260): unless the block was broken, teleports the entity to the first
    free spot among the four horizontal neighbours of the head, then of the block in front
    of it, using the entity's `SelectionBox`. It does **not** consult
    `DoTeleportOnUnmount`. Clears the ids and the listener.
  - `Initialize` (140-162): if ids were saved and the entity is loaded, calls
    `entity.TryMount(this)`.

### What this means for F&F

`AiTaskVillagerSleep` (src/Entity/AITask/AiTaskVillagerSleep.cs):

- Beds are registered at the head only (VillageRegistry.Facilities.cs:95-100), which is the
  half with the block entity, so `GetBlockEntity(bedPos)` normally succeeds.
- `TryGetIntoBed` (139-169) mounts via `entity.TryMount(seat)`. Because there is no
  distance check in the engine, the 1.8 block arrival radius is purely the mod's choice.
- **Persisted mount, unpersisted flag.** A villager saved or unloaded while in bed has
  `mountedOn` in its watched attributes and the bed has `mountedByEntityId`; on load one of
  `EntityAgent.Initialize` or `BlockEntityBed.Initialize` remounts it. The task's
  `mounted` field starts false. At night `TryGetIntoBed` sees `bed.AnyMounted()` (by the
  villager itself) and returns; in the morning `OnStop` only unmounts `if (mounted)`
  (line 173), and the bed never wakes a villager without `tiredness`. Nothing else in
  `src/` calls `TryUnmount` (grep). Result: the villager stays in bed until a temporal storm
  or a broken bed. Physics keeps snapping a mounted entity to the seat, so every job's walk
  then fails "stuck". Fix: in `OnStart`/`OnTick`, set `mounted = entity.MountedOn is BlockEntityBed`,
  and in `OnStop` unmount whenever `entity.MountedOn` is a bed, not only when the flag says so.
- During a storm the mount/unmount cycle (D2) costs, per cycle, a teleport, a block entity
  `MarkDirty`, and a **full entity packet** because `TryUnmount` removes a watched
  attribute.

---

## 7. Ledger cross-check

Section D items D8 to D15 are the eight bullets under "D8 to D15. Lower", numbered in order.

- **D1 (sleep holds the slot at the bed).** Confirmed. AiTaskVillagerSleep.cs:104-108
  returns true unconditionally once within `BedArrivalBlocks = 1.8f` (FFConfig.cs:283), and
  the 120 s timeout is only read in the far branch. Rate: AI ticks at the entity tick, about
  30 Hz (`ServerConfig.TickTime = 33.333332f`). One extra cause the ledger does not list:
  after a save/reload the villager is already mounted and `AnyMounted()` is true for
  itself (section 6).
- **D2 (storm mount loop).** Confirmed. `BlockEntityBed.RestPlayer` every 200 ms unmounts in
  a storm when `temporalStormSleeping` is `0`; `DidUnmount` teleports to an adjacent free
  block regardless of `DoTeleportOnUnmount`; the task re-mounts next tick because the
  teleport target is within 1.8 of the head. Missing cost: `TryUnmount` calls
  `WatchedAttributes.RemoveAttribute("mountedOn")`, which marks all attributes dirty, so
  every cycle also sends a full entity packet.
- **D3 (crowd policy dead).** Confirmed. `owner` is only set by the constructor parameter,
  and `VillagerPathfind` constructs without one (VillagerPathfind.cs:22); no other
  assignment in `src/`. `RefreshOccupiedCells` returns at line 158.
- **D4 (12,000 expansion synchronous A*).** Confirmed. Default `searchDepth = 12000`
  (VillagerAStarNew.cs:91), 8 neighbours each (`Cardinal.ALL` length 8), no spatial bound,
  called from `AiTaskVillagerGoto.OnStart` on the main thread. For scale: vanilla's
  traverser defaults to 999 and `PathfindSystem` to 9999, and vanilla offers
  `PathfindingAsync`. The "water deeper than 2" claim is right and the reason is that layer 0
  below returns the water block, which has no collision box, so it is treated as a drop.
- **D5 (swing animation never plays).** Confirmed: `StartAnimation(string)` looks up
  `AnimationsByMetaCode`. Correction to the fix: do not use `"hurt"`, which the engine
  itself starts on every damage taken (Entity.cs:755); add a dedicated meta. The Work
  call is now at AiTaskVillagerWork.cs:1104, and the guard at 1103 using
  `IsAnimationActive("hit")` is correct as written because that method checks shape names.
- **D6 (task list order).** Confirmed in full against `StartNewTasks`. The `ffhome`
  clock-consumption case requires the earlier task to hold the slot with
  `PriorityForCancel` below 1.6, which `ffwander` (1.0) does.
- **D7 (sleep mounts a neighbour's bed).** Confirmed, narrower than stated. Beds are stored
  at the head, so the neighbour scan only runs when the head has no `BlockEntityBed`: the
  assigned bed was broken and not yet rescanned, or its chunk is not loaded. Then any
  adjacent head is taken. The engine's own rule for the other half is
  `feetPos.AddCopy(facing.Opposite)` (BlockBed.cs:59), not "any neighbour".
- **D8 (ReturnHome `failures`).** Confirmed (AiTaskVillagerReturnHome.cs:140-152); mod-only.
- **D9 (SetHand rebuilds both hands).** Engine half confirmed: `MarkPathDirty` invokes
  listeners synchronously on whichever side calls it (SyncedTreeAttribute.cs:52-66).
- **D10 (personality listener prefix).** Confirmed: `path.StartsWithOrdinal(listener.path)`
  (SyncedTreeAttribute.cs:58).
- **D11 (DevStats naming).** Mod-only, not re-checked here.
- **D12 (dead pathfinder surface, no ladders, hardcoded box).** Confirmed. Add: vanilla A*
  has no vertical neighbours either, so ladder climbing is not something either pathfinder
  does. The hardcoded box is `0.8 x 1.8` against a villager hitbox of `0.6 x 1.85`.
- **D13 (caching accessor).** Settled. The server does not recycle `WorldChunk` objects; it
  disposes them and their `Data` becomes an empty `BlackHoleData`, so a cached reference to
  an unloaded chunk reads as air until the cache index changes. `Begin()` at the top of
  `FindPath` fixes it; vanilla does exactly that.
- **D14 (snow).** Settled. `snowblock` has `replaceable: 990`
  (assets/survival/blocktypes/liquid/snowblock.json:23) and `blockmaterial: "Snow"`, and
  `snowlayer` has `replaceable: 6100` (snowlayer.json:78). So the `>= 6000` test already
  covers snow layers and the `Snow` material clause in Ground.cs:43 only ever excludes full
  snow blocks, which is the bug the ledger suspected.
- **D15 (mutter rate).** Not checked; `EntityTalkUtil` is outside this file.
- **B1.** `Entity.Die` spawning drops only for `Death`: confirmed (Entity.cs:1731-1741).
  Corrections: `EntityBehaviorHarvestable` is in **VSEssentials**
  (Vintagestory.GameContent/EntityBehaviorHarvestable.cs), not VSSurvivalMod. Its drops are
  `typeAttributes["drops"]` read server-side in `Initialize` (line 324), confirmed. It does
  not override `GetDrops`, confirmed. For the planned fix: `SetHarvested(IPlayer, float)`
  calls `GenerateDrops(byPlayer)`, which does `byPlayer.Entity.Stats.GetBlended(...)` with no
  null check unless the entity is `isMechanical` (lines 393-397), so a server-side call with
  a null player throws. The stacks land in the behaviour's `inv` and
  `WatchedAttributes["harvestableInv"]`.
- **B2.** `Die(Removed)` skips `TriggerEntityDeath`, drops and `OnEntityDeath`: confirmed.
  Add: `EntityAgent.Die` sets `AllowDespawn = true` for any non-`Death` reason, so even an
  animal with `deaddecay` vanishes the same tick; the despawn event still fires. The
  `ownedby` tree is real: `EntityBehaviorOwnable` reads and removes
  `WatchedAttributes.GetTreeAttribute("ownedby")` (EntityBehaviorOwnable.cs:33-51).

### CLAUDE.md engine notes

- "`AiTaskManager.StartNewTasks` iterates tasks in JSON list order and re-reads the slot each
  iteration, so a task listed later can preempt one started earlier on the same tick." Code
  agrees. Missing: `ShouldExecute` is only called when `Priority > holder.PriorityForCancel`
  (strict), negative priorities are skipped, `shuffle: true` would randomise the order, and
  sorting the JSON by descending priority makes the ordering problem disappear for a single
  slot. No other note in "Engine notes worth keeping" touches this file's systems, and none
  is contradicted.

### Engine facts not in the ledger or CLAUDE.md

1. `AiTaskBase.ShouldExecute` is abstract and the base checks nothing, so cooldown, emotion,
   day-frame, chance and timeout JSON on `ff*` tasks is ignored. `animation`, `sound` and
   tags do work because FFTaskBase calls `base.StartExecute`/`FinishExecute`.
2. Entities beyond 128 blocks (3D) of every player are `Inactive` and their task AI does not
   tick.
3. `StartAnimation(string)` uses meta codes; `IsAnimationActive` and the active map use
   shape names; unknown shape names are dropped with a Debug-level log.
4. The vendored A* force-passes doors, gates, ladders and multiblocks, and nothing opens
   doors.
5. Bed mounts persist across save and reload on both the entity and the bed; the bed never
   wakes an entity without `tiredness`.
6. `TryMount` has no range check; `BlockBed`'s tiredness and storm checks live only in the
   player interact path.
7. Behaviours initialise in JSON order; `emotionstates` must precede `taskai` for tasks to
   see it. Unknown behaviour codes log only a Notification.
8. `RemoveAttribute` on watched attributes forces a full entity packet; every setter fires
   listeners and queues sync even when the value is unchanged.
9. `PathfindingAsync` falls back to the main thread whenever more than one request is
   queued.
10. A task's own `Priority > priorityForCancel` makes it restart itself every tick that its
    `ShouldExecute` returns true.

## 8. Spawning, light and rifts

Read from the 1.22.7 assemblies (December 2026), for E9's street lights.

**Where the light check lives.** Not in `ServerSystemEntitySpawner`. `CanSpawnAt_offthread`
finds a cell the creature fits in and asks `player.Entity.CanSpawnNearby`, which
`SystemTemporalStability` (VSSurvivalMod) sets for every player. That method reads the light
at the spawn position (the cell the creature stands in, `(x + 0.5, y + collision top, z + 0.5)`)
with the type's `lightLevelType` and refuses outside `minLightLevel..maxLightLevel`.
`GetLightLevel` with `OnlyBlockLight` returns the block light alone (bits 5 to 9 of the packed
light), so daylight never counts for it.

**Drifters, shivers and bowtorn** carry `spawnCloserDuringLowStability`, and for them:
- The light is multiplied by a factor that is 1 for a stable player in calm weather and falls
  towards 0 with low temporal stability and with `stormGlitchStrength`. In a temporal storm,
  lighting stops nothing.
- If the cell's **sunlight is 16 or more** (open to the sky), they spawn by day only within 6
  blocks of a rift at 7% odds, and by night only within 20 blocks of one.
- Otherwise (under cover, underground) the normal light rule and player distance apply, and
  below half stability they spawn within 10 blocks of the player.

**Rifts** (`ModSystemRifts`) open 16 to 196 blocks from a player and not where block light is
3 or more at the rift's cell or either of the two above it (`canSpawnRiftAt`). A fuelled
`BlockEntityRiftWard` cancels 97.5% of rifts opening within its `protectionDistance` (50 by
default) horizontally.

**How block light spreads** (`ChunkIlluminator`, VintagestoryLib). Breadth first from each
source through the six faces; each step costs 1 plus the entered block's `lightAbsorption`
(air 0). A cell's level is the brightest single source reaching it (`RecalcBlockLightAtPos`
takes the max; colours are blended, levels are not added). So reach is a Manhattan diamond:
a torch at 14 gives 8 or more within 6 steps and 3 or more within 11.

**Torches** (`blocktypes/wood/torch.json`): light 14 (cloth 15); lit torches turn into a
`burnedout` block that drops nothing after 24 (crude), 48 (basic) or 72 (cloth) in-game hours,
through `transientProps`. **Torch holders** (`BlockTorchHolder`, `BlockEntityTorchHolder`): the
block entity is an empty class and the filled holder is a plain block at light 14, so a torch
in a holder never burns out. Two brass plates make two holders.

**What it means for F&F.** Under open sky, light's job is keeping rifts out (3 or more
everywhere); under a roof, keeping block light above 7. Holders end the relighting chore.
Spacings in `docs/BUILD_ORDER.md` E9 are worked from these rules and still need checking in
game.

# 07. Animals: breeding, domestication, troughs, harvesting, death

How Vintage Story 1.22.7 animals breed, grow, eat, get tamed, get killed and get butchered,
read from the decompiled assemblies and the survival asset JSON. Everything here was checked
against code or JSON; where a thing does not exist in 1.22.7 it says so. The herder
(`src/Entity/AITask/AiTaskVillagerHerder.cs`) is the only F&F code that touches this layer
today, and it is wrong in several places that the code below makes plain.

Source roots used: `decomp/VSEssentials`, `decomp/VSSurvivalMod`, `decomp/VintagestoryAPI`,
`decomp/VintagestoryLib`, and `D:\Vintagestory\assets\survival\entities\animal\`.

---

## 1. What livestock exists in 1.22.7

Files under `assets/survival/entities/animal/`:

| Entity code (first part) | File | Variant groups |
|---|---|---|
| `chicken` | `bird/chicken-adult.json` | age: `hen`, `henpoult`, `rooster`, `roosterpoult` |
| `chicken-baby` | `bird/chicken-baby.json` | none |
| `goat` | `mammal/hooved/goat-adult.json`, `goat-baby.json` | type (11 breeds), age, gender |
| `sheep` | `mammal/hooved/sheep-adult.json`, `sheep-baby.json` | type: `bighorn`, `mouflon`; age; gender |
| `pig` | `mammal/hooved/pig-adult.json`, `pig-baby.json` | type: `eurasian`, `redriver`, `warthog`; age: `adult`, `elder` (baby in its own file); gender |
| `hare` | `mammal/hare-adult.json`, `hare-baby.json` | type, age, gender |
| `deer`, `gazelle`, `semitameddeer`, `tameddeer` | `mammal/hooved/` | elk/moose are `deer-moose-*` and `tameddeer` |

Things that do **not** exist in 1.22.7, checked by grepping all of `assets/`:

- **No cow, aurochs or cattle entity.** The only `cow` strings are a bone block
  (`bonyremains-cowskull`), a vessel pattern and paintings.
- **No rabbit entity.** Only `hare`.
- **No `bighorn` entity code.** Bighorn is a sheep breed: `sheep-bighorn-adult-male`.
- **No `EntityBehaviorTaming`, no `EntityBehaviorAnimalWeight`, no `EntityBehaviorDomestication`.**
  Taming is the `generation` watched attribute (section 4). Weight lives inside
  `EntityBehaviorHarvestable` (section 7).
- **No name tag for livestock.** `EntityBehaviorNameTag` (VSEssentials) is only attached to
  `humanoid/playerbot.json`, `trader-male/female.json` and `villager.json`. No animal file
  has it and no item in `itemtypes/` writes one.

Every livestock file has an **empty top-level `drops: []`**: goat-adult.json:67,
sheep-adult.json:38, pig-adult.json:61, chicken-adult.json:16, hare-adult.json:30 (an empty
array spread over three lines). The meat lives in the `harvestable` behaviour.

### What this means for F&F

`AiTaskVillagerHerder.IsLivestock` (`AiTaskVillagerHerder.cs:279-290`) matches on
`StartsWith` of `chicken`, `sheep`, `pig`, `goat`, `cow`, `bighorn`, `hare`, `rabbit`.
`cow`, `bighorn` and `rabbit` match nothing in vanilla. `hare` matches a wild animal that
nobody breeds in a pen. Use a whitelist that reflects the real codes, or better, select by
behaviour (`GetBehavior<EntityBehaviorMultiply>() != null || GetBehavior<EntityBehaviorMultiplyBase>() != null`)
plus the ownership tag proposed in section 11.

---

## 2. Breeding: `EntityBehaviorMultiplyBase` and `EntityBehaviorMultiply`

Both in `VSEssentials/Vintagestory.GameContent/`. JSON code `multiplybase` and `multiply`.

### State it keeps

Everything is in `WatchedAttributes["multiply"]` (a tree), so it syncs and saves:
`totalDaysCooldownUntil`, `totalDaysLastBirth` (default -9999), `totalDaysPregnancyStart`,
`isPregnant`. Hunger is a separate tree, `WatchedAttributes["hunger"]`, float `saturation`.

### Defaults (field initialisers)

`EntityBehaviorMultiplyBase`: `MultiplyCooldownDaysMin = 6`, `MultiplyCooldownDaysMax = 12`,
`PortionsEatenForMultiply = 3`, `eatAnyway = false`.
`EntityBehaviorMultiply`: `PregnancyDays = 3`, `RequiresNearbyEntityRange = 5`,
`SpawnQuantityMin = 1`, `SpawnQuantityMax = 2`. The JSON overrides via `Token.Populate(this)`.

On first server init with no tree, the cooldown is set to
`now + Min + rand * (Max - Min)` days (`MultiplyBase.Initialize`), so a freshly spawned
animal cannot breed immediately.

### The loop (`EntityBehaviorMultiply.CheckMultiply`)

Registered with `RegisterCallback(CheckMultiply, 3000)` and re-registered every call, so it
runs every 3 seconds of real time while the entity is loaded and alive.

- Not pregnant: `TryGetPregnant()`:
  1. `if (Rand.NextDouble() > 0.06) return false;` so a 6% roll per 3 s check.
  2. Cooldown must have passed.
  3. `saturation >= PortionsEatenForMultiply`.
  4. If `RequiresNearbyEntityCodes` is set, `GetRequiredEntityNearby()` must find a wildcard
     match within `RequiresNearbyEntityRange` that passes `EntityCanMate` (alive and, if it
     eats, `saturation >= 1`).
  5. `if (Rand.NextDouble() < 0.2) { saturation -= 1; return false; }` a 20% chance to burn
     one portion and fail.
  6. Otherwise `saturation -= PortionsEatenForMultiply`, the male loses 1 saturation
     (floored at 0), `IsPregnant = true`, `TotalDaysPregnancyStart = now`.
- Pregnant and `now - TotalDaysPregnancyStart > PregnancyDays`: roll the litter
  `q = SpawnQuantityMin + rand * (Max - Min)`, set the new cooldown, clear pregnancy, then
  `GiveBirth(q)`.

`GiveBirth`: `while (q >= 1 || rand < q) { q--; spawn }`. Each baby is a random pick from
`SpawnEntityCodes`, placed at the mother's position with a small random motion, and gets
`Attributes["origin"] = "reproduction"` and **`WatchedAttributes["generation"] = mother's generation + 1`**.
The father's generation is ignored.

`spawnEntityCodes` may be an array of `{ code }` objects or a string; `spawnEntityCode`
(singular) is the fallback (`PopulateSpawnEntityCodes`).

### `ShouldEat`

`MultiplyBase.ShouldEat`: true if `eatAnyway`, else `saturation < Portions && cooldown passed`.
`Multiply.ShouldEat` adds `!IsPregnant`. `AiTaskSeekFoodAndEat` consults this (section 5).

### Per-species numbers (JSON)

| Animal | Behaviour | Portions | Pregnancy days | Cooldown days | Litter | Mate needed |
|---|---|---|---|---|---|---|
| goat (female adult) | `multiply` | 10 | 20 | 4 to 11 | 1 to 1 | `goat-{type}-adult-male` within 10; `eatAnyway: true` |
| sheep (female) | `multiply` | 10 | 20 | 4 to 11 | 1 to 1 | `sheep-{type}-adult-male` within 10 |
| pig (female) | `multiply` | 10 | 25 | 6 to 11 | 2 to 6 | `pig-{type}-adult-male` or `-elder-male` within 10 |
| chicken (hen) | `multiplybase` only | 4 | n/a | 0 to 3 | eggs instead (section 8) | rooster for fertile eggs |

Sources: goat-adult.json:358-374, sheep-adult.json:202-217, pig-adult.json:219-234,
chicken-adult.json:142-148.

### Growing up (`EntityBehaviorGrow`, VSEssentials)

Babies carry `WatchedAttributes["grow"]` with `timeSpawned` (total hours). `CheckGrowth`
runs every 3000 ms. When `TotalHours >= timeSpawned + HoursToGrow` (default 96) the baby is
replaced: a new adult entity is created, `BecomeAdult` copies `generation` and sets
`birthTotalDays`, then the baby is removed with `Die(EnumDespawnReason.Expire)` and the
adult spawned. If the adult's spawn box would collide, it waits another 3 s. **The adult has
no `grow` tree** (it is a new entity and the tree is not copied).

`hoursToGrow`: goat baby 336 (goat-baby.json:216), sheep baby 336 (sheep-baby.json:136),
pig baby 168 (pig-baby.json:125), chicken-baby 128 into a poult (chicken-baby.json:106, 9 in
10 become `henpoult`), henpoult 72 and roosterpoult 80 into adults
(chicken-adult.json:149-159).

### What this means for F&F

- A sheep or goat needs 10 portions eaten for one lamb or kid. A trough portion is one
  `QuantityPerFillLevel` of feed (section 5), so one lamb costs 10 trough fills plus the
  20% burn chance. With the herder's `FeedCost = 3` food per fill
  (`AiTaskVillagerHerder.cs:154`) that is at least 30 village food per lamb before the
  pregnancy even starts. That is the real price of a herd and it should be in any balance
  note rather than guessed.
- `AiTaskVillagerHerder.IsAdult` (`:296-307`) is wrong for chickens. A `chicken-henpoult` or
  `chicken-roosterpoult` has a `grow` tree and none of `-baby`, `-chick`, `-lamb` in its
  code, so 24 hours after `timeSpawned` the method calls it adult while the engine gives it
  72 or 80 hours. Poults are culled. The right test is simply "has no `grow` tree": the
  engine only gives that tree to juveniles. Also `-lamb` and `-chick` appear in no 1.22.7
  entity code.

---

## 3. Eating: `AiTaskSeekFoodAndEat` (VSEssentials)

Registered as `seekfoodandeat` in `AiTaskRegistry`.

- Constructor sets `WatchedAttributes["doesEat"] = true` (which `EntityCanMate` reads), reads
  `creatureDiet` from the entity type's attributes, `eatTime` default 1.5, `eatLooseItems`
  default true, `doConsumePortion` default true. `ExecutionChance` default 0.995.
- `ShouldExecute`: at most one POI search per 15000 ms; if the multiply behaviour says
  `!ShouldEat`, it still runs 0.4% of the time (`Rand < 0.996` returns false).
- **Loose items first**: if `eatLooseItems`, it walks `EntityPartitioning` within **10 blocks**
  for an `EntityItem` whose stack the diet accepts, and eats that.
- Otherwise `POIRegistry.GetNearestPoi(pos, 48f, ...)` for POIs of `Type == "food"` that are
  `IAnimalFoodSource` and `IsSuitableFor(entity, Diet)`. A target that failed 4 times is
  skipped for 60 s.
- On reaching it and after `eatTime`: `saturation += targetPoi.ConsumeOnePortion(entity)`,
  `WatchedAttributes["lastMealEatenTotalHours"] = TotalHours` (this feeds weight, section 7).

`CreatureDiet.Matches` (VSEssentials): a `SkipFoodTags` hit refuses; otherwise a matching
`FoodCategories` entry accepts; otherwise any `WeightedFoodTags` code matching the item's
`foodTags` accepts. Diets: goat and sheep `Vegetable, Grain`, skip `rice, parsnip`; pig
`Grain, Fruit, Vegetable, Protein`, skip `rice, parsnip`; chicken `Grain`.

### What this means for F&F

Pigs accept `Protein`. Raw meat dropped on the ground within 10 blocks of a pig gets eaten.
If a cull or a failed delivery ever spills meat with `SpawnItemEntity` near a pig pen, the
pigs eat it. Deliver straight to hands or storehouse.

---

## 4. Generation and domestication

There is no taming behaviour. Domestication is one integer, `WatchedAttributes["generation"]`,
default 0 for worldgen spawns. It is set:

- `+1` per birth (`EntityBehaviorMultiply.GiveBirth`), from the mother only.
- `+1` per egg (`AiTaskSeekBlockAndLay.MakeEggItem` writes `hen gen + 1` into the egg's
  `chick` tree; `BlockEntityHenBox` copies it to the chick).
- Copied on growing up (`EntityBehaviorGrow.BecomeAdult`).
- Set from spawn JSON `generation` (`Entity` around line 2019) or `/entity ... generation`
  (`CmdEntity`).

What reads it (all decompiled):

| Effect | Code | Formula |
|---|---|---|
| Flee range shrinks | `AiTaskFleeEntity.ShouldExecute` | `range * max(0, (10 - gen) / 10)`; 1 if the task has `whenInEmotionState` |
| Melee aggression | `AiTaskMeleeAttack.ShouldExecute` | same factor on attack range; `fullyTamed = gen >= 10`, which ignores non-attacking players |
| Idle "stop when player near" range | `AiTaskIdle` | `stopRange * max(0, (tamingGenerations - gen) / tamingGenerations)`, `tamingGenerations` default 10 |
| `tamed` entity attribute | `AiTaskBaseTargetable.GetOwnGeneration` | adds 10 (the tamed elk) |
| Task gates | `AiTaskBase` | `minGeneration` / `maxGeneration` on any task |
| Emotion states | `EntityBehaviorEmotionStates` | state skipped if `MaxGeneration < gen` |
| Rope | `EntityBehaviorRopeTieable.CanAttach` | needs `gen >= minGeneration` (2 for goat, sheep, pig) |
| Petting | `EntityBehaviorPettable` | `gen >= minGeneration`, default 1 |
| Trap pickup | `BlockBehaviorCreatureContainer` | `gen >= trapPickupGeneration`, default 5 |
| Healing with poultice | `EntityBehaviorHealth` | `minGenerationToAllowHealing >= gen` |
| Cleaver one-shot | `ItemCleaver` | 9999 damage if `rand <= gen / 3`, else 1 |
| Info text | `Entity.GetInfoText` | prints "Generation: N" when > 0 |

`tamingGenerations` is a hard field default of 10 in `AiTaskBaseTargetable` (no JSON read
there), configurable only on `AiTaskIdle` and `AiTaskSeekEntity`.

### What this means for F&F

`generation > 0` is the only signal vanilla gives that a person bred this animal. It does
not say *which* person. A village's own herd and a player's herd look identical. See
section 11.

---

## 5. Troughs: `BlockEntityTrough` (VSSurvivalMod)

- Inventory: `new InventoryGeneric(4, ..., (id, inv) => new ItemSlotTrough(this, inv))`.
  Only slot 0 is used in practice.
- It is an `IAnimalFoodSource` and an `IPointOfInterest` with `Type = "food"`. Server side
  it registers itself with `POIRegistry` in `Initialize` and removes itself in
  `OnBlockRemoved` and `OnBlockUnloaded`. A double trough adds a dummy POI for its other half.
- `contentConfigs` comes from `Api.ObjectCache["troughContentConfigs-" + Block.Code]`
  (filled by the block from the JSON `contentConfig` list).
- `contentCode` is the config code of what is in it. It is recomputed in
  `Inventory_SlotModified` from `ItemSlotTrough.getContentConfig`, and saved in
  `ToTreeAttributes` as `"contentCode"`.
- `IsFull`: `stack.StackSize >= QuantityPerFillLevel * MaxFillLevels` for the current config.
- `IsSuitableFor(entity, diet)`: not empty, `diet.Matches(resolved content)`,
  `slot0.StackSize >= QuantityPerFillLevel`, and the block's `unsuitableFor` list does not
  match the entity code.
- `ConsumeOnePortion`: `inventory[0].TakeOut(QuantityPerFillLevel)`, clears `contentCode`
  if empty, `MarkDirty()`, returns **1** (one portion of saturation).
- Player fill (`OnInteract`): takes exactly `QuantityPerFillLevel` from the hand per click.

JSON (`blocktypes/wood/trough-large.json`, `trough-small.json`): first config is
`grain-flax`; large: `quantityPerFillLevel: 2`, `maxFillLevels: 8`; small: 1 and 8. Large
also has `unsuitableFor: [ "chicken-*", "hare-*", "fox-*", "raccoon-*" ]` (line 156), so
chickens cannot eat from a large trough. The list continues with other grains, vegetables,
`drygrass`, `hay-normal-ud` (block) and a wildcard `pressedmash-*`.

### What this means for F&F

`AiTaskVillagerHerder.FillTrough` (`:103-151`) is close to right:

- It writes `slot.Itemstack` directly and then calls `slot.MarkDirty()`, which goes through
  `InventoryBase.DidModifyItemSlot`, fires `SlotModified`, and so does update `contentCode`.
  Good. Without the `MarkDirty` the trough would hold grain that no animal could eat,
  because `IsSuitableFor` looks up the config by `contentCode`.
- It always takes the first config whose stack resolves, so it is flax every time unless
  the trough already holds something else. Flax suits goats, sheep, pigs and chickens.
- The wildcard `pressedmash-*` config has `ResolvedItemstack == null` and is skipped,
  which is correct.
- It does not check `unsuitableFor`. A pasture with chickens and a large trough is fed and
  billed but the chickens cannot eat from it. Check `(trough.Block as BlockTroughBase).UnsuitableForEntity(code)`
  against what lives in the pasture before spending.

---

## 6. Ownership, rope and name tags

### `EntityBehaviorOwnable` (VSSurvivalMod, code `ownable`)

`Initialize` reads `groupCode` and calls `verifyOwnership()`: server side it reads
`WatchedAttributes.GetTreeAttribute("ownedby")`, looks up `ModSystemEntityOwnership.OwnerShipsByPlayerUid[uid][Group]`,
and **removes the `ownedby` tree unless that record's `EntityId` is this entity**.
`IsOwner(EntityAgent)` returns true for any player if there is no `ownedby` tree.
`ToleratesDamageFrom` prevents damage from the owner. The tree has `uid` and `name`.

Ownership is written only by `ModSystemEntityOwnership.ClaimOwnership`, called only from
`ItemMedallion`, and only if the entity has the `ownable` behaviour. **Only
`elk-semitamed.json` and `elk-tamed.json` have `ownable`.** No goat, sheep, pig or chicken
ever carries an `ownedby` tree in vanilla.

### `EntityBehaviorRopeTieable` (VSSurvivalMod, code `ropetieable`)

A leashed animal has `WatchedAttributes["clothIds"]` as an `IntArrayAttribute` of rope
cloth system ids (`ClothIds`). `Attach` adds an id, `Detach` removes it and deletes the
attribute when empty. `CanAttach` requires `generation >= minGeneration`. While mounted
the task manager only runs `AiTaskIdle`.

Leash test: `(e.WatchedAttributes["clothIds"] as IntArrayAttribute)?.value?.Length > 0`.

### Name tags

`EntityBehaviorNameTag` stores `WatchedAttributes["nametag"]` with `name`. Its constructor
creates that tree with `name = ""` on any entity that has the behaviour, so "has a nametag
tree" is not "was named". No livestock has the behaviour in 1.22.7.

### What this means for F&F

The ledger's proposed conservative fix for B2, "refuse any animal carrying an `ownedby`
tree", is a no-op for livestock. It refuses nothing. See section 11 for what can actually
be tested.

---

## 7. `EntityBehaviorHarvestable` in full (VSEssentials, code `harvestable`)

`public class EntityBehaviorHarvestable : EntityBehaviorContainer, IHarvestable`

### Initialisation

```csharp
inv = new InventoryGeneric(typeAttributes["quantitySlots"].AsInt(4), "harvestableContents-" + entity.EntityId, entity.Api);
if (WatchedAttributes["harvestableInv"] is TreeAttribute tree) inv.FromTreeAttributes(tree);
inv.PutLocked = true;
// server: inv.SlotModified += Inv_SlotModified; inv.OnInventoryClosed += Inv_OnInventoryClosed;
// server only:
jsonDrops = typeAttributes["drops"].AsObject<BlockDropItemStack[]>();
baseHarvestDuration = typeAttributes["duration"].AsFloat(5f);
fixedWeight = typeAttributes["fixedweight"].AsBool();
```

`jsonDrops` is `protected`. It is **never populated client side**. There is no public
accessor for it, and the behaviour does **not** override `GetDrops`. In fact no
`EntityBehavior` in VSEssentials or VSSurvivalMod overrides `GetDrops`, so
`Entity.GetDrops` on a vanilla animal falls through to `Properties.Drops`, which is `[]`.

### Public surface

| Member | Notes |
|---|---|
| `bool IsHarvestable(ItemSlot withItem, Entity forEntity)` | `!entity.Alive && !IsHarvested` |
| `float GetHarvestDuration(ItemSlot, Entity forEntity)` | `baseHarvestDuration * forEntity.Stats.GetBlended("animalHarvestingTime")` |
| `void SetHarvested(IPlayer byPlayer, float dropQuantityMultiplier = 1f)` | sets `harvested = true` once, then `GenerateDrops(byPlayer)`. **The `dropQuantityMultiplier` argument is ignored.** |
| `void GenerateDrops(IPlayer byPlayer)` | fills `inv`; returns on client or if `DropsGenerated` |
| `bool IsHarvested` | `WatchedAttributes.GetBool("harvested")` |
| `bool DropsGenerated { get; set; }` | `WatchedAttributes "dropsgenerated"` |
| `float AnimalWeight { get; set; }` | `WatchedAttributes "animalWeight"`, default 1 |
| `InventoryBase Inventory` | the carcass inventory, class name `harvestableInv` |

### `GenerateDrops(IPlayer byPlayer)` step by step

1. `DropsGenerated = true`.
2. `num = 1`. **If the entity type is not `isMechanical`:
   `num *= byPlayer.Entity.Stats.GetBlended("animalLootDropRate");`** No null check.
3. For each `jsonDrops[i]`:
   - skip if `Tool.HasValue && (byPlayer == null || Tool != byPlayer.InventoryManager.ActiveTool)`;
   - `Resolve(world, "BehaviorHarvestable ", entity.Code)`;
   - `num2 = 1`, or the player's blended `DropModbyStat` (which is 0 with a null player,
     because of `GetValueOrDefault()`);
   - if the drop has nutrition, or smelts into something with nutrition:
     `num2 *= AnimalWeight`;
   - `stack = drop.GetNextItemStack(dropQuantityMultiplier * num * num2)`;
   - resolve `IResolvableCollectible`, split into `MaxStackSize` chunks, honour `LastDrop`.
4. Append every `IHarvestableDrops.GetHarvestableDrops(world, pos, byPlayer)` result
   (antlers from `EntityBehaviorAntlerGrowth`, which can return a null element).
5. `inv.AddSlots(todrop.Count - inv.Count)`, assign `inv[i].Itemstack` directly, write
   `WatchedAttributes["harvestableInv"]`, mark paths dirty, mark the chunk modified.

`dropQuantityMultiplier` here is the **property**, not the ignored parameter:

```csharp
if (GotCrushed) return 0.5f;      // deathReason 2 or deathDamageType 9
if (GotAcidified) return 0.25f;   // deathDamageType 14
string text = WatchedAttributes.GetString("deathByEntity");
if (text != null && !WatchedAttributes.HasAttribute("deathByPlayer"))
    return Api.World.GetEntityType(new AssetLocation(text))?.Attributes?["deathByMultiplier"]?.AsFloat(0.4f) ?? 0.4f;
return 1f;
```

`BlockDropItemStack.GetNextItemStack(mul)` is `GameMath.RoundRandom(rand, Quantity.nextFloat(mul))`.

### Is a null `IPlayer` tolerated server side?

**No.** For any animal without `isMechanical: true` in its entity attributes (that is every
vanilla animal), step 2 dereferences `byPlayer.Entity` and throws `NullReferenceException`.
Two vanilla callers exist: `ItemKnife.OnHeldInteractStop` passes `(byEntity as EntityPlayer)?.Player`,
and `EntityBehaviorRipHarvestable` casts the attacker to `EntityPlayer` without a check. A
non-player harvest through either API is not possible.

### Who calls it in vanilla

`ItemKnife.OnHeldInteractStop`: if `IsHarvestable` and the hold time reached
`GetKnifeHarvestingSpeed(slot) * GetHarvestDuration(...) - 0.1`, it calls
`SetHarvested(player)` and damages the knife by 3. Then the player opens `inv` with
`OnInteract` (needs `IsHarvested` and within 5 blocks, 6 on the server). When the inventory
is closed empty, `DecayNow()` is called on `EntityBehaviorDeadDecay`.

### Weight

`AfterInitialized(onSpawn)`: on first spawn `AnimalWeight = fixedWeight ? 1 : 0.66 + 0.2 * rand`
and `LastWeightUpdateTotalHours = max(1, TotalHours - 168)`.

`OnGameTick` (server, every 1.5 s of accumulated time): if world config `harshWinters` is
false (default read as true) or `fixedweight`, weight is pinned at 1. Otherwise it steps in
3 hour increments from `LastWeightUpdateTotalHours`, capped at one month of catch-up:

- if the last meal (`lastMealEatenTotalHours`) is within 4 months:
  `weight = min(1, weight + 3 * (0.001 + (fed within 7 days ? 0.05 : 0)))`;
- else, if the climate at that date is at or below 0 degrees:
  `weight = max(0.5, weight - 3 * 0.001)`.

So an animal that has eaten in the last week climbs 0.153 per 3 game hours and reaches 1
fast. Weight only scales **food** drops (meat, and anything that smelts into food). Hide
and feathers ignore it. Info text bands: 0.95 good, 0.75 ok, 0.5 low.

Drop tables (JSON `harvestable.drops`):
goat (most breeds) `redmeat-raw` avg 12 var 3, `hide-raw-medium` 1.7, `fat` 1.7;
sheep `redmeat-raw` 13 var 3, `hide-raw-large` 1.2 var 0.2, `fat` 1 var 0.3;
chicken `poultry-raw` 1.75 var 0.25 (poults 1.25), `feather` 12 var 4;
hare `redmeat-raw` 2, `hide-raw-small` 0.5.

### What this means for F&F

`AiTaskVillagerHerder.CarryDropsOf` (`:260-277`) reads `animal.Properties?.Drops`, which is
`[]` for every livestock type, so it hands the villager nothing. Calling `Entity.GetDrops`
instead would also return nothing (no behaviour supplies drops that way). Calling
`SetHarvested(null)` or `GenerateDrops(null)` throws. Section 11 gives the path that works.

---

## 8. Eggs: `AiTaskSeekBlockAndLay` and `BlockEntityHenBox`

### Laying (`AiTaskSeekBlockAndLay`, VSEssentials, code `seekblockandlay`)

- `ExecutionChance` default 0.03; POI search at most every 15000 ms.
- **`ShouldExecute` hard-codes `PortionsEatenForLay = 3f`** before the saturation check,
  overwriting the JSON `portionsEatenForLay` read in the constructor.
- Nest search: `GetWeightedNearestPoi` within 42 blocks for `Type == "nest"` POIs. No nest:
  `LayEggOnGround()`.
- At the nest it sits for `layTime` (5 s for the hen) then lays. Fertile only if
  `GetRequiredEntityNearby()` finds the required entity (`chicken-rooster` within 12 for
  hens). A fertile egg gets `Attributes["chick"]` = tree of `code`, `generation` (hen + 1),
  `incubationDays`, `herdID`.
- `ConsumeFood(3)`: removes the full 3 with 25% chance, otherwise only 1.
- `growthCapEntityCodes` in chicken-adult.json:272 is **not read by this class** in 1.22.7
  (grep finds no reference).

### The nest (`BlockEntityHenBox`, VSSurvivalMod)

- `IsSuitableFor(entity, nestTypes)` compares `BlockHenbox.NestType` (`nestType: "ground"`
  in `blocktypes/wood/henbox.json`) with the task's `nestTypes`.
- Capacity from block attribute `quantitySlots` (3 for the henbox).
- `TryAddEgg` writes `inventory[i].Itemstack = egg` and calls `inventory.DidModifyItemSlot`.
- `On1500msTick`: `timeToIncubate` counts down only while `occupier` is alive and sitting.
  At zero every egg with a `chick.code` hatches into that entity with
  `origin = reproduction`, the egg's generation and herd id.
- A player emptying it takes every egg, fertile or not (`OnInteract`).

### What this means for F&F

`CollectableEggs` / `CollectEggs` (`AiTaskVillagerHerder.cs:165-207`) test
`Attributes.HasAttribute("chick")`, which is exactly the fertile marker. Correct, and kinder
to the herd than a player is.

---

## 9. Death: `Entity.Die`, `EntityAgent.Die`, `EnumDespawnReason`

`EnumDespawnReason` (VintagestoryAPI): `Death, Combusted, OutOfRange, PickedUp, Unload,
Disconnect, Expire, Removed`.

`Entity.Die(reason = Death, damageSourceForDeath = null)`:

```csharp
if (!Alive) return;
Alive = false;
if (reason == EnumDespawnReason.Death) {
    Api.Event.TriggerEntityDeath(this, damageSourceForDeath);
    ItemStack[] drops = GetDrops(World, Pos.AsBlockPos, null);   // null player
    foreach drop: World.SpawnItemEntity(drop, Pos.XYZ.Add(0, 0.25, 0));
    start "die" animation; WatchedAttributes["deathTotalHours"] = now;
    if (damageSourceForDeath != null && server) {
        WatchedAttributes["deathReason"] = (int)source; ["deathDamageType"] = (int)type;
        if (cause entity) ["deathByEntity"] = cause.Code.ToString();
        if (cause is EntityPlayer) ["deathByPlayer"] = player name;
    }
    foreach behavior: OnEntityDeath(damageSourceForDeath);
}
DespawnReason = new EntityDespawnData { Reason = reason, DamageSourceForDeath = ... };
```

`EntityAgent.Die` (override): plays the death sound and writes an audit line for a player
kill when `reason == Death`; **for any other reason sets `AllowDespawn = true`**; zeroes
walk and fly vectors; then calls base.

Removal from the world: `EntityAgent.ShouldDespawn` is `!Alive && AllowDespawn`.
`ServerSystemEntitySimulation` collects entities with `ShouldDespawn` each tick and calls
`ServerMain.DespawnEntity`, which runs `entity.OnEntityDespawn(data)` (every behaviour's
`OnEntityDespawn`), removes it from `LoadedEntities` and from its chunk (except for
`Unload`), queues the despawn packet and fires `EventManager.TriggerEntityDespawned`.
`EntityAgent.OnEntityDespawn` also calls `TryUnmount()` for `Removed` on humanoids or
mounted agents.

What each reason does:

| Reason | Death event | `GetDrops` spawned | Behaviour `OnEntityDeath` | Corpse stays | Who uses it |
|---|---|---|---|---|---|
| `Death` | yes | yes (`Properties.Drops` and behaviour drops, null player) | yes | yes if `deaddecay` (sets `AllowDespawn = false`) | health reaching 0 |
| `Combusted` | no | no | no | no | `Entity` burning (around line 949) |
| `Expire` | no | no | no | no | `EntityBehaviorDespawn`, `EntityBehaviorGrow.BecomeAdult` |
| `Removed` | no | no | no | no | commands, mods |
| `OutOfRange`, `PickedUp`, `Unload`, `Disconnect` | no | no | no | no | engine bookkeeping |

`EntityBehaviorDeadDecay` (VSEssentials, code `deaddecay`): `Initialize` sets
`AllowDespawn = false`; `hoursToDecay` default 96. After that many hours dead,
`DecayNow()` sets `AllowDespawn = true` and, if `decayedBlock` is set, places that block
(goat: `carcass-medium` or `carcass-large`, chicken and hare: `carcass-tiny`) at the body
or a horizontal neighbour if replaceable. A void death allows despawn at once.
`EntityBehaviorHarvestable.OnEntityDeath` marks the carcass harvested if drops were already
generated and the inventory is empty.

### Wild animals despawn (`EntityBehaviorDespawn`, code `despawn`)

Every livestock file has `{ code: "despawn", minPlayerDistance: 8, belowLightLevel: 8, minSeconds: 300 }`
(goat-adult.json:243-247, sheep and pig :58 and :77, chicken :140 area). The behaviour
calls `Die(EnumDespawnReason.Expire)` once accumulated time exceeds `minSeconds` (plus an
EntityId based offset of up to `minSeconds / 20`) while **no player is within
`minPlayerDistance` AND `MaxLight` at the entity is below `belowLightLevel`**. It does not
look at `generation`. `MaxLight` uses raw sky light, so an open-air pasture never meets the
light condition; an unlit barn does.

### What this means for F&F

- The herder's `animal.Die(EnumDespawnReason.Removed)` (`AiTaskVillagerHerder.cs:247`) is a
  clean delete: no event, no corpse, no drops, no harvest inventory. The comment above it
  is right that `Removed` cannot duplicate loot. There was never a first copy.
- Covered or roofed pastures must be lit to at least light 8, or village animals vanish
  whenever no player is within 8 blocks. Players are rarely within 8 blocks of a village
  pen, so this matters more to F&F than to vanilla.

---

## 10. `EntityBehaviorContainer` and drops on death

Base class of harvestable, antler growth, attachable and villager inventories
(VSEssentials). Inventory is persisted through an `InWorldContainer` keyed by
`InventoryClassName` into `WatchedAttributes`. `OnEntityDeath` calls `Inventory.DropAll`
only if the behaviour JSON sets `dropContentsOnDeath: true` (default false).

---

## 11. The cull, done properly

### Step 1: decide what may be culled (B2)

Vanilla gives no "owned by this player" marker for livestock. What can be tested:

| Signal | Accessor | Meaning |
|---|---|---|
| Leashed | `(e.WatchedAttributes["clothIds"] as IntArrayAttribute)?.value?.Length > 0` | a player has it on a rope: never touch |
| Medallion owned | `e.WatchedAttributes.GetTreeAttribute("ownedby") != null` | only elk in vanilla, but cheap to check |
| Bred by someone | `e.WatchedAttributes.GetInt("generation") > 0` | player or village, cannot tell which |
| Born rather than spawned | `e.Attributes.GetString("origin") == "reproduction"` | set by `GiveBirth` and by the henbox hatch; persisted with `Attributes` |
| Juvenile | `e.WatchedAttributes.GetTreeAttribute("grow") != null` | the engine's own answer |

Because the village's own herd is also `generation > 0`, the only safe rule is for F&F to
mark its own animals with its own watched attribute (for example `ffVillageId` as a long)
and cull only marked animals. Animals the village acquires get it on acquisition. Newborns
can inherit it through `sapi.Event.OnEntitySpawn` (declared on `IEventAPI`): `GiveBirth`
sets `Attributes["origin"] = "reproduction"` and the mother's position before
`SpawnEntity`, and the henbox does the same at the nest, so a handler can copy the tag from
the nearest same-species tagged adult female inside the pasture, or from the nest's plot.
That is a design proposal, not something vanilla does. Until it exists, the conservative
rule is: refuse leashed, refuse `ownedby`, refuse `generation > 0` animals that are not
tagged, and refuse anything with a `grow` tree.

### Step 2: get the drops without a player (B1)

Do what `GenerateDrops` does, minus the parts that need a player. Server side only.
The behaviour's own JSON is reachable: `Properties.Server.BehaviorsAsJsonObj` is the exact
array of `JsonObject`s that `EntitySidedProperties.loadBehaviors` passes to each
behaviour's `Initialize` (ByType keys already resolved, disabled behaviours already removed).

```csharp
// Signatures used, all verified in the decompiled API:
//   JsonObject[] EntitySidedProperties.BehaviorsAsJsonObj
//   T JsonObject.AsObject<T>(...)
//   bool BlockDropItemStack.Resolve(IWorldAccessor resolver, string sourceForErrorLogging, AssetLocation assetLoc)
//   ItemStack? BlockDropItemStack.GetNextItemStack(float dropQuantityMultiplier = 1f)
//   FoodNutritionProperties CollectibleObject.GetNutritionProperties(IWorldAccessor, ItemStack, Entity)
//   CombustibleProperties CollectibleObject.GetCombustibleProperties(IWorldAccessor, ItemStack, Entity)
//   List<T> Entity.GetInterfaces<T>()
//   ItemStack[] IHarvestableDrops.GetHarvestableDrops(IWorldAccessor, BlockPos, IPlayer)
static List<ItemStack> HarvestWithoutPlayer(Entity animal, IWorldAccessor world)
{
    var result = new List<ItemStack>();
    JsonObject cfg = null;
    foreach (JsonObject b in animal.Properties.Server?.BehaviorsAsJsonObj ?? Array.Empty<JsonObject>())
        if (b["code"].AsString() == "harvestable") { cfg = b; break; }
    BlockDropItemStack[] drops = cfg?["drops"].AsObject<BlockDropItemStack[]>();
    if (drops == null) return result;

    float weight = animal.WatchedAttributes.GetFloat("animalWeight", 1f);
    foreach (BlockDropItemStack d in drops)
    {
        if (d == null || d.Tool.HasValue) continue;               // vanilla skips these with no player
        if (!d.Resolve(world, "F&F cull", animal.Code)) continue;
        ItemStack r = d.ResolvedItemstack;
        float mul = 1f;                                           // no crush/acid/killer multiplier: we did not kill it
        var food  = r.Collectible.GetNutritionProperties(world, r, null);
        var smelt = r.Collectible.GetCombustibleProperties(world, r, null)?.SmeltedStack?.ResolvedItemstack;
        var sfood = smelt?.Collectible.GetNutritionProperties(world, smelt, null);
        if (food != null || sfood != null) mul *= weight;
        ItemStack s = d.GetNextItemStack(mul);
        if (s == null || s.StackSize <= 0) continue;
        result.Add(s);                                            // split by MaxStackSize if needed
        if (d.LastDrop) break;
    }
    foreach (var h in animal.GetInterfaces<IHarvestableDrops>() ?? new List<IHarvestableDrops>())
        foreach (var s in h.GetHarvestableDrops(world, animal.Pos.AsBlockPos, null) ?? Array.Empty<ItemStack>())
            if (s != null) result.Add(s);                         // antler growth can yield a null element
    return result;
}
```

The vanilla `animalLootDropRate` and `DropModbyStat` player stats are left out because there
is no player; that matches `Entity.GetDrops`, which also skips them for a null player.

### Step 3: remove the animal without a second copy

`animal.Die(EnumDespawnReason.Removed)`. No death event, no carcass, nothing for a player to
knife afterwards, so no duplication.

If a visible kill is wanted instead (`Die(EnumDespawnReason.Death, damageSource)`), three
traps, all from the code above:

1. If `damageSource` names the villager as cause entity, `deathByEntity` is set and the
   carcass's own harvest multiplier becomes the villager type's `deathByMultiplier`,
   **default 0.4**. `assets/foundriesfrontiers/entities/villager.json` does not set one.
2. `deaddecay` keeps a corpse entity for 96 hours that a player can still knife for a full
   set unless you set `WatchedAttributes "harvested"` and `"dropsgenerated"` to true.
3. When it decays it places a `carcass-*` block.

`Removed` avoids all three. The cost is that other mods listening for
`OnEntityDeath` never hear about it.

### Step 4: carry it

`FFVillager.TryCarry` (`src/Entity/FFVillager.cs:440-468`) holds **one** stack type. A goat
yields three (meat, hide, fat). Either deliver the extra stacks straight into the ledger
through the storehouse path, or only cull when the villager can make the trips. Do not
`SpawnItemEntity` the remainder near a pen (section 3).

---

## Ledger cross-check

**B1. Herder cull produces nothing. Confirmed, with corrections.**
- Confirmed: `EntityBehaviorHarvestable.Initialize` reads `typeAttributes["drops"]` into the
  protected `jsonDrops` (server only) and does not override `GetDrops`; `Entity.Die` spawns
  drops only for `Death`; `Removed` fires no event and leaves no corpse.
- Wrong detail: "cow" and "`cow-highland-*`" do not exist in 1.22.7, so the proposed
  settle-it log line targets a nonexistent entity. Use `goat-nubian-adult-female` or
  `sheep-mouflon-adult-female`.
- Wrong detail: `Properties.Drops` is not null. Every livestock JSON says `drops: []`, so the
  `drops == null` guard passes and the loop runs zero times. Same outcome.
- Missing: "`CarryDropsOf` never calls `Entity.GetDrops`, which does consult behaviours"
  implies that calling it would help. It would not: no vanilla `EntityBehavior` overrides
  `GetDrops`, so it returns `Properties.Drops` processing, which is empty.
- Settled API question: `SetHarvested(IPlayer, float)` and `GenerateDrops(IPlayer)` both
  **throw on a null player** for every non-`isMechanical` animal
  (`byPlayer.Entity.Stats.GetBlended("animalLootDropRate")` with no null check), and
  `SetHarvested`'s multiplier parameter is ignored. Use the section 11 path.

**B2. No ownership check. Confirmed, but the proposed fix does not work.**
- Confirmed: no `ownedby`, rope, or generation check; `Die(Removed)` skips
  `TriggerEntityDeath`.
- Wrong: "refuse any animal carrying an `ownedby` tree" protects nothing. Only elk have the
  `ownable` behaviour and only `ItemMedallion` writes the tree.
- Wrong: there is no name tag on any vanilla livestock and no "domestication count" other
  than `generation`.
- Wrong detail: "`rabbit`" does not exist; `bighorn` is `sheep-bighorn-*`, so
  `StartsWith("bighorn")` matches nothing; `cow` matches nothing.
- Missing: the leash marker is `WatchedAttributes["clothIds"]` (`IntArrayAttribute`).
  `generation > 0` cannot distinguish a player's herd from the village's, so the mod needs
  its own tag (section 11).

**B-intro "Culling cannot duplicate loot."** True only because the cull currently produces
nothing.

### Engine facts not in the ledger or CLAUDE.md

- `IsAdult` culls chicken poults: they have a `grow` tree and none of the tested suffixes,
  and the method calls them adult 24 hours after spawning while the engine takes 72 or 80.
  The engine's own juvenile marker is "has a `grow` tree".
- Livestock carry the `despawn` behaviour (8 blocks, light 8, 300 s). It ignores generation.
  A roofed unlit pen loses its animals when no player is near.
- Large troughs refuse chickens (`unsuitableFor`), and the herder does not check it before
  spending.
- One sheep or goat lamb costs 10 portions; with `FeedCost = 3` per fill that is at least 30
  food per lamb.
- A kill credited to a non-player entity cuts the carcass's yield to that entity type's
  `deathByMultiplier`, default 0.4.
- `AiTaskSeekBlockAndLay.ShouldExecute` overwrites `portionsEatenForLay` with 3, and
  `growthCapEntityCodes` is ignored.
- Pigs eat `Protein` and animals eat loose items within 10 blocks.

### CLAUDE.md engine notes

None of the current notes cover animals, so nothing there is contradicted by this file.

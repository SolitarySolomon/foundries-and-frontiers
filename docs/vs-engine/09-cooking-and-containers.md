# 09. Cooking, cooked containers, meals and perishability

How Vintage Story 1.22.7 turns ingredients into meals, stores them in pots, bowls and crocks,
and rots them over time. Read from `decomp/VSSurvivalMod`, `decomp/VSEssentials`,
`decomp/VintagestoryAPI` and `D:\Vintagestory\assets\survival`. The F&F code that depends on
this layer is `src/Village/ResourceTable.cs` (what counts as Food and how much) and
`assets/foundriesfrontiers/config/resources.json` (the match lists).

---

## 1. Codes that matter (asset JSON)

| Thing | Code | File | Class |
|---|---|---|---|
| Empty fired cooking pot | `claypot-{color}-fired` | `blocktypes/clay/fired/pot.json` | `BlockCookingContainer` |
| Pot holding a cooked meal | `claypot-{color}-cooked` | same file | `BlockCookedContainer` |
| Pot holding a non-food result | `dirtyclaypot-{color}-cooked` | same file (`dirtiedBlockCode`) | `BlockCookedContainer` |
| Raw pot | `claypot-{color}-raw` | `blocktypes/clay/raw/...` | `Block` |
| Empty bowl | `bowl-{color}-fired` | `blocktypes/clay/fired/bowl.json` | `BlockLiquidContainerTopOpened` |
| Bowl with a meal | `bowl-{color}-meal` | same | `BlockMeal` |
| Crock | `crock-{color}-fired` (10 colours) | `blocktypes/clay/fired/crock.json` | `BlockCrock` |
| Raw crock | `crock-{blue,red,fire}-raw` | raw clay files | `Block` |
| Rot | `rot` | `itemtypes/resource/rot.json` | `Item` |

There is no `crock-burned` code in 1.22.7.

Fired pot attributes (pot.json): `cookingContainerSlots: 4`, `maxContainerSlotStackSize: 6`,
`servingCapacity: 6`, `emptiedBlockCode` on the cooked variant pointing back at
`claypot-{color}-fired`, `dirtiedBlockCode: "dirtyclaypot-{color}-cooked"` on the fired one.

Bowl: `BlockMeal` uses `eatenBlock: "bowl-{color}-fired"` (its own key, **not**
`emptiedBlockCode`). The empty bowl has `servingCapacity: 1`.

Crock: `BlockCrock` sets its emptied code to its own code (it stays a crock when emptied) and
has `servingCapacity: 4`.

### What this means for F&F

`ResourceTable.ContainerOf` (`src/Village/ResourceTable.cs:245-263`) builds
`new ItemStack(block)` of the filled block's empty form and runs `ClassifyByCode` on it. Every
code above goes through `Matches` on `Code.ToShortString()`:

- `crock-blue-fired` contains `rock-`, which is in the Stone match list
  (`resources.json:164`). It is classified **Stone** before Clay is tried, because Classify
  walks Food, Wood, **Stone**, Clay in enum order (`ResourceTable.cs:168-192`). The Clay list
  does contain `crock` (`resources.json:233`) but never gets a chance.
- `claypot-blue-fired`, `claypot-blue-cooked` and `dirtyclaypot-blue-cooked` match no pool.
  The Clay list (`resources.json:221-238`) has `bowl-` and `crock` but no `claypot`.
- `bowl-blue-fired` matches `bowl-` and lands in Clay. Correct. But a code-path that looks up
  `emptiedBlockCode` on a bowl meal gets nothing, because bowls use `eatenBlock`.

---

## 2. Cooking in a firepit

### Firepit (`BlockEntityFirepit`, `InventorySmelting`)

`InventorySmelting` has 7 slots: 0 fuel, 1 input, 2 output, 3 to 6 the cooking slots
(the slots shown on top of a pot sitting in slot 1). A container in slot 1 that implements
`IInFirepitRendererSupplier`/`ISmeltable` decides what happens when it reaches temperature.
`maxCookingTime` defaults to 30 (seconds of in-game burning at temperature, the field default in
`BlockEntityFirepit`).

### `BlockCookingContainer.DoSmelt` (VSSurvivalMod)

When the pot's contents reach their melting point:

1. It looks up a `CookingRecipe` that matches the stacks in the cooking slots
   (`GetMatchingCookingRecipe`), and gets `servings = recipe.GetQuantityServings(stacks)`.
2. If the recipe has a `CooksInto` stack (a non-meal result), the pot becomes
   `dirtiedBlockCode` (`dirtyclaypot-{color}-cooked`), holding that result as its contents and
   `quantityServings`. Vanilla recipes with `cooksInto`: acid, candle, fishing bait, glue,
   chromium hide, leather, potash, sulfate (from `recipes/cooking/*.json`).
3. Otherwise the pot becomes `claypot-{color}-cooked` with the ingredient stacks as contents,
   `recipeCode` and `quantityServings` attributes. `MaxServingSize` on a recipe defaults to 6.

### Meal recipes (`assets/survival/recipes/cooking/*.json`)

A `CookingRecipe` has `ingredients` (each with `minQuantity`, `maxQuantity` and
`validStacks`), `perishableProps` for the finished meal, and an optional `cooksInto`. Example
porridge: `perishableProps` fresh hours 96, transition hours 24 (the recipe's own
`perishableProps` block).

### Serving out

`BlockCookedContainerBase.ServeIntoBowl` / `ServeIntoStack` move one serving's worth of contents
into a bowl (`bowl-{color}-meal`) or a crock. `SetServingsMaybeEmpty` reduces
`quantityServings`; at zero it swaps the block for `Attributes["emptiedBlockCode"]`.

`IBlockMealContainer.GetQuantityServings(world, stack)` reads `quantityServings` (a float).

### What this means for F&F

`ResourceTable.ServingsIn` (`:203-215`) asks `IBlockMealContainer.GetQuantityServings` and
`Classify` returns **Food** for any positive value, before looking at anything else
(`:176`). Two vanilla stacks pass that test without being food:

- **Non-food pots.** `dirtyclaypot-{color}-cooked` is a `BlockCookedContainer` too and holds a
  `quantityServings` of glue, leather, potash and so on. ServingsIn credits a pot of glue as
  food servings.
- **Rotten meals.** A meal that rots keeps its `quantityServings`; the contents become `rot`
  (see `MealMeshCache.ContentsRotten`, which draws the rotten texture from the contents). It is
  still credited as food.

The fix is to check the contents too: refuse when `recipeCode` is null on a cooked pot, or when
`GetNonEmptyContents` contains any `rot`, before trusting `quantityServings`.

---

## 3. Nutrition: `FoodNutritionProperties`

Field `CollectibleObject.NutritionProps` (from JSON `nutritionProps`). Fields: `FoodCategory`
(`EnumFoodCategory`), `Satiety`, `Health`, `EatenStack`.

`EnumFoodCategory` (VintagestoryAPI): `NoNutrition = -1`, `Fruit`, `Vegetable`, `Protein`,
`Grain`, `Dairy`, `Unknown`.

`CollectibleObject.GetNutritionProperties(world, stack, forEntity)` returns the field by default;
meals (`BlockMeal`, `BlockCookedContainer`) override it to combine their contents.

### Mushrooms (`blocktypes/plant/mushroom.json`)

All mushrooms carry `nutritionProps`. Deathcap: satiety 80, health -50
(`mushroom.json:91`). Also harmful: bitterbolete health -1, golddropmilkcap health -2.5.

### Rot (`itemtypes/resource/rot.json`)

**No `nutritionProps`.** It is fertiliser and compost input only.

### What this means for F&F

- `ResourceTable.Classify` uses the `NutritionProps` field (`:186-189`) as its fallback, not
  `GetNutritionProperties`. That is fine for raw food but means meal blocks are recognised only
  through ServingsIn.
- The Food exclude list (`resources.json:33-57`) names 20 mushrooms including deathcap, but not
  `bitterbolete` or `golddropmilkcap`. Both are harmful and both would be credited as food.
  Add them.
- Rot never reaches the NutritionProps fallback because it has none. The `excludeExact`
  `["rot","rotten"]` entry (`resources.json:108-111`) is belt and braces, not load-bearing.

---

## 4. Perishability

### `TransitionableProperties`

JSON `transitionableProps` array on a collectible. Each entry: `Type` (`Perish`, `Dry`, `Cure`,
`Ripen`, `Melt`, `Harden`), `FreshHours`, `TransitionHours`, `TransitionedStack`,
`TransitionRatio`. Field defaults: `FreshHours` 36, `TransitionHours` 12, `TransitionRatio` 1.

Measured examples (asset JSON):
- grain: fresh 2160 h, transition 224 h, ratio 0.25 (`itemtypes/food/grain.json`);
- bread (perfect): fresh 192 h, transition 36 h, ratio 1;
- cheddar: fresh 4320 h.

### `CollectibleObject.UpdateAndGetTransitionStatesNative`

Called when a slot is marked dirty and by container ticks. It stores `transitionstate` in the
stack attributes (`createdTotalHours`, `lastUpdatedTotalHours`, `transitionedHours` per type).
Elapsed hours are multiplied by `GetTransitionRateMul(world, slot, type)`. When
`transitionedHours > FreshHours + TransitionHours` it calls `OnTransitionNow`, which returns
`TransitionedStack` with `StackSize = GameMath.RoundRandom(rand, StackSize * TransitionRatio)`,
writes it into the slot and calls `inslot.MarkDirty()`.

`GetTransitionRateMul`: 0 when the temperature of the stack is above 75 (cooking stops
spoiling), otherwise multiplied by the inventory's speed factor and by the item's
`PerishSpeedModifier`.

### Container modifiers

- `InventoryBase.GetTransitionSpeedMul(type, stack)` applies `PerishableFactorByFoodCategory`
  (per food category) and `TransitionableSpeedMulByType`. Typed containers fill those from
  `spoilSpeedMulByFoodCat` (storage vessel: vegetable 0.75, grain 0.5; see 10-inventories).
- `InWorldContainer.GetPerishRate()` is room and temperature based:
  `max(0.1, min(2.4, 3^(val/19 - 1.2) - 0.1))`, where `val` comes from the room's temperature
  and cellar status.
- `BlockCrock.GetContainingTransitionModifierContained / Placed`: an unsealed crock 0.85; a
  sealed crock 0.25 without a recipe, 0.1 with a meal recipe.

### Crocks from barrels

Filling a crock from a barrel stores `quantityServings = stack / (itemsPerLitre * 4)`.

### What this means for F&F

- Any F&F inventory that holds food will spoil it if it is a `BlockEntityContainer`, because
  the base container ticks transitions every 10 s (see 10-inventories). The storehouse is one.
- A crock of pickled vegetables or a sealed meal is the longest-lived food form in the game
  (0.1 modifier). If villages ever stockpile food as items, crocks are the right container and
  must not be mis-classed as Stone (section 1).

---

## Ledger cross-check

**A1. Food classification credits harmful items. Confirmed in part, question settled.**
- Confirmed: deathcap has `nutritionProps` (satiety 80, health -50) and is in the exclude
  list, so the list is load-bearing for mushrooms.
- Settled: rot has **no** `nutritionProps`, so the fallback cannot credit rot.
- Missing: `bitterbolete` (health -1) and `golddropmilkcap` (health -2.5) are harmful and
  absent from the exclude list.

**A2. Crocks classify as Stone. Confirmed, code corrected.**
- The fired code is `crock-{color}-fired`, which contains `rock-` (`resources.json:164`) and
  hits Stone before Clay. The ledger's `crock-burned` does not exist.

**A5. Cooked pot is not credited back as a container. Confirmed, settled.**
- The cooked pot is `claypot-{color}-cooked` with `emptiedBlockCode: claypot-{color}-fired`.
  Neither code matches any pool, so a fix needs **both** the `emptiedBlockCode` lookup and a
  `claypot` fragment in the Clay list. Bowls need `eatenBlock` instead of `emptiedBlockCode`.

### Engine facts not in the ledger or CLAUDE.md

- `ServingsIn > 0` credits glue, leather, potash and other `cooksInto` pots
  (`dirtyclaypot-*-cooked`) as food.
- Rotten meals keep `quantityServings` and are still credited as food.
- Spoilage stops above 75 degrees; a sealed crock with a meal spoils at 0.1 speed.

### CLAUDE.md engine notes

None of the current notes cover cooking or perishability; nothing is contradicted.

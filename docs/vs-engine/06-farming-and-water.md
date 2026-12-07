# 06. Farming, crops and water

How farmland, crops, dead crops, tilling, watering and water blocks work in Vintage Story 1.22.7, read from the decompiled VSSurvivalMod and VintagestoryLib and from `D:\Vintagestory\assets\survival`. The farming code lives in a three-level class chain, and most of the interesting numbers are in the middle one:

```text
BlockEntityFastForwardGrowth   ticking, catch-up, light, temperature pause, greenhouse
  BlockEntitySoilNutrition     nutrients, fertility tiers, moisture, water search, weeds, salt
    BlockEntityFarmland        crops: planting, stage timing, damage, death, drops
```

Derived numbers are labelled "computed" and the formula is given. Everything else is quoted from code or JSON.

---

## 1. Ticking and catch-up (`BlockEntityFastForwardGrowth`)

- **Tick listener.** `registerTickListener`: server only, and only if world config `processCrops` is true (`GetBool("processCrops", true)`). Interval `4500` ms with a random initial offset `rand.Next(4500)`. Each tick does nothing unless `World.IsFullyLoadedChunk(Pos)`.
- **`Update(dt)`.** `hoursPassed = TotalHours - totalHoursLastUpdate`. Each step is `3.0 + rand.NextDouble()` game hours. If less than one step has passed it runs `ShortUpdate` only (moisture). A negative gap (time rolled back) calls `onRollback`.
- **Catch-up cap.** If more than `DaysPerYear * HoursPerDay` hours have passed, the excess is skipped (`totalHoursLastUpdate += num - num3`). At most one year is simulated after a reload.
- **Climate per step.** One `GetClimateAt(Pos, ForSuppliedDate_TemperatureRainfallOnly, ...)` at the start; if that is null (map region not loaded) the whole update is abandoned and retried later. Then each step re-uses it through `GetClimateAt(Pos, climateAt, ForSuppliedDate_TemperatureRainfallOnly, totalHoursLastUpdate / hoursPerDay)`, so historical temperature and rain are reconstructed for every 3 to 4 hour step.
- **Temperature pause.** Per step: `num5 = 1 + (T - DelayGrowthBelowTemperature) * LossPerDegree`; `growthPaused = rand.NextDouble() > num5`. From `assets/survival/config/farming.json`: `delayGrowthBelowTemperature: 10`, `lossPerDegree: 0.1`. So at 10 degrees or warmer growth never pauses, at 5 degrees half the steps pause, at 0 or colder every step pauses (computed).
- **Greenhouse.** If the farmland is not sky-exposed, `GetRoomness` returns 1 for a room with more skylights than non-skylights and no exits, and then `climateAt.Temperature += 5f` each step.
- **Light.** `lightGrowthSpeedFactor = Clamp(1 - (DelayGrowthBelowSunLight - (light - depth)) * LossPerLevel, 0, 1)` with `delayGrowthBelowSunLight: 19`, `lossPerLevel: 0.1` (farming.json). `light` is `OnlySunLight` at the crop block unless `allowUndergroundFarming` (then `MaxLight`), and `depth = Max(0, SeaLevel - Pos.Y)` unless underground farming is allowed. The factor is used as a delay, see section 4.

### What this means for F&F

- Fields grow while nobody is watching **as long as the chunk is loaded**, and an unloaded field catches up (up to a year) the moment its chunk is fully loaded again, with the real weather of the missed days. Crops can die during catch-up. Farm state is never stale for long once a player is nearby, but a scan of an unloaded field reads whatever state it had when it unloaded.
- There is no per-block random tick involved. Growth is entirely this 4.5 s listener.

---

## 2. Fertility, nutrients and recovery (`BlockEntitySoilNutrition`)

### Fertility tiers

`BlockEntitySoilNutrition.Fertilities` (an ordered dictionary): `verylow 5`, `low 25`, `medium 50`, `compost 65`, `high 80`. These are nutrient points, 0 to 100 scale. They match `fertilityByType` in `assets/survival/blocktypes/soil/farmland.json` (`*-verylow 5` ... `*-high 80`). Note the **soil** block's own `fertilityByType` in `soil/soil.json` is a different scale (`soil-verylow-* 100` up to `soil-high-* 300`); that is block `Fertility` used by worldgen and plants, not farmland nutrients.

### `OnCreatedFromSoil(Block block, TreeAttribute existingFertilityData = null)`

```csharp
base.OnCreatedFromSoil(block, existingFertilityData);   // totalHoursLastUpdate = now
if (existingFertilityData == null) {
    string text = block.Variant["fertility"];
    if (text == null || !Fertilities.TryGetValue(text, out value)) value = 25f;
    originalFertility[0..2] = (int)value;
    nutrients[0..2]         = originalFertility;
} else {
    loadEnvData(existingFertilityData);   // nutrients, slow release, moisture, originalFertility, ... from the tree
}
tryUpdateMoistureLevel(Calendar.TotalDays, searchNearbyWater: true);
```

Three things follow from this code:

1. **Fertility comes from the block passed in, not from the farmland block.** The `fertility` variant of whatever block you pass (the soil that was tilled) sets the starting and target nutrients. A missing or unknown variant gives 25.
2. **If you pass `existingFertilityData`, the block argument is ignored completely.** `originalFertility` is loaded from the tree's `originalFertilityN/P/K` ints.
3. Right after, `tryUpdateMoistureLevel` runs `updateMoistureLevel`, which (when it returns true) calls `UpdateFarmlandBlock`. `BlockEntityFarmland.UpdateFarmlandBlock` computes `GetFertilityLevel(average of originalFertility)` and `ExchangeBlock`s the farmland to the matching `fertility` and `state` (`moist`/`dry`) variant. **The farmland block's fertility variant is cosmetic and is overwritten by the block entity** on its first moisture update and at the end of every interval update.

Vanilla callers: `ItemHoe.DoTill` (passes the tilled soil and, if the soil had a `BlockEntitySoilNutrition`, its saved tree), `BlockFarmland.OnBlockPlaced` (passes `byItemStack.Block` for creative placement), `BEBehaviorFruitingBush`.

### Growth rate from nutrients and moisture (`GetGrowthRate`)

```csharp
float m = (float)Math.Pow(Math.Max(0.01, moistureLevel * 100f / 70f - 0.143), 0.35);
float n = nutrients[(int)nutrient];
n > 75 ? m * 1.1 : n > 50 ? m * 1.0 : n > 35 ? m * 0.9 : n > 20 ? m * 0.6 : n > 5 ? m * 0.3 : m * 0.1
```

The comparisons are strict. **A tile at exactly 5 (verylow) gets 0.1, and a tile at exactly 50 (medium) gets 0.9, not 1.0.** Fresh tiers therefore give: verylow 0.1, low 0.6, medium 0.9, compost 1.0, high 1.1.

Moisture factor `m`, computed from the formula: moisture 1.0 gives 1.09, 0.75 gives 0.97, 0.5 gives 0.82, 0.25 gives 0.58, and anything at or below 0.1 bottoms out at 0.01^0.35 = 0.20.

### Consumption (`BlockEntityFarmland.ConsumeNutrients`)

Each stage advance consumes `NutrientConsumption / Max(1, GrowthStages - 1)` of the crop's `RequiredNutrient`, floored at 0. A crop planted at stage 1 advances `GrowthStages - 1` times, so one full crop takes exactly `NutrientConsumption` from one nutrient.

### Recovery and fallow (`updateSoilFertility`, once per 3 to 4 hour step, skipped when the step is temperature-paused)

- Recovery speed `fertilityRecoverySpeed` = world config `GetFloat("fertilityRecoverySpeed", 0.25f)` per step, for each of N, P, K.
- If a crop is planted, the nutrient it consumes recovers at a third of that (`array[(int)currentlyConsumedNutrient] /= 3f`).
- `RecoverFertility` (overridden in `BlockEntityFarmland`) is false while the crop is **ripe**: no recovery at all while a ripe crop stands.
- Recovery only fills up to `originalFertility`: `nutrients[i] += Max(0, r + Min(0, orig - n - r))`.
- Slow-release fertiliser: each step moves `Min(0.25, slowRelease)` into nutrients, nutrients capped at 100. Above `originalFertility` with no slow release left, nutrients decay by 0.05 per step back down to it.
- Fertiliser is applied by a player interacting with the farmland (`OnBlockInteract`) with an item carrying `fertilizerProps`; slow release per nutrient is capped at 150; `PermaBoost` permanently raises `originalFertility` once per boost code.

Fallow recovery is therefore 0.25 per 3 to 4 game hours, 1.5 to 2.0 points per 24-hour day (computed), only on days warm enough that steps are not paused.

### What this means for F&F

- **The tier ladder on farmland blocks is not what decides fertility.** `AiTaskVillagerFarmer.Till` (`src/Entity/AITask/AiTaskVillagerFarmer.cs:261-291`) places `FarmlandFor(tier)` and then calls `OnCreatedFromSoil(soil, null)` with the natural soil it just replaced (`:270`, `:286`). The nutrients come from that soil's `fertility` variant, and the engine then swaps the block to that soil's grade. A tier 0 village tilling `soil-medium-*` gets medium farmland (50 nutrients); a tier 3 village tilling `soil-low-*` gets low farmland (25). The "tier 0 lays verylow" premise in `Exhausted`'s comment (`:358-363`) and in CLAUDE.md is only true where the natural soil is verylow.
- **`Relay` (`:193-231`) does not raise fertility and costs earth on every pass, forever.** It carries the old block entity's tree and calls `now.OnCreatedFromSoil(soil, carried)` (`:226`). Because `carried` is not null, the engine ignores `soil` and reloads the old `originalFertility`. Within seconds the next `ShortUpdate` finds at least 0.03 hours since the last moisture update, `updateMoistureLevel` returns true, and `UpdateFarmlandBlock` exchanges the block back to the old grade. `NeedsRelaying` (`:169-191`) then sees the old grade again and the farmer pays `RelayCost = 2` earth again. The comment at `:222-224` ("That second call is what raises the fertility it recovers toward") is the opposite of what the engine does. Fix: before restoring, overwrite the tree's ints, `carried.SetInt("originalFertilityN", v)` and likewise `P` and `K`, where `v` is `BlockEntitySoilNutrition.Fertilities[grade]`, then pass `carried`. Optionally raise `n`, `p`, `k` floats too if relaying should refill the soil. Or call `OnCreatedFromSoil(soil, null)` after `FromTreeAttributes`, which resets nutrients to the new value and keeps moisture.
- Because of the strict `> 5` test, verylow farmland grows at a tenth of the rate whatever the moisture. That is the same penalty CLAUDE.md attributes only to a missing `OnCreatedFromSoil`.
- `FFConfig.Work.RotateBelowNutrient = 20` (`src/Core/FFConfig.cs:398`) sits right on an engine band edge: at 20 and below the rate is 0.3, above it 0.6. That is a sensible threshold, now with a reason.

---

## 3. Moisture and water (`BlockEntitySoilNutrition`)

### The water search (`GetNearbyWaterDistance`)

```csharp
Api.World.BlockAccessor.SearchFluidBlocks(
    new BlockPos(Pos.X - 4, Pos.Y, Pos.Z - 4), new BlockPos(Pos.X + 4, Pos.Y, Pos.Z + 4),
    (block, pos) => {
        if (block.LiquidCode == "water")     waterDistance = Min(waterDistance, Max(|dx|, |dz|));
        if (block.LiquidCode == "saltwater") saltWater = true;
        return true;
    },
    (cx, cy, cz) => farmlandIsAtChunkEdge = true);
if (saltWater) damageAccum[4] += hoursPassed;          // EnumCropStressType.Salt
if (farmlandIsAtChunkEdge) { result = Deferred; return 99f; }
if (waterDistance < 4f)    { result = Found;    return waterDistance; }
result = NotFound; return 99f;
```

- `BlockAccessorBase.SearchFluidBlocks` iterates the box **inclusive** on both ends and reads only the **fluid layer** (`chunkData.GetFluid`). So: a 9 by 9 square at the farmland's own Y, no vertical range, Chebyshev distance.
- Only `LiquidCode == "water"` counts. From the liquid JSONs: `water`, `rapidwater` and `rivulet` have `liquidCode: "water"`; `saltwater` is `"saltwater"`; `boilingwater` is `"boilingwater"`; `lakeice` has none. Flowing water of any height counts the same as a source.
- A distance of 4 is "not found", so water exactly four away contributes nothing.
- If any chunk in the box is missing, the search is deferred and the moisture update for that step is skipped.
- The result is cached in `lastWaterDistance`. It is re-searched once per interval update (the first step of each `Update` that has at least 3 to 4 hours to process) and in `OnCreatedFromSoil`. `ShortUpdate` uses the cache.

### The moisture formula (`updateMoistureLevel`)

```csharp
float waterMoisture = Clamp(1 - waterDistance / 4, 0, 1);              // 0.75, 0.5, 0.25 at 1, 2, 3
double hours = Min((totalDays - lastMoistureLevelUpdateTotalDays) * HoursPerDay, totalHoursWaterRetention);
if (hours < 0.03) { moistureLevel = Max(moistureLevel, waterMoisture); return false; }
moistureLevel = Max(waterMoisture, moistureLevel - hours / totalHoursWaterRetention);
if (skyExposed)
    while (hours > 0) {                                                  // one sample per game hour
        precip = Wsys.GetPrecipitation(Pos, totalDays - hours / HoursPerDay, baseClimate);
        moistureLevel = Clamp(moistureLevel + precip / 3, 0, 1);
        hours--;
    }
lastMoistureLevelUpdateTotalDays = totalDays;
return true;
```

- `totalHoursWaterRetention = HoursPerDay * 4f` (set in `Initialize`): 96 hours. Moisture above the water floor decays linearly by 1/96 per hour, from 1.0 to 0.1 in 86.4 hours (computed).
- Nearby water sets a permanent floor; it does not add on top.
- Rain: only if sky-exposed, which is `GetRainMapHeightAt(X, Z) <= Pos.Y + RainHeightOffset`. `RainHeightOffset` is 1 while a crop stands, because crop blocks are `rainPermeable: false` in their JSON. Each game hour adds `precipitation / 3`, where precipitation is `Max(0, cloudness - 0.5)` (file 05, section 3).
- A brand new block entity has `lastMoistureLevelUpdateTotalDays = 0`, so its first update processes the full 96-hour window: freshly tilled farmland immediately receives the last four days of rain.
- `IsVisiblyMoist => moistureLevel > 0.1` picks the `moist` block variant.

### Moisture threshold for growth

In `BlockEntityFarmland.beginIntervalledUpdate`'s step callback a stage only advances when `!(moistureLevel < 0.1)` and `totalHoursLastUpdate >= totalHoursForNextStage`. Below 0.1 nothing advances, and **nothing pushes the deadline back** (unlike the temperature pause). When moisture returns, the crop advances one stage per 3 to 4 hour step until it has caught up with its schedule. A drought delays a crop, it does not cost the whole dry period.

There is no death from drought anywhere in the code.

### Watering

- `BlockEntitySoilNutrition.WaterFarmland(float dt, bool waterNeightbours = true)` is public: `moistureLevel = Min(1, moistureLevel + dt / 2)`, and each horizontal farmland neighbour gets `WaterFarmland(dt / 3, false)` (so `+dt/6`). Then it updates moisture and the block variant.
- `BlockWateringCan`: `CapacitySeconds` from attribute `capacitySeconds`, default `32f`. Each interact step calls `WaterFarmland(secondsUsed - lastSecondsUsed)` on the targeted farmland and drains the same number of seconds. Two seconds of pouring takes a tile to full (computed from `dt / 2`).

### What this means for F&F

- `VillageRegistry.Irrigation` (`src/Village/VillageRegistry.Irrigation.cs`) gets the geometry right: wells are `water-still-7` in the fluid layer (`:212-213`) at the column's ground Y, which is the farmland's own Y, and four wells at plus and minus 3 put every tile of a 13 by 13 field within Chebyshev 3. Worst case is 0.25 moisture, growth factor 0.58 (computed). The header comment's numbers are correct.
- **Salt kills.** Any `saltwater` in the same 9 by 9 square adds the step's hours to the salt counter, which kills the crop at 48 like heat and cold (section 5). A coastal field next to the sea at its own level will lose every crop. Nothing in the mod checks for it.
- **Wells freeze** (file 05, section 3): lake ice is not `"water"` to this search.
- The planned channel upgrade (two full-length channels at plus and minus 3) raises the average but **does not raise the worst case**: the centre row is still 3 from both channels, 0.25. If better worst-case moisture is the goal, rows at plus and minus 2 leave the outer rows at 4 and dry, so it needs three channels (for example at -4, 0, +4, worst case distance 2, moisture 0.5). Work it through before building.
- `WaterFarmland` is a real API for a water-carrier job if the village ever needs one: walk to water, fill, walk to the field, call it. It lasts about three and a half days per full soak (computed).

---

## 4. Crop growth timing (`BlockEntityFarmland`)

### Planting (`TryPlant`)

`CanPlant()` is true only if the block above is null or has `BlockMaterial == Air`. `TryPlant` sets the crop block, sets `totalHoursForNextStage = TotalHours + GetHoursForNextStage()`, and runs each `CropBehavior.OnPlanted`.

### Hours per stage (`GetHoursForNextStage`)

```csharp
float days = crop.CropProps.TotalGrowthDays;
days = days > 0 ? days / 12f * DaysPerMonth : crop.CropProps.TotalGrowthMonths * DaysPerMonth;
return HoursPerDay * days / Max(1, GrowthStages - 1)
       * (1f / GetGrowthRate(RequiredNutrient))
       * (0.9 + 0.2 * rand.NextDouble())
       / growthRateMul;
```

- `TotalGrowthDays` in JSON is expressed for a 12-day month and rescaled. No vanilla survival crop uses it; they all use `totalGrowthMonths`.
- `growthRateMul` is world config `GetDecimal("cropGrowthRateMul", 1)`.
- The rate is sampled **when the stage is scheduled** (at planting and after each advance), from the nutrients and moisture at that moment. Planting into dry ground schedules a stage about five times longer (moisture factor 0.20 vs about 1).
- Low light pushes the deadline: each step adds `hourInterval * (1 - lightGrowthSpeedFactor)`.
- A temperature-paused step adds `previousHourInterval` to the deadline.
- When the deadline passes (and moisture is at least 0.1): `TryGrowCrop`, which runs crop behaviours (pumpkin vines), exchanges to stage + 1, consumes nutrients; then the next deadline is scheduled. One advance per step at most.

Example, computed from the formula for spelt (`totalGrowthMonths 1.78`, 9 stages) on a 9-day month: 16.02 days, 48.1 hours per stage at rate 1.0. On fresh medium farmland (0.9) at the irrigation worst case (moisture 0.25, factor 0.58) the rate is 0.52 and the crop takes about 30.5 days. On verylow (0.1) at the same moisture the rate is 0.058 and it takes about 275 days, longer than the 108-day year; even fully wet verylow ground takes about 147 days.

### Crop JSON (`assets/survival/blocktypes/plant/crop/*.json`, `plant/pumpkin/motherplant.json`)

Defaults when a key is absent come from `BlockCropPropertiesType`: `ColdDamageBelow = -5`, `HeatDamageAbove = 40`, `DamageGrowthStuntMul = 0.5`, `ColdDamageRipeMul = 0.5`. Those are marked (d). "Days" is computed as months x 9.

| Crop | Nutrient | Consumption | Stages | Months | Days (9/mo) | Cold below | Heat above |
|---|---|---|---|---|---|---|---|
| amaranth | N | 13.33 | 9 | 1.78 | 16.0 | 6 | 42 |
| cabbage | N | 36.67 | 12 | 1.375 | 12.4 | -5 (d) | 35 |
| carrot | K | 34.3 | 7 | 1.03 | 9.3 | -10 | 32 |
| cassava | K | 22.2 | 9 | 4.4 | 39.6 | 4 | 44 |
| fennel | N | 35 | 9 | 2.67 | 24.0 | -8 | 35 |
| flax | K | 44.4 | 9 | 1.78 | 16.0 | -5 (d) | 40 (d) |
| licorice | P | 35 | 9 | 2.67 | 24.0 | -8 | 35 |
| onion | P | 30 | 7 | 1.54 | 13.9 | -1 | 40 (d) |
| parsnip | P | 17.5 | 8 | 1.75 | 15.8 | -10 | 32 |
| peanut | P | 40 | 9 | 2.2 | 19.8 | 10 | 42 |
| pineapple | N | 14 | 16 | 5.6 | 50.4 | 6 | 48 |
| pumpkin (motherplant) | P | 30 | 8 | 1.7 | 15.3 | -5 (d) | 40 (d) |
| rice | K | 45 | 10 | 2 | 18.0 | 8 | 46 |
| rye | N | 35 | 9 | 1.78 | 16.0 | -12 | 27 |
| soybean | K | 32 | 11 | 1.14 | 10.3 | -5 (d) | 40 (d) |
| spelt | N | 35 | 9 | 1.78 | 16.0 | -5 (d) | 40 (d) |
| sunflower | N | 36 | 12 | 1.7 | 15.3 | -5 (d) | 40 (d) |
| turnip | N | 24 | 5 | 0.8 | 7.2 | -5 (d) | 27 |

Carrot, fennel, licorice, parsnip and rye set `damageGrowthStuntMul: 0.75`, `coldDamageRipeMul: 0.5`; the rest use the 0.5 defaults. Every crop JSON sets `tickGrowthProbability: 0.05` (only used off farmland, see below), `rainPermeable: false`, `blockmaterial: "Plant"` and `behaviors: [{name: "Unstable"}]`.

### Crops not on farmland

`BlockCrop.ShouldReceiveServerGameTicks`: if the block below's first code part is not `farmland`, the crop advances on random block ticks with probability `tickGrowthProbability`, and `GetNextGrowthStageBlock` wraps back to stage 1 after the last stage. Wild crops cycle forever. On farmland this path is off and growth is the block entity's job.

---

## 5. Damage, death and dead crops

### Damage counters (`BlockEntityFarmland.updateCropDamage`, once per step)

`damageAccum` is indexed by `EnumCropStressType`: `Unknown 0, TooHot 1, TooCold 2, Eaten 3, Salt 4`.

- Cold: if `T < ColdDamageBelow`. A **ripe** crop only sets `ripeCropColdDamaged` (a yield flag) and accumulates nothing. An unripe crop sets `unripeCropColdDamaged` and adds the step's hours to `damageAccum[2]`. Otherwise `damageAccum[2]` decays by `hours / 10`.
- Heat: if `T > HeatDamageAbove`, ripe or not, sets `unripeHeatDamaged` and adds hours to `damageAccum[1]`; otherwise decays by `hours / 10`.
- Salt: added by the water search (section 3), no decay while a crop stands.
- Any counter `> 48f` (and world config `allowCropDeath`, `GetBool("allowCropDeath", true)`): `SetBlock(deadcrop)` above, the dead crop's inventory slot 0 gets `new ItemStack(cropBlock)` (the crop block at its current stage), `deathReason = (EnumCropStressType)index`.
- With no crop, all flags and counters reset to zero.
- **The counter that killed a crop outlives it.** `damageAccum` is a field of `BlockEntitySoilNutrition` (the farmland), not of the crop, and the loop `break`s right after placing the dead crop, so the counter is left above 48. It is zeroed only by `OnCropBlockBroken` (called from `BlockCrop.OnBlockBroken`, i.e. breaking a *living* crop) or by a later update interval that finds no crop, 3 to 4 game hours on. `BlockEntityDeadCrop.OnBlockBroken` is empty and `SetBlock` calls neither. A dead crop cleared and re-sown inside that window kills the new crop on the next update, with the old death reason, whatever the new crop is. The farmer calls `OnCropBlockBroken()` after clearing a dead crop and before every sowing for this reason (Denvers, December 2026: one field ran through seven crops in a third of a game hour).
- `damageAccum` is not saved (only `saltExposed` is), so a restart also clears it.

So "48 accumulated hours" is net: an hour outside the band adds 1, an hour inside takes off 0.1. A crop that is 6 hours too cold every night and fine for 18 hours nets 4.2 hours a day and dies on about the twelfth night (computed). Ripe crops never die of cold.

**Animals eating crops.** `BlockEntityFarmland` implements `IAnimalFoodSource` and registers itself as a POI of type `"food"` on the server. `IsSuitableFor` matches the crop's `foodTags` attribute against the animal's diet (several crops declare `foodTags: ["nibbleCrop"]`, some only for early stages). `ConsumeOnePortion` replaces the crop with a dead crop whose `deathReason = Eaten`.

### Harvest drops (`BlockCrop.GetDrops` then `BlockEntityFarmland.GetDrops`)

- `BlockCrop.GetDrops`: off farmland, the multiplier is scaled by the player's `wildCropDropRate` stat (1 with no player) and every non-seed stack by `WildCropDropMul = 0.25` (`RoundRandom`). On farmland it hands the stacks to the farmland.
- `BlockEntityFarmland.GetDrops`: returns drops unchanged unless the crop is damaged or the block above is a dead crop, **and also unchanged if world config `harshWinters` is false**. Otherwise the multiplier is `ColdDamageRipeMul` (ripe cold), `DamageGrowthStuntMul` (unripe heat or cold), or for a dead crop `Max(ColdDamageRipeMul, DamageGrowthStuntMul)`, or 0 if eaten. Stacks matching the farmland block's `debuffUnaffectedDrops` attribute pass through untouched; `farmland.json` sets `debuffUnaffectedDrops: ["seeds-*"]`, so **seeds are never reduced by damage**. Fractional stacks round randomly.
- Each drop rolls `GameMath.RoundRandom(random, Quantity.nextFloat(multiplier))` (`BlockDropItemStack.GetNextItemStack`), and a result of 0 returns null.
- Seed quantities in the crop JSONs: last (ripe) stage `avg 1.2` for every crop; second-to-last `0.99` or `1` for carrot, cabbage, onion, parsnip, turnip, fennel, licorice, amaranth, cassava, peanut, soybean, pineapple (stages 11 to 15); every earlier stage `avg 0.7`. Rye, spelt, flax, rice and sunflower have no second-to-last entry. A ripe harvest returns 1 seed 80% of the time and 2 seeds 20% of the time (computed from `RoundRandom(1.2)`).
- Farmland itself drops nothing (`drops: []` in `farmland.json`).

### Dead crops (`BlockDeadCrop`, `BlockEntityDeadCrop`)

`BlockDeadCrop.GetDrops` defers to `BlockEntityDeadCrop.GetDrops(byPlayer, dropQuantityMultiplier)`:

```csharp
ItemStack[] array = inv[0].Itemstack.Block.GetDrops(Api.World, Pos, byPlayer, dropQuantityMultiplier);
ItemStack seed = array.FirstOrDefault(s => s.Collectible is ItemPlantableSeed);
if (seed == null) {
    seed = inv[0].Itemstack.Block.Drops.FirstOrDefault(b => b.ResolvedItemstack.Collectible is ItemPlantableSeed)?.ResolvedItemstack.Clone();
    if (seed != null) array = array.Append(seed);
}
return array;
```

- The inner call is `BlockCrop.GetDrops` at the dead crop's position, so it goes through the farmland below, which sees a `BlockEntityDeadCrop` above and applies the dead-crop multiplier to non-seed drops.
- If the roll produced no seed, exactly one seed is appended: `ResolvedItemstack` is built as `new ItemStack(item)` in `BlockDropItemStack.Resolve`, stack size 1, and it ignores the multiplier. **A dead crop always returns at least one seed**, including an eaten one, and at a multiplier of 0 it returns exactly one seed and nothing else.
- `BlockEntityDeadCrop.OnBlockBroken` is empty. The `deadcrop` block JSON has `drops: []`, `replaceable: 3000`, `blockmaterial: "Plant"`, behaviour `Unstable`.

### What this means for F&F

- `AiTaskVillagerFarmer.ClearDead` (`src/Entity/AITask/AiTaskVillagerFarmer.cs:114-160`) is correct: it takes drops once at multiplier 1 and clears with `SetBlock(0)`. Dead crops refund their seed, so crop death costs the season's food, not the seed stock.
- `WorldCatalogue.SeedsThatSurvive` (`src/Village/WorldCatalogue.cs:510-535`) scores cold room against the coldest night of the year. The engine only kills **unripe** crops by cold and lets the counter decay at a tenth of the rate it grows, so the test is stricter than the engine (fine), but it ignores salt and ignores the growth pause below 10 degrees, which is what actually stops winter crops. A crop that survives a place can still take most of the year to ripen there.
- `harshWinters = false` turns off all damage yield penalties, but not crop death.
- Village livestock is an `IAnimalFoodSource` client of the same POI system. If the herder's animals have a diet that accepts `nibbleCrop` and can reach a field, they will eat it, and the farmer will dutifully clear the "dead" crops.

---

## 6. Weeds

In `BlockEntitySoilNutrition.beginIntervalledUpdate`, each step sets `growTallGrass |= rand.NextDouble() < 0.006`. At the end of the update, if the block above is `Air`, one weed is placed from `farming.json`'s `weedBlockCodes` by weighted chance: `tallgrass-veryshort-free`, `tallgrass-short-free`, `tallgrass-mediumshort-free`, `tallgrass-medium-free` (chance 1 each) and `flower-horsetail-free` (0.2). `TotalWeedChance` is their sum (4.2, computed in `ModSystemFarming`). Weeds only grow on empty farmland.

### What this means for F&F

- **A weed blocks sowing forever.** `CanPlant` needs `Air` above. `NeedsSowing` (`:296-308`) returns false, `NeedsTilling` needs `BlockSoil` so it does not apply to farmland, and nothing else targets a tallgrass block standing on farmland. Any tile left unsown for long enough (a village out of seed, a crop picked but not re-sown) grows a weed and is lost to the field. The farmer needs a "clear weed on farmland" step before sowing, using `BreakAndCarry` on the block above (and the drops are thatch).

---

## 7. Tilling (`ItemHoe`)

`ItemHoe.OnHeldInteractStep` calls `DoTill` once after `secondsUsed > 0.6`, if the player has build access. `DoTill`:

- requires the target block's code path to start with `soil`;
- picks `farmland-dry-` + `block.LastCodePart(1)` (the soil's fertility variant);
- if the soil had a `BlockEntitySoilNutrition` (soil that used to be farmland), saves its tree;
- **requires `player != null`**: a non-player entity holding a hoe tills nothing;
- sets the block, damages the hoe by one use (`DamageItem`), and calls `OnCreatedFromSoil(block, treeAttribute)`.

Farmland never reverts to soil on its own in this code.

### What this means for F&F

- The mod cannot reuse `ItemHoe.DoTill` for villagers (player check), so its own `Till` is the right approach. Pass the soil's saved tree when there is one, the way the hoe does, so re-tilled ground keeps its history.
- `Till` does not damage a hoe. Under the "tool gates are load-bearing" rule it should, the way `DoTill` does.

---

## 8. Water blocks

- `assets/survival/blocktypes/liquid/water.json`: `code: "water"`, variant groups `flow` (`n, ne, e, se, s, sw, w, nw, d, still`) and `height` (`1` to `7`), `liquidCode: "water"`, `liquidLevelByType` 1 to 7 from the height, `replaceable: 9500`. Classes: `water-still-*` is `BlockWater`, `water-d-*` `BlockWaterfall`, others `BlockWaterflowing`. Behaviour `FiniteSpreadingLiquid` with `spreadDelay: 75`, `collidesWith: "lava"`.
- Source: `BlockBehaviorFiniteSpreadingLiquid.IsLiquidSourceBlock` is `LiquidLevel == 7`. `water-still-7` is a source and stays put if nothing lets it flow.
- Fresh vs salt: separate block types with separate `liquidCode` values (`water`, `saltwater`); they are not variants of one block.
- Layers: `BlockWater` derives from `BlockForFluidsLayer`. `BlockAccessorRelaxed.SetBlock` writes a block with `ForFluidsLayer` into the fluid layer automatically; `SetBlock(id, pos, layer)` lets you pick (1 solid, 2 fluid).
- Farmland's `liquidBarrierOnSides: [1,1,1,1,1,1]` stops water flowing into its sides.
- **Wells and irrigation:** vanilla has no well block, no irrigation block and no pump for farms (no `*well*` or `*irrig*` blocktype under `assets/survival/blocktypes`; the only `pump*` files are `machine/jonas/pumphead1.json` and two pump doors, which are lore machinery). Irrigation in vanilla is "water in the fluid layer within 3 blocks at the same Y". The mod's wells are its own construct.

---

## Ledger cross-check

- **A6 (`Withdraw`/`CanAfford` true for zero):** not engine. Relevant here only because `Relay` gates on `Registry.Spend` with `RelayCost = 2` hard-coded, so A6 does not reach it, but the relay loop above drains real earth on every pass.
- **E5 (clearing destroys player blocks; `Plant` is crops):** confirmed from the JSON side. Every crop and `deadcrop` is `blockmaterial: "Plant"`, so a material test catches all of them.
- **Design note "Field irrigation ... channel upgrade, better moisture, costs 15%":** 2 x 13 = 26 of 169 tiles is 15.4% (computed), so the cost is right, but the worst-case moisture stays 0.25. See section 3.
- **Design note "crop choice checking the climate on the re-sow path":** the engine kills unripe crops by cold, ripe and unripe by heat, and any crop by salt. Climate checks cover the first two only.
- **New, economy (A-class):** `AiTaskVillagerFarmer.Relay` pays earth every pass forever and never changes fertility (section 2).
- **New, producing job (B-class):** weeds on unsown farmland permanently block sowing (section 6). `Till` wears no tool (section 7).

## CLAUDE.md check ("Farm numbers" paragraph, the dead crop trap, and the Engine note)

- "farmland moisture comes from fresh water within Chebyshev 4 on the farmland's own Y, as `clamp(1 - dist/4, 0, 1)`, so four blocks out is exactly zero": **correct.** Add: fluid layer only, `LiquidCode == "water"` exactly (rapidwater and rivulet count, frozen lake ice does not), and a missing chunk in the 9 by 9 box defers the update.
- "below 0.1 a crop stops advancing but does not die": **correct but incomplete.** The stage deadline is not pushed back, so the crop catches up one stage per 3 to 4 hours once wet. Low moisture also slows every stage scheduled while dry (moisture factor down to 0.20).
- "What kills a crop is 48 accumulated hours outside its own ColdDamageBelow / HeatDamageAbove": **partly wrong.** The 48 is net of a decay of a tenth of an hour per good hour; cold only accrues on **unripe** crops; salt water within the 9 by 9 square kills on the same 48; animals eating a crop also turn it into a dead crop; and `allowCropDeath = false` disables all of it.
- "after which the tile becomes a deadcrop block holding the crop it was": **correct**, including the stage.
- "Tier 0 farmland starts all three nutrients at 5": **wrong as a general statement.** Nutrients come from the `fertility` variant of the soil passed to `OnCreatedFromSoil`, which in the mod is the natural soil being tilled, and the engine then re-variants the farmland block to match. It is 5 only where the natural soil is `verylow`. Where it is 5, growth runs at a tenth of the rate because the band test is `> 5`.
- Dead crop trap, "`BlockEntityDeadCrop.GetDrops` appends a seed cloned off the crop's drop table unscaled by the drop multiplier": **correct**, with two additions: the seed is appended only when the normal roll produced none, and it is exactly one seed (stack size 1). Seeds are also exempt from damage multipliers through `debuffUnaffectedDrops`, so every dead crop, even an eaten one, yields at least one seed.
- Engine note "`BlockEntityFarmland.OnCreatedFromSoil` is essential. Without it new farmland has zero fertility and grows at a tenth speed": **correct** (nutrients 0 is in the `<= 5` band, rate 0.1). But it is also the call that **ignores the soil when given existing data**, which is what breaks `Relay`. And "while looking like the best soil in the game" is not quite right either: the block keeps whatever fertility variant it was placed as until the block entity's first `UpdateFarmlandBlock`, which without `OnCreatedFromSoil` re-variants it to verylow (average original fertility 0) within seconds, at its first moisture update.

## Engine facts not yet in CLAUDE.md or the ledger

- Farmland ticks every 4.5 s, only in fully loaded chunks, in 3 to 4 game-hour steps, and catches up at most one year.
- Growth pauses probabilistically below 10 degrees and always at 0 or below; greenhouses add 5.
- Strict nutrient bands: verylow 0.1, low 0.6, medium 0.9, compost 1.0, high 1.1 on fresh ground.
- Recovery 0.25 per step toward `originalFertility`, a third for the crop's own nutrient, none while ripe, world config `fertilityRecoverySpeed`.
- World config keys that change farming: `processCrops`, `cropGrowthRateMul`, `fertilityRecoverySpeed`, `allowCropDeath`, `allowUndergroundFarming`, `harshWinters`.
- New farmland absorbs the last 96 hours of rain on creation.
- `WaterFarmland(dt)` is a public way to water a tile: `+dt/2`, neighbours `+dt/6`.
- Ripe harvest seed is `avg 1.2` for every vanilla crop; unripe stages give `avg 0.7`, so harvesting early loses seed on average.
- Crops off farmland grow on random ticks and cycle back to stage 1.
- Farmland is a `"food"` POI that animals can eat from.

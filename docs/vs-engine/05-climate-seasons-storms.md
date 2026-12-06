# 05. Calendar, climate, weather, temporal storms, day and night

This file covers how Vintage Story 1.22.7 keeps time, how it answers "how warm and wet is it here, now or on some other date", how rain and snow are computed, how temporal storms are scheduled and what they actually do, and how to ask "is it night". Everything below was read out of the decompiled assemblies (VintagestoryLib, VintagestoryAPI, VSEssentials, VSSurvivalMod) and the survival mod's embedded world config. Where a number is derived rather than quoted, the formula it comes from is given next to it and it is labelled "computed".

The world config attribute list and playstyle presets are not a JSON file under `assets/`. They are a string embedded in `VSSurvivalMod/Properties/AssemblyInfo.cs` as the `WorldConfig` property of the `ModInfo` attribute. Quotes from it below are cited as "survival WorldConfig".

---

## 1. The calendar

Class: `Vintagestory.Common.GameCalendar` (implements `IGameCalendar`). The server instance is created in `ServerSystemCalendar.OnBeginModsAndConfigReady`.

### Fields and how they are set

| Thing | Value and source |
|---|---|
| `HoursPerDay` | field initialiser `24f` in `GameCalendar`; loaded from `SaveGame.HoursPerDay` (initialiser `24f`) in `ServerSystemCalendar.OnBeginGameReady`. No world config key sets it. |
| `DaysPerMonth` | `Math.Max(1, worldConfiguration.GetAsInt("daysPerMonth", 12))` in `ServerSystemCalendar.OnBeginModsAndConfigReady`. The code default is **12**, but the survival WorldConfig attribute defaults to `"9"` and every survival playstyle preset writes `"daysPerMonth": "9"`. So a normal survival world has 9, a world whose config lacks the key has 12. Options offered: 30, 20, 12, 9, 6, 3. |
| `DaysPerYear` | `DaysPerMonth * 12`, so 108 on a default world. |
| `MonthsPerYear` | `DaysPerYear / DaysPerMonth`, always 12. |
| `SpeedOfTime` | sum of all `TimeSpeedModifiers` values (`CalculateCurrentTimeSpeed`). The constructor sets `timeSpeedModifiers["baseline"] = 60f`. |
| `CalendarSpeedMul` | field initialiser `0.5f`; persisted in the save (`SaveGame` sets `CalendarSpeedMul = 0.5f` for new games and for saves older than 1.13). Changed by `/time calendarspeedmul` (`CmdTime`). |
| `MoonOrbitDays` | `8`. |

### Time arithmetic

`GameCalendar.Tick` advances `timespan` by `elapsedRealSeconds * SpeedOfTime * CalendarSpeedMul` game seconds. So on defaults one real second is 60 x 0.5 = 30 game seconds (computed).

- `TotalHours => timespan.TotalHours`
- `TotalDays => timespan.TotalHours / HoursPerDay + timelapse`
- `HourOfDay => timespan.TotalHours % HoursPerDay` (float), `FullHourOfDay` is the int.
- `DayOfYear => (int)(TotalDays % DaysPerYear)`
- `YearRel => GameMath.Mod(TotalDays, DaysPerYear) / DaysPerYear` (0..1)
- `Month => (int)Math.Ceiling(YearRel * MonthsPerYear)`, `Monthf => YearRel * MonthsPerYear`
- `Dusk => HourOfDay / HoursPerDay > 0.5` (that is "afternoon or later", not real dusk)

**Day length in real time** is `DayLengthInRealLifeSeconds = 3600 * HoursPerDay / SpeedOfTime / CalendarSpeedMul` (`CalculateCurrentTimeSpeed`). On defaults: 3600 x 24 / 60 / 0.5 = 2880 real seconds, 48 real minutes per game day (computed). The WorldConfig labels agree: "9 days (7.2 real life hours)" is 9 x 48 minutes.

**World start date.** `SaveGame.GetTotalGameSecondsStart` returns `28800 + 86400 * daysPerMonth * 4`. A new world therefore starts at 08:00 on day `4 * DaysPerMonth`, which with 9-day months is `TotalDays = 36.33` (computed), `YearRel` 0.336, month 5, spring. `TotalDays` never starts at zero, which matters for anything that scales with it (temporal storm strength, section 5).

**When time stops.** `ServerSystemCalendar.updateGameWorldCalendarRunningState`: the calendar stops on server pause, and stops when there are zero playing clients **unless** `server.Config.PassTimeWhenEmpty` is true. So on a default dedicated server with nobody on, no game days pass at all.

**Sleeping players speed time up.** `ModSleeping.FastTick` ramps a `"sleeping"` time speed modifier by `+400` per real second while all players sleep, clamped to `17000` (`GameMath.Clamp(GameSpeedBoost + dt * (AllSleeping ? 400 : -2000), 0f, 17000f)`). Added to the baseline 60, that is up to 17060 / 60, about 284 times normal speed (computed). It is cancelled by `WakeAllPlayers` if a storm starts and storm sleeping is disallowed.

**Calendar packets.** The server resends the full calendar to clients every `MagicNum.CalendarPacketSecondInterval = 60` real seconds.

### Seasons and hemisphere

- `GetHemisphere(pos)` calls `OnGetHemisphere`, which `SurvivalCoreSystem` sets (server: at `EnumServerRunPhase.GameReady`) to `OnGetLatitude(posZ) > 0 ? North : South`. Before that it defaults to North.
- `GetSeasonRel(pos)`: `SeasonOverride` if set, else `YearRel` in the north and `(YearRel + 0.5) % 1` in the south.
- `GetSeason(pos)` thresholds on season rel: below `0.2164` winter, below `0.4685` spring, below `0.726` summer, below `0.9726` fall, else winter.
- `SeasonOverride` comes from the `"seasons"` world config key in `SurvivalCoreSystem.applySeasonConfig`: spring `0.33`, summer `0.6`, fall `0.77`, winter `0.05`, `enabled` leaves it null.

### Latitude

`GenMaps.getLatitude(posZ)` is installed as `Calendar.OnGetLatitude` by the standard and superflat world generators. For a non-realistic ("patchy") climate it returns `0.5`; the `GameCalendar` constructor default is also `posZ => 0.5`. For a realistic climate it is a triangle wave in Z between -1 and 1 with period set by `polarEquatorDistance` (WorldConfig default `"50000"`, but the `surviveandbuild` and `wildernesssurvival` presets write `"100000"`). Positive is the northern hemisphere.

### What this means for F&F

- `VillageSchedule.PhaseFor` (`src/Village/VillageSchedule.cs:40`) reads `Calendar.HourOfDay` against fixed hours from `FFConfig.ScheduleConfig` (`src/Core/FFConfig.cs:264-273`: work 7 to 19, sleep 21 to 6). That is consistent with the engine as long as `HoursPerDay` is 24, which nothing in vanilla changes. If you want to be robust, compare against `HoursPerDay * fraction` rather than raw hours.
- Anything in the mod that waits on `World.ElapsedMilliseconds` (the sleep task's `WalkTimeoutSeconds = 120` and `GaveUpStandDownSec = 45`, `src/Entity/AITask/AiTaskVillagerSleep.cs:29,53`) runs on real time and does not speed up when players sleep, while the night itself can pass about 284 times faster. A villager can be told "night is over" before its real-time timeout has even fired. That is fine for timeouts, but never use real time to measure a game-time duration.
- The day roll in `VillageRegistry.OnDayCheck` (`src/Village/VillageRegistry.cs:567`) reads `TotalDays`. The calendar only advances inside `ServerSystemCalendar.OnServerTick`, and on a server without `PassTimeWhenEmpty` not at all while it is empty. `OnDayCheck` runs every 5 seconds for every village whether loaded or not, so a multi-day catch-up (ledger C-D3) cannot come from normal play, even at the sleeping speed-up (5 real seconds at about 284x is under 12 game hours, computed). It needs a calendar jump: `/time` (`CmdTime` uses `Calendar.Add`), the mod's own `/ff` day commands, or a save played without the mod. Unloading is what makes those days unobserved, not what creates them.
- The starting date is 4 months into the year. A founding seed kit chosen on day 1 of a world is chosen in spring.

---

## 2. Climate: `GetClimateAt` and every mode

### Entry points

- `IBlockAccessor.GetClimateAt(BlockPos pos, EnumGetClimateMode mode = NowValues, double totalDays = 0)`. `BlockAccessorBase.GetClimateAt` swaps `totalDays` for `Calendar.TotalDays` when mode is `NowValues`, then calls `worldmap.GetClimateAt`.
- `GetClimateAt(BlockPos pos, ClimateCondition baseClimate, EnumGetClimateMode mode, double totalDays)` re-uses an existing condition: `ServerWorldMap` resets `baseClimate.Temperature = WorldGenTemperature` and `Rainfall = WorldgenRainfall`, then fires the climate handlers again. This is the cheap way to sample one position at many dates (farmland uses it, see file 06).
- `GetClimateAt(BlockPos pos, int climate)` takes a packed climate int directly.

### `EnumGetClimateMode` (VintagestoryAPI)

`WorldGenValues = 0`, `NowValues = 1`, `ForSuppliedDateValues = 2`, `ForSuppliedDate_TemperatureOnly = 3`, `ForSuppliedDate_TemperatureRainfallOnly = 4`.

### Server implementation (`ServerWorldMap.GetClimateAt`)

```csharp
ClimateCondition climate = getWorldGenClimateAt(pos, mode >= EnumGetClimateMode.ForSuppliedDate_TemperatureOnly);
if (climate == null)
{
    if (mode != EnumGetClimateMode.ForSuppliedDate_TemperatureOnly) return null;
    return new ClimateCondition { Temperature = 4f, WorldGenTemperature = 4f };
}
if (mode == EnumGetClimateMode.NowValues) totalDays = server.Calendar.TotalDays;
server.EventManager.TriggerOnGetClimate(ref climate, pos, mode, totalDays);
return climate;
```

`getWorldGenClimateAt` returns null when the position is invalid or when the map region's `ClimateMap` is null or empty (region not loaded or not generated). Otherwise it bilinearly samples the region's climate map (`GetUnpaddedColorLerpedForNormalizedPos`) and unpacks it: bits 16..23 temperature, 8..15 rainfall, 0..7 geologic activity.

- Temperature: `Climate.GetScaledAdjustedTemperatureFloat(unscaledTemp, pos.Y - seaLevel)` = `Clamp((unscaled - distToSealevel / 1.5) / 4.25 - 20, -20, 40)`. Altitude lapse rate is therefore 1 / (1.5 x 4.25), about 0.157 degrees per block above sea level (computed).
- Rainfall: `Climate.GetRainFall(rain, y)` = `Clamp(rain + (y - Sealevel) / 2 + 5 * Clamp(8 + Sealevel - y, 0, 8), 0, 255)`, then divided by 255. Rainfall rises with height above sea level and gets up to a +40 (of 255) bonus at and just below sea level. `Climate.Sealevel` is a static set by `GenTerra` to `TerraGenConfig.seaLevel`.
- Both `Temperature`/`WorldGenTemperature` and `Rainfall`/`WorldgenRainfall` are filled.
- Only when `temperatureRainfallOnly` is false (modes 0, 1, 2): `Fertility` from `Climate.GetFertilityFromUnscaledTemp(rain, unscaledTemp, posYRel)/255`, `GeologicActivity = (climate & 0xFF) / 255`, and `ForestDensity`, `ShrubDensity` from the region's forest and shrub maps.

The **client** (`ClientWorldMap.GetClimateAt`) never returns null, clamps temperature to -50..40 instead of -20..40, and always fills fertility and geologic activity. Do climate work on the server.

### The climate handlers (`OnGetClimate` event)

Registered handlers, in the order they are added. Mod phases run as whole passes over every mod system (`ModLoader.RunModPhase`), so everything registered in `Start` comes before anything registered in `StartServerSide`.

1. `ModTemperature.Event_OnGetClimate` (registered in `Start`). Runs for every mode except `WorldGenValues`. Computes temperature (below).
2. `WeatherSystemBase.Event_OnGetClimate` (registered by `WeatherSystemServer.StartServerSide`). Runs for every mode except `WorldGenValues` **and** `ForSuppliedDate_TemperatureOnly`. Replaces `Rainfall` with current precipitation: `Rainfall = Clamp(rainCloudness - 0.5, 0, 1)`, `RainCloudOverlay = Clamp(rainCloudness, 0, 1)`.
3. `ModSystemDevastationEffects.Event_OnGetClimate`. Only near the devastation area: within about 790 blocks horizontally (`HorDistanceSqTo(...) / 624100f < 1.1`) it suppresses rain and pulls temperature towards 17.

Because temperature runs first, its daily swing is computed from the **worldgen** rainfall in every mode, never from the current weather.

### Temperature formula (`ModTemperature.updateTemperature`)

With `yearRel = totalDays / DaysPerYear % 1` and `hourOfDay = totalDays % 1 * HoursPerDay`:

```text
t  = WorldGenTemperature
L  = |OnGetLatitude(pos.Z)| * 65
t -= L / 2
t += L * Smootherstep(|CyclicValueDistance(peakColdMonth, yearRel*12, 12)| / 6)
      peakColdMonth = 0.5 in the north, 6.5 in the south
      (SeasonOverride replaces yearRel*12 with SeasonOverride*12, north formula)
amp = 18 - Rainfall * 13
t += (SmoothStep(|CyclicValueDistance(4, hourOfDay, 24)| / 12) - 0.5) * amp
t += YearlyTemperatureNoise.Noise(totalDays, 0) * 3
t += DailyTemperatureNoise.Noise(totalDays, 0)
```

What that means, all computed from the formula:

- Seasonal swing is plus or minus `|latitude| * 32.5` degrees around worldgen temperature. At the equator (latitude 0) there are no seasons at all; at latitude 0.5 the swing is plus or minus 16.25.
- Coldest point of the year is month index 0.5 in the north (mid first month), 6.5 in the south.
- Daily swing is plus or minus half of `18 - 13 * rainfall`: 9 degrees either side in a dry place, 2.5 in a fully wet one. Coldest at hour 4, warmest at hour 16.
- Two noise terms are added on top: a slow one scaled by 3 (octave frequency 0.001 per day) and a fast one scaled by 1. Their output range was not measured, so the exact extra spread is not quoted here.

`GameMath.CyclicValueDistance(4, hourOfDay, 24)` uses a literal 24, so the hour-4 minimum assumes a 24-hour day. Fine on vanilla.

### Each mode, end to end (server)

| Mode | Unloaded region | Fertility, geologic, forest | Temperature handler | Rainfall replaced by weather |
|---|---|---|---|---|
| `WorldGenValues` | null | yes | no (pure worldgen) | no |
| `NowValues` | null | yes | yes, at `Calendar.TotalDays` | yes |
| `ForSuppliedDateValues` | null | yes | yes, at supplied date | yes |
| `ForSuppliedDate_TemperatureOnly` | **returns Temperature 4, WorldGenTemperature 4, everything else 0, no handlers** | no | yes | no (Rainfall stays worldgen) |
| `ForSuppliedDate_TemperatureRainfallOnly` | null | no | yes | yes |

`ClimateCondition` fields: `Temperature`, `WorldgenRainfall`, `WorldGenTemperature`, `GeologicActivity`, `Rainfall`, `RainCloudOverlay`, `Fertility`, `ForestDensity`, `ShrubDensity`, `Biome`. Note that `ClimateCondition.Fertility` is the worldgen climate's fertility (0..1), not farmland nutrients.

### What this means for F&F

- **CLAUDE.md's claim about `ForSuppliedDate_TemperatureOnly` is confirmed exactly.** For an unloaded or ungenerated map region it returns a new condition with `Temperature = 4f`, `WorldGenTemperature = 4f` and returns before `TriggerOnGetClimate`, so no season, day or noise is applied. Every other mode returns null. `WorldCatalogue.TemperatureRange` (`src/Village/WorldCatalogue.cs:458`) guards this correctly by asking `WorldGenValues` first.
- `WorldCatalogue.TemperatureRange` samples hour 4 and hour 16 of each month (`src/Village/WorldCatalogue.cs:474-475`). Those are exactly the coldest and warmest hours of the engine's daily curve. The 2 degree `SurvivalMargin` (`:428`) has to absorb both noise terms; their amplitude is unmeasured, so treat the margin as a guess, not a guarantee.
- `TemperatureRange` calls `GetClimateAt` 24 times per position. `GetClimateAt(pos, baseClimate, mode, days)` would re-use one condition and skip 23 region lookups.
- `FFVillager`'s chatter (`src/Entity/FFVillager.cs:245-251`) uses `NowValues` and tests `Rainfall > 0.15`. In `NowValues`, `Rainfall` has already been replaced with current precipitation (`cloudness - 0.5`), so this really does mean "raining now". Correct use.

---

## 3. Weather: precipitation and snow

Classes: `WeatherSystemBase`, `WeatherSystemServer` (VSEssentials).

### Precipitation

- `GetRainCloudness(conds, x, z, totalDays)`: if `OverridePrecipitation` is set (the `/weather` command), returns it plus 0.5. Otherwise `wgenRain = Clamp((conds.Rainfall - 0.6) * 2, -1, 1)` and the result is `getPrecipNoise(x, z, totalDays + RainCloudDaysOffset, wgenRain)`, a mix of two 3D simplex noises in x, z and time, floored at 0.
- `GetPrecipitation(x, y, z, totalDays)` takes a `WorldGenValues` climate and returns `Max(0, cloudness - 0.5)`. `GetPrecipitation(BlockPos, totalDays, conds)` does the same with a supplied condition.
- `GetPrecipitationState(pos)`: `Level = Max(0, precipitation - 0.5)` (yes, 0.5 is subtracted a second time here), and `Type` from `WeatherDataSlowAccess.GetPrecType(pos)`.
- `GetEnvironmentWetness(pos, days, hourResolution = 2)`: sums `1/84 * Rainfall` (from `ForSuppliedDateValues`) at 2-hour steps over the last `days`, clamped to 0..1.

There is no vanilla code that fills barrels or other containers from rain. No class reads precipitation to add liquid to an inventory (grep of all `GetPrecipitation` callers: butterflies, burning, temperature-sensitive block entities, soil nutrition, entity health, weather internals).

### Snow accumulation

`WeatherSimulationSnowAccum` (created in `WeatherSystemServer.StartServerSide`). Enabled by the `snowAccum` world config key (`GetBool("snowAccum", true)`, WorldConfig default `"true"`), which also sets `GlobalConstants.MeltingFreezingEnabled`. Every 3 seconds (`OnServerTick3s`) every loaded map chunk is queued; a dedicated `snowlayerScanner` thread computes per-chunk snow from region snapshots, and every 100 ms up to 10 queued chunk updates are applied (`OnServerTick100ms`). The per-column accumulator `mc.SnowAccum` is clamped to `[-1, count + 0.6]`. How individual snow layers are placed on specific block types (crops, farmland) was not traced here.

### Water freezing

`BlockWater.ShouldReceiveServerGameTicks`: only `water-still-7` style blocks freeze (`freezable = Flow == "still" && Height == 7`, plus attribute `freezable`, default true), only if sky-exposed (`GetRainMapHeightAt(pos) <= pos.Y`), only if `MeltingFreezingEnabled`, with a 0.6 chance per random tick, and only if some horizontal neighbour is lake ice or has `Replaceable < 6000` **and** `ForSuppliedDate_TemperatureOnly` temperature is at or below `freezingPoint` (attribute, default `-4f`). It then becomes `lakeice` in the fluid layer. `BlockLakeIce` melts back to water with chance `Clamp((T - 2) / 20, 0, 1)` per random tick.

### What this means for F&F

- The mod's field wells are `water-still-7` blocks at ground level with farmland (replaceable 900) around them, sky-exposed. They **will freeze** at -4 and below, and lake ice has no `liquidCode`, so the farmland water search stops seeing them (file 06). In practice crops are not growing in that weather anyway (growth starts pausing below 10 degrees, see file 06), and the ice melts above 2. But it means a cold snap in spring or autumn takes the irrigation away for a while, and a `LiquidCode == "water"` test on a well (`src/Village/VillageRegistry.Irrigation.cs:173`) answers "not wet" for a frozen one.

---

## 4. Day and night

There is no `IsNight` in the API. The tools vanilla uses:

- `Calendar.GetDayLightStrength(x, z)` (`GameCalendar`). Sun elevation from `GetCelestialAngles`, moon contribution, sunset texture lookup; returns roughly 0 at night to about 1 at noon. Vanilla thresholds: `BEBehaviorFirepitAmbient.IsNight => GetDayLightStrength(...) < 0.4`; butterflies rest below 0.6 and 0.8 (`AiTaskButterflyRest`); rifts check above 0.9.
- `Calendar.GetSunPosition(pos, TotalDays).Y >= 0` means the sun is above the horizon (`SystemTemporalStability.CanSpawnNearby`).
- Light at a block: `ServerWorldMap` lighting returns `Max(sunlight * GetDayLightStrength, blocklight)`.

The sun is not on a fixed clock. `SurvivalCoreSystem.GetSolarSphericalCoords` computes elevation from latitude (`OnGetLatitude(posZ) * PI/2`), an axial tilt `EarthAxialTilt = 0.40910518f` radians and `yearRel`. Sunrise and sunset therefore move with season and latitude, and near the poles there can be days with no night or no day.

### What this means for F&F

- `VillageSchedule` uses fixed hours (sleep 21 to 6). In a high-latitude summer villagers go to bed in daylight; in winter they work in the dark. If that matters, use `GetDayLightStrength(pos.X, pos.Z) < 0.4` (the firepit's own test) for "it is dark" and keep the fixed hours as a floor.

---

## 5. Temporal storms

Class: `SystemTemporalStability` (VSSurvivalMod). Runtime state: `TemporalStormRunTimeData` (`nowStormActive`, `stormDayNotify = 99`, `stormGlitchStrength`, `stormActiveTotalDays`, `nextStormTotalDays = 5.0`, `nextStormStrength`, `nextStormStrDouble`, `spawnPatternCode = "default"`, `rareSpawnCount`), saved under `"temporalStormData"`.

### World config keys

| Key | Read where | Default in code | Survival WorldConfig |
|---|---|---|---|
| `temporalStability` | `LoadNoise`: `GetBool("temporalStability", true)` | true | default `"true"`; exploration and homosapiens presets `"false"` |
| `temporalStorms` | `LoadNoise`: `GetString("temporalStorms")`; storms on unless `"off"` | if missing, `SaveGameLoaded` writes `"sometimes"` for surviveandbuild, `"often"` for wildernesssurvival | default `"sometimes"` |
| `tempstormDurationMul` | `onTempStormTick`: `GetDecimal("tempstormDurationMul", 1.0)` | 1 | options 2 to 0.25 |
| `tempStormFrequencyMul` | `prepareNextStorm`: `GetDecimal("tempStormFrequencyMul", 1.0)` | 1 | **not offered in the UI** |
| `temporalStormSleeping` | `BlockEntityBed.RestPlayer`, `ModSleeping.FastTick`: `GetString("temporalStormSleeping", "0")` | `"0"` (disallowed) if missing | attribute default `"1"`, but surviveandbuild, wildernesssurvival and homosapiens presets write `"0"` |

If `temporalStability` is false, `LoadNoise` returns before storms are set up, `stormsEnabled` stays false, and `GetTemporalStability` returns `2f` everywhere. No `temporalStability` means no storms.

### Frequency configs (`SystemTemporalStability.Start`)

`NatFloat.create(UNIFORM, avg, var)`; UNIFORM gives `avg + (rand - 0.5) * 2 * var`, so the range is avg plus or minus var.

| Setting | Days between storms | StrengthIncrease | StrengthIncreaseCap |
|---|---|---|---|
| veryrare | 25 to 35 | 0.025 | 0.25 |
| rare | 20 to 30 | 0.05 | 0.5 |
| sometimes | 10 to 20 | 0.1 | 1.0 |
| often | 5 to 10 | 0.15 | 1.5 |
| veryoften | 3 to 6 | 0.2 | 2.0 |

The UI label for veryrare says "Every 30-40 days", which the code does not do. The labels say strength rises "each time"; the code scales it with world age, not with storm count.

### Scheduling (`prepareNextStorm`)

```text
s = Min(cap, StrengthIncrease * TotalDays / Frequency.avg)
nextStormTotalDays = TotalDays + Frequency.nextFloat() / (1 + s/3) / tempStormFrequencyMul
strengthRoll = s + rand * rand * s * 5
nextStormStrength = (EnumTempStormStrength)(int)Min(2, strengthRoll)   // 0 Light, 1 Medium, 2 Heavy
nextStormStrDouble = Max(0, s)
```

Because `TotalDays` starts at `4 * DaysPerMonth + 1/3`, the first storm on a "sometimes" world with 9-day months already has `s = 0.1 * 36.33 / 15 = 0.24` (computed). `s` reaches the 1.0 cap at day 150 (computed).

### Running a storm (`onTempStormTick`, every 2000 ms, server)

- `daysLeft = nextStormTotalDays - TotalDays`.
- `0.03 < daysLeft < 0.35`: broadcast "approaching" once. `daysLeft <= 0.02`: broadcast "imminent" once.
- Duration: `(0.1 + nextStormStrDouble * 0.1) * tempstormDurationMul` days. On defaults that is 0.1 days (2.4 game hours) at `s = 0` up to 0.2 days (4.8 h) at cap 1, and 0.3 days at cap 2 (computed).
- If the start time has already passed by more than the duration (server was off), the storm is skipped and the next one scheduled.
- On start: `stormActiveTotalDays = TotalDays + duration`; `stormGlitchStrength` = `0.53 + rand/10` (Light), `0.67 + rand/10` (Medium), `0.9 + rand/10` (Heavy); `nowStormActive = true`; packet broadcast; every loaded storm mob gets `ignoreDaylightFlee`.
- `remaining < 0.02`: "waning" broadcast. `remaining < 0`: strength 0, `nowStormActive = false`, next storm scheduled, storm mobs lose `ignoreDaylightFlee` and each is despawned with chance 0.5.

### What it does to the world

- **Stability.** `GetTemporalStability(x, y, z)`: a 3D simplex noise (scale 1/80) gives a base value. At and above sea level it is mixed fully into `Clamp(1.6 + noise, 0.8, 1.5)`, so surface stability is between 0.8 and 1.5. Below sea level it drops with depth. Then `stability -= 1.5 * GetGlitchEffectExtraStrength()` (which is `stormGlitchStrength` during a storm, plus `modGlitchStrength`), clamped 0..1.5, and finally the public `OnGetTemporalStability` event may rewrite it.
- **Players only.** `EntityBehaviorTemporalStabilityAffected` is added to `entities/humanoid/player.json` only (`assets/survival/patches/playertemporalstability.json`), and `OnGameTick` casts to `EntityPlayer`. A player's own stability drifts toward the local value; below 0.13 it takes poison damage `0.15 - own` every 4 seconds. **Non-player entities, villagers included, are not affected by storms at all** unless a mod gives them that behaviour.
- **Mob spawns only around players.** `trySpawnMobs` loops `AllOnlinePlayers`, and `trySpawnForPlayer` spawns within plus or minus 15 blocks of each player (`range = 15`). Per group the target count is `Round((2 + stormStr * 8) * groupWeight)` (times a per-group multiplier). Spawned mobs get `temporalStability = Clamp(1 - 1.5 * StormStrength, 0, 1)` and a timed despawn at storm end plus up to `0.1 * StormStrength` days. Natural spawns near a low-stability player are upgraded to stronger variants (`Event_OnTrySpawnEntity`). A village with no player nearby sees no storm mobs.
- **Beds and sleep.** `BlockEntityBed.RestPlayer` runs every 200 ms while mounted and calls `MountedBy.TryUnmount()` whenever `temporalStormSleeping == 0` and `StormStrength > 0`. `ModSleeping.FastTick` wakes all players under the same condition. `StormStrength` is world-wide: it does not care where the bed is.

### How to know a storm is active

- `SystemTemporalStability.StormData.nowStormActive` (authoritative on the server; the client gets a copy by packet).
- `SystemTemporalStability.StormStrength` returns `stormGlitchStrength` while active, else 0.
- `StormData.stormActiveTotalDays` is the end time; `StormData.nextStormTotalDays` and `nextStormStrength` give warning in advance.
- `GetTemporalStability(pos)` for the local effect.
- There is **no C# event** for storm start or end. Poll it. The state only changes on the 2-second tick.

### What this means for F&F

- `VillageSchedule.IsStorming` (`src/Village/VillageSchedule.cs:54-61`) reads `StormData.nowStormActive` and then requires `GetTemporalStability(where) < 0.7`. At the surface the base is 0.8 to 1.5 and a storm subtracts 0.795 to 0.945 (Light), 1.005 to 1.155 (Medium), 1.35 to 1.5 (Heavy) (computed from 1.5 x glitch). So Medium and Heavy storms always send surface villagers indoors; a Light storm can leave a few of the most stable spots at about 0.705, just above the 0.7 threshold. In effect the stability test is almost the same as "storm active".
- `ShelterBelowStability = 0.7` is described in `src/Core/FFConfig.cs:275-280` as "the game's own figure". **No 0.7 stability threshold exists in the engine code.** The vanilla thresholds are 0.95 and 0.65 (effects start), 0.45 and 0.2 (music), 0.4, 0.25 (visuals) and 0.13 (damage), all in `EntityBehaviorTemporalStabilityAffected`. The comment should be corrected or the number justified.
- Villagers cannot be hurt by a storm and storm mobs only spawn next to players. Sheltering is flavour plus player-protection (mobs following a player into the village), not villager survival.
- **Do not mount a villager in a bed during any storm unless storm sleeping is allowed.** Test `World.Config.GetString("temporalStormSleeping", "0").ToInt() == 0 && stability.StormStrength > 0` before `TryMount` in `AiTaskVillagerSleep.TryGetIntoBed` (`src/Entity/AITask/AiTaskVillagerSleep.cs:139-169`). Use the same `"0"` default the engine uses.
- Villagers have no `tiredness` behaviour, so the bed's tiredness branch in `RestPlayer` never ejects them at dawn. Getting up is entirely the sleep task's job (`OnStop` calls `TryUnmount`, `:173`).

---

## Ledger cross-check

- **D2 (storm mount/unmount loop): confirmed, and broader than written.** `BlockEntityBed.DidMount` registers `RestPlayer` at 200 ms; `RestPlayer` unmounts when `temporalStormSleeping` is 0 and `StormStrength > 0`; `DidUnmount` teleports to the first free block beside the bed and clears the mount. `AiTaskVillagerSleep.OnTick` (`:87`, `:104-107`) clears `mounted` and re-mounts on the next tick because the villager is still within `BedArrivalBlocks` (1.8). Two things the ledger misses: (1) `StormStrength` is global, so the loop also happens at **night** when `PhaseFor` returns `Sleep` rather than `Shelter` (any spot where local stability stays at or above 0.7 during a Light storm, or simply any storm while it is sleeping time). (2) The engine's own default for a missing `temporalStormSleeping` key is `"0"`, and the three survival presets with storms write `"0"`, so on a stock survival world the loop is the normal case, not an edge case.
- **D1 (sleep slot held until dawn): engine side confirmed.** `TryMount` can fail silently for a bed with `AnyMounted()`; nothing in `BlockEntityBed` notifies the would-be sleeper. Additional engine fact: `BlockEntityBed.DidMount` makes a second entity unmount immediately if the bed is already taken (`if (MountedBy != null && MountedBy != entityAgent) entityAgent.TryUnmount()`), which also feeds the loop shape in D7.
- **C-D3 (unwatched days): the bug is real but its trigger is narrower than "a village unloaded for a season".** With `PassTimeWhenEmpty` off (the default server config) the calendar stops when no client is playing (`ServerSystemCalendar.updateGameWorldCalendarRunningState`), and `OnDayCheck` ticks every village every 5 seconds regardless of load state. A one-tick catch-up of many days therefore needs a calendar jump (`/time`, `ForceDay`, a save played without the mod). The `DaysAtCurrentTier++` fix is still right; the scenario in the ledger just is not how it usually arises.

## Engine facts not yet in CLAUDE.md or the ledger

- Default `daysPerMonth` is 12 in code but 9 in every survival preset. Read `Calendar.DaysPerMonth`, never assume.
- A new world starts at `TotalDays = 4 * DaysPerMonth + 1/3`, in spring.
- One game day is 48 real minutes on defaults; sleeping players can run the calendar about 284 times faster.
- Seasonal swing is `|latitude| * 32.5` degrees either way; no seasons at the equator.
- Daily temperature minimum is at hour 4, maximum at hour 16, amplitude `(18 - 13 * worldgenRainfall) / 2`.
- `ForSuppliedDate_TemperatureOnly` is also the mode water freezing and lake-ice melting use.
- Temporal storms: no event; poll `StormData`. Villagers are immune; mobs spawn only near players; storm strength scales with world age.
- `tempStormFrequencyMul` exists in code but not in the UI.
- Day length in light terms varies with latitude and season; fixed-hour schedules drift from real daylight.

## CLAUDE.md "Engine notes" check

Nothing in CLAUDE.md's "Engine notes worth keeping" list touches this file's systems. The climate trap in the "Two engine traps" paragraph (`ForSuppliedDate_TemperatureOnly` returning 4 degrees and skipping the seasonal handler) is **correct as written**.

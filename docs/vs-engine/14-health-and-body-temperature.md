# Health, wounds and body temperature

Read from the 1.22.7 assemblies: `EntityBehaviorHealth` (VSEssentials) and
`EntityBehaviorBodyTemperature`, `IHeatSource` (VSSurvivalMod). Clothing warmth from
`assets/survival/itemtypes/wearable/seraph/*.json`.

## Health

- **Non-players heal on their own, and fast.** `ApplyRegenAndHunger` runs on the server every
  `HealthUpdateCooldownSec` and adds `0.000333333 * regenSpeed` health per game second, where
  `regenSpeed` is the entity's watched attribute (default 1) and game seconds are real seconds
  times `SpeedOfTime * CalendarSpeedMul`. A player's regen is scaled by satiety; nothing else's is.
  At the default calendar that is about 1.2 health an hour, so a 20 health villager is whole
  again within a day. **What it means for the mod:** a wound that matters for days cannot be
  health. E14 keeps its own wound state (`FFVillager.Wounds.cs`).
- **`onDamaged` is the place to change a blow.** `OnEntityReceiveDamage` first lets damage
  over time take it (`TurnIntoDoTEffect`), then runs every `onDamaged` delegate in turn on the
  amount, then subtracts, and calls `entity.Die` at zero or below. A delegate that returns less
  than the current health keeps the entity alive; it is a public event on the behaviour.
  Heal damage (`EnumDamageType.Heal`) passes through the same delegates.

## Body temperature

- **It does nothing for a non-player.** `updateBodyTemperature` returns on its first test
  unless the entity is a connected, playing `IServerPlayer`. The heat source scan still runs
  every 3 seconds, but the temperature never moves. **What it means for the mod:** E10
  reproduces the sum for villagers (`FFVillager.Warmth.cs`) rather than attaching the behaviour.
- **The sum**, per update, in degrees per hour:
  - felt = air temperature (`GetClimateAt`, now) + clothing warmth + sprint bonus − wetness
    penalty (`max(0, wetness − 0.1) × 15`).
  - off = felt − clamp(felt, `bodyTemperatureResistance`, 50); if that is 0, off =
    max(felt − resistance, 0). drift = clamp(off / 6, −6, 6).
  - change = heat sources + (in an enclosed room ? +1 : −max((wind − 0.15) × 2, 0) + drift).
  - asleep in an enclosed room: change = clamp(normal − current, −0.15, 0.15); asleep outside
    a room but not under open sky: +1.
  - on fire: at least +25.
  - Applied only if change < −0.5 or > 0; above 0.5 it counts double; the result is held
    between 31 and 45. Normal is 37 (`defaultBodyTemperature`).
- **Freezing** is more than 4 below normal. After 3 hours of it, with `harshWinters` on, the
  entity takes 0.2 frost damage every 10 seconds.
- **Enclosed room** is `RoomRegistry.GetRoomForPosition`: `ExitCount == 0` or fewer skylit
  than roofed cells.
- **Heat sources** are blocks with `IHeatSource` in the room (or within 3 blocks when not in
  one), each `GetHeatStrength(world, sourcePos, receiverPos) × min(1, 9 / (8 + d^p))`, d the
  squared distance from the receiver's eye (y + 0.9) to the source's nearer edge, p 0.875 in a
  room and 1.25 outside.
- **Clothing warmth** is the sum of `IWearable.GetWarmth` over wearables that are not armour
  (`IWearableStatsSupplier.IsArmorType`). Seraph clothing runs from 0 to about 4 a piece:
  braies and torn trousers 1, woollen trousers and leggings 3, arctic and fur trousers 4,
  most gloves 0.5, a hood 1, a fur hat 2.5.

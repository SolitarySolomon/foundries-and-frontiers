# Known gaps

Everything known to be missing, wrong or waiting on a decision **inside work that has
shipped**. Unbuilt build-order items (E2a walls, F1 fast-forward and the rest) live in
`docs/BUILD_ORDER.md` as `[ ]` items, not here.

**The rule (Corey, December 2026):** every version that ships adds its new gaps here in the
same commit, and a commit that closes one removes its entry and names its ID in the commit
message. A gap mentioned only in chat or only in a HANDOFF paragraph is a gap that gets lost.

Types: **bug** (it misbehaves), **missing piece** (part of a built feature not done),
**design decision** (works as written, Corey to confirm or change), **authored number** (a
figure typed rather than read from the game, to be checked in play), **release task**.
Marked *unverified*: carried from the docs, not confirmed in the code.

First compiled at 0.42.0 (2026-12-10) from HANDOFF's status sections and December 2026
ledger, BUILD_ORDER, TIER_BUDGET and the last 60 commits, each checked against `src/`. Line
numbers in Source refer to the docs at commit 84c1513. Dropped as already fixed: A13
explosions, snow in `Ground.IsStandable` (kept deliberately), the knife passing the face tool
test, the south-door tier 1 buildings, blank sides on one blueprint only, the rock weight and
table-rung pricing questions, E15's founding gaps, the E11 canopy and hillside earth, upgrades
in tight layouts, no job earning clay, and the bed `part` variant group (it is `part` in
`blocktypes/wood/bed.json`).

---

## Economy and food

- **EC-01 · Caravan food loses its meat and sealed flags** (v0.42.0), type: bug. Meat bought by caravan
  arrives as ordinary food, so it is never cured, and food sealed in crocks at the seller arrives
  unsealed and ages at the full rate. `VillageLedger.DepositFoodLike` builds new lots with only
  Fresh, Trans and Age; `LastTakenFood` averages lots and drops `Meat` and `Sealed`
  (`src/Village/VillageLedger.Food.cs` around lines 131 and 149; callers in
  `VillageRegistry.Caravans.cs` 254, 828, 879). The sealed half was found reading the code, not
  from the docs.
  Source: BUILD_ORDER.md 1027-1028; this session.

- **EC-02 · The player's stall has no salt route** (v0.42.0), type: missing piece. Halite or salt sold at
  the stall goes into the stone pool through `Ledger.Deposit` and never into `Village.Salt`;
  only `DepositCarried` calls `TryTakeAsSalt` (`VillageRegistry.Stall.cs:381`,
  `VillageRegistry.cs:2069`). Stall meat is flagged as meat correctly, since `Deposit` reads the
  item code.
  Source: BUILD_ORDER.md 1028-1029; this session.

- **EC-03 · Curing skips the game's 480 sealed hours** (v0.42.0), type: design decision. A batch is
  cured in the day's work instead of sitting sealed in a barrel for 20 days, which is faster than
  a player can do it. `VillageRegistry.Curing.cs` header, line 14.
  Source: BUILD_ORDER.md 1022; this session.

- **EC-04 · Curing and preserving numbers are authored** (v0.40.0, v0.42.0), type: authored number.
  `Preserving` config: CrockHolds 16, SealantPerCrock 1, CrocksPerDayPerPreserver 8, MaxCrocks
  120, SecPerCrock 20, CureBatch 16, SmokedFreshHours 2160, SmokedTransHours 240, WoodPerSmoked
  0.25, SaltCap 512, and at most half the preserver's day on meat (`src/Core/FFConfig.cs`
  878-927). Only SealedRate 0.25 is read from the game.
  Source: BUILD_ORDER.md 1011-1013, 1022-1026.

- **EC-05 · Winter planning thresholds are authored** (v0.41.0), type: authored number. LeanGrowth 0.25,
  LookaheadDays 27, MaxFarmerShare 0.4, MinLeanDays 5, MaxPlannedLeanDays 40, MaxFieldMul 2.5
  (`FFConfig.cs` 828-859, `VillageRegistry.Winter.cs`).
  Source: BUILD_ORDER.md 1015; HANDOFF.md 23; this session.

- **EC-06 · Old saves' food becomes one lot** (v0.40.0), type: missing piece. On loading a pre-0.40.0
  save the whole stock takes the shelf life of whatever was last put in, so a village whose last
  deposit was berries can lose most of its grain-backed stock in days. Watch the first load.
  Source: BUILD_ORDER.md 1014; HANDOFF.md 58.

- **EC-07 · Spoilage balance is unmeasured** (v0.40.0), type: authored number. Called the riskiest balance
  change in a while: villages may go hungry after a harvest because it rotted. `Preserving.Spoil`
  is the off switch.
  Source: HANDOFF.md 62-66.

- **EC-08 · Player sales count as the village's production** (v0.35.0), type: design decision. Selling
  food at the stall goes through `Ledger.Deposit`, so a player can push a village through the
  food line of a tier gate.
  Source: HANDOFF.md 169-171.

- **EC-09 · Meals in bowls and pots cannot be sold at the stall** (v0.35.0), type: missing piece. They
  are read as containers. Source: HANDOFF.md 172.

- **EC-10 · A dead village's purse and player tabs vanish with it** (v0.35.0), type: design decision.
  Logged, not refunded. Source: HANDOFF.md 173.

- **EC-11 · Stall prices are authored** (v0.35.0), type: authored number. Sell at x1.25, buy at x0.8,
  stop buying a pool at 4x what is wanted. Source: HANDOFF.md 158-160.

- **EC-12 · A log is priced as four planks blocks; the saw makes three** (v0.27.1), type: design decision.
  `resources.json` `"log-": 4` against 12 boards a log and 4 boards a block in the game's recipes.
  Every log in every blueprint is a third too dear, and it is the main reason Norse and Norman
  buildings are over budget. Left for Corey.
  Source: TIER_BUDGET.md 211-215; HANDOFF.md 474-476.

- **EC-13 · Barrel recipes, alloys and anvil smithing are not in recipe pricing** (v0.18.0), type:
  missing piece. Unverified: I did not read `ResourceTable.Recipes.cs` closely enough to confirm
  none was added since.
  Source: HANDOFF.md 935.

- **EC-14 · Coal and other ungraded ores are worth nothing** (v0.15.0), type: design decision. Coal,
  sulfur, quartz and the like are unclassified, so foragers leave them and the storehouse values
  them at 0. Fuel would need its own pool.
  Source: HANDOFF.md 1088-1091.

- **EC-15 · Clay pit and forager trickle numbers are authored** (v0.22.0, v0.32.0), type: authored
  number. ClayPitPerTurn 1, ClayPitMinShare 0.25, ClayPitEarthChance 0.1; ForagerTrickle 0.1 a
  pool a day, forager cap by tier (4, 4, 3, 2, 2, 1). Fire clay patches are usually too small to
  pass the quarter test, so fire clay is effectively never worked.
  Source: HANDOFF.md 772-778; BUILD_ORDER.md 1257-1261.

## Building and planner

- **BP-01 · A curing house counts as the preserver's workshop** (v0.42.0), type: design decision.
  `smokehouse` declares `"houses": "Preserver"` (`config/buildings.json:677`), so once it stands
  the planner never builds the preserving house, and crocks get made at the curing house.
  Probably intended. Needs Corey's yes.
  Source: BUILD_ORDER.md 1029-1030.

- **BP-02 · Storage and amenity are wanted once only** (v0.25.0), type: missing piece. The planner wants
  the first store and the first fire and nothing after, because nothing measures storage or
  warmth demand. Unverified whether 0.36.0 or 0.40.0 changed the storage half.
  Source: HANDOFF.md 621-622.

- **BP-03 · A missing bed in a finished house is never repaired** (v0.25.0), type: missing piece. A
  failed fitting or broken bed is set against the homeless count, but nothing puts it back.
  Source: HANDOFF.md 635-639.

- **BP-04 · Queued street columns can be built over** (v0.29.0), type: bug. A building sited across a
  street not yet paved leaves a gap in it. Facing also scans every paved column per candidate,
  which nobody has timed. `VillageRegistry.Streets.cs`.
  Source: BUILD_ORDER.md 710-712.

- **BP-05 · Joined houses never upgrade** (v0.29.0), type: design decision. An upgrade grows on every
  side, into the neighbour, so a house in a pair or terrace stays at its tier. Tier 2 terraces
  would need narrow-fronted blueprints.
  Source: BUILD_ORDER.md 719-720, 757-759.

- **BP-06 · Salvage needs the right tool** (v0.19.0), type: design decision. A builder with no axe takes
  an old building's logs down and credits nothing (`VillageRegistry.Upgrades.cs` DemolishSlice,
  comment at 588). Deliberate, but it makes upgrades dearer for a village short of axes.
  Source: HANDOFF.md 871.

- **BP-07 · Sand or gravel can pass the read-back and fall later; tall trees refuse sites** (v0.15.0),
  type: bug. Siting refuses any spot with a tree taller than the house, which may rule out much
  of a forest. Both want measuring in game. Unverified in code.
  Source: HANDOFF.md 1061-1063.

- **BP-08 · A village dying with its storehouse down for a rebuild leaves no crate** (v0.36.0), type:
  bug. Its ruin has no loot box. Source: HANDOFF.md 143-145.

- **BP-09 · A player's own bed or barrel inside a village claim becomes a village facility** (ledger,
  unsettled), type: design decision. The facility scan matches block-code fragments (`bed`,
  `barrel`, `firepit`, `quern`, `shelf`, which also matches `bookshelf`) anywhere in the claim and
  skips only land-claimed ground (`VillageRegistry.Facilities.cs:315`). Never decided either way.
  Source: HANDOFF.md 1993-1998.

## Villagers and AI

- **AI-01 · A wounded or absent-minded herbalist still staffs the infirmary** (v0.38.0), type: bug.
  `InfirmaryStaffed` asks only for a loaded, grown Healer, so a herbalist lying wounded counts,
  and the 0.8 death save applies (`VillageRegistry.Infirmary.cs:73`).
  Source: HANDOFF.md 95-96.

- **AI-02 · The infirmary is unheated** (v0.38.0), type: missing piece. It seals as a room, so warm-up
  should not pull patients out, but that is untested.
  Source: HANDOFF.md 94-95.

- **AI-03 · Armour has no walk speed penalty and the store is invisible** (v0.37.0), type: missing piece.
  `FFVillager.Armour.cs` reproduces the damage reduction only. Nothing reserves metal for a
  building the planner has not paid for; the one-a-day cap is the only brake.
  Source: HANDOFF.md 112-113; BUILD_ORDER.md 1209-1213.

- **AI-04 · Workers who pile at a distance never pass the tool rack** (v0.36.0), type: missing piece.
  A far worker drops loads for the courier and only gets a better tool through `fffetchtool`.
  Source: HANDOFF.md 143.

- **AI-05 · Wound, aptitude and infirmary figures are authored** (v0.29.0 to v0.38.0), type: authored
  number. Death save 60%/0.8, once in 3 days, 6 days to heal, x3 after tending, convalesce above
  0.4 down to 0.2; the aptitude matrix (0.5 default, 0.3 floor, 14 days to train).
  Source: HANDOFF.md 321, 375; BUILD_ORDER.md 799-800, 1234.

- **AI-06 · Hearths go out in the working day** (v0.32.0), type: design decision. The fire tender works
  nights, so pits burn through the night and die by day. Source: HANDOFF.md 253; BUILD_ORDER.md 1135-1138.

- **AI-07 · Street light spacing is on paper** (v0.30.0), type: authored number. 10 blocks apart, worked
  from the light rules, never checked with F3. Whether a carried torch burns out is unchecked.
  Source: HANDOFF.md 342; BUILD_ORDER.md 1064, 1109.

- **AI-08 · Doors left open mid-passage stay open** (v0.18.0), type: bug. A restart or chunk unload
  while a villager is in the doorway leaves the door open. Unverified in code.
  Source: HANDOFF.md 942-943.

- **AI-09 · The walk-goal fix belongs in the pathfinder** (v0.18.0), type: missing piece. Targets with
  something solid on top can still be unreachable. Unverified in code.
  Source: HANDOFF.md 938-939.

- **AI-10 · `StandableIn` answers the top of a bed in a bed column** (v0.18.0), type: bug. Unverified:
  no bed handling found in `src/Core/Ground.cs`, which suggests it is still open.
  Source: HANDOFF.md 946.

- **AI-11 · Lumberjack leftovers** (v0.15.0), type: bug. A woodlot whose last trees stand near its edge is
  given up (their canopies cross the boundary), so the edge ring is never felled; an axe breaking
  mid-fell leaves the stump and the cut logs ungathered; Gather's time filter can admit an old
  item when a chunk reloads. Unverified in code.
  Source: HANDOFF.md 1105-1108.

- **AI-12 · Tool bootstrap holes** (v0.15.0), type: bug. With `GiveTradeToolsOnSpawn` off the rack is
  never stocked (`VillageRegistry.cs:1961`), so only a working smith ever makes a tool. A stone
  worker holding the wrong tool forages but fetches a pickaxe only off duty, if at all. Partly
  unverified since 0.32.0's upgrades.
  Source: HANDOFF.md 1078-1082.

## Population and labour

- **PL-01 · Only loaded villagers count** (v0.23.0), type: missing piece. Jobs, births and the herbalist
  test count loaded members only. A leaver takes their carried goods and tool. A client with a
  different config draws a child at its own size.
  Source: HANDOFF.md 717-719.

- **PL-02 · Population numbers are judgement calls** (v0.23.0), type: authored number. Labour shares,
  HungerGraceDays 10, NewcomerFoodDays 5; FoodPerAdultPerDay 8.6 is derived but whether a tier 0
  village can feed itself on it is unmeasured.
  Source: HANDOFF.md 719-721.

- **PL-03 · An old config keeps its old labour rows** (v0.32.0), type: bug. New trades are added at load,
  but an existing row keeps its values, so an old Miner row stays at Min 0.
  Source: HANDOFF.md 252.

- **PL-04 · The founding kit gives no saplings or breeding pairs** (v0.23.0), type: missing piece. Seed
  only; nothing in `src/` hands out either.
  Source: BUILD_ORDER.md 803-804.

- **PL-05 · Pastures do not churn** (v0.29.0), type: missing piece. Only fields move out for houses.
  Source: BUILD_ORDER.md 814.

## Caravans and trade

- **CT-01 · Raft behaviour is read from the decompile, not seen** (v0.34.0), type: missing piece. Rafts
  are off by default (`Caravans.RaftsInSight`). If turned on: turn direction and both Harmony
  patches unverified, a give-up mid-water drops people in the water, a caravan raft's accessory
  slot is lost when packed.
  Source: HANDOFF.md 184, 221-227.

- **CT-02 · A watched caravan vanishes at the bank** (v0.34.1), type: design decision. Visible magic by
  design while rafts are off. Source: HANDOFF.md 191-192.

- **CT-03 · Roads and tunnels leftovers** (v0.33.0), type: bug. Tunnels are unlit, so things spawn in
  them; a player's torch on a cut face can float; a road sample refused between two others can
  leave cuttings that do not meet.
  Source: HANDOFF.md 235-237.

- **CT-04 · Caravan ghosts and a home that never gives up** (v0.33.0), type: bug. While the village save
  is unread (`villagesTrusted` false) a ghost can rejoin for that session; a caravan home out of
  sight retries every 5 s with no give-up if no spot near the centre is found.
  Source: HANDOFF.md 236-238.

- **CT-05 · Caravan guards do not guard on the road** (v0.33.0), type: missing piece. They only fight
  back when attacked. The stall's tab for work done is not built.
  Source: BUILD_ORDER.md 1278-1280.

- **CT-06 · Piles are a record, not in the world** (v0.36.0), type: design decision. Not in the ledger,
  not visible; DropBeyond 32 is authored.
  Source: HANDOFF.md 135-138.

- **CT-07 · Trade range is a first guess** (v0.33.0), type: authored number. TradeRangeBlocks 2300,
  "about three cells". Source: BUILD_ORDER.md 1359 (approx).

## World and worldgen

- **WG-01 · A ring round old ground never hosts a village** (v0.31.0), type: design decision. A region
  next to anything explored before the mod was added has no freshness stamp, so up to 512 blocks
  round old ground stay empty.
  Source: HANDOFF.md 294-295.

- **WG-02 · Temporal storm spawns are untouched** (v0.29.0), type: design decision. They bypass
  `OnTrySpawnEntity`, so storms still bring drifters into the streets. Wolves, bears and hyenas'
  light rules are not read.
  Source: HANDOFF.md 388; BUILD_ORDER.md 1062-1063, 1180-1182.

## Logging and release

- **RL-01 · `Logging.TestBuild` defaults on** (v0.40.1), type: release task. `FFConfig.cs:1308`. Must be
  turned off before release (H10); configs written during testing will keep `true`.
  Source: HANDOFF.md 37-38; BUILD_ORDER.md 1433-1434.

- **RL-02 · README Status section is stale** (ledger), type: release task. `README.md` 64-83 still says
  Phase D is not started.
  Source: HANDOFF.md 2414-2415.

- **RL-03 · Field Manual artifact Part 2 is wrong** (CLAUDE.md), type: release task. Still gives
  `/we ms` and `/we me`; fix or retire. Unverified: artifact not opened.
  Source: CLAUDE.md "Foundries & Frontiers Field Manual" paragraph.

- **RL-04 · HANDOFF has stale sections** (v0.42.0), type: release task. "State of play" (about line 1290)
  and "Corey's own outstanding jobs" (about 2404) still describe 0.14.0: one commit unpushed, no
  schematics. Both are long out of date.

## Blueprints

- **BL-01 · `make-tier2-specs.js` overwrites eight hand-fixed specs** (v0.32.0), type: bug. house-emberkin
  a-c, norse a-c, woodfolk b-c; rerunning the generator undoes the fixes. Still generates all
  nine houses (`tools/BlueprintForge/tier2/make-tier2-specs.js` 332-455).
  Source: HANDOFF.md 250-252.

- **BL-02 · Tier 1 over budget** (v0.27.2), type: design decision. All six Norman and Norse hovels and
  `commonsfirepit-norman` (224 against 80-150) are over their bands. The log price is the lever.
  Source: TIER_BUDGET.md 124-130; HANDOFF.md 452-453.

- **BL-03 · Roof and wall finish left knowingly** (v0.27.1, v0.27.2), type: design decision. Sod roofs
  are one flat sheet (eave piece untried); Norman hovel b has a small gap where slopes meet; no
  gable overhang on tier 2; no parapets on Emberkin roofed ranges; Norman hall walls low.
  Source: HANDOFF.md 448-451, 521-529.

- **BL-04 · `rooms.js` is looser than the engine** (v0.27.1), type: bug. It does not apply the
  exit-at-14 rule (Norse headman's hut and longhall span 13) and treats every door as airtight.
  Source: HANDOFF.md 530-533.

- **BL-05 · Schematic Bench changes awaiting Corey** (v0.15.0), type: design decision. Camplarder is a
  vanilla crate; roofs never oak; several heights and footprints differ from the Bench; the
  sunken fire cannot be built; the forge README's block changes.
  Source: HANDOFF.md 947, 1130-1138.

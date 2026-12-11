# Working on Foundries & Frontiers

Read this first. It is the working agreement, the conventions, and the state of play,
written down so a new session picks up where the last one left off rather than relearning
it from a conversation that is no longer there.

`docs/BUILD_ORDER.md` is the map and the reasoning. This file is how to work.

**`docs/HANDOFF.md` is where a new session starts.** It carries the orientation (repo,
GitHub, game paths, how to build, how it gets tested, the source map) and then the current
worklist: roughly eighty defects found by adversarial review in December 2026, ranked, with
file and line and the concrete failure for each. It also records work that was lost when a
session's environment was replaced before it was committed. Read it before changing
anything, and keep it updated as items are fixed.

**`docs/GAPS.md` is every known gap in shipped work**, numbered (EC-01, AI-04 and so on): bugs,
missing pieces, decisions waiting on Corey, authored numbers. **Any gap you would mention to
Corey goes in it, in the same commit that ships the version**, and a commit that closes one
removes the entry and names the ID. Do not leave a gap in a chat message or a HANDOFF paragraph
only; that is how they were lost before this file existed.

**`docs/vs-engine/` is the engine reference.** One file per game system (lifecycle, blocks,
entities and AI, chunks, climate, farming, animals, trees and mining, cooking, inventories,
schematics, threading), each read from the decompiled 1.22.7 assemblies and the asset JSON,
with sources cited and a note on what it means for this mod. Before writing code that leans
on an engine behaviour, read the file for that system; it is cheaper than decompiling and
it has already caught several engine notes below that were wrong or incomplete (listed in
its `README.md`). If the code disagrees with it, the code wins: fix the doc in the same
commit.

---

## What this is

A Vintage Story 1.22.7 mod (modid `foundriesfrontiers`, net10.0) adding autonomous NPC
villages that grow without the player doing anything, in the spirit of Millénaire. Repo
lives at `Vintage Story Foundries & Frontiers` on Corey's desktop. GitHub: SolitarySolomon.

## Division of labour

**Claude writes all the code. Corey tests it in game.** That is the whole arrangement, and
it shapes everything else: nothing can be verified by running it here, so verification has
to be by reading, by grepping the built artefact, and by adversarial review. A thing that
"should work" is a thing nobody has checked.

## How Corey wants to be talked to

- Written deliverables read like a person wrote them. **No em dashes.** Not AI-shaped.
- **Do not sugarcoat.** If an idea is bad, say it is bad and say why.
- Simplify when explaining something new.
- Credit third-party work in the README. Corey cares about this.

---

## The rules that took an argument to arrive at

These are not style preferences. Each one came out of shipping the wrong thing first.

**The ground belongs to the player.** A village may shape its own plot and nothing beyond
it. Inside a plot, abstraction is fine: a quarry face that produces stone without breaking
a new block every time is good design. Outside one, a village must not consume what a
player might want. The first mine dug real shafts and broke real ore blocks, which was
"honest" and also meant villages quietly stripping seams out of a shared world.

**Magic in a ledger is cheap. Magic that moves a villager is not.** A tool must be walked
to and picked up, a log must be carried home. What a swing produces can be abstract; how a
person gets from A to B cannot.

**Numbers come from the game, not from us.** Block prices derive from the storehouse
resource table, then the game's own grid recipes, then a short hand-written fallback, then
material. Yields come from the block's own `GetDrops`. Ore odds come from a real survey of
the ground under the plot. Whenever a figure could be read from the world instead of typed,
read it.

**Never quote a number you did not measure.** Illustrative estimates presented as output
is a mistake that has been made here once already and should not be made again.

**Tool gates are load-bearing.** Breaking a block through `IBlockAccessor` walks straight
past the mining tier the game puts on rock and ore. Any job that produces material must ask
`ToolIsGoodEnough` on the block it is taking the material from, and must wear the tool down
afterwards, or the whole tool economy is decoration.

---

## Bug classes this codebase keeps producing

Check for these before shipping anything. Every one has been shipped at least once.

1. **Reporting intent rather than outcome.** Returning true when nothing happened; counting
   a swing that produced nothing; `TryCarry` returns what is held, not what it took.
2. **A task ending without handing the slot to anything else.** The AI manager re-offers it
   next tick and the villager loops.
3. **Free-resource loops.** Doubled harvests, culling that duplicates loot, a face that
   produces without breaking or wearing anything.
4. **Silent no-ops from unchecked assumptions.** An asset that never resolves, a config
   array indexed out of range, `Math.Clamp(0, 0, -1)` throwing.
5. **"Nothing left I can do" mistaken for "the job is finished."** An empty scan result is
   not proof of completion.
6. **A job that never moves never pays for its work.** The base charges working time on
   arrival and a short pause between blocks. A job that stays in one place must override
   `PauseAfter`.
7. **An AI task is dead if nothing can carry the trade it asks for.** A villager's trade
   comes from the end of its entity code. A trade missing from `villager.json`'s variant
   group cannot be spawned, and the task refuses on its first line forever, silently.
8. **Reading the wrong layer.** `GetTerrainMapheightAt` is a **worldgen** height map: the
   engine's own docs say it is "not updated after placing/removing blocks". Any job that
   moves the ground must find its own targets. `GroundAt` now treats it as a starting hint
   and walks down from it to the first real ground block, which gives the identical answer
   on untouched ground and the correct one where a digger has cut.
   **It answers with the ground block's own Y, not the space above it**, and the engine's
   two accessors differ by exactly that one: `GetTerrainMapheightAt` returns
   `WorldGenTerrainHeightMap[i]` raw and `GetTerrainGenSurfacePosY` returns the same plus
   one. Getting that backwards moves every plot and every building up a block and nothing
   reports it. Both decompiled; do not reason about this one from the method names.
10. **Trusting `EnumBlockMaterial` to mean the obvious thing.** `Wood` is chests, crates,
   barrels, doors, ladders, beds, fences, signs, toolracks and the village's own storehouse,
   as well as trunks. `Plant` is crops as well as weeds. Any code that destroys blocks by
   material will eventually destroy something a player built, so match on the block code
   and refuse anything carrying a block entity.
9. **Off-by-one on negative coordinates.** Use `>> 5` and `& 31` for chunk coords.

---

## How to verify

1. Build with `bash build.sh`. Zero warnings is the standard.
2. **Grep the built zip**, never the source, for every new symbol and every wiring change.
   Unpack `dist/foundriesfrontiers_<version>.zip` and check the DLL strings and the JSON.
3. **Run an adversarial review before shipping anything non-trivial.** Spawn a subagent
   with the changed files, the base classes they touch, and the bug-class list above. Every
   review pass so far has found real defects, several of them critical.
4. Decompile rather than guess at engine behaviour:
   `DOTNET_ROOT=/home/claude/.dotnet ilspycmd -t <Type> refs/<Assembly>.dll`
   Game assets are readable on Corey's machine under `Vintagestory/assets/survival`.

## Shipping a version

1. Bump `modinfo.json`.
2. `bash build.sh`, unpack and grep the zip.
3. `SendUserFile` the zip, move the previous one to `VintagestoryData/ModsOld/`, commit the
   new one into `VintagestoryData/Mods/`.
4. `SendUserFile` the changed sources, commit them into the repo folder.
5. Commit with `bash ~/ffgit.sh commit -F -` (see below). Write what changed and, more
   importantly, what was wrong.
6. Update `docs/BUILD_ORDER.md` and the field manual artifact.
7. Add the version's new gaps to `docs/GAPS.md` and remove the ones it closed.

**`~/ffgit.sh` exists for a reason.** The repo folder is mounted in a way that forbids
`unlink()`, so git can create lock files but never remove them. The wrapper sweeps stale
locks before and after each command. Use it for every git call; plain `git` will wedge.

---

## Engine notes worth keeping

- `AiTaskManager.StartNewTasks` iterates tasks in **JSON list order** and re-reads the slot
  each iteration, so a task listed later can preempt one started earlier on the same tick.
  Priority alone does not settle ordering problems.
- Tree felling lives on **`ItemAxe.OnBlockBrokenWith`**, not on the block. It works with a
  non-player entity. Chopping the bottom log fells the tree; do not reimplement it.
- `BlockSchematic.BlockIds` are keys into that schematic's own `BlockCodes`, **not** world
  block ids. `TransformWhilePacked` repacks to its own corner, so do not re-normalise
  offsets afterwards: the fittings come off the untouched schematic and will not follow.
- `BlockEntityFarmland.OnCreatedFromSoil` is essential. Without it new farmland has zero
  fertility and grows at a tenth speed while looking like the best soil in the game.
- `Assets.GetMany(path, domain, loadAsset: false)` leaves assets unhydrated and `ToText()`
  returns empty.
- **`GetMany` prefix-matches with no path boundary, and it recurses.** `AssetLocation.BeginsWith`
  is an ordinal `StartsWith`, so `GetMany("config/cultures", ...)` also returns
  `config/cultures.json` and `config/cultures-anything`. **Always pass the trailing slash.**
  It walks subfolders and filters only `thumbs.db`, `*.psd` and dotfiles, so `.txt` files come
  back too and the caller must check the extension itself. `asset.Name` is the bare file name,
  and asset paths are lowercased at construction.
- **Newtonsoft keeps a field initialiser for a missing key but not for an explicit `null`.**
  A config file writing `"lines": null` leaves the field null where a file omitting `lines`
  leaves it empty. Normalise at load, or every consumer needs a null check.
- `CultureSystem.Get` falls back to the default culture rather than returning null, so it can
  never be used to test whether a code exists. That is what `Has` is for, and using `Get`
  made the building manifest's culture-typo check unreachable for a whole version.
- `BreakBlock(pos, null, 0f)` suppresses drops and already triggers the neighbour update.
- WorldEdit export, checked against the 1.22.7 assembly rather than remembered:
  `/we on`, `/we start` in the low corner, `/we end` in the high corner,
  `/we export <name>`. The marks are taken at the **caller's position**, not the block
  they are looking at. `Save` appends `.json` if the name lacks it, and the file lands in
  `GetOrCreateDataPath("WorldEdit")`, so `VintagestoryData/WorldEdit/<name>.json`.
  **`ms`, `me` and `mex` are not commands on a normal world.** They are registered only
  when `legacywecommands` is set in the world config, which is why every earlier
  instruction using them was wrong. `/we export` writes to the server file system and
  `/we export-client` to the client's.

---

## State of play

Version **0.42.0**: the curing house (`VillageRegistry.Curing.cs`, schematic `smokehouse`: raw meat salt-cured by the game's recipe with salt from halite, or smoked; food lots carry a `Meat` flag). Before it, 0.41.0: winter planning (`VillageRegistry.Winter.cs`: fields and farmers sized for a year with a winter in it, from the game's own growth roll; laying in before a lean spell). Before it, 0.40.1: test-build logging (`Logging.TestBuild`: ERROR, LOOP and AUDIT lines, `VillageRegistry.Audit.cs`; **read those lines first in any log Corey sends**). Before it, 0.40.0: food that spoils and the preserver (`VillageLedger.Food.cs` keeps the food pool as lots aged at the game's perish rates; `VillageRegistry.Preserving.cs`, task `ffpreserver`). **Anything that moves food between ledgers should carry its age** (`LastTakenFood`, `DepositFoodLike`), or it arrives fresh. Before it, 0.39.0: the clothier and the leatherworker (`VillageRegistry.Clothes.cs`, task `fftailor`; the Tanner trade shows as leatherworker; labour rows can carry `fromAdults`, a floor of one). Before it, 0.38.0: the infirmary and the herbalist (`VillageRegistry.Infirmary.cs`, task `ffconvalesce`; the Healer trade shows as herbalist through `FFVillager.TradeLabel`, the enum is the save format). Before it, 0.37.0: guard armour from the smith (`VillageRegistry.Armour.cs`; the game applies armour to players only, so `FFVillager.Armour.cs` reproduces it on the health behaviour's onDamaged). Before it, 0.36.0: the storehouse moves into a finished storage building (`VillageRegistry.Market.cs`) and the courier trade (`VillageRegistry.Courier.cs`; piles are outside the ledger until fetched). Before it, 0.35.0: the player's trader stall (`VillageRegistry.Stall.cs`, the mod's first network channel and GUI screen of its own); the storehouse is closed to players. Before it, 0.34.1: caravans cross water out of the world by default; rafts in sight are behind `Caravans.RaftsInSight` (off). 0.34.0: caravans cross water by raft (`VillageRegistry.Crossing.cs`), with the mod's first **Harmony patches** (`CaravanRaftSeatPatch`, applied once per process in `FoundriesFrontiersMod.Start`; keep any new patch narrow and tagged, and unpatch by id). The player's trader stall is next. Before it, 0.33.0: caravans between villages and worn roads (E19, `VillageRegistry.Caravans.cs`, `VillageRegistry.Roads.cs`). **Caravan members leave the world when nobody is near and come back with new entity ids**: anything new that stores a villager's entity id in saved data must be added to `ReplaceMemberId`. Before it, 0.32.0: the smith makes tools at a smithy's anvil, tier gates take required workshops, the fire tender works nights, the foragers' trickle. Before it, 0.31.0: the four founding gaps closed (never call `UnloadChunkColumn`: it disposes chunks unsaved), E4's soil bed, E5's ore floor, E6's smith gate on metal tools, E9's hearths. See the top of `docs/HANDOFF.md`. Before it, 0.30.0: formations (`config/formations/`, `VillageRegistry.Formations.cs`), E14 wounds and the healer, E10 warmth (the engine's body temperature sum reproduced for villagers, `FFVillager.Warmth.cs`), E15 villages that found themselves, only on ground generated after the mod was added (`VillageRegistry.Worldgen.cs`), E9 street lights and the fire tender, E4 kept saplings and the forester, E12 guards that watch for anything the game spawns as hostile. See the top of `docs/HANDOFF.md`. **A trade table in an old config gets new default rows at load**: a new trade added to `FFConfig` reaches existing worlds without anyone editing their file. Before it, 0.29.0: the rest of Phase D and E11, E13, E16 (see the top of `docs/HANDOFF.md`): aptitude (`config/aptitude.json`), streets as routes paved by builders (`VillageRegistry.Streets.cs`, task `ffpaver`; the pathfinder does not prefer them, and no cell grid), houses facing streets, party-wall joins on `blankSides`, field churn, no hostile spawns on settled ground, deaths recorded, claims that grow. Before it, 0.28.0: the mod's own log file (`Logs/foundriesfrontiers.log`, `src/Core/FFLog.cs`) and D2's day log (`/ff village log`). **Ask Corey for that file first when something is wrong in game.** New log lines for a village's decisions go through `FFLog.Village`, which also feeds the day log; anything else through `FFLog.Info`/`Verbose` with a category. Before it, 0.27.3: more noise in the weathering, a second cob patch (dry packed dirt) and a dark rammed band, from Corey looking at 0.27.2. Before it, 0.27.2: roofs and walls with some texture. Pitched tier 2 roofs run a row past each gable end (a barge), and cob and rammed earth walls are weathered with packed dirt patches and lift bands by `tools/BlueprintForge/weather.js`, seeded per building so a rerun changes nothing. Before it, 0.27.1: a blueprint pass. Ridges sat a layer too low on four buildings, and only three of 36 houses sealed as a room (windows and smoke holes let the engine's room flood out); fixed, tier 2 dressed with wall plates, eaves and framed gables, and every building given a one-at-a-time hard review from textured renders (`tools/BlueprintForge/viewer/serve-local.js`), which found broken stairs, fires in doorways and a backwards door. `tools/BlueprintForge/rooms.js` checks both. Before it, 0.27.0: tier 2, the timber tier: two-bed houses, halls, a store shed and a village hearth, 18 schematics drawn by `tools/BlueprintForge/tier2/make-tier2-specs.js`. Before it, 0.26.0: villages climb the tiers on their own and drop back slowly; `/ff village gate` shows the gate (`src/Village/VillageRegistry.Tiers.cs`). Before it, 0.25.0: the build planner. A village builds for what it is short of (beds, then room to grow, a store, a fire, a station for a trade it has) and nothing without a reason; `/ff village plan` shows the reasons (`src/Village/VillageRegistry.Planner.cs`). Before it, 0.24.0: districts. Houses gather by the first house, fields and pastures by the first field, workshops by the first workshop, with a farmstead or two out among the fields (`src/Village/VillageRegistry.Districts.cs`). Before it, 0.23.0: villages grow on their own. Villagers eat, go hungry and leave; newcomers walk in or are born and grow up over a week; a labour allocator fills the trades a village is short of, one job change a day (`src/Village/VillageRegistry.Population.cs`). Before it, 0.22.0: the clay pit, a 3x3 soil pit and a village-only clay workings block, so no deposit is ever dug. Before it, 0.20.0: upgrades that fit the grid, grass cutting, earth pits and a superflat
starting stock. Before it, 0.19.0: land claims respected by every village activity, buildings that level up
with the village, blueprints and stone prices sized to each tier (`docs/TIER_BUDGET.md`), and
the crop-death cascade fixed. Before it, 0.18.0: everything left open at 0.17.0 fixed, plot caps (need plus one, on a grid),
villagers opening doors, and the blueprint block catalogue in `tools/BlueprintForge`. Before it,
0.17.0 was three passes over 0.16.0 (which fixed section B), merged: performance,
mod compatibility and a defect hunt. The top of `docs/HANDOFF.md` lists what each did, what
was found and left for a decision, and the in-game checks in order. **None of 0.16.0 to
0.20.0 has been run in game.** Two things from it to keep in mind when writing code:

- **Lists of block and entity codes belong in `config/compat.json`** (read through
  `src/Core/CompatLists.cs`), not in the code, so other mods can extend them with a patch.
  A vanilla block is judged by its code; a modded block by what `compat.json` or the rock
  strata say about it. Never trust `BlockMaterial` alone: a block that declares none is Stone.
- **Hot paths are timed** (`DevStats`, `/ff debug perf`). A public method that runs often
  is a timed wrapper around an `...Untimed` body; edit the body. Per-block-id answers are
  cached in `BlockIdCache`, so a predicate cached there must depend on the block type only,
  never on position or block entity state.

Before that, 0.15.0 was the December 2026 bug sweep, fixed. Eight parallel sessions each
took one area of the ledger in `docs/HANDOFF.md` (economy, village lifecycle, plot siting,
build pipeline, villager AI and pathfinding, farm design), and each ran its own adversarial
review, then they were merged into one tree. Section B's B3 to B10 landed just before that.
What is still open is listed at the top of `docs/HANDOFF.md`. **None of 0.15.0 has been run
in game.** 0.15.0 also brings the first schematics: 26 tier 0 and tier 1 buildings generated
by `tools/BlueprintForge` from the Schematic Bench specs, so the build pipeline can finally
be tested end to end. Claude can now author blueprints, and Corey no longer has to build each
one by hand. `docs/vs-engine/` is a decompile-backed reference to how the engine works.

Phases A and B are done. Phase C's machinery is done, and 0.12.1 is
the audit that went looking for the parts of it that only looked done. Five defects, listed
in `docs/BUILD_ORDER.md` under *Bug hunt, 0.12.1*. The one worth remembering: **building
only ever added blocks and never removed any**, so a house sited on a meadow was built
through the grass and a house with a sapling in it was built around the tree.

0.13.2 is the first build that fixes the reasons a village looked broken in play rather
than on paper: `personalities.json` had never parsed at all because of a `"// note"` key,
six item codes in `resources.json` resolved to nothing, and the work scan read the worldgen
height map raw, which put farmers at y=2. Two of the fixes were themselves wrong and were
caught by review before shipping, which is the argument for the review rule in one line.

**`src/Core/Ground.cs` is now the only place that answers "where is the ground".** Anything
that needs a y in a column goes through it. `InColumn` walks from a hint, climbing only
through *terrain* so it does not follow a tree trunk to the canopy, and `StandableIn` then
finds somewhere with room for a person, which inside a building is the room and not the
floorboard. Do not add a fourth way of doing this.

0.14.0 is the farm and materials pass: the oak/granite remap, a real seed store, one crop
per field, dead crops, and wells. Three review rounds found twenty-two defects in it, six
of them in the fixes for the earlier ones, which is the argument for the review rule.

**Blueprint materials are a contract with whoever builds the schematics.** Every one is
hand-built in **oak and granite**, and `src/Build/MaterialRemap.cs` swaps those for the
village's own wood and rock at placement through the engine's `CodeWithVariant`. Vanilla
does the same for stone: `rocktypeRemapGroups` in `assets/survival/worldgen/structures.json`
is a plain `"cobblestone-granite": "cobblestone-{rock}"` table. Never hardcode a species
into a blueprint and never mix two in one file.

**Farm numbers, all read from the game rather than typed:** farmland moisture comes from
fresh water within Chebyshev 4 **on the farmland's own Y**, as `clamp(1 - dist/4, 0, 1)`,
so four blocks out is exactly zero; below 0.1 a crop stops advancing but does **not** die.
What kills a crop is 48 accumulated hours outside its own `ColdDamageBelow` /
`HeatDamageAbove`, after which the tile becomes a `deadcrop` block holding the crop it was.
Tier 0 farmland starts all three nutrients at 5, which is why an absolute "below 20 means
exhausted" test marks every fresh field as starving.

**Two engine traps found the hard way in this pass, both worth keeping:**
`BlockEntityDeadCrop.GetDrops` appends a seed cloned off the crop's drop table **unscaled
by the drop multiplier**, so the usual take-the-drops-then-break-at-zero trick mints seed
out of nothing; dead crops are cleared with `SetBlock`. And `GetClimateAt` with
`ForSuppliedDate_TemperatureOnly` does **not** return null for an unloaded map region the
way every other mode does: it substitutes a hardcoded 4 degrees and skips the seasonal
handler, so a whole year of samples comes back as exactly 4.0 and reads like a measurement.
Ask `WorldGenValues` first; null from that is the engine saying it cannot see the ground.

**A flag that says a job is done is set after the job, never before.** Two were written the
other way round in this pass alone, and both produced the same shape of bug: a village
permanently marked as having a seed kit it never got, and a field marked watered with no
water in it.

**Schematics are generated now.** `tools/BlueprintForge` turns a readable spec in
`tools/BlueprintForge/specs/` into a schematic in `assets/foundriesfrontiers/worldgen/schematics/`
and checks it, and its `manifest-entries.json` is what went into `config/buildings.json`. The
tier 0 ruin camp and the tier 1 list from the Schematic Bench are all there. Several specs
differ from the Bench where the Bench could not be built as written, and those are listed in
`tools/BlueprintForge` for Corey to confirm. A hand-built export with `/we export` still works
and still lands in `VintagestoryData/WorldEdit/`.

**C5 terracing is genuinely not built**, and it is not a schematic problem. The digger cuts
Terrace *plots*, which is Phase B work and a different thing from cutting the footprint of
a queued building before it goes up.

**0.13.0 made cultures data.** One file per culture in `config/cultures/`, loaded by folder
so another mod can add one by shipping a file into that path with no patch and no fork.
`_TEMPLATE.json` and `_README.txt` document the format and are skipped by name. Four ship:
norman, norse, woodfolk, emberkin. A culture can now refuse plot kinds (`refusesPlots`) and
cap its own tier (`maxTier`), both enforced: the refusal at siting **and** at claiming, since
guarding only siting left a quarry made by the dev command free to be worked; the cap inside
`SetTier`, which now reports the tier it actually reached because printing the requested one
told a capped village it had moved to five. **Woodfolk** refuse quarry, clay pit and mine head
and stop at tier 3. **Emberkin** carry no traits yet, because their rule is water as a resource
and there is no water pool. Every villager still uses the seraph, so a culture is told apart by
clothes, names, voice and architecture rather than by its face.

**0.12.2 made variants worth drawing.** Ranking carries a per village preference seeded by
village id and plan code, so two villages of one culture favour different variants and
arrive at a different mix. It is worth less than the ten points a tier carries, so it never
talks a village into a worse building, and small against the point each copy already built
takes off, so a village leans on its favourite for the first few and then spreads. C1 is now
thirty schematics: three variants of each housing tier per culture, one of everything else.
Three variants of a well would be three times the work for something nobody sees twice.

**Corey's outstanding jobs, not Claude's:**

- `git push`. There are unpushed commits.
- **Test 0.15.0 in game.** Start with `/we import` on each generated schematic, then
  `shelter-norse` end to end: `/ff buildings`, then `/ff village build shelter-norse`. After
  that, run the test list in the Schematic Bench, plus the per-area checks at the top of
  `docs/HANDOFF.md`.

**Next real work:** Phase D, the brain. Needs model, daily decision tick, the street grid
and site selection, the build planner, the labour allocator, population growth. `FacingFrom`
in `VillageRegistry.Building.cs` becomes "face the street" instead of "face the square" once
D3 lays streets. Roads are a route finder, not schematics.

**The Schematic Bench** is the live published artifact and the one to work from: the
schematic build requirements with facing, the verified WorldEdit export steps, the per-need
minimums, the manifest shape, and all 61 outstanding in-game checks with their commands.
Find it with the Artifact tool's `list` action; it is titled "Schematic Bench".

**"Foundries & Frontiers Field Manual" is the older artifact and its Part 2 is wrong.** It
still gives `/we ms` and `/we me`, and still says schematics are placed unrotated. Do not
send Corey to it and do not copy from it. Either fix it or retire it.

**A house must seal as a room, and `node tools/BlueprintForge/rooms.js tools/BlueprintForge/specs`
checks it.** The engine finds a room by flooding from a position through every face that is not
SideSolid (`RoomRegistry.FindRoomForPosition`); once the flood spans 14 blocks it counts an
exit and the place is no room. One window hole, smoke hole or open doorway onto a court is
enough. There is no glass before tier 3, so a window is a shutter. Roof slopes are solid only
on their bottom and their high side, and a ridge only on its bottom, which is why a gable
roof seals. **A ridge goes one layer above the last pair of slopes**: the game's ridge is a low
cap that sits on them, and drawn beside them it leaves a notch at the peak.

**Blueprint blocks are checked against the game's real shapes.** `tools/BlueprintForge`'s
block catalogue is read from the assets, and its checker refuses a wall, floor or roof course
of anything that is not a full solid cube. Peat brick, for one, places as a small brick and
built a shelter of floating slabs. Look a block up in the catalogue before putting it in a spec.

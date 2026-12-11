# Foundries & Frontiers: handoff

Everything a new session needs to take over. Where the code is, how to build it, what the
rules are, what state it is in, and the full list of what is currently wrong with it.

`CLAUDE.md` in the repo root is the working agreement and the conventions, and it is read
automatically. `docs/BUILD_ORDER.md` is the plan and the reasoning. This file is the
orientation and the worklist. If the three ever disagree, `CLAUDE.md` wins on how to work
and this file wins on what is broken.

---

**Open gaps are listed in `docs/GAPS.md`**, one numbered entry each, kept current with every
version. The status sections below are the history; GAPS.md is what is still open.

## Status at 0.42.0 (newest; read this first)

The curing house (E8; BUILD_ORDER E8 has the detail). Two review rounds; the first found meat
cured whether or not it would rot (burning winter wood), halite turned to salt in villages
that could not use it, curing done at any barrel, and an old save's pool flagged as meat; the
second found raw meat curable for only an hour after landing at a hot storehouse's rate. All
fixed. **What to watch in a log:** `salt-cured` and `smoked` lines (Work), `into salt`
(Ledger, verbose), and the `Curing` line of `/ff village info`. The schematic is `smokehouse`;
`/we import` it once to look.

## Status at 0.41.0

Winter planning (E8 finished but for the smokehouse): `VillageRegistry.Winter.cs`, config
`Winter`. See BUILD_ORDER E8. Two review rounds; the second found the field cap dropping
when farmers went out of range (fields retired over winter), the outlook lost on restart
(now `Village.MeanGrowthSeen`), an autumn cold snap read as the whole winter, and the
raised farmer share starving the rows below it. All fixed. **What to watch in a log:**
`winter outlook` (Plan, verbose, daily), `is laying in for the winter`, `the lean season has
come ... SHORT by`, and field caps in `/ff village plots` reading `x1.6 for the lean season`
or similar. **Existing villages** will want more fields and farmers on load; extra fields
come one per farmer, so it is gradual.

## Status at 0.40.1

The test build's logging, for finding bugs by playing (Corey, December 2026). Reviewed once.
`Logging.TestBuild` (on by default; **turn the default off before release, H10**) raises
Work, Ledger, Labour, Plan, Build, Trade and People to Verbose. Three new kinds of line in
`Logs/foundriesfrontiers.log`, all always written:
- `ERROR in <task>`: an exception in a villager's AI task (FFTaskBase), with who, where,
  what it was doing and the stack; the task rests 60 s. The same error across villagers is
  written in full once, then as a count every five minutes.
- `LOOP:`: one task ending itself in under 2 s, 12 times in 10 minutes (walking and
  reacting are exempt). Once per villager and task per half hour.
- `AUDIT`: the village self-check (`VillageRegistry.Audit.cs`), once a game hour per loaded
  village, each problem written when it appears and when it clears: a pool negative or
  NaN, food lots not adding up or over the crocks, undecodable clothes or armour store
  entries, dead or misfiled members, a missing storehouse, a tier over the culture's cap,
  hungry with a day's food in the store, a build in progress unmoved for two days, a
  smith/herbalist/clothier/leatherworker/preserver with no station for three days. The
  heartbeat line counts a village's open problems.

**How Corey reports a bug now:** play; when something looks wrong type `/ff mark <what you
saw>`; send `foundriesfrontiers.log` (and `.prev.log` for the session before). Start by
reading every `ERROR`, `LOOP`, `AUDIT` and `MARK` line.

## Status at 0.40.0

Food that spoils and the preserver (E8), reviewed twice. **Not run in game.** See E8 in
BUILD_ORDER. New schematic `preservinghouse` (barrels); task `ffpreserver`; `Preserving`
config block; facilities.json can now mark a fragment `"none"` to cancel a shorter one
(barrelcactus). `/ff village` shows a Food line: sealed, crocks, rotted yesterday, at risk,
and the rate. **This is the riskiest change in a while for balance**: watch for villages
that go hungry after a harvest because the harvest rotted. If it is too harsh, set
`Preserving.Spoil` false and tell Claude what you saw.

In game: the Food line's rate in summer near 1, in winter near 0.1-0.2; a storehouse in a
shaded stone building lower than one in the open; rotted yesterday above zero only when the
village has more short-lived food than it eats in time.

## Status at 0.39.0

The clothier and the leatherworker (E7a), reviewed twice. **Not run in game.** See E7a in
BUILD_ORDER. New schematics `tailorshop` and `leatherworks`; task `fftailor`; the
`Clothes` config block; labour rows take `fromAdults` (a floor of one), now set on Smith,
Miner, Clothier and Tanner as well as the herbalist. An empty floor is filled before any
ordinary shortfall, from someone over target (food trades included) or one of two or more.

In game, in order: a tier 2 village of 10+ adults gets a clothier and builds a tailor's
shop; `/ff village` shows a Clothes line once garments are made; a villager with a worn
shirt changes at the store in the evening; a tier 1 village's clothes stop at 50%; a
village of 8+ with metal now gets a smith. Watch the labour log for moves back and forth.

## Status at 0.38.0

The infirmary and the herbalist (E14), reviewed twice. **Not run in game.** See E14 in
BUILD_ORDER. New schematic `infirmary` (tier 2 workshop, houses Healer, four straw beds,
`strawbedding` added to `facilities.json` as the Healer's station). Task `ffconvalesce`
at 1.76. The planner counts a Healer station only as a straw bed in a finished Healer
workshop. One herbalist is forced from 8 adults in `PlanLabour`, filled like the
courier's. Next on the list: E7a, the clothier and leatherworker (Corey).
Known and left: the infirmary is unheated; it seals as a room, so warm-up should not pull
patients out, but that is not checked in game. A wounded herbalist still counts as staffing
it for the death save.
In game, check: `/we import infirmary`; a tier 2 village of 8 or more gets a herbalist and
then an infirmary (`/ff village plan`); `/ff village` shows the beds; wound someone past
40% and watch them lie up on a straw bed and get up at 20%.

## Status at 0.37.0

Guard armour from the smith (E12), reviewed twice. **Not run in game.** See E12 in
BUILD_ORDER. The smith makes chain armour for guards once no worker needs a tool, one piece
a day, priced from the game's own chain and jerkin recipes in metal and cloth. Guards fetch
it at the storehouse (`fffetchtool`). Armour is applied on the villager's health
`onDamaged`, ahead of the wounds hook, with the engine's own formula; the game does this for
players only. The store (`Village.ArmourStore`, whole stacks with their wear) holds
`Guards.ArmourStoreCap` (6) and throws out a broken, outdated or unwanted piece only once a
new one is paid for. `/ff village` shows it.
Known and left: no walk speed penalty for armour; nothing reserves metal for a building the
planner has not paid for yet (the daily cap is the brake); the store is not visible in the
world.
In game, check: a tier 2 village with a smith, a smithy and a spearman: the log shows the
smith making a copper chain piece and the guard putting it on; hit the guard and watch the
damage drop; kill one and pick up the armour.

## Status at 0.36.0

Two of Corey's asks after the stall, each reviewed twice. **Not run in game.**

**The storehouse in its own building** (`src/Village/VillageRegistry.Market.cs`, switch
`Stall.StorehouseInStore`). When a Storage building (camp larder, store shed) finishes, the
storehouse replaces the empty crate the plan put nearest its door; a village that already
has one moves in on the next observed day. `Village.StorehouseInSiteId` names the building.
The trader stands one step beside its door (`StallSpotAtStore`), and streets lead to the door.
Upgrading that building: the upgrade check treats the housed storehouse as the village's own
(`IsHousedStorehouse` in `OldFootprintProblem`); at payment, after every check and just
before the money moves, it comes down and a plain crate goes back (`TakeStorehouseDownForRebuild`),
so the old building is the old plan again. Deliveries go to the centre meanwhile, the repair
leaves it alone (`StorehouseDownForRebuild`), and `Finish` puts it in the new building. A
payment that falls through, or an upgrade given up before demolition, puts it straight back.
A lost storehouse is rebuilt (wood) into a standing store before the ring by the centre.

**The courier** (trade 36, `src/Village/VillageRegistry.Courier.cs`, task `ffcourier`,
`Courier` config). A worker more than `DropBeyond` (32, authored) from the delivery point,
in a village with a courier, leaves the load on a pile and goes back to work. Piles are a
record on the village (`Village.Piles`, whole ItemStack bytes), **not in the ledger and not
visible in the world**. Never food. Capped at 128 items per courier. The courier fetches and
deposits through `DepositCarried`; idle couriers forage. A village wants a courier only while
it has plots that far out or piles waiting, and keeps one while piles wait (taking someone
from a full non-food trade if it must). `/ff village` shows the piles.

Known and left: workers who pile never pass the tool rack; the smith's better tools reach
them through `fffetchtool` only. A village dying with its storehouse down for a rebuild
leaves its ruin without a crate, as any village without one does.

In game: a tier 0 village with a camp larder (storehouse moves in, trader by it); upgrade to a
store shed (storehouse down at payment, back in at finish); a far field with a courier
(`/ff village` shows piles, the courier fetches them).

## Status at 0.35.0

The player's trader stall (E19, `src/Village/VillageRegistry.Stall.cs`, `GuiDialogStall.cs`,
task `ffstall`). Two review rounds. **Not run in game.** Corey's calls: a separate Trader
villager to trade with; the storehouse closed to players until standing with a village
exists (G); credit only.

- Right-click a home, awake Trader within 6 blocks (open it with an empty hand: holding food
  eats it instead, an engine rule). By day they stand beside the storehouse.
- Sell what is in the active hotbar slot onto a per-player tab (`Village.PlayerTabs`); buy
  what the village can spare (its surplus) with it. Prices are the caravans' scarcity prices,
  each unit at the midpoint of its own step, the village selling at x1.25 and buying at x0.8
  (`Stall` config, authored). The village stops buying a pool at 4x what it wants of it.
  "Sell held" is refused if the hand no longer matches the quote; the quote follows the hand.
- Towns (tier 3+) take rusty gears onto the tab and pay them out of `Village.CoinPurse`,
  which only ever holds gears players paid in. Coin can be taken out at any tier. A gear's
  worth is the median over the game's own `config/tradelists`, logged once.
- The storehouse is closed to every player not in creative (`Stall.StorehouseClosedToPlayers`).
  The founder exception was dropped: a free take sold back at the stall was credit.
- `/ff village tabs` lists credit and the purse.

Known and left:
- Player sales count as the village's production (`Ledger.Deposit`), so a player can push a
  village toward a tier gate with bought food. The open storehouse already allowed this.
- Meals in bowls and pots cannot be sold (they count as containers).
- A village's purse and tabs go with it when it dies (logged).
- Traders no longer forage through the working day.

In game, check: a tier 2 village's trader by the storehouse; sell a stack, buy something back;
at a tier 3 village pay in gears and take them back; try to open the storehouse (refused).

## Status at 0.34.1

**Rafts are off by default** (`Caravans.RaftsInSight`, false). Corey's call after 0.34.0:
the raft code leans on two engine patches and has never been seen working, so by default a
caravan that reaches deep water (2 or more deep, within 12 blocks on the route, not in a
fight, not at the gate) leaves the world even in sight, the clock carries it across, and it
is put back only where the route is clear of deep water from 6 behind to 18 ahead. The
raft code stays, and turning the switch on brings it back. Roads never form over or beside
water (checked: `MayWear` refuses liquid in the column and its four neighbours).
Known: a watched caravan vanishes at the bank and reappears past the water, which is
visible magic by design. In game, check a caravan route over a river with you watching.

## Status at 0.34.0

Caravans cross water by raft (E19, `src/Village/VillageRegistry.Crossing.cs`). Three review
rounds; the first found that the raft never moved at all. **Not run in game.**

- A caravan packs one raft kit (a `boat-raft` and a crude oar) per two people at departure,
  priced per pool from the game's own grid recipes (logs from wood, rope from cloth), only
  from surplus. The kits come home with it and go back into the store, less any raft lost.
- In sight, deep water ahead (2 or more deep, water or saltwater, not frozen) with land on the
  far side within 256 blocks: the rafts go in at the bank and are held there; members walk to
  the bank and step aboard from within 4 blocks; the paddler boards first with an oar in
  hand (own tool stowed in `ffStowedTool`), steers by setting its seat controls, and waits
  for its passenger. A raft lands only past where it was put in, with ground straight ahead;
  its people are set on that bank and the raft is packed. Out of sight the clock crosses water.
- **Two Harmony patches, both limited to rafts tagged `ffCaravanRaft`** (the mod's first use of
  Harmony, id `foundriesfrontiers.caravanraft`, applied once per process in `Start`):
  `EntityRideableSeat.CanMount` (the game seats only players; this seats a member of that
  caravan, on the server only while it is crossing with a seat for them, and refuses players),
  and `MountableUtil.IsBeingControlled` (the game leaves a ridden boat's physics to the
  rider's client, which a villager does not have; this makes the server move it). Players
  also cannot pick up or deconstruct a caravan raft (`EntityBoat.OnInteract`,
  `CollectibleBehaviorEntityDeconstructTool`).
- `FFVillager.LeaveStaleMount`: the engine keeps `MountedOn` set when a saved mount is
  refused on load, and unmounting that throws. Called first for every villager that appears.

Known and left:
- Which way the raft turns and whether both patches take effect are read from the decompile,
  not seen. **Check the log for "could not get across the water" first** if caravans stall at rivers.
- A give-up mid-water drops its people in the water; they swim.
- A paddler handed the oar mid-crossing (the first died) steers from seat 1; the raft's two
  seats are both controllable in 1.22.7's asset, so this should work.
- Anything put in a caravan raft's accessory slot is lost when it is packed (players cannot
  interact with one, so only another mod could put it there).

In game, check: a caravan between two villages with a river between (`/ff village caravans send`),
watch it launch, board, cross and land; `/ff village caravans` shows rafts carried; kill the
paddler mid-river and see the passenger take over.

## Status at 0.33.0

E19 caravans and worn roads, three review rounds. **Not run in game.** See E19 in
BUILD_ORDER for what is built and what is not. Known and left:
- A caravan stuck at water out of sight jumps 24 blocks on and waits five minutes. (0.34.0: rafts in sight.)
- Tunnels are unlit, so things spawn in them; torches a player put on a cut face can float.
- While the village save is unread (`villagesTrusted` false) a caravan ghost can rejoin for that session.
- A road sample refused between two others can let their sideways shifts jump, leaving cuttings that do not meet.
- A caravan home out of sight retries every 5 s while no spot near the centre can be found; it never gives up.

In game, check: `/ff village caravans send` at a village short of something with another
village in range; watch the caravan leave, walk away until it is out of sight, then fly or
ride to where `/ff village caravans` says it is and see it put back; kill a trader and pick
up what they drop; force more than 5 trips and see the path wear.

## Status at 0.32.0

The smith works at a smithy's anvil (E6), tier 3 wants a smithy once metal has been held,
the fire tender works nights, foragers bring a daily trickle of every pool but food and are
capped by tier. See E6, E9, E18a in BUILD_ORDER. Two review rounds. **Not run in game.**
- `tools/BlueprintForge/tier2/make-tier2-specs.js` no longer reproduces eight hand-fixed
  house specs (house-emberkin a-c, norse a-c, woodfolk b-c): rerunning it rewrites them.
  Restore them from git after a rerun, or fold the fixes back into the generator.
- An old config keeps its Miner row at Min 0; the shipped default is now 1 at tier 2.
- Hearths go out in the working day while the fire tender sleeps.
- Next: E19 caravans and traders, designed in BUILD_ORDER.

In game, check: `/ff village tools` shows smiths, anvil and today's count; a smithy gets
built at tier 2 once the store holds 20 metal; `/ff village gate` at tier 2 shows the smithy
line; a fire tender sleeps by day.

## Status at 0.31.0

The four founding gaps closed, E4, E5 done, E6's gate, E9's hearths. Four review rounds.
**Not run in game.** Worth knowing first:
- **Ground for founding is asked for, never held.** One request in the world at a time
  (LoadChunkColumnPriority, OnLoaded only). Held ground had to be let go with
  `UnloadChunkColumn`, which disposes chunks unsaved and despawns their entities: every
  self-founded village vanished as it was founded. Never call it.
- Refused spots are a saved bitmask per cell; a spot whose ground is not there to judge
  three times is refused. 0.30.0's fresh-region list is stamped onto regions as they load.
- E6: no smith, no metal, except pickaxe, shears, chisel, hammer (metal only in the game,
  so copper). The smith stands idle: his only effect is the unlock.
- Hearths: see E9 in BUILD_ORDER. Fires go out at night.
- E5: an 8% ore floor on surveyed seams only.
- Soil bed: only in a woodlot with no soil on its grid.

In game, check: `/ff village` shows Hearths; a village that founds itself survives a
relog with its founders; a tier 1 quarrier gets a copper pickaxe with no smith.

## Founding gaps, closed in 0.31.0 (history)

The four founding gaps 0.30.0 listed:
- Freshness is a stamp (`foundriesfrontiers:born`) in each map region's own mod data, set
  in MapRegionGeneration. The engine copies an outdated region's old mod data back over a
  rebuilt one, so a rebuilt old region has no stamp. The fresh-region set is gone.
- A village founds itself only where its whole claim is past every player's approved view
  distance plus `Worldgen.BeyondViewBlocks` (32), and within `MaxBeyondViewBlocks` (384)
  of someone. The claim's chunk columns are loaded on request (LoadChunkColumnPriority) and
  the spot is judged when they arrive. `MaxPlayerBlocks` is gone.
- `naturalSurface` also has aquatic, leavesnarrow and ferntree (lily ponds, cypress, fern
  trees refused every claim). A region next to anything explored before the mod was added
  has no stamp, so a ring of up to 512 blocks round old ground never hosts a village.
- A surface scan, every other column, refuses anything not in natural ground, wild plants,
  worldgen block entities, light cover, grown trunks, strata rock or the new
  `compat.json` `naturalSurface` list; any code with `-placed-` is somebody's.
- Superflat was never a gap: it registers MapRegionGeneration under "superflat".

Next: archers, guard gear, an infirmary, then E2/E2a walls, E3, E7 trades (the smith's own
job first), E8 winter food.

## Status at 0.30.0

Most of what was left of Phase E that can be built without measuring in game. Each item's
entry in `docs/BUILD_ORDER.md` says what was built and what was cut. **Not run in game.**

- **D3a finished: formations.** `config/formations/` (one file each, `_README.txt` documents
  them): emberkin terrace (rows wall to wall) and court, norse pair, norman green, woodfolk
  ring; `detached.json` is the weight of no formation, against every culture's formations.
  `src/Build/Formations.cs` loads them, `src/Village/VillageRegistry.Formations.cs` places
  them. One formation is open at a time; its yard and next slots are reserved for 20 days
  (`Formations.HoldDays`). Joined houses, and a formation house whose last upgrade found
  no ground only because of its formation's yard or houses, do not hold back the tier
  gate's building standard.
  The blueprint checker now wants every `blankSides` declared and a door or open gateway on
  the manifest `front`.
- **E14, wounds and the healer.** `FFVillager.Wounds.cs`, task `ffhealer`. A blow that would
  kill is survived on 1 hp at 60% with a healer within 64 blocks (never without), at most once in
  3 days per villager. Wounds slow work and heal over 6 days, 3 times faster for a day after
  a healer tends them. Odds and days are authored, not measured.
- **E10, warmth.** `FFVillager.Warmth.cs` reproduces the engine's body temperature sum for
  villagers (the engine skips non-players; see `docs/vs-engine/14-...`). Cold slows work.
  A cold villager with a bed in a sealed room goes in to warm up (`ffwarmup`); one with no
  such bed who freezes 3 hours a day for 3 days leaves (never the last builder). Freeze
  damage is off by default. The tier gate from tier 2 wants 70% of beds in sealed rooms.
- **E15, villages that found themselves.** `VillageRegistry.Worldgen.cs`. 768-block cells,
  35% a cell, decided once and saved. **Only on ground generated after the mod was added**
  (map regions noted as they generate), never within reach of a land claim, a generated
  structure near the surface, or a block entity worldgen does not place
  (`compat.json` `worldgenBlockEntities`), from 24 below the spot's ground to 64 above.
  Known gaps: an old region the engine regenerates for a worldgen version change counts
  as fresh; a player build with no block entity is not seen; superflat may never raise the
  region event, so no village founds itself there. A player 128 blocks off can still see
  one appear.
- **E9, street lights and the fire tender.** `VillageRegistry.Lights.cs`, task
  `fffiretender`. Torches planned beside streets 10 apart, placed and relit by the fire
  tender, paid as the unlit torch the recipes make. Not lit in rain or snow under open sky
  (the game puts them out within seconds); one put out by rain is relit free. A light whose
  torch goes missing twice in two days is dropped, so a player cannot farm them. Torches
  replace only the cover in `compat.json` `lightCover`. A basic torch burns 48 hours, so a village with
  no fire tender goes dark in two days. The spacing is worked out on paper, check with F3.
- **E4, woodlot.** Saplings the lumberjack's replanting had no spot for are kept (up to 24)
  and planted in rows when a woodlot has no tree left. The forester takes over at tier 2.
  The soil bed for a village on bare rock is not built.
- **E12, guards.** Spearmen from tier 2, swordsmen from tier 4, about one in ten. A guard
  watches every 3 seconds, awake or asleep, for anything of a kind the game spawns as
  hostile, inside the claim and within 4 blocks of their height, and fights it through
  `ffreact`. By day they walk between the lights. **Archers have no work**: no ranged
  combat yet.
- **Config.** A config file from an older version now gets the default rows for trades it
  does not mention (logged), and a row without `maxTier` takes the default's.

Not done in E: E2/E2a walls and defences, E3 infrastructure buildings, E5 tier scaling of
extraction, E6 craft chain, E7 remaining trades, E8 winter food. E17 and E18 need a village
running in game to measure.

**In-game checks, in order.** (1) A new world: walk 400 blocks out, and within a few minutes
`/ff villages` lists one with `FoundedByWorld`; it sits clear of anything built. An old world
gets none on explored ground. (2) A tier 1 village with streets: `/ff village info` "Lights"
fills, and a fire tender lights them; in rain they wait. (3) Hit a villager to near death
with a healer nearby: they live on 1 hp, `/ff village people` shows the wound, the healer
walks to them. (4) Winter in a cold biome: villagers come in to warm (debug label "warming
up indoors"), nobody leaves who has a bed in a sealed house. (5) A drifter walks into a tier
2 village at night: a spearman gets out of bed and fights it. (6) Fell out a woodlot: the
lumberjack plants rows from kept saplings. (7) Emberkin: a terrace of houses wall to wall;
woodfolk: houses round a ring.

## Status at 0.29.0

The rest of Phase D, and the first of Phase E. Each item's entry in `docs/BUILD_ORDER.md`
says what was built and what was cut. In short:

- **D6, aptitude.** `config/aptitude.json`, `src/Core/Aptitude.cs`. A villager works their
  current trade at the rate their trained trade allows (same trade 1, related 0.6 to 0.85,
  otherwise 0.5, never under 0.3; authored, since nothing in the game says), and is trained
  in a trade after 14 days of it. `/ff village people` shows who is learning.
- **D3, streets.** `src/Village/VillageRegistry.Streets.cs`, task `ffpaver`. One route a day
  from a finished building's door to the nearest street or the square, paved by an idle
  builder, paid per block. Plain ground only; never a player's path, a plot in use, a claim,
  ice, clay, a tree. **The pathfinder does not prefer streets**, and the 7-block cell grid is
  not built.
- **D4.** Buildings near a street score higher and face it.
- **D3a, party walls.** `blankSides` in the manifest; a house with one stands against
  another's blank wall, facing the same way. Only `hovel-emberkin-c` has blank sides (redrawn
  to face north, blank east and west). Formation files came in 0.30.0.
- **D8, churn.** An idle inner field moves out when a house has no room.
- **E11.** No hostile spawns on a village's buildings, streets and square. Storm spawns are
  untouched (the engine spawns those by another route).
- **E13.** A death frees the bed at once, is counted, and is logged with its cause.
- **E16.** Three observed days with no room and the claim grows by 4, up to the largest
  tier's claim.

Three review passes ran over D (the first found that no street could ever be laid: the goal
was inside the ground kept round the storehouse) and one over the E work. **Not run in game.**

**In-game checks, in order.** (1) A village with a storehouse and one finished house: by the
next day `/ff village info` lists a street, and a builder lays it. (2) A player's stone path
in the claim is never paved over or built across. (3) `/ff village people` after a forced job
change shows the learner and a slower work rate. (4) Kill a villager: the day log names the
cause and the bed is free that night. (5) A night in the village: `/ff village info` counts
spawns kept off. (6) Emberkin: two Party Wall Houses built side by side, doors the same way.

## Status at 0.28.0

Logging, and D2's day log, at Corey's ask: he opens a world, lets it run, and sends the file.
`src/Core/FFLog.cs` writes `VintagestoryData/Logs/foundriesfrontiers.log` (the session before
is `foundriesfrontiers.prev.log`). Every older `[F&F]` line is copied in through the game
logger's `EntryAdded` event, so call sites did not have to change; the village's own decisions
now go through `FFLog.Village`, which also writes the village's saved day log
(`Village.DayLog`, read by `/ff village log [days] [category] [id]`). New lines: a summary per
village per day, the tier gate's daily verdict, why nobody new arrived, why no job changed, a
heartbeat every five real minutes listing every loaded villager and what it is doing plus the
perf table, a stuck watch (trying to walk, under a block and a half of progress, for
`Logging.StuckSeconds`), and task start and stop at Verbose in the `Ai` category. The config
section is `Logging`. `/ff log` says where the file is. **Not run in game.**

**What to ask Corey for when something is wrong:** `foundriesfrontiers.log` and, if he
restarted since, `foundriesfrontiers.prev.log`. For a villager problem, `/ff log level ai
verbose` and `/ff log level path verbose` first, then let it run.

## Status at 0.27.3

More noise in the walls, at Corey's ask. Cob now takes packed dirt patches over 20 to 40% of
its outside face by course (was 12 to 28%) and a second, smaller patch of dry packed dirt;
rammed earth takes three band variants instead of two, the new one the darker thin heavy
band, because the two light bands barely show against plain in the renders. Both new blocks
are full solid cubes from soil, already in `compat.json`'s built-blocks list, and priced at
0.5 earth. No building moved by more than half an earth. **Not run in game.**

## Status at 0.27.2

Roofs and walls, from renders. No code changes. **Not run in game.**

- **Barges.** A pitched tier 2 roof now runs on one row past each gable end, as well as the
  eaves past each long wall. A building with a porch gets the row over the porch end only,
  because a row at the back as well would make its depth even and a building with an even
  side has no middle to turn on. hall-norse has none: it would be 17 long, and past 15 a
  building needs flat ground across its whole footprint.
- **Weathering** (`tools/BlueprintForge/weather.js`). Cob facing the outside gets patches of
  packed dirt, more towards the top; plain rammed earth facing out gets short runs of its
  lift bands. Neither touches the foot course, or a face into a room (outside is found by
  flooding the air from round the drawing; review caught the first version weathering
  inside walls). Patches rather than speckle, and never a whole course, which is
  what the build guides warn against. Seeded by the building's code, so it is the same every
  run. Both blocks are full solid cubes made from soil, so rooms, beds and the tier rules
  are untouched; costs move by a few earth.
- **Tried and dropped:** a log at each end of the ridge, standing for the ridge beam. In the
  renders it read as a pair of chimneys.
- **Not done:** the sod roofs are still one flat green sheet. The game's eave piece
  (`slantedroofingbottom`) would give a kicked drip edge, but only its bottom face is solid,
  and how it meets the course above it cannot be judged from the viewer. It wants a look in
  game before it goes into 40 buildings.
- `docs/TIER_BUDGET.md`'s tier 1 "Now" column had not been refreshed since 0.27.1 and is
  now. Six hovels and the Norman firepit sit over their bands, from 0.27.1's logs.

## Status at 0.27.1

A blueprint pass: defects found by looking at the buildings in the new 3D viewer, and the
tier 2 set dressed. No code changes. **Not run in game.**

- **Ridges a layer too low** in the three tier 1 fire buildings (Fire Yard, Fire Hall, Fire
  Ring) and the Norman headman's hut. The game's ridge block is a low cap that sits on top of
  the last pair of slopes (`shapes/block/roofing/ridge`); drawn on the same layer as them it
  left a notch at the peak. Corey spotted it in the viewer.
- **No house was a room.** The engine finds a room by flooding through faces that are not
  solid (`RoomRegistry.FindRoomForPosition`), and any window hole or smoke hole lets the
  flood out into the world. Of 36 housing blueprints three sealed. Windows are now shutters and smoke holes are roofed over, and every tier 1 and
  tier 2 house now seals. The tier 0 shelters are ruins and stay open on purpose. This is
  the groundwork E10's warmth needs; nothing reads rooms yet.
- **Emberkin courtyards** had open doorways from the rooms onto the court, so the rooms
  flooded out into it. Doors now. The courtyard house's fire moved indoors from the court.
- **Norman hovel b**: the lean-to's gable ends were open.
- **Tier 2 dressed:** a log wall plate as the top course, vertical-board gables, eaves that
  overhang the long walls by a block (every gabled tier 2 building is two wider), board
  shutters, log vigas through the Emberkin flat roofs. **Costs rose** by 25 to 65% on most
  of them: see `docs/TIER_BUDGET.md`, which also records that `resources.json` prices a log
  at four planks blocks where the game's saw recipe makes three.
- **New tools** in `tools/BlueprintForge`: `rooms.js` (the room and roof check, run it after
  any spec change), `edit-spec.js` (cell edits that keep a hand spec's layout), and
  `viewer/` (the 3D viewer published as the "Village Blueprint Viewer" artifact).

Then a hard review, one building at a time from textured renders (five reviewers: one per
culture and one for the shared buildings and door semantics), and a second texturing pass
with the blocks the game already has. What it found and fixed:

- **Broken:** the Emberkin headman's stair had two treads stacked in one column, so no
  path climbed it. Emberkin hovel a's stair stepped off into a four block drop (it now lands
  on a block of earth level with the roof). Firepits stood in the only walkway of the
  Emberkin headman's hut and two Emberkin houses; a firepit has no collision and a lit one
  burns. The Norse headman's hut had its door in the south wall, so the village would have
  turned its blank back to the square; it is drawn end for end now. The camp larder had
  nothing over the crate it was meant to keep dry.
- **Ugly:** cob stubs standing past the roof (Norman hovel b, the Emberkin cook yard), a
  lintel two columns off its door (Norman hovel c), flat cob caps on two Woodfolk hip roofs
  (closed to a sod tip now), ridges hung crosswise in a valley (Woodfolk hovel b, a board
  gutter now), inside posts stopping in mid-air under every tier 2 Norse roof (they carry
  the roof now), a plank stripe round every Emberkin flat roof where the deck ran out over
  the walls, eaves resting on nothing (Norman fire yard).
- **Texture and depth**, from how timber and earth buildings are actually built and the
  usual block-building practice (break long runs, frame openings, a heavier foot, no
  horizontal "sandwich" banding): Norman frames are filled with cob, not planks; gables are
  framed with a log collar and king post; a shutter reads against its wall (boards on a log
  sill in cob and earth, a log in a plank wall); Emberkin walls stand on a course of the
  game's heavy-banded rammed earth with a thin-banded parapet; Norse wall plates are
  debarked logs. Benches are slabs, not cubes. All of it is oak, granite, earth or straw.
- **Costs rose again**, mostly logs: `docs/TIER_BUDGET.md` has the table and the two levers.
- **Tools:** `edit-spec.js` shared one row array between a spec's repeated layers, so an edit
  to one landed in all of them (it hit the camp larder, fixed by hand). `rooms.js` now knows
  the roof tip block. `viewer/serve-local.js` shows the viewer with the game's textures read
  from your own install; the published artifact stays in flat colours.

**For Corey to decide:** nine tier 1 buildings have their door in the south wall:
Emberkin hovels a, b and c and the Emberkin headman's hut, Woodfolk hovels a, b and c and
the Woodfolk headman's hut, and (by design, a blank street wall) the Emberkin courtyard
house. `FacingFrom` turns a building's north side to the square, so these all face it with
their backs. The Norse headman's hut was turned round in this pass because its own upgrade
has the door north; the rest want a yes before they are redrawn, because it is most of two
cultures' tier 1.

**Left as they are, knowingly:**
- Norman hovel b: where the main eave now runs over the lean-to ends, a south (or north)
  slope meets the lean-to's west slope with no corner piece between them, leaving a small
  visible gap at each end. It seals. An inner corner piece would close it, if its facing is
  worked out against the game's shape first.
- No gable overhang on tier 2 (the roof stops flush with the gable wall). It needs a row
  more at each end, which grows every footprint and plot again.
- The Emberkin courtyard house and headman's court have no parapet on their roofed ranges,
  and the Norman hall's walls are low for its roof. Style, not function.
- `rooms.js` does not apply the engine's exit-at-14 rule; it reports the span. The Norse
  headman's hut and longhall span 13.
- A crude or ruined door is not airtight and would let a room flood out; `rooms.js` treats
  every door as solid. None of our blueprints uses one.

## Status at 0.27.0

Tier 2, the timber tier: 18 new buildings, generated by `tools/BlueprintForge` and checked
with zero errors and warnings. **Not run in game, and not yet seen built.**

- **Per culture**, three two-bed houses (`house-<culture>-a/b/c`, four of each per village)
  and a headman's hall (`hall-<culture>`, two beds). **Shared**, a store shed (`storeshed`,
  plank shed with six crates) and a village hearth (`villagehearth`, open sided roof on nine
  posts over a fire). Every house has a firepit, ahead of E10's warmth.
- **Upgrade links:** each hovel upgrades to its culture's three houses, each headman's hut to
  its hall, every commons firepit to the village hearth, and the camp larder to the store
  shed. Without those last two, a village could not reach 70% tier 2 buildings, so tier 3
  needed them as much as it needed houses.
- **Looks, by culture:** Norman timber frame with plank panels under thatch; Norse plank
  stave longhouses under shingles (plank stairs) and one under sod; Woodfolk plank houses
  under sod, one on stilts, one round a standing trunk; Emberkin rammed earth with flat
  plank roofs, two of them round open courtyards.
- **Cost** (BlueprintForge's offline price; `/ff buildings` is the real figure): houses 129
  to 397, halls 253 to 646, store shed 186, hearth 165. See `docs/TIER_BUDGET.md`.
- **They are drawn by a script**, `tools/BlueprintForge/tier2/make-tier2-specs.js`, which
  writes ordinary specs. Edit a spec by hand if a building wants it, and stop regenerating
  that one.
- **Corey's question about materials (December 2026), answered from the code:** a building
  never starts until every material is in. A site is paid for in full, at once, before its
  first block, and for an upgrade before the old building comes down; until then it only
  holds its ground. One site is open at a time (`Build.MaxSitesAtOnce` 1), and even if that
  were raised each site pays in full before starting, so one house's materials cannot be
  spread over three.

**First things to check in game:** `/we import` a few of them (house-woodfolk-a for the
stilts and stairs, house-norse-b for the south byre door, villagehearth), then
`/ff village tier 2` on a village with hovels and watch one upgrade.

---

## Status at 0.26.0

Villages move up the tiers on their own (BUILD_ORDER E1), and drop back slowly. Code:
`src/Village/VillageRegistry.Tiers.cs`, config `Tiers` in `foundriesfrontiers.json`.
Corey's rules: growth and upkeep, held three loaded days, 70% of the buildings at the current
tier before the next, a slow drop. **Not run in game.**

- **The gate into a tier** (`Tiers.Gates`, one per tier): population (2 for tier 1, since
  tier 0 has two one-bed shelters; 8, 14, 20, 28 above, judgement), everyone in a bed, a
  finished storage and amenity building, a headman's hut from tier 2 (waived for a culture
  with none in the catalogue), not hungry, food grown at least equal to food needed over at
  least 3 measured days of the last week, and 70% of finished buildings at the tier being left
  or better. Met three loaded days running, the village moves up and players near it are told.
- **Food is grown against needed**, recorded each measured day (`Village.FoodRecord`), not
  read off the store's net movement: an empty store never moves down, so a starving village
  read as breaking even. "Grown" is food deposited less food taken out for anything but
  eating (a player shuffling bread on and off the shelf grows nothing; herder feed counts
  against it), so a player's gift counts unless taken back. A day with nobody to feed is not recorded.
- **Dropping.** Failing the gate of the tier it is at fourteen loaded days running drops it a
  tier. Staying only asks that nobody is hungry, so winter drawdown never drops a village. A
  building being replaced still counts until its replacement is up, and villagers waiting on
  beds that are going up do not count as homeless. The claim keeps the largest size reached
  (`Village.PeakTier`), because the buildings stand out to the old edge.
- **A tier set by `/ff village tier` never drops on its own** (`TierFromCommand`); it still
  moves up. Villages from before 0.26.0 with a tier above 0 are treated the same way, since
  only the command could have set it. The command also resets the claim to the tier it sets.
- **Forced days (`/ff village day`) do not count** toward either counter: nobody eats in them.
- **Tier 2 is as far as anything climbs today**: 70% of buildings at tier 2 is needed for tier
  3, and the catalogue has none. Shipping tier 2 schematics unlocks tier 3 with no code change.
- `/ff village gate [id]` shows each condition, OK or NO, and the day counters.

**First things to check in game:** a village with two villagers in shelters, a larder and a
campfire, and a field that has been harvested: `/ff village gate` should show every line OK
but food until three measured days of harvest are in, then tier 1 three loaded days later.

---

## Status at 0.25.0

The build planner (BUILD_ORDER D5). A village now builds for what it is short of, not down
a fixed need list. Code: `src/Village/VillageRegistry.Planner.cs`, called from
`StartBuild`. `BuildingCatalogue.RankFor`/`ChooseFor` and `NothingServes` are gone.
**Not run in game.**

- **Every building needs a reason, and nothing is built without one.** `/ff village plan`
  lists what the village wants in the order it will try them, each with its reason and
  whether it can pay, then what it could replace, then every building of its culture it is
  not building and why. The decision log line now carries the reason too.
- **Housing** is 400 a villager without a bed, after the beds already going up, read off
  each schematic by the facility scan's own bed test. With every bed taken and food in store
  for one more mouth, 100 (room to grow), because a newcomer needs a spare bed. With a bed
  spare, nothing: **a village with empty beds no longer builds houses**, where before it
  built them to the cap. A house whose schematic has no recognisable bed is never chosen.
- **Storage 300, amenity 250** while nothing of that need is built or going up; nothing
  after. Nothing measures storage or warmth yet, so this is one of each.
- **Workshops** 250 when villagers of the trade have no station, 150 when the labour plan
  wants the trade, nothing once a station is counted or a workshop for it stands or is going
  up. A workshop with no station of its trade in its schematic is never chosen.
  `buildings.json` still has no workshops, so this path is untested by anything.
- **Civic 30** for the first; **defence never**, since nothing measures a threat.
- **Urgent (250 and up) goes ahead of upgrades**, and an urgent building is never put
  behind one, paid for or not. Otherwise an upgrade the village can pay for goes first, as
  before. **An urgent building it just waited out stops being urgent for the waiting
  window** and queues with the rest; kept urgent, a store costing planks the village could
  not earn was sited and waited out forever and nothing else was ever built.
- **Beds a finished house should have and the village cannot count** (a failed fitting, a
  player's claim, a broken bed) are set against the homeless count, never turned into a
  spare bed. Without that, one unregistered bed read as a homeless villager forever and the
  village built houses to the cap. Nothing repairs such a bed yet; a village with one
  missing and nobody homeless builds around it like any full village.

**First things to check in game:** `/ff village plan` on a new village with two spawned
villagers: a shelter should be first, "2 villager(s) without a bed". Once everyone has a
bed and food is in store, one more house and then a newcomer; with a bed spare and nobody
arriving, no more houses. A village that builds nothing should say why in `/ff village plan`.

---

## Status at 0.24.0

Districts (Corey, December 2026): one farm makes its neighbourhood the farming district and
most later farms go there; the same for houses and workshops, with a house or two in the
farming and crafting districts. Code: `src/Village/VillageRegistry.Districts.cs`, wired
into `FindBuildSite` and the plot `FindSite`. **Not run in game.**

- **Anchors, not zones.** A district sits where its oldest building (by the district the
  site recorded, `VillageBuildSite.District`) or, failing that, its oldest live plot
  stands. Fields and pastures are farming, housing-need buildings housing, workshop-need
  buildings crafting. Stores, amenities, woodlots, quarries, clay pits, mine heads and
  terraces ignore districts. A plot on the square is never an anchor; an upgrade keeps its
  district and does not move the anchor.
- **Scoring only.** A site is pulled toward its own anchor and pushed out of the others'
  reach, which is `Districts.RadiusBlocks` (20) capped at a third of the claim radius (8 at
  tier 0). The first of a district is nudged away from the districts already there.
  Once the houses have an anchor, the pull of the square on a house is cut to a third.
  Every siting rule still applies, so a district never makes a site acceptable that was not.
- **Farmsteads.** Once the houses have a district, a new house has
  `HouseElsewhereChance` (15%) of being sited for the farming or crafting district
  instead, up to `MaxHousesElsewhere` (2) in each.
- **No workshops exist in `config/buildings.json` yet**, so there is no crafting district
  until some are added.

**First things to check in game:** a village that has a field and builds two or three
houses: the houses should gather together and stay off the field's side of the square.
Turning `Districts.Enabled` off should give back the old near-the-square siting. Do not
hand-place the first field with `/ff village plot` right beside the square and expect it to
anchor farming: one inside the square's clearance is ignored as an anchor.

---

## Status at 0.23.0

Villages grow on their own (BUILD_ORDER D1, D6, D7). Corey's calls, December 2026: the
game's hunger rate valued as cooked food; hunger stalls a village and then sends people
away; newcomers walk in from the edge or are born as children who grow up over a week; job
changes slowly. Code: `src/Village/VillageRegistry.Population.cs`, the depart task
`ffdepart`, and the child and leaving state on `FFVillager`. **Not run in game.**

- **Eating.** At each day's end, before the ledger rolls, each adult eats
  `Population.FoodPerAdultPerDay` (8.6, worked from decompiled `EntityBehaviorHunger` and
  grain's 240 satiety in a meal; derivation in `FFConfig`) and a child half, scaled by how
  much of the day the village was loaded (it produces whenever loaded, so it eats then
  too). Not on a forced `/ff village day`, which takes no time and produces nothing.
- **Grace.** For `HungerGraceDays` (10) after a village first eats, going short is not
  hunger. Without it every village went hungry on day one: the starting stock has no food.
- **Hunger.** A short day after the grace adds to `Village.HungryDays`. While hungry the
  village works at `HungryWorkRate` (0.67) and nobody new comes. From the third hungry day
  one villager a day leaves, never a child, never the last builder; farmers last, and
  anybody placed by command after everybody else. A leaver is off the roster at once and walks past the claim
  edge (`AiTaskVillagerDepart`), then expires: no body, no drops, not a death.
- **Newcomers.** One a day at most, when the village is not hungry, has a spare bed and
  holds `NewcomerFoodDays` (5) of food for everyone with the newcomer included. Half the
  time a birth, when two grown-ups are loaded: a child beside one of them. Otherwise a
  walk-in just inside the claim edge, as far from players as the edge allows, with no tool:
  they take one off the rack.
- **Children** are drawn smaller (`ChildStartScale` 0.55, growing to 1), with collision,
  selection box and eye height scaled. They work no job, fetch no tool and eat half. After
  `ChildGrowDays` (7) they grow up and take the trade the village is most short of.
- **Jobs.** `Population.Labour` lists trades with a minimum tier, a minimum and a share of
  the grown-ups, in priority order. One job change a day at most, from the most over-filled
  trade to the most short. In a famine one non-food worker moves to farming, up to half
  the grown-ups. A changed villager drops their plot; their tool goes back on the rack
  only if unworn, and a worn one is thrown away (the rack keeps no wear, so racking it
  would hand it out new). **Villagers saved before 0.23.0, and anybody from `/ff spawn`,
  keep their jobs** (`TradeFixed`, missing means fixed), so a hand-built test village is
  not reshuffled. `/ff village freejobs [id]` lets the allocator move them.
- New commands: `/ff village people [id]` (food, grace, newcomers, jobs wanted and had,
  needs ranked) and `/ff village newcomer [birth|walkin|any] [id]` (ignores food and beds).

**Known limits.** No aptitude: everybody does every job equally well. Only loaded villagers
count toward jobs and children. A leaver's carried goods and tool leave with them. A
client whose config differs from the server's draws a child at its own size. The labour
shares and the grace are judgement calls. Whether a tier 0 village can feed itself at 8.6
a head has not been measured, and is the first thing to watch.

**First things to check in game:** in a village with beds and some food (`/ff village give
food 200`), `/ff village people`, then `/ff village newcomer birth` and `walkin`. Watch the
child's size and that it does no work; `/ff skip 7` and watch it grow up and take a job.
Then empty the food and watch the grace run out, the slowdown, and somebody walking off
the claim on the third hungry day.

---

## Status at 0.22.0

0.21.0, 0.21.1 and 0.22.0 together: the clay pit, in its third design. **Not run in game.**

- **The clay pit: a village earns clay.** Until now no job did, so no clay building could
  be paid for without a player. The Potter trade works a `ClayPit` plot
  (`src/Entity/AITask/AiTaskVillagerClayPit.cs`, task `ffclaypit`) on the workings base the
  quarry and the mine use.
- **It never digs the deposit (Corey's decision, 0.21.1).** 0.21.0 cut a 2-deep pit into
  the clay, which took real clay out of a deposit a player wants. 0.21.1 worked the bare
  surface with nothing to show for it.
- **A soil pit and a work block (Corey's decision, 0.22.0).** The potter cuts a 3x3 pit
  one block deep at the plot's centre, through grass and soil only: natural clay and rock
  are left standing, and the soil dug out goes to the village. At the centre goes a new
  block, `foundriesfrontiers:clayworkings-{red|blue|fire}` (a half slab in the game's
  clay texture, `blocktypes/clayworkings.json`), in the hole if the centre was soil, on
  top of the clay if it was clay. The potter stands beside it and every shift of clay
  comes off it. It drops nothing, so a player cannot farm it, and a broken one is put back
  at no cost. It is in `builtPrefixes`, so no other job digs it or mistakes it for ground.
  A pit given up on its survey takes the block away; a plot struck out for want of a face
  is exhausted and keeps its ground, block and all.
- **A little earth.** Each shift has a `Work.ClayPitEarthChance` (0.1) chance of giving
  one block's worth of the surveyed soil instead of clay, tool-gated and worn the same.
  `AiTaskVillagerWorkings.DigsPit` and `FaceAtCentre` are the switches; the quarry and
  mine still dig their stepped pits.
- **The yield comes from a survey.** The potter reads the whole plot, from the surface down
  `Work.ClayPitSurveyDepthBlocks` (4; worldgen lays a clay disc 3.3 thick on average, varying
  by 1), and counts raw clay against the natural soil around it. A shift gives one raw clay
  block's drop (avg 4.5 clay) scaled by that share, so a pit that is half clay gives about
  2.25 a shift. The survey is read again once a
  game day, so a deposit a player digs out stops paying and the pit is given up.
- **Siting needs real clay.** A clay pit is sited only where at least a quarter of the
  sampled surface columns are `rawclay-*` (it used to accept sand and peat). Most claims have
  no clay: worldgen lays it rarely and only where it rains. When a claim has none, or a
  survey finds under `Work.ClayPitMinShare` (25%), the village leaves clay alone for a game
  day (`NoClayGround`) and the potter forages loose stone instead of standing idle. Woodfolk
  potters always forage, since that culture refuses clay pits.
- **Potters carry a shovel** (`config/tools.json`), worn every shift. A potter without one
  forages toward one, like a quarrier without a pickaxe.
- Config: `Work.ClayPitSurveyDepthBlocks` (4), `Work.ClayPitPerTurn` (1),
  `Work.ClayPitMinShare` (0.25), `Work.ClayPitEarthChance` (0.1). The last three are judgement calls, not measured: nothing in
  play has checked how fast clay comes in against `docs/TIER_BUDGET.md`.

**Known limits:** a fire clay patch is usually too small to pass the quarter-of-samples
test. The workings block's look (a half slab with the clay texture) has not been seen in
game. No tier 2 building costs clay yet, so nothing spends what comes in.

**First things to check in game:** in a claim with a red or blue clay disc,
`/ff spawn potter`, then watch for the 3x3 pit being cut through the soil only, the
workings block appearing at its centre, "sized up clay pit #N: X% of it is clay", clay and
now and then soil arriving in the crate, and **no clay blocks missing from the deposit**.
Break the workings block: it should drop nothing and come back on the next shift. `/ff village plot site
claypit` forces a site. In a claim with no clay, the potter should forage and the log should
not fill with siting attempts.

---

## Status at 0.20.0

One branch on 0.19.0 with three review rounds (notes: `blueprints-tiers-2.md` in the
side-session notes folder). **None of it has been run in game.**

- **Upgrades fit the grid.** Tier 0 buildings are sited with room to grow, and upgrade
  siting measures separation against the old footprint plus its growth, so a shelter in a
  tight 0.18.0 layout can still become a hovel (with a one-block path to its neighbours).
- **A claim beside an upgrade mid-demolition** no longer leaves a ruin: the builder finishes
  taking the old building down (salvage credited), then the new site is given up and
  refunded in full.
- **Foragers cut tall grass** with a knife for dry grass, as a player does, so a village on
  flat ground can afford beds. Claims and player placements are respected.
- **Earth pits (Corey's decision).** With no grass to cut and no slope to level, the digger
  turns a terrace plot into a one-block-deep pit sized to the earth shortfall, and stops
  once nothing waits on earth.
- **Superflat starting stock (Corey's decision).** A vanilla superflat world has no trees,
  sticks or loose stone, so a village founded on one (`SaveGame.WorldType == "superflat"`)
  starts with the wood and stone of its first camp, read from the plans: two of its
  culture's shelters, one campfire, one camp larder, and three spare tier 0 tools
  (`SuperflatStartingShelters`, `SuperflatStartingToolSpares`). Credited once, at founding.

**First things to check in game:** found a fresh village on superflat and watch it dig a
small earth pit ("digging a NxN earth pit") and build its shelters with no `/ff village give`;
on a normal world, watch a forager cut grass; `/ff village tier 1` in a tightly laid village
and every shelter should upgrade.

The two medium upgrade findings listed under 0.19.0 are fixed here. The rest of the 0.19.0
open list stands.

---

## Status at 0.19.0

Three branches on 0.18.0, each with its own two review rounds, merged with one more review
of the merge. **None of it has been run in game.** Full notes, in-game checks included, are
in the side-session notes folder (`crop-death.md`, `land-claims.md`, `blueprints-tiers.md`).

- **Crop deaths.** The engine keeps a crop's weather damage on the farmland and resets it
  only when a crop block is broken the normal way or on a later empty update. The farmer
  cleared dead crops with `SetBlock` and re-sowed at once, so every new crop inherited a
  counter already past 48 hours and died, and the field ran through its whole seed list.
  The farmer now calls the engine's own reset, a first death inside 44 game hours of sowing
  is refused, and saves from before the fix have the cascade of false deaths forgotten on
  load. The four Turf Shelters in Corey's log came from `/ff village build`; the cap holds.
- **Land claims.** Every village activity respects player claims (`src/Core/LandClaims.cs`):
  founding, plots, sites, building, terracing, canopy clearing, irrigation, every job's work,
  felling (a tree is left if any block of it is claimed), culling, doors, beds and
  workstations. A plot or open site later claimed is let go (sites refunded, crops left
  standing). Claims never stop walking; the engine has none. **The founder's own claims do
  not stop their village** (`LandClaims.FounderClaimsOpen`, default true). Villages made
  before 0.19.0 have no founder: run `/ff village founder me <id>` on them.
- **Stone and prices.** A loose stone is 0.5 stone; a rock block is priced by its drops
  (1.25). Buildings pay the crate's withdraw price per block, so building and the crate
  agree. Recipe pricing no longer depends on the order it is asked in.
- **Blueprints and tier costs.** `docs/TIER_BUDGET.md` sets what a village has at each tier.
  Tier 0 buildings cost 13 to 36, hovels 102 to 216, headman's huts 161 to 356; no clay at
  tier 0 or 1, because no job earns clay.
- **Buildings level up with the village** (`src/Village/VillageRegistry.Upgrades.cs`,
  `upgradesTo` in `config/buildings.json`). At tier 1 shelters become the culture's hovels
  and the campfire becomes the commons firepit. The builder takes the old building down
  roof first, crediting salvage, and builds the new one on the same spot; the village pays
  the difference. `/ff village build upgrade` forces one.

**Open, needs a decision or a later pass:**
- **(Fixed in 0.20.0.) A village on flat ground could never house anyone.** Every bed costs earth, and earth only
  comes from levelling slopes. Suggested: a forager with a knife cuts tall grass for dry
  grass, as a player does. The most important follow-up.
- **No job earns clay**, so no clay building can be afforded without a player.
- **No tier 2 or higher buildings exist**, so nothing upgrades past tier 1, and the camp
  larder has no tier 1 store to become.
- **Upgrades in a tightly laid village may never happen.** Upgrade siting applies the full
  plot margin and building separation (2 blocks each) to the grown footprint, and a hovel is
  1 to 3 blocks wider a side than a shelter. A shelter with neighbours at the minimum gap on
  opposite sides can never be upgraded, and stands for ever beside new hovels. Fix: measure
  separation against the old footprint plus its growth, or reserve growth room when siting
  tier 0 buildings. Found by the 0.19.0 merge review; not measured in game.
- **A claim laid beside an upgrade mid-demolition leaves a ruin.** If a claim reaches only
  the ring an upgrade grows into, the release gives the site up and the half-demolished old
  building becomes a ruin on the village's own ground that nothing reuses. Fix: finish the
  demolition (salvage credited) before giving the new site up, or re-site the upgrade.
- Salvage needs the right tool: a builder with no axe gets nothing back for logs.
- `planks-*-ns` has no recipe; harmless.
- Everything still open from 0.18.0 below, apart from land claims, which are done.

**First things to check in game:** `/ff village founder me <id>` on Denvers; `/ff buildings`
against `docs/TIER_BUDGET.md`; a field after a crop dies re-sows and the new crop lives; claim
land beside the village and see nothing cut, felled, tilled or built inside it;
`/ff village tier 1` and watch a shelter come down and a hovel go up in its place.

---

## Status at 0.18.0

0.18.0 fixes everything listed as open at 0.17.0, plus Corey's plot caps and the blueprint
block catalogue. Seven branches, each with its own adversarial review rounds, merged with
one more review of the merge. **None of it has been run in game.** Each branch's notes, with
its full list of in-game checks, are in the side-session notes folder (`economy-018.md`,
`fix-herder-018.md`, `fix-forager-018.md`, `fix-build-018.md`, `fix-siting-018.md`,
`fix-doors.md`, `blocks-catalogue.md`).

- **Economy.** The crate charges what an item costs to make, read from the game's recipes
  (`src/Village/ResourceTable.Recipes.cs`): grid, clay forming, kiln firing, smelting,
  grinding, baking. Withdrawals pay the higher of weight and recipe cost; deposits earn the
  lower, so no round trip makes value. `BlockPricer` resolves wildcard and tag ingredients
  and rotated outputs. Deposits keep their freshness and the shelf no longer rots into the
  ledger. A refund never exceeds what was taken. A crate copied with WorldEdit is not a
  second storehouse. An explosion is refused where a pickaxe would be (A13).
- **Herder.** Walks to the animal before culling, one per trip, and culls so each breed keeps
  a male and three females, oldest and surplus males first.
- **Forager.** Never takes loose stones, sticks or bushes a player placed (recorded per
  position in `src/Core/PlayerPlacements.cs`), or anything on claimed land. Leaves rubble
  alone (it is ruin decoration with a block entity). Picks ripe wild fruiting bushes the
  game's own way and never breaks them.
- **Build.** Terraces a slope before the first course (spoil credited, fill paid for),
  clears a felled tree's floating canopy, settles sand and gravel under and in the footprint,
  and gives up an unaffordable waiting site after `Build.WaitingGiveUpDays` (4).
- **Siting and lifecycle.** Plots are capped at need plus one (fields: population divided by
  `PeopleFedPerField` (3), plus one; other kinds by `SparePlotsByKind`), surplus plots rest
  and are reused first, and new plots go on a grid beside plots of their kind. Stale PlotIds
  are swept on load. The unreadable-save copy is stored only when it changes. A refused cairn
  says why once and backs off. The reservation without a storehouse is the storehouse's real
  footprint. `StandableIn` no longer stands villagers on hay, piles or doors. The superflat
  farmer spam was the walk goal: field workers now walk to the square over the target, and
  give-ups back off and log once.
- **Doors.** Villagers open closed doors that are not locked, reinforced or on claimed land,
  the way a player does, and close them behind them. Fence gates stay shut to villagers.
- **Blueprints.** `tools/BlueprintForge` now has a block catalogue read from the game's
  assets (real placed shape, solidity, support, falling) and a gallery
  (`tools/BlueprintForge/catalogue/gallery.html`). The checker refuses a wall, floor or roof of
  anything but a full solid cube. `shelter-norse` had used peat brick, which places as a small
  brick and built floating slabs; its walls are now packed dirt. `docs/vs-engine/` has a page
  on block shapes.

**Balance changes:** crate prices (expected, not measured: plank about 0.33, cobblestone about
4.5, fired brick about 4.5, cloth about 8.25; the server log prints the real ones at start);
the cull is slower; a pasture at one male and three females per breed is never culled;
levelling a slope credits earth and filling costs stone; an unaffordable site goes after 4
days; plot counts are capped.

**Open, needs a decision or a later pass:**
- Rock weighs 1 but a rock block is 2.5 stones; decide which is right.
- `BlockPricer`'s table rung still charges buildings an item's weight, while the crate
  charges its recipe cost (cobblestone about 1 versus 4.5). Making buildings pay recipe cost
  is a big change to construction costs.
- Barrel recipes, alloys and anvil smithing are not modelled in recipe pricing.
- Land claims are respected by the forager and by doors only. Plot siting, quarry, digger and
  lumberjack ignore them.
- The proper walk-goal fix belongs in the pathfinder (accept the goal column within a block
  of the goal Y). Targets with something solid on top can still be unreachable.
- The field cap ignores how many farmers there are, and villagers do not eat yet, so
  `PeopleFedPerField` is a design knob.
- A door left open mid-passage by a restart or chunk unload stays open. Generated houses
  still place doors open; switching them to closed is now possible.
- The herder holds a partial load below 12 items; a full, idle pasture is still released as
  "worked out" after four idle looks.
- `StandableIn` answers the top of a bed in a bed column.
- The forge README lists block changes from the Schematic Bench for Corey to confirm.

**First things to check in game:** `/ff village build shelter-norse` (packed dirt walls, no
floating slabs); close a house door and watch a villager open it and shut it behind them; on
superflat, no "gave up on" spam and a village of six shows at most three fields; read the
server log for the crate's "takes X to draw out" prices; a herder walks up to the sheep it
culls.

---

## Status at 0.17.0

0.17.0 is three passes over 0.16.0, each on its own branch with its own adversarial review,
merged into one tree with one more review of the merge. **None of it has been run in game.**

- **Performance** (`/ff debug perf` prints a timing table, `/ff debug perf reset` zeroes it;
  `Performance.MeasureTiming` in the config turns the timers off). Behaviour-identical by
  intent: per-block-id caches (`src/Core/BlockIdCache.cs`), cached mod systems
  (`src/Core/ModSystemCache.cs`), the pathfinder's door and barrier tests answered from a
  byte array, the clock check before the observer check in every AI task. Proposals that
  would change behaviour and so were not made: an off-thread A*; scanning only a new
  building's footprint instead of the whole claim; utterances sent only to nearby players;
  `MarkDirty(false)` on the storehouse; a smaller crowd scan; saving only changed villages.
- **Compatibility.** See `docs/COMPATIBILITY.md`. The code lists villages judge the world by
  now live in `config/compat.json`, which other mods extend with a JSON patch. Rock that
  worldgen places from `rockstrata.json` counts as natural ground without being listed.
  Modded blocks are not cut on their material alone unless `trustModdedGround` is on. Block
  drops go through `SafeDrops`, so a mod whose `GetDrops` throws does not take a villager
  down. Class registrations are namespaced, and `/ff` is only registered if it is free.
- **Defect hunt.** 27 fixes, nine of them regressions in the first round's fixes that the
  second review caught. The ones that matter most: one bad village record no longer wipes
  every village at the next autosave; generated houses now have their doors open (before
  0.18.0 villagers could not open doors, so every house was unreachable); door hit boxes are refreshed on the
  server for east and west doors; relaying a field actually raises its grade; the tool rack
  no longer mints a duplicate tool every day; a builder who cannot reach a site gives it up
  after `ObstructedGiveUpDays`; quarries and mines only cut natural ground (worked stone,
  plaster and modded decor are left alone); polar villages sit on the snow, not under it.
  **Balance change:** tools are priced by material. A copper pickaxe costs 6 metal (was 8);
  a stone axe costs 4 stone and 2 wood.

**Merge note.** The quarry face test (`CompatLists.IsFaceRock`) and the workings' ground test
take the defect hunt's rule for vanilla blocks (natural ground by code) and the compat pass's
rule for modded ones (vouched for by `compat.json` or the rock strata).

**Found and not fixed at 0.17.0 (all fixed in 0.18.0, see above; kept for the record):**
- **Critical.** The storehouse crate converts materials on the way out. Stone deposited comes
  back as cobblestone, clay as burned brick, one log as 16 planks. A free crafting step, and
  possibly free value. A balance decision.
- **High.** `BlockPricer` prices wildcard and tag ingredients at zero, so linen, planks,
  mudbrick and cob come out too cheap, and rotated outputs never match a recipe.
- **High.** Depositing food in the crate resets its freshness, and the rot shows up as ledger
  withdrawals.
- **High.** The herder culls without walking to the animal and ignores sex.
- **Medium.** The forager takes loose stones a player placed outside a building. `looserubble`
  matches nothing. Wild fruiting bushes (1.22's `fruitingbush-*`) are never picked. Houses on
  slopes keep soil inside them (terracing). A site the village cannot afford waits forever.
  A door a player closes still blocks villagers (Goto should open doors). A villager can keep
  a stale PlotId. Two crates can share a VillageId if copied with WorldEdit.
- **Low.** A refund can exceed its withdrawal by 0.01. The cairn refused on a shoreline says
  nothing, daily. The unreadable-save copy is stored on every load. The 9x9 reservation with
  no storehouse is wider than needed. `StandableIn` can target the top of a hay stack.
- Still open from before: A13, the E11 canopy, falling sand and gravel.

**In-game checks, in order:**
1. `/ff village build shelter-norse` end to end: the builder stands beside the site, lays every
   course, finishes.
2. A hovel turned east or west: walk through the door; the villager reaches the bed and sleeps.
3. A site the builder cannot reach is abandoned after `ObstructedGiveUpDays`, and the next one
   goes somewhere else.
4. At tier 3, relay a field: the farmland grade rises.
5. A field growing but unharvested for days does not turn Exhausted; a dry one may.
6. Found a village and clear the square: the founding wells are dug once it is reaped.
7. On a shoreline the cairn and storehouse do not go into water.
8. A polar village sits on top of the snow.
9. A quarry in winter cuts the snow in the pit and is not given up.
10. A copper pickaxe costs 6 metal, a stone axe 4 stone and 2 wood. A racked tool is not
    duplicated.
11. A lumberjack with no axe forages instead of retiring the woodlot.
12. Back up a world, break one village's record in the save, load: the log names it. After an
    autosave, restore the original: the village is still there.
13. Shoot a villager with an arrow: it reacts to you.
14. Kill a villager in bed: the bed is free straight away.
15. `/ff debug perf` after a few in-game days: nothing should stand out above a millisecond or
    two per call.
16. With another mod that adds rock or soil, a quarry on it still works.

---

## Status at 0.15.0 (read this before the ledger below)

The ledger below was written at 0.14.0. **Most of it is fixed in 0.15.0. None of the fixes
has been run in game.** Each area was fixed on its own branch with its own adversarial
review, then merged into one tree. The integration edits made at merge time had one more
review on top.

**Fixed:**
- A1 to A3, A5 to A8, A11, A12, A14 (economy) and A4, A9, A10 (storehouse).
- All of section B, B1 to B13 and the minor items, after 0.15.0 (commits 55d7697 to
  522435e, not yet in a release). Two adversarial review rounds; the second found a
  regression in the first round's fixes, which is fixed. See **B after 0.15.0** below.
- All of section C, including C-D7 and C-D14.
- All of section D.
- E1 to E3 and E5 to E16. E4 is fixed in `GroundAt`, and siting also refuses a footprint
  that touches an unloaded chunk.

**Still open:**
- **A13.** Explosions bypass the storehouse break refusal. It needs a detonation in game
  to settle.
- **E11 is only partly fixed.** A ridge or a trunk through the roof refuses a site. A short
  tree's canopy can still float, and hillside earth inside a footprint is left for C5.
- **Snow in `Ground.IsStandable`.** A full snow block (`replaceable` 990) is excluded only
  by the `Snow` material test, so ground searches fall through a snowpack to the soil.
  Deleting that test is a one-line change. It is untested, and it also changes irrigation
  and plot siting, so watch snow in game before making it.
- **Known leftovers from the build fixes.** Sand or gravel can pass the read-back and fall
  later. Siting refuses any spot with a tree taller than the house, which may rule out a
  lot of forest. Measure both in game.

**B after 0.15.0, what changed and what is left:**
- **Herder (B1, B2).** A cull now rolls the animal's `harvestable` drops itself. The game's
  `GenerateDrops` cannot be called, because it reads `byPlayer.Entity.Stats` with no null
  check. Owned (`ownedby`), roped (`clothIds`) and name-tagged animals are never culled and
  do not count toward the cap. Hare and rabbit are off the list.
- **Behaviour change worth testing first: a quarry or mine needs a pickaxe.** Before this,
  a bare-handed quarrier on a gravel or soil pit took stone and earth every shift with
  nothing broken or worn. **Decided (Corey): the first pickaxe comes from a small trickle of
  stone and copper bits off the ground.** A quarrier or miner without one never starts the
  workings. It forages loose stones, boulders and loose ore instead (never rubble, which is
  part of ruins), at the forager's priority, until a pickaxe is on the rack. Loose copper is about 2 nuggets at
  0.2 metal, and a copper pickaxe is 6 metal and 2 wood since 0.17.0, so roughly 15 finds. Watch how
  long that takes in play.
- **Known gaps in the bootstrap:** with `GiveTradeToolsOnSpawn` off, no tool is ever made,
  so the trickle has nothing to buy. A miner whose pickaxe is too weak for the rock at its
  face stands idle, because it holds a pickaxe and so does not forage. A stone worker
  holding the wrong tool (a shovel from `/ff give`) forages but never fetches a pickaxe,
  because FetchTool only runs for empty hands.
- **Ore-as-metal, fixed:** the metal pool matched every `ore-` code, so loose coal,
  sulfur, quartz and the rest counted as 1 metal each, five times a copper bit. The pool
  now has an `excludeExact` list of all 16 ungraded ores from
  `worldproperties/block/ore-ungraded.json`. Every ungraded ore in 1.22.7 is non-metal,
  and every metal ore is graded (`ore-{grade}-{ore}-{rock}`), so the exact codes cannot
  catch a metal ore. Checked with a script against every vanilla ore and nugget code.
  These ores are now unclassified: foragers leave them, and the storehouse values them at
  0. Coal is no longer worth anything to a village. If fuel should be a pool, it needs a
  pool of its own.
  - The mine survey now counts only ore that gives the village something. Coal or quartz
    in a seam counts as rock. Without that, a coal-majority seam became the seam ore, its
    first strike gave nothing, and the mine fell back to stone for good.
  - A seam ore that gives nothing now marks the plot for a fresh survey (at most once per
    120 s) instead of keeping the old richness. That recovers saves surveyed before this
    fix.
  - The duplicate `excludeExact: []` key in the metal pool is gone. JSON keeps the last
    key it sees, so a list added above the empty one did nothing.
- A face skipped for any reason other than the tool strikes after about four minutes, so a
  dead face still releases its plot.
- The digger matches whole codes with the hyphen. It now digs natural `rawclay`, including
  fire clay, which it never matched before. It no longer touches clay bricks, shingles,
  peat bricks or flowerpots.
- **Known, left open (all LOW to MED):** a woodlot whose only remaining trees stand near its
  edge is given up as empty, because those trees' canopies cross the boundary; it rests
  and comes back, but the edge ring is never felled. If an axe breaks mid-fell, the stump
  stays and the cut logs are not gathered. Gather's time filter can admit an old item when
  its chunk reloads during the four-tick window. The face's tool test accepts any wearing
  tool, so a knife passes; the rack only hands out pickaxes.

**Balance that moved in 0.15.0 (A3):**
- A planks block costs 1 wood, not 4.
- Native copper nuggets 0.2, not 1.
- Steel 8, not 12.
- Bronze and brass 4, not 6.
- Tin, zinc and bismuth 4, not 3.

**Behaviour that changed, worth knowing before testing:**
- `/ff village day` now runs the same `SimulateDay` as the clock (C-D10).
- A bed must be a real `BlockBed`.
- A removed or abandoned village whose cairn or crate is in an unloaded chunk leaves a
  `Remains` record. That record is settled when the chunk loads.
- A schematic with no `buildings.json` entry is never chosen by a village. Shelters are
  capped at 2 and each hovel variant at 4 per village, a stopgap until the Phase D needs
  model ties housing to beds.
- The higher-tier field irrigation upgrade is on from tier 3 (`FieldIrrigationUpgrade`). Its
  measured numbers are in the farm commit messages.

**The blueprints** are in `assets/foundriesfrontiers/worldgen/schematics/`, generated by
`tools/BlueprintForge`. These changes from the Bench need Corey's confirmation:
- The camplarder is a vanilla crate.
- Roofs are thatch, sod or red clay, never oak roofing, because the remap cannot swap its
  species.
- A few heights and footprints differ from the Bench (hovel-norman-a, hovel-norse-c,
  hovel-woodfolk-b, hovel-emberkin-a, commonsfirepit-woodfolk). The headman's hut for the
  Normans has no cross wing.
- The Bench's sunken fire cannot be built, because a schematic never places below its origin.

---

## What the mod is

A Vintage Story **1.22.7** mod, modid `foundriesfrontiers`, targeting **net10.0**, that adds
autonomous NPC villages which grow without the player doing anything, in the spirit of
Millénaire. Villages forage, farm, quarry, mine, herd and build their way up a six tier
ladder, whether or not anyone is watching.

Version **0.14.0**. Pre-alpha. Phases A and B are done, Phase C's machinery is done, Phase D
has not started.

Villager pathfinding is adapted from **VS Village** by G3rste and contributors (MIT), under
`src/ThirdParty/Pathfinding/`. It is credited in the README and by `/ff credits` in game, and
it must stay credited.

## Where everything lives

| What | Where |
|---|---|
| Repo | `C:\Users\piazz\OneDrive\Desktop\Vintage Story Foundries & Frontiers` |
| GitHub | `https://github.com/SolitarySolomon/foundries-and-frontiers` (owner `SolitarySolomon`) |
| Branch | `main`, currently **1 commit ahead of origin** |
| Game install | `D:\Vintagestory` |
| Game data | `C:\Users\piazz\AppData\Roaming\VintagestoryData` |
| Installed mod | `…\VintagestoryData\Mods\foundriesfrontiers_0.14.0.zip` |
| Blueprint exports | `…\VintagestoryData\WorldEdit\` (**currently empty**) |
| Logs | `…\VintagestoryData\Logs\` |

All three of those folders are usually attached to the session, so they are reachable
directly.

## How to build it

**`refs/` is not in the repo and never will be.** It is gitignored, because the game
assemblies are not redistributable. A fresh clone will not compile until you copy ten DLLs
into `refs/` by hand:

| From | Files |
|---|---|
| `D:\Vintagestory\` | `VintagestoryAPI.dll`, `VintagestoryLib.dll` |
| `D:\Vintagestory\Mods\` | `VSSurvivalMod.dll`, `VSEssentials.dll`, `VSCreativeMod.dll` |
| `D:\Vintagestory\Lib\` | `Newtonsoft.Json.dll`, `protobuf-net.dll`, `0Harmony.dll`, `cairo-sharp.dll`, `SkiaSharp.dll` |

Then `./build.sh`, which builds Release, stages the DLL plus `modinfo.json` plus `assets/`,
and zips it to `dist/foundriesfrontiers_<version>.zip`. Drop that zip in
`VintagestoryData\Mods\` to install.

Two things to know about `build.sh`: it hardcodes `export PATH="/home/claude/.dotnet:$PATH"`,
which was a cloud container path and is wrong for a session running on the desktop, and it
needs `zip`. On Corey's machine dotnet is at `C:\Users\piazz\.dotnet`. Fix the PATH line for
wherever you are rather than assuming it works.

**Those DLLs are also how questions get answered.** Decompile them. Do not reason from method
names, and do not guess at an engine behaviour that can be read.

## git, and the one piece of grit

The repo folder is mounted in a way that **forbids `unlink()`**, so git can create lock files
but never remove them, and a plain `git` call wedges the next one with "File exists".

**Use `bash ~/ffgit.sh <args>` for every git call.** It sweeps `.git/*.lock` before and after.
It still prints an `unable to unlink` warning and still leaves `HEAD.lock` behind on a commit;
the commit succeeds anyway. Clearing the leftover needs file deletion enabled for that folder,
which lapses when the session reconnects. This only applies to a session reaching the folder
through the device bridge. A Claude Code session running natively on the desktop uses plain
`git`.

## How it gets tested

**Claude writes all the code. Corey tests it in game.** That is the whole arrangement and it
shapes everything: nothing can be verified by running it here. Verification is by reading, by
grepping the built artefact, and by adversarial review. A thing that "should work" is a thing
nobody has checked.

In-game testing goes through `/ff`, in `src/Core/DevCommands.cs`. The ones that matter:
`/ff village create|info|list|remove|abandon|scan|day|build|ledger|plot|beds`,
`/ff give`, `/ff make`, `/ff adopt`, `/ff goto`, `/ff debug`, `/ff config reload`,
`/ff credits`. Read that file for the real surface rather than trusting this list.

Be careful with `/ff village day`. It is the debug path Corey reaches for most and it is
broken in two ways that make test results disagree with live behaviour. See **C-D10**.

## Where the code is

61 files under `src/`. The shape:

- **`src/Core/`**: `FoundriesFrontiersMod.cs` (the ModSystem and lifecycle), `FFConfig.cs`,
  `DevCommands.cs`, `DevStats.cs`, `PathfindingSystem.cs`, and **`Ground.cs`**, which is the
  single answer to "where is the ground": `IsStandable`, `IsTerrain`, `InColumn`, `StandableIn`.
  Anything that needs ground height should go through it. Two places still do not; see C-D14.
- **`src/Village/`**: the village record and everything it owns. `VillageRegistry.cs` plus
  five partials: `.Building`, `.Facilities`, `.Plots`, `.Irrigation`, `.Seeds`. Also the
  ledger, the resource table, the storehouse block and GUI, the cairn, `VillagePlot`,
  `VillageSchedule`, `WorldCatalogue`.
- **`src/Entity/`**: `FFVillager.cs`, carry and personality, and 17 AI tasks under
  `AITask/`. `FFTaskBase.cs` and `AiTaskVillagerWork.cs` are the base classes almost every
  job sits on, so a change there touches everything.
- **`src/Build/`**: `BuildingCatalogue.cs`, `VillageBuildSite.cs`, `BlockPricer.cs`,
  `MaterialRemap.cs`.
- **`src/Culture/`**: `CultureConfig.cs`.
- **`src/ThirdParty/Pathfinding/`**: the vendored VS Village A*. Adaptations are commented
  as such. One of them is dead; see D3.

Assets are under `assets/foundriesfrontiers/`: the two block types, the villager entity, the
four cultures (`norman`, `norse`, `emberkin`, `woodfolk`), the shapes, `lang/en.json`, and
**seven config files** under `config/` that hold every threshold in the mod. Nothing is a
magic number compiled in, by design.

**`assets/foundriesfrontiers/worldgen/schematics/` holds nothing but a README.** No part of
the build pipeline has ever run against a real schematic. Every build-pipeline finding in
section E is a read-and-decompile finding, not an observed failure.

## The rules that are not style preferences

Each of these came out of shipping the wrong thing first. `CLAUDE.md` has them in full with
the arguments attached. The ones that decide a design question:

- **The ground belongs to the player.** A village may shape its own plot and nothing beyond
  it. Inside a plot, abstraction is fine. Outside one, a village must not consume what a
  player might want. Five separate defects in this list break this rule and they sort first.
- **Magic in a ledger is cheap. Magic that moves a villager is not.** A number appearing in a
  store is acceptable. A villager teleporting is not. There is no teleport anywhere in the
  mod and it should stay that way.
- **Numbers come from the game, not from us. Never quote a number you did not measure.**
- **Tool gates are load-bearing.** A village that produces material without the tool tier is
  a broken village.
- **A flag that says a job is done is set after the job, never before.** Three defects in this
  list are that exact mistake.
- **Blueprints are authored in oak and granite**, and the mod swaps the species and the rock
  at placement time using vanilla's own `rocktypeRemapGroups` table. Do not author in anything
  else.

And on writing: **deliverables read like a person wrote them, no em dashes, do not sugarcoat.**
If an idea is bad, say it is bad and say why.

## The docs

- **`CLAUDE.md`**: how to work. Read automatically. Authoritative on conventions.
- **`docs/BUILD_ORDER.md`**: the plan, phases A through H, with status markers, audit notes,
  known unknowns, and the bug hunts from 0.7.0 and 0.12.1. Read it for *what next*.
- **`docs/HANDOFF.md`**: this file.
- **`README.md`**: public facing, and **its Status section is stale.** It still says Phase B
  is under way and nobody is producing anything. That was true around 0.4. Worth fixing.
- **`docs/_skinparts_reference.txt`**: dump of the vanilla seraph skin parts.
- The **"Schematic Bench"** artifact holds the blueprint specs and a 63 item test list,
  including nine checks for fixes nobody has ever watched happen.

---

## State of play

- Version **0.14.0**, built, shipped, installed, committed.
- Working tree clean. Head is `d793b75`. **`main` is 1 commit ahead of `origin/main`.**
- Phases A and B done. Phase C's machinery done. Phase D not started.
- No schematics exist yet, so the build pipeline is untested end to end.

### What was lost

A previous session had started fixing the items marked **[STARTED, LOST]** below. That work
was in a cloud container that got replaced and was never committed. It is gone. The designs
are recorded here; the code is not. **Do not assume any of it is in the tree.** The files
affected were `VillageRegistry.Building.cs`, `VillageRegistry.Plots.cs` and
`AiTaskVillagerLumberjack.cs`.

The lesson, worth writing down: commit working fixes before starting the next one.

---

# The bug ledger

## How this sweep was done, and how much to trust it

Five reviewers, one per area, each told to hunt rather than to review a diff. Each was
given the bug-class list from `CLAUDE.md` and told to decompile `refs/*.dll` rather than
reason from method names. Roughly eighty defects came back.

Three qualities of finding, and the difference matters:

- **Verified.** The reviewer decompiled the engine and quoted it. Most of this list.
- **Read-only.** True of the mod's own code by inspection, no engine question involved.
- **Unsettled.** Flagged as such, with the thing that would settle it. Usually needs the
  game's asset JSON, which is readable on Corey's machine under
  `Vintagestory/assets/survival` and was not readable from the session.

Nothing here was observed in game. Corey tests; Claude writes. A finding that says a
player would hit something is a prediction from the code, not a report.

---

## Fix order

Not by severity. By what the house rules in `CLAUDE.md` say matters.

1. **Anything that damages a player's world.** The ground belongs to the player, and five
   separate places break that rule. B3, B4, C-D7, E2, E5.
2. **Anything that makes a system not work at all.** B1 (the herder produces nothing),
   E6 and E7 (a village stops building forever), D1 (a villager sleeps through the night
   holding the AI slot).
3. **Free-resource loops.** A8, B4, C-D2, E10.
4. **Intent reported as outcome.** C-D1, E1, E3, E8, and most of the MED tier.
5. Everything else.

---

## A. The economy

`VillageLedger.cs`, `ResourceTable.cs`, `BlockPricer.cs`, `BlockEntityStorehouse.cs`,
`StorehouseInventory.cs`, `config/resources.json`, `config/buildcosts.json`.

The reviewer traced a full item round trip (villager delivers, pool credits, shelf shows,
player takes it out, player donates it back) for every one of the thirty `forms` entries
the config ships, and the value is flat in all thirty. That part holds up. Pools cannot go
negative. The storehouse GUI cannot be duped by taking faster than the pool decrements or
by closing the dialog mid-transaction, and the reason is that `ItemSlot.Itemstack`'s setter
is a bare field assignment so `RebuildFromLedger` fires no `SlotModified` at all.

### A1. The nutrition fallback defeats every exclude list, including the poisonous mushrooms. HIGH
`ResourceTable.cs:186-189`

```
if (foodFallbackFromNutrition && stack.Collectible.NutritionProps != null)
    return EnumVillageResource.Food;
```

This runs after the fragment rules, so it fires on exactly the items the food rule
refused. `resources.json:33-57` bans twenty named mushrooms plus `excludeExact` `rot` and
`rotten`, and the whole point of an exclude entry is that the item still looks like food.
Every one of them carries `NutritionProps`, which is how a death cap poisons you. So
`Matches` rejects it, the loop falls through all seven pools, and the fallback hands back
`Food` at the default weight of 1.

A forager brings home a stack of death caps and the village is credited with food income.
The ledger files it as measured, which then feeds `DailyFlow` and the fast-forward.

The long comment at `ResourceTable.cs:44-51` about `rot` as a fragment refusing carrots
describes machinery this line walks straight past.

**Unsettled:** whether vanilla `rot` actually has `nutritionProps`. Check
`assets/survival/itemtypes/.../rot.json`. The mushrooms the reviewer was confident about.

### A2. Every crock in the game classifies as stone, not clay. HIGH
`ResourceTable.cs:180-184`, `resources.json:164` and `:233`

`Classify` returns the **first** pool that matches, iterating `VillageResources.All` in
enum order. Longest-match arbitration only exists inside one pool's `Weights`. Stone is
index 2, clay is 3, and stone's match list contains `"rock-"`.

`"crock-burned".Contains("rock-")` is true. Stone wins before clay is consulted, and the
value used is stone's `"rock-"` weight, not the clay `"crock"` weight the author wrote.
Stone's exclude list does not list `crock`.

Two ways out: donate an empty crock and the village is credited building stone for fired
pottery. Worse, `ContainerOf` is reached for a sealed crock of food, so `CreditContainers`
deposits into Stone and logs "kept the crock the meal came in (+1 stone)". A village can
build a wall out of donated pickles.

The reviewer ran the whole shipped table for cross-pool fragment containment. The other
two overlaps (`muddygravel`/`gravel`, `peatbrick`/`peat`) are correctly handled by exclude
entries. `crock` is the one that was missed, and it was missed because `"crock"` and
`"rock-"` do not look related in the config.

### A3. The weights table prices refined goods above their inputs. HIGH
`resources.json:60-66` and `:319-329`. The rule it breaks is written out at
`FFConfig.cs:227-234`.

`MealServingValue` was deliberately pinned at 1, with this reasoning in the config:

> Kept at or below what the ingredients were worth on purpose. At two, a single carrot
> worth one became a one serving meal worth two, and a village with a cook could print
> food by passing it through the crate.

The same argument applies to the weights table and was not applied there. `grain-` is 1,
`flour-` is 1.5, `dough-` 1.5, `bread-` 2. A quern turns one grain into one flour.
`ingot-iron` is 8 and `ingot-steel` is 12, and blister steel is one iron ingot plus carbon.

Tier 0, no tech: the crate hands out grain at 1 apiece, grind it at a quern, donate the
flour back at 1.5. **Plus 0.5 food per grain, unbounded**, and it lands in the ledger as a
measured deposit: `inToday`, `lifetimeIn`, and the history row fast-forward simulates from.
At tier 5 the same loop runs at +4 metal per iron ingot.

Flagged as a defect rather than a balance note because the codebase already decided this
exact thing was a defect once, in `FFConfig.cs`, and the decision was not carried across
to the file that sets the numbers.

### A4. An orphaned storehouse hands out its shelves for free and lies about the village. HIGH
`BlockEntityStorehouse.cs:112-115` and `:226-229`; `VillageRegistry.cs:200-213, 238`

`Abandon` only calls `crate.AbandonWith(...)` when the block entity is loaded, then
unconditionally does `byId.Remove(id)`. On a cold chunk the crate on disk keeps its
`VillageId` and `Abandoned == false`.

When that chunk next loads: `RebuildFromLedger` returns early because `Village` is null,
so the shelves keep whatever the last save wrote. `OnSlotModified` returns for the same
reason, so **nothing is recorded when the player empties the crate.** `GetBlockInfo` still
prints the saved totals, so the hover text reads as a live village with full stores. The
break refusal bails because `Get(crate.VillageId)` is null, so the crate is breakable, and
`OnBlockBroken` runs `Inventory?.Clear()` before discovering there is no village, so
breaking it deletes the contents instead of dropping them.

`Remove` has the same hole. See also C-D2, which is the same bug from the registry side.

### A5. A cooking pot of stew loses the pot. MED
`ResourceTable.cs:256`

```
var empty = new ItemStack(block);
```

`block` is the filled container, so this is a stack of the cooked variant, not of the empty
one. The game already answers this: `BlockCookedContainer` carries
`Attributes["emptiedBlockCode"]` and uses it itself. This guesses from the filled block's
own code instead of reading the one the game provides, which is the numbers-come-from-the-game
rule applied to a code rather than a number.

Harmless for `bowl-meal` by luck. For the clay pot, no fragment in the clay rule matches a
`claypot-*` code, so `ClassifyByCode` returns null, `ContainerOf` returns false, and the
rebuild nulls the slot the pot is in. The pot is deleted with no clay credit and no message,
which is the exact outcome `CreditContainers`' docstring says it exists to stop.

**Unsettled:** the cooked pot's block code. Check `assets/survival/blocktypes/clay/`. The
`emptiedBlockCode` point stands either way.

### A6. `Withdraw` and `CanAfford` report success for a zero or negative amount. MED
`VillageLedger.cs:191` and `:156`

`if (amount <= 0) return true;` moves nothing and answers yes. `Registry.Spend` passes it
through, and `AiTaskVillagerFarmer.cs:202` and `AiTaskVillagerHerder.cs:121` both gate work
on it. `RelayCost` and `FeedCost` are JSON floats: set either to zero and the job runs free
while the code reads as though it paid. `TryPayFor` guards this in one caller
(`VillageRegistry.Building.cs:225`), which shows the author knew; the guard belongs in the
method.

Also worth knowing: `Withdraw`'s `stock[i] < amount` and `CanAfford` are the only float
comparisons in this area with **no epsilon**, while three other places use one, at three
different values (0.01, 0.001, 0.0001). Pools are accumulated float sums, so a crate row
emptied in one action can take the `WithdrawUpTo` branch and log "was short on wood" when
nothing is wrong. The loss is bounded by float error, so this is a spurious alarm rather
than lost value, but it is an alarm whose whole job is to say something is genuinely wrong.

### A7. `BlockPricer`'s report counts calls, not blocks, and its four numbers are in different units. MED
`BlockPricer.cs:93`, `:98`, `:136`, `:263-268`

`CostOf` runs once per block **position** in a schematic. The table pass runs before the
cache checks and never writes to them, so `FromTable++` fires on every instance. `Unpriced++`
fires per instance too, and twice on the first failure. But `FromRecipe`, `FromCode` and
`FromMaterial` increment only on a cache miss, once per distinct block.

So the report reads "priced 4,300 from the storehouse table, 3 from crafting recipes, 0
from the fallback list, 1 from material, 240 not at all". Those are not comparable
quantities, and the docstring invites exactly that comparison. `buildcosts.json:10-13` then
tells the next maintainer to act on it. This is the one place in this area that prints
figures for a human to act on.

### A8. A table price of zero silently skips the whole fallback chain. MED
`BlockPricer.cs:89-95`. `FromTable++` has already fired, `Unpriced` has not, `false` is
returned, so the caller books `plan.Unpriced++` while the pricer says it priced the block.
The block never reaches the recipe, byCode or material rungs and is not cached, so the
dance repeats per instance. Not reachable with the JSON as shipped. One edited weight away,
and the failure is a building quietly becoming free.

### A9. Abandonment reports loot it did not place. MED
`BlockEntityStorehouse.cs:392-402`; `VillageRegistry.cs:205-213`

`AbandonWith` floors `wanted = left / perItem` and fills at most `Columns` (8) slots,
dropping the remainder with no word. `Abandon` builds its report from
`v.Ledger.Get(pool) * fraction`, the number it asked for. A tier-4 town with 10,000 stone
prints "Left in the storehouse: 4000 stone" and the crate holds 512.

Same method: `SampleStack` resolves the tier through `Village?.Tier ?? 0`, and by the time
`AbandonWith` runs the village is on its way out of the registry. Today the ordering
happens to work. It should not rest on that.

### A10 to A14. Lower
- `shownValue` is written and then abandoned by an epsilon early-return that also skips the
  rebuild, so a sub-0.001 stack sits uncredited and is destroyed by the next rebuild.
  `BlockEntityStorehouse.cs:245-248`. Narrow, needs a meal container with a fractional
  serving count.
- `forms` entries are null-checked in `VerifyForms` and nowhere else.
  `ResourceTable.cs:325, 340, 400`. Also `rules[r.Value] = kv.Value` at `:122` stores a
  JSON null, and `Matches(null, code)` then throws inside `Classify`, which has no
  try/catch, taking out every deposit and every block price.
- `Snow`, `Ice`, `Water`, `Lava` are given `"value": 0` on purpose in `buildcosts.json` and
  then counted as "not priced at all", which is the number the file tells the maintainer to
  treat as a signal. `byMaterial` also has no entry for `Air`, `Mantle`, `Fire` or `Meta`,
  and reads as a complete enumeration.
- Explosions bypass the break refusal: it hangs off `api.Event.BreakBlock`, and
  `Block.OnBlockExploded` touches neither that nor the player path. An ore bomb next to a
  storehouse clears the contents and logs a warning saying a break got past the refusal.
  No dupe. **Unsettled:** whether the enqueued `RestoreStorehouse` or the bulk accessor's
  `Commit()` wins. Settle by detonating one and seeing whether the crate comes back.
- `resources.json:116` matches wood on `"log-"` and `"plank-"`, singular with a hyphen,
  which are the **item** codes. A placed `planks-oak-ud` matches nothing and falls through
  to `byMaterial["Wood"] = 1`, which happens to equal the plank weight, so the number is
  right by luck. Also `UnitValue` starts at `bestLen = -1`, so an empty-string weight key
  would override `DefaultWeight` for the whole pool. Settle with `/ff village table`.

---

## B. The producing jobs

`AiTaskVillagerLumberjack/Forager/Herder/Digger/Miner/Quarrier/Workings/Builder/FetchTool/Loiter.cs`

Clean and worth not re-checking: all 27 `EnumTrade` values are in `villager.json`'s trade
variant group, so no task is dead for want of a spawnable trade. The quarry pit cannot grow
past its bounds (proved against `CutDepthAt`'s clamp, including the asymmetric-plot case).
Two workers cannot double a plot's yield (`WorkerCap = 1`). Culling cannot duplicate loot.
The digger cannot dig below the plot floor or outside the plot. FetchTool's central promise
holds: the only paths to a tool in hand are the walk, the dev command, and the config-gated
spawn grant. The builder pays once and cannot strand materials. Loiter releases its slot and
cannot outrank a job.

### B1. The herder's cull destroys the herd and produces nothing. CRITICAL
`AiTaskVillagerHerder.cs:260-277`, consumed at `:241`, kill at `:247`

```
BlockDropItemStack[] drops = animal.Properties?.Drops;
if (drops == null) return;
```

Vintage Story keeps an animal's meat, hide and fat in the **`harvestable` behaviour**, not
in `EntityProperties.Drops`. Decompiled: `EntityBehaviorHarvestable.Initialize` reads
`jsonDrops = typeAttributes["drops"]`, the behaviour's own attribute block, and does not
override `GetDrops`. `EntityProperties.Drops` is the separate top-level entity drops list,
which is why killing a vanilla cow drops nothing until you harvest the carcass.

So for cow, sheep, pig, chicken, goat and bighorn, `Properties.Drops` is null or near
empty, `CarryDropsOf` returns immediately, and then `animal.Die(EnumDespawnReason.Removed)`
runs. `Entity.Die` only spawns drops for `EnumDespawnReason.Death`. The comment at `:243-246`
is correct that `Removed` does not duplicate loot. There is no first copy either. The animal
is deleted outright.

Then it logs "culled N from a herd of M" and calls `NotePlotWorked`, crediting the pasture
with lifetime yield and clearing its quiet stamp.

Net effect: the herder is a food sink. The village spends `FeedCost = 3` per trough fill
growing animals it then deletes for nothing, and the log reports a successful cull.

`CarryDropsOf` also never calls `Entity.GetDrops`, which does consult behaviours, so even a
modded animal that supplies drops through a behaviour is missed.

**Settle it:** log `animal.Properties?.Drops?.Length` immediately before `:262` on a vanilla
`cow-highland-*`. The reviewer expects null.

**The fix needs an API decision that was not settled before the session ended.** The
candidate is `EntityBehaviorHarvestable`: call its harvest path to populate its inventory,
take the stacks, then remove the carcass without a second copy. Decompile
`EntityBehaviorHarvestable` (VSSurvivalMod) for the public surface before writing it, and
get the exact signature of whatever populates the inventory and whether it tolerates a null
`IPlayer` server-side. Do not write this one from memory.

### B2. The herder culls with no ownership check of any kind. CRITICAL
`AiTaskVillagerHerder.cs:279-290`, used as the filter at `:227`

The entire test is "not a player, not an FFVillager, and the code starts with chicken,
sheep, pig, goat, cow, bighorn, hare or rabbit". It does not look at
`WatchedAttributes.GetTreeAttribute("ownedby")`, which is the game's own ownership marker
read by `EntityBehaviorOwnable.verifyOwnership`. It does not look at
`EntityBehaviorRopeTieable` for a leashed animal. It does not look at a name tag or a
domestication count.

`plot.Contains(e.Pos.AsBlockPos)` is the only bound, and a pasture plot is auto-sited by the
village on ground the player never consented to. VS animals wander, so a pasture next to a
player's pen collects strays, and a player who fences animals on ground a village later
claims loses them.

The deletion is silent in the worst way: `Die(Removed)` skips
`Api.Event.TriggerEntityDeath`, so no death event, no corpse, no drops. The player's cow
stops existing and only an `[F&F]` line in the server log records it.

Secondary: `hare` and `rabbit` are wild animals, counted toward the cap and deleted.

Fix needs the exact ownership accessors. Decompile `EntityBehaviorOwnable` and friends
first. Until then the conservative version is to refuse any animal carrying an `ownedby`
tree at all.

### B3. The lumberjack fells outside its own plot and pockets the player's dropped items. HIGH
`AiTaskVillagerLumberjack.cs:108` and `:190-196`

Felling goes through `ItemAxe.OnBlockBrokenWith`. Decompiled `ItemAxe.FindTree`: the flood
fill walks the 26-neighbourhood with the only spatial test being a cone that widens with
height (`num - 1f >= num3 * num2`, horizontal reach under `2*dy + 1`), capped at 2500 blocks,
spreading through any block sharing the same `treeFellingGroupCode`. Nothing in `FindTree`,
in `OnBlockBrokenWith` or in the task bounds it to the plot.

`IsTarget` only checks that the base of the trunk is a grown log, and the base scan only
guarantees that base is inside the plot. So a trunk on the boundary of a 17x17 woodlot takes
its canopy, and any adjacent same-species tree inside the cone, down with it. Ten or more
blocks outside the plot for a mature oak.

Then `Gather` sweeps a **7 block radius in all axes** around the stump with the filter
`e is EntityItem` and nothing else. No origin check, no pickup delay, no ownership. It picks
up anything a player dropped within 7 blocks of a stump, and any out-of-plot timber the fell
produced.

**[STARTED, LOST]** The designed fix, which needs redoing:
- `IsTarget` refuses a trunk within 3 blocks of the plot edge, so the engine's spread stays
  inside. The margin is a judgement, not a measurement, and the comment should say so.
- `Gather` skips any `EntityItem` outside `Plot`.

### B4. The quarry and the mine gate the tool on one block and take the material from another. HIGH
`AiTaskVillagerWorkings.cs:258`, with `FaceMaterial` at `:394-411`

The only tier gate on the produce path is `ToolIsGoodEnough(FaceMaterial(face), face)`.
`FaceMaterial` returns **the block below the worker's feet** if it is anything non-air and
non-liquid, and only falls through to the walls if the floor is air.

The yield does not come from that block. The quarrier uses `FaceRock(face)`, which prefers
rock: floor first if it is rock, then the four horizontal walls, then gravel. The miner uses
`plot.SeamOre`, an ore block whose own `RequiredMiningTier` is **never asked anywhere in the
mod**.

The free-stone hole, which is exactly the one `AiTaskVillagerWorkings.cs:82-88` claims to
have closed:

1. A quarry plot with 3 or more blocks of soil over rock.
2. A **bare-handed** quarrier can legally cut the whole pit, because soil, sand and gravel
   are tier 0.
3. `FaceIsOpen` passes, it is a genuine hole.
4. The gate reads `FaceMaterial`, gets the gravel floor, `GetRequiredMiningTier` 0, passes.
5. `FaceRock` finds granite in a side wall at face height and returns it.
6. `SampleDropOf(granite)` yields `stone-granite` times `QuarryStonePerTurn`.
7. `WearTool()` is a no-op, because `AiTaskVillagerWork.cs:799-800` returns immediately when
   the hand is empty.

Stone, forever, with no pickaxe, no block broken and nothing worn.

The mine is worse because it is a tier gap rather than a nothing gap: a miner with a stone
pickaxe standing on a granite floor passes the gate and produces whatever `plot.SeamOre` is,
including ores the game gates at tier 3 or 4.

Fix: gate on the block the yield actually comes from, and make `WearTool` a real cost. See
B5 for the second half.

### B5. The digger and the forager produce material and never wear a tool. MED-HIGH
`AiTaskVillagerDigger.cs:79`, `AiTaskVillagerForager.cs:104`

Both produce through `BreakAndCarry` (`AiTaskVillagerWork.cs:985-1026`), which calls neither
`ToolIsGoodEnough` nor `WearTool`. Grep the mod: `WearTool` is called from exactly two
places, both in `AiTaskVillagerWorkings.cs`.

The digger runs on the Builder trade and feeds the earth pool, which is what cob houses are
made of. The forager feeds stone from loose stones and metal from loose ores. Both are
material production and both are covered by the house rule.

The tier half does not bite today only because every block on both lists is tier 0. That is
luck. `BreakAndCarry` has no gate at all, so the first person to add a rock or ore prefix to
either `IsTarget` opens a free-material hole with no warning. The wear half bites now: a
village's shovels and knives are immortal, so the tool economy is decoration for the two
jobs that run all day.

### B6 to B9. The lumberjack's bookkeeping. MED
- **`gathering` and `lastStump` survive a task restart.** `:61-62`, nothing resets them, and
  a lumberjack is interrupted constantly (react 1.95, sleep 1.8, fetchtool 1.78 all outrank
  1.7). On the next run the villager walks to a **new** tree, spends four ticks gathering
  round the **old** stump, is credited for each, and then has the new tree blacklisted for
  45 seconds because the last tick found nothing. The tree was never felled and nobody comes
  back. **[STARTED, LOST]**: reset both in `OnStart`.
- **Replanting is gated on whether the last gather tick found loot.** `:88` and `:128-131`.
  `AfterWork` only runs when `Work` returned true and refuses while `gathering > 0`, so the
  sapling is planted on exactly one call, and that call's return value is purely whether
  there were still items on the ground. The common case for a big tree is that the hands
  filled up earlier, so `Gather` returns 0 and no sapling is planted, with no log line. The
  only other path is `OnNothingToDo`, which fires after the woodlot is already felled out.
  Also `SaplingsPerTree = 2` but `AfterWork` plants at most one and discards the second, so
  the configured number is half fiction. **Suggested fix:** plant on the stump immediately
  after the fell, in `Work`, and stop hanging it off `AfterWork`.
- **Gather ticks credit work that did not happen.** `:88`, `|| gathering > 0`. One tree is
  booked as five units of yield, so `plot.LifetimeYield` runs about 5x high, and each call
  clears `QuietUntilTotalDays`, so a woodlot can never be rested while a lumberjack stands
  in it doing nothing. **[STARTED, LOST]**: drop the `|| gathering > 0`. Note this interacts
  with the replant fix above, because a false return skips `AfterWork`; do them together.

### B10. "My pickaxe is too crude" is recorded as "this ground is worked out". MED
`AiTaskVillagerWorkings.cs:131-140` returns null from `FindWork` when nothing is cuttable
and the face will not open. The base treats that as an honest empty scan, strikes, and after
4 strikes calls `NotePlotEmpty` and `ReleasePlot`. `Regrows(kind)` does not include Quarry
or MineHead, so the plot is set `Exhausted` **permanently** and logged as "worked out".

A village whose smith has only reached stone pickaxes sites a quarry, digs the topsoil off,
cannot cut the rock, retires the plot, sites another somewhere else, and repeats. Each cycle
leaves a permanent hole in the player's landscape for no stone, and the honest reason is in
a notification throttled to once per 120 seconds that says something different.

### B11 to B13. Lower
- The forager's berry pick returns true after taking the berries even when the empty variant
  does not resolve, leaving the bush ripe. `AiTaskVillagerForager.cs:128-137`. Vanilla is
  safe; a modded bush with a different variant scheme is an unbounded free-berry tap at one
  block with no log line.
- The digger digs up to 8 blocks above its own reach and `continue`s past air gaps instead of
  stopping, so a floating diggable block becomes `top` and the column comes down out of
  order, which is what the top-down rule exists to prevent. `:76` and `:93-108`.
- `IsCuttable` accepts `EnumBlockMaterial.Plant` and `Soil` as "ground the workings are
  shaping", and `Plant` is crops while `Soil` is cob. `AiTaskVillagerWorkings.cs:366-373`.
  **Unsettled:** reachable only if plot siting lets a quarry land on player-placed blocks,
  which it did; see C-D7.
- Minor, not counted: `Block.BlockEntityBehaviors` is never null so the first half of the
  digger's guard at `:60` is always true; `AiTaskVillagerForager.cs:124` deletes the
  remainder of a partial drop where `BreakAndCarry` spawns it; the forager's `tallgrass`
  branch is dead because `ToRandomItemstackForPlayer` returns null for a knife-gated drop
  with a null player; the lumberjack returns true unconditionally after the axe swing even
  when `ItemAxe` refused the block.

---

## C. The village lifecycle

`VillageRegistry.cs`, `.Facilities.cs`, `.Plots.cs`, `Village.cs`, `VillagePlot.cs`,
`VillageSchedule.cs`, `CultureConfig.cs`, `FFConfig.cs`.

Engine facts the reviewer decompiled, worth keeping: **`SetBlock` into an unloaded chunk is
a silent no-op** and `GetBlockId` answers air, which is the root of C1 and C2.
`WalkBlocks` skips missing chunks and never loads them. `BlockBed.OnBlockRemoved` removes
the other half with a raw `SetBlock(0, headPos)`, firing no break event, which is C4.

Clean: every tier-indexed array in this area is guarded against null, empty and
out-of-range, and no `Math.Clamp(0, 0, -1)` is reachable. `SetTier` reports the tier it
reached, not the one it was asked for. Beds in unloaded chunks are kept, correctly and for
the documented reason, and are not double-counted on a rescan. Plot siting stays inside the
claim and has no divide-by-zero. Culture loading is the best-handled area in the sweep
(missing field, explicit null, empty array, unparseable file, duplicate code and zero
cultures are all handled), except C17. All four chunk-coordinate conversions use `>> 5` and
`& 31`. `TryMakeTool` is all-three-or-none and correct. `VillageLedger.Refund` cannot double
against one spend from this area's callers.

### C-D1. A village that repairs its cairn or storehouse in an unloaded chunk is charged, reports success, and gets nothing. CRITICAL
`VillageRegistry.cs:664-707` (`RepairMarkers`), `:1072-1106` (`PlaceMarker`),
`:1192-1251` (`PlaceStorehouse`)

`RepairMarkers` runs once per simulated day for **every** village, loaded or not. Against an
unloaded chunk, `PlaceMarker`:

- `:1087` the "climb until free" loop sees air, runs zero times.
- `:1091` the "descend while free" loop sees air all the way, runs the full 8, landing the
  marker at `CentreY - 8`.
- `:1093` `SetBlock` is a no-op.
- `:1095` `GetBlockEntity` is null, so the cairn's `VillageId` is never written.
- `:1101-1105` `MarkerX/Y/Z` are set to the bogus position, `HasMarker = true`, and a
  non-null `pos` is returned.

`RepairMarkers` sees non-null, keeps the 8 stone it spent, and logs "put its stones back up
for 8 stone". No cairn exists, and `HasMarker` is now true forever so the repair never
retries. `PlaceStorehouse` is the same shape and worse: the block entity never gets a
`VillageId`, so the break refusal fails open on that crate and the restore-on-break net
never fires, and `StorehousePos` sends every hauler to a point 8 blocks underground.

Break a village's cairn (it has no protection at all, see C19), walk away until the chunk
unloads, wait a day.

`VillageRegistry.Irrigation.cs:88-119` is the correct treatment of this problem and is the
model to copy. `EnsureFoundingSeed` and `EnsureMaterials` also get it right.

### C-D2. `Remove` and `Abandon` on an unloaded village report success and leave everything behind. CRITICAL
`VillageRegistry.cs:191-243`, `:252-272`, `:1285-1297`, `:1316-1327`

Every cleanup step is guarded by `GetBlockEntity(pos) is X`, which is null for a cold chunk.
So `ClearStorehouse` skips the clear and the `SetBlock(0, pos)` and then sets
`HasStorehouse = false` on a record about to be deleted, and `Remove` deletes the record and
logs "Removed village".

`/ff village remove <id>` on a village you are not standing in leaves a real cairn and a
real, full storehouse crate in the world, both carrying the dead village's id. `Get(id)` is
now null, so the break refusal fails open and the crate is freely lootable with no debit
anywhere. See A4 for the same bug from the storehouse side.

`Abandon` additionally lies: `left` is only built inside the loaded branch, so it prints
"Its storehouse is empty" while the ledger is full and the untouched crate holds what it
last synced at 100%, not the intended `RuinLootFraction` of 0.4. The cairn never gets its
`RuinedName`, so the grave marker the feature exists for does not appear.

Neither method has any way to say "I could not see the ground, so I did not do half of this."

### C-D3. `DaysAtCurrentTier` counts unwatched days; the ledger deliberately does not. CRITICAL
`VillageRegistry.cs:596-597`

```
v.Ledger.RollDay(measurable && caughtUp == 0);
v.DaysAtCurrentTier++;
```

The `RollDay` argument is the careful part, and the comment above it explains why inventing
unobserved days is wrong. The next line increments `DaysAtCurrentTier` on every one of those
invented days. `Village.cs:96-99` says that field exists so tier gates require a condition to
hold for a stretch rather than one lucky morning.

A village unloaded for a season is caught up in one tick and gains about 100 days at tier.
When the tier gates land in Phase D, a village nobody has visited will satisfy the
time-at-tier condition faster than one being played next to. Same invented-rate failure the
ledger goes to great lengths to prevent, in a different variable. `ForceDay:722` does it too.

### C-D4. Breaking a bed from the foot end leaves a permanently owned phantom bed. HIGH
`VillageRegistry.Facilities.cs:87-104` and `:255-291`

`Recognise` deliberately returns false for the non-head half. `BlockBed.OnBlockRemoved`
removes the other half with a raw `SetBlock`, which fires no `DidBreakBlock`. So breaking the
feet half: `NoticeBlockChanged(feetPos)` finds no facility there and `Recognise(air)` is
false, so neither branch runs, and the head's `VillageFacility` and POI survive with
`OwnerEntityId` intact. `AssignBeds` never frees it because the owner is still on
`MemberIds`. It keeps counting in `CountOf` and in whatever gates population growth, and the
sleep task walks to an empty square. Cleaned up only by a full `ScanFacilities`, which
happens on founding, on a tier change, and on `/ff village scan`.

Same shape for any destruction that does not go through a player break: explosions, another
mod's `SetBlock`, WorldEdit.

### C-D5. The facility scan band and the claim band disagree, so some beds are created by one path and deleted by the other. HIGH
`VillageRegistry.Facilities.cs:174-175` vs `Village.cs:240-249`

Scan box is `CentreY - 10` to `CentreY + 20`. `Village.Contains`, which `NoticeBlockChanged`
uses, spans `CentreY - 24` to `CentreY + 40`. A bed at CentreY+25, meaning any second storey
on ground above the cairn, is registered incrementally and then dropped by the next
`ScanFacilities` because its chunk is loaded but its Y is out of the walk. It disappears from
the village on the next tier bump and its owner is unhoused with no log line. Same for
cellars at CentreY-24 to -11, which is what `FacilityScanDown`'s own comment says it exists
for.

### C-D6. Two villages can hold overlapping claims with the shipped defaults, and the config comment says they cannot. HIGH
`VillageRegistry.cs:144-154`, `FFConfig.cs:194` and `:202-206`

`Create` refuses a site closer than `MinBlocksBetweenCentres` (220) measured as **Euclidean**
distance. The claim is a **square** of up to 96. Two centres on a diagonal at exactly 220
apart are 155.56 apart per axis.

| pair | combined radius | overlap per axis |
|---|---|---|
| T5 + T5 | 192 | **36.4 blocks** |
| T4 + T5 | 170 | **14.4 blocks** |
| T4 + T4 | 148 | clear |

`FFConfig.cs:202-205` states "Big enough that even a pair of tier 6 claims cannot overlap."
That is an unmeasured assertion and it is false.

In the shared region: both villages can site plots on the same ground, because `Overlapping`
only scans one village's own plots. Both `ScanFacilities` walks cover it, so **the same bed
becomes a facility in two villages' lists with two different owners**, registered as two
POIs at one position. And `NoticeBlockChanged` uses `VillageAt`, which returns only the
nearer centre, so a bed broken there is dropped from one list and left as a phantom in the
other.

`MinBlocksBetweenCentres` and `ClaimRadiusByTier` are both player-editable with no
cross-validation.

### C-D7. Plot siting has no guard against anything a player built. HIGH
`VillageRegistry.Plots.cs:430-470` and `:478-528`

`FindSite` rejects the town square, this village's own plots, its own cairn and storehouse,
and its own build sites. That is the whole list. `ScoreSite` only asks whether the ground is
flat, dry and real.

A player's cobbled courtyard, stone road or plank floor passes `Ground.IsStandable`, scores
`usable = true` with a perfect flatness term, and therefore **beats** lumpy natural ground.
Nothing checks for block entities, for ownership, or for blocks that are not worldgen
terrain. `Ground.IsTerrain` exists and does exactly that test, and siting does not use it.

Build a flat 20x20 paved yard 30 blocks from a cairn and a terrace or field gets sited on it.
From then on the village believes it may reshape it.

**[STARTED, LOST]** The designed fix: an `IsUntouched(ba, x, y, z)` helper called per sampled
column in `ScoreSite`, refusing the whole candidate (not merely scoring it down) when the
surface is not `Ground.IsTerrain`, when anything in the two blocks above is not air, liquid,
growth or a grown trunk, or when any of the three carries a block entity.

### C-D8. `MemberIds` is never reconciled, so a dead-but-rostered villager locks a bed and a plot slot forever. HIGH
`VillageRegistry.cs:372-395`, `Facilities.cs:367-371`, `Plots.cs:411-419`

`MemberIds` only shrinks in `OnEntityDespawn`, and only for reasons other than
Unload/OutOfRange/Disconnect. Anything else that removes a villager (a crash before save, an
admin removal, an entity lost with its chunk, a kill while the server was down) leaves the id
on the roster permanently. There is no load-time or periodic reconciliation.

Two places treat "on the roster" as "alive". `AssignBeds` frees a bed only when the owner is
**not** in `MemberIds`, so a ghost keeps its bed forever and `FreeCountOf` reports a village
as fully housed when it is not. `AgePlots` explicitly keeps a worker id when `MemberIds`
contains it, commented "just unloaded", so a ghost occupies a plot's worker slot forever;
with caps of 1 to 3, two or three ghosts make a plot permanently full, `ClaimPlot` sites a
replacement, and the village burns its plot budget on plots staffed by nobody.

`Population(villageId)` prints this roster as the village's population.

Also `OnEntityDespawn:384` does `reason?.Reason ?? EnumDespawnReason.Death`, so a null reason
is filed as a death and bumps `VillagersDied`. A null reason is "we do not know".

### C-D9 to C-D15. Medium
- The catch-up cap warning computes its number after the loop already moved the counter, so
  a village 1000 days behind reports "was 600 days behind", and one exactly 400 behind
  reports "was 0 days behind and only 400 were caught up". `:615-621`. Capture the deficit
  before the loop.
- **The day clock stops silently for any village whose `LastSimulatedDay` is ahead of the
  calendar.** `:569, 587`. Two ways in: `/time` backwards, and `ForceDay:723` which does
  `+= 1` with no bound, so `/ff village day` five times pushes the village five days into
  the future and the real clock does nothing for five days. Meanwhile `AgePlots` and
  `IsQuiet` read the live calendar, so every quiet stamp from the old future stays quiet and
  `now - LastWorkedTotalDays` goes negative so nothing ever exhausts. This is the debug path
  Corey will use most. `ForceDay` also omits `AssignBeds` and does the day's work before
  `RollDay` where `OnDayCheck` does it after, so test results will not match live behaviour.
- Load-time reconciliation normalises `MemberIds`, `Ledger`, `Standing` and `Facilities` and
  skips `Plots`, `BuildSites`, `SeedStock`, `ToolRack`, `ViableSeeds` and
  `VillagePlot.WorkerIds`. `:1390-1401`. The unguarded ones are dereferenced without a null
  check in three places, so an explicit null in a save takes out world load rather than
  degrading. `CultureConfig.cs:209-214` writes out exactly this reasoning for culture files
  and it was not applied here. Either normalise all of them or none.
- `ScanFacilities` keeps facilities outside the claim: the `kept` test is only "is the chunk
  loaded". A tier demotion shrinks the claim from 96 to 58 in one step and strands
  facilities in the surrendered ring, which stay registered as POIs forever because the only
  cleanup is a scan whose box no longer reaches them. `Facilities.cs:162-170`.
- `ScanFacilities` is a synchronous **1,154,719**-position walk at tier 5, with one string
  allocation per block (`block?.Code?.Path?.ToLowerInvariant()`) plus a walk of a 28-entry
  dictionary with a `Contains` each, on the main thread inside `SetTier`. The file's comment
  accounts for the block count and not the per-block cost.
- Raw `GetTerrainMapheightAt` in two places. `Plots.cs:604-623` `GroundAt` is a **second,
  independent implementation** of `Ground.InColumn` with three behavioural differences: it
  never climbs, so on filled or built-up ground it returns the buried hint; its downward walk
  is unbounded to y=1 and `ScoreSite` calls it about 25 times per candidate across 60
  candidates; and **it falls back to the hint when it finds nothing** where `InColumn`
  returns -1 meaning do not guess. That last one defeats the guard at `PlacePlot:111-118`
  whose comment says a floor of zero means the chunk is not loaded and must be refused. This
  is also the root of E4. `VillageRegistry.cs:546-548` is the cosmetic second case.
- `stubbornWells` is keyed by plot id, which is unique per village and not globally, so two
  villages' plot #1 share a counter and the warning names the wrong village. Never removed
  on `RemovePlot` or village removal. `Irrigation.cs:35, 107-116`. Same shape, slower:
  `surveyRetryDay` and `surveyRetryAttempt` are never cleaned on removal.

### C-D16 to C-D22. Low
- A village named by the fallback gets the wrong number, because object initialiser members
  run in source order so `Id = nextId++` has already incremented when `PickName` reads
  `nextId`. Village #5 is called "Settlement 6". `:156-160`, `:291`.
- `Create` falls back to `CultureSystem.DefaultCulture` without checking it exists, and
  `CultureConfig.cs:200` lets a file override its own code with **no log line at all**. If
  `norman.json` declares `"code": "normans"`, every village founded from then on carries a
  culture code that resolves to null everywhere, with no refusal and no warning.
- A null section in the player's config file takes out world load: `Load` catches
  deserialisation errors, but `"Village": null` deserialises fine and the first access NREs
  outside the try. `FFConfig.cs:548-573`. The array-level guards are all careful; the sections
  are not.
- The break refusal fails open if the block entity is not a storehouse, if `VillageId == 0`,
  or if `Get(VillageId)` is null, which are exactly the states C-D1 produces. The cairn has
  no refusal at all.
- `NoticeBlockChanged` does nothing when one facility is replaced by a different one in a
  single placement, because both branches require `existing` and `isFacility` to disagree.
- `OnNewDay` has no subscribers anywhere, and its comment says the ledger is the only
  listener. The village-list copy guards against a handler founding or removing a village,
  but if a handler removes the village currently being caught up, the loop carries on rolling
  days on a deleted record and `RepairMarkers` will place a cairn for it.
- `Remove` and `Abandon` release members with `VillageId = 0` but never `ClearPlot()`, where
  `RemovePlot` does bother to, so the two paths disagree.

### Unsettled in this area
- **`Recognise`'s bed-half test depends on the vanilla bed's variant group being named
  `"part"`.** `Facilities.cs:96`. If it is named anything else, `TryGetValue` fails, the `if`
  does not return false, and **every bed counts twice**, which is the exact bug the comment
  above it says was fixed. Settle it: grep
  `Vintagestory/assets/survival/blocktypes/wood/bed.json` for `variantgroups` and confirm one
  group has `"code": "part"`.
- **Whether `config/facilities.json`'s fragments are meant to claim player property.**
  `"bed": 1` matches any block whose path contains `bed`, so a player's own bed inside a
  claim becomes a village facility and is handed to a villager. Likewise `barrel`, `firepit`,
  `quern`, `claypot` and `shelf` (which also matches `bookshelf`). Nothing in the design notes
  says either way. If it is not intended, the fix belongs in `Recognise`, not the JSON.

---

## D. The villager and how it moves

`FFVillager.cs`, `FFTaskBase.cs`, the Goto/Sleep/Wander/ReturnHome/React tasks,
`BehaviorVillagerChatter.cs`, `VillagerPersonality.cs`, `PathfindingSystem.cs`, `Ground.cs`,
`src/ThirdParty/Pathfinding/*`, `villager.json`.

Clean, and worth not re-checking: **there is no teleport, no `Pos` write and no recovery hop
anywhere in this area.** The upstream project's hop is genuinely gone, not merely disabled;
`DevStats.RecoveryTeleports` is declared and never bumped. The only involuntary motion is the
engine's bed-unmount teleport, bounded to one adjacent block (see D2). **No item can reach a
hand without the journey**: every write goes through `SetHand`, and every caller is gated on
standing at the source. The hand slots are created before use, so that bug class is fixed.
`TryCarry` reports outcome, not intent. Personality is rolled once and stamped, and a broken
config stays fixable rather than being baked in. Chatter cannot deadlock or run away and its
clock is correctly derived from real time. Every exit in Goto, Wander, React and ReturnHome
stands down properly. `villager.json`'s wiring is complete in both directions: all 16 task
codes resolve and every registered task appears.

### D1. Sleep: reaching a bed it cannot use holds the AI slot until dawn, doing nothing, at about 30 Hz. HIGH
`AiTaskVillagerSleep.cs:104-108`, with `TryGetIntoBed` at `:139-169`

```
if (distSq <= arrival * arrival)
{
    TryGetIntoBed();
    return true;          // unconditional
}
double now = ...;
if (now > gaveUpChasingAt) { ... return false; }   // only reachable in the ELSE branch
```

The 120 second timeout is only consulted when the villager is **further** than
`BedArrivalBlocks` (1.8) from the bed. Once standing at it there is no timeout and no exit.
`TryGetIntoBed` returns silently on every failure (`bed == null`, `AnyMounted()`,
`CanMount`/`TryMount` false) and `OnTick` returns true regardless. `ShouldRun` stays true
until the phase flips, so the task holds slot 0 from arrival until 06:00.

`ffsleep` is 1.8 in slot 0, so this also blocks the tether (1.6), every job (1.7), the
builder (1.75) and fetchtool (1.78) all night. Only `ffreact` (1.95) can break in.

A player breaks a bed at 21:30 while its owner walks to it. Same outcome if another villager
got there first, or if the bed's chunk is not loaded. Secondary cost: `TryGetIntoBed` runs
every tick in that state, up to 5 block-entity lookups, so twenty stuck villagers is about
3,000 lookups per second all night.

The walled-in case is handled correctly, because that one never gets within 1.8 blocks.

### D2. Sleep: a temporal storm produces a 5 Hz mount/unmount/teleport loop. HIGH
`AiTaskVillagerSleep.cs:87` and `:104-108`

`VillageSchedule.PhaseFor` returns `Shelter` during a storm, so `ShouldRun` is true. The
villager mounts. `BlockEntityBed.RestPlayer` runs on a 200 ms listener and calls
`TryUnmount()` when storm sleeping is off and `StormStrength > 0`. `DidUnmount` then calls
`TeleportTo` onto a free adjacent block and marks the block entity dirty.

Line 87 notices the unmount but nothing remembers it, so the next tick re-mounts. Cycle
repeats at 200 ms per villager for the whole storm: a visible one-block jump plus a
block-entity sync packet five times a second. Twenty villagers is about 100 teleports and
100 syncs per second.

The comment at `:82-86` claims this is handled. It is detected. Handling it means not
re-mounting.

### D3. The pathfinder's crowd policy is entirely dead code. HIGH
`PathfindingSystem.cs:24` to `VillagerPathfind.cs:22-23` to `VillagerAStarNew.cs:74, 158`

`owner` is never assigned anywhere in the mod. So `RefreshOccupiedCells` returns on its
second line every time, `occupiedCells` is always null, and the check at `:303` never fires.
Everything built on it is unreachable: the whole `IPathCrowdPolicy` file,
`FFVillager.IgnoreCrowding`, `IgnoreCrowdOnce`, and the `e is EntityPlayer || e is FFVillager`
filter that the adaptation comment specifically calls out as the change from upstream.

Villagers path through each other and through the player. `repulseagents` pushes them apart
physically, so what you see is shoving through doorways rather than overlapping.

The design problem behind it: the pathfinder is a **single shared instance** for the server,
and `owner`/`occupiedCells` are per-instance. The adaptation ported per-entity state onto a
shared object, so there is no correct value to assign. Fixing this properly means passing the
owner per call, not setting a field.

### D4. Unreachable goals cost a full 12,000-expansion synchronous A* on the tick thread, and the retry loops drive it repeatedly. HIGH
`VillagerAStarNew.cs:91-150`, `VillagerPathfind.cs:33-34`, plus the retry loops in
ReturnHome, Sleep and Goto

The A* is bounded only by `searchDepth` (12,000 expansions). **No spatial bound at all**: no
box around start and goal, no cap on `hCost`, no bail when the frontier stops improving.
`Cardinal.ALL` is 8-way, so 12,000 expansions generate up to 96,000 node and `BlockPos`
allocations, each running `traversable()` with up to 4 collision probes and several
`GetBlock` reads. Order of 10^5 to 10^6 block reads per **failed** path, synchronously from
`AiTaskVillagerGoto.OnStart` inside `StartNewTasks`. Raising the cap from 5,000 to 12,000
more than doubled the worst case, and the worst case is the failure case; a success returns
early.

The unreachable case is a loop, not a rarity. Villager 300 blocks out over water: water
deeper than 2 is impassable and unloaded chunks read as air and are impassable the same way,
so `FindPath` exhausts all 12,000 and returns null. `ReturnHome` then re-orders every 4
seconds for 90, which is about **23 full searches per cycle**, each with a log notification.
The 120 second stand-down does hold, and then it starts over, forever, as long as a player
is near enough to keep the entity active.

Two things make the stand-down leakier than it looks:
- `ffwander` punches through it. `PickSomewhereToGo` anchors to the village centre regardless
  of how far away the villager is, so during the stand-down it issues a stroll order 300
  blocks across the map every 6 to 22 seconds. Only bites in multiplayer, because single
  player needs the village chunks loaded.
- **The staged recovery does nothing in the case it was written for.** `PartWayHome` takes
  the midpoint and calls `Ground.StandableIn`, which over open water returns -1, so it falls
  back to `village.Centre`: the same unreachable target.

### D5. The attack swing animation never plays. MED
`AiTaskVillagerReact.cs:103` calls `StartAnimation("hit")`. `villager.json:303` declares
`{ code: "hurt", animation: "hit", ... }`. Decompiled `AnimationManager.StartAnimation(string)`
looks the string up in `AnimationsByMetaCode`, which is keyed by **`code`**, and returns
false on a miss. So the string should be `"hurt"`.

A bold villager fighting back stands perfectly still and deals damage out of thin air every
1.5 seconds. The same call appears at `AiTaskVillagerBuilder.cs:164` and
`AiTaskVillagerWork.cs:1091`, so it is the same one-line miss in three places.

### D6. `villager.json`'s task list is not in priority order, so `ffwander` runs its side-effectful `OnStart` and is cancelled in the same tick. MED
`villager.json:333-452`; `AiTaskVillagerWander.cs:47-61, 77-81`

`StartNewTasks` iterates in JSON order and re-reads the slot each iteration. **The winner is
always correct**, which the reviewer verified: a task started earlier is either the maximum
or gets beaten by a later one, and the six jobs at equal 1.7 cannot preempt each other
because the comparison is strict. But the losers listed first still run their `OnStart`, and
`ffwander` is the one whose `OnStart` mutates shared state: it calls
`Villager.OrderGoto(target, Stroll)` and its `OnStop` deliberately does not cancel it. So a
stroll order survives the preemption and `ffgoto`, alone in slot 1 at 2.0, picks it up.

At 21:00 a villager with no bed: wander ordered a stroll at 20:59, sleep preempts, `FindBed`
returns null so sleep stands down, and the bedless villager walks off across the village at
lights-out instead of standing down where it is.

Sharper: `ffwander` is evaluated **before** `ffhome`, and `ffhome.ShouldRun` declines on
`GotoTarget != null`. So a wander order issued earlier in the same tick suppresses the
tether for that think cycle, and `FFTaskBase.ShouldExecute` has already consumed `ffhome`'s
3 second clock. Limited in impact because wander's target is inside the claim, but the
mechanism is load-bearing for the tether.

### D7. Sleep can mount a different villager's bed. MED
`AiTaskVillagerSleep.cs:147-157`. When `GetBlockEntity(bedPos)` is null it scans all four
horizontal neighbours for any `BlockEntityBed` and mounts the first one found. The intent is
to find the other half of the same bed; nothing checks that it is the same bed, let alone the
assigned one. A barracks with beds side by side: A mounts B's bed, then B arrives and hits D1.

### D8 to D15. Lower
- `ReturnHome`'s `failures` is never reset on give-up and wraps (`if (failures > 6)
  failures = 3`), so the warning prints "after 4 tries" forever while the real count is about
  23 per cycle. The comment's claim that the cap stops every later trip skipping to a staged
  journey is false: after the first cycle `failures` is already 3, so the first retry goes
  straight to `PartWayHome`.
- Writing one hand silently replaces the **other** hand's `ItemStack` object from the
  attribute tree, because `MarkPathDirty` invokes listeners synchronously on both sides, so
  every `SetHand` re-enters `ReadHandsFromAttributes` and rebuilds both slots. **Not
  currently a visible failure**: both places that damage a tool call `RefreshHands()` on the
  next line. Latent hazard, and the failure mode is the one the class comment says was
  already paid for once.
- The personality listener is registered on `"ffPersonality"` and `MarkPathDirty` matches by
  prefix, so `ffPersonalityGen` fires it too. Harmless today.
- `DevStats.TasksStarted` counts a bid, not a start, and the counter is named
  `ai.tasks_started`. `DevStats.PathsFailed` conflates task give-ups with pathfinder failures.
- Dead surface in the vendored pathfinder: `waypointAStar` constructed and unused;
  `WaypointAStar.canStep` and `steppableCodes` dead; `climbableCodes` assigned and never read,
  and with no vertical move generator **a villager cannot climb a ladder**; neither
  `SetEntityCollisionBox` overload is ever called, so the A* probes with a hardcoded box
  rather than the entity's declared `hitboxSize`.
- The caching block accessor's `Begin()` and `Dispose()` are never called. **The staleness
  worry does not apply the way it sounds**: it caches chunk references, not block values, so
  a wall the village just built is visible immediately. What is unhandled is that a
  process-lifetime singleton holds strong references to up to two chunks and can serve an
  unloaded one under the old index. **Unsettled:** whether the server recycles `WorldChunk`
  instances on unload. A one-line `Begin()` at the top of `FindPath` removes the question.
- `Ground.IsStandable` excludes `EnumBlockMaterial.Snow`, which also excludes full snow
  blocks, so `InColumn` falls through a snowpack to the soil. **Unsettled:** whether vanilla
  `snowblock` has `replaceable >= 6000`, in which case line 39 already covers it and the
  `Snow` case is redundant.
- The idle-mutter rate is frame-rate dependent, because `EntityTalkUtil` rolls once per tick
  with no `dt` scaling. Inherited from the engine, not the mod's bug, but it means the mutter
  rate varies with the viewer's hardware while the conversation clock is correctly derived.

---

## E. The build pipeline

`BuildingCatalogue.cs`, `VillageBuildSite.cs`, `VillageRegistry.Building.cs`,
`MaterialRemap.cs`, `config/buildings.json`.

Clean, and verified rather than assumed: rotation never touches slot 0 and always works on a
`ClonePacked`, so the file on disk cannot be corrupted, and it correctly does **not**
re-normalise offsets after `TransformWhilePacked`. Sizes and layout agree at every angle. The
door really does end up in the right wall and the block variant turns with it. Rotation
failure is honest: both failure paths leave the slot null so `CanFace` answers false.
**Payment is atomic and cannot double-charge**, and the mid-loop rollback is correct. The
material remap does not create a cost mismatch, because `resources.json` prices by fragment
and `buildcosts.json` by material, neither species- nor rock-specific. The remap cache is
world-safe because `Reset()` is called from `StartServerSide`. Beds still register even when
the fittings fail, because the bed blocks are in `Layout`. Duplicate file names are caught. A
malformed schematic is reported. Truncated files are priced for exactly the part that gets
built. Two builders cannot share a site.

### E1. Abandoning a site whose schematic is gone refunds nothing. The village eats the whole cost. CRITICAL
`VillageRegistry.Building.cs:512-528`

```
if (site.Paid)
{
    BuildingPlan plan = Buildings?.Get(site.PlanCode);
    if (plan != null) { ...refund... }
    site.Paid = false;          // runs even when plan == null
}
```

The only caller that reaches `Abandon` with a missing plan is `PlaceSlice:272-277`, whose
reason string is literally "its plan no longer exists". So the one case the refund exists for
is the one case it skips, and `site.Paid` is then cleared so the debt is unrecoverable.

The docstring directly above it says: "A village that pays sixty wood for a house and then
abandons the site because its schematic vanished has lost sixty wood to a bug." The code is
that bug.

Export `cottage.json`, let a village pay 66 wood and start it, rename the file, restart.

### E2. Siting never looks at what is already standing there, and placement overwrites it with no check. CRITICAL
`VillageRegistry.Building.cs:546-637` and `:327-347`

`FindBuildSite` checks plots, other build sites, the cairn, the storehouse, ground height and
water. **It never reads a single block of the footprint.** The five corner samples only ask
`GroundAt` and `IsLiquid`. Then `PlaceSlice:345` does `ba.SetBlock(...)` unconditionally, and
`SetSolidBlockInternal` calls `OnBlockRemoved` on whatever was there, which for a chest
removes the block entity with no drops. `GetDrops` is never consulted and nothing is refused.

A player puts a cairn next to the cabin they live in. Three days later a builder sites a
cottage across it, and the walls, the chests and everything in them are silently overwritten
while the log says the village finished a cottage.

Worse than E5, because the clearing pass at least tries to be narrow. This one does not try.

**[STARTED, LOST]** The designed fix: a `FootprintIsFree(x, y, z, w, d, h)` helper called per
candidate after the flatness gate, walking the build volume and refusing the site on anything
that is neither air, nor `IsGrowth`, nor `Ground.IsTerrain`. Terrain has to pass, because the
origin is the lowest corner and on any slope the high side of the footprint has hillside in
it; refusing that refuses every site that is not perfectly flat. That leaves E11 open, which
is correct, because levelling is the digger's job and that job is not written.

### E3. A building is reported finished on a counter, not on anything that landed. CRITICAL
`VillageRegistry.Building.cs:327-352`, `:459-502`

`site.Placed++` advances for every layout entry regardless of outcome: the two `continue`s,
and a `SetBlock` that did nothing. Decompiled `BlockAccessorRelaxed.SetBlock`: null chunk,
silent return. `placed++` counts the **call**. Nothing ever reads the position back. When the
counter reaches `layout.Count`, `Finish` runs and logs "finished a {plan} at {pos}".

`Finish` compounds it: `State = Done` and `Holdup` cleared **before** the fittings go in, and
the fittings are in a try/catch that logs a warning and falls through to the "finished"
notification. Inside the engine, `PlaceEntitiesAndBlockEntities` also continues past every
per-entity failure without throwing.

A chunk on the far side of the house is not resident. The village logs a finished cottage, the
site reads Done with no holdup, and the cottage has a wall missing that nothing will come back
for.

**Unsettled:** whether a footprint corner can be non-resident while the builder ticks. Settle
it by logging `ba.GetChunkAtBlockPos(at) == null` at `:345` for an in-game week and counting
hits. The missing read-back is unconditional either way.

### E4. `GroundAt` falls back to the worldgen height map in an unloaded chunk, and siting cannot tell the difference. HIGH
`VillageRegistry.Plots.cs:604-628` used from `Building.cs:602`. Same root cause as C-D14.

`GroundAt` returns the height-map hint when the walk finds nothing, which is exactly what an
unloaded column produces. Siting then reads two air blocks, so `usable` stays true and both
liquid tests pass, and five air columns are perfectly flat.

A village sites a house in the middle of a lake, because over water the height map reports the
lakebed and the water above it is invisible to an unloaded read. `ClearFootprint` then cuts
nothing, `PlaceSlice` no-ops, and E3 reports it finished. The comment at `:608-611` is
explicit that the water-in-a-pond case was fixed once. It is fixed only for loaded chunks.

### E5. The clearing pass destroys player-placed logs, and the codebase already knows better. HIGH
`VillageRegistry.Building.cs:430-457`

```
case EnumBlockMaterial.Wood:
    return path.StartsWith("log", ...) || path.StartsWith("bamboo", ...);
```

`log-placed-{wood}-{rot}` is the player-placed log block and it starts with `"log"`. The
docstring five lines up says "Only trunks qualify, and they are named as trunks." They are
not. The mod's own lumberjack gets it right at `AiTaskVillagerLumberjack.cs:260-261`.

A player's log cabin inside a claim: logs carry no block entity so the guard does not save
them, the walls vanish, the drops are deliberately suppressed, and the doorframe and chests
survive as a hollow shell.

Two more in the same method. `EnumBlockMaterial.Plant` is crops, and a `BlockCrop` has no
block entity, so a player's wheat in the footprint is destroyed with no drop. Berry bushes
survive only because `BlockEntityBerryBush` exists. And `EnumBlockMaterial.Leaves` destroys
player-placed decorative leaves.

**[STARTED, LOST]** The designed fix: Plant returns false for `crop-`, Leaves returns false
for anything containing `-placed`, and Wood accepts only `log-grown`, `logsection` and
`bamboo-grown`.

**Unsettled:** whether a player-placeable bamboo block starts with `bamboo`, and which blocks
in 1.22.7 carry `Replaceable >= 6000` beyond snow layers and tall cover, since that fallback
at `:456` is an open door for modded blocks. Both need the game's asset JSON.

### E6. A schematic with no manifest entry is fully choosable, and the comment says the opposite. HIGH
`BuildingCatalogue.cs:460-466`

```
complaints.Add(code + " has no entry in config/buildings.json, so no village will build it.");
manifest = new BuildingManifest { Code = code, Name = code };
```

That default has `Cultures = Array.Empty` (so `BuiltBy` is true for every culture),
`Need = Housing` (the top-priority need), `Tier = 0` and `MaxPerVillage = 0`. `RankFor`
rejects none of those, so the plan ranks near the top.

Combine with the loader accepting any `.json`: `LoadFromString` is a bare
`JsonConvert.DeserializeObject<BlockSchematic>`, so **a JSON file that is not a schematic at
all deserialises into an empty one without throwing.** `Cost` walks zero blocks, so
`LedgerCost` is all zeros and `CanAfford` is trivially true.

Drop any stray `.json` in `worldgen/schematics/`. Every village picks it, sites it, pays
nothing, `PlaceSlice` hits `layout.Count == 0` and abandons, and because `CountBuilt` excludes
abandoned sites the ranking is identical tomorrow. The village burns its one
`MaxSitesAtOnce` slot on the same phantom house every day, forever, and builds nothing real.

### E7. A dead or lost builder locks a site permanently, and it survives a restart. HIGH
`VillageBuildSite.cs:94`, `VillageRegistry.Building.cs:179-191`

`BuilderEntityId` is `[JsonProperty]` so it persists, and nothing in the registry or in
village loading clears it. `OpenSiteFor` hands a site to another builder only when it is 0.

Server killed while a builder holds a site. On reload the site carries a stale id, and if
that villager is gone no builder will ever take it. It stays `IsOpen`, so
`OpenSites >= MaxSitesAtOnce` (default 1) blocks `ConsiderBuilding`, and **the village never
builds anything again**, with no log line anywhere.

### E8 to E11. Medium
- **`Cleared` is set before the clearing happens.** `:380`, the first statement of
  `ClearFootprint`. If part of the footprint is in a non-resident chunk, those reads answer
  air, nothing is cut, and the site is marked cleared for good. The house then goes up through
  the grass, which is the defect 0.12.1 was written to fix, surviving at chunk boundaries.
  **[STARTED, LOST]**: move the flag to the end of the method.
- **Siting to a rotated footprint, then building unrotated.** `:78-98`. The overlap and
  fixture checks run against the rotated size; **afterwards** `CanFace` is asked and on
  failure `rotation = 0`. So a 5x11 plan sited at 90 degrees passes the overlap check as 11
  wide by 5 deep and is then built 5 by 11, running six blocks into the wheat plot.
  `ClearFootprint` uses the corrected rotation, so the clear box and the overlap box disagree.
- A full refund for a site that is 99% built, with the blocks left standing. `:516-528`, and
  acknowledged at `:678-681` where `OverlapsASite`'s comment calls the result "a ruin, and the
  village has already been refunded for it". Material in the ledger and in the ground.
  Reachable through `/ff village build cancel` (admin only) and through the plan-vanished path
  once E1 is fixed. Related: the refund uses the plan's **current** `LedgerCost`, not what was
  paid, and nothing stores what was paid.
- Houses are sited to the lowest corner and the interior is never cleared of ground, so on
  ground sloping by two the high side has terrain up to two blocks above the floor course and
  nothing removes it. A tree inside the footprint is cut only up to `origin.Y + SizeY`,
  leaving the upper trunk and canopy floating over the roof. A ridge crossing between the five
  flatness samples is not measured at all.

### E12 to E16. Low
- Load complaints are swallowed when the folder is empty, which is the shipping state, because
  the early return skips the warning loop. So a missing or unparsable `buildcosts.json` or
  `buildings.json` produces nothing in the log today.
- Manifest loading is silent about a null entry, a blank code, and a duplicate code (last
  wins), and **nothing ever checks for a manifest entry with no matching file.** Also a bad
  enum spelling makes Newtonsoft throw for the whole array, so one typo in one entry disables
  every building in the game with a single warning line.
- A build site whose plan has vanished collapses to 1x1 in `OverlapsASite`, so a standing ruin
  stops reserving its ground and the next house is sited straight through it.
- `SurveyWood` counts player-placed logs (`MaterialRemap.cs:178` matches `log-placed-*`), so a
  village founded beside a player's birch cabin decides its whole architecture is birch. Same
  root cause as E5, and the lumberjack's test is again the correct one.
- Nothing tests `minY` against `ClaimDepthBelow`/`ClaimHeightAbove` when siting, so a house on
  a steep hillside can sit outside the claim box vertically while every other system thinks it
  is inside.

---

## Design decisions already made, not yet built

From the conversation this sweep came out of. These are settled; they just need writing.

- **Races stay humanoid.** The seraph is the only rig and the mod dresses villagers from
  vanilla clothing, so anything that keeps a human silhouette costs a texture and maybe one
  attached shape, and anything that changes the proportions costs a model, a walk cycle, an
  idle and a wardrobe. Horns and antlers are cheap and fine. Cactus Emberkin is dropped. Put
  the Emberkin identity in the architecture, not the body.
- **Tier 0 is the ruin camp** and every other building description moved up one. Six tiers,
  0 to 5, no seventh, because every tier number is baked into config arrays. The field manual
  artifact is already updated for this; `buildings.json` entries will need `"tier": 1` where
  they would have said 0.
- **Field irrigation**, designed and partly built in 0.14.0: four wells at plus and minus 3
  from the field centre. Still open is the **channel upgrade at higher tier** (two full-length
  channels at plus and minus 3, better moisture, costs 15% of the field) hanging off the plot's
  existing `Tier`.
- **The founding seed kit is climate-aware** as of 0.14.0. What is not built is **crop choice
  checking the climate on the re-sow path for a crop that died**, which 0.14.0 added, and
  nothing else.

## Corey's own outstanding jobs

- **`git push`.** `main` is 1 commit ahead of `origin/main`.
- **Export the tier 0 blueprints with `/we export`.** They land in
  `VintagestoryData\WorldEdit\`, which is **confirmed empty right now**, and get picked up
  from there; nothing needs sending anywhere. Everything is authored in **oak and granite**
  and the mod swaps the species and the rock at placement. Until these exist, nothing in
  section E can be tested at all.
- **Run the test list in the Schematic Bench artifact**, 63 checks, nine of them for fixes
  nobody has ever watched happen.
- **The README's Status section is stale** and says Phase B is under way. Low priority, but
  it is the public face of the repo.

## A note on the review rule

`CLAUDE.md` says to run an adversarial review before shipping anything non-trivial. Over the
last few versions that rule found 22 defects in 0.14.0 across three rounds, **six of them in
the fixes for the earlier ones**. Two of those six were mine and would have shipped: a guard
written to protect chests from being replaced by a well also refused every field that had
ever been tilled, because farmland is a block entity; and a fix for a flat search anchor
introduced a climb that walked up tree trunks and called the canopy the ground.

The rule earns its keep. Keep using it, and review the fixes, not just the original code.

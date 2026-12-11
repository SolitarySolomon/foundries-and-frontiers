# Build order

The design document is the *why*. This is the *what next*, every step needed to get from
here to the mod the design describes.

**This is a map, not a contract.** Steps will subdivide as they get built. "B8 lumberjack"
is one line here and is realistically several days with its own surprises. A step that
turns out to be three steps gets split, and that is the plan working correctly.

**Rules this order follows:**

1. **Every step is testable in-game by a single command.** If it can't be verified in
   under a minute, it's too big and gets split.
2. **Nothing depends on a later step.** Audited twice; see *Audit notes* at the bottom for
   what those passes found.
3. **Risky work happens early inside its phase**, so a surprise doesn't invalidate work
   stacked on top of it.
4. **Tooling before content.** Test-loop speed decides whether this ships.

Status: `[x]` done · `[~]` in progress · `[ ]` not started · **RISK** = expect several attempts.

---

## Cross-cutting constraints

Rules that apply to every step, because retrofitting any of them is painful.

- **Multiplayer-safe from the start.** Anything player-specific is a map keyed by player,
  never a single value. Audited at H7, written correctly throughout.
- **Every threshold is config.** No magic numbers compiled in, because the balance pass depends
  on changing them without a rebuild.
- **Persisted data is versioned.** Enum values stable and appended, never inserted.
- **Server decides, client renders.** Anything seen or heard comes from a server decision.
- **Performance is a feature, not a phase.** A village is dozens of entities running several
  tasks each, so the cost of *deciding not to act* dominates. Every task staggers its
  thinking across entities, declares how often it actually needs to be asked, and throttles
  hard when no player is nearby. Built into `FFTaskBase` so it cannot be forgotten. E17
  measures; it does not retrofit.

---

## Phase A: Foundations

- [x] **A1 · Toolchain:** cloud build, packaging, deploy, log reading. *Test:* `/ff status`
- [x] **A2 · Villager entity:** seraph model, randomized appearance, gendered voices and hair.
- [x] **A3 · Cultures as data:** names, spoken lines, nametags. *Test:* `/ff cultures`
- [x] **A4 · Dev tooling:** `/ff dump`, `/ff skip <days>`, debug overlay showing each
      villager's current decision, and counters for what we intend to drive to zero
      (recovery teleports, failed paths, stalled builds). **Before anything else.**
      *Done:* `/ff dump`, `/ff skip <days>`, `/ff debug` (live state labels), `/ff stats`.
- [x] **A5 · AI task framework:** **decided: `taskai`.** Attach `EntityBehaviorTaskAI`,
      register our task types with `AiTaskRegistry.Register<T>("code")`, wire priorities and
      cooldowns. *Test:* a villager runs a trivial registered task.
      *Why not `activitydriven`:* it is a JSON-scripted sequence engine (goto, play
      animation, wait, talk) built for **authored** routines, which is exactly what the base
      game's Nadiya villagers need. Ours choose targets algorithmically (which tree, which
      need, which site), so they want code-first tasks. Its action table
      (`ActivityModSystem.ActionTypes`) is public, so we can still borrow it later for
      scripted flavour.
      *Done:* `FFTaskBase` with staggered thinking, think intervals and distance culling;
      `AiTaskRegistry.Register<T>()` wiring; `ffloiter` as the proof task; villagers now
      wander and look around using the base game's own tasks.
- [x] **A6 · Pathfinding:** **RISK.** Vendor VS Village's A* and waypoint graph under
      `src/ThirdParty/` with its MIT notice. Recovery teleports exist but are counted from
      day one. *Test:* `/ff goto`, villager walks around an obstacle without cheating.
- [x] **A7 · Villager inventory, clothing and equipment:** the gear inventory, carry
      capacity, held items, tool slot. *Done:* villagers dress on spawn from a per-culture
      wardrobe held per culture in `config/cultures/`; carried loads in the off hand with a capacity;
      a tool in the working hand whose tier drives a work-rate multiplier read from the
      game's own `ToolTier`. *Test:* `/ff give <item>`, then `/ff dump`.

---

## Phase B: Village and economy  *(M1)*

- [x] **B1 · Village object and persistence:** record, claim box, registry, membership,
      saved to world data and restored on load. *Test:* `/ff village create`, reload, still there.
      *Done:* `Village` record (id, name, culture, tier, centre, roster, per-player standing),
      `VillageRegistry` owning creation, removal, lookup by position and membership,
      JSON into world save data with a format version, and `/ff village create|list|info|remove|join|leave`.
      Claim is a square box sized by tier from config. Villagers spawned inside a claim
      join it automatically. A villager whose village no longer exists becomes an orphan
      rather than a dangling reference; walking to a new home is H3.
      *Also done, pulled forward from B3:* the centre cairn, a block with a block entity
      that names the village when you look at it. Breaking it leaves the village intact.
      `/ff village show` outlines a claim on the ground for testing, `/ff village adopt`
      takes in unaffiliated villagers standing inside it, `/ff village mark` replaces a
      broken cairn, `/ff village remove all` clears the lot.
- [x] **B2 · Ledger:** six pools, plus **measured daily flow recorded from real deposits**
      (fast-forward depends on this being honest). *Test:* `/ff dump`
      *Done:* `VillageLedger` on the village record with stock, today's income and
      spending, a seven day history of net movement and a lifetime total. Flow is only
      ever the sum of real movements: nothing can write a rate. Withdrawals refuse rather
      than go negative, which is what makes a builder stall at a half finished wall.
      A day clock on the registry closes the day once per in game day and raises
      `OnNewDay`, which is the hook the brain uses in D2. `ResourceTable` sorts item
      stacks into pools from `config/resources.json`, with per item weights so a log is
      worth more than a stick. Commands: `/ff village ledger|give|take|set|deposit|day|table`.
      Unit tested offline for arithmetic, history capping and save round trip, including
      loading a save written before a pool existed.
      *Corrected after review:* a day only enters the measured history if the village was
      loaded for enough of it. An unwatched day is not evidence of zero production, and
      filing it as one would have left every unvisited village reading as dead and then
      being simulated forward at a rate it never had a chance to earn. The ledger also
      carries a confidence figure now, which F1 blends against a per-tier default so a
      village seen once is not projected forward on one day of luck.
- [x] **B3 · Blocks, block entities and dialogs:** the shared infrastructure for every
      placeable this mod adds. First customer is the **storehouse**: a block entity whose
      inventory is the ledger's visible, lootable face, with a dialog to open it.
      *Done:* `BlockStorehouse` and `BlockEntityStorehouse` on the game's own container
      base, with a chest style dialog. One row per pool, eight columns, and a slot only
      accepts stacks that belong in its row. The grid is rebuilt from the ledger whenever
      it is opened or the stores change, and moving anything writes the difference back
      as a real deposit or withdrawal, so a player helping themselves shows up as
      spending on the day it happened. That is the signal G4 turns into a standing hit.
      Each pool shows whatever villagers last carried in, falling back to a stand-in item
      from `config/resources.json`. Breaking the crate does not spill or destroy anything,
      because the stores live in the ledger; `/ff village storehouse` puts it back.
      The cairn came earlier as the deliberately small first customer for this plumbing.
      *Also:* a living village will not let you break its storehouse at all, and the
      marker grows with the tier: three dropped stones, a stacked cairn, a dressed
      column, a monument. `/ff village tier` drives it until E1 does.
      *Pulled forward from H2:* `Abandon` leaves a ruin rather than deleting anything.
      The cairn stays standing with the dead village's name on it and the storehouse
      becomes an ordinary lootable box holding a fraction of what was left, because a
      settlement does not fail with a full granary.
- [x] **B4 · Beds and workstations:** **cheaper than planned.** The game already has a
      point-of-interest registry (`POIRegistry`, used by beehives and farmland). Our block
      entities implement `IPointOfInterest`; lookup is `GetNearestPoi` / `WalkPois`. We add
      ownership and free-slot logic on top rather than building a registry.
      *Test:* place beds, `/ff dump` shows occupancy.
      *Correction:* `POIRegistry` lives in **VSEssentials**, not VSSurvivalMod, and
      **vanilla beds do not implement `IPointOfInterest`**. So a facility is our own
      record pointing at a position, registered as a point of interest, rather than the
      bed itself being one. Same benefit, one more indirection.
      *Done:* `VillageFacility` for beds and workstations, persisted on the village with
      ownership. Block codes come from `config/facilities.json`, so recognising a forge is
      data. A claim is scanned on founding, on a tier change and on demand, never on a
      timer, because a tier-5 claim is most of a million blocks; between scans the list is
      kept current from the game's own place and break events. Beds are handed out on the
      day tick, nearest free one first, and a bed whose owner is gone frees itself.
      `/ff village scan`, `/ff village beds`, and `/ff dump` names a villager's bed.
- [x] **B4b · Village tether:** villagers stay within their village's claim unless a task
      takes them out, and return when it ends. Currently anchored to spawn point via the
      wander task's `maxDistanceToSpawn`; this step re-anchors it to the claim centre and
      makes leaving require a reason: a job site, a caravan, a raid, fleeing.
      *Test:* a villager wanders a village and never drifts off across the map.
      *Finished properly later:* the first pass only added the "come back" half and left
      the game's own wander task anchored to the spawn point, so villagers stood where
      they were put and never roamed the village at all. `ffwander` replaces it and
      anchors to the claim.
      *Done:* `ffhome`, priority 1.6, above wandering and below an explicit order, because
      being told to go somewhere is itself a reason to leave. Triggers outside the claim
      plus a slack margin and walks them to the centre rather than to the boundary, since
      stopping on the line leaves them one step from doing it again. Runs unobserved: a
      villager quietly walking off the edge of the world while nobody is looking is the
      exact failure it exists to prevent.
- [x] **B5a · The earth pool:** a seventh resource, `Earth`, holding soil, sand, dry grass
      and peat.
      **The case for it is fields, not construction.** Wood and stone are what a village
      actually builds out of at every tier; earth is daub infill at tier 1 and cob at
      tier 2 and then stops mattering for building at all. What does not stop is farmland:
      soil grade is a five step progression that runs forever and is the one material a
      village on poor ground cannot dig its way out of.
      Folding it into clay is the thing to avoid. Pool value is fungible, so a village
      that dug 200 units of dirt into the clay pool could afford a kiln's ledger cost
      without being able to produce a single fired brick. Dirt has to be its own currency
      or it buys pottery. Folding it into stone is nonsense for the same reason.
      **If fields alone do not justify a seventh storehouse row in play, drop it.**
      Nothing else depends on it and the ledger already handles pools coming and going
      across saves.
      Cheap because the ledger stores pools as arrays sized from `VillageResources.Count`
      and `Grow()` already widens a save written before a pool existed, unit tested.
      **Soil grade is a forms ladder on this pool**, the same shape as firewood to planks.
      The farmer stockpiles whatever earth gets dug; what the village can hand back out
      depends on its tier. First pass, against the game's real farmland fertility of
      verylow 5, low 25, medium 50, compost 65, high 80:

      | form | tier | value |
      |---|---|---|
      | `soil-verylow` | 0 | 0.5 |
      | `soil-low` | 1 | 1 |
      | `soil-medium` | 2 | 1.5 |
      | `soil-compost` | 3 | 2 |
      | `soil-high` | 5 | 3 |
      | `sand`, `drygrass`, `peat` | 0 | 0.5 |

      The weights do the trading up on their own: at those values it is six units of dug
      dirt for one of the best soil in the game, so improving ground costs real labour
      without needing a system of its own. There is no terra preta in Vintage Story;
      `soil-high` at 80 is the best there is.
      *Done:* `Earth` is pool 6, and the ledger widened itself on load exactly as
      designed, so old saves gained a row without a migration. The forms ladder above is
      what shipped, minus sand and peat as things a village hands back out: they can be
      deposited, but nobody wants sand returned to them.
      **It did not have to wait for C5 after all.** The digger arrived with it, so the
      pool has a source on day one: a Terrace plot is ground being cut level, and the
      spoil is the material. That was the whole argument for the pool existing and it is
      now a loop you can watch rather than a paragraph.
      *Also done, and worth more than the pool:* every form code in `resources.json` is
      now checked against the running game at load, and anything that does not resolve to
      a real item or block says so in the log. Two hours of this project have been spent
      on a block code typed from memory that quietly did not exist.

- [x] **B5 · Plots:** first-class `VillagePlot`: type, bounds, tier, state. Woodlot, field,
      pasture, quarry, clay pit and mine head all hang off this.
      For a field, the plot's tier records **which grade of soil was laid down**, which
      comes straight out of the storehouse. The grading itself is not a plot mechanic and
      not a separate system: it is the earth pool's forms table, exactly as wood already
      works. See B5a.
      *Done:* a plot is a record on the village, not a block and not a set of marker
      posts, for the same reason a facility is: the ground is ordinary world and the plot
      is the village's opinion about it. So siting one costs nothing but a decision, and a
      plot survives a player rearranging the terrain inside it.
      **Siting is the part that decides whether a village looks planned or scattered**,
      and the rules are deliberately few enough to read: inside the claim, off the town
      square, off other plots, prefer flat, and prefer ground that already has what the
      plot is for. That last one is what puts a woodlot in the trees and keeps a clay pit
      off granite. It takes the best of sixty random candidates rather than searching
      twenty thousand columns, because a village that took the best of sixty looks exactly
      as deliberate and costs a thousandth as much.
      Workers are a roster with a cap rather than a single owner, so a field big enough to
      feed a town is not a one person job and a village does not have to site six
      overlapping fields to employ six farmers.
      No point of interest registration, unlike beds: a village has a handful of plots and
      walking the list is free, where a town has hundreds of beds and needed the index.
      `/ff village plot list|show|add <kind>|site <kind>|remove <id>|clear`, each kind in
      its own colour on the ground. `site` lets the village choose; `add` puts one where
      you are standing, which is the difference between testing the siting rules and
      testing everything downstream of them.
      *Corrected before shipping:* the height map returns zero for an unloaded chunk
      rather than an error, and a plot that recorded a floor of zero would have had its
      digger excavate the whole column to bedrock. Siting now refuses rather than persist
      a number that means "do not know".
- [x] **B6 · Daily schedule:** sleep at night in an owned bed, work by day, shelter during
      temporal storms. The frame every job slots into. *Test:* villagers go to bed at dusk.
      *Done:* `VillageSchedule` is the one place that decides what an hour means, so no job
      ever reasons about the time itself; it asks whether these are working hours.
      Sheltering outranks the clock, read from the game's own temporal stability rather
      than a timer of ours, so a village hides during exactly the storms a player would.
      `ffsleep` at priority 1.8, above the tether, because a villager caught out at dusk
      should be heading for their own bed rather than the village centre. **Beds are
      mountable seats, so villagers genuinely lie in them** rather than standing beside
      one looking tired. A villager with no bed still stands down where they are, which
      makes an overcrowded village visibly overcrowded, and that is the pressure housing
      is meant to apply. `/ff time <hour>` to watch it change.
- [x] **B6b · Personality and reaction:** villagers that respond to the world instead of
      walking through it. Two things, deliberately kept separate.
      *Personality* is a data file, `config/personalities.json`, not a class hierarchy.
      Each entry carries a `boldChance`, a `talkFrequency` and a `tone`, and is rolled
      once at spawn and then persisted, so a villager keeps their manner across reloads.
      The roll turns into one of two courages, timid or bold, and that single value is
      what the reaction task reads. Adding a personality later is an edit to a JSON file,
      which is the whole point: the seven that ship are a starting set, not the design.
      *Reaction* is one task, `ffreact` at priority 1.95, that handles both fighting and
      fleeing rather than two tasks fighting over the same villager. A bold villager
      turns and swings; a timid one runs. Because it is one task, a villager can change
      their mind halfway through, which is what actually happens to people.
      Guards are not rolled. Spearmen, swordsmen and archers are always bold, because a
      guard who runs is not a guard. The one exception is the retreat rule: a guard who
      drops below 40% health **and has another bold villager nearby** will fall back.
      Alone, they hold. The condition is deliberate; retreating only when someone else is
      there to take over is the difference between a rout and a line.
      Speech got quieter and wider at the same time. Idle chance came down, and every
      culture gained situational lines: weather, time of day, being hurt, tired or
      hungry, each with tone variants that fall back to a neutral line when a culture has
      not written one. Fewer words, more of them worth hearing.
      *Test:* `/ff dump` shows manner and courage; hit a villager and watch what they do.

- [x] **B7 · Work loop base:** shared task: travel → act over time → carry → deposit.
      Every producing job below is a subclass.
      *Done:* `AiTaskVillagerWork` owns the loop as a four step state machine, and the
      subclasses answer three questions: what counts as a target, what happens when you
      reach it, and what to do afterwards. A state machine rather than a chain of
      callbacks because it has to survive being interrupted anywhere. A villager can be
      attacked, sent to bed or dragged home by the tether mid swing, and has to pick up
      somewhere sensible rather than from the beginning.
      It inherits the rule the sleep bug taught us: **walking belongs to `ffgoto`**, and a
      deciding task never cancels a journey it handed over, only when its own job is done.
      Jobs sit at priority 1.7, above the tether and below sleep. A villager who has
      drifted out of the claim during working hours is more usefully felling a tree than
      being walked back to the square, but dusk still beats a day's work.
      *Four things came out of the review before this shipped, all of them real:*
      breaking a block was spawning its drops on the ground **and** putting them in the
      villager's hands, so every harvest was doubled; a villager holding something no pool
      accepts could never empty their hands and stood at the storehouse door forever;
      nothing remembered a target that had just been given up on, so the loop walked back
      to the same unreachable block every second; and the scan budget restarted at the
      same corner every pass, so the far side of any plot larger than the budget was never
      looked at at all. All four were the same shape of bug, which is code that reports
      what it meant to do rather than what happened.
      *Maintenance now costs something.* The day clock used to put a broken cairn or
      storehouse back for free, which was a hole: a player could break a village's
      storehouse every morning and it would reappear by lunchtime out of nothing, while
      every other part of the mod obeyed the rule that nothing enters or leaves the ledger
      without a reason. It is stone and wood out of the village's own stores now, and a
      village that cannot pay stays broken and says so.
      **The question that fixed the deadlock:** if the storehouse is what a village stores
      things in, how does it pay for a new one after losing it? It does not need to: the
      stores live in the ledger and the crate is the player's window onto them, so
      villagers now deliver to the village centre when there is no crate standing. Without
      that, one swing of an axe at the wrong moment killed a settlement permanently.
- [x] **B8 · Lumberjack:** fell wild trunks in a radius, replant, haul. `BreakBlock` gives
      us drops, but **the game exposes no "these logs are one tree" helper:** we write a
      flood-fill over connected log and leaf blocks ourselves. *Test:* tree falls, ledger wood rises.
      *Done, and the flood fill is the whole job.* Blocks know they are logs and leaves;
      nothing anywhere says which four hundred of them are one oak. The fill walks all
      twenty six directions, because canopies in this game are not face connected and a
      six way fill leaves half a crown hanging. Leaves are an edge rather than a bridge,
      or two touching oaks become one very large oak. It never walks below where it
      started, so a trunk touching a neighbour's roots does not take the neighbour down.
      Only grown trunks count: `log-placed` is what a player builds a cabin out of, and a
      lumberjack who cannot tell the difference eventually dismantles somebody's house and
      files it as timber.
      A redwood is over a thousand blocks, so felling happens sixty blocks at a time
      across several ticks, top down. All at once was a visible server stall and looked
      like a tree blinking out of existence rather than coming down.
      **Corrected: the flood fill was a reimplementation of something the game already
      does, and the wrong thing was doing it.** Vintage Story fells a tree when the base
      of the trunk is cut, and it is the *axe* that does it, not the block:
      `ItemAxe.OnBlockBrokenWith` finds the whole tree and takes it down with the game's
      own felling groups, its reduced drops from leaves and branchy wood, and its
      durability cost. Villagers were breaking blocks with no tool at all, so none of that
      ever fired, and the fill written here would have drifted out of step with the real
      rules the first time the game changed them.
      So the lumberjack swings an axe the way a player does, and a villager with no axe
      gets one log for exactly the reason a player with no axe gets one log. That makes
      the tool matter for a real reason rather than as a speed multiplier, which is why
      villagers are now handed the simplest tool their trade needs at spawn
      (`GiveTradeToolsOnSpawn`, found by asking the item registry rather than by writing a
      code down).
      The timber lands on the ground, because that is what the game's felling does, and
      the lumberjack gathers it. That reads better than logs teleporting into somebody's
      arms, and a player walking past a fresh stump finds whatever has not been picked up.
      **Tools wear out, and coming back is a walk.** A village makes tools ahead of the
      need and racks them at the storehouse; a villager with nothing in their hands walks
      over and collects one. The first version had the tool appear in their hand wherever
      they happened to be standing, which is the same poof-magic the storehouse and the
      build sites both refuse, and Corey caught it in the same breath as asking for a rack.
      The rack is what makes a smith worth having. A village without one knaps something
      in the evening and turns out a single tool a day; each smith makes four. After a bad
      week that is the difference between a workforce back on its feet tomorrow and one
      bare handed for most of a season.
      What gets made is what is actually wanted, which is the trades of whoever is
      currently empty handed. No point knapping hoes for a village of lumberjacks.
      **Knapping itself is not simulated**, and that is worth saying plainly rather than
      letting it read as a feature: nobody kneels at a knapping surface, the village
      simply spends the stone. Making it visible is a toolmaker job and belongs with the
      craft chain in Phase E.

      Before this a lumberjack whose axe broke
      quietly went back to taking one log at a time and nothing anywhere said why, which
      is a village that stops growing for a reason nobody can see. Each morning the
      village re-equips anyone bare handed, paying metal or stone for the head depending
      on what it has learned to work and wood for the handle either way, and a village
      that cannot pay leaves them bare handed and says so. A day rather than the instant
      it snaps, because a tool reappearing the moment it breaks reads as magic and a
      worker finishing the afternoon bare handed does not.
      Which tier of tool a village can make is its own ladder,
      `BestToolTierByVillageTier`, so a founding hamlet knaps stone and replaces a broken
      axe with another stone one rather than a steel one. Every trade's tool type lives in
      `config/tools.json` rather than in code, because whether a herder carries shears or
      a knife is a balance decision worth arguing with without a rebuild.
      **Replanting does not run on vanilla luck, but only for lumberjacks.** Leaf drops
      are rare enough that a woodlot living off them thins out and never recovers, which
      makes the plot pointless, so a lumberjack keeps two saplings from each tree they
      fell. That is a lumberjack's skill and nothing else: the saplings are created in
      their hands rather than by changing what leaves drop, so a player breaking the same
      leaves gets exactly the rare chance they always did. Which sapling comes from the
      world catalogue, matched to the log, so an oak woodlot stays an oak woodlot. Set
      `SaplingsPerTree` to zero for vanilla rates only.
- [x] **B9 · Farmer:** till, sow from retained seed, water, reap, replant, rotate against
      the game's real N/P/K.
      *Plus soil improvement:* relaying a field with the best grade the storehouse can
      currently produce, so a village's fields visibly improve as it climbs. The grading
      is the earth pool's job (B5a); the farmer's job is digging the raw material and
      laying the result.
      *Done:* reap, relay, till, sow, in that order. Reaping first because a ripe crop
      left standing is the only one of the four that can be lost.
      **Seed comes out of the village's own food**, which is what makes sowing a decision
      rather than free growth. A village down to its last meal cannot plant its way out.
      **The bug worth recording:** farmland takes its nutrient levels from the soil block
      it was made from, and laying a farmland block without telling it which soil it came
      from produces ground with zero fertility that recovers toward zero forever. It looks
      like the best soil in the game and grows crops at a tenth speed. So `Till` calls
      `OnCreatedFromSoil` exactly as the game's own hoe does, and `Relay` carries the old
      field's moisture and nutrients across before raising its ceiling, rather than paying
      two earth to make an established field worse.
      **Rotation is in, and it is a rung on the ladder rather than a switch.** From tier 2
      a farmer reads the ground's own nitrogen, phosphorus and potassium off the farmland
      and sows whichever crop eats the nutrient the soil still has most of, so a field
      that has been growing cabbage until its nitrogen is gone gets something that wants
      phosphorus next and the nitrogen recovers underneath it. Below that tier they
      scatter whatever seed they have. A village should be seen to get better at farming
      rather than being born knowing how, and `RotateCropsFromTier` is where to argue with
      the gate.
      *Still to come:* watering.
- [x] **B10 · Herder:** troughs from stored grain, cull to cap, eggs and wool.
      *Done:* what goes in a trough comes from **the trough's own content list** rather
      than a guess, since each one declares what it takes and how much makes a fill level.
      Feeding is paid for out of the food pool, so animals are a way of turning grain into
      meat and eggs rather than a source of free food.
      Culling reads the animal's own drop table, so it gives what a player butchering the
      same animal would get and works unchanged for modded animals. Adults only, never
      below a floor: a herd should be trimmed, not eaten out of existence.
      Fertilised eggs are left alone, because a fertile egg is a chicken the village has
      not got yet. That made "how many eggs are here" and "how many can I have" different
      questions, and asking the wrong one had the herder walking back to a full nest he
      could never empty.
- [x] **B11 · Trickle jobs:** forager and deadfall gatherer. The low-yield renewable
      bootstrap that stops a badly-sited village being dead on arrival.
      *Done as one job.* Everything else in the mod needs something the ground has to
      already have: a village on bare rock has no woodlot to fell and no field worth
      tilling, and would starve while its lumberjack waited for a forest. A forager finds
      something almost anywhere, slowly, and slowly is the design. A village that could
      live off berries forever would never need to farm.
      It works the claim rather than a plot, because fencing off a berry patch is absurd.
      Berry bushes are **picked, not pulled up**: the fruit comes off and the bush stays,
      or a renewable bootstrap gives one harvest and then nothing forever.
      What is worth picking is decided by asking the resource table, not by a second list
      of mushroom names kept in sync by hand, so the forager walks past the deathcaps.
      **Deliberately one job, not two.** The entry above asked for a forager and a deadfall
      gatherer; a separate gatherer would have been the same loop with a different list of
      block codes, and sticks are already on the forager's list. Merged on purpose rather
      than forgotten.

- [x] **B12 · Digger, which is C5 arriving early:** the builder cuts a Terrace plot level
      and keeps the spoil.
      This was going to wait for Phase C, and it should not have. The earth pool needed a
      source or it was a storehouse row full of nothing, and terracing is that source.
      The point, which took two wrong answers to arrive at: **earth is not what a village
      builds its walls out of.** Walls are wood and stone. Earth is cob and daub, which
      the game's own recipes make from soil and dry grass, and which is what tier 1 and
      tier 2 houses are made of. So the spoil from levelling a site is not waste to cart
      off, it is the material the building is made from, and levelling the ground and
      gathering the material are one job rather than two.
      It cuts down to the plot's recorded floor and no further, and refuses to work at all
      on a plot whose floor was never properly read. A digger with no floor to stop at
      excavates to bedrock.
      Rock is deliberately not diggable: cutting a terrace through a hillside of soil is a
      day with a shovel, and cutting one through granite is a quarry, which is a different
      plot and a different worker.

- [x] **B13 · Quarrier and miner, the other half of the stone economy.**
      Added late because a question exposed the hole: nothing in the mod put stone into a
      village. Wood came from a woodlot, food from a field, earth from a terrace, and
      stone arrived only as gravel a digger happened to cut through on the way to
      something else. The cairn went unrepaired, stone tools could not be made and every
      stone building was out of reach, in a village that looked like it was working.

      **Built twice, and the second version is the one that matters.** The first took the
      literal route: the quarrier dug down until the plot was worked out, and the miner
      sank a real spiral shaft, found real ore blocks and broke them. The argument was
      that inventing ore would be the same dishonesty as a tool appearing in somebody's
      hand. That argument was applied to the wrong thing. What it actually produced was a
      village slowly eating the landscape and stripping the seams a player might want to
      work themselves, in a world the two of them share.

      **The rule that came out of it, and it is a general one: a village may shape its own
      plot and nothing beyond it.** Ground outside a plot belongs to the player. Inside
      one, abstraction is fine. Magic in a ledger is cheap; magic that deletes somebody
      else's ore is not.

      So both jobs now cut **one bounded stepped pit** inside their plot and then stop
      digging. What the village gets after that comes off the face, and the face does not
      run out. A quarry disfigures exactly its own plot, forever, which is what a quarry
      is supposed to look like. The pit is deepest at the centre and one block shallower
      per ring outward, which is both what a real quarry looks like and the only shape a
      villager can walk in and out of. Depth is clamped to the plot's own width for the
      same reason: a pit needs one ring of room per block of depth to terrace back up, and
      a deeper one would leave a sheer wall nobody can climb.

      **The mine surveys rather than digs.** The village reads the whole rock column under
      its mine head, counts what is genuinely down there, and writes down how rich it is.
      Every ore block it counted is still in the world afterwards. The roll that decides
      whether a shift turns up ore is then made against **real ground**: a village on a
      rich seam gets ore often, one on barren rock gets rubble, and the two differ because
      the world under them differs. That is the part of the no-magic argument worth
      keeping, and it survives intact.
      The survey reaches as deep as the village has learned to dig, so tiering up is a
      reason to look at the same ground again, and can turn a poor mine into a good one
      without moving it. `/ff village plot list` prints the grade and the resulting
      percentage.

      **Both jobs require a pickaxe and wear it down.** Breaking blocks through the block
      accessor walks past the mining tier gate the game puts on rock, so without it a bare
      handed quarrier cut granite for free and the tool rack was decoration.

      *Three bugs caught in review before any of this left, all worth remembering as
      classes rather than incidents:*
      **An AI task is dead if nothing can carry the trade it asks for.** A villager's trade
      comes from the end of its own entity code, and the entity JSON declared five trades,
      so `villager-male-miner` never resolved and both tasks refused on their first line
      forever. It compiles, it registers, it never runs. Every trade in `EnumTrade` now has
      a variant.
      **"Nothing left I am willing to cut" is not "the pit is finished".** The face-ready
      flag was set from an empty scan result, and a worker whose pickaxe is too crude for
      the rock finds nothing it may cut, which looks identical. It stood on top of
      untouched ground producing stone out of the rock beneath its feet, no block broken,
      no tool worn. The flag now means the face is an actual hole a person is standing in.
      **A job that never moves never pays for its work.** The base charges the working time
      on arrival at a target and only a breath between blocks after each swing, which is
      right for a job that walks to the next tree. A face is the same spot every time, so
      the quarry was producing every 0.6 seconds instead of every 2.2.

- [x] **B14 · What the ground gives, made complete.**
      Two gaps found by asking a plain question about stones and cattails.
      Loose stone lying on the surface was worth stone to the storehouse and nothing went
      near it. Foragers now pick up loose stones, boulders, rubble and surface ore, which
      is where a village's first stone comes from before it has claimed a quarry.
      Cattails and papyrus were **targeted and then refused**. The forager looked at them,
      asked the storehouse whether it wanted what they drop, and was told no, because
      `cattailtops`, `cattailroot`, `papyrustops`, `papyrusroot` and `thatch` were not in
      the resource table at all. Of the four tall plants only brownsedge worked, and only
      because it happens to drop dry grass. Roots are food, tops are the game's own basket
      and rope fibre, thatch sits with dry grass in earth.
      Thatch's hand written entry in `buildcosts.json` came out at the same time: with the
      table pricing it, the fallback list is down to eight numbers.

      The quarry also learned what it is cut through. Once the pit is open the quarrier
      surveys the plot's own undisturbed ground over the pit's depth and writes down how
      much of it was soil and gravel rather than rock, and the face then gives earth at
      that share. A quarry in a bare rock face is nearly all stone; one cut through a
      metre of topsoil gives earth alongside it, which is worth having because earth is
      what cob is made of. Same principle as the seam: the working gives what is in it.
      *The trap, for the record:* the first version sampled the cut columns, which are air
      down to the floor and undisturbed bed below that. That measures what the pit is
      standing on rather than what came off it, and called every quarry pure rock.

      Also fixed here, found in the same review: **plot siting was reading the wrong layer.**
      `GetTerrainMapheightAt` returns the topmost solid block, not the first air block
      above it, and the scoring read one block lower still. It was asking whether the block
      under the soil was soil, and looking for tree trunks in the dirt. Woodlots and
      pastures in particular were being scored on ground nobody could see.

---

## Phase C: Construction  *(M1)*

Nothing in Phase D can place a building until this exists.

- [ ] **C0 · The village monument:** at tier 4 and 5 the marker should stop being a
      single block and become a **built structure on a 2x2 or larger footprint**, standing
      in a square rather than in the dirt, with variants: a carved figure, a beast, a
      villager holding the tool their village is known for. That is not something to
      write as shape JSON by hand and have it look like anything. It is a schematic, so
      it waits for this phase and goes on the list of things to ask builders for.
      Until then the single-block monument stands in.

- [x] **C3.5 · Facing, and the question of roads.**
      Every building was placed unrotated, so a village was a street of houses all staring
      north whatever they stood next to. A build site now carries a rotation and the
      schematic is turned to match, so a house north of the square looks south at it and
      one to the east looks west. The turn goes through the game's own transform, which
      rewrites the door and every other orientable block's variant rather than only moving
      it, so a rotated house has its door in the right wall pointing the right way.
      Schematics are still authored facing north. That has not changed and should not: one
      convention, one export, four placements.
      **Roads are deliberately not schematics.** A road is a path of one block type of
      arbitrary length that has to meet whatever is at both ends, and a fixed-size
      schematic is the wrong shape for that: a village would need a straight, a corner, a
      tee, a crossroads and a slope of each, they would never line up with terrain, and
      every junction would be a special case. A road is a route, so it wants a route
      finder, not a file. That is Phase D work, and it is what turns this rule from
      "face the square" into "face the street", which is a one line change in `FacingFrom`
      once there is a street to face.

- [x] **C1 · Placeholder schematics:** *Superseded at 0.15.0*: schematics are generated by
      `tools/BlueprintForge` from readable specs instead of hand-built, so there was never a
      placeholder set. Tier 0 to 2 dwellings and every workshop so far come from it.
      *Originally: hand-built in game.* Around eight crude
      structures (hovel, log house, farmhouse, storehouse, shed, forge, well, wall segment)
      exported via WorldEdit. Deliberately ugly; real ones come at E2 once the ladder stops
      moving. **Nothing in Phase C or D can be tested without them.**
- [x] **C2 · Schematic catalogue:** **every building carries two costs, and both are
      read out of the schematic, never written by hand.** The *bill of blocks* is what
      physically gets placed, 15 oak logs and 6 planks. The *ledger cost* is what those
      blocks are worth in pool value, so 15 logs at 4 each plus 6 planks at 1 is 66 wood.
      The village pays the pool cost out of its stores and the builder places the blocks.
      That is what lets a village that only has firewood still afford a log cabin: it has
      the wood, and turning wood into the shape the building needs is the craft chain's
      job, gated by tier. A settlement with no saw cannot spend its wood on anything that
      needs planks.
      Then: load, validate every block code, classify by size,
      **derive the bill of materials and build duration from the blocks themselves**, plus a
      per-culture manifest carrying what a schematic can't know about itself: which need it
      satisfies, which trade it houses, its tier, its footprint in cells.
      *Test:* `/ff buildings` lists what loaded with its costs.
      *Done, and it ships loading nothing,* because C1 has not happened yet: the folder is
      there with instructions in it, `config/buildings.json` is an empty list with the
      field meanings written out, and `/ff buildings` says so rather than looking broken.
      Both costs come out of the file. The bill of blocks is a count per block code; the
      ledger cost is each of those blocks valued through the same resource table the
      storehouse uses, so the two numbers cannot drift apart the way two hand written
      numbers would.
      **Two bugs here would each have sunk the whole phase, and both were silent.** The
      numbers in a schematic's `BlockIds` are keys into *its own* code table, not block
      ids in this world, and they came from whichever machine exported the file: treating
      one as a live id builds a house out of whatever happens to sit at that slot in the
      player's registry, which changes the moment they install another mod. And
      `Assets.GetMany` takes a `loadAsset` flag that defaults to true; passing false left
      every schematic unhydrated, so each one read as an empty string and failed to parse
      with no error text at all, which looked exactly like an empty folder.
      Block positions are unpacked by the schematic's own `GetJustPositions` rather than
      by picking the packed integer apart here. That bit layout is the engine's file
      format and reimplementing it would work right up until the day it silently did not.
- [x] **C3 · Build site:** marker block, scaffold, progressive construction over in-game days.
      *Done, without the marker block.* A build site is a record on the village, the same
      shape as a plot and for the same reason, and the thing you see is the building
      itself going up eight blocks at a time. A scaffold block would be a second thing to
      keep in sync with the record, and the record is what is true.
      Progress is a block count rather than a percentage, because what actually happens is
      that a builder places blocks one at a time and the count is where they got to. A
      percentage would be a number derived from that and then trusted instead of it, which
      is the shape of most of this project's bugs.
      *The save hazard worth recording:* that count is an index into a list rebuilt from
      the world's block registry at every startup. Install another mod and the list is a
      different length, so the cursor now points somewhere else, and left alone that
      quietly marks a third built house finished. The site records the length it was
      created against and starts over when it does not match, which is cheap: placing a
      block that is already there costs nothing.
      Fluids go on their own block layer. Writing one into the solid layer erases the
      block placed under it a moment earlier, which is how a well becomes a hole.
- [x] **C4 · Builder draws materials:** spends the *ledger cost* and places the *bill of
      blocks*, converting one into the other only for forms the tier has unlocked.
      Consumes from the ledger and **stalls visibly** when
      empty. *Test:* start a build with no wood; nothing happens until wood arrives.
      *Done.* Materials come out **once, before a single block goes down**, and the site
      refuses to start otherwise. Paying per block would leave a village that ran dry
      halfway with a shell it could neither finish nor recover the stone from; the rule is
      that a stalled build stalls at the start.
      A stalled site carries the shortfall in words, so a player walking past a site that
      has not moved in three days can look at it and read that the village is forty stone
      short.
      Abandoning a site that was paid for refunds it. A village that loses sixty wood to a
      bug is a village whose ledger stopped meaning anything.
      *And the builder stands down rather than standing about:* waiting at a site the
      village cannot afford used to hold the highest priority slot for the whole working
      day, which meant the one villager who might have closed the shortfall was the one
      prevented from working. They now go and do something else for two minutes and come
      back.
- [ ] **C5 · Terracing:** **the cut is where an early village gets its building material.**
      Cob and daub, which is what tiers 1 and 2 put up houses in, not the palisade or the
      curtain wall: those are wood and stone and have nothing to do with earth. The game's
      own recipes settle this: cob is 5 soil and 4 dry grass, daub is soil, sand, clay and
      grass. So the spoil from levelling a site is not waste to be moved, it is the
      material the building is made of, and a settlement that works its ground can put up
      cob houses before it has a clay pit. Demand drops away at tier 3 when construction
      moves to fired brick, so this is an early-game loop rather than a standing one.
      Blocks cut are broken properly and their drops go through the resource table into
      the ledger, so this mostly falls out of machinery that already exists.
      **Hard limit: only a queued building's footprint, never speculative.** A tier-5
      claim is 193 blocks across and a village that levels it leaves a dirt pancake where
      the player's terrain used to be. Terracing works a site toward buildable, not flat.
      Then: cut uphill, fill downhill, retain in the tier's material, before
      raising anything. *Test:* a house on a slope that doesn't look pasted on.
      **Not started, and not blocked on C1.** Audited at 0.12.1 and confirmed absent: the
      digger cuts Terrace *plots*, which is a designated patch of ground from Phase B and
      a different thing from cutting a queued building's footprint before it is raised.
      What 0.12.1 did add is the much smaller neighbour of this step: the builder now cuts
      back grass, bushes, saplings and trees inside the footprint. It deliberately does not
      touch soil, sand, gravel or rock, because that is this step and it belongs to the
      digger.

---

## Phase D: The brain  *(M2)*

- [x] **D1 · Needs model:** scored, ranked need list. Starvation 1000, exposure 800,
      homelessness 400, profession gap 200, upgrade 60, expansion 20.
      *0.23.0: the readout exists* (`/ff village people`): starvation, homelessness,
      profession gap and room to grow, scored on that scale. Upgrade is not scored until
      D5 has a planner to read it. It informs the labour allocator and, from 0.25.0, the
      build planner (D5). Exposure moved to E10, which is where heat gets measured.
- [x] **D2 · Daily tick:** one server pass per in-game day per loaded village, hung off the
      calendar's day boundary. *Test:* `/ff skip 5`, log narrates five days of decisions.
      *0.28.0: the day log.* Each village keeps its last `Logging.DayLogLines` decisions,
      saved with it, and `/ff village log [days] [category]` reads them: a summary line
      when each day closes (tier, people, food eaten against needed, stores, what is going
      up and what holds it), and the reasons behind each choice the day made (the tier
      gate's verdict, why nobody new came, why no job changed, what it decided to build or
      why not). The same lines go to the mod's own log file (below).
      **The mod's log file** (Corey, December 2026, "troubleshoot just by opening a world and
      letting it run"): `Logs/foundriesfrontiers.log`, the last session's kept as
      `.prev.log`. Header with the mod and game versions, every mod loaded and the whole
      config; every older [F&F] line copied in (debug ones included); categories with
      Off/Info/Verbose levels in config and `/ff log level`; a status line for every loaded
      village and villager every five real minutes, with the perf table; a villager trying
      to walk without getting anywhere for two minutes logged as stuck; task starts and
      stops at Verbose; repeats counted rather than written; `/ff log mark <note>` to flag a
      moment. Capped at 50 MB a session.
- [x] **D3 · Grid and streets:** 7-block cells, 2-block streets, 8-cell modules, street
      laying, waypoints dropped as it paves (so pathfinding improves as a village develops).
      Culture changes the rule: Norman lays streets first, Norse clusters round the longhouse.
      *0.29.0: streets, as routes* (`src/Village/VillageRegistry.Streets.cs`). Each finished
      building gets one street a day, routed (A*, by column) from the ground outside its door
      to the nearest street or to the edge of the square, and queued two wide. A builder
      with no site to work paves it (`AiTaskVillagerPaver`, task `ffpaver`): trampled earth
      below tier 3, stone path from tier 3, each block paid for at the catalogue's price.
      A street only replaces plain ground (soil, forest floor, gravel, sand), never ice,
      clay, peat, ore, a block entity, a plot in use, anything in a land claim, or a column
      with a tree on it. New buildings face the nearest street within 12 blocks.
      `/ff village info` shows the streets.
      **Cut, and said so:** the grid of 7-block cells and 8-cell modules is not built.
      Streets grow from what is there rather than being laid out first, which reads more
      like the villages this is meant to feel like, and nothing yet needs the cells.
      Waypoints are not built either: **the pathfinder does not prefer streets.** A uniform
      cost for leaving them would add search work to every walk, and that trade is E17's
      to make. Culture rules (Norman streets first) are not in.
      **Limits to know:** columns queued but not yet paved can be built over, which leaves a
      gap; finding the facing scans every paved column per candidate, which E17 should
      measure.
- [x] **D3a · Party walls and formations (Corey, December 2026):** houses that join up,
      and a set of ways a culture puts houses together, chosen as an option at siting.
      *0.29.0, the party wall half:* `blankSides` exists in the manifest and siting reads
      it. A house with a blank side first tries standing hard against another house's blank
      wall, both facing the same way, on the same floor level, scored well above a random
      spot (`Formations.JoinBonus`). Both sites remember the join, a joined house is never
      upgraded (an upgrade grows on every side, into the neighbour), and the join is let go
      if the second house is given up before a block is laid. `hovel-emberkin-c` was redrawn
      to face north like every other blueprint, with its shutter moved to the back, so both
      its side walls are blank and a row of them is a terrace.
      **Not built:** formation files (pair, court, ring, farmstead), and the BlueprintForge
      check that a blank side really has no opening. One blueprint has blank sides, so
      Emberkin is the only culture that can make a row at all.
      **Where it stands:** the Party Wall House (`hovel-emberkin-c`) was drawn with a blank
      west wall so the next house could be built against it, but nothing in `src` knows a
      side is blank. Every building gets its own plot with a gap, so today it is just a
      house with no window on one side.
      **Blank sides.** A blueprint declares them in its manifest (`blankSides: ["west"]`,
      in the blueprint's own north-up frame) and the BlueprintForge checker refuses one
      with a door, shutter or hole on a side it calls blank. Siting turns the list with the
      building, the same way it turns the door.
      **Formations** are data, not code: one file per formation, read from a folder the way
      cultures are, so a mod can add one. Each is a small layout of slots (cell offset,
      facing, which sides touch) and the cultures that use it. A first set:
      - *Detached:* one house, one plot. Today's behaviour and the fallback for all.
      - *Pair:* two houses back to back on their blank walls. Norman along a street.
      - *Terrace:* three to five in a row on a street, Emberkin. The middle units need a
        blueprint blank on both sides, which none is yet.
      - *Court cluster:* three or four houses round a shared yard with one way in, Emberkin.
      - *Farmstead:* a house end on to a byre or barn, sharing the gable. Norse and Norman,
        and the farmstead D4 already puts out among the fields.
      - *Ring:* houses round a fire or a great tree, doors facing in. Woodfolk.
      **How a formation is built.** It is sited as one multi-cell site and all of it is
      claimed then, so the ground stays free for the units still to come; units are built
      one at a time as beds are needed. The whole formation needs its land checked
      against claims and level enough at siting, not unit by unit.
      **Two walls touching, not one wall shared, at first.** Each house keeps its own blank
      wall and the next is built against it with no gap. A truly shared wall (the second
      house drawn without it) saves blocks, but the first house's room only seals once the
      second is up, and if it never comes the first is open to the weather. Revisit once
      two-wall terraces work in game.
      **Upgrades.** A unit upgrades in place only if the new blueprint keeps the same blank
      sides and fits the same cell; otherwise it stays as it is. Tear-down-and-rebuild of
      one unit in a row is the case to test.
      **Rotation and footprints.** Formations sit on the D3 grid, so units must be sized to
      it (tier 1 is 7 x 7, a cell). Tier 2 houses grew past a cell in 0.27.x, so a tier 2
      terrace needs its own narrow-fronted blueprints rather than the current ones.
- [x] **D4 · Site selection:** **RISK.** Interior cells for buildings, peripheral for plots,
      and off-grid for what must follow terrain, like a quarry against rock or a well at the water table.
      **Districts (Corey, December 2026).** The first farm a village sites makes its
      neighbourhood the farming district, and most later fields go there; the same for
      housing and for crafting (workshops, kilns, the forge). Not absolute: a house or two
      in the farming and crafting districts is right, and reads as a farmstead or a
      smith living over the shop. Extraction plots still follow the ground they need.
      *0.24.0: districts exist* (`src/Village/VillageRegistry.Districts.cs`). Each
      district is anchored on its oldest building or plot, every build site records the
      district it was sited for, and siting scores pull toward the own district and away
      from the others; 15% of houses go to the farming or crafting district, two at most
      in each. The grid, streets and interior-versus-periphery cells are still not built.
      *0.29.0:* a building in sight of a street scores `Streets.StreetPull` more, so a
      village fills in along its streets. Interior and periphery are the districts' job;
      there are no cells (see D3).
- [x] **D5 · Build planner:** need → culture catalogue → affordable → sited → enqueued.
      *0.25.0:* `VillageRegistry.Planner.cs`. Each building is scored by the shortage it
      answers (beds short 400 each, room to grow 100, first store 300, first fire 250, a
      trade without a station 250 or 150, first civic 30), then tier, beds, taste and copies
      built. A building with no reason is not built. `/ff village plan` shows it all.
      **Replaces `BuildingCatalogue.ChooseFor`, it does not extend it.** That method ranks
      a fixed need order with no idea what the village is short of, which is the whole job
      of D1 and this step. 0.12.1 stopped it wanting housing forever, which it did by
      ranking need alone, so that a village with no workshop no longer builds a fifth
      hovel instead. That is a floor under the behaviour, not a planner.
- [x] **D6 · Labour allocator:** target headcount per trade, the authored aptitude matrix,
      crisis tasking. *Test:* starve a village, watch the smith farm badly.
      *0.23.0, partly:* a config table of trades by tier, minimum and share
      (`Population.Labour`) sets the targets; newcomers and grown children take the trade
      furthest short; at most one job change a day; in a famine one non-food worker a day
      moves to farming, up to half the grown-ups. No aptitude matrix: everybody is equally
      good at everything, so the smith farms exactly as well as a farmer.
      *0.29.0: the aptitude matrix* (`config/aptitude.json`, `src/Core/Aptitude.cs`). Every
      villager has the trade they trained in and the one they work; their work rate is
      multiplied by how well the first does the second: 1 for the same trade, a family
      figure for neighbours (fields, kitchen, timber, ground, fire, cloth, arms, talk), a
      named pair where one is written, 0.5 otherwise, never below 0.3. After 14 days in a
      trade they are trained in it. In a famine the allocator moves whoever farms best; in
      ordinary rebalancing it moves the trade with most to spare and uses aptitude to choose
      who. The figures are authored, not measured: there is nothing in the game to read
      them from.
- [x] **D7 · Population:** *0.23.0.* Villagers eat (game rate, cooked value), go hungry,
      work slower and in the end walk away; newcomers walk in or are born when there is a
      spare bed and food in store; children grow up over a week. The founding kit's
      saplings and breeding pairs are still not given. Original line:
      immigration on surplus plus a free bed, and the founding kit
      (seed, saplings, breeding pairs).
- [x] **D8 · Cell churn:** a tier-1 field beside the houses relocates outward when that
      ground becomes valuable. What makes a village densify rather than merely spread.
      *0.29.0* (`src/Village/VillageRegistry.Churn.cs`). When a house finds nowhere to
      stand, the nearest tilled field in the inner half of the claim with no crop and nobody
      working it goes back to soil (same fertility, dead crops cleared without drops) and is
      given up, and its ground is held for houses for 7 days. One at a time: no second field
      moves while held ground is still unbuilt. Fields on a slope a house would refuse are
      left alone. Pastures do not move yet.

---

## Phase E: The ladder  *(M3)*

- [x] **E1 · Tiers and gates:** definitions, conditions, sustained-hold check, all config.
      *0.26.0:* `VillageRegistry.Tiers.cs`. Population, beds, required needs and buildings,
      food grown against needed, and the 70% building standard (Corey: "70% tier 1 before
      tier 2"), held three loaded days; failing the own tier's gate fourteen days drops one.
      Stock gates and coverage (heat, walls, every trade staffed) are not in yet: heat waits
      on E10, walls on E2.
      Every gate reads three kinds of condition, and all three matter:
      **stock** (clay ≥ 200), **flow** (food surplus ≥ 20/day for 10 days, which is why
      B2's measured rate had to be honest), and **coverage** (every bed heated, claim
      enclosed, every trade staffed).
      *Added:* a **housing standard** on every gate, at least 70% of dwellings built to
      the previous tier's material or better, config as `HousingStandardFraction`.
      Without it nothing ever forces a village to replace what it already has, and a
      tier-4 settlement could be a field of tier-0 hovels with a bloomery beside them.
      The gates as written only ask whether *new* things exist. This is what makes the
      whole-village rebuild mandatory, and the rebuild is the single most legible thing
      the ladder can show a player who has been away. Deliberately not 100%: one stubborn
      old hovel in the corner of a stone town is character.
- [~] **E2 · Per-tier dwellings and walls:** one dwelling and one perimeter per tier, 0–4,
      two cultures. Tier-1 wall is stakes with gaps; tier-4 is mortared stone.
      The perimeter is now its own item, E2a.
      *Status at 0.40.0:* dwellings for tiers 0 and 1 (0.15.0) and tier 2 (0.27.0) for every
      culture. **Left:** tier 3 (fired brick) and tier 4 (stone) dwellings.
- [ ] **E2a · Defences (Corey, December 2026):** walls, gates, a gatehouse, guard towers
      and watch posts, per tier and per culture. Nothing here is started.
      **The wall is a line, not a building.** It follows the edge of the village's own
      claim, so like streets (D3) it is traced by a route finder and stamped from small
      pieces: a straight run, an outside corner, an inside corner, a step for a slope, and
      a gap where a street crosses. Each piece is a BlueprintForge spec. Only the gatehouse
      and towers are whole buildings sited on the line.
      **Where it may go.** Inside the village's claim and nowhere else: the ground belongs
      to the player. It never closes a road or path a player uses without a gate in it, and
      it never runs through a claim of anyone else's.
      **By tier, before culture:**
      - Tier 1: a stake line with gaps and a gap for a gate. Marks the edge, stops nothing.
      - Tier 2: a palisade of logs with a timber gate, and a watch platform by it for the
        spearmen.
      - Tier 3: a palisade on an earth bank, a gatehouse with a door that shuts at night,
        and towers at the corners for the archers.
      - Tier 4: mortared stone curtain wall, stone gatehouse and towers.
      **By culture:** Norse an earth rampart and palisade; Norman palisade to motte and
      then stone; Emberkin rammed earth walls with a gate court; Woodfolk a thorn hedge and
      timber, never quarried stone, in line with their refusal of quarries.
      **Growth.** A village that outgrows its wall builds the new line outside before it
      takes down the old, a piece at a time, never leaving a gap overnight. The old line is
      demolished through the build pipeline with the material returned, not deleted.
      **What it is for.** Enclosed, lit ground is E11's spawn suppression, and the gate and
      towers are where E12's garrison stands. Gates are doors the villagers already open;
      the gatehouse door is shut at dusk by the watch.
      **Planner and gates.** `Defence` is already a manifest need. The D5 planner wants the
      wall after an attack, at the tier that brings the next wall, or with a rift nearby;
      walls of the tier are a tier gate condition (E1 already names walls, waiting on this).
      **Costs** are a large share of a tier's income; price them with the pricer and add
      them to `docs/TIER_BUDGET.md` before deciding how much wall a tier can afford.
      **Order:** after D3 (streets set where the gates go) and D4 (the claim's shape is the
      town's), before E12 (soldiers need posts).
      *0.27.0, tier 2 dwellings:* three two-bed timber houses and a hall per culture, plus a
      shared store shed and village hearth, with upgrade links from every tier 1 building.
      Walls are not started.
      *0.27.1:* every tier 1 and tier 2 house seals as a room (shutters for windows, smoke
      holes roofed over), ridges sit on their slopes, and tier 2 has wall plates, eaves and
      vigas. This is the room E10's warmth will read.
      *0.27.2:* pitched tier 2 roofs carry a barge (a row past each gable end), and cob and
      rammed earth walls are weathered with patches and lift bands (`tools/BlueprintForge/weather.js`).
      *0.27.3:* more of it, a dry packed dirt patch in cob and a dark band in rammed earth.
- [~] **E3 · Infrastructure buildings:** woodshed, well, compost yard, smokehouse, granary,
      cellar, lamp posts, market, workshops. Roughly two thirds of the ~40-building catalogue.
      *Status at 0.40.0:* built: wells (0.14.0), street lights (0.30.0), a tier 2 store shed
      and village hearth (0.27.0), the storehouse in its own storage building with the
      trader's stall (0.36.0), and workshops with their jobs: smithy (0.32.0), infirmary
      (0.38.0), tailor's shop and leatherworks (0.39.0), preserving house (0.40.0).
      **Left:** woodshed, compost yard, smokehouse, granary, cellar, and the workshops of
      the E7 trades still to come.
      **Workshops arrive with the work that needs them (Corey, December 2026), not ahead of
      it.** Today no job reads a workstation: `HasStationFor` is asked only by the D5
      planner. A workshop schematic shipped now would be built, admired and never used. So
      each workshop lands in the same version as the job that works at its station (the
      potter's kiln when firing is a job, the smith's forge with E6), with its manifest
      entry setting `houses` to that trade. That is all the planner needs: it then wants
      the workshop as soon as a villager of the trade has no station, and the crafting
      district (D4) appears around the first one.
- [x] **E4 · Woodlot:** planted plot, forester replaces lumberjack at tier 2, sapling and
      seed recoup tuned so renewables trend stable rather than draining.
      *The woodlot lays its own ground.* The blueprint includes a soil base under the
      planting grid, so a village founded on bare rock is not permanently wood-locked: it
      digs earth, lays a bed, and grows its own timber. Deliberately **not** touching how
      trees and fertility work, because vanilla tree growth does not read fertility and
      there is no reason to invent that. Soil here is a requirement for planting at all,
      not a yield modifier.
      A stone village still has to get its first saplings from somewhere, which means
      trade, and that is a fine thing for it to need.
      *0.30.0, partly.* Saplings the replanting had no spot for are kept (up to 24) and planted
      in rows in a woodlot with no tree left; the forester replaces the lumberjack at tier 2
      (`maxTier` on a trade share). *0.31.0:* the soil bed. A woodlot with no soil anywhere
      on its planting grid lays one soil block on bare rock, cracked rock, gravel, sand or
      regolith (never ore, a meteorite or ice) under each kept sapling, paid 1.5 earth from
      the store's resource table, only when it can pay and has a sapling to plant.
- [x] **E5 · Extraction points:** quarry, clay pit, mine head. **Confirmed readable:**
      `GenDeposits.Deposits` in `Vintagestory.ServerMods` exposes the deposit variants the
      prospecting pick uses, so mine-head yields really can be seeded from local geology.
      8–12% floor so nowhere is bricked; scales with tier.
      *0.22.0: the clay pit exists.* The potter cuts a small soil pit on a plot laid on a
      surface clay deposit and works a clay workings block at its centre, at the clay
      share surveyed under it, with a little earth now and then. The deposit itself is
      never dug. Quarry and mine
      head were already in place from B13. Still open here: tier scaling, and the "nowhere
      is bricked" floor, which clay deliberately does not have: a claim with no clay has
      none, and that is a reason to trade.
      *0.31.0:* the floor. A seam the survey found gives ore on at least
      `Work.MineOreChanceFloor` (8%) of shifts; a mine with no ore under it still gives none,
      since the ore has to be real. Tier scaling was already there: `MineDepthByVillageTier`
      deepens the survey with the tier, and tool tier sets the work rate and the ore gate.
- [~] **E6 · The craft chain:** *the tier gate on item forms already exists in
      `config/resources.json`: each pool lists the shapes its value can take and the tier
      that unlocks each. Planks at tier 2, fired brick at 3, iron at 4. This step is what
      makes those unlocks cost a workshop and a worker rather than just a number.*
      Then: charcoal burner → smith → tools, with **tool tier feeding
      back into everyone's work rate**. The loop that makes progression accelerate.
      *0.31.0, the gate only.* A village with no grown, loaded smith makes and hands out
      stone tools wherever the game has one (judged by the tool's material, since hoes,
      shovels and shears declare no tier); pickaxe, shears, chisel and hammer exist only in
      metal, so those come at copper. A smith is a trade from tier 2 (one at least). **Not
      built:** the smith has no job of his own (he stands idle and only unlocks metal),
      the forge, the charcoal burner.
      *0.32.0: the smith works.* A smithy (tier 2 workshop, every culture: plank shed, forge,
      copper anvil; 275 wood, 17.5 stone, 20 metal) is the smith's station. A smith with a
      hammer walks to the anvil, hammers (seraph "smithing", anvilhit sounds) for
      `Villager.SmithSecPerTool` (45 s) over pace, and one metal tool is paid and racked: bare
      hands first, then an upgrade to a worker holding a worse tool, keeping
      `SmithUpgradeMetalReserve` (20) metal back and two rack places free. Upgrades are
      swapped at a delivery, or off duty (Rest) for those who never deliver; the old tool is
      racked only unworn. The daily restock is now knapping (stone, or copper for the kinds
      with no stone tool) and leaves workers to a smith only while one is really working.
      Tools are ranked by metal (`WorldCatalogue.Rank`: copper 2, bronzes 3, iron 4, steel 5;
      scrap, gold, silver, ornate never chosen), since most kinds declare no tier. A lost anvil
      is put back at its recorded spot, paid. **Tier gates take `RequiredWorkshops`**: tier 3
      and up want a smithy with its anvil, to climb (not to stay), once the store has held the
      anvil's metal (latched); until then waived, so a village with no metal is not held.
- [~] **E7 · Remaining trades:** potter, mason, miller, baker, weaver, clothier, tanner,
      cook, preserver, angler. Each a subclass of B7 plus a workstation.
      *Status at 0.40.0:* clothier and tanner (shown as leatherworker) at 0.39.0 (E7a), the
      preserver at 0.40.0 (E8). The potter digs the clay pit (0.22.0) but fires nothing: no
      kiln job. **Left:** the potter's kiln, mason, miller, baker, weaver, cook, angler.
- [x] **E7a · Clothier and leatherworker (Corey, December 2026):** a town needs the trades
      that handle the rest of the game, not only food, stone and metal: a clothier making
      the game's clothes, and a leatherworker (tanning hides to leather, and the leather
      jerkin and other leather armour) so villagers are dressed for winter rather than in
      what the wardrobe gave them at spawn. Ties into E10 warmth: worn clothes are already
      read for warmth, so clothes made and handed out are what keeps a village out working
      in the cold. Real items from the store, worn down and replaced, like tools and the
      guards' armour (0.37.0), priced from the game's own recipes. Each with its workshop
      (tanning rack, loom or sewing table) in the same version as the job.
      **0.39.0, built, not run in game.** `VillageRegistry.Clothes.cs`, task `fftailor`.
      Each maker makes the warmest garment of the culture's wardrobe per slot (upper body,
      lower body, feet) that a grid recipe can price; a recipe with leather, hide, pelt or fur
      is the leatherworker's (the Tanner trade), the rest the clothier's. Two a day each, at
      most two waiting per slot, 10 cloth kept back. Villagers change off duty at the store.
      Clothes wear as a player's do (hours / 1296 while moving), but stop at half condition
      wherever nobody can make a replacement (no maker, no shop or no cloth), so villages
      below tier 2 never freeze in rags. New garments and spawn clothes are made at full
      condition: before this the game gave every spawn garment a random 0 to 0.4 the first
      time its warmth was read, so every villager has been in worn clothes since 0.30.
      The leatherworker also makes leather jerkins (body, legs) for a bare guard where chain
      cannot be had; chain replaces them. Workshops `tailorshop` (a reed mannequin) and
      `leatherworks` (a tool rack), tier 2; those stations count only inside their workshop,
      like the infirmary's beds. Labour: rows can carry `fromAdults`, a one-person floor:
      Smith 8 (with metal), Herbalist 8, Clothier 10, Tanner 12, Miner 14. Before this the
      shares used every adult at tier 2 before the smith's row, so no smithy and no tier 3.
      No tanning yet: leather comes from the store. Norse boots are all leather or fur, so a
      Norse village needs its leatherworker for boots.
- [~] **E8 · Preservation and winter:** smokehouse, village-only recipes, food buffer.
      *Test:* a village that survives its first winter.
      **0.40.0, built, not run in game.** Ledger food spoils (`VillageLedger.Food.cs`): the
      pool is held as lots, each with the game's own fresh and transition hours for the item
      it came in as (grain about three months, most vegetables ten to thirty days), aged while
      the storehouse is loaded at the rate the game would spoil food in that storehouse
      (InWorldContainer.GetPerishRate: room, walls, light, season), times the world's
      PerishSpeedModifier. Lost evenly over the transition, as the game does. Villages eat what
      rots first. The preserver (`VillageRegistry.Preserving.cs`, task `ffpreserver`, tier 2,
      one from eight adults) works at barrels in the `preservinghouse`: makes crocks from
      clay and seals only food that would rot before it is eaten; sealed food ages at 0.25,
      the game's sealed crock. Crock size (16 food) and the fat to seal one (1 food) are
      authored. `Preserving.Spoil` turns it all off. Caravans carry food's age with them.
      Old saves: the stock becomes one lot with the life of whatever was last put in.
      **0.41.0, winter planning, built, not run in game** (`VillageRegistry.Winter.cs`).
      Once a game day the climate at the village is sampled for every day of the coming year
      and turned into the game's own crop growth chance (BlockEntityFastForwardGrowth:
      1 + (T - 10) x 0.1 with the default farming config), smoothed over a week. From it:
      fields are sized for the year (the summer figure over the year's mean growth, capped
      at 2.5x, and only as many extra fields as there are farmers to work them), the
      farmers' share rises by the same factor up to 0.4 of the adults, taken from the
      foragers; and a village that expects to reach a lean spell short (stores less the
      measured daily loss, against up to 40 days of eating) takes no newcomers until the spell
      starts or it has a quarter over in hand. The start and end of each lean season are
      logged with the stores against the need. Thresholds (2.5 degrees as 0.25 growth, five
      days, 27 days' lookahead) are authored. `/ff village people` has a Winter line.
      **0.42.0, the curing house, built, not run in game** (`VillageRegistry.Curing.cs`,
      schematic `smokehouse`, tier 2, manifest `"provides": "curing"`; Corey: salt curing and
      smoking in one building). Raw meat lots are flagged at deposit from the game's own
      curedmeat barrel recipes. The preserver, at a curing house barrel, cures raw meat that
      would rot before it is eaten: with salt by the game's recipe (salt per meat, and the
      cured item's shelf life, a year in vanilla; the 480 sealed hours are not waited), and
      without salt smoked over wood (smoked life 2160 h and 0.25 wood a food are authored: the
      game has no smoking). At most half the preserver's day goes on meat. Salt is
      `Village.Salt`, filled from halite (anything that grinds to salt, two a stone) carried in
      while the village has a curing house standing or going up. The planner wants one when raw
      meat stood in the store in the last nine days and there is a preserver.
      Known gaps: caravans drop the raw meat flag (their meat arrives as ordinary food); the
      player's stall has no salt route; a curing house also counts as the preserver's workshop,
      so a village with one never builds the preserving house (crocks are made there too).
      Village-only recipes beyond these are not done.
- [~] **E9 · Fire tender:** hearths, torches and lamps as *maintained* state that burns down
      and needs refuelling. A failing village goes dark before anything else breaks.
      **Street and building lights (Corey, December 2026).** Towns light their streets and
      buildings so monsters do not spawn among the houses, and the fire tender goes round
      relighting them. What the game does, read from the 1.22.7 assets and decompiled (the
      full working is in `docs/vs-engine/03-entities-ai-pathfinding.md`, *Spawning, light
      and rifts*):
      - Drifters, shivers and bowtorn spawn only where **block light is 7 or less** at the
        cell they would stand in (`drifter.json`: `maxLightLevel: 7`, `OnlyBlockLight`;
        checked in `SystemTemporalStability.CanSpawnNearby`). Sunlight does not count.
      - **But under open sky they spawn only near a rift.** Where the cell's sunlight is 16
        or more (open to the sky), the same method lets them spawn by day only within 6
        blocks of a rift, at 7% odds, and by night only within 20. So on an open street the
        real job of light is keeping **rifts** away, and the 7 rule matters where there is a
        roof overhead: inside, porches, under eaves, a covered market.
      - **A rift cannot open where block light is 3 or more** at its cell or the two above
        (`ModSystemRifts.canSpawnRiftAt`). Rifts open 16 to 196 blocks from a player.
      - **Light spreads one level per block stepped**, through air, faces only, so its reach
        is a diamond, not a circle; a block in the way takes its own `lightAbsorption` off
        as well. Where two lights overlap the cell takes the brighter, they do not add
        (`ChunkIlluminator.CollectLightValuesForLightSource`, `RecalcBlockLightAtPos`).
        A torch at 14 therefore gives 8 or more within 6 steps and 3 or more within 11.
      - **What that means for spacing, worked out from the rule above, not measured:**
        keeping rifts out needs light 3 at the cell above the ground, 11 steps from the torch.
        A torch on a post at head height is one step above that cell, which leaves 10 across
        the ground, so on a two wide street a post about every 16 to 18 blocks. Keeping
        covered ground at 8 needs every spot within 6 steps, 5 across the ground from a torch
        on a wall, so under a long roof a light about every 6 to 8. Check both in game with the F3 light readout before fixing a number.
      - **Temporal storms override all of it.** During a storm the light seen by the spawn
        check is scaled down towards zero (`stormGlitchStrength`), so no lighting stops
        storm spawns. That is a defence problem, not a lighting one.
      - Wolves, bears and hyenas are also in the hostile group; their light rules have not
        been read. Check before claiming lights keep them off.
      - A lit torch gives light 14 (cloth 15) (`blocktypes/wood/torch.json`, `lightHsv`).
      - **Torches burn out**: crude after 24 in-game hours, basic 48, cloth 72, into a
        `burnedout` block that drops nothing. That is the fire tender's job: an unattended
        village goes dark within two or three days.
      - **A torch in a torch holder never burns out.** `BlockEntityTorchHolder` is an empty
        class, the filled holder is a plain block at light 14, and nothing changes it back;
        only a player taking the torch out empties it (`BlockTorchHolder`). One basic torch
        in a holder is light for good, so a street of holders takes that street off the fire
        tender's round. That makes holders the point where lighting stops being a chore.
      - **Holders come with metal (Corey, December 2026), which is tier 3** (`ingot-copper`
        and `ingot-tinbronze` unlock at 3 in `resources.json`). The game's recipe is two
        brass plates for two holders (`recipes/grid/torchholder.json`), and **brass is not a
        form in `resources.json` at any tier**. Either add brass at tier 3 or later, or price
        the holder some other way; check with the pricer before drawing one.
      - **The rift ward** (`BlockEntityRiftWard`) turns away 97.5% of rifts that try to open
        within 50 blocks of it while fuelled. A village-scale answer for a later tier; its
        recipe and fuel have not been read.
      **In blueprints:** torches on the outside walls of every home by the door, and on
      the corners of the larger ones, so the houses themselves light the town (Corey,
      December 2026); inside where a room would otherwise be dark. Drawn as
      `torch-*-lit-*` in the spec, and from tier 3 as filled holders. They are on the
      fire tender's round like any other light. An outside torch is on open ground, so its
      first job is the rift rule (3 or more), and it lights the doorway and eaves, which are
      covered ground, to 8 or more.
      **Fittings, not structure.** A torch that burns out in two days in a village with no
      fire tender yet leaves a row of dead torches that reads as a ruin. So the outside
      torches are marked in the spec as fittings the village places only once it has a fire
      tender and a torch in store, not built with the walls. A burned out torch by a door
      later is then honest: it is what a village in trouble looks like. Check before drawing them
      that a schematic places a lit torch with its burn timer running (it has a block entity
      for the transient change) and that the checker accepts a wall-attached block, which
      needs the wall it hangs on (`BlockTorch` breaks when its support goes).
      **On streets:** streets are a route finder, not schematics (D3), so street lights are a
      fitting the street layer drops at a spacing: a post with a torch on top, and from
      tier 3 a holder. The spacing comes from the rule above, checked in game.
      **The fire tender's round:** a list of the village's lights (every one it placed,
      recorded when placed, never found by scanning for torch blocks, or it would claim a
      player's). Each evening it walks the round, and at a burned out or missing one takes a
      torch from the store, walks to it, and swaps it for a lit one. The torch is a real item
      paid from the ledger (`recipes/grid/torch.json`: two dry grass and a stick make a basic
      torch, the 48 hour one); the walk is
      real, per the rule that magic which moves a villager is not cheap. A village with no
      fire tender, or no torches in store, goes dark, and that darkness is the first visible
      sign of a failing village this item asks for. **The trade must exist in
      `villager.json`'s variant group** (bug class 7), or the task refuses forever.
      **A torch in hand (Corey, December 2026).** The fire tender walks the round carrying a
      lit torch, so the streets light up as they pass. Decompiled: an entity's light is
      `Entity.LightHsv`, which `EntityPlayer` works out from the item in either hand and
      `EntityAgent` does not, so `FFVillager` overrides it the same way. **It is a picture,
      not light.** Entity light is gathered by `SystemRenderPlayerEffects` on the client
      for drawing only; it never enters the chunk's block light, so a carried torch does
      not stop a spawn or a rift. The fixed lights do that. Whether a torch carried in an
      inventory slot burns out the way a placed one does has not been checked.
      **The night watch (Corey, December 2026).** At tiers 0 and 1 the fire tender is also
      the watch: the person who walks the round at dusk is already out, awake and carrying
      a light, which is what a watchman is (they were often the lamplighter too). After the
      round they keep watch by the commons fire, and on a hostile in sight they raise the
      alarm, which pulls the bold villagers to the fight through the existing reaction
      task. No extra trade, so no hands taken from a village of four that needs every one.
      This is where the garrison grows from (E12).
      *0.30.0, torches only* (`VillageRegistry.Lights.cs`, task `fffiretender`). Lights
      planned 10 apart beside streets (worked out on paper, check with F3), placed and relit
      by the fire tender, paid as the unlit torch the recipes make, held off in rain or snow
      under open sky. **Not built:** hearths and lamps as maintained state, lights on
      buildings, the night watch beyond what E12's guards do.
      *0.31.0: hearths.* On a day colder than `Lights.HearthsBelowC` (10) the fire tender
      loads the firepits the village's builders placed (recorded at placement in
      `VillageBuildSite.HearthSpots`, backfilled once for older sites) with firewood from
      the store, up to 8, and lights them the way a firestarter does (canIgniteFuel, or the
      pit burns one piece and stops). Firewood burns 24 s, 96 s with nothing cooking, and is
      1 wood, so a loaded cold hearth burns about 37 an hour: capped at
      `Lights.HearthWoodPerDay` (24) a day. A pit with something cooking is left alone; one
      whose wood went faster than fire can burn it is left 20 minutes. **Open:** fires go
      out at night, because the tender sleeps. *0.32.0:* the fire tender works the night shift
      (`VillageSchedule.ForTrade`: Work and Sleep swapped), so fires and lights are kept
      through the night and the pits go out in the working day instead.
- [x] **E10 · Heat and light coverage:** detect whether a bed has a heat source in range and
      how much of a claim is lit. Both are tier gates and both need real queries.
      *From D1:* the exposure need (score 800 in D1's scale) is scored here, once heat
      is measured, and feeds the planner and labour allocator like the other needs.
      **Villagers feel the cold the way a player does (Corey, December 2026).** Rather than
      a coverage percentage alone, each villager carries the same body temperature the
      player has, driven by the same inputs: the season and the climate at their position,
      whether they stand in an enclosed room, and heat sources in range. The figures come
      from the engine's own body temperature behaviour and heat source interface, decompiled
      first and written up in `docs/vs-engine/` (there is no file on it yet), never typed.
      A cold villager works slower (the same `WorkPace` hook hunger uses), sleeps badly in
      an unheated bed and, in a hard winter, leaves; a village that cannot keep its people
      warm loses them the way a hungry one does.
      **The schematics carry their own heat.** From tier 1, every dwelling has a hearth or
      firepit within heating range of every bed, the commons firepit warms the square, and
      a shelter at tier 0 sleeps by the campfire. `tools/BlueprintForge`'s checker refuses a
      dwelling spec with a bed out of range of its heat source, the same way it refuses a
      wall of non-solid blocks, so no schematic ships that cannot keep its sleepers warm.
      A fire only heats while it burns, which is E9's fire tender keeping it fed from the
      village's firewood. Once this measures something, D1 scores exposure and the D5
      planner wants a heated bed the way it wants a bed: cold sleepers become demand.
      *0.30.0* (`FFVillager.Warmth.cs`, `VillageRegistry.Warmth.cs`, task `ffwarmup`). The
      engine's body temperature sum, reproduced for villagers since the engine skips
      non-players. Cold slows work; a cold villager with a bed in a sealed room goes in to
      warm up; one with none who freezes 3 hours a day for 3 days leaves. Tier gate from 2:
      70% of beds in sealed rooms. Light coverage is sampled for the readout only.
- [x] **E11 · Claim spawn suppression:** lit, enclosed ground suppresses hostile spawns, so
      completing the defensive work visibly changes what nights are like.
      *0.29.0* (`src/Village/VillageRegistry.Spawns.cs`). The engine's own
      `OnTrySpawnEntity`, with vanilla's own test (runtime group "hostile", as its story
      structures use): no hostile spawns inside or two blocks round a standing or rising
      building, within two blocks of a street, or on the square. Temporal storm spawns do not
      pass through that event, so the storm still brings drifters into the streets. **Walls
      are not in this yet**, because there are none (E2a); when there are, the ground inside
      them joins it. `/ff village info` counts what was kept off today.
- [~] **E12 · Guards:** posts, day and night watch, gear made by the smith from real metal.
      Temporal storms are the recurring test the base game already schedules for us.
      **The garrison (Corey, December 2026).** It grows out of E9's night watch and splits
      into three units, in the order `EnumTrade` already gives them and the materials allow.
      All three are in `villager.json`'s variant group; none has any work yet.
      - *Spearmen, tier 2.* A spear is wood and stone. They hold a gate, a street or a line
        with reach. The watch becomes this when the village can spare a full-time hand.
      - *Archers, tier 3.* Bow, string and a supply of arrows the village has to make. They
        shoot from walls and towers. **The riskiest to build**: the game has ranged attack
        AI (the bowtorn uses it), but a villager shooting into a fight full of villagers is
        a friendly fire problem nobody has looked at yet.
      - *Swordsmen, tier 4.* Real metal from the smith. They patrol and chase.
      **Rules:**
      - Garrison size comes from the village, not a fixed number: about one per eight to
        ten people, raised after an attack or with a rift nearby. It is a labour allocator
        decision (D6), so soldiers compete for people with every other trade.
      - Soldiers eat and make nothing, and the ledger shows it. That is the brake on a
        village arming itself.
      - Gear is real items in the store, made and worn down, per the tool gate rule.
      - **E13 comes first.** Until a killed villager leaves the roster nothing a guard
        prevents is real, and guards are decoration.
      - Light does nothing in a temporal storm (E9), so the storm is the garrison's test.
      *0.30.0, partly* (`FFVillager.Watch.cs`, task `ffguard`). Spearmen from tier 2 and
      swordsmen from tier 4, a tenth of the village each. A guard watches every 3 s, awake or
      asleep, for any kind the game spawns as hostile, inside the claim and within 4 blocks of
      their height, and takes it on through `ffreact`; one they fail to reach three times is
      let be for five minutes. By day they walk between the lights. **Not built:** posts,
      archers (no ranged work), a garrison raised after an attack.
      *0.37.0: armour from the smith* (`VillageRegistry.Armour.cs`, `FFVillager.Armour.cs`).
      With no worker needing a tool, the smith makes chain armour (head, body, legs) in the
      metal the tier allows a guard's spear, priced from the game's grid recipe in two pools
      (chain in metal, the leather jerkin in cloth; a copper body is about 88 metal and 42
      cloth by the recipe, not measured in game), one piece a day (`Guards.ArmourPiecesPerDay`,
      authored), into an armour store of whole stacks. Guards walk to the storehouse to put
      it on. The game applies armour to players only, so its reduction
      (`ModSystemWearableStats.handleDamaged`) is reproduced on the villager's health
      `onDamaged`, without shields, clothing tear or the walk speed penalty. A guard who
      changes trade or leaves hands the armour back; one who dies drops it.
- [x] **E13 · Death and attrition:** a killed villager is removed from the roster, their bed
      and workstation freed, their trade knowledge potentially lost. Feeds decline.
      *0.29.0.* Leaving the roster and the plot rolls on death was already there. Added:
      bed and workstation freed at the moment of death rather than at the next bed check, a
      death count and the day of the last one on the village, and a day log line naming who
      died, of what trade, killed by what, and whether anyone loaded still knows the trade.
      Decline follows from the roster: fewer people fail the tier gate.
- [x] **E14 · Wounds and the healer:** persistent wounds cut work rate; an infirmary turns a
      raid that costs eight people into one that costs three.
      *0.30.0, partly* (`FFVillager.Wounds.cs`, task `ffhealer`). A killing blow is survived
      on 1 hp at 60% with a healer within 64 blocks, once in 3 days; a wound slows work and
      heals in 6 days, three times faster for a day after tending. **No infirmary building**:
      the healer walks to the wounded. Odds authored, not measured.
      *0.38.0: the infirmary and the herbalist* (`VillageRegistry.Infirmary.cs`, task
      `ffconvalesce`). The Healer trade is shown as the herbalist (the enum stays, it is the
      save format). A tier 2 workshop, every culture, a plank shed with four straw beds;
      straw bedding inside a finished Healer workshop is the station, and only that counts.
      A village keeps one herbalist from 8 adults (`Wounds.HerbalistFromAdults`; the shares
      alone never reached the Healer row). A villager wounded past 0.4 lies up on a straw bed
      in waking hours, healing twice as fast there, until down to 0.2, coming back after
      the night. With an infirmary and a herbalist, a killing blow is survived at 0.8
      anywhere in the village. All four numbers authored.
- [x] **E15 · Worldgen village placement:** villages generate, gated on temperature, rainfall
      and forest density per culture, semi-rare with configurable density. **Until this exists
      every village is one you typed a command to create.**
      *0.30.0* (`VillageRegistry.Worldgen.cs`). Not a worldgen pass: a main-thread check a
      cell at a time near players, only on map regions generated since the mod was added, and
      never near a land claim, a generated structure or a player's block entity.
- [x] **E16 · Claim growth:** a village annexes adjacent land when it needs a plot and has
      none, up to a cap, so expansion is visible rather than fixed at worldgen.
      *0.29.0* (`src/Village/VillageRegistry.Annex.cs`). Three observed days running with no
      room for a house (after moving a field out failed) or a field, pasture or woodlot, and
      the claim grows 4 blocks. The cap is the largest tier's claim, which is what founding
      already spaces villages for, so two grown claims still cannot meet. Clay, terrace,
      quarry and mine ground are not reasons: more land of the same kind is no answer.
- [ ] **E17 · Performance budget:** profile a loaded village of 25–30 with jobs running.
      Measure ms/tick for pathfinding, the brain, and entity count. **If a single village
      can't run at a sane cost, several systems get cheaper before Phase F, not after.**
- [ ] **E18 · Pacing pass:** first real balance work, including the rule that **metal gates
      advancement but never survival**. *Test:* `/ff skip 120` on rich and poor geology.

---

- [x] **E18a · Foragers' trickle (Corey, December 2026):** each grown loaded forager brings in
      `Population.ForagerTrickle` (0.1) of every pool but food a day, so a village with no ore
      or clay is slow rather than shut out; foragers are capped by tier with
      `TradeShare.MaxCountByTier` (4, 4, 3, 2, 2, 1). Authored numbers. Four foragers is 0.4
      metal a day: about 15 days for a copper pickaxe, 50 for the smithy's anvil.
- [~] **E19 · Caravans and traders (Corey, December 2026, pulled forward from 1.1 and G8):**
      *0.33.0, built:* caravans village to village (`VillageRegistry.Caravans.cs`): a village
      of `Caravans.MinTier` or more, short of a pool (under half of `WantPerHead` per head),
      buys from the nearest village in `TradeRangeBlocks` with it to spare (over one and a half
      times), paying in its own surplus at the seller's scarcity prices, if the buyer thinks it
      fair by its own. One or two traders (the Trader trade, foraging at home, else spare
      hands by the labour plan) and guards (always leaving one home) carry the payment out and
      the goods home. Out of every player's range they are saved entities and the record walks
      on at the pace measured while watched; near a player they are put back, with new entity
      ids and the roster following. A member killed drops what they carried. Worn routes
      (`VillageRegistry.Roads.cs`): more than 5 trips a dirt path, more than 10 a stone road
      paid from surplus, cut through hills (open cut to 3 deep, a 3 high tunnel past that),
      natural ground only, round claims, water, ore and anything built, `RoadsForm` off to stop
      it. `/ff village caravans [send [id]]`. Rafts (0.34.0, `VillageRegistry.Crossing.cs`): one kit
      per two people paid at departure from recipe prices, launched, boarded, paddled and
      landed in sight, two Harmony patches on caravan-tagged rafts only. The player's trader stall (0.35.0, `VillageRegistry.Stall.cs`): a Trader at the
      storehouse by day, credit tab per player, coin at towns. The storehouse in its own storage building with the stall
      outside, and the courier (0.36.0). *Not built yet:* the
      player's trader stall's tab for work done with barter and coin, guards guarding on the road
      (they fight back when attacked), lit tunnels.
      most villages will have no ore or clay under them, and scarcity is only worth having
      if there is a way to trade across it. Decided:
      *Travel: walk when seen.* A caravan is real villagers wherever a player has the ground
      loaded: you can meet it, follow it, rob it. Out of everyone's range it advances along
      its route on a clock at its walking speed, as a saved record (who, carrying what, how
      far along). Loading a route to keep it walking would stall chunk loading for everyone,
      the founding lesson. When the record's position comes into someone's loaded ground
      the members are put back into the world there; when they leave it they are taken out
      again and the record carries on. Their identity (name, health, carried goods, home)
      lives in the record, not in an entity frozen in an unloaded chunk.
      *Who goes:* one or two traders with the goods, and a guard or two from the village's
      guards (spearmen, swordsmen) when it has any. They are away from home for the trip,
      not lost to the roster.
      *What is traded:* a village short of a pool (metal and clay first, then anything a
      build or the smith is waiting on) buys from a village within range that has surplus
      of it, and pays in its own surplus. Prices from scarcity: each pool is worth more
      where there is less of it per head, so a metal village sells metal dear to a village
      with none and buys its stone cheap. The goods travel as real stacks in the traders'
      hands (ingots or ore for metal, clay, planks, cloth), deposited at the far storehouse.
      *Risk: goods can be lost.* A caravan villager who dies drops what they carried where
      they fell, and the trade fails; the buyer has already paid, which is the risk of
      sending one. Robbing a caravan will matter for standing once relations exist (G).
      *The player's trader:* a stall at each village from some tier, staffed in the day,
      where the player buys and sells against the village's ledger at the same scarcity
      prices. Coin or barter decided when it is built.
      *Decided after (Corey, December 2026):*
      - Worn routes: a route travelled more than 5 times wears a dirt path, more than 10 a
        road. The route goes round player-made structures and land claims and keeps to
        sensible grades; through a hill rather than over it (see the open question below).
      - Water is crossed by boat. The game has boat-raft and boat-sailed entities.
      - When a caravan is attacked its guards fight and the traders and goods run.
      - Village to village is barter, pool for pool. With the player: barter at a small
        village, coin at a larger town (the game's own coin: gear-rusty carries a currency
        attribute), and a tab per village for work done there.
      - Tunnels: roads go through hills freely (Corey's call, December 2026, knowingly past
        the ground rule for roads only). Never inside a land claim or through a player build.
      - Roads forming at all is a config switch (`Caravans.RoadsForm`), for players who do
        not want the world between villages changed. Off, caravans still trade and walk.
      *Open:* the trade range (about three cells, 2,300 blocks, as a first number).

## Phase F: Persistence  *(M4)*

- [ ] **F1a · Projected yield:** what a village *should* produce, computed from its own
      workers, plots, tier and tools rather than from measurement. This is what an
      unvisited village grows on, and what measured flow is blended against by confidence.
      Without it a village nobody has walked past can never advance. Depends on B5 plots
      and D6 labour, so it cannot move earlier than this.
- [ ] **F1 · Fast-forward:** **RISK.** Self-calibrated rates from B2's measured flow, event
      stepping, season boundaries. Fairness is the hard part.
- [ ] **F2 · Event log:** one line per applied event. Debugging tool *and* what the headman
      tells you about later.
- [ ] **F3 · Deferred placement:** buildings finish in the ledger, blocks appear on chunk load.
- [ ] **F4 · Home village:** `KeepLoaded` chunks, server cap, clean release.
- [ ] **F5 · Divergence harness:** 200 days live vs 200 fast-forwarded from one seed, diff the
      end state, fail past tolerance. **Write alongside F1, not after.**

---

## Phase G: People and standing  *(M5)*

- [ ] **G1 · Families:** ages, parentage, inherited trades. Losing the last smith loses the knowledge.
- [~] **G2 · Births:** children, growth, succession into a parent's trade.
      *Births and growth came early with D7 (0.23.0)*: children are born and grow up in a week.
      **Left:** succession into a parent's trade (needs G1's parentage).
- [ ] **G3 · Graves:** a named marker per death. Reads a village's history at a glance.
- [ ] **G4 · Reputation:** per-player standing; gifts valued against the ledger's deficit;
      theft from the storehouse tracked against you.
      **Breaking the village costs standing (Corey, December 2026).** A player who breaks a
      block that belongs to a village without permission loses standing with it. "Belongs"
      means a block on a build site's footprint that the village placed, a plot's own blocks
      (farmland, fences, the clay workings), the storehouse and the cairn; the open ground
      inside the claim is not the village's, because the ground belongs to the player.
      "Permission" means a citizen (G9) or anyone the headman has allowed; nobody else has
      it until G9 exists. The cost scales with what was broken, a fence rail least, then
      a bed or a workstation, the storehouse most, and is read from the ledger value the
      block was priced at rather than from a hand-typed table. The server break hook in
      `VillageRegistry.Facilities.cs` (`OnBreakBlock`) already sees every break with
      the player who made it, so detection costs nothing new; the work is knowing which
      blocks are the village's. Repairing what you broke, or paying for it, gives some back.
      G5 is how the player finds out: a guard who starts shadowing you after you knocked a
      wall down is the feedback, not a number.
- [ ] **G5 · Standing changes behaviour:** guards stop shadowing you, doors stop being barred,
      the headman greets you by name. The number is invisible; this is how you feel it.
- [ ] **G6 · Notice board:** block, notices generated from need scores, three urgency
      registers, culture voice.
- [ ] **G7 · Headman dialogue:** village state and event log, detail gated by standing.
- [~] **G8 · Trading:** scarcity pricing, barter beating coin, signature goods.
      *Mostly pulled forward into E19*: scarcity prices between villages (0.33.0) and at the
      player's stall, barter at small villages and coin at towns (0.35.0). **Left:**
      signature goods.
- [ ] **G9 · Joining a village:** citizenship at Trusted, a dwelling assigned **or built for
      you**, storehouse access both ways, guards defend you, counted in the population.
- [ ] **G10 · Founding a village:** founding stone, settlers arrive, then the brain takes over.
      **It runs itself; you don't command it.**

- [ ] **G11 · Town life:** the density and activity that make a settlement read as alive,
      deliberately **not** a tier. Every tier in this design is a material, and "more life"
      has none, so it would be the one stage with no visual identity and an arbitrary gate.
      It also should not switch on at the top: a tier-2 village wants a woodpile by the
      door too, just fewer of them. So it scales continuously with population and
      prosperity instead.
      Market stalls around the square, count scaling with trade volume, staffed on market
      days. Street furniture the builder places in leftover cells when there is nothing
      left to construct: woodpiles, drying racks, benches, barrels, handcarts, washing
      lines. Shop signs on job buildings. A market day that pulls the schedule to the
      square instead of to work. Lighting density rising with prosperity rather than tier.
      And **sprawl without a tier**: a tier-5 town keeps appending grid modules as its
      population grows, so a town two hundred days old is visibly bigger than one that
      just arrived. This is what the sixth tier was asking for, and none of it needs one.

---

## Phase H: Decline, and shipping  *(M6 → v1.0)*

- [ ] **H1 · Decline:** the four-stage slide: strain, regression, attrition, ruin. Recovery
      rolls throughout; failure weighted to tiers 0–1.
- [ ] **H2 · Ruins:** decay as an *absence of maintenance*, structures left standing.
- [ ] **H3 · Orphans:** when a village dies, the survivors don't simply vanish. They set
      out for the nearest living village within range and are adopted into it, bringing
      their trade and their name with them. A settlement that takes in refugees gains
      population it did not grow, and the arrivals carry the memory of what happened,
      which is the headman's account of a neighbour's fall coming from someone who was
      there. Villagers with nowhere reachable to go die on the road.
- [ ] **H4 · Reclamation:** thriving villages take over dead ones and inherit the walls.
- [ ] **H5 · Terrain smoothing:** **RISK.** Worldgen pass at TerrainFeatures 0.15, target
      surface per region to avoid chunk seams, capped displacement, never below water.
- [~] **H6 · Config surface:** every contentious number exposed and documented.
      *Brought forward:* built at the end of Phase A rather than the end of the project,
      because 35 hardcoded values had already accumulated and retrofitting fifty is worse
      than starting from a config object. Movement, chatter, carrying, tool rates and the
      performance throttles are live and reloadable. Remaining: everything Phases B-G add.
- [ ] **H7 · Save migration:** version the persisted schema and prove an old save loads.
- [ ] **H8 · Multiplayer audit:** per-player standing, home village cap, shared damage vs
      individual blame, two players in one village.
- [ ] **H9 · Balance pass:** long playthroughs, tuning.
- [ ] **H9a · Whole codebase review (Corey, December 2026):** before release, one pass
      over all of `src/` as a whole rather than version by version, in four parts, each
      run separately and each reported as a list of findings with file, line and the
      concrete case before anything is changed:
      - *Duplicate code:* the same job done in two places (a fourth way of finding the
        ground, two copies of a scan, a config clamp written twice), folded into one.
      - *Inefficient code:* allocation in hot paths, repeated block lookups, scans that
        could be cached in `BlockIdCache`, LINQ in per-tick code. Measured with `DevStats`
        and `/ff debug perf` before and after, never guessed.
      - *Optimisation:* the slowest timers in a long run, from `foundriesfrontiers.log`'s
        perf lines, taken in order of cost.
      - *Trying to break it:* an adversarial pass with the bug class list in `CLAUDE.md`,
        plus hostile inputs: broken and null config, a village unloaded for a season, two
        players, claims laid over a working village, blocks broken mid job, the world
        edge, negative coordinates, a save from every old version.
      Each part is its own commit, and nothing ships from it without the build, a zip grep
      and a review of the fixes.
- [ ] **H10 · Release engineering:** turn `Logging.TestBuild`'s default off (0.40.1 has it on
      for playtesting, and old configs pick up the default). semantic versioning, changelog, the mod's ModDB entry,
      install and config documentation for players, and a compatibility statement naming
      the Vintage Story versions supported. Then **v1.0**.

---

## After v1.0

Designed in full, deliberately unstarted.

| Release | Contents |
|---------|----------|
| 1.1 | Relations, caravans, inter-village trade, rival pairing at worldgen, daughter villages |
| 1.2 | Brigands, garrison rosters, levies, war states, sieges, wealth-scaled raiding, unit composition |
| 1.3 | Inter-village roads, bridges, caravan speed |
| 1.4 | Delvers, Woodfolk, Emberkin, tier 5 Town, water as a resource, culture-specific hair and layout |

---

## Audit notes

Two passes were run over this list against the design document.

**Pass 1, dependency audit.** For each step, what does it silently assume exists? This
found more than the content pass did:

| Assumed by | Was missing | Now |
|---|---|---|
| Pathfinding, every job, guards | An AI task framework at all | A5 |
| Carrying, tool tier, guard gear | Villager inventory and equipment | A7 |
| Storehouse, markers, notice board | Block, block-entity and dialog infrastructure | B3 |
| "beds ≥ population", exposure need | Bed and workstation ownership | B4 |
| Every job | A day/night schedule to hang work on | B6 |
| Schematic catalogue | Someone actually making schematics | C1 |
| Village registry | World save data persistence | B1 |
| Lumberjack | Tree topology and entity block-breaking | B8 |
| Daily tick | A calendar day-boundary hook | D2 |
| Aptitude penalties | The authored aptitude matrix | D6 |
| Warmth and light gates | Heat-source and light-level queries | E10 |
| Decline, guards | Death removing a villager from the roster | E13 |
| Mine head yields | Whether ore density is even readable | E5 |

**Pass 3, found while building.** Three more, all from playing with what exists:
villagers wearing clothes (A7 covered inventory but never dressing), a tether keeping them
near their village (nothing covered it at all), and orphaned villagers migrating to a
neighbour when their village dies (H2 left them simply gone). Playing the thing finds what
reading the plan cannot.

**Pass 2, content audit.** Every system in the design document, checked against a step.
This found four: infrastructure buildings (only dwellings and walls were covered),
worldgen village placement, claim spawn suppression, and standing visibly changing NPC
behaviour rather than just being a number.

**Still deliberately absent:** save migration existed only as a cross-cutting rule, so it
is now H6 with its own test.

---

## Known unknowns

Things this plan assumes about the *engine* rather than about the design. Each is written
as an assumption on purpose, so it gets checked rather than discovered.

### Resolved

Checked by compiling a probe file against the real 1.22.7 assemblies. All of these exist
and are reachable from a mod:

| Assumption | Verdict |
|---|---|
| A mod can register its own AI tasks | ✅ `AiTaskRegistry.Register<T>("code")` |
| A point-of-interest registry exists for beds and workstations | ✅ `POIRegistry.GetNearestPoi` / `WalkPois`. **Saves building one** |
| Day boundaries and seasons are queryable | ✅ `Calendar.TotalDays`, `HourOfDay`, `GetSeason(pos)` |
| **Buildings can be placed as chunks load** | ✅ `Event.ChunkColumnLoaded` and `ChunkLoadOptions.OnLoaded`. **The whole fast-forward design rested on this** |
| Village data can persist in the world save | ✅ `SaveGame.StoreData` / `GetData` |
| Villagers can carry and hold things | ✅ `InventoryGeneric`, `LeftHandItemSlot`, `RightHandItemSlot` |
| Schematics load and place from a mod | ✅ `BlockSchematic.LoadFromFile` / `Place` |
| Entities can break blocks and get drops | ✅ `BlockAccessor.BreakBlock` |
| Regional ore density is readable | ✅ `GenDeposits.Deposits` (`Vintagestory.ServerMods`) |
| Chunks can be force-loaded and released | ✅ `LoadChunkColumnPriority` + `KeepLoaded`, `UnloadChunkColumn` |

### Still open

| Assumption | Step at risk | How we find out |
|---|---|---|
| A tree can be identified as one object | B8 | No engine helper, we write a flood-fill |
| `/ff skip <days>` works without wrecking weather and crops | A4 | Try it; fall back to advancing only the village tick |
| A 30-villager village fits a sane tick budget | E17 | Profile it, and don't wait until Phase H |
| Nametags render a second line | A2 | Waiting on an in-game check |

**This list is expected to grow.** Adding to it is the plan working, not failing.

---

## The four things most likely to go wrong

1. **A6 pathfinding:** hardest inherited piece; everything after it slips if it fights us.
2. **D4 site selection:** will look bad for a long time before it looks good.
3. **F1 fast-forward fairness:** silent drift only the harness will catch.
4. **E17 performance:** a village of thirty running jobs and pathfinding may simply cost
   too much, and the fix is architectural rather than local.

**None of them can be allowed to kill the mod.** Pathfinding falls back to the engine's own,
site selection to flat-ground-only placement, fast-forward to loaded-villages-only, and
terrain smoothing can simply not exist. Each has a defined retreat.

---

## Bug hunt, 0.7.0

Three reviewers over the whole mod rather than only the new code, then a fourth over the
fixes themselves. Twenty three real defects. Recorded here because most of them are the
same handful of mistakes wearing different hats, and the patterns are worth keeping.

**The tether, finally explained.** Not a guess this time. The AI manager starts tasks in
the order the entity file lists them and re-reads the slot on each one, so a task listed
after another can take the slot on the same tick the first one started. Every producing
job is listed after the tether and outranks it, so the tether started, ordered a walk, and
was preempted before its own retry logic had run once. It restarted and lost again,
forever. Priority could not settle it, because a job genuinely should outrank going home
during working hours. What settles it is that **a villager outside their own claim has no
business working**: whatever they are standing next to is not the village's to take. The
jobs stand aside and the tether gets its slot.

Three things fell out of that one:

- Ending a task does not hand the slot to anything else. The engine offers a freed slot
  again on the very next tick, and a task whose `ShouldRun` is still true simply retakes
  it. Sleep, the builder and the tether all did this after giving up, so "give up" meant a
  fresh pathfind every few seconds forever. They stand down for a while now.
- `FFTaskBase` measured its think interval by counting calls, and the engine only asks a
  task whether it wants to run when it could actually win the slot. So a low priority task
  froze while something else held the slot and then had to wait its full interval again
  from the moment the slot freed, by which point a shorter-interval task had taken it. Real
  elapsed time now.
- The tether stopped the instant a villager crossed the line, leaving them standing on it,
  one step from being dragged back and in exactly the band where the fight happened. It
  walks them properly inside now.

**Free resources, three ways.** Every harvest was doubled, because a block was broken with
its drops still enabled after they had already been put in the villager's hands. Cooking
printed food, because a serving was worth two and a carrot was worth one. Culling gave an
animal's loot twice, once into the herder's hands and once onto the ground. And anything
that spent from the ledger without telling the storehouse left the shelves showing the old
figure, so emptying a row handed over a full row of goods for a partial debit. Every spend
now goes through one method that keeps the crate honest.

**Silent no-ops.** Two would each have sunk Phase C on their own: schematic block ids are
keys into the file's own table rather than ids in this world, and an asset loader flag left
every schematic reading as an empty string. Neither produced an error. The lesson has been
learned enough times now to be a rule: **anything read from a file gets checked against the
running game at load, and says so in the log when it does not resolve.**

**Integer division.** `-10 / 32` is 0, not -1, so every village west or north of the origin
asked about the wrong chunk when deciding whether it had been running, and got a granite
cairn whatever its bedrock was. Shifts and masks now.

**And the one that was my own fix.** Widening the ledger's filed history so a new pool did
not read as untrusted turned "no data" into a measured zero, which was worse: fast-forward
would then blend toward nothing and the starvation check could never fire for that pool.
Short rows stay short and confidence is counted per pool instead. Fixing a confident lie
by making it a different confident lie is a mistake worth naming.

---

## Bug hunt, 0.12.1

Phase C read as finished, so this pass went looking for the parts of it that only looked
finished. Nothing here was found by running the game. It came out of reading the code
against the bug-class list in `CLAUDE.md`, and out of decompiling the engine rather than
trusting what an earlier session had written down.

**1. The export instructions were wrong, and had been wrong in two different places.**
`worldgen/schematics/README.txt` said `/we mex <name>`. `CLAUDE.md` said that was wrong and
that the real sequence used `/we ms` and `/we me`. Decompiling `WorldEdit` from
`VSCreativeMod.dll` settled it: **all three of `ms`, `me` and `mex` are registered only
when a world sets `legacywecommands`**, so on a normal 1.22.7 world none of them exist. The
commands are `/we start`, `/we end` and `/we export <name>`, the marks are taken at the
caller's position rather than the block they are looking at, `Save` appends `.json`, and
the file lands in `VintagestoryData/WorldEdit/`. Every schematic exported by following
either set of instructions would have failed at step one.

**2. Nothing said to build facing north.** The whole rotation design rests on schematics
being authored facing north and the README never mentioned it. A building exported facing
east loads, validates, costs and places without a single complaint, and is a quarter turn
wrong in every village forever. Now the first thing in the file, with a way to check.

**3. Building only ever added blocks.** Air is filtered out of a layout on purpose, since
it is not material and nobody pays for it. The cost was that a house was built *through*
whatever stood in its footprint: tall grass inside the walls, a tree growing out of the
roof. Siting never caught it either, because it samples five columns for height and water
and has no opinion about what is standing on them. There is now a clearing pass, run once
per site under the builder's hand and persisted on the site so a reload does not sweep a
half built house. **It cuts growth only.** Grass, bushes, saplings, leaves and trunks go;
soil, sand, gravel and rock are untouched, which keeps a floorless schematic from
excavating a pit under its own walls and keeps this from quietly becoming C5. Nothing
drops, because a village that got a tree's worth of logs every time it cleared a site would
have found the cheapest forestry in the game.

**4. Siting read a map that never moves.** `GroundAt` returned `GetTerrainMapheightAt`,
which the engine documents as the worldgen surface, "not updated after placing/removing
blocks". So on ground a digger had already cut, a building was sited at the surface that
used to be there and left hanging over the hole. This is bug class 8 and it was in the list
already, which is the uncomfortable part. It now walks down from the map height to the first
real ground block, and falls back to the map height when it can see nothing, so a claim
straddling an unloaded chunk does not quietly shrink.

**The first attempt at this shipped an off-by-one and the review caught it.** It returned
the standable position above the ground rather than the ground block, on the assumption
that the height map was already a free position. It is not: `GetTerrainMapheightAt` hands
back the raw height map entry and `GetTerrainGenSurfacePosY` returns the same number plus
one, both confirmed by decompiling. Every plot floor and every building origin in the world
would have moved up a block, and `WantsThisGround` would have been reading air instead of
soil, so every plot kind would have scored zero suitability and clay pits would have been
sited on granite. The fix is one character. The lesson is the one already written at the top
of this file: a thing that "should work" is a thing nobody has checked, and the reviewer
checked it against the engine rather than against the comment.

**5. A village would build housing until the end of time.** `ChooseFor` ranked need alone,
and housing is the most urgent need, so unless a manifest set `MaxPerVillage` on a house
nothing else was ever chosen. Each building already answering a need now pushes that need
down a step, so a village works through one of each before doubling up. This is a floor
under the behaviour and not a planner; D5 replaces it.

**6. A village could site a building in a lake.** `FindBuildSite` tested the ground block
and the one *below* it for water. Over a pond the height map answers with the lakebed and
both of those are solid rock, so the check could never fire. The water is the block on top,
which is now what is tested. Found by fixing 4 and then re-reading what the corrected
semantics meant for everything that called it.

**7. Clearing was far too willing.** The first cut matched `EnumBlockMaterial.Wood`, which
is chests, crates, barrels, doors, ladders, beds, fences, signs, toolracks and the village's
own storehouse as well as trunks. Worse, every guard that keeps a footprint off something
valuable runs at *siting* time, and clearing runs when the materials arrive, which can be
many days later. A site queued over a player's cabin would have swept the cabin. Now nothing
carrying a block entity is ever touched, and of the wooden things only actual trunks are,
matched on the block code.

**8. A site loaded from an older save would have been swept.** `Cleared` defaults to false
on deserialisation, so a half built house from before this version would have had its own
walls cleared out from under it. A site with blocks already placed now counts as cleared.

**9. A village could wedge itself on one building it could never site.** `ChooseFor`
returned a single plan and `StartBuild` gave up if it would not fit, so a workshop too big
for any flat ground in the claim was re-chosen every day forever while the cottage that
would have fitted was never considered. The catalogue now ranks, and siting walks the
ranking. Note this became reachable *because* of fix 5: before it, the standing pick was
always housing, which is the smallest thing a village builds and the most likely to fit.

**10. Two smaller ones on the same theme.** A plot could be sited on top of a build site
that was only waiting on materials, because plots checked other plots and fixtures but never
buildings. And a new site could be put through an abandoned one that had blocks on the
ground, which the village had already been refunded for, so the player lost a salvageable
ruin. Both now guarded.

**11. `/ff village build cancel` never refunded.** It set the state to abandoned directly
instead of calling `Abandon`, so cancelling a paid site charged the village and gave nothing
back. Ledger rule: nothing moves without a reason someone can point at.

Also: `PlaceSlice` guarded on the unturned layout and then built from the turned one, which
is harmless in every case that works and is the shape of a bug. The schematic loader stripped
`.json` ordinally while filtering for it case insensitively, so a `Cottage.JSON` kept its
extension in its code and lost its manifest, and two schematics with the same file name in
different folders overwrote each other silently. And the duplicate, unticked C3 and C4
entries left over from an earlier edit are gone, so the document no longer claims two
finished steps are unstarted.

**Process note.** Six of these eleven came out of the adversarial review rather than the
first pass, including the only one that would have broken something that currently works.
The review is not a formality.

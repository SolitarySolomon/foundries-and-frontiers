# Foundries & Frontiers

A Vintage Story mod that adds villages which grow on their own. Villagers forage, farm,
build and eventually forge, working their way up a tech ladder whether or not a player is
around to watch it happen.

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/coreypiazza)

Built against Vintage Story 1.22.7 (`net10.0`).

## Installing

You need Vintage Story 1.22.7 or later.

**The short version:** put the `.zip` in your Mods folder. Do not unzip it.

1. Download `foundriesfrontiers_<version>.zip` from the
   [Releases page](https://github.com/SolitarySolomon/foundries-and-frontiers/releases)
2. Open your Vintage Story data folder:
   - **Windows:** press Win+R, paste `%appdata%\VintagestoryData` and press enter
   - **Linux:** `~/.config/VintagestoryData`
   - **Mac:** `~/Library/Application Support/VintagestoryData`
3. Open the `Mods` folder inside it. If there isn't one, make it
4. Drop the zip in. Leave it zipped
5. Start the game. Foundries & Frontiers should be listed under Mods in the main menu

**Updating:** delete the old zip before adding the new one. Two versions of the same mod
in that folder will not end well.

**Removing it:** delete the zip. Villages are stored in your world save, so they stay in
the file but stop being simulated, and they come back if you reinstall.

**Multiplayer:** the server needs the mod. Clients need it too, since villagers and their
blocks have to be drawn.

**It is not showing up:**

- Check you dropped the zip in `Mods` and not somewhere near it
- Check you did not unzip it
- Check the version. The mod says which game version it targets, and the game refuses
  mods built for a newer one
- The log will say why. `VintagestoryData/Logs/server-main.log`, and search for
  `foundriesfrontiers`

## Building it yourself

Only needed if you are working on the mod. To play it, see Installing above.

The game's assemblies are not redistributable, so they are not in this repo. Copy these
out of your own install into `refs/`:

    VintagestoryAPI.dll   VintagestoryLib.dll     (game root)
    VSSurvivalMod.dll     VSEssentials.dll        (game Mods/)
    VSCreativeMod.dll
    Newtonsoft.Json.dll   protobuf-net.dll        (game Lib/)
    0Harmony.dll          cairo-sharp.dll  SkiaSharp.dll

Then run:

    ./build.sh

That gives you `dist/foundriesfrontiers_<version>.zip`. Drop it in `VintagestoryData/Mods/`.

## Status

Pre-alpha. Do not put this in a world you care about yet.

The plan has eight phases, A to H, and lives in
[docs/BUILD_ORDER.md](docs/BUILD_ORDER.md) along with the reasoning behind it. Where it
stands:

- **Phase A, foundations: done.** The villager, the AI framework, pathfinding, carrying.
- **Phase B, village and economy: done.** Villages are real records that work their own
  plots and fill their own stores.
- **Phase C, construction: the machinery is done, the buildings are not.** A village can
  queue a building, pay for it, and have a builder put it up block by block. There are no
  finished schematics yet, so in practice nothing gets built. Terracing a building's
  footprint before it goes up is also still to do.
- **Phase D, the brain: not started.** Nothing decides what a village needs next, where it
  should go, or who should do it. Right now those are set by hand with dev commands.

So a village today will gather, farm, herd, quarry and mine on its own, but it will not
plan, grow its population or build itself a town. That is Phase D and beyond.

Working so far:

- Villager entity built on the seraph player model, with randomized appearance, voices
  and hair that match the villager's gender
- Cultures kept as data rather than code. Four ship (Norman, Norse, Woodfolk and
  Emberkin), each with its own names, spoken lines and nametags, and another mod can add
  one by dropping a file in
- Greetings and short conversations between villagers as they go about their day
- A daily schedule: work by day, sleep in an owned bed at night, shelter from bad weather
- Villages as records: claim, roster, culture, tier and a ledger of resource pools, saved
  with the world, with a cairn at the centre that names the place
- Plots the village shapes and works, and nothing outside them. A village does not strip
  the world around it
- Jobs that produce something: lumberjack, farmer, herder, forager, deadfall gatherer,
  digger, quarrier and miner. Tools are walked to, carried and worn down, and the game's
  own mining tiers apply
- Farming that follows the game's own rules: seed has to be owned to be sown, crops are
  chosen for the local climate, fields get wells, and the soil's real nutrients drive
  rotation
- The construction pipeline: a schematic catalogue, build sites, and builders who draw
  materials from the store and place them over several in-game days
- Pathfinding adapted from VS Village
- Dev tooling: state dump, time skip, live debug labels, counters

Known rough edges: a review in December 2026 turned up a long list of defects across the
existing systems, and those are being worked through before Phase D starts. Expect
villagers to do odd things.

## Commands

All of these need the `controlserver` privilege.

| Command | Does |
|---------|------|
| `/ff status` | Mod and world state |
| `/ff spawn [trade] [culture]` | Spawn a villager in front of you |
| `/ff trades` | List every trade the mod defines |
| `/ff cultures` | List loaded cultures |
| `/ff dump` | Full state of the villager you're looking at |
| `/ff skip <days>` | Advance the world calendar |
| `/ff debug` | Toggle live state labels above every villager |
| `/ff stats [reset]` | Debug counters |
| `/ff goto [gait]` | Send the nearest villager to the block you're looking at |
| `/ff gait <name>` | Drive a villager forward to check a gait |
| `/ff give <item> [n]` | Give a villager a tool or a load to carry |
| `/ff credits` | Attribution, in game |
| `/ff clear [radius\|all]` | Remove test villagers |
| `/ff config [reload]` | Show or re-read the config |

## Configuration

Settings live in `VintagestoryData/ModConfig/foundriesfrontiers.json`, written out with
defaults the first time the mod runs. Edit the file and run `/ff config reload`. Most
values take effect right away with no restart.

If a server is struggling, the first setting to reach for is
`Performance.ThinkIntervalMultiplier`. Anything above 1 makes villagers think less often
and cost less. `Performance.UnobservedThrottle` controls how much work gets skipped when
there is no player around.

If the villagers are too chatty for you, turn down `Chatter.IdleTalkChance` or set
`Chatter.SpeechInChat` to false.

A few things are baked into the entity JSON instead of the config, like wander speed and
the tether distance. Those still need a game restart.

## Support

This mod is free and it stays free. There is no paid version, nothing held back and no
perks for paying. If you want to help anyway, Ko-fi is the place.

What support actually does is help give me more time. A mod like this is not a weekend
project, it is a long list of systems that each take real time to build and test. Anything
that comes in is time I can put into this instead of something else, which means features
land sooner and bugs get fixed faster.

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/coreypiazza)

## License

MIT, see [LICENSE](LICENSE). Use it, fork it, take pieces out of it. Just keep the
copyright notice. It's the same license the borrowed pathfinding came under.

## A note on AI

Parts of this mod are written with AI assistance. I use Claude to write and refactor code
so development moves faster than I could manage on my own with the time I have. The
design, the direction, the testing and the decision about what actually ships are mine.

I am saying so plainly because you deserve to know what went into something before you
install it, and because I would rather be upfront as I know some people disagree with the
use of AI.

## Credits and attribution

Not everything in here was written from scratch, and anything borrowed is listed below.
If you think something has been used without proper credit, open an issue and it will
get fixed.

### Vintage Story, by Anego Studios

The game itself, plus most of what makes these villagers look and sound like they belong
in it. The mod points at these assets by path at runtime and does not ship copies of any
of them:

| Used | From |
|------|------|
| The seraph model and its animations: walk, sprint, idle, sit, lie, hammer, pickaxe, smithing | `game:entity/humanoid/seraph-faceless` |
| Skin parts: skin tones, eyes, hair, beards, facial expressions, underwear | `game:entity/humanoid/seraphskinparts/*` |
| The instrument voices villagers speak with | `game:sounds/voice/*` |
| Clothing the villagers wear | `survival:clothes-*` |
| The structure of the skin part table | Adapted from the base game's `playerbot` entity |

The game's assemblies are referenced at compile time and are not redistributed either.
See the build steps above.

### VS Village, by G3rste and contributors

The villager pathfinding is adapted from
[VS Village](https://github.com/G3rste/vsvillage) and used under the MIT license. It's a
custom A\* over a waypoint graph with door handling, and it's the hardest single piece of
this mod. Writing it from scratch would have taken weeks and the result would have been
worse.

Those files live in [`src/ThirdParty/Pathfinding/`](src/ThirdParty/Pathfinding/), with the
full license text in
[`src/ThirdParty/LICENSE-vsvillage.txt`](src/ThirdParty/LICENSE-vsvillage.txt). Every
change is marked `CHANGED FROM UPSTREAM` in the source:

- `VillagerAStarNew.cs`, `VillagerPathNode.cs`, `VillagerPathfind.cs`

What changed: the namespace, swapping VS Village's own village types for an interface this
mod owns, and some added instrumentation. Since 0.15.0 the search also takes the walker on
each call, treats crowding as a cost, and gives up sooner on a goal it cannot reach.
`WaypointAStar.cs` was removed as unused. The algorithm is theirs.

VS Village is a good mod in its own right and worth playing.

### Everything else

The rest of the code, design, configuration and content in this repo is original to this
mod.

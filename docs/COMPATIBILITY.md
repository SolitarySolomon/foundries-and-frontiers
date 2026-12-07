# Foundries & Frontiers and other mods

For modpack makers and mod authors. What this mod touches in the game, how to tell it about
your content, and what is known to clash. Written against 1.22.7.

## What it touches

- **No Harmony patches.** Nothing in the game's code is changed at runtime.
- **No vanilla assets overwritten and no JSON patches shipped.** Everything is in the
  `foundriesfrontiers` domain: two blocks (the village cairn and the storehouse), one entity
  (`foundriesfrontiers:villager`), shapes, lang and config files, and the building schematics.
- **Server events.** It listens to `BreakBlock`, `DidPlaceBlock`, `DidBreakBlock`,
  `OnEntityLoaded`, `OnEntitySpawn`, `OnEntityDespawn`, `SaveGameLoaded` and `GameWorldSave`.
  The only one that ever changes an outcome is `BreakBlock`, and only for its own storehouse,
  while the village that owns it is alive or its goods are still being settled. Everything else is read-only bookkeeping.
- **World data.** Villages are saved in the world file under `foundriesfrontiers:villages`.
- **Blocks in the world.** Villagers break and place real blocks, but only inside their own
  plots and building sites. Outside them they pick up loose stones and forage wild plants,
  and never touch anything with a block entity (the old small berry bushes are picked, not broken).
- **Side.** Universal, required on the client: the client needs the villager entity class,
  the two block classes and the storehouse dialog. There are no network channels.

### Registered names

| Kind | Names |
|---|---|
| Block classes | `foundriesfrontiers.BlockVillageCairn`, `foundriesfrontiers.BlockStorehouse` |
| Block entity classes | `foundriesfrontiers.VillageCairn`, `foundriesfrontiers.Storehouse`, plus the bare `VillageCairn` and `Storehouse` as load aliases for older saves, registered only when no other mod holds them |
| Entity class | `FFVillager` |
| Entity behaviour | `ffchatter` |
| AI tasks | `ffloiter`, `ffgoto`, `ffhome`, `ffsleep`, `ffwander`, `ffreact`, `fflumberjack`, `fffarmer`, `ffherder`, `ffforager`, `ffdigger`, `ffquarry`, `ffminer`, `ffbuilder`, `fffetchtool` |
| Command | `/ff`, with `/foundriesfrontiers` as an alias. If another mod already has `/ff`, everything is under `/foundriesfrontiers` instead and the log says so. |

The engine's class and AI task registries are flat dictionaries shared by every mod, and a
second registration silently replaces the first. The `ff` prefixed names are not namespaced;
a mod registering the same code would replace ours or be replaced by it. None is known to.

## Telling it about your content

Every list below is an asset in the `foundriesfrontiers` domain, read after JSON patches
are applied, so you extend it with an ordinary patch from your own mod. Codes are matched
on the path only, in any domain, unless an entry itself contains a `:`.

```json
[
  { "op": "add", "path": "/naturalGround/-", "value": "marble",
    "file": "foundriesfrontiers:config/compat.json" },
  { "op": "add", "path": "/livestockPrefixes/-", "value": "yak",
    "file": "foundriesfrontiers:config/compat.json" }
]
```

### `config/compat.json`

| Key | What it decides | Match |
|---|---|---|
| `naturalGround` | Ground a building may be sited on and built over. Anything else is treated as somebody's. Also what a quarry or mine may cut when the block comes from another mod. | first code part |
| `wildPlants` | Plants cleared from a building site. Also cuttable modded blocks. | first code part |
| `grownTrunkPrefixes` | A standing tree's trunk, as opposed to a placed log. Site clearing and the village's wood survey. | path prefix |
| `builtPrefixes` | Blocks people build with, never cut by a quarry or mine whatever their material. | path prefix |
| `livestockPrefixes` | Animals a herder counts, breeds and culls. Do not add wild animals: a herder culls what it counts. | entity path prefix |
| `trustModdedGround` | `true` lets a quarry or mine cut another mod's block on its material alone. | |

**Why `trustModdedGround` is off.** A block that declares no `blockmaterial` is Stone to the
engine, so most modded bricks, tiles and decorations look like rock. With it off, a modded
block is only cut if it is a rock in the world's rock strata (`game:worldgen/rockstrata.json`,
read after patches, so a rock mod that adds itself to worldgen needs nothing more) or its first
code part is listed in `naturalGround` or `wildPlants`. If your mod adds natural soil, sand or
gravel, or rock that is not in the strata, list its first code part in `naturalGround`, or a
quarry on it will produce nothing.

"Another mod's block" means a block outside the `game` domain. An older mod that ships its
blocks into `assets/game/` is treated as vanilla: a quarry or mine cuts it only if it is rock, cracked rock, natural soil, sand or gravel by code, or a rock the strata place. Such a mod should add its rock to the strata; listing it in `naturalGround` does not reach the quarry.

The digger is the exception. It has its own vanilla list of diggable codes (`soil-`, `sand-`,
`gravel-`, `peat-`, `rawclay-` and a few wild plants), matched in any domain, and does not read
`compat.json`. It only ever works inside its own plot and never touches a block entity.

### The other config files

| File | What it holds |
|---|---|
| `config/resources.json` | Which items each storehouse pool (food, wood, stone, clay, metal, cloth, earth) accepts, by code fragment, and their weights. A modded item that matches nothing is refused by the storehouse. Watch for fragments inside longer words: `ore-` also matches `sycamore-`, `stone-` matches `gemstone-`. Add an `exclude` or `excludeExact` entry for yours. |
| `config/facilities.json` | Block code fragments that count as beds and as workstations for each trade. Longest fragment wins. |
| `config/buildcosts.json` | Fallback prices for blocks the resource table and the grid recipes cannot price. |
| `config/buildings.json` | The manifest: what each schematic is for, which cultures build it, at what tier. |
| `config/cultures/*.json` | One file per culture. Ship a new file into `assets/foundriesfrontiers/config/cultures/` from your own mod to add a culture, no patch needed. Files starting with `_` are skipped. |
| `worldgen/schematics/*.json` | Buildings. A schematic naming a block that does not exist is built without it, and `/ff buildings` lists the missing codes. |

## How modded content is handled

- **Beds.** Anything whose block entity is the game's `BlockEntityBed` (or a subclass) and
  whose code contains a bed fragment from `facilities.json`. Only the head half counts. A bed
  with its own block entity class is not used, because villagers sleep through the vanilla
  bed's mount.
- **Trees.** Vanilla trunks by name. Another mod's trunk is felled if it is Wood and carries
  the same `treeFellingGroupCode` and spread index the vanilla axe looks for. Wildcraft-style
  trees should work on that basis; it has not been tested in game.
- **Building materials.** Blueprints are oak and granite, swapped for the village's own wood
  and rock through the variant system. If the village's wood or rock comes from a mod that has
  no variant of a blueprint block, that block stays oak or granite.
- **Seeds and crops.** Read from the game's crop properties, so modded crops with normal
  `seeds-<type>` and `crop-<type>` codes are picked up. A seed named another way is not.
- **Tools.** Any item with a `tool` type and tier. Tiers above five are treated as five.
- **Drops.** Villagers ask blocks for their drops with no player. A block that throws when
  asked that way is treated as dropping nothing and logged once.

## Known conflicts and limits

- **VS Village.** F&F's pathfinder is adapted from VS Village's, but it lives in F&F's own
  namespace and assembly, so there is no type clash. The two mods' villagers are separate
  entities and ignore each other. Not tested together in game.
- **Two mods' items with the same path** (for example two `seeds-tomato`) are keyed by path in
  the seed store and can be confused for each other.
- **Grid recipes.** A block's build price comes from the first grid recipe found for it, so a
  mod adding a second recipe for a vanilla block can change what buildings cost.
- **Tools that never wear.** A modded low-tier tool with no durability can be chosen as a
  village's trade tool and then never wears out.
- **Removing a mod mid-save.** Building sites notice that a schematic's block list changed and
  restart from the beginning instead of building the wrong blocks. Items from the removed mod
  in storehouses go wherever the engine sends unknown items.

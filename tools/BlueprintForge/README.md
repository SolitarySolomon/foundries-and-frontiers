# Blueprint Forge

Writes the mod's building schematics from text, and checks them the way the mod loads them.
It is a separate console program. The mod never compiles it and the zip never ships it.

Corey can still build any of these in game and export it with `/we export`. A hand export
dropped into the schematics folder replaces the generated one, and `check` reads both kinds
the same way.

## Running it

From the repo root, with the ten game DLLs in `refs/` (see `docs/HANDOFF.md`):

```
dotnet run --project tools/BlueprintForge -- build
```

`build` turns every spec in `tools/BlueprintForge/specs/` into a schematic in
`assets/foundriesfrontiers/worldgen/schematics/`, writes the manifest entries to
`tools/BlueprintForge/manifest-entries.json`, then runs `check`. It exits non-zero on
any error.

The other commands:

| Command | What it does |
|---|---|
| `check` | Loads every `.json` in the schematics folder like `BuildingCatalogue` does and reports sizes, bill of blocks, ledger cost and problems. |
| `show <file>` | Prints a schematic back as text layers, north at the top. Works on `/we export` files too. |
| `codes <blocktype> ...` | Lists every real code of a blocktype, oak and granite only. Use it before writing a code into a spec. |

`--game <path>` points at a different install's `assets` folder (default
`D:\Vintagestory\assets`). `--repo <path>` if it cannot find the repo root itself.

## Adding a building

1. Copy the spec closest to what you want in `specs/` and rename it. The file name does not
   matter; `"code"` becomes the schematic's file name and the manifest code.
2. Fill in `"manifest"`. These are the same fields as `config/buildings.json`:
   `need` (Housing, Workshop, Storage, Amenity, Defence, Civic), `houses` (the trade, for a
   workshop), `tier` (0 to 5), `quality` (1 to 5), `maxPerVillage` (0 for no limit),
   `cultures` (leave out for all).
3. Fill in `"palette"`: one character to one block code. Find real codes with `codes`.
4. Draw `"layers"`, bottom first. Each layer is a list of rows seen from above.
   **North is the top row, west is the left column.** `.` and space are air. A layer can be
   `{ "repeat": 2, "rows": [...] }` for walls that are the same for several courses.
5. Run `build`. Fix every ERROR. Then paste the new entry from `manifest-entries.json` into
   `config/buildings.json`.

### Rules the generator enforces

- **Face north.** The front wall, the one with the door, is the top row of every layer.
  The mod turns the building from there.
- **Oak and granite only.** A code whose `wood` group is not `oak` or whose `rock` group is
  not `granite` is an error, and so is a species hiding in any other group
  (`slantedroofing-pine`), because `MaterialRemap` only swaps the `wood` and `rock` groups
  and that species would never change.
- **Every code must be a real block** in the install. The generator expands the game's own
  blocktype files to check, so a typo is an error here rather than a hole in a wall.
- **Beds** are two entries: `bed-wood-head-north` with `bed-wood-feet-north` one row south
  of it (toward the side the code names). A half bed is an error.
- **Layer 0 sits on the ground.** The site origin is one above the lowest ground block, so
  whatever is in layer 0 is laid on top of the grass. A stone footing and an earth floor
  here is what keeps the walls off uneven ground.
- **Air margins are trimmed**, exactly as `/we export` trims them.

### Orientation cheat sheet

All read from the game's code and shapes, not remembered:

| Block | Code | Meaning |
|---|---|---|
| Stairs | `plankstairs-oak-up-<dir>-free` | The tall half is on the `<dir>` side, so it climbs toward `<dir>`. On a roof whose ridge runs east to west, the north slope is `up-south` and the south slope is `up-north`. |
| Slab | `plankslab-oak-down-free` | Bottom half. `up` is the top half; the four compass ones stand on edge. |
| Log | `log-placed-oak-ud` / `-ns` / `-we` | Upright, running north-south, running east-west. Use `placed`, never `grown`: the lumberjack fells `grown`. |
| Bed | `bed-<material>-head-<dir>` | The feet are one block toward `<dir>` from the head. |
| Roof slope | `slantedroofing-<mat>-<dir>-free` | Climbs toward `<dir>`. On a ridge running north to south, the west slope is `east` and the east slope is `west`. Use thatch, sod or a clay: an oak roof keeps its species in a `material` group the remap cannot swap, so the generator refuses it. For wooden shingles use stairs. |
| Ridge | `slantedroofingridge-<mat>-ns-free` / `-we-free` | Runs north-south or west-east. |
| Hip corner | `slantedroofingcornerouter-<mat>-<dir>-free` | Tall in the quadrant opposite the corner it caps. NW corner `east`, NE `south`, SW `north`, SE `west`. Read from the collision boxes in `slantedroofingcorner-outer.json`. |
| Door | palette entry `{ "door": "door-solid-oak", "facing": "north" }` | Draw the character as many layers tall as the door is (`heightByType`, 2 for an ordinary door). The generator writes the door, the engine's `multiblock-monolithic-0-pK-0` filler above it, and the block entity that holds its angle. `facing` is the side the outside is on. Gates two blocks wide are refused. |
| Water | `water-still-7` | A full source block. It goes on the fluid layer automatically. |

## How a door works, and why it needs special handling

A door has no facing in its block code. Its angle lives in its block entity as
`rotateYRad`, and its upper half is a separate `multiblock-monolithic-0-p1-0` block. A
real `/we export` captures all three. The generator writes the block-entity data the way
`BEBehaviorDoor.ToTreeAttributes` would, with the angle a player standing outside the
door would get, so the schematic rotation turns it with the building through
`IRotatable.OnTransformed`. Without that entry a door hangs at angle zero in every village.

## What `check` checks

The same steps as `BuildingCatalogue.Load` and `Cost`: the `.json` filter, the code taken
from the file name, the duplicate-name check, `BlockSchematic.LoadFromString` (the engine's
own parser), the manifest lookup, then the block walk that skips key 0, `meta-` blocks and
filler, and stops where `Indices` or `BlockIds` runs out. On top of that:

- a manifest entry for every file, and a file for every entry
- culture codes that exist, trade names that exist in `EnumTrade`, a `need` the enum knows
- housing has at least one bed head; a workshop has a station for its own trade
  (`config/facilities.json`)
- block entities sit on a block, decode, and every door has one
- no two blocks in one place, no block from this mod, size matches the blocks
- odd sides and nothing wider than 15

### The cost it prints

It is an offline copy of `BlockPricer`: the storehouse table from `resources.json` (the
same matching rules, copied), then the game's grid recipe, then `buildcosts.json`. Each
line says which rung priced it. The recipe rung can differ from the game, because in game
the pricer takes the first recipe it loaded and here recipes are read in file order; when
more than one recipe makes a block at different prices the line says so. An ingredient
written as an unnamed wildcard (`plank-*`) costs nothing, as in game: the engine never
resolves it to a stack and the pricer skips a missing stack. **`/ff buildings`
in game is the authoritative figure.**

Two things the printout shows that are the mod's pricing, not this tool's:

- Only the orientation a recipe outputs gets the recipe price. `plankstairs-oak-up-north-free`
  is 3 wood from its recipe and `plankstairs-oak-up-south-free` falls through to material
  and is 1. Bed feet and a door's upper filler are priced by material too.
- Water has no price at all, and counts as unpriced.

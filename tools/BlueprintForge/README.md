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
| `block <code> ...` | Prints one code's catalogue entry: its real size, fill, solid sides, collision, support, textures. Use it before trusting a block to be a wall. |
| `catalogue` | Regenerates `catalogue/blockcatalogue.json` and `catalogue/gallery.html` from the install. |
| `gallery <group>` | Writes one group of the gallery (say `turf` or `roofs`) to its own small page. |
| `kinds <kind or text>` | Lists the blocktypes whose codes are of one kind (`"small, item-like"`), or whose entries carry an unread note containing the text. |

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

### Weathering

`weather.js` breaks up a wall of one block so it does not read as a flat sheet: exposed cob
gets patches of packed dirt (never on the foot course, more towards the top, a little more
at corners), and exposed plain rammed earth gets short runs of its lift bands. It is noise,
seeded by the building's code, so the same spec always comes out the same and a second run
changes nothing. The rules and their shares are the `RULES` table at the top of the file.

The tier 2 generator applies it to what it writes (`weather: false` on a building turns it
off). Hand-drawn specs are weathered by `node tools/BlueprintForge/weather-specs.js`, which
skips anything the generator wrote. To retune a rule on hand specs, restore them from git
first: the script only ever turns the plain block into the patch block, never back, so
running it again with a smaller share does not take any patches away.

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
- **A block is what its shape is, not what its name suggests.** Three rules, checked by
  `Structure.cs` against the block catalogue, both when a spec is built and when `check`
  reads a schematic (hand exports included):
  1. Nothing is laid on a block whose shape stops short of the top of its cell. A course on
     a slab or a peat brick hangs in the air, and one on a slope (slanted roofing; stairs are
     fine) sits on the slant. Things hung on a wall, and things with no collision, are exempt.
  2. A block too small to be a course (`small, item-like`, `low and flat`, `low and sparse`,
     `layer`, `cross plant`) is not laid next to another too-small block, unless it has a block
     entity (beds, firepits).
     If a run of small blocks really is decoration, a ring of stones say, write the palette
     entry as `{ "block": "<code>", "decor": true }`.
  3. A block that needs support (catalogue `needsSupport`) has a solid face on the side it
     attaches through (`supportFaces`: down for a firepit, the wall a painting or ladder hangs
     on, the side a torch is fixed to). A side counts as solid when the engine says so or when
     the neighbour lists it in `attachSides` (fence posts). Layer 0 counts as standing on the ground.

  Every error names the cells, as `layer y row z col x` and the palette character.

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

## The block catalogue

`catalogue/blockcatalogue.json` records, for every one of the install's block codes, what the
block really is when placed: its shape's bounding box in voxels, how much of its cell it fills,
the engine's solid and opaque flags per side, its collision boxes, whether it can be stood on,
what holds it up, whether it falls, its block entity, its textures and its material. It is read
from the blocktype and shape JSON the way the engine reads them (`BlockType` defaults,
`RegistryObjectType.solveByType`, `CompositeShape`, `ShapeElement.GetLocalTransformMatrix`), and
anything that could not be read is listed in the entry's `unknown`. `catalogue/gallery.html`
draws the same thing: open it in a browser, tick "Only full solid cubes", and what is left is
what a wall, floor or roof course can be built from.

Run `catalogue` after a game update. The JSON is committed so a diff shows what the update
changed.

`catalogue/engine-classes.json` is the one input read from code rather than assets: every block
class VSEssentials and VSSurvivalMod register, with its C# base chain and, where one exists, the
class whose `OnNeighbourBlockChange` breaks the block when what holds it goes. It was made by
decompiling `refs/` with `ilspycmd -p` and reading `RegisterBlockClass` calls, `class X : Y`
declarations, and the body of each `OnNeighbourBlockChange` for `BreakBlock`, `SetBlock(0`,
`CanPlantStay`, `IsAttached` or `TryFalling`. Redo it when the game version changes. Without the
file the catalogue still runs and reports class-driven support as unknown.

The catalogue's lesson, and the reason it exists: **the engine's side flags default to solid
on every side**. A blocktype that says nothing about `sideSolid` is reported solid all round
whatever its shape. Peat brick says nothing, so the engine calls a 5 x 2 x 7 voxel brick solid
on six sides. Judge a block by `box` and `fill`, or by `fullSolidCube`, never by the flags alone.
`docs/vs-engine/13-block-shapes.md` has the rest.

## Deviations from the Schematic Bench, for Corey to confirm

Block changes made because the Bench's block does not do in 1.22.7 what the Bench needs:

| Building | Bench says | Now | Why |
|---|---|---|---|
| shelter-norse | turf walls of peat brick (Bench §7) | `packeddirt` | A placed peat brick is a 5 x 2 x 7 voxel brick filling 1.7% of its cell, so every course of the wall hung in the air. Packed dirt is a full solid cube, the nearest colour to peat, and on the mod's built list (`compat.json` `builtPrefixes`). A full peat block (`peat-none`, or `peat-verysparse` with a little grass on top) looks closer to turf, but `peat` and `soil` are on the `naturalGround` list, so the mod would read the wall as the ground: another building may be placed over it and a quarry may sample it. If peat is wanted anyway, it needs a way to tell placed peat from bog peat first. |

Only shelter-norse was flagged. `camplarder` (cob and a crate) and `commonsfirepit-norse`
(placed logs, plank slabs, a firepit on the ground and a sod roof) were suspected because the
Bench mentions turf and peat around them, but neither uses peat brick and both pass every rule.

Earlier deviations, from the first generation of these specs and still waiting on a decision:

- **camplarder:** a vanilla `crate`, not the storehouse block. (The catalogue notes the crate is
  drawn by its block entity and is not solid on any side.)
- **Roofs:** thatch, sod or red clay slanted roofing, never oak, because the remap cannot swap
  the species in its `material` group.
- **Woodfolk living posts and the tree trunk:** placed oak logs, no leaves.
- **Heights:** hovel-norman-a is 6 (Bench 5); hovel-norse-c is 5 (Bench 6); hovel-woodfolk-b is
  5 (Bench 6), 11 x 7 (Bench 11 x 9) and on the ground, not raised.
- **headmanshut-norman:** a single range, no cross wing.
- **hovel-emberkin-a:** inside 3 x 3, not 5 x 5, so the stair fits.
- **commonsfirepit-woodfolk:** 9 x 11, not 11 x 11.
- **Hip roof corners:** orientation worked out from collision boxes, not yet seen in game.
- **maxPerVillage** 1 for the firepits, headman's huts, campfire and camp larder; **headman's
  huts** quality 2.

### Reviewed again for the tier budget

Each deviation above was looked at again with the block catalogue, asking whether a real block
now does what the Bench wanted without changing the footprint or the look. The answer, case by
case:

- **shelter-norse turf:** stays `packeddirt`. The catalogue has no full solid cube that reads as
  turf and is not on `naturalGround`: soil, peat and grass all are, and peat brick is a brick.
  The fix belongs in the mod (a way to tell a placed block from the ground), not in the spec.
- **Woodfolk leaves:** still none. `leaves-placed-oak` exists and remaps, but in every woodfolk
  spec the only cells that could carry a canopy are the roof or the posts holding it, so adding
  leaves means raising the building or widening it, which is the footprint change this pass
  rules out.
- **Heights, the norman cross wing, the emberkin 3 x 3 and the woodfolk 9 x 11:** these are
  footprint changes by definition, so they stay as they are until Corey says otherwise.
- **Roofs:** still never oak, for the same remap reason.

What did change in this pass is materials, to fit each tier's budget, and that is recorded in
`docs/TIER_BUDGET.md` rather than here, because it is a balance decision and not a block one.

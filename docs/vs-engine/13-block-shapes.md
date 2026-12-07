# 13. Block shapes: how big a block really is

What decides the size of a placed block in Vintage Story 1.22.7, whether it fills its cell,
and the traps in judging that from a block's code or its flags. Read from the decompiled
assemblies (VSEssentials `Vintagestory.ServerMods.NoObf.BlockType` and `RegistryObjectType`,
VintagestoryAPI `Block`, `ShapeElement`, `CompositeShape`) and the asset JSON under
`D:\Vintagestory\assets`. The measurements come from `tools/BlueprintForge`'s block catalogue
(`catalogue/blockcatalogue.json`), which reads every blocktype and shape the way described
here. Run `BlueprintForge block <code>` to see any block's entry.

The short version:

- **The side flags lie by default.** `Block.SideSolid` and `Block.SideOpaque` start as all
  true (`new SmallBoolArray(63)`), and `BlockType.InitBlock` only changes the faces the JSON
  names. A blocktype that says nothing is solid and opaque on all six sides whatever its
  shape. Peat brick says nothing.
- **The collision box defaults to the whole cell** (`BlockType.DefaultCollisionBox`, 0 to 1 on
  every axis). Peat brick has none of its own, so the player bumps into a full block while
  looking at a brick.
- **What a block looks like is its shape**, and only its shape tells you whether it fills the
  cell. The catalogue measures every shape and records the box and the voxel fill.

---

## 1. Where the size comes from

**Draw type first.** `BlockType.DrawType` defaults to `JSON`. For `Cube`, `TopSoil` and
`Transparent` the tesselator draws a full cube and never reads the shape's elements; for
`Liquid` a liquid; for `Cross` and its snow variants two crossed planes; for `BlockLayer_1` to
`_7` a layer 2 voxels per step (snow). Only `JSON` and its variants draw the shape.

**Then the shape.** `BlockType`'s constructor sets `Shape = game:block/basic/cube`, so a block
with no `shape` key is a cube. Otherwise `shape.base` names a file under
`assets/<domain>/shapes/`, where the `game` domain covers both the `game` and `survival`
folders. `CompositeShape` adds `rotateX/Y/Z` (degrees, about the cell's centre), `offsetX/Y/Z`,
`scale`, `alternates`, `overlays`, `selectiveElements` and `ignoreElements`.

**Each element** has `from` and `to` in voxels (16 to a block), a `rotationOrigin`,
`rotationX/Y/Z` and optional `scaleX/Y/Z`, and `children` placed relative to the parent's
`from`. `ShapeElement.GetLocalTransformMatrix` (animVersion 0) is
`T(origin) * R(x, y, z) * S(scale) * T(from - origin)`. An element with every face
`"enabled": false` draws nothing.

**`*ByType` is resolved everywhere.** `RegistryObjectType.solveByType` walks the whole JSON
tree, replaces each `xByType` with the first entry whose wildcard matches the full code (an
object merges into an existing object of the same name), and fills `{group}` placeholders in
every string. So `shapeByType`, `texturesByType`, `sideSolidByType` and a `ByType` nested deep
in `attributes` all work the same way.

**Side flags** (`sideSolid`, `sideOpaque`, `sideSolidOpaqueAo`) take `all`, `horizontals`,
`verticals` or face names; `BlockType.ResolveStringBoolDictFaces` fills named faces first,
then `horizontals` and `verticals`, then `all`. `sideSolidOpaqueAo` fills any face that
`sideSolid` or `sideOpaque` leave unnamed.

**Collision** comes from `collisionbox`, then `collisionboxes`, then `collisionSelectionBox`,
then `collisionSelectionBoxes`, each replacing the last (`BlockType.OnDeserialized`). An
explicit `collisionbox: null` means none: things walk through it.

## 2. Measured: the blocks a builder reaches for

From the catalogue. Box is in voxels, x by y by z; fill is the share of the cell's 4096
voxels the shape covers; solid sides are north, east, south, west, up, down, a dash for false.

| Code | Kind | Box | Fill | Solid sides | Notes |
|---|---|---|---|---|---|
| `peatbrick` | small, item-like | 5 x 2 x 7 | 1.7% | NESWUD | No side flags in its JSON, so all six default to solid. Collision is the default full cube. A GroundStorable item that happens to be placeable. |
| `peat-none`, `peat-verysparse` | full cube | 16 x 16 x 16 | 100% | NESWUD | The block peat bricks are cut from. Draw type TopSoil. |
| `packeddirt`, `cob-normal`, `mudbrick-light`, `rammed-light-plain` | full cube | 16 x 16 x 16 | 100% | NESWUD | Material Soil, all of them. |
| `daub-*-wattle`, `daub-*-normal` | full cube | 16 x 16 x 16 | 100% | NESWUD | Draw type Cube: wattle and daub is a full block, not a panel. |
| `plankslab-oak-down-free` | slab | 16 x 8 x 16 | 50% | -----D | Nothing laid on it touches it. |
| `plankstairs-oak-up-north-free` | shaped, full size | 16 x 16 x 16 | 75% | N----D | Full-size box, three quarters filled. |
| `slantedroofing-thatch-north-free` | shaped, full size | overhangs to -4 and 23 | 86% | N----D | Thatch hangs past the cell; collision is a 9/16 slab plus a ridge. |
| `slantedroofing-sod-west-free` | shaped, full size | overhangs to 23 | 82% | ---W-D | Sod's grass tufts rise past the cell. |
| `firepit-extinct` | low and flat | 14 x 2 x 14 | 0.6% | ------ | No collision; behaviour Unstable, needs a solid block under it. |
| `crate` | full cube (measured) | 16 x 16 x 16 | 100% of the default cube | ------ | No shape key, so the default cube; drawn by its block entity. Not solid on any side. |
| `door-solid-oak` | door | 16 x 32 x 6 | 13% | ------ | Two blocks tall; the upper half is a `multiblock-monolithic` filler. |
| `bed-hay-head-south` | low and flat | 14 x 4 x 15 | 21% | ------ | Stand height 4/16. |
| `torch-basic-lit-up` | post | 3 x 14 x 3 | 1.5% | ------ | Class BlockTorch, which breaks when what holds it goes. |
| `woodenfence-oak-empty-free` | post | 3 x 16 x 3 | 3.5% | ------ | Collision 21/16 tall, so nothing jumps it. |
| `looseboulders-granite-free` | partial | 15 x 5.5 x 13.6 | 8% | ------ | Falls (UnstableFalling). |

Stairs and slabs in their `-snow` variants measure taller than a block, because the snow cap
is part of the shape. Use the `-free` ones in a blueprint.

## 3. What holds a block up

A block placed by a player runs `CanPlaceBlock` and its behaviours' placement checks. A block
placed through the block accessor, which is how a schematic and the mod's builder place
everything, runs none of them. What does still apply is `OnNeighbourBlockChange` the next time
a neighbour changes (`SetBlock` does not queue one for the block itself; see 02), so a block
that needs support and has none sits there until something next to it changes, then breaks.

The behaviours that break or drop a block (all VSEssentials `BlockBehavior*`):

- `Unstable`: attached through `attachedToFaces`, default `down`; breaks when the neighbour
  there cannot be attached to (`CanAttachBlockAt`, which reads that neighbour's `SideSolid`).
  Firepits carry it.
- `UnstableFalling`: falls like sand or gravel. Loose boulders, snow layers, sand, gravel.
- `UnstableRock`: may collapse, with the world's rock instability setting on.
- `BreakIfFloating`, `HorizontalAttachable`, `OmniAttachable`, `Ladder`.

And the classes whose `OnNeighbourBlockChange` breaks the block (read from the decompiled
bodies; `catalogue/engine-classes.json` lists every registered class and its base chain):
`BlockRequireFertileGround` and everything under it (`BlockPlant`, saplings, reeds, ferns,
mushrooms, water plants: `CanPlantStay`), `BlockGroundAndSideAttachable` (torches, oil lamps),
`BlockLayered`, the piles (`BlockGroundStorage`, coal, firewood, peat, plank, ingot, plate),
`BlockVines`, `BlockHangingLichen`, `BlockGlowworms`, coatings, `BlockStalagSection`,
`BlockKnappingSurface`, `BlockClayForm`, and the mechanical power parts.

Doors do not: `BlockDoor.OnNeighbourBlockChange` only calls the base.

## 4. Pitfalls

1. **Peat brick is not a block.** Its own JSON says "There's no real reason why this is a block.
   Should be an item instead." It is a GroundStorable stack piece with a 5 x 2 x 7 voxel shape.
   A wall of it is a stack of floating bricks, which is exactly what `shelter-norse` built.
   The full block is `peat-none`.
2. **Do not judge solidity by `SideSolid`.** It defaults to true. A small decorative block
   with no side keys claims six solid sides, and the engine will let other blocks attach to
   it. Use the shape box and fill (`fullSolidCube` in the catalogue).
3. **A full-size box is not a full block.** Stairs, slanted roofing and a crate all measure 16
   on every axis. Fill tells them apart, and the side flags of the roofing and stairs are
   honest because their JSON sets them.
4. **Some blocks are drawn by their block entity.** A crate has no shape key and so measures as
   the default cube; what is drawn comes from its block entity. The catalogue says so in the
   entry's `unknown`.
5. **Shapes can pass outside their cell.** Thatch overhangs, sod grass rises, doors are two
   tall, snowed stairs carry a cap. A box past 0..16 is real, not an error.
6. **A wildcard texture or shape (`free*`) is a set of random alternates.** The catalogue
   measures and shows the first file it matches and notes the rest.

## What this means for F&F

- **Blueprints are checked against the catalogue.** BlueprintForge refuses a block laid on a
  block that does not reach the top of its cell, a course of a block too small to be one, and
  a block that needs support with no solid face to attach to. See
  `tools/BlueprintForge/README.md`.
- **A placed block of a natural-ground code is the ground to the mod.** `peat` and `soil` are on
  `compat.json`'s `naturalGround` list, so `VillageRegistry.MayBuildOver` would let a later
  building be placed over a wall built of them, and `IsNaturalGround` treats them as overburden.
  That is why the Norse turf walls are `packeddirt` (on `builtPrefixes`) rather than peat.
- **`Ground.IsTerrain` decides by material** and every earth wall block (`cob`, `mudbrick`,
  `rammed`, `packeddirt`, peat, soil) is Soil. `Ground.InColumn` climbs Soil piled on Soil, so
  a column search that starts inside an earth-walled house can climb its wall. This is not new
  with this change; cob walls have the same property. Noted for whoever owns `Ground.cs`.
- **The builder places by `SetBlock`**, so a block that needs support is never refused at
  placement. Rule 3 in the forge is the only thing that catches it.

## Sources

- VSEssentials `Vintagestory.ServerMods.NoObf.BlockType`: constructor (default shape), field
  defaults (`DrawType`, `DefaultCollisionBox`), `OnDeserialized`, `ResolveDict`,
  `ResolveStringBoolDictFaces`, `InitBlock` (side flags).
- VSEssentials `Vintagestory.ServerMods.NoObf.RegistryObjectType.solveByType`.
- VintagestoryAPI `Block` field defaults (`SideSolid`, `SideOpaque`, `CollisionBoxes`),
  `Block.OnNeighbourBlockChange`; `ShapeElement.GetLocalTransformMatrix`; `CompositeShape`;
  `EnumDrawType`.
- VSEssentials and VSSurvivalMod `RegisterBlockClass` and `RegisterBlockBehaviorClass` calls;
  `BlockBehaviorUnstable` (`attachedToFaces`, `IsAttached`); `BlockRequireFertileGround`
  (`CanPlantStay`); `BlockDoor.OnNeighbourBlockChange`.
- Assets: `survival/blocktypes/soil/peatbrick.json`, `soil/peat.json`, `clay/daub-and-wattle.json`,
  `roofing/slantedroofing.json`, `shapes/block/peatbrick.json`.
- F&F: `assets/foundriesfrontiers/config/compat.json`, `src/Core/Ground.cs`,
  `src/Village/VillageRegistry.Building.cs` (`MayBuildOver`, `IsNaturalGround`).

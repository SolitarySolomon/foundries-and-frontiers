using System;
using System.Collections.Generic;
using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// A door or gate found at one cell, read live. Never kept beyond the moment it was
    /// read: whether a door is open, locked or still there is a question for the world
    /// every time, not for a cache.
    /// </summary>
    public sealed class DoorRef
    {
        /// <summary>The door's own block (the one carrying the block entity), or the gate cell.</summary>
        public BlockPos Pos;

        /// <summary>A hinged door (every vanilla door since 1.20, and the village's own), or null.</summary>
        public BEBehaviorDoor Door;

        /// <summary>A fence gate, or a legacy door, or null.</summary>
        public BlockBaseDoor Gate;

        public bool IsOpen => Door != null ? Door.Opened : Gate != null && Gate.IsOpened();
    }

    /// <summary>
    /// What a villager may do with a door, and doing it the way a player does.
    ///
    /// Decompiled, 1.22.7. A player opening a door runs
    /// BEBehaviorDoor.OnBlockInteractStart, which (after the Lockable behaviour has had
    /// its say) is ToggleDoorState(byPlayer, !opened). That sets the state, starts the
    /// wing animation, toggles the paired wing of a double door, plays the open or close
    /// sound to everyone except byPlayer, marks the block entity dirty so clients receive
    /// it, and triggers neighbour updates for rooms. The engine's own non-player trigger,
    /// BlockBehaviorDoor.Activate, calls the same method with a null player, and this does
    /// the same, so a villager's door sounds and syncs exactly as a player's does and
    /// every player in range hears it.
    ///
    /// Vanilla AI has nothing to copy here: VSEssentials' pathfinding and tasks never
    /// mention doors, and traders do not open them.
    ///
    /// What a villager never opens, each read from the game rather than assumed:
    ///  - anything reinforced or locked through ModSystemBlockReinforcement, on any cell
    ///    of the door or its pair (the plumb and square and the padlock reinforce the
    ///    cell the player was looking at, which may be the upper half, and nothing in the
    ///    reinforcement system follows a multiblock back to its door);
    ///  - a door inside a land claim that does not allow use or traverse to everyone,
    ///    which is the engine's own rule for a null player (WorldMap.TestBlockAccess, the
    ///    Traverse branch);
    ///  - a story-locked door, a barred door still barred, a door that is not
    ///    handopenable (the heavy metal ones);
    ///  - a door with a breakOnTriggerChance (the crude door, 8%). With a null player
    ///    ToggleDoorState reads byPlayer.WorldData when the roll fails and throws, and
    ///    with any player it breaks the door, which is a villager wrecking something a
    ///    player built.
    /// </summary>
    public static class DoorPassage
    {
        /// <summary>
        /// The door or gate occupying this cell, through a multiblock part to its door
        /// where there is one, or null.
        /// </summary>
        public static DoorRef Resolve(IBlockAccessor ba, BlockPos pos, Block block = null)
        {
            if (ba == null || pos == null) return null;
            block ??= ba.GetBlock(pos);
            if (block == null || block.Id == 0) return null;

            if (block is BlockBaseDoor gate)
            {
                return new DoorRef { Pos = pos.Copy(), Gate = gate };
            }

            BEBehaviorDoor door = ba.GetBlockEntity(pos)?.GetBehavior<BEBehaviorDoor>();
            if (door == null && block is BlockMultiblock mb && mb.OffsetInv != null)
            {
                door = ba.GetBlockEntity(pos.AddCopy(mb.OffsetInv))?.GetBehavior<BEBehaviorDoor>();
            }
            if (door == null || door.Pos == null) return null;
            return new DoorRef { Pos = door.Pos.Copy(), Door = door };
        }

        /// <summary>
        /// Whether a villager may open this door. Read per call, never remembered.
        /// </summary>
        public static bool MayOpen(IWorldAccessor world, ModSystemBlockReinforcement reinforcement, DoorRef d)
        {
            if (world == null || d == null) return false;

            if (d.Gate != null)
            {
                // Only the two fence gate classes. Their Activate takes a null player
                // safely; the legacy BlockDoor's Open has the same breakOnTriggerChance
                // trap as above, and a modded subclass may do anything.
                if (!(d.Gate is BlockFenceGate) && !(d.Gate is BlockFenceGateRoughHewn)) return false;
                return CellFree(world, reinforcement, d.Pos);
            }

            if (!DoorFree(world, reinforcement, d.Door)) return false;

            // ToggleDoorState swings the pair too, so the pair has to be free as well.
            BEBehaviorDoor pair = Partner(d.Door);
            return pair == null || DoorFree(world, reinforcement, pair);
        }

        private static bool DoorFree(IWorldAccessor world, ModSystemBlockReinforcement reinforcement, BEBehaviorDoor door)
        {
            BlockBehaviorDoor bh = door?.doorBh;
            if (bh == null || door.Block == null || door.Pos == null) return false;
            if (!bh.handopenable) return false;
            if (door.StoryLockedCode != null) return false;
            if (door.Block.Attributes?["breakOnTriggerChance"].AsFloat(0f) > 0f) return false;
            BEBehaviorDoorBarLock bar = door.Blockentity?.GetBehavior<BEBehaviorDoorBarLock>();
            if (bar != null && bar.IsLocked) return false;

            bool free = true;
            bh.IterateOverEach(door.Pos, door.RotateYRad, door.InvertHandles, cell =>
            {
                if (!CellFree(world, reinforcement, cell)) { free = false; return false; }
                return true;
            });
            return free;
        }

        private static bool CellFree(IWorldAccessor world, ModSystemBlockReinforcement reinforcement, BlockPos cell)
        {
            // Any reinforcement at all, locked or not. A player who reinforced a door
            // meant it to be theirs.
            if (reinforcement != null && reinforcement.GetReinforcment(cell) != null) return false;

            LandClaim[] claims = world.Claims?.Get(cell);
            if (claims != null)
            {
                foreach (LandClaim claim in claims)
                {
                    if (claim != null && !claim.AllowUseEveryone && !claim.AllowTraverseEveryone) return false;
                }
            }
            return true;
        }

        private static BEBehaviorDoor Partner(BEBehaviorDoor door)
        {
            if (door == null) return null;
            // Mirrors which wing ToggleDoorState swings along with this one.
            BEBehaviorDoor left = door.LeftDoor;
            if (left != null && door.InvertHandles) return left;
            return door.RightDoor;
        }

        /// <summary>
        /// Opens or closes a door the way a player would. Returns what the door is now,
        /// read back after the call, not what was asked for.
        /// </summary>
        public static bool SetOpen(IWorldAccessor world, DoorRef d, bool open, Entity by)
        {
            if (world == null || d == null) return false;

            if (d.Door != null)
            {
                if (d.Door.Opened != open)
                {
                    d.Door.ToggleDoorState(null, open);
                    RefreshBoxes(world, d.Door);
                    RefreshBoxes(world, Partner(d.Door));
                }
                return d.Door.Opened == open;
            }

            if (d.Gate != null)
            {
                if (d.Gate.IsOpened() != open)
                {
                    // Block.Activate is the engine's non-player trigger, and both fence gate
                    // classes override it to swap the opened/closed variant. It plays no
                    // sound, so the sound OnBlockInteractStart plays is played here.
                    TreeAttribute args = new TreeAttribute();
                    args.SetBool("opened", open);
                    Caller caller = new Caller { Type = EnumCallerType.Entity, Entity = by };
                    d.Gate.Activate(world, caller, new BlockSelection { Position = d.Pos.Copy() }, args);
                    world.PlaySoundAt(
                        AssetLocation.Create(d.Gate.Attributes?["triggerSound"].AsString("sounds/block/door") ?? "sounds/block/door", d.Gate.Code.Domain),
                        d.Pos, 0.0, null);
                }
                // The gate block was exchanged for its other variant, so read it again.
                return world.BlockAccessor.GetBlock(d.Pos) is BlockBaseDoor now && now.IsOpened() == open;
            }
            return false;
        }

        private static readonly MethodInfo UpdateHitBoxes =
            typeof(BEBehaviorDoor).GetMethod("UpdateHitBoxes", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        /// <summary>
        /// Rebuilds the server's copy of a door's collision boxes from its current rotation.
        /// Decompiled: BEBehaviorDoor recomputes them in Initialize and, after that, only
        /// in FromTreeAttributes on the client. ToggleDoorState only switches between the
        /// two arrays, so a door whose rotation was set after it initialised (a schematic
        /// placement, see RefreshDoorBoxes in VillageRegistry.Building.cs) swings the wrong
        /// boxes on the server, where villagers collide. Cheap and idempotent.
        /// </summary>
        private static void RefreshBoxes(IWorldAccessor world, BEBehaviorDoor door)
        {
            if (door == null || UpdateHitBoxes == null) return;
            try { UpdateHitBoxes.Invoke(door, null); }
            catch (Exception e)
            {
                world.Logger.Warning("[F&F] Could not refresh the door boxes at {0}: {1}", door.Pos, e.Message);
            }
        }

        /// <summary>Every cell this door, and its pair, fill. Gates fill one.</summary>
        public static List<BlockPos> Cells(DoorRef d)
        {
            List<BlockPos> cells = new List<BlockPos>();
            if (d == null) return cells;
            if (d.Door == null) { cells.Add(d.Pos.Copy()); return cells; }
            AddCells(d.Door, cells);
            AddCells(Partner(d.Door), cells);
            return cells;
        }

        private static void AddCells(BEBehaviorDoor door, List<BlockPos> cells)
        {
            if (door?.doorBh == null || door.Pos == null) return;
            door.doorBh.IterateOverEach(door.Pos, door.RotateYRad, door.InvertHandles, cell =>
            {
                cells.Add(cell.Copy());
                return true;
            });
        }

        /// <summary>
        /// Whether anything with a body (a person, an animal, a dropped item) is in the
        /// door's cells, so that closing it now would shut it on them.
        /// </summary>
        public static bool Occupied(IWorldAccessor world, DoorRef d, out bool openerInside, Entity opener)
        {
            openerInside = false;
            List<BlockPos> cells = Cells(d);
            if (cells.Count == 0) return false;

            Vec3d centre = new Vec3d(d.Pos.X + 0.5, d.Pos.Y + 0.5, d.Pos.Z + 0.5);
            Entity[] near = world.GetEntitiesAround(centre, 5f, 5f, e => e.CollisionBox != null);
            if (near == null || near.Length == 0) return false;

            bool any = false;
            foreach (BlockPos c in cells)
            {
                Cuboidd cell = new Cuboidd(c.X, c.Y, c.Z, c.X + 1, c.Y + 1, c.Z + 1);
                foreach (Entity e in near)
                {
                    if (e.Pos.Dimension != c.dimension) continue;
                    if (!cell.Intersects(e.CollisionBox, e.Pos.X, e.Pos.Y, e.Pos.Z)) continue;
                    any = true;
                    if (opener != null && e.EntityId == opener.EntityId) openerInside = true;
                }
            }
            return any;
        }
    }
}

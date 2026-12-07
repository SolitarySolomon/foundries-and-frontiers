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

        /// <summary>A fence gate or a legacy door, or null. Read for whether it is open; never toggled.</summary>
        public BlockBaseDoor Gate;

        /// <summary>
        /// True when the cell asked about is one of a wide door's back cells, where its
        /// wings swing to, rather than the doorway. Never opened or closed through.
        /// </summary>
        public bool SwingCell;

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
    ///    Traverse branch), unless it is the founder's own claim and the config lets the
    ///    founder's village in (see LandClaims);
    ///  - a story-locked door, a barred door still barred, a door that is not
    ///    handopenable (the heavy metal ones);
    ///  - a door with a breakOnTriggerChance (the crude door, 8%). With a null player
    ///    ToggleDoorState reads byPlayer.WorldData when the roll fails and throws, and
    ///    with any player it breaks the door, which is a villager wrecking something a
    ///    player built;
    ///  - a fence gate, ever. See MayOpen.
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
                // A wide door (the 2x2, 2x3 and 2x4 gates) fills width x height x width:
                // BlockBehaviorDoor.IterateOverEach walks "right", "up" and "back". Only the
                // front row is the doorway. The cells behind it are where the wings swing
                // to, and a path running along the wall through them does not go through
                // the door; treating them as door cells charged that path for a door and
                // had the walker open a gate it was never going to use.
                if (door != null && door.Pos != null && !InFrontRow(door, pos))
                {
                    return new DoorRef { Pos = door.Pos.Copy(), Door = door, SwingCell = true };
                }
            }
            if (door == null || door.Pos == null) return null;
            return new DoorRef { Pos = door.Pos.Copy(), Door = door };
        }

        private static bool InFrontRow(BEBehaviorDoor door, BlockPos pos)
        {
            BlockBehaviorDoor bh = door.doorBh;
            if (bh == null || door.Pos == null) return false;
            for (int right = 0; right < bh.width; right++)
            {
                for (int up = 0; up < bh.height; up++)
                {
                    Vec3i o = door.getAdjacentOffset(right, 0, up);
                    if (door.Pos.X + o.X == pos.X && door.Pos.Y + o.Y == pos.Y && door.Pos.Z + o.Z == pos.Z) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Whether a villager may open this door. Read per call, never remembered.
        /// </summary>
        public static bool MayOpen(IWorldAccessor world, ModSystemBlockReinforcement reinforcement, DoorRef d, Village village = null)
        {
            if (world == null || d == null) return false;

            // Fence gates and legacy doors are never opened. A gate is what keeps a
            // player's animals in a pen, and even a gate shut again a moment later is open
            // long enough for a sheep to follow the villager out; the village builds none
            // of its own. An open one is still walked through, as a player could.
            if (d.Door == null || d.SwingCell) return false;

            if (!DoorFree(world, reinforcement, d.Door, village)) return false;

            // ToggleDoorState swings the pair too, so the pair has to be free as well. If
            // the pair cannot be looked at safely, the door is not opened.
            if (!TryPartner(world, d.Door, out BEBehaviorDoor pair)) return false;
            return pair == null || DoorFree(world, reinforcement, pair, village);
        }

        private static bool DoorFree(IWorldAccessor world, ModSystemBlockReinforcement reinforcement, BEBehaviorDoor door, Village village)
        {
            BlockBehaviorDoor bh = door?.doorBh;
            if (bh == null || door.Block == null || door.Pos == null) return false;
            // ToggleDoorState reads Block.Attributes["breakOnTriggerChance"] with no null
            // check, so a modded door declaring no attributes would throw on the AI tick.
            if (door.Block.Attributes == null) return false;
            if (!bh.handopenable) return false;
            if (door.StoryLockedCode != null) return false;
            if (door.Block.Attributes?["breakOnTriggerChance"].AsFloat(0f) > 0f) return false;
            BEBehaviorDoorBarLock bar = door.Blockentity?.GetBehavior<BEBehaviorDoorBarLock>();
            if (bar != null && bar.IsLocked) return false;

            bool free = true;
            bh.IterateOverEach(door.Pos, door.RotateYRad, door.InvertHandles, cell =>
            {
                if (!CellFree(world, reinforcement, cell, village)) { free = false; return false; }
                return true;
            });
            return free;
        }

        private static bool CellFree(IWorldAccessor world, ModSystemBlockReinforcement reinforcement, BlockPos cell, Village village)
        {
            // Any reinforcement at all, locked or not. A player who reinforced a door
            // meant it to be theirs.
            if (reinforcement != null && reinforcement.GetReinforcment(cell) != null) return false;

            // The engine's Traverse rule for a null player, through the shared check, so the
            // founder's own claims let their village through its own doors. With no village
            // known (an opener since unloaded), every claim that refuses traverse refuses.
            return LandClaims.Allows(village, cell, ClaimAccess.Traverse);
        }

        /// <summary>
        /// The wing ToggleDoorState swings along with this one, or null for none. False
        /// when that cannot be asked safely: the engine's LeftDoor and RightDoor getters
        /// forget the pairing (and save it forgotten) when the other wing reads as
        /// missing, which an unloaded chunk next door makes it do. A pair sits within
        /// the two doors' widths, at most four blocks along the wall, so every chunk that
        /// close must be loaded before they are called.
        /// </summary>
        /// <summary>
        /// Whether this door's pair can be looked up without the engine forgetting it. When
        /// it cannot, MayOpen says no for a reason that will pass, which the closer has to
        /// tell apart from a lock.
        /// </summary>
        public static bool PairLookupSafe(IWorldAccessor world, DoorRef d)
        {
            return d?.Door == null || TryPartner(world, d.Door, out _);
        }

        private static bool TryPartner(IWorldAccessor world, BEBehaviorDoor door, out BEBehaviorDoor pair)
        {
            pair = null;
            if (door?.Pos == null) return false;
            IBlockAccessor ba = world.BlockAccessor;
            BlockPos p = door.Pos;
            const int R = 4;
            if (ba.GetChunk((p.X - R) >> 5, p.InternalY >> 5, (p.Z - R) >> 5) == null) return false;
            if (ba.GetChunk((p.X + R) >> 5, p.InternalY >> 5, (p.Z - R) >> 5) == null) return false;
            if (ba.GetChunk((p.X - R) >> 5, p.InternalY >> 5, (p.Z + R) >> 5) == null) return false;
            if (ba.GetChunk((p.X + R) >> 5, p.InternalY >> 5, (p.Z + R) >> 5) == null) return false;

            // Mirrors which wing ToggleDoorState swings along with this one.
            BEBehaviorDoor left = door.LeftDoor;
            pair = left != null && door.InvertHandles ? left : door.RightDoor;
            return true;
        }

        /// <summary>
        /// Opens or closes a door the way a player would. Returns what the door is now,
        /// read back after the call, not what was asked for.
        /// </summary>
        public static bool SetOpen(IWorldAccessor world, DoorRef d, bool open, Entity by)
        {
            if (world == null || d == null) return false;

            // Gates and swing cells are never toggled; see MayOpen.
            if (d.Door == null || d.SwingCell) return false;

            if (d.Door.Opened != open)
            {
                try
                {
                    d.Door.ToggleDoorState(null, open);
                }
                catch (Exception e)
                {
                    // A modded door doing something the vanilla one does not. Better a
                    // failed journey than an exception on the server's AI tick.
                    world.Logger.Warning("[F&F] A villager could not {0} the door at {1}: {2}",
                        open ? "open" : "close", d.Pos, e.Message);
                    return false;
                }
                RefreshBoxes(world, d.Door);
                if (TryPartner(world, d.Door, out BEBehaviorDoor pair)) RefreshBoxes(world, pair);
            }
            return d.Door.Opened == open;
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
        public static List<BlockPos> Cells(IWorldAccessor world, DoorRef d)
        {
            List<BlockPos> cells = new List<BlockPos>();
            if (d == null) return cells;
            if (d.Door == null) { cells.Add(d.Pos.Copy()); return cells; }
            AddCells(d.Door, cells);
            if (world != null && TryPartner(world, d.Door, out BEBehaviorDoor pair)) AddCells(pair, cells);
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
        /// Whether a living creature (a person, a villager, an animal) is in the
        /// door's cells, so that closing it now would shut it on them. Dropped items and
        /// corpses do not count: a door is not held open for ever by a stick on the floor.
        /// </summary>
        public static bool Occupied(IWorldAccessor world, DoorRef d, out bool openerInside, Entity opener)
        {
            openerInside = false;
            List<BlockPos> cells = Cells(world, d);
            if (cells.Count == 0) return false;

            Vec3d centre = new Vec3d(d.Pos.X + 0.5, d.Pos.Y + 0.5, d.Pos.Z + 0.5);
            Entity[] near = world.GetEntitiesAround(centre, 5f, 5f, e => e is EntityAgent && e.Alive && e.CollisionBox != null);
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

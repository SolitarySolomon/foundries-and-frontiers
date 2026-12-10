using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Walks the villager to a target block along a real path.
    ///
    /// This is the movement primitive the whole mod is built on. Every job in Phase B is
    /// some arrangement of "go here, do something, go there, put it down", so this task's
    /// job is to be reliable rather than clever: find a path, follow it, notice when it
    /// has gone wrong, and say so honestly through the counters.
    ///
    /// It deliberately does NOT teleport on failure. Upstream's recovery hop is the thing
    /// the design says to drive toward zero, so failures are counted and surfaced rather
    /// than papered over. Recovery belongs to whatever set the target, which knows what
    /// the villager was trying to achieve.
    ///
    /// Doors are opened, not walked into. The path says which waypoints stand in a door
    /// or gate; when the villager is within reach of one that is shut, it stops, asks the
    /// door again whether it may open it (the path may be minutes old), opens it the way a
    /// player does, waits for the swing, and walks on. DoorCloserSystem shuts it again once
    /// the villager is through and the doorway is clear. A door it may no longer open is a
    /// failed journey, reported as one, so whoever sent it plans again and the pathfinder,
    /// now seeing the door shut to it, goes round.
    /// </summary>
    public class AiTaskVillagerGoto : FFTaskBase
    {
        /// <summary>Short and frequent by design: not a loop (FFTaskBase.WatchForLoop).</summary>
        protected override bool CountsForLoops => false;

        // A journey in progress must be ticked properly, so this is the one task that
        // wants asking often. It is still gated behind having a target at all.
        protected override float ThinkIntervalSec => 0.25f;

        // Villagers must keep walking to work whether or not anyone is watching.
        protected override float ObservedRangeBlocks => -1f;

        private const double ArrivedDistSq = 2.0;
        private const double NodeReachedDistSq = 1.4;
        private const float StuckCheckSec = 1.5f;
        private const double StuckMinProgressSq = 0.09;

        private List<Vec3d> waypoints;
        private int nodeIndex;
        private float moveSpeed = MoveSpeeds.Walk;

        /// <summary>
        /// The order this journey was planned for.
        ///
        /// Needed because this task cannot be preempted: it is alone in its slot and its
        /// cancel priority equals its priority, so once running it must finish. Without
        /// comparing, a villager who was told to flee mid-walk carried on strolling to
        /// the tree they were originally sent to and then reported that they had arrived
        /// somewhere they had never been.
        /// </summary>
        private BlockPos plannedFor;

        private PathfindingSystem pathfindingSystem;

        private float stuckAccum;
        private Vec3d lastPos;
        private int stuckStrikes;

        /// <summary>
        /// For each waypoint, the door or gate cell it stands in, or null. Parallel to
        /// waypoints, and null whenever waypoints is.
        /// </summary>
        private List<BlockPos> doorCells;

        /// <summary>
        /// For each door waypoint, whether the villager's feet have been in that cell.
        /// A door waypoint counts as reached only then, not at the usual 1.2 blocks short,
        /// because short of the cell is still on the near side of the door: counting it
        /// reached there let the walker move its target past a door that was still shut
        /// and never look at it again.
        /// </summary>
        private bool[] doorEntered;

        /// <summary>Doors this journey opened, with the waypoint index they were opened for.</summary>
        private readonly List<(int index, BlockPos door)> openedDoors = new List<(int, BlockPos)>();

        /// <summary>Seconds left standing still while a door swings open.</summary>
        private float doorPause;

        /// <summary>
        /// Within this, horizontally, of a door cell's centre the villager opens it. A
        /// step past the previous waypoint, which NodeReachedDistSq lets be up to about
        /// 1.2 blocks short of it, so a villager never has to touch the door to reach it.
        /// </summary>
        private const double DoorReachSq = 2.25 * 2.25;

        /// <summary>
        /// How long to stand while the wing swings. The client animates it at the door's
        /// own easingSpeed; this only has to look like a person waiting for it.
        /// </summary>
        private const float DoorPauseSec = 0.4f;

        private DoorCloserSystem doorCloser;
        private ModSystemBlockReinforcement reinforcement;

        public AiTaskVillagerGoto(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        protected override bool ShouldRun()
        {
            return Villager?.GotoTarget != null;
        }

        protected override void OnStart()
        {
            waypoints = null;
            doorCells = null;
            doorEntered = null;
            openedDoors.Clear();
            doorPause = 0;
            nodeIndex = 0;
            stuckAccum = 0;
            stuckStrikes = 0;
            lastPos = entity.Pos.XYZ.Clone();

            BlockPos target = Villager?.GotoTarget;
            if (target == null) return;

            plannedFor = target.Copy();
            moveSpeed = Villager.GotoSpeed;

            var system = ModSystemCache.Get(entity.Api, ref pathfindingSystem);
            VillagerPathfind pf = system?.Pathfinder;
            if (pf == null) { Fail("no pathfinder"); return; }

            BlockPos start = pf.GetStartPos(entity.Pos.XYZ);
            waypoints = pf.FindPathAsWaypoints(start, target, entity, out doorCells);
            doorEntered = doorCells == null ? null : new bool[doorCells.Count];

            if (waypoints == null || waypoints.Count == 0)
            {
                // Either genuinely unreachable, or we are already standing on it.
                if (entity.Pos.SquareDistanceTo(target.ToVec3d().Add(0.5, 0, 0.5)) < ArrivedDistSq)
                {
                    Arrive();
                }
                else
                {
                    Fail("no path");
                }
                return;
            }

            DevStats.Bump(DevStats.PathsFound);
            entity.AnimManager?.StartAnimation(MoveSpeeds.AnimationFor(moveSpeed));
        }

        protected override bool OnTick(float dt)
        {
            BlockPos want = Villager?.GotoTarget;
            if (want == null) return false;

            // Somebody changed their mind while this was walking. Replan rather than
            // finish the old journey and claim to have arrived at the new one.
            if (plannedFor == null || !want.Equals(plannedFor))
            {
                entity.AnimManager?.StopAnimation(MoveSpeeds.AnimationFor(moveSpeed));
                OnStart();
                return waypoints != null && waypoints.Count > 0;
            }

            if (waypoints == null || nodeIndex >= waypoints.Count) return false;

            if (doorPause > 0)
            {
                doorPause -= dt;
                Halt();
                // Standing still on purpose is not being stuck.
                stuckAccum = 0;
                lastPos = entity.Pos.XYZ.Clone();
                return true;
            }

            TrackDoorways();

            // Before the reached test, not after it: a villager can start a journey, or be
            // standing, within reach of a door waypoint, and a shut door there has to be
            // seen before anything else happens.
            if (!OpenDoorsAhead(out bool opened)) return false;
            if (opened) return true;

            Vec3d node = waypoints[nodeIndex];

            double dx = node.X - entity.Pos.X;
            double dz = node.Z - entity.Pos.Z;

            bool doorStillAhead = doorCells != null && doorCells[nodeIndex] != null && !doorEntered[nodeIndex];
            if (!doorStillAhead && dx * dx + dz * dz < NodeReachedDistSq)
            {
                nodeIndex++;
                if (nodeIndex >= waypoints.Count) { Arrive(); return false; }
                return true;
            }

            // Face and walk. Physics does the rest.
            entity.Pos.Yaw = (float)System.Math.Atan2(dx, dz);
            entity.ServerControls.Forward = true;
            entity.Controls.Forward = true;
            entity.Controls.WalkVector.Set(
                System.Math.Sin(entity.Pos.Yaw) * moveSpeed, 0,
                System.Math.Cos(entity.Pos.Yaw) * moveSpeed);

            if (entity is EntityAgent agent) agent.BodyYaw = entity.Pos.Yaw;

            return !CheckStuck(dt);
        }

        /// <summary>
        /// Opens a shut door on the next stretch of path once it is within reach. Returns
        /// false when the journey has failed (a door it may not, or could not, open);
        /// opened is true when it has just opened one and is standing for the swing.
        /// </summary>
        private bool OpenDoorsAhead(out bool opened)
        {
            opened = false;
            if (doorCells == null) return true;

            IWorldAccessor world = entity.World;
            int last = System.Math.Min(nodeIndex + 1, doorCells.Count - 1);
            // From the start of the path, not from the waypoint before the current one:
            // the waypoint after a door counts as reached about a third of the way into
            // the door cell, so the door can be two or more behind while the villager is
            // still standing in it. The skip below is cheap and the paths are short.
            for (int i = 0; i <= last; i++)
            {
                BlockPos cell = doorCells[i];
                if (cell == null) continue;
                // A door behind the current waypoint matters only while the villager is
                // still standing in it (somebody shut it on them). Once through, a door
                // shut behind them is somebody else's business.
                if (i < nodeIndex && !FeetIn(cell)) continue;

                double cx = cell.X + 0.5 - entity.Pos.X;
                double cz = cell.Z + 0.5 - entity.Pos.Z;
                if (cx * cx + cz * cz > DoorReachSq) break;
                if (System.Math.Abs(cell.Y - entity.Pos.Y) > 2.5) break;

                DoorRef door = DoorPassage.Resolve(world.BlockAccessor, cell);
                // Gone since the path was planned, or open: nothing to do here. If it was
                // replaced by a wall the stuck check will say so.
                if (door == null || door.IsOpen) continue;

                ModSystemCache.Get(entity.Api, ref reinforcement);
                if (!DoorPassage.MayOpen(world, reinforcement, door, LandClaims.VillageOf(entity)))
                {
                    Fail("door shut to villagers");
                    return false;
                }
                if (!DoorPassage.SetOpen(world, door, true, entity))
                {
                    Fail("door would not open");
                    return false;
                }

                // Opened, so it is this villager's to close again behind it.
                ModSystemCache.Get(entity.Api, ref doorCloser)?.Opened(door.Pos, entity);
                openedDoors.Add((i, door.Pos.Copy()));

                entity.Pos.Yaw = (float)System.Math.Atan2(cx, cz);
                if (entity is EntityAgent agent) agent.BodyYaw = entity.Pos.Yaw;
                Halt();
                doorPause = DoorPauseSec;
                stuckAccum = 0;
                lastPos = entity.Pos.XYZ.Clone();
                opened = true;
                return true;
            }
            return true;
        }

        private bool FeetIn(BlockPos cell)
        {
            return (int)System.Math.Floor(entity.Pos.X) == cell.X
                && (int)System.Math.Floor(entity.Pos.Z) == cell.Z
                && System.Math.Abs(entity.Pos.Y - cell.Y) <= 1.0;
        }

        /// <summary>
        /// Notes which door cells the villager has stood in, and tells the closer about a
        /// door this journey opened once the villager has stood in it and stepped out.
        /// What is reported is what happened, not where the path says the villager will
        /// be: the closer still waits for the doorway to be clear of its body.
        /// </summary>
        private void TrackDoorways()
        {
            if (doorCells == null) return;
            int last = System.Math.Min(nodeIndex + 1, doorCells.Count - 1);
            for (int i = System.Math.Max(0, nodeIndex - 1); i <= last; i++)
            {
                if (doorCells[i] != null && FeetIn(doorCells[i])) doorEntered[i] = true;
            }

            if (openedDoors.Count == 0) return;
            DoorCloserSystem closer = ModSystemCache.Get(entity.Api, ref doorCloser);
            for (int i = openedDoors.Count - 1; i >= 0; i--)
            {
                int idx = openedDoors[i].index;
                if (!doorEntered[idx] || FeetIn(doorCells[idx])) continue;
                closer?.Passed(openedDoors[i].door, entity);
                openedDoors.RemoveAt(i);
            }
        }

        private void Halt()
        {
            entity.Controls.Forward = false;
            entity.ServerControls.Forward = false;
            entity.Controls.WalkVector.Set(0, 0, 0);
        }

        /// <summary>
        /// Three consecutive intervals with no real movement means something is wrong -
        /// geometry, a closed door, another villager in a doorway. Give up honestly and
        /// let the counters record it.
        /// </summary>
        private bool CheckStuck(float dt)
        {
            stuckAccum += dt;
            if (stuckAccum < StuckCheckSec) return false;
            stuckAccum = 0;

            double moved = entity.Pos.XYZ.SquareDistanceTo(lastPos);
            lastPos = entity.Pos.XYZ.Clone();

            if (moved >= StuckMinProgressSq) { stuckStrikes = 0; return false; }

            stuckStrikes++;
            if (stuckStrikes < 3) return false;

            Fail("stuck");
            return true;
        }

        private void Arrive()
        {
            Villager?.OnGotoArrived();
            Stop();
        }

        private void Fail(string reason)
        {
            DevStats.Bump(DevStats.PathsFailed);
            // Info, so a villager failing the same walk over and over shows at the default
            // levels; the repeat counter folds the loop into one line and a count.
            if (FFLog.On(FFLog.Cat.Path))
            {
                FFLog.Info(FFLog.Cat.Path, "{0} could not get from {1} to {2}: {3}.",
                    Villager?.LogName ?? "#" + entity.EntityId, entity.Pos.AsBlockPos, plannedFor?.ToString() ?? "?", reason);
            }
            entity.Api.Logger.VerboseDebug("F&F goto failed for {0}: {1}", entity.EntityId, reason);
            Villager?.OnGotoFailed(reason);
            Stop();
        }

        private void Stop()
        {
            waypoints = null;
            doorCells = null;
            doorEntered = null;
            // Any door still listed was opened and not yet gone past. The closer puts it
            // back once it has waited to see whether the villager comes through anyway.
            openedDoors.Clear();
            doorPause = 0;
            plannedFor = null;
            nodeIndex = 0;
            Halt();
        }

        protected override void OnStop(bool cancelled)
        {
            entity.AnimManager?.StopAnimation(MoveSpeeds.AnimationFor(moveSpeed));
            Stop();
        }

        public override string DebugLabel()
        {
            if (waypoints == null) return "goto";
            return "goto " + nodeIndex + "/" + waypoints.Count;
        }
    }
}

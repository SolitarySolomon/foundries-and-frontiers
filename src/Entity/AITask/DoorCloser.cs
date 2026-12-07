using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Shuts the doors villagers opened, once they are through.
    ///
    /// Lives outside the walking task on purpose. A journey often ends a step past the
    /// door, with the villager still half in the doorway, and the next thing it does is a
    /// different task. If closing were the walking task's job, every house door would be
    /// left open by whoever arrived just inside it. Here the door waits until its cells
    /// are clear of everybody, the villager included, and then closes, so it is never
    /// shut on a person, an animal or a dropped item.
    ///
    /// A door is closed only if a villager found it closed and opened it, and only after
    /// that villager has been through it (seen in the doorway, or told by the walking
    /// task that it is past). If it never comes through, the door is put back the way
    /// it was found after a short wait. If somebody else closes it first, or locks it,
    /// or the villager walks out of reach while the doorway is still busy, it is left
    /// alone: a door is never closed from further away than a person could reach.
    /// </summary>
    public class DoorCloserSystem : ModSystem
    {
        private const int TickMs = 250;

        /// <summary>The villager never came through: put the door back after this long.</summary>
        private const long NeverPassedMs = 8000;

        /// <summary>Give up on a doorway that has stayed busy this long, and leave it open.</summary>
        private const long GiveUpMs = 30000;

        /// <summary>Further than this from the door and the villager could not close it by hand.</summary>
        private const double ReachBlocks = 6.0;

        private sealed class Pending
        {
            public BlockPos Pos;
            public long OpenerId;
            public long OpenedAtMs;
            public bool Passed;
        }

        private ICoreServerAPI sapi;
        private long listenerId;
        private readonly List<Pending> pending = new List<Pending>();
        private ModSystemBlockReinforcement reinforcement;

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

        public override void StartServerSide(ICoreServerAPI api)
        {
            base.StartServerSide(api);
            sapi = api;
            listenerId = api.Event.RegisterGameTickListener(OnTick, TickMs);
        }

        /// <summary>A villager has just opened the door at pos and means to walk through.</summary>
        public void Opened(BlockPos doorPos, Entity opener)
        {
            if (sapi == null || doorPos == null || opener == null) return;
            pending.RemoveAll(p => p.Pos.Equals(doorPos));
            pending.Add(new Pending
            {
                Pos = doorPos.Copy(),
                OpenerId = opener.EntityId,
                OpenedAtMs = sapi.World.ElapsedMilliseconds,
            });
        }

        /// <summary>The walking task has gone beyond this door on its path.</summary>
        public void Passed(BlockPos doorPos, Entity opener)
        {
            if (doorPos == null || opener == null) return;
            foreach (Pending p in pending)
            {
                if (p.OpenerId == opener.EntityId && p.Pos.Equals(doorPos)) p.Passed = true;
            }
        }

        private void OnTick(float dt)
        {
            if (pending.Count == 0) return;
            IWorldAccessor world = sapi.World;
            long now = world.ElapsedMilliseconds;
            ModSystemCache.Get(sapi, ref reinforcement);

            for (int i = pending.Count - 1; i >= 0; i--)
            {
                Pending p = pending[i];
                if (Settle(world, p, now)) pending.RemoveAt(i);
            }
        }

        /// <summary>True when this entry is finished with, closed or abandoned.</summary>
        private bool Settle(IWorldAccessor world, Pending p, long now)
        {
            // Chunk gone: nothing to close, and nothing to read.
            if (world.BlockAccessor.GetChunkAtBlockPos(p.Pos) == null) return true;

            DoorRef d = DoorPassage.Resolve(world.BlockAccessor, p.Pos);
            // Gone, or somebody already shut it.
            if (d == null || !d.IsOpen) return true;

            long age = now - p.OpenedAtMs;
            if (age > GiveUpMs) return true;

            Entity opener = world.GetEntityById(p.OpenerId);

            bool busy = DoorPassage.Occupied(world, d, out bool openerInside, opener);
            if (openerInside) p.Passed = true;
            if (busy) return false;

            if (!p.Passed && age < NeverPassedMs) return false;

            if (opener != null && opener.Alive)
            {
                double dx = opener.Pos.X - (p.Pos.X + 0.5);
                double dy = opener.Pos.Y - p.Pos.Y;
                double dz = opener.Pos.Z - (p.Pos.Z + 0.5);
                if (dx * dx + dy * dy + dz * dz > ReachBlocks * ReachBlocks) return true;
            }

            // Asked again: a door locked or claimed since it was opened is not touched.
            if (!DoorPassage.MayOpen(world, reinforcement, d)) return true;

            if (!DoorPassage.SetOpen(world, d, false, opener))
            {
                world.Logger.VerboseDebug("[F&F] A villager could not close the door at {0}", p.Pos);
            }
            return true;
        }

        public override void Dispose()
        {
            if (sapi != null && listenerId != 0) sapi.Event.UnregisterGameTickListener(listenerId);
            pending.Clear();
            sapi = null;
            base.Dispose();
        }
    }
}

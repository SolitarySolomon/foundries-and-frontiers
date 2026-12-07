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
    /// shut on a person or an animal.
    ///
    /// A door is closed only if a villager found it closed and opened it, and only after
    /// that villager has been through it (seen in the doorway, or told by the walking
    /// task it stood in the doorway and stepped out). If it never comes through, the door
    /// is put back the way it was found after a short wait. If somebody else closes it
    /// first, or locks or claims it, it is left alone.
    ///
    /// There is deliberately no "out of reach" rule. There was one, and it meant a
    /// villager whose journey failed at the door, or who waited behind a person in the
    /// doorway and then walked off, left the door open for good, which is the one outcome
    /// this exists to prevent. Restoring a door the village opened matters more than
    /// whether the hand that shuts it is close enough to be believable.
    /// </summary>
    public class DoorCloserSystem : ModSystem
    {
        private const int TickMs = 250;

        /// <summary>The villager never came through: put the door back after this long.</summary>
        private const long NeverPassedMs = 8000;

        /// <summary>
        /// Give up on a doorway a living creature has stood in this long, and leave it
        /// open. Long, because giving up is the failure; it only bounds the list.
        /// </summary>
        private const long GiveUpMs = 5 * 60 * 1000;

        private sealed class Pending
        {
            public BlockPos Pos;
            public long OpenerId;
            public long VillageId;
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
                VillageId = (opener as FFVillager)?.VillageId ?? 0,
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

            // Asked again: a door locked or claimed since it was opened is not touched.
            // A neighbouring chunk not loaded yet is a reason to wait, not a lock.
            if (!DoorPassage.PairLookupSafe(world, d)) return false;
            if (!DoorPassage.MayOpen(world, reinforcement, d,
                sapi.ModLoader.GetModSystem<VillageRegistry>()?.Get(p.VillageId))) return true;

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

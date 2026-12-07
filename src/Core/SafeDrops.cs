using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// <c>Block.GetDrops</c> asked with no player, which is how every job asks.
    ///
    /// A villager is not a player, so the jobs pass null, and the engine's own code copes:
    /// explosions do the same. Another mod's block need not. One that reads the player's
    /// held item without a null check throws, and a throw from inside an AI task comes out
    /// of the entity tick, which the engine catches and logs, and then the same villager
    /// asks again the next tick. So the job treats it as a block that drops nothing and
    /// says so once per block code.
    /// </summary>
    public static class SafeDrops
    {
        private static readonly HashSet<string> warned = new HashSet<string>();

        /// <summary>
        /// Ids of the blocks that threw. Block ids belong to one world, so this is emptied
        /// at every server start by <see cref="Reset"/>.
        /// </summary>
        private static readonly HashSet<int> throwing = new HashSet<int>();

        /// <summary>How many blocks have thrown, read without the lock so the scans' common case costs nothing.</summary>
        private static volatile int throwingCount;

        /// <summary>Forgets everything, for a new world.</summary>
        public static void Reset()
        {
            lock (warned) { warned.Clear(); throwing.Clear(); throwingCount = 0; }
        }

        /// <summary>
        /// Whether this block has thrown when asked for its drops. The engine's own break
        /// asks the same question, so a job must leave such a block alone entirely, not
        /// just treat it as dropping nothing. Cheap when nothing has ever thrown, which
        /// is the normal case, because the scans ask it of every block they look at.
        /// </summary>
        public static bool Throws(Block block)
        {
            if (block == null) return false;
            if (throwingCount == 0) return false;
            lock (warned) return throwing.Contains(block.Id);
        }

        public static ItemStack[] Of(Block block, IWorldAccessor world, BlockPos pos)
        {
            if (block == null) return null;
            try
            {
                return block.GetDrops(world, pos, null);
            }
            catch (Exception e)
            {
                string code = block.Code?.ToShortString() ?? "?";
                bool first;
                lock (warned)
                {
                    first = warned.Add(code);
                    if (throwing.Add(block.Id)) throwingCount = throwing.Count;
                }
                if (first)
                {
                    world?.Logger?.Warning(
                        "[F&F] {0} threw when asked for its drops without a player ({1}). Villagers will treat it as dropping nothing.",
                        code, e.Message);
                }
                return null;
            }
        }
    }
}

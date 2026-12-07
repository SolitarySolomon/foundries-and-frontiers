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
                lock (warned) first = warned.Add(code);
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

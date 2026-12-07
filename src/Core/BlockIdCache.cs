using System;
using Vintagestory.API.Common;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Remembers a yes or no per block id, for a question that depends only on the block
    /// and never on where it stands: "is this code one of the digger's", "is this loose
    /// stone".
    ///
    /// The scans that ask those questions look at thousands of blocks a pass and nearly
    /// all of them are the same few dozen kinds, so working the answer out once per kind
    /// rather than once per block turns a handful of string tests into an array read.
    ///
    /// Held per task instance, never statically: block ids belong to one world, and a
    /// task dies with its villager, so a table can never carry one world's ids into the
    /// next. It grows to the highest id it has been asked about, one byte each.
    /// </summary>
    public sealed class BlockIdCache
    {
        private const byte Unknown = 0, No = 1, Yes = 2;
        private byte[] answers = Array.Empty<byte>();

        /// <summary>True and the answer if this block has been asked about before.</summary>
        public bool TryGet(Block block, out bool answer)
        {
            int id = block.Id;
            if (id >= 0 && id < answers.Length && answers[id] != Unknown)
            {
                answer = answers[id] == Yes;
                return true;
            }
            answer = false;
            return false;
        }

        /// <summary>Records the answer and hands it back, so a caller can return it.</summary>
        public bool Remember(Block block, bool answer)
        {
            int id = block.Id;
            if (id < 0) return answer;
            if (id >= answers.Length)
            {
                Array.Resize(ref answers, Math.Max(id + 1, Math.Max(256, answers.Length * 2)));
            }
            answers[id] = answer ? Yes : No;
            return answer;
        }
    }
}

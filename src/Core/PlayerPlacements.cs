using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Remembers where a player put down anything a forager might take (a loose stone,
    /// boulder, surface ore, stick, wild berry bush, mushroom or reed bed), so a forager
    /// can tell the player's from what worldgen scattered.
    ///
    /// **Why a record, and why it has to be ours.** In 1.22.7 a loose stone a player sets
    /// down is the identical block worldgen scatters: `ItemStone` with shift held calls
    /// `TryPlaceBlock` on `loosestones-{rock}-free`, which has no block entity, so there is
    /// no code, attribute or entity to tell them apart afterwards. The game does not keep
    /// a placement history either, and its `DidPlaceBlock` event only fires for the
    /// block-place packet, which is not the path a held stone takes. What every player
    /// placement does go through is `Block.TryPlaceBlock`, which asks each block
    /// behaviour's `DoPlaceBlock` with the player in hand. Worldgen never does: it calls
    /// `TryPlaceBlockForWorldGen` or sets the block straight in. So a behaviour patched
    /// onto those blocks (`patches/placed-by-player.json`) sees exactly the player's
    /// placements and nothing else.
    ///
    /// **What it cannot know.** Anything placed before this record existed, anything a
    /// player pasted with WorldEdit, and a stone that fell after it was placed (the
    /// blocks are UnstableFalling, so it lands somewhere unrecorded). Those look like
    /// worldgen and stay fair game. The 0.17.0 rule that nothing is taken out of the
    /// village's own buildings still stands beside this.
    /// </summary>
    public class PlayerPlacements : ModSystem
    {
        /// <summary>The behaviour name the patch file uses. Namespaced like every other class.</summary>
        public const string BehaviorName = FoundriesFrontiersMod.ModId + ".PlacedByPlayer";

        private const string SaveKey = FoundriesFrontiersMod.ModId + ":playerplacedloose";

        /// <summary>The running server's record, or null on a client or before load.</summary>
        public static PlayerPlacements Server { get; private set; }

        private ICoreServerAPI sapi;
        private HashSet<long> placed = new HashSet<long>();

        public override void Start(ICoreAPI api)
        {
            // Both sides: the block types carry the behaviour name, and the client builds
            // the block's behaviours from it too.
            api.RegisterBlockBehaviorClass(BehaviorName, typeof(BlockBehaviorPlacedByPlayer));
        }

        public override void StartServerSide(ICoreServerAPI api)
        {
            sapi = api;
            Server = this;
            api.Event.SaveGameLoaded += OnSaveGameLoaded;
            api.Event.GameWorldSave += OnGameWorldSave;
        }

        public override void Dispose()
        {
            if (Server == this) Server = null;
        }

        /// <summary>Whether a player set down the block at this position.</summary>
        public bool IsPlayerPlaced(BlockPos pos)
        {
            if (pos == null || pos.dimension != 0) return false;
            return placed.Count > 0 && placed.Contains(Key(pos.X, pos.Y, pos.Z));
        }

        /// <summary>Notes a player's placement. Server only.</summary>
        internal void Note(BlockPos pos)
        {
            if (pos == null || pos.dimension != 0) return;
            placed.Add(Key(pos.X, pos.Y, pos.Z));
        }

        /// <summary>
        /// 26 bits of x, 26 of z, 12 of y. World coordinates are never negative and a
        /// default world is about two million blocks across, well inside 67 million.
        /// </summary>
        private static long Key(int x, int y, int z)
            => ((long)(x & 0x3FFFFFF)) | ((long)(z & 0x3FFFFFF) << 26) | ((long)(y & 0xFFF) << 52);

        private static void Unkey(long key, BlockPos into)
        {
            into.Set((int)(key & 0x3FFFFFF), (int)((key >> 52) & 0xFFF), (int)((key >> 26) & 0x3FFFFFF));
        }

        private void OnSaveGameLoaded()
        {
            placed = new HashSet<long>();

            // First, not last: the early return below for a world with no record yet
            // must still count as loaded.
            loaded = true;
            try
            {
                byte[] raw = sapi.WorldManager.SaveGame.GetData(SaveKey);
                if (raw == null || raw.Length == 0) return;

                // Plain little-endian longs, eight bytes each. Written by hand rather than
                // through the serializer, so there is no format question to settle in game.
                if (raw.Length % 8 != 0) throw new FormatException(raw.Length + " bytes is not a whole number of positions");
                for (int i = 0; i < raw.Length; i += 8) placed.Add(BitConverter.ToInt64(raw, i));
            }
            catch (Exception e)
            {
                // An unreadable record means the forager may take a stone a player put
                // down, which is the pre-0.18 behaviour, not a broken world. Say so and
                // carry on with an empty one, which the next save writes over it.
                sapi.Logger.Warning("[F&F] Could not read the record of player-placed blocks; starting it empty, and the next save replaces the unreadable one: {0}", e.Message);
                placed = new HashSet<long>();
            }
        }

        /// <summary>Set once the saved record has been read. A save before then writes nothing.</summary>
        private bool loaded;

        private void OnGameWorldSave()
        {
            // Before the load has run, the empty set in memory is not the record, and
            // writing it would erase the real one.
            if (!loaded) return;

            // Never throw into the save event: other mods' handlers run there too. If
            // writing fails, what was last stored stays, the safe side.
            try
            {
                // Drop what is no longer there, but only where the chunk is loaded and
                // can actually be read. An unloaded chunk reads as air, and pruning on
                // that would forget every stone a player set down outside the loaded area.
                IBlockAccessor ba = sapi.World.BlockAccessor;
                var pos = new BlockPos(0, 0, 0, 0);
                var gone = new List<long>();
                foreach (long key in placed)
                {
                    Unkey(key, pos);
                    if (ba.GetChunkAtBlockPos(pos) == null) continue;
                    // Air means it was picked up or broken. Anything else standing there
                    // is kept: a stale entry under some other block only ever makes the
                    // forager leave that spot alone.
                    if ((ba.GetBlock(pos)?.Id ?? 0) == 0) gone.Add(key);
                }
                foreach (long key in gone) placed.Remove(key);

                if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("big-endian host");
                byte[] raw = new byte[placed.Count * 8];
                int at = 0;
                foreach (long key in placed)
                {
                    BitConverter.TryWriteBytes(new Span<byte>(raw, at, 8), key);
                    at += 8;
                }
                sapi.WorldManager.SaveGame.StoreData(SaveKey, raw);
            }
            catch (Exception e)
            {
                sapi.Logger.Warning("[F&F] Could not save the record of player-placed loose blocks: {0}", e.Message);
            }
        }
    }

    /// <summary>
    /// Patched onto the loose blocks and the fruiting bush. Changes nothing about
    /// placement: it lets every other behaviour and the block decide, and only notes
    /// where a player put one.
    /// </summary>
    public class BlockBehaviorPlacedByPlayer : BlockBehavior
    {
        public BlockBehaviorPlacedByPlayer(Block block) : base(block) { }

        public override bool DoPlaceBlock(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel,
            ItemStack byItemStack, ref EnumHandling handling)
        {
            // PassThrough is left alone, so the block is placed exactly as it would be
            // without this behaviour. This runs before the block is set, so a placement
            // another behaviour then refuses leaves a stale entry, and so does a stone a
            // player places and picks straight back up. Until the next save prunes it, a
            // stale entry can only make the forager leave alone something that lands on
            // that exact spot, which errs the right way.
            if (byPlayer != null && world.Side == EnumAppSide.Server && blockSel?.Position != null)
            {
                PlayerPlacements.Server?.Note(blockSel.Position);
            }
            return true;
        }
    }
}

using System;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Finding the ground in a column, in the one place, because every job needs it and
    /// every job used to do it differently.
    ///
    /// The engine's worldgen height map is not an answer. It is a starting guess. It is
    /// written once at world generation and, in the engine's own words, "not updated
    /// after placing/removing blocks", so the moment a digger cuts a terrace or a builder
    /// raises a wall, every job reading that map is looking at ground that is no longer
    /// there. It also comes back as zero for a chunk the server has not loaded, which is
    /// not bedrock but reads exactly like it.
    ///
    /// **The answer is the ground block's own Y, not the space above it.** The two engine
    /// accessors differ by precisely that one: `GetTerrainMapheightAt` hands back the map
    /// raw and `GetTerrainGenSurfacePosY` returns the same number plus one. Both
    /// decompiled. Getting it backwards shifts every plot and every building up a block
    /// and nothing anywhere reports it.
    /// </summary>
    public static class Ground
    {
        /// <summary>
        /// Whether a block is the ground rather than what is lying on top of it.
        ///
        /// Tall grass, flowers, snow layers, crops and saplings are cover. A villager
        /// works from the soil, not from the dandelion standing on it.
        /// </summary>
        public static bool IsStandable(Block b)
        {
            if (b == null || b.Id == 0) return false;
            if (b.IsLiquid()) return false;

            // Anything a player could place a block straight through is cover, and the
            // engine already keeps that judgement on the block itself.
            if (b.Replaceable >= 6000) return false;

            // Snow is not excluded here. Snow layers are cover by the test above (6100);
            // the only Snow block that reaches this line is a full snowblock, which
            // worldgen lays as the polar surface (blocklayers.json, below -16) and which
            // weather never makes (it stops at snowlayer-3). Excluding it sent every
            // ground search one block down into the ice or rock under it, and put walk
            // targets inside it. IsTerrain still refuses Snow, so a climb from the soil
            // does not follow a player's snow wall.
            return b.BlockMaterial != EnumBlockMaterial.Plant
                && b.BlockMaterial != EnumBlockMaterial.Leaves;
        }

        /// <summary>
        /// Whether a block is terrain: the ground itself, not something standing on it
        /// and not something anybody built.
        ///
        /// This is the stricter of the two tests and it exists because of a real bug. A
        /// tree trunk is Wood, it is not liquid, it is not replaceable and it is not a
        /// plant, so it passes IsStandable, so a search that climbed while the block
        /// above was "standable" walked straight up the trunk and called the top of a
        /// birch the ground. Every tree in the woodlot then sat below the search window
        /// and the lumberjack reported an empty plot. The same climb walked up village
        /// walls, fence posts and haybales.
        ///
        /// Terrain is what worldgen and a digger both lay down, which is exactly the set
        /// a climb from the worldgen height map should be allowed to follow.
        /// </summary>
        public static bool IsTerrain(Block b)
        {
            if (!IsStandable(b)) return false;

            switch (b.BlockMaterial)
            {
                case EnumBlockMaterial.Soil:   // includes farmland
                case EnumBlockMaterial.Gravel:
                case EnumBlockMaterial.Sand:
                case EnumBlockMaterial.Stone:
                case EnumBlockMaterial.Ore:
                case EnumBlockMaterial.Mantle:
                case EnumBlockMaterial.Ice:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// The surface of one column, walked from a hint, bounded.
        ///
        /// Bounded matters. This runs once per column inside a scan that covers hundreds
        /// of columns on a server tick, so it cannot be a walk from the sky to bedrock.
        /// From a hint that is roughly right it settles in one or two reads: standing on
        /// ground it climbs while the ground continues, standing in air it drops until it
        /// finds some.
        ///
        /// Returns -1 when there is no ground within <paramref name="slack"/> of the hint,
        /// which is the honest answer for an unloaded chunk and means "do not guess",
        /// not "the ground is at zero".
        /// </summary>
        public static int InColumn(IBlockAccessor ba, BlockPos probe, int x, int z, int hint, int slack)
        {
            if (ba == null || probe == null) return -1;
            if (slack < 1) slack = 1;

            int ceiling = ba.MapSizeY - 2;
            if (ceiling < 1) return -1;

            int start = GameMath.Clamp(hint, 1, ceiling);

            probe.Set(x, start, z);
            bool onGround = IsStandable(ba.GetBlock(probe));

            if (onGround)
            {
                // Climb while the *terrain* keeps going, not while anything solid does.
                // The worldgen map does not know about vegetation or about anything a
                // village has built, so the hint under a tree lands on the soil and a
                // climb that accepted any solid block would follow the trunk to the
                // canopy: the lumberjack's window then sat above every tree in the
                // woodlot and the plot read as empty. Soil piled on soil is followed,
                // trunks, walls, fences and crates stop the climb dead.
                //
                // The drop below deliberately keeps the looser test. Coming down, the
                // first thing that holds weight is the answer, whatever it is made of.
                int y = start;
                while (y < ceiling && y - start < slack)
                {
                    probe.Set(x, y + 1, z);
                    if (!IsTerrain(ba.GetBlock(probe))) break;
                    y++;
                }
                return y;
            }

            // In air, or in a crop, or over a hole a digger cut. Drop until something
            // holds weight.
            for (int y = start - 1; y >= 1 && start - y <= slack; y--)
            {
                probe.Set(x, y, z);
                if (IsStandable(ba.GetBlock(probe))) return y;
            }

            return -1;
        }

        /// <summary>
        /// The ground block in this column, read from the world, or -1 when the world
        /// cannot be seen there.
        ///
        /// <see cref="InColumn"/> with the hint and the loaded test done for the caller,
        /// because both have been got wrong separately. The worldgen height map lives on
        /// the map chunk and the blocks live in the block chunks, which are two separate
        /// lookups, so a nonzero hint is not proof that the blocks are there to read. In
        /// an unloaded chunk every read answers air, and a
        /// search that then fell back to the hint reported a lakebed as dry, flat ground
        /// and sited a house in the middle of a pond. So: no map chunk is -1, no block
        /// chunk at the hint is -1, and an answer whose own chunk or the one above it is
        /// missing is -1, since every caller goes on to read the block standing on it.
        ///
        /// Decompiled, 1.22.7: <c>GetTerrainMapheightAt</c> returns 0 when the map chunk
        /// is null and the raw <c>WorldGenTerrainHeightMap</c> entry otherwise;
        /// <c>GetChunkAtBlockPos</c> is a plain lookup that never loads anything.
        /// </summary>
        public static int SurfaceAt(IBlockAccessor ba, BlockPos probe, int x, int z, int slack)
        {
            if (ba == null || probe == null) return -1;

            int ceiling = ba.MapSizeY - 2;
            if (ceiling < 1) return -1;

            probe.Set(x, 0, z);
            int hint = ba.GetTerrainMapheightAt(probe);
            if (hint <= 0) return -1;

            int start = GameMath.Clamp(hint, 1, ceiling);
            if (ba.GetChunkAtBlockPos(x, start, z) == null) return -1;

            int y = InColumn(ba, probe, x, z, start, slack);
            if (y < 1) return -1;

            // Seashells and bony remains declare no block material, so the engine's
            // default of Stone makes them terrain and the climb steps up onto them. They
            // are litter lying on the ground, not the ground. Step back down off them.
            while (y > 1)
            {
                probe.Set(x, y, z);
                string first = ba.GetBlock(probe)?.Code?.FirstCodePart();
                if (first != "seashell" && first != "bonyremains") break;

                probe.Set(x, y - 1, z);
                if (!IsStandable(ba.GetBlock(probe))) break;
                y--;
            }

            if (ba.GetChunkAtBlockPos(x, y, z) == null) return -1;
            if (ba.GetChunkAtBlockPos(x, Math.Min(y + 1, ceiling), z) == null) return -1;

            return y;
        }

        /// <summary>
        /// How far above the ground to look for room for a person before giving up.
        /// </summary>
        private const int HeadroomSearch = 12;

        private static bool HoldsLiquid(IBlockAccessor ba, int x, int y, int z)
            => ba.GetBlock(new BlockPos(x, y, z, 0), BlockLayersAccess.Fluid)?.IsLiquid() == true;

        /// <summary>
        /// Somewhere a person could actually stand in this column, or -1.
        ///
        /// Not simply the ground plus one. The ground under a village is still the
        /// original soil, because a building is placed on top of the world rather than
        /// carved into it, so ground plus one inside a house is the floorboard and a
        /// villager sent there walks into it until the stuck check gives up. This climbs
        /// off whatever is sitting on the ground and returns the first place with two
        /// clear blocks, which is the floor of the room rather than the floor itself.
        ///
        /// Walk targets want this. A pathfinder will accept a solid target because the
        /// goal square is traversable by definition, which means a bad answer here does
        /// not fail loudly: it produces a villager standing in a wall.
        /// </summary>
        public static int StandableIn(IBlockAccessor ba, int x, int z, int slack = 24)
        {
            if (ba == null) return -1;

            var probe = new BlockPos(x, 0, z, 0);
            int hint = ba.GetTerrainMapheightAt(probe);
            if (hint <= 0) hint = ba.MapSizeY / 2;

            int ground = InColumn(ba, probe, x, z, hint, slack);
            if (ground < 0) return -1;

            int ceiling = ba.MapSizeY - 2;

            for (int y = ground + 1; y <= ceiling && y - ground <= HeadroomSearch; y++)
            {
                probe.Set(x, y, z);
                if (Occupies(ba.GetBlock(probe))) continue;

                // A person is taller than one block, and half of the ways a walk fails
                // are a head in a ceiling rather than feet in a floor.
                probe.Set(x, y + 1, z);
                if (Occupies(ba.GetBlock(probe))) continue;

                // **Not under water.** Water is not standable, so it passed as headroom,
                // and in a lake the ground search stops at the lakebed: the answer was a
                // spot on the bottom of the pond, and wander, flee and return-home walked
                // villagers (who breathe) into it. Either block holding liquid in its fluid
                // layer means there is no dry place to stand in this column.
                if (HoldsLiquid(ba, x, y, z) || HoldsLiquid(ba, x, y + 1, z)) return -1;

                // **And on a floor, not on a stack of something.** Everything under y is
                // either the ground or a block the climb stepped over, so this is the
                // one block the feet would be on.
                probe.Set(x, y - 1, z);
                if (!IsFloor(ba, probe)) return -1;

                return y;
            }

            return -1;
        }

        /// <summary>
        /// Whether a block fills the space a body would stand in: anything standable,
        /// and anything else with a collision box that cannot simply be walked through.
        ///
        /// Standable alone was the test, and a hay bale is not standable (it is Plant,
        /// replaceable 900, a full cube in the collision layer), so it passed as open air
        /// and a column with a bale on it answered a spot inside the bale. Snow layers,
        /// tall grass and flowers are still open air: they are replaceable at 6000 and
        /// over, which is the engine's own word that a body goes through them, and a crop
        /// has no collision box at all, so a field still answers the square over the
        /// farmland.
        ///
        /// **Leaves are left as they were, as open air.** Branchy leaves carry a full
        /// collision box, so counting them would make the climb step over a canopy and
        /// answer -1 for most trunk columns, and <c>MaterialRemap.SurveyWood</c> finds a
        /// village's wood by reading just below the spot this answers in such a column,
        /// which is the top log. A walk target inside a canopy is an older problem and a
        /// separate one.
        /// </summary>
        private static bool Occupies(Block b)
        {
            if (IsStandable(b)) return true;
            if (b == null || b.Id == 0 || b.IsLiquid()) return false;
            if (b.Replaceable >= 6000) return false;
            if (b.BlockMaterial == EnumBlockMaterial.Leaves) return false;

            // A door is a way through, not something to stand on: villagers open doors
            // now, and climbing one answered the roof for every doorway column.
            if (b.HasBehavior<BlockBehaviorDoor>()) return false;
            return b.CollisionBoxes != null && b.CollisionBoxes.Length > 0;
        }

        /// <summary>
        /// Whether the block under a pair of clear spaces is somewhere to send a person.
        ///
        /// A hay stack, a pumpkin, and the piles and ground storage a player stacks
        /// firewood, planks, ingots and bricks in all hold weight, so a climb stepping
        /// over them arrived on top of them and called it the floor. A villager sent
        /// there either cannot path up at all or stands on a player's woodpile. Plant
        /// blocks are told apart by material: if the climb stepped over one it had a
        /// collision box, which a crop does not. Piles are told apart by their block
        /// entity, because a firewood pile is Wood and a plank floor is Wood too.
        /// </summary>
        private static bool IsFloor(IBlockAccessor ba, BlockPos pos)
        {
            Block b = ba.GetBlock(pos);
            if (b == null || b.Id == 0) return false;

            if (b.BlockMaterial == EnumBlockMaterial.Plant) return false;

            if (b.EntityClass != null)
            {
                BlockEntity be = ba.GetBlockEntity(pos);
                if (be is BlockEntityItemPile || be is BlockEntityGroundStorage) return false;
            }

            return true;
        }
    }
}

using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Water in the fields.
    ///
    /// Not a nicety. Farmland in this game takes its moisture from fresh water within
    /// Chebyshev distance four **on the farmland's own Y level**, and the amount is
    /// `1 - distance / 4`, so water exactly four blocks away contributes precisely
    /// nothing. Below 0.1 moisture a crop stops advancing a stage. A rain-fed field in a
    /// dry season therefore sits there looking healthy and growing nothing, which is
    /// what a village slowly starving next to a full field looks like from the outside.
    ///
    /// The numbers force the layout. A field is thirteen squares across, so one channel
    /// down the middle leaves the corners six away and dry. Four wells at plus and minus
    /// three from the centre put **every** square of the field within three, worst case
    /// 0.25 moisture and most of it better, for four blocks out of a hundred and
    /// sixty-nine.
    ///
    /// This is the abstraction the plot rule allows. Inside a plot a village may shape
    /// its own ground, and it is charged for the water rather than sending somebody to a
    /// lake with a bucket. Outside a plot nothing here touches anything.
    /// </summary>
    public partial class VillageRegistry
    {
        /// <summary>How many failed attempts before a field's dry corner is worth a line.</summary>
        private const int StubbornWellWarnAt = 10;

        /// <summary>Plots whose wells keep coming back out of reach, and how often.</summary>
        private readonly Dictionary<int, int> stubbornWells = new Dictionary<int, int>();


        /// <summary>
        /// Digs a field's wells, once.
        ///
        /// Quietly does nothing for any other kind of plot, for a field that already has
        /// them, and for a world with no water block, which is not a thing that happens
        /// but is not worth crashing over either.
        /// </summary>
        public bool Irrigate(Village village, VillagePlot plot)
        {
            if (village == null || plot == null) return false;
            if (plot.Kind != EnumPlotKind.Field) return false;
            if (!FFConfig.Current.Work.IrrigateFields) return false;

            // A field sited in a village that has already earned the better water gets
            // it now, while the ground is bare and nothing is standing on it. Fields
            // that were already there get theirs from the farmer working them, because
            // the daily pass stops calling this once the wells are in.
            bool upgraded = UpgradeDue(village, plot) && UpgradeIrrigation(village, plot);

            if (plot.Irrigated) return upgraded;

            Block water = sapi.World.GetBlock(new AssetLocation("game", "water-still-7"));
            if (water == null)
            {
                plot.Irrigated = true;
                sapi.Logger.Warning("[F&F] No water block in this world, so fields cannot be irrigated.");
                return false;
            }

            IBlockAccessor ba = sapi.World.BlockAccessor;

            int cx = (plot.MinX + plot.MaxX) / 2;
            int cz = (plot.MinZ + plot.MaxZ) / 2;

            // Clamped to the plot rather than trusted. A spacing bigger than the field
            // puts every well outside it, every one is skipped, and without this the
            // field would be flagged watered and left dry with nothing in the log.
            int half = Math.Min((plot.MaxX - plot.MinX) / 2, (plot.MaxZ - plot.MinZ) / 2);
            int off = GameMath.Clamp(FFConfig.Current.Work.FieldWellSpacing, 1, Math.Max(1, half));

            int dug = 0;
            int unreachable = 0;

            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    int x = cx + sx * off;
                    int z = cz + sz * off;

                    switch (DigWell(ba, water, x, z))
                    {
                        case EnumWellResult.Dug: dug++; break;
                        case EnumWellResult.Unreachable: unreachable++; break;
                    }
                }
            }

            // **Only flag it when every column has been seen.**
            //
            // This used to set the flag whatever happened, which quietly killed the retry
            // path in the same commit that wrote it: the day clock runs over every
            // village including unloaded ones, an unloaded column answers "no ground",
            // all four wells refuse, and the field is marked watered and left dry forever.
            //
            // "Any dug at all is good enough" is not good enough either. A field
            // straddling a chunk edge during a day roll gets two wells and two unseen
            // columns, and those two quadrants sit six blocks from the nearest water,
            // which the moisture formula scores as exactly zero. Latching that in is a
            // permanently half-dead field. A column nobody could see is a reason to come
            // back, whatever happened to the other three.
            if (unreachable > 0)
            {
                // Say so eventually. A field quietly retrying every day forever, because
                // one of its columns sits in a chunk nobody loads or under a crop nobody
                // reaps, is invisible otherwise, and "why is this field dry" is exactly
                // the question the log should be able to answer.
                stubbornWells.TryGetValue(plot.Id, out int tries);
                stubbornWells[plot.Id] = tries + 1;

                if (tries + 1 == StubbornWellWarnAt)
                {
                    sapi.Logger.Warning(
                        "[F&F] Plot #{0} in {1} has had {2} column(s) out of reach for {3} tries. "
                        + "That corner of the field will stay dry until they can be read.",
                        plot.Id, village.Name, unreachable, StubbornWellWarnAt);
                }

                return dug > 0 || upgraded;
            }

            stubbornWells.Remove(plot.Id);

            plot.Irrigated = true;

            sapi.Logger.Notification(
                "[F&F] {0} watered plot #{1}: {2} well(s) dug{3}.",
                village.Name, plot.Id, dug,
                unreachable > 0 ? ", " + unreachable + " column(s) out of reach" : "");

            return dug > 0 || upgraded;
        }

        // --- the higher-tier upgrade -------------------------------------------------

        private enum EnumIrrigationUpgrade { None, Channels, Grid }

        private bool warnedUpgradeMode;

        private EnumIrrigationUpgrade UpgradeMode()
        {
            string mode = FFConfig.Current.Work.FieldIrrigationUpgrade?.Trim().ToLowerInvariant();
            switch (mode)
            {
                case "channels": return EnumIrrigationUpgrade.Channels;
                case "grid": return EnumIrrigationUpgrade.Grid;
                case "none":
                case "":
                case null:
                    return EnumIrrigationUpgrade.None;
            }

            // A typo here would otherwise switch the feature off without a word.
            if (!warnedUpgradeMode)
            {
                warnedUpgradeMode = true;
                sapi.Logger.Warning(
                    "[F&F] FieldIrrigationUpgrade is \"{0}\", which is not channels, grid or none. "
                    + "Fields will not be upgraded.", FFConfig.Current.Work.FieldIrrigationUpgrade);
            }
            return EnumIrrigationUpgrade.None;
        }

        /// <summary>
        /// Whether this field is owed its higher-tier water and does not have it yet.
        ///
        /// **Keyed off the village's tier, not the plot's.** The design said the plot's
        /// own Tier, but nothing ever raises that for a field: it is written as zero
        /// when the plot is sited and never touched again, so a gate on it would never
        /// open. The village tier is what the soil grade already follows.
        /// </summary>
        public bool UpgradeDue(Village village, VillagePlot plot)
        {
            if (village == null || plot == null) return false;
            if (plot.Kind != EnumPlotKind.Field || !plot.IsWorkable || plot.IrrigationUpgraded) return false;
            if (!FFConfig.Current.Work.IrrigateFields) return false;
            if (village.Tier < FFConfig.Current.Work.FieldIrrigationUpgradeFromTier) return false;
            return UpgradeMode() != EnumIrrigationUpgrade.None;
        }

        /// <summary>
        /// Whether a column is one the upgrade will turn to water. The farmer asks this
        /// so it stops sowing those squares once the upgrade is due, or the field would
        /// never have them bare long enough to dig.
        /// </summary>
        public bool IsUpgradeTile(VillagePlot plot, int x, int z)
        {
            if (plot == null) return false;
            foreach (var (tx, tz) in UpgradeTiles(plot))
            {
                if (tx == x && tz == z) return true;
            }
            return false;
        }

        /// <summary>
        /// The columns the upgrade fills, worked out from the plot rather than stored.
        ///
        /// Channels run along the longer side so they are full length, at plus and minus
        /// the spacing across the shorter one. The grid is three by three at plus, zero
        /// and minus its spacing. Both spacings are clamped to the field so a config
        /// value bigger than the field cannot put the water outside it.
        /// </summary>
        private IEnumerable<(int X, int Z)> UpgradeTiles(VillagePlot plot)
        {
            int cx = (plot.MinX + plot.MaxX) / 2;
            int cz = (plot.MinZ + plot.MaxZ) / 2;
            int spanX = plot.MaxX - plot.MinX;
            int spanZ = plot.MaxZ - plot.MinZ;

            switch (UpgradeMode())
            {
                case EnumIrrigationUpgrade.Channels:
                {
                    bool alongZ = spanZ >= spanX;
                    int across = (alongZ ? spanX : spanZ) / 2;
                    int off = GameMath.Clamp(FFConfig.Current.Work.FieldChannelSpacing, 1, Math.Max(1, across));

                    for (int side = -1; side <= 1; side += 2)
                    {
                        if (alongZ)
                        {
                            for (int z = plot.MinZ; z <= plot.MaxZ; z++) yield return (cx + side * off, z);
                        }
                        else
                        {
                            for (int x = plot.MinX; x <= plot.MaxX; x++) yield return (x, cz + side * off);
                        }
                    }
                    break;
                }

                case EnumIrrigationUpgrade.Grid:
                {
                    int half = Math.Min(spanX, spanZ) / 2;
                    int off = GameMath.Clamp(FFConfig.Current.Work.FieldGridSpacing, 1, Math.Max(1, half));

                    for (int sx = -1; sx <= 1; sx++)
                    {
                        for (int sz = -1; sz <= 1; sz++)
                        {
                            yield return (cx + sx * off, cz + sz * off);
                        }
                    }
                    break;
                }
            }
        }

        /// <summary>
        /// Puts in the field's higher-tier water, as far as it can right now.
        ///
        /// The same rules as the wells, because it is the same dig: every column goes
        /// through DigWell, so nothing replaces a chest, nothing drowns a standing crop,
        /// and nothing goes in where it would spill. The flag is set only when every
        /// column has been seen. A column under a crop, or in a chunk nobody has loaded,
        /// is a reason to come back, not a reason to call the field finished.
        /// </summary>
        public bool UpgradeIrrigation(Village village, VillagePlot plot)
        {
            if (!UpgradeDue(village, plot)) return false;

            Block water = sapi.World.GetBlock(new AssetLocation("game", "water-still-7"));
            if (water == null) return false;

            IBlockAccessor ba = sapi.World.BlockAccessor;

            int dug = 0;
            int unreachable = 0;
            int refused = 0;

            foreach (var (x, z) in UpgradeTiles(plot))
            {
                switch (DigWell(ba, water, x, z))
                {
                    case EnumWellResult.Dug: dug++; break;
                    case EnumWellResult.Unreachable: unreachable++; break;
                    default: refused++; break;
                }
            }

            if (unreachable > 0) return dug > 0;

            plot.IrrigationUpgraded = true;

            sapi.Logger.Notification(
                "[F&F] {0} upgraded the water in plot #{1} to {2}: {3} tile(s) dug, {4} left as they were.",
                village.Name, plot.Id, UpgradeMode().ToString().ToLowerInvariant(), dug, refused);

            return dug > 0;
        }

        /// <summary>
        /// One well: water at the column's own ground level, with the ground left under
        /// it so it does not drain away.
        ///
        /// **The water sits at the same Y as the ground, not above it.** The moisture
        /// search has no vertical range at all: it looks in a flat nine by nine square on
        /// the farmland's own level, so a pond one block higher than the field is
        /// invisible to every tile in it.
        ///
        /// Which means a field on a slope is only partly watered, because its tiles are
        /// not all on one level. Fields are sited on flat ground and tolerate five blocks
        /// of deviation, so most of them are fine and a lumpy one gets a dry corner. The
        /// real answer to that is terracing the plot before farming it, which is a
        /// different job and is not built yet.
        /// </summary>
        private enum EnumWellResult
        {
            /// <summary>Water went in.</summary>
            Dug,

            /// <summary>Nothing needed doing, or nothing may be done here. Settled.</summary>
            Refused,

            /// <summary>Could not see the ground. Ask again when somebody can.</summary>
            Unreachable
        }

        private EnumWellResult DigWell(IBlockAccessor ba, Block water, int x, int z)
        {
            var probe = new BlockPos(x, 0, z, 0);

            int hint = ba.GetTerrainMapheightAt(probe);
            int ground = Ground.InColumn(ba, probe, x, z, hint, 12);
            if (ground <= 1) return EnumWellResult.Unreachable;

            var at = new BlockPos(x, ground, z, 0);
            if (!ba.IsValidPos(at)) return EnumWellResult.Refused;

            // Already wet. Somebody dug here, or the field was sited on a spring.
            Block had = ba.GetBlock(at, 2);
            if (had != null && had.LiquidCode == "water") return EnumWellResult.Refused;

            // Anything with a block entity is holding state somebody cares about: a
            // chest, a crock, a player's sign. Replacing one with water destroys it and
            // does not even drop what was inside, so this refuses them the same way the
            // building code does.
            //
            // **Except farmland, which is a block entity.** That exception is the whole
            // point: the retry path exists for fields that predate the wells, and those
            // are fields that have already been tilled, so without it every single one of
            // them refused all four wells, got flagged watered, and stayed dry forever.
            // A tilled square is ground this village made and is free to unmake.
            if (ba.GetBlockEntity(at) != null && ba.GetBlock(at) is not BlockFarmland)
            {
                return EnumWellResult.Refused;
            }

            // **Not under a standing crop.**
            //
            // Replacing farmland calls OnBlockRemoved rather than OnBlockBroken, and a
            // crop block does not react to its farmland going away, so the crop is left
            // floating over the water with its block entity gone, frozen at whatever
            // stage it had reached, and nothing will ever target it again: it is not
            // ripe, not dead, not farmland and not soil. Unreachable rather than Refused,
            // so the field does not latch as watered with a well missing and the column
            // is tried again once the farmer has reaped what is on it.
            Block standing = ba.GetBlock(at.UpCopy());
            if (standing is BlockCrop || (standing?.Code != null && standing.FirstCodePart() == "deadcrop"))
            {
                return EnumWellResult.Unreachable;
            }

            // Something has to hold it up. A well dug over a cave is a hole that drains.
            var below = new BlockPos(x, ground - 1, z, 0);
            Block under = ba.GetBlock(below, BlockLayersAccess.Solid);
            if (!Ground.IsStandable(under)) return EnumWellResult.Refused;
            if (under.GetLiquidBarrierHeightOnSide(BlockFacing.UP, below) < 1f) return EnumWellResult.Refused;

            // **And something has to hold it in at the sides.**
            //
            // Water still-7 is a source block, and the engine spreads a source sideways
            // into any neighbour whose solid layer does not give a full liquid barrier on
            // the facing side (CanSpreadIntoBlock in BlockBehaviorFiniteSpreadingLiquid).
            // On flat ground every neighbour is farmland or soil, both full barriers, so
            // nothing moves. On a slope the downhill neighbour's column is a block lower,
            // so at the water's level it is air, and the well pours out across the field
            // and, at the edge of a plot, onto ground that is not the village's to wet.
            // A neighbour that is already this field's own water is fine: water does not
            // spread into a source of the same level.
            foreach (BlockFacing face in BlockFacing.HORIZONTALS)
            {
                BlockPos side = at.AddCopy(face);

                // Cannot see it, so cannot promise it holds. Come back.
                if (ba.GetChunkAtBlockPos(side) == null) return EnumWellResult.Unreachable;

                Block sideFluid = ba.GetBlock(side, BlockLayersAccess.Fluid);
                if (sideFluid != null && sideFluid.LiquidCode == "water") continue;

                Block sideSolid = ba.GetBlock(side, BlockLayersAccess.Solid);
                if (sideSolid == null || sideSolid.GetLiquidBarrierHeightOnSide(face.Opposite, side) < 1f)
                {
                    return EnumWellResult.Refused;
                }
            }

            // Solid layer emptied, fluid layer filled. Writing water into the solid layer
            // instead leaves the block that was there and the water fighting over one
            // slot, which is how a well ends up as a wet-looking rock.
            ba.SetBlock(0, at, 1);
            ba.SetBlock(water.BlockId, at, 2);
            ba.TriggerNeighbourBlockUpdate(at);

            return EnumWellResult.Dug;
        }
    }
}

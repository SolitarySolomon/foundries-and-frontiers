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

        /// <summary>
        /// Plots whose wells keep coming back out of reach, and how often. Keyed by village
        /// and plot together: plot ids restart at 1 in every village, so keying by plot id
        /// alone made two villages share one counter and the warning name the wrong one.
        /// </summary>
        private readonly Dictionary<(long, int), int> stubbornWells = new Dictionary<(long, int), int>();

        /// <summary>Drops the retry count for one plot, or for every plot of a village.</summary>
        private void ForgetStubbornWells(long villageId, int? plotId = null)
        {
            if (plotId.HasValue) { stubbornWells.Remove((villageId, plotId.Value)); return; }
            var gone = new List<(long, int)>();
            foreach (var key in stubbornWells.Keys) if (key.Item1 == villageId) gone.Add(key);
            foreach (var key in gone) stubbornWells.Remove(key);
        }

        /// <summary>
        /// Founding well columns DigWell refused on the field's last pass: a chest in the
        /// way, nothing under it, a side that would spill. Kept so the farmer stops holding
        /// those squares bare for a well that is not coming. Rebuilt on every pass, so a
        /// column that becomes diggable is dug and one that stops being diggable is let go.
        /// </summary>
        private readonly Dictionary<(long Village, int Plot), HashSet<(int X, int Z)>> refusedWellTiles =
            new Dictionary<(long, int), HashSet<(int, int)>>();

        /// <summary>
        /// Drops everything the water code remembers about one plot, or about every plot
        /// of a village: for a plot or a village that is gone. The upgrade's records were
        /// never dropped at all and simply accumulated.
        /// </summary>
        private void ForgetWellRecords(long villageId, int? plotId = null)
        {
            ForgetStubbornWells(villageId, plotId);
            ForgetByPlot(refusedWellTiles, villageId, plotId);
            ForgetByPlot(refusedUpgradeTiles, villageId, plotId);
            ForgetByPlot(stubbornUpgrades, villageId, plotId);
        }

        private static void ForgetByPlot<T>(Dictionary<(long Village, int Plot), T> table, long villageId, int? plotId)
        {
            if (plotId.HasValue) { table.Remove((villageId, plotId.Value)); return; }
            var gone = new List<(long, int)>();
            foreach (var key in table.Keys) if (key.Village == villageId) gone.Add(key);
            foreach (var key in gone) table.Remove(key);
        }


        /// <summary>
        /// Digs a field's wells, once.
        ///
        /// Quietly does nothing for any other kind of plot, for a field that already has
        /// them, and for a world with no water block, which is not a thing that happens
        /// but is not worth crashing over either.
        /// </summary>
        public bool Irrigate(Village village, VillagePlot plot, bool countTry = true)
        {
            if (village == null || plot == null) return false;
            if (plot.Kind != EnumPlotKind.Field) return false;
            if (!FFConfig.Current.Work.IrrigateFields) return false;

            // Every well and channel is inside the plot, so a plot no claim reaches into
            // is ground no well can dig into a claim. One claimed since it was sited is
            // let go by the day check; until then nothing is dug in it.
            if (!PlotUnclaimed(village, plot)) return false;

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

            int dug = 0;
            int unreachable = 0;
            int refused = 0;

            // Merged into what earlier passes found, not replaced: a pass that cannot see
            // a column (the day clock runs over unloaded villages too) says nothing about
            // it, and dropping its refusal then held it bare again until somebody looked.
            var wellKey = (village.Id, plot.Id);
            refusedWellTiles.TryGetValue(wellKey, out HashSet<(int, int)> refusedTiles);

            foreach (var (x, z) in WellTiles(plot))
            {
                switch (DigWell(ba, water, x, z))
                {
                    case EnumWellResult.Dug: dug++; refusedTiles?.Remove((x, z)); break;
                    case EnumWellResult.AlreadyWet: refusedTiles?.Remove((x, z)); break;
                    case EnumWellResult.Unreachable: unreachable++; break;
                    case EnumWellResult.Occupied: unreachable++; refusedTiles?.Remove((x, z)); break;
                    case EnumWellResult.Refused:
                        refused++;
                        (refusedTiles ??= new HashSet<(int, int)>()).Add((x, z));
                        break;
                }
            }

            // **A refused column is let go now, not when the whole field latches.** The
            // farmer holds every founding well column bare until the field is flagged
            // watered, and the flag waits for every column to be seen, so one column out
            // of reach kept a refused one reaped and unsown for as long as that took,
            // possibly for good. DigWell refuses before it touches anything, so the
            // ground is as it was and the farmer simply goes back to sowing it.
            if (refusedTiles != null && refusedTiles.Count > 0) refusedWellTiles[wellKey] = refusedTiles;
            else refusedWellTiles.Remove(wellKey);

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
                // Counted once a day. The farmer also retries after every reap and on
                // every start, and counting those fired the warning within minutes.
                if (!countTry) return dug > 0 || upgraded;

                stubbornWells.TryGetValue((village.Id, plot.Id), out int tries);
                stubbornWells[(village.Id, plot.Id)] = tries + 1;

                if (tries + 1 == StubbornWellWarnAt)
                {
                    sapi.Logger.Warning(
                        "[F&F] Plot #{0} in {1} has had {2} column(s) out of reach for {3} tries. "
                        + "That corner of the field will stay dry until they can be read.",
                        plot.Id, village.Name, unreachable, StubbornWellWarnAt);
                }

                return dug > 0 || upgraded;
            }

            ForgetStubbornWells(village.Id, plot.Id);
            refusedWellTiles.Remove((village.Id, plot.Id));

            plot.Irrigated = true;

            // What happened, not what was meant to. A well refused because it would spill
            // is a dry corner, and the log is where somebody asking why will look.
            sapi.Logger.Notification(
                "[F&F] {0} watered plot #{1}: {2} well(s) dug{3}.",
                village.Name, plot.Id, dug,
                refused > 0 ? ", " + refused + " refused (nothing to hold the water in, or something in the way)" : "");

            return dug > 0 || upgraded;
        }

        // --- the higher-tier upgrade -------------------------------------------------

        private enum EnumIrrigationUpgrade { None, Channels, Grid }

        private bool warnedUpgradeMode;

        /// <summary>
        /// Columns of a field's upgrade that DigWell has refused for good: a slope edge,
        /// a chest, nothing under it. Kept so the farmer stops holding those squares bare
        /// for water that is never coming. Session only; the first pass after a restart
        /// finds them again.
        /// </summary>
        private readonly Dictionary<(long Village, int Plot), HashSet<(int X, int Z)>> refusedUpgradeTiles =
            new Dictionary<(long, int), HashSet<(int, int)>>();

        /// <summary>Upgrade passes that have ended with a column out of reach, per field.</summary>
        private readonly Dictionary<(long Village, int Plot), int> stubbornUpgrades =
            new Dictionary<(long, int), int>();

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
        /// Whether a square is waiting to be turned to water. The farmer asks this so it
        /// stops sowing those squares once the upgrade is due, or the field would never
        /// have them bare long enough to dig. A column the dig has already refused for
        /// good is not waiting for anything, so it is not held.
        /// </summary>
        public bool IsReservedForWater(Village village, VillagePlot plot, int x, int z)
        {
            if (village == null || plot == null) return false;

            // **The founding wells too, until they are in.** A well column under a
            // standing crop answers Unreachable, and nothing stopped the farmer re-sowing
            // it a moment after reaping, so a field that missed a well (one sown before
            // wells existed, or one whose column could not be read when it was sited)
            // only got it if the once-a-day pass happened to land in that gap. It almost
            // never did, and the quadrant stayed dry for good.
            if (plot.Kind == EnumPlotKind.Field && !plot.Irrigated && plot.IsWorkable
                && FFConfig.Current.Work.IrrigateFields)
            {
                refusedWellTiles.TryGetValue((village.Id, plot.Id), out var refusedWells);
                foreach (var (wx, wz) in WellTiles(plot))
                {
                    if (wx != x || wz != z) continue;
                    if (refusedWells != null && refusedWells.Contains((x, z))) break;
                    return true;
                }
            }

            if (!UpgradeDue(village, plot)) return false;
            if (!PlotUnclaimed(village, plot)) return false;

            if (refusedUpgradeTiles.TryGetValue((village.Id, plot.Id), out var refused)
                && refused.Contains((x, z)))
            {
                return false;
            }

            foreach (var (tx, tz) in UpgradeTiles(plot))
            {
                if (tx == x && tz == z) return true;
            }
            return false;
        }

        /// <summary>
        /// The four founding well columns, at plus and minus the well spacing from the
        /// field's centre. Clamped to the plot rather than trusted: a spacing bigger than
        /// the field puts every well outside it, every one is skipped, and the field would
        /// be flagged watered and left dry with nothing in the log.
        /// </summary>
        private static IEnumerable<(int X, int Z)> WellTiles(VillagePlot plot)
        {
            int cx = (plot.MinX + plot.MaxX) / 2;
            int cz = (plot.MinZ + plot.MaxZ) / 2;
            int half = Math.Min((plot.MaxX - plot.MinX) / 2, (plot.MaxZ - plot.MinZ) / 2);
            int off = GameMath.Clamp(FFConfig.Current.Work.FieldWellSpacing, 1, Math.Max(1, half));

            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    yield return (cx + sx * off, cz + sz * off);
                }
            }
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

            var key = (village.Id, plot.Id);
            if (!refusedUpgradeTiles.TryGetValue(key, out var refusedHere))
            {
                refusedHere = new HashSet<(int, int)>();
                refusedUpgradeTiles[key] = refusedHere;
            }

            foreach (var (x, z) in UpgradeTiles(plot))
            {
                switch (DigWell(ba, water, x, z))
                {
                    case EnumWellResult.Dug: dug++; refusedHere.Remove((x, z)); break;
                    case EnumWellResult.AlreadyWet: refusedHere.Remove((x, z)); break;
                    case EnumWellResult.Occupied: unreachable++; refusedHere.Remove((x, z)); break;
                    case EnumWellResult.Unreachable: unreachable++; break;
                    case EnumWellResult.Refused: refused++; refusedHere.Add((x, z)); break;
                }
            }

            if (unreachable > 0)
            {
                // Expected for a while: crops stand on the channel squares until they are
                // reaped. A field still short after many passes has something else wrong
                // with it, and the log should say so once.
                stubbornUpgrades.TryGetValue(key, out int tries);
                stubbornUpgrades[key] = tries + 1;

                if (tries + 1 == StubbornWellWarnAt * 10)
                {
                    sapi.Logger.Warning(
                        "[F&F] Plot #{0} in {1} still has {2} column(s) of its water upgrade out of reach "
                        + "after {3} tries.", plot.Id, village.Name, unreachable, tries + 1);
                }

                return dug > 0;
            }

            stubbornUpgrades.Remove(key);
            refusedUpgradeTiles.Remove(key);

            plot.IrrigationUpgraded = true;

            sapi.Logger.Notification(
                "[F&F] {0} upgraded the water in plot #{1} to {2}: {3} tile(s) dug, {4} left as they were.",
                village.Name, plot.Id, UpgradeMode().ToString().ToLowerInvariant(), dug, refused);

            return dug > 0;
        }

        /// <summary>
        /// Wild growth with no state of its own: a block whose code is on the wild plant
        /// list in <c>config/compat.json</c>, or leaves that grew rather than were placed.
        /// Never a crop or a dead crop, which the caller asks about separately, and never
        /// anything by material alone: hay and pumpkins are Plant to the engine and a
        /// player's harvest to everybody else.
        /// </summary>
        private static bool IsWildCover(Block b)
        {
            if (b?.Code == null || b.EntityClass != null || b is BlockCrop) return false;

            string first = b.FirstCodePart();
            if (CompatLists.WildPlants != null && CompatLists.WildPlants.Contains(first)) return true;

            if (b.BlockMaterial != EnumBlockMaterial.Leaves) return false;
            return !(b.Variant != null && b.Variant.TryGetValue("type", out string type) && type == "placed");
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
            Unreachable,

            /// <summary>Water is already here. Settled, and nothing was refused.</summary>
            AlreadyWet,

            /// <summary>
            /// A crop is standing on it. Not settled, like Unreachable, but the column
            /// was seen and nothing refuses it for good, so a record that it was refused
            /// is out of date. Kept apart from Unreachable for exactly that: a column
            /// refused once for a reason that later went away was sown by the farmer, and
            /// read as merely unseen it stayed in the refused record, was never held bare
            /// again, and the field never latched.
            /// </summary>
            Occupied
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
            if (had != null && had.LiquidCode == "water") return EnumWellResult.AlreadyWet;

            // **And the usual case of already wet: a well this field dug before.**
            //
            // Water is not standable, so InColumn drops straight through a well and
            // answers with the soil under it. Without this every retry of a field with a
            // column still out of reach dug each existing well one block deeper, the
            // upgrade deepened the four original wells it sits on, and after a dozen
            // passes the columns ran out of ground to find and went Unreachable for good,
            // having deleted whatever stone and ore lay under the field on the way.
            Block over = ba.GetBlock(at.UpCopy(), 2);
            if (over != null && over.LiquidCode == "water") return EnumWellResult.AlreadyWet;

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

            // **Nor under anything standing on it.** The ground search stops at the soil,
            // not at a chest, sign or barrel sitting on the soil, so the block-entity
            // test above looked at the soil and the well was dug underneath, leaving the
            // chest standing over water. A crop or a dead crop is asked about below, and
            // anything a body walks through (tall grass, a snow layer) is not in the way.
            //
            // **Nor is a flower or a bush.** Wild plants and grown leaves with no block entity
            // are solid enough to fail the replaceable test (a flower is not a snow
            // layer) but are wild cover on the village's own plot, so they are cleared
            // below rather than refusing the column for good.
            Block onTop = ba.GetBlock(at.UpCopy());
            if (onTop != null && onTop.BlockId != 0
                && onTop is not BlockCrop
                && !(onTop.Code != null && onTop.FirstCodePart() == "deadcrop")
                && (onTop.EntityClass != null
                    || (onTop.Replaceable < 6000 && !IsWildCover(onTop))))
            {
                return EnumWellResult.Refused;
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

            // **Not under a standing crop.**
            //
            // Replacing farmland calls OnBlockRemoved rather than OnBlockBroken, and a
            // crop block does not react to its farmland going away, so the crop is left
            // floating over the water with its block entity gone, frozen at whatever
            // stage it had reached, and nothing will ever target it again: it is not
            // ripe, not dead, not farmland and not soil. Unreachable rather than Refused,
            // so the field does not latch as watered with a well missing and the column
            // is tried again once the farmer has reaped what is on it.
            //
            // **Asked last, after every reason to refuse for good.** A refused column is
            // no longer held bare, so the farmer sows it; asked first, as it was, the
            // crop then turned that refusal into Unreachable on the next pass, the column
            // was held bare again, refused again once reaped, sown again, and the field
            // could never latch. A column that can never hold water says so whatever is
            // growing on it.
            Block standing = ba.GetBlock(at.UpCopy());
            if (standing is BlockCrop || (standing?.Code != null && standing.FirstCodePart() == "deadcrop"))
            {
                return EnumWellResult.Occupied;
            }

            // Wild cover on top goes with the soil under it, or a flower floats over
            // the water. Only cover: everything else was refused or is a crop above.
            var topPos = at.UpCopy();
            Block cover = ba.GetBlock(topPos);
            if (cover != null && cover.BlockId != 0 && IsWildCover(cover) && ba.GetBlockEntity(topPos) == null)
            {
                ba.SetBlock(0, topPos);

                // The other half of a two-tall plant, or it is left floating.
                var higher = topPos.UpCopy();
                Block upper = ba.GetBlock(higher);
                if (upper != null && upper.BlockId != 0 && IsWildCover(upper)
                    && upper.FirstCodePart() == cover.FirstCodePart() && ba.GetBlockEntity(higher) == null)
                {
                    ba.SetBlock(0, higher);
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

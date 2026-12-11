using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Plots: choosing where they go, who works them, and when they are finished.
    ///
    /// Siting is the interesting part. A village has to pick its own ground, and the
    /// difference between a settlement that looks planned and one that looks scattered
    /// is almost entirely in this file. The rules are deliberately few and readable:
    /// stay inside the claim, stay off the town square, stay off other plots, prefer
    /// flat, and prefer ground that already has what the plot is for. A woodlot wants
    /// trees on it, a quarry wants rock, and a village that sites a clay pit on granite
    /// is a village nobody believes in.
    /// </summary>
    public partial class VillageRegistry
    {
        // --- creating and removing --------------------------------------------------

        /// <summary>
        /// Sites a plot of this kind somewhere sensible in the claim.
        /// Returns null with a reason if there is nowhere to put it, which is a real
        /// answer: a village hemmed in by water genuinely cannot have a field.
        /// </summary>
        /// <param name="claimants">Workers asking for this plot who do not hold one of its
        /// kind yet. One for a worker's claim and for the dev command.</param>
        public VillagePlot SitePlot(Village village, EnumPlotKind kind, out string error, int claimants = 1, bool byCommand = false)
        {
            error = null;
            if (village == null) { error = "No village."; return null; }

            if (Refuses(village, kind, out string refusal)) { error = refusal; return null; }

            // **Need plus a spare, not as many as there is ground for.** See PlotCapFor.
            int have = CountPlots(village, kind);
            int cap = PlotCapFor(village, kind, claimants);
            if (have >= cap)
            {
                error = village.Name + " has " + have + " " + KindName(kind, have) + ", which is "
                      + DescribeNeed(village, kind, cap) + ".";
                return null;
            }

            if (CountPlots(village) >= MaxPlotsFor(village))
            {
                error = "A tier " + village.Tier + " village may hold "
                      + MaxPlotsFor(village) + " plots and already has that many.";
                return null;
            }

            // **Ground already its own comes first.** A field nobody worked for twenty
            // days was marked exhausted and kept, it did not count toward any cap, and
            // the next farmer sited a new one: over a long game a village built field
            // after field and left each one behind. Ground that regrows is still good
            // ground, so the nearest one waiting is taken back into use instead.
            VillagePlot revived = Revive(village, kind);
            if (revived != null) return revived;

            if (kind == EnumPlotKind.Terrace
                && noTerraceUntil.TryGetValue(village.Id, out double retryAt)
                && sapi.World.Calendar.TotalDays < retryAt
                && ShortOf(village, EnumVillageResource.Earth) <= 0)
            {
                error = "Looked for terrace ground lately and found only flat ground with nothing to dig.";
                return null;
            }

            if (kind == EnumPlotKind.ClayPit && !byCommand && NoClayGround(village))
            {
                error = "Looked for clay lately and found none in the claim.";
                return null;
            }

            int half = HalfSizeFor(kind);
            BlockPos site = FindSite(village, kind, half, out int builtOn);

            if (site == null)
            {
                // **No clay is an answer that holds for a while.** Most claims have none
                // (worldgen lays clay rarely, and only where it rains), and without this
                // every potter re-read the whole claim every thirty seconds for ever.
                // Only when the ground said no: a site refused because something is built
                // on it is a crowded claim, not a claim without clay.
                if (kind == EnumPlotKind.ClayPit && builtOn == 0)
                {
                    noClayUntil[village.Id] = sapi.World.Calendar.TotalDays + NoClayRetryDays;
                }

                error = "Found no ground in the claim flat and clear enough for a "
                      + kind.ToString().ToLowerInvariant() + ".";

                // E16: a working plot the ground type does not decide. Clay and terrace
                // ground are what the claim has or has not, and more of the same land
                // round the edge is no answer to that.
                if (kind != EnumPlotKind.ClayPit && kind != EnumPlotKind.Terrace && kind != EnumPlotKind.Quarry
                    && kind != EnumPlotKind.MineHead)
                {
                    NoteNoRoom(village, "a " + kind.ToString().ToLowerInvariant());
                }

                // Said out loud, because "nowhere flat" and "everywhere flat is somebody's
                // yard" call for different things from whoever is reading the log.
                if (builtOn > 0)
                {
                    error += " " + builtOn + " otherwise good site" + (builtOn == 1 ? " was" : "s were")
                           + " refused because something is built on them.";
                    FFLog.VillageVerbose(village, FFLog.Cat.Plot, "{0}: {1}", village.Name, error);
                }
                return null;
            }

            VillagePlot placed = PlacePlot(village, kind, site, half);
            if (placed != null && kind == EnumPlotKind.Terrace)
            {
                MaybeMakeEarthPit(village, placed);

                // **A flat terrace that is not a pit is nothing to dig.** Kept, it held
                // its ground for ever: the digger found no work, the day clock marked it
                // exhausted, and an exhausted plot still blocks siting. So it is taken
                // back at once, and the village does not look for terrace ground again
                // for a while, or every claim would rescan the whole claim for nothing.
                if (!placed.IsEarthPit && !HasSpoilAbove(placed))
                {
                    RemovePlot(village, placed.Id);
                    noTerraceUntil[village.Id] = sapi.World.Calendar.TotalDays + FlatTerraceRetryDays;
                    error = "Found only flat ground for a terrace and no reason to dig a pit in it, so there is nothing to dig.";
                    return null;
                }
            }
            return placed;
        }

        /// <summary>
        /// Creates a plot at a spot somebody has already chosen, without asking whether
        /// it is a good one. This is what the test command uses, and what a hand-placed
        /// plot would use later. Still refuses to overlap another plot, because that is
        /// not a matter of taste.
        /// </summary>
        /// <summary>
        /// Whether this village's culture will not work that kind of ground, with a line
        /// that says so in the culture's own terms.
        ///
        /// Asked in two places, and both matter. Siting refuses to make one. Claiming
        /// refuses to work one that exists anyway, which is what a plot made by the dev
        /// command, or left behind by an edit to the culture file, or inherited when a
        /// village changed culture, actually looks like. Guarding only the first left the
        /// refusal as a door with no lock on the inside.
        ///
        /// A refusal, not an inability. The Woodfolk can quarry perfectly well and decline
        /// to, so the message says "will not" and the village goes and does something else
        /// rather than reporting a failure.
        /// </summary>
        public bool Refuses(Village village, EnumPlotKind kind, out string why)
        {
            why = null;
            if (village == null) return false;

            Culture culture = sapi.ModLoader.GetModSystem<CultureSystem>()?.Get(village.CultureCode);
            if (culture == null || !culture.RefusesPlot(kind)) return false;

            why = (culture.DisplayName ?? village.CultureCode) + " will not work a "
                + kind.ToString().ToLowerInvariant() + ".";
            return true;
        }

        /// <summary>
        /// Creates a plot at a spot somebody has already chosen.
        ///
        /// Deliberately not guarded by <see cref="Refuses"/>. This is the hand-placement
        /// path behind <c>/ff village plot add</c>, and an override that quietly refused
        /// would be worse than one that obeys. The village still will not work the result:
        /// <see cref="ClaimPlot"/> checks the refusal, so a quarry forced into a Woodfolk
        /// village sits there unworked, which is the honest outcome.
        /// </summary>
        public VillagePlot PlacePlot(Village village, EnumPlotKind kind, BlockPos centre, int half, bool force = false)
        {
            if (village == null || centre == null) return null;

            int minX = centre.X - half, maxX = centre.X + half;
            int minZ = centre.Z - half, maxZ = centre.Z + half;

            if (!force && Overlapping(village, minX, minZ, maxX, maxZ) != null) return null;

            // Forced or not: force overrides the village's own spacing, never a player's
            // claim. The ground belongs to the player.
            LandClaim claimed = LandClaims.BlockingInArea(village, minX, minZ, maxX, maxZ);
            if (claimed != null)
            {
                sapi.Logger.Notification(
                    "[F&F] Refused to site a {0} at {1}: it would overlap land claimed by {2}.",
                    kind, centre, LandClaims.OwnerName(claimed));
                return null;
            }

            // GroundAt answers -1 where it cannot see the ground, an unloaded chunk above
            // all. A plot that records a floor it never saw is a terrace whose digger will
            // happily excavate the entire column, so refuse to create one rather than
            // persist a number that means "do not know".
            int ground = GroundAt(centre.X, centre.Z);
            if (ground <= 1)
            {
                sapi.Logger.Warning(
                    "[F&F] Refused to site a {0} at {1}: no ground there, or the chunk is not loaded.",
                    kind, centre);
                return null;
            }

            var plot = new VillagePlot
            {
                Id = village.NextPlotId++,
                Kind = kind,
                State = EnumPlotState.Planned,
                MinX = minX,
                MinZ = minZ,
                MaxX = maxX,
                MaxZ = maxZ,
                Y = ground,
                Tier = 0,
                WorkerCap = WorkerCapFor(kind),
                CreatedTotalDays = sapi.World.Calendar.TotalDays,
                LastWorkedTotalDays = sapi.World.Calendar.TotalDays
            };

            village.Plots.Add(plot);

            // A field with no water in it grows nothing in a dry season, and a village
            // that starves next to a full green field is the least readable failure this
            // mod could produce. Dug now, while the ground is still bare.
            Irrigate(village, plot);

            RefreshShownPlots(village.Id);
            return plot;
        }

        public bool RemovePlot(Village village, int plotId)
        {
            if (village == null) return false;
            VillagePlot plot = PlotById(village, plotId);
            if (plot == null) return false;

            // Whoever was working it needs telling, or they walk to a field that no
            // longer exists and stand in it.
            foreach (long id in plot.WorkerIds)
            {
                if (sapi.World.GetEntityById(id) is FFVillager v) v.ClearPlot();
            }

            village.Plots.Remove(plot);
            ForgetWellRecords(village.Id, plot.Id);
            RefreshShownPlots(village.Id);
            return true;
        }

        // --- lookups ----------------------------------------------------------------

        public VillagePlot PlotById(Village village, int plotId)
        {
            if (village?.Plots == null) return null;
            foreach (VillagePlot p in village.Plots) if (p.Id == plotId) return p;
            return null;
        }

        public static VillagePlot PlotAt(Village village, BlockPos pos)
        {
            if (village?.Plots == null || pos == null) return null;
            foreach (VillagePlot p in village.Plots) if (p.Contains(pos)) return p;
            return null;
        }

        public static int CountPlots(Village village, EnumPlotKind kind)
        {
            if (village?.Plots == null) return 0;
            int n = 0;
            foreach (VillagePlot p in village.Plots)
            {
                if (p.Kind == kind && p.IsWorkable) n++;
            }
            return n;
        }

        public static int CountPlots(Village village)
        {
            if (village?.Plots == null) return 0;
            int n = 0;
            foreach (VillagePlot p in village.Plots) if (p.IsWorkable) n++;
            return n;
        }

        public static int MaxPlotsFor(Village village)
        {
            int[] byTier = FFConfig.Current.Plots.MaxPlotsByTier;
            if (byTier == null || byTier.Length == 0) return 4;
            return byTier[GameMath.Clamp(village.Tier, 0, byTier.Length - 1)];
        }

        public static int HalfSizeFor(EnumPlotKind kind)
        {
            int[] sizes = FFConfig.Current.Plots.HalfSizeByKind;
            int i = (int)kind;
            if (sizes == null || i >= sizes.Length) return 6;
            return Math.Max(1, sizes[i]);
        }

        public static int WorkerCapFor(EnumPlotKind kind)
        {
            int[] caps = FFConfig.Current.Plots.WorkerCapByKind;
            int i = (int)kind;
            if (caps == null || i >= caps.Length) return 1;
            return Math.Max(1, caps[i]);
        }

        // --- how many of each ----------------------------------------------------------

        /// <summary>Spare plots of this kind a village keeps beyond need. Never negative.</summary>
        public static int SpareFor(EnumPlotKind kind)
        {
            int[] spares = FFConfig.Current.Plots.SparePlotsByKind;
            int i = (int)kind;
            if (spares == null || i < 0 || i >= spares.Length) return 0;
            return GameMath.Clamp(spares[i], 0, 4);
        }

        /// <summary>
        /// How many workable plots of this kind the village should hold: what its people
        /// need, plus the spare.
        ///
        /// Fields are sized to the population, through
        /// <see cref="FFConfig.PlotConfig.PeopleFedPerField"/>, which is worked out from
        /// the game's own hunger and crop numbers. Everything else is sized to the people
        /// working it: the workers already on plots of the kind, plus whoever is asking,
        /// divided by how many one plot holds. Before this the only limit was a total for
        /// the tier, sixteen at tier five, which a village filled with whatever its
        /// workers happened to ask for.
        /// </summary>
        public int PlotCapFor(Village village, EnumPlotKind kind, int claimants = 0)
        {
            if (village == null) return 0;

            int need;
            if (kind == EnumPlotKind.Field)
            {
                float fed = GameMath.Clamp(FFConfig.Current.Plots.PeopleFedPerField, 0.5f, 50f);
                // E8: a field feeds that many only while it grows, so a year with a winter needs
                // more of them; but a field past the summer figure is claimed only for a farmer
                // to work it, one each, so a village does not stake out ground it cannot tend
                // the day this loads.
                int summer = (int)Math.Ceiling(village.MemberIds.Count / fed);
                int year = (int)Math.Ceiling(village.MemberIds.Count * FieldMulForWinter(village) / fed);
                // Farmers loaded, plus away with a caravan; or the field workers on record if
                // more (WorkerIds keeps members out of range), so a farmer stepping out of
                // range does not get their field retired over a winter of idle days.
                int farmers = 0;
                foreach (FFVillager m in LoadedMembers(village.Id)) if (m != null && m.Alive && !m.IsChild && m.Trade == EnumTrade.Farmer && m.CaravanId == 0) farmers++;
                Caravan away = CaravanFrom(village.Id);
                if (away != null) foreach (CaravanMember cm in away.Members) if (cm.Trade == EnumTrade.Farmer) farmers++;
                var onFields = new HashSet<long>();
                foreach (VillagePlot p in village.Plots) if (p.Kind == EnumPlotKind.Field && p.IsWorkable) foreach (long id in p.WorkerIds) onFields.Add(id);
                farmers = Math.Max(farmers, onFields.Count);
                need = Math.Max(summer, Math.Min(year, farmers));   // a farmer asking is already counted
            }
            else
            {
                int workers = Math.Max(0, claimants);
                foreach (VillagePlot p in village.Plots)
                {
                    if (p.Kind == kind && p.IsWorkable) workers += p.WorkerIds.Count;
                }
                need = (int)Math.Ceiling(workers / (float)WorkerCapFor(kind));
            }

            return need + SpareFor(kind);
        }

        private static string KindName(EnumPlotKind kind, int count)
        {
            string name;
            switch (kind)
            {
                case EnumPlotKind.ClayPit: name = "clay pit"; break;
                case EnumPlotKind.MineHead: name = "mine head"; break;
                default: name = kind.ToString().ToLowerInvariant(); break;
            }
            return count == 1 ? name : name + "s";
        }

        private string DescribeNeed(Village village, EnumPlotKind kind, int cap)
        {
            string spare = SpareFor(kind) > 0 ? " plus a spare" : "";
            if (kind == EnumPlotKind.Field)
            {
                return "enough to feed its " + village.MemberIds.Count + " people" + spare
                     + " (" + cap + " at " + FFConfig.Current.Plots.PeopleFedPerField.ToString("0.#") + " a field"
                     + (FieldMulForWinter(village) > 1.001f ? ", x" + FieldMulForWinter(village).ToString("0.##") + " for the lean season" : "") + ")";
            }
            return "as many as its workers need" + spare + " (" + cap + ")";
        }

        /// <summary>
        /// Takes back into use the nearest exhausted plot of a kind that regrows, if one is
        /// still clear, or null.
        ///
        /// Clear is asked again because the world moved while it sat: a neighbour may have
        /// sited over it, or a building gone up on it. A plot that has gone foul in that
        /// way is left alone; the retirement pass gives its ground back in time.
        /// </summary>
        private VillagePlot Revive(Village village, EnumPlotKind kind)
        {
            if (!Regrows(kind) || village?.Plots == null) return null;

            VillagePlot best = null;
            long bestDist = long.MaxValue;
            foreach (VillagePlot p in village.Plots)
            {
                if (p.Kind != kind || p.State != EnumPlotState.Exhausted || p.WorkerIds.Count > 0) continue;
                if (!StillClear(village, p)) continue;

                long dx = p.CentreX - village.CentreX, dz = p.CentreZ - village.CentreZ;
                long d = dx * dx + dz * dz;
                if (d < bestDist) { bestDist = d; best = p; }
            }
            if (best == null) return null;

            double now = sapi.World.Calendar.TotalDays;
            best.State = EnumPlotState.Planned;
            best.LastWorkedTotalDays = now;
            best.QuietUntilTotalDays = -1;

            Irrigate(village, best);
            RefreshShownPlots(village.Id);
            FFLog.Village(village, FFLog.Cat.Plot, "{0} takes plot #{1} ({2}) back into use rather than claiming new ground.",
                village.Name, best.Id, best.Kind);
            return best;
        }

        /// <summary>
        /// Whether a plot the village already holds is still clear of everything else:
        /// every other live plot of any village, every building site, the fixtures, the
        /// edge of the claim, and anything a person has put on it while it sat.
        ///
        /// That last is the siting rule that the ground belongs to the player, asked
        /// again: an exhausted plot is a record, not a fence, and a player who built a
        /// shed on it in the meantime has not given the village leave to take it back.
        /// Farmland is the village's own work here, so it is not read as built the way
        /// siting reads it; what stands on it still is.
        /// </summary>
        private bool StillClear(Village village, VillagePlot plot)
        {
            var cfg = FFConfig.Current.Plots;
            int margin = cfg.SeparationBlocks;
            foreach (Village v in byId.Values)
            {
                if (v?.Plots == null) continue;
                foreach (VillagePlot other in v.Plots)
                {
                    if (other == plot || other.State == EnumPlotState.Abandoned) continue;
                    if (other.OverlapsWithMargin(plot.MinX, plot.MinZ, plot.MaxX, plot.MaxZ, margin)) return false;
                }
            }

            int edge = village.ClaimRadius - cfg.ClaimEdgeMarginBlocks;
            if (Math.Abs(plot.MinX - village.CentreX) > edge || Math.Abs(plot.MaxX - village.CentreX) > edge
                || Math.Abs(plot.MinZ - village.CentreZ) > edge || Math.Abs(plot.MaxZ - village.CentreZ) > edge)
            {
                return false;
            }

            if (CoversAFixture(village, plot.MinX, plot.MinZ, plot.MaxX, plot.MaxZ)) return false;
            // The plot was there first: against the buildings it is held to the gap an
            // upgrade keeps, and not to the room they hold for growing, or a field sited at
            // the old two-block gap beside a shelter could never be taken back into use.
            if (OverlapsASite(village, plot.MinX, plot.MinZ, plot.MaxX - plot.MinX + 1, plot.MaxZ - plot.MinZ + 1,
                              margin: UpgradeSeparation, reserve: false)) return false;

            // A player may have claimed it while it rested.
            if (!LandClaims.AreaAllows(village, plot.MinX, plot.MinZ, plot.MaxX, plot.MaxZ)) return false;

            return NothingBuiltOn(plot);
        }

        /// <summary>
        /// Every column of a held plot readable and with nothing a person made on it,
        /// counting the village's own farmland as ground and a sapling (a woodlot
        /// regrowing) and a dead crop (a field left to the frost) as growth, though both
        /// carry a block entity. Unreadable is not clear.
        /// </summary>
        private bool NothingBuiltOn(VillagePlot plot)
        {
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var probe = new BlockPos(0, 0, 0, 0);
            var at = new BlockPos(0, 0, 0, 0);

            for (int x = plot.MinX; x <= plot.MaxX; x++)
            {
                for (int z = plot.MinZ; z <= plot.MaxZ; z++)
                {
                    int y = Ground.SurfaceAt(ba, probe, x, z, GroundSlack);
                    if (y <= 1) return false;

                    at.Set(x, y, z);
                    Block surface = ba.GetBlock(at);
                    if (surface is not BlockFarmland && ReadSurface(surface, ba, at) == Column.Built) return false;

                    for (int dy = 1; dy <= 2; dy++)
                    {
                        at.Set(x, y + dy, z);
                        Block b = ba.GetBlock(at);
                        string code = b?.Code != null ? b.FirstCodePart() : null;
                        if (code == "sapling" || code == "deadcrop") continue;
                        if (ReadCover(b, ba.GetBlockEntity(at)) == Column.Built) return false;
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// Once a day: a village holding more of a kind than it needs lets one go.
        ///
        /// **Gracefully.** Never a plot somebody is working, and never a field with a crop
        /// standing in it, or one whose ground cannot be seen to check: a field dropped
        /// mid-season is a crop left to rot. One plot per kind per day, the one furthest
        /// from the square, so the village shrinks from its edges.
        ///
        /// Ground that regrows is marked exhausted rather than dropped, so it is the first
        /// taken back when the village grows (<see cref="Revive"/>). Exhausted ground beyond
        /// what the village could ever want back is given up for good, which frees it for
        /// the player and for the village's own new plots. Ground that does not regrow and
        /// was never touched is given up straight away; a pit somebody has dug is left to
        /// the idle clock, which marks it exhausted, and kept as the memory of stripped
        /// ground the design wants.
        /// </summary>
        private void RetireSurplus(Village village)
        {
            if (village?.Plots == null) return;

            double today = sapi.World.Calendar.TotalDays;

            foreach (EnumPlotKind kind in (EnumPlotKind[])Enum.GetValues(typeof(EnumPlotKind)))
            {
                int cap = PlotCapFor(village, kind);

                int workable = 0, exhausted = 0;
                foreach (VillagePlot p in village.Plots)
                {
                    if (p.Kind != kind) continue;
                    if (p.IsWorkable) workable++;
                    else if (p.State == EnumPlotState.Exhausted) exhausted++;
                }

                // Kept ground waiting to be taken back: as much as the village could want
                // at once, no more. Counted before today's retirement, so a plot rested
                // today is not given up in the same breath.
                if (Regrows(kind) && exhausted > cap)
                {
                    VillagePlot old = FurthestIdle(village, kind, p => p.State == EnumPlotState.Exhausted);
                    if (old != null)
                    {
                        old.State = EnumPlotState.Abandoned;
                        Retired(village, old, "has not been wanted and its ground is given back");
                    }
                }

                if (workable > cap)
                {
                    // Only a plot nothing has been produced on for days. A worker between
                    // plots, a trade briefly short of hands, or a plot sited by hand an hour
                    // ago is not surplus. Resting (quiet) does not protect it: a plot goes
                    // quiet exactly when a worker swept it and found nothing to do, which is
                    // the best sign it is not needed, and protecting it kept a surplus plot
                    // cycling between quiet and claimed so it never retired.
                    VillagePlot spare = FurthestIdle(village, kind,
                        p => p.IsWorkable && today - p.LastWorkedTotalDays >= RetireIdleDays);
                    if (spare != null)
                    {
                        if (Regrows(kind))
                        {
                            spare.State = EnumPlotState.Exhausted;
                            spare.QuietUntilTotalDays = -1;
                            Retired(village, spare, "is more than it needs and rests until it is wanted");
                        }
                        else if (spare.LifetimeYield <= 0)
                        {
                            spare.State = EnumPlotState.Abandoned;
                            Retired(village, spare, "is more than it needs and was never worked, so the ground is given back");
                        }
                    }
                }
            }
        }

        /// <summary>
        /// How long a workable plot must have gone unworked before it can be called
        /// surplus. Long enough that a worker between plots, a trade briefly without
        /// hands, or a plot just sited by command is not given up.
        /// </summary>
        private const double RetireIdleDays = 3;

        private void Retired(Village village, VillagePlot plot, string why)
        {
            ForgetWellRecords(village.Id, plot.Id);
            RefreshShownPlots(village.Id);
            FFLog.Village(village, FFLog.Cat.Plot, "{0}: plot #{1} ({2}) {3}.", village.Name, plot.Id, plot.Kind, why);
        }

        /// <summary>
        /// The plot matching <paramref name="which"/> furthest from the square that nobody
        /// works and, for a field, with no crop standing in it. Null if there is none.
        /// </summary>
        private VillagePlot FurthestIdle(Village village, EnumPlotKind kind, System.Func<VillagePlot, bool> which)
        {
            VillagePlot best = null;
            long bestDist = -1;
            foreach (VillagePlot p in village.Plots)
            {
                if (p.Kind != kind || !which(p) || p.WorkerIds.Count > 0) continue;

                long dx = p.CentreX - village.CentreX, dz = p.CentreZ - village.CentreZ;
                long d = dx * dx + dz * dz;
                if (d <= bestDist) continue;

                if (kind == EnumPlotKind.Field && HasStandingCrop(p) != false) continue;

                bestDist = d;
                best = p;
            }
            return best;
        }

        /// <summary>
        /// Whether a crop is growing anywhere in this plot: true, false, or null when part
        /// of it is not in memory, which is "cannot say" and is treated as yes by anything
        /// deciding to let the plot go.
        /// </summary>
        private bool? HasStandingCrop(VillagePlot plot)
        {
            const int below = 4, above = 4;
            if (!AreaLoaded(plot.MinX, plot.Y - below, plot.MinZ, plot.MaxX, plot.Y + above, plot.MaxZ)) return null;

            IBlockAccessor ba = sapi.World.BlockAccessor;
            var probe = new BlockPos(0, 0, 0, 0);
            for (int x = plot.MinX; x <= plot.MaxX; x++)
            {
                for (int z = plot.MinZ; z <= plot.MaxZ; z++)
                {
                    for (int y = plot.Y - below; y <= plot.Y + above; y++)
                    {
                        probe.Set(x, y, z);
                        if (ba.GetBlock(probe) is BlockCrop) return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// The first live plot this rectangle would crowd, the village's own or any other
        /// village's. Founding now refuses overlapping claims, but saves made before that
        /// can still hold them, and a village must not site over a neighbour's field.
        /// </summary>
        private VillagePlot Overlapping(Village village, int minX, int minZ, int maxX, int maxZ, int margin = -1)
        {
            if (margin < 0) margin = FFConfig.Current.Plots.SeparationBlocks;

            VillagePlot own = OverlappingIn(village, minX, minZ, maxX, maxZ, margin);
            if (own != null) return own;

            foreach (Village other in byId.Values)
            {
                if (other == village) continue;
                VillagePlot theirs = OverlappingIn(other, minX, minZ, maxX, maxZ, margin);
                if (theirs != null) return theirs;
            }
            return null;
        }

        private static VillagePlot OverlappingIn(Village village, int minX, int minZ, int maxX, int maxZ, int margin)
        {
            if (village?.Plots == null) return null;
            foreach (VillagePlot p in village.Plots)
            {
                if (p.State == EnumPlotState.Abandoned) continue;
                if (p.OverlapsWithMargin(minX, minZ, maxX, maxZ, margin)) return p;
            }
            return null;
        }

        // --- who works where --------------------------------------------------------

        /// <summary>
        /// Finds this villager a plot of the kind their trade works, siting a new one if
        /// the village is allowed another and none has room.
        ///
        /// Returns null when the village genuinely has nowhere for them, which is a
        /// pressure the design wants visible: a lumberjack with no woodlot should be
        /// standing about looking unemployed, not quietly felling somebody's garden.
        /// </summary>
        public VillagePlot ClaimPlot(Village village, FFVillager villager, EnumPlotKind kind)
        {
            long t0 = DevStats.ClaimPlot.Begin();
            try { return ClaimPlotUntimed(village, villager, kind); }
            finally { DevStats.ClaimPlot.End(t0); }
        }

        private VillagePlot ClaimPlotUntimed(Village village, FFVillager villager, EnumPlotKind kind)
        {
            if (village == null || villager == null) return null;

            // A culture that refuses this ground refuses to work it, not merely to site
            // it. Without this a quarry made by the dev command, or one left standing
            // after somebody edited the culture file, would be picked up and worked by the
            // next quarrier along, and the refusal would mean nothing.
            // A worker already on such a plot is taken off it too, or their id stays on
            // the plot and keeps it from ever ageing out.
            if (Refuses(village, kind, out string _))
            {
                VillagePlot refused = PlotOf(village, villager.EntityId);
                if (refused != null && refused.Kind == kind) ReleasePlot(village, villager.EntityId);
                return null;
            }

            // Already assigned somewhere valid.
            VillagePlot held = PlotOf(village, villager.EntityId);
            if (held != null && held.Kind == kind && held.IsWorkable && PlotUnclaimed(village, held)) return held;
            if (held != null) ReleasePlot(village, villager.EntityId);

            // Fewest workers wins, but a plot somebody just swept and found empty is
            // passed over while it is quiet.
            double today = sapi.World.Calendar.TotalDays;

            VillagePlot best = null;
            bool anyResting = false;

            foreach (VillagePlot p in village.Plots)
            {
                if (p.Kind != kind || !p.HasRoom) continue;
                // Claimed since it was sited. The day check lets go of it; until then
                // nobody is sent onto it.
                if (!PlotUnclaimed(village, p)) continue;

                if (p.IsQuiet(today)) { anyResting = true; continue; }

                if (best == null || p.WorkerIds.Count < best.WorkerIds.Count) best = p;
            }

            if (best == null)
            {
                // **Resting means wait, not dig somewhere else, and not go straight back.**
                //
                // Two wrong answers were written here before this one. Handing back the
                // quiet plot when no new one could be sited put the worker in the exact
                // ring the quiet stamp exists to break: claim, strike out four times,
                // give up, re-claim, thirty seconds later, forever, with a line in the
                // log each time. It also kept a worker on the plot almost all the time,
                // and the day clock only retires a plot with nobody on it, so the plot
                // could never be marked exhausted, the plot count never fell, and the
                // village could never site a replacement. Pinned.
                //
                // Siting a new one instead is the other wrong answer: a field that needs
                // a day to ripen is not a reason to fence off more of the player's map,
                // and doing that fills a village's whole plot budget with half-empty
                // duplicates.
                //
                // So if there is ground of this kind and it is merely resting, wait.
                if (anyResting) return null;

                best = SitePlot(village, kind, out string _);
                if (best == null) return null;
            }

            best.WorkerIds.Add(villager.EntityId);
            if (best.State == EnumPlotState.Planned) best.State = EnumPlotState.Active;
            villager.SetPlot(best.Id);
            return best;
        }

        /// <summary>
        /// The plot this villager holds, if it is one this job may go on working: the
        /// right kind, still workable, and not ground the culture refuses. The work task
        /// asked PlotOf alone, so a quarrier already holding a quarry never reached the
        /// refusal in ClaimPlot and worked it forever after the culture file changed.
        /// </summary>
        public VillagePlot WorkablePlotOf(Village village, long entityId, EnumPlotKind kind)
        {
            VillagePlot held = PlotOf(village, entityId);
            if (held == null || held.Kind != kind || !held.IsWorkable) return null;
            if (!PlotUnclaimed(village, held)) return null;
            return Refuses(village, kind, out string _) ? null : held;
        }

        public VillagePlot PlotOf(Village village, long entityId)
        {
            if (village?.Plots == null) return null;
            foreach (VillagePlot p in village.Plots)
            {
                if (p.WorkerIds.Contains(entityId)) return p;
            }
            return null;
        }

        /// <summary>
        /// Records that a worker swept this plot and found nothing, so the claim stops
        /// offering it for a while.
        ///
        /// Deliberately in days rather than seconds: what makes a field or a woodlot
        /// worth returning to is growth, and growth is on the calendar.
        /// </summary>
        public void NotePlotEmpty(Village village, VillagePlot plot)
        {
            if (village == null || plot == null) return;

            // A dug-out earth pit is one layer lower and otherwise ordinary ground. Its
            // record is let go, not kept as worked out: an exhausted plot still holds its
            // ground and its margin for ever, and pits are dug one after another.
            if (plot.IsEarthPit)
            {
                plot.State = EnumPlotState.Abandoned;
                plot.QuietUntilTotalDays = -1;
                Retired(village, plot, "is dug out and its ground is given back");
                return;
            }

            if (!Regrows(plot.Kind))
            {
                // **Ground that does not come back is finished, not resting.**
                //
                // A terrace is cut once. Resting one and then letting a digger sweep it
                // again a day and a half later, forever, is how a village ends up unable
                // to cut a second terrace for twenty days: the plot budget stays full,
                // the earth pool stops filling, and cob houses stop being built, for a
                // reason nothing in the log names.
                plot.State = EnumPlotState.Exhausted;
                plot.QuietUntilTotalDays = -1;
                FFLog.Village(village, FFLog.Cat.Plot, 
                    "Plot #{0} ({1}) in {2} is worked out.", plot.Id, plot.Kind, village.Name);
                return;
            }

            plot.QuietUntilTotalDays = sapi.World.Calendar.TotalDays + FFConfig.Current.Work.PlotQuietDays;
        }

        /// <summary>
        /// Whether a plot of this kind refills on its own given time.
        ///
        /// Trees grow back, crops ripen, animals breed. A cut terrace, a stripped clay
        /// bank and a worked-out quarry do not, and the difference decides whether an
        /// empty sweep means "come back tomorrow" or "this one is done".
        /// </summary>
        private static bool Regrows(EnumPlotKind kind)
        {
            return kind == EnumPlotKind.Woodlot
                || kind == EnumPlotKind.Field
                || kind == EnumPlotKind.Pasture;
        }

        public void ReleasePlot(Village village, long entityId)
        {
            if (village?.Plots == null) return;
            foreach (VillagePlot p in village.Plots) p.WorkerIds.Remove(entityId);
            if (sapi.World.GetEntityById(entityId) is FFVillager v) v.ClearPlot();
        }

        /// <summary>
        /// Makes a villager's PlotId agree with the plot rosters, which are the record.
        ///
        /// Every path that takes a villager off a plot clears the id only on a villager
        /// that is loaded at the time. One in an unloaded chunk when its plot was removed,
        /// when the roster check let it go, or when its village was abandoned, came back
        /// carrying the id of a plot that no longer existed or no longer listed it. Plot
        /// ids restart at 1 in every village, so an orphan adopted by a second village
        /// could even carry the id of one of that village's plots and look assigned to it.
        /// Run whenever a villager loads or joins, and once a day over the loaded members.
        /// </summary>
        private void RevalidatePlot(FFVillager villager, Village village)
        {
            if (villager == null) return;

            VillagePlot held = village != null && villager.VillageId == village.Id
                ? PlotOf(village, villager.EntityId)
                : null;
            int want = held?.Id ?? 0;

            // Written only when it differs: it is a watched attribute, and every write is
            // a packet to every client near the villager.
            if (villager.PlotId == want) return;
            if (want == 0) villager.ClearPlot();
            else villager.SetPlot(want);
        }

        /// <summary>
        /// Records that work happened here, both for the idle check and so a plot's worth
        /// to the village is a measured figure rather than a guess.
        /// </summary>
        public void NotePlotWorked(Village village, VillagePlot plot, float yield)
        {
            if (village == null || plot == null) return;
            plot.LastWorkedTotalDays = sapi.World.Calendar.TotalDays;
            plot.LifetimeYield += yield;

            // Something happened here, so whatever made it look empty no longer holds.
            plot.QuietUntilTotalDays = -1;
            if (plot.State == EnumPlotState.Planned) plot.State = EnumPlotState.Active;
        }

        /// <summary>
        /// Called once a day per village. A plot nobody has touched in a long while is
        /// marked exhausted rather than sitting on the books pretending to be a going
        /// concern, which is what lets the village site a replacement somewhere better.
        /// </summary>
        public void AgePlots(Village village)
        {
            if (village?.Plots == null) return;

            int idle = FFConfig.Current.Plots.IdleDaysBeforeExhausted;
            double now = sapi.World.Calendar.TotalDays;

            foreach (VillagePlot p in village.Plots)
            {
                if (p.State != EnumPlotState.Active) continue;
                if (p.WorkerIds.Count > 0) continue;

                // The old ForceDay could stamp a plot in the future. Left alone, that plot
                // could not age out until the real clock caught up with the stamp.
                if (p.LastWorkedTotalDays > now) p.LastWorkedTotalDays = now;

                if (now - p.LastWorkedTotalDays < idle) continue;

                p.State = EnumPlotState.Exhausted;
            }

            // Fields that predate the wells, and fields whose siting could not reach the
            // ground at the time. Once each; Irrigate carries its own flag.
            foreach (VillagePlot p in village.Plots)
            {
                if (p.Kind == EnumPlotKind.Field && !p.Irrigated && p.IsWorkable) Irrigate(village, p);
            }

            // Reconcile the roster: an entity that no longer exists is not a worker.
            foreach (VillagePlot p in village.Plots)
            {
                for (int i = p.WorkerIds.Count - 1; i >= 0; i--)
                {
                    FFVillager f = sapi.World.GetEntityById(p.WorkerIds[i]) as FFVillager;
                    if (f != null && f.VillageId == village.Id) continue;
                    if (f == null && village.MemberIds.Contains(p.WorkerIds[i])) continue;   // just unloaded
                    p.WorkerIds.RemoveAt(i);

                    // Loaded and somebody else's now: its own id goes with it, measured
                    // against the village it does belong to.
                    if (f != null) RevalidatePlot(f, Get(f.VillageId));
                }
            }

            // And the other direction: a loaded member whose id names a plot that has
            // gone, or one that does not list them.
            foreach (FFVillager member in LoadedMembers(village.Id)) RevalidatePlot(member, village);

            // After the rosters are honest, since the caps count the workers on them.
            RetireSurplus(village);
        }

        // --- siting -----------------------------------------------------------------

        /// <summary>
        /// Score added to a candidate that continues a row of plots of the same kind. Big
        /// enough to beat a slightly better patch of ground elsewhere (flatness is worth
        /// at most 1), small enough that a woodlot still goes where the trees are
        /// (suitability is worth up to 3).
        /// </summary>
        private const float RowBonus = 1.5f;

        /// <summary>Score added to a candidate on the village's own grid around the square.</summary>
        private const float GridBonus = 0.75f;

        /// <summary>
        /// Where a new plot goes: **in order, not scattered.**
        ///
        /// It used to be the best of sixty random spots, which put each plot wherever a
        /// free patch happened to turn up and gave a village that looked dropped rather
        /// than laid out. Candidates now come in order of how orderly they are:
        ///
        /// 1. Next to a plot of the same kind, edge to edge along a row or a column, with
        ///    a path of <c>SeparationBlocks</c> between them, so fields make a block of
        ///    fields and woodlots a band of woodland.
        /// 2. On a grid around the square, one plot plus a path apart, ring by ring
        ///    outwards, for the first plot of a kind or when its rows are blocked.
        /// 3. Only if neither has anywhere usable, the old random search, so a village
        ///    in broken country still gets its plot rather than none.
        ///
        /// Every candidate still passes every rule it always did: inside the claim, off
        /// the square, clear of every village's plots, the fixtures and the building
        /// sites, flat, dry, and with nothing built on it. Order only decides which of
        /// the good spots wins; it never makes a bad one acceptable.
        /// </summary>
        private BlockPos FindSite(Village village, EnumPlotKind kind, int half, out int builtOn)
        {
            builtOn = 0;
            var cfg = FFConfig.Current.Plots;
            int reach = village.ClaimRadius - cfg.ClaimEdgeMarginBlocks - half;
            if (reach < 2) return null;

            BlockPos best = null;
            float bestScore = float.MinValue;
            int budget = Math.Max(1, cfg.SiteAttempts) * 2;

            // Fields and pastures in the farming district and out of the others. Read once.
            DistrictMap districts = DistrictOf(kind) == EnumDistrict.None ? null : Districts(village);

            foreach (var (x, z, bonus) in OrderedCandidates(village, kind, half, reach))
            {
                if (budget-- <= 0) break;
                TrySite(village, kind, half, reach, x, z, bonus + DistrictBonus(districts, kind, x, z), ref best, ref bestScore, ref builtOn);
            }
            if (best != null) return best;

            for (int attempt = 0; attempt < cfg.SiteAttempts; attempt++)
            {
                int x = village.CentreX + sapi.World.Rand.Next(-reach, reach + 1);
                int z = village.CentreZ + sapi.World.Rand.Next(-reach, reach + 1);
                TrySite(village, kind, half, reach, x, z, DistrictBonus(districts, kind, x, z), ref best, ref bestScore, ref builtOn);
            }

            return best;
        }

        /// <summary>
        /// The orderly candidates for a new plot, rows first, then the grid. See
        /// <see cref="FindSite"/>. Each comes with the bonus its orderliness earns.
        /// </summary>
        private IEnumerable<(int X, int Z, float Bonus)> OrderedCandidates(Village village, EnumPlotKind kind, int half, int reach)
        {
            int sep = Math.Max(0, FFConfig.Current.Plots.SeparationBlocks);
            int cx = village.CentreX, cz = village.CentreZ;

            // 1. Rows: beside each live or resting plot of this kind, nearest the square
            //    first, so a block of fields grows outwards from the village side.
            var same = new List<VillagePlot>();
            foreach (VillagePlot p in village.Plots)
            {
                if (p.Kind == kind && p.State != EnumPlotState.Abandoned) same.Add(p);
            }
            same.Sort((a, b) => Dist2(a.CentreX - cx, a.CentreZ - cz).CompareTo(Dist2(b.CentreX - cx, b.CentreZ - cz)));

            foreach (VillagePlot p in same)
            {
                int stepX = (p.MaxX - p.MinX) / 2 + sep + 1 + half;
                int stepZ = (p.MaxZ - p.MinZ) / 2 + sep + 1 + half;

                // The side facing away from the square last, so rows run around the
                // village rather than straight out of it.
                var sides = new List<(int X, int Z)>
                {
                    (p.CentreX + stepX, p.CentreZ), (p.CentreX - stepX, p.CentreZ),
                    (p.CentreX, p.CentreZ + stepZ), (p.CentreX, p.CentreZ - stepZ)
                };
                sides.Sort((a, b) => Dist2(a.X - cx, a.Z - cz).CompareTo(Dist2(b.X - cx, b.Z - cz)));
                foreach (var (x, z) in sides) yield return (x, z, RowBonus);
            }

            // 2. The grid: one plot and a path apart, anchored on the square, ring by
            //    ring outwards. The square's own cell is skipped by the clearance test.
            int pitch = half * 2 + 1 + sep;
            int rings = reach / pitch;
            for (int ring = 1; ring <= rings; ring++)
            {
                var cells = new List<(int X, int Z)>();
                for (int i = -ring; i <= ring; i++)
                {
                    for (int j = -ring; j <= ring; j++)
                    {
                        if (Math.Max(Math.Abs(i), Math.Abs(j)) != ring) continue;
                        cells.Add((cx + i * pitch, cz + j * pitch));
                    }
                }
                cells.Sort((a, b) => Dist2(a.X - cx, a.Z - cz).CompareTo(Dist2(b.X - cx, b.Z - cz)));
                foreach (var (x, z) in cells) yield return (x, z, GridBonus);
            }
        }

        private static long Dist2(long dx, long dz) => dx * dx + dz * dz;

        /// <summary>What a plot's district makes of a candidate centred at (x, z). Zero for kinds with none.</summary>
        private static float DistrictBonus(DistrictMap districts, EnumPlotKind kind, int x, int z)
        {
            if (districts == null) return 0f;
            return DistrictScore(districts, DistrictOf(kind), x, z, FFConfig.Current.Districts.PlotPull);
        }

        /// <summary>
        /// One candidate through every siting rule, kept if it beats the best so far.
        /// </summary>
        private void TrySite(Village village, EnumPlotKind kind, int half, int reach, int x, int z, float bonus,
                             ref BlockPos best, ref float bestScore, ref int builtOn)
        {
            var cfg = FFConfig.Current.Plots;

            // Inside the claim, less the edge margin. The random search could not leave
            // it; a row beside a plot near the edge can.
            int dx = x - village.CentreX, dz = z - village.CentreZ;
            if (Math.Abs(dx) > reach || Math.Abs(dz) > reach) return;

            // Off the town square.
            if (dx * dx + dz * dz < cfg.CentreClearanceBlocks * cfg.CentreClearanceBlocks) return;

            if (Overlapping(village, x - half, z - half, x + half, z + half) != null) return;
            if (CoversAFixture(village, x - half, z - half, x + half, z + half)) return;

            // Buildings check they are clear of plots and this never checked it was
            // clear of buildings, so a field could be laid over a site that was only
            // waiting on materials, and then be built through when the wood arrived.
            if (OverlapsASite(village, x - half, z - half, half * 2 + 1, half * 2 + 1)) return;

            // Never over a player's land claim, at any height. See LandClaims.
            if (!LandClaims.AreaAllows(village, x - half, z - half, x + half, z + half)) return;

            // Nor on ground a field has just left for houses (D8).
            if (InHousingReserve(village, x - half, z - half, x + half, z + half)) return;

            // Nor on ground a formation holds for its next houses or its yard (D3a).
            if (InFormationReserve(village, x - half, z - half, x + half, z + half)) return;

            float score = ScoreSite(kind, x, z, half, out bool usable);
            if (!usable) return;

            // Closer to home is better, all else equal. Nobody wants to walk.
            score -= (float)Math.Sqrt(dx * dx + dz * dz) * 0.02f;
            score += bonus;

            if (score <= bestScore) return;

            // Only now, for a candidate that would win: every column of it, for
            // anything a person built and for ground that cannot be seen.
            Footprint seen = CheckFootprint(x - half, z - half, x + half, z + half, x, z, out int centreY);
            if (seen == Footprint.Built) { builtOn++; return; }
            if (seen != Footprint.Untouched) return;

            bestScore = score;
            best = new BlockPos(x, centreY, z, 0);
        }

        /// <summary>
        /// How good this ground is for this kind of plot, and whether it is usable at all.
        ///
        /// Usable is a hard test: flat enough, dry enough, real ground. The score on top
        /// is a preference, and it is what makes a woodlot land in the trees.
        /// </summary>
        private float ScoreSite(EnumPlotKind kind, int cx, int cz, int half, out bool usable)
        {
            usable = false;
            var cfg = FFConfig.Current.Plots;
            IBlockAccessor ba = sapi.World.BlockAccessor;

            int samples = Math.Max(5, cfg.SampleColumns);
            int step = Math.Max(1, (half * 2 + 1) / (int)Math.Sqrt(samples));

            int minY = int.MaxValue, maxY = int.MinValue;
            int wet = 0, counted = 0, wanted = 0;

            for (int x = cx - half; x <= cx + half; x += step)
            {
                for (int z = cz - half; z <= cz + half; z += step)
                {
                    int y = GroundAt(x, z);
                    if (y <= 0) { usable = false; return 0; }

                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                    counted++;

                    // y is the topmost SOLID block, not the first air block above it, so
                    // the ground is at y and whatever stands on it is at y+1. Reading
                    // y-1 and y was off by one the whole time: it asked whether the block
                    // under the soil was soil, and looked for a tree trunk in the dirt.
                    // Woodlots and pastures were being scored on the wrong layer.
                    Block ground = ba.GetBlock(new BlockPos(x, y, z, 0));
                    Block above = ba.GetBlock(new BlockPos(x, y + 1, z, 0));

                    // The fluid layer as well. A water plant (coontail, seagrass, reeds) sits
                    // in the solid layer with the water in the fluid layer, and GetBlock
                    // answers the plant, so a weedy pond read as dry ground.
                    if (ground?.IsLiquid() == true || above?.IsLiquid() == true
                        || ba.GetBlock(new BlockPos(x, y + 1, z, 0), BlockLayersAccess.Fluid)?.IsLiquid() == true)
                    {
                        wet++;
                    }
                    if (WantsThisGround(kind, ground, above)) wanted++;
                }
            }

            if (counted == 0) return 0;
            if (maxY - minY > cfg.FlatnessTolerance) return 0;

            // A quarter of the plot underwater is a lake, whatever the height map says.
            if (wet * 4 > counted) return 0;

            // **A clay pit needs clay.** Every other kind prefers its ground and makes do
            // without it, which is right for a woodlot a village can plant. Clay cannot be
            // planted, so a pit sited where the sample found none is a hole for nothing.
            //
            // And a real band of it, not a fleck: a quarter of the samples. One clay column
            // in twenty-five let a pit be sited on the rim of a deposit, cut where there
            // was none, and give soil nearly every shift.
            if (kind == EnumPlotKind.ClayPit && (wanted == 0 || wanted * 4 < counted)) return 0;

            usable = true;

            float flatness = 1f - (maxY - minY) / (float)Math.Max(1, cfg.FlatnessTolerance);
            float suitability = wanted / (float)counted;

            // Suitability outweighs flatness on purpose. A woodlot on gently rolling
            // ground full of trees beats a billiard table with nothing growing on it.
            return suitability * 3f + flatness;
        }

        /// <summary>What each kind of plot hopes to find already on the ground.</summary>
        private static bool WantsThisGround(EnumPlotKind kind, Block ground, Block above)
        {
            string g = ground?.Code?.Path ?? "";
            string a = above?.Code?.Path ?? "";

            switch (kind)
            {
                case EnumPlotKind.Woodlot:
                    // Trees, or the ground trees grow in. Both count: a village plants.
                    return a.Contains("log") || a.Contains("sapling") || a.Contains("leaves")
                        || g.StartsWith("soil") || g.StartsWith("forestfloor");

                case EnumPlotKind.Field:
                case EnumPlotKind.Terrace:
                    return g.StartsWith("soil") || g.StartsWith("farmland") || g.StartsWith("forestfloor");

                case EnumPlotKind.Pasture:
                    return g.StartsWith("soil") && (a == "" || a.Contains("grass") || a.Contains("tallgrass"));

                case EnumPlotKind.Quarry:
                case EnumPlotKind.MineHead:
                    return g.StartsWith("rock") || g.StartsWith("stone") || g.Contains("gravel");

                case EnumPlotKind.ClayPit:
                    // Raw clay at the surface, and nothing else. Sand and peat used to
                    // count, which sited clay pits on beaches: a pit with no clay in it is
                    // a potter digging sand for ever. Worldgen lays clay deposits as the
                    // top layer, grass and all (rawclay-*-verysparse), so the surface is
                    // where to look.
                    return g.StartsWith("rawclay-");

                default:
                    return true;
            }
        }

        /// <summary>
        /// How far around the storehouse crate nothing may be sited, so somebody can walk
        /// up to it. One block: a hauler stands beside the crate, not on it.
        /// </summary>
        private const int StorehouseAccess = 1;

        /// <summary>
        /// The gap actually held round the crate, and round the spots it may go to while
        /// it is missing: the step a hauler stands on, or the gap buildings keep from each
        /// other if that is wider. It has to be the same gap the crate's own placement
        /// asks for (<c>StorehouseSpotTaken</c>, which goes through the building sites'
        /// separation), or a house sited one block clear of an arm makes every spot on
        /// that arm refuse the crate.
        /// </summary>
        private static int StorehouseClearance
            => Math.Max(StorehouseAccess, Math.Max(0, FFConfig.Current.Build.SeparationBlocks));

        /// <summary>
        /// How far out from the centre PlaceStorehouse looks, along each of the four
        /// directions. Kept equal to the loop there.
        /// </summary>
        private const int StorehouseReach = 4;

        /// <summary>Keeps plots off the cairn and the storehouse.</summary>
        private static bool CoversAFixture(Village village, int minX, int minZ, int maxX, int maxZ, int housingSite = 0)
        {
            // A storehouse inside the very building being replaced is moved out before the
            // money moves (VillageRegistry.Market), so it does not stand in that upgrade's way.
            bool storehouseMoves = housingSite != 0 && village.StorehouseInSiteId == housingSite;
            if (village.HasMarker
                && village.MarkerX >= minX && village.MarkerX <= maxX
                && village.MarkerZ >= minZ && village.MarkerZ <= maxZ) return true;

            // The crate and a step around it. A house wall flush against the crate left
            // the haulers nowhere to stand.
            if (village.HasStorehouse && !storehouseMoves
                && Overlaps(minX, minZ, maxX, maxZ,
                            village.StorehouseX - StorehouseClearance, village.StorehouseZ - StorehouseClearance,
                            village.StorehouseX + StorehouseClearance, village.StorehouseZ + StorehouseClearance)) return true;

            // **And where they go back.** With a fixture missing, nothing was reserved,
            // siting prefers ground near the centre, and the first house landed on the
            // square. The repair then put the cairn on its roof, or inside it, and the
            // crate in a wall. A missing cairn holds the centre column.
            if (!village.HasMarker
                && village.CentreX >= minX && village.CentreX <= maxX
                && village.CentreZ >= minZ && village.CentreZ <= maxZ) return true;

            // The spots PlaceStorehouse can choose, and the gap round each that its spot
            // test asks of a building (StorehouseClearance on every side, the tips
            // included). It searches straight out along the four directions, not a
            // square, so this is a cross, rather than the nine by nine it used to hold
            // while the crate was missing: the corners of that square were never
            // somewhere the crate could go.
            //
            // Only while the crate is missing. Held always, it left a tier 0 lumberjack
            // four possible woodlot centres in a claim of 24 (a plot within nine blocks
            // of either axis crosses an arm), and still did not keep a crate out of a
            // house that predated it. PlaceStorehouse now refuses any spot inside a
            // building site or a plot itself, which covers both.
            // Nor while it is down for the rebuild of the building now being sited or paid for.
            if (!village.HasStorehouse && !storehouseMoves)
            {
                int cx = village.CentreX, cz = village.CentreZ;
                int side = StorehouseClearance, reach = StorehouseReach + side;
                if (Overlaps(minX, minZ, maxX, maxZ, cx - reach, cz - side, cx + reach, cz + side)) return true;
                if (Overlaps(minX, minZ, maxX, maxZ, cx - side, cz - reach, cx + side, cz + reach)) return true;
            }

            return false;
        }

        /// <summary>Whether two inclusive rectangles share a column.</summary>
        private static bool Overlaps(int aMinX, int aMinZ, int aMaxX, int aMaxZ, int bMinX, int bMinZ, int bMaxX, int bMaxZ)
            => aMinX <= bMaxX && aMaxX >= bMinX && aMinZ <= bMaxZ && aMaxZ >= bMinZ;

        // --- whose ground is this ---------------------------------------------------

        /// <summary>
        /// What a footprint turned out to hold. Built and Natural are kept apart because
        /// they mean different things to whoever reads the log: "everything flat is
        /// somebody's yard" and "everything flat has a berry bush on it" are not the same
        /// complaint, and calling a fruit tree "built" is reporting a reason that is false.
        /// </summary>
        private enum Footprint { Untouched, Unreadable, Natural, Built }

        private enum Column { Clear, Natural, Built }

        /// <summary>
        /// Whether a rectangle of ground is free of anything a person built, every column
        /// of it, and readable. For the building sites, which have the same duty to the
        /// player and until now asked only whether ground was flat and dry.
        /// </summary>
        public bool IsUnbuiltFootprint(int minX, int minZ, int maxX, int maxZ, Village streetsOf = null)
        {
            return CheckFootprint(minX, minZ, maxX, maxZ, minX, minZ, out int _, streetsOf) == Footprint.Untouched;
        }

        /// <summary>
        /// Whether every column of a candidate is ground nobody has built on, and the
        /// ground at (<paramref name="cx"/>, <paramref name="cz"/>) if so.
        ///
        /// **The ground belongs to the player.** Siting used to ask only whether ground was
        /// flat, dry and real, and a player's paved courtyard is the flattest, driest, most
        /// real ground in the claim, so it won: a 20x20 yard thirty blocks from a cairn was
        /// the best field site the village could find, and from then on it believed it
        /// could reshape it. This refuses the candidate outright rather than scoring it
        /// down, because "slightly worse than a hillside" is not the right weight for
        /// "somebody lives here". <see cref="Ground.IsTerrain"/> would not have done it:
        /// cobblestone and stone brick are <c>EnumBlockMaterial.Stone</c>.
        ///
        /// Every column, not the scoring samples. With the shipped config the samples are
        /// three or four blocks apart, which is room for a shed, a chest or a path between
        /// two of them. Every column is several block reads per column of the plot, so
        /// siting runs it only for a candidate that would beat the best so far.
        ///
        /// A column that cannot be read is not called untouched. An unloaded chunk answers
        /// air, and air is exactly what an untouched meadow looks like from above.
        /// </summary>
        private Footprint CheckFootprint(int minX, int minZ, int maxX, int maxZ, int cx, int cz, out int centreY, Village streetsOf = null)
        {
            centreY = -1;
            IBlockAccessor ba = sapi.World.BlockAccessor;
            var probe = new BlockPos(0, 0, 0, 0);
            var at = new BlockPos(0, 0, 0, 0);
            bool natural = false;

            for (int x = minX; x <= maxX; x++)
            {
                for (int z = minZ; z <= maxZ; z++)
                {
                    int y = Ground.SurfaceAt(ba, probe, x, z, GroundSlack);
                    if (y <= 1) return Footprint.Unreadable;

                    if (x == cx && z == cz) centreY = y;

                    // The village's own street, laid by it, is its to build over (D3): a
                    // street from a door runs through the room the house holds to grow.
                    // Only the street block itself is excused: what stands on it is read as
                    // on any other column.
                    if (streetsOf != null && IsStreet(streetsOf, x, z) && IsStreetBlock(ba.GetBlock(at.Set(x, y, z))))
                    {
                        for (int dy = 1; dy <= 2; dy++)
                        {
                            at.Set(x, y + dy, z);
                            Block b = ba.GetBlock(at);
                            Column cover = ReadCover(b, b == null || b.Id == 0 ? null : ba.GetBlockEntity(at));
                            if (cover == Column.Built) return Footprint.Built;
                            if (cover == Column.Natural) natural = true;
                        }
                        continue;
                    }

                    // Built wins over natural wherever it is found, so keep looking past a
                    // berry bush in case there is a cobbled path behind it.
                    Column c = ReadColumn(ba, at, x, y, z);
                    if (c == Column.Built) return Footprint.Built;
                    if (c == Column.Natural) natural = true;

                }
            }

            if (natural) return Footprint.Natural;
            return centreY > 1 ? Footprint.Untouched : Footprint.Unreadable;
        }

        /// <summary>
        /// What one column holds: a natural surface block with nothing in the two blocks
        /// above it but air, water, snow or growing things (Clear); something natural the
        /// village should leave alone (Natural); or something a person made (Built).
        ///
        /// Every exception below is here because the obvious rule refuses something it
        /// must not, and the 0.14.0 review caught exactly this shape of guard refusing
        /// every tilled field because farmland carries a block entity:
        ///
        /// - **Tall grass that an animal has grazed** becomes <c>tallgrass-eaten-*</c>
        ///   with a <c>Transient</c> block entity, and so do harvested reeds and harvested
        ///   resin logs (vanilla <c>tallgrass.json</c>, <c>reedpapyrus.json</c>,
        ///   <c>log-withresin.json</c>). Refusing every block entity would refuse any meadow
        ///   a sheep had walked across. A transient block entity is regrowth bookkeeping.
        /// - **Logs, leaves and bamboo** are refused only when their <c>type</c> variant
        ///   says <c>placed</c>. A tree is <c>log-grown-*</c>; the same wood in a cabin wall
        ///   is <c>log-placed-*</c>.
        /// - **Snow layers, loose stones, sticks** and anything a block can be placed
        ///   straight through (replaceable 6000 or more) are surface litter.
        /// - **Worldgen litter that has no tidy material**: seashells and bony remains
        ///   declare no material and so default to Stone, driftwood is Wood, loose gears are
        ///   Metal, the silver torch cactus is Glass. Named, because their materials say
        ///   nothing true about them.
        /// - **Farmland is Built.** The village's own fields are already excluded by the
        ///   overlap test long before this runs, so farmland here belongs to a player, or
        ///   to a plot the village no longer records, and the two cannot be told apart.
        ///
        /// What this cannot see, and says so: soil a player dug up and put back is the
        /// same block worldgen made, a pit a player dug looks like a dip, and anything
        /// built starting three or more blocks up is out of sight. It catches things built
        /// on the ground, not things moved.
        /// </summary>
        private static Column ReadColumn(IBlockAccessor ba, BlockPos at, int x, int y, int z)
        {
            at.Set(x, y, z);
            Column worst = ReadSurface(ba.GetBlock(at), ba, at);
            if (worst == Column.Built) return worst;

            for (int dy = 1; dy <= 2; dy++)
            {
                at.Set(x, y + dy, z);
                Block b = ba.GetBlock(at);
                Column c = ReadCover(b, b == null || b.Id == 0 ? null : ba.GetBlockEntity(at));
                if (c == Column.Built) return c;
                if (c == Column.Natural) worst = Column.Natural;
            }

            return worst;
        }

        private static Column ReadSurface(Block surface, IBlockAccessor ba, BlockPos at)
        {
            if (surface == null || surface.Code == null) return Column.Built;

            string first = surface.Code.FirstCodePart();

            if (Array.IndexOf(WildSurfaceCodes, first) >= 0)
            {
                return ba.GetBlockEntity(at) == null ? Column.Clear : Column.Built;
            }

            // Ice is water that happens to be frozen. A field on a frozen pond is a field in
            // a pond come spring, and the wet test cannot see water under a lid of ice.
            if (surface.BlockMaterial == EnumBlockMaterial.Ice) return Column.Natural;

            // A termite mound is soil the climb walks up onto, and a meteorite is rock that
            // fell. Neither is anybody's.
            if (Array.IndexOf(NaturalObstacleCodes, first) >= 0) return Column.Natural;

            // Another mod's terrain. Refused, because nobody has read its block list, but
            // not called built, because there is no reason to think it is.
            if (surface.Code.Domain != "game") return Column.Natural;

            return Column.Built;
        }

        private static Column ReadCover(Block b, BlockEntity be)
        {
            if (b == null || b.Id == 0) return Column.Clear;

            // The one variant vanilla uses to say a log, a leaf block or a bamboo stalk was
            // placed by somebody rather than grown.
            if (b.Variant != null && b.Variant.TryGetValue("type", out string type) && type == "placed") return Column.Built;

            string first = b.Code?.FirstCodePart() ?? "";

            if (Array.IndexOf(NaturalLitterCodes, first) >= 0) return Column.Clear;
            if (Array.IndexOf(NaturalObstacleCodes, first) >= 0) return Column.Natural;

            if (be != null && !(be is Vintagestory.GameContent.BlockEntityTransient)) return Column.Built;

            if (b.IsLiquid()) return Column.Clear;
            if (b.BlockMaterial == EnumBlockMaterial.Ice) return Column.Natural;
            if (b.Replaceable >= 6000) return Column.Clear;

            switch (b.BlockMaterial)
            {
                // Snow is not here any more. Layers are cover through Replaceable above,
                // and worldgen lays a full snowblock as the surface, never on top of it,
                // so one standing above the ground was put there by a player: an igloo
                // read as clear ground for a field.
                case EnumBlockMaterial.Leaves:
                    return Column.Clear;

                case EnumBlockMaterial.Plant:
                    // A hay bale is Plant to the engine and a stack of somebody's harvest
                    // to everybody else.
                    return first == "hay" ? Column.Built : Column.Clear;

                case EnumBlockMaterial.Wood:
                    if (Array.IndexOf(GrowingWoodCodes, first) >= 0) return Column.Clear;
                    break;
            }

            return b.Code?.Domain != "game" ? Column.Natural : Column.Built;
        }

        /// <summary>
        /// The first code part of every block worldgen lays down as the ground's own top
        /// block. Read off the vanilla 1.22.7 blocktype files under <c>soil/</c> and
        /// <c>stone/</c>, not remembered.
        ///
        /// Deliberately absent: cobblestone, stone bricks, planks, farmland, packed dirt and
        /// trampled earth, cob, rammed earth, mud brick, peat brick, drystone. Every one is a
        /// thing a person makes. An allow list rather than a deny list, because a guard that
        /// forgets a built block lets the village dig up somebody's floor, while one that
        /// forgets a terrain block only makes the village pick a different spot.
        /// </summary>
        private static readonly string[] WildSurfaceCodes =
        {
            "soil", "forestfloor", "bonysoil", "rawclay", "peat",
            "muddygravel", "sludgygravel", "gravel", "dirtygravel",
            "sand", "sandwavy", "rock", "crackedrock", "ore", "regolith",

            // The polar surface. Worldgen lays one as the top block below -16, and once
            // the ground search stops on it rather than under it, anything not on this
            // list would read every polar site as built on.
            "snowblock"
        };

        /// <summary>The first code parts of wood that grows rather than wood that was put there.</summary>
        private static readonly string[] GrowingWoodCodes =
        {
            "log", "lognarrow", "logsection", "rottenlog", "bamboo", "ferntree"
        };

        /// <summary>
        /// Worldgen litter whose block material says nothing true about it. Checked against
        /// the vanilla blocktype files: seashell and bonyremains declare no material,
        /// flotsam is Wood, loosegears Metal, silvertorchcactus Glass.
        /// </summary>
        private static readonly string[] NaturalLitterCodes =
        {
            "seashell", "bonyremains", "flotsam", "loosegears",
            "silvertorchcactus", "saguarocactus", "barrelcactus"
        };

        /// <summary>
        /// Natural things the village leaves alone rather than plants a field over: wild
        /// berry bushes and fruit trees, which a player wants as much as a village does,
        /// termite mounds and meteorites. Refused, never reported as built. A player's own
        /// planted orchard is the same blocks as a wild one; both are refused, so the
        /// difference does not matter here.
        /// </summary>
        private static readonly string[] NaturalObstacleCodes =
        {
            "fruitingbush", "fruittree", "termitemound", "meteorite"
        };

        /// <summary>
        /// The ground block in this column, or -1 when the world cannot be seen there.
        /// **Not** the free space above it: every call site reads it as the ground itself.
        /// The ground block's own Y, as <see cref="Ground"/> documents.
        ///
        /// This used to be its own walk down from the worldgen height map, a second answer
        /// to the question <see cref="Ground"/> exists to answer once. It differed in three
        /// ways and all three were wrong: it never climbed, so on built-up ground it
        /// answered with the buried surface; its walk ran unbounded to y=1; and when it
        /// found nothing it **fell back to the height map**. Finding nothing is exactly
        /// what an unloaded chunk looks like, because every read there answers air, so an
        /// unloaded lake came back as its dry lakebed and siting could put a house in the
        /// middle of the water. It now asks <see cref="Ground.SurfaceAt"/>, which answers
        /// -1 for "cannot see", and every caller already refuses anything at or below 1.
        ///
        /// The signature is unchanged on purpose: the building sites call it too.
        /// </summary>
        private int GroundAt(int x, int z)
        {
            return Ground.SurfaceAt(sapi.World.BlockAccessor, new BlockPos(x, 0, z, 0), x, z, GroundSlack);
        }

        /// <summary>
        /// How far from the worldgen surface a column's real ground may have moved and
        /// still be found. The old walk was unbounded and ran to bedrock, about 25 times
        /// per candidate over 60 candidates. A terrace or a pit cut deeper than this reads
        /// as "do not know", which refuses the site rather than guessing.
        /// </summary>
        private const int GroundSlack = 32;

        // --- outlines ---------------------------------------------------------------

        /// <summary>Its own highlight slot, so a plot outline and a claim outline coexist.</summary>
        private const int PlotHighlightSlot = 1702;

        private readonly Dictionary<string, long> plotsShownTo = new Dictionary<string, long>();

        /// <summary>
        /// Draws every plot in a village at once, each kind in its own colour. One call
        /// rather than one per plot because a highlight slot is replaced wholesale, so
        /// drawing them one at a time would only ever show the last one.
        /// </summary>
        public void ShowPlots(IServerPlayer player, Village village)
        {
            if (player == null || village == null) return;

            var blocks = new List<BlockPos>();
            var colours = new List<int>();

            foreach (VillagePlot plot in village.Plots)
            {
                if (plot.State == EnumPlotState.Abandoned) continue;
                int colour = ColourFor(plot);

                for (int x = plot.MinX; x <= plot.MaxX; x++)
                {
                    AddPlotOutlineBlock(blocks, colours, x, plot.MinZ, plot.Y, colour);
                    AddPlotOutlineBlock(blocks, colours, x, plot.MaxZ, plot.Y, colour);
                }
                for (int z = plot.MinZ + 1; z < plot.MaxZ; z++)
                {
                    AddPlotOutlineBlock(blocks, colours, plot.MinX, z, plot.Y, colour);
                    AddPlotOutlineBlock(blocks, colours, plot.MaxX, z, plot.Y, colour);
                }
            }

            sapi.World.HighlightBlocks(player, PlotHighlightSlot, blocks, colours);
            plotsShownTo[player.PlayerUID] = village.Id;
        }

        public void HidePlots(IServerPlayer player)
        {
            if (player == null) return;
            sapi.World.HighlightBlocks(player, PlotHighlightSlot, new List<BlockPos>());
            plotsShownTo.Remove(player.PlayerUID);
        }

        private void RefreshShownPlots(long villageId)
        {
            Village v = Get(villageId);
            if (v == null) return;

            var watchers = new List<string>();
            foreach (var kv in plotsShownTo) if (kv.Value == villageId) watchers.Add(kv.Key);

            foreach (string uid in watchers)
            {
                if (sapi.World.PlayerByUid(uid) is IServerPlayer p) ShowPlots(p, v);
            }
        }

        private void HidePlotsEverywhere(long villageId)
        {
            var stale = new List<string>();
            foreach (var kv in plotsShownTo) if (kv.Value == villageId) stale.Add(kv.Key);

            foreach (string uid in stale)
            {
                if (sapi.World.PlayerByUid(uid) is IServerPlayer p)
                {
                    sapi.World.HighlightBlocks(p, PlotHighlightSlot, new List<BlockPos>());
                }
                plotsShownTo.Remove(uid);
            }
        }

        private void AddPlotOutlineBlock(List<BlockPos> into, List<int> colours, int x, int z, int plotY, int colour)
        {
            // Cosmetic, so a column that cannot be read is drawn at the plot's recorded
            // floor rather than at -1, which is where "do not know" would put it.
            int y = GroundAt(x, z);
            if (y <= 1) y = plotY;
            into.Add(new BlockPos(x, y, z, 0));
            colours.Add(colour);
        }

        /// <summary>
        /// A colour per kind, so a glance at a village says what its ground is for.
        /// Exhausted plots go grey whatever they were.
        /// </summary>
        private static int ColourFor(VillagePlot plot)
        {
            if (plot.State == EnumPlotState.Exhausted) return ColorUtil.ToRgba(110, 130, 130, 130);

            switch (plot.Kind)
            {
                case EnumPlotKind.Woodlot: return ColorUtil.ToRgba(120, 60, 160, 60);
                case EnumPlotKind.Field: return ColorUtil.ToRgba(120, 70, 200, 220);
                case EnumPlotKind.Pasture: return ColorUtil.ToRgba(120, 90, 210, 140);
                case EnumPlotKind.Quarry: return ColorUtil.ToRgba(120, 160, 160, 170);
                case EnumPlotKind.ClayPit: return ColorUtil.ToRgba(120, 70, 120, 200);
                case EnumPlotKind.MineHead: return ColorUtil.ToRgba(120, 40, 40, 60);
                case EnumPlotKind.Terrace: return ColorUtil.ToRgba(120, 60, 140, 190);
                default: return ColorUtil.ToRgba(120, 200, 200, 200);
            }
        }
    }
}

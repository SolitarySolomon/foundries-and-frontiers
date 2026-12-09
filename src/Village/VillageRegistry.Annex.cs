using System;
using System.Collections.Generic;

namespace FoundriesFrontiers
{
    /// <summary>
    /// E16, claim growth: a village that keeps finding no room for a house or a field takes
    /// in a strip of land round its claim. A few blocks at a time, after a run of days on
    /// which it looked and found nothing, and never past the largest tier's claim: founding
    /// already keeps every two villages far enough apart for that, so grown claims still
    /// cannot meet. Player land claims are untouched by this; every site inside the grown
    /// claim is still tested against them as before.
    /// </summary>
    public partial class VillageRegistry
    {
        /// <summary>Villages that looked for room today and found none, and for what. In memory.</summary>
        private readonly Dictionary<long, string> noRoomToday = new Dictionary<long, string>();

        /// <summary>Called wherever a house or a working plot found nowhere to go.</summary>
        private void NoteNoRoom(Village v, string what)
        {
            if (v == null || !FFConfig.Current.Annex.Enabled) return;
            noRoomToday[v.Id] = what;
        }

        /// <summary>Once a day, at the close: count the run of days with no room, and annex at the end of one.</summary>
        private void ConsiderAnnexing(Village v, bool observed)
        {
            var cfg = FFConfig.Current.Annex;
            // A forced or unobserved day leaves the note for the real one.
            if (!cfg.Enabled || !observed) return;
            noRoomToday.Remove(v.Id, out string what);

            if (what == null) { v.NoRoomStreak = 0; return; }
            v.NoRoomStreak++;
            if (v.NoRoomStreak < Math.Max(1, cfg.DaysBeforeAnnex)) return;
            v.NoRoomStreak = 0;

            int[] byTier = FFConfig.Current.Village.ClaimRadiusByTier;
            if (byTier == null || byTier.Length == 0) return;
            int largest = 0;
            foreach (int r in byTier) largest = Math.Max(largest, r);

            int before = v.ClaimRadius;
            if (before >= largest)
            {
                FFLog.VillageOnChange(v, FFLog.Cat.Plot, "annex", "full",
                    "{0} has no room for {1} and its claim is as large as a claim gets.", v.Name, what);
                return;
            }

            v.ExtraClaimRadius += Math.Max(1, cfg.StepBlocks);
            int after = v.ClaimRadius;
            FFLog.VillageOnChange(v, FFLog.Cat.Plot, "annex", null, "");
            FFLog.Village(v, FFLog.Cat.Plot, "{0} found no room for {1} {2} days running and took in land: its claim now reaches {3} blocks out, from {4}.",
                v.Name, what, cfg.DaysBeforeAnnex, after, before);
        }
    }
}

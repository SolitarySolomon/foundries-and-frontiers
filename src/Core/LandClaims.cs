using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FoundriesFrontiers
{
    /// <summary>What a village wants to do at a position, in the engine's own three kinds.</summary>
    public enum ClaimAccess
    {
        /// <summary>
        /// Break, place, till, harvest, cull, fell, dig. Anything that changes or takes.
        /// The engine's BuildOrBreak. No claim lets everyone do this.
        /// </summary>
        Build,

        /// <summary>
        /// Interact without taking the block away: the engine's Use. A claim with
        /// AllowUseEveryone lets anyone do this.
        /// </summary>
        Use,

        /// <summary>
        /// Open a door or a gate to walk through. The engine's Traverse, which a claim with
        /// AllowTraverseEveryone or AllowUseEveryone grants to everyone.
        /// </summary>
        Traverse
    }

    /// <summary>
    /// The one place that answers "may this village touch this ground", for every job
    /// and every placement. Player land claims are respected by everything the village
    /// does, which was Corey's call for 0.19.0: "claimed land should be respected by all".
    ///
    /// **How 1.22.7 decides, decompiled.** `WorldMap.GetBlockingLandClaimant` is the rule.
    /// A position is inside a claim when one of the claim's `Areas` contains it, and
    /// `Cuboidi.Contains` is max-exclusive on all three axes. For a null player (which is
    /// what a villager is: there is no IPlayer behind it):
    ///  - BuildOrBreak is refused by every claim, whatever its flags;
    ///  - Use is refused unless the claim has `AllowUseEveryone`;
    ///  - Traverse is refused unless it has `AllowTraverseEveryone` or `AllowUseEveryone`.
    /// Traverse is only ever asked for blocks that implement IClaimTraverseable (doors,
    /// gates, trapdoors). **Claims never stop anyone walking**: the engine has no movement
    /// check against them, so the pathfinder does not route round claimed land, and only
    /// the door opener asks for Traverse.
    ///
    /// **The founder's own claims.** A village founded by a player with /ff village
    /// create remembers who did it (`Village.FounderUid`). With
    /// `LandClaims.FounderClaimsOpen` on (the default), a claim that player owns, or
    /// grants them the access asked for by name or through one of their groups, does not
    /// stop that village. A player who claims land round their own village has said the
    /// land is theirs, and the village is theirs too; refusing it would mean claiming
    /// your own village's ground shuts it down. Turn it off and every claim stops every
    /// village. A village founded before 0.19.0 has no founder on record, so every claim
    /// stops it. Server claims (no owner) stop every village.
    ///
    /// **Cost.** Scans ask this for thousands of blocks. The answer is cached per chunk
    /// column (32 by 32): the claim areas that reach into it, usually none, so most asks
    /// are one dictionary lookup that finds an empty array. The cache is rebuilt from
    /// `Claims.All` at most once a second, and `Version` moves only when what the claims
    /// say actually changed (an area, a flag, an owner, a permission), which is what the
    /// registry watches to release plots under new claims.
    ///
    /// Server thread only, like every AI task and the registry.
    /// </summary>
    public static class LandClaims
    {
        private sealed class Area
        {
            public Cuboidi Box;
            public LandClaim Claim;
        }

        private static readonly Area[] None = new Area[0];

        private static List<Area> areas = new List<Area>();
        private static readonly Dictionary<long, Area[]> byColumn = new Dictionary<long, Area[]>();
        private static long refreshedAt = long.MinValue;
        private static long fingerprint;
        private static bool haveFingerprint;

        /// <summary>Founder answers, keyed by claim and founder. Cleared with the snapshot.</summary>
        private static readonly Dictionary<(LandClaim, string, ClaimAccess), bool> founderAnswers =
            new Dictionary<(LandClaim, string, ClaimAccess), bool>();

        private static ICoreServerAPI sapi;

        /// <summary>
        /// Moves whenever the claims change in a way that could change an answer. Zero
        /// until the first look. Never moves backwards.
        /// </summary>
        public static int Version { get; private set; }

        /// <summary>How often the snapshot is checked against the live claims.</summary>
        private const long RefreshMs = 1000;

        internal static void Start(ICoreServerAPI api)
        {
            sapi = api;
            Reset();
        }

        internal static void Stop()
        {
            sapi = null;
            Reset();
        }

        private static void Reset()
        {
            areas = new List<Area>();
            byColumn.Clear();
            founderAnswers.Clear();
            refreshedAt = long.MinValue;
            haveFingerprint = false;
        }

        /// <summary>
        /// Whether this village may do this here. True where no claim reaches, false inside
        /// a claim that refuses a null player this access, unless it is the founder's and
        /// the config lets the founder's village in.
        /// </summary>
        public static bool Allows(Village village, int x, int y, int z, ClaimAccess access = ClaimAccess.Build)
            => BlockingAt(village, x, y, z, access) == null;

        public static bool Allows(Village village, BlockPos pos, ClaimAccess access = ClaimAccess.Build)
            => pos == null || pos.dimension != 0 || BlockingAt(village, pos.X, pos.InternalY, pos.Z, access) == null;

        /// <summary>
        /// Brings the snapshot up to date if it is due and answers the version. For a
        /// watcher that asks nothing else.
        /// </summary>
        public static int Poll()
        {
            Refresh();
            return Version;
        }

        /// <summary>The claim that stops this village here, or null when nothing does.</summary>
        public static LandClaim BlockingAt(Village village, int x, int y, int z, ClaimAccess access = ClaimAccess.Build)
        {
            Area[] here = Column(x >> 5, z >> 5);
            if (here.Length == 0) return null;
            for (int i = 0; i < here.Length; i++)
            {
                Area a = here[i];
                if (!a.Box.Contains(x, y, z)) continue;
                if (Blocks(a.Claim, village, access)) return a.Claim;
            }
            return null;
        }

        /// <summary>
        /// Whether any claim that would stop this village reaches into the rectangle
        /// minX..maxX, minZ..maxZ (inclusive, the way plots and sites store themselves),
        /// at any height.
        ///
        /// Any height, on purpose. A plot is dug, quarried, tilled and walked across from
        /// the sky to the bottom of the shaft, and a building's terracing and canopy
        /// clearing reach above and below its footprint. A claim anywhere in those
        /// columns is a player saying those columns are theirs, and a village that sites
        /// a quarry over a claimed cellar is the bug this exists to stop.
        /// </summary>
        public static bool AreaAllows(Village village, int minX, int minZ, int maxX, int maxZ, ClaimAccess access = ClaimAccess.Build)
            => BlockingInArea(village, minX, minZ, maxX, maxZ, access) == null;

        /// <summary>The first claim that stops this village in the rectangle, or null.</summary>
        public static LandClaim BlockingInArea(Village village, int minX, int minZ, int maxX, int maxZ, ClaimAccess access = ClaimAccess.Build)
        {
            if (maxX < minX || maxZ < minZ) return null;
            for (int cx = minX >> 5; cx <= maxX >> 5; cx++)
            {
                for (int cz = minZ >> 5; cz <= maxZ >> 5; cz++)
                {
                    Area[] here = Column(cx, cz);
                    for (int i = 0; i < here.Length; i++)
                    {
                        Area a = here[i];
                        // Box is max-exclusive, the rectangle max-inclusive.
                        if (a.Box.MaxX <= minX || a.Box.MinX > maxX) continue;
                        if (a.Box.MaxZ <= minZ || a.Box.MinZ > maxZ) continue;
                        if (Blocks(a.Claim, village, access)) return a.Claim;
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// The village a villager belongs to, for the founder exemption, or null for a
        /// non-villager, one with no village, or one whose village has gone. Null is the
        /// strict answer: every claim then stops it.
        /// </summary>
        public static Village VillageOf(Vintagestory.API.Common.Entities.Entity e)
        {
            if (e is not FFVillager v || v.VillageId == 0) return null;
            return e.Api?.ModLoader?.GetModSystem<VillageRegistry>()?.Get(v.VillageId);
        }

        /// <summary>Who to name in a message about this claim.</summary>
        public static string OwnerName(LandClaim claim)
        {
            if (claim == null) return "nobody";
            string name = claim.LastKnownOwnerName;
            return string.IsNullOrWhiteSpace(name) ? "a player" : name;
        }

        /// <summary>
        /// Whether this claim stops this village from this access. The engine's null-player
        /// rule, then the founder exemption.
        /// </summary>
        private static bool Blocks(LandClaim claim, Village village, ClaimAccess access)
        {
            if (claim == null) return false;

            switch (access)
            {
                case ClaimAccess.Use:
                    if (claim.AllowUseEveryone) return false;
                    break;
                case ClaimAccess.Traverse:
                    if (claim.AllowUseEveryone || claim.AllowTraverseEveryone) return false;
                    break;
            }

            return !FounderMay(claim, village, access);
        }

        private static bool FounderMay(LandClaim claim, Village village, ClaimAccess access)
        {
            string founder = village?.FounderUid;
            if (string.IsNullOrEmpty(founder)) return false;
            if (!(FFConfig.Current?.LandClaims?.FounderClaimsOpen ?? false)) return false;

            var key = (claim, founder, access);
            if (founderAnswers.TryGetValue(key, out bool known)) return known;

            bool may = FounderMayUncached(claim, founder, access);
            founderAnswers[key] = may;
            return may;
        }

        /// <summary>
        /// LandClaim.TestPlayerAccess, minus the creative-privilege branch (a villager is
        /// never in creative) and without needing the founder online: their groups come
        /// from the server's stored player data.
        /// </summary>
        private static bool FounderMayUncached(LandClaim claim, string founder, ClaimAccess access)
        {
            if (founder == claim.OwnedByPlayerUid) return true;

            EnumBlockAccessFlags flag = access switch
            {
                ClaimAccess.Use => EnumBlockAccessFlags.Use,
                ClaimAccess.Traverse => EnumBlockAccessFlags.Traverse,
                _ => EnumBlockAccessFlags.BuildOrBreak
            };
            // The engine lets a player granted Use through a door as well (the Traverse
            // branch tests both), so the founder gets the same.
            EnumBlockAccessFlags wanted = access == ClaimAccess.Traverse
                ? EnumBlockAccessFlags.Traverse | EnumBlockAccessFlags.Use
                : flag;

            if (claim.PermittedPlayerUids != null
                && claim.PermittedPlayerUids.TryGetValue(founder, out EnumBlockAccessFlags granted)
                && (granted & wanted) != EnumBlockAccessFlags.None)
            {
                return true;
            }

            ICollection<int> groups = null;
            try
            {
                groups = sapi?.PlayerData?.GetPlayerDataByUid(founder)?.PlayerGroupMemberships?.Keys;
            }
            catch (Exception)
            {
                // Player data the server cannot read is a founder we cannot vouch for.
                groups = null;
            }
            if (groups == null) return false;

            foreach (int group in groups)
            {
                if (claim.OwnedByPlayerGroupUid != 0 && group == claim.OwnedByPlayerGroupUid) return true;
                if (claim.PermittedPlayerGroupIds != null
                    && claim.PermittedPlayerGroupIds.TryGetValue(group, out EnumBlockAccessFlags g)
                    && (g & wanted) != EnumBlockAccessFlags.None)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>The claim areas reaching into one chunk column, cached.</summary>
        private static Area[] Column(int cx, int cz)
        {
            Refresh();
            if (areas.Count == 0) return None;

            long key = ((long)cz << 32) ^ (uint)cx;
            if (byColumn.TryGetValue(key, out Area[] cached)) return cached;

            int minX = cx << 5, minZ = cz << 5;
            int maxX = minX + 32, maxZ = minZ + 32; // exclusive
            List<Area> hit = null;
            foreach (Area a in areas)
            {
                if (a.Box.MaxX <= minX || a.Box.MinX >= maxX) continue;
                if (a.Box.MaxZ <= minZ || a.Box.MinZ >= maxZ) continue;
                (hit ??= new List<Area>()).Add(a);
            }
            Area[] result = hit == null ? None : hit.ToArray();
            byColumn[key] = result;
            return result;
        }

        /// <summary>
        /// Rebuilds the snapshot if a second has passed and the claims say something
        /// different. Copies each area, so a claim edited in place shows up as a change.
        /// </summary>
        private static void Refresh()
        {
            long now = Environment.TickCount64;
            if (haveFingerprint && now - refreshedAt < RefreshMs) return;
            refreshedAt = now;

            List<LandClaim> all = null;
            try { all = sapi?.World?.Claims?.All; }
            catch (Exception) { all = null; }

            // Group memberships are not part of a claim, so the founder's answers are
            // asked again every second whether or not the claims moved.
            founderAnswers.Clear();

            long print = Fingerprint(all);
            if (haveFingerprint && print == fingerprint) return;

            var fresh = new List<Area>();
            if (all != null)
            {
                foreach (LandClaim claim in all)
                {
                    if (claim?.Areas == null) continue;
                    foreach (Cuboidi box in claim.Areas)
                    {
                        if (box == null) continue;
                        fresh.Add(new Area { Box = box.Clone(), Claim = claim });
                    }
                }
            }

            areas = fresh;
            byColumn.Clear();
            founderAnswers.Clear();
            fingerprint = print;
            // The first build counts as a change too, so anything that waits for Version
            // to move before looking at the claims looks once after a load.
            Version++;
            haveFingerprint = true;
        }

        private static long Fingerprint(List<LandClaim> all)
        {
            if (all == null) return 0;
            unchecked
            {
                long h = 1469598103934665603L;
                void Mix(long v) { h = (h ^ v) * 1099511628211L; }

                Mix(all.Count);
                foreach (LandClaim c in all)
                {
                    if (c == null) { Mix(-1); continue; }
                    Mix(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(c));
                    Mix(c.AllowUseEveryone ? 1 : 0);
                    Mix(c.AllowTraverseEveryone ? 2 : 0);
                    Mix(c.OwnedByPlayerUid?.GetHashCode() ?? 0);
                    Mix(c.OwnedByPlayerGroupUid);
                    if (c.PermittedPlayerUids != null)
                    {
                        Mix(c.PermittedPlayerUids.Count);
                        foreach (var kv in c.PermittedPlayerUids) Mix((kv.Key?.GetHashCode() ?? 0) * 31 + (int)kv.Value);
                    }
                    if (c.PermittedPlayerGroupIds != null)
                    {
                        Mix(c.PermittedPlayerGroupIds.Count);
                        foreach (var kv in c.PermittedPlayerGroupIds) Mix(kv.Key * 31L + (int)kv.Value);
                    }
                    if (c.Areas == null) continue;
                    Mix(c.Areas.Count);
                    foreach (Cuboidi b in c.Areas)
                    {
                        if (b == null) { Mix(-2); continue; }
                        Mix(b.MinX); Mix(b.MinY); Mix(b.MinZ);
                        Mix(b.MaxX); Mix(b.MaxY); Mix(b.MaxZ);
                    }
                }
                return h;
            }
        }
    }
}

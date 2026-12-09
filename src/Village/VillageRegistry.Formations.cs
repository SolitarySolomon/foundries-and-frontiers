using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Ground a formation holds for a house it has not built yet, or for its yard (D3a).
    /// Plots and other buildings keep off it; the formation's own houses may use a slot's.
    /// </summary>
    public class FormationReserve
    {
        [JsonProperty] public int AnchorId;
        /// <summary>The slot it is held for, 1 and up, or -1 for the yard.</summary>
        [JsonProperty] public int Slot;
        [JsonProperty] public int MinX, MinZ, MaxX, MaxZ;
    }

    /// <summary>
    /// Formations (BUILD_ORDER D3a): the ways a culture puts houses together, read from
    /// <c>config/formations/</c> by <see cref="FormationCatalogue"/>.
    ///
    /// The first house of one is sited like any other house and then chosen as an anchor:
    /// a formation is picked for its culture and tier, weighed against building detached,
    /// and the ground for the rest of it is held there and then, as long as that ground is
    /// in the claim and clear. Each later house tries the open slots of every formation in
    /// the village before anywhere else, scored well above a random spot, and goes through
    /// every test a house site has to pass. A formation that adds nothing for
    /// <see cref="FFConfig.FormationConfig.HoldDays"/> lets its unbuilt ground go.
    ///
    /// Sides here are worked in world terms: north 0, east 1, south 2, west 3. A building's
    /// front is the side its manifest names (<c>front</c>, north by default) turned by its
    /// rotation, and a formation is drawn in its anchor's frame, so "east" in a file means
    /// to the anchor's right as you face the way it faces.
    /// </summary>
    public partial class VillageRegistry
    {
        private struct Rect
        {
            public int X, Z, W, D;
            public Rect(int x, int z, int w, int d) { X = x; Z = z; W = w; D = d; }
            public int MaxX => X + W - 1;
            public int MaxZ => Z + D - 1;
        }

        /// <summary>A candidate's place in a formation, carried through siting to StartBuild.</summary>
        private sealed class FormationPick
        {
            public VillageBuildSite Anchor;
            public Formation Formation;
            public int Slot;
            public VillageBuildSite Against;   // the house it is built hard against, for a gap of 0
        }

        /// <summary>Set by FindBuildSite: where in a formation the chosen site is, if anywhere.</summary>
        private FormationPick lastFormationPick;

        // --- facing ------------------------------------------------------------------------

        /// <summary>The blueprint side its entrance is on: 0 unless the manifest names another.</summary>
        private static int FrontIndex(BuildingPlan plan)
        {
            int i = FormationCatalogue.SideOf(plan?.Manifest?.Front);
            return i < 0 ? 0 : i;
        }

        private static int Norm(int turn) => ((turn % 360) + 360) % 360;

        /// <summary>
        /// The turn that points this plan's entrance the way a north-fronted building turned
        /// by <paramref name="northTurn"/> would point. Siting works out which way a door
        /// should look as if every door were on the north; a blueprint drawn with its door on
        /// the south was being turned with its back to the street.
        /// </summary>
        private int FrontTurn(BuildingPlan plan, int northTurn)
            => BuildableTurn(plan, Norm(northTurn - FrontIndex(plan) * 90));

        /// <summary>The turn for <paramref name="to"/> that keeps the entrance of <paramref name="from"/> at this turn where it was.</summary>
        private int KeepFacing(BuildingPlan from, BuildingPlan to, int rotation)
            => BuildableTurn(to, Norm(rotation + (FrontIndex(from) - FrontIndex(to)) * 90));

        /// <summary>The world side this building's entrance looks out of.</summary>
        private int FacingOf(VillageBuildSite site, BuildingPlan plan)
            => (FrontIndex(plan) + Norm(site.Rotation) / 90) % 4;

        private static bool IsBlank(BuildingPlan plan, int blueprintSide)
        {
            string[] blank = plan?.Manifest?.BlankSides;
            if (blank == null) return false;
            foreach (string s in blank)
                if (FormationCatalogue.SideOf(s) == blueprintSide) return true;
            return false;
        }

        /// <summary>The blueprint side that ends up on this world side at this turn.</summary>
        private static int BlueprintSide(int worldSide, int rotation) => ((worldSide - Norm(rotation) / 90) % 4 + 4) % 4;

        // --- geometry ----------------------------------------------------------------------

        /// <summary>
        /// A w by d footprint standing on world side <paramref name="ws"/> of <paramref name="r"/>,
        /// <paramref name="gap"/> blocks off it. Lined up on the front edge (the side
        /// <paramref name="front"/> faces) or centred, then slid along the shared side.
        /// </summary>
        private static Rect Against(Rect r, int ws, int gap, int w, int d, int front, bool alignFront, int slide)
        {
            int x, z;
            switch (ws)
            {
                case 0: z = r.Z - gap - d; x = r.X + r.W / 2 - w / 2; break;
                case 1: x = r.X + r.W + gap; z = r.Z + r.D / 2 - d / 2; break;
                case 2: z = r.Z + r.D + gap; x = r.X + r.W / 2 - w / 2; break;
                default: x = r.X - gap - w; z = r.Z + r.D / 2 - d / 2; break;
            }
            bool alongX = ws == 0 || ws == 2;
            if (alignFront)
            {
                if (alongX && front == 3) x = r.X;
                else if (alongX && front == 1) x = r.X + r.W - w;
                else if (!alongX && front == 0) z = r.Z;
                else if (!alongX && front == 2) z = r.Z + r.D - d;
            }
            if (alongX) x += slide; else z += slide;
            return new Rect(x, z, w, d);
        }

        private static Rect RectOf(VillageBuildSite s) => new Rect(s.X, s.Z, Math.Max(1, s.SizeX), Math.Max(1, s.SizeZ));

        /// <summary>The yard in front of an anchor, in world terms.</summary>
        private static Rect YardOf(Rect anchor, int front, Formation f)
        {
            // Width runs along the anchor's front, depth away from it.
            bool frontAlongX = front == 0 || front == 2;
            int w = frontAlongX ? f.YardWidth : f.YardDepth;
            int d = frontAlongX ? f.YardDepth : f.YardWidth;
            return Against(anchor, front, 0, w, d, front, false, 0);
        }

        private static bool Live(VillageBuildSite s)
            => s != null && (s.State == EnumBuildState.Waiting || s.State == EnumBuildState.Building || s.State == EnumBuildState.Done);

        private VillageBuildSite SlotSite(Village v, VillageBuildSite anchor, int slot)
        {
            if (slot == 0) return anchor;
            foreach (VillageBuildSite s in v.BuildSites)
                if (s.FormationAnchor == anchor.Id && s.FormationSlot == slot && Live(s)) return s;
            return null;
        }

        /// <summary>Whether a formation anchored here can still take houses.</summary>
        private bool FormationOpen(VillageBuildSite anchor)
            => Live(anchor) && anchor.FormationAnchor == anchor.Id && !string.IsNullOrEmpty(anchor.Formation)
               && sapi.World.Calendar.TotalDays < anchor.FormationUntil;

        // --- candidates --------------------------------------------------------------------

        /// <summary>
        /// Every open slot this plan could fill, as footprints for FindBuildSite to test. A
        /// house on a yard is tried along the whole side, middle first, since a yard is
        /// rarely an exact fit for the houses round it.
        /// </summary>
        private IEnumerable<(Rect Where, int Turn, FormationPick Pick, float Bonus)> FormationCandidates(Village v, BuildingPlan plan)
        {
            if (!FFConfig.Current.Formations.Enabled || plan?.Manifest == null || plan.Manifest.Need != EnumBuildingNeed.Housing) yield break;
            float bonus = FFConfig.Current.Formations.JoinBonus;

            foreach (VillageBuildSite anchor in v.BuildSites.ToArray())
            {
                if (!FormationOpen(anchor)) continue;
                Formation f = FormationCatalogue.Get(anchor.Formation);
                BuildingPlan ap = Buildings?.Get(anchor.PlanCode);
                if (f == null || ap == null) continue;
                int fA = FacingOf(anchor, ap);

                for (int i = 0; i < f.Slots.Length; i++)
                {
                    int slot = i + 1;
                    if (SlotSite(v, anchor, slot) != null) continue;
                    FormationSlot fs = f.Slots[i];
                    int ws = (fs.SideIndex + fA) % 4;

                    Rect from;
                    VillageBuildSite refSite = null;
                    int facing;
                    if (fs.FromIndex < 0)
                    {
                        from = YardOf(RectOf(anchor), fA, f);
                        facing = (ws + 2) % 4;      // looking into the yard
                    }
                    else
                    {
                        refSite = SlotSite(v, anchor, fs.FromIndex);
                        if (refSite == null) continue;  // built from a house that is not there yet
                        from = RectOf(refSite);
                        facing = (fA + fs.Quarter) % 4;
                    }

                    int turn = Norm((facing - FrontIndex(plan)) * 90);
                    if (BuildableTurn(plan, turn) != turn) continue;

                    if (fs.Gap == 0 && refSite != null)
                    {
                        BuildingPlan rp = Buildings?.Get(refSite.PlanCode);
                        if (!IsBlank(rp, BlueprintSide(ws, refSite.Rotation))) continue;
                        if (!IsBlank(plan, BlueprintSide((ws + 2) % 4, turn))) continue;
                    }

                    int w = Math.Max(1, plan.SizeXFor(sapi.World, turn));
                    int d = Math.Max(1, plan.SizeZFor(sapi.World, turn));
                    var pick = new FormationPick { Anchor = anchor, Formation = f, Slot = slot, Against = fs.Gap == 0 ? refSite : null };

                    if (fs.FromIndex < 0)
                    {
                        bool alongX = ws == 0 || ws == 2;
                        int side = alongX ? from.W : from.D, len = alongX ? w : d;
                        int reach = (side + len) / 2;
                        for (int k = 0; k <= reach; k++)
                        {
                            yield return (Against(from, ws, 0, w, d, fA, false, k), turn, pick, bonus - k * 0.5f);
                            if (k > 0) yield return (Against(from, ws, 0, w, d, fA, false, -k), turn, pick, bonus - k * 0.5f);
                        }
                    }
                    else
                    {
                        yield return (Against(from, ws, fs.Gap, w, d, fA, fs.AlignFront, 0), turn, pick, bonus);
                    }
                }
            }
        }

        // --- reserves ----------------------------------------------------------------------

        /// <summary>
        /// Whether a box touches ground a formation holds. A slot of <paramref name="ownAnchor"/>
        /// is no obstacle to that formation's own houses; its yard is, to everyone.
        /// </summary>
        private bool InFormationReserve(Village v, int minX, int minZ, int maxX, int maxZ, int ownAnchor = 0, int ownSlot = 0)
        {
            if (v?.FormationReserves == null || v.FormationReserves.Count == 0) return false;
            foreach (FormationReserve r in v.FormationReserves)
            {
                if (r.AnchorId == ownAnchor && r.Slot == ownSlot && r.Slot > 0) continue;
                if (maxX < r.MinX || minX > r.MaxX || maxZ < r.MinZ || minZ > r.MaxZ) continue;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Whether a house of a formation comes within the build separation of one of the
        /// formation's own houses, other than the one it is built against.
        /// </summary>
        private bool TooCloseToFormation(Village v, int x, int z, int w, int d, int anchorId, VillageBuildSite partner)
        {
            int sep = FFConfig.Current.Build.SeparationBlocks;
            foreach (VillageBuildSite s in v.BuildSites)
            {
                if (s.FormationAnchor != anchorId || ReferenceEquals(s, partner)) continue;
                if (!Live(s) && !(s.State == EnumBuildState.Abandoned && Math.Max(s.Placed, s.PlacedBeforeRestart) > 0)) continue;
                int sx1 = s.X + Math.Max(1, s.SizeX) - 1 + sep, sz1 = s.Z + Math.Max(1, s.SizeZ) - 1 + sep;
                if (x + w - 1 < s.X - sep || x > sx1 || z + d - 1 < s.Z - sep || z > sz1) continue;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Whether this house stands wall to wall with another (D3a): it names a live house
        /// it was built against, or a live house names it. Asked instead of JoinedTo alone,
        /// which holds one neighbour where a middle house in a row has two.
        /// </summary>
        private bool IsJoined(Village v, VillageBuildSite s)
        {
            if (s == null) return false;
            if (s.JoinedTo != 0 && Live(SiteById(v, s.JoinedTo))) return true;
            foreach (VillageBuildSite o in v.BuildSites)
                if (o.JoinedTo == s.Id && !ReferenceEquals(o, s) && Live(o)) return true;
            return false;
        }

        /// <summary>A house given up before a block was laid: whoever pointed at it is pointed at another neighbour, or none.</summary>
        private void ReleaseJoin(Village v, VillageBuildSite site)
        {
            foreach (VillageBuildSite o in v.BuildSites)
            {
                if (ReferenceEquals(o, site) || o.JoinedTo != site.Id) continue;
                o.JoinedTo = 0;
                foreach (VillageBuildSite n in v.BuildSites)
                    if (!ReferenceEquals(n, site) && n.JoinedTo == o.Id && Live(n)) { o.JoinedTo = n.Id; break; }
            }
            site.JoinedTo = 0;
        }

        /// <summary>Whether the cheap siting tests pass for a box: inside the claim, clear of plots, sites, fixtures and claims.</summary>
        private bool GroundFreeForFormation(Village v, Rect r, VillageBuildSite anchor)
        {
            int reach = v.ClaimRadius - FFConfig.Current.Plots.ClaimEdgeMarginBlocks;
            if (Math.Abs(r.X - v.CentreX) > reach || Math.Abs(r.MaxX - v.CentreX) > reach
                || Math.Abs(r.Z - v.CentreZ) > reach || Math.Abs(r.MaxZ - v.CentreZ) > reach) return false;
            if (Overlapping(v, r.X, r.Z, r.MaxX, r.MaxZ) != null) return false;
            if (OverlapsASite(v, r.X, r.Z, r.W, r.D, except: anchor)) return false;
            if (OverlapsASiteOf(v, r.X, r.Z, r.W, r.D, margin: 0, reserve: false)) return false;
            if (CoversAFixture(v, r.X, r.Z, r.MaxX, r.MaxZ)) return false;
            if (!LandClaims.AreaAllows(v, r.X, r.Z, r.MaxX, r.MaxZ)) return false;
            if (InHousingReserve(v, r.X, r.Z, r.MaxX, r.MaxZ)) return false;
            if (InFormationReserve(v, r.X, r.Z, r.MaxX, r.MaxZ)) return false;
            return true;
        }

        // --- anchoring and filling -----------------------------------------------------------

        /// <summary>
        /// A house just sited on its own: perhaps the first of a formation. Picks one by
        /// weight against building detached, among those whose ground is free, and holds it.
        /// </summary>
        private void MaybeAnchorFormation(Village v, VillageBuildSite site, BuildingPlan plan)
        {
            var cfg = FFConfig.Current.Formations;
            if (!cfg.Enabled || plan?.Manifest?.Need != EnumBuildingNeed.Housing) return;

            // One formation going at a time: a new one is started only once every open one
            // is full or has let its ground go, so yards do not eat the claim.
            foreach (VillageBuildSite a in v.BuildSites)
            {
                if (!FormationOpen(a)) continue;
                Formation of = FormationCatalogue.Get(a.Formation);
                if (of == null) continue;
                for (int i = 1; i <= of.Slots.Length; i++)
                    if (SlotSite(v, a, i) == null && v.FormationReserves.Exists(r => r.AnchorId == a.Id && r.Slot == i)) return;
            }

            var options = new List<(Formation F, List<FormationReserve> Held)>();
            var weights = new List<float>();
            foreach (Formation f in FormationCatalogue.All)
            {
                if (!f.UsedBy(v.CultureCode) || v.Tier < f.MinTier || v.Tier > f.MaxTier || !(f.Weight > 0)) continue;
                List<FormationReserve> held = PlanFormationGround(v, site, plan, f);
                if (held == null) continue;
                options.Add((f, held));
                weights.Add(f.Weight);
            }
            if (options.Count == 0) return;

            float total = FormationCatalogue.DetachedWeight;
            foreach (float w in weights) total += w;
            if (!(total > 0)) return;
            double roll = sapi.World.Rand.NextDouble() * total;
            if (roll < FormationCatalogue.DetachedWeight) return;
            roll -= FormationCatalogue.DetachedWeight;
            int pickIx = options.Count - 1;
            for (int i = 0; i < options.Count; i++)
            {
                if (roll < weights[i]) { pickIx = i; break; }
                roll -= weights[i];
            }

            var (formation, ground) = options[pickIx];
            site.Formation = formation.Code;
            site.FormationAnchor = site.Id;
            site.FormationSlot = 0;
            site.FormationUntil = sapi.World.Calendar.TotalDays + Math.Max(1f, cfg.HoldDays);
            v.FormationReserves.AddRange(ground);
            FFLog.Village(v, FFLog.Cat.Build, "{0} starts a {1} with its {2} (#{3}), holding ground for {4} more house(s){5}.",
                v.Name, string.IsNullOrEmpty(formation.Name) ? formation.Code : formation.Name, plan.Name, site.Id,
                ground.FindAll(r => r.Slot > 0).Count, formation.HasYard ? " and a yard" : "");
        }

        /// <summary>
        /// The ground a formation round this anchor would hold, worked out with the anchor's
        /// own size standing in for houses not yet chosen. Null if its yard is not free, or no
        /// slot's ground is. A slot whose ground is taken is simply not held.
        /// </summary>
        private List<FormationReserve> PlanFormationGround(Village v, VillageBuildSite anchor, BuildingPlan plan, Formation f)
        {
            int fA = FacingOf(anchor, plan);
            Rect a = RectOf(anchor);
            var held = new List<FormationReserve>();
            var rects = new Rect?[f.Slots.Length + 1];
            var turns = new int[f.Slots.Length + 1];
            rects[0] = a;
            turns[0] = anchor.Rotation;

            Rect? yard = null;
            if (f.HasYard)
            {
                yard = YardOf(a, fA, f);
                if (!GroundFreeForFormation(v, yard.Value, anchor)) return null;
                held.Add(Reserve(anchor.Id, -1, yard.Value));
            }

            int slotsHeld = 0;
            for (int i = 0; i < f.Slots.Length; i++)
            {
                FormationSlot fs = f.Slots[i];
                int ws = (fs.SideIndex + fA) % 4;
                Rect? from = fs.FromIndex < 0 ? yard : rects[fs.FromIndex];
                if (from == null) continue;
                int facing = fs.FromIndex < 0 ? (ws + 2) % 4 : (fA + fs.Quarter) % 4;
                int turn = Norm((facing - FrontIndex(plan)) * 90);
                if (BuildableTurn(plan, turn) != turn) continue;

                // A wall-to-wall slot off the anchor needs the anchor's wall to be blank, or
                // the formation could never grow that way.
                if (fs.Gap == 0 && fs.FromIndex >= 0)
                {
                    if (!IsBlank(plan, BlueprintSide(ws, turns[fs.FromIndex]))) continue;
                    if (!IsBlank(plan, BlueprintSide((ws + 2) % 4, turn))) continue;
                }

                int w = Math.Max(1, plan.SizeXFor(sapi.World, turn));
                int d = Math.Max(1, plan.SizeZFor(sapi.World, turn));
                Rect r = Against(from.Value, ws, fs.FromIndex < 0 ? 0 : fs.Gap, w, d, fA, fs.FromIndex >= 0 && fs.AlignFront, 0);
                bool clash = false;
                foreach (FormationReserve h in held)
                    if (!(r.MaxX < h.MinX || r.X > h.MaxX || r.MaxZ < h.MinZ || r.Z > h.MaxZ)) { clash = true; break; }
                if (clash || !GroundFreeForFormation(v, r, anchor)) continue;
                rects[i + 1] = r;
                turns[i + 1] = turn;
                held.Add(Reserve(anchor.Id, i + 1, r));
                slotsHeld++;
            }
            return slotsHeld > 0 ? held : null;
        }

        private static FormationReserve Reserve(int anchor, int slot, Rect r)
            => new FormationReserve { AnchorId = anchor, Slot = slot, MinX = r.X, MinZ = r.Z, MaxX = r.MaxX, MaxZ = r.MaxZ };

        /// <summary>A house sited into a slot: it takes the slot's place, and the formation is given more time.</summary>
        private void FillFormationSlot(Village v, VillageBuildSite site, BuildingPlan plan, FormationPick pick)
        {
            site.Formation = pick.Anchor.Formation;
            site.FormationAnchor = pick.Anchor.Id;
            site.FormationSlot = pick.Slot;
            v.FormationReserves.RemoveAll(r => r.AnchorId == pick.Anchor.Id && r.Slot == pick.Slot);
            pick.Anchor.FormationUntil = sapi.World.Calendar.TotalDays + Math.Max(1f, FFConfig.Current.Formations.HoldDays);

            string how;
            if (pick.Against != null)
            {
                // Wall to wall: neither is ever upgraded, since an upgrade grows on every side.
                site.JoinedTo = pick.Against.Id;
                if (pick.Against.JoinedTo == 0) pick.Against.JoinedTo = site.Id;
                how = "against the blank wall of its " + pick.Against.PlanCode + " (#" + pick.Against.Id + ")";
            }
            else how = "facing in";
            FFLog.Village(v, FFLog.Cat.Build, "{0} adds its {1} to the {2} at #{3}, {4}.",
                v.Name, plan.Name, string.IsNullOrEmpty(pick.Formation.Name) ? pick.Formation.Code : pick.Formation.Name, pick.Anchor.Id, how);
        }

        /// <summary>
        /// A site given up before a block was laid. An anchor takes its formation with it; a
        /// slot is open again.
        /// </summary>
        private void ReleaseFormation(Village v, VillageBuildSite site)
        {
            if (site.FormationAnchor == 0) return;
            if (site.FormationAnchor == site.Id)
            {
                v.FormationReserves.RemoveAll(r => r.AnchorId == site.Id);
                site.FormationUntil = 0;
                // Its houses stand on their own from now on.
                foreach (VillageBuildSite s in v.BuildSites)
                {
                    if (ReferenceEquals(s, site) || s.FormationAnchor != site.Id) continue;
                    s.FormationAnchor = 0;
                    s.FormationSlot = 0;
                    s.Formation = null;
                }
            }
            site.FormationAnchor = 0;
            site.FormationSlot = 0;
            site.Formation = null;
        }

        /// <summary>An upgrade takes the place of the building it replaces in its formation.</summary>
        private void PassOnFormation(Village v, VillageBuildSite old, VillageBuildSite next)
        {
            if (old.FormationAnchor == 0) return;
            next.Formation = old.Formation;
            next.FormationSlot = old.FormationSlot;
            if (old.FormationAnchor == old.Id)
            {
                next.FormationAnchor = next.Id;
                next.FormationUntil = old.FormationUntil;
                foreach (VillageBuildSite s in v.BuildSites)
                    if (s.FormationAnchor == old.Id && !ReferenceEquals(s, old)) s.FormationAnchor = next.Id;
                foreach (FormationReserve r in v.FormationReserves)
                    if (r.AnchorId == old.Id) r.AnchorId = next.Id;
            }
            else next.FormationAnchor = old.FormationAnchor;
        }

        /// <summary>An upgrade given up before it was built: the old building takes its place in the formation back.</summary>
        private void TakeBackFormation(Village v, VillageBuildSite next, VillageBuildSite old)
        {
            if (next.FormationAnchor == 0) return;
            if (next.FormationAnchor == next.Id)
            {
                old.FormationAnchor = old.Id;
                old.FormationUntil = next.FormationUntil;
                foreach (VillageBuildSite s in v.BuildSites)
                    if (s.FormationAnchor == next.Id && !ReferenceEquals(s, next)) s.FormationAnchor = old.Id;
                foreach (FormationReserve r in v.FormationReserves)
                    if (r.AnchorId == next.Id) r.AnchorId = old.Id;
            }
            else old.FormationAnchor = next.FormationAnchor;
            old.Formation = next.Formation;
            old.FormationSlot = next.FormationSlot;
            next.FormationAnchor = 0;
            next.FormationSlot = 0;
            next.Formation = null;
        }

        /// <summary>Once a day: a formation that has added nothing for long enough lets its unbuilt ground go.</summary>
        private void ExpireFormations(Village v)
        {
            if (v?.FormationReserves == null || v.FormationReserves.Count == 0) return;
            double now = sapi.World.Calendar.TotalDays;
            var dead = new HashSet<int>();
            foreach (FormationReserve r in v.FormationReserves)
            {
                VillageBuildSite anchor = SiteById(v, r.AnchorId);
                if (anchor == null || !Live(anchor) || anchor.FormationAnchor != anchor.Id) { dead.Add(r.AnchorId); continue; }
                if (now >= anchor.FormationUntil) dead.Add(r.AnchorId);
            }
            if (dead.Count == 0) return;
            foreach (int id in dead)
            {
                VillageBuildSite anchor = SiteById(v, id);
                bool anyBuilt = false;
                if (anchor != null && Live(anchor))
                    foreach (VillageBuildSite s in v.BuildSites)
                        if (s.FormationAnchor == id && s.FormationSlot > 0 && Live(s)) { anyBuilt = true; break; }
                // The yard of a formation that got going stays a yard; the rest goes.
                int before = v.FormationReserves.Count;
                v.FormationReserves.RemoveAll(r => r.AnchorId == id && (r.Slot > 0 || !anyBuilt));
                if (v.FormationReserves.Count != before)
                    FFLog.Village(v, FFLog.Cat.Build, "{0} lets go of the unbuilt ground of its {1} at #{2}.",
                        v.Name, anchor?.Formation ?? "formation", id);
            }
        }

        /// <summary>One line per formation for /ff village info.</summary>
        public string DescribeFormations(Village v)
        {
            var sb = new StringBuilder();
            int n = 0;
            foreach (VillageBuildSite anchor in v.BuildSites)
            {
                if (anchor.FormationAnchor != anchor.Id || !Live(anchor)) continue;
                Formation f = FormationCatalogue.Get(anchor.Formation);
                int built = 1;
                foreach (VillageBuildSite s in v.BuildSites)
                    if (s.FormationAnchor == anchor.Id && s.FormationSlot > 0 && Live(s)) built++;
                if (n++ > 0) sb.Append("; ");
                sb.Append((f?.Code ?? anchor.Formation) + " #" + anchor.Id + " " + built + "/" + ((f?.Slots.Length ?? 0) + 1)
                          + (FormationOpen(anchor) ? "" : " (closed)"));
            }
            return n == 0 ? "none" : sb.ToString();
        }
    }
}

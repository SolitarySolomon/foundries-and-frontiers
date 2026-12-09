using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Vintagestory.API.Common;

namespace FoundriesFrontiers
{
    /// <summary>
    /// One way a culture puts houses together (BUILD_ORDER D3a), read from
    /// <c>config/formations/</c>, one file each, so a mod can add one by shipping a file.
    ///
    /// The first house of a formation is its anchor, sited like any house. Each slot after it
    /// says where the next house goes, measured from a house already in the formation or
    /// from the yard in front of the anchor:
    ///
    /// - <c>from</c>: "0" for the anchor, "1" for the first slot and so on, or "yard".
    /// - <c>side</c>: which side of that house (in the anchor's own north-up frame) or of the
    ///   yard the new house stands on.
    /// - <c>gap</c>: blocks between them. Zero means wall to wall, and then both walls must be
    ///   blank in their manifests; otherwise it must be at least the build separation.
    /// - <c>turn</c>: quarter turns clockwise from the anchor's facing, in degrees. A house on
    ///   the yard ignores it and faces the yard.
    /// - <c>align</c>: "front" lines up the front walls, "centre" the middles.
    /// </summary>
    public class Formation
    {
        [JsonProperty] public string Code = "";
        [JsonProperty] public string Name = "";
        [JsonProperty] public string[] Cultures = Array.Empty<string>();

        /// <summary>How often it is chosen against the others and against <see cref="FormationCatalogue.DetachedWeight"/>.</summary>
        [JsonProperty] public float Weight = 1f;

        /// <summary>Lowest and highest village tier that starts one. An open one is still filled after.</summary>
        [JsonProperty] public int MinTier;
        [JsonProperty] public int MaxTier = 99;

        /// <summary>The open ground in front of the anchor, for formations that face inward. Zero for none.</summary>
        [JsonProperty] public int YardWidth;
        [JsonProperty] public int YardDepth;

        [JsonProperty] public FormationSlot[] Slots = Array.Empty<FormationSlot>();

        [JsonIgnore] public bool HasYard => YardWidth > 0 && YardDepth > 0;

        public bool UsedBy(string culture)
        {
            if (Cultures == null || Cultures.Length == 0) return true;
            foreach (string c in Cultures)
                if (string.Equals(c, culture, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }

    public class FormationSlot
    {
        [JsonProperty] public string From = "0";
        [JsonProperty] public string Side = "east";
        [JsonProperty] public int Gap;
        [JsonProperty] public int Turn;
        [JsonProperty] public string Align = "front";

        /// <summary>The slot this one is measured from: 0 the anchor, -1 the yard.</summary>
        [JsonIgnore] public int FromIndex;
        /// <summary>North 0, east 1, south 2, west 3, in the anchor's frame.</summary>
        [JsonIgnore] public int SideIndex;
        [JsonIgnore] public int Quarter;
        [JsonIgnore] public bool AlignFront;
    }

    public static class FormationCatalogue
    {
        private static readonly Dictionary<string, Formation> byCode = new Dictionary<string, Formation>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The weight of building a house on its own, against the formations' weights.</summary>
        public static float DetachedWeight { get; private set; } = 2f;

        public static IEnumerable<Formation> All => byCode.Values;

        public static Formation Get(string code)
            => code != null && byCode.TryGetValue(code, out Formation f) ? f : null;

        public static void Load(ICoreAPI api)
        {
            byCode.Clear();
            DetachedWeight = 2f;

            // Trailing slash: GetMany prefix-matches with no path boundary.
            List<IAsset> all = api.Assets.GetMany("config/formations/", FoundriesFrontiersMod.ModId);
            if (all == null) return;

            foreach (IAsset asset in all)
            {
                string file = asset?.Name;
                if (file == null || !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || file.StartsWith("_")) continue;
                string code = file.Substring(0, file.Length - 5);

                Formation f;
                try { f = JsonConvert.DeserializeObject<Formation>(asset.ToText()); }
                catch (Exception e)
                {
                    api.Logger.Warning("[F&F] config/formations/{0} would not parse ({1}). Skipped.", file, e.Message);
                    continue;
                }
                if (f == null) continue;
                if (!string.IsNullOrWhiteSpace(f.Code)) code = f.Code.Trim();
                f.Code = code;
                f.Cultures ??= Array.Empty<string>();
                f.Slots ??= Array.Empty<FormationSlot>();
                if (!float.IsFinite(f.Weight) || f.Weight < 0) f.Weight = 0;
                f.YardWidth = Math.Max(0, f.YardWidth);
                f.YardDepth = Math.Max(0, f.YardDepth);

                // "detached" is the weight of no formation at all, against every culture's
                // formations alike; its cultures field is not read.
                if (code.Equals("detached", StringComparison.OrdinalIgnoreCase))
                {
                    DetachedWeight = f.Weight;
                    continue;
                }

                string why = Validate(f);
                if (why != null)
                {
                    api.Logger.Warning("[F&F] config/formations/{0}: {1}. Skipped.", file, why);
                    continue;
                }
                if (byCode.ContainsKey(code))
                {
                    api.Logger.Warning("[F&F] More than one formation calls itself '{0}'. Keeping the first.", code);
                    continue;
                }
                byCode[code] = f;
            }
            api.Logger.Notification("[F&F] {0} formation(s) loaded, detached weight {1}.", byCode.Count, DetachedWeight);
        }

        private static string Validate(Formation f)
        {
            if (f.Slots.Length == 0) return "it has no slots";
            int separation = FFConfig.Current?.Build?.SeparationBlocks ?? 2;
            for (int i = 0; i < f.Slots.Length; i++)
            {
                FormationSlot s = f.Slots[i];
                if (s == null) return "slot " + (i + 1) + " is empty";
                string from = (s.From ?? "0").Trim().ToLowerInvariant();
                if (from == "yard")
                {
                    if (!f.HasYard) return "slot " + (i + 1) + " stands on the yard but the formation has no yardWidth and yardDepth";
                    s.FromIndex = -1;
                }
                else if (int.TryParse(from, out int k) && k >= 0 && k <= i) s.FromIndex = k;
                else return "slot " + (i + 1) + " is measured from '" + s.From + "', which must be \"yard\" or an earlier slot (0 is the anchor)";

                s.SideIndex = SideOf(s.Side);
                if (s.SideIndex < 0) return "slot " + (i + 1) + " side '" + s.Side + "' is not north, east, south or west";
                if (s.FromIndex == -1 && s.SideIndex == 2) return "slot " + (i + 1) + " stands on the yard's south side, which is the anchor";
                if (s.Gap < 0) return "slot " + (i + 1) + " has a negative gap";
                if (s.Gap > 0 && s.Gap < separation) return "slot " + (i + 1) + " has a gap of " + s.Gap + ", less than the build separation of " + separation + ", so no house could ever stand there";
                if (s.FromIndex == -1 && s.Gap != 0) return "slot " + (i + 1) + " stands on the yard, which has no gap; size the yard instead";
                if (((s.Turn % 90) + 90) % 90 != 0) return "slot " + (i + 1) + " turn " + s.Turn + " is not a quarter turn";
                s.Quarter = ((s.Turn / 90) % 4 + 4) % 4;
                s.AlignFront = !string.Equals((s.Align ?? "front").Trim(), "centre", StringComparison.OrdinalIgnoreCase)
                            && !string.Equals((s.Align ?? "front").Trim(), "center", StringComparison.OrdinalIgnoreCase);
            }
            return null;
        }

        public static int SideOf(string side)
        {
            switch ((side ?? "").Trim().ToLowerInvariant())
            {
                case "north": return 0;
                case "east": return 1;
                case "south": return 2;
                case "west": return 3;
                default: return -1;
            }
        }
    }

    /// <summary>Loads <see cref="FormationCatalogue"/> once the assets, and every patch to them, are in.</summary>
    public class FormationSystem : ModSystem
    {
        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

        // FFConfig is read in Start, before any AssetsFinalize, so the separation gaps are checked against is in.
        public override double ExecuteOrder() => 0.26;

        public override void AssetsFinalize(ICoreAPI api)
        {
            base.AssetsFinalize(api);
            FormationCatalogue.Load(api);
        }
    }
}

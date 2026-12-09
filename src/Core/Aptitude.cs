using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Vintagestory.API.Common;

namespace FoundriesFrontiers
{
    /// <summary>
    /// How well somebody trained in one trade works at another (BUILD_ORDER D6), read from
    /// <c>config/aptitude.json</c> so another mod can patch it.
    ///
    /// A pair entry ("Smith>Farmer") beats a family, the best shared family beats the
    /// default, and nothing goes below the floor. The answer is a share of a trained
    /// worker's pace and divides the time each piece of work takes. Practice closes the
    /// gap in a straight line over <see cref="DaysToRetrain"/> days, at which point the
    /// village counts the villager as trained in the new trade.
    ///
    /// These numbers are design, not measurement: the game has no notion of a smith being
    /// worse at farming, so there is nothing in it to read. They are in a data file for
    /// exactly that reason.
    /// </summary>
    public static class Aptitude
    {
        public static float Otherwise { get; private set; } = 0.5f;
        public static float Floor { get; private set; } = 0.3f;
        public static float DaysToRetrain { get; private set; } = 14f;

        private static readonly Dictionary<(EnumTrade, EnumTrade), float> pairs = new Dictionary<(EnumTrade, EnumTrade), float>();
        private static readonly List<(float Pace, HashSet<EnumTrade> Trades)> families = new List<(float, HashSet<EnumTrade>)>();

        /// <summary>The untrained share, before practice: 1 for the own trade.</summary>
        public static float Base(EnumTrade trained, EnumTrade working)
        {
            if (trained == working) return 1f;
            if (pairs.TryGetValue((trained, working), out float p)) return Clamp(p);

            float best = -1f;
            foreach (var f in families)
            {
                if (f.Trades.Contains(trained) && f.Trades.Contains(working) && f.Pace > best) best = f.Pace;
            }
            return Clamp(best >= 0 ? best : Otherwise);
        }

        /// <summary>The share after <paramref name="daysInTrade"/> days of practice. Unknown time counts as fully practised.</summary>
        public static float With(EnumTrade trained, EnumTrade working, double daysInTrade)
        {
            float b = Base(trained, working);
            if (b >= 1f || double.IsNaN(daysInTrade) || daysInTrade < 0) return b >= 1f ? 1f : b;
            float t = (float)Math.Min(1.0, daysInTrade / Math.Max(1f, DaysToRetrain));
            return b + (1f - b) * t;
        }

        private static float Clamp(float x)
        {
            if (!float.IsFinite(x)) return Otherwise;
            return Math.Max(Floor, Math.Min(1f, x));
        }

        // --- loading ------------------------------------------------------------------

        private class AptitudeFile
        {
            [JsonProperty("otherwise")] public float? Otherwise { get; set; }
            [JsonProperty("floor")] public float? Floor { get; set; }
            [JsonProperty("daysToRetrain")] public float? DaysToRetrain { get; set; }
            [JsonProperty("families")] public Dictionary<string, FamilyEntry> Families { get; set; }
            [JsonProperty("pairs")] public Dictionary<string, float> Pairs { get; set; }
        }

        private class FamilyEntry
        {
            [JsonProperty("pace")] public float Pace { get; set; }
            [JsonProperty("trades")] public string[] Trades { get; set; }
        }

        private static void UseDefaults()
        {
            Otherwise = 0.5f;
            Floor = 0.3f;
            DaysToRetrain = 14f;
            pairs.Clear();
            families.Clear();
        }

        public static void Load(ICoreAPI api)
        {
            UseDefaults();
            IAsset asset = api.Assets.TryGet(new AssetLocation(FoundriesFrontiersMod.ModId, "config/aptitude.json"));
            if (asset == null)
            {
                api.Logger.Warning("[F&F] config/aptitude.json is missing. Everybody works every trade at {0:0.##} of a trained pace.", Otherwise);
                return;
            }

            AptitudeFile file;
            try { file = JsonConvert.DeserializeObject<AptitudeFile>(asset.ToText()); }
            catch (Exception e)
            {
                api.Logger.Warning("[F&F] config/aptitude.json would not parse ({0}). Everybody works every trade at {1:0.##} of a trained pace.", e.Message, Otherwise);
                return;
            }
            if (file == null) return;

            // The floor first, because the other two are checked against it.
            if (file.Floor is float fl && float.IsFinite(fl)) Floor = Math.Max(0.05f, Math.Min(1f, fl));
            if (file.Otherwise is float o && float.IsFinite(o)) Otherwise = Math.Max(Floor, Math.Min(1f, o));
            if (file.DaysToRetrain is float d && float.IsFinite(d) && d >= 1f) DaysToRetrain = d;

            if (file.Families != null)
            {
                foreach (var kv in file.Families)
                {
                    if (kv.Value?.Trades == null || !float.IsFinite(kv.Value.Pace)) continue;
                    var set = new HashSet<EnumTrade>();
                    foreach (string name in kv.Value.Trades)
                    {
                        if (TryTrade(name, out EnumTrade t)) set.Add(t);
                        else api.Logger.Warning("[F&F] config/aptitude.json family '{0}' names a trade that does not exist: '{1}'. Skipped.", kv.Key, name);
                    }
                    if (set.Count > 1) families.Add((kv.Value.Pace, set));
                }
            }

            if (file.Pairs != null)
            {
                foreach (var kv in file.Pairs)
                {
                    string[] two = (kv.Key ?? "").Split('>');
                    if (two.Length != 2 || !TryTrade(two[0], out EnumTrade from) || !TryTrade(two[1], out EnumTrade to))
                    {
                        api.Logger.Warning("[F&F] config/aptitude.json pair '{0}' is not 'Trade>Trade' with two real trades. Skipped.", kv.Key);
                        continue;
                    }
                    if (float.IsFinite(kv.Value)) pairs[(from, to)] = kv.Value;
                }
            }

            api.Logger.Notification("[F&F] Aptitude: {0} famil(ies), {1} pair(s), {2:0.##} otherwise, retrained in {3:0.#} days.",
                families.Count, pairs.Count, Otherwise, DaysToRetrain);
        }

        /// <summary>A trade by name only; Enum.TryParse also takes numbers and comma lists.</summary>
        public static bool TryTrade(string name, out EnumTrade t)
        {
            t = EnumTrade.Forager;
            if (string.IsNullOrWhiteSpace(name)) return false;
            string w = name.Trim();
            if (!char.IsLetter(w[0]) || w.IndexOf(',') >= 0) return false;
            return Enum.TryParse(w, true, out t) && Enum.IsDefined(typeof(EnumTrade), t);
        }
    }

    /// <summary>Loads <see cref="Aptitude"/> once the assets, and every patch to them, are in.</summary>
    public class AptitudeSystem : ModSystem
    {
        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

        public override double ExecuteOrder() => 0.25;

        public override void AssetsFinalize(ICoreAPI api)
        {
            base.AssetsFinalize(api);
            Aptitude.Load(api);
        }
    }
}

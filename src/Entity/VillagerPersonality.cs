using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Common;

namespace FoundriesFrontiers
{
    /// <summary>How a villager answers being hurt. The one axis that changes behaviour.</summary>
    public enum EnumCourage
    {
        /// <summary>Runs.</summary>
        Timid = 0,

        /// <summary>Stands and swings back.</summary>
        Bold = 1
    }

    /// <summary>
    /// One personality, loaded from config/personalities.json.
    ///
    /// A personality carries both halves of what makes someone feel like a person: how
    /// likely they are to fight rather than run, and how they talk. Keeping them as data
    /// means adding a new one is an edit to a file rather than a change to the mod.
    /// </summary>
    public class Personality
    {
        [JsonProperty] public string Name = "";

        /// <summary>Chance this sort of person stands and fights rather than running.</summary>
        [JsonProperty] public double BoldChance = 0.2;

        /// <summary>
        /// Multiplier on how often they speak unprompted. The spread is deliberately
        /// narrow: a quiet villager is not silent and a warm one is not exhausting.
        /// </summary>
        [JsonProperty] public float TalkFrequency = 1f;

        /// <summary>
        /// Tone suffix for dialogue. A line is looked up as "remark-whiny" first and
        /// falls back to "remark", so a new personality works with the lines that
        /// already exist and can be given its own voice a line at a time.
        /// </summary>
        [JsonProperty] public string Tone = "";

        /// <summary>Relative likelihood of a villager being born this way.</summary>
        [JsonProperty] public double Weight = 1;
    }

    /// <summary>
    /// The personality table.
    ///
    /// Rolled once at spawn and kept for life. Courage is rolled from the personality's
    /// own chance rather than being a separate axis, so "strong" people mostly fight and
    /// "whiny" ones mostly do not, without either being guaranteed. Guards are always
    /// bold whatever they were born as, because that is what being a guard means.
    /// </summary>
    public class PersonalitySystem : ModSystem
    {
        public const string DefaultCode = "even";

        private readonly Dictionary<string, Personality> byCode =
            new Dictionary<string, Personality>(StringComparer.OrdinalIgnoreCase);

        private readonly List<string> codes = new List<string>();
        private double totalWeight;

        public override bool ShouldLoad(EnumAppSide side) => true;

        public override double ExecuteOrder() => 0.26;

        public override void AssetsFinalize(ICoreAPI api)
        {
            base.AssetsFinalize(api);

            IAsset asset = api.Assets.TryGet(
                new AssetLocation(FoundriesFrontiersMod.ModId, "config/personalities.json"));

            if (asset == null)
            {
                api.Logger.Error("[F&F] config/personalities.json missing. Everyone will be the same.");
                return;
            }

            try
            {
                // Parsed loosely first, then typed one at a time.
                //
                // The file carries a "// note" key explaining what the fields mean, and
                // Newtonsoft tried to convert that note's string value into a Personality
                // and threw. The catch below then swallowed it and EVERY personality was
                // lost, so nobody was bold, nobody was timid, and no villager ever used a
                // toned line. It had been failing silently since Phase A.
                var raw = JsonConvert.DeserializeObject<Dictionary<string, JToken>>(asset.ToText());
                var loaded = new Dictionary<string, Personality>();

                foreach (var kv in raw)
                {
                    // Comment keys are documentation. Skipping them by name is what lets a
                    // config file explain itself without breaking itself.
                    if (kv.Key.StartsWith("//")) continue;
                    if (kv.Value == null || kv.Value.Type != JTokenType.Object) continue;

                    Personality one = kv.Value.ToObject<Personality>();
                    if (one != null) loaded[kv.Key] = one;
                }
                foreach (var kv in loaded)
                {
                    kv.Value.Name = string.IsNullOrEmpty(kv.Value.Name) ? kv.Key : kv.Value.Name;
                    byCode[kv.Key] = kv.Value;
                    codes.Add(kv.Key);
                    totalWeight += Math.Max(0, kv.Value.Weight);
                }
                if (codes.Count == 0)
                {
                    // A file that parses to nothing is not a success. This read as one
                    // for the whole of Phase B and C while every villager in the world
                    // quietly fell back to the same hardcoded default.
                    api.Logger.Warning("[F&F] personalities.json parsed but held no personalities.");
                }
                else
                {
                    api.Logger.Notification("[F&F] Loaded {0} personalities: {1}", codes.Count, string.Join(", ", codes));
                }
            }
            catch (Exception e)
            {
                api.Logger.Error("[F&F] personalities.json failed to parse: {0}", e.Message);
            }
        }

        public Personality Get(string code)
        {
            if (code != null && byCode.TryGetValue(code, out Personality p)) return p;
            if (byCode.TryGetValue(DefaultCode, out Personality fallback)) return fallback;
            return new Personality();
        }

        public IReadOnlyList<string> Codes => codes;

        /// <summary>
        /// Whether anything actually loaded. Roll falls back to a hardcoded default when
        /// nothing did, which is the right thing for a villager being born and the wrong
        /// thing to stamp onto a villager who already has one: it would make a broken
        /// config file permanent rather than fixable by correcting the file.
        /// </summary>
        public bool HasAny => codes.Count > 0;

        /// <summary>Picks a personality by weight.</summary>
        public string Roll(Random rand)
        {
            if (codes.Count == 0 || totalWeight <= 0) return DefaultCode;

            double roll = rand.NextDouble() * totalWeight;
            foreach (string code in codes)
            {
                roll -= Math.Max(0, byCode[code].Weight);
                if (roll <= 0) return code;
            }
            return codes[codes.Count - 1];
        }

        /// <summary>
        /// Whether this villager fights when hurt. Guards always do; everyone else rolls
        /// against the chance their personality carries.
        /// </summary>
        public EnumCourage RollCourage(string personalityCode, EnumTrade trade, Random rand)
        {
            if (AlwaysBold(trade)) return EnumCourage.Bold;
            return rand.NextDouble() < Get(personalityCode).BoldChance ? EnumCourage.Bold : EnumCourage.Timid;
        }

        /// <summary>Trades that never run, whatever they were born as.</summary>
        public static bool AlwaysBold(EnumTrade trade)
        {
            switch (trade)
            {
                case EnumTrade.Spearman:
                case EnumTrade.Swordsman:
                case EnumTrade.Archer:
                    return true;
                default:
                    return false;
            }
        }
    }
}

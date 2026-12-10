using System;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Wounds (BUILD_ORDER E14). A hit that leaves a villager below half health wounds
    /// them, and a wound lasts days where the engine's own health comes back in hours. A
    /// wounded villager works slower in proportion, runs from fights once badly hurt, and
    /// heals faster on a day a healer has walked over and tended them. A blow that would
    /// kill may instead leave them on one point of health with a full wound, when a healer
    /// of the village is near: that is what a healer is for in a raid.
    ///
    /// Stored as watched attributes, so a wound travels with the villager through unloads.
    /// </summary>
    public partial class FFVillager
    {
        private const string AttrWound = "ffWound";
        private const string AttrWoundTended = "ffWoundTended";
        private const string AttrWoundHealed = "ffWoundHealed";
        private const string AttrSavedAt = "ffSavedAt";

        /// <summary>How badly hurt, 0 (whole) to 1 (as bad as it gets).</summary>
        public float Wound
        {
            get => WatchedAttributes.GetFloat(AttrWound, 0f);
            set => WatchedAttributes.SetFloat(AttrWound, Math.Max(0f, Math.Min(1f, float.IsFinite(value) ? value : 0f)));
        }

        /// <summary>When a blow that should have killed them last did not, in total days, or -1.</summary>
        private double SavedAt
        {
            get => WatchedAttributes.GetDouble(AttrSavedAt, -1);
            set => WatchedAttributes.SetDouble(AttrSavedAt, value);
        }

        /// <summary>When (total days) a healer last tended this villager's wound, or -1. The tending helps for a day from then.</summary>
        public double WoundTendedDay
        {
            get => WatchedAttributes.GetDouble(AttrWoundTended, -1);
            set => WatchedAttributes.SetDouble(AttrWoundTended, value);
        }

        /// <summary>When healing was last worked out, in total days.</summary>
        private double WoundHealedAt
        {
            get => WatchedAttributes.GetDouble(AttrWoundHealed, -1);
            set => WatchedAttributes.SetDouble(AttrWoundHealed, value);
        }

        /// <summary>Share of a whole villager's pace: 1 unwounded.</summary>
        public float WoundPace
        {
            get
            {
                var cfg = FFConfig.Current.Wounds;
                if (!cfg.Enabled) return 1f;
                return Math.Max(0.1f, 1f - cfg.PaceCut * Wound);
            }
        }

        public bool TooHurtToFight
        {
            get
            {
                var cfg = FFConfig.Current.Wounds;
                return cfg.Enabled && Wound > 0 && Wound >= cfg.FleeAbove;
            }
        }

        private bool woundsHooked;

        /// <summary>On an infirmary bed now (ffconvalesce). Runtime only: an unload ends the stay at the plain rate, the cautious way.</summary>
        public bool Convalescing { get; set; }

        private const string AttrLyingUp = "ffLyingUp";

        /// <summary>
        /// Sent to the infirmary and not yet down to half the threshold. Saved, so a stay cut
        /// short by night or a fight is taken up again next morning rather than abandoned once
        /// the wound is under the threshold that started it.
        /// </summary>
        public bool LyingUp
        {
            get => WatchedAttributes.GetBool(AttrLyingUp, false);
            set => WatchedAttributes.SetBool(AttrLyingUp, value);
        }

        private void HookWounds()
        {
            if (woundsHooked || World?.Side != EnumAppSide.Server) return;
            var health = GetBehavior<EntityBehaviorHealth>();
            if (health == null) return;
            // Armour first, where the engine applies a player's (ModSystemWearableStats hooks
            // onDamaged): after the invulnerability window has refused a hit, and per tick of
            // damage over time rather than once on the whole of it.
            health.onDamaged += (dmg, src) => ArmourReduces(src, dmg);
            health.onDamaged += OnDamagedForWounds;
            woundsHooked = true;
        }

        private float OnDamagedForWounds(float damage, DamageSource source)
        {
            var cfg = FFConfig.Current.Wounds;
            if (!cfg.Enabled || !Alive || source == null || source.Type == EnumDamageType.Heal || !(damage > 0)) return damage;
            var health = GetBehavior<EntityBehaviorHealth>();
            if (health == null || !(health.MaxHealth > 0)) return damage;
            float now = health.Health;
            float max = health.MaxHealth;
            if (!float.IsFinite(now) || !float.IsFinite(max)) return damage;

            HealWoundSoFar();

            if (damage >= now)
            {
                // A blow that would kill. Saved at most once in SaveEveryDays: the wound
                // heals off quickly enough that "once per bad wound" came back every few
                // real seconds, and a villager in a long fight was all but unkillable.
                double sinceSave = World.Calendar.TotalDays - SavedAt;
                if (now > 1f && (SavedAt < 0 || sinceSave < 0 || sinceSave >= cfg.SaveEveryDays))
                {
                    bool healerNear = HealerNear(cfg.HealerReach);
                    float odds = healerNear ? cfg.SavedWithHealer : cfg.SavedWithout;
                    // An infirmary with a herbalist in the village: the odds wherever the blow lands.
                    Village home = Registry?.Get(VillageId);
                    bool infirmary = home != null && cfg.SavedWithInfirmary > odds && Registry.InfirmaryStaffed(home);
                    if (infirmary) odds = cfg.SavedWithInfirmary;
                    if (odds > 0 && World.Rand.NextDouble() < odds)
                    {
                        Wound = 1f;
                        WoundHealedAt = World.Calendar.TotalDays;
                        SavedAt = World.Calendar.TotalDays;
                        Village v = Registry?.Get(VillageId);
                        if (v != null)
                            FFLog.Village(v, FFLog.Cat.People, "{0} of {1} was struck down by {2} but lives{3}.",
                                LogName, v.Name, source.GetCauseEntity()?.Code?.ToShortString() ?? source.Type.ToString().ToLowerInvariant(),
                                infirmary ? ", thanks to the infirmary" : healerNear ? ", with a healer near" : "");
                        return now - 1f;
                    }
                }
                return damage;
            }

            float after = now - damage;
            if (after < cfg.WoundBelow * max)
            {
                float before = Wound;
                Wound = before + damage / max;
                WoundHealedAt = World.Calendar.TotalDays;
                if (before <= 0)
                {
                    Village v = Registry?.Get(VillageId);
                    if (v != null)
                        FFLog.Village(v, FFLog.Cat.People, "{0} of {1} is wounded ({2}).",
                            LogName, v.Name, source.GetCauseEntity()?.Code?.ToShortString() ?? source.Type.ToString().ToLowerInvariant());
                }
            }
            return damage;
        }

        /// <summary>
        /// Takes off what has healed since it was last worked out: a full wound in
        /// <see cref="FFConfig.WoundConfig.DaysToHeal"/> days, faster for the part of that
        /// time that falls on a day a healer tended it.
        /// </summary>
        public void HealWoundSoFar()
        {
            if (World?.Side != EnumAppSide.Server) return;
            double nowDays = World.Calendar.TotalDays;
            double last = WoundHealedAt;
            WoundHealedAt = nowDays;
            float w = Wound;
            if (w <= 0 || last < 0 || nowDays <= last) return;

            var cfg = FFConfig.Current.Wounds;
            double span = Math.Min(nowDays - last, 30);
            double tendedDay = WoundTendedDay;
            // The tended stretch is whatever of this span lies within a day of the tending.
            double tendedFrom = Math.Max(last, tendedDay), tendedTo = Math.Min(nowDays, tendedDay + 1);
            double tended = tendedDay >= 0 && tendedTo > tendedFrom ? tendedTo - tendedFrom : 0;
            double healed = ((span - tended) + tended * cfg.TendedRate) / cfg.DaysToHeal;
            // Lying up in the infirmary (ffconvalesce) since the last reckoning. The task reckons
            // on arriving and on leaving, so the faster rate covers only the time on the bed.
            if (Convalescing) healed *= cfg.InfirmaryRate;
            Wound = (float)Math.Max(0, w - healed);
            if (Wound <= 0)
            {
                Village v = Registry?.Get(VillageId);
                if (v != null) FFLog.Village(v, FFLog.Cat.People, "{0} of {1} has healed.", LogName, v.Name);
            }
        }

        private VillageRegistry Registry => Api?.ModLoader?.GetModSystem<VillageRegistry>();

        private bool HealerNear(int reach)
        {
            VillageRegistry reg = Registry;
            if (reg == null || VillageId == 0 || reach <= 0) return false;
            foreach (FFVillager m in reg.LoadedMembers(VillageId))
            {
                if (m == null || m == this || !m.Alive || m.IsChild || m.Trade != EnumTrade.Healer) continue;
                if (m.Pos.SquareDistanceTo(Pos) <= (double)reach * reach) return true;
            }
            return false;
        }
    }
}

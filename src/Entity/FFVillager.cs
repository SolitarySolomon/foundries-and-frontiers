using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// A Foundries and Frontiers villager.
    ///
    /// Derived from EntityAgent rather than the base game's EntityVillager: we reuse the
    /// seraph model, its animations and its skin-part system by asset path (no art cost)
    /// but keep our own class, so we are not coupled to EntityTradingHumanoid's
    /// assumptions about inventories and dialogue.
    /// </summary>
    public partial class FFVillager : EntityAgent, ITalkUtil, IPathCrowdPolicy
    {
        private const string AttrTrade = "ffTrade";
        private const string AttrVillageId = "ffVillage";
        private const string AttrGivenName = "ffGivenName";
        private const string AttrAppearanceSet = "ffAppearanceSet";
        private const string AttrCulture = "ffCulture";
        private const string AttrPersonality = "ffPersonality";
        private const string AttrChild = "ffChild";
        private const string AttrBornDay = "ffBornDay";
        private const string AttrLeaving = "ffLeaving";
        private const string AttrTradeFixed = "ffTradeFixed";
        private const string AttrTrainedTrade = "ffTrainedTrade";
        private const string AttrTradeSince = "ffTradeSince";
        private const string AttrArrived = "ffArrived";

        /// <summary>
        /// Walked in from outside. Arrives with nothing in hand and takes a tool off the
        /// rack, which the village made from its own stores.
        /// </summary>
        public bool ArrivedFromOutside
        {
            get => WatchedAttributes.GetBool(AttrArrived, false);
            set => WatchedAttributes.SetBool(AttrArrived, value);
        }

        /// <summary>
        /// Placed with a trade by a command, so the village never moves them to another
        /// job. A tester who spawns a potter wants a potter next morning.
        ///
        /// **Missing means fixed.** Everybody saved before the labour allocator existed
        /// was placed by hand, and reading them as movable reassigned a whole test village
        /// one person a day after the update. The village's own newcomers and children are
        /// written false when they are made. /ff village freejobs clears it.
        ///
        /// Fixed means keeps their job. It does not mean stays through a famine: a fixed
        /// villager can still leave a starving village, after everybody who is not.
        /// </summary>
        public bool TradeFixed
        {
            get => WatchedAttributes.GetBool(AttrTradeFixed, true);
            set => WatchedAttributes.SetBool(AttrTradeFixed, value);
        }

        // --- growing up and leaving ------------------------------------------------------

        /// <summary>
        /// Born into the village and not grown yet. A child works no job, carries no tool,
        /// eats less and is drawn smaller. The village's day check grows them up.
        /// </summary>
        public bool IsChild
        {
            get => WatchedAttributes.GetBool(AttrChild, false);
            set => WatchedAttributes.SetBool(AttrChild, value);
        }

        /// <summary>The calendar day this villager was born, or -1 for one who walked in.</summary>
        public double BornDay
        {
            get => WatchedAttributes.GetDouble(AttrBornDay, -1);
            set => WatchedAttributes.SetDouble(AttrBornDay, value);
        }

        /// <summary>
        /// On the way out of a village that could not feed them. Already off its roster;
        /// the depart task walks them off the claim and then takes them out of the world.
        /// </summary>
        public bool IsLeaving
        {
            get => WatchedAttributes.GetBool(AttrLeaving, false);
            set => WatchedAttributes.SetBool(AttrLeaving, value);
        }

        /// <summary>The caravan this villager is away with (E19), or 0. Saved with the entity.</summary>
        public long CaravanId
        {
            get => WatchedAttributes.GetLong("ffCaravan", 0);
            set
            {
                if (value != 0) { WatchedAttributes.SetLong("ffCaravan", value); return; }
                WatchedAttributes.RemoveAttribute("ffCaravan");
                // Off the caravan: off its raft, and the oar back for their own tool.
                LeaveStaleMount();
                if (MountedOn?.Entity?.WatchedAttributes.GetLong("ffCaravanRaft", 0) is long r && r != 0) TryUnmount();
                StowOar();
            }
        }

        /// <summary>Days since birth, or -1 for somebody who was never born here.</summary>
        public double AgeDays
        {
            get
            {
                double born = BornDay;
                if (born < 0 || World?.Calendar == null) return -1;
                return Math.Max(0, World.Calendar.TotalDays - born);
            }
        }

        /// <summary>Whether a child has been a child long enough to grow up.</summary>
        public bool ReadyToGrowUp
        {
            get
            {
                if (!IsChild) return false;
                double age = AgeDays;
                return age < 0 || age >= GrowDays;
            }
        }

        private static float GrowDays => Math.Max(0.01f, FFConfig.Current.Population.ChildGrowDays);

        /// <summary>How big this villager is drawn, from a newborn's size up to an adult's 1.</summary>
        public float GrowthScale
        {
            get
            {
                if (!IsChild) return 1f;
                float start = GameMath.Clamp(FFConfig.Current.Population.ChildStartScale, 0.3f, 1f);
                double age = AgeDays;
                if (age < 0) return 1f;
                float t = (float)GameMath.Clamp(age / GrowDays, 0, 1);
                return start + (1f - start) * t;
            }
        }

        // The type's own sizes, read once from this entity's clone of its properties
        // (both sides clone them per entity: decompiled ServerMain.SpawnEntity_internal and
        // the client's entity spawn), so shrinking one villager never shrinks the rest.
        private float baseClientSize = -1;
        private Vec2f baseCollision;
        private Vec2f baseSelection;
        private double baseEyeHeight = -1;
        private double baseLocalEyeY = -1;
        private float appliedScale = 1f;
        private float scaleAccum = 2f;

        private void CaptureBaseSize()
        {
            if (Properties == null) return;
            if (Properties.Client != null) baseClientSize = Properties.Client.Size;
            baseCollision = Properties.CollisionBoxSize?.Clone();
            // villager.json gives no selection box, and the engine then uses the
            // collision box for it, so that is the size to scale from.
            baseSelection = (Properties.SelectionBoxSize ?? Properties.CollisionBoxSize)?.Clone();
            baseEyeHeight = Properties.EyeHeight;
            baseLocalEyeY = LocalEyePos?.Y ?? -1;
        }

        /// <summary>
        /// Draws and boxes this villager at its growth scale. Checked every couple of
        /// seconds rather than every frame: a child grows over days.
        /// </summary>
        private void ApplyGrowthScale(float dt)
        {
            scaleAccum += dt;
            if (scaleAccum < 2f) return;
            scaleAccum = 0;

            float scale = GrowthScale;

            // Grown up: straight back to full size. The tolerance below could otherwise
            // leave a grown child a hair short for good.
            if (!IsChild && appliedScale != 1f) scale = 1f;
            else if (Math.Abs(scale - appliedScale) < 0.01f) return;
            appliedScale = scale;

            if (World.Side == EnumAppSide.Client && Properties?.Client != null && baseClientSize > 0)
            {
                Properties.Client.Size = baseClientSize * scale;
            }
            if (baseCollision != null) SetCollisionBox(baseCollision.X, baseCollision.Y * scale);
            if (baseSelection != null) SetSelectionBox(baseSelection.X, baseSelection.Y * scale);
            if (baseEyeHeight > 0 && Properties != null) Properties.EyeHeight = baseEyeHeight * scale;

            // The engine copies EyeHeight into LocalEyePos once, in Initialize
            // (decompiled), so setting the property alone moved nothing.
            if (baseLocalEyeY > 0 && LocalEyePos != null) LocalEyePos.Y = baseLocalEyeY * scale;
        }

        /// <summary>
        /// Which generation of the personality roll a villager carries.
        ///
        /// Needed because the roll was broken and the broken answer was saved. A comment
        /// key in personalities.json made the whole file fail to parse, so the table was
        /// empty, so every villager born between Phase A and 0.13.1 rolled the hardcoded
        /// fallback and wrote it to their save: every one of them is "even", with courage
        /// off a default that has nothing to do with their trade.
        ///
        /// Fixing the parser alone would have fixed nothing anybody could see, because
        /// the attribute is already there and the roll only ever happens when it is
        /// missing. Stamping the generation is what lets a villager who was rolled under
        /// the broken table be rolled again exactly once, and never again after that.
        /// </summary>
        private const string AttrPersonalityGen = "ffPersonalityGen";

        /// <summary>Bump this only when a roll needs redoing on villagers that exist.</summary>
        private const int PersonalityGeneration = 1;
        private const string AttrCourage = "ffCourage";
        private const string AttrPlotId = "ffPlot";

        /// <summary>Players this far away won't see what a villager says.</summary>
        private static double SpeechTextRange => FFConfig.Current.Chatter.SpeechTextRangeBlocks;

        // Vintage Story has no male and female voices - it has instruments and pitches, so
        // gendering a voice means biasing both pools. Only instruments whose sound file
        // actually exists in game:sounds/voice/ are listed here; the base game's skin part
        // table also offers "clarinete", which has no matching file and stays unused.
        private static readonly string[] VoicesMale   = { "tuba", "trumpet", "accordion", "harmonica" };
        private static readonly string[] VoicesFemale = { "altoflute", "oboe", "harmonica", "accordion" };

        // Hair. The base game's randomiser draws from one pool for everyone, which is how
        // you end up with bearded women in tonsures. Split by gender, with a shared middle
        // ground so the two populations still overlap and nobody looks uniform.
        private static readonly string[] HairMale = {
            "bald", "balding", "indigenousbalding", "iroquois", "tonsure", "shortspiky",
            "short-trimmed", "messy2", "kniaz",
            "afro", "classic", "combed", "dreadlocks", "layered", "messy", "short", "short-parted"
        };
        private static readonly string[] HairFemale = {
            "longflowing", "longwithstrands", "mediumlength-bangs", "longflowing", "longwithstrands",
            "afro", "classic", "combed", "dreadlocks", "layered", "messy", "short", "short-parted"
        };

        // The base randomiser is supposed to apply underwear, and evidently doesn't always
        // on a non-player entity - villagers were coming out bare. Set it explicitly.
        private static readonly string[] UnderwearMale   = { "breeches" };
        private static readonly string[] UnderwearFemale = { "twopiece", "leotard" };

        // Tied-up styles. Men mostly wear nothing extra, hence the weighting toward "none".
        private static readonly string[] HairExtraMale = {
            "none", "none", "none", "none", "none", "none",
            "classicponytail", "ponytail", "tiedback", "tieddreads", "topknot",
            "tiedtopknot", "unkempt", "vikingtopbraid", "shortmessybraid"
        };
        private static readonly string[] HairExtraFemale = {
            "none", "none",
            "backbun", "braidedup", "elaboratestickbun", "headsidebraid", "largestickbun",
            "neatbraid", "classicponytail", "ponytail", "rolledbraidwithbun", "shortmessybraid",
            "sidebraids", "sidebuns", "siderolls", "snood", "thicklongfrenchbraid",
            "tiedback", "tiedtopknot", "topbun", "vikingtopbraid"
        };

        // Repetition is the weighting. "veryhigh" is deliberately absent from both pools -
        // at 1.4x on a trumpet it is genuinely unpleasant through headphones.
        private static readonly string[] PitchMale   = { "verylow", "low", "low", "low", "medium" };
        private static readonly string[] PitchFemale = { "low", "medium", "medium", "medium", "high" };

        private EntityTalkUtil talkUtil;
        private string appliedVoiceType;
        private string appliedVoicePitch;
        private float debugLabelAccum;

        public EntityTalkUtil TalkUtil => talkUtil;

        /// <summary>
        /// The trade this villager was born to. Fixed for life - a villager can be tasked
        /// outside it during a crisis, but never reassigned. See the aptitude model.
        /// </summary>
        public EnumTrade Trade
        {
            get => (EnumTrade)WatchedAttributes.GetInt(AttrTrade, (int)EnumTrade.Forager);
            set => WatchedAttributes.SetInt(AttrTrade, (int)value);
        }

        /// <summary>
        /// The trade this villager is trained in (D6). Not stored until a job change makes it
        /// differ from <see cref="Trade"/>, so a villager from before 0.29.0 and one who never
        /// changed job are trained in what they do.
        /// </summary>
        public EnumTrade TrainedTrade
        {
            get => WatchedAttributes.HasAttribute(AttrTrainedTrade)
                ? (EnumTrade)WatchedAttributes.GetInt(AttrTrainedTrade)
                : Trade;
            set => WatchedAttributes.SetInt(AttrTrainedTrade, (int)value);
        }

        /// <summary>In-game day the current trade was taken up, or negative for unknown (counted as long practised).</summary>
        public double TradeSinceDay
        {
            get => WatchedAttributes.GetDouble(AttrTradeSince, -1);
            set => WatchedAttributes.SetDouble(AttrTradeSince, value);
        }

        /// <summary>
        /// Share of a trained worker's pace at the current trade, from the aptitude table
        /// and the days practised (D6). Divides the time a piece of work takes.
        /// </summary>
        public float Aptitude
        {
            get
            {
                EnumTrade trained = TrainedTrade, working = Trade;
                if (trained == working) return 1f;
                double since = TradeSinceDay;
                double days = since < 0 ? double.NaN : (World?.Calendar?.TotalDays ?? since) - since;
                return FoundriesFrontiers.Aptitude.With(trained, working, double.IsNaN(days) ? 0 : days);
            }
        }

        /// <summary>
        /// Village this villager belongs to, or 0 for none. Villagers with no village
        /// are orphans: they exist, they just have nowhere to report to yet.
        ///
        /// The villager's copy is the authoritative link. The village's member list is
        /// the reverse index and gets reconciled against this when a chunk loads.
        /// </summary>
        public long VillageId
        {
            get => WatchedAttributes.GetLong(AttrVillageId, 0);
            set => WatchedAttributes.SetLong(AttrVillageId, value);
        }

        /// <summary>
        /// Which plot in their village they have been assigned to, or 0 for none.
        ///
        /// Held on the villager rather than looked up every tick because a job asks this
        /// constantly, and because a villager who has been reassigned should notice on
        /// their next thought rather than the next time somebody walks the plot list.
        /// The village's worker roster is the reverse index, same as with membership.
        /// </summary>
        public int PlotId
        {
            get => WatchedAttributes.GetInt(AttrPlotId, 0);
            private set => WatchedAttributes.SetInt(AttrPlotId, value);
        }

        public bool HasPlot => PlotId != 0;

        public void SetPlot(int plotId) => PlotId = plotId;

        public void ClearPlot() => PlotId = 0;

        /// <summary>
        /// Which personality this villager was born with. Decides how they talk and how
        /// likely they were to end up bold.
        /// </summary>
        public string PersonalityCode
        {
            get => WatchedAttributes.GetString(AttrPersonality, PersonalitySystem.DefaultCode);
            set => WatchedAttributes.SetString(AttrPersonality, value);
        }

        /// <summary>
        /// Whether they fight when hurt or run. Rolled once from their personality and
        /// then fixed, because a villager who is brave on alternate Tuesdays is not a
        /// character, it is a dice roll.
        /// </summary>
        public EnumCourage Courage
        {
            get => (EnumCourage)WatchedAttributes.GetInt(AttrCourage, (int)EnumCourage.Timid);
            set => WatchedAttributes.SetInt(AttrCourage, (int)value);
        }

        /// <summary>Who hurt them last, and when. Drives fleeing and fighting back.</summary>
        public Entity Threat { get; private set; }

        public double ThreatAtSeconds { get; private set; }

        /// <summary>True while a recent injury is still on their mind.</summary>
        public bool IsThreatened
            => Threat != null
               && Threat.Alive
               && (World.ElapsedMilliseconds / 1000.0 - ThreatAtSeconds) < FFConfig.Current.Villager.ThreatMemorySec;

        /// <summary>Seconds since the last injury, for the debug dump.</summary>
        public double ThreatAgeSec => World.ElapsedMilliseconds / 1000.0 - ThreatAtSeconds;

        public void NoteThreat(Entity from)
        {
            if (from == null || from == this) return;
            Threat = from;
            ThreatAtSeconds = World.ElapsedMilliseconds / 1000.0;
        }

        // Mod systems looked up once per villager rather than on every call. The debug
        // label check in OnGameTick used to make one full GetModSystem walk per villager
        // per tick. See ModSystemCache.
        private PersonalitySystem personalitySystem;
        private CultureSystem cultureSystem;
        private FoundriesFrontiersMod ffMod;

        /// <summary>How readily this villager speaks, from their personality.</summary>
        public float TalkFrequency
            => ModSystemCache.Get(Api, ref personalitySystem)?.Get(PersonalityCode)?.TalkFrequency ?? 1f;

        /// <summary>The dialogue tone this villager's personality speaks in, or empty.</summary>
        public string Tone
            => ModSystemCache.Get(Api, ref personalitySystem)?.Get(PersonalityCode)?.Tone ?? "";

        /// <summary>
        /// Says whatever suits the moment: the weather, the hour, how they feel.
        ///
        /// Falls back to an ordinary remark when nothing in particular is going on, so
        /// this never makes them talk more than before, only about better things.
        /// </summary>
        public void SaySomethingSituational()
        {
            Culture culture = GetCulture();
            if (culture == null) { SaySomething(EnumVillagerUtterance.Remark); return; }

            string situation = PickSituation(culture);
            if (situation == null) { SaySomething(EnumVillagerUtterance.Remark); return; }

            string line = culture.RandomLine(situation, Tone, World.Rand);
            if (line == null) { SaySomething(EnumVillagerUtterance.Remark); return; }

            SayLine(line, EnumVillagerUtterance.Remark);
        }

        /// <summary>
        /// What is worth mentioning right now, most pressing first. Returns null when
        /// nothing is, which is most of the time and is the point: a villager who
        /// comments on the weather every thirty seconds is worse than one who does not.
        /// </summary>
        private string PickSituation(Culture culture)
        {
            BlockPos at = Pos.AsBlockPos;

            if (VillageSchedule.IsStorming(Api, at) && culture.HasLinesFor("storm")) return "storm";

            ITreeAttribute health = WatchedAttributes.GetTreeAttribute("health");
            if (health != null)
            {
                float max = health.GetFloat("maxhealth", 1f);
                if (max > 0 && health.GetFloat("currenthealth", max) / max < 0.5f
                    && culture.HasLinesFor("tired")) return "tired";
            }

            EnumDayPhase phase = IsChild ? VillageSchedule.PhaseFor(Api, at) : VillageSchedule.ForTrade(VillageSchedule.PhaseFor(Api, at), Trade);
            double hour = World.Calendar.HourOfDay;

            if (phase == EnumDayPhase.Sleep && culture.HasLinesFor("night")) return "night";
            if (hour >= 5 && hour < 8 && culture.HasLinesFor("dawn")) return "dawn";

            // The weather is the fallback subject, the way it is for everyone.
            var climate = Api.World.BlockAccessor.GetClimateAt(at);
            if (climate != null)
            {
                if (climate.Rainfall > 0.15f)
                {
                    bool freezing = climate.Temperature < 0;
                    string key = freezing ? "snow" : "rain";
                    if (culture.HasLinesFor(key)) return key;
                }
                if (climate.Temperature > 28 && culture.HasLinesFor("hot")) return "hot";
            }

            return null;
        }

        public void ForgetThreat()
        {
            Threat = null;
        }

        /// <summary>
        /// Out of bed before dying. The engine unmounts only on a Removed despawn, and a
        /// bed counts as occupied while its MountedBy is set, so a villager killed in bed
        /// left it occupied by a dead entity until the chunk reloaded: whoever was given
        /// that bed next stood beside it all night, and no player could use it either.
        /// </summary>
        public override void Die(EnumDespawnReason reason = EnumDespawnReason.Death, DamageSource damageSourceForDeath = null)
        {
            if (MountedOn != null && World?.Side == EnumAppSide.Server) TryUnmount();
            if (reason == EnumDespawnReason.Death && Alive && World?.Side == EnumAppSide.Server) DropArmour();
            base.Die(reason, damageSourceForDeath);
        }

        /// <summary>
        /// Remember who did this. The reaction task reads it and decides whether this
        /// villager is the sort to run or the sort to swing back.
        /// </summary>
        public override bool ReceiveDamage(DamageSource damageSource, float damage)
        {
            bool taken = base.ReceiveDamage(damageSource, damage);

            if (taken && World?.Side == EnumAppSide.Server && damage > 0)
            {
                // The cause, not the source. For an arrow the source is the arrow itself and
                // the cause is whoever fired it; reading the source first set the arrow as
                // the threat, which usually died on impact, so a villager stood and was
                // shot to death. GetCauseEntity is what the engine's own Die reads.
                Entity from = damageSource?.GetCauseEntity();
                if (from != null && from != this) NoteThreat(from);
            }

            return taken;
        }

        /// <summary>Name, trade and village, for log lines: "Alda (farmer, #3)".</summary>
        public string LogName => (GivenName == "" ? "#" + EntityId : GivenName)
                                 + " (" + TradeLabel(Trade) + ", #" + VillageId + ")";

        /// <summary>
        /// A trade as people read it. The enum name stays the save format (entity codes end in
        /// it), so a trade renamed for players is renamed here: the Healer is the herbalist.
        /// </summary>
        public static string TradeLabel(EnumTrade t)
            => t == EnumTrade.Healer ? "herbalist" : t == EnumTrade.Tanner ? "leatherworker" : t.ToString().ToLowerInvariant();

        /// <summary>Personal name, shown on the nametag and used in the village event log.</summary>
        public string GivenName
        {
            get => WatchedAttributes.GetString(AttrGivenName, "");
            set
            {
                WatchedAttributes.SetString(AttrGivenName, value);
                RefreshNameTag();
            }
        }

        public bool IsFemale => Code?.Path?.Contains("-female-") == true;

        // --- movement orders -------------------------------------------------------
        // Runtime only, deliberately not persisted: a half-finished journey is not worth
        // restoring across a reload, and whatever issued the order will reissue it.

        /// <summary>Where this villager is currently trying to walk to, if anywhere.</summary>
        public BlockPos GotoTarget { get; private set; }

        /// <summary>Speed for the current order. Pick from MoveSpeeds.</summary>
        public float GotoSpeed { get; private set; } = MoveSpeeds.Walk;

        /// <summary>Set when the last order finished, for callers and the debug overlay.</summary>
        public string LastGotoResult { get; private set; } = "none";

        /// <summary>
        /// Crowd avoidance stays on for ordinary work. It gets switched off for things
        /// where villagers legitimately need to bunch up - mustering, sheltering, a gate
        /// during a raid - none of which exist yet.
        /// </summary>
        public bool IgnoreCrowding => false;

        public void OrderGoto(BlockPos target, float speed)
        {
            GotoTarget = target?.Copy();
            GotoSpeed = speed;
            LastGotoResult = "walking";
        }

        public void CancelGoto()
        {
            GotoTarget = null;
            LastGotoResult = "cancelled";
        }

        public void OnGotoArrived()
        {
            GotoTarget = null;
            LastGotoResult = "arrived";
        }

        public void OnGotoFailed(string reason)
        {
            GotoTarget = null;
            LastGotoResult = "failed: " + reason;
        }

        // --- carrying and tools ----------------------------------------------------
        //
        // EntityAgent declares LeftHandItemSlot and RightHandItemSlot as plain auto
        // properties that default to NULL - nothing creates them for you. Assigning to
        // them without creating them first silently does nothing, which is exactly the
        // bug that made villagers report carrying things they weren't.
        //
        // The slots are created here, and the stacks are mirrored into WatchedAttributes
        // so they persist across a save and sync to clients for rendering. The attribute
        // tree is the source of truth; the slots are the view the engine renders from.

        private const string AttrHands = "ffHands";
        private const string HandCarried = "carried";
        private const string HandTool = "tool";

        public ItemStack CarriedStack
        {
            get => LeftHandItemSlot?.Itemstack;
            private set => SetHand(HandCarried, LeftHandItemSlot, value);
        }

        /// <summary>What they work with. Its tier multiplies their work rate.</summary>
        public ItemStack ToolStack
        {
            get => RightHandItemSlot?.Itemstack;
            private set => SetHand(HandTool, RightHandItemSlot, value);
        }

        /// <summary>
        /// True while this villager is writing its own hands into the attributes.
        ///
        /// MarkPathDirty calls the modified listeners synchronously (decompiled), and the
        /// listener on ffHands is ReadHandsFromAttributes, which rebuilds both slots from
        /// clones. So writing one hand used to swap the other hand's ItemStack for a copy
        /// behind the caller's back: anything holding the tool across a SetHand and then
        /// damaging it was damaging a stack nobody held any more. Nothing does that today
        /// only because both tool-wear sites call RefreshHands on the next line. On this
        /// side the slots are already right; the listener is for the other side's copy.
        ///
        /// Covers the whole write, not just the final MarkPathDirty: the first
        /// GetOrAddTreeAttribute on a villager with no ffHands yet goes through
        /// SyncedTreeAttribute.SetAttribute, which fires the same listener (decompiled),
        /// and that would empty the slot just set from a tree not yet written.
        /// </summary>
        private bool writingHands;

        private void SetHand(string key, ItemSlot slot, ItemStack stack)
        {
            if (slot == null) return;

            writingHands = true;
            try
            {
                slot.Itemstack = stack;
                slot.MarkDirty();

                ITreeAttribute hands = WatchedAttributes.GetOrAddTreeAttribute(AttrHands);
                if (stack == null) hands.RemoveAttribute(key);
                else hands.SetItemstack(key, stack.Clone());

                WatchedAttributes.MarkPathDirty(AttrHands);
            }
            finally { writingHands = false; }
        }

        /// <summary>
        /// Writes whatever is actually in the hands back into the attributes.
        ///
        /// Needed because the game can change a held stack without going through the
        /// setters above: an axe swung at a tree takes durability damage and eventually
        /// breaks, and both of those happen on the slot. Without this the attribute copy
        /// still describes the axe as it was, so a reload hands the villager back a
        /// pristine axe, or an axe that broke an hour ago.
        /// </summary>
        public void RefreshHands()
        {
            writingHands = true;
            try
            {
                ITreeAttribute hands = WatchedAttributes.GetOrAddTreeAttribute(AttrHands);

                Mirror(hands, HandCarried, LeftHandItemSlot?.Itemstack);
                Mirror(hands, HandTool, RightHandItemSlot?.Itemstack);

                WatchedAttributes.MarkPathDirty(AttrHands);
            }
            finally { writingHands = false; }
        }

        private static void Mirror(ITreeAttribute hands, string key, ItemStack stack)
        {
            if (stack == null || stack.StackSize <= 0) hands.RemoveAttribute(key);
            else hands.SetItemstack(key, stack.Clone());
        }

        /// <summary>Rebuilds the hand slots from the synced attributes.</summary>
        private void ReadHandsFromAttributes()
        {
            if (writingHands) return;
            if (LeftHandItemSlot == null || RightHandItemSlot == null) return;

            ITreeAttribute hands = WatchedAttributes.GetTreeAttribute(AttrHands);

            ItemStack carried = hands?.GetItemstack(HandCarried);
            carried?.ResolveBlockOrItem(World);
            LeftHandItemSlot.Itemstack = carried;

            ItemStack tool = hands?.GetItemstack(HandTool);
            tool?.ResolveBlockOrItem(World);
            RightHandItemSlot.Itemstack = tool;
        }

        private const string AttrStowedTool = "ffStowedTool";

        /// <summary>Paddling a caravan's raft (E19): an oar in hand, their own tool put away meanwhile.</summary>
        public bool HoldingOar => WatchedAttributes.HasAttribute(AttrStowedTool);

        public void HoldOar(ItemStack oar)
        {
            if (oar == null || HoldingOar) return;
            ITreeAttribute stow = new TreeAttribute();
            if (ToolStack != null) stow.SetItemstack("tool", ToolStack.Clone());
            WatchedAttributes[AttrStowedTool] = stow;
            ToolStack = oar;
        }

        /// <summary>The oar back in the kit and their own tool back in hand. Safe to call when not paddling.</summary>
        public void StowOar()
        {
            if (!HoldingOar) return;
            ItemStack tool = (WatchedAttributes[AttrStowedTool] as ITreeAttribute)?.GetItemstack("tool");
            tool?.ResolveBlockOrItem(World);
            WatchedAttributes.RemoveAttribute(AttrStowedTool);
            ToolStack = tool;
        }

        /// <summary>
        /// Clears a mount the engine left half made. EntityAgent.Initialize sets MountedOn from
        /// the saved attribute before TryMount, and keeps it when the seat refuses, so the
        /// villager believes it is seated where the seat holds nobody. Unmounting that through
        /// TryUnmount throws (EntityBoatSeat's teleport reads the seat's null Passenger), and
        /// the saved attribute would bring it back on every load. Both decompiled.
        /// </summary>
        public void LeaveStaleMount()
        {
            IMountableSeat on = MountedOn;
            if (on != null && on.Passenger != this) MountedOn = null;
            if (MountedOn == null && WatchedAttributes.HasAttribute("mountedOn")) WatchedAttributes.RemoveAttribute("mountedOn");
        }

        public bool IsCarrying => CarriedStack != null && CarriedStack.StackSize > 0;

        public int CarriedCount => CarriedStack?.StackSize ?? 0;

        /// <summary>Tier of the held tool, 0 for none.</summary>
        public int ToolTier => VillagerCarry.ToolTierOf(ToolStack);

        /// <summary>
        /// How fast this villager works right now, before aptitude and health are applied.
        /// Those arrive with the labour allocator; this is the tool half of the equation.
        /// </summary>
        public float WorkRate => VillagerCarry.WorkRateForToolTier(ToolTier);

        /// <summary>
        /// Picks up as much as will fit, and reports what could not be taken so the caller
        /// knows whether to make a second trip.
        /// </summary>
        public int TryCarry(ItemStack stack)
        {
            if (stack == null || stack.StackSize <= 0) return 0;

            ItemStack held = CarriedStack;
            if (held != null && !held.Satisfies(stack)) return 0;   // hands already full of something else

            int already = held?.StackSize ?? 0;
            int room = VillagerCarry.CarryCapacity - already;
            if (room <= 0) return 0;

            int taken = Math.Min(room, stack.StackSize);

            if (held == null)
            {
                ItemStack copy = stack.Clone();
                copy.StackSize = taken;
                CarriedStack = copy;

                // Report what actually happened, not what we intended. The previous version
                // returned `taken` unconditionally and cheerfully claimed to be carrying
                // things it had dropped on the floor of a null slot.
                return CarriedStack?.StackSize ?? 0;
            }

            held.StackSize += taken;
            SetHand(HandCarried, LeftHandItemSlot, held);
            return taken;
        }

        /// <summary>Hands over everything carried and empties the hands.</summary>
        public ItemStack TakeCarried()
        {
            ItemStack held = CarriedStack;
            CarriedStack = null;
            return held;
        }

        public void GiveTool(ItemStack tool)
        {
            ToolStack = tool;
        }

        /// <summary>Which culture this villager belongs to. Decides their name and their voice.</summary>
        public string CultureCode
        {
            get => WatchedAttributes.GetString(AttrCulture, CultureSystem.DefaultCulture);
            set => WatchedAttributes.SetString(AttrCulture, value);
        }

        public Culture GetCulture()
            => ModSystemCache.Get(Api, ref cultureSystem)?.Get(CultureCode);

        /// <summary>
        /// Writes the floating tag above the villager's head.
        ///
        /// The tag is the only text the game shows on hover - GetInfoText below is not
        /// surfaced for entities outside debug views - so culture and trade have to go
        /// here if they are to be visible at all.
        /// </summary>
        public void RefreshNameTag()
        {
            var tag = GetBehavior<EntityBehaviorNameTag>();
            if (tag == null) return;

            var mod = ModSystemCache.Get(Api, ref ffMod);
            if (mod != null && mod.DebugLabels)
            {
                tag.SetName((GivenName == "" ? "#" + EntityId : GivenName) + "\n" + DebugState());
                return;
            }

            string name = GivenName;
            if (name == "") { tag.SetName(""); return; }

            Culture culture = GetCulture();
            string cultureName = culture?.DisplayName ?? CultureCode;

            string role = IsChild ? "child" : TradeLabel(Trade);
            if (IsLeaving) role += ", leaving";
            tag.SetName(name + "\n" + cultureName + " " + role);
        }

        /// <summary>
        /// One line describing what this villager is doing right now. Grows as the AI does -
        /// at this stage there is no AI, so it reports the little there is.
        /// </summary>
        public string DebugState()
        {
            if (!Alive) return "dead";

            var chatter = GetBehavior<EntityBehaviorVillagerChatter>();
            if (chatter != null && chatter.IsTalking) return "talking";

            var taskai = GetBehavior<EntityBehaviorTaskAI>();
            var active = taskai?.TaskManager?.ActiveTasksBySlot;
            if (active != null)
            {
                foreach (var t in active)
                {
                    if (t == null) continue;
                    if (t is FFTaskBase ff) return ff.DebugLabel();
                    return t.GetType().Name.Replace("AiTask", "").ToLowerInvariant();
                }
            }

            if (Controls != null && Controls.TriesToMove) return "walking";
            return "idle";
        }

        /// <summary>
        /// Our own entity packet id. The engine uses 1 and 196-203; anything up here is ours.
        /// </summary>
        public const int PacketIdUtterance = 1701;

        /// <summary>
        /// Server-side: make this villager say something, in their own voice, for everyone
        /// nearby. The client decides how it actually sounds.
        /// </summary>
        public void SaySomething(EnumVillagerUtterance utterance)
        {
            if (World.Side != EnumAppSide.Server || !Alive) return;

            ICoreServerAPI sapi = World.Api as ICoreServerAPI;
            sapi.Network.BroadcastEntityPacket(EntityId, PacketIdUtterance, new byte[] { (byte)utterance });

            SendSpeechText(sapi, utterance);
        }

        /// <summary>
        /// Puts what the villager said into the chat of anyone close enough to hear it.
        /// Deliberately range-gated - a village of thirty should not fill the log for
        /// someone standing on a hill half a mile off.
        /// </summary>
        private void SendSpeechText(ICoreServerAPI sapi, EnumVillagerUtterance utterance)
        {
            Culture culture = GetCulture();
            if (culture == null) return;

            SendSpeechLine(sapi, culture.RandomLine(utterance.ToString().ToLowerInvariant(), Tone, World.Rand));
        }

        /// <summary>Says one specific line, in the voice they would have said it.</summary>
        public void SayLine(string line, EnumVillagerUtterance voice)
        {
            if (World.Side != EnumAppSide.Server || !Alive) return;

            ICoreServerAPI sapi = World.Api as ICoreServerAPI;
            sapi.Network.BroadcastEntityPacket(EntityId, PacketIdUtterance, new byte[] { (byte)voice });
            SendSpeechLine(sapi, line);
        }

        private void SendSpeechLine(ICoreServerAPI sapi, string line)
        {
            if (!FFConfig.Current.Chatter.SpeechInChat) return;
            if (string.IsNullOrEmpty(line)) return;

            string speaker = GivenName != "" ? GivenName : "Villager";
            string message = speaker + ": " + line;

            foreach (IPlayer plr in World.AllOnlinePlayers)
            {
                if (!(plr is IServerPlayer splr) || splr.Entity == null) continue;
                if (splr.Entity.Pos.SquareDistanceTo(Pos.XYZ) > SpeechTextRange * SpeechTextRange) continue;

                sapi.SendMessage(splr, GlobalConstants.GeneralChatGroup, message, EnumChatType.Notification);
            }
        }

        private static EnumTalkType ToTalkType(EnumVillagerUtterance utterance)
        {
            switch (utterance)
            {
                case EnumVillagerUtterance.Greet:    return EnumTalkType.Meet;
                case EnumVillagerUtterance.Remark:   return EnumTalkType.IdleShort;
                case EnumVillagerUtterance.Laugh:    return EnumTalkType.Laugh;
                case EnumVillagerUtterance.Shrug:    return EnumTalkType.Shrug;
                case EnumVillagerUtterance.Complain: return EnumTalkType.Complain;
                case EnumVillagerUtterance.Hurt:     return EnumTalkType.Hurt;
                case EnumVillagerUtterance.Death:    return EnumTalkType.Death;
                default:                             return EnumTalkType.Idle;
            }
        }

        public override void Initialize(EntityProperties properties, ICoreAPI api, long InChunkIndex3d)
        {
            base.Initialize(properties, api, InChunkIndex3d);
            CaptureBaseSize();

            // Must exist on both sides: the server writes them, the client renders them.
            LeftHandItemSlot = new DummySlot();
            RightHandItemSlot = new DummySlot();
            ReadHandsFromAttributes();
            WatchedAttributes.RegisterModifiedListener(AttrHands, ReadHandsFromAttributes);

            if (api.Side == EnumAppSide.Client)
            {
                // Seraph voices are single ogg files rather than folders of them,
                // hence isMultiSoundVoice: false.
                talkUtil = new EntityTalkUtil(api as ICoreClientAPI, this, false);

                // Well below the engine default of 0.0005. One villager muttering every
                // half-minute sounds alive; ten of them doing it sounds like a machine
                // shop. Ambient noise scales with village size, so this has to be sparse.
                talkUtil.ShouldDoIdleTalk = true;
                // Scaled by personality, so a quiet villager really is quieter and a warm
                // one really is chattier, without anybody becoming exhausting.
                ApplyTalkRate();

                // The server re-rolls personalities on load, after this has already run,
                // and a watched attribute changing does not re-run a line that read it
                // once. Without this listener a re-rolled villager keeps talking at their
                // old personality's rate until the chunk is reloaded.
                //
                // Listeners match by prefix (SyncedTreeAttribute.MarkPathDirty uses
                // StartsWithOrdinal, decompiled), so this also fires for "ffPersonalityGen".
                // That is fine only because ApplyTalkRate is idempotent. Anything added to
                // this listener must stay that way; renaming the saved key to dodge the
                // prefix would need a migration of every existing villager for no gain.
                WatchedAttributes.RegisterModifiedListener(AttrPersonality, ApplyTalkRate);

                // Villagers should sit under the ambience, not on top of it.
                talkUtil.volumneModifier = FFConfig.Current.Chatter.VoiceVolume;

                RefreshVoice();
                return;
            }

            if (!WatchedAttributes.HasAttribute(AttrTrade))
            {
                Trade = TradeFromCode(Code?.Path);
            }

            HookWounds();

            if (GivenName == "")
            {
                Culture culture = GetCulture();
                if (culture != null) GivenName = culture.RandomName(IsFemale, World.Rand);
            }
            else
            {
                // Nametag behaviour is rebuilt on load, so re-apply the stored name.
                RefreshNameTag();
            }
        }

        /// <summary>A Trader right-clicked by a player opens the stall (E19). Server side; the client is sent the screen.</summary>
        public override void OnInteract(EntityAgent byEntity, ItemSlot itemslot, Vec3d hitPosition, EnumInteractMode mode)
        {
            if (mode == EnumInteractMode.Interact && Api?.Side == EnumAppSide.Server && Trade == EnumTrade.Trader
                && byEntity is EntityPlayer ep && ep.Player is IServerPlayer sp)
            {
                VillageRegistry reg = Api.ModLoader.GetModSystem<VillageRegistry>();
                if (reg != null && reg.OpenStall(this, sp)) return;
            }
            base.OnInteract(byEntity, itemslot, hitPosition, mode);
        }

        /// <summary>
        /// Appearance is applied here rather than in Initialize, and the ordering is the
        /// whole point.
        ///
        /// `extraskinnable` randomises its parts at the end of its own Initialize, but its
        /// real setup, `init()`, does not run until OnEntitySpawn. Applying our
        /// overrides during Initialize therefore landed in a window where they could be
        /// undone, which showed up as villagers spawning with the wrong hair, no
        /// underwear, or a randomly-gendered voice, seemingly at random.
        /// </summary>
        public override void OnEntitySpawn()
        {
            base.OnEntitySpawn();
            EnsureAppearance();
            RollPersonality();
        }

        public override void OnEntityLoaded()
        {
            base.OnEntityLoaded();
            EnsureAppearance();

            // Outside EnsureAppearance on purpose. That one returns on its first line for
            // anybody already dressed, which is everybody who was alive before this
            // update, and those are exactly the villagers whose personality needs
            // rolling again.
            RollPersonality();
        }

        /// <summary>
        /// Scaled by personality, so a quiet villager really is quieter and a warm one
        /// really is chattier, without anybody becoming exhausting. Client side only:
        /// talkUtil does not exist on the server. Must stay idempotent: see the listener.
        /// </summary>
        private void ApplyTalkRate()
        {
            if (talkUtil == null) return;
            idleChancePerNominalTick = FFConfig.Current.Chatter.IdleTalkChance * TalkFrequency;
        }

        /// <summary>
        /// The idle mutter chance per nominal client entity tick, before scaling by the
        /// tick actually taken. See <see cref="NominalClientTickSec"/>.
        /// </summary>
        private float idleChancePerNominalTick;

        /// <summary>
        /// The interval the client asks for when it ticks entities: ClientSystemEntities
        /// registers its entity tick at 20 ms (decompiled), and the dt it is handed is the
        /// time actually elapsed, which depends on the client's frame timing. EntityTalkUtil
        /// rolls idleTalkChance once per tick with no dt, so the mutter rate followed the
        /// viewer's hardware. Scaling the chance by dt over this keeps the configured
        /// figure meaning "per 20 ms tick", whatever the frame rate.
        /// </summary>
        private const float NominalClientTickSec = 0.02f;

        private void EnsureAppearance()
        {
            if (World?.Side != EnumAppSide.Server) return;
            if (WatchedAttributes.GetBool(AttrAppearanceSet, false)) return;

            ApplyGenderedAppearance();
            DressFromWardrobe();
            WatchedAttributes.SetBool(AttrAppearanceSet, true);

            GiveTradeTool();
        }

        /// <summary>
        /// Who they are, rolled once and kept. Personality decides how they talk and how
        /// likely they were to end up brave; courage is then fixed, because a villager
        /// who is brave on alternate days is a dice roll, not a character.
        ///
        /// Runs on load as well as on birth, because the generation stamp is what the
        /// re-roll hangs off and a villager saved before the stamp existed has none.
        /// </summary>
        private void RollPersonality()
        {
            if (World?.Side != EnumAppSide.Server) return;

            var personalities = ModSystemCache.Get(Api, ref personalitySystem);
            if (personalities == null) return;

            bool unrolled = WatchedAttributes.GetString(AttrPersonality, null) == null;
            bool stale = WatchedAttributes.GetInt(AttrPersonalityGen, 0) < PersonalityGeneration;

            if (!unrolled && !stale) return;

            // Nothing to re-roll from. Leave what they have rather than replacing a real
            // personality with the fallback and stamping it as current, which would make
            // a broken config permanent instead of fixable by correcting the file.
            if (!personalities.HasAny) return;

            string rolled = personalities.Roll(World.Rand);
            PersonalityCode = rolled;
            Courage = personalities.RollCourage(rolled, Trade, World.Rand);
            WatchedAttributes.SetInt(AttrPersonalityGen, PersonalityGeneration);
        }

        /// <summary>
        /// Hands a villager the basic tool their trade works with, if they have none.
        ///
        /// Not a convenience. The game puts real behaviour on tools rather than just a
        /// speed bonus: an axe fells a whole tree where bare hands take one log off it,
        /// and a lumberjack with nothing in their hands is a lumberjack who cannot do the
        /// job at all. Until the craft chain exists to make them, the village is assumed
        /// to have managed the simplest one.
        ///
        /// The tool is the lowest tier the game offers, found by asking the registry, so
        /// it is a starting point rather than a gift and a modded axe works as well as a
        /// vanilla one. Turn it off with GiveTradeToolsOnSpawn.
        /// </summary>
        private void GiveTradeTool()
        {
            if (Api?.Side != EnumAppSide.Server) return;
            if (!FFConfig.Current.Villager.GiveTradeToolsOnSpawn) return;
            if (ToolStack != null) return;

            // A child has no trade to work yet, and one born here was not handed a tool
            // by anybody: when they grow up they take one off the rack like anyone else.
            if (IsChild || BornDay >= 0 || ArrivedFromOutside) return;

            // E6: the same smith rule the rack follows.
            var reg = Api.ModLoader.GetModSystem<VillageRegistry>();
            Village home = reg?.Get(VillageId);
            Item tool = home == null
                ? Api.ModLoader.GetModSystem<WorldCatalogue>()?.ToolFor(Trade)
                : Api.ModLoader.GetModSystem<WorldCatalogue>()?.ToolFor(Trade, home.Tier, metalAllowed: false);
            if (tool == null) return;

            GiveTool(new ItemStack(tool));
        }

        /// <summary>
        /// Puts actual clothes on the villager, drawn from their culture's wardrobe.
        ///
        /// Underwear is a skin-part texture; this is real wearable items in the gear
        /// inventory, which is what the base game's own NPCs use. Because the wardrobe is
        /// data, a Norse villager comes out in fur boots and hide trousers while a Norman
        /// gets a linen tunic and shoes, with no code aware that either culture exists.
        /// </summary>
        private void DressFromWardrobe()
        {
            Culture culture = GetCulture();
            if (culture == null) return;

            var gear = GetBehavior<EntityBehaviorSeraphInventory>();
            IInventory inv = gear?.Inventory;
            if (inv == null) return;

            foreach (string slotName in ClothingSlots)
            {
                string code = culture.RandomGarment(slotName, World.Rand);
                if (string.IsNullOrEmpty(code)) continue;

                Item item = World.GetItem(new AssetLocation("game", code));
                if (item == null)
                {
                    Api.Logger.Warning("[F&F] Wardrobe item '{0}' for culture '{1}' does not resolve.",
                        code, CultureCode);
                    continue;
                }

                var stack = new ItemStack(item);
                // New clothes. A garment with no condition is given a random 0 to 0.4 by the game
                // the first time its warmth is read in a real slot (CollectibleBehaviorWearable.
                // ensureConditionExists), as if found worn out.
                stack.Attributes.SetFloat("condition", 1f);
                var source = new DummySlot(stack);

                // Let the gear inventory decide which slot a garment belongs in rather than
                // hardcoding indices - the mapping is the item's business, not ours.
                WeightedSlot best = inv.GetBestSuitedSlot(source);
                if (best?.slot != null && best.slot.Empty)
                {
                    best.slot.Itemstack = stack;
                    best.slot.MarkDirty();
                }
            }

            MarkShapeModified();
        }

        private static readonly string[] ClothingSlots = { "upperbody", "lowerbody", "foot" };

        private void ApplyGenderedAppearance()
        {
            EntityBehaviorExtraSkinnable skin = GetBehavior<EntityBehaviorExtraSkinnable>();
            if (skin == null) return;

            bool female = IsFemale;
            Random rand = World.Rand;

            string[] voices = female ? VoicesFemale : VoicesMale;
            string[] pitches = female ? PitchFemale : PitchMale;

            // Voice parts never change the mesh, so no retesselation and no bleat on spawn.
            skin.selectSkinPart("voicetype", voices[rand.Next(voices.Length)], false, false);
            skin.selectSkinPart("voicepitch", pitches[rand.Next(pitches.Length)], false, false);

            string[] underwear = female ? UnderwearFemale : UnderwearMale;
            skin.selectSkinPart("underwear", underwear[rand.Next(underwear.Length)], false, false);

            string[] hair = female ? HairFemale : HairMale;
            string[] hairExtra = female ? HairExtraFemale : HairExtraMale;

            skin.selectSkinPart("hairbase", hair[rand.Next(hair.Length)], false, false);
            skin.selectSkinPart("hairextra", hairExtra[rand.Next(hairExtra.Length)], false, false);

            if (female)
            {
                skin.selectSkinPart("beard", "none", false, false);
                skin.selectSkinPart("mustache", "none", false, false);
            }

            // One retesselation for the whole set rather than one per part.
            MarkShapeModified();
        }

        /// <summary>
        /// Points the talk util at this villager's instrument and pitch.
        ///
        /// The skin behaviour's own ApplyVoice is hardcoded to EntityPlayer, so it silently
        /// does nothing for us - we have to read the chosen parts back out of the watched
        /// attributes and drive the talk util ourselves.
        /// </summary>
        private void RefreshVoice()
        {
            if (talkUtil == null) return;

            string voiceType = WatchedAttributes.GetString("voicetype", "altoflute");
            string voicePitch = WatchedAttributes.GetString("voicepitch", "medium");

            if (voiceType == appliedVoiceType && voicePitch == appliedVoicePitch) return;
            appliedVoiceType = voiceType;
            appliedVoicePitch = voicePitch;

            talkUtil.soundName = new AssetLocation("game", "sounds/voice/" + voiceType);
            talkUtil.pitchModifier = PitchModifierFor(voicePitch);
            talkUtil.chordDelayMul = 1.1f;
        }

        /// <summary>
        /// Deliberately gentler than the engine's own mapping, which runs 0.6 to 1.4.
        /// Anything above about 1.15 on a brass voice is piercing, and a village means
        /// hearing a lot of these at once.
        /// </summary>
        private static float PitchModifierFor(string pitch)
        {
            switch (pitch)
            {
                case "verylow": return 0.70f;
                case "low": return 0.85f;
                case "medium": return 0.98f;
                case "high": return 1.10f;
                case "veryhigh": return 1.15f;
                default: return 0.98f;
            }
        }

        // --- debug gait driving ----------------------------------------------------
        private float driveRemaining;
        private float driveSpeed;
        private string driveAnim;

        /// <summary>Test hook: walk forward at a set speed for a few seconds.</summary>
        public void DebugDrive(float speed, float seconds)
        {
            driveSpeed = speed;
            driveRemaining = seconds;
            driveAnim = MoveSpeeds.AnimationFor(speed);
            AnimManager?.StartAnimation(driveAnim);
        }

        public override void OnGameTick(float dt)
        {
            base.OnGameTick(dt);

            if (driveRemaining > 0 && World.Side == EnumAppSide.Server)
            {
                driveRemaining -= dt;
                Controls.Forward = true;
                Controls.WalkVector.Set(
                    Math.Sin(Pos.Yaw) * driveSpeed, 0, Math.Cos(Pos.Yaw) * driveSpeed);

                if (driveRemaining <= 0)
                {
                    Controls.Forward = false;
                    Controls.WalkVector.Set(0, 0, 0);
                    AnimManager?.StopAnimation(driveAnim);
                }
            }

            ApplyGrowthScale(dt);

            if (World.Side == EnumAppSide.Client)
            {
                RefreshVoice();
                if (talkUtil != null)
                {
                    // Capped at a second so one long hitch is not fifty rolls' worth in one.
                    talkUtil.idleTalkChance = idleChancePerNominalTick * (Math.Min(dt, 1f) / NominalClientTickSec);
                    talkUtil.OnGameTick(dt);
                }
                return;
            }

            TickWarmth(dt);
            TickWatch(dt);

            // Debug labels have to be pushed as state changes, but once a second is
            // plenty and keeps it off the hot path.
            var mod = ModSystemCache.Get(Api, ref ffMod);
            if (mod != null && mod.DebugLabels)
            {
                debugLabelAccum += dt;
                if (debugLabelAccum >= 1f)
                {
                    debugLabelAccum = 0;
                    RefreshNameTag();
                }
            }

            WatchForStuck(dt);
        }

        // --- the stuck watch, for the mod's log ----------------------------------------

        private float stuckCheckAccum, stuckFor;
        private Vec3d stuckAnchor;
        private string stuckLabel;
        private bool stuckReported;

        /// <summary>
        /// A villager that keeps meaning to walk and has not got a block and a half from
        /// where it last was, for Logging.StuckSeconds of samples in which it was trying, is
        /// written to the log once, and again only after it has really moved. The anchor
        /// survives samples where it is between attempts, because the usual stuck pattern
        /// is walk, fail, wait, walk again from the same spot. Standing still on purpose
        /// (sleeping, talking, working in place) starts the count again.
        /// </summary>
        private void WatchForStuck(float dt)
        {
            stuckCheckAccum += dt;
            if (stuckCheckAccum < 5f) return;
            float step = stuckCheckAccum;
            stuckCheckAccum = 0;
            if (!FFLog.On(FFLog.Cat.Ai) || !Alive) { stuckFor = 0; stuckAnchor = null; stuckReported = false; return; }

            string label = DebugState();
            Vec3d here = Pos.XYZ;
            bool moved = stuckAnchor == null || stuckAnchor.SquareDistanceTo(here) > 2.25;
            bool restingOnPurpose = label.Contains("sleep") || label == "talking" || label.Contains("working (");
            if (moved || restingOnPurpose)
            {
                if (stuckReported && moved && stuckAnchor != null)
                {
                    FFLog.Info(FFLog.Cat.Ai, "{0} is moving again after {1:0}s stuck.", LogName, stuckFor);
                }
                stuckAnchor = here;
                stuckFor = 0;
                stuckReported = false;
                stuckLabel = label;
                return;
            }

            bool trying = (Controls != null && Controls.TriesToMove) || label.Contains("walking") || GotoTarget != null;
            if (!trying) return;
            stuckFor += step;
            if (!stuckReported && stuckFor >= FFConfig.Current.Logging.StuckSeconds)
            {
                stuckReported = true;
                BlockPos p = Pos.AsBlockPos;
                FFLog.Info(FFLog.Cat.Ai, "{0} looks stuck at {1},{2},{3}: trying to walk for {4:0}s without getting anywhere. Was: {5}. Now: {6}. Goto target {7}, last goto result: {8}.",
                    LogName, p.X, p.Y, p.Z, stuckFor, stuckLabel, label,
                    GotoTarget?.ToString() ?? "none", LastGotoResult ?? "none");
            }
        }

        /// <summary>
        /// Suppress the seraph's generic grunt and send a packet instead, so the client can
        /// answer in this villager's own voice. Without this every villager, female
        /// included, makes the same male noise.
        /// </summary>
        public override void PlayEntitySound(string type, IPlayer dualCallByPlayer = null)
        {
            if (World.Side == EnumAppSide.Server)
            {
                if (type == "hurt")
                {
                    (World.Api as ICoreServerAPI).Network
                        .BroadcastEntityPacket(EntityId, (int)EntityServerPacketId.Hurt);
                    return;
                }
                if (type == "death")
                {
                    (World.Api as ICoreServerAPI).Network
                        .BroadcastEntityPacket(EntityId, (int)EntityServerPacketId.Death);
                    return;
                }
            }

            base.PlayEntitySound(type, dualCallByPlayer);
        }

        public override void OnReceivedServerPacket(int packetid, byte[] data)
        {
            base.OnReceivedServerPacket(packetid, data);

            if (packetid == (int)EntityServerPacketId.Hurt)
            {
                if (Alive) talkUtil?.Talk(EnumTalkType.Hurt);
            }
            else if (packetid == (int)EntityServerPacketId.Death)
            {
                talkUtil?.Talk(EnumTalkType.Death);
            }
            else if (packetid == PacketIdUtterance && data != null && data.Length > 0)
            {
                talkUtil?.Talk(ToTalkType((EnumVillagerUtterance)data[0]));
            }
        }

        private static EnumTrade TradeFromCode(string path)
        {
            if (path == null) return EnumTrade.Forager;
            foreach (EnumTrade t in Enum.GetValues<EnumTrade>())
            {
                if (path.EndsWith("-" + t.ToString().ToLowerInvariant(), StringComparison.OrdinalIgnoreCase))
                {
                    return t;
                }
            }
            return EnumTrade.Forager;
        }

        public override string GetInfoText()
        {
            string text = base.GetInfoText();
            text += IsChild
                ? "\nChild, " + Math.Max(0, AgeDays).ToString("0.#") + " days old"
                : "\nTrade: " + Trade;
            if (IsLeaving) text += "\nLeaving: the village could not feed them";
            if (IsCarrying) text += "\nCarrying: " + CarriedCount + "x " + CarriedStack.GetName();
            if (ToolStack != null) text += "\nTool: " + ToolStack.GetName() + " (tier " + ToolTier + ")";
            text += "\nCulture: " + (GetCulture()?.DisplayName ?? CultureCode);
            text += "\nGender: " + (IsFemale ? "female" : "male");
            text += "\nVoice: " + WatchedAttributes.GetString("voicetype", "?")
                  + " (" + WatchedAttributes.GetString("voicepitch", "?") + ")";
            if (VillageId != 0) text += "\nVillage: #" + VillageId;
            return text;
        }
    }
}

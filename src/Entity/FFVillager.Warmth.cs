using System;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Body temperature (BUILD_ORDER E10), worked out the way the game works out a player's.
    ///
    /// The game's own <c>EntityBehaviorBodyTemperature</c> returns at once for anything that
    /// is not a connected player (its updateBodyTemperature, decompiled from 1.22.7), so it
    /// cannot simply be put on a villager. This is the same sum, by the same inputs:
    /// - the air temperature here, now (<c>GetClimateAt</c>), plus the warmth of the clothes
    ///   the villager really wears (<c>IWearable.GetWarmth</c> over the gear inventory,
    ///   armour skipped), measured against the world's <c>bodyTemperatureResistance</c>;
    /// - wind, unless in an enclosed room (the engine's own room test: no exits, or more
    ///   roofed than open), which instead gives +1 an hour;
    /// - every heat source in the room, or within 3 blocks outside one, weighted by the
    ///   engine's distance falloff;
    /// - asleep in an enclosed room it drifts back to normal at no more than 0.15 an hour.
    /// Rising faster than 0.5 an hour counts double; anything between -0.5 and 0 changes
    /// nothing; it stays between 31 and 45. Left out: wetness and sprinting, which a
    /// villager's walk does not produce the way a player's does.
    ///
    /// What it does to a villager is the mod's, not the game's: below normal they work
    /// slower, and four degrees below is what the game calls freezing, counted in hours for
    /// the village's daily tick (which scores exposure and may send them away). The game's
    /// freeze damage is off unless <see cref="FFConfig.WarmthConfig.FreezeDamage"/> is set.
    /// </summary>
    public partial class FFVillager
    {
        private const string AttrBodyTemp = "ffBodyTemp";
        private const string AttrFreezingHours = "ffFreezingHours";
        public const float NormalBodyTemp = 37f;

        private float warmthAccum, freezeDamageAccum;
        private double warmthUpdatedHours = -1;
        private float damagingFreezeHours;

        public float BodyTemperature
        {
            get => WatchedAttributes.GetFloat(AttrBodyTemp, NormalBodyTemp);
            private set => WatchedAttributes.SetFloat(AttrBodyTemp, value);
        }

        /// <summary>Hours spent freezing (four or more below normal) since the village last read it.</summary>
        public float FreezingHours
        {
            get => WatchedAttributes.GetFloat(AttrFreezingHours, 0f);
            set => WatchedAttributes.SetFloat(AttrFreezingHours, Math.Max(0f, value));
        }

        /// <summary>Whether they were in an enclosed room at the last reading.</summary>
        public bool WarmthInRoom { get; private set; }

        /// <summary>The engine's heat-source strength here at the last reading.</summary>
        public float WarmthHeat { get; private set; }

        /// <summary>Share of a warm villager's pace: 1 down to the configured floor at freezing.</summary>
        public float ColdPace
        {
            get
            {
                var cfg = FFConfig.Current.Warmth;
                if (!cfg.Enabled) return 1f;
                float below = NormalBodyTemp - BodyTemperature;
                if (below <= 1f) return 1f;
                return 1f - GameMath.Clamp((below - 1f) / 3f, 0f, 1f) * cfg.PaceCut;
            }
        }

        private void TickWarmth(float dt)
        {
            var cfg = FFConfig.Current.Warmth;
            if (!cfg.Enabled || !Alive) return;
            warmthAccum += dt;

            // The game's own freeze damage, only if asked for: 0.2 every ten seconds once
            // three hours past four degrees below, and only with harsh winters on.
            if (cfg.FreezeDamage && damagingFreezeHours > 3f)
            {
                freezeDamageAccum += dt;
                if (freezeDamageAccum > 10f)
                {
                    freezeDamageAccum = 0;
                    if (World.Config.GetString("harshWinters").ToBool(defaultValue: true))
                        ReceiveDamage(new DamageSource { DamageTier = 0, Source = EnumDamageSource.Weather, Type = EnumDamageType.Frost }, 0.2f);
                }
            }

            if (warmthAccum < cfg.IntervalSec) return;
            warmthAccum = 0;

            long t0 = DevStats.Warmth.Begin();
            try { UpdateWarmth(); }
            finally { DevStats.Warmth.End(t0); }
        }

        private void UpdateWarmth()
        {
            IBlockAccessor ba = World.BlockAccessor;
            var pos = new BlockPos((int)Pos.X, (int)Pos.Y, (int)Pos.Z, Pos.Dimension);
            double nowHours = World.Calendar.TotalHours;
            if (warmthUpdatedHours < 0 || nowHours < warmthUpdatedHours) { warmthUpdatedHours = nowHours; return; }

            ClimateCondition climate = ba.GetClimateAt(pos);
            if (climate == null) return;

            float heat = HeatAt(Api, pos, Pos.X, Pos.Y + 0.9, Pos.Z, out bool inRoom);
            WarmthInRoom = inRoom;
            WarmthHeat = heat;

            float clothing = ClothingWarmth();
            float resistance = World.Config.GetString("bodyTemperatureResistance").ToFloat();
            float felt = climate.Temperature + clothing;
            float off = felt - GameMath.Clamp(felt, resistance, 50f);
            if (off == 0f) off = Math.Max(felt - resistance, 0f);
            float drift = GameMath.Clamp(off / 6f, -6f, 6f);

            float change = heat + (inRoom ? 1f : (-(float)Math.Max((ba.GetWindSpeedAt(pos).Length() - 0.15) * 2.0, 0.0) + drift));
            if (MountedOn?.MountSupplier is BlockEntityBed)
            {
                bool underSky = ba.GetRainMapHeightAt(pos) <= pos.Y;
                if (inRoom) change = GameMath.Clamp(NormalBodyTemp - BodyTemperature, -0.15f, 0.15f);
                else if (!underSky) change += 1f;
            }

            float hours = (float)(nowHours - warmthUpdatedHours);
            if (hours <= 0.01f) return;
            warmthUpdatedHours = nowHours;
            hours = Math.Min(hours, 24f);
            WearClothes(hours);

            if (change < -0.5f || change > 0f)
            {
                if (change > 0.5f) change *= 2f;
                BodyTemperature = GameMath.Clamp(BodyTemperature + change * hours, 31f, 45f);
            }

            if (NormalBodyTemp - BodyTemperature > 4f)
            {
                damagingFreezeHours += hours;
                FreezingHours += hours;
            }
            else damagingFreezeHours = 0f;
        }

        /// <summary>
        /// The engine's getNearHeatSourceStrength, for this spot: every IHeatSource in the
        /// room, or within 3 blocks outside one, each weighted min(1, 9 / (8 + d^p)) where d
        /// is the squared distance to its nearer edge and p is 0.875 in a room, 1.25 outside.
        /// </summary>
        public static float HeatAt(ICoreAPI api, BlockPos pos, double px, double py, double pz, out bool inRoom)
        {
            inRoom = false;
            IWorldAccessor world = api.World;
            var rooms = api.ModLoader.GetModSystem<RoomRegistry>();
            Room room = rooms?.GetRoomForPosition(pos);
            if (room != null) inRoom = room.ExitCount == 0 || room.SkylightCount < room.NonSkylightCount;

            double power = inRoom ? 0.875 : 1.25;
            BlockPos min, max;
            if (inRoom && room.Location.SizeX >= 1 && room.Location.SizeY >= 1 && room.Location.SizeZ >= 1)
            {
                min = new BlockPos(room.Location.MinX, room.Location.MinY, room.Location.MinZ, pos.dimension);
                max = new BlockPos(room.Location.MaxX, room.Location.MaxY, room.Location.MaxZ, pos.dimension);
            }
            else
            {
                min = pos.AddCopy(-3, -3, -3);
                max = pos.AddCopy(3, 3, 3);
            }

            float strength = 0f;
            var tmp = new BlockPos(pos.dimension);
            world.BlockAccessor.WalkBlocks(min, max, (block, x, y, z) =>
            {
                IHeatSource source = block.GetInterface<IHeatSource>(world, tmp.Set(x, y, z));
                if (source == null) return;
                float near = Math.Min(1f, 9f / (8f + (float)Math.Pow(tmp.DistanceSqToNearerEdge(px, py, pz), power)));
                strength += source.GetHeatStrength(world, tmp, pos) * near;
            });
            return strength;
        }

        /// <summary>
        /// Clothes wear as a player's do (EntityBehaviorBodyTemperature): hours / 1296 off each
        /// garment that is not armour, while its wearer is moving. The engine asks whether the
        /// player moved in the last three seconds; a villager walking or trying to is the same.
        /// Not written to the watched attributes: condition shows only in a tooltip, and the
        /// save writes the inventory anyway.
        /// </summary>
        private void WearClothes(float hours)
        {
            var cfg = FFConfig.Current.Clothes;
            if (!cfg.Enabled || !cfg.Wear || hours <= 0) return;
            if (GotoTarget == null && !Controls.TriesToMove) return;
            var inv = GetBehavior<EntityBehaviorSeraphInventory>()?.Inventory;
            if (inv == null) return;
            float change = -hours / 1296f;
            VillageRegistry reg = Api?.ModLoader?.GetModSystem<VillageRegistry>();
            for (int i = 0; i < inv.Count; i++)
            {
                ItemSlot slot = inv[i];
                if (slot == null || slot.Empty) continue;
                IWearable w = slot.Itemstack.Collectible.GetCollectibleInterface<IWearable>();
                IWearableStatsSupplier stats = slot.Itemstack.Collectible.GetCollectibleInterface<IWearableStatsSupplier>();
                if (w == null || stats == null || stats.IsArmorType(slot)) continue;
                // Never worn past the point of replacing where nobody can make a new one.
                float cond = slot.Itemstack.Attributes.GetFloat("condition", 1f);
                float step = change;
                int gs = VillageRegistry.GarmentSlotOfIndex(i);
                if (gs < 0 || reg == null || VillageId == 0 || !reg.CanReplaceGarment(VillageId, gs))
                {
                    if (cond <= cfg.ReplaceBelow) continue;
                    step = Math.Max(change, cfg.ReplaceBelow - cond);
                }
                w.ChangeCondition(slot, step);
            }
        }

        /// <summary>The warmth of what they wear, the way the game sums a player's: wearables that are not armour.</summary>
        private float ClothingWarmth()
        {
            var inv = GetBehavior<EntityBehaviorSeraphInventory>()?.Inventory;
            if (inv == null) return 0f;
            float sum = 0f;
            foreach (ItemSlot slot in inv)
            {
                if (slot == null || slot.Empty) continue;
                IWearable w = slot.Itemstack.Collectible.GetCollectibleInterface<IWearable>();
                IWearableStatsSupplier stats = slot.Itemstack.Collectible.GetCollectibleInterface<IWearableStatsSupplier>();
                if (w != null && stats != null && !stats.IsArmorType(slot)) sum += w.GetWarmth(slot);
            }
            return sum;
        }
    }
}

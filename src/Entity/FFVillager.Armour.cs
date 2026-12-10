using System;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// A guard's armour (E12). The game only ever applies armour to players: the damage
    /// reduction lives in ModSystemWearableStats.handleDamaged, which is hooked onto each
    /// player's health behaviour as they join, so armour on anything else is a costume.
    /// This is that same reduction, reproduced line for line from the 1.22.7 code, for a
    /// villager wearing armour in the gear inventory's three armour slots.
    ///
    /// What it leaves out: shields (no villager holds one), the clothing tear a player's
    /// unarmoured hit causes, and armour's walk speed penalty (updateWearableStats is also
    /// player only), so a guard in chain walks as fast as one without.
    /// </summary>
    public partial class FFVillager
    {
        /// <summary>The gear inventory's armour slots, head, body and legs (EnumCharacterDressType 12 to 14).</summary>
        public static readonly EnumCharacterDressType[] ArmourSlots =
        {
            EnumCharacterDressType.ArmorHead, EnumCharacterDressType.ArmorBody, EnumCharacterDressType.ArmorLegs
        };

        /// <summary>The armour item code's bodypart for each of <see cref="ArmourSlots"/>.</summary>
        public static readonly string[] ArmourParts = { "head", "body", "legs" };

        private InventoryBase GearInventory => GetBehavior<EntityBehaviorSeraphInventory>()?.Inventory;

        /// <summary>The slot holding one armour part (0 head, 1 body, 2 legs), or null.</summary>
        public ItemSlot ArmourSlot(int part)
        {
            InventoryBase inv = GearInventory;
            int i = (int)ArmourSlots[part];
            return inv == null || i >= inv.Count ? null : inv[i];
        }

        /// <summary>The armour worn on one part, or null.</summary>
        /// <remarks>
        /// A piece worn to nothing counts as bare. The game's wearable behaviour stops
        /// durability at 0 and keeps the piece in the slot (CollectibleBehaviorWearable.OnDamageItem
        /// prevents the default break), where it protects nothing; read as worn, it would never
        /// be replaced.
        /// </remarks>
        public Item ArmourOn(int part)
        {
            ItemStack s = ArmourSlot(part)?.Itemstack;
            if (s?.Collectible == null) return null;
            if (s.Collectible.GetMaxDurability(s) > 0 && s.Collectible.GetRemainingDurability(s) <= 0) return null;
            return s.Collectible as Item;
        }

        /// <summary>Writes the gear inventory to the watched attributes, so clients and the save see it, and redraws.</summary>
        public void ArmourChanged()
        {
            GetBehavior<EntityBehaviorSeraphInventory>()?.storeInv();
            MarkShapeModified();
        }

        /// <summary>
        /// ModSystemWearableStats.handleDamaged without the shield: only blunt, piercing and
        /// slashing attacks, not internal or suicide damage; one armour slot is hit, head 20%,
        /// body 50%, legs 30%; a piece with durability left takes off its flat reduction and
        /// then its relative protection, both weakened per damage tier above its protection
        /// tier, and wears by the same rounded amount the game wears a player's.
        /// </summary>
        private float ArmourReduces(DamageSource src, float damage)
        {
            if (src == null || damage <= 0) return damage;
            EnumDamageType type = src.Type;
            if (type != EnumDamageType.BluntAttack && type != EnumDamageType.PiercingAttack && type != EnumDamageType.SlashingAttack) return damage;
            if (src.Source == EnumDamageSource.Internal || src.Source == EnumDamageSource.Suicide) return damage;

            double roll = World.Rand.NextDouble();
            int part = (roll -= 0.2) < 0 ? 0 : (roll -= 0.5) < 0 ? 1 : 2;
            ItemSlot slot = ArmourSlot(part);
            if (slot == null || slot.Empty) return damage;
            CollectibleObject armour = slot.Itemstack.Collectible;
            IWearableStatsSupplier stats = armour.GetCollectibleInterface<IWearableStatsSupplier>();
            if (stats == null || !stats.IsArmorType(slot) || armour.GetRemainingDurability(slot.Itemstack) <= 0) return damage;

            ProtectionModifiers mods = stats.GetProtectionModifiers(slot);
            if (mods == null) return damage;
            int damageTier = src.DamageTier;
            float flat = mods.FlatDamageReduction;
            float relative = mods.RelativeProtection;
            for (int t = 1; t <= damageTier; t++)
            {
                bool above = t > mods.ProtectionTier;
                float flatLoss = At(mods.PerTierFlatDamageReductionLoss, above ? 1 : 0);
                float relLoss = At(mods.PerTierRelativeProtectionLoss, above ? 1 : 0);
                if (above && mods.HighDamageTierResistant) { flatLoss /= 2f; relLoss /= 2f; }
                flat -= flatLoss;
                relative *= 1f - relLoss;
            }
            float wear = 0.5f + damage * Math.Max(0.5f, (damageTier - mods.ProtectionTier) * 3);
            int amount = GameMath.RoundRandom(World.Rand, wear);
            damage = Math.Max(0f, damage - flat);
            damage *= 1f - Math.Max(0f, relative);

            armour.DamageItem(World, this, slot, amount);
            if (slot.Empty || armour.GetRemainingDurability(slot.Itemstack) <= 0)
            {
                World.PlaySoundAt(new AssetLocation("sounds/effect/toolbreak"), this);
                FFLog.Info(FFLog.Cat.Work, "{0}'s {1} armour is worn through.", LogName, ArmourParts[part]);
                ArmourChanged();
            }
            else GetBehavior<EntityBehaviorSeraphInventory>()?.storeInv();   // wear only: no redraw
            return damage;
        }

        private static float At(float[] a, int i) => a != null && i < a.Length ? a[i] : 0f;

        /// <summary>
        /// A dead guard's armour falls where they fell. The gear inventory is not dropped by the
        /// game for a villager (seraphinventory has no dropContentsOnDeath), so without this the
        /// village's metal went into the ground with them and nobody could pick it up.
        /// Clothes stay on: they are the wardrobe's, not the store's.
        /// </summary>
        private void DropArmour()
        {
            bool any = false;
            for (int p = 0; p < ArmourSlots.Length; p++)
            {
                ItemSlot slot = ArmourSlot(p);
                if (slot == null || slot.Empty) continue;
                World.SpawnItemEntity(slot.Itemstack, Pos.XYZ);
                slot.Itemstack = null;
                slot.MarkDirty();
                any = true;
            }
            if (any) ArmourChanged();
        }
    }
}

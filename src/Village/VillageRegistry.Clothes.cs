using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The clothier and the leatherworker (E7a, Corey). Villagers' clothes wear as a player's
    /// do (FFVillager.WearClothes), and warmth falls once a garment is under half condition, so
    /// a village needs new clothes or its people go cold (E10) and leave.
    ///
    /// **What gets made.** For each body slot (upper body, lower body, feet), the warmest
    /// garment in the village culture's own wardrobe that the game's grid recipes can price in
    /// full. A garment whose top recipe takes leather, hide or fur is the leatherworker's (the
    /// Tanner trade); the rest are the clothier's. Each maker makes only their own kind, so a
    /// slot whose wardrobe has nothing of one kind waits for the other maker. Every vanilla
    /// culture has a craftable cloth garment for every slot; Emberkin have no leather ones, so
    /// their leatherworker makes only jerkins. Norse boots are all fur or leather, so a Norse
    /// village has new boots only once it has a leatherworker.
    ///
    /// **Priced from the recipe**, per pool, like the guards' armour (VillageRegistry.Armour),
    /// and new clothes are made at full condition: the game gives a garment with no condition a
    /// random 0 to 0.4 the first time it is worn.
    ///
    /// **The clothes store** (<see cref="Village.ClothesStore"/>) holds finished garments as
    /// whole stacks, at most <c>Clothes.PerSlotInStore</c> per slot. A villager whose garment
    /// in a slot is under <c>Clothes.ReplaceBelow</c>, or who has none, walks to the
    /// storehouse off duty and changes (fffetchtool); the worn one is rags.
    ///
    /// The leatherworker also makes leather jerkins (body and legs) for guards in a village
    /// with no metal to make chain from (VillageRegistry.Armour).
    /// </summary>
    public partial class VillageRegistry
    {
        /// <summary>Wardrobe slot names, and the gear inventory slot each one is.</summary>
        public static readonly string[] GarmentSlots = { "upperbody", "lowerbody", "foot" };
        private static readonly EnumCharacterDressType[] GarmentDress =
            { EnumCharacterDressType.UpperBody, EnumCharacterDressType.LowerBody, EnumCharacterDressType.Foot };

        /// <summary>Per item id: whether its recipe is leatherwork. Cached: a fact about the content.</summary>
        private readonly Dictionary<int, bool> leatherwork = new Dictionary<int, bool>();

        /// <summary>Whether a maker of this trade makes clothes at all.</summary>
        public static bool IsGarmentMaker(EnumTrade t) => t == EnumTrade.Clothier || t == EnumTrade.Tanner;

        private static ItemSlot GarmentSlot(FFVillager who, int slot)
        {
            InventoryBase inv = who?.GetBehavior<EntityBehaviorSeraphInventory>()?.Inventory;
            int i = (int)GarmentDress[slot];
            return inv == null || i >= inv.Count ? null : inv[i];
        }

        private static float Condition(ItemStack s) => s?.Attributes?.GetFloat("condition", 1f) ?? 0f;

        private static float MaxWarmth(Item it) => it?.Attributes?["warmth"].AsFloat(0f) ?? 0f;

        /// <summary>Whether a garment's top recipe takes leather, hide or fur.</summary>
        private bool IsLeatherwork(Item it)
        {
            if (leatherwork.TryGetValue(it.ItemId, out bool known)) return known;
            bool leather = false;
            var table = sapi.ModLoader.GetModSystem<ResourceTable>();
            if (table != null)
                foreach (GridRecipe r in table.GridRecipesMaking(it))
                {
                    if (r?.ResolvedIngredients == null) continue;
                    foreach (CraftingRecipeIngredient ing in r.ResolvedIngredients)
                    {
                        string code = ing?.ResolvedItemStack?.Collectible?.Code?.Path ?? ing?.Code?.Path ?? "";
                        if (code.Contains("leather") || code.Contains("hide") || code.Contains("pelt") || code.Contains("fur")) { leather = true; break; }
                    }
                    if (leather) break;
                }
            leatherwork[it.ItemId] = leather;
            return leather;
        }

        /// <summary>
        /// The garment this maker makes for a slot in this village: the warmest of their own
        /// kind in the culture's wardrobe that can be priced, or null.
        /// </summary>
        public Item GarmentFor(Village v, int slot, EnumTrade maker)
        {
            if (v == null || !IsGarmentMaker(maker)) return null;
            Culture culture = sapi.ModLoader.GetModSystem<CultureSystem>()?.Get(v.CultureCode);
            if (culture?.Wardrobe == null || !culture.Wardrobe.TryGetValue(GarmentSlots[slot], out string[] pool) || pool == null) return null;
            Item best = null;
            foreach (string code in pool)
            {
                if (string.IsNullOrEmpty(code)) continue;
                Item it = ItemFor("game:" + code);
                if (it == null || MaxWarmth(it) <= 0 || SlotOfGarment(it) != slot) continue;
                if (IsLeatherwork(it) != (maker == EnumTrade.Tanner)) continue;
                if (!ArmourCost(it, out _)) continue;
                if (best == null || MaxWarmth(it) > MaxWarmth(best)) best = it;
            }
            return best;
        }

        /// <summary>The store's garments, decoded; undecodable entries dropped, so indices match <see cref="Village.ClothesStore"/>.</summary>
        private List<ItemStack> ClothesInStore(Village v)
        {
            var list = new List<ItemStack>();
            if (v == null) return list;
            v.ClothesStore ??= new List<string>();
            for (int i = v.ClothesStore.Count - 1; i >= 0; i--)
            {
                ItemStack s = Decode(v.ClothesStore[i]);
                if (s == null) { v.ClothesStore.RemoveAt(i); continue; }
                list.Insert(0, s);
            }
            return list;
        }

        /// <summary>Which garment slot an item fits, by the wearable's dress type, or -1.</summary>
        private static int SlotOfGarment(Item it)
        {
            string type = it?.Attributes?["clothescategory"].AsString(null);
            if (type == null) return -1;
            for (int i = 0; i < GarmentSlots.Length; i++)
                if (string.Equals(type, GarmentSlots[i], StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        /// <summary>Whether this villager needs a garment in a slot: none, or worn under ReplaceBelow.</summary>
        private static bool NeedsGarment(FFVillager who, int slot)
        {
            ItemSlot s = GarmentSlot(who, slot);
            if (s == null) return false;
            return s.Empty || Condition(s.Itemstack) < FFConfig.Current.Clothes.ReplaceBelow;
        }

        private int GarmentsLeftToday(Village v, EnumTrade maker)
        {
            int today = (int)sapi.World.Calendar.TotalDays;
            if (v.GarmentDay != today) { v.GarmentDay = today; v.ClothierMadeToday = 0; v.TannerMadeToday = 0; }
            int makers = 0;
            foreach (FFVillager m in LoadedMembers(v.Id))
                if (m != null && m.Alive && m.Trade == maker && !m.IsChild && !m.IsLeaving) makers++;
            int made = maker == EnumTrade.Tanner ? v.TannerMadeToday : v.ClothierMadeToday;
            return Math.Max(0, makers * FFConfig.Current.Clothes.PiecesPerDayPerMaker - made);
        }

        /// <summary>
        /// The next garment this maker should make, or null: for a loaded villager who needs one
        /// in a slot the store has nothing waiting for, of this maker's kind, paid for now.
        /// </summary>
        public Item NextGarmentJob(Village v, EnumTrade maker)
        {
            var cfg = FFConfig.Current.Clothes;
            if (v == null || !cfg.Enabled || !IsGarmentMaker(maker) || GarmentsLeftToday(v, maker) <= 0) return null;
            List<ItemStack> store = ClothesInStore(v);
            var waiting = new int[GarmentSlots.Length];
            foreach (ItemStack s in store) { int sl = SlotOfGarment(s.Collectible as Item); if (sl >= 0) waiting[sl]++; }

            var need = new int[GarmentSlots.Length];
            foreach (FFVillager m in LoadedMembers(v.Id))
            {
                // Children do not fetch (fffetchtool is a worker's task), so they are not counted.
                if (m == null || !m.Alive || m.IsLeaving || m.IsChild) continue;
                for (int sl = 0; sl < GarmentSlots.Length; sl++) if (NeedsGarment(m, sl)) need[sl]++;
            }
            for (int sl = 0; sl < GarmentSlots.Length; sl++)
            {
                if (need[sl] <= waiting[sl] || waiting[sl] >= cfg.PerSlotInStore) continue;
                Item want = GarmentFor(v, sl, maker);
                if (want == null || !CanAffordPiece(v, want, 0f)) continue;
                return want;
            }
            return null;
        }

        /// <summary>Whether every pool the piece's recipe takes can be paid, with a reserve of metal kept back.</summary>
        private bool CanAffordPiece(Village v, Item piece, float metalReserve)
        {
            if (!ArmourCost(piece, out float[] cost)) return false;
            for (int i = 0; i < cost.Length; i++)
            {
                float need = cost[i] + (i == (int)EnumVillageResource.Metal ? Math.Max(0f, metalReserve) : 0f)
                    + (i == (int)EnumVillageResource.Cloth ? FFConfig.Current.Clothes.ClothReserve : 0f);
                if (cost[i] > 0 && !v.Ledger.CanAfford((EnumVillageResource)i, need)) return false;
            }
            return true;
        }

        /// <summary>A maker's finished garment, paid for and put in the clothes store at full condition.</summary>
        public bool MakeGarment(Village v, EnumTrade maker, Item piece, out string outcome)
        {
            outcome = null;
            if (GarmentsLeftToday(v, maker) <= 0) { outcome = "has made their clothes for today"; return false; }
            if (piece == null || !ArmourCost(piece, out float[] cost)) { outcome = "no price for it"; return false; }
            if (!CanAffordPiece(v, piece, 0f)) { outcome = "cannot afford a " + piece.Code.Path + " (" + DescribeCost(cost) + ")"; return false; }
            int sl = SlotOfGarment(piece);
            int waiting = 0;
            foreach (ItemStack s in ClothesInStore(v)) if (SlotOfGarment(s.Collectible as Item) == sl) waiting++;
            if (sl < 0 || waiting >= FFConfig.Current.Clothes.PerSlotInStore) { outcome = "the store has enough of those"; return false; }
            for (int i = 0; i < cost.Length; i++)
                if (cost[i] > 0) v.Ledger.Withdraw((EnumVillageResource)i, cost[i]);
            RefreshStorehouse(v);
            var stack = new ItemStack(piece);
            stack.Attributes.SetFloat("condition", 1f);
            v.ClothesStore.Add(Encode(stack));
            if (maker == EnumTrade.Tanner) v.TannerMadeToday++; else v.ClothierMadeToday++;
            outcome = "made a " + piece.Code.Path + " for " + DescribeCost(cost);
            FFLog.Village(v, FFLog.Cat.Ledger, "{0}'s {1} {2}.", v.Name, FFVillager.TradeLabel(maker), outcome);
            return true;
        }

        private readonly Dictionary<(long, int), (double at, bool can)> canReplace = new Dictionary<(long, int), (double, bool)>();

        /// <summary>
        /// Whether a garment for this slot can be made in this village: a grown maker of either
        /// kind is loaded whose kind the wardrobe has a priceable garment of, with a station in
        /// its workshop and the store able to pay for it now. Without one,
        /// clothes stop wearing at ReplaceBelow (FFVillager.WearClothes), or a village with no
        /// maker, which is every village below tier 2, would freeze in rags. Kept a minute.
        /// </summary>
        public bool CanReplaceGarment(long villageId, int slot)
        {
            double now = sapi.World.ElapsedMilliseconds / 1000.0;
            if (canReplace.TryGetValue((villageId, slot), out var c) && now - c.at < 60) return c.can;
            bool can = false;
            Village v = Get(villageId);
            if (v != null)
                foreach (FFVillager m in LoadedMembers(villageId))
                    if (m != null && m.Alive && !m.IsChild && !m.IsLeaving && IsGarmentMaker(m.Trade) && GarmentFor(v, slot, m.Trade) is Item g
                        // With somewhere to make it and the cloth to pay for it, or a maker with no
                        // shop or no cloth would let the village wear to rags.
                        && WorkshopStations(v, m.Trade, loadedOnly: false).Count > 0 && CanAffordPiece(v, g, 0f))
                    { can = true; break; }
            canReplace[(villageId, slot)] = (now, can);
            return can;
        }

        /// <summary>Which garment slot a gear inventory slot index is, or -1.</summary>
        public static int GarmentSlotOfIndex(int index)
        {
            for (int i = 0; i < GarmentDress.Length; i++) if ((int)GarmentDress[i] == index) return i;
            return -1;
        }

        /// <summary>Whether the store holds a garment for a slot this villager needs.</summary>
        public bool GarmentWaitingFor(Village v, FFVillager who)
        {
            if (v?.ClothesStore == null || v.ClothesStore.Count == 0 || who == null || !FFConfig.Current.Clothes.Enabled) return false;
            foreach (ItemStack s in ClothesInStore(v))
            {
                int sl = SlotOfGarment(s.Collectible as Item);
                if (sl >= 0 && NeedsGarment(who, sl)) return true;
            }
            return false;
        }

        /// <summary>
        /// Changes into what the store holds for each slot this villager needs. The worn garment
        /// is rags. Only ever called with them at the storehouse.
        /// </summary>
        public bool TryChangeClothes(Village v, FFVillager who, out string outcome)
        {
            outcome = "nothing in the clothes store for them";
            if (v == null || who == null) return false;
            List<ItemStack> store = ClothesInStore(v);
            var notes = new List<string>();
            for (int sl = 0; sl < GarmentSlots.Length; sl++)
            {
                if (!NeedsGarment(who, sl)) continue;
                ItemSlot slot = GarmentSlot(who, sl);
                int pick = -1;
                for (int i = 0; i < store.Count; i++)
                {
                    if (store[i] == null || SlotOfGarment(store[i].Collectible as Item) != sl) continue;
                    if (pick < 0 || MaxWarmth(store[i].Collectible as Item) > MaxWarmth(store[pick].Collectible as Item)) pick = i;
                }
                if (pick < 0) continue;
                slot.Itemstack = store[pick];
                slot.MarkDirty();
                notes.Add(store[pick].Collectible.Code.Path);
                store[pick] = null;
            }
            if (notes.Count == 0) return false;
            v.ClothesStore.Clear();
            foreach (ItemStack s in store) if (s != null) v.ClothesStore.Add(Encode(s));
            who.ArmourChanged();   // writes the gear inventory and redraws
            outcome = "changed into a new " + string.Join(", ", notes);
            FFLog.VillageVerbose(v, FFLog.Cat.People, "{0} {1}.", NameOf(who), outcome);
            return true;
        }
    }
}

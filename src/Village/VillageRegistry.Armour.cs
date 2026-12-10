using System;
using System.Collections.Generic;
using Vintagestory.API.Common;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Guard armour made by the smith (E12). A guard wears the game's own armour, of the
    /// construction <c>Guards.ArmourConstruction</c> (chain) in the best metal the village's
    /// tier allows for a guard's weapon, so a copper-spear village arms in copper chain.
    ///
    /// **Priced from the game's recipe, in two pools.** Chain armour is metal chain on a
    /// leather jerkin, so a piece costs its chain in metal and its leather in cloth, each
    /// ingredient at the storehouse's own price (the higher of its weight and its cost to
    /// make). A piece whose recipe cannot be priced in full is never made: a gap would make
    /// it cheap.
    ///
    /// **The armour store** (<see cref="Village.ArmourStore"/>) holds whole item stacks,
    /// wear and all, so a piece taken off a guard who changes trade goes back as worn as it
    /// was. A guard walks to the storehouse to put a piece on (fffetchtool), as for a tool.
    ///
    /// The smith makes armour only when no worker needs a tool, out of the same daily count,
    /// at most <c>Guards.ArmourPiecesPerDay</c> a day, and always keeps
    /// <c>Villager.SmithUpgradeMetalReserve</c> metal back. Nothing reserves what a building
    /// still to be paid for will need: a site pays in one go, so there is no queue to read.
    /// </summary>
    public partial class VillageRegistry
    {
        /// <summary>Each armour item's cost per pool, worked out once. Null: cannot be priced.</summary>
        private readonly Dictionary<int, float[]> armourCost = new Dictionary<int, float[]>();

        /// <summary>The piece a guard of this village should wear on a part (0 head, 1 body, 2 legs), or null.</summary>
        public Item ArmourFor(Village v, int part)
        {
            var cfg = FFConfig.Current.Guards;
            if (v == null || !cfg.Enabled || !cfg.ArmourFromSmith) return null;
            var catalogue = sapi.ModLoader.GetModSystem<WorldCatalogue>();
            // The metal the village's tier allows a guard's weapon: the same ladder as tools.
            Item weapon = catalogue?.ToolFor(EnumTrade.Spearman, v.Tier, metalAllowed: true);
            if (weapon == null || !WorldCatalogue.IsMetal(weapon) || WorldCatalogue.Rank(weapon) < 2) return null;
            string metal = weapon.Variant?["metal"] ?? weapon.Variant?["material"];
            if (string.IsNullOrEmpty(metal)) return null;
            return ItemFor("game:armor-" + FFVillager.ArmourParts[part] + "-" + cfg.ArmourConstruction + "-" + metal);
        }

        /// <summary>What one piece costs, per pool, from the game's grid recipes.</summary>
        public bool ArmourCost(Item piece, out float[] cost)
        {
            cost = null;
            if (piece == null) return false;
            if (armourCost.TryGetValue(piece.ItemId, out cost)) return cost != null;
            var table = sapi.ModLoader.GetModSystem<ResourceTable>();
            cost = table == null ? null : CostByPool(table, piece, 0);
            armourCost[piece.ItemId] = cost;
            if (cost == null)
                FFLog.Info(FFLog.Cat.Ledger, "No full price for {0} from its recipes, so no smith will make it.", piece.Code);
            else
                FFLog.Verbose(FFLog.Cat.Ledger, "{0} costs {1}.", piece.Code, DescribeCost(cost));
            return cost != null;
        }

        /// <summary>
        /// The cheapest grid recipe for a thing, added up per pool. An ingredient the store
        /// classifies is charged at its withdraw price to its pool; one it does not (a leather
        /// jerkin) is priced through its own recipes, a few levels down. Any ingredient that
        /// cannot be priced sinks that recipe.
        /// </summary>
        private static float[] CostByPool(ResourceTable table, CollectibleObject obj, int depth)
        {
            if (obj == null || depth > 3) return null;
            float[] best = null;
            float bestSum = float.MaxValue;
            foreach (GridRecipe r in table.GridRecipesMaking(obj))
            {
                if (r?.ResolvedIngredients == null) continue;
                var totals = new float[VillageResources.Count];
                bool ok = true, any = false;
                foreach (CraftingRecipeIngredient ing in r.ResolvedIngredients)
                {
                    if (ing == null || ing.IsTool || !ing.Consume || ing.ReturnedStack != null) continue;
                    CollectibleObject c = ing.ResolvedItemStack?.Collectible;
                    if (c == null && !table.CheapestMatch(ing, out c, out _)) { ok = false; break; }
                    if (c == null || c == obj) { ok = false; break; }
                    int q = Math.Max(1, ing.Quantity);
                    var stack = new ItemStack(c);
                    EnumVillageResource? pool = table.Classify(stack);
                    if (pool is EnumVillageResource p)
                    {
                        float per = table.WithdrawPrice(stack, p);
                        if (!(per > 0) || !float.IsFinite(per)) { ok = false; break; }
                        totals[(int)p] += per * q;
                        any = true;
                        continue;
                    }
                    float[] sub = CostByPool(table, c, depth + 1);
                    if (sub == null) { ok = false; break; }
                    for (int i = 0; i < totals.Length; i++) totals[i] += sub[i] * q;
                    any = true;
                }
                if (!ok || !any) continue;
                int made = Math.Max(1, r.Output?.ResolvedItemStack?.StackSize ?? r.Output?.Quantity ?? 1);
                float sum = 0;
                for (int i = 0; i < totals.Length; i++) { totals[i] /= made; sum += totals[i]; }
                if (sum > 0 && float.IsFinite(sum) && sum < bestSum) { bestSum = sum; best = totals; }
            }
            return best;
        }

        private static string DescribeCost(float[] cost)
        {
            var parts = new List<string>();
            for (int i = 0; i < cost.Length; i++)
                if (cost[i] > 0) parts.Add(cost[i].ToString("0.#") + " " + ((EnumVillageResource)i).ToString().ToLowerInvariant());
            return string.Join(", ", parts);
        }

        /// <summary>Whether the village can pay for a piece now, with the smith's metal reserve kept back.</summary>
        private bool CanAffordArmour(Village v, Item piece, out float[] cost)
        {
            if (!ArmourCost(piece, out cost)) return false;
            float reserve = Math.Max(0f, FFConfig.Current.Villager.SmithUpgradeMetalReserve);
            for (int i = 0; i < cost.Length; i++)
            {
                // Cloth kept back as clothes keep it (E7a): a jerkin or chain's leather must not
                // take the last of it and leave nobody's clothes replaceable.
                float need = cost[i] + (i == (int)EnumVillageResource.Metal ? reserve : 0f)
                    + (i == (int)EnumVillageResource.Cloth && FFConfig.Current.Clothes.Enabled ? FFConfig.Current.Clothes.ClothReserve : 0f);
                if (cost[i] > 0 && !v.Ledger.CanAfford((EnumVillageResource)i, need)) return false;
            }
            return true;
        }

        /// <summary>The armour store's pieces, decoded. Undecodable entries are dropped from the store.</summary>
        private List<ItemStack> ArmourInStore(Village v)
        {
            var list = new List<ItemStack>();
            if (v == null) return list;
            v.ArmourStore ??= new List<string>();
            for (int i = v.ArmourStore.Count - 1; i >= 0; i--)
            {
                ItemStack s = Decode(v.ArmourStore[i]);
                if (s == null) { v.ArmourStore.RemoveAt(i); continue; }
                list.Insert(0, s);
            }
            return list;
        }

        private static int PartOf(Item piece)
        {
            string bp = piece?.Variant?["bodypart"];
            return Array.IndexOf(FFVillager.ArmourParts, bp);
        }

        private static bool Worn(ItemStack s)
        {
            int max = s.Collectible.GetMaxDurability(s);
            return max > 0 && s.Collectible.GetRemainingDurability(s) <= 0;
        }

        /// <summary>
        /// The next piece the smith should make, or null: a piece for a loaded grown guard who
        /// has nothing on that part and nothing waiting in the store, then a better metal for
        /// one wearing a worse. Never past <c>Guards.ArmourStoreCap</c> pieces in the store.
        /// </summary>
        /// <param name="maker">Smith for chain; Tanner, the leatherworker, for a leather jerkin on a bare body or legs when chain cannot be had (E7a).</param>
        public Item NextArmourJob(Village v, EnumTrade maker = EnumTrade.Smith)
        {
            if (v == null) return null;
            var cfg = FFConfig.Current.Guards;
            if (!cfg.Enabled || !cfg.ArmourFromSmith) return null;
            if (ArmourLeftToday(v) <= 0) return null;
            if (maker == EnumTrade.Tanner && GarmentsLeftToday(v, EnumTrade.Tanner) <= 0) return null;
            List<ItemStack> store = ArmourInStore(v);
            if (store.Count >= cfg.ArmourStoreCap && ScrapCandidate(v, store) < 0) return null;

            Item upgrade = null;
            var used = new bool[store.Count];
            foreach (FFVillager m in LoadedMembers(v.Id))
            {
                if (m == null || !m.Alive || m.IsChild || m.IsLeaving || !FFVillager.IsGuard(m.Trade)) continue;
                for (int part = 0; part < FFVillager.ArmourParts.Length; part++)
                {
                    if (m.ArmourSlot(part) == null) continue;
                    Item want = maker == EnumTrade.Tanner ? JerkinFor(v, part) : ArmourFor(v, part);
                    if (want == null) continue;
                    Item on = m.ArmourOn(part);
                    if (maker == EnumTrade.Tanner && on != null) continue;   // a jerkin is for a bare part only
                    if (on != null && !Better(want, on)) continue;
                    // Covered by a piece in the store at least as good as what they have on.
                    int cover = -1;
                    for (int i = 0; i < store.Count; i++)
                    {
                        if (used[i] || !(store[i].Collectible is Item s) || PartOf(s) != part) continue;
                        if (on == null || Better(s, on)) { cover = i; break; }
                    }
                    if (cover >= 0) { used[cover] = true; continue; }
                    if (!CanAffordArmour(v, want, out _)) continue;
                    if (on == null) return want;
                    upgrade ??= want;
                }
            }
            return upgrade;
        }

        /// <summary>
        /// A leather jerkin for a body or legs (the game has no jerkin helmet), when the village
        /// cannot have chain there: no metal at its tier, no smith at work, or chain it cannot pay
        /// for. Chain replaces it later through the smith's upgrade, since leather ranks below metal.
        /// </summary>
        public Item JerkinFor(Village v, int part)
        {
            if (part == 0 || !FFConfig.Current.Clothes.Enabled) return null;
            Item chain = ArmourFor(v, part);
            if (chain != null && SmithAtWork(v) && CanAffordArmour(v, chain, out _)) return null;
            if (!FFConfig.Current.Guards.Enabled || !FFConfig.Current.Guards.ArmourFromSmith) return null;
            return ItemFor("game:armor-" + FFVillager.ArmourParts[part] + "-jerkin-leather");
        }

        /// <summary>Pieces the smiths may still make today.</summary>
        private int ArmourLeftToday(Village v)
        {
            int today = (int)sapi.World.Calendar.TotalDays;
            if (v.ArmourDay != today) { v.ArmourDay = today; v.ArmourMadeToday = 0; }
            return Math.Max(0, FFConfig.Current.Guards.ArmourPiecesPerDay - v.ArmourMadeToday);
        }

        /// <summary>
        /// The piece a full store would throw out to make room, or -1: a broken one, then one
        /// worse than what the smith would make for its part (copper chain kept after the
        /// village moved to bronze), then one no loaded guard would take. So the store cannot
        /// fill with pieces nobody wants and stop the smith for good. Only asked; the piece is
        /// thrown out by <see cref="SmithMakeArmour"/> once the new one is paid for.
        /// </summary>
        private int ScrapCandidate(Village v, List<ItemStack> store)
        {
            int unwanted = -1;
            for (int i = 0; i < store.Count; i++)
            {
                if (!(store[i].Collectible is Item it)) continue;
                int part = PartOf(it);
                if (part < 0 || Worn(store[i])) return i;
                Item want = ArmourFor(v, part);
                if (want != null && Better(want, it)) return i;
                if (unwanted < 0 && !AnyGuardWouldWear(v, it, part)) unwanted = i;
            }
            return unwanted;
        }

        private bool AnyGuardWouldWear(Village v, Item piece, int part)
        {
            foreach (FFVillager m in LoadedMembers(v.Id))
            {
                if (m == null || !m.Alive || m.IsChild || m.IsLeaving || !FFVillager.IsGuard(m.Trade)) continue;
                if (m.ArmourSlot(part) == null) continue;
                Item on = m.ArmourOn(part);
                if (on == null || Better(piece, on)) return true;
            }
            return false;
        }

        /// <summary>A smith's finished piece, paid for and put in the armour store.</summary>
        public bool SmithMakeArmour(Village v, Item piece, out string outcome, EnumTrade maker = EnumTrade.Smith)
        {
            outcome = null;
            bool tanner = maker == EnumTrade.Tanner;
            if ((tanner ? GarmentsLeftToday(v, EnumTrade.Tanner) : SmithToolsLeftToday(v)) <= 0 || ArmourLeftToday(v) <= 0)
            { outcome = "has done their work for today"; return false; }
            if (piece == null) { outcome = "nothing to make"; return false; }
            List<ItemStack> store = ArmourInStore(v);
            int scrap = -1;
            if (store.Count >= FFConfig.Current.Guards.ArmourStoreCap)
            {
                scrap = ScrapCandidate(v, store);
                if (scrap < 0) { outcome = "the armour store is full"; return false; }
            }
            if (!CanAffordArmour(v, piece, out float[] cost))
            {
                outcome = "cannot afford a " + piece.Code.Path + (cost == null ? " (no price for it)" : " (" + DescribeCost(cost) + ")");
                return false;
            }
            // All pools or none: CanAfford above shares Withdraw's tolerance.
            for (int i = 0; i < cost.Length; i++)
                if (cost[i] > 0) v.Ledger.Withdraw((EnumVillageResource)i, cost[i]);
            RefreshStorehouse(v);
            if (scrap >= 0)
            {
                FFLog.Village(v, FFLog.Cat.Ledger, "{0} threw out a {1} from its armour store to make room.", v.Name, store[scrap].Collectible.Code.Path);
                v.ArmourStore.RemoveAt(scrap);
            }
            v.ArmourStore.Add(Encode(new ItemStack(piece)));
            v.ArmourMadeToday++;
            if (tanner) v.TannerMadeToday++;
            else
            {
                v.SmithToolsToday++;
                v.LastSmithToolDay = (int)sapi.World.Calendar.TotalDays;
            }
            outcome = "made a " + piece.Code.Path + " for " + DescribeCost(cost);
            FFLog.Village(v, FFLog.Cat.Ledger, "{0}'s {1} {2}. The armour store holds {3}.", v.Name, FFVillager.TradeLabel(maker), outcome, v.ArmourStore.Count);
            return true;
        }

        /// <summary>Whether the store holds a piece this guard would put on: one for a bare part, or a better one.</summary>
        public bool ArmourWaitingFor(Village v, FFVillager who)
        {
            if (v?.ArmourStore == null || v.ArmourStore.Count == 0 || who == null || !FFVillager.IsGuard(who.Trade)) return false;
            if (!FFConfig.Current.Guards.ArmourFromSmith) return false;
            foreach (ItemStack s in ArmourInStore(v))
            {
                if (!(s.Collectible is Item it) || Worn(s)) continue;
                int part = PartOf(it);
                if (part < 0 || who.ArmourSlot(part) == null) continue;
                Item on = who.ArmourOn(part);
                if (on == null || Better(it, on)) return true;
            }
            return false;
        }

        /// <summary>
        /// Puts on what the store holds for this guard: per part, the best piece better than
        /// what is worn. What comes off is scrap: the store keeps only what a guard would want.
        /// Only ever called with the guard at the storehouse.
        /// </summary>
        public bool TryDonArmour(Village v, FFVillager who, out string outcome)
        {
            outcome = "nothing in the armour store for them";
            if (v == null || who == null || !FFVillager.IsGuard(who.Trade)) return false;
            List<ItemStack> store = ArmourInStore(v);
            var notes = new List<string>();
            for (int part = 0; part < FFVillager.ArmourParts.Length; part++)
            {
                ItemSlot slot = who.ArmourSlot(part);
                if (slot == null) continue;
                Item on = who.ArmourOn(part);   // worn through counts as bare
                int pick = -1;
                for (int i = 0; i < store.Count; i++)
                {
                    if (store[i] == null || !(store[i].Collectible is Item it) || PartOf(it) != part || Worn(store[i])) continue;
                    if (on != null && !Better(it, on)) continue;
                    if (pick < 0 || Better(it, (Item)store[pick].Collectible)) pick = i;
                }
                if (pick < 0) continue;
                string gone = !slot.Empty ? " (the " + slot.Itemstack.Collectible.Code.Path + " is scrap)" : "";
                slot.Itemstack = store[pick];
                slot.MarkDirty();
                notes.Add(store[pick].Collectible.Code.Path + gone);
                store[pick] = null;
            }
            if (notes.Count == 0) return false;
            v.ArmourStore.Clear();
            foreach (ItemStack s in store) if (s != null) v.ArmourStore.Add(Encode(s));
            who.ArmourChanged();
            outcome = "put on " + string.Join(", ", notes);
            FFLog.Village(v, FFLog.Cat.Work, "{0} {1}.", NameOf(who), outcome);
            return true;
        }

        /// <summary>
        /// A guard leaving the trade hands their armour back to the store, as worn as it is.
        /// Called from ChangeTrade, where the tool goes back the same way. Pieces past the
        /// store's cap, or broken, are scrap.
        /// </summary>
        private string ReturnArmour(Village v, FFVillager who)
        {
            int back = 0, scrap = 0;
            v.ArmourStore ??= new List<string>();
            for (int part = 0; part < FFVillager.ArmourParts.Length; part++)
            {
                ItemSlot slot = who.ArmourSlot(part);
                if (slot == null || slot.Empty) continue;
                if (!Worn(slot.Itemstack) && v.ArmourStore.Count < FFConfig.Current.Guards.ArmourStoreCap)
                { v.ArmourStore.Add(Encode(slot.Itemstack)); back++; }
                else scrap++;
                slot.Itemstack = null;
                slot.MarkDirty();
            }
            if (back + scrap == 0) return "";
            who.ArmourChanged();
            return ", and handed back " + (back + scrap) + " armour piece" + (back + scrap == 1 ? "" : "s")
                + (scrap > 0 ? " (" + scrap + " for scrap)" : "");
        }
    }
}

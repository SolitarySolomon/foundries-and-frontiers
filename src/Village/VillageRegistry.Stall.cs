using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using ProtoBuf;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FoundriesFrontiers
{
    // --- what goes over the wire ------------------------------------------------------

    /// <summary>The trade screen's whole content, sent by the server after every change.</summary>
    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class StallOffer
    {
        public long TraderId;
        public string Title = "";
        public float Tab;
        public bool Coin;
        public int Purse;
        public float GearCredit;
        public string Held = "";
        /// <summary>What the Held quote was for. "Sell held" sends these back and is refused if the hand changed.</summary>
        public string HeldCode = "";
        public int HeldCount;
        public string Message = "";
        public string Wants = "";
        public List<StallRow> Rows = new List<StallRow>();
        public bool Closed;
    }

    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class StallRow
    {
        public string Code = "";
        public string Name = "";
        public float Price;
        public int Available;
    }

    /// <summary>What the player asked for. The server re-checks everything.</summary>
    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class StallAction
    {
        public long TraderId;
        public int Kind;
        public string Code = "";
        public int Count;
    }

    public enum EnumStallAction { Refresh = 0, Buy = 1, SellHeld = 2, CoinOut = 3 }

    /// <summary>
    /// The player's trader stall (E19). A village's Trader, at home and awake, trades with a
    /// player who right-clicks them. Credit only: what the player hands in goes on a tab with
    /// that village, priced by the village's own scarcity, and the tab pays for what it can
    /// spare. Towns (Stall.CoinFromTier and up) also take rusty gears onto the tab and pay
    /// them back out of what players have paid in; a village never makes coin.
    ///
    /// Prices are the caravans' scarcity prices (<see cref="CaravanValue"/>), each unit priced
    /// at the stock midway through its own step, with the village selling dear and buying
    /// cheap by Stall.SellMarkup and Stall.BuyMarkdown. Pricing each step at its own midpoint
    /// both ways is what stops buying a batch and selling it straight back from making
    /// credit, which pricing a whole batch at the stock before it would allow.
    ///
    /// What a gear is worth is read from the game's own trade lists (config/tradelists):
    /// the median, over every entry this mod can price, of what the entry's goods are worth
    /// here against the gears the game's traders ask for them.
    /// </summary>
    public partial class VillageRegistry
    {
        public const string StallChannel = "foundriesfrontiers-stall";
        private IServerNetworkChannel stallChannel;
        private float? gearCredit;

        private static FFConfig.StallConfig StallCfg => FFConfig.Current.Stall;

        private void StartStall(ICoreServerAPI api)
        {
            stallChannel = api.Network.GetChannel(StallChannel);
            stallChannel?.SetMessageHandler<StallAction>(OnStallAction);
        }

        // --- prices -------------------------------------------------------------------

        /// <summary>Credit per pool unit at a given stock: the caravans' scarcity price.</summary>
        private float ValueAtStock(Village v, EnumVillageResource r, float stock)
        {
            var cfg = CaravanCfg;
            float b = cfg.Base(r);
            float want = cfg.Want(r) * Heads(v);
            if (want <= 0) return b;
            return b * Math.Clamp(want / Math.Max(0.01f, stock), 0.25f, 4f);
        }

        /// <summary>What buying <paramref name="n"/> items of <paramref name="u"/> units each costs, step by step.</summary>
        private float BuyCost(Village v, EnumVillageResource r, float u, int n)
        {
            float s = v.Ledger.Get(r), sum = 0;
            for (int k = 0; k < n; k++) { sum += ValueAtStock(v, r, s - u / 2) * u; s -= u; }
            return sum * StallCfg.SellMarkup;
        }

        /// <summary>What handing in <paramref name="units"/> of a pool earns, in steps of about one item.</summary>
        private float SellCredit(Village v, EnumVillageResource r, float units, int items)
        {
            int steps = Math.Clamp(items, 1, 4096);
            float u = units / steps, s = v.Ledger.Get(r), sum = 0;
            for (int k = 0; k < steps; k++) { sum += ValueAtStock(v, r, s + u / 2) * u; s += u; }
            return sum * StallCfg.BuyMarkdown;
        }

        /// <summary>Credit per gear, read from the game's trade lists once, then kept.</summary>
        private float GearCredit()
        {
            if (gearCredit is float known) return known;
            var table = sapi.ModLoader.GetModSystem<ResourceTable>();
            var ratios = new List<float>();
            if (table != null)
            {
                foreach (IAsset asset in sapi.Assets.GetMany("config/tradelists/", "game", loadAsset: true))
                {
                    if (!asset.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        JObject root = JObject.Parse(asset.ToText());
                        foreach (string side in new[] { "selling", "buying" })
                            foreach (JToken e in root[side]?["list"] as JArray ?? new JArray())
                            {
                                string code = (string)e["code"];
                                float price = (float?)e["price"]?["avg"] ?? 0;
                                int size = Math.Max(1, (int?)e["stacksize"] ?? 1);
                                // Entries with attributes (a bowl of honey, a filled vessel) are
                                // not the bare item and would be priced as if they were.
                                if (string.IsNullOrEmpty(code) || code.Contains('*') || price <= 0 || e["attributes"] != null) continue;
                                var loc = new AssetLocation(code);
                                CollectibleObject obj = (string)e["type"] == "block" ? sapi.World.GetBlock(loc) : (CollectibleObject)sapi.World.GetItem(loc);
                                if (obj == null) continue;
                                var stack = new ItemStack(obj);
                                if (table.Classify(stack) is not EnumVillageResource r) continue;
                                float credit = table.UnitValue(stack, r) * CaravanCfg.Base(r);
                                if (!(credit > 0) || !float.IsFinite(credit)) continue;
                                ratios.Add(credit / (price / size));
                            }
                    }
                    catch (Exception ex) { FFLog.Info(FFLog.Cat.Trade, "Could not read trade list {0}: {1}", asset.Name, ex.Message); }
                }
            }
            float value;
            if (ratios.Count >= 5)
            {
                ratios.Sort();
                value = ratios[ratios.Count / 2];
                FFLog.Info(FFLog.Cat.Trade, "A rusty gear is worth {0:0.###} credit, the median of {1} entries in the game's trade lists.", value, ratios.Count);
            }
            else
            {
                value = StallCfg.FallbackGearCredit;
                FFLog.Info(FFLog.Cat.Trade, "Only {0} trade list entries could be priced; a rusty gear is worth the config's fallback, {1:0.###} credit.", ratios.Count, value);
            }
            gearCredit = value;
            return value;
        }

        private static int GearsIn(ItemStack stack)
        {
            int each = stack?.Collectible?.Attributes?["currency"]?["value"].AsInt(0) ?? 0;
            return each > 0 ? each * stack.StackSize : 0;
        }

        // --- who can trade ------------------------------------------------------------

        private Village StallVillage(FFVillager trader, IServerPlayer player, out string why)
        {
            why = null;
            if (!StallCfg.Enabled) { why = "Trading is switched off on this server."; return null; }
            if (trader == null || !trader.Alive || trader.Trade != EnumTrade.Trader || trader.VillageId == 0) { why = "They are not a trader."; return null; }
            Village v = Get(trader.VillageId);
            if (v == null) { why = "They have no village to trade for."; return null; }
            if (trader.IsChild || trader.IsLeaving) { why = trader.LogName + " is not trading."; return null; }
            if (trader.CaravanId != 0) { why = trader.LogName + " is away with a caravan."; return null; }
            EnumDayPhase phase = VillageSchedule.PhaseFor(sapi, trader.Pos.AsBlockPos);
            if (phase == EnumDayPhase.Sleep || phase == EnumDayPhase.Shelter) { why = trader.LogName + " is not trading at this hour."; return null; }
            if (player?.Entity == null || player.Entity.Pos.DistanceTo(trader.Pos) > 6) { why = "You are too far from " + trader.LogName + "."; return null; }
            return v;
        }

        /// <summary>From the trader's right-click. True if this was a trader and something was said.</summary>
        public bool OpenStall(FFVillager trader, IServerPlayer player)
        {
            if (trader?.Trade != EnumTrade.Trader || player == null) return false;
            SendStall(trader, player, null);
            return true;
        }

        private void SendStall(FFVillager trader, IServerPlayer player, string message)
        {
            Village v = StallVillage(trader, player, out string why);
            var offer = new StallOffer { TraderId = trader?.EntityId ?? 0 };
            if (v == null)
            {
                offer.Closed = true;
                offer.Message = why ?? "";
                stallChannel?.SendPacket(offer, player);
                return;
            }
            var table = sapi.ModLoader.GetModSystem<ResourceTable>();
            offer.Title = trader.LogName + " of " + v.Name;
            offer.Tab = TabOf(v, player.PlayerUID);
            offer.Coin = v.Tier >= StallCfg.CoinFromTier || v.CoinPurse > 0;
            offer.Purse = v.CoinPurse;
            offer.GearCredit = offer.Coin ? GearCredit() : 0;
            offer.Message = message ?? "";

            foreach (EnumVillageResource r in VillageResources.All)
            {
                if (!Sample(v, r, table, out ItemStack sample, out float u)) continue;
                int avail = (int)Math.Floor(Surplus(v, r) / u);
                offer.Rows.Add(new StallRow
                {
                    Code = sample.Collectible.Code.ToString(),
                    Name = sample.GetName(),
                    Price = BuyCost(v, r, u, 1),
                    Available = Math.Max(0, avail)
                });
            }
            var short_ = VillageResources.All.Where(r => IsShort(v, r)).Select(r => r.ToString().ToLowerInvariant()).ToList();
            offer.Wants = short_.Count == 0 ? "" : "Short of " + string.Join(", ", short_) + ", and pays more for it.";
            offer.Held = QuoteHeld(v, player, table);
            ItemStack inHand = player.InventoryManager?.ActiveHotbarSlot?.Itemstack;
            offer.HeldCode = inHand?.Collectible?.Code?.ToString() ?? "";
            offer.HeldCount = inHand?.StackSize ?? 0;
            stallChannel?.SendPacket(offer, player);
        }

        /// <summary>The one thing a village sells from a pool: its primary form at this tier, and what one costs the ledger.</summary>
        private bool Sample(Village v, EnumVillageResource r, ResourceTable table, out ItemStack sample, out float u)
        {
            sample = null; u = 0;
            string code = table?.PrimaryFormFor(r, v.Tier);
            if (string.IsNullOrEmpty(code)) return false;
            var loc = new AssetLocation(code);
            CollectibleObject obj = (CollectibleObject)sapi.World.GetItem(loc) ?? sapi.World.GetBlock(loc);
            if (obj == null || obj.Id == 0) return false;
            sample = new ItemStack(obj);
            u = table.WithdrawPrice(sample, r);
            return u > 0 && float.IsFinite(u);
        }

        private string QuoteHeld(Village v, IServerPlayer player, ResourceTable table)
        {
            ItemSlot slot = player.InventoryManager?.ActiveHotbarSlot;
            ItemStack stack = slot?.Itemstack;
            if (stack == null) return "Hold something to sell it.";
            if (!Appraise(v, stack, table, out EnumVillageResource r, out float units, out int gears, out string refuse)) return stack.GetName() + ": " + refuse;
            if (gears > 0) return string.Format("{0}: {1} credit.", stack.GetName(), Math.Round(gears * GearCredit(), 2));
            return string.Format("{0} x{1}: {2} credit.", stack.GetName(), stack.StackSize, Math.Round(SellCredit(v, r, units, stack.StackSize), 2));
        }

        /// <summary>Whether a stack can be handed in here, and what it is in pool units or gears.</summary>
        private bool Appraise(Village v, ItemStack stack, ResourceTable table, out EnumVillageResource r, out float units, out int gears, out string refuse)
        {
            r = default; units = 0; gears = GearsIn(stack); refuse = null;
            if (gears > 0)
            {
                if (v.Tier < StallCfg.CoinFromTier) { refuse = "this village does not deal in coin; a town does."; return false; }
                return true;
            }
            if (table == null) { refuse = "nobody can price that here."; return false; }
            if (table.ContainerOf(stack, out _, out _)) { refuse = "empty it first."; return false; }
            int max = stack.Collectible.GetMaxDurability(stack);
            if (max > 0 && stack.Collectible.GetRemainingDurability(stack) < max) { refuse = "worn; the village only takes it whole."; return false; }
            if (table.Classify(stack) is not EnumVillageResource pool) { refuse = "the village has no use for that."; return false; }
            r = pool;
            units = table.ValueOf(stack);
            if (!(units > 0) || !float.IsFinite(units)) { refuse = "worth nothing here."; return false; }
            float want = CaravanCfg.Want(pool) * Heads(v);
            if (want <= 0) { refuse = "the village does not buy that at the stall."; return false; }
            if (v.Ledger.Get(pool) >= StallCfg.StopBuyingAtWantTimes * want) { refuse = "they have plenty already."; return false; }
            return true;
        }

        private static float TabOf(Village v, string uid) => uid != null && (v.PlayerTabs ??= new Dictionary<string, float>()).TryGetValue(uid, out float t) ? t : 0;

        private static void SetTab(Village v, string uid, float value)
        {
            if (uid == null) return;
            v.PlayerTabs ??= new Dictionary<string, float>();
            if (value <= 0.0001f) v.PlayerTabs.Remove(uid); else v.PlayerTabs[uid] = value;
        }

        // --- doing it -----------------------------------------------------------------

        private void OnStallAction(IServerPlayer player, StallAction a)
        {
            if (player == null || a == null) return;
            if (sapi.World.GetEntityById(a.TraderId) is not FFVillager trader) return;
            Village v = StallVillage(trader, player, out string why);
            if (v == null) { SendStall(trader, player, why); return; }
            var table = sapi.ModLoader.GetModSystem<ResourceTable>();
            string said = null;
            try
            {
                switch ((EnumStallAction)a.Kind)
                {
                    case EnumStallAction.Buy: said = Buy(v, player, table, a.Code, a.Count); break;
                    case EnumStallAction.SellHeld: said = SellHeld(v, player, table, a.Code, a.Count); break;
                    case EnumStallAction.CoinOut: said = CoinOut(v, player, a.Count); break;
                }
            }
            catch (Exception ex)
            {
                sapi.Logger.Error("[F&F] Stall action failed: {0}", ex);
                said = "Something went wrong; nothing was traded.";
            }
            SendStall(trader, player, said);
        }

        private string Buy(Village v, IServerPlayer player, ResourceTable table, string code, int count)
        {
            count = Math.Clamp(count, 1, 64);
            foreach (EnumVillageResource r in VillageResources.All)
            {
                if (!Sample(v, r, table, out ItemStack sample, out float u)) continue;
                if (sample.Collectible.Code.ToString() != code) continue;
                int avail = (int)Math.Floor(Surplus(v, r) / u);
                if (avail <= 0) return "They have none to spare.";
                int n = Math.Min(count, avail);
                n = Math.Min(n, sample.Collectible.MaxStackSize);
                float tab = TabOf(v, player.PlayerUID);
                while (n > 0 && BuyCost(v, r, u, n) > tab + 0.0001f) n--;
                if (n <= 0) return "Your credit here does not cover one.";
                float cost = BuyCost(v, r, u, n);
                if (!(cost > 0) || !float.IsFinite(cost)) return "They cannot put a price on that.";
                if (!v.Ledger.Withdraw(r, u * n)) return "They have none to spare.";
                SetTab(v, player.PlayerUID, tab - cost);
                var give = new ItemStack(sample.Collectible, n);
                if (!player.InventoryManager.TryGiveItemstack(give, true) || give.StackSize > 0)
                {
                    if (give.StackSize > 0) sapi.World.SpawnItemEntity(give, player.Entity.Pos.XYZ);
                }
                RefreshStorehouse(v);
                FFLog.Village(v, FFLog.Cat.Trade, "{0} bought {1} {2} from {3} for {4:0.##} credit.", player.PlayerName, n, sample.GetName(), v.Name, cost);
                return string.Format("Bought {0} {1} for {2:0.##} credit.", n, sample.GetName(), cost);
            }
            return "They do not sell that.";
        }

        private string SellHeld(Village v, IServerPlayer player, ResourceTable table, string quotedCode, int quotedCount)
        {
            ItemSlot slot = player.InventoryManager?.ActiveHotbarSlot;
            ItemStack stack = slot?.Itemstack;
            if (stack == null) return "Hold what you want to sell.";
            // Sell only what the price on screen was for: the hand can change after the quote.
            if (stack.Collectible.Code.ToString() != quotedCode || stack.StackSize != quotedCount)
                return "What you hold changed since the price was shown. Here is the new price.";
            if (!Appraise(v, stack, table, out EnumVillageResource r, out float units, out int gears, out string refuse)) return stack.GetName() + ": " + refuse;
            string name = stack.GetName();
            int size = stack.StackSize;
            float tab = TabOf(v, player.PlayerUID);

            if (gears > 0)
            {
                float credit = gears * GearCredit();
                slot.TakeOutWhole();
                slot.MarkDirty();
                v.CoinPurse += gears;
                SetTab(v, player.PlayerUID, tab + credit);
                FFLog.Village(v, FFLog.Cat.Trade, "{0} paid {1} gears into {2}'s purse for {3:0.##} credit.", player.PlayerName, gears, v.Name, credit);
                return string.Format("Paid in {0} gears for {1:0.##} credit.", gears, credit);
            }

            float earned = SellCredit(v, r, units, size);
            if (!(earned > 0) || !float.IsFinite(earned)) return name + ": worth nothing here.";
            slot.TakeOutWhole();
            slot.MarkDirty();
            v.Ledger.Deposit(r, units, stack.Collectible.Code.ToString());
            SetTab(v, player.PlayerUID, tab + earned);
            RefreshStorehouse(v);
            FFLog.Village(v, FFLog.Cat.Trade, "{0} sold {1} {2} to {3} for {4:0.##} credit.", player.PlayerName, size, name, v.Name, earned);
            return string.Format("Sold {0} {1} for {2:0.##} credit.", size, name, earned);
        }

        private string CoinOut(Village v, IServerPlayer player, int count)
        {
            // Allowed at any tier: gears paid in at a town stay takeable if it shrinks.
            Item gear = sapi.World.GetItem(new AssetLocation("game", "gear-rusty"));
            if (gear == null) return "There is no coin in this world.";
            float each = GearCredit();
            float tab = TabOf(v, player.PlayerUID);
            int n = Math.Min(Math.Clamp(count, 1, 64), v.CoinPurse);
            n = Math.Min(n, (int)Math.Floor((tab + 0.0001f) / each));
            if (v.CoinPurse <= 0) return "Their purse is empty.";
            if (n <= 0) return "Your credit here does not cover a gear.";
            v.CoinPurse -= n;
            SetTab(v, player.PlayerUID, tab - n * each);
            var give = new ItemStack(gear, n);
            if (!player.InventoryManager.TryGiveItemstack(give, true) || give.StackSize > 0)
            {
                if (give.StackSize > 0) sapi.World.SpawnItemEntity(give, player.Entity.Pos.XYZ);
            }
            FFLog.Village(v, FFLog.Cat.Trade, "{0} took {1} gears from {2}'s purse.", player.PlayerName, n, v.Name);
            return string.Format("Took {0} gears for {1:0.##} credit.", n, n * each);
        }

        /// <summary>For /ff village tabs: every player's credit and the purse.</summary>
        public string DescribeTabs(Village v)
        {
            var lines = new List<string> { string.Format("{0}: purse {1} gears.", v.Name, v.CoinPurse) };
            foreach (var kv in (v.PlayerTabs ?? new Dictionary<string, float>()).OrderByDescending(k => k.Value))
            {
                string name = sapi.World.PlayerByUid(kv.Key)?.PlayerName ?? kv.Key;
                lines.Add(string.Format("  {0}: {1:0.##} credit", name, kv.Value));
            }
            return string.Join("\n", lines);
        }
    }
}

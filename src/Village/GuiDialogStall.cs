using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The trade screen for a village's trader (E19). Shows nothing it was not sent: every
    /// figure comes from the server's <see cref="StallOffer"/>, and every button sends a
    /// <see cref="StallAction"/> that the server checks again and answers with a fresh offer.
    /// </summary>
    public class GuiDialogStall : GuiDialogGeneric
    {
        private readonly IClientNetworkChannel channel;
        private StallOffer offer;

        public long TraderId => offer?.TraderId ?? 0;
        private long watchId;
        private string watchedCode = "";
        private int watchedCount = -1;

        public GuiDialogStall(ICoreClientAPI capi, IClientNetworkChannel channel, StallOffer offer)
            : base("Trade", capi)
        {
            this.channel = channel;
            this.offer = offer;
            Compose();
            // The sell quote follows the hand: switching hotbar slots asks for a new price.
            watchId = capi.Event.RegisterGameTickListener(_ => WatchHand(), 400);
        }

        private void WatchHand()
        {
            if (!IsOpened()) return;
            ItemStack s = capi.World.Player?.InventoryManager?.ActiveHotbarSlot?.Itemstack;
            string code = s?.Collectible?.Code?.ToString() ?? "";
            int count = s?.StackSize ?? 0;
            if (code == watchedCode && count == watchedCount) return;
            watchedCode = code; watchedCount = count;
            if (code != offer.HeldCode || count != offer.HeldCount) Send(EnumStallAction.Refresh);
        }

        public override void OnGuiClosed()
        {
            base.OnGuiClosed();
            if (watchId != 0) { capi.Event.UnregisterGameTickListener(watchId); watchId = 0; }
        }

        public override string ToggleKeyCombinationCode => null;

        public void Update(StallOffer fresh)
        {
            // An automatic refresh (the hand changed) carries no message; keep the last result line.
            if (string.IsNullOrEmpty(fresh.Message)) fresh.Message = offer?.Message ?? "";
            offer = fresh;
            Compose();
        }

        private void Send(EnumStallAction kind, string code = "", int count = 0)
        {
            channel?.SendPacket(new StallAction { TraderId = TraderId, Kind = (int)kind, Code = code ?? "", Count = count });
        }

        private void Compose()
        {
            const double width = 460;
            const double line = 24;
            double y = 30;

            ElementBounds bg = ElementStdBounds.DialogBackground().WithFixedPadding(GuiStyle.ElementToDialogPadding);
            ElementBounds dialog = ElementStdBounds.AutosizedMainDialog.WithAlignment(EnumDialogArea.CenterMiddle);
            CairoFont text = CairoFont.WhiteSmallText();
            CairoFont small = CairoFont.WhiteDetailText();

            GuiComposer c = capi.Gui
                .CreateCompo("ffstall", dialog)
                .AddShadedDialogBG(bg)
                .AddDialogTitleBar(offer.Title == "" ? "Trade" : offer.Title, () => TryClose())
                .BeginChildElements(bg);

            c.AddStaticText(string.Format("Your credit here: {0:0.##}", offer.Tab), text, ElementBounds.Fixed(0, y, width, line));
            y += line;
            if (offer.Wants != "") { c.AddStaticText(offer.Wants, small, ElementBounds.Fixed(0, y, width, line)); y += line; }
            y += 6;

            c.AddStaticText("They can spare", text, ElementBounds.Fixed(0, y, width, line));
            y += line;
            int i = 0;
            foreach (StallRow row in offer.Rows)
            {
                string code = row.Code;
                string desc = row.Available > 0
                    ? string.Format("{0}: {1:0.##} each, {2} to spare", row.Name, row.Price, row.Available)
                    : string.Format("{0}: none to spare", row.Name);
                c.AddStaticText(desc, small, ElementBounds.Fixed(0, y + 4, width - 130, line));
                if (row.Available > 0)
                {
                    c.AddSmallButton("Buy 1", () => { Send(EnumStallAction.Buy, code, 1); return true; }, ElementBounds.Fixed(width - 125, y, 55, line - 2), EnumButtonStyle.Small, "buy1-" + i);
                    c.AddSmallButton("Buy 8", () => { Send(EnumStallAction.Buy, code, 8); return true; }, ElementBounds.Fixed(width - 62, y, 55, line - 2), EnumButtonStyle.Small, "buy8-" + i);
                }
                y += line + 2;
                i++;
            }
            if (offer.Rows.Count == 0) { c.AddStaticText("Nothing.", small, ElementBounds.Fixed(0, y, width, line)); y += line; }
            y += 6;

            c.AddStaticText("Sell (pick it on your hotbar; open the stall with an empty hand)", text, ElementBounds.Fixed(0, y, width, line));
            y += line;
            c.AddStaticText(offer.Held, small, ElementBounds.Fixed(0, y + 4, width - 130, line * 2));
            string heldCode = offer.HeldCode; int heldCount = offer.HeldCount;
            c.AddSmallButton("Sell held", () => { Send(EnumStallAction.SellHeld, heldCode, heldCount); return true; }, ElementBounds.Fixed(width - 125, y, 118, line - 2), EnumButtonStyle.Small, "sellheld");
            y += line * 2;

            if (offer.Coin)
            {
                c.AddStaticText(string.Format("Coin: a rusty gear is {0:0.##} credit. Their purse holds {1}.", offer.GearCredit, offer.Purse), small, ElementBounds.Fixed(0, y + 4, width - 130, line * 2));
                c.AddSmallButton("Take 1 gear", () => { Send(EnumStallAction.CoinOut, "", 1); return true; }, ElementBounds.Fixed(width - 125, y, 118, line - 2), EnumButtonStyle.Small, "coin1");
                y += line;
                c.AddSmallButton("Take 10", () => { Send(EnumStallAction.CoinOut, "", 10); return true; }, ElementBounds.Fixed(width - 125, y, 118, line - 2), EnumButtonStyle.Small, "coin10");
                y += line + 4;
            }

            if (offer.Message != "") { c.AddStaticText(offer.Message, small, ElementBounds.Fixed(0, y, width, line * 2)); y += line * 2; }
            c.AddSmallButton("Refresh", () => { Send(EnumStallAction.Refresh); return true; }, ElementBounds.Fixed(0, y, 90, line - 2), EnumButtonStyle.Small, "refresh");

            SingleComposer?.Dispose();
            SingleComposer = c.EndChildElements().Compose();
        }
    }
}

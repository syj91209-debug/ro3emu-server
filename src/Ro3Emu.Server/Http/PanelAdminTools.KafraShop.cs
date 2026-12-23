using System.Globalization;
using Ro3Emu.Panel;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Server.Http;

/// <summary>
/// The player's Kafra shop on the web panel (KafraShopService, docs/systems/kafra-points.md): the packages with their
/// goods as the panel shows items, and the order, whose refusals become the panel's 400 answers.
/// </summary>
public sealed partial class PanelAdminTools
{
    public async Task<PanelKafraShop?> KafraShopAsync(string account)
    {
        var wallet = await kafra.Points.WalletAsync(account);
        if (wallet.AccountCreatedUtc == null) return null;
        var characters = await roles.ForAccountAsync(account);
        return new(kafra.Shop.Open, kafra.Points.Available(wallet), kafra.Shop.Open ? [.. kafra.Shop.Offers().Select(ShopOffer)] : [],
            [.. characters.Select(r => new PanelKafraRecipient(r.Id, r.Name))]);
    }

    public async Task<PanelKafraOrder> BuyKafraShopAsync(string account, long character, long offer, string order)
    {
        var result = await kafra.Shop.BuyAsync(account, character, offer, order);
        return result.Status switch
        {
            KafraShopStatus.Bought => new(result.Cost, result.Balance, (await roles.GetAsync(character))?.Name ?? ""),
            KafraShopStatus.Closed => throw new PanelRefusalException("The shop is closed: purchases do not take Kafra Points now."),
            KafraShopStatus.UnknownOffer => throw new PanelRefusalException("That package is not on sale."),
            KafraShopStatus.BadOrder => throw new PanelRefusalException("Reload the page and try again."),
            KafraShopStatus.NotYourCharacter => throw new PanelRefusalException("Choose one of your own characters."),
            _ => throw new PanelRefusalException(string.Create(CultureInfo.InvariantCulture,
                $"Not enough Kafra Points: the package costs {result.Cost:N0}, you hold {result.Balance:N0}.")),
        };
    }

    private PanelKafraOffer ShopOffer(KafraShopOffer offer) => new(offer.Id, offer.Cost,
        [.. offer.Goods.Select(g => new PanelKafraGood(g.Entry, data.ItemName(g.Entry), panel.ItemIconOf(g.Entry), g.Count))],
        offer.Name, offer.Worth);
}

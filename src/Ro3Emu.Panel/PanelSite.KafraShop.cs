using Microsoft.AspNetCore.Http;

namespace Ro3Emu.Panel;

/// <summary>
/// The Kafra shop (docs/systems/kafra-points.md): a player spends their account's Kafra Points on a package and the
/// server mails its goods to the character they choose. The server checks the package, the character and the balance.
/// </summary>
public sealed partial class PanelSite
{
    internal sealed record ShopOrderForm(long Offer, long Character, string? Order);

    private IEnumerable<Route> KafraShopRoutes() =>
    [
        Get("/api/account/shop", Access.Player, MyShopAsync),
        Post("/api/account/shop", Access.Player, BuyAsync),
    ];

    private async Task<Reply> MyShopAsync(Call call) =>
        await _tools.KafraShopAsync(call.Signed) is { } shop
            ? Reply.Ok(shop)
            : Reply.Error(StatusCodes.Status404NotFound, "Your account was not found.");

    private async Task<Reply> BuyAsync(Call call)
    {
        if (await BodyAsync<ShopOrderForm>(call) is not { Offer: > 0, Character: > 0, Order: { Length: > 0 } order } form)
            return Bad("Choose a package and a character.");
        return Reply.Ok(await _tools.BuyKafraShopAsync(call.Signed, form.Character, form.Offer, order));
    }
}

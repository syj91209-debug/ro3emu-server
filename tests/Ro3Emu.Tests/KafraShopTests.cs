using System.Net;
using System.Text.Json;
using Ro3Emu.Panel;
using Ro3Emu.Server;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Tests;

/// <summary>
/// The website's Kafra shop (KafraShopService, docs/systems/kafra-points.md; a fork addition, not original behavior): the
/// PC top-up packages at their game price in points, each order charged and mailed to the buyer's character once.
/// </summary>
public sealed class KafraShopTests : IAsyncLifetime
{
    // The fixture's RechargeConfig (invented): 901 and 902 are PC packages listed at 1.23 and 4.56 dollars, 903 is an
    // Android package, 904 a PC package whose item ItemConfig does not hold. 902 pays its bonus in ServerBound (16), which
    // arrives as 圣迹水晶 (ItemId.Credited).
    private const long Small = 901, Large = 902, Mobile = 903, NoSuchItem = 904;
    private const long SmallCost = 123, LargeCost = 456;
    private const string Password = "secret-pw";
    private SyntheticHost? _host;
    private string _panel = "";

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_host != null) await _host.DisposeAsync();
    }

    private KafraShopService Shop => _host!.Service<KafraShopService>();

    private async Task StartAsync(bool enabled = true) => (_host, _panel) = await PanelTests.StartAsync(o =>
    {
        o.KafraPoints.Enabled = enabled;
        o.KafraPoints.DailyStipend = 0; // the balance is only what the test grants
        o.TextLanguage = ServerOptions.English;
    });

    /// <summary>A new account holding <paramref name="points"/>, with one character.</summary>
    private async Task<(string Account, long Role)> BuyerAsync(long points)
    {
        string account = "shop" + Guid.NewGuid().ToString("N")[..10];
        Assert.Equal(AccountStore.Registration.Created, await _host!.Service<AccountStore>().RegisterAsync(account, Password));
        var role = await _host.Service<RoleStore>().CreateAsync(account, 1, "S" + account[4..], 1, 1000, 1, SyntheticData.Town, 0, 0, 0, 0);
        Assert.NotNull(role);
        if (points > 0)
        {
            var grant = await _host.Service<KafraPointsService>().GrantAsync(account, points, "kafra/test/" + account, "tester", null);
            Assert.Equal(KafraChangeStatus.Applied, grant.Status);
        }
        return (account, role.Id);
    }

    private static string Order() => Guid.NewGuid().ToString("N");

    private List<MailService.Letter> Letters(long role) =>
        [.. JsonSerializer.Deserialize<MailService.Mailbox>(_host!.Service<RoleStore>().LoadMailbox(role) ?? "{}"u8.ToArray())!.Letters];

    private Task<List<KafraLedgerEntry>> LedgerAsync(string account) => _host!.Service<AccountStore>().ReadKafraLedgerAsync(account, 50);

    [Fact]
    public async Task TheShopSellsThePcPackagesAtTheirGamePriceCheapestFirst()
    {
        await StartAsync();
        var offers = Shop.Offers();
        Assert.Equal([(Small, SmallCost), (Large, LargeCost)], offers.Select(o => (o.Id, o.Cost)));
        Assert.Equal([new MailService.Attachment(2, 50)], offers[0].Goods);
        Assert.Equal([new MailService.Attachment(2, 250), new MailService.Attachment(ItemId.Crystal, 25)], offers[1].Goods);
    }

    [Fact]
    public async Task AnOrderIsChargedAndMailedOnceAndItsMailNeverExpires()
    {
        await StartAsync();
        var (account, role) = await BuyerAsync(1000);
        string order = Order();

        Assert.Equal(new KafraShopResult(KafraShopStatus.Bought, LargeCost, 1000 - LargeCost), await Shop.BuyAsync(account, role, Large, order));
        Assert.Equal(new KafraShopResult(KafraShopStatus.Bought, LargeCost, 1000 - LargeCost), await Shop.BuyAsync(account, role, Large, order));

        var letter = Assert.Single(Letters(role));
        Assert.Equal(($"kafra/shop/{Large}/{order}", 0L, "Kafra Shop"), (letter.DeliveryKey, letter.RemoveTime, letter.Title));
        Assert.Equal([new MailService.Attachment(2, 250), new MailService.Attachment(ItemId.Crystal, 25)], letter.Attachments);
        var purchase = Assert.Single(await LedgerAsync(account), e => e.Kind == KafraPointsService.Purchase);
        Assert.Equal((-LargeCost, 1000 - LargeCost, role), (purchase.Delta, purchase.Balance, purchase.RoleId));

        // A new order of the same package is a second purchase.
        Assert.Equal(new KafraShopResult(KafraShopStatus.Bought, LargeCost, 1000 - 2 * LargeCost),
            await Shop.BuyAsync(account, role, Large, Order()));
        Assert.Equal(2, Letters(role).Count);
    }

    [Fact]
    public async Task AnOrderTheConfigurationOrTheWalletDoesNotAllowChargesAndMailsNothing()
    {
        await StartAsync();
        var (account, role) = await BuyerAsync(SmallCost + 10);
        var (_, otherRole) = await BuyerAsync(1000);

        Assert.Equal(KafraShopStatus.NotYourCharacter, (await Shop.BuyAsync(account, otherRole, Small, Order())).Status);
        Assert.Equal(KafraShopStatus.UnknownOffer, (await Shop.BuyAsync(account, role, Mobile, Order())).Status);
        Assert.Equal(KafraShopStatus.UnknownOffer, (await Shop.BuyAsync(account, role, NoSuchItem, Order())).Status);
        Assert.Equal(KafraShopStatus.BadOrder, (await Shop.BuyAsync(account, role, Small, "short")).Status);
        Assert.Equal(KafraShopStatus.BadOrder, (await Shop.BuyAsync(account, role, Small, "not an order id!")).Status);
        Assert.Equal(new KafraShopResult(KafraShopStatus.NotEnough, LargeCost, SmallCost + 10), await Shop.BuyAsync(account, role, Large, Order()));

        Assert.Null(_host!.Service<RoleStore>().LoadMailbox(role));
        Assert.Null(_host.Service<RoleStore>().LoadMailbox(otherRole));
        Assert.DoesNotContain(await LedgerAsync(account), e => e.Kind == KafraPointsService.Purchase);
    }

    [Fact]
    public async Task TheShopIsClosedWhilePurchasesDoNotTakeKafraPoints()
    {
        await StartAsync(enabled: false);
        var (account, role) = await BuyerAsync(1000);
        Assert.Equal(KafraShopStatus.Closed, (await Shop.BuyAsync(account, role, Small, Order())).Status);
        var shop = await _host!.Service<IPanelAdminTools>().KafraShopAsync(account);
        Assert.NotNull(shop);
        Assert.False(shop.Open);
        Assert.Empty(shop.Offers);
        Assert.Null(_host.Service<RoleStore>().LoadMailbox(role));
    }

    [Fact]
    public async Task APlayerBuysOnThePanelAndARefusalIsItsMessage()
    {
        await StartAsync();
        var (account, role) = await BuyerAsync(SmallCost);
        using var browser = new PanelTests.PanelBrowser(_panel);
        Assert.Equal(HttpStatusCode.OK, (await browser.LoginAsync(account, Password)).StatusCode);

        var shop = await browser.GetJsonAsync("/api/account/shop");
        Assert.Equal(SmallCost, shop.GetProperty("balance").GetInt64());
        Assert.Equal(role, Assert.Single(shop.GetProperty("characters").EnumerateArray()).GetProperty("id").GetInt64());
        var offer = shop.GetProperty("offers")[0];
        Assert.Equal((Small, SmallCost, 50L), (offer.GetProperty("id").GetInt64(), offer.GetProperty("points").GetInt64(),
            Assert.Single(offer.GetProperty("goods").EnumerateArray()).GetProperty("count").GetInt64()));

        var refused = await browser.PostAsync("/api/account/shop", new { offer = Large, character = role, order = Order() });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains($"the package costs {LargeCost}, you hold {SmallCost}", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync("/api/account/shop", new { offer = Small, character = role })).StatusCode);

        var bought = await browser.PostAsync("/api/account/shop", new { offer = Small, character = role, order = Order() });
        Assert.Equal(HttpStatusCode.OK, bought.StatusCode);
        var done = JsonDocument.Parse(await bought.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal((SmallCost, 0L), (done.GetProperty("spent").GetInt64(), done.GetProperty("balance").GetInt64()));
        Assert.Single(Letters(role));

        using var stranger = new PanelTests.PanelBrowser(_panel);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.Http.GetAsync("/api/account/shop")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await stranger.Http.GetAsync("/shop")).StatusCode);
    }
}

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
/// PC top-up packages at their game price in points and the realm's packs at theirs, each order charged and mailed to the
/// buyer's character once.
/// </summary>
public sealed class KafraShopTests : IAsyncLifetime
{
    // The fixture's RechargeConfig (invented): 901 and 902 are PC packages listed at 1.23 and 4.56 dollars, 903 is an
    // Android package, 904 a PC package whose item ItemConfig does not hold, 905 a PC package of 圣迹水晶 at 20 dollars. 902
    // and 905 pay their bonus in ServerBound (16), which arrives as 圣迹水晶 (ItemId.Credited).
    private const long Small = 901, Large = 902, Mobile = 903, NoSuchItem = 904, Crystals = 905;
    private const long SmallCost = 123, LargeCost = 456, CrystalsCost = 2000;
    private const string Password = "secret-pw";
    private SyntheticHost? _host;
    private string _panel = "";

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_host != null) await _host.DisposeAsync();
    }

    private KafraShopService Shop => _host!.Service<KafraShopService>();

    private async Task StartAsync(bool enabled = true, List<KafraShopPack>? packs = null) => (_host, _panel) = await PanelTests.StartAsync(o =>
    {
        o.KafraPoints.Enabled = enabled;
        o.KafraPoints.DailyStipend = 0; // the balance is only what the test grants
        o.KafraShop.Packs = packs ?? [];
        o.TextLanguage = ServerOptions.English;
    });

    // Invented packs: 3990001 is a synthetic material, 2 a currency, 16 ServerBound (mailed as 圣迹水晶).
    private const long Refine = 1001, Starter = 1002, TakenId = Small, UnknownItem = 1003;
    private const int Material = 3990001;

    private static List<KafraShopPack> Packs() =>
    [
        Pack(Refine, "Refine Pack", 300, 1000, Good(Material, 20), Good(2, 30000)),
        Pack(Starter, "Starter Pack", 50, 0, Good(Material, 1, bind: true), Good(16, 5)),
        Pack(TakenId, "Clashing Pack", 10, 0, Good(Material, 1)),
        Pack(UnknownItem, "Broken Pack", 10, 0, Good(987654, 1)),
    ];

    private static KafraShopPack Pack(long id, string name, long points, long worth, params KafraShopPackItem[] items) =>
        new() { Id = id, Name = name, Points = points, Worth = worth, Items = [.. items] };

    private static KafraShopPackItem Good(int item, int count, bool bind = false) => new() { Item = item, Count = count, Bind = bind };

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
        Assert.Equal([(Small, SmallCost), (Large, LargeCost), (Crystals, CrystalsCost)], offers.Select(o => (o.Id, o.Cost)));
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
        Assert.Equal(HttpStatusCode.OK, (await stranger.Http.GetAsync("/shop/packs")).StatusCode);
    }

    [Fact]
    public async Task ThePacksSellBesideThePackagesAsOftenAsBoughtAndMailTheirGoods()
    {
        await StartAsync(packs: Packs());
        var offers = Shop.Offers();
        Assert.Equal([(Starter, 50L), (Small, SmallCost), (Refine, 300L), (Large, LargeCost), (Crystals, CrystalsCost)], offers.Select(o => (o.Id, o.Cost)));
        Assert.Equal(("", 0L), (offers[1].Name, offers[1].Worth));
        Assert.Equal([new MailService.Attachment(Material, 1, 1), new MailService.Attachment(ItemId.Crystal, 5)], offers[0].Goods);

        var (account, role) = await BuyerAsync(1000);
        for (int i = 1; i <= 3; i++)
            Assert.Equal(new KafraShopResult(KafraShopStatus.Bought, 300, 1000 - 300 * i), await Shop.BuyAsync(account, role, Refine, Order()));
        Assert.Equal(new KafraShopResult(KafraShopStatus.NotEnough, 300, 100), await Shop.BuyAsync(account, role, Refine, Order()));

        var letters = Letters(role);
        Assert.Equal(3, letters.Count);
        Assert.All(letters, l => Assert.Equal([new MailService.Attachment(Material, 20), new MailService.Attachment(2, 30000)], l.Attachments));
        Assert.All((await LedgerAsync(account)).Where(e => e.Kind == KafraPointsService.Purchase),
            e => Assert.StartsWith("Refine Pack: ", e.Note, StringComparison.Ordinal));
        Assert.Equal(KafraShopStatus.UnknownOffer, (await Shop.BuyAsync(account, role, UnknownItem, Order())).Status);
    }

    [Fact]
    public async Task ThePanelShowsAPacksNameAndWorth()
    {
        await StartAsync(packs: Packs());
        var (account, _) = await BuyerAsync(0);
        using var browser = new PanelTests.PanelBrowser(_panel);
        Assert.Equal(HttpStatusCode.OK, (await browser.LoginAsync(account, Password)).StatusCode);

        var offers = (await browser.GetJsonAsync("/api/account/shop")).GetProperty("offers").EnumerateArray().ToList();
        var pack = Assert.Single(offers, o => o.GetProperty("id").GetInt64() == Refine);
        Assert.Equal(("Refine Pack", 1000L, 2), (pack.GetProperty("name").GetString(), pack.GetProperty("worth").GetInt64(),
            pack.GetProperty("goods").GetArrayLength()));
        Assert.Equal("", Assert.Single(offers, o => o.GetProperty("id").GetInt64() == Small).GetProperty("name").GetString());
    }

    [Fact]
    public void APackTheShopCouldNotSellAsWrittenRefusesTheStart()
    {
        var item = Good(Material, 1);
        KafraShopPack[] wrong =
        [
            Pack(0, "No Id", 10, 0, item), Pack(1, " ", 10, 0, item), Pack(1, new string('x', 41), 10, 0, item),
            Pack(1, "Free", 0, 0, item), Pack(1, "Worth less", 10, 5, item), Pack(1, "Empty", 10, 0),
            Pack(1, "No count", 10, 0, Good(Material, 0)),
        ];
        foreach (var pack in wrong)
            Assert.Throws<ArgumentOutOfRangeException>(() => new KafraShopOptions { Packs = [pack] }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new KafraShopOptions { Packs = [Pack(1, "A", 10, 0, item), Pack(1, "B", 10, 0, item)] }.Validate());
        new KafraShopOptions { Packs = Packs() }.Validate();
    }
}

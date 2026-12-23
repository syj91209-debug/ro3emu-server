using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Romsg;
using Ro3Emu.Panel;
using Ro3Emu.Server;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Tests;

/// <summary>
/// The website's looping top-up event (KafraJourneyService, KafraTopUps, docs/systems/kafra-journey.md; a fork addition, not
/// original behavior): the base crystals of every top-up count, wherever it was bought, and carry the account from station
/// to station; each is claimed once, by mail to the character the player picks.
/// </summary>
public sealed class KafraJourneyTests : IAsyncLifetime
{
    // The fixture's RechargeConfig 905 (invented): 1500 圣迹水晶 for 20 dollars, with a bonus paid in ServerBound.
    private const long Package = 905, PackageCrystals = 1500, PackageCost = 2000;
    private const long CrystalPack = 1001;
    private const string Password = "secret-pw", Moderator = "journey-mod";
    private const int Material = 3990001, Extra = 3990003, Zeny = 1;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private SyntheticHost? _host;
    private string _panel = "";

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_host != null) await _host.DisposeAsync();
    }

    private KafraJourneyService Journey => _host!.Service<KafraJourneyService>();
    private AccountStore Accounts => _host!.Service<AccountStore>();

    /// <summary>Three stations at 600, 1200 and 2000 crystals; <paramref name="percents"/> are their chances of a blessing.</summary>
    private async Task StartAsync(int[]? percents = null, Action<KafraJourneyOptions>? configure = null) => (_host, _panel) = await PanelTests.StartAsync(o =>
    {
        o.KafraPoints.Enabled = true;
        o.KafraPoints.DailyStipend = 0; // the balance is only what the test grants
        o.KafraJourney.Enabled = true;
        o.KafraJourney.PityTrips = 0;
        o.KafraJourney.Stations = [.. new[] { 600, 1200, 2000 }.Select((crystals, i) => Station(crystals, i, percents?[i] ?? 0))];
        // A pack of 圣迹水晶 at the package's price: no top-up.
        o.KafraShop.Packs = [new() { Id = CrystalPack, Name = "Crystal Pack", Points = PackageCost, Items = [new() { Item = 3, Count = 1500 }] }];
        o.TextLanguage = ServerOptions.English;
        o.GmAccounts = ["journey-admin"]; // with none listed, every account of a local server is an Admin
        o.Panel.Roles = new(StringComparer.Ordinal) { [Moderator] = "Moderator" };
        configure?.Invoke(o.KafraJourney);
    });

    private static KafraJourneyStation Station(long crystals, int index, int percent) => new()
    {
        Crystals = crystals, BlessingPercent = percent, Tickets = index == 2 ? 10 : 0,
        Goods = [new(Material, index + 1), new(Zeny, 100)], Pool = [new(Extra, 2, 1)],
    };

    /// <summary>A new account with one character, whose top-ups come to <paramref name="crystals"/>.</summary>
    private async Task<(string Account, long Role)> TravellerAsync(long crystals = 0, string? name = null)
    {
        string account = name ?? "trip" + Guid.NewGuid().ToString("N")[..10];
        Assert.Equal(AccountStore.Registration.Created, await Accounts.RegisterAsync(account, Password));
        var role = await _host!.Service<RoleStore>().CreateAsync(account, 1, "T" + account[4..], 1, 1000, 1, SyntheticData.Town, 0, 0, 0, 0);
        Assert.NotNull(role);
        if (crystals > 0) Assert.Equal(1, await Accounts.RecordKafraTopUpAsync(new("kafra/test/" + account, account, crystals, 1)));
        return (account, role.Id);
    }

    private async Task GrantAsync(string account, long points) => Assert.Equal(KafraChangeStatus.Applied,
        (await _host!.Service<KafraPointsService>().GrantAsync(account, points, "kafra/test/" + Guid.NewGuid(), "tester", null)).Status);

    private List<MailService.Letter> Letters(long role) => _host!.Service<RoleStore>().LoadMailbox(role) is { } box
        ? [.. JsonSerializer.Deserialize<MailService.Mailbox>(box)!.Letters] : [];

    private int Execute(string sql)
    {
        using var db = new SqliteConnection($"Data Source={Path.Combine(_host!.DataDir, "ro3emu.db")};Pooling=False");
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteNonQuery();
    }

    [Fact]
    public async Task TopUpsOfTheGameAndTheWebsiteCountTheirBaseCrystalsAndPacksDoNot()
    {
        await StartAsync();
        await using var bot = await _host!.InWorldAsync("Traveller");
        string account = bot.Account!;
        long role = Assert.Single(await _host.Service<RoleStore>().ForAccountAsync(account)).Id;
        await GrantAsync(account, 3 * PackageCost);

        await bot.SendGameAsync(NewActivityService.CreateOrder, new CreateOrderReq { ChargeType = 1, ChargeId = Package, Subject = "test" });
        var reply = await bot.Inbox.WaitAsync(e => e.IsGame(NewActivityService.CreateOrder), Wait);
        Assert.Equal(0, CreateOrderResp.Parser.ParseFrom(reply.Body).Result);
        Assert.Equal(PackageCrystals, (await Journey.RecordAsync(account)).Crystals);

        var shop = _host.Service<KafraShopService>();
        foreach (long offer in new[] { Package, CrystalPack })
            Assert.Equal(KafraShopStatus.Bought, (await shop.BuyAsync(account, role, offer, Guid.NewGuid().ToString("N"))).Status);
        Assert.Equal(2 * PackageCrystals, (await Journey.RecordAsync(account)).Crystals);

        // The purchases of before the table are found in the ledger again, once, with the same crystals.
        Assert.Equal(2, Execute("DELETE FROM kafra_topup"));
        var topUps = _host.Service<KafraTopUps>();
        for (int i = 0; i < 2; i++)
        {
            await topUps.SweepAsync(CancellationToken.None);
            Assert.Equal(2 * PackageCrystals, (await Journey.RecordAsync(account)).Crystals);
        }
        var left = Assert.Single(await Accounts.ReadKafraUncountedPurchasesAsync(KafraPointsService.Purchase));
        Assert.StartsWith("Crystal Pack: ", left.Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStationIsClaimedOnceAndMailedToTheCharacterChosen()
    {
        await StartAsync();
        var (account, role) = await TravellerAsync(2100);
        var (_, stranger) = await TravellerAsync(600);

        Assert.Equal(KafraJourneyStatus.NotYourCharacter, (await Journey.ClaimAsync(account, stranger, 0)).Status);
        Assert.Equal(KafraJourneyStatus.NotReached, (await Journey.ClaimAsync(account, role, 1)).Status); // the first is not claimed yet
        Assert.Equal(KafraJourneyStatus.UnknownAccount, (await Journey.ClaimAsync("nobody-here", role, 0)).Status);

        var claims = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Journey.ClaimAsync(account, role, 0)));
        Assert.Single(claims, c => c.Status == KafraJourneyStatus.Claimed);
        Assert.Equal(5, claims.Count(c => c.Status == KafraJourneyStatus.AlreadyClaimed));
        var letter = Assert.Single(Letters(role));
        Assert.Equal(("Kafra Journey", 0L, $"kafra/journey/{account}/0"), (letter.Title, letter.RemoveTime, letter.DeliveryKey));
        Assert.Equal([new MailService.Attachment(Material, 1), new MailService.Attachment(Zeny, 100)], letter.Attachments);

        Assert.Equal(KafraJourneyStatus.Claimed, (await Journey.ClaimAsync(account, role, 1)).Status);
        Assert.Equal(KafraJourneyStatus.Claimed, (await Journey.ClaimAsync(account, role, 2)).Status);
        Assert.Equal(KafraJourneyStatus.NotReached, (await Journey.ClaimAsync(account, role, 3)).Status); // 100 of 600 into the second trip
        var record = await Journey.RecordAsync(account);
        Assert.Equal(new KafraJourneyState(3, 10, 0, 0), record.State);
        Assert.Equal([(1L, 3, role), (1L, 2, role), (1L, 1, role)], record.Log.Select(s => (s.Trip, s.Station, s.RoleId)));
        Assert.Equal(3, Letters(role).Count);
        Assert.Empty(Letters(stranger));
    }

    [Fact]
    public async Task ClaimsForTwoCharactersAtOnceMailOneOfThem()
    {
        await StartAsync();
        var (account, first) = await TravellerAsync(600);
        var second = await _host!.Service<RoleStore>().CreateAsync(account, 1, "U" + account[4..], 1, 1000, 1, SyntheticData.Town, 0, 0, 0, 0);
        Assert.NotNull(second);
        var claims = await Task.WhenAll(Journey.ClaimAsync(account, first, 0), Journey.ClaimAsync(account, second.Id, 0));
        Assert.Equal([KafraJourneyStatus.Claimed, KafraJourneyStatus.AlreadyClaimed], claims.Select(c => c.Status).Order());
        Assert.Equal(1, Letters(first).Count + Letters(second.Id).Count);
    }

    [Fact]
    public async Task ABlessingWonAddsDrawsToTheStationsAfterIt()
    {
        await StartAsync([100, 100, 0]);
        var (account, role) = await TravellerAsync(2000);
        var stops = new List<KafraJourneyStop>();
        for (int place = 0; place < 3; place++) stops.Add((await Journey.ClaimAsync(account, role, place)).Stop!);

        Assert.Equal([(false, true, ""), (true, false, "3990003:2;3990003:2"), (true, false, "3990003:2;3990003:2")],
            stops.Select(s => (s.Blessed, s.Won, s.Extra)));
        Assert.Equal(stops, (await Journey.RecordAsync(account)).Log.Reverse());
        Assert.Contains(Letters(role), l => l.Attachments.SequenceEqual([new MailService.Attachment(Material, 2),
            new MailService.Attachment(Zeny, 100), new MailService.Attachment(Extra, 4)]));
        Assert.Equal(new KafraJourneyState(3, 10, 3, 1), (await Journey.RecordAsync(account)).State);
    }

    [Fact]
    public async Task TheLastStationsBlessingCoversTheNextTrip()
    {
        await StartAsync([0, 0, 100]);
        var (account, role) = await TravellerAsync(4000);
        var stops = new List<KafraJourneyStop>();
        for (int place = 0; place < 6; place++) stops.Add((await Journey.ClaimAsync(account, role, place)).Stop!);
        Assert.Equal([false, false, false, true, true, true], stops.Select(s => s.Blessed));
        Assert.Equal([false, false, true, false, false, true], stops.Select(s => s.Won));
    }

    [Fact]
    public async Task TheJourneyIsClosedBeforeItsFirstDayWhileOffAndWithoutItsItems()
    {
        await StartAsync(configure: o => o.From = "2999-01-01");
        await ClosedAsync();
        await StartAsync(configure: o => o.Enabled = false);
        await ClosedAsync();
        await StartAsync(configure: o => o.Stations[2].Pool = [new(987654, 1, 1)]);
        await ClosedAsync();

        async Task ClosedAsync()
        {
            var (account, role) = await TravellerAsync(600);
            Assert.Equal(KafraJourneyStatus.Closed, (await Journey.ClaimAsync(account, role, 0)).Status);
            Assert.Equal(PanelKafraJourney.Closed, await _host!.Service<IPanelAdminTools>().KafraJourneyAsync(account));
            Assert.Empty(Letters(role));
            await _host.DisposeAsync();
            _host = null;
        }
    }

    [Fact]
    public async Task APlayerClaimsOnThePanelAndARefusalIsItsMessage()
    {
        await StartAsync([100, 0, 0]);
        var (account, role) = await TravellerAsync(1300);
        using var browser = new PanelTests.PanelBrowser(_panel);
        Assert.Equal(HttpStatusCode.OK, (await browser.LoginAsync(account, Password)).StatusCode);

        var journey = await browser.GetJsonAsync("/api/account/journey");
        Assert.Equal((true, 1300L, 1L, 0L, 2L), (journey.GetProperty("open").GetBoolean(), journey.GetProperty("progress").GetInt64(),
            journey.GetProperty("trip").GetInt64(), journey.GetProperty("place").GetInt64(), journey.GetProperty("unclaimed").GetInt64()));
        Assert.Equal(["ready", "waiting", "ahead"], States(journey));
        Assert.Equal(role, Assert.Single(journey.GetProperty("characters").EnumerateArray()).GetProperty("id").GetInt64());
        // The pool names its goods and nothing of their chances.
        var station = journey.GetProperty("stations")[0];
        Assert.Equal(["item", "name", "icon", "count"], Assert.Single(station.GetProperty("pool").EnumerateArray()).EnumerateObject().Select(p => p.Name));
        Assert.DoesNotContain(station.EnumerateObject(), p => p.Name.Contains("chance", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync("/api/account/journey", new { character = role })).StatusCode);
        var claimed = await browser.PostAsync("/api/account/journey", new { character = role, place = 0 });
        Assert.Equal(HttpStatusCode.OK, claimed.StatusCode);
        var done = JsonDocument.Parse(await claimed.Content.ReadAsStringAsync()).RootElement;
        Assert.True(done.GetProperty("stop").GetProperty("won").GetBoolean());
        Assert.Equal(["claimed", "ready", "ahead"], States(done.GetProperty("state")));
        Assert.True(done.GetProperty("state").GetProperty("blessed").GetBoolean());
        Assert.Equal([false, true, true], done.GetProperty("state").GetProperty("stations").EnumerateArray().Select(s => s.GetProperty("blessed").GetBoolean()));

        var again = await browser.PostAsync("/api/account/journey", new { character = role, place = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Contains("claimed already", await again.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Single(Letters(role));

        static IEnumerable<string?> States(JsonElement journey) =>
            journey.GetProperty("stations").EnumerateArray().Select(s => s.GetProperty("state").GetString());
    }

    [Fact]
    public async Task AModeratorSeesAnAccountsJourneyAndAStrangerNone()
    {
        await StartAsync();
        var (account, _) = await TravellerAsync(700);
        await TravellerAsync(name: Moderator);
        string path = $"/api/admin/accounts/{account}/journey";

        using var staff = new PanelTests.PanelBrowser(_panel);
        Assert.Equal(HttpStatusCode.OK, (await staff.LoginAsync(Moderator, Password)).StatusCode);
        Assert.Equal(700, (await staff.GetJsonAsync(path)).GetProperty("crystals").GetInt64());
        Assert.Equal(HttpStatusCode.NotFound, (await staff.Http.GetAsync("/api/admin/accounts/nobody-here/journey")).StatusCode);

        using var player = new PanelTests.PanelBrowser(_panel);
        Assert.Equal(HttpStatusCode.OK, (await player.LoginAsync(account, Password)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await player.Http.GetAsync(path)).StatusCode);

        using var stranger = new PanelTests.PanelBrowser(_panel);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.Http.GetAsync("/api/account/journey")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await stranger.Http.GetAsync("/shop/journey")).StatusCode);
    }
}

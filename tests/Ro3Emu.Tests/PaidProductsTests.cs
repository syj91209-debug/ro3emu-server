using System.Globalization;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Romsg;
using Ro3Emu.Bot;
using Ro3Emu.Server;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Data;
using Ro3Emu.Server.Data.Config;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Tests;

/// <summary>The cash shop (2001-2004) with Ro3Emu:Shop:FreeProducts: top-ups, month cards and the pass without payment.</summary>
public sealed class PaidProductsTests : IAsyncLifetime
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "ro3emu-products-" + Guid.NewGuid().ToString("N"));
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(8);
    private readonly TestClock _clock = new();
    private WebApplication? _app;
    private string _http = "";
    private T Service<T>() where T : notnull => _app!.Services.GetRequiredService<T>();

    private sealed class TestClock : TimeProvider
    {
        private long _seconds = new DateTimeOffset(2026, 10, 8, 12, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(Interlocked.Read(ref _seconds));
        public void AdvanceDays(int count) => Interlocked.Add(ref _seconds, count * 86400L);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    private async Task StartAsync(bool free = true, bool points = false)
    {
        var (httpPort, microPort, gamePort) = TestPorts.FreePorts();
        _app = ServerHost.Create([], o =>
        {
            o.DataDir = _dataDir; o.GameDataDir = Path.Combine(ClientData.RepoRoot, "data");
            o.HttpPort = httpPort; o.MicroGatePort = microPort; o.GameGatePort = gamePort;
            o.PlayBook = 101; o.SeasonStart = "2026-10-05";
            o.Shop.FreeProducts = free;
            o.TextLanguage = ServerOptions.English; // the refusal texts asserted below
            o.KafraPoints.Enabled = points;
        }, _clock);
        await _app.StartAsync();
        _http = $"http://127.0.0.1:{httpPort}";
    }

    public async Task DisposeAsync()
    {
        if (_app != null) { await _app.StopAsync(); await _app.DisposeAsync(); }
        try { Directory.Delete(_dataDir, true); } catch (IOException) { }
    }

    private async Task<BotClient> InWorld(string name)
    {
        var bot = new BotClient(_http, File.ReadAllText(Path.Combine(_dataDir, "gate_rsa_public.pem")));
        await bot.LoginAsync(name.ToLowerInvariant(), "pw"); await bot.EnterGateAsync();
        await bot.EnterWorldAsync((await bot.CreateRoleAsync(name)).RoleBaseInfo.Id);
        return bot;
    }

    private GameSession Session(BotClient bot) => Service<SessionRegistry>().All().Single(s => s.Account == bot.Account && s.Role != null);
    private long Count(BotClient bot, int entry) => Service<CharacterService>().CountOf(Session(bot), entry);
    private Task Reconcile(BotClient bot) => Service<NewActivityService>().ReconcileAsync(Session(bot));

    private async Task Gm(BotClient bot, string command)
    {
        using var client = new HttpClient();
        (await client.PostAsync($"{_http}/ro3emu/gm?account={bot.Account}", Operator.Command(command))).EnsureSuccessStatusCode();
    }

    private static async Task<T> Next<T>(BotClient bot, uint id, MessageParser<T> parser) where T : IMessage<T> =>
        parser.ParseFrom((await bot.Inbox.WaitAsync(e => e.IsGame(id), Wait)).Body);

    private static async Task<CreateOrderResp> Buy(BotClient bot, long type, long id)
    {
        await bot.SendGameAsync(NewActivityService.CreateOrder, new CreateOrderReq { ChargeType = type, ChargeId = id, Subject = "test" });
        return await Next(bot, NewActivityService.CreateOrder, CreateOrderResp.Parser);
    }

    private static async Task<long[]> FirstAwards(BotClient bot)
    {
        await bot.SendGameAsync(NewActivityService.FirstRechargeAward, new GetRechargeFirstAwardReq());
        var response = await Next(bot, NewActivityService.FirstRechargeAward, GetRechargeFirstAwardResp.Parser);
        Assert.Equal(0, response.Result);
        return [.. response.IdList];
    }

    [ClientDataFact]
    public async Task TopUpsPayTheirPackageWithTheFirstPurchaseBonusOnceAndAreCappedPerDay()
    {
        await StartAsync();
        await using var bot = await InWorld("Spender");
        var package = RechargeConfig.All(Service<GameData>()).First(r => r.Platform == 3 && r.AwardBonus.Length >= 2);
        Assert.Contains(package.Id, await FirstAwards(bot));
        // The package sells 圣迹水晶 and pays both bonuses in ServerBound, which is credited as 圣迹水晶 (ItemId.Credited).
        Assert.Equal((ItemId.Crystal, ItemId.ServerBoundCrystal, ItemId.ServerBoundCrystal),
            ((int)package.Award[0], (int)package.FirstChargeAward[0], (int)package.AwardBonus[0]));
        long crystal = Count(bot, ItemId.Crystal);

        var first = await Buy(bot, 1, package.Id);
        Assert.Equal(0, first.Result);
        Assert.Equal("{}", first.OrderData);
        Assert.NotEmpty(first.OrderId);
        Assert.Equal(package.Id, (await Next(bot, NewActivityService.FirstRechargeUpdate, UpdateRechargeFirstAwardResp.Parser)).RechargeId);
        Assert.Equal(crystal += package.Award[1] + package.FirstChargeAward[1], Count(bot, ItemId.Crystal));
        Assert.Equal(0, Count(bot, ItemId.ServerBoundCrystal));
        Assert.DoesNotContain(package.Id, await FirstAwards(bot));

        var again = await Buy(bot, 1, package.Id);
        Assert.Equal(ErrorCodes.TopUpLimit, again.Result);
        Assert.Equal("Purchase limit reached", again.ErrMsg);

        _clock.AdvanceDays(1);
        Assert.Equal(0, (await Buy(bot, 1, package.Id)).Result);
        Assert.Equal(crystal + package.Award[1] + package.AwardBonus[1], Count(bot, ItemId.Crystal));
        Assert.Equal(0, Count(bot, ItemId.ServerBoundCrystal));

        long mobile = RechargeConfig.All(Service<GameData>()).First(r => r.Platform != 3).Id;
        Assert.Equal(ErrorCodes.TopUpOption, (await Buy(bot, 1, mobile)).Result);
        Assert.Equal(ErrorCodes.TopUpType, (await Buy(bot, 9, package.Id)).Result);
    }

    [ClientDataFact]
    public async Task MonthCardProductsStartTheCardWithItsBuyAwardUpToTheDayLimit()
    {
        await StartAsync();
        await using var bot = await InWorld("Subscriber");
        await Gm(bot, "!lvl 20");
        await Reconcile(bot);
        var card = MonthCardConfig.All(Service<GameData>()).First();
        long crystal = Count(bot, 3);
        Assert.Equal(0, (await Buy(bot, 2, card.Product)).Result);
        var month = Session(bot).Activities.NewActivities!.ActivityInfo[199].ActivityParam.MonthCard;
        Assert.Equal(card.Day + 1, month.Infos[card.Id].LastDays);
        Assert.Equal(0, Count(bot, (int)card.Item));
        Assert.True(Count(bot, 3) > crystal); // _iBuyAward

        int bought = 1;
        while ((await Buy(bot, 2, card.Product)).Result == 0) bought++;
        Assert.Equal((int)((card.DayLimit - 1) / card.Day), bought);
        Assert.Equal(ErrorCodes.TopUpLimit, (await Buy(bot, 2, card.Product)).Result);
    }

    [ClientDataFact]
    public async Task AMonthCardItemFromAnotherSourcePaysItsBuyAwardToo()
    {
        await StartAsync();
        await using var bot = await InWorld("Gifted");
        await Gm(bot, "!lvl 20");
        await Reconcile(bot);
        var card = MonthCardConfig.All(Service<GameData>()).First();
        long crystal = Count(bot, 3);
        Assert.Equal(0, (await Buy(bot, 2, card.Product)).Result);
        long paid = Count(bot, 3) - crystal;
        Assert.True(paid > 0);
        await Gm(bot, $"!item {card.Item} 2");
        await Reconcile(bot);
        Assert.Equal(0, Count(bot, (int)card.Item));
        Assert.Equal(crystal + 3 * paid, Count(bot, 3));
        await Reconcile(bot);
        Assert.Equal(crystal + 3 * paid, Count(bot, 3)); // once
    }

    [ClientDataFact]
    public async Task ThePassProductOpensThePremiumTrackOnceAndTheGiftTokenIsOneAtATime()
    {
        await StartAsync();
        await using var bot = await InWorld("Patron");
        await Gm(bot, "!lvl 99");
        await Reconcile(bot);
        Assert.False(Session(bot).Activities.NewActivities!.ActivityInfo[200].ActivityParam.BattlePass.Premium);
        // enum_ProductId.BattlePass: one premium item per open pass that takes it (Pass I and II share item 703).
        var takers = BattlePassConfig.All(Service<GameData>()).Where(p => p.PremiumItemId == 703
            && Session(bot).Activities.NewActivities!.ActivityInfo.ContainsKey(p.Id)).ToList();
        long result;
        int bought = 0;
        while ((result = (await Buy(bot, 2, 7)).Result) == 0) bought++;
        Assert.Equal(ErrorCodes.AlreadyPurchased, result);
        Assert.InRange(bought, 1, takers.Count);
        Assert.True(Session(bot).Activities.NewActivities!.ActivityInfo[200].ActivityParam.BattlePass.Premium);
        Assert.Equal(0, Count(bot, 703));

        Assert.Equal(0, (await Buy(bot, 2, 8)).Result); // BattlePass_GIFT
        Assert.Equal(1, Count(bot, 1020001));
        Assert.Equal(ErrorCodes.TopUpLimit, (await Buy(bot, 2, 8)).Result);
    }

    [ClientDataFact]
    public async Task TheNovicePassProductOpensItsPremiumTrackForItsPointsOnce()
    {
        await StartAsync(free: false, points: true);
        await using var bot = await InWorld("Novice");
        await Gm(bot, $"!lvl {PassOpenLevel.Novice(Service<GameData>())}");
        await Reconcile(bot);
        var points = Service<KafraPointsService>();
        var role = Session(bot).Role;
        Assert.NotNull(role);
        string account = role.Account;
        long cost = points.Price(9.8); // 980 at the default 100 a dollar
        Assert.Equal(ErrorCodes.KafraPointsShort, (await Buy(bot, 2, ActivityPassService.NovicePassProduct)).Result);
        Assert.False(Session(bot).Activities.NewActivities!.ActivityInfo[9201].ActivityParam.BattlePass.Premium);

        Assert.Equal(KafraChangeStatus.Applied, (await points.GrantAsync(account, 2 * cost, "kafra/test/novice", "test", null)).Status);
        Assert.Equal(0, (await Buy(bot, 2, ActivityPassService.NovicePassProduct)).Result);
        Assert.True(Session(bot).Activities.NewActivities!.ActivityInfo[9201].ActivityParam.BattlePass.Premium);
        Assert.Equal(0, Count(bot, 920703));
        Assert.Equal(cost, await points.BalanceAsync(account));
        Assert.Equal(ErrorCodes.AlreadyPurchased, (await Buy(bot, 2, ActivityPassService.NovicePassProduct)).Result);
        Assert.Equal(cost, await points.BalanceAsync(account));
    }

    [ClientDataFact]
    public async Task InPointsModeAnOrderCostsItsListedPriceInKafraPointsWithoutADailyCap()
    {
        await StartAsync(free: false, points: true);
        await using var bot = await InWorld("Saver");
        var points = Service<KafraPointsService>();
        var role = Session(bot).Role;
        Assert.NotNull(role);
        string account = role.Account;
        var package = RechargeConfig.All(Service<GameData>()).Where(r => r.Platform == 3 && r.AwardBonus.Length >= 2 && r.Price > 0)
            .MinBy(r => r.Price);
        long cost = points.Price(package.Price), crystal = Count(bot, (int)package.Award[0]);
        // The account was stamped with the real date, after this clock's: no daily points are owed yet.
        Assert.Equal(0, await points.BalanceAsync(account));

        var refused = await Buy(bot, 1, package.Id);
        Assert.Equal(ErrorCodes.KafraPointsShort, refused.Result);
        Assert.Contains(cost.ToString(CultureInfo.InvariantCulture), refused.ErrMsg);
        Assert.Equal(crystal, Count(bot, (int)package.Award[0]));

        Assert.Equal(KafraChangeStatus.Applied, (await points.GrantAsync(account, 2 * cost, "kafra/test/topup", "test", null)).Status);
        Assert.Equal(0, (await Buy(bot, 1, package.Id)).Result);
        Assert.Equal(0, (await Buy(bot, 1, package.Id)).Result); // no FreeTopUpsPerDay cap: the points are the limit
        // The first order pays the first-purchase bonus, the second the repeat bonus, both as 圣迹水晶 (ItemId.Credited).
        Assert.Equal(crystal + 2 * package.Award[1] + package.FirstChargeAward[1] + package.AwardBonus[1], Count(bot, ItemId.Crystal));
        Assert.Equal(0, await points.BalanceAsync(account));
        var ledger = await Service<AccountStore>().ReadKafraLedgerAsync(account, 10);
        Assert.Equal([-cost, -cost], ledger.Where(e => e.Kind == KafraPointsService.Purchase).Select(e => e.Delta));
        Assert.All(ledger.Where(e => e.Kind == KafraPointsService.Purchase), e => Assert.Equal(role.Id, e.RoleId));
        Assert.Equal(ErrorCodes.KafraPointsShort, (await Buy(bot, 1, package.Id)).Result);
    }

    [ClientDataFact]
    public async Task WithFreeProductsOffEveryOrderIsUnavailable()
    {
        await StartAsync(free: false);
        await using var bot = await InWorld("Window");
        long crystal = Count(bot, 3);
        var refused = await Buy(bot, 1, RechargeConfig.All(Service<GameData>()).First(r => r.Platform == 3).Id);
        Assert.Equal(ErrorCodes.FeatureUnavailable, refused.Result);
        Assert.NotEmpty(refused.ErrMsg);
        Assert.Equal(crystal, Count(bot, 3));
        await bot.SendGameAsync(NewActivityService.FirstRechargeAward, new GetRechargeFirstAwardReq());
        Assert.Equal(ErrorCodes.FeatureUnavailable,
            (await Next(bot, NewActivityService.FirstRechargeAward, GetRechargeFirstAwardResp.Parser)).Result);
    }
}

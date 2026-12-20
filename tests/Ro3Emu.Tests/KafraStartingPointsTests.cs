using Ro3Emu.Panel;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Tests;

/// <summary>
/// The starting Kafra Points (KafraStartingPoints, docs/systems/kafra-points.md#starting-points; a fork addition, not
/// original behavior): an account is credited them once, at its first game login (whether that login registered it or
/// the panel did), or at the next start when it was made before they were on.
/// </summary>
public sealed class KafraStartingPointsTests : IAsyncLifetime
{
    private const long Starting = 1234; // invented, not the live 3000
    private long _starting = Starting;
    private SyntheticHost? _host;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_host != null) await _host.DisposeAsync();
    }

    private KafraPointsService Points => _host!.Service<KafraPointsService>();

    private async Task StartAsync() => _host = await SyntheticHost.StartAsync(o =>
    {
        o.KafraPoints.Enabled = true;
        o.KafraPoints.DailyStipend = 0;
        o.KafraPoints.StartingPoints = _starting;
    });

    private async Task<List<KafraLedgerEntry>> StartingEntriesAsync(string account) =>
        [.. (await _host!.Service<AccountStore>().ReadKafraLedgerAsync(account, 50)).Where(e => e.Kind == KafraPointsService.Starting)];

    private Task SweepAsync() => _host!.Service<KafraStartingPoints>().SweepAsync(CancellationToken.None);

    [Fact]
    public async Task AnAccountRegisteredAtItsFirstGameLoginStartsWithThePointsOnce()
    {
        await StartAsync();
        await (await _host!.InWorldAsync("Starter")).DisposeAsync();

        Assert.Equal(Starting, await Points.BalanceAsync("starter"));
        Assert.Equal(Starting, Assert.Single(await StartingEntriesAsync("starter")).Delta);

        await _host.RestartAsync();
        await SweepAsync();
        await (await _host.InWorldAsync("Starter", create: false)).DisposeAsync();
        Assert.Equal(Starting, await Points.BalanceAsync("starter"));
        Assert.Single(await StartingEntriesAsync("starter"));
    }

    [Fact]
    public async Task AnAccountRegisteredOnThePanelGetsThePointsAtItsFirstGameLogin()
    {
        await StartAsync();
        Assert.Equal(PanelRegistration.Created, await _host!.Service<IPanelBackend>().RegisterAsync("panelstarter", "secret-pw"));
        Assert.Equal(0, await Points.BalanceAsync("panelstarter"));

        await using (var bot = _host.NewBot()) await bot.LoginAsync("panelstarter", "secret-pw");
        Assert.Equal(Starting, await Points.BalanceAsync("panelstarter"));
        Assert.Single(await StartingEntriesAsync("panelstarter"));
    }

    [Fact]
    public async Task AnAccountMadeBeforeThePointsGetsThemAtTheNextStartOnce()
    {
        _starting = 0;
        await StartAsync();
        Assert.Equal(AccountStore.Registration.Created, await _host!.Service<AccountStore>().RegisterAsync("veteran", "secret-pw"));
        Assert.Equal(0, await Points.BalanceAsync("veteran"));
        Assert.Empty(await StartingEntriesAsync("veteran"));

        _starting = Starting;
        await _host.RestartAsync();
        await SweepAsync();
        Assert.Equal(Starting, await Points.BalanceAsync("veteran"));

        await _host.RestartAsync();
        await SweepAsync();
        Assert.Equal(Starting, await Points.BalanceAsync("veteran"));
        Assert.Single(await StartingEntriesAsync("veteran"));
    }
}

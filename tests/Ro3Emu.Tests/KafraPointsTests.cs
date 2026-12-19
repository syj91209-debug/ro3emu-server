using System.Globalization;
using Microsoft.Data.Sqlite;
using Romsg;
using Ro3Emu.Panel;
using Ro3Emu.Server;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Tests;

/// <summary>
/// Kafra Points (KafraPointsService, docs/systems/kafra-points.md; a fork addition, not original behavior): every
/// account is owed the daily points from the later of its creation day and StipendFrom, credited when its wallet is
/// written; grants happen once per key and a take-back never leaves the balance below zero.
/// </summary>
public sealed class KafraPointsTests : IAsyncLifetime
{
    private const long Stipend = 150; // invented, not the default 200
    private static readonly DateTimeOffset Noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly ManualClock _clock = new(Noon);
    private SyntheticHost? _host;

    private sealed class ManualClock(DateTimeOffset initial) : TimeProvider
    {
        private long _ticks = initial.UtcTicks;
        public void AdvanceDays(int days) => Interlocked.Add(ref _ticks, TimeSpan.FromDays(days).Ticks);
        public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_host != null) await _host.DisposeAsync();
    }

    private KafraPointsService Points => _host!.Service<KafraPointsService>();

    private async Task StartAsync(bool enabled = true, string stipendFrom = "", string drawFrom = "", List<KafraDrawTier>? tiers = null,
        string stipendUntil = "")
    {
        _host = await SyntheticHost.StartAsync(o =>
        {
            o.KafraPoints.Enabled = enabled;
            o.KafraPoints.DailyStipend = Stipend;
            o.KafraPoints.StipendFrom = stipendFrom;
            o.KafraPoints.DrawFrom = drawFrom;
            o.KafraPoints.StipendUntil = stipendUntil;
            o.KafraPoints.DrawTiers = tiers ?? [];
        }, _clock);
    }

    /// <summary>A new account whose created_utc is set to <paramref name="created"/> (RegisterAsync stamps the real time).</summary>
    private async Task<string> AccountAsync(DateTimeOffset created)
    {
        string account = "kafra" + Guid.NewGuid().ToString("N")[..10];
        Assert.Equal(AccountStore.Registration.Created, await _host!.Service<AccountStore>().RegisterAsync(account, "secret-pw"));
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE account SET created_utc = $created WHERE name = $account";
        cmd.Parameters.AddWithValue("$created", created.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$account", account);
        Assert.Equal(1, cmd.ExecuteNonQuery());
        return account;
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection($"Data Source={Path.Combine(_host!.DataDir, "ro3emu.db")};Pooling=False");
        db.Open();
        return db;
    }

    private Task<List<KafraLedgerEntry>> LedgerAsync(string account) => _host!.Service<AccountStore>().ReadKafraLedgerAsync(account, 50);

    [Fact]
    public async Task TheDailyPointsAreOwedFromTheCreationDayAndCreditedOnceADay()
    {
        await StartAsync();
        string account = await AccountAsync(Noon.AddDays(-2));
        Assert.Equal(3 * Stipend, await Points.BalanceAsync(account)); // a read shows the days owed
        Assert.Empty(await LedgerAsync(account));

        Assert.Equal(new KafraChangeResult(KafraChangeStatus.Applied, 3 * Stipend + 50),
            await Points.GrantAsync(account, 50, "kafra/test/a", "tester", "welcome"));
        var ledger = await LedgerAsync(account);
        Assert.Equal([(50L, 3 * Stipend + 50, KafraPointsService.Grant), (3 * Stipend, 3 * Stipend, KafraPointsChangePlan.Stipend)],
            ledger.Select(e => (e.Delta, e.Balance, e.Kind)));
        Assert.Equal("3", ledger[1].Note);
        Assert.Null(ledger[1].Actor);
        Assert.Equal(("tester", "welcome"), (ledger[0].Actor, ledger[0].Note));

        // The same key applies nothing again, and the same day credits nothing again.
        Assert.Equal(new KafraChangeResult(KafraChangeStatus.Duplicate, 3 * Stipend + 50),
            await Points.GrantAsync(account, 50, "kafra/test/a", "tester", "welcome"));
        Assert.Equal(KafraChangeStatus.Applied, (await Points.GrantAsync(account, 1, "kafra/test/b", "tester", null)).Status);
        Assert.Equal(3, (await LedgerAsync(account)).Count);

        _clock.AdvanceDays(1);
        Assert.Equal(4 * Stipend + 51, await Points.BalanceAsync(account));
        Assert.Equal(new KafraChangeResult(KafraChangeStatus.Applied, 4 * Stipend + 52),
            await Points.GrantAsync(account, 1, "kafra/test/c", "tester", null));
        Assert.Equal("1", (await LedgerAsync(account))[1].Note);
    }

    [Fact]
    public async Task ATakeBackTheBalanceCannotPayIsRefusedWithTheDaysOwed()
    {
        await StartAsync();
        string account = await AccountAsync(Noon);
        Assert.Equal(new KafraChangeResult(KafraChangeStatus.NotEnough, Stipend),
            await Points.GrantAsync(account, -(Stipend + 1), "kafra/test/take", "tester", null));
        // The refusal rolled back the day's credit with it.
        Assert.False((await Points.WalletAsync(account)).Exists);
        Assert.Empty(await LedgerAsync(account));

        Assert.Equal(new KafraChangeResult(KafraChangeStatus.Applied, 0),
            await Points.GrantAsync(account, -Stipend, "kafra/test/take", "tester", null));
        Assert.Equal(new KafraChangeResult(KafraChangeStatus.UnknownAccount, 0),
            await Points.GrantAsync("nobody" + Guid.NewGuid().ToString("N")[..8], 10, "kafra/test/none", "tester", null));
        Assert.Null(await Points.BalanceAsync("nobody"));
    }

    [Fact]
    public async Task NoDayBeforeStipendFromIsOwed()
    {
        await StartAsync(stipendFrom: "2026-12-03");
        string account = await AccountAsync(Noon.AddDays(-30));
        Assert.Equal(0, await Points.BalanceAsync(account));
        Assert.Equal(new KafraChangeResult(KafraChangeStatus.Applied, 10), await Points.GrantAsync(account, 10, "kafra/test/early", "tester", null));

        _clock.AdvanceDays(1); // 12-02: still before the start
        Assert.Equal(10, await Points.BalanceAsync(account));
        _clock.AdvanceDays(1); // 12-03: the first day owed
        Assert.Equal(10 + Stipend, await Points.BalanceAsync(account));
    }

    [Fact]
    public void AWalletWrittenBeforeTheStartDayIsOwedOnlyFromIt()
    {
        long start = 1000;
        var written = new KafraWalletState(true, 5, start - 20, "2026-01-01T00:00:00Z");
        Assert.Equal(0, written.Owed(start - 1, start, Stipend));
        Assert.Equal(2 * Stipend, written.Owed(start + 1, start, Stipend));
        Assert.Equal(Stipend, (written with { StipendDay = start }).Owed(start + 1, start, Stipend));
        Assert.Equal(0, written.Owed(start + 1, start, 0));
        Assert.Equal(Stipend, new KafraWalletState(false, 0, 0, null).Owed(start, start, Stipend));
    }

    [Fact]
    public async Task WhileOffNoDailyPointsAreOwedButGrantsStillLand()
    {
        await StartAsync(enabled: false);
        string account = await AccountAsync(Noon.AddDays(-5));
        Assert.Equal(0, Points.DailyStipend);
        Assert.Equal(0, await Points.BalanceAsync(account));
        Assert.Equal(new KafraChangeResult(KafraChangeStatus.Applied, 7), await Points.GrantAsync(account, 7, "kafra/test/off", "tester", null));
        Assert.Single(await LedgerAsync(account));
    }

    [Fact]
    public async Task APanelGrantWritesItsAuditRowWithTheChange()
    {
        await StartAsync();
        string account = await AccountAsync(Noon);
        var tools = _host!.Service<IPanelAdminTools>();
        var after = await tools.GrantKafraPointsAsync("staff1", account, 300, "event prize");
        Assert.Equal((true, Stipend + 300, Stipend), (after.Enabled, after.Balance, after.DailyStipend));
        Assert.Equal(("staff1", "event prize"), (after.Ledger[0].Actor, after.Ledger[0].Note));

        await Assert.ThrowsAsync<PanelRefusalException>(() => tools.GrantKafraPointsAsync("staff1", account, -10_000, ""));
        await Assert.ThrowsAsync<PanelRefusalException>(() => tools.GrantKafraPointsAsync("staff1", "nobody-here", 5, ""));
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT admin, detail FROM admin_audit WHERE action = $action AND target = $account";
        cmd.Parameters.AddWithValue("$action", AdminAudit.KafraPoints);
        cmd.Parameters.AddWithValue("$account", account);
        using var reader = cmd.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(("staff1", "+300: event prize"), (reader.GetString(0), reader.GetString(1)));
        Assert.False(reader.Read());
    }

    [Fact]
    public async Task APriceIsTheListedDollarsTimesThePointsPerDollarRoundedUp()
    {
        await StartAsync();
        Assert.Equal(99, Points.Price(0.99));
        Assert.Equal(4999, Points.Price(49.99));
        Assert.Equal(1, Points.Price(0.001));
        Assert.Equal(0, Points.Price(0));
        Assert.Equal(0, Points.Price(double.NaN));
    }

    [Fact]
    public void TheOwnersDrawExpectsFourThousandPointsAndEachRollFallsInItsTier()
    {
        var tiers = KafraPointsOptions.DefaultDrawTiers;
        Assert.Equal(1000, tiers.Sum(t => t.Weight));
        Assert.Equal(4_000_000, tiers.Sum(t => t.Points * t.Weight)); // 4000 points a draw, in thousandths
        Assert.Equal(1_000, KafraPointsService.Pick(tiers, 0));
        Assert.Equal(1_000, KafraPointsService.Pick(tiers, 279));
        Assert.Equal(2_000, KafraPointsService.Pick(tiers, 280));
        Assert.Equal(30_000, KafraPointsService.Pick(tiers, 994));
        Assert.Equal(100_000, KafraPointsService.Pick(tiers, 995));
        Assert.Equal(100_000, KafraPointsService.Pick(tiers, 999));
        Assert.Throws<ArgumentOutOfRangeException>(() => KafraPointsService.Pick(tiers, 1000));
    }

    [Fact]
    public void ADrawTierOutsideItsBoundsRefusesTheStart()
    {
        var options = new KafraPointsOptions { DrawTiers = [new() { Points = 10, Weight = 0 }] };
        Assert.Throws<ArgumentOutOfRangeException>(options.Validate);
        options = new KafraPointsOptions { DrawFrom = "12/20/2026" };
        Assert.Throws<ArgumentOutOfRangeException>(options.Validate);
    }

    [Fact]
    public async Task TheDailyPointsEndTheDayBeforeTheDrawAndEachDayDrawsOnce()
    {
        await StartAsync(drawFrom: "2026-12-03", tiers: [new() { Points = 777, Weight = 1 }]); // invented tier
        string account = await AccountAsync(Noon.AddDays(-2)); // 11-29
        Assert.Null(await Points.DrawAsync(account, 0)); // 12-01: no draw yet
        Assert.Equal(0, Points.DrawAverage);
        _clock.AdvanceDays(2); // 12-03: the stipend days are 11-29 to 12-02
        Assert.Equal(4 * Stipend, await Points.BalanceAsync(account));
        Assert.Equal(777, Points.DrawAverage);

        Assert.Equal(new KafraDrawResult(777, 4 * Stipend + 777), await Points.DrawAsync(account, 0));
        Assert.Null(await Points.DrawAsync(account, 0)); // once a day
        var ledger = await LedgerAsync(account);
        Assert.Equal([(777L, KafraPointsService.Draw, (string?)null), (4 * Stipend, KafraPointsChangePlan.Stipend, "4")],
            ledger.Select(e => (e.Delta, e.Kind, e.Note)));

        _clock.AdvanceDays(1);
        Assert.Equal(4 * Stipend + 777, await Points.BalanceAsync(account)); // no stipend for the draw days
        Assert.Equal(new KafraDrawResult(777, 4 * Stipend + 2 * 777), await Points.DrawAsync(account, 0));
    }

    [Fact]
    public async Task StipendUntilKeepsTheDrawsFirstDayOwed()
    {
        await StartAsync(drawFrom: "2026-12-01", stipendUntil: "2026-12-01", tiers: [new() { Points = 777, Weight = 1 }]); // invented tier
        string account = await AccountAsync(Noon.AddDays(-2)); // 11-29: owed 11-29 to 12-01, today included
        Assert.Equal(new KafraDrawResult(777, 3 * Stipend + 777), await Points.DrawAsync(account, 0));
        _clock.AdvanceDays(1);
        Assert.Equal(3 * Stipend + 777, await Points.BalanceAsync(account)); // 12-02 is owed nothing
    }

    [Fact]
    public async Task TheFirstLoginOfTheDayDrawsAndTheMarqueeTellsTheRole()
    {
        await StartAsync(drawFrom: "2026-12-01", tiers: [new() { Points = 555, Weight = 1 }]); // invented tier
        await using var alice = await _host!.InWorldAsync("Alice"); // the login hooks run before the scene push it waits for
        Assert.Equal([555L], (await LedgerAsync("alice")).Where(e => e.Kind == KafraPointsService.Draw).Select(e => e.Delta));

        _clock.Advance(KafraDailyDraw.NoticeDelay + TimeSpan.FromSeconds(1));
        string text = BroadCastNotify.Parser.ParseFrom((await alice.Inbox.WaitAsync(e => e.IsGame(GmCommands.BroadcastNotify),
            TimeSpan.FromSeconds(10))).Body).Content;
        Assert.Contains("555", text);
        Assert.Null(await Points.DrawAsync("alice", 0)); // the account drew today
    }
}

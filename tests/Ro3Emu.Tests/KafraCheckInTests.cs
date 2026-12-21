using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Ro3Emu.Server;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Tests;

/// <summary>
/// The website's daily check-in (KafraCheckInService, docs/systems/kafra-points.md; a fork addition, not original
/// behavior): once a game day an account with a character is paid its value rounded down, then the value moves by 1%
/// (steady) or by a draw from the account's own range for the day (floating); a value below the base goes back to it for
/// points.
/// </summary>
public sealed class KafraCheckInTests : IAsyncLifetime
{
    private const string Password = "secret-pw";
    private const long Scale = KafraCheckInPlan.Scale;
    private const long Base = 2000 * Scale;
    private static readonly DateTimeOffset Noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly ManualClock _clock = new(Noon);
    private SyntheticHost? _host;
    private string _panel = "";

    private sealed class ManualClock(DateTimeOffset initial) : TimeProvider
    {
        private long _ticks = initial.UtcTicks;
        public void AdvanceDays(int days) => Interlocked.Add(ref _ticks, TimeSpan.FromDays(days).Ticks);
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_host != null) await _host.DisposeAsync();
    }

    private KafraCheckInService CheckIn => _host!.Service<KafraCheckInService>();

    private async Task StartAsync(bool enabled = true, string from = "") => (_host, _panel) = await PanelTests.StartAsync(o =>
    {
        o.KafraPoints.Enabled = true;
        o.KafraPoints.DailyStipend = 0; // the balance is only what the check-in pays and the test grants
        o.KafraPoints.CheckIn.Enabled = enabled;
        o.KafraPoints.CheckIn.From = from;
        o.TextLanguage = ServerOptions.English;
    }, _clock);

    /// <summary>A new account, with one character unless <paramref name="character"/> is false.</summary>
    private async Task<string> PlayerAsync(bool character = true)
    {
        string account = "day" + Guid.NewGuid().ToString("N")[..10];
        Assert.Equal(AccountStore.Registration.Created, await _host!.Service<AccountStore>().RegisterAsync(account, Password));
        if (character) await CharacterAsync(account);
        return account;
    }

    private async Task CharacterAsync(string account) => Assert.NotNull(await _host!.Service<RoleStore>().CreateAsync(account, 1,
        "C" + account[^10..], 1, 1000, 1, SyntheticData.Town, 0, 0, 0, 0));

    /// <summary>Writes the check-in value of <paramref name="account"/> as if earlier days had left it there.</summary>
    private void SetValue(string account, long units)
    {
        using var db = new SqliteConnection($"Data Source={Path.Combine(_host!.DataDir, "ro3emu.db")};Pooling=False");
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO kafra_checkin(account, value) VALUES($account, $value) ON CONFLICT(account) DO UPDATE SET value = $value";
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$value", units);
        Assert.Equal(1, cmd.ExecuteNonQuery());
    }

    private Task<List<KafraLedgerEntry>> LedgerAsync(string account) => _host!.Service<AccountStore>().ReadKafraLedgerAsync(account, 50);

    [Fact]
    public async Task TheSteadyCheckInPaysTheValueRoundedDownOnceADayAndAddsOnePercent()
    {
        await StartAsync();
        string account = await PlayerAsync();

        Assert.Equal(new KafraCheckInOutcome(KafraCheckInStatus.Done, 2000, Base, 2020 * Scale, 100, 2000),
            await CheckIn.CheckInAsync(account, KafraCheckInService.Stable));
        Assert.Equal(KafraCheckInStatus.AlreadyToday, (await CheckIn.CheckInAsync(account, KafraCheckInService.Float)).Status);
        _clock.AdvanceDays(1);
        Assert.Equal(new KafraCheckInOutcome(KafraCheckInStatus.Done, 2020, 2020 * Scale, 20_402_000, 100, 4020),
            await CheckIn.CheckInAsync(account, KafraCheckInService.Stable));
        // A missed day costs nothing: the value waits.
        _clock.AdvanceDays(3);
        Assert.Equal(new KafraCheckInOutcome(KafraCheckInStatus.Done, 2040, 20_402_000, 20_606_020, 100, 6060),
            await CheckIn.CheckInAsync(account, KafraCheckInService.Stable));

        Assert.Equal([2040L, 2020, 2000], (await LedgerAsync(account)).Where(e => e.Kind == KafraCheckInPlan.Kind && e.Note == KafraCheckInService.Stable)
            .Select(e => e.Delta));
        var view = await CheckIn.ViewAsync(account);
        Assert.NotNull(view);
        Assert.Equal((true, true, 20_606_020L, true, 6060L), (view.Open, view.Eligible, view.ValueUnits, view.CheckedIn, view.Balance));
        Assert.Equal([2040L, 2020, 2000], view.Log.Select(e => e.Points));
    }

    [Fact]
    public async Task TheFloatingCheckInDrawsFromTheAccountsRangeForTheDay()
    {
        await StartAsync();
        string account = await PlayerAsync();
        long today = _host!.Service<KafraPointsService>().Today;
        int x = await CheckIn.RangeAsync(account, today);
        Assert.InRange(x, 1, 50);
        Assert.Equal(x, await CheckIn.RangeAsync(account, today));
        Assert.Equal(x, (await CheckIn.ViewAsync(account))!.RangeX);

        var outcome = await CheckIn.CheckInAsync(account, KafraCheckInService.Float);
        Assert.Equal((KafraCheckInStatus.Done, 2000L, Base), (outcome.Status, outcome.Points, outcome.ValueBefore));
        Assert.InRange(outcome.ChangeBasisPoints, -x * 100, (x + 1) * 100);
        Assert.Equal(KafraCheckInPlan.Next(Base, outcome.ChangeBasisPoints, 0), outcome.ValueAfter);
        var entry = Assert.Single((await CheckIn.ViewAsync(account))!.Log);
        Assert.Equal((KafraCheckInService.Float, x, outcome.ChangeBasisPoints, outcome.ValueAfter),
            (entry.Kind, entry.RangeX, entry.ChangeBasisPoints, entry.ValueAfter));
        Assert.Equal(KafraCheckInService.Float, Assert.Single(await LedgerAsync(account), e => e.Kind == KafraCheckInPlan.Kind).Note);
    }

    [Fact]
    public void TheRangeCoversItsBoundsAndDependsOnTheSecretTheAccountAndTheDay()
    {
        byte[] secret = [.. Enumerable.Range(1, 32).Select(i => (byte)i)], other = [.. secret.Select(b => (byte)(b ^ 0x5A))];
        var seen = new HashSet<int>();
        for (long day = 0; day < 2000; day++) seen.Add(KafraCheckInService.Range(secret, "alice", day, 1, 50));
        Assert.Equal(Enumerable.Range(1, 50), seen.Order());
        Assert.Equal(KafraCheckInService.Range(secret, "alice", 7, 1, 50), KafraCheckInService.Range(secret, "alice", 7, 1, 50));
        Assert.Contains(Enumerable.Range(0, 20), d => KafraCheckInService.Range(secret, "alice", d, 1, 50) != KafraCheckInService.Range(secret, "bob", d, 1, 50));
        Assert.Contains(Enumerable.Range(0, 20), d => KafraCheckInService.Range(secret, "alice", d, 1, 50) != KafraCheckInService.Range(other, "alice", d, 1, 50));
        Assert.Equal(5, KafraCheckInService.Range(secret, "alice", 1, 5, 5));
    }

    [Fact]
    public void TheValueMovesInTenThousandthsAndStaysBetweenZeroAndItsCap()
    {
        Assert.Equal(18_000_000, KafraCheckInPlan.Next(Base, -1000, 0));
        Assert.Equal(30_200_000, KafraCheckInPlan.Next(Base, 5100, 0));
        Assert.Equal(12_468, KafraCheckInPlan.Next(12_345, 100, 0)); // 12_468.45 rounded down
        Assert.Equal(0, KafraCheckInPlan.Next(5, -9900, 0));
        Assert.Equal(0, KafraCheckInPlan.Next(0, 5100, 0));
        Assert.Equal(20_100_000, KafraCheckInPlan.Next(Base, 100, 20_100_000));
        long ceiling = KafraCheckInOptions.Ceiling * Scale;
        Assert.Equal(ceiling, KafraCheckInPlan.Next(ceiling, 5100, 0));
        Assert.Equal(ceiling, KafraCheckInPlan.Next(ceiling - 1, 10_000, 0));
    }

    [Fact]
    public async Task TheResetSetsAValueBelowTheBaseBackForItsCostOrChangesNothing()
    {
        await StartAsync();
        string account = await PlayerAsync();
        Assert.Equal(KafraCheckInStatus.NotBelowBase, (await CheckIn.ResetAsync(account)).Status);
        SetValue(account, 1234_5678);

        // Nothing to pay with: the reset changes nothing.
        Assert.Equal(new KafraCheckInOutcome(KafraCheckInStatus.NotEnough, -1000, 0, 0, 0, 0), await CheckIn.ResetAsync(account));
        Assert.Equal(1234_5678, (await CheckIn.ViewAsync(account))!.ValueUnits);
        Assert.Empty(await LedgerAsync(account));

        var grant = await _host!.Service<KafraPointsService>().GrantAsync(account, 1500, "kafra/test/" + account, "tester", null);
        Assert.Equal(KafraChangeStatus.Applied, grant.Status);
        Assert.Equal(new KafraCheckInOutcome(KafraCheckInStatus.Done, -1000, 1234_5678, Base, 0, 500), await CheckIn.ResetAsync(account));
        Assert.Equal(KafraCheckInStatus.NotBelowBase, (await CheckIn.ResetAsync(account)).Status);
        // The reset leaves the day's check-in open, which pays the base again.
        var paid = await CheckIn.CheckInAsync(account, KafraCheckInService.Stable);
        Assert.Equal((KafraCheckInStatus.Done, 2000L, 2500L), (paid.Status, paid.Points, paid.Balance));

        var reset = Assert.Single(await LedgerAsync(account), e => e.Kind == KafraCheckInPlan.ResetKind);
        Assert.Equal((-1000L, 500L), (reset.Delta, reset.Balance));
        var log = (await CheckIn.ViewAsync(account))!.Log;
        Assert.Equal(["stable", "reset"], log.Select(e => e.Kind));
        Assert.Equal((-1000L, 1234_5678L, Base), (log[1].Points, log[1].ValueBefore, log[1].ValueAfter));

        // A second reset is charged under its own key.
        SetValue(account, 10_000);
        Assert.Equal(KafraCheckInStatus.Done, (await CheckIn.ResetAsync(account)).Status);
        Assert.Equal(2, (await LedgerAsync(account)).Count(e => e.Kind == KafraCheckInPlan.ResetKind));
    }

    [Fact]
    public async Task OnlyAnAccountThatPlaysChecksInAndOnlyWhileTheCheckInIsOpen()
    {
        await StartAsync(from: "2026-12-02");
        string player = await PlayerAsync(), idle = await PlayerAsync(character: false);
        string bot = "bot-" + Guid.NewGuid().ToString("N")[..10];
        Assert.True(await _host!.Service<AccountStore>().EnsureBotAccountAsync(bot));
        await CharacterAsync(bot);

        Assert.Equal(KafraCheckInStatus.Closed, (await CheckIn.CheckInAsync(player, KafraCheckInService.Stable)).Status);
        Assert.Equal(KafraCheckInStatus.Closed, (await CheckIn.ResetAsync(player)).Status);
        Assert.False((await CheckIn.ViewAsync(player))!.Open);
        _clock.AdvanceDays(1);

        Assert.Equal(KafraCheckInStatus.NotEligible, (await CheckIn.CheckInAsync(idle, KafraCheckInService.Stable)).Status);
        Assert.Equal(KafraCheckInStatus.NotEligible, (await CheckIn.CheckInAsync(bot, KafraCheckInService.Float)).Status);
        Assert.Equal(KafraCheckInStatus.UnknownAccount, (await CheckIn.CheckInAsync("nobody-here", KafraCheckInService.Stable)).Status);
        Assert.Null(await CheckIn.ViewAsync("nobody-here"));
        Assert.False((await CheckIn.ViewAsync(idle))!.Eligible);
        Assert.Equal(KafraCheckInStatus.Done, (await CheckIn.CheckInAsync(player, KafraCheckInService.Stable)).Status);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => CheckIn.CheckInAsync(player, "double"));
    }

    [Fact]
    public async Task TheCheckInIsClosedWhileItIsNotEnabled()
    {
        await StartAsync(enabled: false);
        string account = await PlayerAsync();
        Assert.Equal(KafraCheckInStatus.Closed, (await CheckIn.CheckInAsync(account, KafraCheckInService.Stable)).Status);
        Assert.Empty(await LedgerAsync(account));
    }

    [Fact]
    public void TheCheckInOptionsRefuseValuesOutsideTheirRange()
    {
        new KafraCheckInOptions().Validate();
        new KafraCheckInOptions { MaxValue = 2000, From = "2027-01-01", FloatMinPercent = 0, FloatMaxPercent = 99 }.Validate();
        KafraCheckInOptions[] refused =
        [
            new() { BaseValue = 0 }, new() { BaseValue = KafraCheckInOptions.Ceiling + 1 }, new() { StableBasisPoints = 10_001 },
            new() { FloatMinPercent = 10, FloatMaxPercent = 9 }, new() { FloatMaxPercent = 100 }, new() { FloatMinPercent = -1 },
            new() { ResetCost = -1 }, new() { MaxValue = 1999 }, new() { MaxValue = -1 }, new() { From = "2027-13-01" },
        ];
        foreach (var bad in refused) Assert.Throws<ArgumentOutOfRangeException>(bad.Validate);
    }

    [Fact]
    public async Task APlayerChecksInOnThePanelAndARefusalIsItsMessage()
    {
        await StartAsync();
        string account = await PlayerAsync();
        using var browser = new PanelTests.PanelBrowser(_panel);
        Assert.Equal(HttpStatusCode.OK, (await browser.LoginAsync(account, Password)).StatusCode);

        var state = await browser.GetJsonAsync("/api/account/checkin");
        Assert.Equal((true, true, 2000L, false, 2020L, false, 1000L), (state.GetProperty("open").GetBoolean(), state.GetProperty("eligible").GetBoolean(),
            state.GetProperty("value").GetInt64(), state.GetProperty("checkedIn").GetBoolean(), state.GetProperty("stableNext").GetInt64(),
            state.GetProperty("canReset").GetBoolean(), state.GetProperty("resetCost").GetInt64()));
        int low = state.GetProperty("floatLow").GetInt32();
        Assert.Equal(1 - low, state.GetProperty("floatHigh").GetInt32());
        Assert.Equal(KafraCheckInPlan.Next(Base, low * 100, 0) / Scale, state.GetProperty("floatNextLow").GetInt64());

        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync("/api/account/checkin", new { mode = "double" })).StatusCode);
        var done = await browser.PostAsync("/api/account/checkin", new { mode = "stable" });
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        var result = JsonDocument.Parse(await done.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal((2000L, 100), (result.GetProperty("points").GetInt64(), result.GetProperty("change").GetInt32()));
        var after = result.GetProperty("state");
        Assert.Equal((2020L, true, 2000L), (after.GetProperty("value").GetInt64(), after.GetProperty("checkedIn").GetBoolean(),
            after.GetProperty("balance").GetInt64()));
        var day = Assert.Single(after.GetProperty("history").EnumerateArray());
        Assert.Equal(("2026-12-01", "stable", 2000L, 2020L), (day.GetProperty("day").GetString(), day.GetProperty("kind").GetString(),
            day.GetProperty("points").GetInt64(), day.GetProperty("valueAfter").GetInt64()));

        var again = await browser.PostAsync("/api/account/checkin", new { mode = "float" });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Contains("You have checked in today.", await again.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var reset = await browser.PostAsync("/api/account/checkin/reset", new { });
        Assert.Equal(HttpStatusCode.BadRequest, reset.StatusCode);
        Assert.Contains("The value is not below 2,000", await reset.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var stranger = new PanelTests.PanelBrowser(_panel);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.Http.GetAsync("/api/account/checkin")).StatusCode);
    }
}

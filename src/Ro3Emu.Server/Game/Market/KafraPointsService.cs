using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;

namespace Ro3Emu.Server.Game;

/// <summary>How a Kafra Points change ended: applied now, applied before under the same key, refused, or no account.</summary>
public enum KafraChangeStatus { Applied, Duplicate, NotEnough, UnknownAccount }

/// <summary>A change's outcome and the balance after it (the balance held, when refused).</summary>
public readonly record struct KafraChangeResult(KafraChangeStatus Status, long Balance);

/// <summary>A daily draw credited now: the points drawn and the balance after them.</summary>
public readonly record struct KafraDrawResult(long Points, long Balance);

/// <summary>
/// Kafra Points (docs/systems/kafra-points.md), the account's own shop currency: a fork addition and owner decision
/// (2026-12-19), not original behavior. Ro3Emu:KafraPoints:Enabled makes the cash shop (ActivityPassService.PurchaseAsync)
/// charge an order its row's _iPrice times PointsPerDollar, rounded up, in the order's own transaction. Every account is
/// credited DailyStipend points a game day (05:00, GameCalendar), counted from the later of its creation day and
/// StipendFrom and credited whenever its wallet is written (KafraPointsChangePlan); a read shows the balance with the
/// days owed. From DrawFrom no day is owed: the account draws once a game day instead (<see cref="DrawAsync"/>, at the
/// first login, KafraDailyDraw). Operators (the panel) and the AI operator grant more, without a cap, each grant once
/// under its key.
/// </summary>
public sealed class KafraPointsService(AccountStore accounts, TimeProvider clock, IOptions<ServerOptions> options)
{
    /// <summary>The ledger kinds besides <see cref="KafraPointsChangePlan.Stipend"/>.</summary>
    public const string Grant = "grant", Purchase = "purchase", Draw = "draw", Starting = "starting";

    /// <summary>The largest single grant or take-back, and the longest note: bounds that keep a balance far from overflow
    /// and a ledger row small (fork policy), not a limit on giving.</summary>
    public const long MaxChange = 100_000_000;
    public const int MaxNoteLength = 200;

    private readonly KafraPointsOptions _options = options.Value.KafraPoints;
    private readonly bool _english = options.Value.TextLanguage == ServerOptions.English;

    public bool Enabled => _options.Enabled;

    /// <summary>The points a day credits: none while Kafra Points are off, so a wallet earns nothing for those days.</summary>
    public long DailyStipend => _options.Enabled ? Math.Max(0, _options.DailyStipend) : 0;

    /// <summary>The points a new account starts with (KafraStartingPoints): none while Kafra Points are off.</summary>
    public long StartingPoints => _options.Enabled ? Math.Max(0, _options.StartingPoints) : 0;

    /// <summary>The ledger key of an account's starting points is this followed by the account: one per account.</summary>
    internal const string StartingKeyPrefix = "kafra/starting/";

    /// <summary>Today's game day number (DateOnly.DayNumber of GameCalendar.CurrentDay).</summary>
    public long Today => GameCalendar.CurrentDay(clock).DayNumber;

    /// <summary>The last game day the daily points are owed up to: today, or StipendUntil (else the day before DrawFrom)
    /// once it has passed.</summary>
    private long StipendUntil => Math.Min(Today, _options.StipendUntilDay > 0 ? _options.StipendUntilDay
        : _options.DrawFromDay > 0 ? _options.DrawFromDay - 1 : long.MaxValue);

    /// <summary>Whether today is a draw day: Kafra Points on and DrawFrom reached.</summary>
    public bool DrawOpen => _options.Enabled && _options.DrawFromDay > 0 && Today >= _options.DrawFromDay;

    /// <summary>The points a draw gives on average, rounded down; 0 while there is no draw today.</summary>
    public long DrawAverage
    {
        get
        {
            if (!DrawOpen) return 0;
            var tiers = _options.Tiers;
            return (long)(tiers.Sum(t => (decimal)t.Points * t.Weight) / tiers.Sum(t => (long)t.Weight));
        }
    }

    /// <summary>The points an order listed at <paramref name="dollars"/> costs, rounded up; 0 for a row without a price.</summary>
    public long Price(double dollars) => double.IsFinite(dollars) && dollars > 0
        ? (long)Math.Ceiling((decimal)dollars * Math.Max(0, _options.PointsPerDollar)) : 0;

    /// <summary>The first game day <paramref name="wallet"/>'s account is owed daily points for.</summary>
    public long StartDay(KafraWalletState wallet)
    {
        ArgumentNullException.ThrowIfNull(wallet);
        long created = DateTimeOffset.TryParse(wallet.AccountCreatedUtc, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)
            ? GameCalendar.GameDayOf(at, clock.LocalTimeZone).DayNumber : Today;
        return Math.Max(created, _options.StipendFromDay);
    }

    /// <summary>What <paramref name="wallet"/> can spend today: its balance and the daily points not yet credited.</summary>
    public long Available(KafraWalletState wallet)
    {
        ArgumentNullException.ThrowIfNull(wallet);
        return wallet.Balance + wallet.Owed(StipendUntil, StartDay(wallet), DailyStipend);
    }

    /// <summary>What a wallet change of <paramref name="wallet"/>'s account credits first (KafraPointsChangePlan): the last
    /// day owed, the first day owed and the points a day.</summary>
    internal (long Until, long Start, long Stipend) Accrual(KafraWalletState wallet) => (StipendUntil, StartDay(wallet), DailyStipend);

    /// <summary>Now in Unix seconds, as the ledger stores it.</summary>
    internal long NowUtc => clock.GetUtcNow().ToUnixTimeSeconds();

    /// <summary>The stored wallet of <paramref name="account"/>, read fresh.</summary>
    public Task<KafraWalletState> WalletAsync(string account) => accounts.ReadKafraWalletAsync(account);

    /// <summary>The spendable balance of <paramref name="account"/>; null when there is no such account.</summary>
    public async Task<long?> BalanceAsync(string account)
    {
        var wallet = await accounts.ReadKafraWalletAsync(account);
        return wallet.AccountCreatedUtc == null ? null : Available(wallet);
    }

    /// <summary>The change plan of <paramref name="delta"/> points for <paramref name="account"/>, whose wallet was read as
    /// <paramref name="wallet"/> (for its start day).</summary>
    internal KafraPointsChangePlan Change(string account, KafraWalletState wallet, long delta, string kind, string sourceKey,
        long roleId, string? note, string? actor, bool audit = false) =>
        new(account, StipendUntil, StartDay(wallet), DailyStipend, delta, kind, sourceKey, roleId, note, actor, NowUtc, audit);

    /// <summary>
    /// Grants <paramref name="amount"/> points (a negative amount takes them back, refused below zero) once under
    /// <paramref name="sourceKey"/>, crediting the days owed first; <paramref name="audit"/> writes the admin_audit row
    /// in the same transaction.
    /// </summary>
    public async Task<KafraChangeResult> GrantAsync(string account, long amount, string sourceKey, string actor, string? note,
        long roleId = 0, bool audit = false)
    {
        var wallet = await accounts.ReadKafraWalletAsync(account);
        if (wallet.AccountCreatedUtc == null) return new(KafraChangeStatus.UnknownAccount, 0);
        try
        {
            long[] result = await accounts.ChangeKafraPointsAsync(Change(account, wallet, amount, Grant, sourceKey, roleId, note, actor,
                audit));
            return new(result[1] == 1 ? KafraChangeStatus.Applied : KafraChangeStatus.Duplicate, result[0]);
        }
        catch (Exception e) when (Shortage(e) is { } shortage) { return new(KafraChangeStatus.NotEnough, shortage.Held); }
    }

    /// <summary>
    /// Credits the starting points of <paramref name="account"/> once under its key (<see cref="StartingKeyPrefix"/>). Null when there
    /// are none (Kafra Points off, StartingPoints 0), the account has them already (read first, so a login writes nothing), or there
    /// is no such account.
    /// </summary>
    public async Task<KafraChangeResult?> GiveStartingPointsAsync(string account)
    {
        if (StartingPoints <= 0 || await accounts.HasKafraKeyAsync(StartingKeyPrefix + account)) return null;
        var wallet = await accounts.ReadKafraWalletAsync(account);
        if (wallet.AccountCreatedUtc == null) return null;
        long[] result = await accounts.ChangeKafraPointsAsync(
            Change(account, wallet, StartingPoints, Starting, StartingKeyPrefix + account, 0, null, null));
        return new(result[1] == 1 ? KafraChangeStatus.Applied : KafraChangeStatus.Duplicate, result[0]);
    }

    /// <summary>
    /// Today's draw of <paramref name="account"/> (from <paramref name="roleId"/>'s login): one tier of the table, credited
    /// once under the account's key for the day. Null when there is no draw today, the account drew today already, or
    /// there is no such account.
    /// </summary>
    public async Task<KafraDrawResult?> DrawAsync(string account, long roleId)
    {
        if (!DrawOpen) return null;
        var wallet = await accounts.ReadKafraWalletAsync(account);
        if (wallet.AccountCreatedUtc == null) return null;
        var tiers = _options.Tiers;
        long points = Pick(tiers, RandomNumberGenerator.GetInt32((int)tiers.Sum(t => (long)t.Weight)));
        string key = string.Create(CultureInfo.InvariantCulture, $"kafra/draw/{account}/{Today}");
        long[] result = await accounts.ChangeKafraPointsAsync(Change(account, wallet, points, Draw, key, roleId, null, null));
        return result[1] == 1 ? new KafraDrawResult(points, result[0]) : null;
    }

    /// <summary>The points of the tier <paramref name="roll"/> (0 to the weights' sum, exclusive) falls in, in order.</summary>
    internal static long Pick(IReadOnlyList<KafraDrawTier> tiers, int roll)
    {
        foreach (var tier in tiers)
        {
            if (roll < tier.Weight) return tier.Points;
            roll -= tier.Weight;
        }
        throw new ArgumentOutOfRangeException(nameof(roll), roll, "The roll is past the weights' sum.");
    }

    /// <summary>The marquee that tells a role its account's draw, in the server's text language (inferred wording).</summary>
    public string DrawText(KafraDrawResult drawn) => _english
        ? string.Create(CultureInfo.InvariantCulture, $"Daily Kafra draw: you drew {drawn.Points:N0} Kafra Points. You now hold {drawn.Balance:N0}.")
        : string.Create(CultureInfo.InvariantCulture, $"卡普拉每日抽奖：今天抽到 {drawn.Points:N0} 卡普拉点数，当前共 {drawn.Balance:N0} 点。");

    /// <summary>The refusal inside <paramref name="e"/> (a writer or commit may wrap it); null for any other failure.</summary>
    public static KafraPointsShortException? Shortage(Exception? e)
    {
        for (; e != null; e = e.InnerException)
        {
            if (e is KafraPointsShortException shortage) return shortage;
            if (e is AggregateException { InnerExceptions.Count: 1 } aggregate) return Shortage(aggregate.InnerExceptions[0]);
        }
        return null;
    }

    /// <summary>The refusal text for a cost the balance cannot pay, in the server's text language (inferred wording: the
    /// client has no such text).</summary>
    public string ShortText(long cost, long held) => _english
        ? string.Create(CultureInfo.InvariantCulture, $"Not enough Kafra Points: {cost} needed, {held} held.")
        : string.Create(CultureInfo.InvariantCulture, $"卡普拉点数不足：需要 {cost}，当前 {held}。");
}

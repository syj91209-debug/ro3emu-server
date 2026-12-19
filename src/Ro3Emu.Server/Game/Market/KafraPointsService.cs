using System.Globalization;
using Microsoft.Extensions.Options;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;

namespace Ro3Emu.Server.Game;

/// <summary>How a Kafra Points change ended: applied now, applied before under the same key, refused, or no account.</summary>
public enum KafraChangeStatus { Applied, Duplicate, NotEnough, UnknownAccount }

/// <summary>A change's outcome and the balance after it (the balance held, when refused).</summary>
public readonly record struct KafraChangeResult(KafraChangeStatus Status, long Balance);

/// <summary>
/// Kafra Points (docs/systems/kafra-points.md), the account's own shop currency: a fork addition and owner decision
/// (2026-12-19), not original behavior. Ro3Emu:KafraPoints:Enabled makes the cash shop (ActivityPassService.PurchaseAsync)
/// charge an order its row's _iPrice times PointsPerDollar, rounded up, in the order's own transaction. Every account is
/// credited DailyStipend points a game day (05:00, GameCalendar), counted from the later of its creation day and
/// StipendFrom and credited whenever its wallet is written (KafraPointsChangePlan); a read shows the balance with the
/// days owed. Operators (the panel) and the AI operator grant more, without a cap, each grant once under its key.
/// </summary>
public sealed class KafraPointsService(AccountStore accounts, TimeProvider clock, IOptions<ServerOptions> options)
{
    /// <summary>The ledger kinds besides <see cref="KafraPointsChangePlan.Stipend"/>.</summary>
    public const string Grant = "grant", Purchase = "purchase";

    /// <summary>The largest single grant or take-back, and the longest note: bounds that keep a balance far from overflow
    /// and a ledger row small (fork policy), not a limit on giving.</summary>
    public const long MaxChange = 100_000_000;
    public const int MaxNoteLength = 200;

    private readonly KafraPointsOptions _options = options.Value.KafraPoints;
    private readonly bool _english = options.Value.TextLanguage == ServerOptions.English;

    public bool Enabled => _options.Enabled;

    /// <summary>The points a day credits: none while Kafra Points are off, so a wallet earns nothing for those days.</summary>
    public long DailyStipend => _options.Enabled ? Math.Max(0, _options.DailyStipend) : 0;

    /// <summary>Today's game day number (DateOnly.DayNumber of GameCalendar.CurrentDay).</summary>
    public long Today => GameCalendar.CurrentDay(clock).DayNumber;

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
        return wallet.Balance + wallet.Owed(Today, StartDay(wallet), DailyStipend);
    }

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
        new(account, Today, StartDay(wallet), DailyStipend, delta, kind, sourceKey, roleId, note, actor,
            clock.GetUtcNow().ToUnixTimeSeconds(), audit);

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

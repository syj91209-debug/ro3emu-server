using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;

namespace Ro3Emu.Server.Game;

/// <summary>An account's check-in as the website shows it: the value (ten-thousandths of a point), whether today's
/// check-in is done, today's floating range X (-X% to +(X+1)%), the balance and the log of the last days.</summary>
public sealed record KafraCheckInView(bool Open, bool Eligible, long ValueUnits, bool CheckedIn, int RangeX, long Balance,
    IReadOnlyList<KafraCheckInEntry> Log);

/// <summary>
/// The website's daily check-in (docs/systems/kafra-points.md, KafraCheckInOptions): a fork addition and owner decision
/// (2026-12-21), not original behavior. Once a game day (05:00, GameCalendar) an account with a character, not a bot,
/// is paid its check-in value rounded down in Kafra Points, besides the daily draw. Then the value moves as the player
/// chose: steady (+1%), or floating, by an amount drawn at the check-in with a secure generator, uniform in hundredths of
/// a percent over the account's range for the day, -X% to +(X+1)%. X is derived from the realm's secret, the account and
/// the day: the same all day, different for each account, unknown before the day. A value below the base is set back to
/// it for the reset's cost. The value has no limit unless KafraCheckInOptions.MaxValue sets one.
/// </summary>
public sealed class KafraCheckInService(AccountStore accounts, RoleStore roles, KafraPointsService points, IOptions<ServerOptions> options)
{
    /// <summary>The two check-ins: the kafra_checkin_log kinds, the ledger notes and the panel's modes.</summary>
    public const string Stable = "stable", Float = "float";

    /// <summary>The days of log the website shows, and the most rows it reads.</summary>
    public const int HistoryDays = 30, HistoryRows = 100;

    private readonly KafraCheckInOptions _options = options.Value.KafraPoints.CheckIn;
    private byte[]? _secret;

    /// <summary>Whether accounts check in today: Kafra Points and the check-in on, and its first day reached.</summary>
    public bool Open => points.Enabled && _options.Enabled && points.Today >= _options.FromDay;

    /// <summary>The base value in ten-thousandths of a point.</summary>
    public long BaseUnits => _options.BaseValue * KafraCheckInPlan.Scale;

    public long BaseValue => _options.BaseValue;
    public long ResetCost => _options.ResetCost;
    public int StableBasisPoints => _options.StableBasisPoints;

    /// <summary>The highest value in ten-thousandths of a point; 0: none.</summary>
    public long CapUnits => _options.MaxValue * KafraCheckInPlan.Scale;

    /// <summary>The X of <paramref name="account"/>'s floating range on game day <paramref name="day"/>.</summary>
    public async Task<int> RangeAsync(string account, long day)
    {
        _secret ??= await accounts.ReadKafraCheckInKeyAsync();
        return Range(_secret, account, day, _options.FloatMinPercent, _options.FloatMaxPercent);
    }

    /// <summary>A number from <paramref name="min"/> to <paramref name="max"/> taken from HMAC-SHA256 of the account and day
    /// under <paramref name="secret"/>.</summary>
    internal static int Range(byte[] secret, string account, long day, int min, int max)
    {
        byte[] mac = HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{account}/{day}")));
        return min + (int)(BinaryPrimitives.ReadUInt32LittleEndian(mac) % (uint)(max - min + 1));
    }

    /// <summary>Whether <paramref name="account"/> may check in: not a bot, and one of its characters was made in the game.</summary>
    public async Task<bool> EligibleAsync(string account) =>
        !AccountStore.IsBotAccount(account) && (await roles.ForAccountAsync(account)).Count > 0;

    /// <summary>The check-in of <paramref name="account"/> as the website shows it; null when there is no such account.</summary>
    public async Task<KafraCheckInView?> ViewAsync(string account)
    {
        var wallet = await points.WalletAsync(account);
        if (wallet.AccountCreatedUtc == null) return null;
        long today = points.Today;
        var history = await accounts.ReadKafraCheckInAsync(account, today - HistoryDays + 1, HistoryRows);
        return new(Open, await EligibleAsync(account), history.Row?.Value ?? BaseUnits, history.Row?.LastDay >= today,
            await RangeAsync(account, today), points.Available(wallet), history.Log);
    }

    /// <summary>Today's check-in of <paramref name="account"/> in <paramref name="mode"/> (<see cref="Stable"/> or
    /// <see cref="Float"/>): the points paid and the value before and after it, or why it was refused.</summary>
    public async Task<KafraCheckInOutcome> CheckInAsync(string account, string mode)
    {
        if (mode is not (Stable or Float)) throw new ArgumentOutOfRangeException(nameof(mode), mode, "Not a check-in mode.");
        var wallet = await points.WalletAsync(account);
        if (await RefusalAsync(account, wallet) is { } refused) return Refused(refused);
        var (until, start, stipend) = points.Accrual(wallet);
        long today = points.Today;
        int x = mode == Float ? await RangeAsync(account, today) : 0;
        int change = mode == Float ? RandomNumberGenerator.GetInt32(-x * 100, (x + 1) * 100 + 1) : _options.StableBasisPoints;
        return await accounts.CheckInKafraAsync(new KafraCheckInPlan(account, today, mode, change, x, BaseUnits, CapUnits, until, start,
            stipend, points.NowUtc));
    }

    /// <summary>Sets the check-in value of <paramref name="account"/> back to the base for <see cref="ResetCost"/> points,
    /// when it is below the base.</summary>
    public async Task<KafraCheckInOutcome> ResetAsync(string account)
    {
        var wallet = await points.WalletAsync(account);
        if (await RefusalAsync(account, wallet) is { } refused) return Refused(refused);
        var (until, start, stipend) = points.Accrual(wallet);
        try
        {
            return await accounts.ResetKafraCheckInAsync(new KafraCheckInResetPlan(account, points.Today, BaseUnits, ResetCost, until, start,
                stipend, points.NowUtc));
        }
        catch (Exception e) when (KafraPointsService.Shortage(e) is { } shortage)
        {
            return new(KafraCheckInStatus.NotEnough, -ResetCost, 0, 0, 0, shortage.Held);
        }
    }

    private static KafraCheckInOutcome Refused(KafraCheckInStatus status) => new(status, 0, 0, 0, 0, -1);

    /// <summary>Why <paramref name="account"/>, whose wallet was read as <paramref name="wallet"/>, cannot check in or reset
    /// now; null when it can.</summary>
    private async Task<KafraCheckInStatus?> RefusalAsync(string account, KafraWalletState wallet) =>
        !Open ? KafraCheckInStatus.Closed
        : wallet.AccountCreatedUtc == null ? KafraCheckInStatus.UnknownAccount
        : !await EligibleAsync(account) ? KafraCheckInStatus.NotEligible : null;
}

using Ro3Emu.Server.Accounts.Persistence;

namespace Ro3Emu.Server.Accounts;

public sealed partial class AccountStore
{
    /// <summary>The Kafra Points wallet of <paramref name="account"/> (docs/systems/kafra-points.md), read fresh: the
    /// panel and the AI operator change it besides the shop.</summary>
    public Task<KafraWalletState> ReadKafraWalletAsync(string account) => ReadAsync<KafraWalletState>(new KafraWalletRead(account));

    /// <summary>The latest <paramref name="limit"/> Kafra Points ledger rows of <paramref name="account"/>, newest first.</summary>
    public Task<List<KafraLedgerEntry>> ReadKafraLedgerAsync(string account, int limit) =>
        ReadAsync<List<KafraLedgerEntry>>(new KafraLedgerRead(account, limit));

    /// <summary>Whether a Kafra Points change was recorded under <paramref name="key"/>.</summary>
    public Task<bool> HasKafraKeyAsync(string key) => ReadAsync<bool>(new KafraKeySeenRead(key));

    /// <summary>The ledger keys of <paramref name="account"/>'s own changes that start with <paramref name="prefix"/>.</summary>
    public Task<List<string>> ReadKafraKeysAsync(string account, string prefix) =>
        ReadAsync<List<string>>(new KafraKeysRead(account, prefix));

    /// <summary>The accounts whose ledger has no row under <paramref name="prefix"/> followed by their name.</summary>
    public Task<List<string>> ReadKafraKeyMissingAsync(string prefix) => ReadAsync<List<string>>(new KafraKeyMissingRead(prefix));

    /// <summary>Commits one wallet change on its own (a grant): [balance after, 1 when applied now]. A change the balance
    /// cannot pay throws <see cref="KafraPointsShortException"/>.</summary>
    internal Task<long[]> ChangeKafraPointsAsync(KafraPointsChangePlan plan) => WriteAsync<long[]>(plan);

    /// <summary>The daily check-in row of <paramref name="account"/> and its log from game day <paramref name="sinceDay"/>
    /// (KafraCheckInService), read fresh.</summary>
    public Task<KafraCheckInHistory> ReadKafraCheckInAsync(string account, long sinceDay, int limit) =>
        ReadAsync<KafraCheckInHistory>(new KafraCheckInRead(account, sinceDay, limit));

    /// <summary>The realm's check-in secret, made with its table.</summary>
    public Task<byte[]> ReadKafraCheckInKeyAsync() => ReadAsync<byte[]>(new KafraCheckInKeyRead());

    /// <summary>Commits a check-in or a reset with its wallet change. A reset the balance cannot pay throws
    /// <see cref="KafraPointsShortException"/>.</summary>
    internal Task<KafraCheckInOutcome> CheckInKafraAsync(KafraCheckInPlan plan) => WriteAsync<KafraCheckInOutcome>(plan);
    internal Task<KafraCheckInOutcome> ResetKafraCheckInAsync(KafraCheckInResetPlan plan) => WriteAsync<KafraCheckInOutcome>(plan);

    /// <summary>The Kafra journey of <paramref name="account"/> (KafraJourneyService) with its latest <paramref name="limit"/>
    /// stations, read fresh.</summary>
    public Task<KafraJourneyRecord> ReadKafraJourneyAsync(string account, int limit) =>
        ReadAsync<KafraJourneyRecord>(new KafraJourneyRead(account, limit));

    /// <summary>The purchases of ledger kind <paramref name="kind"/> no top-up is recorded for, oldest first.</summary>
    public Task<List<KafraUncountedPurchase>> ReadKafraUncountedPurchasesAsync(string kind) =>
        ReadAsync<List<KafraUncountedPurchase>>(new KafraUncountedPurchasesRead(kind));

    /// <summary>Records one earlier top-up: 1 when it was new.</summary>
    internal Task<int> RecordKafraTopUpAsync(KafraTopUpPlan plan) => WriteAsync<int>(plan);
}

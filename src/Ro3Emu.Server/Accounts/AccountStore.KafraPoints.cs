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

    /// <summary>The accounts whose ledger has no row under <paramref name="prefix"/> followed by their name.</summary>
    public Task<List<string>> ReadKafraKeyMissingAsync(string prefix) => ReadAsync<List<string>>(new KafraKeyMissingRead(prefix));

    /// <summary>Commits one wallet change on its own (a grant): [balance after, 1 when applied now]. A change the balance
    /// cannot pay throws <see cref="KafraPointsShortException"/>.</summary>
    internal Task<long[]> ChangeKafraPointsAsync(KafraPointsChangePlan plan) => WriteAsync<long[]>(plan);
}

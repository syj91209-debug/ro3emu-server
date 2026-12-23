using System.Globalization;
using Ro3Emu.Panel;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Server.Http;

/// <summary>
/// Kafra Points (KafraPointsService, docs/systems/kafra-points.md): an account's wallet and ledger, and staff grants,
/// each written with its admin_audit row in the transaction that changes the wallet.
/// </summary>
public sealed partial class PanelAdminTools
{
    public async Task<PanelKafraPoints?> KafraPointsAsync(string account, int limit)
    {
        var wallet = await kafra.Points.WalletAsync(account);
        if (wallet.AccountCreatedUtc == null) return null;
        var ledger = await accounts.ReadKafraLedgerAsync(account, Math.Clamp(limit, 1, 200));
        return new(kafra.Points.Enabled, kafra.Points.Available(wallet), kafra.Points.DailyStipend, [.. ledger.Select(Entry)],
            kafra.Points.DrawAverage);
    }

    public async Task<PanelKafraPoints> GrantKafraPointsAsync(string admin, string account, long amount, string note)
    {
        var result = await kafra.Points.GrantAsync(account, amount, $"kafra/panel/{Guid.NewGuid():N}", admin,
            note.Length == 0 ? null : note, audit: true);
        return result.Status switch
        {
            KafraChangeStatus.UnknownAccount => throw new PanelRefusalException("There is no such account."),
            KafraChangeStatus.NotEnough => throw new PanelRefusalException(string.Create(CultureInfo.InvariantCulture,
                $"The account holds {result.Balance} Kafra Points, fewer than the {-amount} to take back.")),
            _ => await KafraPointsAsync(account, 50) ?? throw new PanelRefusalException("There is no such account."),
        };
    }

    private static PanelKafraEntry Entry(KafraLedgerEntry e) =>
        new(e.Delta, e.Balance, e.Kind, e.Note, e.Actor, DateTimeOffset.FromUnixTimeSeconds(e.CreatedUtc));
}

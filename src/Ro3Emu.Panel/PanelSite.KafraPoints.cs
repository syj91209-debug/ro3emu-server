using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Ro3Emu.Panel;

/// <summary>
/// Kafra Points (docs/systems/kafra-points.md): a player sees their own wallet and its latest changes; Moderators see
/// any account's, GMs and Admins grant points or take them back. The server audits every grant.
/// </summary>
public sealed partial class PanelSite
{
    /// <summary>The panel's bounds on one grant (inferred), matching the server's KafraPointsService.MaxChange and MaxNoteLength.</summary>
    private const long PointsMax = 100_000_000;
    private const int PointsNoteMax = 200, PointsLedgerRows = 50;

    internal sealed record PointsForm(long Amount, string? Note);

    private IEnumerable<Route> KafraPointRoutes() =>
    [
        Get("/api/account/points", Access.Player, MyPointsAsync),
        Get("/api/admin/accounts/{}/points", Access.Moderator, AccountPointsAsync),
        Post("/api/admin/accounts/{}/points", Access.Gm, GrantPointsAsync),
    ];

    private async Task<Reply> MyPointsAsync(Call call) =>
        await _tools.KafraPointsAsync(call.Signed, PointsLedgerRows) is { } wallet
            ? Reply.Ok(wallet with { Ledger = [.. wallet.Ledger.Select(e => e with { Actor = null })] })
            : Reply.Error(StatusCodes.Status404NotFound, "Your account was not found.");

    private async Task<Reply> AccountPointsAsync(Call call) =>
        await _backend.AccountAsync(call.Args[0]) is { } account && await _tools.KafraPointsAsync(account.Name, PointsLedgerRows) is { } wallet
            ? Reply.Ok(wallet)
            : Reply.Error(StatusCodes.Status404NotFound, "There is no such account.");

    private async Task<Reply> GrantPointsAsync(Call call)
    {
        var form = await BodyAsync<PointsForm>(call);
        string note = form?.Note?.Trim() ?? "";
        if (form is not { Amount: not 0 and >= -PointsMax and <= PointsMax })
            return Bad($"Give an amount from -{PointsMax} to {PointsMax}, not 0.");
        if (note.Length > PointsNoteMax) return Bad($"Give a note of at most {PointsNoteMax} characters.");
        if (await _backend.AccountAsync(call.Args[0]) is not { } account)
            return Reply.Error(StatusCodes.Status404NotFound, "There is no such account.");
        string admin = call.Signed;
        var wallet = await _tools.GrantKafraPointsAsync(admin, account.Name, form.Amount, note);
        LogPointsGranted(_log, admin, account.Name, form.Amount, wallet.Balance);
        return Reply.Ok(wallet);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Panel: {Admin} granted {Account} {Amount} Kafra Points (balance {Balance})")]
    private static partial void LogPointsGranted(ILogger logger, string admin, string account, long amount, long balance);
}

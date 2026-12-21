using Microsoft.AspNetCore.Http;

namespace Ro3Emu.Panel;

/// <summary>
/// The daily check-in (docs/systems/kafra-points.md): a player checks their account in once a game day, steady or
/// floating, and may set a value below the base back to it for points; Moderators see any account's. The server checks
/// the day, the account and the balance.
/// </summary>
public sealed partial class PanelSite
{
    internal sealed record CheckInForm(string? Mode);

    private IEnumerable<Route> KafraCheckInRoutes() =>
    [
        Get("/api/account/checkin", Access.Player, MyCheckInAsync),
        Post("/api/account/checkin", Access.Player, CheckInAsync),
        Post("/api/account/checkin/reset", Access.Player, ResetCheckInAsync),
        Get("/api/admin/accounts/{}/checkin", Access.Moderator, AccountCheckInAsync),
    ];

    private async Task<Reply> MyCheckInAsync(Call call) =>
        await _tools.KafraCheckInAsync(call.Signed) is { } state
            ? Reply.Ok(state)
            : Reply.Error(StatusCodes.Status404NotFound, "Your account was not found.");

    private async Task<Reply> CheckInAsync(Call call)
    {
        if (await BodyAsync<CheckInForm>(call) is not { Mode: "stable" or "float" } form)
            return Bad("Choose the steady or the floating check-in.");
        return Reply.Ok(await _tools.CheckInKafraAsync(call.Signed, form.Mode));
    }

    private async Task<Reply> ResetCheckInAsync(Call call) => Reply.Ok(await _tools.ResetKafraCheckInAsync(call.Signed));

    private async Task<Reply> AccountCheckInAsync(Call call) =>
        await _backend.AccountAsync(call.Args[0]) is { } account && await _tools.KafraCheckInAsync(account.Name) is { } state
            ? Reply.Ok(state)
            : Reply.Error(StatusCodes.Status404NotFound, "There is no such account.");
}

using Microsoft.AspNetCore.Http;

namespace Ro3Emu.Panel;

/// <summary>
/// The looping top-up event 卡普拉环游之旅 (docs/systems/kafra-journey.md): a player claims the stations their account's
/// top-ups have reached, one after the other, each for the character they choose; Moderators see any account's trip. The
/// server checks the station and the character and makes every roll.
/// </summary>
public sealed partial class PanelSite
{
    internal sealed record JourneyClaimForm(long Character, long? Place);

    private IEnumerable<Route> KafraJourneyRoutes() =>
    [
        Get("/api/account/journey", Access.Player, MyJourneyAsync),
        Post("/api/account/journey", Access.Player, ClaimJourneyAsync),
        Get("/api/admin/accounts/{}/journey", Access.Moderator, AccountJourneyAsync),
    ];

    private async Task<Reply> MyJourneyAsync(Call call) =>
        await _tools.KafraJourneyAsync(call.Signed) is { } journey
            ? Reply.Ok(journey)
            : Reply.Error(StatusCodes.Status404NotFound, "Your account was not found.");

    private async Task<Reply> ClaimJourneyAsync(Call call)
    {
        if (await BodyAsync<JourneyClaimForm>(call) is not { Character: > 0, Place: long place and >= 0 } form)
            return Bad("Choose a character.");
        return Reply.Ok(await _tools.ClaimKafraJourneyAsync(call.Signed, form.Character, place));
    }

    private async Task<Reply> AccountJourneyAsync(Call call) =>
        await _backend.AccountAsync(call.Args[0]) is { } account && await _tools.KafraJourneyAsync(account.Name) is { } journey
            ? Reply.Ok(journey)
            : Reply.Error(StatusCodes.Status404NotFound, "There is no such account.");
}

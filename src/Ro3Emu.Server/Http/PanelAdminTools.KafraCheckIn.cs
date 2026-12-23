using System.Globalization;
using Ro3Emu.Panel;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Server.Http;

/// <summary>
/// The daily check-in on the web panel (KafraCheckInService, docs/systems/kafra-points.md): the value and what each
/// check-in would leave, rounded down as the page shows them, and the check-in and the reset, whose refusals become the
/// panel's 400 answers.
/// </summary>
public sealed partial class PanelAdminTools
{
    public async Task<PanelKafraCheckIn?> KafraCheckInAsync(string account) =>
        await kafra.CheckIn.ViewAsync(account) is { } view ? CheckInState(view) : null;

    public async Task<PanelKafraCheckInResult> CheckInKafraAsync(string account, string mode)
    {
        var outcome = await kafra.CheckIn.CheckInAsync(account, mode);
        if (outcome.Status != KafraCheckInStatus.Done) throw CheckInRefusal(outcome);
        return new(outcome.Points, outcome.ChangeBasisPoints, await CheckInStateAsync(account));
    }

    public async Task<PanelKafraCheckInResult> ResetKafraCheckInAsync(string account)
    {
        var outcome = await kafra.CheckIn.ResetAsync(account);
        if (outcome.Status != KafraCheckInStatus.Done) throw CheckInRefusal(outcome);
        return new(outcome.Points, 0, await CheckInStateAsync(account));
    }

    private async Task<PanelKafraCheckIn> CheckInStateAsync(string account) =>
        await KafraCheckInAsync(account) ?? throw new PanelRefusalException("Your account was not found.");

    private PanelKafraCheckIn CheckInState(KafraCheckInView view)
    {
        long value = view.ValueUnits;
        long After(int basisPoints) => KafraCheckInPlan.Next(value, basisPoints, kafra.CheckIn.CapUnits) / KafraCheckInPlan.Scale;
        int low = -view.RangeX, high = view.RangeX + 1;
        return new(view.Open, view.Eligible, value / KafraCheckInPlan.Scale, view.CheckedIn, kafra.CheckIn.StableBasisPoints,
            After(kafra.CheckIn.StableBasisPoints), low, high, After(low * 100), After(high * 100), kafra.CheckIn.BaseValue, kafra.CheckIn.ResetCost,
            value < kafra.CheckIn.BaseUnits, view.Balance, [.. view.Log.Select(CheckInDay)]);
    }

    private static PanelKafraCheckInDay CheckInDay(KafraCheckInEntry e)
    {
        bool floating = e.Kind == KafraCheckInService.Float;
        return new(DateOnly.FromDayNumber((int)e.Day), e.Kind, e.Points, e.ChangeBasisPoints, floating ? -e.RangeX : 0,
            floating ? e.RangeX + 1 : 0, e.ValueAfter / KafraCheckInPlan.Scale, DateTimeOffset.FromUnixTimeSeconds(e.CreatedUtc));
    }

    private PanelRefusalException CheckInRefusal(KafraCheckInOutcome outcome) => new(outcome.Status switch
    {
        KafraCheckInStatus.Closed => "The daily check-in is closed.",
        KafraCheckInStatus.UnknownAccount => "Your account was not found.",
        KafraCheckInStatus.NotEligible => "Create a character in the game first: the check-in is for accounts that play.",
        KafraCheckInStatus.AlreadyToday => "You have checked in today. The next check-in opens at 05:00.",
        KafraCheckInStatus.NotBelowBase => string.Create(CultureInfo.InvariantCulture,
            $"The value is not below {kafra.CheckIn.BaseValue:N0}: there is nothing to reset."),
        _ => string.Create(CultureInfo.InvariantCulture,
            $"Not enough Kafra Points: the reset costs {kafra.CheckIn.ResetCost:N0}, you hold {outcome.Balance:N0}."),
    });
}

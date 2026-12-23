using Ro3Emu.Panel;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Server.Http;

/// <summary>
/// The looping top-up event 卡普拉环游之旅 on the web panel (KafraJourneyService, docs/systems/kafra-journey.md): the account's
/// trip with its stations, their pools and what they gave, and the claim, whose refusals become the panel's
/// 400 answers.
/// </summary>
public sealed partial class PanelAdminTools
{
    public async Task<PanelKafraJourney?> KafraJourneyAsync(string account)
    {
        if ((await kafra.Points.WalletAsync(account)).AccountCreatedUtc == null) return null;
        if (!kafra.Journey.Open) return PanelKafraJourney.Closed;
        var options = kafra.Journey.Options;
        var characters = await roles.ForAccountAsync(account);
        var record = await kafra.Journey.RecordAsync(account);
        var progress = KafraJourneyRules.Progress(options, record.Crystals, record.State.Claimed);
        return new(true, record.Crystals, progress.Trip, progress.Crystals, record.State.Claimed, progress.Unclaimed, progress.Finished,
            record.State.Tickets, record.State.Claimed < record.State.BlessedUntil, KafraJourneyRules.TripsToPity(options, record.State),
            options.ExtraDraws, options.PityTrips, options.MaxTrips, Stations(options, record, progress),
            [.. characters.Select(r => new PanelKafraRecipient(r.Id, r.Name))], [.. record.Log.Select(s => JourneyStop(s, characters))]);
    }

    public async Task<PanelKafraJourneyClaim> ClaimKafraJourneyAsync(string account, long character, long place)
    {
        var result = await kafra.Journey.ClaimAsync(account, character, place);
        if (result.Stop is not { } stop) throw JourneyRefusal(result.Status);
        return new(JourneyStop(stop, await roles.ForAccountAsync(account)),
            await KafraJourneyAsync(account) ?? throw JourneyRefusal(KafraJourneyStatus.UnknownAccount));
    }

    private static PanelRefusalException JourneyRefusal(KafraJourneyStatus status) => new(status switch
    {
        KafraJourneyStatus.Closed => "The Kafra Journey is closed.",
        KafraJourneyStatus.UnknownAccount => "Your account was not found.",
        KafraJourneyStatus.NotYourCharacter => "Choose one of your own characters.",
        KafraJourneyStatus.AlreadyClaimed => "This station has been claimed already.",
        _ => "Your journey has not reached this station yet.",
    });

    /// <summary>The stations of the trip the account is on, those claimed with what they gave.</summary>
    private PanelKafraStation[] Stations(KafraJourneyOptions options, KafraJourneyRecord record, KafraJourneyProgress progress)
    {
        long first = (progress.Trip - 1) * options.Route.Count, claimed = record.State.Claimed;
        return [.. options.Route.Select((station, i) =>
        {
            long place = first + i;
            var stop = record.Log.FirstOrDefault(s => s.Place == place);
            string state = place < claimed ? "claimed" : place >= claimed + progress.Unclaimed ? "ahead" : place == claimed ? "ready" : "waiting";
            return new PanelKafraStation(station.Crystals, state, stop?.Blessed ?? place < record.State.BlessedUntil, stop?.Won ?? false,
                [.. station.Goods.Select(g => Good(g.Item, g.Count))], stop == null ? [] : JourneyGoods(stop.Extra), station.Tickets,
                [.. station.Pool.Select(d => Good(d.Item, d.Count))]);
        })];
    }

    private PanelKafraStop JourneyStop(KafraJourneyStop stop, IReadOnlyList<Role> characters) =>
        new(stop.Trip, stop.Station, characters.FirstOrDefault(r => r.Id == stop.RoleId)?.Name ?? "", stop.Blessed, stop.Won,
            JourneyGoods(stop.Goods), JourneyGoods(stop.Extra), stop.Tickets, DateTimeOffset.FromUnixTimeSeconds(stop.CreatedUtc));

    private PanelKafraGood[] JourneyGoods(string text) => [.. KafraJourneyService.Goods(text).Select(g => Good(g.Item, g.Count))];

    private PanelKafraGood Good(int item, long count)
    {
        int entry = ItemId.Credited(item);
        return new(entry, data.ItemName(entry), panel.ItemIconOf(entry), count);
    }
}

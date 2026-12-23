namespace Ro3Emu.Panel;

/// <summary>
/// The admin area's tools (docs/guide/panel.md): in-game mail, gift codes, the GM console, the news editor,
/// broadcasts and Kafra Points. Like <see cref="IPanelBackend"/>, every one goes through the running server, and every change staff
/// make is written to the audit log. A player's own wallet and shop are here too, with the Kafra Points they share.
/// </summary>
public interface IPanelAdminTools
{
    /// <summary>Items whose id or English name matches <paramref name="query"/>, best first (mail and gift code rewards).</summary>
    IReadOnlyList<PanelItemChoice> FindItems(string query, int limit);

    /// <summary>The recipients a mail to <paramref name="target"/> would reach, and a few of their names.</summary>
    Task<PanelMailRecipients> MailRecipientsAsync(PanelMailTarget target);

    /// <summary>Mails every recipient (online ones get it at once) and records the run.</summary>
    Task<PanelMailResult> SendMailAsync(string admin, PanelMailTarget target, PanelMail letter);

    Task<IReadOnlyList<PanelGiftCode>> GiftCodesAsync();

    /// <summary>Creates the codes, all or none; the codes already taken when it refused.</summary>
    Task<IReadOnlyList<string>> CreateGiftCodesAsync(string admin, IReadOnlyList<string> codes, PanelGiftCodeRules rules);

    /// <summary>False when there is no such code.</summary>
    Task<bool> SetGiftCodeDisabledAsync(string admin, string code, bool disabled);

    /// <summary>Runs a GM chat command for <paramref name="character"/> (online), or for the admin's own character when null.</summary>
    Task<PanelGmResult> RunGmAsync(string admin, string? character, string line);

    /// <summary>The admin's GM commands, newest first (from the audit log).</summary>
    Task<PanelAuditPage> GmHistoryAsync(string admin, int page, int pageSize);

    /// <summary>Every news row, scheduled ones included, pinned first.</summary>
    Task<IReadOnlyList<PanelNewsItem>> AllNewsAsync();

    /// <summary>Saves a news row (<see cref="PanelNewsDraft.Id"/> 0 creates one); its id, or 0 when the row to update is gone.</summary>
    Task<long> SaveNewsAsync(string admin, PanelNewsDraft draft);

    Task<bool> DeleteNewsAsync(string admin, long id);

    /// <summary>Shows <paramref name="text"/> on every online player's screen now, and again every
    /// <paramref name="everyMinutes"/> minutes <paramref name="repeats"/> more times. How many saw the first one.</summary>
    Task<int> BroadcastAsync(string admin, string text, int everyMinutes, int repeats);

    /// <summary>Broadcasts that still repeat.</summary>
    IReadOnlyList<PanelBroadcast> Broadcasts();

    Task<bool> CancelBroadcastAsync(string admin, long id);

    /// <summary>The account's Kafra Points (docs/systems/kafra-points.md): what it can spend now and its latest
    /// <paramref name="limit"/> changes, newest first; null when there is no such account. The player's own account page
    /// reads it too.</summary>
    Task<PanelKafraPoints?> KafraPointsAsync(string account, int limit);

    /// <summary>Grants the account <paramref name="amount"/> points (negative: takes them back), audited; refuses with
    /// <see cref="PanelRefusalException"/> an unknown account or a take-back the balance cannot pay.</summary>
    Task<PanelKafraPoints> GrantKafraPointsAsync(string admin, string account, long amount, string note);

    /// <summary>The player's Kafra shop (docs/systems/kafra-points.md): the packages on sale, what the account can spend
    /// and its characters that can receive them, last played first; null when there is no such account.</summary>
    Task<PanelKafraShop?> KafraShopAsync(string account);

    /// <summary>Buys package <paramref name="offer"/> with the account's points and mails it to its character
    /// <paramref name="character"/>, once under the page's <paramref name="order"/> id; refuses with
    /// <see cref="PanelRefusalException"/> a closed shop, an unknown package or order id, a character of another account and a
    /// balance too low. The ledger records it, not the audit log: the player buys for themself.</summary>
    Task<PanelKafraOrder> BuyKafraShopAsync(string account, long character, long offer, string order);

    /// <summary>The account's daily check-in (docs/systems/kafra-points.md): its value, today's floating range, what each
    /// check-in would leave and the last days' log; null when there is no such account.</summary>
    Task<PanelKafraCheckIn?> KafraCheckInAsync(string account);

    /// <summary>Checks the account in for today, <paramref name="mode"/> stable or float; refuses with
    /// <see cref="PanelRefusalException"/> a closed check-in, an account without a character and a second check-in today.
    /// The ledger records it: the player checks in for themself.</summary>
    Task<PanelKafraCheckInResult> CheckInKafraAsync(string account, string mode);

    /// <summary>Sets the account's check-in value back to the base for the reset's cost; refuses with
    /// <see cref="PanelRefusalException"/> a value not below the base and a balance too low.</summary>
    Task<PanelKafraCheckInResult> ResetKafraCheckInAsync(string account);

    /// <summary>The account's trip in the looping top-up event (docs/systems/kafra-journey.md);
    /// <see cref="PanelKafraJourney.Closed"/> while the event is off, null when there is no such account.</summary>
    Task<PanelKafraJourney?> KafraJourneyAsync(string account);

    /// <summary>Claims the station at <paramref name="place"/> (the page's <see cref="PanelKafraJourney.Place"/>) for the account's
    /// character <paramref name="character"/>; refuses with <see cref="PanelRefusalException"/> a closed event, a character of
    /// another account, and a station not reached or claimed already. The journey's own log records it.</summary>
    Task<PanelKafraJourneyClaim> ClaimKafraJourneyAsync(string account, long character, long place);
}

/// <summary>A request the server refused for a reason the admin can fix (an unknown item, a character not online);
/// the panel answers 400 with its message.</summary>
public sealed class PanelRefusalException(string message) : Exception(message);

public sealed record PanelItemChoice(long Id, string Name, string Icon = "");

/// <param name="Kind">character (one, by name), account (all of an account's characters) or everyone.</param>
/// <param name="MinLevel">Everyone: only characters at this base level or above.</param>
public sealed record PanelMailTarget(string Kind, string Name, bool OnlineOnly, int MinLevel);

public sealed record PanelMailRecipients(int Count, IReadOnlyList<string> Sample);

public sealed record PanelMailAttachment(int Item, int Count);

public sealed record PanelMail(string Title, string Text, string Sender, IReadOnlyList<PanelMailAttachment> Attachments);

/// <param name="Failed">Recipients the server could not deliver to (deleted meanwhile, or an error the log names).</param>
public sealed record PanelMailResult(int Delivered, int Failed);

public sealed record PanelGiftCodeRules(IReadOnlyList<PanelMailAttachment> Rewards, int MaxUses, int PerAccount,
    DateTimeOffset? Starts, DateTimeOffset? Expires, string Note);

public sealed record PanelGiftCode(string Code, IReadOnlyList<PanelMailAttachment> Rewards, string RewardText, long MaxUses,
    long PerAccount, DateTimeOffset? Starts, DateTimeOffset? Expires, bool Disabled, string? CreatedBy, DateTimeOffset Created,
    string? Note, long Uses, string State);

/// <param name="Ran">False when no online character could run it (<see cref="Replies"/> then says why).</param>
public sealed record PanelGmResult(bool Ran, string Character, IReadOnlyList<string> Replies);

public sealed record PanelNewsDraft(long Id, string Title, string Body, string Tag, DateTimeOffset Published, bool Pinned);

public sealed record PanelBroadcast(long Id, string Text, string Admin, int EveryMinutes, int Remaining, DateTimeOffset Next);

/// <param name="Enabled">Whether the shop charges points (Ro3Emu:KafraPoints:Enabled); the daily points come only then.</param>
/// <param name="Balance">What the account can spend now, the daily points not yet credited included.</param>
/// <param name="DrawAverage">The points the daily draw gives on average; 0 while there is no draw (the daily points then).</param>
public sealed record PanelKafraPoints(bool Enabled, long Balance, long DailyStipend, IReadOnlyList<PanelKafraEntry> Ledger,
    long DrawAverage = 0);

/// <param name="Kind">stipend (the daily points; <see cref="Note"/> the days), draw (the daily draw), grant (staff or the
/// AI operator) or purchase (a shop order; <see cref="Note"/> the goods).</param>
/// <param name="Actor">Who granted it; null for the daily points and purchases, and on the player's own page.</param>
public sealed record PanelKafraEntry(long Delta, long Balance, string Kind, string? Note, string? Actor, DateTimeOffset Time);

/// <param name="Open">Whether the shop sells: only while purchases cost Kafra Points.</param>
/// <param name="Balance">What the account can spend now.</param>
public sealed record PanelKafraShop(bool Open, long Balance, IReadOnlyList<PanelKafraOffer> Offers, IReadOnlyList<PanelKafraRecipient> Characters);

/// <param name="Id">The package's RechargeConfig row, or the realm's pack.</param>
/// <param name="Points">Its price in Kafra Points: a top-up package's as the game's top-up panel charges it.</param>
/// <param name="Name">A pack's name; empty for a top-up package.</param>
/// <param name="Worth">What a pack's goods are worth in points, shown struck through; 0: not shown.</param>
public sealed record PanelKafraOffer(long Id, long Points, IReadOnlyList<PanelKafraGood> Goods, string Name, long Worth);

public sealed record PanelKafraGood(long Item, string Name, string Icon, long Count);

public sealed record PanelKafraRecipient(long Id, string Name);

/// <param name="Spent">The package's price.</param>
/// <param name="Balance">What the account can spend after the order.</param>
/// <param name="Character">The name of the character the mail went to.</param>
public sealed record PanelKafraOrder(long Spent, long Balance, string Character);

/// <param name="Open">Whether accounts check in today (Ro3Emu:KafraPoints:CheckIn:Enabled, with Kafra Points on).</param>
/// <param name="Eligible">Whether this account may: one of its characters was made in the game.</param>
/// <param name="Value">The check-in value rounded down: what the next check-in pays.</param>
/// <param name="CheckedIn">Whether the account checked in today already.</param>
/// <param name="StableChange">What the steady check-in adds, in hundredths of a percent.</param>
/// <param name="StableNext">The value the steady check-in leaves, rounded down.</param>
/// <param name="FloatLow">Today's floating range in percent: from <see cref="FloatLow"/> (negative) to
/// <see cref="FloatHigh"/>.</param>
/// <param name="FloatNextLow">The lowest and highest value the floating check-in leaves, rounded down.</param>
/// <param name="CanReset">Whether the value is below <see cref="BaseValue"/>, so the reset is offered.</param>
/// <param name="Balance">What the account can spend now.</param>
/// <param name="History">The last days' check-ins and resets, newest first.</param>
public sealed record PanelKafraCheckIn(bool Open, bool Eligible, long Value, bool CheckedIn, int StableChange, long StableNext,
    int FloatLow, int FloatHigh, long FloatNextLow, long FloatNextHigh, long BaseValue, long ResetCost, bool CanReset, long Balance,
    IReadOnlyList<PanelKafraCheckInDay> History);

/// <param name="Day">The game day (from 05:00).</param>
/// <param name="Kind">stable or float (a check-in), or reset.</param>
/// <param name="Points">The points paid; a reset's cost, negative.</param>
/// <param name="Change">The change of the value in hundredths of a percent; 0 for a reset.</param>
/// <param name="FloatLow">A floating check-in's range in percent that day; 0 otherwise.</param>
/// <param name="ValueAfter">The value it left, rounded down.</param>
public sealed record PanelKafraCheckInDay(DateOnly Day, string Kind, long Points, int Change, int FloatLow, int FloatHigh, long ValueAfter,
    DateTimeOffset Time);

/// <param name="Points">The points paid; a reset's cost, negative.</param>
/// <param name="Change">The change of the value in hundredths of a percent; 0 for a reset.</param>
/// <param name="State">The check-in after it.</param>
public sealed record PanelKafraCheckInResult(long Points, int Change, PanelKafraCheckIn State);

/// <param name="Open">Whether stations are claimed today (Ro3Emu:KafraJourney:Enabled, with Kafra Points on).</param>
/// <param name="Crystals">The base crystals of all the account's top-ups.</param>
/// <param name="Trip">The trip it is on, from 1: the one with its first unclaimed station.</param>
/// <param name="Progress">The crystals into that trip, at most its length.</param>
/// <param name="Place">The next station to claim, counted over all trips; the claim names it.</param>
/// <param name="Unclaimed">The stations reached and not claimed, those of later trips included.</param>
/// <param name="Finished">Whether it has made every trip there is.</param>
/// <param name="Blessed">Whether the next station is blessed.</param>
/// <param name="TripsToPity">The trips it may still have to make before a first station wins the blessing for certain; 0 on that
/// trip; null when that never happens.</param>
/// <param name="ExtraDraws">The draws a blessed station adds from its pool.</param>
/// <param name="PityTrips">The trips without a blessing that make the next one certain; 0: never.</param>
/// <param name="MaxTrips">The most trips an account makes; 0: no limit.</param>
/// <param name="Stations">The stations of the current trip, in order.</param>
/// <param name="History">The latest stations claimed, newest first.</param>
public sealed record PanelKafraJourney(bool Open, long Crystals, long Trip, long Progress, long Place, long Unclaimed, bool Finished,
    long Tickets, bool Blessed, long? TripsToPity, int ExtraDraws, int PityTrips, int MaxTrips, IReadOnlyList<PanelKafraStation> Stations,
    IReadOnlyList<PanelKafraRecipient> Characters, IReadOnlyList<PanelKafraStop> History)
{
    /// <summary>The answer while the event is off.</summary>
    public static PanelKafraJourney Closed { get; } = new(false, 0, 1, 0, 0, 0, false, 0, false, null, 0, 0, 0, [], [], []);
}

/// <param name="Crystals">The crystals of the trip that reach it.</param>
/// <param name="State">claimed, ready (the next to claim), waiting (reached, after an unclaimed one) or ahead.</param>
/// <param name="Blessed">Whether it was, or will be, claimed with the blessing.</param>
/// <param name="Won">Whether claiming it won a blessing.</param>
/// <param name="Extra">What the blessing added, once claimed.</param>
/// <param name="Pool">What a blessed claim draws from, without the chances: the website does not publish them.</param>
public sealed record PanelKafraStation(long Crystals, string State, bool Blessed, bool Won, IReadOnlyList<PanelKafraGood> Goods,
    IReadOnlyList<PanelKafraGood> Extra, int Tickets, IReadOnlyList<PanelKafraGood> Pool);

/// <param name="Station">The station's number in its trip, from 1.</param>
/// <param name="Character">The character the mail went to; empty when it is gone.</param>
public sealed record PanelKafraStop(long Trip, int Station, string Character, bool Blessed, bool Won, IReadOnlyList<PanelKafraGood> Goods,
    IReadOnlyList<PanelKafraGood> Extra, int Tickets, DateTimeOffset Time);

/// <param name="Stop">The station just claimed.</param>
/// <param name="State">The journey after it.</param>
public sealed record PanelKafraJourneyClaim(PanelKafraStop Stop, PanelKafraJourney State);

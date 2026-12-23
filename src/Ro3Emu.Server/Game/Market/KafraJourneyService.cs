using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Data;
using Ro3Emu.Server.Data.Config;

namespace Ro3Emu.Server.Game;

/// <summary>How a claim ended.</summary>
public enum KafraJourneyStatus { Claimed, Closed, UnknownAccount, NotYourCharacter, NotReached, AlreadyClaimed }

/// <summary>A claim's outcome; <see cref="Stop"/> is the station claimed, null when refused.</summary>
public sealed record KafraJourneyResult(KafraJourneyStatus Status, KafraJourneyStop? Stop = null);

/// <summary>
/// The website's looping top-up event 卡普拉环游之旅 (docs/systems/kafra-journey.md, KafraJourneyOptions): a fork addition and
/// owner decision (2026-12-23), not original behavior. The base crystals of an account's top-ups (KafraTopUps), those of
/// before the event included, carry it from station to station, trip after trip (KafraJourneyRules). The player claims the
/// stations in order, each for one of the account's characters: the goods go by mail, the tickets to the account's balance.
/// A claim may win the Poring's blessing, and a blessed station adds ExtraDraws draws from its pool. Every roll is made
/// here with a secure generator and committed with the mail, so a claim sent again draws nothing new.
/// </summary>
public sealed partial class KafraJourneyService(AccountStore accounts, RoleStore roles, GameData data, MailService mail,
    KafraPointsService points, IOptions<ServerOptions> options, ILogger<KafraJourneyService> log)
{
    /// <summary>The stations of history the website shows.</summary>
    public const int HistoryRows = 40;

    private readonly KafraJourneyOptions _options = options.Value.KafraJourney;
    private readonly bool _english = options.Value.TextLanguage == ServerOptions.English;
    private bool? _goodsKnown;

    public KafraJourneyOptions Options => _options;

    /// <summary>Whether stations are claimed today: Kafra Points and the event on, its first day reached and every item of
    /// its stations known.</summary>
    public bool Open => points.Enabled && _options.Enabled && points.Today >= _options.FromDay && GoodsKnown;

    /// <summary>Whether ItemConfig holds every item a station gives; looked up once, and logged when it does not.</summary>
    private bool GoodsKnown => _goodsKnown ??= CheckGoods();

    private bool CheckGoods()
    {
        int[] unknown = [.. _options.Route.SelectMany(s => s.Goods.Select(g => g.Item).Concat(s.Pool.Select(d => d.Item)))
            .Distinct().Where(item => ItemConfig.Get(data, ItemId.Credited(item)) == null)];
        if (unknown.Length > 0) LogUnknownGoods(log, string.Join(", ", unknown));
        return unknown.Length == 0;
    }

    /// <summary>The journey of <paramref name="account"/>, read fresh.</summary>
    public Task<KafraJourneyRecord> RecordAsync(string account) => accounts.ReadKafraJourneyAsync(account, HistoryRows);

    /// <summary>Claims the station at <paramref name="place"/>, the one the page showed as next, for
    /// <paramref name="account"/>'s character <paramref name="roleId"/>.</summary>
    public async Task<KafraJourneyResult> ClaimAsync(string account, long roleId, long place)
    {
        if (!Open) return new(KafraJourneyStatus.Closed);
        if ((await points.WalletAsync(account)).AccountCreatedUtc == null) return new(KafraJourneyStatus.UnknownAccount);
        if (!(await roles.ForAccountAsync(account)).Any(r => r.Id == roleId)) return new(KafraJourneyStatus.NotYourCharacter);
        var record = await RecordAsync(account);
        if (record.State.Claimed > place) return new(KafraJourneyStatus.AlreadyClaimed);
        if (record.State.Claimed < place || KafraJourneyRules.Progress(_options, record.Crystals, place).Unclaimed == 0)
            return new(KafraJourneyStatus.NotReached);
        var at = KafraJourneyRules.At(_options, record.State);
        var stop = Roll(at, place, roleId);
        try
        {
            if (!await DeliverAsync(account, stop, KafraJourneyRules.After(_options, record.State, stop.Won), at.Needed))
                return new(KafraJourneyStatus.AlreadyClaimed);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Another request claimed it between the read and the commit: nothing of this one was written.
            if ((await RecordAsync(account)).State.Claimed <= place) throw;
            return new(KafraJourneyStatus.AlreadyClaimed);
        }
        LogClaimed(log, account, stop.Trip, stop.Station, roleId, stop.Goods, stop.Extra, stop.Won);
        return new(KafraJourneyStatus.Claimed, stop);
    }

    /// <summary>The station at <paramref name="place"/> with its chances rolled.</summary>
    private KafraJourneyStop Roll(KafraJourneyPlace at, long place, long roleId)
    {
        var station = _options.Route[at.Index];
        bool won = RandomNumberGenerator.GetInt32(100) < at.BlessingPercent;
        int weights = station.Pool.Sum(d => d.Weight);
        var extra = Enumerable.Range(0, at.Blessed ? _options.ExtraDraws : 0)
            .Select(_ => KafraJourneyRules.Pick(station.Pool, RandomNumberGenerator.GetInt32(weights))).ToList();
        return new(place, at.Trip + 1, at.Index + 1, roleId, at.Blessed, won, Text(station.Goods.Select(g => (g.Item, g.Count))),
            Text(extra.Select(d => (d.Item, d.Count))), station.Tickets, points.NowUtc);
    }

    /// <summary>The mail with the goods, and the claim in its transaction: the claim's refusal rolls back the mail. False when
    /// the character has the station's mail already: then neither was written.</summary>
    private async Task<bool> DeliverAsync(string account, KafraJourneyStop stop, KafraJourneyState after, long needed)
    {
        bool written = false;
        var goods = Goods(stop.Goods).Concat(Goods(stop.Extra)).GroupBy(g => ItemId.Credited(g.Item))
            .Select(g => new MailService.Attachment(g.Key, g.Sum(x => x.Count))).ToArray();
        await mail.SendRawOnceAsync(stop.RoleId, MailTitle, MailText(stop), goods,
            string.Create(CultureInfo.InvariantCulture, $"kafra/journey/{account}/{stop.Place}"), tx =>
            {
                tx.Add(new KafraJourneyClaimPlan(account, stop, after, needed));
                written = true;
            }, expiresAt: DateTimeOffset.MaxValue);
        return written;
    }

    /// <summary>Goods as kafra_journey_log keeps them, "item:count;…", and read back.</summary>
    private static string Text(IEnumerable<(int Item, int Count)> goods) =>
        string.Join(';', goods.Select(g => string.Create(CultureInfo.InvariantCulture, $"{g.Item}:{g.Count}")));

    internal static IEnumerable<(int Item, int Count)> Goods(string text) => text.Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Select(g => g.Split(':')).Select(g => (int.Parse(g[0], CultureInfo.InvariantCulture), int.Parse(g[1], CultureInfo.InvariantCulture)));

    /// <summary>(inferred) The mail's title and text, in the server's text language: the client has no template for it.</summary>
    private string MailTitle => _english ? "Kafra Journey" : "卡普拉环游之旅";

    private string MailText(KafraJourneyStop stop) => _english
        ? string.Create(CultureInfo.InvariantCulture, $"Here is what station {stop.Station} of trip {stop.Trip} of your Kafra Journey holds.")
            + (stop.Blessed ? " The Poring's extra goods are with it." : "")
        : string.Create(CultureInfo.InvariantCulture, $"你的第 {stop.Trip} 趟环游之旅第 {stop.Station} 站的奖励已送达，请领取附件。")
            + (stop.Blessed ? "波利祝福带来的额外奖励也在里面。" : "");

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Kafra journey: {Account} claimed trip {Trip} station {Station} for role {Role}: {Goods}, extra [{Extra}], blessing won {Won}")]
    private static partial void LogClaimed(ILogger logger, string account, long trip, int station, long role, string goods, string extra, bool won);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kafra journey: closed, ItemConfig lacks {Items}")]
    private static partial void LogUnknownGoods(ILogger logger, string items);
}

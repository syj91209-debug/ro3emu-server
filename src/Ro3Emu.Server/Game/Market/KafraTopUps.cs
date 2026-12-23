using System.Globalization;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Data;
using Ro3Emu.Server.Data.Config;

namespace Ro3Emu.Server.Game;

/// <summary>
/// The base crystals of every top-up paid in Kafra Points (kafra_topup, docs/systems/kafra-journey.md; a fork addition and
/// owner decision of 2026-12-23): a RechargeConfig package's _kAward without its bonuses, bought in the game
/// (ActivityPassService.PurchaseAsync) or on the website (KafraShopService). Each is written in its purchase's transaction,
/// whether or not the Kafra journey is on. The purchases of before the table are added from their ledger rows at the
/// server's start.
/// </summary>
public sealed partial class KafraTopUps(AccountStore accounts, GameData data, KafraPointsService points, ILogger<KafraTopUps> log)
    : BackgroundService
{
    /// <summary>The ledger keys of a purchase in the game (followed by the order) and on the website (by role/package/order).</summary>
    internal const string GameKeyPrefix = "kafra/purchase/", WebKeyPrefix = GameKeyPrefix + "web/";

    /// <summary>The top-up of a package whose _kAward pays <paramref name="count"/> of <paramref name="entry"/>, bought under
    /// ledger key <paramref name="sourceKey"/>; null when that is not 圣迹水晶.</summary>
    internal static KafraTopUpPlan? Of(string sourceKey, string account, int entry, long count, long nowUtc) =>
        entry == ItemId.Crystal && count > 0 ? new(sourceKey, account, count, nowUtc) : null;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => SweepAsync(stoppingToken);

    /// <summary>Records the top-ups among the purchases that have none yet; the other purchases are left as they are. A
    /// failure is logged and the next start tries again.</summary>
    public async Task SweepAsync(CancellationToken cancel)
    {
        int found = 0;
        long crystals = 0;
        try
        {
            foreach (var purchase in await accounts.ReadKafraUncountedPurchasesAsync(KafraPointsService.Purchase))
            {
                cancel.ThrowIfCancellationRequested();
                if (Crystals(purchase) is not (> 0 and var bought)) continue;
                found += await accounts.RecordKafraTopUpAsync(new(purchase.SourceKey, purchase.Account, bought, purchase.CreatedUtc));
                crystals += bought;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException) { LogFailed(log, e); }
        if (found > 0) LogFound(log, found, crystals);
    }

    /// <summary>The base crystals of <paramref name="purchase"/>, 0 when it is no top-up. A website key names the package; a
    /// purchase in the game is the package with its price whose _kAward starts the note.</summary>
    internal long Crystals(KafraUncountedPurchase purchase)
    {
        ArgumentNullException.ThrowIfNull(purchase);
        if (purchase.SourceKey.StartsWith(WebKeyPrefix, StringComparison.Ordinal))
            return purchase.SourceKey[WebKeyPrefix.Length..].Split('/') is [_, var package, _]
                && long.TryParse(package, NumberStyles.None, CultureInfo.InvariantCulture, out long id)
                && RechargeConfig.Get(data, id) is { } sold ? BaseCrystals(sold) : 0;
        return RechargeConfig.All(data).Where(row => row.Platform == ActivityPassService.PcPlatform
                && points.Price(row.Price) == purchase.Cost && NoteStarts(purchase.Note, BaseCrystals(row)))
            .Select(BaseCrystals).FirstOrDefault();
    }

    private bool NoteStarts(string note, long count) =>
        string.Create(CultureInfo.InvariantCulture, $"{data.ItemName(ItemId.Crystal)} x{count}") is var first
        && (note == first || note.StartsWith(first + ",", StringComparison.Ordinal));

    private static long BaseCrystals(RechargeConfig row) =>
        row.Award is [> 0 and <= int.MaxValue, > 0, ..] && ItemId.Credited((int)row.Award[0]) == ItemId.Crystal ? row.Award[1] : 0;

    [LoggerMessage(Level = LogLevel.Information, Message = "Kafra top-ups: {Count} earlier purchases recorded, {Crystals} base crystals")]
    private static partial void LogFound(ILogger logger, int count, long crystals);

    [LoggerMessage(Level = LogLevel.Error, Message = "Kafra top-ups: recording the earlier purchases failed; the next start tries again")]
    private static partial void LogFailed(ILogger logger, Exception e);
}

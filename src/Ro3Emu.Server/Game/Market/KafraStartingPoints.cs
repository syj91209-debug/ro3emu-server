using Ro3Emu.Server.Accounts;

namespace Ro3Emu.Server.Game;

/// <summary>
/// The starting Kafra Points (docs/systems/kafra-points.md; a fork addition and owner decision of 2026-12-20, not original
/// behavior): every account is credited Ro3Emu:KafraPoints:StartingPoints once, under its own ledger key
/// (KafraPointsService.GiveStartingPointsAsync). An account gets them at its first game login (SdkEndpoints), so one
/// registered there or on the panel; every account without them, such as one made before they were on or whose credit
/// failed, gets them at the server's next start.
/// </summary>
public sealed partial class KafraStartingPoints(KafraPointsService points, AccountStore accounts, ILogger<KafraStartingPoints> log)
    : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => SweepAsync(stoppingToken);

    /// <summary>Credits every account that has no starting points yet (the start's sweep).</summary>
    public async Task SweepAsync(CancellationToken cancel)
    {
        if (points.StartingPoints <= 0) return;
        foreach (string account in await accounts.ReadKafraKeyMissingAsync(KafraPointsService.StartingKeyPrefix))
        {
            cancel.ThrowIfCancellationRequested();
            await GiveAsync(account);
        }
    }

    /// <summary>Credits <paramref name="account"/>'s starting points unless it has them or is a bot account; a failure is
    /// logged and retried at the next start.</summary>
    public async Task GiveAsync(string account)
    {
        if (AccountStore.IsBotAccount(account)) return;
        try
        {
            if (await points.GiveStartingPointsAsync(account) is { Status: KafraChangeStatus.Applied } given)
                LogGiven(log, account, points.StartingPoints, given.Balance);
        }
        catch (Exception e) when (e is not OperationCanceledException) { LogFailed(log, e, account); }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Kafra starting points: account {Account} credited {Points}, balance {Balance}")]
    private static partial void LogGiven(ILogger logger, string account, long points, long balance);

    [LoggerMessage(Level = LogLevel.Error, Message = "Kafra starting points failed for account {Account}; the next start credits them")]
    private static partial void LogFailed(ILogger logger, Exception e, string account);
}

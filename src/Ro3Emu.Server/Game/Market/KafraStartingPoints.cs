using Ro3Emu.Server.Accounts;

namespace Ro3Emu.Server.Game;

/// <summary>
/// The starting Kafra Points (docs/systems/kafra-points.md; a fork addition and owner decision of 2026-12-20, not original
/// behavior): every account is credited Ro3Emu:KafraPoints:StartingPoints once, under its own ledger key
/// (KafraPointsService.GiveStartingPointsAsync). A new account gets them when it is registered: at the game's first login
/// (SdkEndpoints) or the panel's sign-up (PanelBackend.RegisterAsync). An account made before, or while they were off or
/// when its credit failed, gets them at the server's next start.
/// </summary>
public sealed partial class KafraStartingPoints(KafraPointsService points, AccountStore accounts, ILogger<KafraStartingPoints> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (points.StartingPoints <= 0) return;
        foreach (string account in await accounts.ReadKafraKeyMissingAsync(KafraPointsService.StartingKeyPrefix))
        {
            stoppingToken.ThrowIfCancellationRequested();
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

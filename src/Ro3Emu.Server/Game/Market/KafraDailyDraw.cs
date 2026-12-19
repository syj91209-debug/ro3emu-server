namespace Ro3Emu.Server.Game;

/// <summary>
/// The daily Kafra Points draw (docs/systems/kafra-points.md; a fork addition and owner decision of 2026-12-19, not
/// original behavior): from Ro3Emu:KafraPoints:DrawFrom an account draws once a game day, at the first login of one of
/// its roles that day (KafraPointsService.DrawAsync, once under the account's key for the day). A role still online when
/// the day turns (05:00) draws then. The role is told by the GM marquee (BROADCAST_NOTIFY 83270, GmCommands.ReplyAsync)
/// <see cref="NoticeDelay"/> after the draw, so it is shown once the loading screen is gone (inferred delay).
/// </summary>
public sealed partial class KafraDailyDraw(KafraPointsService points, Deadlines deadlines, TimeProvider clock,
    ILogger<KafraDailyDraw> log) : IRoleLifecycle
{
    private const string DayDeadline = "kafra-draw-day", NoticeDeadline = "kafra-draw-notice";

    /// <summary>From the login to the marquee (inferred: the client shows no marquee while the map loads).</summary>
    internal static readonly TimeSpan NoticeDelay = TimeSpan.FromSeconds(10);

    void IRoleLifecycle.RegisterLifecycle(RoleLifecycleBuilder builder) =>
        builder.OnLogin(RoleLifecycleOrder.LoginKafraDraw, "KafraDailyDraw.Login", DrawAsync, checkpointAfter: false);

    /// <summary>Draws for the session's account if it has not drawn today, and waits for the next day.</summary>
    private async Task DrawAsync(GameSession session)
    {
        if (!points.Enabled || session.IsBot || session.Account is not { } account || session.Role is not { } role) return;
        deadlines.Set(session, DayDeadline, GameCalendar.NextDayStart(clock), (s, _, _, _) => DrawAsync(s));
        if (!points.DrawOpen) return;
        try
        {
            if (await points.DrawAsync(account, role.Id) is not { } drawn) return;
            LogDrawn(log, account, role.Id, drawn.Points, drawn.Balance);
            string text = points.DrawText(drawn);
            deadlines.Set(session, NoticeDeadline, clock.GetUtcNow() + NoticeDelay, (s, _, _, _) => GmCommands.ReplyAsync(s, text));
        }
        catch (Exception e) when (e is not OperationCanceledException) { LogFailed(log, e, account); }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Kafra draw: account {Account} (role {Role}) drew {Points}, balance {Balance}")]
    private static partial void LogDrawn(ILogger logger, string account, long role, long points, long balance);

    [LoggerMessage(Level = LogLevel.Error, Message = "Kafra draw failed for account {Account}; its next login draws again")]
    private static partial void LogFailed(ILogger logger, Exception e, string account);
}

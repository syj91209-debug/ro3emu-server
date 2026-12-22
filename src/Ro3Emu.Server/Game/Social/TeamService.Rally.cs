using Romsg;
using Ro3Emu.Server.Data.Config;

namespace Ro3Emu.Server.Game;

/// <summary>
/// The leader's rally: 42009 opens the members' popup (42010), 42011 is a member's answer and 42023 tells the leader.
/// A popup left alone for TeamGatheringTime answers by itself: LC_System_Team._onTickRallyListDeleteTimer sends the same
/// 42011 with isAgree false as the refuse button, so only the time of arrival tells the two apart. Nothing arrives from a
/// member who went offline, or whose agree button failed LC_TeamHelper.CheckFollowCondition.
/// </summary>
public sealed partial class TeamService
{
    /// <summary>How much before the popup's end a refusal already counts as its timeout: the client's timer adds whole
    /// frames, so it can run out a little early (inferred).</summary>
    private static readonly TimeSpan RallyTimerSlack = TimeSpan.FromMilliseconds(250);

    /// <summary>How long after the popup's end an answer still counts with RallyAutoAgree: the way there and back on a
    /// slow line. A client resumed much later must not start to walk (inferred).</summary>
    private static readonly TimeSpan RallyAnswerGrace = TimeSpan.FromSeconds(5);

    /// <summary>What the rally cooldown gives away: the client counts it from its own send, so two rallies it allows can
    /// arrive a little closer together (inferred).</summary>
    private static readonly TimeSpan RallyCooldownSlack = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 42009: the leader calls the party to follow. It opens the members' popup and moves nobody. The client keeps
    /// TeamGatheringCD between two rallies (LC_TeamServer, Team_LeaderClickConveneCD); that the server does too is
    /// inferred.
    /// </summary>
    public Task RallyAsync(GameSession s, RallyTeamReq req) =>
        RunTeamAsync(s, "team/rally", () => RallyCoreAsync(s, req));

    private async Task RallyCoreAsync(GameSession s, RallyTeamReq req)
    {
        var now = _loop.Time.GetUtcNow();
        int code = !TryLeader(s, out var team) ? ErrorCodes.NoPermission
            : req.RallyType is not (RallyTeamType.Team or RallyTeamType.Group) ? ErrorCodes.FeatureUnavailable
            : team!.NextRally > now ? ErrorCodes.Cooldown : 0;
        await s.SendGameAsync(TeamRally, new RallyTeamResp { Result = code, RallyType = req.RallyType });
        if (code != 0) return;
        var config = PublicParams.Of(_data);
        team!.NextRally = now.AddSeconds(config.TeamGatheringCD ?? 0) - RallyCooldownSlack;
        var ends = now.AddSeconds(config.TeamGatheringTime ?? 0);
        foreach (long member in team.Members.Where(m => m != team.Leader))
        {
            team.Rallies[member] = (req.RallyType, ends);
            if (Session(member) is { } target)
                await target.SendGameAsync(TeamRallyBroadcast, new RallyTeamNotify { RallyType = req.RallyType, OperGuid = team.Leader });
        }
    }

    /// <summary>
    /// 42011: a member answers the rally popup. Agreeing turns the member's follow on here: on isAgree,
    /// LC_DAL_Team._processRallyResp only shows "following the leader" (UIWords 24166, 24165 in a group) and, unlike
    /// LC_DAL_VirtualTeam's handler, sends no 42031. The follow button and LC_System_Team_Follow read isFollow
    /// of the member's card, so the server has to set it (inferred from those two). Refusing changes nothing (inferred).
    /// </summary>
    public Task RallyResponseAsync(GameSession s, RallyTeamMemberResponse req) =>
        RunTeamAsync(s, "team/rally-response", () => RallyResponseCoreAsync(s, req));

    private async Task RallyResponseCoreAsync(GameSession s, RallyTeamMemberResponse req)
    {
        long self = s.Role!.Id;
        bool? answer = _byMember.TryGetValue(self, out var team) && team.Rallies.TryGetValue(self, out var pending)
            && pending.Type == req.RallyType ? RallyAnswer(pending.Ends, req.IsAgree) : null;
        bool agree = answer ?? req.IsAgree;
        // The client shows the follow tip, and the leader no refusal, by the isAgree of these two.
        await s.SendGameAsync(TeamRallyResponse, new RallyTeamMemberResponseResp
        { Result = answer == null ? ErrorCodes.Parameter : 0, RallyType = req.RallyType, IsAgree = agree });
        if (answer == null) return;
        team!.Rallies.Remove(self);
        if (Session(team.Leader) is { } leader)
            await leader.SendGameAsync(TeamRallyResponseNotify, new RallyTeamMemberResponse { RallyType = req.RallyType, IsAgree = agree, OperGuid = self, InviteGuid = team.Leader });
        if (!agree) return;
        team.Following.Add(self);
        await PublishMemberAsync(team, self);
    }

    /// <summary>
    /// What a 42011 for a popup that closes at <paramref name="ends"/> means; null when it comes too late to count. With
    /// ServerOptions.RallyAutoAgree a refusal from the popup's end on is its timeout and agrees: a fork addition and
    /// owner decision (2026-12-22), as in the original client a timeout refuses.
    /// </summary>
    private bool? RallyAnswer(DateTimeOffset ends, bool agree)
    {
        var late = _loop.Time.GetUtcNow() - ends;
        if (!_options.Value.RallyAutoAgree) return late < TimeSpan.Zero ? agree : null;
        return late >= RallyAnswerGrace ? null : agree || late >= -RallyTimerSlack;
    }
}

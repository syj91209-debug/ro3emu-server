using Google.Protobuf;
using Romsg;
using Ro3Emu.Bot;
using Ro3Emu.Server;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Tests;

/// <summary>The leader's rally: a member who agrees follows the leader without sending 42031, because the client's
/// rally answer handler (LC_DAL_Team._processRallyResp) only shows the tip.</summary>
public sealed class TeamRallyTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);

    private static async Task<T> Next<T>(BotClient bot, uint id, MessageParser<T> parser, Func<T, bool>? match = null)
        where T : IMessage<T> =>
        parser.ParseFrom((await bot.Inbox.WaitAsync(e => e.IsGame(id) && (match == null || match(parser.ParseFrom(e.Body))), Wait)).Body);

    private static async Task Join(BotClient leader, BotClient member)
    {
        await leader.SendGameAsync(TeamService.TeamCreate, new TeamCreateReq { TeamType = TeamType.Five, TargetId = 1001 });
        var created = await Next(leader, TeamService.TeamCreate, TeamCreateResp.Parser);
        Assert.Equal(0, created.Result);
        await leader.SendGameAsync(TeamService.TeamInvite, new InviteIntoTeamReq { Guid = (long)member.Self!.Uuid });
        Assert.Equal(0, (await Next(leader, TeamService.TeamInvite, InviteIntoTeamResp.Parser)).Result);
        await Next(member, TeamService.TeamNotifyInvitee, NotifyInvitee.Parser);
        await member.SendGameAsync(TeamService.TeamInviteeResp, new InviteeResp
        { TeamId = created.TeamId, IsAgree = true, InviteGuid = (long)leader.Self!.Uuid });
        Assert.Equal(0, (await Next(member, TeamService.TeamInviteeResp, InviteeRespResp.Parser)).Result);
    }

    private static async Task Rally(BotClient leader, BotClient member)
    {
        await leader.SendGameAsync(TeamService.TeamRally, new RallyTeamReq { RallyType = RallyTeamType.Team });
        Assert.Equal(0, (await Next(leader, TeamService.TeamRally, RallyTeamResp.Parser)).Result);
        Assert.Equal((long)leader.Self!.Uuid, (await Next(member, TeamService.TeamRallyBroadcast, RallyTeamNotify.Parser)).OperGuid);
    }

    private static async Task<int> Answer(BotClient member, bool agree)
    {
        await member.SendGameAsync(TeamService.TeamRallyResponse, new RallyTeamMemberResponse { RallyType = RallyTeamType.Team, IsAgree = agree });
        return (await Next(member, TeamService.TeamRallyResponse, RallyTeamMemberResponseResp.Parser, m => m.IsAgree == agree)).Result;
    }

    private static bool Follows(TeamMemberChangeResp update, long role) =>
        update.MemberList.TryGetValue(role, out var card) && card.IsFollow;

    /// <summary>Whether the bot was ever sent a card of this member with the follow on.</summary>
    private static bool SawFollow(BotClient bot, long role) => bot.Inbox.Snapshot().Any(e =>
        e.IsGame(TeamService.TeamMemberUpdate) && Follows(TeamMemberChangeResp.Parser.ParseFrom(e.Body), role));

    [Fact]
    public async Task AgreeingToARallyTurnsTheMembersFollowOnForTheParty()
    {
        await using var host = await SyntheticHost.StartAsync();
        await using var alice = await host.InWorldAsync("Alice");
        await using var bob = await host.InWorldAsync("Bob");
        long b = (long)bob.Self!.Uuid;
        await Join(alice, bob);

        await Rally(alice, bob);
        Assert.Equal(0, await Answer(bob, agree: true));
        await Next(bob, TeamService.TeamMemberUpdate, TeamMemberChangeResp.Parser, u => Follows(u, b));
        await Next(alice, TeamService.TeamMemberUpdate, TeamMemberChangeResp.Parser, u => Follows(u, b));

        // LC_TeamHelper.StopFollow still ends it.
        await bob.SendGameAsync(TeamService.TeamFollow, new TeamFollowOperReq());
        Assert.Equal(0, (await Next(bob, TeamService.TeamFollow, TeamFollowOperResp.Parser)).Result);
        await Next(bob, TeamService.TeamMemberUpdate, TeamMemberChangeResp.Parser,
            u => u.MemberList.TryGetValue(b, out var card) && !card.IsFollow);
    }

    [Fact]
    public async Task ARefusedOrExpiredRallyLeavesTheFollowOff()
    {
        await using var server = await TestServer.StartSyntheticAsync(clock: TestServer.CreateFakeClock());
        await using var alice = await server.InWorldAsync("Alice");
        await using var bob = await server.InWorldAsync("Bob");
        long b = (long)bob.Self!.Uuid;
        await Join(alice, bob);

        await Rally(alice, bob);
        Assert.Equal(0, await Answer(bob, agree: false));
        Assert.False((await Next(alice, TeamService.TeamRallyResponseNotify, RallyTeamMemberResponse.Parser)).IsAgree);

        await Rally(alice, bob);
        await server.AdvanceAsync(TimeSpan.FromSeconds(16)); // past TeamGatheringTime
        Assert.Equal(ErrorCodes.Parameter, await Answer(bob, agree: true));

        // A card of either answer would have come before this rally's messages.
        await Rally(alice, bob);
        Assert.False(SawFollow(alice, b));
        Assert.False(SawFollow(bob, b));
    }
}

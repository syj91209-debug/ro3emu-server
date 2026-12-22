using Google.Protobuf;
using Romsg;
using Ro3Emu.Bot;
using Ro3Emu.Server;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Tests;

/// <summary>The leader's rally: a member who agrees follows the leader without sending 42031, because the client's
/// rally answer handler (LC_DAL_Team._processRallyResp) only shows the tip. With RallyAutoAgree so does one whose popup ran
/// out, which the client reports as a refusal.</summary>
public sealed class TeamRallyTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);

    /// <summary>The fixture's TeamGatheringTime and TeamGatheringCD.</summary>
    private static readonly TimeSpan Popup = TimeSpan.FromSeconds(20), Cooldown = TimeSpan.FromSeconds(40);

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

    private static async Task<RallyTeamMemberResponseResp> Answer(BotClient member, bool agree)
    {
        await member.SendGameAsync(TeamService.TeamRallyResponse, new RallyTeamMemberResponse { RallyType = RallyTeamType.Team, IsAgree = agree });
        return await Next(member, TeamService.TeamRallyResponse, RallyTeamMemberResponseResp.Parser);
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
        Assert.Equal(0, (await Answer(bob, agree: true)).Result);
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
        await Join(alice, bob);

        await Rally(alice, bob);
        Assert.Equal(0, (await Answer(bob, agree: false)).Result);
        Assert.False((await Next(alice, TeamService.TeamRallyResponseNotify, RallyTeamMemberResponse.Parser)).IsAgree);

        await server.AdvanceAsync(Cooldown);
        await Rally(alice, bob);
        await server.AdvanceAsync(Popup);
        Assert.Equal(ErrorCodes.Parameter, (await Answer(bob, agree: false)).Result);
        Assert.Equal(ErrorCodes.Parameter, (await Answer(bob, agree: true)).Result);

        await AssertNeverFollowed(server, alice, bob);
    }

    [Fact]
    public async Task WithAutoAgreeARallyLeftUnansweredTurnsTheFollowOn()
    {
        await using var server = await TestServer.StartSyntheticAsync(o => o.RallyAutoAgree = true, TestServer.CreateFakeClock());
        await using var alice = await server.InWorldAsync("Alice");
        await using var bob = await server.InWorldAsync("Bob");
        long b = (long)bob.Self!.Uuid;
        await Join(alice, bob);

        await Rally(alice, bob);
        await server.AdvanceAsync(Popup);
        var answer = await Answer(bob, agree: false); // what the client sends when its popup runs out
        Assert.Equal(0, answer.Result);
        Assert.True(answer.IsAgree);
        Assert.True((await Next(alice, TeamService.TeamRallyResponseNotify, RallyTeamMemberResponse.Parser)).IsAgree);
        await Next(bob, TeamService.TeamMemberUpdate, TeamMemberChangeResp.Parser, u => Follows(u, b));
        await Next(alice, TeamService.TeamMemberUpdate, TeamMemberChangeResp.Parser, u => Follows(u, b));
    }

    [Fact]
    public async Task WithAutoAgreeARefusalInTimeOrAnAnswerMuchTooLateLeavesTheFollowOff()
    {
        await using var server = await TestServer.StartSyntheticAsync(o => o.RallyAutoAgree = true, TestServer.CreateFakeClock());
        await using var alice = await server.InWorldAsync("Alice");
        await using var bob = await server.InWorldAsync("Bob");
        await Join(alice, bob);

        await Rally(alice, bob);
        await server.AdvanceAsync(Popup - TimeSpan.FromSeconds(1));
        var refusal = await Answer(bob, agree: false);
        Assert.Equal(0, refusal.Result);
        Assert.False(refusal.IsAgree);
        Assert.False((await Next(alice, TeamService.TeamRallyResponseNotify, RallyTeamMemberResponse.Parser)).IsAgree);

        await server.AdvanceAsync(Cooldown);
        await Rally(alice, bob);
        await server.AdvanceAsync(Popup + TimeSpan.FromSeconds(5));
        Assert.Equal(ErrorCodes.Parameter, (await Answer(bob, agree: false)).Result);

        await AssertNeverFollowed(server, alice, bob);
    }

    [Fact]
    public async Task WithAutoAgreeAMemberMadeLeaderDoesNotFollow()
    {
        await using var server = await TestServer.StartSyntheticAsync(o => o.RallyAutoAgree = true, TestServer.CreateFakeClock());
        await using var alice = await server.InWorldAsync("Alice");
        await using var bob = await server.InWorldAsync("Bob");
        await Join(alice, bob);

        await Rally(alice, bob);
        await alice.SendGameAsync(TeamService.TeamLeave, new LeaveTeamReq());
        await Next(bob, TeamService.TeamBroadcastLeave, BroadCastMemberLeave.Parser);
        await server.AdvanceAsync(Popup);
        Assert.Equal(ErrorCodes.Parameter, (await Answer(bob, agree: false)).Result);
        Assert.False(SawFollow(bob, (long)bob.Self!.Uuid));
    }

    [Fact]
    public async Task TheLeaderCannotRallyAgainDuringTheCooldown()
    {
        await using var server = await TestServer.StartSyntheticAsync(clock: TestServer.CreateFakeClock());
        await using var alice = await server.InWorldAsync("Alice");
        await using var bob = await server.InWorldAsync("Bob");
        await Join(alice, bob);

        await Rally(alice, bob);
        await server.AdvanceAsync(Cooldown - TimeSpan.FromSeconds(2));
        await alice.SendGameAsync(TeamService.TeamRally, new RallyTeamReq { RallyType = RallyTeamType.Team });
        Assert.Equal(ErrorCodes.Cooldown, (await Next(alice, TeamService.TeamRally, RallyTeamResp.Parser)).Result);

        await server.AdvanceAsync(TimeSpan.FromSeconds(2));
        await Rally(alice, bob);
    }

    /// <summary>A card with the follow on would have come before the messages of one more rally.</summary>
    private static async Task AssertNeverFollowed(TestServer server, BotClient leader, BotClient member)
    {
        long role = (long)member.Self!.Uuid;
        await server.AdvanceAsync(Cooldown);
        await Rally(leader, member);
        Assert.False(SawFollow(leader, role));
        Assert.False(SawFollow(member, role));
    }
}

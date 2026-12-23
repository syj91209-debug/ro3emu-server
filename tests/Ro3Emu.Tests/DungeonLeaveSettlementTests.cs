using System.Text.Json;
using Romsg;
using Ro3Emu.Bot;
using Ro3Emu.Server.Game;
using Ro3Emu.Server.Game.Ownership;

namespace Ro3Emu.Tests;

/// <summary>
/// The last standing member leaves a party run whose other members are all down: the run is lost for those who stay, and
/// the leaver is free. The settlement needs the roles of the others, which the leave does not hold; taken inside the
/// leave it failed the handover, and the leaver could not log in until a restart.
/// </summary>
public sealed class DungeonLeaveSettlementTests : IAsyncLifetime
{
    private const DungeonRes Lost = (DungeonRes)2;
    private TestServer _server = null!;

    public async Task InitializeAsync() => _server = await TestServer.StartSyntheticAsync();
    public Task DisposeAsync() => _server.DisposeAsync().AsTask();

    [Fact]
    public async Task LoggingInAgainFromARunWhoseOthersAreDownKeepsTheRoleUsable()
    {
        var (alice, bob) = await RunWithOneDownAsync();
        await using (alice) await using (bob)
        {
            await using var again = await _server.InWorldAsync("Alice", create: false);
            await AssertLostAsync(bob);
            Assert.Equal(0, _server.Service<OwnerRegistry>().RolesInRecovery);
            Assert.Equal(0, _server.Session(again).InstanceId);
        }
    }

    [Fact]
    public async Task LeavingARunWhoseOthersAreDownSettlesItForThem()
    {
        var (alice, bob) = await RunWithOneDownAsync();
        await using (alice) await using (bob)
        {
            await alice.SendGameAsync(DungeonService.Leave, new LeaveDungeonReq());
            await TestServer.NextAsync(alice, MsgId.SwitchSceneLine, SwitchSceneLineResp.Parser, m => m.SceneEntry == SyntheticData.Town);
            await AssertLostAsync(bob);
            Assert.Equal(0, _server.Service<OwnerRegistry>().RolesInRecovery);
        }
    }

    private async Task AssertLostAsync(BotClient bot)
    {
        Assert.Equal(Lost, (await TestServer.NextAsync(bot, DungeonService.Result, DungeonResNotify.Parser)).Res);
        Assert.True(_server.Session(bot).DungeonAttempt!.Settled);
    }

    /// <summary>A started run without monsters in a private room: Alice stands, Bob is down for good (NoRevive).</summary>
    private async Task<(BotClient Alice, BotClient Bob)> RunWithOneDownAsync()
    {
        var alice = await _server.InWorldAsync("Alice");
        var bob = await _server.InWorldAsync("Bob");
        GameSession a = _server.Session(alice), b = _server.Session(bob);
        var instances = _server.Service<InstanceService>();
        var seasons = _server.Service<SeasonService>();
        var room = await _server.OnLoopAsync(() => Task.FromResult(instances.Create(SyntheticData.Town, [a, b])));
        foreach (var (bot, session) in new[] { (alice, a), (bob, b) })
        {
            Assert.True(await _server.OnLoopAsync(() => instances.EnterAsync(room, session, 5)));
            await TestServer.NextAsync(bot, MsgId.SwitchSceneLine, SwitchSceneLineResp.Parser, m => m.SceneID == room.Id);
            await bot.SendGameAsync(MsgId.SceneLoaded, new SceneLoadedReq { SceneId = SyntheticData.Town });
            Assert.Equal(0, (await TestServer.NextAsync(bot, MsgId.SceneLoaded, SceneLoadedResp.Parser)).Result);
        }
        await _server.OnLoopAsync(async () =>
        {
            var config = JsonDocument.Parse($$"""{ "_iID": {{SyntheticData.Town}}, "_iReviveTrigger": 2, "_iLimitTime": 600000 }""");
            var run = new DungeonService.Attempt
            {
                Room = room, Plan = new DungeonCatalog.Plan(config.RootElement, null, null, 0, 1, 5, []),
                Leader = a.Role!.Id, TeamId = 0, PlayBook = seasons.PlayBook, SeasonId = seasons.SeasonId,
                Started = true, Entering = false, StartedAt = _server.Loop.Now, StartMs = _server.Loop.NowMs,
            };
            foreach (var member in new[] { a, b })
            {
                run.Stats[member.Role!.Id] = new RoleStatisticsInfo();
                run.StartingItems[member] = [];
                run.Loaded.Add(member);
                member.DungeonAttempt = run;
            }
            await _server.Service<CharacterService>().SetHpSpAsync(b, 0, 0);
            b.Dead = true;
        });
        return (alice, bob);
    }
}

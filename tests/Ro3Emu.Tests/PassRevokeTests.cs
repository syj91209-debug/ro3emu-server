using System.Globalization;
using Romsg;
using Ro3Emu.Bot;
using Ro3Emu.Server.Data;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Tests;

/// <summary>Ro3Emu:Pass:RevokePremiumBefore takes back a premium track opened before its time, once.</summary>
public sealed class PassRevokeTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 10, 8, 12, 0, 0, TimeSpan.Zero);
    private TestServer _server = null!;

    public async Task InitializeAsync() => _server = await TestServer.StartClientAsync(o =>
    {
        o.PlayBook = 101; o.SeasonStart = "2026-10-05";
        o.Pass.RevokePremiumBefore = Start.AddSeconds(2).ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
    }, TestServer.CreateFakeClock(Start));

    public async Task DisposeAsync() => await _server.DisposeAsync();

    private PlayerActivityBattlePass Pass(BotClient bot) =>
        _server.Session(bot).Activities.NewActivities!.ActivityInfo[200].ActivityParam.BattlePass;
    private Task Reconcile(BotClient bot) => _server.Service<NewActivityService>().ReconcileAsync(_server.Session(bot));

    private static async Task<int> Common(BotClient bot, CommonActivityReq req)
    {
        req.RequestId = Random.Shared.NextInt64(1, long.MaxValue);
        await bot.SendGameAsync(NewActivityService.Common, req);
        return (await TestServer.NextAsync(bot, NewActivityService.Common, CommonActivityRes.Parser,
            r => r.RequestId == req.RequestId)).Result;
    }

    [ClientDataFact]
    public async Task APremiumTrackOpenedBeforeTheTimeIsTakenBackOnceAndOpensAgainForTheItem()
    {
        var data = _server.Service<GameData>();
        await using var bot = await _server.InWorldAsync("Revoked");
        await _server.GmAsync(bot, "!lvl 99");
        await _server.GmAsync(bot, "!item 703 1");
        await Reconcile(bot);
        Assert.True(Pass(bot).Premium);
        Assert.Equal(Start.ToUnixTimeSeconds(), Pass(bot).PremiumTime);
        Assert.Equal(0, await Common(bot, new() { ActivityId = 200, BattlePassBuyLevel = new() { Count = 1 } }));
        Assert.Equal(0, await Common(bot, new() { ActivityId = 200, BattlePassClaimReward = new() { RewardType = 1, Levels = { 1 } } }));

        await _server.AdvanceAsync(TimeSpan.FromSeconds(3));
        await Reconcile(bot);
        Assert.False(Pass(bot).Premium);
        Assert.Equal(0, Pass(bot).PremiumTime);
        Assert.Empty(Pass(bot).ActivatedPrivilegeIds);
        Assert.Equal(0, PassPrivileges.Added(data, _server.Session(bot), PassPrivileges.StallSlotAdd));
        Assert.Equal([1], Pass(bot).ClaimedPremiumLevels);
        Assert.Equal(ErrorCodes.BattlePassPremium,
            await Common(bot, new() { ActivityId = 200, BattlePassClaimReward = new() { RewardType = 1, Levels = { 1 } } }));

        await _server.GmAsync(bot, "!item 703 2");
        await Reconcile(bot);
        await Reconcile(bot);
        Assert.True(Pass(bot).Premium);
        Assert.Equal(_server.Clock.GetUtcNow().ToUnixTimeSeconds(), Pass(bot).PremiumTime);
        Assert.Equal(1, _server.Session(bot).Progress!.Currency.GetValueOrDefault(703));
        Assert.Equal(ErrorCodes.BattlePassClaimed,
            await Common(bot, new() { ActivityId = 200, BattlePassClaimReward = new() { RewardType = 1, Levels = { 1 } } }));
    }

    [ClientDataFact]
    public async Task APassTheRoleCannotOpenNowStillLosesTheTrack()
    {
        await using var bot = await _server.InWorldAsync("Closed");
        await _server.GmAsync(bot, "!lvl 99");
        await _server.GmAsync(bot, "!item 703 1");
        await Reconcile(bot);
        Assert.True(Pass(bot).Premium);
        await _server.GmAsync(bot, "!lvl 30");
        Assert.NotEqual(0, _server.Service<NewActivityService>().ActivityError(_server.Session(bot), 200, 23));

        await _server.AdvanceAsync(TimeSpan.FromSeconds(3));
        await Reconcile(bot);
        Assert.False(Pass(bot).Premium);
        Assert.Empty(Pass(bot).ActivatedPrivilegeIds);
    }
}

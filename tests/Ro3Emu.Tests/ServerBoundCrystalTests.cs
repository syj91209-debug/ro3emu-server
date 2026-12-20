using Romsg;
using Ro3Emu.Bot;
using Ro3Emu.Server;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Tests;

/// <summary>
/// ServerBound (Lua_GameDefine enum_CurrencyType 16), the currency RechargeConfig pays its bonuses in and the client never
/// keeps or shows, is credited as 圣迹水晶 (ItemId.Credited, inferred); a balance held from before moves into 圣迹水晶 at
/// login.
/// </summary>
public sealed class ServerBoundCrystalTests
{
    // The fixture's RechargeConfig 902 (invented) sells [2, 250], with [16, 250] the first time and [16, 25] after.
    private const long Package = 902;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static GameSession Session(SyntheticHost host, BotClient bot) =>
        host.Service<SessionRegistry>().All().Single(s => s.Account == bot.Account && s.Role != null);

    private static (long Crystal, long Bound) Held(SyntheticHost host, BotClient bot) =>
        (host.Service<CharacterService>().CountOf(Session(host, bot), ItemId.Crystal),
            host.Service<CharacterService>().CountOf(Session(host, bot), ItemId.ServerBoundCrystal));

    private static async Task<long> BuyAsync(BotClient bot)
    {
        await bot.SendGameAsync(NewActivityService.CreateOrder,
            new CreateOrderReq { ChargeType = 1, ChargeId = Package, Subject = "test" });
        var reply = await bot.Inbox.WaitAsync(e => e.IsGame(NewActivityService.CreateOrder), Wait);
        return CreateOrderResp.Parser.ParseFrom(reply.Body).Result;
    }

    [Fact]
    public async Task TopUpBonusesPaidInServerBoundArriveAsCrystal()
    {
        await using var host = await SyntheticHost.StartAsync(o =>
        {
            o.Shop.FreeProducts = true;
            o.Shop.FreeTopUpsPerDay = 2;
        });
        await using var bot = await host.InWorldAsync("Spender");

        Assert.Equal(0, await BuyAsync(bot));
        Assert.Equal((250L, 0L), Held(host, bot));
        Assert.Equal(0, await BuyAsync(bot));
        Assert.Equal((275L, 0L), Held(host, bot));
    }

    [Fact]
    public async Task AServerBoundBalanceMovesIntoCrystalAtLoginOnce()
    {
        await using var host = await SyntheticHost.StartAsync();
        await using (var bot = await host.InWorldAsync("Holder"))
        {
            using var http = new HttpClient();
            using var reply = await http.PostAsync($"{host.Http}/ro3emu/gm?account={bot.Account}",
                Operator.Command($"!item {ItemId.ServerBoundCrystal} 500"));
            reply.EnsureSuccessStatusCode();
            Assert.Equal((0L, 500L), Held(host, bot));
        }
        await host.RestartAsync();
        await using (var again = await host.InWorldAsync("Holder", create: false))
            Assert.Equal((500L, 0L), Held(host, again));

        // The move was saved, and a later login finds nothing to move.
        await host.RestartAsync();
        await using var later = await host.InWorldAsync("Holder", create: false);
        Assert.Equal((500L, 0L), Held(host, later));
    }
}

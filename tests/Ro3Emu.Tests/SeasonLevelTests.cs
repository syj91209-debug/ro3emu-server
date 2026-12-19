using Ro3Emu.Bot;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Tests;

/// <summary>
/// OpenContent forces the season page (function 69) open from OpenContentOptions.SeasonLevel, not from level 1; the
/// other forced functions open at any level. On the synthetic fixture, with a season level the fixture's levels reach.
/// </summary>
public sealed class SeasonLevelTests : IAsyncLifetime
{
    private const int SeasonLevel = 3;
    private TestServer _server = null!;

    public async Task InitializeAsync() => _server = await TestServer.StartSyntheticAsync(o =>
    {
        o.OpenContent.Enabled = true;
        o.OpenContent.SeasonLevel = SeasonLevel;
    });

    public async Task DisposeAsync() => await _server.DisposeAsync();

    private Task<bool> Open(BotClient bot, long function) =>
        _server.OnLoopAsync(() => Task.FromResult(_server.Service<FunctionService>().IsOpen(_server.Session(bot), function)));

    [Fact]
    public async Task TheSeasonPageOpensAtTheSeasonLevelAndTheOtherForcedFunctionsAtAnyLevel()
    {
        await using var alice = await _server.InWorldAsync("Alice");
        Assert.False(await Open(alice, 69));  // the season page
        Assert.True(await Open(alice, 7201)); // Realm War map
        await _server.GmAsync(alice, $"!lvl {SeasonLevel - 1}");
        Assert.False(await Open(alice, 69));
        await _server.GmAsync(alice, $"!lvl {SeasonLevel}");
        Assert.True(await Open(alice, 69));
    }

    [Fact]
    public async Task SeasonLevelZeroOpensTheSeasonPageToANewRole()
    {
        await using var alice = await _server.InWorldAsync("Alice");
        _server.Service<SeasonService>().OpenContent.SeasonLevel = 0;
        Assert.True(await Open(alice, 69));
    }
}

using Ro3Emu.Launcher;

namespace Ro3Emu.Setup.Tests;

/// <summary>
/// launcher.json's "server" in RO3Emu mode: the one server a launcher for that server's players joins; and the name and
/// links its title bar shows.
/// </summary>
public class LauncherConfigTests
{
    [Fact]
    public void Ro3EmuModeJoinsItsServerAsJoinTakesTheAddress()
    {
        var config = Load("""{ "mode": "ro3emu", "server": "203.0.113.10" }""");
        Assert.True(config.IsRo3EmuMode);
        Assert.Equal("http://203.0.113.10:5380", config.PlayServer);
        Assert.Equal("https://play.example.com:8443", Load("""{ "mode": "ro3emu", "server": "https://play.example.com:8443/" }""").PlayServer);
    }

    [Fact]
    public void WithoutAServerPlayStartsThePlayersOwn()
    {
        Assert.Null(Load("""{ "mode": "ro3emu" }""").PlayServer);
        Assert.Null(Load("""{ "mode": "ro3emu", "server": " " }""").PlayServer);
        Assert.Null(Load("""{ "mode": "ro3emu", "server": "http://203.0.113.10:5380/login" }""").PlayServer); // not a server address
    }

    [Fact]
    public void OnlyAOneServerLauncherTakesAnUpdateFeedAndOnlyOverHttps()
    {
        Assert.Equal(new Uri("https://play.example.com/launcher/"),
            Load("""{ "mode": "ro3emu", "server": "203.0.113.10", "updates": "https://play.example.com/launcher" }""").UpdateFeed);
        Assert.Equal(new Uri("http://127.0.0.1:8790/feed/"),
            Load("""{ "mode": "ro3emu", "server": "203.0.113.10", "updates": "http://127.0.0.1:8790/feed/" }""").UpdateFeed);
        Assert.Null(Load("""{ "mode": "ro3emu", "updates": "https://play.example.com/launcher/" }""").UpdateFeed); // RO3Emu's own app
        Assert.Null(Load("""{ "mode": "ro3emu", "server": "203.0.113.10", "updates": "http://play.example.com/launcher/" }""").UpdateFeed);
        Assert.Null(Load("""{ "mode": "ro3emu", "server": "203.0.113.10", "updates": "https://play.example.com/l/?x=1" }""").UpdateFeed);
        Assert.Null(Load("""{ "mode": "ro3emu", "server": "203.0.113.10" }""").UpdateFeed);
    }

    [Fact]
    public void AnOperatorsServerIsOnlyPinged()
    {
        var config = Load("""{ "mode": "operator", "repository": "https://patch.example.com/ro3/", "server": "http://203.0.113.10:5380" }""");
        Assert.False(config.IsRo3EmuMode);
        Assert.Null(config.PlayServer);
    }

    [Fact]
    public void Ro3EmuModeShowsItsOwnLinksUntilTheConfigNamesOthers()
    {
        var own = Load("""{ "mode": "ro3emu" }""");
        Assert.Equal("RO3Emu", own.ServerName);
        Assert.Equal(["GitHub", "Discord"], own.TitleLinks.Select(l => l.Label));

        var server = Load("""
            { "mode": "ro3emu", "server": "203.0.113.10", "serverName": "Example Realm",
              "links": [ { "label": "Website", "url": "https://example.com/" }, { "label": "Mail", "url": "mailto:gm@example.com" } ] }
            """);
        Assert.Equal("Example Realm", server.ServerName);
        Assert.Equal(["Website"], server.TitleLinks.Select(l => l.Label)); // only http(s) addresses open
        Assert.Empty(Load("""{ "mode": "ro3emu", "links": [] }""").TitleLinks);
    }

    [Fact]
    public void AnOperatorsLauncherShowsOnlyItsOwnLinks()
    {
        Assert.Empty(Load("""{ "repository": "https://patch.example.com/ro3/" }""").TitleLinks);
        var config = Load("""{ "repository": "https://patch.example.com/ro3/", "links": [ { "label": "Discord", "url": "https://discord.gg/example" } ] }""");
        Assert.Equal(["Discord"], config.TitleLinks.Select(l => l.Label));
    }

    private static LauncherConfig Load(string json)
    {
        var dir = Directory.CreateTempSubdirectory("ro3emu-launcher-");
        try
        {
            string file = Path.Combine(dir.FullName, "launcher.json");
            File.WriteAllText(file, json);
            return LauncherConfig.Load(file);
        }
        finally { dir.Delete(recursive: true); }
    }
}

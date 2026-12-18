using Ro3Emu.Launcher;

namespace Ro3Emu.Setup.Tests;

/// <summary>launcher.json's "server" in RO3Emu mode: the one server a launcher for that server's players joins.</summary>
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
    public void AnOperatorsServerIsOnlyPinged()
    {
        var config = Load("""{ "mode": "operator", "repository": "https://patch.example.com/ro3/", "server": "http://203.0.113.10:5380" }""");
        Assert.False(config.IsRo3EmuMode);
        Assert.Null(config.PlayServer);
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

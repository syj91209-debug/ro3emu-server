using System.Globalization;
using System.Text.Json;
using Romsg;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Micro;

namespace Ro3Emu.Tests;

/// <summary>
/// Board 2003 (enum_LeaderBoardType.SeasonPreHeatGuild): guilds ranked by what their current members donated in the
/// current cycle of the open pre-heat activity. Synthetic data plus an invented pre-heat activity 9902 open from 1000
/// on, a pre-heat activity 9903 that has not opened yet, and a guild prestige row 1030 capping guild boards at 2 rows.
/// </summary>
public sealed class RankPreheatGuildTests : IAsyncLifetime
{
    private const long OpenActivity = 9902, LaterActivity = 9903, Cycle = 1000, FarFuture = 4_102_444_800;
    private readonly string _gameData = Path.Combine(Path.GetTempPath(), "ro3emu-preheat-data-" + Guid.NewGuid().ToString("N"));
    private TestServer _server = null!;

    public async Task InitializeAsync()
    {
        foreach (string file in Directory.EnumerateFiles(SyntheticData.Dir, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(_gameData, Path.GetRelativePath(SyntheticData.Dir, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        Config("NewActivityConfig", new Dictionary<string, object>
        {
            ["9902"] = new { _iID = OpenActivity, _iActivityType = 2, _kStartTime = new[] { 1, Cycle }, _kEndTime = new[] { 1, FarFuture } },
            ["9903"] = new { _iID = LaterActivity, _iActivityType = 2, _kStartTime = new[] { 1, FarFuture } },
        });
        Config("LeaderBoardsConfig", new Dictionary<string, object> { ["1030"] = new { _iID = RankService.GuildPrestige, _iFullRankMax = 2 } });
        _server = await TestServer.StartSyntheticAsync(o => o.GameDataDir = _gameData);
    }

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        try { Directory.Delete(_gameData, true); } catch (IOException) { }
    }

    [Fact]
    public async Task GuildsRankByTheirMembersDonationsInTheOpenCycle()
    {
        long alice = Role("Alice"), bob = Role("Bob"), carol = Role("Carol"), dave = Role("Dave"), erin = Role("Erin"), frank = Role("Frank");
        long asters = Guild("Asters", alice, bob), blades = Guild("Blades", carol);
        Guild("Quiet", dave);
        Guild("Third", frank);
        Donate(OpenActivity, Cycle, area: 1, day: 10, alice, 2);
        Donate(OpenActivity, Cycle, area: 2, day: 11, bob, 3); // every area and day of the cycle counts
        Donate(OpenActivity, Cycle, area: 1, day: 10, carol, 7);
        Donate(OpenActivity, Cycle, area: 1, day: 12, frank, 1);
        Donate(OpenActivity, 500, area: 1, day: 3, dave, 9); // an earlier cycle
        Donate(LaterActivity, Cycle, area: 1, day: 3, dave, 9); // an activity that is not open
        Donate(OpenActivity, Cycle, area: 1, day: 10, erin, 4); // no guild

        _server.Service<RankService>().Invalidate();
        await using var reader = _server.NewBot();
        await reader.LoginAsync("preheatreader", "pw");
        var board = await reader.MicroPositionalAsync("RankService", "rangeUserRank", ["1:2003", 1, 3]);
        var rows = Rows(board);
        // Third (1 crystal) falls outside the 2 rows the prestige board's _iFullRankMax allows.
        Assert.Equal([blades, asters], [.. rows.Select(Id)]);
        Assert.Equal([7L * 50_000, 5L * 50_000], [.. rows.Select(r => Values(r)[0])]);
        var gve = LeaderBoardUserDada.Parser.ParseFrom((byte[])rows[0]["GameData"]!).GveData;
        Assert.Equal(("Blades", carol), (gve.GuildName, gve.GuildOwnerId));

        // A member's own query answers with the guild's row, as on the other guild boards.
        var mine = await reader.MicroPositionalAsync("RankService", "queryUserRank", ["1:2003", new object[] { bob.ToString(CultureInfo.InvariantCulture) }]);
        var row = Assert.Single(Rows(mine));
        Assert.Equal((asters, 2L), (Id(row), Convert.ToInt64(row["Rank"], CultureInfo.InvariantCulture)));
    }

    private void Config(string table, object rows) =>
        File.WriteAllText(Path.Combine(_gameData, "config", table + ".json"), JsonSerializer.Serialize(rows));

    private long Role(string name) => _server.Service<RoleStore>().Create("preheat" + name.ToLowerInvariant(), 1, "Pre" + name, 1, 1000, 1)!.Id;

    private long Guild(string name, long leader, params long[] members)
    {
        var guild = new GuildStore.State { Name = name };
        guild.Members[leader] = new GuildStore.Member { RoleId = leader, Name = name + "Lead", Official = 1, Career = 1000, Level = 20 };
        foreach (long member in members) guild.Members[member] = new GuildStore.Member { RoleId = member, Name = name + member, Career = 1000, Level = 20 };
        Assert.True(_server.Service<GuildStore>().Save(guild));
        return guild.Id;
    }

    private void Donate(long activity, long cycle, int area, long day, long role, long amount) =>
        FixtureSql.Execute(_server.Service<AccountStore>(), """
            INSERT INTO activity_pre_donation_area(activity_id,cycle_start,area,day,role_id,amount)
            VALUES($activity,$cycle,$area,$day,$role,$amount)
            """, ("$activity", activity), ("$cycle", cycle), ("$area", area), ("$day", day), ("$role", role), ("$amount", amount));

    private static List<Dictionary<object, object?>> Rows(Dictionary<object, object?> reply) =>
        [.. ((object?[])reply["RankList"]!).Cast<Dictionary<object, object?>>()];

    private static long Id(Dictionary<object, object?> row) => long.Parse((string)row["UserId"]!, CultureInfo.InvariantCulture);

    private static long[] Values(Dictionary<object, object?> row) =>
        [.. ((object?[])((Dictionary<object, object?>)row["Score"]!)["Values"]!).Select(Convert.ToInt64)];
}

using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Romsg;
using Ro3Emu.Bot;
using Ro3Emu.ClientHooks;
using Ro3Emu.Server;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Game;
using Ro3Emu.Server.Maps;

namespace Ro3Emu.Tests;

/// <summary>
/// The Christmas event 卡普拉的圣诞信 (ChristmasLettersService, docs/systems/christmas-letters.md; a fork addition, not original
/// behavior), played by a bot that says what the client hooks say. The town NPCs stand around the synthetic town's spawn
/// (150, 0, 186) and the merchant on the synthetic field's one spot (10, 0, 10).
/// </summary>
public sealed class ChristmasLettersTests : IAsyncLifetime
{
    private const long Field = 10112;
    private const int LastLetter = 6, FarX = 300, Gift = 3990001;
    private static readonly DateTimeOffset Noon = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly long FirstDay = new DateOnly(2026, 12, 25).DayNumber;

    private readonly FakeTimeProvider _clock = TestServer.CreateFakeClock(Noon);
    private TestServer? _server;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_server != null) await _server.DisposeAsync();
    }

    private ChristmasLettersService Event => _server!.Service<ChristmasLettersService>();
    private AccountStore Accounts => _server!.Service<AccountStore>();

    private async Task StartAsync(Action<ChristmasLettersOptions>? configure = null)
    {
        _server = await TestServer.StartSyntheticAsync(o =>
        {
            o.KafraPoints.Enabled = true;
            o.KafraPoints.DailyStipend = 0; // the ledger holds only the event's rows
            o.ChristmasLetters.Enabled = true;
            o.ChristmasLetters.Maps = [Field];
            o.ChristmasLetters.MeetingsNeeded = 1;
            o.ChristmasLetters.FinaleItem = Gift;
            configure?.Invoke(o.ChristmasLetters);
        }, _clock);
        Place();
    }

    private void Place() => Event.PlacesForTest =
    [
        At(150, 189), At(152, 189), At(146, 186), At(147, 184), At(149, 183), At(151, 183), At(153, 184), At(FarX, 186),
    ];

    private static ChristmasPlace At(float x, float z) => new(SyntheticData.Town, new(x, 0, z, 0));

    private static Task SayAsync(BotClient bot, string text) => bot.SendGameBytesAsync(ChristmasScript.MsgId, Encoding.UTF8.GetBytes(text));
    private static Task ReadAsync(BotClient bot, long dialogue) => SayAsync(bot, ChristmasScript.Read + dialogue);

    /// <summary>The next view change that brings <paramref name="npc"/>; its uid.</summary>
    private static async Task<long> SeenAsync(BotClient bot, int npc) =>
        (long)(await TestServer.NextAsync(bot, GameAoiSink.SyncAoiView, AoIViewChangeData.Parser, v => v.Bases.Any(b => b.EntityTemplateID == (ulong)npc)))
            .Bases.First(b => b.EntityTemplateID == (ulong)npc).Uuid;

    private static async Task<NpcInteractionRsp> TalkAsync(BotClient bot, long uid, int interaction = 1)
    {
        await bot.SendGameAsync(SceneService.NpcInteraction, new NpcInteractionReq { NpcUid = uid, InteractionId = interaction });
        return await TestServer.NextAsync(bot, SceneService.NpcInteraction, NpcInteractionRsp.Parser, r => r.Req.NpcUid == uid);
    }

    private static async Task OpensAsync(BotClient bot, long uid, long dialogue)
    {
        var reply = await TalkAsync(bot, uid);
        Assert.Equal((0, dialogue), (reply.Result, reply.Req.InteractionId));
    }

    private static async Task<string> MarqueeAsync(BotClient bot, string holds) => (await TestServer.NextAsync(bot, GmCommands.BroadcastNotify,
        BroadCastNotify.Parser, m => m.Content.Contains(holds, StringComparison.Ordinal))).Content;

    /// <summary>Moves the player and lets the server see it walk there.</summary>
    private async Task GoAsync(BotClient bot, float x, float z)
    {
        await _server!.GmAsync(bot, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"!jump {x} {z}"));
        await bot.WalkAsync(x, 0, z, stop: true);
    }

    /// <summary>Another map, loaded as the client loads it.</summary>
    private async Task WarpAsync(BotClient bot, long map, float x, float z)
    {
        await _server!.GmAsync(bot, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"!warp {map} {x} {z}"));
        await LoadAsync(bot, map);
    }

    private static async Task LoadAsync(BotClient bot, long map)
    {
        var change = await TestServer.NextAsync(bot, MsgId.SwitchSceneLine, SwitchSceneLineResp.Parser, s => (long)s.SceneEntry == map);
        await bot.SendGameAsync(MsgId.SceneLoaded, new SceneLoadedReq { SceneId = change.SceneEntry });
        Assert.Equal(0, (await TestServer.NextAsync(bot, MsgId.SceneLoaded, SceneLoadedResp.Parser)).Result);
    }

    private async Task<(string Key, long Points)[]> PaidAsync(string account)
    {
        var keys = await Accounts.ReadKafraKeysAsync(account, "kafra/xmas/2026/" + account + "/");
        var rows = (await Accounts.ReadKafraLedgerAsync(account, 50)).Where(r => r.Actor == "christmas").OrderBy(r => r.Id);
        return [.. keys.Select(k => k[(k.IndexOf(account, StringComparison.Ordinal) + account.Length + 1)..]).Zip(rows.Select(r => r.Delta))];
    }

    private async Task AcceptAsync(BotClient bot, long employee)
    {
        await OpensAsync(bot, employee, ChristmasScript.Opening);
        await ReadAsync(bot, ChristmasScript.Endings(ChristmasScript.Opening)[0]);
        await MarqueeAsync(bot, "收下了六封信");
    }

    [Fact]
    public void EveryConversationOfTheScriptLeadsSomewhereAndEnds()
    {
        var script = ChristmasScript.Build();
        var texts = new HashSet<long>();
        foreach (var (id, rows) in script)
        {
            Assert.InRange(id, 99_000_000, 99_999_999);
            Assert.InRange(rows.Length, 1, 99);
            Assert.False(rows[0].IsOption);
            for (int i = 0; i < rows.Length; i++)
            {
                Assert.True(texts.Add(ChristmasScript.TextId(id, i)));
                Assert.NotEmpty(rows[i].Text);
                if (rows[i].IsOption) Assert.True(script.ContainsKey(long.Parse(rows[i].Action[1], System.Globalization.CultureInfo.InvariantCulture)));
                else if (rows[i].Action.Length > 0) Assert.Equal((rows.Length - 1, ChristmasScript.Id(id)), (i, rows[i].Action[1]));
            }
        }
        Assert.InRange(texts.Max(), 99_400_000_000, 99_499_999_999);

        long[] endings = [ChristmasScript.Escort, .. new[] { ChristmasScript.Opening, ChristmasScript.Finale }
            .Concat(Enumerable.Range(1, ChristmasScript.Letters).Select(ChristmasScript.Letter))
            .Concat(Enumerable.Range(1, ChristmasScript.Encounters).Select(ChristmasScript.Encounter)).SelectMany(ChristmasScript.Endings)];
        Assert.Equal(endings.Order(), script.Where(d => d.Value.Any(r => !r.IsOption && r.Action.Length > 0)).Select(d => d.Key).Order());
        long[] shown = [ChristmasScript.MerchantAfter, ChristmasScript.MerchantMet, ChristmasScript.EmployeeMet,
            .. Enumerable.Range(1, ChristmasScript.Letters).SelectMany(n => new[] { ChristmasScript.LetterDone(n), ChristmasScript.LettersLeft(n) })];
        Assert.All(shown, id => Assert.True(script.ContainsKey(id)));
        Assert.Equal(ChristmasScript.Maps.Length, ChristmasScript.MapNames.Length);
    }

    [Theory]
    [InlineData(0, 0, "西南")]
    [InlineData(50, 50, "中央")]
    [InlineData(100, 100, "东北")]
    [InlineData(50, 100, "正北")]
    [InlineData(100, 50, "正东")]
    public void AMapHasNineDirections(float x, float z, string name) =>
        Assert.Equal(name, ChristmasScript.Directions[ChristmasScript.Direction(x, z, 0, 0, 100, 100)]);

    [Fact]
    public async Task TheStoryIsPlayedToItsEndAndEveryStepPaysOnce()
    {
        await StartAsync();
        await using var alice = await _server!.InWorldAsync("Alice");
        await SayAsync(alice, ChristmasScript.Hello);
        await SayAsync(alice, ChristmasScript.Hello); // the hooks repeat it
        var view = await TestServer.NextAsync(alice, GameAoiSink.SyncAoiView, AoIViewChangeData.Parser,
            v => v.Bases.Any(b => b.EntityTemplateID == ChristmasScript.Employee));
        var npcs = view.Bases.ToDictionary(b => (int)b.EntityTemplateID, b => (long)b.Uuid);
        Assert.Equal([ChristmasScript.Employee, .. ChristmasScript.Recipients[..5]], npcs.Keys); // the sixth stands too far away
        long employee = npcs[ChristmasScript.Employee], first = npcs[ChristmasScript.Recipients[0]];

        Assert.Equal(1, (await TalkAsync(alice, first)).Req.InteractionId); // no letter taken: the NPC's own conversation
        await AcceptAsync(alice, employee);
        await ReadAsync(alice, ChristmasScript.Endings(ChristmasScript.Letter(1))[0]); // nothing is open with the recipient
        for (int letter = 1; letter < LastLetter; letter++)
        {
            long uid = npcs[ChristmasScript.Recipients[letter - 1]];
            await OpensAsync(alice, uid, ChristmasScript.Letter(letter));
            long ending = ChristmasScript.Endings(ChristmasScript.Letter(letter))[letter % 2];
            await ReadAsync(alice, ending);
            await ReadAsync(alice, ending);
            await MarqueeAsync(alice, "获得 700 卡普拉点数");
            await OpensAsync(alice, uid, ChristmasScript.LetterDone(letter));
        }
        Assert.Equal(Enumerable.Range(1, 5).Select(n => ($"letter/{n}", 700L)), await PaidAsync("alice"));

        await GoAsync(alice, FarX, 184);
        long child = await SeenAsync(alice, ChristmasScript.Child);
        Assert.Equal(ErrorCodes.NpcMissing, (await TalkAsync(alice, employee)).Result); // out of sight
        await OpensAsync(alice, child, ChristmasScript.Letter(LastLetter));
        await ReadAsync(alice, ChristmasScript.Endings(ChristmasScript.Letter(LastLetter))[0]);
        await MarqueeAsync(alice, "六封信都送到了！再在野外找到礼物商人 1 天");

        await WarpAsync(alice, Field, 12, 10);
        long merchant = await SeenAsync(alice, ChristmasScript.Merchant);
        await OpensAsync(alice, merchant, ChristmasScript.Encounter(1));
        await ReadAsync(alice, ChristmasScript.Endings(ChristmasScript.Encounter(1))[1]);
        await MarqueeAsync(alice, "获得 1200 卡普拉点数！六封信都送到了！请回普隆德拉");
        await OpensAsync(alice, merchant, ChristmasScript.MerchantMet);

        await WarpAsync(alice, SyntheticData.Town, 150, 186);
        long atTheEnd = await SeenAsync(alice, ChristmasScript.Merchant);
        Assert.NotEqual(merchant, atTheEnd);
        await OpensAsync(alice, atTheEnd, ChristmasScript.Finale);
        long end = ChristmasScript.Endings(ChristmasScript.Finale)[0];
        await ReadAsync(alice, end);
        await ReadAsync(alice, end);
        await MarqueeAsync(alice, "获得 3000 卡普拉点数");
        await OpensAsync(alice, atTheEnd, ChristmasScript.MerchantAfter);
        await OpensAsync(alice, employee, ChristmasScript.EmployeeMet);

        (string, long)[] all = [.. Enumerable.Range(1, LastLetter).Select(n => ($"letter/{n}", 700L)), ($"day/{FirstDay}", 1200L), ("finale", 3000L)];
        Assert.Equal(all, await PaidAsync("alice"));
        var role = Assert.Single(await _server.Service<RoleStore>().ForAccountAsync("alice"));
        var box = JsonSerializer.Deserialize<MailService.Mailbox>(_server.Service<RoleStore>().LoadMailbox(role.Id)!)!;
        var letterSent = Assert.Single(box.Letters, l => l.DeliveryKey == "kafra/xmas/2026/alice/finale");
        Assert.Equal([new MailService.Attachment(Gift, 1)], letterSent.Attachments);
    }

    [Fact]
    public async Task ProgressAndTheMerchantsPlaceOutliveARestartAndHeIsMetOnceADay()
    {
        await StartAsync();
        await using (var alice = await _server!.InWorldAsync("Alice"))
        {
            await SayAsync(alice, ChristmasScript.Hello);
            await AcceptAsync(alice, await SeenAsync(alice, ChristmasScript.Employee));
            await WarpAsync(alice, Field, 12, 10);
            long merchant = await SeenAsync(alice, ChristmasScript.Merchant);
            await OpensAsync(alice, merchant, ChristmasScript.Encounter(1));
            await ReadAsync(alice, ChristmasScript.Endings(ChristmasScript.Encounter(1))[0]);
            await MarqueeAsync(alice, "获得 1200 卡普拉点数");
        }

        await _server.RestartAsync();
        Place();
        await using (var again = await _server.InWorldAsync("Alice", create: false))
        {
            await SayAsync(again, ChristmasScript.Hello);
            await OpensAsync(again, await SeenAsync(again, ChristmasScript.Merchant), ChristmasScript.MerchantMet);
        }

        _clock.Advance(TimeSpan.FromDays(1));
        await _server.RestartAsync();
        Place();
        await using var next = await _server.InWorldAsync("Alice", create: false);
        await SayAsync(next, ChristmasScript.Hello);
        await OpensAsync(next, await SeenAsync(next, ChristmasScript.Merchant), ChristmasScript.Encounter(2));
        Assert.Equal(($"day/{FirstDay}", 1200L), Assert.Single(await PaidAsync("alice")));
    }

    [Fact]
    public async Task TheEmployeeTellsWhereTheMerchantIsAndTakesThePlayerThereAtNight()
    {
        _clock.Advance(TimeSpan.FromHours(9)); // 21:00
        await StartAsync();
        await using var alice = await _server!.InWorldAsync("Alice");
        await SayAsync(alice, ChristmasScript.Hello);
        long employee = await SeenAsync(alice, ChristmasScript.Employee);
        await AcceptAsync(alice, employee);
        int map = Array.IndexOf(ChristmasScript.Maps, Field), middle = Array.IndexOf(ChristmasScript.Directions, "中央");
        await OpensAsync(alice, employee, ChristmasScript.Clue(map, middle, evening: true));
        await OpensAsync(alice, employee, ChristmasScript.LettersLeft(LastLetter));
        await ReadAsync(alice, ChristmasScript.Escort); // the open conversation makes no such offer
        await OpensAsync(alice, employee, ChristmasScript.Clue(map, middle, evening: true));
        await ReadAsync(alice, ChristmasScript.Escort);
        await LoadAsync(alice, Field);
        await SeenAsync(alice, ChristmasScript.Merchant);
    }

    [Fact]
    public async Task TheEventIsShownOnlyToAClientThatSaysHelloAndOnItsDays()
    {
        await StartAsync(o => (o.From, o.Until) = ("2026-12-26", "2026-12-27"));
        await using var alice = await _server!.InWorldAsync("Alice");
        await SayAsync(alice, ChristmasScript.Hello);
        await alice.HeartbeatAsync();
        await GoAsync(alice, 151, 186);
        await alice.HeartbeatAsync();
        Assert.DoesNotContain(alice.Inbox.Snapshot(), e => e.IsGame(GameAoiSink.SyncAoiView)
            && AoIViewChangeData.Parser.ParseFrom(e.Body).Bases.Any(b => b.EntityTemplateID == ChristmasScript.Employee));

        // A GM plays it ahead of time, for nothing.
        await _server.GmAsync(alice, "!xmas preview");
        long employee = await SeenAsync(alice, ChristmasScript.Employee);
        await _server.GmAsync(alice, "!xmas set 6 3");
        await OpensAsync(alice, employee, ChristmasScript.Finale);
        await ReadAsync(alice, ChristmasScript.Endings(ChristmasScript.Finale)[1]);
        await MarqueeAsync(alice, "预览，不发点数");
        Assert.Empty(await PaidAsync("alice"));
        await _server.GmAsync(alice, "!xmas preview off");
        await TestServer.NextAsync(alice, GameAoiSink.SyncAoiView, AoIViewChangeData.Parser, v => v.LeaveAoi.Contains((ulong)employee));
        Assert.Equal(ErrorCodes.ActivityClosed, (await TalkAsync(alice, employee)).Result);
    }

    [Fact]
    public void ABadOptionRefusesTheStart()
    {
        new ChristmasLettersOptions().Validate();
        Action<ChristmasLettersOptions>[] bad =
        [
            o => o.From = "Christmas", o => o.Until = "2026-12-24", o => o.LetterPoints = 0, o => o.MeetingsNeeded = 9,
            o => o.EscortHour = 5, o => o.Maps = [10100], o => o.FinaleItem = -1,
        ];
        foreach (var change in bad)
        {
            var options = new ChristmasLettersOptions();
            change(options);
            Assert.Throws<ArgumentOutOfRangeException>(options.Validate);
        }
    }
}

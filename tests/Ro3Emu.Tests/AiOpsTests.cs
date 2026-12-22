using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Romsg;
using Ro3Emu.Bot;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Game;
using Ro3Emu.Server.Game.AiOps;
using Ro3Emu.Server.Micro;
using Tencent.IM;

namespace Ro3Emu.Tests;

/// <summary>
/// The AI operator's persona and channel (Game/AiOps, docs/systems/ai-ops.md; a fork addition, not original behavior):
/// every role befriends the persona at login, whispers to it wait in its inbox until acknowledged, its replies are
/// whispers, and its grants are mail delivered once per key within the configured caps.
/// </summary>
public sealed class AiOpsTests
{
    private const int Potion = 1000000;
    private const int FriendChatCondition = 9450, FriendChatLevel = 12; // invented: FriendChat opens at base level 12
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task EveryRoleBefriendsThePersonaAtLogin()
    {
        await using var host = await StartAsync();
        long persona = await PersonaAsync(host);
        await using var player = await host.InWorldAsync("Seeker");
        long role = (long)player.Self!.Uuid;
        await EventuallyAsync(async () => (await FriendsAsync(host, role)).Contains(persona));
        Assert.Contains(role, await FriendsAsync(host, persona));
        // Friends already: nothing to link.
        Assert.False(await host.Service<GameLoop>().InvokeAsync(() => host.Service<AiPersona>().BefriendAsync(role)));
        var made = Assert.Single(await host.Service<RoleStore>().ForAccountAsync(AiPersona.Account));
        Assert.Equal((AiPersona.Sex, "卡普拉·米娅"), (made.Sex, made.Name));
    }

    [Fact]
    public async Task ThePersonaIsShownOnlineThoughNobodyPlaysIt()
    {
        await using var host = await StartAsync();
        long persona = await PersonaAsync(host);
        await using var player = await host.InWorldAsync("Watcher");
        var entry = (Dictionary<object, object?>)((object?[])(await player.GetRoleAttributesAsync(persona))["Results"]!).Single()!;
        var fields = (Dictionary<object, object?>)entry["Data"]!;
        Assert.True(Convert.ToBoolean(fields["Online"], CultureInfo.InvariantCulture));
        Assert.Equal(-1, Convert.ToInt64(fields["OfflineTime"], CultureInfo.InvariantCulture));
        Assert.Equal(-1, RoleAdditionBaseInfo.Parser.ParseFrom((byte[])fields["Base"]!).Offlinetime);
    }

    [Fact]
    public async Task AWhisperWaitsInTheInboxUntilAckedAndTheReplyReachesThePlayer()
    {
        await using var host = await StartAsync();
        long persona = await PersonaAsync(host);
        await using var player = await host.InWorldAsync("Asker");
        long role = (long)player.Self!.Uuid;
        await player.SendChatAsync(persona.ToString(CultureInfo.InvariantCulture), 1, "where is the smith?");
        await player.Inbox.WaitAsync(e => SendResult(e) == true, Wait);

        using var ops = Operator.Client(host.Http);
        var line = Assert.Single((await ops.GetFromJsonAsync<AiOpsEndpoints.InboxLine[]>("/ro3emu/ai/inbox"))!);
        Assert.Equal((role, "Asker", "where is the smith?"), (line.Role, line.Name, line.Text));
        using (var plain = new HttpClient())
            Assert.Equal(HttpStatusCode.NotFound, (await plain.GetAsync(host.Http + "/ro3emu/ai/inbox")).StatusCode);

        var reply = await ops.PostAsync($"/ro3emu/ai/reply?role={role}", new StringContent("South of the fountain."));
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        Assert.True((await reply.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pushed").GetBoolean());
        var pushed = await player.Inbox.WaitAsync(e => Line(e, "South of the fountain."), Wait);
        Assert.Equal(persona.ToString(CultureInfo.InvariantCulture),
            NotifyNewTextChatMessage.Parser.ParseFrom(pushed.Body.AsSpan(8)).Msg.SenderId);

        Assert.Equal(HttpStatusCode.OK, (await ops.PostAsJsonAsync("/ro3emu/ai/ack", new { ids = new[] { line.Id } })).StatusCode);
        Assert.Empty((await ops.GetFromJsonAsync<AiOpsEndpoints.InboxLine[]>("/ro3emu/ai/inbox"))!);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await ops.PostAsync($"/ro3emu/ai/reply?role={role}", new StringContent(new string('x', 501)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ops.PostAsync("/ro3emu/ai/reply?role=987654321", new StringContent("hi"))).StatusCode);
    }

    [Fact]
    public async Task AGrantIsMailedOncePerKeyWithinTheCaps()
    {
        await using var host = await StartAsync();
        await PersonaAsync(host);
        long role;
        await using (var player = await host.InWorldAsync("Winner")) role = (long)player.Self!.Uuid;
        using var ops = Operator.Client(host.Http);
        Task<HttpResponseMessage> GrantAsync(string key, int count, int entry = Potion) => ops.PostAsJsonAsync("/ro3emu/ai/mail",
            new { role, key, title = "Thanks", content = "For the report.", items = new[] { new { entry, count } } });

        var first = await GrantAsync("bug-1", 3);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var again = await GrantAsync("bug-1", 3); // a retry of the same grant
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(await LetterIdAsync(first), await LetterIdAsync(again));
        var letter = Assert.Single(Letters(host, role));
        Assert.Equal([new MailService.Attachment(Potion, 3)], letter.Attachments);

        Assert.Equal(HttpStatusCode.Conflict, (await GrantAsync("bug-1", 4)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await GrantAsync("bug-2", 1000)).StatusCode); // over MaxItemCount
        Assert.Equal(HttpStatusCode.BadRequest, (await GrantAsync("bug-3", 1, entry: 424242)).StatusCode); // no such item
        Assert.Single(Letters(host, role));
    }

    [Fact]
    public async Task APointsGrantLandsOncePerKeyAndOnlyGives()
    {
        await using var host = await SyntheticHost.StartAsync(o => { o.AiOps.Enabled = true; o.KafraPoints.Enabled = true; });
        await PersonaAsync(host);
        string account = "aipoints" + Guid.NewGuid().ToString("N")[..8];
        Assert.Equal(AccountStore.Registration.Created, await host.Service<AccountStore>().RegisterAsync(account, "secret-pw"));
        long role = host.Service<RoleStore>().Create(account, 1, "Pointed", 1, 1000, 1)!.Id;
        using var ops = Operator.Client(host.Http);
        Task<HttpResponseMessage> GrantAsync(string key, long amount) =>
            ops.PostAsJsonAsync("/ro3emu/ai/points", new { role, key, amount, note = "bug report" });
        long daily = host.Service<KafraPointsService>().DailyStipend;

        var first = await (await GrantAsync("report-1", 500)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(first.GetProperty("applied").GetBoolean());
        Assert.Equal(daily + 500, first.GetProperty("balance").GetInt64());
        var again = await (await GrantAsync("report-1", 500)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(again.GetProperty("applied").GetBoolean());
        Assert.Equal(daily + 500, again.GetProperty("balance").GetInt64());

        Assert.Equal(HttpStatusCode.BadRequest, (await GrantAsync("report-2", -5)).StatusCode); // the operator only gives
        Assert.Equal(HttpStatusCode.BadRequest, (await GrantAsync("", 5)).StatusCode);
        var read = await ops.GetFromJsonAsync<JsonElement>($"/ro3emu/ai/points?role={role}");
        Assert.Equal((account, daily + 500, true),
            (read.GetProperty("account").GetString(), read.GetProperty("balance").GetInt64(), read.GetProperty("enabled").GetBoolean()));
    }

    [Fact]
    public async Task TheOperatorReadsARoleAndTakesFromItsBagAllOrNothingOncePerKey()
    {
        await using var host = await StartAsync();
        await PersonaAsync(host);
        using var ops = Operator.Client(host.Http);
        long role;
        await using (var player = await host.InWorldAsync("Trader"))
        {
            role = (long)player.Self!.Uuid;
            (await ops.PostAsync("/ro3emu/gm?account=trader", new StringContent($"!item {Potion} 10"))).EnsureSuccessStatusCode();
            var view = (await ops.GetFromJsonAsync<AiOpsEndpoints.RoleView>($"/ro3emu/ai/role?role={role}&items={Potion}"))!;
            long held = view.Items![$"{Potion}"];
            Assert.True(view.Online && held >= 10);
            long levelExp = host.Service<CharacterService>().BaseExpNeed(view.Level);
            Assert.Equal((levelExp, levelExp * 70 / 100), (view.LevelExp, view.MaxExp));
            Task<HttpResponseMessage> TakeAsync(string key, long count, int entry = Potion) =>
                ops.PostAsJsonAsync("/ro3emu/ai/take", new { role, key, items = new[] { new { entry, count } } });

            var tooMany = (await (await TakeAsync("trade-1", held + 1)).Content.ReadFromJsonAsync<AiOpsEndpoints.TakeResult>())!;
            Assert.Equal((false, "short", held), (tooMany.Taken, tooMany.Reason, tooMany.Held![$"{Potion}"]));
            Assert.True((await (await TakeAsync("trade-2", 4)).Content.ReadFromJsonAsync<AiOpsEndpoints.TakeResult>())!.Taken);
            Assert.Equal(HttpStatusCode.Conflict, (await TakeAsync("trade-2", 4)).StatusCode); // once per key
            Assert.Equal(HttpStatusCode.BadRequest, (await TakeAsync("trade-3", 1, entry: ItemId.BaseExp)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await TakeAsync("trade-4", 1, entry: 424242)).StatusCode);
            view = (await ops.GetFromJsonAsync<AiOpsEndpoints.RoleView>($"/ro3emu/ai/role?role={role}&items={Potion}"))!;
            Assert.Equal(held - 4, view.Items![$"{Potion}"]);
        }
        await EventuallyAsync(async () => !(await ops.GetFromJsonAsync<AiOpsEndpoints.RoleView>($"/ro3emu/ai/role?role={role}"))!.Online);
        var offline = (await (await ops.PostAsJsonAsync("/ro3emu/ai/take",
            new { role, key = "trade-5", items = new[] { new { entry = Potion, count = 1 } } }))
            .Content.ReadFromJsonAsync<AiOpsEndpoints.TakeResult>())!;
        Assert.Equal((false, "offline"), (offline.Taken, offline.Reason));
        Assert.Null((await ops.GetFromJsonAsync<AiOpsEndpoints.RoleView>($"/ro3emu/ai/role?role={role}&items={Potion}"))!.Items);
    }

    [Fact]
    public async Task ABaseExpGrantIsCappedAtItsShareOfTheRolesLevel()
    {
        await using var host = await StartAsync();
        await PersonaAsync(host);
        long role;
        await using (var player = await host.InWorldAsync("Learner")) role = (long)player.Self!.Uuid;
        using var ops = Operator.Client(host.Http);
        int level = (await host.Service<RoleStore>().GetAsync(role))!.Level;
        int cap = (int)(host.Service<CharacterService>().BaseExpNeed(level) * 70 / 100);
        Assert.True(cap > 0);
        Task<HttpResponseMessage> GrantAsync(string key, int count) => ops.PostAsJsonAsync("/ro3emu/ai/mail",
            new { role, key, title = "Lesson", content = "", items = new[] { new { entry = ItemId.BaseExp, count } } });

        Assert.Equal(HttpStatusCode.BadRequest, (await GrantAsync("exp-1", cap + 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GrantAsync("exp-2", cap)).StatusCode);
        Assert.Equal([new MailService.Attachment(ItemId.BaseExp, cap)], Assert.Single(Letters(host, role)).Attachments);
    }

    [Fact]
    public async Task ThePersonaStandsAtTheLevelThatLetsPlayersWhisperIt()
    {
        string root = CopyOfSyntheticData();
        try
        {
            await using var host = await SyntheticHost.StartAsync(o => { o.AiOps.Enabled = true; o.GameDataDir = root; });
            long persona = await PersonaAsync(host);
            Assert.Equal(1, await PublicLevelAsync(host, persona)); // no FriendChat row: the client asks for no level

            // FriendChat now opens at a base level: the next start raises the persona that exists to it.
            AddRow(root, "FunctionConfig", AiPersona.FriendChatFunction,
                new { _iID = AiPersona.FriendChatFunction, _kOpenCondition = FriendChatCondition });
            AddRow(root, "LC_ConditionList", FriendChatCondition,
                new { m_eType = 1, m_kSubConditionList = new[] { new { m_eType = 3, m_kData = new[] { 1002, FriendChatLevel } } } });
            await host.RestartAsync();
            Assert.Equal(persona, await PersonaAsync(host));
            Assert.Equal(FriendChatLevel, await PublicLevelAsync(host, persona));
            Assert.Equal(FriendChatLevel, Assert.Single(await host.Service<RoleStore>().ForAccountAsync(AiPersona.Account)).Level);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task APersonaMadeEarlierBecomesTheFemaleNamedOneAtTheNextStart()
    {
        bool enabled = false;
        string name = "卡普拉·米娅";
        await using var host = await SyntheticHost.StartAsync(o => { o.AiOps.Enabled = enabled; o.AiOps.PersonaName = name; });
        Assert.True(await host.Service<AccountStore>().EnsureBotAccountAsync(AiPersona.Account));
        var old = await host.Service<RoleStore>().CreateAsync(AiPersona.Account, 1, "AI助手", 1, 1000, 0, 0, 0, 0, 0, 0);
        Assert.NotNull(await host.Service<RoleStore>().CreateAsync("player-mia", 1, name, 1, 1000, 0, 0, 0, 0, 0, 0));

        // The name is a player's: the persona keeps its own, but is female from now on.
        enabled = true;
        await host.RestartAsync();
        Assert.Equal(old!.Id, await PersonaAsync(host));
        var persona = Assert.Single(await host.Service<RoleStore>().ForAccountAsync(AiPersona.Account));
        Assert.Equal((AiPersona.Sex, "AI助手"), (persona.Sex, persona.Name));

        name = "卡普拉米娅";
        await host.RestartAsync();
        Assert.Equal(old.Id, await PersonaAsync(host));
        Assert.Equal(name, Assert.Single(await host.Service<RoleStore>().ForAccountAsync(AiPersona.Account)).Name);
    }

    [Fact]
    public async Task WhileOffThereIsNoPersonaAndNoChannel()
    {
        await using var host = await SyntheticHost.StartAsync();
        using var ops = Operator.Client(host.Http);
        Assert.Equal(HttpStatusCode.NotFound, (await ops.GetAsync("/ro3emu/ai/inbox")).StatusCode);
        foreach (string path in new[] { "/ro3emu/ai/ack", "/ro3emu/ai/reply?role=1", "/ro3emu/ai/mail" })
            Assert.Equal(HttpStatusCode.NotFound, (await ops.PostAsync(path, new StringContent("{}"))).StatusCode);
        Assert.Equal(0, host.Service<AiPersona>().RoleId);
        Assert.Empty(await host.Service<RoleStore>().ForAccountAsync(AiPersona.Account));
    }

    private static Task<SyntheticHost> StartAsync() => SyntheticHost.StartAsync(o => o.AiOps.Enabled = true);

    private static async Task<long> PersonaAsync(SyntheticHost host)
    {
        var persona = host.Service<AiPersona>();
        await persona.Ready.WaitAsync(Wait);
        Assert.NotEqual(0, persona.RoleId);
        return persona.RoleId;
    }

    /// <summary>The level a friend's client is sent for an offline role: its profile's (UserDataService's public Level).</summary>
    private static Task<int> PublicLevelAsync(SyntheticHost host, long role) => host.Service<GameLoop>().InvokeAsync(async () =>
    {
        var cache = host.Service<SocialOwnerCache>();
        return (await cache.LoadProfilesAsync([role], await cache.GuildStampsAsync([role])))[role]!.Role.Level;
    });

    private static string CopyOfSyntheticData()
    {
        string root = Path.Combine(Path.GetTempPath(), "ro3emu-aiops-" + Guid.NewGuid().ToString("N"));
        foreach (string file in Directory.EnumerateFiles(SyntheticData.Dir, "*", SearchOption.AllDirectories))
        {
            string dest = Path.Combine(root, Path.GetRelativePath(SyntheticData.Dir, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
        }
        return root;
    }

    /// <summary>Adds a row to a table of the copy, creating the table when the synthetic set has none.</summary>
    private static void AddRow(string root, string table, int id, object row)
    {
        string path = Path.Combine(root, "config", table + ".json");
        var rows = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : [];
        rows[id.ToString(CultureInfo.InvariantCulture)] = JsonSerializer.SerializeToNode(row);
        File.WriteAllText(path, rows.ToJsonString());
    }

    private static Task<long[]> FriendsAsync(SyntheticHost host, long role) => host.Service<GameLoop>().InvokeAsync(async () =>
        (await host.Service<SocialOwnerCache>().LoadSocialAsync([role]))[role]!.Friends);

    /// <summary>Each check is a loop round trip, so the posted link runs between them.</summary>
    private static async Task EventuallyAsync(Func<Task<bool>> condition)
    {
        for (var end = DateTime.UtcNow + Wait; !await condition(); await Task.Yield())
            Assert.True(DateTime.UtcNow < end, "condition not reached");
    }

    private static List<MailService.Letter> Letters(SyntheticHost host, long role) =>
        JsonSerializer.Deserialize<MailService.Mailbox>(host.Service<RoleStore>().LoadMailbox(role) ?? "{}"u8.ToArray())!.Letters;

    private static async Task<string> LetterIdAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

    private static bool Line(BotEvent e, string text) => e.IsGame(ChatService.TunnelDown) && e.Body.Length >= 8
        && BitConverter.ToUInt32(e.Body, 0) == 4 && NotifyNewTextChatMessage.Parser.ParseFrom(e.Body.AsSpan(8)).Msg.Content == text;

    private static bool? SendResult(BotEvent e) => e.IsGame(ChatService.TunnelDown) && e.Body.Length >= 8 && BitConverter.ToUInt32(e.Body, 0) == 3
        ? SendTextChatMessageResponse.Parser.ParseFrom(e.Body.AsSpan(8)).ChatResult : null;
}

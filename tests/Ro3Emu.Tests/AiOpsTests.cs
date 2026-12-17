using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
        Assert.Single(await host.Service<RoleStore>().ForAccountAsync(AiPersona.Account));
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

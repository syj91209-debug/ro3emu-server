using Ro3Emu.Bot;
using Ro3Emu.Server.Game;
using Tencent.IM;

namespace Ro3Emu.Tests;

/// <summary>
/// A group channel's lines reach a joiner through the client's own history request (ChatService.HistoryReply), which
/// replaces the channel's lines, and are never pushed again as new ones on a join, a rejoin or a login.
/// </summary>
public sealed class ChatHistoryTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private const string World = "@TGS#_1_1";

    [Fact]
    public async Task AJoinerReadsTheChannelFromItsHistoryRequestAndNoLineIsPushedAgain()
    {
        await using var host = await SyntheticHost.StartAsync();
        await using var writer = await host.InWorldAsync("Writer");
        await using var early = await host.InWorldAsync("Early");
        foreach (var bot in new[] { writer, early }) await bot.JoinChatAsync(World);
        await writer.SendChatAsync(World, 2, "one");
        await early.Inbox.WaitAsync(e => Line(e, "one"), Wait);
        await writer.SendChatAsync(World, 2, "two");
        await early.Inbox.WaitAsync(e => Line(e, "two"), Wait);

        await using var late = await host.InWorldAsync("Late");
        Assert.Empty((await late.ChatHistoryAsync(World, 2, 10)).MsgList); // not a member yet
        await late.JoinChatAsync(World);
        await late.JoinChatAsync(World);
        Assert.Equal(["one", "two"], (await late.ChatHistoryAsync(World, 2, 10)).MsgList.Select(m => m.Content));
        Assert.Equal(["two"], (await late.ChatHistoryAsync(World, 2, 1)).MsgList.Select(m => m.Content));
        Assert.DoesNotContain(late.Inbox.Snapshot(), e => Line(e, "one") || Line(e, "two"));
    }

    private static bool Line(BotEvent e, string text) => e.IsGame(ChatService.TunnelDown) && e.Body.Length >= 8
        && BitConverter.ToUInt32(e.Body, 0) == 4 && NotifyNewTextChatMessage.Parser.ParseFrom(e.Body.AsSpan(8)).Msg.Content == text;
}

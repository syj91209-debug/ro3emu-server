using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Google.Protobuf;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Romsg;
using Ro3Emu.Bot;
using Ro3Emu.ClientHooks;
using Ro3Emu.Server;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Game;
using Ro3Emu.Server.Http;
using Outcome = Ro3Emu.Server.Game.CustomAvatarOutcome;

namespace Ro3Emu.Tests;

/// <summary>
/// Custom avatars (CustomAvatarService, docs/systems/custom-avatars.md; a fork addition and owner decision of
/// 2026-12-21): an account keeps up to three named pictures of its own, a role wears one of them or an earned monster head,
/// chosen on the panel or in game, nobody reviews it, every patched client hears of it at once, and the launcher's
/// library lists the pictures worn.
/// </summary>
public sealed class CustomAvatarTests
{
    // Synthetic NPCConfig: 16320099 is the Codex monster (with a head), 16320002 has a head but is no Codex monster,
    // 16320001 has no head.
    private const int Codex = 16320099, Headed = 16320002, Headless = 16320001;
    private const string Password = "secret-pw";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private readonly FakeTimeProvider _clock = TestServer.CreateFakeClock(new DateTimeOffset(2026, 12, 21, 4, 0, 0, TimeSpan.Zero));

    private Task<SyntheticHost> StartAsync(Action<CustomAvatarOptions>? configure = null) => SyntheticHost.StartAsync(o =>
    {
        o.CustomAvatars.Enabled = true;
        configure?.Invoke(o.CustomAvatars);
    }, _clock);

    private static async Task<(string Account, long Role)> PlayerAsync(SyntheticHost host, string name)
    {
        string account = name.ToLowerInvariant();
        Assert.Equal(AccountStore.Registration.Created, await host.Service<AccountStore>().RegisterAsync(account, Password));
        var role = await host.Service<RoleStore>().CreateAsync(account, 1, name, 1, 1000, 1, SyntheticData.Town, 0, 0, 0, 0);
        return (account, Assert.IsType<Role>(role).Id);
    }

    private static long Id(byte shade = 0) => AvatarProtocol.Id(AvatarPng.Make(shade: shade));

    private const int Slot1 = AvatarProtocol.SlotEntry + 1, Monster = AvatarProtocol.MonsterEntry + Codex;
    // Synthetic SocialOutfitConfig: 100902 is a head of the client's own every role owns.
    private const int OwnHead = 100902;

    [Fact]
    public async Task AnUploadFillsASlotARoleWearsAndTheLauncherListsIt()
    {
        await using var host = await StartAsync();
        var avatars = host.Service<CustomAvatarService>();
        var (account, role) = await PlayerAsync(host, "Painter");
        Assert.Equal(Outcome.Done, await avatars.UploadAsync(account, 1, AvatarPng.Make(extra: "tEXt"), "Cat"));
        long id = Id();
        Assert.Equal([new CustomAvatarSlot(account, 1, id, "Cat")], avatars.SlotsOf(account));
        Assert.Null(avatars.StoredChoiceOf(role));
        using var http = new HttpClient { BaseAddress = new Uri(host.Http) };
        Assert.Empty(await LibraryAsync(http)); // kept, but nobody wears it

        Assert.Equal(Outcome.Done, await avatars.ChooseAsync(account, role, 1, 0));
        Assert.Equal(new CustomAvatarChoice(role, account, 1, 0), avatars.StoredChoiceOf(role));
        Assert.Equal([AvatarProtocol.FileName(id)], await LibraryAsync(http));
        var file = await http.GetAsync($"{CustomAvatarEndpoints.ListPath}/{AvatarProtocol.FileName(id)}");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal(AvatarPng.Make(), await file.Content.ReadAsByteArrayAsync()); // kept without its text chunk
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"{CustomAvatarEndpoints.ListPath}/{AvatarProtocol.FileName(id + 1)}")).StatusCode);

        Assert.Equal(Outcome.Done, await avatars.ChooseAsync(account, role, 0, 0));
        Assert.Empty(await LibraryAsync(http));
        Assert.Single(avatars.SlotsOf(account));
        Assert.Equal(Outcome.Done, await avatars.ChooseAsync(account, role, 1, 0));

        await host.RestartAsync();
        avatars = host.Service<CustomAvatarService>();
        Assert.Equal(new CustomAvatarChoice(role, account, 1, 0), avatars.StoredChoiceOf(role));
        Assert.Equal("Cat", Assert.Single(avatars.SlotsOf(account)).Name);
    }

    private static async Task<string[]> LibraryAsync(HttpClient http) =>
        [.. (await http.GetFromJsonAsync<JsonElement>(CustomAvatarEndpoints.ListPath)).GetProperty("pictures").EnumerateArray().Select(p => p.GetString() ?? "")];

    [Fact]
    public async Task EachAccountKeepsThreeNamedSlotsOfItsOwn()
    {
        await using var host = await StartAsync();
        var avatars = host.Service<CustomAvatarService>();
        var (account, role) = await PlayerAsync(host, "Owner");
        var (stranger, other) = await PlayerAsync(host, "Stranger");
        Assert.Equal(Outcome.NoSuchSlot, await avatars.UploadAsync(account, 0, AvatarPng.Make()));
        Assert.Equal(Outcome.NoSuchSlot, await avatars.UploadAsync(account, AvatarProtocol.Slots + 1, AvatarPng.Make()));
        Assert.Equal(Outcome.BadPicture, await avatars.UploadAsync(account, 1, AvatarPng.Make(size: 64)));
        Assert.Equal(Outcome.BadName, await avatars.UploadAsync(account, 1, AvatarPng.Make(), new string('x', CustomAvatarService.MaxNameLength + 1)));
        for (int slot = 1; slot <= AvatarProtocol.Slots; slot++)
            Assert.Equal(Outcome.Done, await avatars.UploadAsync(account, slot, AvatarPng.Make(shade: (byte)slot)));
        Assert.Equal(Outcome.Done, await avatars.RenameAsync(account, 2, " 小猫 "));
        Assert.Equal(["", "小猫", ""], avatars.SlotsOf(account).Select(s => s.Name));
        Assert.Equal(Outcome.Done, await avatars.RenameAsync(account, 2, ""));
        Assert.Equal(Outcome.NoSuchSlot, await avatars.RenameAsync(stranger, 2, "Mine"));

        // The same picture in another account's slot is that account's own.
        Assert.Equal(Outcome.Done, await avatars.UploadAsync(stranger, 1, AvatarPng.Make(shade: 1)));
        Assert.Equal(Outcome.NotYourRole, await avatars.ChooseAsync(account, other, 1, 0));
        Assert.Equal(Outcome.NoSuchSlot, await avatars.ChooseAsync(stranger, other, 2, 0));
        Assert.Equal(Outcome.Done, await avatars.ChooseAsync(stranger, other, 1, 0));
        Assert.Equal(Outcome.Done, await avatars.DeleteAsync(account, 1));
        Assert.Equal(Outcome.NoSuchSlot, await avatars.DeleteAsync(account, 1));
        Assert.Null(await avatars.PictureOfAsync(account, Id(1)));
        Assert.NotNull(await avatars.PictureOfAsync(stranger, Id(1)));
        Assert.Equal(new CustomAvatarHead(Id(1), 0), avatars.HeadOf(other));
        Assert.Null(avatars.HeadOf(role));
    }

    [Fact]
    public async Task ReplacingASlotChangesItsWearersAndEmptyingItTakesThemOff()
    {
        await using var host = await StartAsync();
        var avatars = host.Service<CustomAvatarService>();
        var (account, role) = await PlayerAsync(host, "Twin");
        var second = Assert.IsType<Role>(await host.Service<RoleStore>().CreateAsync(account, 1, "Twin2", 1, 1000, 1, SyntheticData.Town, 0, 0, 0, 0)).Id;
        Assert.Equal(Outcome.Done, await avatars.UploadAsync(account, 1, AvatarPng.Make(shade: 1)));
        Assert.Equal(Outcome.Done, await avatars.ChooseAsync(account, role, 1, 0));
        Assert.Equal(Outcome.Done, await avatars.ChooseAsync(account, second, 1, 0));

        Assert.Equal(Outcome.Done, await avatars.UploadAsync(account, 1, AvatarPng.Make(shade: 2)));
        Assert.Equal([Id(2)], avatars.PicturesInUse);
        Assert.Equal(new CustomAvatarHead(Id(2), 0), avatars.HeadOf(second));
        Assert.Null(await avatars.PictureOfAsync(null, Id(1))); // deleted at once

        Assert.Equal(Outcome.Done, await avatars.DeleteAsync(account, 1));
        Assert.Null(avatars.StoredChoiceOf(role));
        Assert.Null(avatars.StoredChoiceOf(second));
        Assert.Null(await avatars.PictureOfAsync(null, Id(2)));
    }

    [Fact]
    public async Task OnlyNewPicturesCountAgainstTheDailyLimit()
    {
        await using var host = await StartAsync(o => o.UploadsPerDay = 2);
        var avatars = host.Service<CustomAvatarService>();
        var (account, _) = await PlayerAsync(host, "Busy");
        Assert.Equal(Outcome.Done, await avatars.UploadAsync(account, 1, AvatarPng.Make(shade: 1)));
        Assert.Equal(Outcome.Done, await avatars.UploadAsync(account, 2, AvatarPng.Make(shade: 2)));
        Assert.Equal(Outcome.OverDailyLimit, await avatars.UploadAsync(account, 3, AvatarPng.Make(shade: 3)));
        Assert.Equal(Outcome.Done, await avatars.UploadAsync(account, 1, AvatarPng.Make(shade: 1), "Again")); // the picture it holds
        Assert.Equal("Again", avatars.SlotsOf(account)[0].Name);
        Assert.Equal(2, await avatars.UploadsTodayAsync(account));

        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(Outcome.Done, await avatars.UploadAsync(account, 3, AvatarPng.Make(shade: 3)));
    }

    [Fact]
    public async Task AMonsterHeadIsEarnedByCodexKills()
    {
        await using var host = await StartAsync(o => o.MonsterKills = 3);
        var avatars = host.Service<CustomAvatarService>();
        var (account, role) = await PlayerAsync(host, "Hunter");
        SaveKills(host, role, (Codex, 2), (Headed, 9));
        Assert.Empty(await avatars.EarnedMonstersAsync(role));
        Assert.Equal(Outcome.NotEarned, await avatars.ChooseAsync(account, role, 0, Codex));

        SaveKills(host, role, (Codex, 3), (Headed, 9));
        Assert.Equal([new CustomAvatarMonster(Codex, 3)], await avatars.EarnedMonstersAsync(role));
        Assert.Equal(Outcome.NotEarned, await avatars.ChooseAsync(account, role, 0, Headed)); // a head, but no Codex monster
        Assert.Equal(Outcome.NoSuchSlot, await avatars.ChooseAsync(account, role, 1, Codex));
        Assert.Equal(Outcome.Done, await avatars.ChooseAsync(account, role, 0, Codex));
        Assert.Equal(new CustomAvatarChoice(role, account, 0, Codex), avatars.StoredChoiceOf(role));
        Assert.Empty(avatars.PicturesInUse);
    }

    private static void SaveKills(SyntheticHost host, long role, params (int Npc, int Kills)[] kills)
    {
        var library = new DBLibraryInfo();
        foreach (var (npc, count) in kills) library.Monsters[npc] = new LibraryMonsterInfo { MonsterId = npc, KillCount = count };
        host.Service<RoleStore>().SaveLibrary(role, library.ToByteArray());
    }

    [Fact]
    public async Task StaffTakeAPictureDownAndItIsAudited()
    {
        await using var host = await StartAsync();
        var avatars = host.Service<CustomAvatarService>();
        var (account, role) = await PlayerAsync(host, "Rebel");
        var (friend, _) = await PlayerAsync(host, "Friend");
        Assert.Equal(Outcome.Done, await avatars.UploadAsync(account, 2, AvatarPng.Make()));
        Assert.Equal(Outcome.Done, await avatars.UploadAsync(friend, 1, AvatarPng.Make()));
        Assert.Equal(Outcome.Done, await avatars.ChooseAsync(account, role, 2, 0));

        Assert.Equal(1, await avatars.TakeDownAsync("staff1", Id()));
        Assert.Null(avatars.StoredChoiceOf(role));
        Assert.Empty(avatars.SlotsOf(account));
        Assert.Empty(avatars.SlotsOf(friend));
        Assert.Null(await avatars.PictureOfAsync(null, Id()));
        Assert.Null(await avatars.TakeDownAsync("staff1", Id()));
        Assert.Equal(("staff1", "avatar:" + AvatarProtocol.FileName(Id())[..16], "1 role(s)"), Audit(host, AdminAudit.AvatarTakeDown)[0]);
    }

    [Fact]
    public async Task StaffGiveARoleNobodyPlaysAnNpcHead()
    {
        await using var host = await StartAsync();
        var (account, role) = await PlayerAsync(host, "Mascot");
        var avatars = host.Service<CustomAvatarService>();
        Assert.Equal(Outcome.Unknown, await avatars.SetStaffAvatarAsync("gm1", "Mascot", Headless));
        Assert.Equal(Outcome.Unknown, await avatars.SetStaffAvatarAsync("gm1", "Nobody", Headed));
        Assert.Equal(Outcome.Done, await avatars.SetStaffAvatarAsync("gm1", "Mascot", Headed)); // any NPC with a head
        Assert.Equal(new CustomAvatarChoice(role, account, 0, Headed), avatars.StoredChoiceOf(role));

        await host.RestartAsync();
        avatars = host.Service<CustomAvatarService>();
        Assert.Equal(new CustomAvatarHead(0, Headed), avatars.HeadOf(role));
        Assert.Equal(Outcome.Done, await avatars.SetStaffAvatarAsync("gm1", "Mascot", 0));
        Assert.Null(avatars.StoredChoiceOf(role));
        Assert.Equal(["npc 16320002", "npc 0"], Audit(host, AdminAudit.AvatarStaff).Select(a => a.Detail));
    }

    [Fact]
    public async Task NothingChangesWhileTheFeatureIsOff()
    {
        await using var host = await SyntheticHost.StartAsync(clock: _clock);
        var avatars = host.Service<CustomAvatarService>();
        var (account, role) = await PlayerAsync(host, "Quiet");
        Assert.Equal(Outcome.Disabled, await avatars.UploadAsync(account, 1, AvatarPng.Make()));
        Assert.Equal(Outcome.Disabled, await avatars.RenameAsync(account, 1, "x"));
        Assert.Equal(Outcome.Disabled, await avatars.DeleteAsync(account, 1));
        Assert.Equal(Outcome.Disabled, await avatars.ChooseAsync(account, role, 0, 0));
        Assert.Equal(Outcome.Disabled, await avatars.SetStaffAvatarAsync("gm1", "Quiet", Headed));
        using var http = new HttpClient();
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(host.Http + CustomAvatarEndpoints.ListPath)).StatusCode);
    }

    private static List<(string Admin, string Target, string Detail)> Audit(SyntheticHost host, string action)
    {
        using var db = new SqliteConnection($"Data Source={Path.Combine(host.DataDir, "ro3emu.db")};Pooling=False");
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT admin, target, detail FROM admin_audit WHERE action = $action ORDER BY rowid";
        cmd.Parameters.AddWithValue("$action", action);
        using var reader = cmd.ExecuteReader();
        var rows = new List<(string, string, string)>();
        while (reader.Read()) rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        return rows;
    }

    // ------------------------------------------------------------------ patched clients

    [Fact]
    public async Task APatchedClientWearsAnEntryInGameAndEveryoneHearsOfIt()
    {
        await using var host = await StartAsync();
        var avatars = host.Service<CustomAvatarService>();
        await using var alice = await host.InWorldAsync("Alice");
        await using var bob = await host.InWorldAsync("Bob");
        long role = (long)alice.Self!.Uuid;
        Assert.False(Offers(await TestServer.NextAsync(alice, SocialOutfitService.Sync, DBSocialOutfitIncrement.Parser, m => m.SyncAllMark), AvatarProtocol.Outfit));
        Assert.Equal(Outcome.Done, await avatars.UploadAsync("alice", 1, AvatarPng.Make(), "Cat"));

        var (enabled, worn, entries) = await HelloAsync(alice);
        Assert.Equal((true, 0), (enabled, worn));
        Assert.Equal((Slot1, Id(), "Cat"), (Assert.Single(entries).Id, entries[0].Picture, entries[0].Name));
        Assert.True(Offers(await RefreshAsync(alice), Slot1));
        Assert.Equal(ErrorCodes.Parameter, await EquipAsync(alice, AvatarProtocol.Outfit)); // the empty one has no row
        await HelloAsync(bob);

        Assert.Equal(0, await EquipAsync(alice, Slot1));
        Assert.Equal(new CustomAvatarChoice(role, "alice", 1, 0), avatars.StoredChoiceOf(role));
        var pushed = await bob.Inbox.WaitAsync(e => e.IsGame(CustomAvatarService.Picture), Wait);
        Assert.True(AvatarProtocol.TryReadPicture(pushed.Body, out long id, out _));
        Assert.Equal(Id(), id);
        await bob.Inbox.WaitAsync(e => e.IsGame(CustomAvatarService.Roles) && AvatarProtocol.TryReadRoles(e.Body, out var r) && r[0].Picture == id, Wait);
        await alice.Inbox.WaitAsync(e => e.IsGame(CustomAvatarService.State)
            && AvatarProtocol.TryReadState(e.Body, out _, out _, out int now, out _) && now == Slot1, Wait);
        var seen = await BaseAsync(bob, role);
        Assert.Equal(AvatarProtocol.Outfit, seen.SocialOutfit[1]);
        Assert.Equal(id, seen.SocialOutfit[AvatarProtocol.PictureKey]);

        using var answer = bob.Inbox.Expect(e => e.IsGame(CustomAvatarService.Fetch));
        await bob.SendGameBytesAsync(CustomAvatarService.Fetch, AvatarProtocol.Fetch(id));
        Assert.True(AvatarProtocol.TryReadFetchAnswer((await answer.WaitAsync(Wait)).Body, out byte status, out _, out byte[] png));
        Assert.Equal((AvatarProtocol.FetchOk, id), (status, AvatarProtocol.Id(png)));

        // A head of the client's own takes it off.
        Assert.Equal(0, await EquipAsync(alice, OwnHead));
        Assert.Null(avatars.StoredChoiceOf(role));
        Assert.Equal(OwnHead, (await BaseAsync(bob, role)).SocialOutfit[1]);
    }

    [Fact]
    public async Task A5044NamesOnlyTheEntriesTheLastStateOffered()
    {
        await using var host = await StartAsync(o => o.MonsterKills = 1);
        await using var alice = await host.InWorldAsync("Alice");
        long role = (long)alice.Self!.Uuid;
        Assert.Empty((await HelloAsync(alice)).Entries);
        await host.Service<GameLoop>().InvokeAsync(() =>
        {
            var library = new DBLibraryInfo();
            library.Monsters[Codex] = new LibraryMonsterInfo { MonsterId = Codex, KillCount = 1 };
            host.Service<SessionRegistry>().ByRole(role)!.Profile.Library = library;
            return Task.CompletedTask;
        });
        Assert.False(Offers(await RefreshAsync(alice), Monster)); // earned, but the client has no row for it yet
        Assert.Equal(ErrorCodes.Parameter, await EquipAsync(alice, Monster));

        Assert.Equal(Monster, Assert.Single((await HelloAsync(alice)).Entries).Id);
        Assert.True(Offers(await RefreshAsync(alice), Monster));
        Assert.Equal(0, await EquipAsync(alice, Monster));
        Assert.Equal(new CustomAvatarHead(0, Codex), host.Service<CustomAvatarService>().HeadOf(role));
    }

    [Fact]
    public async Task AnUnpatchedViewerSeesOnlyTheRolesOwnHead()
    {
        await using var host = await StartAsync();
        var avatars = host.Service<CustomAvatarService>();
        await using var alice = await host.InWorldAsync("Alice");
        await using var bob = await host.InWorldAsync("Bob");
        long role = (long)alice.Self!.Uuid;
        Assert.Equal(Outcome.Done, await avatars.UploadAsync("alice", 1, AvatarPng.Make()));
        Assert.Equal(Outcome.Done, await avatars.ChooseAsync("alice", role, 1, 0));

        var seen = await BaseAsync(bob, role);
        Assert.DoesNotContain((long)AvatarProtocol.Outfit, seen.SocialOutfit.Values);
        Assert.False(seen.SocialOutfit.ContainsKey(AvatarProtocol.PictureKey));
        using var fetch = bob.Inbox.Expect(e => e.IsGame(CustomAvatarService.Fetch));
        await bob.SendGameBytesAsync(CustomAvatarService.Fetch, AvatarProtocol.Fetch(Id()));
        Assert.True(AvatarProtocol.TryReadFetchAnswer((await fetch.WaitAsync(Wait)).Body, out byte status, out _, out _));
        Assert.Equal(AvatarProtocol.FetchMissing, status);
    }

    private static async Task<(bool Enabled, int Worn, List<AvatarEntry> Entries)> HelloAsync(BotClient bot)
    {
        using var reply = bot.Inbox.Expect(e => e.IsGame(CustomAvatarService.State));
        await bot.SendGameBytesAsync(CustomAvatarService.State, AvatarProtocol.Hello());
        Assert.True(AvatarProtocol.TryReadState((await reply.WaitAsync(Wait)).Body, out bool enabled, out int outfit, out int worn, out var entries));
        Assert.Equal(AvatarProtocol.Outfit, outfit);
        return (enabled, worn, entries);
    }

    /// <summary>What the hooks do once they applied a state: 83481, answered by a 5044.</summary>
    private static async Task<DBSocialOutfitIncrement> RefreshAsync(BotClient bot)
    {
        using var reply = bot.Inbox.Expect(e => e.IsGame(SocialOutfitService.Sync));
        await bot.SendGameAsync(SocialOutfitService.Refresh, new RefreshSocialOutfitReq());
        return DBSocialOutfitIncrement.Parser.ParseFrom((await reply.WaitAsync(Wait)).Body);
    }

    private static async Task<int> EquipAsync(BotClient bot, int head)
    {
        using var reply = bot.Inbox.Expect(e => e.IsGame(SocialOutfitService.Equip));
        await bot.SendGameAsync(SocialOutfitService.Equip, new EquipSocialOutfitReq { CfgId = head, Type = 1 });
        return EquipSocialOutfitRes.Parser.ParseFrom((await reply.WaitAsync(Wait)).Body).Err;
    }

    /// <summary>A 5044 whose head container holds <paramref name="id"/>.</summary>
    private static bool Offers(DBSocialOutfitIncrement m, long id) => m.SocialOutfitContainer.TryGetValue(1, out var head)
        && (head.All?.SocialOutfitInfos.ContainsKey(id) == true || head.Inc?.SocialOutfitInfos.TryGetValue(id, out var info) == true && !info.Del);

    /// <summary>The role's worn outfits as <paramref name="viewer"/>'s client reads them (RoleAdditionBaseInfo).</summary>
    private static async Task<SocialOutfitData> BaseAsync(BotClient viewer, long role)
    {
        var card = await viewer.GetRoleFieldsAsync([role], ["Base"]);
        var data = (Dictionary<object, object?>)((Dictionary<object, object?>)((object?[])card["Results"]!).Single()!)["Data"]!;
        return RoleAdditionBaseInfo.Parser.ParseFrom((byte[])data["Base"]!).SocialOutfitData;
    }

    // ------------------------------------------------------------------ the panel

    [Fact]
    public async Task ThePanelFillsNamesAndEmptiesSlotsAndStaffTakeAPictureDown()
    {
        var (host, panel) = await PanelTests.StartAsync(o =>
        {
            o.CustomAvatars.Enabled = true;
            o.GmAccounts = ["owner"]; // else every account of a local server is an Admin (StaffRoles.OpenGmAdmin)
            o.Panel.Roles = new(StringComparer.Ordinal) { ["warden"] = "Moderator" };
        }, _clock);
        await using var _ = host;
        var (account, role) = await PlayerAsync(host, "Artist");
        Assert.Equal(AccountStore.Registration.Created, await host.Service<AccountStore>().RegisterAsync("warden", Password));
        using var player = new PanelTests.PanelBrowser(panel);
        Assert.Equal(HttpStatusCode.OK, (await player.LoginAsync(account, Password)).StatusCode);

        var bad = await player.PostAsync("/api/account/avatar/upload", new { slot = 1, png = Convert.ToBase64String(AvatarPng.Make(size: 64)) });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("128x128", await bad.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var page = await Ok(player.PostAsync("/api/account/avatar/upload", new { slot = 1, png = Convert.ToBase64String(AvatarPng.Make()), name = "Cat" }));
        string hex = AvatarProtocol.FileName(Id())[..16];
        Assert.Equal((hex, "Cat"), (page.GetProperty("slots")[0].GetProperty("picture").GetString(), page.GetProperty("slots")[0].GetProperty("name").GetString()));
        Assert.Equal(AvatarProtocol.Slots, page.GetProperty("slots").GetArrayLength());
        page = await Ok(player.PostAsync("/api/account/avatar", new { character = role, slot = 1, monster = 0 }));
        Assert.Equal(1, page.GetProperty("characters")[0].GetProperty("slot").GetInt32());
        page = await Ok(player.PostAsync("/api/account/avatar/rename", new { slot = 1, name = "Dog" }));
        Assert.Equal("Dog", page.GetProperty("slots")[0].GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await player.PostAsync("/api/account/avatar/delete", new { slot = 2 })).StatusCode);
        Assert.Equal(AvatarPng.Make(), await player.Http.GetByteArrayAsync($"/api/account/avatar/picture/{hex}"));

        using var warden = new PanelTests.PanelBrowser(panel);
        Assert.Equal(HttpStatusCode.OK, (await warden.LoginAsync("warden", Password)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await warden.Http.GetAsync($"/api/account/avatar/picture/{hex}")).StatusCode); // not theirs
        Assert.Equal(role, (await warden.GetJsonAsync("/api/admin/avatars")).GetProperty("worn")[0].GetProperty("character").GetInt64());
        var taken = await Ok(warden.PostAsync("/api/admin/avatars/take-down", new { picture = hex }));
        Assert.Equal(1, taken.GetProperty("characters").GetInt32());
        page = await player.GetJsonAsync("/api/account/avatar");
        Assert.Equal(("", 0), (page.GetProperty("slots")[0].GetProperty("picture").GetString(), page.GetProperty("characters")[0].GetProperty("slot").GetInt32()));
        Assert.Equal(HttpStatusCode.Forbidden, (await player.PostAsync("/api/admin/avatars/take-down", new { picture = hex })).StatusCode);
    }

    private static async Task<JsonElement> Ok(Task<HttpResponseMessage> request)
    {
        var response = await request;
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }
}

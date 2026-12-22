using System.Globalization;
using Microsoft.Extensions.Options;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Data;
using Ro3Emu.Server.Game.Ownership;
using Ro3Emu.Server.Micro;

namespace Ro3Emu.Server.Game.AiOps;

/// <summary>
/// The AI operator's persona (Ro3Emu:AiOps, docs/systems/ai-ops.md; a fork addition, not original behavior): one female
/// Novice role of the reserved account <see cref="Account"/>, created at the first start with the feature on and never
/// logged in (/sdk/login refuses the bot prefix). Every role becomes its friend at login, so the client lists it, whispers to it
/// and asks for the whispers it missed (ChatService's history request). A role that blacklisted it, or that it
/// blacklisted, is left alone, as is one with a full friend list. It stands at the level the client's friend chat asks of
/// the friend it writes to (<see cref="WhisperLevel"/>), so a player can whisper it.
/// </summary>
public sealed partial class AiPersona(IOptions<ServerOptions> options, GameData data, AccountStore accounts, RoleStore roles, SceneService scene,
    GameLoop loop, SocialOwnerCache cache, OwnerRegistry owners, SessionRegistry sessions, MicroSessions micro,
    TimeProvider clock, ILogger<AiPersona> log) : IHostedService, IRoleLifecycle
{
    /// <summary>The persona's account: the bot prefix keeps every client login out.</summary>
    internal const string Account = AccountStore.BotAccountPrefix + "ai";

    /// <summary>After every other login step; the friendship is posted to the loop, never awaited by the login.</summary>
    internal const int LoginOrder = 650;

    /// <summary>The client's AreaId 1 and Novice (JobConfig 1000), as a new character.</summary>
    private const int Area = 1, NoviceCareer = 1000;

    /// <summary>Female (role.sex 2; 1 is male, PanelBackend.Characters): the client draws the female Novice head
    /// (GetJobHeadPicByCareerAndGenderNew) for the Kafra clerk the persona plays.</summary>
    internal const int Sex = 2;
    private const int LinkAttempts = 3;

    /// <summary>enum_FunctionType.FriendChat (Lua_GameDefine): the friend chat, FunctionConfig 4501.</summary>
    internal const int FriendChatFunction = 4501;

    private long _roleId;
    private Task _ready = Task.CompletedTask;

    /// <summary>The persona's role id once it exists; 0 before, or while the feature is off.</summary>
    public long RoleId => Volatile.Read(ref _roleId);

    internal AiOpsOptions Options => options.Value.AiOps;

    internal bool Enabled => Options.Enabled;

    /// <summary>Completes when the start's lookup or creation of the persona is done.</summary>
    internal Task Ready => _ready;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (Enabled) _ready = Task.Run(EnsureAsync, CancellationToken.None);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    void IRoleLifecycle.RegisterLifecycle(RoleLifecycleBuilder builder) =>
        builder.OnLogin(LoginOrder, "AiPersona.Befriend", Befriend, checkpointAfter: false);

    private async Task EnsureAsync()
    {
        try
        {
            if (!await accounts.EnsureBotAccountAsync(Account)) return;
            var existing = await roles.ForAccountAsync(Account);
            string name = Options.PersonaName.Trim();
            var role = existing.Count > 0 ? await ConformAsync(existing[0], name) : await CreateAsync(name);
            if (role == null) return;
            role = await RaiseAsync(role);
            Volatile.Write(ref _roleId, role.Id);
            LogReady(log, role.Name, role.Id);
        }
        catch (Exception e) when (e is not OperationCanceledException) { LogFailed(log, e); }
    }

    /// <summary>A new character's role at the spawn map's born point (RoleSessionService.CreateRoleAsync).</summary>
    private async Task<Role?> CreateAsync(string name)
    {
        if (name.Length is < 2 or > 16) { LogBadName(log, name); return null; }
        var born = scene.BornPoint(RoleStore.SpawnSceneEntry);
        var role = await roles.CreateAsync(Account, Area, name, Sex, NoviceCareer, 0,
            born == null ? 0 : RoleStore.SpawnSceneEntry, born?.X ?? 0, born?.Y ?? 0, born?.Z ?? 0, born?.Face ?? 0);
        if (role == null) LogNameTaken(log, name);
        return role;
    }

    /// <summary>Gives a persona created before (a male one, or one under an older name) <see cref="Sex"/> and
    /// <paramref name="name"/>; a name another role holds is left as it is (logged). Before <see cref="RoleId"/> is
    /// published, as <see cref="RaiseAsync"/>.</summary>
    private async Task<Role> ConformAsync(Role role, string name)
    {
        bool rename = name.Length is >= 2 and <= 16 && !string.Equals(role.Name, name, StringComparison.Ordinal);
        if (role.Sex == Sex && !rename) return role;
        bool renamed = await accounts.WriteLegacyAsync<bool>(new AiPersonaIdentityPlan(role.Id, rename ? name : role.Name, Sex));
        if (rename && !renamed) LogNameTaken(log, name);
        LogConformed(log, role.Id, renamed ? name : role.Name);
        return role with { Sex = Sex, Name = renamed ? name : role.Name };
    }

    /// <summary>
    /// The lowest level a player can whisper: FriendChat's open level (<see cref="FunctionService.LevelLimit"/>), at least
    /// a new character's 1. The friend chat's send (UI_Sys_Friend_FriendChatWidgetCtrl) reads the friend's level
    /// (RoleDetailInfo m_kRoleBriefInfo.m_iLevel, which LC_DAL_RolePublic takes from the public Level that UserDataService
    /// sends) and, below this, shows UIWords 23666 "对方未开启好友功能" (OtherUnOpenFriendFunction) and sends nothing.
    /// </summary>
    internal static int WhisperLevel(GameData data) => Math.Max(1, FunctionService.LevelLimit(data, FriendChatFunction));

    /// <summary>Raises the persona to <see cref="WhisperLevel"/>: it never plays, so nothing else levels it. Committed before
    /// the start publishes <see cref="RoleId"/>, so no friend is sent the lower level.</summary>
    private async Task<Role> RaiseAsync(Role role)
    {
        int level = WhisperLevel(data);
        if (role.Level >= level) return role;
        var progress = await accounts.ReadAsync<RoleProgress>(new RoleProgressReadPlan(role.Id));
        progress.Level = level;
        await accounts.WriteLegacyAsync<int>(new RoleProgressWritePlan(role.Id, progress));
        LogRaised(log, role.Id, level);
        return role with { Level = level };
    }

    private void Befriend(GameSession session)
    {
        long persona = RoleId;
        if (persona == 0 || session.IsBot || session.Role is not { } role || role.Id == persona) return;
        try
        {
            loop.Post(async () =>
            {
                try { await BefriendAsync(role.Id); }
                catch (Exception e) when (e is not OperationCanceledException) { LogBefriendFailed(log, role.Id, e); }
            });
        }
        catch (InvalidOperationException) { } // the loop admits no more work: shutting down; the next login retries
    }

    /// <summary>Makes <paramref name="role"/> the persona's friend (FriendWriteKind.Link, as an accepted application) and
    /// tells its client (onFriendAccept); false when they are friends already or may not be. On the loop.</summary>
    internal async Task<bool> BefriendAsync(long role)
    {
        long persona = RoleId;
        if (persona == 0 || role == persona) return false;
        for (int attempt = 0; attempt < LinkAttempts; attempt++)
        {
            bool? linked;
            try { linked = await TryLinkAsync(role, persona); }
            catch (OwnerRevisionConflictException) { continue; } // a projection changed meanwhile: load again
            if (linked == null) continue;
            if (linked == false) return false;
            if (sessions.ByRole(role)?.Account is { } account)
                await micro.PushAsync(account, "FriendService", "onFriendAccept", persona.ToString(CultureInfo.InvariantCulture));
            LogBefriended(log, role);
            return true;
        }
        return false;
    }

    /// <summary>One attempt under both owners (FriendService's staging): true when linked, false when they may not be,
    /// null when a projection changed between the load and the admission.</summary>
    private async Task<bool?> TryLinkAsync(long role, long persona)
    {
        long[] pair = [role, persona];
        var loaded = await cache.LoadSocialAsync(pair);
        if (loaded[persona] is null || !Linkable(loaded[role], persona)) return false;
        using (await owners.EnterAsync("ai/befriend", [.. pair.Select(id => ReservationKey.Role(id))]))
        {
            var snapshots = pair.ToDictionary(id => id, id => cache.Social(id));
            if (snapshots.Values.Any(snapshot => snapshot is null)) return null;
            if (!Linkable(snapshots[role], persona)) return false;
            await LinkAsync(role, persona, snapshots);
            return true;
        }
    }

    private static bool Linkable(SocialSnapshot? snapshot, long persona) => snapshot != null
        && !snapshot.Friends.Contains(persona) && !snapshot.Blacklist.Contains(persona)
        && !snapshot.BlacklistedBy.Contains(persona) && snapshot.Friends.Length < FriendService.MaxFriends;

    private async Task LinkAsync(long role, long persona, Dictionary<long, SocialSnapshot?> snapshots)
    {
        var plan = new RoleItemPlanBuilder(accounts);
        foreach (var snapshot in snapshots.Values) plan.ExpectRole(snapshot!.Vector);
        var link = new FriendWritePlan(FriendWriteKind.Link, role, persona, clock.GetUtcNow().ToUnixTimeSeconds());
        plan.Add(new SocialFriendWritePlan(link, snapshots.Keys));
        await plan.CommitAsync(accounts, "ai/befriend", receipts => cache.ApplyRelation(snapshots, (byte[])receipts[0]!));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "AI persona {Name} is role {Role}")]
    private static partial void LogReady(ILogger logger, string name, long role);

    [LoggerMessage(Level = LogLevel.Error, Message = "AI persona name '{Name}' must be 2 to 16 characters; no persona this start")]
    private static partial void LogBadName(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Error, Message = "AI persona name '{Name}' is taken; set Ro3Emu:AiOps:PersonaName to a free one")]
    private static partial void LogNameTaken(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "AI persona {Role} is now the female {Name}")]
    private static partial void LogConformed(ILogger logger, long role, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "AI persona {Role} raised to level {Level}, so players can whisper it")]
    private static partial void LogRaised(ILogger logger, long role, int level);

    [LoggerMessage(Level = LogLevel.Error, Message = "AI persona could not be created")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Role {Role} is now the AI persona's friend")]
    private static partial void LogBefriended(ILogger logger, long role);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Role {Role} could not befriend the AI persona")]
    private static partial void LogBefriendFailed(ILogger logger, long role, Exception exception);
}

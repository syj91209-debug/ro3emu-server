using System.Globalization;
using Microsoft.Extensions.Options;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Game.Ownership;
using Ro3Emu.Server.Micro;

namespace Ro3Emu.Server.Game.AiOps;

/// <summary>
/// The AI operator's persona (Ro3Emu:AiOps, docs/systems/ai-ops.md; a fork addition, not original behavior): one Novice
/// role of the reserved account <see cref="Account"/>, created at the first start with the feature on and never logged
/// in (/sdk/login refuses the bot prefix). Every role becomes its friend at login, so the client lists it, whispers to it
/// and asks for the whispers it missed (ChatService's history request). A role that blacklisted it, or that it
/// blacklisted, is left alone, as is one with a full friend list.
/// </summary>
public sealed partial class AiPersona(IOptions<ServerOptions> options, AccountStore accounts, RoleStore roles, SceneService scene,
    GameLoop loop, SocialOwnerCache cache, OwnerRegistry owners, SessionRegistry sessions, MicroSessions micro,
    TimeProvider clock, ILogger<AiPersona> log) : IHostedService, IRoleLifecycle
{
    /// <summary>The persona's account: the bot prefix keeps every client login out.</summary>
    internal const string Account = AccountStore.BotAccountPrefix + "ai";

    /// <summary>After every other login step; the friendship is posted to the loop, never awaited by the login.</summary>
    internal const int LoginOrder = 650;

    /// <summary>The client's AreaId 1 and Novice (JobConfig 1000), as a new character.</summary>
    private const int Area = 1, NoviceCareer = 1000, Sex = 1;
    private const int LinkAttempts = 3;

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
            var role = existing.Count > 0 ? existing[0] : await CreateAsync(Options.PersonaName.Trim());
            if (role == null) return;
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

    [LoggerMessage(Level = LogLevel.Error, Message = "AI persona could not be created")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Role {Role} is now the AI persona's friend")]
    private static partial void LogBefriended(ILogger logger, long role);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Role {Role} could not befriend the AI persona")]
    private static partial void LogBefriendFailed(ILogger logger, long role, Exception exception);
}

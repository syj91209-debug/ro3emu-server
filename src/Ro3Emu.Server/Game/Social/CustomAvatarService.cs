using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using Ro3Emu.ClientHooks;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Data;
using Ro3Emu.Server.Data.Config;

namespace Ro3Emu.Server.Game;

/// <summary>The picture or NPC head a role wears instead of its own (one of them is 0).</summary>
public readonly record struct CustomAvatarHead(long Picture, int Npc);

/// <summary>
/// Custom avatars (docs/systems/custom-avatars.md, AvatarProtocol has the messages): a fork addition and owner decisions
/// (2026-12-21), not original behavior. Each account keeps up to <see cref="AvatarProtocol.Slots"/> pictures it uploads on
/// the panel, each with a name of its own and seen by that account only; nobody reviews an upload, it goes out at once. A
/// role wears one of them, or the head of a Codex monster it has killed often enough, chosen on the panel or in game
/// among the head outfits; staff may give a role nobody plays (the AI ops persona) an NPC's head. The client draws them
/// only through the client hooks, which say hello on 77090: such a client is offered the role's pictures and earned
/// monster heads as head outfits of their own (entries, SocialOutfitService), and in other players'
/// RoleAdditionBaseInfo what they wear (UserDataService). An unpatched client sees every role's own head as before.
/// <para>The slots and choices are kept in memory: each change is written first, then every row is read again and what
/// changed is published on the loop, to the clients of the accounts and roles concerned (77090, after which their hooks
/// ask for 5044 again) and to every patched client (77091 the picture, 77093 the roles).</para>
/// </summary>
public sealed partial class CustomAvatarService(AccountStore accounts, RoleStore roles, GameLoop loop, SessionRegistry sessions,
    GameData data, IOptions<ServerOptions> options, TimeProvider clock, ILogger<CustomAvatarService> log) : IHostedService
{
    public const uint State = AvatarProtocol.StateMsgId, Picture = AvatarProtocol.PictureMsgId, Fetch = AvatarProtocol.FetchMsgId,
        Roles = AvatarProtocol.RolesMsgId;
    /// <summary>Pictures kept in memory for fetches and the launcher, past which the cache starts again.</summary>
    private const int CachedPictures = 256;
    /// <summary>Monster heads one state offers, leaving room for the slots and a staff head.</summary>
    private const int MaxMonsters = AvatarProtocol.MaxEntries - AvatarProtocol.Slots - 1;

    /// <summary>Every account's slots and every role's choice; replaced whole, so any thread may read it.</summary>
    private sealed class Snapshot
    {
        public static readonly Snapshot Empty = new(new([], []));

        public Snapshot(CustomAvatarRows rows)
        {
            ByRole = rows.Choices.ToDictionary(c => c.RoleId);
            ByAccount = rows.Slots.GroupBy(s => s.Account, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<CustomAvatarSlot>)[.. g.OrderBy(s => s.Slot)], StringComparer.Ordinal);
            Worn = [.. ByRole.Values.Select(PictureOf).Where(id => id != 0)];
            Held = [.. rows.Slots.Select(s => s.Image)];
        }

        public IReadOnlyDictionary<long, CustomAvatarChoice> ByRole { get; }
        public IReadOnlyDictionary<string, IReadOnlyList<CustomAvatarSlot>> ByAccount { get; }
        /// <summary>The pictures roles wear now.</summary>
        public HashSet<long> Worn { get; }
        /// <summary>The pictures some slot holds: the library.</summary>
        public HashSet<long> Held { get; }

        public IReadOnlyList<CustomAvatarSlot> SlotsOf(string account) => ByAccount.GetValueOrDefault(account) ?? [];

        public long ImageOf(string account, int slot) => SlotsOf(account).FirstOrDefault(s => s.Slot == slot)?.Image ?? 0;

        public long PictureOf(CustomAvatarChoice choice) => choice.Slot == 0 ? 0 : ImageOf(choice.Account, choice.Slot);

        public CustomAvatarHead? HeadOf(long role) => ByRole.TryGetValue(role, out var c) && (c.Npc != 0 || PictureOf(c) != 0)
            ? new CustomAvatarHead(PictureOf(c), c.Npc) : null;
    }

    /// <summary>What a change concerns: the roles whose head changed, the accounts whose slots changed, and a picture to
    /// send with it (0 none).</summary>
    private readonly record struct Change(IReadOnlyCollection<long> Roles, IReadOnlyCollection<string> Owners, long Picture = 0);

    private volatile Snapshot _state = Snapshot.Empty;
    private readonly ConcurrentDictionary<long, byte[]> _pictures = new();
    /// <summary>One change at a time, so changes are published in the order they were written.</summary>
    private readonly SemaphoreSlim _writes = new(1, 1);

    private CustomAvatarOptions Options => options.Value.CustomAvatars;
    public bool Enabled => Options.Enabled;
    private long Now => clock.GetUtcNow().ToUnixTimeSeconds();

    public async Task StartAsync(CancellationToken cancellationToken) =>
        _state = new Snapshot(await accounts.ReadCustomAvatarRowsAsync());

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>What the role wears instead of its own head while the feature is on, else null.</summary>
    internal CustomAvatarHead? HeadOf(long role) => Enabled ? _state.HeadOf(role) : null;

    /// <summary>Whether this player's client draws custom avatars (its hooks said hello).</summary>
    internal bool Draws(GameSession? viewer) => Enabled && viewer?.Social.CustomAvatars == true;

    /// <summary>The pictures roles wear now, for the launcher's library (/ro3emu/avatars).</summary>
    public IReadOnlyCollection<long> PicturesInUse => Enabled ? _state.Worn : [];

    /// <summary>A picture some role wears, from memory or the library; null for any other.</summary>
    public Task<byte[]?> PictureAsync(long id) => Enabled && _state.Worn.Contains(id) ? BytesAsync(id) : Task.FromResult<byte[]?>(null);

    private async Task<byte[]?> BytesAsync(long id)
    {
        if (_pictures.TryGetValue(id, out var png)) return png;
        png = await accounts.ReadCustomAvatarImageAsync(id);
        if (png != null) Cache(id, png);
        return png;
    }

    private void Cache(long id, byte[] png)
    {
        if (_pictures.Count >= CachedPictures) _pictures.Clear();
        _pictures[id] = png;
    }

    // ------------------------------------------------------------------ entries

    /// <summary>
    /// The head outfits the role's client offers besides its own (AvatarProtocol entries): the account's pictures by slot,
    /// then the Codex monster heads the role earned, and a staff NPC head it wears. On the loop: it reads the live
    /// Monster Codex, so a head earned during a session is offered from the next state on (inferred).
    /// </summary>
    internal List<AvatarEntry> EntriesOf(GameSession s)
    {
        if (!Enabled || s.Role is not { } role) return [];
        var state = _state;
        var entries = new List<AvatarEntry>();
        foreach (var slot in state.SlotsOf(role.Account))
            entries.Add(new(AvatarProtocol.SlotEntry + slot.Slot, slot.Image, 0, slot.Name));
        foreach (var monster in Earned(s.Profile.Library is { } library ? Kills(library) : []).Take(MaxMonsters))
            entries.Add(MonsterEntry(monster.Npc));
        if (state.ByRole.GetValueOrDefault(role.Id) is { Slot: 0, Npc: not 0 and var npc } && !entries.Exists(e => e.Npc == npc))
            entries.Add(MonsterEntry(npc));
        return entries;
    }

    private AvatarEntry MonsterEntry(int npc) => new(AvatarProtocol.MonsterEntry + npc, 0, npc, NpcName(npc));

    internal string NpcName(int npc) => npc != 0 && NPCConfig.Get(data, npc) is { } row ? row.DisplayName(data) : "";

    /// <summary>The entry the role wears, or 0 for its own head.</summary>
    internal int WornEntryOf(long role)
    {
        var state = _state;
        if (!Enabled || !state.ByRole.TryGetValue(role, out var choice)) return 0;
        if (choice.Slot != 0) return state.PictureOf(choice) != 0 ? AvatarProtocol.SlotEntry + choice.Slot : 0;
        return AvatarProtocol.MonsterEntry + choice.Npc;
    }

    /// <summary>The role's state for its client, remembered as what that client was offered: its 5044 names only these
    /// entries until the next state, as the hooks add their config rows from it.</summary>
    private byte[] StateOf(GameSession s)
    {
        var entries = EntriesOf(s);
        s.Social.AvatarEntries = [.. entries.Select(e => (long)e.Id)];
        return AvatarProtocol.State(Enabled, s.Role is { } role ? WornEntryOf(role.Id) : 0, entries);
    }

    // ------------------------------------------------------------------ the game messages

    /// <summary>
    /// 77090 from the hooks once they are ready (this protocol version only): this client draws custom avatars. It gets
    /// the role's entries and the one it wears; its hooks then add their rows and ask for 5044 again (83481).
    /// </summary>
    internal async Task HelloAsync(GameSession session, uint _, ReadOnlyMemory<byte> body)
    {
        if (session.Role == null || !AvatarProtocol.IsHello(body.ToArray())) return;
        session.Social.CustomAvatars = true;
        await session.SendGameRawAsync(State, StateOf(session));
    }

    /// <summary>77092: a picture the client met before it had it: one some role wears, or one of its account's.</summary>
    internal async Task FetchAsync(GameSession session, uint _, ReadOnlyMemory<byte> body)
    {
        if (session.Role is not { } role || !AvatarProtocol.TryReadFetch(body.ToArray(), out long id)) return;
        byte[]? png = null;
        byte status;
        var state = _state;
        if (!Draws(session) || !state.Worn.Contains(id) && !state.SlotsOf(role.Account).Any(s => s.Image == id)) status = AvatarProtocol.FetchMissing;
        else if (!(session.Social.AvatarFetches ??= RateBucket.Parse(Options.Fetches) ?? new RateBucket(2, 40))
            .TryTake(clock.GetUtcNow().ToUnixTimeMilliseconds())) status = AvatarProtocol.FetchBusy;
        else status = (png = await BytesAsync(id)) != null ? AvatarProtocol.FetchOk : AvatarProtocol.FetchMissing;
        await session.SendGameRawAsync(Fetch, AvatarProtocol.FetchAnswer(status, id, png));
    }

    /// <summary>
    /// The role wears entry <paramref name="entry"/>, chosen among its head outfits in game (SocialOutfitService.EquipAsync
    /// holds the role's lock); false when it is not one of the role's entries.
    /// </summary>
    internal async Task<bool> WearAsync(GameSession s, long entry)
    {
        if (s.Role is not { } role || !EntriesOf(s).Exists(e => e.Id == entry)) return false;
        return await WriteWearAsync(role.Id, role.Account, AvatarProtocol.SlotOf(entry), AvatarProtocol.NpcOf(entry));
    }

    /// <summary>The role wears one of its own heads again (SocialOutfitService.EquipAsync, a head of the client's).</summary>
    internal async Task TakeOffAsync(GameSession s)
    {
        if (Enabled && s.Role is { } role && _state.ByRole.ContainsKey(role.Id)) await WriteWearAsync(role.Id, role.Account, 0, 0);
    }

    // ------------------------------------------------------------------ writing and publishing

    /// <summary>Writes what a role wears (both 0: its own head) and publishes it; false when the slot holds no picture.</summary>
    private Task<bool> WriteWearAsync(long role, string account, int slot, int npc, string? admin = null, string? target = null) =>
        ChangeAsync(async () => await accounts.WearCustomAvatarAsync(new CustomAvatarWearPlan(role, account, slot, npc, Now, admin, target))
            ? new Change([role], [], slot != 0 ? _state.ImageOf(account, slot) : 0) : null);

    /// <summary>One change at a time: <paramref name="write"/> writes it and says what it concerns (null: nothing was
    /// written), then it is published. False when nothing was written.</summary>
    private async Task<bool> ChangeAsync(Func<Task<Change?>> write)
    {
        await _writes.WaitAsync();
        try
        {
            if (await write() is not { } change) return false;
            await PublishAsync(change);
            return true;
        }
        finally { _writes.Release(); }
    }

    /// <summary>After a write, under <see cref="_writes"/>: reads every row again and publishes the change on the loop.</summary>
    private async Task PublishAsync(Change change)
    {
        var next = new Snapshot(await accounts.ReadCustomAvatarRowsAsync());
        foreach (long id in _pictures.Keys.Where(id => !next.Held.Contains(id)).ToList()) _pictures.TryRemove(id, out _);
        byte[]? png = change.Picture != 0 && next.Held.Contains(change.Picture) ? await BytesAsync(change.Picture) : null;
        await loop.InvokeAsync(() => SendChangeAsync(next, change, png));
    }

    /// <summary>On the loop: the new rows, then the change to every patched client (the picture to them all when a role
    /// wears it, else to its account's only) and the new state to the clients of the accounts and roles concerned.</summary>
    private async Task SendChangeAsync(Snapshot next, Change change, byte[]? png)
    {
        _state = next;
        if (!Enabled) return;
        byte[]? update = change.Roles.Count == 0 ? null : AvatarProtocol.Roles([.. change.Roles.Select(role =>
            next.HeadOf(role) is { } head ? new AvatarRole(role, head.Picture, head.Npc) : new AvatarRole(role, 0, 0))]);
        byte[]? push = png != null ? AvatarProtocol.Picture(change.Picture, png) : null;
        bool everyone = push != null && next.Worn.Contains(change.Picture);
        foreach (var session in sessions.Players().Where(p => p.Social.CustomAvatars).ToList())
        {
            bool own = session.Role is { } r && (change.Owners.Contains(r.Account) || change.Roles.Contains(r.Id));
            if (push != null && (everyone || own) && !await SendAsync(session, Picture, push)) continue;
            if (update != null && !await SendAsync(session, Roles, update)) continue;
            if (own) await SendAsync(session, State, StateOf(session));
        }
    }

    private async Task<bool> SendAsync(GameSession session, uint id, byte[] body)
    {
        try { await session.SendGameRawAsync(id, body); }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
        {
            LogSendFailed(log, e, id);
            return false;
        }
        return true;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Custom avatar message {Id} not sent: the client went away")]
    private static partial void LogSendFailed(ILogger log, Exception e, uint id);
}

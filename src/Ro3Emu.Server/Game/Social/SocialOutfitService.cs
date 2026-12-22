using System.Text.Json;
using Google.Protobuf;
using Romsg;
using Ro3Emu.ClientHooks;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Data;

namespace Ro3Emu.Server.Game;

/// <summary>
/// Social outfit (head icon, head frame, chat bubble, title, honor, card; SocialOutfitConfig): AUTO_SYNC 5044 DBSocialOutfit,
/// 83480 wear and 83481 refresh. LC_DAL_SocialOutfit._allDBSocialOutFitInfoProcess (lua-src Logic/Asset/LC_DAL_SocialOutfit.lua:148-347)
/// builds SocialOutfitEquipData from socialOutfitEquip, SocialUnlockInfo from socialOutfitContainer and SocialLimitedTimeInfo
/// from each time-limited entry's expireTimestamp (unix seconds: the wear panels count down to it with GetSystemTime,
/// UI_Sys_Chat_Wear_WidgetBaseCtrl._refreshView), each only when the map is present. The profile card reads
/// SocialOutfitEquipData[ChangeToTitle / ChangeToHonor] for the own role without a nil check
/// (UI_Sys_Personal_InfoWidgetCtrl._refreshPlayerBaseInfoShow), so 5044 is always sent.
/// <para>(inferred) Defaults: worn, the _iIsDefaultWear row of each type, for the head the one of the role's career and
/// sex (the Novice's when the career has none); owned permanently, the _iIsDefaultUnLock rows of the role's sex. They are
/// derived from the configuration each time. Stored (role blob "social_outfit"): the outfits items unlocked (action 349)
/// and the worn choices (83480), laid over the defaults. A worn choice no longer owned falls back to the default.</para>
/// <para>Other players read the worn outfits as RoleAdditionBaseInfo.socialOutfitData (UserDataService "Base",
/// LC_DAL_RolePublic.ParseRolePublicBaseInfo), which the chat bubble, honor and the profile card index unguarded.</para>
/// <para>Custom avatars (fork addition, CustomAvatarService): a client whose hooks draw them owns more heads, which have
/// no SocialOutfitConfig row (the hooks add them): <see cref="AvatarProtocol.Outfit"/>, "Custom avatar", and the role's
/// entries (its account's pictures, the monster heads it earned). Wearing an entry is CustomAvatarService's choice, not
/// a stored one: the view shows it worn whatever the role stored, and a stored custom id never applies.</para>
/// </summary>
public sealed partial class SocialOutfitService
{
    public const uint Sync = 5044, Equip = 83480, Refresh = 83481;
    internal const int UnlockAction = 349;
    // enum_SocialOutfitType (Lua_ChatDefine.lua): 1 head, 2 head frame, 3 bubble, 4 title, 5 honor, 6 card, 7 theme.
    private const int Head = 1, NoviceJob = 1000;
    // PBSocialOutfitStatus: 0 lock, 1 condition, 2 time limit, 3 permanent.
    private const int TimeLimit = 2, Permanent = 3;
    // ErrorCodeConfig 7056 "This cosmetic is already unlocked and cannot be obtained again through Repeat acquisition."
    // and 174 "Gender mismatch".
    public const int ErrAlreadyUnlocked = 7056, ErrSex = 174;
    private const string ExpiryKey = "social-outfit-expiry";

    /// <summary>The custom avatar heads a client that draws them owns besides <see cref="AvatarProtocol.Outfit"/>: the
    /// role's entries (CustomAvatarService.EntriesOf), and the one it wears (0: one of its own heads).</summary>
    internal readonly record struct CustomHeads(IReadOnlyList<long> Entries, long Worn);

    private readonly GameData _data;
    private readonly RoleStore _roles;
    private readonly CharacterService _character;
    private readonly Deadlines _deadlines;
    private readonly TimeProvider _clock;
    private readonly CustomAvatarService _avatars;

    public SocialOutfitService(GameData data, RoleStore roles, CharacterService character, Deadlines deadlines, TimeProvider clock,
        CustomAvatarService avatars)
    {
        this._data = data; this._roles = roles; this._character = character; this._deadlines = deadlines; this._clock = clock;
        this._avatars = avatars;
        character.JobChanged.Subscribe(s => s.Synced.ContainsKey(Sync) ? SyncAsync(s) : Task.CompletedTask);
        character.RegisterItemAction(UnlockAction, UseUnlockItemAsync);
    }

    private long Now => _clock.GetUtcNow().ToUnixTimeSeconds();

    public async Task LoginAsync(GameSession s)
    {
        var bytes = _roles.LoadSocialOutfit(s.Role!.Id);
        s.Social.SocialOutfit = bytes is { Length: > 0 } ? DBSocialOutfit.Parser.ParseFrom(bytes) : new DBSocialOutfit();
        await PruneAsync(s);
        await SyncAsync(s);
    }

    private Task SyncAsync(GameSession s)
    {
        ArmExpiry(s);
        return CharacterService.SyncAsync(s, Sync, View(_data, s.Role!.Sex, s.Progress?.Career ?? s.Role.Career, s.Social.SocialOutfit, Now, CustomOf(s)));
    }

    /// <summary>The custom avatar heads this player's client was offered by its last state, null when it does not draw
    /// them: its hooks add their config rows from that state and ask for 5044 again (83481) once they have.</summary>
    private CustomHeads? CustomOf(GameSession s)
    {
        if (!_avatars.Draws(s) || s.Role is not { } role) return null;
        var entries = s.Social.AvatarEntries;
        long worn = _avatars.WornEntryOf(role.Id);
        return new CustomHeads(entries, entries.Contains(worn) ? worn : 0);
    }

    /// <summary>The 5044 the client sees: the defaults, then the stored unlocks still in time and the worn choices.</summary>
    internal static DBSocialOutfit View(GameData data, int sex, int career, DBSocialOutfit? stored, long now, CustomHeads? custom = null)
    {
        var info = Build(data, sex, career);
        if (custom is { } heads)
            foreach (long id in heads.Entries.Append(AvatarProtocol.Outfit).Append(heads.Worn).Where(id => id != 0)) Own(info, Head, id);
        foreach (var (type, container) in stored?.SocialOutfitContainer ?? [])
            foreach (var (id, owned) in container.SocialOutfitInfos)
            {
                if (owned.Status == TimeLimit && owned.ExpireTimestamp <= now) continue;
                if (!info.SocialOutfitContainer.TryGetValue(type, out var into))
                    info.SocialOutfitContainer[type] = into = new DBSocialOutfitContainer();
                if (into.SocialOutfitInfos.TryGetValue(id, out var have) && have.Status == Permanent) continue;
                into.SocialOutfitInfos[id] = owned.Clone();
            }
        foreach (var (type, equip) in stored?.SocialOutfitEquip ?? [])
            if (info.SocialOutfitContainer.TryGetValue(type, out var container) && container.SocialOutfitInfos.ContainsKey(equip.CfgId)
                && !AvatarProtocol.IsEntry(equip.CfgId))
                info.SocialOutfitEquip[type] = new DBSocialOutfitEquip { CfgId = equip.CfgId };
        if (custom is { Worn: not 0 and var worn }) info.SocialOutfitEquip[Head] = new DBSocialOutfitEquip { CfgId = worn };
        return info;
    }

    /// <summary>
    /// Slot type to worn outfit, for another player's RoleAdditionBaseInfo.socialOutfitData. <paramref name="custom"/>: the
    /// custom avatar the role wears, given only to a viewer whose client draws them: the head is then
    /// <see cref="AvatarProtocol.Outfit"/> and the map also says which picture or NPC head
    /// (<see cref="AvatarProtocol.PictureKey"/>, <see cref="AvatarProtocol.NpcKey"/>).
    /// </summary>
    internal static SocialOutfitData Worn(GameData data, int sex, int career, DBSocialOutfit? stored, long now, CustomAvatarHead? custom = null)
    {
        var worn = new SocialOutfitData();
        foreach (var (type, equip) in View(data, sex, career, stored, now).SocialOutfitEquip)
            worn.SocialOutfit[type] = equip.CfgId;
        if (custom is not { } head) return worn;
        worn.SocialOutfit[Head] = AvatarProtocol.Outfit;
        if (head.Picture != 0) worn.SocialOutfit[AvatarProtocol.PictureKey] = head.Picture;
        else worn.SocialOutfit[AvatarProtocol.NpcKey] = head.Npc;
        return worn;
    }

    private static void Own(DBSocialOutfit info, int type, long id)
    {
        if (!info.SocialOutfitContainer.TryGetValue(type, out var container))
            info.SocialOutfitContainer[type] = container = new DBSocialOutfitContainer();
        container.SocialOutfitInfos[id] = new DBSocialOutfitInfo { CfgId = id, Status = Permanent };
    }

    private static DBSocialOutfit Build(GameData data, int sex, int career)
    {
        var rows = data.Table("SocialOutfitConfig").Values.ToList();
        bool SexOf(JsonElement r) => GameData.Int(r, "_iSex") is var rowSex && (rowSex == 0 || rowSex == sex);
        var info = new DBSocialOutfit();
        foreach (var group in rows.Where(r => GameData.Int(r, "_iIsDefaultWear") == 1 && SexOf(r)).GroupBy(r => (int)GameData.Int(r, "_iType")))
        {
            var worn = group.Key != Head ? group.First()
                : group.FirstOrDefault(r => GameData.Int(r, "_iJobID") == career) is { ValueKind: JsonValueKind.Object } own ? own
                : group.FirstOrDefault(r => GameData.Int(r, "_iJobID") == NoviceJob);
            if (worn.ValueKind == JsonValueKind.Object) info.SocialOutfitEquip[group.Key] = new DBSocialOutfitEquip { CfgId = GameData.Int(worn, "_iID") };
        }
        var owned = rows.Where(r => GameData.Int(r, "_iIsDefaultUnLock") == 1 && SexOf(r))
            .Select(r => ((int)GameData.Int(r, "_iType"), GameData.Int(r, "_iID")))
            .Concat(info.SocialOutfitEquip.Select(e => (e.Key, e.Value.CfgId))).Distinct();
        foreach (var (type, id) in owned) Own(info, type, id);
        return info;
    }

    // ------------------------------------------------------------------ 349 item unlock

    /// <summary>
    /// 349 UnlockSocialOutfit [349, SocialOutfitWearConfig id]: the wear row names the outfit (_iSocialOutfit) and its
    /// duration (_iTimeLimit seconds, -1 permanent: 50015/50019 are the two 24 h honors). An item may list one row per sex
    /// (1910003 Composer [[349,10003],[349,10004]], heads 100003 male and 100004 female): only the role's sex applies, and
    /// an item with none for it is ErrSex. The client checks nothing before 31323 and has no notice of its own: the 5044
    /// container diff raises "Successfully activated" (72015, LC_DAL_SocialOutfit :350-511). (inferred) An outfit already
    /// owned for good is refused with ErrAlreadyUnlocked, keeping the item; a timed one used again extends from its
    /// current end, and a permanent one replaces a timed one.
    /// </summary>
    private async Task<int> UseUnlockItemAsync(ItemActionUse use)
    {
        var s = use.Session;
        if (s.Social.SocialOutfit == null || s.Role == null) return ErrorCodes.FeatureUnavailable;
        if (use.Count != 1) return ErrorCodes.Parameter;
        var picks = new List<(int Type, long Id, long Seconds)>();
        bool anyRow = false;
        foreach (var effect in use.Effects)
        {
            if (effect.Length < 2 || _data.Row("SocialOutfitWearConfig", effect[1]) is not { } wear
                || _data.Row("SocialOutfitConfig", GameData.Int(wear, "_iSocialOutfit")) is not { } outfit) return ErrorCodes.ItemNoConfig;
            anyRow = true;
            if (GameData.Int(outfit, "_iSex") is var sex and not 0 && sex != s.Role.Sex) continue;
            picks.Add(((int)GameData.Int(outfit, "_iType"), GameData.Int(outfit, "_iID"), GameData.Int(wear, "_iTimeLimit")));
        }
        if (!anyRow) return ErrorCodes.ItemNoConfig;
        if (picks.Count == 0) return ErrSex;
        long now = Now;
        var view = View(_data, s.Role.Sex, s.Progress?.Career ?? s.Role.Career, s.Social.SocialOutfit, now);
        bool Permanently(int type, long id) => view.SocialOutfitContainer.TryGetValue(type, out var c)
            && c.SocialOutfitInfos.TryGetValue(id, out var o) && o.Status == Permanent;
        if (picks.All(p => Permanently(p.Type, p.Id))) return ErrAlreadyUnlocked;
        var next = s.Social.SocialOutfit.Clone();
        foreach (var (type, id, seconds) in picks.Where(p => !Permanently(p.Type, p.Id)))
        {
            if (!next.SocialOutfitContainer.TryGetValue(type, out var container))
                next.SocialOutfitContainer[type] = container = new DBSocialOutfitContainer();
            var current = container.SocialOutfitInfos.GetValueOrDefault(id);
            bool live = current is { Status: TimeLimit } && current.ExpireTimestamp > now;
            container.SocialOutfitInfos[id] = seconds < 0
                ? new DBSocialOutfitInfo { CfgId = id, Status = Permanent, UnlockTimestamp = now }
                : new DBSocialOutfitInfo
                {
                    CfgId = id, Status = TimeLimit, UnlockTimestamp = live ? current!.UnlockTimestamp : now,
                    ExpireTimestamp = (live ? current!.ExpireTimestamp : now) + seconds
                };
        }
        byte[] saved = next.ToByteArray();
        if (!await _character.CommitItemActionAsync(use, tx => tx.RoleBlob(s.Role.Id, "social_outfit", saved), () => s.Social.SocialOutfit = next,
            new { SocialOutfit = picks.Select(p => new[] { p.Type, p.Id, p.Seconds }).ToArray() })) return ErrorCodes.ItemsShort;
        await SyncAsync(s);
        return 0;
    }

    // ------------------------------------------------------------------ 83480 / 83481

    /// <summary>
    /// 83480 EquipSocialOutfitReq {cfgId, type}: the wear panels (UI_Sys_Chat_Wear_WidgetBaseCtrl._onButtonClick, the
    /// profile editor's bottom bar) send it for an unlocked outfit only (72007 "Outfit Not Yet Unlocked" otherwise). The
    /// reply handler is empty (LC_DAL_SocialOutfit._processEquip); the worn state reaches the client through the 5044
    /// socialOutfitEquip diff. (inferred) An outfit not owned, of another type or of the other sex is Parameter.
    /// </summary>
    public async Task EquipAsync(GameSession s, EquipSocialOutfitReq req)
    {
        using var held = await CharacterService.Lock(s);
        int err = s.Social.SocialOutfit == null || s.Role is not { } role ? ErrorCodes.FeatureUnavailable : await EquipHeldAsync(s, role, req);
        await s.SendGameAsync(Equip, new EquipSocialOutfitRes { Err = err });
        if (err == 0) await SyncAsync(s);
    }

    /// <summary>
    /// Wears the outfit, under the role's lock. Custom avatars (fork addition): one of the role's entries is worn through
    /// CustomAvatarService; a head of the client's own takes a custom avatar off first, whatever the client (inferred:
    /// the player chose that head); the bare <see cref="AvatarProtocol.Outfit"/> has no config row and is refused.
    /// </summary>
    private async Task<int> EquipHeldAsync(GameSession s, Role role, EquipSocialOutfitReq req)
    {
        await PruneAsync(s);
        int type = (int)req.Type;
        var custom = CustomOf(s);
        if (type == Head && custom is { } heads && heads.Entries.Contains(req.CfgId))
            return await _avatars.WearAsync(s, req.CfgId) ? 0 : ErrorCodes.Parameter;
        var view = View(_data, role.Sex, s.Progress?.Career ?? role.Career, s.Social.SocialOutfit, Now, custom is { } c ? c with { Worn = 0 } : null);
        if (!Configured(req.CfgId, type) || !view.SocialOutfitContainer.TryGetValue(type, out var owned) || !owned.SocialOutfitInfos.ContainsKey(req.CfgId))
            return ErrorCodes.Parameter;
        if (type == Head) await _avatars.TakeOffAsync(s);
        if (view.SocialOutfitEquip.GetValueOrDefault(type)?.CfgId != req.CfgId)
        {
            var next = s.Social.SocialOutfit!.Clone();
            next.SocialOutfitEquip[type] = new DBSocialOutfitEquip { CfgId = req.CfgId };
            await CommitAsync(s, next, "equip");
        }
        return 0;
    }

    /// <summary>An outfit of SocialOutfitConfig of that type.</summary>
    private bool Configured(long id, int type) => _data.Row("SocialOutfitConfig", id) is { } row && GameData.Int(row, "_iType") == type;

    /// <summary>83481 RefreshSocialOutfitReq: drops what ran out and sends 5044 again (no reply handler in the client).</summary>
    public async Task RefreshAsync(GameSession s)
    {
        using var held = await CharacterService.Lock(s);
        int err = s.Social.SocialOutfit == null ? ErrorCodes.FeatureUnavailable : 0;
        if (err == 0) await PruneAsync(s);
        await s.SendGameAsync(Refresh, new RefreshSocialOutfitRes { Err = err });
        if (err == 0) await SyncAsync(s);
    }

    // ------------------------------------------------------------------ expiry

    /// <summary>
    /// The client never drops a timed outfit by itself: the server removes it when it runs out and, if it was worn, the
    /// slot falls back to the default (View). A removable deadline at the earliest end, as MountService arms its own.
    /// </summary>
    private void ArmExpiry(GameSession s)
    {
        long next = s.Social.SocialOutfit?.SocialOutfitContainer.Values.SelectMany(c => c.SocialOutfitInfos.Values)
            .Where(o => o.Status == TimeLimit).Select(o => o.ExpireTimestamp).DefaultIfEmpty().Min() ?? 0;
        if (next == 0) _deadlines.Cancel(s, ExpiryKey);
        else _deadlines.Set(s, ExpiryKey, DateTimeOffset.FromUnixTimeSeconds(next), (session, due, lease, ct) => ExpireAsync(session, lease));
    }

    private async Task ExpireAsync(GameSession s, DeadlineLease lease)
    {
        using var held = await CharacterService.Lock(s);
        if (!_deadlines.IsCurrent(s, lease) || s.Social.SocialOutfit == null) return;
        await PruneAsync(s);
        await SyncAsync(s);
    }

    /// <summary>Removes the stored timed outfits that ran out, and a worn choice of one; the caller holds StateLock.</summary>
    private async Task PruneAsync(GameSession s)
    {
        long now = Now;
        var next = s.Social.SocialOutfit!.Clone();
        bool changed = false;
        foreach (var (type, container) in next.SocialOutfitContainer.ToArray())
        {
            foreach (var (id, owned) in container.SocialOutfitInfos.ToArray())
            {
                if (owned.Status != TimeLimit || owned.ExpireTimestamp > now) continue;
                container.SocialOutfitInfos.Remove(id);
                if (next.SocialOutfitEquip.GetValueOrDefault(type)?.CfgId == id) next.SocialOutfitEquip.Remove(type);
                changed = true;
            }
            if (container.SocialOutfitInfos.Count == 0) next.SocialOutfitContainer.Remove(type);
        }
        if (changed) await CommitAsync(s, next, "expire");
    }

    private async Task CommitAsync(GameSession s, DBSocialOutfit next, string action)
    {
        var transaction = _roles.NewTransaction();
        transaction.RoleBlob(s.Role!.Id, "social_outfit", next.ToByteArray());
        await _roles.CommitAsync(transaction, "social-outfit/" + action, _ => s.Social.SocialOutfit = next);
    }
}

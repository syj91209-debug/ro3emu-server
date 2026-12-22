using System.Globalization;
using System.Text;
using Romsg;
using Ro3Emu.ClientHooks;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Data.Config;

namespace Ro3Emu.Server.Game;

/// <summary>What became of a panel request about a custom avatar.</summary>
public enum CustomAvatarOutcome
{
    Done,
    /// <summary>The feature is off (Ro3Emu:CustomAvatars:Enabled).</summary>
    Disabled,
    NotYourRole,
    /// <summary>Not a 128x128 PNG <see cref="AvatarProtocol.Clean"/> keeps.</summary>
    BadPicture,
    /// <summary>A slot name <see cref="CustomAvatarService.CleanName"/> refuses.</summary>
    BadName,
    OverDailyLimit,
    /// <summary>Not a slot of 1 to <see cref="AvatarProtocol.Slots"/>, or one that holds no picture.</summary>
    NoSuchSlot,
    /// <summary>A monster the role has not killed often enough, or one without a head.</summary>
    NotEarned,
    /// <summary>Staff: no NPC with a head of that id, or no role of that name.</summary>
    Unknown,
}

/// <summary>A Codex monster whose head a role may wear and how often it killed it.</summary>
public readonly record struct CustomAvatarMonster(int Npc, int Kills);

/// <summary>The panel's side of custom avatars: an account's slots, its roles' choices, and the staff tools.</summary>
public sealed partial class CustomAvatarService
{
    /// <summary>The value of NPCConfig._iWildMonsters for a Codex monster (CardService.CountMonsterKill).</summary>
    private const long CodexMonster = 1;
    /// <summary>Characters (text elements) a slot name may have (inferred: the head list's label is short).</summary>
    public const int MaxNameLength = 12;

    /// <summary>The account's filled slots, by slot.</summary>
    public IReadOnlyList<CustomAvatarSlot> SlotsOf(string account) => _state.SlotsOf(account);

    /// <summary>The role's choice whatever the feature's state, for the panel.</summary>
    public CustomAvatarChoice? StoredChoiceOf(long role) => _state.ByRole.GetValueOrDefault(role);

    /// <summary>Every role that wears a custom avatar now and what it wears, by role id, for staff.</summary>
    public IReadOnlyList<(long Role, CustomAvatarHead Head)> Heads()
    {
        var state = _state;
        var heads = new List<(long, CustomAvatarHead)>();
        if (!Enabled) return heads;
        foreach (long role in state.ByRole.Keys.Order())
            if (state.HeadOf(role) is { } head) heads.Add((role, head));
        return heads;
    }

    /// <summary>The pictures <paramref name="account"/> uploaded this game day.</summary>
    public Task<int> UploadsTodayAsync(string account) =>
        accounts.ReadCustomAvatarUploadsAsync(account, GameCalendar.DayStart(clock).ToUnixTimeSeconds());

    /// <summary>A picture in one of <paramref name="account"/>'s slots (any picture for staff: null), for the panel.</summary>
    public Task<byte[]?> PictureOfAsync(string? account, long id) =>
        (account == null ? _state.Held.Contains(id) : _state.SlotsOf(account).Any(s => s.Image == id)) ? BytesAsync(id) : Task.FromResult<byte[]?>(null);

    /// <summary>
    /// Puts <paramref name="raw"/> (once <see cref="AvatarProtocol.Clean"/> passed it) in the account's slot
    /// <paramref name="slot"/>, named <paramref name="name"/> when one is given: the roles that wore the slot wear the new
    /// picture at once and nobody reviews it (owner decisions 2026-12-21). The picture the slot held goes. The picture the
    /// slot already holds changes nothing but the name and does not count against <see cref="CustomAvatarOptions.UploadsPerDay"/>.
    /// </summary>
    public async Task<CustomAvatarOutcome> UploadAsync(string account, int slot, byte[] raw, string? name = null)
    {
        if (!Enabled) return CustomAvatarOutcome.Disabled;
        if (slot is < 1 or > AvatarProtocol.Slots) return CustomAvatarOutcome.NoSuchSlot;
        string? named = string.IsNullOrWhiteSpace(name) ? null : CleanName(name);
        if (named == null && !string.IsNullOrWhiteSpace(name)) return CustomAvatarOutcome.BadName;
        if (AvatarProtocol.Clean(raw) is not { } png) return CustomAvatarOutcome.BadPicture;
        long id = AvatarProtocol.Id(png), day = GameCalendar.DayStart(clock).ToUnixTimeSeconds();
        var result = CustomAvatarUploadResult.OverDailyLimit;
        await ChangeAsync(async () =>
        {
            result = await accounts.UploadCustomAvatarAsync(new CustomAvatarUploadPlan(account, slot, id, png, named, Now, day, Options.UploadsPerDay));
            if (result == CustomAvatarUploadResult.OverDailyLimit) return null;
            Cache(id, png);
            return new Change(WearersOf(account, slot), [account], id);
        });
        return result == CustomAvatarUploadResult.OverDailyLimit ? CustomAvatarOutcome.OverDailyLimit : CustomAvatarOutcome.Done;
    }

    /// <summary>Names a filled slot; "" gives it the default name back.</summary>
    public async Task<CustomAvatarOutcome> RenameAsync(string account, int slot, string name)
    {
        if (!Enabled) return CustomAvatarOutcome.Disabled;
        if (CleanName(name) is not { } clean) return CustomAvatarOutcome.BadName;
        return await ChangeAsync(async () =>
            await accounts.RenameCustomAvatarAsync(new CustomAvatarRenamePlan(account, slot, clean, Now)) ? new Change([], [account]) : null)
            ? CustomAvatarOutcome.Done : CustomAvatarOutcome.NoSuchSlot;
    }

    /// <summary>Empties a slot: its picture goes, and the roles that wore it wear their own heads again.</summary>
    public async Task<CustomAvatarOutcome> DeleteAsync(string account, int slot)
    {
        if (!Enabled) return CustomAvatarOutcome.Disabled;
        return await ChangeAsync(async () =>
            await accounts.DeleteCustomAvatarSlotAsync(new CustomAvatarDeleteSlotPlan(account, slot)) is { Found: true } removed
                ? new Change(removed.Roles, [account]) : null)
            ? CustomAvatarOutcome.Done : CustomAvatarOutcome.NoSuchSlot;
    }

    /// <summary>The role wears the account's slot <paramref name="slot"/>, a Codex monster's head it earned
    /// (<paramref name="npc"/>), or its own head (both 0): the same choice as among its head outfits in game.</summary>
    public async Task<CustomAvatarOutcome> ChooseAsync(string account, long role, int slot, int npc)
    {
        if (await RefuseAsync(account, role) is { } refused) return refused;
        if (slot is < 0 or > AvatarProtocol.Slots || slot != 0 && npc != 0) return CustomAvatarOutcome.NoSuchSlot;
        if (npc != 0 && !(await EarnedMonstersAsync(role)).Any(m => m.Npc == npc)) return CustomAvatarOutcome.NotEarned;
        return await WriteWearAsync(role, account, slot, npc) ? CustomAvatarOutcome.Done : CustomAvatarOutcome.NoSuchSlot;
    }

    /// <summary>
    /// A slot's name as it is kept: trimmed, at most <see cref="MaxNameLength"/> characters and
    /// <see cref="AvatarProtocol.MaxNameBytes"/> UTF-8 bytes, without control characters (inferred limits); null when it
    /// breaks them. "" stands for the default name.
    /// </summary>
    public static string? CleanName(string name)
    {
        name = name.Trim();
        return name.Any(char.IsControl) || new StringInfo(name).LengthInTextElements > MaxNameLength
            || Encoding.UTF8.GetByteCount(name) > AvatarProtocol.MaxNameBytes ? null : name;
    }

    private List<long> WearersOf(string account, int slot) =>
        [.. _state.ByRole.Values.Where(c => c.Slot == slot && c.Account == account).Select(c => c.RoleId)];

    /// <summary>
    /// The Codex monsters (NPCConfig._iWildMonsters 1) with a head (_kHeadIcon) the role killed at least
    /// <see cref="CustomAvatarOptions.MonsterKills"/> times, most killed first: the Monster Codex's own kill counts
    /// (DBLibraryInfo.monsters, CardService.CountMonsterKill). The threshold is the owner's (2026-12-21).
    /// </summary>
    public async Task<IReadOnlyList<CustomAvatarMonster>> EarnedMonstersAsync(long role) => [.. Earned(await KillsAsync(role))];

    private IEnumerable<CustomAvatarMonster> Earned(Dictionary<int, int> kills) =>
        kills.Where(k => k.Value >= Options.MonsterKills && Wearable(k.Key, codex: true))
            .OrderByDescending(k => k.Value).ThenBy(k => k.Key).Select(k => new CustomAvatarMonster(k.Key, k.Value));

    /// <summary>The role's Monster Codex kills: an online role's live library, else the saved one (field kills are saved by
    /// the field checkpoint, so a role still online may have a few more).</summary>
    private async Task<Dictionary<int, int>> KillsAsync(long role)
    {
        var online = await loop.InvokeAsync(() => Task.FromResult(sessions.ByRole(role)?.Profile.Library is { } live ? Kills(live) : null));
        if (online != null) return online;
        var blob = await accounts.ReadPanelAsync<byte[]?>(new RoleBlobReadPlan(role, "library"));
        return blob is { Length: > 0 } ? Kills(DBLibraryInfo.Parser.ParseFrom(blob)) : [];
    }

    private static Dictionary<int, int> Kills(DBLibraryInfo library) => library.Monsters.ToDictionary(m => m.Key, m => m.Value.KillCount);

    /// <summary>An NPC whose head the client can draw: a _kHeadIcon, and for a player's choice a Codex monster.</summary>
    private bool Wearable(int npc, bool codex) =>
        NPCConfig.Get(data, npc) is { } row && !string.IsNullOrEmpty(row.HeadIcon) && (!codex || row.WildMonsters == CodexMonster);

    /// <summary>Why the account may not change this role's avatar, or null.</summary>
    private async Task<CustomAvatarOutcome?> RefuseAsync(string account, long role)
    {
        if (!Enabled) return CustomAvatarOutcome.Disabled;
        return (await roles.ForAccountAsync(account)).Exists(r => r.Id == role) ? null : CustomAvatarOutcome.NotYourRole;
    }

    // ------------------------------------------------------------------ staff

    /// <summary>Staff take a picture down: it leaves every slot that held it and the roles wearing it go back to their own
    /// heads. How many roles wore it, or null when no slot held it; audited.</summary>
    public async Task<int?> TakeDownAsync(string admin, long picture)
    {
        int? taken = null;
        await ChangeAsync(async () =>
        {
            string[] owners = [.. _state.ByAccount.Where(a => a.Value.Any(s => s.Image == picture)).Select(a => a.Key)];
            var removed = await accounts.TakeDownCustomAvatarAsync(new CustomAvatarTakeDownPlan(picture, admin, Now));
            _pictures.TryRemove(picture, out _);
            if (!removed.Found) return null;
            taken = removed.Roles.Count;
            return new Change(removed.Roles, owners);
        });
        return taken;
    }

    /// <summary>
    /// Staff give a role an NPC's head (any NPC with a _kHeadIcon): for a role nobody plays, such as the AI ops persona
    /// (AiPersona), which cannot choose one in game. 0 gives it its own head back; audited.
    /// </summary>
    public async Task<CustomAvatarOutcome> SetStaffAvatarAsync(string admin, string roleName, int npc)
    {
        if (!Enabled) return CustomAvatarOutcome.Disabled;
        if (await roles.FindByNameAsync(roleName) is not { } role || npc != 0 && !Wearable(npc, codex: false)) return CustomAvatarOutcome.Unknown;
        await WriteWearAsync(role.Id, role.Account, 0, npc, admin, AdminAudit.Character(role.Name, role.Id));
        return CustomAvatarOutcome.Done;
    }
}

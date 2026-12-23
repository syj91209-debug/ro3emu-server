using System.Globalization;
using Microsoft.Extensions.Options;
using Ro3Emu.ClientHooks;
using Ro3Emu.Panel;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Data;
using Ro3Emu.Server.Data.Config;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Server.Http;

/// <summary>
/// Custom avatars on the web panel (CustomAvatarService, docs/systems/custom-avatars.md): the account's picture slots, its
/// characters with what they wear and may wear, and the staff tools; the service's refusals become the panel's 400 answers.
/// </summary>
public sealed class PanelAvatars(CustomAvatarService avatars, RoleStore roles, PanelBackend panel, GameData data,
    IOptions<ServerOptions> options) : IPanelAvatars
{
    /// <summary>Characters the staff list names, past which it shows ids.</summary>
    private const int NamedWorn = 500;

    private CustomAvatarOptions Options => options.Value.CustomAvatars;

    public async Task<PanelAvatarPage?> PageAsync(string account)
    {
        if (!avatars.Enabled) return null;
        var filled = avatars.SlotsOf(account);
        var slots = new List<PanelAvatarSlot>();
        for (int slot = 1; slot <= AvatarProtocol.Slots; slot++)
            slots.Add(filled.FirstOrDefault(s => s.Slot == slot) is { } held ? new(slot, Hex(held.Image), held.Name) : new(slot, "", ""));
        var characters = new List<PanelAvatarCharacter>();
        foreach (var role in await roles.ForAccountAsync(account)) characters.Add(await CharacterAsync(role));
        int left = Math.Max(0, Options.UploadsPerDay - await avatars.UploadsTodayAsync(account));
        return new(left, Options.UploadsPerDay, Options.MonsterKills, slots, characters);
    }

    private async Task<PanelAvatarCharacter> CharacterAsync(Role role)
    {
        var choice = avatars.StoredChoiceOf(role.Id);
        var earned = await avatars.EarnedMonstersAsync(role.Id);
        int npc = choice?.Npc ?? 0;
        return new(role.Id, role.Name, role.Level, choice?.Slot ?? 0, npc, NpcName(npc), NpcIcon(npc),
            [.. earned.Select(m => new PanelAvatarMonster(m.Npc, NpcName(m.Npc), NpcIcon(m.Npc), m.Kills))]);
    }

    public async Task<PanelAvatarPage> UploadAsync(string account, int slot, byte[] png, string? name) =>
        await PageAfterAsync(account, await avatars.UploadAsync(account, slot, png, name));

    public async Task<PanelAvatarPage> RenameAsync(string account, int slot, string name) =>
        await PageAfterAsync(account, await avatars.RenameAsync(account, slot, name));

    public async Task<PanelAvatarPage> DeleteAsync(string account, int slot) =>
        await PageAfterAsync(account, await avatars.DeleteAsync(account, slot));

    public async Task<PanelAvatarPage> ChooseAsync(string account, long character, int slot, int monster) =>
        await PageAfterAsync(account, await avatars.ChooseAsync(account, character, slot, monster));

    private async Task<PanelAvatarPage> PageAfterAsync(string account, CustomAvatarOutcome outcome)
    {
        Check(outcome);
        return await PageAsync(account) ?? throw Refused(CustomAvatarOutcome.Disabled);
    }

    public async Task<byte[]?> PictureAsync(string? account, string picture) =>
        TryParse(picture, out long id) ? await avatars.PictureOfAsync(account, id) : null;

    public async Task<byte[]?> WornPictureAsync(string picture) => TryParse(picture, out long id) ? await avatars.PictureAsync(id) : null;

    public async Task<IReadOnlyList<PanelAvatarWorn>?> WornAsync()
    {
        if (!avatars.Enabled) return null;
        var worn = new List<PanelAvatarWorn>();
        foreach (var (role, head) in avatars.Heads())
        {
            string name = worn.Count < NamedWorn ? (await roles.GetAsync(role))?.Name ?? "" : "";
            worn.Add(new(role, name, head.Picture != 0 ? Hex(head.Picture) : "", head.Npc, NpcName(head.Npc), NpcIcon(head.Npc)));
        }
        return worn;
    }

    public async Task<int> TakeDownAsync(string admin, string picture)
    {
        if (!avatars.Enabled) throw Refused(CustomAvatarOutcome.Disabled);
        if (!TryParse(picture, out long id) || await avatars.TakeDownAsync(admin, id) is not { } taken)
            throw new PanelRefusalException("That picture is not in the library.");
        return taken;
    }

    public async Task SetStaffAvatarAsync(string admin, string character, int npc) =>
        Check(await avatars.SetStaffAvatarAsync(admin, character, npc));

    private string NpcName(int npc) => avatars.NpcName(npc);

    private string NpcIcon(int npc) => npc != 0 && NPCConfig.Get(data, npc) is { } row ? panel.HeadIcon(row.HeadIcon) : "";

    internal static string Hex(long id) => ((ulong)id).ToString("x16", CultureInfo.InvariantCulture);

    private static bool TryParse(string text, out long id) => AvatarProtocol.TryParseFileName(text + ".png", out id);

    private static void Check(CustomAvatarOutcome outcome)
    {
        if (outcome != CustomAvatarOutcome.Done) throw Refused(outcome);
    }

    private static PanelRefusalException Refused(CustomAvatarOutcome outcome) => new(outcome switch
    {
        CustomAvatarOutcome.Disabled => "Custom avatars are turned off on this server.",
        CustomAvatarOutcome.NotYourRole => "Choose one of your own characters.",
        CustomAvatarOutcome.BadPicture => "The picture must be a 128x128 PNG.",
        CustomAvatarOutcome.BadName => "A name may have up to 12 characters and no control characters.",
        CustomAvatarOutcome.OverDailyLimit => "You have uploaded as many pictures as you may today.",
        CustomAvatarOutcome.NotEarned => "This character has not killed that monster often enough.",
        CustomAvatarOutcome.Unknown => "No such character, or that NPC has no head picture.",
        _ => "That slot holds no picture.",
    });
}

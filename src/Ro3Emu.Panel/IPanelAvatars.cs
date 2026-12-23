namespace Ro3Emu.Panel;

/// <summary>
/// Custom avatars on the panel (docs/systems/custom-avatars.md, a fork addition): an account keeps up to three pictures of
/// its own in named slots, and each of its characters wears one of them, the head of a Codex monster it has killed often
/// enough, or its own head; staff take a picture down or give a character nobody plays an NPC's head. Refusals are
/// <see cref="PanelRefusalException"/>s. Picture ids travel as their 16 hex digits.
/// </summary>
public interface IPanelAvatars
{
    /// <summary>The account's slots and characters; null while the feature is off.</summary>
    Task<PanelAvatarPage?> PageAsync(string account);

    /// <summary>Puts <paramref name="png"/> (a 128x128 PNG) in slot <paramref name="slot"/> (1 to 3), replacing what it held,
    /// named <paramref name="name"/> when one is given: the characters wearing the slot wear it at once; nobody reviews it.</summary>
    Task<PanelAvatarPage> UploadAsync(string account, int slot, byte[] png, string? name);

    /// <summary>Names a filled slot; "" gives it its default name.</summary>
    Task<PanelAvatarPage> RenameAsync(string account, int slot, string name);

    /// <summary>Empties a slot; the characters wearing it wear their own heads again.</summary>
    Task<PanelAvatarPage> DeleteAsync(string account, int slot);

    /// <summary>The character wears slot <paramref name="slot"/>, a monster head it earned, or its own head (both 0).</summary>
    Task<PanelAvatarPage> ChooseAsync(string account, long character, int slot, int monster);

    /// <summary>A picture in the account's slots (any picture when <paramref name="account"/> is null: staff); null otherwise.</summary>
    Task<byte[]?> PictureAsync(string? account, string picture);

    /// <summary>A picture some character wears now, for the public pages; null for any other, so one taken down is gone.</summary>
    Task<byte[]?> WornPictureAsync(string picture);

    /// <summary>Staff: every character's custom avatar now; null while the feature is off.</summary>
    Task<IReadOnlyList<PanelAvatarWorn>?> WornAsync();

    /// <summary>Staff: the picture leaves every slot that held it and every character wearing it goes back to its own head.
    /// How many characters wore it; audited.</summary>
    Task<int> TakeDownAsync(string admin, string picture);

    /// <summary>Staff: the character (by name) wears NPC <paramref name="npc"/>'s head, for a character nobody plays; 0
    /// gives it its own head back. Audited.</summary>
    Task SetStaffAvatarAsync(string admin, string character, int npc);
}

/// <param name="UploadsLeft">Pictures the account may still upload today (the game day).</param>
/// <param name="MonsterKills">Kills of one Codex monster a character needs to wear its head.</param>
/// <param name="Slots">Every slot, filled or not, by slot.</param>
public sealed record PanelAvatarPage(int UploadsLeft, int UploadsPerDay, int MonsterKills, IReadOnlyList<PanelAvatarSlot> Slots,
    IReadOnlyList<PanelAvatarCharacter> Characters);

/// <param name="Picture">The picture it holds, "" when empty.</param>
/// <param name="Name">The name the player gave it, "" for the default.</param>
public sealed record PanelAvatarSlot(int Slot, string Picture, string Name);

/// <param name="Slot">The slot it wears (0 none), or <paramref name="Monster"/> the monster whose head.</param>
/// <param name="Monsters">The Codex monsters whose head it earned, most killed first.</param>
public sealed record PanelAvatarCharacter(long Id, string Name, int Level, int Slot, int Monster, string MonsterName,
    string MonsterIcon, IReadOnlyList<PanelAvatarMonster> Monsters);

public sealed record PanelAvatarMonster(int Id, string Name, string Icon, int Kills);

public sealed record PanelAvatarWorn(long Character, string Name, string Picture, int Npc, string NpcName, string NpcIcon);

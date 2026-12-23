using Google.Protobuf;
using Ro3Emu.Panel;
using Ro3Emu.Server.Accounts.Persistence;
using Ro3Emu.Server.Data.Config;
using Ro3Emu.Server.Game;
using Romsg;

namespace Ro3Emu.Server.Http;

/// <summary>
/// The head pictures the website shows players with (a fork addition, the owner's decision of 2026-12-23): what the game
/// shows of a character. A custom avatar comes first (CustomAvatarService: the player's own picture or a monster's head),
/// then the head outfit it wears (SocialOutfitService.View, SocialOutfitConfig._kResource1, the heads/ pictures of the
/// data export), then its class emblem.
/// </summary>
public sealed partial class PanelBackend
{
    /// <summary>SocialOutfitConfig._iType 1, a head.</summary>
    private const int HeadOutfit = 1;

    /// <summary>The worn pictures' public address (PanelSite, /avatars/&lt;16 hex digits&gt;.png).</summary>
    private const string AvatarPath = "/avatars/";

    /// <summary>A character whose head a page shows.</summary>
    private readonly record struct Face(long Role, int Career);

    private OnlineRow[]? _facesOf;
    private Task<Dictionary<long, string>>? _onlineFaces;

    /// <summary>The heads of the characters online, read once per online list (<see cref="OnlineTtl"/>).</summary>
    private Task<Dictionary<long, string>> OnlineFacesAsync(OnlineRow[] rows)
    {
        lock (_gate)
        {
            if (_onlineFaces == null || !ReferenceEquals(_facesOf, rows) || _onlineFaces.IsFaulted || _onlineFaces.IsCanceled)
            {
                _facesOf = rows;
                _onlineFaces = FacesAsync([.. rows.Select(r => new Face(r.RoleId, r.Career))]);
            }
            return _onlineFaces;
        }
    }

    /// <summary>Each character's head picture address; "" when the server has no picture for it.</summary>
    private async Task<Dictionary<long, string>> FacesAsync(IReadOnlyList<Face> faces)
    {
        var found = new Dictionary<long, string>();
        foreach (var face in faces)
            if (CustomFace(face.Role) is { Length: > 0 } picture) found[face.Role] = picture;
        long[] own = [.. faces.Select(f => f.Role).Where(id => !found.ContainsKey(id)).Distinct()];
        var worn = await accounts.ReadPanelAsync<Dictionary<long, PanelRoleHead>>(new PanelRoleHeadsRead(own));
        foreach (var face in faces)
            if (!found.ContainsKey(face.Role)) found[face.Role] = OwnFace(face.Career, worn.GetValueOrDefault(face.Role));
        return found;
    }

    private async Task<string> FaceAsync(long role, int career) => (await FacesAsync([new Face(role, career)]))[role];

    private string CustomFace(long role) => avatars.HeadOf(role) switch
    {
        { Picture: not 0 and var picture } => AvatarPath + PanelAvatars.Hex(picture) + ".png",
        { Npc: not 0 and var npc } when NPCConfig.Get(data, npc) is { } row => HeadIcon(row.HeadIcon),
        _ => "",
    };

    private string OwnFace(int career, PanelRoleHead? stored)
    {
        var outfit = SocialOutfitService.View(data, stored?.Sex ?? 0, career, Outfit(stored?.Outfit), Now);
        string head = outfit.SocialOutfitEquip.GetValueOrDefault(HeadOutfit) is { } worn && SocialOutfitConfig.Get(data, worn.CfgId) is { } row
            ? Image("heads", row.Resource1) : "";
        return head.Length > 0 ? head : ClassIcon(career);
    }

    private static DBSocialOutfit? Outfit(byte[]? blob)
    {
        if (blob is not { Length: > 0 }) return null;
        try { return DBSocialOutfit.Parser.ParseFrom(blob); }
        catch (InvalidProtocolBufferException) { return null; } // unreadable: the class's own head
    }
}

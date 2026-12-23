using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;

namespace Ro3Emu.Panel;

/// <summary>
/// Custom avatars (docs/systems/custom-avatars.md, <see cref="IPanelAvatars"/>): the player fills, names or empties one of
/// three picture slots with a picture the page cropped to 128x128, and has each character wear a slot, a monster head it
/// earned or its own head; staff take a picture down or give a character an NPC's head. The server checks the picture,
/// the slot, the character and what it earned.
/// </summary>
public sealed partial class PanelSite
{
    /// <summary>The largest upload body: a picture of at most 96 KB (AvatarProtocol.MaxBytes) as base64 in JSON.</summary>
    private const int MaxAvatarBody = 160 * 1024;

    internal sealed record AvatarUploadForm(int Slot, string? Png, string? Name);
    internal sealed record AvatarSlotForm(int Slot, string? Name);
    internal sealed record AvatarChoiceForm(long Character, int Slot, int Monster);
    internal sealed record AvatarTakeDownForm(string? Picture);
    internal sealed record AvatarStaffForm(string? Character, int Npc);

    private IEnumerable<Route> AvatarRoutes() =>
    [
        Get("/api/account/avatar", Access.Player, MyAvatarsAsync),
        Post("/api/account/avatar", Access.Player, ChooseAvatarAsync),
        Post("/api/account/avatar/upload", Access.Player, UploadAvatarAsync),
        Post("/api/account/avatar/rename", Access.Player, RenameAvatarAsync),
        Post("/api/account/avatar/delete", Access.Player, DeleteAvatarAsync),
        Get("/api/account/avatar/picture/{}", Access.Player, call => AvatarPictureAsync(call, call.Signed)),
        Get("/api/admin/avatars", Access.Moderator, WornAvatarsAsync),
        Get("/api/admin/avatars/picture/{}", Access.Moderator, call => AvatarPictureAsync(call, null)),
        Post("/api/admin/avatars/take-down", Access.Moderator, TakeDownAvatarAsync),
        Post("/api/admin/avatars/staff", Access.Gm, StaffAvatarAsync),
    ];

    /// <summary>A worn picture's public address; the id is its 16 hex digits.</summary>
    [GeneratedRegex(@"^/avatars/(?<picture>[0-9a-f]{16})\.png$")]
    private static partial Regex AvatarFile();

    /// <summary>
    /// A custom avatar some character wears now, for the public pages. (inferred) Browsers keep it five minutes, so a
    /// picture staff take down is soon gone everywhere.
    /// </summary>
    private async Task SendAvatarAsync(HttpContext context, string picture)
    {
        var response = context.Response;
        byte[]? png = await _avatars.WornPictureAsync(picture);
        if (png == null)
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            response.Headers.CacheControl = "no-cache";
            return;
        }
        response.Headers.CacheControl = "public, max-age=300";
        response.ContentType = "image/png";
        response.ContentLength = png.Length;
        if (!HttpMethods.IsHead(context.Request.Method)) await response.Body.WriteAsync(png, context.RequestAborted);
    }

    private async Task<Reply> MyAvatarsAsync(Call call) =>
        await _avatars.PageAsync(call.Signed) is { } page ? Reply.Ok(page) : AvatarsOff();

    private async Task<Reply> ChooseAvatarAsync(Call call)
    {
        if (await BodyAsync<AvatarChoiceForm>(call) is not { Character: > 0, Slot: >= 0, Monster: >= 0 } form) return Bad("Choose a character.");
        return Reply.Ok(await _avatars.ChooseAsync(call.Signed, form.Character, form.Slot, form.Monster));
    }

    private async Task<Reply> UploadAvatarAsync(Call call)
    {
        if (await BodyAsync<AvatarUploadForm>(call, MaxAvatarBody) is not { Slot: > 0, Png: { Length: > 0 } text } form)
            return Bad("Choose a slot and a picture.");
        byte[] png;
        try { png = Convert.FromBase64String(text); }
        catch (FormatException) { return Bad("The picture must be a 128x128 PNG."); }
        return Reply.Ok(await _avatars.UploadAsync(call.Signed, form.Slot, png, form.Name));
    }

    private async Task<Reply> RenameAvatarAsync(Call call) =>
        await BodyAsync<AvatarSlotForm>(call) is { Slot: > 0 } form
            ? Reply.Ok(await _avatars.RenameAsync(call.Signed, form.Slot, form.Name ?? "")) : Bad("Choose a slot.");

    private async Task<Reply> DeleteAvatarAsync(Call call) =>
        await BodyAsync<AvatarSlotForm>(call) is { Slot: > 0 } form ? Reply.Ok(await _avatars.DeleteAsync(call.Signed, form.Slot)) : Bad("Choose a slot.");

    /// <summary>A picture as image/png: the account's own, or any for staff (<paramref name="account"/> null).</summary>
    private async Task<Reply> AvatarPictureAsync(Call call, string? account)
    {
        if (await _avatars.PictureAsync(account, call.Args[0]) is not { } png)
            return Reply.Error(StatusCodes.Status404NotFound, "That picture is not in the library.");
        var response = call.Context.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "image/png";
        response.ContentLength = png.Length;
        await response.Body.WriteAsync(png, call.Context.RequestAborted);
        return Reply.Sent;
    }

    private async Task<Reply> WornAvatarsAsync(Call call) =>
        await _avatars.WornAsync() is { } worn ? Reply.Ok(new { worn }) : AvatarsOff();

    private async Task<Reply> TakeDownAvatarAsync(Call call)
    {
        if (await BodyAsync<AvatarTakeDownForm>(call) is not { Picture: { Length: > 0 } picture }) return Bad("Choose a picture.");
        return Reply.Ok(new { characters = await _avatars.TakeDownAsync(call.Signed, picture) });
    }

    private async Task<Reply> StaffAvatarAsync(Call call)
    {
        if (await BodyAsync<AvatarStaffForm>(call) is not { Character: { Length: > 0 } name, Npc: >= 0 } form)
            return Bad("Give a character name and an NPC id (0 takes it off).");
        await _avatars.SetStaffAvatarAsync(call.Signed, name.Trim(), form.Npc);
        return Reply.Ok(new { done = true });
    }

    private static Reply AvatarsOff() => Reply.Error(StatusCodes.Status404NotFound, "Custom avatars are turned off on this server.");
}

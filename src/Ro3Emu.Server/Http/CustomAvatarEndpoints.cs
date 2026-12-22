using Microsoft.AspNetCore.Builder;
using Ro3Emu.ClientHooks;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Server.Http;

/// <summary>
/// The custom avatar library for launchers (docs/systems/custom-avatars.md, a fork addition): at each start the
/// launcher lists the pictures roles wear and downloads the ones it lacks into the client's avatar folder, so the hooks
/// draw them without fetching each in game (77092). Only pictures some role wears are listed or served; a picture's
/// name is its content hash (AvatarProtocol.FileName), so a copy never goes stale. 404 while the feature is off.
/// </summary>
public static class CustomAvatarEndpoints
{
    public const string ListPath = "/ro3emu/avatars";

    public static void Map(WebApplication app)
    {
        app.MapGet(ListPath, (CustomAvatarService avatars) => avatars.Enabled
            ? Results.Json(new { pictures = avatars.PicturesInUse.Select(AvatarProtocol.FileName).Order(StringComparer.Ordinal).ToArray() })
            : Results.NotFound());
        app.MapGet(ListPath + "/{name}", async (string name, HttpResponse response, CustomAvatarService avatars) =>
        {
            if (!AvatarProtocol.TryParseFileName(name, out long id) || await avatars.PictureAsync(id) is not { } png) return Results.NotFound();
            response.Headers.CacheControl = "public, max-age=31536000, immutable";
            return Results.File(png, "image/png");
        });
    }
}

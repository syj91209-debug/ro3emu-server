using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using Ro3Emu.ClientHooks;

namespace Ro3Emu.Launcher;

/// <summary>
/// The joined server's custom avatar library (docs/systems/custom-avatars.md; fork addition, the owner's decision of
/// 2026-12-21: the launcher updates it at every start). The server lists the pictures roles wear (GET /ro3emu/avatars,
/// CustomAvatarEndpoints); the ones the client's avatar folder lacks are downloaded, so the hooks draw them at once
/// instead of asking the server for each in game (77092). A picture is named by its content hash
/// (AvatarProtocol.FileName), so a kept copy never goes stale, and one the list no longer names (taken down, or worn by
/// nobody) is removed. Each download is checked against its name and size and written whole (a .part file moved in),
/// so the game never reads half a picture. Files of other names in the folder stay.
/// </summary>
public sealed class AvatarLibrary(HttpClient http, string server)
{
    public const string ListPath = "/ro3emu/avatars";

    /// <summary>The most pictures one list is read for (inferred: far more than a realm's roles wear).</summary>
    public const int MaxPictures = 4096;

    const string Partial = ".part";

    public sealed record Result(int Added, int Removed);

    /// <summary>The folder the hooks read pictures from: &lt;client&gt;\ro3emu\avatars, beside the hooks' other files.</summary>
    public static string Folder(string client) => Path.Combine(client, "ro3emu", "avatars");

    /// <summary>
    /// Brings <paramref name="client"/>'s avatar folder in line with the server's list. Null when the server has no
    /// library (404: the feature is off), and then nothing changes. A failed request throws (HttpRequestException,
    /// InvalidDataException); the pictures downloaded until then are kept.
    /// </summary>
    public async Task<Result?> SyncAsync(string client, CancellationToken ct)
    {
        var listed = await ListAsync(ct);
        if (listed == null) return null;
        string dir = Folder(client);
        Directory.CreateDirectory(dir);
        int added = 0;
        foreach (var (name, id) in listed)
        {
            string path = Path.Combine(dir, name);
            if (!File.Exists(path) && await DownloadAsync(name, id, path, ct)) added++;
        }
        return new Result(added, Prune(dir, listed));
    }

    /// <summary>The pictures the server lists, by file name; null when it has no library.</summary>
    async Task<Dictionary<string, long>?> ListAsync(CancellationToken ct)
    {
        using var response = await http.GetAsync(server + ListPath, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(ct));
    }

    /// <summary>
    /// {"pictures": ["&lt;16 hex digits&gt;.png", ...]}: the well-formed names, at most <see cref="MaxPictures"/>, others
    /// skipped. InvalidDataException when there is no such list.
    /// </summary>
    internal static Dictionary<string, long> Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("pictures", out var list)
                || list.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("The avatar list has no pictures.");
            Dictionary<string, long> names = new(StringComparer.Ordinal);
            foreach (var item in list.EnumerateArray().Take(MaxPictures))
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } name && AvatarProtocol.TryParseFileName(name, out long id))
                    names.TryAdd(name, id);
            }
            return names;
        }
        catch (JsonException e)
        {
            throw new InvalidDataException("The avatar list cannot be read: " + e.Message, e);
        }
    }

    /// <summary>One picture into <paramref name="path"/>; false when the server no longer has it or sends something else.</summary>
    async Task<bool> DownloadAsync(string name, long id, string path, CancellationToken ct)
    {
        using var response = await http.GetAsync(server + ListPath + "/" + name, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return false; // taken down since the list was read
        response.EnsureSuccessStatusCode();
        byte[]? png = await ReadAsync(response.Content, ct);
        if (png == null || AvatarProtocol.Id(png) != id) return false;
        string part = path + Partial;
        await File.WriteAllBytesAsync(part, png, ct);
        File.Move(part, path, overwrite: true);
        return true;
    }

    /// <summary>The body, or null when it is larger than a picture can be (AvatarProtocol.MaxBytes).</summary>
    static async Task<byte[]?> ReadAsync(HttpContent content, CancellationToken ct)
    {
        if (content.Headers.ContentLength > AvatarProtocol.MaxBytes) return null;
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var body = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (body.Length + read > AvatarProtocol.MaxBytes) return null;
            body.Write(buffer, 0, read);
        }
        return body.ToArray();
    }

    /// <summary>Removes the pictures <paramref name="listed"/> no longer names and half-written downloads; a file the game holds open stays until the next start.</summary>
    static int Prune(string dir, Dictionary<string, long> listed)
    {
        int removed = 0;
        foreach (string file in Directory.GetFiles(dir))
        {
            string name = Path.GetFileName(file);
            bool partial = name.EndsWith(Partial, StringComparison.Ordinal);
            string picture = partial ? name[..^Partial.Length] : name;
            if (!AvatarProtocol.TryParseFileName(picture, out _) || (!partial && listed.ContainsKey(name))) continue;
            try
            {
                File.Delete(file);
                removed++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return removed;
    }
}

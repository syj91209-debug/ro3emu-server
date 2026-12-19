using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ro3Emu.Launcher;

/// <summary>
/// The updates of a launcher for one server's players (launcher.json "updates": <see cref="LauncherConfig.UpdateFeed"/>;
/// fork addition, the owner's decision of 2026-12-20). The feed's update.json lists every file the launcher ships, as a
/// path under the launcher's folder with its size and SHA-256; each file is served as files/&lt;sha256&gt; beside it:
/// <code>{ "version": "1.0.48", "files": [ { "path": "client/Ro3Emu.ClientHooks.dll", "size": 123, "sha256": "…" } ] }</code>
/// Only the files whose content differs from the installed ones are downloaded, checked against the list and swapped in
/// like a release (<see cref="GitHubReleases.SwapIn"/>). The content decides, not the version, which is only shown: a
/// feed whose files are already installed never starts an update.
/// </summary>
public sealed partial class ServerUpdates(HttpClient http, Uri feed)
{
    public const string FeedFile = "update.json";
    const string Staging = ".update";
    const int MaxFiles = 256;
    const long MaxFileSize = 1L << 30;

    public sealed record Feed(string Version, List<FeedEntry> Files);

    public sealed record FeedEntry(string Path, long Size, string Sha256);

    /// <summary>A path of letters, digits, '_', '-' and '.' in '/'-separated parts, none of them starting with '.'.</summary>
    [GeneratedRegex(@"^(?:[A-Za-z0-9_\-][A-Za-z0-9_.\-]*/)*[A-Za-z0-9_\-][A-Za-z0-9_.\-]*$")]
    private static partial Regex SafePath();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256Hex();

    /// <summary>The feed's update.json, fetched within <paramref name="ct"/>.</summary>
    public async Task<Feed> LoadAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(feed, FeedFile));
        request.Headers.UserAgent.ParseAdd("RO3Emu-Launcher");
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(ct));
    }

    /// <summary>update.json, refused whole (InvalidDataException) when one entry is not a safe path with a size and a SHA-256.</summary>
    internal static Feed Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            if (!root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array || files.GetArrayLength() > MaxFiles)
                throw new InvalidDataException("The update list has no list of files.");
            List<FeedEntry> entries = [.. files.EnumerateArray().Select(Entry)];
            if (entries.Select(e => e.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Count)
                throw new InvalidDataException("The update list names a file twice.");
            return new Feed(version.Length > 32 ? version[..32] : version, entries);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            throw new InvalidDataException("The update list cannot be read: " + e.Message, e);
        }
    }

    static FeedEntry Entry(JsonElement file)
    {
        string path = file.GetProperty("path").GetString() ?? "";
        long size = file.GetProperty("size").GetInt64();
        string sha = (file.GetProperty("sha256").GetString() ?? "").ToLowerInvariant();
        if (!SafePath().IsMatch(path) || size < 0 || size > MaxFileSize || !Sha256Hex().IsMatch(sha))
            throw new InvalidDataException($"The update list has a file it cannot install: {path}");
        return new FeedEntry(path, size, sha);
    }

    /// <summary>The feed's files that are missing from <paramref name="appDir"/> or differ from it (size, then SHA-256).</summary>
    public static List<FeedEntry> Changed(Feed feed, string appDir) => [.. feed.Files.Where(f => !Installed(f, appDir))];

    static bool Installed(FeedEntry file, string appDir)
    {
        string target = Target(appDir, file.Path);
        if (!File.Exists(target) || new FileInfo(target).Length != file.Size) return false;
        using var stream = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexStringLower(SHA256.HashData(stream)) == file.Sha256;
    }

    static string Target(string appDir, string path) => Path.Combine(appDir, path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// Downloads <paramref name="files"/> into appDir\.update (each checked against its size and SHA-256 before the next
    /// one starts) and returns that folder for <see cref="Apply"/>. Nothing in the launcher's folder changes yet; a
    /// failed or paused download leaves nothing behind.
    /// </summary>
    public async Task<string> DownloadAsync(IReadOnlyList<FeedEntry> files, string appDir, IProgress<(long Done, long Total)> progress, CancellationToken ct)
    {
        string staging = Path.Combine(appDir, Staging);
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        long total = files.Sum(f => f.Size), before = 0;
        try
        {
            foreach (var file in files)
            {
                await DownloadOneAsync(file, Target(staging, file.Path), new Offset(progress, before, total), ct);
                before += file.Size;
            }
        }
        catch
        {
            Discard(staging);
            throw;
        }
        return staging;
    }

    /// <summary>One file's bytes as the progress of the whole download.</summary>
    sealed class Offset(IProgress<(long Done, long Total)> whole, long before, long total) : IProgress<long>
    {
        public void Report(long value) => whole.Report((before + value, total));
    }

    async Task DownloadOneAsync(FeedEntry file, string path, IProgress<long> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(feed, "files/" + file.Sha256));
        request.Headers.UserAgent.ParseAdd("RO3Emu-Launcher");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(ct);
        await using var target = File.Create(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 16];
        long done = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            done += read;
            if (done > file.Size) throw new InvalidDataException($"{file.Path} is larger than the update list says.");
            await target.WriteAsync(buffer.AsMemory(0, read), ct);
            hash.AppendData(buffer, 0, read);
            progress.Report(done);
        }
        if (done != file.Size) throw new InvalidDataException($"{file.Path} has {done} bytes, the update list says {file.Size}.");
        if (Convert.ToHexStringLower(hash.GetHashAndReset()) != file.Sha256)
            throw new InvalidDataException($"{file.Path} does not match the update list's checksum.");
    }

    /// <summary>Swaps the downloaded files in (the replaced ones go to *.old, deleted at the next start) and removes the staging folder.</summary>
    public static void Apply(string staging, string appDir)
    {
        try { GitHubReleases.SwapIn(staging, appDir); }
        finally { Discard(staging); }
    }

    /// <summary>Removes a staging folder a paused or failed download left (best effort).</summary>
    public static void Discard(string staging)
    {
        try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

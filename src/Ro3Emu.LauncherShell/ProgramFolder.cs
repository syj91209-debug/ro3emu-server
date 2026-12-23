using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Ro3Emu.LauncherShell;

/// <summary>
/// The launcher's program as a folder of files: app\ beside the exe, or the exe's built-in copy of it. Its version.json
/// names the pack's version and every program file with its SHA-256:
/// <code>{ "version": "1.0.51", "files": { "Ro3EmuLauncher.dll": "…" } }</code>
/// Only a folder that holds exactly those files is started, so one that an antivirus emptied, or an update that was cut
/// off between two files, is never run half old and half new.
/// </summary>
public sealed class ProgramFolder
{
    public const string VersionFile = "version.json";

    readonly Dictionary<string, string> _pathsByName;

    ProgramFolder(string folder, Dictionary<string, string> pathsByName)
    {
        Folder = folder;
        _pathsByName = pathsByName;
    }

    public string Folder { get; }

    /// <summary>The program in <paramref name="folder"/>; null when a file of it is missing or differs from version.json.</summary>
    public static ProgramFolder? Open(string folder)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, VersionFile)));
            var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in doc.RootElement.GetProperty("files").EnumerateObject())
            {
                string path = Path.Combine(folder, Path.GetFileName(file.Name));
                if (!Matches(path, file.Value.GetString())) return null;
                paths[Path.GetFileName(path)] = path;
            }
            return paths.Count > 0 ? new ProgramFolder(folder, paths) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    static bool Matches(string path, string? sha256)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return string.Equals(Convert.ToHexString(SHA256.HashData(stream)), sha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The built-in copy (<paramref name="zip"/>) unpacked under <paramref name="cacheFolder"/>, into a folder named after its
    /// content; one that is there and whole is used as it is. Null when it cannot be unpacked whole.
    /// </summary>
    public static ProgramFolder? Unpack(Stream zip, string cacheFolder)
    {
        using var copy = new MemoryStream();
        zip.CopyTo(copy);
        string folder = Path.Combine(cacheFolder, Convert.ToHexStringLower(SHA256.HashData(copy.ToArray()))[..16]);
        if (Open(folder) is { } unpacked) return unpacked;
        try
        {
            copy.Position = 0;
            ZipFile.ExtractToDirectory(copy, folder, overwriteFiles: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
        return Open(folder);
    }

    /// <summary>The path of one of the files version.json names (not of any other file in the folder), else null.</summary>
    public string? Find(string fileName) => _pathsByName.GetValueOrDefault(fileName);
}

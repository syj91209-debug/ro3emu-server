using System.IO;
using System.Text.Json;

namespace Ro3Emu.Launcher;

/// <summary>
/// This launcher as the app\ folder of a pack that Ro3Emu.LauncherShell's exe starts (docs/guide/launcher.md, "A small
/// update"; fork addition, the owner's decision of 2026-12-23). A launcher that is one exe has no app\ and none of this
/// applies. The AppContext names are the shell's (its Program.cs), which players keep for good: don't change them.
/// </summary>
static class LauncherPack
{
    public const string Folder = "app";
    public const string VersionFile = "version.json";

    /// <summary>Running from the exe's built-in copy, because app\ is damaged or did not start.</summary>
    public static bool IsFallback => AppContext.GetData("Ro3Emu.Launcher.Fallback") is "true";

    /// <summary>Tells the shell the page is up: a failure before that starts the built-in copy, a later one does not.</summary>
    public static void Started() => AppContext.SetData("Ro3Emu.Launcher.Started", "true");

    /// <summary>
    /// The pack's version from <paramref name="appDir"/>\app\version.json, else (app\ is gone) the one of the folder
    /// this program runs from; null for a launcher that is one exe.
    /// </summary>
    public static string? Version(string appDir) =>
        Read(Path.Combine(appDir, Folder)) ?? (AppContext.GetData("Ro3Emu.Launcher.Folder") is string own ? Read(own) : null);

    static string? Read(string folder)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, VersionFile)));
            return doc.RootElement.GetProperty("version").GetString() is { Length: > 0 and <= 32 } version ? version : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    /// <summary>A path of the update list that only a restart brings into force: the exe or a file of app\.</summary>
    public static bool IsProgramFile(string path, string exeName) =>
        string.Equals(path, exeName, StringComparison.OrdinalIgnoreCase) || path.StartsWith(Folder + "/", StringComparison.OrdinalIgnoreCase);
}

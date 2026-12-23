using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Ro3Emu.Launcher;
using Ro3Emu.LauncherShell;

namespace Ro3Emu.Patcher.Tests;

/// <summary>A launcher pack's program as files beside its exe: only a whole app folder is started, else the exe's built-in copy.</summary>
public sealed class LauncherPackTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ro3emu-pack-" + Guid.NewGuid().ToString("N"));
    private string App => Path.Combine(_dir, "app");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>A program of two files, as the launcher project publishes it.</summary>
    private static void Write(string folder, string version = "1.0.51")
    {
        Directory.CreateDirectory(folder);
        var files = new Dictionary<string, byte[]> { ["Ro3EmuLauncher.dll"] = [1, 2, 3], ["ZstdSharp.dll"] = [4, 5] };
        foreach (var (name, bytes) in files) File.WriteAllBytes(Path.Combine(folder, name), bytes);
        string list = string.Join(",\n", files.Select(f => $"    \"{f.Key}\": \"{Convert.ToHexString(SHA256.HashData(f.Value))}\""));
        File.WriteAllText(Path.Combine(folder, ProgramFolder.VersionFile), $"{{\n  \"version\": \"{version}\",\n  \"files\": {{\n{list}\n  }}\n}}");
    }

    private MemoryStream BuiltIn()
    {
        string source = Path.Combine(_dir, "source");
        Write(source);
        var zip = new MemoryStream();
        ZipFile.CreateFromDirectory(source, zip);
        zip.Position = 0;
        return zip;
    }

    [Fact]
    public void AWholeProgramIsOpenedAndFindsOnlyTheFilesItsListNames()
    {
        Write(App);
        File.WriteAllBytes(Path.Combine(App, "planted.dll"), [9]);

        var program = ProgramFolder.Open(App);

        Assert.NotNull(program);
        Assert.Equal(Path.Combine(App, "Ro3EmuLauncher.dll"), program.Find("ro3emulauncher.dll"));
        Assert.Null(program.Find("planted.dll"));
    }

    [Fact]
    public void AProgramWithAMissingOrChangedFileIsNotOpened()
    {
        Assert.Null(ProgramFolder.Open(App));
        Write(App);
        File.WriteAllBytes(Path.Combine(App, "ZstdSharp.dll"), [4, 6]);
        Assert.Null(ProgramFolder.Open(App));
        File.Delete(Path.Combine(App, "ZstdSharp.dll"));
        Assert.Null(ProgramFolder.Open(App));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""{ "version": "1.0.51", "files": {} }""")]
    [InlineData("""{ "version": "1.0.51", "files": { "Ro3EmuLauncher.dll": 5 } }""")]
    public void AProgramWithAnUnreadableListIsNotOpened(string list)
    {
        Write(App);
        File.WriteAllText(Path.Combine(App, ProgramFolder.VersionFile), list, Encoding.UTF8);
        Assert.Null(ProgramFolder.Open(App));
    }

    [Fact]
    public void TheBuiltInCopyIsUnpackedAndRepairedWhenItIsDamagedToo()
    {
        string cache = Path.Combine(_dir, "cache");
        using var zip = BuiltIn();
        string main = ProgramFolder.Unpack(zip, cache)!.Find("Ro3EmuLauncher.dll")!;
        File.Delete(main);

        zip.Position = 0;
        var again = ProgramFolder.Unpack(zip, cache);

        Assert.Equal(main, again!.Find("Ro3EmuLauncher.dll"));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(main));
    }

    [Fact]
    public void ABrokenBuiltInCopyIsNoProgram() =>
        Assert.Null(ProgramFolder.Unpack(new MemoryStream([1, 2, 3]), Path.Combine(_dir, "cache")));

    [Fact]
    public void TheVersionShownIsThePacks()
    {
        Assert.Null(LauncherPack.Version(_dir));
        Write(App, "1.0.52");
        Assert.Equal("1.0.52", LauncherPack.Version(_dir));
    }

    [Theory]
    [InlineData("Ro3EmuLauncher.exe", true)]
    [InlineData("app/version.json", true)]
    [InlineData("client/Ro3Emu.ClientHooks.dll", false)]
    [InlineData("README.txt", false)]
    public void OnlyTheExeAndTheProgramNeedARestart(string path, bool restart) =>
        Assert.Equal(restart, LauncherPack.IsProgramFile(path, "Ro3EmuLauncher.exe"));

    [Fact]
    public void TheNextStartDeletesTheProgramFilesAnUpdateReplaced()
    {
        Write(App);
        string old = Path.Combine(App, "ZstdSharp.dll.old");
        File.WriteAllBytes(old, [1]);
        GitHubReleases.DeleteLeftovers(_dir);
        Assert.False(File.Exists(old));
        Assert.NotNull(ProgramFolder.Open(App));
    }
}

using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Ro3Emu.Launcher;

namespace Ro3Emu.Patcher.Tests;

/// <summary>A server's launcher feed: only the files whose content differs are fetched, each checked before anything is swapped in.</summary>
public sealed class ServerUpdatesTests : IDisposable
{
    private static readonly Uri Feed = new("https://play.example.com/launcher/");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ro3emu-feed-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Serves files/&lt;sha256&gt; from <paramref name="files"/>, and records each address asked for.</summary>
    private sealed class FeedServer(Dictionary<string, byte[]> files) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            Asked.Add(path);
            string sha = path[(path.LastIndexOf('/') + 1)..];
            return Task.FromResult(files.TryGetValue(sha, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class NoProgress : IProgress<(long Done, long Total)>
    {
        public void Report((long Done, long Total) value) { }
    }

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string Entry(string path, byte[] bytes) => $$"""{ "path": "{{path}}", "size": {{bytes.Length}}, "sha256": "{{Sha(bytes)}}" }""";

    private void Install(string path, byte[] bytes)
    {
        string file = Path.Combine(_dir, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, bytes);
    }

    [Theory]
    [InlineData("../Ro3EmuLauncher.exe")]
    [InlineData("client/../../x.dll")]
    [InlineData("/etc/x")]
    [InlineData("C:/x.dll")]
    [InlineData("client\\\\x.dll")]
    [InlineData(".update/x.dll")]
    [InlineData("")]
    public void AListWithAPathOutsideTheFolderIsRefusedWhole(string path)
    {
        string json = $$"""{ "version": "1.0.48", "files": [ {{Entry("Ro3EmuLauncher.exe", [1])}}, { "path": "{{path}}", "size": 1, "sha256": "{{Sha([2])}}" } ] }""";
        Assert.Throws<InvalidDataException>(() => ServerUpdates.Parse(json));
    }

    [Theory]
    [InlineData("""{ "files": [ { "path": "a.dll", "size": -1, "sha256": "00" } ] }""")]
    [InlineData("""{ "files": [ { "path": "a.dll", "size": 1 } ] }""")]
    [InlineData("""{ "files": [ { "path": "a.dll", "size": "1", "sha256": "0000000000000000000000000000000000000000000000000000000000000000" } ] }""")]
    [InlineData("""{ "version": "1.0.48" }""")]
    [InlineData("not json")]
    public void AListWithoutASizeAndChecksumForEveryFileIsRefused(string json) =>
        Assert.Throws<InvalidDataException>(() => ServerUpdates.Parse(json));

    [Fact]
    public void AListThatNamesAFileTwiceIsRefused()
    {
        string json = $$"""{ "files": [ {{Entry("client/A.dll", [1])}}, {{Entry("client/a.dll", [2])}} ] }""";
        Assert.Throws<InvalidDataException>(() => ServerUpdates.Parse(json));
    }

    [Fact]
    public async Task OnlyTheFilesThatDifferAreFetchedAndSwappedIn()
    {
        byte[] same = Encoding.UTF8.GetBytes("hooks"), oldExe = Encoding.UTF8.GetBytes("exe 1"), newExe = Encoding.UTF8.GetBytes("exe 2"),
            added = Encoding.UTF8.GetBytes("loc");
        Install("client/Ro3Emu.ClientHooks.dll", same);
        Install("Ro3EmuLauncher.exe", oldExe);
        var feed = ServerUpdates.Parse($$"""
            { "version": "1.0.48", "files": [ {{Entry("Ro3EmuLauncher.exe", newExe)}}, {{Entry("client/Ro3Emu.ClientHooks.dll", same)}},
              {{Entry("client/Ro3Emu.Loc.dll", added)}} ] }
            """);
        Assert.Equal("1.0.48", feed.Version);
        var changed = ServerUpdates.Changed(feed, _dir);
        Assert.Equal(["Ro3EmuLauncher.exe", "client/Ro3Emu.Loc.dll"], changed.Select(f => f.Path));

        var server = new FeedServer(new() { [Sha(newExe)] = newExe, [Sha(added)] = added, [Sha(same)] = same });
        var updates = new ServerUpdates(new HttpClient(server), Feed);
        string staging = await updates.DownloadAsync(changed, _dir, new NoProgress(), CancellationToken.None);
        Assert.Equal(oldExe, File.ReadAllBytes(Path.Combine(_dir, "Ro3EmuLauncher.exe"))); // nothing changes before Apply
        ServerUpdates.Apply(staging, _dir);

        Assert.Equal(["/launcher/files/" + Sha(newExe), "/launcher/files/" + Sha(added)], server.Asked);
        Assert.Equal(newExe, File.ReadAllBytes(Path.Combine(_dir, "Ro3EmuLauncher.exe")));
        Assert.Equal(oldExe, File.ReadAllBytes(Path.Combine(_dir, "Ro3EmuLauncher.exe.old")));
        Assert.Equal(added, File.ReadAllBytes(Path.Combine(_dir, "client", "Ro3Emu.Loc.dll")));
        Assert.False(Directory.Exists(staging));
        Assert.Empty(ServerUpdates.Changed(feed, _dir)); // the same list again starts no update
    }

    [Fact]
    public async Task AFileThatDoesNotMatchItsChecksumChangesNothing()
    {
        byte[] oldDll = [1, 2, 3], listed = [4, 5, 6], served = [7, 8, 9];
        Install("client/Ro3Emu.ClientHooks.dll", oldDll);
        var feed = ServerUpdates.Parse($$"""{ "files": [ {{Entry("client/Ro3Emu.ClientHooks.dll", listed)}} ] }""");
        var updates = new ServerUpdates(new HttpClient(new FeedServer(new() { [Sha(listed)] = served })), Feed);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            updates.DownloadAsync(ServerUpdates.Changed(feed, _dir), _dir, new NoProgress(), CancellationToken.None));
        Assert.Equal(oldDll, File.ReadAllBytes(Path.Combine(_dir, "client", "Ro3Emu.ClientHooks.dll")));
        Assert.False(Directory.Exists(Path.Combine(_dir, ".update")));
    }
}

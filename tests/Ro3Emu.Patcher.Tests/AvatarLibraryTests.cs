using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Ro3Emu.ClientHooks;
using Ro3Emu.Launcher;

namespace Ro3Emu.Patcher.Tests;

/// <summary>
/// The launcher's copy of a server's custom avatar library: the pictures the server lists and the folder lacks are
/// downloaded, each checked against its name; the ones it no longer lists are removed; other files stay.
/// </summary>
public sealed class AvatarLibraryTests : IDisposable
{
    private const string Server = "http://203.0.113.10:5380";
    private readonly string _client = Path.Combine(Path.GetTempPath(), "ro3emu-avatars-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_client)) Directory.Delete(_client, recursive: true);
    }

    /// <summary>Serves the list (null: 404) and the pictures by name, and records each path asked for.</summary>
    private sealed class LibraryServer(string? list, Dictionary<string, byte[]> pictures) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            Asked.Add(path);
            if (path == AvatarLibrary.ListPath)
                return Task.FromResult(list == null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(list, Encoding.UTF8, "application/json") });
            return Task.FromResult(pictures.TryGetValue(path[(path.LastIndexOf('/') + 1)..], out var png)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static string Name(byte[] png) => AvatarProtocol.FileName(AvatarProtocol.Id(png));

    private static string List(params string[] names) => JsonSerializer.Serialize(new { pictures = names });

    private string Folder => AvatarLibrary.Folder(_client);

    /// <summary>The avatar folder's file names, in ordinal order.</summary>
    private string[] Files() => [.. new DirectoryInfo(Folder).GetFiles().Select(f => f.Name).Order(StringComparer.Ordinal)];

    private static string[] Sorted(params string[] names) => [.. names.Order(StringComparer.Ordinal)];

    private void Keep(string name, byte[] bytes)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Path.Combine(Folder, name), bytes);
    }

    private static Task<AvatarLibrary.Result?> SyncAsync(LibraryServer server, string client) =>
        new AvatarLibrary(new HttpClient(server), Server).SyncAsync(client, CancellationToken.None);

    [Fact]
    public async Task MissingPicturesAreDownloadedAndUnlistedOnesRemoved()
    {
        byte[] kept = [1, 2, 3], missing = [4, 5, 6], gone = [7, 8, 9];
        Keep(Name(kept), kept);
        Keep(Name(gone), gone);
        Keep(Name([10, 11]) + ".part", [10]); // a download a closed launcher left half-written
        Keep("notes.txt", [0]);
        var server = new LibraryServer(List(Name(kept), Name(missing)), new() { [Name(kept)] = kept, [Name(missing)] = missing });

        var result = await SyncAsync(server, _client);

        Assert.Equal(new AvatarLibrary.Result(1, 2), result);
        Assert.Equal(missing, File.ReadAllBytes(Path.Combine(Folder, Name(missing))));
        Assert.Equal(Sorted(Name(kept), Name(missing), "notes.txt"), Files());
        Assert.DoesNotContain(AvatarLibrary.ListPath + "/" + Name(kept), server.Asked); // a name is its content: never fetched again
    }

    [Fact]
    public async Task APictureThatIsNotWhatItsNameSaysOrIsTooLargeIsNotKept()
    {
        byte[] honest = [1], large = new byte[AvatarProtocol.MaxBytes + 1];
        string forged = Name([2]);
        var server = new LibraryServer(List(Name(honest), forged, Name(large)),
            new() { [Name(honest)] = honest, [forged] = [3], [Name(large)] = large });

        var result = await SyncAsync(server, _client);

        Assert.Equal(new AvatarLibrary.Result(1, 0), result);
        Assert.Equal(new[] { Name(honest) }, Files());
    }

    [Fact]
    public async Task AServerWithoutTheLibraryChangesNothing()
    {
        byte[] old = [1];
        Keep(Name(old), old);

        Assert.Null(await SyncAsync(new LibraryServer(null, []), _client));
        Assert.True(File.Exists(Path.Combine(Folder, Name(old))));
        Assert.Null(await SyncAsync(new LibraryServer(null, []), Path.Combine(_client, "other")));
        Assert.False(Directory.Exists(AvatarLibrary.Folder(Path.Combine(_client, "other"))));
    }

    [Fact]
    public void OnlyWellFormedNamesAreRead()
    {
        string name = Name([1]);
        var names = AvatarLibrary.Parse(List(name, name.ToUpperInvariant(), "../" + name, "0000000000000000.png", name[..^4] + ".exe", name));
        Assert.Equal(name, Assert.Single(names.Keys));
        Assert.Equal(AvatarProtocol.Id([1]), names[name]);
        Assert.Throws<InvalidDataException>(() => AvatarLibrary.Parse("not json"));
        Assert.Throws<InvalidDataException>(() => AvatarLibrary.Parse("""{ "files": [] }"""));
        Assert.Throws<InvalidDataException>(() => AvatarLibrary.Parse("[]"));
    }
}

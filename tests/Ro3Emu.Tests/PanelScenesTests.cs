using System.Net;
using System.Text.Json;
using Ro3Emu.ClientHooks;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Game;
using Ro3Emu.Server.Http;

namespace Ro3Emu.Tests;

/// <summary>
/// What the website's scenes and players' heads are made of (docs/guide/panel.md, The look): each map's kind, and the head
/// a player wears in the game, whose custom picture anyone may load while some role wears it.
/// </summary>
public sealed class PanelScenesTests
{
    [Theory]
    [InlineData("sc_pay_fild03_001_sceneeditor", 1, "forest")]
    [InlineData("sc_pay_fild04_001_sceneeditor", 1, "meadow")] // the longer name wins
    [InlineData("sc_moc_fild01_001_sceneeditor", 1, "sand")]
    [InlineData("sc_cmd_fild07_001_sceneeditor", 0, "sea")] // a beach the client calls a town
    [InlineData("sc_mjo_dun01_001_sceneeditor", 1, "mine")]
    [InlineData("sc_gef_dun01_001_sceneeditor", 1, "magic")]
    [InlineData("sc_unlisted_sceneeditor", 0, "town")]
    [InlineData("sc_unlisted_sceneeditor", 8, "war")]
    [InlineData("sc_unlisted_sceneeditor", 1, "meadow")]
    [InlineData("", 1, "meadow")]
    public void AMapsKindComesFromItsResourceNameThenItsSceneType(string resource, long sceneType, string kind) =>
        Assert.Equal(kind, PanelMapKinds.Of(resource, sceneType));

    [Fact]
    public async Task TheScenesPicturesAreServedAsWebpFromTheirTwoFoldersOnly()
    {
        var images = Directory.CreateTempSubdirectory("ro3emu-panel-scenes-");
        try
        {
            foreach (string folder in new[] { "motion", "scenes", "items" })
            {
                Directory.CreateDirectory(Path.Combine(images.FullName, folder));
                File.WriteAllBytes(Path.Combine(images.FullName, folder, "synthetic-s.webp"), [1, 2, 3]);
                File.WriteAllBytes(Path.Combine(images.FullName, folder, "synthetic.svg"), [1, 2, 3]);
            }
            var (host, panel) = await PanelTests.StartAsync(o => o.Panel.ImageDir = images.FullName);
            await using var _ = host;
            using var anyone = new PanelTests.PanelBrowser(panel);

            foreach (string path in new[] { "/img/motion/synthetic-s.webp", "/img/scenes/synthetic-s.webp" })
            {
                var picture = await anyone.Http.GetAsync(path);
                Assert.Equal(HttpStatusCode.OK, picture.StatusCode);
                Assert.Equal("image/webp", picture.Content.Headers.ContentType?.MediaType);
            }
            foreach (string path in new[] { "/img/items/synthetic-s.webp", "/img/scenes/synthetic.svg", "/img/motion/missing.webp" })
                Assert.Equal(HttpStatusCode.NotFound, (await anyone.Http.GetAsync(path)).StatusCode);
        }
        finally { images.Delete(recursive: true); }
    }

    [Fact]
    public async Task PagesShowPlayersWithTheHeadTheyWearOnTheirMapsKind()
    {
        var images = Directory.CreateTempSubdirectory("ro3emu-panel-heads-");
        try
        {
            File.WriteAllText(Path.Combine(images.FullName, "index.json"), """{"heads/head_synthetic.png":{"Hash":"1234abcd"}}""");
            var (host, panel) = await PanelTests.StartAsync(o =>
            {
                o.CustomAvatars.Enabled = true;
                o.Panel.ImageDir = images.FullName;
            });
            await using var _ = host;
            await using var bot = await host.InWorldAsync("Walker");
            using var anyone = new PanelTests.PanelBrowser(panel);
            var before = await OnlineAsync(anyone);
            Assert.Equal(("town", "/img/heads/head_synthetic.png?v=1234abcd"), (before.GetProperty("mapKind").GetString(), before.GetProperty("avatar").GetString()));

            var role = Assert.IsType<Role>(await host.Service<RoleStore>().FindByNameAsync("Walker"));
            var avatars = host.Service<CustomAvatarService>();
            string address = "/avatars/" + AvatarProtocol.FileName(AvatarProtocol.Id(AvatarPng.Make()));
            Assert.Equal(CustomAvatarOutcome.Done, await avatars.UploadAsync(role.Account, 1, AvatarPng.Make(), "Cat"));
            Assert.Equal(HttpStatusCode.NotFound, (await anyone.Http.GetAsync(address)).StatusCode); // kept, but nobody wears it
            Assert.Equal(CustomAvatarOutcome.Done, await avatars.ChooseAsync(role.Account, role.Id, 1, 0));

            var picture = await anyone.Http.GetAsync(address);
            Assert.Equal((HttpStatusCode.OK, "image/png"), (picture.StatusCode, picture.Content.Headers.ContentType?.MediaType));
            Assert.Equal(AvatarPng.Make(), await picture.Content.ReadAsByteArrayAsync());
            Assert.Equal(TimeSpan.FromMinutes(5), picture.Headers.CacheControl?.MaxAge);
            Assert.Equal(address, (await anyone.GetJsonAsync("/api/profiles/Walker")).GetProperty("avatar").GetString());
            Assert.Contains((await anyone.GetJsonAsync("/api/rankings/level")).GetProperty("rows").EnumerateArray(),
                r => r.GetProperty("name").GetString() == "Walker" && r.GetProperty("avatar").GetString() == address);

            Assert.Equal(1, await avatars.TakeDownAsync("staff", AvatarProtocol.Id(AvatarPng.Make())));
            Assert.Equal(HttpStatusCode.NotFound, (await anyone.Http.GetAsync(address)).StatusCode);
        }
        finally { images.Delete(recursive: true); }
    }

    [Fact]
    public async Task NoOtherAvatarAddressAnswers()
    {
        var (host, panel) = await PanelTests.StartAsync(o => o.CustomAvatars.Enabled = true);
        await using var _ = host;
        using var anyone = new PanelTests.PanelBrowser(panel);
        foreach (string path in new[] { "/avatars/0123456789abcdef.png", "/avatars/0123456789ABCDEF.png", "/avatars/1.png", "/avatars/" })
            Assert.Equal(HttpStatusCode.NotFound, (await anyone.Http.GetAsync(path)).StatusCode);
    }

    private static async Task<JsonElement> OnlineAsync(PanelTests.PanelBrowser browser) =>
        Assert.Single((await browser.GetJsonAsync("/api/online")).GetProperty("players").EnumerateArray());
}

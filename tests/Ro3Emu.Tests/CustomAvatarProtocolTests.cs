using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Romsg;
using Ro3Emu.ClientHooks;
using Ro3Emu.Server;
using Ro3Emu.Server.Data;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Tests;

/// <summary>
/// The custom avatar protocol shared by the server and the client hooks (AvatarProtocol, docs/systems/custom-avatars.md;
/// a fork addition): which pictures are kept and how, the messages, and the head outfit a role shows.
/// </summary>
public sealed class CustomAvatarProtocolTests
{
    private static GameData Data() =>
        new(Options.Create(new ServerOptions { GameDataDir = SyntheticData.Dir }), NullLogger<GameData>.Instance);

    [Fact]
    public void APictureIsKeptWithoutItsMetadata()
    {
        byte[] plain = AvatarPng.Make();
        byte[] clean = Assert.IsType<byte[]>(AvatarProtocol.Clean(AvatarPng.Make(extra: "tEXt")));
        Assert.Equal(plain, clean);
        Assert.Equal(plain, AvatarProtocol.Clean(plain));
        Assert.Equal(AvatarProtocol.Id(clean), AvatarProtocol.Id(AvatarProtocol.Clean(AvatarPng.Make(extra: "eXIf"))!));
    }

    [Fact]
    public void OnlyAWellFormed128PixelPngIsKept()
    {
        Assert.Null(AvatarProtocol.Clean(AvatarPng.Make(size: 64)));
        Assert.Null(AvatarProtocol.Clean(AvatarPng.Make(extra: "ABCD"))); // an unknown critical chunk
        Assert.Null(AvatarProtocol.Clean(AvatarPng.Make(extra: "IDAT", extraLength: AvatarProtocol.MaxBytes))); // too large
        Assert.Null(AvatarProtocol.Clean("GIF89a not a png at all, but long enough to be read"u8.ToArray()));
        Assert.Null(AvatarProtocol.Clean(null));
        byte[] broken = AvatarPng.Make();
        broken[^20] ^= 1; // inside IDAT: its CRC no longer matches
        Assert.Null(AvatarProtocol.Clean(broken));
        Assert.Null(AvatarProtocol.Clean(AvatarPng.Make()[..^12])); // no IEND
    }

    [Fact]
    public void FileNamesAreTheIdInHex()
    {
        long id = AvatarProtocol.Id(AvatarPng.Make());
        string name = AvatarProtocol.FileName(id);
        Assert.Matches("^[0-9a-f]{16}\\.png$", name);
        Assert.True(AvatarProtocol.TryParseFileName(name, out long parsed));
        Assert.Equal(id, parsed);
        Assert.False(AvatarProtocol.TryParseFileName(name.ToUpperInvariant().Replace(".PNG", ".png", StringComparison.Ordinal), out _));
        Assert.False(AvatarProtocol.TryParseFileName("../../etc/passwd.png", out _));
        Assert.False(AvatarProtocol.TryParseFileName("0000000000000000.png", out _));
    }

    [Fact]
    public void MessagesRoundTrip()
    {
        byte[] png = AvatarPng.Make();
        long id = AvatarProtocol.Id(png);
        int slot = AvatarProtocol.SlotEntry + 2, monster = AvatarProtocol.MonsterEntry + 16320099;
        AvatarEntry[] entries = [new(slot, id, 0, "猫猫"), new(monster, 0, 16320099, ""), new(AvatarProtocol.SlotEntry + 1, id, 0, new string('名', 30))];
        byte[] state = AvatarProtocol.State(true, monster, entries);
        Assert.True(AvatarProtocol.TryReadState(state, out bool enabled, out int outfit, out int worn, out var read));
        Assert.Equal((true, AvatarProtocol.Outfit, monster), (enabled, outfit, worn));
        Assert.Equal([(slot, id, 0, "猫猫"), (monster, 0L, 16320099, ""), (AvatarProtocol.SlotEntry + 1, id, 0, "")], // a name too long is sent empty
            read.Select(e => (e.Id, e.Picture, e.Npc, e.Name)));
        Assert.False(AvatarProtocol.TryReadState(state[..^1], out _, out _, out _, out _));
        Assert.True(AvatarProtocol.TryReadState(AvatarProtocol.State(false, 0, []), out enabled, out _, out _, out read));
        Assert.False(enabled);
        Assert.Empty(read);

        Assert.True(AvatarProtocol.TryReadPicture(AvatarProtocol.Picture(id, png), out long pushed, out byte[] bytes));
        Assert.Equal(id, pushed);
        Assert.Equal(png, bytes);
        Assert.False(AvatarProtocol.TryReadPicture(AvatarProtocol.Picture(id + 1, png), out _, out _)); // bytes not its id's

        Assert.True(AvatarProtocol.TryReadFetch(AvatarProtocol.Fetch(id), out long asked));
        Assert.Equal(id, asked);
        Assert.True(AvatarProtocol.TryReadFetchAnswer(AvatarProtocol.FetchAnswer(AvatarProtocol.FetchOk, id, png), out byte status, out _, out bytes));
        Assert.Equal(AvatarProtocol.FetchOk, status);
        Assert.Equal(png, bytes);
        Assert.True(AvatarProtocol.TryReadFetchAnswer(AvatarProtocol.FetchAnswer(AvatarProtocol.FetchBusy, id, png), out status, out _, out bytes));
        Assert.Equal((AvatarProtocol.FetchBusy, 0), (status, bytes.Length));

        AvatarRole[] roles = [new(7, id, 0), new(8, 0, 16320002), new(9, 0, 0)];
        Assert.True(AvatarProtocol.TryReadRoles(AvatarProtocol.Roles(roles), out var told));
        Assert.Equal(roles.Select(r => (r.Role, r.Picture, r.Npc)), told.Select(r => (r.Role, r.Picture, r.Npc)));
    }

    [Fact]
    public void EntryIdsNameASlotOrAMonster()
    {
        Assert.Equal(2, AvatarProtocol.SlotOf(AvatarProtocol.SlotEntry + 2));
        Assert.Equal(0, AvatarProtocol.SlotOf(AvatarProtocol.SlotEntry));
        Assert.Equal(0, AvatarProtocol.SlotOf(AvatarProtocol.SlotEntry + AvatarProtocol.Slots + 1));
        Assert.Equal(16320099, AvatarProtocol.NpcOf(AvatarProtocol.MonsterEntry + 16320099));
        Assert.Equal(0, AvatarProtocol.NpcOf(AvatarProtocol.MonsterEntry));
        Assert.True(AvatarProtocol.IsEntry(AvatarProtocol.Outfit));
        Assert.True(AvatarProtocol.IsEntry(AvatarProtocol.SlotEntry + 1));
        Assert.False(AvatarProtocol.IsEntry(100901)); // a head of the client's own
    }

    [Fact]
    public void APatchedClientOwnsItsEntriesAndWearsTheOneChosen()
    {
        var data = Data();
        long slot = AvatarProtocol.SlotEntry + 1, monster = AvatarProtocol.MonsterEntry + 16320099;
        var stored = new DBSocialOutfit();
        stored.SocialOutfitEquip[1] = new DBSocialOutfitEquip { CfgId = slot }; // a stored entry never applies

        var unpatched = SocialOutfitService.View(data, 1, 1000, stored, 0);
        Assert.DoesNotContain(unpatched.SocialOutfitContainer[1].SocialOutfitInfos.Keys, AvatarProtocol.IsEntry);
        Assert.Equal(100901, unpatched.SocialOutfitEquip[1].CfgId);

        var offered = SocialOutfitService.View(data, 1, 1000, stored, 0, new([slot, monster], 0));
        Assert.Equal([100901, 100902, AvatarProtocol.Outfit, slot, monster], offered.SocialOutfitContainer[1].SocialOutfitInfos.Keys.Order());
        Assert.Equal(100901, offered.SocialOutfitEquip[1].CfgId);

        var wearing = SocialOutfitService.View(data, 1, 1000, stored, 0, new([slot, monster], monster));
        Assert.Equal(monster, wearing.SocialOutfitEquip[1].CfgId);
    }

    [Fact]
    public void OthersSeeWhichPictureOrHeadARoleWears()
    {
        var data = Data();
        var picture = SocialOutfitService.Worn(data, 1, 1000, null, 0, new CustomAvatarHead(77, 0));
        Assert.Equal(AvatarProtocol.Outfit, picture.SocialOutfit[1]);
        Assert.Equal(77, picture.SocialOutfit[AvatarProtocol.PictureKey]);
        Assert.False(picture.SocialOutfit.ContainsKey(AvatarProtocol.NpcKey));

        var head = SocialOutfitService.Worn(data, 1, 1000, null, 0, new CustomAvatarHead(0, 16320002));
        Assert.Equal(AvatarProtocol.Outfit, head.SocialOutfit[1]);
        Assert.Equal(16320002, head.SocialOutfit[AvatarProtocol.NpcKey]);

        // A viewer whose client cannot draw it sees the role's own head.
        var plain = SocialOutfitService.Worn(data, 1, 1000, null, 0);
        Assert.Equal(100901, plain.SocialOutfit[1]);
        Assert.False(plain.SocialOutfit.ContainsKey(AvatarProtocol.PictureKey));
    }
}

/// <summary>Invented 8-bit RGB PNGs for the custom avatar tests.</summary>
internal static class AvatarPng
{
    private static readonly uint[] CrcTable = [.. Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    })];

    /// <param name="shade">Changes the pixels, so pictures of different shades have different ids.</param>
    /// <param name="extra">A chunk of that type put after IHDR.</param>
    public static byte[] Make(int size = 128, byte shade = 0, string? extra = null, int extraLength = 16)
    {
        var pixels = new byte[size * (1 + size * 3)];
        for (int y = 0, at = 0; y < size; y++, at += 1 + size * 3)
            for (int x = 0; x < size * 3; x++) pixels[at + 1 + x] = (byte)(x + y + shade);
        using var deflated = new MemoryStream();
        using (var zlib = new ZLibStream(deflated, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(pixels);

        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Chunk(png, "IHDR", [.. Be(size), .. Be(size), 8, 2, 0, 0, 0]);
        if (extra != null) Chunk(png, extra, new byte[extraLength]);
        Chunk(png, "IDAT", deflated.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(MemoryStream png, string type, byte[] data)
    {
        byte[] typed = [.. Encoding.ASCII.GetBytes(type), .. data];
        png.Write(Be(data.Length));
        png.Write(typed);
        uint c = 0xFFFFFFFFu;
        foreach (byte b in typed) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        png.Write(Be((int)(c ^ 0xFFFFFFFFu)));
    }

    private static byte[] Be(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
}

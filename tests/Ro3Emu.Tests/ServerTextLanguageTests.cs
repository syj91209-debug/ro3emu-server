using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ro3Emu.Server;
using Ro3Emu.Server.Data;

namespace Ro3Emu.Tests;

/// <summary>
/// The server's texts (NPC names, item names, mail) come from the client's Simplified Chinese table by default and from
/// its English table for Ro3Emu:TextLanguage=en; the rules that read a text's wording always read the English. Every
/// text and row here is invented.
/// </summary>
public sealed class ServerTextLanguageTests : IDisposable
{
    private const string English = """
        {
          "71001": { "_iID": 71001, "_kDes": "Glow Berry" },
          "71002": { "_iID": 71002, "_kDes": "Glow Berry Jam" },
          "71003": { "_iID": 71003, "_kDes": "Lv. @{1} Moss Stone" },
          "71004": { "_iID": 71004, "_kDes": "Moss Warden" },
          "71005": { "_iID": 71005, "_kDes": "(No Translation Required)" }
        }
        """;

    private const string Chinese = """
        {
          "71001": { "_iID": 71001, "_kDes": "微光莓" },
          "71003": { "_iID": 71003, "_kDes": "@{1}级苔石" },
          "71004": { "_iID": 71004, "_kDes": "苔石守卫（无需翻译）" },
          "71005": { "_iID": 71005, "_kDes": "【无需翻译】" }
        }
        """;

    private const string Items = """
        {
          "88001": { "_iID": 88001, "_iName": [71001] },
          "88002": { "_iID": 88002, "_iName": [71002] },
          "88003": { "_iID": 88003, "_iName": [71003, 7] }
        }
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ro3emu-textlang-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        }
    }

    private GameData Build(string language, bool withChinese = true)
    {
        string root = Path.Combine(_dir, Guid.NewGuid().ToString("N"));
        string config = Path.Combine(root, "config");
        Directory.CreateDirectory(config);
        File.WriteAllText(Path.Combine(config, GameData.EnglishTable + ".json"), English);
        if (withChinese) File.WriteAllText(Path.Combine(config, GameData.ChineseTable + ".json"), Chinese);
        File.WriteAllText(Path.Combine(config, "ItemConfig.json"), Items);
        var options = new ServerOptions { GameDataDir = root, TextLanguage = language };
        return new GameData(Options.Create(options), NullLogger<GameData>.Instance);
    }

    [Fact]
    public void ChineseIsShownByDefaultWithTheEnglishForTextsItLacks()
    {
        var data = Build(new ServerOptions().TextLanguage);
        Assert.Equal("微光莓", data.Text(71001));
        Assert.Equal("Glow Berry Jam", data.Text(71002)); // not in the Chinese table
        Assert.Equal("", data.Text(71999));
        Assert.Equal("7级苔石", data.ItemName(88003)); // @{n} filled from the row
        Assert.Equal("Glow Berry", data.EnglishText(71001));
        var row = Assert.IsType<JsonElement>(data.Row("ItemConfig", 88003));
        Assert.Equal("Lv. 7 Moss Stone", data.EnglishTextOf(row, "_iName"));
    }

    [Fact]
    public void EnglishShowsTheEnglishTable()
    {
        var data = Build(ServerOptions.English);
        Assert.Equal("Glow Berry", data.Text(71001));
        Assert.Equal("Lv. 7 Moss Stone", data.ItemName(88003));
    }

    [Fact]
    public void TheTranslatorsNoteIsLeftOutOfTheChineseTexts()
    {
        var data = Build(ServerOptions.SimplifiedChinese);
        Assert.Equal("苔石守卫", data.Text(71004));
        Assert.Equal("", data.Text(71005)); // nothing but the note
        Assert.Equal("Moss Warden", data.EnglishText(71004));
        Assert.Equal("(No Translation Required)", Build(ServerOptions.English).Text(71005)); // English is shown as it is
    }

    [Fact]
    public void AnExportWithoutTheChineseTableShowsEnglish()
    {
        var data = Build(ServerOptions.SimplifiedChinese, withChinese: false);
        Assert.Equal("Glow Berry", data.Text(71001));
        Assert.Equal("Glow Berry", data.EnglishText(71001));
    }

    [Fact]
    public void ItemSearchFindsEitherLanguageAndAnswersWithTheShownName()
    {
        var data = Build(ServerOptions.SimplifiedChinese);
        Assert.Equal([(88001L, "微光莓"), (88002L, "Glow Berry Jam")], data.FindItems("glow berry").ToList());
        Assert.Equal((88001L, "微光莓"), Assert.Single(data.FindItems("微光")));
        Assert.Equal((88003L, "7级苔石"), Assert.Single(data.FindItems("moss")));
    }

    [Theory]
    [InlineData("zh-CN", "zh-CN")]
    [InlineData("ZH-cn", "zh-CN")]
    [InlineData("en", "en")]
    [InlineData("EN", "en")]
    [InlineData("zh-TW", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void TextLanguageNamesOnlyTheTwoTables(string? name, string? expected) =>
        Assert.Equal(expected, ServerOptions.TextLanguageOf(name));

    [Fact]
    public void TheStartTakesTheOptionInAnyCaseAndRefusesOtherLanguages()
    {
        var options = new ServerOptions { TextLanguage = "EN" };
        options.ResolveTextLanguage();
        Assert.Equal(ServerOptions.English, options.TextLanguage);
        Assert.Throws<ArgumentOutOfRangeException>(new ServerOptions { TextLanguage = "zh-TW" }.ResolveTextLanguage);
    }
}

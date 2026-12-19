using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ro3Emu.Tests;

/// <summary>
/// The panel's Chinese (www/i18n.js, www/i18n/zh-CN.js): both are served and load before the pages, and every
/// dictionary entry is one i18n.js can use: a trimmed key that appears once, whose placeholders it can fill.
/// </summary>
public sealed partial class PanelTranslationTests
{
    [Fact]
    public async Task TheDictionaryLoadsBeforeThePagesAndEveryEntryIsUsable()
    {
        var (host, panel) = await PanelTests.StartAsync(_ => { });
        await using var _ = host;
        using var browser = new PanelTests.PanelBrowser(panel);

        string home = await browser.Http.GetStringAsync("/");
        int app = home.IndexOf("/app.js", StringComparison.Ordinal);
        Assert.InRange(home.IndexOf("\"/i18n.js\"", StringComparison.Ordinal), 0, app);
        Assert.InRange(home.IndexOf("\"/i18n/zh-CN.js\"", StringComparison.Ordinal), 0, app);
        Assert.Contains("id=\"lang\"", home, StringComparison.Ordinal);
        var script = await browser.Http.GetAsync("/i18n.js");
        Assert.Equal("text/javascript", script.Content.Headers.ContentType?.MediaType);

        string dictionary = await browser.Http.GetStringAsync("/i18n/zh-CN.js");
        var entries = Entry().Matches(dictionary);
        Assert.True(entries.Count > 1000, $"{entries.Count} entries");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match entry in entries)
        {
            string key = JsonSerializer.Deserialize<string>(entry.Groups["key"].Value) ?? "";
            string value = JsonSerializer.Deserialize<string>(entry.Groups["value"].Value) ?? "";
            Assert.True(keys.Add(key), $"\"{key}\" appears twice");
            Assert.Equal(key.Trim(), key);
            Assert.NotEmpty(value);
            var slots = KeySlot().Matches(key).Select(m => m.Groups["index"].Value).ToList();
            Assert.True(slots.Count == slots.Distinct().Count(), $"\"{key}\" uses a placeholder twice");
            foreach (Match used in ValueSlot().Matches(value))
                Assert.True(slots.Contains(used.Groups["index"].Value), $"\"{value}\" names a placeholder \"{key}\" does not have");
        }
    }

    [GeneratedRegex("""^\s*(?<key>"(?:[^"\\]|\\.)*"):\s*(?<value>"(?:[^"\\]|\\.)*"),?\s*$""", RegexOptions.Multiline)]
    private static partial Regex Entry();

    [GeneratedRegex(@"\{[#t]?(?<index>\d)\}")]
    private static partial Regex KeySlot();

    [GeneratedRegex(@"\{(?<index>\d)\}")]
    private static partial Regex ValueSlot();
}

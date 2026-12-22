using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Ro3Emu.Loc;

namespace Ro3Emu.Server.Data;

/// <summary>
/// The client's own config tables, exported to data/config/*.json by tools/ConfigExport. <see cref="Preload"/> parses
/// every table and skill template before the gates open (a cold table cost seconds inside a player's request); after
/// that, lookups are lock-free reads of a frozen snapshot. Without a preload (tests, tools) tables load on first use.
/// A missing table is empty, except that a client export must carry every table and field the server declares
/// (Data/Config, checked by <see cref="Config.ConfigValidator"/> during the preload).
/// </summary>
public sealed partial class GameData(IOptions<ServerOptions> options, ILogger<GameData> log)
{
    private readonly Dictionary<string, Dictionary<string, JsonElement>> _tables = [];
    private readonly object _sync = new();
    // SkillTemplate by script show: a cast asks for its template on every hit moment and target (#484), and the lookup built
    // its table key and an enumerator each time. Templates never change once loaded.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, JsonElement?> _skillTemplates = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> _derived = new();

    /// <summary>A value computed from the tables once per host (the tables never change after loading), for readers on
    /// hot paths that would otherwise parse the same rows on every call. A hit allocates nothing when <paramref name="build"/> is a
    /// static lambda: it gets the tables as its argument.</summary>
    internal T Derived<T>(string key, Func<GameData, T> build) where T : class =>
        (T)(_derived.TryGetValue(key, out var hit) ? hit : _derived.GetOrAdd(key, static (_, s) => s.build(s.self), (self: this, build)));
    private volatile TextIndex? _texts;
    private volatile FrozenDictionary<string, Dictionary<string, JsonElement>>? _frozen;

    private string Root => options.Value.GameDataDir ?? options.Value.DataDir;

    /// <summary>Rows of a table keyed as in the client (usually the id as a string).</summary>
    public IReadOnlyDictionary<string, JsonElement> Table(string name)
    {
        if (_frozen is { } frozen && frozen.TryGetValue(name, out var hit)) return hit;
        lock (_sync)
        {
            if (_tables.TryGetValue(name, out var table)) return table;
            var path = Path.Combine(Root, "config", name + ".json");
            if (File.Exists(path)) table = LoadConfig(path);
            else
            {
                table = [];
                log.LogWarning("No {Path}; run tools/ConfigExport", path);
            }
            _tables[name] = table;
            return table;
        }
    }

    // The rows reference one document per table, which lives as long as the table (never disposed: its buffers are
    // ordinary GC memory then). Cloning every row made one document per row: ~2x the heap for the same data.
    private Dictionary<string, JsonElement> LoadConfig(string path)
    {
        var table = new Dictionary<string, JsonElement>();
        var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonFields.Register(doc);
        if (doc.RootElement.ValueKind == JsonValueKind.Object)
            foreach (var p in doc.RootElement.EnumerateObject()) table[p.Name] = p.Value;
        else if (doc.RootElement.ValueKind == JsonValueKind.Array)
            foreach (var (row, i) in doc.RootElement.EnumerateArray().Select((r, i) => (r, i)))
                table[row.ValueKind == JsonValueKind.Object && row.TryGetProperty("_iID", out var rid) ? rid.ToString() : (i + 1).ToString()] = row;
        if (File.Exists(Path.Combine(Root, ExportManifest))) Config.AddedRows.AddTo(Path.GetFileNameWithoutExtension(path), table);
        return table;
    }

    private static Dictionary<string, JsonElement> LoadObject(string path)
    {
        var table = new Dictionary<string, JsonElement>();
        var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonFields.Register(doc);
        foreach (var p in doc.RootElement.EnumerateObject()) table[p.Name] = p.Value;
        return table;
    }

    /// <summary>
    /// Parses every config table and skill template in parallel, builds the text index and freezes the snapshot that
    /// lookups then read without a lock. Run once at startup, before players are admitted.
    /// </summary>
    public void Preload()
    {
        var watch = Stopwatch.StartNew();
        var loaded = new ConcurrentDictionary<string, Dictionary<string, JsonElement>>();
        var config = Path.Combine(Root, "config");
        var skills = Path.Combine(Root, "skills");
        var files = (Directory.Exists(config) ? Directory.GetFiles(config, "*.json").Select(p => (Key: Path.GetFileNameWithoutExtension(p), Path: p, Config: true)) : [])
            .Concat(Directory.Exists(skills) ? Directory.GetFiles(skills, "*.json").Select(p => (Key: "skills/" + Path.GetFileNameWithoutExtension(p), Path: p, Config: false)) : [])
            .ToArray();
        Parallel.ForEach(files, f => loaded[f.Key] = f.Config ? LoadConfig(f.Path) : LoadObject(f.Path));
        lock (_sync)
        {
            foreach (var (key, table) in loaded) _tables.TryAdd(key, table);
            _frozen = _tables.ToFrozenDictionary();
        }
        Text(0); // builds the text index
        // A client export (with export.json) must carry every declared table and field; any data set must give each
        // declared field values of its kind. Missing keyed constant entries warn and fall back to server defaults so
        // a newer client export that drops or renames a PublicParam/constant key does not block startup.
        bool export = File.Exists(Path.Combine(Root, ExportManifest));
        var warnings = Config.ConfigValidator.Check(this, Config.ConfigTables.All, strict: export, failOnMissingConstants: false);
        if (warnings.Count > 0)
            LogMissingConfigConstants(log, warnings.Count, string.Join(", ", warnings.Take(20)));
        log.LogInformation(
            "Game data preloaded: {Tables} tables in {Ms} ms, managed heap {Mb} MB, {Views} config views checked{Strict}",
            files.Length, watch.ElapsedMilliseconds, GC.GetTotalMemory(false) >> 20, Config.ConfigTables.All.Count,
            export ? " against the client export" : "");
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Game data export is missing {Count} keyed config constant(s); server fallbacks will be used: {Sample}")]
    private static partial void LogMissingConfigConstants(ILogger logger, int count, string sample);

    /// <summary>tools/ConfigExport writes this next to config/ for a complete client export.</summary>
    public const string ExportManifest = "export.json";

    public JsonElement? Row(string table, long id)
    {
        // The key is formatted on the stack and looked up as a span: id.ToString() was a string per row read, and rows are
        // read thousands of times a second in combat. Same text as ToString() (current culture, as before).
        var rows = Table(table);
        Span<char> key = stackalloc char[24];
        if (rows is Dictionary<string, JsonElement> dict && dict.TryGetAlternateLookup<ReadOnlySpan<char>>(out var lookup)
            && id.TryFormat(key, out int written, default, System.Globalization.CultureInfo.CurrentCulture))
            return lookup.TryGetValue(key[..written], out var hit) ? hit : null;
        return rows.TryGetValue(id.ToString(), out var row) ? row : null;
    }

    /// <summary>The client's text tables: id -> {_iID, _kDes} (ConfigExport JSON of Localization_*.luac).</summary>
    public const string EnglishTable = "Localization_en", ChineseTable = "Localization_zh_CN";

    /// <summary>
    /// A text as the players see it: <see cref="ChineseTable"/>, the client's own Simplified Chinese, unless
    /// <see cref="ServerOptions.TextLanguage"/> is en. An id that table lacks, and every id of an export without it (an
    /// export before format 5), is English. Config "names" are arrays of text ids. The developers' note to translators
    /// some Chinese texts carry ("军需官（无需翻译）") is left out (<see cref="TranslatorNote"/>, inferred).
    /// </summary>
    public string Text(long id) => Texts().Shown.TryGetValue(id, out var text) ? text : "";

    /// <summary>
    /// The client's English text (<see cref="EnglishTable"/>) whatever players see: for the rules that read a text's
    /// wording (a buff that "loses HP", a boss skill that "pulls"), so they hold in every language.
    /// </summary>
    public string EnglishText(long id) => Texts().English.TryGetValue(id, out var text) ? text : "";

    private sealed record TextIndex(Dictionary<long, string> Shown, Dictionary<long, string> English);

    private TextIndex Texts() => _texts ?? BuildTexts();

    private TextIndex BuildTexts()
    {
        lock (_sync)
        {
            if (_texts is { } built) return built;
            var english = TextTable(EnglishTable);
            var shown = english;
            if (!string.Equals(options.Value.TextLanguage, ServerOptions.English, StringComparison.OrdinalIgnoreCase))
            {
                var chinese = TextTable(ChineseTable);
                if (chinese.Count == 0) LogNoShownTexts(log, ChineseTable);
                else
                {
                    shown = new Dictionary<long, string>(english);
                    foreach (var (id, text) in chinese) shown[id] = TranslatorNote.Strip(text);
                }
            }
            return _texts = new TextIndex(shown, english); // published only when complete; readers never see a half-built index
        }
    }

    private Dictionary<long, string> TextTable(string table)
    {
        var texts = new Dictionary<long, string>();
        foreach (var (_, row) in Table(table))
        {
            if (row.TryGetProperty("_iID", out var id) && row.TryGetProperty("_kDes", out var des)
                && des.ValueKind == JsonValueKind.String && des.GetString() is { } text)
                texts[id.GetInt64()] = text;
        }
        return texts;
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "No texts in config/{Table}.json: players see the server's texts (NPC names, mail) in English. Export the game data "
            + "again to show them in Simplified Chinese (./server.sh --reexport, or RO3Emu.exe export)")]
    private static partial void LogNoShownTexts(ILogger logger, string table);

    /// <summary>
    /// A localized text field [textId, param1, param2, ...] as players see it (<see cref="Text"/>): the text with @{n}
    /// replaced by the n-th parameter, as the client's GetWordNew does (NPCConfig 7010001 _kName [10470000361, "1"] is
    /// "Lv. 1 Ore Vein" in English).
    /// </summary>
    public string TextOf(JsonElement row, string field) => row.TryGetField(field, out var v) ? TextOf(v) : "";

    /// <summary>A localized text value [textId, param1, ...] as a config view reads it (a Raw field), placeholders filled.</summary>
    public string TextOf(JsonElement? value) => Fill(value, english: false);

    /// <summary><see cref="TextOf(JsonElement, string)"/> in English (<see cref="EnglishText"/>), for rules that compare or read the wording.</summary>
    public string EnglishTextOf(JsonElement row, string field) => row.TryGetField(field, out var v) ? Fill(v, english: true) : "";

    private string Fill(JsonElement? value, bool english)
    {
        if (value is not { ValueKind: JsonValueKind.Array } v || v.GetArrayLength() == 0 || !v[0].TryGetInt64(out var id))
            return "";
        string text = english ? EnglishText(id) : Text(id);
        for (int i = 1; i < v.GetArrayLength(); i++)
        {
            string placeholder = "@{" + i + "}";
            if (text.Contains(placeholder))
                text = text.Replace(placeholder, v[i].ValueKind == JsonValueKind.String ? v[i].GetString() : v[i].GetRawText());
        }
        return text;
    }

    public string ItemName(long itemId) => Row("ItemConfig", itemId) is { } row ? TextOf(row, "_iName") : "";

    /// <summary>
    /// Items whose name as players see it, or whose English name, contains <paramref name="text"/> (case-insensitive),
    /// the shortest matching name first; each with the name players see.
    /// </summary>
    public IEnumerable<(long Id, string Name)> FindItems(string text)
    {
        int Match(string name) => name.Contains(text, StringComparison.OrdinalIgnoreCase) ? name.Length : int.MaxValue;
        return Table("ItemConfig").Values
            .Select(r => (Id: r.GetProperty("_iID").GetInt64(), Field: r.TryGetField("_iName", out var name) ? name : (JsonElement?)null))
            .Select(i => (i.Id, Name: TextOf(i.Field), English: Fill(i.Field, english: true)))
            .Select(i => (i.Id, i.Name, Best: Math.Min(Match(i.Name), Match(i.English))))
            .Where(i => i.Best != int.MaxValue)
            .OrderBy(i => i.Best)
            .Select(i => (i.Id, i.Name));
    }

    /// <summary>JobConfig _kAttri: [[attrIdx, value], ...] base attributes of a career (Novice: Speed 113 = 700).</summary>
    public IReadOnlyDictionary<long, long> JobAttributes(int career)
    {
        var result = new Dictionary<long, long>();
        if (Row("JobConfig", career) is { } job && job.TryGetField("_kAttri", out var attri) && attri.ValueKind == JsonValueKind.Array)
        {
            foreach (var pair in attri.EnumerateArray())
                if (pair.ValueKind == JsonValueKind.Array && pair.GetArrayLength() == 2) result[pair[0].GetInt64()] = pair[1].GetInt64();
        }
        return result;
    }

    /// <summary>An integer field of a row (0 when absent or not a number), exact beyond 2^53.</summary>
    public static long Int(JsonElement row, string field) => Config.ConfigValue.Integral(row, field);

    /// <summary>A field holding [[id, value, ...], ...] (attribute lists): (id, first value) pairs.</summary>
    public static IEnumerable<(long Id, double Value)> Pairs(JsonElement row, string field) =>
        row.TryGetField(field, out var list) ? Pairs(list) : [];

    public static IEnumerable<(long Id, double Value)> Pairs(JsonElement? element)
    {
        if (element is not { ValueKind: JsonValueKind.Array } list) yield break;
        foreach (var pair in list.EnumerateArray())
        {
            if (pair.ValueKind == JsonValueKind.Array && pair.GetArrayLength() >= 2 && Number(pair[0]) is { } id && Number(pair[1]) is { } value)
                yield return ((long)id, value);
        }
    }

    /// <summary>A number, also when the Lua table stored it as a string ("2000").</summary>
    public static double? Number(JsonElement e) => Config.ConfigValue.Number(e);

    /// <summary>
    /// A skill template (Config/Skill/skill_<scriptShow>.lua exported to data/skills): m_fAtkRange (m), m_fTotalTime (s),
    /// m_kAtkPoints (hit moments in s on the template timeline).
    /// </summary>
    public JsonElement? SkillTemplate(long scriptShow) =>
        _skillTemplates.TryGetValue(scriptShow, out var known) ? known : _skillTemplates.GetOrAdd(scriptShow, LoadSkillTemplate(scriptShow));

    private JsonElement? LoadSkillTemplate(long scriptShow)
    {
        string key = "skills/skill_" + scriptShow;
        if (_frozen is { } frozen && frozen.TryGetValue(key, out var hit)) return hit.Values.Cast<JsonElement?>().FirstOrDefault();
        lock (_sync)
        {
            if (!_tables.TryGetValue(key, out var table))
            {
                var path = Path.Combine(Root, "skills", "skill_" + scriptShow + ".json");
                table = File.Exists(path) ? LoadObject(path) : [];
                _tables[key] = table;
            }
            return table.Values.Cast<JsonElement?>().FirstOrDefault();
        }
    }

    /// <summary>A whole table exported to data/skills (Lua_Config_EffectData: effect id -> definition).</summary>
    public IReadOnlyDictionary<string, JsonElement> SkillTemplateTable(string name)
    {
        string key = "skills/" + name;
        if (_frozen is { } frozen && frozen.TryGetValue(key, out var hit)) return hit;
        lock (_sync)
        {
            if (_tables.TryGetValue(key, out var table)) return table;
            var path = Path.Combine(Root, "skills", name + ".json");
            table = File.Exists(path) ? LoadObject(path) : [];
            _tables[key] = table;
            return table;
        }
    }

    public string MapName(long sceneEntry) => Row("MapConfig", sceneEntry) is { } row ? TextOf(row, "_iName") : "";
}

/// <summary>Runs <see cref="GameData.Preload"/> at startup, before the game loop and the gates start.</summary>
public sealed class GameDataPreload(GameData data) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) { data.Preload(); return Task.CompletedTask; }
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

using System.Globalization;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Data;
using Ro3Emu.Server.Data.Config;
using Ro3Emu.Server.Economy;
using Ro3Emu.Server.Game.Ownership;
using Ro3Emu.Server.Http;

namespace Ro3Emu.Server.Game.AiOps;

/// <summary>
/// The AI operator's view of a player and its side of a trade (docs/systems/ai-ops.md; a fork addition, not original
/// behavior): a role's level and the bag counts of named items, and items taken from the bag of a role in the game, all
/// or nothing and once per key. What the operator gives back goes by mail (/ro3emu/ai/mail), Base EXP as the virtual
/// item 100 within <see cref="AiOpsOptions.MaxExpPercent"/> of the role's current level.
/// </summary>
public static partial class AiOpsEndpoints
{
    /// <summary>Fork policy: the most items one lookup counts.</summary>
    internal const int MaxLookItems = 20;

    /// <summary>The delivery-key namespace of the operator's takes: the economy source of each (natural, once only).</summary>
    internal const string TakeKeyPrefix = KeyPrefix + "take/";

    /// <summary>The economy kind of a take: an operator removal, as the GM's !delitem.</summary>
    internal const string TakeKind = "cd13a/character-gm-remove";

    public sealed record TakeRequest(long Role, string? Key, MailItem[]? Items);

    /// <summary>A role as the operator sees it: Items is null while it is not in the game.</summary>
    public sealed record RoleView(long Role, string Name, bool Online, int Level, long LevelExp, long MaxExp,
        Dictionary<string, long>? Items);

    /// <summary>A take: Taken, or why not ("offline", "short" with the counts held).</summary>
    public sealed record TakeResult(bool Taken, string? Reason, Dictionary<string, long>? Held);

    private static void MapBag(WebApplication app)
    {
        // A role's level and bag counts: GET /ro3emu/ai/role?role=123&items=1200000,1200002
        app.MapGet("/ro3emu/ai/role", (HttpContext context, AiPersona persona, RoleStore roles, SessionRegistry sessions,
            GameLoop loop, CharacterService character) =>
            Guarded(persona, () => RoleAsync(context, persona.Options, roles, new LiveRoles(sessions, loop, character))))
            .RequireOperator();
        // Takes items from the bag of a role in the game, all or nothing, once per key:
        // POST /ro3emu/ai/take {"role":123,"key":"trade-42","items":[{"entry":1200000,"count":10}]}
        app.MapPost("/ro3emu/ai/take", (HttpContext context, AiPersona persona, RoleStore roles, GameData data,
            SessionRegistry sessions, GameLoop loop, CharacterService character, ILogger<AiPersona> log) =>
            Guarded(persona, () => TakeAsync(context, roles, data, new LiveRoles(sessions, loop, character), log))).RequireOperator();
    }

    /// <summary>What the operator reads and takes from roles in the game, on their sessions' loop.</summary>
    internal sealed class LiveRoles(SessionRegistry sessions, GameLoop loop, CharacterService character)
    {
        public CharacterService Character => character;

        /// <summary>The role's live base level and the counts of <paramref name="items"/>, or null while it is offline.</summary>
        public Task<(int Level, Dictionary<string, long> Items)?> ReadAsync(long role, IReadOnlyList<int> items) =>
            loop.InvokeAsync(async () => sessions.ByRole(role) is { Role: not null, Progress: not null } session
                ? await loop.OnSessionAsync(session, () => Task.FromResult<(int, Dictionary<string, long>)?>(
                    (session.Progress!.Level, Counts(session, items))))
                : null);

        public Dictionary<string, long> Counts(GameSession session, IEnumerable<int> items) =>
            items.Distinct().ToDictionary(i => i.ToString(CultureInfo.InvariantCulture), i => character.CountOf(session, i));

        /// <summary>Runs <paramref name="work"/> for the role's session under its own reservation; null while it is offline.</summary>
        public Task<T?> RunAsync<T>(long role, Func<GameSession, Task<T>> work) where T : class =>
            loop.InvokeAsync(async () =>
            {
                if (sessions.ByRole(role) is not { Role: not null } session) return null;
                T? result = null;
                Task Work() => loop.OnSessionAsync(session, async () => { result = await work(session); });
                if (loop.Owners is { } owners) await owners.RunSessionAsync("AI take", [ReservationKey.Role(role)], session, Work);
                else await Work();
                return result;
            });
    }

    private static async Task<IResult> RoleAsync(HttpContext context, AiOpsOptions options, RoleStore roles, LiveRoles live)
    {
        if (!long.TryParse(context.Request.Query["role"], NumberStyles.None, CultureInfo.InvariantCulture, out long id)
            || await roles.GetAsync(id) is not { } role)
            return Results.BadRequest("unknown role");
        if (LookItems(context.Request.Query["items"].ToString()) is not { } items)
            return Results.BadRequest($"items must be at most {MaxLookItems} item ids, comma separated");
        var read = await live.ReadAsync(id, items);
        int level = read?.Level ?? role.Level;
        long levelExp = live.Character.BaseExpNeed(level);
        return Results.Json(new RoleView(id, role.Name, read != null, level, levelExp, ExpCap(levelExp, options), read?.Items));
    }

    /// <summary>The item ids of a lookup ("1200000,1200002"), or null when one is not a positive id or there are too many.</summary>
    internal static List<int>? LookItems(string text)
    {
        var parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        List<int> items = [];
        foreach (string part in parts)
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int item) || item <= 0) return null;
            items.Add(item);
        }
        return items.Count <= MaxLookItems ? items : null;
    }

    /// <summary>The most Base EXP one grant gives at a level that needs <paramref name="levelExp"/> (fork policy).</summary>
    internal static long ExpCap(long levelExp, AiOpsOptions options) => levelExp * Math.Clamp(options.MaxExpPercent, 0, 100) / 100;

    private static async Task<IResult> TakeAsync(HttpContext context, RoleStore roles, GameData data, LiveRoles live, ILogger log)
    {
        var body = await ReadJsonAsync<TakeRequest>(context);
        if (body == null) return Results.BadRequest("expected a JSON take request");
        if (TakeRefusal(body) is { } refusal) return Results.BadRequest(refusal);
        if (body.Items!.FirstOrDefault(i => ItemConfig.Get(data, i.Entry) == null) is { } unknown)
            return Results.BadRequest($"item {unknown.Entry} is not in the item table");
        if (await roles.GetAsync(body.Role) == null) return Results.BadRequest("unknown role");
        var cost = body.Items!.GroupBy(i => i.Entry).Select(g => (Entry: g.Key, Count: g.Sum(i => (long)i.Count))).ToList();
        try
        {
            var result = await live.RunAsync(body.Role, session => TakeFromAsync(session, live, cost, body.Key!))
                ?? new TakeResult(false, "offline", null);
            if (result.Taken) LogTaken(log, body.Role, body.Key!, string.Join(',', cost.Select(c => $"{c.Entry}x{c.Count}")));
            return Results.Json(result);
        }
        catch (EconomyOperationConflictException) { return Results.Conflict("key already used"); }
        catch (OperationCanceledException) { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
    }

    /// <summary>One exchange that only pays: a short bag changes nothing and reports what the role holds.</summary>
    private static async Task<TakeResult> TakeFromAsync(GameSession session, LiveRoles live,
        List<(int Entry, long Count)> cost, string key)
    {
        var character = live.Character;
        var taken = await character.ExchangeAsync(session, new ExchangeRequest
        {
            Cost = cost,
            Persist = tx => tx.WithEconomy(character.FamilyEconomy(session, TakeKind, cost, [],
                new { Key = key, Items = cost.Select(c => new { c.Entry, c.Count }) }, TakeKeyPrefix + key)),
        });
        return taken != null ? new TakeResult(true, null, null)
            : new TakeResult(false, "short", live.Counts(session, cost.Select(c => c.Entry)));
    }

    /// <summary>Why a take is refused before it reaches the bag, or null. Base EXP and the other virtual rewards are
    /// not bag items, so they cannot be taken.</summary>
    internal static string? TakeRefusal(TakeRequest body)
    {
        var items = body.Items ?? [];
        return body.Role <= 0 ? "role is required"
            : string.IsNullOrWhiteSpace(body.Key) || body.Key.Length > MaxKeyLength ? $"key must be 1 to {MaxKeyLength} characters"
            : items.Length is 0 || items.Length > MaxLookItems ? $"1 to {MaxLookItems} items"
            : items.Any(i => i.Entry is <= 0 or ItemId.BaseExp or ItemId.JobExp || i.Count <= 0)
                ? "each item needs a bag item id and a positive count"
            : null;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "AI persona took from role {Role} for {Key}: {Items}")]
    private static partial void LogTaken(ILogger logger, long role, string key, string items);
}

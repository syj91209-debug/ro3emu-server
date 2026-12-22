using System.Globalization;
using System.Text.Json;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Economy;
using Ro3Emu.Server.Http;

namespace Ro3Emu.Server.Game.AiOps;

/// <summary>
/// The AI operator's channel (docs/systems/ai-ops.md; a fork addition, not original behavior), under
/// <see cref="OpsEndpoints.RequireOperator{TBuilder}"/>: what players whispered the <see cref="AiPersona"/>, its replies
/// as whispers, item grants as mail and Kafra Points grants (KafraPointsService), once per key. 404 while
/// Ro3Emu:AiOps is off, 503 until the persona exists.
/// </summary>
public static partial class AiOpsEndpoints
{
    /// <summary>Fork policy: the longest grant key, mail title and mail text.</summary>
    internal const int MaxKeyLength = 64, MaxTitleLength = 32, MaxMailTextLength = 1000;

    /// <summary>The delivery-key namespace of the operator's grants (MailService.SendRawOnceAsync).</summary>
    internal const string KeyPrefix = "ai/";

    private const int DefaultInbox = 50, MaxInbox = 200;

    public sealed record InboxLine(string Id, long Role, string? Name, long Time, string Text);
    public sealed record AckRequest(string[]? Ids);
    public sealed record MailItem(int Entry, int Count);
    public sealed record MailRequest(long Role, string? Key, string? Title, string? Content, MailItem[]? Items);
    public sealed record PointsRequest(long Role, string? Key, long Amount, string? Note);

    public static void Map(WebApplication app)
    {
        // Whispers to the persona not yet acknowledged, oldest first: GET /ro3emu/ai/inbox?limit=50
        app.MapGet("/ro3emu/ai/inbox", (HttpContext context, AiPersona persona, PrivateChatStore chats, RoleStore roles) =>
            Guarded(persona, () => InboxAsync(context, persona.RoleId, chats, roles))).RequireOperator();
        // Marks inbox lines handled: POST /ro3emu/ai/ack {"ids":["12","13"]}
        app.MapPost("/ro3emu/ai/ack", (HttpContext context, AiPersona persona, PrivateChatStore chats) =>
            Guarded(persona, () => AckAsync(context, persona.RoleId, chats))).RequireOperator();
        // Whispers a role as the persona: POST /ro3emu/ai/reply?role=123 body "text"
        app.MapPost("/ro3emu/ai/reply", (HttpContext context, AiPersona persona, ChatService chat, RoleStore roles,
            GameLoop loop, ILogger<AiPersona> log) =>
            Guarded(persona, () => ReplyAsync(context, persona, chat, roles, loop, log))).RequireOperator();
        // Grants items by mail, once per key:
        // POST /ro3emu/ai/mail {"role":123,"key":"ticket-42","title":"...","content":"...","items":[{"entry":1,"count":1}]}
        app.MapPost("/ro3emu/ai/mail", (HttpContext context, AiPersona persona, MailService mail, RoleStore roles,
            SessionRegistry sessions, GameLoop loop, CharacterService character, ILogger<AiPersona> log) =>
            Guarded(persona, () => MailAsync(context, persona, mail, roles, new LiveRoles(sessions, loop, character), log)))
            .RequireOperator();
        // Grants Kafra Points to the role's account, once per key: POST /ro3emu/ai/points {"role":123,"key":"event-7","amount":500,"note":"..."}
        app.MapPost("/ro3emu/ai/points", (HttpContext context, AiPersona persona, RoleStore roles, KafraPointsService points,
            ILogger<AiPersona> log) => Guarded(persona, () => GrantPointsAsync(context, roles, points, log))).RequireOperator();
        // The Kafra Points of the role's account: GET /ro3emu/ai/points?role=123
        app.MapGet("/ro3emu/ai/points", (HttpContext context, AiPersona persona, RoleStore roles, KafraPointsService points) =>
            Guarded(persona, () => PointsAsync(context, roles, points))).RequireOperator();
        MapBag(app);
    }

    private static Task<IResult> Guarded(AiPersona persona, Func<Task<IResult>> handle) =>
        !persona.Enabled ? Task.FromResult(Results.NotFound())
        : persona.RoleId == 0 ? Task.FromResult(Results.StatusCode(StatusCodes.Status503ServiceUnavailable))
        : handle();

    private static async Task<IResult> InboxAsync(HttpContext context, long persona, PrivateChatStore chats, RoleStore roles)
    {
        int limit = int.TryParse(context.Request.Query["limit"], NumberStyles.None, CultureInfo.InvariantCulture, out int n)
            ? Math.Clamp(n, 1, MaxInbox) : DefaultInbox;
        var lines = chats.UndeliveredTo(persona, limit);
        var names = new Dictionary<long, string?>();
        var inbox = new List<InboxLine>(lines.Count);
        foreach (var line in lines)
        {
            long from = long.Parse(line.SenderId, CultureInfo.InvariantCulture);
            if (!names.TryGetValue(from, out string? name)) names[from] = name = (await roles.GetAsync(from))?.Name;
            inbox.Add(new InboxLine(line.MessageId, from, name, (long)line.SendTime, line.Content));
        }
        return Results.Json(inbox);
    }

    private static async Task<IResult> AckAsync(HttpContext context, long persona, PrivateChatStore chats)
    {
        var body = await ReadJsonAsync<AckRequest>(context);
        if (body?.Ids is not { } ids) return Results.BadRequest("expected {\"ids\":[...]}");
        foreach (string id in ids.Where(id => !string.IsNullOrEmpty(id))) chats.MarkDelivered(persona, id);
        return Results.Json(new { acked = ids.Length });
    }

    private static async Task<IResult> ReplyAsync(HttpContext context, AiPersona persona, ChatService chat, RoleStore roles,
        GameLoop loop, ILogger log)
    {
        if (!long.TryParse(context.Request.Query["role"], NumberStyles.None, CultureInfo.InvariantCulture, out long role)
            || role == persona.RoleId || await roles.GetAsync(role) == null)
            return Results.BadRequest("unknown role");
        using var reader = new StreamReader(context.Request.Body);
        string text = (await reader.ReadToEndAsync()).Trim();
        int max = persona.Options.MaxReplyLength;
        if (text.Length == 0 || text.Length > max) return Results.BadRequest($"reply must be 1 to {max} characters");
        bool pushed = await loop.InvokeAsync(() => chat.WhisperAsAsync(persona.RoleId, role, text));
        LogReplied(log, role, pushed);
        return Results.Json(new { pushed });
    }

    private static async Task<IResult> MailAsync(HttpContext context, AiPersona persona, MailService mail, RoleStore roles,
        LiveRoles live, ILogger log)
    {
        var body = await ReadJsonAsync<MailRequest>(context);
        if (body == null) return Results.BadRequest("expected a JSON mail request");
        if (Refusal(body, persona.Options) is { } refusal) return Results.BadRequest(refusal);
        if (await ExpRefusalAsync(body, persona.Options, roles, live) is { } overCap) return Results.BadRequest(overCap);
        var items = (body.Items ?? []).Select(i => new MailService.Attachment(i.Entry, i.Count)).ToList();
        try
        {
            string id = await mail.SendRawOnceAsync(body.Role, body.Title!.Trim(), body.Content?.Trim() ?? "", items,
                KeyPrefix + body.Key, _ => { });
            if (log.IsEnabled(LogLevel.Information))
            {
                // A local, not an argument: CA1873 does not see this guard around a static generated log method.
                string granted = string.Join(',', items.Select(i => $"{i.Entry}x{i.Count}"));
                LogMailed(log, body.Role, body.Key!, granted, id);
            }
            return Results.Json(new { id });
        }
        catch (ArgumentException e) { return Results.BadRequest(e.Message); }
        catch (EconomyOperationConflictException) { return Results.Conflict("key already used for another grant"); }
    }

    /// <summary>Why a grant is refused before it reaches the mailbox (fork policy and Ro3Emu:AiOps caps), or null.</summary>
    internal static string? Refusal(MailRequest body, AiOpsOptions options)
    {
        var items = body.Items ?? [];
        return body.Role <= 0 ? "role is required"
            : string.IsNullOrWhiteSpace(body.Key) || body.Key.Length > MaxKeyLength ? $"key must be 1 to {MaxKeyLength} characters"
            : string.IsNullOrWhiteSpace(body.Title) || body.Title.Trim().Length > MaxTitleLength
                ? $"title must be 1 to {MaxTitleLength} characters"
            : body.Content?.Trim().Length > MaxMailTextLength ? $"content must be at most {MaxMailTextLength} characters"
            : items.Length > options.MaxMailItems ? $"at most {options.MaxMailItems} items"
            : items.Any(i => i.Entry <= 0 || i.Count <= 0 || i.Entry != ItemId.BaseExp && i.Count > options.MaxItemCount)
                ? $"each item needs an entry and a count of 1 to {options.MaxItemCount}"
            : null;
    }

    /// <summary>Why the Base EXP of a grant (item 100) is over <see cref="AiOpsOptions.MaxExpPercent"/> of the role's
    /// current level, or null: the live level while it is in the game, else the saved one.</summary>
    private static async Task<string?> ExpRefusalAsync(MailRequest body, AiOpsOptions options, RoleStore roles, LiveRoles live)
    {
        long exp = (body.Items ?? []).Where(i => i.Entry == ItemId.BaseExp).Sum(i => (long)i.Count);
        if (exp == 0) return null;
        if (await roles.GetAsync(body.Role) is not { } role) return "unknown role";
        int level = (await live.ReadAsync(role.Id, []))?.Level ?? role.Level;
        long cap = ExpCap(live.Character.BaseExpNeed(level), options);
        return exp <= cap ? null : $"at most {cap} Base EXP at level {level} ({options.MaxExpPercent}% of the level)";
    }

    private static async Task<IResult> GrantPointsAsync(HttpContext context, RoleStore roles, KafraPointsService points, ILogger log)
    {
        var body = await ReadJsonAsync<PointsRequest>(context);
        if (body == null) return Results.BadRequest("expected a JSON points request");
        if (PointsRefusal(body) is { } refusal) return Results.BadRequest(refusal);
        if (body.Role <= 0 || await roles.GetAsync(body.Role) is not { } role) return Results.BadRequest("unknown role");
        var result = await points.GrantAsync(role.Account, body.Amount, $"kafra/{KeyPrefix}{body.Key}", AiActor,
            string.IsNullOrWhiteSpace(body.Note) ? null : body.Note.Trim(), role.Id);
        if (result.Status == KafraChangeStatus.UnknownAccount) return Results.BadRequest("unknown role");
        LogPointsGranted(log, role.Id, body.Key!, body.Amount, result.Status);
        return Results.Json(new { applied = result.Status == KafraChangeStatus.Applied, balance = result.Balance });
    }

    private static async Task<IResult> PointsAsync(HttpContext context, RoleStore roles, KafraPointsService points)
    {
        if (!long.TryParse(context.Request.Query["role"], NumberStyles.None, CultureInfo.InvariantCulture, out long id)
            || await roles.GetAsync(id) is not { } role || await points.BalanceAsync(role.Account) is not { } balance)
            return Results.BadRequest("unknown role");
        return Results.Json(new { account = role.Account, balance, enabled = points.Enabled });
    }

    /// <summary>The ledger actor of the AI operator's grants.</summary>
    internal const string AiActor = "ai";

    /// <summary>Why a points grant is refused before it reaches the wallet, or null. The operator only gives: a correction
    /// that takes points back goes through the panel.</summary>
    internal static string? PointsRefusal(PointsRequest body) =>
        string.IsNullOrWhiteSpace(body.Key) || body.Key.Length > MaxKeyLength ? $"key must be 1 to {MaxKeyLength} characters"
        : body.Amount is <= 0 or > KafraPointsService.MaxChange ? $"amount must be 1 to {KafraPointsService.MaxChange}"
        : body.Note?.Trim().Length > KafraPointsService.MaxNoteLength ? $"note must be at most {KafraPointsService.MaxNoteLength} characters"
        : null;

    private static async Task<T?> ReadJsonAsync<T>(HttpContext context) where T : class
    {
        try { return await JsonSerializer.DeserializeAsync<T>(context.Request.Body, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "AI persona whispered role {Role} (online {Pushed})")]
    private static partial void LogReplied(ILogger logger, long role, bool pushed);

    [LoggerMessage(Level = LogLevel.Information, SkipEnabledCheck = true,
        Message = "AI persona mailed role {Role} grant {Key}: {Items} (letter {Letter})")]
    private static partial void LogMailed(ILogger logger, long role, string key, string items, string letter);

    [LoggerMessage(Level = LogLevel.Information, Message = "AI persona granted role {Role} Kafra Points {Key}: {Amount} ({Status})")]
    private static partial void LogPointsGranted(ILogger logger, long role, string key, long amount, KafraChangeStatus status);
}

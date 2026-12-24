using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using Ro3Emu.ClientHooks;
using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Data;
using Ro3Emu.Server.Maps;

namespace Ro3Emu.Server.Game;

/// <summary>What an account has done in the event: what its ledger keys say, and whether it took the letters.</summary>
internal sealed class ChristmasProgress
{
    private bool _accepted;

    /// <summary>The opening was read. Kept in memory only (a letter paid implies it): after a restart an account that
    /// delivered none reads the opening again.</summary>
    public bool Accepted { get => _accepted || Letters.Count > 0; set => _accepted = value; }
    public HashSet<int> Letters { get; } = [];
    /// <summary>The game days the merchant was found on.</summary>
    public HashSet<long> Days { get; } = [];
    public bool Finished { get; set; }

    public int LettersLeft => ChristmasScript.Letters - Letters.Count;
}

/// <summary>
/// The Christmas event 卡普拉的圣诞信 (docs/systems/christmas-letters.md): a fork addition and owner decision (2026-12-24), not
/// original behavior; every rule here is the fork's. Its NPCs are the client's own models placed for a session by this
/// service (ChristmasLettersService.World), shown only to a client whose hooks have the event's conversations (they say
/// hello on 77094, ChristmasScript). An NPC's 32700 is answered with the conversation that fits the account's progress
/// (ChristmasLettersService.Talk), and its reward is paid when the hooks report the conversation read, once per account
/// under a ledger key of its own. Progress is those keys, so it needs no table.
/// </summary>
public sealed partial class ChristmasLettersService(KafraPointsService points, AccountStore accounts, MailService mail, GameData data,
    WorldData worldData, SceneService scene, Deadlines deadlines, TimeProvider clock, IOptions<ServerOptions> options,
    ILogger<ChristmasLettersService> log) : IRoleLifecycle, Messaging.IMessageModule, Messaging.INpcInteractionHandler
{
    private const string DayDeadline = "christmas-day", NoticeDeadline = "christmas-notice", HintDeadline = "christmas-hint";
    private const int MaxRequestBytes = 64;

    /// <summary>From the hello to the marquee, after the daily draw's (KafraDailyDraw.NoticeDelay); and from a town's
    /// arrival to its hint (inferred: the client shows no marquee while the map loads).</summary>
    internal static readonly TimeSpan NoticeDelay = TimeSpan.FromSeconds(15), HintDelay = TimeSpan.FromSeconds(5);

    /// <summary>A session whose client has the event's conversations.</summary>
    private sealed class Guest(string account, ChristmasProgress progress)
    {
        public string Account => account;
        public ChristmasProgress Progress { get; set; } = progress;
        /// <summary>The GM test aid: the event is open for this session on <see cref="Progress"/> of its own, and pays nothing.</summary>
        public bool Preview { get; set; }
        public HashSet<long> Visible { get; } = [];
        public Talk? Talk { get; set; }
        /// <summary>The employee tells of the letters left at every other talk, else of the merchant.</summary>
        public bool TellLetters { get; set; }
        public HashSet<long> Hinted { get; } = [];
    }

    private static readonly SessionSlot<Guest> GuestSlot = new();
    private readonly ChristmasLettersOptions _options = options.Value.ChristmasLetters;
    // One object per account, whichever of its roles is on; read once from the ledger, which only this service writes.
    private readonly ConcurrentDictionary<string, ChristmasProgress> _progress = new(StringComparer.Ordinal);

    private long Today => GameCalendar.CurrentDayNumber(clock);
    private bool Enabled => _options.Enabled && points.Enabled;
    private bool Open(Guest guest) => guest.Preview || (Today >= _options.FromDay && Today <= _options.UntilDay);

    void Messaging.IMessageModule.Map(Messaging.MessageRoutes routes) =>
        routes.Map(ChristmasScript.MsgId, "christmas", Messaging.RouteAdmission.Role, HandleAsync);

    void IRoleLifecycle.RegisterLifecycle(RoleLifecycleBuilder builder) =>
        builder.OnMove(RoleLifecycleOrder.MoveChristmasLetters, "ChristmasLettersService.Moved", SyncAsync);

    /// <summary>Subscribes to the scene (ActivitiesComposition.WireActivities).</summary>
    internal void Wire()
    {
        scene.Loaded.Subscribe(LoadedAsync);
        scene.Resync.Subscribe(ResyncAsync);
        scene.Leaving.Subscribe(LeavingAsync);
    }

    /// <summary>77094: the hooks have the event's rows, or a conversation was read to its end.</summary>
    internal async Task HandleAsync(GameSession session, uint msgId, ReadOnlyMemory<byte> body)
    {
        if (!Enabled || session.IsBot || session.Role == null || session.Account is not { } account || body.Length > MaxRequestBytes) return;
        string text = Encoding.UTF8.GetString(body.Span);
        if (text == ChristmasScript.Hello) await HelloAsync(session, account);
        else if (text.StartsWith(ChristmasScript.Read, StringComparison.Ordinal) && session.GetSlot(GuestSlot) is { } guest
            && long.TryParse(text.AsSpan(ChristmasScript.Read.Length), NumberStyles.None, CultureInfo.InvariantCulture, out long dialogue))
            await ReadAsync(session, guest, dialogue);
    }

    /// <summary>The hooks repeat their hello (it has no answer): only the first of a session's role counts.</summary>
    private async Task HelloAsync(GameSession session, string account)
    {
        if (session.GetSlot(GuestSlot) != null) return;
        var progress = await ProgressAsync(account);
        if (session.Role == null || session.Account != account || session.GetSlot(GuestSlot) != null) return;
        var guest = new Guest(account, progress);
        session.SetSlot(GuestSlot, guest);
        await StartDayAsync(session, guest);
    }

    /// <summary>The day's merchant and marquee, at the hello and again when the day turns (05:00) with the role online.</summary>
    private async Task StartDayAsync(GameSession session, Guest guest)
    {
        await FindMerchantAsync();
        await SyncAsync(session);
        deadlines.Set(session, DayDeadline, GameCalendar.NextDayStart(clock), (s, _, _, _) =>
            s.GetSlot(GuestSlot) is { } current ? StartDayAsync(s, current) : Task.CompletedTask);
        deadlines.Set(session, NoticeDeadline, clock.GetUtcNow() + NoticeDelay, (s, _, _, _) =>
            s.GetSlot(GuestSlot) is { } current && Notice(current) is { Length: > 0 } text ? GmCommands.ReplyAsync(s, text) : Task.CompletedTask);
    }

    private async Task<ChristmasProgress> ProgressAsync(string account)
    {
        if (_progress.TryGetValue(account, out var known)) return known;
        var progress = new ChristmasProgress();
        string prefix = Key(account, "");
        foreach (string key in await accounts.ReadKafraKeysAsync(account, prefix))
        {
            string[] step = key[prefix.Length..].Split('/');
            if (step is [FinaleStep]) progress.Finished = true;
            else if (step is [LetterStep, var letter] && int.TryParse(letter, CultureInfo.InvariantCulture, out int number)) progress.Letters.Add(number);
            else if (step is [DayStep, var day] && long.TryParse(day, CultureInfo.InvariantCulture, out long found)) progress.Days.Add(found);
        }
        return _progress.GetOrAdd(account, progress);
    }

    private const string LetterStep = "letter", DayStep = "day", FinaleStep = "finale";

    /// <summary>The ledger key of one of the account's rewards; the year lets a later Christmas pay again.</summary>
    private string Key(string account, string step) => $"kafra/xmas/{_options.From[..4]}/{account}/{step}";

    private static string Numbered(string step, long number) => string.Create(CultureInfo.InvariantCulture, $"{step}/{number}");

    private bool FinaleReady(ChristmasProgress progress) =>
        !progress.Finished && progress.LettersLeft == 0 && progress.Days.Count >= _options.MeetingsNeeded;

    /// <summary>After EscortHour, and on until the day turns.</summary>
    private bool Evening => clock.GetLocalNow().Hour is var hour && (hour >= _options.EscortHour || hour < GameCalendar.ResetHour);
}

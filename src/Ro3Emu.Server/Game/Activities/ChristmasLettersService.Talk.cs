using System.Globalization;
using Romsg;
using Ro3Emu.ClientHooks;
using Ro3Emu.Server.Data.Config;

namespace Ro3Emu.Server.Game;

/// <summary>The event's conversations and rewards.</summary>
public sealed partial class ChristmasLettersService
{
    /// <summary>An opened conversation that does something once read, and the dialogue ids that report it read.</summary>
    private sealed record Talk(long Uid, long Dialogue, long[] Finishes);

    private const string LedgerActor = "christmas";
    /// <summary>As SceneService: how far the player may stand from an NPC it talks to (its _iInteractDistance is 2; positions lag).</summary>
    private const float TalkDistance = 10;
    private const int KafraTeleport = 9; // SceneService.InteractKafraTeleport, an interaction of the employee's own row

    // Accounts whose finale is being paid: its mail is keyed by role, and an account may finish it once.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _finishing = new(StringComparer.Ordinal);

    int Messaging.INpcInteractionHandler.Order => 50; // its uids are its own: before the handlers that read the world's NPCs

    /// <summary>32700 on one of the event's NPCs. The answer names the conversation's own NPCInteractConfig row, which the
    /// hooks added and the client runs (LC_DAL_Interact._onInteractResponse).</summary>
    async Task<bool> Messaging.INpcInteractionHandler.TryInteractAsync(GameSession session, NpcInteractionReq request)
    {
        if (request.NpcUid < UidBase || request.NpcUid >> 40 != UidBase >> 40) return false;
        var guest = session.GetSlot(GuestSlot);
        int result = Check(session, guest, request.NpcUid, out var actor);
        if (guest == null || actor == null || result != 0 || (result = CheckRequest(session, actor, request)) != 0)
        {
            await session.SendGameAsync(SceneService.NpcInteraction, new NpcInteractionRsp { Req = request, Result = result });
            return true;
        }
        bool teleport = Teleports(actor, request);
        long dialogue = teleport ? 0 : Converse(guest, actor);
        if (dialogue != 0) request.InteractionId = (int)dialogue;
        await session.SendGameAsync(SceneService.NpcInteraction, new NpcInteractionRsp { Req = request });
        if (teleport) await TravelAsync(session, request.TargetSceneEntry, worldData.Map(request.TargetSceneEntry)?.KafraArrival);
        else if (dialogue == 0) await GmCommands.ReplyAsync(session, "卡普拉职员那里好像有一封给我的信……请先到普隆德拉找卡普拉职员接信。");
        return true;
    }

    private static bool Teleports(Actor actor, NpcInteractionReq request) =>
        actor.Part == Part.Employee && request.InteractionId == KafraTeleport;

    private int CheckRequest(GameSession session, Actor actor, NpcInteractionReq request) =>
        (request.SceneConfigId == 0 || request.SceneConfigId == session.SceneEntry)
        && (Teleports(actor, request) ? worldData.IsKafraDestination(request.TargetSceneEntry)
            : NPCConfig.Get(data, actor.Npc)?.InteractId.Contains(request.InteractionId) != false) ? 0 : ErrorCodes.NpcParameter;

    private int Check(GameSession session, Guest? guest, long uid, out Actor? actor)
    {
        actor = null;
        if (session.SceneLoading) return ErrorCodes.SwitchingScenes;
        if (guest == null || !Open(guest)) return ErrorCodes.ActivityClosed;
        actor = ActorsOn(session, guest).Find(a => a.Uid == uid);
        if (actor == null || !guest.Visible.Contains(uid)) return ErrorCodes.NpcMissing;
        if (session.Dead) return ErrorCodes.NpcParameter;
        return Distance(session, actor.At) <= TalkDistance ? 0 : ErrorCodes.NpcTooFar;
    }

    /// <summary>The conversation <paramref name="actor"/> opens now; 0: the NPC's own, for a recipient whose letter was not
    /// taken yet.</summary>
    private long Converse(Guest guest, Actor actor)
    {
        var progress = guest.Progress;
        long dialogue = actor.Part switch
        {
            Part.Employee => EmployeeDialogue(guest),
            Part.FinaleMerchant => progress.Finished ? ChristmasScript.MerchantAfter : ChristmasScript.Finale,
            Part.Merchant => progress.Days.Contains(Today) ? ChristmasScript.MerchantMet
                : ChristmasScript.Encounter(Math.Min(progress.Days.Count + 1, ChristmasScript.Encounters)),
            _ => progress.Letters.Contains(actor.Number) ? ChristmasScript.LetterDone(actor.Number)
                : progress.Accepted ? ChristmasScript.Letter(actor.Number) : 0,
        };
        bool pays = dialogue is ChristmasScript.Opening or ChristmasScript.Finale
            || (actor.Part == Part.Merchant && dialogue != ChristmasScript.MerchantMet)
            || (actor.Part == Part.Recipient && dialogue == ChristmasScript.Letter(actor.Number));
        guest.Talk = pays ? new(actor.Uid, dialogue, ChristmasScript.Endings(dialogue))
            : actor.Part == Part.Employee && TellsWhere(dialogue) && MayEscort(guest) ? new(actor.Uid, dialogue, [ChristmasScript.Escort]) : null;
        return dialogue;
    }

    /// <summary>Only the conversation about the merchant's place offers the escort.</summary>
    private static bool TellsWhere(long dialogue) => dialogue >= ChristmasScript.Clue(0, 0, evening: false);

    private bool MayEscort(Guest guest) => (Evening || guest.Preview) && !guest.Progress.Days.Contains(Today);

    private long EmployeeDialogue(Guest guest)
    {
        var progress = guest.Progress;
        if (!progress.Accepted) return ChristmasScript.Opening;
        if (FinaleReady(progress)) return ChristmasScript.Finale;
        bool letters = guest.TellLetters && progress.LettersLeft > 0;
        guest.TellLetters = !letters;
        if (letters) return ChristmasScript.LettersLeft(progress.LettersLeft);
        if (progress.Days.Contains(Today) || _spot is not { } spot || spot.Day != Today) return ChristmasScript.EmployeeMet;
        return ChristmasScript.Clue(Array.IndexOf(ChristmasScript.Maps, spot.Map), spot.Direction, MayEscort(guest));
    }

    /// <summary>A conversation was read to its end: only the one this session has open, still beside its NPC, and once.</summary>
    private async Task ReadAsync(GameSession session, Guest guest, long dialogue)
    {
        if (guest.Talk is not { } talk || !talk.Finishes.Contains(dialogue)) return;
        guest.Talk = null;
        if (Check(session, guest, talk.Uid, out var actor) != 0 || actor == null) return;
        if (dialogue == ChristmasScript.Escort)
        {
            if (MayEscort(guest)) await EscortAsync(session);
            return;
        }
        if (talk.Dialogue == ChristmasScript.Opening)
        {
            guest.Progress.Accepted = true;
            await GmCommands.ReplyAsync(session, "收下了六封信！收信人在：" + string.Join("、", LettersLeft(guest.Progress)) + "。");
        }
        else if (talk.Dialogue == ChristmasScript.Finale) await FinishAsync(session, guest);
        else if (actor.Part == Part.Recipient) await DeliverAsync(session, guest, actor);
        else await MeetAsync(session, guest);
        await SyncAsync(session); // the finale's merchant comes once everything for it is done
    }

    private async Task DeliverAsync(GameSession session, Guest guest, Actor actor)
    {
        if (guest.Progress.Letters.Contains(actor.Number)
            || !await PayAsync(session, guest, _options.LetterPoints, Numbered(LetterStep, actor.Number), $"圣诞信 {actor.Number}")) return;
        guest.Progress.Letters.Add(actor.Number);
        await RewardedAsync(session, guest, _options.LetterPoints);
    }

    private async Task MeetAsync(GameSession session, Guest guest)
    {
        long day = Today;
        if (guest.Progress.Days.Contains(day)
            || !await PayAsync(session, guest, _options.MerchantPoints, Numbered(DayStep, day), "圣诞活动：找到礼物商人")) return;
        guest.Progress.Days.Add(day);
        await RewardedAsync(session, guest, _options.MerchantPoints);
    }

    /// <summary>Credits a step's points under its key; true when the step is done, now or earlier. A failure leaves it open:
    /// the player reads the conversation again.</summary>
    private async Task<bool> PayAsync(GameSession session, Guest guest, long amount, string step, string note)
    {
        if (guest.Preview) return true;
        if (session.Role is not { } role) return false;
        var result = await points.GrantAsync(guest.Account, amount, Key(guest.Account, step), LedgerActor, note, role.Id);
        if (result.Status == KafraChangeStatus.Applied) LogPaid(log, guest.Account, role.Id, amount, step);
        return result.Status is KafraChangeStatus.Applied or KafraChangeStatus.Duplicate;
    }

    private Task RewardedAsync(GameSession session, Guest guest, long amount) => GmCommands.ReplyAsync(session, Paid(guest, amount) + Next(guest.Progress));

    private static string Paid(Guest guest, long amount) => guest.Preview ? "（预览，不发点数）"
        : string.Create(CultureInfo.InvariantCulture, $"获得 {amount} 卡普拉点数！");

    /// <summary>The finale's points and its item by mail, in one transaction, once per account.</summary>
    private async Task FinishAsync(GameSession session, Guest guest)
    {
        if (session.Role is not { } role || !FinaleReady(guest.Progress) || !_finishing.TryAdd(guest.Account, true)) return;
        try
        {
            if (!guest.Preview && !await accounts.HasKafraKeyAsync(Key(guest.Account, FinaleStep))) await SendFinaleAsync(session, guest, role.Id);
            guest.Progress.Finished = true;
            await GmCommands.ReplyAsync(session, Paid(guest, _options.FinalePoints) + "谢谢您陪大家过了这个圣诞节，礼物已寄到您的邮箱。");
        }
        finally { _finishing.TryRemove(guest.Account, out _); }
    }

    private async Task SendFinaleAsync(GameSession session, Guest guest, long role)
    {
        string key = Key(guest.Account, FinaleStep);
        MailService.Attachment[] gift = [];
        if (_options.FinaleItem > 0)
        {
            if (data.Row("ItemConfig", _options.FinaleItem) != null) gift = [new(_options.FinaleItem, 1)];
            else LogNoItem(log, _options.FinaleItem);
        }
        var change = points.Change(guest.Account, await points.WalletAsync(guest.Account), _options.FinalePoints, KafraPointsService.Grant, key,
            role, "圣诞活动：结局", LedgerActor);
        await mail.SendRawOnceAsync(role, "卡普拉的圣诞信", string.Create(CultureInfo.InvariantCulture,
            $"汤还热着，灯还亮着，第一排的位子也给你留着。谢谢你替我们把信送到。\n{_options.FinalePoints} 卡普拉点数已经存入您的账号。\n\n——奶奶、爷爷、护林员、补考生、舞娘、小孩和礼物商人"),
            gift, key, tx => tx.Add(change), session.Owners?.Current, DateTimeOffset.MaxValue);
        LogPaid(log, guest.Account, role, _options.FinalePoints, FinaleStep);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Christmas letters: account {Account} (role {Role}) was paid {Points} for {Step}")]
    private static partial void LogPaid(ILogger logger, string account, long role, long points, string step);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Christmas letters: the finale's item {Item} is not in ItemConfig; the mail goes without it")]
    private static partial void LogNoItem(ILogger logger, int item);
}

using System.Globalization;
using Ro3Emu.ClientHooks;
using Ro3Emu.Server.Maps;

namespace Ro3Emu.Server.Game;

/// <summary>The event's marquees (BROADCAST_NOTIFY 83270), in Chinese like its script, and its GM test aid.</summary>
public sealed partial class ChristmasLettersService
{
    private static readonly string[] RecipientNames = ["奶奶", "爷爷", "护林员", "补考生", "舞娘", "小孩"];
    private static readonly string[] TownNames = ["普隆德拉", "伊斯鲁德", "斐扬", "吉芬", "梦罗克", "艾尔贝塔"];
    private static readonly string[] Compass = ["东", "东北", "北", "西北", "西", "西南", "南", "东南"];

    private static IEnumerable<string> LettersLeft(ChristmasProgress progress) =>
        TownNames.Where((_, i) => !progress.Letters.Contains(i + 1));

    /// <summary>The day's marquee; empty while the event is closed, or when nothing is left to do today.</summary>
    private string Notice(Guest guest)
    {
        if (!Open(guest)) return "";
        var progress = guest.Progress;
        string text = _spot is { } spot && spot.Day == Today && !progress.Days.Contains(Today)
            ? $"礼物商人今天在{ChristmasScript.MapNames[Array.IndexOf(ChristmasScript.Maps, spot.Map)]}附近迷路了，普隆德拉的卡普拉职员知道他在哪一带。" : "";
        if (!progress.Accepted) text += $"有六封没有寄信人的信等着送出去，请到普隆德拉找卡普拉职员（{Where(Town[0])}）。";
        else if (!progress.Finished) text += Next(progress);
        return text.Length > 0 ? "【卡普拉的圣诞信】" + text : "";
    }

    /// <summary>What is left before the finale.</summary>
    private string Next(ChristmasProgress progress)
    {
        if (progress.Finished) return "";
        if (FinaleReady(progress)) return "六封信都送到了！请回普隆德拉找卡普拉职员。";
        int meetings = _options.MeetingsNeeded - progress.Days.Count;
        string text = !progress.Accepted ? ""
            : progress.LettersLeft > 0 ? $"还有 {progress.LettersLeft} 封信没有送到：{string.Join("、", LettersLeft(progress))}。" : "六封信都送到了！";
        return meetings > 0 ? text + string.Create(CultureInfo.InvariantCulture, $"再在野外找到礼物商人 {meetings} 天，故事就会有结局。") : text;
    }

    /// <summary>On arriving in a town with a letter to deliver, where its recipient stands; once a session and town.</summary>
    private string? Hint(GameSession session, Guest guest)
    {
        if (!Open(guest) || session.InstanceId != 0 || !guest.Progress.Accepted || guest.Hinted.Contains(session.SceneEntry)) return null;
        var actor = Array.Find(Town, a => a.Part == Part.Recipient && a.Map == session.SceneEntry && !guest.Progress.Letters.Contains(a.Number));
        return actor == null ? null : $"这座城里有一封信要送：{RecipientNames[actor.Number - 1]}，{Where(actor)}。";
    }

    /// <summary>A town NPC's place seen from where a Kafra sets players down (+x is east, +z north).</summary>
    private string Where(Actor actor)
    {
        var map = worldData.Map(actor.Map);
        if ((map?.KafraArrival ?? map?.Born) is not { } from) return "就在城里";
        float east = actor.At.X - from.X, north = actor.At.Z - from.Z;
        int eighth = (int)MathF.Round(MathF.Atan2(north, east) / (MathF.PI / 4));
        int metres = Math.Max(10, (int)MathF.Round(MathF.Sqrt(Square(east) + Square(north)) / 10) * 10);
        return string.Create(CultureInfo.InvariantCulture, $"从卡普拉传送点往{Compass[(eighth + Compass.Length) % Compass.Length]}约 {metres} 米");
    }

    internal const string GmUsage = "[preview | preview off | set <letters 0-6> <days 0-8> | goto <npc 0-7, 8 = the merchant>]"
        + " (Christmas event: status; preview plays it for you alone, whatever the date, and pays nothing)";

    /// <summary>TEST AID: a GM plays the event through before it opens. A preview has its own progress and writes nothing.</summary>
    internal async Task GmAsync(GameSession session, string[] args)
    {
        if (!Enabled || session.Account is not { } account) { await GmCommands.ReplyAsync(session, "The Christmas event is off."); return; }
        if (session.GetSlot(GuestSlot) is not { } guest)
        {
            await GmCommands.ReplyAsync(session, "This client has not said hello: it has no Christmas conversations.");
            return;
        }
        await FindMerchantAsync();
        switch (args)
        {
            case ["preview"]: (guest.Preview, guest.Progress) = (true, new ChristmasProgress()); break;
            case ["preview", "off"]: (guest.Preview, guest.Progress) = (false, await ProgressAsync(account)); break;
            case ["set", var letters, var days] when guest.Preview:
                guest.Progress = Played(int.Parse(letters, CultureInfo.InvariantCulture), int.Parse(days, CultureInfo.InvariantCulture));
                break;
            case ["goto", var to] when guest.Preview: await GotoAsync(session, int.Parse(to, CultureInfo.InvariantCulture)); return;
            case []: break;
            default: throw new ArgumentException(GmUsage);
        }
        guest.Talk = null;
        await SyncAsync(session);
        string state = guest.Preview ? "preview" : Open(guest) ? "open" : "closed";
        var progress = guest.Progress;
        await GmCommands.ReplyAsync(session, string.Create(CultureInfo.InvariantCulture,
            $"Christmas event: {state}, letters {progress.Letters.Count}, days {progress.Days.Count}, finished {progress.Finished}, ")
            + string.Create(CultureInfo.InvariantCulture, $"merchant today {_spot?.Map} at {_spot?.At.X:F0}, {_spot?.At.Z:F0}"));
    }

    /// <summary>Progress with the first letters delivered and the merchant found on earlier days, not today.</summary>
    private ChristmasProgress Played(int letters, int days)
    {
        var progress = new ChristmasProgress { Accepted = true };
        for (int i = 1; i <= Math.Clamp(letters, 0, ChristmasScript.Letters); i++) progress.Letters.Add(i);
        for (int i = 1; i <= Math.Clamp(days, 0, ChristmasScript.Encounters); i++) progress.Days.Add(Today - i);
        return progress;
    }

    private Task GotoAsync(GameSession session, int index) =>
        index < Town.Length ? TravelAsync(session, Town[index].Map, Beside(Town[index])) : EscortAsync(session);

    private MapPoint Beside(Actor actor)
    {
        var at = actor.At with { Z = actor.At.Z - 2 };
        return worldData.Map(actor.Map)?.Standable(at) ?? at;
    }
}

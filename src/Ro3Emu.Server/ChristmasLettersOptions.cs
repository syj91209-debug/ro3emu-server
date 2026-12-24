using Ro3Emu.ClientHooks;

namespace Ro3Emu.Server;

/// <summary>
/// The Christmas event 卡普拉的圣诞信 (docs/systems/christmas-letters.md): a fork addition and owner decision (2026-12-24), not
/// original behavior. An account carries six letters to six towns, finds a wandering merchant in another field every game
/// day, and ends the story in Prontera, for Kafra Points. Needs Kafra Points on and the launcher's client hooks. Off by
/// default.
/// </summary>
public sealed class ChristmasLettersOptions
{
    private const long MaxPoints = 100_000;

    public bool Enabled { get; set; }

    /// <summary>The first game day (yyyy-MM-dd), from its 05:00. Its year is part of the ledger keys, so another year pays again.</summary>
    public string From { get; set; } = "2026-12-25";

    /// <summary>The last game day (yyyy-MM-dd): the event ends at 05:00 of the day after.</summary>
    public string Until { get; set; } = "2027-01-01";

    /// <summary>Points for finding the merchant, once a game day.</summary>
    public long MerchantPoints { get; set; } = 1200;

    /// <summary>Points for each letter.</summary>
    public long LetterPoints { get; set; } = 700;

    /// <summary>Points for the finale.</summary>
    public long FinalePoints { get; set; } = 3000;

    /// <summary>The item mailed with the finale's points (ItemConfig; 1008003 is the sticker 圣诞袜); 0: none.</summary>
    public int FinaleItem { get; set; } = 1008003;

    /// <summary>On how many days the merchant must have been found before the finale, besides all six letters.</summary>
    public int MeetingsNeeded { get; set; } = 3;

    /// <summary>From this local hour until the day turns the employee takes a player to the merchant.</summary>
    public int EscortHour { get; set; } = 20;

    /// <summary>The fields the merchant may walk, of <see cref="ChristmasScript.Maps"/> (the script names no others); empty: all of them.</summary>
    public List<long> Maps { get; set; } = [];

    internal IReadOnlyList<long> Fields => Maps.Count > 0 ? Maps : ChristmasScript.Maps;

    /// <summary>The day numbers of <see cref="From"/> and <see cref="Until"/>; 0 when not a date.</summary>
    public long FromDay => KafraPointsOptions.DayNumber(From);
    public long UntilDay => KafraPointsOptions.DayNumber(Until);

    /// <summary>Refuses a value the event cannot run with, naming the option (called at start).</summary>
    public void Validate()
    {
        Require(FromDay > 0, nameof(From), From, "a date as yyyy-MM-dd");
        Require(UntilDay >= FromDay, nameof(Until), Until, "a date as yyyy-MM-dd, not before From");
        Require(MerchantPoints is >= 1 and <= MaxPoints, nameof(MerchantPoints), MerchantPoints, $"1 to {MaxPoints}");
        Require(LetterPoints is >= 1 and <= MaxPoints, nameof(LetterPoints), LetterPoints, $"1 to {MaxPoints}");
        Require(FinalePoints is >= 1 and <= MaxPoints, nameof(FinalePoints), FinalePoints, $"1 to {MaxPoints}");
        Require(FinaleItem >= 0, nameof(FinaleItem), FinaleItem, "an item id, or 0 for none");
        Require(MeetingsNeeded >= 0 && MeetingsNeeded <= UntilDay - FromDay + 1, nameof(MeetingsNeeded), MeetingsNeeded,
            "at most the days of the event");
        Require(EscortHour is >= 6 and <= 24, nameof(EscortHour), EscortHour, "6 to 24");
        Require(Maps.All(map => ChristmasScript.Maps.Contains(map)), nameof(Maps), string.Join(',', Maps),
            "maps of " + string.Join(',', ChristmasScript.Maps));
    }

    private static void Require(bool valid, string name, object value, string expected)
    {
        if (!valid) throw new ArgumentOutOfRangeException(name, value, $"Ro3Emu:ChristmasLetters:{name} must be {expected}.");
    }
}

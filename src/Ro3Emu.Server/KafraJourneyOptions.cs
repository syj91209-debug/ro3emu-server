namespace Ro3Emu.Server;

/// <summary>
/// The website's looping top-up event 卡普拉环游之旅, the Kafra Journey (docs/systems/kafra-journey.md): a fork addition and
/// owner decision (2026-12-23), not original behavior. An account's base top-up crystals carry it along a journey of
/// stations, over and over; the player claims each station's goods in order, and a claim may win the Poring's blessing,
/// which adds draws from the pools of the stations after it. Needs Kafra Points on. Off by default.
/// </summary>
public sealed class KafraJourneyOptions
{
    internal const int MaxStations = 8, MaxGoods = 5, MaxPool = 20, MaxExtraDraws = 5;

    public bool Enabled { get; set; }

    /// <summary>The first game day (yyyy-MM-dd) stations are claimed; empty: as soon as it is enabled.</summary>
    public string From { get; set; } = "";

    /// <summary>The day number of <see cref="From"/>; 0 when it is empty.</summary>
    public long FromDay => KafraPointsOptions.DayNumber(From);

    /// <summary>The most trips an account can make; 0: no limit (owner decision 2026-12-23).</summary>
    public int MaxTrips { get; set; }

    /// <summary>The draws a blessed station adds, each from its own <see cref="KafraJourneyStation.Pool"/>.</summary>
    public int ExtraDraws { get; set; } = 2;

    /// <summary>After this many trips in a row without a blessing, won or used, the next trip's first station wins one for
    /// certain; 0: never.</summary>
    public int PityTrips { get; set; } = 3;

    /// <summary>The stations of one trip in order. Empty: <see cref="DefaultStations"/>. An account's place is a count of
    /// stations claimed, so changing how many there are moves every account's place.</summary>
    public List<KafraJourneyStation> Stations { get; set; } = [];

    /// <summary>The stations in force.</summary>
    public IReadOnlyList<KafraJourneyStation> Route => Stations.Count > 0 ? Stations : DefaultStations;

    // The ItemConfig rows of the owner's table.
    private const int DriedFish = 1250717, PetEgg = 1250709, Ether = 1250724, StarStone = 1250718, HeadwearMaterials = 1300068,
        HeadwearChest = 1300069, TotemSkillBook = 1300071, CardAlbum = 1300077, SacredTotem = 1300078, SurpriseChest = 1300079,
        PurpleCardPack = 1300059;

    /// <summary>
    /// The owner's table (2026-12-23): a trip of 5000 base crystals gives goods worth about 6000 crystals and 10 tickets, and
    /// the blessing about 1060 more on average. Each pool's weights add up to 1000, so they read as tenths of a percent.
    /// </summary>
    public static IReadOnlyList<KafraJourneyStation> DefaultStations { get; } =
    [
        new()
        {
            Crystals = 1500, BlessingPercent = 12, Goods = [new(DriedFish, 4), new(PetEgg, 10), new(Game.ItemId.Zeny, 10_000)],
            Pool = [new(DriedFish, 1, 220), new(PetEgg, 2, 220), new(SacredTotem, 2, 180), new(HeadwearMaterials, 5, 150),
                new(Ether, 30, 120), new(CardAlbum, 1, 80), new(DriedFish, 3, 30)],
        },
        new()
        {
            Crystals = 2700, BlessingPercent = 14, Goods = [new(DriedFish, 5), new(PetEgg, 10), new(Game.ItemId.Zeny, 20_000)],
            Pool = [new(DriedFish, 2, 220), new(PetEgg, 4, 220), new(HeadwearChest, 1, 160), new(SacredTotem, 4, 150),
                new(HeadwearMaterials, 10, 120), new(CardAlbum, 2, 90), new(DriedFish, 5, 40)],
        },
        new()
        {
            Crystals = 4000, BlessingPercent = 16, Goods = [new(DriedFish, 7), new(PetEgg, 12), new(Game.ItemId.Zeny, 30_000)],
            Pool = [new(DriedFish, 4, 250), new(PetEgg, 8, 250), new(CardAlbum, 2, 180), new(SurpriseChest, 1, 140),
                new(HeadwearChest, 2, 140), new(PurpleCardPack, 1, 40)],
        },
        new()
        {
            Crystals = 5000, BlessingPercent = 10, Tickets = 10, Goods = [new(DriedFish, 10), new(PetEgg, 16), new(Game.ItemId.Zeny, 40_000)],
            Pool = [new(DriedFish, 5, 300), new(PetEgg, 10, 300), new(HeadwearChest, 2, 260), new(PurpleCardPack, 1, 56),
                new(DriedFish, 12, 42), new(TotemSkillBook, 1, 28), new(StarStone, 1, 14)],
        },
    ];

    /// <summary>Refuses the start on a value outside its range or a station that could not be claimed as written.</summary>
    public void Validate()
    {
        if (From.Length != 0 && FromDay == 0)
            throw new ArgumentOutOfRangeException(nameof(From), From, "Ro3Emu:KafraJourney:From must be empty or yyyy-MM-dd.");
        if (MaxTrips is < 0 or > 1_000_000)
            throw new ArgumentOutOfRangeException(nameof(MaxTrips), MaxTrips, "Ro3Emu:KafraJourney:MaxTrips must be from 0 (no limit) to 1000000.");
        if (ExtraDraws is < 0 or > MaxExtraDraws)
            throw new ArgumentOutOfRangeException(nameof(ExtraDraws), ExtraDraws, "Ro3Emu:KafraJourney:ExtraDraws must be from 0 to 5.");
        if (PityTrips is < 0 or > 1000)
            throw new ArgumentOutOfRangeException(nameof(PityTrips), PityTrips, "Ro3Emu:KafraJourney:PityTrips must be from 0 (never) to 1000.");
        if (Stations.Count > MaxStations)
            throw new ArgumentOutOfRangeException(nameof(Stations), Stations.Count, "Ro3Emu:KafraJourney:Stations: at most 8 stations.");
        long before = 0;
        foreach (var station in Stations)
        {
            if (station.Problem(before) is { } problem)
                throw new ArgumentOutOfRangeException(nameof(Stations), station.Crystals, "Ro3Emu:KafraJourney:Stations: " + problem);
            before = station.Crystals;
        }
    }
}

/// <summary>One station of <see cref="KafraJourneyOptions.Stations"/>.</summary>
public sealed class KafraJourneyStation
{
    internal const long MaxCrystals = 100_000_000;

    /// <summary>The base crystals of the trip that reach it, counted from the trip's start; the last station's is the trip's
    /// length.</summary>
    public long Crystals { get; set; }

    /// <summary>What it always gives, mailed to the character the player picks.</summary>
    public List<KafraJourneyGood> Goods { get; set; } = [];

    /// <summary>The Kafra tickets it adds to the account's balance on the website.</summary>
    public int Tickets { get; set; }

    /// <summary>The chance in percent that claiming it wins the blessing.</summary>
    public int BlessingPercent { get; set; }

    /// <summary>What a blessed claim draws from, each with its weight's share of all weights.</summary>
    public List<KafraJourneyDraw> Pool { get; set; } = [];

    /// <summary>What keeps it from being claimed as written after a station at <paramref name="before"/>; null when nothing does.</summary>
    internal string? Problem(long before) =>
        Crystals <= before || Crystals > MaxCrystals ? "Crystals must rise from station to station, up to 100000000."
        : Goods.Count is 0 or > KafraJourneyOptions.MaxGoods || Goods.Any(g => g.Item < 1 || g.Count < 1)
            ? "1 to 5 Goods, each an Item id and a Count of 1 or more."
        : Tickets is < 0 or > 1_000_000 ? "Tickets must be from 0 to 1000000."
        : BlessingPercent is < 0 or > 100 ? "BlessingPercent must be from 0 to 100."
        : Pool.Count is 0 or > KafraJourneyOptions.MaxPool || Pool.Any(d => d.Item < 1 || d.Count < 1 || d.Weight is < 1 or > 1_000_000)
            ? "1 to 20 Pool rows, each an Item id, a Count of 1 or more and a Weight from 1 to 1000000."
        : null;
}

/// <summary><see cref="Count"/> of ItemConfig row <see cref="Item"/>.</summary>
public sealed class KafraJourneyGood
{
    public KafraJourneyGood() { }
    internal KafraJourneyGood(int item, int count) => (Item, Count) = (item, count);

    public int Item { get; set; }
    public int Count { get; set; }
}

/// <summary>One row of a station's pool: <see cref="Count"/> of ItemConfig row <see cref="Item"/>, drawn with
/// <see cref="Weight"/>.</summary>
public sealed class KafraJourneyDraw
{
    public KafraJourneyDraw() { }
    internal KafraJourneyDraw(int item, int count, int weight) => (Item, Count, Weight) = (item, count, weight);

    public int Item { get; set; }
    public int Count { get; set; }
    public int Weight { get; set; }
}

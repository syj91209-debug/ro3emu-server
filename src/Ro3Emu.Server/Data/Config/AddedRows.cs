using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ro3Emu.Server.Data.Config;

/// <summary>
/// The config rows this server adds to the client's tables. Fork addition, the owner's decision of 2026-12-22; the client
/// hook (Ro3Emu.ClientHooks.StarlightShop) adds the same rows to the client, so keep the two in step.
/// <list type="bullet">
/// <item>The Starlight Shop: the client ships the shop tab (ShopConfig 24: class 503, function 70511, currency 1250718
/// Starlight Stone) without a commodity. It sells the Phoenix suit piece by piece and two mounts.</item>
/// <item>The guild shop (ShopConfig 2701: class 2701, paid with the player's own Guild Contribution 102) sells the
/// vouchers of the Meow Go costume and the cat tail, each once per character for life.</item>
/// <item>The treasure draw's red group 202 also holds a Starlight Stone, as likely as all its red scrolls together (28).
/// It has no other source.</item>
/// <item>The Limited-Time Pool (PetIncubationSlotConfig 10008, draw 109) names pet 33401 as its boosted pet but the
/// client's draw groups do not hold it. It is 30% of the pool's gold pets (<see cref="LimitedPoolWeights"/>); the client
/// hook for it is Ro3Emu.ClientHooks.LimitedPetPool.</item>
/// <item>The title ranks (TitleConfig 1-21) carry HP, ATK and MATK (<see cref="TitleAttributes"/>): the client's own _kAttr
/// names the three with 0 in every row, as the system never opened. The client hook is
/// Ro3Emu.ClientHooks.TitleAttributes.</item>
/// </list>
/// Changed in a complete client export only: a synthetic data set keeps exactly its own rows. An added id the client's
/// table already uses keeps the client's row.
/// </summary>
internal static class AddedRows
{
    /// <summary>ShopConfig 24 _iClassID. Its rows sell one look each, never the suit's other pieces.</summary>
    internal const long StarlightClass = 503;

    private const int StarlightStone = 1250718, Contribution = 102, GuildShopClass = 2701;

    /// <summary>PetIncubationSlotConfig 10008 _iUpPetID, and the DrawPoolConfig row that puts it into the pool.</summary>
    internal const int LimitedPet = 33401, LimitedPetRow = 1718;

    /// <summary>
    /// The weights of the client's gold rows in draw 109 (groups 25 and 26, 1500 of 100000 together), lowered by 30% to
    /// make room for the boosted pet's 450: a hatch is as likely to be gold as before.
    /// </summary>
    private static readonly (string Row, int Weight)[] LimitedPoolWeights = [("1701", 105), ("1705", 52), ("1709", 893)];

    /// <summary>The number of title ranks that carry attributes, all of the client's table.</summary>
    internal const int TitleRanks = 21;

    // AttributeId.MaxHp, Atk and Matk; the data layer does not reference the game's constants (CodeShapeTests).
    private const int MaxHp = 101, Atk = 103, Matk = 104;

    /// <summary>
    /// TitleConfig._kAttr of a rank, its whole bonus (the previous rank's is replaced): 8 ATK and MATK and 200 HP per rank
    /// from the second on, and a token 2 and 50 for the first, which asks for nothing.
    /// </summary>
    internal static (int Id, int Value)[] TitleAttributes(int rank)
    {
        int attack = rank == 1 ? 2 : 8 * (rank - 1);
        return [(MaxHp, 25 * attack), (Atk, attack), (Matk, attack)];
    }

    internal static void AddTo(string table, Dictionary<string, JsonElement> rows)
    {
        if (table == "TitleConfig") SetTitleAttributes(rows);
        string? added = table switch
        {
            "ShopCommodityConfig" => $"[{string.Join(',', Commodities())}]",
            "DrawPoolConfig" => $"[{PoolRow(20308, 202, 28, 2, StarlightStone)},{PoolRow(LimitedPetRow, 25, 450, 1, LimitedPet)}]",
            _ => null,
        };
        if (added == null) return;
        var doc = JsonDocument.Parse(added); // lives as long as the table, like the table's own document
        JsonFields.Register(doc);
        foreach (var row in doc.RootElement.EnumerateArray()) rows.TryAdd(row.GetProperty("_iID").ToString(), row);
        if (table == "DrawPoolConfig") foreach (var (row, weight) in LimitedPoolWeights) Change(rows, row, "_iWeight", weight);
    }

    private static void SetTitleAttributes(Dictionary<string, JsonElement> rows)
    {
        for (int rank = 1; rank <= TitleRanks; rank++)
            Change(rows, rank.ToString(CultureInfo.InvariantCulture), "_kAttr",
                new JsonArray([.. TitleAttributes(rank).Select(a => new JsonArray(a.Id, a.Value))]));
    }

    private static string PoolRow(int id, int group, int weight, int type, int item) =>
        $$"""{"_iID":{{id}},"_iGroupID":{{group}},"_iWeight":{{weight}},"_kItem":[[{{type}},{{item}},1]]}""";

    /// <summary>One field of a client row; a row the table lacks is not made.</summary>
    private static void Change(Dictionary<string, JsonElement> rows, string id, string field, JsonNode value)
    {
        if (!rows.TryGetValue(id, out var row) || JsonObject.Create(row) is not { } changed) return;
        changed[field] = value;
        var doc = JsonDocument.Parse(changed.ToJsonString());
        JsonFields.Register(doc);
        rows[id] = doc.RootElement;
    }

    private static IEnumerable<string> Commodities() =>
    [
        Look(1, 40060010, 8), // Worldscorch Feather costume
        Look(2, 70060010, 6), // its hair
        Look(3, 50060010, 7), // its wings
        Look(4, 10060010, 5), // its headwear
        Look(5, 90040001, 3), // its footprints
        Look(6, 20060010, 3), // its face paint
        Look(7, 60040031, 1), // crab mount
        Look(8, 60050010, 5), // Sun Chariot mount
        // First sold in the monster hunt shop (class 260), whose ids these are: a role's purchase count is kept by id.
        Commodity(26121, GuildShopClass, 21, look: 0, item: 3993403, limit: 1, Contribution, 50000), // Meow Go costume
        Commodity(26122, GuildShopClass, 22, look: 0, item: 3025503, limit: 1, Contribution, 30000), // cat tail
    ];

    private static string Look(int sort, int look, int price) =>
        Commodity(5030000 + sort, StarlightClass, sort, look, item: 0, limit: 0, StarlightStone, price);

    private static string Commodity(int id, long shopClass, int sort, int look, int item, int limit, int currency, int price) => $$"""
        {"_iID":{{id}},"_iClassID":{{shopClass}},"_iSortId":{{sort}},"_iAppearanceId":{{look}},"_iAppranceId":{{look}},
        "_iItemId":{{item}},"_iPurchaseNum":{{limit}},"_iPurchaseTimesLimit":4,"_kItemPerPrice":[{{currency}},{{price}}],
        "_iAppearanceAwardId":0,"_iAppranceAwardId":0,"_iDiscount":0,"_iMerchantDiscount":0,"_iGlobalPurchase":0,
        "_iGroup":0,"_iWeight":0,"_iIsBuy":0,"_iIsLock":0,"_iIsShowCount":1,
        "_kAppearanceParts":{},"_kMultiverseArray":[0],"_kStartTime":{},"_kEndTime":{},"_kTimeLimit":{},"_iItemPerMount":1}
        """;
}

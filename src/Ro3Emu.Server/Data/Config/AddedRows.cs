using System.Text.Json;

namespace Ro3Emu.Server.Data.Config;

/// <summary>
/// The config rows this server adds to the client's tables. Fork addition, the owner's decision of 2026-12-22; the client
/// hook (Ro3Emu.ClientHooks.StarlightShop) adds the same rows to the client, so keep the two in step.
/// <list type="bullet">
/// <item>The Starlight Shop: the client ships the shop tab (ShopConfig 24: class 503, function 70511, currency 1250718
/// Starlight Stone) without a commodity. It sells the Phoenix suit piece by piece and two mounts.</item>
/// <item>The guild shop (class 260, paid with contribution 500) sells the vouchers of the Meow Go costume and the cat
/// tail, once per character like its other rows.</item>
/// <item>The treasure draw's red group 202 also holds a Starlight Stone, as likely as all its red scrolls together (28).
/// It has no other source.</item>
/// </list>
/// Added to a complete client export only: a synthetic data set keeps exactly its own rows. An id the client's table
/// already uses keeps the client's row.
/// </summary>
internal static class AddedRows
{
    /// <summary>ShopConfig 24 _iClassID. Its rows sell one look each, never the suit's other pieces.</summary>
    internal const long StarlightClass = 503;

    private const int StarlightStone = 1250718, Contribution = 500, GuildShopClass = 260;

    internal static void AddTo(string table, Dictionary<string, JsonElement> rows)
    {
        string? added = table switch
        {
            "ShopCommodityConfig" => $"[{string.Join(',', Commodities())}]",
            "DrawPoolConfig" => $$"""[{"_iID":20308,"_iGroupID":202,"_iWeight":28,"_kItem":[[2,{{StarlightStone}},1]]}]""",
            _ => null,
        };
        if (added == null) return;
        var doc = JsonDocument.Parse(added); // lives as long as the table, like the table's own document
        JsonFields.Register(doc);
        foreach (var row in doc.RootElement.EnumerateArray()) rows.TryAdd(row.GetProperty("_iID").ToString(), row);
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

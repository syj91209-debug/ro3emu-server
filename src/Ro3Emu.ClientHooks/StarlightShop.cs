using UnityEngine;

namespace Ro3Emu.ClientHooks
{
    /// <summary>
    /// The rows the server adds to the client's tables. Fork addition, the owner's decision of 2026-12-22; the server
    /// holds the same rows (Ro3Emu.Server.Data.Config.AddedRows), so keep the two in step.
    /// The client ships the Starlight Shop tab (ShopConfig 24, class 503) without a commodity, and a shop tab without
    /// one is not shown. It gets the Phoenix suit piece by piece and two mounts; the guild shop (class 2701) gets the
    /// vouchers of the Meow Go costume and the cat tail; the treasure draw's red group 202 gets the Starlight Stone.
    /// Lua_CFG_ShopCommodityConfig and Lua_CFG_DrawPoolConfig build their lists from the rows in ctor, starting from
    /// empty ones, so ctor runs once more after the rows are in (as in ReopenedLooks).
    /// </summary>
    internal static class StarlightShop
    {
        private const long StarlightStone = 1250718, Contribution = 102, StarlightClass = 503, GuildShopClass = 2701;

        // The Phoenix hair's own icon is a placeholder; these are sprites no config row names (TextureSwap).
        private const string HairMale = "item_1011215.png", HairFemale = "item_1011216.png";

        /// <summary>
        /// LanguageKV: "Draw ${1} more times to guarantee a Starlight Stone", under the treasure draw and its results
        /// (m_kTTXT_Extraction of UI_Sys_LotteryWidgetCtrl and UI_Sys_LotteryGetWidgetCtrl).
        /// </summary>
        private const long GuaranteeText = 40996;

        internal static void Inject(Obf_R.Obf_ff dbm, Obf_R.Obf_ff texts)
        {
            Relabel(texts);
            var shop = dbm.Obf_RuA<Obf_R.Obf_ff>("m_kCFG_ShopCommodityConfig");
            var rows = PassChallenges.Values(dbm, "m_kCFG_ShopCommodityConfig");
            var build = shop?.Obf_RuA<Obf_R.Obf_Ef>("ctor");
            if (rows == null || build == null)
            {
                Debug.LogWarning("[Ro3Emu.Starlight] ShopCommodityConfig missing; the Starlight Shop stays empty");
                return;
            }
            Look(rows, 1, 40060010, 8, "wardrobe_icon_fashion_phoenix_boy.png", "wardrobe_icon_fashion_phoenix_girl.png");
            Look(rows, 2, 70060010, 6, HairMale, HairFemale);
            Look(rows, 3, 50060010, 7, "wardrobe_icon_backaccs_phoenix.png", "wardrobe_icon_backaccs_phoenix.png");
            Look(rows, 4, 10060010, 5, "wardrobe_icon_headaccs_phoenix_boy.png", "wardrobe_icon_headaccs_phoenix_girl.png");
            Look(rows, 5, 90040001, 3, "item_1011214.png", "item_1011214.png");
            Look(rows, 6, 20060010, 3, "item_1011212.png", "item_1011213.png");
            Look(rows, 7, 60040031, 1, "wardrobe_icon_mount_crab.png", "wardrobe_icon_mount_crab.png");
            Look(rows, 8, 60050010, 5, "wardrobe_icon_mount_chariot.png", "wardrobe_icon_mount_chariot.png");
            Voucher(rows, 26121, 21, 3993403, 50000); // Meow Go costume
            Voucher(rows, 26122, 22, 3025503, 30000); // cat tail
            build.Obf_HuA(shop, "shopcommodityconfig");
            HairIcon(dbm);
            bool pool = Pool(dbm);
            Debug.Log("[Ro3Emu.Starlight] shop rows added; Starlight Stone " + (pool ? "listed" : "NOT listed") + " in the draw");
        }

        /// <summary>
        /// The guaranteed draw is any row of group 202, a Starlight Stone or a red enchant scroll at even odds, so the text
        /// names both (owner's decision, 2026-12-23). Chinese and English only; another language keeps the client's text.
        /// AfkExpLabels calls it again after a language change.
        /// </summary>
        internal static void Relabel(Obf_R.Obf_ff texts)
        {
            string text = texts?.Obf_ruA<long, Obf_R.Obf_ff>(GuaranteeText)?.Obf_RuA<string>("_kDes");
            if (text == null) return;
            // Only as the text's end, so a text already changed stays as it is.
            if (text.EndsWith("必出星芒石", System.StringComparison.Ordinal)) text += "或红色附魔卷轴";
            else if (text.EndsWith("guarantee a Starlight Stone", System.StringComparison.Ordinal)) text += " or a red enchant scroll";
            else return;
            PassChallenges.Text(texts, GuaranteeText, text);
        }

        private static void Look(Obf_R.Obf_ff rows, long sort, long look, long price, string male, string female) =>
            Commodity(rows, 5030000L + sort, StarlightClass, sort, look, 0L, 0L, PassChallenges.List(StarlightStone, price), male, female);

        private static void Voucher(Obf_R.Obf_ff rows, long id, long sort, long item, long price) =>
            Commodity(rows, id, GuildShopClass, sort, 0L, item, 1L, PassChallenges.List(Contribution, price), "", "");

        /// <summary>A row with every field of the client's table, as its own rows have them.</summary>
        private static void Commodity(Obf_R.Obf_ff rows, long id, long shopClass, long sort, long look, long item, long limit,
            Obf_R.Obf_ff price, string male, string female)
        {
            if (rows.Obf_ruA<long, Obf_R.Obf_ff>(id) != null) return;
            bool isLook = look != 0;
            PassChallenges.RawSet(rows, id, PassChallenges.Row(
                "_iID", id, "_iClassID", shopClass, "_iSortId", sort, "_iAppearanceId", look, "_iAppranceId", look,
                "_iItemId", item, "_iPurchaseNum", limit, "_iPurchaseTimesLimit", 4L, "_kItemPerPrice", price,
                "_kItemPic", male, "_kItemPicFemale", female, "_kBackground", isLook ? "shop_bg_full_7.png" : "",
                "_kIsBindGive", PassChallenges.List(isLook ? 1L : 0L),
                "_iAppearanceAwardId", 0L, "_iAppranceAwardId", 0L, "_iDiscount", 0L, "_iMerchantDiscount", 0L,
                "_iGlobalPurchase", 0L, "_iGroup", 0L, "_iWeight", 0L, "_iIsBuy", 0L, "_iIsLock", 0L, "_iIsShowCount", 1L,
                "_iItemPerMount", 1L, "_iRecommendID", 0L, "_iSiegeSettlementLabel", 0L,
                "_iDescribe", PassChallenges.List(0L), "_iTrack", PassChallenges.List(PassChallenges.List("")),
                "_kAnimation", "", "_kReBanner", "", "_kRecommended", "", "_kRecommendedText", PassChallenges.List(0L),
                "_kAppearanceParts", PassChallenges.List(), "_kBooth", PassChallenges.List(),
                "_kMultiverseArray", PassChallenges.List(0L), "_kStartTime", PassChallenges.List(),
                "_kEndTime", PassChallenges.List(), "_kTimeLimit", PassChallenges.List()));
        }

        private static void HairIcon(Obf_R.Obf_ff dbm)
        {
            var hair = PassChallenges.Values(dbm, "m_kCFG_WardRobeConfig")?.Obf_ruA<long, Obf_R.Obf_ff>(70060010);
            if (hair == null) return;
            PassChallenges.RawSet(hair, "_kIcon", HairMale);
            PassChallenges.RawSet(hair, "_kIconB", HairMale);
            PassChallenges.RawSet(hair, "_kIconG", HairFemale);
        }

        /// <summary>The draw's odds page and prize list read the pool's rows.</summary>
        private static bool Pool(Obf_R.Obf_ff dbm)
        {
            var pool = dbm.Obf_RuA<Obf_R.Obf_ff>("m_kCFG_DrawPoolConfig");
            var rows = PassChallenges.Values(dbm, "m_kCFG_DrawPoolConfig");
            var build = pool?.Obf_RuA<Obf_R.Obf_Ef>("ctor");
            if (rows == null || build == null) return false;
            if (rows.Obf_ruA<long, Obf_R.Obf_ff>(20308) != null) return true;
            PassChallenges.RawSet(rows, 20308L, PassChallenges.Row("_iID", 20308L, "_iGroupID", 202L, "_iWeight", 28L,
                "_kItem", PassChallenges.List(PassChallenges.List(2L, StarlightStone, 1L))));
            build.Obf_HuA(pool, "drawpoolconfig");
            return true;
        }
    }
}

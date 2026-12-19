using System;
using System.Globalization;
using UnityEngine;

namespace Ro3Emu.ClientHooks
{
    /// <summary>
    /// Cash-shop prices shown in Kafra Points, the currency the server charges them in (docs/systems/kafra-points.md,
    /// owner decision 2026-12-19, inferred: the client only knows US dollars). A price of 9.8 reads 980, the row's
    /// _iPrice times <see cref="PointsPerDollar"/> rounded up, as KafraPointsService charges it. Only what is drawn
    /// changes; the order still sends the row (Lua_SDK_PayMgr reads _iPrice itself, not through GetProductPrice).
    /// <list type="bullet">
    /// <item>Lua_CFG_ProductConfig.GetProductPrice(id), which only the price labels call (the pass buy panel's _refreshUI,
    /// the month card panel's _refreshView and the month card item's styles), returns points. The month card panel
    /// draws a whole price with GetNumberSpriteByNumber, so the points use its digit sprites.</item>
    /// <item>LanguageKV 1111219 (UIWords BattlePass_PriceFormat, "¥${1}") becomes "${1}点", and 1111006
    /// (MonthCard_PriceYuan, "¥", the month cards' m_kTTXT_Symbol and Txt_Price labels) a space: Language.Trans
    /// treats an empty text as missing.</item>
    /// <item>The top-up list (UI_Sys_TopUpListWidgetCtrl._refreshView) writes "USD 0.99" from its RechargeConfig row
    /// (table.concat{_iCurrency, " ", _iPrice}) into m_kTTXT_Money; it becomes "99点".</item>
    /// </list>
    /// The methods are replaced through the class tables (BaseClass's __newindex writes the shared vtbl), as in
    /// LuaPatches.PatchCountdowns; LuaPatches.Tick installs this once per LuaEnv, after PassChallenges (whose rawset
    /// writes the texts). AfkExpLabels calls <see cref="Relabel"/> again after a language change replaces LanguageKV.
    /// </summary>
    internal static class PointPrices
    {
        /// <summary>Must equal the server's default Ro3Emu:KafraPoints:PointsPerDollar.</summary>
        internal const int PointsPerDollar = 100;

        /// <summary>LanguageKV ids (UIWords _izh_CN) of BattlePass_PriceFormat and MonthCard_PriceYuan.</summary>
        private const long PassPriceFormat = 1111219, MonthCardSymbol = 1111006;

        /// <summary>A price in points as the labels print it.</summary>
        private const string Unit = "点";

        /// <summary>A Lua method called as self:Method(productId) that returns a number.</summary>
        internal delegate long PriceMethod(Obf_R.Obf_ff self, object productId);

        private static Obf_R.Obf_ff _global;
        private static Obf_R.Obf_Ef _price, _topUpView;
        // Kept alive here: Lua holds the pushed delegates only weakly through xLua's object pool.
        private static readonly PriceMethod PriceWrapper = Price;
        private static readonly LuaPatches.SelfMethod TopUpViewWrapper = TopUpView;

        /// <summary>From LuaPatches.Tick, once per LuaEnv.</summary>
        internal static void Install(Obf_R.Obf_ff global, Obf_R.Obf_ff productConfig, Obf_R.Obf_ff topUpItem)
        {
            _global = global;
            _price = productConfig?.Obf_RuA<Obf_R.Obf_Ef>("GetProductPrice");
            _topUpView = topUpItem?.Obf_RuA<Obf_R.Obf_Ef>("_refreshView");
            if (_price != null) productConfig.Obf_luA<string, PriceMethod>("GetProductPrice", PriceWrapper);
            if (_topUpView != null) topUpItem.Obf_luA<string, LuaPatches.SelfMethod>("_refreshView", TopUpViewWrapper);
            Relabel();
            Debug.Log("[Ro3Emu.PointPrices] prices in points (GetProductPrice " + (_price != null) + ", top-up list " + (_topUpView != null) + ")");
        }

        /// <summary>The price texts in the current LanguageKV.</summary>
        internal static void Relabel()
        {
            try
            {
                var texts = _global?.Obf_RuA<Obf_R.Obf_ff>("LanguageKV");
                if (texts == null) { Debug.LogWarning("[Ro3Emu.PointPrices] LanguageKV not found: the prices keep their ¥ sign"); return; }
                PassChallenges.Text(texts, PassPriceFormat, "${1}" + Unit);
                PassChallenges.Text(texts, MonthCardSymbol, " ");
            }
            catch (Exception e) { Debug.LogWarning("[Ro3Emu.PointPrices] " + e.GetType().Name + ": " + e.Message); }
        }

        /// <summary>A price in US dollars (a Lua integer or float) in points, rounded up; 0 for none.</summary>
        internal static long Points(object dollars)
        {
            if (dollars == null) return 0;
            try { return (long)Math.Ceiling(Convert.ToDecimal(dollars, CultureInfo.InvariantCulture) * PointsPerDollar); }
            catch (Exception e) when (e is FormatException || e is InvalidCastException || e is OverflowException) { return 0; }
        }

        private static long Price(Obf_R.Obf_ff config, object productId)
        {
            try
            {
                var result = _price?.Obf_HuA(config, productId);
                return Points(result != null && result.Length > 0 ? result[0] : null);
            }
            catch (Exception e)
            {
                Debug.LogError("[Ro3Emu.PointPrices] GetProductPrice(" + productId + ") failed: " + e);
                return 0;
            }
        }

        private static void TopUpView(Obf_R.Obf_ff item)
        {
            _topUpView?.Obf_HuA(item);
            try
            {
                var row = item.Obf_RuA<Obf_R.Obf_ff>("m_kData")?.Obf_ruA<long, Obf_R.Obf_ff>(1);
                object price = row?.Obf_RuA<object>("_iPrice");
                if (price != null) NovicePassPurchase.SetText(item.Obf_RuA<Obf_R.Obf_ff>("View"), "m_kTTXT_Money", Points(price) + Unit);
            }
            catch (Exception e) { Debug.LogError("[Ro3Emu.PointPrices] top-up price failed: " + e); }
        }
    }
}

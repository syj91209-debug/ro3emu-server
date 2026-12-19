using System;
using UnityEngine;

namespace Ro3Emu.ClientHooks
{
    /// <summary>
    /// A way to buy the novice pass premium (BattlePassConfig 9201 _iPremiumItemId), which the client cannot sell: its
    /// unlock button returns for 9201 (UI_Sys_Season_PassWidgetCtrl._onClickUnlock) and no ProductConfig row grants the
    /// item. The server sells it under <see cref="Product"/> (ActivityPassService.NovicePassProduct, owner decision
    /// 2026-12-19, inferred). Through the class tables, as MonthCardPurchase:
    /// <list type="bullet">
    /// <item>the widget's _refreshStatus hides m_kRTRANSFORM_Unlock for 9201 and shows it for the other passes while
    /// m_bHasAdvanced is false; for 9201 it is shown by that same rule;</item>
    /// <item>the unlock button opens the pass buy panel for 9201 as it does for the other passes
    /// (OpenPanel(UILayers.TOPBAR, UINames.UI_Sys_Season_PassBuyPanel, nil, nil, nil, {battlePassId = id}));</item>
    /// <item>the panel's _refreshUI sets m_iProductId to enum_ProductId.BattlePass and prints that row's price whatever
    /// the pass; for 9201 they become <see cref="Product"/> and its price, and the Lv. 45 wardrobe lines, copied from
    /// Pass I, are emptied (the novice pass ends at level 30);</item>
    /// <item>_refreshBuyButton and _onClickBuy ask LC_BattlePassHelper.HasAdvancedPass() with no id, which is the
    /// season pass; for 9201 the helper answers for 9201 while they run. _onClickBuy then sends 2001 through
    /// RequestBuyBattlePass(m_iProductId), which reads the ProductConfig row injected here (<see cref="Inject"/>).</item>
    /// </list>
    /// The buttons bind their handlers when the panel opens, so LuaPatches.Tick installs this before it first opens.
    /// </summary>
    internal static class NovicePassPurchase
    {
        /// <summary>Must equal the server's ActivityPassService.NovicePassProduct.</summary>
        internal const long Product = 99_201;

        /// <summary>Must equal the server's ActivityPassService.NovicePassPrice (US dollars, shown in points: PointPrices).</summary>
        private const double Price = 9.8;

        private const long Pass = 9201;

        /// <summary>LC_BattlePassHelper.HasAdvancedPass() as the buy panel calls it, without an id.</summary>
        internal delegate bool HasPass();

        private static Obf_R.Obf_ff _global, _helper;
        private static Obf_R.Obf_Ef _status, _unlock, _refreshUi, _refreshButton, _buy, _hasAdvancedPass;
        // Kept alive here: Lua holds the pushed delegates only weakly through xLua's object pool.
        private static readonly LuaPatches.SelfMethod StatusWrapper = Status, UnlockWrapper = Unlock, RefreshUiWrapper = RefreshUi,
            RefreshButtonWrapper = RefreshButton, BuyWrapper = Buy;
        private static readonly HasPass NoviceHasPass = NovicePremium;

        /// <summary>From LuaPatches.Tick, once per LuaEnv.</summary>
        internal static void Install(Obf_R.Obf_ff global, Obf_R.Obf_ff widget, Obf_R.Obf_ff panel, Obf_R.Obf_ff helper)
        {
            _global = global;
            _helper = helper;
            _status = widget?.Obf_RuA<Obf_R.Obf_Ef>("_refreshStatus");
            _unlock = widget?.Obf_RuA<Obf_R.Obf_Ef>("_onClickUnlock");
            _refreshUi = panel?.Obf_RuA<Obf_R.Obf_Ef>("_refreshUI");
            _refreshButton = panel?.Obf_RuA<Obf_R.Obf_Ef>("_refreshBuyButton");
            _buy = panel?.Obf_RuA<Obf_R.Obf_Ef>("_onClickBuy");
            _hasAdvancedPass = helper?.Obf_RuA<Obf_R.Obf_Ef>("HasAdvancedPass");
            if (_status == null || _unlock == null || _refreshUi == null || _refreshButton == null || _buy == null || _hasAdvancedPass == null)
            {
                Debug.LogWarning("[Ro3Emu.NovicePass] purchase not installed (widget " + (_status != null) + "/" + (_unlock != null) + ", panel " + (_refreshUi != null)
                    + "/" + (_refreshButton != null) + "/" + (_buy != null) + ", HasAdvancedPass " + (_hasAdvancedPass != null) + ")");
                return;
            }
            widget.Obf_luA<string, LuaPatches.SelfMethod>("_refreshStatus", StatusWrapper);
            widget.Obf_luA<string, LuaPatches.SelfMethod>("_onClickUnlock", UnlockWrapper);
            panel.Obf_luA<string, LuaPatches.SelfMethod>("_refreshUI", RefreshUiWrapper);
            panel.Obf_luA<string, LuaPatches.SelfMethod>("_refreshBuyButton", RefreshButtonWrapper);
            panel.Obf_luA<string, LuaPatches.SelfMethod>("_onClickBuy", BuyWrapper);
            Debug.Log("[Ro3Emu.NovicePass] premium on sale as product " + Product);
        }

        /// <summary>The ProductConfig row RequestBuyBattlePass and Lua_SDK_PayMgr.ReqPurchaseRequest read (_iID, _iPrice, _kProductName).</summary>
        internal static void Inject(Obf_R.Obf_ff dbm, string name)
        {
            var products = PassChallenges.Values(dbm, "m_kCFG_ProductConfig");
            if (products == null)
            {
                Debug.LogWarning("[Ro3Emu.NovicePass] ProductConfig missing: the premium cannot be bought");
                return;
            }
            // The pass product's own shape (ProductConfig 7): PC platform 3, type 3 (EProductType pass), US dollars.
            PassChallenges.RawSet(products, Product, PassChallenges.Row("_iID", Product, "_iAward", 0L, "_iCurrency", "USD",
                "_iPlatform", 3L, "_iPrice", Price, "_iType", 3L, "_kProductName", name));
        }

        private static bool Novice(Obf_R.Obf_ff self) => LuaPatches.ToLong(self?.Obf_RuA<object>("m_iBattlePassId")) == Pass;

        private static void Status(Obf_R.Obf_ff widget)
        {
            _status?.Obf_HuA(widget);
            if (!Novice(widget) || widget.Obf_RuA<object>("m_bHasAdvanced") is true) return;
            try
            {
                object unlock = widget.Obf_LuA<object>("View.m_kRTRANSFORM_Unlock");
                if (unlock is Obf_R.Obf_ff table) table.Obf_RuA<Obf_R.Obf_Ef>("SetActive")?.Obf_HuA(table, true);
                else if (unlock is Component component && !component.gameObject.activeSelf) component.gameObject.SetActive(true);
            }
            catch (Exception e) { Debug.LogError("[Ro3Emu.NovicePass] unlock button failed: " + e); }
        }

        private static void Unlock(Obf_R.Obf_ff widget)
        {
            try
            {
                if (!Novice(widget)) { _unlock?.Obf_HuA(widget); return; }
                var data = PassChallenges.Row("battlePassId", Pass);
                var ui = _global.Obf_RuA<Obf_R.Obf_ff>("Lua_UIManagerNewIns");
                var open = ui?.Obf_RuA<Obf_R.Obf_Ef>("OpenPanel");
                object layer = _global.Obf_LuA<object>("UILayers.TOPBAR"), name = _global.Obf_LuA<object>("UINames.UI_Sys_Season_PassBuyPanel");
                if (open == null || layer == null || name == null)
                {
                    Debug.LogWarning("[Ro3Emu.NovicePass] UI manager or buy panel not found");
                    return;
                }
                open.Obf_HuA(ui, layer, name, null, null, null, data);
            }
            catch (Exception e) { Debug.LogError("[Ro3Emu.NovicePass] unlock failed: " + e); }
        }

        private static void RefreshUi(Obf_R.Obf_ff panel)
        {
            _refreshUi?.Obf_HuA(panel);
            if (!Novice(panel)) return;
            try
            {
                panel.Obf_luA<string, object>("m_iProductId", Product);
                var view = panel.Obf_RuA<Obf_R.Obf_ff>("View");
                var word = _global.Obf_RuA<Obf_R.Obf_Ef>("GetWord")?.Obf_HuA(_global.Obf_LuA<object>("UIWordsDefine.BattlePass_PriceFormat"),
                    PointPrices.Points(Price));
                if (word != null && word.Length > 0 && word[0] is string price) SetText(view, "m_kTTXT_Price", price);
                SetText(view, "m_kTTXT_RwardDesc", "");
                SetText(view, "m_kTTXT_WardrobeName", "");
            }
            catch (Exception e) { Debug.LogError("[Ro3Emu.NovicePass] buy panel refresh failed: " + e); }
        }

        private static void RefreshButton(Obf_R.Obf_ff panel) => AsNovice(panel, _refreshButton);

        private static void Buy(Obf_R.Obf_ff panel) => AsNovice(panel, _buy);

        /// <summary>The panel's own method; for 9201 with HasAdvancedPass() answering for 9201 while it runs.</summary>
        private static void AsNovice(Obf_R.Obf_ff panel, Obf_R.Obf_Ef method)
        {
            if (!Novice(panel)) { method?.Obf_HuA(panel); return; }
            _helper.Obf_luA<string, HasPass>("HasAdvancedPass", NoviceHasPass);
            try { method?.Obf_HuA(panel); }
            finally { _helper.Obf_luA<string, Obf_R.Obf_Ef>("HasAdvancedPass", _hasAdvancedPass); }
        }

        private static bool NovicePremium()
        {
            var result = _hasAdvancedPass?.Obf_HuA(Pass);
            return result != null && result.Length > 0 && result[0] is bool premium && premium;
        }

        /// <summary>view.field:SetText(text) on a Lua view wrapper or a C# text component.</summary>
        internal static void SetText(Obf_R.Obf_ff view, string field, string text)
        {
            object target = view?.Obf_RuA<object>(field);
            if (target is Obf_R.Obf_ff table) table.Obf_RuA<Obf_R.Obf_Ef>("SetText")?.Obf_HuA(table, text);
            else target?.GetType().GetMethod("SetText", new[] { typeof(string) })?.Invoke(target, new object[] { text });
        }
    }
}

using System;
using UnityEngine;

namespace Ro3Emu.ClientHooks
{
    /// <summary>
    /// The month card buttons send no order in the current client: the item's buy button
    /// (UI_Sys_ThreeDays_MonthCardItemWidgetCtrl._onClickBuy), the panel's Buy All (UI_Sys_ThreeDays_MonthCardWidgetCtrl
    /// ._onClickBuyAll) and the item callback the panel hands to its items (_onItemClickBuy(self, productId)) all call
    /// require("lc_clientlinks").OpenRecharge(), which opens the publisher's web console (LC_ClientLinks' default
    /// https://console.playgns.is/, or a link from the GMT /client/config that LC_ClientLinkPolicy only accepts on the
    /// playgns.is / playgns3.is hosts). The client still has the in-game purchase: LC_MonthCardHelper.Purchase(productId)
    /// sends 2001 through Lua_SDK_PayMgr.ReqPurchaseRequest(EPayChargeType.Product, ProductConfig row), which the server
    /// answers and pays in Kafra Points. Nothing calls it any more, and nothing calls the item's own confirmation,
    /// _showBuyConfirmTipPanel (UI_Com_PopTipPanel, UIWords MonthCard_ConfirmBuy, its right button MonthCard_Renewal calls
    /// self.m_kOnBuyClickCallback(self.m_iProductId)).
    /// The three methods are replaced through the class tables, as in LuaPatches.PatchCountdowns (inferred: the buttons
    /// went through that confirmation before the publisher console replaced them):
    /// <list type="bullet">
    /// <item>the item's buy button opens the item's confirmation;</item>
    /// <item>the panel's item callback buys the product it is given (LC_MonthCardHelper.Purchase);</item>
    /// <item>Buy All opens the same confirmation for PublicParamConfig.MonthCardAllBuyProductConfigID, the product whose
    /// price the panel's _refreshView shows on that button. _showBuyConfirmTipPanel reads only m_iProductId and
    /// m_kOnBuyClickCallback from self, so it gets a table with just those two.</item>
    /// </list>
    /// The buttons bind their handlers when a widget opens (SetOnClick(Bind(self, self._onClickBuy))), so this must run
    /// before the panel is first opened; LuaPatches.Tick installs it once per LuaEnv.
    /// </summary>
    internal static class MonthCardPurchase
    {
        /// <summary>A Lua method called as self:Method(productId).</summary>
        internal delegate void ProductMethod(Obf_R.Obf_ff self, object productId);

        /// <summary>A Lua callback called as callback(productId).</summary>
        internal delegate void ProductCallback(object productId);

        private static Obf_R.Obf_ff _global, _helper, _param;
        private static Obf_R.Obf_Ef _confirm;
        // Kept alive here: Lua holds the pushed delegates only weakly through xLua's object pool.
        private static readonly LuaPatches.SelfMethod ItemBuyWrapper = ConfirmItem, BuyAllWrapper = ConfirmBuyAll;
        private static readonly ProductMethod ItemCallbackWrapper = (self, productId) => Purchase(productId);
        private static readonly ProductCallback PurchaseWrapper = Purchase;

        /// <summary>From LuaPatches.Tick, once per LuaEnv.</summary>
        internal static void Install(Obf_R.Obf_ff global, Obf_R.Obf_ff item, Obf_R.Obf_ff panel, Obf_R.Obf_ff helper,
            Obf_R.Obf_ff param)
        {
            _global = global;
            _helper = helper;
            _param = param;
            _confirm = item?.Obf_RuA<Obf_R.Obf_Ef>("_showBuyConfirmTipPanel");
            bool purchase = helper?.Obf_RuA<Obf_R.Obf_Ef>("Purchase") != null;
            if (_confirm == null || !purchase || panel == null)
            {
                Debug.LogWarning("[Ro3Emu.MonthCard] not installed (confirmation " + (_confirm != null) + ", Purchase " + purchase
                    + ", panel " + (panel != null) + "); the month card buttons open the publisher's console link");
                return;
            }
            item.Obf_luA<string, LuaPatches.SelfMethod>("_onClickBuy", ItemBuyWrapper);
            panel.Obf_luA<string, ProductMethod>("_onItemClickBuy", ItemCallbackWrapper);
            panel.Obf_luA<string, LuaPatches.SelfMethod>("_onClickBuyAll", BuyAllWrapper);
            Debug.Log("[Ro3Emu.MonthCard] buy buttons confirm and send 2001 (LC_MonthCardHelper.Purchase)");
        }

        private static void ConfirmItem(Obf_R.Obf_ff item)
        {
            try
            {
                _confirm?.Obf_HuA(item);
            }
            catch (Exception e) { Debug.LogError("[Ro3Emu.MonthCard] confirmation failed: " + e); }
        }

        private static void ConfirmBuyAll(Obf_R.Obf_ff panel)
        {
            try
            {
                object productId = _param?.Obf_RuA<object>("MonthCardAllBuyProductConfigID");
                var made = _global?.Obf_LuA<Obf_R.Obf_Ef>("table.pack")?.Obf_HuA();
                if (productId == null || !(made != null && made.Length > 0 && made[0] is Obf_R.Obf_ff standIn))
                {
                    Debug.LogWarning("[Ro3Emu.MonthCard] Buy All: no MonthCardAllBuyProductConfigID (" + productId + ") or no table");
                    return;
                }
                standIn.Obf_luA<string, object>("m_iProductId", productId);
                standIn.Obf_luA<string, ProductCallback>("m_kOnBuyClickCallback", PurchaseWrapper);
                _confirm?.Obf_HuA(standIn);
            }
            catch (Exception e) { Debug.LogError("[Ro3Emu.MonthCard] Buy All failed: " + e); }
        }

        private static void Purchase(object productId)
        {
            try
            {
                if (productId == null) return;
                // LC_MonthCardHelper.Purchase(productId), a dot call: it looks up the ProductConfig row and sends 2001.
                _helper?.Obf_RuA<Obf_R.Obf_Ef>("Purchase")?.Obf_HuA(productId);
                Debug.Log("[Ro3Emu.MonthCard] order sent for product " + productId);
            }
            catch (Exception e) { Debug.LogError("[Ro3Emu.MonthCard] purchase failed: " + e); }
        }
    }
}

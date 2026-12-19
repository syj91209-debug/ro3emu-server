using System;
using UnityEngine;

namespace Ro3Emu.ClientHooks
{
    /// <summary>
    /// Every recharge entry of the current client calls LC_ClientLinks.OpenRecharge: the shop's recharge button
    /// (UI_Sys_ShopPanelCtrl.OnClickCharge, m_kBTN_Charge), the "+" on the Miao currency (UI_Com_CoinItemWidgetCtrl) and the
    /// appearance cart. OpenRecharge only opens the publisher's web console (its default https://console.playgns.is/, or a
    /// link from the GMT /client/config that LC_ClientLinkPolicy accepts on the playgns.is / playgns3.is hosts), which
    /// UrlRewrite sends to the server's purchase address or nowhere, so on this server the button does nothing.
    /// The client still has the in-game top-up panel, UI_Sys_TopUpPanel: it lists the platform's RechargeConfig rows and buys
    /// one through Lua_SDK_PayMgr.ReqPurchaseRequest(EPayChargeType.Recharge, row), the 2001 the server answers and pays in
    /// Kafra Points. The only way left to it is the obtain-way jump of ResourceObtainInfoConfig row 4001 (_iFunction 7003,
    /// _kParam ["25","7003","TOPBAR","UI_Sys_TopUpPanel"]): ActionConfig 25 is LC_InteractActions.OpenFunctionUI(functionId,
    /// layer, panel), which checks LC_FunctionHelper.CheckFunctionIsOpen(functionId, true) and opens the panel.
    /// When the operator gave no purchase address (RO3Emu.exe --purchase-url), OpenRecharge is replaced in the module table
    /// with that same call (inferred: the recharge buttons opened this panel before the publisher console replaced it).
    /// With an address the buttons keep opening it. The callers look the field up at click time
    /// (require("lc_clientlinks").OpenRecharge()), so the replacement reaches them; LuaPatches.Tick installs it once per
    /// LuaEnv.
    /// </summary>
    internal static class TopUpPanel
    {
        // ResourceObtainInfoConfig row 4001's _kParam after its action id: function (enum_FunctionType.Recharge), layer, panel.
        private const long RechargeFunction = 7003;
        private const string Layer = "TOPBAR", Panel = "UI_Sys_TopUpPanel";

        private static Obf_R.Obf_Ef _openFunctionUi;
        private static object _function;
        // Kept alive here: Lua holds the pushed delegate only weakly through xLua's object pool.
        private static readonly FeedbackButton.NoArgs OpenWrapper = Open;

        /// <summary>From LuaPatches.Tick, once per LuaEnv.</summary>
        internal static void Install(Obf_R.Obf_ff global, Obf_R.Obf_ff links, Obf_R.Obf_ff actions)
        {
            if (UrlRewrite.HasTarget())
            {
                Debug.Log("[Ro3Emu.TopUp] the recharge buttons open the server's purchase address");
                return;
            }
            _openFunctionUi = actions?.Obf_RuA<Obf_R.Obf_Ef>("OpenFunctionUI");
            bool found = links?.Obf_RuA<Obf_R.Obf_Ef>("OpenRecharge") != null;
            if (!found || _openFunctionUi == null)
            {
                Debug.LogWarning("[Ro3Emu.TopUp] not installed (OpenRecharge " + found + ", OpenFunctionUI " + (_openFunctionUi != null)
                    + "); the recharge buttons open the publisher's console link");
                return;
            }
            _function = global?.Obf_LuA<object>("enum_FunctionType.Recharge") ?? RechargeFunction;
            links.Obf_luA<string, FeedbackButton.NoArgs>("OpenRecharge", OpenWrapper);
            Debug.Log("[Ro3Emu.TopUp] recharge buttons open " + Panel + " (function " + _function + ")");
        }

        private static void Open()
        {
            try
            {
                // LC_InteractActions.OpenFunctionUI(functionId, layer, panel), a dot call; it tonumber()s the function id.
                _openFunctionUi?.Obf_HuA(_function, Layer, Panel);
            }
            catch (Exception e) { Debug.LogError("[Ro3Emu.TopUp] open failed: " + e); }
        }
    }
}

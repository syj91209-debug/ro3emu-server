using System;
using UnityEngine;

namespace Ro3Emu.ClientHooks
{
    /// <summary>
    /// A refused order leaves "Awaiting payment..." up for a minute and says nothing. Lua_SDK_PayMgr.ReqPurchaseRequest opens
    /// the loader with Lua_UIManagerNew.ShowLoading(60, 23277), and only Lua_SDK_PayMgr._onCreateOrderResult closes it: it
    /// calls HideLoading, then for a nonzero msg.result LC_TipHelper.PopCommonTips(msg.ErrMsg). LC_AssetManager's dispatch
    /// never hands it such a reply: a message whose result (or error) is not 0 goes to the DAL's DecodeError instead of its
    /// Decode, and LC_DAL_Payment inherits LC_BaseDAL.DecodeError. That one pops the result's ErrorCodeConfig tip
    /// (LC_PbHelper.Decode -> PopErrorCodeTip, nothing for a code the table lacks) and calls the handler's errorHandler, which
    /// LC_DAL_Payment._onInitMsgHandler never registers (RegisterMsgHandler('CREATE_ORDER', self._onCreateOrderResult)).
    /// _onCreateOrderResult's refusal branch is unreachable, a client bug the original server met as well.
    /// LC_DAL_Payment gets its own DecodeError through the class table, as in LuaPatches.PatchCountdowns: a CREATE_ORDER
    /// reply goes to _onCreateOrderResult, the client's own handling of a refused order, and every other reply goes to
    /// LC_BaseDAL.DecodeError as before.
    /// </summary>
    internal static class OrderRefusals
    {
        /// <summary>LC_BaseDAL.DecodeError, called as dal:DecodeError(result, param, msg, name) -> the errorHandler's result.</summary>
        internal delegate object DecodeErrorMethod(Obf_R.Obf_ff self, object result, object param, object msg, object name);

        /// <summary>The order reply's key in LC_AssetDatasetDefine (no CustomParam) and in LC_DAL_Payment's msgHandlerList.</summary>
        private const string CreateOrder = "CREATE_ORDER";

        // Kept alive here: Lua holds the pushed delegate only weakly through xLua's object pool.
        private static readonly DecodeErrorMethod DecodeErrorWrapper = DecodeError;
        private static Obf_R.Obf_Ef _baseDecodeError, _onCreateOrderResult;
        private static bool _reported;

        /// <summary>From LuaPatches.Tick, once per LuaEnv.</summary>
        internal static void Install(LA_LuaManager manager, Obf_R.Obf_ff global)
        {
            _baseDecodeError = null;
            _onCreateOrderResult = null;
            try
            {
                // Read from the base class, not through LC_DAL_Payment, so the original is never this wrapper. Without the
                // base class, requiring lc_dal_payment now would build it on a nil super class.
                var baseDecodeError = global.Obf_RuA<Obf_R.Obf_ff>("LC_BaseDAL")?.Obf_RuA<Obf_R.Obf_Ef>("DecodeError");
                var payment = baseDecodeError != null ? LuaPatches.Module(manager, global, "lc_dal_payment") : null;
                var onCreateOrder = payment?.Obf_RuA<Obf_R.Obf_Ef>("_onCreateOrderResult");
                if (onCreateOrder == null)
                {
                    Debug.LogWarning("[Ro3Emu.OrderRefusals] LC_BaseDAL.DecodeError or LC_DAL_Payment._onCreateOrderResult not found;"
                        + " a refused order keeps its loader for a minute");
                    return;
                }
                _baseDecodeError = baseDecodeError;
                _onCreateOrderResult = onCreateOrder;
                payment.Obf_luA<string, DecodeErrorMethod>("DecodeError", DecodeErrorWrapper);
                Debug.Log("[Ro3Emu.OrderRefusals] LC_DAL_Payment.DecodeError: a refused CREATE_ORDER goes to _onCreateOrderResult");
            }
            catch (Exception e) { Debug.LogWarning("[Ro3Emu.OrderRefusals] " + e.GetType().Name + ": " + e.Message); }
        }

        private static object DecodeError(Obf_R.Obf_ff self, object result, object param, object msg, object name)
        {
            try
            {
                if (CreateOrder.Equals(param) && msg != null && _onCreateOrderResult != null)
                {
                    // LC_DAL_Payment._onCreateOrderResult(self, msg) passes msg on to the pay manager's own handler.
                    _onCreateOrderResult.Obf_HuA(self, msg);
                    return null;
                }
                var returned = _baseDecodeError?.Obf_HuA(self, result, param, msg, name);
                return returned != null && returned.Length > 0 ? returned[0] : null;
            }
            catch (Exception e)
            {
                if (!_reported) Debug.LogWarning("[Ro3Emu.OrderRefusals] " + e.GetType().Name + ": " + e.Message);
                _reported = true;
                return null;
            }
        }
    }
}

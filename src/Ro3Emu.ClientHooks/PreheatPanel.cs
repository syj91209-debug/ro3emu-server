using System;
using UnityEngine;

namespace Ro3Emu.ClientHooks
{
    /// <summary>
    /// The season pre-heat tab (Season Activities → Preheat, UI_Sys_Season_Preheat_ActiveWigetCtrl) as this build ships it
    /// only ever shows its prefab placeholders:
    /// <list type="bullet">
    /// <item>LC_AssetDatasetDefine routes the replies to NEW_ACTIVITY_PRE_GET_DATA (82961, "PreHeatActData") and
    /// NEW_ACTIVITY_PRE_RECEIVE_REWARD (82962, "PreHeatRecvReward") to lc_dal_season, and LC_DAL_Season has their handlers
    /// (OnProcessPreHeatActivity, OnProcessPreHeatRecvReward), but its _onInitMsgHandler registers neither, so
    /// LC_BaseDAL's Decode finds no msgHandlerList entry and drops both replies.</item>
    /// <item>Nothing calls LC_DAL_Season.OnGetPreHeatData, so 82961 is never sent; SetData reads the
    /// "PreHeatActivityData" asset once and RefreshActivityView returns while it is nil.</item>
    /// <item>SetData asks for the guild board with LC_DAL_Rank.SendLeaderBoardSyncById, which returns at once because
    /// LeaderBoardsConfig has no SeasonPreHeatGuild (2003) row, so the top three (RefreshRankView) stay empty.</item>
    /// </list>
    /// The hook registers both handlers through the DAL's own RegisterMsgHandler: on the live instance
    /// (LC_AssetManagerIns.m_kDALMapping), and through a wrapped class _onInitMsgHandler on any instance LC_AssetManager
    /// creates later (its m_kDALMapping __newindex calls _onInitMsgHandler). The tab's SetData is wrapped so that opening
    /// it sends 82961 and asks for the guild board's top three with SendLeaderBoardSyncByRealLeaderBoardId, which skips
    /// the config lookup. A 82961 reply that arrives while the tab is open runs the original SetData again, which reads
    /// the asset OnProcessPreHeatActivity has just written. When the two requests are sent is inferred: the client has
    /// no caller to copy.
    /// </summary>
    internal static class PreheatPanel
    {
        private const string Tag = "[Ro3Emu.PreheatPanel] ";
        /// <summary>LC_AssetDatasetDefine names of the 82961 and 82962 replies.</summary>
        private const string DataReply = "PreHeatActData", RewardReply = "PreHeatRecvReward";
        /// <summary>Rows asked for: the tab shows m_kWT_Rank1..3 (RefreshRankView). The client's own call would take
        /// LeaderBoardsConfig's tab size, which this board lacks (inferred).</summary>
        private const long TopRows = 3;

        /// <summary>A DAL message handler, called by LC_BaseDAL's Decode through SafeCall(handler, self, msg).</summary>
        public delegate void DalHandler(Obf_R.Obf_ff self, object msg);
        /// <summary>UI_Sys_Season_Preheat_ActiveWigetCtrl.SetData(self, activityId).</summary>
        public delegate void SetDataMethod(Obf_R.Obf_ff self, object activityId);

        // Kept alive here: Lua holds the pushed delegates only weakly through xLua's object pool.
        private static readonly LuaPatches.SelfMethod InitWrapper = InitMsgHandler;
        private static readonly DalHandler DataHandler = OnPreHeatData;
        private static readonly SetDataMethod SetDataWrapper = SetData;

        private static Obf_R.Obf_ff _seasonClass, _widget;
        private static Obf_R.Obf_Ef _init, _process, _recvReward, _getData, _setData, _rankSync;
        private static object _board, _activityId;

        internal static void Install(LA_LuaManager manager, Obf_R.Obf_ff global)
        {
            _seasonClass = _widget = null;
            _init = _process = _recvReward = _getData = _setData = _rankSync = null;
            _board = _activityId = null;
            try
            {
                if (!InstallHandlers(manager, global)) return;
                InstallWidget(manager, global);
            }
            catch (Exception e) { Debug.LogWarning(Tag + e.GetType().Name + ": " + e.Message); }
        }

        /// <summary>Reads the DAL's handlers before anything is replaced, then registers them now and on later instances.</summary>
        private static bool InstallHandlers(LA_LuaManager manager, Obf_R.Obf_ff global)
        {
            var season = LuaPatches.Module(manager, global, "lc_dal_season");
            _init = season?.Obf_RuA<Obf_R.Obf_Ef>("_onInitMsgHandler");
            _process = season?.Obf_RuA<Obf_R.Obf_Ef>("OnProcessPreHeatActivity");
            _recvReward = season?.Obf_RuA<Obf_R.Obf_Ef>("OnProcessPreHeatRecvReward");
            _getData = season?.Obf_RuA<Obf_R.Obf_Ef>("OnGetPreHeatData");
            if (_init == null || _process == null || _recvReward == null || _getData == null)
            {
                Debug.LogWarning(Tag + "not installed: LC_DAL_Season " + (season == null ? "not loaded" : "lacks a pre-heat method"));
                return false;
            }
            _seasonClass = season;
            season.Obf_luA<string, LuaPatches.SelfMethod>("_onInitMsgHandler", InitWrapper);
            var live = global.Obf_RuA<Obf_R.Obf_ff>("LC_AssetManagerIns")?.Obf_RuA<Obf_R.Obf_ff>("m_kDALMapping")
                ?.Obf_RuA<Obf_R.Obf_ff>("lc_dal_season");
            Register(live);
            Debug.Log(Tag + "LC_DAL_Season handlers for " + DataReply + " and " + RewardReply + " registered"
                + (live != null ? " (live instance too)" : ""));
            return true;
        }

        private static void InstallWidget(LA_LuaManager manager, Obf_R.Obf_ff global)
        {
            var widget = LuaPatches.Module(manager, global, "ui_sys_season_preheat_activewigetctrl");
            _setData = widget?.Obf_RuA<Obf_R.Obf_Ef>("SetData");
            _rankSync = LuaPatches.Module(manager, global, "lc_dal_rank")?.Obf_RuA<Obf_R.Obf_Ef>("SendLeaderBoardSyncByRealLeaderBoardId");
            _board = global.Obf_LuA<object>("enum_LeaderBoardType.SeasonPreHeatGuild");
            if (_setData == null)
            {
                Debug.LogWarning(Tag + "pre-heat tab not wrapped: SetData not found");
                return;
            }
            widget.Obf_luA<string, SetDataMethod>("SetData", SetDataWrapper);
            Debug.Log(Tag + "pre-heat tab wrapped; guild board " + (_rankSync != null && _board != null ? "requested on open" : "not available"));
        }

        private static void InitMsgHandler(Obf_R.Obf_ff self)
        {
            _init?.Obf_HuA(self);
            try { Register(self); }
            catch (Exception e) { Debug.LogWarning(Tag + "register: " + e.GetType().Name + ": " + e.Message); }
        }

        /// <summary>self:RegisterMsgHandler(name, handler) for each reply that has no handler yet (isShowError defaults to
        /// true there, as for the DAL's own registrations).</summary>
        private static void Register(Obf_R.Obf_ff dal)
        {
            var handlers = dal?.Obf_RuA<Obf_R.Obf_ff>("msgHandlerList");
            var register = dal?.Obf_RuA<Obf_R.Obf_Ef>("RegisterMsgHandler");
            if (handlers == null || register == null) return;
            if (handlers.Obf_RuA<object>(DataReply) == null) register.Obf_HuA(dal, DataReply, DataHandler);
            if (handlers.Obf_RuA<object>(RewardReply) == null) register.Obf_HuA(dal, RewardReply, _recvReward);
        }

        private static void OnPreHeatData(Obf_R.Obf_ff self, object msg)
        {
            _process?.Obf_HuA(self, msg);
            try
            {
                // OnClose clears m_kActivityCfg: a widget without it is closed and draws on its next SetData.
                var widget = _widget;
                if (widget != null && widget.Obf_RuA<object>("m_kActivityCfg") != null) _setData?.Obf_HuA(widget, _activityId);
            }
            catch (Exception e) { Debug.LogWarning(Tag + "redraw: " + e.GetType().Name + ": " + e.Message); }
        }

        /// <summary>The original draws from what it has; then the tab's live data and the guild top three are asked for.
        /// The redraw on reply calls the original, so it sends nothing again.</summary>
        private static void SetData(Obf_R.Obf_ff self, object activityId)
        {
            _setData?.Obf_HuA(self, activityId);
            try
            {
                _widget = self;
                _activityId = activityId;
                if (activityId != null) _getData?.Obf_HuA(_seasonClass, activityId);
                if (_board != null) _rankSync?.Obf_HuA(_board, TopRows);
            }
            catch (Exception e) { Debug.LogWarning(Tag + "requests: " + e.GetType().Name + ": " + e.Message); }
        }
    }
}

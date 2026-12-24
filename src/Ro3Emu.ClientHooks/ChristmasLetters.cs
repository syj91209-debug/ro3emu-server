using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using HappyEngine.Base;
using UnityEngine;

namespace Ro3Emu.ClientHooks
{
    /// <summary>
    /// The Christmas event 卡普拉的圣诞信 (a fork addition; the script and its ids are <see cref="ChristmasScript"/>). Its
    /// conversations are added as rows of the client's own configs: DialogueConfig (the lines, a list of rows by
    /// dialogue id), NPCInteractConfig (one per dialogue, whose action 53, NPCInteractDialogue, opens it: the server
    /// answers 32700 with that row's id and LC_DAL_Interact._onInteractResponse runs the row the answer names) and
    /// LanguageKV. ActionConfig 17, LC_InteractActions.FinishDialogue(dialogueId), on a conversation's last line is wrapped:
    /// an id of the script tells the server it was read, any other runs the client's own. A server without the event does
    /// not answer the hello, and then nothing opens these rows.
    /// </summary>
    internal static class ChristmasLetters
    {
        private const int HelloTries = 6, HelloWaitFrames = 600;
        private const string Finish = "FinishDialogue";

        /// <summary>LC_InteractActions.FinishDialogue(dialogueId), a dot call.</summary>
        public delegate void FinishFunc(object dialogue);

        // Kept alive here: Lua holds the pushed delegate only weakly through xLua's object pool.
        private static readonly FinishFunc FinishWrapper = Finished;
        private static Obf_R.Obf_Ef _originalFinish;
        private static IReadOnlyDictionary<long, ScriptRow[]> _script;
        private static bool _loggedIn, _rowsIn, _finishIn, _reported;
        private static int _helloTries, _helloWait;

        private static IReadOnlyDictionary<long, ScriptRow[]> Script => _script ??= ChristmasScript.Build();

        /// <summary>From LuaPatches.Tick, once per LuaEnv.</summary>
        internal static void Install(Obf_R.Obf_ff actions)
        {
            _originalFinish = actions?.Obf_RuA<Obf_R.Obf_Ef>(Finish);
            _finishIn = _originalFinish != null;
            if (_finishIn) actions.Obf_luA<string, FinishFunc>(Finish, FinishWrapper);
            else Debug.LogWarning("[Ro3Emu.Christmas] FinishDialogue not found: the event is not shown");
        }

        /// <summary>From PassChallenges.Inject, whenever the configs were (re)loaded.</summary>
        internal static void Inject(Obf_R.Obf_ff dbm, Obf_R.Obf_ff texts)
        {
            _rowsIn = false;
            var dialogues = PassChallenges.Values(dbm, "m_kCFG_DialogueConfig");
            var interactions = PassChallenges.Values(dbm, "m_kCFG_NPCInteractConfig");
            if (dialogues == null || interactions == null || texts == null)
            {
                Debug.LogWarning("[Ro3Emu.Christmas] configs missing: the event is not shown");
                return;
            }
            Relabel(texts);
            foreach (var pair in Script)
            {
                PassChallenges.RawSet(dialogues, pair.Key,
                    PassChallenges.List([.. pair.Value.Select((row, i) => (object)DialogueRow(pair.Key, i, row))]));
                PassChallenges.RawSet(interactions, pair.Key, InteractionRow(pair.Key));
            }
            _rowsIn = true;
            Debug.Log("[Ro3Emu.Christmas] " + Script.Count + " conversations added");
        }

        /// <summary>The texts again: a language change replaces LanguageKV (AfkExpLabels.Load). The event has one language.</summary>
        internal static void Relabel(Obf_R.Obf_ff texts)
        {
            if (texts == null) return;
            foreach (var pair in Script)
                for (int i = 0; i < pair.Value.Length; i++)
                    PassChallenges.Text(texts, ChristmasScript.TextId(pair.Key, i), pair.Value[i].Text);
        }

        /// <summary>A line (_iTextType 1) or an option (2), with every field a shipped row has.</summary>
        private static Obf_R.Obf_ff DialogueRow(long dialogue, int index, ScriptRow row) => PassChallenges.Row(
            "_iID", dialogue, "_iSortID", index + 1L, "_iType", 0L, "_iTextType", row.IsOption ? 2L : 1L,
            "_iText", PassChallenges.List(ChristmasScript.TextId(dialogue, index)), "_iNPCID", (long)row.Speaker,
            "_iTalkNPCID", (long)row.Speaker, "_iIcon", row.Icon, "_iEXECAction", PassChallenges.List(Action(row.Action)),
            "_iCondition", 0L, "_iBubbleType", "", "_iNPCAnimation", "", "_iNPCSpine", "", "_kTalkNPCImage", "", "_kVoice", "");

        private static Obf_R.Obf_ff InteractionRow(long dialogue) => PassChallenges.Row(
            "_iInterID", dialogue, "_iEXECAction", PassChallenges.List(Action(ChristmasScript.OpenAction(dialogue))),
            "_iAfterAction", PassChallenges.List(Action([])), "_iButtenCond", 0L, "_iButtonName", PassChallenges.List(0L),
            "_iCheckOnlyClient", 0L, "_iCondition", 0L, "_iExtra", 0L, "_iInteractSkillID", 0L, "_iInteractSkillSlot", 0L,
            "_iInteractionMode", PassChallenges.List(1L), "_iNPCCondition", 0L, "_iOrientationType", 0L, "_iPriority", 1L,
            "_iRecoverMount", 0L, "_iSkillCastType", 0L, "_iStatusID", 0L, "_iStatusLocation", 1L, "_ihighlight", 0L,
            "_kButtonIcon", "", "_kConditionFailTip", PassChallenges.List(), "_kStatusPerformance", PassChallenges.List());

        /// <summary>One action of an _iEXECAction list; the shipped rows write none as [""].</summary>
        private static Obf_R.Obf_ff Action(string[] action) =>
            PassChallenges.List(action.Length == 0 ? [""] : [.. action.Cast<object>()]);

        private static void Finished(object dialogue)
        {
            try
            {
                if (long.TryParse(Convert.ToString(dialogue, CultureInfo.InvariantCulture), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out long id) && Script.ContainsKey(id))
                {
                    if (!Send(ChristmasScript.Read + ChristmasScript.Id(id)))
                        Debug.LogWarning("[Ro3Emu.Christmas] not connected: " + id + " was not reported");
                    return;
                }
            }
            catch (Exception e)
            {
                Debug.LogError("[Ro3Emu.Christmas] finish failed: " + e);
                return;
            }
            _originalFinish?.Obf_HuA(dialogue);
        }

        /// <summary>IM login (ServerImAdapter.Obf_JkD): the role is in the world, or about to be.</summary>
        internal static void LoggedIn()
        {
            _loggedIn = true;
            ResetConnection();
        }

        /// <summary>IM logout or uninit: back to role select or the login screen.</summary>
        internal static void LoggedOut()
        {
            _loggedIn = false;
            ResetConnection();
        }

        /// <summary>A new game connection (ServerImAdapter.AttachHook): its server is told again.</summary>
        internal static void ResetConnection() => _helloTries = _helloWait = 0;

        /// <summary>From ServerImAdapter.Obf_lkD, every frame on the main thread. The hello has no answer and the server drops
        /// one that comes before the role is in, so it is said a few times.</summary>
        internal static void Pump()
        {
            if (!_loggedIn || !_rowsIn || !_finishIn || _helloTries >= HelloTries) return;
            if (_helloWait > 0) { _helloWait--; return; }
            try
            {
                if (!Send(ChristmasScript.Hello)) return;
                _helloTries++;
                _helloWait = HelloWaitFrames;
            }
            catch (Exception e)
            {
                _helloWait = HelloWaitFrames;
                if (!_reported) Debug.LogWarning("[Ro3Emu.Christmas] " + e.GetType().Name + ": " + e.Message);
                _reported = true;
            }
        }

        private static bool Send(string text)
        {
            var network = SingletonMonoBehaviour<NW_CBBNetworkManager>.Instance;
            if (network == null || network.Obf_a == null) return false;
            network.Obf_jBd(ChristmasScript.MsgId, Encoding.UTF8.GetBytes(text));
            return true;
        }
    }
}

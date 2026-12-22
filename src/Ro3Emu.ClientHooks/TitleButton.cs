using System;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Ro3Emu.ClientHooks
{
    /// <summary>
    /// A "Title" button in the character window: the client has the title rank widget (UI_Sys_Role_TitleWidget, the
    /// upgrade button sends 43102) but no code ever hosts it (function 14 opened only at base level 9999, and the PC
    /// character window has no tabs). The Astral Level button (PeakLevel_RTransform) is cloned one step to its right; a
    /// click builds the widget into the window's content the way UI_Sys_RolePanelCtrl.SelectTab builds its tabs
    /// (Lua_UIManagerNewIns:CreateWidget(UINames.UI_Sys_Role_TitleWidget, window, View.m_kRTRANSFORM_Content:GetTransform())),
    /// hiding the attributes widget, and a second click switches back. The widget's own request lock
    /// (lc_dal_title.pbLocked, cleared only by its upgrade animation) is reset on each click, so a refused request does not
    /// lock it for the session. UI_Sys_RoleWindowCtrl.OnClose is wrapped to return the widget with the window.
    /// The widget is wider than the window (its cards and list span 1500 units, the window 610), so while it is shown the
    /// window's title bar, with its text and close button, is moved to the top of the widget's own panel (Layout).
    /// </summary>
    public static class TitleButton
    {
        private const string Window = "UI_Sys_RoleWindow(Clone)";
        private const string CloneName = "Ro3Emu_Title_Btn";
        private const string WidgetName = "UI_Sys_Role_TitleWidget(Clone)", AttributesName = "UI_Sys_RoleAttributesWidget(Clone)";
        private const string BackdropName = "Ro3Emu_Title_Backdrop", HeaderName = "RTransform_Title";

        /// <summary>
        /// The panel behind the widget, in units from the widget's centre: what UI_Sys_Role_TitleWidget draws (its list
        /// from x -671, its cards to 823, y -459 to 373) with a margin, and above it the window's 64-unit title bar. The
        /// window's own frame (610 x 712, the same centre) lies inside it.
        /// </summary>
        private static readonly Rect Panel = new Rect(-700, -475, 1550, 930);
        private static RectTransform _header;
        private static Vector2 _headerPosition, _headerSize;
        private static Obf_R.Obf_ff _global, _dal, _window, _title;
        private static Obf_R.Obf_Ef _close;
        private static bool _titleShown;
        private static readonly LuaPatches.SelfMethod CloseWrapper = OnClose;

        internal static void Install(LA_LuaManager manager, Obf_R.Obf_ff global)
        {
            _global = global;
            _window = _title = null;
            _dal = LuaPatches.Module(manager, global, "lc_dal_title");
            var window = LuaPatches.Module(manager, global, "ui_sys_rolewindowctrl");
            _close = window?.Obf_RuA<Obf_R.Obf_Ef>("OnClose");
            if (_close != null) window.Obf_luA<string, LuaPatches.SelfMethod>("OnClose", CloseWrapper);
            Debug.Log("[Ro3Emu.TitleButton] " + (_close != null ? "character window close wrapped" : "UI_Sys_RoleWindowCtrl not found")
                + (_dal != null ? "" : "; lc_dal_title not found"));
        }

        public static void Tick()
        {
            var window = GameObject.Find(Window);
            if (window == null) return;
            var all = window.GetComponentsInChildren<Transform>(true);
            Backdrop(all);
            if (all.Any(t => t.name == CloneName)) return;
            var peak = all.FirstOrDefault(t => t.name == "PeakLevel_RTransform" && t.GetComponent<RectTransform>() != null);
            if (peak == null) return;
            var button = UnityEngine.Object.Instantiate(peak.gameObject, peak.parent, false);
            button.name = CloneName;
            var size = ((RectTransform)peak).rect.width * peak.lossyScale.x;
            button.transform.position = peak.position + new Vector3(size * 1.1f, 0, 0);
            button.SetActive(true);
            // Drop every handler the clone carries (Lua binds the original by its view slot, not this copy).
            foreach (var b in button.GetComponentsInChildren<Button>(true)) b.onClick.RemoveAllListeners();
            foreach (var behaviour in button.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (behaviour is IPointerClickHandler && !(behaviour is Button) && !(behaviour is Graphic) || behaviour.GetType().Name == "LangTransUtils_TMP")
                    behaviour.enabled = false;
            }
            // The clone's root is a layout holder: the click lands on its PeakLevel_Btn, whose Button (listeners removed)
            // would take the event, so the handler sits on each button object.
            var targets = button.GetComponentsInChildren<Button>(true).Select(b => b.gameObject).Distinct().ToList();
            if (targets.Count == 0) targets.Add(button);
            foreach (var target in targets) target.AddComponent<Click>();
            foreach (var label in button.GetComponentsInChildren<TMP_Text>(true)) label.text = "Title";
            Debug.Log("[Ro3Emu.TitleButton] added");
        }

        private static void OnClose(Obf_R.Obf_ff self)
        {
            try
            {
                if (_title != null && ReferenceEquals(self, _window))
                {
                    var ui = _global?.Obf_RuA<Obf_R.Obf_ff>("Lua_UIManagerNewIns");
                    ui?.Obf_RuA<Obf_R.Obf_Ef>("ReturnWidget")?.Obf_HuA(ui, _title);
                }
            }
            catch (Exception e) { Debug.LogWarning("[Ro3Emu.TitleButton] return failed: " + e.Message); }
            _title = null;
            _window = null;
            _titleShown = false;
            RestoreHeader();
            _close?.Obf_HuA(self);
        }

        /// <summary>The open character window's controller: the window in Lua_UIManagerNewIns:GetAllWindow() with a
        /// kRoleAttrWidget.</summary>
        private static Obf_R.Obf_ff FindWindow()
        {
            var ui = _global?.Obf_RuA<Obf_R.Obf_ff>("Lua_UIManagerNewIns");
            var windows = ui?.Obf_RuA<Obf_R.Obf_Ef>("GetAllWindow")?.Obf_HuA(ui)?.FirstOrDefault() as Obf_R.Obf_ff;
            var next = _global?.Obf_RuA<Obf_R.Obf_Ef>("next");
            if (windows == null || next == null) return null;
            object key = null;
            for (int guard = 0; guard < 256; guard++)
            {
                var pair = next.Obf_HuA(windows, key);
                if (pair == null || pair.Length == 0 || pair[0] == null) return null;
                key = pair[0];
                if (pair.Length > 1 && pair[1] is Obf_R.Obf_ff ctrl && ctrl.Obf_RuA<object>("kRoleAttrWidget") != null) return ctrl;
            }
            return null;
        }

        private static void Toggle()
        {
            try
            {
                _dal?.Obf_luA<string, object>("pbLocked", false);
                var window = FindWindow();
                if (window == null) { Debug.LogWarning("[Ro3Emu.TitleButton] character window controller not found"); return; }
                if (!ReferenceEquals(window, _window)) { _window = window; _title = null; _titleShown = false; }
                var attributes = window.Obf_RuA<object>("kRoleAttrWidget");
                if (_title == null)
                {
                    var ui = _global.Obf_RuA<Obf_R.Obf_ff>("Lua_UIManagerNewIns");
                    var create = ui?.Obf_RuA<Obf_R.Obf_Ef>("CreateWidget");
                    object name = _global.Obf_LuA<object>("UINames.UI_Sys_Role_TitleWidget");
                    var content = window.Obf_LuA<object>("View.m_kRTRANSFORM_Content");
                    object parent = content is Obf_R.Obf_ff wrapper
                        ? wrapper.Obf_RuA<Obf_R.Obf_Ef>("GetTransform")?.Obf_HuA(wrapper)?.FirstOrDefault() : content;
                    if (create == null || name == null || parent == null)
                    {
                        Debug.LogWarning("[Ro3Emu.TitleButton] cannot build the widget (create " + (create != null) + ", name " + name + ", parent " + parent + ")");
                        return;
                    }
                    _title = create.Obf_HuA(ui, name, window, parent)?.FirstOrDefault() as Obf_R.Obf_ff;
                    _titleShown = _title != null;
                    if (_titleShown) SetActive(attributes, false);
                    Debug.Log("[Ro3Emu.TitleButton] title widget " + (_title != null ? "built" : "not built"));
                    return;
                }
                _titleShown = !_titleShown;
                SetActive(_title, _titleShown);
                SetActive(attributes, !_titleShown);
            }
            catch (Exception e) { Debug.LogError("[Ro3Emu.TitleButton] " + e); }
        }

        /// <summary>
        /// The widget was drawn for the mobile role panel's own background: here it would lie see-through over the
        /// attributes, so it gets a parchment backdrop (its first child) and the attributes are hidden.
        /// </summary>
        private static void Backdrop(Transform[] all)
        {
            var widget = all.FirstOrDefault(t => t.name == WidgetName) as RectTransform;
            var attributes = all.FirstOrDefault(t => t.name == AttributesName);
            bool shown = widget != null && widget.gameObject.activeInHierarchy;
            if (attributes != null && attributes.gameObject.activeSelf == shown) attributes.gameObject.SetActive(!shown);
            if (!shown) { RestoreHeader(); return; }
            if (widget.Find(BackdropName) == null) AddBackdrop(widget);
            Layout(widget, all.FirstOrDefault(t => t.name == HeaderName) as RectTransform);
        }

        private static void AddBackdrop(RectTransform widget)
        {
            var backdrop = new GameObject(BackdropName, typeof(RectTransform), typeof(Image));
            var rect = (RectTransform)backdrop.transform;
            rect.SetParent(widget, false);
            rect.SetAsFirstSibling();
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Panel.center;
            rect.sizeDelta = Panel.size;
            var image = backdrop.GetComponent<Image>();
            image.color = new Color(0.93f, 0.89f, 0.80f, 0.98f);
            image.raycastTarget = false;
        }

        /// <summary>
        /// Puts the title bar on the panel's top edge, at the panel's width: its text and close button are anchored to its
        /// ends and follow. Both move together to keep the panel, and so the close button, inside the screen wherever the
        /// window was dragged.
        /// </summary>
        private static void Layout(RectTransform widget, RectTransform header)
        {
            var shift = IntoScreen(widget.parent);
            if (widget.anchoredPosition != shift) widget.anchoredPosition = shift;
            if (header == null || !(header.parent is RectTransform window)) return;
            if (header != _header)
            {
                RestoreHeader();
                _header = header;
                _headerPosition = header.anchoredPosition;
                _headerSize = header.sizeDelta;
            }
            // Anchored to the window's top edge over its whole width, pivot at the top middle (UI_Sys_RoleWindow).
            var position = shift + new Vector2(Panel.center.x, Panel.yMax - window.rect.height / 2);
            var size = new Vector2(Panel.width - window.rect.width, _headerSize.y);
            if (header.anchoredPosition != position) header.anchoredPosition = position;
            if (header.sizeDelta != size) header.sizeDelta = size;
        }

        /// <summary>How far the panel must move from the window's centre to lie inside the screen.</summary>
        private static Vector2 IntoScreen(Transform window)
        {
            var canvas = window.GetComponentInParent<Canvas>();
            if (canvas == null || !(canvas.rootCanvas.transform is RectTransform screen)) return Vector2.zero;
            Vector2 centre = screen.InverseTransformPoint(window.position);
            var area = screen.rect;
            return new Vector2(Inside(centre.x, area.xMin - Panel.xMin, area.xMax - Panel.xMax),
                Inside(centre.y, area.yMin - Panel.yMin, area.yMax - Panel.yMax));
        }

        /// <summary>The step from <paramref name="at"/> into the range; a range too small for the panel keeps its upper end,
        /// where the close button is.</summary>
        private static float Inside(float at, float min, float max) => Mathf.Min(Mathf.Max(at, min), max) - at;

        private static void RestoreHeader()
        {
            if (_header != null)
            {
                _header.anchoredPosition = _headerPosition;
                _header.sizeDelta = _headerSize;
            }
            _header = null;
        }

        private static void SetActive(object widget, bool active)
        {
            if (widget is Obf_R.Obf_ff table) table.Obf_RuA<Obf_R.Obf_Ef>("SetWidgetActive")?.Obf_HuA(table, active);
        }

        private sealed class Click : MonoBehaviour, IPointerClickHandler
        {
            public void OnPointerClick(PointerEventData eventData) => Toggle();
        }
    }
}

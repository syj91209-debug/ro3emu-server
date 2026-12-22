using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;

namespace Ro3Emu.ClientHooks
{
    /// <summary>
    /// The Lua half of <see cref="CustomAvatars"/>: the entries' config rows and the wrapped methods that list and draw
    /// them.
    /// <list type="bullet">
    /// <item>Row 990001 of SocialOutfitConfig (type 1, the head slot) with its name and text, injected with the pass
    /// challenge rows (PassChallenges.Inject) and put back when the config is reloaded; a row for each entry a state
    /// names, added when it arrives and kept for the session (a list or 5044 built before may still name it), its name
    /// following the state. Their _kResource1 is a head every client has, drawn only where no hook below reaches.</item>
    /// <item>LC_SocialOutfitHelper.GetHeadAvatarItemList, which every head list reads (the profile editor, the chat wear
    /// panel, the red dots), gets the entries in their places once the server said the feature is on; CheckSocialUnLock
    /// reports them and 990001 unlocked, so LC_DAL_SocialOutfit shows no "new head" tip or red dot for them.</item>
    /// <item>UI_Com_AvatarWidgetCtrl.SetSocialAvatar (every role head: profile, friends, team, chat), the two head list
    /// items' _setAvatar and UI_Com_MonsterAvatar_ItemWidgetCtrl._refreshView (the target frame) draw the entry's
    /// picture, its NPC's head (NPCConfig:GetNPCHeadIconByID) or an empty head instead of the row's resource.</item>
    /// <item>A picture is drawn by Lua_UT_Helper.ClearImage and Lua_UIImageNew.RefreshSpriteCallBack(sprite, ""), the
    /// end of the image's own load path. Each drawn head is checked every 10th frame and drawn again when its role's
    /// choice changes, its picture arrives, or a load the client started before took the image back (ClearImage
    /// unloads the asset but does not drop the load's callback, Lua_UT_Helper.lua).</item>
    /// </list>
    /// </summary>
    internal static partial class CustomAvatars
    {
        private const long NameText = 99_130_001_001, DescText = 99_130_001_002, PictureDescText = 99_130_001_003,
            MonsterDescText = 99_130_001_004;

        /// <summary>An entry's name text: this + its id.</summary>
        private const long EntryText = 99_200_000_000_000;

        private const string Name = "自定义头像", MonsterName = "魔物头像";
        private const string Desc = "在网页面板上传图片后，它会出现在头像列表里，可以直接佩戴。";
        private const string PictureDesc = "你在网页面板上传的图片。";
        private const string MonsterDesc = "在魔物图鉴里狩猎够数后获得的魔物头像。";
        private const string Placeholder = "head_job_icon_novice_01.png";
        private const long PictureSort = 2, MonsterSort = 999_999;
        private const long HeadSlotFallback = 1;
        private const string Marker = "ro3emu_avatar";
        private const int CheckEvery = 10, RowCheckEvery = 300, MaxDrawn = 64, MaxHookRetries = 20;

        /// <summary>A head method called as self:Method(id).</summary>
        public delegate void HeadMethod(Obf_R.Obf_ff self, object id);

        /// <summary>LC_SocialOutfitHelper:CheckSocialUnLock(type, id).</summary>
        public delegate object UnlockMethod(Obf_R.Obf_ff self, object type, object id);

        /// <summary>LC_SocialOutfitHelper:GetHeadAvatarItemList().</summary>
        public delegate object ListMethod(Obf_R.Obf_ff self);

        // Kept alive here: Lua holds pushed delegates only weakly through xLua's object pool.
        private static readonly HeadMethod WidgetWrapper = OnSetSocialAvatar, EditListWrapper = OnEditListAvatar,
            WearListWrapper = OnWearListAvatar;
        private static readonly LuaPatches.SelfMethod MonsterWrapper = OnMonsterRefresh;
        private static readonly UnlockMethod UnlockWrapper = OnCheckUnlock;
        private static readonly ListMethod HeadListWrapper = OnHeadList;

        private static LA_LuaManager _manager;
        private static Obf_R.Obf_ff _global;
        private static Obf_R.Obf_Ef _origWidget, _origEditList, _origWearList, _origMonster, _origUnlock, _origHeadList;
        private static bool _rowInjected, _lostOnce;
        private static int _hookRetries;
        private static long _token;

        private static readonly List<Entry> Drawn = [];

        /// <summary>The name each entry's row has, by entry id: what <see cref="AddEntryRows()"/> added this session.</summary>
        private static readonly Dictionary<long, string> RowNames = [];

        /// <summary>Who a head belongs to and what it shows. Role 0: the player's own entry <c>entry</c> (990001: the one it
        /// wears); <see cref="long.MinValue"/>: a head the widget names no role for. Picture and Npc both 0: the empty
        /// head.</summary>
        private readonly struct Pick(long role, long entry, long picture, int npc)
        {
            public long Role { get; } = role;
            public long Entry { get; } = entry;
            public long Picture { get; } = picture;
            public int Npc { get; } = npc;
        }

        private sealed class Entry(Obf_R.Obf_ff image, long token, long loadId, Pick pick, Sprite shown, Action redraw, bool retried)
        {
            public Obf_R.Obf_ff Image { get; } = image;
            public long Token { get; } = token;
            public long LoadId { get; } = loadId;
            public Pick Pick { get; } = pick;
            public Sprite Shown { get; } = shown;
            public Action Redraw { get; } = redraw;
            public bool Retried { get; } = retried;
        }

        private enum Verdict { Keep, Drop, Redraw, Lost }

        /// <summary>From LuaPatches.Tick, once per LuaEnv (after PassChallenges, which injects the row).</summary>
        internal static void Install(LA_LuaManager manager, Obf_R.Obf_ff global)
        {
            _manager = manager;
            _global = global;
            _origWidget = _origEditList = _origWearList = _origMonster = _origUnlock = _origHeadList = null;
            _hookRetries = 0;
            Drawn.Clear();
            HookModules();
            Debug.Log("[Ro3Emu.Avatars] hooks: widget " + (_origWidget != null) + ", lists " + (_origEditList != null) + "/"
                + (_origWearList != null) + ", target " + (_origMonster != null) + ", helper " + (_origUnlock != null && _origHeadList != null)
                + ", row " + _rowInjected);
        }

        /// <summary>The rows and their texts (from PassChallenges.Inject, with the other injected rows): 990001 and the
        /// entries of the last state.</summary>
        internal static void Inject(Obf_R.Obf_ff dbm, Obf_R.Obf_ff texts)
        {
            var rows = PassChallenges.Values(dbm, "m_kCFG_SocialOutfitConfig");
            _rowInjected = rows != null && texts != null;
            if (!_rowInjected)
            {
                Debug.LogWarning("[Ro3Emu.Avatars] SocialOutfitConfig or LanguageKV missing; no custom head");
                return;
            }
            PassChallenges.Text(texts, NameText, Name);
            PassChallenges.Text(texts, DescText, Desc);
            PassChallenges.Text(texts, PictureDescText, PictureDesc);
            PassChallenges.Text(texts, MonsterDescText, MonsterDesc);
            PassChallenges.RawSet(rows, (long)AvatarProtocol.Outfit, OutfitRow(AvatarProtocol.Outfit, NameText, DescText, PictureSort));
            RowNames.Clear();
            AddEntryRows(rows, texts);
        }

        /// <summary>The state's entries' rows (<see cref="CustomAvatars.ApplyState"/>).</summary>
        private static void AddEntryRows()
        {
            var dbm = PassChallenges.Configs();
            var rows = dbm == null ? null : PassChallenges.Values(dbm, "m_kCFG_SocialOutfitConfig");
            AddEntryRows(rows, _global?.Obf_RuA<Obf_R.Obf_ff>("LanguageKV"));
        }

        /// <summary>A row for each entry not in the config yet, and a new name text for one renamed.</summary>
        private static void AddEntryRows(Obf_R.Obf_ff rows, Obf_R.Obf_ff texts)
        {
            if (rows == null || texts == null) return;
            foreach (var entry in Entries)
            {
                string name = EntryName(entry);
                bool known = RowNames.TryGetValue(entry.Id, out string had);
                if (known && had == name) continue;
                PassChallenges.Text(texts, EntryText + entry.Id, name);
                bool monster = AvatarProtocol.NpcOf(entry.Id) != 0;
                if (!known) PassChallenges.RawSet(rows, (long)entry.Id, OutfitRow(entry.Id, EntryText + entry.Id,
                    monster ? MonsterDescText : PictureDescText, monster ? MonsterSort : PictureSort));
                RowNames[entry.Id] = name;
            }
        }

        private static Obf_R.Obf_ff OutfitRow(long id, long name, long desc, long sort) => PassChallenges.Row(
            "_iID", id, "_iType", HeadSlotFallback, "_iSex", 0L, "_iJobID", 0L, "_iSortID", sort,
            "_iIsDefault", 0L, "_iIsDefaultUnLock", 0L, "_iIsDefaultWear", 0L, "_iLevel", 0L, "_iInterval", 0L,
            "_iName", PassChallenges.List(name), "_iDesc", PassChallenges.List(desc), "_iAcquire", PassChallenges.List(),
            "_kResource1", Placeholder, "_kResource2", "", "_kResource3", "", "_kResource4", "");

        /// <summary>The name the state gave, else "自定义头像 N" for slot N and "魔物头像" for a monster the server could not
        /// name.</summary>
        private static string EntryName(AvatarEntry entry)
        {
            if (!string.IsNullOrEmpty(entry.Name)) return entry.Name;
            int slot = AvatarProtocol.SlotOf(entry.Id);
            return slot != 0 ? Name + " " + slot : MonsterName;
        }

        private static bool TryEntry(long id, out AvatarEntry found)
        {
            foreach (var entry in Entries)
                if (entry.Id == id)
                {
                    found = entry;
                    return true;
                }
            found = default;
            return false;
        }

        /// <summary>The hello waits for these: without them the client would show the outfit with the wrong head.</summary>
        private static bool Ready() => _rowInjected && _origWidget != null && _origUnlock != null && _origHeadList != null;

        /// <summary>From <see cref="Pump"/>, every frame.</summary>
        private static void Tick()
        {
            if (_global == null) return;
            if (_ticks % CheckEvery == 0 && Drawn.Count > 0) CheckDrawn();
            if (_ticks % RowCheckEvery != 0) return;
            KeepRow();
            if (_hookRetries < MaxHookRetries && (_origWidget == null || _origEditList == null || _origWearList == null
                || _origMonster == null || _origUnlock == null || _origHeadList == null))
            {
                _hookRetries++;
                HookModules();
            }
        }

        private static void HookModules()
        {
            _origWidget ??= Hook(Class("ui_com_avatarwidgetctrl"), "SetSocialAvatar", WidgetWrapper);
            _origEditList ??= Hook(Class("ui_sys_personal_editavatar_listwidgetctrl"), "_setAvatar", EditListWrapper);
            _origWearList ??= Hook(Class("ui_sys_chat_wear_avatar_listwidgetctrl"), "_setAvatar", WearListWrapper);
            _origMonster ??= Hook(Class("ui_com_monsteravatar_itemwidgetctrl"), "_refreshView", MonsterWrapper);
            if (_origUnlock != null && _origHeadList != null) return;
            var helper = _global.Obf_RuA<Obf_R.Obf_ff>("LC_SocialOutfitHelper") ?? Class("lc_socialoutfithelper");
            _origUnlock ??= Hook(helper, "CheckSocialUnLock", UnlockWrapper);
            _origHeadList ??= Hook(helper, "GetHeadAvatarItemList", HeadListWrapper);
        }

        private static Obf_R.Obf_ff Class(string module)
        {
            try { return LuaPatches.Module(_manager, _global, module); }
            catch (Exception e) { Once(e); return null; }
        }

        /// <summary>Through the class table: BaseClass's __newindex writes the shared vtbl, so open widgets switch too.</summary>
        private static Obf_R.Obf_Ef Hook<T>(Obf_R.Obf_ff cls, string method, T wrapper) where T : Delegate
        {
            try
            {
                var original = cls?.Obf_RuA<Obf_R.Obf_Ef>(method);
                if (original == null) return null;
                cls.Obf_luA<string, T>(method, wrapper);
                return original;
            }
            catch (Exception e) { Once(e); return null; }
        }

        /// <summary>The client's configs are lazy proxies that can be released and read again without our row.</summary>
        private static void KeepRow()
        {
            var dbm = PassChallenges.Configs();
            var rows = dbm == null ? null : PassChallenges.Values(dbm, "m_kCFG_SocialOutfitConfig");
            if (rows == null || First(Global("rawget")?.Obf_HuA(rows, (long)AvatarProtocol.Outfit)) != null) return;
            Inject(dbm, _global.Obf_RuA<Obf_R.Obf_ff>("LanguageKV"));
            Debug.Log("[Ro3Emu.Avatars] SocialOutfitConfig reloaded; custom head row " + (_rowInjected ? "added again" : "NOT added"));
        }

        // ---- the wrapped methods ----

        private static void OnSetSocialAvatar(Obf_R.Obf_ff self, object id)
        {
            if (!DrawWidget(self, id)) _origWidget?.Obf_HuA(self, id);
        }

        /// <summary>UI_Com_AvatarWidgetCtrl:SetSocialAvatar(id): as the original (show the image, set it, grey it when
        /// offline), with the custom head drawn by <see cref="Draw"/>.</summary>
        private static bool DrawWidget(Obf_R.Obf_ff self, object id)
        {
            if (!_enabled || self == null) return false;
            try
            {
                if (!PickFor(self, LuaPatches.ToLong(id), out var pick)) return false;
                var image = self.Obf_LuA<Obf_R.Obf_ff>("View.m_kIMG_Avatar");
                if (image == null) return false;
                image.Obf_RuA<Obf_R.Obf_Ef>("SetActive")?.Obf_HuA(image, true);
                Draw(image, pick, () => OnSetSocialAvatar(self, id));
                self.Obf_RuA<Obf_R.Obf_Ef>("SetOfflineState")?.Obf_HuA(self);
                return true;
            }
            catch (Exception e) { Once(e); return false; }
        }

        /// <summary>
        /// The widget's role: m_iUUid, the player's own when it is GetSelfGuid(). A widget without one is either handed only
        /// a head (the Tower honor roll sets m_kSocialData {[head slot] = headImage}) or is the chat wear panel's preview of
        /// the player's own pick (UI_Sys_Chat_Wear_AvatarWidgetCtrl calls SetSocialAvatar itself).
        /// </summary>
        private static bool PickFor(Obf_R.Obf_ff self, long head, out Pick pick)
        {
            long uuid = Uuid(self.Obf_RuA<object>("m_iUUid"));
            var social = self.Obf_RuA<Obf_R.Obf_ff>("m_kSocialData");
            if (uuid > 0) return uuid == SelfGuid() ? Own(head, out pick) : Other(uuid, head, social, out pick);
            if (social != null && LuaPatches.ToLong(social.Obf_ruA<long, object>(HeadSlot())) == head)
                return Other(long.MinValue, head, social, out pick);
            return Own(head, out pick);
        }

        /// <summary>The player's own head <paramref name="head"/>: one of its entries, or 990001 for the one it wears.</summary>
        private static bool Own(long head, out Pick pick)
        {
            pick = OwnPick(head);
            return AvatarProtocol.IsEntry(head);
        }

        private static Pick OwnPick(long entry)
        {
            long shown = entry == AvatarProtocol.Outfit ? _worn : entry;
            return TryEntry(shown, out var found) ? new Pick(0, entry, found.Picture, found.Npc) : new Pick(0, entry, 0, 0);
        }

        /// <summary>Another role: what 77093 last said about it (a custom head drawn whatever head its cached profile
        /// names, which may be older), else its profile's socialOutfitData (keys 1001 and 1002, present only while it wears
        /// one).</summary>
        private static bool Other(long role, long head, Obf_R.Obf_ff social, out Pick pick)
        {
            if (role > 0 && Roles.TryGetValue(role, out var known))
            {
                pick = new Pick(role, 0, known.Picture, known.Npc);
                return AvatarProtocol.IsEntry(head) || known.Picture != 0 || known.Npc != 0;
            }
            pick = new Pick(role, 0, Number(social, AvatarProtocol.PictureKey), (int)Number(social, AvatarProtocol.NpcKey));
            return AvatarProtocol.IsEntry(head);
        }

        private static void OnEditListAvatar(Obf_R.Obf_ff self, object id)
        {
            if (!DrawOwnItem(self, id, () => OnEditListAvatar(self, id))) _origEditList?.Obf_HuA(self, id);
        }

        private static void OnWearListAvatar(Obf_R.Obf_ff self, object id)
        {
            if (!DrawOwnItem(self, id, () => OnWearListAvatar(self, id))) _origWearList?.Obf_HuA(self, id);
        }

        /// <summary>A head list item's _setAvatar(id) (the profile editor's, the chat wear panel's): the entry it offers,
        /// and for 990001 (offered while the account has no picture) the empty head.</summary>
        private static bool DrawOwnItem(Obf_R.Obf_ff self, object id, Action redraw)
        {
            long entry = LuaPatches.ToLong(id);
            if (!_enabled || self == null || !AvatarProtocol.IsEntry(entry)) return false;
            try
            {
                var image = self.Obf_LuA<Obf_R.Obf_ff>("View.m_kIMG_Avatar");
                if (image == null) return false;
                Draw(image, entry == AvatarProtocol.Outfit ? new Pick(long.MinValue, 0, 0, 0) : OwnPick(entry), redraw);
                return true;
            }
            catch (Exception e) { Once(e); return false; }
        }

        /// <summary>The target frame: the original draws a player's head from GetRoleInfoData(m_kUUID).m_iSocialData, the
        /// custom one is drawn over it.</summary>
        private static void OnMonsterRefresh(Obf_R.Obf_ff self)
        {
            _origMonster?.Obf_HuA(self);
            if (!_enabled || self == null) return;
            try { DrawTargetHead(self); }
            catch (Exception e) { Once(e); }
        }

        private static void DrawTargetHead(Obf_R.Obf_ff self)
        {
            if (!Truthy(First(self.Obf_RuA<Obf_R.Obf_Ef>("IsVisible")?.Obf_HuA(self)))) return;
            object raw = self.Obf_RuA<object>("m_kUUID");
            long uuid = Uuid(raw);
            if (uuid <= 0 || !IsPlayer(raw)) return;
            bool own = uuid == SelfGuid();
            var social = own ? OwnSocial() : RoleSocial(raw);
            long head = LuaPatches.ToLong(social?.Obf_ruA<long, object>(HeadSlot()));
            Pick pick;
            if (!(own ? Own(head, out pick) : Other(uuid, head, social, out pick))) return;
            var image = self.Obf_LuA<Obf_R.Obf_ff>("View.m_kIMG_Role");
            if (image != null) Draw(image, pick, () => OnMonsterRefresh(self));
        }

        /// <summary>The server owns 990001 and the state's entries for every role of a client that said hello
        /// (SocialOutfitService.View).</summary>
        private static object OnCheckUnlock(Obf_R.Obf_ff self, object type, object id)
        {
            long outfit = LuaPatches.ToLong(id);
            if (_enabled && (outfit == AvatarProtocol.Outfit || TryEntry(outfit, out _)) && LuaPatches.ToLong(type) == HeadSlot())
                return true;
            return First(_origUnlock?.Obf_HuA(self, type, id));
        }

        private static object OnHeadList(Obf_R.Obf_ff self)
        {
            object list = First(_origHeadList?.Obf_HuA(self));
            if (!_enabled || !(list is Obf_R.Obf_ff table)) return list;
            try { Arrange(table); }
            catch (Exception e) { Once(e); }
            return list;
        }

        /// <summary>
        /// The entries in their places (owner decision 2026-12-21): the pictures by slot, or 990001 while there is none,
        /// after the head the list starts with; the monster heads last. An entry the list already holds (the client lists
        /// what 5044 says it owns) is moved, so none shows twice, and one the state no longer names is dropped.
        /// </summary>
        private static void Arrange(Obf_R.Obf_ff list)
        {
            long count = LuaPatches.ToLong(First(Global("rawlen")?.Obf_HuA(list)));
            var rawset = Global("rawset");
            if (count < 0 || rawset == null) return;
            var heads = new List<object>();
            for (long i = 1; i <= count; i++)
            {
                object id = list.Obf_ruA<long, object>(i);
                if (!AvatarProtocol.IsEntry(LuaPatches.ToLong(id))) heads.Add(id);
            }
            var pictures = new List<object>();
            var monsters = new List<object>();
            foreach (var entry in Entries)
                if (RowNames.ContainsKey(entry.Id)) (AvatarProtocol.SlotOf(entry.Id) != 0 ? pictures : monsters).Add((long)entry.Id);
            if (pictures.Count == 0) pictures.Add((long)AvatarProtocol.Outfit);
            heads.InsertRange(Math.Min(1, heads.Count), pictures);
            heads.AddRange(monsters);
            for (int i = 0; i < heads.Count; i++) rawset.Obf_HuA(list, (long)(i + 1), heads[i]);
            for (long i = heads.Count + 1; i <= count; i++) rawset.Obf_HuA(list, i, null);
        }

        // ---- drawing ----

        private static void Draw(Obf_R.Obf_ff image, Pick pick, Action redraw)
        {
            Sprite shown = null;
            if (pick.Picture == 0 && pick.Npc != 0) DrawNpc(image, pick.Npc);
            else
            {
                shown = pick.Picture != 0 ? SpriteOf(pick.Picture) : null;
                Show(image, shown != null ? shown : Blank());
            }
            long token = ++_token;
            Global("rawset")?.Obf_HuA(image, Marker, token);
            if (Drawn.Count >= MaxDrawn) Drawn.RemoveAll(entry => !Marked(entry));
            if (Drawn.Count >= MaxDrawn) Drawn.RemoveAt(0);
            Drawn.Add(new Entry(image, token, LuaPatches.ToLong(image.Obf_RuA<object>("id")), pick, shown, redraw, _lostOnce));
        }

        /// <summary>An NPC's head goes through the image's own load path, as every NPC head does.</summary>
        private static void DrawNpc(Obf_R.Obf_ff image, int npc)
        {
            var config = PassChallenges.Configs()?.Obf_RuA<Obf_R.Obf_ff>("m_kCFG_NPCConfig");
            var name = First(config?.Obf_RuA<Obf_R.Obf_Ef>("GetNPCHeadIconByID")?.Obf_HuA(config, (long)npc)) as string;
            if (string.IsNullOrEmpty(name)) Show(image, Blank());
            else image.Obf_RuA<Obf_R.Obf_Ef>("SetSprite")?.Obf_HuA(image, name);
        }

        /// <summary>The asset the image held is released, then the sprite set as a finished load sets it. Its name "" keeps
        /// Lua_UIImageNew.ChangeLanguage from loading anything over it.</summary>
        private static void Show(Obf_R.Obf_ff image, Sprite sprite)
        {
            _global.Obf_LuA<Obf_R.Obf_Ef>("Lua_UT_Helper.ClearImage")?.Obf_HuA(image);
            image.Obf_RuA<Obf_R.Obf_Ef>("RefreshSpriteCallBack")?.Obf_HuA(image, sprite, "");
        }

        private static void CheckDrawn()
        {
            var redraws = new List<KeyValuePair<Action, bool>>();
            for (int i = Drawn.Count - 1; i >= 0; i--)
            {
                Verdict verdict;
                try { verdict = Check(Drawn[i]); }
                catch (Exception e) { Once(e); verdict = Verdict.Drop; }
                if (verdict == Verdict.Keep) continue;
                if (verdict != Verdict.Drop) redraws.Add(new KeyValuePair<Action, bool>(Drawn[i].Redraw, verdict == Verdict.Lost));
                Drawn.RemoveAt(i);
            }
            foreach (var redraw in redraws)
            {
                _lostOnce = redraw.Value;
                try { redraw.Key(); }
                catch (Exception e) { Once(e); }
                finally { _lostOnce = false; }
            }
        }

        /// <summary>Drop a head drawn over since (by us or a load: its id changed) or gone; draw again a head whose choice
        /// changed, whose picture arrived, or whose sprite a late load replaced (once: a second time it is the client's).</summary>
        private static Verdict Check(Entry entry)
        {
            if (!Marked(entry) || LuaPatches.ToLong(entry.Image.Obf_RuA<object>("id")) != entry.LoadId) return Verdict.Drop;
            var image = entry.Image.Obf_RuA<object>("component") as Image;
            if (image == null) return Verdict.Drop;
            if (!_enabled) return Verdict.Redraw;
            var want = Resolve(entry.Pick);
            if (want.Picture != entry.Pick.Picture || want.Npc != entry.Pick.Npc) return Verdict.Redraw;
            if (want.Picture == 0) return Verdict.Keep;
            if (entry.Shown == null) return SpriteOf(want.Picture) != null ? Verdict.Redraw : Verdict.Keep;
            return entry.Retried || image.sprite == entry.Shown ? Verdict.Keep : Verdict.Lost;
        }

        private static Pick Resolve(Pick pick)
        {
            if (pick.Role == 0) return OwnPick(pick.Entry);
            return pick.Role > 0 && Roles.TryGetValue(pick.Role, out var known) ? new Pick(pick.Role, 0, known.Picture, known.Npc) : pick;
        }

        private static bool Marked(Entry entry)
        {
            try { return LuaPatches.ToLong(entry.Image.Obf_RuA<object>(Marker)) == entry.Token; }
            catch (Exception) { return false; }
        }

        // ---- Lua helpers ----

        private static bool IsPlayer(object uuid)
        {
            var unit = First(_global.Obf_LuA<Obf_R.Obf_Ef>("LC_UnitFinder.FindUnit")?.Obf_HuA(uuid)) as Obf_R.Obf_ff;
            long type = LuaPatches.ToLong(unit?.Obf_RuA<object>("m_iUnitTypeEnum"));
            return type != long.MinValue && type == LuaPatches.ToLong(_global.Obf_LuA<object>("enum_UnitType.UT_Player"));
        }

        /// <summary>LC_AssetManagerIns:GetAssetData("SocialOutfitEquipData"), the player's own worn outfits.</summary>
        private static Obf_R.Obf_ff OwnSocial()
        {
            var assets = _global.Obf_RuA<Obf_R.Obf_ff>("LC_AssetManagerIns");
            return First(assets?.Obf_RuA<Obf_R.Obf_Ef>("GetAssetData")?.Obf_HuA(assets, "SocialOutfitEquipData")) as Obf_R.Obf_ff;
        }

        /// <summary>LC_System_PersonalIns:GetRoleInfoData(uuid, enum_GlobalCacheExtentType.Base).m_iSocialData.</summary>
        private static Obf_R.Obf_ff RoleSocial(object uuid)
        {
            var personal = _global.Obf_RuA<Obf_R.Obf_ff>("LC_System_PersonalIns");
            object kind = _global.Obf_LuA<object>("enum_GlobalCacheExtentType.Base");
            var info = First(personal?.Obf_RuA<Obf_R.Obf_Ef>("GetRoleInfoData")?.Obf_HuA(personal, uuid, kind)) as Obf_R.Obf_ff;
            return info?.Obf_RuA<Obf_R.Obf_ff>("m_iSocialData");
        }

        private static long HeadSlot()
        {
            long slot = LuaPatches.ToLong(_global?.Obf_LuA<object>("enum_SocialOutfitType.ChangeToHead"));
            return slot == long.MinValue ? HeadSlotFallback : slot;
        }

        private static long SelfGuid() => Uuid(First(_global?.Obf_RuA<Obf_R.Obf_Ef>("GetSelfGuid")?.Obf_HuA()));

        private static long Uuid(object value) => value is string text
            ? (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) ? parsed : long.MinValue)
            : LuaPatches.ToLong(value);

        private static long Number(Obf_R.Obf_ff table, long key)
        {
            long value = LuaPatches.ToLong(table?.Obf_ruA<long, object>(key));
            return value == long.MinValue ? 0 : value;
        }

        private static Obf_R.Obf_Ef Global(string name) => _global?.Obf_RuA<Obf_R.Obf_Ef>(name);

        private static object First(object[] results) => results != null && results.Length > 0 ? results[0] : null;

        private static bool Truthy(object value) => value != null && !(value is bool b && !b);
    }
}

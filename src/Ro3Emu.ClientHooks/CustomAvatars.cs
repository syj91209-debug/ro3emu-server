using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using HappyEngine.Base;
using NetworkLib;
using UnityEngine;

namespace Ro3Emu.ClientHooks
{
    /// <summary>
    /// Custom avatars in game (fork addition, owner decision 2026-12-21; the protocol is <see cref="AvatarProtocol"/>):
    /// the account's pictures and the role's monster heads as head outfits of their own in the head pickers (owner
    /// decision 2026-12-21: each picture its own item from the second place on, "自定义头像" while there is none, the
    /// monster heads last), and the picture or NPC head a role wears drawn wherever the client draws its head. This half
    /// talks to the server and keeps the pictures; the Lua half (CustomAvatars.Lua.cs) adds the rows and draws them.
    /// <list type="bullet">
    /// <item>Hello (77090 up) once the chat login ran and the Lua hooks are in, repeated a few times until the server's
    /// state (77090 down) arrives: the server ignores it before the role is in the world.</item>
    /// <item>Each state names the role's entries and the one it wears. Once their rows are in, the client asks for its
    /// outfits again (83481 RefreshSocialOutfitReq), so the 5044 that names them meets rows it knows.</item>
    /// <item>Pictures live in &lt;client&gt;/ro3emu/avatars, where the launcher keeps the server's library. One met
    /// without a file is fetched (77092); pictures pushed when someone uploads or wears one (77091) are written there
    /// too.</item>
    /// <item>Messages arrive on the network thread: they are queued and handled in <see cref="Pump"/>, on the main thread
    /// (the Lua state and Unity's API live there). Only "enabled" is set at once.</item>
    /// </list>
    /// </summary>
    internal static partial class CustomAvatars
    {
        private const int HelloTries = 5, HelloWaitFrames = 600;
        private const int MaxFetches = 8, FetchTimeoutFrames = 1800, BusyWaitFrames = 300;
        private const int MaxSprites = 200, MaxPostedPerFrame = 32;

        /// <summary>RefreshSocialOutfitReq (SocialOutfitService.Refresh on the server): an empty message, answered with 5044.</summary>
        private const uint RefreshMsgId = 83481;

        private static volatile bool _enabled;
        private static bool _loggedIn, _stateSeen;
        private static int _helloTries, _helloWait, _ticks, _fetchPausedUntil, _worn;
        private static string _folder;
        private static Sprite _blank;

        private static readonly ConcurrentQueue<Action> Posted = new ConcurrentQueue<Action>();
        private static readonly Dictionary<long, AvatarRole> Roles = [];
        private static readonly List<AvatarEntry> Entries = [];
        private static readonly Dictionary<long, Sprite> Sprites = [];
        private static readonly Queue<long> SpriteOrder = new Queue<long>();
        private static readonly Dictionary<long, int> Fetching = [];
        private static readonly HashSet<long> Missing = [];

        /// <summary>From ServerImAdapter.OnMessage (network thread): true for the avatar messages.</summary>
        internal static bool OnMessage(uint msgId, ReadOnlyMemory<byte> memory)
        {
            switch (msgId)
            {
                case AvatarProtocol.StateMsgId: OnState(memory.ToArray()); return true;
                case AvatarProtocol.PictureMsgId: Post(memory.ToArray(), OnPicture); return true;
                case AvatarProtocol.FetchMsgId: Post(memory.ToArray(), OnFetched); return true;
                case AvatarProtocol.RolesMsgId: Post(memory.ToArray(), OnRoles); return true;
                default: return false;
            }
        }

        /// <summary>IM login (ServerImAdapter.Obf_JkD): the role is in the world, or about to be.</summary>
        internal static void LoggedIn()
        {
            _loggedIn = true;
            _helloTries = _helloWait = 0;
        }

        /// <summary>IM logout or uninit: back to role select or the login screen.</summary>
        internal static void LoggedOut()
        {
            _loggedIn = false;
            ResetConnection();
        }

        /// <summary>A new game connection (ServerImAdapter.AttachHook): its server is asked again. Pictures stay: an id
        /// names its bytes.</summary>
        internal static void ResetConnection()
        {
            _enabled = false;
            _stateSeen = false;
            _helloTries = _helloWait = 0;
            _worn = 0;
            Entries.Clear();
            Roles.Clear();
            Fetching.Clear();
            Missing.Clear();
            Drawn.Clear();
            while (Posted.TryDequeue(out _)) { }
        }

        /// <summary>From ServerImAdapter.Obf_lkD, every frame on the main thread.</summary>
        internal static void Pump()
        {
            _ticks++;
            int n = 0;
            while (n++ < MaxPostedPerFrame && Posted.TryDequeue(out var action))
            {
                try { action(); }
                catch (Exception e) { Once(e); }
            }
            try
            {
                SayHello();
                Tick();
            }
            catch (Exception e) { Once(e); }
        }

        private static void SayHello()
        {
            if (!_loggedIn || _stateSeen || _helloTries >= HelloTries || !Ready()) return;
            if (_helloWait > 0) { _helloWait--; return; }
            if (!Send(AvatarProtocol.StateMsgId, AvatarProtocol.Hello())) return;
            _helloTries++;
            _helloWait = HelloWaitFrames;
        }

        private static void OnState(byte[] body)
        {
            if (!AvatarProtocol.TryReadState(body, out bool enabled, out int outfit, out int worn, out var entries)) return;
            bool on = enabled && outfit == AvatarProtocol.Outfit;
            _enabled = on;
            Posted.Enqueue(() => ApplyState(on, worn, entries));
        }

        /// <summary>The role's entries and the one it wears: their rows first, then 5044 again, which names them.</summary>
        private static void ApplyState(bool on, int worn, List<AvatarEntry> entries)
        {
            if (!_stateSeen) Debug.Log("[Ro3Emu.Avatars] server state: " + (on ? "on, " + entries.Count + " entries" : "off"));
            _stateSeen = true;
            _worn = on ? worn : 0;
            Entries.Clear();
            if (!on)
            {
                Roles.Clear();
                return;
            }
            Entries.AddRange(entries);
            AddEntryRows();
            Send(RefreshMsgId, Array.Empty<byte>());
        }

        private static void OnPicture(byte[] body)
        {
            if (AvatarProtocol.TryReadPicture(body, out long id, out byte[] png)) Arrived(id, png);
        }

        private static void OnFetched(byte[] body)
        {
            if (!AvatarProtocol.TryReadFetchAnswer(body, out byte status, out long id, out byte[] png)) return;
            if (status == AvatarProtocol.FetchOk) { Arrived(id, png); return; }
            Fetching.Remove(id);
            if (status == AvatarProtocol.FetchMissing) Missing.Add(id);
            else _fetchPausedUntil = _ticks + BusyWaitFrames;
        }

        private static void OnRoles(byte[] body)
        {
            if (!AvatarProtocol.TryReadRoles(body, out var roles)) return;
            foreach (var role in roles) Roles[role.Role] = role;
        }

        /// <summary>A picture's bytes: kept on disk for the next start, and drawn now when a head waits for it.</summary>
        private static void Arrived(long id, byte[] png)
        {
            if (id == 0 || AvatarProtocol.Id(png) != id) return;
            bool wanted = Fetching.Remove(id);
            Missing.Remove(id);
            Save(id, png);
            if (wanted) Remember(id, MakeSprite(png));
        }

        /// <summary>The picture's sprite, from memory or the avatar folder; null (and fetched) while the client lacks it.</summary>
        private static Sprite SpriteOf(long id)
        {
            if (Sprites.TryGetValue(id, out var cached) && cached != null) return cached;
            if (Missing.Contains(id)) return null;
            var png = Load(id);
            if (png == null) { Fetch(id); return null; }
            var sprite = MakeSprite(png);
            if (sprite == null) { Missing.Add(id); return null; }
            Remember(id, sprite);
            return sprite;
        }

        private static void Fetch(long id)
        {
            if (Fetching.TryGetValue(id, out int at) && _ticks - at < FetchTimeoutFrames) return;
            if (_ticks < _fetchPausedUntil) return;
            if (Fetching.Count >= MaxFetches)
            {
                foreach (var stale in new List<long>(Fetching.Keys))
                    if (_ticks - Fetching[stale] >= FetchTimeoutFrames) Fetching.Remove(stale);
                if (Fetching.Count >= MaxFetches) return;
            }
            if (Send(AvatarProtocol.FetchMsgId, AvatarProtocol.Fetch(id))) Fetching[id] = _ticks;
        }

        private static void Remember(long id, Sprite sprite)
        {
            if (sprite == null) return;
            Sprites[id] = sprite;
            SpriteOrder.Enqueue(id);
            // Dropped sprites go with Unity's next unused-asset sweep, unless a head still shows them.
            while (Sprites.Count > MaxSprites && SpriteOrder.Count > 0) Sprites.Remove(SpriteOrder.Dequeue());
        }

        private static Sprite MakeSprite(byte[] png)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            if (!ImageConversion.LoadImage(texture, png, true))
            {
                UnityEngine.Object.Destroy(texture);
                return null;
            }
            return Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
        }

        /// <summary>The empty custom head: a role that chose nothing yet, or a picture still on its way.</summary>
        private static Sprite Blank()
        {
            if (_blank != null) return _blank;
            var texture = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            texture.SetPixels32(new Color32[16]);
            texture.Apply(false, true);
            _blank = Sprite.Create(texture, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
            return _blank;
        }

        private static byte[] Load(long id)
        {
            string path = Path.Combine(Folder(), AvatarProtocol.FileName(id));
            try
            {
                if (!File.Exists(path)) return null;
                var png = File.ReadAllBytes(path);
                if (png.Length <= AvatarProtocol.MaxBytes && AvatarProtocol.Id(png) == id) return png;
                File.Delete(path); // not the picture its name says: fetched again
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Once(e); }
            return null;
        }

        /// <summary>Written to a .part file and moved in, as the launcher does, so neither reads half a picture.</summary>
        private static void Save(long id, byte[] png)
        {
            string path = Path.Combine(Folder(), AvatarProtocol.FileName(id));
            try
            {
                if (File.Exists(path)) return;
                Directory.CreateDirectory(Folder());
                File.WriteAllBytes(path + ".part", png);
                File.Move(path + ".part", path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Once(e); }
        }

        /// <summary>&lt;client&gt;/ro3emu/avatars (AvatarLibrary.Folder in the launcher); Application.dataPath is main-thread only.</summary>
        private static string Folder() =>
            _folder ??= Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "ro3emu", "avatars");

        private static void Post(byte[] body, Action<byte[]> handler) => Posted.Enqueue(() => handler(body));

        private static bool Send(uint msgId, byte[] body)
        {
            var network = SingletonMonoBehaviour<NW_CBBNetworkManager>.Instance;
            if (network == null || network.Obf_a == null) return false;
            network.Obf_jBd(msgId, body);
            return true;
        }

        private static readonly HashSet<string> Reported = [];

        private static void Once(Exception e)
        {
            string message = e.GetType().Name + ": " + e.Message;
            if (Reported.Count < 32 && Reported.Add(message)) Debug.LogWarning("[Ro3Emu.Avatars] " + message);
        }
    }
}

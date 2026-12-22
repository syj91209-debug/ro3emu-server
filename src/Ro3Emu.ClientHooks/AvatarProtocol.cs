#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Ro3Emu.ClientHooks
{
    /// <summary>
    /// Custom avatars (fork addition, owner decision 2026-12-21; the original client has no such feature): each account
    /// keeps up to <see cref="Slots"/> pictures it uploaded on the panel, each with a name of its own, and a role wears one
    /// of them, or the head of a monster it has hunted often enough, as a head outfit of its own. The hooks
    /// (CustomAvatars) draw them; the server (Ro3Emu.Server CustomAvatarService) stores and routes them. Shared by both
    /// through a linked source file, so it has no Unity or server dependency.
    /// <list type="bullet">
    /// <item>A picture is a 128x128 PNG (the size of the client's own head icons) of at most <see cref="MaxBytes"/>, holding
    /// only the chunks <see cref="Clean"/> keeps. Its id is the first 8 bytes of its SHA-256, big endian (<see cref="Id"/>);
    /// on disk it is <c>&lt;16 hex digits&gt;.png</c> (<see cref="FileName"/>).</item>
    /// <item>Entries: the head outfits a client offers its own role besides the client's own, one SocialOutfitConfig row
    /// each that the hooks add. A picture slot is <see cref="SlotEntry"/> + slot (1 to <see cref="Slots"/>), a monster
    /// head <see cref="MonsterEntry"/> + NPC id. <see cref="Outfit"/> is always added: the empty "Custom avatar" a role
    /// with no picture is offered, and the head other roles show when they wear one of theirs.</item>
    /// <item><see cref="StateMsgId"/> both ways: up version u8 once the hooks are ready (another version is not answered);
    /// down enabled u8 | <see cref="Outfit"/> u32 LE | worn entry u32 LE (0: none) | count u8 | count x (entry u32 LE |
    /// picture id i64 LE | NPC id i32 LE | name length u8 | name UTF-8, "" for the default). The server sends it again
    /// whenever the role's entries or the one it wears change; once it is applied the hooks ask for 5044 again (83481), so
    /// the client meets the entries' rows before its outfits name them.</item>
    /// <item><see cref="PictureMsgId"/> down: picture id i64 LE | PNG, pushed to every patched client when a picture is
    /// worn or uploaded.</item>
    /// <item><see cref="FetchMsgId"/> up: picture id i64 LE; down: status u8 | picture id i64 LE | PNG (only when Ok), for a
    /// picture the client meets before it has it.</item>
    /// <item><see cref="RolesMsgId"/> down: count u16 LE | count x (<see cref="AvatarRole"/>: role id i64 LE | picture id
    /// i64 LE | NPC id i32 LE), to every patched client when what roles wear changes, so it need not wait for their
    /// RoleAdditionBaseInfo again. Both ids 0: the role wears its own head again.</item>
    /// <item>RoleAdditionBaseInfo.socialOutfitData, to a patched client only: slot 1 is <see cref="Outfit"/> and
    /// <see cref="PictureKey"/> holds the picture id or <see cref="NpcKey"/> the NPC whose head to draw
    /// (NPCConfig._kHeadIcon). The client reads that map by slot type only (LC_DAL_RolePublic.ParseRolePublicBaseInfo copies
    /// it; every reader indexes enum_SocialOutfitType), and an unpatched client gets neither.</item>
    /// </list>
    /// </summary>
    public static class AvatarProtocol
    {
        public const uint StateMsgId = 77090;
        public const uint PictureMsgId = 77091;
        public const uint FetchMsgId = 77092;
        public const uint RolesMsgId = 77093;

        public const byte ProtocolVersion = 2;

        /// <summary>SocialOutfitConfig._iID of the head outfit the hooks always add; the client's own ids run from 99998 to
        /// 600000.</summary>
        public const int Outfit = 990_001;

        /// <summary>Picture slots of one account, and the entry of slot <c>n</c>: <see cref="SlotEntry"/> + n.</summary>
        public const int Slots = 3, SlotEntry = 990_010;

        /// <summary>The entry of a monster's head: this + its NPC id (NPCConfig ids have 8 digits, so it fits an int).</summary>
        public const int MonsterEntry = 1_000_000_000;

        /// <summary>The most entries one state carries, and the longest name in UTF-8 bytes.</summary>
        public const int MaxEntries = 64, MaxNameBytes = 63;

        /// <summary>socialOutfitData keys past the client's slot types (enum_SocialOutfitType, Lua_ChatDefine.lua: 1 to 7).</summary>
        public const int PictureKey = 1001, NpcKey = 1002;

        /// <summary>Width and height of a picture: the client's head icons (headicon_*, temphead_npc_*) are 128x128.</summary>
        public const int Size = 128;

        /// <summary>The largest picture kept: 128x128 RGBA is 64 KB of pixels, and a browser canvas writes noise nearly
        /// uncompressed, so any picture the panel crops fits. A voice clip (77019) is larger.</summary>
        public const int MaxBytes = 96 * 1024;

        public const byte FetchOk = 0, FetchMissing = 1, FetchBusy = 2;

        /// <summary>The most roles one <see cref="RolesMsgId"/> carries.</summary>
        public const int MaxRoles = 4096;

        private const int RoleSize = 8 + 8 + 4;

        private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };

        /// <summary>The chunks a kept picture holds: what decoding needs (palette transparency included), no text or metadata.</summary>
        private static readonly HashSet<string> Kept = new HashSet<string>(StringComparer.Ordinal) { "IHDR", "PLTE", "tRNS", "IDAT", "IEND" };

        // ---- ids

        /// <summary>The picture's id: the first 8 bytes of its SHA-256, big endian. 0 is never an id (<see cref="Clean"/>).</summary>
        public static long Id(byte[] png)
        {
#if NET5_0_OR_GREATER
            byte[] hash = SHA256.HashData(png);
#else
            // The client's mscorlib has no static HashData.
            byte[] hash;
            using (var sha = SHA256.Create()) hash = sha.ComputeHash(png);
#endif
            long id = 0;
            for (int i = 0; i < 8; i++) id = id << 8 | hash[i];
            return id;
        }

        public static string FileName(long id) => ((ulong)id).ToString("x16", CultureInfo.InvariantCulture) + ".png";

        public static bool TryParseFileName(string? name, out long id)
        {
            id = 0;
            if (name == null || name.Length != 20 || !name.EndsWith(".png", StringComparison.Ordinal)) return false;
            // Lower-case hex digits only, read by hand: the client's mscorlib has no span overloads.
            ulong value = 0;
            for (int i = 0; i < 16; i++)
            {
                char c = name[i];
                int digit = c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'f' ? c - 'a' + 10 : -1;
                if (digit < 0) return false;
                value = (value << 4) | (uint)digit;
            }
            id = (long)value;
            return id != 0;
        }

        /// <summary>The slot an entry is (1 to <see cref="Slots"/>), or 0.</summary>
        public static int SlotOf(long entry) => entry > SlotEntry && entry <= SlotEntry + Slots ? (int)(entry - SlotEntry) : 0;

        /// <summary>The NPC whose head an entry is, or 0.</summary>
        public static int NpcOf(long entry) => entry > MonsterEntry && entry <= int.MaxValue ? (int)(entry - MonsterEntry) : 0;

        /// <summary>A head outfit id of custom avatars: <see cref="Outfit"/>, a slot or a monster head.</summary>
        public static bool IsEntry(long id) => id == Outfit || SlotOf(id) != 0 || NpcOf(id) != 0;

        // ---- messages

        public static byte[] Hello() => new[] { ProtocolVersion };

        /// <summary>A hello of this version.</summary>
        public static bool IsHello(byte[]? body) => body != null && body.Length >= 1 && body[0] == ProtocolVersion;

        public static byte[] State(bool enabled, int worn, IReadOnlyList<AvatarEntry> entries)
        {
            int count = Math.Min(entries.Count, MaxEntries);
            var names = new byte[count][];
            int size = 1 + 4 + 4 + 1;
            for (int i = 0; i < count; i++)
            {
                byte[] name = Encoding.UTF8.GetBytes(entries[i].Name ?? "");
                names[i] = name.Length <= MaxNameBytes ? name : Array.Empty<byte>();
                size += 4 + 8 + 4 + 1 + names[i].Length;
            }
            var body = new byte[size];
            body[0] = enabled ? (byte)1 : (byte)0;
            Write32(body, 1, Outfit);
            Write32(body, 5, worn);
            body[9] = (byte)count;
            for (int i = 0, at = 10; i < count; i++)
            {
                Write32(body, at, entries[i].Id);
                Write64(body, at + 4, entries[i].Picture);
                Write32(body, at + 12, entries[i].Npc);
                body[at + 16] = (byte)names[i].Length;
                Buffer.BlockCopy(names[i], 0, body, at + 17, names[i].Length);
                at += 17 + names[i].Length;
            }
            return body;
        }

        public static bool TryReadState(byte[]? body, out bool enabled, out int outfit, out int worn, out List<AvatarEntry> entries)
        {
            enabled = false;
            outfit = worn = 0;
            entries = new List<AvatarEntry>();
            if (body == null || body.Length < 10) return false;
            enabled = body[0] != 0;
            outfit = Read32(body, 1);
            worn = Read32(body, 5);
            int count = body[9], at = 10;
            if (count > MaxEntries) return false;
            for (int i = 0; i < count; i++)
            {
                if (body.Length - at < 17 || body.Length - at - 17 < body[at + 16]) return false;
                string name = Encoding.UTF8.GetString(body, at + 17, body[at + 16]);
                entries.Add(new AvatarEntry(Read32(body, at), Read64(body, at + 4), Read32(body, at + 12), name));
                at += 17 + body[at + 16];
            }
            return at == body.Length;
        }

        public static byte[] Picture(long id, byte[] png)
        {
            var body = new byte[8 + png.Length];
            Write64(body, 0, id);
            Buffer.BlockCopy(png, 0, body, 8, png.Length);
            return body;
        }

        /// <summary>A pushed picture whose bytes are its id's; false for anything else.</summary>
        public static bool TryReadPicture(byte[]? body, out long id, out byte[] png)
        {
            id = 0;
            png = Array.Empty<byte>();
            if (body == null || body.Length <= 8 || body.Length > 8 + MaxBytes) return false;
            id = Read64(body, 0);
            png = new byte[body.Length - 8];
            Buffer.BlockCopy(body, 8, png, 0, png.Length);
            return id != 0 && Id(png) == id;
        }

        public static byte[] Fetch(long id)
        {
            var body = new byte[8];
            Write64(body, 0, id);
            return body;
        }

        public static bool TryReadFetch(byte[]? body, out long id)
        {
            id = body != null && body.Length == 8 ? Read64(body, 0) : 0;
            return id != 0;
        }

        public static byte[] FetchAnswer(byte status, long id, byte[]? png)
        {
            png = status == FetchOk && png != null ? png : Array.Empty<byte>();
            var body = new byte[1 + 8 + png.Length];
            body[0] = status;
            Write64(body, 1, id);
            Buffer.BlockCopy(png, 0, body, 9, png.Length);
            return body;
        }

        /// <summary>A fetch answer; an Ok one only when its bytes are its id's.</summary>
        public static bool TryReadFetchAnswer(byte[]? body, out byte status, out long id, out byte[] png)
        {
            status = FetchMissing;
            id = 0;
            png = Array.Empty<byte>();
            if (body == null || body.Length < 9 || body.Length > 9 + MaxBytes) return false;
            status = body[0];
            id = Read64(body, 1);
            if (status != FetchOk) return body.Length == 9;
            png = new byte[body.Length - 9];
            Buffer.BlockCopy(body, 9, png, 0, png.Length);
            return id != 0 && Id(png) == id;
        }

        public static byte[] Roles(IReadOnlyList<AvatarRole> roles)
        {
            int count = Math.Min(roles.Count, MaxRoles);
            var body = new byte[2 + count * RoleSize];
            body[0] = (byte)count;
            body[1] = (byte)(count >> 8);
            for (int i = 0, at = 2; i < count; i++, at += RoleSize)
            {
                Write64(body, at, roles[i].Role);
                Write64(body, at + 8, roles[i].Picture);
                Write32(body, at + 16, roles[i].Npc);
            }
            return body;
        }

        public static bool TryReadRoles(byte[]? body, out List<AvatarRole> roles)
        {
            roles = new List<AvatarRole>();
            if (body == null || body.Length < 2) return false;
            int count = body[0] | body[1] << 8;
            if (count > MaxRoles || body.Length != 2 + count * RoleSize) return false;
            for (int i = 0, at = 2; i < count; i++, at += RoleSize)
                roles.Add(new AvatarRole(Read64(body, at), Read64(body, at + 8), Read32(body, at + 16)));
            return true;
        }

        // ---- pictures

        /// <summary>
        /// The picture as it is kept: a well-formed 128x128 PNG (every chunk's CRC right, IHDR first, IEND last) of at most
        /// <see cref="MaxBytes"/> with only the chunks decoding needs, so no text, EXIF or other metadata travels on; null
        /// when it is not one. A picture whose id would be 0 is refused too.
        /// </summary>
        public static byte[]? Clean(byte[]? png)
        {
            if (png == null || png.Length < Signature.Length + 12 * 3 || png.Length > MaxBytes * 3) return null;
            for (int i = 0; i < Signature.Length; i++) if (png[i] != Signature[i]) return null;
            var kept = new List<(int Start, int Length)>();
            int at = Signature.Length, idat = 0;
            bool palette = false, plte = false, end = false;
            while (at < png.Length && !end)
            {
                if (png.Length - at < 12) return null;
                long length = (long)png[at] << 24 | (long)png[at + 1] << 16 | (long)png[at + 2] << 8 | png[at + 3];
                if (length > png.Length - at - 12) return null;
                string type = ChunkType(png, at + 4);
                if (type.Length == 0 || ReadCrc(png, at + 8 + (int)length) != Crc(png, at + 4, 4 + (int)length)) return null;
                bool first = kept.Count == 0;
                if (first != (type == "IHDR")) return null;
                if (first && !TryHeader(png, at + 8, (int)length, out palette)) return null;
                if (type == "PLTE") plte = true;
                if (type == "IDAT") idat++;
                end = type == "IEND";
                // An unknown critical chunk (upper-case first letter) cannot be dropped safely: refuse the picture.
                if (!Kept.Contains(type) && (type[0] & 0x20) == 0) return null;
                if (Kept.Contains(type)) kept.Add((at, 12 + (int)length));
                at += 12 + (int)length;
            }
            if (!end || at != png.Length || idat == 0 || palette && !plte) return null;
            int size = Signature.Length;
            foreach (var chunk in kept) size += chunk.Length;
            if (size > MaxBytes) return null;
            var clean = new byte[size];
            Buffer.BlockCopy(Signature, 0, clean, 0, Signature.Length);
            int to = Signature.Length;
            foreach (var chunk in kept)
            {
                Buffer.BlockCopy(png, chunk.Start, clean, to, chunk.Length);
                to += chunk.Length;
            }
            return Id(clean) == 0 ? null : clean;
        }

        /// <summary>IHDR: 128x128, a valid bit depth for its colour type, deflate, adaptive filtering, no or Adam7 interlace.</summary>
        private static bool TryHeader(byte[] png, int at, int length, out bool palette)
        {
            palette = false;
            if (length != 13 || Read32Be(png, at) != Size || Read32Be(png, at + 4) != Size) return false;
            int depth = png[at + 8], colour = png[at + 9];
            bool depthOk = colour switch
            {
                0 => depth is 1 or 2 or 4 or 8 or 16,
                3 => depth is 1 or 2 or 4 or 8,
                2 or 4 or 6 => depth is 8 or 16,
                _ => false,
            };
            palette = colour == 3;
            return depthOk && png[at + 10] == 0 && png[at + 11] == 0 && png[at + 12] <= 1;
        }

        private static string ChunkType(byte[] png, int at)
        {
            var chars = new char[4];
            for (int i = 0; i < 4; i++)
            {
                byte b = png[at + i];
                if (!(b >= 'A' && b <= 'Z' || b >= 'a' && b <= 'z')) return "";
                chars[i] = (char)b;
            }
            return new string(chars);
        }

        private static readonly uint[] CrcTable = BuildCrcTable();

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ c >> 1 : c >> 1;
                table[n] = c;
            }
            return table;
        }

        /// <summary>The PNG chunk CRC (ISO 3309 / ITU-T V.42) over the chunk type and data.</summary>
        private static uint Crc(byte[] data, int at, int length)
        {
            uint c = 0xFFFFFFFFu;
            for (int i = at; i < at + length; i++) c = CrcTable[(c ^ data[i]) & 0xFF] ^ c >> 8;
            return c ^ 0xFFFFFFFFu;
        }

        private static uint ReadCrc(byte[] png, int at) => (uint)png[at] << 24 | (uint)png[at + 1] << 16 | (uint)png[at + 2] << 8 | png[at + 3];

        private static long Read32Be(byte[] b, int at) => (long)b[at] << 24 | (long)b[at + 1] << 16 | (long)b[at + 2] << 8 | b[at + 3];

        private static void Write32(byte[] b, int at, int value)
        {
            for (int i = 0; i < 4; i++) b[at + i] = (byte)(value >> 8 * i);
        }

        private static int Read32(byte[] b, int at) => b[at] | b[at + 1] << 8 | b[at + 2] << 16 | b[at + 3] << 24;

        private static void Write64(byte[] b, int at, long value)
        {
            for (int i = 0; i < 8; i++) b[at + i] = (byte)(value >> 8 * i);
        }

        private static long Read64(byte[] b, int at)
        {
            long value = 0;
            for (int i = 7; i >= 0; i--) value = value << 8 | b[at + i];
            return value;
        }
    }

    /// <summary>One role's custom avatar in <see cref="AvatarProtocol.RolesMsgId"/>: the picture or NPC head it wears, both 0
    /// for its own head.</summary>
    public readonly struct AvatarRole
    {
        public AvatarRole(long role, long picture, int npc)
        {
            Role = role;
            Picture = picture;
            Npc = npc;
        }

        public long Role { get; }
        public long Picture { get; }
        public int Npc { get; }
    }

    /// <summary>One head outfit a client offers its own role (<see cref="AvatarProtocol.StateMsgId"/>): a picture slot
    /// (<see cref="Picture"/>) or a monster's head (<see cref="Npc"/>), and its name ("" for the default).</summary>
    public readonly struct AvatarEntry
    {
        public AvatarEntry(int id, long picture, int npc, string name)
        {
            Id = id;
            Picture = picture;
            Npc = npc;
            Name = name;
        }

        public int Id { get; }
        public long Picture { get; }
        public int Npc { get; }
        public string Name { get; }
    }
}

using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Ro3Emu.Server.Accounts.Persistence;

/// <summary>
/// Custom avatars (docs/systems/custom-avatars.md): a fork addition and owner decisions (2026-12-21), not original
/// behavior. custom_avatar_slot holds each account's picture slots (1 to AvatarProtocol.Slots), each a picture and the
/// name its player gave it; custom_avatar_image keeps a picture's bytes once, keyed by its id (AvatarProtocol.Id), for as
/// long as some slot holds it. custom_avatar_upload counts an account's uploads of the game day. custom_avatar holds what
/// each role wears instead of its own head: a slot of its account or the head of an NPC (a Codex monster, a staff
/// choice); a role without a row wears its own head.
/// </summary>
internal sealed class CustomAvatarSchemaPlan : DbPlan
{
    internal override int Bytes => 1024;
    internal override string Label => "avatar/schema";
    internal override object Execute(SqliteConnection db, SqliteTransaction tx)
    {
        SchemaSql.Execute(db, tx, """
            CREATE TABLE IF NOT EXISTS custom_avatar_image (
                id INTEGER PRIMARY KEY,
                png BLOB NOT NULL,
                created_utc INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS custom_avatar_slot (
                account TEXT NOT NULL,
                slot INTEGER NOT NULL,
                image_id INTEGER NOT NULL,
                name TEXT NOT NULL DEFAULT '',
                updated_utc INTEGER NOT NULL,
                PRIMARY KEY (account, slot));
            CREATE INDEX IF NOT EXISTS custom_avatar_slot_image ON custom_avatar_slot(image_id);
            CREATE TABLE IF NOT EXISTS custom_avatar_upload (
                account TEXT PRIMARY KEY,
                day_utc INTEGER NOT NULL,
                uploads INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS custom_avatar (
                role_id INTEGER PRIMARY KEY,
                account TEXT NOT NULL,
                slot INTEGER NOT NULL DEFAULT 0,
                npc_id INTEGER NOT NULL DEFAULT 0,
                updated_utc INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS custom_avatar_account ON custom_avatar(account, slot);
            """);
        return 1;
    }
}

/// <summary>A picture slot of an account: the picture it holds and its name ("" for the default).</summary>
public sealed record CustomAvatarSlot(string Account, int Slot, long Image, string Name);

/// <summary>What a role wears instead of its own head: <see cref="Slot"/> of its account, or <see cref="Npc"/> an
/// NPCConfig row whose _kHeadIcon to draw; one of them is 0.</summary>
public sealed record CustomAvatarChoice(long RoleId, string Account, int Slot, int Npc);

/// <summary>Every slot and every role's choice, for the service's memory.</summary>
internal sealed record CustomAvatarRows(List<CustomAvatarSlot> Slots, List<CustomAvatarChoice> Choices);

/// <summary>What became of an upload.</summary>
public enum CustomAvatarUploadResult { Stored, Unchanged, OverDailyLimit }

/// <summary>A slot deleted or a picture taken down: whether there was one, and the roles that wore it.</summary>
public sealed record CustomAvatarRemoval(bool Found, List<long> Roles);

/// <summary>Every slot and choice; read at start and after each change.</summary>
internal sealed class CustomAvatarRowsRead : DbReadPlan
{
    internal override int Bytes => 64 * 1024;
    internal override string Label => "avatar/rows";
    internal override object? Execute(SqliteConnection db, SqliteTransaction tx)
    {
        var slots = new List<CustomAvatarSlot>();
        using (var cmd = DbSql.Command(db, tx, "SELECT account, slot, image_id, name FROM custom_avatar_slot ORDER BY account, slot"))
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) slots.Add(new(reader.GetString(0), (int)reader.GetInt64(1), reader.GetInt64(2), reader.GetString(3)));
        var choices = new List<CustomAvatarChoice>();
        using (var cmd = DbSql.Command(db, tx, "SELECT role_id, account, slot, npc_id FROM custom_avatar"))
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) choices.Add(new(reader.GetInt64(0), reader.GetString(1), (int)reader.GetInt64(2), (int)reader.GetInt64(3)));
        return new CustomAvatarRows(slots, choices);
    }
}

/// <summary>One picture's bytes, or null.</summary>
internal sealed class CustomAvatarImageRead(long id) : DbReadPlan
{
    internal override int Bytes => 128 * 1024;
    internal override string Label => "avatar/image";
    internal override object? Execute(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = DbSql.Command(db, tx, "SELECT png FROM custom_avatar_image WHERE id = $id");
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() as byte[];
    }
}

/// <summary>The uploads <c>account</c> made on the game day that starts at <c>dayUtc</c>.</summary>
internal sealed class CustomAvatarUploadsRead(string account, long dayUtc) : DbReadPlan
{
    internal override int Bytes => 256 + Encoding.UTF8.GetByteCount(account);
    internal override string Label => "avatar/uploads";
    internal override object? Execute(SqliteConnection db, SqliteTransaction tx) => CustomAvatarSql.UploadsOn(db, tx, account, dayUtc);
}

/// <summary>
/// Puts a picture into a slot of <c>account</c>, the one it held before going when no other slot holds it; roles wearing
/// the slot wear the new picture. <c>name</c> null keeps the slot's name ("" for a new slot). A picture the slot already
/// holds changes nothing but the name and does not count; otherwise <c>account</c> may upload <c>perDay</c> on the game day that starts
/// at <c>dayUtc</c>.
/// </summary>
internal sealed class CustomAvatarUploadPlan(string account, int slot, long id, byte[] png, string? name, long nowUtc, long dayUtc, int perDay)
    : DbPlan
{
    internal override int Bytes => 512 + png.Length + Encoding.UTF8.GetByteCount(account) + Encoding.UTF8.GetByteCount(name ?? "");
    internal override string Label => "avatar/upload";
    internal override object Execute(SqliteConnection db, SqliteTransaction tx)
    {
        long before = CustomAvatarSql.ImageOf(db, tx, account, slot);
        if (before == id)
        {
            if (name != null) CustomAvatarSql.Rename(db, tx, account, slot, name, nowUtc);
            return CustomAvatarUploadResult.Unchanged;
        }
        if (CustomAvatarSql.UploadsOn(db, tx, account, dayUtc) >= perDay) return CustomAvatarUploadResult.OverDailyLimit;
        using (var image = DbSql.Command(db, tx, "INSERT OR IGNORE INTO custom_avatar_image(id, png, created_utc) VALUES ($id, $png, $now)"))
        {
            image.Parameters.AddWithValue("$id", id);
            image.Parameters.AddWithValue("$png", png);
            image.Parameters.AddWithValue("$now", nowUtc);
            image.ExecuteNonQuery();
        }
        using (var cmd = DbSql.Command(db, tx, """
            INSERT INTO custom_avatar_slot(account, slot, image_id, name, updated_utc) VALUES ($account, $slot, $id, COALESCE($name, ''), $now)
            ON CONFLICT(account, slot) DO UPDATE SET image_id = excluded.image_id, updated_utc = excluded.updated_utc,
              name = COALESCE($name, custom_avatar_slot.name);
            INSERT INTO custom_avatar_upload(account, day_utc, uploads) VALUES ($account, $day, 1)
            ON CONFLICT(account) DO UPDATE SET uploads = CASE WHEN day_utc = $day THEN uploads + 1 ELSE 1 END, day_utc = $day;
            """))
        {
            cmd.Parameters.AddWithValue("$account", account);
            cmd.Parameters.AddWithValue("$slot", slot);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$name", (object?)name ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", nowUtc);
            cmd.Parameters.AddWithValue("$day", dayUtc);
            cmd.ExecuteNonQuery();
        }
        if (before != 0) CustomAvatarSql.Collect(db, tx, before);
        return CustomAvatarUploadResult.Stored;
    }
}

/// <summary>Names a slot of <c>account</c> ("" for the default); false when the slot holds no picture.</summary>
internal sealed class CustomAvatarRenamePlan(string account, int slot, string name, long nowUtc) : DbPlan
{
    internal override int Bytes => 256 + Encoding.UTF8.GetByteCount(account) + Encoding.UTF8.GetByteCount(name);
    internal override string Label => "avatar/rename";
    internal override object Execute(SqliteConnection db, SqliteTransaction tx) => CustomAvatarSql.Rename(db, tx, account, slot, name, nowUtc);
}

/// <summary>Empties a slot of <c>account</c>: roles wearing it wear their own heads again, and its picture goes when no
/// other slot holds it.</summary>
internal sealed class CustomAvatarDeleteSlotPlan(string account, int slot) : DbPlan
{
    internal override int Bytes => 4096 + Encoding.UTF8.GetByteCount(account);
    internal override string Label => "avatar/delete";
    internal override object Execute(SqliteConnection db, SqliteTransaction tx)
    {
        long image = CustomAvatarSql.ImageOf(db, tx, account, slot);
        if (image == 0) return new CustomAvatarRemoval(false, []);
        var roles = new List<long>();
        using (var wearing = DbSql.Command(db, tx, "SELECT role_id FROM custom_avatar WHERE account = $account AND slot = $slot ORDER BY role_id"))
        {
            wearing.Parameters.AddWithValue("$account", account);
            wearing.Parameters.AddWithValue("$slot", slot);
            using var reader = wearing.ExecuteReader();
            while (reader.Read()) roles.Add(reader.GetInt64(0));
        }
        using (var cmd = DbSql.Command(db, tx, """
            DELETE FROM custom_avatar WHERE account = $account AND slot = $slot;
            DELETE FROM custom_avatar_slot WHERE account = $account AND slot = $slot;
            """))
        {
            cmd.Parameters.AddWithValue("$account", account);
            cmd.Parameters.AddWithValue("$slot", slot);
            cmd.ExecuteNonQuery();
        }
        CustomAvatarSql.Collect(db, tx, image);
        return new CustomAvatarRemoval(true, roles);
    }
}

/// <summary>
/// What a role of <c>account</c> wears: a slot of the account (false when it holds no picture, nothing written), an NPC's
/// head, or its own head (both 0). A staff choice names the <c>admin</c> and is audited in the same transaction
/// (<c>target</c> the role, AdminAudit.Character).
/// </summary>
internal sealed class CustomAvatarWearPlan(long roleId, string account, int slot, int npcId, long nowUtc, string? admin = null,
    string? target = null) : DbPlan
{
    internal override int Bytes => 256 + Encoding.UTF8.GetByteCount(account) + Encoding.UTF8.GetByteCount(admin ?? "")
        + Encoding.UTF8.GetByteCount(target ?? "");
    internal override string Label => "avatar/wear";
    internal override object Execute(SqliteConnection db, SqliteTransaction tx)
    {
        if (slot != 0 && CustomAvatarSql.ImageOf(db, tx, account, slot) == 0) return false;
        using (var cmd = DbSql.Command(db, tx, slot == 0 && npcId == 0
            ? "DELETE FROM custom_avatar WHERE role_id = $role"
            : """
              INSERT INTO custom_avatar(role_id, account, slot, npc_id, updated_utc) VALUES ($role, $account, $slot, $npc, $now)
              ON CONFLICT(role_id) DO UPDATE SET account = excluded.account, slot = excluded.slot, npc_id = excluded.npc_id,
                updated_utc = excluded.updated_utc
              """))
        {
            cmd.Parameters.AddWithValue("$role", roleId);
            cmd.Parameters.AddWithValue("$account", account);
            cmd.Parameters.AddWithValue("$slot", slot);
            cmd.Parameters.AddWithValue("$npc", npcId);
            cmd.Parameters.AddWithValue("$now", nowUtc);
            cmd.ExecuteNonQuery();
        }
        if (admin != null)
            AdminAudit.Insert(db, tx, nowUtc, admin, AdminAudit.AvatarStaff, target ?? "", "npc " + npcId.ToString(CultureInfo.InvariantCulture));
        return true;
    }
}

/// <summary>Staff take a picture down: every slot holding it is emptied, every role wearing one of them wears its own head
/// again, and the picture leaves the library, audited in the same transaction.</summary>
internal sealed class CustomAvatarTakeDownPlan(long imageId, string admin, long nowUtc) : DbPlan
{
    internal override int Bytes => 4096 + Encoding.UTF8.GetByteCount(admin);
    internal override string Label => "avatar/take-down";
    internal override object Execute(SqliteConnection db, SqliteTransaction tx)
    {
        var roles = new List<long>();
        using (var wearing = DbSql.Command(db, tx, """
            SELECT c.role_id FROM custom_avatar c JOIN custom_avatar_slot s ON s.account = c.account AND s.slot = c.slot
            WHERE s.image_id = $id ORDER BY c.role_id
            """))
        {
            wearing.Parameters.AddWithValue("$id", imageId);
            using var reader = wearing.ExecuteReader();
            while (reader.Read()) roles.Add(reader.GetInt64(0));
        }
        using var cmd = DbSql.Command(db, tx, """
            DELETE FROM custom_avatar WHERE EXISTS(SELECT 1 FROM custom_avatar_slot s
              WHERE s.account = custom_avatar.account AND s.slot = custom_avatar.slot AND s.image_id = $id);
            DELETE FROM custom_avatar_slot WHERE image_id = $id;
            DELETE FROM custom_avatar_image WHERE id = $id;
            """);
        cmd.Parameters.AddWithValue("$id", imageId);
        bool found = cmd.ExecuteNonQuery() > 0;
        AdminAudit.Insert(db, tx, nowUtc, admin, AdminAudit.AvatarTakeDown, "avatar:" + ((ulong)imageId).ToString("x16", CultureInfo.InvariantCulture),
            roles.Count.ToString(CultureInfo.InvariantCulture) + " role(s)");
        return new CustomAvatarRemoval(found, roles);
    }
}

/// <summary>Statements the avatar plans share.</summary>
internal static class CustomAvatarSql
{
    /// <summary>The picture a slot of <paramref name="account"/> holds, or 0.</summary>
    internal static long ImageOf(SqliteConnection db, SqliteTransaction tx, string account, int slot)
    {
        using var cmd = DbSql.Command(db, tx, "SELECT image_id FROM custom_avatar_slot WHERE account = $account AND slot = $slot");
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$slot", slot);
        return cmd.ExecuteScalar() is long image ? image : 0;
    }

    /// <summary>Names a slot; false when it holds no picture.</summary>
    internal static bool Rename(SqliteConnection db, SqliteTransaction tx, string account, int slot, string name, long nowUtc)
    {
        using var cmd = DbSql.Command(db, tx, "UPDATE custom_avatar_slot SET name = $name, updated_utc = $now WHERE account = $account AND slot = $slot");
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$slot", slot);
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$now", nowUtc);
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>The uploads <paramref name="account"/> made on the game day that starts at <paramref name="dayUtc"/>.</summary>
    internal static int UploadsOn(SqliteConnection db, SqliteTransaction tx, string account, long dayUtc)
    {
        using var cmd = DbSql.Command(db, tx, "SELECT uploads FROM custom_avatar_upload WHERE account = $account AND day_utc = $day");
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$day", dayUtc);
        return cmd.ExecuteScalar() is long uploads ? (int)uploads : 0;
    }

    /// <summary>Removes a picture no slot holds any more.</summary>
    internal static void Collect(SqliteConnection db, SqliteTransaction tx, long image)
    {
        using var cmd = DbSql.Command(db, tx, """
            DELETE FROM custom_avatar_image WHERE id = $id AND NOT EXISTS(SELECT 1 FROM custom_avatar_slot WHERE image_id = $id)
            """);
        cmd.Parameters.AddWithValue("$id", image);
        cmd.ExecuteNonQuery();
    }
}

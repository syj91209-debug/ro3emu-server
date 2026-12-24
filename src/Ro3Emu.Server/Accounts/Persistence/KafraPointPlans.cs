using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Ro3Emu.Server.Accounts.Persistence;

/// <summary>
/// Kafra Points (docs/systems/kafra-points.md), the account's own shop currency: a fork addition and owner decision
/// (2026-12-19), not original behavior; the client knows nothing of it. kafra_wallet holds one balance per account and
/// the last game day its daily points were credited up to; kafra_ledger holds every change, keyed by a source key that
/// makes each change happen once. The balance never goes below zero (the CHECK, and the change plan refuses first).
/// </summary>
internal sealed class KafraPointsSchemaPlan : DbPlan
{
    internal override int Bytes => 512;
    internal override string Label => "kafra/schema";
    internal override object Execute(SqliteConnection db, SqliteTransaction tx)
    {
        SchemaSql.Execute(db, tx, """
            CREATE TABLE IF NOT EXISTS kafra_wallet (
                account TEXT NOT NULL PRIMARY KEY,
                balance INTEGER NOT NULL DEFAULT 0 CHECK(balance >= 0),
                stipend_day INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS kafra_ledger (
                entry_id INTEGER PRIMARY KEY AUTOINCREMENT,
                account TEXT NOT NULL,
                delta INTEGER NOT NULL,
                balance INTEGER NOT NULL CHECK(balance >= 0),
                kind TEXT NOT NULL,
                source_key TEXT NOT NULL UNIQUE,
                role_id INTEGER NOT NULL DEFAULT 0,
                note TEXT,
                actor TEXT,
                created_utc INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS kafra_ledger_account ON kafra_ledger(account, entry_id);
            """);
        return 1;
    }
}

/// <summary>
/// An account's wallet as stored, or a wallet not created yet (<see cref="Exists"/> false), with the account's
/// created_utc (null when there is no such account).
/// </summary>
public sealed record KafraWalletState(bool Exists, long Balance, long StipendDay, string? AccountCreatedUtc)
{
    /// <summary>
    /// The daily points owed up to game day <paramref name="today"/>, <paramref name="stipend"/> a day: from the day
    /// after <see cref="StipendDay"/> (a wallet not created yet has none) but never from before
    /// <paramref name="startDay"/>, so a wallet written while Kafra Points were off is owed nothing for the days before
    /// StipendFrom.
    /// </summary>
    public long Owed(long today, long startDay, long stipend)
    {
        if (stipend <= 0) return 0;
        long from = Exists ? Math.Max(StipendDay + 1, startDay) : startDay;
        return today >= from ? (today - from + 1) * stipend : 0;
    }

    internal static KafraWalletState Read(SqliteConnection db, SqliteTransaction? tx, string account)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT (SELECT created_utc FROM account WHERE name = $account),
                w.balance, w.stipend_day
            FROM (SELECT 1) LEFT JOIN kafra_wallet w ON w.account = $account
            """;
        cmd.Parameters.AddWithValue("$account", account);
        using var reader = cmd.ExecuteReader();
        reader.Read();
        string? created = reader.IsDBNull(0) ? null : reader.GetString(0);
        return reader.IsDBNull(1) ? new(false, 0, 0, created) : new(true, reader.GetInt64(1), reader.GetInt64(2), created);
    }
}

/// <summary>One kafra_ledger row. <see cref="Note"/> of a Stipend row is the number of days it credits.</summary>
public sealed record KafraLedgerEntry(long Id, long Delta, long Balance, string Kind, long RoleId, string? Note, string? Actor,
    long CreatedUtc);

/// <summary>Reads an account's wallet, uncached: the panel and the AI operator change it besides the shop.</summary>
internal sealed class KafraWalletRead(string account) : DbReadPlan
{
    internal override int Bytes => 128 + Encoding.UTF8.GetByteCount(account);
    internal override string Label => "kafra/wallet";
    internal override object? Execute(SqliteConnection db, SqliteTransaction tx) => KafraWalletState.Read(db, tx, account);
}

/// <summary>An account's latest ledger rows, newest first.</summary>
internal sealed class KafraLedgerRead(string account, int limit) : DbReadPlan
{
    internal override int Bytes => 128 + Encoding.UTF8.GetByteCount(account) + limit * 128;
    internal override string Label => "kafra/ledger";
    internal override object? Execute(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = DbSql.Command(db, tx, """
            SELECT entry_id, delta, balance, kind, role_id, note, actor, created_utc FROM kafra_ledger
            WHERE account = $account ORDER BY entry_id DESC LIMIT $limit
            """);
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$limit", limit);
        using var reader = cmd.ExecuteReader();
        var rows = new List<KafraLedgerEntry>();
        while (reader.Read())
            rows.Add(new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetString(3), reader.GetInt64(4),
                reader.IsDBNull(5) ? null : reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetInt64(7)));
        return rows;
    }
}

/// <summary>Whether kafra_ledger has a row under <c>key</c>.</summary>
internal sealed class KafraKeySeenRead(string key) : DbReadPlan
{
    internal override int Bytes => 64 + Encoding.UTF8.GetByteCount(key);
    internal override string Label => "kafra/key-seen";
    internal override object? Execute(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = DbSql.Command(db, tx, "SELECT 1 FROM kafra_ledger WHERE source_key = $key");
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() != null;
    }
}

/// <summary>The keys of an account's kafra_ledger rows that start with <c>prefix</c>, oldest first.</summary>
internal sealed class KafraKeysRead(string account, string prefix) : DbReadPlan
{
    internal override int Bytes => 2048 + Encoding.UTF8.GetByteCount(account) + Encoding.UTF8.GetByteCount(prefix);
    internal override string Label => "kafra/keys";
    internal override object? Execute(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = DbSql.Command(db, tx, """
            SELECT source_key FROM kafra_ledger
            WHERE account = $account AND substr(source_key, 1, length($prefix)) = $prefix ORDER BY entry_id
            """);
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$prefix", prefix);
        using var reader = cmd.ExecuteReader();
        var keys = new List<string>();
        while (reader.Read()) keys.Add(reader.GetString(0));
        return keys;
    }
}

/// <summary>The accounts with no kafra_ledger row under their own key (<c>prefix</c> followed by the account name), by name.</summary>
internal sealed class KafraKeyMissingRead(string prefix) : DbReadPlan
{
    internal override int Bytes => 4096 + Encoding.UTF8.GetByteCount(prefix);
    internal override string Label => "kafra/key-missing";
    internal override object? Execute(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = DbSql.Command(db, tx, """
            SELECT a.name FROM account a
            WHERE NOT EXISTS (SELECT 1 FROM kafra_ledger l WHERE l.source_key = $prefix || a.name)
            ORDER BY a.name
            """);
        cmd.Parameters.AddWithValue("$prefix", prefix);
        using var reader = cmd.ExecuteReader();
        var names = new List<string>();
        while (reader.Read()) names.Add(reader.GetString(0));
        return names;
    }
}

/// <summary>
/// Credits the daily points owed up to game day <c>today</c> (<see cref="KafraWalletState.Owed"/>), creating the wallet
/// when there is none, then applies <c>delta</c> once under <c>sourceKey</c>. A delta of 0 only credits. A source key
/// already in the ledger applies nothing again. A delta the balance cannot pay throws
/// <see cref="KafraPointsShortException"/>, which rolls back the whole transaction (in a purchase, the goods too).
/// With <c>audit</c>, an applied change also writes its admin_audit row (a panel grant, by <c>actor</c>).
/// The result is [balance after, 1 when the delta was applied now].
/// </summary>
internal sealed class KafraPointsChangePlan(string account, long today, long startDay, long stipend, long delta, string kind,
    string sourceKey, long roleId, string? note, string? actor, long nowUtc, bool audit) : DbPlan
{
    internal const string Stipend = "stipend";

    internal override int Bytes => 256 + Encoding.UTF8.GetByteCount(account) * 2 + Encoding.UTF8.GetByteCount(sourceKey)
        + Encoding.UTF8.GetByteCount(note ?? "") + Encoding.UTF8.GetByteCount(actor ?? "");
    internal override string Label => "kafra/change";
    internal override object Execute(SqliteConnection db, SqliteTransaction tx)
    {
        long balance = Accrue(db, tx);
        if (delta == 0) return new long[] { balance, 0 };
        using (var seen = DbSql.Command(db, tx, "SELECT 1 FROM kafra_ledger WHERE source_key = $key"))
        {
            seen.Parameters.AddWithValue("$key", sourceKey);
            if (seen.ExecuteScalar() != null) return new long[] { balance, 0 };
        }
        if (balance + delta < 0) throw new KafraPointsShortException(balance);
        balance += delta;
        SetBalance(db, tx, balance, today, create: false);
        Record(db, tx, delta, balance, kind, sourceKey, note);
        if (audit && actor != null)
            AdminAudit.Insert(db, tx, nowUtc, actor, AdminAudit.KafraPoints, account,
                delta.ToString("+#;-#", CultureInfo.InvariantCulture) + (note == null ? "" : ": " + note));
        return new long[] { balance, 1 };
    }

    private long Accrue(SqliteConnection db, SqliteTransaction tx)
    {
        var wallet = KafraWalletState.Read(db, tx, account);
        long owed = wallet.Owed(today, startDay, stipend);
        long balance = wallet.Balance + owed;
        // A wallet made before its start day counts from the day before it, so no day before the start is owed.
        if (!wallet.Exists) SetBalance(db, tx, balance, Math.Max(today, startDay - 1), create: true);
        else if (wallet.StipendDay < today) SetBalance(db, tx, balance, today, create: false);
        if (owed > 0)
        {
            long days = owed / stipend;
            Record(db, tx, owed, balance, Stipend, $"kafra/stipend/{account}/{today}", days.ToString(CultureInfo.InvariantCulture));
        }
        return balance;
    }

    /// <summary>Sets the balance, and moves the stipend day forward to <paramref name="day"/> (never back).</summary>
    private void SetBalance(SqliteConnection db, SqliteTransaction tx, long balance, long day, bool create)
    {
        using var cmd = DbSql.Command(db, tx, create
            ? "INSERT INTO kafra_wallet(account, balance, stipend_day) VALUES($account, $balance, $day)"
            : "UPDATE kafra_wallet SET balance = $balance, stipend_day = max(stipend_day, $day) WHERE account = $account");
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$balance", balance);
        cmd.Parameters.AddWithValue("$day", day);
        cmd.ExecuteNonQuery();
    }

    private void Record(SqliteConnection db, SqliteTransaction tx, long change, long balance, string entryKind, string key, string? text)
    {
        using var cmd = DbSql.Command(db, tx, """
            INSERT INTO kafra_ledger(account, delta, balance, kind, source_key, role_id, note, actor, created_utc)
            VALUES($account, $delta, $balance, $kind, $key, $role, $note, $actor, $now)
            """);
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$delta", change);
        cmd.Parameters.AddWithValue("$balance", balance);
        cmd.Parameters.AddWithValue("$kind", entryKind);
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$role", entryKind == Stipend ? 0 : roleId);
        cmd.Parameters.AddWithValue("$note", (object?)text ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$actor", entryKind == Stipend ? DBNull.Value : (object?)actor ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", nowUtc);
        cmd.ExecuteNonQuery();
    }
}

/// <summary>A change the balance could not pay, refused inside its transaction; <see cref="Held"/> is the balance then.</summary>
public sealed class KafraPointsShortException(long held) : Exception($"Not enough Kafra Points ({held} held).")
{
    public long Held { get; } = held;
}

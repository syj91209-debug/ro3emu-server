using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Ro3Emu.Server.Accounts.Persistence;

/// <summary>
/// The website's daily check-in (docs/systems/kafra-points.md, KafraCheckInService): a fork addition and owner decision
/// (2026-12-21), not original behavior. kafra_checkin holds each account's check-in value in ten-thousandths of a point
/// and the last game day it checked in; kafra_checkin_log every check-in and reset; kafra_checkin_key the realm's secret
/// that each account's floating range for a day is derived from, made once with the table.
/// </summary>
internal sealed class KafraCheckInSchemaPlan : DbPlan
{
    internal override int Bytes => 512;
    internal override string Label => "kafra/checkin-schema";
    internal override object Execute(SqliteConnection db, SqliteTransaction tx)
    {
        SchemaSql.Execute(db, tx, """
            CREATE TABLE IF NOT EXISTS kafra_checkin (
                account TEXT NOT NULL PRIMARY KEY,
                value INTEGER NOT NULL CHECK(value >= 0),
                last_day INTEGER NOT NULL DEFAULT 0,
                resets INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS kafra_checkin_log (
                entry_id INTEGER PRIMARY KEY AUTOINCREMENT,
                account TEXT NOT NULL,
                day INTEGER NOT NULL,
                kind TEXT NOT NULL,
                points INTEGER NOT NULL,
                value_before INTEGER NOT NULL,
                change_bp INTEGER NOT NULL,
                value_after INTEGER NOT NULL,
                range_x INTEGER NOT NULL,
                created_utc INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS kafra_checkin_log_account ON kafra_checkin_log(account, entry_id);
            CREATE TABLE IF NOT EXISTS kafra_checkin_key (
                id INTEGER NOT NULL PRIMARY KEY CHECK(id = 1),
                secret BLOB NOT NULL);
            """);
        using var cmd = DbSql.Command(db, tx, "INSERT OR IGNORE INTO kafra_checkin_key(id, secret) VALUES(1, $secret)");
        cmd.Parameters.AddWithValue("$secret", RandomNumberGenerator.GetBytes(32));
        cmd.ExecuteNonQuery();
        return 1;
    }
}

/// <summary>An account's check-in row as stored (<see cref="Value"/> in ten-thousandths of a point); null when it has none.</summary>
public sealed record KafraCheckInRow(long Value, long LastDay, long Resets)
{
    internal static KafraCheckInRow? Read(SqliteConnection db, SqliteTransaction tx, string account)
    {
        using var cmd = DbSql.Command(db, tx, "SELECT value, last_day, resets FROM kafra_checkin WHERE account = $account");
        cmd.Parameters.AddWithValue("$account", account);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2)) : null;
    }
}

/// <summary>One kafra_checkin_log row: a check-in (<see cref="Kind"/> stable or float, <see cref="Points"/> paid) or a
/// reset (<see cref="Points"/> the cost, negative). The values are in ten-thousandths of a point.</summary>
public sealed record KafraCheckInEntry(long Day, string Kind, long Points, long ValueBefore, int ChangeBasisPoints, long ValueAfter,
    int RangeX, long CreatedUtc);

/// <summary>An account's check-in row (null: none yet) and its latest log rows, newest first.</summary>
public sealed record KafraCheckInHistory(KafraCheckInRow? Row, IReadOnlyList<KafraCheckInEntry> Log);

/// <summary>An account's check-in row and its log rows from game day <c>sinceDay</c>, newest first (at most <c>limit</c>).</summary>
internal sealed class KafraCheckInRead(string account, long sinceDay, int limit) : DbReadPlan
{
    internal override int Bytes => 256 + Encoding.UTF8.GetByteCount(account) + limit * 96;
    internal override string Label => "kafra/checkin";
    internal override object? Execute(SqliteConnection db, SqliteTransaction tx)
    {
        var row = KafraCheckInRow.Read(db, tx, account);
        using var cmd = DbSql.Command(db, tx, """
            SELECT day, kind, points, value_before, change_bp, value_after, range_x, created_utc FROM kafra_checkin_log
            WHERE account = $account AND day >= $since ORDER BY entry_id DESC LIMIT $limit
            """);
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$since", sinceDay);
        cmd.Parameters.AddWithValue("$limit", limit);
        using var reader = cmd.ExecuteReader();
        var log = new List<KafraCheckInEntry>();
        while (reader.Read())
            log.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt32(4),
                reader.GetInt64(5), reader.GetInt32(6), reader.GetInt64(7)));
        return new KafraCheckInHistory(row, log);
    }
}

/// <summary>The realm's check-in secret (made by <see cref="KafraCheckInSchemaPlan"/>).</summary>
internal sealed class KafraCheckInKeyRead : DbReadPlan
{
    internal override int Bytes => 128;
    internal override string Label => "kafra/checkin-key";
    internal override object? Execute(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = DbSql.Command(db, tx, "SELECT secret FROM kafra_checkin_key WHERE id = 1");
        return cmd.ExecuteScalar() as byte[] ?? throw new InvalidOperationException("kafra_checkin_key has no secret.");
    }
}

/// <summary>How a check-in or a reset ended inside its transaction.</summary>
public enum KafraCheckInStatus { Done, AlreadyToday, NotBelowBase, NotEnough, Closed, NotEligible, UnknownAccount }

/// <summary>A check-in's or a reset's outcome: the points paid (a reset: the cost, negative), the value before and after
/// (ten-thousandths of a point), the change drawn and the balance after it.</summary>
public sealed record KafraCheckInOutcome(KafraCheckInStatus Status, long Points, long ValueBefore, long ValueAfter, int ChangeBasisPoints,
    long Balance);

/// <summary>
/// One account's check-in for game day <c>day</c>, all in one transaction: pays the value rounded down (the wallet's
/// change plan, under the day's ledger key, crediting the daily points owed first), then moves the value by
/// <c>changeBp</c> hundredths of a percent, rounded down to a ten-thousandth and kept from 0 to <c>capUnits</c>, and logs
/// it. An account that checked in today already changes nothing. An account with no row starts at <c>baseUnits</c>.
/// </summary>
internal sealed class KafraCheckInPlan(string account, long day, string mode, int changeBp, int rangeX, long baseUnits, long capUnits,
    long stipendUntil, long startDay, long stipend, long nowUtc) : DbPlan
{
    /// <summary>The ledger kinds of a check-in and of a reset.</summary>
    internal const string Kind = "checkin", ResetKind = "checkin-reset";

    /// <summary>Ten-thousandths of a point per point: the value keeps four decimals.</summary>
    internal const long Scale = 10_000;

    internal override int Bytes => 256 + Encoding.UTF8.GetByteCount(account) * 3 + mode.Length;
    internal override string Label => "kafra/checkin";
    internal override object Execute(SqliteConnection db, SqliteTransaction tx)
    {
        var row = KafraCheckInRow.Read(db, tx, account);
        long before = row?.Value ?? baseUnits;
        if (row != null && row.LastDay >= day) return new KafraCheckInOutcome(KafraCheckInStatus.AlreadyToday, 0, before, before, 0, -1);
        long paid = before / Scale, after = Next(before, changeBp, capUnits);
        using (var cmd = DbSql.Command(db, tx, """
            INSERT INTO kafra_checkin(account, value, last_day) VALUES($account, $value, $day)
            ON CONFLICT(account) DO UPDATE SET value = $value, last_day = $day
            """))
        {
            cmd.Parameters.AddWithValue("$account", account);
            cmd.Parameters.AddWithValue("$value", after);
            cmd.Parameters.AddWithValue("$day", day);
            cmd.ExecuteNonQuery();
        }
        Log(db, tx, account, day, mode, paid, before, changeBp, after, rangeX, nowUtc);
        var credit = new KafraPointsChangePlan(account, stipendUntil, startDay, stipend, paid, Kind,
            string.Create(CultureInfo.InvariantCulture, $"kafra/checkin/{account}/{day}"), 0, mode, null, nowUtc, false);
        long balance = ((long[])credit.Execute(db, tx))[0];
        return new KafraCheckInOutcome(KafraCheckInStatus.Done, paid, before, after, changeBp, balance);
    }

    /// <summary><paramref name="value"/> moved by <paramref name="basisPoints"/> hundredths of a percent, rounded down to a
    /// ten-thousandth, never below 0 nor above <paramref name="capUnits"/> (0: KafraCheckInOptions.Ceiling's).</summary>
    internal static long Next(long value, int basisPoints, long capUnits)
    {
        Int128 moved = (Int128)value * (Scale + basisPoints) / Scale;
        long cap = capUnits > 0 ? capUnits : KafraCheckInOptions.Ceiling * Scale;
        return moved <= 0 ? 0 : moved >= cap ? cap : (long)moved;
    }

    internal static void Log(SqliteConnection db, SqliteTransaction tx, string account, long day, string kind, long points, long before,
        int changeBp, long after, int rangeX, long nowUtc)
    {
        using var cmd = DbSql.Command(db, tx, """
            INSERT INTO kafra_checkin_log(account, day, kind, points, value_before, change_bp, value_after, range_x, created_utc)
            VALUES($account, $day, $kind, $points, $before, $change, $after, $range, $now)
            """);
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$day", day);
        cmd.Parameters.AddWithValue("$kind", kind);
        cmd.Parameters.AddWithValue("$points", points);
        cmd.Parameters.AddWithValue("$before", before);
        cmd.Parameters.AddWithValue("$change", changeBp);
        cmd.Parameters.AddWithValue("$after", after);
        cmd.Parameters.AddWithValue("$range", rangeX);
        cmd.Parameters.AddWithValue("$now", nowUtc);
        cmd.ExecuteNonQuery();
    }
}

/// <summary>
/// Sets an account's check-in value below <c>baseUnits</c> back to it for <c>cost</c> points, in one transaction: the
/// wallet's change plan takes the cost under the account's next reset key (refusing, and so rolling back the whole reset,
/// when the balance cannot pay), then the value is set and the reset logged. A value at or above the base changes nothing.
/// </summary>
internal sealed class KafraCheckInResetPlan(string account, long day, long baseUnits, long cost, long stipendUntil, long startDay,
    long stipend, long nowUtc) : DbPlan
{
    internal override int Bytes => 256 + Encoding.UTF8.GetByteCount(account) * 3;
    internal override string Label => "kafra/checkin-reset";
    internal override object Execute(SqliteConnection db, SqliteTransaction tx)
    {
        var row = KafraCheckInRow.Read(db, tx, account);
        if (row == null || row.Value >= baseUnits)
        {
            long value = row?.Value ?? baseUnits;
            return new KafraCheckInOutcome(KafraCheckInStatus.NotBelowBase, 0, value, value, 0, -1);
        }
        var charge = new KafraPointsChangePlan(account, stipendUntil, startDay, stipend, -cost, KafraCheckInPlan.ResetKind,
            string.Create(CultureInfo.InvariantCulture, $"kafra/checkin-reset/{account}/{row.Resets + 1}"), 0, null, null, nowUtc, false);
        long balance = ((long[])charge.Execute(db, tx))[0];
        using (var cmd = DbSql.Command(db, tx, "UPDATE kafra_checkin SET value = $value, resets = resets + 1 WHERE account = $account"))
        {
            cmd.Parameters.AddWithValue("$account", account);
            cmd.Parameters.AddWithValue("$value", baseUnits);
            cmd.ExecuteNonQuery();
        }
        KafraCheckInPlan.Log(db, tx, account, day, "reset", -cost, row.Value, 0, baseUnits, 0, nowUtc);
        return new KafraCheckInOutcome(KafraCheckInStatus.Done, -cost, row.Value, baseUnits, 0, balance);
    }
}

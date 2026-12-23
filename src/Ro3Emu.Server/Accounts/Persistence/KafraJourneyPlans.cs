using System.Text;
using Microsoft.Data.Sqlite;

namespace Ro3Emu.Server.Accounts.Persistence;

/// <summary>
/// The website's looping top-up event 卡普拉环游之旅 (docs/systems/kafra-journey.md, KafraJourneyService): a fork addition and
/// owner decision (2026-12-23), not original behavior. kafra_topup holds the base crystals of every top-up paid in Kafra
/// Points under the ledger key of its debit, whether or not the event is on; kafra_journey how many stations each account
/// has claimed, its tickets and its blessing; kafra_journey_log every station claimed.
/// </summary>
internal sealed class KafraJourneySchemaPlan : DbPlan
{
    internal override int Bytes => 512;
    internal override string Label => "kafra/journey-schema";
    internal override object Execute(SqliteConnection db, SqliteTransaction tx)
    {
        SchemaSql.Execute(db, tx, """
            CREATE TABLE IF NOT EXISTS kafra_topup (
                source_key TEXT NOT NULL PRIMARY KEY,
                account TEXT NOT NULL,
                crystals INTEGER NOT NULL CHECK(crystals > 0),
                created_utc INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS kafra_topup_account ON kafra_topup(account);
            CREATE TABLE IF NOT EXISTS kafra_journey (
                account TEXT NOT NULL PRIMARY KEY,
                claimed INTEGER NOT NULL CHECK(claimed >= 0),
                tickets INTEGER NOT NULL DEFAULT 0 CHECK(tickets >= 0),
                blessed_until INTEGER NOT NULL DEFAULT 0,
                last_blessed_trip INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS kafra_journey_log (
                account TEXT NOT NULL,
                place INTEGER NOT NULL,
                trip INTEGER NOT NULL,
                station INTEGER NOT NULL,
                role_id INTEGER NOT NULL,
                blessed INTEGER NOT NULL,
                won INTEGER NOT NULL,
                goods TEXT NOT NULL,
                extra TEXT NOT NULL,
                tickets INTEGER NOT NULL,
                created_utc INTEGER NOT NULL,
                PRIMARY KEY (account, place));
            """);
        return 1;
    }
}

/// <summary>Records the base crystals of one top-up under the ledger key of its debit, once; joins the purchase's
/// transaction, or (KafraTopUps) adds a purchase made before the table.</summary>
internal sealed class KafraTopUpPlan(string sourceKey, string account, long crystals, long createdUtc) : DbPlan
{
    internal override int Bytes => 128 + Encoding.UTF8.GetByteCount(sourceKey) + Encoding.UTF8.GetByteCount(account);
    internal override string Label => "kafra/topup";
    internal override object Execute(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = DbSql.Command(db, tx, """
            INSERT OR IGNORE INTO kafra_topup(source_key, account, crystals, created_utc) VALUES($key, $account, $crystals, $now)
            """);
        cmd.Parameters.AddWithValue("$key", sourceKey);
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$crystals", crystals);
        cmd.Parameters.AddWithValue("$now", createdUtc);
        return cmd.ExecuteNonQuery();
    }
}

/// <summary>A purchase in kafra_ledger that kafra_topup has no row for; <see cref="Cost"/> is what it took.</summary>
public sealed record KafraUncountedPurchase(string SourceKey, string Account, long Cost, string Note, long CreatedUtc);

/// <summary>Every purchase kafra_topup has no row for, oldest first: the top-ups of before the table, and every order of
/// something else (a pass, a pack).</summary>
internal sealed class KafraUncountedPurchasesRead(string kind) : DbReadPlan
{
    internal override int Bytes => 65_536;
    internal override string Label => "kafra/topup-uncounted";
    internal override object? Execute(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = DbSql.Command(db, tx, """
            SELECT l.source_key, l.account, -l.delta, COALESCE(l.note, ''), l.created_utc FROM kafra_ledger l
            WHERE l.kind = $kind AND NOT EXISTS (SELECT 1 FROM kafra_topup t WHERE t.source_key = l.source_key)
            ORDER BY l.entry_id
            """);
        cmd.Parameters.AddWithValue("$kind", kind);
        using var reader = cmd.ExecuteReader();
        var rows = new List<KafraUncountedPurchase>();
        while (reader.Read())
            rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3), reader.GetInt64(4)));
        return rows;
    }
}

/// <summary>
/// Where an account stands. <see cref="Claimed"/> counts the stations claimed over all trips, so it is also the place of
/// the next one; the places below <see cref="BlessedUntil"/> are blessed; <see cref="LastBlessedTrip"/> is the last trip
/// (from 1) that won or used a blessing, 0 when none has.
/// </summary>
public sealed record KafraJourneyState(long Claimed, long Tickets, long BlessedUntil, long LastBlessedTrip)
{
    internal static KafraJourneyState Read(SqliteConnection db, SqliteTransaction tx, string account)
    {
        using var cmd = DbSql.Command(db, tx,
            "SELECT claimed, tickets, blessed_until, last_blessed_trip FROM kafra_journey WHERE account = $account");
        cmd.Parameters.AddWithValue("$account", account);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3)) : new(0, 0, 0, 0);
    }

    internal static long Crystals(SqliteConnection db, SqliteTransaction tx, string account)
    {
        using var cmd = DbSql.Command(db, tx, "SELECT COALESCE(SUM(crystals), 0) FROM kafra_topup WHERE account = $account");
        cmd.Parameters.AddWithValue("$account", account);
        return (long)cmd.ExecuteScalar()!;
    }
}

/// <summary>One station claimed: its place, trip and station (both from 1), whether it was blessed, whether it won the
/// blessing, and its goods and extra goods as "item:count;…".</summary>
public sealed record KafraJourneyStop(long Place, long Trip, int Station, long RoleId, bool Blessed, bool Won, string Goods, string Extra,
    int Tickets, long CreatedUtc);

/// <summary>An account's base top-up crystals, where it stands, and the latest stations it claimed, newest first.</summary>
public sealed record KafraJourneyRecord(long Crystals, KafraJourneyState State, IReadOnlyList<KafraJourneyStop> Log);

/// <summary>Reads an account's <see cref="KafraJourneyRecord"/> with at most <c>limit</c> stations.</summary>
internal sealed class KafraJourneyRead(string account, int limit) : DbReadPlan
{
    internal override int Bytes => 256 + Encoding.UTF8.GetByteCount(account) + limit * 192;
    internal override string Label => "kafra/journey";
    internal override object? Execute(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = DbSql.Command(db, tx, """
            SELECT place, trip, station, role_id, blessed, won, goods, extra, tickets, created_utc FROM kafra_journey_log
            WHERE account = $account ORDER BY place DESC LIMIT $limit
            """);
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$limit", limit);
        using var reader = cmd.ExecuteReader();
        var log = new List<KafraJourneyStop>();
        while (reader.Read())
            log.Add(new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt32(2), reader.GetInt64(3), reader.GetBoolean(4),
                reader.GetBoolean(5), reader.GetString(6), reader.GetString(7), reader.GetInt32(8), reader.GetInt64(9)));
        return new KafraJourneyRecord(KafraJourneyState.Crystals(db, tx, account), KafraJourneyState.Read(db, tx, account), log);
    }
}

/// <summary>
/// One station claimed, in the transaction of the mail with its goods: the account must still stand at the stop's place and
/// have <c>needed</c> base crystals, or <see cref="KafraJourneyMovedException"/> rolls back the mail too. Then the account
/// stands as <c>after</c> and the stop is logged.
/// </summary>
internal sealed class KafraJourneyClaimPlan(string account, KafraJourneyStop stop, KafraJourneyState after, long needed) : DbPlan
{
    internal override int Bytes => 384 + Encoding.UTF8.GetByteCount(account) * 2 + stop.Goods.Length + stop.Extra.Length;
    internal override string Label => "kafra/journey-claim";
    internal override object Execute(SqliteConnection db, SqliteTransaction tx)
    {
        if (KafraJourneyState.Read(db, tx, account).Claimed != stop.Place || KafraJourneyState.Crystals(db, tx, account) < needed)
            throw new KafraJourneyMovedException(account, stop.Place);
        using (var cmd = DbSql.Command(db, tx, """
            INSERT INTO kafra_journey(account, claimed, tickets, blessed_until, last_blessed_trip)
            VALUES($account, $claimed, $tickets, $until, $last)
            ON CONFLICT(account) DO UPDATE SET claimed = $claimed, tickets = tickets + $tickets, blessed_until = $until, last_blessed_trip = $last
            """))
        {
            cmd.Parameters.AddWithValue("$account", account);
            cmd.Parameters.AddWithValue("$claimed", after.Claimed);
            cmd.Parameters.AddWithValue("$tickets", stop.Tickets); // added, not set: something may spend them meanwhile
            cmd.Parameters.AddWithValue("$until", after.BlessedUntil);
            cmd.Parameters.AddWithValue("$last", after.LastBlessedTrip);
            cmd.ExecuteNonQuery();
        }
        Log(db, tx);
        return 1;
    }

    private void Log(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = DbSql.Command(db, tx, """
            INSERT INTO kafra_journey_log(account, place, trip, station, role_id, blessed, won, goods, extra, tickets, created_utc)
            VALUES($account, $place, $trip, $station, $role, $blessed, $won, $goods, $extra, $tickets, $now)
            """);
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$place", stop.Place);
        cmd.Parameters.AddWithValue("$trip", stop.Trip);
        cmd.Parameters.AddWithValue("$station", stop.Station);
        cmd.Parameters.AddWithValue("$role", stop.RoleId);
        cmd.Parameters.AddWithValue("$blessed", stop.Blessed);
        cmd.Parameters.AddWithValue("$won", stop.Won);
        cmd.Parameters.AddWithValue("$goods", stop.Goods);
        cmd.Parameters.AddWithValue("$extra", stop.Extra);
        cmd.Parameters.AddWithValue("$tickets", stop.Tickets);
        cmd.Parameters.AddWithValue("$now", stop.CreatedUtc);
        cmd.ExecuteNonQuery();
    }
}

/// <summary>A claim whose place the account has left already, or whose crystals it lacks, refused inside its transaction.</summary>
public sealed class KafraJourneyMovedException(string account, long place)
    : Exception($"The journey of {account} does not stand at place {place} with its crystals.");

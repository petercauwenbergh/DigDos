using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DigDoss;

public sealed record UploadPlan(Guid Id, string User, string Article, string NewHash, string? OldHash, string? Archive, string State, PhotoFileFormat Format = PhotoFileFormat.Png)
{
    public string Name => Article + Format.Extension();
}

public sealed record AuditRow(string Time, string User, string Article, string NewName, string Archive, string Result, string Reason, string UploadId);

public sealed class Audit(Settings settings)
{
    private readonly object gate = new();
    private bool initialized;

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(settings.Data, "audit.db"),
            DefaultTimeout = 10
        }.ToString());
        try
        {
            connection.Open();
            lock (gate)
            {
                if (!initialized)
                {
                    using var schema = Command(connection, """
                        PRAGMA journal_mode=WAL;
                        CREATE TABLE IF NOT EXISTS uploads (
                            id TEXT PRIMARY KEY, user TEXT NOT NULL, article TEXT NOT NULL,
                            new_hash TEXT NOT NULL, old_hash TEXT, archive TEXT, state TEXT NOT NULL,
                            format INTEGER NOT NULL DEFAULT 0
                        );
                        CREATE UNIQUE INDEX IF NOT EXISTS ix_pending ON uploads(article) WHERE state = 'pending';
                        CREATE TABLE IF NOT EXISTS audit (
                            seq INTEGER PRIMARY KEY, week TEXT NOT NULL, time TEXT NOT NULL, user TEXT NOT NULL,
                            article TEXT NOT NULL, new_name TEXT, archive TEXT, result TEXT NOT NULL, reason TEXT NOT NULL, id TEXT NOT NULL
                        );
                        CREATE INDEX IF NOT EXISTS ix_audit_week ON audit(week, seq);
                        CREATE TABLE IF NOT EXISTS mail (week TEXT PRIMARY KEY, sent TEXT NOT NULL);
                        """);
                    schema.ExecuteNonQuery();
                    using var check = Command(connection, "SELECT count(*) FROM pragma_table_info('uploads') WHERE name='format'");
                    if ((long)check.ExecuteScalar()! == 0)
                    {
                        using var migration = Command(connection, "ALTER TABLE uploads ADD COLUMN format INTEGER NOT NULL DEFAULT 0");
                        migration.ExecuteNonQuery();
                    }
                    initialized = true;
                }
            }
            using var sync = Command(connection, "PRAGMA synchronous=FULL");
            sync.ExecuteNonQuery();
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, params (string Key, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (key, value) in parameters) command.Parameters.AddWithValue("$" + key, value ?? DBNull.Value);
        return command;
    }

    private static IReadOnlyList<UploadPlan> Plans(SqliteConnection db, string where, params (string, object?)[] args)
    {
        using var cmd = Command(db, "SELECT id,user,article,new_hash,old_hash,archive,state,format FROM uploads " + where, args);
        using var reader = cmd.ExecuteReader();
        var rows = new List<UploadPlan>();
        while (reader.Read())
            rows.Add(new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetString(6), (PhotoFileFormat)reader.GetInt32(7)));
        return rows;
    }

    public UploadPlan? Get(Guid id)
    {
        using var db = Open();
        return Plans(db, "WHERE id=$id", ("id", id.ToString("N"))).SingleOrDefault();
    }

    public IReadOnlyList<UploadPlan> Pending()
    {
        using var db = Open();
        return Plans(db, "WHERE state='pending'");
    }

    public UploadPlan? Pending(string article)
    {
        using var db = Open();
        return Plans(db, "WHERE state='pending' AND article=$article", ("article", article)).SingleOrDefault();
    }

    public bool Start(UploadPlan plan)
    {
        using var db = Open();
        using var command = Command(db, """
            INSERT INTO uploads (id,user,article,new_hash,old_hash,archive,state,format)
            VALUES ($id,$user,$article,$new,$old,$archive,'pending',$format)
            ON CONFLICT DO NOTHING
            """, ("id", plan.Id.ToString("N")), ("user", plan.User), ("article", plan.Article),
            ("new", plan.NewHash), ("old", plan.OldHash), ("archive", plan.Archive), ("format", (int)plan.Format));
        return command.ExecuteNonQuery() == 1;
    }

    public void Finish(UploadPlan plan, string state, string reason)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var update = Command(db, """
            UPDATE uploads SET state=$state WHERE id=$id AND state='pending'
            """, ("id", plan.Id.ToString("N")), ("state", state));
        update.Transaction = transaction;
        if (update.ExecuteNonQuery() != 1) throw new InvalidOperationException("Uploadjournal bevat geen lopende verwerking.");
        Insert(db, transaction, plan.Id, plan.User, plan.Article, plan.Name, plan.Archive,
            state == "saved" ? "Geslaagd" : "Mislukt", reason);
        transaction.Commit();
    }

    public bool ResetRolledBack(UploadPlan plan, string user, string article)
    {
        using var db = Open();
        using var command = Command(db, """
            DELETE FROM uploads WHERE id=$id AND user=$user AND article=$article AND state='rolledback'
            """, ("id", plan.Id.ToString("N")), ("user", user), ("article", article));
        return command.ExecuteNonQuery() == 1;
    }

    public void Record(Guid id, string user, string article, string result, string reason, string? newName = null, string? archive = null)
    {
        using var db = Open();
        Insert(db, null, id, user, article, newName, archive, result, reason);
    }

    private static void Insert(SqliteConnection db, SqliteTransaction? transaction, Guid id, string user, string article,
        string? newName, string? archive, string result, string reason)
    {
        var now = DateTimeOffset.UtcNow;
        using var cmd = Command(db, "INSERT INTO audit (week,time,user,article,new_name,archive,result,reason,id) VALUES ($week,$time,$user,$article,$name,$archive,$result,$reason,$id)",
            ("week", BelgianTime.Week(now)), ("time", BelgianTime.Local(now).ToString("O", CultureInfo.InvariantCulture)),
            ("user", user), ("article", article), ("name", newName), ("archive", archive), ("result", result),
            ("reason", reason), ("id", id.ToString("N")));
        cmd.Transaction = transaction;
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<AuditRow> Week(string week)
    {
        using var db = Open();
        using var cmd = Command(db, "SELECT time,user,article,coalesce(new_name,''),coalesce(archive,''),result,reason,id FROM audit WHERE week=$week ORDER BY seq", ("week", week));
        using var reader = cmd.ExecuteReader();
        var rows = new List<AuditRow>();
        while (reader.Read())
            rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                reader.GetString(5), reader.GetString(6), reader.GetString(7)));
        return rows;
    }

    public static string Csv(IReadOnlyList<AuditRow> rows)
    {
        static string Escape(string value) => "\"" +
            (value.Length > 0 && "=+-@\t\r".Contains(value[0]) ? "'" : "") + value.Replace("\"", "\"\"") + "\"";
        var output = new StringBuilder("Tijdstip;Gebruiker;Artikel;Bestand;Archief;Resultaat;Reden;Upload-ID\r\n");
        foreach (var row in rows)
            output.AppendJoin(';', new[] { row.Time, row.User, row.Article, row.NewName, row.Archive, row.Result, row.Reason, row.UploadId }.Select(Escape)).Append("\r\n");
        return "\uFEFF" + output;
    }

    public bool Sent(string week)
    {
        using var db = Open();
        using var cmd = Command(db, "SELECT 1 FROM mail WHERE week=$week", ("week", week));
        return cmd.ExecuteScalar() is not null;
    }

    public void MarkSent(string week)
    {
        using var db = Open();
        using var cmd = Command(db, "INSERT INTO mail VALUES ($week,$sent)", ("week", week), ("sent", DateTimeOffset.UtcNow.ToString("O")));
        cmd.ExecuteNonQuery();
    }
}

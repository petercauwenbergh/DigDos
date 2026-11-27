using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;

namespace DigDoss;

public enum AccountRole { Reader, Photo, Administrator }
public sealed record LocalAccount(string Name, AccountRole Role, bool Enabled, string Stamp);

public sealed class AccountException(string message) : Exception(message);

public sealed class LocalAccounts(Settings settings, IHostEnvironment environment)
{
    public const string Prefix = "local:";
    public const string StampClaim = "digdoss:account-stamp";
    public const string DemoPassword = "lokaal";
    private readonly PasswordHasher<string> hasher = new();
    private readonly object gate = new();
    private bool initialized;

    private SqliteConnection Open()
    {
        var path = Path.Combine(settings.Data, "users.db");
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        try
        {
            db.Open();
            lock (gate)
            {
                if (initialized) return db;
                using var schema = db.CreateCommand();
                schema.CommandText = """
                    CREATE TABLE IF NOT EXISTS accounts (
                        name TEXT PRIMARY KEY COLLATE NOCASE,
                        password TEXT NOT NULL,
                        role INTEGER NOT NULL,
                        enabled INTEGER NOT NULL,
                        stamp TEXT NOT NULL
                    );
                    """;
                schema.ExecuteNonQuery();
                if (environment.IsDevelopment())
                {
                    using var count = db.CreateCommand();
                    count.CommandText = "SELECT COUNT(*) FROM accounts";
                    if ((long)count.ExecuteScalar()! == 0)
                    {
                        using var tx = db.BeginTransaction();
                        Insert(db, tx, "admin", DemoPassword, AccountRole.Administrator);
                        Insert(db, tx, "foto", DemoPassword, AccountRole.Photo);
                        Insert(db, tx, "lezer", DemoPassword, AccountRole.Reader);
                        tx.Commit();
                    }
                }
                initialized = true;
            }
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    public IReadOnlyList<LocalAccount> List()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT name,role,enabled,stamp FROM accounts ORDER BY name";
        using var rows = cmd.ExecuteReader();
        var accounts = new List<LocalAccount>();
        while (rows.Read()) accounts.Add(Read(rows));
        return accounts;
    }

    public LocalAccount? Find(string name) => Lookup(name)?.Account;

    public LocalAccount? Verify(string name, string password)
    {
        var row = Lookup(name);
        if (row is not { } found || !found.Account.Enabled ||
            hasher.VerifyHashedPassword(found.Account.Name, found.Hash, password) == PasswordVerificationResult.Failed)
            return null;
        return found.Account;
    }

    private (LocalAccount Account, string Hash)? Lookup(string name)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT name,role,enabled,stamp,password FROM accounts WHERE name=$name";
        cmd.Parameters.AddWithValue("$name", name);
        using var rows = cmd.ExecuteReader();
        return rows.Read() ? (Read(rows), rows.GetString(4)) : null;
    }

    private static LocalAccount Read(SqliteDataReader row) =>
        new(row.GetString(0), (AccountRole)row.GetInt32(1), row.GetBoolean(2), row.GetString(3));

    public void Create(string name, string password, AccountRole role)
    {
        name = Normalize(name);
        if (string.IsNullOrWhiteSpace(password)) throw new AccountException("Vul een wachtwoord in.");
        Validate(password, role);
        using var db = Open();
        try { Insert(db, null, name, password, role); }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new AccountException("Die gebruikersnaam bestaat al.");
        }
    }

    private void Insert(SqliteConnection db, SqliteTransaction? tx, string name, string password, AccountRole role)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO accounts VALUES ($name,$password,$role,1,$stamp)";
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$password", hasher.HashPassword(name, password));
        cmd.Parameters.AddWithValue("$role", (int)role);
        cmd.Parameters.AddWithValue("$stamp", Guid.NewGuid().ToString("N"));
        cmd.ExecuteNonQuery();
    }

    public void Update(string name, string? password, AccountRole role, bool enabled, string actor)
    {
        name = Normalize(name);
        Validate(password, role);
        if (actor == Prefix + name && (!enabled || role != AccountRole.Administrator))
            throw new AccountException("Laat je eigen beheeraccount actief met de rol Beheerder.");

        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: false);
        if (actor.StartsWith(Prefix, StringComparison.Ordinal))
        {
            using var check = db.CreateCommand();
            check.Transaction = transaction;
            check.CommandText = "SELECT 1 FROM accounts WHERE name=$actor AND enabled=1 AND role=$admin";
            check.Parameters.AddWithValue("$actor", actor[Prefix.Length..]);
            check.Parameters.AddWithValue("$admin", (int)AccountRole.Administrator);
            if (check.ExecuteScalar() is null) throw new AccountException("Je beheerrechten zijn gewijzigd.");
        }
        using var cmd = db.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            UPDATE accounts SET password=coalesce($password,password), role=$role, enabled=$enabled, stamp=$stamp
            WHERE name=$name
            """;
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$role", (int)role);
        cmd.Parameters.AddWithValue("$enabled", enabled);
        cmd.Parameters.AddWithValue("$stamp", Guid.NewGuid().ToString("N"));
        cmd.Parameters.AddWithValue("$password", password is null ? DBNull.Value : hasher.HashPassword(name, password));
        if (cmd.ExecuteNonQuery() != 1) throw new AccountException("Gebruiker niet gevonden.");
        transaction.Commit();
    }

    private static string Normalize(string name)
    {
        name = name.Trim().ToLowerInvariant();
        if (!Regex.IsMatch(name, @"\A[a-z0-9._-]{1,64}\z"))
            throw new AccountException("Gebruik voor de gebruikersnaam maximaal 64 letters, cijfers, punten, streepjes of underscores.");
        return name;
    }

    private static void Validate(string? password, AccountRole role)
    {
        if (!Enum.IsDefined(role)) throw new AccountException("Kies een geldige rol.");
        if (password is not null && (password.Length is < 12 or > 256 || string.IsNullOrWhiteSpace(password)))
            throw new AccountException("Kies een wachtwoord van 12 tot 256 tekens.");
    }
}

public sealed class LocalPhotoRights(LocalAccounts accounts, IPhotoRights upstream, IHostEnvironment environment) : IPhotoRights
{
    public Task<PhotoRight> Check(string user, Product product, CancellationToken ct)
    {
        if (!user.StartsWith(LocalAccounts.Prefix, StringComparison.Ordinal)) return upstream.Check(user, product, ct);
        if (accounts.Find(user[LocalAccounts.Prefix.Length..]) is not { Enabled: true, Role: AccountRole.Photo } account)
            return Task.FromResult(PhotoRight.Denied);
        return upstream.Check(environment.IsDevelopment() ? "foto" : account.Name + "@local.digdoss", product, ct);
    }
}

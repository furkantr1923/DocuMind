using DocuMind.Core.Common;
using Microsoft.Data.Sqlite;

namespace DocuMind.Core.Data;

/// <summary>
/// Opens the local SQLite file and brings its schema up to date. Each migration runs in a transaction and the
/// version is kept in PRAGMA user_version. A file that is not a valid database is set aside, never deleted.
/// </summary>
public sealed class Database
{
    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE settings  (key TEXT PRIMARY KEY, value TEXT NOT NULL);
        CREATE TABLE recents   (path TEXT PRIMARY KEY COLLATE NOCASE, opened_at INTEGER NOT NULL);
        CREATE TABLE favorites (path TEXT PRIMARY KEY COLLATE NOCASE, is_folder INTEGER NOT NULL, added_at INTEGER NOT NULL);
        """,
        """
        CREATE INDEX ix_recents_opened ON recents(opened_at DESC);
        """
    ];

    public static int LatestVersion => Migrations.Length;

    private readonly string _connectionString;

    public Database(string path)
    {
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        try
        {
            Migrate();
        }
        catch (SqliteException e) when (e.SqliteErrorCode is 26 or 11) // not a database / corrupt
        {
            var backup = SafePaths.Unique(path + ".bozuk");
            File.Move(path, backup);
            Log.Warn($"Ayar veritabanı okunamadı; {Path.GetFileName(backup)} olarak ayrıldı ve yenisi oluşturuldu.", e);
            Migrate();
        }
    }

    public int Version
    {
        get
        {
            using var c = Open();
            return ReadVersion(c);
        }
    }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        return c;
    }

    public void Execute(string sql, params (string Name, object Value)[] args)
    {
        using var c = Open();
        using var cmd = Command(c, sql, args);
        cmd.ExecuteNonQuery();
    }

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object Value)[] args)
    {
        using var c = Open();
        using var cmd = Command(c, sql, args);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    private void Migrate()
    {
        using var c = Open();
        var version = ReadVersion(c);
        if (version > Migrations.Length)
            throw new DocuMindException("Ayar veritabanı DocuMind'ın daha yeni bir sürümüyle oluşturulmuş.");
        for (; version < Migrations.Length; version++)
        {
            using var tx = c.BeginTransaction();
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = Migrations[version] + $"PRAGMA user_version = {version + 1};";
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
    }

    private static int ReadVersion(SqliteConnection c)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static SqliteCommand Command(SqliteConnection c, string sql, (string Name, object Value)[] args)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return cmd;
    }
}

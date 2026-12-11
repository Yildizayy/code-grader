using System.Globalization;
using System.IO;
using System.Reflection;
using Microsoft.Data.Sqlite;

namespace ProgLab.Data;

/// <summary>
/// SQLite bağlantı fabrikası (Kişi 1).
/// - Her bağlantı açılışında PRAGMA foreign_keys=ON, journal_mode=WAL ve busy_timeout ayarlanır.
/// - İlk kullanımda veritabanı dosyası, tablolar (Schema.sql) ve örnek veriler otomatik oluşturulur.
/// - Çoklu yazma güvenliği: tüm repository metotları <see cref="SyncRoot"/> üzerinde lock alır,
///   yani süreç içinde aynı anda tek veritabanı işlemi yürür (öğrenci gönderimleri sıraya girer).
/// </summary>
public static class DbConnectionFactory
{
    /// <summary>Tüm repository'lerin paylaştığı kilit nesnesi.</summary>
    public static readonly object SyncRoot = new();

    private static bool _initialized;

    /// <summary>Veritabanı dosyası: %LocalAppData%\ProgLab\proglab.db (yeniden derlemede silinmez, repoya girmez).</summary>
    public static string DatabasePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProgLab", "proglab.db");

    /// <summary>Açık bir bağlantı döndürür. Kullanan taraf <c>using</c> ile kapatmalıdır.</summary>
    public static SqliteConnection Open()
    {
        EnsureInitialized();
        return OpenRaw();
    }

    /// <summary>DB yoksa oluşturur, tabloları kurar, boşsa örnek veriyi ekler. Tekrar çağrılması zararsızdır.</summary>
    public static void EnsureInitialized()
    {
        lock (SyncRoot)
        {
            if (_initialized) return;

            var dir = Path.GetDirectoryName(DatabasePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            using var conn = OpenRaw();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = ReadSchema();
                cmd.ExecuteNonQuery();
            }
            EnsureSchemaColumns(conn);
            SeedData.Run(conn);
            _initialized = true;
        }
    }

    private static void EnsureSchemaColumns(SqliteConnection conn)
    {
        EnsureColumnExists(conn, "Users", "Email", "TEXT NULL");
        EnsureColumnExists(conn, "Exams", "EndTime", "TEXT NULL");
        EnsureColumnExists(conn, "Exams", "IsPublished", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumnExists(conn, "Exams", "IsStarted", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumnExists(conn, "Exams", "IsInstructorStarted", "INTEGER NOT NULL DEFAULT 0");
    }

    private static void EnsureColumnExists(SqliteConnection conn, string table, string column, string definition)
    {
        var existingCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"PRAGMA table_info({table});";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                existingCols.Add(reader.GetString(1));
            }
        }

        if (!existingCols.Contains(column))
        {
            using var alterCmd = conn.CreateCommand();
            alterCmd.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
            alterCmd.ExecuteNonQuery();
        }
    }

    private static SqliteConnection OpenRaw()
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString());
        conn.Open();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 5000;";
        cmd.ExecuteNonQuery();
        return conn;
    }

    /// <summary>Schema.sql, derleme sırasında exe içine gömülür (csproj: EmbeddedResource).</summary>
    private static string ReadSchema()
    {
        var asm = Assembly.GetExecutingAssembly();
        var name = asm.GetManifestResourceNames().First(n => n.EndsWith("Schema.sql", StringComparison.OrdinalIgnoreCase));
        using var stream = asm.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    // ---- Tarih yardımcıları: SQLite'ta ISO 8601 metin ("2026-11-10T10:00:00") ----
    public static string ToDb(DateTime value) => value.ToString("s", CultureInfo.InvariantCulture);
    public static DateTime FromDb(string value) => DateTime.Parse(value, CultureInfo.InvariantCulture);
}

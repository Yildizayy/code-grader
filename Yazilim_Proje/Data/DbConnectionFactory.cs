using System.Globalization;
using System.IO;
using System.Reflection;
using Microsoft.Data.Sqlite;

namespace ProgLab.Data;

/// <summary>
/// SQLite bağlantı yönetimi ve ilk kurulum yardımcısı.
/// Her bağlantıda foreign key kısıtlarını, WAL modunu ve kilit bekleme süresini etkinleştirir;
/// tüm repository işlemleri <see cref="SyncRoot"/> kilidi altında sırayla çalıştırılır.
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
            UpgradeLegacyData(conn);
            SeedData.Run(conn);
            OwnerScope.AssignOrphans(conn);
            _initialized = true;
        }
    }

    private static void EnsureSchemaColumns(SqliteConnection conn)
    {
        EnsureColumnExists(conn, "Users", "Email", "TEXT NULL");
        EnsureColumnExists(conn, "Users", "IsAdmin", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumnExists(conn, "Questions", "ProvideStarterCode", "INTEGER NOT NULL DEFAULT 1");

        // Soru havuzu eklenmeden önce yazılmış sorular bir kez havuza alınır (yeni eğitmenler boş bankayla başlamasın)
        if (EnsureColumnExists(conn, "Questions", "IsShared", "INTEGER NOT NULL DEFAULT 0"))
        {
            using var share = conn.CreateCommand();
            share.CommandText = "UPDATE Questions SET IsShared = 1";
            share.ExecuteNonQuery();
        }
        EnsureColumnExists(conn, "Exams", "ExamDate", "TEXT NULL");
        EnsureColumnExists(conn, "Exams", "EndTime", "TEXT NULL");
        EnsureColumnExists(conn, "Exams", "IsPublished", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumnExists(conn, "Exams", "IsStarted", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumnExists(conn, "Exams", "IsInstructorStarted", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumnExists(conn, "Exams", "AutoSubmitOnTimeout", "INTEGER NOT NULL DEFAULT 1");
        EnsureColumnExists(conn, "Exams", "AutoEvaluateOnSubmit", "INTEGER NOT NULL DEFAULT 1");
        EnsureColumnExists(conn, "Exams", "WeightTests", "REAL NOT NULL DEFAULT 0.70");
        EnsureColumnExists(conn, "Exams", "WeightTime", "REAL NOT NULL DEFAULT 0.20");
        EnsureColumnExists(conn, "Exams", "WeightSpace", "REAL NOT NULL DEFAULT 0.10");
        EnsureColumnExists(conn, "ExamQuestions", "Points", "REAL NOT NULL DEFAULT 10");
        EnsureColumnExists(conn, "Submissions", "IsEvaluated", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumnExists(conn, "Answers", "FallbackAnswerKey", "TEXT NOT NULL DEFAULT ''");
        EnsureColumnExists(conn, "Answers", "ManualScore", "REAL NULL");
        EnsureColumnExists(conn, "Answers", "InstructorNote", "TEXT NOT NULL DEFAULT ''");
        EnsureColumnExists(conn, "CodeResults", "PeakMemory", "INTEGER NULL");
        EnsureColumnExists(conn, "CodeResults", "RunTimeMs", "INTEGER NULL");
    }

    /// <summary>Eski sürümlerden kalan kayıtları yeni alanlara taşır. Tekrar çalışması zararsızdır.</summary>
    private static void UpgradeLegacyData(SqliteConnection conn)
    {
        // Tarihi kaydedilmemiş eski sınavlar her gün "bugün" sayılmasın: tarih önce ilk gönderimden,
        // yoksa sınavın oluşturulma / yayınlanma logundan bulunur
        Sql.Exec(conn, null,
            "UPDATE Exams SET ExamDate = COALESCE(" +
            "(SELECT substr(MIN(s.SubmittedAt), 1, 10) FROM Submissions s WHERE s.ExamId = Exams.Id), " +
            "(SELECT substr(MAX(l.Time), 1, 10) FROM Logs l WHERE l.Action LIKE 'Sınav%' AND instr(l.Detail, '[ID: ' || Exams.Id || ']') = 1)) " +
            "WHERE ExamDate IS NULL AND IsPublished = 1");
    }

    /// <summary>Sütun yoksa ekler; eklendiyse true döner.</summary>
    private static bool EnsureColumnExists(SqliteConnection conn, string table, string column, string definition)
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

        if (existingCols.Contains(column))
            return false;

        using var alterCmd = conn.CreateCommand();
        alterCmd.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
        alterCmd.ExecuteNonQuery();
        return true;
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

    // SQLite tarih alanları ISO 8601 metin biçiminde ("2026-11-10T10:00:00") saklanır
    public static string ToDb(DateTime value) => value.ToString("s", CultureInfo.InvariantCulture);
    public static DateTime FromDb(string value) => DateTime.Parse(value, CultureInfo.InvariantCulture);
}

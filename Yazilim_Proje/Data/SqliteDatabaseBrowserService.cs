using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using Microsoft.Data.Sqlite;

namespace ProgLab.Data;

public sealed class DatabaseTableInfo
{
    public string Name { get; init; } = "";
    public string TurkishName { get; init; } = "";
    public long RowCount { get; init; }
    public string DisplayName => $"{(string.IsNullOrWhiteSpace(TurkishName) ? Name : TurkishName)} ({RowCount})";
}

/// <summary>
/// Eğitmen arayüzünden SQLite veritabanındaki tüm tabloları salt-okunur inceleme ve
/// tutarlı yedekleme (SQLite Online Backup API) işlemlerini sağlar.
/// </summary>
public static class SqliteDatabaseBrowserService
{
    private static readonly Dictionary<string, string> TableDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Users"] = "Kullanıcılar",
        ["Questions"] = "Sorular",
        ["Exams"] = "Sınavlar",
        ["Submissions"] = "Gönderimler",
        ["Answers"] = "Cevaplar",
        ["CodeResults"] = "Kod Sonuçları",
        ["ExamQuestions"] = "Sınav Soruları",
        ["QuestionOptions"] = "Soru Seçenekleri",
        ["TestCases"] = "Test Senaryoları",
        ["Logs"] = "Sistem Logları",
        ["ExamAttendance"] = "Sınav Katılımı"
    };

    private static readonly Dictionary<string, string> ColumnDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Id"] = "ID",
        ["Username"] = "Kullanıcı Adı",
        ["PasswordHash"] = "Şifre Özeti",
        ["Salt"] = "Tuz",
        ["FullName"] = "Ad Soyad",
        ["Role"] = "Rol",
        ["ClassName"] = "Öğrenci No",
        ["Email"] = "E-posta",
        ["IsAdmin"] = "Yönetici",
        ["Type"] = "Soru Türü",
        ["Category"] = "Kategori",
        ["Text"] = "Soru Metni",
        ["AnswerKey"] = "Cevap Anahtarı",
        ["ExpectedTime"] = "Beklenen Zaman",
        ["ExpectedSpace"] = "Beklenen Bellek",
        ["ProvideStarterCode"] = "Başlangıç Şablonu",
        ["CreatedBy"] = "Oluşturan ID",
        ["QuestionId"] = "Soru ID",
        ["OptionText"] = "Şık Metni",
        ["IsCorrect"] = "Doğru Şık",
        ["Input"] = "Girdi",
        ["ExpectedOutput"] = "Beklenen Çıktı",
        ["Title"] = "Başlık",
        ["DurationMinutes"] = "Süre (Dk)",
        ["ExamDate"] = "Sınav Tarihi",
        ["StartTime"] = "Başlangıç Saati",
        ["EndTime"] = "Bitiş Saati",
        ["IsPublished"] = "Yayında",
        ["IsStarted"] = "Başlatıldı",
        ["IsInstructorStarted"] = "Hoca Başlatır",
        ["AutoSubmitOnTimeout"] = "Sürede Oto. Gönder",
        ["AutoEvaluateOnSubmit"] = "Teslimde Oto. Değerlendir",
        ["WeightTests"] = "Test Ağırlığı",
        ["WeightTime"] = "Zaman Ağırlığı",
        ["WeightSpace"] = "Bellek Ağırlığı",
        ["ExamId"] = "Sınav ID",
        ["OrderNo"] = "Sıra No",
        ["Points"] = "Puan",
        ["StudentId"] = "Öğrenci ID",
        ["SubmittedAt"] = "Gönderim Tarihi",
        ["TotalScore"] = "Toplam Puan",
        ["IsEvaluated"] = "Değerlendirildi",
        ["SubmissionId"] = "Gönderim ID",
        ["SelectedOptionId"] = "Seçilen Şık ID",
        ["TextAnswer"] = "Metin Cevap",
        ["Code"] = "Kod",
        ["FallbackAnswerKey"] = "Yedek Cevap Anahtarı",
        ["AnswerId"] = "Cevap ID",
        ["Compiled"] = "Derlendi",
        ["PassedTests"] = "Geçen Test",
        ["TotalTests"] = "Toplam Test",
        ["TimeComplexity"] = "Zaman Karmaşıklığı",
        ["SpaceComplexity"] = "Bellek Karmaşıklığı",
        ["PeakMemory"] = "Tepe Bellek",
        ["RunTimeMs"] = "Çalışma Süresi (ms)",
        ["StudentKey"] = "Öğrenci Anahtarı",
        ["StudentNumber"] = "Öğrenci No",
        ["FirstSeenAt"] = "İlk Bağlantı",
        ["LastSeenAt"] = "Son Görülme",
        ["DisconnectCount"] = "Kopma Sayısı",
        ["Status"] = "Durum",
        ["CompilerOutput"] = "Derleyici Çıktısı",
        ["Time"] = "Tarih / Saat",
        ["UserId"] = "Kullanıcı ID",
        ["Action"] = "İşlem",
        ["Detail"] = "Detay"
    };

    private static readonly HashSet<string> BooleanColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "ProvideStarterCode", "IsCorrect", "IsPublished", "IsStarted",
        "IsInstructorStarted", "AutoSubmitOnTimeout", "AutoEvaluateOnSubmit",
        "IsEvaluated", "Compiled", "IsAdmin"
    };

    public static string GetTurkishTableName(string tableName)
        => TableDisplayNames.TryGetValue(tableName, out var tr) ? tr : tableName;

    public static string GetTurkishColumnHeader(string columnName)
        => ColumnDisplayNames.TryGetValue(columnName, out var tr) ? tr : columnName;

    public static IReadOnlyList<DatabaseTableInfo> GetTables()
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            var names = ReadTableNames(conn);
            var result = new List<DatabaseTableInfo>(names.Count);

            foreach (var name in names)
            {
                string safeName = name.Replace("\"", "\"\"");
                var countObj = Sql.Scalar(conn, null, $"SELECT COUNT(*) FROM \"{safeName}\"{OwnerScope.TableFilter(name)}");
                long rowCount = countObj == null ? 0 : Convert.ToInt64(countObj);
                result.Add(new DatabaseTableInfo
                {
                    Name = name,
                    TurkishName = GetTurkishTableName(name),
                    RowCount = rowCount
                });
            }

            return result;
        }
    }

    public static DataTable LoadTable(string tableName)
    {
        if (string.IsNullOrWhiteSpace(tableName))
            throw new ArgumentException("Tablo adı boş olamaz.", nameof(tableName));

        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            var allowedTables = ReadTableNames(conn);
            var matched = allowedTables.FirstOrDefault(t => string.Equals(t, tableName, StringComparison.Ordinal));
            if (matched == null)
                throw new ArgumentException($"Geçersiz veya bulunamayan tablo adı: '{tableName}'.", nameof(tableName));

            string safeName = matched.Replace("\"", "\"\"");
            var table = new DataTable(matched);

            // Şifre özeti ve tuz hiçbir ekranda gösterilmez: zayıf şifreler bunlardan tahmin edilebilir
            string columns = matched == "Users"
                ? string.Join(", ", ReadColumnNames(conn, matched).Where(c => c is not ("PasswordHash" or "Salt")).Select(c => $"\"{c}\""))
                : "*";
            using var cmd = Sql.Cmd(conn, null, $"SELECT {columns} FROM \"{safeName}\"{OwnerScope.TableFilter(matched)}");
            using var reader = cmd.ExecuteReader();

            var columnNames = new string[reader.FieldCount];
            for (int i = 0; i < reader.FieldCount; i++)
            {
                columnNames[i] = reader.GetName(i);
                table.Columns.Add(columnNames[i], typeof(string));
            }

            while (reader.Read())
            {
                var values = new object[reader.FieldCount];
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    string raw = reader.IsDBNull(i) ? "" : (reader.GetValue(i)?.ToString() ?? "");
                    values[i] = FormatCellForDisplay(matched, columnNames[i], raw);
                }
                table.Rows.Add(values);
            }

            return table;
        }
    }

    private static string FormatCellForDisplay(string tableName, string columnName, string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return raw;

        if (string.Equals(tableName, "Users", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(columnName, "Role", StringComparison.OrdinalIgnoreCase))
        {
            return raw switch
            {
                "0" => "Eğitmen",
                "1" => "Öğrenci",
                _ => raw
            };
        }

        if (string.Equals(tableName, "Questions", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(columnName, "Type", StringComparison.OrdinalIgnoreCase))
        {
            return raw switch
            {
                "0" => "Çoktan Seçmeli",
                "1" => "Klasik",
                "2" => "Kodlama",
                _ => raw
            };
        }

        if (BooleanColumns.Contains(columnName))
        {
            return raw switch
            {
                "1" or "True" or "true" => "Evet",
                "0" or "False" or "false" => "Hayır",
                _ => raw
            };
        }

        return raw;
    }

    /// <summary>
    /// WAL modundaki aktif veritabanının tutarlı bir kopyasını hedef yola alır.
    /// </summary>
    private static List<string> ReadColumnNames(SqliteConnection conn, string table)
    {
        var names = new List<string>();
        using var cmd = Sql.Cmd(conn, null, $"SELECT name FROM pragma_table_info('{table.Replace("'", "''")}')");
        using var r = cmd.ExecuteReader();
        while (r.Read()) names.Add(r.GetString(0));
        return names;
    }

    public static void BackupDatabase(string destinationPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        lock (DbConnectionFactory.SyncRoot)
        {
            using var source = DbConnectionFactory.Open();
            using var dest = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = destinationPath,
                Mode = SqliteOpenMode.ReadWriteCreate
            }.ToString());
            dest.Open();
            source.BackupDatabase(dest);
            dest.Close();
            SqliteConnection.ClearPool(dest);
        }
    }

    private static List<string> ReadTableNames(SqliteConnection conn)
    {
        var names = new List<string>();
        using var cmd = Sql.Cmd(conn, null,
            "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name");
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }
        return names;
    }
}

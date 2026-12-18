using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Data;

/// <summary>
/// Sistem olaylarını ve sınav gönderim özetlerini hem SQLite Logs tablosuna hem de
/// %LocalAppData%\ProgLab\logs altındaki proglab.log ve cevap_toplama.log dosyalarına kaydeder.
/// </summary>
public class SqliteLogService : ILogService
{
    private static readonly object FileLock = new();

    /// <summary>Fiziksel genel sistem log dosyası yolu.</summary>
    public static string LogFilePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProgLab", "logs", "proglab.log");

    /// <summary>Öğrenci cevaplarının merkezi olarak toplandığı fiziksel log dosyası yolu.</summary>
    public static string AnswerCollectionLogFilePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProgLab", "logs", "cevap_toplama.log");

    public SqliteLogService()
    {
        DbConnectionFactory.EnsureInitialized();
        EnsureLogFilesExist();
    }

    /// <summary>
    /// Mesaj içinde ':' varsa öncesini işlem başlığı (Action), sonrasını detay (Detail) olarak ayırıp
    /// aktif kullanıcının kimliğiyle veritabanına ve log dosyasına yazar.
    /// </summary>
    public void Log(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        string action;
        string detail = "";

        int colonIndex = message.IndexOf(':');
        if (colonIndex > 0)
        {
            action = message.Substring(0, colonIndex).Trim();
            detail = message.Substring(colonIndex + 1).Trim();
        }
        else
        {
            action = message.Trim();
        }

        int? userId = AppServices.CurrentUser?.Id;
        LogDirect(action, detail, userId, DateTime.Now);
    }

    /// <summary>
    /// Yapılandırılmış doğrudan log kaydı (hem veritabanına hem log dosyasına yazar).
    /// </summary>
    public void LogDirect(string action, string detail, int? userId = null, DateTime? time = null)
    {
        var logTime = time ?? DateTime.Now;

        lock (DbConnectionFactory.SyncRoot)
        {
            try
            {
                using var conn = DbConnectionFactory.Open();
                Sql.Exec(conn, null,
                    "INSERT INTO Logs (Time, UserId, Action, Detail) VALUES ($t, $u, $a, $d)",
                    ("$t", DbConnectionFactory.ToDb(logTime)),
                    ("$u", (object?)userId ?? DBNull.Value),
                    ("$a", action),
                    ("$d", detail));
            }
            catch
            {
                // Veritabanı logu yazılamazsa oturum/sınav akışı kesintiye uğramamalı
            }
        }

        AppendToFile(logTime, userId, action, detail);
    }

    /// <summary>
    /// Öğrenciden gelen sınav kağıdını ve tüm soru cevaplarını merkezi cevap toplama log dosyasına
    /// (cevap_toplama.log) detaylı şekilde yazar ve aynı zamanda sistem loglarına özet kayıt düşer.
    /// </summary>
    public static void LogCollectedSubmission(
        Submission submission,
        Exam? exam,
        IReadOnlyList<Question>? questions,
        string sourceEndpoint = "Yerel")
    {
        var now = DateTime.Now;
        string examTitle = exam?.Title ?? $"Sınav #{submission.ExamId}";
        var qDict = (questions ?? Array.Empty<Question>()).ToDictionary(q => q.Id);

        var sb = new StringBuilder();
        sb.AppendLine("================================================================================");
        sb.AppendLine($"[MERKEZİ CEVAP TOPLAMA KAYDI] - {now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Öğrenci       : {submission.StudentName} (Öğrenci ID: {submission.StudentId})");
        sb.AppendLine($"Kaynak Adres  : {sourceEndpoint}");
        sb.AppendLine($"Sınav         : {examTitle} (Sınav ID: {submission.ExamId})");
        sb.AppendLine($"Gönderim Saati: {submission.SubmittedAt:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Toplam Puan   : {submission.Score:F1} / 100");
        sb.AppendLine($"Soru Sayısı   : {submission.Answers.Count}");
        sb.AppendLine("--------------------------------------------------------------------------------");

        var shortAnswerSummaries = new List<string>();

        for (int i = 0; i < submission.Answers.Count; i++)
        {
            var ans = submission.Answers[i];
            qDict.TryGetValue(ans.QuestionId, out var q);
            var qType = q?.Type ?? ((!string.IsNullOrWhiteSpace(ans.Code) || ans.Evaluation != null)
                ? QuestionType.Coding
                : QuestionType.Classic);
            string qTitle = q != null ? FirstLine(q.Text, 80) : $"Soru ID #{ans.QuestionId}";

            string qTypeLabel = qType switch
            {
                QuestionType.MultipleChoice => "Çoktan Seçmeli",
                QuestionType.Classic => "Klasik",
                QuestionType.Coding => "Kodlama",
                _ => qType.ToString()
            };
            sb.AppendLine($"  Soru {i + 1} [{qTypeLabel}] (ID: {ans.QuestionId}): {qTitle}");

            if (qType == QuestionType.MultipleChoice)
            {
                if (ans.SelectedOptionIndex >= 0)
                {
                    char letter = (char)('A' + ans.SelectedOptionIndex);
                    string optText = (q != null && ans.SelectedOptionIndex < q.Options.Count)
                        ? q.Options[ans.SelectedOptionIndex]
                        : "";
                    sb.AppendLine($"    -> Öğrenci Cevabı : {letter}) {optText}");
                    shortAnswerSummaries.Add($"S{i + 1}:{letter}");
                }
                else
                {
                    sb.AppendLine("    -> Öğrenci Cevabı : [Boş Bırakıldı]");
                    shortAnswerSummaries.Add($"S{i + 1}:Boş");
                }
            }
            else if (qType == QuestionType.Classic)
            {
                string txt = string.IsNullOrWhiteSpace(ans.Text) ? "[Boş Bırakıldı]" : ans.Text.Trim();
                sb.AppendLine($"    -> Öğrenci Cevabı : {txt}");
                shortAnswerSummaries.Add($"S{i + 1}:{(string.IsNullOrWhiteSpace(ans.Text) ? "Boş" : FirstLine(txt, 25))}");
            }
            else if (qType == QuestionType.Coding)
            {
                string code = string.IsNullOrWhiteSpace(ans.Code) ? "[Boş Bırakıldı]" : ans.Code.Trim();
                sb.AppendLine($"    -> Öğrenci Kodu   ({(string.IsNullOrWhiteSpace(ans.Code) ? 0 : ans.Code.Length)} karakter):");
                foreach (var line in code.Split('\n'))
                {
                    sb.AppendLine($"       {line.TrimEnd('\r')}");
                }
                if (q != null && (!string.IsNullOrWhiteSpace(q.ExpectedTimeComplexity) || !string.IsNullOrWhiteSpace(q.ExpectedSpaceComplexity)))
                {
                    sb.AppendLine($"    -> Beklenen Karmaşıklık : Zaman={q.ExpectedTimeComplexity}, Bellek={q.ExpectedSpaceComplexity}");
                }
                if (ans.Evaluation != null)
                {
                    string measuredTime = ans.Evaluation.Complexity?.Time ?? "?";
                    string measuredSpace = ans.Evaluation.Complexity?.Space ?? "?";
                    string peakMem = ans.Evaluation.PeakMemory.HasValue
                        ? $", Tepe Bellek={ans.Evaluation.PeakMemory.Value} bayt"
                        : "";
                    sb.AppendLine($"    -> Kod Analizi    : Derlendi={(ans.Evaluation.Compiled ? "Evet" : "Hayır")}, Test={ans.Evaluation.PassedTests}/{ans.Evaluation.TotalTests}, Zaman={measuredTime}, Bellek={measuredSpace}{peakMem}");
                    if (!string.IsNullOrWhiteSpace(ans.Evaluation.CompilerOutput))
                    {
                        sb.AppendLine($"    -> Derleyici Çıktısı: {FirstLine(ans.Evaluation.CompilerOutput, 240)}");
                    }
                    shortAnswerSummaries.Add($"S{i + 1}:Kod({ans.Evaluation.PassedTests}/{ans.Evaluation.TotalTests}, Z:{measuredTime}, B:{measuredSpace})");
                }
                else
                {
                    shortAnswerSummaries.Add($"S{i + 1}:Kod(Gönderildi)");
                }
            }
        }

        sb.AppendLine("================================================================================");
        sb.AppendLine();

        lock (FileLock)
        {
            try
            {
                EnsureLogFilesExist();
                File.AppendAllText(AnswerCollectionLogFilePath, sb.ToString(), Encoding.UTF8);
            }
            catch
            {
                // Dosya yazma hatası ana akışı engellememeli
            }
        }

        string joinedSummary = shortAnswerSummaries.Count > 0
            ? string.Join(", ", shortAnswerSummaries)
            : "Cevap yok";

        AppServices.Logs.Log(
            $"Merkezi Cevap Toplama (Sınav Gönderimi): [Öğrenci: {submission.StudentName}] [Kaynak: {sourceEndpoint}] " +
            $"[Sınav: {examTitle} (No:{submission.ExamId})] [Puan: {submission.Score:F1}] [Cevaplar: {joinedSummary}]");
    }

    private static string FirstLine(string text, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        string single = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return single.Length <= maxLen ? single : single.Substring(0, maxLen) + "...";
    }

    private static void AppendToFile(DateTime logTime, int? userId, string action, string detail)
    {
        lock (FileLock)
        {
            try
            {
                EnsureLogFilesExist();
                string userStr = userId.HasValue ? $"[User: {userId.Value}]" : "[User: -]";
                string detailStr = string.IsNullOrWhiteSpace(detail) ? "" : $" -> {detail}";
                string line = $"[{logTime:yyyy-MM-dd HH:mm:ss}] {userStr} [{action}]{detailStr}";
                File.AppendAllText(LogFilePath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Dosyaya yazma hatası ana akışı engellememeli
            }
        }
    }

    public static void EnsureLogFilesExist()
    {
        try
        {
            var dir = Path.GetDirectoryName(LogFilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            if (!File.Exists(LogFilePath))
            {
                File.WriteAllText(LogFilePath, $"# ProgLab Sistem Olay Günlüğü ({DateTime.Now:yyyy-MM-dd HH:mm:ss}){Environment.NewLine}", Encoding.UTF8);
            }

            var ansDir = Path.GetDirectoryName(AnswerCollectionLogFilePath);
            if (!string.IsNullOrEmpty(ansDir) && !Directory.Exists(ansDir))
            {
                Directory.CreateDirectory(ansDir);
            }
            if (!File.Exists(AnswerCollectionLogFilePath))
            {
                File.WriteAllText(AnswerCollectionLogFilePath, $"# ProgLab Merkezi Öğrenci Cevap Toplama Günlüğü ({DateTime.Now:yyyy-MM-dd HH:mm:ss}){Environment.NewLine}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch { }
    }

    /// <summary>
    /// Bu bilgisayardaki giriş/çıkış ve öğrenci bağlantı kayıtları kimin oturumunda yazılmış olursa olsun
    /// her eğitmene görünür; başka eğitmenin sınav, soru ve gönderim kayıtları görünmez.
    /// </summary>
    private const string SessionLogFilter =
        "Action LIKE 'Başarılı giriş%' OR Action LIKE 'Başarısız giriş%' OR Action LIKE 'Hatalı giriş limiti%' " +
        "OR Action LIKE 'Kullanıcı çıkış yaptı%' OR Action LIKE 'Rol uyuşmazlığı%' " +
        "OR Action LIKE 'Öğrenci ağa katıldı%' OR Action LIKE 'Öğrenci bağlantısı koptu%' " +
        "OR Action LIKE 'Öğrenci sunucuya bağlandı%' OR Action LIKE 'Öğrenci yanıt vermiyor%'";

    /// <summary>
    /// Veritabanındaki logları yeniden eskiye (en son olaylar üstte) getirir.
    /// Eğitmen kendi oturumunda yazılan logları ve bilgisayardaki tüm giriş/çıkış ve bağlantı kayıtlarını görür;
    /// diğer kayıtlar (başka eğitmenin sınavları, yeni hesaplar vb.) yalnızca yöneticiye görünür.
    /// </summary>
    public IReadOnlyList<LogEntry> GetAll() => ReadLogs(null);

    /// <summary>
    /// En son gerçekleşen N log kaydını getirir (yeniden eskiye).
    /// </summary>
    public IReadOnlyList<LogEntry> GetRecent(int limit = 50) => ReadLogs(limit);

    private static IReadOnlyList<LogEntry> ReadLogs(int? limit)
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            var list = new List<LogEntry>();

            var args = new List<(string, object?)> { ("$l", limit ?? -1) };
            string where = "";
            if (OwnerScope.LogOwnerId is { } me)
            {
                where = "WHERE (l.UserId = $me OR " + SessionLogFilter.Replace("Action", "l.Action") + ") ";
                args.Add(("$me", me));
            }

            using var cmd = Sql.Cmd(conn, null,
                "SELECT l.Id, l.Time, l.Action, l.Detail, l.UserId, u.Username, u.FullName, u.Role, COALESCE(u.IsAdmin, 0) " +
                "FROM Logs l LEFT JOIN Users u ON u.Id = l.UserId " + where +
                "ORDER BY l.Time DESC, l.Id DESC LIMIT $l", args.ToArray());
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string action = r.GetString(2);
                string detail = r.IsDBNull(3) ? "" : r.GetString(3);
                int? userId = r.IsDBNull(4) ? null : r.GetInt32(4);
                string role = r.IsDBNull(7) ? "" : r.GetInt32(8) == 1 ? "Yönetici" : r.GetInt32(7) == 0 ? "Eğitmen" : "Öğrenci";

                list.Add(new LogEntry
                {
                    Id = r.GetInt32(0),
                    Time = DbConnectionFactory.FromDb(r.GetString(1)),
                    Action = action,
                    Detail = detail,
                    UserId = userId,
                    UserLabel = userId == null ? "—" : r.IsDBNull(5) ? $"Silinmiş kullanıcı #{userId}" : $"{r.GetString(5)} ({role})",
                    Message = string.IsNullOrEmpty(detail) ? action : $"{action}: {detail}"
                });
            }
            return list;
        }
    }

    /// <summary>Fiziksel log dosyasının metin içeriğini okur.</summary>
    public static string ReadLogFileContent()
    {
        try
        {
            return File.Exists(LogFilePath) ? File.ReadAllText(LogFilePath) : "Log dosyası henüz oluşmadı.";
        }
        catch (Exception ex)
        {
            return $"Log dosyası okunamadı: {ex.Message}";
        }
    }
}

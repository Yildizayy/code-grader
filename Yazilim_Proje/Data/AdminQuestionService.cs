using System.IO;
using Microsoft.Data.Sqlite;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Data;

/// <summary>Yönetici soru listesindeki bir satır: soru, sahibi, eksikleri ve kullanıldığı yerler.</summary>
public sealed class AdminQuestionRow : Core.ObservableObject
{
    public int Id { get; init; }
    public QuestionType Type { get; init; }
    public string TypeLabel => Type switch
    {
        QuestionType.MultipleChoice => "Çoktan Seçmeli",
        QuestionType.Classic => "Klasik",
        _ => "Kodlama"
    };
    public string Category { get; init; } = "";
    public string Text { get; init; } = "";
    public string Owner { get; init; } = "";
    public bool IsShared { get; init; }
    public string SharedText => IsShared ? "🌐 Havuzda" : "🔒 Özel";
    public int TestCount { get; init; }
    public bool HasAnswerKey { get; init; }
    /// <summary>Çoktan seçmelide doğru olarak işaretlenmiş şık sayısı.</summary>
    public int CorrectOptionCount { get; init; }
    public int ExamCount { get; init; }
    public string ExamTitles { get; init; } = "";
    public int AnswerCount { get; init; }

    public const string MissingTests = "Testi olmayan kodlama";
    public const string MissingKey = "Cevap anahtarı olmayan klasik";
    public const string MissingCorrectOption = "Doğru şıkkı olmayan çoktan seçmeli";

    /// <summary>Puanlanamayan sorunun eksiği; eksik yoksa boş.</summary>
    public string Problem => Type switch
    {
        QuestionType.Coding when TestCount == 0 => MissingTests,
        QuestionType.Classic when !HasAnswerKey => MissingKey,
        QuestionType.MultipleChoice when CorrectOptionCount == 0 => MissingCorrectOption,
        _ => ""
    };

    /// <summary>Puanlanamayan soru: testi olmayan kodlama, cevap anahtarı olmayan klasik veya doğru şıkkı olmayan çoktan seçmeli.</summary>
    public bool IsIncomplete => Problem != "";
    public string ProblemText => Type switch
    {
        QuestionType.Coding when TestCount == 0 => "⚠️ Test yok",
        QuestionType.Classic when !HasAnswerKey => "⚠️ Cevap anahtarı yok",
        QuestionType.MultipleChoice when CorrectOptionCount == 0 => "⚠️ Doğru şık yok",
        QuestionType.Coding => $"{TestCount} test",
        _ => "—"
    };
    public string UsageText => ExamCount == 0 ? "Kullanılmıyor" : $"{ExamCount} sınav · {AnswerCount} cevap";

    private bool _isChecked;
    public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }
}

/// <summary>Silme işleminin sonucu.</summary>
public sealed record AdminDeleteResult(int Questions, int ExamLinks, int Answers, IReadOnlyList<int> AffectedExamIds, string BackupPath);

/// <summary>
/// Yönetici için soru yönetimi: bütün eğitmenlerin sorularını listeler ve sınavlarda kullanılıyor olsa bile
/// (havuzdakiler dahil) siler. Silmeden önce veritabanının yedeği alınır; soru sınavlardan çıkarılır ve
/// o soruya verilmiş öğrenci cevapları silinir. Yalnızca yönetici oturumunda çalışır.
/// </summary>
public static class AdminQuestionService
{
    public static List<AdminQuestionRow> ListAll()
    {
        EnsureAdmin();
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            using var cmd = Sql.Cmd(conn, null,
                "SELECT q.Id, q.Type, q.Category, q.Text, COALESCE(u.FullName, ''), q.IsShared, " +
                "(SELECT COUNT(*) FROM TestCases t WHERE t.QuestionId = q.Id), length(trim(q.AnswerKey)) > 0, " +
                "(SELECT COUNT(*) FROM ExamQuestions eq WHERE eq.QuestionId = q.Id), " +
                "(SELECT group_concat(e.Title, ', ') FROM ExamQuestions eq JOIN Exams e ON e.Id = eq.ExamId WHERE eq.QuestionId = q.Id), " +
                "(SELECT COUNT(*) FROM Answers a WHERE a.QuestionId = q.Id), " +
                "(SELECT COUNT(*) FROM QuestionOptions o WHERE o.QuestionId = q.Id AND o.IsCorrect = 1) " +
                "FROM Questions q LEFT JOIN Users u ON u.Id = q.CreatedBy ORDER BY q.Id");
            using var r = cmd.ExecuteReader();
            var list = new List<AdminQuestionRow>();
            while (r.Read())
            {
                list.Add(new AdminQuestionRow
                {
                    Id = r.GetInt32(0),
                    Type = (QuestionType)r.GetInt32(1),
                    Category = r.GetString(2),
                    Text = r.GetString(3).Replace("\r", " ").Replace("\n", " "),
                    Owner = r.GetString(4) == "" ? "—" : r.GetString(4),
                    IsShared = !r.IsDBNull(5) && r.GetInt32(5) == 1,
                    TestCount = r.GetInt32(6),
                    HasAnswerKey = r.GetInt32(7) == 1,
                    ExamCount = r.GetInt32(8),
                    ExamTitles = r.IsDBNull(9) ? "" : r.GetString(9),
                    AnswerCount = r.GetInt32(10),
                    CorrectOptionCount = r.GetInt32(11)
                });
            }
            return list;
        }
    }

    /// <summary>Soruları, sınavlardaki yerlerini ve o sorulara verilen cevapları tek işlemde siler.</summary>
    public static AdminDeleteResult Delete(IReadOnlyCollection<int> questionIds)
    {
        EnsureAdmin();
        if (questionIds.Count == 0)
            return new AdminDeleteResult(0, 0, 0, Array.Empty<int>(), "");

        // Geri dönülebilsin diye önce tam yedek
        string backupDir = Path.Combine(Path.GetDirectoryName(DbConnectionFactory.DatabasePath)!, "yedekler");
        string backupPath = Path.Combine(backupDir, $"soru_silme_oncesi_{DateTime.Now:yyyyMMdd_HHmmss}.db");
        SqliteDatabaseBrowserService.BackupDatabase(backupPath);

        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            using var tx = conn.BeginTransaction();

            string ids = string.Join(",", questionIds.Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            var affectedExams = new List<int>();
            using (var cmd = Sql.Cmd(conn, tx, $"SELECT DISTINCT ExamId FROM ExamQuestions WHERE QuestionId IN ({ids})"))
            using (var r = cmd.ExecuteReader())
                while (r.Read()) affectedExams.Add(r.GetInt32(0));

            Sql.Exec(conn, tx, $"DELETE FROM CodeResults WHERE AnswerId IN (SELECT Id FROM Answers WHERE QuestionId IN ({ids}))");
            int answers = Sql.Exec(conn, tx, $"DELETE FROM Answers WHERE QuestionId IN ({ids})");
            int links = Sql.Exec(conn, tx, $"DELETE FROM ExamQuestions WHERE QuestionId IN ({ids})");
            Sql.Exec(conn, tx, $"DELETE FROM TestCases WHERE QuestionId IN ({ids})");
            Sql.Exec(conn, tx, $"DELETE FROM QuestionOptions WHERE QuestionId IN ({ids})");
            int questions = Sql.Exec(conn, tx, $"DELETE FROM Questions WHERE Id IN ({ids})");
            tx.Commit();

            return new AdminDeleteResult(questions, links, answers, affectedExams, backupPath);
        }
    }

    /// <summary>Soruları silinen sınavlardaki gönderimlerin puanlarını kalan sorulara göre yeniden hesaplar.</summary>
    public static int Rescore(IEnumerable<int> examIds)
    {
        EnsureAdmin();
        int changed = 0;
        foreach (int examId in examIds)
        {
            if (AppServices.Exams.GetById(examId) is not { } exam) continue;
            var questions = exam.QuestionIds.Select(AppServices.Questions.GetById).OfType<Question>().ToList();
            foreach (var s in AppServices.Submissions.GetByExam(examId))
            {
                foreach (var q in questions.Where(q => q.Type == QuestionType.Classic))
                {
                    string key = SqliteQuestionRepository.ResolveEffectiveAnswerKey(q, s.Answers.FirstOrDefault(a => a.QuestionId == q.Id));
                    if (!string.IsNullOrWhiteSpace(key)) q.AnswerKey = key;
                }
                double score = questions.Count == 0 ? 0 : AppServices.Scoring.Score(exam, questions, s.Answers, exam.Weights ?? AppServices.Weights);
                if (Math.Abs(score - s.Score) > 0.05)
                {
                    AppServices.Submissions.UpdateScore(s.Id, score);
                    changed++;
                }
            }
        }
        return changed;
    }

    private static void EnsureAdmin()
    {
        if (!AppServices.IsAdmin)
            throw new UnauthorizedAccessException("Bu işlem yalnızca yönetici tarafından yapılabilir.");
    }
}

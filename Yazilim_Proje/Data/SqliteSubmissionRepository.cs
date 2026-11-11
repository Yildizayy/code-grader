using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Data;

/// <summary>
/// Sınav gönderimleri (SQLite): Submissions + Answers + CodeResults.
/// Öğrenci cevapları çoktan seçmelide şık SIRA NUMARASI olarak modelde durur, veritabanında şık Id'sine çevrilir.
/// Farklı bilgisayardan (TCP ağından) gelen öğrenci gönderimlerinde öğrenci/sınav/soru FK eşleştirmesini otomatik yapar.
/// </summary>
public class SqliteSubmissionRepository : ISubmissionRepository
{
    public SqliteSubmissionRepository() => DbConnectionFactory.EnsureInitialized();

    public IReadOnlyList<Submission> GetAll() => Load("");

    public IReadOnlyList<Submission> GetByExam(int examId) => Load("WHERE s.ExamId = $e", ("$e", examId));

    /// <summary>
    /// Gönderimi ve cevaplarını tek işlemde kaydeder. s.Id doldurulur.
    /// Aynı öğrenci aynı sınavı tekrar gönderirse eski gönderimin yerini yenisi alır (son gönderim geçerli).
    /// </summary>
    public void Add(Submission s)
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            using var tx = conn.BeginTransaction();

            // Uzak istemciden gelen gönderimde öğrenci veya sınav yerel DB'de henüz yoksa FK hatasını önlemek için önce kaydı garantiye al
            s.StudentId = EnsureStudentExists(conn, tx, s.StudentId, s.StudentName, s.StudentNumber);
            s.ExamId = EnsureExamExists(conn, tx, s.ExamId);

            Sql.Exec(conn, tx, "DELETE FROM Submissions WHERE ExamId=$e AND StudentId=$u",
                ("$e", s.ExamId), ("$u", s.StudentId));

            Sql.Exec(conn, tx,
                "INSERT INTO Submissions (ExamId, StudentId, SubmittedAt, TotalScore, IsEvaluated) VALUES ($e, $u, $t, $sc, $ev)",
                ("$e", s.ExamId), ("$u", s.StudentId), ("$t", DbConnectionFactory.ToDb(s.SubmittedAt)), ("$sc", s.Score), ("$ev", s.IsEvaluated ? 1 : 0));
            s.Id = Sql.LastId(conn, tx);

            foreach (var a in s.Answers)
            {
                EnsureQuestionExists(conn, tx, a.QuestionId);

                object? optionId = a.SelectedOptionIndex < 0 ? null : Sql.Scalar(conn, tx,
                    "SELECT Id FROM QuestionOptions WHERE QuestionId=$q ORDER BY Id LIMIT 1 OFFSET $i",
                    ("$q", a.QuestionId), ("$i", a.SelectedOptionIndex));

                Sql.Exec(conn, tx,
                    "INSERT INTO Answers (SubmissionId, QuestionId, SelectedOptionId, TextAnswer, Code) VALUES ($s, $q, $o, $t, $c)",
                    ("$s", s.Id), ("$q", a.QuestionId), ("$o", optionId), ("$t", a.Text ?? ""), ("$c", a.Code ?? ""));
                int answerId = Sql.LastId(conn, tx);

                if (a.Evaluation is { } ev)
                {
                    Sql.Exec(conn, tx,
                        "INSERT INTO CodeResults (AnswerId, Compiled, PassedTests, TotalTests, TimeComplexity, SpaceComplexity, CompilerOutput) " +
                        "VALUES ($a, $c, $p, $t, $tc, $sc, $o)",
                        ("$a", answerId), ("$c", ev.Compiled ? 1 : 0), ("$p", ev.PassedTests), ("$t", ev.TotalTests),
                        ("$tc", ev.Complexity?.Time ?? "?"), ("$sc", ev.Complexity?.Space ?? "?"), ("$o", ev.CompilerOutput ?? ""));
                }
            }
            tx.Commit();
        }
    }

    public void SetEvaluated(int submissionId, bool isEvaluated)
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            Sql.Exec(conn, null,
                "UPDATE Submissions SET IsEvaluated = $ev WHERE Id = $id",
                ("$ev", isEvaluated ? 1 : 0), ("$id", submissionId));
        }
    }

    private static int EnsureStudentExists(SqliteConnection conn, SqliteTransaction tx, int studentId, string? studentName, string? studentNumber)
    {
        string cleanName = (studentName ?? "").Trim();
        string? cleanNumber = string.IsNullOrWhiteSpace(studentNumber) ? null : studentNumber.Trim();

        if (!string.IsNullOrEmpty(cleanName))
        {
            // Önce aynı Id ve aynı isme sahip kullanıcı var mı kontrol et
            var exactMatch = Sql.Scalar(conn, tx,
                "SELECT Id FROM Users WHERE Id=$id AND lower(FullName)=lower($fn)",
                ("$id", studentId), ("$fn", cleanName));
            if (exactMatch != null)
            {
                int matchedId = Convert.ToInt32(exactMatch);
                UpdateMissingStudentNumber(conn, tx, matchedId, cleanNumber);
                return matchedId;
            }

            // İsimle eşleşen öğrenci var mı kontrol et
            var byName = Sql.Scalar(conn, tx,
                "SELECT Id FROM Users WHERE lower(FullName)=lower($fn) ORDER BY Id LIMIT 1",
                ("$fn", cleanName));
            if (byName != null)
            {
                int matchedId = Convert.ToInt32(byName);
                UpdateMissingStudentNumber(conn, tx, matchedId, cleanNumber);
                return matchedId;
            }

            // Yoksa ağdan gelen bu öğrenciyi yerel Users tablosuna ekle
            string uniqueUsername = $"ag_ogrenci_{Guid.NewGuid():N}"[..20];
            Sql.Exec(conn, tx,
                "INSERT INTO Users (Username, PasswordHash, Salt, FullName, Role, ClassName) VALUES ($u, '', '', $fn, $r, $cn)",
                ("$u", uniqueUsername), ("$fn", cleanName), ("$r", (int)UserRole.Student), ("$cn", cleanNumber));
            return Sql.LastId(conn, tx);
        }

        // İsim boşsa sadece Id kontrolü yap
        var byId = Sql.Scalar(conn, tx, "SELECT Id FROM Users WHERE Id=$id", ("$id", studentId));
        if (byId != null)
            return Convert.ToInt32(byId);

        string fallbackUsername = $"ag_ogrenci_{Guid.NewGuid():N}"[..20];
        Sql.Exec(conn, tx,
            "INSERT INTO Users (Username, PasswordHash, Salt, FullName, Role, ClassName) VALUES ($u, '', '', $fn, $r, $cn)",
            ("$u", fallbackUsername), ("$fn", $"Öğrenci #{studentId}"), ("$r", (int)UserRole.Student), ("$cn", cleanNumber));
        return Sql.LastId(conn, tx);
    }

    private static void UpdateMissingStudentNumber(SqliteConnection conn, SqliteTransaction tx, int userId, string? studentNumber)
    {
        if (string.IsNullOrWhiteSpace(studentNumber)) return;
        Sql.Exec(conn, tx,
            "UPDATE Users SET ClassName = $cn WHERE Id = $id AND (ClassName IS NULL OR trim(ClassName) = '')",
            ("$cn", studentNumber), ("$id", userId));
    }

    private static int EnsureExamExists(SqliteConnection conn, SqliteTransaction tx, int examId)
    {
        var exists = Sql.Scalar(conn, tx, "SELECT Id FROM Exams WHERE Id=$id", ("$id", examId));
        if (exists != null)
            return Convert.ToInt32(exists);

        // Eğer bu Id ile sınav yoksa yayındaki son sınavı bul
        var latestPublished = Sql.Scalar(conn, tx, "SELECT Id FROM Exams WHERE IsPublished=1 ORDER BY Id DESC LIMIT 1");
        if (latestPublished != null)
            return Convert.ToInt32(latestPublished);

        var latestAny = Sql.Scalar(conn, tx, "SELECT Id FROM Exams ORDER BY Id DESC LIMIT 1");
        if (latestAny != null)
            return Convert.ToInt32(latestAny);

        // Hiç sınav yoksa FK hatası olmaması için oluştur
        Sql.Exec(conn, tx,
            "INSERT INTO Exams (Title, DurationMinutes, IsPublished) VALUES ('Ağ Sınavı', 30, 1)");
        return Sql.LastId(conn, tx);
    }

    private static void EnsureQuestionExists(SqliteConnection conn, SqliteTransaction tx, int questionId)
    {
        var exists = Sql.Scalar(conn, tx, "SELECT Id FROM Questions WHERE Id=$id", ("$id", questionId));
        if (exists != null) return;

        Sql.Exec(conn, tx,
            "INSERT INTO Questions (Id, Type, Category, Text, AnswerKey) VALUES ($id, $t, 'Genel', 'Soru #' || $id, '')",
            ("$id", questionId), ("$t", (int)QuestionType.Classic));
    }

    // ---------------- yardımcılar ----------------

    private static List<Submission> Load(string where, params (string, object?)[] ps)
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            var list = new List<Submission>();
            var byId = new Dictionary<int, Submission>();

            using (var cmd = Sql.Cmd(conn, null,
                "SELECT s.Id, s.ExamId, s.StudentId, u.FullName, COALESCE(u.ClassName, ''), s.SubmittedAt, s.TotalScore, COALESCE(s.IsEvaluated, 0) " +
                $"FROM Submissions s JOIN Users u ON u.Id = s.StudentId {where} ORDER BY s.SubmittedAt, s.Id", ps))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read())
                {
                    var sub = new Submission
                    {
                        Id = r.GetInt32(0), ExamId = r.GetInt32(1), StudentId = r.GetInt32(2),
                        StudentName = r.GetString(3),
                        StudentNumber = r.GetString(4),
                        SubmittedAt = DbConnectionFactory.FromDb(r.GetString(5)),
                        Score = r.GetDouble(6),
                        IsEvaluated = r.GetInt32(7) != 0
                    };
                    list.Add(sub);
                    byId[sub.Id] = sub;
                }
            }

            // Şık Id'sini tekrar sıra numarasına çevir: aynı sorudaki kendinden küçük Id'li şık sayısı.
            using (var cmd = Sql.Cmd(conn, null,
                "SELECT a.SubmissionId, a.QuestionId, a.TextAnswer, a.Code, " +
                "  CASE WHEN a.SelectedOptionId IS NULL THEN -1 ELSE " +
                "    (SELECT COUNT(*) FROM QuestionOptions o WHERE o.QuestionId = a.QuestionId AND o.Id < a.SelectedOptionId) END, " +
                "  cr.AnswerId, cr.Compiled, cr.PassedTests, TotalTests, cr.TimeComplexity, cr.SpaceComplexity, cr.CompilerOutput " +
                "FROM Answers a LEFT JOIN CodeResults cr ON cr.AnswerId = a.Id " +
                $"WHERE a.SubmissionId IN (SELECT s.Id FROM Submissions s {where}) ORDER BY a.Id", ps))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read())
                {
                    var answer = new Answer
                    {
                        QuestionId = r.GetInt32(1), Text = r.GetString(2), Code = r.GetString(3),
                        SelectedOptionIndex = r.GetInt32(4)
                    };
                    if (!r.IsDBNull(5))
                    {
                        answer.Evaluation = new EvaluationResult
                        {
                            Compiled = r.GetInt32(6) == 1, PassedTests = r.GetInt32(7), TotalTests = r.GetInt32(8),
                            Complexity = new ComplexityResult { Time = r.GetString(9), Space = r.GetString(10) },
                            CompilerOutput = r.GetString(11)
                        };
                    }
                    byId[r.GetInt32(0)].Answers.Add(answer);
                }
            }
            return list;
        }
    }
}

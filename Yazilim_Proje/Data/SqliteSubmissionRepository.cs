using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Data;

/// <summary>
/// Sınav gönderimleri (SQLite): Submissions + Answers + CodeResults.
/// Öğrenci cevapları çoktan seçmelide şık SIRA NUMARASI olarak modelde durur, veritabanında şık Id'sine çevrilir.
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

            Sql.Exec(conn, tx, "DELETE FROM Submissions WHERE ExamId=$e AND StudentId=$u",
                ("$e", s.ExamId), ("$u", s.StudentId));

            Sql.Exec(conn, tx,
                "INSERT INTO Submissions (ExamId, StudentId, SubmittedAt, TotalScore) VALUES ($e, $u, $t, $sc)",
                ("$e", s.ExamId), ("$u", s.StudentId), ("$t", DbConnectionFactory.ToDb(s.SubmittedAt)), ("$sc", s.Score));
            s.Id = Sql.LastId(conn, tx);

            foreach (var a in s.Answers)
            {
                object? optionId = a.SelectedOptionIndex < 0 ? null : Sql.Scalar(conn, tx,
                    "SELECT Id FROM QuestionOptions WHERE QuestionId=$q ORDER BY Id LIMIT 1 OFFSET $i",
                    ("$q", a.QuestionId), ("$i", a.SelectedOptionIndex));

                Sql.Exec(conn, tx,
                    "INSERT INTO Answers (SubmissionId, QuestionId, SelectedOptionId, TextAnswer, Code) VALUES ($s, $q, $o, $t, $c)",
                    ("$s", s.Id), ("$q", a.QuestionId), ("$o", optionId), ("$t", a.Text), ("$c", a.Code));
                int answerId = Sql.LastId(conn, tx);

                if (a.Evaluation is { } ev)
                {
                    Sql.Exec(conn, tx,
                        "INSERT INTO CodeResults (AnswerId, Compiled, PassedTests, TotalTests, TimeComplexity, SpaceComplexity, CompilerOutput) " +
                        "VALUES ($a, $c, $p, $t, $tc, $sc, $o)",
                        ("$a", answerId), ("$c", ev.Compiled ? 1 : 0), ("$p", ev.PassedTests), ("$t", ev.TotalTests),
                        ("$tc", ev.Complexity.Time), ("$sc", ev.Complexity.Space), ("$o", ev.CompilerOutput));
                }
            }
            tx.Commit();
        }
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
                "SELECT s.Id, s.ExamId, s.StudentId, u.FullName, s.SubmittedAt, s.TotalScore " +
                $"FROM Submissions s JOIN Users u ON u.Id = s.StudentId {where} ORDER BY s.SubmittedAt, s.Id", ps))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read())
                {
                    var sub = new Submission
                    {
                        Id = r.GetInt32(0), ExamId = r.GetInt32(1), StudentId = r.GetInt32(2),
                        StudentName = r.GetString(3),
                        SubmittedAt = DbConnectionFactory.FromDb(r.GetString(4)),
                        Score = r.GetDouble(5)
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
                "  cr.AnswerId, cr.Compiled, cr.PassedTests, cr.TotalTests, cr.TimeComplexity, cr.SpaceComplexity, cr.CompilerOutput " +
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

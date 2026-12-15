using Microsoft.Data.Sqlite;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Data;

/// <summary>Sınavlar (SQLite). Exam.QuestionIds, ExamQuestions tablosundan sıraya göre okunur.</summary>
public class SqliteExamRepository : IExamRepository
{
    private const double DefaultPoints = 10;

    public SqliteExamRepository() => DbConnectionFactory.EnsureInitialized();

    /// <summary>Sınavları listeler. Eğitmen oturumunda yalnızca o eğitmenin sınavları döner.</summary>
    public IReadOnlyList<Exam> GetAll()
        => OwnerScope.InstructorId is { } me ? Load("WHERE CreatedBy = $me", ("$me", me)) : Load("");

    /// <summary>Sınavı sahibinden bağımsız getirir (ağdan gelen gönderimi doğrulamak ve puanlamak için).</summary>
    public Exam? GetById(int id) => Load("WHERE Id = $id", ("$id", id)).FirstOrDefault();

    private static List<Exam> Load(string where, params (string, object?)[] ps)
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            var list = new List<Exam>();

            using (var cmd = Sql.Cmd(conn, null,
                $"SELECT Id, Title, DurationMinutes, StartTime, EndTime, IsPublished, IsStarted, IsInstructorStarted, WeightTests, WeightTime, WeightSpace, AutoSubmitOnTimeout, AutoEvaluateOnSubmit FROM Exams {where} ORDER BY Id", ps))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read())
                {
                    list.Add(new Exam
                    {
                        Id = r.GetInt32(0),
                        Title = r.GetString(1),
                        DurationMinutes = r.GetInt32(2),
                        StartTime = r.IsDBNull(3) ? "" : r.GetString(3),
                        EndTime = r.IsDBNull(4) ? "" : r.GetString(4),
                        IsPublished = !r.IsDBNull(5) && r.GetInt32(5) != 0,
                        IsStarted = !r.IsDBNull(6) && r.GetInt32(6) != 0,
                        IsInstructorStarted = !r.IsDBNull(7) && r.GetInt32(7) != 0,
                        AutoSubmitOnTimeout = r.IsDBNull(11) || r.GetInt32(11) != 0,
                        AutoEvaluateOnSubmit = r.IsDBNull(12) || r.GetInt32(12) != 0,
                        Weights = new ScoreWeights
                        {
                            TestCases = r.IsDBNull(8) ? 0.70 : r.GetDouble(8),
                            TimeComplexity = r.IsDBNull(9) ? 0.20 : r.GetDouble(9),
                            SpaceComplexity = r.IsDBNull(10) ? 0.10 : r.GetDouble(10)
                        }
                    });
                }
            }

            foreach (var e in list)
            {
                using var cmd = Sql.Cmd(conn, null,
                    "SELECT QuestionId, Points FROM ExamQuestions WHERE ExamId=$id ORDER BY OrderNo", ("$id", e.Id));
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    int qid = r.GetInt32(0);
                    double pts = r.IsDBNull(1) ? DefaultPoints : r.GetDouble(1);
                    e.QuestionIds.Add(qid);
                    e.QuestionPoints[qid] = pts;
                }
            }
            return list;
        }
    }

    /// <summary>Sınavı ve soru listesini ekler. e.Id doldurulur. Olmayan bir soru Id'si verilirse hata fırlatır.</summary>
    public void Add(Exam e)
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            using var tx = conn.BeginTransaction();

            object? createdBy = null;
            if (AppServices.CurrentUser != null)
                createdBy = Sql.Scalar(conn, tx, "SELECT Id FROM Users WHERE Id=$id", ("$id", AppServices.CurrentUser.Id));

            var w = e.Weights ?? new ScoreWeights();

            Sql.Exec(conn, tx,
                "INSERT INTO Exams (Title, DurationMinutes, CreatedBy, StartTime, EndTime, IsPublished, IsStarted, IsInstructorStarted, AutoSubmitOnTimeout, AutoEvaluateOnSubmit, WeightTests, WeightTime, WeightSpace) " +
                "VALUES ($t, $d, $c, $st, $et, $pub, $strt, $inst, $auto, $autoEval, $wt, $wti, $ws)",
                ("$t", e.Title),
                ("$d", e.DurationMinutes),
                ("$c", createdBy),
                ("$st", string.IsNullOrWhiteSpace(e.StartTime) ? null : e.StartTime),
                ("$et", string.IsNullOrWhiteSpace(e.EndTime) ? null : e.EndTime),
                ("$pub", e.IsPublished ? 1 : 0),
                ("$strt", e.IsStarted ? 1 : 0),
                ("$inst", e.IsInstructorStarted ? 1 : 0),
                ("$auto", e.AutoSubmitOnTimeout ? 1 : 0),
                ("$autoEval", e.AutoEvaluateOnSubmit ? 1 : 0),
                ("$wt", w.TestCases),
                ("$wti", w.TimeComplexity),
                ("$ws", w.SpaceComplexity));

            e.Id = Sql.LastId(conn, tx);

            int order = 0;
            foreach (var qid in e.QuestionIds.Distinct())
            {
                if (Sql.Scalar(conn, tx, "SELECT Id FROM Questions WHERE Id=$q", ("$q", qid)) != null)
                {
                    Sql.Exec(conn, tx,
                        "INSERT INTO ExamQuestions (ExamId, QuestionId, OrderNo, Points) VALUES ($e, $q, $o, $p)",
                        ("$e", e.Id), ("$q", qid), ("$o", order++), ("$p", ResolveQuestionPoints(e, qid)));
                }
            }

            tx.Commit();
        }
    }

    /// <summary>
    /// Sınavı ve seçili soru listesini günceller.
    /// Ağ üzerinden gelen sınavlarda (e.Id veritabanında yoksa) aynı Id korunarak eklenir (Upsert)
    /// ve beraberinde gelen e.Questions soruları da orijinal Id'leri korunarak kaydedilir.
    /// </summary>
    public void Update(Exam e)
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            using var tx = conn.BeginTransaction();

            if (e.Questions != null && e.Questions.Count > 0)
            {
                foreach (var q in e.Questions)
                {
                    if (q.Id <= 0) continue;
                    UpsertQuestionWithId(conn, tx, q);
                }
            }

            var w = e.Weights ?? new ScoreWeights();
            var existingExam = Sql.Scalar(conn, tx, "SELECT Id FROM Exams WHERE Id=$id", ("$id", e.Id));
            if (existingExam != null)
            {
                Sql.Exec(conn, tx,
                    "UPDATE Exams SET Title=$t, DurationMinutes=$d, StartTime=$st, EndTime=$et, " +
                    "IsPublished=$pub, IsStarted=$strt, IsInstructorStarted=$inst, AutoSubmitOnTimeout=$auto, AutoEvaluateOnSubmit=$autoEval, WeightTests=$wt, WeightTime=$wti, WeightSpace=$ws WHERE Id=$id",
                    ("$t", e.Title),
                    ("$d", e.DurationMinutes),
                    ("$st", string.IsNullOrWhiteSpace(e.StartTime) ? null : e.StartTime),
                    ("$et", string.IsNullOrWhiteSpace(e.EndTime) ? null : e.EndTime),
                    ("$pub", e.IsPublished ? 1 : 0),
                    ("$strt", e.IsStarted ? 1 : 0),
                    ("$inst", e.IsInstructorStarted ? 1 : 0),
                    ("$auto", e.AutoSubmitOnTimeout ? 1 : 0),
                    ("$autoEval", e.AutoEvaluateOnSubmit ? 1 : 0),
                    ("$wt", w.TestCases),
                    ("$wti", w.TimeComplexity),
                    ("$ws", w.SpaceComplexity),
                    ("$id", e.Id));
            }
            else if (e.Id > 0)
            {
                Sql.Exec(conn, tx,
                    "INSERT INTO Exams (Id, Title, DurationMinutes, CreatedBy, StartTime, EndTime, IsPublished, IsStarted, IsInstructorStarted, AutoSubmitOnTimeout, AutoEvaluateOnSubmit, WeightTests, WeightTime, WeightSpace) " +
                    "VALUES ($id, $t, $d, NULL, $st, $et, $pub, $strt, $inst, $auto, $autoEval, $wt, $wti, $ws)",
                    ("$id", e.Id),
                    ("$t", e.Title),
                    ("$d", e.DurationMinutes),
                    ("$st", string.IsNullOrWhiteSpace(e.StartTime) ? null : e.StartTime),
                    ("$et", string.IsNullOrWhiteSpace(e.EndTime) ? null : e.EndTime),
                    ("$pub", e.IsPublished ? 1 : 0),
                    ("$strt", e.IsStarted ? 1 : 0),
                    ("$inst", e.IsInstructorStarted ? 1 : 0),
                    ("$auto", e.AutoSubmitOnTimeout ? 1 : 0),
                    ("$autoEval", e.AutoEvaluateOnSubmit ? 1 : 0),
                    ("$wt", w.TestCases),
                    ("$wti", w.TimeComplexity),
                    ("$ws", w.SpaceComplexity));
            }

            Sql.Exec(conn, tx, "DELETE FROM ExamQuestions WHERE ExamId=$id", ("$id", e.Id));

            int order = 0;
            foreach (var qid in e.QuestionIds.Distinct())
            {
                if (Sql.Scalar(conn, tx, "SELECT Id FROM Questions WHERE Id=$q", ("$q", qid)) != null)
                {
                    Sql.Exec(conn, tx,
                        "INSERT INTO ExamQuestions (ExamId, QuestionId, OrderNo, Points) VALUES ($e, $q, $o, $p)",
                        ("$e", e.Id), ("$q", qid), ("$o", order++), ("$p", ResolveQuestionPoints(e, qid)));
                }
            }

            tx.Commit();
        }
    }

    private static double ResolveQuestionPoints(Exam e, int questionId)
    {
        if (e.QuestionPoints != null &&
            e.QuestionPoints.TryGetValue(questionId, out var pts) &&
            pts > 0)
        {
            return Math.Round(pts, 2);
        }
        return DefaultPoints;
    }

    private static void UpsertQuestionWithId(SqliteConnection conn, SqliteTransaction tx, Question q)
    {
        var existingQ = Sql.Scalar(conn, tx, "SELECT Id FROM Questions WHERE Id=$id", ("$id", q.Id));
        if (existingQ != null)
        {
            Sql.Exec(conn, tx,
                "UPDATE Questions SET Type=$ty, Category=$ca, Text=$te, AnswerKey=$ak, ExpectedTime=$et, ExpectedSpace=$es, ProvideStarterCode=$psc WHERE Id=$id",
                ("$ty", (int)q.Type), ("$ca", q.Category ?? ""), ("$te", q.Text ?? ""), ("$ak", q.AnswerKey ?? ""),
                ("$et", q.ExpectedTimeComplexity ?? ""), ("$es", q.ExpectedSpaceComplexity ?? ""),
                ("$psc", q.ProvideStarterCode ? 1 : 0), ("$id", q.Id));
        }
        else
        {
            Sql.Exec(conn, tx,
                "INSERT INTO Questions (Id, Type, Category, Text, AnswerKey, ExpectedTime, ExpectedSpace, ProvideStarterCode, CreatedBy) " +
                "VALUES ($id, $ty, $ca, $te, $ak, $et, $es, $psc, NULL)",
                ("$id", q.Id), ("$ty", (int)q.Type), ("$ca", q.Category ?? ""), ("$te", q.Text ?? ""), ("$ak", q.AnswerKey ?? ""),
                ("$et", q.ExpectedTimeComplexity ?? ""), ("$es", q.ExpectedSpaceComplexity ?? ""),
                ("$psc", q.ProvideStarterCode ? 1 : 0));
        }

        Sql.Exec(conn, tx, "DELETE FROM QuestionOptions WHERE QuestionId=$id", ("$id", q.Id));
        if (q.Type == QuestionType.MultipleChoice && q.Options != null)
        {
            for (int i = 0; i < q.Options.Count; i++)
            {
                Sql.Exec(conn, tx,
                    "INSERT INTO QuestionOptions (QuestionId, OptionText, IsCorrect) VALUES ($q, $t, $c)",
                    ("$q", q.Id), ("$t", q.Options[i] ?? ""), ("$c", i == q.CorrectOptionIndex ? 1 : 0));
            }
        }

        Sql.Exec(conn, tx, "DELETE FROM TestCases WHERE QuestionId=$id", ("$id", q.Id));
        if (q.TestCases != null)
        {
            foreach (var tc in q.TestCases)
            {
                Sql.Exec(conn, tx,
                    "INSERT INTO TestCases (QuestionId, Input, ExpectedOutput) VALUES ($q, $i, $o)",
                    ("$q", q.Id), ("$i", tc.Input ?? ""), ("$o", tc.ExpectedOutput ?? ""));
            }
        }
    }

    /// <summary>Sınavı siler. Dikkat: sınavın soru bağlantıları ve öğrenci gönderimleri de silinir.</summary>
    public void Delete(int id)
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            Sql.Exec(conn, null, "DELETE FROM Exams WHERE Id=$id", ("$id", id));
        }
    }
}

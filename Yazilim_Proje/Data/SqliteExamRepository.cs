using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Data;

/// <summary>Sınavlar (SQLite). Exam.QuestionIds ve QuestionPoints, ExamQuestions tablosundan sıraya göre okunur.</summary>
public class SqliteExamRepository : IExamRepository
{
    private const double DefaultPoints = 10;

    public SqliteExamRepository() => DbConnectionFactory.EnsureInitialized();

    public IReadOnlyList<Exam> GetAll()
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            var list = new List<Exam>();

            using (var cmd = Sql.Cmd(conn, null,
                "SELECT Id, Title, DurationMinutes, StartTime, EndTime, IsPublished, IsStarted, IsInstructorStarted FROM Exams ORDER BY Id"))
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
                        IsInstructorStarted = !r.IsDBNull(7) && r.GetInt32(7) != 0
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

            Sql.Exec(conn, tx,
                "INSERT INTO Exams (Title, DurationMinutes, CreatedBy, StartTime, EndTime, IsPublished, IsStarted, IsInstructorStarted) " +
                "VALUES ($t, $d, $c, $st, $et, $pub, $strt, $inst)",
                ("$t", e.Title),
                ("$d", e.DurationMinutes),
                ("$c", createdBy),
                ("$st", string.IsNullOrWhiteSpace(e.StartTime) ? null : e.StartTime),
                ("$et", string.IsNullOrWhiteSpace(e.EndTime) ? null : e.EndTime),
                ("$pub", e.IsPublished ? 1 : 0),
                ("$strt", e.IsStarted ? 1 : 0),
                ("$inst", e.IsInstructorStarted ? 1 : 0));

            e.Id = Sql.LastId(conn, tx);

            var distinctIds = e.QuestionIds.Distinct().ToList();
            double defaultEqualPoint = distinctIds.Count > 0 ? Math.Round(100.0 / distinctIds.Count, 2) : DefaultPoints;

            int order = 0;
            foreach (var qid in distinctIds)
            {
                double pts = e.QuestionPoints.TryGetValue(qid, out var customPts) && customPts > 0
                    ? customPts
                    : defaultEqualPoint;
                Sql.Exec(conn, tx,
                    "INSERT INTO ExamQuestions (ExamId, QuestionId, OrderNo, Points) VALUES ($e, $q, $o, $p)",
                    ("$e", e.Id), ("$q", qid), ("$o", order++), ("$p", pts));
            }

            tx.Commit();
        }
    }

    /// <summary>Sınavı ve seçili soru listesini günceller.</summary>
    public void Update(Exam e)
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            using var tx = conn.BeginTransaction();

            Sql.Exec(conn, tx,
                "UPDATE Exams SET Title=$t, DurationMinutes=$d, StartTime=$st, EndTime=$et, " +
                "IsPublished=$pub, IsStarted=$strt, IsInstructorStarted=$inst WHERE Id=$id",
                ("$t", e.Title),
                ("$d", e.DurationMinutes),
                ("$st", string.IsNullOrWhiteSpace(e.StartTime) ? null : e.StartTime),
                ("$et", string.IsNullOrWhiteSpace(e.EndTime) ? null : e.EndTime),
                ("$pub", e.IsPublished ? 1 : 0),
                ("$strt", e.IsStarted ? 1 : 0),
                ("$inst", e.IsInstructorStarted ? 1 : 0),
                ("$id", e.Id));

            Sql.Exec(conn, tx, "DELETE FROM ExamQuestions WHERE ExamId=$id", ("$id", e.Id));

            var distinctIds = e.QuestionIds.Distinct().ToList();
            double defaultEqualPoint = distinctIds.Count > 0 ? Math.Round(100.0 / distinctIds.Count, 2) : DefaultPoints;

            int order = 0;
            foreach (var qid in distinctIds)
            {
                double pts = e.QuestionPoints.TryGetValue(qid, out var customPts) && customPts > 0
                    ? customPts
                    : defaultEqualPoint;
                Sql.Exec(conn, tx,
                    "INSERT INTO ExamQuestions (ExamId, QuestionId, OrderNo, Points) VALUES ($e, $q, $o, $p)",
                    ("$e", e.Id), ("$q", qid), ("$o", order++), ("$p", pts));
            }

            tx.Commit();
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

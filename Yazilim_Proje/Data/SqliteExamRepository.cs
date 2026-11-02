using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Data;

/// <summary>Sınavlar (SQLite). Exam.QuestionIds, ExamQuestions tablosundan sıraya göre okunur.</summary>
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

            using (var cmd = Sql.Cmd(conn, null, "SELECT Id, Title, DurationMinutes FROM Exams ORDER BY Id"))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read())
                    list.Add(new Exam { Id = r.GetInt32(0), Title = r.GetString(1), DurationMinutes = r.GetInt32(2) });
            }

            foreach (var e in list)
            {
                using var cmd = Sql.Cmd(conn, null,
                    "SELECT QuestionId FROM ExamQuestions WHERE ExamId=$id ORDER BY OrderNo", ("$id", e.Id));
                using var r = cmd.ExecuteReader();
                while (r.Read()) e.QuestionIds.Add(r.GetInt32(0));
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
                "INSERT INTO Exams (Title, DurationMinutes, CreatedBy) VALUES ($t, $d, $c)",
                ("$t", e.Title), ("$d", e.DurationMinutes), ("$c", createdBy));
            e.Id = Sql.LastId(conn, tx);

            int order = 0;
            foreach (var qid in e.QuestionIds.Distinct())
                Sql.Exec(conn, tx,
                    "INSERT INTO ExamQuestions (ExamId, QuestionId, OrderNo, Points) VALUES ($e, $q, $o, $p)",
                    ("$e", e.Id), ("$q", qid), ("$o", order++), ("$p", DefaultPoints));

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
                "UPDATE Exams SET Title=$t, DurationMinutes=$d WHERE Id=$id",
                ("$t", e.Title), ("$d", e.DurationMinutes), ("$id", e.Id));

            Sql.Exec(conn, tx, "DELETE FROM ExamQuestions WHERE ExamId=$id", ("$id", e.Id));

            int order = 0;
            foreach (var qid in e.QuestionIds.Distinct())
                Sql.Exec(conn, tx,
                    "INSERT INTO ExamQuestions (ExamId, QuestionId, OrderNo, Points) VALUES ($e, $q, $o, $p)",
                    ("$e", e.Id), ("$q", qid), ("$o", order++), ("$p", DefaultPoints));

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

using Microsoft.Data.Sqlite;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Data;

/// <summary>
/// Soru bankası (SQLite). Question modeli birden çok tabloya dağılır:
/// Questions + QuestionOptions (şıklar) + TestCases (kodlama testleri).
/// </summary>
public class SqliteQuestionRepository : IQuestionRepository
{
    private const string SelectQuestions =
        "SELECT Id, Type, Category, Text, AnswerKey, ExpectedTime, ExpectedSpace, ProvideStarterCode, CreatedBy, IsShared, " +
        "(SELECT FullName FROM Users WHERE Users.Id = Questions.CreatedBy) FROM Questions";

    /// <summary>
    /// Eğitmenin görebildiği sorular: kendi soruları, havuzdaki sorular ve kendi sınavlarında kullandığı sorular
    /// (havuzdan alınan soru sonradan havuzdan çıkarılsa bile o sınav puanlanabilsin diye).
    /// </summary>
    private const string VisibleToInstructor =
        "(CreatedBy = $me OR IsShared = 1 OR Id IN (SELECT eq.QuestionId FROM ExamQuestions eq JOIN Exams e ON e.Id = eq.ExamId WHERE e.CreatedBy = $me))";

    public SqliteQuestionRepository() => DbConnectionFactory.EnsureInitialized();

    /// <summary>Soruları listeler. Eğitmen oturumunda kendi soruları ve havuzdaki sorular döner (bkz. <see cref="VisibleToInstructor"/>).</summary>
    public IReadOnlyList<Question> GetAll()
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            return OwnerScope.InstructorId is { } me
                ? Load(conn, $"WHERE {VisibleToInstructor} ORDER BY Id", ("$me", me))
                : Load(conn, "ORDER BY Id");
        }
    }

    public Question? GetById(int id)
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            return OwnerScope.InstructorId is { } me
                ? Load(conn, $"WHERE Id = $id AND {VisibleToInstructor}", ("$id", id), ("$me", me)).FirstOrDefault()
                : Load(conn, "WHERE Id = $id", ("$id", id)).FirstOrDefault();
        }
    }

    /// <summary>
    /// Verilen soru metniyle (Türkçe büyük/küçük harf ve satır sonu duyarsız) eşleşen
    /// ve dolu bir AnswerKey değerine sahip soru kaydını veritabanında arar.
    /// </summary>
    public static string FindAnswerKeyByQuestionText(string? questionText)
    {
        if (string.IsNullOrWhiteSpace(questionText))
            return "";

        string target = NormalizeQuestionTextForLookup(questionText);
        lock (DbConnectionFactory.SyncRoot)
        {
            try
            {
                using var conn = DbConnectionFactory.Open();
                using var cmd = Sql.Cmd(conn, null,
                    "SELECT Text, AnswerKey FROM Questions WHERE trim(COALESCE(AnswerKey, '')) <> '' ORDER BY Id DESC");
                using var r = cmd.ExecuteReader();
                var trComparer = StringComparer.Create(new System.Globalization.CultureInfo("tr-TR"), true);
                while (r.Read())
                {
                    string candidateText = NormalizeQuestionTextForLookup(r.IsDBNull(0) ? "" : r.GetString(0));
                    if (trComparer.Equals(candidateText, target))
                    {
                        return r.IsDBNull(1) ? "" : r.GetString(1).Trim();
                    }
                }
                return "";
            }
            catch
            {
                return "";
            }
        }
    }

    private static string NormalizeQuestionTextForLookup(string text)
        => (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();

    /// <summary>
    /// Klasik soru için geçerli cevap anahtarını sırayla çözer:
    /// 1) question.AnswerKey
    /// 2) answer.AnswerKey (FallbackAnswerKey)
    /// 3) Questions tablosunda aynı QuestionText'e sahip dolu AnswerKey kaydı.
    /// </summary>
    public static string ResolveEffectiveAnswerKey(Question? question, Answer? answer)
    {
        if (!string.IsNullOrWhiteSpace(question?.AnswerKey))
            return question!.AnswerKey.Trim();

        if (!string.IsNullOrWhiteSpace(answer?.AnswerKey))
            return answer!.AnswerKey.Trim();

        string? lookupText = !string.IsNullOrWhiteSpace(question?.Text)
            ? question!.Text
            : answer?.QuestionText;

        return FindAnswerKeyByQuestionText(lookupText);
    }

    /// <summary>Soruyu, şıklarını ve test case'lerini ekler. q.Id doldurulur.</summary>
    public void Add(Question q)
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            using var tx = conn.BeginTransaction();

            object? ownerId = ResolveOwnerId(conn, tx, q.CreatedBy);
            q.CreatedBy = ownerId == null ? null : Convert.ToInt32(ownerId);

            Sql.Exec(conn, tx,
                "INSERT INTO Questions (Type, Category, Text, AnswerKey, ExpectedTime, ExpectedSpace, ProvideStarterCode, CreatedBy, IsShared) " +
                "VALUES ($ty, $ca, $te, $ak, $et, $es, $psc, $cb, $sh)",
                ("$ty", (int)q.Type), ("$ca", q.Category), ("$te", q.Text), ("$ak", q.AnswerKey),
                ("$et", q.ExpectedTimeComplexity), ("$es", q.ExpectedSpaceComplexity),
                ("$psc", q.ProvideStarterCode ? 1 : 0),
                ("$cb", ownerId), ("$sh", q.IsShared ? 1 : 0));
            q.Id = Sql.LastId(conn, tx);

            InsertOptions(conn, tx, q);
            InsertTestCases(conn, tx, q);
            tx.Commit();
        }
    }

    /// <summary>
    /// Soruyu günceller. Şıklar yerinde güncellenir (bkz. <see cref="SyncOptions"/>).
    /// </summary>
    public void Update(Question q)
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            using var tx = conn.BeginTransaction();

            if (OwnerScope.InstructorId is { } me)
            {
                var ownerObj = Sql.Scalar(conn, tx, "SELECT CreatedBy FROM Questions WHERE Id=$id", ("$id", q.Id));
                if (ownerObj != null && ownerObj != DBNull.Value && Convert.ToInt32(ownerObj) != me)
                    throw new UnauthorizedAccessException("Başka bir eğitmene ait soruyu güncelleme yetkiniz yok.");
            }

            object? ownerId = ResolveOwnerId(conn, tx, q.CreatedBy);
            if (ownerId != null)
                q.CreatedBy = Convert.ToInt32(ownerId);

            Sql.Exec(conn, tx,
                "UPDATE Questions SET Type=$ty, Category=$ca, Text=$te, AnswerKey=$ak, ExpectedTime=$et, ExpectedSpace=$es, ProvideStarterCode=$psc, CreatedBy=COALESCE($cb, CreatedBy), IsShared=$sh WHERE Id=$id",
                ("$ty", (int)q.Type), ("$ca", q.Category), ("$te", q.Text), ("$ak", q.AnswerKey),
                ("$et", q.ExpectedTimeComplexity), ("$es", q.ExpectedSpaceComplexity),
                ("$psc", q.ProvideStarterCode ? 1 : 0), ("$cb", ownerId), ("$sh", q.IsShared ? 1 : 0), ("$id", q.Id));

            SyncOptions(conn, tx, q);

            Sql.Exec(conn, tx, "DELETE FROM TestCases WHERE QuestionId=$id", ("$id", q.Id));
            InsertTestCases(conn, tx, q);
            tx.Commit();
        }
    }

    /// <summary>
    /// Soruyu siler (şıkları ve test case'leri otomatik silinir).
    /// Soru bir sınavda kullanılıyorsa veya cevaplanmışsa silinemez: InvalidOperationException fırlatır.
    /// </summary>
    public void Delete(int id)
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            try
            {
                if (OwnerScope.InstructorId is { } me)
                {
                    var ownerObj = Sql.Scalar(conn, null, "SELECT CreatedBy FROM Questions WHERE Id=$id", ("$id", id));
                    if (ownerObj != null && ownerObj != DBNull.Value && Convert.ToInt32(ownerObj) != me)
                        throw new UnauthorizedAccessException("Başka bir eğitmene ait soruyu silme yetkiniz yok.");

                    Sql.Exec(conn, null, "DELETE FROM Questions WHERE Id=$id AND (CreatedBy=$me OR CreatedBy IS NULL)",
                        ("$id", id), ("$me", me));
                }
                else
                {
                    Sql.Exec(conn, null, "DELETE FROM Questions WHERE Id=$id", ("$id", id));
                }
            }
            catch (SqliteException ex) when (Sql.IsConstraintViolation(ex))
            {
                throw new InvalidOperationException("Bu soru bir sınavda kullanıldığı için silinemez. Önce sınavı silin.", ex);
            }
        }
    }

    // ---------------- yardımcılar ----------------

    private static object? ResolveOwnerId(SqliteConnection conn, SqliteTransaction tx, int? preferredOwnerId)
    {
        int? candidate = preferredOwnerId ?? OwnerScope.InstructorId ?? AppServices.CurrentUser?.Id;
        if (!candidate.HasValue) return null;
        return Sql.Scalar(conn, tx, "SELECT Id FROM Users WHERE Id=$id", ("$id", candidate.Value));
    }

    private static List<Question> Load(SqliteConnection conn, string tail, params (string, object?)[] ps)
    {
        var list = new List<Question>();
        using (var cmd = Sql.Cmd(conn, null, $"{SelectQuestions} {tail}", ps))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                list.Add(new Question
                {
                    Id = r.GetInt32(0),
                    Type = (QuestionType)r.GetInt32(1),
                    Category = r.GetString(2),
                    Text = r.GetString(3),
                    AnswerKey = r.GetString(4),
                    ExpectedTimeComplexity = r.GetString(5),
                    ExpectedSpaceComplexity = r.GetString(6),
                    ProvideStarterCode = r.IsDBNull(7) || r.GetInt32(7) != 0,
                    CreatedBy = r.IsDBNull(8) ? null : r.GetInt32(8),
                    IsShared = !r.IsDBNull(9) && r.GetInt32(9) == 1,
                    OwnerName = r.IsDBNull(10) ? "" : r.GetString(10),
                    IsOthers = OwnerScope.InstructorId is { } me && !r.IsDBNull(8) && r.GetInt32(8) != me
                });
            }
        }

        foreach (var q in list)
        {
            (q.Options, q.CorrectOptionIndex) = ReadOptions(conn, null, q.Id);

            using var cmd = Sql.Cmd(conn, null,
                "SELECT Input, ExpectedOutput FROM TestCases WHERE QuestionId=$id ORDER BY Id", ("$id", q.Id));
            using var r = cmd.ExecuteReader();
            while (r.Read())
                q.TestCases.Add(new TestCase { Input = r.GetString(0), ExpectedOutput = r.GetString(1) });
        }
        return list;
    }

    /// <summary>Şıkları Id sırasıyla okur; doğru şıkkın sıra numarasını (0'dan) döndürür.</summary>
    private static (List<string> Options, int CorrectIndex) ReadOptions(SqliteConnection conn, SqliteTransaction? tx, int questionId)
    {
        var options = new List<string>();
        int correct = 0;
        using var cmd = Sql.Cmd(conn, tx,
            "SELECT OptionText, IsCorrect FROM QuestionOptions WHERE QuestionId=$id ORDER BY Id", ("$id", questionId));
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.GetInt32(1) == 1) correct = options.Count;
            options.Add(r.GetString(0));
        }
        return (options, correct);
    }

    private static void InsertOptions(SqliteConnection conn, SqliteTransaction tx, Question q)
    {
        if (q.Type != QuestionType.MultipleChoice) return;
        for (int i = 0; i < q.Options.Count; i++)
            Sql.Exec(conn, tx,
                "INSERT INTO QuestionOptions (QuestionId, OptionText, IsCorrect) VALUES ($q, $t, $c)",
                ("$q", q.Id), ("$t", q.Options[i]), ("$c", i == q.CorrectOptionIndex ? 1 : 0));
    }

    /// <summary>
    /// Şıkları satırları silmeden günceller. Silip yeniden eklemek, eski gönderimlerdeki "seçilen şık"
    /// bağlantısını (ON DELETE SET NULL) boşaltıp o cevapları "Boş"a çevirirdi.
    /// Şıkların yeri değiştiyse eski cevaplar aynı METNİ göstermeye devam eder.
    /// </summary>
    internal static void SyncOptions(SqliteConnection conn, SqliteTransaction tx, Question q)
    {
        var options = q.Type == QuestionType.MultipleChoice && q.Options != null ? q.Options : new List<string>();

        var old = new List<(int Id, string Text)>();
        using (var cmd = Sql.Cmd(conn, tx, "SELECT Id, OptionText FROM QuestionOptions WHERE QuestionId=$q ORDER BY Id", ("$q", q.Id)))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) old.Add((r.GetInt32(0), r.GetString(1)));

        var selected = new List<(int AnswerId, string Text)>();
        using (var cmd = Sql.Cmd(conn, tx,
            "SELECT a.Id, o.OptionText FROM Answers a JOIN QuestionOptions o ON o.Id = a.SelectedOptionId WHERE a.QuestionId=$q", ("$q", q.Id)))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) selected.Add((r.GetInt32(0), r.GetString(1)));

        var ids = new List<int>();
        for (int i = 0; i < options.Count; i++)
        {
            int correct = i == q.CorrectOptionIndex ? 1 : 0;
            if (i < old.Count)
            {
                Sql.Exec(conn, tx, "UPDATE QuestionOptions SET OptionText=$t, IsCorrect=$c WHERE Id=$id",
                    ("$t", options[i] ?? ""), ("$c", correct), ("$id", old[i].Id));
                ids.Add(old[i].Id);
            }
            else
            {
                Sql.Exec(conn, tx, "INSERT INTO QuestionOptions (QuestionId, OptionText, IsCorrect) VALUES ($q, $t, $c)",
                    ("$q", q.Id), ("$t", options[i] ?? ""), ("$c", correct));
                ids.Add(Sql.LastId(conn, tx));
            }
        }

        foreach (var (answerId, text) in selected)
        {
            int moved = options.IndexOf(text);
            if (moved >= 0)
                Sql.Exec(conn, tx, "UPDATE Answers SET SelectedOptionId=$o WHERE Id=$id", ("$o", ids[moved]), ("$id", answerId));
        }

        foreach (var (id, _) in old.Skip(options.Count))
            Sql.Exec(conn, tx, "DELETE FROM QuestionOptions WHERE Id=$id", ("$id", id));
    }

    private static void InsertTestCases(SqliteConnection conn, SqliteTransaction tx, Question q)
    {
        if (q.TestCases == null) return;
        foreach (var tc in q.TestCases)
            Sql.Exec(conn, tx,
                "INSERT INTO TestCases (QuestionId, Input, ExpectedOutput) VALUES ($q, $i, $o)",
                ("$q", q.Id), ("$i", tc.Input ?? ""), ("$o", tc.ExpectedOutput ?? ""));
    }
}

using Microsoft.Data.Sqlite;

namespace ProgLab.Data;

/// <summary>Veritabanı ilk kez oluşturulduğunda (Users tablosu boşken) örnek kullanıcı, soru ve sınav kayıtlarını ekler.</summary>
internal static class SeedData
{
    public static void Run(SqliteConnection conn)
    {
        using (var check = conn.CreateCommand())
        {
            check.CommandText = "SELECT COUNT(*) FROM Users";
            if ((long)check.ExecuteScalar()! > 0) return;
        }

        using var tx = conn.BeginTransaction();

        // Varsayılan demo hesapları (Id 1 = eğitmen, 2..4 = öğrenci)
        AddUser(conn, tx, "hoca",     "123", "Örnek Eğitmen", 0, null,  "hoca@proglab.local");
        AddUser(conn, tx, "ogrenci",  "123", "Örnek Öğrenci", 1, "230001", "ogrenci@proglab.local");
        AddUser(conn, tx, "ogrenci2", "123", "Ayşe Yılmaz",   1, "230002", "ayse.yilmaz@proglab.local");
        AddUser(conn, tx, "ogrenci3", "123", "Mehmet Demir",  1, "230003", "mehmet.demir@proglab.local");
        AddUser(conn, tx, "hoca2",    "123", "Örnek Eğitmen 2", 0, null, "hoca2@proglab.local"); // kendi boş soru bankasıyla başlar
        AddUser(conn, tx, "admin",    "123", "Sistem Yöneticisi", 0, null, "admin@proglab.local", isAdmin: true);

        long q1 = AddQuestion(conn, tx, 0, "Genel", "C dilinde int türü genellikle kaç bayttır?", "", "", "");
        AddOptions(conn, tx, q1, 2, "1", "2", "4", "16");

        long q2 = AddQuestion(conn, tx, 0, "Algoritma", "İkili aramanın (binary search) zaman karmaşıklığı nedir?", "", "", "");
        AddOptions(conn, tx, q2, 1, "O(1)", "O(log n)", "O(n)", "O(n²)");

        long q3 = AddQuestion(conn, tx, 2, "Diziler", "Girdi olarak verilen n sayının toplamını yazdıran C programını yazın.", "", "O(n)", "O(1)");
        Exec(conn, tx, "INSERT INTO TestCases (QuestionId, Input, ExpectedOutput) VALUES ($q, $i, $o)",
             ("$q", q3), ("$i", "3\n1 2 3"), ("$o", "6"));

        AddQuestion(conn, tx, 1, "Genel", "Yığın (stack) ile kuyruk (queue) arasındaki farkı açıklayın.",
                    "Yığın LIFO, kuyruk FIFO çalışır.", "", "");

        Exec(conn, tx, "INSERT INTO Exams (Title, DurationMinutes, CreatedBy) VALUES ('Örnek Vize', 20, 1)");
        long examId = LastId(conn, tx);
        int order = 0;
        foreach (var qid in new[] { q1, q2, q3 })
            Exec(conn, tx, "INSERT INTO ExamQuestions (ExamId, QuestionId, OrderNo) VALUES ($e, $q, $o)",
                 ("$e", examId), ("$q", qid), ("$o", order++));

        tx.Commit();
    }

    private static void AddUser(SqliteConnection c, SqliteTransaction t, string username, string password,
                                string fullName, int role, string? studentNumber, string? email, bool isAdmin = false)
    {
        var (hash, salt) = PasswordHasher.Hash(password);
        Exec(c, t, "INSERT INTO Users (Username, PasswordHash, Salt, FullName, Role, ClassName, Email, IsAdmin) VALUES ($u, $h, $s, $f, $r, $c, $e, $a)",
             ("$u", username), ("$h", hash), ("$s", salt), ("$f", fullName), ("$r", role), ("$c", studentNumber), ("$e", email), ("$a", isAdmin ? 1 : 0));
    }

    private static long AddQuestion(SqliteConnection c, SqliteTransaction t, int type, string category, string text,
                                    string answerKey, string expTime, string expSpace)
    {
        Exec(c, t, "INSERT INTO Questions (Type, Category, Text, AnswerKey, ExpectedTime, ExpectedSpace, CreatedBy, IsShared) VALUES ($ty, $ca, $te, $a, $et, $es, 1, 1)",
             ("$ty", type), ("$ca", category), ("$te", text), ("$a", answerKey), ("$et", expTime), ("$es", expSpace));
        return LastId(c, t);
    }

    private static void AddOptions(SqliteConnection c, SqliteTransaction t, long questionId, int correctIndex, params string[] options)
    {
        for (int i = 0; i < options.Length; i++)
            Exec(c, t, "INSERT INTO QuestionOptions (QuestionId, OptionText, IsCorrect) VALUES ($q, $o, $ok)",
                 ("$q", questionId), ("$o", options[i]), ("$ok", i == correctIndex ? 1 : 0));
    }

    private static long LastId(SqliteConnection c, SqliteTransaction t)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = t;
        cmd.CommandText = "SELECT last_insert_rowid()";
        return (long)cmd.ExecuteScalar()!;
    }

    private static void Exec(SqliteConnection c, SqliteTransaction t, string sql, params (string Name, object? Value)[] ps)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = t;
        cmd.CommandText = sql;
        foreach (var (name, value) in ps) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }
}

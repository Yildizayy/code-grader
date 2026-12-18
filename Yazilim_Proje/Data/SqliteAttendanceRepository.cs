using Microsoft.Data.Sqlite;
using ProgLab.Models;

namespace ProgLab.Data;

/// <summary>
/// Sınav yoklaması: sınav sürerken sunucuya bağlanan her öğrenci kaydedilir; gönderim gelince "Teslim",
/// bağlantı koparsa "Koptu" olur. Sınav bittiğinde göndermeyenler buradan bulunur.
/// </summary>
public static class SqliteAttendanceRepository
{
    /// <summary>Öğrenciyi bilgisayarlar arasında ayırt eden anahtar: kullanıcı adı; yoksa ad + numara.</summary>
    public static string KeyOf(string? username, string? fullName, string? studentNumber)
        => !string.IsNullOrWhiteSpace(username)
            ? username.Trim().ToLowerInvariant()
            : $"{(fullName ?? "").Trim()}|{(studentNumber ?? "").Trim()}".ToLowerInvariant();

    /// <summary>Öğrenci sınav sırasında bağlandı (veya yeniden bağlandı).</summary>
    public static void MarkPresent(int examId, string? username, string? fullName, string? studentNumber)
    {
        string key = KeyOf(username, fullName, studentNumber);
        if (key == "|") return; // kimliği bilinmeyen bağlantı
        Run(conn => Sql.Exec(conn, null,
            "INSERT INTO ExamAttendance (ExamId, StudentKey, FullName, StudentNumber, Username, FirstSeenAt, LastSeenAt, Status) " +
            "VALUES ($e, $k, $n, $no, $u, $t, $t, $s) " +
            "ON CONFLICT(ExamId, StudentKey) DO UPDATE SET LastSeenAt = $t, " +
            "FullName = CASE WHEN $n <> '' THEN $n ELSE FullName END, " +
            "StudentNumber = CASE WHEN $no <> '' THEN $no ELSE StudentNumber END, " +
            "Status = CASE WHEN Status = 'Koptu' THEN 'Sınavda' ELSE Status END",
            Args(examId, key, username, fullName, studentNumber, ExamAttendance.InExam)));
    }

    /// <summary>Teslim etmemiş öğrencinin bağlantısı koptu.</summary>
    public static void MarkDisconnected(int examId, string? username, string? fullName, string? studentNumber)
    {
        string key = KeyOf(username, fullName, studentNumber);
        Run(conn => Sql.Exec(conn, null,
            "UPDATE ExamAttendance SET Status = 'Koptu', DisconnectCount = DisconnectCount + 1, LastSeenAt = $t " +
            "WHERE ExamId = $e AND StudentKey = $k AND Status = 'Sınavda'",
            ("$t", DbConnectionFactory.ToDb(DateTime.Now)), ("$e", examId), ("$k", key)));
    }

    /// <summary>Gönderim kabul edildi.</summary>
    public static void MarkSubmitted(int examId, string? username, string? fullName, string? studentNumber, bool automatic)
        => SetFinal(examId, username, fullName, studentNumber, automatic ? ExamAttendance.AutoSubmitted : ExamAttendance.Submitted, submittedAt: true);

    /// <summary>Süre bittikten sonra gelen gönderim reddedildi (önceden teslim ettiyse durum değişmez).</summary>
    public static void MarkLate(int examId, string? username, string? fullName, string? studentNumber)
        => SetFinal(examId, username, fullName, studentNumber, ExamAttendance.Late, submittedAt: false);

    private static void SetFinal(int examId, string? username, string? fullName, string? studentNumber, string status, bool submittedAt)
    {
        string key = KeyOf(username, fullName, studentNumber);
        if (key == "|") return;
        Run(conn => Sql.Exec(conn, null,
            "INSERT INTO ExamAttendance (ExamId, StudentKey, FullName, StudentNumber, Username, FirstSeenAt, LastSeenAt, Status, SubmittedAt) " +
            "VALUES ($e, $k, $n, $no, $u, $t, $t, $s, $st) " +
            "ON CONFLICT(ExamId, StudentKey) DO UPDATE SET LastSeenAt = $t, " +
            "Status = CASE WHEN $s = 'Geç' AND Status IN ('Teslim', 'Otomatik') THEN Status ELSE $s END, " +
            "SubmittedAt = COALESCE($st, SubmittedAt)",
            Args(examId, key, username, fullName, studentNumber, status)
                .Append(("$st", submittedAt ? DbConnectionFactory.ToDb(DateTime.Now) : null)).ToArray()));
    }

    public static List<ExamAttendance> GetByExam(int examId)
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            using var cmd = Sql.Cmd(conn, null,
                "SELECT ExamId, StudentKey, FullName, StudentNumber, Username, FirstSeenAt, LastSeenAt, DisconnectCount, Status, SubmittedAt " +
                "FROM ExamAttendance WHERE ExamId = $e ORDER BY FullName", ("$e", examId));
            using var r = cmd.ExecuteReader();
            var list = new List<ExamAttendance>();
            while (r.Read())
            {
                list.Add(new ExamAttendance
                {
                    ExamId = r.GetInt32(0),
                    StudentKey = r.GetString(1),
                    FullName = r.GetString(2),
                    StudentNumber = r.GetString(3),
                    Username = r.GetString(4),
                    FirstSeenAt = DbConnectionFactory.FromDb(r.GetString(5)),
                    LastSeenAt = DbConnectionFactory.FromDb(r.GetString(6)),
                    DisconnectCount = r.GetInt32(7),
                    Status = r.GetString(8),
                    SubmittedAt = r.IsDBNull(9) ? null : DbConnectionFactory.FromDb(r.GetString(9))
                });
            }
            return list;
        }
    }

    private static (string, object?)[] Args(int examId, string key, string? username, string? fullName, string? studentNumber, string status)
        => new (string, object?)[]
        {
            ("$e", examId), ("$k", key), ("$n", (fullName ?? "").Trim()), ("$no", (studentNumber ?? "").Trim()),
            ("$u", (username ?? "").Trim()), ("$t", DbConnectionFactory.ToDb(DateTime.Now)), ("$s", status)
        };

    private static void Run(Action<SqliteConnection> action)
    {
        try
        {
            lock (DbConnectionFactory.SyncRoot)
            {
                using var conn = DbConnectionFactory.Open();
                action(conn);
            }
        }
        catch (SqliteException)
        {
            // Yoklama yazılamaması (ör. sınav başka bilgisayarda silinmiş) sınav akışını durdurmamalı
        }
    }
}

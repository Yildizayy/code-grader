using Microsoft.Data.Sqlite;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Data;

/// <summary>
/// Eğitmene özel veri: her eğitmen yalnızca kendi eklediği soruları, kendi sınavlarını ve o sınavların
/// gönderimlerini listeler. Repository'lerin GetAll metotları bu kapsamı kullanır.
/// Öğrenci oturumunda (veya oturum yokken) kapsam uygulanmaz.
/// </summary>
internal static class OwnerScope
{
    /// <summary>Oturum açmış eğitmenin Id'si; eğitmen oturumu yoksa veya yönetici girdiyse (her şeyi görür) null.</summary>
    public static int? InstructorId
        => AppServices.CurrentUser is { Role: UserRole.Instructor, IsAdmin: false } user ? user.Id : null;

    /// <summary>Log ekranı için kapsam: eğitmen kendi loglarını görür, yönetici hepsini (null).</summary>
    public static int? LogOwnerId => AppServices.IsAdmin ? null : InstructorId;

    /// <summary>
    /// Veritabanı ekranı için tablo filtresi: eğitmen, diğer eğitmenlerin soru, sınav ve gönderim satırlarını görmez.
    /// Kapsam yoksa veya tablo eğitmene özel değilse boş metin döner.
    /// </summary>
    public static string TableFilter(string table)
    {
        if (AppServices.IsAdmin || InstructorId is not { } me) return "";

        string questions = $"SELECT Id FROM Questions WHERE CreatedBy = {me} OR IsShared = 1";
        string exams = $"SELECT Id FROM Exams WHERE CreatedBy = {me}";
        string submissions = $"SELECT Id FROM Submissions WHERE ExamId IN ({exams})";
        return table switch
        {
            "Questions" => $" WHERE CreatedBy = {me} OR IsShared = 1",
            "Exams" => $" WHERE CreatedBy = {me}",
            "QuestionOptions" or "TestCases" => $" WHERE QuestionId IN ({questions})",
            "ExamQuestions" or "Submissions" or "ExamAttendance" => $" WHERE ExamId IN ({exams})",
            "Answers" => $" WHERE SubmissionId IN ({submissions})",
            "CodeResults" => $" WHERE AnswerId IN (SELECT Id FROM Answers WHERE SubmissionId IN ({submissions}))",
            "Logs" => $" WHERE UserId = {me}",
            _ => ""
        };
    }

    /// <summary>
    /// Yalnızca sahipsiz kalmış (CreatedBy IS NULL) yerel başlangıç/taslak soru ve sınavlarını ilk eğitmene bağlar.
    /// Ağ üzerinden öğrenci makinesine önbelleklenen yayınlanmış sınavlar (IsPublished = 1) ve yalnızca onlara bağlı
    /// sorular yanlışlıkla başka bir eğitmene atanmaz.
    /// </summary>
    public static void AssignOrphans(SqliteConnection conn)
    {
        var firstInstructor = Sql.Scalar(conn, null, "SELECT MIN(Id) FROM Users WHERE Role = 0");
        if (firstInstructor == null || firstInstructor == DBNull.Value)
            return;

        Sql.Exec(conn, null,
            "UPDATE Exams SET CreatedBy = $inst WHERE CreatedBy IS NULL AND IsPublished = 0",
            ("$inst", firstInstructor));

        Sql.Exec(conn, null,
            "UPDATE Questions SET CreatedBy = $inst WHERE CreatedBy IS NULL AND Id NOT IN " +
            "(SELECT DISTINCT eq.QuestionId FROM ExamQuestions eq JOIN Exams e ON e.Id = eq.ExamId WHERE e.CreatedBy IS NULL AND e.IsPublished = 1)",
            ("$inst", firstInstructor));
    }
}

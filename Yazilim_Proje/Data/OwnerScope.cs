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
    /// <summary>Oturum açmış eğitmenin Id'si; eğitmen oturumu yoksa null.</summary>
    public static int? InstructorId
        => AppServices.CurrentUser is { Role: UserRole.Instructor } user ? user.Id : null;

    /// <summary>
    /// Veritabanı ekranı için tablo filtresi: eğitmen, diğer eğitmenlerin soru, sınav ve gönderim satırlarını görmez.
    /// Kapsam yoksa veya tablo eğitmene özel değilse boş metin döner.
    /// </summary>
    public static string TableFilter(string table)
    {
        if (InstructorId is not { } me) return "";

        string questions = $"SELECT Id FROM Questions WHERE CreatedBy = {me}";
        string exams = $"SELECT Id FROM Exams WHERE CreatedBy = {me}";
        string submissions = $"SELECT Id FROM Submissions WHERE ExamId IN ({exams})";
        return table switch
        {
            "Questions" or "Exams" => $" WHERE CreatedBy = {me}",
            "QuestionOptions" or "TestCases" => $" WHERE QuestionId IN ({questions})",
            "ExamQuestions" or "Submissions" => $" WHERE ExamId IN ({exams})",
            "Answers" => $" WHERE SubmissionId IN ({submissions})",
            "CodeResults" => $" WHERE AnswerId IN (SELECT Id FROM Answers WHERE SubmissionId IN ({submissions}))",
            _ => ""
        };
    }

    /// <summary>
    /// Sahibi kayıtlı olmayan eski soru ve sınavları ilk eğitmene bağlar.
    /// Yapılmazsa bu kayıtlar hiçbir eğitmenin listesinde görünmezdi.
    /// </summary>
    public static void AssignOrphans(SqliteConnection conn)
    {
        foreach (var table in new[] { "Questions", "Exams" })
        {
            Sql.Exec(conn, null,
                $"UPDATE {table} SET CreatedBy = (SELECT MIN(Id) FROM Users WHERE Role = 0) WHERE CreatedBy IS NULL");
        }
    }
}

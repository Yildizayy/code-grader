using System.Text.RegularExpressions;
using ProgLab.Models;

namespace ProgLab.ViewModels.Instructor;

/// <summary>Sınav filtresindeki seçenek; Exam null ise "Tüm Sınavlarım".</summary>
public sealed record ExamChoice(Exam? Exam, string? AllLabel = null, string? Owner = null)
{
    public string Title => Exam == null
        ? AllLabel ?? "Tüm Sınavlarım"
        : $"{Exam.Title} (#{Exam.Id}){(string.IsNullOrWhiteSpace(Owner) ? "" : $" · {Owner}")}";
}

/// <summary>Yöneticinin log ekranındaki kullanıcı filtresi seçeneği.</summary>
public sealed record UserChoice(UserChoice.ChoiceKind Kind, int? UserId, string Label)
{
    public enum ChoiceKind { All, Anonymous, User }
}

/// <summary>Log kayıtlarını işlem metnine göre türlere ayırır ve bir sınava ait olup olmadığını bulur.</summary>
public static class LogCategories
{
    public const string Any = "Tüm Kayıtlar";
    public const string Submissions = "Sınav Gönderimleri";
    public const string Exams = "Sınav İşlemleri";
    public const string Code = "Kod Değerlendirme";
    public const string Questions = "Soru Bankası";
    public const string Network = "Öğrenci Bağlantıları";
    public const string Session = "Oturum ve Güvenlik";
    public const string Other = "Diğer";

    public static readonly string[] All = { Any, Submissions, Exams, Code, Questions, Network, Session, Other };

    public static string Of(LogEntry log)
    {
        string a = log.Action;
        bool Has(string s) => a.Contains(s, StringComparison.OrdinalIgnoreCase);

        if (Has("gönderim") || Has("cevap toplama") || Has("göndermeyen")) return Submissions;
        if (Has("kod ")|| Has("kodlar")) return Code;
        if (a.StartsWith("Sınav", StringComparison.OrdinalIgnoreCase)) return Exams;
        if (a.StartsWith("Soru", StringComparison.OrdinalIgnoreCase)) return Questions;
        if (Has("giriş") || Has("çıkış") || Has("yetkisiz") || Has("kaydol") || Has("rol uyuşmazlığı") || Has("şifre"))
            return Session;
        if (Has("öğrenci") || Has("sunucu") || Has("ağ ") || Has("bağlan")) return Network;
        return Other;
    }

    /// <summary>Log metni bu sınavdan söz ediyor mu? ("[ID: 5]", "Sınav #5", "(No:5)" veya "[Sınav: Başlık]")</summary>
    public static bool MentionsExam(LogEntry log, Exam exam)
    {
        string text = $"{log.Action}: {log.Detail}";
        if (log.Action.StartsWith("Soru", StringComparison.OrdinalIgnoreCase))
            return false; // Soru kayıtlarındaki "[ID: ...]" soru numarasıdır, sınav değil

        return Regex.IsMatch(text, $@"\[ID: {exam.Id}\]|Sınav #{exam.Id}\b|\(No:{exam.Id}\)") ||
               (!string.IsNullOrWhiteSpace(exam.Title) &&
                text.Contains($"[Sınav: {exam.Title}]", StringComparison.Ordinal));
    }
}

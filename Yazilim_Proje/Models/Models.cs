namespace ProgLab.Models;

// ORTAK MODELLER: Bu dosyayı değiştirmeden önce ekibe haber verin (Pull Request açın).

public enum UserRole { Instructor, Student }

public class User
{
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string FullName { get; set; } = "";
    public string StudentNumber { get; set; } = "";
    public string Email { get; set; } = "";
    public UserRole Role { get; set; }
}

public enum QuestionType { MultipleChoice, Classic, Coding }

public class TestCase
{
    public string Input { get; set; } = "";
    public string ExpectedOutput { get; set; } = "";
}

public class Question
{
    public int Id { get; set; }
    public QuestionType Type { get; set; }
    public string Category { get; set; } = "";
    public string Text { get; set; } = "";

    // Çoktan seçmeli
    public List<string> Options { get; set; } = new();
    public int CorrectOptionIndex { get; set; }

    // Klasik soru / Kodlama sorusu cevap anahtarı metni
    public string AnswerKey { get; set; } = "";

    // Kodlama sorusu (FİNAL)
    public List<TestCase> TestCases { get; set; } = new();
    public string ExpectedTimeComplexity { get; set; } = "";   // örn. "O(n log n)"
    public string ExpectedSpaceComplexity { get; set; } = "";  // örn. "O(n)"

    public string DisplayText
    {
        get
        {
            if (Type != QuestionType.MultipleChoice || Options == null || Options.Count == 0)
                return Text;

            var formattedOptions = Options.Select((opt, i) =>
            {
                char letter = (char)('A' + i);
                string trimmed = opt.Trim();
                if (trimmed.StartsWith($"{letter})", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith($"{letter}.", StringComparison.OrdinalIgnoreCase))
                    return trimmed;
                return $"{letter}) {trimmed}";
            });

            return $"{Text}\n" + string.Join("   ", formattedOptions);
        }
    }

    public override string ToString() => $"[{Type}] {Text}";
}

public class Exam
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public int DurationMinutes { get; set; } = 30;
    public List<int> QuestionIds { get; set; } = new();
    public List<Question> Questions { get; set; } = new();
    public string StartTime { get; set; } = "";
    public string EndTime { get; set; } = "";
    public bool IsPublished { get; set; }
    public bool IsStarted { get; set; }
    public bool IsInstructorStarted { get; set; }

    /// <summary>Kodlama soruları için eğitmenin bu sınava özel belirlediği puan ağırlıkları (Exams.Weight* sütunları).</summary>
    public ScoreWeights Weights { get; set; } = new();

    public string StartModeText => IsInstructorStarted ? "Hoca Başlatır" : "Öğrenciler Başlatır";
    public string PublishStatusText => !IsPublished ? "Yayınlanmadı" : (IsStarted ? "Yayında (Başlatıldı)" : "Yayında");
    public string TimeRangeText => (!string.IsNullOrWhiteSpace(StartTime) && !string.IsNullOrWhiteSpace(EndTime))
        ? $"{StartTime} - {EndTime}"
        : $"{DurationMinutes} dk";

    public bool CanStudentClickStart => !IsInstructorStarted || IsStarted;
    public string StudentActionText => IsInstructorStarted && !IsStarted ? "Hoca Başlatacak (Bekleniyor)" : "Sınava Başla 🚀";

    /// <summary>
    /// Başlangıç ve bitiş saatine göre öğrencinin kalan sınav süresini hesaplar.
    /// Örn: 14:00 - 14:30 (30 dk) sınavına 14:10'da (10 dk geç) giren öğrencinin 20 dk süresi kalır.
    /// </summary>
    public TimeSpan CalculateRemainingTime(DateTime now)
    {
        if (TimeSpan.TryParse(StartTime, out var startTs) && TimeSpan.TryParse(EndTime, out var endTs))
        {
            var startDt = now.Date.Add(startTs);
            var endDt = now.Date.Add(endTs);
            if (endDt <= startDt)
                endDt = endDt.AddDays(1);

            var totalDuration = endDt - startDt;
            var remaining = endDt - now;

            if (remaining > totalDuration)
                return totalDuration;

            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }

        return TimeSpan.FromMinutes(DurationMinutes);
    }
}

public class Answer
{
    public int QuestionId { get; set; }
    public int SelectedOptionIndex { get; set; } = -1;
    public string Text { get; set; } = "";
    public string Code { get; set; } = "";
    public EvaluationResult? Evaluation { get; set; }
}

public class Submission
{
    public int Id { get; set; }
    public int ExamId { get; set; }
    public int StudentId { get; set; }
    public string StudentName { get; set; } = "";
    public DateTime SubmittedAt { get; set; } = DateTime.Now;
    public List<Answer> Answers { get; set; } = new();
    public double Score { get; set; }
}

public class ComplexityResult
{
    public string Time { get; set; } = "?";   // O(1), O(log n), O(n), O(n log n), O(n^2) ...
    public string Space { get; set; } = "?";
}

public class EvaluationResult
{
    public bool Compiled { get; set; }
    public string CompilerOutput { get; set; } = "";
    public int PassedTests { get; set; }
    public int TotalTests { get; set; }
    public ComplexityResult Complexity { get; set; } = new();
}

public class ScoreWeights
{
    public double TestCases { get; set; } = 0.70;
    public double TimeComplexity { get; set; } = 0.20;
    public double SpaceComplexity { get; set; } = 0.10;
}

public class LogEntry
{
    public int Id { get; set; }
    public DateTime Time { get; set; } = DateTime.Now;
    public string Action { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Message { get; set; } = "";
}

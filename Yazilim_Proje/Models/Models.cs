using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Serialization;

namespace ProgLab.Models;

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

    /// <summary>Yönetici eğitmen: eğitmen ekranlarına ek olarak Veritabanı ekranını ve tüm logları görür.</summary>
    public bool IsAdmin { get; set; }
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

    // Çoktan seçmeli soru seçenekleri
    public List<string> Options { get; set; } = new();
    public int CorrectOptionIndex { get; set; }

    // Klasik sorular için beklenen metin, kodlama soruları için referans çözüm kodu
    public string AnswerKey { get; set; } = "";

    public const string DefaultStarterCode = "#include <stdio.h>\n\nint main() {\n    \n    return 0;\n}\n";

    // Kodlama sorusu test senaryoları ve beklenen karmaşıklık sınırları
    public List<TestCase> TestCases { get; set; } = new();
    public string ExpectedTimeComplexity { get; set; } = "";   // Örn. "O(n log n)"
    public string ExpectedSpaceComplexity { get; set; } = "";  // Örn. "O(n)"
    public bool ProvideStarterCode { get; set; } = true;
    public int? CreatedBy { get; set; }

    /// <summary>Kodlama sorusunun başlangıç şablonu (ProvideStarterCode kapalıysa boş dize).</summary>
    [JsonIgnore]
    public string StarterCode => ProvideStarterCode ? DefaultStarterCode : string.Empty;

    /// <summary>Soru havuzunda mı? Havuzdaki soruyu tüm eğitmenler görür ve sınavlarında kullanabilir; yalnızca ekleyen düzenler.</summary>
    public bool IsShared { get; set; }

    /// <summary>Soruyu ekleyen eğitmenin adı (ekranda gösterim için; ağdan gelen sınavda boş olabilir).</summary>
    [JsonIgnore]
    public string OwnerName { get; set; } = "";

    /// <summary>Oturumdaki eğitmenin sorusu değilse kartta "Ekleyen: …" yazar.</summary>
    [JsonIgnore]
    public bool IsOthers { get; set; }

    [JsonIgnore]
    public string SourceText => IsOthers
        ? $"🌐 Havuz · Ekleyen: {(string.IsNullOrWhiteSpace(OwnerName) ? "başka eğitmen" : OwnerName)}"
        : IsShared ? "🌐 Havuzda (herkes görür)" : "🔒 Yalnızca ben";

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

    public override string ToString()
    {
        string typeLabel = Type switch
        {
            QuestionType.MultipleChoice => "Çoktan Seçmeli",
            QuestionType.Classic => "Klasik",
            QuestionType.Coding => "Kodlama",
            _ => Type.ToString()
        };
        return $"[{typeLabel}] {Text}";
    }
}

public class Exam : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private int _submittedStudentCount;

    public int Id { get; set; }
    public string Title { get; set; } = "";
    public int DurationMinutes { get; set; } = 30;
    public int? CreatedBy { get; set; }
    public List<int> QuestionIds { get; set; } = new();
    public List<Question> Questions { get; set; } = new();
    public Dictionary<int, double> QuestionPoints { get; set; } = new();
    public ScoreWeights Weights { get; set; } = new();
    public string? ExamDate { get; set; } = DateTime.Today.ToString("yyyy-MM-dd");
    public string StartTime { get; set; } = "";
    public string EndTime { get; set; } = "";
    public bool IsPublished { get; set; }
    public bool IsStarted { get; set; }
    public bool IsInstructorStarted { get; set; }
    public bool AutoSubmitOnTimeout { get; set; } = true;
    public bool AutoEvaluateOnSubmit { get; set; } = true;

    public string TimeoutModeText => AutoSubmitOnTimeout ? "Otomatik Gönderim" : "Manuel Gönderim";

    public string WeightsSummaryText =>
        $"Ağırlık: Test %{(int)Math.Round((Weights?.TestCases ?? 0.70) * 100)} / Zaman %{(int)Math.Round((Weights?.TimeComplexity ?? 0.20) * 100)} / Bellek %{(int)Math.Round((Weights?.SpaceComplexity ?? 0.10) * 100)}";

    public int SubmittedStudentCount
    {
        get => _submittedStudentCount;
        set
        {
            if (_submittedStudentCount != value)
            {
                _submittedStudentCount = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SubmittedStudentCount)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SubmittedStudentCountText)));
            }
        }
    }

    private string _attendanceSummary = "";
    /// <summary>Yoklama özeti, ör. "Sınavda 3 · Göndermedi 1"; boşsa kartta yalnızca teslim sayısı görünür.</summary>
    public string AttendanceSummary
    {
        get => _attendanceSummary;
        set
        {
            if (_attendanceSummary == value) return;
            _attendanceSummary = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AttendanceSummary)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SubmittedStudentCountText)));
        }
    }

    public string SubmittedStudentCountText => string.IsNullOrEmpty(AttendanceSummary)
        ? $"Teslim: {SubmittedStudentCount}"
        : $"Teslim: {SubmittedStudentCount} · {AttendanceSummary}";

    public string StartModeText => IsInstructorStarted ? "Hoca Başlatır" : "Öğrenciler Başlatır";
    public string PublishStatusText => !IsPublished ? "Yayınlanmadı" : (IsStarted ? "Yayında (Başlatıldı)" : "Yayında");
    public string ExamDateDisplayText => TryParseExamDate(ExamDate, out var d)
        ? d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
        : "Tarih yok";
    public string TimeRangeText => (!string.IsNullOrWhiteSpace(StartTime) && !string.IsNullOrWhiteSpace(EndTime))
        ? $"{StartTime} - {EndTime}"
        : $"{DurationMinutes} dk";

    public bool IsExpired => IsExpiredAt(DateTime.Now);
    public bool CanStudentClickStart => !IsExpired && (!IsInstructorStarted || IsStarted);
    public string StudentActionText => IsExpired
        ? "Süresi Doldu ⏳"
        : (IsInstructorStarted && !IsStarted ? "Hoca Başlatacak (Bekleniyor)" : "Sınava Başla 🚀");

    /// <summary>
    /// Sınavın <see cref="ExamDate"/> + <see cref="EndTime"/> birleşimine göre verilen anda süresinin dolup dolmadığını kesin olarak kontrol eder.
    /// Tarih bugünden küçükse (<c>examDate.Date &lt; now.Date</c>) veya aynı gün içinde <c>now.TimeOfDay &gt;= endTs</c> ise <c>true</c> döner.
    /// </summary>
    public bool IsExpiredAt(DateTime now)
    {
        bool hasExamDate = TryParseExamDate(ExamDate, out var examDate);
        DateTime baseDate = hasExamDate ? examDate.Date : now.Date;

        if (hasExamDate && examDate.Date < now.Date)
            return true;

        if (TimeSpan.TryParse(EndTime, out var endTs))
        {
            if (TimeSpan.TryParse(StartTime, out var startTs) && endTs <= startTs)
                return true;

            if (baseDate == now.Date && now.TimeOfDay >= endTs)
                return true;
        }

        return CalculateRemainingTime(now) <= TimeSpan.Zero;
    }

    /// <summary>
    /// Sınavın planlanan tarih (<see cref="ExamDate"/>) ve bitiş saatine göre öğrencinin kalan süresini hesaplar.
    /// Geçmiş tarihli sınavlar veya aynı gün bitiş saati geçmiş sınavlar kesin olarak <see cref="TimeSpan.Zero"/> döner.
    /// </summary>
    public TimeSpan CalculateRemainingTime(DateTime now)
    {
        bool hasExamDate = TryParseExamDate(ExamDate, out var examDate);
        DateTime baseDate = hasExamDate ? examDate.Date : now.Date;

        if (hasExamDate && examDate.Date < now.Date)
            return TimeSpan.Zero;

        if (TimeSpan.TryParse(StartTime, out var startTs) && TimeSpan.TryParse(EndTime, out var endTs))
        {
            // Bitiş saati başlangıçtan küçük veya eşitse (ör. erken sonlandırma) sınav sona ermiştir
            if (endTs <= startTs)
                return TimeSpan.Zero;

            if (baseDate == now.Date && now.TimeOfDay >= endTs)
                return TimeSpan.Zero;

            var startDt = baseDate.Add(startTs);
            var endDt = baseDate.Add(endTs);
            var totalDuration = endDt - startDt;
            var remaining = endDt - now;

            if (remaining <= TimeSpan.Zero)
                return TimeSpan.Zero;

            if (remaining > totalDuration)
                return totalDuration;

            return remaining;
        }

        if (TimeSpan.TryParse(EndTime, out var onlyEndTs))
        {
            if (baseDate == now.Date && now.TimeOfDay >= onlyEndTs)
                return TimeSpan.Zero;

            var endDt = baseDate.Add(onlyEndTs);
            var remaining = endDt - now;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }

        return TimeSpan.FromMinutes(DurationMinutes);
    }

    private static bool TryParseExamDate(string? raw, out DateTime date)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            date = default;
            return false;
        }

        return DateTime.TryParseExact(
                   raw.Trim(),
                   "yyyy-MM-dd",
                   CultureInfo.InvariantCulture,
                   DateTimeStyles.None,
                   out date) ||
               DateTime.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }
}

public class Answer
{
    public int QuestionId { get; set; }
    public QuestionType? QuestionType { get; set; }
    public string Category { get; set; } = "";
    public string QuestionText { get; set; } = "";
    public string AnswerKey { get; set; } = "";
    public int SelectedOptionIndex { get; set; } = -1;
    public string Text { get; set; } = "";
    public string Code { get; set; } = "";
    public EvaluationResult? Evaluation { get; set; }

    /// <summary>Eğitmenin soru bazlı manuel olarak verdiği puan (null ise otomatik hesaplanan puan geçerlidir).</summary>
    public double? ManualScore { get; set; }

    /// <summary>Eğitmenin bu soru için eklediği puanlama notu veya gerekçesi.</summary>
    public string InstructorNote { get; set; } = "";
}

public class Submission : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private bool _isEvaluated;
    private double _score;

    public int Id { get; set; }
    public int ExamId { get; set; }
    public string ExamTitle { get; set; } = "";
    public int StudentId { get; set; }
    public string StudentName { get; set; } = "";
    public string StudentNumber { get; set; } = "";
    /// <summary>Süre bitince veya eğitmen sınavı bitirince otomatik gönderildiyse true.</summary>
    public bool IsAutoSubmitted { get; set; }
    /// <summary>Öğrencinin kullanıcı adı: bilgisayarlar arasında kimlik eşleştirmede kullanılır (StudentId yalnızca yereldir).</summary>
    public string StudentUsername { get; set; } = "";
    public DateTime SubmittedAt { get; set; } = DateTime.Now;
    public List<Answer> Answers { get; set; } = new();

    public double Score
    {
        get => _score;
        set
        {
            if (Math.Abs(_score - value) > 0.0001)
            {
                _score = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Score)));
            }
        }
    }

    public bool IsEvaluated
    {
        get => _isEvaluated;
        set
        {
            if (_isEvaluated != value)
            {
                _isEvaluated = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEvaluated)));
            }
        }
    }

    public string DisplayStudentNumber => string.IsNullOrWhiteSpace(StudentNumber) ? "-" : StudentNumber;
    public string ExamDisplayText => string.IsNullOrWhiteSpace(ExamTitle) ? $"Sınav #{ExamId}" : $"{ExamTitle} (#{ExamId})";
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
    /// <summary>Bayt cinsinden ölçülen en yüksek bellek kullanımı (ölçülmediyse null).</summary>
    public long? PeakMemory { get; set; }

    /// <summary>En uzun süren test senaryosunun çalışma süresi (ms); ölçülmediyse null.</summary>
    public long? RunTimeMs { get; set; }

    /// <summary><see cref="PeakMemory"/> için bayt birimini açıkça belirten eş anlamlı özellik (JSON serileştirmede PeakMemory ile tek alan olarak taşınır).</summary>
    [JsonIgnore]
    public long? PeakMemoryBytes
    {
        get => PeakMemory;
        set => PeakMemory = value;
    }
}

public class ScoreWeights
{
    public double TestCases { get; set; } = 0.70;
    public double TimeComplexity { get; set; } = 0.20;
    public double SpaceComplexity { get; set; } = 0.10;
}

/// <summary>Bir öğrencinin bir sınavdaki katılım (yoklama) kaydı.</summary>
public class ExamAttendance
{
    public const string InExam = "Sınavda";
    public const string Disconnected = "Koptu";
    public const string Submitted = "Teslim";
    public const string AutoSubmitted = "Otomatik";
    public const string Late = "Geç";

    public int ExamId { get; set; }
    public string StudentKey { get; set; } = "";
    public string FullName { get; set; } = "";
    public string StudentNumber { get; set; } = "";
    public string Username { get; set; } = "";
    public DateTime FirstSeenAt { get; set; }
    public DateTime LastSeenAt { get; set; }
    public int DisconnectCount { get; set; }
    public string Status { get; set; } = InExam;
    public DateTime? SubmittedAt { get; set; }

    /// <summary>Sınav bitmiş ve gönderim yoksa öğrenci "göndermedi" sayılır.</summary>
    public bool HasSubmitted => Status is Submitted or AutoSubmitted;

    /// <summary>Ekranda gösterilecek durum; sınav bittiyse "Sınavda"/"Koptu" yerine "Göndermedi".</summary>
    public string StatusText(bool examEnded) => Status switch
    {
        Submitted => "✅ Teslim etti",
        AutoSubmitted => "⏱ Otomatik teslim",
        Late => "⛔ Geç kaldı (reddedildi)",
        _ when examEnded => "⚠️ Göndermedi",
        Disconnected => "⚠️ Bağlantısı koptu",
        _ => "⏳ Sınavda"
    };

    public bool NotSubmitted(bool examEnded) => examEnded && Status is InExam or Disconnected;
}

public class LogEntry
{
    public int Id { get; set; }
    /// <summary>Logu yazan oturumun kullanıcısı; kimliksiz kayıtlarda (ör. başarısız giriş) null.</summary>
    public int? UserId { get; set; }
    public string UserLabel { get; set; } = "";
    public DateTime Time { get; set; } = DateTime.Now;
    public string Action { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Message { get; set; } = "";
}

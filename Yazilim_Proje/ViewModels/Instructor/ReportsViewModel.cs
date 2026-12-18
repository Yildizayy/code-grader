using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

/// <summary>Puan dağılımı grafiğindeki tek bir aralık çubuğu.</summary>
public class ScoreBucket
{
    public string Label { get; init; } = "";
    public int Count { get; init; }
    public double BarHeight { get; init; }
    public string Tooltip { get; init; } = "";
}

/// <summary>Soru bazında sınıf başarısı satırı.</summary>
public class QuestionReportRow
{
    public int Number { get; init; }
    public string TypeLabel { get; init; } = "";
    public string Text { get; init; } = "";
    public int CorrectCount { get; init; }
    public int Total { get; init; }
    public double Rate { get; init; }
    public string RateText => $"%{Rate * 100:0}";
    public string CountText => $"{CorrectCount} / {Total} doğru";
    public string AverageText { get; init; } = "";
    public string Detail { get; init; } = "";
    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
}

/// <summary>Öğrenci bazında rapor satırı.</summary>
public class StudentReportRow
{
    public string StudentName { get; init; } = "";
    public string StudentNumber { get; init; } = "-";
    public int CorrectCount { get; init; }
    public int QuestionCount { get; init; }
    public string CorrectText => $"{CorrectCount} / {QuestionCount}";
    public double Score { get; init; }
    public string TestsText { get; init; } = "—";
    public string TimeText { get; init; } = "—";
    public string SpaceText { get; init; } = "—";
    public string MemoryText { get; init; } = "—";
    public string RunTimeText { get; init; } = "—";
    public long RunTimeMs { get; init; }
    public DateTime SubmittedAt { get; init; }
}

/// <summary>Kodlama sorusu için ölçülen karmaşıklık sınıflarının dağılımı.</summary>
public class ComplexityDistributionRow
{
    public string Title { get; init; } = "";
    public string Expected { get; init; } = "";
    public List<ComplexityPill> Pills { get; init; } = new();
}

public class ComplexityPill
{
    public string Text { get; init; } = "";
    public bool IsExpected { get; init; }
    public bool IsMeasured { get; init; }
}

/// <summary>
/// Sınıf bazlı raporlama (Final isteri 8 / Hedef 11):
/// sınıf ortalaması, puan dağılımı, soru bazında doğru sayıları, öğrenci bazında doğruluk ve
/// karmaşıklık sonuçları; CSV olarak dışa aktarma.
/// </summary>
public class ReportsViewModel : ObservableObject, IDisposable
{
    private const double MaxBarHeight = 150;

    public ObservableCollection<Exam> Exams { get; } = new();
    public ObservableCollection<ScoreBucket> Buckets { get; } = new();
    public ObservableCollection<QuestionReportRow> QuestionRows { get; } = new();
    public ObservableCollection<StudentReportRow> StudentRows { get; } = new();
    public ObservableCollection<ComplexityDistributionRow> ComplexityRows { get; } = new();

    private Exam? _selectedExam;
    public Exam? SelectedExam
    {
        get => _selectedExam;
        set { if (Set(ref _selectedExam, value)) BuildReport(); }
    }

    private int _submissionCount;
    public int SubmissionCount { get => _submissionCount; private set => Set(ref _submissionCount, value); }

    private string _averageText = "—";
    public string AverageText { get => _averageText; private set => Set(ref _averageText, value); }

    private string _medianText = "—";
    public string MedianText { get => _medianText; private set => Set(ref _medianText, value); }

    private string _rangeText = "—";
    public string RangeText { get => _rangeText; private set => Set(ref _rangeText, value); }

    private string _passRateText = "—";
    public string PassRateText { get => _passRateText; private set => Set(ref _passRateText, value); }

    private string _passRateDetail = "";
    public string PassRateDetail { get => _passRateDetail; private set => Set(ref _passRateDetail, value); }

    private string _submissionTileDetail = "öğrenci";
    /// <summary>Gönderim kutucuğunun alt satırı: bağlanıp göndermeyen varsa sayısı.</summary>
    public string SubmissionTileDetail { get => _submissionTileDetail; private set => Set(ref _submissionTileDetail, value); }
    private int _notSubmittedCount;

    public bool HasSubmissions => SubmissionCount > 0;
    public bool HasNoSubmissions => SelectedExam != null && SubmissionCount == 0;
    public bool HasNoExams => Exams.Count == 0;
    public bool HasComplexityRows => ComplexityRows.Count > 0;

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    public ICommand RefreshCommand { get; }
    public ICommand ExportCsvCommand { get; }

    public ReportsViewModel()
    {
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Instructor)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Raporlar ekranına erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Bu ekrana yalnızca eğitmenler erişebilir.");
        }

        RefreshCommand = new RelayCommand(Reload);
        ExportCsvCommand = new RelayCommand(_ => ExportCsv(), _ => HasSubmissions);

        // Yeni gönderim gelince raporu canlı güncelle
        AppServices.SubmissionsChanged += OnSubmissionReceived;

        Reload();
    }

    private void OnSubmissionReceived(Submission _) =>
        Application.Current?.Dispatcher?.InvokeAsync(BuildReport);

    public void Dispose() => AppServices.SubmissionsChanged -= OnSubmissionReceived;

    private void Reload()
    {
        int? previous = SelectedExam?.Id;
        Exams.Clear();
        foreach (var e in AppServices.Exams.GetAll()) Exams.Add(e);
        OnPropertyChanged(nameof(HasNoExams));

        // Önceki seçimi koru; yoksa gönderimi olan en son sınavı seç
        Exam? target = previous.HasValue ? Exams.FirstOrDefault(e => e.Id == previous.Value) : null;
        if (target == null)
        {
            var examIdsWithSubs = AppServices.Submissions.GetAll().Select(s => s.ExamId).ToHashSet();
            target = Exams.LastOrDefault(e => examIdsWithSubs.Contains(e.Id)) ?? Exams.LastOrDefault();
        }

        if (ReferenceEquals(target, SelectedExam)) BuildReport();
        else SelectedExam = target;
    }

    private void BuildReport()
    {
        Buckets.Clear();
        QuestionRows.Clear();
        StudentRows.Clear();
        ComplexityRows.Clear();
        Status = "";

        var exam = SelectedExam;
        var submissions = exam == null
            ? new List<Submission>()
            : AppServices.Submissions.GetByExam(exam.Id).OrderBy(s => s.StudentName, StringComparer.CurrentCulture).ToList();

        SubmissionCount = submissions.Count;
        _notSubmittedCount = exam == null ? 0 : Data.SqliteAttendanceRepository.GetByExam(exam.Id)
            .Count(a => a.NotSubmitted(!AppServices.TcpServer.IsExamRunning(exam.Id)));
        SubmissionTileDetail = _notSubmittedCount == 0 ? "öğrenci" : $"öğrenci · {_notSubmittedCount} bağlanıp göndermedi";
        OnPropertyChanged(nameof(HasSubmissions));
        OnPropertyChanged(nameof(HasNoSubmissions));

        if (exam == null || submissions.Count == 0)
        {
            AverageText = MedianText = RangeText = PassRateText = "—";
            PassRateDetail = "";
            OnPropertyChanged(nameof(HasComplexityRows));
            return;
        }

        var byId = AppServices.Questions.GetAll().ToDictionary(q => q.Id);
        var questions = ExamAnalysis.QuestionsOf(exam, byId);

        // Her öğrenci x her soru sonucu
        var outcomes = submissions.ToDictionary(
            s => s,
            s => questions.Select(q => ExamAnalysis.Evaluate(q, s.Answers.FirstOrDefault(a => a.QuestionId == q.Id), exam.Weights)).ToList());

        // ---- Özet ----
        var scores = submissions.Select(s => s.Score).OrderBy(x => x).ToList();
        double avg = scores.Average();
        double median = scores.Count % 2 == 1
            ? scores[scores.Count / 2]
            : (scores[scores.Count / 2 - 1] + scores[scores.Count / 2]) / 2;
        int passed = scores.Count(x => x >= 50);

        AverageText = avg.ToString("0.0");
        MedianText = median.ToString("0.0");
        RangeText = $"{scores.Max():0.#} / {scores.Min():0.#}";
        PassRateText = $"%{passed * 100.0 / scores.Count:0}";
        PassRateDetail = $"{passed} / {scores.Count} öğrenci 50 ve üzeri";

        // ---- Puan dağılımı (20'lik aralıklar) ----
        var ranges = new (string Label, double Lo, double Hi)[]
        {
            ("0–19", 0, 20), ("20–39", 20, 40), ("40–59", 40, 60), ("60–79", 60, 80), ("80–100", 80, 100.0001)
        };
        var counts = ranges.Select(r => scores.Count(x => x >= r.Lo && x < r.Hi)).ToList();
        int maxCount = Math.Max(1, counts.Max());
        for (int i = 0; i < ranges.Length; i++)
        {
            Buckets.Add(new ScoreBucket
            {
                Label = ranges[i].Label,
                Count = counts[i],
                BarHeight = counts[i] == 0 ? 0 : Math.Max(6, counts[i] * MaxBarHeight / maxCount),
                Tooltip = $"{ranges[i].Label} puan aralığı: {counts[i]} öğrenci (%{counts[i] * 100.0 / scores.Count:0})"
            });
        }

        // ---- Soru bazında ----
        for (int qi = 0; qi < questions.Count; qi++)
        {
            var q = questions[qi];
            var list = outcomes.Values.Select(o => o[qi]).ToList();
            int correct = list.Count(o => o.IsCorrect);
            string detail = "";

            if (q.Type == QuestionType.Coding)
            {
                var evaluated = list.Where(o => o.HasEvaluation).ToList();
                if (evaluated.Count > 0)
                {
                    double avgTests = evaluated.Average(o => o.TestRatio);
                    int timeOk = evaluated.Count(o => o.TimeMatch == true);
                    int spaceOk = evaluated.Count(o => o.SpaceMatch == true);
                    detail = $"Ort. geçen test %{avgTests * 100:0}  ·  Zaman uyumu {timeOk}/{evaluated.Count}  ·  Yer uyumu {spaceOk}/{evaluated.Count}";
                    if (evaluated.Average(o => (double?)o.RunTimeMs) is { } avgTime)
                        detail += $"  ·  Ort. süre {ExamAnalysis.DisplayRunTime(avgTime)}";
                }
                else detail = "Kodlar henüz değerlendirilmedi";
            }
            else if (q.Type == QuestionType.Classic)
            {
                detail = $"Doğru sayılma eşiği: benzerlik ≥ %{ExamAnalysis.ClassicCorrectThreshold * 100:0}";
            }

            QuestionRows.Add(new QuestionReportRow
            {
                Number = qi + 1,
                TypeLabel = ExamAnalysis.TypeLabel(q.Type),
                Text = Shorten(q.Text, 110),
                CorrectCount = correct,
                Total = list.Count,
                Rate = list.Count == 0 ? 0 : (double)correct / list.Count,
                AverageText = $"Ort. puan %{list.Average(o => o.Fraction) * 100:0}",
                Detail = detail
            });
        }

        // ---- Öğrenci bazında ----
        foreach (var (s, list) in outcomes)
        {
            var coding = list.Where(o => o.Question.Type == QuestionType.Coding && o.HasEvaluation).ToList();
            long? runTime = coding.Max(o => o.RunTimeMs);
            StudentRows.Add(new StudentReportRow
            {
                StudentName = s.StudentName,
                StudentNumber = s.DisplayStudentNumber,
                CorrectCount = list.Count(o => o.IsCorrect),
                QuestionCount = list.Count,
                Score = s.Score,
                TestsText = coding.Count == 0 ? "—" : $"{coding.Sum(o => o.PassedTests)} / {coding.Sum(o => o.TotalTests)}",
                TimeText = coding.Count == 0 ? "—" : $"{coding.Count(o => o.TimeMatch == true)} / {coding.Count} uyumlu",
                SpaceText = coding.Count == 0 ? "—" : $"{coding.Count(o => o.SpaceMatch == true)} / {coding.Count} uyumlu",
                MemoryText = ExamAnalysis.DisplayMemory(coding.Max(o => o.PeakMemory)),
                RunTimeText = ExamAnalysis.DisplayRunTime(runTime),
                RunTimeMs = runTime ?? -1,
                SubmittedAt = s.SubmittedAt
            });
        }

        // ---- Karmaşıklık dağılımı (kodlama soruları) ----
        for (int qi = 0; qi < questions.Count; qi++)
        {
            var q = questions[qi];
            if (q.Type != QuestionType.Coding) continue;
            var list = outcomes.Values.Select(o => o[qi]).Where(o => !o.IsEmpty).ToList();

            ComplexityRows.Add(new ComplexityDistributionRow
            {
                Title = $"Soru {qi + 1} · Zaman",
                Expected = string.IsNullOrWhiteSpace(q.ExpectedTimeComplexity) ? "Belirtilmedi" : q.ExpectedTimeComplexity,
                Pills = BuildPills(list.Select(o => o.MeasuredTime), q.ExpectedTimeComplexity)
            });
            ComplexityRows.Add(new ComplexityDistributionRow
            {
                Title = $"Soru {qi + 1} · Yer",
                Expected = string.IsNullOrWhiteSpace(q.ExpectedSpaceComplexity) ? "Belirtilmedi" : q.ExpectedSpaceComplexity,
                Pills = BuildPills(list.Select(o => o.MeasuredSpace), q.ExpectedSpaceComplexity)
            });
        }
        OnPropertyChanged(nameof(HasComplexityRows));
    }

    private static List<ComplexityPill> BuildPills(IEnumerable<string> measured, string expected)
    {
        return measured
            .Select(m => ComplexityClasses.IsMeasured(m) ? m.Trim() : "Ölçülmedi")
            .GroupBy(m => m)
            .OrderByDescending(g => g.Count())
            .Select(g => new ComplexityPill
            {
                Text = $"{g.Key}  ×{g.Count()}",
                IsMeasured = g.Key != "Ölçülmedi",
                IsExpected = g.Key == expected?.Trim()
            })
            .ToList();
    }

    private static string Shorten(string text, int max)
    {
        var oneLine = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return oneLine.Length <= max ? oneLine : oneLine[..(max - 1)] + "…";
    }

    // ---------------- CSV dışa aktarma ----------------

    private void ExportCsv()
    {
        if (SelectedExam == null || !HasSubmissions) return;

        string safeTitle = string.Concat(SelectedExam.Title.Split(Path.GetInvalidFileNameChars()));
        var dlg = new SaveFileDialog
        {
            Title = "Sınıf Raporunu Kaydet",
            Filter = "CSV dosyası (*.csv)|*.csv",
            FileName = $"LabRat_Rapor_{safeTitle}_{DateTime.Now:yyyyMMdd_HHmm}.csv"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            // Türkçe Excel için ';' ayırıcı ve BOM'lu UTF-8
            var sb = new StringBuilder();
            void Row(params object?[] cells) =>
                sb.AppendLine(string.Join(";", cells.Select(c => Csv(Convert.ToString(c, CultureInfo.GetCultureInfo("tr-TR")) ?? ""))));

            Row("LabRat Sınıf Raporu");
            Row("Sınav", SelectedExam.Title);
            Row("Oluşturulma", DateTime.Now.ToString("dd.MM.yyyy HH:mm"));
            Row("Gönderim Sayısı", SubmissionCount);
            Row("Bağlanıp Göndermeyen", _notSubmittedCount);
            Row("Sınıf Ortalaması", AverageText);
            Row("Medyan", MedianText);
            Row("En Yüksek / En Düşük", RangeText);
            Row("Geçme Oranı (≥50)", PassRateText);
            sb.AppendLine();

            Row("ÖĞRENCİ BAZINDA");
            Row("Öğrenci", "Öğrenci No", "Doğru Sayısı", "Puan", "Kod Testleri", "Zaman Karmaşıklığı", "Yer Karmaşıklığı", "Çalışma Süresi", "En Yüksek Bellek", "Gönderim");
            foreach (var r in StudentRows)
                Row(r.StudentName, r.StudentNumber, r.CorrectText, r.Score.ToString("0.0"), r.TestsText, r.TimeText, r.SpaceText, r.RunTimeText, r.MemoryText, r.SubmittedAt.ToString("dd.MM.yyyy HH:mm:ss"));
            sb.AppendLine();

            Row("SORU BAZINDA");
            Row("Soru", "Tür", "Metin", "Doğru", "Başarı Oranı", "Ortalama", "Ayrıntı");
            foreach (var r in QuestionRows)
                Row(r.Number, r.TypeLabel, r.Text, r.CountText, r.RateText, r.AverageText, r.Detail);

            if (ComplexityRows.Count > 0)
            {
                sb.AppendLine();
                Row("KARMAŞIKLIK DAĞILIMI");
                Row("Soru", "Beklenen", "Ölçülen Sınıflar");
                foreach (var r in ComplexityRows)
                    Row(r.Title, r.Expected, string.Join(", ", r.Pills.Select(p => p.Text)));
            }

            File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
            AppServices.Logs.Log($"Sınıf raporu dışa aktarıldı: '{SelectedExam.Title}' -> {dlg.FileName}");
            Status = $"Rapor kaydedildi: {Path.GetFileName(dlg.FileName)}";
        }
        catch (Exception ex)
        {
            Status = $"Rapor kaydedilemedi: {ex.Message}";
        }
    }

    private static string Csv(string value)
        => value.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
}

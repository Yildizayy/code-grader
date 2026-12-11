using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

/// <summary>
/// Öğrencinin sınav kağıdındaki tek bir sorunun detaylı görünüm modeli.
/// </summary>
public class SubmissionQuestionItemViewModel
{
    public int QuestionNumber { get; init; }
    public string QuestionTypeBadge { get; init; } = "";
    public string QuestionText { get; init; } = "";
    public string StudentAnswer { get; init; } = "";
    public string CorrectAnswer { get; init; } = "";
    public bool HasCorrectAnswer => !string.IsNullOrWhiteSpace(CorrectAnswer);
    public bool IsCoding { get; init; }
    public string CompilerOutput { get; init; } = "";
    public bool HasCompilerOutput => !string.IsNullOrWhiteSpace(CompilerOutput);
    public string StatusText { get; init; } = "";
    public string StatusBackground { get; init; } = "#FFD6E3F2";
    public string StatusForeground { get; init; } = "#FF2B67A8";

    // ---- Kodlama sorusu: karmaşıklık raporu (derleme + test + karmaşıklık) ----
    public bool HasEvaluation { get; init; }
    public bool HasNoEvaluation => IsCoding && !HasEvaluation;
    public string CompileText { get; init; } = "";
    public string CompileForeground { get; init; } = "#FF556275";
    public string TestsText { get; init; } = "";
    public double TestRatio { get; init; }
    public string MeasuredTime { get; init; } = "";
    public string ExpectedTime { get; init; } = "";
    public string TimeMatchText { get; init; } = "";
    public string TimeMatchBackground { get; init; } = "#FFDEE4EB";
    public string TimeMatchForeground { get; init; } = "#FF556275";
    public string MeasuredSpace { get; init; } = "";
    public string ExpectedSpace { get; init; } = "";
    public string SpaceMatchText { get; init; } = "";
    public string SpaceMatchBackground { get; init; } = "#FFDEE4EB";
    public string SpaceMatchForeground { get; init; } = "#FF556275";
    public string QuestionScoreText { get; init; } = "";
    public string ScoreBreakdownText { get; init; } = "";
}

/// <summary>
/// KİŞİ 3: Sonuç listesi ve seçilen öğrencinin detaylı sınav kağıdı görünümü.
/// </summary>
public class ResultsViewModel : ObservableObject
{
    public ObservableCollection<Submission> Submissions { get; } = new();
    public ObservableCollection<SubmissionQuestionItemViewModel> SelectedPaperItems { get; } = new();

    private Submission? _selectedSubmission;
    public Submission? SelectedSubmission
    {
        get => _selectedSubmission;
        set
        {
            if (Set(ref _selectedSubmission, value))
            {
                OnPropertyChanged(nameof(HasSelectedSubmission));
                OnPropertyChanged(nameof(HasNoSelectedSubmission));
                BuildExamPaper(value);
            }
        }
    }

    public bool HasSelectedSubmission => SelectedSubmission != null;
    public bool HasNoSelectedSubmission => SelectedSubmission == null;

    private string _selectedExamTitle = "";
    public string SelectedExamTitle
    {
        get => _selectedExamTitle;
        set => Set(ref _selectedExamTitle, value);
    }

    private string _selectedPaperSummary = "";
    public string SelectedPaperSummary
    {
        get => _selectedPaperSummary;
        set => Set(ref _selectedPaperSummary, value);
    }

    public ICommand RefreshCommand { get; }

    public ResultsViewModel()
    {
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Instructor)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Sonuçlar ekranına erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Bu ekrana yalnızca eğitmenler erişebilir.");
        }

        RefreshCommand = new RelayCommand(Reload);

        // Ağ üzerinden yeni bir öğrenci gönderimi geldiğinde Sonuçlar ekranını canlı olarak yenile
        AppServices.TcpServer.SubmissionReceived += _ =>
        {
            System.Windows.Application.Current?.Dispatcher?.Invoke(Reload);
        };

        Reload();
    }

    private void Reload()
    {
        int? previousId = SelectedSubmission?.Id;
        Submissions.Clear();

        var allExams = AppServices.Exams.GetAll().ToDictionary(e => e.Id);
        var allSubmissions = AppServices.Submissions.GetAll();

        foreach (var s in allSubmissions)
        {
            // Eğer sınav ve sorular mevcutsa, klasik soru puanlamasıyla puanı güncelle
            if (allExams.TryGetValue(s.ExamId, out var exam))
            {
                var questions = exam.QuestionIds
                    .Select(id => AppServices.Questions.GetById(id))
                    .Where(q => q != null)
                    .Cast<Question>()
                    .ToList();

                if (questions.Count > 0)
                {
                    double recalculation = AppServices.Scoring.Score(exam, questions, s.Answers, exam.Weights ?? AppServices.Weights);
                    if (Math.Abs(s.Score - recalculation) > 0.05)
                    {
                        s.Score = recalculation;
                        try { AppServices.Submissions.Add(s); } catch { }
                    }
                }
            }

            Submissions.Add(s);
        }

        if (previousId.HasValue)
            SelectedSubmission = Submissions.FirstOrDefault(s => s.Id == previousId.Value);
    }

    private void BuildExamPaper(Submission? submission)
    {
        SelectedPaperItems.Clear();

        if (submission == null)
        {
            SelectedExamTitle = "";
            SelectedPaperSummary = "";
            return;
        }

        var exam = AppServices.Exams.GetAll().FirstOrDefault(e => e.Id == submission.ExamId);
        SelectedExamTitle = exam != null
            ? $"{exam.Title} (Sınav #{submission.ExamId})"
            : $"Sınav #{submission.ExamId}";

        SelectedPaperSummary =
            $"Öğrenci: {submission.StudentName}   |   Toplam Puan: {submission.Score:F1}   |   Gönderim: {submission.SubmittedAt:dd.MM.yyyy HH:mm:ss}";

        // Sınavdaki soru sırasını baz al; sınav silinmişse veya farklı soru varsa gönderimdeki cevapları da ekle
        var questionIds = new List<int>();
        if (exam != null)
        {
            questionIds.AddRange(exam.QuestionIds);
        }
        foreach (var ans in submission.Answers)
        {
            if (!questionIds.Contains(ans.QuestionId))
                questionIds.Add(ans.QuestionId);
        }

        int number = 1;
        foreach (var qId in questionIds)
        {
            var q = AppServices.Questions.GetById(qId);
            var a = submission.Answers.FirstOrDefault(x => x.QuestionId == qId);

            if (q == null)
            {
                SelectedPaperItems.Add(new SubmissionQuestionItemViewModel
                {
                    QuestionNumber = number++,
                    QuestionTypeBadge = "Soru",
                    QuestionText = $"Soru #{qId}",
                    StudentAnswer = a != null ? (!string.IsNullOrWhiteSpace(a.Text) ? a.Text : a.Code) : "(Cevap yok)",
                    StatusText = "Cevaplandı",
                    StatusBackground = "#FFDEE4EB",
                    StatusForeground = "#FF556275"
                });
                continue;
            }

            if (q.Type == QuestionType.MultipleChoice)
            {
                string studentChoice = "Boş Bırakıldı";
                if (a != null && a.SelectedOptionIndex >= 0 && a.SelectedOptionIndex < q.Options.Count)
                {
                    studentChoice = FormatOption(q.Options[a.SelectedOptionIndex], a.SelectedOptionIndex);
                }

                string correctChoice = (q.CorrectOptionIndex >= 0 && q.CorrectOptionIndex < q.Options.Count)
                    ? FormatOption(q.Options[q.CorrectOptionIndex], q.CorrectOptionIndex)
                    : q.AnswerKey;

                bool isEmpty = a == null || a.SelectedOptionIndex < 0;
                bool isCorrect = !isEmpty && a!.SelectedOptionIndex == q.CorrectOptionIndex;

                SelectedPaperItems.Add(new SubmissionQuestionItemViewModel
                {
                    QuestionNumber = number++,
                    QuestionTypeBadge = "Çoktan Seçmeli",
                    QuestionText = q.DisplayText,
                    StudentAnswer = studentChoice,
                    CorrectAnswer = correctChoice,
                    StatusText = isEmpty ? "— Boş" : (isCorrect ? "✓ Doğru" : "✗ Yanlış"),
                    StatusBackground = isEmpty ? "#FFF6E5CB" : (isCorrect ? "#FFD3EEDD" : "#FFF3D9D9"),
                    StatusForeground = isEmpty ? "#FFB0650A" : (isCorrect ? "#FF1E8A4F" : "#FFC73B3B")
                });
            }
            else if (q.Type == QuestionType.Classic)
            {
                string studentText = a != null && !string.IsNullOrWhiteSpace(a.Text)
                    ? a.Text.Trim()
                    : "Boş Bırakıldı";
                bool isEmpty = a == null || string.IsNullOrWhiteSpace(a.Text);

                double similarity = isEmpty ? 0.0 : ScoringService.CalculateClassicScoreStatic(studentText, q.AnswerKey);
                int percent = (int)Math.Round(similarity * 100);

                string statusText;
                string bg;
                string fg;

                if (isEmpty)
                {
                    statusText = "— Boş";
                    bg = "#FFF6E5CB";
                    fg = "#FFB0650A";
                }
                else if (percent >= 85)
                {
                    statusText = $"✓ Yüksek Benzerlik (%{percent})";
                    bg = "#FFD3EEDD";
                    fg = "#FF1E8A4F";
                }
                else if (percent > 0)
                {
                    statusText = $"~ Kısmi Benzerlik (%{percent})";
                    bg = "#FFD6E3F2";
                    fg = "#FF2B67A8";
                }
                else
                {
                    statusText = "✗ Eşleşme Yok (%0)";
                    bg = "#FFF3D9D9";
                    fg = "#FFC73B3B";
                }

                SelectedPaperItems.Add(new SubmissionQuestionItemViewModel
                {
                    QuestionNumber = number++,
                    QuestionTypeBadge = "Klasik",
                    QuestionText = q.Text,
                    StudentAnswer = studentText,
                    CorrectAnswer = q.AnswerKey,
                    StatusText = statusText,
                    StatusBackground = bg,
                    StatusForeground = fg
                });
            }
            else if (q.Type == QuestionType.Coding)
            {
                string studentCode = a != null && !string.IsNullOrWhiteSpace(a.Code)
                    ? a.Code.Trim()
                    : "Kod Yazılmadı";
                bool isEmpty = a == null || string.IsNullOrWhiteSpace(a.Code);

                var o = ExamAnalysis.Evaluate(q, a, exam?.Weights);
                var w = exam?.Weights ?? AppServices.Weights;

                string statusText; string statusBg; string statusFg;
                if (isEmpty) { statusText = "— Boş"; statusBg = "#FFF6E5CB"; statusFg = "#FFB0650A"; }
                else if (!o.HasEvaluation) { statusText = "Değerlendirilmedi"; statusBg = "#FFDEE4EB"; statusFg = "#FF556275"; }
                else if (!o.Compiled) { statusText = "✗ Derleme Hatası"; statusBg = "#FFF3D9D9"; statusFg = "#FFC73B3B"; }
                else if (o.IsCorrect) { statusText = "✓ Tüm Testler Geçti"; statusBg = "#FFD3EEDD"; statusFg = "#FF1E8A4F"; }
                else { statusText = $"~ {o.PassedTests}/{o.TotalTests} Test"; statusBg = "#FFD6E3F2"; statusFg = "#FF2B67A8"; }

                SelectedPaperItems.Add(new SubmissionQuestionItemViewModel
                {
                    QuestionNumber = number++,
                    QuestionTypeBadge = "Kodlama",
                    QuestionText = q.Text,
                    StudentAnswer = studentCode,
                    CorrectAnswer = q.AnswerKey,
                    IsCoding = true,
                    CompilerOutput = o.CompilerOutput,
                    StatusText = statusText,
                    StatusBackground = statusBg,
                    StatusForeground = statusFg,

                    HasEvaluation = o.HasEvaluation,
                    CompileText = !o.HasEvaluation ? "Çalıştırılmadı" : (o.Compiled ? "✓ Başarılı" : "✗ Hata"),
                    CompileForeground = !o.HasEvaluation ? "#FF556275" : (o.Compiled ? "#FF1E8A4F" : "#FFC73B3B"),
                    TestsText = $"{o.PassedTests} / {o.TotalTests}",
                    TestRatio = o.TestRatio,
                    MeasuredTime = ExamAnalysis.DisplayComplexity(o.MeasuredTime),
                    ExpectedTime = string.IsNullOrWhiteSpace(q.ExpectedTimeComplexity) ? "Belirtilmedi" : q.ExpectedTimeComplexity,
                    TimeMatchText = ExamAnalysis.MatchText(o.TimeMatch),
                    TimeMatchBackground = ExamAnalysis.MatchBackground(o.TimeMatch),
                    TimeMatchForeground = ExamAnalysis.MatchForeground(o.TimeMatch),
                    MeasuredSpace = ExamAnalysis.DisplayComplexity(o.MeasuredSpace),
                    ExpectedSpace = string.IsNullOrWhiteSpace(q.ExpectedSpaceComplexity) ? "Belirtilmedi" : q.ExpectedSpaceComplexity,
                    SpaceMatchText = ExamAnalysis.MatchText(o.SpaceMatch),
                    SpaceMatchBackground = ExamAnalysis.MatchBackground(o.SpaceMatch),
                    SpaceMatchForeground = ExamAnalysis.MatchForeground(o.SpaceMatch),
                    QuestionScoreText = $"%{o.Fraction * 100:0}",
                    ScoreBreakdownText =
                        $"Test {o.TestsPart * 100:0} / {w.TestCases * 100:0}   ·   Zaman {o.TimePart * 100:0} / {w.TimeComplexity * 100:0}   ·   Yer {o.SpacePart * 100:0} / {w.SpaceComplexity * 100:0}"
                });
            }
        }
    }

    private static string FormatOption(string rawOption, int index)
    {
        char letter = (char)('A' + index);
        string trimmed = rawOption.Trim();
        if (trimmed.StartsWith($"{letter})", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith($"{letter}.", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }
        return $"{letter}) {trimmed}";
    }
}

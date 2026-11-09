using System.Collections.ObjectModel;
using System.Windows;
using System.Linq;
using System.Windows.Input;
using System.Windows.Threading;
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
    public string StatusBackground { get; init; } = "#FFE8F4FD";
    public string StatusForeground { get; init; } = "#FF0066CC";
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
    public bool IsSubmissionsEmpty => Submissions.Count == 0;

    // Özet İstatistikler
    public int TotalCount => Submissions.Count;
    public string AverageScoreText => Submissions.Count > 0 ? $"{Submissions.Average(s => s.Score):F1}" : "-";
    public string MaxScoreText => Submissions.Count > 0 ? $"{Submissions.Max(s => s.Score):F1}" : "-";
    public string MinScoreText => Submissions.Count > 0 ? $"{Submissions.Min(s => s.Score):F1}" : "-";

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }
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
    public ICommand RunUnitTestsCommand { get; }

    public ResultsViewModel()
    {
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Instructor)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Sonuçlar ekranına erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Bu ekrana yalnızca eğitmenler erişebilir.");
        }

        RefreshCommand = new RelayCommand(FullReload);
        RunUnitTestsCommand = new RelayCommand(ShowUnitTestResults);

        AppServices.Server.SubmissionReceived += OnSubmissionReceived;

        FullReload();

        // Gerçek zamanlı yenileme (2 saniyede bir yeni gönderim kontrolü)
        _autoRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _autoRefreshTimer.Tick += (_, _) =>
        {
            if (AppServices.CurrentUser == null || AppServices.CurrentUser.Role != UserRole.Instructor)
            {
                _autoRefreshTimer.Stop();
                return;
            }

            var allCount = AppServices.Submissions.GetAll().Count;
            if (allCount != _lastKnownSubmissionCount)
            {
                ReloadSubmissions();
            }
        };
        _autoRefreshTimer.Start();
        RefreshCommand = new RelayCommand(Reload);

        // Ağ üzerinden yeni bir öğrenci gönderimi geldiğinde Sonuçlar ekranını canlı olarak yenile
        AppServices.TcpServer.SubmissionReceived += _ =>
        {
            System.Windows.Application.Current?.Dispatcher?.Invoke(Reload);
        };

        Reload();
    }

    private void OnSubmissionReceived(Submission s)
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
                    double recalculation = AppServices.Scoring.Score(exam, questions, s.Answers, AppServices.Weights);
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
                    StatusBackground = "#FFF1F5F9",
                    StatusForeground = "#FF475569"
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
                    StatusBackground = isEmpty ? "#FFFEF3C7" : (isCorrect ? "#FFDCFCE7" : "#FFFEE2E2"),
                    StatusForeground = isEmpty ? "#FFB45309" : (isCorrect ? "#FF15803D" : "#FFB91C1C")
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
                    bg = "#FFFEF3C7";
                    fg = "#FFB45309";
                }
                else if (percent >= 85)
                {
                    statusText = $"✓ Yüksek Benzerlik (%{percent})";
                    bg = "#FFDCFCE7";
                    fg = "#FF15803D";
                }
                else if (percent > 0)
                {
                    statusText = $"~ Kısmi Benzerlik (%{percent})";
                    bg = "#FFE8F4FD";
                    fg = "#FF0066CC";
                }
                else
                {
                    statusText = "✗ Eşleşme Yok (%0)";
                    bg = "#FFFEE2E2";
                    fg = "#FFB91C1C";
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

                string evalSummary = "";
                if (a?.Evaluation != null)
                {
                    var ev = a.Evaluation;
                    evalSummary = ev.Compiled
                        ? $"{ev.CompilerOutput} (Geçen Test: {ev.PassedTests}/{ev.TotalTests})"
                        : $"Derleme Hatası: {ev.CompilerOutput}";
                }

                SelectedPaperItems.Add(new SubmissionQuestionItemViewModel
                {
                    QuestionNumber = number++,
                    QuestionTypeBadge = "Kodlama",
                    QuestionText = q.Text,
                    StudentAnswer = studentCode,
                    CorrectAnswer = q.AnswerKey,
                    IsCoding = true,
                    CompilerOutput = evalSummary,
                    StatusText = isEmpty ? "— Boş" : (a?.Evaluation?.Compiled == true ? "✓ Derlendi" : "Kod Gönderildi"),
                    StatusBackground = isEmpty ? "#FFFEF3C7" : "#FFEAFBF0",
                    StatusForeground = isEmpty ? "#FFB45309" : "#FF16A34A"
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

using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

public class ExamFilterItem
{
    public int? ExamId { get; init; }
    public string Title { get; init; } = "";
    public override string ToString() => Title;
}

public class SubmissionRowViewModel
{
    public Submission Submission { get; init; } = null!;
    public int Id => Submission.Id;
    public int ExamId => Submission.ExamId;
    public string ExamTitle { get; init; } = "";
    public string StudentName => Submission.StudentName;
    public double Score => Submission.Score;
    public DateTime SubmittedAt => Submission.SubmittedAt;
    public int AnswerCount => Submission.Answers.Count;
}

public class QuestionBreakdownItem
{
    public int OrderNo { get; init; }
    public string QuestionText { get; init; } = "";
    public string QuestionType { get; init; } = "";
    public string StudentAnswer { get; init; } = "";
    public string ExpectedAnswer { get; init; } = "";
    public string EarnedPointsText { get; init; } = "";
    public bool IsFullScore { get; init; }
}

/// <summary>
/// KİŞİ 3: Sonuç Görüntüleme, Sınav Bazlı Filtreleme, Gerçek Zamanlı Yenileme ve Cevap Detayı.
/// </summary>
public class ResultsViewModel : ObservableObject
{
    private readonly DispatcherTimer _autoRefreshTimer;
    private int _lastKnownSubmissionCount = -1;

    public ObservableCollection<ExamFilterItem> ExamFilters { get; } = new();
    public ObservableCollection<SubmissionRowViewModel> Submissions { get; } = new();
    public ObservableCollection<QuestionBreakdownItem> SelectedBreakdown { get; } = new();

    private ExamFilterItem? _selectedExamFilter;
    public ExamFilterItem? SelectedExamFilter
    {
        get => _selectedExamFilter;
        set
        {
            if (Set(ref _selectedExamFilter, value))
            {
                ReloadSubmissions();
            }
        }
    }

    private SubmissionRowViewModel? _selectedSubmission;
    public SubmissionRowViewModel? SelectedSubmission
    {
        get => _selectedSubmission;
        set
        {
            if (Set(ref _selectedSubmission, value))
            {
                OnPropertyChanged(nameof(HasSelectedSubmission));
                BuildSelectedBreakdown();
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
    }

    private void OnSubmissionReceived(Submission s)
    {
        Application.Current?.Dispatcher?.Invoke(ReloadSubmissions);
    }

    private void FullReload()
    {
        int? currentFilterExamId = SelectedExamFilter?.ExamId;

        ExamFilters.Clear();
        var allItem = new ExamFilterItem { ExamId = null, Title = "Tüm Sınavlar" };
        ExamFilters.Add(allItem);

        foreach (var exam in AppServices.Exams.GetAll())
        {
            ExamFilters.Add(new ExamFilterItem
            {
                ExamId = exam.Id,
                Title = $"{exam.Title} (#{exam.Id})"
            });
        }

        _selectedExamFilter = ExamFilters.FirstOrDefault(f => f.ExamId == currentFilterExamId) ?? allItem;
        OnPropertyChanged(nameof(SelectedExamFilter));

        ReloadSubmissions();
        Status = $"Son güncelleme: {DateTime.Now:HH:mm:ss}";
    }

    private void ReloadSubmissions()
    {
        int? selectedSubId = SelectedSubmission?.Id;
        var examsById = AppServices.Exams.GetAll().ToDictionary(e => e.Id, e => e.Title);

        var allSubs = AppServices.Submissions.GetAll();
        _lastKnownSubmissionCount = allSubs.Count;

        IReadOnlyList<Submission> rawList = SelectedExamFilter?.ExamId is int examId
            ? AppServices.Submissions.GetByExam(examId)
            : allSubs;

        Submissions.Clear();
        foreach (var s in rawList.OrderByDescending(x => x.SubmittedAt))
        {
            Submissions.Add(new SubmissionRowViewModel
            {
                Submission = s,
                ExamTitle = examsById.TryGetValue(s.ExamId, out var title) ? title : $"Sınav #{s.ExamId}"
            });
        }

        if (selectedSubId.HasValue)
            SelectedSubmission = Submissions.FirstOrDefault(x => x.Id == selectedSubId.Value);
        else if (Submissions.Count > 0 && SelectedSubmission == null)
            SelectedSubmission = Submissions[0];

        OnPropertyChanged(nameof(IsSubmissionsEmpty));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(AverageScoreText));
        OnPropertyChanged(nameof(MaxScoreText));
        OnPropertyChanged(nameof(MinScoreText));
    }

    private void BuildSelectedBreakdown()
    {
        SelectedBreakdown.Clear();
        if (SelectedSubmission == null) return;

        var sub = SelectedSubmission.Submission;
        var exam = AppServices.Exams.GetAll().FirstOrDefault(e => e.Id == sub.ExamId);
        var allQuestions = AppServices.Questions.GetAll().ToDictionary(q => q.Id, q => q);

        var questionIds = exam?.QuestionIds.Count > 0
            ? exam.QuestionIds
            : sub.Answers.Select(a => a.QuestionId).ToList();

        if (questionIds.Count == 0) return;

        double defaultPt = 100.0 / questionIds.Count;
        int order = 1;

        foreach (var qid in questionIds)
        {
            if (!allQuestions.TryGetValue(qid, out var q)) continue;
            var ans = sub.Answers.FirstOrDefault(a => a.QuestionId == qid);
            double maxPt = exam?.QuestionPoints != null && exam.QuestionPoints.TryGetValue(qid, out var cp) && cp > 0
                ? cp
                : defaultPt;

            double ratio = ScoringService.ScoreQuestionRatio(q, ans, AppServices.Weights);
            double earned = Math.Round(ratio * maxPt, 1);

            string studentAnsText = q.Type switch
            {
                QuestionType.MultipleChoice => ans == null || ans.SelectedOptionIndex < 0
                    ? "(Boş bırakıldı)"
                    : (ans.SelectedOptionIndex < q.Options.Count
                        ? $"{ans.SelectedOptionIndex + 1}. Şık: {q.Options[ans.SelectedOptionIndex]}"
                        : $"Şık #{ans.SelectedOptionIndex + 1}"),
                QuestionType.Classic => string.IsNullOrWhiteSpace(ans?.Text) ? "(Boş bırakıldı)" : ans.Text,
                QuestionType.Coding => ans?.Evaluation is { } ev
                    ? $"Derleme: {(ev.Compiled ? "Başarılı" : "Hata")} | Test: {ev.PassedTests}/{ev.TotalTests} | Zaman: {ev.Complexity.Time}, Bellek: {ev.Complexity.Space}"
                    : (string.IsNullOrWhiteSpace(ans?.Code) ? "(Boş bırakıldı)" : "Kod gönderildi"),
                _ => "-"
            };

            string expectedText = q.Type switch
            {
                QuestionType.MultipleChoice => q.CorrectOptionIndex >= 0 && q.CorrectOptionIndex < q.Options.Count
                    ? $"{q.CorrectOptionIndex + 1}. Şık: {q.Options[q.CorrectOptionIndex]}"
                    : "-",
                QuestionType.Classic => q.AnswerKey,
                QuestionType.Coding => $"Zaman: {q.ExpectedTimeComplexity}, Bellek: {q.ExpectedSpaceComplexity}",
                _ => "-"
            };

            SelectedBreakdown.Add(new QuestionBreakdownItem
            {
                OrderNo = order++,
                QuestionText = q.Text,
                QuestionType = q.TypeDisplayName,
                StudentAnswer = studentAnsText,
                ExpectedAnswer = expectedText,
                EarnedPointsText = $"{earned:F1} / {maxPt:F1} p",
                IsFullScore = ratio >= 0.99
            });
        }
    }

    private void ShowUnitTestResults()
    {
        var (passed, total, details) = ScoringService.RunUnitTests();
        Status = $"Puanlama doğrulama testleri çalıştırıldı: {passed}/{total} başarılı.";

        var win = new Views.Instructor.UnitTestResultsWindow(passed, total, details)
        {
            Owner = Application.Current.MainWindow
        };
        win.ShowDialog();
    }
}
